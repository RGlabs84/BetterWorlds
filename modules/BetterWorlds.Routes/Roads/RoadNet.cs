// New for BetterWorlds (ROADS-DESIGN 3.2.1). roads.json: the roads that are part of world generation.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Routes.Core;
using Newtonsoft.Json;
using UnityEngine;

namespace BetterWorlds.Routes.Roads;

/// <summary>Every limit of <c>roads.json</c>, in one place (the importers and the Studio keep to them too).</summary>
public static class RoadLimits
{
    public const int Format = 1;
    public const int MaxRoads = 8192;
    public const int MaxPointsPerRoad = 65536;
    public const int MaxTotalPoints = 1_000_000;
    public const int MaxWaypointsPerRoad = 65536;
    public const int MaxIdLength = 64, MaxNameLength = 128, MaxGroupLength = 64, MaxColorLength = 16;
    public const float MinWidth = 1f, MaxWidth = 40f, DefaultWidth = 4f;
    public const float MinMargin = 0f, MaxMargin = 16f, DefaultMargin = 1.5f;
    public const float MinGrade = 0f, MaxGrade = 2f, DefaultGrade = 0.2f;
    public const float MinY = RouteConfig.MinY, MaxY = RouteConfig.MaxY;
    /// <summary>Same as <c>RouteConfig.WorldLimit</c>: x / z reach at least this far from the centre, or the world's total radius when that is larger.</summary>
    public static float PositionLimit(float totalRadius) => RouteConfig.PositionLimit(totalRadius);
}

/// <summary>One road of <c>roads.json</c>. A superset of <see cref="RoutePath"/> (the same member names and meanings), so a road can move between <c>routes.json</c> and <c>roads.json</c> without renaming anything.</summary>
[Serializable]
public sealed class RoadDef
{
    public string Id = "";
    public string Name = "";
    /// <summary>Free tag the Studio filters and folds by ("uo-road", a town name). Not used by the game.</summary>
    public string Group = "";

    [JsonConverter(typeof(RoadStyleConverter))]
    public RoadStyle Style = RoadStyle.PavedStone;
    public float Width = RoadLimits.DefaultWidth;
    public bool Enabled = true;

    /// <summary>Keep trees, rocks, bushes and pickables off the road (and <see cref="ClearMargin"/> past its edge) when a zone is generated.</summary>
    public bool Clear = true;
    /// <summary>Metres past the edge that stay clear.</summary>
    public float ClearMargin = RoadLimits.DefaultMargin;
    /// <summary>Cells whose natural ground is not more than 0.2 m above the water get no paint (a road never builds a causeway of paint).</summary>
    public bool DryOnly = true;
    /// <summary>Also write an earthwork (road bed and shoulder) into the generated ground. False = paint and clear only.</summary>
    public bool Carve = false;
    /// <summary>Steepest allowed road grade for a carved road (rise over run). 0 = no limit.</summary>
    public float MaxGrade = RoadLimits.DefaultGrade;

    /// <summary>Flat <c>[x, z, x, z, ...]</c> in world metres (the form of valtima-routes.json's <c>pts</c>). Every height snaps to the terrain.</summary>
    [JsonConverter(typeof(FlatNumberListConverter))]
    public List<float> Points = new List<float>();

    /// <summary>Points with an explicit height (absolute Valheim Y, sea level 30; y &lt;= 0 or missing snaps to the terrain). When both lists are present this one is used.</summary>
    public List<Vector3> Waypoints = new List<Vector3>();

    // ---- members of RoutePath that the Studio's tab keeps (so a road moves to routes.json and back unchanged)
    public string ColorHex = "#fbbf24";
    public bool AutoBridges = true;
    public string StartPointName = "";
    public Vector3 StartPoint;
    public string EndPointName = "";
    public Vector3 EndPoint;

    // PointA / PointB are the aliases routes.json accepts for the ends: read only, never written.
    [JsonProperty("PointA")] private Vector3 PointA { set => StartPoint = value; }
    [JsonProperty("PointB")] private Vector3 PointB { set => EndPoint = value; }

    /// <summary>The paint this road gives (see <see cref="RoadShape.PaintCodeOf"/>).</summary>
    [JsonIgnore] public byte PaintCode => RoadShape.PaintCodeOf(Style);

    /// <summary>Number of points the road has (waypoints win over flat points; endpoints alone count as two).</summary>
    [JsonIgnore]
    public int PointCount
    {
        get
        {
            if (Waypoints != null && Waypoints.Count > 0) return Waypoints.Count;
            if (Points != null && Points.Count >= 2) return Points.Count / 2;
            return HasEnds ? 2 : 0;
        }
    }

