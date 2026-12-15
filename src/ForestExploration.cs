#if !FOREST_CLIENT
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
using Alta.Static;
using ATT.Saving;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        sealed class Landmark { public Node Node; public Edge Edge; public StaticEnvironmentPiece Piece; public float Yaw; public float Radius; public Vector3 Position; public uint Seed; public bool Feature, OriginalEncounter; }
        static readonly Dictionary<ForestGenerator,List<Landmark>> landmarks=new Dictionary<ForestGenerator,List<Landmark>>();
        static void ClearExploration(ForestGenerator owner) { landmarks.Remove(owner);if(states.Count==0)ClearForestCaves(); }
        static bool ExplorationClearing(ForestGenerator owner,Vector3 position,float padding)
        {
            var point=new Vector2(position.x,position.z);
            return LakeBlocks(owner,position,padding) || caveSites.Any(c=>Vector2.Distance(point,new Vector2(c.Surface.x,c.Surface.z))<40+padding) ||
                (landmarks.TryGetValue(owner,out var list)&&list.Any(p=>DistanceXZ(LandmarkPosition(p),position)<Mathf.Max(12,(p.Radius>0?p.Radius:p.Node.Radius)+5)+padding));
        }
        static bool ReservedExplorationPlacement(ForestGenerator owner,Vector3 position,float radius,object instruction)
        {
            // The layout already separates reserved landmarks from supplemental watchtowers.
            if(instruction is ForestGCoreInstruction&&landmarks.TryGetValue(owner,out var list)&&list.Any(p=>Vector3.Distance(LandmarkPosition(p),position)<0.1f&&Get<uint>(instruction,"contentId")==p.Piece.Index))return false;
            if(restoredStructures.TryGetValue(owner,out var towers)) {
                if(instruction is ForestGCoreInstruction && towers.Any(p=>Vector3.Distance(LandmarkPosition(p),position)<0.1f && Get<uint>(instruction,"contentId")==p.Piece.Index))return false;
                if(towers.Any(p=>Vector2.Distance(p.Node.Position,new Vector2(position.x,position.z))<12+Mathf.Min(radius,40)))return true;
            }
            return ExplorationClearing(owner,position,Mathf.Min(radius,40));
        }
        static void PlanExploration(ForestGenerator owner,ForestGeneration forest)
        {
            ExportWaterfallMap(owner);
            var terrain=For(owner).Terrain;
            var random=new System.Random(unchecked((int)forest.Seed+72541));
            var pieces=new[]{StaticEnvironmentPiece.Load(114),StaticEnvironmentPiece.Load(115),StaticEnvironmentPiece.Load(137)};
            var ordered=forest.Nodes.Skip(forest.Entrances.Count).Select(n=>new{Node=n,Key=random.Next()}).OrderBy(v=>v.Key).Select(v=>v.Node).ToArray();
            var selected=new List<Landmark>();
            ReserveOriginalEncounters(owner,forest,ordered,selected);
            AddFeaturedSites(owner,ordered,selected);
            int originalCount=selected.Count;
            foreach(var node in ordered) {
                if(selected.Count-originalCount>=settings.LandmarkCount)break;
                var piece=pieces[(selected.Count-originalCount)%pieces.Length];var core=piece.Prefab as GenerationCore;
                if(core==null||node.Radius<core.MinimumRadius||node.Radius>core.MaximumRadius)continue;
                float radius=Mathf.Max(12,core.MaximumRadius+5);
                if(LakeBlocks(owner,node.Position3d,radius+LakeBlendWidth)||TrailBlocks(owner,node.Position3d,radius))continue;
                if(!For(owner).Mask.Allows(node.Position.x,node.Position.y,PieceRadius(piece.Index)+settings.EdgeInset))continue;
                if(owner.RiverGenerator!=null&&owner.RiverGenerator.Distance(node.Position,true)<radius+6)continue;
                if(selected.Any(p=>DistanceXZ(LandmarkPosition(p),node.Position3d)<settings.LandmarkSpacing))continue;
                float center=terrain.GetHeightAtPosition(node.Position.x,node.Position.y);bool flat=true;
                for(int i=0;i<12;i++){float angle=i*Mathf.PI/6;float x=node.Position.x+Mathf.Cos(angle)*radius,z=node.Position.y+Mathf.Sin(angle)*radius;float y=terrain.GetHeightAndNormalAtPosition(x,z,out var normal);if(Mathf.Abs(y-center)>2.5f||normal.y<0.92f){flat=false;break;}}
                if(!flat)continue;
                selected.Add(new Landmark{Node=node,Piece=piece,Yaw=(float)random.NextDouble()*360,Seed=(uint)random.Next()});
            }
            // Add a barren camp on a safe clearing if its original rule had no candidate.
            foreach(uint pieceId in new uint[]{111}) {
                if(selected.Any(site=>site.Piece.Index==pieceId))continue;
                var piece=StaticEnvironmentPiece.Load(pieceId);var core=piece?.Prefab as GenerationCore;if(core==null)continue;
                foreach(var node in ordered) {
                    float radius=Mathf.Max(12,core.MaximumRadius+5);
                    if(LakeBlocks(owner,node.Position3d,radius+LakeBlendWidth)||TrailBlocks(owner,node.Position3d,radius))continue;
                    if(node.Radius<core.MinimumRadius||node.Radius>core.MaximumRadius||!For(owner).Mask.Allows(node.Position.x,node.Position.y,PieceRadius(piece.Index)+settings.EdgeInset))continue;
                    if(selected.Any(p=>DistanceXZ(LandmarkPosition(p),node.Position3d)<settings.LandmarkSpacing))continue;
                    if(owner.RiverGenerator!=null&&owner.RiverGenerator.Distance(node.Position,true)<radius+6)continue;
                    float center=terrain.GetHeightAtPosition(node.Position.x,node.Position.y);bool flat=true;
                    for(int i=0;i<12;i++){float angle=i*Mathf.PI/6;float y=terrain.GetHeightAndNormalAtPosition(node.Position.x+Mathf.Cos(angle)*radius,node.Position.y+Mathf.Sin(angle)*radius,out var normal);if(Mathf.Abs(y-center)>2.5f||normal.y<0.92f){flat=false;break;}}
                    if(!flat)continue;
                    selected.Add(new Landmark{Node=node,Piece=piece,Yaw=(float)random.NextDouble()*360,Seed=(uint)random.Next()});break;
                }
            }
            PlanForestCaves(owner,forest,ordered,selected);
            AddSupplementalSites(owner,forest,ordered,selected,random);
            landmarks[owner]=selected;
            var rows=new List<string>{"type,x,y,z,radius"};
            rows.AddRange(selected.Select(p=>{var at=LandmarkPosition(p);return FormattableString.Invariant($"{p.Piece.Prefab.name},{at.x},{at.y},{at.z},{(p.Radius>0?p.Radius:p.Node.Radius)}");}));
            File.WriteAllLines(System.IO.Path.Combine(directory,"landmarks.csv"),rows);
            MelonLogger.Msg("FOREST_REWRITE_LANDMARKS planned="+selected.Count+" requested="+settings.LandmarkCount);
            PlanForestCaves(owner,forest,ordered,selected);
        }
        static void AddLandmarkInstructions(ForestGenerator owner,LocationChunk chunk,ForestGeneration forest,InstructionSet instructions)
        {
            if(!landmarks.TryGetValue(owner,out var list))return;
            foreach(var site in list.Where(p=>chunk.Bounds.Contains(LandmarkPosition(p)))) {
                var position=LandmarkPosition(site);
                if(instructions.GetInstructions().OfType<ForestGCoreInstruction>().Any(i=>Get<uint>(i,"contentId")==site.Piece.Index && Vector3.Distance(Get<Vector3>(i,"position"),position)<0.1f))continue;
                instructions.Add(new ForestGCoreInstruction(site.Piece,site.Seed,position,Quaternion.Euler(0,site.Yaw,0),site.Edge==null?site.Node:null,site.Edge));
            }
        }
        static async Task AuditLandmarks(ForestGenerator owner)
        {
            if(!landmarks.TryGetValue(owner,out var sites))return;
            foreach(var site in sites.GroupBy(s=>s.Piece.Index).Select(g=>g.First())) {
                var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.Bounds.Contains(LandmarkPosition(site)));
                bool forced=chunk.IsForceLoaded;
                try {
                    var load=chunk.ForceLoad();if(await Task.WhenAny(load,Task.Delay(60000))!=load)throw new TimeoutException("Landmark audit: "+chunk.ChunkIdentifier);
                    await load;await Task.Delay(2000);WriteNativeContentAudit("landmark-content-"+site.Piece.Index+".csv",chunk);
                    var cores=UnityEngine.Object.FindObjectsOfType<GenerationCore>().Where(c=>c.name.StartsWith(site.Piece.Prefab.name,StringComparison.Ordinal)&&Vector3.Distance(c.transform.position,LandmarkPosition(site))<1).ToArray();
                    MelonLogger.Msg("FOREST_REWRITE_LANDMARK_AUDIT type="+site.Piece.Prefab.name+" chunk="+chunk.ChunkIdentifier+" instances="+cores.Length+" colliders="+cores.Sum(c=>c.GetComponentsInChildren<Collider>().Length)+" renderers="+cores.Sum(c=>c.GetComponentsInChildren<Renderer>().Length));
                }finally{chunk.IsForceLoaded=forced;}
            }
            if(settings.EnableForestCave)await AuditForestPortals();
        }
    }
}
#endif







