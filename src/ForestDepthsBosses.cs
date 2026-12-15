#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Chunks;
using Alta.Networking;
using Alta.Static;
using ATT.Saving;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    // The Depths bosses (server only). Floors 50 and 100 are camps like every tenth floor, but a boss guards
    // the way down to the camp, in the floor's own cave by the mouth of the well.
    // A boss is a stock creature with its health multiplied,
    // with a pack of stock escorts. Nothing about it is saved: it is spawned when the floor loads,
    // and only if it is due. Killing the leader starts a 24 hour wait (kept in depths-bosses.txt)
    // and drops one set of native pickups beside the leader plus ore in the camp.
    public sealed partial class ForestRewriteMod
    {
        sealed class DepthsBoss
        {
            public string Name; public uint Leader; public float HealthTimes;
            public (uint Hash, int Count)[] Escorts;
            // Optional prefab names are resolved on this server. Every slot also
            // has a stock ATT pickup for saves without the additional item mod.
            public (string Name, uint Fallback, int Count)[] Drops;
            public (uint Hash, int Count)[] Reward;
            // Loose custom ore left with the reward (Extended Televator's ore names; needs the server's ore mod).
            public (string Material, int Count)[] Ore;
        }

        // The loose ore of one of Extended Televator's Turabada metals ("Crysteel", "JadeSteel", "EmberSteel",
        // "PinkDiamond", "LightDarkSteel", "DeathSteel"), or null when that mod or the server's ore mod is missing.
        static NetworkPrefab DepthsOrePrefab(string material)
        {
            try
            {
                var loot = HarmonyLib.AccessTools.TypeByName("Televator200.DeepTurabadaLoot");
                var kind = HarmonyLib.AccessTools.TypeByName("Televator200.TurabadaMaterial");
                var find = loot == null ? null : HarmonyLib.AccessTools.Method(loot, "OrePrefab");
                if (find == null || kind == null) return null;
                return find.Invoke(null, new[] { Enum.Parse(kind, material) }) as NetworkPrefab;
            }
            catch { return null; }
        }

        // Leaves a ring of loose ore on a camp floor, counting what already lies there.
        static int PlaceDepthsOre(LocationChunk chunk, NetworkPrefab ore, int count, Vector3 centre, Vector3 pile, float floorY)
        {
            int there = chunk.Entities.Entities.Count(e => e != null && !e.IsBeingDestroyed && e.Prefab != null && e.Prefab.Hash == ore.Hash
                && DistanceXZ(e.transform.position, centre) < WellRadius && Mathf.Abs(e.transform.position.y - floorY) < 4f);
            int placed = 0;
            for (int i = there; i < count; i++)
            {
                float angle = i * 2.399963f, radius = .25f + .09f * Mathf.Sqrt(i);
                var at = pile + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius + Vector3.up * (.45f + .04f * (i % 5));
                if (SpawnHelper.Spawn(ore, SpawnData.Default, chunk, at, Quaternion.identity, spawned => spawned.Prefab.SaveMode = SaveMode.Base) != null) placed++;
            }
            return placed;
        }

        static readonly Dictionary<int, DepthsBoss> DepthsBosses = new Dictionary<int, DepthsBoss>
        {
            // Floor 50, end of the Old Mine: a Large Turabada with six times its health and three Mythril Turabada.
            [50] = new DepthsBoss
            {
                Name = "Mine Warden", Leader = 41172, HealthTimes = 6f,
                Escorts = new[] { (62968u, 3), (FireWyrmHash, 1) },
                Drops = new (string, uint, int)[]
                {
                    (null, 64560, 1), // Ore Bag
                    (null, 2924, 1),  // Crystal Pick Blue
                    ("ATT_ForgeguardArmor_Helmet", 1056, 1),
                    ("ATT_ForgeguardArmor_Cuirass", 61020, 1),
                    ("Ember Core", 8002, 1),
                    ("Crysteel Ingot", 24774, 3),
                    ("Ember Steel Ingot", 30092, 2),
                },
                Reward = new[] { (GoldBoulder, 4), (MythrilBoulder, 2) },
                Ore = new[] { ("Crysteel", 8) },
            },
            // Floor 100, the bottom: a Redwood Gotera with fifteen times its health, guarded by Large
            // Turabada, Crystal Wyrms and Redwood Gotera.
            [100] = new DepthsBoss
            {
                Name = "Heartroot Guardian", Leader = 27128, HealthTimes = 15f,
                // With Extended Televator the two Mythril Turabada here are Death Steel (see DepthsMineFloor).
                Escorts = new[] { (62968u, 2), (PurpleWyrmHash, 2), (FireWyrmHash, 1), (27128u, 1) },
                Drops = new (string, uint, int)[]
                {
                    (null, 54214, 1), // Hoarder Bag
                    (null, 41402, 1), // Redwood Gotera Core
                    (null, 55054, 1), // Redwood Tree Seed
                    ("ATT_FireWyrmArmor_Helmet", 32874, 1),
                    ("ATT_FireWyrmArmor_Cuirass", 7102, 1),
                    ("Violet Core", 8002, 1),
                    ("Greenfire Core", 7092, 1),
                    ("Death Steel Ingot", 24774, 3),
                    ("Light & Dark Steel Ingot", 24774, 3),
                    ("Pink Diamond Ingot", 13158, 2),
                },
                Reward = new[] { (LargeMythrilBoulder, 2), (MythrilBoulder, 4) },
                Ore = new[] { ("DeathSteel", 16), ("LightDarkSteel", 12), ("PinkDiamond", 12) },
            },
        };

        const double DepthsBossRespawnHours = 24;

        sealed class DepthsBossState
        {
            public HealthObject Watched;
            public NetworkEntity Leader; public bool Spawned, Boosted, Waiting; public int Tries, EscortsMade;
            public float BoostAt; public List<Vector3> Spots;
        }
        static readonly Dictionary<int, DepthsBossState> depthsBossStates = new Dictionary<int, DepthsBossState>();
        static Dictionary<int, long> depthsBossNext;
        static bool depthsOreBypass;

        static string DepthsBossFile => Path.Combine(directory, "depths-bosses.txt");

        static long DepthsBossNextTicks(int floor)
        {
            if (depthsBossNext == null)
            {
                depthsBossNext = new Dictionary<int, long>();
                try
                {
                    if (File.Exists(DepthsBossFile) && Environment.GetEnvironmentVariable("FOREST_LAB_DEPTHS_BOSS_RESET") != "1")
                        foreach (var line in File.ReadAllLines(DepthsBossFile))
                        {
                            var parts = line.Split('=');
                            if (parts.Length == 2 && int.TryParse(parts[0], out int f) && long.TryParse(parts[1], out long t)) depthsBossNext[f] = t;
                        }
                }
                catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_BOSS_FILE_FAILED: " + e.Message); }
            }
            return depthsBossNext.TryGetValue(floor, out long next) ? next : 0;
        }

        static void SaveDepthsBossTimes()
        {
            try { File.WriteAllLines(DepthsBossFile, depthsBossNext.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value)); }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_BOSS_FILE_FAILED: " + e.Message); }
        }

        static void ForgetDepthsBoss(int floorId) { depthsBossStates.Remove(floorId); }

        // Flat, clear spots on the camp floor, between the heartroot and the wall and off the cut.
        static List<Vector3> DepthsCampSpots(WellPlan plan)
        {
            var spots = new List<Vector3>();
            Physics.SyncTransforms();
            foreach (float radius in new[] { 8.5f, 10.5f, 12f, 7f })
                for (int k = 0; k < 20; k++)
                {
                    float angle = k * Mathf.PI / 10f + radius * .37f;
                    // Leave the hearth and communal stations clear of ore.
                    float relative = Mathf.DeltaAngle(plan.TrenchAngle * Mathf.Rad2Deg, angle * Mathf.Rad2Deg);
                    if ((relative >= 48 && relative <= 118) || (relative >= -125 && relative <= -44)) continue;
                    var at = plan.At(angle, radius, plan.Floor);
                    if (plan.InTrench(new Vector2(at.x, at.z), 1.5f)) continue;
                    if (radius < plan.RootRadius(plan.Floor) + 1.8f) continue;
                    if (!Physics.Raycast(at + Vector3.up * .7f, Vector3.down, out var support, 1.4f, ~0, QueryTriggerInteraction.Ignore) || support.normal.y < .9f) continue;
                    if (Physics.CheckSphere(support.point + Vector3.up * 1.1f, .8f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    spots.Add(support.point);
                }
            return spots;
        }

        static HealthObject DepthsHealthOf(NetworkEntity entity)
        {
            if (entity == null) return null;
            var agent = entity.GetComponentInChildren<Alta.Intelligence.Agent>();
            HealthObject health = null;
            if (agent != null) { try { health = HarmonyLib.Traverse.Create(agent).Property("HealthObject").GetValue<HealthObject>(); } catch { } }
            return health != null ? health : entity.GetComponentInChildren<HealthObject>();
        }

        static void RunDepthsBoss(DepthsFloor floor, int number, List<NetworkEntity> alive)
        {
            if (!DepthsBosses.TryGetValue(number, out var boss) || floor.WellMeshes == null || !floor.HasExit) return;
            if (!depthsBossStates.TryGetValue(floor.Id, out var state)) depthsBossStates[floor.Id] = state = new DepthsBossState();
            if (state.Waiting) return;
            try
            {
                var chunk = (LocationChunk)floor.Streamer.Chunk;
                if (!state.Spawned)
                {
                    long next = DepthsBossNextTicks(number);
                    if (DateTime.UtcNow.Ticks < next)
                    {
                        state.Waiting = true;
                        MelonLogger.Msg($"FOREST_DEPTHS_BOSS_WAITING floor={number} boss={boss.Name} next={new DateTime(next, DateTimeKind.Utc):O}");
                        return;
                    }
                    // The boss guards the way down: it waits in the floor's own cave, near the well's mouth, where
                    // creatures can find their way about. (The well itself has no paths for them, so the camp stays safe.)
                    if (state.Spots == null)
                    {
                        var all = DepthsWalkable(floor);
                        var mouth = new Vector3(floor.Exit.x, 0, floor.Exit.y);
                        var near = all.Where(p => DistanceXZ(p, mouth) > 10f && DistanceXZ(p, mouth) < 45f).ToList();
                        state.Spots = near.Count >= 8 ? near : all;
                    }
                    if (state.Spots.Count == 0 || ++state.Tries > 6)
                    {
                        state.Waiting = true;
                        MelonLogger.Warning($"FOREST_DEPTHS_BOSS_FAILED floor={number} boss={boss.Name} spots={state.Spots.Count} tries={state.Tries}");
                        return;
                    }
                    var leader = SpawnDepthsCreature(floor, chunk, DepthsLeaderHash(number, boss.Leader), state.Spots, false);
                    if (leader == null) return;
                    alive.Add(leader);
                    state.Leader = leader; state.Spawned = true; state.BoostAt = Time.realtimeSinceStartup + 8f;
                    WatchBossDeath(floor.Id, number, state, DepthsHealthOf(leader));
                    foreach (var (hash, count) in boss.Escorts)
                        for (int i = 0; i < count; i++)
                        {
                            var escort = SpawnDepthsCreature(floor, chunk, DepthsMob(hash), state.Spots, false);
                            if (escort != null) { alive.Add(escort); state.EscortsMade++; }
                        }
                    MelonLogger.Msg($"FOREST_DEPTHS_BOSS_SPAWNED floor={number} boss={boss.Name} leader={leader.name} at={leader.transform.position:F1} escorts={state.EscortsMade}/{boss.Escorts.Sum(e => e.Count)} spots={state.Spots.Count}");
                    return;
                }
                // The leader's health is raised a few seconds after it spawns, once its stats are set up.
                if (!state.Boosted && Time.realtimeSinceStartup >= state.BoostAt && state.Leader != null && !state.Leader.IsBeingDestroyed)
                {
                    var health = DepthsHealthOf(state.Leader);
                    WatchBossDeath(floor.Id, number, state, health);
                    if (health == null || health.MaxHealth <= 1.5f)
                    {
                        MelonLogger.Warning($"FOREST_DEPTHS_BOSS_HEALTH_SKIPPED floor={number} health={(health == null ? "none" : health.MaxHealth.ToString("F1"))}");
                        return;
                    }
                    state.Boosted = true;
                    float before = health.MaxHealth;
                    health.MaxHealth = before * boss.HealthTimes;
                    health.Health = health.MaxHealth;
                    if (number==100 && heartrootGuardianPrefab && state.Leader.Prefab && state.Leader.Prefab.Hash==heartrootGuardianPrefab.Hash)
                        AwakeHeartroot(floor.Id, state, health);
                    MelonLogger.Msg($"FOREST_DEPTHS_BOSS_HEALTH floor={number} boss={boss.Name} before={before:F0} after={health.MaxHealth:F0} now={health.Health:F0}");
                }
            }
            catch (Exception e) { state.Waiting = true; MelonLogger.Error("FOREST_DEPTHS_BOSS_FAILED: " + e); }
        }

        // One shared set per kill. Look for clear cave rock beside the leader,
        // then use a clear camp site if the fight ended against a wall or shaft.
        static int DropBossItems(DepthsFloor floor, LocationChunk chunk, DepthsBoss boss,
            NetworkEntity leader, List<Vector3> campSpots)
        {
            int dropped = 0;
            var used = new List<Vector3>();
            bool Free(Vector3 at) => used.All(p => DistanceXZ(at, p) >= 1.45f);
            bool Site(out Vector3 point, out bool camp)
            {
                camp = false;
                point = default;
                if (leader)
                {
                    var origin = leader.transform.position;
                    for (int i = 0; i < 24; i++)
                    {
                        float angle = i * 2.399963f;
                        var at = origin + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * (1.55f + .07f * i);
                        if (Free(at) && CaveMobFooting(floor.Streamer, at, boss.Leader, false, leader, out point) &&
                            !Physics.RaycastAll(origin + Vector3.up, (point - origin).normalized, (point - origin).magnitude,
                                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore).Any(h => CaveMobObstacle(h.collider, leader)))
                            return true;
                    }
                }
                int index = campSpots.FindLastIndex(p => Free(p));
                if (index < 0) return false;
                point = campSpots[index];
                var site = point;
                campSpots.RemoveAll(p => DistanceXZ(p, site) < 1.5f);
                camp = true;
                return true;
            }

            var items = PrefabManager.AllPrefabs.Where(p => p && p.GetComponent<Pickup>()).ToArray();
            foreach (var (name, fallback, count) in boss.Drops)
            {
                try
                {
                    var special = name == null ? null : items.FirstOrDefault(p =>
                        string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(p.GetComponent<Pickup>().Item?.name, name, StringComparison.OrdinalIgnoreCase));
                    var prefab = special ? special : PrefabManager.GetPrefab(fallback);
                    if (!prefab || !prefab.GetComponentInChildren<Pickup>(true))
                        throw new InvalidOperationException("Expected a pickup");
                    if (!Site(out var support, out bool camp))
                        throw new InvalidOperationException("No clear ground");
                    used.Add(support);
                    // Keep ingots together, clear of the floor and each other.
                    for (int i = 0; i < count; i++)
                    {
                        var at = support + new Vector3(0, .88f, .27f * (i - (count - 1) * .5f));
                        var data = name != null && name.StartsWith("ATT_", StringComparison.Ordinal) && special
                            ? SpawnData.DontGenerate : SpawnData.Default;
                        var entity = SpawnHelper.Spawn(prefab, data, chunk, at, Quaternion.identity,
                            item => item.Prefab.SaveMode = SaveMode.Base);
                        if (!entity) throw new InvalidOperationException("Spawn failed");
                        dropped++;
                        MelonLogger.Msg($"FOREST_DEPTHS_BOSS_DROP boss={boss.Name} item={prefab.name} hash={prefab.Hash} fallback={name != null && !special} camp={camp} at={at:F2}");
                    }
                }
                catch (Exception ex)
                {
                    MelonLogger.Warning($"FOREST_DEPTHS_DROP_FAILED boss={boss.Name} requested={name} fallback={fallback} error={ex.Message}");
                }
            }
            return dropped;
        }

        // Listen as soon as the health component exists. A fast kill can precede
        // the first stat refresh. Only the current leader of a loaded floor pays out.
        static void WatchBossDeath(int floorId, int number, DepthsBossState state, HealthObject health)
        {
            if (health == null || state.Watched == health) return;
            state.Watched = health;
            health.Killed += hit =>
            {
                if (state.Watched != health || state.Waiting || !depthsBossStates.TryGetValue(floorId, out var live) || live != state) return;
                DepthsBossKilled(floorId, number);
            };
        }

        static void DepthsBossKilled(int floorId, int number)
        {
            try
            {
                if (!DepthsBosses.TryGetValue(number, out var boss)) return;
                if (!depthsBossStates.TryGetValue(floorId, out var state) || state.Waiting ||
                    DepthsBossNextTicks(number) > DateTime.UtcNow.Ticks) return;
                state.Waiting = true;
                long next = DateTime.UtcNow.AddHours(DepthsBossRespawnHours).Ticks;
                depthsBossNext[number] = next; SaveDepthsBossTimes();
                int drops = 0;
                int placed = 0, already = 0, orePlaced = 0; string oreMissing = "";
                if (depthsFloors.TryGetValue(floorId, out var floor) && floor.Streamer != null && floor.Streamer.Chunk != null && floor.Streamer.Chunk.IsLoaded)
                {
                    var chunk = (LocationChunk)floor.Streamer.Chunk;
                    var plan = PlanDepthsWellFor(floor);
                    var centre = new Vector3(plan.C.x, plan.Floor, plan.C.y);
                    // Reward ore left from an earlier kill counts: the camp never fills up with boulders.
                    already = chunk.Entities.Entities.Count(e => e != null && !e.IsBeingDestroyed && e.Prefab != null && DepthsOreBoulders.Contains(e.Prefab.Hash)
                        && DistanceXZ(e.transform.position, centre) < WellRadius && Mathf.Abs(e.transform.position.y - plan.Floor) < 4f);
                    var spots = DepthsCampSpots(plan);
                    drops = DropBossItems(floor, chunk, boss, state.Leader, spots);
                    int want = Math.Max(0, boss.Reward.Sum(r => r.Count) - already), at = 0;
                    depthsOreBypass = true;
                    try
                    {
                        foreach (var (hash, count) in boss.Reward)
                        {
                            var prefab = PrefabManager.GetPrefab(hash);
                            if (prefab == null) continue;
                            // Try every site at most once. The ore pivot sits on the floor.
                            for (int remaining = count; remaining > 0 && placed < want && at < spots.Count; at++)
                            {
                                var support = spots[at];
                                var turn = Quaternion.Euler(0, at * 67f, 0);
                                if (!TrySeatDepthsReward(floor, support, hash, ref turn)) continue;
                                if (SpawnHelper.Spawn(prefab, SpawnData.Default, chunk, support, turn) == null) continue;
                                placed++;
                                remaining--;
                            }
                        }
                    }
                    finally { depthsOreBypass = false; }
                    foreach (var (material, count) in boss.Ore ?? new (string, int)[0])
                    {
                        var ore = DepthsOrePrefab(material);
                        if (ore == null) { oreMissing += material + " "; continue; }
                        var pile = spots.Count > 0 ? spots[(++at * 7) % spots.Count] : centre + Vector3.forward * 9f;
                        orePlaced += PlaceDepthsOre(chunk, ore, count, centre, pile, plan.Floor);
                    }
                }
                MelonLogger.Msg($"FOREST_DEPTHS_BOSS_KILLED floor={number} boss={boss.Name} next={new DateTime(next, DateTimeKind.Utc):O} rewardPlaced={placed} rewardAlreadyThere={already} orePlaced={orePlaced} oreMissing=[{oreMissing.Trim()}] drops={drops}/{boss.Drops.Sum(d => d.Count)}");
            }
            catch (Exception e) { MelonLogger.Error("FOREST_DEPTHS_BOSS_KILL_FAILED: " + e); }
        }

        // Lab only: report the boss on a camp floor and, when asked, kill its leader to test the reward.
        static void LogDepthsBoss(DepthsFloor floor, bool kill)
        {
            int number = DepthsFloorNumber(floor.Id);
            if (!DepthsBosses.ContainsKey(number)) return;
            depthsBossStates.TryGetValue(floor.Id, out var state);
            var health = state != null ? DepthsHealthOf(state.Leader) : null;
            var chunk = (LocationChunk)floor.Streamer.Chunk;
            var plan = PlanDepthsWellFor(floor);
            var onFloor = (depthsCreatures.TryGetValue(floor.Id, out var ours) ? ours : new List<NetworkEntity>()).Where(e => e != null && !e.IsBeingDestroyed)
                .Select(e => $"{e.Prefab?.name}@{e.transform.position.y - plan.Floor:F1}").ToList();
            var lead = state != null ? state.Leader : null;
            string where = lead == null || lead.IsBeingDestroyed ? "gone" : FormattableString.Invariant($"{lead.transform.position.x:F0},{lead.transform.position.y:F1},{lead.transform.position.z:F0} fromWellMouth={DistanceXZ(lead.transform.position, new Vector3(floor.Exit.x, 0, floor.Exit.y)):F0}m belowFloorTop={floor.Streamer.transform.position.y - lead.transform.position.y:F1}");
            MelonLogger.Msg($"FOREST_DEPTHS_BOSS floor={number} leaderAt=({where}) spawned={state?.Spawned} boosted={state?.Boosted} waiting={state?.Waiting} leaderAlive={(state?.Leader != null && !state.Leader.IsBeingDestroyed)} health={(health == null ? "none" : health.Health.ToString("F0") + "/" + health.MaxHealth.ToString("F0"))} bossGroupAboveCampFloor=[{string.Join(", ", onFloor)}]");
            if (kill && health != null) health.Health = 0f;
        }

        static int depthsPhantomKept;
        // Phantoms fade out by day. On a Depths floor there is no day, so they stay.
        static bool DepthsPhantomDayPrefix(Alta.Intelligence.Phantom __instance, bool isNight)
        {
            if (isNight || depthsFloors.Count == 0 || __instance == null) return true;
            try
            {
                var on = DepthsFloorAt(__instance.transform.position);
                if (on != null && depthsPhantomKept++ < 3) MelonLogger.Msg($"FOREST_DEPTHS_PHANTOM_KEPT floor={DepthsFloorNumber(on.Id)} (daytime fade skipped)");
                return on == null;
            }
            catch { return true; }
        }
    }
}
#endif
