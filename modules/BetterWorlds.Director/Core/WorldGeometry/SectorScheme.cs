// Portions derived from Better Continents 10 (WorldSectors.cs, tools/sector-tests/DESIGN.md), LGPL-2.1, by Wubarrk. Adapted for BetterWorlds.
//
// The three ways a world files its objects under sectors and saves them in chunks. Pure arithmetic, free of the game (the offline tests run it on its own).
//
//   vanilla  the game's own: 512 x 512 sectors, zones -256..255 (-16.4 km..16.4 km), 8 x 8 zones to a save chunk. The game's code runs untouched.
//   wide     Better Continents 10's map (SectorMap): 2048 x 2048 sectors, zones -1024..1023 (-65.6 km..65.5 km), 8 x 8 zones to a chunk, the game's own
//            chunk numbers inside its sectors. Used up to a total radius of 65,376 m, and for every save a Better Continents made.
//   x16      BetterWorlds' extension for worlds past 65.4 km (to 100 km and more): 16 x 16 zones to a base chunk, so 8 bits per axis of the game's chunk
//            number reach 248 chunks = 3968 zones = 254 km. Linear places (no wrap): place = zone + Half, Half = ChunksPerAxis * 8. The array is
//            sized to the world: 136 chunks (2176 zones, 70 km) for a world just past 65.4 km up to 200 (3200 zones, 102 km) for a 100 km world.
//
// WHAT A SAVE RECORDS. A save's chunk files do not say where their objects are (the load files each object by its position), but the chunk NUMBERS and the
// merged chunk sizes are the planner's (ZDOMan.GetSaveClonePerChunk), so a save has to be planned with the numbering it was written with, or an object
// is written in two chunks, or in none. The scheme is therefore recorded three times, from the strongest to the weakest:
//   1. In the save itself. An x16 save lists a MARKER chunk, ChunkIndex(ChunksPerAxis, size 1): a merged chunk on chunk row 0, which the game's planner
//      never makes (a group that touches row 0 or column 0 is never merged), with the world's chunk count in its x. It holds no object. A wide save has
//      chunk numbers past the game's 64 x 64. (WorldSectors.Prove)
//   2. In the world's frozen world.json, as "Sectors": "vanilla", "wide" or "x16-<chunks>" (written once, when the world is created).
//   3. Derived from the world's total radius by ForReach (the rule below is frozen: a future change gets a new token).

using System;

namespace BetterWorlds.Director.Core;

/// <summary>Which sector map a world uses.</summary>
internal enum SectorKind
{
    /// <summary>The game's own 512 x 512 sectors.</summary>
    Vanilla,
    /// <summary>Better Continents 10's 2048 x 2048 map, zones -1024..1023.</summary>
    Wide,
    /// <summary>BetterWorlds' 16-zone chunks, sized to the world.</summary>
    X16
}

/// <summary>One sector map. Immutable; every method is a pure function of its arguments.</summary>
internal sealed class SectorScheme
{
    /// <summary>A world whose total radius (World Size + Edge Size) is within this needs no more than the game's own sectors (zones -256..255 reach -16,416 m to 16,352 m).</summary>
    internal const float VanillaReach = 16350f;

    /// <summary>
    /// A world within this total radius uses the wide map. The map's last zone, 1023, reaches 65,504 m east; the disc of a world this size plus a ring of one zone
    /// (what the zone loader and ZoneRegenerator look at past the edge) still has a sector of its own: ceil((65,376 + 32) / 64) + 1 = 1023.
    /// </summary>
    internal const float WideReach = 65376f;

    /// <summary>x16: zones to a base chunk side.</summary>
    internal const int X16ZonesPerChunk = 16;

    /// <summary>x16: fewest chunks across. A multiple of 8 (the game merges 2, 4 and 8 chunks across), and more than the wide map's 128 chunks of 16 zones.</summary>
    internal const int X16MinChunks = 136;

    /// <summary>x16: most chunks across. The marker chunk's x is the chunk count and has 8 bits.</summary>
    internal const int X16MaxChunks = 248;

    /// <summary>x16: metres of room kept past a world's total radius for what is pushed over the edge (a ship); further out shares sector 0.</summary>
    internal const float X16Margin = 512f;

    /// <summary>The save chunk size the marker chunk is filed under.</summary>
    internal const byte MarkerSize = 1;

    internal static readonly SectorScheme Vanilla = new(SectorKind.Vanilla, 512, 8, "vanilla");
    internal static readonly SectorScheme Wide = new(SectorKind.Wide, SectorMap.Width, 8, "wide");

    internal readonly SectorKind Kind;
    /// <summary>The value written in world.json: "vanilla", "wide" or "x16-200".</summary>
    internal readonly string Token;
    /// <summary>Sectors (and places, one for each zone) along an axis of the array.</summary>
    internal readonly int Width;
    /// <summary>Zones along a side of a base save chunk: 8 (the game's) or 16.</summary>
    internal readonly int ZonesPerChunk;
    /// <summary>Base save chunks along an axis: 64 (the game's), 256 or the x16 count.</summary>
    internal readonly int ChunksPerAxis;
    /// <summary>x16: the place of zone 0 along an axis.</summary>
    internal readonly int Half;

