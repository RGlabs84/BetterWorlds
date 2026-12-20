// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.IsLocationExcluded / ReadLocationExclusionFile and ZoneSystemPatch.RegisterLocationPrefix (its location exclusion mask).
using System;
using System.Globalization;
using System.Threading;
using BetterWorlds.Director.Core.Maps;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// <c>no_spawns_mask.png</c> (Better Continents 10's "Location Exclusion Mask"; <c>nospawns.png</c> in one of its map folders): a grey picture (any PNG, read by its brightness) over the world's map square.
/// No location is placed where its value is above <see cref="Threshold"/>, sampled bilinearly at the location's centre as Better Continents samples it. Pure and immutable; safe on any thread.
/// </summary>
public sealed class LocationExclusionMask
{
    /// <summary>Better Continents' test: a value above this keeps locations out.</summary>
    public const float Threshold = 0.01f;

    private readonly ForestMapData map;      // the same sampler: 16-bit values as v / 65535f, bilinear on the (size - 1) grid, y = 0 at the south
    public MapSquare Square { get; }
    public MapGrid16 Grid => map.Grid;
    /// <summary>The file it was read from (<c>no_spawns_mask.png</c> or <c>nospawns.png</c>).</summary>
    public string FileName { get; }

    public LocationExclusionMask(MapGrid16 grid, MapSquare square, string fileName = MapFiles.LocationExclusionMask)
    {
        map = new ForestMapData(grid);
        Square = square;
        FileName = fileName;
    }

    /// <summary>The mask's value (0 to 1) at a world position (Better Continents' <c>LocationExclusionMap.GetValue(Normalize(x), Normalize(z))</c>; past the square, its nearest edge).</summary>
    public float ValueAt(float wx, float wz) => map.GetValue(Square.Normalize(wx), Square.Normalize(wz));

    /// <summary>Better Continents' <c>IsLocationExcluded</c>: the value above 0.01. NaN is not excluded. Never throws.</summary>
    public bool Excludes(float wx, float wz)
    {
        if (float.IsNaN(wx) || float.IsNaN(wz)) return false;
        return ValueAt(wx, wz) > Threshold;
    }

    /// <summary>Reads a mask picture (16-bit grey, 8-bit grey, or colour read as brightness; flat or tiled by the machine's settings). Null with <paramref name="problem"/> when it cannot be read.</summary>
    public static LocationExclusionMask? Load(byte[] png, MapSquare square, string fileName, out string? problem)
    {
        MapDecodeFailure.Resolve(fileName);
        MapGrid16? grid = MapLoader.Grey16(png, fileName, out problem, median: true);
        if (grid == null) MapDecodeFailure.Report(fileName, problem ?? $"{fileName} could not be read", "Locations are placed as if there were no mask.");
        return grid == null ? null : new LocationExclusionMask(grid, square, fileName);
    }
}

/// <summary>
/// The location exclusion mask of the loaded world, and the two ways it keeps locations out (Better Continents 10 parity, CONTRACT-BC format 8, worlds whose <c>maps_worldgen.json</c> has <c>BcMaps</c>):
/// <list type="number">
/// <item>a source of the location keep-out seam (<see cref="LocationKeepOut"/>): a candidate of the game's location generator whose centre is masked gets an impossible terrain delta, so the generator tries another
/// point and the location's count is kept. Better Continents answers <c>GetBiome = None</c> to the generator there instead; the effect is the same (no location there), and the seam keeps the game's random numbers
/// as they are without a mask;</item>
/// <item>the <c>RegisterLocation</c> guard (Better Continents' <c>RegisterLocationPrefix</c>): while the game's location generation runs, any other registration at a masked point (another mod, a stray candidate)
/// is refused. Exempt as in Better Continents: the start temple and the explicit placements (the location map's pins, the start position override and BetterLocations' seeds, see <see cref="Explicit"/>).
/// Unlike Better Continents the guard never acts while a saved world loads (its locations are kept whatever the mask says now) nor after the generation (a console command placing one location).</item>
/// </list>
/// The start temple is exempt from the keep-out too (Better Continents' generator could lose it under a mask over the centre; its guard always let it through).
/// Host only (the file is server-only; a client never generates locations). Never touches <c>UnityEngine.Random</c>.
/// </summary>
public static class LocationExclusion
{
    public const string StartTemple = "StartTemple";

