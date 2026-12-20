// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Locations.Core;

/// <summary>Where a pin sits and how it was found.</summary>
public readonly struct MapPin
{
    /// <summary>Column of the pin's pixel, and its row counted from the SOUTH (Better Continents' map row 0).</summary>
    public readonly int PixelX, PixelMapRow;
    /// <summary>The pin's position across the map, 0 to 1 (z = 0 at the south): <c>pixel / (size - 1)</c> for an exact pin, <c>pixel / size</c> for a corner pin.</summary>
    public readonly float NormX, NormY;
    /// <summary>How many pixels the pin's coloured area has.</summary>
    public readonly int AreaPixels;

    public MapPin(int pixelX, int pixelMapRow, float normX, float normY, int areaPixels)
    {
        PixelX = pixelX;
        PixelMapRow = pixelMapRow;
        NormX = normX;
        NormY = normY;
        AreaPixels = areaPixels;
    }
}

/// <summary>How a pin's position is taken from its coloured area.</summary>
public enum PinGrid
{
    /// <summary>The default (Better Continents 0.10, settings version 12): the pin sits at the pixel nearest the middle of its area, at <c>pixel / (size - 1)</c> across the map, exactly where the height and biome maps put that pixel.</summary>
    Exact = 0,
    /// <summary>A map written by a Better Continents EXPORT: positions on a <c>pixel / size</c> grid, the corner of the pixel (the area's first pixel; an export writes single-pixel pins).</summary>
    Corner = 1,
}

/// <summary>What reading a location map found.</summary>
public sealed class LocationMapPins
{
    /// <summary>The picture's side in pixels.</summary>
    public int Size { get; internal set; }
    public PinGrid Grid { get; internal set; }

    /// <summary>Legend name -&gt; its pins in the order they were dealt, names in the order their first pin was dealt.</summary>
    public Dictionary<string, List<MapPin>> ByName { get; } = new Dictionary<string, List<MapPin>>(StringComparer.Ordinal);
    /// <summary>The names in <see cref="ByName"/>, in the order of their first pin.</summary>
    public List<string> Names { get; } = new List<string>();

    /// <summary>How many coloured areas the picture holds.</summary>
    public int AreaCount { get; internal set; }
    /// <summary>Areas whose colour no legend line has (dropped), and the colours (as #RRGGBB) with their area counts.</summary>
    public int UnmappedAreas { get; internal set; }
    public List<KeyValuePair<string, int>> UnmappedColours { get; } = new List<KeyValuePair<string, int>>();

    public int PinCount
    {
        get
        {
            int n = 0;
            foreach (List<MapPin> l in ByName.Values) n += l.Count;
            return n;
        }
    }

    /// <summary>Lines for the log.</summary>
    public List<MapNote> Notes { get; } = new List<MapNote>();
}

/// <summary>
/// Finds the pins of a location map: Better Continents 10's <c>ImageMapLocation.LoadTextureToMap</c> in exact-pins mode, rule for rule and in the same order, so a map gives the same pins as Better Continents gives it:
/// <list type="bullet">
/// <item>Background is a pixel with RGB (0, 0, 0) or with alpha 0 (the reader drops those; Better Continents' own background is RGBA (0, 0, 0, 255) only, which would make one giant pin of a transparent picture's black).</item>
/// <item>The picture is scanned in MAP rows from the south (the last row of the file) to the north, x ascending. The first pixel of a colour not yet taken starts an area: a 4-connected flood fill over pixels of the same RGB, FIFO, neighbours in the order +x, -x, +y, -y, the area listed in dequeue order.</item>
/// <item>An area's pin is the pixel nearest the mean of its x and y (the first of equals in area order), at <c>(x / (size - 1), y / (size - 1))</c> (<c>(0.5, 0.5)</c> when the picture is one pixel).</item>
/// <item>All areas of one colour go to the legend lines of that colour (RGB compared, legend order). One <c>System.Random(0x0BC10)</c> is shared by the whole map, <c>Next(count)</c> is called for every area even when count is 1, colours in discovery order.</item>
/// </list>
/// Pure: no Unity.
/// </summary>
public static class LocationMapReader
{
    /// <summary>The seed a map's pins are dealt out with: any fixed number does, and this one is Better Continents'.</summary>
    public const int PinSeed = 0x0BC10;

