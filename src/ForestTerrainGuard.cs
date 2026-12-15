using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Alta.Forests;
using Alta.Networking;
using Alta.Static;
using MelonLoader;
using UnityEngine;
using Path = System.IO.Path;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // GenerateTerrain catches its own exceptions. Require the first full terrain
        // write to reach the game heightmap before placing any of our overlays.
        sealed class TerrainWrite
        {
            internal ForestGenerator Owner;
            internal TerrainAccess Expected, Pending;
            internal bool Applied, InvalidData;
            internal string Failure;
        }
        static readonly AsyncLocal<TerrainWrite> baseTerrainWrite = new AsyncLocal<TerrainWrite>();

        static void CheckBaseHeights(ForestGenerator forest, TerrainAccess access)
        {
            var write = baseTerrainWrite.Value;
            if (write == null || write.Applied || !ReferenceEquals(write.Owner, forest)) return;
            var expected = write.Expected;
            if (!forest || !Modified(forest) || access.Terrain != expected.Terrain)
                throw new OperationCanceledException("Forest terrain changed during generation.");
            void Invalid(string reason)
            {
                write.InvalidData = true;
                write.Failure = reason;
                throw new InvalidDataException(reason);
            }
            var values = access.Heights;
            if (values == null || access.HeightsWidth < 2 || access.HeightsHeight < 2 ||
                access.X != expected.X || access.Y != expected.Y ||
                access.HeightsWidth != expected.HeightsWidth || access.HeightsHeight != expected.HeightsHeight ||
                values.GetLength(0) != expected.HeightsHeight || values.GetLength(1) != expected.HeightsWidth)
                Invalid($"Invalid forest terrain rectangle ({access.X},{access.Y}) {access.HeightsWidth}x{access.HeightsHeight}, expected ({expected.X},{expected.Y}) {expected.HeightsWidth}x{expected.HeightsHeight}");
            bool nonzero = false;
            foreach (float value in values)
            {
                if (float.IsNaN(value) || float.IsInfinity(value)) Invalid("Forest heightmap contains non-finite samples.");
                if (value > 0) nonzero = true;
            }
            if (!nonzero) Invalid("Forest heightmap contains no positive heights.");
            write.Pending = access;
        }

        static void HeightApplied(TerrainAccess __instance)
        {
            var write = baseTerrainWrite.Value;
            if (write == null || write.Applied || !ReferenceEquals(write.Pending, __instance)) return;
            var data = __instance.Terrain.TerrainData;
            float height = data.size.y;
            // Unity stores terrain heights at a lower precision than the cache.
            for (int row = 1; row <= 5; row++)
                for (int col = 1; col <= 5; col++)
                {
                    int x = col * __instance.HeightsWidth / 6, z = row * __instance.HeightsHeight / 6;
                    float expected = Mathf.Clamp01(__instance.Heights[z,x]) * height;
                    float actual = data.GetHeight(__instance.X + x, __instance.Y + z);
                    if (!(Mathf.Abs(actual - expected) <= height / 8192f))
                    {
                        write.Failure = $"Forest height readback failed at {__instance.X+x},{__instance.Y+z}: expected {expected:F2} m, read {actual:F2} m";
                        throw new InvalidDataException(write.Failure);
                    }
                }
            write.Applied = true;
            write.Pending = null;
        }

        static async Task GenerateVerifiedTerrain(ForestGenerator forest, ForestGeneration generation, int seed)
        {
            var state = For(forest);
            // Match the native GenerateTerrain coordinate conversion without
            // allocating another copy of the height and splat arrays.
            var bounds = generation.Bounds;
            bounds.center -= forest.transform.position;
            var expected = state.Terrain.GetSegment(bounds, false, false);
#if FOREST_CLIENT
            var manager = CacheManager.Instance;
            var server = JoinedServerInfo.Current;
            var scene = NetworkSceneManager.Current;
            void CheckWorld()
            {
                if (!forest || !states.TryGetValue(forest, out var active) || active != state ||
                    !ReferenceEquals(manager, CacheManager.Instance) || !ReferenceEquals(server, JoinedServerInfo.Current) ||
                    !ReferenceEquals(scene, NetworkSceneManager.Current))
                    throw new OperationCanceledException("Forest connection changed during terrain load.");
            }
#endif
            int attempt = 0;
            while (true)
            {
                attempt++;
                var write = new TerrainWrite { Owner = forest, Expected = expected };
                var previousOwner = terrainScope.Value;
                var previousWrite = baseTerrainWrite.Value;
                terrainScope.Value = forest;
                baseTerrainWrite.Value = write;
                try { await (Task)Call(forest, "GenerateTerrain", generation); }
                finally { terrainScope.Value = previousOwner; baseTerrainWrite.Value = previousWrite; }
#if FOREST_CLIENT
                CheckWorld();
#endif
                if (write.Applied)
                {
                    MelonLogger.Msg($"FOREST_TERRAIN_APPLIED seed={seed} grid={expected.HeightsWidth}x{expected.HeightsHeight} attempt={attempt}");
                    return;
                }
                string failure = write.Failure ?? "The game did not apply the forest terrain.";
#if FOREST_CLIENT
                // Retry a missing or unreadable cache once. Never replay overlays or
                // a partial height write, or discard a verified copy of server data.
                if (attempt == 1 && write.Pending == null && manager is ClientCacheManager && server?.ConnectionInfo != null)
                {
                    string name = TerrainCacheName(forest.Cache, seed);
                    string path = Path.Combine(Alta.Utilities.AltaIO.CacheFolder.Path, name);
                    bool verified = !string.IsNullOrEmpty(state.Layout.TerrainSha256);
                    if (verified && write.InvalidData) throw new InvalidDataException("Server terrain data is invalid. " + failure);
                    MelonLogger.Warning($"FOREST_TERRAIN_RETRY seed={seed} reason={failure}");
                    if (!verified && File.Exists(path) && (write.InvalidData || !IsCompleteForestCache(path)))
                    {
                        await manager.CleanCache(name);
                        CheckWorld();
                    }
                    await VerifyTerrainCache(forest, state.Layout, seed);
                    CheckWorld();
                    continue;
                }
#endif
                throw new InvalidDataException($"Cannot finish Forest Rewrite for seed {seed}. {failure} Check the server terrain cache before reconnecting.");
            }
        }

        // Ordinary forests use a single native TerrainData. The baked trial has a
        // separate visual surface and intentionally never enters this method.
        static void SynchronizeForestTerrain(State state)
        {
            var info = state.Terrain;
            var data = info.TerrainData;
            var renderer = info.GetComponent<Terrain>();
            var collider = info.GetComponent<TerrainCollider>();
            if (!data || !renderer || !collider) throw new InvalidOperationException("Missing native forest terrain or collider.");
            bool repaired = renderer.terrainData != data || collider.terrainData != data;
            if (renderer.terrainData != data) renderer.terrainData = data;
            if (collider.terrainData != data) collider.terrainData = data;
            data.SyncHeightmap();
            if (renderer.isActiveAndEnabled) renderer.Flush();
            Physics.SyncTransforms();
            if (renderer.terrainData != data || collider.terrainData != data)
                throw new InvalidOperationException("Forest terrain and collision use different heightmaps.");
            MelonLogger.Msg($"FOREST_TERRAIN_SYNC resolution={data.heightmapResolution} repairedBindings={repaired} collider={collider.enabled}");
        }
    }
}
