// Ported from VALtima Online Dungeons/Rules/DungeonRules.cs (build 510a91b0, 2026-10-18), by Wubarrk.
// Changes: Uo -> Key; InteriorMinY 1000 -> 2500; MaxChestLevel 4 -> 9; alias prefix "BD_"; DungeonLoot/LootLevel/CreatureKey stay in VALtima (the chest filler and the
// dress keys are VALtima's, DUNGEONS-DESIGN.md 1.4); new: PadXZ/PadY/timing constants, Occupied, PickSeam.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BetterWorlds.Dungeons.Rules;

/// <summary>An axis-aligned box in world metres: a dungeon interior (the generator's zone and its height band).</summary>
public struct Box
{
    public float Cx, Cy, Cz, Sx, Sy, Sz;

    public Box(float cx, float cy, float cz, float sx, float sy, float sz)
    {
        Cx = cx; Cy = cy; Cz = cz; Sx = sx; Sy = sy; Sz = sz;
    }

    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:0}, {1:0}, {2:0}) size {3:0} x {4:0} x {5:0}", Cx, Cy, Cz, Sx, Sy, Sz);
}

/// <summary>One entry of a dungeon spawner: the creature class key, its weight, and its fit in this dungeon (a factor on its dressed body scale; 0: none, 1).</summary>
public struct DungeonEntry
{
    public string Key;
    public int Weight;
    public float Fit;
}

// THE DUNGEON RULES, pure: no game types, so the offline harness compiles this very file. What UO does (ModernUO, Engines/Spawners/BaseSpawner.cs): a dungeon's
// monsters come from its spawners, each picking the creature to make from its entries by weight and making one more when its timer runs out, a random delay
// between MinDelay and MaxDelay (5 to 10 minutes in Despise.json); its chests are filled again by a timer of their own. The reset (the user, 2026-10-10: a full
// reset every few hours, admin-set, only when nobody is inside; tombstones stay, everything else goes) decides here: when a dungeon is due, when it counts as
// occupied, what a reset keeps, and the weighted picks. The world's time is counted in .NET ticks (ZNet.GetTime().Ticks), which the game keeps with the save.
public static class DungeonRules
{
    /// <summary>The highest chest level a table row may name (VALtima's v1 was 1 to 4; the level is only a number the chest filler maps).</summary>
    public const int MaxChestLevel = 9;

    /// <summary>The prefab a dead player leaves (TombStone): every reset keeps it, so nobody loses their things to a reset (the user's call).</summary>
    public const string TombstonePrefab = "Player_tombstone";

    /// <summary>The prefix of a ZoneLocation alias made from a table name when the row gives none.</summary>
    public const string AliasPrefix = "BD_";

    /// <summary>The ZoneLocation name a table entry without an alias gets: "BD_" and the name with anything but letters and digits left out.</summary>
    public static string DefaultAlias(string? name)
    {
        var sb = new StringBuilder(AliasPrefix);
        foreach (char c in name ?? "")
            if (char.IsLetterOrDigit(c) && c < 128) sb.Append(c);
        return sb.ToString();
    }

    // ---------------------------------------------------------------- when

    public const long TicksPerHour = 36000000000L;

    /// <summary>True when at least <paramref name="hours"/> of the world's time have passed since the last reset. Never when hours is 0 or less.</summary>
    public static bool IsDue(long nowTicks, long lastResetTicks, double hours)
    {
        if (hours <= 0 || double.IsNaN(hours)) return false;
        if (lastResetTicks <= 0 || nowTicks < lastResetTicks) return false;   // never stamped, or a clock that went back: see NeedsStamp
        return nowTicks - lastResetTicks >= (long)(hours * TicksPerHour);
    }

    /// <summary>
    /// True when a dungeon's stamp must be (re)written to now before its clock can run: never stamped (a dungeon generated before BetterDungeons looked at it), or
    /// stamped in the future (the world's time went back: an older save restored), so that it does not wait for a time that never comes.
    /// </summary>
    public static bool NeedsStamp(long nowTicks, long lastResetTicks) => lastResetTicks <= 0 || lastResetTicks > nowTicks;

