using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Caves;
#if FOREST_CLIENT
using Alta.Static;
#else
using Alta.Networking;
#endif
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Three side chambers per decade, with a guaranteed forest in the damp band.
        // Keep the schedule independent of the generator's random stream and saved content.
        enum DepthsFind { None, Camp, Outpost, Spring, Shrine, Geode, Ruins, Forest, Mushrooms, Roots }
        static DepthsFind DiscoveryFor(int level, int seed)
        {
            switch (level)
            {
                case 2: return DepthsFind.Camp;
                case 5: return DepthsFind.Outpost;
                case 8: return DepthsFind.Spring;
                case 12: return DepthsFind.Shrine;
                case 15: return DepthsFind.Geode;
                case 18: return DepthsFind.Ruins;
                case 22: return DepthsFind.Mushrooms;
                case 25: return DepthsFind.Roots;
                case 28: return DepthsFind.Shrine;
                case 32: return DepthsFind.Spring;
                case 35: return DepthsFind.Ruins;
                case GroveFishingFloor: return DepthsFind.Forest;
                case 39: return DepthsFind.Roots;
            }
            if (level < 40 || (level % 10 != 2 && level % 10 != 5 && level % 10 != 8)) return DepthsFind.None;
            var rng = new System.Random(unchecked(seed ^ level * 7919));
            // Each decade has a human trace, a natural feature, and a ruin or shrine.
            int roll = rng.Next(100);
            if (level % 10 == 2) return roll < 55 ? DepthsFind.Camp : DepthsFind.Outpost;
            if (level % 10 == 8) return roll < 50 ? DepthsFind.Shrine : DepthsFind.Ruins;
            return roll < 10 ? DepthsFind.Forest : roll < 32 ? DepthsFind.Geode :
                roll < 60 ? DepthsFind.Spring : roll < 83 ? DepthsFind.Mushrooms : DepthsFind.Roots;
        }

        static void BuildDepthsDiscovery(DepthsFloor floor, GenerationBase generator)
        {
            if (generator == null || !floor.HasExit || generator.transform.Find("Depths discovery")) return;
            int level = DepthsFloorNumber(floor.Id);
#if !FOREST_CLIENT
            // Most discoveries are scenery only. Reproduce the grove's pond on
            // the server so that the cast and the rendered water agree.
            if (level != GroveFishingFloor) return;
#endif
            var kind = DiscoveryFor(level, generator.Seed);
            if (kind == DepthsFind.None) return;
            var scene = new DepthsAlcove();
            try
            {
                Physics.SyncTransforms();
                if (!scene.FindSite(floor, generator, kind))
                {
                    MelonLogger.Warning($"FOREST_DEPTHS_DISCOVERY_SKIPPED floor={level} kind={kind} no open pocket clear of ramps");
                    return;
                }
#if FOREST_CLIENT
                scene.Dress(generator, kind);
                MelonLogger.Msg($"FOREST_DEPTHS_DISCOVERY floor={level} kind={kind} at={scene.Centre} props={scene.Props} trees={scene.Trees} platforms={scene.Platforms}");
#endif
                if (level == GroveFishingFloor) BuildGrovePond(generator, scene.Centre);
            }
            catch (Exception ex)
            {
#if FOREST_CLIENT
                if (scene.Group) UnityEngine.Object.Destroy(scene.Group.gameObject);
#endif
                MelonLogger.Warning($"FOREST_DEPTHS_DISCOVERY_FAILED floor={level} kind={kind} {ex}");
            }
        }


