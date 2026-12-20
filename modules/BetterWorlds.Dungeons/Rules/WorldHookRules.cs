// New for BetterWorlds (DUNGEONS-DESIGN.md 4.5, 5.3, 5.6, 6): the pure parts of the world hooks, so the offline harness holds them: the reconcile of the table's rows against the
// facts of the world, the context stack of the SpawnLocation patch, the one-time key migration from VALtima's build, and the table-file edit "Place ... Persist" makes.

using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Dungeons.Rules;

// ---------------------------------------------------------------- reconcile (design 5.6)

/// <summary>What the game says about one row at its mouth. Zone numbers are the game's zone ids (Vector2s x and y).</summary>
public readonly struct PlacementFacts
{
    /// <summary>The name of the location instance within the row's re-point radius that matters to the row: its own alias, or a placeholder pin (null: none).</summary>
    public readonly string? NearName;
    public readonly int ZoneX, ZoneZ;
    /// <summary>The target zone is generated, or the instance there is already placed (then a re-point is an install).</summary>
    public readonly bool Generated;
    /// <summary>The mouth's zone holds a location instance of another name.</summary>
    public readonly bool ZoneHasLocation;
    /// <summary>Why the zone is protected (baked town data, player builds, a tombstone); null when it is not.</summary>
    public readonly string? ProtectedText;

    public PlacementFacts(string? nearName, int zoneX, int zoneZ, bool generated, bool zoneHasLocation, string? protectedText)
    {
        NearName = nearName; ZoneX = zoneX; ZoneZ = zoneZ; Generated = generated; ZoneHasLocation = zoneHasLocation; ProtectedText = protectedText;
    }
}

public readonly struct ReconcileItem
{
    public readonly DungeonDef Row;
    public readonly PlacementFacts Facts;
    public readonly PlacementPlan Plan;

    public ReconcileItem(DungeonDef row, PlacementFacts facts, PlacementPlan plan)
    {
        Row = row; Facts = facts; Plan = plan;
    }
}

public static class ReconcilePlanner
{
    /// <summary>
    /// "For each table row: is there an instance named the alias near the mouth? If not, do mode re-point or place again" (design 5.6). Idempotent by construction: the facts
    /// of a world where the plan was carried out say <see cref="PlacementAction.AlreadyThere"/>. Never throws; a facts callback that throws gives a Refuse for that row.
    /// </summary>
    public static List<ReconcileItem> Plan(IReadOnlyList<DungeonDef>? rows, Func<DungeonDef, PlacementFacts> facts, IReadOnlyCollection<string>? placeholders, bool allowGenerated = true)
    {
        var list = new List<ReconcileItem>();
        if (rows == null) return list;
        foreach (DungeonDef row in rows)
        {
            if (row == null) continue;
            PlacementFacts f;
            try
            {
                f = facts(row);
            }
            catch (Exception e)
            {
                list.Add(new ReconcileItem(row, default, new PlacementPlan(PlacementAction.Refuse, row.Name + ": the world could not be asked (" + e.GetType().Name + ")")));
                continue;
            }
            list.Add(new ReconcileItem(row, f, PlacementPlanner.PlanPlacement(f.Generated, f.ZoneHasLocation, f.NearName, f.ProtectedText, row, placeholders, allowGenerated)));
        }
        return list;
    }
}

// ---------------------------------------------------------------- the SpawnLocation context stack (design 6, patch 4)

/// <summary>
/// A stack whose pop is by identity: the prefix pushes, the finalizer pops what it pushed (its __state), so a prefix that did not run (another patch skipped it) or a spawn that threw
/// never leaves a context for the next spawn, and a finalizer never pops somebody else's.
/// </summary>
public sealed class ContextStack<T> where T : class
{
    private readonly List<T> items = new List<T>();

    public int Count => items.Count;
    public T? Current => items.Count > 0 ? items[items.Count - 1] : null;

    public void Push(T item)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        items.Add(item);
    }

    /// <summary>Removes <paramref name="item"/> and anything pushed above it (a nested spawn whose finalizer never ran). False when it is not on the stack.</summary>
    public bool Pop(T? item)
    {
        if (item == null) return false;
        int at = items.LastIndexOf(item);
        if (at < 0) return false;
        items.RemoveRange(at, items.Count - at);
        return true;
    }

    public void Clear() => items.Clear();
}

