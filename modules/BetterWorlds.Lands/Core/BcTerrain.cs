// Derived from Better Continents 10 (LGPL-2.1): BetterContinents.WorldGeneratorPatch.cs (GetBaseHeightV3, GetBaseHeightPrefixV3Alpha / PostfixV3Alpha, ComputeProceduralBiomeNoise, the height and rough
// postfixes, AddRiversPrefix, DisableGap), BetterContinentsSettings.cs (ApplyHeightmap, ApplyRoughmap, ShouldHeightMapOverrideAll) and Patcher.cs (which of them a world gets).

using System;
using System.Threading;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Lands.Core.Noise;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Better Continents 10's height formulas as pure functions (CONTRACT-BC format 5), in BC10's units (a base height of 1 = 200 m, the sea at 0.15) and in BC10's order of float operations. Unity's
/// <c>Mathf.Lerp</c> clamps t; so do these. The Perlin noise is a delegate (<see cref="Perlin"/>: Unity's own in the game, a port of it in the offline tests). Thread safe, no allocation.
/// </summary>
internal static class BcTerrainMath
{
    /// <summary>Unity's <c>Mathf.PerlinNoise</c>, which BC10's biome noise uses (the offline tests put a port of it here: the engine's own is native code).</summary>
    internal static Func<float, float, float> Perlin = UnityPerlin;

    // (a method of ours around the native call, so that nothing but calling it needs the engine)
    private static float UnityPerlin(float x, float y) => Mathf.PerlinNoise(x, y);

    public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

    /// <summary><c>Mathf.Lerp</c>.</summary>
    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

    /// <summary>The game's <c>Utils.LerpStep</c>.</summary>
    public static float LerpStep(float l, float h, float v) => Clamp01((v - l) / (h - l));

    /// <summary>The game's <c>Utils.Length</c>.</summary>
    public static float Length(float x, float y) => (float)Math.Sqrt(x * x + y * y);

    /// <summary>
    /// <c>GetBaseHeightV3</c>'s "avoid mountains in the center" (Mountains Allowed At Center = false): within <paramref name="minMountainDistance"/> of the centre (the game's <c>m_minMountainDistance</c>) a base
    /// height above 0.28 is squashed towards 0.28 .. 0.38, fading back to the height over the last 400 m.
    /// </summary>
    public static float CentreClamp(float baseHeight, float distance, float minMountainDistance)
    {
        if (distance < minMountainDistance && baseHeight > 0.28f)
        {
            float t3 = Clamp01((baseHeight - 0.28f) / 0.099999994f);
            baseHeight = Lerp(Lerp(0.28f, 0.38f, t3), baseHeight, LerpStep(minMountainDistance - 400f, minMountainDistance, distance));
        }
        return baseHeight;
    }

    /// <summary>Heightmap Alpha (<c>GetBaseHeightPrefixV3Alpha</c> and its postfix): the game's own base height where the alpha is 0, Better Continents' where it is 1, <c>Lerp</c> between.</summary>
    public static float AlphaBlend(float gameBase, float bcBase, float alpha) => alpha <= 0f ? gameBase : (alpha >= 1f ? bcBase : Lerp(gameBase, bcBase, alpha));

    /// <summary><c>ApplyRoughmap</c>: the smooth (heightmap) height towards the game's own rough biome height by the rough map's value times Roughmap Blend.</summary>
    public static float Rough(float smoothHeight, float roughHeight, float roughValue, float roughmapBlend) => Lerp(smoothHeight, roughHeight, roughValue * roughmapBlend);

    /// <summary>
    /// The game's <c>BaseHeightTilt</c> over four base heights at (x - 1, z), (x + 1, z), (x, z - 1), (x, z + 1): <c>|b(x+1) - b(x-1)| + |b(z-1) - b(z+1)|</c>, in the game's order of operations.
    /// </summary>
    public static float Tilt(float xMinus, float xPlus, float zMinus, float zPlus)
        => (float)((double)Math.Abs((float)((double)xPlus - (double)xMinus)) + (double)Math.Abs((float)((double)zMinus - (double)zPlus)));

