using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using BetterWorlds.Vegetation.Core;

namespace BetterWorlds.Vegetation.Patches
{
    /// <summary>
    /// Adjusts the shared <c>ZoneVegetation</c> entries for the duration of ONE <c>ZoneSystem.PlaceVegetation</c> call (one 64 m chunk, main thread)
    /// and puts every value back in a finalizer, so the game's shared data is never left changed and nothing accumulates between chunks.
    /// Chunk generation only runs on the host / dedicated server, so this is where the settings take effect.
    /// Also Better Continents' vegetation map <c>+Plant</c> (<see cref="VegetationMap"/>): decided at the zone's centre, every entry of that plant gets every biome
    /// for this zone (its biome mask, put back in the finalizer), after the density was worked out with its own biome.
    /// </summary>
    [HarmonyPatch(typeof(ZoneSystem), "PlaceVegetation")]
    public static class ZoneVegetationPatch
    {
        public static bool Enabled = true;

        // Scratch storage for the originals (PlaceVegetation is not re-entrant and runs on the main thread).
        private static ZoneSystem.ZoneVegetation[] saved = new ZoneSystem.ZoneVegetation[256];
        private static float[] savedMin = new float[256];
        private static float[] savedMax = new float[256];
        private static float[] savedScaleMax = new float[256];
        private static float[] savedMaxAlt = new float[256];
        private static int savedCount;
        // The vegetation map's +Plant: the entries whose biome mask this call changed, and their own masks.
        private static ZoneSystem.ZoneVegetation[] savedBiomeVeg = new ZoneSystem.ZoneVegetation[64];
        private static Heightmap.Biome[] savedBiome = new Heightmap.Biome[64];
        private static int savedBiomeCount;
        private static bool warned;

        [HarmonyPrefix]
        public static void Prefix(ZoneSystem __instance, Vector2s zoneID, Vector3 zoneCenterPos, out bool __state)
        {
            __state = false;
            savedCount = 0;
            savedBiomeCount = 0;
            if (VegetationState.LegacyWorld || __instance == null || __instance.m_vegetation == null) return;
            ApplyDensity(__instance, zoneCenterPos, ref __state);
            // After the density, which reads each entry's own biome.
            ApplyVegetationMap(__instance, zoneCenterPos, ref __state);
        }

        // Density, scale variance and the treeline (vegetation.json).
        private static void ApplyDensity(ZoneSystem __instance, Vector3 zoneCenterPos, ref bool __state)
        {
            if (!Enabled) return;
            VegetationConfig cfg = VegetationState.Config;
            if (cfg == null) return;

            try
            {
                var list = __instance.m_vegetation;
                if (list.Count > saved.Length) Grow(list.Count);

                Heightmap.Biome chunkBiome = WorldGenerator.instance != null ? WorldGenerator.instance.GetBiome(zoneCenterPos) : Heightmap.Biome.None;
                float variance = Mathf.Clamp(cfg.TreeScaleVariance, 0.5f, 2.5f);

                __state = true;   // from here on the finalizer must restore
                for (int i = 0; i < list.Count; i++)
                {
                    ZoneSystem.ZoneVegetation veg = list[i];
                    if (veg == null || !veg.m_enable || veg.m_prefab == null) continue;

                    saved[savedCount] = veg;
                    savedMin[savedCount] = veg.m_min;
                    savedMax[savedCount] = veg.m_max;
                    savedScaleMax[savedCount] = veg.m_scaleMax;
                    savedMaxAlt[savedCount] = veg.m_maxAltitude;
                    savedCount++;

                    float mult = cfg.GlobalDensityMultiplier
                                 * FloraDensityEngine.GetBiomeMultiplier(veg.m_biome, chunkBiome, cfg)
                                 * FloraDensityEngine.ZoneDensity(veg, zoneCenterPos, cfg);
                    mult = Mathf.Clamp(mult, 0.05f, 5f);
                    if (Mathf.Abs(mult - 1f) > 0.0001f)
                    {
                        FloraDensityEngine.ScaleCounts(veg.m_min, veg.m_max, mult, out float nMin, out float nMax);
                        veg.m_min = nMin;
                        veg.m_max = nMax;
                    }

                    if (Mathf.Abs(variance - 1f) > 0.0001f)
                        veg.m_scaleMax = Mathf.Max(veg.m_scaleMin, veg.m_scaleMax * variance);

                    if (cfg.EnableTreelineFade && FloraDensityEngine.IsTree(veg))
                        veg.m_maxAltitude = Mathf.Min(veg.m_maxAltitude, cfg.TreelineAltitude);
                }
            }
            catch (Exception ex)
            {
                if (!warned) { warned = true; VegetationState.Log?.LogError($"[BetterVegetation] Prefix failed (originals are restored; vanilla placement continues): {ex}"); }
            }
        }

