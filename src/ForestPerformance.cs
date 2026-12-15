using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Alta.Forests;
using Alta.Chunks;
using Alta.Static;
using Alta.Serialization;
using Alta.Networking;
using UnityEngine;
using UnityEngine.Rendering;
using MelonLoader;

namespace ForestRewrite {
 public sealed partial class ForestRewriteMod {
  sealed class WorkTiming {public int Count;public double Total,Max;}
  static readonly Dictionary<string,WorkTiming> forestTimings=new Dictionary<string,WorkTiming>();
  static readonly Dictionary<uint,bool> decorations=new Dictionary<uint,bool>();
  static float nextWorkReport;
  static int decorationSkipped,visualAdjusted;
#if FOREST_CLIENT
  static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LODGroup,object> optimizedLods=new System.Runtime.CompilerServices.ConditionalWeakTable<LODGroup,object>();
  static readonly HashSet<string> repairedSceneryVisuals=new HashSet<string>();
  static readonly HashSet<string> repairedSceneryLodGroups=new HashSet<string>();
#endif
  static void RecordForestWork(string name,double milliseconds) {
   if(!forestTimings.TryGetValue(name,out var timing)){timing=new WorkTiming();forestTimings.Add(name,timing);}
   timing.Count++;timing.Total+=milliseconds;timing.Max=Math.Max(timing.Max,milliseconds);
  }
  static void ReportForestWork() {
   if(Time.realtimeSinceStartup<nextWorkReport)return;nextWorkReport=Time.realtimeSinceStartup+30;
   MelonLogger.Msg("FOREST_PERFORMANCE "+string.Join("; ",forestTimings.Select(p=>p.Key+" calls="+p.Value.Count+" meanMs="+(p.Value.Total/Math.Max(1,p.Value.Count)).ToString("F2")+" maxMs="+p.Value.Max.ToString("F2")))+" decorationsSkipped="+decorationSkipped+" visualsAdjusted="+visualAdjusted);
   forestTimings.Clear();decorationSkipped=0;visualAdjusted=0;
  }
  static void InstructionBudgetPrefix(object context,ref int instructionsPerFrame) {
   if(context is ForestGenerator forest && Modified(forest))instructionsPerFrame=Math.Max(1,Math.Min(instructionsPerFrame,3));
  }
  static bool ApplyForestSceneryPrefix(InstructionSet __instance, object context, ref Task __result) {
   if(!(context is ForestGenerator forest) || !Modified(forest) || bakedTrials.ContainsKey(forest))return true;
   __result=ApplyForestScenery(__instance,forest);
   return false;
  }
  static async Task ApplyForestScenery(InstructionSet instructions,ForestGenerator forest) {
   var queued=System.Diagnostics.Stopwatch.StartNew();
   var job=new ForestJob {Factory=()=>ApplySceneryPieces(instructions,forest)};
   fillJobs.Enqueue(job);
   try { await job; }
   catch { instructions.Undo();throw; }
   finally { RecordForestWork("sceneryApplyElapsed",queued.Elapsed.TotalMilliseconds); }
  }
  static IEnumerable ApplySceneryPieces(InstructionSet instructions,ForestGenerator forest) {
   if(!forest)yield break;
   var results=Get<List<IInstructionResult>>(instructions,"results");
   var stored=Get<List<Instruction>>(instructions,"instructions");
   foreach(var instruction in stored) {
    if(!forest)yield break;
    var result=instruction.Execute(forest);
    if(result!=null)results.Add(result);
    yield return null;
   }
   var pending=Get<ConcurrentQueue<Instruction>>(instructions,"adding");
   while(forest && pending.TryDequeue(out var instruction)) {
    stored.Add(instruction);
    var result=instruction.Execute(forest);
    if(result!=null)results.Add(result);
    yield return null;
   }
   // Use the native reader path for cached chunks. Decoding and applying happen together,
   // and a loaded chunk retains applied results rather than a second copy of its cache.
   var reader=Get<StreamReader>(instructions,"reader");
   if(reader==null || !forest)yield break;
   reader.Reset();
   reader.SkipBits(Get<uint>(instructions,"readerOffset"));
   uint count=0;
   reader.SerializeUnsignedInt(ref count);
   for(uint i=0;i<count && forest;i++) {
    var result=Instruction.Execute(reader,forest);
    if(result!=null)results.Add(result);
    yield return null;
   }
   Set(instructions,"reader",null);
  }
  // Only small, noninteractive and noncolliding foliage/pebbles may be thinned.
  // Do not change shared source prefabs: outside-forest instances must stay native.
  static bool SmallDecoration(GameObject root) {
   if(!root)return false;
   string name=root.name.ToLowerInvariant();
   if(!(name.Contains("grass")||name.Contains("undergrowth")||name.Contains("bush")||name.Contains("pebble")))return false;
   if(name.Contains("berry")||name.Contains("fruit")||name.Contains("death")||name.Contains("harvest"))return false;
   if(root.GetComponentInChildren<Collider>(true)!=null || root.GetComponentInChildren<NetworkEntity>(true)!=null)return false;
   if(root.GetComponentsInChildren<MonoBehaviour>(true).Any(c=>c!=null && !(c is StaticEnvironmentPieceInstance)))return false;
   var renderers=root.GetComponentsInChildren<Renderer>(true);if(renderers.Length==0)return false;
   var bounds=renderers[0].bounds;foreach(var renderer in renderers)bounds.Encapsulate(renderer.bounds);
   return bounds.size.y<=4 && bounds.size.x<=6 && bounds.size.z<=6;
  }
  static bool KeepDecoration(SpawnInstruction instruction,Vector3 position) {
   uint id=Get<uint>(instruction,"contentId");
   if(!decorations.TryGetValue(id,out bool small)){small=SmallDecoration(StaticEnvironmentPiece.Load(id)?.Prefab?.gameObject);decorations.Add(id,small);}
   if(!small)return true;
   // Stable across clients and server; no Unity random state or generation sequence changes.
   bool keep=PerformancePolicy.KeepDecoration(Mathf.FloorToInt(position.x*4),Mathf.FloorToInt(position.z*4),id);
   if(!keep)decorationSkipped++;return keep;
  }
  static void SceneryPerformancePostfix(object context,IInstructionResult __result) {
#if FOREST_CLIENT
   if(context is ForestGenerator forest && Modified(forest) && __result is StaticEnvironmentPieceInstance piece && piece)OptimizeForestVisual(piece.gameObject);
#endif
  }
  static void OptimizeForestVisual(GameObject root) {
#if FOREST_CLIENT
   var restore=new List<Action>();
   var groups=root.GetComponentsInChildren<LODGroup>(true);
   var ownedLods=ResolveSceneryLodOwnership(groups,out int removedReferences);
   // Unregister the losing groups first; retuning the winner while the old
   // parent still owns the same Renderer would briefly register it twice.
   foreach(var group in ownedLods.Count==0?groups:groups.OrderByDescending(ownedLods.ContainsKey).ToArray()) {
    // Native static pieces may be pooled. Do not compound the LOD adjustment on reuse.
    if(optimizedLods.TryGetValue(group,out var applied))continue;
    optimizedLods.Add(group,new object());
    var original=group.GetLODs();
    var lods=ownedLods.TryGetValue(group,out var resolved)?resolved:(LOD[])original.Clone();
    restore.Add(()=>{if(group)group.SetLODs(original);optimizedLods.Remove(group);});
    // Use existing authored lower-detail meshes earlier. Preserve the final culling distance.
    for(int i=0;i<lods.Length-1;i++)lods[i].screenRelativeTransitionHeight=Mathf.Min(i==0?1f:lods[i-1].screenRelativeTransitionHeight,lods[i].screenRelativeTransitionHeight*1.25f);
    group.SetLODs(lods);
   }
   if(removedReferences>0 && repairedSceneryLodGroups.Add(root.name))
    MelonLogger.Msg($"FOREST_SCENERY_LOD_OWNERSHIP name={root.name} removedParentReferences={removedReferences}");
   if(SmallDecoration(root))foreach(var renderer in root.GetComponentsInChildren<Renderer>(true)) {
    var original=renderer.shadowCastingMode;restore.Add(()=>{if(renderer)renderer.shadowCastingMode=original;});renderer.shadowCastingMode=ShadowCastingMode.Off;
   }
   var piece=root.GetComponent<StaticEnvironmentPieceInstance>();
   if(piece) RepairOverlappingSceneryRenderers(root,groups,restore);
   if(piece)TrackForestDetail(piece,root);
   if(piece && restore.Count>0) {
    Action released=null;released=()=>{foreach(var undo in restore)undo();piece.Released-=released;};piece.Released+=released;
   }
   visualAdjusted++;
#endif
  }
#if FOREST_CLIENT
  static Dictionary<LODGroup,LOD[]> ResolveSceneryLodOwnership(LODGroup[] groups,out int removedReferences)
  {
   removedReferences=0;
   var repaired=new Dictionary<LODGroup,LOD[]>();
   if(groups.Length<2)return repaired;
   var levelsByGroup=new Dictionary<LODGroup,LOD[]>();
   var ownerByRenderer=new Dictionary<Renderer,(LODGroup Group,int Distance)>();
   foreach(var group in groups)
   {
    if(group==null || !group.enabled || !group.gameObject.activeInHierarchy)continue;
    var levels=group.GetLODs();
    levelsByGroup.Add(group,levels);
    foreach(var level in levels)
     foreach(var renderer in level.renderers)
     {
      if(renderer==null)continue;
      int distance=0;
      var ancestor=renderer.transform;
      while(ancestor!=null && ancestor!=group.transform)
      {
       ancestor=ancestor.parent;
       distance++;
      }
      if(ancestor!=null && (!ownerByRenderer.TryGetValue(renderer,out var owner) || distance<owner.Distance))
       ownerByRenderer[renderer]=(group,distance);
     }
   }
   foreach(var entry in levelsByGroup)
   {
    var group=entry.Key;
    var levels=entry.Value;
    for(int index=0;index<levels.Length;index++)
    {
     var original=levels[index].renderers;
     var retained=original.Where(renderer=>renderer==null || !ownerByRenderer.TryGetValue(renderer,out var owner)
      || owner.Group==group).ToArray();
     if(retained.Length==original.Length)continue;
     removedReferences+=original.Length-retained.Length;
     levels[index].renderers=retained;
     repaired[group]=levels;
    }
   }
   return repaired;
  }

