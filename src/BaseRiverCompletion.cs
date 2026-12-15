using System;
using System.Collections.Generic;
#if FOREST_CLIENT
using System.Linq;
using Alta.Chunks;
#endif
using Alta.Forests;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void CompleteBaseRiver(ForestGenerator owner)
        {
            var state = For(owner);
            if (state.BaseRiver != null) return;
            var river = owner.GetComponentInChildren<RiverCollision>(true);
            if (river == null)
            {
                MelonLogger.Warning("BASE_RIVER_COMPLETION_SKIPPED: native river water interactions unavailable.");
                return;
            }

            var root = new GameObject("Base River Completion");
            root.transform.SetParent(owner.transform, false);
            state.BaseRiver = root;
            state.BaseRiverGrades = new List<BaseRiverRoute.Grade>(2);
#if FOREST_CLIENT
            var material = FlowingRiverMaterial(owner);
#else
            Material material = null;
#endif
            AddBaseRiverReach(owner, river, root.transform, "Hillside Spring", BaseRiverRoute.Spring, material);
            bool gullyReady = AddBaseRiverReach(owner, river, root.transform, "Gully Outlet", BaseRiverRoute.Gully, material);
            if (gullyReady)
            {
                var gully = root.transform.Find("Gully Outlet");
                AddGullyRockOutlet(gully, state.Terrain);
#if FOREST_CLIENT
                AddGullyWaterfall(owner, root.transform, gully.GetComponent<MeshRenderer>().sharedMaterial);
#endif
            }
        }

        static bool AddBaseRiverReach(ForestGenerator owner, RiverCollision river, Transform root, string name, BaseRiverRoute.Point[] points, Material material)
        {
            var state = For(owner);
            var target = state.Terrain;
            bool gully = ReferenceEquals(points, BaseRiverRoute.Gully);
            var reach = new GameObject(name);
            reach.SetActive(false);
            reach.transform.SetParent(root, false);
            try
            {
                var grade = BaseRiverRoute.Survey(target.TerrainData, target.Offset, points,
                    (x, z) => !state.Mask.Contains(x, z) &&
                        (!gully || -(x + 260f) + .27f * (z - 940f) <= 1f),
                    meetWaterfall: gully);
#if FOREST_CLIENT
                if (material == null) throw new InvalidOperationException("Native water material unavailable.");
                var surface = BaseRiverRoute.Surface(points);
                reach.AddComponent<MeshFilter>().sharedMesh = surface;
                var renderer = reach.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = false;
                reach.AddComponent<BaseRiverVisuals>().SetSurface(surface,material);
#endif
                var collisionPath = BaseRiverRoute.CollisionPath(points);
                for (int i = 0; i < collisionPath.Length - 1; i++)
                {
                    var a = collisionPath[i];
                    var b = collisionPath[i + 1];
                    Vector3 direction = b.Center - a.Center;
                    var volume = new GameObject("Water volume");
                    volume.transform.SetParent(reach.transform, false);
                    volume.transform.SetPositionAndRotation((a.Center + b.Center) * .5f, Quaternion.LookRotation(direction));
                    volume.layer = river.gameObject.layer;
                    var box = volume.AddComponent<BoxCollider>();
                    box.isTrigger = true;
                    float depth = Mathf.Max(a.ChannelDepth,b.ChannelDepth);
                    box.center = new Vector3(0, .07f-depth*.5f, 0);
                    box.size = new Vector3(Mathf.Min(a.HalfWidth, b.HalfWidth) * 2, depth, direction.magnitude + .25f);
                    BindNativeRiverVolume(volume, river);
                }

                grade.Apply(target.TerrainData);
                state.BaseRiverGrades.Add(grade);
                reach.SetActive(true);
#if FOREST_CLIENT
                JoinStockRiverWhenLoaded(state, reach, points);
#endif
                MelonLogger.Msg(FormattableString.Invariant($"BASE_RIVER_COMPLETION_READY reach={name} cut={grade.Cut:F2} fill={grade.Fill:F2} waterVolumes={collisionPath.Length - 1}"));
                return true;
            }
            catch (Exception error)
            {
                DestroyBaseRiverObject(reach);
                MelonLogger.Warning($"BASE_RIVER_COMPLETION_SKIPPED reach={name}: {error.Message}");
                return false;
            }
        }