    private SectorScheme(SectorKind kind, int width, int zonesPerChunk, string token)
    {
        Kind = kind;
        Width = width;
        ZonesPerChunk = zonesPerChunk;
        ChunksPerAxis = width / zonesPerChunk;
        Half = kind == SectorKind.X16 ? width / 2 : 0;
        Token = token;
    }

    internal bool IsVanilla => Kind == SectorKind.Vanilla;

    /// <summary>The number of sectors in the array.</summary>
    internal int ArrayLength => Width * Width;

    /// <summary>The first zone (lowest on each axis) the map gives a sector of its own.</summary>
    internal int FirstZone => Kind switch { SectorKind.Vanilla => SectorMap.VanillaFirstZone, SectorKind.Wide => SectorMap.FirstZone, _ => -Half };

    /// <summary>The last zone the map gives a sector of its own.</summary>
    internal int LastZone => Kind switch { SectorKind.Vanilla => SectorMap.VanillaLastZone, SectorKind.Wide => SectorMap.LastZone, _ => Half - 1 };

    /// <summary>How far east the last zone reaches, in metres.</summary>
    internal int ReachMetres => LastZone * 64 + 32;

    /// <summary>The chunk numbers the planner's arrays hold, from the base chunks to the biggest merged group: [4096, 1024, 256, 64] in the game, as chunks squared.</summary>
    internal int[] ArrayLengths => new[] { ChunksPerAxis * ChunksPerAxis, ChunksPerAxis / 2 * (ChunksPerAxis / 2), ChunksPerAxis / 4 * (ChunksPerAxis / 4), ChunksPerAxis / 8 * (ChunksPerAxis / 8) };

    /// <summary>x16: the marker chunk's number (x = the chunk count, y = 0). Its size is <see cref="MarkerSize"/>.</summary>
    internal ushort MarkerChunk => (ushort)ChunksPerAxis;

    /// <summary>The memory of the sector array, in bytes, for a pointer of this size (8 on a 64-bit machine).</summary>
    internal long ArrayBytes(int pointerSize) => (long)ArrayLength * pointerSize;

    // ---- choosing one --------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// x16: the chunk count for a world of this total radius. FROZEN: a world made with x16-N is read back with the N its save names (the marker), so changing
    /// this changes only worlds made after. The zones the disc reaches plus the margin, one more for the zone that straddles it, in 16-zone chunks, rounded up
    /// to a multiple of 8, from 136 to 248.
    /// </summary>
    internal static int ChunksFor(float totalRadius)
    {
        double r = totalRadius;
        if (double.IsNaN(r) || r < 0.0)
            r = 0.0;
        if (double.IsInfinity(r) || r > 1e7)
            return X16MaxChunks;
        int zones = (int)Math.Ceiling((r + X16Margin) / 64.0) + 1;
        int chunks = (int)Math.Ceiling(2.0 * zones / X16ZonesPerChunk);
        chunks = (chunks + 7) / 8 * 8;
        return Math.Max(X16MinChunks, Math.Min(X16MaxChunks, chunks));
    }

    /// <summary>The x16 map with this many chunks across; null when the count is not one (a multiple of 8, from 136 to 248).</summary>
    internal static SectorScheme? TryX16(int chunks) =>
        chunks >= X16MinChunks && chunks <= X16MaxChunks && chunks % 8 == 0 ? new SectorScheme(SectorKind.X16, chunks * X16ZonesPerChunk, X16ZonesPerChunk, "x16-" + chunks) : null;

    /// <summary>The map a world of this total radius gets when nothing says otherwise: the game's up to 16,350 m, the wide map up to 65,376 m, x16 past that.</summary>
    internal static SectorScheme ForReach(float totalRadius)
    {
        if (float.IsNaN(totalRadius) || totalRadius <= VanillaReach)
            return Vanilla;
        if (totalRadius <= WideReach)
            return Wide;
        return TryX16(ChunksFor(totalRadius))!;
    }

