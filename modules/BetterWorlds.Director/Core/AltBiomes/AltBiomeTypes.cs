// Portions derived from Better Continents (BetterContinents.AltBiomeSettings.cs and ImageMapAltBiome.cs, LGPL-2.1, by Wubarrk): the alt-biome planting types and the per-alt-biome overrides.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>How a world's alt biomes are decided (altbiomes.json <c>Mode</c>).</summary>
public enum AltBiomeMode : byte
{
    /// <summary>The game's random placement on unplanted land (tuned by the other options), plus every planted region.</summary>
    Random = 0,
    /// <summary>Only planted regions get alt biomes; the game's random placement is skipped.</summary>
    PlantedOnly = 1,
    /// <summary>No alt biomes anywhere, planted regions included (the grid and its regions still exist).</summary>
    Off = 2,
}

/// <summary>What a built grid needs before it is current again (see <c>AltBiomeEngine.Staleness</c>).</summary>
public enum AltBiomeStale
{
    /// <summary>The grid was built with the planting that is published now.</summary>
    None = 0,
    /// <summary>Only altbiomes.json changed: the regions stand, the alt biomes are assigned again in place (milliseconds, no flood fill).</summary>
    Assignment = 1,
    /// <summary>The alt layer (map or legend) changed, or the engine switched on or off: the regions must be built again (<c>GenerateSectors</c>).</summary>
    Sectors = 2,
}

/// <summary>
/// One thing a legend line plants: an alt biome name or a <c>*</c> wildcard pattern over names, optionally forced (<c>!Name</c>). Names are resolved against
/// the game's <c>AltBiomeList.m_altBiomes</c> when a world LOADS, never when the files are read (that list is empty on the main menu).
/// </summary>
public readonly struct AltEntry
{
    public readonly string Pattern;
    public readonly bool Force;

    public AltEntry(string pattern, bool force)
    {
        Pattern = pattern ?? "";
        Force = force;
    }

    public override string ToString() => (Force ? "!" : "") + Pattern;
}

/// <summary>
/// One planting instruction: every legend line with the same colour, or one "at x, z" point-plant line. <see cref="Key"/> is the index in
/// <see cref="IAltBiomeSource.Classes"/> (1..255; 0 is "unplanted" and never a class).
/// </summary>
public sealed class AltClass
{
    public int Key;
    /// <summary><c>none</c>: a plain region, with no alt biome and no random one either.</summary>
    public bool IsNone;
    /// <summary>An "at x, z" point plant: it has no pixels and is applied to the region under the point.</summary>
    public bool IsPoint;
    /// <summary>For logs: <c>#2D4613 [Dark Meadows]</c> or <c>point [Troll Black Forest]</c>.</summary>
    public string Label = "";
    public IReadOnlyList<AltEntry> Entries = Array.Empty<AltEntry>();

    public AltClass()
    {
    }

    public AltClass(int key, bool isNone, bool isPoint, string label, IReadOnlyList<AltEntry> entries)
    {
        Key = key;
        IsNone = isNone;
        IsPoint = isPoint;
        Label = label ?? "";
        Entries = entries ?? Array.Empty<AltEntry>();
    }

    /// <summary>The names the class plants, joined with " + " (<c>none</c> for a plain region).</summary>
    public string Names => IsNone ? "none" : string.Join(" + ", Entries);

    public override string ToString() => Label.Length > 0 ? Label : Names;
}

/// <summary>An "at x, z" point plant (world metres): <see cref="Key"/> is the <see cref="AltClass"/> it plants.</summary>
public readonly struct AltPoint
{
    public readonly float X, Z;
    public readonly int Key;

    public AltPoint(float x, float z, int key)
    {
        X = x;
        Z = z;
        Key = key;
    }
}

/// <summary>
/// Per alt biome overrides of the game's RANDOM placement, keyed by <c>AltBiome.m_name</c> or a <c>*</c> pattern over names. A null field keeps the game's value
/// (after the multipliers). Planted regions bypass all of this. (Better Continents' <c>AltBiomeOverride</c>.)
/// </summary>
public sealed class AltOverride
{
    public bool? Enabled, IgnoreBounds;
    public float? Chance, MinDist, MinHeight, MaxHeight;
    public int? Min, Max, MinEdge, MaxEdge;

    /// <summary>The field names of the text syntax and of altbiomes.json (lower case).</summary>
    public static readonly string[] FieldNames =
        { "enabled", "chance", "min", "max", "mindist", "minedge", "maxedge", "minheight", "maxheight", "ignorebounds" };

    public bool IsEmpty => Enabled == null && Chance == null && Min == null && Max == null && MinDist == null && MinEdge == null && MaxEdge == null
                           && MinHeight == null && MaxHeight == null && IgnoreBounds == null;

    public AltOverride Clone() => (AltOverride)MemberwiseClone();

    /// <summary>Fills every field this entry leaves unset from a lower-precedence entry.</summary>
    public void FillFrom(AltOverride? lower)
    {
        if (lower == null) return;
        Enabled ??= lower.Enabled;
        Chance ??= lower.Chance;
        Min ??= lower.Min;
        Max ??= lower.Max;
        MinDist ??= lower.MinDist;
        MinEdge ??= lower.MinEdge;
        MaxEdge ??= lower.MaxEdge;
        MinHeight ??= lower.MinHeight;
        MaxHeight ??= lower.MaxHeight;
        IgnoreBounds ??= lower.IgnoreBounds;
    }

