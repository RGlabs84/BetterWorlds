using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>What an edit does to the natural objects (trees, rocks, spawners...) of the zones it changes.</summary>
internal enum RegenChoice
{
    /// <summary>Terrain and biomes are rebuilt; no object is touched.</summary>
    None = 0,
    /// <summary>The zones of the edit's own area are regenerated (a brush stroke).</summary>
    Area = 1,
    /// <summary>Only the zones that are loaded right now.</summary>
    Loaded = 2,
    /// <summary>Every zone the world has generated inside the area (the whole map for a global edit).</summary>
    World = 3
}

/// <summary>
/// What a regeneration of an area would do, as <see cref="ZoneRegenerator.Preview(IEnumerable{Vector2s}, RegenOptions?)"/> found out (the same decisions as a real run): the numbers behind the
/// confirmations. The scan is asynchronous, so a preview may still be running (<see cref="IsComplete"/> false); a preview made by the tests is complete at once.
/// </summary>
internal sealed class RegenPreview
{
    /// <summary>The scan has ended. The numbers are final then.</summary>
    public bool IsComplete = true;
    /// <summary>The regenerator would not scan (no world, the world's locations still generating...). <see cref="Message"/> says why.</summary>
    public bool Rejected;
    public string Message = "";
    public Func<float>? ProgressFn;
    public Action? CancelFn;
    public float Progress => IsComplete ? 1f : (ProgressFn?.Invoke() ?? 0f);

    /// <summary>Generated zones that would be reset (zones nobody has visited need nothing: they generate with the new terrain when first visited).</summary>
    public int Zones;
    public long Objects;
    public int LoadedZones;
    public long LoadedObjects;
    /// <summary>The regenerator's own estimate for all of <see cref="Zones"/> (0 = unknown, the rough rule below is used).</summary>
    public double Seconds;
    /// <summary>Zones that hold player builds, wards, beds, portals, tombstones (or share a location with such a zone): they are skipped, so terrain edits there leave the builds as they are.</summary>
    public readonly List<(int x, int z)> Protected = new();
    public int ProtectedTotal;
    /// <summary>Zones skipped for being next to such a zone, and zones skipped because a location in them no longer fits the terrain (and has no spot that does).</summary>
    public int NearProtected, LocationInvalid;
    /// <summary>Locations that would be moved inside their zone to fit the new terrain: how many, and the first few (name, metres).</summary>
    public int MovedTotal;
    public readonly List<(string name, float metres)> Moved = new();
    /// <summary>The scan stopped before it saw everything: the numbers are a lower bound.</summary>
    public bool Incomplete;

    public double EstimatedSeconds(RegenChoice choice)
    {
        double all = Seconds > 0 ? Seconds : Zones * 0.05 + Objects / 20000.0;
        if (choice != RegenChoice.Loaded) return all;
        return Zones <= 0 ? 0 : all * Math.Min(1.0, (double)LoadedZones / Zones);
    }

    public static string Duration(double seconds)
    {
        if (seconds < 90) return "about " + Math.Max(1, (int)Math.Round(seconds)) + " s";
        if (seconds < 5400) return "about " + (int)Math.Round(seconds / 60.0) + " min";
        return "about " + (seconds / 3600.0).ToString("0.0") + " h";
    }

    /// <summary>"Eikthyrnir (12 m), ..." - the locations that would move.</summary>
    public string MovedText()
    {
        if (MovedTotal == 0) return "";
        var parts = new List<string>();
        foreach (var (name, metres) in Moved) parts.Add($"{name} ({metres:0} m)");
        return string.Join(", ", parts) + (MovedTotal > Moved.Count ? $", and {MovedTotal - Moved.Count} more" : "");
    }
}

/// <summary>
/// Zone arithmetic for the previews (a zone is 64 m around n * 64). The zone ids the world reaches follow its size: the game's own sectors are 512 x 512 (ids -256..255, out to about 16.4 km);
/// a larger world has wider sectors (<see cref="ZoneRegenerator.ZoneMin"/> .. <see cref="ZoneRegenerator.ZoneMax"/>). Arithmetic only: nothing here lists zones.
/// </summary>
internal static class DesignZones
{
    /// <summary>Overridden by the offline tests; the game asks the zone regenerator (which follows <c>WorldSize</c>).</summary>
    internal static Func<(int min, int max)> Limits = () => (ZoneRegenerator.ZoneMin, ZoneRegenerator.ZoneMax);

