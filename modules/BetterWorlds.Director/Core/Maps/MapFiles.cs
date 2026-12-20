using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>How a map file travels to a client joining the world.</summary>
public enum MapFileSync
{
    /// <summary>The server sends it (a text file inline, a picture as a SHA-256 blob over the map back channel) and the client uses the server's copy.</summary>
    ToClients = 0,
    /// <summary>The file is a template (new worlds adopt it, reset moves it aside) and a worldgen file (frozen with the world), but it is NEVER offered in the join profile or fetched by a client: only the host reads it.</summary>
    ServerOnly = 1,
}

/// <summary>One row of the map file registry.</summary>
public sealed class MapFileInfo
{
    public string Name { get; }
    /// <summary>"png" pictures are blobs, "text" files travel inline.</summary>
    public bool IsPicture { get; }
    /// <summary>The file changes terrain, biomes or what is generated (it is frozen with the world).</summary>
    public bool Worldgen { get; }
    public MapFileSync Sync { get; }
    /// <summary>A new world adopts it from the templates.</summary>
    public bool Template { get; }
    /// <summary>The (colour type, bit depth) pairs a remote admin's upload may have (empty for text files). 0 grey, 2 RGB, 3 palette, 4 grey and alpha, 6 RGBA.</summary>
    public IReadOnlyList<(int colorType, int bitDepth)> PngRoles { get; }
    /// <summary>The module that reads it ("BetterLands", "BetterLocations", ...).</summary>
    public string Owner { get; }
    /// <summary>What a person needs to know about it (the Utilities tab, the importer's report).</summary>
    public string Note { get; }

    internal MapFileInfo(string name, bool picture, bool worldgen, MapFileSync sync, bool template, (int, int)[] roles, string owner, string note)
    {
        Name = name;
        IsPicture = picture;
        Worldgen = worldgen;
        Sync = sync;
        Template = template;
        PngRoles = roles;
        Owner = owner;
        Note = note;
    }
}

/// <summary>
/// The registry of the map files this round adds (MAPS-DESIGN 3.0 item 7): one row per canonical file with what every plumbing list needs to know. <c>WorldConfigStore</c>'s template and worldgen lists, <c>PngValidator</c>'s
/// roles, <c>ProjectImporter</c>, <c>BcUpgradeFiles.ListPlan</c> and <c>LiveBridgeServer</c> read this instead of private lists, so a new map is one row here. (<c>heightmap.png</c>, <c>heightmap.cfg</c> and <c>biomemap.png</c>
/// are older and stay in <c>WorldConfigStore</c>'s own tables.) Other designers' files (the alt-biome map, the paint maps, the bake layer) have their own rows elsewhere.
/// </summary>
public static class MapFiles
{
    public const string HeightmapFine = "heightmap-fine.png";
    public const string Forestmap = "forestmap.png";
    public const string Locationmap = "locationmap.png";
    public const string LocationmapLegend = "locationmap.txt";
    public const string Heatmap = "heatmap.png";
    public const string Coldmap = "coldmap.png";
    public const string Lavamap = "lavamap.png";
    // Better Continents 10's other maps (CONTRACT-BC format 8). Each is read only by a world whose maps_worldgen.json allows it (BcTerrainKeys for the rough map, BcMaps for the rest).
    public const string Roughmap = "roughmap.png";
    public const string Spawnmap = "spawnmap.png";
    public const string SpawnmapLegend = "spawnmap.txt";
    public const string Vegetationmap = "vegetationmap.png";
    public const string VegetationmapLegend = "vegetationmap.txt";
    public const string Paintmap = "paintmap.png";
    public const string PaintmapLegend = "paintmap.txt";
    public const string Mossmap = "mossmap.png";
    public const string Terrainmap = "terrainmap.png";
    public const string TerrainmapLegend = "terrainmap.txt";
    public const string LocationExclusionMask = "no_spawns_mask.png";
    /// <summary>The name a Better Continents map folder (its Directory setting) gives the location exclusion mask.</summary>
    public const string LocationExclusionMaskShort = "nospawns.png";

