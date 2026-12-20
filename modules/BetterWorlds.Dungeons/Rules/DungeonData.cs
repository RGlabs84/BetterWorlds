// Ported from VALtima Online Dungeons/Rules/DungeonData.cs (build 510a91b0, 2026-10-18), by Wubarrk.
// Changes: creature Uo -> Key (the JSON key stays "uo"); chest levels 1 to 9; the optional fields of DUNGEONS-DESIGN.md 3.1 (dresser, chestFiller, pin, chestSpacing,
// chests[].items, top-level settings); a number that is not finite or does not fit an int never throws.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Dungeons.Rules;

// THE DUNGEON TABLE, schema v1 (VALtima's valtima-dungeons.json, unchanged; the engine's default file is betterdungeons.json). One entry per dungeon the table makes
// its own:
//   - name: what the admin commands and the log call it ("Despise");
//   - alias: the ZoneLocation name it is registered under ("VALtima_Dungeon_Despise"; "BD_" and the name's letters when absent), a clone of the donor;
//   - donor: the vanilla location whose interior the game builds (MountainCave02, Crypt4 ...): the table carries it, nothing hard-codes it;
//   - mouth: where the world's pin of the dungeon stands (world x, z);
//   - creatures: creature class keys and their weights (the dresser seam knows what a key means; the JSON key is "uo");
//   - chests: chest levels and their weights (the chest-filler seam knows what a level means);
//   - respawnMinMinutes / respawnMaxMinutes: the spawners' delays (5 to 10 minutes in Despise).
// A creature row may carry "fit", a factor on its dressed body scale inside this dungeon. Optional dungeon fields: place (a dungeon with no pin of its own is placed
// at the mouth), repointRadius (how near the mouth a pin must stand to be taken, 64 by default), chestPrefab, and the additions of the design: dresser, chestFiller
// (which registered seam dresses this row), pin (the placeholder location name the map pins at this mouth), chestSpacing (metres between extra chests), and per chest
// row "items" for the built-in plain filler. An entry with no creatures keeps the donor's own monsters, and one with no chests keeps the donor's own chests: such a
// dungeon is the game's own with a reset (a crypt in Britain's graveyard). Top level "settings" is the world's DungeonSettings block. An unknown field is ignored.
// Pure data, no game types: the plugin and the offline harness compile this same file.
public sealed class DungeonCreature
{
    /// <summary>The creature class key (the JSON key "uo"): any string without ':' or ','.</summary>
    public string Key = "";
    public int Weight = 1;
    /// <summary>
    /// "fit": how much smaller this creature is IN THIS DUNGEON, a factor on the body scale the dresser gives it, so a big creature passes the interior's doorways.
    /// 0: not set (1).
    /// </summary>
    public float Fit;
}

/// <summary>One line of the built-in plain chest filler: an item, an amount range and the chance the line is in a chest.</summary>
public sealed class ChestItem
{
    public string Item = "";
    public int Min = 1, Max = 1;
    public double Chance = 1.0;
}

public sealed class DungeonChest
{
    /// <summary>The table's chest level, 1 to <see cref="DungeonRules.MaxChestLevel"/>: the chest filler maps it.</summary>
    public int Level = 1;
    public int Weight = 1;
    /// <summary>For the built-in plain filler only (empty: none).</summary>
    public List<ChestItem> Items = new List<ChestItem>();
}

public sealed class DungeonDef
{
    public const float DefaultChestSpacing = 2.5f, MinChestSpacing = 0.5f, MaxChestSpacing = 20f;
    public const float DefaultRepointRadius = 64f, MaxRepointRadius = 256f;
    /// <summary>A mouth farther than this from the origin is no coordinate of any world (Valheim's own limit is 10 km, the biggest BetterWorlds worlds 100 km).</summary>
    public const float MaxMouth = 1000000f;
    /// <summary>A respawn delay above this (about two years) is a typo.</summary>
    public const float MaxRespawnMinutes = 1000000f;

