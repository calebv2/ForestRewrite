#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Static;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Path = System.IO.Path;

namespace ForestRewrite
{
    // The game keeps scenery only for the chunks around the player, so far hills are bare ground.
    // This draws the tall pieces of every other forest chunk as the game's own distant pictures.
    // Look-only: no objects are created, and nothing here touches collision or the server.
    public sealed partial class ForestRewriteMod
    {
        const float FarTreeMinimumHeight = 4.5f;
        const float FarTreeRange = 1400f;
        const float SkywatchFogDensity = .0025f;
        const int FarTreeBatch = 1023;
        const double FarTreeLoadBudget = 1.0;

        sealed class FarPart
        {
            public Mesh Mesh; public int Sub, Layer; public Material Material; public Matrix4x4 Local;
            public float Reach; public bool Detailed;
        }
        struct FarTree { public Vector3 At; public Matrix4x4 Pose; public FarPart[] Parts; }
        sealed class FarBatch { public FarPart Part; public Matrix4x4[] Poses; public int Count; }

        static readonly Dictionary<uint, FarPart[]> farParts = new Dictionary<uint, FarPart[]>();
        static readonly Dictionary<LocationChunk, FarTree[]> farTrees = new Dictionary<LocationChunk, FarTree[]>();
        static readonly List<FarBatch> farBatches = new List<FarBatch>();
        static readonly Stack<Matrix4x4[]> farPoses = new Stack<Matrix4x4[]>();
        static ForestGenerator farOwner;
        static Dictionary<LocationChunk, InstructionSet> farLoaded;
        static int farRun, farRead, farDrawn, farLastLoaded;
        static bool farReading, farComplete, farDirty, farHooked;
        static float farNextCheck, farNextRead, farFog, farFogEase, farWorstMs;
        static Vector3 farAt;
        static Camera farCamera;
        static float farOldFog;
        static Vector4 farOldFogColor;
        static readonly int farFogShader = Shader.PropertyToID("_CustomFogColor");

        static bool FarTreesOn => detailValues[3] == 0;

        static void ClearFarTrees()
        {
            farRun++;
            farOwner = null; farLoaded = null; farReading = farComplete = false;
            farRead = farDrawn = 0; farNextRead = 0; farFogEase = 0; farWorstMs = 0;
            farTrees.Clear(); RecycleFarBatches();
        }

        static void RecycleFarBatches()
        {
            foreach (var batch in farBatches) farPoses.Push(batch.Poses);
            farBatches.Clear();
        }

        static void UpdateFarTrees()
        {
            if (farOwner is null == false && (!farOwner || !states.TryGetValue(farOwner, out var current) ||
                current.CacheRefresh?.IsCurrent != true)) ClearFarTrees();
            var player = PlayerController.Current;
            if (!FarTreesOn || !player)
            {
                // Switched off: keep what was read, so switching back on is immediate.
                farFogEase = 0; farDirty = true;
                if (farBatches.Count > 0) RecycleFarBatches();
                return;
            }
            if (farOwner is null)
            {
                foreach (var entry in states)
                    if (entry.Key && entry.Value.CacheRefresh?.IsCurrent == true && !bakedTrials.ContainsKey(entry.Key) && entry.Key.GetGenerated(false) != null)
                    {
                        farOwner = entry.Key;
                        farLoaded = Get<Dictionary<LocationChunk, InstructionSet>>(farOwner, "instructions");
                        break;
                    }
                if (farOwner is null) return;
            }
            if (!farHooked) { farHooked = true; Camera.onPreCull += ThinSkywatchFog; Camera.onPostRender += RestoreSkywatchFog; }
            if (!farReading && !farComplete && Time.unscaledTime >= farNextRead) { farReading = true; _ = ReadFarTrees(farOwner, farRun); }

            var head = player.Head ? player.Head.position : player.transform.position;
            if (!FiniteScenery(head)) { farFogEase = 0; return; }
            // Thin the fog only once there is a forest to see; otherwise the view would be bare hills.
            farFogEase = Mathf.MoveTowards(farFogEase, farComplete ? SkywatchView(head) : 0, Time.deltaTime * .5f);
            float density = FarFog(RenderSettings.fogDensity);
            if (Time.unscaledTime >= farNextCheck)
            {
                farNextCheck = Time.unscaledTime + .25f;
                if (farLoaded.Count != farLastLoaded || (head - farAt).sqrMagnitude > 32 * 32 || Mathf.Abs(density - farFog) > farFog * .1f) farDirty = true;
            }
            if (farDirty) { farDirty = false; ArrangeFarTrees(head, density); }
            if (UnderForestGround(head)) return;
            foreach (var batch in farBatches)
                Graphics.DrawMeshInstanced(batch.Part.Mesh, batch.Part.Sub, batch.Part.Material, batch.Poses, batch.Count, null,
                    ShadowCastingMode.Off, false, batch.Part.Layer, null, LightProbeUsage.Off);
        }

