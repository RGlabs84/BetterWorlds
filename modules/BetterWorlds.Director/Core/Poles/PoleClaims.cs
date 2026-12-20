// Portions derived from Better Continents (PoleClaims.cs, MIT, by Wubarrk): connects to BetterWorldsClaims (or BetterContinentsClaims) added by the preloader patcher.

using System;
using System.Reflection;

namespace BetterWorlds.Director.Core;

internal static class PoleClaims
{
    private static FieldInfo? stretchField;
    private static FieldInfo? asksZField;
    private static int claimedSites;
    private static bool bound;

    internal static bool HasPaintClaim => (claimedSites & 1) != 0;
    internal static bool HasWeatherClaim => (claimedSites & 6) != 0;
    internal static string HookName { get; private set; } = "(none)";

    internal static void Bind()
    {
        if (bound) return;
        bound = true;
        try
        {
            var gameAsm = typeof(WorldGenerator).Assembly;
            var t = gameAsm.GetType("BetterWorldsClaims") ?? gameAsm.GetType("BetterContinentsClaims");
            if (t == null) return;
            stretchField = t.GetField("Stretch", BindingFlags.Public | BindingFlags.Static);
            asksZField = t.GetField("WeatherAsksZ", BindingFlags.Public | BindingFlags.Static);
            var sitesField = t.GetField("Sites", BindingFlags.Public | BindingFlags.Static);
            if (sitesField != null && sitesField.GetValue(null) is int s)
                claimedSites = s;
            HookName = t.Name;
            BetterWorldsDirector.Log?.LogInfo($"[Poles] Connected to preloader claim hook {HookName} (sites mask {claimedSites}).");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[Poles] Could not bind preloader claim hook: {ex.Message}");
        }
    }

    internal static void UpdateFields()
    {
        if (stretchField == null) return;
        try
        {
            bool fix = BwSync.FixPolesOnStretchedWorlds?.Value ?? true;
            float stretch = WorldConfigStore.InWorld && fix ? PoleFixes.CallStretch : 1f;
            stretchField.SetValue(null, stretch);
            if (asksZField != null)
            {
                bool asksZ = WorldConfigStore.InWorld && (stretch != 1f || !WorldSize.Current.IsVanilla || PoleFixes.DeepNorthWeatherUsesZ);
                asksZField.SetValue(null, asksZ);
            }
        }
        catch
        {
            // best effort
        }
    }
}
