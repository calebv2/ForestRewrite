#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Take only a named visual from its specific ATT prefab. A single draw per
        // material for the little stones and plants, with no spawned gameplay.
        sealed class WellGarden
        {
            const string Pond = "environment/hebios camps/hebios sections/hebios camp valley center section pond";
            readonly Transform parent;
            readonly Dictionary<Material,List<CombineInstance>> groups = new Dictionary<Material,List<CombineInstance>>();
            static readonly Dictionary<string,MeshFilter> library = new Dictionary<string,MeshFilter>();

            internal WellGarden(Transform parent) { this.parent = parent; }

            static MeshFilter Find(string path, string name)
            {
                var key = path + "/" + name;
                if (library.TryGetValue(key,out var f) && f && f.sharedMesh) return f;
                var prefab = Resources.Load<GameObject>("network prefabs/" + path);
                if (prefab) f = prefab.GetComponentsInChildren<MeshFilter>(true)
                    .FirstOrDefault(x => x.sharedMesh && x.sharedMesh.name == name && x.GetComponent<MeshRenderer>());
                if (!f) throw new InvalidOperationException("Missing ATT mesh " + key);
                return library[key] = f;
            }

            internal void Place(string path, string name, Vector3 at, Quaternion turn, Vector3 scale)
            {
                var f = Find(path, name);
                Append(f,at,turn,scale);
            }

            internal void Append(MeshFilter f, Vector3 at, Quaternion turn, Vector3 scale)
            {
                var mesh = f.sharedMesh;
                var m = f.GetComponent<MeshRenderer>().sharedMaterial;
                if (!m || mesh.subMeshCount != 1) throw new InvalidOperationException("Unexpected ATT material layout " + mesh.name);
                if (!mesh.isReadable)
                {
                    Show(mesh,m,at,turn,scale);
                    return;
                }
                if (!groups.TryGetValue(m,out var batch)) groups[m] = batch = new List<CombineInstance>();
                batch.Add(new CombineInstance { mesh=mesh, transform=Matrix4x4.TRS(at,turn,scale) });
            }

            internal MeshRenderer Show(Mesh mesh,Material mat,Vector3 at,Quaternion turn,Vector3 scale)
            {
                var go = new GameObject(mesh.name) { layer=parent.gameObject.layer };
                go.transform.SetParent(parent,false);
                go.transform.localPosition=at;
                go.transform.localRotation=turn;
                go.transform.localScale=scale;
                go.AddComponent<MeshFilter>().sharedMesh=mesh;
                var r=go.AddComponent<MeshRenderer>();
                r.sharedMaterial=mat;
                r.receiveShadows=true;
                r.shadowCastingMode=ShadowCastingMode.On;
                if (mesh.name.StartsWith("crystal_01",StringComparison.Ordinal)) WellFacetGlow(r);
                return r;
            }

            internal void Finish(List<Mesh> meshes)
            {
                foreach(var pair in groups)
                {
                    var mesh=new Mesh { name="Well " + pair.Key.name };
                    meshes.Add(mesh);
                    mesh.CombineMeshes(pair.Value.ToArray(),true,true,false);
                    mesh.UploadMeshData(true);
                    Show(mesh,pair.Key,Vector3.zero,Quaternion.identity,Vector3.one);
                }
            }

            internal void Boulder(Vector3 ground,float width,float rise,float depth,float yaw)
            {
                // Keep a third of the rock below the floor, including the rough rim.
                Place(Pond,"stone_01_LOD2",ground+Vector3.up*(rise*.18f-.03f),
                    Quaternion.Euler(4*Mathf.Sin(yaw),yaw,7*Mathf.Cos(yaw)),
                    new Vector3(width/.68f,rise/.50f,depth/.609f));
            }
            internal void Frond(Vector3 p,float size,float yaw)
                => Place(Pond,"fern_01_small_LOD1",p-Vector3.up*.032f,Quaternion.Euler(0,yaw,0),Vector3.one*size);

            internal void Bed(float x,float z,float size,int seed,bool lush)
            {
                var centre=new Vector3(x,0,z);
                Boulder(centre,2.1f*size,.62f*size,1.64f*size,seed*19);
                for(int j=0;j<7;j++)
                {
                    float a=seed*.91f+j*2.4f;
                    var radial=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                    float w=(.29f+.11f*((j+seed)%5))*size;
                    var p=centre+radial*size*(.77f+.12f*(j%3));
                    Boulder(p,w*1.3f,w*(.46f+.26f*Mathf.Sin(a)),w,a*57);
                    if(lush && j%3==1) Frond(p+radial*(w*.37f),size*(.73f+.12f*j),57*a);
                }
            }
        }

        static void WellFacetGlow(MeshRenderer r)
        {
            if (!r.sharedMaterial.HasProperty("_Glow")) return;
            var props=new MaterialPropertyBlock();
            r.GetPropertyBlock(props);
            props.SetFloat("_Glow",.39f);
            r.SetPropertyBlock(props);
        }

        // Cavity is the dedicated TEXCOORD2 channel on ATT's native cave
        // surface. The four vertex colour channels are texture weights.
        static void ShadeWellFloor(Transform group, WellPlan plan, int number)
        {
            var ground=group.Find("Well floor");
            var mesh=ground.GetComponent<MeshFilter>().sharedMesh;
            var r=ground.GetComponent<MeshRenderer>();
            var props=new MaterialPropertyBlock();
            r.GetPropertyBlock(props);
            props.SetFloat("_CavityStrength",.96f);
            r.SetPropertyBlock(props);
            var marks=new List<(Vector3 pos,Vector3 x,Vector3 z,float weight)>();
            void Mark(Vector3 centre,Quaternion yaw,float width,float length,float depth)
            {
                marks.Add((centre-ground.position,yaw*Vector3.right/width,yaw*Vector3.forward/length,depth));
            }
            var axis=plan.Outward(plan.TrenchAngle+HearthAngle);
            var facing=Quaternion.LookRotation(new Vector3(axis.x,0,axis.y));
            void Under(float x,float z,float w,float d,float weight)
                => Mark(ground.position+facing*new Vector3(x,0,z),facing,w,d,weight);
            Under(0,HearthRadius,.92f,.88f,.93f);
            foreach(int s in new[]{-1,1})
            {
                Under(s*1.44f,HearthRadius,.71f,1.54f,.93f);
                Under(s*1.44f,HearthRadius+.72f,.61f,.62f,.90f);
                Under(s*1.44f,HearthRadius-.72f,.61f,.62f,.90f);
                if(number==50) continue;
                Under(s*(number==80 ? 4.62f : 3.65f),9.45f,1.87f,1.98f,.91f);
                Under(s*3.80f,8.25f,1.55f,1.51f,.67f);
            }
            if(number==50)
            {
                Under(-3.37f,9.73f,1.03f,1.04f,.96f);
                Under(-4.87f,8.57f,1.17f,1.43f,.96f);
                Under(-2.4f,9.21f,.52f,.52f,.86f);
                Under(3.82f,8.65f,.92f,.92f,.94f);
                Under(3.39f,10.21f,1.57f,.88f,.84f);
                Under(5.04f,9.03f,1.07f,1.06f,.83f);
            }
            foreach(float a in new[]{CampStorageAngle,CampWaterAngle})
            {
                var p=ServicePoint(plan,a);
                var turn=ServiceFacing(plan,p);
                Mark(p,turn,1.07f,.84f,.94f);
            }
            var vertices=mesh.vertices;
            var cavity=new List<Vector2>(vertices.Length);
            foreach(var v in vertices)
            {
                float shadow=0;
                foreach(var m in marks)
                {
                    var delta=v-m.pos;
                    if(delta.sqrMagnitude>5) continue;
                    float u=Vector3.Dot(delta,m.x),w=Vector3.Dot(delta,m.z);
                    shadow=Mathf.Max(shadow,(1-u*u-w*w)*m.weight);
                }
                cavity.Add(new Vector2(shadow,0));
            }
            mesh.SetUVs(2,cavity);
        }
    }
}
#endif
