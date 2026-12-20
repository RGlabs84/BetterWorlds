using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>One default key or button binding of Valheim 1.0.17 (what the game reads for it).</summary>
public sealed class VanillaBinding
{
    /// <summary>What it does, in words.</summary>
    public readonly string Action;
    /// <summary>The <c>ZInput</c> button name (<c>ZInput.GetButton("OpenRadial")</c>), or "" for a key the code reads directly (<c>ZInput.GetKeyDown(KeyCode.F9)</c>).</summary>
    public readonly string Button;
    public readonly KeyCode Key;
    /// <summary>Only active with cheats / debug mode, or only in menus, or only with a modifier held: a clash is a nuisance, not a conflict in normal play.</summary>
    public readonly bool Minor;

    public VanillaBinding(string action, string button, KeyCode key, bool minor = false)
    {
        Action = action; Button = button; Key = key; Minor = minor;
    }

    public override string ToString() => $"{Action} ({VanillaKeys.Label(Key)})";
}

/// <summary>
/// The default keys of Valheim 1.0.17, so BetterWorlds hotkeys can be chosen (and checked) against them. Sources: <c>ZInput.Initialize</c> in
/// assembly_utils (every <c>AddButton</c> default; the Input System key numbers are letters A=15 ... Z=40, digits 41..50, F1=94 ...) and every
/// <c>ZInput.GetKey / GetKeyDown(KeyCode.X)</c> in assembly_valheim. Gamepad bindings are not listed (they cannot collide with a keyboard key).
/// Players can rebind the "rebindable" ones; <see cref="StudioHotkeys.MasksButton"/> asks the game for the current key of a letter or digit binding.
/// </summary>
public static class VanillaKeys
{
    public static readonly IReadOnlyList<VanillaBinding> All = new List<VanillaBinding>
    {
        // ---- ZInput buttons (rebindable in the game's settings)
        new("Move forward", "Forward", KeyCode.W), new("Move left", "Left", KeyCode.A), new("Move backward", "Backward", KeyCode.S), new("Move right", "Right", KeyCode.D),
        new("Interact / use", "Use", KeyCode.E), new("Sheathe / hide weapons", "Hide", KeyCode.R), new("Jump", "Jump", KeyCode.Space),
        new("Crouch", "Crouch", KeyCode.LeftControl), new("Run", "Run", KeyCode.LeftShift), new("Alternative placement (hold)", "AltPlace", KeyCode.LeftShift),
        new("Toggle walk", "ToggleWalk", KeyCode.C), new("Auto run", "AutoRun", KeyCode.Q), new("Sit", "Sit", KeyCode.X), new("Guardian power", "GP", KeyCode.F),
        new("Inventory", "Inventory", KeyCode.Tab), new("Map", "Map", KeyCode.M), new("Map zoom out", "MapZoomOut", KeyCode.Comma), new("Map zoom in", "MapZoomIn", KeyCode.Period),
        new("Menu / back", "Escape", KeyCode.Escape), new("Previous tab", "TabLeft", KeyCode.Q), new("Next tab", "TabRight", KeyCode.E),
        new("Auto pickup", "AutoPickup", KeyCode.V), new("Console", "Console", KeyCode.F5), new("Radial menu", "OpenRadial", KeyCode.G), new("Emote wheel", "OpenEmote", KeyCode.T),
        new("Chat", "Chat", KeyCode.Return),
        new("Hotbar 1", "Hotbar1", KeyCode.Alpha1), new("Hotbar 2", "Hotbar2", KeyCode.Alpha2), new("Hotbar 3", "Hotbar3", KeyCode.Alpha3), new("Hotbar 4", "Hotbar4", KeyCode.Alpha4),
        new("Hotbar 5", "Hotbar5", KeyCode.Alpha5), new("Hotbar 6", "Hotbar6", KeyCode.Alpha6), new("Hotbar 7", "Hotbar7", KeyCode.Alpha7), new("Hotbar 8", "Hotbar8", KeyCode.Alpha8),
        new("Attack / place", "Attack", KeyCode.Mouse0), new("Block", "Block", KeyCode.Mouse1), new("Secondary attack", "SecondaryAttack", KeyCode.Mouse2),
        new("Build menu", "BuildMenu", KeyCode.Mouse1), new("Remove piece", "Remove", KeyCode.Mouse2),

        // ---- keys the code reads directly (not rebindable)
        new("Mouse capture toggle (with Ctrl)", "", KeyCode.F1, minor: true), new("Connection info", "", KeyCode.F2), new("Hide HUD (with Ctrl)", "", KeyCode.F3, minor: true),
        new("Key hints", "", KeyCode.F9), new("Screenshot / free camera", "", KeyCode.F11),
        new("Skip music (with Shift)", "", KeyCode.N, minor: true), new("Refresh server list (menu)", "", KeyCode.R, minor: true), new("Join code (popup)", "", KeyCode.J, minor: true),
        new("Menu navigation", "", KeyCode.UpArrow, minor: true), new("Menu navigation", "", KeyCode.DownArrow, minor: true),
        new("Menu navigation", "", KeyCode.LeftArrow, minor: true), new("Menu navigation", "", KeyCode.RightArrow, minor: true),
        // cheat / debug mode only
        new("Debug: fly", "", KeyCode.Z, minor: true), new("Debug: free building", "", KeyCode.B, minor: true),
        new("Debug: kill enemies", "", KeyCode.K, minor: true), new("Debug: command", "", KeyCode.L, minor: true),
    };

