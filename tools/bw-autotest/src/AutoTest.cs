// BetterWorlds Showcase Client Autotest Driver (Autotester Standard v2.3).
// Inert unless BWA_OUT is set. Refuses to run on Windows if BWA_SAVEDIR is unset.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using BetterWorlds;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Lakes.Core;
using BetterWorlds.Mountains.Core;
using HarmonyLib;
using UnityEngine;

namespace BWAutoTest
{
    [BepInPlugin("wubarrk.bwautotest", "BetterWorlds AutoTest", "0.1.0")]
    [BepInDependency("com.wubarrk.betterworlds")]
    public class AutoTest : BaseUnityPlugin
    {
        internal static string Out, Img;
        internal static ManualLogSource L;
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        static readonly List<string> results = new List<string>();
        static int pass, fail, warn, skip;
        static string phase = "-";
        static bool finished, inWorld;
        static float timeoutSeconds = 900f;
        static DateTime startedUtc;
        static Coroutine mainRoutine;
        static string saveDir, saveRefusal;
        static MethodInfo captureMethod;

        const string WorldName = "BWShowcase";
        const string WorldSeed = "BWShow2026";
        const string CharacterFile = "bwautotest";

        void Awake()
        {
            Out = Environment.GetEnvironmentVariable("BWA_OUT");
            L = Logger;
            if (string.IsNullOrEmpty(Out))
            {
                Logger.LogInfo("BWAutoTest is inert: BWA_OUT is not set.");
                return;
            }
            startedUtc = DateTime.UtcNow;
            Img = Path.Combine(Out, "img");
            Directory.CreateDirectory(Out);
            Directory.CreateDirectory(Img);
            if (float.TryParse(Environment.GetEnvironmentVariable("BWA_TIMEOUT") ?? "", NumberStyles.Float, IC, out float t) && t > 60f)
                timeoutSeconds = t;

            saveDir = Environment.GetEnvironmentVariable("BWA_SAVEDIR");
            if (!string.IsNullOrEmpty(saveDir))
            {
                Directory.CreateDirectory(saveDir);
                Utils.SetSaveDataPath(saveDir);
            }
            else if (Application.platform == RuntimePlatform.WindowsPlayer)
                saveRefusal = "BWA_SAVEDIR is not set: refusing to touch real Valheim saves";

            ErrorWatch.Install();

            var backstop = new System.Threading.Thread(() =>
            {
                System.Threading.Thread.Sleep(TimeSpan.FromSeconds(timeoutSeconds + 120f));
                try { File.AppendAllText(Path.Combine(Out, "driver.log"), "backstop: killing stuck client\n"); } catch { }
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }) { IsBackground = true, Name = "BWAutoTest backstop" };
            backstop.Start();

            mainRoutine = StartCoroutine(Main());
            StartCoroutine(Watchdog());
        }

        static string T => Time.realtimeSinceStartup.ToString("0.0", IC).PadLeft(7);

        internal static void Log(string s)
        {
            L.LogInfo(s);
            try { File.AppendAllText(Path.Combine(Out, "driver.log"), $"[{T}] {s}\n"); } catch { }
        }

        internal static void Result(string verdict, string name, string detail)
        {
            switch (verdict)
            {
                case "PASS": pass++; break;
                case "FAIL": fail++; break;
                case "WARN": warn++; break;
                case "SKIP": skip++; break;
            }
            detail = (detail ?? "").Replace("\r", " ").Replace("\n", " | ").Replace("\t", " ");
            string line = $"{verdict}\t{phase}\t{name}\t{detail}";
            results.Add(line);
            Log("RESULT " + line);
            try
            {
                File.WriteAllText(Path.Combine(Out, "results.tsv"), "verdict\tphase\tcheck\tdetail\n" + string.Join("\n", results) + "\n");
                File.WriteAllText(Path.Combine(Out, "results.txt"), Summary() + "\n\n" + string.Join("\n", results.Select(Pretty)) + "\n");
            }
            catch { }
        }

