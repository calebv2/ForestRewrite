using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Alta.Caves;
using MelonLoader;

namespace ForestRewrite
{
    // The Depths bands. The game builds a cave floor from a "biome": a mix of its stock cave biomes
    // plus attributes (depth, temperature, wetness, glow, danger ...) that decide how likely each
    // element is (roots, mushrooms, crystals, boulders, wyrm and Turabada spots ...). Each band picks
    // its own stock biome, pins some attributes, and scales some elements. Same code on server and
    // client, so both build the same floor. Floors outside a defined band keep the mine's own style
    // for the same depth.
    public sealed partial class ForestRewriteMod
    {
        sealed class DepthsBand
        {
            public string Name;
            // Change whenever the band's look changes: floors already saved in the old look are then
            // left alone and fresh ones are dug (their contents are lost).
            public string Revision;
            public int FirstFloor, LastFloor;
            public string Biome;
            public (string Attribute, float Value)[] Attributes;
            public (string Element, float Scale)[] Elements;
            // Which ore the floor's boulders hold (weights). Null keeps what the cave's depth gives.
            public (uint Hash, float Weight)[] Ore;
            // Cave depth from the band's first floor to its last. DepthTo 0 leaves depth to Attributes.
            public float DepthFrom, DepthTo;
        }

        static readonly DepthsBand[] DepthsBands =
        {
            // Floors 1-10: earthy root tunnels. Depth pinned at 0 (roots are strongest at the top of a
            // cave and the stock wyrm and Turabada spots need depth), mild and damp, no glow, gentle.
            new DepthsBand
            {
                Name = "Root Tunnels", Revision = "roots-3", FirstFloor = 1, LastFloor = 10, Biome = "Basic Caverns",
                Attributes = new[] { ("_Depth", 0f), ("Temperature", 25f), ("Wetness", 45f), ("Luminescence", 0f), ("Danger", .8f) },
                Elements = new[] { ("Roots", 3f), ("Mushrooms", 2f), ("Grass", 1.5f), ("Crystals", .3f), ("Giant Crystals", 0f), ("Crystal Structure", 0f), ("Teleport Totems", 0f) },
                Ore = new[] { (CopperBoulder, .75f), (IronBoulder, .25f) },
            },
            // Floors 11-20: crystal grottos. The stock crystal cave biome at full glow, which fills a floor
            // with blue, pink and green crystals at any depth. Depth stays 0 so the stock wyrm and Turabada
            // numbers stay 0 and the band's own list decides the creatures. Fewer mine leftovers, no roots.
            new DepthsBand
            {
                Name = "Crystal Grottos", Revision = "crystal-2", FirstFloor = 11, LastFloor = 20, Biome = "Crystal Caverns",
                Attributes = new[] { ("_Depth", 0f), ("Luminescence", 100f), ("Danger", .9f) },
                Elements = new[] { ("Crystals", 2f), ("Giant Crystals", 3f), ("Crystal Structure", 1.5f), ("Mining Crystals", 1.5f), ("Sandstone Boulders", .5f), ("Structures", .6f), ("Roots", 0f), ("Teleport Totems", 0f) },
                Ore = new[] { (IronBoulder, .5f), (SilverBoulder, .35f), (CopperBoulder, .15f) },
            },
            // Floors 21-30: mushroom caverns. Warm, damp and half lit, which is what the giant cave
            // mushrooms want. Depth 0 again, so the band's own list decides the creatures.
            new DepthsBand
            {
                Name = "Mushroom Caverns", Revision = "mushroom-2", FirstFloor = 21, LastFloor = 30, Biome = "Basic Caverns",
                Attributes = new[] { ("_Depth", 0f), ("Luminescence", 70f), ("Temperature", 25f), ("Wetness", 50f), ("Danger", 1f) },
                Elements = new[] { ("Large Cave Mushroom", 6f), ("Mushrooms", 3f), ("Grass", 2f), ("Roots", .4f), ("Crystals", .15f), ("Giant Crystals", 0f), ("Crystal Structure", 0f), ("Mining Crystals", .3f), ("Structures", .6f), ("Teleport Totems", 0f) },
                Ore = new[] { (SilverBoulder, .5f), (IronBoulder, .3f), (GoldBoulder, .2f) },
            },
            // From floor 31 the cave depth rises band by band, which wakes the game's own deep-mine
            // danger (wyrms, crystal wyrms, Turabada, explosive boulders, geodes) on top of each band's list.
            // Floors 31-40: damp caves with water mounds.
            new DepthsBand
            {
                Name = "Damp Caves", Revision = "damp-3", FirstFloor = 31, LastFloor = 40, Biome = "Basic Caverns", DepthFrom = 9, DepthTo = 13,
                Attributes = new[] { ("Luminescence", 0f), ("Temperature", 15f), ("Wetness", 60f), ("Danger", 1f) },
                Elements = new[] { ("Water Mounds", 12f), ("Grass", 1.5f), ("Explosion Boulders", .5f), ("Crystals", 0f), ("Giant Crystals", 0f), ("Crystal Structure", 0f), ("Structures", .5f), ("Teleport Totems", 0f) },
                Ore = new[] { (GoldBoulder, .45f), (SilverBoulder, .4f), (IronBoulder, .15f) },
            },
            // Floors 41-50: the old mine. Open, "prosperous" caves fill with the mine's timber works.
            new DepthsBand
            {
                Name = "Old Mine", Revision = "mine-2", FirstFloor = 41, LastFloor = 50, Biome = "Basic Caverns", DepthFrom = 13, DepthTo = 17,
                Attributes = new[] { ("Luminescence", 0f), ("Temperature", 5f), ("Wetness", 10f), ("Prosperity", 2f), ("Openness", 1.4f), ("Size", 1.6f), ("Danger", 1f) },
                Elements = new[] { ("Structures", 2.5f), ("Wall Supports", 2.5f), ("Camp Fires", 4f), ("Water Mounds", .3f), ("Mushrooms", .5f), ("Crystals", 0f), ("Giant Crystals", 0f), ("Crystal Structure", 0f), ("Teleport Totems", 0f) },
                Ore = new[] { (GoldBoulder, .55f), (SilverBoulder, .25f), (MythrilBoulder, .2f) },
            },
            // Floors 51-60: the great halls. As wide and open as the generator digs, a little crystal light.
            new DepthsBand
            {
                Name = "Ruin Halls", Revision = "halls-2", FirstFloor = 51, LastFloor = 60, Biome = "Hebios", DepthFrom = 17, DepthTo = 21,
                Attributes = new[] { ("Luminescence", 25f), ("Temperature", 10f), ("Wetness", 10f), ("Prosperity", 1f), ("Openness", 2f), ("Size", 2f), ("Danger", 1.2f) },
                Elements = new[] { ("Camp Fires", 2f), ("Crystals", .6f), ("Giant Crystals", 0f), ("Explosion Boulders", .6f), ("Teleport Totems", 0f) },
                Ore = new[] { (GoldBoulder, .5f), (MythrilBoulder, .35f), (SilverBoulder, .15f) },
            },
            // Floors 61-70: wyrm nests. Tight, rough tunnels.
            new DepthsBand
            {
                Name = "Wyrm Nests", Revision = "nests-2", FirstFloor = 61, LastFloor = 70, Biome = "Basic Caverns", DepthFrom = 22, DepthTo = 28,
                Attributes = new[] { ("Luminescence", 45f), ("Temperature", 20f), ("Wetness", 30f), ("Openness", .4f), ("Size", .6f), ("Danger", 1.3f) },
                Elements = new[] { ("Explosion Boulders", 1.5f), ("Crystals", .5f), ("Giant Crystals", 0f), ("Structures", .2f), ("Wall Supports", .3f), ("Teleport Totems", 0f) },
                Ore = new[] { (GoldBoulder, .55f), (MythrilBoulder, .45f) },
            },
            // Floors 71-80: deep crystal. Wide caves under forests of giant crystals.
            new DepthsBand
            {
                Name = "Deep Crystal", Revision = "deepcrystal-2", FirstFloor = 71, LastFloor = 80, Biome = "Crystal Caverns", DepthFrom = 28, DepthTo = 34,
                Attributes = new[] { ("Luminescence", 100f), ("Openness", 1.6f), ("Size", 1.8f), ("Danger", 1.3f) },
                Elements = new[] { ("Crystals", 2.5f), ("Giant Crystals", 5f), ("Crystal Structure", 2f), ("Mining Crystals", 2f), ("Structures", .2f), ("Mushrooms", 0f), ("Grass", 0f), ("Teleport Totems", 0f) },
                Ore = new[] { (MythrilBoulder, .6f), (GoldBoulder, .4f) },
            },
            // Floors 81-90: the phantom crypt. Cold, dry, dark and bare.
            new DepthsBand
            {
                Name = "Phantom Crypt", Revision = "crypt-2", FirstFloor = 81, LastFloor = 90, Biome = "Hebios", DepthFrom = 34, DepthTo = 40,
                Attributes = new[] { ("Luminescence", 0f), ("Temperature", 0f), ("Wetness", 0f), ("Openness", .6f), ("Size", 1f), ("Danger", 1.5f) },
                Elements = new[] { ("Wall Supports", 1.5f), ("Structures", .5f), ("Camp Fires", 0f), ("Mushrooms", 0f), ("Grass", 0f), ("Crystals", 0f), ("Giant Crystals", 0f), ("Crystal Structure", 0f), ("Mining Crystals", 0f), ("Teleport Totems", 0f) },
                Ore = new[] { (MythrilBoulder, .7f), (GoldBoulder, .3f) },
            },
            // Floors 91-100: heartwood. The redwoods' deepest roots (roots only grow at depth 0, so the
            // band's own list brings every creature) with gem light.
            new DepthsBand
            {
                Name = "Heartwood", Revision = "heartwood-2", FirstFloor = 91, LastFloor = 100, Biome = "Basic Caverns",
                Attributes = new[] { ("_Depth", 0f), ("Luminescence", 55f), ("Temperature", 25f), ("Wetness", 45f), ("Danger", 1.5f) },
                Elements = new[] { ("Roots", 4f), ("Crystals", 1f), ("Giant Crystals", 1f), ("Large Cave Mushroom", 1f), ("Mushrooms", 1.5f), ("Structures", .3f), ("Teleport Totems", 0f) },
                Ore = new[] { (MythrilBoulder, .75f), (LargeMythrilBoulder, .15f), (GoldBoulder, .1f) },
            },
        };

