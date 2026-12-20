// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The grid of a <c>forestmap.png</c> read the way Better Continents reads a float map (<c>ImageMapFloat.Sample</c>): 16-bit values as <c>v / 65535f</c>, bilinear between pixel centres on the (size - 1) grid,
/// <c>x</c> and <c>y</c> from 0 to 1 across the square with y = 0 at the SOUTH. (The picture's rows are the file's, north first; the sampler mirrors the row index so every float operation is the one BC10 makes.)
/// </summary>
public sealed class ForestMapData
{
    public MapGrid16 Grid { get; }
    public int Size => Grid.Width;

    public ForestMapData(MapGrid16 grid)
    {
        if (grid == null) throw new ArgumentNullException(nameof(grid));
        Grid = grid;
    }

    /// <summary>The value 0 to 1 at map coordinates (<paramref name="x"/>, <paramref name="y"/>) from 0 to 1 (y = 0 at the south edge).</summary>
    public float GetValue(float x, float y)
    {
        int w = Grid.Width, h = Grid.Height;
        float xa = x * (w - 1);
        float ya = y * (h - 1);

        int xi = MapMath.FloorToInt(xa);
        int yi = MapMath.FloorToInt(ya);

        float xd = xa - xi;
        float yd = ya - yi;

        int x0 = Clamp(xi, 0, w - 1);
        int x1 = Clamp(xi + 1, 0, w - 1);
        int y0 = Clamp(yi, 0, h - 1);
        int y1 = Clamp(yi + 1, 0, h - 1);

        // map row y is file row (h - 1 - y)
        Grid.Quad(x0, x1, h - 1 - y0, h - 1 - y1, out ushort v00, out ushort v10, out ushort v01, out ushort v11);
        float p00 = v00 / 65535f;
        float p10 = v10 / 65535f;
        float p01 = v01 / 65535f;
        float p11 = v11 / 65535f;

        return MapMath.Lerp(MapMath.Lerp(p00, p10, xd), MapMath.Lerp(p01, p11, xd), yd);
    }

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

    /// <summary>The box (file pixels) where two forest maps differ, as <see cref="MapGrid16.DiffBox"/>.</summary>
    public static bool DiffBox(ForestMapData a, ForestMapData b, out int minX, out int minY, out int maxX, out int maxY)
        => MapGrid16.DiffBox(a.Grid, b.Grid, out minX, out minY, out maxX, out maxY);
}

/// <summary>
/// Everything the forest factor patch needs, immutable (CONTRACT section 7: published with a volatile write, read once into a local on the worker threads that ask for a forest factor).
/// The numbers and formulas are Better Continents 10's (<c>BetterContinentsSettings.ApplyForest</c> and <c>FeatureScaleCurve</c>): settings <c>Forest Scale</c> (0.5, the game's own size),
/// <c>Forest Amount</c> (0.5, neutral), <c>Forestmap Multiply</c> (1) and <c>Forestmap Add</c> (1).
/// </summary>
public sealed class ForestState
{
    /// <summary>The game's forest factor range (what vanilla generates).</summary>
    public const float VanillaMax = 1.850145f, VanillaMin = 0.145071f;

    /// <summary>The position scale of the game's own forest noise (<see cref="FeatureScaleCurve"/> of the Forest Scale setting); 1 changes nothing.</summary>
    public readonly float Scale;
    /// <summary>Added to the final factor: <c>Lerp(1, -1, Forest Amount)</c>, so 0 at the neutral 0.5.</summary>
    public readonly float AmountOffset;
    public readonly float Multiply;
    public readonly float Add;
    /// <summary>Forest Factor Overrides All Trees: every tree entry of the vegetation list follows the forest factor (applied by <c>ForestTrees</c>).</summary>
    public readonly bool OverridesAllTrees;
    public readonly ForestMapData? Map;
    /// <summary>The square the map covers.</summary>
    public readonly MapSquare Square;

    public ForestState(float scale, float amountOffset, float multiply, float add, bool overridesAllTrees, ForestMapData? map, MapSquare square)
    {
        Scale = scale;
        AmountOffset = amountOffset;
        Multiply = multiply;
        Add = add;
        OverridesAllTrees = overridesAllTrees;
        Map = map;
        Square = square;
    }

