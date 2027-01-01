using System;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Orders the world lifecycle: resolve the per-world config, tell the modules, and tell them again when the world goes away.
/// Driven only by the Harmony hooks in <see cref="BetterWorldsDirector"/>.
/// </summary>
internal static class WorldLifecycle
{
    private static bool configDispatched;   // a (non-menu) world got OnWorldConfigLoaded and has not been unloaded yet

    /// <summary><c>WorldGenerator.Initialize(World)</c> Prefix.</summary>
    internal static void BeforeWorldInit(World? world)
    {
        try
        {
            // The previous real world never reached a logout hook (crash path, connection error...): unload it first.
            // A multiplayer profile that has just arrived for the NEW connection must survive that.
            if (configDispatched)
            {
                BetterWorldsDirector.Log?.LogInfo("[WorldLifecycle] Previous world was not unloaded before a new world initialised; unloading it now.");
                Unload("new world init", keepServerProfile: true);
            }

            WorldConfigStore.BeginWorld(world);
            BiomeHost.BuBridge.FlushPending();              // an upgrade state BiomeUpgrade handed over before this world's folder existed
            ProfileSync.CheckClientProfile();
            if (world != null && !world.m_menu && !WorldConfigStore.IsRemoteClient) ProfileSync.WarmHashes();      // the big maps are hashed on a worker, not during the first join
            try
            {
                if (world != null) ModuleRegistry.DispatchWorldConfigLoaded(world);
            }
            finally
            {
                WorldConfigStore.CommitWorld(world);
                configDispatched = world != null && !world.m_menu;
            }

            // Per-world Director state (layers live in the world's own profile folder)
            WorldLayerManager.LoadForWorld();

            BetterWorldsDirector.Log?.LogInfo(
                $"[WorldLifecycle] Config loaded for '{world?.m_name ?? "?"}' (menu={world?.m_menu == true}, key={WorldConfigStore.ActiveWorldKey ?? "-"}, new={WorldConfigStore.IsNewWorld}, remote={WorldConfigStore.IsRemoteClient}, locked={WorldConfigStore.WorldgenLocked}).");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[WorldLifecycle] Error while preparing world config: {ex}");
        }
    }

    /// <summary>The world is being put away (its size goes back to vanilla's): nothing of it is worth drawing again.</summary>
    internal static bool Ending { get; private set; }

    /// <summary><c>Game.Shutdown</c> Prefix, <c>ZNet.OnDestroy</c> Prefix, new-world init, plugin shutdown. Idempotent.</summary>
    internal static void Unload(string reason, bool keepServerProfile = false)
    {
        if (!configDispatched && !WorldConfigStore.InWorld)
        {
            // No world began, but a join may have applied the server's size already (the profile is accepted before the world starts): the menu is vanilla size.
            if (!keepServerProfile) WorldSizeControl.ResetToVanilla(reason);
            return;
        }
        try
        {
            BetterWorldsDirector.Log?.LogInfo($"[WorldLifecycle] Unloading world '{WorldConfigStore.ActiveWorldKey ?? "?"}' ({reason}).");
            configDispatched = false;
            ModuleRegistry.DispatchWorldUnload();
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[WorldLifecycle] Error while unloading world: {ex}");
        }
        finally
        {
            ResetStatics();
            Ending = true;
            try { WorldConfigStore.EndWorld(keepServerProfile); }
            finally { Ending = false; }
        }
    }

    /// <summary>Director-owned per-world state: layers, rebuild queue, importer, studio UI.</summary>
    internal static void ResetStatics()
    {
        try
        {
            RebuildScheduler.Cancel();
            DesignMode.Reset();
            WorldLayerManager.Reset();
            ProjectImporter.Reset();
            UI.WorldBuilderStudio.ResetForWorldChange();
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[WorldLifecycle] Reset failed: {ex.Message}");
        }
    }
}
