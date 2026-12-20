using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// What a world export reads from the world. The game's own is <see cref="GameExportWorld"/>; the offline harness gives a fake one. Two kinds of members:
/// <list type="bullet">
/// <item><b>Samplers</b> (<see cref="GetBiome"/> to <see cref="BeginSampling"/>): called from the export's worker threads, many at once. Each goes through the running world (every BetterWorlds patch, Expand
/// World Data), as the game's own heightmap builder and biome grid do on their workers.</item>
/// <item><b>Snapshots</b> (<see cref="Facts"/>, <see cref="StillLoaded"/>, <see cref="TakeAltBiomes"/>, <see cref="TakeLocations"/>, <see cref="OpenCarriedFiles"/>): main thread only, once each, when the
/// pass that needs them starts. What they return is read by workers afterwards and never changes.</item>
/// </list>
/// </summary>
internal interface IExportWorld
{
    /// <summary>The world's settings and geometry, taken when the export is made.</summary>
    ExportWorldFacts Facts { get; }

    /// <summary><c>WorldGenerator.GetBiome(x, z)</c>.</summary>
    Heightmap.Biome GetBiome(float x, float z);

    /// <summary><c>WorldGenerator.GetBiomeHeight(biome, x, z, out mask)</c>: the absolute height in metres and the ground mask.</summary>
    float GetBiomeHeight(Heightmap.Biome biome, float x, float z, out Color mask);

    /// <summary><c>WorldGenerator.GetForestFactor</c> at (x, 0, z): the forest this world has (its forest map and keys included).</summary>
    float ForestFactor(float x, float z);

    /// <summary>The game's own forest noise at (x, 0, z) scaled by <paramref name="scale"/> (what a world with that Forest Scale reads before its forest map).</summary>
    float GameForest(float x, float z, float scale);

    /// <summary><c>WorldGenerator.GetAshlandsOceanGradient(x, z)</c>.</summary>
    float AshlandsGradient(float x, float z);

    /// <summary><c>WorldGenerator.IsAshlands(x, z)</c>.</summary>
    bool IsAshlands(float x, float z);

    /// <summary><c>WorldGenerator.IsDeepnorth(x, z)</c>.</summary>
    bool IsDeepnorth(float x, float z);

    /// <summary>
    /// Sets the calling worker thread up to sample as the game's terrain builder does for a near tile (BetterWorlds' ground paint only paints into such a build), with the baked layer's ground taken out
    /// of the heights (a world made from the export lays it again); disposing the result undoes both. Null when there is nothing to set up.
    /// </summary>
    IDisposable? BeginSampling();

    /// <summary>Main thread: the world the export started in is still loaded.</summary>
    bool StillLoaded();

    /// <summary>Main thread: the alt biomes as placed, or null with <paramref name="why"/> when the world has none (yet).</summary>
    ExportAltSnapshot? TakeAltBiomes(out string? why);

    /// <summary>Main thread: the locations this machine knows.</summary>
    ExportLocationSnapshot TakeLocations();

    /// <summary>Main thread: the files carried into the folder as they are (opened here, copied on a worker, disposed by the caller). Empty when there are none.</summary>
    List<ExportCarriedFile> OpenCarriedFiles();
}

/// <summary>How the loaded world treats its edge.</summary>
internal enum WorldEdgeMode
{
    /// <summary>BetterWorlds' edge as always (no <c>Map Edge Drop-off</c> key): the ship push, the edge kill and the edge water; the heights as they are.</summary>
    Game,
    /// <summary><c>Map Edge Drop-off = true</c> in so many words on a world that applies it: Better Continents' rim drop is in the heights.</summary>
    BcRimDrop,
    /// <summary><c>Map Edge Drop-off = false</c> applied: the world has no edge.</summary>
    NoEdge,
}

/// <summary>One of the 32 biome bits: its colour on the biome map, its name, and the ground its terrain has.</summary>
internal sealed class ExportBiome
{
    /// <summary>0xRRGGBB on biomemap.png; -1 when the map cannot hold it (black, no opinion).</summary>
    public int Rgb = -1;
    public string Name = "";
    /// <summary>An Expand World Data biome (listed in biomemap_names.json when it is used).</summary>
    public bool Ewd;
    /// <summary>Its ground is Ashlands (the game's, or an Expand World Data biome with Ashlands terrain): the lava map applies there.</summary>
    public bool AshlandsGround;
    /// <summary>Its ground is Mistlands: the moss map applies there.</summary>
    public bool MistlandsGround;
}

/// <summary>The loaded world, as the export needs it: read on the main thread when the export starts, never changed afterwards.</summary>
internal sealed class ExportWorldFacts
{
    public string WorldName = "world";
    public string SeedName = "";
    public int Seed;
    /// <summary>"dedicated server", "single player / host" or "client".</summary>
    public string Role = "single player / host";
    /// <summary>This machine runs the world (single player, host, dedicated server): it knows every location and reads the server-only files.</summary>
    public bool RunsWorld = true;
    public bool Dedicated;
    public string ModVersion = "";
    public string GameVersion = "";

