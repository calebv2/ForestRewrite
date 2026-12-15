#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using UnityEngine;
namespace ForestRewrite {
 public sealed partial class ForestRewriteMod {

  static readonly Dictionary<Chunk,float> crowdNext=new Dictionary<Chunk,float>();
  static readonly Dictionary<Chunk,float> wildlifeNext=new Dictionary<Chunk,float>();
  struct CrowdCount {
   public int Enemies,Creatures,Gotera;
   public int Count(int kind) => kind==1?Enemies:Creatures;
  }
  struct CrowdMember {public NetworkEntity Entity;public bool Enemy,Gotera;}
  static readonly Dictionary<Chunk,CrowdCount> crowdCounts=new Dictionary<Chunk,CrowdCount>();
  static readonly List<CrowdMember> crowdSnapshot=new List<CrowdMember>();
  static readonly HashSet<NetworkEntity> crowdSeen=new HashSet<NetworkEntity>();
  static readonly HashSet<NetworkEntity> oneOffCreatures=new HashSet<NetworkEntity>();
  // CrowdRoom runs synchronously on the game thread.
  static readonly int[] windowEnemies=new int[9], windowGotera=new int[9];
  static int crowdFrame=-1;
  sealed class NativeSpawnRetry { public PopulationSample Sample;public float After;public int Remaining=3; }
  static readonly Queue<NativeSpawnRetry> nativeSpawnRetries=new Queue<NativeSpawnRetry>();
  static readonly HashSet<PopulationSample> nativeSpawnPending=new HashSet<PopulationSample>();
  static float nextNativeSpawnRetry;
  static void RefreshCrowd() {
   if(crowdFrame==Time.frameCount)return;
   crowdFrame=Time.frameCount;crowdCounts.Clear();crowdSnapshot.Clear();crowdSeen.Clear();mobLimitCounts.Clear();
   foreach(var population in populations) {
    int kind=Kind(population);
    if(kind==0 || !Alive(population) || !Ours(population))continue;
    foreach(var entity in population.Folder.Entity.Children)AddCrowdMember(entity,kind);
   }
   nativeSamples.RemoveWhere(sample=>!OurNativePopulation(sample));
   foreach(var sample in nativeSamples) {
    if(!IsNativeMob(sample) || !(sample.Chunk is OverworldChunk))continue;
    int kind=NativeMobKind(sample);
    foreach(var entity in sample.SpawnedEntities.Keys)AddCrowdMember(entity,kind);
   }
   oneOffCreatures.RemoveWhere(entity=>entity==null || entity.IsBeingDestroyed || entity.Chunk==null);
   foreach(var entity in oneOffCreatures)AddCrowdMember(entity,IsForestWildlife(entity.Prefab?.name)?2:1);
  }
  static void AddCrowdMember(NetworkEntity entity,int kind) {
   if(entity==null || entity.IsBeingDestroyed || !(entity.Chunk is OverworldChunk chunk) || !chunk.IsLoaded ||
      !crowdSeen.Add(entity))return;
   bool enemy=kind==1,gotera=enemy && IsGotera(entity.Prefab);
   crowdSnapshot.Add(new CrowdMember {Entity=entity,Enemy=enemy,Gotera=gotera});
   crowdCounts.TryGetValue(entity.Chunk,out var count);
   if(enemy)count.Enemies++;
   else count.Creatures++;
   if(gotera)count.Gotera++;
   crowdCounts[entity.Chunk]=count;
   CountConfiguredMob(chunk,entity.Prefab);
  }
  static void NativeCreatureSpawned(PopulationSample sample,NetworkEntity entity) {
   TrackNativeMob(sample,entity);
   // One-off spawners deliberately omit their mobs from the saved population list.
   if(!sample.SpawnedEntities.ContainsKey(entity))oneOffCreatures.Add(entity);
   crowdFrame=-1;
  }
  static bool NeedsNativeRetry(PopulationSample sample) => sample?.Chunk is OverworldChunk chunk && chunk.IsFullyLoaded &&
   sample.IsInitialized && OurNativePopulation(sample) && sample.Parent.Entity!=null && !sample.Parent.Entity.IsBeingDestroyed &&
   NativeSpawnTarget(sample)>sample.SpawnedEntities.Count;
  static bool NativeSampleStillLoading(PopulationSample sample) => !settings.CapLandmarkMobs && sample?.Chunk is OverworldChunk chunk &&
   !chunk.IsFullyLoaded && sample.Parent?.Entity!=null && !sample.Parent.Entity.IsBeingDestroyed && OurNativePopulation(sample);
  static void QueueNativeSpawnRetry(PopulationSample sample) {
   if(!(NeedsNativeRetry(sample) || NativeSampleStillLoading(sample)) || Get<bool>(sample,"isOneOff") || !nativeSpawnPending.Add(sample))return;
   nativeSpawnRetries.Enqueue(new NativeSpawnRetry {Sample=sample,After=Time.realtimeSinceStartup+5,Remaining=settings.CapLandmarkMobs?3:40});
  }
  static void RunNativeSpawnRetry() {
   if(nativeSpawnRetries.Count==0)return;
   float now=Time.realtimeSinceStartup;
   if(now<nextNativeSpawnRetry || now<nativeSpawnRetries.Peek().After)return;
   var retry=nativeSpawnRetries.Dequeue();
   var sample=retry.Sample;
   if(!NeedsNativeRetry(sample)) {
    // The first check runs while the chunk is still loading. Wait for it instead of giving up until the 30 minute tick.
    if(NativeSampleStillLoading(sample) && --retry.Remaining>0) {retry.After=now+5;nativeSpawnRetries.Enqueue(retry);return;}
    nativeSpawnPending.Remove(sample);return;
   }
   nextNativeSpawnRetry=now+.15f;
   try {sample.CheckSpawned();}
   catch(Exception error) {retry.Remaining=1;MelonLogger.Warning("FOREST_NATIVE_SPAWN_RETRY_FAILED: "+error.Message);}
   if(--retry.Remaining>0 && NeedsNativeRetry(sample)) {
    retry.After=now+5;
    nativeSpawnRetries.Enqueue(retry);
   }else nativeSpawnPending.Remove(sample);
  }
  static bool InActiveMobRegion(Chunk origin,Chunk candidate) => origin is OverworldChunk first && candidate is OverworldChunk second &&
   CrowdPolicy.SameActiveRegion(first.GridXIndex,first.GridZIndex,second.GridXIndex,second.GridZIndex);

