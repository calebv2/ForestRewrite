#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const float TreeGroveRadius = 9f;
        const float TreeGroveStandSpacing = 4.5f;
        const float TreeGroveTrailSearch = 48f;

        sealed class TreeGrove
        {
            public readonly Vector3[] Points;
            public readonly string Biome;
            public int Capacity => Points.Length;

            public TreeGrove(Vector3[] points, string biome)
            {
                Points = points;
                Biome = biome;
            }
        }

        sealed class TreeGroveCandidate
        {
            public readonly OverworldChunk Chunk;
            public readonly TreeGrove Grove;
            public readonly double Priority;
            public readonly bool Isolated;

            public TreeGroveCandidate(OverworldChunk chunk, TreeGrove grove, double priority, bool isolated)
            {
                Chunk = chunk;
                Grove = grove;
                Priority = priority;
                Isolated = isolated;
            }
        }

        static readonly Dictionary<ForestGenerator, Dictionary<OverworldChunk, TreeGrove>> forestTreeGroves =
            new Dictionary<ForestGenerator, Dictionary<OverworldChunk, TreeGrove>>();

        static void ClearTreeGroves(ForestGenerator owner) => forestTreeGroves.Remove(owner);

        static bool TryTreeGrove(ForestGenerator owner, OverworldChunk chunk, out TreeGrove grove)
        {
            grove = null;
            return owner != null && chunk != null && forestTreeGroves.TryGetValue(owner, out var plan) &&
                plan.TryGetValue(chunk, out grove);
        }

        static void PlanTreeGroves(ForestGenerator owner, ForestGeneration generation)
        {
            var plan = new Dictionary<OverworldChunk, TreeGrove>();
            forestTreeGroves[owner] = plan;
            int maxCapacity = Math.Min(4, settings.HarvestableTreesPerChunk);
            if (maxCapacity <= 0) return;

            var timer = System.Diagnostics.Stopwatch.StartNew();
            var state = For(owner);
            var candidates = new List<TreeGroveCandidate>();
            int eligible = 0;
            foreach (var chunk in LocationChunk.AllLocationChunks.OfType<OverworldChunk>())
            {
                if (!Overlaps(owner, chunk)) continue;
                var bounds = chunk.Bounds;
                if (!state.Mask.Allows(bounds.center.x, bounds.center.z, settings.EdgeInset)) continue;
                uint key = TreeGroveHash(generation.Seed, chunk.GridXIndex, chunk.GridZIndex, 0);
                var edges = generation.GetEdgesWithinChunk(chunk)
                    .Where(edge => edge.Is(EdgeType.Normal) && !edge.IsOn(SpaceType.Open)).ToArray();
                if (!TryPlanTreeGrove(owner, generation, chunk, edges, key, EntranceWoodcutCap(owner, chunk, maxCapacity), out var candidate)) continue;
                eligible++;

                // Thin out open meadows and isolated stands before ranking by route access.
                if (candidate.Grove.Biome == "Open Woods Biome" && TreeGroveHash(key, 0, 0, 11) % 4 != 0) continue;
                if (candidate.Isolated && TreeGroveHash(key, 0, 0, 12) % 5 != 0) continue;
                candidates.Add(candidate);
            }

            // Rank per 3×3 chunk block so forest roads gain accessible stands without
            // creating one long cluster or concentrating selection around a single entrance.
            var blocks = candidates.GroupBy(candidate => new Vector2Int(
                Mathf.FloorToInt(candidate.Chunk.GridXIndex / 3f), Mathf.FloorToInt(candidate.Chunk.GridZIndex / 3f)));
            var ranked = blocks.SelectMany(block => block.OrderBy(candidate => candidate.Priority)
                .ThenBy(candidate => candidate.Chunk.GridXIndex).ThenBy(candidate => candidate.Chunk.GridZIndex)
                .Take(3).Select((candidate, nearby) => new { Candidate = candidate, Nearby = nearby })).ToArray();
            int goal = (eligible + 1) / 3;
            foreach (var entry in ranked.OrderBy(entry => entry.Nearby * .65 + entry.Candidate.Priority)
                .ThenBy(entry => entry.Candidate.Chunk.GridXIndex).ThenBy(entry => entry.Candidate.Chunk.GridZIndex).Take(goal))
                plan.Add(entry.Candidate.Chunk, entry.Candidate.Grove);

            string distribution = string.Join("; ", plan.Values.GroupBy(grove => grove.Biome)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key}:{group.Count()}/{group.Sum(grove => grove.Capacity)}"));
            MelonLogger.Msg($"FOREST_TREE_GROVES_READY eligible={eligible} target={goal} selected={plan.Count} stands={plan.Values.Sum(grove => grove.Capacity)} planMs={timer.ElapsedMilliseconds} biomes(groves/stands)=[{distribution}]");
        }

        static bool TryPlanTreeGrove(ForestGenerator owner, ForestGeneration generation, OverworldChunk chunk,
            Edge[] edges, uint key, int maxCapacity, out TreeGroveCandidate candidate)
        {
            candidate = null;
            var bounds = chunk.Bounds;
            var terrain = For(owner).Terrain;
            var manager = generation.BiomeSphereManager;
            bool nearEntrance = IsEntranceWoodcutChunk(owner, chunk);
            int firstAnchor = (int)(key % 9);
            var pocket = new List<Vector3>(4);
            for (int i = 0; i < 9; i++)
            {
                int cell = (firstAnchor + i) % 9;
                float x = bounds.center.x + bounds.size.x * ((cell % 3 - 1) * .22f +
                    (TreeGroveUnit(key, cell, 0, 1) - .5f) * .10f);
                float z = bounds.center.z + bounds.size.z * ((cell / 3 - 1) * .22f +
                    (TreeGroveUnit(key, cell, 0, 2) - .5f) * .10f);
                if (!TryTreeGroveGround(owner, terrain, bounds, x, z, nearEntrance, out var center)) continue;
                string biome = PrimaryBiome(manager, center)?.Biome?.name;
                if (biome == null || biome == "Great Mushroom Biome" || biome == "Deadwood Biome") continue;

                float trailDistance = TreeGroveTrailDistance(owner, center);
                float edgeDistance = TreeGroveNativeEdgeDistance(edges, center);
                if (edgeDistance < 4) continue;
                bool trailside = trailDistance >= 7 && trailDistance <= 38;
                bool nativePathside = edgeDistance <= 38;
                bool isolated = !trailside && !nativePathside;
                float weight = trailside ? 4f : nativePathside ? 2.7f : .65f;
                if (biome == "Open Woods Biome") weight *= .42f;
                double priority = -Math.Log(TreeGroveUnit(key, cell, 0, 3)) / weight;
                if (candidate != null && priority >= candidate.Priority) continue;

                int desired = Math.Min(maxCapacity, 2 + (int)(TreeGroveHash(key, cell, 0, 4) % 3));
                if (biome == "Open Woods Biome") desired = Math.Min(2, desired);
                float direction = TreeGroveUnit(key, cell, 0, 5) * Mathf.PI * 2;
                pocket.Clear();
                pocket.Add(center);
                for (int slot = 0; slot < 8 && pocket.Count < desired; slot++)
                {
                    float angle = direction + slot * Mathf.PI / 4;
                    float offset = Mathf.Lerp(5.5f, TreeGroveRadius, TreeGroveUnit(key, cell, slot, 6));
                    if (!TryTreeGroveGround(owner, terrain, bounds, x + Mathf.Cos(angle) * offset,
                        z + Mathf.Sin(angle) * offset, nearEntrance, out var point)) continue;
                    if (Mathf.Abs(point.y - center.y) > 3.5f || pocket.Any(previous => DistanceXZ(previous, point) < TreeGroveStandSpacing) ||
                        PrimaryBiome(manager, point)?.Biome?.name != biome || TreeGroveNativeEdgeDistance(edges, point) < 4) continue;
                    pocket.Add(point);
                }
                if (pocket.Count < Math.Min(2, maxCapacity)) continue;
                candidate = new TreeGroveCandidate(chunk, new TreeGrove(pocket.ToArray(), biome), priority, isolated);
            }
            return candidate != null;
        }

        static bool TryTreeGroveGround(ForestGenerator owner, TerrainInfo terrain, Bounds bounds, float x, float z, bool nearEntrance,
            out Vector3 point)
        {
            point = default;
            if (nearEntrance && DistanceXZ(new Vector3(x, 0, z), EntrancePoint(owner)) < EntranceClearRadius) return false;
            float inset = nearEntrance ? 11f : 2f;
            if (x < bounds.min.x + inset || x > bounds.max.x - inset || z < bounds.min.z + inset || z > bounds.max.z - inset ||
                !For(owner).Mask.Allows(x, z, settings.EdgeInset + 5)) return false;
            float height = terrain.GetHeightAndNormalAtPosition(x, z, out var normal);
            if (!(normal.y >= .88f)) return false;
            const float footprint = .85f;
            const float maxRimHeight = .40f;
            if (Mathf.Abs(terrain.GetHeightAtPosition(x + footprint, z) - height) > maxRimHeight ||
                Mathf.Abs(terrain.GetHeightAtPosition(x - footprint, z) - height) > maxRimHeight ||
                Mathf.Abs(terrain.GetHeightAtPosition(x, z + footprint) - height) > maxRimHeight ||
                Mathf.Abs(terrain.GetHeightAtPosition(x, z - footprint) - height) > maxRimHeight) return false;
            point = new Vector3(x, height, z);
            return !TownBlocks(owner, point, 3) && !TrailBlocks(owner, point, 4.5f) &&
                !ReservedExplorationPlacement(owner, point, 4, null) &&
                (owner.RiverGenerator == null || owner.RiverGenerator.Distance(new Vector2(x, z), true) >= 8);
        }

        static float TreeGroveTrailDistance(ForestGenerator owner, Vector3 point)
        {
            var trail = For(owner).Trail;
            if (trail == null) return float.PositiveInfinity;
            float distance = TrailDistance(trail, point.x, point.z, out _, includeExit: true);
            distance = Mathf.Min(distance, trail.Mountain?.Trace.Distance(point, TreeGroveTrailSearch) ?? float.PositiveInfinity);
            distance = Mathf.Min(distance, trail.MountainBranch?.Trace.Distance(point, TreeGroveTrailSearch) ?? float.PositiveInfinity);
            return Mathf.Min(distance, trail.PondTrail?.Trace.Distance(point, TreeGroveTrailSearch) ?? float.PositiveInfinity);
        }

        static float TreeGroveNativeEdgeDistance(Edge[] edges, Vector3 point)
        {
            float best = float.PositiveInfinity;
            var ground = new Vector2(point.x, point.z);
            foreach (var edge in edges)
            {
                var offset = ground - edge.A.Position;
                var direction = edge.B.Position - edge.A.Position;
                float length = direction.sqrMagnitude;
                if (length <= .001f) continue;
                float t = Mathf.Clamp01(Vector2.Dot(offset, direction) / length);
                best = Mathf.Min(best, (offset - direction * t).sqrMagnitude);
            }
            return Mathf.Sqrt(best);
        }

        static float TreeGroveUnit(uint seed, int x, int z, int stream) =>
            ((TreeGroveHash(seed, x, z, stream) & 0x007fffffu) + 1) / 8388609f;

        static uint TreeGroveHash(uint seed, int x, int z, int stream)
        {
            unchecked
            {
                uint value = seed ^ (uint)x * 0x9e3779b9u ^ (uint)z * 0x85ebca6bu ^ (uint)stream * 0xc2b2ae35u;
                value ^= value >> 16;
                value *= 0x7feb352du;
                value ^= value >> 15;
                value *= 0x846ca68bu;
                return value ^ (value >> 16);
            }
        }
    }
}
#endif
