// The public types of the BetterDungeons API (DUNGEONS-DESIGN.md section 2, DUNGEONS-API-FOR-VALTIMA.md). Read only snapshots: the registry builds a new one when a dungeon changes.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

// ---------------------------------------------------------------- the registry (read only)

public sealed class DungeonInfo
{
    public string Id { get; }            // table name ("Despise") or "Crypt3@-512,140"
    public string Name { get; }          // table name, or the location's prefab name
    public DungeonKind Kind { get; }
    public string Location { get; }      // the ZoneLocation the game built (the alias for a table dungeon)
    public string Donor { get; }         // the vanilla location behind it ("MountainCave02")
    public Vector2s Zone { get; }
    public Vector3 Entrance { get; }     // where the location stands on the surface
    public Box Interior { get; }         // the generator's box, y about ground + 5000 (BetterWorlds.Dungeons.Rules.Box)
    public long BuiltTicks { get; }      // world time (ZNet.GetTime().Ticks) of the last build / install / reset
    public int Resets { get; }
    public bool Touched { get; }         // a player has been seen inside since the last build
    public int Seed { get; }
    public DungeonState State { get; }

    internal DungeonInfo(string id, string name, DungeonKind kind, string location, string donor, Vector2s zone, Vector3 entrance, Box interior,
                         long builtTicks, int resets, bool touched, int seed, DungeonState state)
    {
        Id = id; Name = name; Kind = kind; Location = location; Donor = donor; Zone = zone; Entrance = entrance; Interior = interior;
        BuiltTicks = builtTicks; Resets = resets; Touched = touched; Seed = seed; State = state;
    }
}

// ---------------------------------------------------------------- placement

public sealed class PlaceRequest
{
    public string Name = "";             // table name ("BritainGraveyard"); the dungeon's Id
    public string Donor = "";            // a vanilla location: "Crypt3"
    public float X, Z;                   // world coordinates of the mouth
    public string? Alias;                // ZoneLocation name to register (default "BD_" + name without symbols)
    public string? Dresser, ChestFiller; // which seams dress it (null: from the table row, else default)
    public bool Persist;                 // write or update the row in the world's betterdungeons.json
    public bool AllowGenerated = true;   // install in place when the zone is already generated and not protected
}

public readonly struct PlaceResult
{
    public PlaceStatus Status { get; }
    public string Message { get; }       // the reason for a refusal; for Pinned/Installed the zone, position, donor
    public Vector2s Zone { get; }
    public Vector3 Position { get; }     // after the game's clamp into the zone and the ground height

    internal PlaceResult(PlaceStatus status, string message, Vector2s zone, Vector3 position)
    {
        Status = status; Message = message; Zone = zone; Position = position;
    }

    internal static PlaceResult Refused(string message) => new PlaceResult(PlaceStatus.Refused, message, default, default);
}

// ---------------------------------------------------------------- reset

public sealed class ResetOutcome
{
    public DungeonInfo Dungeon { get; }
    public ResetVerdict Verdict { get; }
    public string Message { get; }
    public int Removed { get; }
    public int Kept { get; }             // tombstones, characters, keep-rule objects
    public int Made { get; }
    public bool RoomsIdentical { get; }

    internal ResetOutcome(DungeonInfo dungeon, ResetVerdict verdict, string message, int removed = 0, int kept = 0, int made = 0, bool roomsIdentical = false)
    {
        Dungeon = dungeon; Verdict = verdict; Message = message; Removed = removed; Kept = kept; Made = made; RoomsIdentical = roomsIdentical;
    }
}

public sealed class ResetStartingArgs
{
    public DungeonInfo Dungeon { get; }
    public ResetMode Mode { get; }

    /// <summary>The reason given to <see cref="Cancel"/>, or null when nobody cancelled.</summary>
    internal string? CancelReason { get; private set; }

    internal ResetStartingArgs(DungeonInfo dungeon, ResetMode mode)
    {
        Dungeon = dungeon; Mode = mode;
    }

    /// <summary>Vetoes a clock or admin reset (a forced reset ignores vetoes).</summary>
    public void Cancel(string reason) => CancelReason = string.IsNullOrEmpty(reason) ? "cancelled" : reason;
}

public sealed class DungeonBuiltArgs
{
    public DungeonInfo Dungeon { get; }
    public bool IsReset { get; }
    public int Chests { get; }
    public int Spawners { get; }
    public int Creatures { get; }

    internal DungeonBuiltArgs(DungeonInfo dungeon, bool isReset, int chests, int spawners, int creatures)
    {
        Dungeon = dungeon; IsReset = isReset; Chests = chests; Spawners = spawners; Creatures = creatures;
    }
}