// ---------------------------------------------------------------- adoption and the migration from VALtima's keys (design 3.4, 4.5)

public static class DungeonMigration
{
    /// <summary>The kind of value a key holds.</summary>
    public enum Kind { Text, Int, Long, Vec3, Quat }

    public readonly struct Pair
    {
        public readonly string Old, New;
        public readonly Kind Kind;

        public Pair(string oldName, string newName, Kind kind)
        {
            Old = oldName; New = newName; Kind = kind;
        }
    }

    /// <summary>The generator keys VALtima's build wrote (never staged to a real world, only to test copies) and the bw_dg key each becomes. VALtima_DgUo (1 table, 0 the game's own) becomes bw_dg_tbl.</summary>
    public static readonly IReadOnlyList<Pair> GeneratorKeys = new[]
    {
        new Pair("VALtima_Dg", DungeonKeyNames.Name, Kind.Text),
        new Pair("VALtima_DgLoc", DungeonKeyNames.Location, Kind.Text),
        new Pair("VALtima_DgUo", DungeonKeyNames.Table, Kind.Int),
        new Pair("VALtima_DgReset", DungeonKeyNames.Reset, Kind.Long),
        new Pair("VALtima_DgResets", DungeonKeyNames.Resets, Kind.Int),
        new Pair("VALtima_DgC", DungeonKeyNames.Center, Kind.Vec3),
        new Pair("VALtima_DgS", DungeonKeyNames.Size, Kind.Vec3),
        new Pair("VALtima_DgLp", DungeonKeyNames.LocPos, Kind.Vec3),
        new Pair("VALtima_DgLr", DungeonKeyNames.LocRot, Kind.Quat),
        new Pair("VALtima_DgLs", DungeonKeyNames.LocSeed, Kind.Int),
        new Pair("VALtima_DgSeed", DungeonKeyNames.Seed, Kind.Int),
        new Pair("VALtima_DgRooms", DungeonKeyNames.Rooms, Kind.Int),
    };

    /// <summary>
    /// The y of the interior box's centre for a generator found without a tag: DungeonGenerator.Generate sets m_zoneCenter.y = position.y - m_originalPosition.y, where the original position is
    /// the generator's local position inside its location prefab when that uses a custom interior transform, else zero.
    /// </summary>
    public static float BoxCenterY(float generatorY, float originalLocalY) => generatorY - originalLocalY;
}

// ---------------------------------------------------------------- the table file edit that Place(... Persist: true) makes (design 5.6)

public static class DungeonTableEdit
{
    /// <summary>
    /// Adds or updates one row of the table text: <c>name</c> (matched without regard to case), <c>alias</c>, <c>donor</c>, <c>mouth</c>, <c>place: true</c>, and the seam ids when given. Every other
    /// row and every other field of the row, known or not, stays as it was. <paramref name="existingJson"/> null or blank starts a new table (version 1). False (and the reason) when the text
    /// is not a table: the caller must not overwrite it.
    /// </summary>
    public static bool Upsert(string? existingJson, string name, string alias, string donor, float x, float z, string? dresser, string? chestFiller, out string text, out string? error)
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
        if (!(root["dungeons"] is JArray rows))
        {
            if (root["dungeons"] != null) { error = "the table file's \"dungeons\" is not a list, so it was not changed"; return false; }
            rows = new JArray();
            root["dungeons"] = rows;
        }
        JObject? row = null;
        foreach (JToken t in rows)
            if (t is JObject o && string.Equals(((string?)o["name"])?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) { row = o; break; }
        if (row == null)
        {
            row = new JObject();
            rows.Add(row);
        }
        row["name"] = name.Trim();
        row["alias"] = alias;
        row["donor"] = donor;
        row["mouth"] = new JObject { ["x"] = Math.Round(x, 1), ["z"] = Math.Round(z, 1) };
        row["place"] = true;
        if (!string.IsNullOrWhiteSpace(dresser)) row["dresser"] = dresser;
        if (!string.IsNullOrWhiteSpace(chestFiller)) row["chestFiller"] = chestFiller;
        text = root.ToString(Formatting.Indented);
        return true;
    }
}
