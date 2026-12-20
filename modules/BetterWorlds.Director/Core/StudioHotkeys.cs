using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Registry of the keys BetterWorlds tools hold down in game (brushes). While such a key is physically held and its tool is active, the game's own
/// actions on the same physical key must not fire - otherwise holding the sculpt key also opens the radial menu. The registry only ANSWERS the question
/// (<see cref="MasksKey"/> / <see cref="MasksButton"/>); the answer is applied by the Director's ZInput postfixes
/// (<c>GetButtonDown / GetButton / GetButtonUp(string)</c> and <c>GetKey / GetKeyDown / GetKeyUp(KeyCode, bool)</c>): if <c>__result</c> is true and the
/// query says masked, set <c>__result = false</c>. BetterWorlds reads its own tool keys with UnityEngine.Input, which is not affected.
/// </summary>
public static class StudioHotkeys
{
    private sealed class Entry
    {
        public string Id = "";
        public Func<KeyCode> Key = () => KeyCode.None;
        public Func<bool> InUse = () => false;
    }

    private static readonly List<Entry> Entries = new();
    private static readonly List<KeyCode> held = new();
    private static int heldFrame = -1;

    /// <summary>Set by the Director when its ZInput postfixes call <see cref="MasksButton"/> / <see cref="MasksKey"/>; the studio words its hints accordingly.</summary>
    public static bool HookInstalled { get; set; }

    /// <summary>A tool registers its key. <paramref name="inUse"/> says whether the tool is switched on (the key is only a tool key then).</summary>
    public static void Register(string id, Func<KeyCode> key, Func<bool> inUse)
    {
        lock (Entries)
        {
            Entries.RemoveAll(e => e.Id == id);
            Entries.Add(new Entry { Id = id, Key = key, InUse = inUse });
        }
    }

    public static void Unregister(string id)
    {
        lock (Entries) Entries.RemoveAll(e => e.Id == id);
    }

    /// <summary>
    /// The ids of the registered tools (any module) whose key is <paramref name="key"/> right now, except <paramref name="exceptId"/>; for clash warnings when a
    /// tool's key is configured. Tools that are switched off still count: the key is theirs as soon as they are switched on.
    /// </summary>
    public static List<string> ToolsUsing(KeyCode key, string? exceptId = null)
    {
        var result = new List<string>();
        if (key == KeyCode.None) return result;
        lock (Entries)
        {
            foreach (Entry e in Entries)
            {
                if (exceptId != null && e.Id == exceptId) continue;
                try { if (e.Key() == key) result.Add(e.Id); }
                catch { /* a broken tool never reports a clash */ }
            }
        }
        return result;
    }

    /// <summary>The registered keys that are held right now by an active tool (evaluated once per frame).</summary>
    private static List<KeyCode> Held()
    {
        int frame = Time.frameCount;
        if (frame == heldFrame) return held;
        heldFrame = frame;
        held.Clear();
        lock (Entries)
        {
            foreach (Entry e in Entries)
            {
                try
                {
                    KeyCode k = e.Key();
                    if (k != KeyCode.None && e.InUse() && Input.GetKey(k) && !held.Contains(k)) held.Add(k);
                }
                catch { /* a broken tool never masks anything */ }
            }
        }
        return held;
    }

    /// <summary>True while a tool key is held, so the caller can skip the rest cheaply.</summary>
    public static bool AnyHeld => Held().Count > 0;

    /// <summary>The game is asking about this physical key (<c>ZInput.GetKey*</c>): should it say "not pressed"?</summary>
    public static bool MasksKey(KeyCode key)
    {
        List<KeyCode> h = Held();
        return h.Count > 0 && h.Contains(key);
    }

    /// <summary>The game is asking about this named button (<c>ZInput.GetButton*("OpenRadial")</c>): is it bound to a key a tool is holding?</summary>
    public static bool MasksButton(string button)
    {
        List<KeyCode> h = Held();
        if (h.Count == 0 || string.IsNullOrEmpty(button)) return false;
        foreach (KeyCode k in h)
            if (ButtonUsesKey(button, k)) return true;
        return false;
    }

    /// <summary>
    /// Is <paramref name="button"/> currently bound to <paramref name="key"/>? Letters and digits are checked against the game's CURRENT binding
    /// (<c>ZInput.GetBoundKeyString</c>, which follows a rebind); anything else against the default table.
    /// </summary>
    public static bool ButtonUsesKey(string button, KeyCode key)
    {
        string? letter = LetterOrDigit(key);
        if (letter != null)
        {
            string bound = BoundKeyString(button);
            if (bound.Length > 0) return string.Equals(bound, letter, StringComparison.OrdinalIgnoreCase);
        }
        foreach (VanillaBinding b in VanillaKeys.All)
            if (b.Key == key && string.Equals(b.Button, button, StringComparison.Ordinal)) return true;
        return false;
    }

    // ZInput.GetBoundKeyString builds a string every call, and the ZInput postfixes ask for every button the game polls (dozens a frame) while a tool key is held. The answers are
    // cached per button and dropped once a second (a rebind shows up within that), and whenever ZInput is a different instance. Main thread only (the ZInput postfixes are).
    private const float BoundCacheSeconds = 1f;
    private static readonly Dictionary<string, string> boundCache = new Dictionary<string, string>(StringComparer.Ordinal);
    private static float boundCacheAt = float.NegativeInfinity;
    private static object? boundCacheFor;

    private static string BoundKeyString(string button)
    {
        try
        {
            ZInput? input = ZInput.instance;
            if (input == null) return "";
            float now = Time.unscaledTime;
            if (!ReferenceEquals(boundCacheFor, input) || now - boundCacheAt >= BoundCacheSeconds || now < boundCacheAt)
            {
                boundCache.Clear();
                boundCacheFor = input;
                boundCacheAt = now;
            }
            if (!boundCache.TryGetValue(button, out string? bound))
            {
                bound = input.GetBoundKeyString(button, emptyStringOnMissing: true) ?? "";
                boundCache[button] = bound;
            }
            return bound;
        }
        catch
        {
            return "";      // (the table answers instead)
        }
    }

    /// <summary>Forgets the cached bindings (call after a rebind to have it seen at once; otherwise it is seen within a second).</summary>
    public static void BindingsChanged() => boundCacheAt = float.NegativeInfinity;

    private static string? LetterOrDigit(KeyCode key) => VanillaKeys.LetterOrDigit(key);

    /// <summary>A short label for a key, for UI texts: "H", "1", "Left Alt", "Left mouse".</summary>
    public static string Label(KeyCode key) => VanillaKeys.Label(key);
}
