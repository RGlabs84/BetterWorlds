// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// <c>heatmap.png</c> (MAPS-DESIGN 3.6, VALtima writes one: 65535 on lava, 0 elsewhere): a 16-bit grey picture (or any PNG, read by its brightness as Better Continents 10 does) read as a Better Continents
/// float map, times <c>Heatmap Scale</c> (heightmap.cfg, default 10, 0 to 100).
/// <c>heat = Scale * value</c>; the game's <c>IsAshlands</c> is <c>heat &gt; 0</c> and <c>GetAshlandsOceanGradient</c> is <c>heat - 0.00001</c> (so no heat is slightly cold water: ships take damage even at 0 heat).
/// With a heat map the game's own burning Ashlands sea is gone and only the map's heat counts. Pure and immutable; safe on worker threads. The patches on the game's <c>WorldGenerator.IsAshlands(float, float)</c> and
/// <c>GetAshlandsOceanGradient(float, float)</c> are the Oceans module's (<c>WorldGenPolarPatch</c>): this is its data and sampling, so it needs no map code of its own.
/// </summary>
public sealed class HeatMapData
{
    public const string FileName = MapFiles.Heatmap;
    /// <summary>The cfg key and its default and range (BC10: 10, 0 to 100).</summary>
    public const string ScaleKey = MapCfg.HeatmapScale;
    public const float DefaultScale = 10f;
    public const float MaxScale = 100f;

    private readonly ForestMapData map;     // the same sampler: 16-bit values as v / 65535f, bilinear on the (size - 1) grid, y = 0 at the south
    public MapSquare Square { get; }
    public float Scale { get; }
    public MapGrid16 Grid => map.Grid;

    public HeatMapData(MapGrid16 grid, float scale, MapSquare square)
    {
        map = new ForestMapData(grid);
        Scale = scale;
        Square = square;
    }

    /// <summary>The heat at a world position (<c>ApplyHeatmap</c>): Heatmap Scale times the map's value at <c>Normalize(x), Normalize(z)</c>.</summary>
    public float HeatAt(float wx, float wz) => Scale * map.GetValue(Square.Normalize(wx), Square.Normalize(wz));

    /// <summary>The game's <c>IsAshlands</c> with this map.</summary>
    public bool IsAshlands(float wx, float wz) => HeatAt(wx, wz) > 0f;

    /// <summary>The game's <c>GetAshlandsOceanGradient</c> with this map.</summary>
    public float AshlandsOceanGradient(float wx, float wz) => HeatAt(wx, wz) - 0.00001f;

    /// <summary>The Heatmap Scale of a cfg (default 10; clamped to 0 to 100).</summary>
    public static float ScaleOf(MapCfg cfg)
        => cfg.TryFloat(ScaleKey, out float s) ? MapMath.Clamp(s, 0f, MaxScale) : DefaultScale;

    /// <summary>Reads a heatmap.png (16-bit grey, 8-bit grey, or colour read as brightness; flat or tiled by the machine's settings). Null with <paramref name="problem"/> when it cannot be read.</summary>
    public static HeatMapData? Load(byte[] png, MapCfg cfg, MapSquare square, out string? problem)
    {
        MapDecodeFailure.Resolve(FileName);
        MapGrid16? grid = MapLoader.Grey16(png, FileName, out problem);
        if (grid == null) MapDecodeFailure.Report(FileName, problem ?? $"{FileName} could not be read", "The game's own Ashlands apply.");
        return grid == null ? null : new HeatMapData(grid, ScaleOf(cfg), square);
    }
}
