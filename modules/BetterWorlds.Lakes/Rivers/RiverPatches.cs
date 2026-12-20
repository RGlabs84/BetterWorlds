using System;
using System.Threading;
using HarmonyLib;

namespace BetterWorlds.Lakes.Rivers
{
    /// <summary>Logs the first failure inside ONE worldgen patch (never again: these run millions of times, on worker threads). Each patch owns its own latch.</summary>
    internal sealed class FailureLatch
    {
        private int reported;

        public void Report(string patch, Exception ex)
        {
            if (Interlocked.Exchange(ref reported, 1) != 0) return;
            Log.Error($"{patch} threw and was bypassed (terrain keeps its previous value for that call): {ex}");
        }
    }

    /// <summary>
    /// WorldGenerator.GetBiomeHeight postfix: carved natural lake basins (LakeDefinition.CarveBasin = true).
    /// Priority 325: right after Mountains (High/400) and before RiverCarve (320), so outlet rivers and waterfalls
    /// cleanly breach the closed shoreline rim. Worker-thread safe, zero allocation.
    /// </summary>
    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
    internal static class Patch_LakeBasins_GetBiomeHeight
    {
        private static readonly FailureLatch Latch = new FailureLatch();

        [HarmonyPriority(325)]
        private static void Postfix(WorldGenerator __instance, float wx, float wy, bool preGeneration, ref float __result)
        {
            try
            {
                Core.LakeBasinSet set = Core.LakeBasinSet.Current;
                if (set.IsEmpty || preGeneration || BetterWorlds.Director.Core.NaturalGround.Suspended) return;
                if (__instance.m_world.m_menu) return;
                __result = set.Apply(wx, wy, __result);
            }
            catch (Exception ex)
            {
                Latch.Report("GetBiomeHeight lake-basin postfix", ex);
            }
        }
    }

    /// <summary>
    /// WorldGenerator.GetBiomeHeight postfix: the river carve (WATER-DESIGN 3.3.3). Priority 320 (LowerThanNormal + 20): after Lands (VeryHigh), Mountains (High) and the
    /// terrain delta (Normal), before the road carve (300) and the Oceans polar removal (Low), as the table of CONTRACT A5.4 says. It only LOWERS the height.
    ///
    /// Worker-thread contract (CONTRACT section 7): one volatile read of an immutable snapshot, pure arithmetic, no allocation, no logging; any exception keeps the
    /// height and is logged once. Skipped for the menu world, for the pre-generation height (vanilla's own rivers and lakes are placed from it and must not depend on
    /// rivers.json) while a thread holds <see cref="RiverCarve.Suppress"/> and while the Director's <c>NaturalGround.Suspended</c> is set (Routes reads the natural ground under it). A Better Continents legacy world publishes an empty set.
    /// </summary>
    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
    internal static class Patch_Rivers_GetBiomeHeight
    {
        private static readonly FailureLatch Latch = new FailureLatch();

        [HarmonyPriority(320)]
        private static void Postfix(WorldGenerator __instance, float wx, float wy, bool preGeneration, ref float __result)
        {
            try
            {
                RiverSet set = RiverSet.Current;
                if (set.IsEmpty || preGeneration || RiverCarve.Suppressed || BetterWorlds.Director.Core.NaturalGround.Suspended) return;   // Suspended: Routes reads the natural ground (CONTRACT A5.4 / REQUESTS Roads)
                if (__instance.m_world.m_menu) return;
                float h = __result;
                float carved = set.Carve(wx, wy, h);
                if (carved < h)
                {
                    __result = carved;
                    CarveProof.First(wx, wy, h - carved, set);
                }
            }
            catch (Exception ex)
            {
                Latch.Report("GetBiomeHeight river postfix", ex);
            }
        }
    }
}
