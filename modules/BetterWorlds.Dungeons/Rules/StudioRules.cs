// New for BetterWorlds (DUNGEONS-DESIGN.md 7.2, P5): the pure parts of the Dungeons tab. Everything here is internal (the API golden is untouched) and has no game types, so the offline
// harness compiles and tests it: the settings write into the table's text, the list filter, the words for a state, the planned-against-placed summary, the join line.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>One setting the tab edits: the file's key, its words, its range. <see cref="Kind"/> is 'b' (toggle), 'f' (a number) or 'i' (a whole number).</summary>
internal readonly struct StudioSetting
{
    public readonly string Key, Label;
    public readonly char Kind;
    public readonly float Min, Max;

    public StudioSetting(string key, string label, char kind, float min, float max)
    {
        Key = key; Label = label; Kind = kind; Min = min; Max = max;
    }
}

internal static class StudioRules
{
    /// <summary>The settings the tab shows, in the order of the table's "settings" block (DungeonSettingsBlock holds the same ranges).</summary>
    internal static readonly StudioSetting[] Settings =
    {
        new StudioSetting("resetHours", "Table dungeons reset every (hours, 0 = never)", 'f', 0f, 48f),
        new StudioSetting("resetGameDungeons", "Reset the game's own dungeons too", 'b', 0f, 0f),
        new StudioSetting("gameResetHours", "The game's dungeons reset every (hours, 0 = never)", 'f', 0f, 48f),
        new StudioSetting("skipUntouched", "Skip a dungeon nobody entered since its build", 'b', 0f, 0f),
        new StudioSetting("pauseInDesignMode", "Pause the clock in design mode", 'b', 0f, 0f),
        new StudioSetting("respawnMultiplier", "Spawner delay multiplier", 'f', DungeonSettingsBlock.MinRespawnMultiplier, 4f),
        new StudioSetting("extraChestScale", "Extra chest scale (0 = only the rooms' own)", 'f', 0f, DungeonSettingsBlock.MaxExtraChestScale),
        new StudioSetting("maxResetsPerTick", "Resets per clock tick", 'i', 1f, 10f),
    };

