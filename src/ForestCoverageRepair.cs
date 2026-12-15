using System;
using System.Linq;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Cached nodes can contain unresolved attribute references. Preserve every valid
        // native attribute instead of losing a whole scenery row or rejecting every tree.
        static bool SafeSpawnParameters(ref SpawnParameters __instance,ForestGeneration forest,PointNormal pointNormal,SpawnData spawnData)
        {
            if(forest==null || !Modified(forest.Generator))return true;
            var special=SpecialBiomeAttributes.Instance;
            var edge=pointNormal.GetEdge(forest);
            if(edge?.A?.Attributes!=null && edge.B?.Attributes!=null)
                foreach(var attribute in edge.A.Attributes)
                    if(attribute.Key!=null && attribute.Key.IsProcedural)
                        spawnData.OverrideAttribute(attribute.Key,(attribute.Value+edge.B.Attributes.Get(attribute.Key,null))/2);
            spawnData.OverrideAttribute(special.DistanceFromBorder,Mathf.Sqrt(forest.DistanceToBorderSquared(new Vector2(pointNormal.point.x,pointNormal.point.z))));
            spawnData.OverrideAttribute(special.Elevation,pointNormal.point.y);
            spawnData.OverrideAttribute(special.Slope,1f/pointNormal.normal.y);
            spawnData.OverrideAttribute(special.DistanceFromPath,pointNormal.edgeDistance);
            __instance=new SpawnParameters {prefab=null,spawnData=spawnData,position=pointNormal.point,normal=pointNormal.normal,rotation=Quaternion.identity,scale=Vector3.one};
            return false;
        }
#if !FOREST_CLIENT
        // Split odd targets between chunks. Use a different parity from the existing
        // species cap so that a previous limit of one can actually fall to zero.
        static int DeathFernSpawnTarget(int previousTarget,int gridX,int gridZ) =>
            (previousTarget+((gridX^(gridZ>>1))&1))/2;

        static bool ReducedSpeciesHasRoom(BasicPopulation population,NetworkPrefab prefab,bool hasConfiguredLocalLimit)
        {
            bool deathFern=prefab.Hash==DeathFernHash;
            bool poisonPlant=IsForestPoisonPlant(prefab.Hash);
            if(!poisonPlant && prefab.name!="Spriggull")return true;
            int kind=Kind(population);if(kind==0)return true;
            var chunk=population.Folder.Entity.Chunk as Alta.Chunks.OverworldChunk;
            if(poisonPlant && !AmbientPoisonHasRoom(chunk,prefab.Hash))return false;
            if(poisonPlant && !deathFern)return true;
            int roundUp=chunk==null?0:((chunk.GridXIndex+chunk.GridZIndex)&1);
            int localBudget=kind==1?Math.Min(settings.EnemiesPerFolder,CrowdPolicy.EnemiesPerChunk):settings.CreaturesPerFolder;
            int regionalBudget=kind==1?Math.Min(settings.ActiveEnemyLimit,CrowdPolicy.DefaultEnemyRegionLimit):settings.ActiveCreatureLimit;
            int localLimit=(Math.Min(population.PopulationCap,localBudget)+roundUp)/2;
            int activeLimit=regionalBudget/2;
            if(deathFern) {
                localLimit=DeathFernSpawnTarget(localLimit,chunk?.GridXIndex??0,chunk?.GridZIndex??0);
                activeLimit/=2;
            }
            if(activeLimit<=0)return false;
            if(!hasConfiguredLocalLimit && (localLimit<=0 ||
                population.Folder.Entity.Children.Count(e=>e.Prefab!=null && e.Prefab.name==prefab.name)>=localLimit))return false;
            int regional=populations.Where(p=>Alive(p) && InActiveMobRegion(chunk,p.Folder.Entity.Chunk) && Ours(p))
                .Sum(p=>p.Folder.Entity.Children.Count(e=>e.Prefab!=null && e.Prefab.name==prefab.name));
            return regional<activeLimit;
        }
#endif
    }
}



