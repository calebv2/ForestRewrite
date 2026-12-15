using System;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Pond-local coordinates. The original Fishing pond stays in place, including its
        // native water mesh and trigger used by TownFishing. Up here is height above water.
        static void BuildHollowFalls(HollowSite site,int layer)
        {
            var root = new GameObject("Crystal falls and fishing pier").transform;
            root.SetParent(site.Root.transform,false);
            root.localPosition = site.Pond.localPosition;
            try
            {
                BuildPier(root,layer);
                BuildCascade(root,layer);
                MelonLogger.Msg("REDWOODS_PIER_READY landings=2 cascades=2 nativePond="+site.Pond.position);
            }
            catch(Exception e)
            {
                root.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(root.gameObject);
                MelonLogger.Warning("REDWOODS_PIER_SKIPPED "+e);
            }
        }

        static void BuildPier(Transform root,int layer)
        {
            const float Deck=.63f, Lane=1.65f;
            Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
#if FOREST_CLIENT
            var art=new HollowArt();
            var oak=new Color(.52f,.293f,.156f);
            var heart=new Color(.351f,.181f,.105f);
            var line=new Color(.68f,.496f,.285f);
            var iron=new Color(.255f,.264f,.285f);
            Color Board(int n)=>Color.Lerp(oak,new Color(.65f,.39f,.215f),.46f+.32f*Mathf.Sin(n*7.71f));

            // Shared rings let the timber, bindings and hoops meet without
            // overlapping cylinders. Only the exposed ends need caps.
            Vector3 Ring(int i,int sides)
            {
                float angle=(i%sides)*(2*Mathf.PI/sides);
                return V(Mathf.Cos(angle),0,Mathf.Sin(angle));
            }
            void Turn(Vector3 origin,int sides,float h0,float r0,float h1,float r1,Color color)
            {
                var lo=origin+Vector3.up*h0;
                var hi=origin+Vector3.up*h1;
                for(int j=0;j<sides;j++)
                {
                    var u=Ring(j,sides);var v=Ring(j+1,sides);
                    art.Quad(lo+r0*u,hi+r1*u,hi+r1*v,lo+r0*v,color);
                }
            }
            void Cap(Vector3 center,float radius,int sides,Color color)
            {
                for(int j=1;j<sides-1;j++)
                    art.Tri(center+Vector3.right*radius,center+Ring(j+1,sides)*radius,
                        center+Ring(j,sides)*radius,color);
            }
            art.Shade(V(-22,2.39f,Lane),V(3.3f,1.55f,2.12f),.73f);
            art.Shade(V(-18.25f,1.87f,Lane),V(3.38f,1.74f,2.01f),.73f);
            art.Shade(V(-15.5f,.71f,Lane),V(2.19f,1.58f,1.94f),.71f);
#endif
            // The bank has two distinct slopes. Use one continuous walking plane per slope
            // so gaps and nail heads in the art cannot catch a boot or a dropped item.
            void Span(float x0,float y0,float x1,float y1,float midZ,float width)
            {
                var a=V(x0,y0,midZ);
                var b=V(x1,y1,midZ);
                var along=(b-a).normalized;
                var rotation=Quaternion.FromToRotation(Vector3.right,along);
                var up=rotation*Vector3.up;
                float length=(b-a).magnitude;
                HollowArt.Collider(root,"Pier decking",(a+b)*.5f-up*.08f,V(length+.008f,.16f,width),layer,rotation);
#if FOREST_CLIENT
                // The continuous backboard closes the joints and leaves only
                // the top and the four eased edges to draw for each plank.
                int n=Mathf.RoundToInt(length/.315f);
                art.Skin=HollowSkin.Wood;
                art.Box((a+b)*.5f-up*.09f,V(length,.14f,width),heart,rotation);
                for(int i=0;i<n;i++)
                {
                    var p=Vector3.Lerp(a,b,(i+.5f)/n);
                    var dx=along*(length/(2*n)-.0025f);
                    var dz=Vector3.forward*(width*.5f);
                    var x=dx-along*.013f;var z=dz-Vector3.forward*.017f;
                    var basePoint=p-up*.02f;
                    var color=Board(i);
                    art.Skin=HollowSkin.Wood;
                    int plank=art.Mark;
                    art.Quad(p-x-z,p-x+z,p+x+z,p+x-z,color);
                    art.Quad(p-x-z,basePoint-dx-dz,basePoint-dx+dz,p-x+z,color);
                    art.Quad(p-x+z,basePoint-dx+dz,basePoint+dx+dz,p+x+z,color);
                    art.Quad(p+x+z,basePoint+dx+dz,basePoint+dx-dz,p+x-z,color);
                    art.Quad(p+x-z,basePoint+dx-dz,basePoint-dx-dz,p-x-z,color);
                    art.Smooth(plank,60);
                    art.Skin=HollowSkin.Iron;
                    foreach(int side in new[]{-1,1})
                    {
                        var nail=p+Vector3.forward*(side*(width*.5f-.21f));
                        art.Rod(nail-up*.01f,nail+up*.0015f,.024f,.022f,iron,6);
                    }
                }
                art.Skin=HollowSkin.Wood;
                for(int j=-1;j<=1;j+=2)
                {
                    var shift=Vector3.forward*(j*(width*.5f-.21f))-up*.272f;
                    art.Box((a+b)*.5f+shift,V(length+.01f,.25f,.206f),heart,rotation);
                }
#endif
            }
            Span(-23.5f,2.46f,-22.3f,2.46f,Lane,2.5f);
            Span(-22.3f,2.46f,-18.5f,2.045f,Lane,2.5f);
            Span(-18.5f,2.045f,-12.5f,Deck,Lane,2.5f);
            Span(-12.5f,Deck,-4.5f,Deck,Lane,2.5f);
            Span(-7.6f,Deck,-4.5f,Deck,3.88f,1.96f);
            // Uprights extend through the deck into the submerged bed. Leave the
            // outer end and the inside of the L open for casting from either side.
            void Post(float x,float y,float z,bool tall=false)
            {
                float top=y+(tall?2.94f:.78f);
                HollowArt.Collider(root,"Pier piling",V(x,(top-5.5f)*.5f,z),V(.255f,top+5.5f,.255f),layer);
#if FOREST_CLIENT
                var basePoint=V(x,y,z);
                float height=top-y;
                const int sides=9;
                int upright=art.Mark;
                art.Skin=HollowSkin.Wood;
                Turn(basePoint,sides,-5.5f-y,.188f,height-.018f,.148f,heart);
                Turn(basePoint,sides,height-.018f,.148f,height,.13f,oak);
                Cap(V(x,top,z),.13f,sides,oak);
                art.Smooth(upright,57);
                int binding=art.Mark;
                art.Skin=HollowSkin.Rope;
                Turn(basePoint,sides,.47f,.144f,.505f,.18f,line);
                Turn(basePoint,sides,.505f,.18f,.625f,.18f,line);
                Turn(basePoint,sides,.625f,.18f,.66f,.144f,line);
                art.Smooth(binding,53);
                int strap=art.Mark;
                art.Skin=HollowSkin.Iron;
                Turn(basePoint,sides,.044f,.166f,.135f,.166f,iron);
                Turn(basePoint,sides,.135f,.166f,.145f,.145f,iron);
                art.Smooth(strap,50);
                art.NearOnly(binding);
#endif
            }
            foreach(float z in new[]{.41f,2.89f})
            {
                Post(-18.5f,2.045f,z);
                Post(-15.5f,1.3375f,z);
                Post(-12.5f,Deck,z);
                Post(-10f,Deck,z,z>1);
            }
            Post(-7.46f,Deck,.41f);
            Post(-4.7f,Deck,.41f);
            Post(-4.7f,Deck,4.76f);
            Post(-7.46f,Deck,4.76f);
#if FOREST_CLIENT
            // One seamless sweep per line. Reuse the same cross section on
            // either side of every bend so the ropes don't split at the joints.
            void Sweep(Func<float,Vector3> path,int steps,int sides,float radius,Color color,bool caps=false)
            {
                int first=art.Mark;
                Vector3[] RingAt(float t)
                {
                    var center=path(t);
                    var axis=(path(Mathf.Min(1,t+.005f))-path(Mathf.Max(0,t-.005f))).normalized;
                    var across=Vector3.Cross(axis,Vector3.up).normalized;
                    var normal=Vector3.Cross(across,axis);
                    var ring=new Vector3[sides];
                    for(int j=0;j<sides;j++)
                    {
                        var u=Ring(j,sides);
                        ring[j]=center+radius*(u.x*across+u.z*normal);
                    }
                    return ring;
                }
                var start=RingAt(0);var prev=start;
                for(int i=1;i<=steps;i++)
                {
                    var next=RingAt(i/(float)steps);
                    for(int j=0;j<sides;j++)
                    {
                        int k=(j+1)%sides;
                        art.Quad(prev[j],next[j],next[k],prev[k],color);
                    }
                    prev=next;
                }
                art.Smooth(first,80);
                if(caps)
                    for(int i=1;i<sides-1;i++)
                    {
                        art.Tri(start[0],start[i],start[i+1],color);
                        art.Tri(prev[0],prev[i+1],prev[i],color);
                    }
            }
            void Cord(Vector3 start,Vector3 stop,float sag,float size)
            {
                var skin=art.Skin;
                art.Skin=HollowSkin.Rope;
                Sweep(t=>Vector3.Lerp(start,stop,t)-Vector3.up*(4*sag*t*(1-t)),5,5,size,line);
                art.Skin=skin;
            }
            foreach(float z in new[]{.41f,2.89f})
            {
                Cord(V(-18.5f,2.59f,z),V(-15.5f,1.89f,z),.142f,.035f);
                Cord(V(-15.5f,1.89f,z),V(-12.5f,1.18f,z),.142f,.035f);
                Cord(V(-12.5f,1.18f,z),V(-10f,1.18f,z),.142f,.035f);
            }
            Cord(V(-7.46f,1.18f,4.76f),V(-4.7f,1.18f,4.76f),.15f,.035f);
            // Eased oak bracket and the lantern's pendant.
            art.Skin=HollowSkin.Wood;
            art.BevelBox(V(-9.54f,3.38f,2.89f),V(1.48f,.17f,.16f),oak,.018f);
            art.BevelBox(V(-9.675f,3.05f,2.89f),V(.94f,.11f,.105f),heart,.012f,
                Quaternion.AngleAxis(45.44f,Vector3.forward));
            art.Skin=HollowSkin.Iron;
            art.Rod(V(-9,3.4f,2.89f),V(-9,3.06f,2.89f),.028f,.028f,iron);
            art.Lantern(V(-9,2.78f,2.89f),1.17f);


            art.Finish(root,"Fisherman's landing");
#endif
        }

        static void BuildCascade(Transform root,int layer)
        {
            Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
#if FOREST_CLIENT
            var art=new HollowArt();
            var blue=new Color(.23f,.76f,1);
            // Let the broad leaves arch out over the edge of the rock.
            void Fern(Vector3 p,float scale)
            {
                int start=art.Mark;
                for(int i=0;i<4;i++)
                {
                    float a=i*2.40f+p.x+p.z*.42f;
                    var dir=V(Mathf.Cos(a),0,Mathf.Sin(a));
                    float arch=.49f+.23f*Mathf.Sin(1.84f*i+p.z);
                    var reach=dir*(1.04f-arch*.67f)+Vector3.up*(arch-.067f);
                    var shade=Color.Lerp(new Color(.115f,.42f,.26f),new Color(.47f,.77f,.29f),arch);
                    art.Leaf(p-Vector3.up*.033f,reach*scale,Vector3.Cross(Vector3.up,dir)*(.11f*scale),
                        Vector3.up*(.33f*scale),shade);
                }
                art.NearOnly(start);
                art.Skin=HollowSkin.Moss;
            }
            // Shoreline points lie directly on the sloped Hollow floor.
            foreach(var p in new[]{V(-17,1.87f,-3),V(-13,.46f,-3),V(-12,.185f,-4),
                V(-16,1.34f,6),V(-14,.43f,5),V(-13,.15f,5),V(-11,.10f,6)})
            {
                Fern(p,.78f);
                art.Gem(p,V(.34f,.16f,.48f),new Color(.143f,.283f,.158f));
                art.Skin=HollowSkin.Rock;
                art.Gem(p+V(.29f,-.16f,.36f),V(.24f,.16f,.28f),new Color(.078f,.151f,.16f));
                art.Shade(p,V(1.08f,.93f,1.14f),.64f);
            }
#endif
            // Stepped basalt over the old spring. A beveled cap above a solid core
            // gives each shelf a level top and an irregular, fractured profile.
            void Slab(float x,float z,float h,float w,float d)
            {
                HollowArt.Collider(root,"Spring shelf",V(x,(h-3)*.5f,z),V(w*.91f,h+3,d*.89f),layer);
#if FOREST_CLIENT
                art.Shade(V(x,Mathf.Clamp((x-12f)*.31f,0,2.4f),z),V(w*.69f,2.2f,d*.68f),.73f);
                int start=art.Mark;
                var slate=Color.Lerp(new Color(.247f,.32f,.364f),new Color(.32f,.375f,.419f),.5f+.44f*Mathf.Cos(x*6));
                var moss=Color.Lerp(new Color(.15f,.337f,.116f),slate,.3f+.24f*Mathf.Sin(z*4));
                var centre=V(x,h,z);
                Vector3 P(int i,float inset,float down)
                {
                    float a=Mathf.PI*.2f*(i%10+.5f);
                    var r=.543f*inset*(1+.056f*Mathf.Sin(i%10*1.72f+x+down*.96f));
                    return centre+V(Mathf.Cos(a)*r*w,-down,Mathf.Sin(a)*r*d);
                }
                Vector3 Rim(int i)=>P(i,1,.31f+.084f*Mathf.Sin(i%10*2.312f+x));
                Vector3 Vein(int i,float width,float offset)=>P(i,width,h*.44f+.26f*Mathf.Cos(i%10*2.62f+z)+offset);
                const int sides=10;
                for(int k=0;k<sides;k++)
                {
                    var a=P(k,.78f,0);var b=P(k+1,.78f,0);
                    var c=Rim(k+1);var d0=Rim(k);
                    art.Skin=HollowSkin.Moss;
                    art.Tri(centre,b,a,moss);
                    art.Quad(a,b,c,d0,Color.Lerp(moss,slate,.25f));
                    var e=Vein(k+1,1.054f,0);var f=Vein(k,1.054f,0);
                    var g=Vein(k+1,1,.082f);var j=Vein(k,1,.082f);
                    var tint=Color.Lerp(slate,new Color(.061f,.096f,.116f),.32f+.3f*Mathf.Sin(x*k));
                    art.Skin=HollowSkin.Slate;
                    art.Tri(d0,c,e,tint);
                    art.Tri(d0,e,f,slate);
                    art.Skin=HollowSkin.Rock;
                    art.Quad(f,e,g,j,new Color(.045f,.06f,.075f));
                    art.Quad(j,g,P(k+1,1.25f,h+3),P(k,1.25f,h+3),tint);
                    if(Mathf.Abs(z)>1 && (k==4 || k==(z>0?3:5)))
                    {
                        art.Skin=HollowSkin.Moss;
                        var tuft=Vector3.Lerp(Vector3.Lerp(d0,c,.52f),centre,.071f);
                        art.Gem(tuft,V(.38f,.15f,.49f),moss);
                        Fern(tuft,.67f+.22f*Mathf.Cos(x*k));
                        for(int m=0;m<2;m++)
                        {
                            float length=.21f+.24f*(1+Mathf.Cos(67*m+x));
                            var startPoint=tuft+V(-.084f,-.066f,(m-.5f)*.144f);
                            var tip=startPoint+V(-.034f,-length*.69f,.062f);
                            int tendril=art.Mark;
                            art.Rod(startPoint,tip,.049f,.024f,moss,4);
                            art.NearOnly(tendril);
                        }
                    }
                }
                art.Smooth(start,68);
#endif
            }
            Slab(15.3f,0,3.45f,6.1f,8.3f);
            Slab(18.3f,.33f,6.59f,5.25f,6.94f);
            Slab(19.34f,.5f,7.85f,3.77f,4.1f);
            Slab(16.95f,3.22f,6.95f,3.4f,2.84f);
            Slab(17.3f,-2.75f,6.42f,3.67f,3.3f);
            Slab(14.14f,3.15f,4.36f,3.25f,3.5f);
            Slab(13.48f,-3.35f,4.16f,3.3f,3.3f);
            Slab(11.57f,3.48f,2.48f,2.7f,3.4f);
            Slab(11.87f,-3.32f,1.78f,3.55f,3.23f);
            Slab(15.44f,5.76f,3.08f,4.33f,3.35f);
            Slab(16.8f,-4.8f,3.39f,3.8f,2.87f);
            Slab(10.22f,4.14f,.81f,1.78f,2.16f);
            Slab(10.73f,-4.85f,.79f,2.23f,1.8f);
            Slab(13.57f,5.44f,1.64f,2.82f,2.1f);
            Slab(14.31f,-5.91f,2.45f,3.2f,1.84f);
#if FOREST_CLIENT
            // Only borrow the visual mesh and material. No collectible or
            // network entity is duplicated when the town loads.
            MeshFilter crystal=null;
            foreach(var part in HollowPrefab().GetComponentsInChildren<MeshFilter>(true))
                if(part.name=="crystal_01 blue" && part.sharedMesh && part.GetComponent<MeshRenderer>())
                { crystal=part;break; }
            void Geode(Vector3 p,float h,float lean)
            {
                var axis=V(-.12f,1,lean).normalized;
                if(crystal)
                {
                    var bounds=crystal.sharedMesh.bounds;
                    var gem=new GameObject("Spring crystal");
                    gem.transform.SetParent(root,false);
                    var turn=Quaternion.FromToRotation(Vector3.forward,axis)*Quaternion.AngleAxis(p.x*147,Vector3.forward);
                    var scale=V(h*.36f/bounds.size.x,h*.36f/bounds.size.y,h/bounds.size.z);
                    gem.transform.localRotation=turn;
                    gem.transform.localScale=scale;
                    gem.transform.localPosition=p+axis*(h*.35f)-turn*Vector3.Scale(scale,bounds.center);
                    gem.AddComponent<MeshFilter>().sharedMesh=crystal.sharedMesh;
                    var renderer=gem.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial=crystal.GetComponent<MeshRenderer>().sharedMaterial;
                    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                    var glow=new MaterialPropertyBlock();
                    glow.SetFloat("_Glow",.77f);
                    renderer.SetPropertyBlock(glow);
                }
                else
                {
                    art.Skin=HollowSkin.Plain;
                    art.Gem(p+axis*h*.37f,V(.18f,.55f,.19f)*h,HollowArt.Glow(blue));
                }
                art.Skin=HollowSkin.Slate;
                int foot=art.Mark;
                art.Gem(p+V(0,-.05f,0),V(.31f,.14f,.29f)*h,new Color(.245f,.36f,.395f));
                art.Smooth(foot,82);
                art.Spill(p+axis*h*.44f,blue,3.4f+1.5f*h,.55f);
            }
            Geode(V(13.86f,4.36f,3.37f),1.99f,.12f);
            Geode(V(13.56f,4.36f,2.97f),1.17f,-.52f);
            Geode(V(11.81f,1.78f,-3.58f),1.53f,-.25f);
            Geode(V(17.18f,6.42f,-2.65f),2.28f,-.21f);
            Geode(V(16.89f,6.42f,-2.26f),1.52f,.35f);
            Geode(V(19.18f,7.85f,.88f),1.48f,.29f);
            art.Spill(V(14.1f,4.04f,.28f),new Color(.19f,.81f,.94f),6,.83f);
            art.Spill(V(10.86f,.67f,0),new Color(.19f,.81f,.94f),7,.87f);
            art.Finish(root,"Blue crystal spring");
            CascadeSurface(root);
#endif
        }

