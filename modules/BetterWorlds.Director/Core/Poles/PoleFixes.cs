// Portions derived from Better Continents (PoleFixes.cs & PoleCommands.cs, MIT, by Wubarrk):
// Fixes Deep North calm sea single-division on stretched worlds, polar queries for WorldApi, and the bw_poles console command.

using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

public static class PoleFixes
{
    /// <summary>Registered by BetterOceans: true when a cold map or painted biome map decides Deep North weather.</summary>
    public static volatile Func<bool>? DeepNorthWeatherUsesZProbe;

    /// <summary>Registered by BetterLands: true when the active world has a painted biome map.</summary>
    public static volatile Func<bool>? HasBiomeMapProbe;

    /// <summary>Registered by BetterOceans: true when the active world has a cold map or heat map.</summary>
    public static volatile Func<bool>? HasPolarMapProbe;

    internal static bool InWorld => WorldConfigStore.InWorld;

    internal static bool DeepNorthWeatherUsesZ
    {
        get
        {
            var probe = DeepNorthWeatherUsesZProbe;
            if (probe == null) return false;
            try { return probe(); } catch { return false; }
        }
    }

    internal static bool Active => InWorld && (BwSync.FixPolesOnStretchedWorlds?.Value ?? true) && CallStretch != 1f;
    internal static float Stretch => Active ? CallStretch : 1f;

    internal static float LayoutScale
    {
        get
        {
            if (!InWorld || WorldConfigStore.IsLegacyWorld) return 1f;
            float r = (float)WorldSize.Current.WorldRadius;
            if (!(r > 0f) || float.IsNaN(r) || float.IsInfinity(r) || Math.Abs(r - 10000f) < 0.5f) return 1f;
            return (float)Math.Round(r / 10000.0, 4);
        }
    }

    internal static float ShaderScale => PoleShaderOverrides.Scale ?? (Active ? Stretch : LayoutScale);
    internal static bool ShaderScaleIsLayout => PoleShaderOverrides.Scale == null && !Active && LayoutScale != 1f;

    internal static bool ShaderRegions
    {
        get
        {
            if (PoleShaderOverrides.HasSource) return true;
            if (Active || !InWorld || WorldConfigStore.IsLegacyWorld) return false;
            if (BwSync.PoleShaderRegionsEnabled is { Value: false }) return false;
            bool hasBiome = false, hasPolar = false;
            try { hasBiome = HasBiomeMapProbe?.Invoke() ?? false; } catch { }
            try { hasPolar = HasPolarMapProbe?.Invoke() ?? false; } catch { }
            return hasBiome || hasPolar;
        }
    }

    internal static bool Headless
    {
        get
        {
            try
            {
                if (ZNet.instance != null && ZNet.instance.IsDedicated()) return true;
                return UnityEngine.SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null;
            }
            catch { return false; }
        }
    }

    internal static float CallStretch
    {
        get
        {
            if (!InWorld) return 1f;
            if (ExpandWorldCompat.ExpandWorldSizeInstalled && ExpandWorldCompat.TryReadExpandWorldSize(out _, out _, out float s, out _))
                return s > 0f && !float.IsInfinity(s) && !float.IsNaN(s) ? s : 1f;
            float cached = ExpandWorldCompat.ExpandWorldSizeStretch;
            return cached > 0f && !float.IsInfinity(cached) && !float.IsNaN(cached) ? cached : 1f;
        }
    }

    internal static bool IsDeepnorthAt(float x, float z)
    {
        try
        {
            float s = (BwSync.FixPolesOnStretchedWorlds?.Value ?? true) ? CallStretch : 1f;
            if (s > 0f && s != 1f) return WorldGenerator.IsDeepnorth(x / s, z / s);
            return WorldGenerator.IsDeepnorth(x, z);
        }
        catch { return false; }
    }

