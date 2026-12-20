using System;
using System.Threading;
using BetterWorlds.Director.Core;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Mountains.Core;

/// <summary>Logs the first failure inside ONE worldgen patch (never again: these run millions of times, on worker threads). Each patch owns its own latch.</summary>
internal sealed class FailureLatch
{
    private int reported;

    public void Report(string patch, Exception ex)
    {
        if (Interlocked.Exchange(ref reported, 1) != 0) return;
        BetterWorldsDirector.Log?.LogError($"[BetterMountains] {patch} threw and was bypassed (terrain keeps its vanilla values for that call): {ex}");
    }
}

/// <summary>Runs the whole height pipeline (every patch) for a label at a point. A struct, so using it allocates nothing.</summary>
internal readonly struct WorldHeightProbe : IHeightProbe
{
    private readonly WorldGenerator worldGen;

    public WorldHeightProbe(WorldGenerator worldGen) { this.worldGen = worldGen; }

    public float FinalHeight(Heightmap.Biome biome, float wx, float wz) => worldGen.GetBiomeHeight(biome, wx, wz, out Color _);
}

/// <summary>
/// GetBiomeHeight:
///   prefix  - a Mountain LABEL that this module forced onto ground that is not naturally mountain must not switch vanilla to its
///             snow-mountain height function (about 2b - 0.4: tens of metres LOWER than the lowland function), because that made a step
///             or trench ring at the edge of the biome (audit H4). Only the label this module itself put at exactly this position is
///             undone, so the corner-biome blend of HeightmapBuilder.Build stays vanilla (audit review M1).
///   postfix - the range profile, applied on the vanilla height (and on the Lands profile that ran before it).
/// Prefix priority First: it runs before the Lands prefix (VeryHigh), so labels are undone in the reverse order they were applied.
/// Postfix priority High: after BetterLands (VeryHigh) so the ceiling applies to the final, profiled base.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
internal static class Patch_Mountains_GetBiomeHeight
{
    private static readonly FailureLatch PrefixLatch = new();
    private static readonly FailureLatch PostfixLatch = new();

    [HarmonyPriority(HarmonyLib.Priority.First)]
    private static void Prefix(ref Heightmap.Biome biome, float wx, float wy)
    {
        try
        {
            MountainLabeling.RestoreLabelForHeight(ref biome, wx, wy);
        }
        catch (Exception ex)
        {
            PrefixLatch.Report("GetBiomeHeight prefix", ex);
        }
    }

    [HarmonyPriority(HarmonyLib.Priority.High)]
    private static void Postfix(WorldGenerator __instance, float wx, float wy, ref float __result)
    {
        try
        {
            MountainSet set = MountainSpineEngine.Current;
            if (set.IsEmpty) return;
            if (__instance.m_world.m_menu) return;
            __result = set.Apply(wx, wy, __result);
        }
        catch (Exception ex)
        {
            PostfixLatch.Report("GetBiomeHeight postfix", ex);
        }
    }
}

/// <summary>
/// GetBiome: inside a range corridor the biome follows the FINAL elevation: Mountain where the ground is at or above 80 m (vanilla's own
/// threshold), and land instead of Ocean where a ridge lifted the sea floor above the Ocean cut-off. Elsewhere vanilla is untouched.
/// Priority High: after BetterLands (VeryHigh, which may have applied a biomemap), before the Oceans polar removal (Low).
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiome), new[] { typeof(float), typeof(float), typeof(float), typeof(bool) })]
internal static class Patch_Mountains_GetBiome
{
    private static readonly FailureLatch Latch = new();

    [HarmonyPriority(HarmonyLib.Priority.High)]
    private static void Postfix(WorldGenerator __instance, float wx, float wy, bool waterAlwaysOcean, ref Heightmap.Biome __result)
    {
        try
        {
            if (waterAlwaysOcean) return;
            MountainSet set = MountainSpineEngine.Current;
            if (set.IsEmpty) return;
            if (__instance.m_world.m_menu) return;

            var probe = new WorldHeightProbe(__instance);
            __result = MountainLabeling.OnGetBiome(ref probe, set, wx, wy, __result);
        }
        catch (Exception ex)
        {
            Latch.Report("GetBiome postfix", ex);
        }
    }
}
