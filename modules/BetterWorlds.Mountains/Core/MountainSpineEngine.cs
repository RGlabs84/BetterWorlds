using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Mountains.Core;

/// <summary>
/// Holds the two copies of the mountain data:
///   * <see cref="Ranges"/> / <see cref="ActiveRange"/>: the EDITABLE working copy the Studio tab changes (main thread only);
///   * <see cref="Current"/>: the IMMUTABLE published <see cref="MountainSet"/> that terrain generation (worker threads) reads.
/// Editing never touches the published set; <see cref="Publish"/> builds a new one and swaps it with one volatile write.
/// </summary>
public static class MountainSpineEngine
{
    public static readonly List<MountainRange> Ranges = new();
    public static MountainRange ActiveRange = new();
    public static int ActiveIndex { get; private set; }

    private static MountainSet current = MountainSet.Empty;

    /// <summary>Published set. Read ONCE into a local per patch invocation.</summary>
    internal static MountainSet Current => Volatile.Read(ref current);

    /// <summary>Last load summary / error for the tab.</summary>
    internal static string LastLoad { get; private set; } = "";

    static MountainSpineEngine()
    {
        ResetWorkingCopy();
    }

    // ---------------------------------------------------------------- working copy

    internal static void ResetWorkingCopy()
    {
        Ranges.Clear();
        ActiveRange = new MountainRange();
        Ranges.Add(ActiveRange);
        ActiveIndex = 0;
    }

    public static void SelectRange(int index)
    {
        if (Ranges.Count == 0) { ResetWorkingCopy(); return; }
        ActiveIndex = Mathf.Clamp(index, 0, Ranges.Count - 1);
        ActiveRange = Ranges[ActiveIndex];
    }

    public static MountainRange AddRange()
    {
        var range = new MountainRange { name = $"Mountain Range {Ranges.Count + 1}" };
        Ranges.Add(range);
        SelectRange(Ranges.Count - 1);
        return range;
    }

    public static void RemoveActiveRange()
    {
        if (Ranges.Count == 0) return;
        Ranges.RemoveAt(ActiveIndex);
        if (Ranges.Count == 0) ResetWorkingCopy();
        else SelectRange(Math.Min(ActiveIndex, Ranges.Count - 1));
    }

    // ---------------------------------------------------------------- published snapshot

    /// <summary>
    /// A Better Continents v11/v12 world (BC10 owns the terrain): while set, nothing can be published but the empty set, so the Mountains
    /// postfixes stay identity whatever the working copy holds. Set once per world by the module.
    /// </summary>
    internal static volatile bool Frozen;

    /// <summary>The ranges the game is using now (a deep copy), to diff the next edit against: the area to regenerate is what changed.</summary>
    internal static List<MountainRange> PublishedRanges { get; private set; } = new();

    /// <summary>Builds an immutable set from the working copy and publishes it.</summary>
    internal static void Publish()
    {
        // Frozen = a Better Continents v11/v12 world; BC_LegacyMode = the Director's "BC Legacy" switch (vanilla terrain). Either way the ranges stay
        // out of the terrain, whatever the working copy holds and whoever asks for a publish (file reload, the studio's Apply, a design edit).
        if (Frozen || BetterWorldsDirector.BC_LegacyMode) { PublishEmpty(); return; }
        Volatile.Write(ref current, MountainSet.Build(Ranges));
        PublishedRanges = MountainsDiff.Copy(Ranges);
    }

    internal static void PublishEmpty()
    {
        Volatile.Write(ref current, MountainSet.Empty);
        PublishedRanges = new List<MountainRange>();
    }

    /// <summary>Elevation the ranges give at (wx, wz) over the given base height (uses the published set).</summary>
    public static float EvaluateElevationAt(float wx, float wz, float baseHeight)
        => Current.Apply(wx, wz, baseHeight);

    /// <summary>True when (wx, wz) is inside a published range corridor.</summary>
    public static bool IsInsideCorridor(float wx, float wz) => Current.InCorridor(wx, wz);

    // ---------------------------------------------------------------- JSON

    [Serializable]
    internal sealed class RangeListWrapper
    {
        public List<MountainRange> ranges = new();
    }

    /// <summary>Limits applied to every mountains.json that is loaded (also one a remote admin uploaded in design mode): nothing here can be exceeded by a file the studio wrote.</summary>
    internal const int MaxRanges = 64, MaxNodesPerRange = 256, MaxNameLength = 120;
    /// <summary>
    /// Nodes must lie inside the world: Valheim's biome grid and zone system stop at the world's total radius (World Size + Edge Size of its world.json: 10 500 m for a
    /// vanilla-sized world, up to 102 000 m). At the main menu there is no world yet and a template may be for a world of any size, so nothing smaller than the largest
    /// possible world applies there (<see cref="WorldExtent.PlayableRadius"/>).
    /// </summary>
    internal static float WorldRadius => WorldExtent.PlayableRadius();

