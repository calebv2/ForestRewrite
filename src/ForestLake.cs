using System;
using System.Linq;
using Alta.Forests;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly Vector2[] lakeShore = Enumerable.Range(0, ForestLakePlacement.ShoreCount)
            .Select(i => new Vector2(ForestLakePlacement.ShoreX(i), ForestLakePlacement.ShoreZ(i))).ToArray();
        static readonly Vector2 automaticLakeCenter = new Vector2(ForestLakePlacement.DefaultX, ForestLakePlacement.DefaultZ);
        const float AlternateLakeOffsetZ = -110f;
        static readonly Vector2 lakeMin = new Vector2(lakeShore.Min(p => p.x), lakeShore.Min(p => p.y));
        static readonly Vector2 lakeMax = new Vector2(lakeShore.Max(p => p.x), lakeShore.Max(p => p.y));
        const float LakeBlendWidth = ForestLakePlacement.BankBlendWidth, LakeDepth = 3.6f, LakeMaxEarthwork = 18f;

        static float LakeSignedDistance(Vector2 point)
        {
            bool inside = true;
            float distanceSquared = float.PositiveInfinity;
            for (int i = 0; i < lakeShore.Length; i++)
            {
                Vector2 start = lakeShore[i], edge = lakeShore[(i + 1) % lakeShore.Length] - start;
                Vector2 delta = point - start;
                inside &= edge.x * delta.y <= edge.y * delta.x;
                var closest = delta - edge * Mathf.Clamp01(Vector2.Dot(delta, edge) / edge.sqrMagnitude);
                distanceSquared = Mathf.Min(distanceSquared, closest.sqrMagnitude);
            }
            float distance = Mathf.Sqrt(distanceSquared);
            return inside ? distance : -distance;
        }

        static bool LakeNear(float x, float z, float padding, Vector2 center, float scale)
        {
            x -= center.x;
            z -= center.y;
            return x >= lakeMin.x * scale - padding && x <= lakeMax.x * scale + padding &&
                z >= lakeMin.y * scale - padding && z <= lakeMax.y * scale + padding &&
                LakeSignedDistance(new Vector2(x, z) / scale) * scale >= -padding;
        }

        static bool LakeBlocks(ForestGenerator owner, Vector3 position, float padding = 0)
        {
            var state = For(owner);
            return state.LakeWater != null && LakeNear(position.x, position.z, padding + 3, state.LakeCenter, state.LakeScale);
        }

        static bool LakeIntersectsRiver(RiverGeneration river, Vector2 center, float scale)
        {
            Vector2 min = center + lakeMin * scale, max = center + lakeMax * scale;
            foreach (var path in river.Overground)
            {
                var start = path.From.Position;
                var end = path.To.Position;
                float padding = LakeBlendWidth + Mathf.Max(path.From.Width, path.To.Width) * 1.5f + 4;
                if (Mathf.Min(start.x, end.x) > max.x + padding || Mathf.Max(start.x, end.x) < min.x - padding ||
                    Mathf.Min(start.y, end.y) > max.y + padding || Mathf.Max(start.y, end.y) < min.y - padding) continue;
                // Sample no farther than 4m apart, with spare clearance for the river spline.
                int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(start, end) / 4));
                for (int i = 0; i <= steps; i++)
                {
                    var point = Vector2.Lerp(start, end, (float)i / steps);
                    if (LakeNear(point.x, point.y, padding, center, scale)) return true;
                }
            }
            return false;
        }

        static void ApplyForestLake(ForestGenerator owner)
        {
            var placement = For(owner).LakePlacement;
            if (!settings.EnableForestLake)
            {
                if (placement.custom) MelonLogger.Warning("FOREST_LAKE_SKIPPED: EnableForestLake is false in settings.json.");
                return;
            }
            var river = owner.RiverGenerator?.TryGetGenerated(false);
            if (river == null)
            {
                MelonLogger.Warning("FOREST_LAKE_SKIPPED: could not clear the site against the native river.");
                return;
            }
            var collision = owner.GetComponentInChildren<RiverCollision>(true);
            if (collision == null)
            {
                MelonLogger.Warning("FOREST_LAKE_SKIPPED: the native water volume is unavailable.");
                return;
            }
            if (placement.custom)
            {
                var center = new Vector2(placement.x, placement.z);
                int size = placement.GetSizePercent();
                if (TryApplyForestLake(owner, collision, river, center, size, true, out string failure)) return;
                if (Get<int>(owner,"seed")==SurveyedForestSeed && center==new Vector2(884,401) && size==200)
                {
                    // Existing saves keep the player's marker and use the surveyed basin in this release.
                    var basin = new Vector2(1100,557);
                    if (TryApplyForestLake(owner,collision,river,basin,175,true,out string basinFailure))
                    {
                        MelonLogger.Msg("FOREST_LAKE_SURVEYED_SITE requested=(884,401) active=(1100,557) size=175%");
                        return;
                    }
                    failure += "; nearby basin " + basinFailure;
                }
                MelonLogger.Warning(FormattableString.Invariant($"FOREST_LAKE_SKIPPED: marked site X {center.x:R}, Z {center.y:R} {failure}."));
                return;
            }

            // The automatic alternative is on the same approach to Great Mushroom. Its use depends
            // on shared native terrain and river data, so both roles select the same site.
            if (TryApplyForestLake(owner, collision, river, automaticLakeCenter, ForestLakePlacement.DefaultSizePercent, false, out string primaryFailure)) return;
            if (TryApplyForestLake(owner, collision, river, automaticLakeCenter + Vector2.up * AlternateLakeOffsetZ, ForestLakePlacement.DefaultSizePercent, false, out string alternateFailure)) return;
            MelonLogger.Warning("FOREST_LAKE_SKIPPED: primary site " + primaryFailure + "; alternate site " + alternateFailure);
        }

        static bool TryApplyForestLake(ForestGenerator owner, RiverCollision collision, RiverGeneration river, Vector2 center, int sizePercent, bool custom, out string failure)
        {
            var state = For(owner);
            var terrain = state.Terrain;
            float scale = sizePercent / (float)ForestLakePlacement.DefaultSizePercent;
            if (lakeShore.Any(p => !state.Mask.Allows(center.x + p.x * scale, center.y + p.y * scale, LakeBlendWidth + settings.EdgeInset)))
            {
                failure = "needs clearance inside the forest outline";
                return false;
            }
            if (LakeIntersectsRiver(river, center, scale))
            {
                failure = "is too close to a native river";
                return false;
            }
            var shorelineHeights = lakeShore.Select(p => terrain.GetHeightAtPosition(center.x + p.x * scale, center.y + p.y * scale)).OrderBy(y => y).ToArray();
            float level = Mathf.Round((shorelineHeights[5] + shorelineHeights[6]) * 2) / 4;
            Vector3 origin = terrain.Offset, step = terrain.Unit;
            var data = terrain.TerrainData;
            if (level - LakeDepth < origin.y || level + 3 > origin.y + terrain.Size.y)
            {
                failure = "has a level outside the terrain's height range";
                return false;
            }
            int x0 = Mathf.FloorToInt((center.x + lakeMin.x * scale - LakeBlendWidth - origin.x) / step.x);
            int z0 = Mathf.FloorToInt((center.y + lakeMin.y * scale - LakeBlendWidth - origin.z) / step.z);
            int x1 = Mathf.CeilToInt((center.x + lakeMax.x * scale + LakeBlendWidth - origin.x) / step.x);
            int z1 = Mathf.CeilToInt((center.y + lakeMax.y * scale + LakeBlendWidth - origin.z) / step.z);
            if (x0 < 0 || z0 < 0 || x1 >= data.heightmapResolution || z1 >= data.heightmapResolution)
            {
                failure = "has banks outside the terrain";
                return false;
            }
            float[,] heights = data.GetHeights(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
            float cut = 0, fill = 0;
            for (int z = 0; z < heights.GetLength(0); z++)
            for (int x = 0; x < heights.GetLength(1); x++)
            {
                var point = new Vector2(origin.x + (x0 + x) * step.x, origin.z + (z0 + z) * step.z);
                float shore = LakeSignedDistance((point - center) / scale) * scale;
                if (shore <= -LakeBlendWidth) continue;
                if (!state.Mask.Allows(point.x, point.y, settings.EdgeInset))
                {
                    failure = "has banks touching the forest edge";
                    return false;
                }
                float target = level + Mathf.Clamp(-shore * 0.22f, -LakeDepth, 2.5f);
                float weight = Mathf.SmoothStep(0, 1, (shore + LakeBlendWidth) / (LakeBlendWidth - 5));
                float adjustment = (target - (origin.y + heights[z, x] * terrain.Size.y)) * weight;
                cut = Mathf.Max(cut, -adjustment);
                fill = Mathf.Max(fill, adjustment);
                heights[z, x] += adjustment / terrain.Size.y;
            }
            if (Mathf.Max(cut, fill) > LakeMaxEarthwork)
            {
                failure = FormattableString.Invariant($"would exceed {LakeMaxEarthwork:F0}m of grading (cut={cut:F1}m, fill={fill:F1}m)");
                return false;
            }

            var water = CreateLakeWater(owner, collision, level, center, scale);
            try { data.SetHeights(x0, z0, heights); }
            catch { Object.Destroy(water); throw; }
            water.SetActive(true);
            state.LakeWater = water;
            state.LakeCenter = center;
            state.LakeScale = scale;
#if !FOREST_CLIENT
            if(!sceneryWorkerMode)CreateLakeMobNavigation(state);
#endif
            // The native node, river and terrain caches are shared with the previous build.
            // Forest instructions need a new key because the basin is a placement exclusion.
            if (custom)
            {
                string identity = FormattableString.Invariant($"{state.StaticKey}|lake0719|{center.x:R}|{center.y:R}|{level:F2}");
                if (sizePercent != ForestLakePlacement.DefaultSizePercent) identity += FormattableString.Invariant($"|size={sizePercent}");
                state.StaticKey = CacheHash(identity);
            }
            else
            {
                float offsetZ = center.y - automaticLakeCenter.y;
                state.StaticKey = offsetZ == 0 ? CacheHash(FormattableString.Invariant($"{state.StaticKey}|lake0716|{level:F2}")) :
                    CacheHash(FormattableString.Invariant($"{state.StaticKey}|lake0717|{offsetZ:F0}|{level:F2}"));
            }
            MelonLogger.Msg(FormattableString.Invariant($"FOREST_LAKE_READY x={center.x} z={center.y} level={level:F2} depth={LakeDepth:F1} cut={cut:F1} fill={fill:F1} placement={(custom ? "custom" : "automatic")} size={sizePercent}%"));
            failure = null;
            return true;
        }

        static GameObject CreateLakeWater(ForestGenerator owner, RiverCollision collision, float level, Vector2 center, float scale)
        {
            var water = new GameObject("ForestRewrite Lake Water");
            water.SetActive(false);
            water.transform.SetParent(owner.transform, false);
            water.transform.position = new Vector3(center.x, level, center.y);
            water.layer = collision.gameObject.layer;
            var trigger = water.AddComponent<MeshCollider>();
            trigger.convex = true;
            trigger.sharedMesh = MakeLakeMesh(true, scale);
            trigger.isTrigger = true;
            BindNativeRiverVolume(water, collision);
#if FOREST_CLIENT
            var material = NativeForestWaterMaterial(owner);
            if (material == null)
            {
                Object.Destroy(trigger.sharedMesh);
                Object.Destroy(water);
                throw new InvalidOperationException("Could not find the native forest water material.");
            }
            water.AddComponent<MeshFilter>().sharedMesh = MakeLakeMesh(false, scale);
            var renderer = water.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
#endif
            return water;
        }

        static void BindNativeRiverVolume(GameObject water, RiverCollision collision)
        {
            var shape = water.AddComponent<TriggerShape>();
            shape.Entered += (TriggerHandler)Delegate.CreateDelegate(typeof(TriggerHandler), collision, Method(typeof(RiverCollision), "Entered"));
            shape.Exited += (TriggerHandler)Delegate.CreateDelegate(typeof(TriggerHandler), collision, Method(typeof(RiverCollision), "Exited"));
        }

#if FOREST_CLIENT
        static Material NativeForestWaterMaterial(ForestGenerator owner)
        {
            var lake = owner.GetComponentInChildren<LakeGenerator>(true);
            var material = lake == null ? null : Get<Material>(lake, "material");
            if (material != null) return material;
            var river = owner.GetComponentInChildren<RiverMeshTest>(true);
            var prefab = river == null ? null : Get<RamSpline>(river, "prefab");
            return prefab?.GetComponentInChildren<MeshRenderer>(true)?.sharedMaterial;
        }
#endif

        static Mesh MakeLakeMesh(bool volume, float scale)
        {
            int count = lakeShore.Length;
            var vertices = new Vector3[volume ? count * 2 : count];
            var triangles = new System.Collections.Generic.List<int>();
            for (int i = 0; i < count; i++)
            {
                var p = lakeShore[i] * scale;
                vertices[i] = new Vector3(p.x, 0, p.y);
                if (volume) vertices[i + count] = vertices[i] - Vector3.up * (LakeDepth + 1);
            }
            for (int i = 1; i < count - 1; i++)
            {
                triangles.AddRange(new[] { 0, i, i + 1 });
                if (volume) triangles.AddRange(new[] { count, i + 1 + count, i + count });
            }
            if (volume)
                for (int i = 0; i < count; i++)
                {
                    int next = (i + 1) % count;
                    triangles.AddRange(new[] { next, i, i + count, next, i + count, next + count });
                }
            var mesh = new Mesh { name = volume ? "Forest lake liquid volume" : "Forest lake surface" };
            mesh.vertices = vertices;
            mesh.SetTriangles(triangles, 0);
            if (!volume)
            {
                mesh.uv = vertices.Select(v => new Vector2(v.x, v.z) / 20).ToArray();
                mesh.uv3 = mesh.uv;
                mesh.uv4 = new Vector2[count];
                mesh.colors = Enumerable.Repeat(Color.black, count).ToArray();
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        static void ReleaseForestLake(ForestGenerator owner)
        {
            if (!states.TryGetValue(owner, out var state) || state.LakeWater == null) return;
            var water = state.LakeWater;
#if !FOREST_CLIENT
            ReleaseLakeMobNavigation(state);
#endif
            var surface = water.GetComponent<MeshFilter>();
            if (surface != null) Object.Destroy(surface.sharedMesh);
            Object.Destroy(water.GetComponent<MeshCollider>().sharedMesh);
            Object.Destroy(water);
        }
    }
}
