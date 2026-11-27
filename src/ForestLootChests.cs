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

        sealed class ChestSite
        {
            public OverworldChunk Chunk;
            public Vector3 Position;
            public Quaternion Rotation;
            public bool Hebios;
            public GeneratedBiome Biome;
        }

        sealed class DailyChest
        {
            public long DueUtcTicks;
            public bool Filling;
        }

        static readonly Dictionary<ForestGenerator, List<ChestSite>> chestSites =
            new Dictionary<ForestGenerator, List<ChestSite>>();
        static readonly Dictionary<OverworldChunk, ChestSite> chestSitesByChunk =
            new Dictionary<OverworldChunk, ChestSite>();
        static readonly Dictionary<NetworkEntityBehaviour, DailyChest> dailyChests =
            new Dictionary<NetworkEntityBehaviour, DailyChest>();
        static readonly HashSet<OverworldChunk> chestWork = new HashSet<OverworldChunk>();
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
            chestSites.Add(owner, sites);
            foreach (var site in sites.Where(site => site.Chunk.IsFullyLoaded)) RequestDailyChestWork(site.Chunk);
            MelonLogger.Msg($"FOREST_CHESTS_PLANNED sites={sites.Count} intervalHours={ForestChestInterval.TotalHours}");
        }

        static bool ChestInsideChunk(OverworldChunk chunk, Vector3 position) =>
            position.x > chunk.Bounds.min.x + 3 && position.x < chunk.Bounds.max.x - 3 &&
            position.z > chunk.Bounds.min.z + 3 && position.z < chunk.Bounds.max.z - 3;

        static void ClearDailyChestSites(ForestGenerator owner)
        {
            if (!chestSites.TryGetValue(owner, out var sites)) return;
            foreach (var site in sites) chestSitesByChunk.Remove(site.Chunk);
            chestSites.Remove(owner);
        }

        static void DailyChestChunkLoaded(OverworldChunk chunk)
        {
            if (chestSitesByChunk.ContainsKey(chunk)) RequestDailyChestWork(chunk);
        }

        static void RunDailyChestRefills()
        {
            if (Time.realtimeSinceStartup < nextChestCheck) return;
            nextChestCheck = Time.realtimeSinceStartup + 15;
            var now = DateTime.UtcNow.Ticks;
            foreach (var entry in dailyChests)
                if (entry.Key && entry.Value.DueUtcTicks <= now &&
                    entry.Key.Entity?.Chunk is OverworldChunk chunk && chunk.IsFullyLoaded)
                    RequestDailyChestWork(chunk);
        }

        static void RequestDailyChestWork(OverworldChunk chunk)
        {
            if (chestWork.Add(chunk)) _ = UpdateDailyChestChunk(chunk);
        }

        static async Task UpdateDailyChestChunk(OverworldChunk chunk)
        {
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Hold(Chunk unloading) => unloading.UnloadingGate.Add(completed.Task);
            chunk.BeganUnloading += Hold;
            try
            {
                await Task.Yield();
                if (!chunk.IsFullyLoaded) return;
                bool changed = chestSitesByChunk.TryGetValue(chunk, out var site) && PlaceDailyChest(site);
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

        static bool PlaceDailyChest(ChestSite site)
        {
            var chunk = site.Chunk;
            var position = site.Position;
            dailyHebiosChest = dailyHebiosChest ?? ChestPrefab("housing/Hebios Storage Chest Gcore");
            dailyStructureChest = dailyStructureChest ?? ChestPrefab("cave structures/parts/Structure Chest");
            var prefab = site.Hebios ? dailyHebiosChest : dailyStructureChest;
            if (chunk.Entities.Entities.Any(entity => entity != null && !entity.IsBeingDestroyed &&
                (entity.Prefab?.Hash == dailyHebiosChest.Hash || entity.Prefab?.Hash == dailyStructureChest.Hash) &&
                DistanceXZ(entity.transform.position, position) < 1)) return false;

            Physics.SyncTransforms();
            if (!Physics.Raycast(position + Vector3.up * .7f, Vector3.down, out var support, 1.4f, ~0,
                QueryTriggerInteraction.Ignore) || support.normal.y < .92f) return false;
            position.y = support.point.y;
            if (Physics.CheckSphere(position + Vector3.up * .7f, .5f, ~0, QueryTriggerInteraction.Ignore)) return false;
            var spawnData = new SpawnData(site.Biome, false, false);
            var entity = SpawnHelper.Spawn(prefab, spawnData, chunk, position, site.Rotation);
            if (entity == null || entity.Chunk != chunk) throw new InvalidOperationException("Forest chest could not be assigned to its chunk.");
            var component = (NetworkEntityBehaviour)entity.GetComponentInChildren<LootModule>(true) ??
                entity.GetComponentInChildren<GeneratedLoot>(true);
            if (component == null)
            {
                entity.SceneDestroy();
                throw new InvalidOperationException("The stock chest has no loot component.");
            }
            dailyChests.Add(component, new DailyChest { DueUtcTicks = DateTime.UtcNow.Ticks });
            MelonLogger.Msg($"FOREST_CHEST_PLACED type={PrefabDisplayName(prefab.name)} chunk={chunk.ChunkIdentifier} position={position}");
            return true;
        }

        static NetworkPrefab ChestPrefab(string path) =>
            Resources.Load<GameObject>("network prefabs/environment/" + path)?.GetComponent<NetworkPrefab>() ??
            throw new InvalidOperationException("Missing stock chest prefab " + path);

        static void RefillDailyChest(NetworkEntityBehaviour component, DailyChest chest, long now)
        {
            var chunk = (OverworldChunk)component.Entity.Chunk;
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
                    var biome = site?.Biome;
                    if (biome?.From == null)
                    {
                        standardChestBiome = standardChestBiome ?? Resources.Load<Biome>("caves/biomes/Forest Standard Woods");
                        if (standardChestBiome == null) throw new InvalidOperationException("Missing stock forest loot biome.");
                        biome = GeneratedBiome.Basic(chestLootRandom.Next(), standardChestBiome);
                    }
                    spawnData = new SpawnData(biome);
                    LootHelper.Spawn(spawnData, docks, Get<float>(component, "incrementingFailChance"));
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
            MelonLogger.Msg($"FOREST_CHEST_REFILLED chunk={chunk.ChunkIdentifier} bonus={bonus} next={new DateTime(chest.DueUtcTicks, DateTimeKind.Utc):O}");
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