    [JsonIgnore] private bool HasEnds => (StartPoint.x != 0f || StartPoint.z != 0f) && (EndPoint.x != 0f || EndPoint.z != 0f);

    /// <summary>The road's line as waypoints: its waypoints, or its flat points with y = 0 (snap), or the two ends. Empty when it has none.</summary>
    public List<Vector3> EffectiveWaypoints()
    {
        var list = new List<Vector3>();
        if (Waypoints != null && Waypoints.Count > 0)
        {
            list.AddRange(Waypoints);
            return list;
        }
        if (Points != null && Points.Count >= 2)
        {
            for (int i = 0; i + 1 < Points.Count; i += 2) list.Add(new Vector3(Points[i], 0f, Points[i + 1]));
            return list;
        }
        if (HasEnds)
        {
            list.Add(new Vector3(StartPoint.x, StartPoint.y, StartPoint.z));
            list.Add(new Vector3(EndPoint.x, EndPoint.y, EndPoint.z));
        }
        return list;
    }

    /// <summary>Length of the line in metres (flat distance).</summary>
    public double LengthMetres()
    {
        double sum = 0;
        List<Vector3> wp = EffectiveWaypoints();
        for (int i = 0; i + 1 < wp.Count; i++)
        {
            double dx = (double)wp[i + 1].x - wp[i].x, dz = (double)wp[i + 1].z - wp[i].z;
            sum += Math.Sqrt(dx * dx + dz * dz);
        }
        return sum;
    }

    /// <summary>A signature of everything that decides what the road does in the world (not its name, group or colour): two roads with the same one change the ground the same way.</summary>
    public string Signature()
    {
        var sb = new StringBuilder(64);
        var ci = CultureInfo.InvariantCulture;
        sb.Append(Enabled ? 'E' : 'e').Append((int)Style).Append('|').Append(Width.ToString("R", ci)).Append('|').Append(Clear ? 'C' : 'c').Append(ClearMargin.ToString("R", ci))
          .Append(DryOnly ? 'D' : 'd').Append(Carve ? 'K' : 'k').Append(MaxGrade.ToString("R", ci));
        foreach (Vector3 w in EffectiveWaypoints()) sb.Append('|').Append(w.x.ToString("R", ci)).Append(',').Append(w.y.ToString("R", ci)).Append(',').Append(w.z.ToString("R", ci));
        unchecked
        {
            uint h = 2166136261u;
            for (int i = 0; i < sb.Length; i++) h = (h ^ sb[i]) * 16777619u;
            return h.ToString("X8", ci);
        }
    }

    public RoadDef Clone()
    {
        var c = (RoadDef)MemberwiseClone();
        c.Points = new List<float>(Points ?? new List<float>());
        c.Waypoints = new List<Vector3>(Waypoints ?? new List<Vector3>());
        return c;
    }

    // ---- conversion to and from the on-load engine's route

    /// <summary>The road as a <see cref="RoutePath"/> (for <c>routes.json</c> and the Studio's editor). Clear / carve / dry options have no place there and are dropped.</summary>
    public RoutePath ToRoute()
    {
        return new RoutePath
        {
            Id = Id,
            Name = Name,
            Style = Style,
            Width = Width,
            MaxGrade = MaxGrade,
            AutoBridges = AutoBridges,
            Enabled = Enabled,
            ColorHex = string.IsNullOrEmpty(ColorHex) ? "#fbbf24" : ColorHex,
            StartPointName = StartPointName,
            StartPoint = StartPoint,
            EndPointName = EndPointName,
            EndPoint = EndPoint,
            Waypoints = EffectiveWaypoints(),
        };
    }

    /// <summary>A route as a road that builds into world generation: <c>Carve</c> and <c>Clear</c> on (a promoted route keeps doing what it did), <c>DryOnly</c> off (the on-load engine paints wherever it carves).</summary>
    public static RoadDef FromRoute(RoutePath r, bool carve = true)
    {
        return new RoadDef
        {
            Id = r.Id,
            Name = r.Name,
            Style = r.Style,
            Width = r.Width,
            MaxGrade = r.MaxGrade,
            AutoBridges = r.AutoBridges,
            Enabled = r.Enabled,
            ColorHex = r.ColorHex,
            StartPointName = r.StartPointName == "Origin POI" ? "" : r.StartPointName,      // RoutePath's placeholders for a name nobody gave
            StartPoint = r.StartPoint,
            EndPointName = r.EndPointName == "Destination POI" ? "" : r.EndPointName,
            EndPoint = r.EndPoint,
            Waypoints = new List<Vector3>(r.Waypoints ?? new List<Vector3>()),
            Clear = true,
            Carve = carve,
            DryOnly = false,
        };
    }
}

