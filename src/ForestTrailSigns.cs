using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Forests;
using MelonLoader;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string TrailSignResource = "ForestRewrite.Defaults.forest-trail-signs.json";
        const string TrailSignTextureResource = "ForestRewrite.Defaults.forest-trail-signs.png";

        sealed class TrailSignBoard
        {
            public string Text { get; set; }
            public string Route { get; set; }
            public float X { get; set; }
            public float Z { get; set; }
        }

        sealed class TrailSignPost
        {
            public string Name { get; set; }
            public float X { get; set; }
            public float Z { get; set; }
            public TrailSignBoard[] Boards { get; set; }
        }

        sealed class TrailSignLayout
        {
            public GameObject Root;
            public readonly List<TrailSignPost> Posts = new List<TrailSignPost>();
#if FOREST_CLIENT
            public Texture2D Atlas;
            public Material Wood;
            public Material Lettering;
#endif
        }

        static void ApplyTrailSigns(ForestGenerator owner, TrailLayout access)
        {
            var state = For(owner);
            var signs = new TrailSignLayout();
            try
            {
                string json = ReadTrailResource(TrailSignResource);
                var plans = JsonConvert.DeserializeObject<TrailSignPost[]>(json);
                if (plans == null || plans.Length == 0) throw new InvalidDataException("The sign survey is empty.");
                var tracks = new Dictionary<string, MountainTrailLayout>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Entrance"] = new MountainTrailLayout { Trace = new MountainTrailTrace(access.Tracks[0]), HalfWidth = TrailHalfWidth },
                    ["TownApproach"] = new MountainTrailLayout { Trace = new MountainTrailTrace(access.Tracks[1]), HalfWidth = TrailHalfWidth },
                    ["OakExit"] = new MountainTrailLayout { Trace = new MountainTrailTrace(access.ExitTrack), HalfWidth = TrailHalfWidth },
                    [nameof(access.PondTrail)] = access.PondTrail,
                    [nameof(access.RedwoodsTrail)] = access.RedwoodsTrail,
                    [nameof(access.MushroomTrail)] = access.MushroomTrail,
                    [nameof(access.Mountain)] = access.Mountain,
                    [nameof(access.MountainBranch)] = access.MountainBranch,
                    [nameof(access.SoutheastUphill)] = access.SoutheastUphill,
                    [nameof(access.EastTraverse)] = access.EastTraverse,
                    [nameof(access.SummitNorthReturn)] = access.SummitNorthReturn,
                    [nameof(access.SummitSouthReturn)] = access.SummitSouthReturn
                };
                foreach (var ramp in access.AccessRamps) tracks.Add(ramp.Name, ramp);
#if FOREST_CLIENT
                var rows = plans.SelectMany(post => post.Boards).Select(board => board.Text).Distinct(StringComparer.Ordinal)
                    .OrderBy(label => label, StringComparer.Ordinal).Select((label, index) => new { label, row = index + 1 })
                    .ToDictionary(item => item.label, item => item.row, StringComparer.Ordinal);
                // A missing shader must not alter post clearance or the scenery
                // cache key. Clients without the art still reserve the same sites.
                bool render = false;
                try { LoadSignMaterials(signs, rows.Count); render = true; }
                catch (Exception error) { MelonLogger.Warning("FOREST_TRAIL_ART_UNAVAILABLE " + error.Message); }
#endif
                signs.Root = new GameObject("Forest Rewrite Trail Signs");
                signs.Root.transform.SetParent(owner.transform, false);
                foreach (var plan in plans)
                {
                    float ground = state.Terrain.GetHeightAtPosition(plan.X, plan.Z);
                    var position = new Vector3(plan.X, ground - .06f, plan.Z);
                    if (!state.Mask.Allows(plan.X, plan.Z, 1) || LakeBlocks(owner, position) || TownBlocks(owner, position) ||
                        tracks.Values.Any(track => MountainTrackBlocks(track, position, .12f)))
                    {
                        MelonLogger.Warning("FOREST_TRAIL_SIGN_SKIPPED site=" + plan.Name + " (ground or trail clearance)");
                        continue;
                    }
                    var boards = plan.Boards.Where(board => tracks.TryGetValue(board.Route, out var track) && track != null &&
                        track.Trace.Contains(new Vector3(board.X, 0, board.Z), .75f) &&
                        Vector2.Distance(new Vector2(plan.X, plan.Z), new Vector2(board.X, board.Z)) >= 4).ToArray();
                    if (boards.Length == 0) continue;

                    signs.Posts.Add(new TrailSignPost { Name = plan.Name, X = plan.X, Z = plan.Z, Boards = boards });
#if FOREST_CLIENT
                    if (!render) continue;
#endif
                    var post = new GameObject(plan.Name);
                    post.transform.SetParent(signs.Root.transform, false);
                    post.transform.position = position;
                    float height = 2.02f + (boards.Length - 1) * .41f;
                    var collider = post.AddComponent<BoxCollider>();
                    collider.center = Vector3.up * (height * .5f);
                    collider.size = new Vector3(.24f, height, .24f);
#if FOREST_CLIENT
                    try { AddSignMesh(signs, post, plan, boards, rows, height); }
                    catch (Exception error)
                    {
                        collider.enabled = false;
                        post.SetActive(false);
                        MelonLogger.Warning($"FOREST_TRAIL_ART_UNAVAILABLE site={plan.Name} {error.Message}");
                    }
#endif
                }

                access.Wayfinding = signs;
                state.StaticKey = CacheHash(state.StaticKey + "|trail-signs-v1|" + CacheHash(json));
                MelonLogger.Msg($"FOREST_TRAIL_SIGNS_READY posts={signs.Posts.Count}/{plans.Length} boards={signs.Posts.Sum(post => post.Boards.Length)}");
            }
            catch (Exception error)
            {
                ReleaseTrailSigns(signs);
                MelonLogger.Warning("FOREST_TRAIL_SIGNS_SKIPPED: " + error.Message);
            }
        }

        static bool TrailSignsBlock(TrailSignLayout signs, Vector3 point, float padding)
        {
            if (signs == null) return false;
            float radius = 1.3f + Mathf.Clamp(padding, 0, 3.5f);
            float squared = radius * radius;
            foreach (var post in signs.Posts)
            {
                float dx = post.X - point.x, dz = post.Z - point.z;
                if (dx * dx + dz * dz < squared) return true;
            }
            return false;
        }

        static void ReleaseTrailSigns(TrailSignLayout signs)
        {
            if (signs == null) return;
#if FOREST_CLIENT
            if (signs.Root)
                foreach (var mesh in signs.Root.GetComponentsInChildren<MeshFilter>(true))
                    if (mesh.sharedMesh) Object.Destroy(mesh.sharedMesh);
            if (signs.Wood) Object.Destroy(signs.Wood);
            if (signs.Lettering) Object.Destroy(signs.Lettering);
            if (signs.Atlas) Object.Destroy(signs.Atlas);
#endif
            if (signs.Root) Object.Destroy(signs.Root);
        }

