// New for BetterWorlds (DUNGEONS-DESIGN.md 4.2 to 4.4, 4.8, 7.1; ported in part from VALtima Online Dungeons/DungeonReset.cs, build 510a91b0, 2026-10-18), by Wubarrk.
// The pure decisions of the reset engine, so the offline harness holds them: whether the tick may run, who is inside and for how long, what a reset keeps, whether the rebuilt interior may
// replace the old one, which location to build from, how many resets one tick spends, what the Director's zone rule says, and the words of bw_dungeon. The game side is Core/DungeonReset.cs
// and Commands/DungeonCommands.cs. Everything here is internal: the public surface is the API's, and the golden file lists it.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>Why the reset evaluation does nothing this tick (design 4.2): the poll is not held back by any of these but the first two.</summary>
internal enum TickBlock
{
    None,
    /// <summary>The module is switched off or inert.</summary>
    Off,
    /// <summary>The world is not up on this machine (no ZNet / ZDOMan / ZNetScene / locations / ObjectDB / WorldGenerator).</summary>
    NotReady,
    /// <summary>"bw_dungeon pause" for this session.</summary>
    Paused,
    /// <summary>Design mode is active and the setting PauseInDesignMode holds.</summary>
    DesignMode,
    /// <summary>The Director's ZoneRegenerator is working: it rebuilds zones, so nothing here resets meanwhile.</summary>
    DirectorBusy,
    /// <summary>A placement install or the removal of an old interior is still going.</summary>
    WorkInFlight,
}

/// <summary>What a reset does with a zone's object, decided from its place and its kind.</summary>
internal enum InteriorFate { Outside, Kept, Doomed }

/// <summary>What the spawn of the rebuilt interior means for the reset (design 4.4 steps 3 and 4).</summary>
internal enum SpawnVerdict
{
    /// <summary>The same rooms: destroy the old interior.</summary>
    Proceed,
    /// <summary>The rooms differ but nothing is kept: destroy the old interior, the new layout stands (the caller logs it).</summary>
    ProceedLayoutChanged,
    /// <summary>The spawn threw: destroy what it made, the old interior stays.</summary>
    SpawnFailed,
    /// <summary>The spawn made no dungeon generator: destroy what it made, the old interior stays.</summary>
    NoGenerator,
    /// <summary>The new generator carries no tag (the Generate patch is not applied): destroy what it made, the old interior stays.</summary>
    NotTagged,
    /// <summary>The rooms differ and something is kept: it would end up inside rock; destroy what was made, the old interior stays.</summary>
    Rollback,
}

/// <summary>Who has been inside which dungeon, in real seconds: the 2 s occupancy poll's memory (design 4.2). A key is any stable number for a dungeon (its zone).</summary>
internal sealed class OccupancyBook
{
    private sealed class Entry
    {
        internal bool Inside;
        internal double LastInside;
    }

    private readonly Dictionary<long, Entry> entries = new Dictionary<long, Entry>();

    internal static long ZoneKey(int x, int z) => ((long)x << 32) ^ (uint)z;

    /// <summary>
    /// One poll: <paramref name="insideNow"/> are the dungeons somebody is in at <paramref name="now"/>. Returns the ones that were not inside at the poll before (a player came in): they are
    /// "touched". A dungeon not in the list is no longer inside; the time it was last seen stays.
    /// </summary>
    internal List<long> Poll(IEnumerable<long> insideNow, double now)
    {
        var entered = new List<long>();
        var current = new HashSet<long>(insideNow);
        foreach (KeyValuePair<long, Entry> kv in entries)
            if (kv.Value.Inside && !current.Contains(kv.Key)) kv.Value.Inside = false;
        foreach (long k in current)
        {
            if (!entries.TryGetValue(k, out Entry? e)) entries[k] = e = new Entry();
            if (!e.Inside) entered.Add(k);
            e.Inside = true;
            e.LastInside = now;
        }
        return entered;
    }

    internal bool InsideNow(long key) => entries.TryGetValue(key, out Entry? e) && e.Inside;

    /// <summary>Real seconds since somebody was seen inside: 0 while somebody is, infinity when nobody ever was.</summary>
    internal double SecondsSinceInside(long key, double now)
    {
        if (!entries.TryGetValue(key, out Entry? e)) return double.PositiveInfinity;
        return e.Inside ? 0d : Math.Max(0d, now - e.LastInside);
    }

    internal void Forget(long key) => entries.Remove(key);

    internal void Clear() => entries.Clear();

    internal int Count => entries.Count;
}

