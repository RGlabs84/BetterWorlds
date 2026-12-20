// Derived from Better Continents 10 (LGPL-2.1): ImageMapTerrain (the ground names, the default legend, an Expand World Data biome named for the ground: NameEwdGrounds) and
// BetterContinentsSettings.ApplyTerrainMap.

using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Director.Core.Ewd;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// <c>terrainmap.png</c> with its legend <c>terrainmap.txt</c> (Better Continents 10's "Terrainmap File"): the ground textures of the terrain, apart from the biomes. Every terrain vertex takes the
/// colour the map gives its place (<c>Heightmap.GetBiomeColor</c>, the four texture weights the terrain shader reads) where the map has one, and the biomes' colour elsewhere.
/// <list type="bullet">
/// <item>The legend's entries are <c>ground: image colour</c>, joined with '|'. A ground is a name (meadows, blackforest, swamp, mountain, plains, mistlands, ashlands, deepnorth, ocean, any case:
/// that ground's colour), <c>Default</c> (no override: the biomes' own ground), a colour (written as a paint colour), or on a world made by BetterWorlds 0.11.2 the name of an Expand World Data
/// biome (its ground colour, as Expand World Data answers <c>Heightmap.GetBiomeColor</c>; a name it does not know, or no Expand World Data, is no override, with one warning). Without a legend, or
/// with an empty one, the built-in legend applies (<c>Default: 000000</c>, so black is no override).</item>
/// <item>A colour the legend does not list is used as it is (BC10's <c>ColorGrid.Resolve</c>). Bilinear; where any of the four pixels is "no override", the vertex keeps the biomes' colour.</item>
/// </list>
/// Only for worlds created by BetterWorlds 0.11.2 or later (<see cref="MapsWorldFlags.BcMaps"/>). The map itself is immutable and could be read anywhere; the colours of its Expand World Data names
/// are looked up on the main thread (<see cref="RefreshEwd"/>), which is the only thread that colours terrain.
/// </summary>
public sealed class TerrainMapData
{
    public const string FileName = MapFiles.Terrainmap;
    public const string LegendFile = MapFiles.TerrainmapLegend;

    public BcColourMap Map { get; }
    public BcColourLegend Legend { get; }
    public MapSquare Square { get; }
    /// <summary>The Expand World Data names the legend uses, in the order the map's opinions number them.</summary>
    public IReadOnlyList<string> EwdNames { get; }

    // Main thread: the ground colour of each name (negative: none), and the Expand World Data names version they were looked up for.
    private long[]? ewdColours;
    private object? ewdVersion = NotYet;
    private static readonly object NotYet = new object();
    private string ewdSummary = "";

    public TerrainMapData(BcColourMap map, BcColourLegend legend, MapSquare square, IReadOnlyList<string> ewdNames)
    {
        Map = map ?? throw new ArgumentNullException(nameof(map));
        Legend = legend ?? throw new ArgumentNullException(nameof(legend));
        Square = square;
        EwdNames = ewdNames ?? Array.Empty<string>();
    }

    /// <summary>
    /// BC10's <c>ApplyTerrainMap</c>: the vertex colour at world (<paramref name="wx"/>, <paramref name="wz"/>), or false where the map gives none (the vertex keeps the biomes' colour; the
    /// colour is left alone then, unlike BC10, which wrote black into it). No allocation.
    /// </summary>
    public bool TryColour(float wx, float wz, out Color colour)
    {
        if (!Map.TrySample(Square.Normalize(wx), Square.Normalize(wz), Volatile.Read(ref ewdColours), out uint p))
        {
            colour = default;
            return false;
        }
        colour = new Color((float)(int)(p >> 24) / 255f, (float)(int)((p >> 16) & 0xFF) / 255f, (float)(int)((p >> 8) & 0xFF) / 255f, (float)(int)(p & 0xFF) / 255f);
        return true;
    }

    /// <summary>The ground colour of an Expand World Data biome (packed R &lt;&lt; 24 ... A): the game's <c>Heightmap.GetBiomeColor</c>, which Expand World Data answers from its yaml. A seam for the offline tests.</summary>
    internal static Func<Heightmap.Biome, uint> GroundColourOf = biome =>
    {
        Color32 c = Heightmap.GetBiomeColor(biome);
        return BcColourMap.Pack(c.r, c.g, c.b, c.a);
    };

    /// <summary>
    /// Main thread. Looks the Expand World Data names up again when Expand World Data's names changed since the last time (its yaml loads at world start and on an automatic regenerate; a client
    /// receives the server's): a name it knows gives that biome's ground colour, any other is no override (one warning per name and world). Cheap when nothing changed (one reference compare).
    /// </summary>
    public void RefreshEwd()
    {
        if (EwdNames.Count == 0) return;
        object? version = EwdBiomes.NamesVersion;
        if (ReferenceEquals(version, ewdVersion) && ewdColours != null) return;
        ewdVersion = version;
        var colours = new long[EwdNames.Count];
        int known = 0;
        var unknown = new List<string>();
        bool installed = EwdBiomes.Installed;
        for (int k = 0; k < colours.Length; k++)
        {
            string name = EwdNames[k];
            colours[k] = -1;
            try
            {
                if (installed && EwdBiomes.TryGetBiome(name, out Heightmap.Biome biome) && biome != Heightmap.Biome.None)
                {
                    colours[k] = GroundColourOf(biome);
                    known++;
                    continue;
                }
            }
            catch (Exception)
            {
                // a failing lookup is an unknown name
            }
            unknown.Add(name);
            MapLog.WarnOnce("terrainmap-ewd:" + name.ToLowerInvariant(),
                $"[Maps] {LegendFile} names '{name}' for a ground, which {(installed ? "Expand World Data does not know" : "needs Expand World Data, and it is not installed")}: those pixels keep the biomes' own ground.");
        }
        Volatile.Write(ref ewdColours, colours);
        ewdSummary = $"Expand World Data grounds: {known} of {colours.Length} known" + (unknown.Count > 0 ? " (no override for " + string.Join(", ", unknown) + ")" : "");
    }