    private static readonly (int, int)[] Grey8Only = { (0, 8) };
    // forestmap.png, heatmap.png, coldmap.png and lavamap.png: 8 or 16-bit grey, or colour (read as luminance, as ImageSharp's L16 does; Better Continents 10 read any PNG that way).
    private static readonly (int, int)[] ForestRoles = { (0, 8), (0, 16), (2, 8), (6, 8), (4, 8), (4, 16), (2, 16), (6, 16), (3, 1), (3, 2), (3, 4), (3, 8) };
    // locationmap.png: RGB / RGBA / palette / grey, 8 bits (16-bit colour is accepted and reduced to 8).
    private static readonly (int, int)[] PinRoles = { (2, 8), (6, 8), (3, 1), (3, 2), (3, 4), (3, 8), (0, 8), (2, 16), (6, 16) };
    // spawnmap.png, vegetationmap.png, paintmap.png, terrainmap.png: pictures of colours (Better Continents read any PNG as RGB(A); 16-bit colour is reduced to 8).
    private static readonly (int, int)[] ColourRoles = { (2, 8), (6, 8), (3, 1), (3, 2), (3, 4), (3, 8), (0, 8), (0, 16), (4, 8), (4, 16), (2, 16), (6, 16) };
    private static readonly (int, int)[] NoRoles = new (int, int)[0];

    public static readonly IReadOnlyList<MapFileInfo> All = new[]
    {
        new MapFileInfo(HeightmapFine, true, true, MapFileSync.ToClients, true, Grey8Only, "BetterLands",
            "8 more bits of height beside heightmap.png (fine heights, format 1); installed together with its heightmap, tied to it by CRC-32."),
        new MapFileInfo(Forestmap, true, true, MapFileSync.ToClients, true, ForestRoles, "BetterMaps",
            "Forest factor map (16-bit grey), with the Forest keys of heightmap.cfg; clients need it for grass and the minimap's forest mask."),
        new MapFileInfo(Locationmap, true, true, MapFileSync.ServerOnly, true, PinRoles, "BetterLocations",
            "Location pins: one coloured block per pin on black; read by the host when locations are generated."),
        new MapFileInfo(LocationmapLegend, false, true, MapFileSync.ServerOnly, true, new (int, int)[0], "BetterLocations",
            "Legend of locationmap.png: 'Name: r,g,b' per line."),
        new MapFileInfo(Heatmap, true, true, MapFileSync.ToClients, true, ForestRoles, "BetterOceans",
            "Heat map (16-bit grey, or any PNG read as brightness): where the Ashlands are, in place of the game's own burning sea."),
        new MapFileInfo(Coldmap, true, true, MapFileSync.ToClients, true, ForestRoles, "BetterOceans",
            "Cold map (16-bit grey, or any PNG read as brightness): where the Deep North is (its weather, snow and ice), in place of the game's own northern ring."),
        new MapFileInfo(Lavamap, true, true, MapFileSync.ToClients, true, ForestRoles, "BetterOceans",
            "Lava map (16-bit grey, or any PNG read as brightness): where the Ashlands ground is lava (white), in place of the game's own lava pattern; worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(Roughmap, true, true, MapFileSync.ToClients, true, ForestRoles, "BetterLands",
            "Rough map (16-bit grey, or any PNG read as brightness): where the biomes' own rough ground shows through the heightmap (white); only with Heightmap Override All = false, worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo("noisestack.json", false, true, MapFileSync.ToClients, true, NoRoles, "BetterLands", "Better Continents' noise layers (CONTRACT-BC format 9): seeded by the world's seed, laid over the heightmap's base height, or the whole world without one (the presets); worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(Spawnmap, true, true, MapFileSync.ToClients, true, ColourRoles, "BetterSpawns",
            "Spawn map (Better Continents): a colour per area, its legend spawnmap.txt says which creatures spawn there; worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(SpawnmapLegend, false, true, MapFileSync.ToClients, true, NoRoles, "BetterSpawns",
            "Legend of spawnmap.png: 'colour: entries' per line (Better Continents' format)."),
        new MapFileInfo(Vegetationmap, true, true, MapFileSync.ServerOnly, true, ColourRoles, "BetterVegetation",
            "Vegetation map (Better Continents): a colour per area, its legend vegetationmap.txt says which plants grow there; read by the host; worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(VegetationmapLegend, false, true, MapFileSync.ServerOnly, true, NoRoles, "BetterVegetation",
            "Legend of vegetationmap.png: 'colour: entries' per line (Better Continents' format)."),
        new MapFileInfo(Paintmap, true, true, MapFileSync.ToClients, true, ColourRoles, "BetterMaps",
            "Paint map (Better Continents): the ground paint colours (the terrain mask); worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(PaintmapLegend, false, true, MapFileSync.ToClients, true, NoRoles, "BetterMaps",
            "Legend of paintmap.png: 'mask colour: image colour' entries joined with '|' (Better Continents' format)."),
        new MapFileInfo(Mossmap, true, true, MapFileSync.ToClients, true, ForestRoles, "BetterMaps",
            "Moss map (Better Continents; 16-bit grey, or any PNG read as brightness): the Mistlands ground cover; worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(Terrainmap, true, true, MapFileSync.ToClients, true, ColourRoles, "BetterMaps",
            "Terrain map (Better Continents): the ground textures by name; worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(TerrainmapLegend, false, true, MapFileSync.ToClients, true, NoRoles, "BetterMaps",
            "Legend of terrainmap.png: 'ground: image colour' entries joined with '|' (Better Continents' format)."),
        new MapFileInfo(LocationExclusionMask, true, true, MapFileSync.ServerOnly, true, ForestRoles, "BetterMaps",
            "Location exclusion mask (Better Continents; grey): no location is placed where it is above 0.01; read by the host; worlds created by BetterWorlds 0.11.2 or later."),
        new MapFileInfo(LocationExclusionMaskShort, true, true, MapFileSync.ServerOnly, true, ForestRoles, "BetterMaps",
            "The location exclusion mask under the name a Better Continents map folder gives it (no_spawns_mask.png is used when both are there)."),
    };

