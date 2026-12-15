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
        const string FossilMeshName = "Fossil relief";

        static void BuildDepthsFossil(DepthsFloor floor)
        {
            int n = DepthsFloorNumber(floor.Id);
            // Pick gaps in the existing schedule. Don't replace a reward room, a camp,
            // a boss, or the fishing floor. All pieces stream out with the route.
            if (n != 43 && n != 47 && n != 54 && n != 59 && n != 73 && n != 87 && n != 96) return;
            if (!floor.HasExit || !floor.RouteMarkers || floor.RouteMarkers.Find("Wall fossil")) return;
            var fossil = new WallFossil();
            if (!fossil.Find(floor, n))
            {
                MelonLogger.Msg($"FOREST_DEPTHS_FOSSIL_SKIPPED floor={n} no clear rock face");
                return;
            }
            fossil.Build(floor.RouteMarkers, n);
        }

        // The wall and the space to view it are the only placement constraints.
        // Fossils stream with this room and add no collision or lighting.
        sealed class WallFossil
        {
            static readonly Color Bone = new Color(.84f,.71f,.52f), Enamel = new Color(.99f,.88f,.69f),
                Hollow = new Color(.23f,.22f,.235f)*.53f;
            readonly HashSet<Collider> stone = new HashSet<Collider>();
            readonly RaycastHit[] hits = new RaycastHit[24];
            readonly float[,] face = new float[17,5];
            Vector3 center;
            Quaternion turn;
            float top, size;
            readonly HollowArt art = new HollowArt();
            static Vector3 P(float x, float y, float z) => new Vector3(x,y,z);

            bool Ground(Vector3 at, out Vector3 foot)
            {
                at.y = top - .02f;
                foot = default;
                int count = Physics.RaycastNonAlloc(at, Vector3.down, hits, 14.95f, ~0, QueryTriggerInteraction.Ignore);
                float distance = 15f;
                for (int i=0; i<count; ++i)
                {
                    var h = hits[i];
                    if (h.distance >= distance || h.normal.y < .79f || !stone.Contains(h.collider)) continue;
                    distance = h.distance;
                    foot = h.point;
                }
                return distance < 15f;
            }

            // A uniform grid in profile space becomes a curved relief in world space.
            // Stop at the first obstruction. An open side tunnel must never be bridged by bones.
            bool Profile()
            {
                for (int i=0; i<=16; ++i)
                for (int j=0; j<=4; ++j)
                {
                    var from = center + turn*P(0,1.91f+(j-2)*.5f*size,(i-8)*.4f*size);
                    if (!Physics.Raycast(from,turn*Vector3.right,out var h,5.65f,~0,QueryTriggerInteraction.Ignore) ||
                        !stone.Contains(h.collider) || h.distance<1.85f ||
                        (i>0 && Mathf.Abs(face[i-1,j]-h.distance)>.65f*size) ||
                        (j>0 && Mathf.Abs(face[i,j-1]-h.distance)>.75f*size)) return false;
                    face[i,j] = h.distance;
                }
                return true;
            }

            internal bool Find(DepthsFloor floor, int n)
            {
                var gen = floor.Generator;
                var meshes = gen.GetComponentsInChildren<MarchingCubesChunkDisplay>()
                    .Select(d => d.GetComponent<MeshCollider>()).Where(c => c && c.enabled && !c.isTrigger && c.sharedMesh).ToArray();
                if (meshes.Length==0) return false;
                top = floor.Streamer.transform.position.y;
                var bounds = meshes[0].bounds;
                foreach(var c in meshes) { stone.Add(c); bounds.Encapsulate(c.bounds); }
                var rng = new System.Random(unchecked(gen.Seed ^ (0x5a903 + n*1033)));
                // Try full-size skeletons first. On cramped floors shrink the relief.
                int banks = 0;
                for(int scan=0; scan<1800 && banks<220; ++scan)
                {
                    var p = bounds.min + P((float)rng.NextDouble()*bounds.size.x,0,(float)rng.NextDouble()*bounds.size.z);
                    if (!Ground(p, out var initial)) continue;
                    for(int k=0; k<4; ++k)
                    {
                        float angle = (scan*.41f + k*Mathf.PI*.5f);
                        var d = P(Mathf.Cos(angle),0,Mathf.Sin(angle));
                        if (!Physics.Raycast(initial+Vector3.up*1.91f,d,out var hit,6.4f,~0,QueryTriggerInteraction.Ignore)
                            || !stone.Contains(hit.collider) || Mathf.Abs(hit.normal.y)>.67f) continue;
                        var inward = P(hit.normal.x,0,hit.normal.z).normalized;
                        if (!Ground(hit.point + inward*3.3f, out center) || Mathf.Abs(center.y-initial.y)>1f) continue;
                        var xy = new Vector2(center.x,center.z);
                        if ((xy-gen.Entrance).sqrMagnitude<27*27 || (xy-floor.Exit).sqrMagnitude<30*30) continue;
                        turn = Quaternion.LookRotation(Vector3.Cross(Vector3.up,inward));
                        banks++;
                        if (Physics.CheckCapsule(center+Vector3.up*.64f,center+Vector3.up*1.62f,
                            .38f,~0,QueryTriggerInteraction.Ignore)) continue;
                        size = 1.12f;
                        if (Profile()) return true;
                        size = banks < 24 ? .87f : .72f;
                        if (Profile()) return true;
                    }
                }
                return false;
            }

            Vector3 Face(float z, float y, float lift = .04f)
            {
                float a = Mathf.Clamp(8+z/.4f,0,16), b = Mathf.Clamp(2+y*2,0,4);
                int i = Mathf.Min(15,(int)a), j = Mathf.Min(3,(int)b);
                float lo = Mathf.Lerp(face[i,j],face[i+1,j],a-i);
                float hi = Mathf.Lerp(face[i,j+1],face[i+1,j+1],a-i);
                float depth = Mathf.Lerp(lo,hi,b-j);
                var sample = P(0,1.91f+y*size,z*size);
                // A convex edge between adjacent samples may be several cm off
                // the fitted plane. Seat each joint on the mesh.
                if (Physics.Raycast(center+turn*sample,turn*Vector3.right,out var h,depth+.33f,~0,QueryTriggerInteraction.Ignore)
                    && stone.Contains(h.collider) && Mathf.Abs(h.distance-depth)<.33f)
                    depth = h.distance;
                sample.x = depth-lift*size;
                return sample;
            }

            void Skeleton(int n)
            {
                // Vertebral centra and neural spines. A narrowing tail flicks up
                // along the face, while the ribs sweep down and back in an arc.
                art.Skin=HollowSkin.Rock;
                bool fin = n==54 || n==73 || n==96;
                float Ridge(float z) => .41f - z*.096f - .27f*Mathf.Sin(z*(fin ? 1.3f : 1.67f));
                void Link(Vector3 a,Vector3 b,float ra,float rb,Color c)
                {
                    art.Rod(a,b,ra*size,rb*size,c,Mathf.Max(ra,rb)>.145f ? 7 : 5);
                }
                for(int i=0;i<20;i++)
                {
                    float z = -1.02f+i*.201f;
                    float r = .121f-i*.0048f;
                    float y = Ridge(z);
                    var a = Face(z,y,.017f);
                    var b = Face(z+.203f,Ridge(z+.203f),.017f);
                    Link(a,b,r*.91f,r*.66f,i%3==1 ? Bone*.92f : Bone);
                    Link(a,Vector3.Lerp(a,b,.24f),r*1.19f,r*1.03f,Enamel*.88f);
                    float crest = fin && i>3 ? Mathf.Sin((i-3)*.19f)*.265f : 0;
                    Link(a,Face(z+.087f,Mathf.Min(.99f,y+r*1.77f+crest),.016f),r*.69f,r*.25f,Bone);
                    if(i>=10 || (i==6 && n%2==1)) continue;
                    float length = (.85f+.44f*Mathf.Sin((i+1)*.33f)) * (i==8 ? .65f : 1f);
                    var prev=a;
                    for(int j=1;j<=5;j++)
                    {
                        float t=j/5f;
                        var p=Face(z+.34f*Mathf.Sin(t*2.65f)+t*.16f, y-t*length,
                            .025f+.024f*Mathf.Sin(t*Mathf.PI));
                        Link(prev,p,.075f-.05f*t,.068f-.054f*t, j==2 ? Enamel*.92f : Bone);
                        prev=p;
                    }
                }
                // Long upper jaw, cheek and lower mandible. Keep a dark gap
                // between the teeth. The orbit and nostril have raised rims.
                void BoneLine(float z,float y,float z2,float y2,float r,float r2,Color c)
                    => Link(Face(z,y),Face(z2,y2),r,r2,c);
                if (fin)
                {
                    BoneLine(-.93f,.54f,-.91f,-.18f,.096f,.066f,Bone);
                    BoneLine(-.91f,-.18f,-1.12f,-.49f,.061f,.084f,Bone);
                    BoneLine(-.91f,-.18f,-.96f,-.52f,.042f,.045f,Bone);
                    for(int i=0;i<5;i++)
                    {
                        float start=-1.14f+i*.05f;
                        float end=start-.32f+i*.046f;
                        BoneLine(start,-.48f,end,-.84f-.1f*Mathf.Sin(i*.84f),.023f,.011f,Enamel);
                    }
                }
                BoneLine(-1f,.74f,-1.48f,.59f,.15f,.32f,Bone);
                BoneLine(-1.48f,.59f,-1.92f,.60f,.32f,.21f,Bone);
                BoneLine(-1.92f,.6f,-2.48f,.56f,.21f,.15f,Bone);
                BoneLine(-2.48f,.56f,-3.08f,.47f,.15f,.095f,Enamel*.91f);
                BoneLine(-1.02f,.71f,-1.17f,.22f,.14f,.18f,Enamel*.92f);
                BoneLine(-1.17f,.22f,-1.63f,.055f,.18f,.125f,Bone);
                BoneLine(-1.63f,.055f,-2.28f,-.044f,.13f,.093f,Bone);
                BoneLine(-2.28f,-.044f,-3.05f,-.08f,.095f,.047f,Enamel*.9f);
                for(int j=0;j<12;j++)
                {
                    float z=-1.82f-j*.106f;
                    float y=.46f-j*.006f;
                    float r=j%3==0?.18f:.132f;
                    BoneLine(z,y,z+.027f,y-r,.046f,0,Enamel);
                    if(j%4==0) continue;
                    float jaw=.07f-j*.009f;
                    BoneLine(z+.038f,jaw,z+.067f,jaw+r*.8f,.034f,0,Enamel);
                }
                void Socket(float z,float y,float r,float lift)
                {
                    var eye=Face(z,y,lift);
                    // One continuous elliptical rim. Face the dark hollow toward
                    // the cave and carry the outer edge into the skull.
                    var back=eye+Vector3.right*(lift*size);
                    var edge=P(0,r*size,0);
                    for(int j=1;j<=10;j++)
                    {
                        float th=j*Mathf.PI*.2f;
                        var next=P(0,Mathf.Cos(th)*r*size,Mathf.Sin(th)*r*1.34f*size);
                        art.Quad(back+edge,eye+edge,eye+next,back+next,Bone);
                        art.Quad(eye+edge,eye+edge*.81f,eye+next*.81f,eye+next,Enamel);
                        art.Skin=HollowSkin.Slate;
                        art.Tri(eye,eye+next*.81f,eye+edge*.81f,Hollow);
                        art.Skin=HollowSkin.Rock;
                        edge=next;
                    }
                }
                Socket(-1.52f,.61f,.153f,.39f);
                Socket(-2.78f,.55f,.049f,.19f);
            }

            internal void Build(Transform parent, int n)
            {
                Skeleton(n);
                var group = new GameObject("Wall fossil").transform;
                group.SetParent(parent,false);
                group.SetPositionAndRotation(center,turn);
                art.Finish(group,FossilMeshName);
                MelonLogger.Msg($"FOREST_DEPTHS_FOSSIL floor={n} center={center} scale={size:F2}");
            }
        }
    }
}
#endif
