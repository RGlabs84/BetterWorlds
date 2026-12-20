// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>The <c>High Terrain</c> setting of heightmap.cfg: which worlds get the patches of the game's height rules.</summary>
public enum HighTerrainMode
{
    /// <summary>The default: a world whose heightmap is read at a Heightmap Amount above 5 gets them, every other world keeps the game's own rules.</summary>
    Auto = 0,
    /// <summary>Every BetterWorlds world gets them, whatever its heights.</summary>
    On = 1,
    /// <summary>No world gets them: the game's own height rules, whatever the amount.</summary>
    Off = 2,
}

/// <summary>What the High Terrain decision needs to know about the world being loaded.</summary>
public readonly struct HighTerrainInput
{
    /// <summary>A world BetterWorlds shapes: not the menu world, not a Better Continents (BC10) world.</summary>
    public readonly bool ShapesWorld;
    public readonly bool HasHeightmap;
    public readonly float HeightmapAmount;
    /// <summary>The Sea Level Adjustment setting (0.5 neutral): the sea shifts by <c>1 - 2 s</c> units of 200 m.</summary>
    public readonly float SeaLevelAdjustment;
    public readonly HighTerrainMode Mode;
    /// <summary>Better Continents' terrain keys of a world that applies them (CONTRACT-BC format 5; 1, 0, on, off for any other world).</summary>
    public readonly float HeightmapBlend;
    public readonly float HeightmapAdd;
    public readonly bool OverrideAll;
    public readonly bool HeightmapAlpha;

    public HighTerrainInput(bool shapesWorld, bool hasHeightmap, float heightmapAmount, float seaLevelAdjustment, HighTerrainMode mode)
        : this(shapesWorld, hasHeightmap, heightmapAmount, seaLevelAdjustment, mode, 1f, 0f, true, false)
    {
    }

    public HighTerrainInput(bool shapesWorld, bool hasHeightmap, float heightmapAmount, float seaLevelAdjustment, HighTerrainMode mode, float heightmapBlend, float heightmapAdd, bool overrideAll, bool heightmapAlpha)
    {
        ShapesWorld = shapesWorld;
        HasHeightmap = hasHeightmap;
        HeightmapAmount = heightmapAmount;
        SeaLevelAdjustment = seaLevelAdjustment;
        Mode = mode;
        HeightmapBlend = heightmapBlend;
        HeightmapAdd = heightmapAdd;
        OverrideAll = overrideAll;
        HeightmapAlpha = heightmapAlpha;
    }

    /// <summary>The terrain keys are what a world that does not apply them has: the heightmap's height is the terrain.</summary>
    public bool PlainKeys => HeightmapBlend == 1f && HeightmapAdd == 0f && OverrideAll && !HeightmapAlpha;

    public static readonly HighTerrainInput None = new HighTerrainInput(false, false, 1f, 0.5f, HighTerrainMode.Auto);
}

/// <summary>
/// Terrain up to 16 km above the sea (BC10's High Terrain, ported whole). Heightmap Amount reaches 81, but Valheim 1.0 was written for terrain that stops at about 400 m, and a few of its rules hold an absolute
/// height in a number: what is "inside a dungeon", where the ground is looked for, how high a plant or a creature may be, which heights the AI can walk. Each is a code path of its own, patched in
/// <c>HighTerrainPatches</c> (the IL and prefixes) and switched in <c>HighTerrainToggles</c>; the numbers and rules they stand on are here. All of it is switched on by one decision (<see cref="Wanted"/>).
/// This file is the pure part (no Unity): the decision, the bound on how high the land can be, and the arithmetic the patched code calls.
/// </summary>
public static partial class HighTerrain
{
    /// <summary>What <c>Character.InInterior</c> calls inside a dungeon: higher than this. A dungeon is built 5000 m above its entrance, so in vanilla nothing else is ever that high.</summary>
    public const float InteriorHeight = 3000f;

    /// <summary>
    /// The rule in a high world: inside a dungeon is higher than <see cref="InteriorHeight"/> AND more than this above the ground below. A dungeon is 5000 m above the ground of its own zone, so more than 4000 m above the
    /// ground below it; a person on a mountain is a few metres above theirs.
    /// </summary>
    public const float InteriorAboveGround = 3000f;

    /// <summary>The most Heightmap Amount a vanilla-height world uses: a world read at more is a high world under Auto (its land reaches 940 m at 5, 2800 m at 14.3).</summary>
    public const float OldMaxAmount = 5f;

