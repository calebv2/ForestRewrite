#if FOREST_CLIENT
#pragma warning disable 0169, 0414, 0649
#endif
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using System.Threading.Tasks;
using Alta.Caves;
using Alta.Chunks;
using Alta.Networking;
using ATT.Saving;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    // The Depths: one chain of native cave floors under Redwoods Hollow. Each floor is a real game
    // cave layer, dug by the game's own generator from a fixed seed (so it is the same every time),
    // and joined to the next by the generator's own walkable tunnel. Floors use their own layer ids
    // and chunk names so the stock mines and Extended Televator never treat them as mine floors.
    // Floor 1 sits just below the Hollow. Pilot: floors 1 to DepthsPilotFloors.
    public sealed partial class ForestRewriteMod
    {
        const int DepthsId = 20000, DepthsFloors = 100;
        // How many floors the pilot digs (the rest of the hundred are not spawned yet).
        const int DepthsPilotFloors = 100;
        // Floor 1's top, in world height. A floor's 400 x 400 m chunk wins over the forest wherever they
        // overlap (the forest ground in floor 1's square dips to 10.4 m), and the forest's own chunks
        // only cover heights from 0 up. A top of exactly 0 overlaps nothing above ground and leaves no
        // height in between that belongs to no chunk, so the lift shaft is never outside a chunk.
        const float DepthsTopY = 0f;
        // Floor 1 starts under the far east end of the Hollow chamber (local 243, -20, -6).
        static readonly Vector2 DepthsEntrance = new Vector2(1420f + 243f, 1369.24f - 6f);

        sealed class DepthsFloor
        {
            public int Id;
            public CaveLayerStreamer Streamer;
            public GenerationBase Generator;
            public Vector3 Arrival;
            public bool Ready, Finishing, HasExit, WasForced;
            public float StartedAt, ReadyAt;
            public Vector2 Exit, ExitDirection;
            public Transform Well;
            public List<Mesh> WellMeshes;
#if FOREST_CLIENT
            public int Generation;
            public bool EntranceAvailable;
            public GameObject PassageCover;
            public Transform RouteMarkers;
#endif
        }
        static readonly Dictionary<int, DepthsFloor> depthsFloors = new Dictionary<int, DepthsFloor>();
        static readonly Dictionary<Chunk, int> heldDepths = new Dictionary<Chunk, int>();

        static bool IsDepthsId(int id) => id >= DepthsId && id < DepthsId + DepthsFloors;
        static bool OurDepths(ICaveLayer layer) => layer != null && IsDepthsId(layer.LayerIdentifier);
        static int DepthsFloorNumber(int id) => id - DepthsId + 1;
        static bool DepthsEnabled => settings != null && (settings.EnableDepths || Environment.GetEnvironmentVariable("FOREST_DEPTHS") == "1");
        // Side chambers, wall fossils, gate arches, trail caps and glowing mushroom colonies were
        // added in 0.7.118-0.7.140. Players found them out of place, so they are switched off.
        static readonly bool DepthsExtras = false;

        static void HoldDepths(Chunk chunk) { heldDepths[chunk] = heldDepths.TryGetValue(chunk, out var n) ? n + 1 : 1; }
        static void ReleaseDepths(Chunk chunk) { if (heldDepths.TryGetValue(chunk, out var n)) { if (n <= 1) heldDepths.Remove(chunk); else heldDepths[chunk] = n - 1; } }

        // Installed on server and client: every hook returns straight away for any layer that is not ours.
        static void InstallDepthsPatches(HarmonyLib.Harmony h)
        {
            Patch(h, typeof(CaveLayerStreamer), "InitializeCaveLayer", null, nameof(DepthsInitialized));
            Patch(h, typeof(CaveLayerStreamer), "GetIdentifier", nameof(DepthsIdentifier));
            Patch(h, typeof(CaveLayerStreamer), "SyncLayer", null, nameof(DepthsSynced));
            Patch(h, typeof(CaveLayerStreamer), "OnExitReady", nameof(DepthsExit));
            Patch(h, typeof(CaveLayerManager), "WaitForEntranceInformation", nameof(DepthsWait));
            Patch(h, typeof(CaveLayerManager), "RequestPortalRegistering", nameof(DepthsPortal));
            Patch(h, typeof(CaveLayerChunk), "PrepareAdjacentLayers", nameof(DepthsNeighbours));
            // Run after any other mod's SetupLayer prefix (Extended Televator reseeds stock floors by
            // layer number), so they see our own layer id and leave these floors alone.
            h.Patch(Method(typeof(GenerationBase), "SetupLayer"), prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsSetup)) { priority = HarmonyLib.Priority.Last });
            Patch(h, typeof(GenerationBase), "StartGenerating", nameof(DepthsGenerationBegin), nameof(DepthsGenerationStarted));
            Patch(h, typeof(GenerationBase), "OnDestroy", nameof(DepthsGenerationDestroyed));
#if FOREST_CLIENT
            Patch(h, typeof(PortalBasedCullingCamera), "CalculateCulling", null, nameof(DepthsNearPortal));
#endif
            Patch(h, typeof(Chunk), "set_IsForceLoaded", nameof(KeepDepthsLoaded));
#if !FOREST_CLIENT
            var dynamicLoad = typeof(CaveLayerStreamer).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single(m => m.Name.EndsWith("LoadDynamic", StringComparison.Ordinal));
            h.Patch(dynamicLoad, prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsSavedLoad)));
            var dynamicUnload = typeof(CaveLayerStreamer).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single(m => m.Name.EndsWith(".UnloadDynamic", StringComparison.Ordinal));
            h.Patch(dynamicUnload, prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsUnloading)));
