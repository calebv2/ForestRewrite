using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Caves;
using Alta.Chunks;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Native cluster children have independent poses and health. Keep their identities,
        // materials and parent links. Coal, stone and sandstone don't participate in ore swaps.
        static bool ForestDeposit(uint hash)
        {
            switch (hash)
            {
                case 23502: case 57382: case 23788: // coal
                case 34168: case 8006: case 5050:  // sandstone
                case 33376: case 17686: case 12450: // stone
                    return true;
                default: return DepthsOreBoulders.Contains(hash);
            }
        }

#if !FOREST_CLIENT
        static bool ForestMineChunk(Chunk chunk, out CaveLayerStreamer stream, out DepthsFloor floor)
        {
            stream = chunk?.ProceduralStreamer as CaveLayerStreamer;
            floor = null;
            if (!NetworkSceneManager.IsServer || !stream) return false;
            return OurCave(stream) || (OurDepths(stream) &&
                depthsFloors.TryGetValue(stream.LayerIdentifier, out floor) && floor.Streamer == stream);
        }

        // LoadEntities restores previous ore, but the initial boulder population spawns
        // even later, on FullyLoaded. Check the combined set once, after both stages.
        static void ForestOreLoaded(Chunk chunk, List<PopulationFolderBase> ___populations)
        {
            if (!ForestMineChunk(chunk, out var stream, out var floor)) return;
            foreach (var folder in ___populations)
            {
                var population = folder ? folder.Population : null;
                if (population == null || !population.Definition || population.Definition.IsCreature) continue;
                population.NewEntitySpawned -= ForestOreRegrown;
                population.NewEntitySpawned += ForestOreRegrown;
            }
            SeatForestDeposits(stream, floor);
            try { SeatCavePlants(stream); }
            catch (Exception ex) { MelonLogger.Warning($"FOREST_CAVE_PLANTS_FAILED layer={stream.LayerIdentifier} {ex}"); }
        }

        // Kinematic cave grass and ripe mushrooms can lose their original footing
        // when a pooled prop is cleared from a route. Leave harvested, stored,
        // parented and loose pickups alone. Natural wall growth is valid too.
        static void SeatCavePlants(CaveLayerStreamer stream)
        {
            var gen = stream.Generator;
            if (!gen || !stream.Chunk) return;
            var hits = new RaycastHit[24];
            var overlaps = new Collider[24];
            bool Rock(Collider c) => c.GetComponent<MarchingCubesChunkDisplay>() && c.transform.IsChildOf(gen.transform);
            bool Rooted(Vector3 p, Vector3 up)
            {
                int count = Physics.RaycastNonAlloc(p+up*.12f,-up,hits,.24f,~0,QueryTriggerInteraction.Ignore);
                for (int i=0;i<count;i++)
                    if (Rock(hits[i].collider) || hits[i].collider.GetComponentInParent<Alta.Static.StaticEnvironmentPieceInstance>()) return true;
                return false;
            }
            bool Clear(Transform t, Vector3 centre, bool planting)
            {
                int count = Physics.OverlapSphereNonAlloc(centre,.095f,overlaps,~0,QueryTriggerInteraction.Ignore);
                for (int i=0;i<count;i++)
                {
                    var c = overlaps[i];
                    if (c.transform.IsChildOf(t)) continue;
                    if (planting || Rock(c) || c.GetComponentInParent<Alta.Static.StaticEnvironmentPieceInstance>()) return false;
                }
                return count<overlaps.Length;
            }

            Physics.SyncTransforms();
            int adjusted=0, skipped=0;
            foreach (var e in stream.Chunk.Entities.Entities.ToArray())
            {
                if (!e || !e.Prefab || e.IsBeingDestroyed) continue;
                uint hash = e.Prefab.Hash;
                if (hash != 63846 && hash != 61658 && hash != 61666) continue;
                var t = e.transform;
                if (e.Parent || e.ChunkingParent || t.parent || !e.TryGetComponent<Rigidbody>(out var body) || !body.isKinematic ||
                    (e.TryGetComponent<Pickup>(out var pickup) && pickup.IsDocked)) continue;
                var p = t.position;
                if ((Rooted(p,t.up) || Rooted(p,Vector3.up)) && Clear(t,p+t.up*.21f,false)) continue;
                bool found = false;
                // A tiny ledge or a removed rock can leave the original cluster well above the floor.
                // Keep the short search first. Only expand when the whole pocket is obstructed.
                for (int i=0;i<224;i++)
                {
                    float angle=i*2.39996323f;
                    float radius=i<48 ? .36f*Mathf.Sqrt(i) : 2.5f + (i-48)*.072f;
                    var at = p + new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*radius;
                    at.y = i<48 ? p.y+1.3f : stream.transform.position.y-.05f;
                    int n=Physics.RaycastNonAlloc(at,Vector3.down,hits,i<48 ? 3.8f : 14.8f,~0,QueryTriggerInteraction.Ignore);
                    float best=float.PositiveInfinity;
                    Vector3 foot=default;
                    for (int j=0;j<n;j++)
                    {
                        var h=hits[j];
                        if (h.distance>=best || h.normal.y<.72f || !Rock(h.collider)) continue;
                        best=h.distance;
                        foot=h.point;
                    }
                    if (float.IsInfinity(best) || !stream.Chunk.Bounds.Contains(foot) || !Clear(t,foot+Vector3.up*.21f,true)) continue;
                    var turn=Quaternion.Euler(0,t.eulerAngles.y,0);
                    t.SetPositionAndRotation(foot,turn);
                    body.position=foot;
                    body.rotation=turn;
                    if (stream.Chunk.Players.Count>0) e.ForcePositionSync();
                    adjusted++;
                    found=true;
                    break;
                }
                if (!found) skipped++;
            }
            if (adjusted>0) Physics.SyncTransforms();
            if (adjusted+skipped>0) MelonLogger.Msg($"FOREST_CAVE_PLANTS layer={stream.LayerIdentifier} adjusted={adjusted} skipped={skipped}");
        }

        static void ForestOreRegrown(PopulationSample population, NetworkEntity root)
        {
            if (!root || root.IsBeingDestroyed || !root.Prefab ||
                !ForestMineChunk(population.Chunk, out var stream, out var floor)) return;
            if (!ForestDeposit(root.Prefab.Hash) && !root.GetComponent<Alta.Caves.Displays.ClusterGenerator>()) return;
            SeatForestDeposits(stream, floor, root);
        }

        static void SeatForestDeposits(CaveLayerStreamer stream, DepthsFloor floor, NetworkEntity cluster = null)
        {
            try
            {
                var gen = floor != null ? floor.Generator : stream.Generator;
                if (!gen || stream.Chunk == null || !NetworkSceneManager.IsServer) return;
                var entities = cluster ? cluster.Children.Concat(new[] {cluster}) : stream.Chunk.Entities.Entities;
                var deposits = entities.Where(e => e && !e.IsBeingDestroyed &&
                    e.Prefab && ForestDeposit(e.Prefab.Hash)).OrderBy(e => e.transform.position.x)
                    .ThenBy(e => e.transform.position.z).ThenBy(e => e.Prefab.Hash).ToArray();
                if (deposits.Length == 0) return;
                Physics.SyncTransforms();
                var seats = new ForestOreSeats(gen, stream, floor);
                int adjusted = 0, relocated = 0, unresolved = 0;
                foreach (var deposit in deposits)
                {
                    var t = deposit.transform;
                    var body = deposit.GetComponent<Rigidbody>();
                    if (body && !body.isKinematic) continue;
                    var from = t.position;
                    uint hash = deposit.Prefab.Hash;
                    // Healthy native clusters can be close-packed and tilted. Do not
                    // rearrange them just because a neighbouring entity loaded later.
                    if (seats.SupportedHere(from, hash, t)) continue;
                    if (!seats.Find(from, hash, t, out var point))
                    {
                        unresolved++;
                        continue;
                    }
                    if (DistanceXZ(point, from) > .05f) relocated++;
                    var rotation = Quaternion.Euler(0f, t.eulerAngles.y, 0f);
                    t.SetPositionAndRotation(point, rotation);
                    if (body)
                    {
                        body.position = point;
                        body.rotation = rotation;
                    }
                    if (stream.Chunk.Players.Count > 0) deposit.ForcePositionSync();
                    adjusted++;
                }
                if (adjusted > 0) Physics.SyncTransforms();
                string label = floor == null ? "layer=" + stream.LayerIdentifier : "floor=" + DepthsFloorNumber(floor.Id);
                if (!cluster || unresolved > 0)
                    MelonLogger.Msg($"FOREST_DEPTHS_DEPOSITS {label} checked={deposits.Length} adjusted={adjusted} relocated={relocated} unresolved={unresolved}");
            }
            catch (Exception ex) { MelonLogger.Warning($"FOREST_DEPTHS_DEPOSITS_FAILED layer={stream.LayerIdentifier} {ex}"); }
        }

        static bool TrySeatDepthsReward(DepthsFloor floor, Vector3 support, uint hash, ref Quaternion rotation)
        {
            if (floor == null || !floor.Streamer || !floor.Generator || !ForestDeposit(hash)) return false;
            Physics.SyncTransforms();
            var seats = new ForestOreSeats(floor.Generator, floor.Streamer, floor);
            if (!seats.Find(support, hash, null, out var point) || Mathf.Abs(point.y - support.y) > .025f) return false;
            rotation = Quaternion.Euler(0f, rotation.eulerAngles.y, 0f);
            return true;
        }

        sealed class ForestOreSeats
        {
            readonly MeshCollider[] rock;
            readonly MeshCollider well;
            readonly GenerationBase gen;
            readonly DepthsFloor floor;
            readonly Bounds bounds;
            readonly float top;
            readonly Collider[] overlaps = new Collider[48];
            readonly List<(Vector3 Point, float Radius)> occupied = new List<(Vector3, float)>();
            static readonly Vector3[] sides = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };

            internal ForestOreSeats(GenerationBase generator, CaveLayerStreamer stream, DepthsFloor layer)
            {
                gen = generator;
                floor = layer;
                top = stream.transform.position.y;
                bounds = stream.Chunk.Bounds;
                rock = gen.GetComponentsInChildren<MarchingCubesChunkDisplay>()
                    .Select(d => d.GetComponent<MeshCollider>()).Where(c => c && c.enabled && c.sharedMesh).ToArray();
                if (floor != null && floor.Well)
                    well = floor.Well.Find("Well floor")?.GetComponent<MeshCollider>();
            }

            static bool OnPassage(Vector2 p, Vector2 anchor, Vector2 dir, float start, float end)
            {
                var delta = p - anchor;
                var along = Vector2.Dot(dir,delta);
                return along > start && along < end && Mathf.Abs(dir.x * delta.y - dir.y * delta.x) < 2.05f;
            }

            bool Passage(Vector3 guess)
            {
                if (guess.y < top - 22f) return false;
                var p = new Vector2(guess.x, guess.z);
                return OnPassage(p, gen.Entrance, gen.EntranceDirection, -11, 35) ||
                    (floor != null && floor.HasExit && OnPassage(p, floor.Exit, floor.ExitDirection, -23, 1));
            }

            static float Radius(uint hash) => hash == LargeMythrilBoulder ? .73f : hash == GoldBoulder ? .60f :
                DepthsOreBoulders.Contains(hash) ? .53f : .39f;

            // The pivot belongs on the rock. Allow normal geological tilt, and check
            // the exposed core against this layer's stone rather than temporary actors,
            // tools or neighbouring ore. The same site must remain stable after reload.
            internal bool SupportedHere(Vector3 p, uint hash, Transform self)
            {
                if (self.up.y < .78f || Passage(p) || !bounds.Contains(p)) return false;
                bool camp = p.y < top - 22f;
                if (camp && !well) return false;
                var down = new Ray(p + Vector3.up*.8f, Vector3.down);
                bool supported = false;
                if (camp)
                    supported = well.Raycast(down, out var hit, .88f) && Mathf.Abs(hit.point.y - p.y) <= .024f;
                else
                    foreach (var mesh in rock)
                        if (mesh.Raycast(down, out var h, .88f) && h.normal.y >= .59f && Mathf.Abs(h.point.y - p.y) <= .024f)
                        { supported = true; break; }
                if (!supported) return false;
                float radius = Radius(hash);
                float core = radius*.59f;
                int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up*(core+.14f),
                    p + Vector3.up*(core+.38f), core, overlaps, ~0, QueryTriggerInteraction.Ignore);
                if (n == overlaps.Length) return false;
                for (int i=0; i<n; i++)
                    if ((overlaps[i] is MeshCollider c && (c == well || Array.IndexOf(rock,c) >= 0)) ||
                        overlaps[i].GetComponentInParent<Alta.Static.StaticEnvironmentPieceInstance>()) return false;
                occupied.Add((p,radius));
                return true;
            }

            // Ore roots are ground pivots with a small amount of rock below them. Use the
            // native upright collider footprint, including the larger mythril variant.
            internal bool Find(Vector3 from, uint hash, Transform self, out Vector3 point)
            {
                point = default;
                bool camp = from.y < top - 22f;
                if (camp ? !well : rock.Length == 0) return false;
                float radius = Radius(hash);
                float height = hash == LargeMythrilBoulder ? 1.45f : hash == CopperBoulder ? 1.22f :
                    hash == GoldBoulder ? .72f : 1.02f;
                // Keep each cluster near its native site. Spiral out only for an obstructed
                // or unsupported original. New rewards must fit the selected site exactly.
                int count = self ? 868 : 1;
                for (int i = 0; i < count; i++)
                {
                    var guess = from;
                    if (i > 0)
                    {
                        float angle = i * 2.39996323f;
                        float distance = i <= 64 ? .37f * Mathf.Sqrt(i) : 2.96f + (i-64)*.067f;
                        guess += new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle)) * distance;
                        // A narrow ledge can be several metres above the open chamber.
                        if (i > 125 && !camp) guess.y = top - 10.5f;
                    }
                    if (Passage(guess)) continue;
                    if (!Ground(guess, camp, out var hit) || !bounds.Contains(hit.point)) continue;
                    var at = hit.point;
                    if (!Available(at, radius, height, self) || !Supported(at, hit.collider, radius) ||
                        !Accessible(at, hit.collider, radius, self)) continue;
                    point = at;
                    occupied.Add((at, radius));
                    return true;
                }
                return false;
            }

            bool Ground(Vector3 guess, bool camp, out RaycastHit best)
            {
                best = default;
                var ray = new Ray(guess + Vector3.up * 3f, Vector3.down);
                if (camp) return well.Raycast(ray, out best, 5f) && best.normal.y > .94f;
                float distance = 6.5f;
                foreach (var mesh in rock)
                {
                    if (!mesh.Raycast(ray, out var hit, distance)) continue;
                    best = hit;
                    distance = hit.distance;
                }
                return best.normal.y >= .8f && best.point.y > top-14.8f;
            }

            bool Available(Vector3 at, float radius, float height, Transform self)
            {
                // Protect already chosen sites even before Unity updates its broad phase.
                foreach (var other in occupied)
                {
                    float space = radius + other.Radius;
                    if ((at - other.Point).sqrMagnitude < space*space) return false;
                }
                // A rounded base can sit on sloping rock without the four corners
                // of a bounding box forcing an otherwise unnecessary relocation.
                float centre = radius+.14f;
                int n = Physics.OverlapCapsuleNonAlloc(at + Vector3.up*centre,
                    at + Vector3.up*Mathf.Max(centre,height-radius), radius, overlaps, ~0, QueryTriggerInteraction.Ignore);
                return Free(n, self);
            }

            bool Free(int n, Transform self)
            {
                if (n == overlaps.Length) return false;
                for (int i=0; i<n; i++)
                    if (!self || !overlaps[i].transform.IsChildOf(self)) return false;
                return true;
            }

            static bool Supported(Vector3 at, Collider mesh, float radius)
            {
                foreach (var side in sides)
                {
                    var ray = new Ray(at + side * (.72f * radius) + Vector3.up * .28f, Vector3.down);
                    if (!mesh.Raycast(ray, out var h, .55f) || h.normal.y < .62f) return false;
                }
                return true;
            }

            bool Accessible(Vector3 at, Collider mesh, float radius, Transform self)
            {
                foreach (var side in sides)
                {
                    var ray = new Ray(at + side * (radius + .5f) + Vector3.up * .62f, Vector3.down);
                    if (!mesh.Raycast(ray, out var h, 1.18f) || h.normal.y < .68f) continue;
                    var p = h.point;
                    int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up*.48f, p + Vector3.up*1.53f,
                        .29f, overlaps, ~0, QueryTriggerInteraction.Ignore);
                    if (Free(n,self)) return true;
                }
                return false;
            }
        }
#endif
    }
}
