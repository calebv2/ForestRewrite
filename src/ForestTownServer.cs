#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Networking;
using Alta.Pages;
using ATT.Saving;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly HashSet<Chunk> townsLoading = new HashSet<Chunk>();

        static void ForestTownContentLoaded(OverworldChunk chunk)
        {
            var state = states.Values.FirstOrDefault(s => s.Town != null && s.Town.Buildings.Any(b => chunk.Bounds.Contains(b.Position)));
            if (state != null && townsLoading.Add(chunk)) _ = EnsureTownBuildings(chunk, state);
        }

        static async Task EnsureTownBuildings(OverworldChunk chunk, State state)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Hold(Chunk unloading) => unloading.UnloadingGate.Add(completion.Task);
            chunk.BeganUnloading += Hold;
            try
            {
                await Task.Yield();
                bool changed = false;
                foreach (var building in state.Town.Buildings.Where(b => chunk.Bounds.Contains(b.Position)))
                {
                    try { EnsureTownBuilding(chunk, building, ref changed); }
                    catch (Exception e) { MelonLogger.Error($"FOREST_TOWN_BUILDING_FAILED {building.Prefab}: {e.Message}"); }
                }
                if (changed)
                {
                    try { await chunk.Save(); }
                    catch (Exception error) { MelonLogger.Error($"FOREST_TOWN_SAVE_FAILED {chunk.ChunkIdentifier}: {error.Message}"); }
                }
            }
            finally
            {
                chunk.BeganUnloading -= Hold;
                townsLoading.Remove(chunk);
                completion.TrySetResult(true);
            }
        }

        static bool TownPrefabMatches(string actual,string expected) =>
            actual == expected || actual == expected + " (CustomizationIsland)";

        static NetworkPrefab TownShellPrefab(string id)
        {
            return PrefabManager.AllPrefabs.FirstOrDefault(prefab => TownPrefabMatches(PrefabDisplayName(prefab.name), id));
        }

        static string PrefabDisplayName(string name) =>
            System.Text.RegularExpressions.Regex.Replace(name, @"^\d+ - |\(Clone\)$", "");

        static void EnsureTownBuilding(OverworldChunk chunk, TownBuilding building, ref bool changed)
        {
            var prefab = TownShellPrefab(building.Prefab);
            if (prefab == null) throw new InvalidOperationException("The town prefab is unavailable. Check SyncLib and location registration in the startup log.");
            var templates = building.Stations.Select(station =>
                Resources.Load<GameObject>("network prefabs/"+station.Resource)?.GetComponent<NetworkPrefab>()).ToArray();
            var books = building.Stations.Select(station => string.IsNullOrEmpty(station.BookCollection) ? null :
                Resources.Load<PageCollection>("pages/collections/" + station.BookCollection)).ToArray();
            var candidates = chunk.Entities.Entities.Where(e => e != null && !e.IsBeingDestroyed && e.Prefab?.Hash == prefab.Hash &&
                Vector3.Distance(e.transform.position, building.Position) < 1f).ToArray();
            if (candidates.Length > 1) throw new InvalidOperationException("Multiple saved building copies overlap this locator.");
            var shell = candidates.SingleOrDefault();
            if (shell == null)
            {
                changed = true;
                shell = SpawnHelper.Spawn(prefab,SpawnData.Default,chunk,building.Position,Quaternion.identity);
            }
            if (shell == null || shell.IsBeingDestroyed || shell.Chunk != chunk) throw new InvalidOperationException("Unable to place the building inside its native chunk.");
            Physics.SyncTransforms();
            RetireLegacyWedgeStorage(chunk, building, shell, ref changed);
            int readyStations = 0;
            for (int i = 0; i < building.Stations.Length; i++)
            {
                var station = building.Stations[i];
                var template = templates[i];
                var book = books[i];
                if (template == null || (!string.IsNullOrEmpty(station.BookCollection) &&
                    (book == null || template.GetComponent<BookRestrictor>() == null)))
                {
                    MelonLogger.Error($"FOREST_TOWN_STATION_FAILED {station.Name} building={building.Prefab}: missing native resource {station.Resource}.");
                    continue;
                }
                Vector3 anchor = shell.transform.TransformPoint(station.Offset);
                Quaternion rotation = shell.transform.rotation * station.Rotation;
                var parent = TownSmithFixtureParent(shell,station);
                if (parent == null)
                {
                    MelonLogger.Warning($"FOREST_TOWN_STATION_FAILED {station.Name} building={building.Prefab}: stock mounting parent is unavailable.");
                    continue;
                }
                var existing = parent.Children.FirstOrDefault(e => e != null && !e.IsBeingDestroyed && e.Prefab?.Hash == template.Hash &&
                    Vector3.Distance(e.transform.position,anchor) < .6f);
                if (!TownStationHasSupport(shell,anchor,station))
                {
                    MelonLogger.Warning(FormattableString.Invariant($"FOREST_TOWN_STATION_UNSUPPORTED {station.Name} {anchor} shell={building.Prefab}"));
                    continue;
                }
                if (existing == null && IsAuthoredTownForge(building, station))
                {
                    existing=MoveSavedTownStation(shell,template,LegacyForgeOffset,LegacyForgeYaw,anchor,rotation,bakedArt:true);
                    if(existing!=null)changed=true;
                }
                if (existing == null && IsAuthoredChiselDeck(building, station))
                {
                    existing=MoveSavedTownStation(shell,template,LegacyChiselOffset,LegacyChiselYaw,anchor,rotation,bakedArt:false);
                    if(existing!=null)changed=true;
                }
                if (existing == null && building.Prefab == "ATT_TownBlacksmith")
                {
                    existing = MoveLegacyBlacksmithClamp(shell, template, station, anchor, rotation);
                    if (existing != null) changed = true;
                }
                if (existing == null && station.Resource == "environment/housing/Lockbox" &&
                    templates.Count(candidate => candidate != null && candidate.Hash == template.Hash) == 1)
                {
                    // A lockbox moved with the prefab editor is still the building's saved station.
                    var oldLockboxes = shell.Children.Where(e => e != null && !e.IsBeingDestroyed && e.Prefab?.Hash == template.Hash).ToArray();
                    if (oldLockboxes.Length == 1) existing = oldLockboxes[0];
                }
                if (existing != null)
                {
                    if (building.Prefab == "ATT_TownBlacksmith" && TurnSavedBlacksmithClamp(shell, existing, station, anchor, rotation))
                        changed = true;
                    if (IsAuthoredTownSmelter(building, station) &&
                        Mathf.Abs(Mathf.DeltaAngle(station.Yaw, TownSmelterYaw)) < 1 &&
                        Quaternion.Angle(existing.transform.rotation,
                            shell.transform.rotation * Quaternion.Euler(0, LegacySmelterYaw, 0)) < 2)
                    {
                        // Native smelter art is rotated 180 degrees relative to its mechanism.
                        existing.transform.rotation = rotation;
                        existing.ForcePositionSync();
                        changed = true;
                        MelonLogger.Msg($"FOREST_TOWN_SMELTER_ALIGNED chunk={chunk.ChunkIdentifier} yaw={TownSmelterYaw}");
                    }
                    if (station.BakedArt && UseBakedStationArt(existing)) changed = true;
                    try { changed |= EnsureTownSmithFixture(existing,station,spawnedNow:false); }
                    catch (Exception error)
                    {
                        MelonLogger.Error($"FOREST_TOWN_STATION_FAILED {station.Name} building={building.Prefab}: {error.Message}");
                        continue;
                    }
                    readyStations++;
                    continue;
                }
                changed = true;
                NetworkEntity entity = null;
                try
                {
                    entity = SpawnHelper.Spawn(template, SpawnData.Default, parent, SaveMode.Child,
                        position: spawned =>
                        {
                            spawned.transform.SetPositionAndRotation(anchor, rotation);
                            if (book != null) Set(spawned.GetComponent<BookRestrictor>(), "collection", book);
                        },
                        preChunking: spawned =>
                        {
                            if (station.BakedArt) UseBakedStationArt(spawned);
                        });
                    if (entity == null || entity.IsBeingDestroyed)
                    {
                        MelonLogger.Warning($"FOREST_TOWN_STATION_FAILED {station.Name} building={building.Prefab}: native spawn returned no live entity.");
                        continue;
                    }
                    EnsureTownSmithFixture(entity,station,spawnedNow:true);
                    readyStations++;
                    MelonLogger.Msg(FormattableString.Invariant($"FOREST_TOWN_STATION_READY {station.Name} building={building.Prefab} at={anchor} nativeHash={template.Hash}"));
                }
                catch (Exception error)
                {
                    if (entity != null && !entity.IsBeingDestroyed) entity.SceneDestroy();
                    MelonLogger.Error($"FOREST_TOWN_STATION_FAILED {station.Name} building={building.Prefab}: {error.Message}");
                }
            }
            string status = readyStations == building.Stations.Length ? "READY" : "INCOMPLETE";
            MelonLogger.Msg($"FOREST_TOWN_BUILDING_{status} {building.Prefab} chunk={chunk.ChunkIdentifier} restored={candidates.Length==1} stations={readyStations}/{building.Stations.Length}");
        }

        static NetworkEntity MoveSavedTownStation(NetworkEntity shell,NetworkPrefab prefab,Vector3 oldOffset,float oldYaw,
            Vector3 anchor,Quaternion rotation,bool bakedArt)
        {
            Vector3 previous=shell.transform.TransformPoint(oldOffset);
            Quaternion previousRotation=shell.transform.rotation*Quaternion.Euler(0,oldYaw,0);
            var matches=shell.Children.Where(entity=>entity!=null && !entity.IsBeingDestroyed &&
                entity.Prefab?.Hash==prefab.Hash && Vector3.Distance(entity.transform.position,previous)<.15f &&
                Quaternion.Angle(entity.transform.rotation,previousRotation)<2).ToArray();
            if(matches.Length!=1)return null;
            var station=matches[0];
            if(bakedArt)UseBakedStationArt(station);
            station.transform.SetPositionAndRotation(anchor,rotation);
            station.ForcePositionSync();
            MelonLogger.Msg($"FOREST_TOWN_STATION_ALIGNED name={PrefabDisplayName(prefab.name)} chunk={shell.Chunk.ChunkIdentifier} at={anchor}");
            return station;
        }

        static bool UseBakedStationArt(NetworkEntity station)
        {
            var art = station.GetComponent<AdditionalStaticContent>();
            if (art == null || !Get<bool>(art, "needsToInstantiate")) return false;
            Set(art, "needsToInstantiate", false);
            return true;
        }

        static bool TownStationSupport(NetworkEntity shell, Vector3 anchor, bool bakedArt)
        {
            // Test adjacent to the mechanism as well as on its mounting point. The baked
            // tabletop or stump can cover the precise center of an original station.
            float tolerance = bakedArt ? .9f : .38f;
            foreach (var offset in new[] { Vector3.zero, Vector3.right*.38f, Vector3.left*.38f, Vector3.forward*.38f, Vector3.back*.38f })
            {
                var found = Physics.RaycastAll(anchor+offset+Vector3.up*tolerance,Vector3.down,tolerance*2,~0,QueryTriggerInteraction.Ignore);
                if (found.Any(hit => hit.normal.y>.65f && hit.collider.transform.IsChildOf(shell.transform))) return true;
            }
            return false;
        }

        static bool TownStationHasSupport(NetworkEntity shell, Vector3 anchor, TownStation station)
        {
            if(TownStationSupport(shell,anchor,station.BakedArt))return true;
            if(!station.StockMount)return false;
            // Saved stock shelves and hooks may be above a table or inset into a wall.
            var start=anchor+Vector3.up*.35f;
            return Physics.RaycastAll(start,Vector3.down,2.65f,~0,QueryTriggerInteraction.Ignore)
                .Any(hit=>hit.normal.y>.65f && hit.collider.transform.IsChildOf(shell.transform)) ||
                Physics.OverlapSphere(anchor,.65f,~0,QueryTriggerInteraction.Ignore)
                    .Any(collider=>collider.transform.IsChildOf(shell.transform));
        }
    }
}
#endif
