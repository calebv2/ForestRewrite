using System.Collections.Generic;
using System.Linq;
using Alta.Caves;
using Alta.Static;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // The rock mesh is carved before the native prop pass. On some seeds a
        // pooled boulder, crystal or tree then occupies the entire descent. Protect
        // a walking lane on each half, even if the neighbour hasn't streamed in.
        static void ClearDepthsPassages(DepthsFloor floor)
        {
            var gen = floor.Generator;
            var meshes = gen.GetComponentsInChildren<MarchingCubesChunkDisplay>()
                .Select(d => d.GetComponent<MeshCollider>()).Where(c => c && c.enabled && c.sharedMesh).ToArray();
            if (meshes.Length == 0) return;
            Physics.SyncTransforms();
            var pieces = new HashSet<StaticEnvironmentPieceInstance>();
            float top = floor.Streamer.transform.position.y;
            var overlaps = new Collider[48];
            void Protect(Vector2 centre, Vector2 direction, int first, int last)
            {
                var f = direction.normalized;
                var side = new Vector2(-f.y,f.x);
                for (int i = first; i <= last; i++)
                for (int lane = -1; lane <= 1; lane++)
                {
                    var at = centre + f*i + side*(lane*.84f);
                    var probe = new Ray(new Vector3(at.x, top+.25f, at.y), Vector3.down);
                    foreach (var mesh in meshes)
                    {
                        if (!mesh.Raycast(probe,out var hit,15.35f) || hit.normal.y < .38f) continue;
                        // Follow the slope, keeping low floor dressing in place.
                        int count = Physics.OverlapCapsuleNonAlloc(hit.point+Vector3.up*.89f,
                            hit.point+Vector3.up*1.48f,.59f,overlaps,~0,QueryTriggerInteraction.Ignore);
                        for (int k = 0; k < count; k++)
                        {
                            var col = overlaps[k];
                            if (col == mesh) continue;
                            var piece = col.GetComponentInParent<StaticEnvironmentPieceInstance>();
                            if (piece != null) pieces.Add(piece);
                        }
                    }
                }
            }
            Protect(gen.Entrance, gen.EntranceDirection, -11, 35);
            if (floor.HasExit) ProtectDepthsInterior(floor, meshes, pieces);
            if (floor.HasExit) Protect(floor.Exit, floor.ExitDirection, -23, 0);
            // Leave pool ownership and all persistent entities alone. The native
            // pool reactivates each piece when it uses it at a different site.
            foreach (var piece in pieces) if (piece) piece.gameObject.SetActive(false);
            FitDepthsApproach(floor, meshes);
            if (pieces.Count > 0)
                MelonLogger.Msg($"FOREST_DEPTHS_PASSAGE floor={DepthsFloorNumber(floor.Id)} propsCleared={pieces.Count}");
        }

        // Native carving can leave a steep lip where the room meets the ramp.
        // Span it with a single smooth collision plane and a visible planked deck.
        static void FitDepthsApproach(DepthsFloor floor, MeshCollider[] meshes)
        {
            const string name = "Descent footbridge";
            var root = floor.Generator.transform;
            if (!floor.HasExit || root.Find(name) || floor.ExitDirection.sqrMagnitude < .5f) return;
            var dir = floor.ExitDirection.normalized;
            var f = new Vector3(dir.x,0,dir.y);
            var origin = new Vector3(floor.Exit.x, floor.Streamer.transform.position.y + .2f, floor.Exit.y);
            bool Surface(float distance, out Vector3 p)
            {
                p = default;
                float best = 15.25f;
                foreach (var mesh in meshes)
                {
                    if (!mesh.Raycast(new Ray(origin-f*distance,Vector3.down),out var r,best) || r.normal.y < .45f) continue;
                    p = r.point;
                    best = r.distance;
                }
                return best < 15.25f;
            }
            if (!Surface(17.65f,out var high) || !Surface(10.95f,out var low)) return;
            float drop = high.y - low.y;
            if (drop < 2.35f || drop > 5.25f) return;
            high += Vector3.up*.08f;
            low += Vector3.up*.08f;
            var hinge = high + f * 1.22f;
            var side = Vector3.Cross(Vector3.up,f);
            for (int i=0;i<=12;i++)
            {
                var at = Vector3.Lerp(hinge,low,i/12f);
                for (int k=-1;k<=1;k++)
                {
                    var ray = new Ray(at+side*k*.55f+Vector3.up*.14f,Vector3.up);
                    foreach (var mesh in meshes) if (mesh.Raycast(ray,out _,1.92f)) return;
                }
            }
            var deck = new GameObject(name).transform;
            deck.SetParent(root,false);
            void Span(Vector3 a,Vector3 b)
            {
                float length = (b-a).magnitude;
                var rot = Quaternion.LookRotation(b-a,Vector3.up);
                var board = new GameObject("Descent deck");
                board.layer = meshes[0].gameObject.layer;
                board.transform.SetParent(deck,false);
                board.transform.SetPositionAndRotation((a+b)*.5f,rot);
                var col = board.AddComponent<BoxCollider>();
                col.size = new Vector3(2f,.18f,length+.05f);
                col.center = Vector3.down*.09f;
#if FOREST_CLIENT
                LoadRouteMaterials();
                int boards = Mathf.CeilToInt(length/.35f);
                for (int i=0;i<boards;i++)
                {
                    var point = Vector3.Lerp(a,b,(i+.5f)/boards) - rot*Vector3.up*.072f;
                    RoutePiece(board.transform,"Tread",point,rot,new Vector3(2.05f,.15f,length/boards-.012f),routeTimber);
                }
                for (int k=-1;k<=1;k+=2)
                    RoutePiece(board.transform,"Stringer",board.transform.position+rot*new Vector3(k*.8f,-.21f,0),
                        rot,new Vector3(.16f,.19f,length+.16f),routeTimber);
#endif
            }
            Span(high,hinge);
            Span(hinge,low);
            MelonLogger.Msg($"FOREST_DEPTHS_FOOTBRIDGE floor={DepthsFloorNumber(floor.Id)} drop={drop:F2}");
        }

        // Find one route along the native cave floor between the two ramps.
        // Prefer open ground. Where the only way through clips a pooled prop,
        // keep a lane open without removing saved structures or mineral deposits.
        static void ProtectDepthsInterior(DepthsFloor floor, MeshCollider[] rock,
            HashSet<StaticEnvironmentPieceInstance> pieces)
        {
            var gen = floor.Generator;
            var entry = gen.Entrance + gen.EntranceDirection.normalized*21;
            var goal = floor.Exit - floor.ExitDirection.normalized*19;
            const float step = 1.25f;
            float top = floor.Streamer.transform.position.y;
            var cells = new Dictionary<Vector2Int,Vector3>();
            var prev = new Dictionary<Vector2Int,Vector2Int>();
            var open = new SortedSet<(float rank,int x,int z)>();
            var cost = new Dictionary<Vector2Int,float>();
            var done = new HashSet<Vector2Int>();
            var overlaps = new Collider[32];
            Vector3 Foot(Vector2Int cell)
            {
                if (cells.TryGetValue(cell,out var foot)) return foot;
                var q = entry + new Vector2(cell.x,cell.y)*step;
                var ray = new Ray(new Vector3(q.x,top-.05f,q.y),Vector3.down);
                foot = Vector3.positiveInfinity;
                foreach (var mesh in rock)
                {
                    if (!mesh.Raycast(ray,out var h,14.8f) || h.normal.y < .52f) continue;
                    bool clear = true;
                    var up = new Ray(h.point + Vector3.up*.14f,Vector3.up);
                    foreach (var ceiling in rock)
                        if (ceiling.Raycast(up,out _,1.95f)) { clear=false; break; }
                    if (clear) { foot = h.point; break; }
                }
                return cells[cell] = foot;
            }
            int Blockers(Vector3 foot)
            {
                return Physics.OverlapCapsuleNonAlloc(foot+Vector3.up*.89f,foot+Vector3.up*1.48f,
                    .52f,overlaps,~0,QueryTriggerInteraction.Ignore);
            }
            var start = Vector2Int.zero;
            if (float.IsInfinity(Foot(start).x)) return;
            cost.Add(start,0);
            open.Add((0,0,0));
            while (open.Count>0 && done.Count<12000)
            {
                var next = open.Min; open.Remove(next);
                var cell = new Vector2Int(next.x,next.z);
                if (!done.Add(cell)) continue;
                var p = Foot(cell);
                if (Vector2.Distance(goal,new Vector2(p.x,p.z)) < 2)
                {
                    void Reserve(Vector3 at)
                    {
                        int count = Blockers(at);
                        for (int k=0;k<count;k++)
                        {
                            var piece = overlaps[k].GetComponentInParent<StaticEnvironmentPieceInstance>();
                            if (piece) pieces.Add(piece);
                        }
                    }
                    while (cell!=start)
                    {
                        var prior = prev[cell];
                        var before = Foot(prior);
                        Reserve(p);
                        Reserve((before+p)*.5f);
                        cell = prior;
                        p = before;
                    }
                    return;
                }
                for (int x=-1;x<=1;x++)
                for (int z=-1;z<=1;z++)
                {
                    var adjacent = cell + new Vector2Int(x,z);
                    if (done.Contains(adjacent)) continue;
                    var q = Foot(adjacent);
                    if (float.IsInfinity(q.x) || Mathf.Abs(q.y-p.y)>1.48f) continue;
                    float path = cost[cell]+Vector3.Distance(q,p);
                    bool known = cost.TryGetValue(adjacent,out float best);
                    if (known && path>=best) continue;
                    if (Blockers(q)>0) path+=3;
                    if (known && path>=best) continue;
                    cost[adjacent]=path;
                    prev[adjacent]=cell;
                    float score = path + 1.6f*Vector2.Distance(goal,new Vector2(q.x,q.z));
                    open.Add((score,adjacent.x,adjacent.y));
                }
            }
        }
    }
}