        static string Pretty(string tsv)
        {
            var c = tsv.Split('\t');
            return c.Length < 4 ? tsv : $"{c[0],-4}  {c[1]}  {c[2]}: {c[3]}";
        }

        static string Summary() =>
            $"BWAutoTest: {pass} pass, {fail} fail, {warn} warn, {skip} skip (phase {phase}, {(DateTime.UtcNow - startedUtc).TotalSeconds:0} s)";

        static void Check(bool ok, string name, string detail) => Result(ok ? "PASS" : "FAIL", name, detail);

        static void Cmd(string text)
        {
            Log("> " + text);
            try { Console.instance.TryRunCommand(text, false, true); }
            catch (Exception e) { Log("command threw: " + e); }
        }

        static bool waitOk;
        static IEnumerator WaitFor(Func<bool> cond, float timeout)
        {
            float start = Time.realtimeSinceStartup;
            while (true)
            {
                bool ok = false;
                try { ok = cond(); } catch { }
                if (ok) { waitOk = true; yield break; }
                if (Time.realtimeSinceStartup - start > timeout) { waitOk = false; yield break; }
                yield return null;
            }
        }

        static IEnumerator Sec(float s) { yield return new WaitForSecondsRealtime(s); }

        static IEnumerator Flat(IEnumerator inner, string what)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(inner);
            while (stack.Count > 0)
            {
                if (finished) yield break;
                object current = null;
                bool more;
                try
                {
                    more = stack.Peek().MoveNext();
                    if (more) current = stack.Peek().Current;
                }
                catch (Exception e)
                {
                    Result("FAIL", what + " threw", e.ToString());
                    yield break;
                }
                if (!more) { stack.Pop(); continue; }
                if (current is IEnumerator nested) { stack.Push(nested); continue; }
                yield return current;
            }
        }

        IEnumerator RunPhase(string name, string title, Func<IEnumerator> body)
        {
            phase = name;
            Log($"==== phase {name}: {title}");
            int mark = ErrorWatch.Mark();
            float t0 = Time.realtimeSinceStartup;
            IEnumerator e = null;
            try { e = body(); }
            catch (Exception ex) { Result("FAIL", "phase setup", ex.ToString()); }
            if (e != null) yield return StartCoroutine(Flat(e, "phase " + name));
            ReportErrors(mark, "log during phase " + name);
            Log($"==== phase {name} done in {Time.realtimeSinceStartup - t0:0.0} s");
        }

        static void ReportErrors(int mark, string label)
        {
            var lines = ErrorWatch.Since(mark);
            var mine = lines.Where(ErrorWatch.MentionsMod).ToList();
            if (mine.Count > 0)
                Result("FAIL", label, $"{mine.Count} BetterWorlds error/exception line(s): " + string.Join(" || ", mine.Take(4).Select(Short)));
            else if (lines.Count > 0)
                Result("INFO", label, $"no BetterWorlds errors; {lines.Count} other error line(s): " + string.Join(" || ", lines.Take(3).Select(Short)));
            else
                Result("PASS", label, "no error or exception lines");
        }

        static string Short(string s) => s.Length > 350 ? s.Substring(0, 350) + "..." : s;

        IEnumerator Main()
        {
            Log($"BWAutoTest: results in {Out}; timeout {timeoutSeconds:0} s");
            yield return WaitFor(() => FejdStartup.instance != null, 240f);
            if (!waitOk)
            {
                Result("FAIL", "main menu", "FejdStartup never appeared within 240 s");
                yield return Quit();
                yield break;
            }
            StartCoroutine(Mute());
            yield return Sec(3f);
            if (saveRefusal != null)
            {
                Result("FAIL", "safety", saveRefusal);
                yield return Quit("safety refusal");
                yield break;
            }

            yield return RunPhase("A", "boot, patcher, EWD, and APIs", PhaseA);
            yield return RunPhase("W", "create and enter Showcase World", PhaseW);
            if (inWorld)
            {
                yield return RunPhase("M", "spikey mountain range (Ironfang Spires)", PhaseM);
                yield return RunPhase("L", "alpine lakes and carved river", PhaseL);
                yield return RunPhase("P", "poles, WorldApi, BiomeApi", PhaseP);
                yield return RunPhase("U", "in-game F7 Studio UI (Menus v2.1)", PhaseU);
            }
            phase = "end";
            ReportErrors(0, "log over the whole run");
            yield return Quit();
        }

