#if FOREST_CLIENT
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        sealed partial class HollowArt
        {
            // Coordinates in the original 256 x 256 Flower_Diffuse_256 sheet.
            // Index the two sides independently so their normals never cancel.
            void PlantPoint(Vector3 p,Color color,HollowSkin surface,float x,float y)
            {
                Point(p,color);
                atlas.Add(new Vector3(x/256f,1-y/256f,(float)surface));
            }
            void PlantFace(int i,int a,int b,int c,bool back)
            {
                faces.Add(i+a);faces.Add(i+(back?c:b));faces.Add(i+(back?b:c));
            }
            static Color ShadeLeaf(Color tint,float value) =>
                new Color(tint.r*value,tint.g*value,tint.b*value);

            // A curled blade with a raised midrib. The long axis follows the
            // actual plant, never the camera. The back has its own softer tint.
            internal void Leaf(Vector3 root,Vector3 reach,Vector3 across,Vector3 arch,Color tint,bool midrib=false)
            {
                var shoulder=root+reach*.42f+arch;
                var ridge=shoulder+arch*.18f;
                var end=root+reach;
                var tail=root+reach*.78f+arch*.74f;
                for(int side=0;side<2;side++)
                {
                    int k=Mark;
                    var c=side==0?tint:ShadeLeaf(tint,.84f);
                    PlantPoint(root,ShadeLeaf(c,.68f),HollowSkin.Leaf,142,229);
                    PlantPoint(shoulder-across,c,HollowSkin.Leaf,106,161);
                    PlantPoint(tail-across*.62f,c,HollowSkin.Leaf,122,106);
                    PlantPoint(end,Color.Lerp(c,new Color(.72f,.94f,.41f),.29f),HollowSkin.Leaf,141,68);
                    PlantPoint(tail+across*.66f,c,HollowSkin.Leaf,161,106);
                    PlantPoint(shoulder+across,c,HollowSkin.Leaf,177,161);
                    if(midrib)
                    {
                        PlantPoint(ridge,ShadeLeaf(c,1.08f),HollowSkin.Leaf,142,157);
                        for(int j=0;j<6;j++) PlantFace(k,6,j,(j+1)%6,side!=0);
                    }
                    else
                    {
                        // Keep the curved outline of the smaller fronds without
                        // adding a raised central vertex to every ground plant.
                        PlantFace(k,0,1,5,side!=0);PlantFace(k,1,2,5,side!=0);
                        PlantFace(k,2,4,5,side!=0);PlantFace(k,2,3,4,side!=0);
                    }
                }
            }

            // Shared rings keep the stem continuous, including the bend over
            // the rim. The paths lie close to the vertical / forward plane.
            void Stalk(float radius, Color tint, params Vector3[] path)
            {
                for(int i=0;i<path.Length;i++)
                {
                    int k=Mark;
                    var axis=(path[System.Math.Min(i+1,path.Length-1)]-path[System.Math.Max(i-1,0)]).normalized;
                    var u=Vector3.Cross(axis,Vector3.right).normalized;
                    var v=Vector3.Cross(axis,u);
                    float t=i/(float)(path.Length-1);
                    for(int j=0;j<3;j++)
                    {
                        float theta=j*2.0943951f;
                        var d=u*Mathf.Cos(theta)+v*Mathf.Sin(theta);
                        PlantPoint(path[i]+d*(radius*(1-.36f*t)),tint,HollowSkin.Leaf,207+10*j,218-156*t);
                        if(i==0)continue;
                        int next=(j+1)%3;
                        PlantFace(k-3,j,next,next+3,false);
                        PlantFace(k-3,j,next+3,j+3,false);
                    }
                }
            }

            void Blossom(Vector3 p,Vector3 axis,float size,Color petal,float angle,bool blue)
            {
                // Each petal cups forward from the calyx and catches the
                // nearby sill light at a slightly different angle.
                var u=Vector3.Cross(Vector3.up,axis).normalized;
                var v=Vector3.Cross(axis,u);
                for(int j=0;j<5;j++)
                {
                    float t=j*1.2566371f+angle;
                    var outward=(u*Mathf.Cos(t)+v*Mathf.Sin(t))*size;
                    var width=Vector3.Cross(axis,outward);
                    var lift=axis*(size*(.32f+.14f*Mathf.Sin(j*4+angle)));
                    for(int side=0;side<2;side++)
                    {
                        int k=Mark;
                        var c=side==0?petal:ShadeLeaf(petal,.83f);
                        var tip=Color.Lerp(c,new Color(1,.93f,.84f),.18f);
                        void Petal(Vector3 pos,Color tint,float x,float y)
                        {
                            PlantPoint(pos,tint,HollowSkin.Petal,blue?48+x*.93f:80+x,blue?110+y*135:145-y*137);
                        }
                        Petal(p,c,0,0);
                        Petal(p+outward*.55f-width*.321f+lift*.32f,c,-36,.56f);
                        Petal(p+outward*.89f-width*.249f+lift,tip,-27,.83f);
                        Petal(p+outward+lift*.94f,tip,0,.97f);
                        Petal(p+outward*.90f+width*.24f+lift*.84f,tip,27,.83f);
                        Petal(p+outward*.54f+width*.321f+lift*.28f,c,36,.56f);
                        for(int l=1;l<5;l++)PlantFace(k,0,l,l+1,side!=0);
                    }
                }
                // A rounded amber centre, shared by all five petals.
                Skin=HollowSkin.Plain;
                var heart=Glow(new Color(1,.70f,.20f));
                for(int i=0;i<7;i++)
                {
                    Vector3 Rim(int n)=>p+(u*Mathf.Cos(n*.8975979f)+v*Mathf.Sin(n*.8975979f))*size*.253f;
                    Tri(p+axis*size*.18f,Rim(i),Rim(i+1),heart);
                    Paint(Mark-3,Glow(new Color(1,.93f,.48f)));
                }
            }

            internal void WindowGarden(Vector3 centre,int style,float side,Color oak,Color dark)
            {
                // Local Y zero is the lip of the trough. Its flat back is
                // recessed in the wall. The front flares out over two brackets.
                Vector3 At(float x,float y,float z)=>centre+new Vector3(x,y,z);
                var soil=new Color(.185f,.105f,.055f);
                var brass=new Color(.59f,.365f,.158f);
                Skin=HollowSkin.Wood;
                Vector3 Edge(int j,float y,float inset)
                {
                    var v=At(0,y,0);
                    float x=.573f-inset,z=.175f-inset;
                    switch(j%8)
                    {
                        case 0:return v+new Vector3(-x+.064f,0,z);
                        case 1:return v+new Vector3(x-.064f,0,z);
                        case 2:return v+new Vector3(x,0,z-.064f);
                        case 3:return v+new Vector3(x,0,-z+.038f);
                        case 4:return v+new Vector3(x-.04f,0,-z);
                        case 5:return v+new Vector3(-x+.04f,0,-z);
                        case 6:return v+new Vector3(-x,0,-z+.038f);
                        default:return v+new Vector3(-x,0,z-.064f);
                    }
                }
                for(int j=0;j<8;j++)
                {
                    var a=Edge(j,-.244f,.047f);var b=Edge(j+1,-.244f,.047f);
                    var c=Edge(j,-.054f,.011f);var d=Edge(j+1,-.054f,.011f);
                    var e=Edge(j,-.044f,-.009f);var f=Edge(j+1,-.044f,-.009f);
                    var g=Edge(j,0,0);var h=Edge(j+1,0,0);
                    var l=Edge(j,-.016f,.039f);var r=Edge(j+1,-.016f,.039f);
                    Quad(a,b,d,c,oak);Quad(c,d,f,e,dark);Quad(e,f,h,g,dark);Quad(g,h,r,l,oak);
                    Tri(At(0,-.244f,0),b,a,dark);
                    Skin=HollowSkin.Moss;
                    Tri(At(0,-.004f,0),l,r,soil);
                    Skin=HollowSkin.Wood;
                }
                int fittings=Mark;
                for(int j=-1;j<=1;j+=2)
                {
                    Skin=HollowSkin.Iron;
                    var at=At(j*.406f,-.15f,.15f);
                    Box(at,new Vector3(.045f,.191f,.021f),brass,Quaternion.Euler(10.7f,0,0));
                    Rod(at+Vector3.forward*.006f,at+Vector3.forward*.022f,.015f,.013f,dark,6);
                    Skin=HollowSkin.Wood;
                    Beam(At(j*.406f,-.235f,.095f),At(j*.406f,-.366f,-.18f),.065f,.065f,dark);
                }
                NearOnly(fittings);
                var green=new Color(.235f,.60f,.32f);
                var jade=new Color(.125f,.494f,.365f);
                var lime=new Color(.56f,.81f,.31f);
                var blossom=style==1?new Color(.22f,.806f,.99f):style==0?
                    new Color(1,.31f,.49f):new Color(.93f,.52f,.95f);
                var accent=style==1?new Color(.73f,.78f,1f):style==0?
                    new Color(1,.61f,.31f):new Color(1,.40f,.615f);
                float phase=style*1.73f+side;
                for(int j=-1;j<=1;j++)
                {
                    float x=j*.351f+.027f*Mathf.Sin(j+phase);
                    var seed=At(x,-.024f,.019f);
                    float t=phase+j*2.34f;
                    float height=.244f+.044f*Mathf.Sin(t)+(j==0?.092f:0);
                    var bud=At(x+.052f*Mathf.Sin(phase+3*j),height,.063f+.035f*Mathf.Cos(t));
                    var basePoint=Vector3.Lerp(seed,bud,.42f)+new Vector3(.025f*Mathf.Cos(t),0,-.012f);
                    Stalk(.012f,green,seed,basePoint,bud);
                    Blossom(bud,new Vector3(.31f*Mathf.Sin(t),.56f+.29f*Mathf.Cos(t),1).normalized,
                        j==0?.134f:.111f+.009f*Mathf.Sin(t),j==0?accent:blossom,t,style==1);
                    for(int n=-1;n<=1;n++)
                    {
                        float twist=n*1.34f+.31f*Mathf.Sin(t+n);
                        var dir=new Vector3(Mathf.Sin(twist),0,Mathf.Cos(twist));
                        var across=Vector3.Cross(Vector3.up,dir);
                        var rise=n==0?.062f+.028f*Mathf.Sin(t):.141f+.047f*Mathf.Sin(t+n);
                        var roll=across*.073f+Vector3.up*(.025f*Mathf.Cos(twist+t));
                        var bend=Vector3.up*(.077f+.013f*Mathf.Cos(t+n))+across*(.023f*Mathf.Sin(t-n));
                        Leaf(seed,dir*(n==0?.257f:.19f)+Vector3.up*rise,roll,bend,n==0?jade:green,true);
                    }
                    int small=Mark;
                    Leaf(basePoint,new Vector3(.138f*side,.071f,.062f),new Vector3(-.018f*side,.018f,.048f),
                         Vector3.up*.042f,lime);
                    NearOnly(small);
                }
                // One off-centre trailing sprig grows over the rim. All petioles
                // are attached to the stem and end outside the trough wall.
                int vine=Mark;
                float offset=side*(style==2?-.218f:.254f);
                var trail=new[] {
                    At(offset,-.019f,.075f), At(offset+.008f*side,.048f,.153f),
                    At(offset,.046f,.205f), At(offset-.028f*side,-.017f,.237f),
                    At(offset-.047f*side,-.115f,.251f), At(offset-.022f*side,-.213f,.238f),
                    At(offset+.018f*side,-.299f,.219f)
                };
                Stalk(.009f,jade,trail);
                for(int i=0;i<5;i++)
                {
                    float t=i*.25f;
                    var node=trail[i+2];
                    float sign=(i%2==0?1:-1)*side;
                    Leaf(node,new Vector3(sign*(.13f-t*.08f),-.083f,.018f),
                         new Vector3(.026f,sign*.038f,.012f),Vector3.forward*.031f,i%3==1?lime:green,true);
                }
                NearOnly(vine);
                Skin=HollowSkin.Wood;
            }
        }
    }
}
#endif