#endif
            h.Patch(Method(typeof(CaveLayerChunk), "PlayerEnteredChunk"), transpiler: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsAchievement)));
            InstallDepthsLiftPatches(h);
            InstallDepthsTelevatorPatch(h);
            InstallDepthsBandPatches(h);
            InstallDepthsWellPatches(h);
        }

        static IEnumerable<CodeInstruction> DepthsAchievement(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(ICaveLayer), "LayerIdentifier");
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getter)) { instruction.opcode = OpCodes.Call; instruction.operand = Method(typeof(ForestRewriteMod), nameof(DepthsAchievementLayer)); }
                yield return instruction;
            }
        }
        // Mine achievements look at the layer number; ours count as the matching mine depth.
        static int DepthsAchievementLayer(ICaveLayer layer) => OurDepths(layer) ? layer.LayerIdentifier - DepthsId : (OurCave(layer) ? CaveDepth(layer.LayerIdentifier) : layer.LayerIdentifier);
        static void KeepDepthsLoaded(Chunk __instance, ref bool value) { if (heldDepths.ContainsKey(__instance)) value = true; }
        static bool DepthsIdentifier(int layer, ref string __result)
        {
            if (!IsDepthsId(layer)) return true;
            // A floor saved under one band style cannot be loaded under another (its saved creatures and
            // ore point at spots the new layout does not have), so the style is part of the save name.
            var band = DepthsBandFor(DepthsFloorNumber(layer));
            __result = "ForestRewrite Depths Floor " + DepthsFloorNumber(layer) + " - " + identity + (band == null ? "" : " - " + band.Revision);
            return false;
        }
        static void DepthsInitialized(CaveLayerStreamer __instance, int layerId)
        {
            if (!IsDepthsId(layerId)) return;
            if (!depthsFloors.TryGetValue(layerId, out var floor) || floor.Streamer != __instance)
            {
                ReleaseDepthsWell(floor);
#if FOREST_CLIENT
                ResetDepthsRoute(floor);
#endif
                depthsFloors[layerId] = new DepthsFloor { Id = layerId, Streamer = __instance };
            }
            __instance.Entity.Prefab.SaveMode = SaveMode.Ignore;
        }
        static void DepthsSynced(CaveLayerStreamer __instance) { if (OurDepths(__instance)) __instance.Manager.Layers.Remove(__instance.LayerIdentifier); }
        static bool DepthsWait(int layer, ref Task __result) { if (!IsDepthsId(layer)) return true; __result = Task.CompletedTask; return false; }
        static bool DepthsNeighbours(CaveLayerChunk __instance) => !OurDepths(__instance.GetComponent<ICaveLayer>());
        // The game picks a floor's rock style and creatures from its layer number. Ours use the mine's
        // own style for the same depth (floor 1 = mine floor 1). The seed was already taken from our id.
        static void DepthsSetup(CaveLayerStreamer streamer, ref int layer) { if (OurDepths(streamer)) layer = streamer.LayerIdentifier - DepthsId; }

        static bool DepthsPortal(ICaveLayer streamer)
        {
            if (!OurDepths(streamer)) return true;
            LinkDepthsEntrance(streamer);
            // A lower floor may sync before its predecessor. Repair its link too.
            if (depthsFloors.TryGetValue(streamer.LayerIdentifier + 1, out var below) && below.Streamer != null)
                LinkDepthsEntrance(below.Streamer);
            return false;
        }

        static void LinkDepthsEntrance(ICaveLayer streamer)
        {
            int id = streamer.LayerIdentifier;
            ICaveLayer above = null;
            if (id != DepthsId && depthsFloors.TryGetValue(id - 1, out var previous) && previous.Streamer != null)
                above = previous.Streamer;
            var target = id == DepthsId ? DepthsHollowChunk() : above?.Chunk;
            if (target == null || streamer.Chunk == null) return;
            // ConnectTwoWay appends to both adjacency lists on every call.
            if (!streamer.Chunk.Connections.ForcedAdjacent.Any(c => c.Chunk == target))
                ChunkConnections.ConnectTwoWay(streamer.Chunk, target);
            streamer.RegisterPortal(target, above);
        }

#if FOREST_CLIENT
        // Keep adjoining terrain visible around bends in the ramp. The stock camera
        // can hide it just 10 m from the portal when looking across the opening.
        static void DepthsNearPortal(CullingPortal portal, LocationChunk targetChunk, Vector3 ___cameraPosition, ref bool __result)
        {
            if (!__result || !(targetChunk is CaveLayerChunk) || (portal.Center - ___cameraPosition).sqrMagnitude > 22f * 22f) return;
            var local = LocationChunk.ChunkWithLocalPlayer as CaveLayerChunk;
            if (local == null) return;
            var a = local.GetComponent<ICaveLayer>();
            var b = targetChunk.GetComponent<ICaveLayer>();
            if (OurDepths(a) && OurDepths(b) && Math.Abs(a.LayerIdentifier - b.LayerIdentifier) == 1)
                __result = false;
        }
