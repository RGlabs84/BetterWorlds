using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using Newtonsoft.Json;
using UnityEngine;

namespace BetterWorlds.Routes.Core
{
    public enum RoadStyle
    {
        DirtTrail,
        PavedStone,
        Cobblestone,
        ClearedTrack
    }

    [Serializable]
    public class RoutePath
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name = "Imperial Highway";
        public RoadStyle Style = RoadStyle.PavedStone;
        public float Width = 4.0f;
        /// <summary>Steepest allowed road grade (rise over run, 0.2 = 20%). The carve profile is smoothed to respect it. 0 disables smoothing.</summary>
        public float MaxGrade = 0.20f; // 20% max cart slope
        /// <summary>Reserved. Bridges are never placed automatically: the Studio's bridge button builds a local preview only.</summary>
        public bool AutoBridges = true;
        public bool Enabled = true;

        // Visual Color & Identity
        public string ColorHex = "#fbbf24"; // Default Royal Gold

        // Point Locations
        public string StartPointName = "Origin POI";
        public Vector3 StartPoint;
        public string EndPointName = "Destination POI";
        public Vector3 EndPoint;

        [JsonProperty("PointA")]
        public Vector3 PointA
        {
            get => StartPoint;
            set => StartPoint = value;
        }

        [JsonProperty("PointB")]
        public Vector3 PointB
        {
            get => EndPoint;
            set => EndPoint = value;
        }

        /// <summary>
        /// Road spine. X/Z are world metres. Y is absolute world height (sea level = 30); a waypoint with Y &lt;= 0 (or no Y in the file)
        /// snaps to the terrain height at its X/Z. When every waypoint snaps, the road follows the terrain between them.
        /// </summary>
        public List<Vector3> Waypoints = new();

        public void AddWaypoint(Vector3 pos)
        {
            Waypoints.Add(pos);
        }

        public void Clear()
        {
            Waypoints.Clear();
        }

        public Color GetColor()
        {
            if (ColorUtility.TryParseHtmlString(ColorHex, out Color c))
            {
                return c;
            }
            return new Color(0.98f, 0.75f, 0.14f); // Fallback Gold
        }

        /// <summary>
        /// Replaces the waypoints with a terrain-following path from <paramref name="start"/> to <paramref name="end"/>
        /// (slope-aware grid search, see <see cref="RoutePathfinder"/>). Heights stay 0 so the carve snaps them to the terrain.
        /// </summary>
        public string ConnectPoints(Vector3 start, Vector3 end)
        {
            StartPoint = start;
            EndPoint = end;
            Waypoints = RoutePathfinder.FindPath(start, end, out string note);
            return note;
        }

        /// <summary>Same value as the carve uses for this waypoint: its own Y, or the terrain height when Y &lt;= 0.</summary>
        public static bool SnapsToTerrain(Vector3 waypoint) => !(waypoint.y > 0.0001f) || float.IsNaN(waypoint.y);