    /// <summary>
    /// <c>ComputeProceduralBiomeNoise</c> for Mountain and Deep North (Mountain Noise): Perlin ridges, micro noise and a tilt term, faded in from 30 m to 50 m of the smooth height (absolute metres, the sea at
    /// 30), times 200 m and <paramref name="scale"/>. 0 at a scale of 0.0001 or less.
    /// </summary>
    public static float MountainNoise(float wx, float wy, float offset3, float tilt, float smoothHeight, float scale)
    {
        if (scale <= 0.0001f) return 0f;
        float altitudeFade = Clamp01((smoothHeight - 30f) / 20f);
        if (altitudeFade <= 0f) return 0f;
        Func<float, float, float> perlin = Perlin;

        double nx = (double)wx + 100000.0 + offset3;
        double ny = (double)wy + 100000.0 + offset3;

        float p1 = perlin((float)(nx * 0.01), (float)(ny * 0.01));
        float p2 = perlin((float)(nx * 0.02), (float)(ny * 0.02));
        float p3 = perlin((float)(nx * 0.05), (float)(ny * 0.05));
        float p4 = perlin((float)(nx * 0.1), (float)(ny * 0.1));

        float n5 = p1 * p2;
        n5 += p3 * p4 * n5 * 0.5f;

        float micro = perlin((float)(nx * 0.1), (float)(ny * 0.1)) * 0.01f
                    + perlin((float)(nx * 0.4), (float)(ny * 0.4)) * 0.003f;

        float ridgeTilt = perlin((float)(nx * 0.2), (float)(ny * 0.2)) * 2f * tilt;

        return (0.2f * n5 + micro + ridgeTilt) * 200f * scale * altitudeFade;
    }

    /// <summary><c>ComputeProceduralBiomeNoise</c> for Mistlands (Mistlands Noise): stepped crags, <c>0.4 * m1^1.5 * 200 m * scale</c>, faded in from 10 m to 25 m of the smooth height.</summary>
    public static float MistlandsNoise(float wx, float wy, float offset4, float smoothHeight, float scale)
    {
        if (scale <= 0.0001f) return 0f;
        float altitudeFade = Clamp01((smoothHeight - 10f) / 15f);
        if (altitudeFade <= 0f) return 0f;
        Func<float, float, float> perlin = Perlin;

        double nx = (double)wx + 100000.0 + offset4;
        double ny = (double)wy + 100000.0 + offset4;

        float m1 = perlin((float)(nx * 0.02 * 0.7), (float)(ny * 0.02 * 0.7))
                 * perlin((float)(nx * 0.04 * 0.7), (float)(ny * 0.04 * 0.7));
        m1 += perlin((float)(nx * 0.03 * 0.7), (float)(ny * 0.03 * 0.7))
            * perlin((float)(nx * 0.05 * 0.7), (float)(ny * 0.05 * 0.7))
            * m1 * 0.5f;

        return 0.4f * (float)Math.Pow(Math.Max(0f, m1), 1.5f) * 200f * scale * altitudeFade;
    }

    /// <summary>Which noise a biome label takes: Mountain and Deep North Mountain Noise (1), Mistlands Mistlands Noise (2), every other label (an Expand World Data biome too) none (0).</summary>
    public static int NoiseKind(Heightmap.Biome biome)
        => biome == Heightmap.Biome.Mountain || biome == Heightmap.Biome.DeepNorth ? 1 : (biome == Heightmap.Biome.Mistlands ? 2 : 0);

    /// <summary><c>ComputeProceduralBiomeNoise</c> for a label, with the tilt given (the offline tests; the game works the tilt out only when the Mountain noise needs it).</summary>
    public static float BiomeNoise(Heightmap.Biome biome, float wx, float wy, float offset3, float offset4, float tilt, float smoothHeight, float mountainNoise, float mistlandsNoise)
    {
        switch (NoiseKind(biome))
        {
            case 1: return MountainNoise(wx, wy, offset3, tilt, smoothHeight, mountainNoise);
            case 2: return MistlandsNoise(wx, wy, offset4, smoothHeight, mistlandsNoise);
            default: return 0f;
        }
    }
}

