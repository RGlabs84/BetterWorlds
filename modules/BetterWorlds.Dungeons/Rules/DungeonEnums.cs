// Ported from VALtima Online Dungeons/ (build 510a91b0, 2026-10-18), by Wubarrk.
// The public enums of the API (DUNGEONS-DESIGN.md section 2). Pure: no game types, so the offline harness compiles this very file.

namespace BetterWorlds.Dungeons;

/// <summary>Table: has a row in the table (dressed). Game: the game's own interior (the clock only).</summary>
public enum DungeonKind { Table, Game }

public enum DungeonState { Idle, Due, Occupied, Paused, Disabled, Resetting }

/// <summary>Clock: the timer. Admin: a console command. Forced: an admin's "force" (ignores the kind's switch, the mouth and a veto; never a player inside).</summary>
public enum ResetMode { Clock, Admin, Forced }

/// <summary>What a reset tick decides for one dungeon (plus Vetoed and Refused, which the engine adds after the decision).</summary>
public enum ResetVerdict
{
    /// <summary>Reset it now.</summary>
    Reset,
    /// <summary>Its time has not come.</summary>
    NotDue,
    /// <summary>A player is inside: wait (no reset ever runs over a player, forced or not).</summary>
    Occupied,
    /// <summary>Resets of its kind are switched off and the admin did not force it.</summary>
    Disabled,
    /// <summary>A player stands in its zone (at the mouth): an admin's plain reset waits; a forced one and the timer go ahead.</summary>
    Nearby,
    /// <summary>A ResetStarting handler cancelled it.</summary>
    Vetoed,
    /// <summary>The engine could not or would not (not the server, rooms differ with something to keep, no generator ...).</summary>
    Refused,
}

public enum PlaceStatus { Pinned, Installing, Installed, AlreadyThere, Refused }
