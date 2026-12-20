// Derived from Better Continents 10 (LGPL-2.1): Noise.cs (WarpedNoise, NoiseLayer, NoiseStack: the range check, the filters, the masks, the seeds).

namespace BetterWorlds.Lands.Core.Noise;

/// <summary>
/// BC10's <c>WarpedNoise</c>: one FastNoiseLite, warped, normalised to 0..1 by the range of its unwarped values over the map square, then filtered (invert, smooth threshold, range, threshold, opacity, in
/// BC10's order). Unity's <c>Mathf.Lerp</c> / <c>InverseLerp</c> / <c>Min</c> / <c>Max</c> written out (managed code in Unity, the same arithmetic), so the floats are BC10's and the offline tests need no engine.
/// Built on the main thread; immutable afterwards, read by any number of threads (FastNoiseLite's sampling reads only its settings). No allocation per sample.
/// </summary>
internal sealed class BcWarpedNoise
{
    private const int RangeCheckSize = 100;

    private readonly FastNoiseLite noise;
    // never null: a layer without warp settings is warped by a default FastNoiseLite (BC10's "warpSettings?.CreateNoise(seed + 127) ?? new()")
    private readonly FastNoiseLite warp;
    private readonly float add;
    private readonly float mul;
    private readonly float aspect;
    private readonly bool invert, useSmoothThreshold, useRange, useThreshold, useOpacity;
    private readonly float smoothThresholdStart, smoothThresholdEnd, rangeStart, rangeEnd, threshold, opacity;

    /// <summary>The range of the unwarped noise over the map square, which the values are normalised by.</summary>
    public readonly float Min, Max;
    public readonly BcBlendMode BlendMode;

    public BcWarpedNoise(float size, int seed, BcNoiseSettings settings, BcNoiseSettings? warpSettings, float globalScale)
    {
        noise = settings.CreateNoise(seed, globalScale);
        warp = warpSettings != null ? warpSettings.CreateNoise(unchecked(seed + 127), globalScale) : new FastNoiseLite();
        aspect = settings.Aspect;
        invert = settings.Invert;
        useSmoothThreshold = settings.UseSmoothThreshold;
        smoothThresholdStart = settings.SmoothThresholdStart;
        smoothThresholdEnd = settings.SmoothThresholdEnd;
        useRange = settings.UseRange;
        rangeStart = settings.RangeStart;
        rangeEnd = settings.RangeEnd;
        useThreshold = settings.UseThreshold;
        threshold = settings.Threshold;
        useOpacity = settings.UseOpacity;
        opacity = settings.Opacity;
        BlendMode = settings.BlendMode;

        float min = float.MaxValue;
        float max = float.MinValue;
        for (int y = 0; y < RangeCheckSize; ++y)
        {
            float yp = (y / (float)RangeCheckSize - 0.5f) * size;
            for (int x = 0; x < RangeCheckSize; ++x)
            {
                float xp = (x / (float)RangeCheckSize - 0.5f) * size;
                float height = noise.GetNoise(xp, yp);
                min = Min2(min, height);
                max = Max2(max, height);
            }
        }
        Min = min;
        Max = max;
        add = -min;
        // (BC10 leaves mul at 0 when the noise is flat)
        mul = max != min ? 1 / (max - min) : 0f;
    }

    /// <summary>BC10's <c>GetBlendedNoise</c>: this noise laid over <paramref name="baseNoise"/> by the noise settings' blend mode.</summary>
    public float GetBlendedNoise(float x, float y, float baseNoise) => BcBlend.Blend(baseNoise, GetNoise(x, y), BlendMode);

    public float GetNoise(float x, float y)
    {
        y *= aspect;

        warp.DomainWarp(ref x, ref y);

        float normalizedNoise = (noise.GetNoise(x, y) + add) * mul;

        if (invert)
        {
            normalizedNoise = 1 - normalizedNoise;
        }
        if (useSmoothThreshold)
        {
            normalizedNoise = InverseLerp(smoothThresholdStart, smoothThresholdEnd, normalizedNoise);
        }
        normalizedNoise = useRange ? Lerp(rangeStart, rangeEnd, normalizedNoise) : normalizedNoise;
        if (useThreshold)
        {
            normalizedNoise = normalizedNoise < threshold ? 0f : 1f;
        }
        normalizedNoise *= useOpacity ? opacity : 1f;

        return normalizedNoise;
    }

