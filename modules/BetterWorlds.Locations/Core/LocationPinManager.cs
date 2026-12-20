using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// Shows the cairn waymarkers as LOCAL minimap pins (<c>Minimap.AddPin(..., save: false)</c>).
/// They are not world objects and not saved with the character; they exist only on this machine while the world is loaded.
/// </summary>
public static class LocationPinManager
{
    public const string PinPrefix = "Cairn marker: ";

    private static readonly List<Minimap.PinData> Pins = new();
    private static int builtVersion = -1;
    private static float nextCheck;

    public static int PinCount => Pins.Count;

    /// <summary>Call from a plugin Update. Cheap when nothing changed.</summary>
    public static void Tick()
    {
        if (Time.realtimeSinceStartup < nextCheck) return;
        nextCheck = Time.realtimeSinceStartup + 1.0f;

        Minimap? map = Minimap.instance;
        if (map == null || Player.m_localPlayer == null)
        {
            // Minimap gone (back at the menu): forget stale handles without touching destroyed objects.
            if (Pins.Count > 0 && map == null) Pins.Clear();
            builtVersion = -1;
            return;
        }

        bool stale = builtVersion != LocationFilterEngine.WaymarkerVersion;
        if (!stale && Pins.Count > 0)
        {
            // Minimap.ClearPins (profile load) wipes every pin, ours included.
            try { stale = !map.m_pins.Contains(Pins[0]); } catch { stale = true; }
        }
        if (!stale) return;

        RemoveAll();
        builtVersion = LocationFilterEngine.WaymarkerVersion;
        if (!LocationFilterEngine.EnableCairnWaymarking) return;

        foreach (var wm in LocationFilterEngine.RegisteredWaymarkers)
        {
            if (wm == null) continue;
            Vector3 pos = LocationFilterEngine.ResolveWaymarkerPosition(wm);
            string label = PinPrefix + (string.IsNullOrWhiteSpace(wm.name) ? "unnamed" : wm.name);
            try
            {
                Pins.Add(map.AddPin(pos, Minimap.PinType.Icon3, label, save: false, isChecked: false));
            }
            catch (Exception ex)
            {
                LocationFilterEngine.Log?.LogWarning($"[BetterLocations] Could not add map pin '{label}': {ex.Message}");
            }
        }
    }

    /// <summary>Removes our pins (world unload, config reload). Safe when the minimap no longer exists.</summary>
    public static void RemoveAll()
    {
        Minimap? map = Minimap.instance;
        if (map != null)
        {
            foreach (var pin in Pins)
            {
                try { map.RemovePin(pin); } catch { /* already gone */ }
            }
        }
        Pins.Clear();
    }

    public static void Reset()
    {
        RemoveAll();
        builtVersion = -1;
        nextCheck = 0f;
    }
}
