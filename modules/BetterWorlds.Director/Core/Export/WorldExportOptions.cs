// Derived from Better Continents 10 (LGPL-2.1): WorldExport.Options and WorldExportCommands.TryParse (DebugUtils.Export.cs).

using System;
using System.Collections.Generic;
using System.Globalization;

namespace BetterWorlds.Director.Core.Export;

/// <summary>Whether heightmap-fine.png is made beside heightmap.png (fine heights, format 1): 4 bits refine a grey step to a sixteenth, 8 bits to a 256th.</summary>
public enum FineHeightsMode
{
    /// <summary>4 bits where one grey step of heightmap.png is more than 1.5 cm (Heightmap Amount above about 4.92), none below.</summary>
    Auto,
    Off,
    Bits4,
    Bits8,
}

/// <summary>
/// What one world export makes (<c>bw_export</c>, the Studio's Export tab): Better Continents 10's <c>bc_export</c> options, the same names and ranges, plus BetterWorlds' cold map.
/// Pure: no Unity, no game. The defaults are BC10's; <see cref="WorldExportSettings"/> applies the config's Default Size, Default Heightmap Amount and Default Sea Level.
/// </summary>
public sealed class WorldExportOptions
{
    public const int MinSize = 128;
    public const int MaxSize = 16384;
    /// <summary>The most a Heightmap Amount can be (BC10's SettingsSchema.MaxHeightmapAmount): at Sea Level 0.5 it spans -30 m to 16,170 m.</summary>
    public const float MaxHeightmapAmount = 81f;
    /// <summary>The largest Heatmap Scale (BC10's range).</summary>
    public const float MaxHeatScale = 100f;

    /// <summary>Pixels per side of every map (128 to Largest Size).</summary>
    public int Size = 4096;
    /// <summary>The Heightmap Amount the heights are encoded for (above 0, at most 81).</summary>
    public float HeightmapAmount = 1f;
    /// <summary>The Sea Level Adjustment (0 to 1) the heights are encoded for.</summary>
    public float SeaLevel = 0.5f;
    public bool Heightmap = true;
    public bool Biomes = true;
    public bool Locations = true;
    public bool Forest = true;
    public bool Heat = true;
    /// <summary>coldmap.png: where the Deep North is (BetterWorlds' own map; BC10 has none).</summary>
    public bool Cold = true;
    public bool AltBiomes = true;
    public bool Lava = true;
    public bool Moss = true;
    public bool Paint = true;
    /// <summary>The world's maps that nothing samples (spawn, vegetation and terrain maps with their legends, the location exclusion mask) and its baked layer, copied as they are.</summary>
    public bool Sources = true;
    /// <summary>Heights as the game builds terrain: every 64 m zone blends the height formulas of its four corner biomes (HeightmapBuilder). Off: one biome per point.</summary>
    public bool ZoneBlend = true;
    /// <summary>null (auto): as the loaded world. true: BC10's rim drop past World Size (the heights before it are stored, <c>Map Edge Drop-off = true</c>). false: no world edge at all.</summary>
    public bool? EdgeDropoff;
    /// <summary>false: Forestmap Multiply 0 / Add 1 (additive, hand-paintable). true: Multiply 1 / Add 1 (exact everywhere).</summary>
    public bool ForestExact;
    /// <summary>The Heatmap Scale the heat is encoded for (above 0, at most 100).</summary>
    public float HeatScale = 10f;
    public FineHeightsMode FineHeights = FineHeightsMode.Auto;
    /// <summary>BC10's New World preset switch: BetterWorlds imports folders and makes no preset, so it is read and does nothing (a note says so).</summary>
    public bool PresetAsked;

    public WorldExportOptions Clone() => (WorldExportOptions)MemberwiseClone();

    /// <summary>The terrain pass runs: heights, lava, moss or paint.</summary>
    public bool NeedsTerrain => Heightmap || Lava || Moss || Paint;

    /// <summary>The bits heightmap-fine.png carries: 4 or 8, 0 for no such file (no heightmap, fine off, or auto at an amount where a grey step is 1.5 cm or less).</summary>
    public int FineBits => !Heightmap ? 0 : FineHeights switch
    {
        FineHeightsMode.Off => 0,
        FineHeightsMode.Bits4 => 4,
        FineHeightsMode.Bits8 => 8,
        _ => WorldExportMath.AutoFineBits(HeightmapAmount),
    };

    /// <summary>Why these options cannot run (null when they can). <paramref name="sizeLimit"/> is Largest Size.</summary>
    public string? Validate(int sizeLimit)
    {
        int limit = Math.Max(MinSize, Math.Min(MaxSize, sizeLimit));
        if (Size < MinSize || Size > limit)
            return $"the size must be {MinSize} to {limit} pixels{(limit < MaxSize ? " (Largest Size in the config)" : "")} (got {Size})";
        if (!(HeightmapAmount > 0f && HeightmapAmount <= MaxHeightmapAmount))
            return $"the heightmap amount must be above 0 and at most {Inv(MaxHeightmapAmount)} (got {Inv(HeightmapAmount)})";
        if (!(SeaLevel >= 0f && SeaLevel <= 1f))
            return $"the sea level must be 0 to 1 (got {Inv(SeaLevel)})";
        if (!(HeatScale > 0f && HeatScale <= MaxHeatScale))
            return $"the heat scale must be above 0 and at most {Inv(MaxHeatScale)} (got {Inv(HeatScale)})";
        if (!(NeedsTerrain || Biomes || Locations || Forest || Heat || Cold || AltBiomes || Sources))
            return "every map is switched off";
        return null;
    }

