using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Hollow-local metres. Keep both ascents off the mining strip and use the
        // same stair slopes, bridge chords and guard volumes on the two peers.
        static void BuildHollowCliffHomes(HollowSite site,int layer)
        {
            var group=new GameObject("South cliff cottages");
            group.transform.SetParent(site.Root.transform,false);
            try
            {
                new CliffRow(group.transform,layer).Build();
                MelonLogger.Msg("REDWOODS_CLIFF_READY cottages=3 stairs=4 span=18");
            }
            catch(System.Exception e)
            {
                group.SetActive(false);
                UnityEngine.Object.Destroy(group);
                MelonLogger.Warning("REDWOODS_CLIFF_SKIPPED "+e);
            }
        }

        // Hollow-local placement. The floor and both network fixtures share one origin.
        sealed class CottageLayout
        {
            internal static readonly CottageLayout[] Homes =
            {
                new CottageLayout(169.7f,-13.6f,-53.12f,0),
                new CottageLayout(183,-12,-54.10f,1),
                new CottageLayout(196.3f,-14.4f,-53.12f,2)
            };

            internal readonly Vector3 At, Chest, Shelf, LegacyShelf, Extra;
            internal readonly bool ShortShelf, ExtraShelf;
            internal readonly Quaternion ChestRotation=Quaternion.identity, ShelfRotation, ExtraRotation;
            internal readonly float Length;
            internal readonly int Style;

            CottageLayout(float x,float y,float z,int style)
            {
                At=new Vector3(x,y,z);
                Style=style;
                Length=style==1?3.1f:4;
                // Keep the loot and the previous bookcase anchor stable across upgrades.
                LegacyShelf=At+new Vector3(-1.32f,0,-Length+.68f);
                ShortShelf=style!=0;
                ExtraShelf=style!=1;
                Shelf=ShortShelf ? At+new Vector3(-1.68f,0,style==1?-1.55f:-2.64f) : LegacyShelf;
                ShelfRotation=ShortShelf ? Quaternion.Euler(0,90,0) : Quaternion.identity;
                Extra=At+new Vector3(style==0?-1.68f:1.68f,0,style==0?-1.42f:-1.28f);
                ExtraRotation=Quaternion.Euler(0,style==0?90:-90,0);
                Chest=At+new Vector3(1.32f,0,-Length+.74f);
            }
        }

        sealed partial class CliffRow
        {
            readonly Transform root;
            readonly int layer;
            const float SpanZ=-48.75f, BridgeZ=-50.05f, UpperZ=-52.8f, Rail=1.16f;
            readonly Vector3 up=Vector3.up, north=Vector3.forward, east=Vector3.right;
#if FOREST_CLIENT
            readonly HollowArt art=new HollowArt();
            readonly System.Collections.Generic.HashSet<Vector3Int> postSites=new System.Collections.Generic.HashSet<Vector3Int>();
            static readonly Color beam=new Color(.34f,.27f,.21f), beamEnd=new Color(.46f,.37f,.29f),
                board=new Color(.60f,.50f,.40f), cord=new Color(.79f,.54f,.30f), strap=new Color(.14f,.105f,.095f),
                tile=new Color(.40f,.19f,.15f), stone=new Color(.36f,.33f,.335f);
#endif
            internal CliffRow(Transform parent,int terrainLayer){ root=parent; layer=terrainLayer; }
            static Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
            void Solid(string name,Vector3 centre,Vector3 size,Quaternion q=default)
                =>HollowArt.Collider(root,name,centre,size,layer,q);

            internal void Build()
            {
#if FOREST_CLIENT
                art.Skin=HollowSkin.Wood;
#endif
                Porch(166,174,-13.6f,-58.2f,false);
                Porch(192,200,-14.4f,-58.2f,false);
                Porch(179.5f,186.5f,-12,-58.4f,true);
                foreach(var home in CottageLayout.Homes) Cottage(home);

                Stair(152,-20,166,-13.6f,SpanZ,40);
                Stair(200,-14.4f,212,-20,SpanZ,36);
                Stair(174,-13.6f,179.5f,-12,UpperZ,12);
                Stair(186.5f,-12,192,-14.4f,UpperZ,16);
                // The span follows a shallow parabola. Each chord carries four
                // boards and one continuous ramp, with no gaps to snag a foot.
                Vector3 At(int i) {
                    float t=i/12f;
                    return V(174+18*t,-13.6f-.8f*t-4.56f*t*(1-t),BridgeZ);
                }
                for(int i=0;i<12;i++) Flight(At(i),At(i+1),4,true,i==0);
                Buttress(V(169.7f,-16.9f,-58.2f));
                Buttress(V(183,-15.7f,-58.4f));
                Buttress(V(196.3f,-17.7f,-58.2f));
#if FOREST_CLIENT
                // The dark rock spurs and their glowing gems read as floating; left out.
                //CliffFace();
                foreach(var p in new[]{V(166.4f,-13.6f,SpanZ),V(173.6f,-13.6f,SpanZ),
                    V(192.4f,-14.4f,SpanZ),V(199.6f,-14.4f,SpanZ),V(180,-12,UpperZ),V(186,-12,UpperZ)})
                    Lamp(p+north*Rail,p.x<183?-1:1);
                art.Finish(root,"Timber, slate and firelight");
#endif
            }

            void Stair(float start,float yA,float end,float yB,float z,int steps)
            {
                var a=V(start,yA,z);var b=V(end,yB,z);
                for(int i=0;i<steps;i+=4)
                {
                    var p=Vector3.Lerp(a,b,(float)i/steps);
                    bool west=z==SpanZ && yA<yB;
                    bool openToTown=z==SpanZ && (west ? i==0 : i==steps-4);
                    Flight(p,Vector3.Lerp(a,b,(i+4f)/steps),4,false,i==0,openToTown,west && i==4);
#if FOREST_CLIENT
                    if(z==SpanZ && (i==4 || i==steps-8)) Lamp(p+north*Rail,i==4?-1:1);
#endif
                    if(z==SpanZ && i%8==4 && p.y>-19)
                    {
                        foreach(float side in new[]{-1,1}){
                            var top=p+north*(side*.89f)-up*.28f;
                            var foot=V(top.x,-20.2f,top.z);
                            Solid("Stair leg",(foot+top)*.5f,V(.22f,top.y-foot.y,.22f));
#if FOREST_CLIENT
                            int dir=yA>yB?-1:1;
                            art.Beam(foot,top,.22f,.22f,beam);
                            float h=Mathf.Min(top.y-foot.y-.06f,1.45f);
                            art.Beam(top-up*h,top+east*(dir*h)+up*(h*.42f),.16f,.16f,beam);
                            art.Skin=HollowSkin.Rock;
                            art.Box(foot+up*.24f,V(.5f,.57f,.5f),stone);
                            art.Shade(foot+up*.2f,V(1.13f,1.65f,1.13f),.73f);
                            art.Skin=HollowSkin.Wood;
#endif
                        }
                    }
                }
            }

            void Flight(Vector3 a,Vector3 b,int count,bool suspended,bool first,bool entry=false,bool secondPost=false)
            {
                var d=b-a;
                var q=Quaternion.FromToRotation(east,d.normalized);
                var mid=(a+b)*.5f;
                Solid(suspended?"Suspension span":"Stair tread",mid-q*(up*.135f),V(d.magnitude+.01f,.27f,2.48f),q);
                for(int s=-1;s<=1;s+=2)
                {
                    var edge=north*(s*Rail);
                    // Leave the bottom four steps open along the town side.
                    if(entry && s>0) {
#if FOREST_CLIENT
                        art.Beam(a+edge*.80f-up*.28f,b+edge*.80f-up*.28f,.24f,.32f,beam);
#endif
                        continue;
                    }
                    Solid("Rail",mid+up*.505f+edge,V(d.magnitude+.02f,1.06f,.12f),q);
#if FOREST_CLIENT
                    Vector3 l=a+edge,r=b+edge;
                    if(first || (secondPost && s>0))Post(l,suspended);
                    Post(r,suspended);
                    if(suspended){
                        art.Skin=HollowSkin.Rope;
                        foreach(float y in new[]{-.17f,.51f,1.032f})
                        {
                            float radius=y<0?.089f:y<1?.025f:.047f;
                            art.Rod(l+up*y,r+up*y,radius,radius,cord);
                        }
                        int net=art.Mark;
                        for(int j=1;j<3;j++){
                            var p=Vector3.Lerp(l,r,j/3f);
                            art.Rod(p-up*.17f,p+up*1.03f,.016f,.016f,cord,5);
                        }
                        art.NearOnly(net);
                        art.Skin=HollowSkin.Wood;
                    }
                    else
                    {
                        art.Beam(l+up,r+up,.11f,.11f,beamEnd,openEnds:true);
                        art.Beam(l+up*.46f,r+up*.46f,.058f,.085f,beam,openEnds:true);
                        art.Beam(l-edge*.20f-up*.28f,r-edge*.20f-up*.28f,.24f,.32f,beam);
                    }
#endif
                }
#if FOREST_CLIENT
                for(int j=0;j<count;j++)
                {
                    var p=Vector3.Lerp(a,b,(j+.5f)/count);
                    float u=.93f+.09f*Mathf.Sin(p.x*21.3f);
                    if(suspended) {
                        art.Box(p-q*(up*.097f),V(d.magnitude/count-.017f,.194f,2.68f+.09f*u),board*u,q);
                        art.Skin=HollowSkin.Iron;
                        foreach(int side in new[]{-1,1}) art.Rod(p+north*side*.89f,p+north*side*.89f+up*.018f,.039f,.042f,strap,6);
                        art.Skin=HollowSkin.Wood;
                    }
                    else{
                        var step=p+up*(Mathf.Abs(d.y/count)*.5f);
                        art.Box(step-up*.17f,V(d.x/count+.013f,.34f,2.58f),board*u);
                    }
                }
#endif
            }

            void Porch(float left,float right,float y,float back,bool upper)
            {
                float front=upper?UpperZ+Rail:SpanZ+Rail;
                float wid=right-left,depth=front-back;
                var pos=V((left+right)/2,y,(front+back)/2);
                Solid("Porch",pos-up*.2f,V(wid,.4f,depth+.17f));
                Fence(V(left,y,front),V(right,y,front));
                foreach(float x in new[]{left,right})
                {
                    bool stairs=(x==166||x==200);
                    Fence(V(x,y,back),V(x,y,(stairs?SpanZ:UpperZ)-Rail));
                    if(!stairs && !upper)Fence(V(x,y,BridgeZ+Rail),V(x,y,front));
                }
                foreach(float x in new[]{left+.65f,right-.65f})
                {
                    var foot=V(x,-20.2f,front-1.1f);
                    var top=V(x,y-.41f,foot.z);
                    Solid("Porch post",(foot+top)*.5f,V(.4f,top.y-foot.y,.4f));
                    var rear=V(x,-20.2f,back+.76f);
                    var beamSeat=V(x,y-.47f,rear.z);
                    Solid("Wall post",(rear+beamSeat)*.5f,V(.5f,beamSeat.y-rear.y,.5f));
                    var heel=beamSeat-up*3.68f;
                    Solid("Porch stay",(heel+top)*.5f,V(.31f,.35f,(top-heel).magnitude),Quaternion.LookRotation(top-heel));
#if FOREST_CLIENT
                    art.Beam(foot,top,.4f,.4f,beam);
                    art.Beam(rear,beamSeat,.5f,.5f,beam);
                    art.Beam(V(x,y-.47f,back-.8f),V(x,y-.47f,front+.07f),.43f,.39f,beamEnd);
                    art.Beam(heel,top,.31f,.35f,beam);
                    art.Box(heel,V(.63f,.72f,.81f),beamEnd);
                    art.Skin=HollowSkin.Rock;
                    art.Box(foot+up*.45f,V(.82f,.95f,.82f),stone);
                    art.Shade(foot+up*.2f,V(1.57f,1.75f,1.57f),.76f);
                    art.Shade(rear+up*.2f,V(1.58f,1.75f,1.58f),.73f);
                    art.Skin=HollowSkin.Wood;
                    var inward=x<pos.x?east:-east;
                    art.Beam(top-up*2.1f,top+inward*2f,.24f,.24f,beam);
                    art.Beam(top-up*.94f,top-inward*.58f,.19f,.19f,beam);
                    art.Skin=HollowSkin.Iron;
                    foreach(float h in new[]{1.1f,top.y-foot.y-.53f})
                        art.Box(foot+up*h,V(.45f,.14f,.45f),strap);
                    art.Skin=HollowSkin.Wood;
#endif
                }
#if FOREST_CLIENT
                int n=Mathf.CeilToInt(depth/.37f);
                for(int i=0;i<n;i++){
                    float z=back+(i+.5f)*depth/n;
                    art.Box(V(pos.x,y-.096f,z),V(wid+.05f,.19f,depth/n-.008f),board*(.93f+.08f*Mathf.Sin(i*21)));
                }
                foreach(float z in new[]{front,front-1.1f,front-depth*.65f})
                    art.Box(V(pos.x,y-.3f,z),V(wid+.25f,.32f,.24f),beam);
                art.Skin=HollowSkin.Iron;
                foreach(float x in new[]{left+.65f,right-.65f})
                    art.Rod(V(x,y-.46f,front+.07f),V(x,y-.46f,front+.14f),.085f,.075f,strap,6);
                art.Skin=HollowSkin.Wood;
#endif
            }

            void Fence(Vector3 a,Vector3 b)
            {
                var d=b-a;
                var q=Quaternion.FromToRotation(east,d.normalized);
                Solid("Balustrade",(a+b)*.5f+up*.51f,V(d.magnitude,1.04f,.14f),q);
#if FOREST_CLIENT
                art.Beam(a+up,b+up,.14f,.12f,beamEnd,openEnds:true);
                art.Beam(a+up*.23f,b+up*.23f,.092f,.1f,beam,openEnds:true);
                int n=Mathf.CeilToInt(d.magnitude/1.9f);
                for(int i=0;i<=n*3;i++){
                    var p=Vector3.Lerp(a,b,i/(3f*n));
                    if(i%3==0) Post(p,false);
                    else art.Box(p+up*.59f,V(.068f,.79f,.068f),beamEnd,openTop:true,openBottom:true);
                }
#endif
            }

            void Cottage(CottageLayout home)
            {
                float length=home.Length;
                Vector3 at=home.At;
                int style=home.Style;
                // The closed windows stop players and loose objects. Both peers
                // use the same continuous collision surface across each wall.
                void Wall(Vector3 mid,Vector3 size)=>Solid("Cottage",at+mid,size);
                Wall(V(0,1.35f,-length),V(4.5f,2.7f,.16f));
                Wall(V(0,2.51f,0),V(1.6f,.38f,.17f));
                foreach(float side in new[]{-1,1})
                {
                    Wall(V(side*2.25f,1.35f,-length/2),V(.17f,2.7f,length));
                    Wall(V(side*1.525f,1.35f,0),V(1.45f,2.7f,.17f));
                }
                Solid("Rafters",at+V(0,2.8f,-length/2),V(4.55f,.2f,length));
                CottageFurnishings(home);
#if FOREST_CLIENT
                var paint=new Color(.82f,.80f,.74f);
                // All five openings and their frames stay in both detail levels.
                WindowWall(at-north*length,180,2.25f,2.25f,.08f,paint);
                foreach(float side in new[]{-1,1})
                {
                    WindowWall(at+east*(side*1.55f),0,side>0?.75f:.70f,side>0?.70f:.75f,.085f,paint);
                    float front=length*.51f;
                    WindowWall(at+V(side*2.25f,0,-front),side*90,
                        side>0?front:length-front,side>0?length-front:front,.085f,paint);
                    // The lip tucks into the sill and both braces end inside the masonry.
                    // No window boxes: ATT town buildings have none.
                    art.WindowGarden(at+V(side*1.55f,.932f,.256f),style,side,board,beamEnd);
                    art.Box(at+V(side*.89f,1.16f,0),V(.18f,2.32f,.31f),beam,openTop:true,openBottom:true);
                    foreach(float z0 in new[]{0,-length})
                    {
                        art.Box(at+V(side*2.25f,1.35f,z0),V(.252f,2.7f,.26f),beam,openTop:true,openBottom:true);
                        art.Beam(at+V(side*1.46f,2.72f,z0),at+V(side*.06f,3.66f,z0),.23f,.12f,beamEnd,openEnds:true);
                    }
                    foreach(float h in new[]{.14f,2.59f})
                        art.Beam(at+V(side*2.25f,h,-.08f),at+V(side*2.25f,h,-length+.08f),
                                 .242f,h<1?.28f:.23f,beam,openEnds:true);
                    art.Beam(at+V(side*.96f,.14f,0),at+V(side*2.21f,.14f,0),.242f,.28f,beam,openEnds:true);
                }
                art.Beam(at+V(-2.25f,.14f,-length),at+V(2.25f,.14f,-length),.242f,.28f,beam,openEnds:true);
                // The doorway has 1.60 x 2.32 m clearance up to the timber lintel.
                art.Box(at+V(0,2.407f,0),V(2.09f,.174f,.34f),beamEnd,openTop:true);
                // The roof encloses the loft. Only the ceiling face is exposed.
                var xEdge=east*2.25f;
                var c=at+up*2.70f;
                art.Quad(c-xEdge,c-xEdge-north*length,c+xEdge-north*length,c+xEdge,beam);
                Roof(at,length);
                Chimney(at+V(style==2?-1.46f:1.46f,0,-length+.88f));
                int furniture=art.Mark;
                Interior(home);
                art.NearOnly(furniture);
#endif
            }

            void Buttress(Vector3 p)
            {
                // Keep players clear of the widest part of each rocky shelf.
                Solid("Basalt shelf",p+north*.55f,V(6.48f,3.42f,2.5f));
#if FOREST_CLIENT
                art.Skin=HollowSkin.Rock;
                var crag=new Color(.36f,.33f,.30f);
                art.Gem(p,V(4.65f,2.8f,2.17f),crag);
                art.Gem(p+V(1.2f,-1,-.35f),V(3.05f,2.16f,2.44f),crag*.82f);
                // No blue light under the shelves: plain cave rock.
                art.Skin=HollowSkin.Wood;
#endif
            }

#if FOREST_CLIENT
            void Roof(Vector3 at,float length)
            {
                // One pitch for the slate, soffit, gable boards and ridge cap.
                // The two halves meet with a plumb cut at the centre line.
                const float pitch=.58f, run=2.74f, ridge=4.21f, underside=4.01f;
                foreach(int side in new[]{-1,1})
                {
                    Vector3 P(float x,float h,float z)=>at+V(side*x,h-pitch*x,z);
                    void Face(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Color color)
                    {
                        if(side>0)art.Quad(a,b,c,d,color);
                        else art.Quad(a,d,c,b,color);
                    }
                    void Section(float width,float top,float bottom,float front,float back,Color color,bool slates=false)
                    {
                        var a=P(0,top,front);var b=P(width,top,front);
                        var c=P(width,top,back);var d=P(0,top,back);
                        var e=P(0,bottom,front);var f=P(width,bottom,front);
                        var g=P(width,bottom,back);var h=P(0,bottom,back);
                        if(slates)
                        {
                            // Flush courses share their boundary vertices. The fine
                            // dark edge is part of the surface, never an overlay.
                            var l=a;var r=d;
                            for(int i=1;i<=7;i++)
                            {
                                float x=width*i/7;
                                var u=P(x-.022f,top,front);var v=P(x-.022f,top,back);
                                var m=i==7?b:P(x,top,front);var n=i==7?c:P(x,top,back);
                                Face(l,u,v,r,color*(1.23f+.055f*((i*5)%3)));
                                Face(u,m,n,v,color*.89f);
                                l=m;r=n;
                            }
                        }
                        else Face(a,b,c,d,color);
                        Face(a,e,f,b,color);
                        Face(d,c,g,h,color);
                        Face(b,f,g,c,color);
                        if(slates)art.Skin=HollowSkin.Wood;
                        Face(e,h,g,f,slates?beam:color);
                    }
                    art.Skin=HollowSkin.Slate;
                    Section(run,ridge,underside,.425f,-length-.425f,tile,true);
                    art.Skin=HollowSkin.Slate;
                    Section(.185f,ridge+.092f,ridge-.025f,.468f,-length-.468f,tile*1.48f);
                    art.Skin=HollowSkin.Wood;
                    Section(2.68f,underside+.032f,underside-.168f,.47f,.28f,beamEnd);
                    Section(2.68f,underside+.032f,underside-.168f,-length-.28f,-length-.47f,beamEnd);
                    art.Box(at+V(side*2.61f,2.408f,-length/2),V(.136f,.258f,length+.58f),beam);
                }
                foreach(float z0 in new[]{0,-length})
                {
                    var apex=at+V(0,underside+.018f,z0);
                    var l=apex-V(2.38f,pitch*2.38f,0);var r=apex+V(2.38f,-pitch*2.38f,0);
                    art.Tri(l,r,apex,board);art.Tri(r,l,apex,board);
                    art.Box(at+V(0,3.315f,z0),V(.17f,1.36f,.3f),beam);
                    art.Box(at+V(0,2.61f,z0),V(4.76f,.25f,.32f),beam);
                }
            }

            void CliffFace()
            {
                art.Skin=HollowSkin.Rock;
                // Broken spurs from the vault, in the gaps between roofs. The
                // crystals grow from the underside, clear of the upper walks.
                for(int i=0;i<4;i++)
                {
                    float x=new[]{159f,176.3f,189.7f,204f}[i];
                    var cap=V(x,-7.08f-.18f*(i%3),-55.7f);
                    var tint=i==1?new Color(.44f,.91f,.58f):i==2?
                        new Color(.9f,.39f,.72f):new Color(.31f,.76f,1f);
                    var slate=new Color(.205f,.22f,.285f);
                    float side=i%2==0?1:-1;
                    art.Gem(cap,V(2.56f+.16f*i,1.24f,3.64f),slate);
                    art.Gem(cap+V(side*.59f,-.61f,-2.24f),V(2.1f,1.54f,2.74f),slate*.85f);
                    art.Gem(cap+V(side*1.55f,-.93f,-1.36f),V(1.09f,1.93f,1.68f),slate*.85f);
                    art.Gem(cap+V(-side*1.32f,-.51f,-1.04f),V(1.25f,1.63f,1.74f),slate*1.13f);
                    for(int n=-1;n<=1;n++)
                    {
                        float h=n==0?1.09f+.08f*i:.68f+n*side*.13f;
                        var p=cap+V(n*.77f,-.93f-h*.54f,1.03f+.18f*n);
                        art.Gem(p,V(h*.63f,h,h*.58f),HollowArt.Glow(tint*(1+n*.12f)),5);
                    }
                    art.Spill(cap+V(0,-1.9f,1.35f),tint,10.4f,1.02f);
                }
                art.Skin=HollowSkin.Wood;
            }

            void Post(Vector3 p,bool tied)
            {
                // A fence corner can also anchor a stair or the span. Share the
                // timber at that joint but still tie the span to its existing post.
                if(postSites.Add(Vector3Int.RoundToInt(p*1000f)))
                {
                    art.Box(p+up*.49f,V(.153f,1.29f,.153f),beam,openTop:true);
                    art.Box(p+up*1.123f,V(.194f,.091f,.194f),beamEnd);
                }
                if(!tied)return;
                int knot=art.Mark;
                art.Skin=HollowSkin.Rope;
                foreach(float h in new[]{.506f,1.02f})
                    art.Rod(p+up*(h-.051f),p+up*(h+.051f),.138f,.138f,cord,6);
                art.NearOnly(knot);
                art.Skin=HollowSkin.Wood;
            }

            void Lamp(Vector3 p,int direction)
            {
                Vector3 arm=east*(.59f*direction);
                art.Box(p+up*1.15f,V(.19f,2.5f,.19f),beamEnd);
                art.Beam(p+up*2.28f-arm*.4f,p+up*2.28f+arm*1.2f,.16f,.16f,beam);
                art.Beam(p+up*1.83f,p+up*2.28f+arm*.69f,.105f,.105f,beam);
                art.Box(p+up*2.38f,V(.23f,.13f,.23f),cord);
                art.Skin=HollowSkin.Iron;
                art.Rod(p+up*2.29f+arm,p+up*2.04f+arm,.027f,.027f,strap);
                art.Skin=HollowSkin.Wood;
                art.Lantern(p+up*1.79f+arm,1.12f);
            }

            // Build the actual masonry around the view, leaving four clear lights.
            // No emissive panel, glass overlay, sorted alpha pass or extra renderer.
            void WindowWall(Vector3 basePoint,float yaw,float left,float right,float depth,Color paint)
            {
                var q=Quaternion.Euler(0,yaw,0);
                var p=basePoint+up*1.49f;
                Vector3 Local(float x,float y,float z)=>p+q*V(x,y,z);
                art.Skin=HollowSkin.Brick;
                void Masonry(float x0,float y0,float x1,float y1)
                {
                    art.Quad(Local(x0,y0,depth),Local(x1,y0,depth),
                             Local(x1,y1,depth),Local(x0,y1,depth),paint);
                    art.Quad(Local(x1,y0,-depth),Local(x0,y0,-depth),
                             Local(x0,y1,-depth),Local(x1,y1,-depth),paint);
                }
                const float halfW=.504f,halfH=.512f;
                Masonry(-left,-1.49f,right,-halfH);
                Masonry(-left,halfH,right,1.21f);
                Masonry(-left,-halfH,-halfW,halfH);
                Masonry(halfW,-halfH,right,halfH);

                // Mitred oak lining, with a small bevel on each face and an
                // extended lower rail. The outside return sinks into the brick.
                art.Skin=HollowSkin.Wood;
                Vector3 Corner(int i,float w,float h,float z)
                {
                    bool bottom=(i&2)==0;
                    if(bottom && z>.1f)z+=.036f;
                    return Local((i==1 || i==2)?w:-w,bottom?-h:h,z);
                }
                void Band(float w,float h,float z,float w2,float h2,float z2,Color tint)
                {
                    for(int i=0;i<4;i++)
                    {
                        int j=(i+1)%4;
                        art.Quad(Corner(i,w,h,z),Corner(j,w,h,z),Corner(j,w2,h2,z2),
                                 Corner(i,w2,h2,z2),i==0?beamEnd:tint);
                    }
                }
                Band(.546f,.560f,-.108f,.546f,.560f,.108f,beam);
                Band(.546f,.560f,.108f,.53f,.544f,.126f,beamEnd);
                Band(.53f,.544f,.126f,.46f,.483f,.126f,beam);
                Band(.46f,.483f,.126f,.44f,.463f,.101f,beamEnd);
                Band(.44f,.463f,.101f,.44f,.463f,-.101f,beam);
                Band(.44f,.463f,-.101f,.46f,.483f,-.126f,beamEnd);
                Band(.46f,.483f,-.126f,.53f,.544f,-.126f,beam);
                Band(.53f,.544f,-.126f,.546f,.560f,-.108f,beamEnd);
                art.Box(p,V(.044f,.93f,.071f),beamEnd,q,openTop:true,openBottom:true);
                // Stop both arms at the centre bar to avoid overlapping faces.
                for(int sign=-1;sign<=1;sign+=2)
                    art.Beam(Local(sign*.022f,0,0),Local(sign*.441f,0,0),.063f,.04f,beamEnd,openEnds:true);
            }

            void Chimney(Vector3 p)
            {
                art.Skin=HollowSkin.Brick;
                art.Box(p+up*3.61f,V(.56f,1.33f,.57f),stone*1.12f,openBottom:true,openTop:true);
                // One continuous lip with a recessed dark flue.
                Vector3 Corner(int i,float radius,float y)
                    =>p+V(i==1||i==2?radius:-radius,y,i<2?radius:-radius);
                var soot=stone*.24f;
                for(int i=0;i<4;i++)
                {
                    int j=(i+1)%4;
                    void Run(float r,float h,float s,float k,Color c)
                        =>art.Quad(Corner(i,r,h),Corner(j,r,h),Corner(j,s,k),Corner(i,s,k),c);
                    Run(.258f,4.247f,.349f,4.271f,stone*.77f);
                    Run(.349f,4.271f,.349f,4.397f,stone);
                    Run(.349f,4.397f,.316f,4.43f,stone*1.17f);
                    Run(.316f,4.43f,.168f,4.43f,stone);
                    Run(.168f,4.43f,.168f,4.195f,soot);
                }
                art.Quad(Corner(0,.168f,4.195f),Corner(1,.168f,4.195f),
                         Corner(2,.168f,4.195f),Corner(3,.168f,4.195f),soot);
                art.Skin=HollowSkin.Wood;
            }

            void Interior(CottageLayout home)
            {
                var at=home.At;
                float length=home.Length;
                int style=home.Style;
                var spill=at+V(0,1.68f,-length*.54f);
                art.Spill(spill,new Color(1,.76f,.48f),4.4f,.74f);
                var air=root.GetComponentInParent<HollowAtmosphere>();
                if(air) air.Crystals.RoomLamp(root.TransformPoint(spill));
                art.Shade(home.Chest,V(.78f,.32f,.57f),.72f);
                if(home.ShortShelf) art.Shade(home.Shelf,V(.47f,.38f,1.17f),.63f);
                else art.Shade(home.Shelf-north*.2f,V(.87f,.38f,.55f),.69f);
                if(home.ExtraShelf) art.Shade(home.Extra,V(.47f,.38f,1.17f),.63f);
                if(style==0)
                {
                    // Rest the lamp on the counter toward the door, below the window.
                    art.Lantern(Counter(home)+up*(.7894f+.23f*.83f)+north*.44f,.83f);
                }
                else if(style==1)
                {
                    var lamp=at+V(1.30f,1.96f,-length+.37f);
                    art.Box(lamp+V(0,.25f,-.116f),V(.094f,.075f,.36f),beamEnd,openBack:true);
                    art.Lantern(lamp,.8f);
                }
                else
                {
                    // A high hanging light above the centre aisle, away from both cases.
                    var lamp=at+V(0,2.34f,-2.14f);
                    art.Skin=HollowSkin.Iron;
                    art.Rod(lamp+up*.23f,lamp+up*.36f,.024f,.024f,strap,5);
                    art.Rod(lamp+up*.32f,lamp+up*.36f,.082f,.092f,strap,8);
                    art.Skin=HollowSkin.Wood;
                    art.Lantern(lamp,.94f);
                }
            }

#endif
        }
    }
}