/// <summary>
/// A grey map (roughmap.png, or heightmap.png's alpha) over the square the heightmap covers, read bilinearly between pixel centres with the position clamped to the square, as BC10 reads its float maps
/// (<c>ImageMapFloat.Sample</c> with <c>Normalize</c>). Immutable; safe on any thread.
/// </summary>
internal sealed class BcGreyMap
{
    public readonly MapGrid16 Grid;
    private readonly float invSide;

    public BcGreyMap(MapGrid16 grid, HeightmapParams placement)
    {
        Grid = grid;
        invSide = 1f / placement.Side;
    }

    /// <summary>The value 0..1 at (wx, wz).</summary>
    public float Sample(float wx, float wz)
    {
        float u = BcTerrainMath.Clamp01(wx * invSide + 0.5f);
        float v = BcTerrainMath.Clamp01(0.5f - wz * invSide);
        int w = Grid.Width, h = Grid.Height;
        float xa = u * (w - 1), ya = v * (h - 1);
        int xi = (int)Math.Floor(xa), yi = (int)Math.Floor(ya);
        float xd = xa - xi, yd = ya - yi;
        int x0 = Math.Min(Math.Max(xi, 0), w - 1), x1 = Math.Min(Math.Max(xi + 1, 0), w - 1);
        int y0 = Math.Min(Math.Max(yi, 0), h - 1), y1 = Math.Min(Math.Max(yi + 1, 0), h - 1);
        Grid.Quad(x0, x1, y0, y1, out ushort v00, out ushort v10, out ushort v01, out ushort v11);
        const float Inv = 1f / 65535f;
        float top = v00 * Inv + (v10 * Inv - v00 * Inv) * xd;
        float bottom = v01 * Inv + (v11 * Inv - v01 * Inv) * xd;
        return top + (bottom - top) * yd;
    }
}

/// <summary>
/// What a world that applies Better Continents 10's terrain keys needs beyond the heightmap's own reading (<see cref="HeightmapKeys"/>): the keys, the rough map, the heightmap's alpha, and which of BC10's
/// patches it wants. Built on the main thread with the Lands snapshot (<see cref="Build"/>), for one <see cref="HeightmapData"/> object: the patches use it only with the snapshot whose heightmap it was made for,
/// so a reload never mixes the two. Immutable; read once per call on the HeightmapBuilder workers.
/// <list type="bullet">
/// <item>Override All on (<see cref="Heights"/> replaces the height, as in every BetterWorlds world): the centre clamp, the alpha blend with the game's own base height and the Mountain / Mistlands noise are applied in
/// BetterLands' height postfix, before the elevation profile (BC10's postfix sets <c>GetBaseHeight * 200 + noise</c> and nothing else). No drop-off (BetterWorlds' edge as before), unless the cfg says
/// <c>Map Edge Drop-off = true</c> in so many words (<see cref="BcTerrainKeys.RimDropOff"/>): then BC10's V3 drop-off past World Size, as its base height has it.</item>
/// <item>Override All off (<see cref="GameTerrain"/>): the game's <c>GetBaseHeight</c> answers BC10's V3 base height from the heightmap (with the drop-off unless Map Edge Drop-off is off, the centre clamp,
/// the alpha), so the game's own biome heights, rivers and gaps are made over it; the height postfix keeps the game's result, or with a rough map mixes it with the smooth one.</item>
/// <item>The noise stack (<see cref="Noise"/>, noisestack.json, CONTRACT-BC format 9): V3's base height is the stack laid over <c>ApplyHeightmap</c> (over 0 without a heightmap), then the sea level, the
/// drop-off and the centre clamp, in both modes. A world with the stack and no heightmap is BC10's preset world: Override All needs a heightmap in BC10 (<c>ShouldHeightMapOverrideAll</c>), so the game's
/// own biome heights are made over the noise everywhere (<see cref="GameTerrain"/> whatever the cfg says).</item>
/// </list>
/// </summary>
internal sealed class BcHeights
{
    public readonly BcTerrainKeys Keys;
    /// <summary>heightmap.png (null: a world shaped by the noise stack alone).</summary>
    public readonly HeightmapData? Heights;
    /// <summary>noisestack.json (BC10's noise layers), or null.</summary>
    public readonly BcNoiseStack? Noise;
    /// <summary>roughmap.png (Override All off only), or null.</summary>
    public readonly BcGreyMap? Rough;
    /// <summary>heightmap.png's alpha (Heightmap Alpha with a picture that has one), or null.</summary>
    public readonly BcGreyMap? Alpha;
    /// <summary>Override All off, or no heightmap (the noise alone): the game's biome heights over BC10's base height (the GetBaseHeight hook).</summary>
    public readonly bool GameTerrain;
    /// <summary>The height postfix takes BetterLands' Better Continents path (otherwise the plain one, which already reads Blend / Add / Mask).</summary>
    public readonly bool Active;
    /// <summary>One line for the log and the F7 Lands tab.</summary>
    public readonly string Summary;
    // BC10's SeaLevelAdjustment field, Lerp(1, -1, Sea Level Adjustment), of the base height the noise path makes: heightmap.png's own, or heightmap.cfg's for a world without one
    private readonly float seaUnits;

