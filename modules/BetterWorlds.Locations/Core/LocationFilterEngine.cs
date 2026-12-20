using System;
using System.Collections.Generic;
using BepInEx.Logging;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// Configuration and rules for BetterLocations.
///
/// What this module really does:
///  1. Forced location seeding: custom locations from <c>better_locations_config.json</c> are registered through the game's own
///     <c>ZoneSystem.RegisterLocation</c> when a world's locations are generated (see <c>ZoneSystemLocationPatch</c>).
///  2. An OPT-IN, generation-only placement filter (off by default) that drops low-value candidates during generation.
///     It never runs while a saved world loads and never touches boss / unique / low-quantity locations.
///  3. Cairn waymarkers: LOCAL MINIMAP PINS only (not world objects, not saved with the character).
///  4. Location quantities for big worlds (<c>quantityScale</c>, generation only; see <see cref="QuantityScale"/> and <see cref="QuantityScaler"/>).
///  5. The location map (<c>locationmap.png</c> + <c>locationmap.txt</c>: Better Continents' pins), the start position, and <c>skipDefaultLocations</c> with its keep list and counts (generation only; see
///     <see cref="LocationMapPass"/> and <see cref="DefaultLocationSkip"/>).
/// </summary>
public static class LocationFilterEngine
{
    internal static ManualLogSource? Log;

    public const string ConfigFileName = "better_locations_config.json";

    /// <summary>
    /// Written by this version. Files without <c>configVersion &gt;= 2</c> were made by 1.1.0, whose default (and first-run file) had the placement filter ON;
    /// for those <c>enableStabilityFilter</c> is ignored (treated as off), because the setting was never a deliberate choice.
    /// </summary>
    public const int CurrentConfigVersion = 2;

    // ---- Opt-in generation filter -------------------------------------------------------------------------------------------
    /// <summary>OFF by default. When on, ordinary (non-boss, non-unique, high-quantity) location candidates that fail the rules below are dropped during world generation. Rejected candidates are lost for good because vanilla counts them as placed, so counts go down.</summary>
    public static bool EnableStabilityFilter = false;
    public static float MaxFootprintSlopeDelta = 16f; // Max height difference across the footprint
    public static bool EnableWaterClearanceFilter = true;
    public static float WaterClearanceMargin = 1.5f; // Min height above the water line at the lowest footprint sample
    /// <summary>Kept for config compatibility. Absolute altitude (metres above sea level) above which ordinary candidates are dropped when the filter is on.</summary>
    public static bool EnableMountainSafety = true;
    public static float MaxMountainLocationAltitude = 3500f;

    // ---- Location quantities (generation only) ----------------------------------------------------------------------------------
    /// <summary>"area" (the default), "vanilla" or a number: how the counts of ordinary locations follow the world's size when its locations are generated. A vanilla-size world is unchanged by every setting but a number.</summary>
    internal static QuantitySetting QuantityScaleSetting = QuantitySetting.Default;

    // ---- Default locations: skip, keep, counts (generation only; MAPS-DESIGN 3.2) -----------------------------------------------
    /// <summary>
    /// <c>skipDefaultLocations</c> of the file, or null when the file has no such key (then heightmap.cfg's <c>Skip Default Locations</c> decides, and else false). Skipping switches off the game's own random placement:
    /// the start position, the location map's pins and the seeds are all that is placed.
    /// </summary>
    internal static bool? SkipDefaultLocationsSetting;
    /// <summary>The locations skipping leaves at their count: names, wildcards (prefix*, *suffix, *part*) and @groups (@crypts, @dungeons). Only read when skipping.</summary>
    internal static readonly List<string> KeepDefaultLocations = new();
    /// <summary>Explicit counts of the kept locations (prefab name, any case); they win over quantityScale. Only read when skipping.</summary>
    internal static readonly Dictionary<string, int> DefaultLocationQuantities = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The skip plan of the running world: the file's keys, else heightmap.cfg's Skip Default Locations, else no skipping.</summary>
    internal static SkipPlan CurrentSkipPlan(BetterWorlds.Director.Core.Maps.MapCfg? cfg)
    {
        bool skip = SkipDefaultLocationsSetting ?? (cfg != null && cfg.TryBool(BetterWorlds.Director.Core.Maps.MapCfg.SkipDefaultLocations, out bool fromCfg) && fromCfg);
        if (!skip) return SkipPlan.Off;
        return new SkipPlan(true, new KeepRules(KeepDefaultLocations), new Dictionary<string, int>(DefaultLocationQuantities, StringComparer.OrdinalIgnoreCase));
    }

