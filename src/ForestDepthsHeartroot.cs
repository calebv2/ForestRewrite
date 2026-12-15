using UnityEngine;
#if !FOREST_CLIENT
using System;
using System.Collections;
using System.Linq;
using Alta.Caves;
using Alta.Intelligence;
using Alta.Networking;
using HarmonyLib;
using MelonLoader;
#endif

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Shared bind-space landmarks on the ATT Redwood Gotera. In this rig the
        // first spine carries the native shot origin and both new side boughs.
        static Vector3 HeartrootBud(int side) => new Vector3(.742f*side,1.421f,.602f);
#if !FOREST_CLIENT
        static void AwakeHeartroot(int floorId,DepthsBossState state,HealthObject health)
        {
            try
            {
                new HeartrootBloom(floorId,state,health).Attach();
                MelonLogger.Msg("FOREST_HEARTROOT_READY floor=100 pods=2 echo=True");
            }
            catch(Exception e)
            {
                // Keep the native encounter and its rewards on a different game build.
                MelonLogger.Warning("FOREST_HEARTROOT_INACTIVE "+e);
            }
        }

        // Created once per life, after the server has applied boss health. All
        // listeners belong to this one live actor, never to shared ATT actions.
        sealed class HeartrootBloom
        {
            readonly int floorId;
            readonly DepthsBossState state;
            readonly HealthObject health;
            readonly NetworkEntity leader;
            readonly Gotera tree;
            ProjectileShooter left,right;
            EruptAreaAttack roots;
            Transform vines;
            float nextBloom,nextRoot;
            int stomps;
            bool rightNext;

            public HeartrootBloom(int id,DepthsBossState boss,HealthObject hp)
            {
                floorId=id; state=boss; health=hp; leader=boss.Leader;
                tree=leader.GetComponentInChildren<Gotera>(true);
            }

            public void Attach()
            {
                var native=leader.GetComponentInChildren<ProjectileShooter>(true);
                var pulse=native.GetComponent<NetworkedEvent>();
                var fired=(AltaEvent)AccessTools.Field(typeof(NetworkedEvent),"triggered").GetValue(pulse);
                var switches=leader.GetComponentsInChildren<AnimationTrigger>(true);
                var stomp=switches.First(x=>x.name.EndsWith("switch_Attack_Stomp",StringComparison.Ordinal)).Enabled;
                var shower=switches.First(x=>x.name.EndsWith("switch_Attack_Artillery",StringComparison.Ordinal)).Enabled;
                roots=leader.GetComponentInChildren<EruptAreaAttack>(true);
                vines=(Transform)AccessTools.Field(typeof(EruptAreaAttack),"erupting").GetValue(roots);
                var seed=PrefabManager.GetPrefab(3088u).GetComponent<Projectile>();
                if(!tree || !seed || !roots || !vines || fired==null || stomp==null || shower==null)
                    throw new InvalidOperationException("Redwood Gotera animation events unavailable");

                // Reuse ATT's regular Gotera seed and its own component for the
                // two smaller buds. No copy of a NetworkedEvent or network ID.
                ProjectileShooter Bud(int side)
                {
                    var node=new GameObject(side<0?"Heartroot left bud":"Heartroot right bud");
                    node.transform.SetParent(native.transform,false);
                    node.transform.localPosition=HeartrootBud(side)-new Vector3(.004f,1.720f,.740f)+Vector3.forward*.185f;
                    var bloom=node.AddComponent<ProjectileShooter>();
                    void Set(string key,object value) => AccessTools.Field(typeof(ProjectileShooter),key).SetValue(bloom,value);
                    Set("agent",tree);
                    Set("direction",node.transform);
                    Set("projectilePrefab",seed);
                    Set("aimMode",ProjectileShooter.AimMode.ForwardXZTargetY);
                    return bloom;
                }
                left=Bud(-1); right=Bud(1);
                fired.Invoked+=Shot;
                shower.Invoked+=Shower;
                stomp.Invoked+=Stomp;
            }

            bool Fighting(ITarget target)
            {
                if(!NetworkSceneManager.IsServer || !leader || leader.IsBeingDestroyed || !tree ||
                   !tree.isActiveAndEnabled || !tree.IsAlive || !health || health.Health<=0 ||
                   state.Waiting || !state.Boosted || state.Leader!=leader ||
                   !depthsBossStates.TryGetValue(floorId,out var current) || current!=state ||
                   target==null || (target is UnityEngine.Object unity && !unity) || tree.Target!=target || !target.Transform) return false;
                // ATT reads Character.Head for Position, even during a delayed attack.
                if(target is PlayerCharacterTarget player)
                {
                    var owner=player.Character;
                    if(!owner || !owner.Head || owner.IsDowned || owner.IsSpirit ||
                        !owner.Entity || owner.Entity.Chunk!=leader.Chunk) return false;
                }
                else if(target is Target unit && unit.Entity && unit.Entity.Chunk!=leader.Chunk) return false;
                if(!target.IsAlive) return false;
                var delta=target.Position-tree.Position;
                return FiniteScenery(delta) && Mathf.Abs(delta.y)<8 && delta.sqrMagnitude<32*32;
            }

            // Each arm must have space inside the cave before the native
            // animation can release a seed. Suppress an obstructed side only.
            bool Clear(Vector3 from,Vector3 to)
            {
                var delta=to-from;
                if(delta.sqrMagnitude<.0001f) return true;
                int count=Physics.RaycastNonAlloc(from,delta.normalized,caveMobHits,delta.magnitude,
                    Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore);
                if(count==caveMobHits.Length) return false;
                for(int i=0;i<count;i++)
                {
                    var c=caveMobHits[i].collider;
                    if(c && c.GetComponent<MarchingCubesChunkDisplay>()) return false;
                }
                return true;
            }
            bool SecondHalf => health.Health<=health.MaxHealth*.5f;
            void Shot() => Bloom(false);
            void Shower() => Bloom(true);

            void Bloom(bool canopy)
            {
                if(Time.time<nextBloom || !tree) return;
                var target=tree.Target;
                if(!Fighting(target)) return;
                bool both=canopy || SecondHalf;
                bool emitted=false;
                void Open(ProjectileShooter pod)
                {
                    if(!pod || !pod.isActiveAndEnabled) return;
                    var point=pod.transform.position;
                    if(!Clear(tree.Position,point) || !Clear(point,target.Position)) return;
                    pod.Shoot();
                    emitted=true;
                }
                if(both || !rightNext) Open(left);
                if(both || rightNext) Open(right);
                rightNext=!rightNext;
                if(emitted) nextBloom=Time.time+(SecondHalf?1.9f:2.55f);
            }

            void Stomp()
            {
                // A more recent stomp always cancels the pending echo. ATT has
                // a single synchronized set of vines, active for 1.5 seconds.
                int token=++stomps;
                if(!tree || !health || !SecondHalf || Time.time<nextRoot) return;
                var target=tree.Target;
                if(!Fighting(target)) return;
                nextRoot=Time.time+8;
                tree.StartCoroutine(Echo(token,target));
            }

            IEnumerator Echo(int token,ITarget target)
            {
                yield return new WaitForSeconds(1.95f);
                if(stomps!=token || !Fighting(target) || !SecondHalf || !roots || !vines ||
                   vines.gameObject.activeSelf || !Clear(tree.Position,target.Position)) yield break;
                var delta=target.Position-roots.transform.position;
                delta.y=0;
                if(delta.sqrMagnitude>1f && delta.sqrMagnitude<144f) roots.Attack();
            }
        }
#endif
    }
}