    private BcHeights(BcTerrainKeys keys, HeightmapData? heights, BcNoiseStack? noise, float seaLevelAdjustment, BcGreyMap? rough, BcGreyMap? alpha, string summary)
    {
        Keys = keys;
        Heights = heights;
        Noise = noise;
        Rough = rough;
        Alpha = alpha;
        GameTerrain = keys.GameTerrain || heights == null;
        Active = keys.Applies && (GameTerrain || keys.Noise || noise != null || alpha != null || !keys.MountainsAllowedAtCenter || keys.RimDropOff);
        Summary = summary;
        seaUnits = HeightmapData.SeaUnits(heights != null ? heights.Parameters.SeaLevelAdjustment : seaLevelAdjustment);
    }

    /// <summary>The part of the terrain keys that changes how heightmap.png is read and labelled (<see cref="HeightmapKeys.None"/>, the 0.11.1 reading, for a world that does not apply them).</summary>
    public static HeightmapKeys KeysOf(BcTerrainKeys keys)
        => keys.Applies ? new HeightmapKeys(keys.Blend, keys.Add, keys.Mask, keys.GameTerrain, keys.Noise) : HeightmapKeys.None;

    /// <summary>For the offline tests (<paramref name="seaLevelAdjustment"/>: the cfg's, read only without a heightmap).</summary>
    internal static BcHeights ForTests(BcTerrainKeys keys, HeightmapData? heights, BcGreyMap? rough = null, BcGreyMap? alpha = null, BcNoiseStack? noise = null, float seaLevelAdjustment = 0.5f)
        => new(keys, heights, noise, seaLevelAdjustment, rough, alpha, "");

    /// <summary>The rivers (<c>AddRivers</c>) are kept out of the game's biome heights: Override All off with Rivers = false.</summary>
    public bool NoRivers => GameTerrain && !Keys.Rivers;
    /// <summary>The game's flattening around the Ashlands ring is off: Override All off with Ashlands Gap = false (BC10's default).</summary>
    public bool NoAshlandsGap => GameTerrain && !Keys.AshlandsGap;
    /// <summary>As <see cref="NoAshlandsGap"/> for the Deep North.</summary>
    public bool NoDeepNorthGap => GameTerrain && !Keys.DeepNorthGap;

    // ---- the published one -------------------------------------------------------------------------------------------------------------

    private static BcHeights? current;

    /// <summary>The snapshot of the loaded world (null: none, or the keys do not apply).</summary>
    public static BcHeights? Current => Volatile.Read(ref current);

    public static void Publish(BcHeights? bc) => Volatile.Write(ref current, bc);

    /// <summary>The published snapshot when it belongs to <paramref name="s"/> (made for its heightmap) and acts; null otherwise.</summary>
    public static BcHeights? For(LandsWorldState s)
    {
        BcHeights? bc = Volatile.Read(ref current);
        return bc != null && bc.Active && ReferenceEquals(bc.Heights, s.Heights) && !s.LegacyMode && !s.LegacyWorld ? bc : null;
    }

