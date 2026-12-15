#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using ATT.Saving;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // At night, stock Phantoms drift in around players who are deep in the forest. The
        // game's own Phantom fades away at dawn, so nothing has to clear them up. They are
        // never saved, and they are capped per player and for the whole forest.
        const uint PhantomPrefabHash = 17772;
        const float PhantomCheckSeconds = 10f;
        const float PhantomEdgeDepth = 120f;      // metres inside the forest boundary
        const float PhantomNearRadius = 80f;      // a player's own area
        const int PhantomsPerPlayer = 3;
        const int PhantomsInForest = 12;
        const float PhantomSpawnGapSeconds = 25f; // one new Phantom per player area at a time
        static readonly List<NetworkEntity> nightPhantoms = new List<NetworkEntity>();
        static readonly Dictionary<int, float> phantomNextSpawn = new Dictionary<int, float>();
        static float nextPhantomCheck;
        static bool phantomPrefabLogged, phantomWasNight;
        static readonly System.Random phantomRandom = new System.Random();
        // The lab has no players: it can stand in positions here. Always empty on a real server.
        internal static readonly List<Vector3> NightPhantomTestAnchors = new List<Vector3>();

        static void RunNightPhantoms()
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextPhantomCheck) return;
            nextPhantomCheck = now + PhantomCheckSeconds;
            try
            {
                nightPhantoms.RemoveAll(e => e == null || e.IsBeingDestroyed || !e.gameObject.activeInHierarchy);
                bool night = GameTimeManager.IsNight;
                if (night != phantomWasNight)
                {
                    MelonLogger.Msg($"FOREST_NIGHT_PHANTOMS {(night ? "night" : "day")} alive={nightPhantoms.Count}");
                    phantomWasNight = night;
                    phantomNextSpawn.Clear();
                }
                if (settings.SkipNightPhantoms || !night || nightPhantoms.Count >= PhantomsInForest) return;
                var prefab = PrefabManager.GetPrefab(PhantomPrefabHash);
                if (prefab == null) { if (!phantomPrefabLogged) MelonLogger.Warning("FOREST_NIGHT_PHANTOMS prefab missing"); phantomPrefabLogged = true; return; }
                int anchorIndex = 0;
                foreach (var anchor in PhantomAnchors())
                {
                    int key = anchorIndex++;
                    if (nightPhantoms.Count >= PhantomsInForest) break;
                    if (phantomNextSpawn.TryGetValue(key, out float next) && now < next) continue;
                    var forest = states.Keys.FirstOrDefault(f => For(f).Mask.Allows(anchor.x, anchor.z, PhantomEdgeDepth));
                    if (forest == null) continue;
                    var state = For(forest);
                    // People in the Hollow or the forest town are left alone.
                    if (anchor.y < ForestSurfaceGround(state, anchor.x, anchor.z, out _) - 4f || TownBlocks(forest, anchor, 60f)) continue;
                    int near = nightPhantoms.Count(e => (e.transform.position - anchor).sqrMagnitude < PhantomNearRadius * PhantomNearRadius);
                    if (near >= PhantomsPerPlayer) continue;
                    if (TrySpawnPhantom(forest, prefab, anchor)) phantomNextSpawn[key] = now + PhantomSpawnGapSeconds;
                }
            }
            catch (Exception error) { MelonLogger.Error("FOREST_NIGHT_PHANTOMS_FAILED: " + error); }
        }

        static IEnumerable<Vector3> PhantomAnchors()
        {
            foreach (var anchor in NightPhantomTestAnchors) yield return anchor;
            foreach (var player in Player.AllPlayers.OfType<Player>())
            {
                if (player == null || player.PlayerController == null || !player.PlayerController.IsAlive) continue;
                yield return player.PlayerController.PlayerFeetPosition;
            }
        }

        static bool TrySpawnPhantom(ForestGenerator forest, NetworkPrefab prefab, Vector3 anchor)
        {
            var state = For(forest);
            for (int attempt = 0; attempt < 6; attempt++)
            {
                double angle = phantomRandom.NextDouble() * Math.PI * 2;
                float distance = 30f + (float)phantomRandom.NextDouble() * 25f;
                var at = new Vector3(anchor.x + (float)Math.Cos(angle) * distance, 0, anchor.z + (float)Math.Sin(angle) * distance);
                if (!state.Mask.Allows(at.x, at.z, PhantomEdgeDepth * .5f)) continue;
                at.y = ForestSurfaceGround(state, at.x, at.z, out var normal);
                if (!FiniteScenery(at) || normal.y < .7f || LakeBlocks(forest, at) || TownBlocks(forest, at, 40f) || WatchtowerBlocks(at, 6f)) continue;
                var chunk = LocationChunkHelper.GetOverworldChunkAtPosition(at);
                if (chunk == null || !chunk.IsLoaded || !chunk.IsFullyLoaded) continue;
                var rotation = Quaternion.Euler(0, (float)phantomRandom.NextDouble() * 360f, 0);
                var entity = SpawnHelper.Spawn(prefab, SpawnData.Default, chunk, at + Vector3.up * 1.2f, rotation, e => e.Prefab.SaveMode = SaveMode.Ignore);
                if (entity == null) continue;
                nightPhantoms.Add(entity);
                if (!phantomPrefabLogged) { MelonLogger.Msg("FOREST_NIGHT_PHANTOMS prefab=" + prefab.name); phantomPrefabLogged = true; }
                MelonLogger.Msg($"FOREST_NIGHT_PHANTOM_SPAWNED at={at} chunk={chunk.ChunkIdentifier} alive={nightPhantoms.Count}");
                return true;
            }
            return false;
        }
    }
}
#endif
