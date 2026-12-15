#if FOREST_CLIENT
using System.Collections.Generic;
using System.Linq;
using Alta.Caves;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Built after the rock and all route colliders. The gallery and the
        // individual mine entrances have independent lifetimes and random streams.
        sealed class Grotto
        {
            readonly HollowArt art=new HollowArt();
            readonly System.Random rand;
            readonly int band;
            internal int Clumps { get; private set; }
            readonly Color[] shades={new Color(.16f,.83f,.91f),new Color(.94f,.32f,.74f),
                new Color(.62f,.43f,1),new Color(.17f,.95f,.65f)};
            internal Grotto(int seed,int region) { rand=new System.Random(seed);band=region; }
            float R(float a,float b)=>Mathf.Lerp(a,b,(float)rand.NextDouble());
            static Color Glow(Color c)=>HollowArt.Glow(c);

            // The same two regions of ATT's mushroom atlas cover every size.
            // Keep the shoulder and the rolled edge continuous right around the cap.
            void Cap(Vector3 p, float radius, Color hue, Quaternion rot, bool shelf)
            {
                int start=art.Mark;
                bool small=radius<.185f;
                int sides=small?7:radius<.34f || shelf?9:12;
                art.Skin=HollowSkin.Cap;
                art.CapFrame=Quaternion.Inverse(rot);
                art.CapCenter=p;
                art.CapRadius=radius;
                var crownTint=Glow(Color.Lerp(hue,Color.white,.16f));
                var velvet=Glow(Color.Lerp(hue,new Color(.19f,.09f,.32f),.21f));
                var rimTint=Glow(Color.Lerp(hue,new Color(.94f,.84f,.73f),.32f));
                var milk=Glow(Color.Lerp(hue,new Color(1,.92f,.79f),.67f));
                Vector3 V(int i,float scale,float lift)
                {
                    float a=(i%sides)*(2*Mathf.PI/sides);
                    float r=radius*scale*(1+.024f*Mathf.Sin(a*3));
                    float y=radius*(lift+.026f*scale*Mathf.Sin(2*a))*(shelf?.57f:1);
                    return p+rot*new Vector3(Mathf.Cos(a)*r,y,Mathf.Sin(a)*r);
                }
                var crown=V(0,0,small?.66f:.57f);
                var pit=V(0,0,-.24f);
                for(int i=0;i<sides;i++)
                {
                    art.Gills=false;
                    var u=V(i,.65f,.419f);var v=V(i+1,.65f,.419f);
                    var a=V(i,1,.048f);var b=V(i+1,1,.048f);
                    art.Tri(crown,v,u,Glow(hue));
                    art.Paint(art.Mark-3,crownTint);
                    if(radius>.34f && !shelf)
                    {
                        var m=V(i,.89f,.235f);var n=V(i+1,.89f,.235f);
                        art.Quad(u,v,n,m,Glow(hue));
                        u=m;v=n;
                    }
                    art.Quad(u,v,b,a,Glow(hue));
                    art.Paint(art.Mark-2,velvet);
                    art.Paint(art.Mark-1,velvet);
                    if(!small)
                    {
                        var c=V(i,.92f,-.105f);var d=V(i+1,.92f,-.105f);
                        art.Quad(a,b,d,c,velvet);
                        art.Paint(art.Mark-2,rimTint);
                        art.Paint(art.Mark-1,rimTint);
                        a=c;b=d;
                    }
                    art.Gills=true;
                    art.Tri(pit,a,b,rimTint);
                    art.Paint(art.Mark-3,milk);
                }
                art.Smooth(start,110f);
                art.Skin=HollowSkin.Plain;
            }

            // Both ends sit inside solids. Spend the saved end caps on a gentle
            // bend in the larger stems, with cool shade at the roots.
            void Stem(Vector3 root,Vector3 bend,Vector3 cap,float width,Color hue,bool small)
            {
                int from=art.Mark;
                int sides=small?5:width>.7f?7:6;
                var shade=Glow(Color.Lerp(hue,new Color(.27f,.29f,.34f),.71f));
                var middle=Glow(Color.Lerp(hue,new Color(.91f,.84f,.71f),.42f));
                var neck=Glow(Color.Lerp(hue,new Color(1,.96f,.85f),.73f));
                Vector3 Ring(int k)
                {
                    float angle=(k%sides)*(Mathf.PI*2/sides);
                    return new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*width;
                }
                for(int i=0;i<sides;i++)
                {
                    var u=Ring(i);var v=Ring(i+1);
                    var a=root+u*.167f;var b=root+v*.167f;
                    if(!small)
                    {
                        var c=bend+u*.115f;var d=bend+v*.115f;
                        art.Quad(a,c,d,b,shade);
                        art.Paint(art.Mark-3,middle);
                        art.Paint(art.Mark-2,middle);
                        a=c;b=d;
                    }
                    art.Quad(a,cap+u*.077f,cap+v*.077f,b,small?shade:middle);
                    art.Paint(art.Mark-3,neck);
                    art.Paint(art.Mark-2,neck);
                }
                art.Smooth(from,96f);
            }

            void Fern(Vector3 p,Vector3 dir,float height)
            {
                int from=art.Mark;
                for(int j=-1;j<=1;j++)
                {
                    var outwards=Quaternion.Euler(0,43*j,0)*dir;
                    float h=height*(j==0?1:.74f);
                    var along=outwards*(j==0?.49f:.78f)+Vector3.up*(j==0?1.03f:.62f);
                    art.Leaf(p,along*h,Vector3.Cross(Vector3.up,outwards)*(.147f*h),
                        (Vector3.up*.215f-outwards*.10f)*h,
                        j==0?new Color(.42f,.81f,.34f):new Color(.18f,.65f,.31f));
                }
                art.NearOnly(from);
            }
            internal void Colony(Vector3 foot,Vector3 towardPath,float size,int side,bool wild,Vector3 groundNormal)
            {
                // Anchor the moss and stem bases in the actual plane of the
                // ledge. Stems grow upward even where the ground slopes away.
                var up=Vector3.up;
                var slope=Quaternion.FromToRotation(up,groundNormal);
                var tangent=Vector3.Cross(up,towardPath);
                var hue=shades[(band+(side>0?1:0)+(Clumps%5==4?2:0))%4];
                var moss=foot+groundNormal*.028f*size;
                art.Skin=HollowSkin.Moss;
                art.Shade(foot,new Vector3(1.24f,1.28f,1.24f)*size,.76f);
                int baseStart=art.Mark;
                Vector3 Pad(int i,float r,float y)
                {
                    float a=(i%9)*(Mathf.PI*2/9);
                    float radial=r*(1+.065f*Mathf.Sin(3*a+side));
                    return moss+slope*new Vector3(.86f*radial*Mathf.Cos(a),y,.73f*radial*Mathf.Sin(a))*size;
                }
                var turf=new Color(.24f,.42f,.20f);
                var earth=new Color(.095f,.18f,.12f);
                for(int i=0;i<9;i++)
                {
                    var a=Pad(i,.75f,.165f);var b=Pad(i+1,.75f,.165f);
                    var c=Pad(i,1,-.15f);var d=Pad(i+1,1,-.15f);
                    art.Tri(Pad(0,0,.25f),b,a,turf);
                    art.Quad(a,b,d,c,turf);
                    art.Paint(art.Mark-2,earth);
                    art.Paint(art.Mark-1,earth);
                    if(wild)art.Tri(Pad(0,0,-.31f),c,d,earth);
                }
                art.Smooth(baseStart,72f);
                art.Skin=HollowSkin.Plain;
                int count=rand.Next(2,5);
                for(int j=0;j<count;j++)
                {
                    int start=art.Mark;
                    bool small=j>=2;
                    float sign=j%2==0?1:-1;
                    float scale=j==0?1:j==1?.61f:R(.26f,.4f);
                    float w=size*scale;
                    var offset=tangent*(j==0?0:sign*R(.345f,.465f))+towardPath*(small?R(.21f,.32f):0);
                    var root=moss+slope*offset*size;
                    var lean=(sign*tangent*.142f+towardPath*.092f)*w;
                    var bend=root+up*(w*.43f+size*.16f)+lean*.21f;
                    var cap=root+up*(w*.91f+size*.16f)+lean;
                    var rot=Quaternion.FromToRotation(up,(cap-bend).normalized);
                    var tint=Color.Lerp(hue,shades[(band+(side>0?2:3))%4],j*.055f);
                    Stem(root,bend,cap,w,tint,small);
                    Cap(cap,w*R(.395f,.495f),tint,rot,false);
                    if(small) art.NearOnly(start);
                }
                for(int i=0;i<2;i++)
                {
                    var dir=Quaternion.Euler(0,i*192-7,0)*towardPath;
                    Fern(moss+slope*dir*.555f*size,dir,size*R(.37f,.56f));
                }
                for(int i=0;i<(wild?5:4);i++)
                {
                    var p=foot+towardPath*R(.35f,1.44f)+tangent*R(-1.1f,1.1f)+up*R(.72f,2.65f);
                    art.Spore(p,R(.007f,.019f),R(0,1),new Color(1,.85f,.46f));
                }
                art.Spill(foot+up*.76f*size,hue,4.2f*size,.84f);
                Clumps++;
            }
            internal void Shelf(Vector3 wall,Vector3 inward)
            {
                var hue=shades[(1+band)%4];
                var rot=Quaternion.FromToRotation(Vector3.up,(Vector3.up+.14f*inward).normalized);
                Cap(wall+inward*.08f,.55f,hue,rot,true);
                Cap(wall+Vector3.Cross(inward,Vector3.up)*.35f-Vector3.up*.24f,.38f,hue,rot,true);
                art.Spill(wall+inward*.36f,hue,3,.55f);
            }
            internal void Finish(Transform parent,string name) { if(Clumps>0) art.Finish(parent,name); }
        }

        static void BuildHollowGrotto(HollowSite site)
        {
            var root=site.Root.transform;
            var ground=root.Find("Walk-in gallery/Graded footpath").GetComponent<MeshCollider>();
            var wall=root.Find("Market cavern/Connected cave shell").GetComponent<MeshCollider>();
            if(!ground || !wall) return;
            Physics.SyncTransforms();
            int count=0;
            for(int i=8;i<site.Route.Length-1;i++)
            {
                var garden=new Grotto(12371+i,0);
                Vector3 from=site.Route[i-1], delta=site.Route[i]-from;
                var across=Vector3.Cross(Vector3.up,delta).normalized;
                for(int side=-1;side<=1;side+=2)
                for(float d=side<0?1.4f:2.8f;d<delta.magnitude;d+=4.76f+1.43f*Mathf.Cos(i+d*side))
                {
                    var mid=from+delta.normalized*d;
                    var inward=-side*across;
                    var p=mid-inward*(3.02f+.48f*Mathf.Sin(d*2+i));
                    if(!ground.Raycast(new Ray(root.TransformPoint(p+Vector3.up*2),Vector3.down),out var h,4)) continue;
                    var foot=root.InverseTransformPoint(h.point);
                    garden.Colony(foot,inward,.53f+.67f*Mathf.Abs(Mathf.Sin(d+i)),side,false,root.InverseTransformDirection(h.normal));
                    if((int)d%3==0 && wall.Raycast(new Ray(root.TransformPoint(mid+Vector3.up*(1.85f+.35f*Mathf.Sin(d))),-inward),out var contact,6))
                        garden.Shelf(root.InverseTransformPoint(contact.point),inward);
                }
                garden.Finish(root,"Spore gallery "+i);
                count+=garden.Clumps;
            }
            MelonLogger.Msg($"REDWOODS_GROTTO colonies={count}");
        }

        static void BuildDepthsGrotto(DepthsFloor floor,int n)
        {
            // A bloom on leaving each camp, plus two quieter passages in each band.
            if(n%10!=1 && n%10!=4 && n%10!=8) return;
            var gen=floor.Generator;
            var root=floor.RouteMarkers;
            Vector3 along=RouteVector(gen.EntranceDirection).normalized;
            if(along.sqrMagnitude<.9f)return;
            var rocks=gen.GetComponentsInChildren<MarchingCubesChunkDisplay>()
                .Select(t=>t.GetComponent<MeshCollider>()).Where(c=>c && c.enabled && c.sharedMesh && !c.isTrigger).ToArray();
            var garden=new Grotto(unchecked(gen.Seed+n*167),(n-1)/10);
            var origin=RouteVector(gen.Entrance)+Vector3.up*(floor.Streamer.transform.position.y+.15f);
            var sideDir=Vector3.Cross(Vector3.up,along);
            int made=0;
            var offsets=new[]{2.98f,2.44f,3.58f,2.06f,4.29f};
            var used=new List<Vector3>();
            for(int k=0;k<40 && made<8;k++)
            {
                int sign=k%2==0?1:-1;
                Vector3 outward=sideDir*sign;
                float depth=1.35f+.64f*k;
                var p=origin+along*depth;
                if(Mathf.Abs(depth-6)<1.55f)continue;
                foreach(float lateral in offsets)
                {
                    var down=new Ray(p+outward*lateral,Vector3.down);
                    float distance=14.95f;
                    Vector3 foot=default,normal=Vector3.up;
                    foreach(var mesh in rocks)
                        if(mesh.bounds.IntersectRay(down) && mesh.Raycast(down,out var h,distance) && h.normal.y>.64f)
                        { distance=h.distance; foot=h.point; normal=h.normal; }
                    if(distance>=14.95f) continue;
                    float s=(n%10==1?.93f:.74f)+.115f*Mathf.Cos(k*2.86f);
                    if(lateral<2.2f)s*=.72f;
                    bool near=false;
                    foreach(var prev in used)if((foot-prev).sqrMagnitude<2.9f){near=true;break;}
                    if(near || Physics.CheckCapsule(foot+Vector3.up*.60f,foot+Vector3.up*(s*1.15f),
                        .368f,~0,QueryTriggerInteraction.Ignore))continue;
                    used.Add(foot);
                    garden.Colony(root.InverseTransformPoint(foot),root.InverseTransformDirection(-outward),s,sign,true,root.InverseTransformDirection(normal));
                    if(k%3==0 && Physics.Raycast(foot+Vector3.up*1.86f,outward,out var wall,1.55f,~0,QueryTriggerInteraction.Ignore)
                        && rocks.Contains(wall.collider) && Mathf.Abs(wall.normal.y)<.35f)
                        garden.Shelf(root.InverseTransformPoint(wall.point),root.InverseTransformDirection(-outward));
                    if(made==0 || (made==5 && n%10==1))
                    {
                        var lamp=new GameObject("Spore light").AddComponent<Light>();
                        lamp.transform.SetParent(root,false);
                        lamp.transform.position=foot+Vector3.up*.92f-outward*.32f;
                        lamp.type=LightType.Point;lamp.range=5.4f;lamp.intensity=.92f;lamp.shadows=LightShadows.None;
                        lamp.color=sign==1?new Color(1,.39f,.77f):new Color(.16f,.88f,1);
                    }
                    made++;break;
                }
            }
            garden.Finish(root,"Luminous grotto");
            MelonLogger.Msg($"FOREST_DEPTHS_GROTTO floor={n} colonies={made}");
        }
    }
}
#endif
