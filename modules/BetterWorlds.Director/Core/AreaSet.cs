using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The area of a design edit: one or more world rectangles (Water-design 3.12 item 2). A river 20 km long has a bounding box of hundreds of thousands of zones but a corridor of a few hundred,
/// so an edit says WHICH rectangles changed and the pipeline counts the zones they touch (not the box), asks the protected-zones check about those, regenerates those, and rebuilds the terrain
/// tiles near those. Immutable; one rectangle is the old single-area case. "Everywhere" is not an AreaSet: callers use null for the whole world, as before.
/// </summary>
public sealed class AreaSet
{
    /// <summary>More rectangles than this are merged (overlapping or touching ones first, then the nearest) so a wire message and a zone count stay small.</summary>
    public const int MaxRects = 512;

    private readonly WorldRect[] rects;
    private int zoneCount = -1;

    /// <summary>The rectangle that holds every part.</summary>
    public WorldRect Bounds { get; }

    public IReadOnlyList<WorldRect> Rects => rects;
    public int RectCount => rects.Length;

    private AreaSet(WorldRect[] rects)
    {
        this.rects = rects;
        WorldRect b = rects[0];
        for (int i = 1; i < rects.Length; i++) b = WorldRect.Union(b, rects[i]);
        Bounds = b;
    }

    // ---- making one

    /// <summary>One rectangle; null when it is not finite.</summary>
    public static AreaSet? From(WorldRect rect) => rect.IsFinite ? new AreaSet(new[] { rect }) : null;

    public static AreaSet? From(WorldRect? rect) => rect.HasValue ? From(rect.Value) : null;

    /// <summary>These rectangles (non-finite ones dropped). Null when none is left. More than <see cref="MaxRects"/> are merged.</summary>
    public static AreaSet? From(IEnumerable<WorldRect> source)
    {
        var list = new List<WorldRect>();
        foreach (WorldRect r in source) if (r.IsFinite) list.Add(r);
        if (list.Count == 0) return null;
        if (list.Count > MaxRects) list = Coalesce(list);
        return new AreaSet(list.ToArray());
    }

    /// <summary>
    /// These zones (zone = round(position / 64)) as rectangles: each row's runs of neighbours become one rectangle, and rows with the same run are stacked into one. A road network of thousands
    /// of zones comes out as tens or hundreds of rectangles.
    /// </summary>
    public static AreaSet? FromZones(IEnumerable<(int x, int z)> zones)
    {
        var byRow = new SortedDictionary<int, List<int>>();
        foreach (var (x, z) in zones)
        {
            if (!byRow.TryGetValue(z, out List<int>? xs)) byRow[z] = xs = new List<int>();
            xs.Add(x);
        }
        if (byRow.Count == 0) return null;
        // runs per row
        var runs = new List<(int z, int x0, int x1)>();
        foreach (var kv in byRow)
        {
            List<int> xs = kv.Value;
            xs.Sort();
            int start = xs[0], prev = xs[0];
            for (int i = 1; i < xs.Count; i++)
            {
                if (xs[i] == prev) continue;
                if (xs[i] == prev + 1) { prev = xs[i]; continue; }
                runs.Add((kv.Key, start, prev));
                start = prev = xs[i];
            }
            runs.Add((kv.Key, start, prev));
        }
        // stack equal runs of consecutive rows
        var open = new Dictionary<(int x0, int x1), (int z0, int z1)>();
        var done = new List<WorldRect>();
        int lastRow = int.MinValue;
        void Flush(IEnumerable<KeyValuePair<(int x0, int x1), (int z0, int z1)>> items)
        {
            foreach (var kv in items) done.Add(ZoneRect(kv.Key.x0, kv.Key.x1, kv.Value.z0, kv.Value.z1));
        }
        foreach (var group in runs.GroupBy(r => r.z))
        {
            int z = group.Key;
            var next = new Dictionary<(int x0, int x1), (int z0, int z1)>();
            foreach (var r in group)
            {
                var key = (r.x0, r.x1);
                if (z == lastRow + 1 && open.TryGetValue(key, out var span)) { next[key] = (span.z0, z); open.Remove(key); }
                else next[key] = (z, z);
            }
            Flush(open);
            open = next;
            lastRow = z;
        }
        Flush(open);
        return From(done);
    }