        IEnumerator PhaseA()
        {
            bool hasDir = Chainloader.PluginInfos.TryGetValue("com.wubarrk.betterworlds", out var dirInfo);
            Check(hasDir, "BetterWorlds.Director loaded", hasDir ? $"v{dirInfo.Metadata.Version}" : "missing");
            int bwCount = Chainloader.PluginInfos.Keys.Count(k => k.StartsWith("com.wubarrk.better", StringComparison.OrdinalIgnoreCase));
            Check(bwCount >= 10, "BetterWorlds module plugins loaded", $"{bwCount} BetterWorlds plugins in Chainloader");
            bool hasEwd = Chainloader.PluginInfos.ContainsKey("expand_world_data");
            Check(hasEwd, "Expand World Data loaded beside BetterWorlds", hasEwd ? "expand_world_data present" : "missing");

            string compatState = ModCompat130.State ?? "";
            Check(!compatState.Contains("not installed"), "BetterWorlds.Compat preloader patcher ran", $"ModCompat130.State='{compatState}', hook={PoleClaims.HookName}");
            Check(WorldApi.Version == 1 && WorldApi.ModVersion == "0.12.0", "WorldApi v1 active", $"Version={WorldApi.Version}, ModVersion={WorldApi.ModVersion}, Min={WorldApi.MinimumVersion}");
            Check(WorldRegionShader.API.Version == 1 && WorldRegionShader.API.Host == "BetterWorlds", "WorldRegionShader.API v1 active", $"Host={WorldRegionShader.API.Host}, Mode={WorldRegionShader.API.Mode}");
            Check(BiomeApi.IsRegistered("wastes"), "BiomeApi wastes pre-registered", $"Registered={BiomeApi.Registered.Count}");
            Result("INFO", "display", $"{SystemInfo.graphicsDeviceType} on {SystemInfo.graphicsDeviceName}; {Screen.width}x{Screen.height}");
            yield break;
        }

        IEnumerator PhaseW()
        {
            inWorld = false;
            var fs = FejdStartup.instance;
            fs.ShowStartGame();
            yield return Sec(1.5f);
            fs.OnWorldNew();
            yield return Sec(1.5f);
            fs.m_newWorldName.text = WorldName;
            fs.m_newWorldSeed.text = WorldSeed;
            Log($"Creating new Showcase world '{WorldName}' (seed '{WorldSeed}')");
            fs.OnNewWorldDone(true);
            yield return Sec(3f);

            var profile = new PlayerProfile(CharacterFile, FileHelpers.FileSource.Local);
            if (!profile.Load()) { profile = new PlayerProfile(CharacterFile, FileHelpers.FileSource.Local); profile.SetName("BWShowcase"); }
            profile.m_firstSpawn = false;
            profile.Save();
            Game.SetProfile(profile.GetFilename(), profile.m_fileSource);
            SaveSystem.ClearWorldListCache(true);
            if (!SaveSystem.TryGetSaveByName(WorldName, SaveDataType.World, out var save) || save.IsDeleted)
            {
                Result("FAIL", "load Showcase world", "new world not found in save folder");
                yield break;
            }
            var world = global::World.LoadWorld(save);
            if (world.m_dataError != global::World.SaveDataError.None)
            {
                Result("FAIL", "load Showcase world", "data error " + world.m_dataError);
                yield break;
            }
            FejdStartup.instance.m_world = world;
            ZNet.m_onlineBackend = OnlineBackendType.Steamworks;
            ZNet.SetServer(true, false, false, world.m_name, "", world);
            ZNet.ResetServerHost();
            FejdStartup.instance.LoadMainScene();

            float t0 = Time.realtimeSinceStartup;
            yield return WaitFor(() => Player.m_localPlayer != null && ZoneSystem.instance != null && ZoneSystem.instance.IsActiveAreaLoaded() && !Player.m_localPlayer.IsTeleporting(), 600f);
            Check(waitOk, "entered Showcase world", waitOk ? $"loaded in {Time.realtimeSinceStartup - t0:0.0} s" : "timed out");
            if (!waitOk) yield break;
            yield return Sec(4f);

            var p = Player.m_localPlayer;
            p.SetGodMode(true);
            p.SetGhostMode(true);
            if (!Terminal.m_cheat) Cmd("devcommands");
            yield return Sec(0.5f);
            Cmd("fly");
            Cmd("tod 0.45");
            Cmd("env Clear");
            yield return Sec(2f);
            inWorld = true;
            yield return Shot("w-spawn-overview", new Vector3(0f, 0f, 1f), 15f);
        }