  static void RepairOverlappingSceneryRenderers(GameObject root,LODGroup[] groups,List<Action> restore)
  {
   // A shared renderer appearing in multiple levels of the same group is
   // intentional (stock boulders keep their mesh while the attached foliage
   // switches). Only suppress a second identical renderer with no LOD owner.
   if(groups.Length==0) return;
   string name=root.name;
   if(name.IndexOf("boulder",StringComparison.OrdinalIgnoreCase)<0
    && name.IndexOf("rock",StringComparison.OrdinalIgnoreCase)<0
    && name.IndexOf("bush",StringComparison.OrdinalIgnoreCase)<0) return;
   var owned=new HashSet<MeshRenderer>();
   foreach(var group in groups)
    if(group.enabled && group.gameObject.activeInHierarchy)
     foreach(var level in group.GetLODs())
      foreach(var renderer in level.renderers)
       if(renderer is MeshRenderer meshRenderer && meshRenderer!=null && meshRenderer.enabled
        && meshRenderer.gameObject.activeInHierarchy && !meshRenderer.forceRenderingOff)
        owned.Add(meshRenderer);
   if(owned.Count==0) return;
   var owners=owned.Select(renderer=>(Renderer:renderer,Filter:renderer.GetComponent<MeshFilter>()))
    .Where(entry=>entry.Filter!=null && entry.Filter.sharedMesh!=null)
    .ToLookup(entry=>entry.Filter.sharedMesh,entry=>entry.Renderer);
   int repaired=0;
   foreach(var renderer in root.GetComponentsInChildren<MeshRenderer>(false))
   {
    if(!renderer.enabled || renderer.forceRenderingOff || owned.Contains(renderer)
      || renderer.isPartOfStaticBatch || renderer.GetComponent<Animator>()!=null) continue;
    var mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;
    if(mesh==null || !owners[mesh].Any(owner=>SameScenerySurface(owner,renderer))) continue;
    renderer.forceRenderingOff=true;
    restore.Add(()=>{if(renderer)renderer.forceRenderingOff=false;});
    repaired++;
   }
   if(repaired>0 && repairedSceneryVisuals.Add(name))
    MelonLogger.Msg($"FOREST_SCENERY_LOD_DUPLICATE name={name} disabled={repaired}");
  }
  static bool SameScenerySurface(MeshRenderer owner,MeshRenderer duplicate)
  {
   return !owner.isPartOfStaticBatch && owner.gameObject.layer==duplicate.gameObject.layer
    && owner.localToWorldMatrix.Equals(duplicate.localToWorldMatrix)
    && owner.shadowCastingMode==duplicate.shadowCastingMode && owner.receiveShadows==duplicate.receiveShadows
    && owner.lightProbeUsage==duplicate.lightProbeUsage && owner.reflectionProbeUsage==duplicate.reflectionProbeUsage
    && owner.lightmapIndex==duplicate.lightmapIndex && owner.lightmapScaleOffset.Equals(duplicate.lightmapScaleOffset)
    && !owner.HasPropertyBlock() && !duplicate.HasPropertyBlock()
    && owner.sharedMaterials.SequenceEqual(duplicate.sharedMaterials);
  }
#endif
  static void ReleaseForestPerformance(ForestGenerator forest,LocationChunk chunk) {
   mushroomGiants.Remove(chunk);
#if !FOREST_CLIENT
   crowdNext.Remove(chunk);oneOffCreatures.RemoveWhere(entity=>entity==null || entity.Chunk==chunk);crowdFrame=-1;crowdCounts.Clear();crowdSnapshot.Clear();crowdSeen.Clear();
#endif
  }
  static void ClearForestPerformance() {
#if !FOREST_CLIENT
   refillQueue.Clear();ambientSpawnQueue.Clear();ambientSpawnPending.Clear();crowdNext.Clear();crowdCounts.Clear();crowdSnapshot.Clear();crowdSeen.Clear();oneOffCreatures.Clear();crowdFrame=-1;
   nativeSpawnRetries.Clear();nativeSpawnPending.Clear();nextNativeSpawnRetry=0;
#endif
   mushroomGiants.Clear();decorations.Clear();forestTimings.Clear();
  }
 }
}

