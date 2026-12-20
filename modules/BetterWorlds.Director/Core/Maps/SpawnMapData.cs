// Derived from Better Continents 10 (LGPL-2.1): ImageMapSpawn (the picture of legend indices, GetEntry) and BetterContinentsSettings.ApplySpawnMap.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// A Better Continents spawn or vegetation picture (<c>spawnmap.png</c>, <c>vegetationmap.png</c>) read as Better Continents reads it: every pixel becomes the index of its legend entry (<see cref="BcSpawnLegend.IndexOf"/>:
/// exact R, G, B and A; opaque black and colours the legend does not list are 255, nothing), kept as an 8-bit map (flat, or tiles by the machine's settings). A position takes its NEAREST pixel
/// (<see cref="IndexAt"/>). Square pictures only, as the other maps. Immutable once built, apart from <see cref="BcSpawnLegend.Resolve"/> on the main thread.
/// </summary>
public sealed class BcIndexedMap
{
    /// <summary>The legend indices, file rows (row 0 = the north).</summary>
    public MapGrid8 Indices { get; }
    public BcSpawnLegend Legend { get; }
    public MapSquare Square { get; }
    public string FileName { get; }
    /// <summary>The first colour (by Better Continents' order: the southmost row, then the westmost pixel) that the legend does not list, or null.</summary>
    public string? FirstUnknown { get; }

    public int Size => Indices.Width;

    public BcIndexedMap(MapGrid8 indices, BcSpawnLegend legend, MapSquare square, string fileName, string? firstUnknown = null)
    {
        if (indices.Width != indices.Height) throw new ArgumentException("a spawn or vegetation map must be square");
        Indices = indices;
        Legend = legend;
        Square = square;
        FileName = fileName;
        FirstUnknown = firstUnknown;
    }

    /// <summary>
    /// The legend index at a world position: Better Continents' <c>GetEntry(Normalize(x), Normalize(z))</c>, the nearest pixel (<c>Mathf.RoundToInt</c>, which rounds a half to even) of the map's
    /// (size - 1) grid, row 0 of Better Continents' grid at the south. Past the square, its nearest edge. NaN reads 255. Thread safe, no allocation.
    /// </summary>
    public byte IndexAt(float wx, float wz)
    {
        if (float.IsNaN(wx) || float.IsNaN(wz)) return 255;
        int s = Size;
        float xa = Square.Normalize(wx) * (s - 1);
        float ya = Square.Normalize(wz) * (s - 1);
        int xi = (int)Math.Round(xa);
        int yi = (int)Math.Round(ya);
        if (xi < 0) xi = 0; else if (xi > s - 1) xi = s - 1;
        if (yi < 0) yi = 0; else if (yi > s - 1) yi = s - 1;
        return Indices.Get(xi, s - 1 - yi);
    }

    /// <summary>The legend entry at a world position, or null (nothing there).</summary>
    public BcSpawnEntry? EntryAt(float wx, float wz) => Legend.EntryAt(IndexAt(wx, wz));

    /// <summary>
    /// Reads a picture and its legend's text (null: no legend file, only white's "none"). Any PNG (grey, RGB, RGBA, palette, 8 or 16 bits; 16-bit colour reduced to 8 as ImageSharp does). Null with
    /// <paramref name="problem"/> when it cannot be read (not a PNG, not square, larger than this machine reads). With <paramref name="consequence"/> a failure is reported as the other maps' are
    /// (<see cref="MapDecodeFailure"/>: an error and a status line on a host; on a client of somebody else's server, a refused join, since the server may be using the map).
    /// </summary>
    public static BcIndexedMap? Load(byte[] png, string? legendText, MapSquare square, string fileName, out string? problem, string? consequence = null)
    {
        if (consequence != null) MapDecodeFailure.Resolve(fileName);
        BcIndexedMap? map = Read(png, legendText, square, fileName, out problem);
        if (map == null && consequence != null) MapDecodeFailure.Report(fileName, problem ?? $"{fileName} could not be read", consequence);
        return map;
    }

