// Derived from Better Continents 10 (LGPL-2.1): WorldExportMath (WorldExport.cs), HashColour and the fine heights' writer rule.

using System;
using System.Globalization;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// The arithmetic of a world export, free of the game so the offline harness can check it. Every formula is BetterWorlds' own reading of a map run backwards: what a pixel must hold so that a world
/// made from the export rebuilds the value that was sampled. The pixel grid is <see cref="MapSquare"/>'s (BC10's <c>ImageMapFloat</c> grid): pixel i of an n px map at <c>(i / (n - 1) - 0.5) * TotalSize</c>,
/// file row 0 the north. Single precision as BC10 computes it, so the two exporters give the same pixels for the same heights.
/// </summary>
public static class WorldExportMath
{
    /// <summary>Metres per unit of base height: <c>WorldGenerator.GetHeightMultiplier()</c> = 200.</summary>
    public const float HeightScale = 200f;
    /// <summary>What the V3 base height subtracts: <c>finalHeight = v * amount - 0.15 + seaLevelAdjustment</c>.</summary>
    public const float BaseOffset = 0.15f;
    /// <summary>The water plane (<c>ZoneSystem.m_waterLevel</c>): 30 m.</summary>
    public const float WaterLevel = 30f;
    /// <summary>The forest factor's sparsest (normalised 0) and densest (normalised 1) values.</summary>
    public const float ForestSparse = ForestState.VanillaMax, ForestDense = ForestState.VanillaMin;
    /// <summary>What the heat map's ocean gradient subtracts (<c>gradient = scale * value - 0.00001</c>), so zero heat reads as (barely) cold water.</summary>
    public const float HeatBias = 0.00001f;
    /// <summary>Where fine=auto starts: a grey step of more than 1.5 cm (Heightmap Amount above about 4.92).</summary>
    public const double FineAutoStepMetres = 0.015;

    // ---- the grid -------------------------------------------------------------------------------------------------------------------

    /// <summary>World coordinate of pixel <paramref name="index"/> on one axis (counted from the west, or from the SOUTH): <c>(index / (size - 1) - 0.5) * totalSize</c>.</summary>
    public static float PixelToWorld(int index, int size, float totalSize) => size <= 1 ? 0f : ((float)index / (size - 1) - 0.5f) * totalSize;

    /// <summary>File row of a map row and back: <c>size - 1 - row</c> (file row 0 is the north edge, map row 0 the south edge).</summary>
    public static int FlipRow(int row, int size) => size - 1 - row;

    /// <summary>World z of file row <paramref name="fileRow"/> (row 0 = north).</summary>
    public static float FileRowToWorldZ(int fileRow, int size, float totalSize) => PixelToWorld(FlipRow(fileRow, size), size, totalSize);

    /// <summary>Nearest pixel to a world coordinate: <c>round((w / totalSize + 0.5) * (size - 1))</c>, half to even as Unity's RoundToInt, clamped to 0..size - 1.</summary>
    public static int WorldToPixel(float world, int size, float totalSize)
    {
        if (size <= 1 || !(totalSize > 0f) || float.IsNaN(world)) return 0;
        double p = Math.Round((double)((world / totalSize + 0.5f) * (size - 1)));
        return p < 0 ? 0 : p > size - 1 ? size - 1 : (int)p;
    }

    /// <summary>Whether a world coordinate lies on the map square: |w| &lt;= totalSize / 2.</summary>
    public static bool OnMap(float world, float totalSize) => Math.Abs(world) <= totalSize * 0.5f;

    /// <summary>The terrain zone a coordinate lies in: <c>floor((w + 32) / 64)</c> (zones are 64 m, centred on multiples of 64).</summary>
    public static int ZoneIndex(float world) => MapMath.FloorToInt((world + 32f) / 64f);

    // ---- heights --------------------------------------------------------------------------------------------------------------------

    /// <summary>The Sea Level Adjustment's shift, in units of 200 m: <c>Lerp(1, -1, seaLevel)</c>; 0.5 gives 0.</summary>
    public static float SeaLevelAdjustment(float seaLevel) => MapMath.Lerp(1f, -1f, seaLevel);

    /// <summary>Heightmap value for a height in metres, unclamped: <c>(metres / 200 + 0.15 - Lerp(1, -1, seaLevel)) / amount</c>.</summary>
    public static float MetresToValue(float metres, float amount, float seaLevel) => (metres / HeightScale + BaseOffset - SeaLevelAdjustment(seaLevel)) / amount;

    /// <summary>The height in metres a world reads from value v: <c>(v * amount - 0.15 + Lerp(1, -1, seaLevel)) * 200</c> (BetterLands' <c>HeightmapData.TrySample</c>).</summary>
    public static float ValueToMetres(float value, float amount, float seaLevel) => (value * amount - BaseOffset + SeaLevelAdjustment(seaLevel)) * HeightScale;

    /// <summary>The value of the water plane (30 m): 0.30 at amount 1 and sea level 0.5.</summary>
    public static float WaterlineValue(float amount, float seaLevel) => MetresToValue(WaterLevel, amount, seaLevel);

