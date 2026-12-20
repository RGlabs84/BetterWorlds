// Portions derived from Better Continents (ImageMapAltBiome.cs DefaultPalette and DefaultLegend, palettes/altbiomemap.txt, LGPL-2.1, by Wubarrk): the 32 alt biomes, one colour each.

using System;
using System.Collections.Generic;
using System.Text;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// The 32 alt biomes of Valheim 1.0.17 (<c>AltBiomes_Erik.prefab</c>) in the game's own list order, one file colour each (the colours of Better Continents'
/// <c>palettes/BetterContinents.gpl</c>, <c>tools/palette.js</c> and <c>BiomeMapData</c>), the base biomes each one plants on (its <c>m_biome</c>), and the legend
/// Better Continents writes beside an alt-biome map. Every pair of colours (and every alt colour and base-biome colour of the biome legend, black and white
/// included) is more than 2 x <see cref="Tolerance"/> apart, so a pixel within tolerance of one colour can never be within tolerance of another.
/// This table is the one source of truth on the C# side: Lands classifies pixels with it, the legend parser resolves names with it, the brush paints with it.
/// (The engine itself reads <c>AltBiomeList.m_altBiomes</c> live; this table is for the colours, the order and tests.)
/// </summary>
public static class AltBiomePalette
{
    /// <summary>Pixels within this Euclidean RGB distance of a legend colour count as that colour (absorbs the drift of colour-managed editors).</summary>
    public const int Tolerance = 20;

    public const int Count = 32;

    public readonly struct Entry
    {
        public readonly string Name;
        /// <summary>0xRRGGBB.</summary>
        public readonly int Rgb;
        /// <summary>The base biomes it plants on (the game's <c>m_biome</c> flags).</summary>
        public readonly Heightmap.Biome Parents;

        public Entry(string name, int rgb, Heightmap.Biome parents)
        {
            Name = name;
            Rgb = rgb;
            Parents = parents;
        }

        public int R => (Rgb >> 16) & 255;
        public int G => (Rgb >> 8) & 255;
        public int B => Rgb & 255;
        public string Hex => Rgb.ToString("X6");
    }

    private const Heightmap.Biome Meadows = Heightmap.Biome.Meadows, BlackForest = Heightmap.Biome.BlackForest, Swamp = Heightmap.Biome.Swamp,
        Mountain = Heightmap.Biome.Mountain, Plains = Heightmap.Biome.Plains, Mistlands = Heightmap.Biome.Mistlands, DeepNorth = Heightmap.Biome.DeepNorth;

    private static readonly Entry[] table =
    {
        new Entry("Mushroom", 0xFF969C, Meadows | BlackForest),
        new Entry("Lantern", 0xF2A300, Meadows | Swamp | Mountain | BlackForest | Plains | DeepNorth | Mistlands),
        new Entry("Bones", 0xF8E1B6, Swamp | Plains | Mistlands),
        new Entry("Menhir", 0xDDA776, Meadows | Plains),
        new Entry("Dark Meadows", 0x2D4613, Meadows),
        new Entry("Peaceful Meadows", 0xADFFDA, Meadows),
        new Entry("Dandelion Meadows", 0xE5C54B, Meadows),
        new Entry("Raspberry Meadows", 0xC2185B, Meadows),
        new Entry("Smalltree Meadows", 0x6EC03D, Meadows),
        new Entry("Birch Meadows", 0xCCFFAC, Meadows),
        new Entry("Troll Black Forest", 0x2C7B76, BlackForest),
        new Entry("Root Black Forest", 0x6F5E32, BlackForest),
        new Entry("Ruin Black Forest", 0x9D6C4B, BlackForest),
        new Entry("Rock Black Forest", 0x5A5264, BlackForest),
        new Entry("Pinetree Black Forest", 0x004754, BlackForest),
        new Entry("Blueberry Black Forest", 0x4A5CB6, BlackForest),
        new Entry("Hut Swamp", 0xB1332D, Swamp),
        new Entry("Bog Swamp", 0x6E2143, Swamp),
        new Entry("Bat Swamp", 0x382B41, Swamp),
        new Entry("Abomination Swamp", 0x95B17E, Swamp),
        new Entry("Wolf Mountain", 0x93C7BC, Mountain),
        new Entry("Drake Mountain", 0x5AAAC2, Mountain),
        new Entry("Fortress Mountain", 0xB697AF, Mountain),
        new Entry("Lox Plains", 0xCC605F, Plains),
        new Entry("Goblin Plains", 0xFF7622, Plains),
        new Entry("Death Plains", 0x671E07, Plains),
        new Entry("Kalhygge Black Forest", 0xA9AE34, BlackForest),
        new Entry("Rockless Mistlands", 0xD99FE8, Mistlands),
        new Entry("Trees Mistlands", 0x472577, Mistlands),
        new Entry("Swords Mistlands", 0x8A7FDB, Mistlands),
        new Entry("Hare Mistlands", 0xD56EBB, Mistlands),
        new Entry("BroodSwarm Mistlands", 0x8E2F8E, Mistlands),
    };