    private static WorldRect ZoneRect(int x0, int x1, int z0, int z1)
        => new WorldRect(x0 * 64f - 32f, z0 * 64f - 32f, x1 * 64f + 32f, z1 * 64f + 32f);

    private static List<WorldRect> Coalesce(List<WorldRect> list)
    {
        // 1. merge rectangles that overlap or touch, repeatedly, 2. then merge the pair whose union adds the least area until the count fits
        bool changed = true;
        while (changed && list.Count > MaxRects)
        {
            changed = false;
            for (int i = 0; i < list.Count && list.Count > MaxRects; i++)
                for (int j = list.Count - 1; j > i; j--)
                    if (Touch(list[i], list[j])) { list[i] = WorldRect.Union(list[i], list[j]); list.RemoveAt(j); changed = true; }
        }
        while (list.Count > MaxRects)
        {
            int bi = 0, bj = 1;
            double best = double.MaxValue;
            // (a sampled search: merging the neighbours in the list order is what a corridor needs; never O(n^2) over thousands)
            for (int i = 0; i + 1 < list.Count; i++)
            {
                double extra = Area(WorldRect.Union(list[i], list[i + 1])) - Area(list[i]) - Area(list[i + 1]);
                if (extra < best) { best = extra; bi = i; bj = i + 1; }
            }
            list[bi] = WorldRect.Union(list[bi], list[bj]);
            list.RemoveAt(bj);
        }
        return list;
    }

    private static bool Touch(WorldRect a, WorldRect b) => !(b.MaxX < a.MinX || b.MinX > a.MaxX || b.MaxZ < a.MinZ || b.MinZ > a.MaxZ);
    private static double Area(WorldRect r) => (double)r.Width * r.Depth;

    // ---- combining

    public static AreaSet Union(AreaSet a, AreaSet b)
    {
        var list = new List<WorldRect>(a.rects.Length + b.rects.Length);
        list.AddRange(a.rects);
        list.AddRange(b.rects);
        if (list.Count > MaxRects) list = Coalesce(list);
        return new AreaSet(list.ToArray());
    }

    /// <summary>Every rectangle grown by <paramref name="margin"/> metres on each side.</summary>
    public AreaSet Expand(float margin) => new AreaSet(rects.Select(r => r.Expand(margin)).ToArray());

