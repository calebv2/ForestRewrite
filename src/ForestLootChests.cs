#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Alta.Caves;
using Alta.Chunks;
using Alta.Forests;
using Alta.Inventory;
using Alta.Loot;
using Alta.Networking;
using Alta.Timing;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const int MaximumForestChestSites = 24;
        const float ForestChestSpacing = 175f;
        const double ForestChestBonusChance = .10;
        static readonly TimeSpan ForestChestInterval = TimeSpan.FromHours(24);
        static readonly long EarliestDailyDeadline = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        static readonly long LatestDailyDeadline = new DateTime(2200, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        static readonly uint[] HebiosBladePrefabs = { 17174, 15124, 48902, 53124 };
        static readonly System.Random chestLootRandom = new System.Random();

        class ChestSite
        {
            public LocationChunk Chunk;
            public Vector3 Position;
            public Quaternion Rotation;
            public bool Hebios;
            public GeneratedBiome Biome;
        }

        sealed class CottageSite : ChestSite
        {
            public CottageLayout Home;
            public Transform Root;
        }

        // The upper and east cottages share a chunk. Keep each pair independent
        // of the ordinary forest site, including any surface loot above the town.
        static readonly Dictionary<LocationChunk, List<CottageSite>> cottageSites =
            new Dictionary<LocationChunk, List<CottageSite>>();

        sealed class DailyChest
        {
            public long DueUtcTicks;
            public bool Filling;
        }

        static readonly Dictionary<ForestGenerator, List<ChestSite>> chestSites =
            new Dictionary<ForestGenerator, List<ChestSite>>();
        static readonly Dictionary<LocationChunk, ChestSite> chestSitesByChunk =
            new Dictionary<LocationChunk, ChestSite>();
        static readonly Dictionary<NetworkEntityBehaviour, DailyChest> dailyChests =
            new Dictionary<NetworkEntityBehaviour, DailyChest>();
        static readonly HashSet<LocationChunk> chestWork = new HashSet<LocationChunk>();
        static NetworkPrefab dailyHebiosChest, dailyStructureChest;
        static Biome standardChestBiome;
        static readonly Dictionary<Type, MethodInfo> nativeChestRefills = new Dictionary<Type, MethodInfo>();
        static float nextChestCheck;

        static void InstallDailyChestHooks(HarmonyLib.Harmony harmony)
        {
            foreach (var component in new[] { typeof(LootModule), typeof(GeneratedLoot) })
            {
                var methods = component.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                var save = methods.Single(method => method.Name.EndsWith(".Save", StringComparison.Ordinal));
                var load = methods.Single(method => method.Name.EndsWith(".Load", StringComparison.Ordinal));
                harmony.Patch(save, postfix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DailyChestSave)));
                harmony.Patch(load, prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DailyChestLoad)),
                    postfix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(RestoreDailyChestSaveData)));
                var refill = Method(component, "Respawn", new[] { typeof(int) });
                nativeChestRefills[component] = refill;
                harmony.Patch(refill,
                    prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(AllowNativeChestRefill)));
                Patch(harmony, component, "OnDestroy", nameof(ForgetDailyChest));
            }
        }

        static bool AllowNativeChestRefill(NetworkEntityBehaviour __instance) =>
            !dailyChests.TryGetValue(__instance, out var chest) || chest.Filling;

        static void ForgetDailyChest(NetworkEntityBehaviour __instance) => dailyChests.Remove(__instance);

        // Save the UTC deadline in the same chunk snapshot as the item docks. Values in
        // the UTC range are distinct from native, world-relative Timeline entries.
        static void DailyChestSave(NetworkEntityBehaviour __instance, object __result)
        {
            if (__result != null && dailyChests.TryGetValue(__instance, out var chest))
                Set(__result, "waitToRefill", TimeSpan.FromTicks(chest.DueUtcTicks));
        }

        static void DailyChestLoad(NetworkEntityBehaviour __instance, object __0, out TimeSpan __state)
        {
            __state = TimeSpan.Zero;
            if (__0 == null || !ready || sceneryWorkerMode || !NetworkSceneManager.IsServer) return;
            var deadline = Get<TimeSpan>(__0, "waitToRefill");
            if (deadline.Ticks < EarliestDailyDeadline || deadline.Ticks >= LatestDailyDeadline) return;
            __state = deadline;
            dailyChests[__instance] = new DailyChest { DueUtcTicks = deadline.Ticks };
            Set(__0, "waitToRefill", TimeSpan.Zero);
        }

        static void RestoreDailyChestSaveData(NetworkEntityBehaviour __instance, object __0, TimeSpan __state)
        {
            if (__state == TimeSpan.Zero) return;
            Set(__0, "waitToRefill", __state);
            CancelNativeChestTimer(__instance);
        }

        static void CancelNativeChestTimer(NetworkEntityBehaviour component)
        {
            var entry = Get<Timeline.IEntry>(component, "waitToRefill");
            if (entry == null) return;
            Timeline.Cancel(ref entry);
            Set(component, "waitToRefill", entry);
        }

        static void PlanDailyChests(ForestGenerator owner, ForestGeneration generation)
        {
            ClearDailyChestSites(owner);
            var random = new System.Random(unchecked((int)generation.Seed ^ 0x1728034));
            var chunks = LocationChunk.AllLocationChunks.OfType<OverworldChunk>()
                .Where(chunk => Overlaps(owner, chunk)).ToArray();
            var entrances = generation.Nodes.Take(generation.Entrances.Count).Select(node => node.Position).ToArray();
            var towerSites = restoredStructures[owner];
            var sites = new List<ChestSite>();
            var candidates = generation.Nodes.Skip(generation.Entrances.Count).OrderBy(node => node.Index)
                .Select(node => (Node: node, Order: random.Next())).OrderBy(candidate => candidate.Order);
            foreach (var candidate in candidates)
            {
                var node = candidate.Node;
                var position = node.Position3d;
                if (entrances.Any(entrance => Vector2.Distance(entrance, node.Position) < 75) ||
                    sites.Any(site => DistanceXZ(site.Position, position) < ForestChestSpacing) ||
                    ExplorationClearing(owner, position, 6) || TownBlocks(owner, position, 8) ||
                    towerSites.Any(site => DistanceXZ(LandmarkPosition(site), position) < 23) ||
                    !SiteFits(owner, node, 3)) continue;
                position.y = For(owner).Terrain.GetHeightAtPosition(position.x, position.z);
                var chunk = chunks.FirstOrDefault(candidateChunk => candidateChunk.Bounds.Contains(position));
                if (chunk == null || chestSitesByChunk.ContainsKey(chunk) || !ChestInsideChunk(chunk, position)) continue;
                bool hebios = sites.Count % 2 == 0;
                var site = new ChestSite
                {
                    Chunk = chunk, Position = position, Hebios = hebios,
                    Rotation = Quaternion.Euler(0, random.Next(360), 0),
                    Biome = hebios ? null : generation.BiomeSphereManager.GetBiome(generation.SimplexNoise,
                        new System.Random(unchecked((int)generation.Seed + node.Index)), position, out _)?.Generated,
                };
                sites.Add(site);
                chestSitesByChunk.Add(chunk, site);
                if (sites.Count >= MaximumForestChestSites) break;
            }
            // Redwoods Hollow keeps one daily chest of its own beside the court crates.
            var hollowRoot = For(owner).Hollow?.Root;
            var minerChest = hollowRoot ? hollowRoot.transform.Find("Miner chest") : null;
            if (minerChest != null)
            {
                var chunk = chunks.FirstOrDefault(candidateChunk => candidateChunk.Bounds.Contains(minerChest.position));
                if (chunk != null && ChestInsideChunk(chunk, minerChest.position))
                {
                    if (chestSitesByChunk.TryGetValue(chunk, out var surface)) sites.Remove(surface);
                    var site = new ChestSite { Chunk = chunk, Position = minerChest.position, Rotation = minerChest.rotation, Hebios = false };
                    sites.Add(site);
                    chestSitesByChunk[chunk] = site;
                    MelonLogger.Msg($"FOREST_CHEST_HOLLOW_SITE chunk={chunk.ChunkIdentifier} position={site.Position}");
                }
                else MelonLogger.Warning("FOREST_CHEST_HOLLOW_SITE_SKIPPED: the chest mark is outside a forest chunk or on a chunk edge.");
            }
            // Each watchtower keeps a daily chest on its top deck.
            foreach (var tower in watchtowers)
            {
                var position = tower.Chest;
                var chunk = chunks.FirstOrDefault(candidateChunk => candidateChunk.Bounds.Contains(position));
                if (chunk != null && ChestInsideChunk(chunk, position))
                {
                    if (chestSitesByChunk.TryGetValue(chunk, out var surface)) sites.Remove(surface);
                    var site = new ChestSite { Chunk = chunk, Position = position, Rotation = tower.Rotation * Quaternion.Euler(0, 225, 0), Hebios = true };
                    sites.Add(site);
                    chestSitesByChunk[chunk] = site;
                    MelonLogger.Msg($"FOREST_CHEST_WATCHTOWER_SITE tower={tower.Name} chunk={chunk.ChunkIdentifier} position={site.Position}");
                }
                else MelonLogger.Warning($"FOREST_CHEST_WATCHTOWER_SITE_SKIPPED tower={tower.Name}: the deck is outside a forest chunk or on a chunk edge.");
            }
            if (hollowRoot && hollowRoot.transform.Find("South cliff cottages")?.gameObject.activeSelf == true)
            {
                var root = hollowRoot.transform;
                foreach (var home in CottageLayout.Homes)
                {
                    var position = root.TransformPoint(home.Chest);
                    var shelf = root.TransformPoint(home.Shelf);
                    var chunk = chunks.FirstOrDefault(c => c.Bounds.Contains(position));
                    if (chunk == null || !ChestInsideChunk(chunk, position) || !chunk.Bounds.Contains(shelf) ||
                        !chunk.Bounds.Contains(root.TransformPoint(home.LegacyShelf)) ||
                        (home.ExtraShelf && !chunk.Bounds.Contains(root.TransformPoint(home.Extra))))
                    {
                        MelonLogger.Warning($"FOREST_COTTAGE_SITE_SKIPPED chest={position} shelf={shelf}");
                        continue;
                    }
                    var room = new CottageSite
                    {
                        Chunk = chunk, Position = position, Rotation = root.rotation * home.ChestRotation,
                        Home = home, Root = root
                    };
                    if (!cottageSites.TryGetValue(chunk, out var rooms))
                        cottageSites.Add(chunk, rooms = new List<CottageSite>());
                    rooms.Add(room);
                    sites.Add(room);
                }
            }
            chestSites.Add(owner, sites);
            foreach (var chunk in sites.Select(site => site.Chunk).Distinct())
                if (chunk.IsFullyLoaded) RequestDailyChestWork(chunk);
            MelonLogger.Msg($"FOREST_CHESTS_PLANNED sites={sites.Count} intervalHours={ForestChestInterval.TotalHours}");
        }

        static bool ChestInsideChunk(OverworldChunk chunk, Vector3 position) =>
            position.x > chunk.Bounds.min.x + 3 && position.x < chunk.Bounds.max.x - 3 &&
            position.z > chunk.Bounds.min.z + 3 && position.z < chunk.Bounds.max.z - 3;

        static void ClearDailyChestSites(ForestGenerator owner)
        {
            if (!chestSites.TryGetValue(owner, out var sites)) return;
            foreach (var site in sites)
            {
                if (site is CottageSite room)
                {
                    if (!cottageSites.TryGetValue(site.Chunk, out var rooms)) continue;
                    rooms.Remove(room);
                    if (rooms.Count == 0) cottageSites.Remove(site.Chunk);
                }
                else chestSitesByChunk.Remove(site.Chunk);
            }
            chestSites.Remove(owner);
        }

        static void DailyChestChunkLoaded(LocationChunk chunk)
        {
            if (chestSitesByChunk.ContainsKey(chunk) || cottageSites.ContainsKey(chunk)) RequestDailyChestWork(chunk);
        }

        static void RunDailyChestRefills()
        {
            if (Time.realtimeSinceStartup < nextChestCheck) return;
            nextChestCheck = Time.realtimeSinceStartup + 15;
            var now = DateTime.UtcNow.Ticks;
            foreach (var entry in dailyChests)
                if (entry.Key && entry.Value.DueUtcTicks <= now &&
                    entry.Key.Entity?.Chunk is LocationChunk chunk && chunk.IsFullyLoaded)
                    RequestDailyChestWork(chunk);
        }

        static void RequestDailyChestWork(LocationChunk chunk)
        {
            if (chestWork.Add(chunk)) _ = UpdateDailyChestChunk(chunk);
        }

        static async Task UpdateDailyChestChunk(LocationChunk chunk)
        {
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Hold(Chunk unloading) => unloading.UnloadingGate.Add(completed.Task);
            chunk.BeganUnloading += Hold;
            try
            {
                await Task.Yield();
                if (!chunk.IsFullyLoaded) return;
                bool changed = chestSitesByChunk.TryGetValue(chunk, out var site) && PlaceDailyChest(site);
                if (cottageSites.TryGetValue(chunk, out var rooms))
                {
                    foreach (var room in rooms)
                    {
                        try
                        {
                            changed |= PlaceDailyChest(room);
                            changed |= PlaceCottageShelf(room, false);
                            if (room.Home.ExtraShelf) changed |= PlaceCottageShelf(room, true);
                        }
                        catch (Exception error)
                        {
                            MelonLogger.Error($"FOREST_COTTAGE_STOCK_FAILED position={room.Position}: {error}");
                        }
                    }
                }
                var now = DateTime.UtcNow.Ticks;
                foreach (var pair in dailyChests.Where(pair => pair.Key && pair.Key.Entity?.Chunk == chunk).ToArray())
                {
                    CancelNativeChestTimer(pair.Key);
                    if (pair.Value.DueUtcTicks > now || pair.Key.Entity.IsBeingDestroyed) continue;
                    RefillDailyChest(pair.Key, pair.Value, now);
                    changed = true;
                }
                if (changed) await chunk.Save();
            }
            catch (Exception error)
            {
                MelonLogger.Error($"FOREST_CHEST_UPDATE_FAILED chunk={chunk.ChunkIdentifier}: {error}");
            }
            finally
            {
                chunk.BeganUnloading -= Hold;
                chestWork.Remove(chunk);
                completed.TrySetResult(true);
            }
        }

        // Stock shelves save their own pickups. Keep them out of the loot refill list.
        static bool PlaceCottageShelf(CottageSite room, bool extra)
        {
            var home = room.Home;
            var chunk = room.Chunk;
            var position = room.Root.TransformPoint(extra ? home.Extra : home.Shelf);
            var rotation = room.Root.rotation * (extra ? home.ExtraRotation : home.ShelfRotation);
            bool low = extra || home.ShortShelf;
            string resource = low ? NativeShortTownShelf : NativeTownBookshelf;
            var prefab = Resources.Load<GameObject>("network prefabs/" + resource)?.GetComponent<NetworkPrefab>();
            if (!prefab) throw new InvalidOperationException("Missing cottage fixture " + resource);
            if (chunk.Entities.Entities.Any(e => e != null && !e.IsBeingDestroyed && e.Prefab?.Hash == prefab.Hash &&
                (e.transform.position - position).sqrMagnitude < .16f)) return false;

            // An older tall case can have twice as many stored stacks. Never move or
            // truncate those stacks. After the player empties it, a later load can swap it.
            NetworkEntity previous = null;
            if (!extra && home.ShortShelf)
            {
                var bookcase = Resources.Load<GameObject>("network prefabs/" + NativeTownBookshelf)?.GetComponent<NetworkPrefab>();
                if (!bookcase) throw new InvalidOperationException("Cannot verify previous bookcase.");
                var anchor = room.Root.TransformPoint(home.LegacyShelf);
                var matches = chunk.Entities.Entities.Where(e => e != null && !e.IsBeingDestroyed &&
                    e.Prefab?.Hash == bookcase.Hash && (e.transform.position - anchor).sqrMagnitude < .25f).ToArray();
                if (matches.Length > 1) return false;
                previous = matches.FirstOrDefault();
                if (previous != null)
                {
                    if (previous.Chunk != chunk || previous.ChunkingParent != null ||
                        previous.Prefab.SaveMode != ATT.Saving.SaveMode.Base ||
                        Vector3.Distance(previous.transform.position, anchor) > .15f ||
                        Quaternion.Angle(previous.transform.rotation, room.Root.rotation) > 2f) return false;
                    var docks = previous.GetComponentsInChildren<PickupDock>(true);
                    // ATT also lists each native dock itself as a child of an empty bookcase.
                    if (docks.Length != 20 ||
                        docks.Any(d => !d || d.QuantityStored != 0 || d.HasDockedPickup || d.DockedPickup != null) ||
                        previous.Children.Any(child => child && !child.IsBeingDestroyed &&
                            !docks.Any(d => d.GetComponentInParent<NetworkEntity>() == child)))
                        return false;
                }
            }
            var shelf = SpawnHelper.Spawn(prefab, SpawnData.Default, chunk, position, rotation);
            if (shelf == null || shelf.Chunk != chunk) throw new InvalidOperationException("Could not assign cottage shelf to its chunk.");
            if (previous != null) previous.SceneDestroy();
            MelonLogger.Msg($"FOREST_COTTAGE_SHELF chunk={chunk.ChunkIdentifier} position={position} short={low} extra={extra}");
            return true;
        }

        static bool PlaceDailyChest(ChestSite site)
        {
            var chunk = site.Chunk;
            var position = site.Position;
            dailyHebiosChest = dailyHebiosChest ?? ChestPrefab("housing/Hebios Storage Chest Gcore");
            dailyStructureChest = dailyStructureChest ?? ChestPrefab("cave structures/parts/Structure Chest");
            var prefab = site.Hebios ? dailyHebiosChest : dailyStructureChest;
            var expectedRoot = ChestRootPosition(prefab, position, site.Rotation);
            if (chunk.Entities.Entities.Any(entity => entity != null && !entity.IsBeingDestroyed &&
                (entity.Prefab?.Hash == dailyHebiosChest.Hash || entity.Prefab?.Hash == dailyStructureChest.Hash) &&
                (site is CottageSite
                    ? (entity.transform.position - expectedRoot).sqrMagnitude < 1
                    : DistanceXZ(entity.transform.position, position) < 1 || DistanceXZ(entity.transform.position, expectedRoot) < 1)))
                return false;

            Physics.SyncTransforms();
            if (!Physics.Raycast(position + Vector3.up * .7f, Vector3.down, out var support, 1.4f, ~0,
                QueryTriggerInteraction.Ignore) || support.normal.y < .92f) return false;
            position.y = support.point.y;
            if (Physics.CheckSphere(position + Vector3.up * .7f, .5f, ~0, QueryTriggerInteraction.Ignore)) return false;
            var spawnData = new SpawnData(site.Biome, false, false);
            ChestRootPose(prefab, position, site.Rotation, out var rootPosition, out var rootRotation);
            var entity = SpawnHelper.Spawn(prefab, spawnData, chunk, rootPosition, rootRotation);
            if (entity == null || entity.Chunk != chunk) throw new InvalidOperationException("Forest chest could not be assigned to its chunk.");
            var component = (NetworkEntityBehaviour)entity.GetComponentInChildren<LootModule>(true) ??
                entity.GetComponentInChildren<GeneratedLoot>(true);
            if (component == null)
            {
                entity.SceneDestroy();
                throw new InvalidOperationException("The stock chest has no loot component.");
            }
            dailyChests.Add(component, new DailyChest { DueUtcTicks = DateTime.UtcNow.Ticks });
            MelonLogger.Msg($"FOREST_CHEST_PLACED type={PrefabDisplayName(prefab.name)} chunk={chunk.ChunkIdentifier} position={position} root={rootPosition}");
            return true;
        }

        // The stock Structure Chest is a cave-structure part: the chest itself sits about 1 m to the side of and
        // 1.4 m in front of the prefab's root, turned right round. Place the root so that the chest, not the
        // root, stands on the site and faces the way the site asks.
        static void ChestRootPose(NetworkPrefab prefab, Vector3 chestPosition, Quaternion chestRotation, out Vector3 rootPosition, out Quaternion rootRotation)
        {
            var root = prefab.transform; var chest = prefab.GetComponentInChildren<Chest>(true);
            if (chest == null || chest.transform == root) { rootPosition = chestPosition; rootRotation = chestRotation; return; }
            rootRotation = chestRotation * Quaternion.Inverse(Quaternion.Inverse(root.rotation) * chest.transform.rotation);
            rootPosition = chestPosition - rootRotation * root.InverseTransformPoint(chest.transform.position);
        }

        static Vector3 ChestRootPosition(NetworkPrefab prefab, Vector3 chestPosition, Quaternion chestRotation)
        {
            ChestRootPose(prefab, chestPosition, chestRotation, out var rootPosition, out _);
            return rootPosition;
        }

        static NetworkPrefab ChestPrefab(string path) =>
            Resources.Load<GameObject>("network prefabs/environment/" + path)?.GetComponent<NetworkPrefab>() ??
            throw new InvalidOperationException("Missing stock chest prefab " + path);

        static void RefillDailyChest(NetworkEntityBehaviour component, DailyChest chest, long now)
        {
            var chunk = (LocationChunk)component.Entity.Chunk;
            var hebios = component as LootModule;
            var docks = hebios != null ? (IEnumerable<PickupDock>)hebios.Group : ((GeneratedLoot)component).TotalDocks;
            SpawnData spawnData = chunk.SpawnData;
            chest.Filling = true;
            try
            {
                if (hebios != null)
                    nativeChestRefills[typeof(LootModule)].Invoke(hebios, new object[] { 1 });
                else
                {
                    // Structure Chest normally reads the hosting cave's biome. Overworld
                    // chunks have no cave biome, so supply the site's native forest biome.
                    chestSitesByChunk.TryGetValue(chunk, out var site);
                    var cottage = cottageSites.TryGetValue(chunk, out var rooms) &&
                        rooms.Any(room => (component.Entity.transform.position -
                            ChestRootPosition(component.Entity.Prefab, room.Position, room.Rotation)).sqrMagnitude < 1);
                    var biome = cottage ? null : site?.Biome;
                    // A chest on a Depths floor uses that floor's own cave biome, as a stock cave chest does.
                    if (biome?.From == null) biome = depthsFloors.Values.FirstOrDefault(f => f.Streamer != null && f.Streamer.Chunk == chunk)?.Streamer.Generator?.SpawnData?.Biome;
                    if (biome?.From == null)
                    {
                        standardChestBiome = standardChestBiome ?? Resources.Load<Biome>("caves/biomes/Forest Standard Woods");
                        if (standardChestBiome == null) throw new InvalidOperationException("Missing stock forest loot biome.");
                        biome = GeneratedBiome.Basic(chestLootRandom.Next(), standardChestBiome);
                    }
                    spawnData = new SpawnData(biome);
                    LootHelper.Spawn(spawnData, docks, Get<float>(component, "incrementingFailChance"));
                    // Stock forest rolls can be empty. Leave a useful pickup in that case.
                    if (cottage && !docks.Any(d => d != null && d.QuantityStored > 0))
                        StockCottageFlint(docks);
                }
                chest.DueUtcTicks = now + ForestChestInterval.Ticks;
            }
            finally
            {
                chest.Filling = false;
            }

            int bonus = 0;
            try { bonus = AddForestChestBonus(docks, spawnData, chestLootRandom); }
            catch (Exception error) { MelonLogger.Warning($"FOREST_CHEST_BONUS_FAILED: {error.Message}"); }
            string campOre = "";
            try { campOre = AddDepthsCampOre(chunk, docks); }
            catch (Exception error) { MelonLogger.Warning($"FOREST_DEPTHS_CAMP_ORE_FAILED: {error.Message}"); }
            MelonLogger.Msg($"FOREST_CHEST_REFILLED chunk={chunk.ChunkIdentifier} bonus={bonus} campOre=[{campOre}] next={new DateTime(chest.DueUtcTicks, DateTimeKind.Utc):O}");
        }

        static void StockCottageFlint(IEnumerable<PickupDock> docks)
        {
            const uint flint = 39484;
            var item = Item.GetByPrefabHash(flint);
            var slot = item == null ? null : docks.FirstOrDefault(d => d != null && d.QuantityStored == 0 &&
                d.CheckAllowed(item) == PickupDock.AllowedResult.Ok);
            if (slot == null) return;
            var entity = SpawnHelper.SpawnUnchunked(item.Prefab, SpawnData.Default);
            if (entity == null) return;
            bool stored = false;
            try { stored = entity.CommonPickup?.DockInto(null, slot, 1, true) == PickupDock.AllowedResult.Ok; }
            finally { if (!stored && !entity.IsBeingDestroyed) entity.SceneDestroy(); }
        }

        // A camp chest below floor 50 also holds some of its band's own custom ore each time it refills
        // (Extended Televator's metals; nothing is added when that mod or the server's ore mod is missing).
        static readonly Dictionary<int, (string Material, int Count)[]> DepthsCampOre = new Dictionary<int, (string, int)[]>
        {
            [60] = new[] { ("Crysteel", 6) },
            [70] = new[] { ("JadeSteel", 6) },
            [80] = new[] { ("EmberSteel", 4), ("PinkDiamond", 4) },
            [90] = new[] { ("LightDarkSteel", 6) },
            [100] = new[] { ("DeathSteel", 8) },
        };

        static string AddDepthsCampOre(LocationChunk chunk, IEnumerable<PickupDock> docks)
        {
            var floor = depthsFloors.Values.FirstOrDefault(f => f.Streamer != null && f.Streamer.Chunk == chunk);
            if (floor == null || !DepthsCampOre.TryGetValue(DepthsFloorNumber(floor.Id), out var ores)) return "";
            var report = new List<string>();
            foreach (var (material, count) in ores)
            {
                var ore = DepthsOrePrefab(material);
                var item = ore?.Entity?.CommonPickup?.Item;
                if (item == null) { report.Add(material + ":missing"); continue; }
                int docked = 0;
                for (int i = 0; i < count; i++)
                {
                    // Stack onto a slot that already holds this ore, else take an empty slot.
                    var dock = docks.FirstOrDefault(d => d != null && d.QuantityStored > 0 && d.DockedPickup != null && d.DockedPickup.Item == item && d.CheckAllowed(item) == PickupDock.AllowedResult.Ok)
                        ?? docks.FirstOrDefault(d => d != null && d.QuantityStored == 0 && d.CheckAllowed(item) == PickupDock.AllowedResult.Ok);
                    if (dock == null) break;
                    var entity = SpawnHelper.SpawnUnchunked(ore, SpawnData.Default);
                    if (entity == null) break;
                    bool ok = false;
                    try { var pickup = entity.CommonPickup; ok = pickup != null && pickup.DockInto(null, dock, 1, true) == 0; }
                    finally { if (!ok && !entity.IsBeingDestroyed) entity.SceneDestroy(); }
                    if (!ok) break;
                    docked++;
                }
                report.Add(material + ":" + docked + "/" + count);
            }
            return string.Join(" ", report);
        }

        static int AddForestChestBonus(IEnumerable<PickupDock> docks, SpawnData spawnData, System.Random random)
        {
            if (random.NextDouble() >= ForestChestBonusChance) return 0;
            int roll = random.Next(100);
            int requested = roll < 70 ? 1 : roll < 90 ? 2 : roll < 98 ? 3 : 4;
            int awarded = 0;
            for (int i = 0; i < requested; i++)
            {
                bool mould = random.NextDouble() < .30;
                var item = Item.GetByPrefabHash(mould ? 22498u : 24774u);
                var definition = mould
                    ? MouldDefinition.GetDefinition(Item.GetByPrefabHash(HebiosBladePrefabs[random.Next(HebiosBladePrefabs.Length)]))
                    : null;
                if (item == null || (mould && definition == null)) continue;
                foreach (var dock in docks.Where(dock => dock != null && dock.QuantityStored == 0 &&
                    dock.CheckAllowed(item) == PickupDock.AllowedResult.Ok))
                {
                    var entity = SpawnHelper.SpawnUnchunked(item.Prefab, spawnData ?? SpawnData.Default);
                    if (entity == null) break;
                    bool docked = false;
                    try
                    {
                        var pickup = entity.CommonPickup;
                        if (pickup == null) continue;
                        if (definition != null)
                        {
                            var smithingMould = entity.GetComponentInChildren<Mould>(true);
                            if (smithingMould == null) continue;
                            smithingMould.SetDefinition(definition, false);
                        }
                        docked = pickup.DockInto(null, dock, 1, true) == 0;
                    }
                    finally
                    {
                        if (!docked && !entity.IsBeingDestroyed) entity.SceneDestroy();
                    }
                    if (!docked) continue;
                    awarded++;
                    break;
                }
            }
            return awarded;
        }
    }
}
#endif
