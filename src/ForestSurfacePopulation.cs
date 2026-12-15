#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const float EntranceWoodcutRadius = 115f;
        const float EntranceClearRadius = 48f;

        static Vector3 EntrancePoint(ForestGenerator owner) => For(owner).Trail.Tracks[0][0];

        static bool IsEntranceWoodcutChunk(ForestGenerator owner, OverworldChunk chunk)
        {
            if (owner == null || For(owner).Trail == null) return false;
            var entrance = EntrancePoint(owner);
            var bounds = chunk.Bounds;
            var nearest = new Vector3(Mathf.Clamp(entrance.x, bounds.min.x, bounds.max.x), 0,
                Mathf.Clamp(entrance.z, bounds.min.z, bounds.max.z));
            return DistanceXZ(entrance, nearest) < EntranceWoodcutRadius;
        }

        static int EntranceWoodcutCap(ForestGenerator owner, OverworldChunk chunk, int capacity) =>
            IsEntranceWoodcutChunk(owner, chunk) ? Math.Min(1, capacity) : capacity;

        static float SurfacePopulationRadius(PopulationSetup setup)
        {
            if (IsWoodcut(setup) || setup?.name == "Fruit Tree Setup") return 4f;
            return IsForestMining(setup) ? 3f : 1.5f;
        }

        static bool SurfacePopulationBlocked(ForestGenerator owner, OverworldChunk chunk, Vector3 point, PopulationSetup setup)
        {
            float radius = SurfacePopulationRadius(setup);
            bool entranceTree = IsWoodcut(setup) && IsEntranceWoodcutChunk(owner, chunk);
            var bounds = chunk.Bounds;
            float inset = entranceTree ? 9f : 1f;
            return point.x <= bounds.min.x + inset || point.x >= bounds.max.x - inset ||
                point.z <= bounds.min.z + inset || point.z >= bounds.max.z - inset ||
                !For(owner).Mask.Allows(point.x, point.z, settings.EdgeInset) ||
                TrailBlocks(owner, point, radius) || LakeBlocks(owner, point, radius) || TownBlocks(owner, point, radius, true) ||
                (entranceTree && DistanceXZ(point, EntrancePoint(owner)) < EntranceClearRadius) ||
                (owner.RiverGenerator != null && owner.RiverGenerator.Distance(new Vector2(point.x, point.z), true) < radius + 2f);
        }

        static bool TrySurfacePopulationGround(ForestGenerator owner, OverworldChunk chunk, PopulationSetup setup,
            ref Vector3 point, NetworkEntity moving = null)
        {
            if (!chunk.IsFullyLoaded || SurfacePopulationBlocked(owner, chunk, point, setup)) return false;
            var state = For(owner);
            point.y = ForestSurfaceGround(state, point.x, point.z, out var normal);
            bool root = IsWoodcut(setup) || setup.name == "Fruit Tree Setup" || IsForestMining(setup);
            if (normal.y < (root ? .88f : .78f)) return false;
            if (root)
            {
                const float footprint = .85f;
                const float tolerance = .4f;
                if (Mathf.Abs(ForestSurfaceHeight(state, point.x + footprint, point.z) - point.y) > tolerance ||
                    Mathf.Abs(ForestSurfaceHeight(state, point.x - footprint, point.z) - point.y) > tolerance ||
                    Mathf.Abs(ForestSurfaceHeight(state, point.x, point.z + footprint) - point.y) > tolerance ||
                    Mathf.Abs(ForestSurfaceHeight(state, point.x, point.z - footprint) - point.y) > tolerance) return false;
            }
            return ForestCreatureClearance(point, checkRockOverhead: true, ignore: moving);
        }

        static bool SameForestPopulationParent(NetworkEntity entity, IPopulationFolder folder) =>
            entity != null && !entity.IsBeingDestroyed && entity.ChunkingParent == folder.Entity &&
            entity.Chunk == folder.Entity.Chunk;

        // Only surface entities still owned by their generator's persistent population folder
        // are eligible. Encounter contents and loose/player-owned objects use their own saves.
        static void RepairSavedSurfacePopulations(ForestGenerator owner, OverworldChunk chunk)
        {
            if (chunk.Entities == null) return;
            int unresolved = 0;
            var folders = chunk.Entities.Entities.Where(entity => entity != null && !entity.IsBeingDestroyed)
                .Select(entity => (IPopulationFolder)entity.GetComponent<BasicPopulationFolder>() ?? entity.GetComponent<PopulationPath>())
                .Where(folder => folder != null && IsResource(folder.Definition)).ToArray();
            foreach (var folder in folders)
                foreach (var entity in folder.Entity.Children.ToArray())
                    if (SameForestPopulationParent(entity, folder) &&
                        For(owner).Mask.Contains(entity.transform.position.x, entity.transform.position.z) &&
                        !RepairSurfacePopulationItem(owner, chunk, folder.Definition, entity, null)) unresolved++;
            RepairSavedRoadGrowthAndProduce(owner, chunk);
            if (unresolved > 0)
                MelonLogger.Msg($"FOREST_RESOURCE_PLACEMENT_REPAIR chunk={chunk.ChunkIdentifier} unresolved={unresolved}");
        }

        static bool RepairSurfacePopulationItem(ForestGenerator owner, OverworldChunk chunk, PopulationSetup setup,
            NetworkEntity entity, List<Vector3> accepted)
        {
            var current = entity.transform.position;
            if (!For(owner).Mask.Contains(current.x, current.z)) return false;
            // A saved item that found no ground spot is not searched again this session.
            string repairKey = SurfaceRepairKey(entity);
            if (unresolvedSurfaceRepairs.Contains(repairKey)) return false;
            if (!RepairSurfacePopulationItemSearch(owner, chunk, setup, entity, accepted, current))
            {
                // Only remember failures that do not depend on load timing or on sibling placement.
                if (accepted == null && chunk.IsFullyLoaded && unresolvedSurfaceRepairs.Count < 20000)
                    unresolvedSurfaceRepairs.Add(repairKey);
                return false;
            }
            return true;
        }

        static bool RepairSurfacePopulationItemSearch(ForestGenerator owner, OverworldChunk chunk, PopulationSetup setup,
            NetworkEntity entity, List<Vector3> accepted, Vector3 current)
        {
            bool woodcut = IsWoodcut(setup);
            var point = current;
            bool Spaced(Vector3 candidate) => accepted == null || accepted.All(other => DistanceXZ(candidate, other) >= 4.5f);
            bool fits = Spaced(point) && TrySurfacePopulationGround(owner, chunk, setup, ref point, entity);
            var originalBiome = woodcut ? PrimaryBiome(owner.GetGenerated(false)?.BiomeSphereManager, current)?.Biome : null;
            if (!fits)
            {
                // Search outward for a route off the trail while staying in the saved
                // chunk and, for trees, the original biome.
                for (int ring = 1; ring <= 8 && !fits; ring++)
                    for (int i = 0; i < 12 && !fits; i++)
                    {
                        float angle = (i + ring * .37f) * Mathf.PI / 6;
                        float radius = ring * 5f;
                        point = current + new Vector3(Mathf.Cos(angle) * radius, 0, Mathf.Sin(angle) * radius);
                        if (!Spaced(point) || !TrySurfacePopulationGround(owner, chunk, setup, ref point, entity)) continue;
                        fits = originalBiome == null || PrimaryBiome(owner.GetGenerated(false)?.BiomeSphereManager, point)?.Biome == originalBiome;
                    }
            }
            if (!fits) return false;
            accepted?.Add(point);
            if (woodcut) MoveWoodcutStand(entity, point);
            else if ((current - point).sqrMagnitude > .08f * .08f)
            {
                MoveSurfaceResource(entity, point);
            }
            return true;
        }
    }
}
#endif
