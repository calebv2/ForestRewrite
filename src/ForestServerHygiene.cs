#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using UnityEngine;

namespace ForestRewrite
{
    // Server memory and chunk-load cost controls.
    // ConditionalWeakTable keeps keys and values alive under the server's Boehm GC, so mob
    // tracking uses plain collections pruned on sample destroy and on a timer. Scene-wide
    // FindObjectsOfType scans are shared across every check in one frame.
    public sealed partial class ForestRewriteMod
    {
        sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
        {
            internal static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();
            public bool Equals(T a, T b) => ReferenceEquals(a, b);
            public int GetHashCode(T value) => RuntimeHelpers.GetHashCode(value);
        }

        const float MobTrackingPruneSeconds = 30f;
        static float nextMobTrackingPrune;

        static void NativeSampleDestroyed(PopulationSample __instance)
        {
            if (__instance == null) return;
            bool tracked = nativeSamples.Remove(__instance);
            nativeSpawnPending.Remove(__instance);
            __instance.NewEntitySpawned -= NativeCreatureSpawned;
            foreach (var entity in __instance.SpawnedEntities.Keys)
                if (entity is object && nativeMobHomes.TryGetValue(entity, out var home) && ReferenceEquals(home, __instance))
                    nativeMobHomes.Remove(entity);
            if (tracked) crowdFrame = -1;
        }

        static readonly List<NetworkEntity> pruneScratch = new List<NetworkEntity>();
        static void PruneForestMobTracking()
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextMobTrackingPrune) return;
            nextMobTrackingPrune = now + MobTrackingPruneSeconds;

            pruneScratch.Clear();
            foreach (var pair in nativeMobHomes)
                if (pair.Key == null || pair.Key.IsBeingDestroyed || pair.Value == null || pair.Value.Chunk == null ||
                    !nativeSamples.Contains(pair.Value))
                    pruneScratch.Add(pair.Key);
            foreach (var entity in pruneScratch) nativeMobHomes.Remove(entity);

            pruneScratch.Clear();
            foreach (var entity in recordedMobDeaths)
                if (entity == null || entity.IsBeingDestroyed) pruneScratch.Add(entity);
            foreach (var entity in pruneScratch) recordedMobDeaths.Remove(entity);
            pruneScratch.Clear();

            // Samples whose chunk unloaded without a Destroy call (defensive). A chunk that is
            // still loading is not unloaded: only drop samples whose chunk finished unloading.
            nativeSamples.RemoveWhere(sample => sample == null || !OurNativePopulation(sample) ||
                (sample.Chunk is LocationChunk chunk ? chunk.IsFullyUnloaded : sample.IsInitialized));

            var stale = wildlifeNext.Keys.Where(chunk => chunk == null || chunk.IsFullyUnloaded).ToList();
            foreach (var chunk in stale) wildlifeNext.Remove(chunk);
        }

        // One scene scan per frame, shared by every coverage, creator and resource check.
        static int sceneScanFrame = -1;
        static BasicPopulationFolder[] sceneFolders = Array.Empty<BasicPopulationFolder>();
        static PopulationPath[] scenePaths = Array.Empty<PopulationPath>();
        static int coreScanFrame = -1;
        static GenerationCore[] sceneCores = Array.Empty<GenerationCore>();
        static int entityScanFrame = -1;
        static NetworkEntity[] sceneEntities = Array.Empty<NetworkEntity>();
        // A spawn this frame is not in the cached scan yet; remember it so the same frame
        // never creates a second folder for the same chunk and definition.
        static readonly HashSet<(Chunk, PopulationSetup)> folderRequestsThisFrame = new HashSet<(Chunk, PopulationSetup)>();
        static int folderRequestFrame = -1;

        static void RefreshFolderScan()
        {
            if (sceneScanFrame == Time.frameCount) return;
            sceneScanFrame = Time.frameCount;
            sceneFolders = UnityEngine.Object.FindObjectsOfType<BasicPopulationFolder>();
            scenePaths = UnityEngine.Object.FindObjectsOfType<PopulationPath>();
        }

        static void InvalidateSceneScans()
        {
            sceneScanFrame = -1;
            coreScanFrame = -1;
            entityScanFrame = -1;
        }

        static bool ChunkHasPopulationFolder(Chunk chunk, Func<PopulationSetup, bool> definition, bool includePaths)
        {
            RefreshFolderScan();
            foreach (var folder in sceneFolders)
                if (folder != null && folder.Entity != null && folder.Entity.Chunk == chunk && definition(folder.Definition)) return true;
            if (includePaths)
                foreach (var path in scenePaths)
                    if (path != null && path.Entity != null && path.Entity.Chunk == chunk && path.Edge != null && definition(path.Definition)) return true;
            return false;
        }

        static bool ClaimFolderRequest(Chunk chunk, PopulationSetup definition)
        {
            if (folderRequestFrame != Time.frameCount)
            {
                folderRequestFrame = Time.frameCount;
                folderRequestsThisFrame.Clear();
            }
            return folderRequestsThisFrame.Add((chunk, definition));
        }

        static GenerationCore[] SceneGenerationCores()
        {
            if (coreScanFrame != Time.frameCount)
            {
                coreScanFrame = Time.frameCount;
                sceneCores = UnityEngine.Object.FindObjectsOfType<GenerationCore>();
            }
            return sceneCores;
        }

        static NetworkEntity[] SceneNetworkEntities()
        {
            if (entityScanFrame != Time.frameCount)
            {
                entityScanFrame = Time.frameCount;
                sceneEntities = UnityEngine.Object.FindObjectsOfType<NetworkEntity>();
            }
            return sceneEntities;
        }

        static readonly Dictionary<string, string> cleanPrefabNames = new Dictionary<string, string>();
        static string CleanPrefabName(NetworkEntity entity)
        {
            string raw = entity.Prefab?.name ?? entity.name;
            if (!cleanPrefabNames.TryGetValue(raw, out var clean))
            {
                clean = System.Text.RegularExpressions.Regex.Replace(raw, @"^\d+ - |\(Clone\)$", "");
                if (cleanPrefabNames.Count < 4096) cleanPrefabNames[raw] = clean;
            }
            return clean;
        }

        // Saved surface items that could not be placed are not searched again this session.
        static readonly HashSet<string> unresolvedSurfaceRepairs = new HashSet<string>();
        static string SurfaceRepairKey(NetworkEntity entity) =>
            FormattableString.Invariant($"{entity.Prefab?.Hash}|{entity.transform.position.x:F1}|{entity.transform.position.z:F1}");
    }
}
#endif