    /// <summary>Hours left until a dungeon is due (0 when due now, never negative; infinity when there is no clock).</summary>
    public static double HoursLeft(long nowTicks, long lastResetTicks, double hours)
    {
        if (hours <= 0 || double.IsNaN(hours)) return double.PositiveInfinity;
        double gone = (nowTicks - lastResetTicks) / (double)TicksPerHour;
        return Math.Max(0, hours - gone);
    }

    /// <summary>
    /// The decision for one dungeon. <paramref name="kindEnabled"/>: resets of this kind are on in the settings. <paramref name="playersInside"/>: a player is in
    /// the interior. <paramref name="playersInZone"/>: a player stands in the dungeon's zone, the mouth included. <paramref name="byAdmin"/> is an admin's
    /// command, <paramref name="force"/> its "force". The timer runs only when the kind is on; an admin's reset needs no timer; nothing resets over a
    /// player inside; a plain admin reset also waits for the zone to be clear, a forced one does not and ignores the kind's switch.
    /// </summary>
    public static ResetVerdict Decide(bool due, bool kindEnabled, bool playersInside, bool playersInZone, bool byAdmin, bool force)
    {
        if (playersInside) return ResetVerdict.Occupied;
        if (byAdmin)
        {
            if (force) return ResetVerdict.Reset;
            if (!kindEnabled) return ResetVerdict.Disabled;
            return playersInZone ? ResetVerdict.Nearby : ResetVerdict.Reset;
        }
        if (!kindEnabled) return ResetVerdict.Disabled;
        return due ? ResetVerdict.Reset : ResetVerdict.NotDue;
    }

    // ---------------------------------------------------------------- where

    /// <summary>
    /// The height an interior must stand above to be one: Valheim builds every interior about 5000 m over its mouth (Location.Awake). 2500 m, not VALtima's 1000:
    /// a world built with the Terrain module's high-terrain option can have ground near 1000 m, and an interior is always at ground + 5000 (design 4.3).
    /// </summary>
    public const float InteriorMinY = 2500f;

    /// <summary>The sideways padding of the interior box when its ZDOs are listed for a reset (design 4.4).</summary>
    public const float PadXZ = 4f;

    /// <summary>The sideways padding of the box when it is asked who is inside: <see cref="PadXZ"/> + 4 (design 4.3).</summary>
    public const float OccupancyPadXZ = 8f;

    /// <summary>The padding above and below the box, for both uses.</summary>
    public const float PadY = 40f;

    /// <summary>Destroys are sent in groups of at most this many ZDOs per frame (design 4.4 step 5).</summary>
    public const int DestroyBatch = 64;

    /// <summary>The occupancy poll interval, real seconds (design 4.2).</summary>
    public const float PollSeconds = 2f;

    /// <summary>The reset evaluation interval, real seconds: default and minimum of the BepInEx setting.</summary>
    public const float DefaultTickSeconds = 10f, MinTickSeconds = 5f;

    /// <summary>Real seconds nobody must have been seen inside before a clock reset is a candidate (default of the BepInEx setting; design 4.2 step 5).</summary>
    public const float DefaultEmptyGraceSeconds = 20f;

    /// <summary>
    /// Whether a point lies in an interior box, widened by <paramref name="padXZ"/> on the sides and <paramref name="padY"/> above and below. A point under
    /// <see cref="InteriorMinY"/> is never inside: the reset can never reach the land above a dungeon, whatever the box says.
    /// </summary>
    public static bool Inside(Box b, float x, float y, float z, float padXZ, float padY)
    {
        if (y < InteriorMinY) return false;
        return Math.Abs(x - b.Cx) <= b.Sx * 0.5f + padXZ && Math.Abs(z - b.Cz) <= b.Sz * 0.5f + padXZ && Math.Abs(y - b.Cy) <= b.Sy * 0.5f + padY;
    }

    /// <summary>True when any of the points (x, y, z each) is inside the box at the occupancy padding: somebody is in the dungeon.</summary>
    public static bool Occupied(Box b, IReadOnlyList<float[]>? points)
    {
        if (points == null) return false;
        foreach (float[] p in points)
            if (p != null && p.Length >= 3 && Inside(b, p[0], p[1], p[2], OccupancyPadXZ, PadY)) return true;
        return false;
    }