    // ---- Cairn waymarkers (local minimap pins) --------------------------------------------------------------------------------
    public static bool EnableCairnWaymarking = true;
    public static readonly List<WaymarkerData> RegisteredWaymarkers = [];

    // ---- Forced location seeding ------------------------------------------------------------------------------------------------
    public static bool EnableCustomLocationSeeding = true;
    public static readonly List<CustomLocationSeed> CustomLocations = [];

    /// <summary>
    /// A location to force into the world. <c>forcePlacement</c> (default true): the seed is registered whatever the biome / altitude
    /// rules say (like Better Continents' pins). When false the seed must satisfy the location's own biome and altitude window,
    /// otherwise it is skipped with a warning. <c>rotation</c> is stored but NOT applied: the game chooses a location's rotation itself.
    /// </summary>
    [Serializable]
    public class CustomLocationSeed
    {
        public string prefabName = "";
        public string name = "";
        public string category = "dungeon"; // boss, dungeon, poi, vendor
        public float x;
        /// <summary>Absolute world Y (sea level = 30). 0 means "use the terrain height at x,z".</summary>
        public float y;
        public float z;
        public float rotation;
        public bool forcePlacement = true;
    }

    /// <summary>A cairn marker. Shown as a local minimap pin. <c>y == 0</c> means "use the terrain height". Legacy <c>wx</c>/<c>wz</c> keys are accepted on load.</summary>
    [Serializable]
    public class WaymarkerData
    {
        public string name = "Scenic Cairn";
        public float x;
        public float y;
        public float z;
        public bool hasBeaconLight = true;
        public long createdUtcTicks;

        [JsonIgnore]
        public Vector3 position
        {
            get => new Vector3(x, y, z);
            set { x = value.x; y = value.y; z = value.z; }
        }

        // Legacy / hub aliases (setters only: never written back).
        [JsonProperty("wx")] public float WxAlias { set { x = value; } }
        [JsonProperty("wy")] public float WyAlias { set { y = value; } }
        [JsonProperty("wz")] public float WzAlias { set { z = value; } }
        // 1.1.0 wrote a nested "position" object next to x/y/z. Honour it only when x/y/z were not given.
        [JsonProperty("position")]
        public Vector3 LegacyPosition
        {
            set { if (x == 0f && y == 0f && z == 0f) { x = value.x; y = value.y; z = value.z; } }
        }
    }

    // ---- State shared with the patches ------------------------------------------------------------------------------------------
    /// <summary>True from the start of a world's location generation until it completes (set by the ClearNonPlacedLocations postfix).</summary>
    private static bool legacyFilterLogged;
    /// <summary>
    /// The running world is a Better Continents (v11/v12) world that BC10 generates. Decided once in OnWorldConfigLoaded and cached: seeding and the
    /// placement filter stay OFF (BC10's own RegisterLocation / ClearNonPlacedLocations hooks own placement). Cairn pins are local map pins and stay.
    /// </summary>
    public static bool LegacyWorld;

    internal static bool GenerationActive;
    /// <summary>True while this module registers its own seeds, so the filter ignores them.</summary>
    internal static bool Seeding;
    /// <summary>Bumped whenever waymarkers change, so the pin manager refreshes.</summary>
    internal static int WaymarkerVersion;