    public string Name = "";
    public string Alias = "";
    public string Donor = "";
    public bool HasMouth;
    public float MouthX, MouthZ;
    public List<DungeonCreature> Creatures = new List<DungeonCreature>();
    public List<DungeonChest> Chests = new List<DungeonChest>();
    public float RespawnMinMinutes = 5f, RespawnMaxMinutes = 10f;
    public bool Place;
    public float RepointRadius = DefaultRepointRadius;
    /// <summary>The chest prefab the extra chests are made of ("chestPrefab"); empty: the donor's own (DungeonRules.ChestPrefabOf).</summary>
    public string ChestPrefab = "";
    /// <summary>"dresser": the id of the registered IDungeonDresser that dresses this row; empty: the only one registered, else the built-in plain one.</summary>
    public string Dresser = "";
    /// <summary>"chestFiller": the same for IChestFiller.</summary>
    public string ChestFiller = "";
    /// <summary>"pin": the placeholder location name the map pins at this mouth, to be re-pointed to the alias; empty: only the names given to AddPlaceholderPin.</summary>
    public string Pin = "";
    /// <summary>"chestSpacing": metres between extra chests.</summary>
    public float ChestSpacing = DefaultChestSpacing;

    /// <summary>The creature entries as the short string a dungeon's spawners carry ("Lizardman:10,Ettin:4"); empty when the donor's own monsters stay.</summary>
    public string CreatureString => DungeonRules.EncodeEntries(Creatures.Select(c => new DungeonEntry { Key = c.Key, Weight = c.Weight, Fit = c.Fit }));

    /// <summary>True when the row dresses the dungeon (creatures or chests): a client then needs the module (design 8).</summary>
    public bool HasDressing => Creatures.Count > 0 || Chests.Count > 0;

    /// <summary>A copy to change without touching the table's own row (the lists are copied, their entries shared).</summary>
    public DungeonDef Clone()
    {
        var c = (DungeonDef)MemberwiseClone();
        c.Creatures = new List<DungeonCreature>(Creatures);
        c.Chests = new List<DungeonChest>(Chests);
        return c;
    }
}

/// <summary>The "settings" block of a table: each value is null where the file does not say (the default stands), already clamped to its range.</summary>
public sealed class DungeonSettingsBlock
{
    public const float MaxHours = 1000f, MinRespawnMultiplier = 0.01f, MaxRespawnMultiplier = 10f, MaxExtraChestScale = 4f;
    public const int MaxMaxResetsPerTick = 50;

    public float? ResetHours;
    public bool? ResetGameDungeons;
    public float? GameResetHours;
    public bool? SkipUntouched;
    public bool? PauseInDesignMode;
    public float? RespawnMultiplier;
    public float? ExtraChestScale;
    public int? MaxResetsPerTick;

    public bool IsEmpty => !ResetHours.HasValue && !ResetGameDungeons.HasValue && !GameResetHours.HasValue && !SkipUntouched.HasValue && !PauseInDesignMode.HasValue
                           && !RespawnMultiplier.HasValue && !ExtraChestScale.HasValue && !MaxResetsPerTick.HasValue;
}

public sealed class DungeonFile
{
    public const int Version = 1;
    public string World = "";
    public List<DungeonDef> Dungeons = new List<DungeonDef>();
    /// <summary>The top-level "settings" block, or null when the file has none.</summary>
    public DungeonSettingsBlock? Settings;
    /// <summary>A hash of the text, for the log and to tell two tables apart.</summary>
    public uint Revision;

