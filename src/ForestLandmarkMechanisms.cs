#if !FOREST_CLIENT
using System;
using System.Linq;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string DomeMechanism = "Turabada Hub Dynamic";
        const string ShaftMechanism = "Descent Shaft Gcore Elevator Dynamic";

        static int ReconcileLandmarkMechanism(GenerationCore core)
        {
            string expected;
            if (core.name.StartsWith("Descent Shaft Gcore", StringComparison.Ordinal)) expected = ShaftMechanism;
            else if (core.name.StartsWith("Turabada Hub GCore", StringComparison.Ordinal)) expected = DomeMechanism;
            else return 0;

            // Use the native generator's position and prefab pipeline, including the elevator's saved crank state.
            using (RandomState.Push(core.Seed))
            {
                var part = core.GetComponentsInChildren<SpawnerPart>(true).FirstOrDefault(spawner =>
                    Get<ObjectPipeline>(spawner, "prefab").Get(core.SpawnData, spawner.name) is NetworkPrefab prefab &&
                    (prefab.name == expected || prefab.name.EndsWith(" - " + expected, StringComparison.Ordinal)));
                if (part == null) throw new InvalidOperationException("No native spawner for " + expected);
                var mechanism = core.Chunk.Entities.Entities.FirstOrDefault(entity => entity != null && !entity.IsBeingDestroyed &&
                    NativePrefabName(entity) == expected && (entity.transform.position - part.transform.position).sqrMagnitude < 4);
                int changes = 0;
                if (mechanism == null)
                {
                    part.GenerateDynamic(core);
                    mechanism = part.LastSpawned;
                    if (mechanism == null || mechanism.IsBeingDestroyed || NativePrefabName(mechanism) != expected)
                        throw new InvalidOperationException("Native spawner did not create " + expected);
                    changes++;
                }

                if (expected == DomeMechanism)
                {
                    foreach (var area in mechanism.GetComponentsInChildren<PopulationSpawnArea>(true))
                    {
                        var sample = area.Population;
                        // Load outstanding native populations. A cleared encounter has no outstanding members.
                        if (sample == null || !sample.IsInitialized || sample.CurrentPopulation <= sample.SpawnedEntities.Count) continue;
                        int before = sample.SpawnedEntities.Count;
                        sample.CheckSpawned();
                        changes += Math.Max(0, sample.SpawnedEntities.Count - before);
                    }
                }

                if (changes > 0)
                    MelonLogger.Msg($"FOREST_LANDMARK_RECONCILED chunk={core.Chunk.ChunkIdentifier} mechanism={expected} spawned={changes}");
                return changes;
            }
        }

        static bool IsDomeDefender(PopulationSample sample)
        {
            return IsNativeMob(sample) && sample.Parent != null &&
                sample.Parent.GetComponentsInParent<NetworkEntity>(true).Any(entity => NativePrefabName(entity) == DomeMechanism);
        }
    }
}
#endif
