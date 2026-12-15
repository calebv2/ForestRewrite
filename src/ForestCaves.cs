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
using Alta.Forests;
using Alta.Networking;
using ATT.Saving;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const int ForestCaveId=10000, ForestCaveCount=5, ForestCaveFloors=10;
        sealed class CaveSite { public Vector3 Surface; public OverworldChunk SurfaceChunk; public NetworkEntity Portal; public GameObject Marker; public bool Starting; }
        sealed class CaveFloor { public int Id; public CaveLayerStreamer Streamer; public Vector3 Arrival; public bool Ready,Finishing; public NetworkEntity Return; }
        static readonly List<CaveSite> caveSites=new List<CaveSite>();
        static readonly Dictionary<int,CaveFloor> caveFloors=new Dictionary<int,CaveFloor>();
        static readonly Dictionary<CaveLayerStreamer,Vector2> caveExits=new Dictionary<CaveLayerStreamer,Vector2>();
        static readonly Dictionary<Chunk,int> heldCaveLoads=new Dictionary<Chunk,int>();
        static void HoldCave(Chunk chunk){heldCaveLoads[chunk]=heldCaveLoads.TryGetValue(chunk,out var count)?count+1:1;}
        static void ReleaseCave(Chunk chunk){if(heldCaveLoads.TryGetValue(chunk,out var count)){if(count<=1)heldCaveLoads.Remove(chunk);else heldCaveLoads[chunk]=count-1;}}
        static bool spawningForestPortal;
        static double nextExplorationCheck;
        static int CaveNumber(int id){return (id-ForestCaveId)/100;}
        static int CaveDepth(int id){return (id-ForestCaveId)%100;}
        static bool IsCaveId(int id){return id>=ForestCaveId && CaveNumber(id)<ForestCaveCount && CaveDepth(id)<ForestCaveFloors;}
        static bool OurCave(ICaveLayer layer){return layer!=null&&IsCaveId(layer.LayerIdentifier);}
        static void UpdateCaveMarkers()
        {
            if(!settings.EnableForestCave)return;
            for(int i=0;i<caveSites.Count;i++){
                var site=caveSites[i];
                if(!site.SurfaceChunk.IsLoaded){if(site.Marker!=null)UnityEngine.Object.Destroy(site.Marker);continue;}
                if(site.Marker!=null)continue;
                var prefab=Resources.Load<GameObject>("network prefabs/environment/mining environment prefabs/Cave Teleporter Ruins Static");
                if(prefab==null)continue;
                var owner=states.Keys.FirstOrDefault(f=>Overlaps(f,site.SurfaceChunk));if(owner==null)continue;
                var p=site.Surface+Vector3.right*24;p.y=For(owner).Terrain.GetHeightAtPosition(p.x,p.z);
                site.Marker=UnityEngine.Object.Instantiate(prefab,p,Quaternion.identity);
                site.Marker.name="Forest cave "+(i+1)+" entrance ruins";
                site.Marker.transform.SetParent(site.SurfaceChunk.transform,true);
                var renderers=site.Marker.GetComponentsInChildren<Renderer>();
                if(renderers.Length>0){var bounds=renderers[0].bounds;foreach(var renderer in renderers)bounds.Encapsulate(renderer.bounds);site.Marker.transform.position+=Vector3.up*(p.y-bounds.min.y-0.15f);}
                MelonLogger.Msg("FOREST_REWRITE_CAVE_MARKER cave="+(i+1)+" renderers="+renderers.Length+" position="+p);
            }
        }
        // Compatibility access for the native-content sample audit.
        static CaveLayerStreamer forestCave {get{return caveFloors.TryGetValue(ForestCaveId,out var f)?f.Streamer:null;}}
        static void ClearForestCaves(){foreach(var site in caveSites)if(site.Marker!=null)UnityEngine.Object.Destroy(site.Marker);caveSites.Clear();caveFloors.Clear();caveExits.Clear();heldCaveLoads.Clear();nextExplorationCheck=0;
#if !FOREST_CLIENT
            caveRecords.Clear();caveLayoutFile=null;
#endif
        }
        static void PlanForestCaves(ForestGenerator owner,ForestGeneration forest,Node[] ordered,List<Landmark> selected)
        {
            if(!settings.EnableForestCave || caveSites.Count!=0)return;
            for(int siteIndex=0;siteIndex<ForestCaveCount;siteIndex++) foreach(var node in ordered.OrderByDescending(n=>caveSites.Count==0?0:caveSites.Min(c=>Vector2.Distance(new Vector2(c.Surface.x,c.Surface.z),n.Position)))) {
                if(!For(owner).Mask.Allows(node.Position.x,node.Position.y,260))continue;
                if(owner.RiverGenerator!=null&&owner.RiverGenerator.Distance(node.Position,true)<35)continue;
                float y=For(owner).Terrain.GetHeightAndNormalAtPosition(node.Position.x,node.Position.y,out var normal);
                if(normal.y<0.97f || selected.Any(p=>Vector2.Distance(p.Node.Position,node.Position)<50))continue;
                var position=new Vector3(node.Position.x,y,node.Position.y);
                if(caveSites.Any(c=>Vector2.Distance(new Vector2(c.Surface.x,c.Surface.z),node.Position)<600))continue;
                var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().FirstOrDefault(c=>c.Bounds.Contains(position));
                if(chunk==null)continue;
                caveSites.Add(new CaveSite{Surface=position,SurfaceChunk=chunk});
                break;
            }
            if(caveSites.Count!=ForestCaveCount)throw new InvalidDataException("Could only fit "+caveSites.Count+" of five cave entrances within the authored outline.");
            File.WriteAllLines(System.IO.Path.Combine(directory,"cave-entrances.csv"),new[]{"cave,x,y,z,layers"}.Concat(caveSites.Select((c,i)=>FormattableString.Invariant($"{i+1},{c.Surface.x},{c.Surface.y},{c.Surface.z},{ForestCaveFloors}"))));
            MelonLogger.Msg("FOREST_REWRITE_CAVES_PLANNED caves=5 layersEach=10; native depth progression; layers stream on demand");
        }
        static void InstallExplorationPatches(HarmonyLib.Harmony h)
        {
            if(!settings.EnableForestCave)return;
            Patch(h,typeof(CaveLayerStreamer),"InitializeCaveLayer",null,"ForestCaveInitialized");
            Patch(h,typeof(CaveLayerStreamer),"GetIdentifier","ForestCaveIdentifier");
            Patch(h,typeof(CaveLayerStreamer),"SyncLayer",null,"ForestCaveSynced");
            Patch(h,typeof(CaveLayerStreamer),"OnExitReady","ForestCaveExit");
            Patch(h,typeof(CaveLayerManager),"WaitForEntranceInformation","ForestCaveWait");
            Patch(h,typeof(CaveLayerManager),"RequestPortalRegistering","ForestCavePortal");
            Patch(h,typeof(CaveLayerChunk),"PrepareAdjacentLayers","ForestCaveNeighbours");
            Patch(h,typeof(GenerationBase),"SetupLayer","ForestCaveSetup");
            Patch(h,typeof(GenerationBase),"StartGenerating",null,"ForestCaveGenerationStarted");
            Patch(h,typeof(TeleportationPoint),"Attempt","ForestPortalAttempt");
            Patch(h,typeof(Chunk),"set_IsForceLoaded","KeepForestCaveLoaded");
#if !FOREST_CLIENT
            Patch(h,typeof(Alta.Logic.LogicVector3Receiver),"ValueUpdated","ForestPortalLogic");
            var dynamicLoad=typeof(CaveLayerStreamer).GetMethods(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Single(m=>m.Name.EndsWith("LoadDynamic",StringComparison.Ordinal));
            h.Patch(dynamicLoad,prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestCaveSavedLoad)));