    public DungeonDef? ByName(string? name) =>
        name == null ? null : Dungeons.FirstOrDefault(d => string.Equals(d.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public DungeonDef? ByAlias(string? alias) =>
        alias == null ? null : Dungeons.FirstOrDefault(d => string.Equals(d.Alias, alias, StringComparison.Ordinal));

    /// <summary>
    /// Reads a table. Entries that cannot be used (no name, no donor, an alias or name another entry has) are dropped and named in <paramref name="warnings"/>;
    /// so are creature and chest rows with no class, a level outside 1 to 9 or a weight below one. False only when the text is no table at all. Never throws.
    /// </summary>
    public static bool TryParse(string? json, out DungeonFile? file, out string? error, List<string>? warnings = null)
    {
        file = null;
        error = null;
        JObject? root;
        try
        {
            string text0 = json ?? "";
            if (text0.Length > 0 && text0[0] == '﻿') text0 = text0.Substring(1);
            using (var text = new StringReader(text0))
            using (var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None })
                root = JToken.ReadFrom(reader) as JObject;
            if (root == null) { error = "the file is not a JSON object"; return false; }
        }
        catch (Exception e)
        {
            error = "not valid JSON: " + e.Message;
            return false;
        }
        try
        {
            file = Read(root, json, warnings);
            return true;
        }
        catch (Exception e)
        {
            file = null;
            error = e is DungeonTableVersionException ? e.Message : "the table could not be read: " + e.Message;
            return false;
        }
    }

    private sealed class DungeonTableVersionException : Exception
    {
        public DungeonTableVersionException(string message) : base(message) { }
    }

    private static DungeonFile Read(JObject root, string? json, List<string>? warnings)
    {
        double? versionNumber = Number(root["version"]);
        int version = versionNumber.HasValue && versionNumber.Value == Math.Floor(versionNumber.Value) && Math.Abs(versionNumber.Value) < int.MaxValue ? (int)versionNumber.Value : -1;
        if (version != Version)
            throw new DungeonTableVersionException("version " + (root["version"] == null ? "missing" : (versionNumber.HasValue ? versionNumber.Value.ToString("0.###", CultureInfo.InvariantCulture) : "unreadable")) + ", this plugin reads version " + Version);
        var f = new DungeonFile { World = Str(root["world"]), Revision = DungeonRules.Fnv(json), Settings = ReadSettings(root["settings"], warnings) };
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (root["dungeons"] is JArray list)
            foreach (JToken t in list)
            {
                if (!(t is JObject o)) continue;
                var d = new DungeonDef { Name = Str(o["name"]).Trim(), Donor = Str(o["donor"]).Trim(), Alias = Str(o["alias"]).Trim() };
                if (d.Name.Length == 0) { warnings?.Add("an entry without a name was dropped"); continue; }
                if (d.Donor.Length == 0) { warnings?.Add($"{d.Name}: no donor location, dropped"); continue; }
                if (d.Alias.Length == 0) d.Alias = DungeonRules.DefaultAlias(d.Name);
                if (!aliases.Add(d.Alias)) { warnings?.Add($"{d.Name}: the alias {d.Alias} is another entry's, dropped"); continue; }
                if (!names.Add(d.Name)) { warnings?.Add($"{d.Name}: a second entry of that name, dropped"); continue; }
                if (o["mouth"] is JObject m && Number(m["x"]) is double mx && Number(m["z"]) is double mz)
                {
                    if (Math.Abs(mx) > DungeonDef.MaxMouth || Math.Abs(mz) > DungeonDef.MaxMouth)
                        warnings?.Add($"{d.Name}: the mouth ({mx.ToString(CultureInfo.InvariantCulture)}, {mz.ToString(CultureInfo.InvariantCulture)}) is outside the world, ignored");
                    else
                    {
                        d.HasMouth = true;
                        d.MouthX = (float)mx;
                        d.MouthZ = (float)mz;
                    }
                }
                if (o["creatures"] is JArray cs)
                    foreach (JToken ct in cs)
                    {
                        if (!(ct is JObject c)) continue;
                        string key = Str(c["uo"]).Trim();
                        int w = Int(c["weight"], 1);
                        if (!DungeonRules.IsValidKey(key) || w < 1) { warnings?.Add($"{d.Name}: a creature row ({key}, weight {w}) was dropped"); continue; }
                        float fit = (float)Num(c["fit"], 0);
                        if (fit < 0f || fit > 4f) { warnings?.Add($"{d.Name}: {key}'s fit {fit.ToString(CultureInfo.InvariantCulture)} is outside 0 to 4, ignored"); fit = 0f; }
                        d.Creatures.Add(new DungeonCreature { Key = key, Weight = w, Fit = fit });
                    }
                if (o["chests"] is JArray hs)
                    foreach (JToken ht in hs)
                    {
                        if (!(ht is JObject h)) continue;
                        int level = Int(h["level"], 0), w = Int(h["weight"], 1);
                        if (level < 1 || level > DungeonRules.MaxChestLevel || w < 1) { warnings?.Add($"{d.Name}: a chest row (level {level}, weight {w}) was dropped"); continue; }
                        var chest = new DungeonChest { Level = level, Weight = w };
                        if (h["items"] is JArray its)
                            foreach (JToken it in its)
                            {
                                ChestItem? item = ReadItem(it as JObject, d.Name, level, warnings);
                                if (item != null) chest.Items.Add(item);
                            }
                        d.Chests.Add(chest);
                    }
                float lo = (float)Math.Min(DungeonDef.MaxRespawnMinutes, Num(o["respawnMinMinutes"], 5)), hi = (float)Math.Min(DungeonDef.MaxRespawnMinutes, Num(o["respawnMaxMinutes"], 10));
                if (lo <= 0f) lo = 5f;
                if (hi <= 0f) hi = lo;
                if (hi < lo) { float s = lo; lo = hi; hi = s; }
                d.RespawnMinMinutes = lo;
                d.RespawnMaxMinutes = hi;
                d.Place = o["place"] != null && o["place"]!.Type == JTokenType.Boolean && (bool)o["place"]!;
                d.ChestPrefab = Str(o["chestPrefab"]).Trim();
                d.Dresser = Str(o["dresser"]).Trim();
                d.ChestFiller = Str(o["chestFiller"]).Trim();
                d.Pin = Str(o["pin"]).Trim();
                float r = (float)Num(o["repointRadius"], DungeonDef.DefaultRepointRadius);
                d.RepointRadius = r > 0f ? Math.Min(r, DungeonDef.MaxRepointRadius) : DungeonDef.DefaultRepointRadius;
                float sp = (float)Num(o["chestSpacing"], DungeonDef.DefaultChestSpacing);
                if (o["chestSpacing"] != null && (sp < DungeonDef.MinChestSpacing || sp > DungeonDef.MaxChestSpacing))
                {
                    warnings?.Add($"{d.Name}: chestSpacing {sp.ToString(CultureInfo.InvariantCulture)} is outside {DungeonDef.MinChestSpacing.ToString(CultureInfo.InvariantCulture)} to {DungeonDef.MaxChestSpacing.ToString(CultureInfo.InvariantCulture)}, using {DungeonDef.DefaultChestSpacing.ToString(CultureInfo.InvariantCulture)}");
                    sp = DungeonDef.DefaultChestSpacing;
                }
                d.ChestSpacing = sp;
                f.Dungeons.Add(d);
            }
        return f;
    }

    private static ChestItem? ReadItem(JObject? o, string dungeon, int level, List<string>? warnings)
    {
        if (o == null) return null;
        string item = Str(o["item"]).Trim();
        int min = Int(o["min"], 1), max = Int(o["max"], min < 1 ? 1 : min);
        double chance = Num(o["chance"], 1.0);
        if (item.Length == 0 || min < 1 || max < 1) { warnings?.Add($"{dungeon}: a level {level} chest item ({item}, {min} to {max}) was dropped"); return null; }
        if (max < min) { int s = min; min = max; max = s; }
        if (chance < 0.0 || chance > 1.0) { warnings?.Add($"{dungeon}: {item}'s chance {chance.ToString(CultureInfo.InvariantCulture)} is outside 0 to 1, clamped"); chance = chance < 0.0 ? 0.0 : 1.0; }
        return new ChestItem { Item = item, Min = min, Max = max, Chance = chance };
    }

    private static DungeonSettingsBlock? ReadSettings(JToken? token, List<string>? warnings)
    {
        if (token == null) return null;
        if (!(token is JObject o)) { warnings?.Add("settings: not an object, ignored"); return null; }
        var b = new DungeonSettingsBlock
        {
            ResetHours = Float(o, "resetHours", 0f, DungeonSettingsBlock.MaxHours, warnings),
            ResetGameDungeons = Bool(o, "resetGameDungeons", warnings),
            GameResetHours = Float(o, "gameResetHours", 0f, DungeonSettingsBlock.MaxHours, warnings),
            SkipUntouched = Bool(o, "skipUntouched", warnings),
            PauseInDesignMode = Bool(o, "pauseInDesignMode", warnings),
            RespawnMultiplier = Float(o, "respawnMultiplier", DungeonSettingsBlock.MinRespawnMultiplier, DungeonSettingsBlock.MaxRespawnMultiplier, warnings),
            ExtraChestScale = Float(o, "extraChestScale", 0f, DungeonSettingsBlock.MaxExtraChestScale, warnings),
        };
        double? ticks = Number(o["maxResetsPerTick"]);
        if (o["maxResetsPerTick"] != null && !ticks.HasValue) warnings?.Add("settings: maxResetsPerTick is not a number, ignored");
        else if (ticks.HasValue)
        {
            double clamped = Math.Min(DungeonSettingsBlock.MaxMaxResetsPerTick, Math.Max(1, Math.Round(ticks.Value)));
            if (clamped != ticks.Value) warnings?.Add("settings: maxResetsPerTick " + ticks.Value.ToString(CultureInfo.InvariantCulture) + " is outside 1 to " + DungeonSettingsBlock.MaxMaxResetsPerTick + ", using " + clamped.ToString(CultureInfo.InvariantCulture));
            b.MaxResetsPerTick = (int)clamped;
        }
        return b;
    }

    private static float? Float(JObject o, string name, float min, float max, List<string>? warnings)
    {
        JToken? t = o[name];
        if (t == null) return null;
        double? v = Number(t);
        if (!v.HasValue) { warnings?.Add($"settings: {name} is not a number, ignored"); return null; }
        double c = Math.Min(max, Math.Max(min, v.Value));
        if (c != v.Value) warnings?.Add($"settings: {name} {v.Value.ToString(CultureInfo.InvariantCulture)} is outside {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}, using {c.ToString(CultureInfo.InvariantCulture)}");
        return (float)c;
    }

    private static bool? Bool(JObject o, string name, List<string>? warnings)
    {
        JToken? t = o[name];
        if (t == null) return null;
        if (t.Type == JTokenType.Boolean) return (bool)t;
        warnings?.Add($"settings: {name} is not true or false, ignored");
        return null;
    }

    private static string Str(JToken? t) => t == null || t.Type != JTokenType.String ? "" : (string?)t ?? "";

    /// <summary>A JSON number as a finite double; null for anything else (a string, null, NaN, Infinity, a number too big for a double).</summary>
    private static double? Number(JToken? t)
    {
        if (t == null || (t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) return null;
        try
        {
            double v = Convert.ToDouble(((JValue)t).Value, CultureInfo.InvariantCulture);
            return double.IsNaN(v) || double.IsInfinity(v) ? (double?)null : v;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int Int(JToken? t, int fallback)
    {
        double? v = Number(t);
        if (!v.HasValue) return fallback;
        double r = Math.Round(v.Value);
        return r > int.MaxValue || r < int.MinValue ? fallback : (int)r;
    }

    private static double Num(JToken? t, double fallback = 0) => Number(t) ?? fallback;
}
