#if !FOREST_CLIENT
using Alta.Caves;
using Alta.Chunks;
using Alta.Intelligence;
using Alta.Networking;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Main-thread physics queries. Keep the buffers separate from the forest
        // surface checks, since a cave floor and its walls share one collider.
        static readonly RaycastHit[] caveMobHits = new RaycastHit[24];
        static readonly Collider[] caveMobOverlaps = new Collider[24];

        static CaveLayerStreamer CaveMobLayer(Chunk chunk)
        {
            if (!(chunk is CaveLayerChunk cave)) return null;
            var layer = cave.ProceduralStreamer as CaveLayerStreamer;
            return OurDepths(layer) || OurCave(layer) ? layer : null;
        }

        // The Thorncannon antlers fan outward above shoulder height. Keep
        // the normal footprint on slopes and test just the crown for rock.
        // This is clearance for scenery, never a damage or contact collider.
        static readonly Vector3 wardenCrownCenter = new Vector3(0,4.1f,0);
        static readonly Vector3 wardenCrownExtent = new Vector3(2.26f,1.13f,2.26f);
        static bool HasWardenCrown(uint hash) => mineWardenPrefab && hash==mineWardenPrefab.Hash;

        static void CaveMobSize(uint hash, out float radius, out float height)
        {
            bool tall = hash == 27128 || hash == 41172 || IsDepthsLeaderHash(hash); // Redwood Gotera and Large Turabada
            bool small = hash == DepthsSpriggullHash || hash == 63878;
            bool warden = HasWardenCrown(hash);
            radius = warden ? .85f : tall ? .59f : small ? .31f : .45f;
            height = warden ? 5.20f : tall ? 2.95f : small ? 1.35f : 2.05f;
        }

        // A navmesh centroid can be on top of scenery, inside a prop, or
        // above a void after the passage was cleared. Only accept this layer's
        // actual cave rock. Do not use a neighbouring cave, an ore pile or a mob.
        static bool CaveMobRock(Transform owner, Vector3 at, float reach, out Vector3 foot)
        {
            foot = default;
            int count = Physics.RaycastNonAlloc(at + Vector3.up*reach, Vector3.down, caveMobHits,
                2f*reach, ~0, QueryTriggerInteraction.Ignore);
            if (count == caveMobHits.Length) return false;
            float nearest = float.PositiveInfinity;
            for (int i=0; i<count; i++)
            {
                var h = caveMobHits[i];
                if (h.distance >= nearest || h.normal.y < .68f || !h.collider.transform.IsChildOf(owner)
                    || !h.collider.GetComponent<MarchingCubesChunkDisplay>()) continue;
                foot = h.point;
                nearest = h.distance;
            }
            return !float.IsInfinity(nearest);
        }

        static bool CaveMobFooting(CaveLayerStreamer layer, Vector3 at, uint hash, bool flyer,
            NetworkEntity ignore, out Vector3 foot)
        {
            foot = default;
            if (!layer || !layer.Generator || !FiniteScenery(at)) return false;
            SyncCreaturePhysics();
            var owner = layer.Generator.transform;
            if (!CaveMobRock(owner, at, .85f, out foot)) return false;
            float depth = layer.transform.position.y - foot.y;
            if (depth < -.05f || depth > CaveSettings<GeneralSettings>.Instance.HeightSeparation) return false;
            CaveMobSize(hash, out float radius, out float height);
            float r = radius*.85f;
            if (!CaveMobRock(owner,foot+Vector3.right*r,.43f,out _) ||
                !CaveMobRock(owner,foot-Vector3.right*r,.43f,out _) ||
                !CaveMobRock(owner,foot+Vector3.forward*r,.43f,out _) ||
                !CaveMobRock(owner,foot-Vector3.forward*r,.43f,out _)) return false;
            // Keep the shaft to an airborne spawn clear as well.
            int n = Physics.OverlapCapsuleNonAlloc(foot+Vector3.up*(radius+.21f),
                foot+Vector3.up*((flyer ? 5f : height+.15f)-radius), radius,
                caveMobOverlaps, ~0, QueryTriggerInteraction.Ignore);
            if (n == caveMobOverlaps.Length) return false;
            for (int i=0; i<n; i++)
                if (!ignore || !caveMobOverlaps[i].transform.IsChildOf(ignore.transform)) return false;
            if (HasWardenCrown(hash))
            {
                n = Physics.OverlapBoxNonAlloc(foot+wardenCrownCenter+Vector3.up*.08f,wardenCrownExtent,
                    caveMobOverlaps,Quaternion.identity,~0,QueryTriggerInteraction.Ignore);
                if (n == caveMobOverlaps.Length) return false;
                for (int i=0; i<n; i++)
                {
                    var c = caveMobOverlaps[i];
                    if (c && (!ignore || !c.transform.IsChildOf(ignore.transform)) &&
                        c.GetComponent<MarchingCubesChunkDisplay>()) return false;
                }
            }
            return true;
        }

        static NetworkEntity CaveMobOwner(Rigidbody body)
        {
            // Both sets of custom caves begin at or below world height zero.
            if (!body || body.position.y > 3f) return null;
            var entity = body.GetComponentInParent<NetworkEntity>();
            if (!entity || !CaveMobLayer(entity.Chunk)) return null;
            return entity.PrefabRoot ? entity.PrefabRoot : entity;
        }

        // Walker.Start otherwise snaps to the nearest point on ANY loaded
        // graph. A cave has its own graph, with other floors very close by.
        static bool StartForestCaveWalker(Rigidbody body)
        {
            var mob = CaveMobOwner(body);
            if (!mob) return false;
            uint hash = mob.Prefab ? mob.Prefab.Hash : 0;
            if (hash == DepthsSpriggullHash) return true;
            var layer = CaveMobLayer(mob.Chunk);
            var at = body.transform.position;
            if (CaveMobFooting(layer, at, hash, false, mob, out var foot))
                body.transform.position = foot + Vector3.up*.04f;
            return true;
        }

        static bool CaveMobObstacle(Collider c, NetworkEntity mob)
        {
            if (!c || c.transform.IsChildOf(mob.transform)) return false;
            if (c is MeshCollider && c.GetComponent<MarchingCubesChunkDisplay>()) return true;
            // Leave actor-to-actor avoidance and movable items to native physics.
            // A player's body, hands and held or worn items are kinematic or have no
            // rigidbody at all. Counting them as walls stopped every cave creature just
            // short of the player, so no attack could ever land.
            if (c.GetComponentInParent<Agent>() || c.GetComponentInParent<PlayerController>() || c.GetComponentInParent<Player>() ||
                c.GetComponentInParent<Pickup>()) return false;
            var rb = c.attachedRigidbody;
            return !rb || rb.isKinematic;
        }

        // A sweep that starts inside a collider reports it at distance zero with a zero
        // point. Treating that as a wall in every direction would pin the creature for good,
        // so let it walk out; the torso ray still stops it at real rock ahead.
        static bool CaveMobStartsInside(RaycastHit h) => h.distance <= 0f && h.point == Vector3.zero;

        static float CaveMobSweep(NetworkEntity mob, Vector3 at, Vector3 delta,
            float radius, float height, out Vector3 normal)
        {
            normal = Vector3.zero;
            float distance = delta.magnitude;
            if (distance < .0001f) return distance;
            var direction = delta/distance;
            const float skin = .025f;
            int count = Physics.CapsuleCastNonAlloc(at+Vector3.up*(radius+.25f),
                at+Vector3.up*(height-radius),radius,direction,caveMobHits,
                distance+skin,~0,QueryTriggerInteraction.Ignore);
            if (count == caveMobHits.Length) return 0;
            float limit = distance;
            for (int i=0; i<count; i++)
            {
                var h = caveMobHits[i];
                if (CaveMobStartsInside(h) || h.distance >= limit+skin || h.normal.y > .59f ||
                    Vector3.Dot(h.normal,direction) >= -.001f || !CaveMobObstacle(h.collider,mob)) continue;
                normal = h.normal;
                limit = Mathf.Max(0,h.distance-skin);
            }
            // A wide sweep above the head keeps the outer branches clear
            // while walking or sliding under the cave shell. Avoid blocking
            // movement against players, escorts or pickups overhead.
            if (limit > 0 && mob.Prefab && HasWardenCrown(mob.Prefab.Hash))
            {
                count = Physics.BoxCastNonAlloc(at+wardenCrownCenter,wardenCrownExtent,direction,
                    caveMobHits,Quaternion.identity,limit+skin,~0,QueryTriggerInteraction.Ignore);
                if (count == caveMobHits.Length) return 0;
                for (int i=0; i<count; i++)
                {
                    var h = caveMobHits[i];
                    if (CaveMobStartsInside(h) || h.distance >= limit+skin || Vector3.Dot(h.normal,direction) >= -.001f ||
                        !h.collider || !h.collider.GetComponent<MarchingCubesChunkDisplay>()) continue;
                    normal = h.normal;
                    limit = Mathf.Max(0,h.distance-skin);
                }
            }
            // One triangle mesh can contain both a ramp and a wall. A capsule
            // brushing the ramp can mask the wall in the sweep, and a sweep
            // starting in contact can miss that mesh altogether. Check a
            // torso-height line even on short steps, with a body's clearance
            // ahead. These queries run only for moving forest cave actors.
            if (limit > 0)
            {
                count = Physics.RaycastNonAlloc(at+Vector3.up, direction, caveMobHits,
                    limit+radius+skin, ~0, QueryTriggerInteraction.Ignore);
                if (count == caveMobHits.Length) return 0;
                for (int i=0; i<count; i++)
                {
                    var h = caveMobHits[i];
                    if (h.distance >= limit+radius+skin || !CaveMobObstacle(h.collider,mob)) continue;
                    normal = h.normal;
                    limit = Mathf.Max(0,h.distance-radius-skin);
                }
            }
            return limit;
        }

        // Cover both native walker paths, after steering and navmesh clamping.
        // Sweep the whole move, not just the endpoint. A second sweep permits
        // sliding along a wall without cutting the corner of the next one.
        static bool CaveMobMove(Rigidbody body, Vector3 target, out Vector3 allowed)
        {
            allowed = target;
            var mob = CaveMobOwner(body);
            if (!mob) return false;
            var at = body.position;
            var delta = target-at;
            // Let gravity and FindGround settle an idle body. Upward moves
            // still need the sweep, even with no horizontal component.
            if (delta.y <= 0 && delta.x*delta.x+delta.z*delta.z < 1e-9f) return true;
            uint hash = mob.Prefab ? mob.Prefab.Hash : 0;
            if (hash == 17772 && mob.GetComponentInChildren<Phantom>() is Phantom phantom && !phantom.IsMaterialized) return true;
            if ((hash == StockWyrmHash || hash == StockCrystalWyrmHash || hash == FireWyrmHash ||
                hash == GreenWyrmHash || hash == PurpleWyrmHash) &&
                mob.GetComponentInChildren<Wyrm>() is Wyrm wyrm && wyrm.Body && !wyrm.Body.gameObject.activeSelf) return true;
            CaveMobSize(hash,out float radius,out float height);
            float free = CaveMobSweep(mob,at,delta,radius,height,out var wall);
            if (free >= delta.magnitude) return true;
            allowed = at + delta.normalized*free;
            var flat = new Vector3(wall.x,0,wall.z);
            if (flat.sqrMagnitude < .01f) return true;
            var slide = Vector3.ProjectOnPlane(target-allowed,flat);
            float side = CaveMobSweep(mob,allowed,slide,radius,height,out _);
            if (side > .0001f)
            {
                // MovePosition sends a single displacement, so the chord must
                // also clear any corner between the two swept segments.
                var chord = allowed-at + slide.normalized*side;
                float chordFree = CaveMobSweep(mob,at,chord,radius,height,out _);
                allowed = at + chord.normalized*chordFree;
            }
            return true;
        }
    }
}
#endif
