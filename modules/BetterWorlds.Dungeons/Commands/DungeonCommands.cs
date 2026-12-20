// Ported from VALtima Online Dungeons/DungeonCommands.cs (list, status, reset, reload; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 5.1, 7.1.
// bw_dungeon, registered through the Director's MapsConsole (an admin's command runs on the machine that has the world, so the server's own state is read here and VALtima's
// client-to-server wrapper is not needed). The words are parsed by the pure ResetEngineRules.Parse (tested offline); this file answers.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Dungeons.Rules;
using BetterWorlds.Locations.Core;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonCommands
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const int ListLimit = 40;

    internal static void Register() =>
        MapsConsole.Register("bw_dungeon", "Dungeons: " + ResetEngineRules.Usage + " (\"bw_dungeon help\" for more; reset keeps tombstones, never runs over a player)", Run);

    private static void Run(string[] words, Action<string> say)
    {
        foreach (string line in Answer(words)) say(line);
    }

    /// <summary>The answer to one command, a line each (also what the server smoke calls).</summary>
    internal static List<string> Answer(string[] words)
    {
        var lines = new List<string>();
        CommandLine c = ResetEngineRules.Parse(words);
        if (c.Error != null)
        {
            lines.Add(c.Error);
            lines.Add("usage: " + ResetEngineRules.Usage);
            return lines;
        }
        if (c.Verb == "help")
        {
            lines.Add("bw_dungeon: " + ResetEngineRules.Usage);
            lines.Add("<id> is a table name (Despise) or a game dungeon's location and zone (Crypt3@-512,140); the start of one is enough when only one fits.");
            lines.Add("reset: now, never with a player inside, tombstones and characters stay. A plain reset also waits for the mouth to be clear and for the game's resets to be on; force skips those two. due: the ones the clock would reset now (" + ResetEngineRules.AdminDueBatch + " at a time).");
            lines.Add("clock <id> now restarts its clock; clock <id> <hours> sets it to \"built <hours> ago\". nearest takes a place: nearest <x> <z> (a console on a dedicated server has no position of its own).");
            lines.Add("To rebuild a zone from scratch (ground, biome, tombstones too) use bw_zonesreset dungeons|crypts.");
            return lines;
        }
        if (!DungeonServer.IsServer(out string why))
        {
            lines.Add("bw_dungeon: " + why);
            return lines;
        }
        try
        {
            switch (c.Verb)
            {
                case "list": DoList(c, lines); break;
                case "status": DoStatus(c, lines); break;
                case "reset": DoReset(c, lines); break;
                case "clock": DoClock(c, lines); break;
                case "pause":
                    DungeonReset.Paused = true;
                    lines.Add("the reset clock is paused for this session (bw_dungeon resume); admin resets still work");
                    break;
                case "resume":
                    DungeonReset.Paused = false;
                    lines.Add("the reset clock runs again");
                    break;
                case "reload": DoReload(lines); break;
                case "place": DoPlace(c, lines); break;
                case "report": DoReport(lines); break;
            }
        }
        catch (Exception e)
        {
            DungeonLog.Error("bw_dungeon " + c.Verb + " threw: " + e);
            lines.Add("bw_dungeon " + c.Verb + " failed: " + e.GetType().Name + ": " + e.Message);
        }
        return lines;
    }

    // ---------------------------------------------------------------- finding a dungeon

    // The place "nearest" and "near" measure from: the one the words give, else the local player (single player, a host), else the only connected player.
    private static Vector3? Reference(CommandLine c)
    {
        if (c.X.HasValue && c.Z.HasValue) return new Vector3(c.X.Value, 0f, c.Z.Value);
        if (Player.m_localPlayer != null) return Player.m_localPlayer.transform.position;
        List<Vector3> players = DungeonReset.Players();
        return players.Count == 1 ? players[0] : (Vector3?)null;
    }

    private static DungeonInfo? Pick(CommandLine c, List<string> lines)
    {
        if (DungeonApi.All.Count == 0)
        {
            lines.Add("no dungeon is known in this world yet" + (DungeonApi.IsReady ? "" : " (the first look at the world is not done)"));
            return null;
        }
        if (c.Target.Length == 0 || c.Target.Equals("nearest", StringComparison.OrdinalIgnoreCase))
        {
            Vector3? at = Reference(c);
            if (!at.HasValue)
            {
                lines.Add("nearest needs a place here: bw_dungeon " + c.Verb + " nearest <x> <z>");
                return null;
            }
            return DungeonApi.Nearest(at.Value);
        }
        DungeonInfo? d = DungeonApi.Find(c.Target);
        if (d == null) lines.Add($"no single dungeon is called \"{c.Target}\" (bw_dungeon list shows them)");
        return d;
    }

    // ---------------------------------------------------------------- list and status

    internal static string ClockText(DungeonInfo d)
    {
        DungeonSettings s = DungeonApi.Settings;
        bool table = d.Kind == DungeonKind.Table;
        double hours = table ? s.ResetHours : s.GameResetHours;
        if (!ResetEngineRules.KindEnabled(table, s.ResetGameDungeons)) return "resets off";
        if (hours <= 0) return "no clock";
        long now = ZNet.instance.GetTime().Ticks;
        return $"due in {DungeonRules.HoursLeft(now, d.BuiltTicks, hours):0.00} h of {hours:0.##}";
    }

    private static string Describe(DungeonInfo d, List<Vector3> players)
    {
        long now = ZNet.instance.GetTime().Ticks;
        bool inside = false, mouth = false;
        foreach (Vector3 p in players)
        {
            if (DungeonRules.Inside(d.Interior, p.x, p.y, p.z, DungeonRules.OccupancyPadXZ, DungeonRules.PadY)) inside = true;
            if (ZoneSystem.GetZone(p) == d.Zone) mouth = true;
        }
        return string.Format(Inv, "{0} [{1}] zone {2},{3} at ({4:0}, {5:0}): built {6:0.00} h ago, {7}, {8} reset(s), {9}{10}{11}",
            d.Id, d.Kind == DungeonKind.Table ? "table" : "game", d.Zone.x, d.Zone.y, d.Entrance.x, d.Entrance.z,
            d.BuiltTicks > 0 ? (now - d.BuiltTicks) / (double)DungeonRules.TicksPerHour : 0d, ClockText(d), d.Resets, d.Touched ? "touched" : "untouched",
            inside ? "; a player is INSIDE" : mouth ? "; a player is at the mouth" : "", d.State == DungeonState.Resetting ? "; RESETTING" : "");
    }

    private static void DoList(CommandLine c, List<string> lines)
    {
        IReadOnlyList<DungeonInfo> all = DungeonApi.All;
        Vector3? at = Reference(c);
        var list = new List<DungeonInfo>();
        foreach (DungeonInfo d in all)
        {
            if (c.Filter == "table" && d.Kind != DungeonKind.Table) continue;
            if (c.Filter == "game" && d.Kind != DungeonKind.Game) continue;
            list.Add(d);
        }
        if (c.Filter == "near" && !at.HasValue)
        {
            lines.Add("near needs a place here: bw_dungeon list near <x> <z>");
            return;
        }
        float Sqr(DungeonInfo d) => at.HasValue ? (d.Entrance.x - at.Value.x) * (d.Entrance.x - at.Value.x) + (d.Entrance.z - at.Value.z) * (d.Entrance.z - at.Value.z) : 0f;
        list.Sort((a, b) =>
        {
            if (c.Filter != "near" && a.Kind != b.Kind) return a.Kind == DungeonKind.Table ? -1 : 1;
            int n = Sqr(a).CompareTo(Sqr(b));
            return n != 0 ? n : string.CompareOrdinal(a.Id, b.Id);
        });
        DungeonSettings s = DungeonApi.Settings;
        int table = 0;
        foreach (DungeonInfo d in all) if (d.Kind == DungeonKind.Table) table++;
        lines.Add($"{all.Count} dungeon(s) known ({table} of the table, {all.Count - table} the game's own); the table's reset {(s.ResetHours > 0 ? "every " + s.ResetHours.ToString("0.##", Inv) + " h" : "never")}, " +
                  $"the game's {(!s.ResetGameDungeons ? "OFF" : s.GameResetHours > 0 ? "every " + s.GameResetHours.ToString("0.##", Inv) + " h" : "never")}; clock: " +
                  (DungeonReset.Paused ? "PAUSED" : DungeonReset.LastBlock == TickBlock.None ? "running" : "waiting (" + DungeonReset.LastBlock + ")") +
                  $"; {DungeonReset.LastCandidates} due now; {DungeonReset.TotalResets} reset(s), {DungeonReset.TotalRollbacks} rolled back this session");
        List<Vector3> players = DungeonReset.Players();
        for (int i = 0; i < list.Count && i < ListLimit; i++) lines.Add("  " + Describe(list[i], players));
        if (list.Count > ListLimit) lines.Add($"  ... and {list.Count - ListLimit} more (bw_dungeon status <id> for one; list near <x> <z>, list table, list game narrow it)");
    }

    private static void DoStatus(CommandLine c, List<string> lines)
    {
        DungeonInfo? d = Pick(c, lines);
        if (d == null) return;
        lines.Add(Describe(d, DungeonReset.Players()));
        lines.Add($"  state {d.State}; box {d.Interior}; seed {d.Seed}; location {d.Location}; donor {d.Donor}");
        double since = DungeonReset.SecondsSinceInside(d.Zone, out bool insideNow);
        lines.Add("  " + (insideNow ? "somebody is inside" : double.IsInfinity(since) ? "nobody has been seen inside since this session began" : $"last seen inside {since:0} s ago (the clock waits {DungeonCfg.Grace:0} s)") +
                  (DungeonReset.IsResettingNow(d.Zone) ? "; being reset now" : "") + (DungeonReset.BackoffSeconds(d.Zone) > 0 ? $"; the clock will not try it for {DungeonReset.BackoffSeconds(d.Zone) / 60d:0.#} min (its last reset failed or was rolled back)" : "") + (DungeonReset.SurvivorsAt(d.Zone) > 0 ? $"; {DungeonReset.SurvivorsAt(d.Zone)} ZDO(s) of its old interior survived their destroy" : ""));
        int spawners = 0, chests = 0, extra = 0;
        foreach (ZDO z in DungeonGhost.ZoneObjects(d.Zone))
        {
            Vector3 p = z.GetPosition();
            if (!DungeonRules.Inside(d.Interior, p.x, p.y, p.z, DungeonRules.PadXZ, DungeonRules.PadY)) continue;
            if (z.GetString(DungeonKeys.EntriesHash, "").Length > 0) spawners++;
            if (z.GetInt(DungeonKeys.ChestLevelHash, 0) > 0) chests++;
            if (z.GetInt(DungeonKeys.ExtraChestHash, 0) == 1) extra++;
        }
        lines.Add($"  dressed: {spawners} spawner(s) with the table's entries, {chests} chest(s) with a level ({extra} placed by the engine)");
    }

    // ---------------------------------------------------------------- reset and clock

    private static void DoReset(CommandLine c, List<string> lines)
    {
        if (c.Target.Equals("due", StringComparison.OrdinalIgnoreCase))
        {
            List<DungeonRec> due = DungeonReset.DueRecords();
            if (due.Count == 0) { lines.Add("nothing is due"); return; }
            int n = Math.Min(due.Count, ResetEngineRules.AdminDueBatch);
            for (int i = 0; i < n; i++) Say(DungeonApi.Reset(DungeonTag.InfoOf(due[i]), ResetMode.Clock), lines);
            if (due.Count > n) lines.Add($"{due.Count - n} more are due: run it again");
            return;
        }
        DungeonInfo? d = Pick(c, lines);
        if (d == null) return;
        Say(DungeonApi.Reset(d, c.Force ? ResetMode.Forced : ResetMode.Admin), lines);
    }

    private static void Say(ResetOutcome o, List<string> lines) => lines.Add($"{o.Dungeon.Id}: {o.Verdict}: {o.Message}");

    private static void DoClock(CommandLine c, List<string> lines)
    {
        DungeonInfo? d = Pick(c, lines);
        if (d == null) return;
        DungeonRec? rec = DungeonTag.RecAt(d.Zone);
        if (rec == null) { lines.Add(d.Id + ": no longer in the registry"); return; }
        lines.Add(DungeonReset.SetClock(rec, c.Now, c.Hours));
    }

    // ---------------------------------------------------------------- reload, place, report

    private static void DoReload(List<string> lines)
    {
        DungeonApi.ReloadTable();
        DungeonTableView t = DungeonApi.Table;
        lines.Add(t.HasTable ? $"the table is read again: {t.Rows.Count} dungeon(s) from {t.Source}; the aliases are registered and placement runs on the next look ({DungeonSites.Installs.Count} install(s) waiting)"
                             : "no dungeon table could be read" + (t.Error != null ? " (" + t.Error + ")" : ""));
        foreach (string w in t.Warnings) lines.Add("  warning: " + w);
    }

    private static void DoPlace(CommandLine c, List<string> lines)
    {
        PlaceResult r = DungeonApi.Place(new PlaceRequest { Name = c.Name, Donor = c.Donor, X = c.X ?? 0f, Z = c.Z ?? 0f, Persist = c.Persist });
        lines.Add($"{c.Name}: {r.Status}: {r.Message}");
    }

    // The placement report (design 5.1): each member of @dungeons, and the registry totals.
    private static void DoReport(List<string> lines)
    {
        ZoneSystem zs = ZoneSystem.instance;
        IReadOnlyList<string>? members = LocationApi.GroupMembers("@dungeons");
        if (zs == null || members == null)
        {
            lines.Add("the @dungeons group or the zone system is not available");
            return;
        }
        var generated = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (DungeonInfo d in DungeonApi.All)
        {
            generated.TryGetValue(d.Donor, out int n);
            generated[d.Donor] = n + 1;
        }
        lines.Add($"placement of the {members.Count} @dungeons member(s) (the quantity is what Locations asks the game for, scaled; instances are what the game placed):");
        int warnings = 0;
        foreach (string name in members)
        {
            bool kept = LocationApi.IsDefaultPlacementKept(name);
            ZoneSystem.ZoneLocation? loc = DungeonSites.Location(zs, name);
            int quantity = loc != null ? loc.m_quantity : 0;
            int registered = LocationApi.FindInstances(n => n == name).Count, placed = LocationApi.FindInstances(n => n == name, true).Count;
            generated.TryGetValue(name, out int withInterior);
            bool unmanaged = Array.IndexOf(ResetEngineRules.NoGenerator, name) >= 0;
            var sb = new StringBuilder();
            sb.Append("  ").Append(name).Append(": ").Append(kept ? "kept" : "skipped").Append(", quantity ").Append(quantity).Append(", ").Append(registered).Append(" instance(s), ")
              .Append(placed).Append(" placed");
            if (unmanaged) sb.Append(", no generator: not managed (no interior to reset)");
            else sb.Append(", ").Append(withInterior).Append(" with an interior in the registry");
            if (kept && loc == null) { sb.Append("  WARNING: kept, but no such location is registered (a misspelt keep?)"); warnings++; }
            else if (kept && quantity <= 0) { sb.Append("  WARNING: kept, but its quantity is 0"); warnings++; }
            else if (kept && registered == 0) { sb.Append("  WARNING: kept, but the world has no instance of it"); warnings++; }
            lines.Add(sb.ToString());
        }
        IReadOnlyList<DungeonInfo> all = DungeonApi.All;
        int table = 0;
        foreach (DungeonInfo d in all) if (d.Kind == DungeonKind.Table) table++;
        lines.Add($"registry: {all.Count} dungeon(s) ({table} of the table, {all.Count - table} the game's own); {DungeonTag.Adopted} adopted at start, {DungeonTag.Untraceable} untraceable (left alone); " +
                  $"{DungeonReset.TotalResets} reset(s) and {DungeonReset.TotalRollbacks} rollback(s) this session" + (warnings > 0 ? $"; {warnings} warning(s) above" : ""));
    }
}
