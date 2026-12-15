using System;
using System.Collections.Generic;
using UnityEngine;

namespace ForestRewrite
{
    static partial class BaseRiverRoute
    {
        internal const float Depth = 5f;
        const float JoinDepth = 1.45f;
        const float JoinBankBlend = 8f;
        const float BankBlend = 11f;
        const float MaximumCut = 54f;
        const float MaximumFill = 45f;

        internal readonly struct Point
        {
            internal readonly Vector3 Center;
            internal readonly float HalfWidth, ChannelDepth;
            internal readonly bool ExistingWater;

            internal Point(float x, float z, float level, float halfWidth, bool existingWater = false, float channelDepth = JoinDepth)
            {
                Center = new Vector3(x, level, z);
                HalfWidth = halfWidth;
                ExistingWater = existingWater;
                ChannelDepth = channelDepth;
            }
        }

        internal sealed class Grade
        {
            readonly int x, z;
            readonly float[,] before, after;
            internal readonly float Cut, Fill;

            internal Grade(int x, int z, float[,] before, float[,] after, float cut, float fill)
            {
                this.x = x;
                this.z = z;
                this.before = before;
                this.after = after;
                Cut = cut;
                Fill = fill;
            }

            internal void Apply(TerrainData terrain) => terrain.SetHeights(x, z, after);
            internal void Restore(TerrainData terrain) => RestoreHeights(terrain, false);
            internal void RestoreHeights(TerrainData terrain, bool delayLod)
            {
                var current = terrain.GetHeights(x, z, before.GetLength(1), before.GetLength(0));
                for (int row = 0; row < current.GetLength(0); row++)
                for (int col = 0; col < current.GetLength(1); col++)
                    if (before[row, col] != after[row, col] && Mathf.Abs(current[row, col] - after[row, col]) <= .000031f)
                        current[row, col] = before[row, col];
                if (delayLod) terrain.SetHeightsDelayLOD(x, z, current);
                else terrain.SetHeights(x, z, current);
            }
        }

