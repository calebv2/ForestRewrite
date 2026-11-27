using System;
using System.IO;
using System.Text;
using Path = System.IO.Path;
using Alta.Forests;
using Alta.Static;
using MelonLoader;
using Newtonsoft.Json;
#if FOREST_CLIENT
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Alta.Networking;
#else
using Alta.Networking.Servers;
#endif

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const int MaximumLayoutBytes = 2 * 1024 * 1024;
        static readonly string[] layoutFileNames = { "settings.json", "forest-rewrite-plan.json", "biome-overrides.json", "forest-town.json" };

        sealed class ForestLayout
        {
            public Settings Settings;
            public Boundary Boundary;
            public string Identity;
            public string[] Files;
#if FOREST_CLIENT
            public bool IsServerLayout { get; set; }
#endif
        }

        sealed class ForestLayoutOffer
        {
            public int Schema { get; set; }
            public int ServerId { get; set; }
            public int Seed { get; set; }
            public Guid GameBuild { get; set; }
            public Guid PublicationId { get; set; }
            public string OutlineIdentity { get; set; }
            public string[] Files { get; set; }
        }

        static ForestLayout ParseForestLayout(string[] files)
        {
            if (files?.Length != layoutFileNames.Length || Array.Exists(files, string.IsNullOrWhiteSpace))
                throw new InvalidDataException("The forest layout must contain all four JSON files.");
            var config = JsonConvert.DeserializeObject<Settings>(files[0]) ?? throw new InvalidDataException("Empty settings.");
            config.EnableForestCave = false;
            var result = new ForestLayout { Settings = config, Files = files };
            if (!config.Enabled) return result;

            var plan = JsonConvert.DeserializeObject<Plan>(files[1]);
            if (plan?.boundary == null || (plan.protectedAreas?.Length ?? 0) != 0)
                throw new InvalidDataException("Forest Rewrite requires an outer boundary without protected areas inside it.");
            result.Boundary = new Boundary(plan.boundary);
            if (config.LandmarkCount < 0 || config.LandmarkCount > 60 || float.IsNaN(config.LandmarkSpacing) || config.LandmarkSpacing < 150 || config.LandmarkSpacing > 1000)
                throw new InvalidDataException("Landmark settings invalid.");
            if (float.IsNaN(config.BiomeRegionSize) || config.BiomeRegionSize < 200 || config.BiomeRegionSize > 900 || config.HarvestableTreesPerChunk < 0 || config.HarvestableTreesPerChunk > 64)
                throw new InvalidDataException("Biome region size or tree population cap invalid.");
            if (config.RandomPointCount < 500 || config.RandomPointCount > 8000 || config.HardLimit <= config.RandomPointCount || config.HardLimit > 10000)
                throw new InvalidDataException("Point counts invalid; hard limit must exceed random count.");
            if (float.IsNaN(config.MapEdgeHillHeight) || float.IsNaN(config.MapEdgeHillWidth) || float.IsNaN(config.MapEdgeHillCrestInset) || config.MapEdgeHillHeight < 0 || config.MapEdgeHillHeight > 200 || config.MapEdgeHillWidth < 30 || config.MapEdgeHillWidth > 500 || config.MapEdgeHillCrestInset < 10 || config.MapEdgeHillCrestInset >= config.MapEdgeHillWidth)
                throw new InvalidDataException("Map edge hill settings invalid.");
            if (float.IsNaN(config.FillSpacing) || config.FillSpacing < 3 || config.FillSpacing > 20 || float.IsNaN(config.EdgeInset) || config.EdgeInset < 2 || config.EdgeInset > 100)
                throw new InvalidDataException("Spacing or edge inset invalid.");
            if (config.EnemiesPerFolder < 0 || config.CreaturesPerFolder < 0 || config.ActiveEnemyLimit < 0 || config.ActiveCreatureLimit < 0 || config.ActiveEnemyLimit > 1000 || config.ActiveCreatureLimit > 1000 || config.SpawnAttemptsPerTick < 1 || config.SpawnAttemptsPerTick > 5 || double.IsNaN(config.MinimumSpawnIntervalSeconds) || double.IsInfinity(config.MinimumSpawnIntervalSeconds) || config.MinimumSpawnIntervalSeconds < 1)
                throw new InvalidDataException("Population limits invalid.");

            // Retain the established node cache identity for the same layout.
            var mapSettings = JsonConvert.DeserializeObject<Settings>(JsonConvert.SerializeObject(config));
            mapSettings.EnemiesPerFolder = 12;
            mapSettings.CreaturesPerFolder = 9;
            mapSettings.ActiveEnemyLimit = 144;
            mapSettings.ActiveCreatureLimit = 96;
            mapSettings.SpawnAttemptsPerTick = 3;
            mapSettings.MinimumSpawnIntervalSeconds = 3;
            mapSettings.DisableEncounterDynamics = true;
            mapSettings.EnableForestCave = true;
            mapSettings.EnableForestLake = false;
            result.Identity = CacheHash(JsonConvert.SerializeObject(plan.boundary) + JsonConvert.SerializeObject(mapSettings));
            return result;
        }

        static string LayoutCacheName(int seed) => CacheManager.GetCacheName("Forest Layout FR740", null, seed);

        static void ReplaceLayoutFile(string path, string contents, string backup = null)
        {
            if (File.Exists(path) && File.ReadAllText(path) == contents) return;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, contents);
                if (File.Exists(path)) File.Replace(temporary, path, backup);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

