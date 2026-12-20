// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplyHeatmap, WorldGeneratorPatch.IsAshlandsPrefix and GetAshlandsOceanGradientPrefix, ImageMapFloat.GetValue.
using System;
using System.Globalization;
using System.Threading;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// <c>heatmap.png</c> (MAPS-DESIGN 3.6): where the game's Ashlands are, in place of its own burning sea. A 16-bit grey picture over the world's map square; <c>heat = Heatmap Scale x value</c> (the cfg key
    /// <c>Heatmap Scale</c>, 10 unless it says otherwise, as Better Continents has it). A point is Ashlands where its heat is above 0, and the sea's heat gradient (what heats a swimmer, burns a ship and tints the
    /// water) is the heat less a hair, so zero heat reads as cold water. Immutable and thread-safe: <c>IsAshlands</c> is asked by the biome grid's worker threads.
    /// </summary>
    public sealed class HeatState
    {
        /// <summary>Better Continents subtracts this so that zero heat comes out (barely) cold: ships take damage at a gradient of exactly 0.</summary>
        public const float GradientHair = 0.00001f;

        /// <summary>No heat map: the game's own Ashlands (no patch is needed).</summary>
        public static readonly HeatState None = new HeatState(null, default(MapSquare), 0f);

        private readonly MapGrid16? grid;
        private readonly MapSquare square;
        public readonly float Scale;

        public HeatState(MapGrid16? grid, MapSquare square, float scale)
        {
            this.grid = grid;
            this.square = square;
            Scale = scale;
        }

        /// <summary>The world has a heat map and its scale is above 0 (a map with Heatmap Scale 0 leaves the game's Ashlands alone, as in Better Continents).</summary>
        public bool Active => grid != null && Scale > 0f;

        /// <summary>The picture's size in pixels (0 without one).</summary>
        public int Size => grid != null ? grid.Width : 0;

        /// <summary>The heat at a world position: <c>Scale x value</c>, the value read like Better Continents reads a float map (bilinear between pixel centres on the (size - 1) grid, y = 0 at the south).</summary>
        public float Heat(float wx, float wz)
        {
            if (grid == null) return 0f;
            return Scale * Sample(square.Normalize(wx), square.Normalize(wz));
        }

        /// <summary>The value 0 to 1 at map coordinates x, y from 0 to 1 (y = 0 at the south edge).</summary>
        public float Sample(float x, float y)
        {
            MapGrid16 g = grid!;
            int w = g.Width, h = g.Height;
            float xa = x * (w - 1);
            float ya = y * (h - 1);
            int xi = MapMath.FloorToInt(xa);
            int yi = MapMath.FloorToInt(ya);
            float xd = xa - xi;
            float yd = ya - yi;
            int x0 = Clamp(xi, 0, w - 1), x1 = Clamp(xi + 1, 0, w - 1);
            int y0 = Clamp(yi, 0, h - 1), y1 = Clamp(yi + 1, 0, h - 1);
            // map row y is file row (h - 1 - y)
            g.Quad(x0, x1, h - 1 - y0, h - 1 - y1, out ushort v00, out ushort v10, out ushort v01, out ushort v11);
            return MapMath.Lerp(MapMath.Lerp(v00 / 65535f, v10 / 65535f, xd), MapMath.Lerp(v01 / 65535f, v11 / 65535f, xd), yd);
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

        /// <summary><c>WorldGenerator.IsAshlands(x, z)</c> of a world with this heat map.</summary>
        public bool IsAshlands(float wx, float wz) => Heat(wx, wz) > 0f;

        /// <summary><c>WorldGenerator.GetAshlandsOceanGradient(x, z)</c> of a world with this heat map.</summary>
        public float OceanGradient(float wx, float wz) => Heat(wx, wz) - GradientHair;
    }

    /// <summary>The published heat map of the loaded world, and how it is made.</summary>
    public static class HeatMap
    {
        /// <summary>The cfg key's default (Better Continents' <c>HeatMapScale = 10f</c>).</summary>
        public const float DefaultScale = 10f;

        /// <summary>The file name (the map registry's row).</summary>
        public const string FileName = MapFiles.Heatmap;

        private static HeatState current = HeatState.None;
        private static string summary = "";

        /// <summary>What the patches read: one immutable state, read once into a local.</summary>
        public static HeatState Current => Volatile.Read(ref current);

        /// <summary>One line for the log and the tab ("heatmap.png 8001 x 8001 ..., scale 10"); empty when the world has no heat map.</summary>
        public static string Summary => Volatile.Read(ref summary);

        public static void Publish(HeatState? state, string? text)
        {
            Volatile.Write(ref summary, text ?? "");
            Volatile.Write(ref current, state ?? HeatState.None);
        }

        /// <summary>
        /// Builds the state of a world from its map config, the square its maps cover and its heatmap.png (null for none). A picture that cannot be read is named in <paramref name="problem"/> and left out
        /// (the game's own Ashlands then apply). Pure: bytes and text in, a state out.
        /// </summary>
        public static HeatState Build(MapCfg? cfg, MapSquare square, byte[]? pictureBytes, out string text, out string? problem)
        {
            problem = null;
            text = "";
            if (pictureBytes == null) return HeatState.None;

            float scale = DefaultScale;
            if (cfg != null && cfg.Has(MapCfg.HeatmapScale))
            {
                if (cfg.TryFloat(MapCfg.HeatmapScale, out float v) && v >= 0f && v <= 1000000f) scale = v;
                else problem = "Heatmap Scale must be a number from 0 up; " + scale.ToString("0.###", CultureInfo.InvariantCulture) + " is used.";
            }

            MapDecodeFailure.Resolve(FileName);
            MapGrid16? grid = MapLoader.Grey16(pictureBytes, FileName, out string? readProblem);
            if (grid == null)
            {
                problem = readProblem ?? "heatmap.png could not be read";
                text = "heatmap.png UNREADABLE: the game's own Ashlands apply";
                // a client refuses the join (its Ashlands would differ from the server's); a host logs an error and shows it in the map status
                MapDecodeFailure.Report(FileName, problem, "The game's own Ashlands apply.");
                return HeatState.None;
            }

            text = "heatmap.png " + grid.Describe() + ", Heatmap Scale " + scale.ToString("0.###", CultureInfo.InvariantCulture)
                   + (scale > 0f ? ": the Ashlands are where the map is above 0" : ": scale 0, the game's own Ashlands apply");
            return new HeatState(grid, square, scale);
        }
    }
}
