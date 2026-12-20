// Ported from VALtima Online Dungeons/DungeonKeys.cs (build 510a91b0, 2026-10-18), by Wubarrk; renamed to bw_dg* (VALtima's VALtima_Dg* keys were never staged to a real world).
// The ZDO key NAMES of the module (DUNGEONS-DESIGN.md 3.4). They are PERMANENT once a world has been saved with them: a dungeon's generator carries its identity, its
// clock and the facts a reset needs (so the clock persists with the world save and needs no sidecar file); a table dungeon's spawners carry their entries, so the
// client that owns one needs no table. Pure strings so the offline harness holds the golden list; the game side adds the hashes (Core/DungeonKeys.cs, P2).

using System.Collections.Generic;

namespace BetterWorlds.Dungeons.Rules;

public static class DungeonKeyNames
{
    // ---- on the generator (DungeonGenerator's ZDO, beside the game's own s_roomData)
    /// <summary>string: the dungeon's name (a table's, else the location's prefab name). Present means "BetterDungeons has looked at it".</summary>
    public const string Name = "bw_dg";
    /// <summary>string: the ZoneLocation it was built by (the alias for a table dungeon).</summary>
    public const string Location = "bw_dg_loc";
    /// <summary>string: the vanilla donor; the reset falls back to it if the alias is gone.</summary>
    public const string Donor = "bw_dg_donor";
    /// <summary>int: 1 for a dungeon of the table, 0 for one of the game's own.</summary>
    public const string Table = "bw_dg_tbl";
    /// <summary>long: the world's time (ZNet.GetTime().Ticks) of its last build: its generation, its install or its last reset.</summary>
    public const string Reset = "bw_dg_reset";
    /// <summary>int: how many resets it has had.</summary>
    public const string Resets = "bw_dg_resets";
    /// <summary>Vector3 x2: the interior's box (DungeonGenerator.m_zoneCenter and m_zoneSize as Generate set them).</summary>
    public const string Center = "bw_dg_c";
    public const string Size = "bw_dg_s";
    /// <summary>Vector3, Quaternion, int: where the location stands, its turn and its seed: what a reset builds it again from.</summary>
    public const string LocPos = "bw_dg_lp";
    public const string LocRot = "bw_dg_lr";
    public const string LocSeed = "bw_dg_ls";
    /// <summary>int: the generator's own seed.</summary>
    public const string Seed = "bw_dg_seed";
    /// <summary>int: FNV of s_roomData when it was built: the check that a reset built the same rooms.</summary>
    public const string Rooms = "bw_dg_rooms";
    /// <summary>int: 1 once a player was seen inside.</summary>
    public const string Touched = "bw_dg_touched";

    // ---- on a spawner of a table dungeon (CreatureSpawner's ZDO)
    /// <summary>string: the entries ("Lizardman:45,Ettin:42:0.81"), drawn by weight for each creature it makes.</summary>
    public const string Entries = "bw_dg_sp";
    /// <summary>string: the dungeon it belongs to (also on its creatures).</summary>
    public const string Of = "bw_dg_of";
    /// <summary>float: the delay range and the delay drawn for the next creature, minutes.</summary>
    public const string MinMinutes = "bw_dg_min";
    public const string MaxMinutes = "bw_dg_max";
    public const string NextMinutes = "bw_dg_next";
    /// <summary>float: the respawn multiplier at dress time (so a client reads no setting).</summary>
    public const string Mult = "bw_dg_mult";

    // ---- on a chest of a table dungeon
    /// <summary>int: the table's chest level.</summary>
    public const string ChestLevel = "bw_dg_chest";
    /// <summary>int: 1 on a chest the engine placed (beyond the rooms' own).</summary>
    public const string ExtraChest = "bw_dg_extra";

    // ---- on a creature of a dungeon
    /// <summary>string: the path agent it walks with, chosen for its scaled size: every machine that wakes it sets it.</summary>
    public const string Agent = "bw_dg_agent";

    /// <summary>All 23, in the order above (the golden list the harness compares).</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        Name, Location, Donor, Table, Reset, Resets, Center, Size, LocPos, LocRot, LocSeed, Seed, Rooms, Touched,
        Entries, Of, MinMinutes, MaxMinutes, NextMinutes, Mult,
        ChestLevel, ExtraChest,
        Agent,
    };
}
