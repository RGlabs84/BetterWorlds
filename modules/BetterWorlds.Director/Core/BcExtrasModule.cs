using System;
using BetterWorlds.API;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The small Better Continents 10 features (0.11.2, matrix 6.1, 6.5, 7.6): registers <c>bw_cache</c> (<see cref="WorldCacheConsole"/>), <c>bw_minimap</c>, <c>bw_savepreset</c> and <c>bw_maps info</c>
/// (<see cref="BcExtrasConsole"/>) and starts the cache's seed scan when the Director starts. A module of its own, found by the registry like every other.
/// </summary>
public sealed class BcExtrasModule : IBetterWorldsModule
{
    public string Id => "BetterExtras";
    public string Name => "Better Continents extras (bw_cache, bw_minimap, bw_savepreset)";
    public string Version => BetterWorldsDirector.Version;
    public bool IsEnabled { get; set; } = true;
    public int Priority => 210;

    public void OnDirectorAwake()
    {
        try
        {
            BepInEx.Configuration.ConfigFile? config = BetterWorldsDirector.Instance?.Config;
            if (config != null)
            {
                var entry = config.Bind("DesignMode", "Debug Reset Command", "",
                    "Better Continents' Debug Reset Command. Empty (the default): design mode regenerates the zones of an edit itself (zones with player builds are kept and reported). " +
                    "A console command written here (for example another mod's zone reset) runs instead of every zone regeneration design mode would do, on the machine that runs the world. Read when it is used.");
                DesignMode.DebugResetCommand = () => entry.Value ?? "";
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] The Debug Reset Command entry could not be read: {ex.Message}");
        }
        RegisterCommands();
        try { Maps.MapsConsole.AddWord("bw_maps", "info", (_, say) => BcExtrasConsole.MapsInfo(say)); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[Maps] bw_maps info could not be added: {ex.Message}"); }
        try { WorldCacheConsole.SeedFromDisk(); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"{WorldCacheConsole.LogTag} The world cache seed scan could not start: {ex.Message}"); }
    }

    /// <summary>Every console command of this module (again after the terminal built its command table). Never throws.</summary>
    internal static void RegisterCommands()
    {
        try { WorldCacheConsole.Register(); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"{WorldCacheConsole.LogTag} bw_cache could not be registered: {ex.Message}"); }
        try { BcExtrasConsole.Register(); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"{BcExtrasConsole.LogTag} bw_minimap / bw_savepreset could not be registered: {ex.Message}"); }
    }

    public void OnWorldConfigLoaded(World world) { }
    public void OnWorldInit(WorldGenerator worldGen) { }
    public void OnWorldLoaded() { }
    public void OnWorldUnload() { }
    public void OnHeightmapRebuilt(Heightmap heightmap) { }
    public void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition) { }
    public void OnGUI() { }
}

/// <summary>Vanilla builds its command table when the terminal first opens: register this module's commands again then.</summary>
[HarmonyPatch(typeof(Terminal), "InitTerminal")]
internal static class BcExtrasTerminalPatch
{
    private static void Postfix() => BcExtrasModule.RegisterCommands();
}