    public static LocationMapPins Read(SparseMap map, LocationLegend legend, PinGrid grid = PinGrid.Exact)
    {
        var result = new LocationMapPins { Size = map.Size, Grid = grid };
        int size = map.Size;
        int n = map.Count;

        // The kept pixels by map position: key = mapRow * size + x. A pixel the fill has taken is removed (Better Continents paints it black).
        var pixels = new Dictionary<long, int>(Math.Max(16, n));
        var order = new long[n];
        for (int i = 0; i < n; i++)
        {
            long key = (long)(size - 1 - map.Row[i]) * size + map.X[i];
            pixels[key] = map.Rgb[i];
            order[i] = key;
        }
        // y ascending, then x ascending == key ascending.
        Array.Sort(order);

        var colourOrder = new List<int>();
        var areasByColour = new Dictionary<int, List<MapPin>>();
        var queue = new Queue<long>();
        var area = new List<long>();

        for (int i = 0; i < n; i++)
        {
            long start = order[i];
            if (!pixels.TryGetValue(start, out int colour)) continue;    // taken by an earlier fill
            area.Clear();
            queue.Clear();
            pixels.Remove(start);
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                long p = queue.Dequeue();
                area.Add(p);
                int x = (int)(p % size);
                int y = (int)(p / size);
                if (x + 1 < size) Take(pixels, queue, p + 1, colour);
                if (x - 1 >= 0) Take(pixels, queue, p - 1, colour);
                if (y + 1 < size) Take(pixels, queue, p + size, colour);
                if (y - 1 >= 0) Take(pixels, queue, p - size, colour);
            }

            MapPin pin;
            if (grid == PinGrid.Exact)
            {
                long mid = Middle(area, size);
                int mx = (int)(mid % size), my = (int)(mid / size);
                pin = size > 1
                    ? new MapPin(mx, my, mx / (float)(size - 1), my / (float)(size - 1), area.Count)
                    : new MapPin(mx, my, 0.5f, 0.5f, area.Count);
            }
            else
            {
                long first = area[0];
                int fx = (int)(first % size), fy = (int)(first / size);
                pin = new MapPin(fx, fy, fx / (float)size, fy / (float)size, area.Count);
            }

            if (!areasByColour.TryGetValue(colour, out List<MapPin>? list))
            {
                list = new List<MapPin>();
                areasByColour[colour] = list;
                colourOrder.Add(colour);
            }
            list.Add(pin);
            result.AreaCount++;
        }

        // Now the colour areas are dealt out between the legend lines of their colour, with one seeded random for the whole map.
        var dealer = new NetRandom(PinSeed);
        foreach (int colour in colourOrder)
        {
            List<MapPin> positions = areasByColour[colour];
            List<LegendEntry> names = NamesOf(legend, colour);
            if (names.Count == 0)
            {
                result.UnmappedAreas += positions.Count;
                result.UnmappedColours.Add(new KeyValuePair<string, int>("#" + colour.ToString("X6"), positions.Count));
                continue;
            }
            foreach (MapPin position in positions)
            {
                string name = names[dealer.Next(names.Count)].Name;
                if (!result.ByName.TryGetValue(name, out List<MapPin>? pins))
                {
                    pins = new List<MapPin>();
                    result.ByName[name] = pins;
                    result.Names.Add(name);
                }
                pins.Add(position);
            }
        }
        foreach (KeyValuePair<string, int> u in result.UnmappedColours)
            result.Notes.Add(new MapNote(MapNoteLevel.Info, $"No spawns are mapped to color {u.Key} (which has {u.Value} spawn positions defined)"));
        return result;
    }

    private static void Take(Dictionary<long, int> pixels, Queue<long> queue, long key, int colour)
    {
        if (pixels.TryGetValue(key, out int other) && other == colour)
        {
            pixels.Remove(key);
            queue.Enqueue(key);
        }
    }

    // The pixel of a pin nearest its middle (the first of those as near, in the order the pin was filled).
    internal static long Middle(List<long> area, int size)
    {
        double sx = 0, sy = 0;
        foreach (long p in area)
        {
            sx += (int)(p % size);
            sy += (int)(p / size);
        }
        double cx = sx / area.Count, cy = sy / area.Count;
        long best = area[0];
        double nearest = double.MaxValue;
        foreach (long p in area)
        {
            double dx = (int)(p % size) - cx, dy = (int)(p / size) - cy;
            double d = dx * dx + dy * dy;
            if (d < nearest)
            {
                nearest = d;
                best = p;
            }
        }
        return best;
    }

    private static List<LegendEntry> NamesOf(LocationLegend legend, int rgb)
    {
        var list = new List<LegendEntry>();
        foreach (LegendEntry e in legend.Entries)
            if (e.Rgb == rgb) list.Add(e);
        return list;
    }
}