    /// <summary>
    /// Better Continents files with no consumer in BetterWorlds, and why: an import lists them as skipped with the reason instead of dropping them without a word. A file that has a row above
    /// and is listed here is not imported until its consumer lands (CONTRACT-BC format 8: the consumer's owner removes its entry).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> SkippedOnImport = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["flatmap.png"] = "BetterWorlds does not use a flat map (a Better Continents settings-version-6 map)",
    };

    /// <summary>The row of a file name (any case), or null.</summary>
    public static MapFileInfo? Find(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (MapFileInfo f in All)
            if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f;
        return null;
    }

    public static bool IsMapFile(string? name) => Find(name) != null;

    /// <summary>True for a file that only the host reads (never in the join profile).</summary>
    public static bool IsServerOnly(string? name) => Find(name)?.Sync == MapFileSync.ServerOnly;

    /// <summary>The names of the files a new world adopts from the templates.</summary>
    public static IEnumerable<string> TemplateNames
    {
        get { foreach (MapFileInfo f in All) if (f.Template) yield return f.Name; }
    }

    /// <summary>The names of the files that go to clients.</summary>
    public static IEnumerable<string> SyncedNames
    {
        get { foreach (MapFileInfo f in All) if (f.Sync == MapFileSync.ToClients) yield return f.Name; }
    }

    /// <summary>The names of the worldgen files (frozen with the world).</summary>
    public static IEnumerable<string> WorldgenNames
    {
        get { foreach (MapFileInfo f in All) if (f.Worldgen) yield return f.Name; }
    }

    /// <summary>Why an uploaded or imported picture is not acceptable for this file name (colour type / bit depth), or null when it is (or the name is not a map file).</summary>
    public static string? CheckPngRole(string name, int colorType, int bitDepth)
    {
        MapFileInfo? f = Find(name);
        if (f == null || !f.IsPicture) return null;
        foreach ((int c, int d) in f.PngRoles)
            if (c == colorType && d == bitDepth) return null;
        return $"{f.Name} must be {string.Join(" / ", Describe(f.PngRoles))}, this is {DescribeOne(colorType, bitDepth)}";
    }

    private static IEnumerable<string> Describe(IReadOnlyList<(int colorType, int bitDepth)> roles)
    {
        foreach ((int c, int d) in roles) yield return DescribeOne(c, d);
    }

    private static string DescribeOne(int colorType, int bitDepth)
        => (colorType switch { 0 => "grayscale", 2 => "RGB", 3 => "palette", 4 => "grayscale+alpha", 6 => "RGBA", _ => "colour type " + colorType }) + " " + bitDepth + "-bit";
}