    private static BcIndexedMap? Read(byte[] png, string? legendText, MapSquare square, string fileName, out string? problem)
    {
        problem = null;
        var sw = Stopwatch.StartNew();
        BcSpawnLegend legend = BcLegends.ParseSpawn(legendText);
        try
        {
            if (png == null) throw new PngRowsException("there is no file");
            PngHeader header = PngHeader.Read(png, fileName);
            int side = Math.Max(header.Width, header.Height);
            if (header.Width != header.Height)
            {
                problem = $"{fileName}: it is {header.Width} x {header.Height} px; a spawn or vegetation map must be square.";
                return null;
            }
            if (side > MapsSettings.MaxMapSize)
            {
                problem = $"{fileName}: it is {header.Width} x {header.Height} px, and the largest map this machine reads is {MapsSettings.MaxMapSize} x {MapsSettings.MaxMapSize} ([Maps] Max Map Size). Scale it down.";
                return null;
            }
            bool tiled = MapsSettings.UseTiles(side, out string? refusal);
            if (refusal != null)
            {
                problem = $"{fileName}: {refusal}.";
                return null;
            }
            using (PngRowReader reader = PngRowReader.Open(png, header))
            {
                int w = reader.Width;
                var rgba = new byte[4 * w];
                var indices = new byte[w];
                var unknown = new UnknownColour();
                MapGrid8 grid;
                if (!tiled)
                {
                    var plane = new byte[(long)w * w];
                    for (int y = 0; y < w; y++)
                    {
                        reader.ReadRgba8(rgba, 0);
                        IndexRow(rgba, w, legend, y, unknown, indices);
                        Array.Copy(indices, 0, plane, (long)y * w, w);
                    }
                    grid = MapGrid8.FromArray(w, w, plane);
                }
                else
                {
                    TileBlock block = TileBlock.Encode(w, 1, false, (y0, rows, band) =>
                    {
                        if (reader.RowsRead != y0) throw new InvalidOperationException("tile bands must be read in order");
                        for (int r = 0; r < rows; r++)
                        {
                            reader.ReadRgba8(rgba, 0);
                            IndexRow(rgba, w, legend, y0 + r, unknown, indices);
                            int at = r * w;
                            for (int x = 0; x < w; x++) band[at + x] = indices[x];
                        }
                    });
                    grid = MapGrid8.FromTiles(block);
                }
                string? first = unknown.Found ? $"{unknown.Colour} at pixel ({unknown.X}, {w - 1 - unknown.FileRow}) from the south-west" : null;
                MapLog.Info($"[Maps] {fileName}: {grid.Describe()} ({header.Describe()}), {legend.Entries.Count} legend entries, {sw.ElapsedMilliseconds} ms.");
                return new BcIndexedMap(grid, legend, square, fileName, first);
            }
        }
        catch (Exception e) when (e is PngRowsException || e is OutOfMemoryException || e is InvalidDataException || e is InvalidOperationException || e is IOException || e is ArgumentException)
        {
            problem = e is OutOfMemoryException ? $"{fileName}: not enough memory to read it ([Maps] Compact Maps = Auto keeps big maps as compressed tiles)." : $"{fileName}: {e.Message}.";
            return null;
        }
    }

    private sealed class UnknownColour
    {
        public bool Found;
        public BcRgba Colour;
        public int X, FileRow;
    }

