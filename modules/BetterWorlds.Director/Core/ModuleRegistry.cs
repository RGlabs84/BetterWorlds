using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using BetterWorlds.API;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Central registry managing all BetterWorlds modules, their lifecycle hooks,
/// capability queries, and Studio HUD tabs.
/// </summary>
public static class ModuleRegistry
{
    private static readonly List<IBetterWorldsModule> Modules = [];
    private static readonly List<IStudioTab> StudioTabs = [];
    private static ManualLogSource? Log => BetterWorldsDirector.Log;

    /// <summary>All currently registered modules, sorted by priority.</summary>
    public static IReadOnlyList<IBetterWorldsModule> AllModules => Modules;

    /// <summary>All active Studio tabs contributed by registered modules.</summary>
    public static IReadOnlyList<IStudioTab> AllStudioTabs => StudioTabs;

    /// <summary>
    /// Registers a module with the Director. Sorts automatically by priority.
    /// </summary>
    public static void RegisterModule(IBetterWorldsModule module)
    {
        if (module == null) return;

        if (Modules.Any(m => m.Id.Equals(module.Id, StringComparison.OrdinalIgnoreCase)))
        {
            Log?.LogWarning($"[ModuleRegistry] Module with ID '{module.Id}' is already registered. Skipping duplicate.");
            return;
        }

        Modules.Add(module);
        Modules.Sort((a, b) => a.Priority.CompareTo(b.Priority));

        if (module is IStudioTab tab)
        {
            RegisterStudioTab(tab);
        }

        Log?.LogInfo($"[ModuleRegistry] Registered module '{module.Name}' v{module.Version} [Priority: {module.Priority}]");

        // If the Director is already awake, notify this module immediately
        if (BetterWorldsDirector.Instance != null)
        {
            if (module is BetterWorldsModuleBase bwb)
            {
                bwb.TriggerDirectorAwake();
            }
            else if (module.IsEnabled)
            {
                try
                {
                    module.OnDirectorAwake();
                }
                catch (Exception ex)
                {
                    Log?.LogError($"[ModuleRegistry] Error in OnDirectorAwake for {module.Id}: {ex}");
                }
            }
        }
    }

    /// <summary>
    /// Scans loaded assemblies in the AppDomain to discover and ensure all IBetterWorldsModule implementations
    /// are registered with the Director, providing redundancy if BepInEx load ordering differs.
    /// </summary>
    public static void DiscoverModules()
    {
        try
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var asm in assemblies)
            {
                string asmName = asm.GetName().Name;
                if (!asmName.StartsWith("BetterWorlds", StringComparison.OrdinalIgnoreCase)) continue;

                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException rtle)
                {
                    types = rtle.Types.Where(t => t != null).ToArray()!;
                }
                catch
                {
                    continue;
                }

