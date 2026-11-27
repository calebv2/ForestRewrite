using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Forests;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const int SurveyedForestSeed = 355373694;
        const float TrailHalfWidth = 2.65f;
        const float TrailBankWidth = 7f;
        const float TrailGrade = .18f;
        static readonly Vector3 ForestTrailExit = new Vector3(219f, 0f, 64f);

        sealed class TrailLayout
        {
            public Vector3[][] Tracks;
            public Vector3[] ExitTrack;
            public Vector2 Min, Max;
            public BaseRiverRoute.Grade Grade;
            public MountainTrailLayout Mountain;
            public MountainTrailLayout MountainBranch;
            public MountainTrailLayout PondTrail;
            public MountainTrailLayout RedwoodsTrail;
            public MountainTrailLayout MushroomTrail;
            public MountainTrailLayout SummitNorthReturn;
            public MountainTrailLayout SummitSouthReturn;
            public MountainTrailLayout EastTraverse;
            public MountainTrailLayout SoutheastUphill;
            public readonly List<MountainTrailLayout> AccessRamps = new List<MountainTrailLayout>();
            public TrailSignLayout Wayfinding;
            public readonly List<ForestMapBoardSite> MapBoards = new List<ForestMapBoardSite>();
#if FOREST_CLIENT
            public Color[] OriginalPaint;
            public RectInt PaintArea;
#endif
        }

        // The routes join the surveyed Plains entrance, Oak trail, and town clearing.
        static readonly Vector2[][] AccessWaypoints = {
            new[] { new Vector2(106.7f,35.3f),new Vector2(120,35),new Vector2(132,35),new Vector2(144,47),
                new Vector2(161,49),new Vector2(180,55),new Vector2(191,55.3f) },
            new[] { new Vector2(132,35),new Vector2(144,23),new Vector2(156,11),new Vector2(165,-3),new Vector2(171,-23),
                new Vector2(173,-36),new Vector2(177,-45),new Vector2(188,-49),new Vector2(193,-57),
                new Vector2(199,-63),new Vector2(197,-71),new Vector2(207,-85),new Vector2(217,-101),
                new Vector2(220,-117),new Vector2(220,-142),new Vector2(221,-165),new Vector2(228,-177),
                new Vector2(241,-184),new Vector2(252,-184),new Vector2(266,-177),new Vector2(277,-174),new Vector2(301,-173) }
        };

        static void ApplyForestTrail(ForestGenerator owner, int seed)
        {
            if (seed != SurveyedForestSeed) return;
            var state = For(owner);
            var layout = new TrailLayout();
            try
            {
                layout.Tracks = AccessWaypoints.Select(points => TrailProfile(state.Terrain, points)).ToArray();
                var main = layout.Tracks[0];
                var end = main[main.Length-1];
                layout.ExitTrack = TrailProfile(state.Terrain, new[] { new Vector2(end.x,end.z), new Vector2(ForestTrailExit.x,ForestTrailExit.z) });
                var points = layout.Tracks.SelectMany(track => track).Concat(layout.ExitTrack).ToArray();
                layout.Min = new Vector2(points.Min(p => p.x), points.Min(p => p.z));
                layout.Max = new Vector2(points.Max(p => p.x), points.Max(p => p.z));
                if (points.Skip(2).Any(p => !state.Mask.Contains(p.x,p.z) || LakeBlocks(owner,p,TrailHalfWidth+TrailBankWidth) || TownBlocks(owner,p,-.5f)))
                    throw new InvalidOperationException("The route falls outside this forest map or touches a building or its lake.");
                if (!state.Mask.Allows(ForestTrailExit.x, ForestTrailExit.z, TrailHalfWidth))
                    throw new InvalidOperationException("The woodland trail exit falls outside the forest or intersects other content.");

                layout.Grade = SurveyTrailGrade(state, layout);
                layout.Grade.Apply(state.Terrain.TerrainData);
                state.Trail = layout;
#if FOREST_CLIENT
                try { PaintForestTrail(state, layout); }
                catch (Exception error) { MelonLogger.Warning("FOREST_ACCESS_PAINT_FAILED: " + error.Message); }
#endif
                state.StaticKey = CacheHash(state.StaticKey + "|plains-trail0729");
                MelonLogger.Msg(FormattableString.Invariant($"FOREST_ACCESS_READY routes={layout.Tracks.Length} cut={layout.Grade.Cut:F2}m fill={layout.Grade.Fill:F2}m"));
            }
            catch (Exception error)
            {
                ReleaseForestTrail(owner);
                MelonLogger.Warning("FOREST_ACCESS_SKIPPED: " + error.Message);
                return;
            }
            ApplyMountainTrail(owner, seed, layout);
            ApplyTrailSigns(owner, layout);
            PlanForestMapBoards(owner, layout);
        }

        static Vector3[] TrailProfile(TerrainInfo terrain, Vector2[] waypoints)
        {
            var points = new List<Vector3>();
            var distance = new List<float>();
            for (int i = 0; i < waypoints.Length - 1; i++)
            {
                var start = waypoints[i];
                var end = waypoints[i+1];
                int divisions = Mathf.CeilToInt(Vector2.Distance(start,end)/2.5f);
                for (int j = 0; j < divisions; j++) AddPoint(Vector2.Lerp(start,end,j/(float)divisions));
            }
            AddPoint(waypoints[waypoints.Length-1]);

            float first = points[0].y, last = points[points.Count-1].y;
            float length = distance[distance.Count-1];
            if (Mathf.Abs(last-first) > length*TrailGrade) throw new InvalidOperationException("Trail endpoints are too far apart vertically.");
            var track = points.ToArray();
            for (int i = 1; i < track.Length-1; i++)
            {
                float radius = TrailGrade*(distance[i]-distance[i-1]);
                float endRadius = TrailGrade*(length-distance[i]);
                float min = Mathf.Max(track[i-1].y-radius,last-endRadius);
                float max = Mathf.Min(track[i-1].y+radius,last+endRadius);
                float smoothed = points.Skip(Math.Max(0,i-2)).Take(Math.Min(points.Count-1,i+2)-Math.Max(0,i-2)+1).Average(p=>p.y);
                track[i].y = Mathf.Clamp(smoothed,min,max);
            }
            return track;

            void AddPoint(Vector2 point)
            {
                var world = new Vector3(point.x,terrain.GetHeightAtPosition(point.x,point.y),point.y);
                distance.Add(points.Count==0?0:distance[distance.Count-1]+Vector2.Distance(point,new Vector2(points[points.Count-1].x,points[points.Count-1].z)));
                points.Add(world);
            }
        }

        static float TrailDistance(TrailLayout trail,float x,float z,out float height,bool includeExit=false)
        {
            float best = float.PositiveInfinity;
            float level = 0;
            foreach (var track in trail.Tracks) Measure(track);
            if (includeExit) Measure(trail.ExitTrack);
            height = level;
            return Mathf.Sqrt(best);

            void Measure(Vector3[] track)
            {
                for (int i=1;i<track.Length;i++)
                {
                    var a=track[i-1]; var b=track[i];
                    float dx=b.x-a.x,dz=b.z-a.z;
                    float t=Mathf.Clamp01(((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz));
                    float ox=x-a.x-t*dx,oz=z-a.z-t*dz;
                    float distance=ox*ox+oz*oz;
                    if(distance>=best)continue;
                    best=distance;
                    level=Mathf.Lerp(a.y,b.y,t);
                }
            }
        }

        static bool TrailBlocks(ForestGenerator owner,Vector3 point,float padding=0)
        {
            var trail=For(owner).Trail;
            if (trail == null) return false;
            float space=TrailHalfWidth+padding;
            if (point.x>=trail.Min.x-space && point.x<=trail.Max.x+space &&
                point.z>=trail.Min.y-space && point.z<=trail.Max.y+space &&
                TrailDistance(trail,point.x,point.z,out _,includeExit:true)<=space) return true;
            foreach (var ramp in trail.AccessRamps)
                if (MountainTrackBlocks(ramp, point, padding)) return true;
            if (TrailSignsBlock(trail.Wayfinding, point, padding) || ForestMapBoardBlocks(trail,point,padding)) return true;
            return MountainTrackBlocks(trail.Mountain, point, padding) ||
                MountainTrackBlocks(trail.MountainBranch, point, padding) ||
                MountainTrackBlocks(trail.PondTrail, point, padding) ||
                MountainTrackBlocks(trail.RedwoodsTrail, point, padding) ||
                MountainTrackBlocks(trail.MushroomTrail, point, padding) ||
                MountainTrackBlocks(trail.SummitNorthReturn, point, padding) ||
                MountainTrackBlocks(trail.SummitSouthReturn, point, padding) ||
                MountainTrackBlocks(trail.EastTraverse, point, padding) ||
                MountainTrackBlocks(trail.SoutheastUphill, point, padding);
        }

        static BaseRiverRoute.Grade SurveyTrailGrade(State state,TrailLayout trail)
        {
            var terrain=state.Terrain;
            float margin=TrailHalfWidth+TrailBankWidth+2;
            Vector3 origin=terrain.Offset, scale=terrain.Unit;
            int x0=Mathf.FloorToInt((trail.Min.x-margin-origin.x)/scale.x), z0=Mathf.FloorToInt((trail.Min.y-margin-origin.z)/scale.z);
            int x1=Mathf.CeilToInt((trail.Max.x+margin-origin.x)/scale.x), z1=Mathf.CeilToInt((trail.Max.y+margin-origin.z)/scale.z);
            var before=terrain.TerrainData.GetHeights(x0,z0,x1-x0+1,z1-z0+1);
            var after=(float[,])before.Clone();
            float cut=0,fill=0;
            for(int z=0;z<after.GetLength(0);z++)
            for(int x=0;x<after.GetLength(1);x++)
            {
                float wx=origin.x+(x0+x)*scale.x,wz=origin.z+(z0+z)*scale.z;
                if(!state.Mask.Contains(wx,wz) || state.Town?.Buildings.Any(building=>building.EdgeDistance(wx,wz)<0)==true)continue;
                float border=(float)state.Mask.BorderDistance(wx,wz);
                // Grade the opening into the woods while keeping its native ground texture.
                float distance=TrailDistance(trail,wx,wz,out float level,includeExit:true);
                if(distance>=TrailHalfWidth+TrailBankWidth)continue;
                float weight=(1-Mathf.SmoothStep(0,1,(distance-TrailHalfWidth)/TrailBankWidth))*Mathf.SmoothStep(0,1,border/4);
                float adjustment=(level-origin.y-before[z,x]*scale.y)*weight;
                cut=Mathf.Max(cut,-adjustment); fill=Mathf.Max(fill,adjustment);
                after[z,x]+=adjustment/scale.y;
            }
            if(Mathf.Max(cut,fill)>9f)throw new InvalidOperationException($"Trail grading exceeds the surveyed banks (cut={cut:F1}m, fill={fill:F1}m).");
            return new BaseRiverRoute.Grade(x0,z0,before,after,cut,fill);
        }

        static void ReleaseForestTrail(ForestGenerator owner)
        {
            if(!states.TryGetValue(owner,out var state) || state.Trail==null)return;
            var trail=state.Trail;
            ReleaseTrailSigns(trail.Wayfinding);
            for (int i = trail.AccessRamps.Count - 1; i >= 0; i--) ReleaseMountainTrail(state, trail.AccessRamps[i]);
            ReleaseMountainTrail(state, trail.SoutheastUphill);
            ReleaseMountainTrail(state, trail.EastTraverse);
            ReleaseMountainTrail(state, trail.SummitSouthReturn);
            ReleaseMountainTrail(state, trail.SummitNorthReturn);
            ReleaseMountainTrail(state, trail.MushroomTrail);
            ReleaseMountainTrail(state, trail.RedwoodsTrail);
            ReleaseMountainTrail(state, trail.PondTrail);
            ReleaseMountainTrail(state, trail.MountainBranch);
            ReleaseMountainTrail(state, trail.Mountain);
#if FOREST_CLIENT
            if(trail.OriginalPaint!=null)
            {
                var a=trail.PaintArea;
                state.Terrain.Splat.SetPixels(a.x,a.y,a.width,a.height,trail.OriginalPaint);
                state.Terrain.Splat.Apply(false,false);
            }
#endif
            if(state.Terrain?.TerrainData!=null)trail.Grade.Restore(state.Terrain.TerrainData);
            state.Trail=null;
        }

#if FOREST_CLIENT
        static void PaintForestTrail(State state,TrailLayout trail)
        {
            var terrain=state.Terrain;
            var texture=terrain.Splat;
            Vector3 origin=terrain.Offset,step=terrain.Unit*2;
            float margin=TrailHalfWidth+3;
            int x0=Mathf.FloorToInt((trail.Min.x-margin-origin.x)/step.x), z0=Mathf.FloorToInt((trail.Min.y-margin-origin.z)/step.z);
            int x1=Mathf.CeilToInt((trail.Max.x+margin-origin.x)/step.x), z1=Mathf.CeilToInt((trail.Max.y+margin-origin.z)/step.z);
            trail.PaintArea=new RectInt(x0,z0,x1-x0+1,z1-z0+1);
            var a=trail.PaintArea;
            trail.OriginalPaint=texture.GetPixels(a.x,a.y,a.width,a.height);
            var paint=(Color[])trail.OriginalPaint.Clone();
            for(int z=0;z<a.height;z++)
            for(int x=0;x<a.width;x++)
            {
                float wx=origin.x+(x+a.x)*step.x,wz=origin.z+(z+a.y)*step.z;
                if(!state.Mask.Contains(wx,wz))continue;
                float distance=TrailDistance(trail,wx,wz,out _);
                if(distance>=TrailHalfWidth+1.5f)continue;
                int i=z*a.width+x;
                float foot=1-Mathf.SmoothStep(0,1,(distance-TrailHalfWidth+.35f)/1.85f);
                // Layer 5 is the game's native dirt path layer.
                paint[i]=new Color(5/255f,paint[i].b<.5f?paint[i].r:paint[i].g,1-foot,paint[i].a);
            }
            texture.SetPixels(a.x,a.y,a.width,a.height,paint);
            texture.Apply(false,false);
        }

#endif
    }
}
