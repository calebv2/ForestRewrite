using System;
using System.Collections.Generic;
using System.IO;
using Path = System.IO.Path;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Static;
using MelonLoader;
using Newtonsoft.Json;
using UnityEngine;

namespace ForestRewrite {
 public sealed partial class ForestRewriteMod {
  sealed class BakedConfig { public bool Enabled {get;set;} public int AllowedSeed {get;set;} public int AllowedServerId {get;set;} public string BundleDirectory {get;set;} }
  sealed class BakedItem { public string chunk {get;set;} public string asset {get;set;} public string bundle {get;set;} }
  sealed class BakedIndex { public int format {get;set;} public BakedItem[] chunks {get;set;} public string ground {get;set;} }
  sealed class BakedTrial {
   public string Directory; public Dictionary<string,BakedItem> Items;
   public readonly Dictionary<string,AssetBundle> Bundles=new Dictionary<string,AssetBundle>();
   public readonly Dictionary<LocationChunk,GameObject> Instances=new Dictionary<LocationChunk,GameObject>();
   public readonly SemaphoreSlim Gate=new SemaphoreSlim(1,1);
   public TerrainData Native; public bool[,] OriginalHoles; public float[,] OriginalHeights; public GameObject Ground; public bool Closed;
   public Terrain NativeRenderer; public TerrainData OriginalVisual,GroundData; public TerrainData MaskedVisual=null;
  }
  static readonly Dictionary<ForestGenerator,BakedTrial> bakedTrials=new Dictionary<ForestGenerator,BakedTrial>();
  static async Task<T> ReadFrozenCache<T>(string path,T target) where T:ICacheable {
   using(var format=new CacheFileFormat()) {
    using(var stream=File.OpenRead(path))format.ReadFrom(new FileInfo(path),stream);
    return await format.ReadAsAsync(target);
   }
  }
  static async Task<ForestGeneration> ReadBakedMetadata(ForestGenerator forest) {
   var trial=bakedTrials[forest];
   var result=await ReadFrozenCache(Path.Combine(trial.Directory,"forest-nodes.cache"),new ForestGeneration {Generator=forest});
   result.Generator=forest;
   if(result.Nodes.Count==0||result.Edges.Count==0||result.Seed!=(uint)Get<int>(forest,"seed"))throw new InvalidDataException("Premade forest metadata is empty or has the wrong seed");
   var river=await ReadFrozenCache(Path.Combine(trial.Directory,"river-nodes.cache"),new RiverGeneration(result));
   Set(forest.RiverGenerator,"calculateTask",Task.FromResult(river));
   MelonLogger.Msg("FOREST_FROZEN_METADATA_LOADED nodes="+result.NodeCount+"; no procedural regeneration");
   return result;
  }
  static AssetBundle TrialBundle(BakedTrial trial,string name) {
   if(trial.Bundles.TryGetValue(name,out var bundle))return bundle;
   bundle=AssetBundle.LoadFromFile(Path.Combine(trial.Directory,name));
   if(!bundle)throw new InvalidDataException("Cannot load forest trial bundle: "+name);
   trial.Bundles.Add(name,bundle);return bundle;
  }
  static async Task<GameObject> TrialPrefab(BakedTrial trial,string bundle,string asset) {
   var request=TrialBundle(trial,bundle).LoadAssetAsync<GameObject>(asset);
   while(!request.isDone)await Task.Delay(1);
   var prefab=request.asset as GameObject;if(!prefab)throw new InvalidDataException("Missing forest trial prefab "+asset);return prefab;
  }
  static async Task PrepareBakedTrial(ForestGenerator forest) {
#if FOREST_CLIENT
   // A local test bundle must never replace a joined server's terrain.
   if (For(forest).Layout.IsServerLayout) return;
#endif
   if (For(forest).Cache == OriginalWorldKey && Get<int>(forest,"seed") == PinnedSeed) return;
   string configPath=Path.Combine(directory,"baked-trial.json");if(!File.Exists(configPath))return;
   var config=JsonConvert.DeserializeObject<BakedConfig>(File.ReadAllText(configPath));if(config==null||!config.Enabled)return;
   var handler=Alta.Networking.Servers.ServerHandler.Current;
   int serverId=handler!=null?handler.ServerInfo.Identifier:Alta.Networking.JoinedServerInfo.Current.Identifier;
   int seed=Get<int>(forest,"seed");if(seed!=config.AllowedSeed||serverId!=config.AllowedServerId){MelonLogger.Msg("FOREST_BAKED_TRIAL_SKIPPED server="+serverId+" seed="+seed+"; local test only");return;}
   var trial=new BakedTrial {Directory=Path.GetFullPath(config.BundleDirectory)};
   try {
    var index=JsonConvert.DeserializeObject<BakedIndex>(File.ReadAllText(Path.Combine(trial.Directory,"index.json")));
    if(index==null||index.format!=1||index.chunks==null||index.chunks.Length==0)throw new InvalidDataException("Invalid forest trial index");
    trial.Items=index.chunks.ToDictionary(i=>i.chunk,StringComparer.Ordinal);
    foreach(var metadata in new[]{"forest-nodes.cache","river-nodes.cache"})if(!File.Exists(Path.Combine(trial.Directory,metadata)))throw new FileNotFoundException("Missing premade metadata; procedural fallback is disabled: "+metadata);
    foreach(var bundle in index.chunks.Select(i=>i.bundle).Concat(new[]{"shared","ground"}).Distinct())if(!File.Exists(Path.Combine(trial.Directory,bundle)))throw new FileNotFoundException("Incomplete forest trial: "+bundle);
    TrialBundle(trial,"shared");
    var prefab=await TrialPrefab(trial,"ground",index.ground);
    var baked=prefab.GetComponent<Terrain>().terrainData;
    var info=For(forest).Terrain;var native=info.TerrainData;
    if(native.heightmapResolution!=baked.heightmapResolution||native.holesResolution!=baked.holesResolution||(native.size-baked.size).sqrMagnitude>.01f||(info.Offset-prefab.transform.position).sqrMagnitude>.01f)throw new InvalidDataException("Baked terrain grid does not match native terrain");
    int n=native.holesResolution,h=native.heightmapResolution;
    var mask=baked.GetHoles(0,0,n,n);var holes=native.GetHoles(0,0,n,n);
    var heights=native.GetHeights(0,0,h,h);var bakedHeights=baked.GetHeights(0,0,h,h);
    trial.Native=native;trial.OriginalHoles=(bool[,])holes.Clone();trial.OriginalHeights=(float[,])heights.Clone();
    BakedTerrainBlend.Apply(heights,bakedHeights,mask,native.size.x/n,native.size.z/n,16);
    for(int z=0;z<n;z++)for(int x=0;x<n;x++)if(mask[z,x])holes[z,x]=false;
    // The native ground collider retains its original layers and safety checks, with no forest-shaped hole.
    native.SetHeights(0,0,heights);
    trial.NativeRenderer=info.GetComponent<Terrain>();trial.OriginalVisual=trial.NativeRenderer.terrainData;
#if FOREST_CLIENT
    trial.MaskedVisual=UnityEngine.Object.Instantiate(native);trial.MaskedVisual.SetHoles(0,0,holes);
    trial.NativeRenderer.terrainData=trial.MaskedVisual;
#endif
    trial.Ground=UnityEngine.Object.Instantiate(prefab);trial.Ground.name="Forest baked trial ground";trial.Ground.transform.SetParent(forest.transform,true);
    trial.Ground.layer=info.gameObject.layer;
    trial.GroundData=UnityEngine.Object.Instantiate(baked);trial.GroundData.SetHeights(0,0,heights);
    trial.Ground.GetComponent<Terrain>().terrainData=trial.GroundData;
    trial.Ground.GetComponent<TerrainCollider>().enabled=false;
    info.GetComponent<TerrainCollider>().terrainData=native;
#if !FOREST_CLIENT
    trial.Ground.GetComponent<Terrain>().drawHeightmap=false;
#endif
    Physics.SyncTransforms();
    MelonLogger.Msg("FOREST_GROUND_CONTINUOUS nativeLayer="+info.gameObject.layer+" seamBlendMetres=16; native collision holes preserved; baked ground uses matching visual heights");
    bakedTrials.Add(forest,trial);
    MelonLogger.Msg("FOREST_BAKED_TRIAL_READY seed="+seed+" chunks="+trial.Items.Count+"; cropped scenery replaces procedural static scenery; runtime populations retained");
   }catch {DisposeBakedTrial(trial);throw;}
  }
  static async Task<InstructionSet> LoadBakedChunk(ForestGenerator forest,LocationChunk chunk) {
   var trial=bakedTrials[forest];await trial.Gate.WaitAsync();
   try {
    if(trial.Closed)throw new OperationCanceledException("Forest trial unloaded");
    if(trial.Instances.TryGetValue(chunk,out var existing)&&existing)return new InstructionSet();
    if(!trial.Items.TryGetValue(chunk.ChunkIdentifier,out var item))return new InstructionSet();
    var prefab=await TrialPrefab(trial,item.bundle,item.asset);
    if(trial.Closed||!forest)throw new OperationCanceledException("Forest trial unloaded");
    var instance=UnityEngine.Object.Instantiate(prefab);instance.name="Baked "+item.chunk;instance.transform.SetParent(forest.transform,true);
#if !FOREST_CLIENT
    foreach(var renderer in instance.GetComponentsInChildren<Renderer>(true))renderer.enabled=false;
#endif
    trial.Instances[chunk]=instance;
    foreach(Transform child in instance.transform)OptimizeForestVisual(child.gameObject);
    MelonLogger.Msg("FOREST_BAKED_TRIAL_CHUNK "+item.chunk);
    // Native RequestStatic still records this set and updates navigation; RequestDynamic keeps its population hooks.
    return new InstructionSet();
   }finally {trial.Gate.Release();}
  }
  static void ReleaseBakedChunk(ForestGenerator __instance,LocationChunk chunk) {
   ReleaseForestPerformance(__instance,chunk);
   if(!bakedTrials.TryGetValue(__instance,out var trial))return;
   if(trial.Instances.TryGetValue(chunk,out var instance)){if(instance)UnityEngine.Object.Destroy(instance);trial.Instances.Remove(chunk);}
  }
#if !FOREST_CLIENT
  static async Task SmokeBakedTrial(ForestGenerator forest) {
   string marker=Path.Combine(directory,"BakedTrialSmoke.once");if(!File.Exists(marker))return;File.Delete(marker);
   try {
    var trial=bakedTrials[forest];var lines=new List<string>();
    var collider=For(forest).Terrain.GetComponent<TerrainCollider>();
    if(!collider.enabled||collider.terrainData!=trial.Native||trial.Ground.GetComponent<TerrainCollider>().enabled)throw new InvalidOperationException("Expected a single continuous native ground collider");
    var mask=trial.GroundData.GetHoles(0,0,trial.GroundData.holesResolution,trial.GroundData.holesResolution);
    int probes=0,n=mask.GetLength(0);var origin=collider.transform.position;var size=trial.Native.size;
    for(int z=16;z<n-16&&probes<24;z+=32)for(int x=1;x<n-1&&probes<24;x++) {
     if(mask[z,x]==mask[z,x-1])continue;
     foreach(int px in new[]{x-1,x}) {
      if(!trial.OriginalHoles[z,px])continue;
      float wx=origin.x+(px+.5f)*size.x/n,wz=origin.z+(z+.5f)*size.z/n;
      float y=For(forest).Terrain.GetHeightAtPosition(wx,wz);
      if(!collider.Raycast(new Ray(new Vector3(wx,y+10,wz),Vector3.down),out var hit,20))throw new InvalidOperationException("Ground collision missing at forest seam "+wx+","+wz);
      probes++;
     }
    }
    if(probes==0)throw new InvalidOperationException("No forest seam collision probes were available");
    lines.Add("Seam collision probes passed="+probes+" nativeLayer="+collider.gameObject.layer);
    MelonLogger.Msg("FOREST_GROUND_PROBES "+lines.Last());
    foreach(var name in new[]{"Chunk 42-48","Chunk 21-20"}) {
     var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.ChunkIdentifier==name);
     bool forced=chunk.IsForceLoaded;
     try {
      var load=chunk.ForceLoad();if(await Task.WhenAny(load,Task.Delay(90000))!=load)throw new TimeoutException("Loading "+name);await load;
      if(!trial.Instances.TryGetValue(chunk,out var instance)||!instance)throw new InvalidOperationException("Baked instance missing: "+name);
      int colliders=instance.GetComponentsInChildren<Collider>(true).Length;
      lines.Add(name+" loaded; children="+instance.transform.childCount+" colliders="+colliders);
      MelonLogger.Msg("FOREST_BAKED_TRIAL_SMOKE "+lines.Last());
     }finally{chunk.IsForceLoaded=forced;}
    }
    File.WriteAllLines(Path.Combine(directory,"baked-trial-smoke.txt"),lines);MelonLogger.Msg("FOREST_BAKED_TRIAL_SMOKE_COMPLETE");
   }catch(Exception e){MelonLogger.Error("FOREST_BAKED_TRIAL_SMOKE_FAILED "+e);}
  }
#endif
  static void ClearBakedTrial(ForestGenerator forest) {if(bakedTrials.TryGetValue(forest,out var trial)){bakedTrials.Remove(forest);DisposeBakedTrial(trial);}}
  static void DisposeBakedTrial(BakedTrial trial) {
   trial.Closed=true;
   foreach(var instance in trial.Instances.Values)if(instance)UnityEngine.Object.Destroy(instance);
   if(trial.Ground)UnityEngine.Object.Destroy(trial.Ground);
   if(trial.NativeRenderer&&trial.OriginalVisual)trial.NativeRenderer.terrainData=trial.OriginalVisual;
   if(trial.Native){if(trial.OriginalHeights!=null)trial.Native.SetHeights(0,0,trial.OriginalHeights);if(trial.OriginalHoles!=null)trial.Native.SetHoles(0,0,trial.OriginalHoles);}
   if(trial.MaskedVisual)UnityEngine.Object.Destroy(trial.MaskedVisual);
   if(trial.GroundData)UnityEngine.Object.Destroy(trial.GroundData);
   foreach(var bundle in trial.Bundles.Values)if(bundle)bundle.Unload(false);
  }
 }
}
