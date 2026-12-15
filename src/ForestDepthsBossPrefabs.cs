using System;
using System.Runtime.CompilerServices;
using Alta.Networking;
using MelonLoader;
using SyncLib.Items;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static NetworkPrefab mineWardenPrefab, heartrootGuardianPrefab;

        // Both roles need the SAME owner and keys. The main Melon names have
        // different suffixes. SyncLib persists the numbers in the server save
        // and sends them to joining clients, including after a mod update.
        sealed class LeaderPrefabOwner : MelonMod { }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void HookDepthsLeaderPrefabs()
        {
            NetworkPrefabRegistry.RegisterPrefabs += RegisterDepthsLeaderPrefabs;
        }

        static void RegisterDepthsLeaderPrefabs()
        {
            NetworkPrefabRegistry.RegisterPrefabs -= RegisterDepthsLeaderPrefabs;
#if FOREST_CLIENT
            if (NetworkSceneManager.IsServer) return;
#else
            if (!NetworkSceneManager.IsServer) return;
#endif
            var owner = CreateWrapper<LeaderPrefabOwner>("ForestDepths", "Caleb", ModVersion);
            var holder = new GameObject("Forest Depths leader templates");
            holder.SetActive(false);
            Object.DontDestroyOnLoad(holder);

            NetworkPrefab Register(int number, uint stock, string key)
            {
                GameObject actor = null;
                try
                {
                    var source = PrefabManager.GetPrefab(stock);
                    if (!source || source.Hash != stock || !source.GetComponent<NetworkEntity>())
                        throw new InvalidOperationException("Missing native actor " + stock);

                    // Clone the whole rig so its serialized component references
                    // point into the clone. The inactive parent keeps AI asleep.
                    GameObject Clone()
                    {
                        var model = Object.Instantiate(source.gameObject, holder.transform, false);
                        model.name = key;
                        if (number == 50) model.transform.localScale *= 1.44f;
                        model.SetActive(true);
                        return model;
                    }
                    actor = Clone();
#if FOREST_CLIENT
                    try { DressDepthsLeader(actor, number); }
                    catch (Exception error)
                    {
                        // Keep the wire identity valid if optional artwork fails.
                        Object.Destroy(actor);
                        actor = Clone();
                        MelonLogger.Warning($"FOREST_DEPTHS_LEADER_ART_FAILED floor={number}: {error}");
                    }
#endif
                    var template = owner.RegisterCustomPrefab(actor, key);
                    if (!template)
                    {
                        // A client joining an older server gets no matching ID.
                        Object.Destroy(actor);
                        return null;
                    }
                    MelonLogger.Msg($"FOREST_DEPTHS_LEADER_PREFAB floor={number} hash={template.Hash} source={stock} name={key}");
                    return template;
                }
                catch (Exception error)
                {
                    if (actor) Object.Destroy(actor);
                    MelonLogger.Warning($"FOREST_DEPTHS_LEADER_PREFAB_FAILED floor={number}: {error}");
                    return null;
                }
            }

            mineWardenPrefab = Register(50, 41172, "Mine Warden");
            heartrootGuardianPrefab = Register(100, 27128, "Heartroot Guardian");
            if (!mineWardenPrefab && !heartrootGuardianPrefab) Object.Destroy(holder);
        }

        static uint DepthsLeaderHash(int number, uint fallback)
        {
            var template = number == 50 ? mineWardenPrefab : number == 100 ? heartrootGuardianPrefab : null;
            return template && PrefabManager.GetPrefab(template.Hash) == template ? template.Hash : fallback;
        }

        static bool IsDepthsLeaderHash(uint hash) =>
            (mineWardenPrefab && mineWardenPrefab.Hash == hash) ||
            (heartrootGuardianPrefab && heartrootGuardianPrefab.Hash == hash);
    }
}
