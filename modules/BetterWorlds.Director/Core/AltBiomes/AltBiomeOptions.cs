// Portions derived from Better Continents (BetterContinents.AltBiomeSettings.cs: the options, the overrides and their text syntax, LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// <c>altbiomes.json</c>: control over the game's RANDOM alt-biome placement and over how planted regions are counted (Better Continents' alt-biome settings, as a
/// small file that travels with the world). Field names are the JSON keys, one casing only:
/// <code>
/// { "Mode": "Random", "FixedSeed": null, "ChanceMultiplier": 1, "AmountMultiplier": 1, "AmountScale": "none", "RegionSizeScale": null, "DistanceScale": null,
///   "MinSectorThickness": 0, "MeanSectorHeight": false, "FixNeighbourCheck": false, "Overrides": { "Fortress Mountain": { "enabled": false } } }
/// </code>
/// and, only when a file says it, <c>"Grid": "WorldEdge" | "Vanilla"</c> (Better Continents' Grid, 0.11.2; <see cref="Grid"/>).
/// An absent file is <see cref="Default"/>. The defaults are Better Continents', except that on a scaled layout the region-size window and the distance rules follow
/// the layout (<see cref="RegionSizeScale"/> and <see cref="DistanceScale"/> null = auto). Everything here affects only the random placement; planted regions ignore it.
/// A value out of range is clamped and named in the note of <see cref="TryParse(string, out AltBiomeOptions, out string, out string)"/>; only malformed JSON is an error
/// (the caller then keeps its last good options, as every other module does).
/// </summary>
public sealed class AltBiomeOptions
{
    public const string Wildcard = "*";

    public AltBiomeMode Mode = AltBiomeMode.Random;
    /// <summary>
    /// Better Continents' <c>Grid</c>; null when the file does not say it (what BetterWorlds has always done: the grid of a world laid out to its size ends at its edge, a vanilla-layout world samples the
    /// game's 10,500 m). It matters only where Better Continents' does, on a world whose grid is the game's 10,500 m disc (not laid out to its size) and smaller than that:
    /// <see cref="AltBiomeGridMode.WorldEdge"/> stops the sampling at the world's edge, <see cref="AltBiomeGridMode.Vanilla"/> samples the whole disc (<see cref="AltBiomeEngine.CutoffRadius"/>).
    /// </summary>
    public AltBiomeGridMode? Grid;
    /// <summary>False: both <c>GetSeed()</c> calls of <c>GenerateAltBiomes</c> keep the world seed.</summary>
    public bool UseFixedSeed;
    public int Seed;
    /// <summary>Times every <c>m_chance</c>, capped at 1. 0..10.</summary>
    public float ChanceMultiplier = 1f;
    /// <summary>Times every min and max count, rounded, max raised to min. 0..10.</summary>
    public float AmountMultiplier = 1f;
    /// <summary><c>"AmountScale": "area"</c>: counts also follow the world's area (<see cref="EffectiveAmountScale"/>).</summary>
    public bool AreaAmount;
    /// <summary>Times <c>m_minEdgeSize</c> / <c>m_maxEdgeSize</c> (cells), 0.1..50; null = auto (<see cref="EffectiveRegionSizeScale"/>).</summary>
    public float? RegionSizeScale;
    /// <summary>Times <c>m_minDistanceFromCenter</c> and the four world bounds, 0..10; null = auto (<see cref="EffectiveDistanceScale"/>).</summary>
    public float? DistanceScale;
    /// <summary>Regions thinner than this (area / border cells) never get a random alt biome. 0..20.</summary>
    public float MinSectorThickness;
    /// <summary>The average height over the whole region instead of (lowest + highest) / 2 of its border.</summary>
    public bool MeanSectorHeight;
    /// <summary>The corrected required / forbidden neighbour test.</summary>
    public bool FixNeighbourCheck;
    /// <summary>Keys are alt biome names or patterns (<c>*Mistlands</c>, <c>*</c>), compared case-insensitively.</summary>
    public IReadOnlyDictionary<string, AltOverride> Overrides = new Dictionary<string, AltOverride>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The options of a world with no altbiomes.json. Never mutate it (use <see cref="Clone"/>).</summary>
    public static readonly AltBiomeOptions Default = new AltBiomeOptions();

