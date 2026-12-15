#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using Alta.Intelligence;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite {
 // Every creature's brain runs from one shared game loop. The game walks a linked list while
 // creatures can leave that list, falls off its end, and then switches the loop off for good:
 // from that moment every creature on the server stands still until a restart (seen live
 // 2026-12-15 05:11 UTC, and on Dec 12 and 14). Same work, same order, but safe against removals.
 public sealed partial class ForestRewriteMod {
  static readonly List<LinkedListNode<ILinkedAgent>> agentPass=new List<LinkedListNode<ILinkedAgent>>();
  static int agentFaults;static float nextAgentFaultLog;

  static void InstallAgentGuard(HarmonyLib.Harmony harmony) {
   if(Environment.GetEnvironmentVariable("FOREST_LAB_NO_AGENT_GUARD")=="1")return;
   harmony.Patch(Method(typeof(AgentUpdater),"UpdateAndMoveToEnd"),prefix:new HarmonyLib.HarmonyMethod(typeof(ForestRewriteMod),nameof(SafeAgentPass)));
   harmony.Patch(Method(typeof(AgentUpdater),"UpdateAgents"),finalizer:new HarmonyLib.HarmonyMethod(typeof(ForestRewriteMod),nameof(KeepAgentLoop)));
   MelonLogger.Msg("FOREST_AGENT_GUARD ready");
  }
  static void ReportAgentFault(string where,Exception error) {
   agentFaults++;
   if(Time.realtimeSinceStartup<nextAgentFaultLog)return;
   nextAgentFaultLog=Time.realtimeSinceStartup+30;
   MelonLogger.Warning($"FOREST_AGENT_GUARD kept the creature loop running at {where} (total {agentFaults}): {error}");
  }
  static bool SafeAgentPass(LinkedList<ILinkedAgent> ___agents,int ___updateCount) {
   agentPass.Clear();
   for(var node=___agents.First;node!=null;node=node.Next)agentPass.Add(node);
   int budget=Math.Min(___updateCount,agentPass.Count);
   for(int i=0;i<agentPass.Count;i++) {
    var node=agentPass[i];
    // Left the list earlier in this pass.
    if(node.List!=___agents)continue;
    var agent=node.Value;
    try {
     if(i<budget) {
      if(!agent.CheckChange())budget++;
      agent.Priority=0;
      if(node.List==___agents){___agents.Remove(node);___agents.AddLast(node);}
     }
     if(node.List==___agents)agent.UpdateAgent();
    }catch(Exception error) {
     // As the game does: only the creature that failed stops being updated.
     if(node.List==___agents)___agents.Remove(node);
     ReportAgentFault("one creature",error);
    }
   }
   agentPass.Clear();
   return false;
  }
  // Anything else thrown in the pass costs one tick, not every creature on the server.
  static Exception KeepAgentLoop(Exception __exception) {
   if(__exception!=null)ReportAgentFault("the whole pass",__exception);
   return null;
  }
 }
}
#endif
