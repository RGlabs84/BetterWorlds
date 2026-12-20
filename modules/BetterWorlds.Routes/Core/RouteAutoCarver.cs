using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Routes.Core
{
    /// <summary>
    /// "Auto-carve": while enabled, the host / single-player game carves each enabled route's chunks the first time they are loaded near the
    /// player. Which chunks were done is stored in the world's own <c>routes_state.json</c>; editing a route (new signature) carves it again,
    /// which is safe because the carve is absolute.
    /// </summary>
    public static class RouteAutoCarver
    {
        [Serializable]
        private class RouteProgress
        {
            public string Sig = "";
            public List<long> Zones = new();
        }

        [Serializable]
        private class StateFile
        {
            public Dictionary<string, RouteProgress> Routes = new();
        }

        private static readonly Dictionary<string, HashSet<long>> Done = new();
        private static readonly Dictionary<string, string> Sigs = new();
        private static int saveFailures;
        private static readonly CarveStatus Status = new();
        private static bool loaded;
        private static float nextTick;
        private static bool dirty;

        public static bool Running => Status.Running;
        public static string LastMessage => Status.Message;

        public static void Reset()
        {
            Done.Clear();
            Sigs.Clear();
            SigCache.Clear();
            ZoneRoutes.Clear();
            sigCacheVersion = corridorVersion = -1;
            saveFailures = 0;
            loaded = false;
            dirty = false;
            nextTick = 0f;
            Status.Running = false;
            Status.Message = "";
        }

        /// <summary>
        /// <see cref="ZoneRegenerator.ZonesReset"/>: these zones were emptied and will generate again on the (possibly new) ground. They are no longer
        /// "carved": forget them, so auto-carve carves them again as soon as they are loaded. (The ground edits themselves survive a reset, and the carve
        /// is absolute, so doing it again is exact, never doubled.)
        /// </summary>
        public static void OnZonesReset(IReadOnlyList<Vector2s> zones)
        {
            if (zones == null || zones.Count == 0) return;
            if (!loaded && WorldConfigStore.InWorld) LoadState();     // the saved "done" sets must be in memory before they can forget anything
            if (Done.Count == 0) return;
            int forgotten = 0;
            foreach (HashSet<long> done in Done.Values)
                foreach (Vector2s z in zones)
                    if (done.Remove(RouteCarverEngine.ZoneKeyOf(z.x, z.y))) forgotten++;
            if (forgotten == 0) return;
            dirty = true;
            nextTick = 0f;
            RouteState.Log?.LogInfo($"[BetterRoutes] {zones.Count} zone(s) were regenerated; auto-carve will carve the {forgotten} affected road chunk(s) again.");
        }

        /// <summary>Call from a plugin Update. Starts at most one carve at a time.</summary>
        public static void Tick(MonoBehaviour host)
        {
            if (Time.realtimeSinceStartup < nextTick) return;
            nextTick = Time.realtimeSinceStartup + 3f;

            if (Status.Running) return;
            if (dirty) SaveState();

            RouteConfig cfg = RouteState.Config;
            if (!cfg.AutoCarveOnLoad) return;
            if (!WorldConfigStore.InWorld || WorldConfigStore.IsRemoteClient) return;
            if (ZNet.instance != null && !ZNet.instance.IsServer() && !StudioAuthority.CanEditWorld) return;
            if (Player.m_localPlayer == null || Heightmap.s_heightmaps.Count == 0 || WorldGenerator.instance == null) return;
            if (!loaded) LoadState();

            BuildZoneRoutes(cfg);
            // each enabled route: a changed signature forgets what was carved of it
            foreach (RoutePath route in cfg.Routes)
            {
                if (route == null || !route.Enabled || route.Waypoints.Count < 2) continue;
                string sig = CachedSignature(route);
                if (!Sigs.TryGetValue(route.Id, out string? old) || old != sig)
                {
                    Sigs[route.Id] = sig;
                    Done[route.Id] = new HashSet<long>();
                    dirty = true;
                }
            }

            // one pass over the loaded zones: which route still has chunks to carve here
            RoutePath? chosen = null;
            HashSet<long>? pending = null;
            var perRoute = new Dictionary<string, HashSet<long>>();
            foreach (Heightmap hm in Heightmap.s_heightmaps.ToArray())
            {
                if (hm == null || hm.m_isDistantLod) continue;
                Vector3 c = hm.transform.position;
                long key = RouteCarverEngine.ZoneKey(c.x, c.z);
                if (!ZoneRoutes.TryGetValue(key, out List<RoutePath>? routes)) continue;
                foreach (RoutePath route in routes)
                {
                    if (Done.TryGetValue(route.Id, out HashSet<long>? done) && done.Contains(key)) continue;
                    if (!perRoute.TryGetValue(route.Id, out HashSet<long>? set)) perRoute[route.Id] = set = new HashSet<long>();
                    set.Add(key);
                }
            }
            if (perRoute.Count > 0)
            {
                foreach (RoutePath route in cfg.Routes)                   // the file's order decides which road goes first
                    if (route != null && perRoute.TryGetValue(route.Id, out HashSet<long>? set)) { chosen = route; pending = set; break; }
            }
            if (chosen == null || pending == null) return;

            Status.Message = "";
            RouteState.Log?.LogInfo($"[BetterRoutes] Auto-carve: '{chosen.Name}' has {pending.Count} loaded chunk(s) still to carve.");
            host.StartCoroutine(Run(chosen, pending));
        }

        private static IEnumerator Run(RoutePath route, HashSet<long> pending)
        {
            yield return RouteCarverEngine.CarveRoutine(route, Status, pending, Done[route.Id]);
            dirty = true;
            // Chunks that could not be edited stay pending; do not retry them in a tight loop.
            if (Status.ChunksFailed > 0) nextTick = Time.realtimeSinceStartup + 60f;
        }

        // The signature walks every waypoint and formats it: with hundreds of routes of hundreds of points it must not be redone every few seconds, only when the routes change (RouteState.Version).
        private static int sigCacheVersion = -1;
        private static readonly Dictionary<string, string> SigCache = new();

        private static string CachedSignature(RoutePath r)
        {
            if (sigCacheVersion != RouteState.Version) { SigCache.Clear(); sigCacheVersion = RouteState.Version; }
            if (!SigCache.TryGetValue(r.Id, out string? sig)) SigCache[r.Id] = sig = Signature(r);
            return sig;
        }

        // zone -> the enabled routes whose corridor contains it, built once per version of the route list (loaded zones are looked up, not tested against every route)
        private static int corridorVersion = -1;
        private static readonly Dictionary<long, List<RoutePath>> ZoneRoutes = new();

        private static void BuildZoneRoutes(RouteConfig cfg)
        {
            if (corridorVersion == RouteState.Version) return;
            corridorVersion = RouteState.Version;
            ZoneRoutes.Clear();
            foreach (RoutePath route in cfg.Routes)
            {
                if (route == null || !route.Enabled || route.Waypoints.Count < 2) continue;
                // the corridor needs no terrain heights: the zones within reach of the waypoints' line (the dense profile is the same line, cut into 8 m pieces)
                float reach = Mathf.Max(0.5f, route.Width * 0.5f) + 3f + 48f;
                HashSet<long> corridor = ZoneCorridor.Build(route.Waypoints, reach);
                foreach (long key in corridor)
                {
                    if (!ZoneRoutes.TryGetValue(key, out List<RoutePath>? list)) ZoneRoutes[key] = list = new List<RoutePath>(1);
                    list.Add(route);
                }
            }
        }

        private static string Signature(RoutePath r)
        {
            var sb = new StringBuilder();
            sb.Append((int)r.Style).Append('|').Append(r.Width.ToString("F2")).Append('|').Append(r.MaxGrade.ToString("F3"));
            foreach (Vector3 w in r.Waypoints) sb.Append('|').Append(w.x.ToString("F1")).Append(',').Append(w.y.ToString("F1")).Append(',').Append(w.z.ToString("F1"));
            unchecked
            {
                int h = 17;
                foreach (char ch in sb.ToString()) h = h * 31 + ch;
                return h.ToString("X8");
            }
        }

        private static void LoadState()
        {
            loaded = true;
            Done.Clear();
            Sigs.Clear();
            string? json = WorldConfigStore.ActiveWorldDir != null ? WorldConfigStore.ReadText(RouteState.StateFileName) : null;
            if (json == null) return;
            if (!BetterJson.TryDeserialize(json, out StateFile? st, out string? err) || st == null)
            {
                RouteState.Log?.LogWarning($"[BetterRoutes] {RouteState.StateFileName} unreadable ({err}); auto-carve will re-check every route (safe, the carve is absolute).");
                return;
            }
            // Limits (the file is per-world bookkeeping the host writes, but a damaged or hand-made one must not cost memory): MaxRoutes routes, 250 000 zones each, short keys.
            int dropped = 0;
            foreach (var kv in st.Routes ?? new Dictionary<string, RouteProgress>())
            {
                if (kv.Value == null || string.IsNullOrEmpty(kv.Key) || kv.Key.Length > 64 || Done.Count >= RouteConfig.MaxRoutes) { dropped++; continue; }
                List<long> zones = kv.Value.Zones ?? new List<long>();
                if (zones.Count > 250_000) { dropped += zones.Count - 250_000; zones = zones.GetRange(0, 250_000); }
                string sig = kv.Value.Sig ?? "";
                Sigs[kv.Key] = sig.Length > 64 ? sig.Substring(0, 64) : sig;
                Done[kv.Key] = new HashSet<long>(zones);
            }
            if (dropped > 0) RouteState.Log?.LogWarning($"[BetterRoutes] {RouteState.StateFileName}: {dropped} entr{(dropped == 1 ? "y" : "ies")} dropped (over the limits or unusable); those chunks are simply re-checked.");
        }

        private static void SaveState()
        {
            dirty = false;
            if (!WorldConfigStore.InWorld) return;
            var st = new StateFile();
            foreach (var kv in Done)
                st.Routes[kv.Key] = new RouteProgress { Sig = Sigs.TryGetValue(kv.Key, out string? s) ? s : "", Zones = new List<long>(kv.Value) };
            if (WorldConfigStore.WriteText(RouteState.StateFileName, BetterJson.ToJson(st, false)))
            {
                saveFailures = 0;
                return;
            }
            // The store already logged why (remote client, frozen world or an IO error). Keep the progress and try again in a while;
            // the worst case if it never works is that already-carved chunks are carved again, which is safe (the carve is absolute).
            dirty = true;
            if (++saveFailures <= 3 || saveFailures % 20 == 0)
                RouteState.Log?.LogWarning($"[BetterRoutes] Could not save {RouteState.StateFileName} (attempt {saveFailures}); will retry. Carved chunks may be re-checked after a restart.");
        }
    }
}
