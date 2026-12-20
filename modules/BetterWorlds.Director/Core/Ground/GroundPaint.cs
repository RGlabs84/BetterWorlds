// Derived from Better Continents 10 (LGPL-2.1): the paint codes and the 1 m cell convention of BakedPaint.cs. The seam itself is new for BetterWorlds (ROADS-DESIGN 3.3.1).
using System;
using System.Collections.Generic;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// One source of ground paint: something that knows, for a 1 m cell of the world, whether it is dirt, paved or cultivated. Roads, the bake layer's paint cells and
/// lake beds are sources; <see cref="GroundPaint"/> asks all of them from ONE postfix on <c>WorldGenerator.GetBiomeHeight</c> (so the game's terrain builder writes the paint
/// into the build data's base mask, and a terrain cannot exist without its paint).
/// <para>
/// THREAD RULES. <see cref="MayCoverZone"/> and <see cref="CodeAt"/> run on the terrain builder thread (and on any thread that builds terrain): no Unity objects, no allocation,
/// no logging, no locks that the main thread can hold for long, and never throw (an exception is caught and costs that source for the call, once logged). The state they read
/// must be an immutable snapshot published with a volatile write.
/// </para>
/// </summary>
public interface IGroundPaintSource
{
    string Name { get; }

    /// <summary>A source with a higher order replaces a lower one where both answer non-zero: water beds 100, roads 200, the bake layer 300 (<see cref="GroundPaint.OrderWater"/>).</summary>
    int Order { get; }

    /// <summary>Cheap prefilter for the 64 m zone (zone index = floor((coordinate + 32) / 64)): false means the source certainly paints nothing in it.</summary>
    bool MayCoverZone(int zx, int zz);

    /// <summary>
    /// The paint of the 1 m cell [cellX, cellX + 1) x [cellZ, cellZ + 1): 0 none, 1 dirt, 2 paved, 3 cultivated (any other non-zero value paints as paved, as Better Continents does).
    /// <paramref name="naturalY"/> is the terrain height at the cell's vertex (absolute Y, sea level 30) as the postfixes of higher priority left it, for sources that keep off the water.
    /// </summary>
    byte CodeAt(int cellX, int cellZ, float naturalY);
}

/// <summary>
/// Ground paint, the shared seam. The terrain's paint mask is what the game's hoe and cultivator paint (red = dirt, green = cultivated, blue = paved) and what stops grass
/// (<c>Heightmap.IsCleared</c>: a channel over half). <b>Only r, g and b are ever written; alpha is never touched</b> (it is the Ashlands lava and the Mistlands mist).
/// <para>
/// A vertex at integer metres (X, Z) of a near terrain (scale 1) stands for the 1 m cell [X, X + 1) x [Z, Z + 1) (<c>Heightmap.IsCleared</c> reads it so); the cell belongs to the
/// zone floor((X + 32) / 64), at index (Z - (zz * 64 - 32)) * 64 + (X - (zx * 64 - 32)) of that zone's 64 x 64 cells. That is Better Continents' convention.
/// </para>
/// <para>
/// Why a registry and not BC10's consumer. BC10's <c>BakedPaint</c> read a zone's paint on thread-pool workers for the zones round the player and pushed it into the terrain that was already built
/// (<c>Tick</c>, <c>Offer</c>, <c>Repaint</c>): a terrain built before its paint arrived stayed bare until something painted it again. That is the bug of the 2026-10-12 fix (BC10 branch
/// feat/0.10.5-paint-reads, commit 2946e9b: after a teleport, login or respawn the painted zones beyond the first four read stayed bare until the player entered another zone; the fix asks the skipped
/// zones again on the next frames, nearest first). Here the paint is read WHEN THE TERRAIN IS BUILT, on the builder thread, from an immutable snapshot, so the class of bug cannot occur; the fix's
/// acceptance test (every painted point is painted after a teleport, whatever the order and time the tiles are built in) is kept as an offline test in scratchpad/fix/roads/harness (GroundTests).
/// </para>
/// <para>
/// The postfix runs at Harmony priority 350: after the heightmap, mountains, terrain delta and a paint map (400), before the road carve (300) and the polar removal (200).
/// It paints into NEAR terrain builds only (<see cref="BuilderContext.Near"/>), never into a gameplay <c>GetHeight</c> call, the distant ring or a pre-generation sample.
/// </para>
/// </summary>
public static class GroundPaint
{
    public const byte None = 0, Dirt = 1, Paved = 2, Cultivated = 3;

