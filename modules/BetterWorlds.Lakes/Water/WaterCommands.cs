// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Lakes.Rivers;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// The <c>bw_water</c> console command (replaces Tarn's <c>tarn</c>): list | info | here | at | remove | depth | streams | clearbeds | drain | bake | reload. Anything that changes lakes.json or
    /// rivers.json is for the host or an admin and is refused on a remote client (the files are the server's; run it on the server console).
    /// </summary>
    internal static class WaterCommands
    {
        public const string Name = "bw_water";
        private static readonly CultureInfo C = CultureInfo.InvariantCulture;

        private const string Help =
            "bw_water here [radius=120] [margin=0.3] - make a lake of the hollow you stand in, up to just under its spill point\n" +
            "bw_water at <x> <z> [radius] [margin] - the same at a point\n" +
            "bw_water list [n] - the n nearest lakes (default 10) and whether they are built\n" +
            "bw_water remove <id> - delete a lake\n" +
            "bw_water depth [scale] - how deep lakes look (colour, foam, waves); live\n" +
            "bw_water streams - the streams and falls that are planned and built\n" +
            "bw_water clearbeds <lake|stream|all> [confirm] - count (then remove) trees, rocks and bushes already standing on lake beds and in stream corridors\n" +
            "bw_water drain [n] | drain reset <lake|all> - the drain: levels, cuts and flow\n" +
            "bw_water bake <lake|all> - plan the lake's automatic stream and write it into rivers.json as an ordinary stream (design mode)\n" +
            "bw_water reload - read lakes.json and rivers.json again\n" +
            "bw_water info - the zone water template, the body mode, patches and shapes";

        public static void Register()
        {
            try
            {
                new Terminal.ConsoleCommand(Name, "Lakes, rivers and streams: here | at | list | remove | depth | streams | clearbeds | drain | bake | reload | info",
                    args => Run(args),
                    isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                    optionsFetcher: () => new List<string> { "here", "at", "list", "remove", "depth", "streams", "clearbeds", "drain", "bake", "reload", "info" },
                    alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not register the {Name} console command: {ex.Message}");
            }
        }

        /// <summary>Vanilla builds its command table when the terminal first opens; commands made before that are kept, but register again to be sure.</summary>
        [HarmonyPatch(typeof(Terminal), "InitTerminal")]
        internal static class Patch_Terminal_InitTerminal
        {
            private static void Postfix() => Register();
        }

        private static void Run(Terminal.ConsoleEventArgs args)
        {
            try
            {
                string sub = args.Args.Length > 1 ? args.Args[1].ToLowerInvariant() : "help";
                switch (sub)
                {
                    case "at":
                        if (args.Args.Length < 4) { args.Context.AddString("bw_water at <x> <z> [radius] [margin]"); return; }
                        args.Context.AddString(Here(new Vector3(float.Parse(args.Args[2], C), 0f, float.Parse(args.Args[3], C)),
                            args.Args.Length > 4 ? float.Parse(args.Args[4], C) : 120f, args.Args.Length > 5 ? float.Parse(args.Args[5], C) : 0.3f));
                        return;
                    case "here":
                        if (Player.m_localPlayer == null) { args.Context.AddString("no local player"); return; }
                        args.Context.AddString(Here(Player.m_localPlayer.transform.position,
                            args.Args.Length > 2 ? float.Parse(args.Args[2], C) : 120f, args.Args.Length > 3 ? float.Parse(args.Args[3], C) : 0.3f));
                        return;
                    case "list": args.Context.AddString(ListLakes(args.Args.Length > 2 ? int.Parse(args.Args[2], C) : 10)); return;
                    case "remove": args.Context.AddString(Remove(args.Args.Length > 2 ? args.Args[2] : "")); return;
                    case "depth": args.Context.AddString(Depth(args.Args.Length > 2 ? args.Args[2] : null)); return;
                    case "streams": args.Context.AddString(Streams()); return;
                    case "info": args.Context.AddString(Info()); return;
                    case "reload": args.Context.AddString(Reload()); return;
                    case "drain": args.Context.AddString(DrainService.Command(args.Args)); return;
                    case "bake": args.Context.AddString(Bake(args.Args.Length > 2 ? args.Args[2] : "")); return;
                    case "clearbeds":
                        args.Context.AddString(ClearBedsCommand.Command(args.Args.Length > 2 ? args.Args[2] : "",
                            args.Args.Length > 3 && args.Args[3].Equals("confirm", StringComparison.OrdinalIgnoreCase)));
                        return;
                    default:
                        args.Context.AddString(Help);
                        return;
                }
            }
            catch (Exception ex)
            {
                args.Context.AddString("bw_water: " + ex.Message);
                Log.Warn(ex.ToString());
            }
        }

        private static bool CanChange(out string why)
        {
            why = "";
            if (!WorldConfigStore.InWorld) { why = "bw_water: no world is loaded"; return false; }
            if (WorldConfigStore.IsRemoteClient) { why = "bw_water: the lakes are the server's; run this on the server (or host) console"; return false; }
            if (!StudioAuthority.CanEditWorld) { why = "bw_water: host or admin only"; return false; }
            return true;
        }

        private static Func<float, float, float>? Natural()
        {
            WorldGenerator? wg = WorldGenerator.instance;
            return wg == null ? null : (x, z) => wg.GetHeight(x, z);
        }

        // ------------------------------------------------------------------ here / at

        /// <summary>Fills the hollow around a point up to just under its spill point (Tarn's `tarn here`) and writes it into lakes.json as a lake with a Box from the flood.</summary>
        internal static string Here(Vector3 p, float radius, float margin)
        {
            if (!CanChange(out string why)) return why;
            Func<float, float, float>? ground = Natural();
            if (ground == null) return "bw_water: no world generator";
            radius = Mathf.Clamp(radius, 20f, 600f);
            margin = Mathf.Clamp(margin, 0f, 5f);
            float sea = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            float step = radius > 200f ? 4f : 2f;
            Spill.Result? r;
            using (RiverCarve.Suppress()) r = Spill.Compute(ground, p.x, p.z, radius, step, margin);
            if (r == null) return "no spill found (unexpected)";
            if (r.Level <= sea + 0.2f) return $"this hollow drains to the sea: it spills at {r.SpillHeight:0.0} m, the sea is {sea:0.0} m";
            if (r.WetCells == 0) return $"you are not in a hollow: it would spill at {r.SpillHeight:0.0} m and the ground here is higher. Stand in the low part.";
            LakeConfig cfg = LakeRuntime.Config;
            if (cfg.Lakes.Count >= LakeConfig.MaxLakes) return $"lakes.json already has {LakeConfig.MaxLakes} lakes";
            int k = 1;
            while (cfg.Lakes.Any(x => x.Id == "lake" + k)) k++;
            float pad = 16f;
            float minX = Mathf.Min(r.MinX - pad, p.x - pad), maxX = Mathf.Max(r.MaxX + pad, p.x + pad), minZ = Mathf.Min(r.MinZ - pad, p.z - pad), maxZ = Mathf.Max(r.MaxZ + pad, p.z + pad);
            var d = new LakeDefinition
            {
                Id = "lake" + k,
                Name = "Lake " + k,
                Center = new Vector3(p.x, r.Level, p.z),
                WaterLevel = r.Level,
                CurrentLevel = r.Level,
                Radius = Mathf.Clamp(Mathf.Max(maxX - minX, maxZ - minZ) / 2f / 1.35f, LakeDefinition.MinRadius, LakeDefinition.MaxRadius),
                BedDepth = Mathf.Clamp(r.Depth, LakeDefinition.MinBed, LakeDefinition.MaxBed),
                Box = new LakeBox { MinX = minX, MinZ = minZ, MaxX = maxX, MaxZ = maxZ },
                HasRiverOutlet = true,
                HasWaterfall = true
            };
            d.Normalize();
            cfg.Lakes.Add(d);
            WaterRuntime.AddOrReplaceLake(d);
            LakeRuntime.MarkDirty();
            return $"{d.Id}: level {r.Level:0.00} m (spills at {r.SpillHeight:0.00}), deepest {r.Depth:0.0} m, {r.AreaM2:0} m2 wet. Saved to lakes.json" +
                   (LakeRuntime.Config.LakeBedClearing ? ". Trees already standing here stay (bw_water clearbeds removes them); zones generated from now on keep its bed clear" : "");
        }

        private static string Remove(string id)
        {
            if (!CanChange(out string why)) return why;
            if (string.IsNullOrEmpty(id)) return "bw_water remove <id|all>";
            LakeConfig cfg = LakeRuntime.Config;
            var gone = cfg.Lakes.Where(l => id == "all" || l.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (LakeDefinition l in gone) { LakeRuntime.RemoveBody(l); cfg.Lakes.Remove(l); WaterRuntime.RemoveLake(l.Id); }
            if (gone.Count > 0) LakeRuntime.MarkDirty();
            return $"removed {gone.Count} lake(s)";
        }

        private static string Depth(string? value)
        {
            LakeConfig cfg = LakeRuntime.Config;
            if (value == null)
                return $"depth scale {cfg.DepthScale:0.##}: the water shader sees each lake at that share of its real depth (colour, foam and waves reach full at 10 m). Try 0.2 (calm, green) to 1 (sea-like). bw_water depth <value>";
            if (!CanChange(out string why)) return why;
            cfg.DepthScale = Mathf.Clamp(float.Parse(value, C), 0f, 3f);
            WaterAccess.DepthScale = cfg.DepthScale;
            int n = WaterAccess.Reapply();
            LakeRuntime.MarkDirty();
            return $"depth scale {cfg.DepthScale:0.##} (saved in lakes.json, reaches every player), {n} lake volume(s) updated";
        }

        // ------------------------------------------------------------------ list / info / streams / reload

        private static string ListLakes(int max)
        {
            List<WaterLakeRt> lakes = WaterRuntime.Lakes;
            if (lakes.Count == 0) return "no lakes in this world (lakes.json)";
            WaterRuntime.ListenerPosition(out Vector3 at);
            var ordered = lakes.OrderBy(r => r.L.DistanceTo(at.x, at.z)).ToList();
            var sb = new StringBuilder($"{lakes.Count} lake(s), {lakes.Count(r => r.Built && r.Failed == null)} built (nearest first), bodies '{WaterRuntime.Mode}':\n");
            foreach (WaterLakeRt r in ordered.Take(max))
                sb.Append($"{r.L.Id} \"{r.L.Name}\": ({r.L.X:0}, {r.L.Z:0}) level {r.L.Level:0.0}, {r.L.DistanceTo(at.x, at.z):0} m away, {WaterRuntime.StatusLine(r)}\n");
            return sb.ToString().TrimEnd();
        }

        private static string Streams()
        {
            RiverSet set = RiverSet.Current;
            var sb = new StringBuilder(set.Describe()).Append('\n').Append(StreamBuilder.Describe());
            foreach (River r in set.Rivers.Take(20))
            {
                StreamPlan? plan = StreamBuilder.PlanOf(r.Id);
                sb.Append($"\n  {(r.Kind == RiverKind.River ? "river " : "stream")} {r.Id}: {r.Points.Length} pts, {r.Length:0} m{(r.Enabled ? "" : ", off")}{(r.NoGroove ? ", no groove" : "")}");
                if (plan != null) sb.Append($", drops {plan.Drop:0.#} m, {plan.Runs.Count} fall(s), ends {plan.End}");
            }
            if (set.Rivers.Count > 20) sb.Append($"\n  ... and {set.Rivers.Count - 20} more");
            return sb.ToString();
        }

        private static string Info()
        {
            var sb = new StringBuilder();
            WaterVolume? wv = WaterTemplate.Get();
            sb.Append(wv != null ? "zone water template: " + WaterTemplate.Describe(wv) : "no zone water template found").Append('\n');
            sb.Append($"mode: lake bodies '{WaterRuntime.Mode}'{(WaterRuntime.TarnPresent ? " (Tarn is installed: none built)" : "")}; patches: {BetterLakesModule.PatchStatus}\n");
            sb.Append($"water layer: {LayerMask.LayerToName(WaterLayers.Volume)}; clearing: lake beds {(WaterClearing.Enabled ? "on" : "off")}, registered with the Director's seam: {WaterClearing.Registered}; {VegetationClear.PatchSummary()}\n");
            sb.Append($"shapes: {ShapeService.Count} made, {ShapeService.Pending} pending; {StreamBuilder.Describe()}; {MapWater.LastSummary}\n");
            sb.Append($"rivers: {RiverSet.Current.Describe()}\n");
            sb.Append(DrainService.IsAuthority ? "this machine decides the drain" : "the drain is decided by the server");
            return sb.ToString();
        }

        private static string Reload()
        {
            if (!CanChange(out string why) && WorldConfigStore.IsRemoteClient) return why;
            BetterLakesModule? m = BetterLakesModule.Instance;
            if (m == null) return "bw_water: the module is not running";
            m.OnExternalFileChanged(LakeRuntime.FileName, "");
            m.OnExternalFileChanged(RiverFile.FileName, "");
            return "lakes.json and rivers.json read again; nearby water rebuilds now";
        }

        // ------------------------------------------------------------------ bake

        internal static string Bake(string target)
        {
            if (string.IsNullOrEmpty(target)) return "bw_water bake <lake|all> - plan the automatic stream of a lake and write it into rivers.json as an ordinary stream (design mode, host or admin)";
            if (!CanChange(out string why)) return why;
            if (!RiversDesign.CanEdit(out string why2)) return "bw_water bake: " + why2;
            LakeConfig cfg = LakeRuntime.Config;
            var targets = WaterRuntime.Lakes.Where(r => !r.IsSea && r.L.HasRiverOutlet && (target == "all" || r.L.Id.Equals(target, StringComparison.OrdinalIgnoreCase))).ToList();
            if (targets.Count == 0) return $"bw_water bake: no lake '{target}' that may have a stream (HasRiverOutlet)";
            RiverSet set = RiverSet.Current;
            int queued = 0, waiting = 0;
            foreach (WaterLakeRt rt in targets)
            {
                WaterLake l = rt.L.Copy();
                l.ClearCut(); l.Level = l.MapLevel; l.Flow = 0f;                       // bake the lake at its full level, from its natural outlet
                LakeShape? shape = ShapeService.TryGet(rt.L, 0f);
                if (shape == null || Mathf.Abs(shape.FloodLevel - l.Level) > ShapeService.LevelTolerance) { waiting++; continue; }
                var others = new List<LakeBoxRef>();
                foreach (WaterLakeRt o in WaterRuntime.Lakes) if (o != rt && !o.IsSea) others.Add(new LakeBoxRef(o.L.Id, o.L.MinX, o.L.MinZ, o.L.MaxX, o.L.MaxZ, o.L.Level));
                var st = new StreamSettings { Width = cfg.AutoStreamWidth, Depth = cfg.AutoStreamDepth, MaxLength = cfg.AutoStreamMaxLength, FallSlope = set.Settings.FallSlope };
                LakeBoxRef[] oa = others.ToArray();
                float sea = set.SeaLevel;
                string lakeId = l.Id, lakeName = l.Name;
                bool ok = StreamPlanService.Request(new StreamPlanService.Job
                {
                    Key = "bake:" + lakeId, Stamp = 0,
                    Work = (g, ct) => StreamPlanner.FromLake(l, shape, st, g, oa, sea, ct),
                    Done = plan => Baked(lakeId, lakeName, plan, st)
                });
                if (ok) queued++; else waiting++;
            }
            if (queued == 0 && waiting > 0) return "bw_water bake: the lake shapes are still being made (or a bake is already running); run it again in a moment";
            return $"bw_water bake: planning {queued} stream(s) on a worker thread{(waiting > 0 ? $", {waiting} lake(s) not ready yet (run it again)" : "")}; each is written to rivers.json when it is done";
        }

        private static void Baked(string lakeId, string lakeName, StreamPlan plan, StreamSettings st)
        {
            if (!plan.Valid) { global::Console.instance?.Print($"bw_water bake: lake '{lakeId}' has no stream: {plan.Why}"); Log.Info($"bake: lake '{lakeId}' has no stream: {plan.Why}"); return; }
            List<RiverPoint> points = StreamPlanner.Bake(plan, 8f, st.Width);
            if (points.Count < 2) { global::Console.instance?.Print($"bw_water bake: lake '{lakeId}': the path was too short"); return; }
            var r = new River
            {
                Id = BakeId(lakeId),
                Name = lakeName + " outlet",
                Kind = RiverKind.Stream,
                Source = "lake:" + lakeId,
                Mouth = plan.End.StartsWith("in the sea", StringComparison.Ordinal) ? "sea" : plan.End.StartsWith("in lake '", StringComparison.Ordinal) ? "lake:" + plan.End.Substring(9).TrimEnd('\'') : null,
                Enabled = true,
                Depth = st.Depth,
                HasDepth = true,
                Clear = RiversDesign.WorkingSettings.BedShore,
                Points = points.ToArray()
            };
            r.RecomputeLength();
            if (RiversDesign.AddBaked(r, out string message))
                global::Console.instance?.Print($"bw_water bake: lake '{lakeId}' -> stream '{r.Id}': {r.Points.Length} points, {r.Length:0} m, drops {plan.Drop:0} m, ends {plan.End}. {message}");
            else global::Console.instance?.Print($"bw_water bake: lake '{lakeId}': {message}");
        }

        private static string BakeId(string lakeId)
        {
            var sb = new StringBuilder("bake-");
            foreach (char c in lakeId) sb.Append((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-' ? c : '-');
            return sb.Length > 40 ? sb.ToString(0, 40) : sb.ToString();
        }
    }
}