    // ---- Rules ---------------------------------------------------------------------------------------------------------------
    /// <summary>Locations the filter must never touch: bosses, uniques, vendors, small quantities, shore / water locations.</summary>
    public static bool IsProtected(ZoneSystem.ZoneLocation location)
    {
        if (location == null) return true;
        if (location.m_unique || location.m_prioritized || location.m_centerFirst) return true;
        // (the game's own count: quantityScale multiplies the count of ordinary locations, and a location that is small in the game must stay one however big the world is)
        if (QuantityScaler.VanillaQuantity(location) <= 12) return true;                 // bosses (3-5), vendors (10), temples, caves ...
        if (location.m_snapToWater) return true;
        if (location.m_minAltitude < 1f) return true;               // designed to sit at or below the waterline (swamp, shores, wrecks)
        string n = location.m_prefabName ?? "";
        if (n.Length == 0) return false;
        if (string.Equals(n, "StartTemple", StringComparison.OrdinalIgnoreCase)) return true;
        return IsAquaticLocation(n);
    }

    /// <summary>
    /// Pure rule check, also exposed through <see cref="ILocationDirector"/>. Returns true when the candidate is acceptable
    /// (or the location is protected, or the filter is off).
    /// </summary>
    public static bool FilterLocationPlacement(ZoneSystem.ZoneLocation location, Vector3 position)
    {
        if (location == null) return true;
        if (!EnableStabilityFilter) return true;
        if (IsProtected(location)) return true;
        WorldGenerator? wg = WorldGenerator.instance;
        if (wg == null) return true;

        float radius = Mathf.Max(location.m_exteriorRadius, 8f);
        float centerH = wg.GetHeight(position.x, position.z);
        float hNorth = wg.GetHeight(position.x, position.z + radius);
        float hSouth = wg.GetHeight(position.x, position.z - radius);
        float hEast = wg.GetHeight(position.x + radius, position.z);
        float hWest = wg.GetHeight(position.x - radius, position.z);

        float minH = Mathf.Min(centerH, Mathf.Min(Mathf.Min(hNorth, hSouth), Mathf.Min(hEast, hWest)));
        float maxH = Mathf.Max(centerH, Mathf.Max(Mathf.Max(hNorth, hSouth), Mathf.Max(hEast, hWest)));

        if (maxH - minH > MaxFootprintSlopeDelta) return false;

        if (EnableWaterClearanceFilter)
        {
            float waterLevel = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            ILakeProvider? lakes = null;
            try { lakes = ModuleRegistry.GetModule<ILakeProvider>(); } catch { /* optional */ }
            if (lakes != null && lakes.TryGetLakeLevel(position.x, position.z, out float lakeLevel))
                waterLevel = Mathf.Max(waterLevel, lakeLevel);

            // The location's own altitude window already guarantees the centre; this only keeps the rest of the footprint dry.
            // Never demand more clearance than the location itself asks for (m_minAltitude >= 1 here).
            float need = Mathf.Min(WaterClearanceMargin, Mathf.Max(location.m_minAltitude, 0f));
            if (minH < waterLevel + need) return false;
        }

        if (EnableMountainSafety && position.y - 30f > MaxMountainLocationAltitude) return false;
        return true;
    }

    /// <summary>Checks if a location is intended to spawn submerged or in water.</summary>
    public static bool IsAquaticLocation(string prefabName)
    {
        if (string.IsNullOrEmpty(prefabName)) return false;
        string lower = prefabName.ToLowerInvariant();
        return lower.Contains("shipwreck") || lower.Contains("sunken") || lower.Contains("leviathan")
            || lower.Contains("frozenship") || lower.Contains("harbour") || lower.Contains("harbor");
    }

    // ---- Waymarkers ----------------------------------------------------------------------------------------------------------
    /// <summary>Adds a cairn marker (a local minimap pin). Persisted only when the config is saved.</summary>
    public static WaymarkerData AddWaymarker(Vector3 pos, string name = "Alpine Cairn")
    {
        var marker = new WaymarkerData
        {
            name = name,
            x = pos.x,
            y = pos.y,
            z = pos.z,
            hasBeaconLight = true,
            createdUtcTicks = DateTime.UtcNow.Ticks
        };
        RegisteredWaymarkers.Add(marker);
        WaymarkerVersion++;
        return marker;
    }