#endif
            h.Patch(Method(typeof(CaveLayerChunk),"PlayerEnteredChunk"),transpiler:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestCaveAchievement)));
        }
        static IEnumerable<CodeInstruction> ForestCaveAchievement(IEnumerable<CodeInstruction> instructions)
        {
            var getter=AccessTools.PropertyGetter(typeof(ICaveLayer),"LayerIdentifier");
            foreach(var instruction in instructions) {if(instruction.Calls(getter)){instruction.opcode=OpCodes.Call;instruction.operand=Method(typeof(ForestRewriteMod),nameof(CaveAchievementLayer));}yield return instruction;}
        }
        static int CaveAchievementLayer(ICaveLayer layer){return OurCave(layer)?CaveDepth(layer.LayerIdentifier):layer.LayerIdentifier;}
        static void KeepForestCaveLoaded(Chunk __instance,ref bool value){if(heldCaveLoads.ContainsKey(__instance))value=true;}
        static bool ForestCaveIdentifier(int layer,ref string __result){if(!IsCaveId(layer))return true;__result="ForestRewrite Cavern "+(CaveNumber(layer)+1)+" Floor "+(CaveDepth(layer)+1)+" - "+identity+"-069";return false;}
        static void ForestCaveInitialized(CaveLayerStreamer __instance,int layerId)
        {
            if(!IsCaveId(layerId))return;
            caveFloors[layerId]=new CaveFloor{Id=layerId,Streamer=__instance};
            __instance.Entity.Prefab.SaveMode=SaveMode.Ignore;
        }
        static void ForestCaveSynced(CaveLayerStreamer __instance){if(OurCave(__instance))__instance.Manager.Layers.Remove(__instance.LayerIdentifier);}
        static bool ForestCaveWait(int layer,ref Task __result){if(!IsCaveId(layer))return true;__result=Task.CompletedTask;return false;}
        static bool ForestCaveNeighbours(CaveLayerChunk __instance){return !OurCave(__instance.GetComponent<ICaveLayer>());}
        static void ForestCaveSetup(CaveLayerStreamer streamer,ref int layer){if(OurCave(streamer))layer=CaveDepth(streamer.LayerIdentifier);}
        static bool ForestCavePortal(ICaveLayer streamer)
        {
            if(!OurCave(streamer))return true;
            int id=streamer.LayerIdentifier;
            if(CaveDepth(id)==0) {
                int number=CaveNumber(id);
                if(number<caveSites.Count){var surface=caveSites[number].SurfaceChunk;ChunkConnections.ConnectTwoWay(streamer.Chunk,surface);streamer.RegisterPortal(surface,null);}
            } else if(caveFloors.TryGetValue(id-1,out var previous) && previous.Streamer!=null) {
                ChunkConnections.ConnectTwoWay(streamer.Chunk,previous.Streamer.Chunk);streamer.RegisterPortal(previous.Streamer.Chunk,previous.Streamer);
            }
            return false;
        }
        static bool ForestCaveExit(CaveLayerStreamer __instance,Vector2 exit,Vector2 exitDirection)
        {
            if(!OurCave(__instance))return true;
            caveExits[__instance]=exit;
#if !FOREST_CLIENT
            if(CaveDepth(__instance.LayerIdentifier)<ForestCaveFloors-1) {
                var next=SpawnCaveFloor(__instance.LayerIdentifier+1,__instance.Depth+CaveSettings<GeneralSettings>.Instance.HeightSeparation,exit,exitDirection);
                ForestCavePortal(next);
            }
#endif
            return false;
        }
        static void ForestCaveGenerationStarted(GenerationBase __instance,Task __result){if(OurCave(__instance.LayerStreamer))_ = FinishForestCave(__instance,__result);}
        static async Task FinishForestCave(GenerationBase generator,Task generation)
        {
            var streamer=generator.LayerStreamer;var floor=caveFloors[streamer.LayerIdentifier];floor.Ready=false;floor.Finishing=true;
            HoldCave(streamer.Chunk);
            try {
                await generation;if(generator==null)return;
                if(CaveDepth(floor.Id)==ForestCaveFloors-1 && caveExits.TryGetValue(streamer,out var exit)) {
                    var cap=GameObject.CreatePrimitive(PrimitiveType.Cube);cap.name="Forest cave final floor";cap.transform.SetParent(generator.transform,true);
                    cap.transform.position=new Vector3(exit.x,streamer.transform.position.y-15.5f,exit.y);cap.transform.localScale=new Vector3(24,3,24);cap.layer=13;
                    var source=generator.GetComponentsInChildren<Renderer>().FirstOrDefault(r=>r!=cap.GetComponent<Renderer>()&&r.sharedMaterial!=null);
                    if(source!=null)cap.GetComponent<Renderer>().sharedMaterial=source.sharedMaterial;
                }
                Physics.SyncTransforms();var hits=new List<RaycastHit>();Vector2 entrance=generator.Entrance;
                for(int radius=4;radius<=45 && hits.Count==0;radius+=3)for(int a=0;a<16;a++) {
                    float angle=a*Mathf.PI/8,x=entrance.x+Mathf.Cos(angle)*radius,z=entrance.y+Mathf.Sin(angle)*radius;
                    foreach(var hit in Physics.RaycastAll(new Vector3(x,streamer.transform.position.y-2,z),Vector3.down,18,~0,QueryTriggerInteraction.Ignore)) {
                        if(hit.normal.y<0.8f||!hit.collider.transform.IsChildOf(generator.transform))continue;
                        var feet=hit.point+Vector3.up*0.08f;
                        if(!Physics.CheckCapsule(feet+Vector3.up*0.4f,feet+Vector3.up*1.7f,0.3f,~0,QueryTriggerInteraction.Ignore))hits.Add(hit);
                    }
                }
                if(hits.Count==0)throw new InvalidOperationException("No clear cave arrival floor: "+floor.Id);
                floor.Arrival=hits.OrderBy(h=>(new Vector2(h.point.x,h.point.z)-entrance).sqrMagnitude).First().point;floor.Ready=true;
                MelonLogger.Msg("FOREST_REWRITE_CAVE_READY cave="+(CaveNumber(floor.Id)+1)+" floor="+(CaveDepth(floor.Id)+1)+" nativeProfile="+generator.Layer+" arrival="+floor.Arrival);
            }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_CAVE_FAILED: "+e);}
            finally{floor.Finishing=false;ReleaseCave(streamer.Chunk);if(!heldCaveLoads.ContainsKey(streamer.Chunk))streamer.Chunk.IsForceLoaded=false;}
        }
        static bool ForestPortalAttempt(TeleportationPoint __instance,Teleporter teleporter,ref bool __result)
        {
            var target=Get<Transform>(__instance,"target");if(target==null)return true;
            var destination=caveFloors.Values.FirstOrDefault(f=>f.Streamer!=null&&f.Streamer.Chunk.Bounds.Contains(target.position));
            Chunk chunk=destination?.Streamer.Chunk;
            if(chunk==null && OurCave(__instance.Entity.Chunk?.GetComponent<ICaveLayer>()))chunk=caveSites.FirstOrDefault(c=>c.SurfaceChunk.Bounds.Contains(target.position))?.SurfaceChunk;
            if(chunk==null||chunk.IsFullyLoaded)return true;
            __result=false;_ = LoadPortalDestination(chunk,__instance,teleporter);return false;
        }
        static async Task LoadPortalDestination(Chunk chunk,TeleportationPoint portal,Teleporter teleporter)
        {
            bool previous=chunk.IsForceLoaded;HoldCave(chunk);
            try{await chunk.ForceLoad();if(portal!=null&&teleporter!=null)portal.TeleportPlayer(teleporter.Controller.PlayerController);}
            catch(Exception e){MelonLogger.Error("FOREST_REWRITE_CAVE_TRAVEL_FAILED: "+e);}
            finally{ReleaseCave(chunk);chunk.IsForceLoaded=previous;}
        }
