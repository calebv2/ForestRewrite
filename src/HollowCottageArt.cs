using UnityEngine;
#if FOREST_CLIENT
using System.Collections.Generic;
using System.IO;
using MelonLoader;
#endif

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        sealed partial class CliffRow
        {
            static Vector3 Counter(CottageLayout home) => home.At+V(1.76f,0,-1.35f);

            void CottageFurnishings(CottageLayout home)
            {
                var chair=home.At+V(1.59f,0,-.71f);
                var chairTurn=Quaternion.Euler(0,55,0);
                var counterTurn=Quaternion.Euler(0,-90,0);
                if(home.Style==0)
                    Solid("Serving counter",Counter(home)+up*.395f,V(1.408f,.79f,.582f),counterTurn);
                if(home.Style==1)
                {
                    Solid("Chair seat",chair+up*.243f,V(.60f,.486f,.66f),chairTurn);
                    Solid("Chair back",chair+chairTurn*V(0,.856f,.234f),V(.59f,.83f,.15f),chairTurn);
                }
#if FOREST_CLIENT
                if(!LoadRoomArt()) return;
                var floor=home.At+up*.008f;
                if(home.Style==0)
                {
                    Furnishing("narrow-serving-counter",Counter(home),counterTurn,1);
                    Furnishing("market-runner",floor-north*2,Quaternion.Euler(0,90,0),2.90f,true);
                    art.Shade(Counter(home),V(.5f,.36f,1),.60f);
                }
                else if(home.Style==1)
                {
                    Furnishing("wooden-chair",chair,chairTurn,1);
                    Furnishing("rug-cooking-star",floor-north*1.45f,Quaternion.identity,1.94f,true);
                    art.Shade(chair,V(.55f,.32f,.55f),.54f);
                }
                else
                    Furnishing("rug-smithy-diamond",floor-north*1.96f,Quaternion.identity,2.46f,true);
#endif
            }

#if FOREST_CLIENT
            static Material rugMaterial, counterMaterial;
            static Mesh runner;

            // The market runner, diamond and star use the town rug sheet directly.
            static bool LoadRoomArt()
            {
                if(rugMaterial && counterMaterial && runner) return true;
                try
                {
                    foreach(var material in Resources.FindObjectsOfTypeAll<Material>())
                        if(material.name=="3147117e2ce7fe3e5454") { counterMaterial=material; break; }
                    foreach(var part in Resources.FindObjectsOfTypeAll<MeshFilter>())
                    {
                        if(!part.sharedMesh || part.name!="rug3_LOD0") continue;
                        var district=part.transform.parent?.parent;
                        if(!district || !district.name.Contains("ATT_TownDistrict")) continue;
                        var source=part.GetComponent<MeshRenderer>();
                        if(!source || !source.sharedMaterial) continue;
                        rugMaterial=source.sharedMaterial;
                        runner=part.sharedMesh;
                        return true;
                    }
                    MelonLogger.Warning("REDWOODS_FURNITURE_MISSING ATT_TownDistrict/rug3_LOD0");
                }
                catch(System.Exception e) { MelonLogger.Warning("REDWOODS_FURNITURE_FAILED "+e); }
                return false;
            }

            void Furnishing(string id,Vector3 floor,Quaternion turn,float size,bool rug=false)
            {
                var material=rug ? rugMaterial : id=="wooden-chair" ? HollowFurniture.Wood : counterMaterial;
                if(!material || !material.mainTexture || (!rug &&
                    (material.mainTexture==rugMaterial.mainTexture || material.GetFloat("_UseAtlas")<.5f)))
                {
                    MelonLogger.Warning("REDWOODS_MATERIAL_MISSING "+id);
                    return;
                }
                Mesh mesh;
                try { mesh=id=="market-runner" ? runner : HollowFurniture.Get(id); }
                catch(System.Exception e) { MelonLogger.Warning("REDWOODS_FURNITURE_FAILED "+id+" "+e.Message); return; }
                var b=mesh.bounds;
                float scale=rug ? size/b.size.x : size;
                var item=new GameObject(id);
                item.transform.SetParent(root,false);
                item.transform.localRotation=turn;
                item.transform.localScale=Vector3.one*scale;
                item.transform.localPosition=floor-turn*(V(b.center.x,b.min.y,b.center.z)*scale);
                item.AddComponent<MeshFilter>().sharedMesh=mesh;
                var renderer=item.AddComponent<MeshRenderer>();
                renderer.sharedMaterial=material;
                if(rug) renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows=true;
                MelonLogger.Msg($"REDWOODS_FURNITURE id={id} mesh={mesh.name} size={b.size*scale:F3}");
            }
#endif
        }
#if FOREST_CLIENT
        // The wells can load before the cottages. Keep the ATT mesh library and
        // the original woodenBench/woodenChair atlas independent of any rug.
        static class HollowFurniture
        {
            static readonly Dictionary<string,Mesh> models=new Dictionary<string,Mesh>();
            static Material wood;
            internal static Material Wood
            {
                get
                {
                    if(wood && wood.mainTexture) return wood;
                    foreach(var m in Resources.FindObjectsOfTypeAll<Material>())
                        if(m.name=="3b6873d950dd30a6b29c" && m.mainTexture &&
                            m.mainTexture.name=="8807ca6f8ea2fda110d0" &&
                            m.HasProperty("_UseAtlas") && m.GetFloat("_UseAtlas")>.5f)
                            return wood=m;
                    return null;
                }
            }

            internal static Mesh Get(string id)
            {
                if(models.TryGetValue(id,out var cached) && cached) return cached;
                using(var data=typeof(ForestRewriteMod).Assembly.GetManifestResourceStream("ForestRewrite.CottageFurniture"))
                using(var reader=new BinaryReader(data))
                    while(data.Position<data.Length)
                    {
                        var key=reader.ReadString();
                        int count=reader.ReadUInt16(), indices=reader.ReadUInt16();
                        if(key==id)
                            return models[id]=ReadRoomMesh(reader,key,count,indices);
                        data.Position+=51L*count+2L*indices;
                    }
                throw new InvalidDataException("Missing ATT furniture "+id);
            }

            // The embedded catalog keeps the original vertices, normals, UVs,
            // atlas tiles, RGB colours and 16-bit triangle indices in that order.
            static Mesh ReadRoomMesh(BinaryReader data,string id,int count,int indices)
            {
                var v=new Vector3[count]; var normals=new Vector3[count];
                var uv=new Vector2[count]; var tiles=new List<Vector4>(count);
                var rgb=new Color32[count]; var faces=new int[indices];
                float F()=>data.ReadSingle();
                for(int i=0;i<count;i++)
                {
                    v[i]=new Vector3(F(),F(),F());
                    normals[i]=new Vector3(F(),F(),F());
                    uv[i]=new Vector2(F(),F());
                    tiles.Add(new Vector4(F(),F(),F(),F()));
                    rgb[i]=new Color32(data.ReadByte(),data.ReadByte(),data.ReadByte(),255);
                }
                for(int i=0;i<indices;i++) faces[i]=data.ReadUInt16();
                var mesh=new Mesh { name=id,vertices=v,normals=normals,uv=uv,colors32=rgb,triangles=faces };
                mesh.SetUVs(3,tiles);
                mesh.UploadMeshData(true);
                return mesh;
            }

        }
#endif
    }
}
