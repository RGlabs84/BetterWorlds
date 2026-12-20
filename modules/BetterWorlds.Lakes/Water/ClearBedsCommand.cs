// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using BetterWorlds.Lakes.Rivers;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// <c>bw_water clearbeds &lt;lake|stream|all&gt; [confirm]</c>: removes the trees, rocks, bushes and pickables ALREADY standing on lake beds and in stream corridors. The clearing that
    /// runs at generation (<see cref="WaterClearing"/>) only stops vegetation being placed in zones generated after a lake exists, so a lake made on explored ground keeps what stood there.
    ///
    /// What goes: a ZDO in a generated zone whose prefab is one of vanilla's vegetation prefabs (ZoneSystem.m_vegetation, exactly what PlaceVegetation places), with no creator
    /// (player-built pieces carry one), standing on the bed or in the corridor as the clearing sees it, and not in the interior. Nothing else: no stumps, logs, drops, creatures, pieces.
    /// Without <c>confirm</c> it only counts. A tree a player grew from a sapling is the wild tree's prefab and cannot be told apart.
    ///
    /// It runs on the authority as a job: waiting for lake shapes (the worker makes them), then one lake's bed (or one stream) scanned per frame, then the removal. A player's request comes
    /// by routed RPC, checked against the server's admin list, and the answer goes back to that player (vanilla's remote-command pipe runs a command in the server's console and prints nothing back).
    /// </summary>
    internal static class ClearBedsCommand
    {
        private const string RequestRpc = "com.wubarrk.betterworlds.lakes.clearbeds";
        private const string ReplyRpc = "com.wubarrk.betterworlds.lakes.clearbedsreply";

        private sealed class Job
        {
            public string Target = "";
            public bool Confirm;
            public long Requester;                 // 0 = this machine's console
            public List<WaterLakeRt> Lakes = new List<WaterLakeRt>();
            public List<River> Streams = new List<River>();
            public int Scanned;
            public readonly HashSet<ZDO> Found = new HashSet<ZDO>();
            public readonly Dictionary<string, int> PerBed = new Dictionary<string, int>();
            public readonly List<string> Dry = new List<string>();
            public Dictionary<int, string>? Vegetation;
            public readonly Stopwatch Started = Stopwatch.StartNew();
        }

        private static Job? job;
        private static ZRoutedRpc? registeredOn;
        private static readonly List<ZDO> Sector = new List<ZDO>();
        private static readonly SimulationDistance JustTheZone = new SimulationDistance(0, 0, classic: true);

        public static void Reset() { job = null; registeredOn = null; }

        /// <summary>Main thread, every frame.</summary>
        public static void Tick(float budgetMs)
        {
            ZRoutedRpc? rpc = ZRoutedRpc.instance;
            if (rpc != null && !ReferenceEquals(rpc, registeredOn))
            {
                try
                {
                    rpc.Register<string, bool>(RequestRpc, RPC_Request);
                    rpc.Register<string>(ReplyRpc, RPC_Reply);
                }
                catch (Exception ex) { Log.Warn($"clearbeds: register failed: {ex.Message}"); }
                registeredOn = rpc;
                job = null;
            }
            if (job == null) return;
            try { Advance(); }
            catch (Exception ex)
            {
                Job j = job; job = null;
                Reply(j.Requester, $"bw_water clearbeds {j.Target}: failed ({ex.Message}); nothing more was removed");
                Log.Error($"clearbeds: {ex}");
            }
        }

        /// <summary>The console command. Returns what to print now; the result follows when the job is done.</summary>
        public static string Command(string target, bool confirm)
        {
            if (string.IsNullOrEmpty(target))
                return "bw_water clearbeds <lake|stream id|all> - count the trees, rocks, bushes and pickables standing on lake beds and in stream corridors in explored ground\n" +
                       "bw_water clearbeds <lake|stream id|all> confirm - remove them (host or admin only; cannot be undone)";
            if (!DrainService.IsAuthority)
            {
                ZRoutedRpc? rpc = ZRoutedRpc.instance;
                if (rpc == null || ZNet.instance == null || ZNet.instance.GetServerPeer() == null) return "bw_water clearbeds: not connected";
                rpc.InvokeRoutedRPC(RequestRpc, target, confirm);   // no target: the server
                return "bw_water clearbeds: sent to the server (admins only); the answer arrives here";
            }
            return Start(target, confirm, 0L);
        }

        private static string Start(string target, bool confirm, long requester)
        {
            if (job != null) return $"bw_water clearbeds: busy with '{job.Target}', try again in a moment";
            if (WorldGenerator.instance == null || ZDOMan.instance == null || ZoneSystem.instance == null) return "bw_water clearbeds: no world loaded";
            var j = new Job { Target = target, Confirm = confirm, Requester = requester };
            bool all = target.Equals("all", StringComparison.OrdinalIgnoreCase);
            foreach (WaterLakeRt rt in WaterRuntime.Lakes)
                if (!rt.IsSea && (all || rt.L.Id.Equals(target, StringComparison.OrdinalIgnoreCase))) j.Lakes.Add(rt);
            RiverSet set = RiverSet.Current;
            foreach (River r in set.Rivers)
                if (r.Carves && r.Kind == RiverKind.Stream && (all || r.Id.Equals(target, StringComparison.OrdinalIgnoreCase))) j.Streams.Add(r);
            if (j.Lakes.Count == 0 && j.Streams.Count == 0) return $"bw_water clearbeds: no lake or stream named '{target}' (bw_water list shows them)";
            job = j;
            int toShape = j.Lakes.Count(r => ShapeService.Status(r.L, out _) != ShapeState.Ready);
            Log.Info($"clearbeds: {(confirm ? "removing" : "counting")} on {j.Lakes.Count} lake bed(s) and {j.Streams.Count} stream(s) for {(requester == 0 ? "the local console" : "peer " + requester)}");
            return $"bw_water clearbeds {target}: {(confirm ? "removing" : "counting")} on {j.Lakes.Count} lake bed(s) and {j.Streams.Count} stream(s)" +
                   (toShape > 0 ? $", shaping {toShape} first" : "") + "; the result follows in a moment";
        }

        private static void Advance()
        {
            Job j = job!;
            if (WorldGenerator.instance == null || ZDOMan.instance == null || ZoneSystem.instance == null)
            {
                job = null;
                Reply(j.Requester, $"bw_water clearbeds {j.Target}: the world went away; nothing was removed");
                return;
            }
            // 1. wait for the shapes the worker is making
            foreach (WaterLakeRt rt in j.Lakes)
            {
                LakeShape? s = ShapeService.TryGet(rt.L, 0f);
                if (s != null) { rt.Shape = s; continue; }
                ShapeState st = ShapeService.Status(rt.L, out _);
                if (st == ShapeState.Failed) continue;
                return;
            }
            // 2. one bed (or stream) a frame
            j.Vegetation ??= VegetationPrefabs();
            int total = j.Lakes.Count + j.Streams.Count;
            if (j.Scanned < total)
            {
                int k = j.Scanned++;
                if (k < j.Lakes.Count) ScanLake(j, j.Lakes[k]); else ScanStream(j, j.Streams[k - j.Lakes.Count]);
                return;
            }
            // 3. the removal, and the answer
            job = null;
            int removed = 0;
            if (j.Confirm)
            {
                long me = ZDOMan.GetSessionID();
                foreach (ZDO z in j.Found)
                {
                    if (!z.IsValid()) continue;
                    if (!z.IsOwner()) z.SetOwner(me);   // DestroyZDO only sends for an owner
                    ZDOMan.instance.DestroyZDO(z);
                    removed++;
                }
            }
            Reply(j.Requester, Report(j, removed));
        }

        private static Dictionary<int, string> VegetationPrefabs()
        {
            var d = new Dictionary<int, string>();
            foreach (var v in ZoneSystem.instance.m_vegetation)
                if (v != null && v.m_prefab != null) d[v.m_prefab.name.GetStableHashCode()] = v.m_prefab.name;
            return d;
        }

        private static bool Wild(Job j, ZDO z) => j.Vegetation!.ContainsKey(z.GetPrefab()) && z.GetLong(ZDOVars.s_creator) == 0L && z.GetPosition().y < 2500f;

        private static void ScanLake(Job j, WaterLakeRt rt)
        {
            LakeShape? s = rt.Shape;
            if (s == null || s.Failed != null || s.Wet == null) { j.Dry.Add(rt.L.Id); return; }
            float pad = WaterClearing.PadFor(s.Step);
            Vector2s a = ZoneSystem.GetZone(new Vector3(s.X0 - pad, 0f, s.Z0 - pad));
            Vector2s b = ZoneSystem.GetZone(new Vector3(s.Cx(s.Nx - 1) + pad, 0f, s.Cz(s.Nz - 1) + pad));
            int n = 0;
            for (int zy = a.y; zy <= b.y; zy++)
                for (int zx = a.x; zx <= b.x; zx++)
                {
                    Sector.Clear();
                    ZDOMan.instance.FindSectorObjects(new Vector2s(zx, zy), JustTheZone, Sector);
                    foreach (ZDO z in Sector)
                    {
                        if (z == null || !Wild(j, z)) continue;
                        Vector3 p = z.GetPosition();
                        if (!s.InBed(p.x, p.z, pad)) continue;
                        if (j.Found.Add(z)) n++;
                    }
                }
            if (n > 0) j.PerBed["lake " + rt.L.Id] = n;
        }

        private static void ScanStream(Job j, River r)
        {
            RiverSet set = RiverSet.Current;
            // the zones the corridor touches
            var zones = new HashSet<long>();
            double reach = r.Clear + 40.0;
            for (int i = 0; i < r.Points.Length - 1; i++)
            {
                RiverPoint p = r.Points[i], q = r.Points[i + 1];
                double len = Math.Sqrt(((double)q.X - p.X) * ((double)q.X - p.X) + ((double)q.Z - p.Z) * ((double)q.Z - p.Z));
                int steps = Math.Max(1, (int)Math.Ceiling(len / 32.0));
                for (int k = 0; k <= steps; k++)
                {
                    double f = (double)k / steps;
                    double x = p.X + (q.X - p.X) * f, z = p.Z + (q.Z - p.Z) * f;
                    Vector2s lo = ZoneSystem.GetZone(new Vector3((float)(x - reach), 0f, (float)(z - reach)));
                    Vector2s hi = ZoneSystem.GetZone(new Vector3((float)(x + reach), 0f, (float)(z + reach)));
                    for (int zy = lo.y; zy <= hi.y; zy++) for (int zx = lo.x; zx <= hi.x; zx++) zones.Add(((long)zx << 32) ^ (uint)zy);
                }
            }
            int n = 0;
            foreach (long key in zones)
            {
                Sector.Clear();
                ZDOMan.instance.FindSectorObjects(new Vector2s((int)(key >> 32), unchecked((int)(key & 0xFFFFFFFFL))), JustTheZone, Sector);
                foreach (ZDO z in Sector)
                {
                    if (z == null || !Wild(j, z)) continue;
                    Vector3 p = z.GetPosition();
                    if (!set.CoversClear(p.x, p.z)) continue;
                    if (j.Found.Add(z)) n++;
                }
            }
            if (n > 0) j.PerBed["stream " + r.Id] = n;
        }

        private static string Report(Job j, int removed)
        {
            var kinds = j.Found.GroupBy(z => z.GetPrefab())
                               .Select(g => (name: j.Vegetation!.TryGetValue(g.Key, out string? nm) ? nm : g.Key.ToString(), count: g.Count()))
                               .OrderByDescending(k => k.count).ToList();
            var sb = new StringBuilder($"bw_water clearbeds {j.Target}: ");
            if (j.Found.Count == 0) sb.Append($"nothing stands on {j.Lakes.Count - j.Dry.Count} lake bed(s) and {j.Streams.Count} stream(s) in explored ground");
            else
            {
                sb.Append(j.Confirm ? $"removed {removed} object(s)" : $"{j.Found.Count} object(s) stand on the bed(s)");
                sb.Append(": ").Append(string.Join(", ", kinds.Take(8).Select(k => $"{k.name} x{k.count}")));
                if (kinds.Count > 8) sb.Append($", and {kinds.Count - 8} more kind(s)");
                if (j.PerBed.Count > 1)
                    sb.Append("\n  by bed: ").Append(string.Join(", ", j.PerBed.OrderByDescending(kv => kv.Value).Take(10).Select(kv => $"{kv.Key} {kv.Value}")))
                      .Append(j.PerBed.Count > 10 ? $", and {j.PerBed.Count - 10} more" : "");
                if (!j.Confirm) sb.Append($"\n  run `bw_water clearbeds {j.Target} confirm` to remove them (cannot be undone)");
            }
            if (j.Dry.Count > 0) sb.Append($"\n  skipped {j.Dry.Count} lake(s) whose point is dry: {string.Join(", ", j.Dry.Take(5))}");
            sb.Append($" ({j.Started.Elapsed.TotalSeconds:0.0} s)");
            return sb.ToString();
        }

        private static void Reply(long requester, string text)
        {
            Log.Info(text.Replace("\n", " |"));
            if (requester == 0L)
            {
                if (global::Console.instance != null) global::Console.instance.Print(text);
                return;
            }
            try { ZRoutedRpc.instance?.InvokeRoutedRPC(requester, ReplyRpc, text); }
            catch (Exception ex) { Log.Warn($"clearbeds: answering peer {requester} failed: {ex.Message}"); }
        }

        private static void RPC_Request(long sender, string target, bool confirm)
        {
            if (!DrainService.IsAuthority) return;
            string answer;
            try
            {
                ZNetPeer? peer = ZNet.instance.GetPeer(sender);
                if (peer == null || peer.m_socket == null || !ZNet.instance.IsAdmin(peer.m_socket.GetHostName()))
                {
                    answer = "bw_water clearbeds: you are not on the server's adminlist";
                    Log.Warn($"clearbeds: refused peer {sender} ({(peer?.m_socket != null ? peer.m_socket.GetHostName() : "unknown")}): not an admin");
                }
                else answer = Start(target ?? "", confirm, sender);
            }
            catch (Exception ex) { answer = $"bw_water clearbeds: the server failed ({ex.Message})"; Log.Warn($"clearbeds: {ex}"); }
            try { ZRoutedRpc.instance.InvokeRoutedRPC(sender, ReplyRpc, answer); } catch (Exception) { /* the requester left */ }
        }

        private static void RPC_Reply(long sender, string text)
        {
            if (DrainService.IsAuthority) return;
            Log.Info(text.Replace("\n", " |"));
            if (global::Console.instance != null) global::Console.instance.Print(text);
        }
    }
}