    // Unity's Mathf (UnityEngine.CoreModule, managed): Min / Max compare as written; Lerp clamps t; InverseLerp is 0 for a == b.
    private static float Min2(float a, float b) => a < b ? a : b;
    private static float Max2(float a, float b) => a > b ? a : b;
    internal static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);
    internal static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    internal static float InverseLerp(float a, float b, float value) => a != b ? Clamp01((value - a) / (b - a)) : 0f;
}

/// <summary>BC10's runtime <c>NoiseLayer</c>: the layer's noise blended over the value under it, mixed back towards that value by the mask when there is one.</summary>
internal sealed class BcNoiseLayer
{
    public readonly BcWarpedNoise Noise;
    public readonly BcWarpedNoise? Mask;
    /// <summary>The layer's own seed (the stack's seed x 31 x (index + 3)); the mask's is this x 107, each warp's its noise's + 127.</summary>
    public readonly int Seed;

    public BcNoiseLayer(float size, int seed, BcNoiseLayerSettings settings, float globalScale)
    {
        Seed = seed;
        Noise = new BcWarpedNoise(size, seed, settings.noiseSettings, settings.noiseWarpSettings, globalScale);
        Mask = settings.maskSettings != null ? new BcWarpedNoise(size, unchecked(seed * 107), settings.maskSettings, settings.maskWarpSettings, globalScale) : null;
    }

    public float Apply(float wx, float wy, float inValue)
    {
        float layerValue = Noise.GetBlendedNoise(wx, wy, inValue);
        BcWarpedNoise? mask = Mask;
        return mask != null ? BcWarpedNoise.Lerp(inValue, layerValue, mask.GetNoise(wx, wy)) : layerValue;
    }
}

/// <summary>
/// BC10's <c>NoiseStack</c>: the layers of <c>noisestack.json</c>, seeded by the world's seed as BC10 seeds them (layer i: seed x 31 x (i + 3), int arithmetic that wraps). <see cref="Apply"/> folds them over
/// the value under them, in order: on a world with a heightmap that is BC10's <c>ApplyHeightmap</c>, without one 0. Built once on the main thread; immutable; safe on any thread; never allocates.
/// </summary>
internal sealed class BcNoiseStack
{
    private readonly BcNoiseLayer[] layers;

    /// <summary>The world seed (World.m_seed) the layers were seeded from.</summary>
    public readonly int Seed;
    /// <summary>The side of the square the range check spans (the maps' square, 2 x (World Size + Edge Size)).</summary>
    public readonly float Size;
    /// <summary>The settings it was made from (main thread only: not read by the workers).</summary>
    public readonly BcNoiseStackSettings Settings;
    /// <summary>The text of noisestack.json it was made from ("" when made in code): a reload of the same text makes no new terrain.</summary>
    public readonly string SourceText;

    public BcNoiseStack(float size, int seed, BcNoiseStackSettings settings, string sourceText = "")
    {
        Seed = seed;
        Size = size;
        Settings = settings;
        SourceText = sourceText ?? "";
        layers = new BcNoiseLayer[settings.NoiseLayers.Count];
        for (int layerIndex = 0; layerIndex < layers.Length; layerIndex++)
            layers[layerIndex] = new BcNoiseLayer(size, unchecked(seed * 31 * (layerIndex + 3)), settings.NoiseLayers[layerIndex], settings.GlobalScale);
    }

    public int LayerCount => layers.Length;

    /// <summary>One layer (the offline tests and bw_noise info).</summary>
    public BcNoiseLayer Layer(int index) => layers[index];

    public float Apply(float x, float y, float inValue = 0f)
    {
        float newValue = inValue;
        BcNoiseLayer[] l = layers;
        for (int i = 0; i < l.Length; i++)
            newValue = l[i].Apply(x, y, newValue);
        return newValue;
    }
}
