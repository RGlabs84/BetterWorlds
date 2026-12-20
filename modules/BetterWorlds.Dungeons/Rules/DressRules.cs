// Ported in part from VALtima Online Dungeons/DungeonWorld.cs and DungeonPatches.cs (build 510a91b0, 2026-10-18), by Wubarrk; new for BetterWorlds (DUNGEONS-DESIGN.md 2, 3.4, 6 patches 8 and 9).
// THE PURE RULES OF THE DRESSING, no game types, so the offline harness compiles this very file: the weighted draw of a spawner's creature and its fit, the respawn delay with the
// multiplier, the path agent for a body, the one function every creature goes through (so WriteKeys runs on EVERY made creature: a spawner's, a replaced donor creature, and the
// ones a reset makes again), the chest allocation (which chest gets which level, where the extra ones stand), its log line, the built-in plain filler's roll and the stack split.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>What a dresser resolved a class key to: the pure form of <c>CreatureSpec</c> (a prefab, its own body scale, its stars).</summary>
internal readonly struct ResolvedClass
{
    public readonly string Prefab;
    public readonly float Scale;
    public readonly int Level;

    public ResolvedClass(string prefab, float scale, int level)
    {
        Prefab = prefab; Scale = scale; Level = level;
    }
}

/// <summary>A resolver of a class key (the dresser's TryResolve, with the prefab checked to exist).</summary>
internal delegate bool ClassResolver(string key, out ResolvedClass spec);

internal enum PickStatus { Ok, NoEntries, UnknownClass }

/// <summary>The creature a spawner's entries gave: its key, the fit of this entry, what the key resolved to, and the body scale it will have.</summary>
internal readonly struct SpawnPick
{
    public readonly string Key;
    public readonly float Fit;
    public readonly ResolvedClass Class;
    public readonly float FinalScale;

    public SpawnPick(string key, float fit, ResolvedClass cls, float finalScale)
    {
        Key = key; Fit = fit; Class = cls; FinalScale = finalScale;
    }
}

/// <summary>The game side of one creature's dressing (a ZDO there, anything in the harness).</summary>
internal interface ICreatureHost<TCreature>
{
    /// <summary>Whether the dresser changes bodies: the built-in plain one does not, so the fit of an entry is left out for it (the path agent then stays the prefab's own).</summary>
    bool HonorsFit { get; }
    bool Resolve(string key, out ResolvedClass spec);
    /// <summary>The path agent for a prefab at a body scale, or null for the prefab's own.</summary>
    string? AgentFor(string prefab, float finalScale);
    /// <summary>The engine's own keys: bw_dg_of, bw_dg_agent (when not null), s_level (when above 1), the spawn point.</summary>
    void WriteEngineKeys(TCreature creature, string dungeon, int level, string? agent);
    /// <summary>The dresser seam: IDungeonDresser.WriteKeys.</summary>
    void WriteKeys(TCreature creature, string key, in ResolvedClass spec, float finalScale);
    /// <summary>Makes a creature of <paramref name="prefab"/> where <paramref name="old"/> stands and removes <paramref name="old"/>; false when it could not.</summary>
    bool Replace(TCreature old, string prefab, out TCreature made);
    /// <summary>The dresser's live look (IDungeonDresser.DressNow) for a creature that is awake already. Called by <see cref="DressRules.DressSpawned{T}"/> only.</summary>
    void DressNow(TCreature creature, in SpawnPick pick);
}

/// <summary>What the chest plan made of one dungeon: the counts for the log, the levels of the rooms' own chests, and the extra chests (spot index, level).</summary>
internal sealed class ChestAllocation
{
    public int Planned, Native, NativeLeveled, Placed, Spots;
    public bool NoPrefab;
    public readonly int[] Levels = new int[DungeonRules.MaxChestLevel + 1];
    public readonly List<int> NativeLevels = new List<int>();
    public readonly List<KeyValuePair<int, int>> Extra = new List<KeyValuePair<int, int>>();

    /// <summary>Chests the plan wanted that were neither a room's own nor placed.</summary>
    public int Missing => Math.Max(0, Planned - NativeLeveled - Placed);