        static bool UnderForestGround(Vector3 point)
        {
            var terrain = For(farOwner).Terrain;
            float x = point.x - terrain.Offset.x, z = point.z - terrain.Offset.z;
            if (x < 0 || z < 0 || x > terrain.Size.x || z > terrain.Size.z) return false;
            return point.y < terrain.GetHeightAtPosition(point.x, point.z) - 12;
        }

        // 1 on the upper floors of a Skywatch, easing to 0 lower down and as a glider leaves the tower.
        static float SkywatchView(Vector3 point)
        {
            float view = 0;
            foreach (var tower in watchtowers)
            {
                float away = DistanceXZ(tower.Base, point), height = point.y - tower.Base.y;
                view = Mathf.Max(view, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(60, 12, away)) *
                    Mathf.SmoothStep(0, 1, Mathf.InverseLerp(10, WatchtowerDeckHeight - 4, height)));
            }
            return view;
        }

        static float FarFog(float density) => farFogEase <= 0 ? density : Mathf.Lerp(density, Mathf.Min(density, SkywatchFogDensity), farFogEase);

        // Each camera gets the thinner fog only while it draws, so the game's own fog changes carry on underneath.
        static void ThinSkywatchFog(Camera camera)
        {
            if (farCamera || farFogEase <= 0) return;
            farCamera = camera;
            farOldFog = RenderSettings.fogDensity;
            farOldFogColor = Shader.GetGlobalVector(farFogShader);
            float density = FarFog(farOldFog);
            RenderSettings.fogDensity = density;
            var color = farOldFogColor;
            color.w = Mathf.Clamp01((density - .002f) / .998f) * .9f;
            Shader.SetGlobalVector(farFogShader, color);
        }

        static void RestoreSkywatchFog(Camera camera)
        {
            if (farCamera is null || (farCamera && farCamera != camera)) return;
            farCamera = null;
            RenderSettings.fogDensity = farOldFog;
            Shader.SetGlobalVector(farFogShader, farOldFogColor);
        }

        static async Task ReadFarTrees(ForestGenerator owner, int run)
        {
            bool Current() => run == farRun && owner && FarTreesOn && states.TryGetValue(owner, out var state) && state.CacheRefresh?.IsCurrent == true;
            int missing = 0;
            try
            {
                string folder = For(owner).CacheRefresh.Folder;
                var start = PlayerController.Current ? PlayerController.Current.transform.position : Vector3.zero;
                var chunks = ForestSceneryChunks(owner).Where(chunk => !farTrees.ContainsKey(chunk))
                    .OrderBy(chunk => DistanceXZ(chunk.Bounds.center, start)).ToArray();
                foreach (var chunk in chunks)
                {
                    // Nearby scenery the player is waiting for always goes first.
                    while (Current() && foregroundSceneryRequests != 0) await Task.Delay(50);
                    if (!Current()) return;
                    string name = StaticSceneryCacheName(owner, chunk);
                    // Only read what is already on disk; the join download brings the rest.
                    if (!await Task.Run(() => IsCompleteForestCache(Path.Combine(folder, name)))) { missing++; continue; }
                    if (!Current()) return;
                    var set = await CacheManager.Instance.GetCache<InstructionSet>(name, () => Task.FromResult(new InstructionSet()));
                    if (!Current()) return;
                    var trees = new List<FarTree>();
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    foreach (var instruction in set.GetInstructions())
                    {
                        if (instruction is SpawnInstruction spawn) AddFarTree(owner, spawn, trees);
                        if (timer.Elapsed.TotalMilliseconds < FarTreeLoadBudget) continue;
                        farWorstMs = Mathf.Max(farWorstMs, (float)timer.Elapsed.TotalMilliseconds);
                        await Task.Yield();
                        if (!Current()) return;
                        timer.Restart();
                    }
                    farTrees[chunk] = trees.ToArray(); farRead += trees.Count; farDirty = true;
                    // Spread the whole forest over the first minute instead of filling every frame.
                    await Task.Delay(25);
                }
                if (missing == 0)
                {
                    farComplete = true;
                    MelonLogger.Msg($"FOREST_FAR_TREES_READY chunks={farTrees.Count} pieces={farRead} worstStepMs={farWorstMs:F1}");
                }
            }
            catch (Exception error)
            {
                MelonLogger.Warning("FOREST_FAR_TREES_READ_FAILED: " + error.GetBaseException().Message);
            }
            finally
            {
                if (run == farRun) { farReading = false; farNextRead = Time.unscaledTime + (FarTreesOn ? 20 : 0); }
            }
        }