    internal static int Min => Limits().min;
    internal static int Max => Limits().max;

    internal static bool Range(WorldRect? area, out int x0, out int x1, out int z0, out int z1)
    {
        var (lo, hi) = Limits();
        // the grid's own extent: where a whole-map request ends (16.5 km in the game's sectors, as it always was) and how far outside it an area still counts as outside
        double reach = Math.Max(Math.Abs(lo), Math.Abs(hi)) * 64.0 + 84.0;
        double minX = area?.MinX ?? -reach, maxX = area?.MaxX ?? reach, minZ = area?.MinZ ?? -reach, maxZ = area?.MaxZ ?? reach;
        x0 = Clamp(Math.Floor((minX + 32.0) / 64.0), lo, hi);
        x1 = Clamp(Math.Ceiling((maxX + 32.0) / 64.0) - 1.0, lo, hi);
        z0 = Clamp(Math.Floor((minZ + 32.0) / 64.0), lo, hi);
        z1 = Clamp(Math.Ceiling((maxZ + 32.0) / 64.0) - 1.0, lo, hi);
        if (x1 < x0) x1 = x0;
        if (z1 < z0) z1 = z0;
        double outside = reach + 500.0;
        return !(maxX < -outside || minX > outside || maxZ < -outside || minZ > outside) && x0 <= x1 && z0 <= z1;
    }

    private static int Clamp(double v, int min, int max) => v < min ? min : (v > max ? max : (int)v);

    /// <summary>How many zones the area touches, each counted once (null = the whole map). A long thin area (a river) counts its corridor, not its bounding box.</summary>
    internal static int Count(AreaSet? area)
    {
        if (area != null) return area.ZoneCount;
        return Range(null, out int x0, out int x1, out int z0, out int z1) ? (x1 - x0 + 1) * (z1 - z0 + 1) : 0;
    }

    internal static bool In(AreaSet? area, int x, int z)
    {
        if (area == null) return Range(null, out int a0, out int a1, out int b0, out int b1) && x >= a0 && x <= a1 && z >= b0 && z <= b1;
        if (!area.BoundsTouchZone(x, z)) return false;
        foreach (WorldRect r in area.Rects)
            if (Range(r, out int x0, out int x1, out int z0, out int z1) && x >= x0 && x <= x1 && z >= z0 && z <= z1) return true;
        return false;
    }
}

/// <summary>
/// The preview behind the confirmations, on the machine that runs the world: <see cref="ZoneRegenerator.Preview(IEnumerable{Vector2s}, RegenOptions?, Action{ZoneRegenPreview}?)"/> with
/// the options a design edit really regenerates with, so what is listed is what a regeneration would do. The player-builds list does not depend on the terrain, so it is made before an edit
/// goes out (and reused for 20 s); the numbers of an offer are made after the rebuild has finished, because location fits are judged against the generator as it is then.
/// </summary>
internal static class DesignRegenPreview
{
    private const int MaxListed = 200;
    private static AreaSet? cachedArea;
    private static bool cachedWhole;
    private static float cachedAt = -100f;
    private static RegenPreview? cached;

    internal static void Reset() { cached = null; cachedAt = -100f; }

    /// <summary>Starts a preview of an area (null = whole map). <paramref name="exact"/>: no reuse of an earlier answer.</summary>
    internal static RegenPreview Start(AreaSet? area, bool exact, float now)
    {
        if (!exact && cached != null && cached.IsComplete && !cached.Rejected && now - cachedAt < 20f && (cachedWhole || (area != null && cachedArea != null && Covers(cachedArea, area))))
            return Restrict(cached, area);

        var pv = new RegenPreview { IsComplete = false };
        try
        {
            // The whole map is the zones that exist (a 100 km world is 9.8 million rectangle zones, only the generated ones can be regenerated): never enumerate its rectangle.
            IReadOnlyList<Vector2s> zoneList = DesignMode.ZonesOf(area);
            ZoneRegenPreview zp = ZoneRegenerator.Preview(zoneList, DesignMode.RegenOptionsForDesign(), done =>
            {
                Fill(pv, done);
                if (!pv.Rejected && !pv.Incomplete) { cached = pv; cachedArea = area; cachedWhole = area == null; cachedAt = Time.unscaledTime; }
            });
            pv.ProgressFn = () => zp.Progress;
            pv.CancelFn = () => zp.Cancel();
        }
        catch (Exception ex)
        {
            pv.Rejected = true;
            pv.Message = ex.Message;
            pv.IsComplete = true;
        }
        return pv;
    }

