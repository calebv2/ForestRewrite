using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Static;
using Alta.Networking;
using MelonLoader;
using UnityEngine;
namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void AddFeaturedSites(ForestGenerator owner,Node[] candidates,List<Landmark> sites)
        {
            for(int pass=0;pass<2;pass++)foreach(uint id in new uint[]{138,86,115,130}){
                var piece=StaticEnvironmentPiece.Load(id);var core=piece.Prefab as GenerationCore;
                int target=id==130?3:6;
                for(int i=sites.Count(s=>s.Piece.Index==id);i<target;i++){
                    Node best=null;float bestScore=-1;
                    foreach(var node in candidates){
                        float footprint=pass==0?Mathf.Max(25,core.MaximumRadius+12):Mathf.Max(12,core.MaximumRadius+4);
                        if(!For(owner).Mask.Allows(node.Position.x,node.Position.y,settings.EdgeInset+PieceRadius(id)))continue;
                        if(caveSites.Any(c=>DistanceXZ(c.Surface,node.Position3d)<100)||sites.Any(s=>DistanceXZ(LandmarkPosition(s),node.Position3d)<100))continue;
                        if(!(pass==0?SiteFits(owner,node,footprint):FeatureSiteFits(owner,node,footprint)))continue;
                        if(id==138&&For(owner).Terrain.GetHeightAtPosition(node.Position.x,node.Position.y)<65)continue;
                        float distance=sites.Where(s=>s.Piece.Index==id).Select(s=>DistanceXZ(LandmarkPosition(s),node.Position3d)).DefaultIfEmpty(10000).Min();
                        if(distance<450)continue;
                        if(distance>bestScore){best=node;bestScore=distance;}
                    }
                    if(best==null)break;
                    var p=new Vector3(best.Position.x,For(owner).Terrain.GetHeightAtPosition(best.Position.x,best.Position.y),best.Position.y);
                    var site=new Landmark{Node=best,Piece=piece,Radius=Mathf.Clamp(id==138?18:id==86?16:8,core.MinimumRadius,core.MaximumRadius),Position=p,Yaw=(best.Index*137)%360,Seed=unchecked((uint)(best.Index*7919+id*109)),Feature=true};
                    sites.Add(site);
                }
                if(pass==1)MelonLogger.Msg("FOREST_REWRITE_FEATURE_PLAN type="+core.name+" count="+sites.Count(s=>s.Piece.Index==id)+" target="+target);
            }
            File.WriteAllLines(System.IO.Path.Combine(directory,"featured-landmarks.csv"),new[]{"type,x,y,z,radius"}.Concat(sites.Where(s=>s.Feature || (s.OriginalEncounter && (s.Piece.Index==86 || s.Piece.Index==115 || s.Piece.Index==130 || s.Piece.Index==138))).Select(s=>FormattableString.Invariant($"{s.Piece.Prefab.name},{s.Position.x},{s.Position.y},{s.Position.z},{s.Radius}"))));
        }
        static bool FeatureSiteFits(ForestGenerator owner,Node node,float radius)
        {
            if(LakeBlocks(owner,node.Position3d,radius+LakeBlendWidth)||TrailBlocks(owner,node.Position3d,radius))return false;
            if(owner.RiverGenerator!=null&&owner.RiverGenerator.Distance(node.Position,true)<radius+10)return false;
            var terrain=For(owner).Terrain;float center=terrain.GetHeightAtPosition(node.Position.x,node.Position.y);
            for(int i=0;i<16;i++){float a=i*Mathf.PI/8;float y=terrain.GetHeightAndNormalAtPosition(node.Position.x+Mathf.Cos(a)*radius,node.Position.y+Mathf.Sin(a)*radius,out var normal);if(Mathf.Abs(y-center)>8||normal.y<0.75f)return false;}
            return true;
        }
        static bool IsFeaturedCore(GenerationCore core)
        {
            return landmarks.Values.SelectMany(s=>s).Any(s=>(s.Feature||s.OriginalEncounter)&&core.name.StartsWith(s.Piece.Prefab.name,StringComparison.Ordinal)&&Vector3.Distance(core.transform.position,s.Position)<0.1f);
        }
        static bool IsPlannedWellCore(GenerationCore core)
        {
            // Native Well GCore carves a 20m shaft in a 4m radius. Without this,
            // the crank/rope can exist while the ground seals the water opening.
            return landmarks.Values.SelectMany(s=>s).Any(s=>s.Piece.Index==87 &&
                core.name.StartsWith(s.Piece.Prefab.name,StringComparison.Ordinal) &&
                Vector3.Distance(core.transform.position,LandmarkPosition(s))<0.1f);
        }
        static void ExportWaterfallMap(ForestGenerator owner)
        {
            var river=owner.RiverGenerator?.TryGetGenerated(false);if(river==null)return;
            var falls=river.Waterfalls.Where(w=>For(owner).Mask.Allows(w.Top.Position.x,w.Top.Position.y,30)&&For(owner).Mask.Allows(w.Bottom.Position.x,w.Bottom.Position.y,30));
            File.WriteAllLines(System.IO.Path.Combine(directory,"waterfalls.csv"),new[]{"type,x,y,z,height"}.Concat(falls.Select(w=>FormattableString.Invariant($"Waterfall,{w.Top.Position3d.x},{w.Top.Position3d.y},{w.Top.Position3d.z},{w.Height}"))));
        }
