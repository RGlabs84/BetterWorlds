using System;
using BepInEx.Configuration;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The per-machine map settings in the BepInEx config (section <c>[Maps]</c>): Compact Maps, Map Memory, Max Map Size. They are not part of a world and are never synced, because a tiled map reads exactly the values a flat
/// one does. Each applies at once where it can (the tile cache reads Map Memory at every sweep; the next map read uses the other two).
/// </summary>
internal static class MapsConfig
{
    private static ConfigEntry<CompactMapsMode>? compact;
    private static ConfigEntry<int>? memory;
    private static ConfigEntry<int>? maxSize;

    internal static void Bind(ConfigFile config)
    {
        compact = config.Bind("Maps", "Compact Maps", CompactMapsMode.Auto,
            "Whether big maps are kept as compressed tiles of 128 x 128 pixels in memory, decoded when first read. Auto (default): a map more than 8192 pixels across is tiled, a smaller one is held flat. " +
            "On: every map is tiled. Off: no map is tiled and a picture more than 8192 pixels across is refused. Every map reads exactly the same values either way. Applies to the next map that is read.");
        memory = config.Bind("Maps", "Map Memory", 512,
            new ConfigDescription("Megabytes (64 to 65536) the decoded tiles of every tiled map may take together. Past this, the tiles read least recently are dropped and decoded again when read again. " +
                                  "512 holds every tile of an 8192 pixel map; a 16384 pixel map decodes to more than that (a heightmap's tiles are 537 MB), and a server short of memory can use less. Applies at once.",
                new AcceptableValueRange<int>(64, 65536)));
        maxSize = config.Bind("Maps", "Max Map Size", MapsSettings.LargestMapSize,
            new ConfigDescription("The largest map, in pixels across, that this machine reads from a picture file: 4096, 8192 or 16384. A bigger picture is refused before it is read, with a line in the log, and the world is made without that map. " +
                                  "Applies the next time a map is read.",
                new AcceptableValueList<int>(4096, 8192, 16384)));
        Apply();
        compact.SettingChanged += (_, __) => Apply();
        memory.SettingChanged += (_, __) => Apply();
        maxSize.SettingChanged += (_, __) => Apply();
    }

    private static void Apply()
    {
        try
        {
            if (compact != null) MapsSettings.Compact = compact.Value;
            if (memory != null) MapsSettings.MapMemoryMegabytes = memory.Value;
            if (maxSize != null) MapsSettings.MaxMapSize = maxSize.Value;
        }
        catch (Exception ex)
        {
            MapLog.Warn($"[Maps] The [Maps] settings could not be applied: {ex.Message}");
        }
    }
}
