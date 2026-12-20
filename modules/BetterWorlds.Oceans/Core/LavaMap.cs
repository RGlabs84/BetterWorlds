// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplyPaintMap (its lava map).
using System.Threading;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// The published lava map of the loaded world (<c>lavamap.png</c>, <see cref="LavaMapData"/>): where the Ashlands ground is lava, in place of the game's own lava pattern. Only for worlds created by 0.11.2
    /// or later (<see cref="MapsWorldFlags.LavaMap"/>): an older world keeps the lava it was generated with, whatever file lies in its folder. Immutable once published; read by worker threads.
    /// </summary>
    public static class LavaMap
    {
        public const string FileName = MapFiles.Lavamap;

        private static LavaMapData? current;
        private static string summary = "";

        /// <summary>What the patch reads (null: the game's own lava).</summary>
        public static LavaMapData? Current => Volatile.Read(ref current);

        /// <summary>One line for the log and the tab; empty when the world has no lava map.</summary>
        public static string Summary => Volatile.Read(ref summary);

        public static void Publish(LavaMapData? data, string? text)
        {
            Volatile.Write(ref summary, text ?? "");
            Volatile.Write(ref current, data);
        }

        /// <summary>
        /// Builds the lava map of a world from the square its maps cover and its lavamap.png (null for none). <paramref name="allowed"/> is the world's <see cref="MapsWorldFlags.LavaMap"/>: a world made before
        /// 0.11.2 does not take it (said in <paramref name="text"/>). A picture that cannot be read is named in <paramref name="problem"/> and left out. Pure: bytes in, a map out.
        /// </summary>
        public static LavaMapData? Build(MapSquare square, byte[]? pictureBytes, bool allowed, out string text, out string? problem)
        {
            problem = null;
            text = "";
            if (pictureBytes == null) return null;
            if (!allowed)
            {
                text = "lavamap.png NOT USED: this world was made before BetterWorlds 0.11.2 and keeps the lava it was generated with";
                return null;
            }
            LavaMapData? data = LavaMapData.Load(pictureBytes, square, out string? readProblem);
            if (data == null)
            {
                problem = readProblem ?? "lavamap.png could not be read";
                text = "lavamap.png UNREADABLE: the game's own lava applies";
                return null;
            }
            text = "lavamap.png " + data.Grid.Describe() + ": the Ashlands ground is lava where the map is white (black is no lava)"
                   + (data.HasAlpha ? "; transparent pixels leave the game's own lava" : "");
            return data;
        }
    }
}
