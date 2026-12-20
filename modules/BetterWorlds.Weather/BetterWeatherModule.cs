using System;
using System.IO;
using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Weather.Bridges;
using BetterWorlds.Weather.Core;
using BetterWorlds.Weather.Patches;
using BetterWorlds.Weather.Systems;
using BetterWorlds.Weather.UI;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Weather
{
    [BepInPlugin(ModGUID, ModName, ModVersion)]
    [BepInDependency("com.wubarrk.betterworlds", BepInDependency.DependencyFlags.HardDependency)]
    // Soft dependencies are for LOAD ORDER only (these mods are read, never required, and none is declared incompatible): they load first, so their
    // plugin objects and assemblies exist when this module looks for them.
    [BepInDependency(RagnarokBridge.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(FireFrontBridge.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(SeasonalityProvider.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(ShudnalSeasonsProvider.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class BetterWeatherModule : BetterWorldsModuleBase, IStudioTab, ILiveSyncable, IWeatherDirector
    {
        public const string ModGUID = "com.wubarrk.betterworlds.weather";
        public const string ModName = "BetterWeather";
        public const string ModVersion = "0.11.0";

        /// <summary>Weather settings. Runtime only (no terrain involved), synced to clients.</summary>
        public const string ConfigFile = "weather.json";

        public override string Id => ModName;
        public override string Name => "Better Weather & Squall Fronts";
        public override string Version => ModVersion;
        public override int Priority => 110;

        // IStudioTab delegation
        private readonly WeatherStudioTab _studioTab = new();
        public string TabTitle => _studioTab.TabTitle;
        public int TabOrder => _studioTab.TabOrder;
        public void DrawTab(Rect clientArea) => _studioTab.DrawTab(clientArea);
        public void DrawSceneGizmos() => _studioTab.DrawSceneGizmos();

        // ILiveSyncable
        public string[] WatchedExtensions => [".json"];

        private Harmony? _harmony;
        private static int _seed;
        private static bool _dirty;
        private static float _dirtyAt;

        public override void OnDirectorAwake()
        {
            base.OnDirectorAwake();

            WorldConfigStore.RegisterSyncedFile(ConfigFile, affectsWorldgen: false);

            _harmony = new Harmony(ModGUID);
            // Each patch class on its own, so one that fails to bind cannot take the others down.
            foreach (Type patch in new[] { typeof(EnvManClimatePatch), typeof(RandEventSystemAwakePatch) })
            {
                try { _harmony.PatchAll(patch); }
                catch (Exception ex) { Debug.LogError($"[{Name}] Error applying Harmony patch {patch.Name}: {ex}"); }
            }
            FireFrontBridge.EnsurePatched(_harmony);

            // The procedural storm cells start in a disc that follows the layout: build them again when the world size switches.
            WorldSize.Changed += OnWorldSizeChanged;

            LoadConfig();
            Debug.Log($"[{Name}] {ModVersion} initialised: deterministic storm cells, weather patterns, forced weather and wind.");
        }

        private void Update()
        {
            if (_dirty && Time.unscaledTime - _dirtyAt > 1.0f)
            {
                _dirty = false;
                SaveConfig();
            }
            if (!IsEnabled || ZNet.instance == null) return;      // switched off, or the main menu (no world, nothing to schedule or read)
            float now = Time.realtimeSinceStartup;
            SeasonService.Tick(now);
            StormEventSystem.Tick(now);
        }

        // ------------------------------------------------------------------ lifecycle

        public override void OnWorldConfigLoaded(World world)
        {
            _seed = world != null ? world.m_seed : 0;
            SeasonService.Reset();
            StormEventSystem.ResetScheduler();      // (the events were registered when the scene loaded, before this world's settings were read: kept and refreshed)
            LoadConfig();
            if (_harmony != null) FireFrontBridge.EnsurePatched(_harmony);     // in case FireFront finished loading after this module woke
            LogOwners();
        }

        public override void OnWorldUnload()
        {
            EnvManClimatePatch.Reset();
            SquallFrontEngine.Clear();
            BiomeClimateEngine.Clear();
            SeasonService.Reset();
            StormEventSystem.Reset();
            _dirty = false;
            _seed = 0;
        }

        /// <summary>One line per world that says who runs what, so "nothing happens" can be told from "deferred".</summary>
        private void LogOwners()
        {
            try
            {
                Debug.Log($"[{Name}] Storm events: {StormEventSystem.Owner}" +
                          (RagnarokBridge.Running ? $" (Ragnarok's Wrath {RagnarokBridge.Version} is installed)" : "") +
                          $"; seasons: {WeatherState.Config.Seasons.Mode}; FireFront rain check: {(FireFrontBridge.Running ? "on" : "not installed")}.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{Name}] Could not say who runs the storms: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ IWeatherDirector (over WeatherApi)

        /// <summary>The wind at the position: the wind BetterWorlds holds there (forced, a storm cell's or a weather track's), else the game's current wind (which is not positional).</summary>
        public Vector3 GetWindVector(float wx, float wz)
        {
            double t = ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0.0;
            if (WeatherApi.TryWindAt(wx, wz, t, out float angle, out float intensity))
            {
                float r = angle * Mathf.Deg2Rad;
                return new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r)) * intensity;
            }
            EnvMan? env = EnvMan.instance;
            return env != null ? env.GetWindForce() : Vector3.zero;
        }

        /// <summary>The environment this module forces everywhere (empty: none).</summary>
        public string GetActiveWeatherOverride() => WeatherState.Config.ForcedWeatherName ?? "";

        /// <summary>Forces (or, with null or empty, releases) a weather everywhere. Host or admin only; the name must be one of the game's environments.</summary>
        public void SetWeatherOverride(string? weatherName)
        {
            if (!StudioAuthority.CanEditConfig) { Debug.LogWarning($"[{Name}] SetWeatherOverride refused: only the host or an admin can change the weather."); return; }
            string name = (weatherName ?? "").Trim();
            if (name.Length > 0 && BiomeClimateEngine.Resolve(name) == null) { Debug.LogWarning($"[{Name}] SetWeatherOverride refused: '{name}' is not an environment of this game."); return; }
            WeatherState.Config.ForcedWeatherName = name;
            PushRuntime(rebuildCells: false);
            MarkDirty();
        }

        private static void OnWorldSizeChanged(WorldGeometry geometry)
        {
            try { PushRuntime(rebuildCells: true); }
            catch (Exception ex) { Debug.LogError($"[BetterWeather] Rebuilding the storm cells for the new world size failed: {ex.Message}"); }
        }

        private void OnDestroy()
        {
            WorldSize.Changed -= OnWorldSizeChanged;
            _harmony?.UnpatchSelf();
            EnvManClimatePatch.Reset();
            Debug.Log($"[{Name}] Unloaded.");
        }

        // ------------------------------------------------------------------ config

        public void OnExternalFileChanged(string relativePath, string fullPath)
        {
            if (Path.GetFileName(relativePath).Equals(ConfigFile, StringComparison.OrdinalIgnoreCase))
            {
                Debug.Log($"[{Name}] {ConfigFile} changed on disk; reloading.");
                LoadConfig();
            }
        }

        /// <summary>Reads weather.json through the config store. A malformed file keeps the last good config.</summary>
        public static void LoadConfig()
        {
            string? json = WorldConfigStore.ReadText(ConfigFile);
            if (json == null)
            {
                ApplyConfig(new WeatherConfig());
                return;
            }
            if (WeatherConfig.TryParse(json, out var config, out string? error))
            {
                ApplyConfig(config);
            }
            else
            {
                Debug.LogWarning($"[BetterWeather] {ConfigFile} could not be parsed ({error}); keeping the previous settings.");
            }
        }

        public static void ApplyConfig(WeatherConfig config)
        {
            WeatherState.Config = config;
            PushRuntime(rebuildCells: true);
        }

        /// <summary>Copies the working config into the live engine / patch statics.</summary>
        public static void PushRuntime(bool rebuildCells)
        {
            var config = WeatherState.Config;
            SquallFrontEngine.Enabled = config.DynamicSquallsEnabled;
            EnvManClimatePatch.ForcedAngle = config.ForcedWindAngle;
            EnvManClimatePatch.ForcedIntensity = config.ForcedWindIntensity;
            EnvManClimatePatch.WindMultiplier = config.GlobalWindMultiplier;
            WeatherState.Touch();
            StormEventSystem.OnConfigChanged();
            if (rebuildCells)
            {
                SquallFrontEngine.Rebuild(config, _seed);
                BiomeClimateEngine.Rebuild(config);
            }
        }

        /// <summary>Called by the studio tab after an edit; the file is written ~1 s after the last change.</summary>
        public static void MarkDirty()
        {
            _dirty = true;
            _dirtyAt = Time.unscaledTime;
        }

        private static void SaveConfig()
        {
            if (!StudioAuthority.CanEditConfig) return;
            // false is normal: a remote client cannot change the server's file.
            WorldConfigStore.WriteText(ConfigFile, WeatherState.Config.ToJson());
        }
    }
}
