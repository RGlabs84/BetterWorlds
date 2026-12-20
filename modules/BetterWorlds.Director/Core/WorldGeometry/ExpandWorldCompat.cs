// Portions derived from Better Continents (compatiblity/EWD.cs, compatiblity/EWS.cs and WorldSizeHelper.SetStretch, LGPL-2.1, by Wubarrk): working beside Expand World Size and Expand World Data.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Expand World Size (<c>expand_world_size</c>) sizes and lays out the world itself; Expand World Data (<c>expand_world_data</c>) keeps its biome and
/// location data in fractions of the world's radius and is told the size. What BetterWorlds does with them, as Better Continents 10 does:
/// <list type="bullet">
/// <item>With Expand World Size installed the layout group stays off: <see cref="WorldSize.Apply"/> hands every group a geometry whose layout is not scaled (ratio 1), so nothing reads a ratio that no patch applies.</item>
/// <item>With Expand World Data installed the Ashlands' limit group tells it the world's size (<see cref="RefreshSize"/>: radius, total radius, stretch 1, biome stretch 1), whenever the group switches, including back to vanilla's. Expand World Size, when installed, tells it itself (with its own stretch), so BetterWorlds leaves that to it.</item>
/// <item><see cref="SetStretch"/> is the hook Better Continents offered Expand World Size (its World Stretch and Biome Stretch). Expand World Size (source of 2026-10-04) looks for it in the plugin whose GUID is <c>BetterContinents</c>, so it does not reach BetterWorlds; the stretch is read from Expand World Size's own configuration instead (<see cref="TryReadExpandWorldSize"/>), and said once.</item>
/// </list>
/// Both mods are found by their plugin GUID in BepInEx's chainloader, at the moment of asking (a mod that loads after the Director is still found; a
/// mod that is found stays found).
/// </summary>
internal static class ExpandWorldCompat
{
    public const string ExpandWorldSizeGuid = "expand_world_size";
    public const string ExpandWorldDataGuid = "expand_world_data";

    // ---- finding them -------------------------------------------------------------------------------------------------------

    private static volatile bool sizeFound, dataFound;
    private static bool? sizeOverride, dataOverride;

    /// <summary>Expand World Size is installed.</summary>
    internal static bool ExpandWorldSizeInstalled
    {
        get
        {
            if (sizeOverride is { } forced)
                return forced;
            return sizeFound || (sizeFound = Installed(ExpandWorldSizeGuid));
        }
    }

    /// <summary>Expand World Data is installed.</summary>
    internal static bool ExpandWorldDataInstalled
    {
        get
        {
            if (dataOverride is { } forced)
                return forced;
            return dataFound || (dataFound = Installed(ExpandWorldDataGuid));
        }
    }