    // One row's indices. A pixel is mostly the colour of the one before it: the last answer is kept. The first unknown colour by Better Continents' order (the south first, then west to east) is noted.
    private static void IndexRow(byte[] rgba, int w, BcSpawnLegend legend, int fileRow, UnknownColour unknown, byte[] put)
    {
        uint last = 0;
        byte lastIndex = 255;
        bool have = false;
        for (int x = 0, o = 0; x < w; x++, o += 4)
        {
            uint packed = (uint)rgba[o] << 24 | (uint)rgba[o + 1] << 16 | (uint)rgba[o + 2] << 8 | rgba[o + 3];
            if (!have || packed != last)
            {
                var c = new BcRgba(rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]);
                lastIndex = legend.IndexOf(c);
                if (lastIndex == 255 && !legend.Lists(c) && (!unknown.Found || fileRow > unknown.FileRow || (fileRow == unknown.FileRow && x < unknown.X)))
                {
                    unknown.Found = true;
                    unknown.Colour = c;
                    unknown.X = x;
                    unknown.FileRow = fileRow;
                }
                last = packed;
                have = true;
            }
            put[x] = lastIndex;
        }
    }

    /// <summary>One line for the log and the tab: the picture, its legend, and what was odd.</summary>
    public string Describe()
    {
        string text = $"{FileName} {Indices.Describe()}, {BcLegends.Describe(Legend)}";
        if (FirstUnknown != null) text += $"; colours the legend does not list read as nothing (first: {FirstUnknown})";
        return text;
    }
}

/// <summary>What one map file of a world gave when it was read: the map (null: none in force), a line for the log and the tab, and a problem to log as a warning.</summary>
public sealed class BcMapResult<T> where T : class
{
    public T? Data;
    public string Text = "";
    public string? Problem;
}

/// <summary>
/// A map of the loaded world that is read on a worker when the world loads (a big picture takes a moment) and used on the main thread: the first use waits for the read. Cleared at a world change; a read
/// that finishes after its world is gone is dropped. Main thread, except the read itself.
/// </summary>
public sealed class BcMapSlot<T> where T : class
{
    private Task<BcMapResult<T>>? pending;
    private BcMapResult<T>? result;
    private int generation;

    /// <summary>Starts reading (<paramref name="load"/> on a worker; it must not touch Unity). <paramref name="ready"/> runs on the main thread at the first use after the read.</summary>
    public void Start(Func<BcMapResult<T>> load, Action<BcMapResult<T>>? ready = null)
    {
        int gen = Interlocked.Increment(ref generation);
        result = null;
        readyAction = ready;
        pending = Task.Run(() =>
        {
            try { return load(); }
            catch (Exception ex) { return new BcMapResult<T> { Text = "could not be read", Problem = ex.Message }; }
        });
        pendingGeneration = gen;
    }

    private Action<BcMapResult<T>>? readyAction;
    private int pendingGeneration;

    /// <summary>Puts a result in force at once (no read, or a read done already).</summary>
    public void Set(BcMapResult<T>? r)
    {
        Interlocked.Increment(ref generation);
        pending = null;
        readyAction = null;
        result = r;
    }

    public void Clear() => Set(null);

    /// <summary>The result, waiting for the read when it is still going (main thread). Null: no map file, or the world has none.</summary>
    public BcMapResult<T>? Result
    {
        get
        {
            Task<BcMapResult<T>>? t = pending;
            if (t == null) return result;
            BcMapResult<T> r;
            try { r = t.Result; }
            catch (Exception ex) { r = new BcMapResult<T> { Text = "could not be read", Problem = ex.Message }; }
            if (pendingGeneration != Volatile.Read(ref generation)) return result;
            pending = null;
            result = r;
            Action<BcMapResult<T>>? ready = readyAction;
            readyAction = null;
            try { ready?.Invoke(r); }
            catch { /* a log line */ }
            return r;
        }
    }

    /// <summary>The map in force (main thread; the first call may wait for the read).</summary>
    public T? Data => Result?.Data;

    /// <summary>Whether a read is still going (the tab says "reading").</summary>
    public bool Reading => pending != null && !pending.IsCompleted;

    /// <summary>The line for the tab without waiting: the result's text, "reading ..." while it is read, "" for none.</summary>
    public string PeekText()
    {
        Task<BcMapResult<T>>? t = pending;
        if (t != null) return t.IsCompleted ? Result?.Text ?? "" : "reading ...";
        return result?.Text ?? "";
    }
}

