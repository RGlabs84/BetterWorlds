// New for BetterWorlds (ROADS-DESIGN 3.2.2). Turns the road data VALtima and the Studio already have into roads.json. The Python importers in tools/route-builder/route_cli.py write the same bytes.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Routes.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Routes.Roads;

/// <summary>How UO's inter-town roads become roads (the user's decision, 2026-10-18: PAVED, 4 m wide, a 1.5 m tree-free margin, dry ground only).</summary>
public sealed class UoImportOptions
{
    /// <summary>Also import the 277 town streets. Off: the bake layer paves a town's own streets.</summary>
    public bool Streets = false;
    public RoadStyle RoadStyle = RoadStyle.PavedStone;
    public float RoadWidth = 4f;
    public float RoadClearMargin = 1.5f;
    public bool RoadDryOnly = true;
    public RoadStyle StreetStyle = RoadStyle.PavedStone;
    public float StreetWidth = 3f;
}

public sealed class RoadImportReport
{
    public string Source = "";
    public int Roads, Streets, Skipped;
    public double Metres;
    public int Points;
    public readonly List<string> Notes = new List<string>();

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Source).Append(": ").Append(Roads).Append(Roads == 1 ? " road" : " roads");
        if (Streets > 0) sb.Append(", ").Append(Streets).Append(" streets");
        sb.Append(", ").Append((Metres / 1000.0).ToString("N1", CultureInfo.InvariantCulture)).Append(" km, ").Append(Points.ToString("N0", CultureInfo.InvariantCulture)).Append(" points");
        if (Skipped > 0) sb.Append("; ").Append(Skipped).Append(" skipped");
        foreach (string n in Notes) sb.Append("; ").Append(n);
        return sb.ToString();
    }
}

public static class RoadImport
{
    public const int MaxFileBytes = 64 * 1024 * 1024;

