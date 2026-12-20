// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// Reads the two files of a location map from the world's store and finds the pins. The picture of a 16251 px map is 805 MB inflated and takes seconds, so the read runs on a worker
/// (<see cref="Begin"/>, started when the world's config loads if its locations are certain to be generated, and otherwise when the pass first asks); <see cref="Get"/> waits for it. The pins are kept for the
/// whole session and read again only when a file changed (<see cref="Reset"/>). The host reads the files; a remote client never does (they are server-only files).
/// </summary>
internal static class LocationMapSource
{
    internal const string PictureFile = MapFiles.Locationmap;
    internal const string LegendFile = MapFiles.LocationmapLegend;

    private static Task<LocationMapLoad>? task;
    private static readonly object Gate = new object();

    /// <summary>True when the world has a locationmap.png (cheap: no read).</summary>
    internal static bool Exists() => !WorldConfigStore.IsRemoteClient && WorldConfigStore.Exists(PictureFile);

    /// <summary>Starts reading the files on a worker if that has not happened since the last <see cref="Reset"/>.</summary>
    internal static void Begin()
    {
        lock (Gate)
        {
            if (task != null || WorldConfigStore.IsRemoteClient) return;
            // The bytes are read here (the store is main-thread); the decoding is the worker's.
            byte[]? png = WorldConfigStore.ReadBytes(PictureFile);
            string? legend = WorldConfigStore.ReadText(LegendFile);
            MapCfg cfg = MapCfg.ForWorld();
            PinGrid grid = PinGrid.Exact;
            if (cfg.Has(MapCfg.LocationPinGrid) && !cfg.TryEnum(MapCfg.LocationPinGrid, out grid)) grid = PinGrid.Exact;
            task = Task.Run(() => LocationMapLoader.Load(png, legend, grid));
        }
    }

    /// <summary>The files read (waits for the worker, or reads now). Never null; <see cref="LocationMapLoad.Pins"/> is null without a usable map.</summary>
    internal static LocationMapLoad Get()
    {
        Begin();
        Task<LocationMapLoad>? t;
        lock (Gate) t = task;
        if (t == null) return new LocationMapLoad();
        try { return t.Result; }
        catch (Exception ex)
        {
            return new LocationMapLoad { Problem = "the location map could not be read: " + (ex.GetBaseException().Message) };
        }
    }

    /// <summary>Forgets what was read (a new world, or a changed file).</summary>
    internal static void Reset()
    {
        lock (Gate) task = null;
    }
}
