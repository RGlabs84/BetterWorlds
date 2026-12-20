using System;
using UnityEngine;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// Collects Studio edits and writes the config once the user has stopped touching controls for a moment.
/// Nothing is ever written until the user actually changed something (no defaults are written on first run).
/// </summary>
public sealed class DebouncedSave
{
    private float due = -1f;
    public string Status = "";

    /// <summary>True while a change is waiting to be written.</summary>
    public bool Pending => due >= 0f;

    public void Touch(float delaySeconds = 1.0f) => due = Time.realtimeSinceStartup + delaySeconds;

    public void Cancel() { due = -1f; Status = ""; }

    /// <summary>Call every frame; runs <paramref name="write"/> (returns true when the file was written) once the delay has passed, or immediately when <paramref name="force"/>.</summary>
    public void Poll(Func<bool> write, bool force = false)
    {
        if (due < 0f) return;
        if (!force && Time.realtimeSinceStartup < due) return;
        due = -1f;
        bool ok;
        try { ok = write(); } catch { ok = false; }
        Status = ok ? "Saved." : "Not saved (remote client, frozen world or write error - see the log).";
    }
}
