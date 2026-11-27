#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Alta.Chunks;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string MobLimitsFilename = "mob-limits.json";
        const string EmptyMobLimits = "{\n  \"version\": 1,\n  \"defaults\": {},\n  \"biomes\": {},\n  \"chunks\": {}\n}\n";
        const uint StandardGoteraHash = 9466, BirchGoteraHash = 2370, WalnutGoteraHash = 38096,
            AshGoteraHash = 61448, RedwoodGoteraHash = 27128, GreaterGoteraHash = 19034;

        sealed class MobKind
        {
            internal readonly string Family, Variant;
            internal readonly bool Wildlife;

            internal MobKind(string family, string variant = null, bool wildlife = false)
            {
                Family = family;
                Variant = variant;
                Wildlife = wildlife;
            }
        }

        // Network prefab hashes are stable in the stock catalog. Keep effects, seeds,
        // spawners and parent templates out of the living population counts.
        static readonly Dictionary<uint, MobKind> mobKinds = new Dictionary<uint, MobKind>
        {
            [StandardGoteraHash] = new MobKind("gotera", "goteraStandard"),
            [BirchGoteraHash] = new MobKind("gotera", "goteraBirch"),
            [WalnutGoteraHash] = new MobKind("gotera", "goteraWalnut"),
            [AshGoteraHash] = new MobKind("gotera", "goteraAsh"),
            [RedwoodGoteraHash] = new MobKind("gotera", "goteraRedwood"),
            [GreaterGoteraHash] = new MobKind("gotera", "goteraGreater"),
            [62050] = new MobKind("spriggull"),
            [13804] = new MobKind("turabada", "turabadaStandard"),
            [63878] = new MobKind("turabada", "turabadaShort"),
            [41172] = new MobKind("turabada", "turabadaLarge"),
            [39056] = new MobKind("turabada"), [8298] = new MobKind("turabada"),
            [45716] = new MobKind("turabada"), [37176] = new MobKind("turabada"), [62968] = new MobKind("turabada"),
            [37642] = new MobKind("deathFern"),
            [65004] = new MobKind("motherFern"),
            [24402] = new MobKind("vineAttackFern"),
            [42430] = new MobKind("dais", "daisStandard", wildlife: true),
            [30180] = new MobKind("dais", "daisAntler", wildlife: true),
            [31838] = new MobKind("dais", "daisChild", wildlife: true),
            [8530] = new MobKind("dais", "daisRed", wildlife: true),
            [18358] = new MobKind("dais", "daisAntlerRed", wildlife: true),
            [13444] = new MobKind("dais", "daisChildRed", wildlife: true),
            [9140] = new MobKind("babu", wildlife: true),
            [54404] = new MobKind("dragonfly", wildlife: true),
        };

        static readonly Dictionary<string, int> mobLimitKeys = mobKinds.Values
            .SelectMany(mob => mob.Variant == null ? new[] { (mob.Family, mob.Wildlife) } :
                new[] { (mob.Family, mob.Wildlife), (mob.Variant, mob.Wildlife) })
            .GroupBy(entry => entry.Item1, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Item2 ? CrowdPolicy.CreaturesPerChunk : CrowdPolicy.MaxEnemiesPerChunk,
                StringComparer.OrdinalIgnoreCase);

        sealed class AmbientCrowdLimits
        {
            internal int EnemyNeighborhood, GoteraNeighborhood;
            internal float GoteraSpacing;
            internal bool PreferGotera;
        }

        sealed class MobLimitPlan
        {
            internal readonly Dictionary<string, int> Defaults = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, Dictionary<string, int>> Biomes = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, Dictionary<string, int>> Chunks = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            internal AmbientCrowdLimits Crowd;
            internal bool HasLimits => Defaults.Count != 0 || Biomes.Count != 0 || Chunks.Count != 0;

            internal int? Limit(string chunk, string biome, string key)
            {
                if (key == null) return null;
                if (chunk != null && Chunks.TryGetValue(chunk, out var chunkLimits) && chunkLimits.TryGetValue(key, out int local)) return local;
                if (biome != null && Biomes.TryGetValue(biome, out var biomeLimits) && biomeLimits.TryGetValue(key, out int natural)) return natural;
                return Defaults.TryGetValue(key, out int fallback) ? (int?)fallback : null;
            }
        }

        static MobLimitPlan mobLimitPlan = new MobLimitPlan();
        static readonly Dictionary<(Chunk, string), int> mobLimitCounts = new Dictionary<(Chunk, string), int>();

        static void LoadMobLimits()
        {
            string path = Path.Combine(directory, MobLimitsFilename);
            mobLimitPlan = new MobLimitPlan();
            try
            {
                if (!File.Exists(path))
                {
                    ReplaceLayoutFile(path, EmptyMobLimits);
                    MelonLogger.Msg("FOREST_MOB_LIMITS_INSTALLED " + path);
                }
                if (new FileInfo(path).Length > MaximumLayoutBytes)
                    throw new InvalidDataException(MobLimitsFilename + " exceeds the maximum JSON size.");
                mobLimitPlan = ParseMobLimits(File.ReadAllText(path));
                MelonLogger.Msg($"FOREST_MOB_LIMITS_READY defaults={mobLimitPlan.Defaults.Count} biomes={mobLimitPlan.Biomes.Count} chunks={mobLimitPlan.Chunks.Count}");
                if (mobLimitPlan.Crowd is AmbientCrowdLimits crowd)
                    MelonLogger.Msg(FormattableString.Invariant($"FOREST_MOB_CROWD_PROFILE enemiesNeighborhood={crowd.EnemyNeighborhood} goteraNeighborhood={crowd.GoteraNeighborhood} goteraSpacing={crowd.GoteraSpacing} preferGotera={crowd.PreferGotera}"));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException || error is InvalidDataException)
            {
                MelonLogger.Warning($"FOREST_MOB_LIMITS_IGNORED {error.Message} Existing population rules will be used.");
            }
        }

        static MobLimitPlan ParseMobLimits(string json)
        {
            var root = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (root["version"]?.Type != JTokenType.Integer || root["version"].ToString(Formatting.None) != "1")
                throw new InvalidDataException("Set mob-limits.json version to 1.");
            foreach (var property in root.Properties())
                if (property.Name != "version" && property.Name != "defaults" && property.Name != "biomes" && property.Name != "chunks" && property.Name != "crowd")
                    throw new InvalidDataException("Unknown mob-limits.json section " + property.Name + ".");

            var plan = new MobLimitPlan();
            if (root["crowd"] != null) plan.Crowd = ReadAmbientCrowdLimits(ReadMobLimitObject(root, "crowd"));
            ReadMobLimits(ReadMobLimitObject(root, "defaults"), plan.Defaults);
            ReadScopedMobLimits(ReadMobLimitObject(root, "biomes"), plan.Biomes,
                name => BiomePaintPlan.Names.Contains(name, StringComparer.OrdinalIgnoreCase));
            ReadScopedMobLimits(ReadMobLimitObject(root, "chunks"), plan.Chunks,
                name => Regex.IsMatch(name, @"^Chunk (0|[1-9][0-9]{0,3})-(0|[1-9][0-9]{0,3})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            return plan;
        }

        static AmbientCrowdLimits ReadAmbientCrowdLimits(JObject section)
        {
            foreach (var property in section.Properties())
                if (property.Name != "enemiesPerNeighborhood" && property.Name != "goteraPerNeighborhood" &&
                    property.Name != "goteraSpacingMeters" && property.Name != "preferGotera")
                    throw new InvalidDataException("Unknown crowd setting " + property.Path + ".");

            int enemies = Number("enemiesPerNeighborhood", CrowdPolicy.EnemiesPerNeighborhood, 1, CrowdPolicy.MaxEnemiesPerNeighborhood);
            int gotera = Number("goteraPerNeighborhood", Math.Min(CrowdPolicy.GoteraPerNeighborhood, enemies), 0, enemies);
            var preference = section["preferGotera"];
            if (preference != null && preference.Type != JTokenType.Boolean)
                throw new InvalidDataException("crowd.preferGotera must be true or false.");
            return new AmbientCrowdLimits
            {
                EnemyNeighborhood = enemies,
                GoteraNeighborhood = gotera,
                GoteraSpacing = Number("goteraSpacingMeters", (int)CrowdPolicy.GoteraSpacingMeters, 18, 40),
                PreferGotera = (bool?)preference ?? false,
            };

            int Number(string key, int fallback, int minimum, int maximum)
            {
                var value = section[key];
                if (value == null) return fallback;
                if (value.Type != JTokenType.Integer || !int.TryParse(value.ToString(Formatting.None), NumberStyles.None,
                        CultureInfo.InvariantCulture, out int amount) || amount < minimum || amount > maximum)
                    throw new InvalidDataException($"{value.Path} must be a whole number from {minimum} to {maximum}.");
                return amount;
            }
        }

        static JObject ReadMobLimitObject(JObject root, string key)
        {
            var token = root[key];
            if (token == null) return new JObject();
            return token as JObject ?? throw new InvalidDataException(token.Path + " must be a JSON object.");
        }

        static void ReadScopedMobLimits(JObject section, Dictionary<string, Dictionary<string, int>> scopes, Func<string, bool> validScope)
        {
            foreach (var property in section.Properties())
            {
                if (!validScope(property.Name)) throw new InvalidDataException("Unknown mob limit scope " + property.Path + ".");
                if (scopes.ContainsKey(property.Name)) throw new InvalidDataException("Duplicate mob limit scope " + property.Path + ".");
                var limits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                ReadMobLimits(ReadMobLimitObject(section, property.Name), limits);
                scopes.Add(property.Name, limits);
            }
        }

        static void ReadMobLimits(JObject section, Dictionary<string, int> limits)
        {
            foreach (var property in section.Properties())
            {
                if (!mobLimitKeys.TryGetValue(property.Name, out int maximum))
                    throw new InvalidDataException("Unknown ambient mob " + property.Path + ".");
                if (property.Value.Type != JTokenType.Integer ||
                    !int.TryParse(property.Value.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out int amount) || amount > maximum)
                    throw new InvalidDataException($"{property.Path} must be a whole number from 0 to {maximum}.");
                if (limits.ContainsKey(property.Name)) throw new InvalidDataException("Duplicate mob limit " + property.Path + ".");
                limits.Add(property.Name, amount);
            }
        }

        static bool IsGoteraHash(uint hash) => mobKinds.TryGetValue(hash, out var mob) && mob.Family == "gotera";

        static uint ThemedGoteraHash(uint nativeHash, string biome)
        {
            if (nativeHash == GreaterGoteraHash || !IsGoteraHash(nativeHash)) return nativeHash;
            return GoteraHashForBiome(biome) ?? nativeHash;
        }

        static uint? GoteraHashForBiome(string biome)
        {
            switch (biome)
            {
                case "Standard Woods Biome Folder": return StandardGoteraHash;
                case "Birch Woods Biome": return BirchGoteraHash;
                case "Walnut Woods Biome": return WalnutGoteraHash;
                case "Ash Woods Biome": return AshGoteraHash;
                case "Redwood Biome": return RedwoodGoteraHash;
                default: return null;
            }
        }

        static NetworkPrefab AmbientMobForBiome(NetworkPrefab prefab, string biome)
        {
            if (prefab.Hash == GreaterGoteraHash) return null;
            uint hash = ThemedGoteraHash(prefab.Hash, biome);
            return hash == prefab.Hash ? prefab : PrefabManager.GetPrefab(hash) ?? prefab;
        }

        static uint? PreferredAmbientGotera(BiomeSphereManager manager, string biome, Vector3 position)
        {
            if (mobLimitPlan.Crowd?.PreferGotera != true || biome == null || biome == "Deadwood Biome") return null;
            if (GoteraHashForBiome(biome) is uint themed) return themed;
            // Mixed biomes have no Gotera variants. Borrow from the nearest painted wood within
            // three cells so adjacent woods and clearings retain the same theme.
            uint nearest = StandardGoteraHash;
            if (!paintedBiomes.TryGetValue(manager, out var painted)) return nearest;
            int cellX = Mathf.FloorToInt(position.x / 64), cellZ = Mathf.FloorToInt(position.z / 64);
            float nearestDistance = float.MaxValue;
            for (int x = cellX - 3; x <= cellX + 3; x++)
            for (int z = cellZ - 3; z <= cellZ + 3; z++)
            {
                if (!painted.TryGetValue(BiomePaintPlan.Key(x, z), out var cell) ||
                    !(GoteraHashForBiome(cell.Biome.name) is uint hash)) continue;
                float dx = cell.Origin.x - position.x, dz = cell.Origin.z - position.z;
                float distance = dx * dx + dz * dz;
                if (distance >= nearestDistance) continue;
                nearest = hash;
                nearestDistance = distance;
            }
            return nearest;
        }

        static NetworkPrefab SelectForestAmbientCreature(IPopulationFolder folder, NetworkPrefab native, string biome, Vector3 position, int kind,
            uint? preferredGoteraHash)
        {
            var chunk = folder.Entity.Chunk;
            if (native != null && IsGoteraHash(native.Hash)) native = AmbientMobForBiome(native, biome);
            var crowd = mobLimitPlan.Crowd;
            if (preferredGoteraHash is uint hash)
            {
                var preferred = PrefabManager.GetPrefab(hash);
                if (preferred != null && HasRoom(preferred)) return preferred;
                if (native == preferred) return null;
            }
            return native != null && HasRoom(native) ? native : null;

            bool HasRoom(NetworkPrefab prefab)
            {
                if (!ConfiguredMobHasRoom(chunk,biome,prefab.Hash,out int? familyLimit) ||
                    !ReducedSpeciesHasRoom(folder.Population,prefab,familyLimit.HasValue)) return false;
                bool gotera = IsGoteraHash(prefab.Hash);
                if (gotera && !CrowdRoomWithGoteraLimit(chunk,kind,true,familyLimit??CrowdPolicy.GoteraPerChunk)) return false;
                return CreatureSpawnSpaceWithSpacing(position,gotera,kind==1,
                    crowd?.GoteraSpacing??CrowdPolicy.GoteraSpacingMeters,kind:kind);
            }
        }

        static void CountConfiguredMob(Chunk chunk, NetworkPrefab prefab)
        {
            if (!mobLimitPlan.HasLimits || prefab == null || !mobKinds.TryGetValue(prefab.Hash, out var mob)) return;
            Increment(mob.Family);
            if (mob.Variant != null) Increment(mob.Variant);

            void Increment(string key)
            {
                var entry = (chunk, key);
                mobLimitCounts.TryGetValue(entry, out int count);
                mobLimitCounts[entry] = count + 1;
            }
        }

        static bool ConfiguredMobHasRoom(Chunk chunk, string biome, uint hash, out int? familyLimit)
        {
            familyLimit = null;
            if (!mobLimitPlan.HasLimits || !mobKinds.TryGetValue(hash, out var mob)) return true;
            string chunkName = chunk.ChunkIdentifier;
            familyLimit = mobLimitPlan.Limit(chunkName, biome, mob.Family);
            int? variantLimit = mobLimitPlan.Limit(chunkName, biome, mob.Variant);
            if (!familyLimit.HasValue && !variantLimit.HasValue) return true;
            RefreshCrowd();
            return BelowLimit(mob.Family, familyLimit) && BelowLimit(mob.Variant, variantLimit);

            bool BelowLimit(string key, int? limit) => !limit.HasValue ||
                (mobLimitCounts.TryGetValue((chunk, key), out int live) ? live : 0) < limit.Value;
        }
    }
}
#endif
