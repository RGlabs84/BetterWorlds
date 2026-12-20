// Ported from VALtima Online Dungeons/DungeonPatches.cs (LocationContext, Contexts, PendingReset; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 6, patches 4 to 6.
// The location ZoneSystem.SpawnLocation is spawning, for the generator inside it; and the hooks the reset (P3) and the dressing (P4) hang on.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

/// <summary>The location a SpawnLocation call is making: its name, place, turn and seed, and, for a table dungeon, the zone's objects from before the spawn (what the spawn made is dressed at its end).</summary>
internal sealed class LocationContext
{
    internal ZoneSystem.ZoneLocation? Location;
    internal Vector3 Pos;
    internal Quaternion Rot;
    internal int Seed;
    internal ZoneSystem.SpawnMode Mode;
    /// <summary>A table dungeon's row (a table row or a Place request), else null.</summary>
    internal DungeonDef? Def;
    internal HashSet<ZDOID>? Before;
    /// <summary>The generator the spawn built (set by the Generate postfix); <see cref="ZDOID.None"/> until then. An id, not a ZDO: ZDOs are pooled.</summary>
    internal ZDOID Generator = ZDOID.None;

    internal bool HasGenerator => Generator != ZDOID.None;

    /// <summary>The ZDOs the spawn made in its zone and the eight around (the difference from <see cref="Before"/>); empty for a context that took no snapshot.</summary>
    internal List<ZDO> Made()
    {
        var made = new List<ZDO>();
        if (Before == null) return made;
        foreach (ZDO z in DungeonGhost.ZoneObjects(ZoneSystem.GetZone(Pos)))
            if (!Before.Contains(z.m_uid)) made.Add(z);
        return made;
    }
}

/// <summary>What a reset passes to the generator's tag: how many resets this build makes (P3 sets it while it spawns the location again).</summary>
internal sealed class ResetNote
{
    internal int Count;
}

/// <summary>The stack of contexts and the hooks of the later phases.</summary>
internal static class DungeonContext
{
    internal static readonly ContextStack<LocationContext> Stack = new ContextStack<LocationContext>();

    internal static LocationContext? Current => Stack.Current;

    /// <summary>Set by <see cref="DungeonGhost.SpawnGhost"/> while a reset spawns the location again: the generator's tag counts it.</summary>
    internal static ResetNote? PendingReset;

    /// <summary>Dresses a table dungeon when its location's spawn has ended (chests, spawners, creatures; a reset's spawn too); returns the counts. DungeonDress.OnDress; the harness or a later phase may replace it.</summary>
    internal static Func<LocationContext, DressCounts>? Dress = DungeonDress.OnDress;

    /// <summary>Plans a table dungeon's chests while the placed rooms still stand (DungeonGenerator.Save postfix). DungeonChests.PlanChests.</summary>
    internal static Action<DungeonGenerator, LocationContext>? PlanChests = DungeonChests.PlanChests;
}

internal readonly struct DressCounts
{
    internal readonly int Chests, Spawners, Creatures;

    internal DressCounts(int chests, int spawners, int creatures)
    {
        Chests = chests; Spawners = spawners; Creatures = creatures;
    }
}
