using System.Collections.Generic;
using UnityEngine;
#if FOREST_CLIENT
using System;
using System.Linq;
using MelonLoader;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
#endif

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void AddGullyRockOutlet(Transform parent, TerrainInfo terrain)
        {
            var outlet = new GameObject("Gully Cliff Outlet Rocks");
            outlet.transform.SetParent(parent, false);
            var route = BaseRiverRoute.Gully;
            Vector3 downstream = route[route.Length - 1].Center - BaseRiverRoute.GullyCliffSource;
            downstream.y = 0;
            outlet.transform.SetPositionAndRotation(new Vector3(-280f, 213f, 945.5f),
                Quaternion.LookRotation(downstream));
#if FOREST_CLIENT
            var material = outlet.AddComponent<GullyRockMaterial>().CreateMaterial(terrain, outlet.transform.position);
#endif
            AddStone("Overhanging ledge", new Vector3(-1, 8.5f, -.9f), new Vector3(16, 6.9f, 11.5f), -.17f, 2);
            AddStone("Fractured crown", new Vector3(-8, 13.4f, -7), new Vector3(12, 7.5f, 10), .21f, 11);
            AddStone("West jamb", new Vector3(-15.1f, 1.1f, -4.4f), new Vector3(6.4f, 14f, 10), -.36f, 5);
            AddStone("East jamb", new Vector3(15.8f, 2.2f, -3.9f), new Vector3(6.3f, 10.6f, 9), .38f, 18);
            AddStone("West rock shoulder", new Vector3(-20.8f, -7.8f, -7), new Vector3(7.1f, 12f, 8), .33f, 23);
            AddStone("East rock shoulder", new Vector3(19.4f, -3.6f, -7.3f), new Vector3(6.3f, 8.4f, 8), -.42f, 30);

            void AddStone(string name, Vector3 center, Vector3 radii, float lean, int seed)
            {
                var stone = new GameObject(name);
                stone.layer = terrain.gameObject.layer;
                stone.transform.SetParent(outlet.transform, false);
                stone.transform.localPosition = center;
                stone.transform.localRotation = Quaternion.Euler(lean * 32f, seed * 13f % 26f - 13f, lean * -44f);
                var mesh = CliffStoneMesh(radii, seed);
                stone.AddComponent<MeshCollider>().sharedMesh = mesh;
#if FOREST_CLIENT
                stone.AddComponent<MeshFilter>().sharedMesh = ProjectCliffStone(mesh, stone.transform);
                var renderer = stone.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
#endif
            }
        }

#if FOREST_CLIENT
        static Mesh ProjectCliffStone(Mesh stone, Transform transform)
        {
            var sourceVertices = stone.vertices;
            var sourceNormals = stone.normals;
            var faces = stone.triangles;
            var vertices = new Vector3[faces.Length];
            var normals = new Vector3[faces.Length];
            var uv = new Vector2[faces.Length];
            var indices = new int[faces.Length];
            for (int face = 0; face < faces.Length; face += 3)
            {
                var a = transform.TransformPoint(sourceVertices[faces[face]]);
                var b = transform.TransformPoint(sourceVertices[faces[face + 1]]);
                var c = transform.TransformPoint(sourceVertices[faces[face + 2]]);
                var normal = Vector3.Cross(b - a, c - a);
                float x = Mathf.Abs(normal.x), y = Mathf.Abs(normal.y), z = Mathf.Abs(normal.z);
                for (int i = face; i < face + 3; i++)
                {
                    vertices[i] = sourceVertices[faces[i]];
                    normals[i] = sourceNormals[faces[i]];
                    var world = transform.TransformPoint(vertices[i]);
                    uv[i] = y >= x && y >= z ? new Vector2(world.x, world.z) :
                        x >= z ? new Vector2(world.z, world.y) : new Vector2(world.x, world.y);
                    indices[i] = i;
                }
            }
            var mesh = new Mesh { name = "Projected cliff stone", vertices = vertices, normals = normals, uv = uv, triangles = indices };
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }
#endif

        static Mesh CliffStoneMesh(Vector3 radii, int seed)
        {
            const int sides = 9, rings = 4;
            var vertices = new Vector3[sides * rings + 2];
            var triangles = new List<int>((rings - 1) * sides * 6 + sides * 6);
            for (int row = 0; row < rings; row++)
            {
                float y = -1f + row * (2f / (rings - 1));
                float bevel = row == 0 || row == rings - 1 ? .67f : 1f;
                for (int side = 0; side < sides; side++)
                {
                    float angle = side * Mathf.PI * 2f / sides + row * .16f + seed * .21f;
                    float roughness = 1 + .12f * Mathf.Sin(side * 5.1f + seed) + .08f * Mathf.Sin(row * 6.3f + side * 2.6f);
                    var local = new Vector3(Mathf.Cos(angle) * roughness * bevel * radii.x,
                        (y + .12f * Mathf.Sin(side * 1.7f + row + seed)) * radii.y,
                        Mathf.Sin(angle) * roughness * bevel * radii.z);
                    int current = row * sides + side;
                    int next = row * sides + (side + 1) % sides;
                    vertices[current] = local;
                    if (row < rings - 1)
                        triangles.AddRange(new[] { current, current + sides, next,
                            next, current + sides, next + sides });
                    if (row == 0) triangles.AddRange(new[] { vertices.Length - 2, current, next });
                    if (row == rings - 1) triangles.AddRange(new[] { vertices.Length - 1, next, current });
                }
            }
            vertices[vertices.Length - 2] = Vector3.down * radii.y;
            vertices[vertices.Length - 1] = Vector3.up * radii.y;
            var mesh = new Mesh { name = "Gully outlet stone collision", vertices = vertices, triangles = triangles.ToArray() };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }

