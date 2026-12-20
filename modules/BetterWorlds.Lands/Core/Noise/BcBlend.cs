// Derived from Better Continents 10 (LGPL-2.1): BlendOperations.cs (the blend modes of a noise layer, in BC10's order and formulas).

using System;

namespace BetterWorlds.Lands.Core.Noise;

/// <summary>How a noise layer is laid over the value under it (BC10's <c>BlendOperations.BlendModeType</c>; the numbers are BC10's, a file may give either).</summary>
internal enum BcBlendMode
{
    Normal,        // the layer's value (a mask still mixes it with the value under it)

    // Darken modes
    Darken,        // min
    Multiply,
    ColorBurn,
    LinearBurn,

    // Lighten modes
    Lighten,       // max
    Screen,
    ColorDodge,
    LinearDodge,   // add

    // Contrasting modes
    Overlay,
    HardLight,
    SoftLight,
    VividLight,
    LinearLight,
    PinLight,
    HardMix,

    // Inversion modes
    Difference,
    Exclusion,
    Subtract,
    Divide,
}

/// <summary>
/// BC10's <c>BlendOperations.Blend</c>: <paramref name="a"/> is the value under the layer (bottom), <paramref name="b"/> the layer's (top). Unity's <c>Mathf.Min</c> / <c>Max</c> / <c>Abs</c> written out (the same
/// comparisons), so it needs no engine and gives BC10's floats. An unknown mode gives the layer's value instead of BC10's exception: it runs on the terrain builder's threads, and the file reader never
/// lets one through anyway. Pure, thread safe, no allocation.
/// </summary>
internal static class BcBlend
{
    public static float Blend(float a, float b, BcBlendMode mode)
    {
        switch (mode)
        {
            case BcBlendMode.Normal: return b;
            case BcBlendMode.Darken: return a < b ? a : b;
            case BcBlendMode.Multiply: return a * b;
            case BcBlendMode.ColorBurn: return 1f - (1f - a) / b;
            case BcBlendMode.LinearBurn: return a + b - 1f;
            case BcBlendMode.Lighten: return a > b ? a : b;
            case BcBlendMode.Screen: return 1f - (1f - a) * (1f - b);
            case BcBlendMode.ColorDodge: return a / (1f - b);
            case BcBlendMode.LinearDodge: return a + b;
            case BcBlendMode.Overlay: return a > 0.5f ? 1f - 2f * (1f - a) * (1f - b) : 2f * a * b;
            case BcBlendMode.HardLight: return b > 0.5f ? 1f - 2f * (1f - a) * (1f - b) : 2f * a * b;
            case BcBlendMode.SoftLight: return (1f - 2f * b) * a * a + 2f * b * a; // Pegtop's formula
            case BcBlendMode.VividLight: return b > 0.5f ? a / (2f * (1f - b)) : 1f - (1f - a) / (2f * b);
            case BcBlendMode.LinearLight: return a + 2f * b - 1f;
            case BcBlendMode.PinLight: return a < 2f * b - 1f ? 2f * b - 1f : a > 2f * b ? 2f * b : a;
            case BcBlendMode.HardMix: return b < 1f - a ? 0f : 1f;
            case BcBlendMode.Difference: return Math.Abs(a - b);
            case BcBlendMode.Exclusion: return a + b - 2f * a * b;
            case BcBlendMode.Subtract: return a - b;
            case BcBlendMode.Divide: return a / b;
            default: return b;
        }
    }
}
