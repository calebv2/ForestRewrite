#if !FOREST_CLIENT
using System;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void RepairSavedRoadGrowthAndProduce(ForestGenerator owner, OverworldChunk chunk)
        {
            if (For(owner).Trail == null || !chunk.IsFullyLoaded) return;
            bool physicsSynced = false;
            int cleared = 0, grounded = 0;
            foreach (var entity in chunk.Entities.Entities.ToArray())
            {
                if (entity == null || entity.IsBeingDestroyed || entity.Chunk != chunk || entity.Prefab == null) continue;
                var position = entity.transform.position;
                if (!For(owner).Mask.Contains(position.x, position.z)) continue;
                var name = entity.Prefab.name;
                if (IsForestRoadBramble(name) && TrailBlocks(owner, position, 5f))
                {
                    entity.SceneDestroy();
                    cleared++;
                    continue;
                }

                // Loose raw produce can survive the removal or relocation of its plant.
                // Ground a clearly unsupported item on the terrain directly below it.
                if (entity.Parent != null || entity.ChunkingParent != null ||
                    entity.transform.parent?.GetComponentInParent<NetworkEntity>() != null ||
                    TownBlocks(owner, position, 4f) || LakeBlocks(owner, position, 1f)) continue;
                name = ForestPrefabBaseName(name);
                string setupName = name == "Blueberry Tree" || name == "Absolute Blueberry Tree Variant" ? "Fruit Tree Setup" :
                    name == "Buried Pullup Carrot" || name == "Buried Pullup Potato Sapling" ? "Buried Vegetables Setup" : null;
                if (setupName == null && !IsLooseForestProduce(name)) continue;
                float ground = For(owner).Terrain.GetHeightAtPosition(position.x,position.z);
                float gap = position.y - ground;
                if (gap < 1.25f || gap > 50f) continue;
                if (setupName != null && resourceSetups.TryGetValue(setupName, out var setup))
                {
                    if (RepairSurfacePopulationItem(owner, chunk, setup, entity, null)) grounded++;
                    continue;
                }
                if (setupName != null) continue;
                var pickup = entity.GetComponent<Pickup>() ?? entity.GetComponentInChildren<Pickup>();
                if (pickup == null || pickup.IsDocked || pickup.IsInteractedWith || pickup.OverrideParent != null) continue;
                if (!physicsSynced)
                {
                    Physics.SyncTransforms();
                    physicsSynced = true;
                }
                var hit = Physics.RaycastAll(position, Vector3.down, gap + .35f, ~0, QueryTriggerInteraction.Ignore)
                    .Where(item => !item.collider.transform.IsChildOf(entity.transform))
                    .OrderBy(item => item.distance).FirstOrDefault();
                if (!(hit.collider is TerrainCollider) || Mathf.Abs(hit.point.y - ground) > .35f || hit.normal.y < .65f) continue;
                MoveSurfaceResource(entity, hit.point + Vector3.up * .15f);
                grounded++;
            }
            if (cleared > 0 || grounded > 0)
                MelonLogger.Msg($"FOREST_ROAD_AND_PRODUCE_REPAIRED chunk={chunk.ChunkIdentifier} brambles={cleared} produce={grounded}");
        }

        static string ForestPrefabBaseName(string name)
        {
            int prefix = name.IndexOf(" - ", StringComparison.Ordinal);
            if (prefix >= 0) name = name.Substring(prefix + 3);
            return name.EndsWith("(Clone)", StringComparison.Ordinal) ? name.Substring(0, name.Length - 7).TrimEnd() : name;
        }

        static bool IsLooseForestProduce(string name)
        {
            switch (name)
            {
                case "Blueberry Full Ripe":
                case "Blueberry Full Unripe":
                case "Carrot Full Ripe":
                case "Carrot Full Unripe":
                case "Potato Full Ripe":
                case "Potato Full Unripe":
                case "Eggplant Full Ripe":
                case "Eggplant Full Unripe":
                    return true;
                default:
                    return false;
            }
        }

        static void MoveSurfaceResource(NetworkEntity entity, Vector3 point)
        {
            var delta = point - entity.transform.position;
            // Save-owned fruit can have its own world transform and network position.
            var children = entity.Children.Where(child => child != null && !child.IsBeingDestroyed &&
                child.ChunkingParent == entity).Select(child => (Entity: child, Point: child.transform.position + delta)).ToArray();
            SetResourcePosition(entity, point);
            foreach (var child in children) SetResourcePosition(child.Entity, child.Point);
        }

        static void SetResourcePosition(NetworkEntity entity, Vector3 point)
        {
            entity.transform.position = point;
            var body = entity.GetComponent<Rigidbody>();
            if (body != null) body.position = point;
            entity.ForcePositionSync();
        }
    }
}
#endif
