using System;
using System.Collections.Generic;
using BepInEx.Logging;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Routes.Core;

/// <summary>The active routes configuration (one per loaded world) plus the module's logger and helpers.</summary>
public static class RouteState
{
    public const string ConfigFileName = "routes.json";
    public const string StateFileName = "routes_state.json";

    internal static ManualLogSource? Log;
    /// <summary>The plugin instance; hosts the carve coroutines.</summary>
    internal static MonoBehaviour? Host;

    private static RouteConfig config = new RouteConfig();
    /// <summary>Bumped whenever the route list may have changed (gizmos / IsOnRoad cache / auto-carve signature).</summary>
    public static int Version { get; private set; }

    public static RouteConfig Config
    {
        get => config;
        set { config = value ?? new RouteConfig(); Version++; }
    }

    public static void Touched() => Version++;

    /// <summary>Back to an empty, identity configuration.</summary>
    public static void Reset()
    {
        config = new RouteConfig();
        Version++;
    }

    /// <summary>Loads routes.json through <see cref="WorldConfigStore"/>. Keeps the current config and returns false when the file is malformed.</summary>
    public static bool Reload(string reason)
    {
        string? json = WorldConfigStore.ReadText(ConfigFileName);
        if (json == null) return true;   // no file: no routes
        if (RouteConfig.TryParse(json, out RouteConfig? cfg, out string? error) && cfg != null)
        {
            Config = cfg;
            Log?.LogInfo($"[BetterRoutes] Loaded {ConfigFileName} ({reason}): {cfg.Routes.Count} route(s).");
            return true;
        }
        Log?.LogError($"[BetterRoutes] {ConfigFileName} could not be read ({error}). Keeping the last good routes; the file was not touched.");
        return false;
    }

    public static bool Save()
    {
        bool ok = WorldConfigStore.WriteText(ConfigFileName, config.ToJson());
        if (ok) Log?.LogInfo($"[BetterRoutes] Saved {ConfigFileName} to {WorldConfigStore.ResolveWritePath(ConfigFileName)}");
        return ok;
    }
}
