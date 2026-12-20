// New for BetterWorlds (ROADS-DESIGN 3.7). bw_roads: status, check, sweep, rebuild, import.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Routes.Core;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Routes.Roads;

/// <summary>
/// <c>bw_roads status | check [n] | sweep [confirm] | rebuild | import &lt;uo|valtima|routes|roads&gt; &lt;file&gt; [streets] [replace]</c>.
/// <c>check</c> is VALtima's <c>roadpaint</c> test in the game: it samples road points and asks the game's own terrain whether each is cleared (red, green or blue over half) and whether vegetation is kept off it.
/// </summary>
internal static class RoadConsole
{
    public const string Command = "bw_roads";
    private const string Usage = "bw_roads status | check [n] | sweep [confirm] | rebuild | import <uo|valtima|routes|roads> <file> [streets] [replace]";

    public static void Register()
    {
        try
        {
            new Terminal.ConsoleCommand(Command, "Roads built into world generation: " + Usage,
                new Terminal.ConsoleEvent(Run), isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: null, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: true);
        }
        catch (Exception ex)
        {
            RoadState.Log?.LogWarning($"[BetterRoutes] Could not register the {Command} console command: {ex.Message}");
        }
    }

    private static void Run(Terminal.ConsoleEventArgs args)
    {
        Terminal ctx = args.Context;
        void Say(string text) { try { ctx.AddString(text); } catch (Exception) { /* terminal closed */ } RoadState.Log?.LogInfo("[bw_roads] " + text); }
        try
        {
            string line = args.FullLine ?? "";
            var words = new List<string>(line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            string sub = words.Count > 1 ? words[1].ToLowerInvariant() : "status";
            switch (sub)
            {
                case "status": Status(Say); break;
                case "check": Check(Say, words.Count > 2 && int.TryParse(words[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 40); break;
                case "sweep": Sweep(Say, words.Count > 2 && words[2].Equals("confirm", StringComparison.OrdinalIgnoreCase)); break;
                case "rebuild": Say(RoadState.Rebuild()); break;
                case "import": Import(Say, words); break;
                default: Say("Usage: " + Usage); break;
            }
        }
        catch (Exception ex)
        {
            Say("bw_roads failed: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------------------------------------------------ status

    internal static void Status(Action<string> say)
    {
        say(RoadState.StatusLine());
        RoadIndex idx = RoadField.Current;
        if (idx.HasCarve) say("Carve profile: " + RoadState.ProfileNote);
        foreach (string line in GroundStatus.Describe()) say(line);
        say("roads.json is " + (RoadState.CanEdit(out string why) ? "editable now" : "frozen: " + why));
    }

    // ------------------------------------------------------------------------------------------------------------ check

    /// <summary>
    /// Samples <paramref name="n"/> points along the enabled roads and asks the game: is the ground there cleared (the game's own <c>Heightmap.IsCleared</c>, on terrain loaded here), and does vegetation stay off it.
    /// Points under water (for a dry-only road) and points in terrain that is not loaded are counted apart, not as failures.
    /// </summary>
    internal static void Check(Action<string> say, int n)
    {
        if (!WorldConfigStore.InWorld) { say("No world is loaded."); return; }
        RoadIndex idx = RoadField.Current;
        if (idx.IsEmpty) { say("There are no roads."); return; }
        n = Mathf.Clamp(n, 1, 2000);
        List<RoadDef> roads = RoadState.Net.Roads.FindAll(r => r.Enabled && r.PointCount >= 2);
        double total = 0;
        foreach (RoadDef r in roads) total += r.LengthMetres();
        if (total <= 0) { say("The roads have no length."); return; }

        int cleared = 0, notCleared = 0, wet = 0, unloaded = 0, keptClear = 0, notKeptClear = 0, noPaintRoads = 0, tested = 0;
        string firstBad = "";
        double step = total / n, next = step / 2, walked = 0;
        foreach (RoadDef r in roads)
        {
            List<Vector3> wp = r.EffectiveWaypoints();
            byte code = r.PaintCode;
            for (int i = 0; i + 1 < wp.Count; i++)
            {
                double len = Math.Sqrt(((double)wp[i + 1].x - wp[i].x) * ((double)wp[i + 1].x - wp[i].x) + ((double)wp[i + 1].z - wp[i].z) * ((double)wp[i + 1].z - wp[i].z));
                while (next <= walked + len && tested < n)
                {
                    double t = len <= 0 ? 0 : (next - walked) / len;
                    float x = (float)(wp[i].x + (wp[i + 1].x - wp[i].x) * t), z = (float)(wp[i].z + (wp[i + 1].z - wp[i].z) * t);
                    next += step;
                    tested++;
                    if (r.Clear)
                    {
                        if (VegetationClear.Covers(x, z)) keptClear++;
                        else { notKeptClear++; if (firstBad.Length == 0) firstBad = $"vegetation is not kept off ({x:F0}, {z:F0}) of '{r.Id}'"; }
                    }
                    if (code == 0) { noPaintRoads++; continue; }
                    var p = new Vector3(x, 0f, z);
                    Heightmap hm = Heightmap.FindHeightmap(p);
                    if (hm == null) { unloaded++; continue; }
                    if (!hm.GetWorldHeight(new Vector3(x, 0f, z), out float h)) { unloaded++; continue; }
                    if (r.DryOnly && !RoadShape.IsDry(h)) { wet++; continue; }
                    if (hm.IsCleared(new Vector3(x, h, z))) cleared++;
                    else { notCleared++; if (firstBad.Length == 0) firstBad = $"not painted at ({x:F0}, {z:F0}) of '{r.Id}'"; }
                }
                walked += len;
            }
        }
        say($"bw_roads check: {tested} point(s) along {roads.Count} road(s): {cleared} painted ground, {notCleared} NOT painted, {wet} under water (dry-only roads), {unloaded} in terrain that is not loaded here, " +
            $"{noPaintRoads} on cleared-track roads (no paint); vegetation kept off {keptClear}, NOT kept off {notKeptClear}.");
        IWaterProvider? water = RoadField.Water;
        if (water != null)
        {
            try
            {
                int crossings = 0;
                var first = new List<string>();
                foreach (RoadDef r in roads)
                {
                    var line = new List<Vector2>();
                    foreach (Vector3 p in r.EffectiveWaypoints()) line.Add(new Vector2(p.x, p.z));
                    var into = new List<WaterCrossing>();
                    int n2 = water.FindCrossings(line, into);
                    crossings += n2;
                    foreach (WaterCrossing c in into) if (first.Count < 5) first.Add($"{r.Id} at ({c.Position.x:F0}, {c.Position.y:F0}), {c.Kind} {c.Id}, {c.Width:F0} m wide");
                }
                say($"Water crossings: {crossings} (a dry-only road has a gap at each: no bridge or ford is built)" + (first.Count > 0 ? "; first: " + string.Join("; ", first) : "") + ".");
            }
            catch (Exception ex) { say("Water crossings could not be listed: " + ex.Message); }
        }
        else say("No water module found: crossings are not listed (a dry-only road keeps off the sea only).");
        if (firstBad.Length > 0) say("First problem: " + firstBad + ". " + (unloaded > 0 ? "" : "Walk or teleport there and run the check again."));
        if (notCleared == 0 && notKeptClear == 0 && cleared + keptClear > 0) say("OK.");
    }

    // ------------------------------------------------------------------------------------------------------------ sweep

    private static void Sweep(Action<string> say, bool confirm)
    {
        string? why = RoadSweep.CannotRun();
        if (why != null) { say("Sweep: " + why + "."); return; }
        if (RoadField.Current.IsEmpty) { say("There are no roads."); return; }
        RoadSweep job = RoadSweep.Create(confirm);
        MonoBehaviour? host = RouteState.Host;
        if (host == null) { say("Sweep: the module is not ready."); return; }
        say(confirm ? "Sweep: removing trees, rocks and bushes the world placed on the roads' cleared ground..." : "Sweep: counting (nothing is removed; run 'bw_roads sweep confirm' to remove)...");
        host.StartCoroutine(Follow(job, say));
    }

    private static IEnumerator Follow(RoadSweep job, Action<string> say)
    {
        yield return job.Routine();
        say(job.Message);
    }

    // ------------------------------------------------------------------------------------------------------------ import

    private static void Import(Action<string> say, List<string> words)
    {
        // words: bw_roads import <kind> <file...> [streets] [replace]
        if (words.Count < 4) { say("Usage: bw_roads import <uo|valtima|routes|roads> <file> [streets] [replace]"); return; }
        string kind = words[2].ToLowerInvariant();
        var rest = words.GetRange(3, words.Count - 3);
        bool streets = false, replace = false;
        while (rest.Count > 1)
        {
            string last = rest[rest.Count - 1].ToLowerInvariant();
            if (last == "streets") { streets = true; rest.RemoveAt(rest.Count - 1); }
            else if (last == "replace") { replace = true; rest.RemoveAt(rest.Count - 1); }
            else break;
        }
        string path = string.Join(" ", rest).Trim().Trim('"');
        if (!RoadImport.TryReadFile(path, out string text, out string error)) { say("Import: " + error); return; }
        string detected = RoadImport.Detect(text);
        if (detected != kind && !(kind == "roads" && detected == "roads")) { say($"Import: that file looks like '{(detected.Length == 0 ? "something else" : detected)}', not '{kind}'."); return; }

        RoadNet? incoming = RoadImport.FromAny(text, new UoImportOptions { Streets = streets }, out RoadImportReport report);
        if (incoming == null) { say("Import: " + report); return; }
        if (!RoadState.CanEdit(out string why)) { say("Import: " + why); return; }
        RoadNet result;
        int added = 0, replaced = 0;
        if (replace) { result = incoming; added = incoming.Roads.Count; }
        else result = RoadImport.Merge(RoadState.Net, incoming, out added, out replaced);
        if (RoadState.Apply(result, "import " + kind, out string message)) say($"Import: {report}. {added} added, {replaced} replaced. {message}");
        else say("Import: " + message);
    }
}

/// <summary>Vanilla builds its console command table when the terminal first opens: register again then (commands made earlier are kept, but make sure).</summary>
[HarmonyPatch(typeof(Terminal), "InitTerminal")]
internal static class RoadConsolePatch
{
    private static void Postfix() => RoadConsole.Register();
}
