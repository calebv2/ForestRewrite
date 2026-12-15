using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Alta.Forests;
using Alta.Static;
using MelonLoader;
using Path = System.IO.Path;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const int PinnedSeed = 355373694;
        const string OriginalWorldKey = "ForestRewrite-v6.2-4EC5231A43DAF7826B08";
        // Rotate all dependent entries once for the shared map rollout, including
        // scenery cached by early clients using a graphics-dependent key.
        const string WorldKey = OriginalWorldKey + "-5F623715-r2";
        const string PinnedTerrain = "5F6237155A51F4061FF36D50EA53D0A22975EC90E14CFDD7BF2B156A6E19D126";

        // The same seed produced two river networks with different valley heights.
        // Give the owner's three matching files a separate cache key, so existing
        // worlds keep their caches and scenery heights are rebuilt from this data.
        static async Task UsePinnedForest(ForestGenerator forest, State state, int seed)
        {
            if (seed != PinnedSeed || (state.Cache != OriginalWorldKey && state.Cache != WorldKey)) return;
#if FOREST_CLIENT
            if (state.Layout.IsServerLayout && state.Layout.TerrainSha256 != PinnedTerrain)
                throw new InvalidDataException("The server did not confirm the shared Redwoods terrain. Check the server mod version.");
            var offline = Alta.Networking.Servers.ServerHandler.Current;
            var folder = CacheManager.Instance is ClientCacheManager || offline == null
                ? Alta.Utilities.AltaIO.CacheFolder.Path : offline.SaveUtility.CacheFolder.Path;
#else
            var folder = Alta.Networking.Servers.ServerHandler.Current.SaveUtility.CacheFolder.Path;
#endif
            var nodes = CacheManager.GetCacheName("Forest Nodes " + WorldKey, null, seed);
            var key = WorldKey + "-content066";
            var ground = TerrainCacheName(key, seed);
            var rivers = CacheManager.GetCacheName("River Nodes - " + key, null, seed);
            int installed = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                int count = 0;
                void Ensure(string name, string resource, string digest)
                {
                    string path = Path.Combine(folder, name);
                    bool Matches(string file)
                    {
                        if (!File.Exists(file)) return false;
                        using (var sha = SHA256.Create())
                        using (var stream = File.OpenRead(file))
                            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") == digest;
                    }
                    if (Matches(path)) return;
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
                    try
                    {
                        using (var src = typeof(ForestRewriteMod).Assembly.GetManifestResourceStream("ForestRewrite.World." + resource))
                        using (var dst = File.Create(temp))
                            (src ?? throw new InvalidDataException("Missing world resource " + resource)).CopyTo(dst);
                        if (!Matches(temp)) throw new InvalidDataException("Invalid world resource " + resource);
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                        count++;
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                Ensure(nodes, "Nodes", "68118FDB28C9002CF8FECFA30F2543E618BA99461FB899F24DBB255771474230");
                Ensure(rivers, "Rivers", "98DDF6F5FB3C82B626BBFE08243D8A3D29E8B438644745BCFBA147AF67963B03");
                Ensure(ground, "Terrain", PinnedTerrain);
                return count;
            });
            if (!forest || !states.TryGetValue(forest, out var current) || current != state)
                throw new OperationCanceledException("Forest unloaded while preparing the shared terrain.");
            state.Cache = WorldKey;
            Set(forest, "cache", state.Cache);
            MelonLogger.Msg($"FOREST_WORLD_PINNED seed={seed} terrain={PinnedTerrain} updated={installed} verified=3 key={WorldKey}");
        }
    }
}