    private static readonly Dictionary<int, int> byRgb = BuildRgbTable();
    private static readonly Dictionary<string, int> byName = BuildNameTable();

    private static Dictionary<int, int> BuildRgbTable()
    {
        var map = new Dictionary<int, int>(64);
        for (int i = 0; i < table.Length; i++) map[table[i].Rgb] = i;
        return map;
    }

    private static Dictionary<string, int> BuildNameTable()
    {
        var map = new Dictionary<string, int>(64, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < table.Length; i++) map[table[i].Name] = i;
        return map;
    }

    /// <summary>The 32, in the game's list order (index = the alt biome's place in <c>AltBiomeList.m_altBiomes</c>).</summary>
    public static IReadOnlyList<Entry> All => table;

    /// <summary>The place of an alt biome by name (exact, case-insensitive), or -1.</summary>
    public static int IndexOf(string? name) => name != null && byName.TryGetValue(name.Trim(), out int i) ? i : -1;

    /// <summary>The place of an alt biome by its exact file colour (0xRRGGBB), or -1.</summary>
    public static int IndexOfRgb(int rgb) => byRgb.TryGetValue(rgb & 0xFFFFFF, out int i) ? i : -1;

    /// <summary>
    /// The alt biome nearest to a colour, if it is within <see cref="Tolerance"/> (Euclidean RGB), else -1. <paramref name="distSq"/> is the squared distance of the
    /// nearest alt colour either way. No allocation; thread safe.
    /// </summary>
    public static int Match(int r, int g, int b, out int distSq)
    {
        int best = -1, bestD = int.MaxValue;
        for (int i = 0; i < table.Length; i++)
        {
            int c = table[i].Rgb;
            int dr = ((c >> 16) & 255) - r, dg = ((c >> 8) & 255) - g, db = (c & 255) - b;
            int d = dr * dr + dg * dg + db * db;
            if (d < bestD) { bestD = d; best = i; }
        }
        distSq = bestD;
        return bestD <= Tolerance * Tolerance ? best : -1;
    }

    /// <summary>
    /// The base biome a pixel of this alt colour takes in <c>biomemap.png</c>: the first of its parents in the order Meadows, BlackForest, Swamp, Mountain, ...
    /// (Meadows for Mushroom, Lantern and Menhir, Swamp for Bones, the only parent for the other 28). <see cref="Heightmap.Biome.None"/> for an index out of range.
    /// </summary>
    public static Heightmap.Biome FirstParent(int index)
    {
        if ((uint)index >= (uint)table.Length) return Heightmap.Biome.None;
        int flags = (int)table[index].Parents;
        return (Heightmap.Biome)(flags & -flags);
    }