#if !FOREST_CLIENT
        static async Task AuditWells(ForestGenerator owner)
        {
            var rows=new List<string>{"x,y,z,groundDrop,staticRenderers,staticColliders,dynamicWell"};
            foreach(var site in landmarks[owner].Where(s=>s.Piece.Index==87)){
                var position=LandmarkPosition(site);
                var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.Bounds.Contains(position));bool held=chunk.IsForceLoaded;
                try{
                    await chunk.ForceLoad();await Task.Delay(1500);
                    var core=UnityEngine.Object.FindObjectsOfType<GenerationCore>().FirstOrDefault(c=>c.name.StartsWith("Well GCore",StringComparison.Ordinal)&&Vector3.Distance(c.transform.position,position)<1);
                    if(core==null)throw new InvalidOperationException("Well static core missing at "+position);
                    float drop=position.y-For(owner).Terrain.GetHeightAtPosition(position.x,position.z);
                    string cleanup=System.IO.Path.Combine(directory,"RepairWellAuditDuplicate.once");
                    if(File.Exists(cleanup)&&DistanceXZ(position,new Vector3(751.4818f,0,-165.6496f))<.1f){
                        var matches=UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Where(e=>
                            System.Text.RegularExpressions.Regex.Replace(e.Prefab?.name??e.name,@"^\d+ - |\(Clone\)$","")=="Water Well Dynamic" && Vector3.Distance(e.transform.position,position)<.1f).OrderBy(e=>e.Identifier).ToArray();
                        if(matches.Length>2)throw new InvalidOperationException("Unexpected duplicate well count; no cleanup performed.");
                        if(matches.Length==2){matches[1].SceneDestroy();await Task.Yield();await chunk.Save();MelonLogger.Msg("FOREST_REWRITE_WELL_AUDIT_DUPLICATE_REMOVED count=1");}
                        File.Delete(cleanup);
                    }
                    bool dynamicWell=HasWellMechanism(position);
                    WriteNativeContentAudit("well-content-"+site.Node.Index+".csv",chunk);
                    rows.Add(FormattableString.Invariant($"{position.x},{position.y},{position.z},{drop},{core.GetComponentsInChildren<Renderer>().Length},{core.GetComponentsInChildren<Collider>().Length},{dynamicWell}"));
                    MelonLogger.Msg("FOREST_REWRITE_WELL_AUDIT position="+position+" groundDrop="+drop+" dynamic="+dynamicWell);
                    if(!dynamicWell)throw new InvalidOperationException("Well water mechanism missing at "+position);
                    if(drop<5)throw new InvalidOperationException("Well shaft is still sealed at "+position);
                }finally{chunk.IsForceLoaded=held;File.WriteAllLines(System.IO.Path.Combine(directory,"well-audit.csv"),rows);}
            }
        }
        static async Task AuditFeaturedSites(ForestGenerator owner)
        {
            var river=owner.RiverGenerator?.TryGetGenerated(false);
            if(river!=null){
                var falls=river.Waterfalls.Where(w=>For(owner).Mask.Allows(w.Top.Position.x,w.Top.Position.y,30)&&For(owner).Mask.Allows(w.Bottom.Position.x,w.Bottom.Position.y,30)).ToArray();
                File.WriteAllLines(System.IO.Path.Combine(directory,"waterfalls.csv"),new[]{"type,x,y,z,height"}.Concat(falls.Select(w=>FormattableString.Invariant($"Waterfall,{w.Top.Position3d.x},{w.Top.Position3d.y},{w.Top.Position3d.z},{w.Height}"))));
                MelonLogger.Msg("FOREST_REWRITE_WATERFALL_AUDIT nativeInside="+falls.Length+" total="+river.Waterfalls.Count());
            }
            foreach(var site in landmarks[owner].Where(s=>s.Feature)){
                var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.Bounds.Contains(site.Position));bool held=chunk.IsForceLoaded;
                try{
                    await chunk.ForceLoad();await Task.Delay(2500);
                    var core=UnityEngine.Object.FindObjectsOfType<GenerationCore>().FirstOrDefault(c=>c.name.StartsWith(site.Piece.Prefab.name,StringComparison.Ordinal)&&Vector3.Distance(c.transform.position,site.Position)<1);
                    if(core==null)throw new InvalidOperationException("Missing feature "+site.Piece.Prefab.name+" at "+site.Position);
                    var entities=UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Where(e=>e.Chunk==chunk&&e.Prefab!=null).ToArray();
                    if(site.Piece.Index==138&&!entities.Any(e=>e.Prefab.name.Contains("Descent Shaft Gcore Elevator Dynamic")))throw new InvalidOperationException("Shaft elevator missing");
                    float ground=For(owner).Terrain.GetHeightAtPosition(site.Position.x,site.Position.z);
                    if(site.Piece.Index==138&&site.Position.y-ground<40)throw new InvalidOperationException("Shaft terrain not open: "+(site.Position.y-ground));
                    WriteNativeContentAudit("feature-"+site.Piece.Index+"-"+site.Node.Index+".csv",chunk);
                    MelonLogger.Msg("FOREST_REWRITE_FEATURE_AUDIT type="+core.name+" node="+site.Node.Index+" groundDrop="+(site.Position.y-ground)+" colliders="+core.GetComponentsInChildren<Collider>().Length);
                }finally{chunk.IsForceLoaded=held;}
            }
            MelonLogger.Msg("FOREST_REWRITE_FEATURE_AUDIT_COMPLETE");
        }
#endif
    }
}




