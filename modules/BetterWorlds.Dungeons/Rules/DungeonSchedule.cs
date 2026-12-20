// New for BetterWorlds (DUNGEONS-DESIGN.md 4.2): the reset evaluation as a pure function, on top of the ported DungeonRules.IsDue / NeedsStamp.

using System;
using System.Collections.Generic;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>What the evaluation knows of one dungeon (plain values, no game types).</summary>
public readonly struct ClockRecord
{
    public readonly bool IsTable;
    /// <summary>bw_dg_reset: world ticks of the last build (0: never stamped).</summary>
    public readonly long LastTicks;
    /// <summary>bw_dg_touched: a player has been seen inside since the last build.</summary>
    public readonly bool Touched;
    /// <summary>A player is inside right now.</summary>
    public readonly bool InsideNow;
    /// <summary>Real seconds since a player was last seen inside (infinity: never).</summary>
    public readonly double SecondsSinceInside;

    public ClockRecord(bool isTable, long lastTicks, bool touched, bool insideNow, double secondsSinceInside)
    {
        IsTable = isTable; LastTicks = lastTicks; Touched = touched; InsideNow = insideNow; SecondsSinceInside = secondsSinceInside;
    }
}

/// <summary>The settings the evaluation reads (a copy, so one evaluation sees one set of values).</summary>
public readonly struct ClockOptions
{
    public readonly double TableHours;
    public readonly bool GameEnabled;
    public readonly double GameHours;
    public readonly bool SkipUntouched;
    public readonly double EmptyGraceSeconds;
    public readonly int MaxPerTick;

    public ClockOptions(double tableHours, bool gameEnabled, double gameHours, bool skipUntouched, double emptyGraceSeconds, int maxPerTick)
    {
        TableHours = tableHours; GameEnabled = gameEnabled; GameHours = gameHours; SkipUntouched = skipUntouched; EmptyGraceSeconds = emptyGraceSeconds; MaxPerTick = maxPerTick;
    }
}

/// <summary>What one evaluation concludes about one dungeon, in the order the design checks them.</summary>
public enum ClockStep
{
    /// <summary>Never stamped, or stamped in the future: write the stamp to now and go on.</summary>
    Stamp,
    /// <summary>A player is inside right now.</summary>
    Inside,
    /// <summary>Resets of this kind (the game's own) are off.</summary>
    Disabled,
    /// <summary>Its time has not come (or it has no clock: hours 0).</summary>
    NotDue,
    /// <summary>Due, but nobody entered it since its build: a reset would build the same thing.</summary>
    Untouched,
    /// <summary>Due, but a player was inside less than the empty grace ago.</summary>
    Grace,
    /// <summary>Due and empty: a candidate for a reset.</summary>
    Candidate,
}

public sealed class ClockPlan
{
    /// <summary>Indices (into the records) to stamp to now.</summary>
    public readonly List<int> Stamp = new List<int>();
    /// <summary>Indices to reset this tick: the candidates, most overdue first, at most MaxPerTick (never fewer than one).</summary>
    public readonly List<int> Reset = new List<int>();
    /// <summary>How many candidates there were before the budget cut them.</summary>
    public int Candidates;
}

public static class DungeonSchedule
{
    /// <summary>The step for one dungeon (design 4.2, steps 1 to 5).</summary>
    public static ClockStep Step(in ClockRecord r, long nowTicks, in ClockOptions o)
    {
        if (DungeonRules.NeedsStamp(nowTicks, r.LastTicks)) return ClockStep.Stamp;
        if (r.InsideNow) return ClockStep.Inside;
        if (!r.IsTable && !o.GameEnabled) return ClockStep.Disabled;
        double hours = r.IsTable ? o.TableHours : o.GameHours;
        if (!DungeonRules.IsDue(nowTicks, r.LastTicks, hours)) return ClockStep.NotDue;
        if (o.SkipUntouched && !r.Touched) return ClockStep.Untouched;
        if (!(r.SecondsSinceInside >= o.EmptyGraceSeconds)) return ClockStep.Grace;   // also when the time is not a number: be careful
        return ClockStep.Candidate;
    }

    /// <summary>
    /// One evaluation over all records: who to stamp and who to reset. The candidates are ordered most overdue first (equal: the lower index), and at most
    /// <see cref="ClockOptions.MaxPerTick"/> (at least one) are returned, so a backlog (design mode ended, a clock that jumped forward) drains one tick at a time.
    /// </summary>
    public static ClockPlan Plan(IReadOnlyList<ClockRecord>? records, long nowTicks, in ClockOptions o)
    {
        var plan = new ClockPlan();
        if (records == null) return plan;
        var candidates = new List<KeyValuePair<int, double>>();   // index, ticks overdue
        for (int i = 0; i < records.Count; i++)
        {
            ClockRecord r = records[i];
            switch (Step(r, nowTicks, o))
            {
                case ClockStep.Stamp:
                    plan.Stamp.Add(i);
                    break;
                case ClockStep.Candidate:
                    double hours = r.IsTable ? o.TableHours : o.GameHours;
                    candidates.Add(new KeyValuePair<int, double>(i, (double)(nowTicks - r.LastTicks) - hours * DungeonRules.TicksPerHour));
                    break;
            }
        }
        plan.Candidates = candidates.Count;
        candidates.Sort((a, b) =>
        {
            int c = b.Value.CompareTo(a.Value);
            return c != 0 ? c : a.Key.CompareTo(b.Key);
        });
        int take = Math.Min(candidates.Count, Math.Max(1, o.MaxPerTick));
        for (int i = 0; i < take; i++) plan.Reset.Add(candidates[i].Key);
        return plan;
    }
}
