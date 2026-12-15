#if !FOREST_CLIENT
using System;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Pathfinding;
using Alta.Populations;
using HarmonyLib;
using MelonLoader;
using Pathfinding;
using UnityEngine;

namespace ForestRewrite
{
    // The game's navigation mesh has a fixed bottom height. The rewritten forest carves valleys
    // below it, so those valleys got no navigation at all. A walking creature snaps to the
    // nearest navigation node when it starts, which lifted every valley mob onto the nearest
    // higher ground or rock platform top, where they collected in a bunch.
    public sealed partial class ForestRewriteMod
    {
        const float NavFloorMargin = 4f, NavFloorExtra = 40f, PerchedMobHeight = 3f;

        static void InstallForestNavigationFloor(HarmonyLib.Harmony harmony)
        {
            harmony.Patch(Method(typeof(Walker), "Start"),
                prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(WalkerStartPrefix)),
                postfix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(WalkerStartPostfix)));
        }

        static bool WalkerStartPrefix(Walker __instance, out Vector3 __state)
        {
            __state = __instance.transform.position;
            return !ready || !NetworkSceneManager.IsServer || !StartForestCaveWalker(__instance.topic);
        }

        // A creature placed on checked ground stays there even when the nearest node is far above it or far away.
        static void WalkerStartPostfix(Walker __instance, Vector3 __state)
        {
            if (!ready || !NetworkSceneManager.IsServer) return;
            var body = __instance.transform;
            // Also undo a long sideways snap: ground outside the game's navigation area has no node nearby.
            var moved = body.position - __state;
            if (moved.y <= 2.5f && moved.x * moved.x + moved.z * moved.z <= 16f) return;
            var entity = __instance.GetComponentInParent<NetworkEntity>();
            if (!(entity?.Chunk is OverworldChunk chunk) || !(chunk.ProceduralStreamer is ForestChunk streamer) ||
                !streamer.Forests.Any(Modified)) return;
            body.position = __state;
        }

        static void EnsureForestNavigation(OverworldChunk location)
        {
            var owner = states.Keys.FirstOrDefault(forest => Overlaps(forest, location));
            if (owner == null) return;
            var state = For(owner);
            var graph = AstarPath.active?.data?.recastGraph;
            if (graph != null)
            {
                var bounds = location.Bounds;
                float low = float.MaxValue;
                for (float x = bounds.min.x + 4; x < bounds.max.x; x += 8)
                    for (float z = bounds.min.z + 4; z < bounds.max.z; z += 8)
                        low = Mathf.Min(low, ForestSurfaceHeight(state, x, z));
                float floor = graph.forcedBoundsCenter.y - graph.forcedBoundsSize.y * .5f;
                if (low - NavFloorMargin < floor)
                {
                    float delta = floor - (low - NavFloorExtra);
                    AstarPath.active.AddWorkItem(() => LowerNavigationFloor(graph, delta));
                    // The chunk's own navigation update already ran against the old floor.
                    AstarPath.active.UpdateGraphs(new GraphUpdateObject(bounds));
                    MelonLogger.Msg(FormattableString.Invariant(
                        $"FOREST_NAV_FLOOR_EXTENDED chunk={location.ChunkIdentifier} oldFloor={floor:F1} chunkLow={low:F1} newFloor={floor - delta:F1}"));
                }
            }
            MovePerchedMobs(owner, state, location);
        }

        // Moving the bottom of the bounds moves the origin that every tile is measured from, so
        // existing tiles are shifted by the same amount to stay where they are in the world.
        static void LowerNavigationFloor(RecastGraph graph, float delta)
        {
            if (delta <= 0) return;
            graph.forcedBoundsSize += Vector3.up * delta;
            graph.forcedBoundsCenter -= Vector3.up * (delta * .5f);
            int shift = Mathf.RoundToInt(delta * Int3.Precision);
            var tiles = graph.GetTiles();
            if (tiles != null)
                foreach (var tile in tiles)
                {
                    if (tile?.vertsInGraphSpace == null) continue;
                    for (int i = 0; i < tile.vertsInGraphSpace.Length; i++) tile.vertsInGraphSpace[i].y += shift;
                }
            graph.RelocateNodes(graph.CalculateTransform());
        }

        // Mobs saved while the bug was live still stand on the rock tops. Put each one back on
        // checked ground nearby.
        static void MovePerchedMobs(ForestGenerator owner, State state, OverworldChunk chunk)
        {
            if (chunk.Entities == null) return;
            int moved = 0, stuck = 0;
            var bounds = chunk.Bounds;
            foreach (var entity in chunk.Entities.Entities.ToArray())
            {
                if (entity == null || entity.IsBeingDestroyed) continue;
                var folder = entity.ChunkingParent != null ? entity.ChunkingParent.GetComponent<BasicPopulationFolder>() : null;
                string setup = folder?.Definition?.name;
                if (setup != "Forest Biome Enemy Setup" && setup != "Forest Biome Creature Setup") continue;
                if (entity.GetComponentInChildren<Walker>() == null) continue;
                var position = entity.transform.position;
                if (position.y - ForestSurfaceGround(state, position.x, position.z, out _) < PerchedMobHeight) continue;
                bool placed = false;
                for (float radius = 6; radius <= 30 && !placed; radius += 4)
                    for (int step = 0; step < 8 && !placed; step++)
                    {
                        float angle = step * Mathf.PI / 4 + radius;
                        var point = new Vector3(position.x + Mathf.Cos(angle) * radius, 0, position.z + Mathf.Sin(angle) * radius);
                        if (point.x < bounds.min.x || point.x >= bounds.max.x || point.z < bounds.min.z || point.z >= bounds.max.z) continue;
                        if (!TrySurfacePopulationGround(owner, chunk, folder.Definition, ref point, entity) ||
                            !ForestFloorSupportsCreature(owner, point) || LakeBlocksMobPoint(point)) continue;
                        foreach (var body in entity.GetComponentsInChildren<Rigidbody>())
                            if (!body.isKinematic) body.velocity = Vector3.zero;
                        entity.transform.position = point;
                        Physics.SyncTransforms();
                        entity.ForcePositionSync();
                        placed = true;
                    }
                if (placed) moved++; else stuck++;
            }
            if (moved + stuck > 0)
                MelonLogger.Msg("FOREST_NAV_PERCHED_MOBS chunk=" + chunk.ChunkIdentifier + " moved=" + moved + " left=" + stuck);
        }
    }
}
#endif