    // ---- building ------------------------------------------------------------------------------------------------------------------------

    /// <summary>The snapshot without a noise stack (see the other overload).</summary>
    public static BcHeights? Build(LandsWorldState s, BcTerrainKeys keys) => Build(s, keys, null);

    /// <summary>
    /// The snapshot for a freshly loaded Lands state: the keys the maps core published, the noise stack (noisestack.json, read by <see cref="BcNoiseWorld"/>), the rough map and the heightmap's alpha when the keys
    /// ask for them. Null when the world does not apply the keys, or has neither a heightmap nor a noise stack (BC10 too: its V3 base height needs one of them, Patcher.cs PatchGetBaseHeight). A map that cannot be
    /// read is said (and refuses a client's join, as every worldgen map); the rest goes on without it. Main thread.
    /// </summary>
    public static BcHeights? Build(LandsWorldState s, BcTerrainKeys keys, BcNoiseStack? noise)
    {
        MapDecodeFailure.Resolve(MapFiles.Roughmap);
        HeightmapData? heights = s.Heights;
        if (!keys.Applies || (heights == null && noise == null) || s.LegacyMode || s.LegacyWorld)
        {
            if (!keys.Applies && WorldConfigStore.Exists(MapFiles.Roughmap))
                BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {MapFiles.Roughmap} is not used: this world does not apply the Better Continents terrain keys (made before BetterWorlds 0.11.2).");
            return null;
        }
        var notes = new System.Text.StringBuilder();
        // the square the grey maps cover: the heightmap's, or for the noise alone the maps' placement (heightmap.cfg's World Size and Edge Size, else the world's)
        HeightmapParams placement = heights != null ? heights.Parameters : s.Placement;
        bool gameTerrain = keys.GameTerrain || heights == null;

        BcGreyMap? rough = null;
        if (WorldConfigStore.Exists(MapFiles.Roughmap))
        {
            if (!gameTerrain)
            {
                notes.Append("; roughmap.png not used (Heightmap Override All is on)");
            }
            else
            {
                byte[]? bytes = WorldConfigStore.ReadBytes(MapFiles.Roughmap);
                MapGrid16? grid = bytes != null ? MapLoader.Grey16(bytes, MapFiles.Roughmap, out string? problem) : null;
                if (grid != null) { rough = new BcGreyMap(grid, placement); notes.Append($"; roughmap.png {grid.Width}x{grid.Height}, Roughmap Blend {keys.RoughmapBlend:0.###}"); }
                else
                {
                    string why = bytes == null ? "it could not be read" : "it could not be decoded";
                    BetterWorldsDirector.Log?.LogError($"[BetterLands] {MapFiles.Roughmap}: {why}. The game's rough ground is not mixed in.");
                    MapDecodeFailure.Report(MapFiles.Roughmap, why, "The game's rough ground is not mixed in.", alreadyLogged: true);
                    notes.Append("; roughmap.png INVALID");
                }
            }
        }

        BcGreyMap? alpha = null;
        if (keys.Alpha && heights == null)
        {
            notes.Append("; Heightmap Alpha: no heightmap.png, nothing to blend");
        }
        else if (keys.Alpha && heights != null)
        {
            byte[]? bytes = WorldConfigStore.ReadBytes(LandsFiles.Heightmap);
            MapGrid16? grid = bytes != null ? MapLoader.Alpha16(bytes, LandsFiles.Heightmap, out string? problem) : null;
            if (grid != null) { alpha = new BcGreyMap(grid, heights.Parameters); notes.Append("; Heightmap Alpha: the alpha of heightmap.png blends it with the game's base height"); }
            else notes.Append("; Heightmap Alpha: heightmap.png has no alpha channel, so it is opaque everywhere");
        }

        string mode = gameTerrain
            ? "the game's biome heights over " + (heights == null ? "the noise stack's base height (no heightmap: Override All does not apply, as in Better Continents" : "the heightmap's base height (Override All off") +
              (keys.MapEdgeDropoff ? "" : ", no drop-off") + (keys.Rivers ? "" : ", no rivers") + (keys.AshlandsGap ? ", Ashlands gap" : "") + (keys.DeepNorthGap ? ", Deep North gap" : "") + ")"
            : "the heightmap overrides the heights";
        if (!keys.MountainsAllowedAtCenter) mode += "; no mountains at the centre";
        if (keys.RimDropOff && !gameTerrain) mode += "; Map Edge Drop-off: the heights drop away past World Size";
        if (keys.Noise && !gameTerrain) mode += $"; Mountain Noise {keys.MountainNoise:0.###}, Mistlands Noise {keys.MistlandsNoise:0.###}";
        if (noise != null) mode += $"; noise stack ({noise.Settings.Describe()}), seed {noise.Seed}" + (heights != null ? ", over the heightmap" : "");
        var bc = new BcHeights(keys, heights, noise, placement.SeaLevelAdjustment, rough, alpha, mode + notes);
        return bc;
    }

