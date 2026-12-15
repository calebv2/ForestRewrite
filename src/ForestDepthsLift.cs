#if FOREST_CLIENT
#pragma warning disable 0169, 0414, 0649
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Alta.Caves;
using Alta.Chunks;
using Alta.Networking;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    // The Depths lift: the game's own crank lift (the one in the forest's Descent Shafts), hung in a
    // shaft cut through the far east end of the Hollow floor and stopping on the flat step at the top
    // of Depths floor 1's entry ramp. Everything here exists only while the Depths are switched on,
    // and is built the same way on the server and on every client.
    public sealed partial class ForestRewriteMod
    {
        const uint DepthsLiftPrefab = 52804u;
        // The stock lift's float runs from 0 to 50 and its cage moves one metre per unit.
        const float StockLiftTravel = 50f;
        // The lift's root sits over the middle of floor 1's open entry slot.
        static readonly Vector2 DepthsLiftXZ = new Vector2(1663f, 1358.9f);
        const float DepthsLiftYaw = 90f;
        // The cage's deck stops level with the flat step at the top of floor 1's ramp.
        const float DepthsLiftLandingY = -1.3f;
        // Floor height where the stock bottom crank stands, beside the cage at the foot.
        const float DepthsLiftCrankFloorY = -2.3f;
        // Rock that closes floor 1's open entry slot round the shaft, just under the slot's top.
        const float DepthsCapY = -.05f;
        static readonly Rect DepthsCapArea = Rect.MinMaxRect(1659.5f, 1352.5f, 1666.5f, 1374f);
        // Floor 1's entry slot is open to the sky between these x values; the shaft must fit inside.
        const float DepthsSlotWest = 1660.25f, DepthsSlotEast = 1665.75f;
        const float DepthsShaftMargin = .3f;
        static readonly Color DepthsRockTint = new Color(.18f, .18f, .35f, .35f);
        // The rock shader blends four ATT cave textures by vertex colour: red is hard dirt, blue and
        // alpha are crag. One flat mix everywhere reads as a blur, so ground that faces up gets the
        // dirt the game's own cave floors use and walls and ceilings get crag.
        static readonly Color DepthsRockFloor = new Color(1f, 0f, 0f, 0f);
        static readonly Color DepthsRockWall = new Color(0f, 0f, .5f, .5f);
        static void BlendDepthsRock(Mesh mesh)
        {
            var normals = mesh.normals;
            var colors = new Color[normals.Length];
            for (int i = 0; i < normals.Length; i++)
                colors[i] = Color.Lerp(DepthsRockWall, DepthsRockFloor, Mathf.InverseLerp(.45f, .8f, normals[i].y));
            mesh.colors = colors;
        }
        // At the foot, floor 1's ramp drops a metre just north of the cage. A plank ramp leads down
        // from the deck to the next step, under a raised bay in the cap so nobody hits their head.
        const float DepthsAlcoveTop = 1.0f, DepthsAlcoveNorth = 1363.4f;
        const float DepthsRampWest = 1662.05f, DepthsRampEast = 1665.2f, DepthsRampFootZ = 1362.9f, DepthsRampFootY = -2.5f;
        // The railing round the shaft mouth stands this far out from the opening; its west (town) side is open.
        const float DepthsRailOut = .25f;

        static float HollowFloorY => HollowJunction.y - 20f;

        sealed class LiftGeometry
        {
            internal float DeckTop, RootY, Travel, CageNorth;
            internal Rect Shaft;
        }
        static LiftGeometry depthsLift;
        static bool depthsLiftFailed;

        // Read the stock lift's deck height and footprint from its colliders, which exist on the server
        // and on clients alike, so both sides cut exactly the same shaft.
        static LiftGeometry DepthsLift()
        {
            if (depthsLift != null) return depthsLift;
            var prefab = PrefabManager.GetPrefab(DepthsLiftPrefab) ?? throw new InvalidOperationException("Missing the stock crank lift.");
            var root = prefab.transform;
            var cage = root.Find("Elevator") ?? throw new InvalidOperationException("The stock crank lift has no cage.");
            var deck = cage.Find("Elevator Floor") ?? throw new InvalidOperationException("The stock crank lift has no deck.");
            var toRoot = root.worldToLocalMatrix;
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            var tops = new List<float>();
            foreach (var box in cage.GetComponentsInChildren<BoxCollider>(true))
            {
                if (box.isTrigger || box.name == "Movement") continue;
                var m = toRoot * box.transform.localToWorldMatrix;
                float top = float.NegativeInfinity;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f);
                    var p = m.MultiplyPoint3x4(box.center + Vector3.Scale(box.size, corner));
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x); minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                    top = Mathf.Max(top, p.y);
                }
                if (box.transform.IsChildOf(deck) && m.MultiplyPoint3x4(box.center).y > .05f) tops.Add(top);
            }
            if (tops.Count == 0) throw new InvalidOperationException("The stock crank lift has no deck planks.");
            tops.Sort();
            float deckTop = tops[tops.Count / 2];
            // Turn the footprint into the world and leave a hand's width round the cage.
            var turn = Quaternion.Euler(0, DepthsLiftYaw, 0);
            var corners = new[] { new Vector3(minX, 0, minZ), new Vector3(maxX, 0, minZ), new Vector3(maxX, 0, maxZ), new Vector3(minX, 0, maxZ) }
                .Select(c => turn * c).ToArray();
            var shaft = Rect.MinMaxRect(
                DepthsLiftXZ.x + corners.Min(c => c.x) - DepthsShaftMargin, DepthsLiftXZ.y + corners.Min(c => c.z) - DepthsShaftMargin,
                DepthsLiftXZ.x + corners.Max(c => c.x) + DepthsShaftMargin, DepthsLiftXZ.y + corners.Max(c => c.z) + DepthsShaftMargin);
            depthsLift = new LiftGeometry
            {
                DeckTop = deckTop,
                RootY = HollowFloorY - deckTop,
                Travel = HollowFloorY - DepthsLiftLandingY,
                CageNorth = DepthsLiftXZ.y + corners.Max(c => c.z),
                Shaft = shaft,
            };
            MelonLogger.Msg(FormattableString.Invariant(
                $"FOREST_DEPTHS_LIFT_GEOMETRY deckTop={deckTop:F3} rootY={depthsLift.RootY:F3} travel={depthsLift.Travel:F2} cage=({minX:F2}..{maxX:F2}, {minZ:F2}..{maxZ:F2}) shaft=({shaft.xMin:F2}..{shaft.xMax:F2}, {shaft.yMin:F2}..{shaft.yMax:F2})"));
            if (shaft.xMin < DepthsSlotWest || shaft.xMax > DepthsSlotEast)
                MelonLogger.Warning($"FOREST_DEPTHS_LIFT_WIDE shaft x {shaft.xMin:F2}..{shaft.xMax:F2} is wider than floor 1's entry slot {DepthsSlotWest}..{DepthsSlotEast}.");
            return depthsLift;
        }

        static bool TryDepthsLift(out LiftGeometry lift)
        {
            lift = null;
            if (depthsLiftFailed) return false;
            try { lift = DepthsLift(); return true; }
            catch (Exception e) { depthsLiftFailed = true; MelonLogger.Warning("FOREST_DEPTHS_LIFT_UNAVAILABLE: " + e.Message); return false; }
        }

        // ---- The shaft, built with the Hollow on both sides ----

        static void BuildDepthsShaft(State state, HollowSite site)
        {
            if (!DepthsEnabled || !TryDepthsLift(out var lift)) return;
            var root = site.Root.transform;
            var shaft = lift.Shaft;
            var origin = root.position;
            int layer = state.Terrain.gameObject.layer;
            var group = new GameObject("Depths lift shaft");
            group.transform.SetParent(root, false);
            site.ShaftGroup = group;

            // 1. Open the Hollow floor over the shaft.
            var plaza = root.Find("Market cavern/Plaza and building ground");
            var floorFilter = plaza ? plaza.GetComponent<MeshFilter>() : null;
            var floorCollider = plaza ? plaza.GetComponent<MeshCollider>() : null;
            if (!floorFilter || !floorFilter.sharedMesh) throw new InvalidOperationException("Missing the Hollow floor mesh.");
            var opened = CutFloorOpening(floorFilter.sharedMesh, plaza, shaft, out int cut, out int removed);
            site.ShaftFloor = opened;
            floorFilter.sharedMesh = opened;
            if (floorCollider) { floorCollider.sharedMesh = null; floorCollider.sharedMesh = opened; }

            // 2. Floor crystals that grew where the shaft now is.
            int hidden = 0;
            var crystals = root.Find("Market cavern/Floor crystals");
            if (crystals)
            {
                var keepClear = new Rect(shaft.xMin - .6f, shaft.yMin - .6f, shaft.width + 1.2f, shaft.height + 1.2f);
                foreach (Transform crystal in crystals)
                    if (keepClear.Contains(new Vector2(crystal.position.x, crystal.position.z))) { crystal.gameObject.SetActive(false); hidden++; }
            }

            // 3. Rock lining down the four sides, from the Hollow floor to the cap.
            Vector3 L(float x, float y, float z) => new Vector3(x, y, z) - origin;
            var stone = plaza.GetComponent<MeshRenderer>()?.sharedMaterial;
            float top = HollowFloorY, bottom = DepthsCapY;
            var sides = new List<Vector3>(); var sideFaces = new List<int>();
            void Quad(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing)
            {
                int i = v.Count; v.Add(a); v.Add(b); v.Add(c); v.Add(d);
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), facing) > 0) t.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
                else t.AddRange(new[] { i, i + 2, i + 1, i, i + 3, i + 2 });
            }
            // A rough rock face instead of a flat quad: a grid about half a metre apart, each point pushed
            // back into the rock (never into the shaft) by layered noise, easing to flat at the edges so
            // the faces still meet each other, the Hollow floor and floor 1.
            int roughPoints = 0;
            void Rough(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, Vector3 cc, Vector3 d, Vector3 facing)
            {
                int cols = Mathf.Max(2, Mathf.CeilToInt((b - a).magnitude / .5f)), rows = Mathf.Max(2, Mathf.CeilToInt((d - a).magnitude / .5f));
                float wide = (b - a).magnitude, tall = (d - a).magnitude;
                int start = v.Count;
                for (int r = 0; r <= rows; r++)
                    for (int k = 0; k <= cols; k++)
                    {
                        float u = k / (float)cols, w = r / (float)rows;
                        var p = Vector3.Lerp(Vector3.Lerp(a, b, u), Vector3.Lerp(d, cc, u), w);
                        float ease = Mathf.SmoothStep(0, 1, Mathf.Clamp01(Mathf.Min(u * wide, (1 - u) * wide) / .7f))
                                   * Mathf.SmoothStep(0, 1, Mathf.Clamp01(Mathf.Min(w * tall, (1 - w) * tall) / .7f));
                        p -= facing * ShaftRelief(p + origin) * ease;
                        v.Add(p); roughPoints++;
                    }
                for (int r = 0; r < rows; r++)
                    for (int k = 0; k < cols; k++)
                    {
                        int i0 = start + r * (cols + 1) + k, i1 = i0 + 1, i2 = i0 + cols + 2, i3 = i0 + cols + 1;
                        if (Vector3.Dot(Vector3.Cross(v[i1] - v[i0], v[i2] - v[i0]), facing) > 0) t.AddRange(new[] { i0, i1, i2, i0, i2, i3 });
                        else t.AddRange(new[] { i0, i2, i1, i0, i3, i2 });
                    }
            }
            float x0 = shaft.xMin, x1 = shaft.xMax, z0 = shaft.yMin, z1 = shaft.yMax;
            Rough(sides, sideFaces, L(x0, top, z0), L(x0, top, z1), L(x0, bottom, z1), L(x0, bottom, z0), Vector3.right);
            Rough(sides, sideFaces, L(x1, top, z0), L(x1, top, z1), L(x1, bottom, z1), L(x1, bottom, z0), Vector3.left);
            Rough(sides, sideFaces, L(x0, top, z0), L(x1, top, z0), L(x1, bottom, z0), L(x0, bottom, z0), Vector3.forward);
            Rough(sides, sideFaces, L(x0, top, z1), L(x1, top, z1), L(x1, DepthsAlcoveTop, z1), L(x0, DepthsAlcoveTop, z1), Vector3.back);
            // The raised bay north of the shaft foot: its three walls down to the cap.
            float za = DepthsAlcoveNorth;
            Rough(sides, sideFaces, L(x0, DepthsAlcoveTop, z1), L(x0, DepthsAlcoveTop, za), L(x0, bottom, za), L(x0, bottom, z1), Vector3.right);
            Rough(sides, sideFaces, L(x1, DepthsAlcoveTop, z1), L(x1, DepthsAlcoveTop, za), L(x1, bottom, za), L(x1, bottom, z1), Vector3.left);
            Rough(sides, sideFaces, L(x0, DepthsAlcoveTop, za), L(x1, DepthsAlcoveTop, za), L(x1, bottom, za), L(x0, bottom, za), Vector3.back);
            var lining = RockMesh("Depths shaft lining", sides, sideFaces, origin, true);
            site.ShaftMeshes.Add(lining);
            Part(group.transform, "Shaft lining", lining, stone, layer);

            // 4. The cap: rock just under floor 1's top, closing the rest of its open entry slot.
            var cap = new List<Vector3>(); var capFaces = new List<int>();
            void CapPiece(float ax, float az, float bx, float bz) =>
                Quad(cap, capFaces, L(ax, bottom, az), L(bx, bottom, az), L(bx, bottom, bz), L(ax, bottom, bz), Vector3.down);
            var c = DepthsCapArea;
            CapPiece(c.xMin, c.yMin, c.xMax, z0);
            CapPiece(c.xMin, za, c.xMax, c.yMax);
            CapPiece(c.xMin, z0, x0, za);
            CapPiece(x1, z0, c.xMax, za);
            Rough(cap, capFaces, L(x0, DepthsAlcoveTop, z1), L(x1, DepthsAlcoveTop, z1), L(x1, DepthsAlcoveTop, za), L(x0, DepthsAlcoveTop, za), Vector3.down);
            var capMesh = RockMesh("Depths shaft cap", cap, capFaces, origin, false);
            site.ShaftMeshes.Add(capMesh);
            Part(group.transform, "Shaft cap", capMesh, stone, layer);

            // Solid walls and cap: boxes behind each face, so nothing slips through a seam.
            void Box(string name, Vector3 min, Vector3 max)
            {
                var go = new GameObject(name); go.layer = layer; go.transform.SetParent(group.transform, false);
                var box = go.AddComponent<BoxCollider>();
                box.center = (min + max) * .5f - origin; box.size = max - min;
            }
            const float thick = .5f;
            Box("Shaft wall west", new Vector3(x0 - thick, bottom, z0 - thick), new Vector3(x0, top, z1 + thick));
            Box("Shaft wall east", new Vector3(x1, bottom, z0 - thick), new Vector3(x1 + thick, top, z1 + thick));
            Box("Shaft wall south", new Vector3(x0 - thick, bottom, z0 - thick), new Vector3(x1 + thick, top, z0));
            Box("Shaft wall north", new Vector3(x0 - thick, DepthsAlcoveTop, z1), new Vector3(x1 + thick, top, z1 + thick));
            Box("Bay wall west", new Vector3(x0 - thick, bottom, z1), new Vector3(x0, DepthsAlcoveTop + .4f, za + thick));
            Box("Bay wall east", new Vector3(x1, bottom, z1), new Vector3(x1 + thick, DepthsAlcoveTop + .4f, za + thick));
            Box("Bay wall north", new Vector3(x0 - thick, bottom, za), new Vector3(x1 + thick, DepthsAlcoveTop + .4f, za + thick));
            Box("Bay ceiling", new Vector3(x0, DepthsAlcoveTop, z1), new Vector3(x1, DepthsAlcoveTop + .4f, za));
            Box("Cap south", new Vector3(c.xMin, bottom, c.yMin), new Vector3(c.xMax, bottom + .4f, z0));
            Box("Cap north", new Vector3(c.xMin, bottom, za), new Vector3(c.xMax, bottom + .4f, c.yMax));
            Box("Cap west", new Vector3(c.xMin, bottom, z0), new Vector3(x0, bottom + .4f, za));
            Box("Cap east", new Vector3(x1, bottom, z0), new Vector3(c.xMax, bottom + .4f, za));

            // 4b. Stock watch tower timber: a railing round the mouth and a plank ramp at the foot.
            BuildShaftTimber(group.transform, lift, shaft);

            // 5. Holes in the native terrain sheet (just under the Hollow floor) over the shaft.
            var terrain = state.Terrain; var data = terrain.TerrainData; var offset = terrain.Offset;
            float cell = terrain.Size.x / data.holesResolution;
            int hx0 = Mathf.FloorToInt((x0 - offset.x) / cell), hx1 = Mathf.CeilToInt((x1 - offset.x) / cell);
            int hz0 = Mathf.FloorToInt((z0 - offset.z) / cell), hz1 = Mathf.CeilToInt((z1 - offset.z) / cell);
            var before = data.GetHoles(hx0, hz0, hx1 - hx0, hz1 - hz0);
            site.ShaftHoles = before;
            site.ShaftCells = new RectInt(hx0, hz0, hx1 - hx0, hz1 - hz0);
            data.SetHoles(hx0, hz0, new bool[hz1 - hz0, hx1 - hx0]);
            site.ShaftArea = shaft;
            site.HasShaft = true;