#if FOREST_CLIENT
        static void LoadSignMaterials(TrailSignLayout signs, int labelCount)
        {
            // This is the same native static piece used by the town direction sign.
            var nativeSign = Resources.Load<Alta.Static.StaticEnvironmentPiece>("StaticEnvironmentPiece/107");
            var stockWood = nativeSign && nativeSign.Prefab
                ? nativeSign.Prefab.GetComponentsInChildren<MeshRenderer>(true).SelectMany(renderer => renderer.sharedMaterials)
                    .FirstOrDefault(material => material && material.name == "woodenPlanks_m" &&
                        material.mainTexture && material.mainTexture.name == "woodenPlanks_diffuse")
                : null;
            if (!stockWood) throw new InvalidOperationException("The native town sign wood texture could not be loaded.");

            // Unity's Standard shader handles per-eye transforms and render targets in single-pass stereo.
            var shader = Shader.Find("Standard");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("The sign shader is unavailable.");
            signs.Wood = new Material(shader) { name = "Forest sign stock wood", color = stockWood.color, mainTexture = stockWood.mainTexture };
            SetMatte(signs.Wood);
            var normal = stockWood.GetTexture("_BumpMap");
            if (normal)
            {
                signs.Wood.SetTexture("_BumpMap", normal);
                signs.Wood.SetFloat("_BumpScale", stockWood.GetFloat("_BumpScale"));
                signs.Wood.EnableKeyword("_NORMALMAP");
            }
            using (var stream = typeof(ForestRewriteMod).Assembly.GetManifestResourceStream(TrailSignTextureResource))
            {
                if (stream == null) throw new InvalidDataException("The sign lettering atlas is missing.");
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    signs.Atlas = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "Forest sign lettering" };
                    if (!ImageConversion.LoadImage(signs.Atlas, buffer.ToArray(), true) || signs.Atlas.width != 768 ||
                        signs.Atlas.height < 128 * (labelCount + 1)) throw new InvalidDataException("The sign lettering atlas does not match the survey.");
                }
            }
            signs.Atlas.wrapMode = TextureWrapMode.Clamp;
            signs.Atlas.filterMode = FilterMode.Trilinear;
            signs.Atlas.anisoLevel = 4;
            signs.Lettering = new Material(shader) { name = "Forest sign Vinque lettering", mainTexture = signs.Atlas };
            signs.Lettering.SetOverrideTag("RenderType", "TransparentCutout");
            signs.Lettering.SetFloat("_Mode", 1f);
            signs.Lettering.SetFloat("_Cutoff", .4f);
            signs.Lettering.EnableKeyword("_ALPHATEST_ON");
            signs.Lettering.renderQueue = (int)RenderQueue.AlphaTest;
            SetMatte(signs.Lettering);
        }

        static void SetMatte(Material material)
        {
            material.SetFloat("_Glossiness", .07f);
            material.SetFloat("_SpecularHighlights", 0f);
            material.SetFloat("_GlossyReflections", 0f);
            material.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            material.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
        }

        static void AddSignMesh(TrailSignLayout signs, GameObject post, TrailSignPost plan, TrailSignBoard[] boards,
            Dictionary<string, int> rows, float height)
        {
            var builder = new TrailSignMesh(signs.Atlas.height);
            builder.Post(height);
            for (int i = 0; i < boards.Length; i++)
            {
                var board = boards[i];
                var direction = new Vector3(board.X - plan.X, 0, board.Z - plan.Z).normalized;
                float level = height - .26f - i * .41f;
                builder.Board(direction, level, rows[board.Text]);
            }
            post.AddComponent<MeshFilter>().sharedMesh = builder.Create(post.name);
            var renderer = post.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = new[] { signs.Wood, signs.Lettering };
            var lod = post.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(.018f, new Renderer[] { renderer }) });
            lod.RecalculateBounds();
        }

        sealed class TrailSignMesh
        {
            readonly List<Vector3> vertices = new List<Vector3>();
            readonly List<Vector2> uv = new List<Vector2>();
            readonly List<int> wood = new List<int>();
            readonly List<int> lettering = new List<int>();
            readonly float atlasHeight;

            public TrailSignMesh(int atlasHeight) => this.atlasHeight = atlasHeight;

            public void Post(float height)
            {
                const float radius = .115f;
                var rim = new[] { new Vector3(-radius, 0, -radius), new Vector3(radius, 0, -radius),
                    new Vector3(radius, 0, radius), new Vector3(-radius, 0, radius) };
                var top = Vector3.up * height;
                for (int i = 0; i < rim.Length; i++)
                {
                    Vector3 a = rim[i], b = rim[(i + 1) % rim.Length];
                    Quad(a, a + top, b + top, b);
                }
                Quad(rim[0] + top, rim[3] + top, rim[2] + top, rim[1] + top);
            }

            public void Board(Vector3 direction, float level, int row)
            {
                const float thickness = .045f;
                var center = Vector3.up * level;
                var side = Vector3.Cross(direction, Vector3.up) * thickness;
                var shape = new[] { new Vector2(0, 0), new Vector2(.82f, 0), new Vector2(1, .5f),
                    new Vector2(.82f, 1), new Vector2(0, 1) };
                var face = shape.Select(p => center + direction * (-.16f + p.x * 2.37f) + Vector3.up * ((p.y - .5f) * .35f)).ToArray();
                var plank = shape.Select(p => WoodUV(p.x, p.y)).ToArray();
                Polygon(wood, face.Select(p => p - side).ToArray(), plank, reverse: true);
                Polygon(wood, face.Select(p => p + side).ToArray(), plank, reverse: false);
                // Sit four millimetres above the two wood faces to avoid VR depth fighting.
                var printSide = side * ((thickness + .004f) / thickness);
                Polygon(lettering, face.Select(p => p - printSide).ToArray(), shape.Select(p => Cell(row, p.x, p.y)).ToArray(), reverse: true);
                Polygon(lettering, face.Select(p => p + printSide).ToArray(), shape.Select(p => Cell(row, 1 - p.x, p.y)).ToArray(), reverse: false);
                for (int i = 0; i < face.Length; i++)
                {
                    Vector3 a = face[i], b = face[(i + 1) % face.Length];
                    Quad(a - side, b - side, b + side, a + side);
                }
            }

            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
                => Polygon(wood, new[] { a, b, c, d },
                    new[] { WoodUV(0, 0), WoodUV(1, 0), WoodUV(1, 1), WoodUV(0, 1) }, false);

            // Sample one plank from the stock atlas, away from its end grain and metal trim.
            static Vector2 WoodUV(float along, float across)
                => new Vector2(Mathf.Lerp(.218f, .382f, across), Mathf.Lerp(.235f, .768f, along));

            Vector2 Cell(int row, float x, float y) => new Vector2((4.5f + x * 759f) / 768f,
                1 - (row * 128 + 123.5f - y * 119f) / atlasHeight);

            void Polygon(List<int> triangles, Vector3[] positions, Vector2[] coordinates, bool reverse)
            {
                int first = vertices.Count;
                vertices.AddRange(positions);
                uv.AddRange(coordinates);
                for (int i = 1; i < positions.Length - 1; i++)
                {
                    triangles.Add(first);
                    triangles.Add(first + (reverse ? i + 1 : i));
                    triangles.Add(first + (reverse ? i : i + 1));
                }
            }

            public Mesh Create(string name)
            {
                var mesh = new Mesh { name = name + " sign mesh" };
                mesh.SetVertices(vertices);
                mesh.SetUVs(0, uv);
                mesh.subMeshCount = 2;
                mesh.SetTriangles(wood, 0);
                mesh.SetTriangles(lettering, 1);
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                return mesh;
            }
        }
#endif
    }
}