    /// <summary>The maps this export writes, by name, in the order of the passes.</summary>
    public List<string> MapNames()
    {
        var maps = new List<string>();
        if (Heightmap) maps.Add("heights");
        if (Biomes) maps.Add("biomes");
        if (Locations) maps.Add("locations");
        if (Forest) maps.Add("forest");
        if (Heat) maps.Add("heat");
        if (Cold) maps.Add("cold");
        if (AltBiomes) maps.Add("alt biomes");
        if (Lava) maps.Add("lava");
        if (Moss) maps.Add("moss");
        if (Paint) maps.Add("paint");
        if (Sources) maps.Add("sources");
        return maps;
    }

    public override string ToString()
    {
        string edge = EdgeDropoff == null ? "as the world" : EdgeDropoff.Value ? "on" : "off";
        return $"{Size} px, amount {Inv(HeightmapAmount)}, sea level {Inv(SeaLevel)}, {string.Join(", ", MapNames())}; "
               + $"{(ZoneBlend ? "zone blend" : "per-point heights")}, edge drop-off {edge}, forest {(ForestExact ? "exact" : "additive")}, heat scale {Inv(HeatScale)}"
               + (FineHeights == FineHeightsMode.Auto ? "" : FineHeights == FineHeightsMode.Off ? ", fine off" : $", fine {(FineHeights == FineHeightsMode.Bits4 ? 4 : 8)} bits");
    }

    internal static string Inv(float v, string format = "0.###") => v.ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>The command line of <c>bw_export</c> (and the <c>bc_export</c> alias): BC10's grammar, word for word. Pure.</summary>
public static class WorldExportOptionsParser
{
    public const string OptionsUsage =
        "[size] [amount=1] [sealevel=0.5] [heatscale=10] [edge=auto|on|off] [forest=additive|exact] [fine=auto|off|4|8] "
        + "[noheight] [nobiomes] [nolocations] [noforest] [noheat] [nocold] [noaltbiomes] [nolava] [nomoss] [nopaint] [nosources] [perpoint]";

    /// <summary>
    /// Reads the options. A number is the size; <c>key=value</c> pairs and switches as in <see cref="OptionsUsage"/>, any case, invariant culture. <paramref name="defaults"/> are the starting values
    /// (the config's defaults); they are not changed. BC10's <c>paint</c>, <c>preset</c> and <c>nopreset</c> are read too (a BetterWorlds export makes no New World preset). False with
    /// <paramref name="error"/> naming the first word that does not read.
    /// </summary>
    public static bool TryParse(string? text, WorldExportOptions defaults, out WorldExportOptions options, out string error)
    {
        options = (defaults ?? new WorldExportOptions()).Clone();
        error = "";
        foreach (string raw in (text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = raw.Trim().ToLowerInvariant();
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int size))
            {
                options.Size = size;
                continue;
            }
            int eq = token.IndexOf('=');
            if (eq > 0)
            {
                string key = token.Substring(0, eq);
                string value = token.Substring(eq + 1);
                bool ok = true;
                switch (key)
                {
                    case "size":
                        ok = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out options.Size);
                        break;
                    case "amount":
                        ok = ReadFloat(value, out options.HeightmapAmount);
                        break;
                    case "sealevel":
                        ok = ReadFloat(value, out options.SeaLevel);
                        break;
                    case "heatscale":
                        ok = ReadFloat(value, out options.HeatScale);
                        break;
                    case "edge":
                        if (value == "auto") options.EdgeDropoff = null;
                        else if (value == "on") options.EdgeDropoff = true;
                        else if (value == "off") options.EdgeDropoff = false;
                        else ok = false;
                        break;
                    case "forest":
                        if (value == "additive") options.ForestExact = false;
                        else if (value == "exact") options.ForestExact = true;
                        else ok = false;
                        break;
                    case "fine":
                        if (value == "auto") options.FineHeights = FineHeightsMode.Auto;
                        else if (value == "off") options.FineHeights = FineHeightsMode.Off;
                        else if (value == "4") options.FineHeights = FineHeightsMode.Bits4;
                        else if (value == "8") options.FineHeights = FineHeightsMode.Bits8;
                        else ok = false;
                        break;
                    default:
                        error = $"unknown option '{raw}'";
                        return false;
                }
                if (!ok)
                {
                    error = $"cannot read '{raw}'";
                    return false;
                }
                continue;
            }
            switch (token)
            {
                case "noheight": case "noheights": case "noheightmap": options.Heightmap = false; break;
                case "nobiomes": case "nobiome": options.Biomes = false; break;
                case "nolocations": case "nolocation": options.Locations = false; break;
                case "noforest": options.Forest = false; break;
                case "noheat": options.Heat = false; break;
                case "nocold": options.Cold = false; break;
                case "noaltbiomes": case "noaltbiome": options.AltBiomes = false; break;
                case "nolava": options.Lava = false; break;
                case "nomoss": options.Moss = false; break;
                case "nosources": options.Sources = false; break;
                case "paint": options.Paint = true; break;
                case "nopaint": options.Paint = false; break;
                case "preset": options.PresetAsked = true; break;
                case "nopreset": options.PresetAsked = false; break;
                case "perpoint": options.ZoneBlend = false; break;
                default:
                    error = $"unknown option '{raw}'";
                    return false;
            }
        }
        return true;
    }

    // Invariant culture only: "0,5" (a decimal comma) does not read, as in BC10.
    private static bool ReadFloat(string text, out float value)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.IsNaN(value) && !float.IsInfinity(value);
}