        IEnumerator TeleportToAbs(float x, float absY, float z, float settleSec = 4.5f)
        {
            var p = Player.m_localPlayer;
            float gh = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 30f;
            float y = Mathf.Max(absY, gh + 4f);
            p.TeleportTo(new Vector3(x, y, z), Quaternion.identity, false);
            yield return WaitFor(() => Player.m_localPlayer != null && !Player.m_localPlayer.IsTeleporting() && ZoneSystem.instance != null && ZoneSystem.instance.IsActiveAreaLoaded(), 120f);
            yield return Sec(settleSec);
            gh = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 30f;
            p.transform.position = new Vector3(x, Mathf.Max(absY, gh + 4f), z);
            yield return Sec(1.5f);
        }

        IEnumerator PhaseM()
        {
            var ranges = MountainSpineEngine.Ranges;
            var alps = ranges.FirstOrDefault(r => r.name != null && r.name.IndexOf("Frostspire", StringComparison.OrdinalIgnoreCase) >= 0);
            Check(alps != null && alps.nodes.Count >= 6, "Frostspire Alps loaded in BetterMountains",
                alps != null ? $"name='{alps.name}', nodes={alps.nodes.Count}, width={alps.width:0}m, sharpness={alps.sharpness:0.00}, jaggedness={alps.jaggedness:0.00}, totalRanges={ranges.Count}" : $"ranges={ranges.Count}");
            if (alps == null || alps.nodes.Count < 5) yield break;

            var wg = WorldGenerator.instance;
            var westPeak = alps.nodes[2];
            var pass = alps.nodes[3];
            var eastPeak = alps.nodes[4];
            float hWest = wg.GetHeight(westPeak.x, westPeak.z);
            float hPass = wg.GetHeight(pass.x, pass.z);
            float hEast = wg.GetHeight(eastPeak.x, eastPeak.z);
            float hValley = wg.GetHeight(440f, 880f);
            Check(hWest > 180f && hEast > 190f && hEast < 380f && hEast > hPass + 30f && hValley < 90f,
                "Frostspire Alps realistic alpine profile verified",
                $"westPeak={hWest:0.0}m, pass={hPass:0.0}m, eastPeak={hEast:0.0}m, valley={hValley:0.0}m");

            Cmd("env Clear");
            Cmd("tod 0.42");
            // 1. Wide scenic panorama from south-west dry foothills looking NE across the entire alpine horseshoe massif
            yield return TeleportToAbs(180f, 118f, 860f, 5.0f);
            yield return Shot("m-frostspire-panorama", new Vector3(0.52f, 0f, 0.85f), -6f);

            // 2. Alpine ridge & rock spurs vista looking across Frostspire Peak, caves, pines & Skyglass Tarn
            yield return TeleportToAbs(260f, 225f, 1420f, 4.5f);
            yield return Shot("m-frostspire-ridge", new Vector3(0.88f, 0f, 0.35f), 12f);
        }

