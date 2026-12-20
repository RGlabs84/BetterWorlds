// Ported from VALtima Online Dungeons/DungeonConfig.cs (build 510a91b0, 2026-10-18), by Wubarrk: the same names and defaults, now the world file's "settings" block
// with a runtime override instead of a BepInEx section.

using System;
using BetterWorlds.Dungeons.Rules;

namespace BetterWorlds.Dungeons;

/// <summary>
/// The module's settings (DUNGEONS-DESIGN.md section 2). Precedence, highest first: a runtime assignment to a field (VALtima's "15 Dungeons" section may drive them), the
/// world file's "settings" block, the default. The engine reads the fields, so an assignment takes effect at once. How an assignment is told from a value the engine wrote:
/// the engine remembers what it last wrote into each field (the default, then the file's value); when the file is read again, a field that no longer holds that value was
/// assigned by somebody and keeps it, every other field takes the file's value (or the default again when the file no longer says). Assigning a field the value it already
/// has is no assignment. Raises <see cref="Changed"/> when the engine itself changes a field.
/// </summary>
public sealed class DungeonSettings
{
    public float ResetHours = 3f;            // table dungeons; 0 = no clock
    public bool  ResetGameDungeons = true;   // the game's own interiors
    public float GameResetHours = 3f;
    public bool  SkipUntouched = true;       // a dungeon nobody entered since its build is not reset (the result is identical)
    public bool  PauseInDesignMode = true;
    public float RespawnMultiplier = 1f;     // x the table's spawner delay; written onto each spawner at dress time
    public float ExtraChestScale = 1f;       // x the table's chest counts; 0 = only the rooms' own chests
    public int   MaxResetsPerTick = 1;
    public event Action? Changed;

    // What the engine last wrote into the fields (see the class comment). Starts as the defaults the field initialisers above give.
    private float aResetHours = 3f, aGameResetHours = 3f, aRespawnMultiplier = 1f, aExtraChestScale = 1f;
    private bool aResetGameDungeons = true, aSkipUntouched = true, aPauseInDesignMode = true;
    private int aMaxResetsPerTick = 1;

    /// <summary>
    /// Makes the file layer the given block (null: the file says nothing, so the defaults): every field the engine wrote last time and nobody assigned since takes the block's
    /// value, or its default where the block is silent; a field somebody assigned keeps its value. Returns true (and raises <see cref="Changed"/>) when a field changed.
    /// </summary>
    internal bool ApplyFile(DungeonSettingsBlock? block)
    {
        bool changed = false;
        block ??= new DungeonSettingsBlock();

        float f = block.ResetHours ?? 3f;
        if (ResetHours == aResetHours && ResetHours != f) { ResetHours = f; changed = true; }
        aResetHours = f;
        bool b = block.ResetGameDungeons ?? true;
        if (ResetGameDungeons == aResetGameDungeons && ResetGameDungeons != b) { ResetGameDungeons = b; changed = true; }
        aResetGameDungeons = b;
        f = block.GameResetHours ?? 3f;
        if (GameResetHours == aGameResetHours && GameResetHours != f) { GameResetHours = f; changed = true; }
        aGameResetHours = f;
        b = block.SkipUntouched ?? true;
        if (SkipUntouched == aSkipUntouched && SkipUntouched != b) { SkipUntouched = b; changed = true; }
        aSkipUntouched = b;
        b = block.PauseInDesignMode ?? true;
        if (PauseInDesignMode == aPauseInDesignMode && PauseInDesignMode != b) { PauseInDesignMode = b; changed = true; }
        aPauseInDesignMode = b;
        f = block.RespawnMultiplier ?? 1f;
        if (RespawnMultiplier == aRespawnMultiplier && RespawnMultiplier != f) { RespawnMultiplier = f; changed = true; }
        aRespawnMultiplier = f;
        f = block.ExtraChestScale ?? 1f;
        if (ExtraChestScale == aExtraChestScale && ExtraChestScale != f) { ExtraChestScale = f; changed = true; }
        aExtraChestScale = f;
        int i = block.MaxResetsPerTick ?? 1;
        if (MaxResetsPerTick == aMaxResetsPerTick && MaxResetsPerTick != i) { MaxResetsPerTick = i; changed = true; }
        aMaxResetsPerTick = i;

        if (changed) RaiseChanged();
        return changed;
    }

    /// <summary>Which fields hold a runtime assignment (a value other than the one the engine last wrote), by the file's name for them.</summary>
    internal string[] Overridden()
    {
        var list = new System.Collections.Generic.List<string>();
        if (ResetHours != aResetHours) list.Add("resetHours");
        if (ResetGameDungeons != aResetGameDungeons) list.Add("resetGameDungeons");
        if (GameResetHours != aGameResetHours) list.Add("gameResetHours");
        if (SkipUntouched != aSkipUntouched) list.Add("skipUntouched");
        if (PauseInDesignMode != aPauseInDesignMode) list.Add("pauseInDesignMode");
        if (RespawnMultiplier != aRespawnMultiplier) list.Add("respawnMultiplier");
        if (ExtraChestScale != aExtraChestScale) list.Add("extraChestScale");
        if (MaxResetsPerTick != aMaxResetsPerTick) list.Add("maxResetsPerTick");
        return list.ToArray();
    }

    /// <summary>Tells the subscribers (the Studio tab, VALtima's "15 Dungeons" section) that settings changed. A handler that throws does not stop the others.</summary>
    internal void RaiseChanged()
    {
        Action? handlers = Changed;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception) { /* a handler must not throw; the engine goes on */ }
        }
    }
}
