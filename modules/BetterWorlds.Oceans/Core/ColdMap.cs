// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplyColdmap, WorldGeneratorPatch.IsDeepnorthPrefix.
using System.Globalization;
using System.Threading;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// <c>coldmap.png</c>, the Deep North's twin of the heat map: where the game's Deep North is, in place of its own northern ring. A 16-bit grey picture (or any PNG, read by brightness) over the world's map
    /// square; <c>cold = Coldmap Scale x value</c> (the cfg key <c>Coldmap Scale</c>, 10 unless it says otherwise, 0 to 100, as Better Continents 10 has it). A point is Deep North where its cold is above 0: its
    /// weather at sea, snow where the ground is cultivated, the frozen rivers, and BetterOceans' pack ice and hypothermia. Immutable and thread-safe: <c>IsDeepnorth</c> is asked by worker threads.
    /// The calm Deep North sea (<c>DeepNorthWaveFade</c>) is NOT moved with it unless the world opts in (<see cref="CalmSea"/>; see the note in <c>WorldGenPolarPatch</c>).
    /// </summary>
    public sealed class ColdState
    {
        /// <summary>No cold map: the game's own Deep North (no patch is needed).</summary>
        public static readonly ColdState None = new ColdState(null);

        private readonly ColdMapData? data;

        public ColdState(ColdMapData? data)
        {
            this.data = data;
        }

        /// <summary>The world has a cold map and its scale is above 0 (a map with Coldmap Scale 0 leaves the game's Deep North alone, as in Better Continents).</summary>
        public bool Active => data != null && data.Active;

        /// <summary>The picture's size in pixels (0 without one).</summary>
        public int Size => data != null ? data.Grid.Width : 0;

        public float Scale => data != null ? data.Scale : 0f;

        /// <summary>The cold at a world position: <c>Scale x value</c> (bilinear between pixel centres on the (size - 1) grid, y = 0 at the south, as the heat map).</summary>
        public float Cold(float wx, float wz) => data != null ? data.ColdAt(wx, wz) : 0f;

        /// <summary><c>WorldGenerator.IsDeepnorth(x, z)</c> of a world with this cold map.</summary>
        public bool IsDeepnorth(float wx, float wz) => Cold(wx, wz) > 0f;
    }

    /// <summary>The published cold map of the loaded world, and how it is made (the heat map's twin, <see cref="HeatMap"/>).</summary>
    public static class ColdMap
    {
        public const float DefaultScale = ColdMapData.DefaultScale;

        /// <summary>The file name (the map registry's row).</summary>
        public const string FileName = MapFiles.Coldmap;

        private static ColdState current = ColdState.None;
        private static string summary = "";

        /// <summary>What the patches read: one immutable state, read once into a local.</summary>
        public static ColdState Current => Volatile.Read(ref current);

        /// <summary>One line for the log and the tab ("coldmap.png 4097 x 4097 ..., Coldmap Scale 10"); empty when the world has no cold map.</summary>
        public static string Summary => Volatile.Read(ref summary);

        public static void Publish(ColdState? state, string? text)
        {
            Volatile.Write(ref summary, text ?? "");
            Volatile.Write(ref current, state ?? ColdState.None);
        }

        /// <summary>
        /// Builds the state of a world from its map config, the square its maps cover and its coldmap.png (null for none). A picture that cannot be read is named in <paramref name="problem"/> and left out
        /// (the game's own Deep North then applies; a client of somebody else's server refuses the join instead, as for every map). Pure: bytes and text in, a state out.
        /// </summary>
        public static ColdState Build(MapCfg? cfg, MapSquare square, byte[]? pictureBytes, out string text, out string? problem)
        {
            problem = null;
            text = "";
            if (pictureBytes == null) return ColdState.None;

            float scale = ColdMapData.ScaleOf(cfg ?? MapCfg.Empty, out string? scaleProblem);
            problem = scaleProblem;

            MapDecodeFailure.Resolve(FileName);
            MapGrid16? grid = MapLoader.Grey16(pictureBytes, FileName, out string? readProblem);
            if (grid == null)
            {
                problem = readProblem ?? "coldmap.png could not be read";
                text = "coldmap.png UNREADABLE: the game's own Deep North applies";
                MapDecodeFailure.Report(FileName, problem, "The game's own Deep North applies.");
                return ColdState.None;
            }

            text = "coldmap.png " + grid.Describe() + ", Coldmap Scale " + scale.ToString("0.###", CultureInfo.InvariantCulture)
                   + (scale > 0f ? ": the Deep North is where the map is above 0" : ": scale 0, the game's own Deep North applies");
            return new ColdState(new ColdMapData(grid, scale, square));
        }
    }
}
