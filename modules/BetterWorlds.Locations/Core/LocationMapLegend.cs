// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Globalization;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Locations.Core;

/// <summary>One line of a location map's legend: a location's name and the colour that stands for it.</summary>
public sealed class LegendEntry
{
    public string Name { get; }
    public byte R { get; }
    public byte G { get; }
    public byte B { get; }
    /// <summary>The colour as <c>R &lt;&lt; 16 | G &lt;&lt; 8 | B</c>.</summary>
    public int Rgb => R << 16 | G << 8 | B;

    internal LegendEntry(string name, byte r, byte g, byte b)
    {
        Name = name;
        R = r;
        G = g;
        B = b;
    }

    public override string ToString() => $"{Name}: {R},{G},{B}";
}

/// <summary>
/// The legend of a location map (<c>locationmap.txt</c>), read exactly as Better Continents 0.10 reads it, frozen since 0.9.4 (its golden test <c>legend-fuzz.tsv</c> holds 200 cases):
/// <list type="number">
/// <item>The file's lines are joined with '|' (so a '|' inside a line splits too); each entry is trimmed.</item>
/// <item>Blank, or starting with '#' after trimming whitespace, U+FEFF and U+200B, is skipped silently.</item>
/// <item>The name is everything before the LAST ':', trimmed (so Expand World Data's <c>Name:Alias</c> survives); the colour is after it. No ':' (or a leading ':') gives an empty name: error, entry skipped.</item>
/// <item>The colour is one token of hex RGB, RGBA, RRGGBB or RRGGBBAA with an optional '#', or 3 to 4 comma-separated bytes 0 to 255 (invariant culture). Anything else: error, that entry skipped, not the whole legend.</item>
/// <item>A name listed twice: warning, the last colour wins, the position of the first stays.</item>
/// </list>
/// Pure: no Unity.
/// </summary>
public sealed class LocationLegend
{
    private readonly List<LegendEntry> entries = new List<LegendEntry>();

    public IReadOnlyList<LegendEntry> Entries => entries;

    /// <summary>The lines the reading has for the log (errors for skipped entries, warnings for repeated names).</summary>
    public List<MapNote> Notes { get; } = new List<MapNote>();

    /// <summary>True when this is the built-in table (no legend file).</summary>
    public bool IsDefault { get; private set; }

    /// <summary>Reads a legend file's text. A leading byte order mark is dropped (a text reader does that for a file).</summary>
    public static LocationLegend ParseText(string? text)
    {
        if (text == null) text = "";
        if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
        // (File.ReadAllLines splits at \r\n, \n and \r)
        string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
        // ReadAllLines gives no empty last line for a text that ends with a line break; an empty entry is skipped either way.
        return ParseJoined(string.Join("|", lines));
    }

