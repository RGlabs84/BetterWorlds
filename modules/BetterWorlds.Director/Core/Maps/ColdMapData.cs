// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplyColdmap and WorldGeneratorPatch.IsDeepnorthPrefix.

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// <c>coldmap.png</c>, the Deep North's twin of <see cref="HeatMapData"/>: a 16-bit grey picture (or any PNG, read by its brightness) read as a Better Continents float map, times <c>Coldmap Scale</c> (heightmap.cfg,
/// default 10, 0 to 100). <c>cold = Scale * value</c>; the game's <c>IsDeepnorth</c> is <c>cold &gt; 0</c> (its weather at sea, snow where the ground is cultivated, the frozen rivers and BetterOceans' ice and
/// hypothermia). With a cold map the game's own northern ring no longer decides where the Deep North is. Pure and immutable; safe on worker threads. The patch on <c>WorldGenerator.IsDeepnorth(float, float)</c> is
/// the Oceans module's (<c>ColdMapPatch</c>).
/// </summary>
public sealed class ColdMapData
{
    public const string FileName = MapFiles.Coldmap;
    /// <summary>The cfg key and its default and range (BC10: 10, 0 to 100).</summary>
    public const string ScaleKey = MapCfg.ColdmapScale;
    public const float DefaultScale = 10f;
    public const float MaxScale = 100f;

    private readonly ForestMapData map;     // the same sampler: 16-bit values as v / 65535f, bilinear on the (size - 1) grid, y = 0 at the south
    public MapSquare Square { get; }
    public float Scale { get; }
    public MapGrid16 Grid => map.Grid;

    public ColdMapData(MapGrid16 grid, float scale, MapSquare square)
    {
        map = new ForestMapData(grid);
        Scale = scale;
        Square = square;
    }

    /// <summary>The map is used: Coldmap Scale above 0 (a map at scale 0 leaves the game's Deep North alone, as in Better Continents).</summary>
    public bool Active => Scale > 0f;

    /// <summary>The cold at a world position (<c>ApplyColdmap</c>): Coldmap Scale times the map's value at <c>Normalize(x), Normalize(z)</c>.</summary>
    public float ColdAt(float wx, float wz) => Scale * map.GetValue(Square.Normalize(wx), Square.Normalize(wz));

    /// <summary>The game's <c>IsDeepnorth</c> with this map.</summary>
    public bool IsDeepnorth(float wx, float wz) => ColdAt(wx, wz) > 0f;

    /// <summary>The Coldmap Scale of a cfg (default 10; clamped to 0 to 100). <paramref name="problem"/> says why a value that is there was not used as it is.</summary>
    public static float ScaleOf(MapCfg cfg, out string? problem)
    {
        problem = null;
        if (cfg == null || !cfg.Has(ScaleKey)) return DefaultScale;
        if (!cfg.TryFloat(ScaleKey, out float s))
        {
            problem = FormattableString.Invariant($"{ScaleKey} must be a number from 0 to {MaxScale:0}; {DefaultScale:0} is used.");
            return DefaultScale;
        }
        float clamped = MapMath.Clamp(s, 0f, MaxScale);
        if (clamped != s) problem = FormattableString.Invariant($"{ScaleKey} = {s:0.###} is outside 0 to {MaxScale:0}; {clamped:0.###} is used.");
        return clamped;
    }

    /// <summary>Reads a coldmap.png (16-bit grey, 8-bit grey, or colour read as brightness; flat or tiled by the machine's settings). Null with <paramref name="problem"/> when it cannot be read.</summary>
    public static ColdMapData? Load(byte[] png, MapCfg cfg, MapSquare square, out string? problem)
    {
        MapDecodeFailure.Resolve(FileName);
        MapGrid16? grid = MapLoader.Grey16(png, FileName, out problem);
        if (grid == null) MapDecodeFailure.Report(FileName, problem ?? $"{FileName} could not be read", "The game's own Deep North applies.");
        return grid == null ? null : new ColdMapData(grid, ScaleOf(cfg, out _), square);
    }
}