#if !FOREST_CLIENT
        static readonly Dictionary<int, GenerationBase> discoveryVisited = new Dictionary<int, GenerationBase>();

        // Only the server can create persistent rewards, after the native chunk and
        // saved entities have finished loading. Revisit the site on the next generator.
        static void EnsureDepthsDiscovery(DepthsFloor floor)
        {
            if (floor == null || !floor.Ready || !floor.HasExit || floor.Streamer == null || !NetworkSceneManager.IsServer) return;
            var gen = floor.Generator;
            var chunk = floor.Streamer.Chunk;
            if (!gen || !chunk || !chunk.IsFullyLoaded || (discoveryVisited.TryGetValue(floor.Id, out var seen) && seen == gen)) return;
            discoveryVisited[floor.Id] = gen;
            int level = DepthsFloorNumber(floor.Id);
            var kind = DiscoveryFor(level, gen.Seed);
            bool ore = kind == DepthsFind.Geode;
            if (!ore && kind != DepthsFind.Outpost && kind != DepthsFind.Camp &&
                !(kind == DepthsFind.Ruins && (gen.Seed & 1) == 0)) return;
            if (ore && !floor.Streamer.IsGeneratingDynamic) return;
            try
            {
                Physics.SyncTransforms();
                var scene = new DepthsAlcove();
                if (!scene.FindSite(floor, gen, kind)) return;
                if (!ore)
                {
                    dailyStructureChest = dailyStructureChest ?? ChestPrefab("cave structures/parts/Structure Chest");
                    var existing = chunk.Entities.Entities.FirstOrDefault(e => e != null && !e.IsBeingDestroyed &&
                        e.Prefab?.Hash == dailyStructureChest.Hash && Vector3.Distance(e.transform.position, scene.Centre) < 6f);
                    if (existing != null)
                    {
                        // PlaceDailyChest recognises an existing chest at its prefab root.
                        chestSitesByChunk[chunk] = new ChestSite { Chunk = chunk, Position = existing.transform.position,
                            Rotation = existing.transform.rotation, Biome = gen.SpawnData?.Biome };
                        RequestDailyChestWork(chunk);
                        MelonLogger.Msg($"FOREST_DEPTHS_DISCOVERY_CHEST floor={level} existing=True");
                        return;
                    }
                }
                else if (chunk.Entities.Entities.Any(e => e != null && !e.IsBeingDestroyed && e.Prefab != null &&
                    DepthsOreBoulders.Contains(e.Prefab.Hash) && Vector3.Distance(e.transform.position, scene.Centre) < 4f)) return;

                int placed = 0;
                Vector3 first = default;
                foreach (var p in scene.RewardSites(ore))
                {
                    if (placed > 0 && (first - p).sqrMagnitude < 12f) continue;
                    if (!chunk.Bounds.Contains(p) || (!ore && Physics.CheckSphere(p + Vector3.up * .9f,
                        .7f, ~0, QueryTriggerInteraction.Ignore))) continue;
                    var inward = scene.Centre - p; inward.y = 0;
                    var turn = Quaternion.LookRotation(inward, Vector3.up);
                    if (!ore)
                    {
                        chestSitesByChunk[chunk] = new ChestSite { Chunk = chunk, Position = p, Rotation = turn, Biome = gen.SpawnData?.Biome };
                        RequestDailyChestWork(chunk);
                        MelonLogger.Msg($"FOREST_DEPTHS_DISCOVERY_CHEST floor={level} existing=False position={p}");
                        return;
                    }
                    // The band's normal ore hook selects the mineral tier.
                    var boulder = PrefabManager.GetPrefab(SilverBoulder);
                    // Reserve the largest possible body in this band before the swap runs.
                    var tiers = DepthsBandFor(level)?.Ore;
                    uint size = tiers == null || tiers.Any(t => t.Hash == LargeMythrilBoulder || t.Hash == GoldBoulder)
                        ? LargeMythrilBoulder : CopperBoulder;
                    if (boulder == null || !TrySeatDepthsReward(floor, p, size, ref turn) ||
                        SpawnHelper.Spawn(boulder, gen.SpawnData, chunk, p, turn) == null) continue;
                    first = p;
                    if (++placed == 2) break;
                }
                MelonLogger.Msg($"FOREST_DEPTHS_DISCOVERY_REWARDS floor={level} kind={kind} boulders={placed} chest=False");
            }
            catch (Exception ex) { MelonLogger.Warning($"FOREST_DEPTHS_DISCOVERY_REWARD_FAILED floor={level}: {ex}"); }
        }
