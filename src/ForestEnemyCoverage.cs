#if !FOREST_CLIENT
using System;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using UnityEngine;
namespace ForestRewrite {
    public sealed partial class ForestRewriteMod {
        static PopulationSetup forestEnemySetup, forestWildlifeSetup;
        static readonly PipelineFlattenDistribution flattenAmbientEnemies=new PipelineFlattenDistribution();

        static void PrepareAmbientPopulations() {
            forestEnemySetup=LoadAmbientSetup("Forest Biome Enemy Setup");
            forestWildlifeSetup=LoadAmbientSetup("Forest Biome Creature Setup");
        }

        static PopulationSetup LoadAmbientSetup(string name) {
            var setup=Resources.Load<PopulationSetup>("populationsetup/buried vegetables/"+name);
            setup?.SpawnModifiers.Initialize();
            return setup;
        }

        static void LoadedEnemiesPostfix(Chunk chunk) {
            if(!ready || sceneryWorkerMode || !NetworkSceneManager.IsServer || !(chunk is OverworldChunk location) || !chunk.IsLoaded || !states.Keys.Any(f=>Overlaps(f,location)))return;
            try { EnsureForestNavigation(location); } catch(Exception e) { MelonLogger.Error("FOREST_NAV_FLOOR_FAILED: "+e); }
            try {
                foreach(var name in new[]{"Forest Biome Enemy Setup","Forest Biome Creature Setup"}) {
                    int cap=name=="Forest Biome Enemy Setup"?settings.EnemiesPerFolder:settings.CreaturesPerFolder;
                    if(cap<=0)continue;
                    if(ChunkHasPopulationFolder(chunk,d=>d?.name==name,true))continue;
                    var setup=name=="Forest Biome Enemy Setup"?forestEnemySetup:forestWildlifeSetup;
                    if(setup==null || forestPopulationPrefab==null)throw new InvalidOperationException("Missing native population resource: "+name);
                    if(!ClaimFolderRequest(chunk,setup))continue;
                    float area=location.Bounds.size.x*location.Bounds.size.z;
                    float rate=setup.SpawnRate.MapPopulationPerSquareMeter;
                    if(area<=0 || rate<=0)throw new InvalidOperationException("Invalid population density: "+name);
                    float density=(cap+0.01f)/(area*rate);
                    var entity=SpawnHelper.Spawn(forestPopulationPrefab,SpawnData.Default,location,(NetworkEntity beforeChunk)=>{
                        beforeChunk.GetComponent<BasicPopulationFolder>().Setup(setup,area,density,true);
                        beforeChunk.transform.position=location.transform.position;
                    });
                    InvalidateSceneScans();
                    if(entity!=null)MelonLogger.Msg("FOREST_REWRITE_POPULATION_COVERAGE chunk="+chunk.ChunkIdentifier+" setup="+name+" baseCap="+cap);
                }
            }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_POPULATION_COVERAGE_FAILED: "+e);}
        }

        static NetworkPrefab ResolveAmbientEnemyPrefab(SpawnParameters parameters) {
            // The stock Birch setter returns its native Distribution directly. Resolve
            // it with the same pipeline that the other ambient enemy sets use.
            return flattenAmbientEnemies.Process(parameters.prefab,populationRandom.NextDouble,parameters.spawnData) as NetworkPrefab;
        }
    }
}
#endif
