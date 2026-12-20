using System;
using System.Globalization;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// The Better Continents 10 terrain keys of heightmap.cfg that change how heightmap.png is read and what the terrain is made of (CONTRACT-BC format 5), for a world that applies them (its maps_worldgen.json
/// says <c>BcTerrainKeys</c>; any other world has <see cref="None"/>, which reads the heightmap exactly as 0.11.1 did). Blend, Add and Mask reshape the pixel's value as BC10's <c>ApplyHeightmap</c> does;
/// <see cref="GameTerrain"/> is Heightmap Override All = false (the game's own biome heights are made over the heightmap's base height, which BetterLands' base height hook supplies); <see cref="LabelsReachHeights"/>
/// is the Mountain / Mistlands noise (Override All on), which needs the label of a point in the height call that follows, as BC10's postfix has it.
/// </summary>
internal readonly struct HeightmapKeys : IEquatable<HeightmapKeys>
{
    public static readonly HeightmapKeys None = new(1f, 0f, 0f, false, false);

    /// <summary><c>Heightmap Blend</c> (0..1).</summary>
    public readonly float Blend;
    /// <summary><c>Heightmap Add</c> (-1..1).</summary>
    public readonly float Add;
    /// <summary><c>Heightmap Mask</c> (0..1).</summary>
    public readonly float Mask;
    /// <summary><c>Heightmap Override All</c> = false.</summary>
    public readonly bool GameTerrain;
    /// <summary>Mountain or Mistlands Noise is on (Override All on): a label BetterLands gives a point reaches the height call there, and is chosen at the tile corners too.</summary>
    public readonly bool LabelsReachHeights;

    public HeightmapKeys(float blend, float add, float mask, bool gameTerrain, bool labelsReachHeights)
    {
        Blend = blend;
        Add = add;
        Mask = mask;
        GameTerrain = gameTerrain;
        LabelsReachHeights = labelsReachHeights && !gameTerrain;
    }

    /// <summary>The value is read as it always was: <c>h * Amount</c>.</summary>
    public bool PlainShape => Blend == 1f && Add == 0f && Mask == 0f;

    /// <summary>
    /// BC10's <c>ApplyHeightmap(x, y, 0)</c> for the pixel value <paramref name="h"/> (0..1): <c>blended = Lerp(0, h * Amount, Blend)</c>, then <c>Lerp(blended, blended * h, Mask) + h * Add</c>, with Unity's
    /// <c>Mathf.Lerp</c> (t clamped to 0..1). In units of 200 m over the base height's zero, as <c>h * Amount</c> is.
    /// </summary>
    public float Shape(float h, float amount)
    {
        float blended = 0f + (h * amount - 0f) * Clamp01(Blend);
        return blended + (blended * h - blended) * Clamp01(Mask) + h * Add;
    }

    private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

    public bool Equals(HeightmapKeys o) => Blend == o.Blend && Add == o.Add && Mask == o.Mask && GameTerrain == o.GameTerrain && LabelsReachHeights == o.LabelsReachHeights;
    public override bool Equals(object? obj) => obj is HeightmapKeys o && Equals(o);
    public override int GetHashCode() => Blend.GetHashCode() ^ (Add.GetHashCode() * 3) ^ (Mask.GetHashCode() * 5) ^ (GameTerrain ? 7 : 0) ^ (LabelsReachHeights ? 11 : 0);

    public override string ToString()
        => PlainShape && !GameTerrain && !LabelsReachHeights ? "plain" :
           $"Blend {Blend:0.###}, Add {Add:0.###}, Mask {Mask:0.###}{(GameTerrain ? ", game terrain over it (Override All off)" : "")}{(LabelsReachHeights ? ", biome noise" : "")}";
}