    internal static bool IsAshlandsAt(float x, float z)
    {
        try
        {
            float s = (BwSync.FixPolesOnStretchedWorlds?.Value ?? true) ? CallStretch : 1f;
            if (s > 0f && s != 1f) return WorldGenerator.IsAshlands(x / s, z / s);
            return WorldGenerator.IsAshlands(x, z);
        }
        catch { return false; }
    }

    internal static void RegisterCommands()
    {
        try
        {
            new Terminal.ConsoleCommand("bw_poles",
                "Prints who owns each pole fix and checks them. Use 'bw_poles at <x> <z>' to query a point.",
                args =>
                {
                    if (args.Length >= 4 && args[1].Equals("at", StringComparison.OrdinalIgnoreCase)
                        && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                        && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                    {
                        bool dn = IsDeepnorthAt(x, z);
                        bool ash = IsAshlandsAt(x, z);
                        double calm = WorldGenerator.DeepNorthWaveFade(x, z);
                        float heat = WorldGenerator.GetAshlandsOceanGradient(new UnityEngine.Vector3(x, 0f, z));
                        args.Context.AddString($"[poles] at ({x:0.#}, {z:0.#}): DeepNorth={dn}, Ashlands={ash}, CalmSea={calm:0.###}, AshlandsHeat={heat:0.###}");
                        return;
                    }
                    PoleOwners.Refresh();
                    foreach (var line in PoleOwners.DescribeAll())
                        args.Context.AddString("[poles] " + line);
                    args.Context.AddString("[poles] " + VerifyCalmSeaRing());
                });
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[Poles] Could not register bw_poles command: {ex.Message}");
        }
    }

    internal static string VerifyCalmSeaRing()
    {
        try
        {
            float s = (BwSync.FixPolesOnStretchedWorlds?.Value ?? true) ? CallStretch : 1f;
            if (s <= 0f || s == 1f) return "Calm sea check: unstretched (stretch=1).";
            int ok = 0;
            const int N = 16;
            for (int i = 0; i < N; i++)
            {
                double ang = i * (2.0 * Math.PI / N);
                float x = (float)(Math.Sin(ang) * 10000.0 * s);
                float z = (float)(Math.Cos(ang) * 10000.0 * s);
                double got = WorldGenerator.DeepNorthWaveFade(x, z);
                double expected = Math.Max(0.0, Math.Min(1.0, (Math.Sqrt((x / s) * (x / s) + ((z / s) + 4000.0) * ((z / s) + 4000.0)) - 12000.0) / 400.0));
                if (Math.Abs(got - expected) < 0.05) ok++;
            }
            return ok == N ? $"Checked: at {ok} of {N} places calm sea matches stretch {s:0.###}." : $"CHECKED, AND WRONG: {ok} of {N} places matched stretch {s:0.###}.";
        }
        catch (Exception ex)
        {
            return $"Calm sea check failed: {ex.Message}";
        }
    }
}

/// <summary>
/// Single-division guard for WorldGenerator.DeepNorthWaveFade on stretched worlds (BC 0.12.0 parity):
/// captures the real (x, z) at Priority.First before any other mod's prefix divides it, and writes back (x / stretch, z / stretch)
/// at Priority.Last so another mod's division is never compounded.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.DeepNorthWaveFade), new[] { typeof(float), typeof(float) })]
internal static class Patch_PoleFixes_DeepNorthWaveFade
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(float wx, float wy, out (float x, float y, bool active) __state)
    {
        bool active = PoleFixes.InWorld && (BwSync.FixPolesOnStretchedWorlds?.Value ?? true) && PoleFixes.CallStretch != 1f;
        __state = (wx, wy, active);
    }

    [HarmonyPriority(Priority.Last)]
    [HarmonyPrefix]
    private static void ApplyOnce(ref float wx, ref float wy, (float x, float y, bool active) __state)
    {
        if (!__state.active) return;
        float s = PoleFixes.CallStretch;
        if (s > 0f && s != 1f)
        {
            wx = __state.x / s;
            wy = __state.y / s;
        }
    }
}
