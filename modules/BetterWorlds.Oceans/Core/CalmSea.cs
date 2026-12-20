// Derived from Better Continents 10 (LGPL-2.1, by Wubarrk): WorldGeneratorPatch.DeepNorthWaveFadePrefix and its Patcher row ("Deep North Water").
using System;
using System.Reflection;
using BetterWorlds.Director.Core.Maps;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// The Deep North's calm sea following the world's maps (matrix 1.14; Better Continents 10's "Deep North Water", its <c>DeepNorthWaveFadePrefix</c>). The game calms the sea north of its own circle:
    /// <c>WorldGenerator.DeepNorthWaveFade</c> (0 = full waves, 1 = calm) is what ships, swimmers and fish float on (<c>WaterVolume.CalcWave</c>, <c>Fish</c>). With this on, the fade is the cold map's cold
    /// (<c>clamp01(Coldmap Scale x value)</c>) where the world has a cold map, else 1 on painted DeepNorth and 0 on any other painted biome (a world made by 0.11.2 or later, where the biome map has an opinion),
    /// else the game's own.
    /// <para>
    /// CAVEAT, the reason it is opt-in and off for every world unless its <c>oceans_worldgen.json</c> says <c>"DeepNorthCalmSea": true</c>: the water shader draws the waves on the GPU by the game's own circle,
    /// and a mod cannot move that. So where the cold map and the circle disagree, boats and fish float on a calm sea under big drawn waves (or bob on waves under a calm drawn sea), exactly as in Better
    /// Continents 10.
    /// </para>
    /// The patch exists only while a world that wants it is loaded (a world that does not runs the game's method untouched). The prefix reads one volatile flag and the published cold state, allocates
    /// nothing and never throws: <c>DeepNorthWaveFade</c> is asked for every floating thing every frame.
    /// </summary>
    public static class CalmSea
    {
        public const string HarmonyId = "com.wubarrk.betterworlds.oceans.calmsea";

        /// <summary>The caveat, as the log, the F7 Oceans line and the docs say it.</summary>
        public const string Caveat = "the water shader still draws the waves by the game's own circle, so boats and fish can float on a calm sea under big drawn waves (or on waves under a calm drawn sea) where the maps and the circle disagree";

        private static volatile bool on;
        private static Harmony? harmony;
        private static bool patched;
        private static string? problem;

        /// <summary>The loaded world wants it and the patch is in place.</summary>
        public static bool On => on;

        /// <summary>
        /// The calm-sea fade at (wx, wz) for a world that wants it (<paramref name="wanted"/>): true with the fade (0 waves .. 1 calm) where the world's maps decide, false where the game's own fade stands
        /// (nothing wanted, or no cold map and no painted opinion). Pure but for the published painted map (<see cref="PaintedHazards"/>, itself gated per world).
        /// </summary>
        public static bool TryFade(bool wanted, ColdState cold, float wx, float wz, out double fade)
        {
            fade = 0.0;
            if (!wanted) return false;
            if (cold != null && cold.Active)
            {
                fade = Mathf.Clamp01(cold.Cold(wx, wz));
                return true;
            }
            if (PaintedHazards.TryDeepNorth(wx, wz, out bool deepNorth))
            {
                fade = deepNorth ? 1.0 : 0.0;
                return true;
            }
            return false;
        }

        /// <summary><c>WorldGenerator.DeepNorthWaveFade(float wx, float wy)</c> (static; the game's wy is world Z).</summary>
        private static bool DeepNorthWaveFadePrefix(float wx, float wy, ref double __result)
        {
            try
            {
                if (!on) return true;
                if (!TryFade(true, ColdMap.Current, wx, wy, out double fade)) return true;
                __result = fade;
                return false;
            }
            catch
            {
                return true;            // the game's own fade
            }
        }

        private static MethodBase? Target() => AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.DeepNorthWaveFade), new[] { typeof(float), typeof(float) });

        /// <summary>
        /// Switches it for the loaded world: patched while <paramref name="wanted"/>, unpatched otherwise (a world without it runs the game's method untouched). Returns the line for the log and the
        /// tab. Main thread; never throws.
        /// </summary>
        public static string Apply(bool wanted)
        {
            try
            {
                if (wanted && !patched)
                {
                    MethodBase? target = Target();
                    if (target == null) throw new MissingMethodException("WorldGenerator.DeepNorthWaveFade(float, float) is not in this game");
                    harmony ??= new Harmony(HarmonyId);
                    harmony.CreateProcessor(target).AddPrefix(new HarmonyMethod(typeof(CalmSea).GetMethod(nameof(DeepNorthWaveFadePrefix), BindingFlags.Static | BindingFlags.NonPublic))).Patch();
                    patched = true;
                }
                else if (!wanted && patched)
                {
                    MethodBase? target = Target();
                    if (target != null) harmony?.Unpatch(target, typeof(CalmSea).GetMethod(nameof(DeepNorthWaveFadePrefix), BindingFlags.Static | BindingFlags.NonPublic));
                    patched = false;
                }
                problem = null;
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                wanted = false;
            }
            on = wanted && patched;
            return StatusLine();
        }

        /// <summary>One line for the F7 Oceans tab and the log.</summary>
        public static string StatusLine()
        {
            if (problem != null) return $"Deep North calm sea: the game's own circle (the calm-sea patch could not be applied: {problem}).";
            if (!on) return "Deep North calm sea: the game's own circle (oceans_worldgen.json DeepNorthCalmSea off; on, it follows the cold map like Better Continents' Deep North Water, but " + Caveat + ").";
            ColdState cold = ColdMap.Current;
            string source = cold.Active ? "the cold map" : PaintedHazards.Active ? "the painted Deep North of the biome map (the game's circle where it has no opinion)" : "nothing yet: no cold map and no painted biome map, so the game's circle";
            return $"Deep North calm sea: follows {source} (DeepNorthCalmSea on). CAVEAT: {Caveat}.";
        }
    }
}
