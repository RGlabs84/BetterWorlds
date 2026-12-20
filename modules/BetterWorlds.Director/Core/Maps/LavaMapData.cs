// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplyPaintMap (its lava map) and WorldGeneratorPatch.GetAshlandsHeight.

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// <c>lavamap.png</c> (Better Continents 10's "Lavamap File"): a square grey picture (or any PNG, read by its brightness) of where the Ashlands ground is lava, white for lava. As in Better Continents it REPLACES the
/// lava of the Ashlands terrain: the alpha of the ground mask that <c>WorldGenerator.GetAshlandsHeight</c> gives (the game's own lava pattern, what draws lava, burns and keeps vegetation off it) is the map's value
/// wherever the ground is Ashlands, so 0 (black) means no lava even where the game would put some. The heights are left alone (BC10's map changes only the mask). There is no scale key. Lava only burns where
/// <c>IsAshlands</c> is true, so a lava map goes with heat over it. Only for worlds created by 0.11.2 or later (<see cref="MapsWorldFlags.LavaMap"/>). Pure and immutable; safe on worker threads.
/// <para>
/// No opinion (0.11.2, BetterWorlds' own addition): a picture WITH an alpha channel says "the game decides" where a pixel's alpha is below <see cref="OpinionAlpha"/>: the game's own lava stays there (the
/// nearest pixel decides, as on the biome map). Every other pixel, and every pixel of a picture without alpha, replaces the lava with its brightness, as in Better Continents. So a map painted only where lava
/// should be (transparent elsewhere) adds or removes lava there and leaves the rest of the Ashlands as the game makes it.
/// </para>
/// </summary>
public sealed class LavaMapData
{
    public const string FileName = MapFiles.Lavamap;

    /// <summary>A pixel whose alpha is below this has no opinion: the game's own lava stays there.</summary>
    public const int OpinionAlpha = 8;

    private readonly ForestMapData map;     // the same sampler: 16-bit values as v / 65535f, bilinear on the (size - 1) grid, y = 0 at the south
    private readonly MapGrid8? alpha;       // null: the picture has no alpha, every pixel has an opinion
    public MapSquare Square { get; }
    public MapGrid16 Grid => map.Grid;
    /// <summary>The picture has an alpha channel (some pixels may leave the lava to the game).</summary>
    public bool HasAlpha => alpha != null;

    public LavaMapData(MapGrid16 grid, MapSquare square, MapGrid8? alpha = null)
    {
        if (alpha != null && (alpha.Width != grid.Width || alpha.Height != grid.Height)) throw new ArgumentException("the alpha plane does not match the picture");
        map = new ForestMapData(grid);
        Square = square;
        this.alpha = alpha;
    }

    /// <summary>The lava (0 to 1) at a world position: the map's value at <c>Normalize(x), Normalize(z)</c> (BC10's <c>LavaMap.GetValue</c>; past the square, its nearest edge).</summary>
    public float LavaAt(float wx, float wz) => map.GetValue(Square.Normalize(wx), Square.Normalize(wz));

    /// <summary>
    /// The lava the map gives a world position, or false where it has no opinion (a transparent pixel, the nearest one to the point, of a picture with alpha): then the game's own lava stays.
    /// Thread safe, no allocation.
    /// </summary>
    public bool TryLavaAt(float wx, float wz, out float lava)
    {
        lava = 0f;
        float u = Square.Normalize(wx), v = Square.Normalize(wz);
        MapGrid8? a = alpha;
        if (a != null)
        {
            int x = (int)(u * (a.Width - 1) + 0.5f);
            int y = (int)(v * (a.Height - 1) + 0.5f);
            if (x > a.Width - 1) x = a.Width - 1;
            if (y > a.Height - 1) y = a.Height - 1;
            if (a.Get(x, a.Height - 1 - y) < OpinionAlpha) return false;            // map row y is file row (h - 1 - y)
        }
        lava = map.GetValue(u, v);
        return true;
    }

    /// <summary>
    /// Reads a lavamap.png (16-bit grey, 8-bit grey, or colour read as brightness; flat or tiled by the machine's settings), and its alpha when it has one (transparent = no opinion). Null with
    /// <paramref name="problem"/> when it cannot be read.
    /// </summary>
    public static LavaMapData? Load(byte[] png, MapSquare square, out string? problem)
    {
        MapDecodeFailure.Resolve(FileName);
        MapGrid16? grid = MapLoader.Grey16(png, FileName, out problem);
        MapGrid8? alpha = null;
        if (grid != null)
        {
            alpha = MapLoader.Alpha8(png, FileName, out string? alphaProblem);
            if (alphaProblem != null) { grid = null; problem = alphaProblem; }
        }
        if (grid == null) MapDecodeFailure.Report(FileName, problem ?? $"{FileName} could not be read", "The game's own lava applies.");
        return grid == null ? null : new LavaMapData(grid, square, alpha);
    }
}
