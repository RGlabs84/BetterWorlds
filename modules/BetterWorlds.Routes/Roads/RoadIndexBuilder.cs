// New for BetterWorlds (ROADS-DESIGN 3.3.1 point 3, 3.8, 3.9). Builds the immutable RoadIndex from roads.json, and resolves the profile of the roads that carve.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using BetterWorlds.Director.Core;
using BetterWorlds.Routes.Core;
using UnityEngine;

namespace BetterWorlds.Routes.Roads;

/// <summary>The road-bed heights of one carving road, resolved from the natural ground: a point about every 8 m, heights rounded to a centimetre.</summary>
internal sealed class RoadProfile
{
    public string Id = "";
    /// <summary>The road's <see cref="RoadDef.Signature"/> when this was resolved: a changed road needs a new profile.</summary>
    public string Signature = "";
    public float[] X = new float[0], Y = new float[0], Z = new float[0];
    public ulong Hash;
}

internal static class RoadProfiles
{
    public const float Spacing = 8f;

    /// <summary>
    /// Resolves the profile of every enabled carving road of <paramref name="net"/> that <paramref name="have"/> does not already hold for its current signature.
    /// <paramref name="natural"/>(x, z) is the NATURAL terrain height (the caller makes sure no road's own carve is in it: each worker thread holds a <see cref="NaturalGround"/> scope as well).
    /// It runs on up to <paramref name="threads"/> threads and is called with a different (x, z) every time; it must be safe to call from several threads.
    /// </summary>
    public static Dictionary<string, RoadProfile> Resolve(RoadNet net, IReadOnlyDictionary<string, RoadProfile>? have, Func<float, float, float> natural, int threads, Func<bool>? cancelled = null)
    {
        var result = new Dictionary<string, RoadProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (RoadDef road in net.Roads)
        {
            if (!road.Enabled || !road.Carve || road.PointCount < 2) continue;
            string sig = road.Signature();
            if (have != null && have.TryGetValue(road.Id, out RoadProfile? old) && old.Signature == sig) { result[road.Id] = old; continue; }
            if (cancelled != null && cancelled()) break;

            List<Vector3> wp = road.EffectiveWaypoints();
            List<Vector3> dense = ProfileBuilder.Build(wp, road.MaxGrade, Spacing, (xs, zs, ys, count) => Ground(natural, xs, zs, ys, count, threads, cancelled));
            if (dense.Count < 2) continue;
            var p = new RoadProfile { Id = road.Id, Signature = sig, X = new float[dense.Count], Y = new float[dense.Count], Z = new float[dense.Count] };
            ulong h = 14695981039346656037UL;
            unchecked
            {
                for (int i = 0; i < dense.Count; i++)
                {
                    p.X[i] = dense[i].x;
                    p.Z[i] = dense[i].z;
                    double q = Math.Round((double)dense[i].y * 100.0);          // a centimetre: float noise between machines vanishes
                    p.Y[i] = (float)(q / 100.0);
                    h = (h ^ (ulong)(long)q) * 1099511628211UL;
                }
            }
            p.Hash = h;
            result[road.Id] = p;
        }
        return result;
    }

    private static void Ground(Func<float, float, float> natural, float[] xs, float[] zs, float[] ys, int count, int threads, Func<bool>? cancelled)
    {
        if (count < 512 || threads <= 1)
        {
            using (NaturalGround.Suspend())
                for (int i = 0; i < count; i++) ys[i] = natural(xs[i], zs[i]);
            return;
        }
        int chunk = 256;
        int chunks = (count + chunk - 1) / chunk;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) };
        Parallel.For(0, chunks, options, c =>
        {
            if (cancelled != null && cancelled()) return;
            int from = c * chunk, to = Math.Min(count, from + chunk);
            using (NaturalGround.Suspend())
                for (int i = from; i < to; i++) ys[i] = natural(xs[i], zs[i]);
        });
    }
}

