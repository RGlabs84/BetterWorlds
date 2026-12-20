// Portions derived from Better Continents 10 (WorldSectors.SectorMap, tools/sector-tests), LGPL-2.1, by Wubarrk. Adapted for BetterWorlds.
//
// The "wide" sector map: BC10's mapping, exactly. A wide Better Continents save (chunk numbers up to (255, 255), the moved block at chunk (159, 0))
// is read and written with the same chunk numbers, so it loads unchanged. Do NOT change a line of arithmetic here: SectorMapTests compares every
// zone of the 2048 x 2048 map with BC10's own SectorMap, compiled side by side.
//
// The sector array is the chunk grid: the chunk of a sector is the sector's 8 x 8 block in the array, so the game's own loops over the chunk grid
// (GetSaveClonePerChunk) and the zones of a chunk (AddObjectsPerChunk) need nothing but wider constants. A zone's place along an axis is
// (zone + 256) modulo 2048: zones -256 to 255 are 0 to 511 as in the game, zones 256 to 1023 follow them (512 to 1279), and zones -1024 to -257 come
// last (1280 to 2047), so a chunk of 8 zones is 8 whole places on every axis and no chunk of the game's merged sizes (2, 4 or 8 chunks across)
// reaches over a border.

namespace BetterWorlds.Director.Core;

/// <summary>BC10's wide sector map: zones -1024 to 1023 (-65.6 km to 65.5 km), 2048 x 2048 sectors, 8 x 8 zones to a save chunk.</summary>
internal static class SectorMap
{
    /// <summary>Sectors, and zones, along an axis; the game's own is 512.</summary>
    internal const int Width = 2048;
    internal const int VanillaWidth = 512;
    /// <summary>The first and last zone of an axis the map reaches.</summary>
    internal const int FirstZone = -1024;
    internal const int LastZone = 1023;
    /// <summary>The game's: an 8 x 8 block of zones is a chunk, and zone -256 is its sector array's first place.</summary>
    internal const int ZonesPerChunk = 8;
    internal const int VanillaFirstZone = -256;
    internal const int VanillaLastZone = 255;
    /// <summary>
    /// The game's ChunkPortal, chunk (1, 0), is the key its portal file is saved under: a chunk of zones with the same key would be written over it, or
    /// read as portals. The block of zones that is chunk (1, 0) in the game's order (zones -248 to -241 by -256 to -249, from 22.1 km out) is kept at
    /// chunk (159, 0) instead, where the zones 1016 to 1023 by -256 to -249 would have been (67 km out, past the world's largest disc), which have no
    /// sector then.
    /// </summary>
    internal const int PortalChunkX = 1;
    internal const int MovedChunkX = 159;
    private const int MovedShift = (MovedChunkX - PortalChunkX) * ZonesPerChunk;

    /// <summary>A zone's place along an axis of the array. Only for FirstZone to LastZone.</summary>
    internal static int Axis(int zone) => (zone + 256) & (Width - 1);

    /// <summary>The zone at a place along an axis.</summary>
    internal static int Zone(int axis) => axis < 1280 ? axis - 256 : axis - 2304;

    internal static bool InRange(int zone) => zone >= FirstZone && zone <= LastZone;

    /// <summary>ZoneSystem.SectorToIndex: the sector of a zone; sector 0 (where the game files what it cannot place) for a zone the map does not reach.</summary>
    internal static uint SectorToIndex(int zoneX, int zoneY)
    {
        if (!InRange(zoneX) || !InRange(zoneY))
            return 0;
        int x = Axis(zoneX), y = Axis(zoneY);
        if (y < ZonesPerChunk)
        {
            int chunk = x / ZonesPerChunk;
            if (chunk == PortalChunkX)
                x += MovedShift;
            else if (chunk == MovedChunkX)
                return 0;
        }
        return (uint)(y * Width + x);
    }

    /// <summary>ZoneSystem.IndicesToIndex: the sector at a place (x, y) of the array; sector 0 outside it.</summary>
    internal static uint IndicesToIndex(uint x, uint y) => x >= Width || y >= Width ? 0 : y * Width + x;

    /// <summary>
    /// ZoneSystem.IndexToSector: the zone of a sector. A sector no zone has (the 8 x 8 places of chunk (1, 0), which the zones it would hold have moved
    /// out of) answers the zone its place would be in the game's own order.
    /// </summary>
    internal static (int x, int y) IndexToSector(uint index)
    {
        int x = (int)(index % Width), y = (int)(index / Width);
        if (y < ZonesPerChunk && x / ZonesPerChunk == MovedChunkX)
            x -= MovedShift;
        return (Zone(x), Zone(y));
    }

    /// <summary>ZoneSystem.GetZonesChunk: the chunk, 8 bits for each axis (the game's), of a sector.</summary>
    internal static ushort Chunk(uint index) => (ushort)((index % Width / ZonesPerChunk) | (index / Width / ZonesPerChunk << 8));

    /// <summary>ZoneSystem.GetZoneFromChunk: the first zone (the lowest on each axis) of a chunk's 8 x 8.</summary>
    internal static (int x, int y) ZoneFromChunk(ushort chunk)
    {
        int x = (chunk & 0xFF) * ZonesPerChunk, y = (chunk >> 8) * ZonesPerChunk;
        if (y < ZonesPerChunk && x / ZonesPerChunk == MovedChunkX)
            x -= MovedShift;
        return (Zone(x), Zone(y));
    }

    /// <summary>Whether a chunk of the game's save is outside the area the game's own order has: only a world saved with a wide map has one.</summary>
    internal static bool IsWideChunk(ushort chunk) => (chunk & 0xFF) >= 64 || (chunk >> 8) >= 64;
}