    /// <summary>Letters that nothing in the game uses, not even with cheats: the safe choice for a new hotkey.</summary>
    public static readonly IReadOnlyList<KeyCode> FreeLetters = new[] { KeyCode.H, KeyCode.I, KeyCode.O, KeyCode.P, KeyCode.U, KeyCode.Y };

    /// <summary>Every default binding on <paramref name="key"/>.</summary>
    public static IReadOnlyList<VanillaBinding> Using(KeyCode key) => All.Where(b => b.Key == key).ToList();

    /// <summary>The bindings on <paramref name="key"/> that matter in normal play (not cheat-only, menu-only or modifier-only ones).</summary>
    public static IReadOnlyList<VanillaBinding> MajorUsing(KeyCode key) => All.Where(b => b.Key == key && !b.Minor).ToList();

    /// <summary>"Radial menu, Emote wheel" for a clashing key, or "" when the game does not use it.</summary>
    public static string Describe(KeyCode key, bool includeMinor = true)
    {
        IEnumerable<VanillaBinding> list = includeMinor ? All.Where(b => b.Key == key) : All.Where(b => b.Key == key && !b.Minor);
        return string.Join(", ", list.Select(b => b.Action).Distinct());
    }

    internal static string? LetterOrDigit(KeyCode key)
    {
        if (key >= KeyCode.A && key <= KeyCode.Z) return ((char)('A' + (key - KeyCode.A))).ToString();
        if (key >= KeyCode.Alpha0 && key <= KeyCode.Alpha9) return ((char)('0' + (key - KeyCode.Alpha0))).ToString();
        return null;
    }

    /// <summary>A short label for a key, for UI texts: "H", "1", "Left Alt", "Left mouse".</summary>
    public static string Label(KeyCode key)
    {
        string? ld = LetterOrDigit(key);
        if (ld != null) return ld;
        switch (key)
        {
            case KeyCode.None: return "unbound";
            case KeyCode.LeftAlt: return "Left Alt";
            case KeyCode.RightAlt: return "Right Alt";
            case KeyCode.LeftShift: return "Left Shift";
            case KeyCode.RightShift: return "Right Shift";
            case KeyCode.LeftControl: return "Left Ctrl";
            case KeyCode.RightControl: return "Right Ctrl";
            case KeyCode.Mouse0: return "Left mouse";
            case KeyCode.Mouse1: return "Right mouse";
            case KeyCode.Mouse2: return "Middle mouse";
            case KeyCode.Return: return "Enter";
            case KeyCode.Comma: return ",";
            case KeyCode.Period: return ".";
            default: return key.ToString();
        }
    }
}
