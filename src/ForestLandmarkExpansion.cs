using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Forests;
using Alta.Static;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void AddSupplementalSites(ForestGenerator owner,ForestGeneration forest,Node[] candidates,List<Landmark> sites,System.Random random)
        {
            // Small native camps only accept a 4–7m generation radius. They can sit
            // within larger forest clearings without inheriting the entire node radius.
            var families=new uint[]{114,114,115,137,87,111,114};
            int start=sites.Count,target=start+settings.LandmarkCount;
            foreach(var node in candidates){
                if(sites.Count>=target)break;
                if(caveSites.Any(c=>DistanceXZ(c.Surface,node.Position3d)<55))continue;
                if(sites.Any(s=>DistanceXZ(LandmarkPosition(s),node.Position3d)<220))continue;
                for(int attempt=0;attempt<families.Length;attempt++){
                    var piece=StaticEnvironmentPiece.Load(families[(sites.Count-start+attempt)%families.Length]);var core=piece?.Prefab as GenerationCore;if(core==null)continue;
                    float radius=Mathf.Clamp(node.Radius,core.MinimumRadius,core.MaximumRadius),footprint=Mathf.Max(10,radius+5);
                    if(!For(owner).Mask.Allows(node.Position.x,node.Position.y,settings.EdgeInset+PieceRadius(piece.Index)) || !SiteFits(owner,node,footprint))continue;
                    sites.Add(new Landmark{Node=node,Piece=piece,Radius=radius,Position=new Vector3(node.Position.x,For(owner).Terrain.GetHeightAtPosition(node.Position.x,node.Position.y),node.Position.y),Yaw=(float)random.NextDouble()*360,Seed=(uint)random.Next()});break;
                }
            }
            int small=0;var tentCamp=StaticEnvironmentPiece.Load(114);
            foreach(var node in candidates){
                if(small>=24)break;
                if(caveSites.Any(c=>DistanceXZ(c.Surface,node.Position3d)<55) || sites.Any(s=>DistanceXZ(LandmarkPosition(s),node.Position3d)<140))continue;
                if(!For(owner).Mask.Allows(node.Position.x,node.Position.y,settings.EdgeInset+PieceRadius(tentCamp.Index)))continue;
                if(!SiteFits(owner,node,11))continue;
                sites.Add(new Landmark{Node=node,Piece=tentCamp,Radius=6,Position=new Vector3(node.Position.x,For(owner).Terrain.GetHeightAtPosition(node.Position.x,node.Position.y),node.Position.y),Yaw=(float)random.NextDouble()*360,Seed=(uint)random.Next()});small++;
            }
            MelonLoader.MelonLogger.Msg("FOREST_REWRITE_LANDMARK_EXPANSION added="+(sites.Count-start)+" smallTentCamps="+small+" nativeTemplates=true");
        }
        static bool SiteFits(ForestGenerator owner,Node node,float radius)
        {
            if(LakeBlocks(owner,node.Position3d,radius+LakeBlendWidth)||TrailBlocks(owner,node.Position3d,radius))return false;
            if(!For(owner).Mask.Allows(node.Position.x,node.Position.y,radius+settings.EdgeInset))return false;
            if(owner.RiverGenerator!=null && owner.RiverGenerator.Distance(node.Position,true)<radius+6)return false;
            var terrain=For(owner).Terrain;float center=terrain.GetHeightAtPosition(node.Position.x,node.Position.y);
            for(int i=0;i<12;i++){float a=i*Mathf.PI/6;float y=terrain.GetHeightAndNormalAtPosition(node.Position.x+Mathf.Cos(a)*radius,node.Position.y+Mathf.Sin(a)*radius,out var normal);if(Mathf.Abs(y-center)>2.5f || normal.y<0.92f)return false;}
            return true;
        }
        static Vector3 LandmarkPosition(Landmark site){return site.Radius>0?site.Position:site.Node.Position3d;}
        static void OverrideLandmarkRadius(GenerationCore core,ref float radius)
        {
            foreach(var list in landmarks.Values)foreach(var site in list)
                if(site.Radius>0 && core.name.StartsWith(site.Piece.Prefab.name,StringComparison.Ordinal) && Vector3.Distance(core.transform.position,LandmarkPosition(site))<0.1f){radius=site.Radius;return;}
        }
    }
}