        /// <summary>
        /// Builds the dense road profile (about one point every <paramref name="spacing"/> metres) the carve and <c>IsOnRoad</c> use:
        /// terrain-snapped waypoints are followed over the terrain, explicit heights are interpolated, then the grade limit is applied.
        /// </summary>
        public List<Vector3> BuildProfile(float spacing = 8f)
        {
            List<Vector3> wp = Waypoints;
            if ((wp == null || wp.Count < 2) && (StartPoint.x != 0f || StartPoint.z != 0f) && (EndPoint.x != 0f || EndPoint.z != 0f))
                wp = new List<Vector3> { StartPoint, EndPoint };   // endpoints only (hub / legacy files)
            if (wp == null || wp.Count < 2) return new List<Vector3>();
            WorldGenerator? wg = WorldGenerator.instance;
            return ProfileBuilder.Build(wp, MaxGrade, spacing, (xs, zs, ys, count) =>
            {
                for (int i = 0; i < count; i++) ys[i] = wg != null ? wg.GetHeight(xs[i], zs[i]) : 30f;
            });
        }
    }

    [Serializable]
    public class RouteConfig
    {
        /// <summary>When on, the host / single-player owner's game carves each enabled route automatically as its zones load near them (progress is stored per world).</summary>
        public bool AutoCarveOnLoad = false;
        public List<RoutePath> Routes = new();

        public static RouteConfig CreateDefault() => new RouteConfig();

        public string ToJson()
        {
            return BetterJson.ToJson(this, true);
        }

        // Limits applied at load (a remote admin's upload is only checked for being finite, so every value is range-checked here).
        internal const float WorldLimit = 30000f;                 // x / z in metres from the world centre (the least, for a vanilla-sized world)

        /// <summary>
        /// How far from the world centre a waypoint may be: 30000 m, or the world's total radius (world radius + edge) when that is larger, so a road can run
        /// anywhere in a 100 km world. <c>WorldSize.Current</c> is set before the world's files are read (vanilla's 10500 m at the main menu, so 30000 there).
        /// </summary>
        internal static float PositionLimit(float totalRadius) => !(float.IsNaN(totalRadius) || float.IsInfinity(totalRadius)) && totalRadius > WorldLimit ? totalRadius : WorldLimit;
        internal const float MinY = -1000f, MaxY = 4000f;         // absolute world height (sea level = 30); <= 0 means "snap to terrain"
        internal const int MaxRoutes = 1024, MaxWaypoints = 8192;
        internal const int MaxIdLength = 64, MaxNameLength = 128, MaxColorLength = 16;

        /// <summary>Parses a routes file. Returns false (config untouched by the caller) on any problem; never returns an empty stand-in.</summary>
        public static bool TryParse(string? json, out RouteConfig? config, out string? error)
        {
            if (!BetterJson.TryDeserialize(json, out config, out error) || config == null) return false;
            config.Sanitize(out int changed, out int dropped);
            if (changed > 0 || dropped > 0)
                RouteState.Log?.LogWarning($"[BetterRoutes] routes.json: {changed} value(s) clamped into their allowed range, {dropped} entr{(dropped == 1 ? "y" : "ies")} dropped (not a number, or over the limits).");
            return true;
        }

        /// <summary>Clamps every number, caps every list and string, drops waypoints that are not numbers. A route with no waypoints stays (the studio saves blank routes).</summary>
        public void Sanitize(out int changed, out int dropped)
        {
            int c = 0, d = 0;
            float limit = PositionLimit(WorldSize.Current.TotalRadius);      // read once
            Routes ??= new List<RoutePath>();
            int before = Routes.Count;
            Routes.RemoveAll(r => r == null);
            d += before - Routes.Count;
            if (Routes.Count > MaxRoutes) { d += Routes.Count - MaxRoutes; Routes.RemoveRange(MaxRoutes, Routes.Count - MaxRoutes); }

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Routes)
            {
                if (string.IsNullOrWhiteSpace(r.Id)) { r.Id = NewId(); c++; }
                if (r.Id.Length > MaxIdLength) { r.Id = r.Id.Substring(0, MaxIdLength); c++; }
                while (!ids.Add(r.Id)) { r.Id = NewId(); c++; }          // the carve progress is keyed by id: two routes must not share one
                r.Name = Str(r.Name, MaxNameLength, ref c);
                r.StartPointName = Str(r.StartPointName, MaxNameLength, ref c);
                r.EndPointName = Str(r.EndPointName, MaxNameLength, ref c);
                r.ColorHex = Str(r.ColorHex, MaxColorLength, ref c);
                if (!Enum.IsDefined(typeof(RoadStyle), r.Style)) { r.Style = RoadStyle.PavedStone; c++; }
                if (!(r.Width > 0.5f)) { r.Width = 4f; c++; }                                    // also catches NaN
                r.Width = Cl(r.Width, 1f, 40f, 4f, ref c);
                r.MaxGrade = Cl(r.MaxGrade, 0f, 2f, 0.2f, ref c);
                r.StartPoint = Pt(r.StartPoint, limit, ref c);
                r.EndPoint = Pt(r.EndPoint, limit, ref c);

                r.Waypoints ??= new List<Vector3>();
                for (int k = r.Waypoints.Count - 1; k >= 0; k--)
                {
                    Vector3 w = r.Waypoints[k];
                    if (!F(w.x) || !F(w.z)) { r.Waypoints.RemoveAt(k); d++; continue; }
                    r.Waypoints[k] = Pt(w, limit, ref c);
                }
                if (r.Waypoints.Count > MaxWaypoints) { d += r.Waypoints.Count - MaxWaypoints; r.Waypoints.RemoveRange(MaxWaypoints, r.Waypoints.Count - MaxWaypoints); }
            }
            changed = c;
            dropped = d;
        }

        private static string NewId() => Guid.NewGuid().ToString("N").Substring(0, 8);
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

        /// <summary>x / z into the world, y into the height range (a NaN y means "snap to terrain", which is what 0 says explicitly).</summary>
        private static Vector3 Pt(Vector3 v, float limit, ref int c)
        {
            float x = Cl(v.x, -limit, limit, 0f, ref c);
            float z = Cl(v.z, -limit, limit, 0f, ref c);
            float y = Cl(v.y, MinY, MaxY, 0f, ref c);
            return (x == v.x && y == v.y && z == v.z) ? v : new Vector3(x, y, z);
        }
    }
}
