#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using ATT.Saving;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const uint DeathFernHash = 37642, MotherFernHash = 65004, VineAttackFernHash = 24402;
        const uint MotherFernSeedSprayHash = 26710, PlantedDeathFernSeedHash = 40824;
        const int PoisonPlantsPerChunk = 1, PoisonPlantsPerNeighborhood = 2;

        static readonly int[] poisonNeighborhoodCounts = new int[9];
        static readonly Dictionary<Chunk, int> countedForestPoisonPlants = new Dictionary<Chunk, int>();
        static readonly Dictionary<Chunk, int> trackedForestPoisonPlants = new Dictionary<Chunk, int>();
        static int forestPoisonFrame = -1;

        static bool IsForestPoisonPlant(uint hash) =>
            hash == DeathFernHash || hash == MotherFernHash || hash == VineAttackFernHash;

        static bool IsNativePoisonPopulation(PopulationSample sample) =>
            sample.Definition.Hash == 11980 || sample.Definition.Hash == 8440;

        static bool AmbientPoisonHabitat(int gridX, int gridZ, uint hash)
        {
            int cell = (gridX ^ (gridZ >> 1)) & 3;
            return hash == MotherFernHash ? cell == 0 : cell < 2;
        }

        static bool AmbientPoisonHasRoom(OverworldChunk chunk, uint hash) => chunk != null &&
            AmbientPoisonHabitat(chunk.GridXIndex, chunk.GridZIndex, hash) && ForestPoisonHasRoom(chunk);

        static bool ForestPoisonHasRoom(OverworldChunk origin) => ForestPoisonHasRoomIgnoringLocal(origin, 0);

        static bool ForestPoisonHasRoomIgnoringLocal(OverworldChunk origin, int ignoredLocal)
        {
            bool changed = crowdFrame != Time.frameCount;
            RefreshCrowd();
            if (changed || forestPoisonFrame != Time.frameCount)
            {
                forestPoisonFrame = Time.frameCount;
                countedForestPoisonPlants.Clear();
                trackedForestPoisonPlants.Clear();
                foreach (var member in crowdSnapshot)
                {
                    var entity = member.Entity;
                    if (entity == null || entity.IsBeingDestroyed || entity.Chunk == null ||
                        !IsForestPoisonPlant(entity.Prefab?.Hash ?? 0)) continue;
                    trackedForestPoisonPlants.TryGetValue(entity.Chunk, out int previous);
                    trackedForestPoisonPlants[entity.Chunk] = previous + 1;
                }
            }

            if (ForestPoisonCount(origin) - ignoredLocal >= PoisonPlantsPerChunk) return false;
            Array.Clear(poisonNeighborhoodCounts, 0, poisonNeighborhoodCounts.Length);
            var bounds = origin.Bounds;
            for (int dx = -2; dx <= 2; dx++)
            for (int dz = -2; dz <= 2; dz++)
            {
                if (dx == 0 && dz == 0) continue;
                var neighbor = LocationChunkHelper.GetOverworldChunkAtPosition(bounds.center +
                    new Vector3(dx * bounds.size.x, 0, dz * bounds.size.z));
                if (neighbor == null || !neighbor.IsLoaded || neighbor.GridXIndex != origin.GridXIndex + dx ||
                    neighbor.GridZIndex != origin.GridZIndex + dz) continue;
                int count = ForestPoisonCount(neighbor);
                if (count == 0) continue;

                // A plant also uses up a slot in all overlapping windows around its chunk.
                for (int x = Math.Max(-1, dx - 1); x <= Math.Min(1, dx + 1); x++)
                for (int z = Math.Max(-1, dz - 1); z <= Math.Min(1, dz + 1); z++)
                    if ((poisonNeighborhoodCounts[(x + 1) * 3 + z + 1] += count) >= PoisonPlantsPerNeighborhood) return false;
            }
            return true;
        }

        static int ForestPoisonCount(OverworldChunk chunk)
        {
            if (countedForestPoisonPlants.TryGetValue(chunk, out int count)) return count;
            trackedForestPoisonPlants.TryGetValue(chunk, out count);
            if (chunk.Entities != null)
            {
                // Germinated projectile or player seeds are native chunk roots,
                // outside the forest ecosystem folders and encounter samples.
                foreach (var entity in chunk.Entities.Entities)
                {
                    if (entity == null || entity.IsBeingDestroyed || crowdSeen.Contains(entity)) continue;
                    uint hash = entity.Prefab?.Hash ?? 0;
                    if (hash == PlantedDeathFernSeedHash || IsForestPoisonPlant(hash)) count++;
                }
            }
            countedForestPoisonPlants[chunk] = count;
            return count;
        }

        static void InstallForestPoisonHooks(HarmonyLib.Harmony harmony)
        {
            var spawn = Method(typeof(SpawnerBase), "Spawn", new[] { typeof(NetworkPrefab), typeof(int) });
            harmony.Patch(spawn, prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(ForestFernSeedPrefix)),
                postfix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(ForestFernSeedPostfix)));
            Patch(harmony, typeof(Chunk), "ContentIsFullyLoaded", null, nameof(ForestPoisonContentLoaded));
        }

        static void ForestPoisonContentLoaded(Chunk chunk)
        {
            if (!ready || sceneryWorkerMode || !NetworkSceneManager.IsServer || !(chunk is OverworldChunk overworld) ||
                !(chunk.ProceduralStreamer is ForestChunk forestChunk) || !forestChunk.Forests.Any(owner => Modified(owner) && Overlaps(owner, overworld))) return;

            // BasicPopulationFolder adopts its saved children on the next server tick.
            AltaCoroutine.DelayCall(() =>
            {
                try
                {
                    int removed = TrimForestAmbientPoison(overworld);
                    if (removed > 0) MelonLogger.Msg($"FOREST_REWRITE_TRIMMED_AMBIENT_FERNS chunk={chunk.ChunkIdentifier} removed={removed}");
                }
                catch (Exception error) { MelonLogger.Warning($"FOREST_REWRITE_TRIM_AMBIENT_FERNS_FAILED chunk={chunk.ChunkIdentifier}: {error.Message}"); }
            });
        }

        static int TrimForestAmbientPoison(OverworldChunk chunk)
        {
            if (chunk == null || !chunk.IsFullyLoaded || chunk.Entities == null || forestEnemySetup == null ||
                forestPopulationPrefab == null || !(chunk.ProceduralStreamer is ForestChunk forestChunk)) return 0;
            var owners = forestChunk.Forests.Where(Modified).ToArray();
            if (owners.Length == 0) return 0;

            var candidates = new List<NetworkEntity>();
            foreach (var anchor in chunk.Entities.Entities)
            {
                if (anchor == null || anchor.IsBeingDestroyed || anchor.Prefab?.Hash != forestPopulationPrefab.Hash ||
                    !(anchor.GetComponent<BasicPopulationFolder>() is BasicPopulationFolder folder) ||
                    folder.Definition?.Hash != forestEnemySetup.Hash || !populations.Contains(folder.Population)) continue;

                foreach (var entity in anchor.Children)
                {
                    if (entity == null || entity.IsBeingDestroyed || entity.Chunk != chunk || entity.ChunkingParent != anchor ||
                        !IsForestPoisonPlant(entity.Prefab?.Hash ?? 0) ||
                        (entity.Prefab.SaveMode != SaveMode.Child && entity.Prefab.SaveMode != SaveMode.Ignore) ||
                        entity.GetComponent<BasicPopulationItem>()?.Population != folder.Population) continue;
                    var point = entity.transform.position;
                    if (owners.Any(owner => For(owner).Mask.Allows(point.x, point.z, settings.EdgeInset))) candidates.Add(entity);
                }
            }
            if (candidates.Count == 0) return 0;

            crowdFrame = -1;
            int keep = ForestPoisonHasRoomIgnoringLocal(chunk, candidates.Count) ? 1 : 0;
            var ordered = candidates.OrderBy(e => e.Identifier).ToArray();
            var retained = ordered.FirstOrDefault(entity => owners.Any(owner =>
                For(owner).Mask.Allows(entity.transform.position.x, entity.transform.position.z, settings.EdgeInset) &&
                !TrailBlocks(owner, entity.transform.position, 2f)));
            int removed = 0;
            foreach (var entity in ordered)
            {
                if (keep > 0 && entity == retained) continue;
                entity.SceneDestroy();
                removed++;
            }
            if (removed > 0)
            {
                crowdFrame = -1;
                forestPoisonFrame = -1;
            }
            return removed;
        }

        static bool ForestFernSeedPrefix(SpawnerBase __instance, NetworkPrefab prefab, out bool __state)
        {
            __state = false;
            if (!ready || !NetworkSceneManager.IsServer || prefab?.Hash != PlantedDeathFernSeedHash ||
                __instance.Entity?.Prefab?.Hash != MotherFernSeedSprayHash) return true;
            var point = __instance.ForcePosition ?? __instance.transform.position;
            var chunk = LocationChunkHelper.GetOverworldChunkAtPosition(point);
            if (!(chunk?.ProceduralStreamer is ForestChunk forestChunk)) return true;
            var forest = forestChunk.Forests.FirstOrDefault(owner =>
                Modified(owner) && For(owner).Mask.Allows(point.x, point.z, settings.EdgeInset));
            if (forest == null) return true;

            __state = !TrailBlocks(forest, point, 2f) && ForestPoisonHasRoom(chunk);
            return __state;
        }

        static void ForestFernSeedPostfix(bool __state)
        {
            if (__state) forestPoisonFrame = -1;
        }
    }
}
#endif
