#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        static readonly Dictionary<string,PopulationSetup> resourceSetups=new Dictionary<string,PopulationSetup>();
        static readonly HashSet<Chunk> addingResources=new HashSet<Chunk>();
        static bool IsForestMining(PopulationSetup setup) => setup?.name == "Mining Boulders Setup";

        static int ResourceCap(PopulationSetup setup, Chunk chunk = null)
        {
            if(setup==null)return 0;
            switch(setup.name)
            {
                case "Fruit Tree Setup": return 4;
                case "Buried Vegetables Setup": return 8;
                case "Mining Boulders Setup":
                    return chunk is OverworldChunk location && ((location.GridXIndex + location.GridZIndex) & 1) != 0 ? 0 : 1;
                default: return 0;
            }
        }
        static bool IsResource(PopulationSetup setup){return ResourceCap(setup)>0;}
        static void PrepareResources()
        {
            foreach(var path in new[]{"woodcut trees/Fruit Tree Setup","buried vegetables/Buried Vegetables Setup","mining boulders/Mining Boulders Setup"}) {
                var setup=Resources.Load<PopulationSetup>("populationsetup/"+path);
                if(setup==null)throw new InvalidDataException("Missing native resource setup "+path);
                setup.SpawnModifiers.Initialize();resourceSetups[setup.name]=setup;
            }
        }
        static void LoadedResourcesPostfix(Chunk chunk)
        {
            if(!ready||sceneryWorkerMode || !NetworkSceneManager.IsServer||!(chunk is OverworldChunk location)||!chunk.IsLoaded||!states.Keys.Any(f=>Overlaps(f,location))||!addingResources.Add(chunk))return;
            try {
                foreach(var setup in resourceSetups.Values) {
                    int cap=ResourceCap(setup, chunk);
                    if(cap==0)continue;
                    if(UnityEngine.Object.FindObjectsOfType<BasicPopulationFolder>().Any(f=>f.Entity?.Chunk==chunk&&f.Definition==setup))continue;
                    if(UnityEngine.Object.FindObjectsOfType<PopulationPath>().Any(f=>f.Entity?.Chunk==chunk&&f.Definition==setup&&f.Edge!=null))continue;
                    float area=location.Bounds.size.x*location.Bounds.size.z;
                    float density=(cap+0.01f)/(area*setup.SpawnRate.MapPopulationPerSquareMeter);
                    SpawnHelper.Spawn(forestPopulationPrefab,SpawnData.Default,location,(NetworkEntity entity)=>{entity.GetComponent<BasicPopulationFolder>().Setup(setup,area,density,true);entity.transform.position=location.transform.position;});
                    MelonLogger.Msg("FOREST_REWRITE_RESOURCES chunk="+chunk.ChunkIdentifier+" setup="+setup.name+" cap="+cap);
                }
            }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_RESOURCES_FAILED: "+e);}
            finally{addingResources.Remove(chunk);}
        }
        static bool ResourcePopulation(BasicPopulation population,TimeSpan elapsed)
        {
            if(IsForestMining(population.Definition))
                return LimitForestMining(population,elapsed);
            int cap=Math.Max(ResourceCap(population.Definition),Math.Max(population.VisiblePopulation,population.PopulationCap));
            if(cap!=population.PopulationCap) {
                population.TotalPopulation=Math.Min(cap,population.TotalPopulation+cap-population.PopulationCap);
                Field(typeof(BasicPopulation),"<PopulationCap>k__BackingField").SetValue(population,cap);
            }
            population.TotalPopulation=Math.Min(cap,Math.Max(population.VisiblePopulation,population.TotalPopulation+population.Definition.SpawnRate.EvaluateGrowth(population,elapsed)));
            double now=Time.realtimeSinceStartup;if(nextSpawn.TryGetValue(population,out var next)&&now<next)return false;
            nextSpawn[population]=now+settings.MinimumSpawnIntervalSeconds;
            QueueAmbientSpawns(population,Math.Min(3,population.TotalPopulation-population.VisiblePopulation));
            return false;
        }

        static bool LimitForestMining(BasicPopulation population, TimeSpan elapsed)
        {
            var chunk=population.Folder.Entity.Chunk;
            int cap=ResourceCap(population.Definition,chunk);
            if(population.PopulationCap!=cap)
                Field(typeof(BasicPopulation),"<PopulationCap>k__BackingField").SetValue(population,cap);
            if(cap==0)
            {
                population.TotalPopulation=0;
                return false;
            }
            int growth=elapsed>TimeSpan.Zero ? population.Definition.SpawnRate.EvaluateGrowth(population,elapsed) : 0;
            population.TotalPopulation=(int)Math.Max(0,Math.Min(cap,(long)population.TotalPopulation+growth));
            if(population.TotalPopulation<=population.VisiblePopulation || !ForestResourceHasRoom(population))return false;
            double now=Time.realtimeSinceStartup;
            if(nextSpawn.TryGetValue(population,out var next) && now<next)return false;
            nextSpawn[population]=now+settings.MinimumSpawnIntervalSeconds;
            QueueAmbientSpawns(population,1);
            return false;
        }

        static bool ForestResourceHasRoom(BasicPopulation population)
        {
            if(population==null)return true;
            var setup=population.Definition;
            bool woodcut=IsWoodcut(setup);
            if(woodcut)return WoodcutHasRoom(population.Folder,WoodcutCapacity(population.Folder));
            if(!IsForestMining(setup))return true;
            var chunk=population.Folder.Entity.Chunk;
            int cap=ResourceCap(setup,chunk);
            if(cap<=0)return false;
            int visible=populations.Where(Alive).Where(other=>other.Folder.Entity.Chunk==chunk &&
                IsForestMining(other.Definition)).Sum(other=>other.VisiblePopulation);
            return visible<cap;
        }
        static NetworkPrefab ResourceVariant(IPopulationFolder folder,NetworkPrefab original)
        {
            if(!(folder is BasicPopulationFolder)||!(folder.Entity.Chunk is OverworldChunk chunk)||!IsResource(folder.Definition))return original;
            // Seeded patches supplement the native fruit mix with two harvestable berry plants.
            if(folder.Definition.name=="Fruit Tree Setup" && ((chunk.GridXIndex*31+chunk.GridZIndex)&3)==0 && folder.Population.VisiblePopulation<2)
                return Resources.Load<GameObject>("network prefabs/environment/fruit trees/Blueberry Tree")?.GetComponent<NetworkPrefab>()??original;
            return original;
        }
        static readonly HashSet<Chunk> deepResourceLoads=new HashSet<Chunk>();
        static void DeepResourcesLoaded(Chunk chunk)
        {
            var layer=chunk.GetComponent<ICaveLayer>();
            if(!ready||!NetworkSceneManager.IsServer||!OurCave(layer)||CaveDepth(layer.LayerIdentifier)!=9||!deepResourceLoads.Add(chunk))return;
            _ = AddDeepResources(chunk,layer.LayerIdentifier);
        }
        static async System.Threading.Tasks.Task AddDeepResources(Chunk chunk,int id)
        {
            HoldCave(chunk);
            try {
                chunk.IsForceLoaded=true;
                for(int i=0;i<120&&(!caveFloors.TryGetValue(id,out var f)||!f.Ready);i++)await System.Threading.Tasks.Task.Delay(500);
                var floor=caveFloors[id];if(!floor.Ready)throw new InvalidOperationException("Deep resource floor unavailable");
                var generator=floor.Streamer.Generator;var completed=new List<string>();
                var names=new[]{"Iron Boulder","Iron Boulder","Silver Boulder","Silver Boulder","Gold Boulder","Mythril Boulder"};
                var random=new System.Random(id^690061);var placed=new List<Vector3>();
                for(int slot=0;slot<names.Length;slot++) {
                    string key="cavern069|"+id+"|rich-ore|"+slot;if(migratedEncounters.Contains(key))continue;
                    var prefab=Resources.Load<GameObject>("network prefabs/environment/ore boulders/"+names[slot])?.GetComponent<NetworkPrefab>();
                    if(prefab==null)throw new InvalidDataException("Missing ore prefab "+names[slot]);
                    for(int attempt=0;attempt<100;attempt++) {
                        float angle=(float)random.NextDouble()*Mathf.PI*2,radius=8+(float)random.NextDouble()*38;
                        var origin=new Vector3(floor.Arrival.x+Mathf.Cos(angle)*radius,floor.Streamer.transform.position.y-2,floor.Arrival.z+Mathf.Sin(angle)*radius);
                        var candidates=Physics.RaycastAll(origin,Vector3.down,18,~0,QueryTriggerInteraction.Ignore).Where(h=>h.normal.y>0.85f&&h.collider.transform.IsChildOf(generator.transform)).OrderByDescending(h=>h.point.y).ToArray();
                        if(candidates.Length==0)continue;var point=candidates[0].point;
                        if(placed.Any(p=>Vector3.Distance(p,point)<5)||Physics.CheckSphere(point+Vector3.up*1.7f,1.2f,~0,QueryTriggerInteraction.Ignore))continue;
                        var entity=SpawnHelper.Spawn(prefab,generator.SpawnData,chunk,point,Quaternion.Euler(0,(float)random.NextDouble()*360,0));
                        if(entity!=null){placed.Add(point);completed.Add(key);break;}
                    }
                }
                if(completed.Count>0) {
                    await chunk.Save();foreach(var key in completed)migratedEncounters.Add(key);
                    string temporary=encounterJournal+".tmp";File.WriteAllLines(temporary,migratedEncounters.OrderBy(k=>k));
                    if(File.Exists(encounterJournal))File.Replace(temporary,encounterJournal,null);else File.Move(temporary,encounterJournal);
                    MelonLogger.Msg("FOREST_REWRITE_DEEP_RESOURCES cave="+(CaveNumber(id)+1)+" floor=10 added="+completed.Count+" nativeOre=true saved=true");
                }
            }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_DEEP_RESOURCES_FAILED: "+e);}
            finally{ReleaseCave(chunk);if(!heldCaveLoads.ContainsKey(chunk))chunk.IsForceLoaded=false;deepResourceLoads.Remove(chunk);}
        }
    }
}
#endif
