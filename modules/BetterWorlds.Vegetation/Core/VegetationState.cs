using BepInEx.Logging;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Vegetation.Core;

/// <summary>The active vegetation configuration (one per loaded world), the logger and the plugin host for coroutines.</summary>
public static class VegetationState
{
    public const string ConfigFileName = "vegetation.json";

    internal static ManualLogSource? Log;
    internal static MonoBehaviour? Host;

    public static VegetationConfig Config { get; private set; } = new VegetationConfig();

    /// <summary>Set when something other than the tab changed the settings (the clear brush remembered a cleared area): the tab saves them shortly.</summary>
    internal static bool ConfigDirty;

    public static void Set(VegetationConfig cfg) { Config = cfg ?? new VegetationConfig(); ClearBrushSource.Sync(); }

    /// <summary>
    /// The running world is a Better Continents (v11/v12) world that BC10 generates. Decided once in OnWorldConfigLoaded and cached: chunk generation
    /// (<c>PlaceVegetation</c> scaling, density and flora zones) is identity there. The clear brush is a runtime edit and stays available.
    /// </summary>
    public static bool LegacyWorld { get; internal set; }

    /// <summary>Back to vanilla-equivalent defaults.</summary>
    public static void Reset()
    {
        LegacyWorld = false;
        Config = new VegetationConfig();
        ClearBrushSource.Remove();
        FloraDensityEngine.ClearCaches();
    }

    /// <summary>Loads vegetation.json through <see cref="WorldConfigStore"/>. Keeps the current settings and returns false when the file is malformed.</summary>
    public static bool Reload(string reason)
    {
        string? json = WorldConfigStore.ReadText(ConfigFileName);
        if (json == null) return true;   // no file: defaults
        if (VegetationConfig.TryParse(json, out VegetationConfig? cfg, out string? error) && cfg != null)
        {
            Config = cfg;
            ClearBrushSource.Sync();
            Log?.LogInfo($"[BetterVegetation] Loaded {ConfigFileName} ({reason}): density {cfg.GlobalDensityMultiplier:F2}x, {cfg.CustomZones.Count} flora zone(s), treeline {(cfg.EnableTreelineFade ? cfg.TreelineAltitude.ToString("F0") + " m" : "off")}.");
            return true;
        }
        Log?.LogError($"[BetterVegetation] {ConfigFileName} could not be read ({error}). Keeping the last good settings; the file was not touched.");
        return false;
    }

    public static bool Save()
    {
        bool ok = WorldConfigStore.WriteText(ConfigFileName, Config.ToJson());
        if (ok) Log?.LogInfo($"[BetterVegetation] Saved {ConfigFileName} to {WorldConfigStore.ResolveWritePath(ConfigFileName)}");
        return ok;
    }
}
