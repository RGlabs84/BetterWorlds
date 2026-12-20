using System;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Lands.Core;

internal enum WorldBrushMode { Raise, Lower, Level, Smooth }

/// <summary>
/// The maths of the world-level brushes (terrain and biome) as pure functions, so they are unit-tested outside the game.
/// Pixels are those of a corner-aligned raster over the heightmap square (see <see cref="TerrainDeltaLayer"/>): pixel (px, py) is at
/// X = (px / (W - 1) - 0.5) * Side, Z = (0.5 - py / (H - 1)) * Side.
/// </summary>
internal static class WorldBrushMath
{
    /// <summary>Level / Smooth pull rate: fraction of the remaining difference closed per second at weight 1, per metre-per-second of brush strength.</summary>
    public const float PullRatePerStrength = 0.15f;

    /// <summary>
    /// A stroke only touches the raster pixels whose centres are within its radius, and the bell weight is 0 at the radius. On a big world a pixel is wide (24.5 m on a
    /// 100 km world's terrain_delta.png, 33 m on its biomemap.png), so a brush smaller than about a pixel would often touch none, or only at a faint weight. The radius
    /// a stroke really uses is therefore at least this many pixels (the nearest pixel centre is at most 0.71 pixel from any point, which is 0.47 of this radius and a
    /// weight of 0.54).
    /// </summary>
    public const float MinRadiusInPixels = 1.5f;

    /// <summary>The radius a stroke uses: the brush radius, but never less than <see cref="MinRadiusInPixels"/> pixels of a raster that has <paramref name="pixelMeters"/> metres between pixel centres.</summary>
    public static float EffectiveRadius(float radius, float pixelMeters) => Math.Max(radius, MinRadiusInPixels * pixelMeters);

    /// <summary>Smooth bell: 1 at the centre, 0 at the radius, 0 beyond.</summary>
    public static float Falloff(float dist, float radius)
    {
        if (!(radius > 0f) || !(dist < radius)) return 0f;
        return 0.5f * (1f + (float)Math.Cos(dist / radius * Math.PI));
    }

    /// <summary>
    /// The inclusive pixel range [x0..x1] x [y0..y1] whose centres can lie within <paramref name="radius"/> of (cx, cz), clamped to the image.
    /// Empty (x1 &lt; x0 or y1 &lt; y0) when the circle does not touch the image.
    /// </summary>
    public static void PixelWindow(HeightmapParams p, int width, int height, float cx, float cz, float radius,
                                   out int x0, out int y0, out int x1, out int y1)
    {
        float side = p.Side;
        float pxMin = ((cx - radius) / side + 0.5f) * (width - 1);
        float pxMax = ((cx + radius) / side + 0.5f) * (width - 1);
        float pyMin = (0.5f - (cz + radius) / side) * (height - 1);     // north (larger Z) is the smaller row
        float pyMax = (0.5f - (cz - radius) / side) * (height - 1);
        x0 = (int)Math.Max(0.0, Math.Floor(pxMin));
        y0 = (int)Math.Max(0.0, Math.Floor(pyMin));
        x1 = (int)Math.Min(width - 1, Math.Ceiling(pxMax));
        y1 = (int)Math.Min(height - 1, Math.Ceiling(pyMax));
        if (float.IsNaN(pxMin) || float.IsNaN(pyMin) || pxMax < 0 || pyMax < 0 || pxMin > width - 1 || pyMin > height - 1)
        {
            x0 = y0 = 0; x1 = y1 = -1;
        }
    }

    /// <summary>
    /// How much the FINAL height at a pixel changes in one brush step of <paramref name="dt"/> seconds.
    /// Raise / Lower: strength (m/s) x weight x dt. Level: closes the fraction weight x rate x dt of the gap to <paramref name="levelTarget"/>.
    /// Smooth: closes that fraction of the gap to <paramref name="neighbourAverage"/>.
    /// </summary>
    public static float Change(WorldBrushMode mode, float currentFinal, float neighbourAverage, float levelTarget, float weight, float strengthMetersPerSecond, float dt)
    {
        switch (mode)
        {
            case WorldBrushMode.Raise: return strengthMetersPerSecond * dt * weight;
            case WorldBrushMode.Lower: return -strengthMetersPerSecond * dt * weight;
            case WorldBrushMode.Level:
            {
                float k = Clamp01(weight * PullRatePerStrength * strengthMetersPerSecond * dt);
                return (levelTarget - currentFinal) * k;
            }
            case WorldBrushMode.Smooth:
            {
                float k = Clamp01(weight * PullRatePerStrength * strengthMetersPerSecond * dt);
                return (neighbourAverage - currentFinal) * k;
            }
            default: return 0f;
        }
    }