#if !FOREST_CLIENT
        sealed class CaveRecord {public int Id;public float Depth,X,Z,DirectionX,DirectionZ;}
        static readonly Dictionary<int,CaveRecord> caveRecords=new Dictionary<int,CaveRecord>();
        static string caveLayoutFile;
        static bool restoringCaveLayout;
        static bool warmingEntrance;
        static void ForestCaveSavedLoad(CaveLayerStreamer __instance,bool hasGenerated){if(OurCave(__instance)&&hasGenerated)Set(__instance,"isGenerated",true);}
        static void SaveCaveLayout()
        {
            if(restoringCaveLayout||caveLayoutFile==null)return;
            string temporary=caveLayoutFile+".tmp";
            File.WriteAllText(temporary,Newtonsoft.Json.JsonConvert.SerializeObject(caveRecords.Values.OrderBy(r=>r.Id),Newtonsoft.Json.Formatting.Indented));
            if(File.Exists(caveLayoutFile))File.Replace(temporary,caveLayoutFile,null);else File.Move(temporary,caveLayoutFile);
        }
        static void RestoreCaveLayout(CaveLayerManager manager)
        {
            if(!settings.EnableForestCave || caveLayoutFile!=null)return;
            caveLayoutFile=System.IO.Path.Combine(directory,"cave-layout069-"+identity+"-"+Get<int>(manager,"seed")+".json");
            if(!File.Exists(caveLayoutFile))return;
            var records=Newtonsoft.Json.JsonConvert.DeserializeObject<CaveRecord[]>(File.ReadAllText(caveLayoutFile));
            if(records==null||records.Any(r=>!IsCaveId(r.Id)||float.IsNaN(r.Depth)||float.IsInfinity(r.Depth)))throw new InvalidDataException("Invalid saved cave layout");
            restoringCaveLayout=true;
            try {foreach(var record in records.OrderBy(r=>r.Id))SpawnCaveFloor(record.Id,record.Depth,new Vector2(record.X,record.Z),new Vector2(record.DirectionX,record.DirectionZ));}
            finally{restoringCaveLayout=false;}
            MelonLogger.Msg("FOREST_REWRITE_CAVE_LAYOUT_RESTORED floors="+records.Length+"; unloaded placeholders registered for underground login");
        }
        static bool ForestPortalLogic(){return !spawningForestPortal;}
        static CaveLayerStreamer SpawnCaveFloor(int id,float depth,Vector2 entrance,Vector2 direction)
        {
            if(!IsCaveId(id))throw new ArgumentOutOfRangeException(nameof(id));
            if(caveFloors.TryGetValue(id,out var existing)&&existing.Streamer!=null){existing.Streamer.SetEntrance(depth,entrance,direction);return existing.Streamer;}
            var manager=CaveLayerManager.Instance;var prefab=Resources.Load<GameObject>("network prefabs/generation/Cave Layer Chunk").GetComponent<NetworkPrefab>();
            CaveLayerStreamer result=null;
            SpawnHelper.Spawn(prefab,SpawnData.Default,manager.Entity.Scene.GlobalChunk,manager.transform,new Vector3(entrance.x-manager.transform.position.x,-depth,entrance.y-manager.transform.position.z),Quaternion.identity,e=>{
                e.Prefab.SaveMode=SaveMode.Ignore;result=e.GetComponent<CaveLayerStreamer>();result.InitializeCaveLayer(manager,id);result.SetEntrance(depth,entrance,direction);ForestCavePortal(result);
            });
            caveRecords[id]=new CaveRecord{Id=id,Depth=depth,X=entrance.x,Z=entrance.y,DirectionX=direction.x,DirectionZ=direction.y};SaveCaveLayout();
            return result;
        }
        static void UpdateExploration()
        {
            if(!ready||!settings.EnableForestCave||!NetworkSceneManager.IsServer||Time.realtimeSinceStartup<nextExplorationCheck)return;
            nextExplorationCheck=Time.realtimeSinceStartup+2;
            var manager=CaveLayerManager.Instance;if(manager==null||manager.LayersSeedHash==null)return;
            RestoreCaveLayout(manager);if(caveSites.Count==0)return;
            for(int i=0;i<caveSites.Count;i++) {
                var site=caveSites[i];int id=ForestCaveId+i*100;
                var top=SpawnCaveFloor(id,manager.transform.position.y+250+i*500,new Vector2(site.Surface.x,site.Surface.z),Vector2.up);
                ForestCavePortal(top);
                if(caveFloors.TryGetValue(id,out var pendingFloor)&&!pendingFloor.Ready&&!site.Starting&&!warmingEntrance){site.Starting=true;warmingEntrance=true;_ = PrepareCaveEntrance(site,top);}

                if(caveFloors.TryGetValue(id,out var floor)&&floor.Ready) {
                    if(top.Chunk.IsFullyLoaded&&floor.Return==null)floor.Return=CreateForestPortal(top.Chunk,floor.Arrival,site.Surface+Vector3.right*3,"return cave "+(i+1));
                    if(site.SurfaceChunk.IsLoaded&&site.Portal==null)site.Portal=CreateForestPortal(site.SurfaceChunk,site.Surface,floor.Arrival,"entrance cave "+(i+1));
                }
            }
        }
        static async Task PrepareCaveEntrance(CaveSite site,CaveLayerStreamer top)
        {
            bool previous=top.Chunk.IsForceLoaded;HoldCave(top.Chunk);
            try{await top.Chunk.ForceLoad();for(int i=0;i<120&&!caveFloors[top.LayerIdentifier].Ready;i++)await Task.Delay(500);}
            catch(Exception e){MelonLogger.Error("FOREST_REWRITE_CAVE_ENTRANCE_FAILED: "+e);}
            finally{ReleaseCave(top.Chunk);top.Chunk.IsForceLoaded=previous;site.Starting=false;warmingEntrance=false;}
        }
        static NetworkEntity CreateForestPortal(Chunk chunk,Vector3 position,Vector3 destination,string label)
        {
            var prefab=Resources.Load<GameObject>("network prefabs/environment/Teleport Point").GetComponent<NetworkPrefab>();NetworkEntity entity;
            spawningForestPortal=true;
            try{entity=SpawnHelper.Spawn(prefab,SpawnData.Default,chunk,position+Vector3.up*0.1f,Quaternion.identity,e=>e.Prefab.SaveMode=SaveMode.Ignore);}finally{spawningForestPortal=false;}
            var point=entity.GetComponentInChildren<TeleportationPoint>();if(point==null)throw new InvalidDataException("Missing teleport point");
            Set(point,"teleportMode",Alta.Character.TeleportMode.Feet);point.PositionTarget(destination+Vector3.up*0.2f);
            MelonLogger.Msg("FOREST_REWRITE_CAVE_PORTAL "+label+" at="+position+" target="+destination);return entity;
        }
        static async Task AuditForestPortals()
        {
            if(caveSites.Count!=5)throw new InvalidOperationException("Five cave entrances were not planned.");
            var rows=new List<string>{"cave,floor,nativeProfile,loaded,entities"};
            for(int cave=0;cave<5;cave++)for(int depth=0;depth<10;depth++) {
                int id=ForestCaveId+cave*100+depth;
                if(depth==0){var manager=CaveLayerManager.Instance;SpawnCaveFloor(id,manager.transform.position.y+250+cave*500,new Vector2(caveSites[cave].Surface.x,caveSites[cave].Surface.z),Vector2.up);}
                if(!caveFloors.TryGetValue(id,out var floor))throw new InvalidOperationException("Missing next native descent: "+id);
                var chunk=floor.Streamer.Chunk;bool previous=chunk.IsForceLoaded;HoldCave(chunk);
                try {
                    var load=chunk.ForceLoad();if(await Task.WhenAny(load,Task.Delay(180000))!=load)throw new TimeoutException("Cave audit "+id);await load;
                    for(int i=0;i<120&&!floor.Ready;i++)await Task.Delay(500);
                    if(!floor.Ready)throw new InvalidOperationException("Cave floor not ready "+id);
                    await Task.Delay(1500);WriteNativeContentAudit("cave-"+(cave+1)+"-floor-"+(depth+1)+".csv",chunk);
                    rows.Add((cave+1)+","+(depth+1)+","+floor.Streamer.Generator.Layer+","+chunk.IsFullyLoaded+","+UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Count(e=>e.Chunk==chunk));
                    File.WriteAllLines(System.IO.Path.Combine(directory,"cave-chain-audit.csv"),rows);
                    await chunk.Save();
                }finally{ReleaseCave(chunk);chunk.IsForceLoaded=previous;}
            }
            for(int cave=0;cave<5;cave++)await AuditCaveEntrance(cave);
            MelonLogger.Msg("FOREST_REWRITE_CAVE_CHAIN_AUDIT_COMPLETE caves=5 floors=50");
        }
        static async Task AuditCaveEntrance(int index)
        {
            var site=caveSites[index];var floor=caveFloors[ForestCaveId+index*100];var top=floor.Streamer.Chunk;
            bool previousTop=top.IsForceLoaded,previousSurface=site.SurfaceChunk.IsForceLoaded;
            HoldCave(top);
            try {
                await top.ForceLoad();
                for(int pass=0;pass<2;pass++) {
                    await site.SurfaceChunk.ForceLoad();await Task.Delay(3500);
                    var points=UnityEngine.Object.FindObjectsOfType<TeleportationPoint>();
                    int entries=points.Count(p=>p.Entity.Chunk==site.SurfaceChunk&&Vector3.Distance(p.transform.position,site.Surface)<2);
                    int returns=points.Count(p=>p.Entity.Chunk==top&&Vector3.Distance(p.transform.position,floor.Arrival)<2);
                    if(entries!=1||returns!=1)throw new InvalidOperationException("Cave "+(index+1)+" portal mismatch entry="+entries+" return="+returns);
                    MelonLogger.Msg("FOREST_REWRITE_CAVE_PORTAL_AUDIT cave="+(index+1)+" pass="+pass+" entrance=1 return=1");
                    if(pass==0){site.SurfaceChunk.IsForceLoaded=false;await Task.Delay(2500);}
                }
            }finally{ReleaseCave(top);top.IsForceLoaded=previousTop;site.SurfaceChunk.IsForceLoaded=previousSurface;}
        }
#endif
    }
}




