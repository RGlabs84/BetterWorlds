using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Lakes.Core;

namespace BetterWorlds.Lakes.Patches
{
    /// <summary>
    /// Replaces the O(N^2) lake-point merge of WorldGenerator.FindLakes with a spatial grid. The result is identical to vanilla
    /// (verified point for point, bit for bit, including tie-breaking), so it does not change any world; it only makes world creation faster.
    /// The game's own code needs minutes for the lake points of a world laid out to 32 km (about 200,000) and hours for 100 km (up to 2 million);
    /// this takes a few seconds even there (<see cref="LakeMergeEngine"/>). Any exception falls back to the vanilla method.
    /// This is the ONLY patch of MergePoints in BetterWorlds: the world-size layout group (Better Continents' counterpart lives in its layout group) leaves it to this module.
    /// </summary>
    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.MergePoints))]
    public static class WorldGenLakeMergePatch
    {
        public static bool Enabled = true;

        [HarmonyPrefix]
        public static bool Prefix(List<Vector2> points, float range, ref List<Vector2> __result)
        {
            // Disabled (or a Better Continents world, where BC10 merges lakes itself): vanilla MergePoints runs untouched.
            if (!Enabled || LakeRuntime.LegacyWorld || points == null || points.Count < LakeMergeEngine.FastAbove)
                return true;

            try
            {
                int count = points.Count;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var merged = LakeMergeEngine.Merge(points, range);
                if (merged != null)
                {
                    __result = merged;
                    BetterWorlds.Director.Core.BetterWorldsDirector.Log?.LogInfo($"[BetterLakes] Fast lake merge: {count} lake points -> {merged.Count} lakes in {watch.ElapsedMilliseconds} ms (the same lakes as the game's own merge, which is quadratic).");
                    return false;
                }
            }
            catch (Exception ex)
            {
                BetterWorlds.Director.Core.BetterWorldsDirector.Log?.LogWarning($"[BetterLakes] Fast lake merge failed ({ex.Message}); using vanilla MergePoints.");
            }
            return true;
        }
    }
}
