using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Static;
using MelonLoader;
using Newtonsoft.Json;
using UnityEngine;
using Path = System.IO.Path;
#if FOREST_CLIENT
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using Alta.Networking;
using Alta.Utilities;
#else
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Alta.Networking.Servers;
#endif

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void WriteSceneryCacheIdentity(ForestGenerator owner, string nodeCache, string failedStage = null, Exception failure = null)
        {
            var path = Path.Combine(directory, "scenery-cache-identity.json");
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
#if FOREST_CLIENT
                const string role = "client";
                int? serverId = JoinedServerInfo.Current?.Identifier;
#else
                const string role = "server";
                var server = ServerHandler.Current;
                if (server == null) return;
                int? serverId = server.ServerInfo.Identifier;
#endif
                states.TryGetValue(owner, out var state);
                var report = new
                {
                    version = "0.7.13", modVersion = ModVersion, role,
                    status = failure == null ? "ready" : "failed", failedStage, errorType = failure?.GetType().Name,
                    serverId, seed = Get<int>(owner, "seed"), nodeCache,
                    staticKey = failure == null ? state?.StaticKey : null,
                    outlineIdentity = state?.Layout.Identity ?? identity, outlinePoints = state?.Mask.Points.Length,
                    biomePaintHash = failure == null ? biomePaintHash : null,
                    gameBuild = typeof(ForestGenerator).Assembly.ManifestModule.ModuleVersionId,
                    reportedUtc = DateTime.UtcNow
                };
                File.WriteAllText(temporary, JsonConvert.SerializeObject(report, Formatting.Indented));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                MelonLogger.Msg($"FOREST_CACHE_IDENTITY_WRITTEN role={role} status={report.status} seed={report.seed} key={report.staticKey ?? "unavailable"}");
            }
            catch (IOException error) { MelonLogger.Warning("Could not write forest cache identity: " + error.Message); }
            catch (UnauthorizedAccessException error) { MelonLogger.Warning("Could not write forest cache identity: " + error.Message); }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static OverworldChunk[] ForestSceneryChunks(ForestGenerator owner) =>
            LocationChunk.AllLocationChunks.OfType<OverworldChunk>().Where(chunk => Overlaps(owner, chunk)).ToArray();

        // Keep the same per-chunk key as 0.7.13. This separate native cache is only a readiness signal.
        static string JoinCacheReadyName(ForestGenerator owner) =>
            CacheManager.GetCacheName("Forest Join FR714-" + For(owner).StaticKey, null, Get<int>(owner, "seed"));

        static bool IsCompleteForestCache(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(stream))
                    return stream.Length >= 8 && reader.ReadUInt32() + 4L == stream.Length;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

