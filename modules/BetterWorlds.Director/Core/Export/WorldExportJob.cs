// Derived from Better Continents 10 (LGPL-2.1): WorldExport.Job (WorldExport.cs): the passes, the bands, the fine heights' bookkeeping, the alt-biome and location maps, the notes and the summary.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterWorlds.Director.Core.AltBiomes;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core.Export;

/// <summary>What an export is doing, shared between the job, the console, the Studio tab and the status box. Written by the job (main thread) and its workers; read anywhere.</summary>
internal sealed class ExportState
{
    private volatile bool cancelRequested;
    private volatile string phase = "Idle";
    private float progress, overall;

    public bool CancelRequested { get => cancelRequested; set => cancelRequested = value; }
    public string Phase { get => phase; set => phase = value ?? ""; }
    /// <summary>0..100 of the current phase.</summary>
    public float Progress { get => Volatile.Read(ref progress); set => Volatile.Write(ref progress, value); }
    /// <summary>0..100 of the whole export.</summary>
    public float Overall { get => Volatile.Read(ref overall); set => Volatile.Write(ref overall, value); }
}

/// <summary>
/// One world export: everything it samples, writes and reports (BC10's <c>WorldExport.Job</c>). Made on the main thread; <see cref="Run"/> is the body of a coroutine the main thread steps once a frame. The
/// sampling runs on worker threads (a band of about two million pixels at a time, each worker taking every n-th row) while the band before it is written by one task per map, so no map is ever whole in
/// memory. Every worker catches what it meets: a failure ends the export, never the game. <see cref="Finish"/> keeps the folder or deletes what was written.
/// </summary>
internal sealed class WorldExportJob
{
    /// <summary>The most alt-biome classes a legend holds (BetterLands' AltLegend.MaxEntries; class bytes, 0 is unplanted).</summary>
    public const int MaxAltClasses = 254;
    /// <summary>The format named in manifest.json.</summary>
    public const string Format = "bw-export/1";
    /// <summary>A normalised forest difference that matters (a forest factor of about 0.0002).</summary>
    private const float ForestTolerance = 1e-4f;
    private const double FineCloseWeight = 0.02;
    /// <summary>The alt-biome colours' distance from one another and from black (BC10: 2 x its 20-unit tolerance).</summary>
    private const int AltColourGap = 2 * AltBiomePalette.Tolerance;

    private readonly IExportWorld W;
    private readonly ExportWorldFacts F;
    private readonly WorldExportOptions O;
    private readonly string Dir;
    private readonly ExportState S;
    private readonly Action<string, bool> say;
    private readonly int Size;
    private readonly float Total, WorldR, TotalR, Sla;
    private readonly bool ZoneBlend;
    /// <summary>What heightmap.cfg says about the edge: null (no key: BetterWorlds' edge), true (BC10's rim drop) or false (no edge).</summary>
    private readonly bool? WriteEdge;
    /// <summary>The world's heights hold BC10's rim drop and the cfg keeps it: the heights before it are stored, so the drop is applied once.</summary>
    private readonly bool UndoDrop;
    private readonly int Workers;
    private readonly float ImportForestScale;
    private readonly string ForestScaleText;
    private readonly bool[] ashBits = new bool[32], mistBits = new bool[32];
    private readonly Stopwatch Clock = Stopwatch.StartNew();
    private readonly DateTime Started;

    // ---- results
    private readonly List<string> Written = new();
    private readonly List<string> Notes = new();
    private readonly List<string> Tracked = new();
    private readonly List<(string Name, string What)> Carried = new();
    private bool CreatedDir, CreatedSources;
    private long ClippedLow, ClippedHigh, RingClipped;
    private float MinMetres = float.NaN, MaxMetres = float.NaN;
    private long LavaCells, MossCells;
    private readonly long[] BiomePixels = new long[32];
    private long UnknownBiomePixels;
    private long ForestClippedLow, ForestClippedHigh;
    private long HeatPixels, HeatClipped, ColdPixels;
    private int AltClassCount, AltRegions, AltForced, AltDropped;
    private bool LocationsFull, LocationsGenerated = true;
    private int LocationCount, LocationWritten, LocationNudged, LocationDropped, LocationOutside, LocationTypes, LocationUnnamed;
    private bool LocationsWritten, AltBiomesWritten, HeatWritten, ColdWritten, ForestWritten, HeightsWritten, BiomesWritten, LayerCarried;
    private int SourcesCopied;
    private int FineBitsWritten;
    private long FinePixels;
    private readonly List<string> EwdNamesWritten = new();

    // ---- progress
    private double totalWeight, doneWeight, curWeight;
    private int rowsDone;
    private int cornerMin, cornerCount;
    private volatile bool workerFailed;
    private Exception? workerFailure;
    private readonly List<ExportPngWriter> writers = new();

    /// <summary>The work item the job waits on, so a cancel or a failure can let it finish before files are deleted.</summary>
    public Task? Pending { get; private set; }

    /// <summary>The folder the job writes.</summary>
    public string Folder => Dir;

    /// <summary>What the export came to, a line each (after <see cref="Finish"/>).</summary>
    public List<string> SummaryLines { get; private set; } = new();

    /// <summary>The files written, relative to the folder, in order (manifest.json last).</summary>
    public IReadOnlyList<string> Files => Written;

    /// <summary>The notes of this export (README.txt's "notes" section and manifest.json's).</summary>
    public IReadOnlyList<string> NoteLines => Notes;

    private bool Stop => S.CancelRequested || workerFailed;

    private double Mpx => (double)Size * Size / 1e6;

    public WorldExportJob(IExportWorld world, WorldExportOptions options, string dir, ExportState state, Action<string, bool> say, DateTime started)
    {
        W = world;
        F = world.Facts;
        O = options.Clone();
        Dir = dir;
        S = state;
        this.say = say;
        Started = started;
        Size = O.Size;
        Total = F.TotalSize;
        WorldR = F.WorldRadius;
        TotalR = F.TotalRadius;
        Sla = WorldExportMath.SeaLevelAdjustment(O.SeaLevel);
        Workers = Math.Max(1, Math.Min(8, Environment.ProcessorCount - 2));
        ZoneBlend = O.ZoneBlend && F.ZonesAre64;
        if (O.ZoneBlend && !F.ZonesAre64 && F.ZoneNote != null) Notes.Add(F.ZoneNote);
        WriteEdge = O.EdgeDropoff ?? (F.Edge == WorldEdgeMode.NoEdge ? false : F.Edge == WorldEdgeMode.BcRimDrop ? true : (bool?)null);
        UndoDrop = WriteEdge == true && F.Edge == WorldEdgeMode.BcRimDrop;
        for (int i = 0; i < 32; i++)
        {
            ExportBiome? b = F.Biomes[i];
            ashBits[i] = b != null && b.AshlandsGround;
            mistBits[i] = b != null && b.MistlandsGround;
        }
        // Forest: the new world scales the game's forest noise by the Forest Scale written into its cfg, so the only unknown per pixel is the forest map. The text is the world's own when it has one,
        // else 0.5 (the game's size), and the encoding uses the scale a world derives from that text (BetterWorlds' ForestLoader: FeatureScaleCurve of the clamped number).
        ForestScaleText = F.ForestScaleText ?? "0.5";
        float setting = float.TryParse(ForestScaleText, NumberStyles.Float, CultureInfo.InvariantCulture, out float s) && MapMath.IsFinite(s) ? MapMath.Clamp(s, 0f, 10f) : 0.5f;
        ImportForestScale = ForestMath.FeatureScaleCurve(setting);
    }

    // ---- the run ---------------------------------------------------------------------------------------------------------------------

    /// <summary>The steps of the export: each yield is one frame of the main thread. Throws (from a step) when it fails, <see cref="OperationCanceledException"/> when it is cancelled.</summary>
    public IEnumerable Run()
    {
        Notes.Add("Only the generated world is exported: player terrain edits, buildings and placed objects are not.");
        Notes.AddRange(F.Notes);
        if (O.PresetAsked) Notes.Add("A New World preset (BC10's 'preset') is not made: BetterWorlds imports the folder itself (Studio > Utilities & Layers > Import, or the Studio's folder drop).");
        PlanWeights();
        say($"World export started: \"{F.WorldName}\" on the {F.Role} -> {Dir} ({O})", false);
        if (!Directory.Exists(Dir))
        {
            Directory.CreateDirectory(Dir);
            CreatedDir = true;
        }
        if (O.NeedsTerrain)
            foreach (object? step in TerrainPass()) yield return step;
        if (O.Biomes)
            foreach (object? step in BiomePass()) yield return step;
        if (O.Forest)
            foreach (object? step in ForestPass()) yield return step;
        if (O.Heat)
            foreach (object? step in HeatPass()) yield return step;
        if (O.Cold)
            foreach (object? step in ColdPass()) yield return step;
        if (O.AltBiomes)
            foreach (object? step in AltBiomePass()) yield return step;
        if (O.Locations)
            foreach (object? step in LocationPass()) yield return step;
        if (O.Sources)
            foreach (object? step in SourcesPass()) yield return step;
        foreach (object? step in TextPass()) yield return step;
    }

    // ---- progress --------------------------------------------------------------------------------------------------------------------

    private double Wt(double perMegapixel, double fixedPart = 0) => fixedPart + perMegapixel * Mpx;

    private void PlanWeights()
    {
        double t = 0.05;
        if (O.NeedsTerrain)
            t += (ZoneBlend ? 0.1 : 0) + Wt(3.0) + (O.Heightmap ? Wt(0.5) : 0) + (O.FineBits > 0 ? Wt(0.15) + FineCloseWeight : 0) + (O.Lava ? Wt(0.15) : 0) + (O.Moss ? Wt(0.15) : 0) + (O.Paint ? Wt(0.3) : 0);
        if (O.Biomes) t += Wt(1.3);
        if (O.Forest) t += Wt(1.1);
        if (O.Heat) t += Wt(0.5);
        if (O.Cold) t += Wt(0.3);
        if (O.AltBiomes) t += Wt(0.5, 0.05);
        if (O.Locations) t += Wt(0.25, 0.1);
        if (O.Sources) t += 0.5;
        totalWeight = t;
    }

    private void Begin(string phase, double weight)
    {
        // A cancel between phases stops here, before the next phase starts any work.
        if (S.CancelRequested) throw new OperationCanceledException();
        S.Phase = phase;
        S.Progress = 0f;
        curWeight = weight;
        UpdateOverall();
    }

    private void Done()
    {
        doneWeight += curWeight;
        curWeight = 0;
        S.Progress = 100f;
        UpdateOverall();
    }

    private void Skip(double weight)
    {
        doneWeight += weight;
        UpdateOverall();
    }

    private void UpdateOverall() => S.Overall = (float)Math.Min(100.0, 100.0 * (doneWeight + curWeight * S.Progress / 100.0) / Math.Max(1e-9, totalWeight));

