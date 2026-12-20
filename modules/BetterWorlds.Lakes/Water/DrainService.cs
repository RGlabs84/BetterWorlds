// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Globalization;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// Lakes drain through what players dig and fill back when the cut is closed (Tarn 0.5.0's Drain, with BetterWorlds' keys).
    ///
    /// Only real terrain knows a dug trench, and only a machine with that ground LOADED has it (a dedicated server may not), so the MEASURING is done where a player stands and the
    /// DECIDING where the lakes live. What is measured is the cut itself, which only a player's hoe changes, so the server can run the water on its own between measurements:
    ///   - MEASURE (any game with a local player, every 2 s): for lakes within 150 m, the rim near the player (dry cells touching the water, within 60 m) is sampled every metre on
    ///     the REAL ground (loaded terrain, edits included). A flood over real ground on a 1 m grid, never into the lake itself, asks at a given level whether water could get away:
    ///     low ground reaching 60 m out, or too much of it to count, is an escape; a dead-end ditch is not. A search over levels finds the lowest one that still escapes: the cut's
    ///     FLOOR (its crest). Its WIDTH is how much crest the rim has near that floor, weighted as a weir weighs it.
    ///   - RUN (the authority, every frame, whether or not anyone is there): water leaves over the crest as over a weir, Q = 1.7 x width x head^1.5 m3/s, the head being the level
    ///     above the floor, and the level falls by Q over the lake's area, sped up by lakes.json DrainageTimeScale. Below the floor (the cut closed or raised) it fills back at
    ///     RefillPerHour, never above the full level. The level, floor and flow go to everyone (the level RPC) every 5 cm or second while it moves; lakes.json (CurrentLevel and Cut)
    ///     is saved within 30 s and when it stops.
    ///   - SHOW (every game): <see cref="WaterRuntime.ChangeLevel"/> moves a built lake's water and reshapes it every metre.
    /// A client without BetterWorlds ignores the two routed RPCs. "A naturally low rim does not drain" holds by construction: the lake's full level is at most its natural spill, so no
    /// rim cell is below it.
    /// </summary>
    internal static class DrainService
    {
        private const string DrainRpc = "com.wubarrk.betterworlds.lakes.drain";
        private const string LevelRpc = "com.wubarrk.betterworlds.lakes.level";
        private const float CheckEvery = 2f, NearM = 150f, RimNearM = DrainMath.RimNearM;
        private const float SendEveryM = 0.05f, SendEveryS = 1f, SaveEveryS = 30f, NearLakeM = DrainMath.NearLakeM, FloorStep = DrainMath.FloorStep;

        // Exact: the level kept in double while it moves. A float at 270 m resolves ~3e-5 m, and a lake filling at 1 m an hour gains ~5e-6 m a frame, so in float it would never
        // move at all. The lake takes it in millimetre steps.
        private sealed class Moving { public int Dir; public float SentLevel, LastSent, StartLevel; public double Exact; }
        private sealed class Reported { public float Floor, Width, At; }

        private static ZRoutedRpc? registeredOn;
        private static float sinceCheck, sinceSave;
        private static bool dirtySave;
        private static readonly Dictionary<string, Moving> Moves = new Dictionary<string, Moving>();
        private static readonly Dictionary<string, Reported> Reports = new Dictionary<string, Reported>();

        public static bool IsAuthority => ZNet.instance != null && ZNet.instance.IsServer();

        public static void Reset()
        {
            registeredOn = null;
            sinceCheck = sinceSave = 0f;
            dirtySave = false;
            Moves.Clear();
            Reports.Clear();
        }

        /// <summary>Main thread, every frame.</summary>
        public static void Tick(float dt)
        {
            ZRoutedRpc? rpc = ZRoutedRpc.instance;
            if (rpc == null) return;
            if (!ReferenceEquals(rpc, registeredOn))
            {
                try
                {
                    rpc.Register<string, float, float, float, float>(DrainRpc, RPC_Drain);
                    rpc.Register<string, float, float, float, float, float>(LevelRpc, RPC_Level);
                }
                catch (Exception ex) { Log.Warn($"drain: register failed: {ex.Message}"); }
                registeredOn = rpc;
                Moves.Clear();
                Reports.Clear();
            }
            try
            {
                bool on = WaterRuntime.DrainOn;
                if (IsAuthority) Run(dt, on);
                if (!on) return;
                sinceCheck += dt;
                if (sinceCheck < CheckEvery || Player.m_localPlayer == null) return;
                sinceCheck = 0f;
                Vector3 me = Player.m_localPlayer.transform.position;
                foreach (WaterLakeRt rt in WaterRuntime.Lakes)
                {
                    if (!rt.L.HasRiverOutlet || !rt.Built || rt.Shape == null || !rt.Shape.Done || rt.Shape.Failed != null || rt.L.DistanceTo(me.x, me.z) > NearM) continue;
                    if (Measure(rt, me, out float floor, out float width, out Vector2 outlet)) Consider(rt, me, floor, width, outlet);
                }
            }
            catch (Exception ex) { Log.Warn($"drain: {ex.Message}"); }
        }

        // ---- measuring (any game with a local player): DrainMath.Measure on the real ground ----

        private static bool Measure(WaterLakeRt rt, Vector3 me, out float floor, out float width, out Vector2 outlet)
            => DrainMath.Measure(rt.Shape!, rt.L, me.x, me.z, WaterTemplate.GroundHeight, out floor, out width, out outlet);

        /// <summary>Whether this measurement says something the server does not know, and is ours to say.</summary>
        private static void Consider(WaterLakeRt rt, Vector3 me, float floor, float width, Vector2 outlet)
        {
            WaterLake l = rt.L;
            bool nearOutlet = l.HasCut && Vector2.Distance(new Vector2(me.x, me.z), new Vector2(l.CutX, l.CutZ)) < RimNearM;
            bool open = floor < l.MapLevel - FloorStep;
            Reports.TryGetValue(l.Id, out Reported? last);
            bool send;
            if (open)
                send = !l.HasCut || floor < l.CutFloor - FloorStep
                       || (nearOutlet && (Mathf.Abs(floor - l.CutFloor) > FloorStep
                                          || last == null || Mathf.Abs(width - last.Width) > 0.25f * Mathf.Max(last.Width, 0.5f)));
            else
                send = nearOutlet;                              // closed: only a player who can see the cut says so
            if (!send) return;
            if (last != null && Time.time - last.At < CheckEvery * 2f && Mathf.Abs(last.Floor - floor) < 1e-3f && Mathf.Abs(last.Width - width) < 1e-3f) return;
            Reports[l.Id] = new Reported { Floor = floor, Width = width, At = Time.time };
            if (IsAuthority) { Accept(rt, floor, width, outlet, me); return; }
            ZRoutedRpc.instance?.InvokeRoutedRPC(DrainRpc, l.Id, floor, width, outlet.x, outlet.y);   // no target: the server
        }

        // ---- deciding and running (the authority) ----

        private static void RPC_Drain(long sender, string id, float floor, float width, float x, float z)
        {
            if (!IsAuthority || !WaterRuntime.DrainOn) return;
            WaterLakeRt? rt = WaterRuntime.Find(id);
            if (rt == null || float.IsNaN(floor) || float.IsNaN(width) || float.IsNaN(x) || float.IsNaN(z)) return;
            ZNetPeer? peer = ZNet.instance != null ? ZNet.instance.GetPeer(sender) : null;
            if (peer == null) return;
            Vector3 at = peer.GetRefPos();
            if (rt.L.DistanceTo(at.x, at.z) > NearLakeM) return;                      // only a player at that lake
            Accept(rt, floor, width, new Vector2(x, z), at);
        }

        private static void Accept(WaterLakeRt rt, float floor, float width, Vector2 outlet, Vector3 by)
        {
            WaterLake l = rt.L;
            bool nearOutlet = l.HasCut && Vector2.Distance(new Vector2(by.x, by.z), new Vector2(l.CutX, l.CutZ)) < RimNearM + 20f;
            if (floor >= l.MapLevel - FloorStep)
            {
                if (!nearOutlet) return;
                l.ClearCut();
                Log.Info($"drain: lake '{l.Id}' has its cut closed (level {l.Level:0.00} m, full level {l.MapLevel:0.00})");
            }
            else
            {
                floor = DrainMath.ClampFloor(floor, l.MapLevel, l.Depth);       // never below the bed
                if (l.HasCut && !(floor < l.CutFloor - 0.02f) && !nearOutlet) return;
                bool news = !l.HasCut || Mathf.Abs(floor - l.CutFloor) > FloorStep || Mathf.Abs(width - l.CutWidth) > 0.25f * Mathf.Max(l.CutWidth, 0.5f);
                l.SetCut(outlet.x, outlet.y, floor, Mathf.Clamp(width, 0.3f, 60f));
                if (news)
                    Log.Info(string.Format(CultureInfo.InvariantCulture,
                        "drain: lake '{0}' has a cut at ({1:0}, {2:0}): floor {3:0.00} m, {4:0.0} m wide (level {5:0.00} m, full level {6:0.00})",
                        l.Id, outlet.x, outlet.y, floor, l.CutWidth, l.Level, l.MapLevel));
            }
            dirtySave = true;
            Send(l);
        }

        private static float Area(WaterLakeRt rt)
        {
            LakeShape? s = rt.Shape ?? ShapeService.Latest(rt.L.Id);
            if (s != null && s.Done && s.Failed == null && s.WetCells > 0) return Mathf.Max(50f, s.WetCells * s.Step * s.Step);
            WaterLake l = rt.L;
            return Mathf.Max(50f, (l.MaxX - l.MinX) * (l.MaxZ - l.MinZ) * 0.5f);
        }

        private static void Run(float dt, bool on)
        {
            if (!on || dt <= 0f) return;
            float scale = WaterRuntime.DrainTimeScale, refill = WaterRuntime.RefillPerHour / 3600f;
            foreach (WaterLakeRt rt in WaterRuntime.Lakes)
            {
                WaterLake l = rt.L;
                // a lake that may not drain (HasRiverOutlet false) keeps its level; one that was drained and then switched off still fills back
                if (!l.HasRiverOutlet && !l.HasCut && l.Level >= l.MapLevel - 1e-4f) continue;
                Moves.TryGetValue(l.Id, out Moving? m);
                double level = m != null && Math.Abs(m.Exact - l.Level) < 0.002 ? m.Exact : l.Level;   // else something else moved it
                double next = DrainMath.Next(level, l.HasCut, l.CutFloor, l.CutWidth, l.MapLevel, Area(rt), scale, refill, dt, out float flow);
                int dir = next < level ? -1 : next > level ? 1 : 0;
                if (dir == 0 && m == null) { l.Flow = 0f; continue; }
                l.Flow = flow;
                if (m == null || m.Dir != dir)
                {
                    if (m != null) Settled(l, m);
                    if (dir == 0) { Moves.Remove(l.Id); Send(l); Save(); continue; }
                    m = new Moving { Dir = dir, SentLevel = l.Level, LastSent = Time.time, StartLevel = l.Level };
                    Moves[l.Id] = m;
                    Log.Info(dir < 0
                        ? string.Format(CultureInfo.InvariantCulture, "drain: lake '{0}' drains through ({1:0}, {2:0}) from {3:0.00} m toward {4:0.00} m, {5:0.0} m3/s",
                                        l.Id, l.CutX, l.CutZ, l.Level, l.CutFloor, flow)
                        : $"drain: lake '{l.Id}' fills back from {l.Level:0.00} m");
                }
                m.Exact = next;
                bool arrived = next == l.CutFloor || next >= l.MapLevel;      // the last step lands exactly
                if (Math.Abs(next - l.Level) >= 0.001 || (arrived && (float)next != l.Level)) { WaterRuntime.ChangeLevel(rt, (float)next); dirtySave = true; }
                if (Mathf.Abs(l.Level - m.SentLevel) >= SendEveryM || Time.time - m.LastSent >= SendEveryS)
                {
                    m.SentLevel = l.Level; m.LastSent = Time.time;
                    Send(l);
                }
            }
            sinceSave += dt;
            if (dirtySave && sinceSave >= SaveEveryS) Save();
        }

        private static void Settled(WaterLake l, Moving m) =>
            Log.Info($"drain: lake '{l.Id}' settles at {l.Level:0.00} m, {(m.Dir < 0 ? "down" : "up")} from {m.StartLevel:0.00} m (full level {l.MapLevel:0.00})");

        private static void Save()
        {
            sinceSave = 0f;
            if (!dirtySave) return;
            dirtySave = false;
            try { WaterRuntime.SaveLevels(); } catch (Exception ex) { Log.Warn($"drain: saving the lakes failed: {ex.Message}"); }
        }

        /// <summary>The world is being left: write what has not been written.</summary>
        public static void Flush()
        {
            if (dirtySave && IsAuthority) Save();
        }

        private static void Send(WaterLake l)
        {
            if (ZRoutedRpc.instance == null || ZNet.instance == null || ZNet.instance.GetConnectedPeers().Count == 0) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, LevelRpc, l.Id, l.Level, l.HasCut ? l.CutFloor : l.MapLevel, l.CutX, l.CutZ, l.Flow);
        }

        // ---- showing (every game) ----

        private static void RPC_Level(long sender, string id, float level, float floor, float x, float z, float flow)
        {
            if (IsAuthority) return;                   // the authority moved it already
            if (float.IsNaN(level) || float.IsNaN(floor) || float.IsNaN(flow)) return;
            WaterLakeRt? rt = WaterRuntime.Find(id);
            if (rt == null) return;
            WaterLake l = rt.L;
            if (floor < l.MapLevel - 1e-3f) l.SetCut(x, z, floor, l.CutWidth); else l.ClearCut();
            l.Flow = flow;
            WaterRuntime.ChangeLevel(rt, level);
        }

        // ---- the command ----

        /// <summary>`bw_water drain [n]` / `bw_water drain reset <lake|all>`.</summary>
        internal static string Command(string[] a)
        {
            string sub = a.Length > 2 ? a[2].ToLowerInvariant() : "";
            CultureInfo c = CultureInfo.InvariantCulture;
            if (sub == "reset")
            {
                string target = a.Length > 3 ? a[3] : "";
                if (target == "") return "bw_water drain reset <lake|all> - back to the full level, cut forgotten (host or admin)";
                if (!IsAuthority) return "bw_water drain reset: only the server or host can do that";
                int n = 0;
                foreach (WaterLakeRt rt in WaterRuntime.Lakes)
                {
                    if (target != "all" && !rt.L.Id.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                    Moves.Remove(rt.L.Id);
                    bool had = rt.L.HasCut || rt.L.Level != rt.L.MapLevel;
                    rt.L.ClearCut(); rt.L.Flow = 0f;
                    WaterRuntime.ChangeLevel(rt, rt.L.MapLevel);
                    if (had) { Send(rt.L); n++; }
                }
                dirtySave = true; Save();
                return $"bw_water drain: {n} lake(s) back at their full level";
            }
            WaterRuntime.ListenerPosition(out Vector3 at);
            var sb = new System.Text.StringBuilder($"draining {(WaterRuntime.DrainOn ? "ON" : "OFF")}, " +
                                       string.Format(c, "time x{0:0.#}, refill {1:0.##} m an hour", WaterRuntime.DrainTimeScale, WaterRuntime.RefillPerHour));
            var list = new List<WaterLakeRt>(WaterRuntime.Lakes);
            list.Sort((p, q) => p.L.DistanceTo(at.x, at.z).CompareTo(q.L.DistanceTo(at.x, at.z)));
            int max = a.Length > 2 && int.TryParse(a[2], out int mm) ? mm : 6;
            for (int i = 0; i < list.Count && i < max; i++)
            {
                WaterLake l = list[i].L;
                sb.Append(string.Format(c, "\n{0} ({1:0} m away): level {2:0.00} m, full level {3:0.00} m", l.Id, l.DistanceTo(at.x, at.z), l.Level, l.MapLevel));
                if (l.HasCut) sb.Append(string.Format(c, ", cut at ({0:0}, {1:0}) floor {2:0.00} m{3}", l.CutX, l.CutZ, l.CutFloor, l.CutWidth > 0f ? string.Format(c, " {0:0.0} m wide", l.CutWidth) : ""));
                if (l.Flow > 0f) sb.Append(string.Format(c, ", pouring out {0:0.0} m3/s", l.Flow));
                if (Moves.TryGetValue(l.Id, out Moving? mv)) sb.Append(mv.Dir < 0 ? ", DRAINING" : ", FILLING");
            }
            sb.Append("\nbw_water drain reset <lake|all> - back to the full level, cut forgotten");
            return sb.ToString();
        }
    }
}