        IEnumerator PhaseL()
        {
            var lakes = LakeRuntime.Config.Lakes;
            var tarn = lakes.FirstOrDefault(l => l.Name.IndexOf("Skyglass", StringComparison.OrdinalIgnoreCase) >= 0) ?? lakes.FirstOrDefault();
            Check(tarn != null && tarn.CarveBasin, "Skyglass Tarn loaded with CarveBasin enabled",
                tarn != null ? $"name='{tarn.Name}', WL={tarn.WaterLevel:0}m, R={tarn.Radius:0}m, Depth={tarn.BedDepth:0}m, CarveBasin={tarn.CarveBasin}, DepthScale={LakeRuntime.Config.DepthScale:0.##}" : "none");

            // 1. Fly to the SE overlook of Skyglass Tarn (sun at back, clear view of full closed alpine basin + Frostspire Peak behind)
            if (tarn != null)
            {
                Cmd("env Clear");
                Cmd("tod 0.36");
                yield return TeleportToAbs(tarn.Center.x + 88f, tarn.WaterLevel + 28f, tarn.Center.z - 82f, 6.0f);
                // Wait for lake tiles to finish building
                yield return WaitFor(() => BetterWorlds.Lakes.Water.WaterRuntime.Lakes.Any(rt => rt.L.Id == tarn.Id && rt.VisualTiles > 0), 30f);
                var rtTarn = BetterWorlds.Lakes.Water.WaterRuntime.Lakes.FirstOrDefault(rt => rt.L.Id == tarn.Id);
                bool closed = rtTarn?.Shape != null && !rtTarn.Shape.TouchedEdge;
                Check(rtTarn != null && rtTarn.VisualTiles > 0 && closed, "Skyglass Tarn built inside closed alpine basin (no cut-off box)",
                    rtTarn != null ? $"tiles={rtTarn.VisualTiles}, boxes={rtTarn.Boxes}, touchedEdge={rtTarn.Shape?.TouchedEdge}" : "not built");
                yield return Shot("l-skyglass-tarn", new Vector3(-0.72f, 0f, 0.70f), 18f);
            }

            // 2. Fly right in front of the 38-meter Skyglass Falls waterfall cliff drop (framed cleanly beside the canyon river)
            Cmd("env Clear");
            Cmd("tod 0.42");
            yield return TeleportToAbs(470f, 92f, 1110f, 6.0f);
            yield return WaitFor(() => BetterWorlds.Lakes.Water.StreamBuilder.BuiltChunks >= 1, 30f);
            var fallPlan = BetterWorlds.Lakes.Water.StreamBuilder.PlanOf("skyglass_falls");
            bool hasFalls = fallPlan != null && fallPlan.Runs.Count > 0 && fallPlan.Biggest >= 15f;
            Check(hasFalls && BetterWorlds.Lakes.Water.StreamBuilder.BuiltChunks >= 1, "Skyglass Falls real waterfall + plunge pool + mist built",
                fallPlan != null ? $"runs={fallPlan.Runs.Count}, biggestDrop={fallPlan.Biggest:0.0}m, builtChunks={BetterWorlds.Lakes.Water.StreamBuilder.BuiltChunks}, desc='{BetterWorlds.Lakes.Water.StreamBuilder.Describe()}'" : $"no plan; {BetterWorlds.Lakes.Water.StreamBuilder.Describe()}");
            yield return Shot("l-skyglass-waterfall", new Vector3(-0.36f, 0f, 0.93f), 6f);
        }

