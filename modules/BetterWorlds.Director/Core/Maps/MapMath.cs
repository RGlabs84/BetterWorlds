// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// The few <c>UnityEngine.Mathf</c> functions the map maths uses, with Unity's exact semantics (Lerp and InverseLerp clamp their factor), in plain single
/// precision. They exist so the pure map code (and its offline tests) does not need the Unity assemblies, and so a formula ported from Better Continents gives
/// the same float as the game's Mono gives for it.
/// </summary>
public static class MapMath
{
    /// <summary>Unity's <c>Mathf.Clamp01</c>.</summary>
    public static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);

    /// <summary>Unity's <c>Mathf.Clamp(float, float, float)</c>.</summary>
    public static float Clamp(float value, float min, float max)
    {
        if (value < min) value = min;
        else if (value > max) value = max;
        return value;
    }

    /// <summary>Unity's <c>Mathf.Lerp</c>: <c>a + (b - a) * Clamp01(t)</c>.</summary>
    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

    /// <summary>Unity's <c>Mathf.InverseLerp</c>: <c>Clamp01((value - a) / (b - a))</c>, 0 when a == b.</summary>
    public static float InverseLerp(float a, float b, float value) => a != b ? Clamp01((value - a) / (b - a)) : 0f;

    /// <summary>Unity's <c>Mathf.Pow</c>: <c>(float)Math.Pow(f, p)</c>.</summary>
    public static float Pow(float f, float p) => (float)Math.Pow(f, p);

    /// <summary>Unity's <c>Mathf.FloorToInt</c>.</summary>
    public static int FloorToInt(float f) => (int)Math.Floor(f);

    /// <summary>True when the value is neither NaN nor infinite.</summary>
    public static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

    /// <summary>True when the value is neither NaN nor infinite.</summary>
    public static bool IsFinite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);
}
