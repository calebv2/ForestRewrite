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
        static readonly Dictionary<ForestGenerator,ForestBiome[]> regionBiomes=new Dictionary<ForestGenerator,ForestBiome[]>();
#if !FOREST_CLIENT
        static PopulationSetup woodcutSetup;
        static NetworkPrefab forestPopulationPrefab;
        static readonly HashSet<Chunk> creatingTrees=new HashSet<Chunk>();
        static readonly Dictionary<string,int> spawnedTreePrefabs=new Dictionary<string,int>();
        static void RecordTreeSpawn(string prefab)
        {
            if(!spawnedTreePrefabs.ContainsKey(prefab)){spawnedTreePrefabs[prefab]=0;MelonLogger.Msg("FOREST_REWRITE_TREE_SPECIES nativePrefab="+prefab);}
            spawnedTreePrefabs[prefab]++;
        }
        static async Task AuditTreePopulations(ForestGenerator owner,ForestGeneration generation,bool fresh)
        {
            foreach(string biome in new[]{"Redwood Biome","Birch Woods Biome","Ash Woods Biome","Walnut Woods Biome","Thick Woods Biome"}) {
                var matching=generation.BiomeSphereManager.Spheres.Where(s=>s.Biome.name==biome && PrimaryBiome(generation.BiomeSphereManager,s.Origin)?.Biome.name==biome).ToArray();
                var sphere=matching.Skip(fresh?1:0).FirstOrDefault()??matching.FirstOrDefault();if(sphere==null)continue;
                var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().FirstOrDefault(c=>c.Bounds.Contains(sphere.Origin));if(chunk==null)continue;
                bool previous=chunk.IsForceLoaded;
                try {
                    var loading=chunk.ForceLoad();
                    if(await Task.WhenAny(loading,Task.Delay(30000))!=loading)throw new TimeoutException("Tree audit chunk loading: "+chunk.ChunkIdentifier);
                    await loading;await Task.Delay(15000);
                    var folders=UnityEngine.Object.FindObjectsOfType<BasicPopulationFolder>().Where(f=>f.Entity!=null && f.Entity.Chunk==chunk && IsWoodcut(f.Definition)).ToArray();
                    WriteNativeContentAudit("resource-audit-"+biome+".csv",chunk);
                    var children=folders.SelectMany(f=>f.Entity.Children).ToArray();
                    int woodcutTrees=children.SelectMany(e=>e.Children).Count(e=>e.GetComponent<Alta.Woodcutting.WoodcutTree>()!=null)+children.Count(e=>e.GetComponent<Alta.Woodcutting.WoodcutTree>()!=null);
                    MelonLogger.Msg("FOREST_REWRITE_TREE_AUDIT biome="+biome+" chunk="+chunk.ChunkIdentifier+" folders="+folders.Length+" visible="+folders.Sum(f=>f.Population.VisiblePopulation)+" capacity="+folders.Sum(f=>f.Population.PopulationCap)+" total="+folders.Sum(f=>f.Population.TotalPopulation)+" woodcutTreeEntities="+woodcutTrees);
                }finally{chunk.IsForceLoaded=previous;}
            }
            File.WriteAllLines(System.IO.Path.Combine(directory,"tree-spawn-audit.csv"),new[]{"nativePrefab,spawnedThisSession"}.Concat(spawnedTreePrefabs.OrderBy(p=>p.Key).Select(p=>p.Key+","+p.Value)));
            MelonLogger.Msg("FOREST_REWRITE_TREE_AUDIT_COMPLETE nativePrefabVariants="+spawnedTreePrefabs.Count);
        }
        static bool IsWoodcut(PopulationSetup definition) {return definition!=null && definition.name=="Woodcut Trees Setup";}
