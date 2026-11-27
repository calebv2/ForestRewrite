#if !FOREST_CLIENT
using System;
using System.Linq;
using Alta.Chunks;
using Alta.Inventory;
using Alta.Networking;
using ATT.Saving;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void RetireLegacyWedgeStorage(OverworldChunk chunk, TownBuilding building, NetworkEntity shell, ref bool changed)
        {
            if (building.Prefab != "ATT_TownCarpentry" || building.Stations.Any(IsLegacyWedgeStation)) return;
            var prefab = Resources.Load<GameObject>("network prefabs/" + NativeWedgeStorage)?.GetComponent<NetworkPrefab>();
            if (prefab == null) return;

            Vector3 anchor = shell.transform.TransformPoint(LegacyWedgeOffset);
            Quaternion rotation = shell.transform.rotation * Quaternion.Euler(0, 180, 0);
            var oldRacks = shell.Children.Where(entity => entity != null && !entity.IsBeingDestroyed && entity.ChunkingParent == shell &&
                entity.Prefab?.Hash == prefab.Hash && entity.Prefab.SaveMode == SaveMode.Child &&
                Vector3.Distance(entity.transform.position, anchor) < .15f && Quaternion.Angle(entity.transform.rotation, rotation) < 2).ToArray();
            if (oldRacks.Length != 1) return;

            var rack = oldRacks[0];
            var storage = rack.GetComponent<CommunalStorage>();
            if (storage == null) return;
            var docks = new[] { Get<PickupDock>(storage, "internalDock"), Get<PickupDock>(storage, "filterDock") };
            if (docks.Any(dock => dock == null || (dock.QuantityStored > 0 && !dock.HasDockedPickup)))
            {
                MelonLogger.Warning("FOREST_TOWN_WEDGE_STORAGE_RETAINED: saved contents could not be read safely.");
                return;
            }

            int recovered = 0;
            var target = new GameObject("Tiny Town recovered wedges");
            try
            {
                target.transform.SetPositionAndRotation(anchor + Vector3.up * .25f, rotation);
                foreach (var dock in docks.Distinct().Where(dock => dock.QuantityStored > 0))
                {
                    int quantity = dock.QuantityStored;
                    changed = true;
                    var pickup = dock.UndockAll(null, target.transform);
                    if (pickup == null || pickup.Entity == null || pickup.Entity.IsBeingDestroyed)
                        throw new InvalidOperationException("The rack did not release its saved wedges.");

                    // These are ordinary saved pickups the player can collect from the old rack spot.
                    pickup.Entity.ChunkingParent = null;
                    pickup.Entity.Prefab.SaveMode = SaveMode.Base;
                    if (pickup.transform.IsChildOf(rack.transform)) pickup.transform.SetParent(null, true);
                    pickup.Entity.Chunk = chunk;
                    pickup.Entity.ForcePositionSync();
                    if (dock.QuantityStored != 0 || (quantity > 1 &&
                        !pickup.GetComponentsInChildren<PickupDock>().Any(pouch => pouch.QuantityStored == quantity)))
                        throw new InvalidOperationException("The rack's released stack was incomplete.");

                    recovered += quantity;
                    target.transform.position += shell.transform.right * .32f;
                }
                rack.SceneDestroy();
                changed = true;
                MelonLogger.Msg($"FOREST_TOWN_WEDGE_STORAGE_RETIRED chunk={chunk.ChunkIdentifier} recovered={recovered}");
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_TOWN_WEDGE_STORAGE_RETAINED: " + error.Message); }
            finally { UnityEngine.Object.Destroy(target); }
        }
    }
}
#endif
