using System;
using BetterWorlds.Director.Core.AltBiomes;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// On-disk shape of <c>lands.json</c> (the per-world Lands elevation profile). Field names are the data contract; unknown keys are
/// ignored and missing keys keep the identity value, so a hand-written file with only "HeightMultiplier" works.
/// </summary>
[Serializable]
public sealed class LandsProfileDto
{
    public int FormatVersion = 1;
    /// <summary>Informational only (the preset the sliders were last set from). The four numbers below are what the game uses.</summary>
    public string Preset = "Custom";
    /// <summary>Metres subtracted from every height before scaling (positive = the sea rises relative to the land).</summary>
    public float SeaLevelOffset = 0f;
    /// <summary>Scales land above and sea floor below the water surface.</summary>
    public float HeightMultiplier = 1.0f;
    /// <summary>Metres added to every height.</summary>
    public float BaseElevationShift = 0f;
    /// <summary>Extra scale for terrain far above the water (peaks).</summary>
    public float MountainBoost = 1.0f;
}

/// <summary>
/// Immutable elevation profile. This is the object HeightmapBuilder worker threads read, so every field is readonly and the type has no
/// mutable state: a new profile is a new instance, published as part of <see cref="LandsWorldState"/>.
/// </summary>
internal sealed class LandsProfile
{
    public const float SeaMeters = 30f;

    // The ranges a profile is sanitised to. The Studio sliders use exactly these limits, so a hand-written lands.json inside them is
    // shown and saved unchanged (the working copy never rewrites a value the world is actually using).
    public const float SeaLevelOffsetMin = -60f, SeaLevelOffsetMax = 60f;
    public const float HeightMultiplierMin = 0.25f, HeightMultiplierMax = 2.75f;
    public const float BaseElevationShiftMin = -100f, BaseElevationShiftMax = 150f;
    public const float MountainBoostMin = 0.25f, MountainBoostMax = 3.0f;

    public static readonly LandsProfile Identity = new(0f, 1f, 0f, 1f, "BalancedArchipelago");

    public readonly float SeaLevelOffset;
    public readonly float HeightMultiplier;
    public readonly float BaseElevationShift;
    public readonly float MountainBoost;
    public readonly string Preset;
    public readonly bool IsIdentity;
    /// <summary>
    /// True when no vanilla sea floor (Ocean biome = base height at most 0.02 x 200 = 4 m) can end up above the Ocean line after this
    /// profile (Apply is monotonic, so it is enough to look at the top of the range). Then Ocean ground needs no height evaluation to be
    /// recognised as still being Ocean.
    /// </summary>
    public readonly bool KeepsVanillaOceanBelowLine;
    /// <summary>True when this profile pulls ground that was exactly on the Mountain line (80 m) below it. Only then can a vanilla Mountain stop being one.</summary>
    public readonly bool LowersMountainLine;

    // derived once
    private readonly float sqrtBoost;
    private readonly float belowScale;

    public LandsProfile(float seaLevelOffset, float heightMultiplier, float baseElevationShift, float mountainBoost, string preset)
    {
        SeaLevelOffset = Sanitize(seaLevelOffset, 0f, SeaLevelOffsetMin, SeaLevelOffsetMax);
        HeightMultiplier = Sanitize(heightMultiplier, 1f, HeightMultiplierMin, HeightMultiplierMax);
        BaseElevationShift = Sanitize(baseElevationShift, 0f, BaseElevationShiftMin, BaseElevationShiftMax);
        MountainBoost = Sanitize(mountainBoost, 1f, MountainBoostMin, MountainBoostMax);
        Preset = string.IsNullOrEmpty(preset) ? "Custom" : preset;
        IsIdentity =
            Math.Abs(SeaLevelOffset) < 0.001f &&
            Math.Abs(HeightMultiplier - 1.0f) < 0.001f &&
            Math.Abs(BaseElevationShift) < 0.001f &&
            Math.Abs(MountainBoost - 1.0f) < 0.001f;
        sqrtBoost = (float)Math.Sqrt(MountainBoost);
        belowScale = Math.Min(Math.Max(HeightMultiplier, 0.25f), 2.0f);
        KeepsVanillaOceanBelowLine = IsIdentity || Apply(LandsBiomeRules.OceanMeters) <= LandsBiomeRules.OceanMeters;
        LowersMountainLine = !IsIdentity && Apply(LandsBiomeRules.MountainMeters) < LandsBiomeRules.MountainMeters - 0.01f;
    }

    public static LandsProfile FromDto(LandsProfileDto dto)
        => new(dto.SeaLevelOffset, dto.HeightMultiplier, dto.BaseElevationShift, dto.MountainBoost, dto.Preset);

    public LandsProfileDto ToDto() => new()
    {
        FormatVersion = 1,
        Preset = Preset,
        SeaLevelOffset = SeaLevelOffset,
        HeightMultiplier = HeightMultiplier,
        BaseElevationShift = BaseElevationShift,
        MountainBoost = MountainBoost
    };

