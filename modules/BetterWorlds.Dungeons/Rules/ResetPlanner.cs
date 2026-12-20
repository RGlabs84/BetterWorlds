// New for BetterWorlds (DUNGEONS-DESIGN.md 4.4 and 4.6): the pure decisions inside a reset.

using System.Collections.Generic;
using System.Globalization;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>Whether the rebuilt interior may replace the old one (design 4.4 step 4).</summary>
public readonly struct RollbackPlan
{
    /// <summary>Destroy what was made and leave the old interior: the rooms differ and something would be kept inside rock.</summary>
    public readonly bool Rollback;
    /// <summary>The rebuilt rooms are the old rooms (the same seed gives the same rooms).</summary>
    public readonly bool RoomsIdentical;
    public readonly string Message;

    public RollbackPlan(bool rollback, bool roomsIdentical, string message)
    {
        Rollback = rollback; RoomsIdentical = roomsIdentical; Message = message;
    }
}

/// <summary>One group of a split list: items [Start, Start + Count).</summary>
public readonly struct DestroyBatchSpan
{
    public readonly int Start, Count;

    public DestroyBatchSpan(int start, int count)
    {
        Start = start; Count = count;
    }
}

/// <summary>What the verify pass does with the ZDOs that survived their destroy (design 4.4 step 7).</summary>
public sealed class SurvivorPlan
{
    /// <summary>Indices to destroy again, each in a call of its own (so a poisoned ZDO blocks only itself).</summary>
    public readonly List<int> Retry = new List<int>();
    /// <summary>Nothing survived: the dungeon is settled for the Director's ZoneRegenerator.</summary>
    public bool Settled => Retry.Count == 0;
}

public static class ResetPlanner
{
    /// <summary>
    /// Same seed gives identical rooms in every run VALtima made; this guards the day it does not. Rooms differ and something is kept (tombstones, a character): roll
    /// back, because the kept things would end up inside rock. Rooms differ and nothing is kept: accept the new layout (the caller logs it).
    /// </summary>
    public static RollbackPlan PlanRollback(uint roomsBefore, uint roomsAfter, int keptCount)
    {
        if (roomsBefore == roomsAfter) return new RollbackPlan(false, true, "");
        if (keptCount > 0)
            return new RollbackPlan(true, false, "rooms differ; " + keptCount.ToString(CultureInfo.InvariantCulture) + " kept object(s) would end up inside rock");
        return new RollbackPlan(false, false, "rooms differ; nothing is kept, the new layout is accepted");
    }

    /// <summary>The doomed list cut into groups of at most <paramref name="groupSize"/> (a size below one means <see cref="DungeonRules.DestroyBatch"/>), in order, none empty.</summary>
    public static List<DestroyBatchSpan> SplitDestroyBatches(int count, int groupSize = DungeonRules.DestroyBatch)
    {
        var list = new List<DestroyBatchSpan>();
        if (groupSize < 1) groupSize = DungeonRules.DestroyBatch;
        for (int start = 0; start < count; start += groupSize)
            list.Add(new DestroyBatchSpan(start, System.Math.Min(groupSize, count - start)));
        return list;
    }

    /// <summary>Which of the doomed ZDOs (by index) still exist after the destroy (<paramref name="survived"/>[i] is true) are sent again, one per call.</summary>
    public static SurvivorPlan SurvivorRetryPlan(IReadOnlyList<bool>? survived)
    {
        var plan = new SurvivorPlan();
        if (survived == null) return plan;
        for (int i = 0; i < survived.Count; i++)
            if (survived[i]) plan.Retry.Add(i);
        return plan;
    }
}