    /// <summary>What a reset keeps of the interior: the tombstones and any player's character. Everything else goes (pieces, dropped items, creatures, chests).</summary>
    public static bool KeepOnReset(string? prefabName, bool isPlayerCharacter) => isPlayerCharacter || prefabName == TombstonePrefab;

    // ---------------------------------------------------------------- picks

    /// <summary>A weighted pick: the index of an entry, drawn with chances in proportion to the weights (weights below one never win). -1 when none can.</summary>
    public static int PickWeighted(IReadOnlyList<int>? weights, double unit)
    {
        if (weights == null || weights.Count == 0) return -1;
        long total = 0;
        foreach (int w in weights) if (w > 0) total += w;
        if (total <= 0) return -1;
        if (unit < 0 || double.IsNaN(unit)) unit = 0;
        if (unit >= 1) unit = 0.9999999999;
        double target = unit * total, run = 0;
        int last = -1;
        for (int i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            run += weights[i];
            last = i;
            if (target < run) return i;
        }
        return last;
    }

    public static int PickWeighted(IReadOnlyList<int> weights, Random rng) => PickWeighted(weights, rng.NextDouble());

    /// <summary>A chest level for one chest of the dungeon, drawn by the table's weights; 0 when the table has none (the donor's own loot stays).</summary>
    public static int DrawChestLevel(IReadOnlyList<DungeonChest>? chests, Random rng)
    {
        if (chests == null || chests.Count == 0) return 0;
        int i = PickWeighted(chests.Select(c => c.Weight).ToList(), rng);
        return i < 0 ? 0 : chests[i].Level;
    }

    /// <summary>The delay for the next creature of a spawner: a random value between the two, in minutes (BaseSpawner: Utility.RandomMinMax of MinDelay and MaxDelay).</summary>
    public static float RollMinutes(float min, float max, Random rng)
    {
        if (max < min) { float s = min; min = max; max = s; }
        return (float)(min + (max - min) * rng.NextDouble());
    }