    private static readonly BcMapSlot<LocationExclusionMask> Slot = new BcMapSlot<LocationExclusionMask>();
    private static int refused, refusedLogged;

    /// <summary>The mask in force (null: none). Main thread: the first call after a world loads may wait for the picture's read.</summary>
    public static LocationExclusionMask? Current => Slot.Data;

    /// <summary>One line for the log and the tabs (it does not wait for the read); empty when the world has no mask file.</summary>
    public static string Summary => Slot.PeekText();

    /// <summary>Registrations the guard refused since the world loaded.</summary>
    public static int Refused => Volatile.Read(ref refused);

    private static readonly LocationMaskSource Source = new LocationMaskSource();

    /// <summary>Puts a mask in force (null: none) and registers or unregisters its keep-out source. Main thread.</summary>
    public static void Publish(LocationExclusionMask? mask, string? text)
    {
        Slot.Set(new BcMapResult<LocationExclusionMask> { Data = mask, Text = text ?? "" });
        Reset(mask != null);
    }

    /// <summary>
    /// Starts reading the world's mask on a worker (<paramref name="load"/>, see <see cref="Build"/>) and registers the keep-out source now, so the location generator that starts right after a new world
    /// loads waits for the read at its first candidate. <paramref name="ready"/> runs on the main thread when the read is first used (its log lines). Main thread.
    /// </summary>
    public static void PublishRead(Func<BcMapResult<LocationExclusionMask>> load, Action<BcMapResult<LocationExclusionMask>>? ready)
    {
        Slot.Start(load, ready);
        Reset(true);
    }

    /// <summary>No mask (a world change, the menu). Main thread.</summary>
    public static void Clear()
    {
        Slot.Clear();
        Reset(false);
    }

    private static void Reset(bool source)
    {
        Interlocked.Exchange(ref refused, 0);
        refusedLogged = 0;
        if (source) LocationKeepOut.Register(Source);
        else LocationKeepOut.Unregister(Source);
    }

    /// <summary>The mask file of a world folder: <c>no_spawns_mask.png</c>, else <c>nospawns.png</c> (Better Continents' order), and its bytes; null when neither is there.</summary>
    public static string? PickFile(Func<string, byte[]?> read, out byte[]? bytes)
    {
        bytes = read(MapFiles.LocationExclusionMask);
        if (bytes != null) return MapFiles.LocationExclusionMask;
        bytes = read(MapFiles.LocationExclusionMaskShort);
        return bytes != null ? MapFiles.LocationExclusionMaskShort : null;
    }

    /// <summary>
    /// The mask of a world from the square its maps cover and its picture (null for none). <paramref name="allowed"/> is the world's <see cref="MapsWorldFlags.BcMaps"/>: a world made before 0.11.2 does not
    /// take it (said in <paramref name="text"/>). A picture that cannot be read is named in <paramref name="problem"/> and left out. Pure: bytes in, a mask out.
    /// </summary>
    public static LocationExclusionMask? Build(MapSquare square, string? fileName, byte[]? pictureBytes, bool allowed, out string text, out string? problem)
    {
        problem = null;
        text = "";
        if (pictureBytes == null || fileName == null) return null;
        if (!allowed)
        {
            text = $"{fileName} NOT USED: this world was made before BetterWorlds 0.11.2, so its locations stay where the game puts them";
            return null;
        }
        LocationExclusionMask? mask = LocationExclusionMask.Load(pictureBytes, square, fileName, out string? readProblem);
        if (mask == null)
        {
            problem = readProblem ?? $"{fileName} could not be read";
            text = $"{fileName} UNREADABLE: locations are placed as if there were no mask";
            return null;
        }
        text = $"{fileName} {mask.Grid.Describe()}: no location where the mask is above {LocationExclusionMask.Threshold.ToString("0.##", CultureInfo.InvariantCulture)} (white); the start temple and the location map's pins are exempt";
        return mask;
    }

    // ------------------------------------------------------------------------------------------------------------ explicit placements

    [ThreadStatic] private static int explicitDepth;

