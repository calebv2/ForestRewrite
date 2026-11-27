using System;
using System.Collections.Generic;
using UnityEngine;

namespace ForestRewrite
{
    static partial class BaseRiverRoute
    {
        const float JoinLength = 52f;
        const float ChannelHalfWidthIncrease = .40f;
        const float TessellationStep = 3f;
        const float TriggerSegmentLength = 22f;

        static Point[] Smooth(Point[] anchors, Func<float,float> widthAllowance)
        {
            var controls = (Point[])anchors.Clone();
            var distance = Distances(anchors);
            for (int i = 2; i < controls.Length - 2; i++)
            {
                if (distance[i] < JoinLength) continue;
                var center = anchors[i].Center;
                Vector3 blended = (anchors[i-2].Center + anchors[i-1].Center*2 + center*4 +
                    anchors[i+1].Center*2 + anchors[i+2].Center) / 10;
                var shift = Horizontal(blended-center);
                float strength = Mathf.SmoothStep(0,1,(distance[i]-JoinLength)/20);
                shift = Vector2.ClampMagnitude(shift,5f)*strength;
                float width = Mathf.Lerp(anchors[i].HalfWidth,(anchors[i-1].HalfWidth + anchors[i+1].HalfWidth)*.5f,.25f*strength);
                controls[i] = new Point(center.x+shift.x,center.z+shift.y,center.y,width);
            }

            var arc = Distances(controls);
            var x = Channel(point => point.Center.x);
            var z = Channel(point => point.Center.z);
            var y = Channel(point => point.Center.y);
            var widthValues = Channel(point => point.HalfWidth);
            var result = new List<Point>(controls.Length*4) { controls[0] };
            for (int i = 0; i < controls.Length - 1; i++)
            {
                // Keep the exact surveyed stock mouth and the perpendicular border crossing.
                float length = arc[i+1]-arc[i];
                int sections = distance[i] < JoinLength || i == controls.Length-2 ? 1 : Mathf.CeilToInt(length/TessellationStep);
                for (int j = 1; j < sections; j++)
                {
                    float t = j/(float)sections;
                    result.Add(new Point(x.Sample(i,t,length),z.Sample(i,t,length),y.Sample(i,t,length),widthValues.Sample(i,t,length)));
                }
                result.Add(controls[i+1]);
            }
            var rows = result.ToArray();
            var channelDistances = Distances(rows);
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                // Keep the surveyed mouth widths, then widen and deepen the new channel gradually.
                float widen = 1 + ChannelHalfWidthIncrease *
                    Mathf.SmoothStep(0,1,(channelDistances[i]-65)/100) * widthAllowance(row.Center.z);
                float depth = Mathf.SmoothStep(JoinDepth,Depth,(channelDistances[i]-28)/95);
                rows[i] = new Point(row.Center.x,row.Center.z,row.Center.y,row.HalfWidth*widen,row.ExistingWater,depth);
            }
            return rows;

            MonotoneChannel Channel(Func<Point,float> read)
            {
                var values = Array.ConvertAll(controls,point => read(point));
                return new MonotoneChannel(arc,values);
            }
        }

        static float WidthThroughConstrainedReach(float z, float minZ, float maxZ, float blend, float minimum)
        {
            float outside = Mathf.Max(0,Mathf.Max(minZ-z,z-maxZ));
            return Mathf.SmoothStep(minimum,1,outside/blend);
        }

        static float[] Distances(Point[] path)
        {
            var distances = new float[path.Length];
            for (int i = 1; i < path.Length; i++)
                distances[i] = distances[i-1]+Vector2.Distance(Horizontal(path[i-1].Center),Horizontal(path[i].Center));
            return distances;
        }

        readonly struct MonotoneChannel
        {
            readonly float[] values, slopes;

            internal MonotoneChannel(float[] distance, float[] values)
            {
                this.values = values;
                slopes = new float[values.Length];
                float lastLength = distance[1]-distance[0];
                float lastSlope = (values[1]-values[0])/lastLength;
                slopes[0] = lastSlope;
                for (int i = 1; i < values.Length-1; i++)
                {
                    float length = distance[i+1]-distance[i];
                    float nextSlope = (values[i+1]-values[i])/length;
                    if (lastSlope*nextSlope > 0)
                    {
                        float previousWeight = 2*length+lastLength;
                        float nextWeight = length+2*lastLength;
                        slopes[i] = (previousWeight+nextWeight)/(previousWeight/lastSlope+nextWeight/nextSlope);
                    }
                    lastLength = length;
                    lastSlope = nextSlope;
                }
                slopes[slopes.Length-1] = lastSlope;
            }

            internal float Sample(int i, float t, float length)
            {
                float t2 = t*t, t3 = t2*t;
                return (2*t3-3*t2+1)*values[i]+(t3-2*t2+t)*length*slopes[i]+
                    (-2*t3+3*t2)*values[i+1]+(t3-t2)*length*slopes[i+1];
            }
        }

        internal static Point[] CollisionPath(Point[] path)
        {
            var result = new List<Point> { path[0] };
            for (int first = 0; first < path.Length-1;)
            {
                int last = first+1;
                while (last < path.Length-1 && CanJoin(last+1)) last++;
                result.Add(path[last]);
                first = last;

                bool CanJoin(int candidate)
                {
                    if (path[first].ExistingWater || path[candidate].ExistingWater) return false;
                    var a = path[first];
                    var b = path[candidate];
                    Vector2 edge = Horizontal(b.Center-a.Center);
                    float square = edge.sqrMagnitude;
                    if (square > TriggerSegmentLength*TriggerSegmentLength || square < .001f) return false;
                    for (int i = first+1; i < candidate; i++)
                    {
                        var point = path[i];
                        var offset = Horizontal(point.Center-a.Center);
                        float t = Mathf.Clamp01(Vector2.Dot(offset,edge)/square);
                        if ((offset-edge*t).sqrMagnitude > .64f || Mathf.Abs(point.Center.y-Mathf.Lerp(a.Center.y,b.Center.y,t)) > .3f ||
                        Mathf.Abs(point.HalfWidth-Mathf.Lerp(a.HalfWidth,b.HalfWidth,t)) > .6f ||
                        Mathf.Abs(point.ChannelDepth-Mathf.Lerp(a.ChannelDepth,b.ChannelDepth,t)) > .12f) return false;
                    }
                    return true;
                }
            }
            return result.ToArray();
        }
    }
}
