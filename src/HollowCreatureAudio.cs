#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using Alta.Intelligence;
using HarmonyLib;
using UnityEngine;

namespace ForestRewrite
{
    internal static class HollowCreatureAudio
    {
        // Native animation sounds usually use a pooled emitter at the footfall.
        // Authored loops can instead follow an AkGameObj attached to the creature.
        static readonly Dictionary<AkGameObj,Transform> creatures=new Dictionary<AkGameObj,Transform>();
        static readonly HashSet<AkGameObj> isolated=new HashSet<AkGameObj>();
        static readonly AccessTools.FieldRef<AkGameObj,AkGameObjPositionData> positionData=
            AccessTools.FieldRefAccess<AkGameObj,AkGameObjPositionData>("positionData");
        static readonly string[] eventPrefixes={"Play_Gotera_","Play_Spriggull_","Play_Turabada_","Play_Dais_",
            "Play_Firebug_","Play_Babu_","Play_Wyrm_","Play_Phantom_","Play_Schmeechee_","Play_Death_Fern_","Play_DeathFern_"};
        static HollowAtmosphere listener;
        static float nextCheck;

        internal static void Install(HarmonyLib.Harmony harmony)
        {
            void Prefix(Type type,string method,string patch)=>harmony.Patch(AccessTools.Method(type,method),
                prefix:new HarmonyMethod(typeof(HollowCreatureAudio),patch));
            Prefix(typeof(AudioManager),"PlayInternal",nameof(BeforeManagedSound));
            Prefix(typeof(AkEvent),nameof(AkEvent.HandleEvent),nameof(BeforeDirectSound));
            harmony.Patch(AccessTools.Method(typeof(AkGameObj),"OnDestroy"),
                postfix:new HarmonyMethod(typeof(HollowCreatureAudio),nameof(ForgetEmitter)));
        }

        static void BeforeManagedSound(SoundEffectSet soundEffect,AkGameObj akGameObj,GameObject caller)
        {
            if(soundEffect && akGameObj)Track(soundEffect.SoundEvent,akGameObj,caller);
        }

        static void BeforeDirectSound(AkEvent __instance,GameObject in_gameObject)
        {
            if(__instance.enableActionOnEvent)return;
            var target=__instance.useOtherObject && in_gameObject?in_gameObject:__instance.gameObject;
            var emitter=target.GetComponent<AkGameObj>();
            if(emitter)Track(__instance.data,emitter,target);
        }

        static void Track(AK.Wwise.Event sound,AkGameObj emitter,GameObject caller)
        {
            if(sound==null)return;
            string name=sound.Name;
            if(!creatures.ContainsKey(emitter)){
                bool wildlife=name=="Play_Enemy_Stunned";
                foreach(var prefix in eventPrefixes){
                    if(name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){wildlife=true;break;}
                }
                if(!wildlife && !(caller && caller.GetComponentInParent<Agent>()) &&
                   !(emitter.TransformAttachedTo && emitter.TransformAttachedTo.GetComponentInParent<Agent>()))return;
                creatures.Add(emitter,caller?caller.transform:null);
            }
            if(listener)Refresh(emitter);
        }

        static void ForgetEmitter(AkGameObj __instance)
        {
            // Wwise unregisters the object here, including whenever a one-shot returns to its pool.
            isolated.Remove(__instance);
            creatures.Remove(__instance);
        }

        internal static void UpdateListener(HollowAtmosphere hollow,float depth)
        {
            // The bend just inside the roof seals out the forest, before the full cave ambience takes over.
            float threshold=listener==hollow ? .06f : .12f;
            if(depth<threshold){
                if(listener==hollow){
                    listener=null;
                    foreach(var source in creatures.Keys)Refresh(source);
                }
                return;
            }
            bool entering=listener!=hollow;
            listener=hollow;
            if(!entering && Time.unscaledTime<nextCheck)return;
            nextCheck=Time.unscaledTime+.20f;
            foreach(var source in creatures.Keys)Refresh(source);
        }

        static void Refresh(AkGameObj emitter)
        {
            if(!emitter)return;
            bool hidden=false;
            if(listener){
                var target=emitter.TransformAttachedTo;
                Vector3 position=positionData(emitter).position;
                if(target)position=target.position;
                else if(position==Vector3.zero){
                    var caller=creatures[emitter];
                    position=caller?caller.position:emitter.transform.position;
                }
                hidden=listener.Depth(position)<=0;
            }
            if(hidden==isolated.Contains(emitter) || !AkSoundEngine.IsInitialized())return;
            var obj=emitter.gameObject;
            if(hidden){
                if(AkSoundEngine.SetListeners(obj,null,0)==AKRESULT.AK_Success)isolated.Add(emitter);
                return;
            }
            // Restore this emitter's authored routing. Other emitters, banks and playback callbacks stay native.
            var result=emitter.IsUsingDefaultListeners?AkSoundEngine.ResetListenersToDefault(obj):AkSoundEngine.SetListeners(obj,null,0);
            if(result!=AKRESULT.AK_Success)return;
            foreach(var extra in emitter.ListenerList)
                if(extra)AkSoundEngine.AddListener(obj,extra.gameObject);
            isolated.Remove(emitter);
        }
    }
}
#endif