#endif

        static LocationChunk DepthsHollowChunk()
        {
            var top = new Vector3(DepthsEntrance.x, DepthsTopY + 12f, DepthsEntrance.y);
            return LocationChunk.AllLocationChunks.OfType<OverworldChunk>().FirstOrDefault(c => c.Bounds.Contains(top));
        }

        static bool DepthsExit(CaveLayerStreamer __instance, Vector2 exit, Vector2 exitDirection)
        {
            if (!OurDepths(__instance)) return true;
            if (depthsFloors.TryGetValue(__instance.LayerIdentifier, out var floor)) { floor.Exit = exit; floor.ExitDirection = exitDirection; floor.HasExit = true; }
#if !FOREST_CLIENT
            int next = __instance.LayerIdentifier + 1;
            if (DepthsEnabled && next < DepthsId + DepthsPilotFloors)
            {
                float nextDepth = __instance.Depth + CaveSettings<GeneralSettings>.Instance.HeightSeparation;
                if (IsDepthsCampId(__instance.LayerIdentifier))
                {
                    // Below a camp floor's well: the next floor starts lower, its way in under the camp.
                    var well = PlanDepthsWell(__instance.transform.position.y, exit, exitDirection);
                    nextDepth += DepthsCampDrop; exit = well.NextEntrance; exitDirection = well.NextDirection;
                }
                SpawnDepthsFloor(next, nextDepth, exit, exitDirection);
            }
#endif
            return false;
        }

        static void DepthsGenerationBegin(GenerationBase __instance)
        {
            var streamer = __instance.LayerStreamer;
            if (!OurDepths(streamer)) return;
            int id = streamer.LayerIdentifier;
            if (!depthsFloors.TryGetValue(id, out var floor) || floor.Streamer != streamer)
            {
#if FOREST_CLIENT
                ResetDepthsRoute(floor);
#endif
                depthsFloors[id] = floor = new DepthsFloor { Id = id, Streamer = streamer };
            }
            if (floor.Generator != __instance) ReleaseDepthsWell(floor);
            floor.Generator = __instance;
            floor.Ready = floor.HasExit = floor.Finishing = false;
#if FOREST_CLIENT
            ResetDepthsRoute(floor);
#endif
            floor.StartedAt = Time.realtimeSinceStartup;
            floor.WasForced = streamer.Chunk.IsForceLoaded;
        }

        static void DepthsGenerationDestroyed(GenerationBase __instance)
        {
            var streamer = __instance.LayerStreamer;
            if (streamer == null || !depthsFloors.TryGetValue(streamer.LayerIdentifier, out var floor)
                || !ReferenceEquals(floor.Generator, __instance)) return;
            floor.Ready = floor.HasExit = floor.Finishing = false;
            floor.Generator = null;
#if FOREST_CLIENT
            ResetDepthsRoute(floor);
#endif
            ReleaseDepthsWell(floor);
        }

        static void DepthsGenerationStarted(GenerationBase __instance, Task __result) { if (OurDepths(__instance.LayerStreamer)) _ = FinishDepthsFloor(__instance, __result); }

        static async Task FinishDepthsFloor(GenerationBase generator, Task generation)
        {
            var streamer = generator.LayerStreamer;
            if (!depthsFloors.TryGetValue(streamer.LayerIdentifier, out var floor) || floor.Generator != generator || floor.Finishing) return;
#if FOREST_CLIENT
            int generationNumber = floor.Generation;
#endif
            bool Current() => generator != null && streamer != null && floor.Generator == generator
#if FOREST_CLIENT
                && floor.Generation == generationNumber
#endif
                && depthsFloors.TryGetValue(floor.Id, out var current) && current == floor;
            floor.Finishing = true;
#if !FOREST_CLIENT
            var chunk = streamer.Chunk;
            bool wasForced = floor.WasForced;
            HoldDepths(chunk);
#endif
            try
            {
                await generation;
                if (!Current()) return;
                try { ClearDepthsPassages(floor); }
                catch (Exception ex) { MelonLogger.Warning($"FOREST_DEPTHS_PASSAGE_FAILED floor={DepthsFloorNumber(floor.Id)} {ex}"); }
#if FOREST_CLIENT
                // The incoming ramp can be usable even when the camp at the far end
                // or the check for clear ground at the entrance fails.
                _ = CheckDepthsEntrance(floor, Current);
#endif
                DepthsPortal(streamer);
                // ClientSpawn supplies the generator directly. Build before the arrival
                // check, so an obstructed spawn point cannot remove a whole staircase.
                if (IsDepthsCampId(floor.Id))
                {
                    for (int w = 0; w < 40 && !floor.HasExit; w++)
                    {
                        await Task.Delay(250);
                        if (!Current()) return;
                    }
                    if (!floor.HasExit) throw new InvalidOperationException("Missing exit for Heartroot Well");
                    BuildDepthsWell(floor, generator);
                }
                var hits = new List<RaycastHit>(); Vector2 entrance = generator.Entrance; int rawHits = 0, ownHits = 0;
                // The cave's colliders can lag a moment behind the end of generation, so look again a few times.
                for (int attempt = 0; attempt < 10 && hits.Count == 0; attempt++)
                {
                if (attempt > 0) { await Task.Delay(500); if (!Current()) return; }
                Physics.SyncTransforms(); rawHits = ownHits = 0;
                for (int radius = 2; radius <= 60 && hits.Count == 0; radius += 3)
                    for (int a = 0; a < 16; a++)
                    {
                        float angle = a * Mathf.PI / 8, x = entrance.x + Mathf.Cos(angle) * radius, z = entrance.y + Mathf.Sin(angle) * radius;
                        foreach (var hit in Physics.RaycastAll(new Vector3(x, streamer.transform.position.y - 1, z), Vector3.down, 16, ~0, QueryTriggerInteraction.Ignore))
                        {
                            rawHits++;
                            if (hit.normal.y < 0.8f || !hit.collider.transform.IsChildOf(generator.transform)) continue;
                            ownHits++;
                            var feet = hit.point + Vector3.up * 0.08f;
                            if (!Physics.CheckCapsule(feet + Vector3.up * 0.4f, feet + Vector3.up * 1.7f, 0.3f, ~0, QueryTriggerInteraction.Ignore)) hits.Add(hit);
                        }
                    }
                }
                if (hits.Count == 0) throw new InvalidOperationException(FormattableString.Invariant($"No clear arrival floor on Depths floor {DepthsFloorNumber(floor.Id)} entrance=({entrance.x:F1},{entrance.y:F1}) top={streamer.transform.position.y:F1} hits={rawHits} ownFlat={ownHits} colliders={generator.GetComponentsInChildren<Collider>().Length}"));
                floor.Arrival = hits.OrderBy(h => (new Vector2(h.point.x, h.point.z) - entrance).sqrMagnitude).First().point;
                floor.Ready = true; floor.ReadyAt = Time.realtimeSinceStartup;
#if FOREST_CLIENT
                try { BuildDepthsRoute(floor); }
                catch (Exception ex) { MelonLogger.Warning($"FOREST_DEPTHS_ROUTE_FAILED floor={DepthsFloorNumber(floor.Id)} {ex}"); }
#endif
                try { if (DepthsExtras) BuildDepthsDiscovery(floor, generator); }
                catch (Exception ex) { MelonLogger.Warning($"FOREST_DEPTHS_DISCOVERY_FAILED floor={DepthsFloorNumber(floor.Id)} {ex}"); }
                MelonLogger.Msg($"FOREST_DEPTHS_FLOOR_READY floor={DepthsFloorNumber(floor.Id)} style={generator.Layer} top={streamer.transform.position.y:F1} arrival={floor.Arrival} seconds={floor.ReadyAt - floor.StartedAt:F1}");
            }
            catch (Exception e) { MelonLogger.Error("FOREST_DEPTHS_FLOOR_FAILED floor=" + DepthsFloorNumber(floor.Id) + ": " + e); }
            finally
            {
                if (Current()) floor.Finishing = false;
#if !FOREST_CLIENT
                ReleaseDepths(chunk);
                if (chunk != null && !heldDepths.ContainsKey(chunk)) chunk.IsForceLoaded = wasForced;
#endif
            }
        }

