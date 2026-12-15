#if FOREST_CLIENT
#pragma warning disable 0169, 0414, 0649
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Caves;
using Alta.Chunks;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    // The Heartroot Well: the camp at the end of every tenth Depths floor. The floor's own way down
    // drops onto a plank landing at the top of a round well 30 m across. A redwood's taproot comes down
    // through the middle of it, the landing rests on the root's shoulder, and a plank walkway winds down
    // the wall to a camp on the well floor, lit by lamps and the Hollow's blue, green and pink gems. A
    // bridge halfway down crosses to a lookout ring round the root. The way on to the next floor goes
    // down through a cut in the camp floor and under the wall. Built the same on server and clients;
    // the floor's chunk is 30 m taller than a normal floor to hold it, and the next floor starts lower.
    public sealed partial class ForestRewriteMod
    {
        const float DepthsCampDrop = 15f;
        const float HearthRadius = 8.37f, HearthAngle = 1.45f;
        const float WellRadius = 15f, WellGrade = .16f, WellWalkWidth = 2.6f, WellStep = 2f;

        static bool IsDepthsCamp(int floorNumber) => floorNumber % 10 == 0;
        static bool IsDepthsCampId(int id) => IsDepthsId(id) && IsDepthsCamp(DepthsFloorNumber(id));

        sealed class WellPlan
        {
            internal Vector2 Exit, D, N, C, Lc;
            internal float A = 5.75f, B = 4.5f;
            internal float Top, Ceiling, Landing, Floor, Rw, StartAngle, Sweep, Length, TrenchAngle, BridgeAngle;
            internal Vector2 NextEntrance, NextDirection;
            internal Vector3 At(float angle, float radius, float y) => new Vector3(C.x + Mathf.Cos(angle) * radius, y, C.y + Mathf.Sin(angle) * radius);
                        // The first few metres drop faster, to get under the rock of the floor above.
            internal const float SteepRun = 0f, SteepGrade = .27f;
            internal float WalkY(float s) => Landing - (s < SteepRun ? SteepGrade * s : SteepGrade * SteepRun + WellGrade * (s - SteepRun));
            internal float AngleAt(float s) => StartAngle + s / Rw;
            // The taproot: flared into the roof, slimmer in the middle, spreading over the floor.
            internal float RootRadius(float y)
            {
                float t = Mathf.Clamp01((y - Floor) / (Ceiling - Floor));
                return 2.1f + 1.7f * t * t * t + 1.6f * Mathf.Pow(1 - t, 5);
            }
            internal bool OnLanding(Vector2 p, float margin)
            {
                var q = p - Lc;
                return Mathf.Abs(Vector2.Dot(q, D)) <= A - margin && Mathf.Abs(Vector2.Dot(q, N)) <= B - margin;
            }
            internal Vector2 Outward(float angle) => new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            // The cut in the camp floor: along the way out, from 7.6 m from the middle to under the wall.
            // The last floor has nothing below it, so its camp floor has no cut.
            internal bool Sealed;
            internal bool InTrench(Vector2 p, float margin)
            { if (Sealed) return false;
                var o = Outward(TrenchAngle); var q = p - C;
                float along = Vector2.Dot(q, o), across = Mathf.Abs(o.x * q.y - o.y * q.x);
                return along >= 7.6f - margin && along <= WellRadius + 1.5f + margin && across <= 2.9f + margin;
            }
        }

        static WellPlan PlanDepthsWellFor(DepthsFloor floor)
        {
            var plan = PlanDepthsWell(floor.Streamer.transform.position.y, floor.Exit, floor.ExitDirection);
            plan.Sealed = DepthsFloorNumber(floor.Id) >= DepthsFloors;
            return plan;
        }

        // The well's place follows from the floor's exit alone, so the server can start the next floor
        // as soon as the exit is known, before anything is built.
        static WellPlan PlanDepthsWell(float top, Vector2 exit, Vector2 direction)
        {
            var p = new WellPlan { Exit = exit, Top = top };
            p.D = direction.sqrMagnitude > 1e-4f ? direction.normalized : Vector2.up;
            p.N = new Vector2(-p.D.y, p.D.x);
            // The floor's way down opens behind its exit point; the landing lies under it.
            p.Lc = exit - p.D * 4.75f;
            p.C = p.Lc + p.N * 9f;
            p.Ceiling = top - 12.6f;
            p.Landing = top - 17.0f;
            p.Floor = top - 15f - DepthsCampDrop + .1f;
            p.Rw = WellRadius - 1.5f;
            float t = 9f - Mathf.Sqrt(p.Rw * p.Rw - p.A * p.A);
            var start = p.Lc + p.D * p.A + p.N * t;
            p.StartAngle = Mathf.Atan2(start.y - p.C.y, start.x - p.C.x);
            p.Length = WellPlan.SteepRun + (p.Landing - WellPlan.SteepGrade * WellPlan.SteepRun - p.Floor) / WellGrade;
            p.Sweep = p.Length / p.Rw;
            p.TrenchAngle = p.StartAngle + p.Sweep + Mathf.PI;
            var o = p.Outward(p.TrenchAngle);
            p.NextEntrance = p.C + o * (WellRadius + .5f);
            p.NextDirection = o;
            p.BridgeAngle = p.StartAngle + p.Sweep * .5f;
            return p;
        }

        // A camp floor's chunk reaches 30 m further down than a normal floor's.
        static void DepthsCampBounds(CaveLayerStreamer __instance)
        {
            if (!OurDepths(__instance) || !IsDepthsCampId(__instance.LayerIdentifier)) return;
            var extents = Get<Vector3>(__instance, "chunkBoundsExtents");
            var size = extents * 2; size.y += DepthsCampDrop;
            var top = __instance.transform.position;
            __instance.Chunk.Bounds = new Bounds(new Vector3(top.x, top.y - size.y * .5f, top.z), size);
        }

        static void InstallDepthsWellPatches(HarmonyLib.Harmony h)
        {
            Patch(h, typeof(CaveLayerStreamer), "InitializeCaveLayer", null, nameof(DepthsCampBounds));
            Patch(h, typeof(CaveLayerStreamer), "RecenterBounds", null, nameof(DepthsCampBounds));
        }

        static Material wellRock;
#if FOREST_CLIENT
        static Material wellRootBark;
        // A missing cosmetic asset must never remove the landing or its colliders.
        static void WellVisual(int floor, string part, Action add)
        {
            try { add(); }
            catch (Exception e) { MelonLogger.Warning($"FOREST_DEPTHS_WELL_VISUAL_MISSING floor={floor} part={part}: {e.Message}"); }
        }
#endif

        static void BuildDepthsWell(DepthsFloor floor, GenerationBase generator)
        {
            // The streamer owns layerEntity on the server only. The active generator
            // owns the terrain and the lifetime of this well on both peers.
            if (floor.Well != null && floor.Well.parent == generator.transform) return;
            ReleaseDepthsWell(floor);
            var plan = PlanDepthsWellFor(floor);
            int layer = generator.GetComponentsInChildren<Collider>(true).FirstOrDefault(c => !c.isTrigger)?.gameObject.layer ?? 0;
            floor.WellMeshes = new List<Mesh>();
            try
            {
                BuildWell(generator.transform, generator.transform, plan, layer, floor.WellMeshes, DepthsFloorNumber(floor.Id));
                floor.Well = generator.transform.Find("Heartroot Well");
                if (!floor.Well || !floor.Well.Find("Well landing walk") || !floor.Well.Find("Well walkway walk"))
                    throw new InvalidOperationException("Incomplete Heartroot Well on floor " + DepthsFloorNumber(floor.Id));
            }
            catch
            {
                floor.Well = generator.transform.Find("Heartroot Well");
                ReleaseDepthsWell(floor);
                throw;
            }
        }

        // Lab: the well on its own, without its floor (the lab's game client has no cave floors).
        // Returns points to photograph from: camp centre, landing, lookout, way on, walkway, roof.
        internal static Vector3[] PreviewDepthsWell(float top, float exitX, float exitZ, float directionX, float directionZ, int floorNumber = 0)
        {
            var plan = PlanDepthsWell(top, new Vector2(exitX, exitZ), new Vector2(directionX, directionZ));
            var owner = new GameObject("Heartroot Well preview").transform;
            BuildWell(owner, null, plan, 0, new List<Mesh>(), floorNumber);
            float sb = plan.Length * .5f, yb = plan.WalkY(sb), ab = plan.AngleAt(sb);
            return new[]
            {
                new Vector3(plan.C.x, plan.Floor, plan.C.y), new Vector3(plan.Lc.x, plan.Landing, plan.Lc.y),
                plan.At(ab, plan.RootRadius(yb) + 1.2f, yb), plan.At(plan.TrenchAngle, 8f, plan.Floor),
                plan.At(plan.AngleAt(plan.Length * .3f), plan.Rw - .6f, plan.WalkY(plan.Length * .3f)), new Vector3(plan.C.x, plan.Ceiling, plan.C.y),
                plan.At(plan.StartAngle, plan.Rw, plan.Landing), new Vector3(plan.Exit.x, plan.Top - 15f, plan.Exit.y),
            };
        }

        // The well's rock was drawn with a copy of the cave textures that came out as a blur next to the
        // real cave. Draw it with the floor's own cave rock instead, so the well matches the floor it is in.
        static void UseGameCaveRock(Transform group, Transform generator, int floorNumber)
        {
            Material cave = null;
            if (generator)
                foreach (var display in generator.GetComponentsInChildren<MarchingCubesChunkDisplay>(true))
                {
                    var renderer = display.GetComponent<MeshRenderer>();
                    var material = renderer ? renderer.sharedMaterial : null;
                    if (material && material.shader && material.shader.name.Contains("Caves")) { cave = material; break; }
                }
            int swapped = 0;
            if (cave)
                foreach (var renderer in group.GetComponentsInChildren<MeshRenderer>(true))
                    if (renderer.sharedMaterial == wellRock) { renderer.sharedMaterial = cave; swapped++; }
            MelonLogger.Msg($"FOREST_DEPTHS_WELL_ROCK floor={floorNumber} gameRock={(bool)cave} swapped={swapped}");
        }

        static void BuildWell(Transform owner, Transform rock, WellPlan plan, int layer, List<Mesh> meshes, int floorNumber)
        {
            var hollow = HollowPrefab().transform;
            if (wellRock == null)
                wellRock = hollow.Find("Market cavern/Plaza and building ground")?.GetComponent<MeshRenderer>()?.sharedMaterial ?? throw new InvalidOperationException("Missing the Hollow rock.");
            var group = new GameObject("Heartroot Well").transform;
            group.SetParent(owner, false);
            group.position = Vector3.zero; group.rotation = Quaternion.identity;
            var origin = new Vector3(plan.C.x, plan.Floor, plan.C.y);
            Vector3 L(Vector3 world) => world - origin;

            // Cave props from the floor above (giant crystals, rocks, timber) that reach down into the well or hang
            // low over its landing are put away. They are pooled pieces: the game switches them back on when it
            // next uses them, on another floor.
            int propsCleared = 0;
            if (rock != null)
            {
                Physics.SyncTransforms();
                var found = new HashSet<Collider>();
                float y0 = plan.Floor + .3f, y1 = plan.Top - 15.3f, reach = WellRadius - .3f;
                foreach (var c in Physics.OverlapBox(new Vector3(plan.C.x, (y0 + y1) * .5f, plan.C.y), new Vector3(reach, (y1 - y0) * .5f, reach), Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
                {
                    var b = c.bounds; var near = b.ClosestPoint(new Vector3(plan.C.x, Mathf.Clamp(b.center.y, y0, y1), plan.C.y));
                    if (new Vector2(near.x - plan.C.x, near.z - plan.C.y).magnitude <= reach) found.Add(c);
                }
                foreach (var c in Physics.OverlapBox(new Vector3(plan.Lc.x, plan.Landing + 1.05f, plan.Lc.y), new Vector3(plan.B, .85f, plan.A),
                    Quaternion.LookRotation(new Vector3(plan.D.x, 0, plan.D.y), Vector3.up), ~0, QueryTriggerInteraction.Ignore)) found.Add(c);
                foreach (var piece in found.Select(c => c.GetComponentInParent<Alta.Static.StaticEnvironmentPieceInstance>()).Where(p => p != null).Distinct().ToList())
                    if (piece.gameObject.activeSelf) { piece.gameObject.SetActive(false); propsCleared++; }
            }

            GameObject Solid(string name, Mesh mesh, Material material, bool collide)
            {
                meshes.Add(mesh);
                var go = new GameObject(name); go.layer = layer; go.transform.SetParent(group, false); go.transform.position = origin;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material; renderer.shadowCastingMode = ShadowCastingMode.TwoSided;
#if !FOREST_CLIENT
                renderer.enabled = false;
#endif
                if (collide) go.AddComponent<MeshCollider>().sharedMesh = mesh;
                return go;
            }
            Mesh Build(string name, List<Vector3> v, List<int> t, List<Vector2> uv, Color tint)
            {
                var mesh = new Mesh { name = name };
                if (v.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(v); mesh.SetTriangles(t, 0);
                mesh.SetUVs(0, uv);
                mesh.SetColors(v.Select(_ => tint).ToList());
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                if (tint == DepthsRockTint) BlendDepthsRock(mesh);
                return mesh;
            }
            // Quads on a grid of shared points, each turned to face 'facing'.
            void Face(List<Vector3> v, List<int> t, int a, int b, int c, int d, Vector3 facing)
            {
                if (Vector3.Dot(Vector3.Cross(v[b] - v[a], v[c] - v[a]), facing) > 0) t.AddRange(new[] { a, b, c, a, c, d });
                else t.AddRange(new[] { a, c, b, a, d, c });
            }

            // 1. Which squares under the floor's way down are open: the way in, and any gap that must be closed.
            var gen = rock;
            bool OpenAt(float x, float z) => gen == null ? PreviewOpen(new Vector2(x, z)) : !Physics.RaycastAll(new Vector3(x, plan.Top + 1, z), Vector3.down, 17f, ~0, QueryTriggerInteraction.Ignore)
                .Any(h => h.collider.transform.IsChildOf(gen) && !h.collider.transform.IsChildOf(group) && h.normal.y > .3f);
            // A hole is a square with no floor but with the cave's roof above it; a square with neither is solid rock
            // and gets the well's roof like any other.
            bool RoofAt(float x, float z) => Physics.RaycastAll(new Vector3(x, plan.Top - 15.5f, z), Vector3.up, 16.4f, ~0, QueryTriggerInteraction.Ignore)
                .Any(h => h.collider.transform.IsChildOf(gen) && !h.collider.transform.IsChildOf(group) && h.normal.y < -.3f);
            bool HoleAt(float x, float z) => gen == null ? PreviewOpen(new Vector2(x, z)) : OpenAt(x, z) && RoofAt(x, z);
            bool PreviewOpen(Vector2 p) { var q = p - plan.Lc; float u = Vector2.Dot(q, plan.D), v = Vector2.Dot(q, plan.N); return u > -plan.A + 1 && u < plan.A - .5f && Mathf.Abs(v) <= 3; }
            var open = new HashSet<Vector2Int>();
            var queue = new Queue<Vector2Int>();
            for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++) queue.Enqueue(new Vector2Int(dx, dz));
            var seen = new HashSet<Vector2Int>();
            while (queue.Count > 0)
            {
                var cell = queue.Dequeue();
                if (!seen.Add(cell) || cell.sqrMagnitude > 16 * 16) continue;
                if (!HoleAt(plan.Exit.x + cell.x, plan.Exit.y + cell.y)) continue;
                open.Add(cell);
                for (int nx = -1; nx <= 1; nx++) for (int nz = -1; nz <= 1; nz++) if (nx != 0 || nz != 0) queue.Enqueue(cell + new Vector2Int(nx, nz));
            }
            Vector2 CellCentre(Vector2Int c) => plan.Exit + new Vector2(c.x, c.y);
            for (int dx = -20; dx <= 20; dx++)
                for (int dz = -20; dz <= 20; dz++)
                {
                    var cell = new Vector2Int(dx, dz);
                    if (open.Contains(cell) || (CellCentre(cell) - plan.C).magnitude > WellRadius + 1.5f) continue;
                    if (HoleAt(plan.Exit.x + dx, plan.Exit.y + dz)) open.Add(cell);
                }
            // Any other hole in the floor near its way down is closed too. A hole is a square with no floor
            // but with the cave's roof above it; a square with neither is solid rock.
            bool AirAt(float x, float z) => gen != null && Physics.RaycastAll(new Vector3(x, plan.Top - 15.5f, z), Vector3.up, 16.4f, ~0, QueryTriggerInteraction.Ignore)
                .Any(h => h.collider.transform.IsChildOf(gen) && !h.collider.transform.IsChildOf(group) && h.normal.y < -.3f);
            int strayHoles = 0;
            for (int dx = -20; dx <= 20; dx++)
                for (int dz = -20; dz <= 20; dz++)
                {
                    var cell = new Vector2Int(dx, dz);
                    if (open.Contains(cell)) continue;
                    float x = plan.Exit.x + dx, z = plan.Exit.y + dz;
                    if (OpenAt(x, z) && AirAt(x, z)) { open.Add(cell); strayHoles++; }
                }
            var way = open.Where(c => plan.OnLanding(CellCentre(c), .3f)).ToList();
            var plugs = open.Where(c => !way.Contains(c)).ToList();

            // 2. Plugs: rock closing any part of the floor's opening that is not over the landing.
            if (plugs.Count > 0)
            {
                var v = new List<Vector3>(); var t = new List<int>();
                float y = plan.Top - 15f + .03f;
                foreach (var c in plugs)
                {
                    var m = CellCentre(c); int i = v.Count;
                    v.Add(L(new Vector3(m.x - .55f, y, m.y - .55f))); v.Add(L(new Vector3(m.x + .55f, y, m.y - .55f)));
                    v.Add(L(new Vector3(m.x + .55f, y, m.y + .55f))); v.Add(L(new Vector3(m.x - .55f, y, m.y + .55f)));
                    Face(v, t, i, i + 1, i + 2, i + 3, Vector3.up);
                    var box = new GameObject("Well plug"); box.layer = layer; box.transform.SetParent(group, false);
                    var col = box.AddComponent<BoxCollider>(); col.center = new Vector3(m.x, y - .05f, m.y); col.size = new Vector3(1.1f, .1f, 1.1f);
                }
                Solid("Well plugs", Build("Heartroot well plugs", v, t, v.Select(p => new Vector2(p.x, p.z) * .25f).ToList(), DepthsRockTint), wellRock, false);
            }

            // 3. The roof: rock just under the floor above, open over the way in.
            {
                var v = new List<Vector3>(); var t = new List<int>(); var index = new Dictionary<Vector2Int, int>();
                int n = Mathf.CeilToInt(WellRadius + 2);
                var cx = Mathf.RoundToInt(plan.C.x - plan.Exit.x); var cz = Mathf.RoundToInt(plan.C.y - plan.Exit.y);
                int Point(int x, int z)
                {
                    var key = new Vector2Int(x, z);
                    if (index.TryGetValue(key, out int i)) return i;
                    var w = new Vector3(plan.Exit.x + x - .5f, plan.Ceiling, plan.Exit.y + z - .5f);
                    w.y += ShaftRelief(w) * .8f;
                    index[key] = v.Count; v.Add(L(w)); return v.Count - 1;
                }
                for (int x = cx - n; x <= cx + n; x++)
                    for (int z = cz - n; z <= cz + n; z++)
                    {
                        var cell = new Vector2Int(x, z); var m = CellCentre(cell);
                        if ((m - plan.C).magnitude > WellRadius + 1.2f || way.Contains(cell)) continue;
                        Face(v, t, Point(x, z), Point(x + 1, z), Point(x + 1, z + 1), Point(x, z + 1), Vector3.down);
                    }
                Solid("Well roof", Build("Heartroot well roof", v, t, v.Select(p => new Vector2(p.x, p.z) * .25f).ToList(), DepthsRockTint), wellRock, false);
            }

            // 4. The wall: a rough round face from the camp floor to the roof.
            {
                var v = new List<Vector3>(); var t = new List<int>(); var uv = new List<Vector2>();
                int cols = Mathf.CeilToInt(2 * Mathf.PI * WellRadius / .5f), rows = Mathf.CeilToInt((plan.Ceiling - plan.Floor + .8f) / .5f);
                for (int r = 0; r <= rows; r++)
                    for (int k = 0; k <= cols; k++)
                    {
                        float a = k * 2 * Mathf.PI / cols, y = plan.Floor - .3f + r * (plan.Ceiling - plan.Floor + .8f) / rows;
                        var w = plan.At(a, WellRadius, y);
                        var o = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                        w += o * ShaftRelief(plan.At(k == cols ? 0 : a, WellRadius, y)) * 1.4f;
                        v.Add(L(w)); uv.Add(new Vector2(a * WellRadius, y) * .25f);
                    }
                for (int r = 0; r < rows; r++)
                    for (int k = 0; k < cols; k++)
                    {
                        int i0 = r * (cols + 1) + k, i1 = i0 + 1, i2 = i0 + cols + 2, i3 = i0 + cols + 1;
                        float a = (k + .5f) * 2 * Mathf.PI / cols;
                        Face(v, t, i0, i1, i2, i3, -new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)));
                    }
                Solid("Well wall", Build("Heartroot well wall", v, t, uv, DepthsRockTint), wellRock, true);
            }

            // 5. The camp floor, with the cut down to the next floor.
            {
                // A grid lined up with the cut, so its edges are straight.
                var v = new List<Vector3>(); var t = new List<int>(); var index = new Dictionary<Vector2Int, int>();
                var ao = plan.Outward(plan.TrenchAngle); var aside = new Vector2(-ao.y, ao.x);
                const float cell = 2.9f / 6; float offU = 7.6f - Mathf.Round(7.6f / cell) * cell; int n = Mathf.CeilToInt((WellRadius + 1.5f) / cell) + 1;
                // A level patch under the three ATT benches, logs and fixtures. Fade
                // into the surrounding relief on both the server and the client.
                var hearthCentre = plan.C + plan.Outward(plan.TrenchAngle + HearthAngle) * HearthRadius;
                var benchCentre = plan.C + plan.Outward(plan.TrenchAngle - 1.65f) * 10.25f;
                Vector2 GridAt(float x, float z) => plan.C + ao * (x * cell + offU) + aside * (z * cell);
                int Point(int x, int z)
                {
                    var key = new Vector2Int(x, z);
                    if (index.TryGetValue(key, out int i)) return i;
                    var g = GridAt(x, z); var w = new Vector3(g.x, plan.Floor, g.y);
                    bool edge = plan.InTrench(g, .05f);
                    if (!edge)
                    {
                        float fade = Mathf.Clamp01(Mathf.Min(Vector2.Distance(g,hearthCentre) - 3.15f,
                            Vector2.Distance(g,benchCentre) - 2f) * .67f);
                        w.y += fade * (Mathf.PerlinNoise(w.x * .3f + 7, w.z * .3f + 3) - .5f) * .12f;
                    }
                    index[key] = v.Count; v.Add(L(w)); return v.Count - 1;
                }
                for (int x = -n; x < n; x++)
                    for (int z = -n; z < n; z++)
                    {
                        var m = GridAt(x + .5f, z + .5f);
                        if ((m - plan.C).magnitude > WellRadius + 1.2f || plan.InTrench(m, 0)) continue;
                        Face(v, t, Point(x, z), Point(x + 1, z), Point(x + 1, z + 1), Point(x, z + 1), Vector3.up);
                    }
                Solid("Well floor", Build("Heartroot well floor", v, t, v.Select(p => new Vector2(p.x, p.z) * .25f).ToList(), DepthsRockTint), wellRock, true);

                // Rock lips down the cut's sides and back end, so the floor is not a thin sheet over the next floor.
                var sv = new List<Vector3>(); var st = new List<int>(); var suv = new List<Vector2>();
                void Lip(Vector2 from, Vector2 to, Vector2 facing, float depth)
                {
                    int steps = Mathf.Max(1, Mathf.CeilToInt((to - from).magnitude / .5f)), b0 = sv.Count;
                    for (int k = 0; k <= steps; k++)
                    {
                        var p = Vector2.Lerp(from, to, k / (float)steps);
                        float lump = (Mathf.PerlinNoise(p.x * .7f, p.y * .7f) - .5f) * .3f;
                        var q = p - facing * (.15f + lump);
                        sv.Add(L(new Vector3(p.x, plan.Floor, p.y))); suv.Add(new Vector2(k * .5f, 0) * .25f);
                        sv.Add(L(new Vector3(q.x, plan.Floor - depth, q.y))); suv.Add(new Vector2(k * .5f, depth) * .25f);
                    }
                    for (int k = 0; k < steps; k++)
                        Face(sv, st, b0 + 2 * k, b0 + 2 * k + 2, b0 + 2 * k + 3, b0 + 2 * k + 1, new Vector3(facing.x, 0, facing.y));
                }
                float u0 = 7.6f, u1 = WellRadius + 1.5f, half = 2.9f;
                Lip(plan.C + ao * u0 + aside * half, plan.C + ao * u1 + aside * half, -aside, 3.5f);
                Lip(plan.C + ao * u0 - aside * half, plan.C + ao * u1 - aside * half, aside, 3.5f);
                Lip(plan.C + ao * u0 - aside * half, plan.C + ao * u0 + aside * half, ao, 1.6f);
                Solid("Way on lips", Build("Heartroot way on lips", sv, st, suv, DepthsRockTint), wellRock, true);

                // The next floor's way in is open to the sky where it passes under the wall: roof it over.
                var o = plan.Outward(plan.TrenchAngle); var side = new Vector2(-o.y, o.x);
                var cv = new List<Vector3>(); var ct = new List<int>();
                Vector3 Cap(float along, float across) { var p = plan.C + o * along + side * across; return L(new Vector3(p.x, plan.Floor - .05f, p.y)); }
                cv.Add(Cap(WellRadius - .4f, -3.7f)); cv.Add(Cap(WellRadius + 9f, -3.7f)); cv.Add(Cap(WellRadius + 9f, 3.7f)); cv.Add(Cap(WellRadius - .4f, 3.7f));
                Face(cv, ct, 0, 1, 2, 3, Vector3.down);
                Solid("Way on roof", Build("Heartroot way on roof", cv, ct, cv.Select(p => new Vector2(p.x, p.z) * .25f).ToList(), DepthsRockTint), wellRock, false);
                var capBox = new GameObject("Way on roof solid"); capBox.layer = layer; capBox.transform.SetParent(group, false);
                var capCentre = plan.C + o * (WellRadius + 4.3f);
                capBox.transform.position = new Vector3(capCentre.x, plan.Floor + .15f, capCentre.y);
                capBox.transform.rotation = Quaternion.LookRotation(new Vector3(o.x, 0, o.y), Vector3.up);
                var capCol = capBox.AddComponent<BoxCollider>(); capCol.size = new Vector3(7.4f, .4f, 9.4f);
            }

            // 6. The heartroot: a twisted, lumpy column with buttresses into the roof and the floor.
            {
                var v = new List<Vector3>(); var t = new List<int>(); var uv = new List<Vector2>();
                const int sides = 24;
                float y0 = plan.Floor - .3f, y1 = plan.Ceiling + 1f; int rings = Mathf.CeilToInt((y1 - y0) / .6f);
                for (int r = 0; r <= rings; r++)
                {
                    float y = y0 + r * (y1 - y0) / rings, k = Mathf.Clamp01((y - plan.Floor) / (plan.Ceiling - plan.Floor));
                    for (int s = 0; s <= sides; s++)
                    {
                        float a = s * 2 * Mathf.PI / sides, twist = a + y * .07f;
                        float radius = plan.RootRadius(y)
                            + 1.5f * Mathf.Pow(Mathf.Max(0, Mathf.Cos(6 * twist)), 3) * Mathf.Pow(1 - k, 4)
                            + 1.3f * Mathf.Pow(Mathf.Max(0, Mathf.Cos(5 * twist + 1)), 3) * Mathf.Pow(k, 4)
                            + .45f * (Mathf.PerlinNoise(Mathf.Cos(twist) * 1.3f + y * .05f, Mathf.Sin(twist) * 1.3f + y * .21f) - .5f);
                        v.Add(L(plan.At(a, radius, y))); uv.Add(new Vector2(y * .3f, s / (float)sides * 4f));
                    }
                }
                for (int r = 0; r < rings; r++)
                    for (int s = 0; s < sides; s++)
                    {
                        int i0 = r * (sides + 1) + s, i1 = i0 + 1, i2 = i0 + sides + 2, i3 = i0 + sides + 1;
                        float a = (s + .5f) * 2 * Mathf.PI / sides;
                        Face(v, t, i0, i1, i2, i3, new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)));
                    }
                var bark = wellRock;
#if FOREST_CLIENT
                // The stock cave roots' own bark, its grain running up the root.
                if (wellRootBark == null)
                    WellVisual(floorNumber, "bark", () => wellRootBark = Alta.Static.StaticEnvironmentPiece.Load(159u)?.Prefab?
                        .GetComponentsInChildren<MeshRenderer>(true).Select(m => m.sharedMaterial).FirstOrDefault(m => m != null));
                if (wellRootBark != null) bark = wellRootBark;
#endif
                Solid("Heartroot", Build("Heartroot", v, t, uv, bark == wellRock ? new Color(.25f, .17f, .1f, .6f) : Color.white), bark, true);
            }

            // 7. Timber: the landing, the walkway, its rail and brackets, the bridge and the lookout ring.
            int pieces = 0, posts = 0;
            WatchtowerParts parts = null;
            try { parts = LoadWatchtowerParts(); }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_WELL_TIMBER_MISSING " + e.Message); }
            // Keep a solid deck and rails even if the stock timber kit is missing.
            {
                GameObject Place(GameObject source, Vector3 at, Quaternion rotation, Vector3 scale, string name, bool beam = false)
                {
                    GameObject go;
                    if (source != null) go = Object.Instantiate(source, group, false);
                    else
                    {
                        go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        go.transform.SetParent(group, false);
                        go.GetComponent<MeshRenderer>().sharedMaterial = wellRock;
                        scale = Vector3.Scale(scale, beam ? new Vector3(2.35f, .1f, .1f) : new Vector3(2, .18f, 2));
                    }
                    go.name = name; go.transform.position = at; go.transform.rotation = rotation; go.transform.localScale = scale;
                    go.SetActive(true); pieces++;
                    foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.gameObject.layer = layer;
                    return go;
                }
                void Pole(Vector3 a, Vector3 b, string name, float thickness = 1)
                {
                    var d = b - a;
                    if (d.sqrMagnitude < .01f) return;
                    Place(parts?.Beam, (a + b) * .5f, Quaternion.FromToRotation(Vector3.right, d.normalized), new Vector3(d.magnitude / 2.35f, thickness, thickness), name, true);
                }
                // One plank square, measured once.
                var probe = Place(parts?.Floor, Vector3.zero, Quaternion.identity, Vector3.one, "probe");
                Physics.SyncTransforms();
                var solid = probe.GetComponentsInChildren<Collider>(true).Where(k => !k.isTrigger).ToArray();
                Bounds piece;
                if (solid.Length > 0) { piece = solid[0].bounds; foreach (var k in solid) piece.Encapsulate(k.bounds); } else piece = WoodBounds(probe);
                Object.DestroyImmediate(probe); pieces--;
                // A plank deck between two points (its top surface on the line), 'width' wide.
                int decks = 0;
                void Deck(Vector3 a, Vector3 b, float width, string name, float sideShift = 0, float close = 0)
                {
                    var along = b - a; float length = along.magnitude;
                    var turn = Quaternion.LookRotation(along / length, Vector3.up);
                    // The planks reach the wall side (sideShift) and run past each end (close) so angled neighbours leave no wedge gaps;
                    // every other deck sits a hair higher so the overlaps do not flicker.
                    var scale = new Vector3((width + Mathf.Abs(sideShift) * 2) / Mathf.Max(.1f, piece.size.x), 1, (length + .12f + close * 2) / Mathf.Max(.1f, piece.size.z));
                    var mid = (a + b) * .5f;
                    Place(parts?.Floor, mid + turn * new Vector3(sideShift, close > 0 ? (decks++ % 2) * .012f : 0, 0) - turn * new Vector3(piece.center.x * scale.x, piece.max.y, piece.center.z * scale.z), turn, scale, name);
                    var walk = new GameObject(name + " walk"); walk.layer = layer; walk.transform.SetParent(group, false);
                    walk.transform.position = mid + turn * new Vector3(sideShift, 0, 0); walk.transform.rotation = turn;
                    var box = walk.AddComponent<BoxCollider>(); box.center = new Vector3(0, -.15f, 0); box.size = new Vector3(width + Mathf.Abs(sideShift) * 2, .3f, length + .15f);
                }
                void Rail(Vector3 a, Vector3 b, string name)
                {
                    Pole(a + Vector3.up * .5f, b + Vector3.up * .5f, name);
                    Pole(a + Vector3.up * 1.0f, b + Vector3.up * 1.0f, name);
                }
                void Post(Vector3 p) { Pole(p + Vector3.down * .3f, p + Vector3.up * 1.12f, "Well rail post"); posts++; }

                // Landing: plank squares over the whole rectangle, its top level with the landing.
                var d3 = new Vector3(plan.D.x, 0, plan.D.y); var n3 = new Vector3(plan.N.x, 0, plan.N.y);
                var lc = new Vector3(plan.Lc.x, plan.Landing, plan.Lc.y);
                const int nu = 6, nv = 5;
                for (int i = 0; i < nu; i++)
                    for (int j = 0; j < nv; j++)
                    {
                        float u0 = -plan.A + 2 * plan.A * i / nu, u1 = -plan.A + 2 * plan.A * (i + 1) / nu, v = -plan.B + 2 * plan.B * (j + .5f) / nv;
                        Deck(lc + d3 * u0 + n3 * v, lc + d3 * u1 + n3 * v, 2 * plan.B / nv + .05f, "Well landing");
                    }
                // Landing rail: the root side and the exit end; the far end is open where the walkway leaves.
                var corners = new[] { lc + d3 * plan.A + n3 * plan.B, lc - d3 * plan.A + n3 * plan.B, lc + d3 * plan.A - n3 * plan.B };
                float walkSide = 9f - Mathf.Sqrt(plan.Rw * plan.Rw - plan.A * plan.A) + 1.6f;
                var farWall = lc - d3 * plan.A - n3 * plan.B;
                var runs = new List<(Vector3, Vector3)> { (corners[1], corners[0]), (lc + d3 * plan.A + n3 * walkSide, corners[0]), (corners[1], farWall) };
                foreach (var (a, b) in runs)
                {
                    int bays = Mathf.Max(1, Mathf.CeilToInt((b - a).magnitude / 2.4f));
                    for (int i = 0; i <= bays; i++) Post(Vector3.Lerp(a, b, i / (float)bays));
                    Rail(a, b, "Well landing rail");
                }
                // The landing rests on the root's shoulder: three struts from its root-side edge.
                for (int i = -1; i <= 1; i++)
                {
                    var edge = lc + n3 * (plan.B - .3f) + d3 * (i * plan.A * .7f);
                    var toRoot = new Vector3(plan.C.x - edge.x, 0, plan.C.y - edge.z);
                    float rootY = edge.y - 3.5f, reach = toRoot.magnitude - plan.RootRadius(rootY) + .3f;
                    Pole(edge + Vector3.down * .25f, edge + toRoot.normalized * reach + Vector3.down * 3.5f, "Landing strut", 1.4f);
                }

                // Walkway: 2 m sloping decks round the wall, a rail on the open side, brackets into the wall.
                int count = Mathf.CeilToInt(plan.Length / WellStep); float step = plan.Length / count;
                float bridgeHalf = 1.6f / plan.Rw;
                Vector3 previousPost = default; bool hasPrevious = false;
                for (int i = 0; i < count; i++)
                {
                    float s0 = i * step, s1 = (i + 1) * step, a0 = plan.AngleAt(s0), a1 = plan.AngleAt(s1);
                    Deck(plan.At(a0, plan.Rw, plan.WalkY(s0)), plan.At(a1, plan.Rw, plan.WalkY(s1)), WellWalkWidth, "Well walkway", .3f, (WellWalkWidth * .5f + .6f) * Mathf.Tan(Mathf.Abs(a1 - a0) * .5f));
                    var post = plan.At(a0, plan.Rw - WellWalkWidth * .5f + .12f, plan.WalkY(s0));
                    bool atBridge = Mathf.Abs(Mathf.DeltaAngle(a0 * Mathf.Rad2Deg, plan.BridgeAngle * Mathf.Rad2Deg)) * Mathf.Deg2Rad < bridgeHalf && Mathf.Abs(s0 - plan.Length * .5f) < 4;
                    if (!atBridge && i > 0) { Post(post); if (hasPrevious) Rail(previousPost, post, "Well walkway rail"); previousPost = post; hasPrevious = true; }
                    else hasPrevious = false;
                    if (i % 2 == 0)
                        Pole(plan.At(a0, plan.Rw - 1.1f, plan.WalkY(s0) - .22f), plan.At(a0, WellRadius + .1f, plan.WalkY(s0) - 2.1f), "Walkway bracket");
                }

                // Halfway down: a bridge to a lookout ring round the root.
                float sb = plan.Length * .5f, yb = plan.WalkY(sb), ab = plan.AngleAt(sb), rr = plan.RootRadius(yb);
                Deck(plan.At(ab, plan.Rw - WellWalkWidth * .5f + .2f, yb), plan.At(ab, rr + 1.9f, yb), 2.2f, "Lookout bridge");
                var dir = plan.Outward(ab); var side3 = new Vector3(-dir.y, 0, dir.x);
                foreach (float sgn in new[] { -1f, 1f })
                {
                    var a = plan.At(ab, plan.Rw - WellWalkWidth * .5f + .2f, yb) + side3 * 1.05f * sgn;
                    var b = plan.At(ab, rr + 2.2f, yb) + side3 * 1.05f * sgn;
                    Post(a); Post(b); Rail(a, b, "Lookout bridge rail");
                }
                const int ring = 20;
                Vector3? firstRing = null, lastRing = null;
                for (int k = 0; k < ring; k++)
                {
                    float a0 = ab + Mathf.PI * 2 * k / ring, a1 = ab + Mathf.PI * 2 * (k + 1) / ring;
                    Deck(plan.At(a0, rr + 1.2f, yb), plan.At(a1, rr + 1.2f, yb), 2.1f, "Lookout ring", 0, 1.05f * Mathf.Tan(Mathf.PI / ring));
                    if (k < 2 || k % 2 != 0) continue;
                    var p = plan.At(a0, rr + 2.15f, yb); Post(p);
                    if (lastRing.HasValue) Rail(lastRing.Value, p, "Lookout ring rail");
                    if (!firstRing.HasValue) firstRing = p;
                    lastRing = p;
                }
                for (int k = 0; k < 4; k++)
                {
                    float a = ab + Mathf.PI * 2 * (k + .5f) / 4;
                    Pole(plan.At(a, rr + 2.0f, yb - .2f), plan.At(a, plan.RootRadius(yb - 3) + .2f, yb - 3f), "Lookout strut", 1.3f);
                }
            }

            // 8. Lamps: on the landing, the lookout and round the camp.
            int lamps = 0;
            var lampTemplate = hollow.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Hollow lamp post");
            if (lampTemplate != null)
            {
                void Lamp(Vector3 at, float yaw)
                {
                    var post = Object.Instantiate(lampTemplate, at, Quaternion.Euler(0, yaw, 0), group);
                    post.name = "Well lamp";
                    foreach (var col in post.GetComponentsInChildren<Collider>(true)) col.gameObject.layer = layer;
#if FOREST_CLIENT
                    WellVisual(floorNumber, "lantern", () => LightHollowLanterns(post));
#else
                    foreach (var light in post.GetComponentsInChildren<Light>(true)) light.enabled = false;
                    foreach (var renderer in post.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
#endif
                    lamps++;
                }
                var landingLamp = new Vector3(plan.Lc.x, plan.Landing, plan.Lc.y) - new Vector3(plan.N.x, 0, plan.N.y) * (plan.B - .7f) - new Vector3(plan.D.x, 0, plan.D.y) * (plan.A - .8f);
                Lamp(landingLamp, 0);
                float yb = plan.WalkY(plan.Length * .5f), ab = plan.AngleAt(plan.Length * .5f);
                Lamp(plan.At(ab + Mathf.PI, plan.RootRadius(yb) + 1.6f, yb), 0);
                Lamp(plan.At(plan.TrenchAngle + .55f, 10.5f, plan.Floor), 0);
                Lamp(plan.At(plan.TrenchAngle - .55f, 10.5f, plan.Floor), 0);
                Lamp(plan.At(plan.TrenchAngle + Mathf.PI * .95f, 8.5f, plan.Floor), 0);
            }

#if FOREST_CLIENT
            WellVisual(floorNumber, "gems and roots", DecorateWell);
            void DecorateWell()
            {
                // 9. Gems in the Hollow's colours: on the wall between the walkway's turns, hanging from the
                //    roof round the root, and growing from the camp floor (more of them the deeper you go).
                int gems = 0;
                GameObject[] Templates(string prefix) => hollow.GetComponentsInChildren<Transform>(true).Where(x => x.name.StartsWith(prefix, StringComparison.Ordinal) && x.GetComponentInChildren<Renderer>(true)).Select(x => x.gameObject).ToArray();
                var wall = group.Find("Well wall")?.GetComponent<MeshCollider>();
                var tunnel = Templates("Tunnel crystal "); var ceiling = Templates("Ceiling crystal "); var floorGems = Templates("Floor crystal ");
                void Gem(GameObject[] from, int k, Vector3 at, Quaternion rotation, float scale, Vector3 normal)
                {
                    if (from.Length == 0) return;
                    var gem = Object.Instantiate(from[k % from.Length], group, false);
                    gem.name = "Well gem " + (++gems);
                    gem.transform.position = at; gem.transform.rotation = rotation; gem.transform.localScale *= scale;
                    // Native clusters include independent, differently sized Shards.
                    // Each crystal is authored along local Z with a point below the
                    // pivot. Seat the full-width section in the surface, not the tip.
                    foreach (var part in gem.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (!part.sharedMesh || !part.sharedMesh.name.StartsWith("crystal_01",StringComparison.Ordinal)) continue;
                        var t = part.transform;
                        // Side shards are offset from the cluster's centre. A single
                        // tangent plane misses dips in the actual generated wall.
                        // Sample the well mesh only, never the rail or nearby props.
                        if (from == tunnel && wall && wall.Raycast(new Ray(t.position+normal*2.5f,-normal),out var contact,5f))
                        {
                            var direction = (t.forward*.71f + contact.normal*.29f).normalized;
                            t.rotation = Quaternion.FromToRotation(t.forward,direction) * t.rotation;
                            t.position = contact.point - t.TransformVector(Vector3.forward)*.105f;
                            continue;
                        }
                        float bury = .08f + .095f*t.TransformVector(Vector3.forward).magnitude;
                        t.position -= normal * (Vector3.Dot(t.position - at, normal) + bury);
                    }
                    foreach (var c in gem.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
                }
                for (int pass = 0; pass < 3; pass++)
                    for (int k = 0; k < 14; k++)
                    {
                        float s = (k / 14f + pass) * 2 * Mathf.PI * plan.Rw;
                        if (s > plan.Length) continue;
                        float a = plan.AngleAt(s), y = plan.WalkY(s) + 4.5f + 1.5f * Mathf.Sin(k * 2.3f);
                        if (y > plan.Ceiling - 1.5f || y < plan.Floor + 2) continue;
                        var o = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                        Gem(tunnel, k + pass * 5, plan.At(a, WellRadius + ShaftRelief(plan.At(a, WellRadius, y)) * 1.4f + .03f, y), Quaternion.FromToRotation(Vector3.up, (-o * .7f + Vector3.up * .5f).normalized) * Quaternion.Euler(0, k * 53, 0), 1f + .25f * (pass + (k % 3)), -o);
                    }
                for (int k = 0; k < 10; k++)
                {
                    float a = k * 2 * Mathf.PI / 10 + .3f, r = 5.5f + 6f * ((k * 7) % 10) / 10f;
                    var at = plan.At(a, r, plan.Ceiling);
                    at.y += ShaftRelief(at)*.8f;
                    if (plan.OnLanding(new Vector2(at.x, at.z), -1.5f)) continue;
                    Gem(ceiling, k, at, ceiling.Length > 0 ? ceiling[k % ceiling.Length].transform.rotation : Quaternion.identity, .8f, Vector3.down);
                }
                float walkEnd = plan.AngleAt(plan.Length);
                var fire = plan.At(plan.TrenchAngle + HearthAngle, HearthRadius, plan.Floor);
                for (int k = 0; k < 16; k++)
                {
                    // Only the ring against the wall: loose gems in the middle of the camp floor looked out of place.
                    if (k % 2 != 0) continue;
                    float a = k * 2 * Mathf.PI / 16 + .17f, r = k % 2 == 0 ? 13.2f : 6.4f;
                    var at = plan.At(a, r, plan.Floor);
                    var flat = new Vector2(at.x, at.z);
                    if (plan.InTrench(flat, 1.2f)) continue;
                    if (r > 11 && Mathf.DeltaAngle(walkEnd * Mathf.Rad2Deg, a * Mathf.Rad2Deg) is float before && before > -95 && before < 15) continue;
                    // Keep the clear apron around the hearth and all service mounts.
                    if ((at - fire).sqrMagnitude < 6.8f * 6.8f ||
                        (at - ServicePoint(plan,CampServiceAngle)).sqrMagnitude < 5.55f * 5.55f) continue;
                    Gem(floorGems, k, at, Quaternion.Euler(0, k * 41, 0), r > 11 ? .97f : .63f, Vector3.up);
                }

                // 10. Roots hanging from the roof round the top of the heartroot (the Hollow's own stock roots).
                var hang = new GameObject("Hanging roots").transform; hang.SetParent(group, false);
                for (int k = 0; k < 16; k++)
                {
                    float a = k * 2 * Mathf.PI / 16 + .1f * (k % 3), r = 4.2f + (k * 5 % 7);
                    var at = plan.At(a, r, plan.Ceiling + .2f);
                    if (plan.OnLanding(new Vector2(at.x, at.z), -1f)) continue;
                    var mark = new GameObject("Root " + (k + 1)).transform; mark.SetParent(hang, false);
                    mark.position = at;
                    mark.rotation = Quaternion.LookRotation((Vector3.down + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * .15f).normalized, Vector3.forward);
                    mark.localScale = Vector3.one * (.8f + .15f * (k % 5));
                }
                HangHollowRoots(group);
            }
            if (floorNumber > 0)
            {
                WellVisual(floorNumber, "camp", () => DressDepthsCamp(group, plan, floorNumber, meshes));
                WellVisual(floorNumber, "service mounts", () => BuildDepthsServices(group, plan));
                WellVisual(floorNumber, "floor shading", () => ShadeWellFloor(group, plan, floorNumber));
                WellVisual(floorNumber, "game rock", () => UseGameCaveRock(group, rock, floorNumber));
                // Light both fixtures from behind, leaving the space between them clear.
                if (lampTemplate) WellVisual(floorNumber, "camp lantern", () =>
                {
                    var at = ServicePoint(plan, CampServiceAngle, 12f);
                    var post = Object.Instantiate(lampTemplate, at, ServiceFacing(plan, at) * Quaternion.Euler(0, 180, 0), group);
                    post.name = "Camp lantern";
                    foreach (var col in post.GetComponentsInChildren<Collider>(true))
                    {
                        col.enabled = false;
                        Object.Destroy(col);
                    }
                    LightHollowLanterns(post);
                    foreach (var light in post.GetComponentsInChildren<Light>(true))
                    {
                        light.shadows = LightShadows.None;
                        light.renderMode = LightRenderMode.ForceVertex;
                        light.range = 5.65f;
                        light.intensity = 1.2f;
                    }
                });
            }
#endif
            Physics.SyncTransforms();
            MelonLogger.Msg(FormattableString.Invariant(
                $"FOREST_DEPTHS_WELL_READY floor={floorNumber} centre=({plan.C.x:F1},{plan.C.y:F1}) landing={plan.Landing:F1} campFloor={plan.Floor:F1} walkway={plan.Length:F0}m turns={plan.Sweep / (2 * Mathf.PI):F2} wayInCells={way.Count} plugs={plugs.Count} strayHoles={strayHoles} propsCleared={propsCleared} timber={pieces} posts={posts} lamps={lamps} next=({plan.NextEntrance.x:F1},{plan.NextEntrance.y:F1})"));
        }

        static void ReleaseDepthsWell(DepthsFloor floor)
        {
            if (floor == null) return;
            if (floor.Well != null)
            {
                floor.Well.gameObject.SetActive(false);
                floor.Well.name = "Unloading Heartroot Well";
                Object.Destroy(floor.Well.gameObject);
            }
            floor.Well = null;
            if (floor.WellMeshes == null) return;
            foreach (var mesh in floor.WellMeshes) if (mesh) Object.Destroy(mesh);
            floor.WellMeshes = null;
        }

#if !FOREST_CLIENT
        // Lab: walk the well with rays. Every metre of walkway, the landing, the ring, the camp floor and
        // the way on must have ground where it should be and head room above it.
        static void CheckDepthsWell(DepthsFloor floor)
        {
            var plan = PlanDepthsWellFor(floor);
            var sb = new System.Text.StringBuilder();
            float Ground(Vector3 p, float above = 1.6f, float reach = 4f)
            {
                var hits = Physics.RaycastAll(p + Vector3.up * above, Vector3.down, reach, ~0, QueryTriggerInteraction.Ignore).Where(h => h.normal.y > .5f).OrderBy(h => h.distance).ToArray();
                return hits.Length > 0 ? hits[0].point.y : float.NaN;
            }
            bool Clear(Vector3 feet) => !Physics.CheckCapsule(feet + Vector3.up * .5f, feet + Vector3.up * 1.75f, .25f, ~0, QueryTriggerInteraction.Ignore);
            int walk = 0, walkBad = 0, walkBlocked = 0; float worst = 0;
            for (float s = 0; s <= plan.Length; s += 1f)
            {
                var p = plan.At(plan.AngleAt(s), plan.Rw, plan.WalkY(s));
                float g = Ground(p); walk++;
                if (float.IsNaN(g) || Mathf.Abs(g - p.y) > .35f) { walkBad++; if (walkBad <= 6) sb.AppendLine(FormattableString.Invariant($"walkway gap at s={s:F0} expected {p.y:F2} found {g:F2}")); continue; }
                worst = Mathf.Max(worst, Mathf.Abs(g - p.y));
                if (!Clear(new Vector3(p.x, g + .05f, p.z))) { walkBlocked++; if (walkBlocked <= 6) sb.AppendLine(FormattableString.Invariant($"walkway blocked at s={s:F0} y={g:F2}: {string.Join(",", Physics.OverlapCapsule(new Vector3(p.x, g + .55f, p.z), new Vector3(p.x, g + 1.8f, p.z), .25f, ~0, QueryTriggerInteraction.Ignore).Select(k => k.name).Distinct())}")); }
            }
            string lowName = "-"; float Head(Vector3 feet) { var up = Physics.RaycastAll(feet + Vector3.up * .1f, Vector3.up, 20, ~0, QueryTriggerInteraction.Ignore).Where(h => { var ne = h.collider.GetComponentInParent<Alta.Networking.NetworkEntity>(); return ne == null || ne.GetComponentInChildren<Alta.Intelligence.Agent>() == null; }).OrderBy(h => h.distance).FirstOrDefault(); return up.collider == null ? 99 : up.distance + .1f; }
            sb.AppendLine("head room, walkway first 10 m: " + string.Join(" ", Enumerable.Range(0, 11).Select(k => { var p = plan.At(plan.AngleAt(k), plan.Rw, plan.WalkY(k)); return Head(p).ToString("F1", System.Globalization.CultureInfo.InvariantCulture); })));
            float lowestLandingHead = 99;
            int land = 0, landBad = 0;
            for (float u = -plan.A + .5f; u <= plan.A - .5f; u += 1)
                for (float v = -plan.B + .5f; v <= plan.B - .5f; v += 1)
                {
                    var q = plan.Lc + plan.D * u + plan.N * v; land++;
                    float g = Ground(new Vector3(q.x, plan.Landing, q.y));
                    if (float.IsNaN(g) || Mathf.Abs(g - plan.Landing) > .3f) landBad++;
                    else { float head = Head(new Vector3(q.x, g, q.y)); if (head < lowestLandingHead) { lowestLandingHead = head; var top = Physics.RaycastAll(new Vector3(q.x, g + .1f, q.y), Vector3.up, 20, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance).FirstOrDefault(); lowName = top.collider == null ? "-" : top.collider.name + "/" + top.collider.transform.root.name; } }
                }
            // Dropping from the floor above anywhere in its opening lands on the landing, never in the well.
            int drops = 0, dropsBad = 0;
            int rockCells = 0; var wellGroup = floor.Streamer.Generator != null ? floor.Streamer.Generator.transform.Find("Heartroot Well") : null;
            for (int dx = -14; dx <= 14; dx++)
                for (int dz = -14; dz <= 14; dz++)
                {
                    var q = plan.Exit + new Vector2(dx, dz);
                    var hits = Physics.RaycastAll(new Vector3(q.x, plan.Top - 1, q.y), Vector3.down, 60, ~0, QueryTriggerInteraction.Ignore).Where(h => h.normal.y > .3f).OrderBy(h => h.distance).ToArray();
                    if (hits.Length == 0 || hits[0].point.y > plan.Top - 15.05f) continue;
                    // Anything solid above the floor's level, whatever its slope, is not a hole.
                    if (Physics.Raycast(new Vector3(q.x, plan.Top - 1, q.y), Vector3.down, 14.05f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    // No floor and no cave roof above: solid rock, nobody can stand over it.
                    if (!Physics.RaycastAll(new Vector3(q.x, plan.Top - 15.5f, q.y), Vector3.up, 16.4f, ~0, QueryTriggerInteraction.Ignore)
                        .Any(h => h.normal.y < -.3f && h.collider.transform.IsChildOf(floor.Streamer.Generator.transform) && (wellGroup == null || !h.collider.transform.IsChildOf(wellGroup)))) { rockCells++; continue; }
                    drops++;
                    if (hits[0].point.y < plan.Landing - .3f) { dropsBad++; if (dropsBad <= 4) sb.AppendLine(FormattableString.Invariant($"falls from the floor above at ({q.x:F0},{q.y:F0}) to {hits[0].point.y:F1}")); }
                }
            float sbm = plan.Length * .5f, yb = plan.WalkY(sbm), ab = plan.AngleAt(sbm), rr = plan.RootRadius(yb);
            int ringBad = 0;
            for (int k = 0; k < 10; k++) { float g = Ground(plan.At(ab + k * Mathf.PI / 5, rr + 1.2f, yb)); if (float.IsNaN(g) || Mathf.Abs(g - yb) > .35f) ringBad++; }
            int bridgeBad = 0;
            for (float r = rr + 1f; r < plan.Rw - 1.2f; r += 1) { float g = Ground(plan.At(ab, r, yb)); if (float.IsNaN(g) || Mathf.Abs(g - yb) > .35f) bridgeBad++; }
            int camp = 0, campBad = 0;
            for (int k = 0; k < 24; k++)
                foreach (float r in new[] { 6.5f, 9f, 12f, 14f })
                {
                    var p = plan.At(k * Mathf.PI / 12, r, plan.Floor);
                    if (plan.InTrench(new Vector2(p.x, p.z), .4f)) continue;
                    camp++; float g = Ground(p, 1.2f, 2.5f);
                    if (float.IsNaN(g) || Mathf.Abs(g - plan.Floor) > .3f) campBad++;
                }
            var profile = new List<string>();
            float walkY = plan.Floor; int wayGaps = 0; float wayHead = 99;
            for (float r = 6f; r <= (plan.Sealed ? 0f : WellRadius + 14f); r += 1f)
            {
                // Follow the floor as a walker would: look down from head height over the last step.
                var p = plan.At(plan.TrenchAngle, r, walkY + 1.4f);
                var down = Physics.RaycastAll(p, Vector3.down, 3.5f, ~0, QueryTriggerInteraction.Ignore).Where(h => h.normal.y > .4f).OrderBy(h => h.distance).ToArray();
                if (down.Length == 0) { wayGaps++; profile.Add(FormattableString.Invariant($"{r:F0}:none")); continue; }
                var g = down[0].point; walkY = g.y;
                var up = Physics.RaycastAll(g + Vector3.up * .2f, Vector3.up, 20, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance).FirstOrDefault();
                if (up.collider != null) wayHead = Mathf.Min(wayHead, up.distance + .2f);
                profile.Add(FormattableString.Invariant($"{r:F0}:{g.y:F1}/{(up.collider == null ? "open" : (up.distance + .2f).ToString("F1"))}"));
            }
            sb.AppendLine("way on (radius:ground/head room): " + string.Join(" ", profile));
            System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "depths-well-check-floor" + DepthsFloorNumber(floor.Id) + ".txt"), sb.ToString());
            MelonLogger.Msg(FormattableString.Invariant(
                $"FOREST_DEPTHS_WELL_CHECK floor={DepthsFloorNumber(floor.Id)} walkway={walk - walkBad - walkBlocked}/{walk} gaps={walkBad} blocked={walkBlocked} worstStep={worst:F2} landing={land - landBad}/{land} landingHead={lowestLandingHead:F1} under={lowName} wayOnGaps={wayGaps} wayOnHead={wayHead:F1} dropsFromAbove={drops} rockSquares={rockCells} fallsIntoWell={dropsBad} ring={10 - ringBad}/10 bridgeGaps={bridgeBad} campFloor={camp - campBad}/{camp}"));
        }
#endif
    }
}
