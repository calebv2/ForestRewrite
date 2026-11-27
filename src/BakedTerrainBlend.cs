using System;
namespace ForestRewrite {
 internal static class BakedTerrainBlend {
  // Distances to the edge of the retained terrain, in metres. No change outside it.
  internal static void Apply(float[,] native,float[,] baked,bool[,] mask,float stepX,float stepZ,float width) {
   int h=native.GetLength(0),w=native.GetLength(1),mh=mask.GetLength(0),mw=mask.GetLength(1);
   if(h!=mh+1||w!=mw+1||baked.GetLength(0)!=h||baked.GetLength(1)!=w||width<=0||stepX<=0||stepZ<=0)throw new ArgumentException("Invalid terrain blend grids");
   var distance=new float[h,w];
   for(int z=0;z<h;z++)for(int x=0;x<w;x++) {
    bool covered=(z<mh&&x<mw&&mask[z,x])||(z>0&&x<mw&&mask[z-1,x])||(z<mh&&x>0&&mask[z,x-1])||(z>0&&x>0&&mask[z-1,x-1]);
    distance[z,x]=covered?width:0;
   }
   for(int z=0;z<h;z++)for(int x=0;x<w;x++){float d=distance[z,x];if(x>0)d=Math.Min(d,distance[z,x-1]+stepX);if(z>0)d=Math.Min(d,distance[z-1,x]+stepZ);distance[z,x]=d;}
   for(int z=h-1;z>=0;z--)for(int x=w-1;x>=0;x--){float d=distance[z,x];if(x+1<w)d=Math.Min(d,distance[z,x+1]+stepX);if(z+1<h)d=Math.Min(d,distance[z+1,x]+stepZ);distance[z,x]=d;}
   for(int z=0;z<h;z++)for(int x=0;x<w;x++){float t=distance[z,x]/width;t=t*t*(3-2*t);native[z,x]=native[z,x]+(baked[z,x]-native[z,x])*t;}
  }
 }
}
