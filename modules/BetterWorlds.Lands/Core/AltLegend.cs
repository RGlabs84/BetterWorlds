// Portions derived from Better Continents (ImageMapAltBiome.cs ParseLegend, Legends.cs TryParseAltBiomeColour / StripAltBiomeComment, LGPL-2.1, by Wubarrk): the alt-biome legend grammar.

using System;
using System.Collections.Generic;
using System.Globalization;
using BetterWorlds.Director.Core.AltBiomes;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// <c>altbiomemap.txt</c>: which alt biomes each colour of <c>altbiomemap.png</c> plants (Better Continents' grammar, unchanged, ALTBIOMES.md 2.2). One line per
/// planting instruction, <c>names: colour</c> or <c>names: at x, z</c> (or <c>@ x, z</c>), the first ':' splits. Names are alt biome names or <c>*</c> patterns,
/// joined with <c>+</c>, each optionally forced with a leading <c>!</c>; <c>none</c> is a plain region (no alt biome, no random one either). Colours are
/// <c>RRGGBB</c>, <c>#RRGGBB</c> (alpha optional) or <c>r,g,b</c>. A '#' starts a comment at the start of a line or after whitespace when followed by whitespace, so
/// <c>#2D4613</c> still reads as a colour. Black is reserved for unplanted land; a colour listed twice stacks its names; at most 254 entries (colour lines and point lines
/// together). A bad line is not an error: it is skipped and named in <see cref="Warnings"/> with its number. Pure text, no Unity types, culture independent: every
/// machine that reads the same text builds the same classes. Names are NOT resolved here (the game's alt-biome list is empty on the main menu); the engine does that when
/// the world loads.
/// </summary>
internal sealed class AltLegend
{
    /// <summary>Class indexes are bytes and 0 means unplanted, so a legend has at most this many classes.</summary>
    public const int MaxEntries = 254;

    internal sealed class Entry
    {
        public int R, G, B;
        /// <summary>An "at x, z" line: no pixels, applied to the region under the point.</summary>
        public bool IsPoint;
        public bool IsNone;
        public readonly List<AltEntry> Entries = new();
        public float X, Z;

        public string Hex => R.ToString("X2") + G.ToString("X2") + B.ToString("X2");
        public int Rgb => (R << 16) | (G << 8) | B;
        public string Names => IsNone ? "none" : string.Join(" + ", Entries);
        public string Label => IsPoint ? $"point [{Names}]" : $"#{Hex} [{Names}]";
    }

    /// <summary>Index 0 is reserved ("unplanted"); the real classes are 1..Count-1, in file order (colour lines and point lines alike).</summary>
    public readonly List<Entry> Classes = new() { new Entry { IsNone = true } };

    /// <summary>Everything that was skipped or looked wrong, one line each ("altbiomemap.txt line 12: ...").</summary>
    public readonly List<string> Warnings = new();

    public string Text = "";
    public string Source = "altbiomemap.txt";

    /// <summary>Colour classes (not points).</summary>
    public int ColourCount { get { int n = 0; for (int i = 1; i < Classes.Count; i++) if (!Classes[i].IsPoint) n++; return n; } }
    public int PointCount { get { int n = 0; for (int i = 1; i < Classes.Count; i++) if (Classes[i].IsPoint) n++; return n; } }

    private static AltLegend? defaultLegend;

    /// <summary>The legend that goes with an overlay that has no altbiomemap.txt (<see cref="AltBiomePalette.DefaultLegend"/>, parsed once).</summary>
    public static AltLegend Default => defaultLegend ??= Parse(AltBiomePalette.DefaultLegend, "the default legend");

    public static AltLegend Parse(string? text, string source)
    {
        var legend = new AltLegend { Text = text ?? "", Source = source };
        string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            string line = StripComment(lines[n]).Trim();
            if (line.Length == 0) continue;
            string where = $"{source} line {n + 1}";
            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                legend.Warnings.Add($"{where}: expected '<alt biome>[ + <alt biome>...]: <colour>' or '...: at <x>, <z>', ignoring \"{line}\".");
                continue;
            }
            string namesPart = line.Substring(0, colon).Trim();
            string valuePart = line.Substring(colon + 1).Trim();

            var entries = new List<AltEntry>();
            bool isNone = false;
            foreach (string raw in namesPart.Split('+'))
            {
                string token = raw.Trim();
                if (token.Length == 0) continue;
                bool force = token.StartsWith("!", StringComparison.Ordinal);
                if (force) token = token.Substring(1).Trim();
                if (token.Length == 0) continue;
                if (string.Equals(token, "none", StringComparison.OrdinalIgnoreCase)) isNone = true;
                else entries.Add(new AltEntry(token, force));
            }
            if (isNone && entries.Count > 0)
            {
                legend.Warnings.Add($"{where}: 'none' cannot be combined with alt biome names, ignoring 'none'.");
                isNone = false;
            }
            if (!isNone && entries.Count == 0)
            {
                legend.Warnings.Add($"{where}: no alt biome names before ':', ignoring the line.");
                continue;
            }

