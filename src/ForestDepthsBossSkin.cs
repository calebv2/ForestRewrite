#if FOREST_CLIENT
using System;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Only the private, inactive leader clones pass through this entry
        // point. Leave the ATT renderer lists, collision and animation intact.
        static void DressDepthsLeader(GameObject actor, int number)
        {
            if (number == 50) DressMineWarden(actor);
            else if (number == 100) DressHeartrootGuardian(actor);
        }
    }
}
#endif
