using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Vegetation.Core
{
    /// <summary>
    /// A circular flora zone drawn in the web studio. Zone generation (a 64 m cell at a time) whose centre lies inside the circle gets the
    /// vegetation of the matching <see cref="category"/> multiplied by <see cref="density"/>.
    /// Categories: oak, birch, pine, ancient_pine (pine and fir trees), mist (Mistlands growth); any other category affects all trees.
    /// </summary>
    [Serializable]
    public class FloraZone
    {
        public string name = "Flora Zone";
        public float x;
        public float z;
        public float radius = 500f;
        public string color = "#2ecc71";
        public string category = "oak";
        public float density = 1.5f;
    }

    /// <summary>
    /// A place the clear brush emptied. Remembered so that a zone the game regenerates (Locations tab, design mode) stays empty there: the vegetation generator is told not to
    /// place anything inside it (see <c>ZoneVegetationPatch</c>), the same way it keeps clear of a location's own clear area.
    /// </summary>
    [Serializable]
    public class ClearedArea
    {
        public float x;
        public float z;
        public float radius = 25f;
    }

    /// <summary>
    /// Vegetation settings. They shape what the world generator places in chunks generated AFTER the setting is applied (new areas of the map);
    /// land that was already generated keeps its trees. Generation runs on the host / dedicated server only.
    /// </summary>
    [Serializable]
    public class VegetationConfig
    {
        /// <summary>
        /// Kept so existing files load; it switches nothing. The twin guard (no second copy of a plant within 1 m in its zone, Better Continents' rule) is a world rule instead:
        /// <c>maps_worldgen.json</c> TwinGuard, on for worlds created by BetterWorlds 0.11.2 or later, run by the Director's vegetation entry tracking; <c>bw_twins</c> finds and removes old twins.
        /// </summary>
        public bool DeduplicationEnabled = true;
        public float GlobalDensityMultiplier = 1.0f;
        public float TreeScaleVariance = 1.0f; // Scale diversity
        /// <summary>Metres above sea level (the same datum as the game's own tree altitude limits). Only used when the treeline is enabled.</summary>
        public float TreelineAltitude = 180.0f;
        /// <summary>Off by default: vanilla tree limits stay untouched until the treeline is switched on.</summary>
        public bool EnableTreelineFade = false;

        // Biome density multipliers
        public float MeadowsMultiplier = 1.0f;
        public float BlackForestMultiplier = 1.0f;
        public float SwampMultiplier = 1.0f;
        public float MountainMultiplier = 1.0f;
        public float PlainsMultiplier = 1.0f;
        public float MistlandsMultiplier = 1.0f;
        public float AshlandsMultiplier = 1.0f;
        public float DeepNorthMultiplier = 1.0f;

        /// <summary>Zones from the flora studio (export shape unchanged).</summary>
        public List<FloraZone> CustomZones = new();

        /// <summary>Places the clear brush emptied (at most <see cref="MaxClearedAreas"/>). They stay empty when the game generates the zone again.</summary>
        public List<ClearedArea> ClearedAreas = new();

        public const int MaxClearedAreas = 2000;

        public static VegetationConfig CreateDefault() => new VegetationConfig();

        public string ToJson()
        {
            return BetterJson.ToJson(this, true);
        }

        /// <summary>Parses and sanitises a vegetation file. Returns false (nothing applied) on a malformed file.</summary>
        public static bool TryParse(string? json, out VegetationConfig? config, out string? error)
        {
            if (!BetterJson.TryDeserialize(json, out config, out error) || config == null) return false;
            config.GlobalDensityMultiplier = Clamp(config.GlobalDensityMultiplier, 0.05f, 5f, 1f);
            config.TreeScaleVariance = Clamp(config.TreeScaleVariance, 0.5f, 2.5f, 1f);
            config.TreelineAltitude = Clamp(config.TreelineAltitude, 0f, 1000f, 180f);
            config.MeadowsMultiplier = Clamp(config.MeadowsMultiplier, 0.05f, 5f, 1f);
            config.BlackForestMultiplier = Clamp(config.BlackForestMultiplier, 0.05f, 5f, 1f);
            config.SwampMultiplier = Clamp(config.SwampMultiplier, 0.05f, 5f, 1f);
            config.MountainMultiplier = Clamp(config.MountainMultiplier, 0.05f, 5f, 1f);
            config.PlainsMultiplier = Clamp(config.PlainsMultiplier, 0.05f, 5f, 1f);
            config.MistlandsMultiplier = Clamp(config.MistlandsMultiplier, 0.05f, 5f, 1f);
            config.AshlandsMultiplier = Clamp(config.AshlandsMultiplier, 0.05f, 5f, 1f);
            config.DeepNorthMultiplier = Clamp(config.DeepNorthMultiplier, 0.05f, 5f, 1f);

            config.CustomZones ??= new List<FloraZone>();
            config.CustomZones.RemoveAll(z => z == null || !Finite(z.x) || !Finite(z.z) || !(z.radius > 0f));
            float maxZoneRadius = MaxZoneRadius();      // read once
            foreach (FloraZone z in config.CustomZones)
            {
                z.category = string.IsNullOrWhiteSpace(z.category) ? "oak" : z.category.Trim().ToLowerInvariant();
                z.density = Clamp(z.density, 0.05f, 5f, 1.5f);
                z.radius = Mathf.Clamp(z.radius, 20f, maxZoneRadius);
            }

            config.ClearedAreas ??= new List<ClearedArea>();
            config.ClearedAreas.RemoveAll(a => a == null || !Finite(a.x) || !Finite(a.z) || !Finite(a.radius) || a.radius < 1f);
            foreach (ClearedArea a in config.ClearedAreas) a.radius = Mathf.Clamp(a.radius, 1f, 200f);
            if (config.ClearedAreas.Count > MaxClearedAreas) config.ClearedAreas.RemoveRange(MaxClearedAreas, config.ClearedAreas.Count - MaxClearedAreas);
            return true;
        }

        /// <summary>
        /// The largest radius a flora zone may have (a sanity limit): 20000 m in a vanilla-sized world, in proportion to the world's total radius (world radius + edge)
        /// when that is larger. Zones are authored in absolute metres and are never scaled; only this limit follows the world.
        /// </summary>
        public static float MaxZoneRadius() => MaxZoneRadiusFor(WorldSize.Current.TotalRadius);

        public static float MaxZoneRadiusFor(float totalRadius) => 20000f * ExtentRatio(totalRadius);

        /// <summary>The world's total radius over vanilla's 10500 m, never below 1.</summary>
        public static float ExtentRatio(float totalRadius) => Finite(totalRadius) && totalRadius > 10500f ? totalRadius / 10500f : 1f;

        /// <summary>Remembers an emptied circle unless a remembered one already covers it. False when the list is full.</summary>
        public bool RememberCleared(float x, float z, float radius)
        {
            ClearedAreas ??= new List<ClearedArea>();
            foreach (ClearedArea a in ClearedAreas)
            {
                float dx = x - a.x, dz = z - a.z;
                if (Mathf.Sqrt(dx * dx + dz * dz) + radius <= a.radius + 0.01f) return true;      // already covered
            }
            if (ClearedAreas.Count >= MaxClearedAreas) return false;
            ClearedAreas.Add(new ClearedArea { x = x, z = z, radius = Mathf.Clamp(radius, 1f, 200f) });
            return true;
        }

        private static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        private static float Clamp(float v, float lo, float hi, float fallback) => Finite(v) ? Mathf.Clamp(v, lo, hi) : fallback;
    }
}
