using System;
using System.Threading;
using BetterWorlds.Director.Core;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>Logs the first failure inside ONE worldgen patch (never again: these run millions of times, on worker threads). Each patch owns its own latch.</summary>
internal sealed class FailureLatch
{
    private int reported;

    public void Report(string patch, Exception ex)
    {
        if (Interlocked.Exchange(ref reported, 1) != 0) return;
        BetterWorldsDirector.Log?.LogError($"[BetterLands] {patch} threw and was bypassed (terrain keeps vanilla values for that call): {ex}");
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
/// WorldGenerator.GetBiomeHeight: (prefix) a biome LABEL that BetterLands forced must not switch the vanilla height function; (postfix)
/// imported heightmap and elevation profile (with Better Continents' terrain keys, <see cref="BcHeights"/>: the biome noise follows <c>biome</c>, the label after every prefix, as BC10's postfix reads it). Runs on HeightmapBuilder worker threads: immutable snapshot read once, no Unity objects,
/// no allocation. Priority VeryHigh: runs before the Mountains module's postfix (High), which lifts on top of the profiled base.
/// The prefix must run AFTER the Mountains prefix (First) so that the labels are undone in the reverse order they were applied.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
internal static class Patch_GetBiomeHeight
{
    private static readonly FailureLatch PrefixLatch = new();
    private static readonly FailureLatch PostfixLatch = new();

    [HarmonyPriority(HarmonyLib.Priority.VeryHigh)]
    private static void Prefix(ref Heightmap.Biome biome, float wx, float wy)
    {
        try
        {
            LandsLabeling.RestoreLabelForHeight(ref biome, wx, wy);
        }
        catch (Exception ex)
        {
            PrefixLatch.Report("GetBiomeHeight prefix", ex);
        }
    }

    [HarmonyPriority(HarmonyLib.Priority.VeryHigh)]
    private static void Postfix(WorldGenerator __instance, Heightmap.Biome biome, float wx, float wy, ref float __result)
    {
        try
        {
            LandsWorldState s = LandsRuntime.State;
            // A world that applies Better Continents' terrain keys beyond Blend / Add / Mask (Override All off, the noise, the centre clamp, the alpha, the noise stack): BC10's heights (BcHeights); every other world as
            // before. (A world shaped by the noise stack alone has no heightmap and so an inert state; its snapshot still mixes in a rough map.)
            BcHeights? bc = BcHeights.For(s);
            if (bc == null && (s.IsInert || !s.ModifiesHeights)) return;
            if (__instance.m_world.m_menu) return;
            __result = bc != null ? bc.ApplyHeights(__instance, s, biome, wx, wy, __result) : LandsLabeling.ApplyHeights(s, wx, wy, __result);
        }
        catch (Exception ex)
        {
            PostfixLatch.Report("GetBiomeHeight postfix", ex);
        }
    }
}

/// <summary>
/// WorldGenerator.GetBiomeHeight, LAST structural step: adds the world-level terrain delta layer (terrain_delta.png, see <see cref="TerrainDeltaLayer"/>)
/// to the final height. Priority Normal: after BetterLands (VeryHigh: heightmap + profile) and BetterMountains (High: ranges), so a player's edit is
/// exactly "this much higher / lower than what is there"; before the Oceans polar postfix (Low). Same threading rules as every worldgen patch:
/// one immutable snapshot read once, no Unity objects, no allocation, a failure only skips the delta for that call.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
internal static class Patch_TerrainDelta_GetBiomeHeight
{
    private static readonly FailureLatch Latch = new();

    [HarmonyPriority(HarmonyLib.Priority.Normal)]
    private static void Postfix(WorldGenerator __instance, float wx, float wy, ref float __result)
    {
        try
        {
            LandsWorldState s = LandsRuntime.State;
            // IsInert is true on Better Continents worlds and in the Director's BC Legacy mode: a terrain_delta.png that happens to sit in such a
            // world's folder must not move the ground (strict identity, CONTRACT ADDENDUM 2).
            if (s.IsInert || s.Delta == null) return;
            if (__instance.m_world.m_menu) return;
            __result = LandsLabeling.ApplyDelta(s, wx, wy, __result);
        }
        catch (Exception ex)
        {
            Latch.Report("terrain delta postfix", ex);
        }
    }
}

/// <summary>
/// WorldGenerator.GetBiome: (1) biomemap.png is authoritative where it has an opinion; (2) otherwise, where the ground was moved by an
/// imported heightmap or the elevation profile, the biome follows the FINAL elevation (ocean only where the ground is really deep
/// water; land where it was lifted out of the sea; Mountain on peaks). See <see cref="LandsLabeling"/> for the rules and for why none of
/// this can change a height. Priority VeryHigh: first postfix, so the Mountains module (High) and the Oceans polar removal (Low) refine this result.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiome), new[] { typeof(float), typeof(float), typeof(float), typeof(bool) })]
internal static class Patch_GetBiome
{
    private static readonly FailureLatch Latch = new();

    [HarmonyPriority(HarmonyLib.Priority.VeryHigh)]
    private static void Postfix(WorldGenerator __instance, float wx, float wy, float oceanLevel, bool waterAlwaysOcean, ref Heightmap.Biome __result)
    {
        try
        {
            PaintedBiome.Clear();                 // no mark from an earlier call on this thread may reach BetterMountains (set again below when this label is painted)
            LandsWorldState s = LandsRuntime.State;
            if (s.IsInert || waterAlwaysOcean) return;
            if (__instance.m_world.m_menu) return;

            var probe = new WorldHeightProbe(__instance);
            __result = LandsLabeling.OnGetBiome(ref probe, s, wx, wy, __result, oceanLevel);
        }
        catch (Exception ex)
        {
            Latch.Report("GetBiome postfix", ex);
        }
    }
}
