// Portions derived from Better Continents (PoleOwners.cs, MIT, by Wubarrk): who is in force for each pole fix, and Changed event for WorldApi.

using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core;

internal static class PoleOwners
{
    public const string SnowPaint = "snow_paint";
    public const string Weather = "weather";
    public const string CalmSea = "calm_sea";
    public const string Rings = "rings";
    public const string WorldSizeFix = "world_size";
    public const string ShaderSwap = "shader_swap";

    public const string Me = "BetterWorlds";
    public const string Game = "valheim";

    private static readonly Dictionary<string, string> owners = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> descriptions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    internal static event Action? Changed;

    internal static void Refresh()
    {
        bool inWorld = WorldConfigStore.InWorld;
        bool shapes = inWorld && !WorldConfigStore.IsLegacyWorld;
        bool ews = ExpandWorldCompat.ExpandWorldSizeInstalled;
        bool ewd = ExpandWorldCompat.ExpandWorldDataInstalled;
        float stretch = PoleFixes.CallStretch;
        bool fixPoles = BwSync.FixPolesOnStretchedWorlds?.Value ?? true;

        string sizeOwner = !inWorld ? Game : ews ? ExpandWorldCompat.ExpandWorldSizeGuid : !WorldSize.Current.IsVanilla ? Me : Game;
        string ringsOwner = !inWorld ? Game : (shapes && !ews && LayoutPatches.Layout.Patched) ? Me : ewd ? ExpandWorldCompat.ExpandWorldDataGuid : ews ? ExpandWorldCompat.ExpandWorldSizeGuid : Game;
        string paintOwner = !inWorld ? Game : (PoleClaims.HasPaintClaim || (fixPoles && stretch != 1f)) ? Me : ews ? ExpandWorldCompat.ExpandWorldSizeGuid : Game;
        string weatherOwner = !inWorld ? Game : (PoleClaims.HasWeatherClaim || (fixPoles && stretch != 1f)) ? Me : ews ? ExpandWorldCompat.ExpandWorldSizeGuid : Game;
        string calmSeaOwner = !inWorld ? Game : (fixPoles && stretch != 1f) ? Me : ews ? ExpandWorldCompat.ExpandWorldSizeGuid : Game;
        string shaderOwner = PoleShaderSwap.Loaded ? Me : Game;

        bool changed = false;
        lock (Gate)
        {
            changed |= Set(WorldSizeFix, sizeOwner, $"world size: {sizeOwner} (radius {WorldSize.Current.WorldRadius:0} m, edge {WorldSize.Current.EdgeSize:0} m)");
            changed |= Set(Rings, ringsOwner, $"rings: {ringsOwner}");
            changed |= Set(SnowPaint, paintOwner, $"snow paint: {paintOwner} (early claim: {PoleClaims.HasPaintClaim}, stretch: {stretch:0.###})");
            changed |= Set(Weather, weatherOwner, $"weather: {weatherOwner} (early claim: {PoleClaims.HasWeatherClaim}, stretch: {stretch:0.###})");
            changed |= Set(CalmSea, calmSeaOwner, $"calm sea: {calmSeaOwner} (stretch: {stretch:0.###})");
            changed |= Set(ShaderSwap, shaderOwner, $"pole shader swap: {shaderOwner} (mode: {PoleShaderSwap.Mode})");
        }

        PoleClaims.UpdateFields();

        if (changed)
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[WorldApi] Changed listener threw: {ex.Message}"); }
        }
    }

    private static bool Set(string fix, string owner, string desc)
    {
        bool diff = !owners.TryGetValue(fix, out var prev) || prev != owner
                 || !descriptions.TryGetValue(fix, out var prevDesc) || prevDesc != desc;
        owners[fix] = owner;
        descriptions[fix] = desc;
        return diff;
    }

    internal static string Owner(string fix)
    {
        if (string.IsNullOrEmpty(fix)) return Game;
        lock (Gate) return owners.TryGetValue(fix, out var o) ? o : Game;
    }

    internal static bool Owns(string fix) => Owner(fix) == Me;

    internal static string Describe(string fix)
    {
        if (string.IsNullOrEmpty(fix)) return "";
        lock (Gate) return descriptions.TryGetValue(fix, out var d) ? d : $"{fix}: {Game}";
    }

    internal static IReadOnlyList<string> DescribeAll()
    {
        lock (Gate)
        {
            return new[]
            {
                Describe(WorldSizeFix),
                Describe(Rings),
                Describe(SnowPaint),
                Describe(Weather),
                Describe(CalmSea),
                Describe(ShaderSwap)
            };
        }
    }
}