    // ---- the base height ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// BC10's V3 base height at (wx, wz) before the alpha: the heightmap's (shape), the noise stack, the sea level, the drop-off of the world's edge (<paramref name="dropOff"/>), the centre clamp. False outside the
    /// heightmap's square (a world without a heightmap has no square: the noise is everywhere).
    /// </summary>
    public bool TryV3(WorldGenerator wg, float wx, float wz, bool dropOff, out float baseHeight)
    {
        if (!TryBase(wx, wz, out baseHeight)) return false;
        float distance = BcTerrainMath.Length(wx, wz);
        if (dropOff) baseHeight = WorldSize.Current.DropOff(baseHeight, distance);
        if (!Keys.MountainsAllowedAtCenter) baseHeight = BcTerrainMath.CentreClamp(baseHeight, distance, wg.m_minMountainDistance);
        return true;
    }

    /// <summary>
    /// <c>GetBaseHeightV3</c> up to the drop-off, in BC10's order: <c>ApplyHeightmap</c> (0 without a heightmap), the noise stack over it, <c>- 0.15</c>, <c>+ SeaLevelAdjustment</c>. Without a stack it is the
    /// heightmap's <see cref="HeightmapData.TrySampleBase"/>, to the bit as before. False outside the heightmap's square.
    /// </summary>
    public bool TryBase(float wx, float wz, out float baseHeight)
    {
        BcNoiseStack? noise = Noise;
        HeightmapData? heights = Heights;
        baseHeight = 0f;
        if (noise == null) return heights != null && heights.TrySampleBase(wx, wz, out baseHeight);
        float applied = 0f;
        if (heights != null && !heights.TrySampleApplied(wx, wz, out applied)) return false;
        float b = noise.Apply(wx, wz, applied);
        b -= 0.15f;
        b += seaUnits;
        baseHeight = b;
        return true;
    }

    /// <summary>The alpha of the heightmap at (wx, wz): 1 (opaque) without Heightmap Alpha.</summary>
    public float AlphaAt(float wx, float wz) => Alpha != null ? Alpha.Sample(wx, wz) : 1f;

    /// <summary>
    /// What BC10's patched <c>GetBaseHeight</c> answers on an Override-All-on world (where BetterWorlds does not hook it): V3, with the drop-off only for an explicit <c>Map Edge Drop-off = true</c>
    /// (<see cref="BcTerrainKeys.RimDropOff"/>; a missing key is BetterWorlds' edge), blended with the game's own base height by the alpha. False outside the heightmap's square.
    /// </summary>
    private bool TryOverrideBase(WorldGenerator wg, float wx, float wz, out float baseHeight)
    {
        if (!TryV3(wg, wx, wz, Keys.RimDropOff, out baseHeight)) return false;
        if (Alpha == null) return true;
        float a = Alpha.Sample(wx, wz);
        if (a >= 1f) return true;
        baseHeight = BcTerrainMath.AlphaBlend(wg.GetBaseHeight(wx, wz, false), baseHeight, a);
        return true;
    }