    /// <summary>
    /// Writes values into the "settings" block of the table text and returns the new text: every other part of the file (rows, unknown fields) stays. A blank text starts a table (version 1, no
    /// rows). False, with the reason, when the text is not a JSON object (the caller must not overwrite it). Numbers are clamped to <see cref="Settings"/>' range here as well.
    /// </summary>
    internal static bool SetSettings(string? existingJson, IReadOnlyDictionary<string, object> values, out string text, out string? error)
    {
        text = existingJson ?? "";
        error = null;
        JObject root;
        try
        {
            string src = existingJson ?? "";
            if (src.Length > 0 && src[0] == '﻿') src = src.Substring(1);
            if (src.Trim().Length == 0)
                root = new JObject { ["version"] = 1, ["dungeons"] = new JArray() };
            else
                using (var sr = new StringReader(src))
                using (var reader = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
                    root = JToken.ReadFrom(reader) as JObject ?? throw new FormatException("the file is not a JSON object");
        }
        catch (Exception e)
        {
            error = "the table file is not valid JSON, so it was not changed (" + e.Message + ")";
            return false;
        }
        if (root["settings"] != null && !(root["settings"] is JObject))
        {
            error = "the table file's \"settings\" is not an object, so it was not changed";
            return false;
        }
        var block = root["settings"] as JObject ?? new JObject();
        foreach (KeyValuePair<string, object> kv in values)
        {
            StudioSetting? s = Find(kv.Key);
            if (s == null) { error = "no setting is called \"" + kv.Key + "\""; return false; }
            switch (s.Value.Kind)
            {
                case 'b':
                    if (!(kv.Value is bool b)) { error = kv.Key + " takes true or false"; return false; }
                    block[s.Value.Key] = b;
                    break;
                case 'i':
                    block[s.Value.Key] = (int)Math.Round(Clamp(Convert.ToSingle(kv.Value, CultureInfo.InvariantCulture), s.Value));
                    break;
                default:
                    block[s.Value.Key] = Math.Round(Clamp(Convert.ToSingle(kv.Value, CultureInfo.InvariantCulture), s.Value), 3);
                    break;
            }
        }
        root["settings"] = block;
        text = root.ToString(Formatting.Indented);
        return true;
    }

    private static StudioSetting? Find(string key)
    {
        foreach (StudioSetting s in Settings)
            if (string.Equals(s.Key, key, StringComparison.Ordinal)) return s;
        return null;
    }

    private static float Clamp(float v, StudioSetting s) => float.IsNaN(v) ? s.Min : Math.Max(s.Min, Math.Min(s.Max, v));

    /// <summary>True when the list row matches the filter: every word of the filter appears (any case) in the row's id, zone, kind or state.</summary>
    internal static bool Matches(string? filter, params string[] fields)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        foreach (string word in filter!.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            bool hit = false;
            foreach (string f in fields)
                if (f != null && f.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
            if (!hit) return false;
        }
        return true;
    }

    /// <summary>The state in the words the tab and the list show.</summary>
    internal static string StateWord(DungeonState s)
    {
        switch (s)
        {
            case DungeonState.Due: return "Due";
            case DungeonState.Occupied: return "Occupied";
            case DungeonState.Paused: return "Paused";
            case DungeonState.Disabled: return "Off";
            case DungeonState.Resetting: return "Resetting";
            default: return "Idle";
        }
    }

    /// <summary>The planned-against-placed summary of one dungeon's chests (VALtima's review: planned against placed); null plan: the dungeon has not been dressed this session.</summary>
    internal static string ChestSummary(ChestAllocation? plan)
    {
        if (plan == null) return "no chest plan this session";
        string s = plan.Planned.ToString(CultureInfo.InvariantCulture) + " planned: " + plan.NativeLeveled.ToString(CultureInfo.InvariantCulture) + " in the rooms' own chests (of " + plan.Native.ToString(CultureInfo.InvariantCulture) +
                   "), " + plan.Placed.ToString(CultureInfo.InvariantCulture) + " placed on " + plan.Spots.ToString(CultureInfo.InvariantCulture) + " floor spot(s)";
        if (plan.NoPrefab) s += "; no chest prefab for the donor";
        if (plan.Missing > 0) s += "; " + plan.Missing.ToString(CultureInfo.InvariantCulture) + " could not be placed";
        return s;
    }

    /// <summary>What the join does for this world, in a line (the tab's header and <c>bw_dungeon</c>).</summary>
    internal static string JoinText(bool required, string version)
        => required ? "Clients need Better Dungeons " + version + " to join (the same version; the table has creatures or chests)"
                    : "Clients need no Better Dungeons to join (the table has no creatures or chests)";

    /// <summary>How the table was read, in a line: source, rows, revision.</summary>
    internal static string TableText(string source, bool hasTable, int rows, uint revision)
        => hasTable ? rows.ToString(CultureInfo.InvariantCulture) + " dungeon(s) from " + source + ", revision " + revision.ToString("x8", CultureInfo.InvariantCulture)
                    : "no table (source: " + source + ")";

    /// <summary>The text "Copy mouth" puts on the clipboard: the console line that places a dungeon where this one stands.</summary>
    internal static string MouthText(float x, float z) => x.ToString("0.#", CultureInfo.InvariantCulture) + " " + z.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>The words of a console line: split on blanks, empty parts dropped (the tab builds its lines and hands them to the same parser as the console).</summary>
    internal static string[] Words(string? line) => (line ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A name or id that can go on a console line as one word (no blanks); false when it cannot.</summary>
    internal static bool IsOneWord(string? s) => !string.IsNullOrWhiteSpace(s) && s!.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) < 0;
}
