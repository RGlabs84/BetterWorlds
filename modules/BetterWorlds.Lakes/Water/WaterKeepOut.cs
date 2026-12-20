using System;
using BetterWorlds.Director.Core;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Lakes.Rivers;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// Keeps the game's random locations out of the water BetterLakes makes (final test P1: a WoodHouse stood under a lake and another in its edge water). Two sources for the Director's
    /// <see cref="LocationKeepOut"/>, "lakes" and "rivers" (the summary counts them apart), both asked on the main thread by the location generator for a candidate that has already passed the game's
    /// own tests. A candidate that is kept out is simply not used: the generator tries another point, so the count of locations is kept.
    /// <para>
    /// LAKES. The exact flooded shape (<see cref="LakeShape"/>: the generator's heights over the lake's box, flooded from its point at its level) is made on first need for the lakes near a candidate, by
    /// <see cref="ShapeService.GetBlocking"/> (the same call that lets a zone be generated with its beds cleared); a lake nowhere near any candidate costs nothing. A footprint of the location's radius plus 4 m that
    /// has any cell of the water's mask in it is kept out. Where no shape could be made (no ground function, a failed job) the conservative rule applies: the footprint's centre and 12 points on each of the rings
    /// at half the reach and at the reach (radius plus 4 m), and a point inside the lake's search area (its box) whose ground is under the water level + 0.3 m counts as water. A lake whose shape says its point is
    /// dry has no water and keeps nothing out. In the disc fallback mode the water is the lake's nominal disc.
    /// </para>
    /// <para>
    /// RIVERS AND STREAMS. A footprint of the location's radius plus 3 m whose centre is closer to a carved segment's centre line than that segment's half width (<see cref="RiverSet.TouchesChannel"/>).
    /// </para>
    /// </summary>
    internal static class WaterKeepOut
    {
        private static readonly RuntimeWorld World = new RuntimeWorld();
        public static readonly LakeKeepOutSource Lakes = new LakeKeepOutSource(World);
        public static readonly RiverKeepOutSource Rivers = new RiverKeepOutSource(World);
        private static bool lakesOn, riversOn;

        /// <summary>Main thread: registers each source while the world has something for it, unregisters it when not. Called wherever the clearing is rebuilt (the lakes, the rivers or the settings changed).</summary>
        public static void Sync()
        {
            LakeConfig cfg = LakeRuntime.Config;
            bool wantLakes = false;
            if (WaterRuntime.Active && cfg.ElevatedLakesEnabled && !WaterRuntime.TarnPresent)
                foreach (WaterLakeRt rt in WaterRuntime.Lakes)
                    if (!rt.IsSea) { wantLakes = true; break; }
            bool wantRivers = WaterRuntime.Active && !RiverSet.Current.IsEmpty;
            if (wantLakes && !lakesOn) { LocationKeepOut.Register(Lakes); lakesOn = true; }
            else if (!wantLakes && lakesOn) { LocationKeepOut.Unregister(Lakes); lakesOn = false; }
            if (wantRivers && !riversOn) { LocationKeepOut.Register(Rivers); riversOn = true; }
            else if (!wantRivers && riversOn) { LocationKeepOut.Unregister(Rivers); riversOn = false; }
        }

        public static void Reset()
        {
            if (lakesOn) { LocationKeepOut.Unregister(Lakes); lakesOn = false; }
            if (riversOn) { LocationKeepOut.Unregister(Rivers); riversOn = false; }
        }

        /// <summary>The live world: the runtime's lakes and shapes, the published rivers.</summary>
        private sealed class RuntimeWorld : IKeepOutWorld
        {
            public int LakeCount => WaterRuntime.Lakes.Count;

            public WaterLake? LakeAt(int index)
            {
                if (index < 0 || index >= WaterRuntime.Lakes.Count) return null;
                WaterLakeRt rt = WaterRuntime.Lakes[index];
                return rt.IsSea ? null : rt.L;
            }

            public bool DiscMode => WaterRuntime.Mode == WaterRuntime.BodyMode.Disc;

            public LakeShape? ShapeOf(WaterLake l)
            {
                try
                {
                    WaterLakeRt? rt = WaterRuntime.Find(l.Id);
                    LakeShape? have = rt?.Shape;
                    if (have != null && have.Done && Math.Abs(have.FloodLevel - l.Level) <= ShapeService.LevelTolerance) return have;
                    LakeShape? made = ShapeService.GetBlocking(l, 8000);
                    if (made != null && rt != null) rt.Shape = made;
                    return made;
                }
                catch (Exception ex)
                {
                    Log.Warn($"lake '{l.Id}': its shape could not be made for the location keep-out ({ex.Message}); the conservative rule is used");
                    return null;
                }
            }

            public Func<float, float, float>? Ground() => ShapeService.GroundSource();

            public RiverSet Rivers => RiverSet.Current;
        }
    }
}
