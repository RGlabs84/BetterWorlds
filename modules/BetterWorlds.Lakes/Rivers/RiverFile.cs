using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Lakes.Rivers
{
    /// <summary>A lake as the river rules need it (id and the circle of its shore), so the reader does not depend on the lake classes.</summary>
    internal readonly struct LakeRef
    {
        public readonly string Id;
        public readonly float X, Z, Radius;
        public LakeRef(string id, float x, float z, float radius) { Id = id; X = x; Z = z; Radius = radius; }
    }

    /// <summary>
    /// Reads and writes rivers.json (WATER-DESIGN 4.1) and applies the validation rules of 3.3.6 (the CLI <c>river_cli.py validate</c> and the Studio page implement the same rules,
    /// code for code). Pure (no Unity API besides the arithmetic), so it runs in the offline harness; never throws.
    ///
    /// Reading order per river: shape of the entry, id, kind and the optional fields, the point list, the points outside the world, points closer than 2 m, width and bed
    /// rules, links. The first ERROR of a river ends its processing (it is dropped, warnings already raised stay). The limits are 512 rivers, 2048 points a river, 60,000 points in all.
    /// </summary>
    internal static class RiverFile
    {
        public const string FileName = "rivers.json";
        public const int MaxRivers = 512, MaxPointsPerRiver = 2048, MaxPointsTotal = 60000, MaxNameLength = 120;
        public const double MergeMetres = 2.0;
        public const float RiverBedMin = 20f, RiverBedMax = 29f, StreamBedMin = 1f, StreamBedMax = 600f;
        public const float RiverWidthMin = 8f, RiverWidthMax = 200f, StreamWidthMin = 1f, StreamWidthMax = 30f;
        public const float ClearMax = 10f;
        /// <summary>Above this many points in all, the writer uses the compact array form [x, z, width, bedY] (the live push of a world file is capped at 480 KiB packed).</summary>
        public const int CompactAbove = 40000;
        public const float DefaultMaxTotalRadius = 102000f;

        // ------------------------------------------------------------------ reading

        /// <summary>
        /// Reads a rivers.json. Returns false when the text is not usable at all (empty, not JSON, not an object, Rivers not an array): the caller keeps its last good set.
        /// Otherwise returns true with every kept river (some may be dropped, see <paramref name="report"/>).
        /// </summary>
        /// <param name="totalRadius">the world's total radius (WorldRadius + EdgeSize); points farther out are dropped</param>
        /// <param name="lakes">the world's lakes (for the source / mouth checks), or null when not known</param>
        public static bool TryParse(string? json, float totalRadius, IReadOnlyList<LakeRef>? lakes, float seaLevel, out RiverSet set, out RiverReport report)
        {
            report = new RiverReport();
            set = RiverSet.Empty;
            try
            {
                return ParseCore(json, totalRadius, lakes, seaLevel, out set, report);
            }
            catch (Exception ex)
            {
                set = RiverSet.Empty;
                report.Error(IssueCodes.BadFile, "", "the file could not be read: " + ex.Message);
                return false;
            }
        }

        public static bool TryParse(string? json, float totalRadius, out RiverSet set, out RiverReport report)
            => TryParse(json, totalRadius, null, 30f, out set, out report);

        private static bool ParseCore(string? json, float totalRadius, IReadOnlyList<LakeRef>? lakes, float seaLevel, out RiverSet set, RiverReport report)
        {
            set = RiverSet.Empty;
            if (string.IsNullOrWhiteSpace(json)) { report.Error(IssueCodes.BadFile, "", "the file is empty"); return false; }
            JToken root;
            try { root = JToken.Parse(json!); }
            catch (Exception ex) { report.Error(IssueCodes.BadFile, "", "not valid JSON: " + FirstLine(ex.Message)); return false; }
            if (!(root is JObject top)) { report.Error(IssueCodes.BadFile, "", "the file is not a JSON object"); return false; }
            if (!(totalRadius > 0f) || float.IsInfinity(totalRadius)) totalRadius = DefaultMaxTotalRadius;

            JToken? ver = Look(top, "Version", report, "");
            if (ver != null && TryNum(ver, out double vnum) && vnum > 1.0)
                report.Warn(IssueCodes.Version, "", $"Version {vnum.ToString("0.###", CultureInfo.InvariantCulture)} is newer than this reader knows (1); it is read as version 1");

            RiverSettings settings = ReadSettings(Look(top, "Settings", report, ""), report);

            JToken? riversTok = Look(top, "Rivers", report, "");
            JArray? array = null;
            if (riversTok != null && riversTok.Type != JTokenType.Null)
            {
                array = riversTok as JArray;
                if (array == null) { report.Error(IssueCodes.BadFile, "", "Rivers is not an array"); return false; }
            }

            var kept = new List<River>();
            var buckets = new List<RiverReport>();
            var owners = new List<River?>();
            var objects = new List<JObject?>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            int total = 0;
            int count = array?.Count ?? 0;
            report.RiversInFile = count;
            int limitRivers = 0;
            for (int ri = 0; ri < count; ri++)
            {
                if (ri >= MaxRivers) { limitRivers = count - MaxRivers; break; }
                var bucket = new RiverReport();
                River? r = ReadRiver(array![ri], settings, totalRadius, seenIds, bucket);
                JObject? robj = array![ri] as JObject;
                if (r != null)
                {
                    if (total + r.Points.Length > MaxPointsTotal)
                    {
                        bucket.Warn(IssueCodes.LimitPoints, r.Id, $"river dropped: the file would pass {MaxPointsTotal} points in all");
                        r = null;
                    }
                    else
                    {
                        total += r.Points.Length;
                        kept.Add(r);
                    }
                }
                buckets.Add(bucket);
                owners.Add(r);
                objects.Add(robj);
            }
            if (limitRivers > 0) report.Warn(IssueCodes.LimitRivers, "", $"only the first {MaxRivers} rivers are read; {limitRivers} later one(s) are ignored");

            // second pass: links and geometry that need the other rivers and the lakes
            var byId = new Dictionary<string, River>(StringComparer.Ordinal);
            foreach (River r in kept) byId[r.Id] = r;
            Dictionary<string, LakeRef>? lakeById = null;
            if (lakes != null)
            {
                lakeById = new Dictionary<string, LakeRef>(StringComparer.Ordinal);
                foreach (LakeRef l in lakes) if (!lakeById.ContainsKey(l.Id)) lakeById[l.Id] = l;
            }
            for (int bi = 0; bi < buckets.Count; bi++)
            {
                River? r = owners[bi];
                if (r == null) continue;
                Links(r, objects[bi]!, byId, lakeById, buckets[bi], settings);
                Geometry(r, byId, lakeById, buckets[bi], settings);
            }
            foreach (RiverReport b in buckets) report.Append(b);

            report.RiversKept = kept.Count;
            report.PointsKept = total;
            set = RiverSet.Build(kept, settings, seaLevel);
            return true;
        }

        private static string FirstLine(string text)
        {
            int n = text.IndexOf('\n');
            return n < 0 ? text : text.Substring(0, n).TrimEnd('\r');
        }

        // ------------------------------------------------------------------ settings

        private static RiverSettings ReadSettings(JToken? tok, RiverReport report)
        {
            var s = new RiverSettings();
            if (tok == null || tok.Type == JTokenType.Null) return s;
            if (!(tok is JObject o)) { report.Warn(IssueCodes.BadSetting, "", "Settings is not an object; the defaults are used"); return s; }
            s.RiverDepth = Num(o, "RiverDepth", s.RiverDepth, RiverSettings.MinRiverDepth, RiverSettings.MaxRiverDepth, report);
            s.RiverWidth = Num(o, "RiverWidth", s.RiverWidth, RiverSettings.MinRiverWidth, RiverSettings.MaxRiverWidth, report);
            s.StreamWidth = Num(o, "StreamWidth", s.StreamWidth, RiverSettings.MinStreamWidth, RiverSettings.MaxStreamWidth, report);
            s.RiverBankRun = Num(o, "RiverBankRun", s.RiverBankRun, RiverSettings.MinBankRun, RiverSettings.MaxBankRun, report);
            s.StreamBankRun = Num(o, "StreamBankRun", s.StreamBankRun, RiverSettings.MinBankRun, RiverSettings.MaxBankRun, report);
            s.StreamDepth = Num(o, "StreamDepth", s.StreamDepth, RiverSettings.MinStreamDepth, RiverSettings.MaxStreamDepth, report);
            s.FallSlope = Num(o, "FallSlope", s.FallSlope, RiverSettings.MinFallSlope, RiverSettings.MaxFallSlope, report);
            s.MaxCut = Num(o, "MaxCut", s.MaxCut, 0f, RiverSettings.MaxMaxCut, report);
            s.ClearBeds = Bool(o, "ClearBeds", s.ClearBeds, report);
            s.BedShore = Num(o, "BedShore", s.BedShore, 0f, RiverSettings.MaxBedShore, report);
            s.MapRivers = Bool(o, "MapRivers", s.MapRivers, report);
            return s;
        }

        private static float Num(JObject o, string key, float def, float min, float max, RiverReport report)
        {
            JToken? t = Look(o, key, report, "");
            if (t == null || t.Type == JTokenType.Null) return def;
            if (!TryNum(t, out double v)) { report.Warn(IssueCodes.BadSetting, "", $"{key} is not a number; the default {def.ToString("0.###", CultureInfo.InvariantCulture)} is used"); return def; }
            if (v < Lim(min) || v > Lim(max))
            {
                float c = (float)Math.Min(max, Math.Max(min, v));
                report.Warn(IssueCodes.SettingClamped, "", $"{key} {v.ToString("0.###", CultureInfo.InvariantCulture)} is outside {min.ToString("0.###", CultureInfo.InvariantCulture)} .. {max.ToString("0.###", CultureInfo.InvariantCulture)}; {c.ToString("0.###", CultureInfo.InvariantCulture)} is used");
                return c;
            }
            return (float)v;
        }

        private static bool Bool(JObject o, string key, bool def, RiverReport report)
        {
            JToken? t = Look(o, key, report, "");
            if (t == null || t.Type == JTokenType.Null) return def;
            if (t.Type == JTokenType.Boolean) return t.Value<bool>();
            report.Warn(IssueCodes.BadSetting, "", $"{key} is not true or false; the default {(def ? "true" : "false")} is used");
            return def;
        }

        // ------------------------------------------------------------------ one river

        private static River? ReadRiver(JToken tok, RiverSettings settings, float totalRadius, HashSet<string> ids, RiverReport rep)
        {
            if (!(tok is JObject o)) { rep.Error(IssueCodes.NoId, "", "not an object"); return null; }

            // 1. id (a dup-key warning about the id key itself belongs to the id once it is known, "" when the river has none)
            string id = "";
            bool idDup = HasDuplicateKey(o, "id");
            JToken? idTok = Get(o, "id");
            if (idTok != null && idTok.Type == JTokenType.String) id = idTok.Value<string>() ?? "";
            else if (idTok != null && idTok.Type != JTokenType.Null) { if (idDup) rep.Warn(IssueCodes.DupKey, "", DupText("id")); rep.Error(IssueCodes.BadId, "", "an id is text: 1 to 40 characters of A-Z a-z 0-9 . _ -"); return null; }
            if (id.Length == 0) { if (idDup) rep.Warn(IssueCodes.DupKey, "", DupText("id")); rep.Error(IssueCodes.NoId, "", "the river has no id"); return null; }
            if (idDup) rep.Warn(IssueCodes.DupKey, id, DupText("id"));
            if (!ValidId(id)) { rep.Error(IssueCodes.BadId, id, "an id is 1 to 40 characters of A-Z a-z 0-9 . _ -"); return null; }
            if (!ids.Add(id)) { rep.Error(IssueCodes.DupId, id, "this id is used by an earlier river; this one is dropped"); return null; }

            // 2. kind and the optional fields
            JToken? kindTok = Look(o, "kind", rep, id);
            RiverKind kind;
            string ks = kindTok != null && kindTok.Type == JTokenType.String ? (kindTok.Value<string>() ?? "").Trim().ToLowerInvariant() : "";
            if (ks == "river") kind = RiverKind.River;
            else if (ks == "stream") kind = RiverKind.Stream;
            else { rep.Error(IssueCodes.BadKind, id, "kind must be \"river\" or \"stream\""); return null; }

            var r = new River { Id = id, Kind = kind };
            JToken? enTok = Look(o, "enabled", rep, id);
            r.Enabled = !(enTok != null && enTok.Type == JTokenType.Boolean && !enTok.Value<bool>());
            JToken? nameTok = Look(o, "name", rep, id);
            string name = nameTok != null && nameTok.Type == JTokenType.String ? (nameTok.Value<string>() ?? "") : "";
            if (name.Length == 0) name = id;
            if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength);
            r.Name = name;

            float depthMin = kind == RiverKind.River ? RiverSettings.MinRiverDepth : RiverSettings.MinStreamDepth;
            float depthMax = kind == RiverKind.River ? RiverSettings.MaxRiverDepth : RiverSettings.MaxStreamDepth;
            r.Depth = settings.DepthOf(kind);
            JToken? depthTok = Look(o, "depth", rep, id);
            if (depthTok != null && depthTok.Type != JTokenType.Null)
            {
                if (!TryNum(depthTok, out double dv)) rep.Warn(IssueCodes.BadNumber, id, "depth is not a number; the setting is used");
                else
                {
                    r.HasDepth = true;
                    if (dv < Lim(depthMin) || dv > Lim(depthMax))
                    {
                        r.Depth = (float)Math.Min(depthMax, Math.Max(depthMin, dv));
                        rep.Warn(IssueCodes.DepthClamped, id, $"depth {Fmt(dv)} is outside {Fmt(depthMin)} .. {Fmt(depthMax)}; {Fmt(r.Depth)} is used");
                    }
                    else r.Depth = (float)dv;
                }
            }
            r.Clear = kind == RiverKind.Stream ? settings.BedShore : 0f;
            JToken? clearTok = Look(o, "clear", rep, id);
            if (clearTok != null && clearTok.Type != JTokenType.Null)
            {
                if (!TryNum(clearTok, out double cv)) rep.Warn(IssueCodes.BadNumber, id, "clear is not a number; the default is used");
                else
                {
                    r.HasClear = true;
                    if (cv < 0.0 || cv > ClearMax)
                    {
                        r.Clear = (float)Math.Min(ClearMax, Math.Max(0.0, cv));
                        rep.Warn(IssueCodes.ClearClamped, id, $"clear {Fmt(cv)} is outside 0 .. {Fmt(ClearMax)}; {Fmt(r.Clear)} is used");
                    }
                    else r.Clear = (float)cv;
                }
            }

            // 3. the point list (source / mouth are read in the second pass, with the other rivers known)
            JToken? ptsTok = Look(o, "points", rep, id);
            if (!(ptsTok is JArray pts)) { rep.Error(IssueCodes.FewPoints, id, "points is not an array"); return null; }
            if (pts.Count > MaxPointsPerRiver) { rep.Error(IssueCodes.TooManyPoints, id, $"{pts.Count} points; the most a river may have is {MaxPointsPerRiver}"); return null; }

            var raw = new List<RawPoint>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                if (!ReadPoint(pts[i], out RawPoint p, rep, id, i))
                {
                    rep.Error(IssueCodes.BadCoordinate, id, $"point {i} has no usable x and z", i);
                    return null;
                }
                raw.Add(p);
            }

            // 4. outside the world
            double r2 = (double)totalRadius * totalRadius;
            var inside = new List<RawPoint>(raw.Count);
            foreach (RawPoint p in raw)
            {
                if (p.X * p.X + p.Z * p.Z > r2) rep.Warn(IssueCodes.OutsideWorld, id, $"point {p.Index} ({Fmt(p.X)}, {Fmt(p.Z)}) is outside the world (radius {Fmt(totalRadius)} m); it is dropped", p.Index);
                else inside.Add(p);
            }

            // 5. points closer than 2 m to the previously kept one. The last point that is left (after the outside-world step) is always kept: it replaces the point before it, or is
            //    appended when only one point is kept. The warning's point is the smallest original index among the merged and the replaced points.
            var keep = new List<RawPoint>(inside.Count);
            int merged = 0, firstMerged = int.MaxValue;
            for (int j = 0; j < inside.Count; j++)
            {
                RawPoint p = inside[j];
                if (keep.Count > 0)
                {
                    RawPoint q = keep[keep.Count - 1];
                    double dx = p.X - q.X, dz = p.Z - q.Z;
                    if (dx * dx + dz * dz < MergeMetres * MergeMetres)
                    {
                        if (j == inside.Count - 1)
                        {
                            if (keep.Count == 1) keep.Add(p);                  // the only kept point stays and the end is appended: nothing is merged
                            else { merged++; firstMerged = Math.Min(firstMerged, q.Index); keep[keep.Count - 1] = p; }
                        }
                        else { merged++; firstMerged = Math.Min(firstMerged, p.Index); }
                        continue;
                    }
                }
                keep.Add(p);
            }
            if (merged > 0) rep.Warn(IssueCodes.PointsMerged, id, $"{merged} point(s) closer than {Fmt(MergeMetres)} m to the one before were merged", firstMerged);

            // 6. at least two points
            if (keep.Count < 2) { rep.Error(IssueCodes.FewPoints, id, $"{keep.Count} usable point(s); a river needs at least 2"); return null; }

            // 7. width, 8. bed
            float wMin = kind == RiverKind.River ? RiverWidthMin : StreamWidthMin, wMax = kind == RiverKind.River ? RiverWidthMax : StreamWidthMax;
            float defWidth = settings.WidthOf(kind);
            float bedMin = kind == RiverKind.River ? RiverBedMin : StreamBedMin, bedMax = kind == RiverKind.River ? RiverBedMax : StreamBedMax;
            float defBed = kind == RiverKind.River ? Math.Max(RiverBedMin, Math.Min(RiverBedMax, 30f - r.Depth)) : float.NaN;
            var outPts = new RiverPoint[keep.Count];
            int widthClamped = 0, firstWidth = -1, bedClamped = 0, firstBedClamp = -1, levelled = 0, firstLevel = -1, noBed = 0, firstNoBed = -1;
            float prevBed = float.NaN;
            for (int i = 0; i < keep.Count; i++)
            {
                RawPoint p = keep[i];
                float w = defWidth; bool hasW = false;
                if (p.HasWidth)
                {
                    hasW = true;
                    if (p.Width < wMin || p.Width > wMax)
                    {
                        w = (float)Math.Min(wMax, Math.Max(wMin, p.Width));
                        widthClamped++; if (firstWidth < 0) firstWidth = p.Index;
                    }
                    else w = (float)p.Width;
                }
                float bed = float.NaN; bool hasBed = false;
                if (p.HasBed)
                {
                    hasBed = true;
                    if (p.Bed < bedMin || p.Bed > bedMax)
                    {
                        bed = (float)Math.Min(bedMax, Math.Max(bedMin, p.Bed));
                        bedClamped++; if (firstBedClamp < 0) firstBedClamp = p.Index;
                    }
                    else bed = (float)p.Bed;
                }
                else if (kind == RiverKind.River) { bed = defBed; hasBed = true; }
                else { noBed++; if (firstNoBed < 0) firstNoBed = p.Index; }

                if (kind == RiverKind.Stream && hasBed)
                {
                    if (!float.IsNaN(prevBed) && bed > prevBed) { bed = prevBed; levelled++; if (firstLevel < 0) firstLevel = p.Index; }
                    prevBed = bed;
                }
                outPts[i] = new RiverPoint((float)p.X, (float)p.Z, w, hasW, bed, hasBed);
            }
            if (widthClamped > 0) rep.Warn(IssueCodes.WidthClamped, id, $"{widthClamped} width(s) outside {Fmt(wMin)} .. {Fmt(wMax)} were clamped", firstWidth);
            if (bedClamped > 0) rep.Warn(IssueCodes.BedClamped, id, $"{bedClamped} bedY value(s) outside {Fmt(bedMin)} .. {Fmt(bedMax)} were clamped", firstBedClamp);
            if (levelled > 0) rep.Warn(IssueCodes.BedLevel, id, $"{levelled} stream bedY value(s) were higher than the point before and were made level (water does not run uphill)", firstLevel);
            if (noBed > 0)
            {
                r.NoGroove = true;
                rep.Warn(IssueCodes.NoBed, id, $"{noBed} stream point(s) have no bedY: the stream is drawn on the ground with no groove, no carve and no clearing", firstNoBed);
            }
            r.Points = outPts;
            r.SourceIndex = new int[keep.Count];
            for (int i = 0; i < keep.Count; i++) r.SourceIndex[i] = keep[i].Index;
            r.RecomputeLength();
            return r;
        }

        /// <summary>Reads a source / mouth value: null for missing / null; the text for a string (an empty one is a bad link); <paramref name="notText"/> for any other JSON type (a bad link).</summary>
        private static string? LinkText(JToken? t, out bool notText)
        {
            notText = false;
            if (t == null || t.Type == JTokenType.Null) return null;
            if (t.Type == JTokenType.String) return t.Value<string>() ?? "";
            notText = true;
            return null;
        }

        private struct RawPoint
        {
            public int Index;
            public double X, Z, Width, Bed;
            public bool HasWidth, HasBed;
        }

        private static bool ReadPoint(JToken tok, out RawPoint p, RiverReport rep, string river, int index)
        {
            p = new RawPoint { Index = index };
            JToken? x, z, w, b;
            if (tok is JArray a)
            {
                x = a.Count > 0 ? a[0] : null; z = a.Count > 1 ? a[1] : null; w = a.Count > 2 ? a[2] : null; b = a.Count > 3 ? a[3] : null;
            }
            else if (tok is JObject o)
            {
                x = Look(o, "x", rep, river, index); z = Look(o, "z", rep, river, index); w = Look(o, "width", rep, river, index); b = Look(o, "bedY", rep, river, index);
            }
            else return false;
            if (!TryNum(x, out p.X) || !TryNum(z, out p.Z)) return false;
            if (w != null && w.Type != JTokenType.Null)
            {
                if (TryNum(w, out p.Width)) p.HasWidth = true;
                else rep.Warn(IssueCodes.BadNumber, river, $"point {index}: width is not a number; it is treated as missing", index);
            }
            if (b != null && b.Type != JTokenType.Null)
            {
                if (TryNum(b, out p.Bed)) p.HasBed = true;
                else rep.Warn(IssueCodes.BadNumber, river, $"point {index}: bedY is not a number; it is treated as missing", index);
            }
            return true;
        }

        // ------------------------------------------------------------------ second pass: links and geometry

        private static void Links(River r, JObject o, Dictionary<string, River> byId, Dictionary<string, LakeRef>? lakes, RiverReport rep, RiverSettings settings)
        {
            string id = r.Id;
            string? srcText = LinkText(Look(o, "source", rep, id), out bool srcNot);
            string? mouthText = LinkText(Look(o, "mouth", rep, id), out bool mouthNot);
            (string kind, string id)? s = srcText == null ? null : RiverLinks.Parse(srcText);
            if (s != null && s.Value.kind != "lake") s = null;
            (string kind, string id)? m = mouthText == null ? null : RiverLinks.Parse(mouthText);
            if (srcNot || (srcText != null && s == null)) rep.Warn(IssueCodes.BadLink, id, "source must be null or \"lake:<id>\"");
            if (mouthNot || (mouthText != null && m == null)) rep.Warn(IssueCodes.BadLink, id, "mouth must be null, \"sea\", \"river:<id>\" or \"lake:<id>\"");
            r.Source = s != null ? srcText : null;
            r.Mouth = m != null ? mouthText : null;
            if (s is ("lake", string sid) && lakes != null && !lakes.ContainsKey(sid))
                rep.Warn(IssueCodes.UnknownLink, id, $"source lake \"{sid}\" is not in lakes.json");
            if (m is ("river", string rid) && !byId.ContainsKey(rid))
                rep.Warn(IssueCodes.UnknownLink, id, $"mouth river \"{rid}\" is not a river of this file");
            else if (m is ("lake", string lid) && lakes != null && !lakes.ContainsKey(lid))
                rep.Warn(IssueCodes.UnknownLink, id, $"mouth lake \"{lid}\" is not in lakes.json");
        }

        private static void Geometry(River r, Dictionary<string, River> byId, Dictionary<string, LakeRef>? lakes, RiverReport rep, RiverSettings settings)
        {
            RiverPoint[] p = r.Points;
            int[] src = r.SourceIndex.Length == p.Length ? r.SourceIndex : new int[p.Length];
            // a sharp turn: the heading changes by more than 120 degrees within less than the point's width; one warning per point, at its original index
            for (int i = 1; i < p.Length - 1; i++)
            {
                double ax = (double)p[i].X - p[i - 1].X, az = (double)p[i].Z - p[i - 1].Z;
                double bx = (double)p[i + 1].X - p[i].X, bz = (double)p[i + 1].Z - p[i].Z;
                double la = Math.Sqrt(ax * ax + az * az), lb = Math.Sqrt(bx * bx + bz * bz);
                if (la <= 0.0 || lb <= 0.0) continue;
                double dot = (ax * bx + az * bz) / (la * lb);
                double w = p[i].HasWidth ? p[i].Width : settings.WidthOf(r.Kind);
                if (dot < -0.5 && Math.Min(la, lb) < w)
                    rep.Warn(IssueCodes.SharpTurn, r.Id, $"the river turns back on itself at point {src[i]} (shorter side {Fmt(Math.Min(la, lb))} m, width {Fmt(w)} m)", src[i]);
            }

            RiverPoint last = p[p.Length - 1];
            double lastW = last.HasWidth ? last.Width : settings.WidthOf(r.Kind);
            var m = RiverLinks.Parse(r.Mouth);
            if (m is ("river", string rid) && byId.TryGetValue(rid, out River? target) && !ReferenceEquals(target, r))
            {
                double d = DistanceToPolyline(last.X, last.Z, target.Points);
                double allowed = 3.0 * lastW + 8.0;
                if (d > allowed) rep.Warn(IssueCodes.MouthFar, r.Id, $"the last point is {Fmt(d)} m from river \"{rid}\"; a mouth should be within {Fmt(allowed)} m (3 x width + 8)", src[p.Length - 1]);
            }
            else if (m is ("lake", string lid) && lakes != null && lakes.TryGetValue(lid, out LakeRef lake))
            {
                double d = Dist(last.X, last.Z, lake.X, lake.Z);
                if (d > 1.35 * lake.Radius) rep.Warn(IssueCodes.MouthFar, r.Id, $"the last point is {Fmt(d)} m from the centre of lake \"{lid}\" (shore {Fmt(1.35 * lake.Radius)} m)", src[p.Length - 1]);
            }
            var s = RiverLinks.Parse(r.Source);
            if (s is ("lake", string sid) && lakes != null && lakes.TryGetValue(sid, out LakeRef lk))
            {
                double d = Dist(p[0].X, p[0].Z, lk.X, lk.Z);
                if (d > 1.35 * lk.Radius) rep.Warn(IssueCodes.SourceFar, r.Id, $"the first point is {Fmt(d)} m from the centre of lake \"{sid}\" (shore {Fmt(1.35 * lk.Radius)} m)", src[0]);
            }
        }

        internal static double Dist(double ax, double az, double bx, double bz)
        {
            double dx = ax - bx, dz = az - bz;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>Distance from a point to the nearest point of a polyline (segments, not vertices).</summary>
        internal static double DistanceToPolyline(double x, double z, RiverPoint[] pts)
        {
            double best = double.MaxValue;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                double ax = pts[i].X, az = pts[i].Z, bx = pts[i + 1].X, bz = pts[i + 1].Z;
                double abx = bx - ax, abz = bz - az, len2 = abx * abx + abz * abz;
                double t = len2 > 0.0 ? ((x - ax) * abx + (z - az) * abz) / len2 : 0.0;
                t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
                double d = Dist(x, z, ax + t * abx, az + t * abz);
                if (d < best) best = d;
            }
            if (pts.Length == 1) best = Dist(x, z, pts[0].X, pts[0].Z);
            return best;
        }

        // ------------------------------------------------------------------ helpers

        internal static bool ValidId(string id)
        {
            if (id.Length < 1 || id.Length > 40) return false;
            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>The property whose name equals <paramref name="name"/> ignoring case; the first in file order wins.</summary>
        private static JToken? Get(JObject o, string name)
        {
            foreach (JProperty p in o.Properties())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
            return null;
        }

        private static string DupText(string key) => $"the key \"{key}\" appears more than once (also in another case); the first one is used";

        /// <summary>Does the object hold a second key that equals <paramref name="name"/> ignoring case? (Two keys spelled exactly alike never reach here: the JSON reader keeps the last one.)</summary>
        private static bool HasDuplicateKey(JObject o, string name)
        {
            int n = 0;
            foreach (JProperty p in o.Properties())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && ++n > 1) return true;
            return false;
        }

        /// <summary><see cref="Get"/>, and a second key in another case gives ONE dup-key warning (first wins), at the moment the key is read, so the order of the issues follows the reading order.</summary>
        private static JToken? Look(JObject o, string name, RiverReport rep, string river, int point = -1)
        {
            if (HasDuplicateKey(o, name)) rep.Warn(IssueCodes.DupKey, river, DupText(name), point);
            return Get(o, name);
        }

        internal static bool TryNum(JToken? t, out double v)
        {
            v = 0.0;
            if (t == null) return false;
            if (t.Type != JTokenType.Integer && t.Type != JTokenType.Float) return false;
            try { v = t.Value<double>(); }
            catch (Exception) { return false; }
            return !(double.IsNaN(v) || double.IsInfinity(v));
        }

        /// <summary>A float limit as the double the file author meant (0.2f is 0.20000000298 as a double, and a file that says 0.2 is exactly on the limit, not below it).</summary>
        private static double Lim(float limit) => (double)(decimal)limit;

        private static string Fmt(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ writing

        /// <summary>
        /// The canonical text of a rivers.json: Version, Settings (every key), Rivers; each key once, in a fixed order, the case of WATER-DESIGN 4.1. A river lists
        /// <c>enabled</c>, <c>depth</c> and <c>clear</c> only when they differ from the default; a point lists <c>width</c> / <c>bedY</c> only when given.
        /// Above <see cref="CompactAbove"/> points in all the points are written as arrays [x, z, width, bedY] (trailing items left out, null for a gap).
        /// </summary>
        public static string ToJson(IReadOnlyList<River> rivers, RiverSettings settings)
        {
            int total = 0;
            foreach (River r in rivers) total += r.Points.Length;
            bool compact = total > CompactAbove;
            var sb = new StringBuilder(256 + total * (compact ? 28 : 56));
            sb.Append("{\n  \"Version\": 1,\n  \"Settings\": {\n");
            sb.Append("    \"RiverDepth\": ").Append(F(settings.RiverDepth)).Append(",\n");
            sb.Append("    \"RiverWidth\": ").Append(F(settings.RiverWidth)).Append(",\n");
            sb.Append("    \"StreamWidth\": ").Append(F(settings.StreamWidth)).Append(",\n");
            sb.Append("    \"RiverBankRun\": ").Append(F(settings.RiverBankRun)).Append(",\n");
            sb.Append("    \"StreamBankRun\": ").Append(F(settings.StreamBankRun)).Append(",\n");
            sb.Append("    \"StreamDepth\": ").Append(F(settings.StreamDepth)).Append(",\n");
            sb.Append("    \"FallSlope\": ").Append(F(settings.FallSlope)).Append(",\n");
            sb.Append("    \"MaxCut\": ").Append(F(settings.MaxCut)).Append(",\n");
            sb.Append("    \"ClearBeds\": ").Append(settings.ClearBeds ? "true" : "false").Append(",\n");
            sb.Append("    \"BedShore\": ").Append(F(settings.BedShore)).Append(",\n");
            sb.Append("    \"MapRivers\": ").Append(settings.MapRivers ? "true" : "false").Append("\n");
            sb.Append("  },\n  \"Rivers\": [");
            for (int ri = 0; ri < rivers.Count; ri++)
            {
                River r = rivers[ri];
                sb.Append(ri == 0 ? "\n" : ",\n");
                sb.Append("    {\n");
                sb.Append("      \"id\": ").Append(Q(r.Id)).Append(",\n");
                sb.Append("      \"name\": ").Append(Q(r.Name)).Append(",\n");
                sb.Append("      \"kind\": ").Append(r.Kind == RiverKind.River ? "\"river\"" : "\"stream\"").Append(",\n");
                sb.Append("      \"source\": ").Append(r.Source == null ? "null" : Q(r.Source)).Append(",\n");
                sb.Append("      \"mouth\": ").Append(r.Mouth == null ? "null" : Q(r.Mouth)).Append(",\n");
                if (!r.Enabled) sb.Append("      \"enabled\": false,\n");
                if (r.HasDepth) sb.Append("      \"depth\": ").Append(F(r.Depth)).Append(",\n");
                if (r.HasClear) sb.Append("      \"clear\": ").Append(F(r.Clear)).Append(",\n");
                sb.Append("      \"points\": [");
                for (int i = 0; i < r.Points.Length; i++)
                {
                    RiverPoint p = r.Points[i];
                    sb.Append(i == 0 ? "\n        " : ",\n        ");
                    if (compact)
                    {
                        sb.Append('[').Append(F(p.X)).Append(", ").Append(F(p.Z));
                        if (p.HasBed) sb.Append(", ").Append(p.HasWidth ? F(p.Width) : "null").Append(", ").Append(F(p.BedY));
                        else if (p.HasWidth) sb.Append(", ").Append(F(p.Width));
                        sb.Append(']');
                    }
                    else
                    {
                        sb.Append("{ \"x\": ").Append(F(p.X)).Append(", \"z\": ").Append(F(p.Z));
                        if (p.HasWidth) sb.Append(", \"width\": ").Append(F(p.Width));
                        if (p.HasBed) sb.Append(", \"bedY\": ").Append(F(p.BedY));
                        sb.Append(" }");
                    }
                }
                sb.Append("\n      ]\n    }");
            }
            sb.Append(rivers.Count == 0 ? "]\n}\n" : "\n  ]\n}\n");
            return sb.ToString();
        }

        private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        private static string Q(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