/// <summary>
/// Placement and decoding parameters of a heightmap.png / biomemap.png pair (the keys of heightmap.cfg).
/// Immutable; a new cfg produces a new value and therefore a new snapshot.
/// </summary>
internal readonly struct HeightmapParams : IEquatable<HeightmapParams>
{
    /// <summary>Vanilla's World Size and Edge Size, the defaults of a world that has no world.json (see <see cref="Defaults"/>).</summary>
    public const float DefaultWorldRadius = 10000f;
    public const float DefaultEdgeSize = 500f;

    /// <summary>"World Size": the radius from the world centre (the image covers the full square 2*(World Size + Edge Size)).</summary>
    public readonly float WorldRadius;
    public readonly float EdgeSize;
    /// <summary>"Heightmap Amount": scales the normalised pixel value (1 = neutral).</summary>
    public readonly float Amount;
    /// <summary>"Sea Level Adjustment": 0.5 = neutral (water surface at 30 m).</summary>
    public readonly float SeaLevelAdjustment;
    /// <summary>The Better Continents terrain keys of a world that applies them (<see cref="HeightmapKeys.None"/> otherwise).</summary>
    public readonly HeightmapKeys Keys;

    public HeightmapParams(float worldRadius, float edgeSize, float amount, float seaLevelAdjustment)
        : this(worldRadius, edgeSize, amount, seaLevelAdjustment, HeightmapKeys.None)
    {
    }

    public HeightmapParams(float worldRadius, float edgeSize, float amount, float seaLevelAdjustment, HeightmapKeys keys)
    {
        WorldRadius = worldRadius;
        EdgeSize = edgeSize;
        Amount = amount;
        SeaLevelAdjustment = seaLevelAdjustment;
        Keys = keys;
    }

    /// <summary>The same placement with other terrain keys.</summary>
    public HeightmapParams WithKeys(HeightmapKeys keys) => new(WorldRadius, EdgeSize, Amount, SeaLevelAdjustment, keys);

    /// <summary>
    /// What a heightmap.cfg that leaves a key out means. World Size and Edge Size default to the size the world was CREATED with (its world.json, through
    /// <c>WorldSize.Current</c>: 10000 / 500 for a vanilla-sized world and at the main menu), so the maps of a 32 km
    /// world need no heightmap.cfg to say so;
    /// Heightmap Amount 1 and Sea Level Adjustment 0.5 are neutral.
    /// </summary>
    public static HeightmapParams Defaults
    {
        get
        {
            WorldGeometry g = WorldSize.Current;
            return new(g.WorldRadius, g.EdgeSize, 1.0f, 0.5f);
        }
    }

    /// <summary>The neutral Heightmap Amount and Sea Level Adjustment with the World Size and Edge Size of <paramref name="size"/>.</summary>
    public static HeightmapParams ForGeometry(WorldGeometry size) => new(size.WorldRadius, size.EdgeSize, 1.0f, 0.5f);

    public bool Equals(HeightmapParams o)
        => WorldRadius == o.WorldRadius && EdgeSize == o.EdgeSize && Amount == o.Amount && SeaLevelAdjustment == o.SeaLevelAdjustment && Keys.Equals(o.Keys);
    public override bool Equals(object? obj) => obj is HeightmapParams o && Equals(o);
    public override int GetHashCode() => WorldRadius.GetHashCode() ^ (EdgeSize.GetHashCode() * 31) ^ (Amount.GetHashCode() * 17) ^ (SeaLevelAdjustment.GetHashCode() * 7) ^ (Keys.GetHashCode() * 13);

    /// <summary>Full side length of the square the image covers.</summary>
    public float Side => 2f * (WorldRadius + EdgeSize);

    public bool IsValid =>
        IsFinite(WorldRadius) && IsFinite(EdgeSize) && IsFinite(Amount) && IsFinite(SeaLevelAdjustment)
        && WorldRadius > 0f && EdgeSize >= 0f && Amount > 0f && Side > 1f;

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    /// <summary>
    /// Parses the keys World Size, Edge Size, Heightmap Amount (or Default Heightmap Amount) and Sea Level Adjustment from a cfg text
    /// (Better Continents style "Key = value" lines; '#', ';' and '[section]' lines are ignored). Returns true if at least one key was
    /// recognised. Unrecognised or invalid values keep the incoming <paramref name="parameters"/>. A cfg that has both amount keys uses
    /// <c>Heightmap Amount</c> whichever line comes first (audit G3: the later line used to win, so a Better Continents cfg that lists the
    /// "Default Heightmap Amount" after the explicit one changed the terrain); the game itself loads through <see cref="TryApply"/> with the Maps core's <c>MapCfg</c>.
    /// </summary>
    public static bool TryParse(string? text, ref HeightmapParams parameters, out string summary)
    {
        summary = "";
        if (string.IsNullOrEmpty(text)) return false;

        float? radius = null, edge = null, amount = null, defaultAmount = null, sla = null;
        foreach (string rawLine in text!.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string key = line.Substring(0, eq).Trim();
            string val = line.Substring(eq + 1).Trim();
            if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) continue;
            if (float.IsNaN(f) || float.IsInfinity(f)) continue;

            if (key.Equals("World Size", StringComparison.OrdinalIgnoreCase)) radius = f;
            else if (key.Equals("Edge Size", StringComparison.OrdinalIgnoreCase)) edge = f;
            else if (key.Equals("Heightmap Amount", StringComparison.OrdinalIgnoreCase)) amount = f;
            else if (key.Equals("Default Heightmap Amount", StringComparison.OrdinalIgnoreCase)) defaultAmount = f;
            else if (key.Equals("Sea Level Adjustment", StringComparison.OrdinalIgnoreCase)) sla = f;
        }
        return TryApply(radius, edge, amount ?? defaultAmount, sla, ref parameters, out summary);
    }

    /// <summary>
    /// The values a cfg gave (null = the key is absent or unreadable) laid over <paramref name="parameters"/>. False when no key was given, or (with <paramref name="summary"/> set) when the result is
    /// out of range; <paramref name="parameters"/> is then unchanged. The one place the validity test and the summary line live, for the text parser above and for the Maps core's <c>MapCfg</c> reader in <see cref="LandsLoader"/>.
    /// </summary>
    internal static bool TryApply(float? worldSize, float? edgeSize, float? amount, float? seaLevelAdjustment, ref HeightmapParams parameters, out string summary)
    {
        summary = "";
        if (worldSize == null && edgeSize == null && amount == null && seaLevelAdjustment == null) return false;
        float radius = worldSize ?? parameters.WorldRadius, edge = edgeSize ?? parameters.EdgeSize;
        float amt = amount ?? parameters.Amount, sla = seaLevelAdjustment ?? parameters.SeaLevelAdjustment;

        var candidate = new HeightmapParams(radius, edge, amt, sla, parameters.Keys);
        if (!candidate.IsValid)
        {
            summary = "values out of range (World Size > 0, Edge Size >= 0, Heightmap Amount > 0 required)";
            return false;
        }
        parameters = candidate;
        summary = $"World Size {radius:F0} m, Edge Size {edge:F0} m, Heightmap Amount {amt:F3}, Sea Level Adjustment {sla:F3}";
        return true;
    }
}

