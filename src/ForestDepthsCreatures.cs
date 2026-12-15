#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Alta.Caves;
using Alta.Chunks;
using Alta.Networking;
using Alta.Static;
using ATT.Saving;
using Alta.Populations;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    // Depths creatures: what the cave floors' own population system does on each floor.
    public sealed partial class ForestRewriteMod
    {
        static readonly FieldInfo ecosystemDefinitions = typeof(Ecosystem).GetField("definitions", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo ecosystemSpawnInfo = typeof(Ecosystem).GetField("spawnInformationMap", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly Type applicationType = typeof(Ecosystem).GetNestedType("PopulationApplication", BindingFlags.Public | BindingFlags.NonPublic);

        static T Private<T>(object o, string name)
        {
            var f = o?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            return f == null ? default : (T)f.GetValue(o);
        }

        // Lab only: one line per population on the floor's ecosystem, then the creatures alive on it.
        static void LogDepthsPopulations(DepthsFloor floor, string when)
        {
            try
            {
                var chunk = floor.Streamer.Chunk;
                int number = DepthsFloorNumber(floor.Id);
                var biome = floor.Streamer.Generator?.SpawnData?.Biome;
                foreach (var eco in UnityEngine.Object.FindObjectsOfType<Ecosystem>().Where(e => e != null && e.Chunk == chunk))
                {
                    var map = ecosystemSpawnInfo?.GetValue(eco) as System.Collections.IDictionary;
                    var apps = ecosystemDefinitions?.GetValue(eco) as Array;
                    if (apps == null) continue;
                    foreach (var app in apps)
                    {
                        var def = Private<PopulationDefinition>(app, "definition");
                        if (def == null) continue;
                        float impact = 1;
                        var parts = new List<string>();
                        if (biome != null)
                            foreach (var a in def.Attributes)
                            {
                                float v = a.GetImpact(biome.Attributes);
                                impact *= v;
                                var attr = Private<BiomeAttribute>(a, "attribute");
                                parts.Add((attr != null ? attr.name : "?") + "=" + (attr != null ? biome.Attributes.Get(attr).ToString("0.##") : "?") + "->" + v.ToString("0.##"));
                            }
                        var plugin = Private<UnityEngine.Object>(app, "plugin");
                        var folder = UnityEngine.Object.FindObjectsOfType<PopulationFolderBase>().FirstOrDefault(p => p != null && p.Population != null && p.Population.Chunk == chunk && p.Hash == def.Hash);
                        var sample = folder?.Population;
                        string prefabs = string.Join("|", (def.GetType().GetField("prefabHashes", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(def) as uint[] ?? new uint[0])
                            .Select(h => PrefabManager.GetPrefab(h)?.name ?? h.ToString()));
                        var dist = Private<UnityEngine.Object>(def, "distribution");
                        MelonLogger.Msg($"FOREST_DEPTHS_POPULATION floor={number} {when} def={def.name} creature={def.IsCreature} avgMax={Private<int>(app, "averageMaximumPopulation")} byPoints={Private<bool>(app, "isLimitedBySpawnPoints")} " +
                            $"plugin={(plugin != null ? plugin.name : "-")} points={(map != null && map.Contains(def.Hash))} impact={impact:0.###} [{string.Join(" ", parts)}] " +
                            $"current={sample?.CurrentPopulation.ToString() ?? "-"} max={sample?.MaximumPopulation.ToString() ?? "-"} alive={sample?.SpawnedEntities.Count.ToString() ?? "-"} prefabs={prefabs} distribution={(dist != null ? dist.name : "-")}");
                    }
                }
                var creatures = UnityEngine.Object.FindObjectsOfType<NetworkEntity>()
                    .Where(n => n != null && n.Chunk == chunk && n.Prefab != null && n.GetComponentInChildren<Alta.Intelligence.Agent>() != null && !n.name.Contains("Schmeechee"))
                    .GroupBy(n => System.Text.RegularExpressions.Regex.Replace(n.name.Replace("(Clone)", ""), @"^\d+\s*-\s*", "").Trim()).Select(g => g.Key + ":" + g.Count());
                MelonLogger.Msg($"FOREST_DEPTHS_CREATURES floor={number} {when} [{string.Join(", ", creatures)}]");
                if (depthsCreatures.TryGetValue(floor.Id, out var ours))
                {
                    float top = floor.Streamer.transform.position.y;
                    var rows = ours.Where(e => e != null).Select(e => { var p = e.transform.position; bool ground = Physics.Raycast(p + Vector3.up * .5f, Vector3.down, out var hit, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore); return $"{e.Prefab?.name}{DepthsTelevatorKind(e)}@({p.x:F0},{p.y - top:F1},{p.z:F0}) ground={(ground ? (p.y - hit.point.y).ToString("0.0") : "none")}"; });
                    MelonLogger.Msg($"FOREST_DEPTHS_OUR_CREATURES floor={number} {when} count={ours.Count(e => e != null)} [{string.Join("; ", rows)}]");
                }
            }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_POPULATION_FAILED: " + e); }
        }

        // Lab only: what Extended Televator made of a creature (its metal, mine floor and Bellows kind), for the log.
        static string DepthsTelevatorKind(NetworkEntity entity)
        {
            try
            {
                var mines = HarmonyLib.AccessTools.TypeByName("Televator200.DeepMines");
                var found = mines == null ? null : HarmonyLib.AccessTools.Method(mines, "Find")?.Invoke(null, new object[] { entity });
                if (found == null) return "";
                var t = HarmonyLib.Traverse.Create(found);
                return $"<{t.Property("Material").GetValue()} mine={t.Property("Floor").GetValue()} {t.Property("Kind").GetValue()}>";
            }
            catch { return "<?>"; }
        }

        // ---- Band creatures ------------------------------------------------------------------------
        // The stock cave ecosystem only brings wyrms and Turabada, and only on deep floors (both need
        // the cave's depth, which the Root Tunnels pin at 0). Each band names its own creatures here.
        // They stand on the floor's own walking map, are never saved (a floor that loads again is
        // filled again), and are topped up slowly while the floor stays loaded. Camp floors stay safe.
        sealed class DepthsCreature { public uint Hash; public float Weight; public string Name; public int FirstFloor, LastFloor; }
        // First/Last: walkers on the band's first and last ordinary floor. Guests are part of that number.
        sealed class DepthsBandCreatures { public DepthsCreature[] Kinds; public int First, Last, Flyers; public uint GuestHash; public int GuestFirst, GuestLast; }

        static readonly Dictionary<string, DepthsBandCreatures> DepthsBandMobs = new Dictionary<string, DepthsBandCreatures>
        {
            // Root Tunnels: Turabada are the cave's own creatures. Small and copper ones on floors 1-4,
            // copper and iron on 5-9 (which also brings the band its iron). One or two Redwood Gotera
            // per floor, grown down with the roots, and a pair of Spriggulls. 4 walkers on floor 1
            // rising to 8 on floor 9.
            ["Root Tunnels"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 63878, Weight = .6f, Name = "Turabada Short", FirstFloor = 1, LastFloor = 4 },
                    new DepthsCreature { Hash = 39056, Weight = .4f, Name = "Turabada Copper", FirstFloor = 1, LastFloor = 4 },
                    new DepthsCreature { Hash = 39056, Weight = .6f, Name = "Turabada Copper", FirstFloor = 5, LastFloor = 9 },
                    new DepthsCreature { Hash = 8298, Weight = .4f, Name = "Turabada Iron", FirstFloor = 5, LastFloor = 9 },
                },
                First = 4, Last = 8, Flyers = 2,
                GuestHash = 27128, GuestFirst = 1, GuestLast = 2,
            },
            // Crystal Grottos: copper and iron Turabada on floors 11-15, iron and silver on 16-19, and the
            // first wyrms (2 rising to 3). 5 walkers on floor 11 rising to 8 on floor 19. No Spriggulls.
            ["Crystal Grottos"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 39056, Weight = .5f, Name = "Turabada Copper", FirstFloor = 11, LastFloor = 15 },
                    new DepthsCreature { Hash = 8298, Weight = .5f, Name = "Turabada Iron", FirstFloor = 11, LastFloor = 15 },
                    new DepthsCreature { Hash = 8298, Weight = .55f, Name = "Turabada Iron", FirstFloor = 16, LastFloor = 19 },
                    new DepthsCreature { Hash = 45716, Weight = .45f, Name = "Turabada Silver", FirstFloor = 16, LastFloor = 19 },
                },
                First = 5, Last = 8, Flyers = 0,
                GuestHash = 21642, GuestFirst = 2, GuestLast = 3,
            },
            // Mushroom Caverns: iron and silver Turabada, then silver and gold, with 3-4 wyrms.
            ["Mushroom Caverns"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 8298, Weight = .5f, Name = "Turabada Iron", FirstFloor = 21, LastFloor = 25 },
                    new DepthsCreature { Hash = 45716, Weight = .5f, Name = "Turabada Silver", FirstFloor = 21, LastFloor = 25 },
                    new DepthsCreature { Hash = 45716, Weight = .6f, Name = "Turabada Silver", FirstFloor = 26, LastFloor = 29 },
                    new DepthsCreature { Hash = 37176, Weight = .4f, Name = "Turabada Gold", FirstFloor = 26, LastFloor = 29 },
                },
                First = 6, Last = 9, Flyers = 0, GuestHash = 21642, GuestFirst = 3, GuestLast = 4,
            },
            // From here down the game's own deep-mine creatures spawn as well, so these lists are extras.
            ["Damp Caves"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 45716, Weight = .5f, Name = "Turabada Silver" },
                    new DepthsCreature { Hash = 37176, Weight = .5f, Name = "Turabada Gold" },
                },
                First = 3, Last = 5,
            },
            // From the Old Mine down the bands use Extended Televator's creatures (see DepthsMineFloor):
            // a "Turabada Mythril" on these floors is really the band's own metal and drops its ore, and
            // Fire Wyrms and green and purple Crystal Wyrms join in. Without Extended Televator the same
            // lists fall back to stock Mythril Turabada, Wyrms and blue Crystal Wyrms (see DepthsMob).
            // Old Mine: stock gold and mythril, and the first Fire Wyrms.
            ["Old Mine"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 37176, Weight = .5f, Name = "Turabada Gold" },
                    new DepthsCreature { Hash = 62968, Weight = .3f, Name = "Turabada Mythril" },
                    new DepthsCreature { Hash = 41172, Weight = .2f, Name = "Turabada Large" },
                },
                First = 3, Last = 5, GuestHash = FireWyrmHash, GuestFirst = 1, GuestLast = 2,
            },
            // Ruin Halls: Crysteel Turabada, and the first green Crystal Wyrms.
            ["Ruin Halls"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 62968, Weight = .55f, Name = "Crysteel Turabada" },
                    new DepthsCreature { Hash = 37176, Weight = .25f, Name = "Turabada Gold" },
                    new DepthsCreature { Hash = 41172, Weight = .2f, Name = "Turabada Large" },
                },
                First = 4, Last = 6, GuestHash = GreenWyrmHash, GuestFirst = 1, GuestLast = 2,
            },
            // Wyrm Nests: the wyrm band. Fire Wyrms and green Crystal Wyrms throughout, purple ones from
            // floor 66, and a few Jade Steel Turabada.
            ["Wyrm Nests"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = FireWyrmHash, Weight = .4f, Name = "Fire Wyrm" },
                    new DepthsCreature { Hash = GreenWyrmHash, Weight = .4f, Name = "Green Crystal Wyrm", FirstFloor = 61, LastFloor = 65 },
                    new DepthsCreature { Hash = GreenWyrmHash, Weight = .25f, Name = "Green Crystal Wyrm", FirstFloor = 66, LastFloor = 69 },
                    new DepthsCreature { Hash = PurpleWyrmHash, Weight = .15f, Name = "Purple Crystal Wyrm", FirstFloor = 66, LastFloor = 69 },
                    new DepthsCreature { Hash = 62968, Weight = .2f, Name = "Jade Steel Turabada" },
                },
                First = 4, Last = 7,
            },
            // Deep Crystal: Ember Steel Turabada on floors 71-75 and Pink Diamond on 76-79, with green and
            // purple Crystal Wyrms.
            ["Deep Crystal"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 62968, Weight = .5f, Name = "Ember Steel / Pink Diamond Turabada" },
                    new DepthsCreature { Hash = PurpleWyrmHash, Weight = .3f, Name = "Purple Crystal Wyrm" },
                    new DepthsCreature { Hash = GreenWyrmHash, Weight = .2f, Name = "Green Crystal Wyrm" },
                },
                First = 5, Last = 8,
            },
            // Phantom Crypt: Phantoms (they stay out by day down here, see DepthsPhantomDayPrefix),
            // Light & Dark Steel Turabada and purple Crystal Wyrms.
            ["Phantom Crypt"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 17772, Weight = .5f, Name = "Phantom" },
                    new DepthsCreature { Hash = 62968, Weight = .35f, Name = "Light & Dark Steel Turabada" },
                    new DepthsCreature { Hash = PurpleWyrmHash, Weight = .15f, Name = "Purple Crystal Wyrm" },
                },
                First = 5, Last = 8,
            },
            // Heartwood sits at cave depth 0 (for its roots), so this list is everything that lives there.
            // Death Steel Turabada on floors 91-95, Bellows Turabada on 96-99.
            ["Heartwood"] = new DepthsBandCreatures
            {
                Kinds = new[]
                {
                    new DepthsCreature { Hash = 62968, Weight = .35f, Name = "Death Steel / Bellows Turabada" },
                    new DepthsCreature { Hash = PurpleWyrmHash, Weight = .15f, Name = "Purple Crystal Wyrm" },
                    new DepthsCreature { Hash = FireWyrmHash, Weight = .15f, Name = "Fire Wyrm" },
                    new DepthsCreature { Hash = 41172, Weight = .1f, Name = "Turabada Large" },
                    new DepthsCreature { Hash = 17772, Weight = .1f, Name = "Phantom" },
                    new DepthsCreature { Hash = 27128, Weight = .1f, Name = "Gotera Redwood" },
                    new DepthsCreature { Hash = GreenWyrmHash, Weight = .05f, Name = "Green Crystal Wyrm" },
                },
                First = 12, Last = 16, Flyers = 2,
            },
        };
        // Extended Televator's creatures, and what stands in for each when it is not loaded.
        const uint FireWyrmHash = 48128, GreenWyrmHash = 52392, PurpleWyrmHash = 52393, StockWyrmHash = 21642, StockCrystalWyrmHash = 37392;
        static uint DepthsMob(uint hash)
        {
            if (hash != FireWyrmHash && hash != GreenWyrmHash && hash != PurpleWyrmHash) return hash;
            if (depthsTelevatorCreatures && PrefabManager.GetPrefab(hash) != null) return hash;
            return hash == FireWyrmHash ? StockWyrmHash : StockCrystalWyrmHash;
        }
        const uint DepthsSpriggullHash = 62050;
        const float DepthsCreatureCheckSeconds = 10f, DepthsCreatureRefillSeconds = 90f, DepthsCreatureKeepAway = 18f;
        static readonly Dictionary<int, List<NetworkEntity>> depthsCreatures = new Dictionary<int, List<NetworkEntity>>();
        static readonly Dictionary<int, float> depthsCreatureNext = new Dictionary<int, float>();
        static readonly Dictionary<int, (GenerationBase Generator, List<Vector3> Spots)> depthsWalkable =
            new Dictionary<int, (GenerationBase, List<Vector3>)>();
        static readonly System.Random depthsCreatureRandom = new System.Random();
        static readonly FieldInfo caveNavGraph = typeof(CaveLayerStreamer).GetField("navGraph", BindingFlags.Instance | BindingFlags.NonPublic);
        static float nextDepthsCreatureCheck;
        // Lab only: positions standing in for players. Always empty on a real server.
        internal static readonly List<Vector3> DepthsCreatureTestPlayers = new List<Vector3>();

        static int DepthsCreatureTarget(DepthsBand band, int first, int last, int floor)
        {
            int span = Math.Max(1, band.LastFloor - 1 - band.FirstFloor);
            return Mathf.RoundToInt(Mathf.Lerp(first, last, Mathf.Clamp01((floor - band.FirstFloor) / (float)span)));
        }

        static void RunDepthsCreatures()
        {
            if (!DepthsEnabled || depthsFloors.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextDepthsCreatureCheck) return;
            nextDepthsCreatureCheck = now + DepthsCreatureCheckSeconds;
            try
            {
                foreach (var floor in depthsFloors.Values.ToArray())
                {
                    int number = DepthsFloorNumber(floor.Id);
                    if (!depthsCreatures.TryGetValue(floor.Id, out var alive)) depthsCreatures[floor.Id] = alive = new List<NetworkEntity>();
                    alive.RemoveAll(e => e == null || e.IsBeingDestroyed || !e.gameObject.activeInHierarchy);
                    var chunk = floor.Streamer != null ? floor.Streamer.Chunk : null;
                    bool loaded = floor.Ready && chunk != null && chunk.IsLoaded && chunk.IsFullyLoaded && !floor.Streamer.NeedToGeneratePathFinding;
                    if (!loaded) { depthsWalkable.Remove(floor.Id); depthsCreatureNext.Remove(floor.Id); depthsCampChestDone.Remove(floor.Id); ForgetDepthsBoss(floor.Id); continue; }
                    if (IsDepthsCamp(number)) { EnsureDepthsCampChest(floor); EnsureDepthsServices(floor); RunDepthsBoss(floor, number, alive); continue; }
                    if (DepthsExtras) EnsureDepthsDiscovery(floor);
                    var band = DepthsBandFor(number);
                    if (band == null || !DepthsBandMobs.TryGetValue(band.Name, out var mobs)) continue;
                    int target = DepthsCreatureTarget(band, mobs.First, mobs.Last, number);
                    uint guestHash = DepthsMob(mobs.GuestHash);
                    int guestTarget = mobs.GuestHash == 0 ? 0 : Math.Min(target, DepthsCreatureTarget(band, mobs.GuestFirst, mobs.GuestLast, number));
                    int mainTarget = target - guestTarget;
                    uint HashOf(NetworkEntity e) => e.Prefab != null ? e.Prefab.Hash : 0;
                    int flyers = alive.Count(e => HashOf(e) == DepthsSpriggullHash);
                    int guests = mobs.GuestHash == 0 ? 0 : alive.Count(e => HashOf(e) == guestHash);
                    int main = alive.Count - flyers - guests;
                    if (main >= mainTarget && guests >= guestTarget && flyers >= mobs.Flyers) continue;
                    // The first fill happens at once; after that one creature per refill gap.
                    bool first = !depthsCreatureNext.TryGetValue(floor.Id, out float next);
                    if (!first && now < next) continue;
                    var spots = DepthsWalkable(floor);
                    if (spots.Count == 0) continue;
                    var kinds = mobs.Kinds.Where(k => (k.FirstFloor == 0 || number >= k.FirstFloor) && (k.LastFloor == 0 || number <= k.LastFloor)).ToArray();
                    int wanted = first ? Math.Max(0, mainTarget - main) + Math.Max(0, guestTarget - guests) + Math.Max(0, mobs.Flyers - flyers) : 1;
                    int made = 0;
                    for (int n = 0; n < wanted; n++)
                    {
                        int kind = main < mainTarget && kinds.Length > 0 ? 0 : guests < guestTarget ? 1 : flyers < mobs.Flyers ? 2 : -1;
                        if (kind < 0) break;
                        uint hash = kind == 0 ? PickDepthsCreature(kinds) : kind == 1 ? guestHash : DepthsSpriggullHash;
                        var entity = SpawnDepthsCreature(floor, chunk, hash, spots, kind == 2);
                        // Count the try either way so one kind that cannot be placed never blocks the others.
                        if (kind == 0) main++; else if (kind == 1) guests++; else flyers++;
                        if (entity == null) continue;
                        alive.Add(entity); made++;
                    }
                    depthsCreatureNext[floor.Id] = now + DepthsCreatureRefillSeconds;
                    if (made > 0) MelonLogger.Msg($"FOREST_DEPTHS_CREATURES_SPAWNED floor={number} made={made} of {wanted} targets main={mainTarget} guests={guestTarget} flyers={mobs.Flyers}");
                }
            }
            catch (Exception e) { MelonLogger.Error("FOREST_DEPTHS_CREATURES_FAILED: " + e); }
        }

        static uint PickDepthsCreature(DepthsCreature[] kinds)
        {
            double roll = depthsCreatureRandom.NextDouble() * kinds.Sum(k => k.Weight);
            foreach (var k in kinds) { roll -= k.Weight; if (roll <= 0) return DepthsMob(k.Hash); }
            return DepthsMob(kinds[kinds.Length - 1].Hash);
        }

        // Flat, walkable spots of the floor's own walking map, away from its arrival point.
        static List<Vector3> DepthsWalkable(DepthsFloor floor)
        {
            if (depthsWalkable.TryGetValue(floor.Id, out var cached) && cached.Generator == floor.Generator)
                return cached.Spots;
            var spots = new List<Vector3>();
            if (caveNavGraph?.GetValue(floor.Streamer) is Pathfinding.RecastGraph graph)
            {
                float top = floor.Streamer.transform.position.y;
                graph.GetNodes(node =>
                {
                    if (!node.Walkable || !(node is Pathfinding.TriangleMeshNode tri)) return;
                    var p = (Vector3)node.position;
                    // Only the floor itself (not the well or the next floor's way in below a camp).
                    if (p.y > top + 1f || p.y < top - CaveSettings<GeneralSettings>.Instance.HeightSeparation) return;
                    if ((p - floor.Arrival).sqrMagnitude < 25f * 25f) return;
                    if (tri.SurfaceArea() < .5f) return;
                    spots.Add(p);
                });
            }
            if (spots.Count != 0) depthsWalkable[floor.Id] = (floor.Generator, spots);
            MelonLogger.Msg($"FOREST_DEPTHS_WALKABLE floor={DepthsFloorNumber(floor.Id)} spots={spots.Count}");
            return spots;
        }

        static NetworkEntity SpawnDepthsCreature(DepthsFloor floor, LocationChunk chunk, uint hash, List<Vector3> spots, bool flyer)
        {
            var prefab = PrefabManager.GetPrefab(hash);
            if (prefab == null) return null;
            var players = DepthsCreatureTestPlayers.Concat(Player.AllPlayers.OfType<Player>()
                .Where(p => p != null && p.PlayerController != null && p.PlayerController.IsAlive)
                .Select(p => p.PlayerController.PlayerFeetPosition)).ToList();
            var others = depthsCreatures.TryGetValue(floor.Id, out var list) ? list.Where(e => e != null).Select(e => e.transform.position).ToList() : new List<Vector3>();
            // The graph was scanned before passage clearing and before all
            // persistent props loaded. Recheck the live volume for each spawn.
            // Adjacent nodes often share a blocked alcove. Spread a bounded set
            // of probes across the available map, including the well's guard area.
            int start = depthsCreatureRandom.Next(spots.Count);
            int tries = Math.Min(IsDepthsCampId(floor.Id) ? 96 : 48, spots.Count);
            for (int attempt = 0; attempt < tries; attempt++)
            {
                int i = (start + attempt * spots.Count / tries) % spots.Count;
                var at = spots[i];
                if (players.Any(p => (p - at).sqrMagnitude < DepthsCreatureKeepAway * DepthsCreatureKeepAway)) continue;
                if (others.Any(o => (o - at).sqrMagnitude < 8f * 8f)) continue;
                if (!CaveMobFooting(floor.Streamer,at,hash,flyer,null,out var foot)) continue;
                var rotation = Quaternion.Euler(0, (float)depthsCreatureRandom.NextDouble() * 360f, 0);
                var entity = SpawnHelper.Spawn(prefab, SpawnData.Default, chunk, foot + Vector3.up * (flyer ? 2.5f : .08f), rotation, e => e.Prefab.SaveMode = SaveMode.Ignore);
                if (entity != null) return entity;
            }
            return null;
        }

        // ---- Camp chest ----------------------------------------------------------------------------
        // Every camp keeps one stock cave chest on the well floor, beside the far lamp. It is the same
        // daily chest as the forest's: saved with the floor, refilled 24 hours after it was last filled,
        // with loot from the floor's own cave biome.
        static readonly HashSet<int> depthsCampChestDone = new HashSet<int>();

        static void EnsureDepthsCampChest(DepthsFloor floor)
        {
            if (floor.WellMeshes == null || !floor.HasExit || !depthsCampChestDone.Add(floor.Id)) return;
            int number = DepthsFloorNumber(floor.Id);
            try
            {
                var chunk = (LocationChunk)floor.Streamer.Chunk;
                var plan = PlanDepthsWellFor(floor);
                dailyStructureChest = dailyStructureChest ?? ChestPrefab("cave structures/parts/Structure Chest");
                var centre = new Vector3(plan.C.x, plan.Floor, plan.C.y);
                // A chest saved on an earlier visit stays where it is.
                var existing = chunk.Entities.Entities.FirstOrDefault(e => e != null && !e.IsBeingDestroyed && e.Prefab?.Hash == dailyStructureChest.Hash &&
                    DistanceXZ(e.transform.position, centre) < WellRadius && Mathf.Abs(e.transform.position.y - plan.Floor) < 3f);
                Vector3 position = default; Quaternion rotation = Quaternion.identity; bool found = existing != null;
                if (found) { position = existing.transform.position; rotation = existing.transform.rotation; }
                else
                {
                    Physics.SyncTransforms();
                    float lamp = plan.TrenchAngle + Mathf.PI * .95f;
                    foreach (float radius in new[] { 9.8f, 8.9f, 10.6f })
                    {
                        foreach (float offset in new[] { -.30f, .30f, -.48f, .48f, -.70f, .70f })
                        {
                            var at = plan.At(lamp + offset, radius, plan.Floor);
                            if (plan.InTrench(new Vector2(at.x, at.z), 2f)) continue;
                            if (!Physics.Raycast(at + Vector3.up * .7f, Vector3.down, out var support, 1.4f, ~0, QueryTriggerInteraction.Ignore) || support.normal.y < .92f) continue;
                            if (Physics.CheckSphere(support.point + Vector3.up * .9f, .7f, ~0, QueryTriggerInteraction.Ignore)) continue;
                            position = support.point;
                            // Facing the heartroot, so it opens towards the middle of the camp.
                            rotation = Quaternion.LookRotation(new Vector3(plan.C.x - at.x, 0, plan.C.y - at.z).normalized, Vector3.up);
                            found = true; break;
                        }
                        if (found) break;
                    }
                }
                if (!found) { MelonLogger.Warning($"FOREST_DEPTHS_CAMP_CHEST_SKIPPED floor={number}: no clear spot on the camp floor"); return; }
                chestSitesByChunk[chunk] = new ChestSite { Chunk = chunk, Position = position, Rotation = rotation, Hebios = false, Biome = floor.Streamer.Generator?.SpawnData?.Biome };
                MelonLogger.Msg($"FOREST_DEPTHS_CAMP_CHEST_SITE floor={number} position={position} existing={existing != null} fromCentre={DistanceXZ(position, centre):F1}");
                RequestDailyChestWork(chunk);
            }
            catch (Exception e) { MelonLogger.Error($"FOREST_DEPTHS_CAMP_CHEST_FAILED floor={number}: {e}"); }
        }

        // Lab only: the camp chest of a floor and what is in it.
        static void LogDepthsCampChest(DepthsFloor floor, string when)
        {
            try
            {
                var chunk = (LocationChunk)floor.Streamer.Chunk;
                var plan = PlanDepthsWellFor(floor);
                var centre = new Vector3(plan.C.x, plan.Floor, plan.C.y);
                var chests = chunk.Entities.Entities.Where(e => e != null && !e.IsBeingDestroyed && dailyStructureChest != null && e.Prefab?.Hash == dailyStructureChest.Hash &&
                    DistanceXZ(e.transform.position, centre) < WellRadius && Mathf.Abs(e.transform.position.y - plan.Floor) < 3f).ToArray();
                var rows = chests.Select(e =>
                {
                    var loot = (NetworkEntityBehaviour)e.GetComponentInChildren<Alta.Loot.LootModule>(true) ?? e.GetComponentInChildren<Alta.Loot.GeneratedLoot>(true);
                    var docks = e.GetComponentsInChildren<Alta.Inventory.PickupDock>(true);
                    dailyChests.TryGetValue(loot, out var daily);
                    var items = docks.Where(d => d != null && d.QuantityStored > 0).Select(d => (d.DockedPickup != null ? System.Text.RegularExpressions.Regex.Replace(d.DockedPickup.name.Replace("(Clone)", ""), @"^\d+\s*-\s*", "").Trim() : "?") + "x" + d.QuantityStored);
                    return $"at=({e.transform.position.x:F1},{e.transform.position.y:F1},{e.transform.position.z:F1}) chunkOk={e.Chunk == chunk} daily={(daily != null)} next={(daily != null ? new DateTime(daily.DueUtcTicks, DateTimeKind.Utc).ToString("u") : "-")} docks={docks.Length} items=[{string.Join(", ", items)}]";
                });
                MelonLogger.Msg($"FOREST_DEPTHS_CAMP_CHEST floor={DepthsFloorNumber(floor.Id)} {when} count={chests.Length} {string.Join(" | ", rows)}");
            }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_CAMP_CHEST_LOG_FAILED: " + e); }
        }
    }
}
#endif