    /// <summary>The four alts that plant on several base biomes (Mushroom, Lantern, Bones, Menhir): their colour cannot say which base biome the pixel is.</summary>
    public static bool IsMultiParent(int index)
    {
        if ((uint)index >= (uint)table.Length) return false;
        int flags = (int)table[index].Parents;
        return (flags & (flags - 1)) != 0;
    }

    /// <summary>The colour of an alt biome, 0xRRGGBB (0 for an index out of range).</summary>
    public static int RgbOf(int index) => (uint)index < (uint)table.Length ? table[index].Rgb : 0;

    // Base biome names in the order and spelling the biome legend uses (ImageMapBiome's default biomemap.txt).
    private static readonly Heightmap.Biome[] BiomeOrder =
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains,
        Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean,
    };

    /// <summary>The base biomes of a mask, comma separated, in the legend's order: <c>Meadows, BlackForest</c>.</summary>
    public static string BiomeList(Heightmap.Biome mask)
    {
        var parts = new List<string>(4);
        foreach (Heightmap.Biome b in BiomeOrder)
            if ((mask & b) != 0) parts.Add(b.ToString());
        return string.Join(", ", parts);
    }

    private static string? defaultLegend;

    /// <summary>
    /// The legend text that goes with an alt-biome map that has none: byte for byte Better Continents' <c>palettes/altbiomemap.txt</c> (UTF-8 without a byte order mark,
    /// lines end in "\n" on every platform). Used when <c>altbiomemap.txt</c> is missing; never written to disk behind the user's back.
    /// </summary>
    public static string DefaultLegend => defaultLegend ??= BuildDefaultLegend();

    private static string BuildDefaultLegend()
    {
        var sb = new StringBuilder(3072);
        void Line(string s = "") => sb.Append(s).Append('\n');
        Line("# Better Continents alt-biome legend. The image beside this file plants Valheim 1.0 alt biomes,");
        Line("# the same way biomemap.png plants base biomes. One line per planted colour:");
        Line("#");
        Line("#   <alt biome>[ + <alt biome> ...]: <colour>      plant these alt biomes where the image has this colour");
        Line("#   <alt biome>[ + <alt biome> ...]: at <x>, <z>   plant them on the whole region at world position x, z (metres)");
        Line("#   none: <colour>                                 a plain region: no alt biome, and no random one either");
        Line("#");
        Line("# Colours are RRGGBB, #RRGGBB or r,g,b. Pixels within 20 RGB units of a listed colour count as it.");
        Line("# Black (000000) and transparent pixels are unplanted: the game's own placement decides there.");
        Line("# A colour only takes over the base biomes its alt biomes belong to, so painting past a biome edge is");
        Line("# harmless: Dark Meadows painted across a meadow and its beach only changes the meadow.");
        Line("# Stack alt biomes on one region with +, or by listing the same colour on several lines.");
        Line("# Names are the game's internal names, case-insensitive (bc_altbiomes names lists them in game).");
        Line("#   *      wildcard, plants EVERY matching alt biome that fits the land, e.g. *Mistlands");
        Line("#   !Name  force an alt biome the game would refuse here (disabled, wrong base biome, incompatible)");
        Line("# Planted regions ignore the game's size, distance, height, position and neighbour rules, and count");
        Line("# toward the game's per-alt-biome maximum when it places the rest at random.");
        Line("#");
        Line("# Examples (remove the leading # to use them):");
        Line("# Dark Meadows + Lantern: 0080C0");
        Line("# none: C030F0");
        Line("# Troll Black Forest: at 2750, -1210");
        Line("#");
        Line("# Default palette, one colour per vanilla alt biome (the comment is the land it plants on):");
        int width = 0;
        foreach (Entry e in table) width = Math.Max(width, e.Name.Length + 8);
        foreach (Entry e in table)
            Line((e.Name + ": " + e.Hex).PadRight(width) + " # " + BiomeList(e.Parents));
        return sb.ToString();
    }
}
