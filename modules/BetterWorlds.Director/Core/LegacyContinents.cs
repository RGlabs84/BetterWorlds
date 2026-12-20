using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#if !BW_LEGACY_OFFLINE
using System.Collections;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
#endif

namespace BetterWorlds.Director.Core;

// =====================================================================================================================================
//  LEGACY BETTER CONTINENTS (BC) WORLDS
//
//  A world made with the standalone Better Continents plugin (BC10) keeps a settings file ("sidecar") beside its save. Settings versions
//  11 (keyed) and 12 (unified) are BC's; BetterWorlds' own profile is "v13". The user's decision: such a world keeps running on BC10 exactly
//  as before (BC10 shapes its terrain, alt-biomes, wide sectors, baked placements, its own multiplayer download). BetterWorlds stays out of
//  its terrain, shows a banner and offers a one-click upgrade to a v13 profile.
//
//  This file is self-contained. The part inside #if !BW_LEGACY_OFFLINE touches the game; everything else is plain .NET so an offline harness
//  can run the sidecar reader and the upgrade / revert file operations against real saves and fixtures.
// =====================================================================================================================================

/// <summary>What kind of world this is, as far as Better Continents is concerned.</summary>
public enum LegacyKind
{
    /// <summary>Not a BC world (or already upgraded): BetterWorlds works as usual.</summary>
    None,
    /// <summary>A BC world and BC10 is installed: it runs on BC10, BetterWorlds stays out of its terrain.</summary>
    LegacyBC,
    /// <summary>A BC world but BC10 is NOT installed: the terrain cannot be generated correctly. Install BC10, or upgrade.</summary>
    LegacyBCMissingPlugin
}

/// <summary>Things a v13 profile cannot reproduce. A world that uses any of them should stay on BC10.</summary>
[Flags]
public enum BcExtras
{
    None = 0,
    /// <summary>The world has its own alt-biome options or a planted alt-biome map.</summary>
    AltBiomes = 1,
    /// <summary>Wide sectors (the 16 km world layout).</summary>
    WideSectors = 2,
    /// <summary>A baked placement layer (towns / buildings baked into the world by BC).</summary>
    BakedLayer = 4,
    /// <summary>The world takes the game's own terrain and only adds BC features on top.</summary>
    GameTerrain = 8,
    /// <summary>Maps saved as compressed tiles (compact maps, big worlds). Only a note: the export still handles them.</summary>
    CompactMaps = 16,
    /// <summary>A High Terrain mode other than Auto.</summary>
    HighTerrain = 32,
    /// <summary>The file holds something this reader could not interpret; treat as "may use extras".</summary>
    Unknown = 64,
    // ---- what the world's settings hold that the upgrade CARRIES (never a reason to hold the upgrade back; they decide what the export is asked for)
    /// <summary>"Skip Default Locations": carried as <c>"skipDefaultLocations": true</c> in the profile's better_locations_config.json.</summary>
    SkipDefaultLocations = 128,
    /// <summary>A forest map, a forest scale / offset or "override all trees": exported with forest=exact and carried as forestmap.png and the cfg's forest keys.</summary>
    ForestUsed = 256,
    /// <summary>A heat map: exported and carried as heatmap.png (the Ashlands).</summary>
    HeatUsed = 512,
    /// <summary>A world on the game's own terrain whose settings hold nothing but its baked layer: the upgrade is an identity profile plus the layer.</summary>
    LayerOnly = 1024,
    /// <summary>A cold map (where the Deep North is): carried as coldmap.png (from the export's sources/, the exporter samples none) with its Coldmap Scale.</summary>
    ColdUsed = 2048,
    /// <summary>A lava map of its own. The export samples every world's Ashlands lava into lavamap.png, which the upgrade carries whether or not the world had a map of its own.</summary>
    LavaUsed = 4096,
    /// <summary>A paint map of its own (the ground paint colours). The export samples every world's ground paint into paintmap.png, which the upgrade carries (0.11.2) whether or not the world had a map of its own.</summary>
    PaintUsed = 8192,
    /// <summary>A moss map of its own (the Mistlands ground cover). The export samples the moss into mossmap.png, which the upgrade carries (0.11.2).</summary>
    MossUsed = 16384,
    /// <summary>A terrain map (the ground textures by name): carried as terrainmap.png and its legend (0.11.2; the export copies it into the folder).</summary>
    TerrainMapUsed = 32768,
    /// <summary>A biome map of its own. Under BC10 the hazards followed it where the world had no heat (cold) map (its IsAshlands / IsDeepnorth fallback), so the upgraded world keeps that.</summary>
    BiomeMapUsed = 65536,
    /// <summary>Map Edge Drop-off = false (sidecar key 32): the world has no edge. Carried as <c>Map Edge Drop-off = false</c> in heightmap.cfg (the upgraded world's BcEdgeKey rule applies it).</summary>
    NoMapEdge = 131072,
    /// <summary>A spawn map (sidecar key 58): carried as spawnmap.png and spawnmap.txt (the export copies them into the folder).</summary>
    SpawnMapUsed = 262144,
    /// <summary>A vegetation map (sidecar key 61): carried as vegetationmap.png and vegetationmap.txt (the export copies them into the folder).</summary>
    VegetationMapUsed = 524288,
    /// <summary>A location exclusion mask (sidecar key 73): carried as no_spawns_mask.png (from the export's sources/).</summary>
    ExclusionMaskUsed = 1048576,
    /// <summary>Biome precision above 0 (sidecar key 38): carried as the <c>Biome precision</c> key of heightmap.cfg.</summary>
    BiomePrecisionUsed = 2097152
}

/// <summary>What the upgrade can carry depends on what is installed. A seam for the offline harness.</summary>
public static class BcCarry
{
    /// <summary>Is the Better Bakes plugin (module BetterBakes) installed and enabled? Then a baked layer (placements.bcp) is carried by the upgrade and is not a reason to hold it back.</summary>
    public static Func<bool> BakesInstalled = ProbeBakes;

    private static bool ProbeBakes()
    {
#if BW_LEGACY_OFFLINE
        return false;
#else
        try
        {
            foreach (BetterWorlds.API.IBetterWorldsModule m in ModuleRegistry.AllModules)
                if (string.Equals(m.Id, "BetterBakes", StringComparison.OrdinalIgnoreCase) && m.IsEnabled) return true;
        }
        catch { /* no registry yet */ }
        return false;
#endif
    }
}

/// <summary>The answer of <see cref="LegacyContinents.Classify"/>.</summary>
public sealed class LegacyInfo
{
    public LegacyKind Kind = LegacyKind.None;
    /// <summary>The settings version in the sidecar (11 or 12; older fixed layouts 1 to 10 are reported as read). 0 when unknown.</summary>
    public int Version;
    public BcExtras Extras = BcExtras.None;
    /// <summary>Is BC10 (plugin GUID "BetterContinents") loaded in this game?</summary>
    public bool PluginInstalled;
    /// <summary>The sidecar files found (usually one).</summary>
    public List<string> SidecarPaths = new();
    public long SidecarBytes;
    /// <summary>"sidecar" (read from the file), "plugin" (read from the running BC10, e.g. on a remote client) or "none".</summary>
    public string Source = "none";
    /// <summary>An upgrade was prepared and waits for the world to be started again (the sidecar is moved aside then).</summary>
    public bool UpgradePending;
    /// <summary>The world was upgraded to v13 (and its sidecar is moved aside).</summary>
    public bool UpgradedToV13;
    /// <summary>Why the reader could not fully interpret the file, if so.</summary>
    public string Note = "";
    /// <summary>The world's own World Size (playable radius, metres) and Edge Size (metres). Better Continents' defaults 10000 / 500 when the file has none.</summary>
    public float WorldSize = BcGeometry.VanillaRadius;
    public float EdgeSize = BcGeometry.VanillaEdge;
    /// <summary>The world's Coldmap Scale (Better Continents' default 10 when the file has none), carried into heightmap.cfg with its cold map.</summary>
    public float ColdmapScale = 10f;
    /// <summary>The world's Biome precision (0: the game's 64 m zones), carried into heightmap.cfg.</summary>
    public int BiomePrecision;

    public bool IsLegacy => Kind != LegacyKind.None;
    /// <summary>Is the world's total radius (World Size + Edge Size) over the game's 16.35 km? A BetterWorlds world that big uses the wide sector layout Better Continents
    /// made (zones to +-1024 exactly as BC10 numbers them), so a save written with wide sectors stays readable after an upgrade.</summary>
    public bool WideSectorsKept => BcGeometry.IsWide(WorldSize, EdgeSize);
    /// <summary>The extras a v13 profile cannot reproduce. Wide sectors do not count while the upgraded world is wide too (the save stays readable); alt biomes are carried as a planted map; compact maps and High Terrain are notes only.</summary>
    public bool HasExtras => (Extras & ~CarriedMask) != BcExtras.None;
    /// <summary>The extras the upgrade carries (or that are only notes): wide sectors while the upgraded world is wide too; alt biomes; the forest, the heat, cold and lava maps and "skip default locations"; the baked layer when Better Bakes is installed, and with it a game-terrain world that holds nothing else; the paint, moss, terrain, spawn and vegetation maps, the location exclusion mask, the biome precision and "no map edge" (0.11.2); the biome map.</summary>
    public BcExtras CarriedMask
    {
        get
        {
            BcExtras m = BcExtras.CompactMaps | BcExtras.HighTerrain | BcExtras.AltBiomes | BcExtras.SkipDefaultLocations | BcExtras.ForestUsed | BcExtras.HeatUsed | BcExtras.LayerOnly
                         | BcExtras.ColdUsed | BcExtras.LavaUsed | BcExtras.PaintUsed | BcExtras.MossUsed | BcExtras.TerrainMapUsed | BcExtras.BiomeMapUsed
                         | BcExtras.NoMapEdge | BcExtras.SpawnMapUsed | BcExtras.VegetationMapUsed | BcExtras.ExclusionMaskUsed | BcExtras.BiomePrecisionUsed;
            if (WideSectorsKept) m |= BcExtras.WideSectors;
            if (BcCarry.BakesInstalled())
            {
                m |= BcExtras.BakedLayer;
                if ((Extras & BcExtras.LayerOnly) != 0) m |= BcExtras.GameTerrain;
            }
            return m;
        }
    }
    /// <summary>The upgrade of this world is the game's own terrain plus its baked layer (an identity profile and placements.bcp).</summary>
    public bool IsLayerOnly => (Extras & BcExtras.LayerOnly) != 0 && BcCarry.BakesInstalled();
    /// <summary>The world has alt biomes (own settings or a planted map). The upgrade carries them as a planted map; see <see cref="LegacyTexts.AltBiomesCarried"/> for what that loses.</summary>
    public bool HasAltBiomes => (Extras & BcExtras.AltBiomes) != 0;
    /// <summary>"scaled" for a world made since Better Continents 0.10 (settings version 12), "vanilla" for an older one (only its edge moved).</summary>
    public string Layout => BcGeometry.LayoutFor(Version, Extras);
    public override string ToString() => $"{Kind} v{Version} extras=[{Extras}] size={WorldSize:0.###}/{EdgeSize:0.###} layout={Layout} plugin={PluginInstalled} source={Source}{(UpgradePending ? " upgrade-pending" : "")}{(UpgradedToV13 ? " upgraded" : "")}";
}

/// <summary>The size rules of an upgraded world (CONTRACT A3.1): plain numbers, so the offline harness can run them.</summary>
public static class BcGeometry
{
    public const float VanillaRadius = 10000f, VanillaEdge = 500f;
    public const float MinRadius = 2000f, MaxRadius = 100000f, MinEdge = 50f, MaxEdge = 2000f;
    /// <summary>The game's own 512 x 512 sectors end at about 16.4 km: a world whose total radius is over this uses the wide sector layout.</summary>
    public const float WideAbove = 16350f;
    /// <summary>Settings version 12 is a world made since Better Continents 0.10: its maps span its own size and the rest of the world is laid out to it.</summary>
    public const int UnifiedVersion = 12;

    public static bool IsWide(float radius, float edge) => radius + edge > WideAbove;

    /// <summary>"scaled" when Better Continents laid the world out to its size (settings version 12, a world that shapes its own terrain), else "vanilla".</summary>
    public static string LayoutFor(int version, BcExtras extras) => version >= UnifiedVersion && (extras & BcExtras.GameTerrain) == 0 ? "scaled" : "vanilla";

    public static bool InRange(float radius, float edge) =>
        !float.IsNaN(radius) && !float.IsNaN(edge) && radius >= MinRadius && radius <= MaxRadius && edge >= MinEdge && edge <= MaxEdge;

    /// <summary>The export sizes on offer, in pixels across. 16384 needs the Maps core to read it (<c>[Maps] Max Map Size</c> 16384, <c>Compact Maps</c> Auto or On): Lands reads heightmap.png and biomemap.png through MapLoader, tiled above 8192 px.</summary>
    public static readonly int[] ExportSizes = { 2048, 4096, 8192, 16384 };

    /// <summary>The offered size nearest below <paramref name="requested"/> (at least 2048): 16384, 8192, 4096 or 2048.</summary>
    public static int ExportSize(int requested) => requested >= 16384 ? 16384 : requested >= 8192 ? 8192 : requested >= 4096 ? 4096 : 2048;

    /// <summary>The sizes as the help text writes them: <c>2048|4096|8192|16384</c>.</summary>
    public static string ExportSizesText => string.Join("|", ExportSizes);

    /// <summary>
    /// The options string handed to Better Continents' exporter: the size, the height encoding, no New World preset, no location map (the placed locations are in the save),
    /// the forest in the exact encoding (<c>forest=exact</c>) only when the world has a forest map or settings (else <c>noforest</c>: the game's own forest needs no map), no heat map
    /// unless the world has one, and <c>noaltbiomes</c> only when the alt biomes are not carried. A world that is only its baked layer on the game's terrain asks for no maps at all.
    /// <paramref name="edgeOff"/> (the upgrade, 0.11.2) adds <c>edge=off</c>: the heights are written as the world has them, its edge drop-off included, where BC10's default (as the world) writes the
    /// edge ring as it was BEFORE the drop-off for Better Continents to apply again, which the upgraded world (its terrain keys off) never would. The cfg's Map Edge Drop-off is then set back to the
    /// world's own (<see cref="BcWorldPlan.CfgText"/>).
    /// </summary>
    public static string ExportOptionsText(int size, float amount, bool carryAltBiomes, BcExtras extras = BcExtras.None, bool layerOnly = false, bool edgeOff = false)
    {
        var sb = new StringBuilder();
        sb.Append(size).Append(" amount=").Append(amount.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append(" nopreset nolocations");
        if (layerOnly) sb.Append(" noheight nobiomes noforest noheat");
        else
        {
            sb.Append((extras & BcExtras.ForestUsed) != 0 ? " forest=exact" : " noforest");
            if ((extras & BcExtras.HeatUsed) == 0) sb.Append(" noheat");
        }
        if (!carryAltBiomes) sb.Append(" noaltbiomes");
        if (edgeOff && !layerOnly) sb.Append(" edge=off");
        return sb.ToString();
    }

    public static string RangeText => $"radius {MinRadius:0} to {MaxRadius:0} m, edge {MinEdge:0} to {MaxEdge:0} m";
}

// ---------------------------------------------------------------------------------------------------------------------------------
//  The sidecar reader: walks the keyed stream of a version 11 / 12 settings file and reports which extras it carries. Streams over the
//  file and seeks over the maps, so a 100 MB sidecar costs a few kilobytes of reading.
// ---------------------------------------------------------------------------------------------------------------------------------

/// <summary>Result of reading one sidecar's header.</summary>
public sealed class BcSidecarInfo
{
    public bool Valid;
    /// <summary>Version -1: a file saying "Better Continents is disabled for this world".</summary>
    public bool Disabled;
    public int Version;
    public BcExtras Extras;
    /// <summary>True when the walk ended exactly at the end of the package (every key understood).</summary>
    public bool Complete;
    public string Note = "";
    public long PackageBytes;
    /// <summary>Numeric keys seen, in order (for diagnostics).</summary>
    public List<int> Keys = new();
    /// <summary>The world's World Size / Edge Size keys (55 / 56), which a file writes only when they are not 10000 / 500.</summary>
    public float WorldSize = BcGeometry.VanillaRadius;
    public float EdgeSize = BcGeometry.VanillaEdge;
    /// <summary>The Coldmap Scale key (78), which a file writes only when it is not 10.</summary>
    public float ColdmapScale = 10f;
    /// <summary>The Biome precision key (38); 0 when the file has none.</summary>
    public int BiomePrecision;
}

public static class BcSidecar
{
    // DataKey numbers of Better Continents (Serialize.cs). "Don't change order or remove any of these values."
    private const int AltBiomes = 64, AltBiomeMap = 65, TiledMap = 67, WideSectors = 68, HighTerrain = 69, Placements = 70, GameTerrain = 71, WorldSizeKey = 55, EdgeSizeKey = 56;
    private const int ForestScaleKey = 16, ForestAmountOffsetKey = 17, ForestMapKey = 28, ForestOverrideKey = 34, HeatMapKey = 41, SkipDefaultLocationsKey = 63;
    private const int BiomeMapKey = 14, PaintMapLegacyKey = 39, LavaMapKey = 44, MossMapKey = 46, TerrainMapLegacyKey = 50, TerrainMapKey = 53, PaintMapKey = 54, ColdMapKey = 76, ColdMapScaleKey = 78;
    private const int DisableMapEdgeDropoffKey = 32, BiomePrecisionKey = 38, SpawnMapKey = 58, VegetationMapKey = 61, LocationExclusionMapKey = 73;
    /// <summary>The keys a world that is only its baked layer on the game's terrain has (the layer, the game-terrain flag, its size).</summary>
    private static readonly HashSet<int> LayerOnlyKeys = new() { Placements, GameTerrain, WorldSizeKey, EdgeSizeKey };

    /// <summary>BC10 defines 81 keys (0 to 80) and writes each at most once, except TiledMap (67), which comes once per compact map (about 15 map kinds, each once). A file with more keys, or a key twice, is not a settings file we can trust.</summary>
    public const int MaxKeys = 160;

    private static readonly HashSet<int> Floats = new() { 0, 1, 2, 3, 4, 5, 6, 9, 10, 11, 16, 17, 23, 25, 30, 31, 36, 43, 55, 56, 72, 75, 78 };
    private static readonly HashSet<int> Flags = new() { 12, 13, 24, 32, 33, 34, 35, 48, 49, 59, 60, 63, 68, 71, 79, 80 };
    private static readonly HashSet<int> Ints = new() { 38, 69 };
    private static readonly HashSet<int> Strings = new() { 8, 15, 20, 22, 27, 29, 40, 42, 45, 47, 51, 57, 62, 66, 74, 77 };
    private static readonly HashSet<int> Blobs = new() { 7, 14, 21, 26, 28, 39, 41, 44, 46, 50, 73, 76 };

    /// <summary>Reads the header of a sidecar file. Never throws.</summary>
    public static BcSidecarInfo Scan(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Scan(fs);
        }
        catch (Exception ex)
        {
            return new BcSidecarInfo { Note = "cannot read the file: " + ex.Message };
        }
    }

