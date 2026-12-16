using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ForestRewrite
{
    // Where the embedded maps, art and defaults live. The separate server and client files carry
    // their own. The all-in-one file holds one shared copy next to both roles, so the role that
    // was started has to read it from there.
    internal static class ForestAssets
    {
        internal const string AllInOneName = "ForestRewrite.AllInOne";
        internal static readonly Assembly Assembly = Find();

        static Assembly Find()
        {
            const string probe = "ForestRewrite.World.Nodes";
            var own = typeof(ForestAssets).Assembly;
            if (own.GetManifestResourceInfo(probe) != null) return own;
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly =>
                assembly.GetName().Name == AllInOneName && assembly.GetManifestResourceInfo(probe) != null)
                ?? throw new InvalidDataException("The embedded Forest Rewrite data is missing.");
        }
    }
}