#if !FOREST_CLIENT
        sealed class DepthsRecord { public int Id; public float Depth, X, Z, DirectionX, DirectionZ; }
        static readonly Dictionary<int, DepthsRecord> depthsRecords = new Dictionary<int, DepthsRecord>();
        static string depthsLayoutFile;
        static bool restoringDepths;
        static double nextDepthsCheck;

        static void DepthsSavedLoad(CaveLayerStreamer __instance, bool hasGenerated) { if (OurDepths(__instance) && hasGenerated) Set(__instance, "isGenerated", true); }

        // The game gives every cave floor its own walking map and never removes it, and the whole
        // server can hold at most 255 (shared with the mines and Extended Televator). A Depths floor
        // hands its map back when it unloads; the floor builds a fresh one the next time it loads.
        static readonly List<(Pathfinding.NavGraph Graph, int Floor, float At)> depthsGraphsToRelease = new List<(Pathfinding.NavGraph, int, float)>();
        static int depthsGraphsReleased;

        static void DepthsUnloading(CaveLayerStreamer __instance)
        {
            if (!OurDepths(__instance) || !NetworkSceneManager.IsServer) return;
            var graph = Get<Pathfinding.RecastGraph>(__instance, "navGraph");
            if (graph == null) return;
            Set(__instance, "navGraph", null);
            // Wait a moment so the floor's creatures are gone before their map is.
            depthsGraphsToRelease.Add((graph, DepthsFloorNumber(__instance.LayerIdentifier), Time.realtimeSinceStartup + 5f));
        }

        static void ReleaseDepthsGraphs()
        {
            if (depthsGraphsToRelease.Count == 0 || AstarPath.active == null || AstarPath.active.isScanning) return;
            for (int i = depthsGraphsToRelease.Count - 1; i >= 0; i--)
            {
                var entry = depthsGraphsToRelease[i];
                if (Time.realtimeSinceStartup < entry.At) continue;
                try
                {
                    bool removed = AstarPath.active.data.RemoveGraph(entry.Graph);
                    depthsGraphsToRelease.RemoveAt(i);
                    if (removed) depthsGraphsReleased++;
                    MelonLogger.Msg($"FOREST_DEPTHS_GRAPH_RELEASED floor={entry.Floor} removed={removed} graphsInUse={AstarPath.active.data.graphs.Count(g => g != null)}");
                }
                catch (InvalidOperationException) { return; }
                catch (Exception e) { depthsGraphsToRelease.RemoveAt(i); MelonLogger.Error("FOREST_DEPTHS_GRAPH_RELEASE_FAILED floor=" + entry.Floor + ": " + e); }
            }
        }

        // OnExitReady runs inside the game's terrain renderer. If a file reader
        // locks the layout, an uncaught sharing violation aborts all floor geometry.
        // Retry the latest complete snapshot, keeping the previous save intact.
        static float depthsSaveRetryAt;
        static void SaveDepthsLayout()
        {
            if (restoringDepths || depthsLayoutFile == null || Time.realtimeSinceStartup < depthsSaveRetryAt) return;
            try
            {
                string temporary = depthsLayoutFile + ".tmp";
                File.WriteAllText(temporary, Newtonsoft.Json.JsonConvert.SerializeObject(depthsRecords.Values.OrderBy(r => r.Id), Newtonsoft.Json.Formatting.Indented));
                if (File.Exists(depthsLayoutFile)) File.Replace(temporary, depthsLayoutFile, null);
                else File.Move(temporary, depthsLayoutFile);
                if (depthsSaveRetryAt > 0) MelonLogger.Msg("FOREST_DEPTHS_LAYOUT_RECOVERED floors=" + depthsRecords.Count);
                depthsSaveRetryAt = 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                int delay = depthsSaveRetryAt > 0 ? 30 : 2;
                depthsSaveRetryAt = Time.realtimeSinceStartup + delay;
                MelonLogger.Warning($"FOREST_DEPTHS_LAYOUT_RETRY floors={depthsRecords.Count} delay={delay}s error={ex.Message}");
            }
        }

        // Floors already dug come back as unloaded placeholders, so a player who logged out down
        // there has a chunk to log back into.
        static void RestoreDepthsLayout(CaveLayerManager manager)
        {
            if (depthsLayoutFile != null) return;
            depthsLayoutFile = System.IO.Path.Combine(directory, "depths-layout-" + identity + "-" + Get<int>(manager, "seed") + "-top" + DepthsTopY.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                // A layout saved with another camp pit depth puts every floor below a camp in the wrong place.
                + "-drop" + DepthsCampDrop.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + ".json");
            if (!File.Exists(depthsLayoutFile)) return;
            var records = Newtonsoft.Json.JsonConvert.DeserializeObject<DepthsRecord[]>(File.ReadAllText(depthsLayoutFile));
            if (records == null || records.Any(r => !IsDepthsId(r.Id) || float.IsNaN(r.Depth) || float.IsInfinity(r.Depth))) throw new InvalidDataException("Invalid saved Depths layout");
            restoringDepths = true;
            try { foreach (var record in records.OrderBy(r => r.Id)) SpawnDepthsFloor(record.Id, record.Depth, new Vector2(record.X, record.Z), new Vector2(record.DirectionX, record.DirectionZ)); }
            finally { restoringDepths = false; }
            MelonLogger.Msg("FOREST_DEPTHS_LAYOUT_RESTORED floors=" + records.Length);
        }

        static CaveLayerStreamer SpawnDepthsFloor(int id, float depth, Vector2 entrance, Vector2 direction)
        {
            if (!IsDepthsId(id)) throw new ArgumentOutOfRangeException(nameof(id));
            if (depthsFloors.TryGetValue(id, out var existing) && existing.Streamer != null)
            {
                bool moved = existing.Streamer.Depth != depth || existing.Streamer.Entrance != entrance;
                existing.Streamer.SetEntrance(depth, entrance, direction);
                if (moved)
                {
                    // Keep the saved layout in step, or the next restart puts the floor back where it was.
                    depthsRecords[id] = new DepthsRecord { Id = id, Depth = depth, X = entrance.x, Z = entrance.y, DirectionX = direction.x, DirectionZ = direction.y };
                    SaveDepthsLayout();
                    MelonLogger.Msg($"FOREST_DEPTHS_FLOOR_MOVED floor={DepthsFloorNumber(id)} depth={depth:F1} entrance=({entrance.x:F1},{entrance.y:F1})");
                }
                return existing.Streamer;
            }
            var manager = CaveLayerManager.Instance;
            var prefab = Resources.Load<GameObject>("network prefabs/generation/Cave Layer Chunk").GetComponent<NetworkPrefab>();
            CaveLayerStreamer result = null;
            SpawnHelper.Spawn(prefab, SpawnData.Default, manager.Entity.Scene.GlobalChunk, manager.transform,
                new Vector3(entrance.x - manager.transform.position.x, -depth, entrance.y - manager.transform.position.z), Quaternion.identity, e =>
                {
                    e.Prefab.SaveMode = SaveMode.Ignore;
                    result = e.GetComponent<CaveLayerStreamer>();
                    result.InitializeCaveLayer(manager, id);
                    result.SetEntrance(depth, entrance, direction);
                    DepthsPortal(result);
                });
            depthsRecords[id] = new DepthsRecord { Id = id, Depth = depth, X = entrance.x, Z = entrance.y, DirectionX = direction.x, DirectionZ = direction.y };
            SaveDepthsLayout();
            MelonLogger.Msg($"FOREST_DEPTHS_FLOOR_SPAWNED floor={DepthsFloorNumber(id)} depth={depth:F1} top={manager.transform.position.y - depth:F1} entrance=({entrance.x:F1},{entrance.y:F1})");
            return result;
        }

        static void UpdateDepths()
        {
            if (!ready || !NetworkSceneManager.IsServer) return;
            ReleaseDepthsGraphs();
            if (!DepthsEnabled || Time.realtimeSinceStartup < nextDepthsCheck) return;
            nextDepthsCheck = Time.realtimeSinceStartup + 2;
            if (depthsSaveRetryAt > 0) SaveDepthsLayout();
            var manager = CaveLayerManager.Instance; if (manager == null || manager.LayersSeedHash == null) return;
            if (!states.Values.Any(s => s.Hollow != null)) return;
            RestoreDepthsLayout(manager);
            EnsureDepthsLift();
            if (!depthsFloors.ContainsKey(DepthsId) || depthsFloors[DepthsId].Streamer == null)
                SpawnDepthsFloor(DepthsId, manager.transform.position.y - DepthsTopY, DepthsEntrance, Vector2.up);
        }

        // Lab: what the rock looks like round a floor's exit, where the way on goes down. For each
        // metre square: the floor heights a ray straight down finds (in this floor's rock only).
        static void MapDepthsExit(DepthsFloor floor)
        {
            var gen = floor.Streamer.Generator.transform; float top = floor.Streamer.transform.position.y;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(FormattableString.Invariant($"floor {DepthsFloorNumber(floor.Id)} top {top:F1} exit ({floor.Exit.x:F1},{floor.Exit.y:F1}) direction ({floor.ExitDirection.x:F2},{floor.ExitDirection.y:F2}) hasExit {floor.HasExit}"));
            sb.AppendLine("each cell: depth below the top of the highest floor a ray down meets, in metres (0-9, then a-z for 10-35); '.' = no rock all the way down; X = exit point");
            int open = 0;
            for (int dz = 20; dz >= -20; dz--)
            {
                for (int dx = -20; dx <= 20; dx++)
                {
                    if (dx == 0 && dz == 0) { sb.Append('X'); continue; }
                    var from = new Vector3(floor.Exit.x + dx, top + 1, floor.Exit.y + dz);
                    var hits = Physics.RaycastAll(from, Vector3.down, 80, ~0, QueryTriggerInteraction.Ignore).Where(h => h.collider.transform.IsChildOf(gen) && h.normal.y > .3f).OrderBy(h => h.distance).ToArray();
                    if (hits.Length == 0) { sb.Append('.'); open++; continue; }
                    int d = Mathf.Clamp(Mathf.RoundToInt(top - hits[0].point.y), 0, 35);
                    sb.Append(d < 10 ? (char)('0' + d) : (char)('a' + d - 10));
                }
                sb.AppendLine();
            }
            // The same seen from below: the lowest point of rock above each square (a ceiling or the underside of a floor).
            sb.AppendLine("from below: depth below the top of the lowest rock a ray up from 60 m down meets ('.' = none)");
            for (int dz = 20; dz >= -20; dz--)
            {
                for (int dx = -20; dx <= 20; dx++)
                {
                    var from = new Vector3(floor.Exit.x + dx, top - 60, floor.Exit.y + dz);
                    var hits = Physics.RaycastAll(from, Vector3.up, 62, ~0, QueryTriggerInteraction.Ignore).Where(h => h.collider.transform.IsChildOf(gen)).OrderBy(h => h.distance).ToArray();
                    if (hits.Length == 0) { sb.Append('.'); continue; }
                    int d = Mathf.Clamp(Mathf.RoundToInt(top - hits[0].point.y), 0, 60);
                    sb.Append(d < 10 ? (char)('0' + d) : d < 36 ? (char)('a' + d - 10) : '+');
                }
                sb.AppendLine();
            }
            File.WriteAllText(System.IO.Path.Combine(directory, "depths-exit-floor" + DepthsFloorNumber(floor.Id) + ".txt"), sb.ToString());
            MelonLogger.Msg($"FOREST_DEPTHS_EXIT_MAP floor={DepthsFloorNumber(floor.Id)} exit={floor.Exit} direction={floor.ExitDirection} openCells={open}");
        }

        // Lab: dig the pilot floors one after another and record what each costs.
        // Lab only: the photo pass is handed each floor as the walk-through reaches it (after its creatures,
        // chest and boss are there, before the boss check kills the boss).
        internal static Func<Dictionary<string, object>, Task> DepthsLabFloorHook { get; set; }
        static async Task CallDepthsLabHook(DepthsFloor floor)
        {
            if (DepthsLabFloorHook == null) return;
            int number = DepthsFloorNumber(floor.Id);
            var info = new Dictionary<string, object>
            {
                ["floor"] = number, ["band"] = DepthsBandFor(number)?.Name ?? "mine style", ["streamer"] = floor.Streamer,
                ["arrival"] = floor.Arrival, ["exit"] = floor.Exit, ["walkable"] = DepthsWalkable(floor).ToArray(),
            };
            if (IsDepthsCamp(number) && floor.HasExit)
            {
                var plan = PlanDepthsWellFor(floor);
                info["wellCentre"] = new Vector3(plan.C.x, plan.Floor, plan.C.y);
                info["wellLanding"] = new Vector3(plan.Lc.x, plan.Landing, plan.Lc.y);
                info["wellCeiling"] = plan.Ceiling; info["wellRadius"] = WellRadius; info["wellWayOn"] = plan.At(plan.TrenchAngle, 8f, plan.Floor);
                float half = plan.Length * .5f; info["wellLookout"] = plan.At(plan.AngleAt(half), plan.RootRadius(plan.WalkY(half)) + 1.2f, plan.WalkY(half));
                info["wellWalkway"] = plan.At(plan.AngleAt(plan.Length * .3f), plan.Rw - .6f, plan.WalkY(plan.Length * .3f));
            }
            if (depthsBossStates.TryGetValue(floor.Id, out var boss) && boss.Leader != null && !boss.Leader.IsBeingDestroyed) info["boss"] = boss.Leader.transform.position;
            try { await DepthsLabFloorHook(info); }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_LAB_HOOK_FAILED floor=" + number + ": " + e); }
        }

        internal static async Task AuditDepths()
        {
            var rows = new List<string> { "floor,style,top,entranceX,entranceZ,arrivalX,arrivalY,arrivalZ,exitX,exitZ,secondsToReady,graphs,managedMB,unityMB" };
            var manager = CaveLayerManager.Instance;
            MelonLogger.Msg($"FOREST_DEPTHS_AUDIT_START managerY={manager.transform.position.y:F1} heightSeparation={CaveSettings<GeneralSettings>.Instance.HeightSeparation} hollowChunk={DepthsHollowChunk()?.name}");
            // Anything in the overworld lower than floor 1's top inside its footprint would overlap it.
            var forest = states.Keys.First(); var terrain = For(forest).Terrain; float lowest = float.PositiveInfinity; Vector3 lowAt = default; int below = 0, samples = 0;
            for (float x = DepthsEntrance.x - 200; x <= DepthsEntrance.x + 200; x += 10)
                for (float z = DepthsEntrance.y - 200; z <= DepthsEntrance.y + 200; z += 10)
                {
                    float y = terrain.GetHeightAtPosition(x, z); samples++;
                    if (y < DepthsTopY + 2) below++;
                    if (y < lowest) { lowest = y; lowAt = new Vector3(x, y, z); }
                }
            var overworld = LocationChunk.AllLocationChunks.OfType<OverworldChunk>().FirstOrDefault();
            MelonLogger.Msg($"FOREST_DEPTHS_FOOTPRINT lowestTerrain={lowest:F1} at={lowAt} samplesBelowTop={below}/{samples} floor1Top={DepthsTopY:F1} overworldY={overworld?.Bounds.min.y:F1}..{overworld?.Bounds.max.y:F1} overworldPriority={overworld?.Priority}");
            // Lab only: stop the walk-through early to look at one band.
            int auditFloors = int.TryParse(Environment.GetEnvironmentVariable("FOREST_LAB_DEPTHS_AUDIT_FLOORS"), out int auditLimit) ? Math.Max(1, Math.Min(auditLimit, DepthsPilotFloors)) : DepthsPilotFloors;
            bool routeOnly = Environment.GetEnvironmentVariable("FOREST_LAB_DEPTHS_ROUTE_ONLY") == "1";
            bool campWasForced = false;
            for (int i = 0; i < auditFloors; i++)
            {
                int id = DepthsId + i;
                for (int wait = 0; wait < 360 && (!depthsFloors.TryGetValue(id, out var f) || f.Streamer == null); wait++) await Task.Delay(500);
                if (!depthsFloors.TryGetValue(id, out var floor) || floor.Streamer == null) throw new InvalidOperationException("Depths floor never spawned: " + DepthsFloorNumber(id));
                var chunk = floor.Streamer.Chunk; bool previous = chunk.IsForceLoaded; HoldDepths(chunk);
                try
                {
                    var load = chunk.ForceLoad(); if (await Task.WhenAny(load, Task.Delay(240000)) != load) throw new TimeoutException("Depths floor load " + DepthsFloorNumber(id)); await load;
                    for (int w = 0; w < 360 && !floor.Ready; w++) await Task.Delay(500);
                    if (!floor.Ready) throw new InvalidOperationException("Depths floor not ready " + DepthsFloorNumber(id));
                    for (int w = 0; w < 120 && floor.Streamer.NeedToGeneratePathFinding; w++) await Task.Delay(500);
                    if (IsDepthsCampId(id)) EnsureDepthsServices(floor);
                    else if (DepthsExtras) EnsureDepthsDiscovery(floor);
                    if (!routeOnly) await Task.Delay(1500);
                    await chunk.Save();
                    var graphs = AstarPath.active?.data?.graphs?.Count(g => g != null) ?? -1;
                    GC.Collect();
                    double managed = GC.GetTotalMemory(false) / 1048576.0, priv = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / 1048576.0;
                    var e = floor.Streamer.Entrance;
                    rows.Add(FormattableString.Invariant($"{DepthsFloorNumber(id)},{floor.Streamer.Generator.Layer},{floor.Streamer.transform.position.y:F1},{e.x:F1},{e.y:F1},{floor.Arrival.x:F1},{floor.Arrival.y:F1},{floor.Arrival.z:F1},{floor.Exit.x:F1},{floor.Exit.y:F1},{floor.ReadyAt - floor.StartedAt:F1},{graphs},{managed:F0},{priv:F0}"));
                    File.WriteAllLines(System.IO.Path.Combine(directory, "depths-pilot.csv"), rows);
                    MelonLogger.Msg("FOREST_DEPTHS_AUDIT_FLOOR " + rows[rows.Count - 1]);
                    // What the floor is made of: static pieces under its generator, and saved creatures/resources in its chunk.
                    string Clean(string n) { n = System.Text.RegularExpressions.Regex.Replace(n.Replace("(Clone)", ""), @"^\d+\s*-\s*", "").Trim(); int cut = n.IndexOfAny(new[] { '(', '_' }); return System.Text.RegularExpressions.Regex.Replace(cut > 3 ? n.Substring(0, cut) : n, @"\s*\d+$", "").Trim(); }
                    var statics = floor.Streamer.Chunk.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.GetComponentInParent<NetworkEntity>() == null).GroupBy(r => Clean(r.transform.parent != null && r.name.Contains("LOD") ? r.transform.parent.name : r.name)).OrderByDescending(g => g.Count()).Take(45).Select(g => g.Key + ":" + g.Count());
                    var entities = UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Where(n => n != null && n.Chunk == chunk && n.Prefab != null && !n.Prefab.name.Contains("Population Folder")).GroupBy(n => Clean(n.Prefab.name)).OrderByDescending(g => g.Count()).Take(45).Select(g => g.Key + ":" + g.Count());
                    MelonLogger.Msg($"FOREST_DEPTHS_CENSUS floor={DepthsFloorNumber(id)} band={DepthsBandFor(DepthsFloorNumber(id))?.Name ?? "mine style"} statics=[{string.Join(", ", statics)}] entities=[{string.Join(", ", entities)}]");
                    LogDepthsPopulations(floor, "ready");
                    if (depthsOreSwaps.TryGetValue(DepthsFloorNumber(id), out var swaps)) MelonLogger.Msg($"FOREST_DEPTHS_ORE floor={DepthsFloorNumber(id)} [{string.Join(", ", swaps.Select(s => s.Key + ":" + s.Value))}]");
                    if (!routeOnly && i % 10 == 4) { await Task.Delay(30000); LogDepthsPopulations(floor, "after45s"); }
                    if (IsDepthsCampId(id)) CheckDepthsWell(floor);
                    if (!routeOnly && IsDepthsCampId(id)) { await Task.Delay(25000); LogDepthsCampChest(floor, "after25s"); bool bossFloor = DepthsBosses.ContainsKey(DepthsFloorNumber(id)); if (bossFloor) await Task.Delay(12000); await CallDepthsLabHook(floor); if (bossFloor) { LogDepthsBoss(floor, true); await Task.Delay(4000); LogDepthsBoss(floor, false); } }
                    else await CallDepthsLabHook(floor);
                    // The way on from a camp can only be walked once the next floor is there too.
                    if (IsDepthsCampId(id - 1) && depthsFloors.TryGetValue(id - 1, out var camp) && camp.Streamer != null)
                    {
                        if (camp.Streamer.Chunk.IsLoaded) CheckDepthsWell(camp);
                        else MelonLogger.Warning("FOREST_DEPTHS_WELL_RECHECK_SKIPPED floor " + DepthsFloorNumber(camp.Id) + " is not loaded");
                        ReleaseDepths(camp.Streamer.Chunk);
                        camp.Streamer.Chunk.IsForceLoaded = campWasForced;
                    }
                    if (i == 0 || i == auditFloors - 1) MapDepthsExit(floor);
                    if (i == 0)
                    {
                        // Which chunks contain a point on the surface at the lowest spot, the arrival, and the Hollow floor?
                        string Owners(Vector3 p) => string.Join("|", LocationChunk.AllLocationChunks.Where(c => c.Bounds.Contains(p)).Select(c => c.name + ":" + c.Priority));
                        MelonLogger.Msg($"FOREST_DEPTHS_CHUNKS floorPriority={chunk.Priority} floorBounds={chunk.Bounds.min}..{chunk.Bounds.max} atLowSurface={Owners(lowAt + Vector3.up)} atArrival={Owners(floor.Arrival + Vector3.up)} atHollowFloor={Owners(new Vector3(DepthsEntrance.x, 36, DepthsEntrance.y))}");
                    }
                }
                finally
                {
                    if (IsDepthsCampId(id) && i < auditFloors - 1) campWasForced = previous;
                    else { ReleaseDepths(chunk); chunk.IsForceLoaded = previous; }
                }
            }
            // Does any floor's box overlap another cave chunk (stock mine, Extended Televator), or the
            // forest's own chunks (which start at height 0)?
            int overlaps = 0;
            var others = LocationChunk.AllLocationChunks.Where(c => !(c is OverworldChunk) && !(c.GetComponent<ICaveLayer>() is ICaveLayer l && OurDepths(l))).ToList();
            foreach (var floor in depthsFloors.Values.Where(f => f.Streamer != null).OrderBy(f => f.Id))
            {
                var box = floor.Streamer.Chunk.Bounds;
                foreach (var other in others)
                    if (other.Bounds.Intersects(box) && Mathf.Min(box.max.y, other.Bounds.max.y) - Mathf.Max(box.min.y, other.Bounds.min.y) > 0.01f)
                    { overlaps++; MelonLogger.Warning($"FOREST_DEPTHS_OVERLAP floor={DepthsFloorNumber(floor.Id)} other={other.name} otherBounds={other.Bounds.min}..{other.Bounds.max}"); }
                if (overworld != null && box.max.y > overworld.Bounds.min.y + 0.01f)
                { overlaps++; MelonLogger.Warning($"FOREST_DEPTHS_OVERLAP floor={DepthsFloorNumber(floor.Id)} other=forest top={box.max.y:F1}"); }
            }
            var ours = depthsFloors.Values.Where(f => f.Streamer != null).Select(f => f.Streamer.Chunk.Bounds).ToList();
            MelonLogger.Msg($"FOREST_DEPTHS_EXTENT floors={ours.Count} x={ours.Min(b => b.min.x):F0}..{ours.Max(b => b.max.x):F0} z={ours.Min(b => b.min.z):F0}..{ours.Max(b => b.max.z):F0} y={ours.Min(b => b.min.y):F0}..{ours.Max(b => b.max.y):F0} othersX={(others.Count == 0 ? "none" : others.Min(c => c.Bounds.min.x).ToString("F0") + ".." + others.Max(c => c.Bounds.max.x).ToString("F0"))} othersZ={(others.Count == 0 ? "none" : others.Min(c => c.Bounds.min.z).ToString("F0") + ".." + others.Max(c => c.Bounds.max.z).ToString("F0"))}");
            MelonLogger.Msg($"FOREST_DEPTHS_OVERLAPS count={overlaps} otherCaveChunks={others.Count} range={(others.Count == 0 ? "none" : others.Min(c => c.Bounds.min.y).ToString("F0") + ".." + others.Max(c => c.Bounds.max.y).ToString("F0"))}");
            // Let the floors unload (no player is near them) and check their walking maps are handed back.
            int graphsBefore = AstarPath.active.data.graphs.Count(g => g != null), releasedBefore = depthsGraphsReleased;
            for (int w = 0; w < 240 && depthsFloors.Values.Any(f => f.Streamer != null && f.Streamer.Chunk.IsLoaded); w++) await Task.Delay(500);
            await Task.Delay(8000);
            int stillLoaded = depthsFloors.Values.Count(f => f.Streamer != null && f.Streamer.Chunk.IsLoaded);
            MelonLogger.Msg($"FOREST_DEPTHS_UNLOAD stillLoaded={stillLoaded} graphsBefore={graphsBefore} graphsAfter={AstarPath.active.data.graphs.Count(g => g != null)} released={depthsGraphsReleased - releasedBefore} pending={depthsGraphsToRelease.Count}");
            // Load floor 3 again: it must rebuild its walking map and come back the same.
            var again = depthsFloors[DepthsId + 2]; var arrivalBefore = again.Arrival; HoldDepths(again.Streamer.Chunk);
            try
            {
                await again.Streamer.Chunk.ForceLoad();
                for (int w = 0; w < 120 && (!again.Ready || again.Streamer.NeedToGeneratePathFinding); w++) await Task.Delay(500);
                MelonLogger.Msg($"FOREST_DEPTHS_RELOAD floor=3 ready={again.Ready} hasMap={!again.Streamer.NeedToGeneratePathFinding} arrivalMoved={Vector3.Distance(arrivalBefore, again.Arrival):F2} graphs={AstarPath.active.data.graphs.Count(g => g != null)}");
            }
            finally { ReleaseDepths(again.Streamer.Chunk); again.Streamer.Chunk.IsForceLoaded = false; }
            MelonLogger.Msg($"FOREST_DEPTHS_AUDIT_COMPLETE floors={rows.Count - 1}");
        }
#endif
    }
}