    /// <summary>
    /// Walks the keyed stream. Every read is bounded by the end of the package (no value is read past it), strings are skipped by length
    /// instead of being decoded (a hostile length cannot make us allocate), a key may appear once, and there are at most <see cref="MaxKeys"/>
    /// keys: the walk costs a few hundred small reads whatever the file claims.
    /// </summary>
    public static BcSidecarInfo Scan(Stream s)
    {
        var info = new BcSidecarInfo();
        try
        {
            if (s.Length < 8) { info.Note = "too short to be a Better Continents settings file"; return info; }
            s.Position = 0;
            using var r = new BinaryReader(s, Encoding.UTF8, leaveOpen: true);
            int count = r.ReadInt32();
            if (count < 4 || count > s.Length - 4) { info.Note = $"the length header ({count}) does not fit the file ({s.Length} bytes)"; return info; }
            long end = 4L + count;
            info.PackageBytes = count;
            int version = Int(r, s, end);
            info.Version = version;
            if (version == -1)
            {
                info.Valid = true;
                info.Disabled = true;
                info.Complete = true;
                return info;
            }
            if (version < 1 || version > 99) { info.Note = $"unknown settings version {version}"; return info; }
            info.Valid = true;
            if (version < 11)
            {
                // The old fixed layouts predate every extra (alt-biomes came with the keyed format): nothing to look for.
                info.Complete = true;
                return info;
            }

            var seen = new HashSet<int>();
            var tiledMaps = new HashSet<int>();
            while (s.Position < end)
            {
                if (info.Keys.Count >= MaxKeys)
                {
                    info.Extras |= BcExtras.Unknown;
                    info.Note = $"more than {MaxKeys} settings keys; the file is not a Better Continents settings file we can read";
                    return info;
                }
                int key = Int(r, s, end);
                if (key != TiledMap && !seen.Add(key))
                {
                    info.Extras |= BcExtras.Unknown;
                    info.Note = $"settings key {key} appears twice; the file is damaged";
                    return info;
                }
                info.Keys.Add(key);
                if (!SkipKey(r, s, key, end, info, tiledMaps))
                {
                    info.Extras |= BcExtras.Unknown;
                    info.Note = $"unknown settings key {key} at byte {s.Position}; anything after it was not looked at";
                    return info;
                }
            }
            info.Complete = s.Position == end;
            if (info.Complete && (info.Extras & (BcExtras.GameTerrain | BcExtras.BakedLayer)) == (BcExtras.GameTerrain | BcExtras.BakedLayer) && info.Keys.All(k => LayerOnlyKeys.Contains(k)))
                info.Extras |= BcExtras.LayerOnly;
            if (!info.Complete)
            {
                // A value ran past the package: whatever sits behind the damage (alt-biomes, a baked layer...) was not seen.
                info.Extras |= BcExtras.Unknown;
                info.Note = "the keys ran past the end of the package";
            }
        }
        catch (Exception ex)
        {
            info.Extras |= BcExtras.Unknown;
            info.Note = "the file ended early or is damaged: " + ex.Message;
        }
        return info;
    }

    // ---- bounded primitives: nothing is read past `end` (the end of the package)
    private static void Need(Stream s, long bytes, long end)
    {
        if (bytes < 0 || s.Position + bytes > end) throw new EndOfStreamException("a value runs past the end of the package");
    }

    private static int Int(BinaryReader r, Stream s, long end) { Need(s, 4, end); return r.ReadInt32(); }
    private static bool Bool(BinaryReader r, Stream s, long end) { Need(s, 1, end); return r.ReadBoolean(); }

    /// <summary>Skips a BinaryWriter string (7-bit length prefix, then that many bytes) without decoding it.</summary>
    private static void SkipString(Stream s, long end)
    {
        long len = 0;
        bool done = false;
        for (int i = 0, shift = 0; i < 5 && !done; i++, shift += 7)
        {
            Need(s, 1, end);
            int b = s.ReadByte();
            len |= (long)(b & 0x7F) << shift;
            done = (b & 0x80) == 0;
        }
        if (!done || len > int.MaxValue) throw new InvalidDataException("invalid string length");
        Skip(s, len, end);
    }

    /// <summary>The extras flag of a map key (a map stored as it is, or as a compact map).</summary>
    private static void MarkMap(int key, BcSidecarInfo info)
    {
        info.Extras |= key switch
        {
            ForestMapKey => BcExtras.ForestUsed,
            HeatMapKey => BcExtras.HeatUsed,
            ColdMapKey => BcExtras.ColdUsed,
            LavaMapKey => BcExtras.LavaUsed,
            BiomeMapKey => BcExtras.BiomeMapUsed,
            PaintMapKey or PaintMapLegacyKey => BcExtras.PaintUsed,
            MossMapKey => BcExtras.MossUsed,
            TerrainMapKey or TerrainMapLegacyKey => BcExtras.TerrainMapUsed,
            SpawnMapKey => BcExtras.SpawnMapUsed,
            VegetationMapKey => BcExtras.VegetationMapUsed,
            LocationExclusionMapKey => BcExtras.ExclusionMaskUsed,
            _ => BcExtras.None
        };
    }

    private static bool SkipKey(BinaryReader r, Stream s, int key, long end, BcSidecarInfo info, HashSet<int> tiledMaps)
    {
        if (key == WorldSizeKey || key == EdgeSizeKey)
        {
            Need(s, 4, end);
            float v = r.ReadSingle();
            if (key == WorldSizeKey) info.WorldSize = v; else info.EdgeSize = v;
            return true;
        }
        if (Floats.Contains(key))
        {
            if (key == ForestScaleKey || key == ForestAmountOffsetKey) info.Extras |= BcExtras.ForestUsed;      // written only when they differ from the defaults
            if (key == ColdMapScaleKey)
            {
                Need(s, 4, end);
                float v = r.ReadSingle();
                if (!float.IsNaN(v) && !float.IsInfinity(v)) info.ColdmapScale = v;
                return true;
            }
            Skip(s, 4, end);
            return true;
        }
        if (Flags.Contains(key))
        {
            if (key == WideSectors) info.Extras |= BcExtras.WideSectors;
            if (key == GameTerrain) info.Extras |= BcExtras.GameTerrain;
            if (key == SkipDefaultLocationsKey) info.Extras |= BcExtras.SkipDefaultLocations;
            if (key == ForestOverrideKey) info.Extras |= BcExtras.ForestUsed;
            if (key == DisableMapEdgeDropoffKey) info.Extras |= BcExtras.NoMapEdge;            // written (a flag with no value) only when the drop-off is off
            return true;
        }
        if (Ints.Contains(key))
        {
            int v = Int(r, s, end);
            if (key == HighTerrain && v != 0) info.Extras |= BcExtras.HighTerrain;
            if (key == BiomePrecisionKey)
            {
                info.BiomePrecision = v;
                if (v > 0) info.Extras |= BcExtras.BiomePrecisionUsed;
            }
            return true;
        }
        if (Strings.Contains(key)) { SkipString(s, end); return true; }
        if (Blobs.Contains(key))
        {
            MarkMap(key, info);
            SkipArray(r, s, end);
            return true;
        }

        switch (key)
        {
            case 18: Skip(s, 8, end); return true;                                  // OverrideStartPosition: two floats
            case 52: Skip(s, 4, end); return true;                                  // TerrainMapColorLegacy: four bytes
            case TerrainMapKey:                                                     // TerrainMap: colours (string) + picture
            case PaintMapKey:                                                       // PaintMap: colours (string) + picture
                MarkMap(key, info);
                SkipString(s, end); SkipArray(r, s, end); return true;
            case 19: SkipLocationMap(r, s, end); return true;                       // LocationMap: named pin lists
            case SpawnMapKey:                                                       // SpawnMap
            case VegetationMapKey:                                                  // VegetationMap (same layout)
                MarkMap(key, info);
                SkipSpawnMap(r, s, end); return true;
            case 37: SkipNoiseStack(r, s, end); return true;                        // BaseHeightNoise
            case TiledMap:                                                          // a compact map: its own key + a block
                int mapKey = Int(r, s, end);
                if (!tiledMaps.Add(mapKey)) throw new InvalidDataException("a compact map appears twice");
                MarkMap(mapKey, info);
                SkipArray(r, s, end);
                info.Extras |= BcExtras.CompactMaps;
                return true;
            case AltBiomes: ReadAltBiomeBlob(r, s, end, info); return true;
            case AltBiomeMap: SkipArray(r, s, end); info.Extras |= BcExtras.AltBiomes; return true;
            case Placements:
                SkipArray(r, s, end);
                info.Extras |= BcExtras.BakedLayer;
                return true;
            default: return false;
        }
    }

    private static void Skip(Stream s, long bytes, long end)
    {
        Need(s, bytes, end);
        s.Position += bytes;
    }

    private static void SkipArray(BinaryReader r, Stream s, long end)
    {
        int len = Int(r, s, end);
        Skip(s, len, end);
    }

    private static void SkipLocationMap(BinaryReader r, Stream s, long end)
    {
        int areas = Int(r, s, end);
        if (areas < 0 || areas > 1_000_000) throw new InvalidDataException("implausible location map");
        for (int i = 0; i < areas; i++)
        {
            SkipString(s, end);
            int n = Int(r, s, end);
            if (n < 0) throw new InvalidDataException("implausible location map");
            Skip(s, (long)n * 8, end);
        }
    }

    private static void SkipSpawnMap(BinaryReader r, Stream s, long end)
    {
        int legend = Int(r, s, end);
        if (legend < 0 || legend > 100_000) throw new InvalidDataException("implausible spawn map legend");
        for (int i = 0; i < legend; i++)
        {
            Skip(s, 4, end);
            SkipString(s, end);
        }
        SkipArray(r, s, end);
    }

    // NoiseStackSettings: layer count, then per layer an int version, a NoiseSettings, and three optional NoiseSettings (each behind a bool).
    // NoiseSettings is 93 bytes: 8 ints, 14 floats, 5 bools.
    private const int NoiseSettingsBytes = 8 * 4 + 14 * 4 + 5;

    private static void SkipNoiseStack(BinaryReader r, Stream s, long end)
    {
        int layers = Int(r, s, end);
        if (layers < 0 || layers > 10_000) throw new InvalidDataException("implausible noise stack");
        for (int i = 0; i < layers; i++)
        {
            Skip(s, 4, end);
            Skip(s, NoiseSettingsBytes, end);
            for (int k = 0; k < 3; k++)
                if (Bool(r, s, end)) Skip(s, NoiseSettingsBytes, end);
        }
    }