                foreach (var t in types)
                {
                    if (t == null || t.IsAbstract || t.IsInterface) continue;
                    if (typeof(IBetterWorldsModule).IsAssignableFrom(t))
                    {
                        if (Modules.Any(m => m.GetType() == t)) continue;

                        try
                        {
                            if (typeof(Component).IsAssignableFrom(t))
                            {
#pragma warning disable CS0618
                                var existing = UnityEngine.Object.FindObjectOfType(t) as IBetterWorldsModule;
#pragma warning restore CS0618
                                if (existing != null)
                                {
                                    RegisterModule(existing);
                                }
                                // Never call Activator.CreateInstance on a MonoBehaviour/BaseUnityPlugin;
                                // BepInEx instantiates dependent BaseUnityPlugin components and runs their Awake().
                                continue;
                            }

                            var instance = Activator.CreateInstance(t) as IBetterWorldsModule;
                            if (instance != null)
                            {
                                RegisterModule(instance);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log?.LogWarning($"[ModuleRegistry] Could not auto-instantiate discovered module {t.FullName}: {ex.Message}");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log?.LogError($"[ModuleRegistry] Error discovering modules: {ex}");
        }
    }

    /// <summary>
    /// Registers an independent Studio tab into the Studio HUD.
    /// </summary>
    public static void RegisterStudioTab(IStudioTab tab)
    {
        if (tab == null) return;
        if (!StudioTabs.Contains(tab))
        {
            StudioTabs.Add(tab);
            StudioTabs.Sort((a, b) => a.TabOrder.CompareTo(b.TabOrder));
        }
    }

    /// <summary>
    /// Retrieves the first registered module conforming to type T.
    /// </summary>
    public static T? GetModule<T>() where T : class
    {
        return Modules.OfType<T>().FirstOrDefault();
    }

    /// <summary>
    /// Retrieves all registered modules conforming to type T.
    /// </summary>
    public static IEnumerable<T> GetModules<T>() where T : class
    {
        return Modules.OfType<T>();
    }

    // Lifecycle dispatches with per-module exception isolation

    public static void DispatchDirectorAwake()
    {
        foreach (var mod in Modules)
        {
            if (!mod.IsEnabled) continue;
            try
            {
                if (mod is BetterWorldsModuleBase bwb)
                {
                    bwb.TriggerDirectorAwake();
                }
                else
                {
                    mod.OnDirectorAwake();
                }
            }
            catch (Exception ex)
            {
                Log?.LogError($"[ModuleRegistry] Error in OnDirectorAwake for {mod.Id}: {ex}");
            }
        }
    }

    public static void DispatchWorldInit(WorldGenerator worldGen)
    {
        foreach (var mod in Modules)
        {
            if (!mod.IsEnabled) continue;
            try
            {
                mod.OnWorldInit(worldGen);
            }
            catch (Exception ex)
            {
                Log?.LogError($"[ModuleRegistry] Error in OnWorldInit for {mod.Id}: {ex}");
            }
        }
    }

    public static void DispatchWorldLoaded()
    {
        foreach (var mod in Modules)
        {
            if (!mod.IsEnabled) continue;
            try
            {
                mod.OnWorldLoaded();
            }
            catch (Exception ex)
            {
                Log?.LogError($"[ModuleRegistry] Error in OnWorldLoaded for {mod.Id}: {ex}");
            }
        }
    }

    /// <summary>
    /// Dispatches <see cref="IBetterWorldsModule.OnWorldConfigLoaded"/> in priority order (Lands first). Works on a snapshot of the module list,
    /// and a throwing module never stops the others.
    /// </summary>
    public static void DispatchWorldConfigLoaded(World world)
    {
        foreach (var mod in Modules.ToArray())
        {
            if (!mod.IsEnabled) continue;
            try
            {
                mod.OnWorldConfigLoaded(world);
            }
            catch (Exception ex)
            {
                Log?.LogError($"[ModuleRegistry] Error in OnWorldConfigLoaded for {mod.Id}: {ex}");
            }
        }
    }

    /// <summary>Dispatches <see cref="IBetterWorldsModule.OnWorldUnload"/> in reverse priority order (teardown), exception-isolated per module.</summary>
    public static void DispatchWorldUnload()
    {
        var snapshot = Modules.ToArray();
        for (int i = snapshot.Length - 1; i >= 0; i--)
        {
            var mod = snapshot[i];
            if (!mod.IsEnabled) continue;
            try
            {
                mod.OnWorldUnload();
            }
            catch (Exception ex)
            {
                Log?.LogError($"[ModuleRegistry] Error in OnWorldUnload for {mod.Id}: {ex}");
            }
        }
    }

    public static void DispatchHeightmapRebuilt(Heightmap heightmap)
    {
        foreach (var mod in Modules)
        {
            if (!mod.IsEnabled) continue;
            try
            {
                mod.OnHeightmapRebuilt(heightmap);
            }
            catch (Exception ex)
            {
                Log?.LogError($"[ModuleRegistry] Error in OnHeightmapRebuilt for {mod.Id}: {ex}");
            }
        }
    }

    public static void DispatchZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition)
    {
        foreach (var mod in Modules)
        {
            if (!mod.IsEnabled) continue;
            try
            {
                mod.OnZoneGenerated(zoneSystem, referencePosition);
            }
            catch (Exception ex)
            {
                Log?.LogError($"[ModuleRegistry] Error in OnZoneGenerated for {mod.Id}: {ex}");
            }
        }
    }

    public static void DispatchExternalFileChanged(string fullPath)
    {
        string ext = Path.GetExtension(fullPath);
        string filename = Path.GetFileName(fullPath);

        foreach (var mod in Modules.OfType<ILiveSyncable>())
        {
            if (mod is IBetterWorldsModule bm && !bm.IsEnabled) continue;

            if (mod.WatchedExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    mod.OnExternalFileChanged(filename, fullPath);
                    Log?.LogInfo($"[ModuleRegistry] Notified {((IBetterWorldsModule)mod).Id} of external change to '{filename}'");
                }
                catch (Exception ex)
                {
                    Log?.LogError($"[ModuleRegistry] Error in OnExternalFileChanged for {((IBetterWorldsModule)mod).Id}: {ex}");
                }
            }
        }
    }
}