/// <summary>What <c>Sanitize</c> did, for the log line and the importers' reports.</summary>
public sealed class RoadNetReport
{
    public int Changed, Dropped;
    public bool BothLists;
    public bool NewerFormat;
    public override string ToString() => $"{Changed} value(s) clamped into their allowed range, {Dropped} entr{(Dropped == 1 ? "y" : "ies")} dropped" + (BothLists ? ", Waypoints used where a road also had Points" : "");
}

/// <summary><c>roads.json</c>: <c>{ "Format": 1, "PaintMapClears": false, "Roads": [ ... ] }</c>.</summary>
[Serializable]
public sealed class RoadNet
{
    public int Format = RoadLimits.Format;
    /// <summary>Reserved (phase 3): vegetation is also kept off wherever the paint map has dirt or paving.</summary>
    public bool PaintMapClears = false;
    public List<RoadDef> Roads = new List<RoadDef>();

    public const string FileName = "roads.json";

    /// <summary>The canonical text of the file (see <see cref="RoadNetWriter"/>): the same bytes for the same roads on every machine, and the same as the CLI importers write.</summary>
    public string ToJson() => RoadNetWriter.Write(this);

    /// <summary>Parses roads.json. Returns false (nothing changed by the caller) on a malformed file; never returns an empty stand-in for a bad one.</summary>
    public static bool TryParse(string? json, out RoadNet? net, out string? error, out RoadNetReport report, float totalRadius = -1f)
    {
        report = new RoadNetReport();
        net = null;
        if (!BetterJson.TryDeserialize(json, out RoadNet? parsed, out error) || parsed == null) return false;
        net = parsed;
        net.Sanitize(report, totalRadius > 0f ? totalRadius : WorldSize.Current.TotalRadius);
        return true;
    }

    /// <summary>Clamps every number, caps every list and string, drops points that are not numbers, makes the ids unique and total.</summary>
    public RoadNetReport Sanitize(float totalRadius) => Sanitize(new RoadNetReport(), totalRadius);

