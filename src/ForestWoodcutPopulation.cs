#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using Alta.Woodcutting;
using ATT.Saving;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const float GroveSlotReuseDistance = 2f;
        static readonly Vector2[] GroveRootOffsets = {
            Vector2.zero, new Vector2(1.45f, 0), new Vector2(0, 1.45f), new Vector2(-1.45f, 0), new Vector2(0, -1.45f)
        };

        static ForestGenerator WoodcutForest(OverworldChunk chunk) =>
            states.Keys.FirstOrDefault(forest => Overlaps(forest, chunk));

        static IEnumerable<IPopulationFolder> WoodcutFolders(OverworldChunk chunk)
        {
            if (chunk.Entities == null) yield break;
            foreach (var entity in chunk.Entities.Entities)
            {
                if (entity == null || entity.IsBeingDestroyed) continue;
                var folder = (IPopulationFolder)entity.GetComponent<BasicPopulationFolder>() ?? entity.GetComponent<PopulationPath>();
                if (folder != null && IsWoodcut(folder.Definition)) yield return folder;
            }
        }

        static int WoodcutCapacity(IPopulationFolder folder)
        {
            if (!(folder.Entity?.Chunk is OverworldChunk chunk)) return 0;
            var forest = WoodcutForest(chunk);
            if (folder is PopulationPath path)
            {
                if (path.Edge == null) return 0;
                float nativeCapacity = path.SquareMeters * path.DensityMultiplier * path.Definition.SpawnRate.MapPopulationPerSquareMeter;
                return EntranceWoodcutCap(forest, chunk, Mathf.Clamp((int)nativeCapacity, 0, settings.HarvestableTreesPerChunk));
            }

            return forest != null && TryTreeGrove(forest, chunk, out var grove) ? grove.Capacity : 0;
        }

        static int AmbientVisiblePopulation(BasicPopulation population) => IsWoodcut(population.Definition)
            ? ActiveWoodcutStands(population.Folder) : population.VisiblePopulation;

        static int ActiveWoodcutStands(IPopulationFolder folder)
        {
            if (!(folder.Entity?.Chunk is OverworldChunk chunk)) return 0;
            var owner = WoodcutForest(chunk);
            if (owner == null) return folder.Population.VisiblePopulation;
            return folder.Entity.Children.Count(stand => stand != null && !stand.IsBeingDestroyed &&
                (LivingWoodcutTree(stand) != null || (stand.GetComponent<TreeSpawner>() != null &&
                CanRefillWoodcutStand(owner, chunk, folder, stand.transform.position))));
        }

        static bool WoodcutHasRoom(IPopulationFolder folder, int cap)
        {
            if (cap <= 0 || !(folder.Entity?.Chunk is OverworldChunk chunk)) return false;
            return WoodcutFolders(chunk).Sum(ActiveWoodcutStands) < cap;
        }

        static WoodcutTree LivingWoodcutTree(NetworkEntity stand)
        {
            if (stand == null || stand.IsBeingDestroyed) return null;
            var spawner = stand.GetComponent<TreeSpawner>();
            var tree = spawner != null ? Get<WoodcutTree>(spawner, "tree") : stand.GetComponent<WoodcutTree>();
            return tree != null && tree.Entity != null && !tree.Entity.IsBeingDestroyed ? tree : null;
        }

        static int ForestLivingTrees(OverworldChunk chunk, int stopAt)
        {
            int living = 0;
            foreach (var folder in WoodcutFolders(chunk))
                foreach (var stand in folder.Entity.Children)
                    if (LivingWoodcutTree(stand) != null && ++living >= stopAt) return living;
            return living;
        }

        static bool CanRefillWoodcutStand(ForestGenerator owner, OverworldChunk chunk, IPopulationFolder folder, Vector3 position)
        {
            if (SurfacePopulationBlocked(owner, chunk, position, folder.Definition)) return false;
            if (folder is PopulationPath path)
            {
                if (path.Edge == null || !For(owner).Mask.Allows(position.x, position.z, settings.EdgeInset)) return false;
                var biome = PrimaryBiome(owner.GetGenerated(false)?.BiomeSphereManager, position)?.Biome;
                return GroveTreeFamily(biome, 0) != null;
            }

            return TryTreeGrove(owner, chunk, out var grove) && grove.Points.Any(point =>
                DistanceXZ(position, point) <= GroveSlotReuseDistance);
        }

        static bool TryPlaceWoodcutRoot(ForestGenerator owner, OverworldChunk chunk, ref Vector3 point)
        {
            if (!TrySurfacePopulationGround(owner, chunk, woodcutSetup, ref point)) return false;
            var biome = PrimaryBiome(owner.GetGenerated(false)?.BiomeSphereManager, point)?.Biome;
            if (GroveTreeFamily(biome, 0) == null) return false;
            foreach (var folder in WoodcutFolders(chunk))
                foreach (var stand in folder.Entity.Children)
                    if (stand != null && !stand.IsBeingDestroyed && DistanceXZ(point, stand.transform.position) < 3f &&
                        (LivingWoodcutTree(stand) != null || CanRefillWoodcutStand(owner, chunk, folder, stand.transform.position))) return false;
            return true;
        }

        static BasicPopulationItem SpawnGroveStand(IPopulationFolder folder, ForestGenerator[] forests)
        {
            var chunk = (OverworldChunk)folder.Entity.Chunk;
            foreach (var forest in forests)
            {
                if (!TryTreeGrove(forest, chunk, out var grove)) continue;
                var biomes = forest.GetGenerated(false)?.BiomeSphereManager;
                var occupied = WoodcutFolders(chunk).SelectMany(population => population.Entity.Children)
                    .Where(stand => stand != null && !stand.IsBeingDestroyed && stand.GetComponent<TreeSpawner>() != null)
                    .Select(stand => stand.transform.position).ToArray();
                for (int i = 0; i < grove.Points.Length; i++)
                {
                    var anchor = grove.Points[i];
                    if (occupied.Any(point => DistanceXZ(point, anchor) <= GroveSlotReuseDistance)) continue;
                    // Static scenery loads after the grove survey. A nearby blocked root can
                    // still use the same slot if it finds solid ground in the same biome.
                    foreach (var offset in GroveRootOffsets)
                    {
                        var point = anchor + new Vector3(offset.x, 0, offset.y);
                        var biome = PrimaryBiome(biomes, point);
                        if (biome?.Biome?.name != grove.Biome || !TryPlaceWoodcutRoot(forest, chunk, ref point)) continue;
                        var prefab = GroveTreePrefab(biome.Biome, i + chunk.GridXIndex + chunk.GridZIndex);
                        if (prefab == null) continue;
                        var yaw = Mathf.Repeat((chunk.GridXIndex * 73f + chunk.GridZIndex * 137f + i * 109f), 360f);
                        var entity = SpawnHelper.Spawn(prefab, new SpawnData(biome.Generated), folder.Entity,
                            SaveMode.Child, point, Quaternion.Euler(0, yaw, 0));
                        if (entity == null) continue;
                        RecordTreeSpawn(prefab.name);
                        return BasicPopulationItem.Create(folder.Population, entity);
                    }
                }
            }
            return null;
        }

        static void RepairSavedWoodcutStands(ForestGenerator owner, OverworldChunk chunk, IPopulationFolder[] folders)
        {
            var accepted = new List<Vector3>();
            bool entrance = IsEntranceWoodcutChunk(owner, chunk);
            int cap = EntranceWoodcutCap(owner, chunk, settings.HarvestableTreesPerChunk);
            int removed = 0, unresolved = 0;
            var stands = folders.SelectMany(folder => folder.Entity.Children.Where(stand => SameForestPopulationParent(stand, folder))
                .Select(stand => (Folder: folder, Stand: stand)))
                .Where(entry => entry.Stand.GetComponent<TreeSpawner>() != null || LivingWoodcutTree(entry.Stand) != null)
                .OrderBy(entry => SurfacePopulationBlocked(owner, chunk, entry.Stand.transform.position, entry.Folder.Definition))
                .ThenBy(entry => entry.Stand.transform.position.x).ThenBy(entry => entry.Stand.transform.position.z).ToArray();
            foreach (var entry in stands)
            {
                var stand = entry.Stand;
                var position = stand.transform.position;
                if (!For(owner).Mask.Contains(position.x, position.z)) continue;
                if ((!entrance || accepted.Count < cap) && RepairSurfacePopulationItem(owner, chunk, entry.Folder.Definition, stand, accepted)) continue;
                // Retire excess generated entrance spawners only when they contain either
                // no child or just their own standing tree. Detached logs are independent.
                var tree = LivingWoodcutTree(stand);
                if (entrance && stand.GetComponent<TreeSpawner>() != null &&
                    stand.Children.All(child => tree != null && child == tree.Entity))
                {
                    stand.SceneDestroy();
                    removed++;
                }
                else unresolved++;
            }
            if (removed > 0 || unresolved > 0)
                MelonLogger.Msg($"FOREST_WOODCUT_PLACEMENT_REPAIR chunk={chunk.ChunkIdentifier} kept={accepted.Count} retired={removed} unresolved={unresolved}");
        }

        static void MoveWoodcutStand(NetworkEntity stand, Vector3 position)
        {
            var tree = LivingWoodcutTree(stand);
            bool moveStand = (position - stand.transform.position).sqrMagnitude > .08f * .08f;
            bool moveTree = tree != null && tree.Entity != stand &&
                (moveStand || (position - tree.transform.position).sqrMagnitude > .08f * .08f);
            if (moveStand)
            {
                stand.transform.position = position;
                stand.ForcePositionSync();
            }
            if (moveTree)
            {
                tree.transform.position = stand.transform.position;
                tree.Entity.ForcePositionSync();
            }
            var model = tree?.Root?.Model?.Entity;
            if ((moveStand || moveTree) && model != null && model != stand && model != tree.Entity) model.ForcePositionSync();
        }
    }
}
#endif
