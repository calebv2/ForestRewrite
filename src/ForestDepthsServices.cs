using System;
using System.Linq;
using Alta.Chunks;
using Alta.Networking;
using ATT.Saving;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Angles are relative to the open trench, away from the daily chest, foot
        // of the spiral and the campfire. The same mounts are used on both peers.
        const float CampStorageAngle = -1.33f, CampWaterAngle = -1.96f;
        static Vector3 ServicePoint(WellPlan p, float offset, float radius = 10.25f)
            => p.At(p.TrenchAngle + offset, radius, p.Floor);

        static Quaternion ServiceFacing(WellPlan p, Vector3 at)
            => Quaternion.LookRotation(new Vector3(p.C.x - at.x, 0, p.C.y - at.z), Vector3.up);

#if FOREST_CLIENT
        const float CampServiceAngle = (CampStorageAngle + CampWaterAngle) * .5f;

        // The actual storage and water fixtures arrive from the server.
        static void BuildDepthsServices(Transform group, WellPlan plan)
        {
            void Mount(string title, float angle)
            {
                var point = ServicePoint(plan, angle);
                var t = new GameObject(title).transform;
                t.SetParent(group, false);
                t.SetPositionAndRotation(point, ServiceFacing(plan, point));
            }
            Mount("Camp storage", CampStorageAngle);
            Mount("Spring", CampWaterAngle);
        }
#else
        static void EnsureDepthsServices(DepthsFloor floor)
        {
            if (floor.Well == null || !floor.HasExit || !NetworkSceneManager.IsServer) return;
            try { InstallWellFixtures(floor); }
            catch (Exception ex) { MelonLogger.Warning($"FOREST_DEPTHS_SERVICES_FAILED floor={DepthsFloorNumber(floor.Id)} {ex.Message}"); }
        }

        // A prefab's solid shape in its own frame, from its colliders (meshes if it has none).
        static Bounds PrefabShape(GameObject prefab)
        {
            bool any = false; var bounds = new Bounds();
            void Add(Transform t, Bounds b)
            {
                var local = prefab.transform.worldToLocalMatrix * t.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var p = local.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    if (any) bounds.Encapsulate(p); else { bounds = new Bounds(p, Vector3.zero); any = true; }
                }
            }
            foreach (var c in prefab.GetComponentsInChildren<Collider>(true))
            {
                if (c.isTrigger) continue;
                if (c is BoxCollider box) Add(c.transform, new Bounds(box.center, box.size));
                else if (c is MeshCollider mesh && mesh.sharedMesh) Add(c.transform, mesh.sharedMesh.bounds);
                else if (c is SphereCollider ball) Add(c.transform, new Bounds(ball.center, Vector3.one * ball.radius * 2));
                else if (c is CapsuleCollider cap) Add(c.transform, new Bounds(cap.center, new Vector3(cap.radius * 2, cap.direction == 1 ? cap.height : cap.radius * 2, cap.radius * 2)));
            }
            if (!any) foreach (var f in prefab.GetComponentsInChildren<MeshFilter>(true)) if (f.sharedMesh) Add(f.transform, f.sharedMesh.bounds);
            return any ? bounds : new Bounds(new Vector3(0, .4f, 0), new Vector3(1, .8f, 1));
        }

        static void InstallWellFixtures(DepthsFloor floor)
        {
            var chunk = floor.Streamer.Chunk;
            if (!chunk.IsFullyLoaded || floor.Well.Find("Services installed") != null) return;
            int number = DepthsFloorNumber(floor.Id);
            var plan = PlanDepthsWellFor(floor);
            NetworkEntity Fixture(string resource,float angle)
                => Place(Resources.Load<GameObject>("network prefabs/"+resource)?.GetComponent<NetworkPrefab>(),ServicePoint(plan,angle),true);
            NetworkEntity Place(NetworkPrefab template,Vector3 target,bool onFloor)
            {
                if (!template) return null;
                var saved = chunk.Entities.Entities.FirstOrDefault(e=> e != null && !e.IsBeingDestroyed &&
                    e.Prefab?.Hash == template.Hash && (e.transform.position-target).sqrMagnitude < 2.25f);
                if (saved != null) return saved;
                if (!onFloor) return SpawnHelper.Spawn(template,SpawnData.Default,chunk,target,ServiceFacing(plan,target),
                    e=>e.Prefab.SaveMode=SaveMode.Base);
                var floorShape = floor.Well.Find("Well floor")?.GetComponent<MeshCollider>();
                if (!floorShape || !floorShape.Raycast(new Ray(target+Vector3.up,Vector3.down),out var support,1.4f)) return null;
                if (Physics.CheckSphere(support.point+Vector3.up*.54f,.44f,~0,QueryTriggerInteraction.Ignore)) return null;
                return SpawnHelper.Spawn(template,SpawnData.Default,chunk,support.point,ServiceFacing(plan,target),
                    e=>e.Prefab.SaveMode=SaveMode.Base);
            }
            // A stock table with the stock lock box standing on it, in place of the old storage chest.
            var tablePrefab = PrefabManager.GetPrefab(8520u);
            var boxPrefab = Resources.Load<GameObject>("network prefabs/environment/housing/Lockbox")?.GetComponent<NetworkPrefab>();
            var tableAt = ServicePoint(plan,CampStorageAngle);
            var table = Place(tablePrefab,tableAt,true);
            NetworkEntity chest = null;
            if (table != null && boxPrefab)
            {
                var tableShape = PrefabShape(tablePrefab.gameObject); var boxShape = PrefabShape(boxPrefab.gameObject);
                var top = table.transform.position + Vector3.up * (tableShape.max.y - boxShape.min.y + .01f);
                chest = Place(boxPrefab,top,false);
                MelonLogger.Msg(FormattableString.Invariant($"FOREST_DEPTHS_CAMP_TABLE floor={number} tableTop={tableShape.max.y:F2} tableSize={tableShape.size} boxSize={boxShape.size} boxBase={boxShape.min.y:F2} box={chest != null}"));
            }
            var water = Fixture(NativeWaterCrate, CampWaterAngle);
            if (water != null) EnsureTownSmithFixture(water,new TownStation { StockMount=true, Resource=NativeWaterCrate },false);
            MelonLogger.Msg($"FOREST_DEPTHS_SERVICES floor={number} table={table != null} lockbox={chest != null} storage={chest != null} water={water != null}");
            if (chest != null && water != null) new GameObject("Services installed").transform.SetParent(floor.Well,false);
        }
#endif
    }
}
