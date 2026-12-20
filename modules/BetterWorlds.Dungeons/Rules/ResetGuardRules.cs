// New for BetterWorlds (cross-review fixes H1, L1, L2, L5, L6, 2026-10-19): the pure decisions that keep the reset engine from hammering one dungeon, from running before anyone has
// connected, from dropping the join requirement on a bad read, and from giving up on the whole adoption pass for one bad generator. The game side is Core/DungeonReset.cs,
// Core/DungeonTables.cs and Core/DungeonTag.cs. Everything here is internal: the API golden is untouched.

using System;
using System.Collections.Generic;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>
/// H1: a reset that spawned and then rolled back or failed would be the most overdue candidate again next tick, spend the whole budget again and starve every other dungeon. After such a
/// verdict the dungeon waits: 10 minutes first, doubling each time it fails again, never more than its reset interval. Held in memory for the session; a reset that stands clears it.
/// The scheduler skips a waiting dungeon without spending budget. Times are real seconds (the driver's clock).
/// </summary>
internal sealed class ResetBackoff
{
    /// <summary>The first wait (about 10 minutes).</summary>
    internal const double FirstSeconds = 600d;
    /// <summary>The wait never goes below this, whatever the reset interval is (a one-minute interval must not mean a retry every tick).</summary>
    internal const double MinCapSeconds = 60d;

    private struct Entry
    {
        internal double Until;
        internal int Steps;
    }

    private readonly Dictionary<long, Entry> map = new Dictionary<long, Entry>();

    /// <summary>How many dungeons are waiting (or were, and have not succeeded since).</summary>
    internal int Count => map.Count;

    /// <summary>The longest wait for a dungeon with this reset interval (hours): the interval itself, at least <see cref="MinCapSeconds"/>.</summary>
    internal static double CapSeconds(double intervalHours)
    {
        if (double.IsNaN(intervalHours)) return FirstSeconds;
        double s = intervalHours * 3600d;
        if (s > 31536000d) s = 31536000d;
        return Math.Max(MinCapSeconds, s);
    }

    /// <summary>The wait after the <paramref name="step"/>th failure in a row (1 is the first): 10 min, 20, 40 ..., never over the cap.</summary>
    internal static double DelaySeconds(int step, double capSeconds)
    {
        double cap = double.IsNaN(capSeconds) ? FirstSeconds : Math.Max(MinCapSeconds, capSeconds);
        int doublings = Math.Min(Math.Max(step, 1) - 1, 30);
        return Math.Min(cap, FirstSeconds * Math.Pow(2d, doublings));
    }

    /// <summary>A post-spawn failure or rollback of this dungeon: it waits. Returns the wait, and the step it is on (for the one log line per step).</summary>
    internal double Fail(long key, double now, double capSeconds, out int step)
    {
        map.TryGetValue(key, out Entry e);
        step = e.Steps + 1;
        double delay = DelaySeconds(step, capSeconds);
        map[key] = new Entry { Until = now + delay, Steps = step };
        return delay;
    }

    /// <summary>True while the dungeon is waiting.</summary>
    internal bool Blocked(long key, double now) => map.TryGetValue(key, out Entry e) && now < e.Until;

    /// <summary>Seconds left to wait (0 when it is not waiting).</summary>
    internal double Remaining(long key, double now) => map.TryGetValue(key, out Entry e) && now < e.Until ? e.Until - now : 0d;

    /// <summary>The dungeon was reset for real (or its zone was regenerated away): the next failure starts from the first wait again.</summary>
    internal void Clear(long key) => map.Remove(key);

    internal void Clear() => map.Clear();
}

/// <summary>
/// L1: the clock must not reset anything before a player has connected in this session (the first evaluation after a server start sees an empty book and every dungeon "unvisited for
/// ever"), nor in the seconds after a join (a returning player is put back at the logout point, which can be inside a dungeon, but the server only learns of the position when the
/// client reports it). The game does not hand the server a player's logout point (it lives in the client's profile), so this hold is what covers the player who is coming back.
/// </summary>
internal sealed class JoinHold
{
    private bool ever;
    private double lastJoin = double.NegativeInfinity;
    private int lastConnected;

    /// <summary>Called by the occupancy poll. <paramref name="connected"/>: players connected now (peers, plus the local player on a host); <paramref name="withoutPosition"/>: of the peers, those that have not reported a position yet.</summary>
    internal void Observe(double now, int connected, int withoutPosition)
    {
        if (connected > 0) ever = true;
        if (connected > lastConnected || withoutPosition > 0) lastJoin = now;
        lastConnected = connected;
    }

    /// <summary>True once a player has been connected in this session and no join happened for <paramref name="graceSeconds"/>.</summary>
    internal bool Open(double now, double graceSeconds) => ever && now - lastJoin >= graceSeconds;

    /// <summary>True when no player has connected yet in this session.</summary>
    internal bool NeverConnected => !ever;

    internal void Clear()
    {
        ever = false;
        lastJoin = double.NegativeInfinity;
        lastConnected = 0;
    }
}

/// <summary>What the join requirement does after a table (re)load.</summary>
internal enum JoinAction
{
    /// <summary>Clients need the module to join.</summary>
    Require,
    /// <summary>Clients need no module to join.</summary>
    Release,
    /// <summary>Leave the requirement as it is.</summary>
    Keep,
}

internal static class JoinRules
{
    /// <summary>
    /// L2: the requirement follows the feature. Off ("Enable Dungeons = false"), or no real world (the menu): released. A table that could not be read (<paramref name="tableReadFailed"/>:
    /// the file is unreadable or not a table; a missing file is not a failure) keeps what was asked, so a client without the module cannot slip in during a reload. Otherwise: required
    /// when the table has dressing, released when it has none.
    /// </summary>
    internal static JoinAction Decide(bool moduleEnabled, bool worldSizeKnown, bool hasDressing, bool tableReadFailed)
    {
        if (!moduleEnabled || !worldSizeKnown) return JoinAction.Release;
        if (tableReadFailed) return JoinAction.Keep;
        return hasDressing ? JoinAction.Require : JoinAction.Release;
    }
}

internal static class AdoptRules
{
    /// <summary>
    /// L5: runs <paramref name="each"/> on every item, catching per item. One that throws is counted and reported to <paramref name="failed"/> (which may itself throw: ignored); the rest
    /// still run. Returns the number of failures. The adoption pass uses it so one bad generator cannot leave the registry not ready for the whole session.
    /// </summary>
    internal static int EachSafe<T>(IEnumerable<T> items, Action<T> each, Action<T, Exception>? failed = null)
    {
        int bad = 0;
        foreach (T item in items)
        {
            try
            {
                each(item);
            }
            catch (Exception e)
            {
                bad++;
                try { failed?.Invoke(item, e); }
                catch (Exception) { /* a broken report must not stop the pass */ }
            }
        }
        return bad;
    }

    /// <summary>
    /// L6: a dungeon adopted on a world's first load starts UNTOUCHED (so SkipUntouched works and only a dungeon a player enters becomes due), unless there is cheap evidence of an earlier
    /// visit: something a player owns inside it (a tombstone, a player-built piece, a tamed creature).
    /// </summary>
    internal static bool TouchedAtAdopt(int playerOwnedInside) => playerOwnedInside > 0;
}