    /// <summary>Source orders. A bake layer's paint replaces a road's, which replaces a lake bed's.</summary>
    public const int OrderWater = 100, OrderRoads = 200, OrderLayer = 300;

    /// <summary>Harmony priority of the postfix (between the paint map at 400 and the road carve at 300; CONTRACT A5.4).</summary>
    public const int PatchPriority = 350;

    /// <summary>The colour a code paints with (alpha 1): 1 dirt (1,0,0), 2 paved (0,0,1), 3 cultivated (0,1,0); 0 gives clear black (callers do not write 0); anything else is paved.</summary>
    public static Color Of(byte code)
    {
        switch (code)
        {
            case 0: return new Color(0f, 0f, 0f, 0f);
            case Dirt: return new Color(1f, 0f, 0f, 1f);
            case Cultivated: return new Color(0f, 1f, 0f, 1f);
            default: return new Color(0f, 0f, 1f, 1f);
        }
    }

    /// <summary>Paints <paramref name="code"/> into a mask pixel: r, g and b are set, the alpha is kept. Code 0 changes nothing.</summary>
    public static void Write(ref Color mask, byte code)
    {
        if (code == None) return;
        float a = mask.a;
        mask = code == Dirt ? new Color(1f, 0f, 0f, a) : code == Cultivated ? new Color(0f, 1f, 0f, a) : new Color(0f, 0f, 1f, a);
    }

    /// <summary>The zone index of a whole-metre coordinate (a cell's X or Z): floor((v + 32) / 64).</summary>
    public static int ZoneOfCell(int v) => (v + 32) >> 6;

    // ------------------------------------------------------------------------------------------------------------ registry

    private static readonly object Gate = new object();
    private static IGroundPaintSource[] sources = new IGroundPaintSource[0];
    private static int revision;

    /// <summary>The registered sources, ascending by order (a copy-on-write array: read it once into a local).</summary>
    internal static IGroundPaintSource[] Sources => Volatile.Read(ref sources);

    /// <summary>Bumped whenever a source is registered or unregistered (per-thread zone memos compare it).</summary>
    public static int Revision => Volatile.Read(ref revision);

    public static int SourceCount => Volatile.Read(ref sources).Length;

    public static IReadOnlyList<string> SourceNames
    {
        get
        {
            IGroundPaintSource[] s = Volatile.Read(ref sources);
            var names = new List<string>(s.Length);
            foreach (IGroundPaintSource x in s) names.Add(x.Name + " (order " + x.Order + ")");
            return names;
        }
    }

