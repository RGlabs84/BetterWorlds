using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Mountains.Core;

/// <summary>
/// Which part of the world a change to the mountain ranges can affect, as a pure function of the old and the new range lists (unit-tested).
/// A range only changes the ground inside its corridor, so the affected area is the bounding box of the range's dots plus its width, for every range
/// that is new, gone, or different (matched by content, so reordering ranges changes nothing, and moving one dot only reports that one range - old
/// and new position both, because the ground under the OLD position changes too).
/// </summary>
internal static class MountainsDiff
{
    /// <summary>
    /// True when the ranges differ. <paramref name="area"/> is then the union of the bounding boxes of the changed ranges (old and new), or null if
    /// the changed ranges have no dots at all (nothing on the ground changes, e.g. an empty range was added).
    /// </summary>
    public static bool TryChangedArea(IReadOnlyList<MountainRange> oldRanges, IReadOnlyList<MountainRange> newRanges, out WorldRect? area)
    {
        area = null;
        var counts = new Dictionary<string, int>();
        foreach (MountainRange r in oldRanges)
        {
            string k = Key(r);
            counts[k] = counts.TryGetValue(k, out int c) ? c + 1 : 1;
        }

        bool changed = false;
        var unmatchedNew = new List<MountainRange>();
        foreach (MountainRange r in newRanges)
        {
            string k = Key(r);
            if (counts.TryGetValue(k, out int c) && c > 0) counts[k] = c - 1;
            else { unmatchedNew.Add(r); changed = true; }
        }

        var unmatchedOld = new List<MountainRange>();
        foreach (MountainRange r in oldRanges)
        {
            string k = Key(r);
            if (counts.TryGetValue(k, out int c) && c > 0) { counts[k] = c - 1; unmatchedOld.Add(r); changed = true; }
        }
        if (!changed) return false;

        foreach (MountainRange r in unmatchedNew) area = WorldRect.Union(area, Bounds(r));
        foreach (MountainRange r in unmatchedOld) area = WorldRect.Union(area, Bounds(r));
        return true;
    }

    /// <summary>The dots' bounding box expanded by the range's width; null for a range with no usable dots.</summary>
    public static WorldRect? Bounds(MountainRange r)
    {
        if (r.nodes == null || r.nodes.Count == 0) return null;
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        int n = 0;
        foreach (MountainNode node in r.nodes)
        {
            if (node == null || float.IsNaN(node.x) || float.IsNaN(node.z) || float.IsInfinity(node.x) || float.IsInfinity(node.z)) continue;
            if (node.x < minX) minX = node.x;
            if (node.x > maxX) maxX = node.x;
            if (node.z < minZ) minZ = node.z;
            if (node.z > maxZ) maxZ = node.z;
            n++;
        }
        if (n == 0) return null;
        float width = float.IsNaN(r.width) || float.IsInfinity(r.width) ? 500f : System.Math.Max(r.width, 20f);
        return new WorldRect(minX, minZ, maxX, maxZ).Expand(width);
    }

    /// <summary>A canonical text of everything about a range that the ground depends on (the name does not count).</summary>
    public static string Key(MountainRange r)
    {
        var sb = new StringBuilder(64 + (r.nodes?.Count ?? 0) * 24);
        CultureInfo ci = CultureInfo.InvariantCulture;
        sb.Append(r.enabled ? '1' : '0').Append('|')
          .Append(r.width.ToString("R", ci)).Append('|').Append(r.sharpness.ToString("R", ci)).Append('|')
          .Append(r.jaggedness.ToString("R", ci)).Append('|').Append(r.maxHeight.ToString("R", ci));
        if (r.nodes != null)
            foreach (MountainNode n in r.nodes)
                if (n != null) sb.Append('|').Append(n.x.ToString("R", ci)).Append(',').Append(n.z.ToString("R", ci)).Append(',').Append(n.height.ToString("R", ci));
        return sb.ToString();
    }

    /// <summary>A deep copy of a range list (the published ranges are remembered to diff against the next edit).</summary>
    public static List<MountainRange> Copy(IReadOnlyList<MountainRange> ranges)
    {
        var copy = new List<MountainRange>(ranges.Count);
        foreach (MountainRange r in ranges) if (r != null) copy.Add(r.Clone());
        return copy;
    }

    /// <summary>A cheap fingerprint of the editable ranges (the tab compares it every frame to notice an edit).</summary>
    public static int Fingerprint(IReadOnlyList<MountainRange> ranges)
    {
        unchecked
        {
            int h = 17 + ranges.Count;
            foreach (MountainRange r in ranges)
            {
                h = h * 31 + (r.enabled ? 1 : 0);
                h = h * 31 + r.width.GetHashCode();
                h = h * 31 + r.sharpness.GetHashCode();
                h = h * 31 + r.jaggedness.GetHashCode();
                h = h * 31 + r.maxHeight.GetHashCode();
                if (r.nodes == null) continue;
                h = h * 31 + r.nodes.Count;
                foreach (MountainNode n in r.nodes)
                {
                    if (n == null) continue;
                    h = h * 31 + n.x.GetHashCode();
                    h = h * 31 + n.z.GetHashCode();
                    h = h * 31 + n.height.GetHashCode();
                }
            }
            return h;
        }
    }
}