    private static float Sanitize(float v, float fallback, float min, float max)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) return fallback;
        return v < min ? min : (v > max ? max : v);
    }

    /// <summary>
    /// Maps a raw (vanilla / heightmap) height in absolute metres to the profiled height. Continuous and monotonic: land above the
    /// water is scaled by the multiplier (blending toward multiplier*sqrt(boost) for peaks 25..120 m above the water), the sea floor
    /// by the multiplier (at most 2x), and the result is limited to [-150, 480]. Pure function of its input, safe on any thread.
    /// </summary>
    public float Apply(float rawMeters)
    {
        if (IsIdentity) return rawMeters;
        if (float.IsNaN(rawMeters) || float.IsInfinity(rawMeters)) return rawMeters;

        float h = rawMeters + BaseElevationShift - SeaLevelOffset;
        if (h > SeaMeters)
        {
            float aboveSea = h - SeaMeters;
            float t = (aboveSea - 25f) / 95f;
            float altitudeFactor = t < 0f ? 0f : (t > 1f ? 1f : t);
            float scale = HeightMultiplier + (HeightMultiplier * sqrtBoost - HeightMultiplier) * altitudeFactor;
            scale = scale < 0.25f ? 0.25f : (scale > 2.75f ? 2.75f : scale);
            h = SeaMeters + aboveSea * scale;
        }
        else
        {
            h = SeaMeters - (SeaMeters - h) * belowScale;
        }
        return h < -150f ? -150f : (h > 480f ? 480f : h);
    }
}

/// <summary>
/// Everything the Lands worldgen patches read, as one immutable object. Built on the main thread (<c>OnWorldConfigLoaded</c> or an
/// explicit, unlocked "apply"), published with a single volatile write, and read ONCE into a local by each patch invocation, so a
/// HeightmapBuilder thread can never see half of an old and half of a new configuration.
/// </summary>
internal sealed class LandsWorldState
{
    public static readonly LandsWorldState Inert = new(LandsProfile.Identity, null, null, false);

    /// <summary>The state of a Better Continents v11/v12 world (BC10 shapes the terrain): nothing is loaded, nothing is changed, nothing can be edited.</summary>
    public static LandsWorldState ForLegacyWorld(bool legacyMode) => new(LandsProfile.Identity, null, null, legacyMode, null, null, legacyWorld: true);

    public readonly LandsProfile Profile;
    public readonly HeightmapData? Heights;
    public readonly BiomeMapData? BiomeMap;
    /// <summary>The world-level terrain delta layer (terrain_delta.png): metres added to the final height of procedural AND imported terrain. Null = none.</summary>
    public readonly TerrainDeltaLayer? Delta;
    /// <summary>The placement (World Size / Edge Size / ...) the maps of this world were loaded with; the default placement when the world has no cfg.</summary>
    public readonly HeightmapParams Placement;
    /// <summary>The alt-biome overlay, altbiomemap.png with its legend (null = none). Immutable.</summary>
    public readonly AltMapData? AltOverlay;
    /// <summary>The text of altbiomemap.txt when there is one (it may plant points without any image); null = no file.</summary>
    public readonly string? AltLegendText;
    /// <summary>What the engine plants from: the alt colours of biomemap.png and the overlay together (null = nothing is planted). See <see cref="AltSourceBuilder"/>.</summary>
    public readonly IAltBiomeSource? AltSource;
    /// <summary>altbiomes.json (null = no file: the defaults).</summary>
    public readonly AltBiomeOptions? AltOptions;
    /// <summary>The Director's "BC Legacy" switch, frozen when the world loaded (toggling it mid-world would only create tile seams).</summary>
    public readonly bool LegacyMode;
    /// <summary>This world is a Better Continents v11/v12 world running on the BC10 plugin: BC10 owns its terrain, so BetterLands is identity (and every editor is off).</summary>
    public readonly bool LegacyWorld;
    /// <summary>The Expand World Data legend of the biome map (<c>biomemap_names.json</c>) and the bits of its names; null when the world has none.</summary>
    public readonly LandsEwd? Ewd;

    /// <summary>True when the patches have nothing to do (vanilla terrain and biomes).</summary>
    public readonly bool IsInert;
    /// <summary>The heights are modified (profile or imported heightmap), so the biome should follow the final elevation.</summary>
    public readonly bool ModifiesHeights;

    public LandsWorldState(LandsProfile profile, HeightmapData? heights, BiomeMapData? biomeMap, bool legacyMode, TerrainDeltaLayer? delta = null, HeightmapParams? placement = null, bool legacyWorld = false,
                           AltMapData? altOverlay = null, string? altLegendText = null, IAltBiomeSource? altSource = null, AltBiomeOptions? altOptions = null, LandsEwd? ewd = null)
    {
        Ewd = ewd;
        Profile = profile;
        Placement = placement ?? HeightmapParams.Defaults;
        Heights = heights;
        BiomeMap = biomeMap;
        Delta = delta != null && delta.IsEmpty ? null : delta;
        LegacyMode = legacyMode;
        LegacyWorld = legacyWorld;
        AltOverlay = altOverlay;
        AltLegendText = altLegendText;
        AltSource = altSource;
        AltOptions = altOptions;
        // The delta layer adds metres AFTER the profile and the mountains, so it also moves the ground and the biome follows the final elevation.
        ModifiesHeights = heights != null || !profile.IsIdentity || Delta != null;
        IsInert = legacyMode || legacyWorld || (!ModifiesHeights && biomeMap == null && altSource == null && altOptions == null);
    }