/// <summary>
/// Immutable decoded heightmap (16-bit precision, plus the optional fine heights of heightmap-fine.png) with a bilinear sampler. Created once on the main thread and published as part of
/// <see cref="LandsWorldState"/>; HeightmapBuilder worker threads only ever read it, so there is nothing to lock. The pixels live in a <see cref="HeightGrid"/> (Director Core/Maps), read through
/// <see cref="MapLoader"/>: flat up to 8192 px across, compressed tiles above (a 16251 px map is 528 MB flat and about 60 MB as tiles).
///
/// Convention (identical to the web studio's exporter, which inverts exactly this decode):
///   * the image covers the full square 2*(World Size + Edge Size), centred on the origin; top row = north (+Z), left column = west (-X)
///   * the first and last pixel centres sit on the square's edges (u = x/(W-1)), so exporter and game agree sample for sample
///   * metresAboveWater = (norm * Amount - 0.30) * 200 + (1 - 2 * SeaLevelAdjustment) * 200;   Y = 30 + metresAboveWater
///     (a world that applies Heightmap Blend / Add / Mask reads BC10's ApplyHeightmap(norm) in place of norm * Amount; see <see cref="HeightmapKeys"/>)
/// </summary>
internal sealed class HeightmapData
{
    public const float SeaLevelMeters = 30f;

