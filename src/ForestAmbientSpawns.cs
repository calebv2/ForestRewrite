#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Alta.Chunks;
using Alta.Populations;
using MelonLoader;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        sealed class AmbientSpawnBatch
        {
            public BasicPopulation Population;
            public Chunk Chunk;
            public int Remaining;
        }

        static readonly Queue<AmbientSpawnBatch> ambientSpawnQueue = new Queue<AmbientSpawnBatch>();
        static readonly Dictionary<BasicPopulation, AmbientSpawnBatch> ambientSpawnPending = new Dictionary<BasicPopulation, AmbientSpawnBatch>();

        static void QueueAmbientSpawns(BasicPopulation population, int attempts)
        {
            if (attempts <= 0 || ambientSpawnPending.ContainsKey(population)) return;
            var batch = new AmbientSpawnBatch { Population = population, Chunk = population.Folder.Entity.Chunk, Remaining = attempts };
            ambientSpawnPending.Add(population, batch);
            ambientSpawnQueue.Enqueue(batch);
        }

        static void RunAmbientSpawns()
        {
            if (ambientSpawnQueue.Count == 0) return;
            var timer = Stopwatch.StartNew();
            int examined = Math.Min(16, ambientSpawnQueue.Count);
            int attempted = 0;
            while (examined-- > 0 && attempted < 4 && timer.Elapsed.TotalMilliseconds < 1.5)
            {
                var batch = ambientSpawnQueue.Dequeue();
                var population = batch.Population;
                if (!ambientSpawnPending.TryGetValue(population, out var current) || current != batch) continue;

                if (!Alive(population) || population.Folder.Entity.Chunk != batch.Chunk || batch.Chunk == null ||
                    !batch.Chunk.IsLoaded || !Ours(population) || population.TotalPopulation <= AmbientVisiblePopulation(population))
                {
                    ambientSpawnPending.Remove(population);
                    continue;
                }
                if (!batch.Chunk.IsFullyLoaded)
                {
                    ambientSpawnQueue.Enqueue(batch);
                    continue;
                }

                attempted++;
                var attemptTimer = Stopwatch.StartNew();
                try
                {
                    var item = population.Folder.Manager.Spawn(population.Folder);
                    if (item != null) population.Register(item);
                }
                catch (Exception error)
                {
                    batch.Remaining = 1;
                    MelonLogger.Error("FOREST_AMBIENT_SPAWN_FAILED: " + error);
                }
                finally { RecordForestWork("spawnAttempt", attemptTimer.Elapsed.TotalMilliseconds); }

                if (--batch.Remaining > 0 && population.TotalPopulation > AmbientVisiblePopulation(population)) ambientSpawnQueue.Enqueue(batch);
                else ambientSpawnPending.Remove(population);
            }
            RecordForestWork("spawnQueue", timer.Elapsed.TotalMilliseconds);
        }
    }
}
#endif