    // ---- geometry (world.json)
    public float WorldRadius = 10000f;
    public float EdgeSize = 500f;
    public bool ScaledLayout = true;
    public float TotalRadius => WorldRadius + EdgeSize;
    public float TotalSize => 2f * (WorldRadius + EdgeSize);

    /// <summary>The terrain zones are 64 m (the zone blend assumes it); false with <see cref="ZoneNote"/> when another mod changed them.</summary>
    public bool ZonesAre64 = true;
    public string? ZoneNote;

    public WorldEdgeMode Edge = WorldEdgeMode.Game;

    // ---- forest
    /// <summary>The world's own <c>Forest Scale</c> text (heightmap.cfg), or null for none (0.5, the game's size).</summary>
    public string? ForestScaleText;
    public bool ForestOverridesAllTrees;

    // ---- the cfg keys that are carried as the world has them (raw text, or null)
    public string? BiomePrecision;
    public string? HighTerrain;
    public bool OverrideStartPosition;
    public string? StartPositionX, StartPositionY;

    /// <summary>The 32 biome bits (index = bit number); null entries are bits nothing knows.</summary>
    public readonly ExportBiome?[] Biomes = new ExportBiome?[32];
    /// <summary>Expand World Data is installed.</summary>
    public bool EwdInstalled;

    /// <summary>The world is a Better Continents world (BC10 shapes it): exported through BC10's patches, and said so.</summary>
    public bool LegacyBcWorld;
    /// <summary>The baked layer's ground could not be taken out of the heights (it is in them, so the layer is not carried).</summary>
    public bool GroundInHeights;
    /// <summary>The world's biome precision grid blends the terrain on more than its zone corners (the heights are sampled with the corners alone).</summary>
    public bool PrecisionGrid;

    /// <summary>Notes the facts already have (one line each).</summary>
    public readonly List<string> Notes = new();

    /// <summary>The bit number of a single-bit biome, -1 for anything else (None, several bits).</summary>
    public static int BitIndex(Heightmap.Biome biome)
    {
        uint v = unchecked((uint)(int)biome);
        if (v == 0 || (v & (v - 1)) != 0) return -1;
        int i = 0;
        while ((v >>= 1) != 0) i++;
        return i;
    }

    /// <summary>The entry of a biome, or null.</summary>
    public ExportBiome? BiomeOf(Heightmap.Biome biome)
    {
        int i = BitIndex(biome);
        return i < 0 ? null : Biomes[i];
    }
}

/// <summary>The alt biomes as the game placed them: a class (a set of alt-biome names) per point of the game's alt-biome grid. Read by worker threads: immutable.</summary>
internal sealed class ExportAltSnapshot
{
    /// <summary>Grid points across (x) and down (z, the south first).</summary>
    public int Width, Height;
    /// <summary>World position of point 0 and the distance between points (12 m in vanilla).</summary>
    public float Origin, Cell;
    /// <summary>The class of point (gx, gz): -1 unplanted (or outside the sampled disc), else an index into <see cref="Classes"/>. Thread safe.</summary>
    public Func<int, int, int> ClassAt = (_, _) => -1;
    /// <summary>The legend names of each class, in the order the game added them (a name the import's rules would refuse starts with '!').</summary>
    public readonly List<List<string>> Classes = new();
    /// <summary>How many regions each class has.</summary>
    public readonly List<int> Regions = new();
    /// <summary>Regions left unplanted because there were more classes than a legend holds.</summary>
    public int Dropped;
}

/// <summary>One location the world has placed (or shows on the map).</summary>
internal readonly struct ExportLocation
{
    public readonly string Name;
    public readonly float X, Z;
    public readonly int ZoneX, ZoneY;

    public ExportLocation(string name, float x, float z, int zoneX, int zoneY)
    {
        Name = name;
        X = x;
        Z = z;
        ZoneX = zoneX;
        ZoneY = zoneY;
    }
}

/// <summary>The locations this machine knows.</summary>
internal sealed class ExportLocationSnapshot
{
    public readonly List<ExportLocation> Records = new();
    /// <summary>Every location (the machine runs the world) rather than the map icons a client is shown.</summary>
    public bool Full;
    /// <summary>The world has finished placing its locations.</summary>
    public bool Generated = true;
    /// <summary>Instances whose location type is not loaded (skipped).</summary>
    public int Unnamed;
    /// <summary>No zone system: no locations at all.</summary>
    public bool NoZoneSystem;
}

/// <summary>A file copied into the export as it is: its name in the folder (a <c>sources/</c> prefix for the reference copies), and its bytes.</summary>
internal sealed class ExportCarriedFile
{
    public string Name = "";
    public Stream? Data;
    /// <summary>Copied into the folder's top level, where an import reads it (else only into sources/).</summary>
    public bool TopLevel;
    /// <summary>What it is, for the README.</summary>
    public string What = "";
}
