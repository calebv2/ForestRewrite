using System;
using System.Linq;
using System.Reflection;
using Alta.Caves;
using Alta.Forests;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const int GroveFishingFloor = 37;
        const float GrovePondRadius = 2.6f;
        const string GrovePondName = "Depths grove water";
        static MethodInfo depthsAddPond;
        static string depthsFishingStatus;

        // The Hollow's surface and volume use the same ring of shoreline vertices.
        // Align the upper face, not the middle of the scaled-down water volume.
        static void PositionDepthsPond(Transform water, Vector3 centre, float radius, Bounds shore, float scaleY = 1f)
        {
            var scale = new Vector3(2 * radius / shore.size.x, scaleY, 1.45f * radius / shore.size.z);
            var top = new Vector3(shore.center.x, shore.max.y, shore.center.z);
            water.position = centre + Vector3.up * .06f - Vector3.Scale(top, scale);
            water.localScale = scale;
        }

        static void BuildGrovePond(GenerationBase generator, Vector3 centre)
        {
            if (generator.transform.Find(GrovePondName)) return;
            GameObject water = null;
            try
            {
                var owner = states.Keys.FirstOrDefault(o => o);
                var river = owner ? owner.GetComponentInChildren<RiverCollision>(true) : null;
                var volume = HollowPrefab().transform.Find("Fishing pond")?.GetComponent<MeshCollider>()?.sharedMesh;
                if (!river || !volume || volume.bounds.size.y <= 0)
                {
                    MelonLogger.Warning("FOREST_DEPTHS_POND_SKIPPED missing native river or Hollow pond mesh");
                    return;
                }
                water = new GameObject(GrovePondName);
                water.SetActive(false);
                water.transform.SetParent(generator.transform, false);
                water.layer = river.gameObject.layer;
                PositionDepthsPond(water.transform, centre, GrovePondRadius, volume.bounds, .35f / volume.bounds.size.y);
                var trigger = water.AddComponent<MeshCollider>();
                trigger.convex = true;
                trigger.sharedMesh = volume;
                trigger.isTrigger = true;
                BindNativeRiverVolume(water, river);
                water.SetActive(true);
                var fishing = volume.isReadable ? EnableGroveFishing() : "unreadable";
#if FOREST_CLIENT
                const string role = "client";
#else
                const string role = "server";
#endif
                MelonLogger.Msg($"FOREST_DEPTHS_POND floor={GroveFishingFloor} role={role} trigger={trigger.enabled && trigger.isTrigger && water.activeInHierarchy} readable={volume.isReadable} townFishing={fishing} at={centre}");
            }
            catch (Exception ex)
            {
                if (water) UnityEngine.Object.Destroy(water);
                MelonLogger.Warning("FOREST_DEPTHS_POND_FAILED " + ex);
            }
        }

        // Optional integration with TownFishing 0.4.6. Its own constructor
        // gates AddForestPond on useGeneratedRivers for each forest and cast.
        static string EnableGroveFishing()
        {
            if (depthsFishingStatus != null) return depthsFishingStatus;
            try
            {
                var type = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("TownFishing.FishingWater", false)).FirstOrDefault(t => t != null);
                if (type == null) return depthsFishingStatus = "absent";
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var scan = type.GetMethod("AddForestPond", flags, null,
                    new[] { typeof(ForestGenerator), typeof(Vector3), typeof(float) }, null);
                var add = type.GetMethod("AddPond", flags, null,
                    new[] { typeof(Transform), typeof(Vector3), typeof(float) }, null);
                if (scan?.ReturnType != typeof(void) || add?.ReturnType != typeof(void))
                    return depthsFishingStatus = "incompatible";
                var harmony = new HarmonyLib.Harmony("caleb.att.forest-rewrite.depths-fishing");
                harmony.Patch(scan, postfix: new HarmonyLib.HarmonyMethod(typeof(ForestRewriteMod), nameof(AddGroveFishingWater)));
                depthsAddPond = add;
                return depthsFishingStatus = "hooked";
            }
            catch (Exception ex)
            {
                MelonLogger.Warning("FOREST_DEPTHS_FISHING_SKIPPED " + ex.GetBaseException().Message);
                return depthsFishingStatus = "failed";
            }
        }

        static void AddGroveFishingWater(object __instance, ForestGenerator __0, Vector3 __1, float __2)
        {
            try
            {
                // Restrict searches to the current generation and the rod's own
                // layer, even when another floor overlaps the pond horizontally.
                if (depthsAddPond == null || !depthsFloors.TryGetValue(DepthsId + GroveFishingFloor - 1, out var floor) ||
                    !floor.Ready || !floor.Generator || !floor.Streamer || !floor.Streamer.Chunk ||
                    !floor.Streamer.Chunk.Bounds.Contains(__1) || __0 != states.Keys.FirstOrDefault(o => o)) return;
                var water = floor.Generator.transform.Find(GrovePondName);
                if (water && water.gameObject.activeInHierarchy)
                    depthsAddPond.Invoke(__instance, new object[] { water, __1, __2 });
            }
            catch (Exception ex)
            {
                depthsAddPond = null;
                depthsFishingStatus = "failed";
                MelonLogger.Warning("FOREST_DEPTHS_FISHING_DISABLED " + ex.GetBaseException().Message);
            }
        }
    }
}
