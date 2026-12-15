using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Alta.Static;
#if FOREST_CLIENT
using System.Net;
using System.Threading;
using Alta.Forests;
using Alta.Networking;
using MelonLoader;
using Path = System.IO.Path;
#endif

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Same name as ForestGenerator.GenerateTerrain. Different versions of the native
        // generator can produce different heights under this exact name and seed.
        static string TerrainCacheName(string cache, int seed) =>
            CacheManager.GetCacheName("Forest Terrain - " + cache, null, seed);

        static string TerrainCacheSha256(string path)
        {
            if (!File.Exists(path)) return null;
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var header = new BinaryReader(input))
            using (var sha = SHA256.Create())
            {
                // CacheFileFormat size, TerrainAccess version, dimensions and origin.
                if (input.Length < 32 || header.ReadUInt32() + 4L != input.Length || header.ReadUInt32() != 1) return null;
                long w = header.ReadUInt32(), h = header.ReadUInt32(), sw = header.ReadUInt32(), sh = header.ReadUInt32();
                long x = header.ReadUInt32(), z = header.ReadUInt32();
                if (w == 0 || h == 0 || x + w > 4097 || z + h > 4097 || sw > 2048 || sh > 2048) return null;
                // Each splat has two byte layer IDs and a float. The native writer aligns to 32 bits.
                long bytes = 32 + 4 * w * h + 6 * sw * sh;
                if (input.Length != ((bytes + 3) & ~3L)) return null;
                input.Position = 0;
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            }
        }

#if FOREST_CLIENT
        static bool ValidTerrainHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        static async Task VerifyTerrainCache(ForestGenerator forest, ForestLayout layout, int seed)
        {
            if (!layout.IsServerLayout) return;
            var server = layout.SourceServer;
            var scene = NetworkSceneManager.Current;
            var manager = CacheManager.Instance;
            void RequireCurrentWorld()
            {
                if (!forest || server?.ConnectionInfo == null || !ReferenceEquals(server, JoinedServerInfo.Current) ||
                    !ReferenceEquals(scene, NetworkSceneManager.Current) || !ReferenceEquals(manager, CacheManager.Instance))
                    throw new OperationCanceledException("Forest connection changed during terrain verification.");
            }
            RequireCurrentWorld();
            string expected = layout.TerrainSha256;
            if (expected == null)
            {
                MelonLogger.Warning("FOREST_TERRAIN_LEGACY: this server does not advertise a terrain fingerprint.");
                return;
            }
            string name = TerrainCacheName(forest.Cache, seed);
            string path = Path.Combine(Alta.Utilities.AltaIO.CacheFolder.Path, name);
            string actual = await Task.Run(() => TerrainCacheSha256(path));
            RequireCurrentWorld();
            if (actual == expected)
            {
                MelonLogger.Msg($"FOREST_TERRAIN_VERIFIED seed={seed} sha256={actual}");
                return;
            }

            MelonLogger.Msg($"FOREST_TERRAIN_REFRESH seed={seed} local={actual ?? "missing-or-invalid"} expected={expected}");
            var uri = ForestCacheUri(server, name);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                // Download and hash off the game thread. Keep the previous file until every
                // byte is verified and we know this is still the connection that requested it.
                await Task.Run(() => DownloadForestTerrain(uri, temporary, expected));
                RequireCurrentWorld();
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                MelonLogger.Msg($"FOREST_TERRAIN_REPLACED seed={seed} sha256={expected}");
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static async Task DownloadForestTerrain(Uri uri, string temporary, string expected)
        {
            const int maxBytes = 96 * 1024 * 1024; // 4097² heights and 2048² splats, including headers.
            Directory.CreateDirectory(Path.GetDirectoryName(temporary));
            var request = WebRequest.CreateHttp(uri);
            request.AllowAutoRedirect = false;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120)))
            using (deadline.Token.Register(request.Abort))
            using (var response = (HttpWebResponse)await request.GetResponseAsync())
            using (var source = response.GetResponseStream())
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > maxBytes || source == null)
                    throw new InvalidDataException("Unexpected forest terrain response.");
                var buffer = new byte[65536];
                int count;
                while ((count = await source.ReadAsync(buffer, 0, buffer.Length, deadline.Token)) != 0)
                {
                    if (output.Position + count > maxBytes) throw new InvalidDataException("Forest terrain response too large.");
                    output.Write(buffer, 0, count);
                }
            }
            if (TerrainCacheSha256(temporary) != expected)
                throw new InvalidDataException("Downloaded forest terrain does not match the server layout.");
        }
#else
        static async Task<string> ReadPublishedTerrainHash(string path)
        {
            // On first generation ServerCacheManager can return before its asynchronous write finishes.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    string hash = await Task.Run(() => TerrainCacheSha256(path));
                    if (hash != null) return hash;
                }
                catch (IOException) when (attempt < 20) { }
                if (attempt >= 20) throw new InvalidDataException("Server terrain cache is missing or incomplete.");
                await Task.Delay(250);
            }
        }
#endif
    }
}