internal static class RoadIndexBuilder
{
    /// <summary>The index of <paramref name="net"/>. Carving roads use their profile from <paramref name="profiles"/> (matched by id and signature); one without a profile paints and clears but does not carve yet.</summary>
    public static RoadIndex Build(RoadNet net, IReadOnlyDictionary<string, RoadProfile>? profiles)
    {
        var rts = new List<RoadIndex.RoadRt>();
        var pax = new List<double>(); var paz = new List<double>(); var pbx = new List<double>(); var pbz = new List<double>(); var proad = new List<int>();
        var cax = new List<double>(); var caz = new List<double>(); var cbx = new List<double>(); var cbz = new List<double>();
        var cay = new List<float>(); var cby = new List<float>(); var croad = new List<int>();
        var pb = new Dictionary<long, List<int>>();
        var cb = new Dictionary<long, List<int>>();
        double minX = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxZ = double.MinValue;
        double total = 0;
        int carveRoads = 0, ready = 0;
        ulong hash = 14695981039346656037UL;

        foreach (RoadDef road in net.Roads)
        {
            if (!road.Enabled) continue;
            List<Vector3> wp = road.EffectiveWaypoints();
            if (wp.Count < 2) continue;
            double half = Math.Max(0.5f, road.Width * 0.5f);
            var rt = new RoadIndex.RoadRt
            {
                Id = road.Id,
                Code = road.PaintCode,
                Half = half,
                HalfSqHi = (half + 1e-6) * (half + 1e-6),
                HalfF = (float)half,
                ClearReach = half + road.ClearMargin,
                ClearSqHi = (half + road.ClearMargin + 1e-6) * (half + road.ClearMargin + 1e-6),
                Dry = road.DryOnly,
                Clear = road.Clear,
                Carve = road.Carve,
            };
            int ri = rts.Count;
            rts.Add(rt);
            double reach = Math.Max(rt.Half, rt.Clear ? rt.ClearReach : 0.0) + 1.0;

            for (int i = 0; i + 1 < wp.Count; i++)
            {
                double ax = wp[i].x, az = wp[i].z, bx = wp[i + 1].x, bz = wp[i + 1].z;
                double len = Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
                total += len;
                int pieces = Math.Max(1, (int)Math.Ceiling(len / RoadShape.MaxPieceMetres));
                for (int k = 0; k < pieces; k++)
                {
                    double x0 = pieces == 1 ? ax : ax + (bx - ax) * k / pieces, z0 = pieces == 1 ? az : az + (bz - az) * k / pieces;
                    double x1 = pieces == 1 ? bx : (k == pieces - 1 ? bx : ax + (bx - ax) * (k + 1) / pieces), z1 = pieces == 1 ? bz : (k == pieces - 1 ? bz : az + (bz - az) * (k + 1) / pieces);
                    int id = pax.Count;
                    pax.Add(x0); paz.Add(z0); pbx.Add(x1); pbz.Add(z1); proad.Add(ri);
                    RoadShape.ZonesOfCapsule(x0, z0, x1, z1, reach, (zx, zz) => Add(pb, RoadShape.KeyOf(zx, zz), id));
                }
                minX = Math.Min(minX, Math.Min(ax, bx) - reach); maxX = Math.Max(maxX, Math.Max(ax, bx) + reach);
                minZ = Math.Min(minZ, Math.Min(az, bz) - reach); maxZ = Math.Max(maxZ, Math.Max(az, bz) + reach);
            }

            if (rt.Carve)
            {
                carveRoads++;
                if (profiles != null && profiles.TryGetValue(road.Id, out RoadProfile? prof) && prof.Signature == road.Signature() && prof.X.Length >= 2)
                {
                    ready++;
                    unchecked { hash = (hash ^ prof.Hash) * 1099511628211UL; }
                    double creach = rt.Half + 1.0;
                    for (int i = 0; i + 1 < prof.X.Length; i++)
                    {
                        int id = cax.Count;
                        cax.Add(prof.X[i]); caz.Add(prof.Z[i]); cbx.Add(prof.X[i + 1]); cbz.Add(prof.Z[i + 1]);
                        cay.Add(prof.Y[i]); cby.Add(prof.Y[i + 1]); croad.Add(ri);
                        RoadShape.ZonesOfCapsule(prof.X[i], prof.Z[i], prof.X[i + 1], prof.Z[i + 1], creach, (zx, zz) => Add(cb, RoadShape.KeyOf(zx, zz), id));
                    }
                }
            }
        }

        if (rts.Count == 0) return RoadIndex.Empty;
        return new RoadIndex(rts.ToArray(),
            pax.ToArray(), paz.ToArray(), pbx.ToArray(), pbz.ToArray(), proad.ToArray(), Freeze(pb),
            cax.ToArray(), caz.ToArray(), cbx.ToArray(), cbz.ToArray(), cay.ToArray(), cby.ToArray(), croad.ToArray(), Freeze(cb),
            minX, maxX, minZ, maxZ, total, carveRoads, ready, ready > 0 ? hash.ToString("X16", CultureInfo.InvariantCulture) : "");
    }

    private static void Add(Dictionary<long, List<int>> map, long key, int id)
    {
        if (!map.TryGetValue(key, out List<int>? list)) map[key] = list = new List<int>(4);
        list.Add(id);
    }

    private static Dictionary<long, int[]> Freeze(Dictionary<long, List<int>> map)
    {
        var frozen = new Dictionary<long, int[]>(map.Count);
        foreach (KeyValuePair<long, List<int>> kv in map) frozen[kv.Key] = kv.Value.ToArray();
        return frozen;
    }
}
