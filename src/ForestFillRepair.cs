using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Static;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly SemaphoreSlim forestFillWorkers = new SemaphoreSlim(2, 2);

        sealed class ForestFillGrid
        {
            public int MinX, MinZ, MaxX, MaxZ;
            public float Step;
            public bool[,] Included;
            public double PlanningMilliseconds;
        }

        static async Task<ForestFillGrid> PrepareForestFillGrid(ForestGeneration forest, Bounds bounds,
            Vector3 terrainOffset, CancellationToken cancellation)
        {
            float step = settings.FillSpacing;
            var grid = new ForestFillGrid
            {
                MinX = Mathf.CeilToInt(bounds.min.x / step), MinZ = Mathf.CeilToInt(bounds.min.z / step),
                MaxX = (int)(bounds.max.x / step) + 1, MaxZ = (int)(bounds.max.z / step) + 1,
                Step = step
            };
            grid.Included = new bool[grid.MaxX - grid.MinX, grid.MaxZ - grid.MinZ];

            // The completed node grid is read-only. Capture the terrain offset here so
            // the worker never calls the native Unity terrain singleton in ClosestNode.
            var nodes = Get<HashSet<Node>[,]>(forest, "sortedNodes");
            uint groupSizeX = Get<uint>(forest, "groupSizeX"), groupSizeZ = Get<uint>(forest, "groupSizeZ");
            var timer = Stopwatch.StartNew();
            await forestFillWorkers.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                await Task.Run(() =>
                {
                    for (int x = grid.MinX; x < grid.MaxX; x++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        for (int z = grid.MinZ; z < grid.MaxZ; z++)
                        {
                            var point = new Vector2(x * step, z * step);
                            if (!forest.Contains(point)) continue;
                            int gx = (int)((point.x - terrainOffset.x) / groupSizeX);
                            int gz = (int)((point.y - terrainOffset.z) / groupSizeZ);
                            grid.Included[x - grid.MinX, z - grid.MinZ] = IsOpenForestFillPoint(nodes[gx, gz], point);
                        }
                    }
                }, cancellation).ConfigureAwait(false);
                grid.PlanningMilliseconds = timer.Elapsed.TotalMilliseconds;
                return grid;
            }
            finally { forestFillWorkers.Release(); }
        }

        static bool IsOpenForestFillPoint(HashSet<Node> nodes, Vector2 point)
        {
            // Match ForestGeneration.ClosestNode's native enumeration and early exit.
            // An unrestricted point need not resolve the nearest node for the fill pass.
            float closestDistance = float.MaxValue;
            foreach (var node in nodes)
            {
                float distance = (node.Position - point).sqrMagnitude;
                if (!(distance < closestDistance)) continue;
                closestDistance = distance;
                if (distance < node.Radius * node.Radius)
                    return node.IsOn(SpaceType.Open);
            }
            return true;
        }

        static async Task FillForestChunk(ForestFill fill, ForestGenerator owner, ForestGeneration forest,
            LocationChunk chunk, InstructionSet instructions, ForestFillGrid grid, CancellationToken cancellation)
        {
            Set(fill, "<Forest>k__BackingField", forest);
            var set = Get<ForestFillSet>(fill, "fillSet");
            int seed = unchecked((int)(forest.Seed + 321) + grid.MinX * 2233 + grid.MinZ * 233
                + grid.MaxX * 23 + grid.MaxZ * 7);
            var pending = new List<SpawnParameters>();
            var terrain = For(owner).Terrain;
            var timer = Stopwatch.StartNew();
            for (int x = grid.MinX; x < grid.MaxX; x++)
            {
                var setup = new ForestFillCore.Setup(new System.Random(unchecked(seed + (x - grid.MinX) * 7919)), forest);
                for (int z = grid.MinZ; z < grid.MaxZ; z++)
                {
                    if (!grid.Included[x - grid.MinX, z - grid.MinZ]) continue;
                    if (timer.Elapsed.TotalMilliseconds >= 1.5)
                    {
                        RecordForestWork("sample", timer.Elapsed.TotalMilliseconds);
                        // Resume through Unity's context on the next update without waiting for a timer tick.
                        await Task.Yield();
                        cancellation.ThrowIfCancellationRequested();
                        timer.Restart();
                    }
                    var position = new Vector2(x * grid.Step, z * grid.Step);
                    setup.SpawnModifiers = set.SpawnModifiers;
                    float fail = (float)setup.Random.NextDouble() * (set.MaximumFailScore - set.MinimumFailScore)
                        + set.MinimumFailScore + Mathf.Epsilon;
                    float score = 1;
                    var edge = new PointEdge { point = position };
                    if (setup.SpawnModifiers.Process(setup, ref edge, fail, ref score))
                    {
                        float height = terrain.GetHeightAndNormalAtPosition(position.x, position.y, out var normal);
                        var point = new PointNormal(edge, height, normal);
                        if (setup.SpawnModifiers.Process(setup, ref point, fail, ref score))
                        {
                            var parameters = new SpawnParameters(forest, point, new SpawnData(point.biome?.Generated));
                            if (setup.SpawnModifiers.Process(setup, ref parameters, fail, ref score)
                                && !LakeBlocks(owner, parameters.position) && KeepMushroomScenery(forest, chunk, parameters))
                                pending.Add(parameters);
                        }
                    }
                }
            }
            fill.AddInstructions(instructions, pending);
        }
    }
}
