using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// What changed between two published <see cref="LandsWorldState"/>s: which input files, and the tightest world rectangle that contains every change.
/// A change with no area (the sliders, a new placement, a map that replaced a missing one) affects the whole world, and then <see cref="Area"/> is null.
/// Pure function of the two states, so it is unit-tested.
/// </summary>
internal static class LandsDiff
{
    internal sealed class Result
    {
        public readonly List<string> Files = new();
        public WorldRect? Area;          // null together with Whole = the whole world
        public bool Whole;
        public bool AnyChange => Files.Count > 0;

        internal void AddRect(WorldRect r) => Area = WorldRect.Union(Area, r);
    }

    public static Result Compute(LandsWorldState a, LandsWorldState b)
    {
        var res = new Result();

        if (!a.Placement.Equals(b.Placement))
        {
            res.Files.Add(LandsFiles.HeightmapCfg);
            res.Whole = true;
        }

        if (a.Profile.SeaLevelOffset != b.Profile.SeaLevelOffset || a.Profile.HeightMultiplier != b.Profile.HeightMultiplier ||
            a.Profile.BaseElevationShift != b.Profile.BaseElevationShift || a.Profile.MountainBoost != b.Profile.MountainBoost)
        {
            res.Files.Add(LandsFiles.Profile);
            res.Whole = true;
        }

        // heightmap.png
        if (!ReferenceEquals(a.Heights, b.Heights))
        {
            if (a.Heights == null || b.Heights == null) { AddHeightFiles(res, a.Heights, b.Heights); res.Whole = true; }
            else if (!HeightmapData.DiffBox(a.Heights, b.Heights, out int x0, out int y0, out int x1, out int y1)) { AddHeightFiles(res, a.Heights, b.Heights); res.Whole = true; }
            else if (x1 >= x0) { AddHeightFiles(res, a.Heights, b.Heights); res.AddRect(Box(b.Heights.Parameters, b.Heights.Width, b.Heights.Height, x0, y0, x1, y1)); }
        }

        // biomemap.png
        if (!ReferenceEquals(a.BiomeMap, b.BiomeMap))
        {
            if (a.BiomeMap == null || b.BiomeMap == null) { res.Files.Add(LandsFiles.Biomemap); res.Whole = true; }
            else if (!BiomeMapData.DiffBox(a.BiomeMap, b.BiomeMap, out int x0, out int y0, out int x1, out int y1)) { res.Files.Add(LandsFiles.Biomemap); res.Whole = true; }
            else if (x1 >= x0) { res.Files.Add(LandsFiles.Biomemap); res.AddRect(Box(b.BiomeMap.Parameters, b.BiomeMap.Width, b.BiomeMap.Height, x0, y0, x1, y1)); }
        }

        // biomemap_names.json: a legend that only GREW (entries appended, as the in-game brush does) changes no pixel already painted, so the biome map's own rectangle says where; any other
        // change can give painted pixels another biome anywhere
        if (!ReferenceEquals(a.Ewd, b.Ewd) && !string.Equals(a.Ewd?.Text, b.Ewd?.Text, StringComparison.Ordinal))
        {
            res.Files.Add(LandsFiles.BiomeNames);
            if (!OnlyAppended(a.Ewd, b.Ewd)) res.Whole = true;
        }

        // terrain_delta.png
        if (!ReferenceEquals(a.Delta, b.Delta))
        {
            if (a.Delta == null || b.Delta == null)
            {
                // an absent layer is the same as an empty one: compare against nothing
                TerrainDeltaLayer? present = a.Delta ?? b.Delta;
                if (present != null && !present.IsEmpty)
                {
                    res.Files.Add(LandsFiles.Delta);
                    TerrainDeltaLayer empty = TerrainDeltaLayer.CreateEmpty(present.Width, present.Height, present.Parameters);
                    if (TerrainDeltaLayer.DiffBox(present, empty, out int x0, out int y0, out int x1, out int y1) && x1 >= x0)
                        res.AddRect(Box(present.Parameters, present.Width, present.Height, x0, y0, x1, y1));
                    else res.Whole = true;
                }
            }
            else if (!TerrainDeltaLayer.DiffBox(a.Delta, b.Delta, out int x0, out int y0, out int x1, out int y1)) { res.Files.Add(LandsFiles.Delta); res.Whole = true; }
            else if (x1 >= x0) { res.Files.Add(LandsFiles.Delta); res.AddRect(Box(b.Delta.Parameters, b.Delta.Width, b.Delta.Height, x0, y0, x1, y1)); }
        }

        // altbiomemap.png: the overlay raster (a tight rectangle). An overlay that plants nothing is the same as none.
        if (!ReferenceEquals(a.AltOverlay, b.AltOverlay))
        {
            AltMapData? oa = a.AltOverlay != null && a.AltOverlay.PlantedPixels > 0 ? a.AltOverlay : null;
            AltMapData? ob = b.AltOverlay != null && b.AltOverlay.PlantedPixels > 0 ? b.AltOverlay : null;
            if (oa == null && ob == null) { /* nothing planted before or after */ }
            else if (oa == null || ob == null)
            {
                AltMapData present = (oa ?? ob)!;
                present.PlantedBox(out int x0, out int y0, out int x1, out int y1);
                res.Files.Add(LandsFiles.AltMap);
                if (x1 >= x0) res.AddRect(Box(present.Parameters, present.Width, present.Height, x0, y0, x1, y1)); else res.Whole = true;
            }
            else if (!AltMapData.DiffBox(oa, ob, out int x0, out int y0, out int x1, out int y1)) { res.Files.Add(LandsFiles.AltMap); res.Whole = true; }
            else if (x1 >= x0) { res.Files.Add(LandsFiles.AltMap); res.AddRect(Box(ob.Parameters, ob.Width, ob.Height, x0, y0, x1, y1)); }
        }

        // altbiomemap.txt and altbiomes.json change what colours mean and how the game places the rest: they can change the alt biomes anywhere
        if (!string.Equals(a.AltLegendText, b.AltLegendText, StringComparison.Ordinal))
        {
            res.Files.Add(LandsFiles.AltLegend);
            res.Whole = true;
        }
        bool sameOptions = a.AltOptions == null ? (b.AltOptions == null || b.AltOptions.IsDefault) : (b.AltOptions == null ? a.AltOptions.IsDefault : a.AltOptions.SameAs(b.AltOptions));
        if (!sameOptions)
        {
            res.Files.Add(LandsFiles.AltOptions);
            res.Whole = true;
        }

        if (res.Whole) res.Area = null;
        return res;
    }