    public static void RemoveWaymarkerAt(int index)
    {
        if (index < 0 || index >= RegisteredWaymarkers.Count) return;
        RegisteredWaymarkers.RemoveAt(index);
        WaymarkerVersion++;
    }

    /// <summary>World position of a marker; y == 0 (or missing) snaps to the terrain height.</summary>
    public static Vector3 ResolveWaymarkerPosition(WaymarkerData wm)
    {
        float y = wm.y;
        if (Mathf.Abs(y) < 0.001f)
        {
            WorldGenerator? wg = WorldGenerator.instance;
            y = wg != null ? wg.GetHeight(wm.x, wm.z) : 0f;
        }
        return new Vector3(wm.x, y, wm.z);
    }

    // ---- Persistence ---------------------------------------------------------------------------------------------------------
    public static string ToJson()
    {
        var dto = new LocationsConfigDto
        {
            configVersion = CurrentConfigVersion,
            enableStabilityFilter = EnableStabilityFilter,
            maxFootprintSlopeDelta = MaxFootprintSlopeDelta,
            enableWaterClearanceFilter = EnableWaterClearanceFilter,
            waterClearanceMargin = WaterClearanceMargin,
            enableMountainSafety = EnableMountainSafety,
            maxMountainLocationAltitude = MaxMountainLocationAltitude,
            enableCairnWaymarking = EnableCairnWaymarking,
            cairnWaymarkers = new List<WaymarkerData>(RegisteredWaymarkers),
            enableCustomLocationSeeding = EnableCustomLocationSeeding,
            customLocations = new List<CustomLocationSeed>(CustomLocations),
            quantityScale = QuantityScaleSetting.ToToken(),
            skipDefaultLocations = SkipDefaultLocationsSetting,
            keepDefaultLocations = KeepDefaultLocations.Count > 0 ? new List<string>(KeepDefaultLocations) : null,
            defaultLocationQuantities = DefaultLocationQuantities.Count > 0 ? ToTokens(DefaultLocationQuantities) : null,
        };
        return BetterJson.ToJson(dto, true);
    }