    /// <summary>
    /// How far above the highest terrain the game's absolute ground rays start (a ray that starts under the ground finds none): 1000 m covers the Mountain biome's tilt term and the 8 m a player's terrain tools add
    /// for slopes up to about 220, and the ray is longer by as much as it starts higher.
    /// </summary>
    public const float RayMargin = 1000f;

    /// <summary>The upper limit of an altitude rule that means "no limit": the default of the game's altitude fields, in metres over the water. A cap lower than this is a rule (the water's, the tree line) and stays.</summary>
    public const float NoLimitAltitude = 1000f;

    /// <summary>RandomSpawn and RandomObject: the elevation (over the sea's 0) their parts are switched off above, 10000 unless a prefab says otherwise.</summary>
    public const int NoLimitElevation = 10000;

    /// <summary>The AI's navigation tiles cover -500 m to 5500 m. A dungeon's rooms stand 5000 m above the entrance, so a tile whose ground is higher than this has its dungeon outside it.</summary>
    public const float TileGroundLimit = 400f;
    public const float TileCentreAboveGround = 2500f;

    /// <summary>An alt biome's upper limit of the mean height of a sector (<c>m_maxAvgHeight</c>, 10000 m unless it says otherwise).</summary>
    public const float NoLimitAverageHeight = 10000f;

    // ---- how high the land can be (MaxMetres) -------------------------------------------------------------------------------------
    //
    // The game counts heights in units of 200 m with the sea at 0.15 (30 m). BetterLands replaces the biome height by the heightmap's (Y = 30 + (norm * Amount - 0.30) * 200 + (1 - 2 s) * 200), so the base height
    // of a point is at most b = Amount - 0.15 + the sea shift, and the terrain is 200 m * b. Where a world has no heightmap the game's own base height shows (the highest is GameBaseMax units, under 950 m), over
    // the same formulas. A world that applies Better Continents' terrain keys gets BC10's bound (its HighTerrain.MaxMetres): b = Amount * Blend + max(0, Add) - 0.15 + the sea shift, and with Heightmap Override
    // All off the game's biome heights over it, whose highest is the Mountain biome's, which DOUBLES what is over 0.4 (80 m): max(2b - 0.4 + MountainNoiseUnits, b + MistlandsRise); with Heightmap Alpha the game's
    // own base height too.
    private const float MetresPerUnit = 200f;
    private const float BaseOffset = 0.15f;
    private const float PerlinMax = 1.15f;
    private const float MountainStart = 0.4f;
    // BC10: u * v + w * x * u * v * 0.5 with every noise at PerlinMax; the Mountain biome's noise term (0.2 n + 0.01 p + 0.003 q) and the Mistlands rise at their largest.
    private static float FieldNoiseMax => PerlinMax * PerlinMax * (1f + 0.5f * PerlinMax * PerlinMax);
    private static readonly float MountainNoiseUnits = 0.2f * FieldNoiseMax + 0.013f * PerlinMax;
    private static readonly float MistlandsRise = 0.4f * (float)Math.Pow(FieldNoiseMax, 1.5) + 0.04f * PerlinMax + 1f / 400f + 0.002f * PerlinMax;

    /// <summary>The game's own base height (<c>WorldGenerator.GetBaseHeight</c>) at its largest, in units of 200 m: with every noise at its maximum 4.74 (948 m); the real highest mountain is under 370 m.</summary>
    internal static readonly float GameBaseMax = GameBase(PerlinMax);

    private static float GameBase(float noise)
    {
        float pp = noise * noise;
        float n = pp;
        n += pp * n * 0.9f;
        n += pp * 0.5f * n;
        return n - 0.07f;
    }

    /// <summary>
    /// The height in metres over zero the terrain of this world cannot pass (the sea is at 30 m): the top the ground rays start over, <see cref="RayMargin"/> more, and the altitude limits are lifted to.
    /// 0 when BetterWorlds does not shape the world. It does not look at the picture: a world is the same high world whatever the image holds.
    /// </summary>
    public static float MaxMetres(in HighTerrainInput s)
    {
        if (!s.ShapesWorld) return 0f;
        float sea = Math.Max(0f, Sane(1f - 2f * Sane(s.SeaLevelAdjustment)));
        float units = 0f;
        if (s.PlainKeys)
        {
            if (s.HasHeightmap)
                units = Sane(s.HeightmapAmount) - BaseOffset + sea;
            else
                units = GameBaseMax + sea;
            return Math.Max(0f, units) * MetresPerUnit;
        }
        // BC10's bound (HighTerrain.MaxMetres) for a world that applies its terrain keys
        bool overrides = s.HasHeightmap && s.OverrideAll;
        if (s.HasHeightmap)
        {
            float blend = MapMath.Clamp(Sane(s.HeightmapBlend), 0f, 1f);
            units = Units(Sane(s.HeightmapAmount) * blend + Math.Max(0f, Sane(s.HeightmapAdd)) - BaseOffset + sea, overrides);
        }
        if (!s.HasHeightmap || s.HeightmapAlpha)
            units = Math.Max(units, Units(GameBaseMax + sea, overrides));
        return Math.Max(0f, units) * MetresPerUnit;
    }