    // The world must stay loaded: its generator and every patch are what the workers sample.
    private void CheckWorld()
    {
        if (!W.StillLoaded()) throw new InvalidOperationException("the world was unloaded during the export");
    }

    // Waits for background work, one frame at a time, publishing its progress. Throws when it failed, when the world went away (unless the work needs only the files), or when the export was cancelled.
    private IEnumerable Await(Task task, Func<float> progress, bool needsWorld = true)
    {
        Pending = task;
        while (!task.IsCompleted)
        {
            S.Progress = Mathf.Clamp(progress(), 0f, 100f);
            UpdateOverall();
            if (needsWorld) CheckWorld();
            yield return null;
        }
        Pending = null;
        if (task.IsFaulted)
        {
            Exception? inner = task.Exception?.GetBaseException();
            throw new InvalidOperationException(inner?.Message ?? "a worker failed", inner);
        }
        if (workerFailed) throw new InvalidOperationException(workerFailure?.Message ?? "a worker failed", workerFailure);
        if (S.CancelRequested) throw new OperationCanceledException();
        Done();
    }

    private Func<float> RowProgress(int rows) => () => 100f * Volatile.Read(ref rowsDone) / Math.Max(1, rows);

    // ---- threads ---------------------------------------------------------------------------------------------------------------------

