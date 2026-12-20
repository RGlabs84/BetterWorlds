// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Globalization;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The Better Continents style config of a world's maps (<c>heightmap.cfg</c>): lines <c>Key = value</c>, a BepInEx file's <c>#</c> / <c>##</c> notes, <c>;</c> notes and <c>[section]</c> headers skipped.
/// One parser for every map feature (placement square, heights, forest, start position, skipped locations, high terrain, heat, cold).
/// Keys compare ordinally without regard to case; the LAST line of a key wins, except that <c>Heightmap Amount</c> beats <c>Default Heightmap Amount</c> wherever either stands
/// (BC10's <c>Default Heightmap Amount</c> is the amount an EXPORT encodes for, and only stands in for a missing <c>Heightmap Amount</c>).
/// Values are read in the invariant culture; a non-finite number is not a number. Pure: no Unity.
/// </summary>
public sealed partial class MapCfg
{
    public const string FileName = "heightmap.cfg";

    // The keys of this file (BC names) and what they are for. Kept in one place so a typo is one edit.
    public const string WorldSize = "World Size";
    public const string EdgeSize = "Edge Size";
    public const string HeightmapAmount = "Heightmap Amount";
    public const string DefaultHeightmapAmount = "Default Heightmap Amount";
    public const string SeaLevelAdjustment = "Sea Level Adjustment";
    public const string SkipDefaultLocations = "Skip Default Locations";
    public const string OverrideStartPosition = "Override Start Position";
    public const string StartPositionX = "Start Position X";
    public const string StartPositionY = "Start Position Y";
    public const string ForestScale = "Forest Scale";
    public const string ForestAmount = "Forest Amount";
    public const string ForestFactorOverridesAllTrees = "Forest Factor Overrides All Trees";
    public const string ForestmapMultiply = "Forestmap Multiply";
    public const string ForestmapAdd = "Forestmap Add";
    public const string HeatmapScale = "Heatmap Scale";
    public const string ColdmapScale = "Coldmap Scale";
    public const string HighTerrain = "High Terrain";
    public const string LocationPinGrid = "Location Pin Grid";
    // Better Continents 10's terrain keys (CONTRACT-BC format 5; names and ranges are BC10's SettingsSchema). They apply only to a world whose maps_worldgen.json says BcTerrainKeys (BcTerrainKeys.cs).
    public const string HeightmapBlend = "Heightmap Blend";
    public const string HeightmapAdd = "Heightmap Add";
    public const string HeightmapMask = "Heightmap Mask";
    public const string HeightmapOverrideAll = "Heightmap Override All";
    public const string HeightmapAlpha = "Heightmap Alpha";
    public const string RoughmapBlend = "Roughmap Blend";
    public const string MountainNoise = "Mountain Noise";
    public const string MistlandsNoise = "Mistlands Noise";
    public const string MountainsAllowedAtCenter = "Mountains Allowed At Center";
    public const string MapEdgeDropoff = "Map Edge Drop-off";
    public const string Rivers = "Rivers";
    public const string AshlandsGap = "Ashlands Gap";
    public const string DeepNorthGap = "Deep North Gap";
    /// <summary>BC10's biome precision (0..5, 31 on its newest worlds); applies to a world whose maps_worldgen.json says BiomePrecision.</summary>
    public const string BiomePrecision = "Biome precision";

    private readonly Dictionary<string, string> values;

    /// <summary>Every key BetterWorlds (or the Better Continents cfg it reads) knows. A cfg with none of them is "not a map config" (a stray .cfg of another mod).</summary>
    public static readonly string[] KnownKeys =
    {
        WorldSize, EdgeSize, HeightmapAmount, DefaultHeightmapAmount, SeaLevelAdjustment, SkipDefaultLocations, OverrideStartPosition, StartPositionX, StartPositionY,
        ForestScale, ForestAmount, ForestFactorOverridesAllTrees, ForestmapMultiply, ForestmapAdd, HeatmapScale, ColdmapScale, HighTerrain, LocationPinGrid,
        HeightmapOverrideAll, HeightmapBlend, HeightmapAdd, HeightmapMask, HeightmapAlpha, RoughmapBlend, BiomePrecision, MountainsAllowedAtCenter,
        MountainNoise, MistlandsNoise, MapEdgeDropoff, Rivers, AshlandsGap, DeepNorthGap,
    };

    /// <summary>True when the cfg holds at least one of the <see cref="KnownKeys"/>.</summary>
    public bool HasKnownKey
    {
        get
        {
            foreach (string k in KnownKeys) if (values.ContainsKey(k)) return true;
            return false;
        }
    }

