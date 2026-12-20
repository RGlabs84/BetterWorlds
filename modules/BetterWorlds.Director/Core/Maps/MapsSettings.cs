// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Threading;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>Whether big maps are kept as compressed tiles (<c>[Maps] Compact Maps</c> in the BepInEx config).</summary>
public enum CompactMapsMode
{
    /// <summary>The default: a map more than 8192 px across is held as tiles, a smaller one flat.</summary>
    Auto = 0,
    /// <summary>Every map is held as tiles.</summary>
    On = 1,
    /// <summary>No map is tiled; a picture more than 8192 px across is refused.</summary>
    Off = 2,
}

/// <summary>
/// The per-machine map settings: how big a picture may be, when a map is held as tiles and how much memory the decoded tiles may take. They are NOT part of a world and are never synced
/// (a tiled map reads exactly the values a flat one does). The Maps module binds them to the BepInEx config; a test sets them directly. Safe to read from any thread.
/// </summary>
public static class MapsSettings
{
    /// <summary>The largest picture, in pixels across, that is read at all (268 million pixels; 537 MB as 16-bit grey).</summary>
    public const int LargestMapSize = 16384;

    /// <summary>A picture more than this many pixels across is held as tiles under <see cref="CompactMapsMode.Auto"/> and refused under <see cref="CompactMapsMode.Off"/>.</summary>
    public const int CompactAbove = 8192;

    /// <summary>The default <see cref="MapMemoryBytes"/>: 512 MB holds every tile of a map of 8192 px and some of a 16384 px one.</summary>
    public const long DefaultMapMemoryBytes = 512L << 20;

    private static int compact = (int)CompactMapsMode.Auto;
    private static long mapMemory = DefaultMapMemoryBytes;
    private static int maxMapSize = LargestMapSize;

    public static CompactMapsMode Compact
    {
        get => (CompactMapsMode)Volatile.Read(ref compact);
        set => Volatile.Write(ref compact, (int)value);
    }

    /// <summary>The budget of the decoded tiles of every tiled map together, in bytes (64 MB to 64 GB). Read at each cache sweep, so a change applies at once.</summary>
    public static long MapMemoryBytes
    {
        get => Interlocked.Read(ref mapMemory);
        set => Interlocked.Exchange(ref mapMemory, Math.Max(64L << 20, Math.Min(64L << 30, value)));
    }

    /// <summary>The same in megabytes (the BepInEx entry).</summary>
    public static int MapMemoryMegabytes
    {
        get => (int)(MapMemoryBytes >> 20);
        set => MapMemoryBytes = (long)value << 20;
    }

    /// <summary>The largest picture this machine reads, in pixels across: 4096, 8192 or 16384 (anything else is moved to the next lower of those, at least 4096).</summary>
    public static int MaxMapSize
    {
        get => Volatile.Read(ref maxMapSize);
        set => Volatile.Write(ref maxMapSize, value >= LargestMapSize ? LargestMapSize : value >= 8192 ? 8192 : 4096);
    }

    /// <summary>Whether a map <paramref name="size"/> px across is held as tiles. False means flat; <paramref name="refusal"/> is set instead when it can be held neither way on this machine's settings.</summary>
    public static bool UseTiles(int size, out string? refusal)
    {
        refusal = null;
        switch (Compact)
        {
            case CompactMapsMode.On: return true;
            case CompactMapsMode.Off:
                if (size > CompactAbove)
                    refusal = $"it is {size} px across and Compact Maps is Off, which holds a map flat only up to {CompactAbove} px (set [Maps] Compact Maps to Auto)";
                return false;
            default: return size > CompactAbove;
        }
    }

    /// <summary>Restores every setting to its default (offline tests).</summary>
    public static void ResetToDefaults()
    {
        Compact = CompactMapsMode.Auto;
        MapMemoryBytes = DefaultMapMemoryBytes;
        MaxMapSize = LargestMapSize;
    }
}