/// <summary>The words of bw_dungeon, parsed (design 7.1). Pure: no game state is consulted.</summary>
internal sealed class CommandLine
{
    internal string Verb = "help";
    /// <summary>list: "all" (default), "table", "game" or "near".</summary>
    internal string Filter = "all";
    /// <summary>An id, a prefix of one, "nearest" or "due".</summary>
    internal string Target = "";
    internal bool Force, Persist;
    /// <summary>clock: true for "now".</summary>
    internal bool Now;
    /// <summary>clock: hours back from now (0 or more).</summary>
    internal double Hours;
    /// <summary>The place given for "nearest"/"near" (or place's coordinates), when the words carry one.</summary>
    internal float? X, Z;
    /// <summary>place: the new dungeon's name and its vanilla donor.</summary>
    internal string Name = "", Donor = "";
    /// <summary>Set when the words do not make a command: what is wrong.</summary>
    internal string? Error;
}

internal static class ResetEngineRules
{
    /// <summary>The zone rule's text for a zone whose interior is being reset or removed (design 4.8).</summary>
    internal const string ProtectionText = "a dungeon reset or install is in progress";

    /// <summary>Admin "reset due" resets at most this many per command (each is one synchronous spawn).</summary>
    internal const int AdminDueBatch = 3;

    /// <summary>The most dungeons one tick tries beyond its budget (vetoed or refused ones cost no budget, but are not tried without end).</summary>
    internal const int MaxSkipsPerTick = 16;

    /// <summary>Locations of the game that have no dungeon generator: unmanaged by construction (design 1.2, Q3); the report says so.</summary>
    internal static readonly string[] NoGenerator = { "TrollCave02", "BearCave" };

    // ---------------------------------------------------------------- the gate

    /// <summary>The poll runs when the module is on and the world is up (it is held back by nothing else).</summary>
    internal static bool PollAllowed(bool moduleOn, bool worldUp) => moduleOn && worldUp;

    /// <summary>Whether the reset evaluation may run this tick, and if not why not (design 4.2; checked in this order).</summary>
    internal static TickBlock Gate(bool moduleOn, bool worldUp, bool paused, bool designActive, bool pauseInDesign, bool directorBusy, bool workInFlight)
    {
        if (!moduleOn) return TickBlock.Off;
        if (!worldUp) return TickBlock.NotReady;
        if (paused) return TickBlock.Paused;
        if (designActive && pauseInDesign) return TickBlock.DesignMode;
        if (directorBusy) return TickBlock.DirectorBusy;
        if (workInFlight) return TickBlock.WorkInFlight;
        return TickBlock.None;
    }

    /// <summary>The evaluation interval: the configured seconds, never below the minimum (and the minimum for a value that is no number).</summary>
    internal static float Interval(float configured, float minimum = DungeonRules.MinTickSeconds) =>
        float.IsNaN(configured) || configured < minimum ? minimum : configured;

    /// <summary>Whether a dungeon of this kind has its resets on: the table's always (hours 0 is "no clock"), the game's own by their switch.</summary>
    internal static bool KindEnabled(bool isTable, bool resetGameDungeons) => isTable || resetGameDungeons;

    // ---------------------------------------------------------------- one dungeon

    /// <summary>
    /// The verdict for one reset at the moment it would start, from facts read now. A clock reset needs nobody inside and nobody seen inside for the grace (<paramref name="graceOk"/>); an
    /// admin's plain reset needs nobody inside and the mouth clear; a forced one needs nobody inside. Nothing resets over a player (<see cref="DungeonRules.Decide"/>).
    /// </summary>
    internal static ResetVerdict Judge(ResetMode mode, bool due, bool kindEnabled, bool insideNow, bool graceOk, bool playersInZone)
    {
        bool admin = mode != ResetMode.Clock;
        bool inside = insideNow || (!admin && !graceOk);
        return DungeonRules.Decide(due, kindEnabled, inside, playersInZone, admin, mode == ResetMode.Forced);
    }

    /// <summary>What the reset does with an object of the zone (design 4.4 step 1): outside the box (or under the interior height) it is never touched; a tombstone, a player's character or what a keep rule accepts stays; the rest goes.</summary>
    internal static InteriorFate Classify(Box box, float x, float y, float z, bool isTombstone, bool isPlayer, bool keptByRule, bool playerOwned = false)
    {
        if (!DungeonRules.Inside(box, x, y, z, DungeonRules.PadXZ, DungeonRules.PadY)) return InteriorFate.Outside;
        if (keptByRule || playerOwned || DungeonRules.KeepOnReset(isTombstone ? DungeonRules.TombstonePrefab : "", isPlayer)) return InteriorFate.Kept;
        return InteriorFate.Doomed;
    }