    /// <summary>The state of a world with no forest settings: the game's forest, untouched.</summary>
    public static readonly ForestState Vanilla = new ForestState(1f, 0f, 1f, 1f, false, null, new MapSquare(10000f, 500f));

    /// <summary>Whether the game's forest factor needs patching at all: a map, an amount offset, or a scale other than 1.</summary>
    public bool NeedsPatch => Map != null || AmountOffset != 0f || Scale != 1f;

    /// <summary>
    /// <c>GetForestFactorPostfix</c>: the forest factor at world position (<paramref name="x"/>, <paramref name="z"/>) where <paramref name="posX"/>, <paramref name="posZ"/> are the (already scaled) position
    /// the game's noise was read at and <paramref name="forest"/> is its result.
    /// </summary>
    public float Apply(float posX, float posZ, float forest)
    {
        if (Scale != 1f)
        {
            posX /= Scale;
            posZ /= Scale;
        }
        return ForestMath.Apply(forest, Map, Square.Normalize(posX), Square.Normalize(posZ), Multiply, Add, AmountOffset);
    }
}

/// <summary>The forest factor formulas of Better Continents 10, in single precision with Unity's <c>Mathf</c> semantics.</summary>
public static class ForestMath
{
    /// <summary>BC10's <c>FeatureScaleCurve</c>: the position scale for a Forest Scale setting from 0 to 1 (0.5 is the game's own size; single precision gives 0.99999994, not 1).</summary>
    public static float FeatureScaleCurve(float x) => ScaleRange(Gamma(x, 0.726965071031f), 0.2f, 3f);

    /// <summary>The inverse of <see cref="FeatureScaleCurve"/> (for showing a scale as the setting).</summary>
    public static float InvFeatureScaleCurve(float y) => InvGamma(InvScaleRange(y, 0.2f, 3f), 0.726965071031f);

    private static float Gamma(float x, float h) => MapMath.Pow(x, MapMath.Pow(1 - h * 0.5f + 0.25f, 6f));
    private static float InvGamma(float g, float h) => MapMath.Pow(g, 1 / MapMath.Pow(1 - h * 0.5f + 0.25f, 6f));
    private static float ScaleRange(float x, float a, float b) => a + (b - a) * (1 - x);
    private static float InvScaleRange(float y, float a, float b) => 1f - (y - a) / (b - a);

    /// <summary>BC10's <c>ForestAmount</c> setter: <c>Lerp(1, -1, value)</c>.</summary>
    public static float AmountOffsetOf(float forestAmount) => MapMath.Lerp(1f, -1f, forestAmount);

    /// <summary>
    /// <c>BetterContinentsSettings.ApplyForest</c>: <paramref name="forest"/> is the game's factor (0.145071 to 1.850145), <paramref name="map"/> the forest map or null, (<paramref name="x"/>, <paramref name="y"/>) the
    /// map coordinates (y = 0 at the south).
    /// </summary>
    public static float Apply(float forest, ForestMapData? map, float x, float y, float multiply, float add, float amountOffset)
        => Apply(forest, map != null, map != null ? map.GetValue(x, y) : 0f, multiply, add, amountOffset);

    /// <summary>The same with the map's value at the point already read.</summary>
    public static float Apply(float forest, bool hasMap, float fmap, float multiply, float add, float amountOffset)
    {
        float finalValue = forest;
        if (hasMap)
        {
            // Map forest from weird vanilla range to 0 - 1
            float normalizedForestValue = MapMath.InverseLerp(ForestState.VanillaMax, ForestState.VanillaMin, forest);
            float calculatedValue = MapMath.Lerp(normalizedForestValue, normalizedForestValue * fmap, multiply) + fmap * add;
            // Map back to weird values
            finalValue = MapMath.Lerp(ForestState.VanillaMax, ForestState.VanillaMin, calculatedValue);
        }
        // Clamp between the known good values (that vanilla generates)
        return MapMath.Clamp(finalValue + amountOffset, ForestState.VanillaMin, ForestState.VanillaMax);
    }
}