            if (TryParsePoint(valuePart, out float px, out float pz))
            {
                if (legend.Classes.Count > MaxEntries)
                {
                    legend.Warnings.Add($"{where}: more than {MaxEntries} legend entries, ignoring the rest.");
                    break;
                }
                var point = new Entry { IsPoint = true, IsNone = isNone, X = px, Z = pz };
                point.Entries.AddRange(entries);
                legend.Classes.Add(point);
                continue;
            }
            if (!TryParseColour(valuePart, out int r, out int g, out int b, out _))
            {
                legend.Warnings.Add($"{where}: cannot read '{valuePart}' as a colour (RRGGBB, #RRGGBB or r,g,b) or as 'at <x>, <z>', ignoring the line.");
                continue;
            }
            if (r == 0 && g == 0 && b == 0)
            {
                legend.Warnings.Add($"{where}: black (000000) is reserved for unplanted land, ignoring the line.");
                continue;
            }
            Entry? existing = null;
            for (int i = 1; i < legend.Classes.Count; i++)
            {
                Entry c = legend.Classes[i];
                if (!c.IsPoint && c.R == r && c.G == g && c.B == b) { existing = c; break; }
            }
            if (existing != null)
            {
                // Repeating a colour stacks: it is the same as joining the names with "+".
                if (existing.IsNone != isNone)
                {
                    legend.Warnings.Add($"{where}: #{existing.Hex} is both 'none' and a list of alt biomes; keeping the alt biomes.");
                    existing.IsNone = false;
                }
                foreach (AltEntry e in entries)
                {
                    bool have = false;
                    foreach (AltEntry x in existing.Entries)
                        if (string.Equals(x.Pattern, e.Pattern, StringComparison.OrdinalIgnoreCase) && x.Force == e.Force) { have = true; break; }
                    if (!have) existing.Entries.Add(e);
                }
                continue;
            }
            if (legend.Classes.Count > MaxEntries)
            {
                legend.Warnings.Add($"{where}: more than {MaxEntries} legend entries, ignoring the rest.");
                break;
            }
            var cls = new Entry { R = r, G = g, B = b, IsNone = isNone };
            cls.Entries.AddRange(entries);
            for (int i = 1; i < legend.Classes.Count; i++)
            {
                Entry other = legend.Classes[i];
                if (other.IsPoint) continue;
                if (DistSq(other, cls) <= 4 * AltBiomePalette.Tolerance * AltBiomePalette.Tolerance)
                    legend.Warnings.Add($"{where}: #{cls.Hex} is within {2 * AltBiomePalette.Tolerance} RGB units of #{other.Hex}; pixels between them may be assigned to either.");
            }
            legend.Classes.Add(cls);
        }
        return legend;
    }

    private static int DistSq(Entry a, Entry b) => (a.R - b.R) * (a.R - b.R) + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B);

    /// <summary>"at x, z" or "@ x, z" (world metres).</summary>
    private static bool TryParsePoint(string value, out float x, out float z)
    {
        x = z = 0f;
        string rest;
        if (value.StartsWith("@", StringComparison.Ordinal)) rest = value.Substring(1);
        else if (value.StartsWith("at ", StringComparison.OrdinalIgnoreCase)) rest = value.Substring(3);
        else return false;
        string[] parts = rest.Split(',');
        return parts.Length == 2
               && float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x)
               && float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out z)
               && !float.IsNaN(x) && !float.IsInfinity(x) && !float.IsNaN(z) && !float.IsInfinity(z);
    }

    /// <summary>RRGGBB or RRGGBBAA with an optional '#', or 3 or 4 numbers 0..255 (a fourth is alpha). Invariant culture.</summary>
    internal static bool TryParseColour(string value, out int r, out int g, out int b, out int a)
    {
        r = g = b = 0; a = 255;
        value = (value ?? "").Trim();
        string[] parts = value.Split(',');
        if (parts.Length >= 3)
        {
            if (parts.Length > 4) return false;
            var v = new byte[4] { 0, 0, 0, 255 };
            for (int i = 0; i < parts.Length; i++)
                if (!byte.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i])) return false;
            r = v[0]; g = v[1]; b = v[2]; a = v[3];
            return true;
        }
        if (value.StartsWith("#", StringComparison.Ordinal)) value = value.Substring(1);
        if (value.Length != 6 && value.Length != 8) return false;
        if (!uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex)) return false;
        if (value.Length == 6)
        {
            r = (int)((hex >> 16) & 255); g = (int)((hex >> 8) & 255); b = (int)(hex & 255);
        }
        else
        {
            r = (int)((hex >> 24) & 255); g = (int)((hex >> 16) & 255); b = (int)((hex >> 8) & 255); a = (int)(hex & 255);
        }
        return true;
    }

    /// <summary>
    /// A legend line without its comment. "#" starts a comment at the start of a line, or after whitespace when followed by whitespace, so that "#2D4613" can still be
    /// written as a colour after the ':'.
    /// </summary>
    internal static string StripComment(string line)
    {
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("#", StringComparison.Ordinal)) return "";
        for (int i = 1; i < line.Length; i++)
        {
            if (line[i] == '#' && char.IsWhiteSpace(line[i - 1]) && (i + 1 == line.Length || char.IsWhiteSpace(line[i + 1])))
                return line.Substring(0, i);
        }
        return line;
    }
}