    /// <summary>
    /// <c>using (LocationExclusion.Explicit()) { ... RegisterLocation ... }</c>: placements a person asked for at a point (the location map's pins, the start position override, BetterLocations' seeds), which
    /// the guard lets through as Better Continents lets its location map's pins through. Nests; per thread.
    /// </summary>
    public static IDisposable Explicit()
    {
        explicitDepth++;
        return new ExplicitScope(Thread.CurrentThread.ManagedThreadId);
    }

    internal static bool InExplicit => explicitDepth > 0;

    private sealed class ExplicitScope : IDisposable
    {
        private readonly int thread;
        private bool done;
        public ExplicitScope(int thread) { this.thread = thread; }

        public void Dispose()
        {
            if (done || thread != Thread.CurrentThread.ManagedThreadId) return;
            done = true;
            if (explicitDepth > 0) explicitDepth--;
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the guard

    /// <summary>
    /// Whether the guard refuses <c>RegisterLocation(location, pos, generated)</c>: a mask in force, the game's location generation running (<see cref="LocationKeepOut"/>'s run is open), a location not yet
    /// generated, not the start temple, not an explicit placement, and a masked point. Pure apart from the published state; never throws.
    /// </summary>
    internal static bool Refuses(string? prefabName, float x, float z, bool generated)
    {
        // The cheap tests first: a saved world's load registers every location it holds, and must not wait for the mask's read.
        if (generated || InExplicit || !LocationKeepOut.Counts.Running) return false;
        if (string.Equals(prefabName, StartTemple, StringComparison.Ordinal)) return false;
        LocationExclusionMask? mask = Current;
        return mask != null && mask.Excludes(x, z);
    }

    internal static void NoteRefused(string? prefabName, Vector3 pos)
    {
        int n = Interlocked.Increment(ref refused);
        if (refusedLogged < 5)
        {
            refusedLogged++;
            BetterWorldsDirector.Log?.LogInfo($"[Locations] {Current?.FileName ?? "The exclusion mask"}: {prefabName ?? "a location"} at ({pos.x:F0}, {pos.z:F0}) was not registered: the mask keeps locations out there ({n} so far).");
        }
    }

    /// <summary>One line for the Utilities tab: the mask, and what it did.</summary>
    public static string? Describe()
    {
        string s = Summary;
        if (s.Length == 0) return null;
        return "Location exclusion mask: " + s + (!Slot.Reading && Current != null ? $"; {Refused} registration(s) refused by the guard" : "");
    }
}

/// <summary>The mask as a location keep-out source: a candidate whose centre the mask covers is kept out (the start temple is exempt). Cheap: one bilinear sample.</summary>
internal sealed class LocationMaskSource : ILocationKeepOutSource
{
    public string Name => "mask";

    public bool MayKeepOut(float x, float z, float radius) => LocationExclusion.Current != null;

    public bool KeepsOut(float x, float z, float radius, out string why)
    {
        why = "";
        LocationExclusionMask? mask = LocationExclusion.Current;
        if (mask == null) return false;
        LocationKeepOut.Current? cur = LocationKeepOut.CurrentLocation;
        if (cur != null && cur.Radius == radius && string.Equals(cur.Name, LocationExclusion.StartTemple, StringComparison.Ordinal)) return false;
        if (!mask.Excludes(x, z)) return false;
        why = mask.FileName + " " + mask.ValueAt(x, z).ToString("0.###", CultureInfo.InvariantCulture);
        return true;
    }
}

/// <summary>
/// ZoneSystem.RegisterLocation(ZoneLocation location, Vector3 pos, bool generated), prefix: the exclusion mask's guard (<see cref="LocationExclusion.Refuses"/>). Returns false, skipping the game's method, only for
/// a registration the mask refuses; every other call is the game's own. Main thread; never throws.
/// </summary>
[HarmonyPatch(typeof(ZoneSystem), "RegisterLocation")]
internal static class LocationMaskGuardPatch
{
    private static bool Prefix(ZoneSystem.ZoneLocation location, Vector3 pos, bool generated)
    {
        try
        {
            string? name = location?.m_prefabName;
            if (!LocationExclusion.Refuses(name, pos.x, pos.z, generated)) return true;
            LocationExclusion.NoteRefused(name, pos);
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
