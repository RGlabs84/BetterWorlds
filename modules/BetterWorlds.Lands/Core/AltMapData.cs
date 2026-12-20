// Portions derived from Better Continents (ImageMapAltBiome.cs LoadTextureToMap / GetClass, LGPL-2.1, by Wubarrk): the alt-biome map decode.

using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Director.Core.AltBiomes;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// <c>altbiomemap.png</c> + <c>altbiomemap.txt</c> (ALTBIOMES-DESIGN 2.2 (b)): a colour image laid over the world exactly like <c>biomemap.png</c> (same square, same corner-aligned
/// pixels, nearest pixel), plus the legend that says which alt biomes each colour plants. Decoded once into one legend-class index per pixel (0 = unplanted), so a lookup from a
/// worldgen thread is a single array read. Immutable.
///
/// Decode (Better Continents', integer arithmetic, so every machine agrees): a pixel with alpha below 128 is unplanted; otherwise the nearest legend colour within
/// <see cref="AltBiomePalette.Tolerance"/> (and nearer than black) is its class; the nine base biome colours and black are unplanted SILENTLY (so one image can serve as
/// biomemap.png and altbiomemap.png); any other colour is unplanted and counted in a warning that names the five commonest.
/// </summary>
internal sealed class AltMapData
{
    public const int AlphaThreshold = 128;

    public readonly int Width;
    public readonly int Height;
    public readonly HeightmapParams Parameters;
    public readonly AltLegend Legend;
    private readonly byte[] classes;
    private readonly float invSide;

    /// <summary>Pixels with a class (decode counts it; 0 when the image plants nothing).</summary>
    public readonly int PlantedPixels;
    /// <summary>Distinct legend classes that have at least one pixel.</summary>
    public readonly int UsedClasses;

    private AltMapData(int width, int height, byte[] classes, AltLegend legend, HeightmapParams placement)
    {
        Width = width;
        Height = height;
        this.classes = classes;
        Legend = legend;
        Parameters = placement;
        invSide = 1f / placement.Side;
        int planted = 0;
        var seen = new bool[256];
        long count = (long)width * height;
        for (long i = 0; i < count; i++)
        {
            byte c = classes[i];
            if (c == 0) continue;
            planted++;
            seen[c] = true;
        }
        PlantedPixels = planted;
        UsedClasses = seen.Count(x => x);
    }

    /// <summary>The class plane (immutable by convention): row-major, top row = north, 0 = unplanted, 1.. = <see cref="AltLegend.Classes"/> index.</summary>
    internal byte[] Classes => classes;

    /// <summary>A map from already decoded classes (an editor's snapshot). Takes ownership of the array.</summary>
    internal static AltMapData FromClasses(int width, int height, byte[] classes, AltLegend legend, HeightmapParams placement)
    {
        if (width < 1 || height < 1 || classes == null || classes.Length < (long)width * height) throw new ArgumentException("alt biome classes do not match the image size");
        return new AltMapData(width, height, classes, legend, placement);
    }

    /// <summary>A copy of the class plane (the instance is immutable; edits work on a copy).</summary>
    internal byte[] CopyClasses() => (byte[])classes.Clone();