        /// <summary>
        /// The vegetation map's <c>+Plant</c> at the zone's centre (Better Continents' <c>ApplyVegetationMap</c>): each entry of an enabled plant gets every biome for this call (the finalizer puts its own
        /// mask back). Runs after the density, which reads the entry's own biome. Never throws.
        /// </summary>
        private static void ApplyVegetationMap(ZoneSystem zs, Vector3 zoneCenterPos, ref bool state)
        {
            try
            {
                BetterWorlds.Director.Core.Maps.VegetationMapData? map = VegetationMap.Current;
                if (map == null) return;
                BetterWorlds.Director.Core.Maps.BcSpawnEntry? entry = map.Map.EntryAt(zoneCenterPos.x, zoneCenterPos.z);
                if (entry == null || entry.Enabled.Count == 0) return;
                var list = zs.m_vegetation;
                for (int i = 0; i < list.Count; i++)
                {
                    ZoneSystem.ZoneVegetation veg = list[i];
                    if (veg == null) continue;
                    string? name = VegetationMap.NameOf(veg);
                    if (name == null || !entry.HasEnabled(name)) continue;
                    if (savedBiomeCount >= savedBiomeVeg.Length)
                    {
                        Array.Resize(ref savedBiomeVeg, savedBiomeVeg.Length * 2);
                        Array.Resize(ref savedBiome, savedBiome.Length * 2);
                    }
                    savedBiomeVeg[savedBiomeCount] = veg;
                    savedBiome[savedBiomeCount] = veg.m_biome;
                    savedBiomeCount++;
                    state = true;      // from here on the finalizer must restore
                    veg.m_biome = (Heightmap.Biome)(-1);
                }
            }
            catch (Exception ex)
            {
                if (!mapWarned) { mapWarned = true; VegetationState.Log?.LogError($"[BetterVegetation] The vegetation map's +plants could not be applied (originals are restored): {ex}"); }
            }
        }

        private static bool mapWarned;

        [HarmonyFinalizer]
        public static Exception? Finalizer(Exception? __exception, bool __state)
        {
            if (__state)
            {
                // Backwards: an entry listed twice gets its own mask back last.
                for (int i = savedBiomeCount - 1; i >= 0; i--)
                {
                    ZoneSystem.ZoneVegetation veg = savedBiomeVeg[i];
                    if (veg != null) veg.m_biome = savedBiome[i];
                    savedBiomeVeg[i] = null!;
                }
                savedBiomeCount = 0;
                for (int i = 0; i < savedCount; i++)
                {
                    ZoneSystem.ZoneVegetation veg = saved[i];
                    if (veg == null) continue;
                    veg.m_min = savedMin[i];
                    veg.m_max = savedMax[i];
                    veg.m_scaleMax = savedScaleMax[i];
                    veg.m_maxAltitude = savedMaxAlt[i];
                    saved[i] = null!;
                }
                savedCount = 0;
            }
            return __exception;
        }

        private static void Grow(int size)
        {
            Array.Resize(ref saved, size);
            Array.Resize(ref savedMin, size);
            Array.Resize(ref savedMax, size);
            Array.Resize(ref savedScaleMax, size);
            Array.Resize(ref savedMaxAlt, size);
        }
    }
}