    public const float MaxMultiplier = 10f;
    public const float MinRegionScale = 0.1f, MaxRegionScale = 50f;
    public const float MaxThickness = 20f;

    public AltBiomeOptions Clone()
    {
        var copy = (AltBiomeOptions)MemberwiseClone();
        var overrides = new Dictionary<string, AltOverride>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, AltOverride> kv in Overrides) overrides[kv.Key] = kv.Value.Clone();
        copy.Overrides = overrides;
        return copy;
    }

    /// <summary>The same options (compared through the canonical JSON, so a field the file leaves out equals its default).</summary>
    public bool SameAs(AltBiomeOptions? other) => other != null && (ReferenceEquals(this, other) || ToJson() == other.ToJson());

    /// <summary>True when these options are the defaults (nothing in the file changes the game's own placement).</summary>
    public bool IsDefault => SameAs(Default);

    // ---------------------------------------------------------------------------------------------------- what the layout makes of the null fields

    /// <summary>
    /// The factor on the region-size window: the number in the file, or, when it says null, what keeps the game's windows meaning the same regions on a scaled world:
    /// <c>LayoutRatio * 12 / cellMetres</c> (1.0 at vanilla size, 3.2 at 32 km, 4.18 at 100 km). <paramref name="cellMetres"/> is the grid's cell (12 m up to 42 km).
    /// </summary>
    public float EffectiveRegionSizeScale(double layoutRatio, float cellMetres)
        => RegionSizeScale ?? (cellMetres > 0f ? (float)(layoutRatio * 12.0 / cellMetres) : 1f);

    /// <summary>The factor on the minimum distance and the world bounds: the number in the file, or the layout ratio (1.0 at vanilla size).</summary>
    public float EffectiveDistanceScale(double layoutRatio) => DistanceScale ?? (float)layoutRatio;

    /// <summary>The factor on the min and max counts from <c>AmountScale</c>: 1 for "none", <c>min(ratio^2, 100)</c> for "area" (as <c>quantityScale</c> of the locations).</summary>
    public float EffectiveAmountScale(double layoutRatio) => AreaAmount ? (float)Math.Min(layoutRatio * layoutRatio, 100.0) : 1f;

    // ---------------------------------------------------------------------------------------------------- overrides

    public static bool IsPattern(string key) => key.IndexOf('*') >= 0;

    /// <summary>'*' matches any run of characters, everything else is compared case-insensitively (Better Continents' <c>GlobMatches</c>).</summary>
    public static bool GlobMatches(string pattern, string name)
    {
        pattern ??= "";
        name ??= "";
        int p = 0, n = 0, star = -1, mark = 0;
        while (n < name.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(name[n]))
            {
                p++;
                n++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = n;
            }
            else if (star >= 0)
            {
                p = star + 1;
                n = ++mark;
            }
            else
                return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>
    /// The override that applies to one alt biome, merged field by field: its exact name first, then the patterns that match it (more literal characters first, then
    /// ordinal order), then <c>*</c>. Null when nothing applies.
    /// </summary>
    public AltOverride? Resolve(string altName)
    {
        if (Overrides.Count == 0) return null;
        altName ??= "";
        AltOverride? merged = null;
        void Add(AltOverride o)
        {
            if (merged == null) merged = o.Clone();
            else merged.FillFrom(o);
        }
        if (!IsPattern(altName) && Overrides.TryGetValue(altName, out AltOverride? own)) Add(own);
        foreach (KeyValuePair<string, AltOverride> kv in Overrides
                     .Where(kv => kv.Key != Wildcard && IsPattern(kv.Key) && GlobMatches(kv.Key, altName))
                     .OrderByDescending(kv => kv.Key.Count(c => c != '*'))
                     .ThenBy(kv => kv.Key, StringComparer.Ordinal))
            Add(kv.Value);
        if (Overrides.TryGetValue(Wildcard, out AltOverride? all)) Add(all);
        return merged;
    }

    /// <summary>
    /// Better Continents' text syntax: <c>Name: key=value, key=value; Other Name: key=value</c>. A name may contain <c>*</c> wildcards; <c>*</c> alone applies to every alt
    /// biome. Adds to <paramref name="into"/> (an entry that ends up empty removes the name). False with the errors joined in <paramref name="error"/>.
    /// </summary>
    public static bool TryParseOverrideText(string? text, IDictionary<string, AltOverride> into, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(text)) return true;
        var errors = new List<string>();
        foreach (string rawEntry in text!.Split(';'))
        {
            string entry = rawEntry.Trim();
            if (entry == "") continue;
            int colon = entry.IndexOf(':');
            if (colon <= 0)
            {
                errors.Add($"'{entry}' has no 'Name:' prefix");
                continue;
            }
            string name = entry.Substring(0, colon).Trim();
            if (!into.TryGetValue(name, out AltOverride? o)) o = new AltOverride();
            ParsePairs(entry.Substring(colon + 1), name, o, errors);
            if (o.IsEmpty) into.Remove(name);
            else into[name] = o;
        }
        error = string.Join("; ", errors);
        return errors.Count == 0;
    }

    private static void ParsePairs(string text, string name, AltOverride into, List<string> errors)
    {
        foreach (string rawPair in text.Split(','))
        {
            string pair = rawPair.Trim();
            if (pair == "") continue;
            int eq = pair.IndexOf('=');
            if (eq <= 0)
            {
                errors.Add($"'{pair}' in '{name}' is not key=value");
                continue;
            }
            if (!into.TrySet(pair.Substring(0, eq), pair.Substring(eq + 1), out string fieldError)) errors.Add($"{name}: {fieldError}");
        }
    }

    /// <summary>The overrides in the text syntax, sorted (the wildcard first), for logs and the report.</summary>
    public string FormatOverrides()
        => string.Join("; ", Overrides.Where(kv => !kv.Value.IsEmpty)
            .OrderBy(kv => kv.Key == Wildcard ? "" : kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key}: {kv.Value}"));

    // ---------------------------------------------------------------------------------------------------- seed

    /// <summary>Valheim's <c>string.GetStableHashCode()</c> (assembly_utils, 1.0.17), here so the options do not depend on the game's helper.</summary>
    public static int StableHash(string str)
    {
        int num = 5381;
        int num2 = num;
        for (int i = 0; i < str.Length && str[i] != 0; i += 2)
        {
            unchecked
            {
                num = ((num << 5) + num) ^ str[i];
                if (i == str.Length - 1 || str[i + 1] == '\0') break;
                num2 = ((num2 << 5) + num2) ^ str[i + 1];
            }
        }
        return unchecked(num + num2 * 1566083941);
    }

    /// <summary>Empty text or <c>world</c> means "the world seed" (false). A whole number is used as is; any other text is hashed like a world seed name.</summary>
    public static bool TryParseSeed(string? text, out int seed)
    {
        seed = 0;
        text = (text ?? "").Trim();
        if (text == "" || text.Equals("world", StringComparison.OrdinalIgnoreCase)) return false;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out seed)) seed = StableHash(text);
        return true;
    }

    public string SeedText => UseFixedSeed ? Seed.ToString(CultureInfo.InvariantCulture) : "world seed";

    // ---------------------------------------------------------------------------------------------------- parse

    private sealed class Dto
    {
        public JToken? Mode = null;
        public JToken? Grid = null;
        public JToken? FixedSeed = null;
        public JToken? ChanceMultiplier = null;
        public JToken? AmountMultiplier = null;
        public JToken? AmountScale = null;
        public JToken? RegionSizeScale = null;
        public JToken? DistanceScale = null;
        public JToken? MinSectorThickness = null;
        public JToken? MeanSectorHeight = null;
        public JToken? FixNeighbourCheck = null;
        public JToken? Overrides = null;
    }

    /// <summary>Parses altbiomes.json. False (and a readable <paramref name="error"/>) for empty or malformed JSON, so the caller keeps its last good options.</summary>
    public static bool TryParse(string? json, out AltBiomeOptions options, out string? error)
        => TryParse(json, out options, out error, out _);

    /// <summary>As above; <paramref name="note"/> is one line naming every value that was clamped, replaced or ignored (null when none). Nothing is logged here.</summary>
    public static bool TryParse(string? json, out AltBiomeOptions options, out string? error, out string? note)
    {
        options = Default;
        note = null;
        if (!BetterJson.TryDeserialize(json, out Dto? dto, out error) || dto == null) return false;

        var notes = new List<string>();
        var o = new AltBiomeOptions();

        string mode = Text(dto.Mode);
        if (mode.Length > 0)
        {
            if (Enum.TryParse(mode, true, out AltBiomeMode parsed) && Enum.IsDefined(typeof(AltBiomeMode), parsed) && !int.TryParse(mode, out _)) o.Mode = parsed;
            else notes.Add($"Mode '{mode}' is not Random, PlantedOnly or Off -> Random");
        }

        string grid = Text(dto.Grid);
        if (grid.Length > 0)
        {
            if (grid.Equals("WorldEdge", StringComparison.OrdinalIgnoreCase)) o.Grid = AltBiomeGridMode.WorldEdge;
            else if (grid.Equals("Vanilla", StringComparison.OrdinalIgnoreCase)) o.Grid = AltBiomeGridMode.Vanilla;
            else notes.Add($"Grid '{grid}' is not WorldEdge or Vanilla -> not set");
        }

        if (dto.FixedSeed != null && dto.FixedSeed.Type != JTokenType.Null)
        {
            string seedText = Text(dto.FixedSeed);
            if (TryParseSeed(seedText, out int seed))
            {
                o.UseFixedSeed = true;
                o.Seed = seed;
            }
        }

        o.ChanceMultiplier = Number(dto.ChanceMultiplier, "ChanceMultiplier", 1f, 0f, MaxMultiplier, notes) ?? 1f;
        o.AmountMultiplier = Number(dto.AmountMultiplier, "AmountMultiplier", 1f, 0f, MaxMultiplier, notes) ?? 1f;
        o.RegionSizeScale = Number(dto.RegionSizeScale, "RegionSizeScale", null, MinRegionScale, MaxRegionScale, notes);
        o.DistanceScale = Number(dto.DistanceScale, "DistanceScale", null, 0f, MaxMultiplier, notes);
        o.MinSectorThickness = Number(dto.MinSectorThickness, "MinSectorThickness", 0f, 0f, MaxThickness, notes) ?? 0f;
        o.MeanSectorHeight = Flag(dto.MeanSectorHeight, "MeanSectorHeight", notes);
        o.FixNeighbourCheck = Flag(dto.FixNeighbourCheck, "FixNeighbourCheck", notes);

        string scale = Text(dto.AmountScale);
        if (scale.Length > 0)
        {
            if (scale.Equals("area", StringComparison.OrdinalIgnoreCase)) o.AreaAmount = true;
            else if (!scale.Equals("none", StringComparison.OrdinalIgnoreCase)) notes.Add($"AmountScale '{scale}' is not none or area -> none");
        }

        var overrides = new Dictionary<string, AltOverride>(StringComparer.OrdinalIgnoreCase);
        ReadOverrides(dto.Overrides, overrides, notes);
        o.Overrides = overrides;

        options = o;
        note = notes.Count == 0 ? null : string.Join("; ", notes);
        return true;
    }

    private static string Text(JToken? token)
    {
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return "";
        if (token is JValue v)
        {
            if (v.Value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
            if (v.Value is float f) return f.ToString("R", CultureInfo.InvariantCulture);
            if (v.Value is IFormattable fmt) return fmt.ToString(null, CultureInfo.InvariantCulture).Trim();
            return (v.Value?.ToString() ?? "").Trim();
        }
        return token.ToString(Formatting.None);
    }

    /// <summary>A number from a JSON number or numeric text, clamped; <paramref name="fallback"/> (null allowed) for null or a missing value, with a note for text that is no number.</summary>
    private static float? Number(JToken? token, string name, float? fallback, float min, float max, List<string> notes)
    {
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return fallback;
        string text = Text(token);
        if (text.Length == 0 && token.Type == JTokenType.String) return fallback;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || double.IsNaN(d) || double.IsInfinity(d))
        {
            notes.Add($"{name} '{text}' is not a number -> {(fallback.HasValue ? fallback.Value.ToString(CultureInfo.InvariantCulture) : "auto")}");
            return fallback;
        }
        float f = (float)d;
        if (f < min) { notes.Add($"{name} {text} -> {min.ToString(CultureInfo.InvariantCulture)}"); return min; }
        if (f > max) { notes.Add($"{name} {text} -> {max.ToString(CultureInfo.InvariantCulture)}"); return max; }
        return f;
    }

    private static bool Flag(JToken? token, string name, List<string> notes)
    {
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return false;
        if (token.Type == JTokenType.Boolean) return token.Value<bool>();
        string text = Text(token);
        if (bool.TryParse(text, out bool b)) return b;
        if (text == "1") return true;
        if (text == "0") return false;
        notes.Add($"{name} '{text}' is not true or false -> false");
        return false;
    }

    private static void ReadOverrides(JToken? token, Dictionary<string, AltOverride> into, List<string> notes)
    {
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return;
        if (token.Type == JTokenType.String)
        {
            // the whole thing in Better Continents' text syntax: "Name: key=value, key=value; Other: key=value"
            if (!TryParseOverrideText((string?)token, into, out string textError)) notes.Add("Overrides: " + textError);
            return;
        }
        if (token is not JObject obj)
        {
            notes.Add("Overrides is not an object -> none");
            return;
        }
        foreach (JProperty prop in obj.Properties())
        {
            string name = prop.Name.Trim();
            if (name.Length == 0) continue;
            var o = new AltOverride();
            JToken? pv = prop.Value;
            if (pv == null) continue;
            if (pv.Type == JTokenType.String)
            {
                var errors = new List<string>();
                ParsePairs((string?)pv ?? "", name, o, errors);
                foreach (string e in errors) notes.Add("Overrides: " + e);
            }
            else if (pv is JObject fields)
            {
                foreach (JProperty field in fields.Properties())
                {
                    JToken? fv = field.Value;
                    string value = fv == null || fv.Type == JTokenType.Null ? "" : Text(fv);
                    if (!o.TrySet(field.Name, value, out string fieldError)) notes.Add($"Overrides: {name}: {fieldError}");
                }
            }
            else
            {
                notes.Add($"Overrides: '{name}' is neither an object nor key=value text");
                continue;
            }
            if (!o.IsEmpty) into[name] = o;
        }
    }

    // ---------------------------------------------------------------------------------------------------- write

    private static double D(float f) => float.IsNaN(f) || float.IsInfinity(f) ? 0.0 : double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>The canonical text: one casing, the fields in the documented order, overrides sorted by name, floats as the shortest text that reads back the same.</summary>
    public string ToJson()
    {
        var root = new JObject { ["Mode"] = Mode.ToString() };
        if (Grid.HasValue) root["Grid"] = Grid.Value.ToString();         // only when a file says it: a file without it reads and writes as before 0.11.2
        root["FixedSeed"] = UseFixedSeed ? new JValue(Seed) : JValue.CreateNull();
        root["ChanceMultiplier"] = D(ChanceMultiplier);
        root["AmountMultiplier"] = D(AmountMultiplier);
        root["AmountScale"] = AreaAmount ? "area" : "none";
        root["RegionSizeScale"] = RegionSizeScale.HasValue ? new JValue(D(RegionSizeScale.Value)) : JValue.CreateNull();
        root["DistanceScale"] = DistanceScale.HasValue ? new JValue(D(DistanceScale.Value)) : JValue.CreateNull();
        root["MinSectorThickness"] = D(MinSectorThickness);
        root["MeanSectorHeight"] = MeanSectorHeight;
        root["FixNeighbourCheck"] = FixNeighbourCheck;
        var overrides = new JObject();
        foreach (KeyValuePair<string, AltOverride> kv in Overrides.Where(kv => !kv.Value.IsEmpty).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            AltOverride v = kv.Value;
            var f = new JObject();
            if (v.Enabled != null) f["enabled"] = v.Enabled.Value;
            if (v.Chance != null) f["chance"] = D(v.Chance.Value);
            if (v.Min != null) f["min"] = v.Min.Value;
            if (v.Max != null) f["max"] = v.Max.Value;
            if (v.MinDist != null) f["mindist"] = D(v.MinDist.Value);
            if (v.MinEdge != null) f["minedge"] = v.MinEdge.Value;
            if (v.MaxEdge != null) f["maxedge"] = v.MaxEdge.Value;
            if (v.MinHeight != null) f["minheight"] = D(v.MinHeight.Value);
            if (v.MaxHeight != null) f["maxheight"] = D(v.MaxHeight.Value);
            if (v.IgnoreBounds != null) f["ignorebounds"] = v.IgnoreBounds.Value;
            overrides[kv.Key] = f;
        }
        root["Overrides"] = overrides;
        return root.ToString(Formatting.Indented) + "\n";
    }

    // ---------------------------------------------------------------------------------------------------- report

    /// <summary>One line for logs and the Utilities tab.</summary>
    public string Summary()
    {
        string scale(float? v) => v.HasValue ? "x" + v.Value.ToString("0.###", CultureInfo.InvariantCulture) : "auto";
        string text = $"mode {Mode}, placement seed {SeedText}, chance x{ChanceMultiplier.ToString("0.###", CultureInfo.InvariantCulture)}, "
                      + $"amount x{AmountMultiplier.ToString("0.###", CultureInfo.InvariantCulture)}{(AreaAmount ? " (scaled to the area)" : "")}, "
                      + $"region size {scale(RegionSizeScale)}, distance {scale(DistanceScale)}, min thickness {MinSectorThickness.ToString("0.###", CultureInfo.InvariantCulture)}, "
                      + $"mean height {(MeanSectorHeight ? "on" : "off")}, neighbour fix {(FixNeighbourCheck ? "on" : "off")}";
        if (Grid.HasValue) text += $", grid {Grid.Value}";
        int n = Overrides.Count(kv => !kv.Value.IsEmpty);
        return n == 0 ? text : text + $", {n} override(s): {FormatOverrides()}";
    }
}

/// <summary>altbiomes.json <c>Grid</c> (Better Continents' names): where the alt-biome grid of a world on the game's 10,500 m disc stops sampling.</summary>
public enum AltBiomeGridMode
{
    /// <summary>At the world's edge (World Radius + Edge Size) when that is inside 10,500 m; the points beyond are ocean, as the game marks those beyond its disc.</summary>
    WorldEdge,
    /// <summary>The whole 10,500 m disc, whatever the world's size.</summary>
    Vanilla,
}