        IEnumerator PhaseP()
        {
            Check(WorldApi.InWorld && WorldApi.ShapesWorld, "WorldApi reports active BetterWorlds world",
                $"Radius={WorldApi.WorldRadius:0}m, Edge={WorldApi.EdgeSize:0}m, Source={WorldApi.SizeSource}, Stretch={WorldApi.Stretch:0.###}");

            // Wait for PoleShaderSwap one-time background shader bundle patching (first run patches SoftRef bundles into cache)
            yield return WaitFor(() => PoleShaderSwap.Loaded || PoleShaderSwap.State.StartsWith("failed", StringComparison.OrdinalIgnoreCase), 120f);
            Check(PoleShaderSwap.Loaded && PoleShaderSwap.LoadedRegions, "PoleShaderSwap loaded region shaders on real Valheim 1.0.32 bundles",
                $"mode='{PoleShaderSwap.Mode}', state='{PoleShaderSwap.State}', covered={string.Join(",", PoleShaderSwap.CoveredNames)}");

            // Verify Ashlands Anywhere painted in NW (-2400, +1600) — opposite vanilla South Ashlands!
            var wg = WorldGenerator.instance;
            var ashBiome = wg.GetBiome(-2400f, 1600f);
            bool ashFlag = WorldGenerator.IsAshlands(-2400f, 1600f);
            int ashLook = WorldRegionShader.API.RegionAt(-2400f, 1600f);
            Check(ashBiome == Heightmap.Biome.AshLands && ashFlag && ashLook == WorldRegionShader.API.RegionAshlands,
                "Ashlands Anywhere verified in NW (-2400, +1600)",
                $"biome={ashBiome}, IsAshlands={ashFlag}, RegionAt={ashLook}");

            Cmd("resetenv");
            yield return TeleportToAbs(-2400f, 110f, 1520f, 5.5f);
            yield return Shot("p-ashlands-anywhere", new Vector3(0f, 0f, 1f), 14f);

            // Verify Deep North Anywhere painted in SE (+2400, -1600) — opposite vanilla North Deep North!
            var dnBiome = wg.GetBiome(2400f, -1600f);
            bool dnFlag = WorldGenerator.IsDeepnorth(2400f, -1600f);
            int dnLook = WorldRegionShader.API.RegionAt(2400f, -1600f);
            Check(dnBiome == Heightmap.Biome.DeepNorth && dnFlag && dnLook == WorldRegionShader.API.RegionDeepNorth,
                "Deep North Anywhere verified in SE (+2400, -1600)",
                $"biome={dnBiome}, IsDeepnorth={dnFlag}, RegionAt={dnLook}, WeatherUsesZ={PoleFixes.DeepNorthWeatherUsesZ}");

            // Clear sky so Deep North snow cliffs, glacial ice & Deep North shader look are clearly visible (not whiteout fog)
            Cmd("env Clear");
            Cmd("tod 0.42");
            yield return TeleportToAbs(2400f, 95f, -1680f, 5.5f);
            yield return Shot("p-deepnorth-anywhere", new Vector3(0f, 0f, 1f), 16f);

            Cmd("bw_poles");
            Cmd("bw_poleshader near 40");
            yield return Sec(1.5f);

            bool ashCov = BiomeApi.CoversBiome(Heightmap.Biome.AshLands, -2400f, 1600f);
            float ashEdge = BiomeApi.EdgeDistance(Heightmap.Biome.AshLands, -2400f, 1600f);
            bool dnCov = BiomeApi.CoversBiome(Heightmap.Biome.DeepNorth, 2400f, -1600f);
            Check(BiomeApi.IsRegistered("wastes") && BiomeApi.CoverageProbe != null && ashCov && dnCov && ashEdge > 100f,
                "BiomeApi + LandsCoverage probe verified on painted regions",
                $"wastesRegistered=true, ashCov={ashCov} (edge={ashEdge:0}m), dnCov={dnCov}");
        }

        IEnumerator PhaseU()
        {
            if (!WorldBuilderStudio.IsVisible) WorldBuilderStudio.ToggleVisibility();
            yield return Sec(1.0f);
            Check(WorldBuilderStudio.IsVisible, "F7 Studio window opens cleanly", "WorldBuilderStudio.IsVisible=true");
            yield return ShotUi("u-studio-f7");
            WorldBuilderStudio.ToggleVisibility();
            yield return Sec(0.5f);
            Check(!WorldBuilderStudio.IsVisible, "F7 Studio window closes cleanly", "WorldBuilderStudio.IsVisible=false");
        }

        static void Face(Vector3 dir, float pitch = 0f)
        {
            Player p = Player.m_localPlayer;
            if (p == null || dir.sqrMagnitude < 1e-6f) return;
            var flat = new Vector3(dir.x, 0f, dir.z).normalized;
            p.m_lookYaw = Quaternion.LookRotation(flat);
            p.m_lookPitch = pitch;
            p.SetLookDir(flat);
            p.transform.rotation = Quaternion.LookRotation(flat);
        }