        internal static Grade Survey(TerrainData terrain, Vector3 origin, Point[] path, Func<float, float, bool> canGrade = null,
            bool meetWaterfall = false)
        {
            Vector2 min = Vector2.one * float.PositiveInfinity;
            Vector2 max = Vector2.one * float.NegativeInfinity;
            float searchRadius = 0;
            var terrainMax = origin + terrain.size;
            foreach (Point point in path)
            {
                Vector2 center = Horizontal(point.Center);
                if (center.x < origin.x || center.x > terrainMax.x || center.y < origin.z || center.y > terrainMax.z)
                    throw new InvalidOperationException("The river centerline falls outside the base terrain.");
                Vector2 margin = Vector2.one * (point.HalfWidth + BankBlend + 1);
                min = Vector2.Min(min, center - margin);
                max = Vector2.Max(max, center + margin);
                searchRadius = Mathf.Max(searchRadius,margin.x);
            }

            Vector3 step = terrain.heightmapScale;
            int x0 = Mathf.Max(0,Mathf.FloorToInt((min.x - origin.x) / step.x));
            int z0 = Mathf.Max(0,Mathf.FloorToInt((min.y - origin.z) / step.z));
            int x1 = Mathf.Min(terrain.heightmapResolution-1,Mathf.CeilToInt((max.x - origin.x) / step.x));
            int z1 = Mathf.Min(terrain.heightmapResolution-1,Mathf.CeilToInt((max.y - origin.z) / step.z));

            float[,] before = terrain.GetHeights(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
            var heights = (float[,])before.Clone();
            var nearest = new float[heights.GetLength(0),heights.GetLength(1)];
            float radiusSquared = searchRadius*searchRadius;
            var endpoint = path[path.Length - 1].Center;
            bool openEdge = Mathf.Abs(endpoint.z-origin.z)<.01f || Mathf.Abs(endpoint.z-terrainMax.z)<.01f ||
                Mathf.Abs(endpoint.x-origin.x)<.01f || Mathf.Abs(endpoint.x-terrainMax.x)<.01f;

            // Survey each segment's immediate corridor instead of comparing every point in
            // the route's bounding rectangle to the entire river.
            for (int section=0; section<path.Length-1; section++)
            {
                var a = path[section];
                var b = path[section+1];
                var sectionA = new SurfaceSection(a.Center,BankVector(path,section));
                var sectionB = new SurfaceSection(b.Center,BankVector(path,section+1));
                Vector2 start = Horizontal(a.Center), end = Horizontal(b.Center), edge = end-start;
                if (edge.sqrMagnitude < .0001f) throw new InvalidOperationException("River route has duplicate points.");
                float inverseLength = 1/edge.sqrMagnitude;
                float stripRadius = Mathf.Max(a.HalfWidth,b.HalfWidth)+2;
                int firstX = Mathf.Max(x0,Mathf.FloorToInt((Mathf.Min(start.x,end.x)-searchRadius-origin.x)/step.x));
                int firstZ = Mathf.Max(z0,Mathf.FloorToInt((Mathf.Min(start.y,end.y)-searchRadius-origin.z)/step.z));
                int lastX = Mathf.Min(x1,Mathf.CeilToInt((Mathf.Max(start.x,end.x)+searchRadius-origin.x)/step.x));
                int lastZ = Mathf.Min(z1,Mathf.CeilToInt((Mathf.Max(start.y,end.y)+searchRadius-origin.z)/step.z));
                for (int z=firstZ; z<=lastZ; z++)
                for (int x=firstX; x<=lastX; x++)
                {
                    var position = new Vector2(origin.x+x*step.x,origin.z+z*step.z);
                    var offset = position-start;
                    float t = Mathf.Clamp01(Vector2.Dot(offset,edge)*inverseLength);
                    float sqr = (offset-edge*t).sqrMagnitude;
                    if (sqr>=radiusSquared) continue;
                    int row = z-z0, col = x-x0;
                    float level = Mathf.Lerp(a.Center.y,b.Center.y,t);
                    float halfWidth = Mathf.Lerp(a.HalfWidth,b.HalfWidth,t);
                    float distance = Mathf.Sqrt(sqr);
                    bool onSurface = false;
                    if (sqr <= stripRadius*stripRadius &&
                        TrySurfaceSample(sectionA,sectionB,position,out float surfaceLevel,out float along,out float across))
                    {
                        onSurface = true;
                        t = along;
                        level = surfaceLevel;
                        halfWidth = Mathf.Lerp(a.HalfWidth,b.HalfWidth,t);
                        distance = Mathf.Abs(across)*halfWidth;
                    }
                    float previous = nearest[row,col];
                    // Inside the strip, the bank height follows the actual visible water plane.
                    // A nearby centerline projection must not replace that cross section at a bend.
                    float priority = sqr+1+(onSurface?0:radiusSquared);
                    if (previous>0 && priority>=previous) continue;
                    nearest[row,col] = priority;
                    float actual = origin.y+before[row,col]*step.y;
                    float bankDistance = distance-halfWidth;
                    float depth = Mathf.Lerp(a.ChannelDepth,b.ChannelDepth,t);
                    float bankBlend = Mathf.Lerp(JoinBankBlend,BankBlend,Mathf.InverseLerp(JoinDepth,Depth,depth));
                    heights[row,col] = before[row,col];
                    if (bankDistance>=bankBlend || (a.ExistingWater && b.ExistingWater) ||
                        (canGrade!=null && !canGrade(position.x,position.y))) continue;

                    // Preserve the bed under the stock overlap. Keep an open terminal wet
                    // at the terrain boundary while leaving ordinary short routes blended.
                    float fade = a.ExistingWater ? Mathf.SmoothStep(0,1,t) : 1;
                    if (!openEdge && !meetWaterfall && section==path.Length-2) fade *= Mathf.SmoothStep(1,0,t);
                    float bankProfile = Mathf.SmoothStep(0,1,Mathf.InverseLerp(halfWidth*.28f,halfWidth,distance));
                    float bed = level+Mathf.Lerp(-depth,.28f,bankProfile);
                    float weight = fade*(1-Mathf.SmoothStep(0,1,bankDistance/bankBlend));
                    heights[row,col] += (bed-actual)*weight/step.y;
                }
            }

            float cut = 0, fill = 0;
            for (int z = 0; z < heights.GetLength(0); z++)
            for (int x = 0; x < heights.GetLength(1); x++)
            {
                float change = (heights[z,x]-before[z,x])*step.y;
                cut = Mathf.Max(cut, -change);
                fill = Mathf.Max(fill, change);
            }
            if (cut>MaximumCut || fill>MaximumFill)
                throw new InvalidOperationException(FormattableString.Invariant($"River grading exceeds the surveyed corridor (cut={cut:F1}m, fill={fill:F1}m)."));
            return new Grade(x0, z0, before, heights, cut, fill);
        }

        internal static Mesh Surface(Point[] path, Vector3? startTangent = null)
        {
            const int columns = 3;
            var vertices = new Vector3[path.Length * columns];
            var uv = new Vector2[vertices.Length];
            var flow = new Vector2[vertices.Length];
            var normalizedUv = new Vector2[vertices.Length];
            var colors = new Color[vertices.Length];
            var triangles = new int[(path.Length - 1) * (columns - 1) * 6];
            float length = 0;
            for (int i = 1; i < path.Length; i++) length += Vector3.Distance(path[i].Center, path[i - 1].Center);
            float directionSign = path[0].Center.y <= path[path.Length - 1].Center.y ? 1 : -1;
            float distance = 0;
            for (int i = 0; i < path.Length; i++)
            {
                Point point = path[i];
                Vector3 tangent = i == 0 && startTangent.HasValue ? startTangent.Value : Tangent(path,i);
                Vector3 across = Vector3.Cross(Vector3.up,tangent)*point.HalfWidth;
                if (i > 0) distance += Vector3.Distance(point.Center, path[i - 1].Center);
                for (int col = 0; col < columns; col++)
                {
                    int vertex = i * columns + col;
                    float row = col / (float)(columns - 1);
                    float lateral = row * 2f - 1f;
                    vertices[vertex] = point.Center + lateral * across;
                    uv[vertex] = new Vector2(row, directionSign * distance / 8f);
                    normalizedUv[vertex] = new Vector2(row, directionSign * distance / length);
                    flow[vertex] = new Vector2((.5f - row) * .01f, .5f);
                    colors[vertex] = Color.black;
                    if (i == path.Length - 1 || col == columns - 1) continue;
                    int triangle = (i * (columns - 1) + col) * 6;
                    triangles[triangle] = vertex;
                    triangles[triangle + 1] = vertex + columns;
                    triangles[triangle + 2] = vertex + 1;
                    triangles[triangle + 3] = vertex + 1;
                    triangles[triangle + 4] = vertex + columns;
                    triangles[triangle + 5] = vertex + columns + 1;
                }
            }
            var mesh = new Mesh
            {
                name = "Base river water surface", vertices = vertices, uv = uv, uv3 = normalizedUv, uv4 = flow,
                colors = colors, triangles = triangles
            };
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        internal static Vector3 Tangent(Point[] path, int i)
        {
            Vector3 direction = path[Math.Min(i + 1, path.Length - 1)].Center - path[Math.Max(i - 1, 0)].Center;
            direction.y = 0;
            return direction.normalized;
        }

        static Vector3 BankVector(Point[] path, int i) => Vector3.Cross(Vector3.up,Tangent(path,i))*path[i].HalfWidth;

        readonly struct SurfaceSection
        {
            internal readonly Vector3 Left, Center, Right;

            internal SurfaceSection(Vector3 center, Vector3 side)
            {
                Left=center-side;
                Center=center;
                Right=center+side;
            }
        }

        static bool TrySurfaceSample(SurfaceSection first, SurfaceSection second, Vector2 point,
            out float level, out float along, out float across)
        {
            if (Triangle(first.Left,second.Left,first.Center,point,out level,out float b,out float c))
            { along=b; across=c-1; return true; }
            if (Triangle(first.Center,second.Left,second.Center,point,out level,out b,out c))
            { along=b+c; across=-b; return true; }
            if (Triangle(first.Center,second.Center,first.Right,point,out level,out b,out c))
            { along=b; across=c; return true; }
            if (Triangle(first.Right,second.Center,second.Right,point,out level,out b,out c))
            { along=b+c; across=1-b; return true; }
            along=0;
            across=0;
            return false;
        }

        static bool Triangle(Vector3 a, Vector3 b, Vector3 c, Vector2 point, out float height, out float v, out float w)
        {
            height=v=w=0;
            float bx=b.x-a.x, bz=b.z-a.z, cx=c.x-a.x, cz=c.z-a.z;
            float determinant=bx*cz-bz*cx;
            if (Mathf.Abs(determinant)<.0001f) return false;
            float x=point.x-a.x, z=point.y-a.z;
            v=(x*cz-z*cx)/determinant;
            w=(bx*z-bz*x)/determinant;
            if (v<-.0001f || w<-.0001f || v+w>1.0001f) return false;
            height=a.y+(b.y-a.y)*v+(c.y-a.y)*w;
            return true;
        }

        static Vector2 Horizontal(Vector3 point) => new Vector2(point.x, point.z);
    }
}
