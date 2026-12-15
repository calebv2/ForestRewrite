using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
#if FOREST_CLIENT
    // The floor streamer destroys the route object on reload. Free its generated
    // mesh as well. The shared material lives for the lifetime of the mod.
    internal sealed class HollowBatch : MonoBehaviour
    {
        internal Mesh Geometry;
        internal Texture2D Shadow;
        void OnDestroy() { if(Geometry) Destroy(Geometry); if(Shadow) Destroy(Shadow); }
    }
#endif
    public sealed partial class ForestRewriteMod
    {
        sealed partial class HollowArt
        {
            internal static BoxCollider Collider(Transform parent,string name,Vector3 center,Vector3 size,int layer,Quaternion rotation=default)
            {
                var obj = new GameObject(name) { layer=layer };
                obj.transform.SetParent(parent,false);
                obj.transform.localPosition=center;
                if(!rotation.Equals(default(Quaternion))) obj.transform.localRotation=rotation;
                var box=obj.AddComponent<BoxCollider>();
                box.size=size;
                return box;
            }
#if FOREST_CLIENT
            static Material finish;
            readonly List<Vector3> points=new List<Vector3>();
            readonly List<Color32> colors=new List<Color32>();
            readonly List<int> faces=new List<int>();
            readonly List<Vector4> lighting=new List<Vector4>();
            readonly List<(Vector3 pos,Color color,float radius,float power)> lamps=new List<(Vector3,Color,float,float)>();
            float phase;
            internal static Color Glow(Color c) { c.a=.70f; return c; }
            internal int Mark => points.Count;
            internal void Paint(int vertex,Color tint) => colors[vertex]=tint;
            readonly List<(int start,int end,float cosine)> rounded=new List<(int,int,float)>();
            readonly List<(int start,int end)> fine=new List<(int,int)>();
            internal void NearOnly(int start) { if(start<Mark) fine.Add((start,Mark)); }
            internal void Smooth(int start,float angle)
            {
                if(start<Mark)rounded.Add((start,Mark,Mathf.Cos(angle*Mathf.Deg2Rad)));
            }

            // Keep UV seams and hard end grain. Only share lighting within the
            // current part so adjacent planks and overlapping rocks stay distinct.
            void RoundNormals(Vector3[] normals)
            {
                var heads=new Dictionary<Vector3Int,int>();
                var links=new int[128];
                var sums=new Vector3[128];
                foreach(var range in rounded)
                {
                    int n=range.end-range.start;
                    if(n>links.Length)
                    {
                        int capacity=Mathf.NextPowerOfTwo(n);
                        links=new int[capacity]; sums=new Vector3[capacity];
                    }
                    heads.Clear();
                    for(int i=0;i<n;i++)
                    {
                        var key=Vector3Int.RoundToInt(points[range.start+i]*4096f);
                        heads.TryGetValue(key,out int head);
                        links[i]=head-1; heads[key]=i+1;
                        var normal=normals[range.start+i];
                        sums[i]=normal;
                        for(int j=links[i];j>=0;j=links[j])
                        {
                            var other=normals[range.start+j];
                            if(Vector3.Dot(normal,other)<range.cosine) continue;
                            sums[i]+=other; sums[j]+=normal;
                        }
                    }
                    for(int i=0;i<n;i++)normals[range.start+i]=sums[i].normalized;
                }
            }
            internal void Spill(Vector3 position,Color tint,float range,float power) => lamps.Add((position,tint,range,power));
            void Point(Vector3 p,Color c)
            {
                if(c.a!=.7f && c.a!=.06f) c.a=1;
                points.Add(p); colors.Add(c); lighting.Add(new Vector4(0,0,0,phase));
            }
            internal void Tri(Vector3 a,Vector3 b,Vector3 c,Color tint)
            {
                int i=points.Count;
                Point(a,tint);Point(b,tint);Point(c,tint);
                Map(i,3);
                faces.Add(i);faces.Add(i+1);faces.Add(i+2);
            }
            internal void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Color tint)
            {
                int i=points.Count;
                Point(a,tint);Point(b,tint);Point(c,tint);Point(d,tint);
                Map(i,4);
                faces.Add(i);faces.Add(i+1);faces.Add(i+2);
                faces.Add(i);faces.Add(i+2);faces.Add(i+3);
            }
            internal void Box(Vector3 center,Vector3 size,Color c,Quaternion rotation=default,
                bool openTop=false,bool openBottom=false,bool openBack=false,bool openFront=false)
            {
                if(rotation.Equals(default(Quaternion))) rotation=Quaternion.identity;
                Vector3 x=rotation*Vector3.right*(size.x*.5f), y=rotation*Vector3.up*(size.y*.5f), z=rotation*Vector3.forward*(size.z*.5f);
                void Face(Vector3 offset,Vector3 u,Vector3 v)
                {
                    var p=center+offset;
                    Quad(p-u-v,p+u-v,p+u+v,p-u+v,c);
                }
                Face(x,y,z);Face(-x,z,y);
                if(!openTop)Face(y,z,x);
                if(!openBottom)Face(-y,x,z);
                if(!openFront)Face(z,x,y);
                if(!openBack)Face(-z,y,x);
            }
            // Eight-sided section around the longest axis. A single chamfer
            // catches the lantern light on exposed timber without extra edge loops.
            internal void BevelBox(Vector3 center,Vector3 size,Color tint,float bevel,Quaternion rotation=default)
            {
                if(rotation.Equals(default(Quaternion))) rotation=Quaternion.identity;
                int k=size.x>size.y ? (size.x>size.z?0:2) : (size.y>size.z?1:2);
                int u=(k+1)%3,v=(k+2)%3;
                float x=size[u]*.5f,y=size[v]*.5f,z=size[k]*.5f;
                float b=Mathf.Min(bevel,.8f*Mathf.Min(x,y));
                Vector3 At(float a,float h)
                {
                    var p=Vector3.zero;p[u]=a;p[v]=h;
                    return center+rotation*p;
                }
                var axis=Vector3.zero;axis[k]=z;axis=rotation*axis;
                var rim=new[]{At(x-b,-y),At(x,-y+b),At(x,y-b),At(x-b,y),At(-x+b,y),At(-x,y-b),At(-x,-y+b),At(-x+b,-y)};
                int start=Mark;
                for(int i=0;i<8;i++)
                {
                    var a=rim[i];var c=rim[(i+1)%8];
                    Quad(a-axis,c-axis,c+axis,a+axis,tint);
                    if(i==0||i==7)continue;
                    Tri(rim[0]+axis,a+axis,c+axis,tint);
                    Tri(rim[0]-axis,c-axis,a-axis,tint);
                }
                Smooth(start,50);
            }
            internal void Beam(Vector3 a,Vector3 b,float width,float height,Color c,bool openEnds=false)
            {
                var d=b-a;
                if(d.sqrMagnitude<1e-9f)return;
                Box((a+b)*.5f,new Vector3(width,height,d.magnitude),c,
                    Quaternion.LookRotation(d,Mathf.Abs(d.normalized.y)>.9999f?Vector3.forward:Vector3.up),
                    openBack:openEnds,openFront:openEnds);
            }
            internal void Rod(Vector3 a,Vector3 b,float r1,float r2,Color c,int sides=8)
            {
                var n=(b-a).normalized;
                if(n==Vector3.zero) return;
                int start=Mark;
                float r=Mathf.Max(r1,r2);
                sides=Math.Min(sides,r<.052f?4:r<.12f?5:r<.25f?7:9);
                bool open=Skin==HollowSkin.Rope && r<.095f;
                // Flat fasteners are only seen from the top. Drop buried shafts.
                bool stud=Skin==HollowSkin.Iron && r<=.045f && (b-a).sqrMagnitude<.00045f && n.y>.8f;
                var u=Vector3.Cross(n,Mathf.Abs(n.y)>.94f?Vector3.forward:Vector3.up).normalized;
                var v=Vector3.Cross(n,u);
                Vector3 p=u;
                for(int i=1;i<=sides;i++)
                {
                    float angle=i*(Mathf.PI*2/sides);
                    var q=u*Mathf.Cos(angle)+v*Mathf.Sin(angle);
                    if(!open && i>1 && i<sides)
                    {
                        if(!stud && r1>0)Tri(a+u*r1,a+q*r1,a+p*r1,c);
                        if(r2>0)Tri(b+u*r2,b+p*r2,b+q*r2,c);
                    }
                    if(stud){p=q;continue;}
                    if(r1<=0) Tri(a,b+q*r2,b+p*r2,c);
                    else if(r2<=0) Tri(a+p*r1,a+q*r1,b,c);
                    else Quad(a+p*r1,a+q*r1,b+q*r2,b+p*r2,c);
                    p=q;
                }
                if(stud)NearOnly(start);
                else if(Skin==HollowSkin.Wood || Skin==HollowSkin.Rope || Skin==HollowSkin.Iron)
                    Smooth(start,sides==4 && open?94f:79f);
            }
            internal void Gem(Vector3 center,Vector3 radii,Color c,int sides=7)
            {
                sides=Math.Min(sides,radii.sqrMagnitude<.31f?5:7);
                Vector3 PointOnRing(float angle,float y,float r) => center+Vector3.Scale(radii,new Vector3(r*Mathf.Cos(angle),y,r*Mathf.Sin(angle)));
                for(int i=0;i<sides;i++)
                {
                    float step=Mathf.PI*2/sides, a=i*step;
                    var p=PointOnRing(a,-.34f,1);var q=PointOnRing(a+step,-.34f,1);
                    if(radii.sqrMagnitude<.4f && Skin!=HollowSkin.Rock)
                    {
                        Tri(p,q,center-Vector3.up*radii.y,c);
                        Tri(p,center+Vector3.up*radii.y,q,c);
                        continue;
                    }
                    var r=PointOnRing(a+.16f,.43f,.86f);var s=PointOnRing(a+.16f+step,.43f,.86f);
                    Tri(p,q,center-Vector3.up*radii.y,c);
                    Quad(p,r,s,q,c);
                    Tri(r,center+Vector3.up*radii.y,s,c);
                }
            }
            internal void Spore(Vector3 p,float radius,float seed,Color tint)
            {
                phase=seed;
                tint.a=.06f;
                var a=p+Vector3.up*radius;
                var b=p-Vector3.up*radius;
                var x=Vector3.right*radius; var z=Vector3.forward*radius;
                var q=p+x;
                for(int i=0;i<4;i++)
                {
                    var r=p+(i==0?z:i==1?-x:i==2?-z:x);
                    Tri(a,r,q,tint);Tri(b,q,r,tint);
                    q=r;
                }
                phase=0;
            }
            internal void Lantern(Vector3 center,float scale)
            {
                var previous=Skin;
                Skin=HollowSkin.Iron;
                var bronze=new Color(.31f,.19f,.11f);
                var rim=new Color(.58f,.35f,.145f);
                var amber=Glow(new Color(1,.69f,.22f));
                Vector3 At(float y)=>center+Vector3.up*(y*scale);
                Rod(At(-.18f),At(.14f),.103f*scale,.143f*scale,amber,6);
                Rod(At(-.23f),At(-.17f),.094f*scale,.145f*scale,bronze,6);
                Rod(At(.13f),At(.16f),.17f*scale,.17f*scale,rim,6);
                Rod(At(.16f),At(.245f),.17f*scale,.062f*scale,bronze,6);
                Rod(At(.24f),At(.275f),.04f*scale,.04f*scale,rim,6);
                for(int i=0;i<3;i++)
                {
                    var d=Quaternion.Euler(0,120*i,0)*Vector3.right*scale;
                    Beam(At(-.18f)+d*.112f,At(.14f)+d*.15f,.02f*scale,.022f*scale,bronze);
                }
                Spill(center,new Color(1,.585f,.235f),6*scale,1.42f);
                Skin=previous;
            }
            internal GameObject Finish(Transform parent,string name)
            {
                if(!finish)
                {
                    try { finish=HollowSurfaces.Create(); }
                    catch(Exception error)
                    {
                        MelonLoader.MelonLogger.Warning("HOLLOW_ART_FALLBACK "+error.Message);
                        var shader=Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
                        if(shader)finish=new Material(shader);
                    }
                }
                var go=new GameObject(name);
                go.transform.SetParent(parent,false);
                var geo=new Mesh { name=name, indexFormat=points.Count>65534?IndexFormat.UInt32:IndexFormat.UInt16 };
                go.AddComponent<HollowBatch>().Geometry=geo;
                // Bake lantern falloff once. The mine has no per-spore scripts
                // and the town shares the same crystal light budget as before.
                var air=parent.GetComponentInParent<HollowAtmosphere>();
                if(air)foreach(var contact in shade)
                    air.Crystals.Shade(parent.TransformPoint(contact.p),contact.r,contact.strength);
                geo.SetVertices(points); geo.SetColors(colors);geo.SetUVs(1,atlas);
                geo.SetTriangles(faces,0,true);geo.RecalculateNormals();
                var normals=geo.normals;
                if(rounded.Count!=0){RoundNormals(normals);geo.normals=normals;}
                foreach(var lamp in lamps)
                {
                    if(air) air.Crystals.Paint(parent.TransformPoint(lamp.pos),lamp.color,lamp.radius,lamp.power);
                    var rgb=lamp.color.linear;
                    var flux=new Vector4(rgb.r,rgb.g,rgb.b,0)*lamp.power*2.8f;
                    float rr=1/(lamp.radius*lamp.radius);
                    for(int i=0;i<points.Count;i++)
                    {
                        var d=(points[i]-lamp.pos).sqrMagnitude*rr;
                        if(d>=1)continue;
                        float cosine=Vector3.Dot(normals[i],(lamp.pos-points[i]).normalized);
                        lighting[i]+=flux*((1-d)*(1-d)/(1+8*d)*(.21f+.98f*Mathf.Max(0,cosine)));
                    }
                }
                geo.SetUVs(0,lighting);
                var bounds=geo.bounds; bounds.Expand(1.25f);geo.bounds=bounds;
                geo.UploadMeshData(true);
                go.AddComponent<MeshFilter>().sharedMesh=geo;
                var renderer=go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial=finish;
                // Fossils can cast a silhouette under nearby cave or player lights.
                renderer.shadowCastingMode=name==FossilMeshName?ShadowCastingMode.On:ShadowCastingMode.Off;
                renderer.receiveShadows=true;
                if(finish && finish.HasProperty("_Vault") && SystemInfo.SupportsTextureFormat(TextureFormat.RFloat))
                    BakeShadow(renderer,bounds);
                Simplify(renderer,bounds,normals);
                return go;
            }
#endif
        }
    }
}
