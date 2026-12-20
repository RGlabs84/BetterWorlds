using System;
using BepInEx;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.API;

/// <summary>
/// Core contract implemented by all BetterWorlds modular world-generation and world-building subsystems.
/// Modules are discovered and managed by the central BetterWorlds.Director.
/// </summary>
public interface IBetterWorldsModule
{
    /// <summary>Unique identifier for the module (e.g. "BetterLands", "BetterOceans").</summary>
    string Id { get; }

    /// <summary>User-facing display name.</summary>
    string Name { get; }

    /// <summary>Semantic version string of the module.</summary>
    string Version { get; }

    /// <summary>Whether this module is active and participating in generation/runtime hooks.</summary>
    bool IsEnabled { get; set; }

    /// <summary>Execution priority (lower numbers execute first in pipeline sequences).</summary>
    int Priority { get; }

    /// <summary>Called during BepInEx Awake when the Director wakes up.</summary>
    void OnDirectorAwake();

    /// <summary>
    /// Called from a <c>WorldGenerator.Initialize</c> Prefix: after <c>WorldConfigStore</c> has resolved the world's profile folder
    /// (and, on remote clients, installed the server's synced files) and BEFORE the WorldGenerator constructor runs Pregenerate.
    /// Fired for the menu world too (<c>world.m_menu == true</c>, <c>WorldConfigStore.ActiveWorldDir == null</c>).
    /// Reload ALL config here via <c>WorldConfigStore.ReadText</c> and publish worldgen parameters as immutable snapshots.
    /// <c>WorldConfigStore.InWorld</c> is still false during this call, so <c>WorldgenLocked</c> is false.
    /// </summary>
    void OnWorldConfigLoaded(World world);

    /// <summary>Called when a world is being initialized by WorldGenerator (Initialize postfix; the generator now exists).</summary>
    void OnWorldInit(WorldGenerator worldGen);

    /// <summary>Called after WorldGenerator and active game systems are fully loaded.</summary>
    void OnWorldLoaded();

    /// <summary>
    /// Called when leaving a world (<c>Game.Shutdown</c> / <c>ZNet.OnDestroy</c>) and before a new world initialises if the previous one
    /// was not unloaded. Reset every static and destroy everything this module spawned (water bodies, floes, primitives, pins).
    /// </summary>
    void OnWorldUnload();

    /// <summary>Called when a zone's terrain heightmap regenerates.</summary>
    void OnHeightmapRebuilt(Heightmap heightmap);

    /// <summary>Called when ZoneSystem generates a sector/zone.</summary>
    void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition);

    /// <summary>Not driven by the Director (tabs draw through IStudioTab). Kept so older module code keeps compiling.</summary>
    void OnGUI();
}

/// <summary>
/// Base class providing BaseUnityPlugin lifecycle and default implementations for IBetterWorldsModule.
/// Inheriting from BaseUnityPlugin ensures BepInEx's chainloader recognizes, instantiates,
/// and manages every feature module as a first-class plugin.
/// </summary>
public abstract class BetterWorldsModuleBase : BaseUnityPlugin, IBetterWorldsModule
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Version { get; }
    public virtual bool IsEnabled { get; set; } = true;
    public virtual int Priority => 100;

    private bool hasAwokenDirector = false;

    /// <summary>
    /// Unity lifecycle entry point called by BepInEx on startup.
    /// Registers this module with the Director and triggers OnDirectorAwake if Director is active.
    /// </summary>
    protected virtual void Awake()
    {
        try
        {
            ModuleRegistry.RegisterModule(this);
        }
        catch (Exception ex)
        {
            Logger?.LogError($"[{Id}] Failed to register module in Awake: {ex}");
        }
    }

    /// <summary>
    /// Safely triggers OnDirectorAwake once.
    /// </summary>
    public void TriggerDirectorAwake()
    {
        if (hasAwokenDirector) return;
        hasAwokenDirector = true;
        try
        {
            OnDirectorAwake();
        }
        catch (Exception ex)
        {
            Logger?.LogError($"[{Id}] Error during OnDirectorAwake: {ex}");
        }
    }

    public virtual void OnDirectorAwake() {}
    public virtual void OnWorldConfigLoaded(World world) {}
    public virtual void OnWorldInit(WorldGenerator worldGen) {}
    public virtual void OnWorldLoaded() {}
    public virtual void OnWorldUnload() {}
    public virtual void OnHeightmapRebuilt(Heightmap heightmap) {}
    public virtual void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition) {}
    // Explicit interface implementation on purpose: a public method named OnGUI would make Unity call an empty IMGUI handler on
    // every one of the 12 plugin components on every IMGUI event. Modules that really need IMGUI declare their own OnGUI.
    void IBetterWorldsModule.OnGUI() {}
}