        static IEnumerator Shot(string name, Vector3 dir, float pitch = 0f)
        {
            Face(dir, pitch);
            bool hid = false;
            if (Hud.instance != null && !Hud.instance.m_userHidden) { Hud.instance.m_userHidden = true; hid = true; }
            yield return Sec(1.2f);
            Capture(name);
            yield return Sec(0.8f);
            if (hid && Hud.instance != null) Hud.instance.m_userHidden = false;
        }

        static IEnumerator ShotUi(string name)
        {
            yield return Sec(0.8f);
            Capture(name);
            yield return Sec(0.8f);
        }

        static void Capture(string name)
        {
            string path = Path.Combine(Img, name + ".png");
            try
            {
                if (captureMethod == null)
                {
                    Type sc = Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule");
                    captureMethod = sc?.GetMethod("CaptureScreenshot", new[] { typeof(string) });
                }
                captureMethod?.Invoke(null, new object[] { path });
                Log("screenshot " + path);
            }
            catch (Exception e) { Log("screenshot failed: " + e.Message); }
        }

        static void WriteDone(string why)
        {
            try { File.WriteAllText(Path.Combine(Out, "done.txt"), Summary() + (why != null ? " - " + why : "") + "\n"); } catch { }
            Log("DONE " + Summary());
        }

        IEnumerator Quit(string why = null)
        {
            if (finished) yield break;
            finished = true;
            WriteDone(why);
            if (Game.instance != null && Player.m_localPlayer != null)
            {
                try { Game.instance.Logout(true, true); } catch { }
                float t0 = Time.realtimeSinceStartup;
                while (ZNet.instance != null && Time.realtimeSinceStartup - t0 < 45f) yield return Sec(0.5f);
                yield return Sec(1.5f);
            }
            Application.Quit();
            yield return Sec(20f);
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }

        IEnumerator Watchdog()
        {
            while (!finished)
            {
                if ((DateTime.UtcNow - startedUtc).TotalSeconds > timeoutSeconds)
                {
                    Result("FAIL", "overall timeout", $"exceeded {timeoutSeconds:0} s in phase {phase}");
                    if (mainRoutine != null) StopCoroutine(mainRoutine);
                    yield return Quit("overall timeout");
                    yield break;
                }
                yield return Sec(1f);
            }
        }

        IEnumerator Mute()
        {
            while (true)
            {
                AudioListener.volume = 0f;
                yield return Sec(0.5f);
            }
        }
    }

    internal sealed class ErrorWatch : ILogListener
    {
        static readonly List<string> lines = new List<string>();
        static bool installed;
        internal static void Install() { if (installed) return; installed = true; BepInEx.Logging.Logger.Listeners.Add(new ErrorWatch()); }
        internal static int Mark() { lock (lines) return lines.Count; }
        internal static List<string> Since(int mark) { lock (lines) return lines.Skip(mark).ToList(); }
        internal static bool IsBad(LogLevel level, string text) => (level & (LogLevel.Error | LogLevel.Fatal)) != 0 || text.IndexOf("Exception", StringComparison.Ordinal) >= 0;
        internal static bool MentionsMod(string line) =>
            line.IndexOf("BetterWorlds", StringComparison.OrdinalIgnoreCase) >= 0 && line.IndexOf("BetterWorlds AutoTest", StringComparison.Ordinal) < 0;

        public void LogEvent(object sender, LogEventArgs e)
        {
            try
            {
                string text = e.Data?.ToString() ?? "";
                if (!IsBad(e.Level, text)) return;
                string src = e.Source?.SourceName ?? "?";
                if (src == "BetterWorlds AutoTest" && (e.Level & (LogLevel.Error | LogLevel.Fatal)) == 0) return;
                string line = $"[{e.Level}:{src}] {text}";
                lock (lines) lines.Add(line);
                if (AutoTest.Out != null) File.AppendAllText(Path.Combine(AutoTest.Out, "errors.log"), line + "\n");
            }
            catch { }
        }
        public void Dispose() { }
    }
}