    /// <summary>The log line: planned against placed (VALtima's review: at build and at reset). <paramref name="when"/>: "built", "reset #3".</summary>
    public string Describe(string dungeon, string when)
    {
        var sb = new StringBuilder();
        sb.Append(dungeon).Append(": chests ").Append(when).Append(": ").Append(Planned.ToString(CultureInfo.InvariantCulture)).Append(" planned (levels 1-").Append(DungeonRules.MaxChestLevel.ToString(CultureInfo.InvariantCulture))
          .Append(": ").Append(string.Join("/", Levels.Skip(1).Select(n => n.ToString(CultureInfo.InvariantCulture)))).Append("), ")
          .Append(NativeLeveled.ToString(CultureInfo.InvariantCulture)).Append(" of the rooms' ").Append(Native.ToString(CultureInfo.InvariantCulture)).Append(" own, ")
          .Append(Placed.ToString(CultureInfo.InvariantCulture)).Append(" placed of ").Append(Spots.ToString(CultureInfo.InvariantCulture)).Append(" floor spot(s)");
        if (NoPrefab) sb.Append("; no chest prefab for the donor, so no extra chest");
        if (Missing > 0) sb.Append("; ").Append(Missing.ToString(CultureInfo.InvariantCulture)).Append(" of ").Append(Planned.ToString(CultureInfo.InvariantCulture)).Append(" could not be placed (too few spots)");
        return sb.ToString();
    }
}

/// <summary>One line the built-in plain filler rolled: an item and an amount (the engine splits it into stacks).</summary>
internal readonly struct LootLine
{
    public readonly string Item;
    public readonly int Amount;

    public LootLine(string item, int amount)
    {
        Item = item; Amount = amount;
    }
}

internal static class DressRules
{
    // ---------------------------------------------------------------- the draw (patch 9 prefix, and a donor's own creature)

    /// <summary>
    /// A spawner's creature: drawn by weight from its entry string at <paramref name="unit"/> (0 up to 1), the key resolved by the dresser, and the body scale it will have
    /// (<see cref="DungeonRules.FittedScale"/>: the class's own scale times the entry's fit; the fit is left out when the dresser does not change bodies).
    /// </summary>
    public static PickStatus PickSpawn(string? entries, double unit, ClassResolver resolve, bool honorsFit, out SpawnPick pick)
    {
        pick = default;
        DungeonEntry e = DungeonRules.PickEntryFull(entries, unit);
        if (string.IsNullOrEmpty(e.Key)) return PickStatus.NoEntries;
        if (!resolve(e.Key, out ResolvedClass cls) || string.IsNullOrEmpty(cls.Prefab)) return PickStatus.UnknownClass;
        pick = new SpawnPick(e.Key, e.Fit, cls, DungeonRules.FittedScale(cls.Scale, honorsFit ? e.Fit : 0f));
        return PickStatus.Ok;
    }

    /// <summary>
    /// THE ONE FUNCTION a made creature goes through: the engine's keys first (so the dresser sees them), then the dresser's WriteKeys. A spawner's creature, a donor's creature
    /// the engine replaced, and a creature a reset makes again all end here; none skips WriteKeys.
    /// </summary>
    public static void Apply<T>(ICreatureHost<T> host, T creature, string dungeon, in SpawnPick pick)
    {
        string? agent = host.AgentFor(pick.Class.Prefab, pick.FinalScale);
        host.WriteEngineKeys(creature, dungeon, pick.Class.Level, agent);
        host.WriteKeys(creature, pick.Key, pick.Class, pick.FinalScale);
    }

    /// <summary>
    /// A creature a spawner just made (patch 9 postfix): it woke inside Instantiate BEFORE its keys, so after <see cref="Apply{T}"/> the dresser gets ONE DressNow on the live object (when there is
    /// one). The engine never changes a creature's scale: <see cref="SpawnPick.FinalScale"/> reaches the path agent and the dresser, and the dresser scales its own bodies. A creature that wakes
    /// with its keys already on the ZDO (a reset's remake, loaded later) is dressed by the dresser's own Awake hook and never comes here.
    /// </summary>
    public static void DressSpawned<T>(ICreatureHost<T> host, T creature, bool live, string dungeon, in SpawnPick pick)
    {
        Apply(host, creature, dungeon, pick);
        if (live) host.DressNow(creature, pick);
    }