    /// <summary>
    /// Parses and applies a configuration. On a parse error NOTHING changes (the last good configuration stays) and the error
    /// is returned. Returns true on success.
    /// </summary>
    public static bool TryApplyJson(string? json, out string? error)
    {
        if (!BetterJson.TryDeserialize(json, out LocationsConfigDto? dto, out error) || dto == null)
            return false;

        if (dto.configVersion >= 2)
        {
            EnableStabilityFilter = dto.enableStabilityFilter;
        }
        else
        {
            EnableStabilityFilter = false;
            if (dto.enableStabilityFilter && !legacyFilterLogged)
            {
                legacyFilterLogged = true;
                Log?.LogWarning("[BetterLocations] This config file is from BetterWorlds 1.1.0 (no configVersion) and says enableStabilityFilter=true. In 1.1.0 that was the default, not a choice, so it is IGNORED: the placement filter stays off. " +
                                "To really use it, set \"configVersion\": 2 and \"enableStabilityFilter\": true (or save from the Studio).");
            }
        }
        int c = 0, d = 0;
        float Cl(float v, float lo, float hi, float fallback)
        {
            float r = IsFinite(v) ? Mathf.Clamp(v, lo, hi) : fallback;
            if (!(r == v)) c++;
            return r;
        }
        string Str(string? v, int max)
        {
            if (v == null) return "";
            if (v.Length <= max) return v;
            c++;
            return v.Substring(0, max);
        }
        Vector3 Pos(float x, float y, float z, out float cx, out float cy, out float cz)
        {
            cx = Cl(x, -WorldLimit, WorldLimit, 0f);
            cy = Cl(y, MinY, MaxY, 0f);
            cz = Cl(z, -WorldLimit, WorldLimit, 0f);
            return new Vector3(cx, cy, cz);
        }

        MaxFootprintSlopeDelta = Cl(dto.maxFootprintSlopeDelta, 4f, 40f, 16f);
        EnableWaterClearanceFilter = dto.enableWaterClearanceFilter;
        WaterClearanceMargin = Cl(dto.waterClearanceMargin, 0f, 10f, 1.5f);
        EnableMountainSafety = dto.enableMountainSafety;
        MaxMountainLocationAltitude = Cl(dto.maxMountainLocationAltitude, 500f, 10000f, 3500f);
        EnableCairnWaymarking = dto.enableCairnWaymarking;
        EnableCustomLocationSeeding = dto.enableCustomLocationSeeding;

        QuantityScaleSetting = QuantityScale.Parse(dto.quantityScale, out bool quantityClamped, out bool quantityInvalid);
        if (quantityClamped) c++;
        if (quantityInvalid)
        {
            c++;
            Log?.LogWarning($"[BetterLocations] {ConfigFileName}: quantityScale must be \"area\", \"vanilla\" or a number from {QuantityScale.MinNumber} to {QuantityScale.MaxFactor}; using \"area\".");
        }

        SkipDefaultLocationsSetting = dto.skipDefaultLocations;
        KeepDefaultLocations.Clear();
        if (dto.keepDefaultLocations != null)
        {
            foreach (string? token in dto.keepDefaultLocations)
            {
                if (string.IsNullOrWhiteSpace(token) || KeepDefaultLocations.Count >= MaxKeepNames) { d++; continue; }
                KeepDefaultLocations.Add(Str(token.Trim(), MaxNameLength));
            }
        }
        DefaultLocationQuantities.Clear();
        if (dto.defaultLocationQuantities != null)
        {
            foreach (KeyValuePair<string, JToken> kv in dto.defaultLocationQuantities)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || DefaultLocationQuantities.Count >= MaxKeepNames || !TryCount(kv.Value, out int count)) { d++; continue; }
                DefaultLocationQuantities[Str(kv.Key.Trim(), MaxNameLength)] = count;
            }
        }

        RegisteredWaymarkers.Clear();
        if (dto.cairnWaymarkers != null)
        {
            foreach (var wm in dto.cairnWaymarkers)
            {
                if (wm == null || !IsFinite(wm.x) || !IsFinite(wm.y) || !IsFinite(wm.z) || RegisteredWaymarkers.Count >= MaxWaymarkers) { d++; continue; }
                wm.name = Str(wm.name, MaxNameLength);
                Pos(wm.x, wm.y, wm.z, out wm.x, out wm.y, out wm.z);
                if (wm.createdUtcTicks < 0 || wm.createdUtcTicks > DateTime.MaxValue.Ticks) { wm.createdUtcTicks = 0; c++; }
                RegisteredWaymarkers.Add(wm);
            }
        }
        WaymarkerVersion++;

        CustomLocations.Clear();
        if (dto.customLocations != null)
        {
            foreach (var cl in dto.customLocations)
            {
                if (cl == null || string.IsNullOrWhiteSpace(cl.prefabName) || !IsFinite(cl.x) || !IsFinite(cl.y) || !IsFinite(cl.z) || CustomLocations.Count >= MaxSeeds) { d++; continue; }
                cl.prefabName = Str(cl.prefabName.Trim(), MaxNameLength);
                cl.name = Str(cl.name, MaxNameLength);
                cl.category = Str(cl.category, MaxCategoryLength);
                Pos(cl.x, cl.y, cl.z, out cl.x, out cl.y, out cl.z);
                cl.rotation = Cl(cl.rotation, -360f, 360f, 0f);
                CustomLocations.Add(cl);
            }
        }
        if (c > 0 || d > 0)
            Log?.LogWarning($"[BetterLocations] {ConfigFileName}: {c} value(s) clamped into their allowed range, {d} entr{(d == 1 ? "y" : "ies")} dropped (not a number, no prefab name, or over the limits).");
        return true;
    }

    // Limits applied at load (a remote admin's upload is only checked for being finite, so every value is range-checked here).
    // x / z in metres from the world centre: the largest world there can be (world.json: radius 100,000 m and an edge of 2,000 m). A file is read at the menu too, where the world's own size is not
    // known yet, so this does not follow the running world; a seed beyond the world's radius is skipped when the locations are generated (and says so).
    internal const float WorldLimit = 102000f;
    internal const float MinY = -1000f, MaxY = 5000f;         // absolute world height; 0 means "terrain height"
    internal const int MaxWaymarkers = 2048, MaxSeeds = 1024, MaxNameLength = 128, MaxCategoryLength = 32, MaxKeepNames = 512;

    // A count from the file: a whole number from 1 up (a decimal is rounded; a numeric string is a number); anything else is not a count.
    private static bool TryCount(JToken? token, out int count)
    {
        count = 0;
        if (token == null) return false;
        double v;
        if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) v = (double)token;
        else if (token.Type == JTokenType.String && double.TryParse((string?)token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed)) v = parsed;
        else return false;
        if (double.IsNaN(v) || double.IsInfinity(v) || v < 1.0) return false;
        count = (int)Math.Min(Math.Floor(v + 0.5), QuantityScale.MaxQuantity);
        return true;
    }

    private static Dictionary<string, JToken> ToTokens(Dictionary<string, int> counts)
    {
        var tokens = new Dictionary<string, JToken>();
        foreach (KeyValuePair<string, int> kv in counts) tokens[kv.Key] = new JValue(kv.Value);
        return tokens;
    }

    /// <summary>Back to built-in defaults (identity: no filter, no seeds, no markers). Called on world unload / before a world's config is read.</summary>
    public static void ResetToDefaults()
    {
        EnableStabilityFilter = false;
        MaxFootprintSlopeDelta = 16f;
        EnableWaterClearanceFilter = true;
        WaterClearanceMargin = 1.5f;
        EnableMountainSafety = true;
        MaxMountainLocationAltitude = 3500f;
        EnableCairnWaymarking = true;
        EnableCustomLocationSeeding = true;
        QuantityScaleSetting = QuantitySetting.Default;
        QuantityScaler.Restore();               // the game's location list outlives a world: its counts go back to its own
        QuantityScaler.ForgetLogs();
        DefaultLocationSkip.Reset();
        SkipDefaultLocationsSetting = null;
        KeepDefaultLocations.Clear();
        DefaultLocationQuantities.Clear();
        RegisteredWaymarkers.Clear();
        CustomLocations.Clear();
        WaymarkerVersion++;
        GenerationActive = false;
        Seeding = false;
        legacyFilterLogged = false;
    }

    private static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

    [Serializable]
    private class LocationsConfigDto
    {
        /// <summary>Absent (0) in files from 1.1.0; see <see cref="CurrentConfigVersion"/>.</summary>
        public int configVersion = 0;
        public bool enableStabilityFilter = false;
        public float maxFootprintSlopeDelta = 16f;
        public bool enableWaterClearanceFilter = true;
        public float waterClearanceMargin = 1.5f;
        public bool enableMountainSafety = true;
        public float maxMountainLocationAltitude = 3500f;
        public bool enableCairnWaymarking = true;
        public List<WaymarkerData> cairnWaymarkers = new();
        public bool enableCustomLocationSeeding = true;
        public List<CustomLocationSeed> customLocations = new();
        /// <summary>"area", "vanilla" or a number (see <see cref="QuantityScale.Parse"/>). Missing = "area".</summary>
        public JToken? quantityScale;
        /// <summary>BC "Skip Default Locations". Missing: heightmap.cfg's key, else false. Not written when the file did not have it.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public bool? skipDefaultLocations;
        /// <summary>Names, wildcards and @groups that skipping leaves in place.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public List<string>? keepDefaultLocations;
        /// <summary>Counts of kept locations (prefab name to count).</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, JToken>? defaultLocationQuantities;
    }
}