    // ---- the height postfix ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// BetterLands' height postfix on a world with the Better Continents path (<see cref="Active"/>): <paramref name="game"/> is the game's result (every biome function, EWD's prefixes) and <paramref name="biome"/>
    /// the label the call was made with. The elevation profile (lands.json) comes after, as on every BetterWorlds world; BetterMountains' ranges, the terrain delta and the rest after that.
    /// </summary>
    public float ApplyHeights(WorldGenerator wg, LandsWorldState s, Heightmap.Biome biome, float wx, float wz, float game)
    {
        float h;
        if (GameTerrain)
        {
            h = game;
            // with a rough map: BC10's ApplyRoughmap between the smooth base height (the hook's) and the game's rough one (over the whole world when the noise alone shapes it)
            if (Rough != null && (Heights == null || Heights.Covers(wx, wz)))
                h = BcTerrainMath.Rough(wg.GetBaseHeight(wx, wz, false) * 200f, game, Rough.Sample(wx, wz), Keys.RoughmapBlend);
            return s.Profile.Apply(h);
        }
        if (!TryOverrideBase(wg, wx, wz, out float baseHeight)) return LandsLabeling.ApplyHeights(s, wx, wz, game);
        float smooth = baseHeight * 200f;
        h = smooth;
        if (Keys.Noise)
        {
            int kind = BcTerrainMath.NoiseKind(biome);
            // (the tilt costs four base heights: only where the Mountain noise is not 0 anyway)
            if (kind == 1 && Keys.MountainNoise > 0.0001f && smooth > 30f) h = smooth + BcTerrainMath.MountainNoise(wx, wz, wg.m_offset3, Tilt(wg, wx, wz), smooth, Keys.MountainNoise);
            else if (kind == 2) h = smooth + BcTerrainMath.MistlandsNoise(wx, wz, wg.m_offset4, smooth, Keys.MistlandsNoise);
        }
        return s.Profile.Apply(h);
    }

    /// <summary>The game's <c>BaseHeightTilt</c> over BC10's base height (what its patched <c>GetBaseHeight</c> gives): the heightmap's, ±1 m.</summary>
    private float Tilt(WorldGenerator wg, float wx, float wz)
    {
        float xm = Base(wg, (float)((double)wx - 1.0), wz), xp = Base(wg, (float)((double)wx + 1.0), wz);
        float zm = Base(wg, wx, (float)((double)wz - 1.0)), zp = Base(wg, wx, (float)((double)wz + 1.0));
        return BcTerrainMath.Tilt(xm, xp, zm, zp);
    }

    private float Base(WorldGenerator wg, float wx, float wz) => TryOverrideBase(wg, wx, wz, out float b) ? b : wg.GetBaseHeight(wx, wz, false);
}

/// <summary>
/// BC10's patches for a world with Heightmap Override All = false, or shaped by the noise stack alone, switched on at world load only for such a world (and off at the menu and for every other world):
/// <c>GetBaseHeight</c> answers BC10's V3 base height (the heightmap's and / or the noise stack's, blended with the game's own by the alpha), <c>AddRivers</c> keeps the height (Rivers = false), the two gaps are 1 (Ashlands Gap / Deep North Gap = false, BC10's default). Their own Harmony id;
/// each hook is applied on its own and a failure only leaves that one off. Every method runs on worker threads: one volatile read, no allocation, never throws.
/// </summary>
internal static class BcTerrainPatches
{
    public const string HarmonyId = "com.wubarrk.betterworlds.lands.bc";

    private static Harmony? harmony;
    private static bool baseHeight, rivers, ashlandsGap, deepNorthGap;
    private static BcHeights? hooked;