    /// <summary>Reads a legend whose lines are already joined with '|' (the built-in table, a test).</summary>
    public static LocationLegend ParseJoined(string joined)
    {
        var legend = new LocationLegend();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string entry in joined.Split('|'))
        {
            if (IsBlankOrComment(entry)) continue;
            string line = entry.Trim();
            int colon = line.LastIndexOf(':');
            string name = colon > 0 ? line.Substring(0, colon).Trim() : "";
            string colour = colon > 0 ? line.Substring(colon + 1).Trim() : "";
            if (name == "")
            {
                legend.Notes.Add(new MapNote(MapNoteLevel.Error, $"Location colors: \"{line}\" is not \"name: colour\" (start a note with #), skipped."));
                continue;
            }
            if (!TryParseColor(colour, out byte r, out byte g, out byte b))
            {
                legend.Notes.Add(new MapNote(MapNoteLevel.Error, $"Location colors: invalid colour {colour} for {name} (a hex colour like FF0000, or r,g,b), skipped."));
                continue;
            }
            var e = new LegendEntry(name, r, g, b);
            if (index.TryGetValue(name, out int at))
            {
                legend.Notes.Add(new MapNote(MapNoteLevel.Warning, $"Location colors: {name} is listed more than once; its last colour is used."));
                legend.entries[at] = e;
            }
            else
            {
                index[name] = legend.entries.Count;
                legend.entries.Add(e);
            }
        }
        return legend;
    }

    /// <summary>The built-in table of the game's own locations and their colours, used when there is no locationmap.txt (written to no file).</summary>
    public static LocationLegend Default()
    {
        LocationLegend d = ParseJoined(DefaultColors);
        d.IsDefault = true;
        return d;
    }

    /// <summary>A line to skip: blank, or a comment. Ordinal, not culture: a line starting with an invisible character reads the same on every runtime.</summary>
    public static bool IsBlankOrComment(string line)
    {
        line = line.Trim().TrimStart('\uFEFF', '\u200B').Trim();
        return line.Length == 0 || line[0] == '#';
    }

    /// <summary>
    /// Better Continents' strict colour: false for anything that is not a hex colour (ImageSharp's <c>Color.TryParseHex</c>: RGB, RGBA, RRGGBB or RRGGBBAA, an optional '#') or at least three comma-separated
    /// numbers from 0 to 255 (a fourth is alpha, which a pin does not use).
    /// </summary>
    public static bool TryParseColor(string color, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        color = color.Trim();
        string[] split = color.Split(',');
        if (split.Length == 1)
        {
            if (!TryParseHex(color, out uint packed)) return false;
            r = (byte)(packed >> 24);
            g = (byte)(packed >> 16);
            b = (byte)(packed >> 8);
            return true;
        }
        if (split.Length < 3) return false;
        var parts = new byte[] { 0, 0, 0, 255 };
        for (int i = 0; i < Math.Min(split.Length, 4); i++)
            if (!byte.TryParse(split[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parts[i]))
                return false;
        r = parts[0];
        g = parts[1];
        b = parts[2];
        return true;
    }

    // ImageSharp 2.1's Color.TryParseHex: a blank string is not a colour; one '#' is dropped; 8 digits are RRGGBBAA, 6 are RRGGBB (alpha FF), 3 or 4 digits are doubled; the digits are read as a hex number with
    // uint.TryParse (so its quirks, such as leading and trailing white space, are the runtime's, as they were for Better Continents).
    internal static bool TryParseHex(string hex, out uint packed)
    {
        packed = 0;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string? h = ToRgbaHex(hex);
        return h != null && uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out packed);
    }

    private static string? ToRgbaHex(string hex)
    {
        if (hex[0] == '#') hex = hex.Substring(1);
        if (hex.Length == 8) return hex;
        if (hex.Length == 6) return hex + "FF";
        if (hex.Length < 3 || hex.Length > 4) return null;
        char r = hex[0], g = hex[1], b = hex[2], a = hex.Length == 3 ? 'F' : hex[3];
        return new string(new[] { r, r, g, g, b, b, a, a });
    }

    /// <summary>Better Continents' default legend (its <c>ImageMapLocation.DefaultColors</c>): the game's locations and a colour for each.</summary>
    public const string DefaultColors = "StartTemple: 255,0,0|Eikthyrnir: 255,153,0|GDKing: 0,255,0|GoblinKing: 255,255,0|Bonemass: 0,255,255|Dragonqueen: 74,134,232|Vendor_BlackForest: 0,0,255|AbandonedLogCabin02: 230,184,175|AbandonedLogCabin03: 230,184,175|AbandonedLogCabin04: 230,184,175|TrollCave02: 201,218,248|Crypt2: 255,242,204|Crypt3: 255,242,204|Crypt4: 255,242,204|SunkenCrypt4: 69,129,142|Dolmen03: 255,229,153|Dolmen01: 255,229,153|Dolmen02: 255,229,153|Ruin3: 221,126,107|StoneTower1: 204,65,37|StoneTower3: 204,65,37|MountainGrave01: 106,168,79|Grave1: 127,96,96|InfestedTree01: 182,215,168|WoodHouse1: 109,158,235|WoodHouse10: 109,158,235|WoodHouse11: 109,158,235|WoodHouse12: 109,158,235|WoodHouse13: 109,158,235|WoodHouse2: 109,158,235|WoodHouse3: 109,158,235|WoodHouse4: 109,158,235|WoodHouse5: 109,158,235|WoodHouse6: 109,158,235|WoodHouse7: 109,158,235|WoodHouse8: 109,158,235|WoodHouse9: 109,158,235|StoneHouse3: 118,165,175|StoneHouse4: 118,165,175|Meteorite: 147,196,125|StoneTowerRuins04: 166,28,0|StoneTowerRuins05: 166,28,0|SwampRuin1: 19,79,92|SwampRuin2: 19,79,92|Ruin1: 39,78,19|Ruin2: 39,78,19|DrakeLorestone: 133,32,12|Runestone_Boars: 91,15,0|Runestone_Draugr: 79,204,204|Runestone_Greydwarfs: 234,153,153|Runestone_Meadows: 224,102,102|Runestone_Mountains: 204,0,0|Runestone_Plains: 153,0,0|Runestone_Swamps: 102,0,0|ShipSetting01: 208,224,227|ShipWreck01: 252,229,205|ShipWreck02: 252,229,205|ShipWreck03: 252,229,205|ShipWreck04: 252,229,205|GoblinCamp2: 191,144,0|DrakeNest01: 255,217,102|FireHole: 241,194,50|Greydwarf_camp1: 217,228,211|StoneCircle: 162,196,201|StoneHenge1: 249,203,156|StoneHenge2: 249,203,156|StoneHenge3: 249,203,156|StoneHenge4: 249,203,156|StoneHenge5: 249,203,156|StoneHenge6: 249,203,156|StoneTowerRuins03: 246,178,107|StoneTowerRuins07: 246,178,107|StoneTowerRuins08: 246,178,107|StoneTowerRuins09: 246,178,107|StoneTowerRuins10: 246,178,107|SwampHut5: 230,145,56|SwampHut1: 230,145,56|SwampHut2: 230,145,56|SwampHut3: 230,145,56|SwampHut4: 230,145,56|Waymarker01: 164,195,244|Waymarker02: 164,195,244|MountainWell1: 56,118,29|SwampWell1: 12,52,61|WoodFarm1: 180,95,6|WoodVillage1: 120,63,4|Mistlands_DvergrBossEntrance1: 153,0,255|Hildir_camp: 255,105,180";
}