  static bool CrowdRoom(Chunk chunk,int kind,bool gotera) =>
   CrowdRoomWithGoteraLimit(chunk,kind,gotera,CrowdPolicy.GoteraPerChunk);

  static bool CrowdRoomWithGoteraLimit(Chunk chunk,int kind,bool gotera,int localGoteraLimit) {
   if(!(chunk is OverworldChunk origin))return false;
   RefreshCrowd();
   crowdCounts.TryGetValue(chunk,out var local);
   int chunkLimit=ForestMobChunkLimit(kind);
   int regionalLimit=kind==1?settings.ActiveEnemyLimit:settings.ActiveCreatureLimit;
   if(local.Count(kind)>=chunkLimit || regionalLimit<=0)return false;
   var limits=mobLimitPlan.Crowd;
   bool checkOverlaps=kind==1 && limits!=null;
   if(checkOverlaps) {
    Array.Clear(windowEnemies,0,windowEnemies.Length);
    Array.Clear(windowGotera,0,windowGotera.Length);
   }
   int nearbyCount=0,nearbyGotera=0,regionalCount=0;
   foreach(var pair in crowdCounts) {
    if(!InActiveMobRegion(origin,pair.Key))continue;
    var populated=(OverworldChunk)pair.Key;
    int count=pair.Value.Count(kind);
    // Old saves can carry overflow. Keep the full local crowd counts, while
    // limiting how much one legacy chunk can spend of the surrounding region.
    regionalCount+=Math.Min(count,chunkLimit);
    if(regionalCount>=regionalLimit)return false;
    if(checkOverlaps) {
     int dx=populated.GridXIndex-origin.GridXIndex;
     int dz=populated.GridZIndex-origin.GridZIndex;
     // A spawn uses a slot in every 3×3 window that includes its chunk.
     for(int x=Math.Max(-1,dx-1);x<=Math.Min(1,dx+1);x++)
     for(int z=Math.Max(-1,dz-1);z<=Math.Min(1,dz+1);z++) {
      int window=(x+1)*3+z+1;
      if((windowEnemies[window]+=count)>=limits.EnemyNeighborhood ||
         (gotera && (windowGotera[window]+=pair.Value.Gotera)>=limits.GoteraNeighborhood))return false;
     }
    }
    else if(CrowdPolicy.Neighbor(origin.GridXIndex,origin.GridZIndex,populated.GridXIndex,populated.GridZIndex)) {
     nearbyCount+=count;
     nearbyGotera+=pair.Value.Gotera;
    }
   }
   return CrowdPolicy.HasRoomWithGoteraLimit(kind,local.Count(kind),nearbyCount,chunkLimit,local.Gotera,nearbyGotera,gotera,localGoteraLimit,
    limits?.EnemyNeighborhood??CrowdPolicy.EnemiesPerNeighborhood,limits?.GoteraNeighborhood??CrowdPolicy.GoteraPerNeighborhood);
  }
  static int ForestMobChunkLimit(int kind) => kind==1 ? settings.EnemiesPerFolder : settings.CreaturesPerFolder;

