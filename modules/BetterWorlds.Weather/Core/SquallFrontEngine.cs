using System;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Core
{
    public enum SquallKind { Storm, Gale, Blizzard }

    /// <summary>What the storm cells do at one point in the world at one moment.</summary>
    public struct SquallHit
    {
        public float Intensity;      // 0..1 (cosine falloff from the cell centre, times the cell strength)
        public float DirX, DirZ;     // unit vector the cell is travelling (the wind blows this way)
        public SquallKind Kind;
        public bool Any => Intensity > 0f;
    }

    /// <summary>A cell's position at one moment (for the studio overlay).</summary>
    public struct SquallView
    {
        public string Name;
        public Vector2 Position;
        public float Radius;
        public SquallKind Kind;
    }

    /// <summary>
    /// Storm cells as a pure function of (config, world seed, world size, ZNet clock): the position of every cell at time t is closed-form
    /// (<c>p0 + v * t</c>, wrapped around the world), so every client and the server see the same cells with no networking and no
    /// <c>UnityEngine.Random</c>. Authored <c>Squalls</c> are used when present, otherwise procedural cells are generated from the world seed.
    ///
    /// World size: the wrap period follows the world's total radius (<c>WorldSize.Current.TotalRadius</c>, 10500 m in vanilla), read once per
    /// call; the procedural cells start inside a disc of <c>8000 m x LayoutRatio</c> and, in a larger layout, there are proportionally more of them
    /// (see <see cref="ProceduralCellCount"/>). Two clients with the same <c>world.json</c> and the same <c>weather.json</c> compute the same cells.
    /// </summary>
    public static class SquallFrontEngine
    {
        private sealed class Cell
        {
            public string Name = "";
            public double P0x, P0z, Vx, Vz;
            public float Radius, Strength;
            public SquallKind Kind;
            public float DirX = 1f, DirZ;
        }

        /// <summary>The procedural cells start inside a disc of this radius in a vanilla-sized layout (scaled by <c>LayoutRatio</c> otherwise).</summary>
        public const double VanillaStartDisc = 8000.0;
        /// <summary>Upper bound for the number of procedural cells in a very large world (each cell costs a few multiplications per evaluation).</summary>
        public const int MaxProceduralCells = 240;
        private const float SurgeSeconds = 180f;
        private const float SurgeRadius = 2500f;

        private static Cell[] cells = Array.Empty<Cell>();

        // local, non-networked "trigger storm surge" test cell
        private static bool surgeActive;
        private static Vector2 surgePos;
        private static float surgeStart;

        public static bool Enabled = true;

        public static int CellCount => cells.Length;

        public static void Clear()
        {
            cells = Array.Empty<Cell>();
            surgeActive = false;
        }

        /// <summary>Rebuilds the cell set from the config. <paramref name="seed"/> is the world seed (used only for procedural cells).</summary>
        public static void Rebuild(WeatherConfig cfg, int seed)
        {
            var list = new System.Collections.Generic.List<Cell>();
            if (cfg.Squalls != null && cfg.Squalls.Count > 0)
            {
                foreach (var s in cfg.Squalls)
                {
                    if (s == null) continue;
                    double speed = Math.Sqrt((double)s.vx * s.vx + (double)s.vz * s.vz);
                    var c = new Cell
                    {
                        Name = string.IsNullOrEmpty(s.name) ? "Squall" : s.name,
                        P0x = s.x, P0z = s.z, Vx = s.vx, Vz = s.vz,
                        Radius = s.radius,
                        Strength = 0.85f,
                        Kind = ParseKind(s.type)
                    };
                    if (speed > 1e-3)
                    {
                        c.DirX = (float)(s.vx / speed);
                        c.DirZ = (float)(s.vz / speed);
                    }
                    list.Add(c);
                }
            }
            else
            {
                // Read once: the geometry the cells are generated for. (Rebuilt again when the world size changes.)
                WorldGeometry geometry = WorldSize.Current;
                double ratio = geometry.LayoutRatio;
                double disc = StartDisc(ratio);
                int count = ProceduralCellCount(cfg.StormFrequency, ratio);
                var rng = new System.Random(unchecked(seed * 2654435 ^ 0x5A17));
                for (int i = 0; i < count; i++)
                {
                    double ang = rng.NextDouble() * Math.PI * 2.0;
                    double dist = Math.Sqrt(rng.NextDouble()) * disc;
                    double heading = rng.NextDouble() * Math.PI * 2.0;
                    double speed = cfg.SquallSpeed;
                    list.Add(new Cell
                    {
                        Name = "Storm cell " + (i + 1),
                        P0x = Math.Cos(ang) * dist,
                        P0z = Math.Sin(ang) * dist,
                        Vx = Math.Sin(heading) * speed,
                        Vz = Math.Cos(heading) * speed,
                        Radius = cfg.StormCellRadius * (0.8f + 0.4f * (float)rng.NextDouble()),
                        Strength = 0.8f,
                        Kind = SquallKind.Storm,
                        DirX = (float)Math.Sin(heading),
                        DirZ = (float)Math.Cos(heading)
                    });
                }
            }
            cells = list.ToArray();
        }

        /// <summary>Radius of the disc the procedural cells start in: 8000 m in a vanilla layout, <c>8000 m x LayoutRatio</c> in a scaled one.</summary>
        public static double StartDisc(double layoutRatio) => VanillaStartDisc * (layoutRatio > 0.0 ? layoutRatio : 1.0);

        /// <summary>
        /// How many procedural cells there are: <c>1 + round(3 x StormFrequency)</c> (1 to 4) in a vanilla-sized layout, exactly as before the large-world support. In a
        /// larger scaled layout the count grows with the layout's area (ratio squared, at most <see cref="MaxProceduralCells"/>), so the share of the
        /// world that is under a storm, and with it how often a sailor meets one, stays close to vanilla instead of falling to a few percent of it.
        /// A smaller layout keeps the base count. Cell radius and speed stay as configured (absolute metres, they are weather, not layout).
        /// </summary>
        public static int ProceduralCellCount(float stormFrequency, double layoutRatio)
        {
            int baseCount = Mathf.Clamp(1 + Mathf.RoundToInt(3f * stormFrequency), 1, 4);
            if (!(layoutRatio > 1.0) || double.IsInfinity(layoutRatio)) return baseCount;
            double scaled = Math.Round(baseCount * layoutRatio * layoutRatio);
            return (int)Math.Min(MaxProceduralCells, Math.Max(baseCount, scaled));
        }

        /// <summary>The wrap period of a cell of this radius in a world of this total radius: the world's diameter plus the cell's own diameter plus a 1000 m margin.</summary>
        public static double WrapPeriod(float totalRadius, float cellRadius) => 2.0 * (totalRadius + cellRadius) + 1000.0;

        private static SquallKind ParseKind(string? type)
        {
            if (string.IsNullOrEmpty(type)) return SquallKind.Storm;
            switch (type!.Trim().ToLowerInvariant())
            {
                case "gale": return SquallKind.Gale;
                case "blizzard": return SquallKind.Blizzard;
                default: return SquallKind.Storm;
            }
        }

        private static double Wrap(double v, double period)
        {
            double m = (v + period * 0.5) % period;
            if (m < 0) m += period;
            return m - period * 0.5;
        }

        private static void PositionAt(Cell c, double t, float totalRadius, out float x, out float z)
        {
            double period = WrapPeriod(totalRadius, c.Radius);
            x = (float)Wrap(c.P0x + c.Vx * t, period);
            z = (float)Wrap(c.P0z + c.Vz * t, period);
        }

        public static SquallHit Evaluate(float wx, float wz, double worldTime)
        {
            var hit = new SquallHit { DirX = 1f };
            if (!Enabled) return hit;

            var set = cells;
            float total = WorldSize.Current.TotalRadius;      // read once per call (the geometry is immutable)
            for (int i = 0; i < set.Length; i++)
            {
                Cell c = set[i];
                PositionAt(c, worldTime, total, out float cx, out float cz);
                float dx = wx - cx, dz = wz - cz;
                float d2 = dx * dx + dz * dz;
                if (d2 >= c.Radius * c.Radius) continue;

                float t = Mathf.Sqrt(d2) / c.Radius;
                float intensity = 0.5f * (1f + Mathf.Cos(t * Mathf.PI)) * c.Strength;
                if (intensity > hit.Intensity)
                {
                    hit.Intensity = intensity;
                    hit.DirX = c.DirX;
                    hit.DirZ = c.DirZ;
                    hit.Kind = c.Kind;
                }
            }

            if (surgeActive)
            {
                float age = Time.time - surgeStart;
                if (age > SurgeSeconds)
                {
                    surgeActive = false;
                }
                else
                {
                    float dx = wx - surgePos.x, dz = wz - surgePos.y;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < SurgeRadius * SurgeRadius)
                    {
                        float t = Mathf.Sqrt(d2) / SurgeRadius;
                        float intensity = 0.5f * (1f + Mathf.Cos(t * Mathf.PI)) * (1f - age / SurgeSeconds);
                        if (intensity > hit.Intensity)
                        {
                            hit.Intensity = intensity;
                            hit.DirX = 1f;
                            hit.DirZ = 0f;
                            hit.Kind = SquallKind.Storm;
                        }
                    }
                }
            }
            return hit;
        }

        public static SquallView[] Views(double worldTime)
        {
            var set = cells;
            float total = WorldSize.Current.TotalRadius;
            var views = new SquallView[set.Length];
            for (int i = 0; i < set.Length; i++)
            {
                PositionAt(set[i], worldTime, total, out float x, out float z);
                views[i] = new SquallView { Name = set[i].Name, Position = new Vector2(x, z), Radius = set[i].Radius, Kind = set[i].Kind };
            }
            return views;
        }

        /// <summary>LOCAL test only: a decaying storm over this point for three minutes. Not synchronised with other players.</summary>
        public static void TriggerSurgeAt(Vector2 targetPos)
        {
            surgePos = targetPos;
            surgeStart = Time.time;
            surgeActive = true;
        }
    }
}
