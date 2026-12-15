using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Alta.Forests;
using Alta.Networking;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    // The Skywatch: a tall lookout on the north hill, assembled from the parts of the game's own
    // redwood watch towers (poles, plank floors, leafy roof, Hebios flags, vines). Server and
    // client build the same frame from the same code, so collision matches what players see.
    // Six 5 m tiers: a plank floor on every tier, a rung ladder up through a hole in each floor
    // (turning a quarter round the tower each tier), railings, cross braces you can climb,
    // and a cantilevered plank on the south side of the top deck to jump and glide from.
    public sealed partial class ForestRewriteMod
    {
        // Each site: name, centre, and which way the glide plank faces (degrees clockwise from
        // south; NaN picks the steepest way down the hill).
        static readonly (string Name, Vector2 Site, float GlideYaw)[] WatchtowerSites =
        {
            ("Skywatch North", new Vector2(762, 1392), 0f),
            ("Skywatch East", new Vector2(993, 291), float.NaN),
            ("Skywatch South", new Vector2(233, -569), float.NaN),
        };
        sealed class Watchtower
        {
            public string Name;
            public Vector3 Base;
            public Quaternion Rotation;
            public ForestMapBoardSite Board;
            // The daily chest on the top deck, in the corner diagonally across from the ladder hole.
            public Vector3 Chest => Base + Rotation * new Vector3(1.15f, WatchtowerDeckHeight + .06f, 1.2f);
        }
        static readonly List<Watchtower> watchtowers = new List<Watchtower>();
        const int WatchtowerTiers = 6;
        const float WatchtowerTierHeight = 5f;
        const float WatchtowerHalf = 2f;          // posts sit 2 m either side of the centre
        const float WatchtowerFloorEdge = 2.2f;   // floor planks reach 2.2 m out
        internal static float WatchtowerDeckHeight => WatchtowerTiers * WatchtowerTierHeight;
        // The glide plank reaches 4.4 m from the centre; corners 3.1 m.
        const float WatchtowerReach = 4.6f;

        internal static bool WatchtowerBlocks(Vector3 p, float padding) =>
            watchtowers.Any(t => DistanceXZ(t.Base, p) < WatchtowerReach + padding);

        sealed class WatchtowerParts
        {
            public GameObject Post, Beam, Floor, Roof, Flag, Vine, Moss;
        }

        static WatchtowerParts LoadWatchtowerParts()
        {
            var spawner = PrefabManager.GetPrefab(44032u);
            if (spawner == null) throw new InvalidOperationException("Missing the stock watch tower spawner.");
            var options = new Dictionary<string, GameObject>();
            var optionsField = AccessTools.Field(typeof(StaticGeneration), "options");
            void Collect(Transform from)
            {
                foreach (var gen in from.GetComponentsInChildren<StaticGeneration>(true))
                {
                    var distribution = optionsField.GetValue(gen);
                    if (distribution == null) continue;
                    var items = AccessTools.Property(distribution.GetType(), "Items")?.GetValue(distribution) as IEnumerable;
                    if (items == null) continue;
                    foreach (var item in items)
                    {
                        var go = AccessTools.Property(item.GetType(), "Topic")?.GetValue(item) as GameObject;
                        if (go == null || options.ContainsKey(go.name)) continue;
                        options[go.name] = go;
                        Collect(go.transform);
                    }
                }
            }
            Collect(spawner.transform);
            GameObject Option(string name) => options.TryGetValue(name, out var go) ? go :
                throw new InvalidOperationException("Missing stock watch tower part: " + name);
            var mesh = Option("Watch Tower Straight Redwood").transform.Find("Mesh");
            GameObject Part(string name) => mesh?.Cast<Transform>().FirstOrDefault(t => t.name == name)?.gameObject ??
                throw new InvalidOperationException("Missing stock watch tower part: " + name);
            return new WatchtowerParts
            {
                Post = Part("Pole Branch Redwood"),
                Beam = Option("Pole Stick Redwood"),
                Floor = Part("Floor Planks 2m Redwood"),
                Roof = Option("Watch Tower Roof Leafy"),
                Flag = Option("Hebios Flag"),
                Vine = Option("Static Woodcut Vines V1 Large"),
                Moss = Option("Ground Moss Planes"),
            };
        }

        static void PrepareWatchtower(ForestGenerator owner, int seed)
        {
            var state = For(owner);
            if (seed != 355373694 || state.Watchtowers.Count > 0) return;
            watchtowers.Clear();
            WatchtowerParts parts;
            try { parts = LoadWatchtowerParts(); }
            catch (Exception e) { MelonLogger.Warning("FOREST_WATCHTOWER_SKIPPED: " + e); return; }
            foreach (var site in WatchtowerSites) BuildWatchtower(owner, state, parts, site.Name, site.Site, site.GlideYaw);
        }

        static void BuildWatchtower(ForestGenerator owner, State state, WatchtowerParts parts, string name, Vector2 site, float glideYaw)
        {
            GameObject root = null;
            try
            {
                var terrain = state.Terrain;
                if (!state.Mask.Allows(site.x, site.y, 30))
                    throw new InvalidOperationException("site is outside the forest.");
                float Ground(float x, float z) => terrain.GetHeightAtPosition(x, z);
                if (float.IsNaN(glideYaw))
                {
                    // Face the glide plank down the steepest side of the hill.
                    float lowest = float.PositiveInfinity;
                    for (int d = 0; d < 8; d++)
                    {
                        var dir = Quaternion.Euler(0, d * 45, 0) * Vector3.back;
                        float g = Ground(site.x + dir.x * 25, site.y + dir.z * 25) + Ground(site.x + dir.x * 45, site.y + dir.z * 45);
                        if (g < lowest) { lowest = g; glideYaw = d * 45; }
                    }
                }
                var rotation = Quaternion.Euler(0, glideYaw, 0);
                var posts = new List<Vector2>();
                for (int ix = -1; ix <= 1; ix++)
                    for (int iz = -1; iz <= 1; iz++)
                        if (ix != 0 || iz != 0) posts.Add(new Vector2(ix * WatchtowerHalf, iz * WatchtowerHalf));
                Vector3 WorldXZ(Vector2 local) { var w = rotation * new Vector3(local.x, 0, local.y); return new Vector3(site.x + w.x, 0, site.y + w.z); }
                float top = posts.Max(p => { var w = WorldXZ(p); return Ground(w.x, w.z); });
                float low = posts.Min(p => { var w = WorldXZ(p); return Ground(w.x, w.z); });
                if (top - low > 2.5f) throw new InvalidOperationException($"ground is too uneven ({top - low:F1} m).");
                var origin = new Vector3(site.x, top, site.y);
                root = new GameObject(name + " tower");
                root.transform.SetParent(owner.transform, false);
                root.transform.position = origin;
                root.transform.rotation = rotation;
                var tr = root.transform;
                int pieces = 0;

                GameObject Place(GameObject source, Vector3 local, Quaternion rotation, Vector3 scale, string name)
                {
                    var go = Object.Instantiate(source, tr, false);
                    go.name = name;
                    go.transform.localPosition = local;
                    go.transform.localRotation = rotation;
                    go.transform.localScale = scale;
                    go.SetActive(true);
                    pieces++;
                    return go;
                }
                // A pole stick lies along its local X and is about 2.35 m long.
                void Stick(Vector3 a, Vector3 b, string name, float thickness = 1)
                {
                    var d = b - a;
                    Place(parts.Beam, (a + b) * .5f, Quaternion.FromToRotation(Vector3.right, d.normalized),
                        new Vector3(d.magnitude / 2.35f, thickness, thickness), name);
                }
                Vector3 P(Vector2 xz, float y) => new Vector3(xz.x, y, xz.y);

                // Posts: one 5 m length per tier, end to end. The bottom tier reaches into the ground.
                const float postLength = 6.1f;
                for (int k = 0; k < WatchtowerTiers; k++)
                    foreach (var p in posts)
                    {
                        float bottom = k * WatchtowerTierHeight;
                        if (k == 0) { var w = WorldXZ(p); bottom = Ground(w.x, w.z) - origin.y - .4f; }
                        float topY = (k + 1) * WatchtowerTierHeight;
                        Place(parts.Post, P(p, bottom), Quaternion.Euler(0, (posts.IndexOf(p) * 90) % 360, 0),
                            new Vector3(1, (topY - bottom) / postLength, 1), $"Post {k}.{posts.IndexOf(p)}");
                    }

                // The eight bays round the outside, corner to middle post.
                var ring = new[] { new Vector2(-2, -2), new Vector2(0, -2), new Vector2(2, -2), new Vector2(2, 0),
                    new Vector2(2, 2), new Vector2(0, 2), new Vector2(-2, 2), new Vector2(-2, 0) };
                var quadrants = new[] { new Vector2(1, 1), new Vector2(-1, 1), new Vector2(-1, -1), new Vector2(1, -1) };
                float deck = WatchtowerDeckHeight;
                for (int f = 1; f <= WatchtowerTiers; f++)
                {
                    float y = f * WatchtowerTierHeight;
                    var hole = quadrants[f % 4];
                    // Floor: four plank squares, less the one the ladder comes up through.
                    foreach (var q in quadrants)
                        if (q != hole)
                            Place(parts.Floor, new Vector3(q.x * 1.1f, y, q.y * 1.1f), Quaternion.Euler(0, 90 * (f % 2), 0), Vector3.one, $"Floor {f}");
                    for (int b = 0; b < ring.Length; b++)
                    {
                        var a = ring[b]; var c = ring[(b + 1) % ring.Length];
                        bool glideGap = f == WatchtowerTiers && a.y == -2 && c.y == -2;
                        Stick(P(a, y - .12f), P(c, y - .12f), $"Floor beam {f}");
                        if (!glideGap) Stick(P(a, y + 1.0f), P(c, y + 1.0f), $"Rail {f}");
                        // Two braces per bay below this floor, zigzagging: hand and foot holds.
                        float under = y - WatchtowerTierHeight;
                        Stick(P(a, under + .5f), P(c, under + 2.3f), $"Brace {f}");
                        Stick(P(c, under + 2.7f), P(a, under + 4.5f), $"Brace {f}");
                    }
                    // Rung ladder from the floor below up through this floor's hole, against the outer edge.
                    var lx = new Vector3(hole.x * 1.62f, 0, hole.y * 1.1f);
                    float from = y - WatchtowerTierHeight;
                    foreach (float side in new[] { -.42f, .42f })
                        Stick(new Vector3(lx.x, from - .05f, lx.z + side), new Vector3(lx.x, y + 1.05f, lx.z + side), $"Ladder rail {f}");
                    for (float r = from + .4f; r <= y + .9f; r += .45f)
                        Stick(new Vector3(lx.x, r, lx.z - .5f), new Vector3(lx.x, r, lx.z + .5f), $"Ladder rung {f}", .9f);
                }

                // Glide plank: a plank square standing out over the south side of the top deck,
                // held by two braces from the deck posts below.
                Place(parts.Floor, new Vector3(0, deck, -WatchtowerFloorEdge - 1.1f), Quaternion.identity, Vector3.one, "Glide plank");
                Stick(new Vector3(-1, deck - .12f, -WatchtowerFloorEdge - 2.2f), new Vector3(1, deck - .12f, -WatchtowerFloorEdge - 2.2f), "Glide plank lip");
                foreach (float x in new[] { -1f, 1f })
                    Stick(new Vector3(x * 2, deck - 2.2f, -2), new Vector3(x, deck - .15f, -WatchtowerFloorEdge - 2.1f), "Glide plank brace");

                // Roof: the stock leafy watch tower roof, scaled up for the wider deck, on posts
                // that rise from the deck corners.
                var roof = Place(parts.Roof, Vector3.zero, Quaternion.identity, new Vector3(1.75f, 1.35f, 1.75f), "Roof");
                Physics.SyncTransforms();
                // Measure the roof by its timber frame only: its loose hanging leaves reach far below it.
                var roofBounds = WoodBounds(roof);
                roof.transform.position += new Vector3(origin.x - roofBounds.center.x, origin.y + deck + 2.6f - roofBounds.min.y, origin.z - roofBounds.center.z);
                Physics.SyncTransforms();
                roofBounds = WoodBounds(roof);
                float roofPost = roofBounds.min.y - origin.y + .35f;
                // The roof's loose leaf fronds hang well below its frame; drop any that would reach
                // into head height on the deck.
                int fronds = 0;
                foreach (var leaf in roof.GetComponentsInChildren<Renderer>(true).ToArray())
                {
                    if (leaf == null || leaf.bounds.min.y > origin.y + deck + 2.1f) continue;
                    var n = (leaf.GetComponent<MeshFilter>()?.sharedMesh?.name ?? leaf.name).ToLowerInvariant();
                    if (n.Contains("pole") || n.Contains("stick") || n.Contains("plank")) continue;
                    if (leaf.GetComponentsInChildren<Renderer>(true).Length > 1) continue;
                    leaf.gameObject.SetActive(false);
                    fronds++;
                }
                foreach (var p in new[] { new Vector2(-2, -2), new Vector2(2, -2), new Vector2(2, 2), new Vector2(-2, 2) })
                    Place(parts.Post, P(p, deck), Quaternion.identity, new Vector3(1, (roofPost - deck) / postLength, 1), "Roof post");

                // Hebios flags under the rails of tiers 2 and 4, and vines on the lowest braces.
                foreach (var (f, face) in new[] { (2, new Vector2(1, 0)), (2, new Vector2(-1, 0)), (4, new Vector2(0, 1)), (4, new Vector2(0, -1)) })
                {
                    float y = f * WatchtowerTierHeight + .95f;
                    var at = new Vector3(face.x * 2.12f, y, face.y * 2.12f);
                    Place(parts.Flag, at, Quaternion.LookRotation(new Vector3(face.x, 0, face.y)), Vector3.one, "Hebios flag");
                }
                for (int i = 0; i < 6; i++)
                {
                    var a = ring[i]; var c = ring[(i + 1) % ring.Length];
                    var at = Vector2.Lerp(a, c, .5f) * 1.05f;
                    var outward = new Vector3(at.x, 0, at.y).normalized;
                    Place(parts.Vine, new Vector3(at.x, 1.4f + (i % 3) * .9f, at.y), Quaternion.LookRotation(outward), Vector3.one * 1.2f, "Vines");
                }
                Place(parts.Moss, new Vector3(0, Ground(origin.x, origin.z) - origin.y + .03f, 0), Quaternion.identity, Vector3.one * 1.3f, "Ground moss");

                // Every collider keeps the stock part's own layer, so the frame is climbable and
                // walkable exactly like the game's own towers.
#if !FOREST_CLIENT
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
                foreach (var lod in root.GetComponentsInChildren<LODGroup>(true)) lod.enabled = false;
#endif
                Physics.SyncTransforms();
                state.Watchtowers.Add(root);
                // A forest map board on the top deck, in the back corner, facing away from the glide plank.
                var nearest = state.Trail?.MapBoards?.OrderBy(b => DistanceXZ(b.Position, origin)).FirstOrDefault();
                var tower = new Watchtower { Name = name, Base = origin, Rotation = rotation };
                tower.Board = new ForestMapBoardSite { Name = name, Piece = nearest?.Piece ?? 3,
                    Position = origin + rotation * new Vector3(-1.15f, deck - .05f, 1.55f), Rotation = rotation };
                watchtowers.Add(tower);
                var all = Bounds(root);
                MelonLogger.Msg($"FOREST_WATCHTOWER_READY name={name} base={origin} glideYaw={glideYaw:F0} deck={origin.y + deck:F1} pieces={pieces} droppedFronds={fronds} colliders={root.GetComponentsInChildren<Collider>(true).Length} bounds={all.size} groundSpread={top - low:F2}");
                ReportWatchtowerOverlaps(root, origin, rotation, all);
            }
            catch (Exception e)
            {
                if (root != null) Object.Destroy(root);
                MelonLogger.Warning($"FOREST_WATCHTOWER_SKIPPED name={name}: {e}");
            }
        }

        static Bounds WoodBounds(GameObject go)
        {
            var wood = go.GetComponentsInChildren<MeshRenderer>(true).Where(r =>
            {
                var n = (r.GetComponent<MeshFilter>()?.sharedMesh?.name ?? r.name).ToLowerInvariant();
                return n.Contains("pole") || n.Contains("stick") || n.Contains("plank");
            }).ToArray();
            if (wood.Length == 0) return Bounds(go);
            var b = wood[0].bounds;
            foreach (var r in wood) b.Encapsulate(r.bounds);
            return b;
        }

        static Bounds Bounds(GameObject go)
        {
            var renderers = go.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.zero);
            var b = renderers[0].bounds;
            foreach (var r in renderers) b.Encapsulate(r.bounds);
            return b;
        }

        // Logs anything solid standing inside the tower's footprint (rocks, trees, landmarks), so
        // a clash shows up in the server log instead of in a headset.
        static void ReportWatchtowerOverlaps(GameObject root, Vector3 origin, Quaternion rotation, Bounds bounds)
        {
            var box = new Vector3(WatchtowerFloorEdge + 2.4f, bounds.extents.y, WatchtowerFloorEdge + 2.4f);
            var hits = Physics.OverlapBox(new Vector3(origin.x, bounds.center.y, origin.z), box, rotation, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => c != null && !(c is TerrainCollider) && !c.transform.IsChildOf(root.transform))
                .Select(c => c.transform.root.name + "/" + c.name).Distinct().Take(20).ToArray();
            MelonLogger.Msg((hits.Length == 0 ? "FOREST_WATCHTOWER_CLEAR " : "FOREST_WATCHTOWER_OVERLAP ") + root.name + " " + string.Join("; ", hits));
        }
    }
}