    /// <summary>The world rectangle a stamp at (cx, cz) with <paramref name="radius"/> can change: the circle plus one pixel of bilinear margin.</summary>
    public static WorldRect Footprint(HeightmapParams p, int width, float cx, float cz, float radius)
        => WorldRect.FromCenterRadius(cx, cz, radius).Expand(TerrainDeltaLayer.PixelMeters(p, width));

    /// <summary>Receives the change in FINAL metres for one pixel of a stroke.</summary>
    public delegate void PixelChange(int px, int py, float changeMetres);

    /// <summary>
    /// One brush step on a raster: for every pixel centre within <paramref name="radius"/> of (cx, cz) computes <see cref="Change"/> and hands it to
    /// <paramref name="apply"/>. <paramref name="sampleFinal"/> returns the CURRENT final ground height at a world position (used by Level and
    /// Smooth only; Raise / Lower never call it). Returns the world rectangle that was touched, or null if nothing changed.
    /// </summary>
    public static WorldRect? Stroke(HeightmapParams p, int width, int height, float cx, float cz, float radius,
                                    WorldBrushMode mode, float strengthMetersPerSecond, float levelTarget, float dt,
                                    Func<float, float, float> sampleFinal, PixelChange apply)
    {
        if (!(radius > 0f) || !(dt > 0f) || float.IsNaN(cx) || float.IsNaN(cz)) return null;
        PixelWindow(p, width, height, cx, cz, radius, out int x0, out int y0, out int x1, out int y1);
        if (x1 < x0 || y1 < y0) return null;

        int nx = x1 - x0 + 1, ny = y1 - y0 + 1;
        float[]? grid = null;
        if (mode == WorldBrushMode.Smooth)
        {
            // current heights over the window plus a one pixel border, sampled once
            int gw = nx + 2, gh = ny + 2;
            grid = new float[gw * gh];
            for (int gy = 0; gy < gh; gy++)
                for (int gx = 0; gx < gw; gx++)
                {
                    TerrainDeltaLayer.PixelToWorld(p, width, height, x0 - 1 + gx, y0 - 1 + gy, out float sx, out float sz);
                    grid[gy * gw + gx] = sampleFinal(sx, sz);
                }
        }

        float r2 = radius * radius;
        bool any = false;
        for (int py = y0; py <= y1; py++)
        {
            for (int px = x0; px <= x1; px++)
            {
                TerrainDeltaLayer.PixelToWorld(p, width, height, px, py, out float wx, out float wz);
                float dx = wx - cx, dz = wz - cz;
                float d2 = dx * dx + dz * dz;
                if (d2 >= r2) continue;
                float w = Falloff((float)Math.Sqrt(d2), radius);
                if (w <= 0f) continue;

                float current = 0f, avg = 0f;
                if (mode == WorldBrushMode.Level) current = sampleFinal(wx, wz);
                else if (mode == WorldBrushMode.Smooth)
                {
                    int gw = nx + 2, gh = ny + 2;
                    int gx = px - x0 + 1, gy = py - y0 + 1;
                    current = grid![gy * gw + gx];
                    avg = NeighbourAverage(grid, gw, gh, gx, gy);
                }
                float change = Change(mode, current, avg, levelTarget, w, strengthMetersPerSecond, dt);
                if (Math.Abs(change) < 1e-4f) continue;
                apply(px, py, change);
                any = true;
            }
        }
        return any ? Footprint(p, width, cx, cz, radius) : (WorldRect?)null;
    }

    /// <summary>Average of the up-to-eight neighbours of cell (x, z) in a row-major grid of <paramref name="stride"/> x <paramref name="rows"/> values.</summary>
    public static float NeighbourAverage(float[] grid, int stride, int rows, int x, int z)
    {
        float sum = 0f;
        int n = 0;
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0) continue;
                int nx = x + dx, nz = z + dz;
                if (nx < 0 || nz < 0 || nx >= stride || nz >= rows) continue;
                sum += grid[nz * stride + nx];
                n++;
            }
        }
        return n == 0 ? grid[z * stride + x] : sum / n;
    }

    private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
}