    // The alt-biome blob (AltBiomeSettings.Serialize): format int, mode byte, grid byte, bool, seed int, bool, bool, five floats, an override count and
    // that many length-prefixed overrides; format 2 adds "carries only": the blob is only there to carry the biome map's added-biome NAMES
    // and the world has no alt-biome options of its own.
    private static void ReadAltBiomeBlob(BinaryReader r, Stream s, long end, BcSidecarInfo info)
    {
        int len = Int(r, s, end);
        if (len < 0 || s.Position + len > end) throw new EndOfStreamException("the alt-biome blob runs past the end of the package");
        long blobEnd = s.Position + len;
        bool carriesOnly = false;
        try
        {
            int format = Int(r, s, blobEnd);
            Skip(s, 2, blobEnd);          // mode, grid
            Skip(s, 1, blobEnd);          // use fixed seed
            Skip(s, 4, blobEnd);          // seed
            Skip(s, 2, blobEnd);          // fix neighbour check, mean sector height
            Skip(s, 20, blobEnd);         // five floats
            int overrides = Int(r, s, blobEnd);
            if (overrides < 0 || overrides > 100_000) throw new InvalidDataException("implausible override count");
            for (int i = 0; i < overrides; i++) SkipArray(r, s, blobEnd);
            if (format >= 2) carriesOnly = Bool(r, s, blobEnd);
        }
        catch
        {
            // Cannot interpret the blob: assume it is real alt-biome use (the safe reading: it makes the upgrade warn).
            carriesOnly = false;
        }
        s.Position = blobEnd;
        if (!carriesOnly) info.Extras |= BcExtras.AltBiomes;
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------
//  The upgrade record and the file operations of upgrade / revert (plain .NET; the game part below drives them).
// ---------------------------------------------------------------------------------------------------------------------------------

/// <summary>One sidecar file and where its safety copy is.</summary>
[Serializable]
public class BcSidecarEntry
{
    public string Original = "";
    /// <summary>The verified copy kept in the world's BetterWorlds profile folder (never inside the Valheim save tree: Valheim's own save plumbing deletes files it does not know).</summary>
    public string Backup = "";
    public long Size;
    /// <summary>SHA-256 (hex) of the file at the moment it was copied. Revert refuses a backup that no longer matches.</summary>
    public string Sha256 = "";
    /// <summary>The original was removed after its copy was verified.</summary>
    public bool Moved;
}

/// <summary>A profile file that the import moved aside instead of overwriting.</summary>
[Serializable]
public class BcReplacedEntry
{
    public string Name = "";
    public string Stored = "";
}

/// <summary>
/// <c>bw_bc_upgrade.json</c> in the world's profile folder: the authoritative record of an upgrade. (The profile marker bw_world.json is also
/// annotated, but the marker is rewritten by the Director from its own fields, so it cannot be the only place.)
/// It is written BEFORE each risky step (an intent record), so an interrupted step can always be completed or undone.
/// </summary>
[Serializable]
public class BcUpgradeRecord
{
    public int FormatVersion = 2;
    /// <summary>"Importing" (copying the export in), "Pending" (profile imported, the sidecar is moved aside the next time the world starts),
    /// "Applying" (moving the sidecar), "Applied", "Reverting", "Reverted" or "Failed".</summary>
    public string State = "Pending";
    public string WorldName = "";
    public long WorldUid;
    public int FromVersion;
    public string Extras = "";
    /// <summary>The size and layout written to the profile's world.json by the import (0 / "" when none was written).</summary>
    public float WorldRadius, EdgeSize;
    public string Layout = "";
    public string Sectors = "";
    /// <summary>The import carried the alt-biome map (altbiomes.json Mode PlantedOnly).</summary>
    public bool AltBiomesCarried;
    /// <summary>The import carried the world's baked layer (placements.bcp) for the Better Bakes plugin.</summary>
    public bool BakedLayerCarried;
    /// <summary>The import carried "Skip Default Locations" as better_locations_config.json.</summary>
    public bool SkipLocationsCarried;
    public string ExportFolder = "";
    public string CreatedUtc = "";
    public string AppliedUtc = "";
    public string RevertedUtc = "";
    public List<BcSidecarEntry> Sidecars = new();
    /// <summary>Profile files written by the import (heightmap.png, heightmap.cfg, biomemap.png, canonical json). Grows as each file lands.</summary>
    public List<string> ImportedFiles = new();
    /// <summary>The folder the profile files that were already there were moved to instead of being overwritten.</summary>
    public string ReplacedFolder = "";
    public List<BcReplacedEntry> Replaced = new();
    /// <summary>Temporary copies of an import in progress (removed when it finishes or is rolled back).</summary>
    public List<string> Staged = new();
    /// <summary>What the conversion of the export's biome legend (biomemap.txt) did (0.11.2): the Expand World Data biomes it named, a recoloured picture.</summary>
    public List<string> BiomeLegendNotes = new();
}

/// <summary>The answer of <see cref="BcUpgradeFiles.ConvertBiomeLegend"/>: a recoloured biomemap.png (null: keep the export's), the text of biomemap_names.json (null: none), and what was done.</summary>
public sealed class BcBiomeConversion
{
    public byte[]? Png;
    public string? NamesJson;
    public List<string> Notes = new();
}

/// <summary>Thrown by a test hook to simulate the process dying at that step: no cleanup or rollback may run.</summary>
public sealed class BcSimulatedCrash : Exception
{
    public BcSimulatedCrash(string step) : base("simulated crash at " + step) { }
}

public static class BcUpgradeFiles
{
    public const string RecordFileName = "bw_bc_upgrade.json";
    public const string MarkerFileName = "bw_world.json";
    /// <summary>Legacy name of the aside copy (old builds renamed the sidecar next to itself with this infix).</summary>
    public const string BackupInfix = ".bw-upgraded-";
    /// <summary>Folder in the profile that holds the verified sidecar copies.</summary>
    public const string BackupFolder = "bc_sidecar_backup";

    private static readonly JsonSerializerSettings Json = new() { Formatting = Formatting.Indented, MissingMemberHandling = MissingMemberHandling.Ignore };
    private const long MaxRecordBytes = 4 * 1024 * 1024;

    /// <summary>Test hook: called with the name of each step ("apply:copied:0", "import:swapped:1", ...). A test throws from it to simulate a failure
    /// (an <see cref="IOException"/>: the code rolls back) or a crash (<see cref="BcSimulatedCrash"/>: it must not clean up). Null in the game.</summary>
    public static Action<string>? FaultInjection;
    private static void Step(string name) => FaultInjection?.Invoke(name);
    private static bool NotCrash(Exception ex) => ex is not BcSimulatedCrash;

    public static bool IsPending(BcUpgradeRecord? rec) => rec != null && (rec.State == "Pending" || rec.State == "Applying");
    /// <summary>An import or a revert that did not finish (a crash): only Revert can clean it up.</summary>
    public static bool IsInterrupted(BcUpgradeRecord? rec) => rec != null && (rec.State == "Importing" || rec.State == "Reverting");

    public static BcUpgradeRecord? ReadRecord(string profileDir)
    {
        try
        {
            string p = Path.Combine(profileDir, RecordFileName);
            if (!File.Exists(p) || new FileInfo(p).Length > MaxRecordBytes) return null;
            return JsonConvert.DeserializeObject<BcUpgradeRecord>(File.ReadAllText(p), Json);
        }
        catch { return null; }
    }

    /// <summary>Atomic: a temporary file with a unique name, flushed to disk, then renamed over the record. Throws if that is not possible.</summary>
    public static void WriteRecord(string profileDir, BcUpgradeRecord rec)
    {
        Directory.CreateDirectory(profileDir);
        AtomicWrite(Path.Combine(profileDir, RecordFileName), JsonConvert.SerializeObject(rec, Json));
    }

    private static string Guid8() => Guid.NewGuid().ToString("N").Substring(0, 8);

    private static void AtomicWrite(string path, string text)
    {
        string tmp = path + "." + Guid8() + ".tmp";
        try
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(text);
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                    return;
                }
                catch (IOException) when (attempt < 3)
                {
                    System.Threading.Thread.Sleep(40 * (attempt + 1));      // a virus scanner or indexer may hold the file for a moment
                }
            }
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* leftover temp: harmless */ }
        }
    }

    /// <summary>Edits bw_world.json as a JObject (every field it has is kept). Does nothing if there is no marker.</summary>
    public static void EditMarker(string profileDir, Action<JObject> edit)
    {
        try
        {
            string p = Path.Combine(profileDir, MarkerFileName);
            if (!File.Exists(p)) return;
            JObject root = JObject.Parse(File.ReadAllText(p));
            edit(root);
            AtomicWrite(p, root.ToString(Formatting.Indented));
        }
        catch { /* the record file is authoritative; the marker is a courtesy */ }
    }

    private static string Stamp() => DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A file name in <paramref name="dir"/> for <paramref name="name"/> that does not exist yet (adds -2, -3 ... before the extension).</summary>
    private static string UniqueNameIn(string dir, string name)
    {
        string candidate = name;
        for (int k = 2; File.Exists(Path.Combine(dir, candidate)) || Directory.Exists(Path.Combine(dir, candidate)); k++)
            candidate = Path.GetFileNameWithoutExtension(name) + "-" + k + Path.GetExtension(name);
        return candidate;
    }

    // ------------------------------------------------------------------------------------------------ validation of what the record says

    /// <summary>Is this the name of a Better Continents settings file ("BetterContinents" in the world folder, or "x.BetterContinents" beside it)?</summary>
    public static bool IsSidecarPath(string path)
    {
        string n = Path.GetFileName(path ?? "");
        return n.Equals("BetterContinents", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".BetterContinents", StringComparison.OrdinalIgnoreCase);
    }

    private static bool PlainName(string? n)
        => !string.IsNullOrEmpty(n) && n != "." && n != ".." && Path.GetFileName(n) == n && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool InsideDir(string dir, string path)
    {
        try
        {
            string d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// The record is a plain file that travels with a world profile, so it is not trusted: every path in it must be one this code would have written.
    /// Sidecars must be named like BC settings files, backups must be in the profile's backup folder (or the old sibling form), and the rest must be
    /// bare file names inside the profile. A record that says anything else is refused whole.
    /// </summary>
    public static bool ValidateRecord(string profileDir, BcUpgradeRecord rec, out string problem)
    {
        problem = "";
        try
        {
            string backups = Path.Combine(profileDir, BackupFolder);
            foreach (BcSidecarEntry e in rec.Sidecars)
            {
                if (string.IsNullOrWhiteSpace(e.Original) || e.Original.IndexOf('\0') >= 0 || !Path.IsPathRooted(e.Original) || !IsSidecarPath(e.Original))
                { problem = $"sidecar path '{e.Original}' is not a Better Continents settings file"; return false; }
                if (e.Backup.Length > 0)
                {
                    bool inFolder = e.Backup.IndexOf('\0') < 0 && InsideDir(backups, e.Backup);
                    bool oldSibling = e.Backup.StartsWith(e.Original + BackupInfix, StringComparison.Ordinal) && e.Backup.IndexOf(Path.DirectorySeparatorChar, e.Original.Length) < 0
                        && e.Backup.IndexOf(Path.AltDirectorySeparatorChar, e.Original.Length) < 0;
                    if (!inFolder && !oldSibling) { problem = $"backup path '{e.Backup}' is outside the profile's backup folder"; return false; }
                }
            }
            foreach (string n in rec.ImportedFiles) if (!PlainName(n)) { problem = $"imported file name '{n}' is not a plain file name"; return false; }
            foreach (string n in rec.Staged) if (!PlainName(n)) { problem = $"staged file name '{n}' is not a plain file name"; return false; }
            foreach (BcReplacedEntry r in rec.Replaced)
                if (!PlainName(r.Name) || !PlainName(r.Stored)) { problem = $"replaced entry '{r.Name}' / '{r.Stored}' is not a plain file name"; return false; }
            if (rec.ReplacedFolder.Length > 0)
            {
                string full = Path.GetFullPath(rec.ReplacedFolder);
                string parent = Path.GetDirectoryName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? "";
                string prof = Path.GetFullPath(profileDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(parent, prof, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("_upgrade_replaced_", StringComparison.Ordinal))
                { problem = $"replaced folder '{rec.ReplacedFolder}' is not inside the profile"; return false; }
            }
            return true;
        }
        catch (Exception ex) { problem = ex.Message; return false; }
    }

    // ------------------------------------------------------------------------------------------------ verified copies

    public static string Sha256Of(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sha = System.Security.Cryptography.SHA256.Create();
        byte[] h = sha.ComputeHash(fs);
        var sb = new StringBuilder(h.Length * 2);
        foreach (byte b in h) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    /// <summary>Copies <paramref name="src"/> to a NEW file <paramref name="dst"/> (never overwrites): temp file, size and SHA-256 compared with the source, then renamed.</summary>
    private static void CopyVerified(string src, string dst, string expectedHash)
    {
        if (File.Exists(dst)) throw new IOException("'" + dst + "' already exists");
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        string tmp = dst + "." + Guid8() + ".tmp";
        try
        {
            File.Copy(src, tmp, false);
            if (new FileInfo(tmp).Length != new FileInfo(src).Length) throw new IOException("the copy of '" + src + "' has the wrong size");
            string got = Sha256Of(tmp);
            if (expectedHash.Length > 0 && got != expectedHash) throw new IOException("'" + src + "' changed while it was copied or the copy is damaged");
            File.Move(tmp, dst);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* leftover temp */ }
        }
    }

    private static bool BackupMatches(BcSidecarEntry e)
        => e.Backup.Length > 0 && File.Exists(e.Backup) && (e.Sha256.Length == 0 || Sha256Of(e.Backup) == e.Sha256);

    /// <summary>
    /// Puts a sidecar back from its verified backup. If Better Continents wrote a NEW file at that path in the meantime, that file is first copied
    /// (verified) into the profile's backup folder, then replaced atomically: nothing is lost either way. The backup is deleted only after the
    /// restored file has been verified. Throws on any problem and leaves the backup where it is.
    /// </summary>
    private static void RestoreSidecar(string profileDir, BcSidecarEntry e, int index, List<string> notes)
    {
        if (e.Backup.Length == 0 || !File.Exists(e.Backup)) return;
        string want = e.Sha256.Length > 0 ? e.Sha256 : Sha256Of(e.Backup);
        if (Sha256Of(e.Backup) != want) throw new InvalidDataException("the backup '" + Path.GetFileName(e.Backup) + "' no longer matches its recorded checksum; it was left untouched");

        string dir = Path.GetDirectoryName(e.Original)!;
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("the world folder '" + dir + "' no longer exists");

        if (File.Exists(e.Original))
        {
            if (Sha256Of(e.Original) == want)
            {
                Step($"restore:{index}:already-there");
            }
            else
            {
                string keep = Path.Combine(profileDir, BackupFolder, "newer-" + Stamp() + "-" + Guid8().Substring(0, 4) + "-" + Path.GetFileName(e.Original));
                CopyVerified(e.Original, keep, "");
                notes.Add("Better Continents had written a newer settings file; a copy of it is in '" + Path.Combine(BackupFolder, Path.GetFileName(keep)) + "'");
                Step($"restore:{index}:kept-newer");
                string tmp = e.Original + "." + Guid8() + ".tmp";
                try
                {
                    File.Copy(e.Backup, tmp, false);
                    if (Sha256Of(tmp) != want) throw new IOException("the restored copy does not match");
                    Step($"restore:{index}:copied");
                    File.Replace(tmp, e.Original, null);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }
        }
        else
        {
            string tmp = e.Original + "." + Guid8() + ".tmp";
            try
            {
                File.Copy(e.Backup, tmp, false);
                if (Sha256Of(tmp) != want) throw new IOException("the restored copy does not match");
                Step($"restore:{index}:copied");
                File.Move(tmp, e.Original);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }
        Step($"restore:{index}:placed");
        if (Sha256Of(e.Original) != want) throw new IOException("the restored settings file does not match its backup");
        File.Delete(e.Backup);
        e.Backup = "";
        e.Moved = false;
    }

    // ------------------------------------------------------------------------------------------------ import

    /// <summary>
    /// Better Continents' other maps the upgrade carries (CONTRACT-BC format 8; their consumers read them on a world whose maps_worldgen.json says BcMaps), each picture with its legend: the paint and moss
    /// maps (the export samples them for every world), the terrain, spawn and vegetation maps (the export copies a world's own into the folder) and the location exclusion mask (only in the export's
    /// sources/). Target name and legend (or null); the export's sources/ is looked in when the folder has none (<see cref="FindBcMap"/>).
    /// </summary>
    internal static readonly (string Name, string? Legend)[] BcOtherMaps =
    {
        ("paintmap.png", "paintmap.txt"), ("mossmap.png", null), ("terrainmap.png", "terrainmap.txt"), ("spawnmap.png", "spawnmap.txt"), ("vegetationmap.png", "vegetationmap.txt"),
        ("no_spawns_mask.png", null),
    };

    /// <summary>
    /// The files of an export that go into the profile: heightmap.png (heightmap-fine.png is NOT a heightmap: it comes only beside one, and the profile's copy is tied to it by CRC-32),
    /// biomemap.png, the forest map and the heat map when the export wrote them, the lava map (the export samples every world's Ashlands lava), the world's own cold map (from the export's
    /// sources/: Better Continents' exporter samples none), Better Continents' other maps (<see cref="BcOtherMaps"/>: in the folder, else in its sources/; the mask also as nospawns.png), the cfg
    /// (its forest and heat keys travel in it; the Coldmap Scale is added at staging) and the canonical json. The location map is never taken (the placed locations are in the save). A world
    /// that is only its baked layer on the game's terrain takes no map and no cfg.
    /// </summary>
    private static void ListPlan(string exportDir, IEnumerable<string>? jsonNames, List<(string Source, string Target)> plan, bool layerOnly = false)
    {
        if (!layerOnly)
        {
            bool hasHeightmap = File.Exists(Path.Combine(exportDir, "heightmap.png"));
            if (hasHeightmap) plan.Add((Path.Combine(exportDir, "heightmap.png"), "heightmap.png"));
            if (hasHeightmap && File.Exists(Path.Combine(exportDir, "heightmap-fine.png"))) plan.Add((Path.Combine(exportDir, "heightmap-fine.png"), "heightmap-fine.png"));
            if (File.Exists(Path.Combine(exportDir, "biomemap.png"))) plan.Add((Path.Combine(exportDir, "biomemap.png"), "biomemap.png"));
            if (File.Exists(Path.Combine(exportDir, "forestmap.png"))) plan.Add((Path.Combine(exportDir, "forestmap.png"), "forestmap.png"));
            if (File.Exists(Path.Combine(exportDir, "heatmap.png"))) plan.Add((Path.Combine(exportDir, "heatmap.png"), "heatmap.png"));
            if (File.Exists(Path.Combine(exportDir, "lavamap.png"))) plan.Add((Path.Combine(exportDir, "lavamap.png"), "lavamap.png"));
            string cold = Path.Combine(exportDir, "coldmap.png");
            if (!File.Exists(cold)) cold = Path.Combine(exportDir, "sources", "coldmap.png");
            if (File.Exists(cold)) plan.Add((cold, "coldmap.png"));
            foreach (var (name, legend) in BcOtherMaps)
            {
                string? picture = FindBcMap(exportDir, name);
                if (picture == null) continue;
                plan.Add((picture, name));
                // the legend beside the picture it came with (a folder's picture never takes the legend of sources/, nor the other way round)
                string? legendPath = legend != null ? Path.Combine(Path.GetDirectoryName(picture)!, legend) : null;
                if (legendPath != null && File.Exists(legendPath)) plan.Add((legendPath, legend!));
            }

            string cfg = Path.Combine(exportDir, "heightmap.cfg");
            if (!File.Exists(cfg))
            {
                string? first = Directory.GetFiles(exportDir, "*.cfg").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).FirstOrDefault();
                if (first != null) cfg = Path.Combine(exportDir, first);
            }
            if (File.Exists(cfg)) plan.Add((cfg, "heightmap.cfg"));
        }

        if (jsonNames != null)
            foreach (string n in jsonNames)
            {
                if (!PlainName(n)) throw new InvalidDataException("'" + n + "' is not a plain file name");
                if (File.Exists(Path.Combine(exportDir, n))) plan.Add((Path.Combine(exportDir, n), n));
            }
    }

    /// <summary>The picture of one of <see cref="BcOtherMaps"/> in an export folder: the folder's own, else its sources/ (the location exclusion mask also under Better Continents' short name nospawns.png). Null when there is none.</summary>
    internal static string? FindBcMap(string exportDir, string name)
    {
        foreach (string dir in new[] { exportDir, Path.Combine(exportDir, "sources") })
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
            if (name == "no_spawns_mask.png" && File.Exists(Path.Combine(dir, "nospawns.png"))) return Path.Combine(dir, "nospawns.png");
        }
        return null;
    }

    /// <summary>
    /// The conversion of an export's biome legend (biomemap.txt: Better Continents' "Biome: colour" lines, with the names Expand World Data gives the biomes it adds) for the upgrade: the game sets it
    /// (ProjectImporter's BcBiomeMapImport, which needs the Director's palettes); null in the offline tests, which then carry biomemap.png as it is and no biomemap_names.json. Arguments: the picture's
    /// bytes and the legend's text. A null result (or one without a picture) leaves biomemap.png as it is.
    /// </summary>
    public static Func<byte[], string, BcBiomeConversion?>? ConvertBiomeLegend;

    /// <summary>
    /// Copies an export folder's files into the world's profile folder (never the global templates): heightmap.png (and heightmap-fine.png beside it),
    /// biomemap.png, forestmap.png, heatmap.png, lavamap.png, coldmap.png, heightmap.cfg (or the first *.cfg, ordinal), the baked layer placements.bcp (when the plan says so), the world's 0.11.2
    /// rules (maps_worldgen.json, see <see cref="BcWorldPlan.WorldgenRulesJsonText"/>) and any canonical json. A file already in the profile is moved aside, not overwritten.
    /// All-or-nothing: every file is first staged next to its target (the profile is untouched if that fails), the plan is written to the record, and only
    /// then are the files swapped in one by one; any failure puts the profile back exactly as it was. Throws if the folder holds no terrain at all.
    /// </summary>
    public static List<string> ImportExportFolder(string exportDir, string profileDir, BcUpgradeRecord rec, IEnumerable<string>? jsonNames = null, BcWorldPlan? world = null)
    {
        if (!Directory.Exists(exportDir)) throw new DirectoryNotFoundException(exportDir);
        Directory.CreateDirectory(profileDir);
        var plan = new List<(string Source, string Target)>();
        ListPlan(exportDir, jsonNames, plan, world?.LayerOnly == true);
        // The baked layer (BAKE-DESIGN 3.11): into the profile, where Better Bakes takes it as the applied layer the next time the world starts. Carried only when the plugin is installed.
        if (world != null && world.CarryLayer && File.Exists(Path.Combine(exportDir, "placements.bcp")))
            plan.Add((Path.Combine(exportDir, "placements.bcp"), "placements.bcp"));
        bool layerOnlyImport = world?.LayerOnly == true && plan.Any(p => p.Target == "placements.bcp");
        if (!layerOnlyImport && !plan.Any(p => p.Target == "heightmap.png" || p.Target == "biomemap.png"))
            throw new InvalidDataException("the export folder holds neither heightmap.png nor biomemap.png");
        // The world's size (world.json, CONTRACT A3.1) is written here, not through WorldConfigStore, which refuses every write to a world's world.json once the world exists:
        // the upgrade is the one writer the contract allows. It goes through the same all-or-nothing staging as the maps.
        var generated = new Dictionary<string, string>(StringComparer.Ordinal);
        if (world != null) { generated["world.json"] = world.WorldJsonText(); plan.Add((string.Empty, "world.json")); }
        // Alt biomes (CONTRACT A4 / ALTBIOMES-DESIGN 6): BC10's export of the alt biomes AS PLACED (altbiomemap.png + .txt) goes in with altbiomes.json Mode PlantedOnly, so the new
        // world plants exactly that and adds none at random. Same staging, same record, same revert as every other file.
        if (world != null && world.CarryAlt && File.Exists(Path.Combine(exportDir, "altbiomemap.png")))
        {
            plan.Add((Path.Combine(exportDir, "altbiomemap.png"), "altbiomemap.png"));
            if (File.Exists(Path.Combine(exportDir, "altbiomemap.txt"))) plan.Add((Path.Combine(exportDir, "altbiomemap.txt"), "altbiomemap.txt"));
            generated["altbiomes.json"] = BcWorldPlan.AltBiomesJsonText;
            plan.Add((string.Empty, "altbiomes.json"));
        }
        rec.WorldRadius = world?.WorldRadius ?? 0f;
        rec.EdgeSize = world?.EdgeSize ?? 0f;
        rec.Layout = world?.Layout ?? "";
        rec.Sectors = world?.Sectors ?? "";
        // "Skip Default Locations": the world's own flag, written where the Locations module reads it. A profile that already has the file (or an import that brings one) keeps its own.
        if (world != null && world.SkipDefaultLocations && !File.Exists(Path.Combine(profileDir, "better_locations_config.json")) && !plan.Any(p => p.Target == "better_locations_config.json"))
        {
            generated["better_locations_config.json"] = BcWorldPlan.SkipLocationsJsonText;
            plan.Add((string.Empty, "better_locations_config.json"));
        }
        // The rules BetterWorlds 0.11.2 gives a world it creates, decided for this one by what Better Continents did with it (see BcWorldPlan.WorldgenRulesJsonText).
        if (world != null && !plan.Any(p => p.Target == BcWorldPlan.WorldgenRulesFile))
        {
            generated[BcWorldPlan.WorldgenRulesFile] = world.WorldgenRulesJsonText(plan.Any(p => p.Target == "lavamap.png"));
            plan.Add((string.Empty, BcWorldPlan.WorldgenRulesFile));
        }
        // biomemap.txt (0.11.2): the Expand World Data biomes the export names go into biomemap_names.json, and a legend whose colours BetterWorlds would read otherwise gets its picture recoloured
        var convertedBytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string biomeLegend = Path.Combine(exportDir, "biomemap.txt");
        if (ConvertBiomeLegend != null && File.Exists(biomeLegend) && plan.FirstOrDefault(p => p.Target == "biomemap.png") is { Source.Length: > 0 } biomeEntry)
        {
            BcBiomeConversion? conversion = ConvertBiomeLegend(File.ReadAllBytes(biomeEntry.Source), File.ReadAllText(biomeLegend));
            if (conversion != null)
            {
                rec.BiomeLegendNotes = conversion.Notes.ToList();
                if (conversion.Png != null) convertedBytes["biomemap.png"] = conversion.Png;
                if (conversion.NamesJson != null && !plan.Any(p => p.Target == "biomemap_names.json"))
                {
                    generated["biomemap_names.json"] = conversion.NamesJson;
                    plan.Add((string.Empty, "biomemap_names.json"));
                }
            }
        }
        rec.AltBiomesCarried = generated.ContainsKey("altbiomes.json");
        rec.BakedLayerCarried = plan.Any(p => p.Target == "placements.bcp");
        rec.SkipLocationsCarried = generated.ContainsKey("better_locations_config.json");

        CleanStaleTemps(profileDir);

        // 1. stage
        var staged = new List<(string Target, string Tmp)>();
        try
        {
            for (int i = 0; i < plan.Count; i++)
            {
                string tmp = Path.Combine(profileDir, plan[i].Target + "." + Guid8() + ".tmp");
                staged.Add((plan[i].Target, tmp));
                if (generated.TryGetValue(plan[i].Target, out string? generatedText))
                {
                    File.WriteAllBytes(tmp, new UTF8Encoding(false).GetBytes(generatedText));
                }
                else if (convertedBytes.TryGetValue(plan[i].Target, out byte[]? converted))
                {
                    File.WriteAllBytes(tmp, converted);
                }
                else if (plan[i].Target == "heightmap.cfg" && world != null)
                {
                    // the export's cfg names the world's own size; its maps may span another one (see BcWorldPlan): the cfg must say what the maps span. The scales of the heat and
                    // cold maps the import carries go in with it (the export writes no Coldmap Scale).
                    File.WriteAllBytes(tmp, new UTF8Encoding(false).GetBytes(world.CfgText(File.ReadAllText(plan[i].Source),
                        plan.Any(p => p.Target == "heatmap.png"), plan.Any(p => p.Target == "coldmap.png"))));
                }
                else
                {
                    File.Copy(plan[i].Source, tmp, false);
                    if (new FileInfo(tmp).Length != new FileInfo(plan[i].Source).Length) throw new IOException("the staged copy of " + plan[i].Target + " has the wrong size");
                }
                Step($"import:staged:{i}");
            }
        }
        catch (Exception ex) when (NotCrash(ex))
        {
            foreach (var (_, tmp) in staged) try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }

        // 2. intent record
        string replaced = Path.Combine(profileDir, "_upgrade_replaced_" + Stamp());
        rec.State = "Importing";
        rec.ImportedFiles = new List<string>();
        rec.Replaced = new List<BcReplacedEntry>();
        rec.Staged = staged.Select(s => Path.GetFileName(s.Tmp)).ToList();
        rec.ReplacedFolder = replaced;
        try { WriteRecord(profileDir, rec); }
        catch (Exception ex) when (NotCrash(ex))
        {
            foreach (var (_, tmp) in staged) try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }

        // 3. swap
        try
        {
            Step("import:intent");
            for (int i = 0; i < staged.Count; i++)
            {
                string target = staged[i].Target;
                string dest = Path.Combine(profileDir, target);
                if (File.Exists(dest))
                {
                    Directory.CreateDirectory(replaced);
                    string stored = UniqueNameIn(replaced, target);
                    rec.Replaced.Add(new BcReplacedEntry { Name = target, Stored = stored });
                    WriteRecord(profileDir, rec);                 // the plan first, then the move: a crash in between is a no-op to undo
                    File.Move(dest, Path.Combine(replaced, stored));
                    Step($"import:aside:{i}");
                }
                File.Move(staged[i].Tmp, dest);
                rec.ImportedFiles.Add(target);
                WriteRecord(profileDir, rec);
                Step($"import:swapped:{i}");
            }
        }
        catch (Exception ex) when (NotCrash(ex))
        {
            RollbackImport(profileDir, rec, staged);
            throw new IOException("Importing the export failed and was undone: " + ex.Message, ex);
        }

        rec.Staged = new List<string>();
        return rec.ImportedFiles.ToList();
    }

    private static readonly System.Text.RegularExpressions.Regex StagedTemp =
        new(@"^(heightmap\.png|heightmap-fine\.png|biomemap\.png|forestmap\.png|heatmap\.png|lavamap\.png|coldmap\.png|placements\.bcp|altbiomemap\.(png|txt)|heightmap\.cfg|[A-Za-z0-9_\-]+\.json|" +
            @"(paintmap|terrainmap|spawnmap|vegetationmap)\.(png|txt)|mossmap\.png|no_spawns_mask\.png)\.[0-9a-f]{8}\.tmp$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Removes staged copies that a crashed import left in the profile folder (they can be as big as the maps).</summary>
    private static void CleanStaleTemps(string profileDir)
    {
        try
        {
            foreach (string f in Directory.GetFiles(profileDir, "*.tmp"))
                if (StagedTemp.IsMatch(Path.GetFileName(f))) try { File.Delete(f); } catch { }
        }
        catch { }
    }

    private static void RollbackImport(string profileDir, BcUpgradeRecord rec, List<(string Target, string Tmp)> staged)
    {
        foreach (string name in Enumerable.Reverse(rec.ImportedFiles.ToList()))
            try { string p = Path.Combine(profileDir, name); if (File.Exists(p)) File.Delete(p); } catch { /* the export folder still has the source */ }
        foreach (BcReplacedEntry r in Enumerable.Reverse(rec.Replaced.ToList()))
            try
            {
                string stored = Path.Combine(rec.ReplacedFolder, r.Stored), dest = Path.Combine(profileDir, r.Name);
                if (File.Exists(stored) && !File.Exists(dest)) File.Move(stored, dest);
            }
            catch { /* stays in the replaced folder; the record names it */ }
        foreach (var (_, tmp) in staged) try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        try { if (rec.ReplacedFolder.Length > 0 && Directory.Exists(rec.ReplacedFolder) && !Directory.EnumerateFileSystemEntries(rec.ReplacedFolder).Any()) Directory.Delete(rec.ReplacedFolder); } catch { }
        rec.ImportedFiles = new List<string>();
        rec.Replaced = new List<BcReplacedEntry>();
        rec.Staged = new List<string>();
        rec.State = "Failed";
        try { WriteRecord(profileDir, rec); } catch { }
    }

    /// <summary>Records the upgrade as pending and marks the profile (Origin "bc-upgrade", Isolated: no fallback to the global templates).</summary>
    public static void MarkPending(string profileDir, BcUpgradeRecord rec)
    {
        rec.State = "Pending";
        if (rec.CreatedUtc.Length == 0) rec.CreatedUtc = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        WriteRecord(profileDir, rec);
        EditMarker(profileDir, m =>
        {
            m["Origin"] = "bc-upgrade";
            m["Isolated"] = true;
            m["BcUpgrade"] = "Upgraded from Better Continents v" + rec.FromVersion + " (" + rec.State + ")";
        });
    }

    // ------------------------------------------------------------------------------------------------ apply

    /// <summary>
    /// Takes every sidecar out of Better Continents' sight so it sees an ordinary world. Run BEFORE BC10 reads the world (it reads it in ZNet.SetServer):
    /// BC10 writes its sidecar back on every save, so this cannot be done while the world is running.
    /// Each sidecar is copied into the profile's backup folder (outside the Valheim save tree), the copy is verified by size and SHA-256, and only then is
    /// the original deleted. The plan is recorded first, so a crash at any point is resumed on the next start; any failure puts every sidecar back so BC10
    /// still finds the complete original set. Returns false (nothing lost, nothing half-moved) if it could not be done.
    /// </summary>
    public static bool ApplyPending(string profileDir, BcUpgradeRecord rec, IEnumerable<string> existingSidecars, out string message, Func<string, bool>? isCloud = null)
    {
        message = "";
        if (!ValidateRecord(profileDir, rec, out string problem))
        {
            message = "The upgrade record looks damaged or foreign (" + problem + "); nothing was moved. The world keeps running on Better Continents.";
            return false;
        }

        // resume: an original that is gone while its verified backup exists was moved by an earlier, interrupted run
        foreach (BcSidecarEntry e in rec.Sidecars)
            if (!e.Moved && !File.Exists(e.Original) && BackupMatches(e)) e.Moved = true;

        foreach (string path in existingSidecars)
        {
            if (!IsSidecarPath(path) || !File.Exists(path)) continue;
            if (!rec.Sidecars.Any(e => !e.Moved && string.Equals(e.Original, path, StringComparison.OrdinalIgnoreCase)))
                rec.Sidecars.Add(new BcSidecarEntry { Original = path });
        }

        var todo = rec.Sidecars.Where(e => !e.Moved && File.Exists(e.Original)).ToList();
        if (isCloud != null && todo.Any(e => isCloud(e.Original)))
        {
            message = "This world's Better Continents settings are in Steam Cloud storage, and BetterWorlds does not move cloud files (Steam would put them back). " +
                      "Nothing was changed and the world keeps running on Better Continents. Move the world to local storage first, or revert the upgrade.";
            return false;
        }

        string backups = Path.Combine(profileDir, BackupFolder);
        string stamp = Stamp();
        int n = 0;
        try
        {
            foreach (BcSidecarEntry e in todo)
            {
                e.Size = new FileInfo(e.Original).Length;
                e.Sha256 = Sha256Of(e.Original);
                // a copy left by an interrupted run is reused if it is the same file; anything else gets a fresh, unused name
                bool reusable = e.Backup.Length > 0 && InsideDir(backups, e.Backup) && (!File.Exists(e.Backup) || Sha256Of(e.Backup) == e.Sha256);
                if (!reusable)
                {
                    string candidate;
                    do { candidate = Path.Combine(backups, stamp + "-" + (++n) + "-" + Path.GetFileName(e.Original)); } while (File.Exists(candidate));
                    e.Backup = candidate;
                }
            }
            rec.State = "Applying";
            WriteRecord(profileDir, rec);                               // the plan, before anything moves
        }
        catch (Exception ex) when (NotCrash(ex))
        {
            message = $"Could not prepare the upgrade ({ex.Message}). Nothing was moved; the world keeps running on Better Continents.";
            return false;
        }

        try
        {
            Step("apply:intent");
            for (int i = 0; i < todo.Count; i++)
            {
                BcSidecarEntry e = todo[i];
                if (!(File.Exists(e.Backup) && Sha256Of(e.Backup) == e.Sha256)) CopyVerified(e.Original, e.Backup, e.Sha256);
                Step($"apply:copied:{i}");
                File.Delete(e.Original);
                e.Moved = true;
                Step($"apply:deleted:{i}");
                WriteRecord(profileDir, rec);
            }
            Step("apply:final");
        }
        catch (Exception ex) when (NotCrash(ex))
        {
            // Put everything back so BC10 finds the full original set (a half-moved set could make it import an older flat file).
            var notes = new List<string>();
            var errors = new List<string>();
            for (int i = 0; i < todo.Count; i++)
            {
                BcSidecarEntry e = todo[i];
                try
                {
                    if (!File.Exists(e.Original) && File.Exists(e.Backup)) RestoreSidecar(profileDir, e, i, notes);
                    else if (File.Exists(e.Original) && File.Exists(e.Backup) && Sha256Of(e.Original) == e.Sha256) { File.Delete(e.Backup); e.Backup = ""; }
                    e.Moved = false;
                }
                catch (Exception rex) when (NotCrash(rex)) { errors.Add(rex.Message); }
            }
            if (errors.Count == 0)
            {
                rec.State = "Pending";
                try { WriteRecord(profileDir, rec); } catch { }
                message = $"Could not finish the upgrade ({ex.Message}). Everything was put back; the world keeps running on Better Continents and the upgrade stays prepared.";
            }
            else
            {
                message = $"Could not finish the upgrade ({ex.Message}) and could not put everything back ({string.Join("; ", errors)}). Your settings files are safe in '{backups}'; use Revert upgrade.";
            }
            return false;
        }

        rec.State = "Applied";
        rec.AppliedUtc = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        string tail = "";
        try { WriteRecord(profileDir, rec); }
        catch (Exception ex) when (NotCrash(ex)) { tail = $" (the record could not be updated: {ex.Message}; it completes on the next start)"; }
        EditMarker(profileDir, m => m["BcUpgrade"] = "Upgraded from Better Continents v" + rec.FromVersion + " (Applied)");
        message = $"Moved {todo.Count} Better Continents settings file(s) into this world's profile; this world now runs on its BetterWorlds v13 profile." + tail;
        return true;
    }

    // ------------------------------------------------------------------------------------------------ revert

    /// <summary>
    /// Puts the sidecar back and takes the imported profile files out of the way (moved to a folder, never deleted); profile files that the import had
    /// moved aside are put back. Works for a Pending, Applying, Applied or interrupted (Importing / Reverting) upgrade, and can be run again after a
    /// failure: every step is idempotent. Returns false while anything is left undone. The world returns to Better Continents the next time it starts.
    /// </summary>
    public static bool Revert(string profileDir, BcUpgradeRecord rec, out string message)
    {
        if (!ValidateRecord(profileDir, rec, out string problem))
        {
            message = "The upgrade record looks damaged or foreign (" + problem + "); nothing was changed.";
            return false;
        }
        var failures = new List<string>();
        var notes = new List<string>();
        try
        {
            rec.State = "Reverting";
            WriteRecord(profileDir, rec);
        }
        catch (Exception ex) when (NotCrash(ex))
        {
            message = $"Could not start the revert ({ex.Message}). Nothing was changed.";
            return false;
        }
        Step("revert:intent");

        // old (version 1) records did not list what they replaced: rebuild it from the folder
        if (rec.Replaced.Count == 0 && rec.ReplacedFolder.Length > 0 && Directory.Exists(rec.ReplacedFolder))
            foreach (string f in Directory.GetFiles(rec.ReplacedFolder))
            {
                string name = Path.GetFileName(f);
                if (rec.ImportedFiles.Contains(name)) rec.Replaced.Add(new BcReplacedEntry { Name = name, Stored = name });
            }

        for (int i = 0; i < rec.Sidecars.Count; i++)
        {
            try
            {
                RestoreSidecar(profileDir, rec.Sidecars[i], i, notes);
                Step($"revert:restored:{i}");
                WriteRecord(profileDir, rec);
            }
            catch (Exception ex) when (NotCrash(ex)) { failures.Add($"'{Path.GetFileName(rec.Sidecars[i].Original)}': {ex.Message}"); }
        }

        string away = Path.Combine(profileDir, "_upgrade_reverted_" + Stamp());
        int moved = 0, restoredFiles = 0;
        // Per file: the imported version goes away, then the file it replaced (if any) comes back. Each step looks at the disk, not at what it did before,
        // so a revert that was cut short is simply run again: a profile file that was already put back is never mistaken for an imported one.
        var names = rec.ImportedFiles.Concat(rec.Replaced.Select(r => r.Name)).Distinct().ToList();
        foreach (string name in names)
        {
            try
            {
                string p = Path.Combine(profileDir, name);
                BcReplacedEntry? rep = rec.Replaced.FirstOrDefault(r => r.Name == name);
                bool storedStillAside = rep != null && File.Exists(Path.Combine(rec.ReplacedFolder, rep.Stored));
                bool dest = File.Exists(p);
                if (dest && (rep == null || storedStillAside))
                {
                    Directory.CreateDirectory(away);
                    File.Move(p, Path.Combine(away, UniqueNameIn(away, name)));
                    moved++;
                    Step($"revert:imported-away:{name}");
                    dest = false;
                }
                if (storedStillAside)
                {
                    if (dest) { notes.Add($"'{name}' exists again in the profile; the earlier copy stays in '{Path.GetFileName(rec.ReplacedFolder)}'"); continue; }
                    File.Move(Path.Combine(rec.ReplacedFolder, rep!.Stored), p);
                    restoredFiles++;
                    Step($"revert:replaced-back:{name}");
                }
            }
            catch (Exception ex) when (NotCrash(ex)) { failures.Add($"'{name}': {ex.Message}"); }
        }
        foreach (string tmp in rec.Staged)
            try { string p = Path.Combine(profileDir, tmp); if (File.Exists(p)) File.Delete(p); } catch { }
        CleanStaleTemps(profileDir);
        try { if (rec.ReplacedFolder.Length > 0 && Directory.Exists(rec.ReplacedFolder) && !Directory.EnumerateFileSystemEntries(rec.ReplacedFolder).Any()) Directory.Delete(rec.ReplacedFolder); } catch { }

        if (failures.Count > 0)
        {
            try { WriteRecord(profileDir, rec); } catch { }
            message = "The revert is not complete: " + string.Join("; ", failures) + ". Nothing was deleted; fix the problem and press Revert upgrade again.";
            return false;
        }

        Step("revert:final");
        rec.State = "Reverted";
        rec.RevertedUtc = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        rec.ImportedFiles = new List<string>();
        rec.Replaced = new List<BcReplacedEntry>();
        rec.Staged = new List<string>();
        string tail = "";
        try { WriteRecord(profileDir, rec); }
        catch (Exception ex) when (NotCrash(ex)) { tail = $" (the record could not be updated: {ex.Message})"; }
        EditMarker(profileDir, m =>
        {
            m["Origin"] = "legacy-bc";
            m["Isolated"] = true;
            m["BcUpgrade"] = "Upgrade reverted";
        });
        message = "Upgrade reverted: the Better Continents settings file is back" + (moved > 0 ? $" and {moved} imported file(s) were moved to '{Path.GetFileName(away)}'" : "") +
                  (restoredFiles > 0 ? $"; {restoredFiles} earlier profile file(s) were put back" : "") +
                  (notes.Count > 0 ? ". Note: " + string.Join("; ", notes) : "") + ". Start the world again to run it on Better Continents." + tail;
        return true;
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------
//  Finished-export checks (plain .NET, so the offline harness can run them).
// ---------------------------------------------------------------------------------------------------------------------------------

/// <summary>What BC10 wrote into manifest.json about the heights (the last file an export writes: a folder with one is a finished export).</summary>
public sealed class BcExportManifest
{
    public bool Found;
    public long ClippedLow, ClippedHigh, EdgeRingClipped;
    public double HeightmapAmount;
    public int Size;
    public double MinMetres = double.NaN, MaxMetres = double.NaN;
    /// <summary>What the export's maps span (BC10's MapGeometry): <c>worldRadius</c> and <c>totalRadius</c> in metres; NaN when the manifest does not say.
    /// <c>BetterContinentsWorld</c> is false for a world that keeps the game's own terrain.</summary>
    public double WorldRadius = double.NaN, TotalRadius = double.NaN;
    public bool BetterContinentsWorld = true;
    /// <summary>The manifest's <c>altBiomes</c> object (null in the file when the export wrote no alt-biome map): colours, regions, regions left out past 254 combinations.</summary>
    public bool AltBiomesWritten;
    public int AltClasses, AltRegions, AltDropped;
    public string Note = "";

    public static BcExportManifest Read(string exportDir)
    {
        var m = new BcExportManifest();
        try
        {
            string p = Path.Combine(exportDir, "manifest.json");
            if (!File.Exists(p) || new FileInfo(p).Length > 4 * 1024 * 1024) return m;
            JObject o = JObject.Parse(File.ReadAllText(p));
            m.Found = true;
            m.ClippedLow = o.Value<long?>("clippedLow") ?? 0;
            m.ClippedHigh = o.Value<long?>("clippedHigh") ?? 0;
            m.EdgeRingClipped = o.Value<long?>("edgeRingClipped") ?? 0;
            m.HeightmapAmount = o.Value<double?>("heightmapAmount") ?? 0;
            m.Size = o.Value<int?>("size") ?? 0;
            m.WorldRadius = o.Value<double?>("worldRadius") ?? double.NaN;
            m.TotalRadius = o.Value<double?>("totalRadius") ?? double.NaN;
            m.BetterContinentsWorld = o.Value<bool?>("betterContinentsWorld") ?? true;
            if (o["altBiomes"] is JObject ab)
            {
                m.AltBiomesWritten = true;
                m.AltClasses = ab.Value<int?>("classes") ?? 0;
                m.AltRegions = ab.Value<int?>("regions") ?? 0;
                m.AltDropped = ab.Value<int?>("droppedRegions") ?? 0;
            }
            if (o["heightRangeMetres"] is JArray a && a.Count == 2) { m.MinMetres = a[0].Value<double>(); m.MaxMetres = a[1].Value<double>(); }
        }
        catch (Exception ex) { m.Note = ex.Message; }
        return m;
    }
}

/// <summary>
/// The size and layout an upgraded world gets (CONTRACT A3.1 / A3.6): world.json keeps the world's OWN World Size / Edge Size from Better Continents, and its layout is
/// "scaled" for settings version 12 (a world made since Better Continents 0.10: its maps span its size and the game's own biome bands, rings, lakes and minimap are laid out to it)
/// and "vanilla" for an older one, whose maps span vanilla's 21000 m whatever its World Size says and where only the edge moved. heightmap.cfg carries what the maps really span
/// (the export's manifest), so an older resized world keeps its heights where they were.
/// </summary>
public sealed class BcWorldPlan
{
    /// <summary>What world.json says.</summary>
    public float WorldRadius = BcGeometry.VanillaRadius, EdgeSize = BcGeometry.VanillaEdge;
    public string Layout = "scaled";
    /// <summary>The sector map the world's save was written with (world.json "Sectors"): "wide" when the sidecar has Better Continents' wide-sectors marker (key 68), else "vanilla"
    /// (the game's own sectors: BC10's Auto kept them even in a big world). Never "x16": a Better Continents save cannot be one. Without this a save in the game's sectors would be
    /// converted to the wide layout at the first load (one way), because a radius over 16.35 km alone derives "wide".</summary>
    public string Sectors = "vanilla";
    /// <summary>Import BC10's alt-biome map (altbiomemap.png / .txt) and write altbiomes.json with Mode PlantedOnly.</summary>
    public bool CarryAlt;
    /// <summary>The exact text of the altbiomes.json the upgrade writes.</summary>
    public const string AltBiomesJsonText = "{\n  \"Mode\": \"PlantedOnly\"\n}\n";
    /// <summary>Import the export's baked layer (placements.bcp, for the Better Bakes plugin): set when Better Bakes is installed and the export wrote one.</summary>
    public bool CarryLayer;
    /// <summary>The world is the game's own terrain plus its baked layer: the profile gets no maps, only world.json and the layer.</summary>
    public bool LayerOnly;
    /// <summary>The world skips the game's default locations: the profile gets a better_locations_config.json that says so.</summary>
    public bool SkipDefaultLocations;
    /// <summary>The exact text of the better_locations_config.json the upgrade writes for a world that skips the default locations.</summary>
    public const string SkipLocationsJsonText = "{\n  \"skipDefaultLocations\": true\n}\n";
    /// <summary>What the exported maps span (heightmap.cfg's World Size / Edge Size).</summary>
    public float MapRadius = BcGeometry.VanillaRadius, MapEdge = BcGeometry.VanillaEdge;
    /// <summary>The maps span a size other than the world's own: heightmap.cfg is rewritten to say what they span.</summary>
    public bool FollowsMaps;
    /// <summary>The world's Coldmap Scale (Better Continents' default 10), written into heightmap.cfg when its cold map is carried.</summary>
    public float ColdmapScale = 10f;
    /// <summary>Under Better Continents the hazards followed the world's own biome map (its IsAshlands / IsDeepnorth fallback): the upgraded world keeps that (maps_worldgen.json).</summary>
    public bool HazardsFollowBiomeMap;
    /// <summary>Better Continents shaped this world (not a layer-only world, not one it left to the game): its other maps, biome precision and twin guard acted on it, so the upgraded world keeps them (maps_worldgen.json).</summary>
    public bool ShapedByBc;
    /// <summary>The world has no edge (Map Edge Drop-off = false in Better Continents): heightmap.cfg says so, and the upgraded world's BcEdgeKey rule applies it.</summary>
    public bool NoMapEdge;
    /// <summary>The export was asked for <c>edge=off</c> (heights as the world has them, drop-off included), so its export.cfg says Map Edge Drop-off = false whatever the world had: <see cref="CfgText"/> writes the world's own.</summary>
    public bool EdgeFromWorld;
    /// <summary>The world's Biome precision (0: none), written into heightmap.cfg when the export's cfg has no such key.</summary>
    public int BiomePrecision;
    /// <summary>Empty when the plan is usable; otherwise why the upgrade must not go on.</summary>
    public string Problem = "";
    public List<string> Notes = new();

    public float TotalRadius => WorldRadius + EdgeSize;
    public bool Wide => BcGeometry.IsWide(WorldRadius, EdgeSize);

    public static BcWorldPlan Make(int version, BcExtras extras, float ownRadius, float ownEdge, BcExportManifest? manifest)
    {
        var p = new BcWorldPlan { WorldRadius = ownRadius, EdgeSize = ownEdge, MapRadius = ownRadius, MapEdge = ownEdge };
        bool shapes = manifest == null || manifest.BetterContinentsWorld;
        p.Layout = shapes ? BcGeometry.LayoutFor(version, extras) : "vanilla";
        p.Sectors = (extras & BcExtras.WideSectors) != 0 ? "wide" : "vanilla";
        p.LayerOnly = (extras & BcExtras.LayerOnly) != 0 && BcCarry.BakesInstalled();
        p.SkipDefaultLocations = (extras & BcExtras.SkipDefaultLocations) != 0;
        p.HazardsFollowBiomeMap = shapes && !p.LayerOnly && (extras & BcExtras.BiomeMapUsed) != 0;
        p.ShapedByBc = shapes && !p.LayerOnly;
        // (a world Better Continents left to the game kept the game's edge whatever its settings said: its Patcher patches the edge checks for 10000 / 500 then)
        p.NoMapEdge = p.ShapedByBc && (extras & BcExtras.NoMapEdge) != 0;

        if (manifest != null && manifest.Found && !double.IsNaN(manifest.WorldRadius) && !double.IsNaN(manifest.TotalRadius))
        {
            p.MapRadius = (float)manifest.WorldRadius;
            p.MapEdge = (float)(manifest.TotalRadius - manifest.WorldRadius);
            if (Math.Abs(p.MapRadius - ownRadius) > 0.5f || Math.Abs(p.MapEdge - ownEdge) > 0.5f)
            {
                p.FollowsMaps = true;
                p.Notes.Add($"Its maps cover radius {p.MapRadius:0.###} m + edge {p.MapEdge:0.###} m, not the world's own radius {ownRadius:0.###} m + edge {ownEdge:0.###} m " +
                            "(a Better Continents before 0.10 moves only the edge of a world and keeps vanilla's layout), so heightmap.cfg says what the maps cover and world.json keeps the world's own size.");
            }
        }
        if (!BcGeometry.InRange(p.WorldRadius, p.EdgeSize))
            p.Problem = $"This world's size (radius {p.WorldRadius:0.###} m, edge {p.EdgeSize:0.###} m) is outside what a BetterWorlds world can have ({BcGeometry.RangeText}).";
        else if ((extras & BcExtras.WideSectors) != 0 && !p.Wide)
            p.Problem = $"This world saves its zones in Better Continents' wide sector layout, but a BetterWorlds world of radius {p.WorldRadius:0.###} m + edge {p.EdgeSize:0.###} m uses the standard one, " +
                        "so the save could not be read after an upgrade. Staying on Better Continents is the only safe choice.";
        return p;
    }

    /// <summary>The text of world.json (CONTRACT A3.1).</summary>
    public string WorldJsonText()
    {
        string n(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        return "{\n  \"WorldRadius\": " + n(WorldRadius) + ",\n  \"EdgeSize\": " + n(EdgeSize) + ",\n  \"Layout\": \"" + Layout + "\",\n  \"Sectors\": \"" + Sectors + "\"\n}\n";
    }

    /// <summary>
    /// The text of the upgraded world's <c>maps_worldgen.json</c>: the rules BetterWorlds 0.11.2 decides by a world's creation (MapsWorldFlags), here set to what Better Continents DID with this world, so
    /// that it plays on as it did. The heights come from the exported heightmap either way, so none of them moves ground:
    /// <list type="bullet">
    /// <item><c>HazardsFollowBiomeMap</c>: Better Continents 10 took IsAshlands / IsDeepnorth from a world's own biome map wherever it had no heat (cold) map. Only a world that HAD a biome map gets it:
    /// the export writes a biome map for every world (sampled), and on a world without one of its own that sampled map labels the Deep North's sea Ocean, so following it would lose the Deep North sea.</item>
    /// <item><c>EwdBiomeHeights</c>: off. The exported heights already hold Expand World Data's altitude rules as Better Continents applied them, and the export names no EWD biome (no biomemap_names.json).</item>
    /// <item><c>LavaMap</c>: on when the export's lavamap.png is carried: the lava as Better Continents drew it (its own lava map, or the game's pattern over its own base heights, which BetterWorlds' base
    /// heights would not reproduce).</item>
    /// <item><c>BcTerrainKeys</c>: off. The export samples the final heights (Blend / Add / Mask, the noise, the centre clamp, the drop-off, Override All off and the rough map are all in them), so
    /// applying the terrain keys again would apply them twice (CONTRACT-BC format 6).</item>
    /// <item><c>BcMaps</c>, <c>BiomePrecision</c>, <c>TwinGuard</c>: on (CONTRACT-BC format 6b) for a world Better Continents shaped: its other maps, its biome precision and its vegetation twin guard act
    /// at run time, so the export does not contain them. Off for a layer-only (GameTerrain) world and one Better Continents left to the game, which had none of them.</item>
    /// <item><c>BcEdgeKey</c>: on for a world Better Continents shaped (an edgeless Better Continents world stays edgeless: heightmap.cfg's Map Edge Drop-off = false takes away the ship push, the edge kill,
    /// the edge water and the edge wind; its exported heights already have no rim drop). Off for the others, whose edge Better Continents never moved.</item>
    /// </list>
    /// </summary>
    public string WorldgenRulesJsonText(bool lavaCarried)
        => new JObject
        {
            ["HazardsFollowBiomeMap"] = HazardsFollowBiomeMap,
            ["EwdBiomeHeights"] = false,
            ["LavaMap"] = lavaCarried && !LayerOnly,
            ["BcTerrainKeys"] = false,
            ["BcMaps"] = ShapedByBc,
            ["BiomePrecision"] = ShapedByBc,
            ["TwinGuard"] = ShapedByBc,
            ["BcEdgeKey"] = ShapedByBc,
            ["Note"] = "Written by the upgrade from Better Continents: the hazards, the lava, the maps and the vegetation keep what Better Continents did with this world; its terrain keys are already in the exported heights."
        }.ToString(Formatting.Indented) + "\n";

    /// <summary>The Director's per-world rules file (<c>MapsWorldFlags.FileName</c>; spelled out here, this file is also compiled alone by the offline tests).</summary>
    public const string WorldgenRulesFile = "maps_worldgen.json";

    /// <summary>
    /// The upgraded world's heightmap.cfg from the export's: the World Size / Edge Size of what the maps span (<see cref="AlignCfg"/>, when that differs from the world's own size), <c>Heatmap Scale</c>
    /// (10, the export's default encoding) when the heat map is carried and the cfg has none, <c>Coldmap Scale</c> (the world's own) when its cold map is carried, <c>Map Edge Drop-off</c> (the world's own:
    /// false for a world without an edge; written whenever the export was made with <c>edge=off</c>, <see cref="EdgeFromWorld"/>, and for an edgeless world in any case) and <c>Biome precision</c> (the world's
    /// own, when the export's cfg has none).
    /// </summary>
    public string CfgText(string text, bool heatCarried, bool coldCarried)
    {
        if (FollowsMaps) text = AlignCfg(text);
        string n(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (heatCarried) text = SetCfgKey(text, "Heatmap Scale", null, n(10f));
        if (coldCarried) text = SetCfgKey(text, "Coldmap Scale", n(ColdmapScale), n(ColdmapScale));
        if (EdgeFromWorld || NoMapEdge) text = SetCfgKey(text, "Map Edge Drop-off", NoMapEdge ? "false" : "true", NoMapEdge ? "false" : "true");
        if (BiomePrecision > 0) text = SetCfgKey(text, "Biome precision", null, BiomePrecision.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return text;
    }

    // Sets "key = value" (replacing an existing line when replace is given, else keeping it) or appends it.
    private static string SetCfgKey(string text, string key, string? replace, string append)
    {
        var line = new System.Text.RegularExpressions.Regex(@"(?mi)^(\s*" + System.Text.RegularExpressions.Regex.Escape(key) + @"\s*=\s*).*$");
        if (line.IsMatch(text)) return replace == null ? text : line.Replace(text, m => m.Groups[1].Value + replace);
        if (text.Length > 0 && !text.EndsWith("\n", StringComparison.Ordinal)) text += "\n";
        return text + key + " = " + append + "\n";
    }

    /// <summary>Rewrites the <c>World Size</c> / <c>Edge Size</c> lines of an export.cfg / heightmap.cfg to what the maps span (only used when that differs from the world's own size).</summary>
    public string AlignCfg(string text)
    {
        string n(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^(\s*World Size\s*=\s*).*$", m => m.Groups[1].Value + n(MapRadius));
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^(\s*Edge Size\s*=\s*).*$", m => m.Groups[1].Value + n(MapEdge));
        return text;
    }
}

public static class BcExportGuard
{
    private static string Norm(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// Is what Better Continents reports really OUR finished export? All of these must hold: it was seen running, it reports no error, its phase is
    /// "Done", the folder it reports is the folder we asked for, that folder has heightmap.png and manifest.json, and the same world is still loaded.
    /// (BC10's LastExportDir keeps the folder of the last export that finished, also after a cancel and across worlds.)
    /// </summary>
    public static bool Verify(string expectedDir, string? reportedDir, string? phase, string? lastError, bool seenRunning, long startUid, long currentUid, out string error)
    {
        error = "";
        if (!string.IsNullOrEmpty(lastError)) { error = lastError!; return false; }
        if (startUid == 0 || startUid != currentUid) { error = "the world changed while the export ran"; return false; }
        if (!seenRunning) { error = "Better Continents never reported a running export"; return false; }
        if (!string.Equals(phase, "Done", StringComparison.Ordinal)) { error = "the export ended in phase '" + (phase ?? "?") + "' (cancelled or failed)"; return false; }
        if (string.IsNullOrEmpty(reportedDir)) { error = "no export folder was produced"; return false; }
        try
        {
            if (!string.Equals(Norm(reportedDir!), Norm(expectedDir), StringComparison.OrdinalIgnoreCase))
            { error = "Better Continents reports a different export folder than the one requested (an older export?)"; return false; }
        }
        catch (Exception ex) { error = ex.Message; return false; }
        if (!Directory.Exists(expectedDir)) { error = "the export folder is missing"; return false; }
        if (!File.Exists(Path.Combine(expectedDir, "heightmap.png"))) { error = "the export has no heightmap.png"; return false; }
        if (!File.Exists(Path.Combine(expectedDir, "manifest.json"))) { error = "the export is not finished (no manifest.json)"; return false; }
        return true;
    }
}

/// <summary>Housekeeping for the export folders under BepInEx/config/BetterWorlds/legacy_bc_exports.</summary>
public static class BcExportFiles
{
    public static bool IsExportFolder(string exportsRoot, string dir)
    {
        try
        {
            string root = Path.GetFullPath(exportsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            return Path.GetFileName(full).StartsWith("export-", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>Deletes one export folder, only if it is an export-* folder under the exports root. Returns the bytes freed (0 if refused or missing).</summary>
    public static long Delete(string exportsRoot, string dir)
    {
        if (!IsExportFolder(exportsRoot, dir) || !Directory.Exists(dir)) return 0;
        long bytes = 0;
        try { foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) bytes += new FileInfo(f).Length; } catch { }
        try { Directory.Delete(dir, true); return bytes; } catch { return 0; }
    }

    /// <summary>Removes the export folders of one world that never finished (no manifest.json), except <paramref name="keep"/>.</summary>
    public static int PurgeUnfinished(string exportsRoot, string worldFolderName, string? keep)
    {
        int n = 0;
        try
        {
            string world = Path.Combine(exportsRoot, worldFolderName);
            if (!Directory.Exists(world)) return 0;
            foreach (string d in Directory.GetDirectories(world, "export-*"))
            {
                if (keep != null && string.Equals(Path.GetFullPath(d), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(Path.Combine(d, "manifest.json"))) continue;
                if (Delete(exportsRoot, d) >= 0 && !Directory.Exists(d)) n++;
            }
        }
        catch { }
        return n;
    }

    /// <summary>Removes every export-* folder of one world (the offered cleanup after a successful upgrade). Returns (folders, bytes).</summary>
    public static (int Folders, long Bytes) DeleteAll(string exportsRoot, string worldFolderName)
    {
        int n = 0; long bytes = 0;
        try
        {
            string world = Path.Combine(exportsRoot, worldFolderName);
            if (!Directory.Exists(world)) return (0, 0);
            foreach (string d in Directory.GetDirectories(world, "export-*"))
            {
                long b = Delete(exportsRoot, d);
                if (!Directory.Exists(d)) { n++; bytes += b; }
            }
            try { if (!Directory.EnumerateFileSystemEntries(world).Any()) Directory.Delete(world); } catch { }
        }
        catch { }
        return (n, bytes);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------
//  Texts shown to the user.
// ---------------------------------------------------------------------------------------------------------------------------------

public static class LegacyTexts
{
    public static string Banner(LegacyInfo info) =>
        $"This world was made with Better Continents (settings v{info.Version}) and runs on the Better Continents plugin, exactly as before. " +
        "BetterWorlds leaves its terrain alone. You can upgrade it to a BetterWorlds v13 profile (Utilities tab > Upgrade to v13): the studio tools " +
        "then work on it. Your save is not modified, and the upgrade can be reverted." +
        (CarriedShort(info) is { Length: > 0 } carried ? " " + carried : "") +
        (info.HasExtras ? " Careful: " + ExtrasWarning(info) : "");

    public static string MissingPlugin(LegacyInfo info) =>
        $"This world has a Better Continents settings file (v{info.Version}), but the Better Continents plugin is not installed, so its terrain, biomes and " +
        "locations cannot be generated correctly. Install the Better Continents plugin (BetterContinents.dll) to play it as it was made, or open the world " +
        "on a computer that has it and upgrade it to a BetterWorlds v13 profile first. Do not play it like this: the terrain would not match the save.";

    public static string ExtrasWarning(LegacyInfo info)
    {
        var parts = new List<string>();
        // Only what the upgrade does NOT carry is listed. Alt biomes are carried as a planted map (AltBiomesCarried says what that loses); the baked layer is carried when Better Bakes is
        // installed (and with it a game-terrain world that holds nothing else); the forest, the heat map and "skip default locations" are carried. Wide sectors only block an upgrade when the
        // upgraded world would not be wide too (then its save could not be read): a big world keeps them.
        BcExtras left = info.Extras & ~info.CarriedMask;
        if ((left & BcExtras.WideSectors) != 0) parts.Add("wide sectors in a world smaller than 16.35 km (its save is in the wide layout, which a BetterWorlds world of that size does not use)");
        if ((left & BcExtras.BakedLayer) != 0) parts.Add("its baked placement layer (towns and buildings baked by Better Continents; install Better Bakes, which is part of BetterWorlds, before upgrading to carry it)");
        if ((left & BcExtras.GameTerrain) != 0) parts.Add("the game's own terrain with Better Continents features on top");
        if ((left & BcExtras.Unknown) != 0) parts.Add("something in the settings file this version cannot read");
        if (parts.Count == 0) return "";
        return "this world uses " + string.Join(", ", parts) + ". A BetterWorlds v13 profile cannot reproduce " + (parts.Count == 1 ? "it" : "them") +
               ", so after an upgrade they would be LOST or look different. Staying on Better Continents is recommended.";
    }

    /// <summary>One line for the Utilities tab and the console: the world's size, layout and sector layout in Better Continents, and what the upgrade keeps.</summary>
    public static string SizeLine(LegacyInfo info)
    {
        bool wide = (info.Extras & BcExtras.WideSectors) != 0;
        string sectors = wide
            ? (info.WideSectorsKept
                ? " Its save uses Better Continents' wide sectors: the upgraded world records Sectors \"wide\" in world.json, so the save is read exactly as before."
                : " Warning: its save is in the wide-sector layout but this size is too small for it.")
            : (info.WideSectorsKept
                ? " Its save uses the game's own sectors: the upgraded world records Sectors \"vanilla\" in world.json, so the save is not converted."
                : "");
        string alt = CarriedShort(info) is { Length: > 0 } carried ? " " + carried : "";
        return $"World size: radius {info.WorldSize:0.###} m + edge {info.EdgeSize:0.###} m, {info.Layout} layout. The upgrade keeps this size (world.json); the world's size cannot be changed afterwards." + sectors + alt;
    }

    /// <summary>What the upgrade carries over besides the maps, one sentence each (for the banner and the size line): alt biomes, the baked layer, the forest, the heat, cold and lava maps, "skip default
    /// locations", and since 0.11.2 Better Continents' other maps (paint, moss, terrain, spawn, vegetation, the location exclusion mask), the biome precision and "no map edge".</summary>
    public static string CarriedShort(LegacyInfo info)
    {
        var s = new List<string>();
        if (info.HasAltBiomes) s.Add(AltBiomesShort);
        if ((info.Extras & BcExtras.BakedLayer) != 0)
            s.Add(BcCarry.BakesInstalled() ? "Its baked layer (towns and buildings baked by Better Continents) is carried over to Better Bakes." : "Its baked layer is NOT carried: Better Bakes is not installed.");
        if ((info.Extras & BcExtras.ForestUsed) != 0) s.Add("Its forest (map, scale, offset) is carried over as forestmap.png.");
        if ((info.Extras & BcExtras.HeatUsed) != 0) s.Add("Its heat map is carried over as heatmap.png.");
        if ((info.Extras & BcExtras.ColdUsed) != 0) s.Add($"Its cold map is carried over as coldmap.png (Coldmap Scale {info.ColdmapScale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}); its calm Deep North sea stays on the game's own ring.");
        if ((info.Extras & BcExtras.LavaUsed) != 0) s.Add("Its lava map is carried over as lavamap.png.");
        if ((info.Extras & BcExtras.SkipDefaultLocations) != 0) s.Add("Its 'skip default locations' setting is carried over.");
        var maps = new List<string>();
        if ((info.Extras & BcExtras.PaintUsed) != 0) maps.Add("paint map (paintmap.png: the ground paint colours)");
        if ((info.Extras & BcExtras.MossUsed) != 0) maps.Add("moss map (mossmap.png: the Mistlands ground cover)");
        if ((info.Extras & BcExtras.TerrainMapUsed) != 0) maps.Add("terrain map (terrainmap.png: the ground textures by name)");
        if ((info.Extras & BcExtras.SpawnMapUsed) != 0) maps.Add("spawn map (spawnmap.png: which creatures spawn where)");
        if ((info.Extras & BcExtras.VegetationMapUsed) != 0) maps.Add("vegetation map (vegetationmap.png: which plants grow where)");
        if ((info.Extras & BcExtras.ExclusionMaskUsed) != 0) maps.Add("location exclusion mask (no_spawns_mask.png: where no location is placed)");
        // the paint, terrain, spawn and vegetation maps have a legend (.txt); the moss map and the exclusion mask have none
        bool legends = (info.Extras & (BcExtras.PaintUsed | BcExtras.TerrainMapUsed | BcExtras.SpawnMapUsed | BcExtras.VegetationMapUsed)) != 0;
        if (maps.Count > 0)
            s.Add("Its " + string.Join(", ", maps) + (maps.Count == 1 ? " is" : " are") + " carried over" + (!legends ? "" : maps.Count == 1 ? " with its legend" : " with their legends") + ".");
        if ((info.Extras & BcExtras.BiomePrecisionUsed) != 0)
            s.Add($"Its biome precision ({info.BiomePrecision.ToString(System.Globalization.CultureInfo.InvariantCulture)}: the ground follows the painted biome borders inside each 64 m zone) is carried over.");
        if ((info.Extras & BcExtras.NoMapEdge) != 0) s.Add("Its 'no map edge' (Map Edge Drop-off = false: no ship push, no edge kill, the sea goes on) is carried over.");
        return string.Join(" ", s);
    }

    /// <summary>The line for an upgrade that carried the world's baked layer.</summary>
    public const string LayerCarriedResult =
        "The baked layer (placements.bcp) was copied into the profile: Better Bakes takes it as the applied layer when the world starts, and the pieces already standing in the save are kept, not placed twice. " +
        "Records that were baked in game with Better Continents are drawn and solid but cannot be unbaked or undone by Better Bakes yet (Better Continents' undo folder is not carried); " +
        "if you want them editable, run 'bc_bake unbake world confirm' in Better Continents before upgrading.";

    /// <summary>The line for an upgrade whose export held a baked layer that was not carried because Better Bakes is not installed.</summary>
    public const string LayerNotCarriedResult =
        "This world has a baked layer, but Better Bakes is not installed, so it was NOT carried: the export folder keeps placements.bcp. Install Better Bakes and copy it into the profile to carry it.";

    /// <summary>What the import carried besides the size and the terrain maps, from the record of the files it wrote (empty when it carried none).</summary>
    public static string CarriedFilesResult(BcUpgradeRecord rec)
    {
        var s = new List<string>();
        bool Has(string n) => rec.ImportedFiles.Contains(n, StringComparer.OrdinalIgnoreCase);
        if (Has("heightmap-fine.png")) s.Add("the fine heights (heightmap-fine.png)");
        if (Has("forestmap.png")) s.Add("the forest map (forestmap.png and the cfg's forest keys)");
        if (Has("heatmap.png")) s.Add("the heat map (heatmap.png)");
        if (Has("coldmap.png")) s.Add("the cold map (coldmap.png and its Coldmap Scale)");
        if (Has("lavamap.png")) s.Add("the lava (lavamap.png)");
        if (Has("paintmap.png")) s.Add("the ground paint (paintmap.png)");
        if (Has("mossmap.png")) s.Add("the Mistlands moss (mossmap.png)");
        if (Has("terrainmap.png")) s.Add("the terrain map (terrainmap.png" + (Has("terrainmap.txt") ? " and its legend" : "") + ")");
        if (Has("spawnmap.png")) s.Add("the spawn map (spawnmap.png" + (Has("spawnmap.txt") ? " and its legend" : "") + ")");
        if (Has("vegetationmap.png")) s.Add("the vegetation map (vegetationmap.png" + (Has("vegetationmap.txt") ? " and its legend" : "") + ")");
        if (Has("no_spawns_mask.png")) s.Add("the location exclusion mask (no_spawns_mask.png)");
        if (Has("biomemap_names.json")) s.Add("the Expand World Data biomes of the biome map (biomemap_names.json)");
        if (Has(BcWorldPlan.WorldgenRulesFile)) s.Add($"what Better Continents did with its hazards and lava ({BcWorldPlan.WorldgenRulesFile})");
        if (rec.SkipLocationsCarried) s.Add("'skip default locations' (better_locations_config.json)");
        return s.Count == 0 ? "" : " Also carried over: " + string.Join(", ", s) + ".";
    }

    /// <summary>One sentence: what happens to the alt biomes (for the banner and the size line).</summary>
    public const string AltBiomesShort =
        "Its alt biomes are carried over as a planted map, frozen as they are placed now.";

    /// <summary>
    /// The confirmation text for the alt biomes of an upgrade: exactly what is carried and what is not (ALTBIOMES-DESIGN section 6). Shown next to the upgrade button
    /// of a world that has alt biomes.
    /// </summary>
    public const string AltBiomesCarried =
        "Alt biomes are carried over as placed now: the upgrade exports the alt-biome map from Better Continents (altbiomemap.png and altbiomemap.txt) and the new world plants it " +
        "with Mode PlantedOnly (altbiomes.json), so the game adds no alt biome at random. Not carried over: " +
        "(1) Better Continents' random-placement rules (fixed seed, multipliers, overrides, thickness, mean height): the placement they produced is frozen as a planted map, and switching the " +
        "upgraded world to Mode Random re-rolls the random alt biomes with BetterWorlds' rules (zones already generated keep theirs); " +
        "(2) exact borders: a region border can move by up to one grid cell or export pixel, so slivers narrower than about a cell can vanish and an alt biome can stop a cell short of a coast; " +
        "(3) more than 254 different alt-biome combinations (the surplus regions are left unplanted); " +
        "(4) 'none' regions, point plants, wildcards and forced names, which become plain regions of exact names (equivalent in PlantedOnly); " +
        "(5) Expand World Data biomes, and alt-biome locations that are not yet placed (those already placed stay, they are in the save).";

    /// <summary>The line for an upgrade whose export held an alt-biome map: how many regions were carried and how many were left out.</summary>
    public static string AltBiomesResult(BcExportManifest m) =>
        m.AltBiomesWritten
            ? $"Alt biomes carried over: {m.AltRegions} region(s) in {m.AltClasses} colour(s) as a planted map (Mode PlantedOnly)" +
              (m.AltDropped > 0 ? $"; {m.AltDropped} region(s) past 254 combinations were left unplanted" : "") + "."
            : "This export holds no alt-biome map (the world has none yet, or this Better Continents does not write one): the game's own random alt biomes apply to the upgraded world.";

    public const string UpgradeHowItWorks =
        "The upgrade (1) asks Better Continents to export this world as maps (heightmap with its fine heights, biome map, lava, paint and moss maps and, when it has them, the alt-biome map, the forest map, the heat map, " +
        "the terrain, spawn and vegetation maps, the location exclusion mask and the baked layer; this takes a few minutes and needs the world loaded), " +
        "(2) copies them into this world's own BetterWorlds profile together with a world.json that keeps the world's size and sector layout, and (3) next time you start the world, copies the Better Continents settings file " +
        "into that profile folder (and checks the copy) before taking it away from the save, so the plugin treats the world as an ordinary one. Terrain is rebuilt from the exported maps: it follows the old terrain closely but not " +
        "to the metre, so buildings on steep ground can sit a little higher or lower. Make a copy of the save first. 'Revert upgrade' puts the settings file back and restores the profile files it replaced.";

    public const string PendingRestart =
        "Upgrade prepared. Quit to the main menu and start this world again to finish: the Better Continents settings file is moved aside at that moment.";
}

/// <summary>
/// When BC10's own view of a world (its static Settings) may be trusted. BC10 resets Settings in ZNet.SetServer and a client only fills them in its
/// join flow, before the server sends the vanilla PeerInfo, so on a remote client they are the connected server's world by the time
/// WorldGenerator.Initialize runs. At that moment WorldGenerator.instance / ZNet.World still name the menu or the previous world, so "is this the
/// running world" cannot be answered by comparing uids there; a remote client is trusted instead. Host / single player: ZNet.World (set in SetServer) must match.
/// </summary>
public static class LegacyPluginRules
{
    public static bool MayAskPlugin(bool pluginInstalled, bool isMenuWorld, bool remoteClient, long worldUid, long runningUid)
        => pluginInstalled && !isMenuWorld && (remoteClient || (runningUid != 0 && runningUid == worldUid));
}

#if !BW_LEGACY_OFFLINE

/// <summary>Status of a running upgrade, for the UI to poll.</summary>
public sealed class LegacyUpgradeStatus
{
    public bool Running;
    public bool Succeeded;
    public string Phase = "Idle";
    public float Percent;
    public string Message = "";
}

/// <summary>What the user chose for an upgrade.</summary>
public sealed class LegacyUpgradeOptions
{
    /// <summary>Export size in pixels: 2048, 4096, 8192 or 16384 (4096 default); see <see cref="BcGeometry.ExportSizes"/>.</summary>
    public int Size = 4096;
    /// <summary>The user has read <see cref="LegacyTexts.ExtrasWarning"/> and wants to go on anyway. Required when the world uses extras.</summary>
    public bool AcknowledgeExtras;
    /// <summary>Go on although the export had to clip heights above its range (those peaks come out flat). Without this the upgrade stops and says so.</summary>
    public bool AcceptClipping;
    /// <summary>Export the alt biomes as placed and import them as a planted map (altbiomes.json Mode PlantedOnly). Default on; off adds <c>noaltbiomes</c> to the export, and the upgraded world
    /// gets the game's own random alt biomes.</summary>
    public bool CarryAltBiomes = true;
}

/// <summary>
/// Detection, classification and upgrade of Better Continents v11 / v12 worlds. The Director calls <see cref="Classify"/>; the Utilities tab
/// drives <see cref="StartUpgrade"/> / <see cref="Revert"/> and shows <see cref="LegacyTexts"/>.
/// </summary>
public static class LegacyContinents
{
    public const string BcPluginGuid = "BetterContinents";

    public static readonly LegacyUpgradeStatus Status = new();

    // -------------------------------------------------------------------------------------------------- detection

    /// <summary>Is the Better Continents plugin loaded?</summary>
    public static bool PluginInstalled
    {
        get
        {
            try { return Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(BcPluginGuid); }
            catch { return false; }
        }
    }

    /// <summary>The storage roots a world may live in or may have been moved out of, most likely first.</summary>
    private static List<FileHelpers.FileSource> WorldSources(World world)
    {
        var sources = new List<FileHelpers.FileSource> { world.m_fileSource, FileHelpers.FileSource.Legacy, FileHelpers.FileSource.Local };
        try { if (FileHelpers.CloudStorageSupportedAndEnabled) sources.Add(FileHelpers.FileSource.Cloud); } catch { /* no cloud */ }
        return sources.Distinct().ToList();
    }

    /// <summary>Does this sidecar live in Steam Cloud storage? (BetterWorlds does not move cloud files: Steam would put them back.)</summary>
    public static bool IsCloudSidecar(string path)
    {
        try
        {
            if (!FileHelpers.CloudStorageSupportedAndEnabled) return false;
            string root = SaveSystem.GetWorldsSaveRootPath(FileHelpers.FileSource.Cloud);
            if (string.IsNullOrEmpty(root)) return false;
            string r = Path.GetFullPath(root).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// The sidecar files BC10 would look at for this world (ZNetPatch.ResolveWorldSettingsPath): in the world's folder, beside the world
    /// (the flat layouts of older versions), under every storage root the world may have been moved out of. Only files that exist are returned.
    /// </summary>
    public static List<string> FindSidecars(World world)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string name = !string.IsNullOrEmpty(world.m_worldName) ? world.m_worldName : world.m_name;
        if (string.IsNullOrEmpty(name)) return found;

        foreach (var source in WorldSources(world))
        {
            string root;
            try { root = SaveSystem.GetWorldsSaveRootPath(source); }
            catch { continue; }
            if (string.IsNullOrEmpty(root)) continue;
            string inFolder = root + "/" + name + "/BetterContinents";
            string flat = Path.ChangeExtension(root + "/" + name + ".fwl", ".BetterContinents");
            string legacyFlat = Path.ChangeExtension(flat, ".fwl.BetterContinents");
            string legacyInFolder = Path.ChangeExtension(inFolder, ".fwl.BetterContinents");
            foreach (string c in new[] { inFolder, flat, legacyFlat, legacyInFolder })
            {
                try
                {
                    string full = Path.GetFullPath(c);
                    if (File.Exists(full) && seen.Add(full)) found.Add(full);
                }
                catch { /* bad path */ }
            }
        }
        return found;
    }

    // ---- the filesystem part of a classification, cached: the Utilities panel asks about once a second, and every ask used to re-scan the world
    // folders of every storage root and re-read the sidecar headers. The cache is keyed by the world, the folders' mtimes and the stamps of the files it
    // read, and expires after a few seconds. The plugin query below is NOT cached (a join fills BC10's settings a moment after the world is named).

    private sealed class FsSnapshot
    {
        public long Uid;
        public string Key = "";
        public float Until;
        public string? ProfileDir;
        public BcUpgradeRecord? Rec;
        public List<string> Sidecars = new();
        public List<BcSidecarInfo> Scans = new();
    }

    private static FsSnapshot? fsCache;
    private const float FsTtlSeconds = 5f;

    /// <summary>Forget what was read from disk (after this class changed a file).</summary>
    public static void InvalidateCaches() { fsCache = null; }

    private static void StampPath(StringBuilder sb, string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) { sb.Append("|-"); return; }
            if (File.Exists(path)) { var fi = new FileInfo(path); sb.Append('|').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks); }
            else if (Directory.Exists(path)) sb.Append('|').Append(Directory.GetLastWriteTimeUtc(path).Ticks);
            else sb.Append("|-");
        }
        catch { sb.Append("|?"); }
    }

    private static string FolderKey(World world)
    {
        var sb = new StringBuilder();
        string name = !string.IsNullOrEmpty(world.m_worldName) ? world.m_worldName : world.m_name;
        foreach (var source in WorldSources(world))
        {
            string root;
            try { root = SaveSystem.GetWorldsSaveRootPath(source); } catch { continue; }
            if (string.IsNullOrEmpty(root)) continue;
            StampPath(sb, root);
            StampPath(sb, root + "/" + name);
        }
        StampPath(sb, Path.Combine(WorldConfigStore.GlobalDir, "worlds"));
        return sb.ToString();
    }

    private static string FileKey(FsSnapshot s)
    {
        var sb = new StringBuilder();
        if (s.ProfileDir != null) { StampPath(sb, s.ProfileDir); StampPath(sb, Path.Combine(s.ProfileDir, BcUpgradeFiles.RecordFileName)); }
        foreach (string p in s.Sidecars) StampPath(sb, p);
        return sb.ToString();
    }

    private static FsSnapshot GetFs(World world)
    {
        float now = Time.realtimeSinceStartup;
        string folders = FolderKey(world);
        FsSnapshot? c = fsCache;
        if (c != null && c.Uid == world.m_uid && now < c.Until && c.Key == folders + FileKey(c)) return c;

        var s = new FsSnapshot { Uid = world.m_uid };
        s.ProfileDir = FindProfileDir(world);
        if (s.ProfileDir != null) s.Rec = BcUpgradeFiles.ReadRecord(s.ProfileDir);
        s.Sidecars = FindSidecars(world);
        foreach (string p in s.Sidecars) s.Scans.Add(BcSidecar.Scan(p));
        s.Key = folders + FileKey(s);
        s.Until = now + FsTtlSeconds;
        fsCache = s;
        return s;
    }

    /// <summary>
    /// Classifies a world. Reads only the sidecar's header (streamed, so a 100 MB file is fine), the BC10 plugin's presence, and the upgrade record.
    /// A remote client has no sidecar: if BC10 is running it is asked directly (it received the world's settings from the server).
    /// </summary>
    public static LegacyInfo Classify(World? world)
    {
        var info = new LegacyInfo { PluginInstalled = PluginInstalled };
        if (world == null || world.m_menu) return info;

        try
        {
            FsSnapshot fs = GetFs(world);
            BcUpgradeRecord? rec = fs.Rec;
            info.SidecarPaths = fs.Sidecars.ToList();
            info.UpgradePending = BcUpgradeFiles.IsPending(rec) || BcUpgradeFiles.IsInterrupted(rec);
            if (BcUpgradeFiles.IsInterrupted(rec))
                info.Note = "A previous upgrade or revert was interrupted. Press Revert upgrade to finish cleaning up.";

            if (rec != null && (rec.State == "Applied" || rec.State == "Applying") && fs.Sidecars.Count == 0)
            {
                info.UpgradePending = false;
                info.UpgradedToV13 = true;
                return info;
            }

            BcSidecarInfo? best = null;
            for (int i = 0; i < fs.Sidecars.Count; i++)
            {
                BcSidecarInfo s = fs.Scans[i];
                info.SidecarBytes += s.PackageBytes;
                if (!s.Valid || s.Disabled) { if (!s.Valid && info.Note.Length == 0) info.Note = $"{Path.GetFileName(fs.Sidecars[i])}: {s.Note}"; continue; }
                if (best == null || s.Version > best.Version) best = s;
            }

            if (best != null)
            {
                info.Version = best.Version;
                info.Extras = best.Extras;
                info.WorldSize = best.WorldSize;
                info.EdgeSize = best.EdgeSize;
                info.ColdmapScale = best.ColdmapScale;
                info.BiomePrecision = best.BiomePrecision;
                info.Source = "sidecar";
                if (best.Note.Length > 0) info.Note = best.Note;
                info.Kind = info.PluginInstalled ? LegacyKind.LegacyBC : LegacyKind.LegacyBCMissingPlugin;
                return info;
            }

            // No sidecar here (a client, or a world whose file lives elsewhere): ask the running plugin. On a remote client this also works at config-load
            // time (the WorldGenerator.Initialize prefix) for the world that is ABOUT to run: BC10 has the server's settings by then (see LegacyPluginRules).
            if (LegacyPluginRules.MayAskPlugin(info.PluginInstalled, false, IsRemoteClient(), world.m_uid, RunningUid()) && TryReadFromPlugin(out int version, out BcExtras extras, out float pluginWorld, out float pluginEdge, out float pluginCold, out int pluginPrecision))
            {
                info.Kind = LegacyKind.LegacyBC;
                info.Version = version;
                info.Extras = extras;
                info.WorldSize = pluginWorld;
                info.EdgeSize = pluginEdge;
                info.ColdmapScale = pluginCold;
                info.BiomePrecision = pluginPrecision;
                info.Source = "plugin";
                if (IsRemoteClient()) lastRemoteWorld = (ZNet.instance, world);
                return info;
            }

            if (IsRemoteClient()) lastRemoteWorld = (ZNet.instance, world);
            return info;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[LegacyContinents] Could not classify '{world.m_name}': {ex.Message}");
            return info;
        }
    }

    private static (ZNet? znet, World world)? lastRemoteWorld;

    private static bool IsRemoteClient()
    {
        try { return ZNet.instance != null && !ZNet.instance.IsServer(); }
        catch { return false; }
    }

    private static long RunningUid()
    {
        try { return (ZNet.World ?? WorldGenerator.instance?.m_world)?.m_uid ?? 0; }
        catch { return 0; }
    }

    /// <summary>
    /// Classification of the world that is running. For LATER use (UI, commands, runtime patches). At config-load time (the WorldGenerator.Initialize
    /// prefix, <c>OnWorldConfigLoaded</c>) WorldGenerator.instance still holds the menu or the previous world, so call <see cref="Classify"/> with the
    /// world argument there. On a remote client this returns the last world passed to Classify on this connection when there is one. Null-safe.
    /// </summary>
    public static LegacyInfo ClassifyCurrent()
    {
        World? w = null;
        try
        {
            if (IsRemoteClient())
            {
                // the world the server told this connection about, once something classified it (WorldGenerator.instance may still be the previous one)
                if (lastRemoteWorld is { } r && ReferenceEquals(r.znet, ZNet.instance)) w = r.world;
            }
            else
            {
                w = ZNet.World;     // set in ZNet.SetServer, ahead of WorldGenerator.Initialize, on a host / single player / dedicated server
            }
            w ??= WorldGenerator.instance?.m_world;
        }
        catch { /* not in a world */ }
        w ??= ZNet.World;
        return Classify(w);
    }

    /// <summary>True when the running world is a Better Continents world that BetterWorlds must stay out of (BC10 shapes its terrain). Same timing note as <see cref="ClassifyCurrent"/>.</summary>
    public static bool IsLegacyActive => ClassifyCurrent().Kind == LegacyKind.LegacyBC;

    /// <summary>Reads the loaded BC10's own view of the current world (EnabledForThisWorld, Version, extras) by reflection.</summary>
    private static bool TryReadFromPlugin(out int version, out BcExtras extras, out float worldSize, out float edgeSize, out float coldmapScale, out int biomePrecision)
    {
        biomePrecision = 0;
        version = 0;
        extras = BcExtras.None;
        worldSize = BcGeometry.VanillaRadius;
        edgeSize = BcGeometry.VanillaEdge;
        coldmapScale = 10f;
        try
        {
            object? settings = GetSettingsObject();
            if (settings == null) return false;
            if (!ReadBool(settings, "EnabledForThisWorld")) return false;
            version = ReadInt(settings, "Version");
            if (ReadMember(settings, "WorldSize") is float ws && !float.IsNaN(ws)) worldSize = ws;
            if (ReadMember(settings, "EdgeSize") is float es && !float.IsNaN(es)) edgeSize = es;
            if (ReadBool(settings, "WideSectors")) extras |= BcExtras.WideSectors;
            if (ReadBool(settings, "GameTerrain")) extras |= BcExtras.GameTerrain;
            if (ReadBool(settings, "HasLayer")) extras |= BcExtras.BakedLayer;
            if (ReadBool(settings, "CompactMaps")) extras |= BcExtras.CompactMaps;
            if (ReadMember(settings, "AltBiomes") != null || ReadMember(settings, "AltBiomeMapData") != null) extras |= BcExtras.AltBiomes;
            if (ReadBool(settings, "SkipDefaultLocations")) extras |= BcExtras.SkipDefaultLocations;
            if (ReadBool(settings, "ForestFactorOverrideAllTrees") || ReadMember(settings, "ForestMap") != null
                || (ReadMember(settings, "ForestScale") is float fs && !float.IsNaN(fs) && fs != 1f) || (ReadMember(settings, "ForestAmountOffset") is float fo && !float.IsNaN(fo) && fo != 0f)) extras |= BcExtras.ForestUsed;
            if (ReadMember(settings, "HeatMap") != null) extras |= BcExtras.HeatUsed;
            if (ReadMember(settings, "ColdMap") != null) extras |= BcExtras.ColdUsed;
            if (ReadMember(settings, "LavaMap") != null) extras |= BcExtras.LavaUsed;
            if (ReadMember(settings, "BiomeMap") != null) extras |= BcExtras.BiomeMapUsed;
            if (ReadMember(settings, "PaintMap") != null) extras |= BcExtras.PaintUsed;
            if (ReadMember(settings, "MossMap") != null) extras |= BcExtras.MossUsed;
            if (ReadMember(settings, "TerrainMap") != null) extras |= BcExtras.TerrainMapUsed;
            if (ReadMember(settings, "ColdMapScale") is float cs && !float.IsNaN(cs)) coldmapScale = cs;
            if (ReadBool(settings, "DisableMapEdgeDropoff")) extras |= BcExtras.NoMapEdge;
            if (ReadMember(settings, "SpawnMap") != null) extras |= BcExtras.SpawnMapUsed;
            if (ReadMember(settings, "VegetationMap") != null) extras |= BcExtras.VegetationMapUsed;
            if (ReadMember(settings, "LocationExclusionMap") != null) extras |= BcExtras.ExclusionMaskUsed;
            biomePrecision = ReadInt(settings, "BiomePrecision");
            if (biomePrecision > 0) extras |= BcExtras.BiomePrecisionUsed;
            return true;
        }
        catch { return false; }
    }

    private static Assembly? BcAssembly()
    {
        if (!Chainloader.PluginInfos.TryGetValue(BcPluginGuid, out var pi)) return null;
        return pi.Instance?.GetType().Assembly;
    }

    private static object? GetSettingsObject()
    {
        Type? bc = BcAssembly()?.GetType("BetterContinents.BetterContinents");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        return bc?.GetField("Settings", all)?.GetValue(null) ?? bc?.GetProperty("Settings", all)?.GetValue(null);
    }

    private static object? ReadMember(object o, string name)
    {
        const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        Type t = o.GetType();
        return t.GetField(name, f)?.GetValue(o) ?? t.GetProperty(name, f)?.GetValue(o);
    }

    private static bool ReadBool(object o, string name) => ReadMember(o, name) is bool b && b;
    private static int ReadInt(object o, string name) => ReadMember(o, name) is int i ? i : 0;

    /// <summary>Finds the world's BetterWorlds profile folder by its uid (does not depend on the Director having resolved it yet).</summary>
    public static string? FindProfileDir(World world)
    {
        try
        {
            string worlds = Path.Combine(WorldConfigStore.GlobalDir, "worlds");
            if (!Directory.Exists(worlds)) return null;
            string? best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string d in Directory.GetDirectories(worlds))
            {
                string marker = Path.Combine(d, BcUpgradeFiles.MarkerFileName);
                string rec = Path.Combine(d, BcUpgradeFiles.RecordFileName);
                long uid = 0;
                try
                {
                    if (File.Exists(rec)) uid = BcUpgradeFiles.ReadRecord(d)?.WorldUid ?? 0;
                    if (uid == 0 && File.Exists(marker)) uid = JObject.Parse(File.ReadAllText(marker)).Value<long?>("Uid") ?? 0;
                }
                catch { continue; }
                if (uid != world.m_uid || uid == 0) continue;
                DateTime t = File.Exists(marker) ? File.GetLastWriteTimeUtc(marker) : Directory.GetLastWriteTimeUtc(d);
                if (best == null || t > bestTime) { best = d; bestTime = t; }
            }
            return best;
        }
        catch { return null; }
    }

    // -------------------------------------------------------------------------------------------------- upgrade

    private static string SafeDirName(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
        return sb.Length == 0 ? "world" : sb.ToString();
    }

    /// <summary>Checks everything an upgrade needs. Returns true and "" when it can start.</summary>
    public static bool CanUpgrade(out string reason, out LegacyInfo info)
    {
        info = ClassifyCurrent();
        reason = "";
        if (Status.Running) { reason = "an upgrade is already running"; return false; }
        if (info.Kind == LegacyKind.None) { reason = info.UpgradedToV13 ? "this world is already on a BetterWorlds v13 profile" : "this is not a Better Continents world"; return false; }
        if (info.Kind == LegacyKind.LegacyBCMissingPlugin || !PluginInstalled) { reason = "the Better Continents plugin must be installed and loaded: it makes the export"; return false; }
        if (!WorldConfigStore.InWorld || WorldConfigStore.ActiveWorldDir == null) { reason = "load the world first (the export samples the running world)"; return false; }
        if (WorldConfigStore.IsRemoteClient) { reason = "only the host (or a single-player game) can upgrade a world"; return false; }
        if (!StudioAuthority.CanEditConfig) { reason = "host / admin only"; return false; }
        try
        {
            World? w = ZNet.World ?? WorldGenerator.instance?.m_world;
            if (w != null)
            {
                FsSnapshot fs = GetFs(w);
                if (BcUpgradeFiles.IsInterrupted(fs.Rec)) { reason = "a previous upgrade or revert was interrupted; press Revert upgrade to clean it up first"; return false; }
                if (fs.Sidecars.Any(IsCloudSidecar)) { reason = "this world's Better Continents settings are in Steam Cloud storage, which BetterWorlds cannot move safely (move the world to local storage first)"; return false; }
            }
        }
        catch { /* the checks above are advisory; the apply step checks again */ }
        if (info.UpgradePending) { reason = "an upgrade is already prepared; quit to the menu and start the world again to finish it"; return false; }
        if (!BcGeometry.InRange(info.WorldSize, info.EdgeSize))
        {
            reason = $"this world's size (radius {info.WorldSize:0.###} m, edge {info.EdgeSize:0.###} m) is outside what a BetterWorlds world can have ({BcGeometry.RangeText})";
            return false;
        }
        if (!ExportCanStart(out string why)) { reason = "Better Continents cannot export now: " + why; return false; }
        return true;
    }

    /// <summary>Starts the upgrade on the Director's coroutine host. The UI polls <see cref="Status"/>.</summary>
    public static bool StartUpgrade(LegacyUpgradeOptions options)
    {
        if (!StudioAuthority.RequireEdit("Upgrade this world to v13")) return false;
        if (!CanUpgrade(out string reason, out LegacyInfo info))
        {
            Fail(reason);
            return false;
        }
        if (info.HasExtras && !options.AcknowledgeExtras)
        {
            Fail("This world uses features a v13 profile cannot reproduce: " + LegacyTexts.ExtrasWarning(info) + " Confirm the warning to upgrade anyway.");
            return false;
        }
        string? sizeProblem = ExportSizeProblem(BcGeometry.ExportSize(options.Size));
        if (sizeProblem != null) { Fail(sizeProblem); return false; }
        BetterWorldsDirector? host = BetterWorldsDirector.Instance;
        if (host == null) { Fail("the Director is not running"); return false; }
        host.StartCoroutine(Guarded(UpgradeRoutine(options, info)));
        return true;
    }

    /// <summary>
    /// Why a map <paramref name="size"/> px across could not be read afterwards on this machine's [Maps] settings (null when it can): the export is slow, so the upgrade says so before it starts,
    /// not after. The Maps core refuses a picture over Max Map Size, and a picture over 8192 px with Compact Maps Off.
    /// </summary>
    internal static string? ExportSizeProblem(int size)
    {
        if (size > Maps.MapsSettings.MaxMapSize)
            return $"A {size} px map is bigger than [Maps] Max Map Size ({Maps.MapsSettings.MaxMapSize}) lets this machine read. Raise Max Map Size, or choose a smaller export.";
        Maps.MapsSettings.UseTiles(size, out string? refusal);
        return refusal == null ? null : $"A {size} px map could not be read with these [Maps] settings: {refusal}.";
    }

    private static void Fail(string message)
    {
        Status.Running = false;
        Status.Succeeded = false;
        Status.Phase = "Failed";
        Status.Message = message;
        BetterWorldsDirector.Log?.LogWarning("[LegacyContinents] " + message);
    }

    /// <summary>Runs a coroutine so that an exception in it ends the upgrade with a message instead of leaving the status "Running" for the rest of the session.</summary>
    private static IEnumerator Guarded(IEnumerator inner)
    {
        while (true)
        {
            object? current;
            try
            {
                if (!inner.MoveNext()) yield break;
                current = inner.Current;
            }
            catch (Exception ex)
            {
                Fail("The upgrade failed: " + ex.Message);
                yield break;
            }
            yield return current;
        }
    }

    // How long the export may take in all, and how long Better Continents may take to report that it started.
    private const float ExportTimeoutSeconds = 45f * 60f;
    private const float ExportStartGraceSeconds = 20f;

    /// <summary>
    /// The Heightmap Amount the export is encoded for. BC10's default of 1 spans only -30 m to 170 m and clips every higher peak, so the upgrade names its own:
    /// at least 4 (-30 m to 770 m, steps of about 1 cm), more if the world's own setting is higher, never more than BC10 allows.
    /// </summary>
    private static float ChooseHeightmapAmount()
    {
        float amount = 4f, max = 81f;
        try { if (ExportType()?.GetField("MaxHeightmapAmount", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is float m && m > 0f) max = m; } catch { }
        try
        {
            object? settings = GetSettingsObject();
            if (settings != null && ReadMember(settings, "HeightmapAmount") is float w && w > amount && !float.IsNaN(w) && !float.IsInfinity(w)) amount = w;
        }
        catch { }
        return Mathf.Clamp(amount, 4f, max);
    }

    private static long CurrentWorldUid()
    {
        try { return (ZNet.World ?? WorldGenerator.instance?.m_world)?.m_uid ?? 0; } catch { return 0; }
    }

    private static string FullOrEmpty(string? p) { try { return string.IsNullOrEmpty(p) ? "" : Path.GetFullPath(p!).TrimEnd('/', '\\'); } catch { return ""; } }

    private static string ExportsRoot => Path.Combine(WorldConfigStore.GlobalDir, "legacy_bc_exports");

    /// <summary>Fails the upgrade and removes the export folder it was making (failed exports are not kept).</summary>
    private static void FailAndClean(string message, string exportDir)
    {
        try { BcExportFiles.Delete(ExportsRoot, exportDir); } catch { }
        Fail(message);
    }

    private static IEnumerator UpgradeRoutine(LegacyUpgradeOptions options, LegacyInfo info)
    {
        Status.Running = true;
        Status.Succeeded = false;
        Status.Percent = 0f;
        Status.Phase = "Starting the export";
        Status.Message = "Asking Better Continents to export this world...";

        World? world = WorldGenerator.instance?.m_world ?? ZNet.World;
        string? profileDir = WorldConfigStore.ActiveWorldDir;
        if (world == null || profileDir == null) { Fail("no world is loaded"); yield break; }
        long uid = world.m_uid;

        if (!CheckExportApi(out string apiProblem)) { Fail(apiProblem); yield break; }

        int size = BcGeometry.ExportSize(options.Size);
        string worldFolder = SafeDirName(world.m_name);
        BcExportFiles.PurgeUnfinished(ExportsRoot, worldFolder, null);       // leftovers of exports that failed or were cut short earlier
        string exportDir = Path.Combine(ExportsRoot, worldFolder, "export-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        float amount = ChooseHeightmapAmount();
        bool layerOnlyWorld = info.IsLayerOnly;
        // edge=off: the heights as the world has them, its edge drop-off included (the upgraded world does not apply the terrain keys, so it would never drop the edge ring again)
        string text = BcGeometry.ExportOptionsText(size, amount, options.CarryAltBiomes, info.Extras, layerOnlyWorld, edgeOff: true);

        if (!TryStartExport(text, exportDir, out string startError))
        {
            Fail("The export did not start: " + startError);
            yield break;
        }

        // Wait for BC10's export (it samples on worker threads and reports progress). It must be SEEN running; it ends the world's turn if the
        // world changes or the time runs out.
        float started = Time.realtimeSinceStartup;
        bool seen = false;
        while (true)
        {
            bool running = ExportIsRunning();
            if (running || string.Equals(FullOrEmpty(ExportRunningDir()), FullOrEmpty(exportDir), StringComparison.OrdinalIgnoreCase) && FullOrEmpty(exportDir).Length > 0) seen = true;
            float elapsed = Time.realtimeSinceStartup - started;
            if (!running && (seen || elapsed > ExportStartGraceSeconds)) break;
            if (elapsed > ExportTimeoutSeconds)
            {
                ExportCancel();
                FailAndClean("The export took longer than " + (int)(ExportTimeoutSeconds / 60f) + " minutes and was cancelled.", exportDir);
                yield break;
            }
            if (CurrentWorldUid() != uid)
            {
                ExportCancel();
                FailAndClean("The world was left while its export was running; the export was cancelled and nothing was changed.", exportDir);
                yield break;
            }
            Status.Phase = "Exporting: " + ExportPhase();
            Status.Percent = Mathf.Clamp(ExportOverall() * 0.8f, 0f, 80f);
            Status.Message = $"Better Continents is sampling the world ({Status.Phase}, {ExportOverall():0}%). Keep playing; do not quit.";
            yield return new WaitForSecondsRealtime(0.5f);
        }

        if (!BcExportGuard.Verify(exportDir, ExportLastDir(), ExportPhase(), ExportLastError(), seen, uid, CurrentWorldUid(), out string why))
        {
            FailAndClean("The export did not finish: " + why, exportDir);
            yield break;
        }

        BcExportManifest manifest = BcExportManifest.Read(exportDir);
        if (manifest.Found && manifest.ClippedHigh > 0 && !options.AcceptClipping)
        {
            FailAndClean($"The export had to cut off {manifest.ClippedHigh} pixel(s) of ground higher than its range (amount {amount:0.###}); those peaks would come out flat in the v13 profile. " +
                         "Nothing was changed. To upgrade anyway, confirm with 'bw_bcupgrade start " + size + " clipok'.", exportDir);
            yield break;
        }
        string clipNote = manifest.Found && manifest.ClippedHigh > 0 ? $" ({manifest.ClippedHigh} pixel(s) of the highest ground were cut off, as you confirmed)" : "";

        // The world's size and layout: its own World Size / Edge Size (the maps span them for a world made since Better Continents 0.10); older worlds follow their maps.
        BcWorldPlan worldPlan = BcWorldPlan.Make(info.Version, info.Extras, info.WorldSize, info.EdgeSize, manifest);
        if (worldPlan.Problem.Length > 0)
        {
            FailAndClean("The upgrade stopped: " + worldPlan.Problem + " Nothing was changed.", exportDir);
            yield break;
        }
        worldPlan.EdgeFromWorld = !worldPlan.LayerOnly;
        worldPlan.BiomePrecision = (info.Extras & BcExtras.BiomePrecisionUsed) != 0 && worldPlan.ShapedByBc ? info.BiomePrecision : 0;
        // the biome legend's Expand World Data names and colours (biomemap.txt), converted by the Director's importer
        BcUpgradeFiles.ConvertBiomeLegend = BcBiomeMapImport.ForUpgrade;
        // the baked layer: carried when Better Bakes is installed and the export wrote placements.bcp (it writes one for a world that has a layer)
        bool exportHasLayer = File.Exists(Path.Combine(exportDir, "placements.bcp"));
        worldPlan.CarryLayer = BcCarry.BakesInstalled() && exportHasLayer;
        string layerNote = worldPlan.CarryLayer ? LegacyTexts.LayerCarriedResult
            : exportHasLayer ? LegacyTexts.LayerNotCarriedResult
            : (info.Extras & BcExtras.BakedLayer) != 0 ? "This world has a baked layer but the export wrote none (placements.bcp is missing from the export folder), so no layer was carried." : "";
        if (layerNote.Length > 0) BetterWorldsDirector.Log?.LogInfo("[LegacyContinents] " + layerNote);
        if (worldPlan.LayerOnly && !worldPlan.CarryLayer)
        {
            FailAndClean("This world is the game's own terrain plus a baked layer, but the export holds no layer (placements.bcp), so there is nothing to carry. Nothing was changed.", exportDir);
            yield break;
        }
        // alt biomes: carried only when the export really wrote the map (an older Better Continents may not; a world without any has none to write)
        worldPlan.CarryAlt = options.CarryAltBiomes && File.Exists(Path.Combine(exportDir, "altbiomemap.png"));
        string altNote = options.CarryAltBiomes ? LegacyTexts.AltBiomesResult(manifest) : "Alt biomes were not exported (as chosen): the game's own random alt biomes apply to the upgraded world.";
        BetterWorldsDirector.Log?.LogInfo("[LegacyContinents] " + altNote);
        foreach (string note in worldPlan.Notes) BetterWorldsDirector.Log?.LogWarning("[LegacyContinents] " + note);
        if (worldPlan.TotalRadius > 65000f)
            BetterWorldsDirector.Log?.LogWarning($"[LegacyContinents] This world is {worldPlan.TotalRadius * 2f:0} m across: float precision is about 8 mm at 100 km (not yet tested in game).");

        Status.Phase = "Importing";
        Status.Percent = 85f;
        Status.Message = "Copying the exported maps into this world's BetterWorlds profile...";
        yield return null;

        var rec = new BcUpgradeRecord
        {
            WorldName = world.m_name,
            WorldUid = uid,
            FromVersion = info.Version,
            Extras = info.Extras.ToString(),
            ExportFolder = exportDir
        };
        foreach (string s in info.SidecarPaths) rec.Sidecars.Add(new BcSidecarEntry { Original = s, Size = SafeLength(s) });

        try
        {
            // Plain file copies, NOT WorldConfigStore.Write*: this world is frozen (and BC10 is shaping the running terrain), so the modules ignore the
            // change events; the new profile takes effect the next time the world starts. The import is all-or-nothing (see BcUpgradeFiles).
            List<string> written = BcUpgradeFiles.ImportExportFolder(exportDir, profileDir, rec, null, worldPlan);
            BcUpgradeFiles.MarkPending(profileDir, rec);
            InvalidateCaches();
            BetterWorldsDirector.Log?.LogInfo($"[LegacyContinents] Imported {string.Join(", ", written)} into '{profileDir}'. Upgrade pending a restart of the world.");
            foreach (string note in rec.BiomeLegendNotes) BetterWorldsDirector.Log?.LogInfo("[LegacyContinents] biomemap.txt: " + note);
        }
        catch (Exception ex)
        {
            string undo = "";
            if (rec.State == "Pending" || BcUpgradeFiles.IsInterrupted(rec))
            {
                try { BcUpgradeFiles.Revert(profileDir, rec, out undo); } catch (Exception rex) { undo = rex.Message; }
            }
            InvalidateCaches();
            Fail("Importing the export failed: " + ex.Message + (undo.Length > 0 ? " " + undo : " Your profile was left as it was."));
            yield break;
        }

        Status.Phase = "Done";
        Status.Percent = 100f;
        Status.Succeeded = true;
        Status.Message = LegacyTexts.PendingRestart + clipNote + $" The world keeps its size (radius {worldPlan.WorldRadius:0.###} m + edge {worldPlan.EdgeSize:0.###} m, {worldPlan.Layout} layout, {worldPlan.Sectors} sectors). " + altNote +
                         (layerNote.Length > 0 ? " " + layerNote : "") + LegacyTexts.CarriedFilesResult(rec) +
                         (worldPlan.Notes.Count > 0 ? " " + string.Join(" ", worldPlan.Notes) : "") +
                         " The export copy stays in '" + exportDir + "'; 'bw_bcupgrade cleanup' deletes it.";
        Status.Running = false;
        try { if (Player.m_localPlayer != null) Player.m_localPlayer.Message(MessageHud.MessageType.Center, "Upgrade prepared: restart the world to finish"); } catch { }
    }

    private static long SafeLength(string p) { try { return new FileInfo(p).Length; } catch { return 0; } }

    /// <summary>Deletes the kept export folders of the running world (offered after a successful upgrade; they are only copies). Returns the message to show.</summary>
    public static string CleanupExports()
    {
        try
        {
            World? world = WorldGenerator.instance?.m_world ?? ZNet.World;
            if (world == null || world.m_menu) return "no world is loaded";
            if (Status.Running) return "an upgrade is running; try again when it is done";
            var (folders, bytes) = BcExportFiles.DeleteAll(ExportsRoot, SafeDirName(world.m_name));
            return folders == 0 ? "no kept export folders for this world" : $"deleted {folders} export folder(s), {bytes / (1024 * 1024)} MB";
        }
        catch (Exception ex) { return "could not clean up: " + ex.Message; }
    }

    /// <summary>
    /// Reverts a prepared, applied or interrupted upgrade of the running world (host only): the sidecar is put back from its verified copy, the imported
    /// profile files are moved aside and the ones they replaced are put back. The world returns to Better Continents the next time it starts. Returns the
    /// message to show; false (and the reason) while anything is left undone.
    /// </summary>
    public static bool Revert(out string message)
    {
        message = "";
        if (!StudioAuthority.RequireEdit("Revert the v13 upgrade")) { message = "host / admin only"; return false; }
        if (WorldConfigStore.IsRemoteClient) { message = "only the host (or a single-player game) can revert an upgrade: the world's files are on that machine"; return false; }
        World? world = WorldGenerator.instance?.m_world ?? ZNet.World;
        if (world == null || world.m_menu) { message = "no world is loaded"; return false; }
        string? dir = FindProfileDir(world);
        BcUpgradeRecord? rec = dir != null ? BcUpgradeFiles.ReadRecord(dir) : null;
        if (dir == null || rec == null || rec.State == "Reverted" || rec.State == "Failed") { message = "this world has no upgrade to revert"; return false; }
        bool ok = BcUpgradeFiles.Revert(dir, rec, out message);
        BetterWorldsDirector.Log?.LogInfo("[LegacyContinents] " + message);
        InvalidateCaches();
        return ok;
    }

    // -------------------------------------------------------------------------------------------------- Better Continents' exporter (reflection)

    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static Type? ExportType() => BcAssembly()?.GetType("BetterContinents.WorldExport");
    private static Type? ExportCommandsType() => BcAssembly()?.GetType("BetterContinents.WorldExportCommands");

    private static string BcVersionText()
    {
        try { return Chainloader.PluginInfos[BcPluginGuid].Metadata.Version.ToString(); } catch { return "(unknown version)"; }
    }

    /// <summary>
    /// Checks every member of Better Continents' exporter that this class uses, by name, parameters and type, before anything is started. A build that
    /// changed any of them is refused with a clear message; a missing property would otherwise read as "not running" and end the wait at once.
    /// </summary>
    private static bool CheckExportApi(out string problem)
    {
        problem = "";
        string ver = BcVersionText();
        string No(string what) => "Better Continents " + ver + " is not supported by this upgrade (" + what + "). Update Better Continents and BetterWorlds together, or keep this world on Better Continents.";
        try
        {
            Type? export = ExportType(), cmds = ExportCommandsType();
            if (export == null || cmds == null) { problem = No("its world exporter was not found"); return false; }

            MethodInfo? can = export.GetMethod("CanExport", Static);
            ParameterInfo[]? cp = can?.GetParameters();
            if (can == null || can.ReturnType != typeof(bool) || cp!.Length != 1 || cp[0].ParameterType != typeof(string).MakeByRefType()) { problem = No("WorldExport.CanExport(out string) differs"); return false; }

            MethodInfo[] starts = export.GetMethods(Static).Where(m => m.Name == "Start").ToArray();
            if (starts.Length != 1) { problem = No("WorldExport.Start has " + starts.Length + " overloads"); return false; }
            ParameterInfo[] sp = starts[0].GetParameters();
            Type? optionsType = export.GetNestedType("Options", BindingFlags.Public | BindingFlags.NonPublic);
            if (starts[0].ReturnType != typeof(bool) || sp.Length != 2 || optionsType == null || sp[0].ParameterType != optionsType || sp[1].ParameterType != typeof(string))
            { problem = No("WorldExport.Start(Options, string) differs"); return false; }

            MethodInfo[] parses = cmds.GetMethods(Static).Where(m => m.Name == "TryParse").ToArray();
            ParameterInfo[]? pp = parses.Length == 1 ? parses[0].GetParameters() : null;
            if (pp == null || parses[0].ReturnType != typeof(bool) || pp.Length != 3 || pp[0].ParameterType != typeof(string)
                || pp[1].ParameterType != optionsType.MakeByRefType() || pp[2].ParameterType != typeof(string).MakeByRefType())
            { problem = No("WorldExportCommands.TryParse(string, out Options, out string) differs"); return false; }

            foreach (var (name, type) in new[] { ("IsRunning", typeof(bool)), ("Phase", typeof(string)), ("Overall", typeof(float)), ("LastError", typeof(string)), ("LastExportDir", typeof(string)), ("RunningDir", typeof(string)) })
            {
                PropertyInfo? p = export.GetProperty(name, Static);
                if (p == null || p.PropertyType != type || p.GetGetMethod(true) == null) { problem = No("WorldExport." + name + " is missing or has another type"); return false; }
            }
            return true;
        }
        catch (Exception ex) { problem = No(ex.Message); return false; }
    }

    private static bool ExportCanStart(out string reason)
    {
        if (!CheckExportApi(out reason)) return false;
        try
        {
            MethodInfo m = ExportType()!.GetMethod("CanExport", Static)!;
            var args = new object?[] { null };
            bool ok = (bool)m.Invoke(null, args)!;
            reason = args[0] as string ?? "";
            return ok;
        }
        catch (Exception ex) { reason = (ex.InnerException ?? ex).Message; return false; }
    }

    private static bool TryStartExport(string optionsText, string dir, out string error)
    {
        error = "Better Continents' exporter was not found";
        try
        {
            if (!CheckExportApi(out error)) return false;
            MethodInfo tryParse = ExportCommandsType()!.GetMethods(Static).First(m => m.Name == "TryParse");
            MethodInfo start = ExportType()!.GetMethods(Static).First(m => m.Name == "Start");

            var parseArgs = new object?[] { optionsText, null, null };
            if (!(bool)tryParse.Invoke(null, parseArgs)!) { error = parseArgs[2] as string ?? "the export options were refused"; return false; }
            object? options = parseArgs[1];
            Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
            if (!(bool)start.Invoke(null, new object?[] { options, dir })!)
            {
                error = ExportLastError() ?? "Better Continents refused to start";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = (ex.InnerException ?? ex).Message;
            return false;
        }
    }

    private static void ExportCancel()
    {
        try { ExportType()?.GetMethod("Cancel", Static, null, Type.EmptyTypes, null)?.Invoke(null, null); } catch { /* best effort */ }
    }

    private static object? ExportProp(string name) => ExportType()?.GetProperty(name, Static)?.GetValue(null);
    private static bool ExportIsRunning() { try { return ExportProp("IsRunning") is true; } catch { return false; } }
    private static string ExportPhase() { try { return ExportProp("Phase") as string ?? ""; } catch { return ""; } }
    private static float ExportOverall() { try { return ExportProp("Overall") is float f ? f : 0f; } catch { return 0f; } }
    private static string? ExportLastError() { try { return ExportProp("LastError") as string; } catch { return null; } }
    private static string? ExportLastDir() { try { return ExportProp("LastExportDir") as string; } catch { return null; } }
    private static string? ExportRunningDir() { try { return ExportProp("RunningDir") as string; } catch { return null; } }

    // -------------------------------------------------------------------------------------------------- finishing a pending upgrade

    /// <summary>
    /// Completes a prepared upgrade for this world: moves its sidecar aside. Must run before Better Continents reads the world, which it does in
    /// ZNet.SetServer; <see cref="Patches"/> calls this from a Priority.First prefix on that method.
    /// </summary>
    public static void FinishPendingFor(World? world)
    {
        if (world == null || world.m_menu) return;
        try
        {
            string? dir = FindProfileDir(world);
            if (dir == null) return;
            BcUpgradeRecord? rec = BcUpgradeFiles.ReadRecord(dir);
            if (!BcUpgradeFiles.IsPending(rec)) return;           // Pending, or Applying (a start that was cut short: it is completed here)
            bool ok = BcUpgradeFiles.ApplyPending(dir, rec!, FindSidecars(world), out string message, IsCloudSidecar);
            BetterWorldsDirector.Log?.LogWarning("[LegacyContinents] " + message);
            InvalidateCaches();
            if (!ok) BetterWorldsDirector.Log?.LogError("[LegacyContinents] The upgrade could not be finished; the world starts on Better Continents as before.");
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[LegacyContinents] Finishing the upgrade failed: {ex.Message}");
        }
    }

    /// <summary>Hooks. The Director applies them once: <c>harmony.PatchAll(typeof(LegacyContinents.Patches))</c>.</summary>
    [HarmonyPatch(typeof(ZNet), nameof(ZNet.SetServer))]
    public static class Patches
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        public static void SetServerPrefix(bool server, World world)
        {
            if (server) FinishPendingFor(world);
        }
    }

    // -------------------------------------------------------------------------------------------------- console (dedicated servers have no UI)

    /// <summary>
    /// <c>bw_bcupgrade [status | start [2048|4096|8192|16384] [confirm] [clipok] [noalt] | revert | cleanup]</c>. The Director registers it as a console command (host / admin).
    /// </summary>
    public static void RunConsole(string args, Action<string> output)
    {
        string[] words = (args ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        string sub = words.Length > 0 ? words[0].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "start":
                {
                    var o = new LegacyUpgradeOptions();
                    foreach (string w in words.Skip(1))
                    {
                        if (int.TryParse(w, out int n)) o.Size = n;
                        else if (w.Equals("confirm", StringComparison.OrdinalIgnoreCase)) o.AcknowledgeExtras = true;
                        else if (w.Equals("clipok", StringComparison.OrdinalIgnoreCase)) o.AcceptClipping = true;
                        else if (w.Equals("noalt", StringComparison.OrdinalIgnoreCase)) o.CarryAltBiomes = false;
                    }
                    output(StartUpgrade(o) ? "Upgrade started: 'bw_bcupgrade status' shows progress." : "Upgrade not started: " + Status.Message);
                    break;
                }
            case "revert":
                Revert(out string m);
                output(m);
                break;
            case "cleanup":
                output(CleanupExports());
                break;
            default:
                {
                    LegacyInfo i = ClassifyCurrent();
                    output(i.ToString());
                    if (i.Kind == LegacyKind.LegacyBC) output(LegacyTexts.Banner(i));
                    if (i.Kind == LegacyKind.LegacyBCMissingPlugin) output(LegacyTexts.MissingPlugin(i));
                    output($"Upgrade: {Status.Phase} {Status.Percent:0}% {Status.Message}");
                    break;
                }
        }
    }
}

#endif