    /// <summary>What a file is, by its members: "uo" (valtima-routes.json), "valtima" (valtima-roads.json), "routes" (routes.json), "roads" (roads.json), or "" when it is none of them.</summary>
    public static string Detect(string json)
    {
        try
        {
            if (!(JToken.Parse(json) is JObject o)) return "";
            if (o["nodes"] is JArray && o["edges"] is JArray) return "uo";
            if (o["roads"] is JArray r && r.Count > 0 && r[0] is JObject r0 && r0["line_every_20m"] != null) return "valtima";
            if (o["Routes"] is JArray) return "routes";
            if (o["Roads"] is JArray) return "roads";
            return "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Reads a file with the size cap (a missing file or a huge one is an error text, not an exception).</summary>
    public static bool TryReadFile(string path, out string text, out string error)
    {
        text = ""; error = "";
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { error = "file not found: " + path; return false; }
            if (fi.Length > MaxFileBytes) { error = $"file is over {MaxFileBytes / (1024 * 1024)} MiB: " + path; return false; }
            text = File.ReadAllText(path, Encoding.UTF8);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // ------------------------------------------------------------------------------------------------------------ valtima-routes.json

    /// <summary>
    /// VALtima's UO road map (<c>Uo2Routes assemble</c>): each edge of kind <c>road</c> becomes a road (id <c>uo:a&gt;b</c>, group <c>uo-road</c>, <c>Points</c> = its <c>pts</c>); edges of kind <c>street</c> only with
    /// <see cref="UoImportOptions.Streets"/> (group = the town). Returns null with the reason in <paramref name="report"/>.Notes when the file is not that.
    /// </summary>
    public static RoadNet? FromUoRoutes(string json, UoImportOptions? options, out RoadImportReport report)
    {
        UoImportOptions o = options ?? new UoImportOptions();
        report = new RoadImportReport { Source = "valtima-routes.json" };
        JObject root;
        try { root = JObject.Parse(json); }
        catch (Exception ex) { report.Notes.Add("not valid JSON: " + ex.Message); return null; }
        if (!(root["edges"] is JArray edges) || !(root["nodes"] is JArray nodes)) { report.Notes.Add("no nodes / edges: this is not a valtima-routes.json"); return null; }

        var townOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JToken n in nodes)
        {
            string id = (string?)n["id"] ?? "";
            if (id.Length > 0) townOf[id] = (string?)n["town"] ?? "";
        }

        var net = new RoadNet();
        foreach (JToken e in edges)
        {
            string kind = (string?)e["kind"] ?? "";
            bool street = kind == "street";
            if (kind != "road" && !street) { report.Skipped++; continue; }
            if (street && !o.Streets) continue;
            string a = (string?)e["a"] ?? "", b = (string?)e["b"] ?? "";
            if (!(e["pts"] is JArray pts) || pts.Count < 4) { report.Skipped++; continue; }

            var road = new RoadDef
            {
                Id = "uo:" + a + ">" + b,
                Style = street ? o.StreetStyle : o.RoadStyle,
                Width = street ? o.StreetWidth : o.RoadWidth,
                Enabled = true,
                Clear = true,
                ClearMargin = street ? RoadLimits.DefaultMargin : o.RoadClearMargin,
                DryOnly = street ? true : o.RoadDryOnly,
                Carve = false,
                MaxGrade = RoadLimits.DefaultGrade,
            };
            townOf.TryGetValue(a, out string? ta);
            townOf.TryGetValue(b, out string? tb);
            ta ??= ""; tb ??= "";
            road.Name = street ? Cap(ta) + " street " + a + " - " + b : (ta == tb ? Cap(ta) + " road" : Cap(ta) + " to " + Cap(tb));
            road.Group = street ? ta : "uo-road";
            int count = pts.Count - (pts.Count % 2);
            for (int i = 0; i < count; i++) road.Points.Add((float)(double)pts[i]);
            net.Roads.Add(road);
            if (street) report.Streets++; else report.Roads++;
            report.Metres += road.LengthMetres();
            report.Points += count / 2;
        }
        if (!o.Streets) report.Notes.Add("town streets left out (the bake layer paves them; --streets imports them)");
        return net;
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

    // ------------------------------------------------------------------------------------------------------------ valtima-roads.json

    /// <summary>
    /// VALtima's start-island dock roads (<c>valtima-roads.json</c>): <c>line_every_20m</c> becomes <c>Points</c>, 3 m of dirt with a 1.5 m margin, as VALtima paints them. APPROXIMATE: the compile
    /// smoothed and resampled the line at 2 m, and this keeps every tenth point; the exact paint is in <c>placements.bcp</c>.
    /// </summary>
    public static RoadNet? FromValtimaRoads(string json, out RoadImportReport report)
    {
        report = new RoadImportReport { Source = "valtima-roads.json" };
        JObject root;
        try { root = JObject.Parse(json); }
        catch (Exception ex) { report.Notes.Add("not valid JSON: " + ex.Message); return null; }
        if (!(root["roads"] is JArray roads)) { report.Notes.Add("no roads: this is not a valtima-roads.json"); return null; }
        var net = new RoadNet();
        foreach (JToken r in roads)
        {
            string name = (string?)r["name"] ?? "";
            if (!(r["line_every_20m"] is JArray line) || line.Count < 2) { report.Skipped++; continue; }
            var road = new RoadDef
            {
                Id = "valtima-dock:" + Slug(name),
                Name = name,
                Group = "valtima-dock",
                Style = RoadStyle.DirtTrail,
                Width = 3f,
                Clear = true,
                ClearMargin = RoadLimits.DefaultMargin,
                DryOnly = true,
                Carve = false,
                MaxGrade = RoadLimits.DefaultGrade,
            };
            foreach (JToken p in line)
            {
                if (!(p is JArray xy) || xy.Count < 2) continue;
                road.Points.Add((float)(double)xy[0]);
                road.Points.Add((float)(double)xy[1]);
            }
            if (road.Points.Count < 4) { report.Skipped++; continue; }
            net.Roads.Add(road);
            report.Roads++;
            report.Metres += road.LengthMetres();
            report.Points += road.Points.Count / 2;
        }
        report.Notes.Add("approximate: a point every 20 m of the compile's line; the exact paint is in placements.bcp");
        return net;
    }

    private static string Slug(string s)
    {
        var sb = new StringBuilder();
        bool dash = false;
        foreach (char c in s.ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) { sb.Append(c); dash = false; }
            else if (!dash && sb.Length > 0) { sb.Append('-'); dash = true; }
        }
        return sb.ToString().TrimEnd('-');
    }

    // ------------------------------------------------------------------------------------------------------------ routes.json

    /// <summary>The routes of a <c>routes.json</c> as roads that build into the world (carved, kept clear): "Promote to world generation".</summary>
    public static RoadNet? FromRoutes(string json, out RoadImportReport report)
    {
        report = new RoadImportReport { Source = "routes.json" };
        if (!RouteConfig.TryParse(json, out RouteConfig? cfg, out string? error) || cfg == null) { report.Notes.Add("not a routes file: " + error); return null; }
        var net = new RoadNet();
        foreach (RoutePath route in cfg.Routes)
        {
            RoadDef road = RoadDef.FromRoute(route, carve: true);
            if (road.PointCount < 2) { report.Skipped++; continue; }
            net.Roads.Add(road);
            report.Roads++;
            report.Metres += road.LengthMetres();
            report.Points += road.PointCount;
        }
        return net;
    }

    // ------------------------------------------------------------------------------------------------------------ merging

    /// <summary>Puts <paramref name="add"/>'s roads into a copy of <paramref name="into"/>; a road with the same id replaces the old one in place. Returns how many were added and replaced.</summary>
    public static RoadNet Merge(RoadNet into, RoadNet add, out int added, out int replaced)
    {
        RoadNet result = into.Clone();
        added = replaced = 0;
        foreach (RoadDef r in add.Roads)
        {
            int at = result.Roads.FindIndex(x => string.Equals(x.Id, r.Id, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) { result.Roads[at] = r.Clone(); replaced++; }
            else { result.Roads.Add(r.Clone()); added++; }
        }
        return result;
    }

    /// <summary>The file, whatever it is among the four, as a net (a "roads" file is read as it is). Null with the reason in <paramref name="report"/> when it is none of them.</summary>
    public static RoadNet? FromAny(string json, UoImportOptions? options, out RoadImportReport report)
    {
        switch (Detect(json))
        {
            case "uo": return FromUoRoutes(json, options, out report);
            case "valtima": return FromValtimaRoads(json, out report);
            case "routes": return FromRoutes(json, out report);
            case "roads":
                report = new RoadImportReport { Source = "roads.json" };
                if (!RoadNet.TryParse(json, out RoadNet? net, out string? error, out _) || net == null) { report.Notes.Add("not a roads file: " + error); return null; }
                report.Roads = net.Roads.Count;
                report.Metres = net.TotalLengthMetres();
                report.Points = net.TotalPoints();
                return net;
            default:
                report = new RoadImportReport { Source = "unknown file" };
                report.Notes.Add("not valtima-routes.json, valtima-roads.json, routes.json or roads.json");
                return null;
        }
    }
}