#endif

        // Both peers locate the same rock pocket. The client borrows shared meshes
        // only. The server manages the native rewards separately above.
        sealed class DepthsAlcove
        {
            internal Vector3 Centre;
#if FOREST_CLIENT
            internal Transform Group;
            internal int Props, Trees, Platforms;
            Transform[] gems;
            WatchtowerParts kit;
            readonly Dictionary<uint, Transform> models = new Dictionary<uint, Transform>();
#endif
            MeshCollider[] terrain;
            Vector2 entrance, exit;
            float top, phase;
            System.Random rng;
            static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);
            static Vector3 Radial(float a) => V(Mathf.Cos(a), 0, Mathf.Sin(a));
            float RandomYaw() => (float)rng.NextDouble() * 360;

            // Probe only the procedural rock. Moving players and pooled props should
            // never change the chosen site. Keep the whole group clear of both ramps.
            bool Ground(Vector3 guess, out Vector3 ground, out float height, float slope = .65f)
            {
                ground = default; height = 0;
                var point = new Vector2(guess.x, guess.z);
                if ((point - entrance).sqrMagnitude < 324 || (point - exit).sqrMagnitude < 324) return false;
                var ray = new Ray(V(guess.x, top - .05f, guess.z), Vector3.down);
                float closest = 14.7f;
                foreach (var c in terrain)
                {
                    if (!c.Raycast(ray, out var hit, closest) || hit.normal.y < slope) continue;
                    closest = hit.distance;
                    ground = hit.point;
                }
                if (closest >= 14.7f) return false;
                height = top - ground.y;
                ray = new Ray(ground + Vector3.up * .08f, Vector3.up);
                foreach (var c in terrain)
                    if (c.Raycast(ray, out var roof, height)) height = roof.distance + .08f;
                return height >= 2.7f;
            }

            internal bool FindSite(DepthsFloor floor, GenerationBase gen, DepthsFind kind)
            {
                top = floor.Streamer.transform.position.y;
                exit = floor.Exit; entrance = gen.Entrance;
                rng = new System.Random(unchecked(gen.Seed ^ 0x6a372b19));
                phase = RandomYaw() * Mathf.Deg2Rad;
                terrain = gen.GetComponentsInChildren<MarchingCubesChunkDisplay>()
                    .Select(d => d.GetComponent<MeshCollider>()).Where(c => c && c.enabled && c.sharedMesh).ToArray();
                if (terrain.Length == 0) return false;
                var bounds = terrain[0].bounds;
                foreach (var c in terrain) bounds.Encapsulate(c.bounds);
                bool grove = kind == DepthsFind.Forest;
                int cells = grove ? 28 : 20;
                float best = float.MinValue;
                for (int z = 0; z < cells; z++)
                for (int x = 0; x < cells; x++)
                {
                    float u = (x + (float)rng.NextDouble()) / cells, v = (z + (float)rng.NextDouble()) / cells;
                    var at = bounds.min + V(u * bounds.size.x, 0, v * bounds.size.z);
                    if (!Ground(at, out var p, out float h, .87f)) continue;
                    if (h < 3.5f || (new Vector2(p.x, p.z) - entrance).sqrMagnitude < 26*26 ||
                        (new Vector2(p.x, p.z) - exit).sqrMagnitude < 26*26) continue;
                    float score = Mathf.Min(10, h);
                    int open = 0;
                    for (int i = 0; i < 8; i++)
                    {
                        var q = p + Radial(phase + i * Mathf.PI / 4) * (grove ? 6f : 3.4f);
                        if (!Ground(q, out var end, out float gap) || Mathf.Abs(end.y - p.y) > 2f) continue;
                        if (terrain.Any(c => c.Raycast(new Ray(p + Vector3.up, (end - p).normalized), out _, (end - p).magnitude))) continue;
                        score += 2 + Mathf.Min(gap, 9) * .45f - Mathf.Abs(end.y - p.y); open++;
                    }
                    if (open < 3 || score <= best) continue;
                    best = score;
                    Centre = p;
                }
                return best > float.MinValue;
            }

#if !FOREST_CLIENT
            // Keep the centre and the two approaches clear for players. The timber,
            // rock and crystal scenery stands on the outer ring at radius 3.4 m.
            internal IEnumerable<Vector3> RewardSites(bool ore)
            {
                foreach (int slot in new[] { 3,9,2,8,4,10,1,7,5,11 })
                {
                    var direction = Radial(phase + slot * Mathf.PI / 6);
                    foreach (float radius in ore ? new[] { 2.05f, 2.38f, 1.83f, 1.54f, 2.62f } : new[] { 2.05f, 2.38f, 1.83f })
                    {
                        if (!Ground(Centre + direction * radius, out var p, out _, ore ? .87f : .93f) ||
                            Mathf.Abs(p.y - Centre.y) > .78f) continue;
                        var front = p - direction * 1.14f;
                        if (!Ground(front, out var step, out _) || Mathf.Abs(step.y - p.y) > .54f) continue;
                        if (Physics.CheckCapsule(step + Vector3.up * .48f, step + Vector3.up * 1.63f, .34f, ~0, QueryTriggerInteraction.Ignore)) continue;
                        yield return p;
                    }
                }
            }