    /// <summary>Adds a source (main thread). Registering the same object twice keeps one.</summary>
    public static void Register(IGroundPaintSource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<IGroundPaintSource>(sources);
            if (list.Contains(source)) return;
            list.Add(source);
            list.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Name, b.Name));
            Volatile.Write(ref sources, list.ToArray());
            Interlocked.Increment(ref revision);
        }
        GroundStatus.NoteRegistered("paint", source.Name);
    }

    public static void Unregister(IGroundPaintSource source)
    {
        if (source == null) return;
        lock (Gate)
        {
            var list = new List<IGroundPaintSource>(sources);
            if (!list.Remove(source)) return;
            Volatile.Write(ref sources, list.ToArray());
            Interlocked.Increment(ref revision);
        }
    }

    /// <summary>Raised on the main thread when a source says its paint changed (argument: the zones whose paint changed, null = everywhere).</summary>
    public static event Action<IGroundPaintSource, IReadOnlyList<Vector2s>?>? SourceChanged;

    /// <summary>
    /// A source's paint changed in these zones (null = everywhere): the loaded terrain that holds those cells is built again (frame-budgeted, through the Director's rebuild scheduler), so the
    /// new paint is written into its base mask and the grass follows. Paint that was taken away is simply absent from the new build. Main thread.
    /// A terrain tile at zone z holds the cells of zone z and the first row and column of zone z + 1, so the tiles at (z), (z - 1, z), (z, z - 1) and (z - 1, z - 1) are asked for.
    /// </summary>
    public static void Changed(IGroundPaintSource source, IReadOnlyList<Vector2s>? zones)
    {
        // every per-thread memo (this class's and the sources') drops what it remembers about a zone: the data under it has been replaced
        Interlocked.Increment(ref revision);
        try { SourceChanged?.Invoke(source, zones); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[GroundPaint] a SourceChanged handler failed: {ex.Message}"); }
        RebuildTerrainFor(zones, "ground paint: " + (source?.Name ?? "?"));
    }

    /// <summary>Asks for the loaded terrain tiles that hold the cells of these zones to be built again (null = all loaded tiles). Returns how many were queued (0 for "all": the scheduler decides).</summary>
    public static int RebuildTerrainFor(IReadOnlyList<Vector2s>? zones, string reason)
    {
        try
        {
            if (!WorldConfigStore.InWorld && !WorldConfigStore.WorldSizeKnown) return 0;
            if (zones == null)
            {
                RebuildScheduler.RequestAll(keepPlayerAboveGround: false);
                return 0;
            }
            var set = new HashSet<(int x, int z)>();
            foreach (Vector2s z in zones)
            {
                set.Add((z.x, z.y));
                set.Add((z.x - 1, z.y));
                set.Add((z.x, z.y - 1));
                set.Add((z.x - 1, z.y - 1));
            }
            return set.Count == 0 ? 0 : RebuildScheduler.RequestZones(set);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[GroundPaint] could not queue the terrain rebuild ({reason}): {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// What all sources together say about a cell (diagnostics: <c>bw_roads check</c>, the Utilities tab). Not the hot path: allocation-free but unmemoised.
    /// </summary>
    public static byte CodeAt(int cellX, int cellZ, float naturalY)
    {
        IGroundPaintSource[] s = Volatile.Read(ref sources);
        int zx = ZoneOfCell(cellX), zz = ZoneOfCell(cellZ);
        byte code = None;
        for (int i = 0; i < s.Length; i++)
        {
            try
            {
                if (!s[i].MayCoverZone(zx, zz)) continue;
                byte c = s[i].CodeAt(cellX, cellZ, naturalY);
                if (c != None) code = c;
            }
            catch { /* a failing source paints nothing */ }
        }
        return code;
    }

    // ------------------------------------------------------------------------------------------------------------ the postfix

    /// <summary>The sources that can cover one zone (what the per-thread memo remembers).</summary>
    private sealed class ActiveSources
    {
        public IGroundPaintSource[] Items = new IGroundPaintSource[4];
        public int Count;
    }

    private sealed class ZoneMemo
    {
        public readonly ZoneMemo2<ActiveSources> Zones = new ZoneMemo2<ActiveSources>();
    }

    [ThreadStatic] private static ZoneMemo? memo;

    /// <summary>
    /// The paint for one vertex: the highest-order source that answers non-zero. Called by the postfix; public so a harness can drive the same code. Returns 0 when nothing paints the cell.
    /// </summary>
    internal static byte Resolve(float wx, float wz, float naturalY)
    {
        IGroundPaintSource[] all = Volatile.Read(ref sources);
        if (all.Length == 0) return None;
        int x = (int)Math.Floor((double)wx + 0.5), z = (int)Math.Floor((double)wz + 0.5);
        int zx = (x + 32) >> 6, zz = (z + 32) >> 6;
        ZoneMemo m = memo ??= new ZoneMemo();
        int rev = Volatile.Read(ref revision);
        if (!m.Zones.TryGet(zx, zz, rev, out ActiveSources? active) || active == null)
        {
            active = new ActiveSources();
            if (active.Items.Length < all.Length) active.Items = new IGroundPaintSource[all.Length];
            for (int i = 0; i < all.Length; i++)
                if (all[i].MayCoverZone(zx, zz)) active.Items[active.Count++] = all[i];
            m.Zones.Put(zx, zz, rev, active);
        }
        byte code = None;
        for (int i = 0; i < active.Count; i++)
        {
            byte c = active.Items[i].CodeAt(x, z, naturalY);
            if (c != None) code = c;
        }
        return code;
    }
}

/// <summary>
/// WorldGenerator.GetBiomeHeight, ground paint (priority 350, a void postfix). Runs on the HeightmapBuilder thread: the early outs come first and are a volatile read and a thread-static read;
/// the whole body is in a try/catch (an exception on that thread would end it and the main thread would wait for it for ever), and the first failure is logged once.
/// </summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
internal static class GroundPaintPatch
{
    private static readonly GroundLatch Latch = new GroundLatch("ground paint");

    [HarmonyPriority(GroundPaint.PatchPriority)]
    private static void Postfix(float wx, float wy, bool preGeneration, float __result, ref Color mask)
    {
        if (preGeneration) return;
        try
        {
            if (GroundPaint.Sources.Length == 0 || !BuilderContext.Near) return;
            byte code = GroundPaint.Resolve(wx, wy, __result);
            if (code != GroundPaint.None) GroundPaint.Write(ref mask, code);
        }
        catch (Exception ex)
        {
            Latch.Report(ex);
        }
    }
}

/// <summary>A source that serves a zone's 64 x 64 paint cells from a lookup (the bake layer's paint). The lookup is the source's whole interface to the data.</summary>
public sealed class CellPaintSource : IGroundPaintSource
{
    public const int Side = 64, Cells = Side * Side;
    private readonly Func<int, int, byte[]?> read;

    /// <summary>
    /// <paramref name="read"/>(zx, zz) returns the zone's 4096 cells (index (cellZ - (zz * 64 - 32)) * 64 + (cellX - (zx * 64 - 32)), values 0..3) or null when the zone has no paint.
    /// It runs on the terrain builder thread: it must be thread-safe, return arrays that are never modified afterwards, and be cheap for a repeated call (a bounded cache). It must not throw.
    /// </summary>
    public CellPaintSource(string name, int order, Func<int, int, byte[]?> read)
    {
        Name = name;
        Order = order;
        this.read = read ?? throw new ArgumentNullException(nameof(read));
    }

    public string Name { get; }
    public int Order { get; }

    public bool MayCoverZone(int zx, int zz)
    {
        byte[]? cells = read(zx, zz);
        return cells != null && cells.Length == Cells;
    }

    // two entries per thread: a vertex scan asks the same zone thousands of times, and a 65-vertex tile alternates between two zones along every row
    private sealed class Last { public CellPaintSource? Owner; public readonly ZoneMemo2<byte[]> Zones = new ZoneMemo2<byte[]>(); }
    [ThreadStatic] private static Last? last;

    public byte CodeAt(int cellX, int cellZ, float naturalY)
    {
        int zx = (cellX + 32) >> 6, zz = (cellZ + 32) >> 6;
        Last l = last ??= new Last();
        int rev = GroundPaint.Revision;                       // bumped by GroundPaint.Changed: the cells under a remembered zone may have been replaced
        if (!ReferenceEquals(l.Owner, this)) { l.Owner = this; l.Zones.Clear(); }
        if (!l.Zones.TryGet(zx, zz, rev, out byte[]? got))
        {
            got = read(zx, zz);
            l.Zones.Put(zx, zz, rev, got);
        }
        byte[]? cells = got;
        if (cells == null || cells.Length != Cells) return GroundPaint.None;
        int ix = cellX - (zx * 64 - 32), iz = cellZ - (zz * 64 - 32);
        return cells[iz * Side + ix];
    }
}

/// <summary>
/// A two-entry memo of "the answer for the zone (zx, zz)", for a [ThreadStatic] field of a ground source. A terrain tile has 65 vertices a side, so a scan alternates between two zones along every row; one entry
/// would be asked again 130 times a tile. The entries carry the <see cref="GroundPaint.Revision"/> they were made at: after <see cref="GroundPaint.Changed"/> nothing remembered is used. Not thread-safe: one per thread.
/// </summary>
public sealed class ZoneMemo2<T> where T : class
{
    private int zx0 = int.MinValue, zz0, rev0 = -1;
    private T? v0;
    private int zx1 = int.MinValue, zz1, rev1 = -1;
    private T? v1;

    /// <summary>True when the zone's answer is remembered for this revision (the answer may be null: "nothing here").</summary>
    public bool TryGet(int zx, int zz, int rev, out T? value)
    {
        if (zx == zx0 && zz == zz0 && rev == rev0) { value = v0; return true; }
        if (zx == zx1 && zz == zz1 && rev == rev1)
        {
            // most recently used first
            int tx = zx0, tz = zz0, tr = rev0; T? tv = v0;
            zx0 = zx1; zz0 = zz1; rev0 = rev1; v0 = v1;
            zx1 = tx; zz1 = tz; rev1 = tr; v1 = tv;
            value = v0;
            return true;
        }
        value = null;
        return false;
    }

    public void Put(int zx, int zz, int rev, T? value)
    {
        zx1 = zx0; zz1 = zz0; rev1 = rev0; v1 = v0;
        zx0 = zx; zz0 = zz; rev0 = rev; v0 = value;
    }

    public void Clear()
    {
        zx0 = zx1 = int.MinValue; rev0 = rev1 = -1; v0 = v1 = null;
    }
}
