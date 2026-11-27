#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using Alta.Forests;
using Alta.Networking;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static Dictionary<string, NetworkPrefab> groveTreePrefabs;

        static void PrepareGroveTreeTypes()
        {
            if (groveTreePrefabs != null) return;

            var loaded = new Dictionary<string, NetworkPrefab>(StringComparer.Ordinal);
            foreach (string family in new[] { "Standard", "Oak", "Birch", "Walnut", "Ash", "Redwood" })
            {
                string resource = "network prefabs/woodcutting/spawners/Tree Spawner - Any " + family;
                var prefab = Resources.Load<GameObject>(resource)?.GetComponent<NetworkPrefab>();
                if (prefab == null)
                    throw new InvalidDataException("Native grove tree prefab is missing: " + resource);

                loaded.Add(family, prefab);
            }

            // Publish only a complete palette so a failed load can be retried safely.
            groveTreePrefabs = loaded;
        }

        static NetworkPrefab GroveTreePrefab(ForestBiome biome, int variant)
        {
            string family = GroveTreeFamily(biome, variant);
            if (family == null) return null;
            if (groveTreePrefabs == null)
                throw new InvalidOperationException("Prepare grove tree types before selecting a native tree prefab.");

            return groveTreePrefabs[family];
        }

        internal static string GroveTreeFamily(ForestBiome biome, int variant)
        {
            if (biome == null) return null;

            switch (biome.name)
            {
                case "Ash Woods Biome":
                    return "Ash";
                case "Birch Woods Biome":
                    return "Birch";
                case "Walnut Woods Biome":
                    return "Walnut";
                case "Redwood Biome":
                    return "Redwood";
                case "Standard Woods Biome Folder":
                case "Thick Woods Biome":
                case "Open Woods Biome":
                case "Bramble Woods Biome":
                    return (variant & 1) == 0 ? "Standard" : "Oak";
                case "Great Mushroom Biome":
                case "Deadwood Biome":
                default:
                    return null;
            }
        }
    }
}
#endif
