// Derived from Better Continents 10 (LGPL-2.1): Legends.cs (the lenient colours and the legend rules), ImageMapColor.ParseColors (paint and terrain legends), ImageMapTerrain (its ground names and
// default legend), ImageMapSpawn (the spawn and vegetation legends and SpawnEntry).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>A colour of a Better Continents legend or picture: 8-bit R, G, B, A (ImageSharp's <c>Rgba32</c>, which Better Continents compares with all four).</summary>
public readonly struct BcRgba : IEquatable<BcRgba>
{
    public readonly byte R, G, B, A;

    public BcRgba(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    /// <summary>R in the top byte, A in the bottom one.</summary>
    public uint Packed => (uint)R << 24 | (uint)G << 16 | (uint)B << 8 | A;

    public static readonly BcRgba White = new BcRgba(255, 255, 255, 255);
    public static readonly BcRgba OpaqueBlack = new BcRgba(0, 0, 0, 255);
    /// <summary>What Better Continents' lenient reading gives a colour it cannot read (with a warning).</summary>
    public static readonly BcRgba TransparentBlack = new BcRgba(0, 0, 0, 0);

    public bool Equals(BcRgba o) => Packed == o.Packed;
    public override bool Equals(object? obj) => obj is BcRgba o && Equals(o);
    public override int GetHashCode() => (int)Packed;
    public static bool operator ==(BcRgba a, BcRgba b) => a.Packed == b.Packed;
    public static bool operator !=(BcRgba a, BcRgba b) => a.Packed != b.Packed;
    public override string ToString() => $"{R},{G},{B},{A}";
}

/// <summary>What a paint or terrain legend entry turns an image colour into.</summary>
public enum BcTargetKind
{
    /// <summary>A colour (the paint map's mask colour, or a terrain entry written as a colour).</summary>
    Colour,
    /// <summary>A ground of the terrain map by name (meadows ... ocean): its paint colour is <see cref="BcColourEntry.Target"/>.</summary>
    Ground,
    /// <summary>The terrain map's "Default": no override, the game's own ground.</summary>
    Default,
}

/// <summary>One entry of a paint or terrain legend: <c>target: image colour</c>.</summary>
public sealed class BcColourEntry
{
    /// <summary>The picture's colour this entry is about.</summary>
    public BcRgba Image { get; internal set; }
    public BcTargetKind Kind { get; internal set; }
    /// <summary>The colour it gives (for <see cref="BcTargetKind.Default"/> nothing: transparent black).</summary>
    public BcRgba Target { get; internal set; }
    /// <summary>The target as written, trimmed (a ground name, a colour, or an Expand World Data biome name, see <see cref="MaybeEwdName"/>).</summary>
    public string TargetText { get; internal set; } = "";
    /// <summary>The lower-case ground name of a <see cref="BcTargetKind.Ground"/> or <see cref="BcTargetKind.Default"/> entry, else "".</summary>
    public string Ground { get; internal set; } = "";
    /// <summary>
    /// A terrain target that is no ground name, no hex colour and no list of numbers: Better Continents reads it as an unreadable colour (transparent black, with a warning), and a world made by its 0.10 or
    /// later first asks Expand World Data whether it is a biome's name (its ground colour then). The consumer decides; <see cref="Target"/> holds Better Continents' plain reading.
    /// </summary>
    public bool MaybeEwdName { get; internal set; }

    public override string ToString() => $"{TargetText} ({Kind} {Target}) <- {Image}";
}

/// <summary>A paint or terrain legend as Better Continents reads it (see <see cref="BcLegends"/>).</summary>
public sealed class BcColourLegend
{
    internal readonly List<BcColourEntry> entries = new List<BcColourEntry>();
    private readonly Dictionary<uint, BcColourEntry> byImage = new Dictionary<uint, BcColourEntry>();

    /// <summary>The entries kept, in the legend's order, one per image colour (the first entry for a colour wins).</summary>
    public IReadOnlyList<BcColourEntry> Entries => entries;
    /// <summary>"Cannot parse color ..." lines (each such colour reads as transparent black, as in Better Continents).</summary>
    public List<string> Warnings { get; } = new List<string>();
    /// <summary>A number in the legend is not a byte: Better Continents loses the whole legend (it logs the file), so there is no entry. Null when the legend read.</summary>
    public string? Broken { get; internal set; }
    /// <summary>The built-in legend was used (a terrain map without a legend, or with an empty one).</summary>
    public bool IsDefault { get; internal set; }

    internal void Add(BcColourEntry e)
    {
        if (byImage.ContainsKey(e.Image.Packed)) return;          // the first entry for an image colour wins
        byImage[e.Image.Packed] = e;
        entries.Add(e);
    }

    internal void Clear()
    {
        entries.Clear();
        byImage.Clear();
    }

    /// <summary>The entry for a picture colour, or null (a colour the legend does not list: the paint and terrain maps both use such a pixel's own colour, as Better Continents' ImageMapColor.Resolve does).</summary>
    public BcColourEntry? Find(BcRgba image) => byImage.TryGetValue(image.Packed, out BcColourEntry e) ? e : null;
}

/// <summary>What a spawn or vegetation legend token does.</summary>
public enum BcSpawnOp
{
    /// <summary><c>+Name</c>: in every biome here.</summary>
    Enable,
    /// <summary><c>-Name</c>: not here.</summary>
    Disable,
    /// <summary>A bare <c>Name</c>: kept out of this entry's <c>none</c>.</summary>
    Exclude,
}

/// <summary>One comma-separated token of a spawn or vegetation legend entry, other than <c>none</c>: the operation and the name as written (a '*' makes it a pattern, matched when the names are resolved).</summary>
public readonly struct BcSpawnToken
{
    public readonly BcSpawnOp Op;
    public readonly string Pattern;

    public BcSpawnToken(BcSpawnOp op, string pattern)
    {
        Op = op;
        Pattern = pattern;
    }

    public bool IsWildcard => Pattern.IndexOf('*') >= 0;
    public override string ToString() => (Op == BcSpawnOp.Enable ? "+" : Op == BcSpawnOp.Disable ? "-" : "") + Pattern;
}

/// <summary>
/// One entry of a spawn or vegetation legend (Better Continents' <c>SpawnEntry</c>): its text, split into tokens at once (pure), and the prefab names it enables, disables and exempts once
/// <see cref="Resolve"/> has matched its names and patterns against the game's prefabs (main thread, after <c>ZNetScene</c>). Until then every name is taken as written.
/// </summary>
public sealed class BcSpawnEntry
{
    /// <summary>The entry's text after the ':' (trimmed), as Better Continents keeps it.</summary>
    public string Data { get; }
    /// <summary>The entry says <c>none</c>: everything it does not list is off here.</summary>
    public bool Reset { get; }
    public IReadOnlyList<BcSpawnToken> Tokens { get; }

    private HashSet<string> enabled = new HashSet<string>(StringComparer.Ordinal);
    private HashSet<string> disabled = new HashSet<string>(StringComparer.Ordinal);
    private HashSet<string> excluded = new HashSet<string>(StringComparer.Ordinal);

    public BcSpawnEntry(string data)
    {
        Data = data ?? "";
        var tokens = new List<BcSpawnToken>();
        bool reset = false;
        foreach (string raw in Data.Split(','))
        {
            string part = raw.Trim();
            if (part == "none")
            {
                reset = true;
                continue;
            }
            // Better Continents strips a '-' and then a '+' ("-+Boar" enables).
            BcSpawnOp op = BcSpawnOp.Exclude;
            string name = part;
            if (name.StartsWith("-", StringComparison.Ordinal))
            {
                op = BcSpawnOp.Disable;
                name = name.Substring(1);
            }
            if (name.StartsWith("+", StringComparison.Ordinal))
            {
                op = BcSpawnOp.Enable;
                name = name.Substring(1);
            }
            tokens.Add(new BcSpawnToken(op, name));
        }
        Reset = reset;
        Tokens = tokens;
        Resolve(null, null);
    }

    public IReadOnlyCollection<string> Enabled => enabled;
    public IReadOnlyCollection<string> Disabled => disabled;
    public IReadOnlyCollection<string> Excluded => excluded;

    /// <summary><c>+Name</c> here (a spawner or plant of every biome in this area).</summary>
    public bool HasEnabled(string name) => name != null && enabled.Contains(name);

    /// <summary><c>-Name</c> here, or <c>none</c> without the name listed bare or with '+'.</summary>
    public bool HasDisabled(string name) => name != null && (disabled.Contains(name) || (Reset && !excluded.Contains(name) && !enabled.Contains(name)));

    /// <summary>
    /// Matches the tokens against the game's prefab names, Better Continents' way: a pattern with '*' takes every prefab name it matches (<see cref="BcLegends.MatchesWildcard"/>; none matched: the
    /// pattern itself); a plain name is taken as written when <paramref name="exact"/> knows it, else the first prefab name equal to it in any case, else as written. A later token wins over an earlier one
    /// for the same name. <paramref name="prefabNames"/> in the game's order (<c>ZNetScene.m_namedPrefabs</c>); both null: every name as written. Never throws.
    /// </summary>
    public void Resolve(Func<string, bool>? exact, IReadOnlyList<string>? prefabNames)
    {
        var en = new HashSet<string>(StringComparer.Ordinal);
        var dis = new HashSet<string>(StringComparer.Ordinal);
        var ex = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (BcSpawnToken t in Tokens)
        {
            names.Clear();
            try { BcLegends.Expand(t.Pattern, exact, prefabNames, names); }
            catch { names.Clear(); names.Add(t.Pattern); }
            foreach (string n in names)
            {
                en.Remove(n);
                dis.Remove(n);
                ex.Remove(n);
                (t.Op == BcSpawnOp.Enable ? en : t.Op == BcSpawnOp.Disable ? dis : ex).Add(n);
            }
        }
        enabled = en;
        disabled = dis;
        excluded = ex;
    }

    public override string ToString() => Data;
}

/// <summary>A spawn or vegetation legend as Better Continents reads it (see <see cref="BcLegends"/>): white is always entry 0, "none".</summary>
public sealed class BcSpawnLegend
{
    internal readonly List<BcRgba> colours = new List<BcRgba>();
    internal readonly List<BcSpawnEntry> entries = new List<BcSpawnEntry>();
    private Dictionary<uint, byte>? lookup;

    /// <summary>The legend's colours, entry 0 white.</summary>
    public IReadOnlyList<BcRgba> Colours => colours;
    /// <summary>The legend's entries, entry 0 "none".</summary>
    public IReadOnlyList<BcSpawnEntry> Entries => entries;
    /// <summary>"Cannot parse color ..." lines (the colour reads as transparent black, the entry is kept).</summary>
    public List<string> Warnings { get; } = new List<string>();
    /// <summary>The 1-based line a broken number stopped the reading at (Better Continents keeps the entries before it and logs the file), or 0.</summary>
    public int StoppedAtLine { get; internal set; }
    public string? StopReason { get; internal set; }

    internal BcSpawnLegend()
    {
        colours.Add(BcRgba.White);
        entries.Add(new BcSpawnEntry("none"));
    }

    /// <summary>
    /// The index a picture's pixel gets (Better Continents' <c>LoadTextureToMap</c>): opaque black and a colour the legend does not list are 255, nothing; any other colour the index of the LAST entry
    /// with that colour (a later line overrides an earlier one, even white's entry 0), as a byte.
    /// </summary>
    public byte IndexOf(BcRgba pixel)
    {
        if (pixel == BcRgba.OpaqueBlack) return 255;
        Dictionary<uint, byte>? map = lookup;
        if (map == null)
        {
            map = new Dictionary<uint, byte>();
            for (int i = 0; i < colours.Count; i++) map[colours[i].Packed] = (byte)i;
            lookup = map;
        }
        return map.TryGetValue(pixel.Packed, out byte index) ? index : (byte)255;
    }

    /// <summary>Whether <see cref="IndexOf"/> knows the colour (opaque black is "nothing", not unknown).</summary>
    public bool Lists(BcRgba pixel)
    {
        if (pixel == BcRgba.OpaqueBlack) return true;
        IndexOf(pixel);
        return lookup!.ContainsKey(pixel.Packed);
    }

    /// <summary>The entry of an index (Better Continents' <c>GetEntry</c>): null for 255 and for an index past the entries.</summary>
    public BcSpawnEntry? EntryAt(byte index) => index < entries.Count ? entries[index] : null;

    /// <summary>Resolves every entry's names (see <see cref="BcSpawnEntry.Resolve"/>).</summary>
    public void Resolve(Func<string, bool>? exact, IReadOnlyList<string>? prefabNames)
    {
        foreach (BcSpawnEntry e in entries) e.Resolve(exact, prefabNames);
    }
}

/// <summary>
/// Better Continents 10's map legends, read exactly as it reads them (<c>Legends.cs</c>, frozen since its 0.9.4): one pure parser for the BetterWorlds game and the Studio's painters (the test vectors in
/// <c>fix/verify/bc-legends/</c> pin it). A legend is <c>&lt;picture name&gt;.txt</c> beside the picture. No Unity, no file access: text in, a legend out. Never throws.
/// <list type="bullet">
/// <item><b>Paint and terrain</b> (<see cref="ParsePaint"/>, <see cref="ParseTerrain"/>): the file's lines joined with '|' (so a '|' splits a line too). An entry is <c>target: image colour</c> with exactly one ':';
/// anything else is skipped without a word (no comments: a '#' line with one ':' is an entry). Lenient colours. The first entry for an image colour wins. A broken number loses the whole legend.
/// Terrain targets are a ground name (any case) or a colour; a missing or empty terrain legend is the default one; a missing paint legend is empty.</item>
/// <item><b>Spawn and vegetation</b> (<see cref="ParseSpawn"/>): the file's lines. An entry is <c>colour: entries</c> with exactly one ':'; empty lines, '#' lines and lines without exactly one ':' are skipped.
/// Lenient colours; a broken number ends the legend at that line. White is always entry 0, <c>none</c>. Entries are comma-separated <c>+Name</c>, <c>-Name</c>, <c>Name</c> and <c>none</c>, with '*' patterns.</item>
/// <item><b>Lenient colours</b> (<see cref="ParseLenient"/>): ImageSharp 2.1's hex (<c>#RGB</c>, <c>RGBA</c>, <c>RRGGBB</c>, <c>RRGGBBAA</c>, '#' optional; else a warning and transparent black), or 3 or 4
/// comma-separated numbers (more are ignored; 2 is a warning and transparent black), each a byte with optional white space and sign; any other number is a broken number.</item>
/// </list>
/// Two readings are fixed where Better Continents depends on the player's computer: numbers are read in the invariant culture (Better Continents uses the player's), and a '#' line starts with '#' after
/// white space, U+FEFF and U+200B (its culture-aware test differs between runtimes for invisible characters); names are lower-cased invariantly.
/// </summary>
public static class BcLegends
{
    /// <summary>Better Continents' built-in terrain legend (<c>ImageMapTerrain.DefaultColors</c>).</summary>
    public const string DefaultTerrainLegend = "Default: 000000|Meadows: 00FF00|BlackForest: 007F00|Swamp: 7F7F00|Mountain: FFFFFF|Plains: FFFF00|Mistlands: 7F7F7F|AshLands: FF0000|DeepNorth: 00FFFF|Ocean: 0000FF";

    // ImageMapTerrain.TerrainGrounds: the paint colour of each ground; "default" is no override.
    private static readonly Dictionary<string, BcRgba?> TerrainGrounds = new Dictionary<string, BcRgba?>(StringComparer.Ordinal)
    {
        ["default"] = null,
        ["meadows"] = new BcRgba(0, 0, 0, 0),
        ["blackforest"] = new BcRgba(0, 0, 255, 0),
        ["swamp"] = new BcRgba(255, 0, 0, 0),
        ["mountain"] = new BcRgba(0, 255, 0, 0),
        ["plains"] = new BcRgba(0, 0, 0, 255),
        ["mistlands"] = new BcRgba(0, 0, 255, 255),
        ["ashlands"] = new BcRgba(255, 0, 0, 255),
        ["deepnorth"] = new BcRgba(0, 255, 0, 0),
        ["ocean"] = new BcRgba(0, 0, 0, 0),
    };

    /// <summary>The ground names a terrain legend knows, lower case.</summary>
    public static IEnumerable<string> GroundNames => TerrainGrounds.Keys;

    /// <summary>The legend file of a picture: <c>spawnmap.png</c> -&gt; <c>spawnmap.txt</c>.</summary>
    public static string LegendNameFor(string pictureName)
        => Path.GetFileNameWithoutExtension(pictureName ?? "") + ".txt";

    /// <summary>A text file's lines as <c>File.ReadAllLines</c> gives them: split at \r\n, \n and \r, no extra empty line after a final line break, a leading byte order mark dropped. Null: no lines.</summary>
    public static List<string> Lines(string? text)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        if (text![0] == '﻿') text = text.Substring(1);
        using (var reader = new StringReader(text))
        {
            string? line;
            while ((line = reader.ReadLine()) != null) lines.Add(line);
        }
        return lines;
    }

    // ------------------------------------------------------------------------------------------------------------ colours

    /// <summary>ImageSharp 2.1's <c>Color.TryParseHex</c>: a blank string is not a colour; one '#' is dropped; 8 digits are RRGGBBAA, 6 are RRGGBB (alpha FF), 3 or 4 digits are doubled; the digits are
    /// read with <c>uint.TryParse</c> as a hex number (so white space around them is allowed).</summary>
    public static bool TryParseHex(string? hex, out BcRgba colour)
    {
        colour = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string h = hex!;
        if (h[0] == '#') h = h.Substring(1);
        string? rgba;
        if (h.Length == 8) rgba = h;
        else if (h.Length == 6) rgba = h + "FF";
        else if (h.Length < 3 || h.Length > 4) rgba = null;
        else
        {
            char r = h[0], g = h[1], b = h[2], a = h.Length == 3 ? 'F' : h[3];
            rgba = new string(new[] { r, r, g, g, b, b, a, a });
        }
        if (rgba == null || !uint.TryParse(rgba, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint packed)) return false;
        colour = new BcRgba((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
        return true;
    }

    /// <summary>The answer of <see cref="ParseLenient"/>.</summary>
    public enum ColourRead
    {
        Ok,
        /// <summary>Not a colour: Better Continents warns "Cannot parse color" and uses transparent black.</summary>
        Unreadable,
        /// <summary>A number that is not a byte: Better Continents' <c>byte.Parse</c> throws.</summary>
        BrokenNumber,
    }

    /// <summary>Better Continents' lenient colour (<c>Legends.ParseRGBA</c>). <paramref name="colour"/> is transparent black unless the answer is <see cref="ColourRead.Ok"/>.</summary>
    public static ColourRead ParseLenient(string? text, out BcRgba colour)
    {
        colour = BcRgba.TransparentBlack;
        string color = (text ?? "").Trim();
        string[] split = color.Split(',');
        if (split.Length == 1)
        {
            if (TryParseHex(color, out BcRgba c))
            {
                colour = c;
                return ColourRead.Ok;
            }
            return ColourRead.Unreadable;
        }
        if (split.Length < 3) return ColourRead.Unreadable;
        string a = split.Length == 3 ? "255" : split[3];
        if (!ParseByte(split[0], out byte rr) || !ParseByte(split[1], out byte gg) || !ParseByte(split[2], out byte bb) || !ParseByte(a, out byte aa))
            return ColourRead.BrokenNumber;
        colour = new BcRgba(rr, gg, bb, aa);
        return ColourRead.Ok;
    }

    // byte.Parse(string): white space around, an optional sign ("-0" is 0, "-1" overflows).
    private static bool ParseByte(string s, out byte value) => byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static string CannotParse(string text) => $"Cannot parse color {(text ?? "").Trim()}";

    // ------------------------------------------------------------------------------------------------------------ paint and terrain

    /// <summary>A paint legend file's text (null: no legend, which is the empty legend: every pixel used as it is).</summary>
    public static BcColourLegend ParsePaint(string? fileText)
        => ParsePaintJoined(fileText == null ? "" : string.Join("|", Lines(fileText)));

    /// <summary>A paint legend whose lines are joined with '|' already (a world's settings keep it that way).</summary>
    public static BcColourLegend ParsePaintJoined(string joined)
    {
        var legend = new BcColourLegend();
        ParseColourEntries(legend, joined ?? "", terrain: false);
        return legend;
    }

    /// <summary>A terrain legend file's text (null: no legend, the default one).</summary>
    public static BcColourLegend ParseTerrain(string? fileText)
        => ParseTerrainJoined(fileText == null ? "" : string.Join("|", Lines(fileText)));

    /// <summary>A terrain legend whose lines are joined with '|' already; "" is the default legend.</summary>
    public static BcColourLegend ParseTerrainJoined(string joined)
    {
        var legend = new BcColourLegend();
        bool isDefault = string.IsNullOrEmpty(joined);
        legend.IsDefault = isDefault;
        ParseColourEntries(legend, isDefault ? DefaultTerrainLegend : joined, terrain: true);
        return legend;
    }

    // ImageMapColor.ParseColors: split at '|'; an entry trimmed, split at ':', exactly two parts; the image colour (after the ':') is read before the target; Distinct keeps the first entry of each image
    // colour. A broken number anywhere throws out of the whole query: the legend has no entry.
    private static void ParseColourEntries(BcColourLegend legend, string joined, bool terrain)
    {
        foreach (string raw in joined.Split('|'))
        {
            string[] s = raw.Trim().Split(':');
            if (s.Length != 2) continue;
            ColourRead imageRead = ParseLenient(s[1], out BcRgba image);
            if (imageRead == ColourRead.BrokenNumber) { Lose(legend, s[1]); return; }
            if (imageRead == ColourRead.Unreadable) legend.Warnings.Add(CannotParse(s[1]));
            var e = new BcColourEntry { Image = image, TargetText = s[0].Trim() };
            if (terrain && TerrainGrounds.TryGetValue(s[0].Trim().ToLowerInvariant(), out BcRgba? ground))
            {
                e.Ground = s[0].Trim().ToLowerInvariant();
                e.Kind = ground == null ? BcTargetKind.Default : BcTargetKind.Ground;
                e.Target = ground ?? BcRgba.TransparentBlack;
            }
            else
            {
                ColourRead targetRead = ParseLenient(s[0], out BcRgba target);
                if (targetRead == ColourRead.BrokenNumber) { Lose(legend, s[0]); return; }
                if (targetRead == ColourRead.Unreadable) legend.Warnings.Add(CannotParse(s[0]));
                e.Kind = BcTargetKind.Colour;
                e.Target = target;
                string t = s[0].Trim();
                e.MaybeEwdName = terrain && targetRead == ColourRead.Unreadable && t.Length > 0 && t.IndexOf(',') < 0;
            }
            legend.Add(e);
        }
    }

    private static void Lose(BcColourLegend legend, string number)
    {
        legend.Clear();
        legend.Broken = $"'{number.Trim()}' holds a number that is not 0 to 255, so the whole legend is lost (Better Continents reads it so)";
    }

    // ------------------------------------------------------------------------------------------------------------ spawn and vegetation

    /// <summary>A spawn or vegetation legend file's text (null: no legend: only white's "none").</summary>
    public static BcSpawnLegend ParseSpawn(string? fileText)
    {
        var legend = new BcSpawnLegend();
        if (fileText == null) return legend;
        List<string> lines = Lines(fileText);
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line == "") continue;
            string trimmed = line.Trim();
            if (IsComment(trimmed)) continue;
            string[] parts = trimmed.Split(':');
            if (parts.Length != 2) continue;
            ColourRead read = ParseLenient(parts[0], out BcRgba colour);
            if (read == ColourRead.BrokenNumber)
            {
                legend.StoppedAtLine = i + 1;
                legend.StopReason = $"line {i + 1}: '{parts[0].Trim()}' holds a number that is not 0 to 255, so the legend ends before it (Better Continents reads it so)";
                break;
            }
            if (read == ColourRead.Unreadable) legend.Warnings.Add(CannotParse(parts[0]));
            legend.colours.Add(colour);
            legend.entries.Add(new BcSpawnEntry(parts[1].Trim()));
        }
        return legend;
    }

    private static bool IsComment(string trimmed)
    {
        string t = trimmed.TrimStart('﻿', '​');
        return t.Length > 0 && t[0] == '#';
    }

    // ------------------------------------------------------------------------------------------------------------ names and patterns

    /// <summary>
    /// The prefab names a spawn or vegetation token stands for (Better Continents' <c>SpawnEntry.GetPrefabs</c>), added to <paramref name="into"/>: a pattern with '*' gives every name of
    /// <paramref name="prefabNames"/> it matches, or itself when none; a plain name itself when <paramref name="exact"/> knows it, else the first name equal to it in any case, else itself.
    /// </summary>
    public static void Expand(string pattern, Func<string, bool>? exact, IReadOnlyList<string>? prefabNames, List<string> into)
    {
        pattern ??= "";
        if (pattern.IndexOf('*') >= 0)
        {
            int before = into.Count;
            if (prefabNames != null)
                foreach (string n in prefabNames)
                    if (n != null && MatchesWildcard(n, pattern)) into.Add(n);
            if (into.Count == before) into.Add(pattern);
            return;
        }
        if (exact != null && exact(pattern))
        {
            into.Add(pattern);
            return;
        }
        if (prefabNames != null)
            foreach (string n in prefabNames)
                if (n != null && n.Equals(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    into.Add(n);
                    return;
                }
        into.Add(pattern);
    }

    /// <summary>Better Continents' wildcard: <c>*</c>; <c>*text*</c> (contains); <c>*suffix</c>; <c>prefix*</c>; <c>prefix*suffix</c>; any case. Other shapes match nothing.</summary>
    public static bool MatchesWildcard(string text, string pattern)
    {
        if (pattern == "*") return true;
        if (pattern.IndexOf('*') < 0) return text.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        string[] parts = pattern.Split('*');
        if (pattern.StartsWith("*", StringComparison.Ordinal) && pattern.EndsWith("*", StringComparison.Ordinal) && parts.Length == 3 && parts[0] == "" && parts[2] == "")
            return text.IndexOf(parts[1], StringComparison.OrdinalIgnoreCase) >= 0;
        if (pattern.StartsWith("*", StringComparison.Ordinal))
            return text.EndsWith(parts[1], StringComparison.OrdinalIgnoreCase);
        if (pattern.EndsWith("*", StringComparison.Ordinal))
            return text.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase);
        if (parts.Length == 2 && !string.IsNullOrEmpty(parts[0]) && !string.IsNullOrEmpty(parts[1]))
            return text.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase) && text.EndsWith(parts[1], StringComparison.OrdinalIgnoreCase)
                   && text.Length >= parts[0].Length + parts[1].Length;
        return false;
    }

    /// <summary>One line about a spawn or vegetation legend for the log and the tab: its entries, and what went wrong reading it.</summary>
    public static string Describe(BcSpawnLegend legend)
    {
        var sb = new StringBuilder();
        sb.Append(legend.Entries.Count - 1).Append(" legend entr").Append(legend.Entries.Count - 1 == 1 ? "y" : "ies").Append(" besides white's none");
        if (legend.Warnings.Count > 0) sb.Append("; ").Append(legend.Warnings.Count).Append(" colour(s) unreadable (read as transparent black): ").Append(legend.Warnings[0]);
        if (legend.StopReason != null) sb.Append("; ").Append(legend.StopReason);
        return sb.ToString();
    }
}