    public bool SameAs(AreaSet? other)
    {
        if (other == null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (rects.Length != other.rects.Length) return false;
        for (int i = 0; i < rects.Length; i++)
        {
            WorldRect a = rects[i], b = other.rects[i];
            if (a.MinX != b.MinX || a.MinZ != b.MinZ || a.MaxX != b.MaxX || a.MaxZ != b.MaxZ) return false;
        }
        return true;
    }

    // ---- questions

    public bool Contains(float x, float z)
    {
        if (!Bounds.Contains(x, z)) return false;
        foreach (WorldRect r in rects) if (r.Contains(x, z)) return true;
        return false;
    }

    /// <summary>A cheap first test: the zone (zone = round(position / 64)) is within the bounding rectangle.</summary>
    public bool BoundsTouchZone(int zx, int zz) => Bounds.Intersects(ZoneRect(zx, zx, zz, zz));

    /// <summary>Whether any part reaches the rectangle.</summary>
    public bool Intersects(WorldRect other)
    {
        if (!Bounds.Intersects(other)) return false;
        foreach (WorldRect r in rects) if (r.Intersects(other)) return true;
        return false;
    }

    /// <summary>The zones (zone = round(position / 64)) that any part touches, clamped to the zones the running world has, each once. Saturates at <see cref="int.MaxValue"/>.</summary>
    public int ZoneCount
    {
        get
        {
            if (zoneCount >= 0) return zoneCount;
            long total = 0;
            foreach (var kv in Spans()) foreach (var (a, b) in kv.Value) total += (long)b - a + 1;
            return zoneCount = (int)Math.Min(total, int.MaxValue);
        }
    }

    /// <summary>The zones, row by row (each once). Only for areas of a modest size: callers that may hold a huge area use the zone loops of the regenerator, which switch to the generated zones.</summary>
    public IEnumerable<(int x, int z)> Zones()
    {
        foreach (var kv in Spans().OrderBy(k => k.Key))
            foreach (var (a, b) in kv.Value)
                for (int x = a; x <= b; x++) yield return (x, kv.Key);
    }

    /// <summary>Zone rows -> merged, sorted x intervals.</summary>
    private Dictionary<int, List<(int a, int b)>> Spans()
    {
        var rows = new Dictionary<int, List<(int a, int b)>>();
        foreach (WorldRect r in rects)
        {
            if (!DesignZones.Range(r, out int x0, out int x1, out int z0, out int z1)) continue;
            for (int z = z0; z <= z1; z++)
            {
                if (!rows.TryGetValue(z, out List<(int, int)>? list)) rows[z] = list = new List<(int, int)>();
                list.Add((x0, x1));
            }
        }
        foreach (var kv in rows.ToList())
        {
            List<(int a, int b)> list = kv.Value;
            list.Sort((p, q) => p.a != q.a ? p.a.CompareTo(q.a) : p.b.CompareTo(q.b));
            var merged = new List<(int a, int b)>(list.Count);
            (int a, int b) cur = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                if (list[i].a <= cur.b + 1) cur.b = Math.Max(cur.b, list[i].b);
                else { merged.Add(cur); cur = list[i]; }
            }
            merged.Add(cur);
            rows[kv.Key] = merged;
        }
        return rows;
    }

    public override string ToString()
        => rects.Length == 1 ? Bounds.ToString() : $"{rects.Length} rectangles in {Bounds}";

    // ---- the wire and conversions

    public void Write(BinaryWriter bw)
    {
        bw.Write((ushort)rects.Length);
        foreach (WorldRect r in rects) { bw.Write(r.MinX); bw.Write(r.MinZ); bw.Write(r.MaxX); bw.Write(r.MaxZ); }
    }

    public void Write(ZPackage pkg)
    {
        pkg.Write(rects.Length);
        foreach (WorldRect r in rects) { pkg.Write(r.MinX); pkg.Write(r.MinZ); pkg.Write(r.MaxX); pkg.Write(r.MaxZ); }
    }

    /// <summary>Reads what <see cref="Write(BinaryWriter)"/> wrote. Null for a message that is not a valid area (a count outside 1..<see cref="MaxRects"/>, a number that is not finite): the caller treats it as the whole world.</summary>
    public static AreaSet? Read(BinaryReader br)
    {
        int n = br.ReadUInt16();
        if (n < 1 || n > MaxRects) return null;
        var list = new List<WorldRect>(n);
        bool ok = true;
        for (int i = 0; i < n; i++)
        {
            var r = new WorldRect(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
            if (!r.IsFinite) ok = false;
            list.Add(r);
        }
        return ok ? new AreaSet(list.ToArray()) : null;
    }

    public static AreaSet? Read(ZPackage pkg)
    {
        int n = pkg.ReadInt();
        if (n < 1 || n > MaxRects) return null;
        var list = new List<WorldRect>(n);
        bool ok = true;
        for (int i = 0; i < n; i++)
        {
            var r = new WorldRect(pkg.ReadSingle(), pkg.ReadSingle(), pkg.ReadSingle(), pkg.ReadSingle());
            if (!r.IsFinite) ok = false;
            list.Add(r);
        }
        return ok ? new AreaSet(list.ToArray()) : null;
    }

    /// <summary>A single rectangle is an area (and a null one is "nowhere in particular": the whole world, as everywhere in the pipeline).</summary>
    public static implicit operator AreaSet?(WorldRect? rect) => rect.HasValue ? From(rect.Value) : null;

    /// <summary>The bounding rectangle (null for no area).</summary>
    public static implicit operator WorldRect?(AreaSet? area) => area?.Bounds;
}
