using System;
using System.IO;
using System.Linq;
using System.Reflection;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(ForestRewriteAllInOne.Loader), "Forest Rewrite All-in-One", ForestRewriteAllInOne.Loader.Version, "Caleb")]
[assembly: MelonGame("Alta", "A Township Tale")]
[assembly: MelonOptionalDependencies("SyncLib")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace ForestRewriteAllInOne
{
    // One file for both sides. It starts the server half in a dedicated server and the client half
    // in a player's game, so a server and a game that share one Mods folder each get the right one.
    public sealed partial class Loader : MelonMod
    {
        const string RoleOption = "/forest_role";

        // Runs while mods are still registering, so the chosen half goes through the normal startup order.
        public override void OnEarlyInitializeMelon()
        {
            var separate = MelonAssembly.LoadedAssemblies
                .Select(loaded => loaded.Assembly.GetName().Name)
                .Where(name => name == "ForestRewrite.Server" || name == "ForestRewrite.Client").ToArray();
            if (separate.Length > 0)
            {
                LoggerInstance.Error("FOREST_ALL_IN_ONE_CONFLICT: remove " + string.Join(" and ", separate.Select(name => name + ".dll").ToArray()) +
                    " from the Mods folder. The all-in-one file replaces both. It is not starting this time.");
                return;
            }

            string reason;
            string role = ChooseRole(Environment.GetCommandLineArgs(), Application.isBatchMode, out reason);
            LoggerInstance.Msg("FOREST_ALL_IN_ONE role=" + role.ToLowerInvariant() + " reason=" + reason);
            byte[] code;
            using (var source = typeof(Loader).Assembly.GetManifestResourceStream("AllInOne." + role))
            {
                if (source == null) throw new InvalidDataException("The all-in-one file has no " + role + " half.");
                code = new byte[source.Length];
                int offset = 0, read;
                while (offset < code.Length && (read = source.Read(code, offset, code.Length - offset)) > 0) offset += read;
                if (offset != code.Length) throw new EndOfStreamException("The " + role + " half is cut short.");
            }
            var half = MelonAssembly.LoadRawMelonAssembly(MelonAssembly.Location, code);
            if (half == null || half.LoadedMelons.Count == 0) throw new InvalidOperationException("The " + role + " half did not load.");
            foreach (var melon in half.LoadedMelons.ToArray()) melon.Register();
        }

        internal static string ChooseRole(string[] arguments, bool batchMode, out string reason)
        {
            int option = Array.FindIndex(arguments, value => string.Equals(value, RoleOption, StringComparison.OrdinalIgnoreCase));
            if (option >= 0 && option + 1 < arguments.Length)
            {
                reason = "chosen with " + RoleOption;
                if (string.Equals(arguments[option + 1], "server", StringComparison.OrdinalIgnoreCase)) return "Server";
                if (string.Equals(arguments[option + 1], "client", StringComparison.OrdinalIgnoreCase)) return "Client";
            }
            if (arguments.Any(value => string.Equals(value, "/start_server", StringComparison.OrdinalIgnoreCase)))
            {
                reason = "started with /start_server";
                return "Server";
            }
            reason = batchMode ? "started without a window" : "started as a game";
            return batchMode ? "Server" : "Client";
        }
    }
}
