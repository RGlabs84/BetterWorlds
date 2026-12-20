using System;
using BetterWorlds.API;
using UnityEngine;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// The Director's module for the world export (CONTRACT-BC WP-7): binds <c>[Export]</c>, registers <c>bw_export</c> (and <c>bc_export</c> without Better Continents 10), starts the driver that steps an export
/// and draws its status box, and adds the Studio's Export tab. A plain <see cref="IBetterWorldsModule"/>, found by the module registry's discovery like <c>MapsCoreModule</c>; its <see cref="OnDirectorAwake"/>
/// runs more than once (on registration and on the Director's dispatch) and does its work once.
/// </summary>
public sealed class WorldExportModule : IBetterWorldsModule
{
    public const string ModuleId = "BetterWorldsExport";

    public string Id => ModuleId;
    public string Name => "World export (bw_export)";
    public string Version => BetterWorldsDirector.Version;
    public bool IsEnabled { get; set; } = true;
    /// <summary>Late: it reads the world as every other module has shaped it.</summary>
    public int Priority => 900;

    private static bool awake;

    public void OnDirectorAwake()
    {
        if (awake) return;
        awake = true;
        try
        {
            BepInEx.BaseUnityPlugin? director = BetterWorldsDirector.Instance;
            if (director != null) WorldExportSettings.Bind(director.Config);
            WorldExportCommands.Register();
            ExportBehaviour.Ensure();
            ModuleRegistry.RegisterStudioTab(new UI.ExportStudioTab());
            BetterWorldsDirector.Log?.LogInfo($"[Export] Ready: bw_export, the Studio's Export tab, [Export] in the BetterWorlds config (Largest Size {WorldExportSettings.SizeLimit} px).");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[Export] The world export could not start: {ex}");
        }
    }

    public void OnWorldConfigLoaded(World world) { }
    public void OnWorldInit(WorldGenerator worldGen) { }

    public void OnWorldLoaded()
    {
        WorldExportNet.Tick();
    }

    public void OnWorldUnload()
    {
        try
        {
            // The export samples the world: it cannot outlive it (the job would fail at its next frame; a cancel says why).
            if (WorldExport.IsRunning) WorldExport.Cancel();
            WorldExportSettings.ClearServerValues();
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[Export] Could not stop the export at the world's end: {ex.Message}");
        }
    }

    public void OnHeightmapRebuilt(Heightmap heightmap) { }
    public void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition) { }
    void IBetterWorldsModule.OnGUI() { }
}
