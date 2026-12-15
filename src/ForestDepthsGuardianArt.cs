#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // All the added growth lives in the native skinned body, including
        // its UVs, so the two eyes see the same animated surfaces and shadows.
        sealed class HeartrootGrowth
        {
            readonly List<Vector3> positions,normals;
            readonly List<Vector2> coords;
            readonly List<BoneWeight> weights;
            readonly List<int> wood,autumn,light;
            readonly int lod;
            static Vector3 V(float x,float y,float z) => new Vector3(x,y,z);
            internal HeartrootGrowth(int level,List<Vector3> p,List<Vector3> n,List<Vector2> uv,List<BoneWeight> w,
                List<int> trunk,List<int> gold,List<int> glow)
            {
                lod=level; positions=p; normals=n; coords=uv; weights=w;
                wood=trunk; autumn=gold; light=glow;
            }

            int Vertex(int joint,Vector3 point,Vector3 normal,Vector2 tile)
            {
                int v=positions.Count;
                positions.Add(point); normals.Add(normal.normalized); coords.Add(tile);
                weights.Add(new BoneWeight {boneIndex0=joint,weight0=1});
                return v;
            }

            // The left quarter of the Redwood texture runs along the grain.
            void Root(int bone,int count,params (Vector3 p,float radius)[] line)
            {
                var first=(line[1].p-line[0].p).normalized;
                var x=Vector3.Cross(first,Mathf.Abs(first.y)>.85f ? Vector3.forward : Vector3.up).normalized;
                for(int j=0;j<line.Length;j++)
                {
                    var a=line[Math.Max(0,j-1)];
                    var b=line[Math.Min(j+1,line.Length-1)];
                    var along=(b.p-a.p).normalized;
                    var y=Vector3.Cross(along,x).normalized;
                    x=Vector3.Cross(y,along);
                    var slope=(b.radius-a.radius)/(b.p-a.p).magnitude;
                    for(int i=0;i<=count;i++)
                    {
                        float t=i/(float)count, turn=t*2*Mathf.PI;
                        var radius=x*Mathf.Cos(turn)+y*Mathf.Sin(turn);
                        int n=Vertex(bone,line[j].p+radius*line[j].radius,radius-along*slope,
                            new Vector2(.012f+.22f*t,.055f+.89f*j/(line.Length-1)));
                        if(j==0 || i==0)continue;
                        int prev=n-count-1;
                        wood.Add(prev-1);wood.Add(prev);wood.Add(n);
                        if(line[j].radius>0){wood.Add(prev-1);wood.Add(n);wood.Add(n-1);}
                    }
                }
            }

            // Fat seeds with a glowing centre, inset in an end-grain knot.
            void Seed(int bone,Vector3 p,float r,float tall)
            {
                bool palm=r>.14f;
                int sides=lod==0?10:lod==1?8:6;
                var ring=new[]{(-.77f,.46f),(-.31f,.97f),(.22f,.843f),(.38f,.65f),(.28f,.47f),(.53f,.325f)};
                for(int i=0;i<sides;i++)
                {
                    float t=2*Mathf.PI*i/sides+Mathf.PI/sides;
                    var v=V(Mathf.Sin(t),Mathf.Cos(t),0);
                    for(int j=0;j<ring.Length;j++)
                    {
                        var (z,f)=ring[j];
                        var accent=j>1 && j<5 && i%2==0;
                        // Slight ridges break the rim. Golden sap fills the seams
                        // between them and narrows to a drop on the chest.
                        if(palm && j==5) f=i%2==0?.428f:.174f;
                        var width=palm?.95f:1f-v.y*.47f;
                        float theta=t+(p.x<0?-.89f:.42f);
                        var tile=j<2 ? new Vector2(.016f+.195f*i/sides,.3f+.24f*j)
                            : new Vector2(.375f,.125f)+new Vector2(Mathf.Sin(theta),Mathf.Cos(theta))*(.119f*f);
                        Vertex(bone,p+V(v.x*f*width,v.y*tall*f,z+(accent?.135f:0))*r,
                            v*(j<2?1f:.35f)+Vector3.forward*(j<2?.18f:1f),tile);
                    }
                }
                int start=positions.Count-sides*ring.Length;
                int mid=Vertex(bone,p+Vector3.forward*(.725f*r),Vector3.forward,new Vector2(.5f,.5f));
                for(int i=0;i<sides;i++)
                {
                    int a=start+i*ring.Length, b=start+((i+1)%sides)*ring.Length;
                    for(int j=0;j<ring.Length-1;j++,a++,b++)
                    {
                        wood.Add(a);wood.Add(a+1);wood.Add(b);
                        wood.Add(b);wood.Add(a+1);wood.Add(b+1);
                    }
                    light.Add(a);light.Add(mid);light.Add(b);
                }
            }

            // The stock fan runs from its stem at the left of the needle tile.
            void Leaf(int joint,Vector3 p,Vector3 d,float width,bool golden)
            {
                Vector3 mid=p+d*.45f;
                var side=Vector3.Cross(Vector3.forward,d).normalized*width;
                var f=golden?autumn:wood;
                for(int face=0;face<2;face++)
                {
                    var n=Vector3.forward*(face==0?1:-1);
                    var w=face==0?side:-side;
                    int a=Vertex(joint,p,n,new Vector2(.5045f,.126f));
                    int b=Vertex(joint,mid-w,n-w.normalized*.48f,new Vector2(.566f,.013f));
                    int c=Vertex(joint,p+d,n,new Vector2(.621f,.126f));
                    int e=Vertex(joint,mid+w,n+w.normalized*.48f,new Vector2(.566f,.237f));
                    f.Add(a); f.Add(b); f.Add(c); f.Add(a); f.Add(c); f.Add(e);
                }
            }

            internal void Grow(SkinnedMeshRenderer skin)
            {
                var bones=skin.bones;
                int Joint(string name)
                {
                    int joint=Array.FindIndex(bones,b=>b && b.name==name);
                    if(joint<0) throw new InvalidOperationException("Missing Heartroot joint "+name);
                    return joint;
                }
                int chest=Joint("spine_01_jnt");
                int neck=Joint("spine_02_jnt");
                int detail=lod==0?7:lod==1?5:4;
                Seed(chest,V(0,1.371f,.217f),.11f,1.30f);
                foreach(int s in new[]{-1,1})
                {
                    // Branch roots embrace the heart and bend out around the face.
                    var pod=HeartrootBud(s);
                    var shoulder=V(.332f*s,1.494f,.046f);
                    var elbow=V(.64f*s,1.217f,.134f);
                    Root(chest,detail,
                        (V(.089f*s,1.395f,0),.138f),(V(.225f*s,1.480f,.014f),.145f),(shoulder,.137f),
                        (V(.436f*s,1.433f,.028f),.126f),(V(.554f*s,1.30f,.083f),.111f),(elbow,.116f),
                        (V(.694f*s,1.28f,.319f),.124f),(pod-Vector3.forward*.111f,.17f),
                        (pod,.158f));
                    Seed(chest,pod,.174f,1.03f);
                    // Five curling scales leave the amber seed showing through.
                    if(lod<2) for(int j=0;j<5;j++)
                    {
                        float a=(j*72+18)*Mathf.Deg2Rad;
                        var d=V(s*Mathf.Cos(a),Mathf.Sin(a),0);
                        var w=Vector3.Cross(d,Vector3.forward)*s;
                        Root(chest,lod==0?5:4,(pod+d*.083f-Vector3.forward*.122f,.086f),
                            (pod+d*.172f+Vector3.forward*.022f+w*.028f,.058f),
                            (pod+d*.127f+Vector3.forward*.107f+w*.048f,.036f),
                            (pod+d*.071f+Vector3.forward*.151f+w*.043f,0));
                    }
                    if(lod<2)
                    {
                        Root(chest,detail-1,(V(.02f*s,1.184f,.2f),.045f),
                            (V(.112f*s,1.316f,.21f),.042f),(V(.134f*s,1.393f,.188f),.035f),
                            (V(.089f*s,1.497f,.18f),.02f),(V(.015f*s,1.55f,.187f),0));
                        Root(chest,detail-1,(elbow,.084f),(elbow+V(.19f*s,.056f,-.112f),.06f),
                            (elbow+V(.271f*s,.242f,-.19f),.03f),(elbow+V(.247f*s,.32f,-.24f),0));
                        // A spray of green primary leaves with gold outer tips.
                        for(int j=0;j<8;j++)
                        {
                            float a=(j*45+12)*Mathf.Deg2Rad;
                            var d=V(Mathf.Cos(a)*s,Mathf.Sin(a),0);
                            var basePoint=pod+d*.093f-Vector3.forward*.091f;
                            var blade=d*(j%2==0?.195f:.158f)+V(.078f*s,.059f,j%2==0?-.19f:-.065f);
                            Leaf(chest,basePoint,blade,.059f,j%2!=0);
                        }
                    }
                    for(int j=0;j<(lod==0?7:5);j++)
                    {
                        float t=j/(lod==0?6f:4f);
                        var d=V((.24f+.123f*Mathf.Sin(t*3.14159f))*s,.123f-.39f*t,.11f+.086f*t);
                        Leaf(chest,shoulder+V(-.054f*s,.028f+.02f*t,.085f),d,.09f,j%3==0);
                    }
                    if(lod!=2)
                    {
                        var beard=V(.09f*s,1.568f,.153f);
                        for(int k=0;k<4;k++)
                        {
                            var d=V((.151f-k*.029f)*s,-.077f-.04f*k,.085f);
                            Leaf(neck,beard,d,.048f,k==0);
                        }
                    }
                    // Thin cheek twigs leave the eyes and opening nose untouched.
                    if(lod==0)
                        Root(neck,5,(V(.126f*s,1.61f,.028f),.052f),
                            (V(.222f*s,1.66f,.045f),.043f),(V(.322f*s,1.73f,.055f),.032f),
                            (V(.39f*s,1.855f,.085f),0));
                    if(lod==0)
                        Root(neck,5,(V(.012f*s,1.781f,.166f),.025f),
                            (V(.107f*s,1.842f,.155f),.035f),(V(.201f*s,1.881f,.114f),.024f),
                            (V(.266f*s,1.96f,.092f),0));
                    int leg=Joint(s<0?"leg_L_06_jnt":"leg_R_06_jnt");
                    for(int j=0;j<(lod==2?2:3);j++)
                    {
                        var d=j==0?V(.24f*s,0,.032f):j==1?V(.075f*s,0,.232f):V(.073f*s,0,-.195f);
                        var p=V(.148f*s,.016f,0);
                        Root(leg,lod==0?5:4,(p+Vector3.up*.42f,.073f),
                            (p+d*.41f+Vector3.up*.21f,.071f),
                            (p+d*.73f+Vector3.up*.056f,.054f),(p+d,0));
                    }
                    if(lod==0) for(int j=0;j<4;j++)
                        Leaf(leg,V(.193f*s,.457f,.035f),V((.18f-.038f*j)*s,-.12f-.057f*j,.086f+.032f*j),.065f,j==0);
                }
            }
        }


        static void DressHeartrootGuardian(GameObject actor)
        {
            var body=actor.transform.Find("Gotera Body/Gotera_Char/Mesh");
            var eye=body.Find("gotera_redwood_LOD0").GetComponent<SkinnedMeshRenderer>().sharedMaterials[1];
            var sap=new Material(eye) {name="Heartroot - seed heart"};
            if(sap.HasProperty("_Color")) sap.SetColor("_Color",new Color(1,.49f,.125f));
            if(sap.HasProperty("_EmissionColor")) sap.SetColor("_EmissionColor",new Color(2.12f,.71f,.091f));
            var amber=new Dictionary<Material,Material>();
            for(int level=0;level<3;level++)
            {
                var skin=body.Find("gotera_redwood_LOD"+level).GetComponent<SkinnedMeshRenderer>();
                var original=skin.sharedMesh;
                var source=skin.sharedMaterials;
                if (!amber.TryGetValue(source[0],out var fall))
                {
                    fall=new Material(source[0]) {name="Heartroot - autumn "+source[0].name};
                    fall.SetColor("_Color",new Color(2.67f,1.25f,.55f,1));
                    amber.Add(source[0],fall);
                }
                var mesh=UnityEngine.Object.Instantiate(original);
                mesh.name="Heartroot - "+original.name;
                var v=mesh.vertices.ToList();
                var n=mesh.normals.ToList();
                var uv=mesh.uv.ToList();
                var weights=mesh.boneWeights.ToList();
                int top=Array.FindIndex(skin.bones,j=>j && j.name=="spine_03_jnt");
                if (top<0 || weights.Count!=v.Count || mesh.blendShapeCount!=0)
                    throw new InvalidOperationException("Unexpected Redwood rig");

                // The right half of the redwood layout carries leaves and the
                // eye patch. Keep the eyes on their native material, including
                // the emissive alpha channel used by distant models.
                bool Leaf(int i) => uv[i].x>=.5f && !(uv[i].x>=.75f && uv[i].y<.25f);
                bool Frond(int i) => weights[i].boneIndex0==top && Leaf(i);
                var leaves=new List<int>();
                var fronds=new List<int>();
                var limbs=new List<int>();
                bool Twig(int i) => uv[i].x<.24f && uv[i].y>=.56f && v[i].y>1.78f && v[i].y<2.25f;
                var indices=mesh.GetTriangles(0);
                for(int k=0;k<indices.Length;k+=3)
                {
                    bool high=Frond(indices[k])&&Frond(indices[k+1])&&Frond(indices[k+2]);
                    bool twig=Twig(indices[k])&&Twig(indices[k+1])&&Twig(indices[k+2]);
                    for(int j=0;j<3;j++)
                    {
                        int id=indices[k+j];
                        if(high)fronds.Add(id);
                        else if(twig)limbs.Add(id);
                    }
                }
                var bark=new List<int>(indices);
                if(fronds.Count==0 || limbs.Count==0) throw new InvalidOperationException("Missing Redwood fronds");

                // Repeat the native fans and their branches on the same
                // animated trunk. Pull the inner ends slightly into the wood.
                void Whorl(float rise,float radius,float turn,float tilt,bool gold)
                {
                    var q=Quaternion.Euler(tilt,turn,0);
                    var pivot=Vector3.up*2.095f;
                    var map=new Dictionary<int,int>();
                    foreach(int id in limbs.Concat(fronds))
                    {
                        if(!map.TryGetValue(id,out int copy))
                        {
                            copy=v.Count;
                            map.Add(id,copy);
                            var originalOffset=v[id]-pivot;
                            float r=Mathf.Sqrt(originalOffset.x*originalOffset.x+originalOffset.z*originalOffset.z);
                            float reach=Mathf.Lerp(.66f,radius,Mathf.InverseLerp(.13f,.53f,r));
                            var d=Vector3.Scale(originalOffset,new Vector3(reach,.9f*radius,reach));
                            v.Add(pivot + Vector3.up*rise + q*d);
                            n.Add((q*Vector3.Scale(n[id],new Vector3(1,reach/(.9f*radius),1))).normalized);
                            uv.Add(uv[id]); weights.Add(new BoneWeight { boneIndex0=top,weight0=1 });
                        }
                        (gold&&Leaf(id)?leaves:bark).Add(copy);
                    }
                }
                if(level!=1) Whorl(.436f,1.29f,68f,-7f,false);
                Whorl(.786f,1.16f,-26f,6f,true);
                if(level==0) Whorl(1.048f,.844f,23f,9f,true);
                var glow=new List<int>();
                new HeartrootGrowth(level,v,n,uv,weights,bark,leaves,glow).Grow(skin);
                mesh.SetVertices(v);
                mesh.SetUVs(0,uv);
                mesh.SetNormals(n);
                mesh.boneWeights=weights.ToArray();
                mesh.subMeshCount=source.Length+2;
                mesh.SetTriangles(bark,0);
                mesh.SetTriangles(leaves,source.Length);
                mesh.SetTriangles(glow,source.Length+1);
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                skin.sharedMesh=mesh;
                skin.sharedMaterials=source.Concat(new[]{fall,sap}).ToArray();
                var bounds=skin.localBounds;
                bounds.Expand(new Vector3(.92f,.64f,.92f));
                skin.localBounds=bounds;
            }
            var far=body.Find("gotera_redwood_LOD3").GetComponent<MeshFilter>();
            var distant=UnityEngine.Object.Instantiate(far.sharedMesh);
            // The last, untextured LOD only has four vertices per spray.
            // Carry its silhouette through the final distance transition.
            var points=distant.vertices.ToList();
            var colors=distant.colors32.ToList();
            var triangles=distant.triangles.ToList();
            var needles=Enumerable.Range(0,points.Count).Where(i=>points[i].y>1.58f
                && colors[i].g>colors[i].r && colors[i].g>colors[i].b).ToArray();
            var fan=distant.triangles;
            foreach(bool gold in new[]{false,true})
            {
                var q=Quaternion.Euler(gold?6:-7,gold?-26:68,0);
                var map=new Dictionary<int,int>();
                foreach(int id in needles)
                {
                    map.Add(id,points.Count);
                    var offset=points[id]-Vector3.up*2.095f;
                    points.Add(Vector3.up*(gold?2.95f:2.531f)+q*offset*(gold?1.16f:1.29f));
                    Color c=colors[id];
                    colors.Add(gold ? new Color(c.g*1.76f,c.g*1.10f,c.b*.55f,c.a) : c);
                }
                for(int i=0;i<fan.Length;i+=3)
                    if(map.ContainsKey(fan[i])&&map.ContainsKey(fan[i+1])&&map.ContainsKey(fan[i+2]))
                        for(int j=0;j<3;j++) triangles.Add(map[fan[i+j]]);
            }
            // The very last LOD is a static, vertex-coloured tree. A short
            // angular bough and a warm bud keep each side readable in silhouette.
            foreach(int s in new[]{-1,1})
            {
                var bud=HeartrootBud(s);
                var path=new[]{new Vector3(.13f*s,1.432f,.044f),
                    new Vector3(.605f*s,1.273f,.114f),bud-Vector3.forward*.125f,
                    bud,bud+Vector3.forward*.078f,bud+Vector3.forward*.128f};
                var radii=new[]{.139f,.111f,.178f,.217f,.094f,0};
                var wood=new Color32(106,52,31,255);
                var yellow=new Color32(253,183,63,255);
                var x=Vector3.up;
                for(int j=0;j<path.Length;j++)
                {
                    var d=(path[Math.Min(j+1,path.Length-1)]-path[Math.Max(0,j-1)]).normalized;
                    var y=Vector3.Cross(d,x).normalized;
                    x=Vector3.Cross(y,d);
                    int start=points.Count;
                    for(int i=0;i<5;i++)
                    {
                        float a=i*2*Mathf.PI/5;
                        points.Add(path[j]+radii[j]*(Mathf.Cos(a)*x+Mathf.Sin(a)*y));
                        colors.Add(j>=4?yellow:wood);
                        if(j==0) continue;
                        int k=start+i,b=start+(i+1)%5;
                        triangles.Add(k-5);triangles.Add(b-5);triangles.Add(b);
                        if(j==5) continue;
                        triangles.Add(k-5);triangles.Add(b);triangles.Add(k);
                    }
                }
            }

            distant.SetVertices(points);
            distant.SetColors(colors);
            distant.SetTriangles(triangles,0);
            distant.RecalculateNormals();
            distant.RecalculateBounds();
            far.sharedMesh=distant;
        }
    }
}
#endif