    public RoadNetReport Sanitize(RoadNetReport report, float totalRadius)
    {
        float limit = RoadLimits.PositionLimit(totalRadius);
        if (Format > RoadLimits.Format) report.NewerFormat = true;
        Roads ??= new List<RoadDef>();
        int before = Roads.Count;
        Roads.RemoveAll(r => r == null);
        report.Dropped += before - Roads.Count;
        if (Roads.Count > RoadLimits.MaxRoads)
        {
            report.Dropped += Roads.Count - RoadLimits.MaxRoads;
            Roads.RemoveRange(RoadLimits.MaxRoads, Roads.Count - RoadLimits.MaxRoads);
        }

        int budget = RoadLimits.MaxTotalPoints;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int ri = 0; ri < Roads.Count; ri++)
        {
            RoadDef r = Roads[ri];
            int c = 0;
            r.Id = r.Id ?? "";
            if (string.IsNullOrWhiteSpace(r.Id)) { r.Id = "road-" + (ri + 1).ToString(CultureInfo.InvariantCulture); c++; }
            if (r.Id.Length > RoadLimits.MaxIdLength) { r.Id = r.Id.Substring(0, RoadLimits.MaxIdLength); c++; }
            if (!ids.Add(r.Id))
            {
                string baseId = r.Id.Length > RoadLimits.MaxIdLength - 6 ? r.Id.Substring(0, RoadLimits.MaxIdLength - 6) : r.Id;
                int n = 2;
                string candidate;
                do { candidate = baseId + "-" + n.ToString(CultureInfo.InvariantCulture); n++; } while (!ids.Add(candidate));
                r.Id = candidate;
                c++;
            }
            r.Name = Str(r.Name, RoadLimits.MaxNameLength, ref c);
            r.Group = Str(r.Group, RoadLimits.MaxGroupLength, ref c);
            r.ColorHex = Str(r.ColorHex, RoadLimits.MaxColorLength, ref c);
            r.StartPointName = Str(r.StartPointName, RoadLimits.MaxNameLength, ref c);
            r.EndPointName = Str(r.EndPointName, RoadLimits.MaxNameLength, ref c);
            if (!Enum.IsDefined(typeof(RoadStyle), r.Style)) { r.Style = RoadStyle.PavedStone; c++; }
            if (!(r.Width > 0.5f)) { r.Width = RoadLimits.DefaultWidth; c++; }            // also catches NaN
            r.Width = Cl(r.Width, RoadLimits.MinWidth, RoadLimits.MaxWidth, RoadLimits.DefaultWidth, ref c);
            r.ClearMargin = Cl(r.ClearMargin, RoadLimits.MinMargin, RoadLimits.MaxMargin, RoadLimits.DefaultMargin, ref c);
            r.MaxGrade = Cl(r.MaxGrade, RoadLimits.MinGrade, RoadLimits.MaxGrade, RoadLimits.DefaultGrade, ref c);
            r.StartPoint = Pt(r.StartPoint, limit, ref c);
            r.EndPoint = Pt(r.EndPoint, limit, ref c);

            // flat points: whole pairs of finite numbers, inside the world
            r.Points ??= new List<float>();
            if (r.Points.Count % 2 == 1) { r.Points.RemoveAt(r.Points.Count - 1); report.Dropped++; }
            for (int i = r.Points.Count - 2; i >= 0; i -= 2)
            {
                float x = r.Points[i], z = r.Points[i + 1];
                if (!F(x) || !F(z)) { r.Points.RemoveRange(i, 2); report.Dropped++; continue; }
                float cx = Cl(x, -limit, limit, 0f, ref c), cz = Cl(z, -limit, limit, 0f, ref c);
                r.Points[i] = cx; r.Points[i + 1] = cz;
            }
            if (r.Points.Count / 2 > RoadLimits.MaxPointsPerRoad)
            {
                report.Dropped += r.Points.Count / 2 - RoadLimits.MaxPointsPerRoad;
                r.Points.RemoveRange(RoadLimits.MaxPointsPerRoad * 2, r.Points.Count - RoadLimits.MaxPointsPerRoad * 2);
            }

            r.Waypoints ??= new List<Vector3>();
            for (int k = r.Waypoints.Count - 1; k >= 0; k--)
            {
                Vector3 w = r.Waypoints[k];
                if (!F(w.x) || !F(w.z)) { r.Waypoints.RemoveAt(k); report.Dropped++; continue; }
                r.Waypoints[k] = Pt(w, limit, ref c);
            }
            if (r.Waypoints.Count > RoadLimits.MaxWaypointsPerRoad)
            {
                report.Dropped += r.Waypoints.Count - RoadLimits.MaxWaypointsPerRoad;
                r.Waypoints.RemoveRange(RoadLimits.MaxWaypointsPerRoad, r.Waypoints.Count - RoadLimits.MaxWaypointsPerRoad);
            }
            if (r.Waypoints.Count > 0 && r.Points.Count > 0)
            {
                // "If both are present Waypoints is used and Points is ignored": drop the points so the file means one thing
                r.Points.Clear();
                report.BothLists = true;
            }
            report.Changed += c;

            // the whole file's point budget: a road that does not fit is dropped, with everything after it
            int count = r.PointCount;
            if (count > budget)
            {
                report.Dropped += Roads.Count - ri;
                Roads.RemoveRange(ri, Roads.Count - ri);
                break;
            }
            budget -= count;
        }
        return report;
    }

    private static bool F(float v) => !(float.IsNaN(v) || float.IsInfinity(v));

    private static string Str(string? v, int max, ref int c)
    {
        if (v == null) return "";
        if (v.Length <= max) return v;
        c++;
        return v.Substring(0, max);
    }

    private static float Cl(float v, float lo, float hi, float fallback, ref int c)
    {
        float r = !F(v) ? fallback : (v < lo ? lo : (v > hi ? hi : v));
        if (!(r == v)) c++;
        return r;
    }

    private static Vector3 Pt(Vector3 v, float limit, ref int c)
    {
        float x = Cl(v.x, -limit, limit, 0f, ref c);
        float z = Cl(v.z, -limit, limit, 0f, ref c);
        float y = Cl(v.y, RoadLimits.MinY, RoadLimits.MaxY, 0f, ref c);
        return (x == v.x && y == v.y && z == v.z) ? v : new Vector3(x, y, z);
    }

    // ------------------------------------------------------------------------------------------------------------ queries over the net

    public int TotalPoints()
    {
        int n = 0;
        foreach (RoadDef r in Roads) n += r.PointCount;
        return n;
    }

    public double TotalLengthMetres()
    {
        double sum = 0;
        foreach (RoadDef r in Roads) if (r.Enabled) sum += r.LengthMetres();
        return sum;
    }

    public RoadDef? Find(string id)
    {
        foreach (RoadDef r in Roads)
            if (string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) return r;
        return null;
    }

    public RoadNet Clone()
    {
        var c = new RoadNet { Format = Format, PaintMapClears = PaintMapClears };
        foreach (RoadDef r in Roads) c.Roads.Add(r.Clone());
        return c;
    }

    /// <summary>The ids of the roads of <paramref name="a"/> and <paramref name="b"/> that differ (added, removed or changed), for the design-mode area.</summary>
    public static List<string> ChangedIds(RoadNet? a, RoadNet? b)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changed = new List<string>();
        if (a != null) foreach (RoadDef r in a.Roads) map[r.Id] = r.Signature();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (b != null)
            foreach (RoadDef r in b.Roads)
            {
                seen.Add(r.Id);
                if (!map.TryGetValue(r.Id, out string? sig) || sig != r.Signature()) changed.Add(r.Id);
            }
        foreach (string id in map.Keys) if (!seen.Contains(id)) changed.Add(id);
        return changed;
    }
}