        const uint CopperBoulder = 65380, IronBoulder = 45344, SilverBoulder = 9144, GoldBoulder = 2584, MythrilBoulder = 27368, LargeMythrilBoulder = 53902;
        static readonly HashSet<uint> DepthsOreBoulders = new HashSet<uint> { CopperBoulder, IronBoulder, SilverBoulder, GoldBoulder, MythrilBoulder, LargeMythrilBoulder };

        static DepthsBand DepthsBandFor(int floor) => DepthsBands.FirstOrDefault(b => floor >= b.FirstFloor && floor <= b.LastFloor);

        // Both ClientSpawn and SetupLayer call PrepareAndStart. Capture the floor
        // only for its synchronous GetBiome call, including nested non-Depths requests.
        [ThreadStatic] static int depthsSettingUp;
        static readonly HashSet<int> depthsBandLogged = new HashSet<int>();

        sealed class DepthsGeneratingBiome : CaveGeneratingBiome
        {
            readonly DepthsBand band; readonly int floor;
            public DepthsGeneratingBiome(int depth, DepthsBand band) : base(depth) { this.band = band; floor = depth + 1; }
            protected override void GenerateAttributes(AttributeSet attributes, System.Random random)
            {
                base.GenerateAttributes(attributes, random);
                foreach (var (name, value) in band.Attributes)
                {
                    var attribute = BiomeResources.Attributes.FirstOrDefault(a => a.name == name);
                    if (attribute != null) attributes.Set(attribute, value);
                }
                // A camp floor is always at depth 0, so the game spawns none of its own creatures there.
                if (band.DepthTo > 0 || IsDepthsCamp(floor))
                {
                    var depthAttribute = BiomeResources.Attributes.FirstOrDefault(a => a.name == "_Depth");
                    float t = band.LastFloor > band.FirstFloor ? (floor - band.FirstFloor) / (float)(band.LastFloor - band.FirstFloor) : 0;
                    if (depthAttribute != null) attributes.Set(depthAttribute, IsDepthsCamp(floor) ? 0f : band.DepthFrom + (band.DepthTo - band.DepthFrom) * Math.Max(0, Math.Min(1, t)));
                }
                // Lab only: step the cave depth through a band to see what each depth brings.
                if (float.TryParse(Environment.GetEnvironmentVariable("FOREST_LAB_DEPTHS_PROBE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float step) && band.Revision.EndsWith("probe"))
                {
                    var depthAttribute = BiomeResources.Attributes.FirstOrDefault(a => a.name == "_Depth");
                    if (depthAttribute != null) attributes.Set(depthAttribute, (floor - band.FirstFloor) * step);
                }
            }
        }

        static void DepthsBiomeBegin(GenerationBase __instance, out int __state)
        {
            __state = depthsSettingUp;
            var streamer = __instance.LayerStreamer;
            depthsSettingUp = OurDepths(streamer) ? DepthsFloorNumber(streamer.LayerIdentifier) : 0;
        }

        static void DepthsBiomeEnd(int __state) { depthsSettingUp = __state; }

        static void DepthsBandBiome(int layer, ref Task<GeneratedBiome> __result)
        {
            int floor = depthsSettingUp;
            if (floor == 0 || layer != floor - 1 || __result == null) return;
            var band = DepthsBandFor(floor);
            __result = ApplyDepthsBand(__result, floor, band);
        }

        static async Task<GeneratedBiome> ApplyDepthsBand(Task<GeneratedBiome> original, int floor, DepthsBand band)
        {
            var stock = await original;
            if (band == null) return DepthsFallbackBiome(stock);
            try
            {
                var biome = BiomeResources.Biomes.FirstOrDefault(b => b.name == band.Biome);
                if (biome == null) throw new InvalidOperationException("no stock biome " + band.Biome);
                var generating = new DepthsGeneratingBiome(floor - 1, band);
                generating.AddWeighting(biome, 1f);
                var built = generating.Generate(stock.Seed, biome, null, 0f);
                foreach (var (name, scale) in band.Elements)
                {
                    var element = built.ElementChances.Keys.FirstOrDefault(e => e.name == name);
                    if (element != null) built.ElementChances[element] *= scale;
                }
                if (depthsBandLogged.Add(floor))
                    MelonLogger.Msg($"FOREST_DEPTHS_BAND floor={floor} band={band.Name} biome={band.Biome} elements=" +
                        string.Join(",", built.ElementChances.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).Select(kv => kv.Key.name + ":" + kv.Value.ToString("0.##"))));
                return built;
            }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_BAND_FAILED floor=" + floor + ": " + e.Message); return DepthsFallbackBiome(stock); }
        }

        // The normal bands all disable teleport totems. If a band is unavailable,
        // keep that rule without mutating the game's cached biome for other mines.
        static GeneratedBiome DepthsFallbackBiome(GeneratedBiome stock)
        {
            if (stock == null || stock.ElementChances == null) return stock;
            Dictionary<Alta.Caves.Element,float> chances = null;
            foreach (var entry in stock.ElementChances)
            {
                if (entry.Key == null || entry.Key.name != "Teleport Totems" || entry.Value == 0f) continue;
                if (chances == null) chances = new Dictionary<Alta.Caves.Element,float>(stock.ElementChances);
                chances[entry.Key] = 0f;
            }
            return chances == null ? stock : new GeneratedBiome(stock.Seed, stock.From, stock.To,
                stock.Transition, stock.BiomeWeightings, stock.Attributes, chances);
        }

#if !FOREST_CLIENT
        static readonly System.Random depthsOreRandom = new System.Random();
        static int depthsOreSeen;
        static readonly Dictionary<int, Dictionary<string, int>> depthsOreSwaps = new Dictionary<int, Dictionary<string, int>>();

        // A cave's rock clusters choose their ore from the cave's depth. On a Depths floor the band chooses.
        // Every spawn in the game goes through SpawnHelper, whichever kind of spawner asked for it.
        static void DepthsOreChunkPrefix(ref Alta.Networking.NetworkPrefab prefab, Alta.Chunks.Chunk chunk) => DepthsOreSwap(ref prefab, chunk, null);
        // A rock cluster spawns its boulders as its own children while it is still being set up, before
        // it has a chunk, so the floor is found from where the cluster stands.
        static void DepthsOreParentPrefix(ref Alta.Networking.NetworkPrefab prefab, Alta.Networking.NetworkEntity chunkingParent)
            => DepthsOreSwap(ref prefab, chunkingParent != null ? chunkingParent.Chunk : null, chunkingParent != null ? chunkingParent.transform.position : (UnityEngine.Vector3?)null);

        static DepthsFloor DepthsFloorAt(UnityEngine.Vector3 position)
        {
            DepthsFloor best = null; float bestDistance = float.MaxValue;
            foreach (var f in depthsFloors.Values)
            {
                var chunk = f.Streamer != null ? f.Streamer.Chunk as Alta.Chunks.LocationChunk : null;
                if (chunk == null || !chunk.Bounds.Contains(position)) continue;
                float d = UnityEngine.Mathf.Abs(chunk.Bounds.center.y - position.y);
                if (d < bestDistance) { best = f; bestDistance = d; }
            }
            return best;
        }

        static void DepthsOreSwap(ref Alta.Networking.NetworkPrefab prefab, Alta.Chunks.Chunk chunk, UnityEngine.Vector3? position)
        {
            if (depthsOreBypass || prefab == null || depthsFloors.Count == 0 || !DepthsOreBoulders.Contains(prefab.Hash)) return;
            try
            {
                var floor = chunk != null ? depthsFloors.Values.FirstOrDefault(f => f.Streamer != null && f.Streamer.Chunk == chunk) : position.HasValue ? DepthsFloorAt(position.Value) : null;
                if (depthsOreSeen < 12 && Environment.GetEnvironmentVariable("FOREST_LAB_LANDMARK_AUDIT") != null | Environment.GetEnvironmentVariable("FOREST_DEPTHS") == "1")
                {
                    depthsOreSeen++;
                    MelonLogger.Msg($"FOREST_DEPTHS_ORE_SEEN prefab={prefab.name} chunk={(chunk == null ? "none" : chunk.ChunkIdentifier)} position={(position.HasValue ? position.Value.ToString("F0") : "none")} floor={(floor == null ? "none" : DepthsFloorNumber(floor.Id).ToString())}");
                }
                if (floor == null) return;
                int number = DepthsFloorNumber(floor.Id);
                var ore = DepthsBandFor(number)?.Ore;
                if (ore == null || ore.Length == 0) return;
                double roll = depthsOreRandom.NextDouble() * ore.Sum(o => o.Weight);
                uint pick = ore[ore.Length - 1].Hash;
                foreach (var o in ore) { roll -= o.Weight; if (roll <= 0) { pick = o.Hash; break; } }
                var swapped = Alta.Networking.PrefabManager.GetPrefab(pick);
                if (swapped == null) return;
                if (!depthsOreSwaps.TryGetValue(number, out var counts)) depthsOreSwaps[number] = counts = new Dictionary<string, int>();
                string key = prefab.name + ">" + swapped.name; counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
                prefab = swapped;
            }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_ORE_FAILED: " + e.Message); }
        }
#endif

        static void InstallDepthsBandPatches(HarmonyLib.Harmony h)
        {
#if !FOREST_CLIENT
            Patch(h, typeof(Alta.Populations.Ecosystem), "ChunkInitializePopulations", null, nameof(ForestOreLoaded));
            { var fade = HarmonyLib.AccessTools.Method(typeof(Alta.Intelligence.Phantom), "FadeOnDay"); if (fade != null) h.Patch(fade, prefix: new HarmonyLib.HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsPhantomDayPrefix))); else MelonLogger.Warning("FOREST_DEPTHS_PHANTOM_HOOK_MISSING"); }
            foreach (var spawn in typeof(SpawnHelper).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Where(m => m.Name == "Spawn"))
            {
                var ps = spawn.GetParameters();
                if (ps.Length == 0 || ps[0].ParameterType != typeof(Alta.Networking.NetworkPrefab)) continue;
                string prefix = ps.Any(p => p.Name == "chunk") ? nameof(DepthsOreChunkPrefix) : ps.Any(p => p.Name == "chunkingParent") ? nameof(DepthsOreParentPrefix) : null;
                if (prefix != null) h.Patch(spawn, prefix: new HarmonyLib.HarmonyMethod(typeof(ForestRewriteMod), prefix));
            }
#endif
            Patch(h, typeof(GenerationBase), "PrepareAndStart", nameof(DepthsBiomeBegin), nameof(DepthsBiomeEnd));
            h.Patch(Method(typeof(CaveLayerManager), "GetBiome"), postfix: new HarmonyLib.HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsBandBiome)));
        }
    }
}