    // The most the terrain is over a base height b, in units of 200 m (BC10's HighTerrain.Units).
    private static float Units(float b, bool overrides) => overrides ? b : Math.Max(2f * b - MountainStart + MountainNoiseUnits, b + MistlandsRise);

    private static float Sane(float v) => float.IsNaN(v) || float.IsInfinity(v) ? 0f : MapMath.Clamp(v, -1000f, 1000f);

    /// <summary>Whether the patches are wanted: BetterWorlds shapes the world and its High Terrain setting says so (Auto: a heightmap read at an amount above <see cref="OldMaxAmount"/>).</summary>
    public static bool Wanted(in HighTerrainInput s)
        => s.ShapesWorld && (s.Mode == HighTerrainMode.On || (s.Mode == HighTerrainMode.Auto && HighByAmount(s)));

    /// <summary>What Auto goes by: a heightmap read at an amount above the old most.</summary>
    public static bool HighByAmount(in HighTerrainInput s) => s.HasHeightmap && s.HeightmapAmount > OldMaxAmount;

    // ---- the state the patched game code reads ------------------------------------------------------------------------------------

    // What the world loaded now reaches; zero while it is not a high world. Written on the main thread by Update, read by the patched game code wherever that runs.
    private static volatile bool active;
    private static volatile float top;
    private static volatile float rayTop;
    private static volatile float altitudeCap;

    /// <summary>Whether the loaded world is a high world (<see cref="Update"/>).</summary>
    public static bool Active => active;

    /// <summary>The most its terrain can reach, in metres, or zero.</summary>
    public static float Top => top;

    /// <summary>Where the absolute ground rays start now (0 for a world that is not high).</summary>
    public static float RayTop => rayTop;

    // What Update said last (null: nothing worth saying), so that a world load that changes nothing says nothing.
    private static string? said;

    /// <summary>
    /// Sets the state for the world being loaded (or the menu's), before the toggles are switched. Returns a line for the log, or null when there is nothing to say.
    /// </summary>
    public static string? Update(in HighTerrainInput s)
    {
        bool on = Wanted(s);
        float reach = on ? MaxMetres(s) : 0f;
        bool was = active;
        if (on != active || reach != top)
        {
            top = reach;
            rayTop = on ? reach + RayMargin : 0f;
            altitudeCap = on ? reach : 0f;
            active = on;
            ForgetGround();
        }
        string? note = on ? OnNote(s, reach) : s.ShapesWorld && s.Mode == HighTerrainMode.Off && HighByAmount(s) ? OffNote(s) : null;
        string? result = null;
        if (note != null)
        {
            if (note != said) result = note;
        }
        else if (was)
            result = "High terrain: off (no high world is loaded): the game's own height rules apply";
        said = note;
        return result;
    }

    /// <summary>Forgets the state (offline tests).</summary>
    internal static void ResetForTests()
    {
        active = false;
        top = 0f;
        rayTop = 0f;
        altitudeCap = 0f;
        said = null;
        ForgetGround();
    }

    private static string OnNote(in HighTerrainInput s, float reach)
    {
        string what = $"BetterWorlds patches the game's rules that hold a height (what is inside a dungeon, where the ground is looked for from {reach + RayMargin:0} m, "
            + $"altitude limits of {NoLimitAltitude:0} m and more, the grass, the AI's tiles)";
        return s.Mode == HighTerrainMode.On
            ? $"High terrain: High Terrain is On for this world, so its land can reach {reach:0} m at most: {what}"
            : $"High terrain: this world's heightmap is read at Heightmap Amount {s.HeightmapAmount:0.##}, above the {OldMaxAmount:0} that vanilla-height worlds use, so its land can reach {reach:0} m: {what}";
    }

    private static string OffNote(in HighTerrainInput s)
        => $"High terrain: High Terrain is Off for this world, whose heightmap is read at Heightmap Amount {s.HeightmapAmount:0.##} (its land can reach {MaxMetres(s):0} m): the game's own height rules stand, "
         + "so there is no grass above 500 m, no plants, creatures or locations above about 1,000 m, anything above 3,000 m counts as inside a dungeon, and no ground is found above 6,000 m";