    public readonly int Width;
    public readonly int Height;
    public readonly HeightmapParams Parameters;
    /// <summary>The pixels (and the fine heights, when the world has them).</summary>
    public readonly HeightGrid Grid;
    // A flat map without fine heights is sampled by the original inline arithmetic below (no call, no branch per corner); everything else goes through HeightGrid.SampleNorm, which gives the same numbers.
    private readonly ushort[]? values;
    private readonly float invSide;
    private readonly float seaShiftMeters;
    private readonly float amount;
    // Heightmap Blend / Add / Mask (a world that applies the Better Continents terrain keys and sets one of them); false: the value is norm * amount, to the bit as before.
    private readonly bool shaped;
    private readonly HeightmapKeys keys;
    // Better Continents' sea level shift in units of 200 m: Lerp(1, -1, Sea Level Adjustment).
    private readonly float seaUnits;

    public HeightmapData(int width, int height, ushort[] values, HeightmapParams parameters)
        : this(HeightmapPixels(width, height, values), parameters)
    {
    }

    public HeightmapData(HeightGrid grid, HeightmapParams parameters)
    {
        if (grid == null) throw new ArgumentNullException(nameof(grid));
        Grid = grid;
        Width = grid.Width;
        Height = grid.Height;
        Parameters = parameters;
        values = grid.HasFine ? null : grid.Coarse.FlatValues;
        invSide = 1f / parameters.Side;
        amount = parameters.Amount;
        seaShiftMeters = (1.0f - 2.0f * parameters.SeaLevelAdjustment) * 200f;
        keys = parameters.Keys;
        shaped = !keys.PlainShape;
        seaUnits = SeaUnits(parameters.SeaLevelAdjustment);
    }

    /// <summary>BC10's sea level shift (<c>SeaLevelAdjustment = Mathf.Lerp(1, -1, Sea Level Adjustment)</c>), in units of 200 m.</summary>
    internal static float SeaUnits(float seaLevelAdjustment)
    {
        float t = seaLevelAdjustment < 0f ? 0f : (seaLevelAdjustment > 1f ? 1f : seaLevelAdjustment);
        return 1f + (-1f - 1f) * t;
    }

    private static HeightGrid HeightmapPixels(int width, int height, ushort[] values)
    {
        if (width < 1 || height < 1 || values == null || values.Length < (long)width * height)
            throw new ArgumentException("heightmap pixel data does not match its size");
        return HeightGrid.FromArray(width, height, values);
    }

    /// <summary>True when heightmap-fine.png is in use.</summary>
    public bool HasFine => Grid.HasFine;

    /// <summary>True when the pixels are held as compressed tiles (a map more than 8192 px across).</summary>
    public bool Tiled => Grid.Coarse.Tiled;

    /// <summary>
    /// Compares two heightmaps sample by sample (the 16-bit values and the fine bytes). False when they cannot be compared (different size or placement); otherwise true with the
    /// bounding box of the pixels that differ (minX &gt; maxX when they are identical).
    /// </summary>
    internal static bool DiffBox(HeightmapData a, HeightmapData b, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue; maxX = maxY = -1;
        if (a.Width != b.Width || a.Height != b.Height || !a.Parameters.Equals(b.Parameters)) return false;
        if (ReferenceEquals(a.Grid, b.Grid) || (a.values != null && ReferenceEquals(a.values, b.values))) return true;
        return HeightGrid.DiffBox(a.Grid, b.Grid, out minX, out minY, out maxX, out maxY);
    }