    /// <summary>
    /// The biome a map id stands for: a base biome, or the bit Expand World Data gives the legend entry's name right now (None, no opinion, when it does not know it). Thread safe, no allocation.
    /// </summary>
    public Heightmap.Biome BiomeOf(BiomeMapData.Id id)
    {
        if (!BiomeMapData.IsEwd(id)) return BiomeMapData.ToBiome(id);
        LandsEwd? e = Ewd;
        return e != null ? e.BiomeOf(id) : Heightmap.Biome.None;
    }

    /// <summary>A copy of this state with some parts replaced (the arguments that are left out keep their current value).</summary>
    public LandsWorldState With(LandsProfile? profile = null, HeightmapData? heights = null, BiomeMapData? biomeMap = null, TerrainDeltaLayer? delta = null,
                                bool clearHeights = false, bool clearBiomeMap = false, bool clearDelta = false,
                                AltMapData? altOverlay = null, bool clearAltOverlay = false, AltBiomeOptions? altOptions = null, string? altLegendText = null, LandsEwd? ewd = null)
    {
        BiomeMapData? newMap = clearBiomeMap ? null : (biomeMap ?? BiomeMap);
        AltMapData? newOverlay = clearAltOverlay ? null : (altOverlay ?? AltOverlay);
        string? newLegendText = altLegendText ?? AltLegendText;
        // The planting layer follows the maps it is made of: when the alt plane of the biome map or the overlay (or the legend text) is a different object, build it again; otherwise the
        // very same source object stays (so a brush stroke that only paints base biomes does not look like an alt-biome change to the engine).
        IAltBiomeSource? source = AltSource;
        if (!ReferenceEquals(newMap?.AltPlaneIdentity, BiomeMap?.AltPlaneIdentity) || !ReferenceEquals(newOverlay, AltOverlay) || !string.Equals(newLegendText, AltLegendText, StringComparison.Ordinal))
            source = AltSourceBuilder.Build(newMap, newOverlay, newLegendText);
        return new(profile ?? Profile,
                   clearHeights ? null : (heights ?? Heights),
                   newMap,
                   LegacyMode,
                   clearDelta ? null : (delta ?? Delta),
                   Placement,
                   LegacyWorld,
                   newOverlay, newLegendText, source, altOptions ?? AltOptions, ewd ?? Ewd);
    }
}

/// <summary>Static holder for the published <see cref="LandsWorldState"/>.</summary>
internal static class LandsRuntime
{
    private static volatile LandsWorldState state = LandsWorldState.Inert;

    /// <summary>Read this ONCE per patch invocation into a local.</summary>
    public static LandsWorldState State => state;

    /// <summary>
    /// Publishes a snapshot. The alt-biome engine is told when the planting layer or its options are a different object from the ones it was last given (Lands keeps the same object
    /// while nothing alt-related changed, so a stroke of base biome paint does not count). <paramref name="alwaysTellEngine"/>: tell it even when nothing differs (a world load, a
    /// reload, the legacy and unload paths), so it never works from a stale world.
    /// </summary>
    public static void Publish(LandsWorldState next, string reason = "BetterLands", bool alwaysTellEngine = false)
    {
        next ??= LandsWorldState.Inert;
        LandsWorldState previous = state;
        state = next;
        if (alwaysTellEngine || !ReferenceEquals(previous.AltSource, next.AltSource) || !ReferenceEquals(previous.AltOptions, next.AltOptions))
            TellEngine(next, reason);
        if (!ReferenceEquals(previous.BiomeMap, next.BiomeMap) || !ReferenceEquals(previous.Ewd, next.Ewd) || previous.IsInert != next.IsInert || alwaysTellEngine)
            Published?.Invoke(next);
    }

    public static void Reset()
    {
        state = LandsWorldState.Inert;
        TellEngine(LandsWorldState.Inert, "BetterLands reset");
        Published?.Invoke(LandsWorldState.Inert);
    }

    /// <summary>
    /// Told when the painted map (or its EWD legend) of the published state changed: the module wires BetterOceans' hazard fallback here (<c>LandsHazards.Tell</c>), which reads the painted map straight from
    /// the state's pixels. Main thread.
    /// </summary>
    internal static Action<LandsWorldState>? Published;

    private static void TellEngine(LandsWorldState s, string reason)
    {
        try
        {
            AltBiomeEngine.Publish(s.LegacyWorld || s.LegacyMode ? null : s.AltSource, s.LegacyWorld || s.LegacyMode ? AltBiomeOptions.Default : (s.AltOptions ?? AltBiomeOptions.Default), reason);
        }
        catch (Exception ex)
        {
            BetterWorlds.Director.Core.BetterWorldsDirector.Log?.LogWarning($"[BetterLands] The alt-biome engine could not be told about the planting: {ex.Message}");
        }
    }
}