    /// <summary>Every part of <paramref name="inner"/> lies inside one part of <paramref name="outer"/> (conservative: a part spread over two neighbouring parts does not count).</summary>
    private static bool Covers(AreaSet outer, AreaSet inner)
    {
        foreach (WorldRect i in inner.Rects)
        {
            bool covered = false;
            foreach (WorldRect o in outer.Rects)
                if (o.MinX <= i.MinX && o.MinZ <= i.MinZ && o.MaxX >= i.MaxX && o.MaxZ >= i.MaxZ) { covered = true; break; }
            if (!covered) return false;
        }
        return true;
    }

    private static RegenPreview Restrict(RegenPreview whole, AreaSet? area)
    {
        if (area == null) return whole;
        var r = new RegenPreview { Zones = whole.Zones, Objects = whole.Objects, LoadedZones = whole.LoadedZones, LoadedObjects = whole.LoadedObjects, Seconds = whole.Seconds, Incomplete = whole.Incomplete };
        foreach (var (x, z) in whole.Protected)
            if (DesignZones.In(area, x, z)) r.Protected.Add((x, z));
        r.ProtectedTotal = r.Protected.Count;
        return r;
    }

    internal static void Fill(RegenPreview pv, ZoneRegenPreview zp)
    {
        try
        {
            pv.Rejected = zp.Rejected;
            pv.Message = zp.Message;
            pv.Incomplete = zp.Incomplete;
            if (!zp.Rejected)
            {
                pv.Zones = zp.ZonesToReset.Count;
                pv.Objects = zp.ObjectsToRemove;
                pv.LoadedZones = zp.LoadedZones;
                pv.LoadedObjects = zp.LoadedObjectsToRemove;
                pv.Seconds = zp.EstimatedSeconds;
                foreach (RegenSkip s in zp.ZonesSkipped)
                    if ((s.Reason == RegenSkipReason.Protected || s.Reason == RegenSkipReason.LocationGroupProtected) && pv.Protected.Count < MaxListed)
                        pv.Protected.Add((s.Zone.x, s.Zone.y));
                int Count(RegenSkipReason r) => zp.SkippedByReason.TryGetValue(r, out int n) ? n : 0;
                pv.ProtectedTotal = Count(RegenSkipReason.Protected) + Count(RegenSkipReason.LocationGroupProtected);
                pv.NearProtected = Count(RegenSkipReason.NearProtected);
                pv.LocationInvalid = Count(RegenSkipReason.LocationInvalid) + Count(RegenSkipReason.LocationOverBuild);
                pv.MovedTotal = zp.LocationsMovedDetail.Count;
                foreach (RegenLocationMove m in zp.LocationsMovedDetail)
                    if (pv.Moved.Count < 6) pv.Moved.Add((m.Name, m.DistanceMetres));
            }
        }
        catch (Exception ex)
        {
            pv.Incomplete = true;
            BetterWorldsDirector.Log?.LogWarning($"[DesignMode] Reading the zone preview failed: {ex.Message}");
        }
        finally { pv.IsComplete = true; }
    }
}

/// <summary>
/// "Zones with player builds are in the edit area" (the editor must confirm before the edit goes out) - shared by the studio and the HUD. Result: 0 waiting,
/// 1 apply, 2 cancel. The checkbox must be ticked before Apply is possible.
/// </summary>
internal sealed class ProtectedCard
{
    public string Text = "";
    public readonly List<(int x, int z)> Zones = new();
    public int Total;
    public bool Incomplete;
    public bool Checked;
    public int Result;
    public bool Remote;
    public string Who = "";

    public static string Message(int zones) =>
        $"{zones} zone{(zones == 1 ? "" : "s")} with player builds or baked buildings {(zones == 1 ? "is" : "are")} in the edit area: terrain there changes but nothing is regenerated, so builds may float or sink.";
}

/// <summary>"The terrain was rebuilt; the objects were not": offered after a global (or very large) edit. Result: 0 waiting, 1 terrain only (done), 2 loaded zones, 3 whole world.</summary>
internal sealed class RegenCard
{
    public AreaSet? Area;
    public string Modules = "";
    public bool Remote;
    public RegenPreview Preview = new();
    public int Result;
    /// <summary>Ticked in the UI before "regenerate the whole world" is possible.</summary>
    public bool Checked;
    public bool Whole => Area == null;
}