#endif

        static void PrepareBiomesAndTrees(ForestGenerator forest)
        {
            // Resolve Unity resources on the main thread before the threaded node modifiers run.
            var names=new[]{"Redwood Biome","Birch Woods Biome","Ash Woods Biome","Walnut Woods Biome","Thick Woods Biome","Open Woods Biome","Deadwood Biome","Bramble Woods Biome","Standard Woods Biome Folder"};
            var loaded=Resources.LoadAll<ForestBiome>("forestbiome");
            regionBiomes[forest]=names.Select(name=>loaded.Single(b=>b.name==name)).ToArray();
#if !FOREST_CLIENT
            woodcutSetup=Resources.Load<PopulationSetup>("populationsetup/woodcut trees/Woodcut Trees Setup");
            forestPopulationPrefab=Resources.Load<GameObject>("network prefabs/Forest Population")?.GetComponent<NetworkPrefab>();
            if(woodcutSetup==null || forestPopulationPrefab==null)throw new InvalidDataException("Native woodcutting population resources missing.");
            woodcutSetup.SpawnModifiers.Initialize();PrepareGroveTreeTypes();PrepareResources();PrepareAmbientPopulations();
#endif
        }

        static bool BiomeRegionsPrefix(ForestGeneration forest)
        {
            if(!Modified(forest.Generator))return true;
            var palette=regionBiomes[forest.Generator];
            var terrain=For(forest.Generator).Terrain;float size=settings.BiomeRegionSize;
            // Progression starts at the native forest entrance nodes. Birch and Standard (Oak)
            // occupy the outer early ring, Walnut/Redwood transition inward, and Ash is deepest.
            // Open/deadwood/bramble patches remain occasional scenery breaks, not a quarter of
            // the expanded map. Larger biome spheres overlap so transitions do not leave gaps.
            var allNodes=forest.Nodes.ToArray();
            var starts=allNodes.Take(Math.Min(forest.Entrances.Count,allNodes.Length)).Select(n=>n.Position).ToArray();
            if(starts.Length==0)starts=new[]{allNodes.OrderBy(n=>n.Position.sqrMagnitude).First().Position};
            var routeDepths=RouteDepths(forest);float maxDistance=Math.Max(1,routeDepths.Values.Max());
            var random=new System.Random(unchecked((int)forest.Seed+23689));
            var groups=allNodes.Skip(Math.Min(forest.Entrances.Count,allNodes.Length))
                .GroupBy(n=>new Vector2Int((int)Math.Floor((n.Position.x-terrain.Offset.x)/size),(int)Math.Floor((n.Position.y-terrain.Offset.z)/size)))
                .OrderBy(g=>g.Key.x).ThenBy(g=>g.Key.y);
            foreach(var group in groups) {
                var target=new Vector2(terrain.Offset.x+(group.Key.x+0.3f+(float)random.NextDouble()*0.4f)*size,terrain.Offset.z+(group.Key.y+0.3f+(float)random.NextDouble()*0.4f)*size);
                var anchor=group.OrderBy(n=>(n.Position-target).sqrMagnitude).First();
                float progress=maxDistance>0?routeDepths[anchor]/maxDistance:0;
                int roll=random.Next(100),biomeIndex;
                if(roll<4)biomeIndex=6;                         // rare Deadwood, 4%
                else if(roll<13)biomeIndex=5;                   // Open Woods, 9%
                else if(roll<18)biomeIndex=7;                   // Bramble, 5%
                else if(progress<0.34f)biomeIndex=new[]{1,1,1,8,8,8}[random.Next(6)]; // easy: Birch/Standard only
                else if(progress<0.68f)biomeIndex=new[]{1,8,3,0,0,0,4,4}[random.Next(8)]; // transition: redwoods prominent
                else biomeIndex=new[]{3,0,0,0,2,2,2,4}[random.Next(8)]; // deep: redwoods and hardest Ash
                var biome=palette[biomeIndex];
                forest.BiomeSphereManager.Register(new BiomeSphere(random.Next(),anchor.Position3d,size*1.2f,1f,biome));
            }
            MelonLogger.Msg("FOREST_REWRITE_BIOME_PROGRESSION startNodes="+starts.Length+" maxDepth="+maxDistance.ToString("F0")+"m; easy<34%, transition<68%, hardwood deep; sparse scenic clearings");
            return false;
        }

        static float DistanceToStarts(Vector2 position,Vector2[] starts)
        {
            float closest=float.MaxValue;
            foreach(var start in starts)closest=Math.Min(closest,(position-start).magnitude);
            return closest;
        }

        static void ReportBiomes(ForestGeneration forest)
        {
            var invariant=System.Globalization.CultureInfo.InvariantCulture;
            var rows=new List<string>{"biome,x,y,z,radius"};
            foreach(var sphere in forest.BiomeSphereManager.Spheres)rows.Add(string.Join(",",new[]{sphere.Biome.name,sphere.Origin.x.ToString(invariant),sphere.Origin.y.ToString(invariant),sphere.Origin.z.ToString(invariant),sphere.Radius.ToString(invariant)}));
            File.WriteAllLines(System.IO.Path.Combine(directory,"biome-regions.csv"),rows);
            var counts=new Dictionary<string,int>();var random=new System.Random(4561);
            foreach(var node in forest.Nodes) {
                var biome=forest.BiomeSphereManager.GetBiome(forest.SimplexNoise,random,node.Position3d,out var score)?.Biome;
                string name=biome==null?"none":biome.name;counts[name]=counts.TryGetValue(name,out int count)?count+1:1;
            }
            File.WriteAllLines(System.IO.Path.Combine(directory,"biome-coverage.csv"),new[]{"biome,nodeSamples"}.Concat(counts.OrderBy(p=>p.Key).Select(p=>p.Key+","+p.Value)));
            MelonLogger.Msg("FOREST_REWRITE_BIOMES "+string.Join("; ",counts.OrderBy(p=>p.Key).Select(p=>p.Key+"="+p.Value)));
        }

