using System;
using System.Collections.Generic;
using System.Linq;

namespace ForestRewrite
{
    public sealed class Point { public double x, y, z; public Point() {} public Point(double x,double y,double z) { this.x=x;this.y=y;this.z=z; } }
    public sealed class Plan { public List<Point> boundary; public object[] protectedAreas; }
    // Pure geometry shared by the runtime and the offline plan checker.
    public sealed class Boundary
    {
        public readonly Point[] Points;
        const double Epsilon=0.000001;
        public Boundary(IEnumerable<Point> points) { Points=points.ToArray(); Validate(); }
        static double Cross(Point a,Point b,Point c) { return (b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x); }
        static bool On(Point a,Point b,Point p) { return Math.Abs(Cross(a,b,p))<Epsilon && p.x>=Math.Min(a.x,b.x)-Epsilon && p.x<=Math.Max(a.x,b.x)+Epsilon && p.z>=Math.Min(a.z,b.z)-Epsilon && p.z<=Math.Max(a.z,b.z)+Epsilon; }
        static bool Intersects(Point a,Point b,Point c,Point d) { double x=Cross(a,b,c),y=Cross(a,b,d),z=Cross(c,d,a),w=Cross(c,d,b); return (x*y<0 && z*w<0)||On(a,b,c)||On(a,b,d)||On(c,d,a)||On(c,d,b); }
        public double Area { get { double a=0;for(int i=0;i<Points.Length;i++){var p=Points[i];var q=Points[(i+1)%Points.Length];a+=p.x*q.z-q.x*p.z;}return Math.Abs(a)*0.5; } }
        void Validate()
        {
            if(Points.Length<3 || Points.Length>256)throw new ArgumentException("Boundary needs 3–256 points.");
            foreach(var p in Points)if(p==null || !Finite(p.x)||!Finite(p.y)||!Finite(p.z))throw new ArgumentException("Non-finite boundary coordinate.");
            for(int i=0;i<Points.Length;i++) {
                var a=Points[i];var b=Points[(i+1)%Points.Length];
                if(Math.Abs(a.x-b.x)+Math.Abs(a.z-b.z)<Epsilon)throw new ArgumentException("Repeated adjacent boundary point.");
                for(int j=i+1;j<Points.Length;j++) { if(j==i+1 || (i==0 && j==Points.Length-1))continue;if(Intersects(a,b,Points[j],Points[(j+1)%Points.Length]))throw new ArgumentException("Boundary edges cross or touch: "+(i+1)+" and "+(j+1)); }
            }
            if(Area<1)throw new ArgumentException("Boundary has no usable area.");
        }
        static bool Finite(double n) { return !double.IsInfinity(n)&&!double.IsNaN(n); }
        public bool Contains(double x,double z)
        {
            bool inside=false;
            for(int i=0,j=Points.Length-1;i<Points.Length;j=i++) { var a=Points[j];var b=Points[i];double cross=(b.x-a.x)*(z-a.z)-(b.z-a.z)*(x-a.x);if(Math.Abs(cross)<Epsilon && x>=Math.Min(a.x,b.x)-Epsilon && x<=Math.Max(a.x,b.x)+Epsilon && z>=Math.Min(a.z,b.z)-Epsilon && z<=Math.Max(a.z,b.z)+Epsilon)return true;if((a.z>z)!=(b.z>z) && x<(b.x-a.x)*(z-a.z)/(b.z-a.z)+a.x)inside=!inside; }
            return inside;
        }
        public double BorderDistance(double x,double z)
        {
            double best=double.MaxValue;
            for(int i=0;i<Points.Length;i++){var a=Points[i];var b=Points[(i+1)%Points.Length];double dx=b.x-a.x,dz=b.z-a.z,t=Math.Max(0,Math.Min(1,((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz)));double px=x-a.x-t*dx,pz=z-a.z-t*dz;best=Math.Min(best,px*px+pz*pz);}return Math.Sqrt(best);
        }
        public bool Allows(double x,double z,double inset=0) { return Contains(x,z) && BorderDistance(x,z)>=inset; }
        public bool IntersectsRect(double minX,double minZ,double maxX,double maxZ)
        {
            var corners=new[]{new Point(minX,0,minZ),new Point(maxX,0,minZ),new Point(maxX,0,maxZ),new Point(minX,0,maxZ)};
            if(corners.Any(p=>Contains(p.x,p.z)) || Points.Any(p=>p.x>=minX && p.x<=maxX && p.z>=minZ && p.z<=maxZ))return true;
            for(int i=0;i<Points.Length;i++)for(int j=0;j<4;j++)if(Intersects(Points[i],Points[(i+1)%Points.Length],corners[j],corners[(j+1)%4]))return true;
            return false;
        }
        public Boundary Clip(double minX,double minZ,double maxX,double maxZ)
        {
            var result=Points.ToList();
            for(int side=0;side<4;side++) {
                int axis=side%2;double limit=side<2?(axis==0?minX:minZ):(axis==0?maxX:maxZ);bool lower=side<2;
                Func<Point,double> coordinate=p=>axis==0?p.x:p.z;
                Func<Point,bool> inside=p=>lower?coordinate(p)>=limit:coordinate(p)<=limit;
                var input=result;result=new List<Point>();if(input.Count==0)break;
                var previous=input[input.Count-1];
                foreach(var current in input) { if(inside(current)!=inside(previous)) { double t=(limit-coordinate(previous))/(coordinate(current)-coordinate(previous));result.Add(new Point(previous.x+t*(current.x-previous.x),previous.y+t*(current.y-previous.y),previous.z+t*(current.z-previous.z))); }if(inside(current))result.Add(current);previous=current; }
            }
            // Remove coincident vertices introduced at a clipping corner.
            for(int i=result.Count-1;i>=0 && result.Count>1;i--) {var a=result[i];var b=result[(i+1)%result.Count];if(Math.Abs(a.x-b.x)+Math.Abs(a.z-b.z)<Epsilon)result.RemoveAt(i);}
            return new Boundary(result);
        }
    }
}