#else
            Transform Model(uint id)
            {
                if (!models.TryGetValue(id, out var source))
                {
                    var asset = Resources.Load<StaticEnvironmentPiece>("StaticEnvironmentPiece/" + id);
                    source = asset && asset.Prefab ? ((Component)asset.Prefab).transform : null;
                    models[id] = source;
                }
                return source;
            }

            // Copy just the rendered shell, using one mesh level per LOD group. Fit
            // from local mesh bounds so arbitrary offsets on the stock art are harmless.
            void Place(Transform source, Vector3 centre, Vector3 size, Quaternion rotation)
            {
                if (!source) return;
                var holder = new GameObject(source.name).transform;
                holder.SetParent(Group, false);
                var excluded = new HashSet<Renderer>();
                foreach (var lod in source.GetComponentsInChildren<LODGroup>(true))
                {
                    var levels = lod.GetLODs();
                    for (int j = 1; j < levels.Length; j++)
                        foreach (var r in levels[j].renderers) excluded.Add(r);
                }
                Bounds bounds = default; bool any = false;
                foreach (var r in source.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
                    if (!mesh || excluded.Contains(r) || !r.sharedMaterial) continue;
                    var local = source.worldToLocalMatrix * r.transform.localToWorldMatrix;
                    var part = new GameObject(r.name).transform; part.SetParent(holder, false);
                    part.localPosition = local.GetColumn(3);
                    part.localRotation = local.rotation; part.localScale = local.lossyScale;
                    part.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var output = part.gameObject.AddComponent<MeshRenderer>();
                    output.sharedMaterials = r.sharedMaterials;
                    output.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    var b = mesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        var v = local.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, V((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                        if (!any) { bounds = new Bounds(v, Vector3.zero); any = true; } else bounds.Encapsulate(v);
                    }
                }
                if (!any) { UnityEngine.Object.Destroy(holder.gameObject); return; }
                var scale = V(size.x / Mathf.Max(.01f, bounds.size.x), size.y / Mathf.Max(.01f, bounds.size.y), size.z / Mathf.Max(.01f, bounds.size.z));
                holder.localScale = scale;
                holder.SetPositionAndRotation(centre - rotation * Vector3.Scale(bounds.center, scale), rotation);
                Props++;
            }

            // These are rendered shells. A side offset on a bank needs its own support,
            // and a valid point at the base does not guarantee room for the whole model.
            bool ClearRock(Vector3 from, Vector3 to)
            {
                var delta = to - from;
                var ray = new Ray(from, delta.normalized);
                return !terrain.Any(c => c.Raycast(ray, out _, delta.magnitude));
            }

            bool Rock(Vector3 p, float width, float height, uint id = 65)
            {
                var turn = Quaternion.Euler(0, RandomYaw(), 0);
                var source = Model(id);
                if (!source || !Ground(p, out var foot, out var head) || Mathf.Abs(foot.y-p.y) > .76f ||
                    !ClearRock(Centre + Vector3.up, foot + Vector3.up)) return false;
                height = Mathf.Min(height, (head-.08f)/.86f);
                // The broad crown can spread above nearby props. Only the trunk
                // needs that much clearance all the way down to its roots.
                bool tree = id >= 44 && id <= 46;
                float radius = tree ? Mathf.Min(width*.12f, .38f) : width*.39f;
                // Check both the supporting slope and the rock at shoulder height.
                foreach (var side in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
                {
                    var edge = foot + side*radius;
                    if (!Ground(edge, out var contact, out var gap) ||
                        Mathf.Abs(contact.y-foot.y) > Mathf.Min(.7f, .16f+height*.18f) ||
                        contact.y+gap < foot.y+height*(tree ? .66f : .76f)) return false;
                    if (tree)
                    {
                        var crown = foot + Vector3.up*(height*.63f);
                        if (!ClearRock(crown,crown+side*(width*.35f))) return false;
                    }
                }
                float bottom = Mathf.Min(height*.43f, .22f + radius*.14f);
                float roof = height*(tree ? .63f : .84f);
                var centre = foot + Vector3.up*((roof+bottom)*.5f);
                foreach (var c in Physics.OverlapBox(centre, V(radius,(roof-bottom)*.5f,radius*.85f),
                    turn, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (c.GetComponent<MarchingCubesChunkDisplay>() || c.GetComponentInParent<StaticEnvironmentPieceInstance>()) return false;
                    var entity = c.attachedRigidbody ? c.GetComponentInParent<Alta.Networking.NetworkEntity>() : null;
                    if (entity && entity.Prefab && ForestDeposit(entity.Prefab.Hash)) return false;
                }
                Place(source, foot + Vector3.up * height * .36f, V(width, height, width * .85f), turn);
                return true;
            }
            void Beam(Vector3 a, Vector3 b, float thick, float width = 0)
            {
                if (kit == null || !kit.Beam) return;
                Place(kit.Beam.transform, (a + b) * .5f, V((b-a).magnitude, thick, width > 0 ? width : thick), Quaternion.FromToRotation(Vector3.right, (b - a).normalized));
            }
            void Glow(Vector3 p, Color c, float range)
            {
                var light = new GameObject("Reflected light").AddComponent<Light>();
                light.transform.SetParent(Group, false); light.transform.position = p;
                light.type = LightType.Point; light.range = range; light.intensity = 1.3f; light.color = c;
                light.shadows = LightShadows.None;
            }
            void Jewel(Vector3 p, Vector3 axis, float height, int shade)
            {
                if (!gems[shade] || !ClearRock(p+axis*.06f, p+axis*(height*.94f))) return;
                Place(gems[shade], p + axis * (height * .4f), V(height * .25f, height * .25f, height),
                    Quaternion.FromToRotation(Vector3.forward, axis) * Quaternion.AngleAxis(RandomYaw(), Vector3.forward));
            }

            void Platform(Vector3 hub, float yaw, bool roof)
            {
                if (kit == null || !kit.Floor) return;
                var turn = Quaternion.Euler(0, yaw, 0);
                Place(kit.Floor.transform, hub, V(2.8f, .18f, 2.6f), turn);
                Platforms++;
                if (!roof) return;
                foreach (float side in new[] {-1f, 1f})
                {
                    var a = hub + turn * V(side * 1.18f, 0, -.98f);
                    var b = hub + turn * V(side * 1.18f, 0, .98f);
                    Beam(a, a + Vector3.up * 1.58f, .13f);
                    Beam(b, b + Vector3.up * 1.58f, .13f);
                    Beam(a + Vector3.up * .63f, b + Vector3.up * .63f, .09f);
                    var panel = hub + turn * V(side * .71f, 1.8f, 0);
                    Place(kit.Floor.transform, panel, V(1.82f, .16f, 3.15f), turn * Quaternion.Euler(0,0,-side * 24));
                }
            }

            void Pond(Transform hollow, float radius)
            {
                var owner = states.Keys.FirstOrDefault(o => o);
                var material = owner ? NativeForestWaterMaterial(owner) : null;
                var mesh = hollow.Find("Fishing pond")?.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh && material)
                {
                    var surface = new GameObject("Shallow spring").transform;
                    surface.SetParent(Group, false);
                    PositionDepthsPond(surface, Centre, radius, mesh.bounds);
                    surface.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var renderer = surface.gameObject.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = material;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    Props++;

                    // Compress the Hollow's cascade against the high bank. The lower
                    // end and the spring bed share their original coordinate frame.
                    var spring = hollow.Find("Market cavern/Pond spring");
                    var stream = spring?.Find("Spring water")?.GetComponent<MeshFilter>()?.sharedMesh;
                    var bed = spring?.Find("Spring channel")?.GetComponent<MeshFilter>()?.sharedMesh;
                    var stone = spring?.Find("Spring channel")?.GetComponent<MeshRenderer>()?.sharedMaterial;
                    if (stream && bed && stone)
                    {
                        foreach (var sign in new[] {1f, -1f})
                        {
                            var bank = Centre + Vector3.right * ((radius + 1.4f) * sign);
                            if (!Ground(bank, out var ground, out float head) || ground.y+head < Centre.y+3.5f) continue;
                            float fall = Mathf.Min(5.7f, ground.y+head-Centre.y-.65f);
                            var size = V(.39f, fall/3.34f, .98f);
                            var rotation = Quaternion.Euler(0, sign > 0 ? 0 : 180, 0);
                            var bottom = Centre + Vector3.right * ((radius - 1.12f) * sign);
                            var start = bottom - rotation * Vector3.Scale(V(12.5f,-2.52f,.15f), size);
                            void Surface(Mesh geometry, Material finish)
                            {
                                var piece = new GameObject(geometry.name).transform;
                                piece.SetParent(Group,false);
                                piece.SetPositionAndRotation(start, rotation);
                                piece.localScale = size;
                                piece.gameObject.AddComponent<MeshFilter>().sharedMesh = geometry;
                                var rendererPart = piece.gameObject.AddComponent<MeshRenderer>();
                                rendererPart.sharedMaterial = finish;
                                rendererPart.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                                Props++;
                            }
                            Surface(bed, stone); Surface(stream, FlowingRiverMaterial(owner) ?? material);
                            var source = start + rotation * Vector3.Scale(V(19.4f,.82f,.23f), size);
                            foreach (float side in new[] {-1f, 1f})
                                Place(Model(65), source + V(.25f*sign, -fall*.42f, .69f*side), V(1.45f,fall*1.33f,1.16f), Quaternion.Euler(0,side*12,0));
                            break;
                        }
                    }
                }
                for (int k = 0; k < 18; k++)
                {
                    var at = Centre + Vector3.Scale(Radial(k * Mathf.PI / 9), V(radius, 1, radius * .74f));
                    if (!Ground(at, out var p, out _)) continue;
                    Rock(p, .46f + .12f * (k%3), .18f + .085f * (k%4), 14);
                    if (k % 3 == 0) Rock(p, 1.1f, .78f, 82);
                }
            }

            void Grove(Transform hollow)
            {
                Pond(hollow, GrovePondRadius);
                // Frame a central clearing. A paired high branch carries the remains
                // of an abandoned village. Keep the sagging span above head height.
                var hubs = new List<Vector3>();
                for (int ring = 0; ring < 2; ring++)
                {
                    int count = ring == 0 ? 10 : 16;
                    for (int i = 0; i < count; i++)
                    {
                        float angle = phase + (i + ring * .5f) * 2 * Mathf.PI / count;
                        var d = Radial(angle); float r = (ring == 0 ? 6f : 10f) + (i % 3) * .42f;
                        if (!Ground(Centre + d*r, out var p, out float head) || Mathf.Abs(p.y-Centre.y)>3.2f) continue;
                        if (terrain.Any(c => c.Raycast(new Ray(Centre + Vector3.up, (p-Centre).normalized), out _, (p-Centre).magnitude))) continue;
                        float h = Mathf.Min(head + .48f, 12.6f);
                        if (h < 4.4f) { Rock(p, 1.7f, 1.16f, 28); continue; }
                        float w = Mathf.Min(4.8f, h*.56f);
                        bool planted = false;
                        for (int j=0; j<9 && !planted; j++)
                        {
                            var tryAt = j == 0 ? p : p + Radial(angle + (j-1)*Mathf.PI/4) * 1.1f;
                            if (!Ground(tryAt,out var candidate,out float canopy) || canopy < 4.4f || Mathf.Abs(candidate.y-p.y) > .9f) continue;
                            if (!Rock(candidate,w,Mathf.Min(h * 1.15f,canopy*1.12f),(uint)(44+i%3))) continue;
                            planted = true;
                            p = candidate;
                            head = canopy;
                        }
                        if (!planted) continue;
                        Trees++;
                        Rock(p-d*.57f, 1.5f, .94f, i%2 == 0 ? 82u : 28u);
                        if (Ground(p-d*.86f, out var gem, out _) && Mathf.Abs(gem.y-p.y) < .65f)
                            Jewel(gem, (Vector3.up - .42f*d).normalized, .4f + (i%4) * .13f, 1);
                        if (ring == 0 && head > 5.8f && hubs.Count < 4)
                        {
                            var hub = p + Vector3.up * Mathf.Min(head - 2.7f, 4.4f);
                            if (hubs.Count > 0)
                            {
                                var a = hubs[hubs.Count-1]; var b = hub;
                                if ((b-a).magnitude < 8 && Mathf.Min(a.y,b.y) - Centre.y > 3.3f &&
                                    ClearRock(a - Vector3.up*.38f, b - Vector3.up*.38f) && ClearRock(a + Vector3.up, b + Vector3.up))
                                {
                                    Vector3 Sag(float t) => Vector3.Lerp(a, b, t) - Vector3.up * (.38f * Mathf.Sin(t * Mathf.PI));
                                    var across = Vector3.Cross(Vector3.up, (b-a).normalized);
                                    int steps = Mathf.CeilToInt((b-a).magnitude / .36f);
                                    for (int j = 0; j <= steps; j++)
                                    {
                                        var at = Sag(j/(float)steps);
                                        if ((at-a).magnitude < 1.1f || (at-b).magnitude < 1.1f) continue;
                                        Beam(at - across*.62f, at + across*.62f, .10f, .29f);
                                    }
                                    foreach (float side in new[] {-1f,1f})
                                    {
                                        var offset = across * (.54f * side);
                                        for (int j = 0; j < 4; j++)
                                        {
                                            var from = Sag(j*.25f) + offset;
                                            Beam(from, from + Vector3.up * .78f, .055f);
                                            Beam(from + Vector3.up * .78f, Sag((j+1)*.25f)+offset+Vector3.up*.78f, .06f);
                                        }
                                    }
                                }
                            }
                            Platform(hub, -angle * Mathf.Rad2Deg, hubs.Count % 2 == 0);
                            Beam(hub - d * 1.2f, hub - Vector3.up * 1.45f, .18f);
                            hubs.Add(hub);
                        }
                    }
                }
                Glow(Centre + Vector3.up * 2.1f, new Color(.36f,1f,.72f), 13f);
                if (hubs.Count > 0) Glow(hubs[0] + Vector3.up * .9f, new Color(1,.58f,.2f), 7f);
            }

            internal void Dress(GenerationBase generator, DepthsFind kind)
            {
                Group = new GameObject("Depths discovery").transform;
                Group.SetParent(generator.transform, false); Group.position = Centre;
                var hollow = HollowPrefab().transform;
                var parts = hollow.GetComponentsInChildren<Transform>(true);
                gems = new[] { "blue", "green", "pink" }.Select(colour => parts.FirstOrDefault(t => t.name == "crystal_01 " + colour)).ToArray();
                if (kind == DepthsFind.Forest || kind == DepthsFind.Camp || kind == DepthsFind.Outpost || kind == DepthsFind.Ruins)
                {
                    try { kit = LoadWatchtowerParts(); }
                    catch (Exception ex) { MelonLogger.Warning("FOREST_DEPTHS_DISCOVERY_TIMBER " + ex.Message); }
                }
                if (kind == DepthsFind.Forest) { Grove(hollow); return; }
                if (kind == DepthsFind.Spring) Pond(hollow, 1.85f);
                // Two open approaches across the centre, objects on the flanks.
                var aqua = new Color(.2f,.8f,1);
                var amber = new Color(1f,.54f,.22f);
                var violet = new Color(.76f,.37f,1);
                var moss = new Color(.45f,1,.57f);
                var tint = kind == DepthsFind.Mushrooms || kind == DepthsFind.Geode ? violet :
                    kind == DepthsFind.Spring || kind == DepthsFind.Shrine ? aqua :
                    kind == DepthsFind.Roots ? moss : amber;
                Glow(Centre + Vector3.up * 1.8f, tint, 8.5f);
                for (int i = 0; i < 12; i++)
                {
                    if (i%6 == 0) continue;
                    float angle = phase + i * Mathf.PI / 6;
                    var d = Radial(angle); var side = Vector3.Cross(Vector3.up,d);
                    if (!Ground(Centre+d*3.4f, out var p, out float gap) || Mathf.Abs(p.y - Centre.y) > 2f) continue;
                    if (!ClearRock(Centre+Vector3.up, p+Vector3.up)) continue;
                    float yaw = -angle * Mathf.Rad2Deg;
                    switch (kind)
                    {
                        case DepthsFind.Geode:
                            if (!Rock(p, 1.7f, 1.3f, 165)) break;
                            for (int j = -1; j <= 1; j++)
                                Jewel(p + Vector3.up * .46f + side*(.35f*j), (Vector3.up - d*.45f + side*(.3f*j)).normalized,
                                    Mathf.Min(gap-.55f, (j==0 ? 2.65f : 1.1f) + (i%3)*.5f), i%3);
                            break;
                        case DepthsFind.Spring:
                            Rock(p, 1.5f, .65f, 28);
                            if (i%2 == 0) Jewel(p, (Vector3.up - d*.2f).normalized, 1.34f, 0);
                            break;
                        case DepthsFind.Mushrooms:
                            Rock(p, 1.75f, Mathf.Min(gap, 2f + (i%4)*.88f), (uint)(62+i%3));
                            Rock(p - d*.72f, .65f, .9f, 63);
                            if (Ground(p - d, out var cap, out _) && Mathf.Abs(cap.y-p.y)<.55f)
                                Jewel(cap, Vector3.up, .43f, 2);
                            break;
                        case DepthsFind.Shrine:
                            if (i%2 == 0) Rock(p, 1f, Mathf.Min(gap, 3.8f), 78);
                            else if (Rock(p, .84f, 1.25f, 77)) Jewel(p+Vector3.up*.95f, Vector3.up, 1.18f, 0);
                            break;
                        case DepthsFind.Roots:
                            // The layer's top boundary is not a ceiling at an opening.
                            var up = new Ray(p+Vector3.up*.08f, Vector3.up);
                            if (terrain.Any(c => c.Raycast(up, out _, gap)))
                            {
                                var axis = (Vector3.down-d*.48f).normalized;
                                var anchor = p+Vector3.up*gap;
                                var end = anchor+axis*(gap*.61f);
                                if (ClearRock(anchor+axis*.12f,end))
                                    Place(Model((uint)(159+i%6)), (anchor+end)*.5f, V(1.2f,.9f,gap*.65f),
                                        Quaternion.FromToRotation(Vector3.forward,axis));
                            }
                            Rock(p, 1.8f, .88f, 27);
                            if (i%3 == 0) Rock(p, 2f, gap*1.12f, 46);
                            break;
                        case DepthsFind.Camp:
                        case DepthsFind.Outpost:
                            if (i == 3 || i == 9)
                            {
                                var foot = p - side; var other = p + side;
                                if (!Ground(foot, out var a, out var aHead) || !Ground(other, out var b, out var bHead) ||
                                    Mathf.Max(Mathf.Abs(a.y-p.y), Mathf.Abs(b.y-p.y)) > .86f) break;
                                float h = Mathf.Min(gap, a.y+aHead-p.y, b.y+bHead-p.y);
                                var rise = Vector3.up * Mathf.Min(h-.28f, 2.9f);
                                if (rise.y < 2.1f || !ClearRock(foot+rise-side*.38f,other+rise+side*.38f)) break;
                                Beam(a - Vector3.up*.12f, foot + rise, .21f);
                                Beam(b - Vector3.up*.12f, other + rise, .21f);
                                Beam(foot + rise - side*.38f, other + rise + side*.38f, .24f);
                                Beam(foot + rise*.62f, foot + rise + side*.6f, .13f);
                                Beam(other + rise*.62f, other + rise - side*.6f, .13f);
                                if (kind == DepthsFind.Camp && kit != null && kit.Floor)
                                    Place(kit.Floor.transform, p + rise, V(1.8f,.12f,2.8f), Quaternion.Euler(0,yaw,8));
                                if (i == 3) Glow(p + rise * .77f, amber, 4f);
                            }
                            else
                            {
                                if (!Rock(p, 1.18f, .72f, kind == DepthsFind.Camp ? 52u : 165u)) break;
                                if (kind == DepthsFind.Outpost)
                                    Jewel(p + Vector3.up*.28f,(Vector3.up - d*.4f).normalized,.93f,1);
                            }
                            break;
                        case DepthsFind.Ruins:
                            Rock(p, .96f, Mathf.Min(gap, i%3 == 0 ? 3.7f : 1.4f), i%3 == 0 ? 78u : 77u);
                            if (i%3 != 0 && Ground(p-side*.8f, out var basePoint, out _) &&
                                Mathf.Abs(basePoint.y-p.y)<.6f && ClearRock(basePoint+Vector3.up*.12f,p+side*.8f+Vector3.up*1.25f))
                                Beam(basePoint-Vector3.up*.06f,p+side*.8f+Vector3.up*1.25f,.16f);
                            Rock(p - d*.6f, .94f, .57f, 81);
                            break;
                    }
                }
            }
#endif
        }
    }
}