    /// <summary>
    /// Which registered seam implementation a row means (design 2): the one whose id equals <paramref name="wanted"/> (any case); with no name asked for, the only one
    /// registered; otherwise -1, the built-in "plain" one (also when a name is asked for and nothing registered answers to it: the caller logs that).
    /// </summary>
    public static int PickSeam(IReadOnlyList<string>? ids, string? wanted)
    {
        if (ids == null || ids.Count == 0) return -1;
        if (!string.IsNullOrWhiteSpace(wanted))
        {
            string w = wanted!.Trim();
            for (int i = 0; i < ids.Count; i++)
                if (string.Equals(ids[i], w, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
        return ids.Count == 1 ? 0 : -1;
    }

    // ---------------------------------------------------------------- the spawner's entries, as a ZDO string

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A key a table may use: not empty, no ':' and no ',' (they separate the entry string).</summary>
    public static bool IsValidKey(string? key) => !string.IsNullOrEmpty(key) && key!.IndexOfAny(new[] { ':', ',' }) < 0;

    /// <summary>"Lizardman:45,Ettin:42:0.81": what a dungeon's spawners carry, so the client that owns one needs no table. A fit of 0 (not set) is left out.</summary>
    public static string EncodeEntries(IEnumerable<DungeonEntry>? entries)
    {
        if (entries == null) return "";
        return string.Join(",", entries.Where(e => IsValidKey(e.Key) && e.Weight > 0)
                                        .Select(e => e.Key + ":" + e.Weight.ToString(Inv) + (e.Fit > 0f ? ":" + e.Fit.ToString("0.###", Inv) : "")));
    }

    /// <summary>The entries back from their string ("key:weight" or "key:weight:fit"); a malformed piece is skipped.</summary>
    public static List<DungeonEntry> DecodeEntries(string? text)
    {
        var list = new List<DungeonEntry>();
        if (string.IsNullOrEmpty(text)) return list;
        foreach (string piece in text!.Split(','))
        {
            string[] p = piece.Split(':');
            if (p.Length < 2 || p.Length > 3) continue;
            string key = p[0].Trim();
            if (key.Length == 0 || !int.TryParse(p[1], NumberStyles.Integer, Inv, out int w) || w < 1) continue;
            float fit = 0f;
            if (p.Length == 3 && (!float.TryParse(p[2], NumberStyles.Float, Inv, out fit) || fit < 0f || float.IsNaN(fit) || float.IsInfinity(fit))) continue;
            list.Add(new DungeonEntry { Key = key, Weight = w, Fit = fit });
        }
        return list;
    }

    /// <summary>An entry drawn from a spawner's entry string by weight; Key is null when there is none.</summary>
    public static DungeonEntry PickEntryFull(string? encoded, double unit)
    {
        var entries = DecodeEntries(encoded);
        int i = PickWeighted(entries.Select(e => e.Weight).ToList(), unit);
        return i < 0 ? default : entries[i];
    }

    /// <summary>A creature key drawn from a spawner's entry string, or null.</summary>
    public static string? PickEntry(string? encoded, double unit) => PickEntryFull(encoded, unit).Key;

    // ---------------------------------------------------------------- fitting a creature to the halls (the user, 2026-10-18: "Shrink them to fit")

    /// <summary>A creature's body scale in a dungeon: the dressed scale times the dungeon's fit (none: 1).</summary>
    public static float FittedScale(float dressed, float fit) => (dressed > 0f ? dressed : 1f) * (fit > 0f ? fit : 1f);

    /// <summary>The game's path agents (Pathfinding.SetupAgents: radius, height), smallest first: the nav mesh is built per agent from the room colliders.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, float[]>> Agents = new List<KeyValuePair<string, float[]>>
    {
        new KeyValuePair<string, float[]>("Humanoid", new[] { 0.4f, 1.8f }),
        new KeyValuePair<string, float[]>("HumanoidBig", new[] { 0.5f, 2.5f }),
        new KeyValuePair<string, float[]>("HorseSize", new[] { 0.8f, 2.5f }),
        new KeyValuePair<string, float[]>("GoblinBruteSize", new[] { 0.8f, 3.5f }),
        new KeyValuePair<string, float[]>("Abomination", new[] { 1.5f, 5f }),
        new KeyValuePair<string, float[]>("TrollSize", new[] { 1f, 7f }),
        new KeyValuePair<string, float[]>("HugeSize", new[] { 2f, 10f }),
    };

    /// <summary>How much taller than its path agent a creature may be: the agent's height is the nav mesh's headroom, and a ceiling that clears the agent by
    /// less than this still lets the creature pass (the frost cave's doorways go from 2.6 to 3.2 m free height with almost none between: spike 4).</summary>
    public const float AgentHeightSlack = 0.7f;

    /// <summary>
    /// The path agent a creature of capsule <paramref name="radius"/> x <paramref name="height"/> (its scaled size) walks with: the smallest of <see cref="Agents"/> as wide
    /// as it and at most <see cref="AgentHeightSlack"/> lower, but never one bigger than <paramref name="native"/>, the prefab's own (a shrunk troll walks as
    /// a smaller agent; a creature is never given a bigger one than the game gave it). Returns <paramref name="native"/> when nothing smaller fits.
    /// </summary>
    public static string PickAgent(string native, float radius, float height)
    {
        int nativeAt = -1;
        for (int i = 0; i < Agents.Count; i++) if (Agents[i].Key == native) nativeAt = i;
        for (int i = 0; i < Agents.Count; i++)
        {
            float[] a = Agents[i].Value;
            if (a[0] + 0.001f < radius || a[1] + AgentHeightSlack < height) continue;
            if (nativeAt >= 0 && i >= nativeAt) return native;   // nothing smaller than the native one fits
            if (nativeAt < 0) return native;                     // an agent of its own kind (fish, the queen): left as it is
            return Agents[i].Key;
        }
        return native;
    }

    // ---------------------------------------------------------------- the chests (the user, 2026-10-18: "Add UO's chests")

    /// <summary>
    /// Every chest a dungeon should hold, as chest levels: the table's chest weights are the counts (Despise 2, 10, 16, 4), times <paramref name="scale"/>
    /// (rounded per level), shuffled by <paramref name="seed"/> (the generator's: the same seed, the same chest at the same spot). Empty when scale is 0.
    /// </summary>
    public static List<int> ChestPlan(IReadOnlyList<DungeonChest>? chests, double scale, int seed)
    {
        var plan = new List<int>();
        if (chests == null || scale <= 0 || double.IsNaN(scale)) return plan;
        foreach (DungeonChest c in chests.OrderBy(c => c.Level))
            for (int i = 0, n = (int)Math.Round(c.Weight * scale, MidpointRounding.AwayFromZero); i < n; i++) plan.Add(c.Level);
        var rng = new Random(seed);
        for (int i = plan.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            int t = plan[i]; plan[i] = plan[j]; plan[j] = t;
        }
        return plan;
    }

    /// <summary>The chest prefab the game's own rooms of a donor hold (spike 1's survey), for the extra chests; empty when the donor is not known.</summary>
    public static string ChestPrefabOf(string? donor)
    {
        if (string.IsNullOrEmpty(donor)) return "";
        if (donor!.StartsWith("MountainCave", StringComparison.Ordinal) || donor == "Hildir_cave") return "TreasureChest_mountaincave";
        if (donor.StartsWith("Crypt", StringComparison.Ordinal) || donor == "Hildir_crypt") return "TreasureChest_forestcrypt";
        if (donor.StartsWith("SunkenCrypt", StringComparison.Ordinal)) return "TreasureChest_sunkencrypt";
        if (donor.StartsWith("Mistlands_Dvergr", StringComparison.Ordinal)) return "TreasureChest_dvergrtown";
        return "";
    }

    /// <summary>The spots kept for chests: in order, each at least <paramref name="spacing"/> metres from every one kept before it and from <paramref name="taken"/>.</summary>
    public static List<int> Spread(IReadOnlyList<float[]> spots, IReadOnlyList<float[]>? taken, float spacing)
    {
        var kept = new List<int>();
        float s2 = spacing * spacing;
        bool Clear(float[] p, float[] q) => (p[0] - q[0]) * (p[0] - q[0]) + (p[1] - q[1]) * (p[1] - q[1]) + (p[2] - q[2]) * (p[2] - q[2]) >= s2;
        for (int i = 0; i < spots.Count; i++)
        {
            if (taken != null && taken.Any(t => !Clear(spots[i], t))) continue;
            if (kept.Any(k => !Clear(spots[i], spots[k]))) continue;
            kept.Add(i);
        }
        return kept;
    }

    // ---------------------------------------------------------------- names and identity

    /// <summary>
    /// The name a dungeon goes by in the commands: a table dungeon's own name ("Despise"); one of the game's own, its location and its zone ("Crypt3@-512,140"),
    /// since the world holds hundreds of each.
    /// </summary>
    public static string IdOf(string? tableName, string? locationName, int zoneX, int zoneZ) =>
        !string.IsNullOrEmpty(tableName) ? tableName! : (locationName ?? "Dungeon") + "@" + zoneX.ToString(CultureInfo.InvariantCulture) + "," + zoneZ.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Which of <paramref name="ids"/> a typed name means: an exact id (any case) first, then the one id it starts or a table name it equals. -1 when none or
    /// more than one would fit.
    /// </summary>
    public static int Match(IReadOnlyList<string>? ids, string? typed)
    {
        if (ids == null || string.IsNullOrWhiteSpace(typed)) return -1;
        typed = typed!.Trim();
        for (int i = 0; i < ids.Count; i++)
            if (string.Equals(ids[i], typed, StringComparison.OrdinalIgnoreCase)) return i;
        int found = -1;
        for (int i = 0; i < ids.Count; i++)
            if (ids[i] != null && ids[i].StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            {
                if (found >= 0) return -1;
                found = i;
            }
        return found;
    }

    /// <summary>FNV-1a over the bytes: the check that a reset built the same rooms (the generator's s_roomData before and after).</summary>
    public static uint Fnv(byte[]? data)
    {
        uint h = 2166136261;
        if (data == null) return h;
        foreach (byte b in data)
        {
            h ^= b;
            h *= 16777619;
        }
        return h;
    }

    public static uint Fnv(string? text) => Fnv(text == null ? null : Encoding.UTF8.GetBytes(text));
}