#if !FOREST_CLIENT
        static void LoadedTreesPostfix(Chunk chunk)
        {
            if(!ready || sceneryWorkerMode || !NetworkSceneManager.IsServer || !(chunk is OverworldChunk location) || !chunk.IsLoaded || !creatingTrees.Add(chunk))return;
            try {
                var forest=WoodcutForest(location);if(forest==null)return;
                bool planned=TryTreeGrove(forest,location,out var grove);
                // Check this chunk after its saved entities are restored. Existing native path
                // populations and saved stands remain the owners of their trees.
                var folders=WoodcutFolders(location).ToArray();
                RepairSavedWoodcutStands(forest,location,folders);
                RepairSavedSurfacePopulations(forest,location);
                if(!planned || folders.Any(folder => !(folder is PopulationPath path) || path.Edge!=null))return;
                float area=location.Bounds.size.x*location.Bounds.size.z;
                float density=(grove.Capacity+0.01f)/(area*woodcutSetup.SpawnRate.MapPopulationPerSquareMeter);
                var entity=SpawnHelper.Spawn(forestPopulationPrefab,SpawnData.Default,location,(NetworkEntity beforeChunk)=>{
                    beforeChunk.GetComponent<BasicPopulationFolder>().Setup(woodcutSetup,area,density,true);
                    beforeChunk.transform.position=location.transform.position;
                });
                if(entity!=null)MelonLogger.Msg("FOREST_REWRITE_TREES chunk="+chunk.ChunkIdentifier+" nativeWoodcutPopulationAdded cap="+grove.Capacity);
            }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_TREES_FAILED: "+e);}
            finally{creatingTrees.Remove(chunk);}
        }

        static bool TreePointPrefix(ForestPopulationArea __instance,ref PointNormal? __result)
        {
            var folder=__instance.GetComponent<BasicPopulationFolder>();
            if(!ready || folder==null || !(IsWoodcut(folder.Definition)||IsResource(folder.Definition)||Kind(folder.Population)!=0) || !(__instance.Entity?.Chunk is OverworldChunk chunk))return true;
            var forest=states.Keys.FirstOrDefault(f=>Overlaps(f,chunk));if(forest==null)return true;
            __result=null;var state=For(forest);var bounds=chunk.Bounds;
            if(IsWoodcut(folder.Definition))return false;
            for(int attempt=0;attempt<8;attempt++) {
                float x=Mathf.Lerp(bounds.min.x,bounds.max.x,(float)populationRandom.NextDouble());
                float z=Mathf.Lerp(bounds.min.z,bounds.max.z,(float)populationRandom.NextDouble());
                if(!state.Mask.Allows(x,z,settings.EdgeInset+8))continue;
                if(ExplorationClearing(forest,new Vector3(x,0,z),5))continue;
                if(forest.RiverGenerator!=null && forest.RiverGenerator.Distance(new Vector2(x,z),true)<5)continue;
                float height=state.Terrain.GetHeightAndNormalAtPosition(x,z,out var normal);
                if(normal.y<0.75f)continue;
                var point=new Vector3(x,height,z);
                __result=new PointNormal(point,normal);break;
            }
            return false;
        }

        static bool TreePopulation(BasicPopulation population,TimeSpan elapsed)
        {
            // Native folder saves omit area/density, so the prefab's capacity (often 1)
            // replaces the configured capacity on reload. Restore it before native growth.
            int cap=WoodcutCapacity(population.Folder);
            int occupied=cap>0 ? ActiveWoodcutStands(population.Folder) : 0;
            if(population.PopulationCap!=cap) {
                int old=population.PopulationCap;
                Field(typeof(BasicPopulation),"<PopulationCap>k__BackingField").SetValue(population,cap);
                // Replace the capacity lost on reload, not existing tree entities. TreeSpawner
                // retains each harvested tree's own saved respawn timer.
                population.TotalPopulation=Math.Max(occupied,
                    Math.Min(cap,population.TotalPopulation+Math.Max(0,cap-old)));
                MelonLogger.Msg("FOREST_REWRITE_TREE_CAPACITY_REPAIRED chunk="+population.Folder.Entity.Chunk.ChunkIdentifier+" old="+old+" cap="+cap);
            }
            if(cap==0)
            {
                population.TotalPopulation=0;
                return false;
            }
            int growth=elapsed>TimeSpan.Zero ? population.Definition.SpawnRate.EvaluateGrowth(population,elapsed) : 0;
            population.TotalPopulation=(int)Math.Max(0,Math.Min(cap,(long)population.TotalPopulation+growth));
            if(population.TotalPopulation<=occupied || !WoodcutHasRoom(population.Folder,cap))return false;
            double now=Time.realtimeSinceStartup;
            if(nextSpawn.TryGetValue(population,out var next)&&now<next)return false;
            nextSpawn[population]=now+settings.MinimumSpawnIntervalSeconds;
            int attempts=Math.Min(settings.SpawnAttemptsPerTick,population.TotalPopulation-occupied);
            QueueAmbientSpawns(population,attempts);
            return false;
        }

        static bool ForestTreeRegrowth(Alta.Woodcutting.TreeSpawner __instance)
        {
            if(!ready || sceneryWorkerMode || !NetworkSceneManager.IsServer ||
                !(__instance.Entity?.Chunk is OverworldChunk chunk) ||
                !(__instance.Entity.ChunkingParent?.GetComponent<IPopulationFolder>() is IPopulationFolder folder) ||
                !Alive(folder.Population) || !IsWoodcut(folder.Definition) || !Ours(folder.Population))
                return true;

            var position=__instance.transform.position;
            var owner=WoodcutForest(chunk);
            if(owner==null || !For(owner).Mask.Contains(position.x,position.z))return true;

            bool allowed=CanRefillWoodcutStand(owner,chunk,folder,position);
            int cap=allowed ? WoodcutCapacity(folder) : 0;
            if(cap>0 && ForestLivingTrees(chunk,cap)<cap &&
                TrySurfacePopulationGround(owner, chunk, folder.Definition, ref position, __instance.Entity))
            {
                if (Mathf.Abs(position.y - __instance.transform.position.y) > .08f) MoveWoodcutStand(__instance.Entity, position);
                return true;
            }

            // Existing standing trees and logs stay in the save. Empty stands retry
            // through the native timer once there is room for another living tree.
            var entry=Get<Alta.Timing.Timeline.IEntry>(__instance,"waitToRespawn");
            Alta.Timing.Timeline.Cancel(ref entry);
            Set(__instance,"waitToRespawn",entry);
            if(cap>0)Call(__instance,"StartWait");
            return false;
        }

#endif
    }
}
