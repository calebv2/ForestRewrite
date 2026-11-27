#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Run against a fresh test world so used doors and collected loot do not read as failures.
        static async Task AuditOriginalEncounters(ForestGenerator owner)
        {
            var sites = landmarks[owner];
            var catalog = ReadOriginalEncounters(owner);
            var rows = new List<string> { "id,prefab,chunk,core,blockers,defenders,shard,detail" };
            string report = System.IO.Path.Combine(directory, "original-encounter-audit.csv");
            int passed = 0;
            foreach (var template in catalog)
            {
                var site = sites.FirstOrDefault(s => s.Piece.Index == template.Piece.Index);
                var name = template.Core.name;
                if (site == null)
                {
                    rows.Add($"{template.Piece.Index},{name},,false,0,0,0,No planned site");
                    continue;
                }
                var position = LandmarkPosition(site);
                var chunk = LocationChunk.AllLocationChunks.OfType<OverworldChunk>().FirstOrDefault(c => c.Bounds.Contains(position));
                if (chunk == null)
                {
                    rows.Add($"{template.Piece.Index},{name},,false,0,0,0,No containing chunk");
                    continue;
                }

                bool wasHeld = chunk.IsForceLoaded;
                try
                {
                    var load = chunk.ForceLoad();
                    if (await Task.WhenAny(load, Task.Delay(60000)) != load) throw new TimeoutException("Chunk load timed out");
                    await load;
                    var core = UnityEngine.Object.FindObjectsOfType<GenerationCore>().FirstOrDefault(c => c.Chunk == chunk &&
                        c.name.StartsWith(name, StringComparison.Ordinal) && Vector3.Distance(c.transform.position, position) < 1);
                    if (core == null)
                    {
                        rows.Add($"{template.Piece.Index},{name},{chunk.ChunkIdentifier},false,0,0,0,Core missing");
                        continue;
                    }

                    int blockers = 0, defenders = 0, shard = 0;
                    bool ok = true;
                    string detail = "Static core loaded";
                    switch (template.Piece.Index)
                    {
                        case 86:
                            for (int attempt = 0; attempt < 40; attempt++)
                            {
                                (blockers, defenders, shard) = DomeInventory(core, chunk);
                                if (blockers >= 12 && defenders >= 6 && shard >= 1) break;
                                await Task.Delay(500);
                            }
                            ok = blockers >= 12 && defenders >= 6 && shard >= 1;
                            detail = ok ? "Native blockers and defenders and shard verified" : "Native dome payload incomplete";
                            break;
                        case 87:
                            await Task.Delay(1000);
                            ok = HasWellMechanism(position) && position.y - For(owner).Terrain.GetHeightAtPosition(position.x, position.z) > 5;
                            detail = ok ? "Well mechanism and open shaft verified" : "Well mechanism or shaft missing";
                            break;
                        case 114:
                            await Task.Delay(1000);
                            var loot = UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Where(e => e.Chunk == chunk &&
                                !e.IsBeingDestroyed && DistanceXZ(e.transform.position, position) <= core.Radius + 13).Select(NativePrefabName).ToArray();
                            ok = loot.Any(n => n == "Crate") && loot.Any(n => n == "Digging Dirt Mound");
                            detail = ok ? "Camp crate and diggable verified" : "Camp crate or diggable missing";
                            break;
                        case 138:
                            ok = UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Any(e => e.Chunk == chunk && e.Prefab != null &&
                                e.Prefab.name.Contains("Descent Shaft Gcore Elevator Dynamic") && DistanceXZ(e.transform.position, position) < core.Radius + 10) &&
                                position.y - For(owner).Terrain.GetHeightAtPosition(position.x, position.z) >= 40;
                            detail = ok ? "Elevator and open shaft verified" : "Elevator or shaft missing";
                            break;
                    }
                    if (ok) passed++;
                    rows.Add($"{template.Piece.Index},{name},{chunk.ChunkIdentifier},true,{blockers},{defenders},{shard},{detail}");
                    MelonLogger.Msg("FOREST_ENCOUNTER_CHECK id=" + template.Piece.Index + " " + detail);
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("FOREST_ENCOUNTER_CHECK_FAILED id=" + template.Piece.Index + " " + e.Message);
                    rows.Add($"{template.Piece.Index},{name},{chunk.ChunkIdentifier},false,0,0,0,Audit failed");
                }
                finally
                {
                    chunk.IsForceLoaded = wasHeld;
                    File.WriteAllLines(report, rows);
                }
            }
            File.WriteAllLines(report, rows);
            MelonLogger.Msg("FOREST_ENCOUNTER_CHECK_COMPLETE passed=" + passed + " templates=" + catalog.Length);
        }

        static (int Blockers, int Defenders, int Shard) DomeInventory(GenerationCore core, Chunk chunk)
        {
            var hub = core.GetComponentsInChildren<SpawnerPart>(true).Select(part => part.LastSpawned)
                .FirstOrDefault(e => e != null && e.Prefab != null && NativePrefabName(e) == "Turabada Hub Dynamic");
            if (hub == null)
            {
                hub = UnityEngine.Object.FindObjectsOfType<NetworkEntity>().FirstOrDefault(e => e.Chunk == chunk && e.Prefab != null &&
                    NativePrefabName(e) == "Turabada Hub Dynamic" && Vector3.Distance(e.transform.position, core.transform.position) < 2);
            }
            if (hub == null) return (0, 0, 0);

            var folders = hub.GetComponentsInChildren<PopulationFolderBase>(true);
            var spawned = folders.Where(folder => folder.Population != null)
                .SelectMany(folder => folder.Population.SpawnedEntities.Keys)
                .Where(entity => entity != null && !entity.IsBeingDestroyed && entity.Prefab != null).Distinct();
            int blockers = 0, defenders = 0, shard = 0;
            foreach (var entity in spawned)
            {
                string prefab = NativePrefabName(entity);
                if (prefab == "Explosion Boulder") blockers++;
                else if (prefab == "Turabada Shard Core") shard++;
                else if (prefab == "Turabada" || (prefab.StartsWith("Turabada ", StringComparison.Ordinal) && prefab.EndsWith(" Variant", StringComparison.Ordinal))) defenders++;
            }
            return (blockers, defenders, shard);
        }
    }
}
#endif