/// <summary>Reads <c>Style</c> as a number or as its name (<c>"PavedStone"</c>); writes the number, as routes.json does.</summary>
internal sealed class RoadStyleConverter : JsonConverter
{
    public override bool CanConvert(Type objectType) => objectType == typeof(RoadStyle);

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer) => writer.WriteValue((int)(value ?? RoadStyle.PavedStone));

    public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        switch (reader.TokenType)
        {
            case JsonToken.Integer:
                return (RoadStyle)Convert.ToInt32(reader.Value, CultureInfo.InvariantCulture);
            case JsonToken.Float:
                return (RoadStyle)(int)Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture);
            case JsonToken.String:
                {
                    string s = (reader.Value as string ?? "").Trim();
                    if (Enum.TryParse(s, true, out RoadStyle named)) return named;
                    if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return (RoadStyle)n;
                    return RoadStyle.PavedStone;
                }
            default:
                return RoadStyle.PavedStone;
        }
    }
}

/// <summary>A list of numbers written on ONE line (<c>[x, z, x, z, ...]</c>): a road is thousands of them, and indented output would put each on its own line.</summary>
internal sealed class FlatNumberListConverter : JsonConverter
{
    public override bool CanConvert(Type objectType) => objectType == typeof(List<float>);

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        var list = value as List<float>;
        if (list == null || list.Count == 0) { writer.WriteRawValue("[]"); return; }
        var sb = new StringBuilder(list.Count * 9 + 2);
        sb.Append('[');
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(',').Append(' ');
            float v = list[i];
            if (float.IsNaN(v) || float.IsInfinity(v)) { sb.Append('0'); continue; }
            sb.Append(Math.Round((double)v, 2).ToString("0.##", CultureInfo.InvariantCulture));
        }
        sb.Append(']');
        writer.WriteRawValue(sb.ToString());
    }

    public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        var list = new List<float>();
        if (reader.TokenType == JsonToken.Null) return list;
        if (reader.TokenType != JsonToken.StartArray) { reader.Skip(); return list; }
        while (reader.Read())
        {
            if (reader.TokenType == JsonToken.EndArray) break;
            switch (reader.TokenType)
            {
                case JsonToken.Integer:
                case JsonToken.Float:
                    list.Add((float)Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture));
                    break;
                case JsonToken.StartArray:
                case JsonToken.StartObject:
                    reader.Skip();
                    list.Add(float.NaN);
                    break;
                default:
                    list.Add(float.NaN);
                    break;
            }
        }
        return list;
    }
}


/// <summary>
/// Writes <c>roads.json</c> in ONE canonical form, by hand (not through a serializer), so that the game, the Studio and the command-line importers produce the same bytes for the same roads:
/// two-space indent, the members in the fixed order below, <c>"Group"</c>, the point lists and the Studio's extras only when they have something to say, flat points on one line with up to two
/// decimals, widths, margins and grades to three decimals with at least one (4.0), a newline at the end.
/// </summary>
public static class RoadNetWriter
{
    public static string Write(RoadNet net)
    {
        var sb = new StringBuilder(256 + net.Roads.Count * 512);
        sb.Append("{\n");
        sb.Append("  \"Format\": ").Append(net.Format.ToString(CultureInfo.InvariantCulture)).Append(",\n");
        sb.Append("  \"PaintMapClears\": ").Append(net.PaintMapClears ? "true" : "false").Append(",\n");
        if (net.Roads.Count == 0)
        {
            sb.Append("  \"Roads\": []\n}\n");
            return sb.ToString();
        }
        sb.Append("  \"Roads\": [\n");
        for (int i = 0; i < net.Roads.Count; i++)
        {
            WriteRoad(sb, net.Roads[i]);
            sb.Append(i + 1 < net.Roads.Count ? ",\n" : "\n");
        }
        sb.Append("  ]\n}\n");
        return sb.ToString();
    }

