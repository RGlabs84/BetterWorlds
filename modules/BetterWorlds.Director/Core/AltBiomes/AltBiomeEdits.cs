// Portions derived from Better Continents (DebugUtils.AltBiomes.cs, "bc ab": the value words, set, clear, reroll; LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// The edits Better Continents' <c>bc ab</c> words make to a world's alt-biome settings, as edits of <c>altbiomes.json</c>'s text (<c>bw_altbiomes</c>, <see cref="AltBiomeWords"/>): the value words
/// (<c>mode</c>, <c>grid</c>, <c>seed</c>, <c>chance</c>, <c>amount</c>, <c>regionscale</c>, <c>distancescale</c>, <c>thickness</c>, <c>meanheight</c>, <c>neighbourfix</c>), <c>set</c>, <c>clear</c> and
/// <c>reroll</c>. Only the keys a word is about change; every other key of the file, ones this game does not know included, stays as it is. A value is written as the game reads it back (a number out
/// of range is clamped and said so). A file that does not parse is never overwritten. Pure (text in, text out), for the offline tests.
/// </summary>
public static class AltBiomeEdits
{
    public const string FileName = "altbiomes.json";

    /// <summary>A word that names one top-level setting, and its key in altbiomes.json.</summary>
    private static readonly Dictionary<string, string> ValueKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mode"] = "Mode",
        ["grid"] = "Grid",
        ["seed"] = "FixedSeed",
        ["chance"] = "ChanceMultiplier",
        ["amount"] = "AmountMultiplier",
        ["regionscale"] = "RegionSizeScale",
        ["distancescale"] = "DistanceScale",
        ["thickness"] = "MinSectorThickness",
        ["meanheight"] = "MeanSectorHeight",
        ["neighbourfix"] = "FixNeighbourCheck",
    };

    private static readonly HashSet<string> BoolWords = new(StringComparer.OrdinalIgnoreCase) { "meanheight", "neighbourfix" };
    private static readonly HashSet<string> AutoWords = new(StringComparer.OrdinalIgnoreCase) { "regionscale", "distancescale" };

    /// <summary>The value words, in Better Continents' order.</summary>
    public static IEnumerable<string> ValueWords => ValueKeys.Keys;

    public static bool IsValueWord(string? word) => word != null && ValueKeys.ContainsKey(word);

    /// <summary>Every word that edits the file.</summary>
    public static bool IsEditWord(string? word) => IsValueWord(word) || string.Equals(word, "set", StringComparison.OrdinalIgnoreCase)
                                                   || string.Equals(word, "clear", StringComparison.OrdinalIgnoreCase) || string.Equals(word, "reroll", StringComparison.OrdinalIgnoreCase);

    private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>What a value word is set to in <paramref name="o"/>, as the console shows it.</summary>
    public static string Describe(AltBiomeOptions o, string word)
    {
        switch ((word ?? "").ToLowerInvariant())
        {
            case "mode": return o.Mode.ToString();
            case "grid": return o.Grid.HasValue ? o.Grid.Value.ToString() : "not set";
            case "seed": return o.UseFixedSeed ? o.Seed.ToString(CultureInfo.InvariantCulture) : "world";
            case "chance": return F(o.ChanceMultiplier);
            case "amount": return F(o.AmountMultiplier);
            case "regionscale": return o.RegionSizeScale.HasValue ? F(o.RegionSizeScale.Value) : "auto";
            case "distancescale": return o.DistanceScale.HasValue ? F(o.DistanceScale.Value) : "auto";
            case "thickness": return F(o.MinSectorThickness);
            case "meanheight": return o.MeanSectorHeight ? "true" : "false";
            case "neighbourfix": return o.FixNeighbourCheck ? "true" : "false";
            default: return "?";
        }
    }

    /// <summary>What a value word takes, for its error line and the help.</summary>
    public static string Accepts(string word)
    {
        switch ((word ?? "").ToLowerInvariant())
        {
            case "mode": return "Random, PlantedOnly or Off";
            case "grid": return "WorldEdge or Vanilla (it matters only on a world on the game's 10,500 m grid that is smaller than that), or 'default' (not set)";
            case "seed": return "a number, any text, or 'world' (the world's seed)";
            case "chance": case "amount": return "0 to 10, or 'default' (1)";
            case "regionscale": return "0.1 to 50, or 'auto' (follows the world's layout)";
            case "distancescale": return "0 to 10, or 'auto' (follows the world's layout)";
            case "thickness": return "0 to 20 (0 = the game's own rule), or 'default'";
            case "meanheight": case "neighbourfix": return "true or false";
            default: return "?";
        }
    }

    /// <summary>
    /// One edit. <paramref name="currentJson"/>: the world's altbiomes.json (null: the world has none, the defaults). <paramref name="args"/>: the words after the edit word. <paramref name="newSeed"/>
    /// gives <c>reroll</c> its random seed. True with the file's new text and a line saying what changed; false with <paramref name="error"/> (nothing to write).
    /// </summary>
    public static bool TryEdit(string? currentJson, string word, string args, Func<int> newSeed, out string json, out string message, out string error)
    {
        json = "";
        message = "";
        error = "";
        word = (word ?? "").Trim().ToLowerInvariant();
        args = (args ?? "").Trim();

        AltBiomeOptions before;
        JObject root;
        if (string.IsNullOrWhiteSpace(currentJson))
        {
            before = AltBiomeOptions.Default;
            root = new JObject();
        }
        else
        {
            if (!AltBiomeOptions.TryParse(currentJson, out before, out string? parseError))
            {
                error = $"{FileName} does not read ({parseError}); fix it first (nothing was written)";
                return false;
            }
            try
            {
                root = JObject.Parse(currentJson!);
            }
            catch (JsonException)
            {
                root = JObject.Parse(before.ToJson());
            }
        }

        var touched = new List<string>();
        switch (word)
        {
            case "set":
                if (!SetOverride(before, root, args, out message, out error)) return false;
                touched.Add("Overrides");
                break;
            case "clear":
                ClearOverrides(before, root, args, out message);
                touched.Add("Overrides");
                break;
            case "reroll":
            {
                int seed = AltBiomeOptions.TryParseSeed(args, out int given) ? given : newSeed();
                Put(root, "FixedSeed", seed);
                touched.Add("FixedSeed");
                message = $"placement seed {before.SeedText} -> {seed.ToString(CultureInfo.InvariantCulture)}";
                break;
            }
            default:
                if (!ValueKeys.TryGetValue(word, out string? key))
                {
                    error = $"'{word}' is not a word that edits {FileName}";
                    return false;
                }
                if (!SetValue(word, key, root, args, out error)) return false;
                touched.Add(key);
                break;
        }

        // Read the new text back as the game will, and write each changed key in that form (a clamped number is written clamped).
        string candidate = root.ToString(Formatting.Indented);
        if (!AltBiomeOptions.TryParse(candidate, out AltBiomeOptions after, out string? afterError, out string? note))
        {
            error = $"the edit would make {FileName} unreadable ({afterError}); nothing was written";
            return false;
        }
        JObject canonical = JObject.Parse(after.ToJson());
        foreach (string k in touched)
        {
            JProperty? p = PropertyOf(root, k);
            if (p == null) continue;                         // removed: the default
            JToken? value = canonical[k];
            if (value != null) p.Value = value.DeepClone();
        }
        if (IsValueWord(word))
            message = $"{word}: {Describe(before, word)} -> {Describe(after, word)}";
        if (word == "grid")
            message += "; the grid takes it the next time it samples its points (the next world load, or a rebuild of the biome grid)";
        if (note != null) message += $" ({note})";
        json = root.ToString(Formatting.Indented) + "\n";
        return true;
    }

    private static bool SetValue(string word, string key, JObject root, string text, out string error)
    {
        error = "";
        string lower = text.ToLowerInvariant();
        if (text.Length == 0)
        {
            error = $"{word} needs a value: {Accepts(word)}";
            return false;
        }
        if (lower == "default" || (AutoWords.Contains(word) && lower == "auto"))
        {
            PropertyOf(root, key)?.Remove();                  // absent = the default (auto for the two scales)
            return true;
        }
        switch (word)
        {
            case "mode":
                foreach (AltBiomeMode m in new[] { AltBiomeMode.Random, AltBiomeMode.PlantedOnly, AltBiomeMode.Off })
                    if (string.Equals(m.ToString(), text, StringComparison.OrdinalIgnoreCase)) { Put(root, key, m.ToString()); return true; }
                error = $"mode '{text}' is not {Accepts(word)}";
                return false;
            case "grid":
                foreach (AltBiomeGridMode g in new[] { AltBiomeGridMode.WorldEdge, AltBiomeGridMode.Vanilla })
                    if (string.Equals(g.ToString(), text, StringComparison.OrdinalIgnoreCase)) { Put(root, key, g.ToString()); return true; }
                error = $"grid '{text}' is not {Accepts(word)}";
                return false;
            case "seed":
                if (!AltBiomeOptions.TryParseSeed(text, out int seed)) { Put(root, key, JValue.CreateNull()); return true; }    // "world"
                Put(root, key, seed);
                return true;
        }
        if (BoolWords.Contains(word))
        {
            if (lower == "true" || lower == "1" || lower == "on" || lower == "yes") { Put(root, key, true); return true; }
            if (lower == "false" || lower == "0" || lower == "off" || lower == "no") { Put(root, key, false); return true; }
            error = $"{word} '{text}' is not {Accepts(word)}";
            return false;
        }
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || double.IsNaN(d) || double.IsInfinity(d))
        {
            error = $"{word} '{text}' is not a number: {Accepts(word)}";
            return false;
        }
        Put(root, key, d);
        return true;
    }

    /// <summary>The file's own spelling of a key (the game reads the keys in any case).</summary>
    private static JProperty? PropertyOf(JObject root, string key) => root.Properties().FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets a key under the file's own spelling, or adds it.</summary>
    private static void Put(JObject root, string key, JToken value)
    {
        JProperty? p = PropertyOf(root, key);
        if (p != null) p.Value = value;
        else root[key] = value;
    }

    private static Dictionary<string, AltOverride> CopyOverrides(AltBiomeOptions o)
    {
        var d = new Dictionary<string, AltOverride>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, AltOverride> kv in o.Overrides) d[kv.Key] = kv.Value.Clone();
        return d;
    }

    private static void WriteOverrides(JObject root, Dictionary<string, AltOverride> overrides)
    {
        var holder = AltBiomeOptions.Default.Clone();
        holder.Overrides = overrides;
        Put(root, "Overrides", JObject.Parse(holder.ToJson())["Overrides"]!.DeepClone());
    }

    /// <summary><c>set &lt;alt name | pattern | *&gt; &lt;field&gt; &lt;value&gt;</c> (the name may have spaces); the value 'default' clears the field.</summary>
    private static bool SetOverride(AltBiomeOptions before, JObject root, string args, out string message, out string error)
    {
        message = "";
        error = "";
        string[] parts = args.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            error = $"set <alt name | pattern | *> <field> <value>; fields: {string.Join(" ", AltOverride.FieldNames)}; the value 'default' clears the field";
            return false;
        }
        string name = string.Join(" ", parts.Take(parts.Length - 2));
        Dictionary<string, AltOverride> overrides = CopyOverrides(before);
        string? existing = overrides.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        AltOverride entry = existing != null ? overrides[existing] : new AltOverride();
        if (!entry.TrySet(parts[parts.Length - 2], parts[parts.Length - 1], out string fieldError))
        {
            error = fieldError;
            return false;
        }
        string keyName = existing ?? name;
        if (entry.IsEmpty) overrides.Remove(keyName);
        else overrides[keyName] = entry;
        WriteOverrides(root, overrides);
        message = $"{keyName}: {(entry.IsEmpty ? "(no overrides)" : entry.ToString())}";
        return true;
    }

    /// <summary><c>clear [alt name | pattern | *]</c>: with no name every override goes.</summary>
    private static void ClearOverrides(AltBiomeOptions before, JObject root, string name, out string message)
    {
        Dictionary<string, AltOverride> overrides = CopyOverrides(before);
        if (name.Length == 0)
        {
            message = overrides.Count == 0 ? "there were no overrides" : $"cleared all {overrides.Count} override(s)";
            overrides.Clear();
        }
        else
        {
            string? existing = overrides.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            message = existing == null ? $"there were no overrides for {name}" : $"cleared the overrides for {existing}";
            if (existing != null) overrides.Remove(existing);
        }
        WriteOverrides(root, overrides);
    }
}