    /// <summary>Sets one field from text (<c>default</c> or an empty value clears it); numbers are clamped to the same limits Better Continents used.</summary>
    public bool TrySet(string field, string value, out string error)
    {
        error = "";
        value = (value ?? "").Trim();
        bool clear = value == "" || value.Equals("default", StringComparison.OrdinalIgnoreCase);
        switch ((field ?? "").Trim().ToLowerInvariant())
        {
            case "enabled": return SetBool(ref Enabled, value, clear, out error);
            case "chance": return SetFloat(ref Chance, value, clear, 0f, 1f, out error);
            case "min": return SetInt(ref Min, value, clear, 0, 10000, out error);
            case "max": return SetInt(ref Max, value, clear, 0, 10000, out error);
            case "mindist": return SetFloat(ref MinDist, value, clear, 0f, 1000000f, out error);
            case "minedge": return SetInt(ref MinEdge, value, clear, 0, 100000000, out error);
            case "maxedge": return SetInt(ref MaxEdge, value, clear, 0, 100000000, out error);
            case "minheight": return SetFloat(ref MinHeight, value, clear, -100000f, 100000f, out error);
            case "maxheight": return SetFloat(ref MaxHeight, value, clear, -100000f, 100000f, out error);
            case "ignorebounds": return SetBool(ref IgnoreBounds, value, clear, out error);
            default:
                error = $"unknown field '{field}' (valid: {string.Join(", ", FieldNames)})";
                return false;
        }
    }

    private static bool SetBool(ref bool? target, string value, bool clear, out string error)
    {
        error = "";
        if (clear) { target = null; return true; }
        if (bool.TryParse(value, out bool b)) { target = b; return true; }
        if (value == "1" || value == "0") { target = value == "1"; return true; }
        error = $"'{value}' is not true/false";
        return false;
    }

    private static bool SetFloat(ref float? target, string value, bool clear, float min, float max, out string error)
    {
        error = "";
        if (clear) { target = null; return true; }
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) || float.IsNaN(f) || float.IsInfinity(f))
        {
            error = $"'{value}' is not a number";
            return false;
        }
        target = Math.Min(max, Math.Max(min, f));
        return true;
    }

    private static bool SetInt(ref int? target, string value, bool clear, int min, int max, out string error)
    {
        error = "";
        if (clear) { target = null; return true; }
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
        {
            error = $"'{value}' is not a whole number";
            return false;
        }
        target = Math.Min(max, Math.Max(min, i));
        return true;
    }

    private static string Inv(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The text syntax: <c>chance=0.5, min=2</c> (set fields only, fixed order).</summary>
    public override string ToString()
    {
        var parts = new List<string>();
        if (Enabled != null) parts.Add("enabled=" + (Enabled.Value ? "true" : "false"));
        if (Chance != null) parts.Add("chance=" + Inv(Chance.Value));
        if (Min != null) parts.Add("min=" + Min.Value.ToString(CultureInfo.InvariantCulture));
        if (Max != null) parts.Add("max=" + Max.Value.ToString(CultureInfo.InvariantCulture));
        if (MinDist != null) parts.Add("mindist=" + Inv(MinDist.Value));
        if (MinEdge != null) parts.Add("minedge=" + MinEdge.Value.ToString(CultureInfo.InvariantCulture));
        if (MaxEdge != null) parts.Add("maxedge=" + MaxEdge.Value.ToString(CultureInfo.InvariantCulture));
        if (MinHeight != null) parts.Add("minheight=" + Inv(MinHeight.Value));
        if (MaxHeight != null) parts.Add("maxheight=" + Inv(MaxHeight.Value));
        if (IgnoreBounds != null) parts.Add("ignorebounds=" + (IgnoreBounds.Value ? "true" : "false"));
        return string.Join(", ", parts);
    }
}

/// <summary>
/// The planting layer of a world, immutable once built (safe on any thread): which cell of the alt-biome grid is planted with which class. Lands builds it from
/// <c>biomemap.png</c>'s alt colours (a) and <c>altbiomemap.png</c> + <c>altbiomemap.txt</c> (b) and hands it to <c>AltBiomeEngine.Publish</c>.
/// </summary>
public interface IAltBiomeSource
{
    /// <summary>False: no region is split (point plants still apply).</summary>
    bool HasPaintedCells { get; }

    /// <summary>The class key at a world position: nearest pixel, 0 = unplanted. Called on worker threads: no allocation, no Unity objects.</summary>
    int KeyAt(float wx, float wz);

    /// <summary>Index = key; [0] is unused. At most 255 entries.</summary>
    IReadOnlyList<AltClass> Classes { get; }

    IReadOnlyList<AltPoint> Points { get; }

    /// <summary>One line for logs and the Utilities tab.</summary>
    string Describe();

    /// <summary>Hex digest over the decoded classes and the class table (not the PNG bytes).</summary>
    string ContentHash { get; }
}