    /// <summary>True when (wx, wz) lies inside the square the image covers.</summary>
    public bool Covers(float wx, float wz)
    {
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        return u >= 0f && u <= 1f && v >= 0f && v <= 1f;   // NaN fails every comparison, so NaN is "not covered"
    }

    /// <summary>Bilinear elevation in absolute world metres (sea level = 30) at (wx, wz); false outside the image.</summary>
    public bool TrySample(float wx, float wz, out float elevationMeters)
    {
        elevationMeters = 0f;
        if (!TrySampleNorm(wx, wz, out float norm)) return false;
        // Heightmap Blend / Add / Mask (BC10's ApplyHeightmap) in place of norm * amount: the same units, so the same sea level and metres
        if (shaped) elevationMeters = SeaLevelMeters + (keys.Shape(norm, amount) - 0.30f) * 200f + seaShiftMeters;
        else elevationMeters = SeaLevelMeters + (norm * amount - 0.30f) * 200f + seaShiftMeters;
        return true;
    }

    /// <summary>
    /// BC10's base height of the heightmap at (wx, wz) (<c>GetBaseHeightV3</c> up to the drop-off: <c>ApplyHeightmap - 0.15 + SeaLevelAdjustment</c>), in units of 200 m with the sea at 0.15, computed in BC10's
    /// order. False outside the image. Times 200 it is <see cref="TrySample"/>'s metres, up to the last float bit.
    /// </summary>
    public bool TrySampleBase(float wx, float wz, out float baseUnits)
    {
        baseUnits = 0f;
        if (!TrySampleNorm(wx, wz, out float norm)) return false;
        float b = shaped ? keys.Shape(norm, amount) : norm * amount;
        b -= 0.15f;
        b += seaUnits;
        baseUnits = b;
        return true;
    }

    /// <summary>
    /// BC10's <c>ApplyHeightmap(x, y, 0)</c> at (wx, wz): the heightmap's share of the base height, what the noise stack (noisestack.json) is laid over before <c>- 0.15 + SeaLevelAdjustment</c>
    /// (<see cref="TrySampleBase"/> without a stack). False outside the image.
    /// </summary>
    public bool TrySampleApplied(float wx, float wz, out float applied)
    {
        applied = 0f;
        if (!TrySampleNorm(wx, wz, out float norm)) return false;
        applied = shaped ? keys.Shape(norm, amount) : norm * amount;
        return true;
    }

    /// <summary>The pixel value (0..1, bilinear) at (wx, wz); false outside the image.</summary>
    public bool TrySampleNorm(float wx, float wz, out float norm)
    {
        norm = 0f;
        float u = wx * invSide + 0.5f;
        float v = 0.5f - wz * invSide;
        if (!(u >= 0f && u <= 1f && v >= 0f && v <= 1f)) return false;

        float px = u * (Width - 1);
        float py = v * (Height - 1);
        ushort[]? flat = values;
        if (flat != null)
        {
            int x0 = (int)px;
            int y0 = (int)py;
            if (x0 > Width - 1) x0 = Width - 1;
            if (y0 > Height - 1) y0 = Height - 1;
            int x1 = x0 + 1 < Width ? x0 + 1 : x0;
            int y1 = y0 + 1 < Height ? y0 + 1 : y0;
            float fx = px - x0;
            float fy = py - y0;

            int r0 = y0 * Width;
            int r1 = y1 * Width;
            float v00 = flat[r0 + x0];
            float v10 = flat[r0 + x1];
            float v01 = flat[r1 + x0];
            float v11 = flat[r1 + x1];

            float top = v00 + (v10 - v00) * fx;
            float bottom = v01 + (v11 - v01) * fx;
            norm = (top + (bottom - top) * fy) * (1f / 65535f);
        }
        else
        {
            norm = Grid.SampleNorm(px, py);           // tiles and/or fine heights (without fine heights the same arithmetic as above)
        }
        return true;
    }
}
