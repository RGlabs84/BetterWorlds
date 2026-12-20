// Portions derived from Better Continents (BetterContinents.WorldSizePatch.cs, LGPL-2.1): the alt-biome grid a size has.

using System;
using System.Threading;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The alt-biome grid of <c>AltBiomeWorldData</c> for one world size: <see cref="Size"/> x <see cref="Size"/> points of <see cref="Pixel"/> metres, centred on
/// the world. Vanilla's is 2048 points of 12 m (index 1024 is the point at 6 m; the grid reaches 12282 m on its 10500 m world).
/// A plain value: safe to copy to and read from any thread.
/// </summary>
public readonly struct LayoutGridSpec
{
    /// <summary>Points per side. Always even, so the world's centre falls between two points as it does in vanilla's grid.</summary>
    public readonly int Size;
    /// <summary>Metres between two points. 12 for every grid that fits <see cref="LayoutGrid.MaxSize"/>, more for a bigger world.</summary>
    public readonly float Pixel;
    /// <summary>The index the game's <c>MapSpaceToWorldSpace</c> subtracts (<c>Size / 2</c>; vanilla 1024).</summary>
    public readonly float Half;
    /// <summary><c>Pixel / 2</c>: the offset of a point's centre (vanilla 6).</summary>
    public readonly float HalfPixel;
    /// <summary>The radius whose square <c>GenerateBiomePoints</c> compares each point against (<c>sqrMagnitude &gt; EdgeRadiusSqr</c>); vanilla 10500.</summary>
    public readonly float EdgeRadius;

    public LayoutGridSpec(int size, float pixel, float edgeRadius)
    {
        Size = size;
        Pixel = pixel;
        Half = size / 2;
        HalfPixel = pixel / 2f;
        EdgeRadius = edgeRadius;
    }

    /// <summary>The square of <see cref="EdgeRadius"/> as the float the transpiler writes where the game has 110250000f.</summary>
    public float EdgeRadiusSqr
    {
        get
        {
            float r = EdgeRadius;
            return r * r;
        }
    }

    /// <summary>True for the numbers the game ships with.</summary>
    public bool IsVanilla => Size == LayoutGrid.VanillaSize && Pixel == LayoutGrid.VanillaPixel && EdgeRadius == LayoutGrid.VanillaEdgeRadius;

    /// <summary>World metre of the centre of the point at <paramref name="index"/>: the game's <c>(x - 1024f) * 12f + 6f</c> with this grid's numbers, evaluated the same way (float).</summary>
    public float CellToWorld(float index)
    {
        float half = Half, pixel = Pixel, halfPixel = HalfPixel;
        float shifted = index - half;
        float scaled = shifted * pixel;
        return scaled + halfPixel;
    }

    /// <summary>The point a world metre falls in: the game's <c>(int)((x - 6f) / 12f + 1024f)</c> with this grid's numbers (truncation, as the game does).</summary>
    public int WorldToCell(float world)
    {
        float half = Half, pixel = Pixel, halfPixel = HalfPixel;
        float shifted = world - halfPixel;
        float cells = shifted / pixel;
        return (int)(cells + half);
    }

    public override string ToString() => FormattableString.Invariant($"{Size} points of {Pixel} m (to {EdgeRadius} m)");
}

/// <summary>
/// The alt-biome grid the layout group has patched into the game (<see cref="Current"/>), and how a size gets its grid (<see cref="For"/>).
/// <para>
/// Vanilla's 2048 x 2048 points of 12 m cover its 10500 m world with a margin (to 12288 m). A scaled world gets as many 12 m points as cover it with the
/// same margin, an even number. Past <see cref="MaxSize"/> (8192) points a side, that is a world of over 42,000 m radius, the points grow instead
/// of the grid, to keep its memory in bounds. A grid of 8192 x 8192 holds 67 million points; from the element sizes of the game's per-point arrays and
/// lists (height 4 bytes, biome 1, sector reference 8, the biome's point lists 4 to 8) that is roughly 1.1 to 1.7 GB. That is an estimate, not a
/// measurement: not yet tested in game.
/// </para>
/// </summary>
public static class LayoutGrid
{
    public const int VanillaSize = 2048;
    public const float VanillaPixel = 12f;
    public const float VanillaEdgeRadius = 10500f;
    /// <summary>The most points per side the layout group makes.</summary>
    public const int MaxSize = 8192;

    public static readonly LayoutGridSpec Vanilla = new LayoutGridSpec(VanillaSize, VanillaPixel, VanillaEdgeRadius);

    // The published spec. LayoutGridSpec is a struct of several fields, so it is held in an immutable object that is replaced as a whole: a
    // reader on a worker thread never sees half of one grid and half of another.
    private sealed class Holder
    {
        public readonly LayoutGridSpec Spec;
        public Holder(LayoutGridSpec spec) => Spec = spec;
    }

    private static Holder current = new Holder(Vanilla);

    /// <summary>
    /// The grid the game's code is patched to right now: what the transpilers wrote, or vanilla's numbers while the layout group is not patched
    /// (a vanilla-size world, Layout "vanilla", Expand World Size installed, a Better Continents world). One volatile read; safe on any thread.
    /// </summary>
    public static LayoutGridSpec Current => Volatile.Read(ref current).Spec;

    /// <summary>The grid a world of this geometry has when the layout group is patched for it. Vanilla's for a world whose layout is not scaled (or is vanilla's size).</summary>
    public static LayoutGridSpec For(WorldGeometry world)
    {
        if (world == null || !world.ScaledLayout || world.IsVanilla)
            return Vanilla;
        return Make(world.TotalRadius);
    }

    /// <summary>The grid that covers a world of this total radius (world radius + edge), for any size, whatever its layout. <see cref="For"/> is the one the group uses.</summary>
    public static LayoutGridSpec Make(float totalRadius)
    {
        // Points from the centre to the grid's edge: vanilla's 1024 on its 10500 m.
        double half = 1024.0 * totalRadius / 10500.0;
        if (double.IsInfinity(half))
            return Vanilla;
        if (!(half >= 1.0))
            half = 1.0;   // also a NaN
        return half <= MaxSize / 2
            ? new LayoutGridSpec(2 * (int)Math.Ceiling(half), VanillaPixel, totalRadius)
            : new LayoutGridSpec(MaxSize, (float)(12.0 * half / (MaxSize / 2)), totalRadius);
    }

    /// <summary>Published by the layout group when it patches (or unpatches) the game. Not for other callers.</summary>
    internal static void Publish(LayoutGridSpec spec) => Volatile.Write(ref current, new Holder(spec));
}
