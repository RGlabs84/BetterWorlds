// Portions derived from Better Continents (BcSync.cs, MIT, by Wubarrk): ServerSync in BetterWorlds 0.12.0.
// Syncs server-owned settings (pole fixes, pole shader swap/regions/overrides, built-in wastes rule) with admin lock.

using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using ServerSync;

namespace BetterWorlds.Director.Core;

internal static class BwSync
{
    internal const string Floor = "0.12.0";

    internal static ConfigSync? Sync;
    internal static ConfigEntry<bool>? LockConfig;
    internal static ConfigEntry<bool>? FixPolesOnStretchedWorlds;
    internal static ConfigEntry<bool>? PoleShaderSwapEnabled;
    internal static ConfigEntry<bool>? PoleShaderRegionsEnabled;
    internal static ConfigEntry<bool>? AllowPoleShaderOverrides;
    internal static ConfigEntry<bool>? BuiltInWastesRule;
    internal static ConfigEntry<bool>? ModCompat1030;
    internal static ConfigEntry<bool>? ClaimPoleFixesEarly;

    private static readonly List<string> syncedNames = new();

    internal static void Init(ConfigFile config)
    {
        LockConfig = config.Bind("Sync", "Lock Configuration", true,
            "When on, only the server's own config file and players in adminlist.txt can change server-owned settings.");
        FixPolesOnStretchedWorlds = config.Bind("Poles", "Fix Poles On Stretched Worlds", true,
            "Fixes Deep North snow paint, polar weather, and calm sea on worlds stretched by Expand World Size. THE SERVER'S.");
        PoleShaderSwapEnabled = config.Bind("Poles", "Pole Shader Swap (experimental)", false,
            "Moves or replaces the game shaders' compiled-in Deep North and Ashlands rings on stretched or mapped worlds. THE SERVER'S.");
        PoleShaderRegionsEnabled = config.Bind("Poles", "Pole Shader Regions", true,
            "When Pole Shader Swap is on, gives objects the Deep North / Ashlands look by region rather than a fixed circle. THE SERVER'S.");
        AllowPoleShaderOverrides = config.Bind("Poles", "Allow Pole Shader Overrides", false,
            "Allows another mod to override pole shader regions or ring scale through WorldRegionShader.API. THE SERVER'S.");
        BuiltInWastesRule = config.Bind("BiomeUpgrade", "Built-in Wastes Rule", true,
            "Enables the built-in Wastes upgrade rule when BiomeUpgrade is active. THE SERVER'S.");
        ModCompat1030 = config.Bind("Compatibility", "Mod Compatibility For Valheim 1.0.30", true,
            "Read by BetterWorlds.Compat preloader patcher at startup: adds SoftReference<T>.Name and BinarySearchDictionary.SetValue shims where missing.");
        ClaimPoleFixesEarly = config.Bind("Compatibility", "Claim Pole Fixes Early", true,
            "Read by BetterWorlds.Compat preloader patcher at startup: claims snow paint and weather ring calls before other plugins load.");

        Sync = new ConfigSync(BetterWorldsDirector.Guid)
        {
            DisplayName = BetterWorldsDirector.Name,
            CurrentVersion = BetterWorldsDirector.Version,
            MinimumRequiredVersion = Floor,
            ModRequired = true
        };
        Sync.AddLockingConfigEntry(LockConfig);

        syncedNames.Clear();
        AddSynced(FixPolesOnStretchedWorlds);
        AddSynced(PoleShaderSwapEnabled);
        AddSynced(PoleShaderRegionsEnabled);
        AddSynced(AllowPoleShaderOverrides);
        AddSynced(BuiltInWastesRule);

        PoleShaderSwap.Enabled = PoleShaderSwapEnabled;

        Sync.SourceOfTruthChanged += _ => PoleOwners.Refresh();
        FixPolesOnStretchedWorlds.SettingChanged += (_, _) => PoleOwners.Refresh();
        PoleShaderSwapEnabled.SettingChanged += (_, _) => PoleOwners.Refresh();
        PoleShaderRegionsEnabled.SettingChanged += (_, _) => PoleOwners.Refresh();
        AllowPoleShaderOverrides.SettingChanged += (_, _) => PoleOwners.Refresh();

        BetterWorldsDirector.Log?.LogInfo(
            $"[ServerSync] BetterWorlds {BetterWorldsDirector.Version} (floor {Floor}); {syncedNames.Count} server-owned settings: {string.Join(", ", syncedNames)}. " +
            $"'Lock Configuration' is {(LockConfig.Value ? "on" : "OFF")}.");
    }

    private static void AddSynced<T>(ConfigEntry<T> entry)
    {
        Sync!.AddConfigEntry(entry).SynchronizedConfig = true;
        syncedNames.Add(entry.Definition.Key);
    }

    internal static bool Locked => Sync?.IsLocked ?? false;
    internal static bool FromServer => Sync is { IsSourceOfTruth: false };

    internal static bool Receiving
    {
        get
        {
            try { return Sync != null && ConfigSync.ProcessingServerUpdate; }
            catch { return false; }
        }
    }

    internal static IReadOnlyList<string> SyncedNames => syncedNames;
}