#if FOREST_CLIENT
            OpenShaftMouth(state, site, group.transform, shaft);
            PlaceShaftGems(root, group.transform, shaft);
#endif
            Physics.SyncTransforms();
            MelonLogger.Msg(FormattableString.Invariant(
                $"FOREST_DEPTHS_SHAFT_READY roughPoints={roughPoints} shaft=({x0:F2}..{x1:F2}, {z0:F2}..{z1:F2}) from={top:F2} to={bottom:F2} floorTrianglesCut={cut} floorPiecesRemoved={removed} crystalsHidden={hidden} terrainHoles={hx1 - hx0}x{hz1 - hz0}"));
        }

        static void BuildShaftTimber(Transform group, LiftGeometry lift, Rect shaft)
        {
            WatchtowerParts parts;
            try { parts = LoadWatchtowerParts(); }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_SHAFT_TIMBER skipped: " + e.Message); return; }
            int pieces = 0;
            GameObject Place(GameObject source, Vector3 at, Quaternion rotation, Vector3 scale, string name)
            {
                var go = Object.Instantiate(source, group, false);
                go.name = name; go.transform.position = at; go.transform.rotation = rotation; go.transform.localScale = scale;
                go.SetActive(true); pieces++;
                return go;
            }
            // A pole stick lies along its local X and is about 2.35 m long.
            void Pole(Vector3 a, Vector3 b, string name, float thickness = 1)
            {
                var d = b - a;
                Place(parts.Beam, (a + b) * .5f, Quaternion.FromToRotation(Vector3.right, d.normalized), new Vector3(d.magnitude / 2.35f, thickness, thickness), name);
            }

            // Railing: north, east and south sides; the west side, facing the town, is open but for a
            // metre of rail at each corner.
            float floor = HollowFloorY;
            float rx0 = shaft.xMin - DepthsRailOut, rx1 = shaft.xMax + DepthsRailOut, rz0 = shaft.yMin - DepthsRailOut, rz1 = shaft.yMax + DepthsRailOut;
            Vector3 F(float x, float z, float up) => new Vector3(x, floor + up, z);
            var runs = new[]
            {
                (F(rx0, rz1, 0), F(rx1, rz1, 0)), (F(rx1, rz1, 0), F(rx1, rz0, 0)), (F(rx1, rz0, 0), F(rx0, rz0, 0)),
                (F(rx0, rz0, 0), F(rx0, rz0 + 1.05f, 0)), (F(rx0, rz1 - 1.05f, 0), F(rx0, rz1, 0)),
            };
            var posts = new List<Vector3>();
            foreach (var (a, b) in runs)
            {
                int bays = Mathf.Max(1, Mathf.CeilToInt((b - a).magnitude / 2.6f));
                for (int i = 0; i <= bays; i++)
                {
                    var p = Vector3.Lerp(a, b, i / (float)bays);
                    if (!posts.Any(q => (q - p).sqrMagnitude < .01f)) posts.Add(p);
                }
                Pole(a + Vector3.up * 1.0f, b + Vector3.up * 1.0f, "Shaft rail");
                Pole(a + Vector3.up * .5f, b + Vector3.up * .5f, "Shaft rail");
            }
            foreach (var p in posts) Pole(p + Vector3.down * .3f, p + Vector3.up * 1.12f, "Shaft rail post");

            // Ramp at the foot: one plank square, stretched and tilted, from the cage's north edge down
            // to floor 1's next step, with a crossbeam under its top edge and two legs.
            var ramp = Place(parts.Floor, Vector3.zero, Quaternion.identity, Vector3.one, "Lift ramp");
            Physics.SyncTransforms();
            var solid = ramp.GetComponentsInChildren<Collider>(true).Where(k => !k.isTrigger).ToArray();
            Bounds piece;
            if (solid.Length > 0) { piece = solid[0].bounds; foreach (var k in solid) piece.Encapsulate(k.bounds); }
            else piece = WoodBounds(ramp);
            float topY = DepthsLiftLandingY + .03f, topZ = lift.CageNorth + .08f;
            var upper = new Vector3((DepthsRampWest + DepthsRampEast) * .5f, topY, topZ);
            var lower = new Vector3(upper.x, DepthsRampFootY, DepthsRampFootZ);
            var along = (lower - upper).normalized;
            var turn = Quaternion.LookRotation(along, Vector3.up);
            float length = (lower - upper).magnitude, width = DepthsRampEast - DepthsRampWest;
            var scale = new Vector3(width / Mathf.Max(.1f, piece.size.x), 1, (length + .1f) / Mathf.Max(.1f, piece.size.z));
            ramp.transform.localScale = scale;
            ramp.transform.rotation = turn;
            ramp.transform.position = (upper + lower) * .5f - turn * new Vector3(piece.center.x * scale.x, piece.max.y, piece.center.z * scale.z);
            // A plain sloped collider as well, so the ramp is walkable whatever the planks carry.
            var walk = new GameObject("Lift ramp walk");
            walk.layer = ramp.layer; walk.transform.SetParent(group, false);
            walk.transform.position = (upper + lower) * .5f; walk.transform.rotation = turn;
            var walkBox = walk.AddComponent<BoxCollider>();
            walkBox.center = new Vector3(0, -.15f, 0); walkBox.size = new Vector3(width, .3f, length + .1f);
            Pole(new Vector3(DepthsRampWest + .1f, topY - .14f, topZ + .12f), new Vector3(DepthsRampEast - .1f, topY - .14f, topZ + .12f), "Lift ramp crossbeam");
            foreach (float x in new[] { DepthsRampWest + .35f, DepthsRampEast - .35f })
                Pole(new Vector3(x, DepthsRampFootY - .25f, topZ + .2f), new Vector3(x, topY - .2f, topZ + .2f), "Lift ramp leg");
            MelonLogger.Msg(FormattableString.Invariant(
                $"FOREST_DEPTHS_SHAFT_TIMBER pieces={pieces} railPosts={posts.Count} ramp=({upper.y:F2} at z {upper.z:F2}) to ({lower.y:F2} at z {lower.z:F2}) slope={Mathf.Atan2(upper.y - lower.y, lower.z - upper.z) * Mathf.Rad2Deg:F0}deg plankPiece={piece.size.x:F2}x{piece.size.z:F2} top={piece.max.y:F2} colliders={solid.Length}"));
        }

        // How far the shaft's rock face sits back from its flat line at a point: broad lumps, finer
        // knobs and faint horizontal bands like layered stone; 0.15 to 0.75 m.
        static float ShaftRelief(Vector3 world)
        {
            float s = world.x + world.z * 1.37f, y = world.y;
            float lumps = Mathf.PerlinNoise(s * .45f + 11.3f, y * .32f + 4.1f);
            float knobs = Mathf.PerlinNoise(s * 1.6f + 3.7f, y * 1.4f + 19.2f);
            float bands = .5f + .5f * Mathf.Sin(y * 2.1f + Mathf.PerlinNoise(s * .2f, y * .1f) * 3f);
            return .15f + .6f * Mathf.Clamp01(lumps * .6f + knobs * .25f + bands * .15f);
        }

        static void ReleaseDepthsShaft(State state, HollowSite site)
        {
            if (site == null) return;
            if (site.HasShaft && state.Terrain && state.Terrain.TerrainData && site.ShaftHoles != null)
                state.Terrain.TerrainData.SetHoles(site.ShaftCells.x, site.ShaftCells.y, site.ShaftHoles);
            site.HasShaft = false;
            site.ShaftHoles = null;
            if (site.ShaftFloor) Object.Destroy(site.ShaftFloor);
            foreach (var mesh in site.ShaftMeshes) if (mesh) Object.Destroy(mesh);
            site.ShaftMeshes.Clear();
        }

        static void Part(Transform parent, string name, Mesh mesh, Material material, int layer)
        {
            var go = new GameObject(name); go.layer = layer; go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.TwoSided;
#if !FOREST_CLIENT
            renderer.enabled = false;
#endif
        }

        // Same texture mapping and tint as the Hollow's own rock (local xz or height, a quarter scale).
        static Mesh RockMesh(string name, List<Vector3> vertices, List<int> faces, Vector3 origin, bool upright)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(faces, 0);
            mesh.SetUVs(0, vertices.Select(v => upright ? new Vector2(v.x + v.z, v.y) * .25f : new Vector2(v.x, v.z) * .25f).ToList());
            mesh.SetColors(vertices.Select(_ => DepthsRockTint).ToList());
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            BlendDepthsRock(mesh);
            return mesh;
        }

        struct FloorCorner { internal Vector3 P, N; internal Vector2 Uv; internal Color C; internal Vector2 W; }

        static FloorCorner Between(FloorCorner a, FloorCorner b, float t) => new FloorCorner
        {
            P = Vector3.Lerp(a.P, b.P, t), N = Vector3.Lerp(a.N, b.N, t).normalized, Uv = Vector2.Lerp(a.Uv, b.Uv, t),
            C = Color.Lerp(a.C, b.C, t), W = Vector2.Lerp(a.W, b.W, t),
        };

        // Split convex pieces along one line (axis 0: x = at, axis 1: z = at), keeping the winding.
        static List<List<FloorCorner>> SplitPieces(List<List<FloorCorner>> pieces, int axis, float at)
        {
            var result = new List<List<FloorCorner>>();
            foreach (var piece in pieces)
            {
                var low = new List<FloorCorner>(); var high = new List<FloorCorner>();
                for (int i = 0; i < piece.Count; i++)
                {
                    var a = piece[i]; var b = piece[(i + 1) % piece.Count];
                    float da = (axis == 0 ? a.W.x : a.W.y) - at, db = (axis == 0 ? b.W.x : b.W.y) - at;
                    if (da <= 0) low.Add(a);
                    if (da >= 0) high.Add(a);
                    if ((da < 0 && db > 0) || (da > 0 && db < 0)) { var cross = Between(a, b, da / (da - db)); low.Add(cross); high.Add(cross); }
                }
                if (low.Count >= 3) result.Add(low);
                if (high.Count >= 3) result.Add(high);
            }
            return result;
        }

        // A copy of the Hollow floor with the shaft's rectangle cut out. Triangles away from the
        // shaft keep their vertices; the few that cross its edge are split exactly along it.
        static Mesh CutFloorOpening(Mesh source, Transform owner, Rect hole, out int cut, out int removed)
        {
            if (!source.isReadable) throw new InvalidOperationException("The Hollow floor mesh cannot be read.");
            var positions = source.vertices; var normals = source.normals; var uvs = source.uv; var colors = source.colors; var triangles = source.triangles;
            int count = positions.Length;
            bool hasNormals = normals.Length == count, hasUv = uvs.Length == count, hasColors = colors.Length == count;
            var outP = new List<Vector3>(positions); var outN = new List<Vector3>(hasNormals ? normals : new Vector3[count]);
            var outUv = new List<Vector2>(hasUv ? uvs : new Vector2[count]); var outC = new List<Color>(hasColors ? colors : new Color[count]);
            var outT = new List<int>(triangles.Length + 64);
            var world = positions.Select(p => { var w = owner.TransformPoint(p); return new Vector2(w.x, w.z); }).ToArray();
            FloorCorner Corner(int i) => new FloorCorner { P = positions[i], N = hasNormals ? normals[i] : Vector3.up, Uv = hasUv ? uvs[i] : Vector2.zero, C = hasColors ? colors[i] : Color.white, W = world[i] };
            cut = 0; removed = 0;
            for (int t = 0; t < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                float minX = Mathf.Min(world[a].x, Mathf.Min(world[b].x, world[c].x)), maxX = Mathf.Max(world[a].x, Mathf.Max(world[b].x, world[c].x));
                float minZ = Mathf.Min(world[a].y, Mathf.Min(world[b].y, world[c].y)), maxZ = Mathf.Max(world[a].y, Mathf.Max(world[b].y, world[c].y));
                if (maxX <= hole.xMin || minX >= hole.xMax || maxZ <= hole.yMin || minZ >= hole.yMax) { outT.Add(a); outT.Add(b); outT.Add(c); continue; }
                cut++;
                var pieces = new List<List<FloorCorner>> { new List<FloorCorner> { Corner(a), Corner(b), Corner(c) } };
                pieces = SplitPieces(pieces, 0, hole.xMin); pieces = SplitPieces(pieces, 0, hole.xMax);
                pieces = SplitPieces(pieces, 1, hole.yMin); pieces = SplitPieces(pieces, 1, hole.yMax);
                foreach (var piece in pieces)
                {
                    float area = 0; var centre = Vector2.zero;
                    for (int i = 0; i < piece.Count; i++)
                    {
                        var p = piece[i].W; var q = piece[(i + 1) % piece.Count].W;
                        area += p.x * q.y - q.x * p.y; centre += p;
                    }
                    centre /= piece.Count;
                    if (Mathf.Abs(area) < 1e-5f) continue;
                    if (hole.Contains(centre)) { removed++; continue; }
                    int first = outP.Count;
                    foreach (var corner in piece) { outP.Add(corner.P); outN.Add(corner.N); outUv.Add(corner.Uv); outC.Add(corner.C); }
                    for (int i = 1; i < piece.Count - 1; i++) { outT.Add(first); outT.Add(first + i); outT.Add(first + i + 1); }
                }
            }
            if (cut == 0) throw new InvalidOperationException("The shaft does not cross the Hollow floor.");
            var mesh = new Mesh { name = source.name + " (Depths shaft)" };
            if (outP.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(outP);
            if (hasNormals) mesh.SetNormals(outN);
            if (hasUv) mesh.SetUVs(0, outUv);
            if (hasColors) mesh.SetColors(outC);
            mesh.SetTriangles(outT, 0);
            if (!hasNormals) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // Keep the Hollow's dark atmosphere all the way down the shaft and under the cap.
        static bool InDepthsShaft(HollowSite site, Vector3 world) =>
            site.HasShaft && world.y < HollowFloorY - .3f && world.y > DepthsCapY - .5f &&
            world.x > site.ShaftArea.xMin - 1 && world.x < site.ShaftArea.xMax + 1 && world.z > site.ShaftArea.yMin - 1 && world.z < DepthsAlcoveNorth + 1;

#if FOREST_CLIENT
        static Shader depthsShaftPrime, depthsShaftOpen;

        // Stock MegaSplat still draws the terrain over its own holes. A mask over the shaft mouth
        // reserves those pixels just before the terrain draws and clears them just after.
        static void OpenShaftMouth(State state, HollowSite site, Transform group, Rect shaft)
        {
            var landscape = state.Terrain.GetComponent<Terrain>();
            if (!depthsShaftPrime || !depthsShaftOpen || !landscape)
            {
                MelonLogger.Warning("FOREST_DEPTHS_SHAFT_MOUTH_UNMASKED: the shaft mouth shaders are missing; the terrain will cover the shaft.");
                return;
            }
            float hx = shaft.width * .5f, hz = shaft.height * .5f;
            var mesh = new Mesh { name = "Depths shaft mouth" };
            mesh.vertices = new[] { new Vector3(-hx, 0, -hz), new Vector3(hx, 0, -hz), new Vector3(hx, 0, hz), new Vector3(-hx, 0, hz) };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            site.ShaftMeshes.Add(mesh);
            var masks = new List<Renderer>();
            foreach (var shader in new[] { depthsShaftPrime, depthsShaftOpen })
            {
                var material = new Material(shader);
                site.ShaftMaterials.Add(material);
                var go = new GameObject("Shaft mouth mask"); go.transform.SetParent(group, false);
                go.transform.position = new Vector3(shaft.center.x, HollowFloorY, shaft.center.y);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; renderer.enabled = false;
                masks.Add(renderer);
            }
            var mouth = group.gameObject.AddComponent<DepthsShaftMouth>();
            mouth.Landscape = landscape;
            mouth.Masks = masks.ToArray();
        }

        // A few of the tunnel's small glowing gems, set into the shaft walls on the way down, lying
        // close to the rock so the cage passes them.
        static void PlaceShaftGems(Transform root, Transform group, Rect shaft)
        {
            var source = root.Find("Market cavern/Tunnel crystals");
            var templates = source ? source.Cast<Transform>().Where(t => t.GetComponentInChildren<Renderer>()).ToArray() : new Transform[0];
            if (templates.Length == 0) { MelonLogger.Warning("FOREST_DEPTHS_SHAFT_GEMS skipped: no tunnel crystals to copy."); return; }
            var walls = new[] { Vector3.right, Vector3.back, Vector3.left, Vector3.forward };
            int placed = 0;
            for (int k = 0; k < 9; k++)
            {
                var inward = walls[k % 4];
                float along = new[] { .3f, .7f, .5f }[k % 3];
                float y = HollowFloorY - 3.6f * (k + 1);
                var at = new Vector3(
                    inward.x > 0 ? shaft.xMin : inward.x < 0 ? shaft.xMax : Mathf.Lerp(shaft.xMin, shaft.xMax, along), y,
                    inward.z > 0 ? shaft.yMin : inward.z < 0 ? shaft.yMax : Mathf.Lerp(shaft.yMin, shaft.yMax, along));
                var gem = Object.Instantiate(templates[k % templates.Length].gameObject, group, true);
                gem.name = "Shaft gem " + (k + 1);
                gem.transform.rotation = Quaternion.FromToRotation(Vector3.up, (inward * .35f + Vector3.up).normalized) * Quaternion.Euler(0, k * 47f, 0);
                at -= inward * ShaftRelief(at);
                gem.transform.position = at;
                for (int pass = 0; pass < 2; pass++)
                {
                    var renderers = gem.GetComponentsInChildren<Renderer>();
                    var b = renderers[0].bounds; foreach (var r in renderers) b.Encapsulate(r.bounds);
                    // How far the gem stands out from the wall, and where its back is.
                    float back = Vector3.Dot(b.center - at, inward) - Vector3.Dot(b.extents, new Vector3(Mathf.Abs(inward.x), 0, Mathf.Abs(inward.z)));
                    float stand = Vector3.Dot(b.center - at, inward) + Vector3.Dot(b.extents, new Vector3(Mathf.Abs(inward.x), 0, Mathf.Abs(inward.z)));
                    if (pass == 0 && stand - back > .4f) { gem.transform.localScale *= .4f / (stand - back); continue; }
                    gem.transform.position += inward * (-.1f - back) + Vector3.up * (y - b.center.y);
                    break;
                }
                foreach (var collider in gem.GetComponentsInChildren<Collider>()) Object.Destroy(collider);
                placed++;
            }
            MelonLogger.Msg("FOREST_DEPTHS_SHAFT_GEMS placed=" + placed);
        }
#endif

        // ---- The lift itself ----

        // The stock cage runs 50 m. Ours stops at floor 1, so its progress is scaled to the shaft.
        // The lift's root entity (its cage and cranks are entities embedded in it).
        static Transform LiftRootOf(Component part)
        {
            var entity = part.GetComponent<NetworkEntity>();
            return entity != null && entity.PrefabRoot != null && entity.PrefabRoot != entity ? entity.PrefabRoot.transform : part.transform.parent;
        }

        static void DepthsLiftProgress(GuidedMovement __instance, ref float value)
        {
            var root = LiftRootOf(__instance);
            if (!IsDepthsLiftRoot(root)) return;
            value *= depthsLift.Travel / StockLiftTravel;
            PlaceDepthsLiftCrank(root);
        }

        static readonly List<Transform> pendingLiftRoots = new List<Transform>();
        static float nextLiftCrankCheck;

        static void DepthsLiftInitialized(MultiDeltaInputController __instance)
        {
            var root = LiftRootOf(__instance);
            if (root && root.Find("Crank (1)") && pendingLiftRoots.Count < 64) pendingLiftRoots.Add(root);
        }

        // A lift's position is only certain once it is placed, so its bottom crank is moved here.
        static void UpdateDepthsLiftCranks()
        {
            if (pendingLiftRoots.Count == 0 || Time.realtimeSinceStartup < nextLiftCrankCheck) return;
            nextLiftCrankCheck = Time.realtimeSinceStartup + 1;
            for (int i = pendingLiftRoots.Count - 1; i >= 0; i--)
            {
                var root = pendingLiftRoots[i];
                if (!root) { pendingLiftRoots.RemoveAt(i); continue; }
                if (IsDepthsLiftRoot(root)) { PlaceDepthsLiftCrank(root); pendingLiftRoots.RemoveAt(i); }
                else if (root.position.sqrMagnitude > 1) pendingLiftRoots.RemoveAt(i);
            }
        }

        static bool IsDepthsLiftRoot(Transform root)
        {
            if (!root) return false;
            var p = root.position;
            if (Mathf.Abs(p.x - DepthsLiftXZ.x) > .5f || Mathf.Abs(p.z - DepthsLiftXZ.y) > .5f) return false;
            return DepthsEnabled && TryDepthsLift(out var lift) && Mathf.Abs(p.y - lift.RootY) < 1.5f;
        }

        // The stock bottom crank stands 50 m down. Stand it on floor 1 beside the cage instead.
        static void PlaceDepthsLiftCrank(Transform root)
        {
            var crank = root.Find("Crank (1)");
            if (!crank || crank.localPosition.y > -45f) return;
            var local = crank.localPosition;
            crank.localPosition = new Vector3(local.x, DepthsLiftCrankFloorY - depthsLift.RootY, local.z);
            MelonLogger.Msg(FormattableString.Invariant($"FOREST_DEPTHS_LIFT_CRANK bottom crank now at {crank.position.x:F2},{crank.position.y:F2},{crank.position.z:F2}"));
        }

        static void InstallDepthsLiftPatches(HarmonyLib.Harmony h)
        {
            Patch(h, typeof(GuidedMovement), "SetProgress", nameof(DepthsLiftProgress));
            Patch(h, typeof(MultiDeltaInputController), "Initialize", null, nameof(DepthsLiftInitialized));
        }

#if !FOREST_CLIENT
        static OverworldChunk depthsLiftChunk;
        static bool depthsLiftBusy;

        static bool HoldsDepthsLift(OverworldChunk chunk) =>
            DepthsLiftXZ.x >= chunk.Bounds.min.x && DepthsLiftXZ.x < chunk.Bounds.max.x &&
            DepthsLiftXZ.y >= chunk.Bounds.min.z && DepthsLiftXZ.y < chunk.Bounds.max.z;

        // Called with the Depths on: make sure the Hollow's chunk has its lift once it is loaded.
        static void EnsureDepthsLift()
        {
            if (depthsLiftBusy || sceneryWorkerMode || !NetworkSceneManager.IsServer) return;
            var chunk = LocationChunk.AllLocationChunks.OfType<OverworldChunk>().FirstOrDefault(c => c.IsFullyLoaded && HoldsDepthsLift(c));
            if (chunk == null) { depthsLiftChunk = null; return; }
            if (chunk == depthsLiftChunk) return;
            depthsLiftChunk = chunk;
            if (!states.Values.Any(s => s.Hollow != null && s.Hollow.HasShaft)) return;
            depthsLiftBusy = true;
            _ = UpdateDepthsLift(chunk, true);
        }

        // Called on chunk load: with the Depths off, take away a lift left from when they were on.
        static void DepthsLiftChunkLoaded(OverworldChunk chunk)
        {
            if (DepthsEnabled || depthsLiftBusy || !HoldsDepthsLift(chunk)) return;
            if (!chunk.Entities.Entities.Any(IsSavedDepthsLift)) return;
            depthsLiftBusy = true;
            _ = UpdateDepthsLift(chunk, false);
        }

        static bool IsSavedDepthsLift(NetworkEntity entity) =>
            entity != null && !entity.IsBeingDestroyed && entity.Prefab != null && entity.Prefab.Hash == DepthsLiftPrefab &&
            DistanceXZ(entity.transform.position, new Vector3(DepthsLiftXZ.x, 0, DepthsLiftXZ.y)) < .6f &&
            Mathf.Abs(entity.transform.position.y - HollowFloorY) < 3;

        static async Task UpdateDepthsLift(OverworldChunk chunk, bool keep)
        {
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Hold(Chunk unloading) => unloading.UnloadingGate.Add(completed.Task);
            chunk.BeganUnloading += Hold;
            try
            {
                await Task.Yield();
                if (!chunk.IsFullyLoaded) return;
                var existing = chunk.Entities.Entities.Where(IsSavedDepthsLift).ToList();
                bool changed = false;
                if (!keep || existing.Count > 1)
                    foreach (var entity in keep ? existing.Skip(1) : existing) { entity.SceneDestroy(); changed = true; }
                if (keep && existing.Count == 0)
                {
                    var lift = DepthsLift();
                    var at = new Vector3(DepthsLiftXZ.x, lift.RootY, DepthsLiftXZ.y);
                    GeneratedBiome none = null;
                    var entity = SpawnHelper.Spawn(DepthsLiftPrefab, new SpawnData(none, false, false), chunk, at, Quaternion.Euler(0, DepthsLiftYaw, 0));
                    if (entity == null || entity.Chunk != chunk) throw new InvalidOperationException("The lift could not be placed in the Hollow's chunk.");
                    PlaceDepthsLiftCrank(entity.transform);
                    changed = true;
                    MelonLogger.Msg(FormattableString.Invariant($"FOREST_DEPTHS_LIFT_SPAWNED chunk={chunk.ChunkIdentifier} root={at.x:F2},{at.y:F3},{at.z:F2}"));
                }
                else if (keep) MelonLogger.Msg($"FOREST_DEPTHS_LIFT_PRESENT chunk={chunk.ChunkIdentifier}");
                else MelonLogger.Msg($"FOREST_DEPTHS_LIFT_REMOVED chunk={chunk.ChunkIdentifier} (the Depths are off)");
                if (changed) await chunk.Save();
            }
            catch (Exception error)
            {
                MelonLogger.Error($"FOREST_DEPTHS_LIFT_FAILED chunk={chunk.ChunkIdentifier}: {error}");
            }
            finally
            {
                chunk.BeganUnloading -= Hold;
                depthsLiftBusy = false;
                completed.TrySetResult(true);
            }
        }
#endif
    }

#if FOREST_CLIENT
    // Draws the terrain just after the shaft mouth's mask while a camera is near the shaft.
    internal sealed class DepthsShaftMouth : MonoBehaviour
    {
        internal Terrain Landscape;
        internal Renderer[] Masks;
        Material ordered;
        int priorQueue;
        const int TerrainQueue = 1850;

        void OnEnable() { Camera.onPreCull += BeforeCamera; Camera.onPostRender += AfterCamera; }
        void OnDisable() { Camera.onPreCull -= BeforeCamera; Camera.onPostRender -= AfterCamera; RestoreQueue(); }
        void BeforeCamera(Camera camera)
        {
            RestoreQueue();
            bool near = false;
            foreach (var mask in Masks)
            {
                if (!mask) continue;
                mask.enabled = (camera.transform.position - mask.transform.position).sqrMagnitude < 160f * 160f;
                near |= mask.enabled;
            }
            if (!near || !Landscape || !Landscape.materialTemplate) return;
            ordered = Landscape.materialTemplate; priorQueue = ordered.renderQueue; ordered.renderQueue = TerrainQueue;
        }
        void AfterCamera(Camera camera) => RestoreQueue();
        void RestoreQueue() { if (ordered && ordered.renderQueue == TerrainQueue) ordered.renderQueue = priorQueue; ordered = null; }
        void OnDestroy() { RestoreQueue(); }
    }
#endif
}
