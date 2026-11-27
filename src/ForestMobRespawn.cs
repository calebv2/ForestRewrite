#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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
        const int MinimumMobRespawnSeconds = 300;
        const int MaximumMobRespawnSeconds = 600;
        static readonly System.Random mobRespawnRandom = new System.Random();
        static readonly Dictionary<(OverworldChunk Chunk, int Kind), double> mobRespawnAfter =
            new Dictionary<(OverworldChunk, int), double>();
        static double nextMobRespawnExpiry = double.PositiveInfinity;

        // Track the population's home for encounters that wander or move across chunks.
        static readonly ConditionalWeakTable<NetworkEntity, PopulationSample> nativeMobHomes =
            new ConditionalWeakTable<NetworkEntity, PopulationSample>();
        static readonly ConditionalWeakTable<NetworkEntity, object> recordedMobDeaths =
            new ConditionalWeakTable<NetworkEntity, object>();
        static readonly object recordedDeath = new object();

        static void TrackNativeMob(PopulationSample sample, NetworkEntity entity)
        {
            if (entity == null || !(sample.Chunk is OverworldChunk) || !IsNativeMob(sample) || !OurNativePopulation(sample)) return;
            if (nativeMobHomes.TryGetValue(entity, out var current) && current == sample) return;
            nativeMobHomes.Remove(entity);
            nativeMobHomes.Add(entity, sample);
        }

        static void NativeMobRegistered(PopulationSample __instance, NetworkEntity __0) => TrackNativeMob(__instance, __0);

        static void ForestMobKilled(HealthObject __instance)
        {
            if (!ready || !NetworkSceneManager.IsServer) return;
            var entity = __instance.Entity?.PrefabRoot ?? __instance.Entity;
            if (entity == null || recordedMobDeaths.TryGetValue(entity, out _)) return;
            var basic = entity.GetComponent<BasicPopulationItem>()?.Population;
            var home = basic?.Folder?.Entity?.Chunk as OverworldChunk;
            int kind = home != null && Kind(basic) != 0 && Ours(basic) ? Kind(basic) : 0;
            if (kind == 0 && nativeMobHomes.TryGetValue(entity, out var sample))
            {
                home = sample.Chunk as OverworldChunk;
                kind = home != null ? NativeMobKind(sample) : 0;
            }
            if (kind == 0) return;

            recordedMobDeaths.Add(entity, recordedDeath);
            int seconds = mobRespawnRandom.Next(MinimumMobRespawnSeconds, MaximumMobRespawnSeconds + 1);
            double deadline = Time.realtimeSinceStartupAsDouble + seconds;
            SetMobRespawnDeadline(home, kind, deadline);
            if (entity.Chunk is OverworldChunk current && current != home &&
                current.ProceduralStreamer is ForestChunk forest && forest.Forests.Any(Modified))
                SetMobRespawnDeadline(current, kind, deadline);
        }

        static void SetMobRespawnDeadline(OverworldChunk chunk, int kind, double deadline)
        {
            var key = (chunk, kind);
            if (mobRespawnAfter.TryGetValue(key, out double existing)) deadline = Math.Max(existing, deadline);
            mobRespawnAfter[key] = deadline;
            nextMobRespawnExpiry = Math.Min(nextMobRespawnExpiry, deadline);
        }

        static bool ForestMobRespawnReady(Chunk chunk, int kind) =>
            !(chunk is OverworldChunk surface) || !mobRespawnAfter.TryGetValue((surface, kind), out double deadline) ||
            Time.realtimeSinceStartupAsDouble >= deadline;

        static void ReleaseExpiredMobRespawns()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < nextMobRespawnExpiry) return;
            nextMobRespawnExpiry = double.PositiveInfinity;
            var expired = new HashSet<(OverworldChunk Chunk, int Kind)>();
            foreach (var entry in mobRespawnAfter)
            {
                if (entry.Value <= now) expired.Add(entry.Key);
                else nextMobRespawnExpiry = Math.Min(nextMobRespawnExpiry, entry.Value);
            }
            foreach (var key in expired) mobRespawnAfter.Remove(key);
            foreach (var sample in nativeSamples)
                if (sample.Chunk is OverworldChunk chunk && IsNativeMob(sample) && expired.Contains((chunk, NativeMobKind(sample))))
                    QueueNativeSpawnRetry(sample);
        }
    }
}
#endif
