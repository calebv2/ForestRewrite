#if !FOREST_CLIENT
using System;
using System.Linq;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly Collider[] creatureObstacles=new Collider[16];
        static readonly RaycastHit[] creatureOverheadHits=new RaycastHit[12];
        static int lastCreaturePhysicsFrame=-1;
        struct CreatureSpawnAttempt
        {
            public bool Active, FixedPoints, Dome, Gotera;
            public int Kind;
            public bool Wyrm;
            public ForestGenerator[] Forests;
            public NetworkEntity Moving;
            public CaveLayerStreamer Cave;
        }
        static CreatureSpawnAttempt creatureSpawnAttempt;

        static void SyncCreaturePhysics()
        {
            // A newly streamed chunk can finish applying its colliders between physics ticks.
            if(lastCreaturePhysicsFrame!=Time.frameCount) {
                Physics.SyncTransforms();
                lastCreaturePhysicsFrame=Time.frameCount;
            }
        }

        static bool ForestFloorSupportsCreature(ForestGenerator owner, Vector3 position)
        {
            if(!FiniteScenery(position))return false;
            var state=For(owner);
            float height=ForestSurfaceGround(state,position.x,position.z,out var normal);
            if(Mathf.Abs(position.y-height)>.45f || normal.y<.78f)return false;

            SyncCreaturePhysics();
            return Physics.Raycast(new Vector3(position.x,height+1.05f,position.z),Vector3.down,out var ground,1.65f,
                ~0,QueryTriggerInteraction.Ignore) &&
                (ground.collider is TerrainCollider || ground.collider==state.Hollow?.SurfaceCollider) && Mathf.Abs(ground.point.y-height)<=.35f && ground.normal.y>=.78f;
        }

        static bool ForestCreatureClearance(Vector3 position,bool checkRockOverhead, NetworkEntity ignore = null)
        {
            SyncCreaturePhysics();
            int count=Physics.OverlapCapsuleNonAlloc(position+Vector3.up*.85f,position+Vector3.up*1.55f,
                .65f,creatureObstacles,~0,QueryTriggerInteraction.Ignore);
            bool blocked=count==creatureObstacles.Length;
            for(int i=0;i<count;i++) {
                var collider=creatureObstacles[i];
                creatureObstacles[i]=null;
                if(collider!=null && !(collider is TerrainCollider) && (ignore == null || !collider.transform.IsChildOf(ignore.transform)))blocked=true;
            }
            if(blocked || !checkRockOverhead)return !blocked;

            // The capsule can be completely enclosed by a concave MeshCollider and miss its surface.
            // Test above terrain-based points for those rocks. Encounter platforms may intentionally have a roof.
            count=Physics.RaycastNonAlloc(position+Vector3.up*24,Vector3.down,creatureOverheadHits,23.35f,~0,QueryTriggerInteraction.Ignore);
            blocked=count==creatureOverheadHits.Length;
            for(int i=0;i<count;i++) {
                var collider=creatureOverheadHits[i].collider;
                if(collider==null || collider is TerrainCollider || (ignore != null && collider.transform.IsChildOf(ignore.transform)))continue;
                for(var part=collider.transform;part!=null;part=part.parent)
                {
                    if(!IsRockName(part.name))continue;
                    blocked=true;
                    break;
                }
            }
            return !blocked;
        }

        static bool IsRockName(string name) => name.IndexOf("rock",StringComparison.OrdinalIgnoreCase)>=0 ||
            name.IndexOf("boulder",StringComparison.OrdinalIgnoreCase)>=0 || name.IndexOf("cliff",StringComparison.OrdinalIgnoreCase)>=0;

        // Some hazards and Turabada are saved as static population children.
        static bool IsNativeMob(PopulationSample sample) => sample.Definition?.IsCreature==true ||
            sample.Definition?.name=="Turabada Cave Population" ||
            (sample.Definition?.name.StartsWith("Death Fern",StringComparison.OrdinalIgnoreCase) ?? false) ||
            IsForestWildlife(sample.Definition?.name);

        static bool IsForestWildlife(string name) => name!=null &&
            (name.StartsWith("Dais",StringComparison.OrdinalIgnoreCase) ||
             name.StartsWith("Babu",StringComparison.OrdinalIgnoreCase) ||
             name.StartsWith("Firebug",StringComparison.OrdinalIgnoreCase) ||
             name.StartsWith("Fire Bug",StringComparison.OrdinalIgnoreCase) ||
             name.StartsWith("Schmeechee",StringComparison.OrdinalIgnoreCase) ||
             name.StartsWith("Dragonfly",StringComparison.OrdinalIgnoreCase));

        static int NativeMobKind(PopulationSample sample) => IsForestWildlife(sample.Definition?.name)?2:1;

        static bool ForestEncounterSpawnScope(PopulationSample __instance,PopulationSpawnInformation value,out CreatureSpawnAttempt __state)
        {
            __state=creatureSpawnAttempt;
            StartCreatureAttempt(__instance,value is PointsPopulationValue,null);
            return !creatureSpawnAttempt.Active || creatureSpawnAttempt.Cave ||
                ForestMobRespawnReady(__instance.Chunk,creatureSpawnAttempt.Kind);
        }

        static void ForestEncounterMoveScope(PopulationSample __instance,NetworkEntity entity,out CreatureSpawnAttempt __state)
        {
            __state=creatureSpawnAttempt;
            StartCreatureAttempt(__instance,Get<ISpawnSystem>(__instance,"spawner")?[__instance.Hash] is PointsPopulationValue,entity);
        }

        static void StartCreatureAttempt(PopulationSample sample,bool fixedPoints,NetworkEntity moving)
        {
            // Native mine populations use the same spawn picker for fresh
            // creatures and for idle relocations. Keep point ownership intact.
            if (ready && CaveMobLayer(sample.Chunk) is CaveLayerStreamer cave &&
                (sample.Definition?.IsCreature == true || sample.Definition?.name == "Turabada Cave Population"))
            {
                creatureSpawnAttempt = new CreatureSpawnAttempt {
                    Active=true, Cave=cave, Moving=moving,
                    Wyrm=sample.Definition.name.IndexOf("Wyrm",StringComparison.OrdinalIgnoreCase)>=0
                };
                return;
            }
            bool active=ready && sample.Chunk is OverworldChunk && IsNativeMob(sample) && OurNativePopulation(sample);
            creatureSpawnAttempt=active?new CreatureSpawnAttempt {
                Active=true, FixedPoints=fixedPoints, Dome=IsDomeDefender(sample), Kind=NativeMobKind(sample),
                Wyrm=sample.Definition.name.IndexOf("Wyrm",StringComparison.OrdinalIgnoreCase)>=0,
                Gotera=IsNativeGotera(sample) || IsGotera(moving?.Prefab),
                Forests=(sample.Chunk.ProceduralStreamer as ForestChunk)?.Forests.Where(Modified).ToArray(), Moving=moving
            }:default;
        }

        static void ForestEncounterSpawnScopeEnd(CreatureSpawnAttempt __state) => creatureSpawnAttempt=__state;

        static bool CreaturePointAvailable(SpawnPoint point)
        {
            var attempt=creatureSpawnAttempt;
            if (attempt.Cave)
            {
                var mob = attempt.Moving;
                uint hash = mob && mob.Prefab ? mob.Prefab.Hash : attempt.Wyrm ? StockWyrmHash : 0u;
                if (!CaveMobFooting(attempt.Cave,point.Position,hash,false,mob,out var foot)) return false;
                // Idle movement applies the unmodified spawn point directly.
                if (mob && !attempt.Wyrm && Mathf.Abs(point.Position.y-foot.y) > .14f) return false;
                if (!mob || attempt.Wyrm) return true;
                // RequestMove applies a position directly. Reject relocations
                // through a wall before the population reserves the new spot.
                var delta = point.Position-mob.transform.position;
                CaveMobSize(hash,out float radius,out float height);
                return CaveMobSweep(mob,mob.transform.position,delta,radius,height,out _) >= delta.magnitude;
            }
            // A landmark's own authored spawn points (on its platforms, in its shafts and burrows) are
            // used as the stock forest uses them. The ground and clearance tests below are for open terrain.
            // Wyrms burrow inside their landmark, so their random points are always next to its rock.
            if((attempt.FixedPoints || attempt.Wyrm) && !settings.CapLandmarkMobs)return !LakeBlocksMobPoint(point.Position);
            if(attempt.Gotera && !attempt.Dome)
            {
                var owner=attempt.Forests?.FirstOrDefault(forest=>For(forest).Mask.Contains(point.Position.x,point.Position.z));
                if(owner==null || !ForestFloorSupportsCreature(owner,point.Position))return false;
            }
            return !LakeBlocksMobPoint(point.Position) && CreatureSpawnSpaceWithSpacing(point.Position,attempt.Gotera,
                ambientEnemy:attempt.Kind==1 && !attempt.FixedPoints && !attempt.Dome,
                goteraSpacing:mobLimitPlan.Crowd?.GoteraSpacing??CrowdPolicy.GoteraSpacingMeters,moving:attempt.Moving,kind:attempt.Kind) &&
                (attempt.Dome || ForestCreatureClearance(point.Position,checkRockOverhead:attempt.Gotera,ignore:attempt.Moving));
        }

        static void ForestFixedPointsPostfix(PointsPopulationValue __instance,PopulationDefinition definition,ref SpawnPoint __result)
        {
            if(!creatureSpawnAttempt.Active || (__result!=null && CreaturePointAvailable(__result)))return;
            __result=null;
            int count=__instance.Points.Count;
            if(count==0)return;
            int start=UnityEngine.Random.Range(0,count);
            // The native picker samples only three points, possibly the same point more than once.
            for(int i=0;i<count;i++) {
                var point=__instance.Points[(start+i)%count];
                if(point==null || !point.IsFree || !definition.IsPositionValid(point) || !CreaturePointAvailable(point))continue;
                __result=point;
                return;
            }
        }

        static void ForestRandomPointsPostfix(SimplePopulationValue __instance,PopulationDefinition definition,ref SpawnPoint __result)
        {
            if(!creatureSpawnAttempt.Active || (__result!=null && CreaturePointAvailable(__result)))return;
            __result=null;
            for(int i=0;i<3;i++) {
                var point=__instance.GetPoint(UnityEngine.Random.Range(0,1000000));
                if(point==null || !point.IsFree || !definition.IsPositionValid(point) || !CreaturePointAvailable(point))continue;
                __result=point;
                return;
            }
        }
    }
}
#endif