#if FOREST_CLIENT
        static void JoinStockRiverWhenLoaded(State state, GameObject reach, BaseRiverRoute.Point[] points)
        {
            bool spring = ReferenceEquals(points, BaseRiverRoute.Spring);
            string stockName = spring ? "river_018" : "river_022";
            string chunkName = spring ? "Chunk 26-26" : "Chunk 28-40";
            var chunk = LocationChunk.AllLocationChunks.OfType<OverworldChunk>().FirstOrDefault(item => item.ChunkIdentifier == chunkName);
            if (chunk == null) return;

            var filter = reach.GetComponent<MeshFilter>();
            var renderer = reach.GetComponent<MeshRenderer>();
            var visuals = reach.GetComponent<BaseRiverVisuals>();
            var fullSurface = filter.sharedMesh;
            var fallback = renderer.sharedMaterial;
            var join = spring ? BaseRiverSurfaceJoin.Spring : BaseRiverSurfaceJoin.Gully;
            Mesh joinedSurface = null;
            var substitutions = new List<(MeshFilter Filter, Mesh Original, Mesh Replacement)>(2);

            void Join(Chunk loaded)
            {
                if (!filter || !renderer || joinedSurface != null) return;
                var stock = GameObject.Find(stockName + "_LOD0")?.GetComponent<MeshRenderer>();
                if (stock == null || stock.sharedMaterial == null) return;
                var lods = stock.transform.parent;
                try
                {
                    for (int lod = 0; lod < 2; lod++)
                    {
                        var target = lods.Find(stockName + "_LOD" + lod)?.GetComponent<MeshFilter>();
                        if (target == null)
                            throw new InvalidOperationException("A stock river detail level is missing.");
                        substitutions.Add((target, target.sharedMesh, join.TrimStock(target)));
                    }
                    joinedSurface = join.Extend(fullSurface, reach.transform);
                    foreach (var entry in substitutions)
                        entry.Filter.sharedMesh = entry.Replacement;
                    filter.sharedMesh = joinedSurface;
                    renderer.sharedMaterial = stock.sharedMaterial;
                    visuals.SetSurface(joinedSurface,stock.sharedMaterial);
                    UpdateWaterfallMaterial(stock.sharedMaterial);
                    MelonLogger.Msg($"BASE_RIVER_STOCK_JOIN reach={reach.name} material={stock.sharedMaterial.name} lods={substitutions.Count}");
                }
                catch (Exception error)
                {
                    ResumeFullSurface(loaded);
                    MelonLogger.Warning($"BASE_RIVER_STOCK_JOIN_SKIPPED reach={reach.name}: {error.GetBaseException().Message}");
                }
            }

            void ResumeFullSurface(Chunk unloaded)
            {
                if (filter) filter.sharedMesh = fullSurface;
                if (renderer) renderer.sharedMaterial = fallback;
                if (visuals && joinedSurface) visuals.SetSurface(fullSurface,fallback);
                UpdateWaterfallMaterial(fallback);
                foreach (var entry in substitutions)
                {
                    if (entry.Filter && entry.Filter.sharedMesh == entry.Replacement)
                        entry.Filter.sharedMesh = entry.Original;
                    Object.Destroy(entry.Replacement);
                }
                substitutions.Clear();
                if (joinedSurface) Object.Destroy(joinedSurface);
                joinedSurface = null;
            }

            void UpdateWaterfallMaterial(Material riverMaterial)
            {
                if (spring || !reach) return;
                var waterfall = reach.transform.parent.Find("Gully Cliff Waterfall");
                if (waterfall != null) waterfall.GetComponent<BaseRiverVisuals>().SetMaterial(riverMaterial);
            }

            chunk.FullyLoaded += Join;
            chunk.FullyUnloaded += ResumeFullSurface;
            state.ReleaseRiverJoins += () =>
            {
                chunk.FullyLoaded -= Join;
                chunk.FullyUnloaded -= ResumeFullSurface;
                ResumeFullSurface(chunk);
            };
            if (chunk.IsFullyLoaded) Join(chunk);
        }

        static Material FlowingRiverMaterial(ForestGenerator owner)
        {
            var material = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m => m.name == "StylizedWater_River");
            if (material != null) return material;
            return NativeRiverSurfaceMaterial(owner) ?? NativeForestWaterMaterial(owner);
        }

        static Material NativeRiverSurfaceMaterial(ForestGenerator owner)
        {
            var riverMesh = owner.GetComponentInChildren<RiverMeshTest>(true);
            var spline = riverMesh == null ? null : Get<RamSpline>(riverMesh, "prefab");
            return spline?.GetComponentInChildren<MeshRenderer>(true)?.sharedMaterial;
        }
#endif

        static void ReleaseBaseRiver(ForestGenerator owner)
        {
            if (!states.TryGetValue(owner, out var state) || state.BaseRiverGrades == null) return;
#if FOREST_CLIENT
            state.ReleaseRiverJoins?.Invoke();
            state.ReleaseRiverJoins=null;
#endif
            var terrain = state.Terrain?.TerrainData;
            if (terrain != null)
                for (int i = state.BaseRiverGrades.Count - 1; i >= 0; i--) state.BaseRiverGrades[i].Restore(terrain);
            DestroyBaseRiverObject(state.BaseRiver);
            state.BaseRiver = null;
            state.BaseRiverGrades = null;
        }

        static void DestroyBaseRiverObject(GameObject root)
        {
            if (root == null) return;
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true)) Object.Destroy(filter.sharedMesh);
            foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
                if (collider.GetComponent<MeshFilter>()?.sharedMesh != collider.sharedMesh) Object.Destroy(collider.sharedMesh);
            Object.Destroy(root);
        }
    }
}
