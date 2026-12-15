#if FOREST_CLIENT
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    sealed class BaseRiverVisuals : MonoBehaviour
    {
        internal const float RenderDistance = 280f;
        const float TileSize = 96f;
        static readonly HashSet<BaseRiverVisuals> active = new HashSet<BaseRiverVisuals>();
        readonly List<(MeshRenderer renderer, Mesh mesh, Bounds bounds)> parts = new List<(MeshRenderer, Mesh, Bounds)>();

        void OnEnable()
        {
            if (active.Count==0) Camera.onPreCull+=CullForCamera;
            active.Add(this);
        }

        void OnDisable()
        {
            active.Remove(this);
            if (active.Count==0) Camera.onPreCull-=CullForCamera;
        }

        static void CullForCamera(Camera camera)
        {
            Vector3 eye = camera.transform.position;
            foreach (var river in active)
            foreach (var part in river.parts)
            {
                bool hidden = part.bounds.SqrDistance(eye) > RenderDistance*RenderDistance;
                if (part.renderer.forceRenderingOff != hidden) part.renderer.forceRenderingOff = hidden;
            }
        }

        internal void SetMaterial(Material material)
        {
            foreach (var part in parts) part.renderer.sharedMaterial = material;
        }

        internal void SetSurface(Mesh source, Material material)
        {
            Clear();
            var vertices = source.vertices;
            var triangles = source.triangles;
            var normals = source.normals;
            var tangents = source.tangents;
            var colors = source.colors;
            var uv = source.uv;
            var uv3 = source.uv3;
            var uv4 = source.uv4;
            var tiles = new Dictionary<(int x,int z),List<int>>();
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector3 center = (vertices[triangles[i]]+vertices[triangles[i+1]]+vertices[triangles[i+2]])/3;
                var cell = (Mathf.FloorToInt(center.x/TileSize),Mathf.FloorToInt(center.z/TileSize));
                if (!tiles.TryGetValue(cell,out var tile)) tiles.Add(cell,tile=new List<int>());
                tile.Add(triangles[i]);
                tile.Add(triangles[i+1]);
                tile.Add(triangles[i+2]);
            }

            foreach (var tile in tiles.Values)
            {
                var unique = new List<int>();
                var local = new Dictionary<int,int>();
                var indices = new int[tile.Count];
                for (int i=0; i<tile.Count; i++)
                {
                    int vertex = tile[i];
                    if (!local.TryGetValue(vertex,out int index))
                    {
                        index = unique.Count;
                        local.Add(vertex,index);
                        unique.Add(vertex);
                    }
                    indices[i] = index;
                }
                var mesh = new Mesh {
                    name = "Nearby base river water",
                    vertices = Copy(vertices),
                    triangles = indices
                };
                if (normals.Length!=0) mesh.normals = Copy(normals);
                if (tangents.Length!=0) mesh.tangents = Copy(tangents);
                if (colors.Length!=0) mesh.colors = Copy(colors);
                if (uv.Length!=0) mesh.uv = Copy(uv);
                if (uv3.Length!=0) mesh.uv3 = Copy(uv3);
                if (uv4.Length!=0) mesh.uv4 = Copy(uv4);

                var obj = new GameObject("River water section");
                obj.transform.SetParent(transform,false);
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = obj.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                parts.Add((renderer,mesh,renderer.bounds));

                T[] Copy<T>(T[] data)
                {
                    var result = new T[unique.Count];
                    for (int i=0; i<result.Length; i++) result[i] = data[unique[i]];
                    return result;
                }
            }
        }

        void OnDestroy() => Clear();

        void Clear()
        {
            foreach (var part in parts)
            {
                if (part.renderer != null)
                {
                    part.renderer.enabled = false;
                    Destroy(part.renderer.gameObject);
                }
                if (part.mesh != null) Destroy(part.mesh);
            }
            parts.Clear();
        }
    }
}
#endif
