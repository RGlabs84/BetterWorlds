// New for BetterWorlds (DUNGEONS-DESIGN.md 2 and 4.5). The registry of interiors the game has built.
// P2: filled by DungeonTag (the Generate postfix tags a generator, the first-tick adoption pass reads every untagged one) through Publish, on the main thread.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonRegistry
{
    private static readonly List<DungeonInfo> Empty = new List<DungeonInfo>();
    private static volatile IReadOnlyList<DungeonInfo> snapshot = Empty;

    /// <summary>True once the world is up on the server and the first adoption pass is done.</summary>
    internal static bool Ready { get; private set; }

    /// <summary>The current snapshot: replaced as a whole, never changed in place, so a caller can hold it.</summary>
    internal static IReadOnlyList<DungeonInfo> All => snapshot;

    /// <summary>Replaces the snapshot (DungeonTag.Flush, on the main thread).</summary>
    internal static void Publish(IReadOnlyList<DungeonInfo> records, bool ready)
    {
        snapshot = records ?? Empty;
        Ready = ready;
    }

    /// <summary>Forgets everything (the world was left).</summary>
    internal static void Clear()
    {
        snapshot = Empty;
        Ready = false;
    }

    internal static DungeonInfo? Find(string? idOrPrefix)
    {
        IReadOnlyList<DungeonInfo> list = snapshot;
        var ids = new List<string>(list.Count);
        foreach (DungeonInfo d in list) ids.Add(d.Id);
        int i = DungeonRules.Match(ids, idOrPrefix);
        return i < 0 ? null : list[i];
    }

    internal static DungeonInfo? At(Vector2s zone)
    {
        foreach (DungeonInfo d in snapshot)
            if (d.Zone.Equals(zone)) return d;
        return null;
    }

    internal static DungeonInfo? Nearest(Vector3 position, DungeonKind? kind)
    {
        DungeonInfo? best = null;
        float bestSqr = float.MaxValue;
        foreach (DungeonInfo d in snapshot)
        {
            if (kind.HasValue && d.Kind != kind.Value) continue;
            float dx = d.Entrance.x - position.x, dz = d.Entrance.z - position.z;
            float sqr = dx * dx + dz * dz;
            if (sqr < bestSqr) { bestSqr = sqr; best = d; }
        }
        return best;
    }
}