#if FOREST_CLIENT
        static void CascadeSurface(Transform root)
        {
            // The two drops share a mesh, a material and a single draw. Join
            // each run of flat water to its falling arc with a horizontal tangent.
            var points=new System.Collections.Generic.List<Vector3>();
            var flow=new System.Collections.Generic.List<Vector4>();
            var indices=new System.Collections.Generic.List<int>();
            void Drop(float source,float lip,float top,float bed,float z,float width)
            {
                const int steps=16;
                int start=points.Count;
                void Row(float x,float y,float reach,float time,float fall,float swell)
                {
                    int row=points.Count;
                    for(int i=0;i<=steps;i++)
                    {
                        float u=i/(float)steps,side=u*2-1;
                        // The banks roll back toward the rock. The spray ridge
                        // widens below the drop and curls into the water beneath.
                        float lipOffset=.28f*side*side+.053f*Mathf.Sin(u*14+z)+.038f*Mathf.Sin(u*23);
                        float height=.022f*Mathf.Cos(u*16+x)+swell*.045f*Mathf.Sin(u*15+z);
                        // Turn over the two margins and sink the outer vertices into the pool.
                        height-=side*side*side*side*(.045f+.23f*swell);
                        points.Add(new Vector3(x+lipOffset,y+height,z+side*width*reach));
                        flow.Add(new Vector4(u,time,fall,swell));
                        if(i==0 || row==start)continue;
                        int a=row+i-steps-2, b=row+i-1;
                        indices.Add(a);indices.Add(b);indices.Add(b+1);
                        indices.Add(a);indices.Add(b+1);indices.Add(a+1);
                    }
                }
                Row(source,top-.08f,.85f,-1.12f,0,0);
                Row((lip+source)*.5f,top-.03f,.93f,-.56f,0,0);
                for(int j=0;j<=10;j++)
                {
                    float t=j*.1f;
                    Row(lip-1.31f*t,Mathf.Lerp(top,bed+.096f,t*t),1-.075f*t+.081f*t*t*t,t,t,0);
                }
                Row(lip-1.48f,bed+.185f,1.035f,1.08f,1,1);
                Row(lip-1.69f,bed+.082f,1.08f,1.17f,1,.61f);
                Row(lip-1.95f,bed-.1f,1.11f,1.33f,1,0);
            }
            Drop(18.54f,15.36f,6.735f,3.575f,.27f,1.16f);
            Drop(15.85f,11.98f,3.62f,0,0,1.47f);
            var water=new GameObject("Twin cascades");
            water.transform.SetParent(root,false);
            var mesh=new Mesh {name=water.name};
            water.AddComponent<HollowBatch>().Geometry=mesh;
            mesh.SetVertices(points);mesh.SetUVs(0,flow);mesh.SetTriangles(indices,0,true);
            mesh.RecalculateNormals();
            var bounds=mesh.bounds;bounds.Expand(.3f);mesh.bounds=bounds;
            mesh.UploadMeshData(true);
            water.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=water.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=HollowSurfaces.Cascade();
            renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows=false;
        }
#endif
    }
}
