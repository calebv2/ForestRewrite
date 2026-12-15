#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // TEXCOORD1.z is the skin index in HollowArt.shader.
        enum HollowSkin { Plain,Wood,Iron,Rock,Slate,Rope,Moss,Brick,Cap,Leaf,Petal }
        static class HollowSurfaces
        {
            static Material cached;
            static Texture turfTex; static bool turfChecked;
            // Asked for while geometry is mapped, before the material exists.
            internal static bool GrassTurf
            {
                get
                {
                    if(!turfChecked){turfChecked=true;turfTex=Resources.FindObjectsOfTypeAll<Texture2D>().FirstOrDefault(t=>t.name=="Grass_01_diffuse");}
                    return turfTex;
                }
            }
            static readonly Dictionary<string,Texture> textures=new Dictionary<string,Texture>();
            internal static Material Create()
            {
                if(cached)return cached;
                var shader=HollowCrystalLighting.Details;
                if(!shader || !shader.isSupported)throw new InvalidOperationException("Hollow detail shader unavailable");
                var mat=new Material(shader){ name="ATT Hollow details",enableInstancing=true };
                var models=HollowPrefab().GetComponentsInChildren<MeshRenderer>(true).Select(r=>r.sharedMaterial).Where(m=>m).Distinct().ToArray();
                var cave=models.First(m=>m.HasProperty("_RockA"));
                // All references come from the player's loaded assets and existing town
                // bundle. Do not copy, recolour or change wrap settings on stock materials.
                var names=new HashSet<string>{"woodenPlanks_normals","rope_multiply","rope_normals","BrickPanels_diffuse",
                    "BrickPanels_normals","stones_moss","Grass_01_diffuse","StylizedWater_River_normal_baked","Rock_face_03_normals",
                    "Flower_Diffuse_256","T_toon_foam","T_toon_foam_blended","T_RAM_River_Noise","T_toon_river_01_3_N","T_toon_river_01_2_N"};
                foreach(var tex in Resources.FindObjectsOfTypeAll<Texture2D>())
                {
                    string key=tex.name;
                    if(names.Contains(key))textures[key]=tex;
                }
                Texture Stock(string name,Texture fallback)
                {
                    if(textures.TryGetValue(name,out var t)&&t)return t;
                    MelonLogger.Warning("HOLLOW_STOCK_FALLBACK "+name);
                    return fallback;
                }
                var wood=models.First(m=>m.name=="Native planks").mainTexture;
                var cap=models.First(m=>m.name=="Stock petrified mushroom").mainTexture;
                var flat=Texture2D.normalTexture;
                mat.SetTexture("_Plank",wood);
                mat.SetTexture("_Grain",Stock("woodenPlanks_normals",flat));
                mat.SetTexture("_Rock",cave.GetTexture("_RockA"));
                mat.SetTexture("_Crag",cave.GetTexture("_NormalA"));
                mat.SetTexture("_Slate",cave.GetTexture("_RockG"));
                mat.SetTexture("_SlateBump",cave.GetTexture("_NormalG"));
                mat.SetTexture("_Twist",Stock("rope_multiply",wood));
                mat.SetTexture("_Cord",Stock("rope_normals",flat));
                // stones_moss is a four-cell splat mask, which tiles as a chequer. The game's own
                // grass ground texture tiles cleanly; it is darker, so moss colours are lifted to match.
                mat.SetTexture("_Moss",GrassTurf?turfTex:Stock("stones_moss",cave.GetTexture("_RockG")));
                MelonLogger.Msg("HOLLOW_TURF grass="+GrassTurf);
                mat.SetTexture("_Wall",Stock("BrickPanels_diffuse",cave.GetTexture("_RockA")));
                mat.SetTexture("_Mortar",Stock("BrickPanels_normals",flat));
                mat.SetTexture("_Cap",cap);
                var flower=Stock("Flower_Diffuse_256",Texture2D.grayTexture);
                mat.SetTexture("_Flower",flower);
                MelonLogger.Msg($"HOLLOW_BOTANY texture={flower.name}");
                mat.SetTexture("_Facet",Stock("Rock_face_03_normals",flat));
                MelonLogger.Msg($"HOLLOW_STOCK wood={wood.name} mushroom={cap.name} rock={cave.name} textures={textures.Count}");
                return cached=mat;
            }
            static Material current;
            internal static Material Cascade()
            {
                if(current)return current;
                var shader=HollowCrystalLighting.Cascade;
                if(!shader || !shader.isSupported) return HollowCrystalLighting.Pond(cached);
                // Use the same five texture inputs as TOON RIVER WATER. A separate
                // opaque pass avoids screen refraction and depth reads between eyes.
                var m=new Material(shader){ name="ATT spring water",enableInstancing=true };
                int bound=0;
                void Bind(string slot,string name)
                {
                    if(textures.TryGetValue(name,out var tex) && tex)
                    {
                        m.SetTexture(slot,tex);
                        bound++;
                    }
                    else MelonLogger.Warning("HOLLOW_STOCK_FALLBACK "+name);
                }
                Bind("_Noise","T_RAM_River_Noise");
                Bind("_BigCascade","T_toon_foam");
                Bind("_Foam","T_toon_foam_blended");
                Bind("_BigCascadeNormal","T_toon_river_01_3_N");
                Bind("_SmallCascadeNormal","T_toon_river_01_2_N");
                MelonLogger.Msg($"HOLLOW_CASCADE textures={bound}/5");
                return current=m;
            }
            internal static void Water(Material mat)
            {
                if(textures.TryGetValue("StylizedWater_River_normal_baked",out var water) && water)
                    mat.SetTexture("_Ripple",water);
            }
        }

        sealed partial class HollowArt
        {
            internal HollowSkin Skin;
            readonly List<Vector3> atlas=new List<Vector3>();
            readonly List<(Vector3 p,Vector3 r,float strength)> shade=new List<(Vector3,Vector3,float)>();
            internal void Shade(Vector3 center,Vector3 radii,float strength)=>shade.Add((center,radii,strength));
            internal Vector3 CapCenter;
            internal float CapRadius;
            internal Quaternion CapFrame=Quaternion.identity;
            internal bool Gills;
            void Map(int start,int count)
            {
                var skin=Skin;
                if(colors[start].a<240 && skin!=HollowSkin.Cap)skin=HollowSkin.Plain;
                var a=points[start];
                var w=points[start+1]-a;var h=points[start+count-1]-a;
                bool swap=w.sqrMagnitude>h.sqrMagnitude;
                var normal=Vector3.Cross(w,h);
                float strip=(start/4)%5;
                for(int i=0;i<count;i++)
                {
                    var p=points[start+i];
                    float u=(i==1 || i==2)?1:0,v=i>1?1:0;
                    if(swap){float temp=u;u=v;v=temp;}
                    switch(skin)
                    {
                        // In ATT's woodenPlanks_diffuse the grain runs up five
                        // separate strips. The bottom row is forged iron.
                        case HollowSkin.Wood: u=strip*.2f+.009f+u*.182f;v=.224f+v*.552f;break;
                        case HollowSkin.Iron: float x=v;v=.032f+u*.142f;u=.02f+x*.96f;break;
                        case HollowSkin.Rope: v*=Mathf.Max(w.magnitude,h.magnitude)*2.4f; break;
                        case HollowSkin.Cap:
                            var st=(CapFrame*(p-CapCenter))*(.112f/Mathf.Max(.01f,CapRadius));
                            u=.125f+st.x;v=(Gills?.125f:.375f)+st.z;break;
                        default:
                            var n=new Vector3(Mathf.Abs(normal.x),Mathf.Abs(normal.y),Mathf.Abs(normal.z));
                            float scale=skin==HollowSkin.Brick?.43f:skin==HollowSkin.Moss?(HollowSurfaces.GrassTurf?.55f:1.25f):.34f;
                            u=(n.x>n.y && n.x>n.z?p.z:p.x)*scale;
                            v=(n.y>=n.x && n.y>=n.z?p.z:p.y)*scale;
                            break;
                    }
                    if(skin==HollowSkin.Moss && HollowSurfaces.GrassTurf)
                    {
                        var tone=colors[start+i];
                        colors[start+i]=new Color32((byte)Mathf.Min(255,tone.r*1.5f),(byte)Mathf.Min(255,tone.g*1.5f),(byte)Mathf.Min(255,tone.b*1.9f),tone.a);
                    }
                    atlas.Add(new Vector3(u,v,(float)skin));
                }
            }
            // A second, compact index and vertex set drops the small fittings,
            // spores and ferns beyond reading distance. Physics is on the parent.
            // Unity chooses one renderer per camera, with no per-object Update.
            void Simplify(MeshRenderer near,Bounds bounds,Vector3[] normals)
            {
                if(faces.Count<900)return;
                bool flora=near.name.StartsWith("Spore gallery",StringComparison.Ordinal) || near.name=="Luminous grotto";
                bool fossil=near.name==FossilMeshName;
                bool cottages=near.name=="Timber, slate and firelight";
                // The distant pass removes complete small features, never
                // scattered triangles from a rounded silhouette or mushroom cap.
                var flags=new byte[points.Count];
                foreach(var range in rounded)
                    for(int i=range.start;i<range.end;i++)flags[i]=1;
                foreach(var range in fine)
                    for(int i=range.start;i<range.end;i++)flags[i]=2;
                var keep=new List<int>();
                var lookup=new int[points.Count];
                var remap=new List<int>();
                for(int i=0;i<faces.Count;i+=3)
                {
                    int a=faces[i],b=faces[i+1],c=faces[i+2];
                    if(colors[a].a<40 || flags[a]==2)continue;
                    var u=points[b]-points[a];var v=points[c]-points[a];
                    float area=Vector3.Cross(u,v).sqrMagnitude;
                    if(!flora && !cottages && flags[a]==0 && area<(fossil?.00003f:.00026f) &&
                       Mathf.Max(u.sqrMagnitude,v.sqrMagnitude)<.49f) continue;
                    for(int k=i;k<i+3;k++)
                    {
                        int id=faces[k];
                        if(lookup[id]==0){remap.Add(id);lookup[id]=remap.Count;}
                        keep.Add(lookup[id]-1);
                    }
                }
                if(keep.Count==0 || keep.Count>faces.Count*.90f)return;
                var go=new GameObject(near.name+" distant");
                go.transform.SetParent(near.transform,false);
                var mesh=new Mesh {name=go.name,indexFormat=remap.Count>65534?IndexFormat.UInt32:IndexFormat.UInt16};
                go.AddComponent<HollowBatch>().Geometry=mesh;
                mesh.SetVertices(remap.ConvertAll(i=>points[i]));
                mesh.SetNormals(remap.ConvertAll(i=>normals[i]));
                mesh.SetColors(remap.ConvertAll(i=>colors[i]));
                mesh.SetUVs(0,remap.ConvertAll(i=>lighting[i]));
                mesh.SetUVs(1,remap.ConvertAll(i=>atlas[i]));
                mesh.SetTriangles(keep,0,false);mesh.bounds=bounds;
                mesh.UploadMeshData(true);
                go.AddComponent<MeshFilter>().sharedMesh=mesh;
                var distant=go.AddComponent<MeshRenderer>();
                distant.sharedMaterial=near.sharedMaterial;
                distant.shadowCastingMode=ShadowCastingMode.Off;
                var block=new MaterialPropertyBlock();
                near.GetPropertyBlock(block); distant.SetPropertyBlock(block);
                var lod=near.gameObject.AddComponent<LODGroup>();
                var length=bounds.size.magnitude;
                float threshold=flora?.55f:fossil?.39f:length>48?.82f:.52f;
                lod.SetLODs(new[]{new LOD(threshold,new Renderer[]{near}),new LOD(flora?.135f:fossil?.10f:.045f,new Renderer[]{distant})});
                lod.localReferencePoint=bounds.center;
                lod.size=length;
            }
            // Rasterize the fixed geometry once into a light-space depth map.
            // Reuse it for both eyes. The shadow belongs to this streamed batch.
            void BakeShadow(MeshRenderer renderer,Bounds bounds)
            {
                if(points.Count<36 || !colors.Any(c=>c.a==255))return;
                float scale=Mathf.Min(28f,1020/(bounds.size.x+.45f*bounds.size.y),768/(bounds.size.z+.45f*bounds.size.y));
                int columns=Mathf.CeilToInt((bounds.size.x+.45f*bounds.size.y)*scale)+2;
                int rows=Mathf.CeilToInt((bounds.size.z+.45f*bounds.size.y)*scale)+2;
                var map=new float[columns*rows];
                var center=bounds.center;
                Vector3 Project(Vector3 p)
                {
                    p-=center;
                    return new Vector3((columns-1)*.5f+scale*(p.x+.35f*p.y),(rows-1)*.5f+scale*(p.z-.32f*p.y),p.y+bounds.extents.y);
                }
                for(int j=0;j<faces.Count;j+=3)
                {
                    if(colors[faces[j]].a<140)continue;
                    var a=Project(points[faces[j]]);
                    var b=Project(points[faces[j+1]]);
                    var c=Project(points[faces[j+2]]);
                    var lo=Vector3.Max(Vector3.zero,Vector3.Min(a,Vector3.Min(b,c)));
                    var hi=Vector3.Min(new Vector3(columns-1,rows-1,0),Vector3.Max(a,Vector3.Max(b,c)));
                    b-=a; c-=a;
                    float det=b.x*c.y-b.y*c.x;
                    if(Mathf.Abs(det)<.0001f)continue;
                    float inv=1/det;
                    for(int y=Mathf.CeilToInt(lo.y);y<=hi.y;y++)
                    for(int x=Mathf.CeilToInt(lo.x);x<=hi.x;x++)
                    {
                        float u=((x-a.x)*c.y-(y-a.y)*c.x)*inv;
                        float v=((y-a.y)*b.x-(x-a.x)*b.y)*inv;
                        if(u<0 || v<0 || u+v>1)continue;
                        int k=y*columns+x;
                        map[k]=Mathf.Max(map[k],a.z+b.z*u+c.z*v);
                    }
                }
                var tex=new Texture2D(columns,rows,TextureFormat.RFloat,false,true){
                    wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Point,name="Vault shadow"};
                tex.SetPixelData(map,0);tex.Apply(false,true);
                renderer.GetComponent<HollowBatch>().Shadow=tex;
                var data=new MaterialPropertyBlock();
                data.SetTexture("_Vault",tex);
                data.SetVector("_VaultOrigin",new Vector4(center.x,center.y,center.z,bounds.extents.y));
                data.SetVector("_VaultSize",new Vector4(scale/columns,scale/rows,1f/columns,1f/rows));
                renderer.SetPropertyBlock(data);
            }
        }
    }
}
#endif