        static void AddFarTree(ForestGenerator owner, SpawnInstruction spawn, List<FarTree> trees)
        {
            var parts = FarParts(Get<uint>(spawn, "contentId"));
            // The same decision the real piece gets, including any grounding of its position.
            if (parts.Length == 0 || !PlacementPrefix(spawn, owner)) return;
            var at = Get<Vector3>(spawn, "position");
            trees.Add(new FarTree { At = at, Parts = parts, Pose = Matrix4x4.TRS(at, Get<Quaternion>(spawn, "rotation"), Get<Vector3>(spawn, "scale")) });
        }

        static FarPart[] FarParts(uint id)
        {
            if (farParts.TryGetValue(id, out var known)) return known;
            var parts = new List<FarPart>();
            var prefab = StaticEnvironmentPiece.Load(id)?.Prefab;
            if (prefab && !prefab.name.StartsWith("Ring", StringComparison.Ordinal))
            {
                var root = prefab.transform;
                float low = float.MaxValue, high = float.MinValue;
                foreach (var filter in prefab.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (!filter.sharedMesh) continue;
                    var box = filter.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = box.center + Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1));
                        float y = root.InverseTransformPoint(filter.transform.TransformPoint(corner)).y;
                        low = Mathf.Min(low, y); high = Mathf.Max(high, y);
                    }
                }
                if (high >= FarTreeMinimumHeight)
                    foreach (var renderer in FarRenderers(prefab.GetComponentsInChildren<LODGroup>(true)))
                    {
                        var mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                        if (!mesh) continue;
                        var materials = renderer.sharedMaterials;
                        for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
                        {
                            var material = materials[sub];
                            if (!material) continue;
                            if (!material.enableInstancing) material = new Material(material) { enableInstancing = true };
                            parts.Add(new FarPart
                            {
                                Mesh = mesh, Sub = sub, Material = material, Layer = renderer.gameObject.layer,
                                Local = root.worldToLocalMatrix * renderer.transform.localToWorldMatrix,
                                Reach = (high - low) * 60, Detailed = mesh.GetIndexCount(sub) > 60
                            });
                        }
                    }
            }
            return farParts[id] = parts.ToArray();
        }

        // The game's own flat distant picture when the piece has one, otherwise its simplest model.
        static IEnumerable<Renderer> FarRenderers(LODGroup[] groups)
        {
            var picture = groups.SelectMany(group => group.GetLODs()).SelectMany(lod => lod.renderers)
                .FirstOrDefault(renderer => renderer && renderer.name.StartsWith("Impost", StringComparison.Ordinal) && renderer.sharedMaterial);
            if (picture) return new[] { picture };
            return groups.SelectMany(group => group.GetLODs().Reverse()
                .Select(lod => lod.renderers.Where(renderer => renderer && renderer.name.IndexOf("android", StringComparison.OrdinalIgnoreCase) < 0).ToArray())
                .FirstOrDefault(renderers => renderers.Length > 0) ?? new Renderer[0]).Distinct();
        }

        static void ArrangeFarTrees(Vector3 at, float density)
        {
            RecycleFarBatches(); farDrawn = 0;
            farAt = at; farFog = density; farLastLoaded = farLoaded.Count;
            // Past this the fog has swallowed everything.
            float reach = Mathf.Min(FarTreeRange, 2.6f / Mathf.Max(.0001f, density));
            var open = new Dictionary<(FarPart, int), FarBatch>();
            foreach (var chunk in farTrees)
            {
                if (chunk.Value.Length == 0 || farLoaded.ContainsKey(chunk.Key)) continue;
                foreach (var tree in chunk.Value)
                {
                    float x = tree.At.x - at.x, z = tree.At.z - at.z, distance = Mathf.Sqrt(x * x + z * z);
                    if (distance > reach) continue;
                    farDrawn++;
                    // Pieces without a flat picture are grouped by direction, so those behind the player are skipped.
                    int side = (int)((Mathf.Atan2(x, z) / (Mathf.PI * 2) + .5f) * 7.999f);
                    foreach (var part in tree.Parts)
                    {
                        if (distance > part.Reach) continue;
                        var key = (part, part.Detailed ? side : -1);
                        if (!open.TryGetValue(key, out var batch) || batch.Count == FarTreeBatch)
                        {
                            open[key] = batch = new FarBatch { Part = part, Poses = farPoses.Count > 0 ? farPoses.Pop() : new Matrix4x4[FarTreeBatch] };
                            farBatches.Add(batch);
                        }
                        batch.Poses[batch.Count++] = tree.Pose * part.Local;
                    }
                }
            }
        }
    }
}
#endif