    /// <summary>A donor's own creature becomes one of the dungeon's: drawn, made in its place, dressed. False when there are no entries, the class is unknown, or the replacement could not be made (the donor's creature stays). No DressNow: the new creature is only a ZDO, and the dresser's Awake hook dresses it when it wakes.</summary>
    public static bool ReplaceCreature<T>(ICreatureHost<T> host, T old, string dungeon, string? entries, double unit)
    {
        if (PickSpawn(entries, unit, host.Resolve, host.HonorsFit, out SpawnPick pick) != PickStatus.Ok) return false;
        if (!host.Replace(old, pick.Class.Prefab, out T made)) return false;
        Apply(host, made, dungeon, pick);
        return true;
    }

    // ---------------------------------------------------------------- the delay (patch 8)

    /// <summary>The smallest respawn time written onto a spawner, minutes.</summary>
    public const float MinEffectiveMinutes = 0.01f;

    /// <summary>The multiplier a spawner carries: below or at 0, not a number, or infinite is 1 (a stale or missing value changes nothing).</summary>
    public static float MultiplierOf(float stored) => stored > 0f && !float.IsNaN(stored) && !float.IsInfinity(stored) ? stored : 1f;

    /// <summary>
    /// The respawn time to write onto the spawner (m_respawnTimeMinuts): the delay drawn for its next creature times the multiplier. 0 when the spawner has none drawn
    /// (it is not a dressed one: the patch leaves the game's value alone).
    /// </summary>
    public static float RespawnMinutes(float next, float storedMultiplier)
    {
        if (!(next > 0f) || float.IsInfinity(next)) return 0f;
        return Math.Max(MinEffectiveMinutes, next * MultiplierOf(storedMultiplier));
    }

    // ---------------------------------------------------------------- the path agent for a body

    /// <summary>The capsule of a prefab's collider at a body scale, as the nav mesh sees it: radius x the wider local scale, height (at least a sphere's) x the local height scale.</summary>
    public static void CapsuleSize(float capRadius, float capHeight, float localX, float localY, float localZ, float scale, out float radius, out float height)
    {
        radius = capRadius * Math.Max(localX, localZ) * scale;
        height = Math.Max(capHeight, 2f * capRadius) * localY * scale;
    }

    /// <summary>The path agent a creature needs at its fitted size, or null when it keeps the prefab's own (the nav mesh is built per agent: a shrunk troll that kept TrollSize would find no way through halls its body passes).</summary>
    public static string? AgentFor(string native, float capRadius, float capHeight, float localX, float localY, float localZ, float scale)
    {
        CapsuleSize(capRadius, capHeight, localX, localY, localZ, scale, out float r, out float h);
        string pick = DungeonRules.PickAgent(native, r, h);
        return pick != native ? pick : null;
    }

    // ---------------------------------------------------------------- the chests

    /// <summary>The order of the rooms' own chests: by position rounded to a decimetre (x, then z, then y, then exactly), so the same rooms give the same levels to the same chests whatever order the game listed them in.</summary>
    public static List<int> NativeOrder(IReadOnlyList<float[]> positions)
    {
        return Enumerable.Range(0, positions.Count)
                         .OrderBy(i => Math.Round(positions[i][0] * 10f))
                         .ThenBy(i => Math.Round(positions[i][2] * 10f))
                         .ThenBy(i => positions[i][1])
                         .ThenBy(i => positions[i][0])      // two chests in the same decimetre: by the exact place, so no input order decides
                         .ThenBy(i => positions[i][2])
                         .ToList();
    }