  static bool CrowdReady(Chunk chunk,int kind) {
   if(chunk==null || !chunk.IsFullyLoaded || !ForestMobRespawnReady(chunk,kind))return false;
   var deadlines=kind==1?crowdNext:wildlifeNext;
   if(!deadlines.TryGetValue(chunk,out var next)) {
    int stagger=chunk is OverworldChunk c?Math.Abs((c.GridXIndex*31+c.GridZIndex*17)%8):0;
    deadlines[chunk]=Time.realtimeSinceStartup+.6f+.2f*stagger;return false;
   }
   return Time.realtimeSinceStartup>=next;
  }
  static bool CreatureSpawnSpace(Vector3 position,bool gotera,bool ambientEnemy,NetworkEntity moving=null,int kind=0) =>
   CreatureSpawnSpaceWithSpacing(position,gotera,ambientEnemy,CrowdPolicy.GoteraSpacingMeters,moving,kind);
  static bool CreatureSpawnSpaceWithSpacing(Vector3 position,bool gotera,bool ambientEnemy,float goteraSpacing,NetworkEntity moving=null,int kind=0) {
   RefreshCrowd();
   foreach(var member in crowdSnapshot) {
    var entity=member.Entity;
    if(entity==null || entity==moving || entity.IsBeingDestroyed)continue;
    var delta=entity.transform.position-position;
    bool goteraPair=gotera || member.Gotera;
    if(CrowdPolicy.OccupiesSpawnPoint(delta.x,delta.y,delta.z,goteraPair) ||
      (kind==2 && !member.Enemy && Mathf.Abs(delta.y)<5 && delta.x*delta.x+delta.z*delta.z<81))return false;
    if(!ambientEnemy || !member.Enemy)continue;
    if(gotera && entity.Prefab!=null && IsForestPoisonPlant(entity.Prefab.Hash)) {
     if(delta.x*delta.x+delta.z*delta.z<64 && Mathf.Abs(delta.y)<5)return false;
    } else if(CrowdPolicy.TooClose(delta.x,delta.z,gotera && member.Gotera,goteraSpacing))return false;
   }
   return true;
  }
  static void CrowdSpent(Chunk chunk,int kind) {
   var deadlines=kind==1?crowdNext:wildlifeNext;
   deadlines[chunk]=Time.realtimeSinceStartup+(kind==1?6:10);
   crowdFrame=-1;
  }
  static async Task PrewarmScenery(ForestGenerator owner,ForestGeneration generation,OverworldChunk[] chunks) {
   string marker=System.IO.Path.Combine(directory,"PrewarmScenery.once");if(!File.Exists(marker))return;
   File.WriteAllText(marker+".running",DateTime.UtcNow.ToString("O"));File.Delete(marker);
   MelonLogger.Msg("FOREST_REWRITE_PREWARM_START chunks="+chunks.Length+" sceneryOnly=true");
   int count=0;
   try {
    foreach(var chunk in chunks) {
     await BuildChunk(owner,chunk,generation);count++;
     if(count%25==0)MelonLogger.Msg("FOREST_REWRITE_PREWARM_PROGRESS "+count+"/"+chunks.Length);
     await Task.Delay(20);
    }
    File.Delete(marker+".running");MelonLogger.Msg("FOREST_REWRITE_PREWARM_COMPLETE chunks="+count);
    await PublishJoinCacheReadiness(owner);
   }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_PREWARM_FAILED completed="+count+" "+e);}
  }
 }
}
#endif