#if FOREST_CLIENT
    sealed class GullyRockMaterial : MonoBehaviour
    {
        Material material;
        Texture2D cliffTexture;

        internal Material CreateMaterial(TerrainInfo terrain, Vector3 site)
        {
            var shader = Shader.Find("Standard");
            if (shader == null) return null;
            material = new Material(shader) { name = "Gully cliff terrain stone" };
            material.SetFloat("_Glossiness", 0f);
            var manager = terrain.GetComponent<MegaSplatTerrainManager>();
            var terrainMaterial = new[] { manager?.matInstance, manager?.templateMaterial, terrain.GetComponent<Terrain>()?.materialTemplate }
                .FirstOrDefault(candidate => candidate != null && candidate.HasProperty("_Diffuse") &&
                    candidate.GetTexture("_Diffuse") is Texture2DArray);
            var array = terrainMaterial?.GetTexture("_Diffuse") as Texture2DArray;
            if (array == null)
                array = Resources.FindObjectsOfTypeAll<Texture2DArray>()
                    .FirstOrDefault(candidate => candidate.name == "TOW_Overworld_diff_tarray");
            if (array != null && terrain.Splat != null)
            {
                string stage = "sampling surface";
                try
                {
                    int layer = CliffLayer(terrain, site, array.depth);
                    stage = $"allocating {array.name} {array.width}x{array.height} format={array.format}/{array.graphicsFormat} mips={array.mipmapCount}";
                    cliffTexture = new Texture2D(array.width, array.height, array.format, array.mipmapCount,
                        !GraphicsFormatUtility.IsSRGBFormat(array.graphicsFormat))
                    {
                        name = "Gully sampled cliff layer",
                        wrapMode = TextureWrapMode.Repeat,
                        filterMode = FilterMode.Trilinear,
                        anisoLevel = 4
                    };
                    stage = $"copying slice {layer} from {array.name} readable={array.isReadable} support={SystemInfo.copyTextureSupport}";
                    for (int mip = 0; mip < array.mipmapCount; mip++)
                        Graphics.CopyTexture(array, layer, mip, cliffTexture, 0, mip);
                    material.mainTexture = cliffTexture;
                    float scale = terrainMaterial != null && terrainMaterial.HasProperty("_TriplanarTexScale")
                        ? terrainMaterial.GetFloat("_TriplanarTexScale") : .1f;
                    material.mainTextureScale = Vector2.one * Mathf.Max(.01f, scale);
                    MelonLogger.Msg($"GULLY_CLIFF_TEXTURE_APPLIED array={array.name} slice={layer} scale={scale:F3}");
                    return material;
                }
                catch (Exception error)
                {
                    MelonLogger.Warning($"GULLY_CLIFF_TEXTURE_FALLBACK at {stage}: {error.GetType().Name} {error.Message} {error.StackTrace}");
                }
            }
            else MelonLogger.Warning($"GULLY_CLIFF_TEXTURE_FALLBACK: terrain={terrain.name} material={terrainMaterial?.name} array={array?.name} splat={terrain.Splat?.name}");
            material.color = new Color(.62f, .58f, .51f);
            return material;
        }

        static int CliffLayer(TerrainInfo terrain, Vector3 site, int layers)
        {
            var splat = terrain.Splat;
            var samples = new int[layers];
            for (int dz = -12; dz <= 12; dz += 6)
            for (int dx = -12; dx <= 12; dx += 6)
            {
                int x = Mathf.Clamp(Mathf.RoundToInt((site.x + dx - terrain.Offset.x) / terrain.Size.x * splat.width), 0, splat.width - 1);
                int z = Mathf.Clamp(Mathf.RoundToInt((site.z + dz - terrain.Offset.z) / terrain.Size.z * splat.height), 0, splat.height - 1);
                var paint = splat.GetPixels(x, z, 1, 1)[0];
                int layer = Mathf.RoundToInt((paint.b < .5f ? paint.r : paint.g) * 255f);
                if (layer >= 0 && layer < layers) samples[layer]++;
            }
            return Array.IndexOf(samples, samples.Max());
        }

        void OnDestroy()
        {
            if (material != null) Destroy(material);
            if (cliffTexture != null) Destroy(cliffTexture);
        }
    }
#endif
}