    /// <summary>
    /// The chest plan on the floor: the rooms' own chests (<paramref name="nativeCount"/>, in <see cref="NativeOrder"/>) take the first levels of <paramref name="plan"/>, the rest become
    /// extra chests on the spots the rooms give (<paramref name="spots"/> is asked for only when something is left over and a chest prefab exists), kept at least
    /// <paramref name="spacing"/> metres apart and from the rooms' own chests (<paramref name="nativeAt"/>). Same plan and same spots, same result.
    /// </summary>
    public static ChestAllocation AllocateChests(IReadOnlyList<int> plan, int nativeCount, Func<IReadOnlyList<float[]>> spots, IReadOnlyList<float[]> nativeAt, float spacing, bool canPlaceExtra)
    {
        var r = new ChestAllocation { Planned = plan.Count, Native = nativeCount };
        void Count(int level)
        {
            if (level >= 0 && level < r.Levels.Length) r.Levels[level]++;
        }
        int k = Math.Min(nativeCount, plan.Count);
        for (int i = 0; i < k; i++)
        {
            r.NativeLevels.Add(plan[i]);
            Count(plan[i]);
        }
        r.NativeLeveled = k;
        if (plan.Count - k <= 0) return r;
        if (!canPlaceExtra)
        {
            r.NoPrefab = true;
            return r;
        }
        IReadOnlyList<float[]> found = spots();
        r.Spots = found.Count;
        List<int> kept = DungeonRules.Spread(found, nativeAt, spacing);
        for (int i = 0; i < kept.Count && k < plan.Count; i++, k++)
        {
            r.Extra.Add(new KeyValuePair<int, int>(kept[i], plan[k]));
            Count(plan[k]);
            r.Placed++;
        }
        return r;
    }

    // ---------------------------------------------------------------- the inventory writer and the plain filler

    /// <summary>
    /// What fits in a container: the lines of one chest packed into at most <paramref name="slots"/> stacks. The same item is added up first (two lines of coins are one pile), each pile is cut into
    /// stacks of at most the item's stack size, and the stacks take the slots in the order the items first appeared; what does not fit is left out and counted in <paramref name="dropped"/>.
    /// Fillers are not asked to count slots (VALtima's ignores them): overflow is the engine's.
    /// </summary>
    public static List<LootLine> PackChest(IReadOnlyList<LootLine> lines, Func<string, int> maxStackOf, int slots, out int dropped)
    {
        dropped = 0;
        var order = new List<string>();
        var total = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (LootLine l in lines)
        {
            if (string.IsNullOrEmpty(l.Item) || l.Amount <= 0) continue;
            if (!total.ContainsKey(l.Item)) { order.Add(l.Item); total[l.Item] = 0; }
            total[l.Item] += l.Amount;
        }
        var packed = new List<LootLine>();
        foreach (string item in order)
        {
            long left = total[item];
            int max = Math.Max(1, maxStackOf(item));
            while (left > 0)
            {
                if (packed.Count >= slots) { dropped += (int)Math.Min(int.MaxValue, left); break; }
                int n = (int)Math.Min(left, max);
                packed.Add(new LootLine(item, n));
                left -= n;
            }
        }
        return packed;
    }

    /// <summary>The item rows the plain filler uses for a chest level: the first row of that level that lists items; null when none does (the chest keeps the game's own loot).</summary>
    public static IReadOnlyList<ChestItem>? ItemsFor(IReadOnlyList<DungeonChest>? rows, int level)
    {
        if (rows == null) return null;
        foreach (DungeonChest c in rows)
            if (c.Level == level && c.Items.Count > 0) return c.Items;
        return null;
    }

    /// <summary>
    /// One chest's loot from item rows: each row is in with its chance (a chance of 1 or more always), at an amount between its min and max; an item the game does not have is passed over.
    /// The result may be empty (an empty chest, deliberately).
    /// </summary>
    public static List<LootLine> RollItems(IReadOnlyList<ChestItem> items, Random rng, Func<string, bool> itemExists)
    {
        var lines = new List<LootLine>();
        foreach (ChestItem it in items)
        {
            if (string.IsNullOrEmpty(it.Item) || !itemExists(it.Item)) continue;
            if (it.Chance < 1.0 && !(rng.NextDouble() < it.Chance)) continue;
            int lo = Math.Max(1, it.Min), hi = Math.Max(lo, it.Max);
            lines.Add(new LootLine(it.Item, lo == hi ? lo : rng.Next(lo, hi + 1)));
        }
        return lines;
    }
}
