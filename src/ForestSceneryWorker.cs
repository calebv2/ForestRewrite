#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Global;
using Alta.Networking.Servers;
using Alta.Static;
using EmbedIO;
using HarmonyLib;
using MelonLoader;
using Newtonsoft.Json;
using UnityEngine;
using Path = System.IO.Path;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static bool sceneryWorkerMode;
        static SceneryWorkerConfig standaloneSceneryWorker;
        static bool sceneryWorkerBooted, sceneryWorkerStarted;

        static void InitializeStandaloneSceneryWorker(HarmonyLib.Harmony harmony)
        {
            const string launchFlag = "/forest_scenery_worker";
            var args = Environment.GetCommandLineArgs();
            if (!args.Contains(launchFlag)) return;

            string game = Path.GetFullPath(Environment.CurrentDirectory);
            var root = Directory.GetParent(game);
            int appDataArgument = Array.IndexOf(args, "/app_data_path");
            if (!sceneryWorkerMode || root == null ||
                !root.Name.StartsWith("ForestScenery-", StringComparison.Ordinal) || Path.GetFileName(game) != "game" ||
                !args.Contains("/force_offline") || !Application.isBatchMode ||
                appDataArgument < 0 || appDataArgument + 1 >= args.Length ||
                !string.Equals(Path.GetFullPath(args[appDataArgument + 1]), Path.Combine(root.FullName, "appdata"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The forest scenery worker requires its own offline game copy and save directory.");

            var config = ReadSceneryWorkerConfig();
            if (config.ExpectedSeed < 0 || config.ExpectedServerId != -1 || config.GamePort < 1024 ||
                config.GamePort > 65535 || config.WebPort < 1024 || config.WebPort > 65535 || config.GamePort == config.WebPort)
                throw new InvalidOperationException("Invalid scenery worker seed, world ID, or ports.");
            if (string.IsNullOrWhiteSpace(config.ExpectedStaticKey)) throw new InvalidOperationException("A scenery cache identity is required.");

            standaloneSceneryWorker = config;
            harmony.Patch(AccessTools.Method(typeof(Alta.WebServer.WebServerThread), "<Create>b__4_0"),
                prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(SetSceneryWorkerWebOptions)));
            ApplicationStartupManager.Started += SceneryWorkerGameBooted;
        }

        static bool SetSceneryWorkerWebOptions(WebServerOptions __0)
        {
            __0.WithUrlPrefix("http://127.0.0.1:" + standaloneSceneryWorker.WebPort).WithMode(HttpListenerMode.EmbedIO);
            return false;
        }

        static void SceneryWorkerGameBooted()
        {
            ApplicationStartupManager.Started -= SceneryWorkerGameBooted;
            sceneryWorkerBooted = true;
        }

        static void StartStandaloneSceneryWorker()
        {
            if (standaloneSceneryWorker == null || !ApplicationManager.IsHeadless || !sceneryWorkerBooted ||
                sceneryWorkerStarted || GameModeManager.CurrentMode != null) return;
            var settings = GlobalSettings<MenuSettings>.Instance;
            if (settings == null) return;
            sceneryWorkerStarted = true;
            Application.targetFrameRate = 180;
            _ = StartStandaloneSceneryWorld(settings);
        }

        static async Task StartStandaloneSceneryWorld(MenuSettings settings)
        {
            try
            {
                if (!await GameModeManager.StartServer(settings.LocalGameServerAccess(0), true, false, standaloneSceneryWorker.GamePort, true))
                    throw new InvalidOperationException("Could not start the offline copy. Check whether the worker ports are available.");
            }
            catch (Exception error)
            {
                MelonLogger.Error("FOREST_SCENERY_WORKER_FAILED: " + error);
                Application.Quit(1);
            }
        }
        sealed class StaticSceneryAudit : IDisposable
        {
            readonly StreamWriter counts, details;
            readonly Dictionary<(uint, Vector3, Quaternion, Vector3), string> locations =
                new Dictionary<(uint, Vector3, Quaternion, Vector3), string>();
            int checkedChunks;

            internal StaticSceneryAudit(string output)
            {
                counts = new StreamWriter(Path.Combine(output, "static-placement-audit.csv"));
                details = new StreamWriter(Path.Combine(output, "static-placement-details.csv"));
                counts.WriteLine("chunk,planned,staticSpawns,generationCores,splines,other,filtered,invalid,uncertain,authored,large,supported,lowered,duplicateWithinChunk,overlapOtherChunk,maxLoweringMetres");
                details.WriteLine("chunk,pieceId,prefab,finding,x,y,z,correctedY,delta,otherChunk");
            }

            void Detail(string chunk, uint id, string prefab, string status, Vector3 point, float correctedY, string other = "")
            {
                // Quoted prefab names and invariant coordinates make the report usable across locales.
                string name = "\"" + prefab.Replace("\"", "\"\"") + "\"";
                details.WriteLine(FormattableString.Invariant(
                    $"{chunk},{id},{name},{status},{point.x:R},{point.y:R},{point.z:R},{correctedY:R},{point.y-correctedY:R},{other}"));
            }

            internal void Check(ForestGenerator owner, LocationChunk chunk, Instruction[] planned)
            {
                int spawns = 0, cores = 0, splines = 0, other = 0, filtered = 0, invalid = 0,
                    uncertain = 0, authored = 0, large = 0, supported = 0, lowered = 0,
                    duplicates = 0, overlapOther = 0;
                float peak = 0;
                string name = chunk.ChunkIdentifier;
                var seen = new HashSet<(uint, Vector3, Quaternion, Vector3)>();
                foreach (var instruction in planned)
                {
                    if (!(instruction is SpawnInstruction spawn))
                    {
                        if (instruction is ForestGCoreInstruction) cores++;
                        else if (instruction is SplineInstruction)
                        {
                            splines++;
                            uint pieceId = Get<uint>(instruction, "contentId");
                            var prefab = StaticEnvironmentPiece.Load(pieceId)?.Prefab;
                            if (prefab != null && prefab.name.IndexOf("bridge", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                var midpoint = (Get<Vector3>(instruction, "a") + Get<Vector3>(instruction, "d")) / 2f;
                                Detail(name, pieceId, prefab.name, "bridge-spline-midpoint", midpoint, midpoint.y);
                            }
                        }
                        else other++;
                        continue;
                    }
                    spawns++;
                    uint id = Get<uint>(spawn, "contentId");
                    var point = Get<Vector3>(spawn, "position");
                    var key = SceneryPlacementKey(spawn, point);
                    var profile = SceneryGroundingProfile(id);
                    if (!seen.Add(key))
                    {
                        duplicates++;
                        Detail(name, id, profile.Name, "duplicate-within-chunk-removed", point, point.y);
                        continue;
                    }
                    if (!FiniteScenery(point) || !FiniteScenery(key.Rotation) || !FiniteScenery(key.Scale)
                        || string.IsNullOrEmpty(profile.Name))
                    {
                        invalid++;
                        Detail(name, id, profile.Name, "invalid-transform-or-missing-prefab", point, point.y);
                        continue;
                    }
                    if (!AllowsForestPlacement(spawn, owner, point, StaticSpawnRadius(spawn, PieceRadius(spawn)))
                        || !KeepWoodlandScenery(spawn, owner, point) || !KeepDecoration(spawn, point))
                    {
                        filtered++;
                        continue;
                    }
                    var placement = MeasureScenerySupport(owner, spawn, point);
                    switch (placement.Status)
                    {
                        case "authored":
                            authored++;
                            if (profile.Name.IndexOf("bridge", StringComparison.OrdinalIgnoreCase) >= 0
                                || profile.Name.StartsWith("terrain_", StringComparison.OrdinalIgnoreCase))
                                Detail(name, id, profile.Name, placement.Status, point, point.y);
                            break;
                        case "large":
                            large++;
                            break;
                        case "supported":
                            supported++;
                            break;
                        case "lowered":
                            lowered++;
                            peak = Math.Max(peak, placement.Gap);
                            Detail(name, id, profile.Name, placement.Status, point, placement.Position.y);
                            break;
                        default:
                            uncertain++;
                            Detail(name, id, profile.Name, placement.Status, point, point.y);
                            break;
                    }
                    key = SceneryPlacementKey(spawn, placement.Position);
                    if (locations.TryGetValue(key, out string first))
                    {
                        if (first != name)
                        {
                            overlapOther++;
                            Detail(name, id, profile.Name, "matching-pose-other-chunk-review", point, placement.Position.y, first);
                        }
                    }
                    else locations.Add(key, name);
                }
                counts.WriteLine(FormattableString.Invariant(
                    $"{name},{planned.Length},{spawns},{cores},{splines},{other},{filtered},{invalid},{uncertain},{authored},{large},{supported},{lowered},{duplicates},{overlapOther},{peak:R}"));
                if (++checkedChunks % 10 == 0) Flush();
            }

            internal void Flush()
            {
                counts.Flush();
                details.Flush();
            }

            public void Dispose()
            {
                counts.Dispose();
                details.Dispose();
            }
        }

        sealed class SceneryWorkerConfig
        {
            public int ExpectedSeed { get; set; } = -1;
            public int ExpectedServerId { get; set; } = -1;
            public bool AllChunks { get; set; }
            public string[] Chunks { get; set; }
            public string ExpectedStaticKey { get; set; }
            public int GamePort { get; set; }
            public int WebPort { get; set; }
            public int ShardIndex { get; set; }
            public int ShardCount { get; set; } = 1;
        }

        static SceneryWorkerConfig ReadSceneryWorkerConfig() => JsonConvert.DeserializeObject<SceneryWorkerConfig>(
            File.ReadAllText(Path.Combine(directory, "SceneryWorker.json"))) ?? throw new InvalidDataException("The scenery worker request is empty.");

        static async Task ExportSceneryCaches(ForestGenerator owner, ForestGeneration generation)
        {
            try
            {
                if (bakedTrials.ContainsKey(owner)) throw new InvalidOperationException("Scenery worker requires procedural mode.");
                var config = standaloneSceneryWorker ?? ReadSceneryWorkerConfig();
                int seed = Get<int>(owner, "seed");
                int serverId = ServerHandler.Current.ServerInfo.Identifier;
                if (config.ExpectedSeed != seed || config.ExpectedServerId != serverId)
                    throw new InvalidDataException("Worker world identity does not match the request. Actual server ID " + serverId + ", seed " + seed);
                string staticKey = For(owner).StaticKey;
                if (!string.IsNullOrWhiteSpace(config.ExpectedStaticKey) && config.ExpectedStaticKey != staticKey)
                    throw new InvalidDataException("The copied world settings do not match the server's scenery identity. Start the server once with the current settings, then stop it and retry.");
                if (config.ShardCount < 1 || config.ShardCount > 4 || config.ShardIndex < 0 || config.ShardIndex >= config.ShardCount)
                    throw new InvalidDataException("Invalid scenery worker shard.");
                if (!config.AllChunks && (config.Chunks == null || config.Chunks.Length == 0)) throw new InvalidDataException("List at least one chunk or select AllChunks.");

                var eligible = ForestSceneryChunks(owner)
                    .ToDictionary(c => c.ChunkIdentifier, StringComparer.Ordinal);
                var ordered = config.AllChunks ? eligible.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value) :
                    config.Chunks.Distinct(StringComparer.Ordinal).Select(name => eligible.TryGetValue(name, out var chunk) ? chunk :
                    throw new InvalidDataException("Worker chunk is outside the forest or missing: " + name));
                var chunks = ordered.Where((_, index) => index % config.ShardCount == config.ShardIndex).ToArray();
                if (chunks.Length == 0) throw new InvalidDataException("The scenery worker shard has no chunks.");
                string output = Path.Combine(directory, "WorkerCache", serverId + "-" + seed + "-" + staticKey);
                Directory.CreateDirectory(output);
                string manifestPath = Path.Combine(output, "manifest.json");
                if (File.Exists(manifestPath)) File.Delete(manifestPath);
                var entries = new List<object>(chunks.Length);

                MelonLogger.Msg("FOREST_SCENERY_WORKER_START chunks=" + chunks.Length + " seed=" + seed + " key=" + For(owner).StaticKey);
                using var audit = new StaticSceneryAudit(output);
                foreach (var chunk in chunks)
                {
                    var instructions = await GenerateChunkInstructions(owner, chunk, generation, planned => audit.Check(owner, chunk, planned));
                    string filename = StaticSceneryCacheName(owner, chunk);
                    string cachePath = Path.Combine(output, filename);
                    string temporary = cachePath + ".tmp";
                    using (var format = new CacheFileFormat())
                    {
                        format.Write(instructions);
                        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            format.WriteTo(stream, CancellationToken.None);
                            stream.Flush(true);
                        }
                    }
                    if (File.Exists(cachePath)) File.Replace(temporary, cachePath, null);
                    else File.Move(temporary, cachePath);
                    using (var stream = File.OpenRead(cachePath))
                    using (var reader = new BinaryReader(stream))
                    using (var sha = SHA256.Create())
                    {
                        if (reader.ReadUInt32() + 4L != stream.Length) throw new InvalidDataException("Native cache length mismatch: " + filename);
                        stream.Position = 0;
                        entries.Add(new { chunk = chunk.ChunkIdentifier, filename, bytes = stream.Length,
                            sha256 = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") });
                    }
                    MelonLogger.Msg("FOREST_SCENERY_WORKER_WRITTEN " + chunk.ChunkIdentifier + " " + entries.Count + "/" + chunks.Length);
                    await Task.Delay(20);
                }

                audit.Flush();
                string manifest = JsonConvert.SerializeObject(new { version = "0.7.13", serverId, seed, staticKey = For(owner).StaticKey,
                    outlineIdentity = identity, biomePaintHash, gameBuild = typeof(ForestGenerator).Assembly.ManifestModule.ModuleVersionId,
                    audit = new { chunks = chunks.Length, summary = "static-placement-audit.csv", details = "static-placement-details.csv" },
                    files = entries }, Formatting.Indented);
                File.WriteAllText(manifestPath + ".tmp", manifest);
                File.Move(manifestPath + ".tmp", manifestPath);
                MelonLogger.Msg("FOREST_SCENERY_WORKER_COMPLETE " + manifestPath);
                if (standaloneSceneryWorker != null) Application.Quit();
            }
            catch (Exception error)
            {
                MelonLogger.Error("FOREST_SCENERY_WORKER_FAILED: " + error);
                if (standaloneSceneryWorker != null) Application.Quit(1);
            }
        }
    }
}
#endif