/// <summary>What a spawn or vegetation map's entry does to one spawner or plant.</summary>
public enum BcMapRule
{
    /// <summary>Nothing: as the game has it.</summary>
    None = 0,
    /// <summary><c>+Name</c>: in every biome here (its biome mask becomes every biome).</summary>
    Enable = 1,
    /// <summary><c>-Name</c>, or <c>none</c> without the name: not here (its biome mask becomes none).</summary>
    Disable = 2,
}

/// <summary>
/// <c>spawnmap.png</c> and <c>spawnmap.txt</c> (Better Continents 10's "Spawnmap File"): one decision per zone, at the position of the zone's spawn controller (the zone's centre), for every spawner of the
/// game's spawn lists except the event spawners: <c>+Creature</c> spawns it in every biome there, <c>-Creature</c> stops it, <c>none</c> stops every spawner not listed bare or with '+' (BetterSpawns applies it
/// to its COPIES of the spawn list; the game's shared spawn data is never changed). Synced to clients: the client that owns a zone spawns its creatures, so every machine reads the same map.
/// Only for worlds created by 0.11.2 or later (<see cref="MapsWorldFlags.BcMaps"/>).
/// </summary>
public sealed class SpawnMapData
{
    public BcIndexedMap Map { get; }
    public SpawnMapData(BcIndexedMap map) { Map = map; }

    /// <summary>Better Continents' <c>ApplySpawnMap</c> for one spawner: <c>HasEnabled</c> gives every biome, then <c>HasDisabled</c> none (the two never both hold).</summary>
    public static BcMapRule Rule(BcSpawnEntry? entry, string? prefabName)
    {
        if (entry == null || prefabName == null) return BcMapRule.None;
        BcMapRule rule = BcMapRule.None;
        if (entry.HasEnabled(prefabName)) rule = BcMapRule.Enable;
        if (entry.HasDisabled(prefabName)) rule = BcMapRule.Disable;
        return rule;
    }

    /// <summary>The biome mask a spawner gets under a rule: every biome for <see cref="BcMapRule.Enable"/> (Better Continents' <c>(Biome)(-1)</c>), none for <see cref="BcMapRule.Disable"/>, its own otherwise.</summary>
    public static int BiomeMask(BcMapRule rule, int own) => rule == BcMapRule.Enable ? -1 : rule == BcMapRule.Disable ? 0 : own;

    /// <summary>
    /// The spawn map of a world from the square its maps cover, its picture (null: none) and its legend's text (null: no legend). <paramref name="allowed"/> is the world's <see cref="MapsWorldFlags.BcMaps"/>.
    /// Pure: bytes in, a map out.
    /// </summary>
    public static BcMapResult<SpawnMapData> Build(MapSquare square, byte[]? pictureBytes, string? legendText, bool allowed)
    {
        var r = new BcMapResult<SpawnMapData>();
        if (pictureBytes == null) return r;
        if (!allowed)
        {
            r.Text = $"{MapFiles.Spawnmap} NOT USED: this world was made before BetterWorlds 0.11.2, so its creatures spawn as they always have";
            return r;
        }
        BcIndexedMap? map = BcIndexedMap.Load(pictureBytes, legendText, square, MapFiles.Spawnmap, out string? problem, "Creatures spawn as the game decides.");
        if (map == null)
        {
            r.Problem = problem ?? $"{MapFiles.Spawnmap} could not be read";
            r.Text = $"{MapFiles.Spawnmap} UNREADABLE: creatures spawn as the game decides";
            return r;
        }
        r.Data = new SpawnMapData(map);
        r.Text = map.Describe() + (legendText == null ? $" (no {MapFiles.SpawnmapLegend}: only white's none)" : "");
        if (map.Legend.StopReason != null) r.Problem = $"{MapFiles.SpawnmapLegend}: {map.Legend.StopReason}";
        else if (map.Legend.Warnings.Count > 0) r.Problem = $"{MapFiles.SpawnmapLegend}: {map.Legend.Warnings[0]} (read as transparent black)";
        return r;
    }
}