    /// <summary>One line about the Expand World Data names (empty when the legend names none).</summary>
    public string EwdSummary => EwdNames.Count == 0 ? "" : (ewdSummary.Length > 0 ? ewdSummary : $"Expand World Data grounds: {EwdNames.Count} name(s), looked up when the terrain is drawn");

    // ---- the published map of the loaded world --------------------------------------------------------------------------------

    private static TerrainMapData? current;

    /// <summary>The terrain map of the loaded world (null: none, or a world it does not apply to).</summary>
    public static TerrainMapData? Current => Volatile.Read(ref current);

    internal static void Publish(TerrainMapData? data) => Volatile.Write(ref current, data);

    // ---- building it -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The terrain map's resolver: a listed colour gives its ground's colour (a name), no override (<c>Default</c>), a colour, or an Expand World Data name (numbered into <paramref name="ewdNames"/>);
    /// any other colour is used as it is. An entry BC10 reads as an unreadable colour that is no Expand World Data candidate keeps BC10's reading (transparent black, Meadows' ground).
    /// </summary>
    internal static BcColourMap.Resolver TerrainResolver(BcColourLegend legend, List<string> ewdNames, List<string> notes)
    {
        var table = new Dictionary<uint, (uint colour, byte opinion)>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (BcColourEntry e in legend.Entries)
        {
            uint key = e.Image.Packed;
            if (table.ContainsKey(key)) continue;
            switch (e.Kind)
            {
                case BcTargetKind.Default:
                    table.Add(key, (0u, ColourOpinion.None));
                    break;
                case BcTargetKind.Ground:
                    table.Add(key, (e.Target.Packed, ColourOpinion.Colour));
                    break;
                default:
                    if (e.MaybeEwdName)
                    {
                        string name = e.TargetText.Trim();
                        if (!index.TryGetValue(name, out int k))
                        {
                            if (ewdNames.Count >= ColourOpinion.MaxEwdNames)
                            {
                                notes.Add($"{LegendFile}: more than {ColourOpinion.MaxEwdNames} Expand World Data names; '{name}' is no override");
                                table.Add(key, (0u, ColourOpinion.None));
                                break;
                            }
                            k = ewdNames.Count;
                            ewdNames.Add(name);
                            index.Add(name, k);
                        }
                        table.Add(key, (0u, (byte)(ColourOpinion.EwdBase + k)));
                    }
                    else table.Add(key, (e.Target.Packed, ColourOpinion.Colour));
                    break;
            }
        }
        return (uint pixel, out uint colour, out byte opinion) =>
        {
            if (table.TryGetValue(pixel, out var t)) { colour = t.colour; opinion = t.opinion; }
            else { colour = pixel; opinion = ColourOpinion.Colour; }
        };
    }

    /// <summary>
    /// Builds the terrain map of a world from the square its maps cover, its files (null: not there) and <paramref name="allowed"/> (its <see cref="MapsWorldFlags.BcMaps"/>), with one line for the log
    /// and the status in <paramref name="lines"/>. A picture that cannot be read is reported through <see cref="MapDecodeFailure"/> and left out. Never throws.
    /// </summary>
    public static TerrainMapData? Build(MapSquare square, byte[]? png, string? legendText, bool allowed, List<string> lines)
    {
        if (png == null) return null;
        try
        {
            if (!allowed)
            {
                lines.Add($"{FileName} NOT USED: this world was made before BetterWorlds 0.11.2 and keeps the ground the biomes give it");
                return null;
            }
            BcColourLegend legend = BcLegends.ParseTerrain(legendText);
            var names = new List<string>();
            var notes = new List<string>();
            BcColourMap.Resolver resolve = TerrainResolver(legend, names, notes);
            MapDecodeFailure.Resolve(FileName);
            BcColourMap? map = BcColourMap.Load(png, FileName, resolve, out string? problem);
            if (map == null)
            {
                MapDecodeFailure.Report(FileName, problem ?? $"{FileName} could not be read", "The ground follows the biomes.");
                lines.Add($"{FileName} UNREADABLE: the ground follows the biomes");
                return null;
            }
            foreach (string n in notes) MapLog.Warn("[Maps] " + n);
            var data = new TerrainMapData(map, legend, square, names);
            lines.Add($"{FileName} {map.Describe()}, {PaintMapData.DescribeLegend(legend, legendText != null, LegendFile)}"
                      + (names.Count > 0 ? $", {names.Count} Expand World Data name(s)" : "") + ": the ground textures follow it where it has a colour");
            return data;
        }
        catch (Exception ex)
        {
            lines.Add($"{FileName} could not be set up ({ex.Message}): the ground follows the biomes");
            return null;
        }
    }
}
