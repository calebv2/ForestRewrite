#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    sealed class BaseRiverSurfaceJoin
    {
        readonly struct Seam
        {
            readonly Vector3 start, end, startNormal, endNormal;
            readonly Vector2 across, along;
            readonly float length;

            internal Seam(Vector3 start, Vector3 end, Vector3 startNormal, Vector3 endNormal)
            {
                this.start = start;
                this.end = end;
                this.startNormal = startNormal;
                this.endNormal = endNormal;
                Vector2 edge = new Vector2(end.x - start.x, end.z - start.z);
                length = edge.magnitude;
                along = edge / length;
                across = new Vector2(-along.y, along.x);
            }

            Vector2 Offset(Vector3 point) => new Vector2(point.x - start.x, point.z - start.z);
            internal float Distance(Vector3 point) => Vector2.Dot(Offset(point), across);
            internal float MeasureAlong(Vector3 point) => Vector2.Dot(Offset(point), along);
            float Fraction(Vector3 point) => Mathf.Clamp01(MeasureAlong(point) / length);
            internal float Height(Vector3 point) => Mathf.Lerp(start.y, end.y, Fraction(point));
            internal Vector3 Normal(Vector3 point) => Vector3.Lerp(startNormal, endNormal, Fraction(point)).normalized;
        }

        static readonly Vector3 springWest = new Vector3(-328.30917f, 153.12991f, -402.36462f);
        static readonly Vector3 springCorner = new Vector3(-312.9194f, 153.12991f, -405.65753f);
        static readonly Vector3 springEast = new Vector3(-302.94562f, 153.12991f, -396.50525f);
        static readonly Vector3 springWestNormal = new Vector3(-.02318f, .99879f, -.04339f);
        static readonly Vector3 springCornerNormal = new Vector3(.01021f, .99899f, -.04373f);
        static readonly Vector3 springEastNormal = new Vector3(.03959f, .99904f, -.01890f);
        internal static readonly BaseRiverSurfaceJoin Spring = new BaseRiverSurfaceJoin(23, 81,
            new Seam(springCorner, springWest, springCornerNormal, springWestNormal),
            new Seam(springEast, springCorner, springEastNormal, springCornerNormal));
        internal static readonly BaseRiverSurfaceJoin Gully = new BaseRiverSurfaceJoin(13, 36,
            new Seam(new Vector3(-250.00208f, 121.29663f, 511.43024f), new Vector3(-206.9018f, 121.37431f, 575.0962f),
                new Vector3(-.02262f, .99896f, .03958f), new Vector3(-.07692f, .99459f, .06980f)),
            trimSpan: new Vector2(48f, 72.5f));

        readonly Seam edge;
        readonly Seam? shoulder;
        readonly Vector2? trimSpan;
        readonly int nativeVertices, nativeIndices;
        // Unity 2020.3 uses this snapshot internally for meshes with CPU access disabled.
        static readonly ConstructorInfo readOnlySnapshot = typeof(Mesh.MeshDataArray).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(Mesh), typeof(bool) }, null);

        BaseRiverSurfaceJoin(int nativeVertices, int nativeIndices, Seam edge, Seam? shoulder = null, Vector2? trimSpan = null)
        {
            this.nativeVertices = nativeVertices;
            this.nativeIndices = nativeIndices;
            this.edge = edge;
            this.shoulder = shoulder;
            this.trimSpan = trimSpan;
        }

        struct Vertex
        {
            internal Vector3 Position, Normal;
            internal Vector4 Tangent;
            internal Vector2 Uv;
            internal Color Color;

            internal static Vertex Lerp(Vertex a, Vertex b, float t) => new Vertex
            {
                Position = Vector3.LerpUnclamped(a.Position, b.Position, t),
                Normal = Vector3.LerpUnclamped(a.Normal, b.Normal, t).normalized,
                Tangent = Vector4.LerpUnclamped(a.Tangent, b.Tangent, t),
                Uv = Vector2.LerpUnclamped(a.Uv, b.Uv, t),
                Color = UnityEngine.Color.LerpUnclamped(a.Color, b.Color, t),
            };
        }

        internal Mesh Extend(Mesh source, Transform transform)
        {
            var positions = source.vertices;
            var normals = source.normals;
            var vertices = new Vertex[positions.Length];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = new Vertex { Position = positions[i], Normal = normals[i] };
            var result = ClipMesh(vertices, source.triangles, transform, stock: false);
            return BuildMesh("Base river water surface at stock join", result);
        }

        internal Mesh TrimStock(MeshFilter filter)
        {
            var source = filter.sharedMesh;
            if (source == null || source.vertexCount != nativeVertices || source.subMeshCount != 1 ||
                source.GetIndexCount(0) != nativeIndices || source.indexFormat != IndexFormat.UInt16 ||
                source.GetTopology(0) != MeshTopology.Triangles || source.GetBaseVertex(0) != 0 || source.GetIndexStart(0) != 0)
                throw new InvalidOperationException("The loaded stock river mesh differs from the surveyed revision.");
            if (!source.isReadable && readOnlySnapshot == null)
                throw new InvalidOperationException("The game's mesh snapshot API is unavailable.");

            using (var snapshot = source.isReadable ? Mesh.AcquireReadOnlyMeshData(source) :
                (Mesh.MeshDataArray)readOnlySnapshot.Invoke(new object[] { source, false }))
            {
                var data = snapshot[0];
                using var positions = new NativeArray<Vector3>(nativeVertices, Allocator.Temp);
                using var normals = new NativeArray<Vector3>(nativeVertices, Allocator.Temp);
                using var tangents = new NativeArray<Vector4>(nativeVertices, Allocator.Temp);
                using var uv = new NativeArray<Vector2>(nativeVertices, Allocator.Temp);
                using var colors = new NativeArray<Color>(nativeVertices, Allocator.Temp);
                using var indices = new NativeArray<int>(nativeIndices, Allocator.Temp);
                data.GetVertices(positions);
                data.GetNormals(normals);
                data.GetUVs(0, uv);
                data.GetIndices(indices, 0);
                bool hasTangents = data.HasVertexAttribute(VertexAttribute.Tangent);
                bool hasColors = data.HasVertexAttribute(VertexAttribute.Color);
                if (hasTangents) data.GetTangents(tangents);
                if (hasColors) data.GetColors(colors);
                var vertices = new Vertex[nativeVertices];
                for (int i = 0; i < vertices.Length; i++)
                    vertices[i] = new Vertex
                    {
                        Position = positions[i], Normal = normals[i], Tangent = tangents[i], Uv = uv[i], Color = colors[i],
                    };
                var triangles = indices.ToArray();
                var result = ClipMesh(vertices, triangles, filter.transform, stock: true);
                float removedArea = 0;
                for (int i = 0; i < triangles.Length; i += 3)
                    removedArea += Area(vertices[triangles[i]], vertices[triangles[i + 1]], vertices[triangles[i + 2]]);
                for (int i = 0; i < result.Count; i += 3)
                    removedArea -= Area(result[i], result[i + 1], result[i + 2]);
                if (result.Count < 3 || removedArea < .05f)
                    throw new InvalidOperationException("The stock river's end faces could not be identified.");
                return BuildMesh("Stock river with joined mouth", result, hasTangents, hasColors);
            }

            float Area(Vertex a, Vertex b, Vertex c) =>
                .5f * Mathf.Abs(Vector3.Cross(b.Position - a.Position, c.Position - a.Position).y);
        }

        List<Vertex> ClipMesh(Vertex[] vertices, int[] indices, Transform transform, bool stock)
        {
            var result = new List<Vertex>(indices.Length);
            var triangle = new List<Vertex>(3);
            var primary = new List<Vertex>(4);
            var secondary = new List<Vertex>(5);
            var localToWorld = transform.localToWorldMatrix;
            var worldToLocal = transform.worldToLocalMatrix;
            var side = shoulder.GetValueOrDefault();
            var span = trimSpan.GetValueOrDefault();
            // Cover subpixel raster cracks where the two meshes meet.
            float extensionOverlap = stock ? 0 : .006f;
            float MainDistance(Vertex vertex) => SnapDistance(edge.Distance(World(vertex)) + extensionOverlap);
            float ShoulderDistance(Vertex vertex) => SnapDistance(side.Distance(World(vertex)) + extensionOverlap);
            float BelowSpan(Vertex vertex) => span.x - edge.MeasureAlong(World(vertex));
            float AboveSpan(Vertex vertex) => edge.MeasureAlong(World(vertex)) - span.y;
            Vector3 World(Vertex vertex) => localToWorld.MultiplyPoint3x4(vertex.Position);
            for (int i = 0; i < indices.Length; i += 3)
            {
                triangle.Clear();
                for (int j = 0; j < 3; j++)
                    triangle.Add(vertices[indices[i + j]]);
                Clip(triangle, primary, MainDistance, positive: !stock);
                if (stock && shoulder.HasValue)
                {
                    Clip(primary, secondary, ShoulderDistance, positive: false);
                    Emit(secondary);
                }
                else
                {
                    Emit(primary);
                    if (stock && trimSpan.HasValue)
                    {
                        Clip(triangle, primary, MainDistance, positive: true);
                        Clip(primary, secondary, BelowSpan, positive: true);
                        Emit(secondary);
                        Clip(primary, secondary, AboveSpan, positive: true);
                        Emit(secondary);
                    }
                    else if (shoulder.HasValue)
                    {
                        Clip(triangle, primary, MainDistance, positive: false);
                        Clip(primary, secondary, ShoulderDistance, positive: true);
                        Emit(secondary);
                    }
                }
            }
            return result;

            void Emit(List<Vertex> polygon)
            {
                for (int i = 1; i + 1 < polygon.Count; i++)
                {
                    var a = polygon[0];
                    var b = polygon[i];
                    var c = polygon[i + 1];
                    if (Vector3.Cross(b.Position - a.Position, c.Position - a.Position).sqrMagnitude < 1e-9f)
                        continue;
                    result.Add(Prepare(a));
                    result.Add(Prepare(b));
                    result.Add(Prepare(c));
                }
            }

            Vertex Prepare(Vertex vertex)
            {
                if (stock) return vertex;
                Vector3 world = localToWorld.MultiplyPoint3x4(vertex.Position);
                float distance = edge.Distance(world);
                var nearest = edge;
                if (shoulder.HasValue)
                {
                    float shoulderDistance = side.Distance(world);
                    if (shoulderDistance > distance)
                    {
                        distance = shoulderDistance;
                        nearest = side;
                    }
                }
                float blend = Mathf.SmoothStep(0, 1, Mathf.Max(0, distance) / 3f);
                world.y = Mathf.Lerp(nearest.Height(world), world.y, blend);
                vertex.Position = worldToLocal.MultiplyPoint3x4(world);
                vertex.Normal = Vector3.Lerp(worldToLocal.MultiplyVector(nearest.Normal(world)), vertex.Normal, blend).normalized;
                Vector3 tangent = Vector3.ProjectOnPlane(worldToLocal.MultiplyVector(Vector3.right), vertex.Normal).normalized;
                vertex.Tangent = new Vector4(tangent.x, tangent.y, tangent.z, -1);
                vertex.Uv = new Vector2(.01692685f * world.x + 7.83271f, .01692685f * world.z - .945557f);
                return vertex;
            }
        }

        static void Clip(List<Vertex> input, List<Vertex> output, Func<Vertex, float> distance, bool positive)
        {
            output.Clear();
            if (input.Count == 0) return;
            var previous = input[input.Count - 1];
            float previousDistance = distance(previous);
            foreach (var vertex in input)
            {
                float currentDistance = distance(vertex);
                bool previousInside = positive ? previousDistance >= 0 : previousDistance <= 0;
                bool currentInside = positive ? currentDistance >= 0 : currentDistance <= 0;
                if (currentInside != previousInside)
                    output.Add(Vertex.Lerp(previous, vertex, previousDistance / (previousDistance - currentDistance)));
                if (currentInside) output.Add(vertex);
                previous = vertex;
                previousDistance = currentDistance;
            }
        }

        static float SnapDistance(float distance) => Mathf.Abs(distance) < .0002f ? 0 : distance;

        static Mesh BuildMesh(string name, List<Vertex> vertices, bool withTangents = true, bool withColors = false)
        {
            var positions = new Vector3[vertices.Count];
            var normals = new Vector3[vertices.Count];
            var tangents = withTangents ? new Vector4[vertices.Count] : null;
            var colors = withColors ? new Color[vertices.Count] : null;
            var uv = new Vector2[vertices.Count];
            var indices = new int[vertices.Count];
            for (int i = 0; i < vertices.Count; i++)
            {
                positions[i] = vertices[i].Position;
                normals[i] = vertices[i].Normal;
                if (withTangents) tangents[i] = vertices[i].Tangent;
                if (withColors) colors[i] = vertices[i].Color;
                uv[i] = vertices[i].Uv;
                indices[i] = i;
            }
            var mesh = new Mesh { name = name, vertices = positions, normals = normals, uv = uv, triangles = indices };
            if (withTangents) mesh.tangents = tangents;
            if (withColors) mesh.colors = colors;
            return mesh;
        }
    }
}
#endif
