using System;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Oceans.Core;

namespace BetterWorlds.Oceans.Patches
{
    /// <summary>
    /// "Remove Ashlands / Deep North": turns the vanilla polar rings into open ocean.
    /// <para>
    /// THREAD SAFETY: <c>GetBiome</c> and <c>GetBiomeHeight</c> run on HeightmapBuilder worker threads. These patches read the immutable
    /// <see cref="PolarSnapshot"/> once, use only pure maths, never allocate or log, and swallow every exception (an exception on that thread
    /// would kill the builder and the main thread would wait for it forever).
    /// </para>
    /// <para>Ring predicates are the vanilla ones (<see cref="PolarWorldgen.AshlandsRing"/>), so only the true rim is touched, and the height
    /// is blended smoothly over <see cref="PolarWorldgen.BlendMetres"/> instead of cut at a latitude.</para>
    /// </summary>
    [HarmonyPatch]
    public static class WorldGenPolarPatch
    {
        // Runs after Lands (VeryHigh) and Mountains (High) so their biome/height decisions are final before the rim is removed.
        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiome), new[] { typeof(float), typeof(float), typeof(float), typeof(bool) })]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Low)]
        public static void GetBiome_Postfix(WorldGenerator __instance, float wx, float wy, ref Heightmap.Biome __result)
        {
            try
            {
                PolarSnapshot s = PolarWorldgen.Current;
                if (!s.Any) return;
                World? world = __instance.m_world;
                if (world == null || world.m_menu) return;

                // A removed biome label (only a Lands profile can still produce one) always becomes Ocean.
                if ((s.RemoveAshlands && __result == Heightmap.Biome.AshLands) || (s.RemoveDeepNorth && __result == Heightmap.Biome.DeepNorth))
                {
                    __result = Heightmap.Biome.Ocean;
                    return;
                }

                if (s.RemoveAshlands && ShouldBeOcean(__instance, __result, wx, wy, PolarWorldgen.AshlandsRing(wx, wy)))
                {
                    __result = Heightmap.Biome.Ocean;
                }
                else if (s.RemoveDeepNorth && ShouldBeOcean(__instance, __result, wx, wy, PolarWorldgen.DeepNorthRing(wx, wy)))
                {
                    __result = Heightmap.Biome.Ocean;
                }
            }
            catch
            {
                // keep the vanilla result; never throw on a worker thread
            }
        }

        /// <summary>
        /// Label rule inside the removed ring. Past the blend band everything is Ocean (the height is at the floor there). Inside the band the terrain is still being lowered
        /// (see the height postfix), so a point keeps the label it came with while it is still dry land; it turns into Ocean exactly when its FINAL
        /// height is at or below sea level. Without this, a Lands profile or imported heightmap that raises the
        /// land here would leave a strip of dry land labelled Ocean (no vegetation, spawns or locations).
        /// The nested GetBiomeHeight call never calls GetBiome, so there is no recursion; it allocates nothing.
        /// </summary>
        private static bool ShouldBeOcean(WorldGenerator wg, Heightmap.Biome current, float wx, float wy, double ring)
        {
            if (ring <= 0.0) return false;
            if (ring >= PolarWorldgen.BlendMetres) return true;
            float finalHeight = wg.GetBiomeHeight(current, wx, wy, out _);
            return finalHeight <= PolarWorldgen.SeaLevelY;
        }

        // NOTE: in GetBiomeHeight the "wy" parameter is world Z.
        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Low)]
        public static void GetBiomeHeight_Postfix(WorldGenerator __instance, float wx, float wy, ref float __result)
        {
            try
            {
                PolarSnapshot s = PolarWorldgen.Current;
                if (!s.Any) return;
                World? world = __instance.m_world;
                if (world == null || world.m_menu) return;

                float h = __result;
                if (s.RemoveAshlands)
                {
                    float w = PolarWorldgen.Blend(PolarWorldgen.AshlandsRing(wx, wy));
                    if (w > 0f) h += (Math.Min(h, PolarWorldgen.FloorY) - h) * w;
                }
                if (s.RemoveDeepNorth)
                {
                    float w = PolarWorldgen.Blend(PolarWorldgen.DeepNorthRing(wx, wy));
                    if (w > 0f) h += (Math.Min(h, PolarWorldgen.FloorY) - h) * w;
                }
                __result = h;
            }
            catch
            {
                // keep the vanilla height
            }
        }
    }

    // NOTE (DeepNorthWaveFade and the vanilla "gap" ramps): the Deep North wave fade (WorldGenerator.DeepNorthWaveFade) and the Ashlands /
    // Deep North height ramps (CreateAshlandsGap / CreateDeepNorthGap) are left untouched on purpose. The gaps flatten the terrain around
    // the ring, which only helps the removal blend; the wave fade is also computed on the GPU, so changing the CPU copy would only make
    // buoyancy disagree with what is drawn. The same holds for the cold map (coldmap.png, ColdMapPatch): Better Continents 10 moved the calm
    // Deep North sea with it (its DeepNorthWaveFadePrefix, clamp01(cold)), but only on the CPU, so ships and fish rode a calm sea under big
    // drawn waves there (and big waves under a calm drawn sea in the game's own ring). BetterWorlds leaves the calm sea on the game's ring,
    // where what is drawn and the buoyancy agree; the cold map moves the weather, snow, rivers, ice and hypothermia, not the waves.
    // Since 0.11.2 a world can opt in to Better Continents' behaviour anyway, with that caveat (oceans_worldgen.json "DeepNorthCalmSea": true, off for
    // every world unless it says so; Core/CalmSea.cs patches DeepNorthWaveFade only while such a world is loaded).

    /// <summary>
    /// The real hazard predicates. Vanilla decides "is this the Ashlands / Deep North" through these static functions: boiling sea heat
    /// (<c>Character.UpdateAshlandsWater</c>, <c>Ship.TakeAshlandsDamage</c>, <c>Minimap</c>), ash weather (<c>EnvMan</c>), lava
    /// (<c>Character.UpdateLava</c>) and Deep North snow building (<c>TerrainComp</c>). With the rim removed they must all say "no".
    /// </summary>
    [HarmonyPatch]
    public static class PolarHazardPatch
    {
        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.IsAshlands))]
        [HarmonyPostfix]
        public static void IsAshlands_Postfix(ref bool __result)
        {
            if (!__result) return;
            try
            {
                if (PolarWorldgen.Current.RemoveAshlands && !InMenuWorld()) __result = false;
            }
            catch { /* keep the vanilla answer; never throw on a worker thread */ }
        }

        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.IsDeepnorth))]
        [HarmonyPostfix]
        public static void IsDeepnorth_Postfix(ref bool __result)
        {
            if (!__result) return;
            try
            {
                if (PolarWorldgen.Current.RemoveDeepNorth && !InMenuWorld()) __result = false;
            }
            catch { /* keep the vanilla answer */ }
        }

        // The Vector2 / Vector3 overloads forward to this one.
        [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetAshlandsOceanGradient), new[] { typeof(float), typeof(float) })]
        [HarmonyPostfix]
        public static void GetAshlandsOceanGradient_Postfix(ref float __result)
        {
            try
            {
                if (PolarWorldgen.Current.RemoveAshlands && !InMenuWorld()) __result = -1f;
            }
            catch { /* keep the vanilla answer */ }
        }

        // Contract §7: the menu world is always vanilla. (The snapshot is also None there; this is the belt to that braces.)
        private static bool InMenuWorld()
        {
            WorldGenerator? wg = WorldGenerator.instance;
            World? world = wg != null ? wg.m_world : null;
            return world != null && world.m_menu;
        }
    }

    /// <summary>
    /// Vanilla's location generator picks a random point of each location's biome; an empty biome (the removed one) throws and aborts the
    /// whole generation. Locations that only exist in a removed biome are disabled, mixed masks lose the removed bits.
    /// </summary>
    [HarmonyPatch]
    public static class PolarLocationPatch
    {
        [HarmonyPatch(typeof(ZoneSystem), nameof(ZoneSystem.GenerateLocations))]
        [HarmonyPrefix]
        public static void GenerateLocations_Prefix(ZoneSystem __instance)
        {
            try
            {
                PolarLocations.Apply(__instance);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[BetterOceans] Could not adjust locations for the removed polar biomes: {ex}");
            }
        }
    }
}
