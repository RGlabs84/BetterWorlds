// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Locations.Core;

/// <summary>What reading <c>locationmap.png</c> and <c>locationmap.txt</c> gave.</summary>
internal sealed class LocationMapLoad
{
    /// <summary>The pins, or null when there is no map or it could not be read (<see cref="Problem"/>).</summary>
    public LocationMapPins? Pins;
    public LocationLegend Legend = LocationLegend.Default();
    public string? Problem;
    public readonly List<MapNote> Notes = new List<MapNote>();
    public bool HasPicture;
    public bool HasLegendFile;
    public int Size;
    public PinGrid Grid;
    public long Milliseconds;

    public bool Usable => Pins != null;
}

/// <summary>Reads a location map's two files into pins. Pure (bytes and text in, pins out): what the worker of <see cref="LocationMapSource"/> runs, and what the offline tests call.</summary>
internal static class LocationMapLoader
{
    internal const string PictureFile = MapFiles.Locationmap;
    internal const string LegendFile = MapFiles.LocationmapLegend;

    /// <summary>The picture's bytes and the legend text (null: no legend file) in, the pins out.</summary>
    internal static LocationMapLoad Load(byte[]? png, string? legendText, PinGrid grid)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var load = new LocationMapLoad { Grid = grid };
        if (png == null || png.Length == 0) return load;
        load.HasPicture = true;
        if (legendText == null)
        {
            load.Legend = LocationLegend.Default();
            load.Notes.Add(new MapNote(MapNoteLevel.Info, $"There is no {LegendFile}: the built-in legend of the game's locations is used (nothing is written next to the picture)."));
        }
        else
        {
            load.HasLegendFile = true;
            load.Legend = LocationLegend.ParseText(legendText);
            load.Notes.AddRange(load.Legend.Notes);
        }
        SparseMap? sparse = MapLoader.Sparse(png, PictureFile, out string? problem);
        if (sparse == null)
        {
            load.Problem = problem ?? (PictureFile + " could not be read.");
            return load;
        }
        load.Size = sparse.Size;
        load.Pins = LocationMapReader.Read(sparse, load.Legend, grid);
        load.Notes.AddRange(load.Pins.Notes);
        load.Milliseconds = sw.ElapsedMilliseconds;
        return load;
    }
}