    // ---- the arithmetic the patched game code calls ---------------------------------------------------------------------------------

    /// <summary>
    /// <c>Character.InInterior</c> for a point at height <paramref name="y"/> (x, z for the ground below): higher than <see cref="InteriorHeight"/>; in a high world also more than
    /// <see cref="InteriorAboveGround"/> above the ground below it and above the highest terrain there is.
    /// </summary>
    public static bool InteriorAt(float x, float y, float z)
    {
        if (!(y > InteriorHeight)) return false;
        if (!active) return true;
        // Higher over the sea than the land can be, and 3000 m more: over every ground there is.
        if (y - top > InteriorAboveGround) return true;
        return y - GroundBelow(x, z, y) > InteriorAboveGround;
    }

    /// <summary>
    /// The start of a ground ray that starts at a height of its own (<c>ZoneSystem.GetGroundHeight</c>'s 6000 m, the AI's <c>FindGround</c>): at least above the highest terrain. A world that is not high keeps the game's.
    /// </summary>
    public static float RayStart(float vanilla) => vanilla > rayTop ? vanilla : rayTop;

    /// <summary>
    /// A ray of the game's that starts at a height of its own, so many metres long, as long as it was and as much longer as its start is higher now: it reaches as deep as it did.
    /// </summary>
    public static float RayLength(float length, float vanillaStart) => length + (rayTop > vanillaStart ? rayTop - vanillaStart : 0f);

    /// <summary>The origin of a ray that starts over a point (<c>p + Vector3.up * 5000f</c>, the grass's 500 m): lifted to the top of the world when it is under it.</summary>
    public static float RaiseOriginY(float originY) => originY < rayTop ? rayTop : originY;

    /// <summary>
    /// <c>ZoneSystem.IsBlocked(p)</c> looks for a "blocker" from 2000 m over the point (down 10000 m): over the ground, and under it for a zone's vegetation, whose points have y 0. So the start is 2000 m over the
    /// higher of the point and the ground below it, and not over the top of the world, which would take in the dungeons standing 5000 m over their entrances.
    /// </summary>
    public static float BlockerLiftAt(float x, float y, float z)
    {
        if (!active) return 2000f;
        float lift = GroundAt(x, z) + 2000f - y;
        return lift > 2000f ? lift : 2000f;
    }

    /// <summary>The upper altitude of a vegetation, location, spawn or grass entry: a limit of the game's "no limit" 1000 m or more is the top of the world, a lower one is a rule and stays.</summary>
    public static float MaxAltitude(float cap) => cap >= NoLimitAltitude && cap < altitudeCap ? altitudeCap : cap;

    /// <summary>RandomSpawn and RandomObject's upper elevation.</summary>
    public static int MaxElevation(int elevation) => active && elevation == NoLimitElevation ? int.MaxValue : elevation;

    /// <summary>An alt biome's upper limit of the mean height of a sector.</summary>
    public static float MaxAverageHeight(float cap) => active && cap >= NoLimitAverageHeight && cap < top + RayMargin ? top + RayMargin : cap;

    /// <summary>
    /// Where the AI's navigation tile of a tile id is centred in height. Valheim's tiles are 6000 m high and centred on 2500 m (-500 m to 5500 m): the ground, and the dungeon 5000 m above it, are inside only while
    /// the ground is under 400 m. Above that the tile is centred 2500 m over its ground, which keeps both inside.
    /// </summary>
    public static float TileCentre(float x, float z, float vanilla)
    {
        if (!active) return vanilla;
        float ground = GroundAt(x, z);
        return ground > TileGroundLimit ? ground + TileCentreAboveGround : vanilla;
    }

    /// <summary>The Valkyrie that carries a new player in starts 500 m up and comes down to 100 m: over a sea level ground. On high ground that is under the ground, so both heights are lifted by how far over the water the player stands.</summary>
    public static float ValkyrieLift(float playerY) => active ? Math.Max(0f, playerY - 30f) : 0f;

    // ---- the ground below a point (Unity side: HighTerrain.cs) ----------------------------------------------------------------------------

    /// <summary>For tests and the game side: what stands in for the game's ground height under (x, z).</summary>
    internal static Func<float, float, float>? GroundSource;

    private static partial void ForgetGround();
    private static partial float GroundBelow(float x, float z, float y);
    private static partial float GroundAt(float x, float z);
}