    /// <summary>
    /// M1: what a player owns inside a dungeon, by the Director's regenerator's own rule (ZoneRegenerator.KindOf): a ZDO with a creator (Piece.SetCreator is called only by
    /// Player.PlacePiece: a chest with items, a bed, a portal) or a tamed creature. A reset keeps it.
    /// </summary>
    internal static bool PlayerOwned(long creator, bool tamed) => creator != 0L || tamed;

    /// <summary>H1: the candidates that are not waiting out a back-off, in the same order. A waiting dungeon is dropped before the budget is spent, so it costs nothing and starves nobody.</summary>
    internal static List<int> Eligible(IReadOnlyList<int> ordered, Func<int, bool> backedOff)
    {
        var list = new List<int>(ordered.Count);
        foreach (int i in ordered)
            if (!backedOff(i)) list.Add(i);
        return list;
    }

    /// <summary>H1: whether a clock attempt puts the dungeon on a back-off: it spawned (the budget was spent, a whole interior was generated) and the reset did not stand (a rollback, a failed spawn, no generator, no tag, a throw). A refusal before the spawn costs nothing and is not penalised; a reset that stood clears the back-off.</summary>
    internal static bool BacksOff(bool spawned, ResetVerdict v) => spawned && v != ResetVerdict.Reset;

    /// <summary>An object the spawn made on the surface (a second mouth, a second LocationProxy): the old ones stand, so these go (design 4.4 step 5).</summary>
    internal static bool IsSurfaceDuplicate(float y) => y < DungeonRules.InteriorMinY;

    /// <summary>The ZoneLocation to build from: the recorded one, else the donor when the alias is gone (a table dungeon is then rebuilt undressed); null when neither is registered.</summary>
    internal static string? PickLocation(string? recorded, string? donor, Func<string, bool> registered, out bool usedDonor)
    {
        usedDonor = false;
        if (!string.IsNullOrEmpty(recorded) && registered(recorded!)) return recorded;
        if (!string.IsNullOrEmpty(donor) && registered(donor!))
        {
            usedDonor = true;
            return donor;
        }
        return null;
    }

    /// <summary>Whether the rebuilt interior may replace the old one (design 4.4 steps 3 and 4), with the sentence for the log.</summary>
    internal static SpawnVerdict JudgeSpawn(bool spawnThrew, bool generatorMade, bool tagged, uint roomsBefore, uint roomsAfter, int keptCount, out string message)
    {
        message = "";
        if (spawnThrew) { message = "the spawn failed; the old interior stays"; return SpawnVerdict.SpawnFailed; }
        if (!generatorMade) { message = "the spawn made no dungeon generator; the old interior stays"; return SpawnVerdict.NoGenerator; }
        if (!tagged) { message = "the rebuilt interior carries no tag (the Generate patch is not applied); the old interior stays"; return SpawnVerdict.NotTagged; }
        RollbackPlan plan = ResetPlanner.PlanRollback(roomsBefore, roomsAfter, keptCount);
        message = plan.Message;
        if (plan.Rollback) return SpawnVerdict.Rollback;
        return plan.RoomsIdentical ? SpawnVerdict.Proceed : SpawnVerdict.ProceedLayoutChanged;
    }

    /// <summary>True when the old interior stays and what the spawn made is destroyed.</summary>
    internal static bool KeepsOld(SpawnVerdict v) => v != SpawnVerdict.Proceed && v != SpawnVerdict.ProceedLayoutChanged;

    // ---------------------------------------------------------------- the tick

    /// <summary>
    /// Tries the candidates in order and stops when the tick's budget is spent. <paramref name="attempt"/> returns true when the candidate cost the budget (a spawn was made); a veto or a
    /// refusal before the spawn costs none, so one dungeon that is always vetoed does not starve the rest. The budget is at least one; the tries are bounded by
    /// <see cref="MaxSkipsPerTick"/>. Returns the indices tried.
    /// </summary>
    internal static List<int> RunBudget(IReadOnlyList<int> ordered, int maxPerTick, Func<int, bool> attempt)
    {
        var tried = new List<int>();
        int budget = Math.Max(1, maxPerTick), spent = 0;
        foreach (int i in ordered)
        {
            if (spent >= budget || tried.Count >= budget + MaxSkipsPerTick) break;
            tried.Add(i);
            if (attempt(i)) spent++;
        }
        return tried;
    }

