#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using Alta.Networking;
using Alta.Pathfinding;
using HarmonyLib;
using Pathfinding;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const float MobLakeBankMargin = 1f;

        static void InstallLakeMobHooks(HarmonyLib.Harmony harmony)
        {
            harmony.Patch(Method(typeof(Walker),"Move",new[] { typeof(Vector3),typeof(Vector3) }),
                transpiler:new HarmonyMethod(typeof(ForestRewriteMod),nameof(KeepWalkerOnDryGround)));
            harmony.Patch(Method(typeof(IndependentWalker),"UpdatePosition"),
                transpiler:new HarmonyMethod(typeof(ForestRewriteMod),nameof(GuardDetachedWalker)));
        }

        // A detached navigator writes the creature's rigidbody position directly,
        // bypassing Walker.Move. Preserve the original setter outside our caves.
        static IEnumerable<CodeInstruction> GuardDetachedWalker(IEnumerable<CodeInstruction> instructions)
        {
            var setter=AccessTools.PropertySetter(typeof(Rigidbody),nameof(Rigidbody.position));
            var replacement=Method(typeof(ForestRewriteMod),nameof(PositionDetachedWalker));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(setter))
                {
                    instruction.opcode=OpCodes.Call;
                    instruction.operand=replacement;
                }
                yield return instruction;
            }
        }

        static void PositionDetachedWalker(Rigidbody body,Vector3 destination)
        {
            if (ready && NetworkSceneManager.IsServer && CaveMobMove(body,destination,out var allowed))
                destination=allowed;
            body.position=destination;
        }

        static IEnumerable<CodeInstruction> KeepWalkerOnDryGround(IEnumerable<CodeInstruction> instructions)
        {
            var move=Method(typeof(Rigidbody),nameof(Rigidbody.MovePosition),new[] {typeof(Vector3)});
            var replacement=Method(typeof(ForestRewriteMod),nameof(MoveForestWalker));
            int replaced=0;
            foreach(var instruction in instructions)
            {
                if(instruction.Calls(move))
                {
                    instruction.opcode=OpCodes.Call;
                    instruction.operand=replacement;
                    replaced++;
                }
                yield return instruction;
            }
            if(replaced==0)throw new InvalidOperationException("The native walker has no movement call to guard.");
        }

        static void CreateLakeMobNavigation(State state)
        {
            var water=state.LakeWater;
            var mesh=MakeLakeMesh(false,state.LakeScale);
            mesh.name="Forest lake AI navigation exclusion";
            var vertices=mesh.vertices;
            for(int i=0;i<vertices.Length;i++)vertices[i]+=vertices[i].normalized*MobLakeBankMargin;
            mesh.vertices=vertices;
            mesh.RecalculateBounds();

            var obstacle=new GameObject("Forest lake mob navigation");
            obstacle.SetActive(false);
            obstacle.transform.SetParent(water.transform,false);
            var cut=obstacle.AddComponent<NavmeshCut>();
            cut.type=NavmeshCut.MeshType.CustomMesh;
            cut.mesh=mesh;
            cut.height=LakeDepth*2+6f;
            cut.center=Vector3.down*1.5f;
            obstacle.SetActive(true);
            cut.ForceUpdate();
        }

        static void ReleaseLakeMobNavigation(State state)
        {
            var obstacle=state.LakeWater.GetComponentInChildren<NavmeshCut>();
            if(!obstacle)return;
            obstacle.enabled=false;
            UnityEngine.Object.Destroy(obstacle.mesh);
        }

        static bool LakeBlocksMobPoint(Vector3 point)
        {
            foreach(var state in states.Values)
                if(MobLakePoint(state,point))return true;
            return false;
        }

        static bool MobLakePoint(State state,Vector3 point)
        {
            if(!state.LakeWater)return false;
            float surface=state.LakeWater.transform.position.y;
            return point.y>=surface-12f && point.y<=surface+4f &&
                LakeNear(point.x,point.z,MobLakeBankMargin,state.LakeCenter,state.LakeScale);
        }

        static void MoveForestWalker(Rigidbody body,Vector3 destination)
        {
            if(!ready || !NetworkSceneManager.IsServer || !body)
            {
                if(body)body.MovePosition(destination);
                return;
            }

            if (CaveMobMove(body,destination,out var allowed))
            {
                body.MovePosition(allowed);
                return;
            }

            Vector3 current=body.position;
            foreach(var state in states.Values)
            {
                bool wetStart=MobLakePoint(state,current);
                if(wetStart)
                {
                    var entity=body.GetComponentInParent<NetworkEntity>()?.PrefabRoot;
                    if(TryFindDryLakeBank(state,current,entity,out var bank))
                    {
                        if(!body.isKinematic)body.velocity=Vector3.zero;
                        body.position=bank;
                        body.transform.position=bank;
                        entity?.ForcePositionSync();
                        return;
                    }
                }
                if(!MobLakePoint(state,destination))continue;
                var originalDestination=destination;
                destination=DryLakeMovementLimit(state,current,destination);
                if(!body.isKinematic)
                {
                    var velocity=body.velocity;
                    var away=current-originalDestination;
                    away.y=0;
                    if(away.sqrMagnitude>.00001f)
                    {
                        away.Normalize();
                        float intoLake=Vector3.Dot(velocity,away);
                        if(intoLake<0)body.velocity=velocity-intoLake*away;
                    }
                }
                break;
            }
            body.MovePosition(destination);
        }

        static Vector3 DryLakeMovementLimit(State state,Vector3 current,Vector3 destination)
        {
            if(MobLakePoint(state,current))return current;
            float low=0f,high=1f;
            for(int i=0;i<12;i++)
            {
                float fraction=(low+high)*.5f;
                if(MobLakePoint(state,Vector3.Lerp(current,destination,fraction)))high=fraction;
                else low=fraction;
            }
            return Vector3.Lerp(current,destination,low);
        }

        static bool TryFindDryLakeBank(State state,Vector3 current,NetworkEntity entity,out Vector3 destination)
        {
            var fromCenter=new Vector2(current.x,current.z)-state.LakeCenter;
            float startAngle=fromCenter.sqrMagnitude>.01f?Mathf.Atan2(fromCenter.y,fromCenter.x):0f;
            float surface=state.LakeWater.transform.position.y;
            float maxRadius=Mathf.Max(lakeMax.magnitude,lakeMin.magnitude)*state.LakeScale+20f;
            float closest=float.PositiveInfinity;
            destination=default;
            for(int i=0;i<24;i++)
            {
                float angle=startAngle+i*Mathf.PI/12f;
                var direction=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                // Find the shoreline along this ray, then search terrain just beyond it.
                float low=0,high=maxRadius;
                for(int j=0;j<11;j++)
                {
                    float radius=(low+high)*.5f;
                    var p=state.LakeCenter+direction*radius;
                    if(LakeNear(p.x,p.y,MobLakeBankMargin,state.LakeCenter,state.LakeScale))low=radius;
                    else high=radius;
                }
                for(float inset=.75f;inset<=12;inset+=1.75f)
                {
                    var p=state.LakeCenter+direction*(high+inset);
                    float distance=(p-new Vector2(current.x,current.z)).sqrMagnitude;
                    if(distance>=closest||!state.Mask.Allows(p.x,p.y,1f))continue;
                    float ground=state.Terrain.GetHeightAndNormalAtPosition(p.x,p.y,out var normal);
                    if(ground<surface+.1f||normal.y<.72f)continue;
                    var candidate=new Vector3(p.x,ground+.12f,p.y);
                    if(!ForestCreatureClearance(candidate,checkRockOverhead:true,ignore:entity))continue;
                    closest=distance;
                    destination=candidate;
                }
            }
            return closest<float.PositiveInfinity;
        }
    }
}
#endif