    /// <summary>"vanilla", "wide" or "x16-N" (case and spaces do not matter). False for anything else, including a bare "x16" (the count comes from the radius).</summary>
    internal static bool TryParse(string? token, out SectorScheme scheme)
    {
        scheme = Vanilla;
        string t = (token ?? "").Trim().ToLowerInvariant();
        if (t == "vanilla") { scheme = Vanilla; return true; }
        if (t == "wide") { scheme = Wide; return true; }
        if (t.StartsWith("x16-", StringComparison.Ordinal) && int.TryParse(t.Substring(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int chunks)
            && TryX16(chunks) is { } x16)
        {
            scheme = x16;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The map of a world: what world.json's "Sectors" says (a token, "x16" for x16 with the count the radius gives, or "auto"/nothing for ForReach). A value
    /// that is none of those is ignored (note says so) and the radius decides.
    /// </summary>
    internal static SectorScheme Resolve(string? record, float totalRadius, out string? note)
    {
        note = null;
        string t = (record ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0 || t == "auto")
            return ForReach(totalRadius);
        if (t == "x16")
            return TryX16(ChunksFor(totalRadius))!;
        if (TryParse(t, out var scheme))
            return scheme;
        note = $"world.json says Sectors = \"{record}\", which is not vanilla, wide, x16 or x16-<chunks> (a multiple of 8 from {X16MinChunks} to {X16MaxChunks}); the world's radius decides";
        return ForReach(totalRadius);
    }

    /// <summary>The value to write in a new world's world.json for a world of this total radius (frozen from then on).</summary>
    internal static string RecordFor(float totalRadius) => ForReach(totalRadius).Token;

    // ---- the map -------------------------------------------------------------------------------------------------------------------------------

    /// <summary>ZoneSystem.SectorToIndex: the sector of a zone; sector 0 (where the game files what it cannot place) for a zone the map does not reach.</summary>
    internal uint SectorToIndex(int zoneX, int zoneY)
    {
        switch (Kind)
        {
            case SectorKind.Wide:
                return SectorMap.SectorToIndex(zoneX, zoneY);
            case SectorKind.X16:
            {
                // Linear places. The 16 x 16 zones of chunk (1, 0), the key the game's portals are saved under, are far past the world's disc
                // (the south-west corner, over 140 km out) and have no sector.
                int x = zoneX + Half, y = zoneY + Half;
                if ((uint)x >= (uint)Width || (uint)y >= (uint)Width)
                    return 0;
                if (y < X16ZonesPerChunk && (x >> 4) == 1)
                    return 0;
                return (uint)(y * Width + x);
            }
            default:
            {
                uint x = (uint)(zoneX + 256), y = (uint)(zoneY + 256);
                return x >= 512 || y >= 512 ? 0u : y * 512 + x;
            }
        }
    }

    /// <summary>ZoneSystem.IndicesToIndex: the sector at a place (x, y) of the array; sector 0 outside it.</summary>
    internal uint IndicesToIndex(uint x, uint y) => x >= (uint)Width || y >= (uint)Width ? 0u : y * (uint)Width + x;

    /// <summary>ZoneSystem.IndexToSector: the zone of a sector (a sector no zone has answers the zone its place would be).</summary>
    internal (int x, int y) IndexToSector(uint index)
    {
        switch (Kind)
        {
            case SectorKind.Wide:
                return SectorMap.IndexToSector(index);
            case SectorKind.X16:
                return ((int)(index % (uint)Width) - Half, (int)(index / (uint)Width) - Half);
            default:
                return ((int)(index % 512u) - 256, (int)(index / 512u) - 256);
        }
    }

    /// <summary>ZoneSystem.GetZonesChunk: the chunk, 8 bits for each axis (the game's), of a sector.</summary>
    internal ushort Chunk(uint index)
    {
        if (Kind == SectorKind.Wide)
            return SectorMap.Chunk(index);
        uint w = (uint)Width, b = (uint)ZonesPerChunk;
        return (ushort)((index % w / b) | (index / w / b << 8));
    }

    /// <summary>ZoneSystem.GetZoneFromChunk: the first zone (the lowest on each axis) of a base chunk's square.</summary>
    internal (int x, int y) ZoneFromChunk(ushort chunk)
    {
        switch (Kind)
        {
            case SectorKind.Wide:
                return SectorMap.ZoneFromChunk(chunk);
            case SectorKind.X16:
                return ((chunk & 0xFF) * X16ZonesPerChunk - Half, (chunk >> 8) * X16ZonesPerChunk - Half);
            default:
                return ((chunk & 0xFF) * 8 - 256, (chunk >> 8) * 8 - 256);
        }
    }

    /// <summary>
    /// Whether a zone is one of the map's own: it has a sector of its own, other than sector 0. (Sector 0 is zone (-256, -256), or its corner, and everything the
    /// map does not reach; the zone at sector 0's place does share it.)
    /// </summary>
    internal bool HasOwnSector(int zoneX, int zoneY) => SectorToIndex(zoneX, zoneY) != 0;

    /// <summary>Whether a chunk number could only be written by a wide map: it is past the game's 64 x 64.</summary>
    internal static bool IsWideChunk(ushort chunk) => SectorMap.IsWideChunk(chunk);

    public override string ToString() => Token;

    /// <summary>A line for the log.</summary>
    internal string Describe(int pointerSize) => Kind switch
    {
        SectorKind.Vanilla => "the game's own sectors (zones -256 to 255)",
        SectorKind.Wide => $"wide sectors: every zone from {FirstZone} to {LastZone} (to {ReachMetres} m) has a sector and save chunks of its own ({Width} x {Width} sectors, {ArrayBytes(pointerSize) / 1048576} MB), where the game has 512 x 512",
        _ => $"x16 sectors ({Token}): every zone from {FirstZone} to {LastZone} (to {ReachMetres} m) has a sector, saved in 16 x 16-zone chunks ({Width} x {Width} sectors, {ArrayBytes(pointerSize) / 1048576} MB), where the game has 512 x 512"
    };
}
