#if FOREST_CLIENT
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Alta.Caves;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static Material routeTimber, routeAmber, routeBlue, routeStone;
        static readonly Dictionary<PrimitiveType, Mesh> routeShapes = new Dictionary<PrimitiveType, Mesh>();

        static Material RouteFinish(string name, Color color, float light = 0)
        {
            var shader = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            var m = new Material(shader) { name = name, color = color };
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", .13f);
            if (light > 0)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", color * light);
            }
            return m;
        }

        static void LoadRouteMaterials()
        {
            if (routeTimber != null) return;
            if (!routeTimber)
            {
                routeTimber = RouteFinish("Heartwood", new Color(.35f, .19f, .098f), .12f);
                routeStone = RouteFinish("Passage stone", new Color(.31f, .32f, .37f), .13f);
                routeAmber = RouteFinish("Honeycap glow", new Color(1, .43f, .085f), 1.9f);
                routeBlue = RouteFinish("Seal crystal", new Color(.12f, .62f, 1), 1.6f);
                var wood = HollowPrefab().GetComponentsInChildren<MeshRenderer>(true)
                    .FirstOrDefault(r => r.sharedMaterial != null && r.sharedMaterial.name == "Native planks");
                if (wood) routeTimber.mainTexture = wood.sharedMaterial.mainTexture;
            }
        }

        static GameObject RoutePiece(Transform root, string name, Vector3 center, Quaternion rotation, Vector3 size,
            Material mat, PrimitiveType shape = PrimitiveType.Cube)
        {
            if (!routeShapes.TryGetValue(shape, out var mesh) || !mesh)
            {
                var sample = GameObject.CreatePrimitive(shape);
                sample.SetActive(false);
                mesh = sample.GetComponent<MeshFilter>().sharedMesh;
                routeShapes[shape] = mesh;
                Object.Destroy(sample);
            }
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            go.transform.SetPositionAndRotation(center, rotation);
            go.transform.localScale = size;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        static Vector3 RouteVector(Vector2 v) => new Vector3(v.x, 0, v.y);

        static void ResetDepthsRoute(DepthsFloor floor)
        {
            if (floor == null) return;
            floor.Generation++;
            floor.EntranceAvailable = false;
            if (floor.RouteMarkers)
            {
                floor.RouteMarkers.gameObject.SetActive(false);
                Object.Destroy(floor.RouteMarkers.gameObject);
            }
            floor.PassageCover = null;
            floor.RouteMarkers = null;
            RefreshDepthsCover(floor.Id - 1);
        }

        // Probe the lower generator's own rock on both sides of the entrance.
        // A cover, the upper floor, a prop or a player cannot satisfy these tests.
        static bool HasDepthsRamp(DepthsFloor floor)
        {
            var gen = floor.Generator;
            var forward = RouteVector(gen.EntranceDirection).normalized;
            if (forward.sqrMagnitude < .5f) return false;
            var side = Vector3.Cross(Vector3.up, forward);
            var start = RouteVector(gen.Entrance) + Vector3.up * (floor.Streamer.transform.position.y + .5f);
            var terrain = gen.GetComponentsInChildren<MarchingCubesChunkDisplay>()
                .Select(d => d.GetComponent<MeshCollider>()).Where(c => c && c.enabled && !c.isTrigger && c.sharedMesh).ToArray();
            bool Ground(float along)
            {
                for (int lane = -1; lane <= 1; lane++)
                {
                    var ray = new Ray(start + forward * along + side * (lane * 1.25f), Vector3.down);
                    foreach (var mesh in terrain)
                        if (mesh.Raycast(ray, out var hit, 12f) && hit.normal.y > .38f) return true;
                }
                return false;
            }
            return (Ground(-3f) || Ground(-1f)) && (Ground(3f) || Ground(5f));
        }

        static async Task CheckDepthsEntrance(DepthsFloor floor, Func<bool> current)
        {
            try
            {
                for (int i = 0; i <= 16; i++)
                {
                    if (i > 0) await Task.Delay(500);
                    if (!current()) return;
                    Physics.SyncTransforms();
                    if (!HasDepthsRamp(floor)) continue;
                    floor.EntranceAvailable = true;
                    RefreshDepthsCover(floor.Id - 1);
                    return;
                }
                MelonLogger.Warning($"FOREST_DEPTHS_RAMP_MISSING floor={DepthsFloorNumber(floor.Id)} entrance={floor.Generator.Entrance}");
            }
            catch (Exception ex) { MelonLogger.Warning($"FOREST_DEPTHS_RAMP_CHECK_FAILED floor={DepthsFloorNumber(floor.Id)} {ex}"); }
        }

        static void RefreshDepthsCover(int id)
        {
            if (!depthsFloors.TryGetValue(id, out var floor) || !floor.PassageCover) return;
            bool open = depthsFloors.TryGetValue(id + 1, out var next) && next.EntranceAvailable
                && next.Generator != null && next.Streamer != null;
            bool needsCover = !open;
            if (floor.PassageCover.activeSelf != needsCover) floor.PassageCover.SetActive(needsCover);
        }

        // A local cover catches the player if networking is behind. No networked
        // props, navmesh changes or saves. The camp cut is a different opening
        // from the one leading onto its spiral staircase.
        static void MakeDepthsCover(DepthsFloor floor)
        {
            if (!floor.HasExit || floor.Id == DepthsId + DepthsFloors - 1) return;
            var p = PlanDepthsWellFor(floor);
            bool camp = IsDepthsCampId(floor.Id);
            var center = camp ? p.At(p.TrenchAngle, 11.95f, p.Floor) : RouteVector(p.Lc) + Vector3.up * (p.Top - 15);
            var forward = RouteVector(camp ? p.NextDirection : p.D);
            var turn = Quaternion.LookRotation(forward);
            var cover = new GameObject("Waiting for lower floor");
            floor.PassageCover = cover;
            cover.SetActive(false);
            cover.transform.SetParent(floor.RouteMarkers, false);
            cover.transform.SetPositionAndRotation(center, turn);
            var width = camp ? 5.92f : 10.5f;
            var length = camp ? 8.92f : 13f;
            // Make the flat collision surface first, so emergency support never
            // depends on a particular texture or decorative asset loading.
            var slab = cover.AddComponent<BoxCollider>();
            slab.size = new Vector3(width,.32f,length);
            slab.center = Vector3.down * .13f;
            var terrain = floor.Generator.GetComponentsInChildren<MeshCollider>(true).FirstOrDefault(c => !c.isTrigger);
            if (terrain) cover.layer = terrain.gameObject.layer;
            RefreshDepthsCover(floor.Id);
            LoadRouteMaterials();
            for (int k = 0; k < 7; k++)
            {
                float z = ((k + .5f) / 7 - .5f) * length;
                RoutePiece(cover.transform, "Stone seal", center + forward*z - Vector3.up*.17f, turn,
                    new Vector3(width, .39f, length/7-.018f), routeStone);
            }
            var crystal = center - forward * (length*.29f);
            for (int k = -1; k <= 1; k++)
            {
                float size = k == 0 ? .9f : .54f;
                RoutePiece(cover.transform, "Seal crystal", crystal + turn * new Vector3(k*.31f,size*.5f,0),
                    turn * Quaternion.Euler(0, 35, -k*22), new Vector3(.21f,size,.21f), routeBlue);
            }
        }

        static bool RouteFoot(DepthsFloor floor, Vector3 probe, float head, out Vector3 point)
        {
            point = default;
            var ray = new Vector3(probe.x, floor.Streamer.transform.position.y + .5f, probe.z);
            float best = 16;
            foreach (var hit in Physics.RaycastAll(ray,Vector3.down,16,~0,QueryTriggerInteraction.Ignore))
            {
                var t = hit.collider.transform;
                if (hit.distance >= best || hit.normal.y < .68f || !t.IsChildOf(floor.Generator.transform)
                    || (floor.Well && t.IsChildOf(floor.Well)) || t.IsChildOf(floor.RouteMarkers)) continue;
                point = hit.point; best = hit.distance;
            }
            return best < 16 && !Physics.CheckCapsule(point + Vector3.up*.32f,point + Vector3.up*head,.2f,~0,QueryTriggerInteraction.Ignore);
        }

        static void RouteMushrooms(Transform root, Vector3 p, Quaternion turn, int seed)
        {
            for (int k = 0; k < 3; k++)
            {
                float h = .16f + .05f * ((seed+2*k)%4);
                var at = p + turn * new Vector3(.21f*(k-1),0,Mathf.Sin(seed+k)*.14f);
                RoutePiece(root,"Stipe",at + Vector3.up*h*.4f,turn,new Vector3(.065f,h*1.2f,.065f),routeTimber);
                RoutePiece(root,"Honeycap",at + Vector3.up*h,turn*Quaternion.Euler(0,0,7*k-8),
                    new Vector3(h*.82f,h*.38f,h*.82f),routeAmber,PrimitiveType.Sphere);
            }
        }

        static bool PlaceRouteDetail(DepthsFloor f, bool up, int n)
        {
            var root = f.RouteMarkers;
            var d = RouteVector(up ? f.Generator.EntranceDirection : f.ExitDirection).normalized;
            if (d.sqrMagnitude < .5f) d = Vector3.forward;
            var right = Vector3.Cross(Vector3.up,d);
            var anchor = RouteVector(up ? f.Generator.Entrance : f.Exit);
            var turn = Quaternion.LookRotation(d);
            Vector3 foot = default, across = default;
            bool found = false, arch = false;
            float sign = 1;
            foreach (float along in new[]{0f,2f,-2f,4f,6f,-4f,8f})
            {
                var center = anchor + d * (up ? 6+along : -13-along);
                foreach (int side in new[]{1,-1})
                {
                    if (!RouteFoot(f, center + right * (side*2.35f),2.18f,out var p)) continue;
                    if (!found) { foot = p; sign = side; found = true; }
                    if (up && RouteFoot(f, center - right*(side*2.35f),2.18f,out var other)
                        && Mathf.Abs(p.y-other.y)<.85f)
                    {
                        var lintel = new Vector3(center.x, Mathf.Max(p.y,other.y)+2.78f,center.z);
                        if (Physics.CheckBox(lintel,new Vector3(2.6f,.38f,.22f),turn,~0,QueryTriggerInteraction.Ignore)) continue;
                        foot = p; across = other; arch = true; break;
                    }
                }
                if (arch || (found && !up)) break;
            }
            if (!found || (up && !arch)) return false;
            if (arch)
            {
                var crown = Mathf.Max(foot.y,across.y)+2.78f;
                foreach(var basePoint in new[]{foot,across})
                {
                    float height = crown-basePoint.y;
                    RoutePiece(root,"Gate upright",basePoint+Vector3.up*(height*.5f)+d*.24f,turn,new Vector3(.25f,height+.25f,.24f),routeTimber);
                    var braceDir = ((foot+across)*.5f-basePoint); braceDir.y = 0;
                    var brace = braceDir.normalized*.75f+Vector3.up*.76f;
                    var start = basePoint + d*.24f; start.y=crown-.8f;
                    RoutePiece(root,"Gate knee",start+brace*.5f,Quaternion.FromToRotation(Vector3.up,brace.normalized),
                        new Vector3(.155f,brace.magnitude,.16f),routeTimber);
                }
                var lintel=(foot+across)*.5f; lintel.y=crown;
                RoutePiece(root,"Hewn lintel",lintel+d*.24f,turn,new Vector3(5.2f,.3f,.26f),routeTimber);
            }
            else
            {
                bool placed = false;
                for (int j=0;j<8;j++)
                {
                    float offset = j<2 ? 12-j*4 : (7-j)*1.12f;
                    var probe = foot-d*offset+right*sign*(.44f*Mathf.Sin(j*3.8f));
                    if (!RouteFoot(f,probe,.45f,out var p)) continue;
                    RouteMushrooms(root,p,turn,n+j);
                    placed = true;
                }
                return placed;
            }
            return true;
        }

        static void BuildDepthsRoute(DepthsFloor floor)
        {
            if (floor.RouteMarkers) return;
            var root = new GameObject("Depths directions").transform;
            root.SetParent(floor.Generator.transform,false);
            floor.RouteMarkers = root;
            MakeDepthsCover(floor);
            LoadRouteMaterials();
            int n = DepthsFloorNumber(floor.Id);
            bool arch = DepthsExtras && n%10==1 && PlaceRouteDetail(floor,true,n);
            bool caps = DepthsExtras && floor.HasExit && PlaceRouteDetail(floor,false,n);
            MelonLogger.Msg($"FOREST_DEPTHS_DIRECTIONS floor={n} arch={arch} honeycaps={caps} cover={(floor.PassageCover != null)}");
            if (!DepthsExtras) return;
            try { BuildDepthsGrotto(floor,n); }
            catch (Exception e) { MelonLogger.Warning($"FOREST_DEPTHS_GROTTO_FAILED floor={n} {e}"); }
            try { BuildDepthsFossil(floor); }
            catch (Exception e) { MelonLogger.Warning($"FOREST_DEPTHS_FOSSIL_FAILED floor={n} {e}"); }
        }
    }
}
#endif
