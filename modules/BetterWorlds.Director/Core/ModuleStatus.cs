using System;
using System.Collections.Generic;
using System.Reflection;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Director.Core;

/// <summary>
/// One-line facts the Utilities tab shows about modules the Director cannot reference (they reference the Director): the world's baked layer (BetterBakes) and the roads (BetterRoutes). Each is read
/// by reflection from a public member the module provides; a module that is not installed, or does not provide the member yet, adds no line. Never throws.
/// </summary>
internal static class ModuleStatus
{
    /// <summary>The offline tests replace how a type is found (the plugins are separate assemblies).</summary>
    internal static Func<string, Type?> FindType = name =>
    {
        try { return Type.GetType(name, throwOnError: false); }
        catch { return null; }
    };

    private static Type? Find(string name)
    {
        try { return FindType(name); }
        catch { return null; }
    }

    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    /// <summary><c>World baked layer: revision 7, 682,000 records in 1,354 zones</c> from <c>BetterWorlds.Bakes.BakedPlacements.StatusLine</c> (static string property or method; null/empty = no layer).</summary>
    internal static string? BakedLayerLine()
    {
        string? text = ReadString(Find("BetterWorlds.Bakes.BakedPlacements, BetterWorlds.Bakes"), "StatusLine");
        return string.IsNullOrEmpty(text) ? null : "World baked layer: " + text;
    }

    /// <summary>
    /// <c>Roads: 3 roads, 1.2 km, 410 zones (paint 3, clear 3), carve 0; field ready</c> from <c>BetterWorlds.Routes.Roads.RoadState.StatusLine()</c>; a Routes build without it is asked
    /// <c>RoadField.Current.Describe()</c> instead.
    /// </summary>
    internal static string? RoadsLine()
    {
        try
        {
            string? text = ReadString(Find("BetterWorlds.Routes.Roads.RoadState, BetterWorlds.Routes"), "StatusLine");
            if (!string.IsNullOrEmpty(text)) return text!.StartsWith("Roads", StringComparison.Ordinal) ? text : "Roads: " + text;
            Type? field = Find("BetterWorlds.Routes.Roads.RoadField, BetterWorlds.Routes");
            if (field == null) return null;
            object? index = (field.GetProperty("Current", Static)?.GetValue(null)) ?? field.GetField("Current", Static)?.GetValue(null);
            if (index == null) return null;
            string? described = index.GetType().GetMethod("Describe", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(index, null) as string;
            return string.IsNullOrEmpty(described) ? "Roads: none" : "Roads: " + described;
        }
        catch { return null; }
    }

    /// <summary><c>Heat map: heatmap.png 8001 x 8001, flat, 122 MB, Heatmap Scale 10: the Ashlands are where the map is above 0</c> from <c>BetterWorlds.Oceans.Core.HeatMap.Summary</c> (empty = no heat map).</summary>
    internal static string? HeatLine()
    {
        string? text = ReadString(Find("BetterWorlds.Oceans.Core.HeatMap, BetterWorlds.Oceans"), "Summary");
        return string.IsNullOrEmpty(text) ? null : "Heat map: " + text;
    }

    /// <summary><c>Cold map: coldmap.png ...</c> from <c>BetterWorlds.Oceans.Core.ColdMap.Summary</c> (empty = no cold map).</summary>
    internal static string? ColdLine()
    {
        string? text = ReadString(Find("BetterWorlds.Oceans.Core.ColdMap, BetterWorlds.Oceans"), "Summary");
        return string.IsNullOrEmpty(text) ? null : "Cold map: " + text;
    }

    /// <summary><c>Lava map: lavamap.png ...</c> from <c>BetterWorlds.Oceans.Core.LavaMap.Summary</c> (empty = no lava map).</summary>
    internal static string? LavaLine()
    {
        string? text = ReadString(Find("BetterWorlds.Oceans.Core.LavaMap, BetterWorlds.Oceans"), "Summary");
        return string.IsNullOrEmpty(text) ? null : "Lava map: " + text;
    }

    /// <summary><c>Weather: storms by BetterWorlds, season Spring (Seasonality)</c> from <c>BetterWorlds.Weather.WeatherApi.StatusLine</c> (static string property or method; absent = no line).</summary>
    internal static string? WeatherLine()
    {
        string? text = ReadString(Find("BetterWorlds.Weather.WeatherApi, BetterWorlds.Weather"), "StatusLine");
        return string.IsNullOrEmpty(text) ? null : (text!.StartsWith("Weather", StringComparison.Ordinal) ? text : "Weather: " + text);
    }

    /// <summary>The state of the baked layer for the Live Bridge (<c>GET /api/bake</c>): <c>BakedPlacements.Info()</c> (static; any object with public members), serialised as it is. Null without the module.</summary>
    internal static object? BakedLayerInfo()
    {
        try
        {
            Type? t = Find("BetterWorlds.Bakes.BakedPlacements, BetterWorlds.Bakes");
            if (t == null) return null;
            MethodInfo? m = t.GetMethod("Info", Static, null, Type.EmptyTypes, null);
            if (m != null) return m.Invoke(null, null);
            return t.GetProperty("Info", Static)?.GetValue(null);
        }
        catch { return null; }
    }

    /// <summary>The map features of the loaded world, one line each (the maps core is part of the Director, so no reflection): "forestmap.png ...", "High terrain: ...".</summary>
    internal static List<string> MapLines()
    {
        var list = new List<string>();
        try { list.AddRange(MapsCoreModule.StatusLines); } catch { }
        try { list.AddRange(GroundMapsModule.StatusLines); } catch { }     // 0.11.2: the paint, moss and terrain maps and the biome precision
        return list;
    }

    /// <summary>Which ground-paint and vegetation-clear sources are registered and whether their patches are on the game (<see cref="GroundStatus.Describe"/>); never throws.</summary>
    internal static List<string> GroundLines()
    {
        try { return new List<string>(GroundStatus.Describe()); }
        catch { return new List<string>(); }
    }

    /// <summary>The lines of the modules that are there, in the order the tab shows them.</summary>
    internal static List<string> Lines()
    {
        var list = new List<string>();
        string? baked = BakedLayerLine();
        if (baked != null) list.Add(baked);
        string? roads = RoadsLine();
        if (roads != null) list.Add(roads);
        string? heat = HeatLine();
        if (heat != null) list.Add(heat);
        string? cold = ColdLine();
        if (cold != null) list.Add(cold);
        string? lava = LavaLine();
        if (lava != null) list.Add(lava);
        string? weather = WeatherLine();
        if (weather != null) list.Add(weather);
        return list;
    }

    private static string? ReadString(Type? type, string member)
    {
        if (type == null) return null;
        try
        {
            PropertyInfo? p = type.GetProperty(member, Static);
            if (p != null) return p.GetValue(null) as string;
            return type.GetMethod(member, Static, null, Type.EmptyTypes, null)?.Invoke(null, null) as string;
        }
        catch { return null; }
    }
}