    /// <summary>
    /// Parses mountains.json text into a list of sanitised ranges. Returns false (leaving the working copy alone) on malformed JSON.
    /// Sanitising: at most <see cref="MaxRanges"/> ranges and <see cref="MaxNodesPerRange"/> nodes per range (the rest is cut off); node X/Z non-finite
    /// = node dropped, outside the world radius = moved onto it; peaks 50..600, width 20..5000, sharpness 0.5..3, jaggedness 0..1, non-finite = default;
    /// null entries and ranges whose every node was invalid are dropped; names are cut to <see cref="MaxNameLength"/> characters. A file inside
    /// the limits (everything the studio writes) comes out unchanged. One warning line summarises what was changed.
    /// </summary>
    internal static bool TryParse(string? json, out List<MountainRange> parsed, out string summary)
    {
        parsed = new List<MountainRange>();
        summary = "";
        if (!BetterJson.TryDeserialize(json, out RangeListWrapper? wrapper, out string? error) || wrapper == null)
        {
            summary = "invalid JSON: " + (error ?? "unknown error");
            return false;
        }

        int clamped = 0, dropped = 0, rangesCut = 0, nodesCut = 0, rangesDropped = 0, moved = 0;
        float worldRadius = WorldRadius;                // the world's size, read once for the whole file
        List<MountainRange> source = wrapper.ranges ?? new List<MountainRange>();
        foreach (MountainRange r in source)
        {
            if (r == null) { rangesDropped++; continue; }
            if (parsed.Count >= MaxRanges) { rangesCut++; continue; }
            r.name = string.IsNullOrWhiteSpace(r.name) ? "Mountain Range" : r.name;
            if (r.name.Length > MaxNameLength) { r.name = r.name.Substring(0, MaxNameLength); clamped++; }
            r.nodes ??= new List<MountainNode>();
            r.width = Sanitize(r.width, 500f, 20f, 5000f, ref clamped);
            r.maxHeight = Sanitize(r.maxHeight, 280f, MountainRange.MinPeak, MountainRange.MaxPeak, ref clamped);
            r.sharpness = Sanitize(r.sharpness, 1.2f, 0.5f, 3.0f, ref clamped);
            r.jaggedness = Sanitize(r.jaggedness, 0.2f, 0f, 1.0f, ref clamped);

            int fileNodes = r.nodes.Count;
            var kept = new List<MountainNode>(Math.Min(fileNodes, MaxNodesPerRange));
            foreach (MountainNode n in r.nodes)
            {
                if (n == null || !IsFinite(n.x) || !IsFinite(n.z)) { dropped++; continue; }
                if (kept.Count >= MaxNodesPerRange) { nodesCut++; continue; }
                float dist = (float)Math.Sqrt((double)n.x * n.x + (double)n.z * n.z);
                if (dist > worldRadius)
                {
                    float k = worldRadius / dist;
                    n.x *= k; n.z *= k;
                    moved++;
                }
                n.height = Sanitize(n.height, r.maxHeight, MountainRange.MinPeak, MountainRange.MaxPeak, ref clamped);
                kept.Add(n);
            }
            if (fileNodes > 0 && kept.Count == 0) { rangesDropped++; continue; }       // every node was invalid: nothing to keep (an intentionally empty range stays)
            r.nodes = kept;
            parsed.Add(r);
        }

        summary = $"{parsed.Count} range(s)";
        if (clamped > 0) summary += $", {clamped} value(s) clamped to the engine limits (peaks 50-600 m, width 20-5000 m)";
        if (dropped > 0) summary += $", {dropped} invalid node(s) dropped";
        if (moved > 0) summary += $", {moved} node(s) moved inside the world radius ({worldRadius:F0} m)";
        if (nodesCut > 0) summary += $", {nodesCut} node(s) beyond the limit of {MaxNodesPerRange} per range cut off";
        if (rangesCut > 0) summary += $", {rangesCut} range(s) beyond the limit of {MaxRanges} cut off";
        if (rangesDropped > 0) summary += $", {rangesDropped} invalid range(s) dropped (null, or every node invalid)";
        if (clamped + dropped + moved + nodesCut + rangesCut + rangesDropped > 0)
            BetterWorldsDirector.Log?.LogWarning($"[BetterMountains] mountains.json was sanitised on load: {summary}.");
        return true;
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private static float Sanitize(float v, float fallback, float min, float max, ref int clamped)
    {
        if (!IsFinite(v)) { clamped++; return fallback; }
        if (v < min) { clamped++; return min; }
        if (v > max) { clamped++; return max; }
        return v;
    }

    /// <summary>Replaces the working copy with the parsed ranges (at least one range always exists for the tab).</summary>
    internal static void ReplaceWorkingCopy(List<MountainRange> ranges)
    {
        Ranges.Clear();
        Ranges.AddRange(ranges);
        if (Ranges.Count == 0) Ranges.Add(new MountainRange());
        SelectRange(0);
    }

    /// <summary>Loads mountains.json text into the working copy AND publishes it. Used when a world (or the menu template) loads.</summary>
    internal static bool LoadAndPublish(string? json, out string summary)
    {
        bool ok = TryParse(json, out List<MountainRange> parsed, out summary);
        if (ok)
        {
            ReplaceWorkingCopy(parsed);
            Publish();
        }
        LastLoad = summary;
        return ok;
    }

    /// <summary>The working copy as mountains.json text: exactly { "ranges": [ ... ] }.</summary>
    internal static string ToJson()
        => BetterJson.ToJson(new RangeListWrapper { ranges = Ranges }, true);
}
