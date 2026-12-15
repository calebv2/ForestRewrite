using System;
using Alta.Chunks;
using HarmonyLib;
using MelonLoader;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        // Extended Televator colours crystal wyrms by mine level, which it reads from the cave layer id.
        // Our Depths floors use ids 20000+, which it would treat as its very deepest floors (mostly
        // green and purple wyrms). Give it the Depths floor's own level instead (floor N -> level N-1,
        // the same "floor minus one" it uses for the mines), so Depths wyrms follow the Depths' depth.
        static readonly string[] TelevatorLevelMethods = { "LevelAt", "LevelAtPos" };

        static void InstallDepthsTelevatorPatch(HarmonyLib.Harmony h)
        {
            var variants = AccessTools.TypeByName("CrystalLeather.WyrmVariants");
            if (variants == null) { MelonLogger.Msg("FOREST_DEPTHS_TELEVATOR not loaded; nothing to patch."); return; }
            int patched = 0;
            foreach (var name in TelevatorLevelMethods)
            {
                var method = AccessTools.Method(variants, name);
                if (method == null || method.ReturnType != typeof(int)) { MelonLogger.Warning("FOREST_DEPTHS_TELEVATOR missing " + name); continue; }
                try
                {
                    h.Patch(method, postfix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsWyrmLevel)));
                    patched++;
                }
                catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_TELEVATOR could not patch " + name + ": " + e.Message); }
            }
            MelonLogger.Msg("FOREST_DEPTHS_TELEVATOR patched=" + patched + " (Depths floor N reads as level N-1)");
            InstallDepthsTelevatorCreatures(h);
        }

        static void DepthsWyrmLevel(ref int __result)
        {
            if (IsDepthsId(__result)) __result -= DepthsId;
        }

        // ---- Extended Televator's own creatures on Depths floors -----------------------------------
        // Extended Televator decides what a Mythril Turabada or a Fire Wyrm really is from the mine floor
        // of the cave chunk it stands in ("Cave Layer N"): which custom metal the Turabada is made of
        // (and so which ore it drops), whether it is a Bellows, and whether a Fire Wyrm gets its fire.
        // A Depths chunk is not a mine floor, so it reads as floor 0 and everything on it stays stock.
        // From Depths floor 41 down each floor answers with the mine floor whose creatures it borrows.
        // Both the server and every game ask the same question, so they agree on what each creature is.
#if !FOREST_CLIENT
        static bool depthsTelevatorCreatures;
#endif
        [ThreadStatic] static bool depthsStockPopulationSpawning;

        internal static int DepthsMineFloor(int floor)
        {
            if (floor < 41 || floor > DepthsFloors) return 0;
            if (floor == 50) return 100;    // Mine Warden: Fire Wyrms can stand with it
            if (floor == 100) return 200;   // Heartroot Guardian: Death Steel escorts
            if (floor % 10 == 0) return 0;  // the other camps hold no creatures
            if (floor < 50) return 100;     // Old Mine: Fire Wyrms; Turabada stay stock
            if (floor < 60) return 116;     // Ruin Halls: Crysteel
            if (floor < 70) return 131;     // Wyrm Nests: Jade Steel
            if (floor < 76) return 146;     // Deep Crystal, upper half: Ember Steel
            if (floor < 80) return 161;     // Deep Crystal, lower half: Pink Diamond
            if (floor < 90) return 176;     // Phantom Crypt: Light & Dark Steel
            if (floor < 96) return 195;     // Heartwood, upper half: Death Steel
            // Heartwood's last four floors: Bellows Turabada (ember, ember, greenfire, violet).
            return floor == 96 ? 204 : floor == 97 ? 212 : floor == 98 ? 224 : 240;
        }

        static void InstallDepthsTelevatorCreatures(HarmonyLib.Harmony h)
        {
            try
            {
                var mines = AccessTools.TypeByName("Televator200.DeepMines");
                var getFloor = mines == null ? null : AccessTools.Method(mines, "GetFloor", new[] { typeof(Chunk) });
                if (getFloor == null || getFloor.ReturnType != typeof(int)) { MelonLogger.Warning("FOREST_DEPTHS_TELEVATOR_CREATURES missing DeepMines.GetFloor; Depths creatures stay stock."); return; }
                h.Patch(getFloor, postfix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsTelevatorFloor)));
#if !FOREST_CLIENT
                depthsTelevatorCreatures = true;
                // Extended Televator also re-rolls what the cave's own population spawns on a deep mine floor.
                // The Depths name their own creatures band by band, so that re-roll stays out: while the game
                // picks a population creature, a Depths chunk still reads as floor 0. Our first prefix runs
                // before Extended Televator's and the last one after it.
                var spawn = AccessTools.Method(typeof(Alta.Populations.PopulationSample), "SpawnRandom");
                if (spawn != null)
                {
                    h.Patch(spawn, prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsStockSpawnBegin)) { priority = HarmonyLib.Priority.First });
                    h.Patch(spawn, prefix: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsStockSpawnEnd)) { priority = HarmonyLib.Priority.Last },
                        finalizer: new HarmonyMethod(typeof(ForestRewriteMod), nameof(DepthsStockSpawnEnd)) { priority = HarmonyLib.Priority.Last });
                }
                else MelonLogger.Warning("FOREST_DEPTHS_TELEVATOR_CREATURES missing PopulationSample.SpawnRandom; the mine's re-roll stays on.");
#endif
                MelonLogger.Msg("FOREST_DEPTHS_TELEVATOR_CREATURES patched (Depths floors 41-100 borrow mine floors 100-240)");
            }
            catch (Exception e) { MelonLogger.Warning("FOREST_DEPTHS_TELEVATOR_CREATURES could not patch: " + e.Message); }
        }

        static void DepthsTelevatorFloor(Chunk chunk, ref int __result)
        {
            if (__result != 0 || depthsStockPopulationSpawning || chunk == null) return;
            var streamer = chunk.GetComponent<CaveLayerStreamer>();
            if (streamer != null && IsDepthsId(streamer.LayerIdentifier)) __result = DepthsMineFloor(DepthsFloorNumber(streamer.LayerIdentifier));
        }

        static void DepthsStockSpawnBegin() { depthsStockPopulationSpawning = true; }
        static void DepthsStockSpawnEnd() { depthsStockPopulationSpawning = false; }
    }
}