    /// <summary>The empty config (every key missing).</summary>
    public static readonly MapCfg Empty = new MapCfg(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), 0);

    /// <summary>How many <c>Key = value</c> lines were read (the same key twice counts twice).</summary>
    public int LineCount { get; }

    /// <summary>Where the text came from, for messages ("heightmap.cfg", "world2.cfg"); set by whoever read the file.</summary>
    public string Source { get; set; } = "";

    private MapCfg(Dictionary<string, string> values, int lines)
    {
        this.values = values;
        LineCount = lines;
    }

    /// <summary>Reads a config. Never throws; null or empty text is <see cref="Empty"/>.</summary>
    public static MapCfg Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new MapCfg(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), 0);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int lines = 0;
        foreach (string rawLine in text!.Split('\n'))
        {
            string line = rawLine.Trim().TrimStart('﻿');
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line.Substring(0, eq).Trim();
            if (key.Length == 0) continue;
            map[key] = line.Substring(eq + 1).Trim();
            lines++;
        }
        return new MapCfg(map, lines);
    }

    /// <summary>True when the key has a value (even an unreadable one).</summary>
    public bool Has(string key) => values.ContainsKey(key);

    /// <summary>The raw text of a key.</summary>
    public bool TryString(string key, out string value)
    {
        if (values.TryGetValue(key, out string? v)) { value = v; return true; }
        value = "";
        return false;
    }

    /// <summary>A finite number. False for a missing key or text that is not one.</summary>
    public bool TryFloat(string key, out float value)
    {
        value = 0f;
        if (!values.TryGetValue(key, out string? text)) return false;
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) || float.IsNaN(f) || float.IsInfinity(f)) return false;
        value = f;
        return true;
    }

    /// <summary><c>true</c> or <c>false</c> in any case. False for a missing key or any other text.</summary>
    public bool TryBool(string key, out bool value)
    {
        value = false;
        if (!values.TryGetValue(key, out string? text)) return false;
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
        return false;
    }

    /// <summary>A name of enum <typeparamref name="T"/> (any case). A number or an unknown name is refused.</summary>
    public bool TryEnum<T>(string key, out T value) where T : struct
    {
        value = default;
        if (!values.TryGetValue(key, out string? text)) return false;
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || char.IsDigit(trimmed[0]) || trimmed[0] == '-' || trimmed[0] == '+') return false;
        return Enum.TryParse(trimmed, true, out value) && Enum.IsDefined(typeof(T), value);
    }

    /// <summary>
    /// The Heightmap Amount: <c>Heightmap Amount</c> when it reads as a number, else <c>Default Heightmap Amount</c>, whichever line comes first in the file.
    /// (BetterLands before this read both keys into one variable, so the later line won; a cfg that lists both with different values now gives the first key's.)
    /// </summary>
    public bool TryHeightmapAmount(out float amount)
        => TryFloat(HeightmapAmount, out amount) || TryFloat(DefaultHeightmapAmount, out amount);

    // ---- Better Continents' terrain keys: what a world does not apply ----------------------------------------------------------------

    /// <summary>The notes of a world the terrain keys do not apply to (<see cref="UnsupportedNotes(bool)"/> with false).</summary>
    public List<string> UnsupportedNotes() => UnsupportedNotes(false);

    /// <summary>
    /// One line for each Better Continents terrain key (CONTRACT-BC format 5) this cfg sets to something other than what a missing key means, that the world does not apply. <paramref name="keysApply"/> is the
    /// world's <c>BcTerrainKeys</c> rule (maps_worldgen.json): a world made before BetterWorlds 0.11.2 ignores every one of them (its heightmap always replaces the base height, as in 0.11.1); a newer world applies
    /// them all, and is told only of the keys that act in Better Continents only with Heightmap Override All = false while it is on. Empty for a cfg that is all defaults or does not mention them.
    /// </summary>
    public List<string> UnsupportedNotes(bool keysApply) => UnsupportedNotes(keysApply, keysApply);

    /// <summary>
    /// As <see cref="UnsupportedNotes(bool)"/>, with the world's <c>BcEdgeKey</c> rule apart (<paramref name="edgeKeyApplies"/>): a world upgraded from Better Continents ignores the terrain keys but applies the
    /// edge part of <c>Map Edge Drop-off = false</c>, so that key is not "ignored" there. <paramref name="noiseOnly"/>: the world has a noise stack and no heightmap.png (a Better
    /// Continents preset world), where the game's own biome terrain runs over the noise as with Override All off, so Rivers and the gaps act there.
    /// </summary>
    public List<string> UnsupportedNotes(bool keysApply, bool edgeKeyApplies, bool noiseOnly = false)
    {
        var notes = new List<string>();
        bool overrideAllOff = TryBool(HeightmapOverrideAll, out bool overrideAll) && !overrideAll;
        if (!keysApply)
        {
            const string Ignored = " is ignored for this world (made before BetterWorlds 0.11.2)";
            if (overrideAllOff)
                notes.Add(HeightmapOverrideAll + " = false" + Ignored + ": the heightmap replaces the base height (Heightmap Override All = true), and the game's own biome heights are not made over it.");
            if (TryFloat(HeightmapBlend, out float blend) && blend != 1f)
                notes.Add($"{HeightmapBlend} = {Format(blend)}{Ignored} (1 is used).");
            if (TryFloat(HeightmapAdd, out float add) && add != 0f)
                notes.Add($"{HeightmapAdd} = {Format(add)}{Ignored} (0 is used).");
            if (TryFloat(HeightmapMask, out float mask) && mask != 0f)
                notes.Add($"{HeightmapMask} = {Format(mask)}{Ignored} (0 is used).");
            if (TryBool(HeightmapAlpha, out bool alpha) && alpha)
                notes.Add(HeightmapAlpha + " = true" + Ignored + ": the alpha channel of heightmap.png is not read (the game's terrain does not show through it).");
            if (TryFloat(RoughmapBlend, out float rough) && rough != 1f)
                notes.Add($"{RoughmapBlend} = {Format(rough)}{Ignored}: roughmap.png is not used.");
            if (TryFloat(MountainNoise, out float mn) && mn != 0f)
                notes.Add($"{MountainNoise} = {Format(mn)}{Ignored} (0 is used).");
            if (TryFloat(MistlandsNoise, out float msn) && msn != 0f)
                notes.Add($"{MistlandsNoise} = {Format(msn)}{Ignored} (0 is used).");
            if (TryBool(MountainsAllowedAtCenter, out bool centre) && !centre)
                notes.Add(MountainsAllowedAtCenter + " = false" + Ignored + ": high ground near the centre is not lowered.");
            if (!edgeKeyApplies && TryBool(MapEdgeDropoff, out bool edge) && !edge)
                notes.Add(MapEdgeDropoff + " = false" + Ignored + ": the world keeps its edge (the ship push, the edge kill and the edge water).");
            if (overrideAllOff)
            {
                if (TryBool(Rivers, out bool rivers) && !rivers) notes.Add(Rivers + " = false" + Ignored + ".");
                GapNotes(notes, Ignored);
            }
            return notes;
        }
        // (Rivers = false is not said: a Better Continents export writes it for every world, and it changes nothing while the heightmap overrides everything, there as here)
        if (!overrideAllOff && !noiseOnly)
        {
            const string OnlyOff = " acts only with Heightmap Override All = false (as in Better Continents), and this cfg leaves it on";
            GapNotes(notes, OnlyOff);
            if (TryFloat(RoughmapBlend, out float rough) && rough != 1f) notes.Add($"{RoughmapBlend} = {Format(rough)}{OnlyOff}.");
        }
        return notes;
    }

    // The two gaps change the game's own biome heights, which only a world with Heightmap Override All = false keeps.
    private void GapNotes(List<string> notes, string why)
    {
        if (TryBool(AshlandsGap, out bool ag) && ag) notes.Add(AshlandsGap + " = true" + why + ".");
        if (TryBool(DeepNorthGap, out bool ng) && ng) notes.Add(DeepNorthGap + " = true" + why + ".");
    }

    private static string Format(float f) => f.ToString("0.####", CultureInfo.InvariantCulture);

    // ---- the heights a Better Continents export's heightmap.png was made for ---------------------------------------------------------

    /// <summary>The keyword of Better Continents 10's heightmap record (its tEXt chunk <c>BetterContinents</c>, WorldExport.cs HeightmapRecord).</summary>
    public const string HeightmapRecordKeyword = "BetterContinents";

    /// <summary>
    /// The Heightmap Amount and Sea Level Adjustment a world export's heightmap.png was encoded for, from its text chunks (BC10's <c>HeightmapRecord.From</c>: keyword exactly <c>BetterContinents</c>, text
    /// <c>Heightmap Amount = a; Sea Level Adjustment = s</c>, invariant numbers; the first such chunk with both). False without one. Pure.
    /// </summary>
    public static bool TryHeightmapRecord(IEnumerable<KeyValuePair<string, string>>? texts, out float amount, out float seaLevel)
    {
        amount = 0f;
        seaLevel = 0f;
        if (texts == null) return false;
        foreach (KeyValuePair<string, string> text in texts)
        {
            if (text.Key != HeightmapRecordKeyword || text.Value == null) continue;
            float? a = null, s = null;
            foreach (string part in text.Value.Split(';'))
            {
                string[] kv = part.Split('=');
                if (kv.Length != 2 || !float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) continue;
                if (kv[0].Trim() == HeightmapAmount) a = value;
                else if (kv[0].Trim() == SeaLevelAdjustment) s = value;
            }
            if (a is float fa && s is float fs)
            {
                amount = fa;
                seaLevel = fs;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// BC10's warning (BetterContinentsSettings.WarnHeightmapRecord) when a heightmap is read at other settings than its record (beyond 1e-4), or null when they match: the land then sits higher or lower than it was
    /// made.
    /// </summary>
    public static string? HeightmapRecordMismatch(float recordAmount, float recordSea, float amount, float sea, string file = "heightmap.png")
    {
        if (Math.Abs(amount - recordAmount) < 1e-4f && Math.Abs(sea - recordSea) < 1e-4f) return null;
        return string.Format(CultureInfo.InvariantCulture,
            "{0} was made by a Better Continents world export for Heightmap Amount {1} and Sea Level Adjustment {2}, but heightmap.cfg reads it at Heightmap Amount {3} and Sea Level Adjustment {4}, " +
            "so its land is not at the heights it was made for. The export's export.cfg has the settings it needs.",
            file, Format(recordAmount), Format(recordSea), Format(amount), Format(sea));
    }
}