    /// <summary>Switches the hooks to what <paramref name="bc"/> wants (null: all off). Main thread; before the world's generator exists, so Pregenerate (rivers, streams) sees them.</summary>
    public static void Update(BcHeights? bc)
    {
        Volatile.Write(ref hooked, bc != null && bc.GameTerrain ? bc : null);
        harmony ??= new Harmony(HarmonyId);
        baseHeight = Switch(baseHeight, bc != null && bc.GameTerrain, "WorldGenerator.GetBaseHeight (Better Continents' base height under the game's biome heights)",
            AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBaseHeight)), nameof(BaseHeightPrefix), nameof(BaseHeightPostfix));
        rivers = Switch(rivers, bc != null && bc.NoRivers, "WorldGenerator.AddRivers (Rivers = false)",
            AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.AddRivers)), nameof(RiversPrefix), null);
        ashlandsGap = Switch(ashlandsGap, bc != null && bc.NoAshlandsGap, "WorldGenerator.CreateAshlandsGap (Ashlands Gap = false)",
            AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.CreateAshlandsGap)), nameof(GapPrefix), null);
        deepNorthGap = Switch(deepNorthGap, bc != null && bc.NoDeepNorthGap, "WorldGenerator.CreateDeepNorthGap (Deep North Gap = false)",
            AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.CreateDeepNorthGap)), nameof(GapPrefix), null);
    }

    /// <summary>The hooks that are on, for the status line ("" when none).</summary>
    public static string Status()
    {
        string s = (baseHeight ? "GetBaseHeight " : "") + (rivers ? "AddRivers " : "") + (ashlandsGap ? "CreateAshlandsGap " : "") + (deepNorthGap ? "CreateDeepNorthGap " : "");
        return s.TrimEnd();
    }

    private static bool Switch(bool applied, bool wanted, string what, System.Reflection.MethodInfo? target, string prefix, string? postfix)
    {
        if (applied == wanted) return applied;
        if (target == null)
        {
            BetterWorldsDirector.Log?.LogError($"[BetterLands] Could not find {what}: that Better Continents feature is off.");
            return false;
        }
        try
        {
            if (!wanted)
            {
                harmony!.Unpatch(target, HarmonyPatchType.All, HarmonyId);
                BetterWorldsDirector.Log?.LogInfo($"[BetterLands] Unpatched {what}.");
                return false;
            }
            harmony!.Patch(target, prefix: new HarmonyMethod(typeof(BcTerrainPatches), prefix),
                           postfix: postfix != null ? new HarmonyMethod(typeof(BcTerrainPatches), postfix) : null);
            BetterWorldsDirector.Log?.LogInfo($"[BetterLands] Patched {what}.");
            return true;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[BetterLands] Could not {(wanted ? "patch" : "unpatch")} {what}: {ex.Message}");
            try { harmony!.Unpatch(target, HarmonyPatchType.All, HarmonyId); } catch { /* nothing was applied */ }
            return false;
        }
    }

    // GetBaseHeight (private float GetBaseHeight(float wx, float wy, bool menuTerrain)): BC10's GetBaseHeightPrefixV3 / V3Alpha. Opaque: the heightmap answers and the game's formula is skipped; transparent: the
    // game's own; between: the game's runs and the postfix mixes in the heightmap's by the alpha (x = the heightmap's base height, y = the alpha). The arguments are bound by position (__0 wx, __1 wy,
    // __2 menuTerrain), so a renamed parameter in a newer game cannot stop the patch.
    private static bool BaseHeightPrefix(WorldGenerator __instance, float __0, float __1, bool __2, ref float __result, out Vector2 __state)
    {
        __state = Vector2.zero;
        try
        {
            BcHeights? bc = Volatile.Read(ref hooked);
            if (bc == null || __2 || __instance.m_world == null || __instance.m_world.m_menu) return true;
            if (!bc.TryV3(__instance, __0, __1, bc.Keys.MapEdgeDropoff, out float v3)) return true;
            float alpha = bc.AlphaAt(__0, __1);
            if (alpha <= 0f) return true;
            if (alpha >= 1f)
            {
                __result = v3;
                return false;
            }
            __state = new Vector2(v3, alpha);
            return true;
        }
        catch
        {
            return true;      // the game's own base height
        }
    }

    private static void BaseHeightPostfix(ref float __result, Vector2 __state)
    {
        if (__state.y > 0f && __state.y < 1f) __result = BcTerrainMath.Lerp(__result, __state.x, __state.y);
    }

    // AddRivers (private float AddRivers(float wx, float wy, float h)): BC10's AddRiversPrefix (__2 is h).
    private static bool RiversPrefix(float __2, ref float __result)
    {
        __result = __2;
        return false;
    }

    // CreateAshlandsGap / CreateDeepNorthGap: BC10's DisableGap.
    private static bool GapPrefix(ref double __result)
    {
        __result = 1d;
        return false;
    }
}
