#if !FOREST_CLIENT
using System;
using System.Linq;
using Alta.Networking;
using ATT.Respawn;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string ShrineWorkshop = "ATT_TownCrafting";

        static Vector3 LegacyTownShrinePoint(State state,TownBuilding building,bool landing)
        {
            float x=building.X+building.HalfX+2.2f+(landing?3.5f:0f);
            bool underground=state.Hollow!=null && Array.IndexOf(state.Hollow.Buildings,building)>=0;
            float y=underground?building.PadY:state.Terrain.GetHeightAtPosition(x,building.Z);
            return new Vector3(x,y+(landing?.12f:0),building.Z);
        }

        static void ResetRetiredTownSpawn(Player __instance)
        {
            var save=__instance.Save;
            if(save==null || save.Data.home==Vector3.zero)return;
            var home=save.Data.home;
            if(!states.Values.Any(state=>state.Town!=null && (state.Hollow == null ? (System.Collections.Generic.IEnumerable<TownBuilding>)state.Town.Buildings : state.Town.Buildings.Concat(state.Hollow.Buildings)).Any(building=>
                building.Prefab==ShrineWorkshop && (LegacyTownShrinePoint(state,building,true)-home).sqrMagnitude<.36f)))return;
            save.Data.home=Vector3.zero;
            __instance.WriteSave(false);
        }

        static void RetireAutomaticTownShrine(State state,TownBuilding building,NetworkEntity shell,ref bool changed)
        {
            var point=LegacyTownShrinePoint(state,building,false);
            foreach(var shrine in shell.Children.Where(child=>child && !child.IsBeingDestroyed &&
                (child.transform.position-point).sqrMagnitude<.36f && child.GetComponent<GlobalRespawnShrine>()).ToArray()){
                shrine.SceneDestroy();
                changed=true;
                MelonLogger.Msg("FOREST_AUTOMATIC_SHRINE_RETIRED at="+point);
            }
        }
    }
}
#endif