    /// <summary>What a dungeon reports as its state after an evaluation (the registry snapshot's State).</summary>
    internal static DungeonState StateOf(ClockStep step, bool resetting, bool paused)
    {
        if (resetting) return DungeonState.Resetting;
        if (step == ClockStep.Inside) return DungeonState.Occupied;
        if (step == ClockStep.Disabled) return DungeonState.Disabled;
        if (paused) return DungeonState.Paused;
        return step == ClockStep.Candidate || step == ClockStep.Grace ? DungeonState.Due : DungeonState.Idle;
    }

    // ---------------------------------------------------------------- the Director

    /// <summary>The zone protection rule's answer for a dungeon's zone (design 4.8): text while its interior is being reset or has ZDOs that survived their destroy, else null.</summary>
    internal static string? ZoneProtection(bool resetting, int survivors) => resetting || survivors > 0 ? ProtectionText : null;

    // ---------------------------------------------------------------- bw_dungeon

    /// <summary>The usage line of bw_dungeon.</summary>
    internal const string Usage =
        "bw_dungeon list [table|game|near [x z]] | status <id|nearest> | reset <id|nearest|due> [force] | clock <id|nearest> now|<hours> | place <name> <donor> <x> <z> [persist] | pause | resume | reload | report";

    private static bool TryFloat(string s, out float v) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !float.IsNaN(v) && !float.IsInfinity(v);

    /// <summary>Parses the words after "bw_dungeon". A command that cannot be made has <see cref="CommandLine.Error"/> set.</summary>
    internal static CommandLine Parse(string[]? words)
    {
        var c = new CommandLine();
        if (words == null || words.Length == 0) return c;
        c.Verb = words[0].Trim().ToLowerInvariant();
        string Missing(string what) => "bw_dungeon " + c.Verb + " needs " + what;
        switch (c.Verb)
        {
            case "help":
            case "pause":
            case "resume":
            case "reload":
            case "report":
                break;
            case "list":
                if (words.Length > 1)
                {
                    c.Filter = words[1].Trim().ToLowerInvariant();
                    if (c.Filter != "all" && c.Filter != "table" && c.Filter != "game" && c.Filter != "near") { c.Error = "list takes table, game, near or all, not \"" + words[1] + "\""; break; }
                    if (c.Filter == "near" && words.Length > 3 && TryFloat(words[2], out float nx) && TryFloat(words[3], out float nz)) { c.X = nx; c.Z = nz; }
                }
                break;
            case "status":
            case "reset":
            case "clock":
                if (words.Length < 2) { c.Error = Missing("a dungeon: an id, a start of one, or nearest" + (c.Verb == "reset" ? " (or due)" : "")); break; }
                int end = words.Length;
                if (c.Verb == "reset" && end > 2 && words[end - 1].Equals("force", StringComparison.OrdinalIgnoreCase)) { c.Force = true; end--; }
                if (c.Verb == "clock")
                {
                    if (end < 3) { c.Error = Missing("now or a number of hours after the dungeon"); break; }
                    string t = words[end - 1].Trim();
                    if (t.Equals("now", StringComparison.OrdinalIgnoreCase)) c.Now = true;
                    else if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out c.Hours) || double.IsNaN(c.Hours) || double.IsInfinity(c.Hours) || c.Hours < 0)
                    {
                        c.Error = "clock takes now or hours (0 or more), not \"" + t + "\"";
                        break;
                    }
                    end--;
                }
                // "nearest" may carry the place it is nearest to: "nearest 120 -400"
                if (end >= 4 && words[1].Equals("nearest", StringComparison.OrdinalIgnoreCase) && TryFloat(words[2], out float x) && TryFloat(words[3], out float z)) { c.X = x; c.Z = z; end = 2; }
                var sb = new System.Text.StringBuilder();
                for (int i = 1; i < end; i++) sb.Append(i > 1 ? " " : "").Append(words[i]);
                c.Target = sb.ToString().Trim();
                break;
            case "place":
                if (words.Length < 5) { c.Error = Missing("a name, a donor and the coordinates x z"); break; }
                c.Name = words[1];
                c.Donor = words[2];
                if (!TryFloat(words[3], out float px) || !TryFloat(words[4], out float pz)) { c.Error = "place takes coordinates x z, not \"" + words[3] + " " + words[4] + "\""; break; }
                c.X = px;
                c.Z = pz;
                c.Persist = words.Length > 5 && words[5].Equals("persist", StringComparison.OrdinalIgnoreCase);
                if (words.Length > 5 && !c.Persist) c.Error = "place ends with persist or nothing, not \"" + words[5] + "\"";
                break;
            default:
                c.Error = "unknown command \"" + words[0] + "\"";
                break;
        }
        return c;
    }
}
