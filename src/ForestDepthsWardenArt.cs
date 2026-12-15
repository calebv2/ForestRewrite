#if FOREST_CLIENT
using System;
using System.Linq;
using System.Collections.Generic;
using Alta.Networking;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void DressMineWarden(GameObject actor) => new ThorncannonArt().Fit(actor);

        // Visual adaptation of Caleb's Extended Televator 1.6.3 Thorncannon
        // (DeepTurabadaVisuals.BuildThornBody / BuildCannon). The original
        // expects a Mythril hand hierarchy and creates individual renderers for
        // each ornament. Bake its shapes onto the three moving Large Turabada
        // parts at registration instead. No runtime dependency on the floor 250 AI.
        sealed class ThorncannonArt
        {
            const int Bark=0, Brass=1, Iron=2, Sap=3, Horn=4, Leaf=5;
            Material[] palette;
            static Vector3 V(float x,float y,float z) => new Vector3(x,y,z);

            static Material Finish(Material source,string label,Color tint,float gloss=.21f,float glow=0)
            {
                var m=new Material(source) {name="Thorncannon "+label};
                if(m.HasProperty("_Color")) m.SetColor("_Color",tint);
                if(m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness",gloss);
                if(glow>0 && m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor",tint*glow);
                return m;
            }

            public void Fit(GameObject actor)
            {
                var rig=actor.transform.Find("Turabada_01");
                var group=rig.GetComponent<global::RendererGroup>();
                var lod=rig.GetComponent<LODGroup>();
                var levels=lod.GetLODs();
                var original=levels[0].renderers;
                var eye=original.First(r=>r && r.name.StartsWith("turabada_eye_",StringComparison.OrdinalIgnoreCase)).sharedMaterial;
                var cast=PrefabManager.GetPrefab(41760).GetComponentsInChildren<MeshFilter>(true)
                    .First(f=>f.sharedMesh && f.sharedMesh.name=="lantern_base_LOD0").GetComponent<MeshRenderer>().sharedMaterial;
                var leaves=PrefabManager.GetPrefab(27128).transform.Find("Gotera Body/Gotera_Char/Mesh/gotera_redwood_LOD0")
                    .GetComponent<SkinnedMeshRenderer>().sharedMaterial;
                var timber=Alta.Static.StaticEnvironmentPiece.Load(159u).Prefab.GetComponentsInChildren<MeshRenderer>(true)
                    .Select(r=>r.sharedMaterial).First(m=>m);
                var red=Finish(eye,"ember eyes",new Color(1,.042f,.014f),.24f,2.55f);
                palette=new[]{
                    Finish(timber,"heartwood",new Color(.78f,.73f,.63f)),
                    Finish(cast,"old gold",new Color(.95f,.555f,.207f),.52f),
                    Finish(cast,"black iron",new Color(.17f,.21f,.245f),.42f),
                    Finish(eye,"sap",new Color(.60f,.9f,.12f),.25f,.68f),
                    Finish(cast,"pale horn",new Color(1.12f,.928f,.61f)),
                    Finish(leaves,"redwood",new Color(.78f,.82f,.32f))
                };
                // The middle body is split into two pieces with offset pivots.
                // All three crowns use the same body-space reference.
                var trunk=original.First(r=>r && r.name=="Turabada_body_LOD0");
                var stone=trunk.sharedMaterial;
                var hands=new Dictionary<string,Vector3>();
                foreach(string side in new[]{"L","R"})
                    hands[side]=original.First(r=>r && r.name=="Turabada_arm_"+side+"_LOD0")
                        .GetComponent<MeshFilter>().sharedMesh.bounds.center;
                var slate=Finish(stone,"shale",new Color(.67f,.62f,.54f));
                var mythril=PrefabManager.GetPrefab(62968).transform.Find("Turabada_01")
                    .GetComponentsInChildren<MeshFilter>(true)
                    .Where(f=>f.name.StartsWith("Turabada_",StringComparison.Ordinal))
                    .ToDictionary(f=>f.name,StringComparer.Ordinal);
                var brow=Finish(stone,"umber",new Color(1.76f,1.09f,.45f));

                for(int i=0;i<levels.Length;i++)
                {
                    // Keep each source renderer (and its ATT visibility links)
                    // for both hands. The only added renderer is the crown.
                    var parts=levels[i].renderers;
                    foreach(var r in parts)
                    {
                        if(!r) continue;
                        if(r.name.StartsWith("turabada_eye_",StringComparison.OrdinalIgnoreCase)) r.sharedMaterial=red;
                        else if(r.sharedMaterial==stone)
                        {
                            bool face=r.name.Contains("_cheek_") || r.name.Contains("_eyebrow_");
                            // Same outlines on both native variants. Preserve the
                            // Mythril mesh's original tile and do not touch skins.
                            if(!face && !r.name.Contains("_arm_") && r is MeshRenderer &&
                                mythril.TryGetValue(r.name,out var donor) &&
                                donor.GetComponent<MeshRenderer>().sharedMaterial==stone)
                                r.GetComponent<MeshFilter>().sharedMesh=donor.sharedMesh;
                            r.sharedMaterial=face?brow:slate;
                        }
                    }
                    var crown=new GameObject("Thorncannon crown LOD"+i) {layer=trunk.gameObject.layer};
                    crown.transform.SetParent(trunk.transform.parent,false);
                    crown.transform.localPosition=trunk.transform.localPosition;
                    crown.transform.localRotation=trunk.transform.localRotation;
                    crown.AddComponent<MeshFilter>();
                    var crest=crown.AddComponent<MeshRenderer>();
                    var head=new Batch(i);
                    Antlers(head);
                    head.Apply(crest,palette,Vector3.zero,Quaternion.Euler(90,0,0),.499f);
                    group.Add(crest);
                    levels[i].renderers=parts.Concat(new Renderer[]{crest}).ToArray();

                    foreach(var side in new[]{"L","R"})
                    {
                        string name="Turabada_arm_"+side+"_LOD";
                        var hand=parts.First(r=>r && r.name==name+i);
                        var centre=hands[side];
                        // Inverse of the Large rig's neutral guard pose. Keep
                        // the arm art on the animated mesh's own pivot.
                        var pose=side=="L"?Quaternion.Euler(-15.4f,273.4f,200.2f):Quaternion.Euler(1.2f,149.1f,160.4f);
                        var turn=Quaternion.Inverse(pose)*Quaternion.Euler(-3,side=="L"?-5:5,0);
                        var arm=new Batch(i);
                        Limb(arm,side=="L"?-1:1);
                        arm.Apply(hand,palette,centre,turn,.246f);
                    }
                }
                lod.SetLODs(levels);
            }

            // Sweep the source profiles into one indexed mesh per moving part.
            // Split the UV seam but share normals across it. Remove zero-area
            // triangles at closed tips. UV.y follows the cave root's grain.
            sealed class Batch
            {
                public readonly int level;
                readonly List<Vector3> vertices=new List<Vector3>();
                readonly List<Vector2> uv=new List<Vector2>();
                readonly List<int>[] faces=Enumerable.Range(0,6).Select(_=>new List<int>()).ToArray();
                readonly List<(int,int)> seams=new List<(int,int)>();
                public Batch(int distance) { level=distance; }
                void Tri(int surface,int a,int b,int c)
                {
                    if((vertices[a]-vertices[b]).sqrMagnitude<1e-10f ||
                       (vertices[b]-vertices[c]).sqrMagnitude<1e-10f ||
                       (vertices[c]-vertices[a]).sqrMagnitude<1e-10f) return;
                    faces[surface].Add(a); faces[surface].Add(b); faces[surface].Add(c);
                }

                public void Sweep(int sides,Vector3 direction,params (Vector3 p,float r,int surface)[] rings)
                {
                    Vector3 x=Vector3.Cross(direction,Mathf.Abs(direction.y)>.85f?Vector3.forward:Vector3.up).normalized;
                    float v=0;
                    for(int j=0;j<rings.Length;j++)
                    {
                        int first=vertices.Count;
                        var ring=rings[j];
                        if(j>0) v+=(ring.p-rings[j-1].p).magnitude*.52f;
                        var tangent=(rings[Math.Min(j+1,rings.Length-1)].p-rings[Math.Max(0,j-1)].p).normalized;
                        if(tangent.sqrMagnitude<.5f) tangent=direction;
                        Vector3 y=Vector3.Cross(tangent,x).normalized;
                        x=Vector3.Cross(y,tangent).normalized;
                        for(int k=0;k<=sides;k++)
                        {
                            float u=k/(float)sides, a=u*2*Mathf.PI;
                            vertices.Add(ring.p+(Mathf.Cos(a)*x+Mathf.Sin(a)*y)*ring.r);
                            uv.Add(new Vector2(u,v+.11f));
                            if(j==0 || k==0) continue;
                            int i=first+k, old=i-sides-1;
                            Tri(ring.surface,old-1,old,i);
                            Tri(ring.surface,old-1,i,i-1);
                        }
                        seams.Add((first,first+sides));
                    }
                }

                public void Turn(Vector3 basePoint,int sides,params (float z,float r,int surface)[] shape)
                {
    
                    // Profiles can fold back on themselves at the lip. Keep the
                    // same axis on both sides, including the recessed faces.
                    int first=vertices.Count;
                    for(int j=0;j<shape.Length;j++)
                    {
                        var ring=shape[j];
                        for(int k=0;k<=sides;k++)
                        {
                            float u=k/(float)sides, a=(u+.25f)*Mathf.PI*2;
                            vertices.Add(basePoint+V(Mathf.Cos(a)*ring.r,Mathf.Sin(a)*ring.r,ring.z));
                            uv.Add(new Vector2(.08f+.83f*u,.12f+shape[j].z*.35f));
                            if(j==0 || k==0)continue;
                            int i=vertices.Count-1, old=i-sides-1;
                            Tri(ring.surface,old-1,old,i);
                            Tri(ring.surface,old-1,i,i-1);
                        }
                        seams.Add((first,first+sides));
                        first+=sides+1;
                    }
                }

                public void Spike(Vector3 p,Vector3 d,float w,int surface)
                {
                    Sweep(level==0?5:4,d.normalized,(p,w,surface),(p+d,0f,surface));
                }

                // The Redwood Gotera's lower left needle spray in its leaf tile.
                public void Spray(Vector3 p,Vector3 d,Vector3 lateral)
                {
                    int i=vertices.Count;
                    var mid=p+d*.42f;
                    vertices.AddRange(new[]{p,mid+lateral,mid+Vector3.forward*lateral.magnitude*.32f,mid-lateral,p+d});
                    uv.AddRange(new[]{new Vector2(.502f,.126f),new Vector2(.56f,.012f),new Vector2(.562f,.126f),new Vector2(.56f,.238f),new Vector2(.625f,.126f)});
                    Tri(Leaf,i,i+1,i+2); Tri(Leaf,i,i+2,i+3); Tri(Leaf,i+1,i+4,i+2); Tri(Leaf,i+2,i+4,i+3);
                    for(int k=0;k<5;k++) { vertices.Add(vertices[i+k]);uv.Add(uv[i+k]); }
                    i+=5;
                    Tri(Leaf,i,i+2,i+1); Tri(Leaf,i,i+3,i+2); Tri(Leaf,i+1,i+2,i+4); Tri(Leaf,i+2,i+3,i+4);
                }

                public void Apply(Renderer renderer,Material[] materials,Vector3 center,Quaternion turn,float scale)
                {
                    var mesh=new Mesh {name="Thorncannon "+renderer.name};
                    var slots=new List<Material>();
                    for(int i=0;i<vertices.Count;i++) vertices[i]=center+turn*vertices[i]*scale;
                    mesh.SetVertices(vertices);
                    mesh.SetUVs(0,uv);
                    mesh.subMeshCount=faces.Count(f=>f.Count>0);
                    for(int i=0;i<faces.Length;i++) if(faces[i].Count>0)
                    {
                        mesh.SetTriangles(faces[i],slots.Count);
                        slots.Add(materials[i]);
                    }
                    mesh.RecalculateNormals();
                    var normals=mesh.normals;
                    foreach(var (a,b) in seams) normals[a]=normals[b]=(normals[a]+normals[b]).normalized;
                    mesh.normals=normals;
                    mesh.RecalculateTangents();
                    mesh.RecalculateBounds();
                    renderer.GetComponent<MeshFilter>().sharedMesh=mesh;
                    renderer.sharedMaterials=slots.ToArray();
                    renderer.receiveShadows=true;
                    renderer.shadowCastingMode=ShadowCastingMode.On;
                }
            }

            // Original Thorncannon spline, resampled for the three ATT LODs.
            static Vector3[] Curve(int steps, params Vector3[] through)
            {
                var line=new List<Vector3>();
                for(int n=0;n+1<through.Length;n++)
                {
                    var a=through[Math.Max(0,n-1)];
                    var b=through[n];var c=through[n+1];
                    var d=through[Math.Min(through.Length-1,n+2)];
                    for(int j=0;j<steps;j++)
                    {
                        float t=j/(float)steps;
                        line.Add(.5f*(2*b+(c-a)*t+(2*a-5*b+4*c-d)*t*t+(3*b-a-3*c+d)*t*t*t));
                    }
                }
                line.Add(through[through.Length-1]);
                return line.ToArray();
            }

            static void Antlers(Batch m)
            {
                var detail=m.level;
                int steps=detail==0?3:detail==1?2:1;
                foreach(int s in new[]{-1,1})
                {
                    var foot=V(.236f*s,.434f,-.10f);
                    // Sweep back along the head. Keep the tine roots inside
                    // the beam at every distance, even at the last LOD.
                    var beam=Curve(steps,foot,foot+V(.355f*s,.54f,-.26f),
                        foot+V(.98f*s,1.10f,-.32f),foot+V(1.41f*s,1.55f,-.06f),foot+V(1.53f*s,2.05f,.38f));
                    int last=beam.Length-1;
                    m.Sweep(6-detail,beam[1]-beam[0],beam.Select((p,k)=>
                        (p,.222f*(1-k/(float)last),k==last?Horn:Bark)).ToArray());
                    var where=new[]{.18f,.438f,.59f,.744f};
                    var grows=new[]{V(.2f*s,.45f,.85f),V(-.32f*s,1,.22f),V(.05f*s,1,.12f),V(-.15f*s,1,-.05f)};
                    var lengths=new[]{.56f,.79f,.51f,.495f};
                    for(int i=0;i<4;i++)
                    {
                        if(i==0 && detail==2)continue;
                        float place=where[i]*last;
                        var from=Vector3.Lerp(beam[(int)place],beam[(int)place+1],place-(int)place);
                        var rise=grows[i].normalized*lengths[i];
                        var mid=from+rise*.5f+V(.07f*s,0,.04f);
                        var tip=from+rise+Vector3.up*(lengths[i]*.26f);
                        float r=.118f-.012f*i;
                        if(detail==2) m.Sweep(3,rise.normalized,(from,r,Bark),(mid,.65f*r,Bark),(tip,0,Bark));
                        else m.Sweep(5-detail,rise.normalized,(from,r,Bark),(mid,.65f*r,Bark),
                            (Vector3.Lerp(mid,tip,.6f),.34f*r,Bark),(tip,0,Horn));
                    }
                    if(detail<2)
                    {
                        int band=steps+1;
                        var p=beam[band];
                        var tangent=(beam[band+1]-beam[band-1]).normalized;
                        float width=.223f*(1-band/(float)last);
                        m.Sweep(7,tangent,(p-tangent*.121f,width*.78f,Brass),(p-tangent*.09f,width*1.30f,Brass),
                            (p-tangent*.054f,width*1.29f,Brass),(p+tangent*.057f,width*1.26f,Iron),
                            (p+tangent*.095f,width*1.25f,Brass),(p+tangent*.109f,width*.78f,Brass));
                        m.Spike(V(.39f*s,.50f,-.13f),V(.68f*s,.61f,-.26f),.158f,Bark);
                        m.Spike(V(.42f*s,.26f,-.25f),V(.59f*s,.31f,-.54f),.145f,Bark);
                        for(int j=0;j<5;j++)
                        {
                            float angle=-.24f+j*.325f;
                            float length=.72f+.18f*Mathf.Sin(j*2);
                            var start=V(.315f*s,.614f,-.091f);
                            var d=V(Mathf.Cos(angle)*s,Mathf.Sin(angle),.15f+j*.038f)*length;
                            m.Spray(start,d,V(-s*Mathf.Sin(angle),Mathf.Cos(angle),.08f)*.115f);
                        }
                    }
                }
                for(int i=0;i<(detail==2?3:6);i++)
                {
                    float a=(52f-i*21f)*Mathf.Deg2Rad;
                    var start=V(0,Mathf.Sin(a)*.73f,-Mathf.Cos(a)*.49f);
                    m.Spike(start,V(0,Mathf.Sin(a)+.45f,-Mathf.Cos(a))*(.52f-.04f*i),.171f,Bark);
                }
            }

            static void Limb(Batch m,int side)
            {
                int detail=m.level;
                int count=detail==0?9:detail==1?7:6;
                var origin=Vector3.zero;
                m.Turn(origin,count,(-1.42f,0,Iron),(-1.35f,.63f,Iron),(-1.12f,.96f,Bark),
                     (-.85f,1.01f,Iron),(-.69f,.91f,Brass),(-.60f,0,Iron));
                for(int i=0;i<3;i++)
                {
                    float angle=(90+i*120)*Mathf.Deg2Rad;
                    var p=V(Mathf.Cos(angle),Mathf.Sin(angle),0)*.5f;
                    if(detail==0)
                        m.Turn(p,count,(-.76f,.44f,Bark),(.12f,.46f,Bark),(1.34f,.429f,Bark),
                            (1.59f,.482f,Bark),(1.67f,.477f,Brass),(1.75f,.407f,Brass),
                            (1.75f,.294f,Bark),(1.67f,.261f,Iron),(1.36f,.183f,Iron),
                            (1.386f,.128f,Brass),(1.47f,0,Sap));
                    else
                        m.Turn(p,count,(-.74f,.44f,Bark),(1.55f,.468f,Bark),(1.72f,.401f,Brass),
                            (1.72f,.264f,Bark),(1.38f,.145f,Iron),(1.4f,0,Sap));
                    if(detail<2)
                    {
                        var d=V(Mathf.Cos(angle+1.0472f),Mathf.Sin(angle+1.0472f),0);
                        m.Spike(d*.605f-Vector3.forward*.78f,Vector3.forward*2.30f,.088f,Sap);
                    }
                }
                foreach(float z in new[]{-.18f,1.09f})
                {
                    var p=Vector3.forward*z;
                    if(detail==0)
                        m.Turn(p,10,(-.195f,.56f,Iron),(-.148f,.991f,Iron),(-.114f,1.04f,Brass),
                            (.114f,1.04f,Iron),(.148f,.991f,Brass),(.195f,.57f,Iron));
                    else
                        m.Turn(p,count,(-.17f,.57f,Iron),(-.11f,1.05f,Brass),(.11f,1.05f,Iron),(.17f,.57f,Brass));
                }
                for(int i=0;i<(detail==2?3:6);i++)
                {
                    float angle=(30+i*(detail==2?120:60))*Mathf.Deg2Rad;
                    var d=V(Mathf.Cos(angle),Mathf.Sin(angle),0);
                    m.Spike(d*.913f+Vector3.forward*1.04f,d*.211f+Vector3.forward*(i%2==0?.98f:.72f),.162f,Horn);
                    if(detail==0)
                        m.Spike(d*.815f-Vector3.forward*.93f,d*(i%2==0?.663f:.49f)-Vector3.forward*.43f,.156f,Bark);
                }
                if(detail<2)
                {
                    var p=V(.555f*side,.35f,-.85f);
                    for(int i=0;i<3;i++)
                        m.Spray(p,V((.78f-i*.25f)*side,.55f+i*.206f,-.63f),V(.15f*side,-.103f,.06f));
                }
            }
        }
    }
}
#endif