#if FOREST_CLIENT
        const int ForestPrefetchCount = 2;
        const float ForestPrefetchRadius = 192f;
        const float ForestCacheRetrySeconds = 20f;
        static readonly TimeSpan forestCacheDeadline = TimeSpan.FromSeconds(4);
        static int foregroundSceneryRequests;

        sealed class ForestCacheRefresh
        {
            public ClientCacheManager Manager;
            public JoinedServerInfo Server;
            public string Folder;
            public Task<Dictionary<string, List<string>>> Replacements;
            public readonly Dictionary<string, Task<bool>> Downloads = new Dictionary<string, Task<bool>>(StringComparer.Ordinal);
            public readonly Dictionary<string, float> RetryAfter = new Dictionary<string, float>(StringComparer.Ordinal);
            public readonly SemaphoreSlim TransferSlots = new SemaphoreSlim(4, 4);
            public readonly CancellationTokenSource Lifetime = new CancellationTokenSource();
            public Func<bool> OwnsWorld;
            public int LocalWrites;
            public int RetiredFiles;

            public bool IsCurrent => !Lifetime.IsCancellationRequested && ReferenceEquals(Manager, CacheManager.Instance) &&
                ReferenceEquals(Server, JoinedServerInfo.Current) && (OwnsWorld?.Invoke() ?? true);

            public bool IsCoolingDown(string name) => RetryAfter.TryGetValue(name, out float retryAt) &&
                Time.realtimeSinceStartup < retryAt;
        }

        static void BeginForestCacheRefresh(ForestGenerator owner)
        {
            var server = JoinedServerInfo.Current;
            if (server == null || !(CacheManager.Instance is ClientCacheManager manager)) return;
            string folder = AltaIO.CacheFolder.Path;
            var expectedNames = new HashSet<string>(ForestSceneryChunks(owner).Select(chunk => StaticSceneryCacheName(owner, chunk)), StringComparer.Ordinal);
            string staticKey = For(owner).StaticKey;
            var scene = NetworkSceneManager.Current;
            var refresh = new ForestCacheRefresh
            {
                Manager = manager, Server = server, Folder = folder,
                Replacements = Task.Run(() => FindStaleForestScenery(folder, expectedNames, staticKey))
            };
            refresh.OwnsWorld = () => owner && (scene == null || ReferenceEquals(scene, NetworkSceneManager.Current)) &&
                states.TryGetValue(owner, out var state) && ReferenceEquals(refresh, state.CacheRefresh);
            For(owner).CacheRefresh = refresh;
            MelonLogger.Msg("FOREST_CACHE_ACTIVE key=" + staticKey + " chunks=" + expectedNames.Count);
            _ = RetireAlreadyReplacedForestScenery(owner, refresh);
        }

        static async Task<InstructionSet> ReadOrBuildClientScenery(ForestGenerator owner, LocationChunk chunk, ForestGeneration forest, string name)
        {
            var manager = CacheManager.Instance;
            var refresh = For(owner).CacheRefresh;
            string path = refresh == null ? null : Path.Combine(refresh.Folder, name);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Task<bool> existingDownload = null;
            bool sharedDownload = refresh?.Downloads.TryGetValue(name, out existingDownload) == true;
            if (sharedDownload) await existingDownload;
            if (refresh != null && !refresh.IsCurrent) return new InstructionSet();
            bool onDisk = path != null && IsCompleteForestCache(path);
            if (path != null && !onDisk && File.Exists(path)) await manager.CleanCache(name);

            // Native downloads retry 404s several times. For a cold forest chunk, make
            // one request, including a shared one, then generate locally if it fails.
            bool canRead = onDisk || refresh?.Server?.ConnectionInfo == null ||
                (!sharedDownload && await GetForestCacheDownload(refresh, name, path));
            if (refresh != null && !refresh.IsCurrent) return new InstructionSet();
            var cached = canRead ? await manager.GetCache<InstructionSet>(name, () => GenerateChunkInstructions(owner, chunk, forest)) : null;
            if (!owner || (refresh != null && !refresh.IsCurrent)) return new InstructionSet();
            RecordForestWork(onDisk ? "sceneryCacheHit" : "sceneryCacheRequest", timer.Elapsed.TotalMilliseconds);
            if (cached != null && (onDisk || path == null || IsCompleteForestCache(path)))
            {
                _ = RetireStaleForestScenery(owner, name);
                return cached;
            }
            if (path != null && File.Exists(path)) await manager.CleanCache(name);
            MelonLogger.Warning("FOREST_REWRITE_LOCAL_SCENERY chunk=" + chunk.ChunkIdentifier + "; server cache unavailable, generating shared layout locally.");
            var instructions = await GenerateChunkInstructions(owner, chunk, forest);
            if (!owner || refresh == null || !refresh.IsCurrent) return instructions;

            try
            {
                bool written;
                using (var format = new CacheFileFormat())
                {
                    // Native instruction serialization shares float scratch storage with game networking.
                    format.Write(instructions);
                    written = await Task.Run(() => WriteLocalForestCache(path, format));
                }
                if (written)
                {
                    int count = ++refresh.LocalWrites;
                    if (count == 1 || count % 25 == 0)
                        MelonLogger.Msg("FOREST_CACHE_LOCAL_SAVED count=" + count + " latest=" + name);
                }
                _ = RetireStaleForestScenery(owner, name);
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_CACHE_LOCAL_SAVE_FAILED: " + error.GetBaseException().Message); }
            return instructions;
        }

        static Task<bool> GetForestCacheDownload(ForestCacheRefresh refresh, string name, string destination) =>
            GetForestCacheTransfer(refresh, name, destination, verifyOnly: false);

        static async Task<bool> GetForestCacheTransfer(ForestCacheRefresh refresh, string name, string destination, bool verifyOnly)
        {
            if (!refresh.IsCurrent) return false;
            if (refresh.Downloads.TryGetValue(name, out var existing)) return await existing;
            if (refresh.IsCoolingDown(name)) return false;

            var transfer = DownloadInSlot();
            refresh.Downloads.Add(name, transfer);
            try
            {
                bool downloaded = await transfer;
                if (!downloaded && refresh.IsCurrent)
                    refresh.RetryAfter[name] = Time.realtimeSinceStartup + ForestCacheRetrySeconds;
                return downloaded;
            }
            finally { refresh.Downloads.Remove(name); }

            async Task<bool> DownloadInSlot()
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(refresh.Lifetime.Token))
                {
                    deadline.CancelAfter(forestCacheDeadline);
                    try { await refresh.TransferSlots.WaitAsync(deadline.Token); }
                    catch (OperationCanceledException) { return false; }
                    try
                    {
                        if (!refresh.IsCurrent) return false;
                        return await DownloadForestChunkFile(ForestCacheUri(refresh.Server, name), destination,
                            () => refresh.IsCurrent, deadline.Token, verifyOnly);
                    }
                    finally { refresh.TransferSlots.Release(); }
                }
            }
        }

        static Uri ForestCacheUri(JoinedServerInfo server,string name)
        {
            var connection=server.ConnectionInfo;
            return new UriBuilder("http",connection.Address.ToString(),connection.WebServerPort??1761,"cache/"+Uri.EscapeDataString(name)).Uri;
        }

        static async Task<bool> DownloadForestChunkFile(Uri uri, string destination, Func<bool> isCurrent,
            CancellationToken cancellation, bool verifyOnly)
        {
            if (!isCurrent()) return false;
            string temporary=destination+"."+Guid.NewGuid().ToString("N")+".part";
            try
            {
                if (!verifyOnly && IsCompleteForestCache(destination)) return true;
                bool complete = await Task.Run(async () =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    using (var client = new WebClient())
                    {
                        var download = client.DownloadFileTaskAsync(uri, temporary);
                        using (cancellation.Register(client.CancelAsync)) await download.ConfigureAwait(false);
                    }
                    return IsCompleteForestCache(temporary);
                }, cancellation);
                if (!complete || cancellation.IsCancellationRequested || !isCurrent()) return false;
                if (verifyOnly) return true;
                try { File.Move(temporary,destination); }
                catch (IOException) when (File.Exists(destination)) { return IsCompleteForestCache(destination); }
                return true;
            }
            catch (WebException) { return false; }
            catch (OperationCanceledException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static bool WriteLocalForestCache(string destination, CacheFileFormat format)
        {
            if (File.Exists(destination)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    format.WriteTo(stream, CancellationToken.None);
                try { File.Move(temporary, destination); }
                catch (IOException) when (File.Exists(destination)) { return false; }
                return true;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        static Dictionary<string, List<string>> FindStaleForestScenery(string folder, HashSet<string> expectedNames, string staticKey)
        {
            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (!Directory.Exists(folder)) return result;
            const string tag = " - Forest Static FR713-";
            foreach (string path in Directory.EnumerateFiles(folder, "*.cache", SearchOption.TopDirectoryOnly))
            {
                string oldName = Path.GetFileName(path);
                int prefix = oldName.IndexOf(tag, StringComparison.Ordinal);
                if (prefix < 0) continue;
                int keyStart = prefix + tag.Length;
                if (oldName.Length < keyStart + 20) continue;
                string oldKey = oldName.Substring(keyStart, 20);
                if (oldKey == staticKey || !Regex.IsMatch(oldKey, "^[0-9A-F]{20}$")) continue;
                string newName = oldName.Substring(0, keyStart) + staticKey + oldName.Substring(keyStart + 20);
                // Native names contain the server ID, chunk identifier and world seed.
                if (!expectedNames.Contains(newName)) continue;
                if (!result.TryGetValue(newName, out var older)) result.Add(newName, older = new List<string>());
                older.Add(oldName);
            }
            return result;
        }

        static async Task RetireAlreadyReplacedForestScenery(ForestGenerator owner, ForestCacheRefresh refresh)
        {
            try
            {
                var replacements = await refresh.Replacements;
                foreach (string name in replacements.Keys.ToArray())
                {
                    if (!owner || !refresh.IsCurrent) return;
                    if (File.Exists(Path.Combine(refresh.Folder, name))) await RetireStaleForestScenery(owner, name);
                }
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_CACHE_REFRESH_FAILED: " + error.GetBaseException().Message); }
        }

        static async Task RetireStaleForestScenery(ForestGenerator owner, string name)
        {
            if (!states.TryGetValue(owner, out var state) || state.CacheRefresh == null) return;
            var refresh = state.CacheRefresh;
            try
            {
                var replacements = await refresh.Replacements;
                if (!refresh.IsCurrent || !replacements.ContainsKey(name)) return;
                if (!await Task.Run(() => IsCompleteForestCache(Path.Combine(refresh.Folder, name)))) return;
                if (!owner || !refresh.IsCurrent || !replacements.TryGetValue(name, out var older)) return;
                replacements.Remove(name);
                foreach (string oldName in older)
                {
                    if (!owner || !refresh.IsCurrent) return;
                    await refresh.Manager.CleanCache(oldName);
                    int retired = ++refresh.RetiredFiles;
                    if (retired == 1 || retired % 25 == 0)
                        MelonLogger.Msg("FOREST_CACHE_REPLACED oldFiles=" + retired + " latest=" + name);
                }
            }
            catch (IOException) { /* The replacement can still be downloading. A later load can retry. */ }
            catch (Exception error) { MelonLogger.Warning("FOREST_CACHE_REFRESH_FAILED: " + error.GetBaseException().Message); }
        }

        static async Task PrefetchForestOnJoin(ForestGenerator owner)
        {
            var scene = NetworkSceneManager.Current;
            var server = JoinedServerInfo.Current;
            var refresh = For(owner).CacheRefresh;
            if (refresh?.Server?.ConnectionInfo == null) return;
            bool InSameWorld() => owner && scene != null && server != null && refresh.IsCurrent &&
                ReferenceEquals(scene, NetworkSceneManager.Current) && ReferenceEquals(server, JoinedServerInfo.Current) &&
                states.TryGetValue(owner, out var state) && ReferenceEquals(refresh, state.CacheRefresh);
            Task<bool> readiness = null;

            try
            {
                if (!InSameWorld()) return;
                var chunks = ForestSceneryChunks(owner).Select(chunk =>
                    (Name: StaticSceneryCacheName(owner, chunk), Center: chunk.Bounds.center)).ToArray();
                var available = new HashSet<string>(StringComparer.Ordinal);
                string folder = refresh.Folder;
                string readyName = JoinCacheReadyName(owner);
                bool wholeForest = false;
                float nextReadyCheck = 0;
                int downloaded = 0;
                while (InSameWorld())
                {
                    await Task.Delay(wholeForest ? 250 : 750, refresh.Lifetime.Token);
                    if (!InSameWorld() || !PlayerController.Current || foregroundSceneryRequests != 0) continue;
                    if (readiness?.IsCompleted == true)
                    {
                        wholeForest = await readiness;
                        readiness = null;
                        if (wholeForest) MelonLogger.Msg("FOREST_JOIN_CACHE_START chunks=" + chunks.Length);
                    }
                    // Readiness consumes one background slot. Nearby lookahead can keep going while it is pending.
                    int slots = readiness == null ? ForestPrefetchCount : ForestPrefetchCount - 1;
                    var position = PlayerController.Current.PlayerFeetPosition;
                    var ordered = chunks.Where(chunk => !available.Contains(chunk.Name) && !refresh.IsCoolingDown(chunk.Name) &&
                        !refresh.Downloads.ContainsKey(chunk.Name)).Select(chunk =>
                    {
                        var delta = chunk.Center - position;
                        return (chunk.Name, DistanceSquared: delta.x * delta.x + delta.z * delta.z);
                    }).OrderBy(chunk => chunk.DistanceSquared).ToArray();
                    var nearby = ordered.TakeWhile(chunk => chunk.DistanceSquared <= ForestPrefetchRadius * ForestPrefetchRadius)
                        .Select(chunk => chunk.Name).ToArray();
                    var missing = await FindMissing(nearby, slots);
                    if (!InSameWorld() || foregroundSceneryRequests != 0) continue;
                    if (missing.Length == 0 && wholeForest)
                        missing = await FindMissing(ordered.Skip(nearby.Length).Select(chunk => chunk.Name).ToArray(), slots);
                    if (!InSameWorld() || foregroundSceneryRequests != 0) continue;
                    if (missing.Length == 0)
                    {
                        if (wholeForest && available.Count == chunks.Length)
                        {
                            MelonLogger.Msg("FOREST_JOIN_CACHE_COMPLETE onDisk=" + chunks.Length + " downloaded=" + downloaded);
                            // Keep the world lifetime watch running for in-flight foreground work.
                            wholeForest = false;
                            nextReadyCheck = float.PositiveInfinity;
                        }
                        if (!wholeForest && readiness == null && Time.realtimeSinceStartup >= nextReadyCheck)
                        {
                            nextReadyCheck = Time.realtimeSinceStartup + 60f;
                            readiness = GetForestCacheTransfer(refresh, readyName, Path.Combine(folder, readyName), verifyOnly: true);
                        }
                        continue;
                    }
                    var batch = Task.WhenAll(missing.Select(async file =>
                    {
                        if (!await GetForestCacheDownload(refresh, file, Path.Combine(folder, file)) || !InSameWorld()) return;
                        available.Add(file);
                        if (++downloaded == 1 || downloaded % 25 == 0)
                            MelonLogger.Msg("FOREST_NEARBY_CACHE_PROGRESS downloaded=" + downloaded + " latest=" + file);
                        await RetireStaleForestScenery(owner, file);
                    }));
                    while (!batch.IsCompleted && InSameWorld()) await Task.WhenAny(batch, Task.Delay(250));
                    if (!InSameWorld()) refresh.Lifetime.Cancel();
                    await batch;
                }

                async Task<string[]> FindMissing(string[] candidates, int limit)
                {
                    if (candidates.Length == 0) return Array.Empty<string>();
                    var checkedFiles = await Task.Run(() =>
                    {
                        var found = new List<string>();
                        var missing = new List<string>(limit);
                        foreach (var name in candidates)
                        {
                            if (IsCompleteForestCache(Path.Combine(folder, name))) found.Add(name);
                            else
                            {
                                missing.Add(name);
                                if (missing.Count == limit) break;
                            }
                        }
                        return (Found: found, Missing: missing.ToArray());
                    }, refresh.Lifetime.Token);
                    foreach (var name in checkedFiles.Found) available.Add(name);
                    return checkedFiles.Missing;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (InSameWorld()) MelonLogger.Warning("FOREST_JOIN_CACHE_PAUSED: " + error.GetBaseException().Message);
            }
            finally
            {
                if (!InSameWorld()) refresh.Lifetime.Cancel();
                if (readiness != null) await readiness;
            }
        }
#else
        // Chunks nobody has visited have no scenery cache, so the join download is never offered
        // and the first visitor waits while the chunk is generated. Build the missing ones a little
        // at a time after startup, resting four times as long as each build took.
        static bool joinCacheFillRunning, joinCacheFillDone;
        static async Task FillMissingJoinCache(ForestGenerator owner, ServerHandler server, string folder)
        {
            if (joinCacheFillRunning || joinCacheFillDone || settings.SkipJoinCacheFill) return;
            joinCacheFillRunning = true;
            int built = 0, failed = 0;
            try
            {
                await Task.Delay(180000);
                if (!owner || !ReferenceEquals(server, ServerHandler.Current)) return;
                var generation = owner.GetGenerated();
                var chunks = ForestSceneryChunks(owner);
                MelonLogger.Msg("FOREST_JOIN_CACHE_FILL_START chunks=" + chunks.Length);
                foreach (var chunk in chunks)
                {
                    if (!owner || !ReferenceEquals(server, ServerHandler.Current)) return;
                    if (IsCompleteForestCache(Path.Combine(folder, StaticSceneryCacheName(owner, chunk)))) continue;
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    try { await BuildChunk(owner, chunk, generation); built++; }
                    catch (Exception error)
                    {
                        if (failed++ == 0) MelonLogger.Warning("FOREST_JOIN_CACHE_FILL_CHUNK_FAILED " + chunk.ChunkIdentifier + ": " + error.GetBaseException().Message);
                    }
                    double elapsed = timer.Elapsed.TotalMilliseconds;
                    RecordForestWork("joinCacheFill", elapsed);
                    if (built % 20 == 0 && built > 0) MelonLogger.Msg("FOREST_JOIN_CACHE_FILL_PROGRESS built=" + built + " failed=" + failed);
                    await Task.Delay((int)Math.Max(3000, Math.Min(30000, elapsed * 4)));
                }
                joinCacheFillDone = true;
                MelonLogger.Msg("FOREST_JOIN_CACHE_FILL_COMPLETE built=" + built + " failed=" + failed);
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_JOIN_CACHE_FILL_FAILED built=" + built + ": " + error.GetBaseException().Message); }
            finally { joinCacheFillRunning = false; }
            if (joinCacheFillDone && failed == 0 && built > 0) await PublishJoinCacheReadiness(owner);
        }
        // The client drops old scenery after an update (RetireStaleForestScenery), but the server kept every older
        // set: 5,774 files by Dec 19 2026. The game's web server re-checks every file in that folder about once a
        // second, so leftovers cost processor time all day. Runs only once the current set is complete, and only
        // removes this mod's own files for this server and world that carry another layout key.
        static bool oldSceneryRetired;
        static List<string> FindOldServerScenery(string folder, string staticKey, int serverId, int seed)
        {
            var old = new List<string>();
            if (string.IsNullOrEmpty(staticKey) || !Directory.Exists(folder)) return old;
            var pattern = new Regex("^" + serverId + " - (?:.+ - )?Forest (?:Static FR713|Join FR714)-([0-9A-F]{20}) - " + seed + @"(?:_backup)?\.cache$", RegexOptions.CultureInvariant);
            foreach (string path in Directory.EnumerateFiles(folder, "*.cache", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(path);
                var match = pattern.Match(name);
                if (match.Success && match.Groups[1].Value != staticKey) old.Add(name);
            }
            return old;
        }
        static async Task RetireOldServerScenery(ForestGenerator owner, ServerHandler server, string folder)
        {
            if (oldSceneryRetired) return;
            oldSceneryRetired = true;
            int removed = 0, failed = 0;
            try
            {
                string staticKey = For(owner).StaticKey;
                int serverId = server.ServerInfo.Identifier, seed = Get<int>(owner, "seed");
                var old = await Task.Run(() => FindOldServerScenery(folder, staticKey, serverId, seed));
                foreach (var batch in old.Select((name, index) => new { name, index }).GroupBy(item => item.index / 25, item => item.name))
                {
                    if (!owner || !ReferenceEquals(server, ServerHandler.Current) || For(owner).StaticKey != staticKey) break;
                    var names = batch.ToArray();
                    int done = await Task.Run(() =>
                    {
                        int count = 0;
                        foreach (string name in names)
                        {
                            try { File.Delete(Path.Combine(folder, name)); count++; }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                        return count;
                    });
                    removed += done; failed += names.Length - done;
                    await Task.Delay(250);
                }
                MelonLogger.Msg("FOREST_OLD_SCENERY_REMOVED files=" + removed + " failed=" + failed + " keptKey=" + staticKey);
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_OLD_SCENERY_REMOVE_FAILED removed=" + removed + ": " + error.GetBaseException().Message); }
        }
        static async Task PublishJoinCacheReadiness(ForestGenerator owner)
        {
            try
            {
                var server = ServerHandler.Current;
                if (server == null || sceneryWorkerMode || bakedTrials.ContainsKey(owner)) return;
                var manager = CacheManager.Instance as ServerCacheManager;
                if (manager == null) return;
                string folder = server.SaveUtility.CacheFolder.Path;
                string readyName = JoinCacheReadyName(owner);
                var names = ForestSceneryChunks(owner).Select(chunk => StaticSceneryCacheName(owner, chunk)).ToArray();
                int missing = await Task.Run(() => names.Count(name => !IsCompleteForestCache(Path.Combine(folder, name))));
                if (!owner || !ReferenceEquals(server, ServerHandler.Current)) return;
                string readyPath = Path.Combine(folder, readyName);
                if (missing != 0 || names.Length == 0)
                {
                    if (File.Exists(readyPath)) await manager.CleanCache(readyName);
                    MelonLogger.Msg("FOREST_JOIN_CACHE_WAIT missing=" + missing + " total=" + names.Length + "; normal streaming available");
                    if (names.Length != 0) _ = FillMissingJoinCache(owner, server, folder);
                    return;
                }

                await manager.GetCache<InstructionSet>(readyName, () => Task.FromResult(new InstructionSet()));
                MelonLogger.Msg("FOREST_JOIN_CACHE_OFFER chunks=" + names.Length + " marker=" + readyName);
                _ = RetireOldServerScenery(owner, server, folder);
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_JOIN_CACHE_OFFER_FAILED: " + error.GetBaseException().Message); }
        }
#endif
    }
}