    /// <summary>The value of a height already in base units (metres / 200, the sea at 0.15), as the export encodes it: <c>(h + 0.15 - sla) / amount</c>.</summary>
    public static float BaseToValue(float finalHeight, float seaLevelAdjustment, float amount) => (finalHeight + BaseOffset - seaLevelAdjustment) / amount;

    /// <summary>16-bit pixel for value v: <c>round(clamp01(v) * 65535)</c>. <paramref name="clip"/> is -1 below 0 (and for NaN), +1 above 1, else 0.</summary>
    public static ushort ValueToUShort(float value, out int clip)
    {
        if (!(value >= 0f))
        {
            clip = -1;
            return 0;
        }
        if (value > 1f)
        {
            clip = 1;
            return ushort.MaxValue;
        }
        clip = 0;
        return (ushort)(value * 65535f + 0.5f);
    }

    /// <summary>The value a 16-bit pixel decodes to: p / 65535.</summary>
    public static float UShortToValue(ushort pixel) => pixel / 65535f;

    /// <summary>8-bit channel for value v: <c>round(clamp01(v) * 255)</c> (the ground mask is 8 bits a channel in the game: nothing is lost).</summary>
    public static byte ValueToByte(float value) => !(value > 0f) ? (byte)0 : value >= 1f ? (byte)255 : (byte)(value * 255f + 0.5f);

    /// <summary><c>clamp01((v - l) / (h - l))</c>.</summary>
    public static float LerpStep(float l, float h, float v) => MapMath.Clamp01((v - l) / (h - l));

    /// <summary>
    /// Better Continents' edge drop-off in base units (<c>WorldGeometry.DropOff</c>): past <paramref name="worldRadius"/> towards -0.2 at <paramref name="totalRadius"/>, and to -2 over the last 10 m.
    /// </summary>
    public static float ApplyEdgeDropoff(float finalHeight, float distance, float worldRadius, float totalRadius)
    {
        if (distance <= worldRadius) return finalHeight;
        finalHeight = MapMath.Lerp(finalHeight, -0.2f, LerpStep(worldRadius, totalRadius, distance));
        float edge = totalRadius - 10f;
        if (distance > edge) finalHeight = MapMath.Lerp(finalHeight, -2f, LerpStep(edge, totalRadius, distance));
        return finalHeight;
    }

    /// <summary>
    /// The inverse of <see cref="ApplyEdgeDropoff"/>: the height that comes out as <paramref name="finalHeight"/> after the drop-off. False at or past <paramref name="totalRadius"/>, where the drop-off reaches -2
    /// whatever the input (<paramref name="before"/> is then the height as it is).
    /// </summary>
    public static bool TryUndoEdgeDropoff(float finalHeight, float distance, float worldRadius, float totalRadius, out float before)
    {
        before = finalHeight;
        if (distance <= worldRadius) return true;
        float h = finalHeight;
        float edge = totalRadius - 10f;
        if (distance > edge)
        {
            float t2 = LerpStep(edge, totalRadius, distance);
            if (!(t2 < 1f)) return false;
            h = (h + 2f * t2) / (1f - t2);
        }
        float t = LerpStep(worldRadius, totalRadius, distance);
        if (!(t < 1f)) return false;
        before = (h + 0.2f * t) / (1f - t);
        return true;
    }

    // ---- fine heights (heightmap-fine.png, format 1) ---------------------------------------------------------------------------------

    /// <summary>Metres in one grey step of heightmap.png: <c>200 * amount / 65535</c>.</summary>
    public static double GreyStepMetres(float amount) => FineHeights.Step(amount);

    /// <summary>The bits fine=auto gives at this Heightmap Amount: 4 where a grey step is above 1.5 cm, else 0 (no fine file).</summary>
    public static int AutoFineBits(float amount) => GreyStepMetres(amount) > FineAutoStepMetres ? 4 : 0;

    /// <summary>Where a height lies on the grey scale, in grey steps (double): <c>clamp01((h + 0.15 - sla) / amount) * 65535</c>.</summary>
    public static double FineX(float finalHeight, float seaLevelAdjustment, float amount)
    {
        double v = ((double)finalHeight + BaseOffset - seaLevelAdjustment) / amount;
        return !(v > 0.0) ? 0.0 : v >= 1.0 ? 65535.0 : v * 65535.0;
    }

    /// <summary>
    /// The fine byte for height x next to the grey value c written for it: (x - c) in 1/256 of a step, rounded (half to even) to a multiple of 2^(8 - bits), kept within -128 .. 128 - 2^(8 - bits),
    /// stored as a signed byte (255 is -1). 0 for no bits.
    /// </summary>
    public static sbyte FineOffset(double x, int c, int bits)
    {
        if (bits < 1 || bits > 8) return 0;
        int q = 1 << (8 - bits);
        double f = Math.Round((x - c) * (256.0 / q)) * q;
        return (sbyte)Math.Max(-128.0, Math.Min(128.0 - q, f));
    }

    /// <summary>The true height x in 1/256 of a grey step, rounded: what the steep-ground rule compares between neighbours.</summary>
    public static int FineUnits(double x) => (int)Math.Round(x * 256.0);