    private static bool Installed(string guid)
    {
        try
        {
            return Chainloader.PluginInfos.ContainsKey(guid);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>For the offline tests: pretend either mod is (true) or is not (false) installed; null looks at the chainloader again.</summary>
    internal static void OverrideInstalledForTests(bool? expandWorldSize, bool? expandWorldData)
    {
        sizeOverride = expandWorldSize;
        dataOverride = expandWorldData;
        sizeFound = dataFound = false;
        logged.Clear();
        setSize = null;
        setSizeBound = false;
        setSizeFailed = false;
        dataLocationProp = null;
        LocationDataSource = null;
        ExpandWorldSizeStretch = 1f;
        ExpandWorldSizeBiomeStretch = 1f;
    }

    // ---- Expand World Data: Location data switch (BC 0.11.2 parity) --------------------------------------------------------

    private static PropertyInfo? dataLocationProp;
    internal static Func<bool?>? LocationDataSource;

    /// <summary>
    /// Whether Expand World Data gives locations their distance windows at the world's size: true with its "Location data" on;
    /// false with it off or when Expand World Data is not installed; null when it is installed and the switch cannot be read.
    /// </summary>
    internal static bool? LocationDataOn()
    {
        if (LocationDataSource != null)
            return LocationDataSource();
        if (!ExpandWorldDataInstalled)
            return false;
        try
        {
            if (dataLocationProp == null && Chainloader.PluginInfos.TryGetValue(ExpandWorldDataGuid, out var info) && info != null && (object?)info.Instance != null)
            {
                var asm = ((object)info.Instance).GetType().Assembly;
                var cfgType = asm.GetType("ExpandWorldData.Configuration");
                if (cfgType == null)
                {
                    Type?[] types;
                    try { types = asm.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types; }
                    foreach (var t in types)
                        if (t != null && t.Name == "Configuration" && t.IsClass && t.GetProperty("DataLocation", BindingFlags.Public | BindingFlags.Static) != null)
                        { cfgType = t; break; }
                }
                dataLocationProp = cfgType?.GetProperty("DataLocation", BindingFlags.Public | BindingFlags.Static);
            }
            return dataLocationProp?.GetValue(null) is bool on ? on : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- Expand World Data: telling it the size ---------------------------------------------------------------------------

    private static MethodInfo? setSize;
    private static bool setSizeBound, setSizeFailed;

    // ExpandWorldData.WorldInfo.Set(float radius, float totalRadius, float stretch, float biomeStretch): it reloads its data when anything changed.
    private static MethodInfo? BindSetSize()
    {
        if (setSizeBound || setSizeFailed)
            return setSize;
        try
        {
            if (!Chainloader.PluginInfos.TryGetValue(ExpandWorldDataGuid, out var info) || info == null || (object?)info.Instance == null)
                return null;
            setSizeBound = true;
            var type = Ewd.EwdTypeNames.Find(((object)info.Instance).GetType().Assembly, Ewd.EwdTypeNames.WorldInfo, out _);   // 1.79 and later: ExpandWorldData.Compatibility.WorldInfo; before: ExpandWorldData.WorldInfo
            if (type == null)
            {
                WorldSize.Log.Warn("Expand World Data compatibility: no WorldInfo type found (tried " + string.Join(", ", Ewd.EwdTypeNames.WorldInfo) + "); skipping (Expand World Data may have changed its API).");
                return null;
            }
            // AccessTools.Method can itself throw AmbiguousMatchException when the name resolves to more than one overload; an optional integration must never take the world down.
            setSize = AccessTools.Method(type, "Set");
            if (setSize == null)
                WorldSize.Log.Warn("Expand World Data compatibility: method \"WorldInfo.Set\" not found; skipping (Expand World Data may have changed its API).");
            return setSize;
        }
        catch (Exception ex)
        {
            setSize = null;
            setSizeFailed = true;
            WorldSize.Log.Warn($"Expand World Data compatibility: failed to resolve WorldInfo.Set ({ex.Message}); skipping.");
            return null;
        }
    }

    /// <summary>Tells Expand World Data the world's radius and total radius (and its stretches). Nothing when it is not installed; a failure is logged once and ends the calls.</summary>
    internal static void RefreshSize(float worldRadius, float worldTotalRadius, float worldStretch, float biomeStretch)
    {
        var set = BindSetSize();
        if (set == null)
            return;
        try
        {
            set.Invoke(null, new object[] { worldRadius, worldTotalRadius, worldStretch, biomeStretch });
        }
        catch (Exception ex)
        {
            WorldSize.Log.Warn($"Expand World Data compatibility: WorldInfo.Set call failed ({(ex.InnerException ?? ex).Message}); disabling further calls.");
            setSize = null;
            setSizeFailed = true;
        }
    }

    /// <summary>
    /// The Ashlands' limit group switched to <paramref name="size"/> (the world's size, or vanilla's when it is off): tell Expand World Data, including
    /// the way back to vanilla's (BC10 forgot that one, so a following vanilla world kept the larger radius). Not when Expand World Size is installed:
    /// it tells Expand World Data itself, with its stretch.
    /// </summary>
    internal static void TellExpandWorldData(WorldGeometry size)
    {
        if (!ExpandWorldDataInstalled || ExpandWorldSizeInstalled)
            return;
        RefreshSize(size.WorldRadius, size.TotalRadius, 1f, 1f);
    }

    // ---- Expand World Size: its stretch ------------------------------------------------------------------------------------

    /// <summary>Expand World Size's World Stretch as last told (1 until then).</summary>
    internal static float ExpandWorldSizeStretch = 1f;
    internal static float ExpandWorldSizeBiomeStretch = 1f;

    /// <summary>
    /// The hook Better Continents offered Expand World Size by reflection (<c>WorldSizeHelper.SetStretch</c>, from 0.10): its World Stretch and Biome Stretch.
    /// Its World Stretch divides the positions the game asks about before the maps are read there, so any stretch but 1 magnifies the maps (only their
    /// centre shows); its Biome Stretch changes only the game's own biome noise. Nothing here changes how a world is made: the log says it once.
    /// </summary>
    public static void SetStretch(float worldStretch, float biomeStretch)
    {
        ExpandWorldSizeStretch = worldStretch;
        ExpandWorldSizeBiomeStretch = biomeStretch;
        NoteStretch();
    }

    private static void NoteStretch()
    {
        float stretch = ExpandWorldSizeStretch;
        if (stretch == 1f)
            return;
        LogOnce("stretch " + stretch.ToString("R", CultureInfo.InvariantCulture), warn: true,
            $"Expand World Size's World Stretch is {stretch.ToString(CultureInfo.InvariantCulture)}: it moves the positions BetterWorlds reads its maps at, so the maps are magnified and only their centre shows. Keep World Stretch at 1 on a BetterWorlds world: its maps already span the world's size.");
    }

    /// <summary>
    /// Expand World Size's World radius, World edge size and stretches, read from its own configuration (<c>ExpandWorldSize.Configuration</c>) by
    /// reflection, since it does not call BetterWorlds. False when it is not installed or has changed its API. Main thread.
    /// </summary>
    internal static bool TryReadExpandWorldSize(out float radius, out float edge, out float stretch, out float biomeStretch)
    {
        radius = edge = 0f;
        stretch = biomeStretch = 1f;
        try
        {
            if (!Chainloader.PluginInfos.TryGetValue(ExpandWorldSizeGuid, out var info) || info == null || (object?)info.Instance == null)
                return false;
            var type = ((object)info.Instance).GetType().Assembly.GetType("ExpandWorldSize.Configuration");
            if (type == null)
                return false;
            if (!ReadFloat(type, "WorldRadius", out radius) || !ReadFloat(type, "WorldEdgeSize", out edge))
                return false;
            // The stretches are only for the log: 1 (none) when it has no such member.
            if (!ReadFloat(type, "WorldStretch", out stretch))
                stretch = 1f;
            if (!ReadFloat(type, "BiomeStretch", out biomeStretch))
                biomeStretch = 1f;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // A static float property or field.
    private static bool ReadFloat(Type type, string name, out float value)
    {
        value = 0f;
        var property = AccessTools.Property(type, name);
        if (property != null && property.PropertyType == typeof(float) && property.GetMethod is { IsStatic: true })
        {
            value = (float)property.GetValue(null, null)!;
            return true;
        }
        var field = AccessTools.Field(type, name);
        if (field != null && field.IsStatic && field.FieldType == typeof(float))
        {
            value = (float)field.GetValue(null)!;
            return true;
        }
        return false;
    }

    // ---- saying what was decided, once ------------------------------------------------------------------------------------

    private static readonly HashSet<string> logged = new();

    private static void LogOnce(string key, bool warn, string text)
    {
        lock (logged)
            if (!logged.Add(key))
                return;
        if (warn)
            WorldSize.Log.Warn(text);
        else
            WorldSize.Log.Info(text);
    }

    /// <summary>world.json asked for a scaled layout but Expand World Size is installed: say once that it lays the world out.</summary>
    internal static void NoteLayoutLeftToExpandWorldSize(WorldGeometry requested)
    {
        LogOnce("layout " + requested.ToString(), warn: false,
            $"Expand World Size is installed: it lays out the world itself, so the layout of {requested} (x{requested.LayoutRatio.ToString("0.###", CultureInfo.InvariantCulture)}) is not applied by BetterWorlds; only the edge follows world.json.");
    }

    /// <summary>What was decided about Expand World Size and Expand World Data for this size, said once per distinct decision.</summary>
    internal static void LogDecisionOnce(WorldGeometry g)
    {
        if (g.IsVanilla)
            return;
        if (ExpandWorldSizeInstalled)
        {
            string key = "ews " + g;
            if (TryReadExpandWorldSize(out float radius, out float edge, out float stretch, out float biomeStretch))
            {
                ExpandWorldSizeStretch = stretch;
                ExpandWorldSizeBiomeStretch = biomeStretch;
                bool same = radius == g.WorldRadius && edge == g.EdgeSize;
                LogOnce(key + " " + radius + " " + edge, warn: !same,
                    same
                        ? $"Expand World Size is installed (World radius {radius.ToString(CultureInfo.InvariantCulture)}, edge {edge.ToString(CultureInfo.InvariantCulture)}, the same as world.json): it also moves the edge constants, so whichever patch runs second finds them already moved and says so; the result is the same."
                        : $"Expand World Size is installed with World radius {radius.ToString(CultureInfo.InvariantCulture)} and edge {edge.ToString(CultureInfo.InvariantCulture)}, but world.json says {g}. Both move the same edge constants and whichever patch runs first wins, so the edge and the maps can disagree. Set Expand World Size's World radius and World edge size to world.json's, or remove it.");
                NoteStretch();
            }
            else
            {
                LogOnce(key, warn: false,
                    "Expand World Size is installed: it lays out the world and moves the same edge constants as BetterWorlds; whichever patch runs second finds them already moved and says so. Keep its World radius and World edge size equal to world.json's.");
            }
        }
        if (ExpandWorldDataInstalled)
        {
            LogOnce("ewd " + g + " " + ExpandWorldSizeInstalled, warn: false,
                ExpandWorldSizeInstalled
                    ? "Expand World Data is installed: Expand World Size tells it the world size, so BetterWorlds does not."
                    : $"Expand World Data is installed: BetterWorlds tells it the world size (radius {g.WorldRadius.ToString(CultureInfo.InvariantCulture)}, total {g.TotalRadius.ToString(CultureInfo.InvariantCulture)}) and does not scale the location distances itself (its location data is in fractions of the radius).");
        }
    }
}