    /// <summary>The legend <paramref name="b"/> keeps every entry of <paramref name="a"/> at its place (same colour, same name) and only adds after them.</summary>
    private static bool OnlyAppended(LandsEwd? a, LandsEwd? b)
    {
        if (a == null) return true;
        if (b == null || b.Legend.Entries.Count < a.Legend.Entries.Count) return false;
        for (int i = 0; i < a.Legend.Entries.Count; i++)
        {
            var ea = a.Legend.Entries[i];
            var eb = b.Legend.Entries[i];
            if (ea.Rgb != eb.Rgb || !string.Equals(ea.Name, eb.Name, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    /// <summary>The world rectangle of a pixel box, with one pixel of margin (bilinear sampling and nearest-pixel lookups reach that far).</summary>
    /// <summary>heightmap.png changed; its fine heights (heightmap-fine.png) ride with it in the same notification when either side has them.</summary>
    private static void AddHeightFiles(Result res, HeightmapData? a, HeightmapData? b)
    {
        res.Files.Add(LandsFiles.Heightmap);
        if ((a?.HasFine ?? false) || (b?.HasFine ?? false)) res.Files.Add(LandsFiles.HeightmapFine);
    }

    internal static WorldRect Box(HeightmapParams p, int width, int height, int minX, int minY, int maxX, int maxY)
    {
        TerrainDeltaLayer.PixelToWorld(p, width, height, minX - 1, maxY + 1, out float left, out float bottom);
        TerrainDeltaLayer.PixelToWorld(p, width, height, maxX + 1, minY - 1, out float right, out float top);
        return new WorldRect(left, bottom, right, top);
    }
}