    private static void WriteRoad(StringBuilder sb, RoadDef r)
    {
        var members = new List<string>(20);
        members.Add("\"Id\": " + Q(r.Id));
        members.Add("\"Name\": " + Q(r.Name));
        if (!string.IsNullOrEmpty(r.Group)) members.Add("\"Group\": " + Q(r.Group));
        members.Add("\"Style\": " + ((int)r.Style).ToString(CultureInfo.InvariantCulture));
        members.Add("\"Width\": " + F(r.Width));
        members.Add("\"Enabled\": " + B(r.Enabled));
        members.Add("\"Clear\": " + B(r.Clear));
        members.Add("\"ClearMargin\": " + F(r.ClearMargin));
        members.Add("\"DryOnly\": " + B(r.DryOnly));
        members.Add("\"Carve\": " + B(r.Carve));
        members.Add("\"MaxGrade\": " + F(r.MaxGrade));
        if (!string.IsNullOrEmpty(r.ColorHex) && r.ColorHex != "#fbbf24") members.Add("\"ColorHex\": " + Q(r.ColorHex));
        if (!r.AutoBridges) members.Add("\"AutoBridges\": false");
        if (!string.IsNullOrEmpty(r.StartPointName)) members.Add("\"StartPointName\": " + Q(r.StartPointName));
        if (r.StartPoint != Vector3.zero) members.Add("\"StartPoint\": " + V(r.StartPoint));
        if (!string.IsNullOrEmpty(r.EndPointName)) members.Add("\"EndPointName\": " + Q(r.EndPointName));
        if (r.EndPoint != Vector3.zero) members.Add("\"EndPoint\": " + V(r.EndPoint));
        if (r.Waypoints != null && r.Waypoints.Count > 0)
        {
            var w = new StringBuilder();
            w.Append("\"Waypoints\": [");
            for (int i = 0; i < r.Waypoints.Count; i++)
            {
                if (i > 0) w.Append(", ");
                w.Append(V(r.Waypoints[i]));
            }
            w.Append(']');
            members.Add(w.ToString());
        }
        if (r.Points != null && r.Points.Count > 0)
        {
            var p = new StringBuilder(r.Points.Count * 9 + 16);
            p.Append("\"Points\": [");
            for (int i = 0; i < r.Points.Count; i++)
            {
                if (i > 0) p.Append(", ");
                p.Append(Coord(r.Points[i]));
            }
            p.Append(']');
            members.Add(p.ToString());
        }
        sb.Append("    {\n");
        for (int i = 0; i < members.Count; i++)
            sb.Append("      ").Append(members[i]).Append(i + 1 < members.Count ? ",\n" : "\n");
        sb.Append("    }");
    }

    private static string B(bool v) => v ? "true" : "false";

    /// <summary>A width, margin or grade: rounded to three decimals, at least one ("4.0", "1.5", "0.2", "0.125"); the same text on every runtime (the CLI importers write it too).</summary>
    internal static string F(float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) return "0.0";
        double r = Math.Round((double)v, 3);
        if (r == 0) return "0.0";
        return r.ToString("0.0##", CultureInfo.InvariantCulture);
    }

    /// <summary>A coordinate: rounded to 0.01 m, trailing zeros dropped ("12", "12.5", "12.25"); never "-0".</summary>
    internal static string Coord(float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) return "0";
        double r = Math.Round((double)v, 2);
        if (r == 0) return "0";
        return r.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string V(Vector3 v) => "{ \"x\": " + Coord(v.x) + ", \"y\": " + Coord(v.y) + ", \"z\": " + Coord(v.z) + " }";

    /// <summary>A JSON string: quotes, backslashes and control characters escaped; everything else as it is.</summary>
    internal static string Q(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "\"\"";
        var sb = new StringBuilder(s!.Length + 2);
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
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20 || c == 0x7f) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