    /// <summary>The fine file's record: <c>Fine Format = 1; Fine Bits = N; Heightmap CRC-32 = XXXXXXXX</c> (BetterWorlds' <see cref="FineHeights.RecordText"/>, BC10's own).</summary>
    public static string FineRecordText(int bits, uint heightmapCrc) => FineHeights.RecordText(bits, heightmapCrc);

    // ---- the heightmap's record (a tEXt chunk BC10 writes, and the importer reads) ----------------------------------------------------

    /// <summary>The keyword of the heightmap's text chunk.</summary>
    public const string RecordKeyword = FineHeights.RecordKeyword;

    /// <summary>The settings the heightmap is encoded for, as BC10 writes them: <c>Heightmap Amount = &lt;R&gt;; Sea Level Adjustment = &lt;R&gt;</c>.</summary>
    public static string HeightmapRecordText(float amount, float seaLevel)
        => string.Format(CultureInfo.InvariantCulture, "Heightmap Amount = {0:R}; Sea Level Adjustment = {1:R}", amount, seaLevel);

    /// <summary>The Heightmap Amount and Sea Level Adjustment of a record's text, or false when it is not one (BC10's <c>HeightmapRecord.From</c>).</summary>
    public static bool TryReadHeightmapRecord(string? text, out float amount, out float seaLevel)
    {
        amount = seaLevel = 0f;
        bool haveAmount = false, haveSea = false;
        foreach (string part in (text ?? "").Split(';'))
        {
            string[] kv = part.Split('=');
            if (kv.Length != 2 || !float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) continue;
            if (kv[0].Trim() == "Heightmap Amount") { amount = value; haveAmount = true; }
            else if (kv[0].Trim() == "Sea Level Adjustment") { seaLevel = value; haveSea = true; }
        }
        return haveAmount && haveSea;
    }

    // ---- forest ---------------------------------------------------------------------------------------------------------------------

    /// <summary>The forest factor normalised: <c>InverseLerp(1.850145, 0.145071, factor)</c>, 0 bare, 1 densest (clamped).</summary>
    public static float ForestNormalized(float forestFactor) => MapMath.InverseLerp(ForestSparse, ForestDense, forestFactor);

    /// <summary>Forestmap value for Multiply 0 / Add 1 (forest = the game's own + map): <c>n(target) - n(game)</c>, unclamped (below 0: less forest than the game makes, which this encoding cannot store).</summary>
    public static float ForestMapAdditive(float targetForest, float gameForest) => ForestNormalized(targetForest) - ForestNormalized(gameForest);

    /// <summary>Forestmap value for Multiply 1 / Add 1 (c = map * (n + 1)): <c>n(target) / (n(game) + 1)</c>, always 0..1.</summary>
    public static float ForestMapExact(float targetForest, float gameForest) => ForestNormalized(targetForest) / (ForestNormalized(gameForest) + 1f);

    // ---- heat and cold --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The heat value of a point for heat scale s: where the world is Ashlands, <c>(gradient + 0.00001) / s</c> (the exact inverse of the heat map's gradient, so a heat map round-trips), at least one
    /// 16-bit step so the point stays Ashlands; elsewhere 0 (not Ashlands). Unclamped above (the caller counts the clip).
    /// </summary>
    public static float HeatToValue(bool ashlands, float gradient, float heatScale)
    {
        if (!ashlands || !(heatScale > 0f)) return 0f;
        float v = (gradient + HeatBias) / heatScale;
        const float OneStep = 1f / 65535f;
        return v >= OneStep ? v : OneStep;
    }

    /// <summary>The ocean gradient a world reads back from heat value v: <c>s * v - 0.00001</c>.</summary>
    public static float ValueToHeat(float value, float heatScale) => heatScale * value - HeatBias;

    // ---- colours --------------------------------------------------------------------------------------------------------------------

    /// <summary>FNV-1a over the key (and a salt), each channel kept in 48..255 so nothing comes out near black. Packed 0xRRGGBB.</summary>
    public static int HashColour(string key, int salt)
    {
        uint h = 2166136261;
        foreach (char ch in salt == 0 ? key : key + "#" + salt.ToString(CultureInfo.InvariantCulture))
        {
            h ^= ch;
            h *= 16777619;
        }
        int r = (int)(48 + h % 208), g = (int)(48 + (h >> 8) % 208), b = (int)(48 + (h >> 16) % 208);
        return (r << 16) | (g << 8) | b;
    }

    /// <summary>Squared RGB distance of two packed colours.</summary>
    public static int ColourDistanceSq(int a, int b)
    {
        int dr = ((a >> 16) & 255) - ((b >> 16) & 255), dg = ((a >> 8) & 255) - ((b >> 8) & 255), db = (a & 255) - (b & 255);
        return dr * dr + dg * dg + db * db;
    }

    /// <summary>A length in metres the way the notes say it: 1.25 m, 24.7 cm, 1.5 cm, 0.97 mm.</summary>
    public static string LengthText(double metres) => FineHeights.Length(metres);
}