#if FOREST_CLIENT
        static async Task<ForestLayout> GetJoinedForestLayout(JoinedServerInfo server, int seed)
        {
            if (server?.ConnectionInfo == null) return null;
            try
            {
                var uri = ForestCacheUri(server, LayoutCacheName(seed));
                string payload = await DownloadForestLayout(uri);
                if (!ReferenceEquals(server, JoinedServerInfo.Current)) return null;
                var offer = JsonConvert.DeserializeObject<ForestLayoutOffer>(payload);
                if (offer == null || offer.Schema != 1 || offer.Seed != seed || offer.ServerId != server.Identifier ||
                    offer.GameBuild != typeof(ForestGenerator).Assembly.ManifestModule.ModuleVersionId)
                    throw new InvalidDataException("Forest layout offer belongs to a different world or game build.");
                var layout = ParseForestLayout(offer.Files);
                if (!layout.Settings.Enabled || layout.Identity != offer.OutlineIdentity)
                    throw new InvalidDataException("Forest layout offer has an invalid outline identity.");
                BiomePaintPlan.Parse(offer.Files[2]).Validate();
                var town = JsonConvert.DeserializeObject<ForestTownPlan>(offer.Files[3]);
                if (town == null || town.Version < 1 || town.Version > LatestTownLayoutVersion || town.Buildings == null)
                    throw new InvalidDataException("Forest layout offer has an invalid town plan.");
                layout.IsServerLayout = true;

                string profile = Path.Combine(directory, "Servers", CacheHash(uri.GetLeftPart(UriPartial.Authority) + "|" + server.Identifier + "|" + seed));
                try
                {
                    Directory.CreateDirectory(profile);
                    for (int i = 0; i < layoutFileNames.Length; i++)
                    {
                        string path = Path.Combine(profile, layoutFileNames[i]);
                        ReplaceLayoutFile(path, offer.Files[i], path + ".previous");
                    }
                }
                catch (IOException error) { MelonLogger.Warning("FOREST_LAYOUT_PROFILE_SAVE_FAILED: " + error.Message); }
                catch (UnauthorizedAccessException error) { MelonLogger.Warning("FOREST_LAYOUT_PROFILE_SAVE_FAILED: " + error.Message); }

                MelonLogger.Msg($"FOREST_LAYOUT_SYNCED seed={seed} plan={layout.Identity} points={layout.Boundary.Points.Length}");
                return layout;
            }
            catch (Exception error) when (error is WebException || error is IOException || error is InvalidDataException || error is OperationCanceledException || error is JsonException || error is ArgumentException)
            {
                if (ReferenceEquals(server, JoinedServerInfo.Current))
                    MelonLogger.Warning($"FOREST_LAYOUT_SYNC_UNAVAILABLE seed={seed} reason={error.GetType().Name}; using local layout files.");
                return null;
            }
        }

        static async Task<string> DownloadForestLayout(Uri uri)
        {
            var request = WebRequest.CreateHttp(uri);
            request.AllowAutoRedirect = false;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
            using (deadline.Token.Register(request.Abort))
            using (var response = (HttpWebResponse)await request.GetResponseAsync())
            using (var source = response.GetResponseStream())
            using (var buffer = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaximumLayoutBytes || source == null)
                    throw new InvalidDataException("Forest layout response is invalid or too large.");
                var chunk = new byte[8192];
                int count;
                while ((count = await source.ReadAsync(chunk, 0, chunk.Length, deadline.Token)) != 0)
                {
                    if (buffer.Length + count > MaximumLayoutBytes) throw new InvalidDataException("Forest layout is too large.");
                    buffer.Write(chunk, 0, count);
                }
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }
#else
        static Action PublishForestLayout(ForestLayout layout, int seed)
        {
            var server = ServerHandler.Current;
            if (server == null || sceneryWorkerMode) return null;
            try
            {
                var offer = new ForestLayoutOffer
                {
                    Schema = 1, ServerId = server.ServerInfo.Identifier, Seed = seed,
                    GameBuild = typeof(ForestGenerator).Assembly.ManifestModule.ModuleVersionId,
                    PublicationId = Guid.NewGuid(),
                    OutlineIdentity = layout.Identity, Files = layout.Files
                };
                string payload = JsonConvert.SerializeObject(offer);
                if (Encoding.UTF8.GetByteCount(payload) > MaximumLayoutBytes) throw new InvalidDataException("Forest layout is too large.");
                string folder = server.SaveUtility.CacheFolder.Path;
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, LayoutCacheName(seed));
                ReplaceLayoutFile(path, payload);
                MelonLogger.Msg($"FOREST_LAYOUT_PUBLISHED seed={seed} plan={layout.Identity}");
                return () =>
                {
                    try
                    {
                        if (File.Exists(path) && File.ReadAllText(path) == payload) File.Delete(path);
                    }
                    catch (IOException error) { MelonLogger.Warning("FOREST_LAYOUT_RETIRE_FAILED: " + error.Message); }
                    catch (UnauthorizedAccessException error) { MelonLogger.Warning("FOREST_LAYOUT_RETIRE_FAILED: " + error.Message); }
                };
            }
            catch (InvalidDataException error) { MelonLogger.Warning("FOREST_LAYOUT_PUBLISH_FAILED: " + error.Message); }
            catch (IOException error) { MelonLogger.Warning("FOREST_LAYOUT_PUBLISH_FAILED: " + error.Message); }
            catch (UnauthorizedAccessException error) { MelonLogger.Warning("FOREST_LAYOUT_PUBLISH_FAILED: " + error.Message); }
            return null;
        }
#endif
    }
}
