// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Lakes.Rivers;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// A stream ready to build: the path with the ground (the groove floor) under it, the water's surface at each point, how far the water reaches to each side, which
    /// segments are steep (falls) and the runs of falling water of 3 m or more (plunge pools, mist, sound). Made from an authored stream (<see cref="StreamPlanner.FromRiver"/>) or
    /// by Tarn's steepest-descent walk from a lake's outlet (<see cref="StreamPlanner.FromLake"/>).
    /// </summary>
    internal sealed class StreamPlan
    {
        public string Id = "", Name = "";
        /// <summary>The ground / groove floor at each point (y), with its x and z.</summary>
        public Vector3[] Points = Array.Empty<Vector3>();
        /// <summary>The water's height at each point; never climbs.</summary>
        public float[] Surface = Array.Empty<float>();
        /// <summary>How far the water reaches to each side of the path (to where the ground rises above the surface; for an authored stream half the width plus 0.4 m).</summary>
        public float[] Left = Array.Empty<float>(), Right = Array.Empty<float>();
        /// <summary>The full width of the water at each point (an authored stream's point widths; the setting for an automatic one).</summary>
        public float[] Width = Array.Empty<float>();
        /// <summary>Segment i-1 to i is steep (a fall).</summary>
        public bool[] Steep = Array.Empty<bool>();
        /// <summary>Foot index and total drop of every run of falling water of 3 m or more.</summary>
        public readonly List<KeyValuePair<int, float>> Runs = new List<KeyValuePair<int, float>>();
        public string End = "";
        public float Length, Drop, Biggest;
        /// <summary>The first point that is drawn: the points before it are inside the source lake (its own water).</summary>
        public int DrawFrom;
        /// <summary>The last point that is drawn: the stream ends in the sea tile where its water reaches sea level.</summary>
        public int DrawTo;
        /// <summary>Authored (rivers.json) or the automatic preview from a lake.</summary>
        public bool Authored;
        public string? SourceLake;
        /// <summary>The source lake has no waterfall: steep stretches stay dry rock (no water, no sheet, no pool, no mist).</summary>
        public bool NoFalls;
        /// <summary>Why the planner made no stream (null when it did).</summary>
        public string? Why;
        public float Depth;
        public bool Valid => Points.Length >= 2 && Why == null;

        /// <summary>A hash of everything that decides how the stream is built (points, surfaces, widths, steepness, draw range): two plans with the same fingerprint build identical water.</summary>
        public long Fingerprint()
        {
            unchecked
            {
                long h = 1469598103934665603L;
                void Mix(long v) { h = (h ^ v) * 1099511628211L; }
                Mix(Points.Length); Mix(DrawFrom); Mix(DrawTo); Mix(NoFalls ? 1 : 0);
                for (int i = 0; i < Points.Length; i++)
                {
                    Mix(FloatBits.Of(Points[i].x)); Mix(FloatBits.Of(Points[i].y)); Mix(FloatBits.Of(Points[i].z));
                    Mix(FloatBits.Of(Surface[i])); Mix(FloatBits.Of(Left[i])); Mix(FloatBits.Of(Right[i]));
                    Mix(FloatBits.Of(Width[i])); Mix(Steep[i] ? 1 : 0);
                }
                Mix(FloatBits.Of(Depth));
                return h;
            }
        }
    }

    /// <summary>A snapshot of another lake the walk can end in (copied before the job runs).</summary>
    internal readonly struct LakeBoxRef
    {
        public readonly string Id;
        public readonly float MinX, MinZ, MaxX, MaxZ, Level;
        public LakeBoxRef(string id, float minX, float minZ, float maxX, float maxZ, float level) { Id = id; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ; Level = level; }
    }

    /// <summary>The numbers a plan depends on (Tarn's Rivers.* settings, here the lakes.json AutoStream* keys and the rivers.json Settings).</summary>
    internal struct StreamSettings
    {
        public float Width, Depth, MaxLength, FallSlope;
        public static StreamSettings Default => new StreamSettings { Width = 4f, Depth = 0.6f, MaxLength = 3000f, FallSlope = 1f };
    }

    /// <summary>
    /// Plans streams. Pure (the ground comes in as a function, the lakes as snapshots), so it runs on a worker and in the offline harness.
    /// Authored plans are exact and identical on every machine. The automatic plan is Tarn's: the lowest rim cell of the lake is the outlet, then steepest descent in 2 m steps over
    /// generator heights, never turning back more than about 95 degrees, crossing dips up to 1.5 m for up to 8 steps, ending in the sea, another lake, a hollow or the maximum length.
    /// It can differ between machines by a tie (the float comparison of 16 candidate heights), which is why it is a preview and why <see cref="Bake"/> writes it into rivers.json.
    /// </summary>
    internal static class StreamPlanner
    {
        public const float StepM = 2f, MistRunDrop = 3f, DipM = 1.5f, ReachExtra = 0.4f, ProbeStep = 0.5f, WallOverlap = 0.4f, MinHalf = 0.5f, CutHalfMax = 5f;
        public const int DipSteps = 8;
        /// <summary>The metres from its start that a walk keeps a straight line (StraightBias) even when it could go down, and the price (m of height) of turning right round.</summary>
        public const float ShoreRun = 8f, StraightBias = 0.2f;
        /// <summary>What <see cref="Walk"/> returns when it rolled back into the water it started from.</summary>
        public const string BackInLake = "back in its own lake";
        /// <summary>A walk that drops less than this is not a stream.</summary>
        public const float MinDrop = 1f;
        /// <summary>A drained lake's water slopes from its surface into the cut no steeper than this.</summary>
        public const float DrawdownSlope = 0.6f;
        public const float Manning = 28f;
        public const float SeaLevelDefault = 30f;

        // ------------------------------------------------------------------ authored

        /// <summary>
        /// The plan of an authored stream. Surface = bed + the stream's depth and never climbs; points inside the source lake's mask (+2 m) are the lake's own water and are not
        /// drawn, the first drawn surface is the lake level less 0.05 (Tarn's cut rule). A stream with no groove (a point without bedY) gets null: the caller plans it Tarn style.
        /// </summary>
        public static StreamPlan? FromRiver(River r, RiverSettings s, WaterLake? source, LakeShape? sourceShape, float sea)
        {
            if (r.Kind != RiverKind.Stream || r.Points.Length < 2 || r.NoGroove) return null;
            int n = r.Points.Length;
            var plan = new StreamPlan { Id = r.Id, Name = r.Name, Authored = true, Depth = r.Depth, SourceLake = source?.Id, NoFalls = source != null && !source.HasWaterfall };
            plan.Points = new Vector3[n];
            plan.Surface = new float[n];
            plan.Left = new float[n];
            plan.Right = new float[n];
            plan.Width = new float[n];
            plan.Steep = new bool[n];
            for (int i = 0; i < n; i++)
            {
                RiverPoint p = r.Points[i];
                plan.Points[i] = new Vector3(p.X, p.BedY, p.Z);
                float half = p.Width * 0.5f + ReachExtra;
                plan.Left[i] = half; plan.Right[i] = half;
                plan.Width[i] = p.Width;
            }
            // the lake's own water: the first point outside its mask (plus the two cells the surface mesh reaches) is where the stream starts to be drawn
            int draw = 0;
            if (source != null && sourceShape != null && sourceShape.Done && sourceShape.Failed == null)
            {
                while (draw < n - 1 && sourceShape.InMask(plan.Points[draw].x, plan.Points[draw].z)) draw++;
                draw = Math.Max(0, draw - 1);
            }
            plan.DrawFrom = draw;
            // the stream ends where its water reaches the sea: the zone's own sea tile covers the rest, so nothing is drawn past it
            plan.DrawTo = n - 1;
            for (int i = draw + 1; i < n; i++)
                if (plan.Points[i].y + plan.Depth <= sea + 0.05f) { plan.DrawTo = i; break; }
            for (int i = 0; i < n; i++)
            {
                float surf = plan.Points[i].y + plan.Depth;
                plan.Surface[i] = i == 0 ? surf : Math.Min(surf, plan.Surface[i - 1]);        // water never climbs
            }
            if (source != null)
            {
                // the first drawn point meets the lake's surface (a hair under it, so the two never fight); the stream runs on from there
                plan.Surface[draw] = Math.Max(source.Level - 0.05f, plan.Points[draw].y + 0.05f);
                for (int i = draw + 1; i < n; i++) plan.Surface[i] = Math.Min(plan.Points[i].y + plan.Depth, plan.Surface[i - 1]);
            }
            Finish(plan, s.FallSlope, LinkEnd(r));
            return plan;
        }

        /// <summary>
        /// The plan of a stream with no groove (a point has no bedY): drawn on the generator's ground, Tarn style: surface = ground + depth, never climbing, no carve, no clearing.
        /// This is the fallback for sloppy input, not a mode to recommend (the log names the stream once).
        /// </summary>
        public static StreamPlan? FromRiverOnGround(River r, RiverSettings s, Func<float, float, float> ground, float sea, CancellationToken ct)
        {
            if (r.Kind != RiverKind.Stream || r.Points.Length < 2) return null;
            int n = r.Points.Length;
            var plan = new StreamPlan { Id = r.Id, Name = r.Name, Authored = true, Depth = r.Depth };
            plan.Points = new Vector3[n];
            plan.Surface = new float[n];
            plan.Left = new float[n];
            plan.Right = new float[n];
            plan.Width = new float[n];
            plan.Steep = new bool[n];
            var pts = new List<Vector3>(n);
            plan.DrawTo = n - 1;
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                RiverPoint p = r.Points[i];
                var v = new Vector3(p.X, ground(p.X, p.Z), p.Z);
                plan.Points[i] = v; pts.Add(v);
                plan.Width[i] = p.Width;
                plan.Surface[i] = i == 0 ? v.y + plan.Depth : Mathf.Min(v.y + plan.Depth, plan.Surface[i - 1]);
                if (plan.DrawTo == n - 1 && i > 0 && v.y <= sea) plan.DrawTo = i;
            }
            float half = 0f;
            for (int i = 0; i < n; i++) half = Mathf.Max(half, plan.Width[i] * 0.5f);
            Reach(plan, pts, ground, Mathf.Max(half, 1f));
            Finish(plan, s.FallSlope, LinkEnd(r));
            return plan;
        }

        private static string LinkEnd(River r)
        {
            var m = r.MouthLink;
            if (m is ("sea", _)) return "in the sea";
            if (m is ("river", string rid)) return "in river '" + rid + "'";
            if (m is ("lake", string lid)) return "in lake '" + lid + "'";
            return "at its last point";
        }

        /// <summary>Steep flags, falls, runs, length and drop from the points and surfaces (shared by the authored and the automatic plans).</summary>
        private static void Finish(StreamPlan plan, float fallSlope, string end)
        {
            Vector3[] pts = plan.Points;
            int n = pts.Length;
            plan.End = end;
            for (int i = 1; i < n; i++)
            {
                float seg = new Vector2(pts[i].x - pts[i - 1].x, pts[i].z - pts[i - 1].z).magnitude;
                plan.Steep[i] = pts[i - 1].y - pts[i].y > fallSlope * Mathf.Max(0.01f, seg);
                if (i <= plan.DrawFrom || i > plan.DrawTo) plan.Steep[i] = false;            // the lake's own water, and what the sea covers
            }
            plan.Runs.Clear();
            plan.Biggest = 0f;
            float run = 0f;
            for (int i = 1; i < n; i++)
            {
                if (plan.Steep[i]) run += pts[i - 1].y - pts[i].y;
                if ((!plan.Steep[i] || i == n - 1) && run >= MistRunDrop)
                {
                    plan.Runs.Add(new KeyValuePair<int, float>(plan.Steep[i] ? i : i - 1, run));
                    plan.Biggest = Mathf.Max(plan.Biggest, run);
                }
                if (!plan.Steep[i]) run = 0f;
            }
            plan.Length = 0f;
            for (int i = 1; i < n; i++) plan.Length += Vector3.Distance(pts[i - 1], pts[i]);
            plan.Drop = pts[0].y - pts[n - 1].y;
        }

        // ------------------------------------------------------------------ automatic (Tarn's PlanFor)

        /// <summary>
        /// Tarn's river from a lake: the outlet is the lowest dry cell touching the water, then <see cref="Walk"/>. Returns a plan with <see cref="StreamPlan.Why"/> set when the lake
        /// does not drain. <paramref name="ground"/> must be the natural generator ground; <paramref name="others"/> the other lakes (a walk can end in one).
        /// </summary>
        public static StreamPlan FromLake(WaterLake l, LakeShape s, StreamSettings st, Func<float, float, float> ground, IReadOnlyList<LakeBoxRef> others, float sea, CancellationToken ct)
        {
            var plan = new StreamPlan { Id = "auto-" + l.Id, Name = l.Name, Authored = false, SourceLake = l.Id, Depth = st.Depth };
            if (s.Failed != null || s.Wet == null) { plan.Why = "the lake has no water"; return plan; }
            if (l.Level < l.MapLevel - 0.05f && !l.HasCut) { plan.Why = $"it is {l.MapLevel - l.Level:0.00} m below its lip, filling back"; return plan; }
            if (l.HasCut && l.Level < l.CutFloor - 0.05f) { plan.Why = $"it is {l.CutFloor - l.Level:0.00} m below its cut, filling back"; return plan; }
            float level = l.Level;
            float sx, sz;
            Vector2 dir;
            if (l.HasCut)
            {
                sx = l.CutX; sz = l.CutZ;
                dir = new Vector2(sx - l.X, sz - l.Z).normalized;
            }
            else
            {
                if (s.OutDryI < 0) { plan.Why = "no rim inside its box to spill over"; return plan; }
                sx = (s.Cx(s.OutWetI) + s.Cx(s.OutDryI)) / 2f; sz = (s.Cz(s.OutWetJ) + s.Cz(s.OutDryJ)) / 2f;
                dir = OutwardDir(s, sx, sz, new Vector2(s.Cx(s.OutDryI) - s.Cx(s.OutWetI), s.Cz(s.OutDryJ) - s.Cz(s.OutWetJ)).normalized);
            }
            var pts = new List<Vector3> { new Vector3(sx, l.HasCut ? ground(sx, sz) : Mathf.Max(level, ground(sx, sz)), sz) };
            plan.End = Walk(pts, dir, l.Id, ground, st.MaxLength, others, sea, out bool endsInWater, ct, s.IsWet);
            float lowest = float.MaxValue;
            foreach (Vector3 q in pts) lowest = Mathf.Min(lowest, q.y);
            // Tarn only asked for three points; a walk that climbs for 8 steps and gives up is not a river (it drops less than a metre)
            // and a walk that rolls back into the lake it came from (the rim is a crest with the ground rising beyond it) is not a stream either, however far it dropped on the way
            if (plan.End == BackInLake || pts.Count < 3 || pts[0].y - lowest < MinDrop) { plan.Why = $"its outlet leads nowhere downhill ({plan.End})"; return plan; }

            int n = pts.Count;
            plan.Points = pts.ToArray();
            plan.Steep = new bool[n];
            plan.Surface = new float[n];
            plan.Left = new float[n];
            plan.Right = new float[n];
            plan.Width = new float[n];
            for (int i = 0; i < n; i++) plan.Width[i] = st.Width;
            if (l.HasCut)
            {
                // The lake reaches into its cut at its own level as far as its surface is drawn (the shape's mask, and a little past it, where vanilla's mesh triangles end), just
                // under it so the two never fight; from there the water runs down into the cut no steeper than DrawdownSlope.
                int edge = 0;
                while (edge < n - 1 && s.InMask(pts[edge].x, pts[edge].z)) edge++;
                edge = Mathf.Min(n - 1, edge + 2);
                for (int i = 0; i < n; i++)
                {
                    float seg = i == 0 ? 0f : new Vector2(pts[i].x - pts[i - 1].x, pts[i].z - pts[i - 1].z).magnitude;
                    float bed = i == n - 1 && endsInWater ? pts[i].y : pts[i].y + DepthAt(pts, i, st.Depth, st.Width, l.Flow);
                    float surf = i <= edge ? level - 0.05f : Mathf.Max(bed, plan.Surface[i - 1] - DrawdownSlope * seg);
                    plan.Surface[i] = i == 0 ? surf : Mathf.Min(surf, plan.Surface[i - 1]);
                }
                plan.DrawFrom = 0;
            }
            else
            {
                plan.Surface[0] = pts[0].y + 0.02f;
                for (int i = 1; i < n; i++)
                {
                    float surf = i == n - 1 && endsInWater ? pts[i].y : pts[i].y + DepthAt(pts, i, st.Depth, st.Width, l.Flow);
                    plan.Surface[i] = Mathf.Min(surf, plan.Surface[i - 1]);          // water never climbs
                }
            }
            float half = st.Width / 2f;
            Reach(plan, pts, ground, l.HasCut ? Mathf.Max(half, CutHalfMax) : half);
            plan.DrawTo = n - 1;
            Finish(plan, st.FallSlope, plan.End);
            return plan;
        }

        /// <summary>
        /// The direction away from the water at the spill point: from the mean of the wet cells within four cells of it to the point. The spill point sits between two grid cells, so the
        /// cell axis alone can be 45 degrees off a round shore (along the rim instead of away from the lake). <paramref name="fallback"/> is used when no wet cell is near or they cancel out.
        /// </summary>
        public static Vector2 OutwardDir(LakeShape s, float sx, float sz, Vector2 fallback)
        {
            float mx = 0f, mz = 0f; int n = 0;
            for (int a = -4; a <= 4; a++)
                for (int b = -4; b <= 4; b++)
                {
                    float ox = a * s.Step, oz = b * s.Step;
                    if (!s.IsWet(sx + ox, sz + oz)) continue;
                    mx += ox; mz += oz; n++;
                }
            if (n == 0) return fallback;
            var away = new Vector2(-mx / n, -mz / n);
            return away.sqrMagnitude < 0.25f ? fallback : away.normalized;
        }

        /// <summary>The water's depth at a point: the base depth, and deeper while a lake pours out, by Manning's rule for a channel as wide as the base river and as steep as the ground there.</summary>
        public static float DepthAt(IList<Vector3> pts, int i, float depth, float width, float q)
        {
            if (q < 0.05f) return depth;
            Vector3 a = pts[Mathf.Max(0, i - 1)], b = pts[Mathf.Min(pts.Count - 1, i + 1)];
            float run = Mathf.Max(0.5f, new Vector2(b.x - a.x, b.z - a.z).magnitude);
            float slope = Mathf.Clamp((a.y - b.y) / run, 0.005f, 1f);
            float w = Mathf.Max(1f, width);
            return depth + Mathf.Min(1.5f, Mathf.Pow(q / (w * Manning * Mathf.Sqrt(slope)), 0.6f));
        }

        /// <summary>
        /// How far the water spreads to each side of the path: out to where the ground rises above its surface (so it fills a dug cut wall to wall and a natural channel bank to bank), a
        /// little into the bank so no seam shows, and never past cap. Smoothed once along the path, so the edge does not jitter from step to step.
        /// </summary>
        private static void Reach(StreamPlan plan, List<Vector3> pts, Func<float, float, float> ground, float cap)
        {
            int n = pts.Count;
            var left = new float[n]; var right = new float[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 t = pts[Mathf.Min(i + 1, n - 1)] - pts[Mathf.Max(i - 1, 0)];
                var side = new Vector2(-t.z, t.x);
                side = side.sqrMagnitude > 1e-6f ? side.normalized : Vector2.right;
                left[i] = Probe(pts[i], -side, plan.Surface[i], ground, cap);
                right[i] = Probe(pts[i], side, plan.Surface[i], ground, cap);
            }
            for (int i = 0; i < n; i++)
            {
                int a = Mathf.Max(0, i - 1), b = Mathf.Min(n - 1, i + 1);
                plan.Left[i] = (left[a] + 2f * left[i] + left[b]) / 4f;
                plan.Right[i] = (right[a] + 2f * right[i] + right[b]) / 4f;
            }
        }

        private static float Probe(Vector3 p, Vector2 dir, float surface, Func<float, float, float> ground, float cap)
        {
            for (float d = ProbeStep; d <= cap; d += ProbeStep)
                if (ground(p.x + dir.x * d, p.z + dir.y * d) > surface) return Mathf.Clamp(d + WallOverlap, MinHalf, cap);
            return cap;
        }

        /// <summary>Steepest descent in <see cref="StepM"/> steps over generator heights, never turning back more than ~95 degrees.</summary>
        public static string Walk(List<Vector3> path, Vector2 dir, string fromLake, Func<float, float, float> ground, float max, IReadOnlyList<LakeBoxRef> others, float sea, out bool endsInWater, CancellationToken ct, Func<float, float, bool>? inSource = null)
        {
            endsInWater = false;
            var p = new Vector2(path[0].x, path[0].z);
            float h = ground(p.x, p.y), walked = 0f, low = h;
            int climbing = 0, steps = 0;
            while (walked < max)
            {
                if ((++steps & 63) == 0) ct.ThrowIfCancellationRequested();
                // Tarn's steepest descent over 16 directions, with two additions (deviations from Tarn, found by the offline walk tests):
                //  - a step into the water the walk came from is never taken (it starts on a shore, where the lowest neighbour is often the lake itself or the inner shoulder of the rim);
                //  - while the walk is not going down, or still within ShoreRun of its start, a small price is put on every turn (StraightBias per unit of 1 - cos), so it crosses a flat
                //    crest, or climbs out of a dip, in a line instead of circling inside it
                bool here = inSource != null && inSource(p.x, p.y);              // a cut starts inside the water: free to leave it
                Vector2 bestP = p; float bestH = float.MaxValue; Vector2 bestD = dir; float bestScore = float.MaxValue;
                Vector2 plainP = p; float plainH = float.MaxValue; Vector2 plainD = dir;
                for (int k = 0; k < 16; k++)
                {
                    float ang = k * Mathf.PI / 8f;
                    var d = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
                    float dot = Vector2.Dot(d, dir);
                    if (dot < -0.1f) continue;
                    Vector2 q = p + d * StepM;
                    if (inSource != null && !here && inSource(q.x, q.y)) continue;
                    float qh = ground(q.x, q.y);
                    if (qh < plainH) { plainH = qh; plainP = q; plainD = d; }
                    float score = qh + StraightBias * (1f - dot);
                    if (score < bestScore) { bestScore = score; bestH = qh; bestP = q; bestD = d; }
                }
                if (walked >= ShoreRun && plainH < h - 0.02f) { bestH = plainH; bestP = plainP; bestD = plainD; }          // going down: steepest descent, as Tarn
                // a small dip is crossed, as water would fill it and go on: up to DipM above the lowest point so far, for at most DipSteps steps without getting lower; then it is a hollow
                if (!(bestH < h - 0.02f))
                {
                    if (bestH > low + DipM || ++climbing > DipSteps) return "in a hollow";
                }
                if (bestH < low) { low = bestH; climbing = 0; }
                // a walk that rolls back into the water it came from (a crater whose far side rises) is not a stream; the first metres start on the shore, so they do not count
                if (inSource != null && walked >= 8f && inSource(bestP.x, bestP.y)) return BackInLake;
                if (bestH <= sea) { path.Add(new Vector3(bestP.x, sea, bestP.y)); endsInWater = true; return "in the sea"; }
                for (int li = 0; li < others.Count; li++)
                {
                    LakeBoxRef l = others[li];
                    if (l.Id == fromLake) continue;
                    if (bestP.x < l.MinX || bestP.x > l.MaxX || bestP.y < l.MinZ || bestP.y > l.MaxZ || bestH >= l.Level) continue;
                    path.Add(new Vector3(bestP.x, l.Level, bestP.y));
                    endsInWater = true;
                    return $"in lake '{l.Id}'";
                }
                p = bestP; h = bestH; dir = Vector2.Lerp(dir, bestD, 0.6f).normalized; walked += StepM;
                path.Add(new Vector3(p.x, h, p.y));
            }
            return $"after {max:0} m (AutoStreamMaxLength)";
        }

        // ------------------------------------------------------------------ bake

        /// <summary>
        /// Turns a plan into stream points for rivers.json: one point every <paramref name="spacing"/> m along the path, <c>bedY</c> the running minimum of the ground minus 0.4 m (so
        /// it never hovers and never climbs), the width of the plan's reach (the planner's, clamped 1 to 30). The last point keeps the plan's end.
        /// </summary>
        public static List<RiverPoint> Bake(StreamPlan p, float spacing, float width)
        {
            var list = new List<RiverPoint>();
            if (p.Points.Length < 2) return list;
            spacing = Mathf.Clamp(spacing, 2f, 64f);
            float w = Mathf.Clamp(width, RiverFile.StreamWidthMin, RiverFile.StreamWidthMax);
            float minBed = float.MaxValue;
            float walked = 0f, next = 0f;
            Vector3 prev = p.Points[0];
            void Emit(Vector3 at)
            {
                float bed = Math.Max(RiverFile.StreamBedMin, at.y - 0.4f);
                minBed = Math.Min(minBed, bed);
                list.Add(new RiverPoint(at.x, at.z, w, true, minBed, true));
            }
            Emit(prev);
            for (int i = 1; i < p.Points.Length; i++)
            {
                Vector3 cur = p.Points[i];
                float seg = Vector3.Distance(new Vector3(prev.x, 0f, prev.z), new Vector3(cur.x, 0f, cur.z));
                while (next + spacing <= walked + seg + 1e-4f)
                {
                    next += spacing;
                    float f = seg > 0f ? (next - walked) / seg : 0f;
                    Emit(Vector3.Lerp(prev, cur, Mathf.Clamp01(f)));
                }
                walked += seg;
                prev = cur;
            }
            // the last point is the plan's end, unless the last emitted point is within 2 m of it (the reader merges those)
            Vector3 end = p.Points[p.Points.Length - 1];
            RiverPoint last = list[list.Count - 1];
            double dx = end.x - last.X, dz = end.z - last.Z;
            if (dx * dx + dz * dz >= 4.0) Emit(end);
            else if (list.Count >= 2) { list.RemoveAt(list.Count - 1); Emit(end); }
            return list;
        }
    }
}