    // A task on a thread of its own, not the pool's: these wait for each other (a band waits for its workers and for the band before it), and a small pool would starve them.
    private static Task OwnThread(Action work) => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// Runs <paramref name="body"/>(w) for w = 0..workers-1 at once, on threads of their own (w = 0 on the calling thread), and returns when all are done. Each thread samples as the terrain builder does
    /// (a near tile, without the baked layer's ground: <see cref="IExportWorld.BeginSampling"/>). Nothing escapes a worker: the first exception is kept, stops the others at their next row, and fails the export when its task is awaited.
    /// </summary>
    private void RunWorkers(int workers, Action<int> body)
    {
        void One(int w)
        {
            try
            {
                using IDisposable? sampling = W.BeginSampling();
                body(w);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref workerFailure, ex, null);
                workerFailed = true;
            }
        }
        if (workers <= 1)
        {
            One(0);
            return;
        }
        var threads = new Thread[workers - 1];
        for (int w = 1; w < workers; w++)
        {
            int k = w;
            threads[w - 1] = new Thread(() => One(k)) { IsBackground = true, Name = "BetterWorlds export " + k };
            threads[w - 1].Start();
        }
        One(0);
        foreach (Thread t in threads) t.Join();
    }

    // Rows 0..rows-1 on the workers, interleaved (worker w takes rows w, w + n, ...) so the costly rows spread evenly. Every row checks the stop flag.
    private Task RunRows(int rows, Action<int> body)
    {
        rowsDone = 0;
        int workers = Math.Max(1, Math.Min(Workers, rows));
        return OwnThread(() => RunWorkers(workers, w =>
        {
            for (int r = w; r < rows; r += workers)
            {
                if (Stop) return;
                body(r);
                Interlocked.Increment(ref rowsDone);
            }
        }));
    }

    // ---- bands: sampling and writing at once ------------------------------------------------------------------------------------------

    // One PNG, written while it is sampled.
    private sealed class Output
    {
        public readonly string Relative;
        public readonly ExportPngWriter Writer;
        public Output(string relative, ExportPngWriter writer)
        {
            Relative = relative;
            Writer = writer;
        }
        public int RowBytes => Writer.RowBytes;
    }

    private Output Open(string relative, int channels, int bits, string? textKeyword = null, string? text = null)
    {
        string path = Path.Combine(Dir, relative);
        Tracked.Add(path);
        var writer = new ExportPngWriter(path, Size, Size, channels, bits, textKeyword, text);
        lock (writers) writers.Add(writer);
        return new Output(relative, writer);
    }

    // Rows of a band: about two million pixels, so the bands of every map at once come to some 14 MB (a colour map has 3 bytes a pixel) whatever the size.
    private int BandRows => Math.Max(1, Math.Min(Size, (1 << 21) / Size));

    private static void Put16(byte[] buffer, int at, ushort value)
    {
        buffer[at] = (byte)(value >> 8);
        buffer[at + 1] = (byte)value;
    }

    private static void PutRgb(byte[] buffer, int at, int rgb)
    {
        buffer[at] = (byte)(rgb >> 16);
        buffer[at + 1] = (byte)(rgb >> 8);
        buffer[at + 2] = (byte)rgb;
    }

    /// <summary>
    /// Samples file rows 0..rows-1 band by band on the workers while the band before is written, one task per output. <paramref name="sample"/>(row, buffers, rowInBand) fills that row of every output's band
    /// buffer (a pixel it does not set must be cleared: the buffers are reused). With <paramref name="lookAhead"/>, that many rows after the band are sampled too (into rows count.. of the buffers, never
    /// written), and <paramref name="finish"/>(first, count, extra, buffers) runs once the band is sampled, before it is written. The outputs are left open for the caller to complete, unless the run failed or
    /// was cancelled, which closes and deletes them.
    /// </summary>
    private Task RunBands(int rows, Output[] outputs, Action<int, byte[][], int> sample, int lookAhead = 0, Action<int, int, int, byte[][]>? finish = null)
    {
        rowsDone = 0;
        return OwnThread(() =>
        {
            int bandRows = Math.Min(BandRows, rows);
            int workers = Math.Max(1, Math.Min(Workers, bandRows));
            var sets = new byte[2][][];
            for (int s = 0; s < 2; s++) sets[s] = outputs.Select(o => new byte[(bandRows + lookAhead) * o.RowBytes]).ToArray();
            Task? writing = null;
            bool finished = false;
            try
            {
                for (int start = 0, set = 0; start < rows && !Stop; start += bandRows, set ^= 1)
                {
                    int first = start, count = Math.Min(bandRows, rows - start);
                    int extra = Math.Min(lookAhead, rows - (first + count));
                    byte[][] buffers = sets[set];
                    RunWorkers(workers, w =>
                    {
                        for (int r = w; r < count + extra; r += workers)
                        {
                            if (Stop) return;
                            sample(first + r, buffers, r);
                            if (r < count) Interlocked.Increment(ref rowsDone);
                        }
                    });
                    if (finish != null && !Stop) finish(first, count, extra, buffers);
                    // The band before this one is written (in order, and its buffers free) before this one goes out.
                    writing?.Wait();
                    if (Stop) break;
                    writing = OwnThread(() =>
                    {
                        if (outputs.Length == 1) outputs[0].Writer.WriteRows(buffers[0], 0, count);
                        else Task.WaitAll(outputs.Select((o, k) => OwnThread(() => o.Writer.WriteRows(buffers[k], 0, count))).ToArray());
                    });
                }
                writing?.Wait();
                finished = !Stop;
            }
            finally
            {
                if (!finished)
                {
                    try { writing?.Wait(); } catch (Exception) { /* the failure that matters is the one being thrown */ }
                    foreach (Output o in outputs) o.Writer.Dispose();
                }
            }
        });
    }

    // Samples and writes the outputs as one phase.
    private IEnumerable SampleAndWrite(string phase, double weight, int rows, Output[] outputs, Action<int, byte[][], int> sample, int lookAhead = 0, Action<int, int, int, byte[][]>? finish = null)
    {
        Begin(phase, weight);
        foreach (object? step in Await(RunBands(rows, outputs, sample, lookAhead, finish), RowProgress(rows))) yield return step;
    }

    // The map is whole: its file gets its name, and the manifest lists it.
    private void Complete(Output output)
    {
        output.Writer.Complete();
        Written.Add(output.Relative.Replace('\\', '/'));
    }

    // A text file beside the maps (legends), small enough to write on the main thread.
    private void WriteTextFile(string relative, IEnumerable<string> lines)
    {
        string path = Path.Combine(Dir, relative);
        Tracked.Add(path);
        ExportText.WriteLines(path, lines);
        Written.Add(relative);
    }

    private void WriteTextFile(string relative, string text)
    {
        string path = Path.Combine(Dir, relative);
        Tracked.Add(path);
        ExportText.Write(path, text);
        Written.Add(relative);
    }

    // ---- terrain: heights, fine heights, lava, moss, paint ------------------------------------------------------------------------------

    private struct TerrainRowStats
    {
        public long Low, High, Ring;
        public float Min, Max;
        public int LavaCells, MossCells;
    }

    private IEnumerable TerrainPass()
    {
        int n = Size;
        var outputs = new List<Output>();
        int hi = -1, fi = -1, li = -1, mi = -1, pi = -1;
        Output? heights = null, fineOut = null, lava = null, moss = null, paint = null;
        if (O.Heightmap)
        {
            heights = Open("heightmap.png", 1, 16, WorldExportMath.RecordKeyword, WorldExportMath.HeightmapRecordText(O.HeightmapAmount, O.SeaLevel));
            hi = outputs.Count;
            outputs.Add(heights);
        }
        // The fine heights beside it, from the same heights in the same bands. Its record names the CRC-32 of the finished heightmap.png, so it is completed after that file is (FineFiles).
        FineBands? fine = null;
        if (O.FineBits > 0)
        {
            fineOut = Open(MapFiles.HeightmapFine, 1, 8);
            fi = outputs.Count;
            outputs.Add(fineOut);
            fine = new FineBands(n, O.FineBits, Math.Min(BandRows, n), Workers);
        }
        if (O.Lava) { lava = Open(MapFiles.Lavamap, 1, 8); li = outputs.Count; outputs.Add(lava); }
        if (O.Moss) { moss = Open(MapFiles.Mossmap, 1, 8); mi = outputs.Count; outputs.Add(moss); }
        if (O.Paint) { paint = Open(MapFiles.Paintmap, 3, 8); pi = outputs.Count; outputs.Add(paint); }
        var stats = new TerrainRowStats[n];

        Heightmap.Biome[]? corners = null;
        if (ZoneBlend)
        {
            cornerMin = WorldExportMath.ZoneIndex(WorldExportMath.PixelToWorld(0, n, Total));
            cornerCount = WorldExportMath.ZoneIndex(WorldExportMath.PixelToWorld(n - 1, n, Total)) + 2 - cornerMin;
            corners = new Heightmap.Biome[cornerCount * cornerCount];
            Heightmap.Biome[] grid = corners;
            Begin("Sampling zone corners", 0.1);
            foreach (object? step in Await(RunRows(cornerCount, r => CornerRow(r, grid)), RowProgress(cornerCount))) yield return step;
        }

        Heightmap.Biome[]? blend = corners;
        foreach (object? step in SampleAndWrite(O.Heightmap ? "Sampling heights" : "Sampling terrain masks",
                     Wt(3.0) + (O.Heightmap ? Wt(0.5) : 0) + (fine != null ? Wt(0.15) : 0) + (O.Lava ? Wt(0.15) : 0) + (O.Moss ? Wt(0.15) : 0) + (O.Paint ? Wt(0.3) : 0), n, outputs.ToArray(),
                     (row, buffers, r) => TerrainRow(row, r, blend, hi < 0 ? null : buffers[hi], li < 0 ? null : buffers[li], mi < 0 ? null : buffers[mi], pi < 0 ? null : buffers[pi], stats,
                         fi < 0 ? null : buffers[fi], fine),
                     lookAhead: fine == null ? 0 : 1,
                     finish: fine == null ? null : (first, count, extra, buffers) => fine.Finish(buffers[fi], first, count, extra, () => Stop)))
            yield return step;

        foreach (TerrainRowStats s in stats)
        {
            ClippedLow += s.Low;
            ClippedHigh += s.High;
            RingClipped += s.Ring;
            LavaCells += s.LavaCells;
            MossCells += s.MossCells;
            if (s.Min <= s.Max)
            {
                MinMetres = float.IsNaN(MinMetres) ? s.Min : Math.Min(MinMetres, s.Min);
                MaxMetres = float.IsNaN(MaxMetres) ? s.Max : Math.Max(MaxMetres, s.Max);
            }
        }

        if (heights != null)
        {
            Complete(heights);
            HeightsWritten = true;
            float floor = WorldExportMath.ValueToMetres(0f, O.HeightmapAmount, O.SeaLevel), ceiling = WorldExportMath.ValueToMetres(1f, O.HeightmapAmount, O.SeaLevel);
            if (ClippedLow > 0 || ClippedHigh > 0)
                Notes.Add($"Heights: {ClippedLow} pixel(s) below {Inv(floor)} m and {ClippedHigh} above {Inv(ceiling)} m inside the world were clipped; "
                          + "export again with a larger heightmap amount (and a matching sea level) to keep them.");
            if (RingClipped > 0)
                Notes.Add($"Heights: {RingClipped} pixel(s) in the edge ring between {Inv(WorldR)} m and {Inv(TotalR)} m were clipped (the world edge falls away there).");
            if (fineOut != null)
                foreach (object? step in FineFiles(fineOut, fine!)) yield return step;
        }
        if (lava != null)
        {
            if (LavaCells > 0) Complete(lava);
            else
            {
                lava.Writer.Dispose();
                Notes.Add("No Ashlands ground on this map, so there is no lava map.");
            }
        }
        if (moss != null)
        {
            if (MossCells > 0) Complete(moss);
            else
            {
                moss.Writer.Dispose();
                Notes.Add("No Mistlands ground on this map, so there is no moss map.");
            }
        }
        if (paint != null)
        {
            Complete(paint);
            // No colour mappings: every pixel is its own mask colour (the game keeps its own alpha: lava and moss). No colon in these lines: a line with exactly one is a mapping.
            WriteTextFile(MapFiles.PaintmapLegend, new[]
            {
                "# The paint map needs no colour list. Every pixel of paintmap.png is used as the ground paint as it is",
                "# (red, green and blue of the terrain mask), and the game keeps its own alpha (lava and moss).",
            });
        }
    }

    // The fine file is whole after heightmap.png is: its record names that file's CRC-32. A fine file whose every byte is 0 changes nothing and is not kept.
    private IEnumerable FineFiles(Output output, FineBands fine)
    {
        int bits = FineHeights.BitsUsed(fine.Or);
        if (bits == 0)
        {
            output.Writer.Dispose();
            Skip(FineCloseWeight);
            Notes.Add("Heights: no pixel needs fine heights (the ground is under water, steeper than a grey step a pixel, or on a whole grey step), so there is no heightmap-fine.png.");
            yield break;
        }
        Begin("Writing heightmap-fine.png", FineCloseWeight);
        string heightmapPath = Path.Combine(Dir, "heightmap.png");
        Task task = Task.Run(() =>
        {
            uint crc = ExportPngWriter.FileCrc32(heightmapPath);
            output.Writer.Complete(WorldExportMath.RecordKeyword, WorldExportMath.FineRecordText(bits, crc));
        });
        foreach (object? step in Await(task, () => 50f, needsWorld: false)) yield return step;
        Written.Add(output.Relative.Replace('\\', '/'));
        FineBitsWritten = bits;
        FinePixels = fine.Pixels;
        double greyStep = WorldExportMath.GreyStepMetres(O.HeightmapAmount);
        Notes.Add($"Heights: heightmap-fine.png refines heightmap.png from steps of {WorldExportMath.LengthText(greyStep)} to {WorldExportMath.LengthText(greyStep / (1 << bits))} on {FineCoverage()}; "
                  + "under water and where the ground rises a whole step or more between neighbouring pixels they stay at the heightmap's own steps.");
        if (O.FineHeights != FineHeightsMode.Auto && WorldExportMath.AutoFineBits(O.HeightmapAmount) == 0)
            Notes.Add($"Heights: at Heightmap Amount {Inv(O.HeightmapAmount)} one step of heightmap.png is already {WorldExportMath.LengthText(greyStep)}, so heightmap-fine.png adds nothing worth its size "
                      + "(fine=auto leaves it out below a Heightmap Amount of about 4.9).");
    }

    private string FineCoverage()
    {
        double share = 100.0 * FinePixels / ((double)Size * Size);
        return share >= 0.1 ? $"{share:0.#}% of the pixels" : $"{FinePixels} pixel(s)";
    }

    private void CornerRow(int r, Heightmap.Biome[] corners)
    {
        float z = (cornerMin + r) * 64f - 32f;
        for (int c = 0; c < cornerCount; c++) corners[r * cornerCount + c] = W.GetBiome((cornerMin + c) * 64f - 32f, z);
    }

    private bool AshlandsGround(Heightmap.Biome b)
    {
        int i = ExportWorldFacts.BitIndex(b);
        return i >= 0 ? ashBits[i] : b == Heightmap.Biome.AshLands;
    }

    private bool MistlandsGround(Heightmap.Biome b)
    {
        int i = ExportWorldFacts.BitIndex(b);
        return i >= 0 ? mistBits[i] : b == Heightmap.Biome.Mistlands;
    }

    /// <summary>
    /// One file row of the terrain. With the zone blend this is <c>HeightmapBuilder.Build</c>'s (non-LOD) path evaluated at the pixel: the zone's four corner biomes, each corner's height formula at the point,
    /// blended with a smoothstep across the zone (the same <c>DUtils</c> calls, so equal inputs give bit-equal heights), and the ground mask blended the same way. The bytes go to row
    /// <paramref name="rowInBand"/> of the band buffers: 16-bit grey big endian (heights), 8-bit grey (lava, moss, fine), RGB (paint).
    /// </summary>
    private void TerrainRow(int fileRow, int rowInBand, Heightmap.Biome[]? corners, byte[]? heights, byte[]? lava, byte[]? moss, byte[]? paint, TerrainRowStats[] stats, byte[]? fineBytes, FineBands? fine)
    {
        int n = Size;
        float wz = WorldExportMath.FileRowToWorldZ(fileRow, n, Total);
        int zz = WorldExportMath.ZoneIndex(wz);
        float tz = DUtils.SmoothStep(0f, 1f, (float)(((double)wz - (zz * 64f - 32f)) / 64.0));
        int cz = zz - cornerMin;
        var st = new TerrainRowStats { Min = float.MaxValue, Max = float.MinValue };
        for (int col = 0; col < n; col++)
        {
            float wx = WorldExportMath.PixelToWorld(col, n, Total);
            float h;
            Color mask;
            bool hasAsh, hasMist;
            float ashA = 0f, mistA = 0f;
            if (corners != null)
            {
                int zx = WorldExportMath.ZoneIndex(wx);
                int i0 = cz * cornerCount + (zx - cornerMin);
                Heightmap.Biome b00 = corners[i0], b10 = corners[i0 + 1], b01 = corners[i0 + cornerCount], b11 = corners[i0 + cornerCount + 1];
                if (b01 == b00 && b10 == b00 && b11 == b00)
                {
                    h = W.GetBiomeHeight(b00, wx, wz, out mask);
                    hasAsh = AshlandsGround(b00);
                    hasMist = MistlandsGround(b00);
                    ashA = mistA = mask.a;
                }
                else
                {
                    float tx = DUtils.SmoothStep(0f, 1f, (float)(((double)wx - (zx * 64f - 32f)) / 64.0));
                    // Each distinct corner biome once: GetBiomeHeight is a pure function of (biome, x, z).
                    float h00 = W.GetBiomeHeight(b00, wx, wz, out Color m00);
                    float h10, h01, h11;
                    Color m10, m01, m11;
                    if (b10 == b00) { h10 = h00; m10 = m00; }
                    else h10 = W.GetBiomeHeight(b10, wx, wz, out m10);
                    if (b01 == b00) { h01 = h00; m01 = m00; }
                    else if (b01 == b10) { h01 = h10; m01 = m10; }
                    else h01 = W.GetBiomeHeight(b01, wx, wz, out m01);
                    if (b11 == b00) { h11 = h00; m11 = m00; }
                    else if (b11 == b10) { h11 = h10; m11 = m10; }
                    else if (b11 == b01) { h11 = h01; m11 = m01; }
                    else h11 = W.GetBiomeHeight(b11, wx, wz, out m11);
                    h = DUtils.Lerp(DUtils.Lerp(h00, h10, tx), DUtils.Lerp(h01, h11, tx), tz);
                    mask = Color.Lerp(Color.Lerp(m00, m10, tx), Color.Lerp(m01, m11, tx), tz);
                    // The lava and moss maps replace the alpha of the Ashlands / Mistlands corners before the blend, so they hold those corners' own alpha.
                    hasAsh = true;
                    if (AshlandsGround(b00)) ashA = m00.a;
                    else if (AshlandsGround(b10)) ashA = m10.a;
                    else if (AshlandsGround(b01)) ashA = m01.a;
                    else if (AshlandsGround(b11)) ashA = m11.a;
                    else hasAsh = false;
                    hasMist = true;
                    if (MistlandsGround(b00)) mistA = m00.a;
                    else if (MistlandsGround(b10)) mistA = m10.a;
                    else if (MistlandsGround(b01)) mistA = m01.a;
                    else if (MistlandsGround(b11)) mistA = m11.a;
                    else hasMist = false;
                }
            }
            else
            {
                Heightmap.Biome biome = W.GetBiome(wx, wz);
                h = W.GetBiomeHeight(biome, wx, wz, out mask);
                hasAsh = AshlandsGround(biome);
                hasMist = MistlandsGround(biome);
                ashA = mistA = mask.a;
            }

            int i = rowInBand * n + col;
            if (heights != null)
            {
                float fh = h / WorldExportMath.HeightScale;
                float d = Mathf.Sqrt(wx * wx + wz * wz);
                bool inside = d <= WorldR;
                // The world's heights have BC10's rim drop and the cfg keeps it: store the height before it, so the new world lands on the sampled height. Past the total radius the drop wins whatever.
                if (UndoDrop && !inside) WorldExportMath.TryUndoEdgeDropoff(fh, d, WorldR, TotalR, out fh);
                float v = WorldExportMath.BaseToValue(fh, Sla, O.HeightmapAmount);
                ushort grey = WorldExportMath.ValueToUShort(v, out int clip);
                Put16(heights, 2 * i, grey);
                // The same height again in double for the fine byte; under water means the height the world has there (before any drop-off was undone), below the game's 30 m.
                fine?.Pixel(fineBytes!, rowInBand, col, WorldExportMath.FineX(fh, Sla, O.HeightmapAmount), grey, h < WorldExportMath.WaterLevel);
                if (inside)
                {
                    if (clip < 0) st.Low++;
                    else if (clip > 0) st.High++;
                    if (h < st.Min) st.Min = h;
                    if (h > st.Max) st.Max = h;
                }
                else if (d <= TotalR && clip != 0) st.Ring++;
            }
            if (lava != null)
            {
                lava[i] = hasAsh ? WorldExportMath.ValueToByte(ashA) : (byte)0;
                if (hasAsh) st.LavaCells++;
            }
            if (moss != null)
            {
                moss[i] = hasMist ? WorldExportMath.ValueToByte(mistA) : (byte)0;
                if (hasMist) st.MossCells++;
            }
            if (paint != null)
            {
                paint[3 * i] = WorldExportMath.ValueToByte(mask.r);
                paint[3 * i + 1] = WorldExportMath.ValueToByte(mask.g);
                paint[3 * i + 2] = WorldExportMath.ValueToByte(mask.b);
            }
        }
        stats[fileRow] = st;
    }

    /// <summary>
    /// The fine heights of the terrain pass, a band of rows at a time (BC10's <c>FineBands</c>): <see cref="Pixel"/> stores a pixel's fine byte and its true height in 1/256 of a grey step; <see cref="Finish"/>
    /// then zeroes the fine byte where the true heights rise a whole grey step or more to any of the four neighbours (the extra bits cannot be seen there and would only cost space). The rule needs the row
    /// above a band (the last row of the band before, kept) and the row below (sampled as one row of look-ahead), so the bytes come out the same whatever the band size.
    /// </summary>
    internal sealed class FineBands
    {
        public const int SteepUnits = 256;
        public readonly int Size, Bits;
        private readonly int workers;
        private readonly int[] units;
        private bool haveAbove;
        private readonly byte[] rowOr;
        private readonly int[] rowFine;

        public FineBands(int size, int bits, int bandRows, int workers)
        {
            Size = size;
            Bits = bits;
            this.workers = Math.Max(1, workers);
            units = new int[(bandRows + 2) * size];
            rowOr = new byte[size];
            rowFine = new int[size];
        }

        /// <summary>The OR of every fine byte (after the last band): 0 means the file would change nothing.</summary>
        public int Or
        {
            get
            {
                int or = 0;
                foreach (byte b in rowOr) or |= b;
                return or;
            }
        }

        /// <summary>How many pixels have a fine byte that is not 0.</summary>
        public long Pixels
        {
            get
            {
                long sum = 0;
                foreach (int k in rowFine) sum += k;
                return sum;
            }
        }

        /// <summary>The pixel at <paramref name="col"/> of row <paramref name="rowInBand"/>: height x in grey steps, the grey value c written for it, under water or not.</summary>
        public void Pixel(byte[] fine, int rowInBand, int col, double x, int c, bool underWater)
        {
            fine[rowInBand * Size + col] = underWater ? (byte)0 : unchecked((byte)WorldExportMath.FineOffset(x, c, Bits));
            units[(rowInBand + 1) * Size + col] = WorldExportMath.FineUnits(x);
        }

        /// <summary>The band is sampled: the steep-ground rule, the row kept for the band below, the counts. <paramref name="extra"/> is 1 when the row below the band was sampled too.</summary>
        public void Finish(byte[] fine, int first, int count, int extra, Func<bool>? cancelled = null)
        {
            int w = Math.Min(workers, Math.Max(1, count));
            var threads = new List<Thread>();
            Exception? failure = null;
            for (int k = 1; k < w; k++)
            {
                int kk = k;
                var t = new Thread(() =>
                {
                    try { Rows(fine, first, count, extra, kk, w, cancelled); }
                    catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
                }) { IsBackground = true };
                threads.Add(t);
                t.Start();
            }
            try { Rows(fine, first, count, extra, 0, w, cancelled); }
            catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
            foreach (Thread t in threads) t.Join();
            if (failure != null) throw new InvalidOperationException("the fine heights failed: " + failure.Message, failure);
            // The last row of this band is the row above the next.
            if (count > 0) Array.Copy(units, count * Size, units, 0, Size);
            haveAbove = count > 0;
        }

        private void Rows(byte[] fine, int first, int count, int extra, int k, int w, Func<bool>? cancelled)
        {
            for (int r = k; r < count; r += w)
            {
                if (cancelled != null && cancelled()) return;
                FinishRow(fine, first, r, count, extra > 0);
            }
        }

        private void FinishRow(byte[] fine, int first, int r, int count, bool below)
        {
            int n = Size, at = r * n;
            int row = (r + 1) * n, up = r * n, down = (r + 2) * n;
            bool hasUp = r > 0 || haveAbove, hasDown = r + 1 < count || below;
            byte or = 0;
            int kept = 0;
            for (int col = 0; col < n; col++)
            {
                byte f = fine[at + col];
                if (f == 0) continue;
                int u = units[row + col];
                bool steep = (col > 0 && Math.Abs(u - units[row + col - 1]) >= SteepUnits)
                             || (col + 1 < n && Math.Abs(u - units[row + col + 1]) >= SteepUnits)
                             || (hasUp && Math.Abs(u - units[up + col]) >= SteepUnits)
                             || (hasDown && Math.Abs(u - units[down + col]) >= SteepUnits);
                if (steep) fine[at + col] = 0;
                else
                {
                    or |= f;
                    kept++;
                }
            }
            rowOr[first + r] = or;
            rowFine[first + r] = kept;
        }
    }

    // ---- biomes ------------------------------------------------------------------------------------------------------------------------

    private IEnumerable BiomePass()
    {
        int n = Size;
        var colours = new int[32];
        for (int i = 0; i < 32; i++) colours[i] = F.Biomes[i]?.Rgb ?? -1;
        Output output = Open("biomemap.png", 3, 8);
        foreach (object? step in SampleAndWrite("Sampling biomes", Wt(1.3), n, new[] { output }, (row, buffers, r) =>
                 {
                     byte[] buffer = buffers[0];
                     var local = new long[32];
                     long unknown = 0;
                     float wz = WorldExportMath.FileRowToWorldZ(row, n, Total);
                     for (int col = 0; col < n; col++)
                     {
                         Heightmap.Biome biome = W.GetBiome(WorldExportMath.PixelToWorld(col, n, Total), wz);
                         int k = ExportWorldFacts.BitIndex(biome);
                         int rgb = k >= 0 ? colours[k] : -1;
                         if (rgb < 0)
                         {
                             // Black: no opinion (the game decides there in the new world).
                             PutRgb(buffer, 3 * (r * n + col), 0);
                             if (biome != Heightmap.Biome.None) unknown++;
                             continue;
                         }
                         PutRgb(buffer, 3 * (r * n + col), rgb);
                         local[k]++;
                     }
                     for (int k = 0; k < 32; k++)
                         if (local[k] != 0) Interlocked.Add(ref BiomePixels[k], local[k]);
                     if (unknown != 0) Interlocked.Add(ref UnknownBiomePixels, unknown);
                 }))
            yield return step;
        if (UnknownBiomePixels > 0)
            Notes.Add($"Biomes: {UnknownBiomePixels} pixel(s) had a biome the biome map cannot name (another mod, or an Expand World Data biome without a name) and were left black: the game decides there.");
        Complete(output);
        BiomesWritten = true;
        // The Expand World Data biomes this map uses, by name (biomemap_names.json, CONTRACT 0.11.2 format 3): only when there is one.
        var entries = new List<EwdBiomeLegend.Entry>();
        for (int k = 0; k < 32; k++)
        {
            ExportBiome? b = F.Biomes[k];
            if (b == null || !b.Ewd || b.Rgb < 0 || BiomePixels[k] == 0) continue;
            entries.Add(new EwdBiomeLegend.Entry(b.Rgb, b.Name));
            EwdNamesWritten.Add(b.Name);
        }
        if (entries.Count > 0)
        {
            WriteTextFile(EwdBiomeLegend.FileName, EwdBiomeLegend.ToJson(entries));
            Notes.Add($"Biomes: biomemap_names.json names the Expand World Data biome(s) the map paints ({string.Join(", ", EwdNamesWritten)}); a world made from the folder needs Expand World Data with the same biomes.");
        }
    }

    // ---- forest ------------------------------------------------------------------------------------------------------------------------

    private IEnumerable ForestPass()
    {
        int n = Size;
        long low = 0, high = 0;
        float importScale = ImportForestScale;
        bool exact = O.ForestExact;
        Output output = Open(MapFiles.Forestmap, 1, 16);
        foreach (object? step in SampleAndWrite("Sampling forest", Wt(1.1), n, new[] { output }, (row, buffers, r) =>
                 {
                     byte[] buffer = buffers[0];
                     long rowLow = 0, rowHigh = 0;
                     float wz = WorldExportMath.FileRowToWorldZ(row, n, Total);
                     for (int col = 0; col < n; col++)
                     {
                         float wx = WorldExportMath.PixelToWorld(col, n, Total);
                         // What vegetation reads in this world (its forest map and keys included), and what the game's own noise gives the new world at this point.
                         float target = W.ForestFactor(wx, wz);
                         float game = W.GameForest(wx, wz, importScale);
                         float f = exact ? WorldExportMath.ForestMapExact(target, game) : WorldExportMath.ForestMapAdditive(target, game);
                         Put16(buffer, 2 * (r * n + col), WorldExportMath.ValueToUShort(f, out _));
                         // Counted only past a real difference: the new world's scale is a float step off this one's, so a plain world lands a hair either side of 0 everywhere.
                         if (f < -ForestTolerance) rowLow++;
                         else if (f > 1f + ForestTolerance) rowHigh++;
                     }
                     if (rowLow != 0) Interlocked.Add(ref low, rowLow);
                     if (rowHigh != 0) Interlocked.Add(ref high, rowHigh);
                 }))
            yield return step;
        ForestClippedLow = low;
        ForestClippedHigh = high;
        if (low > 0)
            Notes.Add($"Forest: {low} pixel(s) have less forest than the game's own noise gives there, which the additive encoding cannot store; they come back at the game's density. "
                      + "Export with forest=exact to keep them.");
        Complete(output);
        ForestWritten = true;
    }

    // ---- heat and cold -----------------------------------------------------------------------------------------------------------------

    private IEnumerable HeatPass()
    {
        int n = Size;
        long hot = 0, clipped = 0;
        float scale = O.HeatScale;
        float totalR2 = TotalR * TotalR;
        Output output = Open(MapFiles.Heatmap, 1, 16);
        foreach (object? step in SampleAndWrite("Sampling heat", Wt(0.5), n, new[] { output }, (row, buffers, r) =>
                 {
                     byte[] buffer = buffers[0];
                     long rowHot = 0, rowClipped = 0;
                     float wz = WorldExportMath.FileRowToWorldZ(row, n, Total);
                     for (int col = 0; col < n; col++)
                     {
                         float wx = WorldExportMath.PixelToWorld(col, n, Total);
                         bool ashlands = W.IsAshlands(wx, wz);
                         float v = ashlands ? WorldExportMath.HeatToValue(true, W.AshlandsGradient(wx, wz), scale) : 0f;
                         ushort p = WorldExportMath.ValueToUShort(v, out int clip);
                         Put16(buffer, 2 * (r * n + col), p);
                         if (p > 0) rowHot++;
                         // The map square's corners lie past the world, where the gradient keeps climbing.
                         if (clip > 0 && wx * wx + wz * wz <= totalR2) rowClipped++;
                     }
                     if (rowHot != 0) Interlocked.Add(ref hot, rowHot);
                     if (rowClipped != 0) Interlocked.Add(ref clipped, rowClipped);
                 }))
            yield return step;
        HeatPixels = hot;
        HeatClipped = clipped;
        if (clipped > 0)
            Notes.Add($"Heat: {clipped} pixel(s) inside the world were hotter than the heat scale ({Inv(O.HeatScale)}) and were clipped to it; export with a larger heatscale to keep them.");
        Complete(output);
        HeatWritten = true;
    }

    private IEnumerable ColdPass()
    {
        int n = Size;
        long cold = 0;
        Output output = Open(MapFiles.Coldmap, 1, 8);
        foreach (object? step in SampleAndWrite("Sampling cold", Wt(0.3), n, new[] { output }, (row, buffers, r) =>
                 {
                     byte[] buffer = buffers[0];
                     long rowCold = 0;
                     float wz = WorldExportMath.FileRowToWorldZ(row, n, Total);
                     for (int col = 0; col < n; col++)
                     {
                         bool north = W.IsDeepnorth(WorldExportMath.PixelToWorld(col, n, Total), wz);
                         buffer[r * n + col] = north ? (byte)255 : (byte)0;
                         if (north) rowCold++;
                     }
                     if (rowCold != 0) Interlocked.Add(ref cold, rowCold);
                 }))
            yield return step;
        ColdPixels = cold;
        Complete(output);
        ColdWritten = true;
    }

    // ---- alt biomes --------------------------------------------------------------------------------------------------------------------

    private sealed class AltClass
    {
        public string Key = "";
        public List<string> Names = new();
        public int Rgb = -1;
        public int Regions;
        public long Pixels;
    }

    private IEnumerable AltBiomePass()
    {
        int n = Size;
        double weight = Wt(0.5, 0.05);
        // Main thread: the game rebuilds the alt biomes' lists in place.
        ExportAltSnapshot? snap = W.TakeAltBiomes(out string? why);
        if (snap == null || snap.Width < 1 || snap.Height < 1 || !(snap.Cell > 0f))
        {
            Skip(weight);
            Notes.Add($"Alt biomes: {why ?? "the world has no alt-biome grid"}, so there is no alt-biome map.");
            yield break;
        }
        var classes = new List<AltClass>();
        for (int k = 0; k < snap.Classes.Count; k++)
            classes.Add(new AltClass { Key = string.Join(" + ", snap.Classes[k]), Names = snap.Classes[k], Regions = k < snap.Regions.Count ? snap.Regions[k] : 0 });
        AltDropped = snap.Dropped;
        AssignAltColours(classes);
        int[] palette = classes.Select(c => c.Rgb).ToArray();
        float g0 = snap.Origin, cell = snap.Cell;
        int gw = snap.Width, gh = snap.Height;
        Func<int, int, int> classAt = snap.ClassAt;
        var counts = new long[classes.Count];
        Output output = Open("altbiomemap.png", 3, 8);
        Begin("Sampling alt biomes", weight);
        foreach (object? step in Await(RunBands(n, new[] { output }, (row, buffers, r) =>
                 {
                     byte[] buffer = buffers[0];
                     var local = new long[counts.Length];
                     // The buffers are reused: a pixel nothing is planted at is cleared to black.
                     Array.Clear(buffer, 3 * r * n, 3 * n);
                     // The class of the grid point nearest each pixel: the planting reads the nearest pixel at every grid point, and with pixels closer than a grid step that pixel's nearest point is that same point.
                     float wz = WorldExportMath.FileRowToWorldZ(row, n, Total);
                     int gz = Mathf.Clamp(Mathf.RoundToInt((wz - g0) / cell), 0, gh - 1);
                     for (int col = 0; col < n; col++)
                     {
                         int gx = Mathf.Clamp(Mathf.RoundToInt((WorldExportMath.PixelToWorld(col, n, Total) - g0) / cell), 0, gw - 1);
                         int k = classAt(gx, gz);
                         if (k < 0 || k >= palette.Length) continue;
                         PutRgb(buffer, 3 * (r * n + col), palette[k]);
                         local[k]++;
                     }
                     lock (counts)
                         for (int k = 0; k < local.Length; k++) counts[k] += local[k];
                 }), RowProgress(n)))
            yield return step;
        for (int k = 0; k < classes.Count; k++) classes[k].Pixels = counts[k];
        AltClassCount = classes.Count;
        AltRegions = classes.Sum(c => c.Regions);
        AltForced = classes.Count(c => c.Names.Any(x => x.StartsWith("!", StringComparison.Ordinal)));
        if (AltDropped > 0)
            Notes.Add($"Alt biomes: more than {MaxAltClasses} different alt-biome combinations; {AltDropped} region(s) past that were left unplanted.");
        if (Total / Math.Max(1, Size - 1) > cell)
            Notes.Add($"Alt biomes: a pixel ({Inv(Total / Math.Max(1, Size - 1))} m) is wider than the game's {Inv(cell)} m alt-biome grid, so region borders move by up to a pixel.");
        Complete(output);
        WriteTextFile("altbiomemap.txt", AltLegend(classes));
        AltBiomesWritten = true;
    }

    // Single alt biomes keep their palette colour; combinations and modded names get stable hash colours at least 2 x 20 RGB units from every other colour and from black, so the legend reads without warnings.
    private static void AssignAltColours(List<AltClass> classes)
    {
        var used = new List<int> { 0 };
        bool Far(int c) => used.All(u => WorldExportMath.ColourDistanceSq(u, c) > AltColourGap * AltColourGap);
        foreach (AltClass c in classes)
        {
            if (c.Names.Count != 1 || c.Names[0].StartsWith("!", StringComparison.Ordinal)) continue;
            int index = AltBiomePalette.IndexOf(c.Names[0]);
            if (index < 0) continue;
            int rgb = AltBiomePalette.RgbOf(index);
            if (used.Contains(rgb)) continue;
            c.Rgb = rgb;
            used.Add(rgb);
        }
        foreach (AltClass c in classes)
        {
            if (c.Rgb >= 0) continue;
            int pick = WorldExportMath.HashColour(c.Key, 0);
            for (int salt = 0; salt < 256; salt++)
            {
                pick = WorldExportMath.HashColour(c.Key, salt);
                if (Far(pick)) break;
            }
            c.Rgb = pick;
            used.Add(pick);
        }
    }

    private List<string> AltLegend(List<AltClass> classes)
    {
        var lines = new List<string>
        {
            $"# BetterWorlds alt-biome map exported from \"{F.WorldName}\" on {Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}.",
            "# One colour per set of alt biomes, exactly as the game placed them; black is unplanted. altbiomes.json (Mode PlantedOnly)",
            "# keeps the game from adding any at random. A leading ! forces a name the content rules would refuse.",
        };
        foreach (AltClass c in classes)
            lines.Add($"{c.Key}: {c.Rgb:X6}   # {c.Regions} region(s)");
        return lines;
    }

    // ---- locations ---------------------------------------------------------------------------------------------------------------------

    private IEnumerable LocationPass()
    {
        int n = Size;
        double placeWeight = Wt(0.05, 0.1), writeWeight = Wt(0.2);
        // Main thread: the zone system changes these as zones generate.
        ExportLocationSnapshot snap = W.TakeLocations();
        if (snap.NoZoneSystem)
        {
            Skip(placeWeight + writeWeight);
            Notes.Add("Locations: no zone system, so there is no location map.");
            yield break;
        }
        LocationsFull = snap.Full;
        LocationsGenerated = snap.Generated;
        LocationUnnamed = snap.Unnamed;
        List<ExportLocation> records = snap.Records;
        LocationCount = records.Count;
        if (!snap.Full)
            Notes.Add($"Locations: sampled on a client, which only knows the {records.Count} location(s) the server shows on the map (start temple, bosses, traders). Export on the host or the dedicated "
                      + "server for every location (bw_export server); this map leaves Skip Default Locations off so the game places the rest.");
        else if (!snap.Generated)
            Notes.Add("Locations: the world was still placing its locations when it was exported, so some may be missing.");
        if (LocationUnnamed > 0)
            Notes.Add($"Locations: {LocationUnnamed} instance(s) whose location type is not loaded were skipped.");
        if (records.Count == 0)
        {
            Skip(placeWeight + writeWeight);
            Notes.Add("Locations: this machine knows no locations, so there is no location map; the game places them itself.");
            yield break;
        }
        var pixels = new SparsePixels(n);
        var legend = new List<string>();
        var drops = new List<string>();
        Begin("Placing locations", placeWeight);
        Task task = Task.Run(() => PlaceLocations(records, pixels, legend, drops));
        foreach (object? step in Await(task, () => 50f)) yield return step;
        // (said here, on the main thread: the console and an admin's answer are not for a worker)
        foreach (string drop in drops) say(drop, true);
        if (LocationOutside > 0)
            Notes.Add($"Locations: {LocationOutside} instance(s) lie outside the map square and were skipped.");
        if (LocationNudged > 0 || LocationDropped > 0)
            Notes.Add($"Locations: {LocationNudged} moved by a pixel or two to stay apart from a neighbour of the same kind, {LocationDropped} dropped (no free pixel nearby).");
        // A few thousand dots in a black picture: written from the dots, row by row, never as a picture in memory.
        Dictionary<int, List<(int X, int Rgb)>> byRow = pixels.ByRow();
        Output output = Open(MapFiles.Locationmap, 3, 8);
        foreach (object? step in SampleAndWrite("Writing locationmap.png", writeWeight, n, new[] { output }, (row, buffers, r) =>
                 {
                     byte[] buffer = buffers[0];
                     Array.Clear(buffer, 3 * r * n, 3 * n);
                     if (byRow.TryGetValue(row, out List<(int X, int Rgb)>? dots))
                         foreach (var (x, rgb) in dots) PutRgb(buffer, 3 * (r * n + x), rgb);
                 }))
            yield return step;
        Complete(output);
        WriteTextFile(MapFiles.LocationmapLegend, legend);
        LocationsWritten = true;
    }

    /// <summary>The location map as it is made: a few thousand dots in a black picture, kept by position (file row, column), not as the picture (0.8 GB at 16384 px).</summary>
    internal sealed class SparsePixels
    {
        private readonly int size;
        private readonly Dictionary<long, int> pixels = new();

        public SparsePixels(int size) => this.size = size;

        public int Count => pixels.Count;

        /// <summary>The colour at column <paramref name="x"/> of file row <paramref name="fileRow"/>; 0 (black) where nothing is.</summary>
        public int At(int x, int fileRow) => pixels.TryGetValue((long)fileRow * size + x, out int c) ? c : 0;

        public void Set(int x, int fileRow, int rgb) => pixels[(long)fileRow * size + x] = rgb;

        /// <summary>The dots of each file row that has any.</summary>
        public Dictionary<int, List<(int X, int Rgb)>> ByRow()
        {
            var rows = new Dictionary<int, List<(int X, int Rgb)>>();
            foreach (KeyValuePair<long, int> kv in pixels)
            {
                int row = (int)(kv.Key / size), x = (int)(kv.Key % size);
                if (!rows.TryGetValue(row, out List<(int X, int Rgb)>? list)) rows[row] = list = new List<(int X, int Rgb)>();
                list.Add((x, kv.Value));
            }
            return rows;
        }
    }

    // One pixel per location on the exact grid (Location Pin Grid = Exact: the pin sits at (pixel / (size - 1) - 0.5) * TotalSize). BetterLocations floods 4-connected pixels of one colour into ONE pin and keeps one
    // location per 64 m zone, so a pixel must not touch another of its colour and should land in its location's own zone. The nearest pixel almost always does; otherwise the nearest one within two pixels that
    // does, then any free pixel whose zone no other location uses; else the location is dropped.
    private void PlaceLocations(List<ExportLocation> records, SparsePixels pixels, List<string> legend, List<string> drops)
    {
        int n = Size;
        records.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Name, b.Name);
            if (c != 0) return c;
            c = a.X.CompareTo(b.X);
            return c != 0 ? c : a.Z.CompareTo(b.Z);
        });
        var names = records.Select(r => r.Name).Distinct().ToList();
        Dictionary<string, int> colours = LocationColours(names);
        LocationTypes = names.Count;
        foreach (string name in names)
        {
            int c = colours[name];
            legend.Add($"{name}: {(c >> 16) & 255},{(c >> 8) & 255},{c & 255}");
        }
        var occupied = new HashSet<long>(records.Select(r => ZoneKey(r.ZoneX, r.ZoneY)));
        int loggedDrops = 0;
        foreach (ExportLocation r in records)
        {
            if (!WorldExportMath.OnMap(r.X, Total) || !WorldExportMath.OnMap(r.Z, Total))
            {
                LocationOutside++;
                continue;
            }
            int px = WorldExportMath.WorldToPixel(r.X, n, Total);
            int my = WorldExportMath.WorldToPixel(r.Z, n, Total);
            if (TryPlace(pixels, px, my, colours[r.Name], r, occupied, out bool moved))
            {
                LocationWritten++;
                if (moved) LocationNudged++;
            }
            else
            {
                LocationDropped++;
                if (loggedDrops++ < 20) drops.Add($"World export: no free pixel for {r.Name} at ({r.X:0.#}, {r.Z:0.#}); it is not in the location map.");
            }
        }
    }

    private static long ZoneKey(int x, int y) => ((long)x << 32) ^ (uint)y;

    /// <summary>The game's zone of a world position (<c>ZoneSystem.GetZone</c>: <c>FloorToInt((float)((w + 32.0) / 64.0))</c>).</summary>
    internal static int GameZone(float w) => (int)Math.Floor((float)(((double)w + 32.0) / 64.0));

    private static readonly (int dx, int dy)[] Nudges = BuildNudges();

    private static (int, int)[] BuildNudges()
    {
        var list = new List<(int, int)>();
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                list.Add((dx, dy));
        return list.OrderBy(t => t.Item1 * t.Item1 + t.Item2 * t.Item2).ThenBy(t => Math.Abs(t.Item2)).ThenBy(t => t.Item2).ThenBy(t => t.Item1).ToArray();
    }

    // (px, my): the pixel column and the MAP row (0 = the south).
    private bool TryPlace(SparsePixels pixels, int px, int my, int colour, ExportLocation r, HashSet<long> occupied, out bool moved)
    {
        int n = Size;
        bool Same(int x, int y) => x >= 0 && y >= 0 && x < n && y < n && pixels.At(x, WorldExportMath.FlipRow(y, n)) == colour;
        bool Free(int x, int y)
        {
            if (x < 0 || y < 0 || x >= n || y >= n) return false;
            if (pixels.At(x, WorldExportMath.FlipRow(y, n)) != 0) return false;
            return !Same(x + 1, y) && !Same(x - 1, y) && !Same(x, y + 1) && !Same(x, y - 1);
        }
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var (dx, dy) in Nudges)
            {
                int x = px + dx, y = my + dy;
                if (!Free(x, y)) continue;
                int zx = GameZone(WorldExportMath.PixelToWorld(x, n, Total)), zy = GameZone(WorldExportMath.PixelToWorld(y, n, Total));
                bool own = zx == r.ZoneX && zy == r.ZoneY;
                if (pass == 0 ? !own : occupied.Contains(ZoneKey(zx, zy))) continue;
                pixels.Set(x, WorldExportMath.FlipRow(y, n), colour);
                occupied.Add(ZoneKey(zx, zy));
                moved = dx != 0 || dy != 0 || !own;
                return true;
            }
        }
        moved = false;
        return false;
    }

    // Each location type its own colour (an explicit legend goes with the map, so the colours only have to differ), never near black.
    private static Dictionary<string, int> LocationColours(List<string> names)
    {
        var used = new HashSet<int> { 0 };
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            for (int salt = 0; ; salt++)
            {
                int c = WorldExportMath.HashColour(name, salt);
                if (used.Add(c))
                {
                    result[name] = c;
                    break;
                }
            }
        }
        return result;
    }

    // ---- sources: the files nothing samples, and the world's own files for reference ----------------------------------------------------

    private IEnumerable SourcesPass()
    {
        // Main thread: the store resolves which copy is the world's; the bytes are copied on a worker.
        List<ExportCarriedFile> files = W.OpenCarriedFiles();
        // An import takes sources/coldmap.png as the cold map of a folder that has none (Better Continents' exports keep theirs there): an export made without a cold map leaves the world's copy out.
        if (!ColdWritten)
            foreach (ExportCarriedFile f in files.Where(f => f.Name.Equals("sources/" + MapFiles.Coldmap, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                try { f.Data?.Dispose(); } catch (Exception) { /* closed anyway */ }
                files.Remove(f);
                Notes.Add("Sources: the world's coldmap.png is left out of sources/ (an import would take it as the cold map this export was asked not to make).");
            }
        if (files.Count == 0)
        {
            Skip(0.5);
            yield break;
        }
        string sourcesDir = Path.Combine(Dir, "sources");
        Begin("Copying the world's own files", 0.5);
        int done = 0;
        var copiedTop = new List<(string Name, string What)>();
        var notes = new List<string>();
        Task task = Task.Run(() =>
        {
            foreach (ExportCarriedFile file in files)
            {
                try
                {
                    if (Stop) return;
                    if (file.Data == null) continue;
                    string name = file.Name.Replace('\\', '/');
                    if (name.Contains("..")) continue;
                    if (name.StartsWith("sources/", StringComparison.Ordinal) && !Directory.Exists(sourcesDir))
                    {
                        Directory.CreateDirectory(sourcesDir);
                        CreatedSources = true;
                    }
                    string path = Path.Combine(Dir, name.Replace('/', Path.DirectorySeparatorChar));
                    lock (Tracked) Tracked.Add(path);
                    string tmp = path + ".tmp";
                    using (var to = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        file.Data.CopyTo(to, 1 << 20);
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(tmp, path);
                    lock (Written) Written.Add(name);
                    if (file.TopLevel) lock (copiedTop) copiedTop.Add((name, file.What));
                    else Interlocked.Increment(ref SourcesCopied);
                }
                catch (Exception ex)
                {
                    lock (notes) notes.Add($"Sources: {file.Name} could not be copied ({ex.Message}).");
                }
                finally
                {
                    try { file.Data?.Dispose(); } catch (Exception) { /* closed anyway */ }
                    Interlocked.Increment(ref done);
                }
            }
        });
        try
        {
            foreach (object? step in Await(task, () => 100f * Volatile.Read(ref done) / files.Count, needsWorld: false)) yield return step;
        }
        finally
        {
            // A cancel or a failure leaves streams the task never reached.
            if (task.IsCompleted) foreach (ExportCarriedFile f in files) try { f.Data?.Dispose(); } catch (Exception) { }
        }
        Notes.AddRange(notes);
        Carried.AddRange(copiedTop);
        LayerCarried = copiedTop.Any(c => c.Name == "placements.bcp");
        if (copiedTop.Count > 0)
            Notes.Add($"Sources: {string.Join(", ", copiedTop.Select(c => c.Name))} {(copiedTop.Count == 1 ? "was" : "were")} copied into the folder as {(copiedTop.Count == 1 ? "it is" : "they are")}: nothing samples {(copiedTop.Count == 1 ? "it" : "them")}, so a world made from the folder keeps {(copiedTop.Count == 1 ? "it" : "them")}.");
    }

    // ---- heightmap.cfg, world.json, altbiomes.json, README.txt, manifest.json -----------------------------------------------------------

    private IEnumerable TextPass()
    {
        Begin("Writing heightmap.cfg, world.json, README.txt and manifest.json", 0.05);
        var texts = new List<(string Name, string Text)>
        {
            (MapCfg.FileName, string.Join("\n", ConfigLines()) + "\n"),
            (WorldConfigStore.WorldSizeFileName, new WorldGeometry(F.WorldRadius, F.EdgeSize, F.ScaledLayout).ToJson()),
        };
        if (AltBiomesWritten) texts.Add(("altbiomes.json", AltBiomesJsonText));
        // Listed before the README and the manifest are made, so both list every file, themselves included.
        foreach (var (name, _) in texts) TrackText(name);
        TrackText("README.txt");
        TrackText("manifest.json");
        texts.Add(("README.txt", string.Join("\n", ReadmeLines()) + "\n"));
        string manifest = ManifestJson();
        Task task = Task.Run(() =>
        {
            foreach (var (name, text) in texts) ExportText.Write(Path.Combine(Dir, name), text);
            // Last: a folder with a manifest.json is a finished export.
            ExportText.Write(Path.Combine(Dir, "manifest.json"), manifest);
        });
        // Text from memory only: a world unloaded by now does not fail the export.
        foreach (object? step in Await(task, () => 50f, needsWorld: false)) yield return step;
    }

    private void TrackText(string name)
    {
        Tracked.Add(Path.Combine(Dir, name));
        Written.Add(name);
    }

    /// <summary>altbiomes.json of a folder whose alt-biome map holds every alt biome as placed (the BC upgrade's own text).</summary>
    internal const string AltBiomesJsonText = "{\n  \"Mode\": \"PlantedOnly\"\n}\n";

    private static string R(float v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string B(bool v) => v ? "true" : "false";

    /// <summary>The cfg lines that read this folder (heightmap.cfg): a note line ("## ...") before each key, the keys BetterWorlds and Better Continents 10 both name.</summary>
    internal List<string> ConfigLines()
    {
        var l = new List<string>
        {
            $"## BetterWorlds world export of \"{F.WorldName}\" (seed \"{F.SeedName}\"), {Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}.",
            "## The settings that read the maps in this folder. Import the folder (Studio > Utilities & Layers > Import, or drop it on the web Studio);",
            "## a world created afterwards takes the maps with these settings. README.txt has the steps.",
        };
        void Key(string key, string value, string why)
        {
            l.Add("");
            l.Add("## " + why);
            l.Add($"{key} = {value}");
        }
        bool fullLocations = LocationsWritten && LocationsFull && LocationsGenerated;
        Key(MapCfg.WorldSize, R(F.WorldRadius), "The loaded world's playable radius (world.json has it too).");
        Key(MapCfg.EdgeSize, R(F.EdgeSize), "The loaded world's edge width.");
        if (HeightsWritten)
        {
            Key(MapCfg.HeightmapAmount, R(O.HeightmapAmount), "metres = (pixel / 65535 * amount - 0.15 + Lerp(1, -1, sea level)) * 200 (heightmap.png's own record says the same).");
            Key(MapCfg.SeaLevelAdjustment, R(O.SeaLevel), "The sea level the heights are encoded for.");
            Key(MapCfg.HeightmapBlend, "1", "The heightmap is the height, not blended with generated terrain.");
            Key(MapCfg.HeightmapAdd, "0", "Nothing added on top.");
            Key(MapCfg.HeightmapMask, "0", "No masking.");
            Key(MapCfg.HeightmapOverrideAll, "true", "Every biome takes its height from the heightmap.");
            Key(MapCfg.HeightmapAlpha, "false", "heightmap.png is plain 16-bit grey.");
            Key(MapCfg.MountainsAllowedAtCenter, "true", "The loaded world's centre is already in the heightmap: no second clamp.");
        }
        if (WriteEdge == true)
            Key(MapCfg.MapEdgeDropoff, "true", UndoDrop
                ? "As the loaded world: past World Size the heightmap holds the ground before Better Continents' rim drop, which the new world applies once."
                : "Better Continents' rim drop past World Size, over the heights as they are.");
        else if (WriteEdge == false)
            Key(MapCfg.MapEdgeDropoff, "false", "No world edge at all (no ship push, edge kill or edge water): the heights are written as they are.");
        Key(MapCfg.SkipDefaultLocations, B(fullLocations), fullLocations
            ? "The location map holds every location, so the game places no others."
            : "The location map (if any) is incomplete, so the game places the rest.");
        if (LocationsWritten)
        {
            Key(MapCfg.LocationPinGrid, "Exact", "Each location is one pixel at (pixel / (size - 1) - 0.5) * TotalSize, the grid of every other map.");
            Key(MapCfg.OverrideStartPosition, "false", "The start temple is in the location map.");
        }
        else if (F.OverrideStartPosition)
        {
            Key(MapCfg.OverrideStartPosition, "true", "As the loaded world.");
            if (F.StartPositionX != null) Key(MapCfg.StartPositionX, F.StartPositionX, "As the loaded world.");
            if (F.StartPositionY != null) Key(MapCfg.StartPositionY, F.StartPositionY, "As the loaded world.");
        }
        Key(MapCfg.ForestScale, ForestScaleText, "The loaded world's forest scale, so the game's own forest noise lines up with forestmap.png.");
        if (ForestWritten)
        {
            Key(MapCfg.ForestAmount, "0.5", "Neutral: the loaded world's forest amount is already in forestmap.png.");
            Key(MapCfg.ForestmapMultiply, O.ForestExact ? "1" : "0", O.ForestExact
                ? "Exact encoding: forest = forestmap * (game forest + 1)."
                : "Additive encoding: forest = game forest + forestmap (black = the game's own forest).");
            Key(MapCfg.ForestmapAdd, "1", "See Forestmap Multiply.");
        }
        Key(MapCfg.ForestFactorOverridesAllTrees, B(F.ForestOverridesAllTrees), "As the loaded world.");
        if (HeatWritten) Key(MapCfg.HeatmapScale, R(O.HeatScale), "heat = pixel / 65535 * scale; Ashlands wherever it is above 0.");
        if (ColdWritten) Key(MapCfg.ColdmapScale, "10", "cold = pixel / 255 * scale; Deep North wherever coldmap.png is not black.");
        if (F.BiomePrecision != null) Key(MapCfg.BiomePrecision, F.BiomePrecision, "As the loaded world: how closely the ground follows the biome map inside each 64 m terrain zone.");
        if (F.HighTerrain != null) Key(MapCfg.HighTerrain, F.HighTerrain, "As the loaded world.");
        if (AltBiomesWritten)
        {
            // Better Continents 10's export.cfg keeps the alt biomes as placed the same way; altbiomes.json beside this file says it to BetterWorlds.
            l.Add("");
            l.Add("[AltBiomes]");
            l.Add("");
            l.Add("## The alt-biome map holds every alt biome as placed, so the game places none at random (altbiomes.json: Mode PlantedOnly).");
            l.Add("Mode = PlantedOnly");
        }
        return l;
    }

    private List<string> ReadmeLines()
    {
        int n = Size;
        float mpp = Total / Math.Max(1, n - 1);
        float wl = WorldExportMath.WaterlineValue(O.HeightmapAmount, O.SeaLevel);
        float floor = WorldExportMath.ValueToMetres(0f, O.HeightmapAmount, O.SeaLevel), ceiling = WorldExportMath.ValueToMetres(1f, O.HeightmapAmount, O.SeaLevel);
        var l = new List<string>
        {
            $"BetterWorlds world export of \"{F.WorldName}\" (seed \"{F.SeedName}\"), {Started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)},",
            $"BetterWorlds {F.ModVersion}, Valheim {F.GameVersion}, sampled on the {F.Role}.",
            $"Every map is {n} x {n} pixels over {Inv(Total)} m ({Inv(mpp)} m per pixel), north at the top.",
            "",
            "MAKE A WORLD FROM THIS EXPORT",
            "",
            "  A. In game: open the Studio (F7), Utilities & Layers, \"Scan for projects and bundles\", pick this folder, Import.",
            "     The maps go into the global templates (BepInEx/config/BetterWorlds/); the next NEW world you create takes them.",
            "     Use the seed \"" + F.SeedName + "\" for the closest match (vegetation, fine lava detail and the random layout of things).",
            "  B. The web Studio: drop this folder on it (Import), edit, and export or Send to Game as usual.",
            "  C. By hand: copy the files (not sources/) into BepInEx/config/BetterWorlds/ before you create the world.",
            "",
            "  A world that already exists keeps the maps it was created with.",
            "",
            "WHAT EACH FILE IS",
        };
        int w = 19;
        void Entry(string name, string what)
        {
            if (Written.Contains(name)) l.Add($"  {name.PadRight(w)} {what}");
        }
        Entry("heightmap.png", $"How high the ground is (16-bit grey): black {Inv(floor, "0.#")} m, white {Inv(ceiling, "0.#")} m, the sea (30 m) {Inv(wl, "0.####")}.");
        if (Written.Contains("heightmap.png"))
            l.Add($"  {"".PadRight(w)} Only right at Heightmap Amount {Inv(O.HeightmapAmount)} and Sea Level Adjustment {Inv(O.SeaLevel)} (heightmap.cfg sets both).");
        if (Written.Contains(MapFiles.HeightmapFine))
        {
            double step = WorldExportMath.GreyStepMetres(O.HeightmapAmount);
            Entry(MapFiles.HeightmapFine, $"Finer heights for heightmap.png (8-bit grey): {FineBitsWritten} more bits a pixel, a step of {WorldExportMath.LengthText(step)} refined to {WorldExportMath.LengthText(step / (1 << FineBitsWritten))}.");
            l.Add($"  {"".PadRight(w)} It goes with this heightmap.png only (its record names the heightmap's CRC-32): after editing heightmap.png, delete it.");
        }
        Entry("biomemap.png", "Which biome is where, in BetterWorlds' biome colours (the Studio's legend); black: the game decides.");
        Entry(EwdBiomeLegend.FileName, "The Expand World Data biomes biomemap.png paints, by name and exact colour.");
        Entry(MapFiles.Locationmap, "One dot per location: start temple, bosses, traders, dungeons (locationmap.txt names the colours).");
        Entry(MapFiles.Forestmap, ForestWritten && O.ForestExact
            ? "How dense the forest is (16-bit grey): density = value x (the game's own density + 1)."
            : "Forest added to the game's own (16-bit grey): black keeps the game's forest, lighter adds trees.");
        Entry(MapFiles.Heatmap, $"Where the Ashlands are (16-bit grey): heat = value x {Inv(O.HeatScale)}; Ashlands wherever it is above black.");
        Entry(MapFiles.Coldmap, "Where the Deep North is (8-bit grey): white is Deep North (its weather, snow and ice), black is not.");
        Entry("altbiomemap.png", "The alt biomes (Dark Meadows, Wolf Mountain...) exactly as placed (altbiomemap.txt names them; altbiomes.json plants only these).");
        Entry(MapFiles.Lavamap, "Where Ashlands lava is (8-bit grey), on Ashlands ground.");
        Entry(MapFiles.Mossmap, "The Mistlands ground cover (8-bit grey).");
        Entry(MapFiles.Paintmap, "The ground paint of every biome (snow depth and the like), a colour per pixel.");
        foreach (var (name, what) in Carried) Entry(name, what);
        Entry(MapCfg.FileName, "The settings that read these maps (BetterWorlds' and Better Continents' key names).");
        Entry(WorldConfigStore.WorldSizeFileName, "The world's size: radius, edge and layout (a world's size is set when it is created).");
        if (SourcesCopied > 0)
            l.Add($"  {"sources/".PadRight(w)} The loaded world's own BetterWorlds files as its folder holds them, for reference only (nothing reads them).");
        Entry("manifest.json", "Every number about this export, for tools.");
        l.Add("  Delete a map from the folder before importing to let the game make that part itself.");
        l.Add("");
        l.Add("EDITING");
        l.Add("  - Edit the PNGs in any image editor, or in the web Studio. Keep them square PNGs of the same size, and keep heightmap.png,");
        l.Add("    forestmap.png and heatmap.png 16-bit grey (an 8-bit save turns smooth slopes into steps).");
        l.Add("  - Two exports line up pixel for pixel when they have the same size, heightmap amount and sea level (manifest.json).");
        l.Add("  - A location dot must stay one pixel that touches no other dot of its colour.");
        l.Add("  - Only the generated world is exported: buildings, terrain edits and placed objects are not.");
        List<string> notes = Notes.Where(x => !x.StartsWith("Only the generated world", StringComparison.Ordinal)).ToList();
        if (notes.Count > 0)
        {
            l.Add("");
            l.Add("NOTES ON THIS EXPORT");
            foreach (string note in notes) l.Add("  - " + note);
        }
        l.Add("");
        l.Add("THE NUMBERS");
        if (HeightsWritten)
        {
            l.Add($"  Heights: metres = (v x {Inv(O.HeightmapAmount)} - 0.15 + {Inv(Sla)}) x 200, v = pixel / 65535.");
            l.Add($"  One step of the 16-bit grey is {Inv((ceiling - floor) / 65535f, "0.###")} m.");
            if (UndoDrop) l.Add($"  Past {Inv(WorldR)} m the heightmap holds the ground before the rim drop, which the new world applies again.");
        }
        l.Add($"  Pixel (column c, row r) is world x = (c / {n - 1} - 0.5) x {Inv(Total)}, z = (0.5 - r / {n - 1}) x {Inv(Total)}.");
        return l;
    }

    private string ManifestJson()
    {
        int n = Size;
        var biomes = new JObject();
        for (int k = 0; k < 32; k++)
            if (BiomePixels[k] > 0) biomes[F.Biomes[k]?.Name ?? ("bit " + k)] = BiomePixels[k];
        var m = new JObject
        {
            // What ProjectImporter reads (worldName, settingsVersion 13 = a BetterWorlds project).
            ["worldName"] = F.WorldName,
            ["exportedAt"] = Started.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["size"] = n,
            ["settingsVersion"] = 13,
            ["version"] = F.ModVersion,
            ["format"] = Format,
            ["gameVersion"] = F.GameVersion,
            ["seconds"] = Math.Round(Clock.Elapsed.TotalSeconds, 1),
            ["seedName"] = F.SeedName,
            ["seed"] = F.Seed,
            ["sampledOn"] = F.Role,
            ["totalSize"] = Total,
            ["worldRadius"] = WorldR,
            ["edgeSize"] = F.EdgeSize,
            ["layout"] = F.ScaledLayout ? WorldGeometry.LayoutScaled : WorldGeometry.LayoutVanilla,
            ["metresPerPixel"] = Total / Math.Max(1, n - 1),
            ["pixelToWorld"] = "x = (column / (size - 1) - 0.5) * totalSize; z = (0.5 - row / (size - 1)) * totalSize; row 0 is north",
            ["heightmapAmount"] = O.HeightmapAmount,
            ["seaLevel"] = O.SeaLevel,
            ["seaLevelAdjustment"] = Sla,
            ["heightEncoding"] = "metres = (pixel / 65535 * heightmapAmount - 0.15 + seaLevelAdjustment) * 200",
            ["fineBits"] = FineBitsWritten,
            ["waterlineValue"] = Math.Round(WorldExportMath.WaterlineValue(O.HeightmapAmount, O.SeaLevel), 6),
            ["floorMetres"] = Math.Round(WorldExportMath.ValueToMetres(0f, O.HeightmapAmount, O.SeaLevel), 3),
            ["ceilingMetres"] = Math.Round(WorldExportMath.ValueToMetres(1f, O.HeightmapAmount, O.SeaLevel), 3),
            ["clippedLow"] = HeightsWritten ? (JToken)ClippedLow : JValue.CreateNull(),
            ["clippedHigh"] = HeightsWritten ? (JToken)ClippedHigh : JValue.CreateNull(),
            ["edgeRingClipped"] = HeightsWritten ? (JToken)RingClipped : JValue.CreateNull(),
            ["heightRangeMetres"] = HeightsWritten && !float.IsNaN(MinMetres) ? new JArray(MinMetres, MaxMetres) : JValue.CreateNull(),
            ["zoneBlend"] = ZoneBlend,
            ["edge"] = WriteEdge == null ? "game" : WriteEdge.Value ? (UndoDrop ? "rim drop (heights before it)" : "rim drop") : "none",
            ["forest"] = !ForestWritten ? JValue.CreateNull() : new JObject
            {
                ["encoding"] = O.ForestExact ? "exact" : "additive",
                ["multiply"] = O.ForestExact ? 1 : 0,
                ["add"] = 1,
                ["forestScale"] = ForestScaleText,
                ["clippedLow"] = ForestClippedLow,
                ["clippedHigh"] = ForestClippedHigh,
            },
            ["heat"] = !HeatWritten ? JValue.CreateNull() : new JObject { ["scale"] = O.HeatScale, ["ashlandsPixels"] = HeatPixels, ["clipped"] = HeatClipped },
            ["cold"] = !ColdWritten ? JValue.CreateNull() : new JObject { ["scale"] = 10, ["deepNorthPixels"] = ColdPixels },
            ["altBiomes"] = !AltBiomesWritten ? JValue.CreateNull() : new JObject { ["classes"] = AltClassCount, ["regions"] = AltRegions, ["forcedClasses"] = AltForced, ["droppedRegions"] = AltDropped },
            ["locations"] = !LocationsWritten ? JValue.CreateNull() : new JObject
            {
                ["complete"] = LocationsFull && LocationsGenerated,
                ["instances"] = LocationCount,
                ["types"] = LocationTypes,
                ["written"] = LocationWritten,
                ["nudged"] = LocationNudged,
                ["dropped"] = LocationDropped,
                ["outsideMap"] = LocationOutside,
                ["pinGrid"] = "Exact",
            },
            ["biomePixels"] = BiomesWritten ? biomes : JValue.CreateNull(),
            ["ewdBiomes"] = EwdNamesWritten.Count > 0 ? new JArray(EwdNamesWritten.ToArray()) : JValue.CreateNull(),
            ["bakedLayer"] = LayerCarried,
            ["files"] = new JArray(Written.ToArray()),
            ["notes"] = new JArray(Notes.ToArray()),
        };
        return m.ToString(Formatting.Indented) + "\n";
    }

    // ---- finishing ---------------------------------------------------------------------------------------------------------------------

    /// <summary>The end: keeps the folder (and the summary) after a success; closes every open map and deletes what was written after a failure or a cancel. Main thread; never throws.</summary>
    public void Finish(Exception? failure, bool cancelled)
    {
        if (failure == null && !cancelled)
        {
            SummaryLines = Summary();
            return;
        }
        List<ExportPngWriter> open;
        lock (writers) open = writers.ToList();
        foreach (ExportPngWriter w in open)
        {
            try { w.Dispose(); } catch (Exception) { /* deleted below */ }
        }
        DeletePartial();
    }

    /// <summary>What the export came to, a line each, for the console and the Studio tab.</summary>
    private List<string> Summary()
    {
        var lines = new List<string>();
        if (HeightsWritten && !float.IsNaN(MinMetres))
        {
            long clipped = ClippedLow + ClippedHigh;
            lines.Add($"heights {MinMetres:0.#} m to {MaxMetres:0.#} m inside the world; "
                      + (clipped == 0 ? "no pixel clipped." : $"{ClippedLow} pixel(s) clipped low and {ClippedHigh} high (a larger amount keeps them)."));
        }
        if (FineBitsWritten > 0)
            lines.Add($"fine heights: heightmap-fine.png refines {FineCoverage()} to {WorldExportMath.LengthText(WorldExportMath.GreyStepMetres(O.HeightmapAmount) / (1 << FineBitsWritten))}.");
        if (LocationsWritten)
        {
            string line = $"{LocationWritten} of {LocationCount} locations in the location map";
            if (LocationDropped > 0) line += $", {LocationDropped} dropped (no free pixel)";
            if (!LocationsFull) line += "; WARNING: sampled on a client, which knows only the map-icon locations, so the game places the rest";
            else if (!LocationsGenerated) line += "; WARNING: the world was still placing locations, so some may be missing";
            lines.Add(line + ".");
        }
        else if (O.Locations)
            lines.Add("no location map (no locations known here): the game places them in the new world.");
        if (AltBiomesWritten)
            lines.Add($"alt biomes: {AltRegions} region(s) in {AltClassCount} colour(s){(AltDropped > 0 ? $", {AltDropped} left out" : "")}.");
        if (EwdNamesWritten.Count > 0)
            lines.Add($"Expand World Data biomes on the biome map: {string.Join(", ", EwdNamesWritten)}.");
        if (ForestWritten && ForestClippedLow > 0)
            lines.Add($"forest: {ForestClippedLow} pixel(s) had less forest than the game makes there and come back at its density (forest=exact keeps them).");
        int notes = Notes.Count(x => !x.StartsWith("Only the generated world", StringComparison.Ordinal));
        if (notes > 0) lines.Add($"{notes} note(s) in README.txt.");
        return lines;
    }

    private void DeletePartial()
    {
        List<string> tracked;
        lock (Tracked) tracked = Tracked.ToList();
        for (int i = tracked.Count - 1; i >= 0; i--)
        {
            foreach (string path in new[] { tracked[i], tracked[i] + ".tmp" })
            {
                try { if (File.Exists(path)) File.Delete(path); }
                catch (Exception ex) { say($"World export: could not delete {path}: {ex.Message}", true); }
            }
        }
        TryRemoveEmpty(Path.Combine(Dir, "sources"), CreatedSources);
        TryRemoveEmpty(Dir, CreatedDir);
    }

    private void TryRemoveEmpty(string dir, bool created)
    {
        try
        {
            if (created && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception ex)
        {
            say($"World export: could not remove {dir}: {ex.Message}", true);
        }
    }

    private static string Inv(float v, string format = "0.###") => v.ToString(format, CultureInfo.InvariantCulture);
}
