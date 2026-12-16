using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Path = System.IO.Path;
using Alta.Forests;
using Alta.Static;
using MelonLoader;
using Newtonsoft.Json;
#if FOREST_CLIENT
using System.Net;
using System.Threading;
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
            public JoinedServerInfo SourceServer;
            public string TerrainSha256;
            public string SceneryKey;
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
            // Added in 0.7.110. Older servers omit them.
            public string ModVersion { get; set; }
            public string ContentHash { get; set; }
            public string TerrainSha256 { get; set; }
            public string SceneryKey { get; set; }
        }

        // Bump when terrain, trail, river, ridge, Hollow or town code changes what either side
        // builds, so mismatched server and client builds are refused instead of silently diverging.
        const string TerrainRevision = "fr-terrain-0.7.120";
        // The Hollow bundle is not hashed, so decoration-only rebuilds do not lock out clients.
        // Bump this when the cave shell, its colliders, buildings or resource spots change.
        const string HollowShapeRevision = "hollow-shape-2";
        // Structures both roles build in code. Bump when one changes shape.
        const string WatchtowerRevision = "watchtower-2";
        // The Depths: clients must know the Depths floor ids and names before a server spawns them.
        const string DepthsRevision = "depths-well-2";
        static string forestContentHash;
        // Resources Build.ps1 embeds in the client DLL only. They must stay out of the content
        // hash: the server DLL does not have them, so hashing them makes the two roles disagree
        // and every client refuses the server (0.7.123 to 0.7.140 shipped with that fault).
        // Build.ps1 fails the build if a client-only resource is missing from this list.
        static bool IsClientOnlyResource(string name) =>
            name == "ForestRewrite.HollowLight" || name == "ForestRewrite.CottageFurniture";
        // Hash of every embedded resource both roles use to shape the world. Client-only art and
        // the large location bundle (identified by its length) are excluded to keep startup fast.
        static string ForestContentHash()
        {
            if (forestContentHash != null) return forestContentHash;
            var assembly = ForestAssets.Assembly;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var builder = new StringBuilder(TerrainRevision + "|" + HollowShapeRevision + "|" + WatchtowerRevision + "|" + DepthsRevision);
                foreach (var name in assembly.GetManifestResourceNames())
                {
                    if (!name.StartsWith("ForestRewrite.", StringComparison.Ordinal) ||
                        name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || name == "ForestRewrite.RedwoodsHollow" ||
                        IsClientOnlyResource(name)) continue;
                    using (var stream = assembly.GetManifestResourceStream(name))
                    {
                        if (stream == null) continue;
                        if (name == "ForestRewrite.Locations.Bundle" || stream.Length > 32 * 1024 * 1024)
                        {
                            builder.Append('|').Append(name).Append(':').Append(stream.Length);
                            continue;
                        }
                        builder.Append('|').Append(name).Append(':')
                            .Append(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""));
                    }
                }
                var names = builder.ToString().Split('|');
                Array.Sort(names, StringComparer.Ordinal);
                forestContentHash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("|", names))))
                    .Replace("-", "").Substring(0, 24);
            }
            return forestContentHash;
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
            mapSettings.CapLandmarkMobs = false;
            mapSettings.SkipJoinCacheFill = false;
            mapSettings.SkipNightPhantoms = false;
            mapSettings.EnableDepths = false;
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
        enum LayoutSyncOutcome { Synced, NotOffered, Mismatch, Unavailable }

        sealed class LayoutSyncResult
        {
            public LayoutSyncOutcome Outcome;
            public ForestLayout Layout;
            public string Reason;
        }

        static string ServerProfileDirectory(JoinedServerInfo server, int seed)
        {
            var uri = ForestCacheUri(server, LayoutCacheName(seed));
            return Path.Combine(directory, "Servers", CacheHash(uri.GetLeftPart(UriPartial.Authority) + "|" + server.Identifier + "|" + seed));
        }

        // Decide which layout the client builds. The client never rewrites the forest with its own
        // files on a server it cannot confirm: a server without the mod would see buried mobs and
        // invisible walls. Order: fresh server offer, then the last offer saved for this server,
        // then the unmodified game forest.
        static async Task<LayoutSyncResult> ResolveJoinedForestLayout(JoinedServerInfo server, int seed)
        {
            if (server?.ConnectionInfo == null)
                return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Synced, Layout = localLayout, Reason = "local world" };
            LayoutSyncResult last = null;
            // The server publishes after it finishes generating (about 3 minutes after start). A
            // server this client has synced with before is known to run the mod, so a missing offer
            // there means "still generating": keep waiting up to four minutes instead of building the
            // plain forest under the server's custom one. An unknown server answering 404 is let go fast.
            bool knownForestServer = false;
            try { knownForestServer = Directory.Exists(ServerProfileDirectory(server, seed)); } catch (Exception) { }
            // On the shared Redwoods seed even a first-time visitor may arrive
            // while the server is rebuilding its cache and still returning 404.
            bool waitForPublication = knownForestServer || seed == PinnedSeed;
            int attempts = waitForPublication ? 48 : 6;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                last = await GetJoinedForestLayout(server, seed);
                if (!ReferenceEquals(server, JoinedServerInfo.Current)) return last;
                if (last.Outcome == LayoutSyncOutcome.Synced || last.Outcome == LayoutSyncOutcome.Mismatch) return last;
                // A server without the mod answers 404 at once; do not hold its join for long.
                if (last.Outcome == LayoutSyncOutcome.NotOffered && attempt >= 2 && !waitForPublication) break;
                if (attempt == 2 && waitForPublication)
                    MelonLogger.Msg($"FOREST_LAYOUT_WAITING seed={seed}: waiting for the forest layout before loading cached terrain.");
                await Task.Delay(5000);
            }
            var saved = LoadServerProfile(server, seed);
            if (saved != null)
            {
                MelonLogger.Warning($"FOREST_LAYOUT_SYNC_UNAVAILABLE seed={seed} reason={last?.Reason}; using the layout saved from the last visit to this server.");
                return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Synced, Layout = saved, Reason = "saved profile" };
            }
            if (knownForestServer || (seed == PinnedSeed && last?.Outcome != LayoutSyncOutcome.NotOffered))
                return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Mismatch, Reason = "Could not confirm the updated forest layout. Wait for the server to finish starting, then reconnect." };
            if (last?.Outcome == LayoutSyncOutcome.NotOffered && await StockForestMissing(server, seed))
                return await WaitForFirstForest(server, seed);
            return last ?? new LayoutSyncResult { Outcome = LayoutSyncOutcome.Unavailable, Reason = "no response" };
        }

        // A server with neither our layout nor the stock forest is still building one of them. The
        // stock forest cannot load there either, and the game never asks twice, so falling back
        // would leave the player without any forest until they rejoin. Keep asking instead.
        static async Task<LayoutSyncResult> WaitForFirstForest(JoinedServerInfo server, int seed)
        {
            const int noticeAfter = 60;
            MelonLogger.Msg($"FOREST_FIRST_BUILD_WAITING seed={seed}: the server has no forest yet. It will load here as soon as the server finishes building it.");
            ShowForestNotice("This server is still building its forest.\nIt will appear here when it is ready.", 20);
            for (int round = 1; ; round++)
            {
                await Task.Delay(5000);
                if (!ReferenceEquals(server, JoinedServerInfo.Current))
                    return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Unavailable, Reason = "server changed" };
                var offer = await GetJoinedForestLayout(server, seed);
                if (offer.Outcome == LayoutSyncOutcome.Synced || offer.Outcome == LayoutSyncOutcome.Mismatch) return offer;
                if (offer.Outcome == LayoutSyncOutcome.NotOffered && !await StockForestMissing(server, seed)) return offer;
                if (round != noticeAfter) continue;
                MelonLogger.Error("FOREST_FIRST_BUILD_MISSING: the server still has no forest after five minutes. " +
                    "Its owner should check that the Forest Rewrite server half is running and look for FOREST_REWRITE_GENERATION_FAILED in the server log.");
                ShowForestNotice("This server has not finished a forest.\nAsk its owner to check the server log\nfor Forest Rewrite errors.", 30);
            }
        }

        // The game's own message display: readable in the headset and on the desktop.
        static void ShowForestNotice(string text, float seconds)
        {
            var player = PlayerController.Current;
            if (player && player.MessageDisplay) player.MessageDisplay.Display(text, seconds);
        }

        static async Task<bool> StockForestMissing(JoinedServerInfo server, int seed)
        {
            try
            {
                var request = WebRequest.CreateHttp(ForestCacheUri(server, CacheManager.GetCacheName("Forest Nodes " + NativeCache, null, seed)));
                request.AllowAutoRedirect = false;
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                using (deadline.Token.Register(request.Abort))
                using (await request.GetResponseAsync())
                    return false;
            }
            catch (WebException error)
            {
                return (error.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound;
            }
        }

        static bool ValidSceneryKey(string key) =>
            key != null && key.Length == 20 && key.ToUpperInvariant() == key &&
            !Array.Exists(key.ToCharArray(), c => !Uri.IsHexDigit(c));

        static ForestLayout LoadServerProfile(JoinedServerInfo server, int seed)
        {
            try
            {
                string profile = ServerProfileDirectory(server, seed);
                string hashPath = Path.Combine(profile, "content-hash.txt");
                if (!File.Exists(hashPath)) return null;
                var hashes = File.ReadAllLines(hashPath);
                if (hashes.Length != 3 || hashes[0] != ForestContentHash() || !ValidTerrainHash(hashes[1]) || !ValidSceneryKey(hashes[2])) return null;
                var files = new string[layoutFileNames.Length];
                for (int i = 0; i < files.Length; i++)
                {
                    string path = Path.Combine(profile, layoutFileNames[i]);
                    if (!File.Exists(path)) return null;
                    files[i] = File.ReadAllText(path);
                }
                var layout = ParseForestLayout(files);
                if (!layout.Settings.Enabled) return null;
                layout.IsServerLayout = true;
                layout.SourceServer = server;
                layout.TerrainSha256 = hashes[1];
                layout.SceneryKey = hashes[2];
                return layout;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidDataException || error is JsonException || error is ArgumentException)
            {
                MelonLogger.Warning("FOREST_LAYOUT_PROFILE_UNREADABLE: " + error.Message);
                return null;
            }
        }

        static async Task<LayoutSyncResult> GetJoinedForestLayout(JoinedServerInfo server, int seed)
        {
            try
            {
                var uri = ForestCacheUri(server, LayoutCacheName(seed));
                string payload = await DownloadForestLayout(uri);
                if (!ReferenceEquals(server, JoinedServerInfo.Current))
                    return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Unavailable, Reason = "server changed" };
                var offer = JsonConvert.DeserializeObject<ForestLayoutOffer>(payload);
                if (offer == null || offer.Schema != 1 || offer.Seed != seed || offer.ServerId != server.Identifier ||
                    offer.GameBuild != typeof(ForestGenerator).Assembly.ManifestModule.ModuleVersionId)
                    throw new InvalidDataException("Forest layout offer belongs to a different world or game build.");
                if (offer.ContentHash == null)
                    MelonLogger.Warning($"FOREST_LAYOUT_OLD_SERVER: the server runs a Forest Rewrite build older than 0.7.110 and cannot confirm it matches this client ({ModVersion}). Ask the server owner to update.");
                else if (offer.ContentHash != ForestContentHash())
                {
                    string reason = $"server Forest Rewrite {offer.ModVersion ?? "unknown"} (content {offer.ContentHash}) does not match this client {ModVersion} (content {ForestContentHash()})";
                    MelonLogger.Error("FOREST_LAYOUT_VERSION_MISMATCH: " + reason + ". The forest is left unmodified for this session; install the matching client build.");
                    return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Mismatch, Reason = reason };
                }
                var layout = ParseForestLayout(offer.Files);
                if (!layout.Settings.Enabled || layout.Identity != offer.OutlineIdentity)
                    throw new InvalidDataException("Forest layout offer has an invalid outline identity.");
                BiomePaintPlan.Parse(offer.Files[2]).Validate();
                var town = JsonConvert.DeserializeObject<ForestTownPlan>(offer.Files[3]);
                if (town == null || town.Version < 1 || town.Version > LatestTownLayoutVersion || town.Buildings == null)
                    throw new InvalidDataException("Forest layout offer has an invalid town plan.");
                if (offer.ContentHash != null && (!ValidTerrainHash(offer.TerrainSha256) || !ValidSceneryKey(offer.SceneryKey)))
                    return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Mismatch, Reason = "The server did not provide valid forest cache identities." };
                layout.SceneryKey = offer.ContentHash == null ? null : offer.SceneryKey;
                layout.IsServerLayout = true;
                layout.SourceServer = server;
                layout.TerrainSha256 = offer.ContentHash == null ? null : offer.TerrainSha256.ToUpperInvariant();

                string profile = ServerProfileDirectory(server, seed);
                try
                {
                    Directory.CreateDirectory(profile);
                    // The marker commits the complete profile and its matching generated terrain together.
                    string hashPath = Path.Combine(profile, "content-hash.txt");
                    if (File.Exists(hashPath)) File.Delete(hashPath);
                    for (int i = 0; i < layoutFileNames.Length; i++)
                    {
                        string path = Path.Combine(profile, layoutFileNames[i]);
                        ReplaceLayoutFile(path, offer.Files[i], path + ".previous");
                    }
                    // Only a confirmed matching server is remembered as a fallback for later visits.
                    if (offer.ContentHash != null) ReplaceLayoutFile(hashPath, offer.ContentHash + "\n" + layout.TerrainSha256 + "\n" + layout.SceneryKey);
                }
                catch (IOException error) { MelonLogger.Warning("FOREST_LAYOUT_PROFILE_SAVE_FAILED: " + error.Message); }
                catch (UnauthorizedAccessException error) { MelonLogger.Warning("FOREST_LAYOUT_PROFILE_SAVE_FAILED: " + error.Message); }

                MelonLogger.Msg($"FOREST_LAYOUT_SYNCED seed={seed} plan={layout.Identity} points={layout.Boundary.Points.Length} serverVersion={offer.ModVersion ?? "pre-0.7.110"}");
                return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Synced, Layout = layout };
            }
            catch (WebException error) when ((error.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound)
            {
                return new LayoutSyncResult { Outcome = LayoutSyncOutcome.NotOffered, Reason = "the server offers no forest layout" };
            }
            catch (Exception error) when (error is WebException || error is IOException || error is InvalidDataException || error is OperationCanceledException || error is JsonException || error is ArgumentException)
            {
                return new LayoutSyncResult { Outcome = LayoutSyncOutcome.Unavailable, Reason = error.GetType().Name + ": " + error.Message };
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
        static async Task<Action> PublishForestLayout(ForestLayout layout, int seed, string cache, string sceneryKey)
        {
            var server = ServerHandler.Current;
            if (server == null || sceneryWorkerMode) return null;
            try
            {
                string folder = server.SaveUtility.CacheFolder.Path;
                string terrainPath = Path.Combine(folder, TerrainCacheName(cache, seed));
                var terrainHash = await ReadPublishedTerrainHash(terrainPath);
                if (!ReferenceEquals(server, ServerHandler.Current)) return null;
                var offer = new ForestLayoutOffer
                {
                    Schema = 1, ServerId = server.ServerInfo.Identifier, Seed = seed,
                    GameBuild = typeof(ForestGenerator).Assembly.ManifestModule.ModuleVersionId,
                    PublicationId = Guid.NewGuid(),
                    OutlineIdentity = layout.Identity, Files = layout.Files,
                    ModVersion = ModVersion, ContentHash = ForestContentHash(), TerrainSha256 = terrainHash, SceneryKey = sceneryKey
                };
                string payload = JsonConvert.SerializeObject(offer);
                if (Encoding.UTF8.GetByteCount(payload) > MaximumLayoutBytes) throw new InvalidDataException("Forest layout is too large.");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, LayoutCacheName(seed));
                ReplaceLayoutFile(path, payload);
                MelonLogger.Msg($"FOREST_LAYOUT_PUBLISHED seed={seed} plan={layout.Identity} version={ModVersion} content={offer.ContentHash} terrain={terrainHash} scenery={sceneryKey}");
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