    /// <summary>
    /// Decodes an image against a legend. <paramref name="legendText"/> is the text of altbiomemap.txt, or the default legend when there is none.
    /// <paramref name="warnings"/> gets the legend's warnings and the unknown-colour report (empty when all is well).
    /// </summary>
    public static AltMapData FromImage(PngImage image, string? legendText, HeightmapParams placement, out IReadOnlyList<string> warnings)
    {
        AltLegend legend = legendText == null ? AltLegend.Default : AltLegend.Parse(legendText, "altbiomemap.txt");
        var messages = new List<string>(legend.Warnings);

        int count = image.Width * image.Height;
        var result = new byte[count];
        const int tolSq = AltBiomePalette.Tolerance * AltBiomePalette.Tolerance;

        // the legend colours a pixel can match (point lines have none)
        var palette = new List<(int R, int G, int B, int Index)>();
        for (int i = 1; i < legend.Classes.Count; i++)
        {
            AltLegend.Entry c = legend.Classes[i];
            if (!c.IsPoint) palette.Add((c.R, c.G, c.B, i));
        }

        var cache = new Dictionary<uint, byte>();
        // Each colour no legend colour matches: how many pixels, and the first of them (row-major, top row first).
        var unknown = new Dictionary<uint, (int Count, long First)>();
        int channels = image.Channels, bps = image.BytesPerSample, stride = channels * bps;
        byte[] data = image.Data;
        uint lastKey = 0;
        byte lastClass = 0;
        bool have = false;
        for (int p = 0, o = 0; p < count; p++, o += stride)
        {
            int r, g, b, a;
            if (channels >= 3)
            {
                r = data[o]; g = data[o + bps]; b = data[o + 2 * bps];
                a = channels == 4 ? data[o + 3 * bps] : 255;
            }
            else
            {
                r = g = b = data[o];
                a = channels == 2 ? data[o + bps] : 255;
            }
            uint key = ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | (uint)a;
            byte cls;
            if (have && key == lastKey) cls = lastClass;
            else if (!cache.TryGetValue(key, out cls))
            {
                cls = 0;
                if (a >= AlphaThreshold)          // transparent means "not painted", so an overlay exports straight from a layer
                {
                    int best = r * r + g * g + b * b;                     // distance to black
                    bool matched = best <= tolSq;
                    foreach ((int pr, int pg, int pb, int index) in palette)
                    {
                        int d = (r - pr) * (r - pr) + (g - pg) * (g - pg) + (b - pb) * (b - pb);
                        if (d <= tolSq && d < best)
                        {
                            best = d;
                            cls = (byte)index;
                            matched = true;
                        }
                    }
                    // a base biome colour is plain paint here, not a mistake: one image can serve as biomemap.png and as altbiomemap.png
                    if (!matched) cls = BiomeMapData.NearBaseColor(r, g, b, tolSq) ? (byte)0 : (byte)255;
                }
                cache[key] = cls;
            }
            lastKey = key;
            lastClass = cls;
            have = true;
            if (cls == 255)
            {
                unknown[key] = unknown.TryGetValue(key, out var seen) ? (seen.Count + 1, Math.Min(seen.First, p)) : (1, p);
                cls = 0;
            }
            result[p] = cls;
        }

        if (unknown.Count > 0)
        {
            int total = unknown.Values.Sum(u => u.Count);
            messages.Add($"altbiomemap.png: {total} pixels in {unknown.Count} colours match no legend colour (within {AltBiomePalette.Tolerance}) and are treated as unplanted. Most common:");
            foreach (var kv in unknown.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Value.First).Take(5))
            {
                int r = (int)(kv.Key >> 24), g = (int)((kv.Key >> 16) & 255), b = (int)((kv.Key >> 8) & 255);
                string hint = "";
                if (palette.Count > 0)
                {
                    var nearest = palette.OrderBy(t => (r - t.R) * (r - t.R) + (g - t.G) * (g - t.G) + (b - t.B) * (b - t.B)).First();
                    double dist = Math.Sqrt((r - nearest.R) * (r - nearest.R) + (g - nearest.G) * (g - nearest.G) + (b - nearest.B) * (b - nearest.B));
                    hint = $", nearest legend colour #{legend.Classes[nearest.Index].Hex} ({legend.Classes[nearest.Index].Names}) is {dist:0} away";
                }
                messages.Add($"    #{r:X2}{g:X2}{b:X2}: {kv.Value.Count} pixels{hint}");
            }
        }
        warnings = messages;
        return new AltMapData(image.Width, image.Height, result, legend, placement);
    }

    /// <summary>The legend class at (wx, wz): the nearest pixel, 0 outside the image or where nothing is planted. The same pixel <see cref="BiomeMapData.Lookup"/> reads. Thread safe, no allocation.</summary>
    public byte ClassAt(float wx, float wz)
    {
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        if (!(u >= 0f && u <= 1f && v >= 0f && v <= 1f)) return 0;
        int x = (int)(u * (Width - 1) + 0.5f);
        int y = (int)(v * (Height - 1) + 0.5f);
        if (x > Width - 1) x = Width - 1;
        if (y > Height - 1) y = Height - 1;
        return classes[y * Width + x];
    }

    /// <summary>False when the maps cannot be compared (another size or placement); otherwise the bounding box of the differing pixels (minX &gt; maxX = identical).</summary>
    internal static bool DiffBox(AltMapData a, AltMapData b, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        if (a.Width != b.Width || a.Height != b.Height || !a.Parameters.Equals(b.Parameters)) return false;
        if (ReferenceEquals(a.classes, b.classes)) return true;
        for (int y = 0; y < a.Height; y++)
        {
            int row = y * a.Width;
            for (int x = 0; x < a.Width; x++)
            {
                if (a.classes[row + x] == b.classes[row + x]) continue;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        }
        return true;
    }

    /// <summary>The bounding box of the planted pixels (minX &gt; maxX when there are none).</summary>
    internal void PlantedBox(out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        for (int y = 0; y < Height; y++)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x++)
            {
                if (classes[row + x] == 0) continue;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        }
    }
}
