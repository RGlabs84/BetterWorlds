// Derived from Better Continents 10 (LGPL-2.1): ExportHud's Export tab (ExportHud.cs: DrawOptions, MapToggle, DrawProgress, DrawLast, Estimate, OpenFolder).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Export;
using UnityEngine;

namespace BetterWorlds.Director.UI;

/// <summary>
/// The Studio's Export tab (CONTRACT-BC WP-7): the maps, the size and the encoding of a world export, Start, a progress line with Cancel, and what the last export came to with "Open the folder". The same
/// export as <c>bw_export</c>; on a client it follows the server's Allow Export. IMGUI needs the same controls in every pass of an event, so what the tab shows is taken once per Layout pass and a click acts
/// after the drawing.
/// </summary>
public sealed class ExportStudioTab : IStudioTab
{
    public string TabTitle => "Export";
    public int TabOrder => 6;

    private static readonly int[] Sizes = { 1024, 2048, 4096, 8192, 16384 };

    private static WorldExportOptions? options;
    private static string amountText = "", seaLevelText = "", heatScaleText = "";
    private static string fieldProblem = "";

    // What this event draws (taken on Layout).
    private static bool shownRunning, shownCanStart, shownLast;
    private static string shownReason = "";
    private static string shownError = "";
    private static IReadOnlyList<string> shownSummary = new List<string>();

    // What a click asked for (done after the drawing).
    private static bool wantStart, wantCancel, wantDefaults;
    private static string? wantOpen;

    private static WorldExportOptions Current
    {
        get
        {
            if (options == null) ResetToDefaults();
            return options!;
        }
    }

    private static void ResetToDefaults()
    {
        options = WorldExportSettings.Defaults();
        amountText = options.HeightmapAmount.ToString("0.###", CultureInfo.InvariantCulture);
        seaLevelText = options.SeaLevel.ToString("0.###", CultureInfo.InvariantCulture);
        heatScaleText = options.HeatScale.ToString("0.###", CultureInfo.InvariantCulture);
        fieldProblem = "";
    }

    public void DrawTab(Rect clientArea)
    {
        Event? e = Event.current;
        if (e == null || e.type == EventType.Layout) Capture();

        GUILayout.BeginVertical();
        GUILayout.Label("<b>World export</b>: turns the loaded world, as the game draws it, into a BetterWorlds project folder (the maps, heightmap.cfg, world.json). "
                        + "Import it with Utilities & Layers > Scan for projects > Import, or drop it on the web Studio.", GUI.skin.label);
        GUILayout.Space(6f);
        if (shownRunning) DrawProgress();
        else DrawOptions();
        DrawLast();
        GUILayout.EndVertical();

        Act();
    }

    public void DrawSceneGizmos() { }

    // ---- what the tab shows ------------------------------------------------------------------------------------------------------------

    private static void Capture()
    {
        shownRunning = WorldExport.IsRunning;
        shownCanStart = WorldExport.CanExport(out shownReason);
        shownLast = WorldExport.LastExportDir != null && !shownRunning;
        shownSummary = WorldExport.LastSummary;
        shownError = !shownRunning && WorldExport.LastError != null ? WorldExport.LastError : "";
    }

    private static void DrawOptions()
    {
        WorldExportOptions o = Current;
        GUILayout.Label("<b>Maps</b>", GUI.skin.label);
        o.Heightmap = Map(o.Heightmap, "Heights", "heightmap.png (16-bit), encoded for the amount and sea level below; heightmap-fine.png beside it when finer steps are worth it.");
        o.Biomes = Map(o.Biomes, "Biomes", "biomemap.png in the Studio's biome colours; Expand World Data biomes by name in biomemap_names.json.");
        o.Locations = Map(o.Locations, "Locations", "locationmap.png + .txt, one dot per location. Complete only on the machine that runs the world.");
        o.Forest = Map(o.Forest, "Forest", "forestmap.png (16-bit): the forest density, so trees stand where they stood.");
        o.Heat = Map(o.Heat, "Heat", "heatmap.png: where the Ashlands are (their weather, lava damage, warm sea).");
        o.Cold = Map(o.Cold, "Cold", "coldmap.png: where the Deep North is (its weather, snow and ice).");
        o.AltBiomes = Map(o.AltBiomes, "Alt biomes", "altbiomemap.png + .txt, every alt biome as placed (planted only, no random ones).");
        o.Lava = Map(o.Lava, "Lava", "lavamap.png: the Ashlands lava, so it stays with the ground whatever the seed.");
        o.Moss = Map(o.Moss, "Moss", "mossmap.png: the Mistlands ground cover.");
        o.Paint = Map(o.Paint, "Paint", $"paintmap.png: the ground paint of every pixel ({3.0 * o.Size * o.Size / 1e6:0} MB before compression; every joining player downloads it).");
        o.Sources = Map(o.Sources, "Sources", "the maps nothing samples (spawn, vegetation, terrain maps, the exclusion mask), the baked layer, and sources/ (the world's own files).");

        GUILayout.Space(4f);
        GUILayout.Label("<b>Encoding</b>", GUI.skin.label);
        GUILayout.BeginHorizontal();
        int limit = WorldExportSettings.SizeLimit;
        if (o.Size > limit) o.Size = limit;
        GUILayout.Label($"Size: {o.Size} px", GUILayout.Width(120f));
        foreach (int size in Sizes)
        {
            if (size > limit) continue;
            if (GUILayout.Toggle(o.Size == size, size.ToString(CultureInfo.InvariantCulture), GUI.skin.button, GUILayout.Width(60f)) && o.Size != size) o.Size = size;
        }
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
        amountText = Field("Heightmap Amount", amountText);
        seaLevelText = Field("Sea Level", seaLevelText);
        heatScaleText = Field("Heat Scale", heatScaleText);
        ReadFields(o);
        if (fieldProblem.Length > 0) GUILayout.Label($"<color=#ffaa33>{fieldProblem}</color>", GUI.skin.label);
        else
            GUILayout.Label($"<color=#94a3b8>Heights from {WorldExportMath.ValueToMetres(0f, o.HeightmapAmount, o.SeaLevel):0} m to {WorldExportMath.ValueToMetres(1f, o.HeightmapAmount, o.SeaLevel):0} m, "
                            + $"in steps of {WorldExportMath.LengthText(WorldExportMath.GreyStepMetres(o.HeightmapAmount))}{FineInfo(o)}</color>", GUI.skin.label);

        GUILayout.BeginHorizontal();
        GUILayout.Label("Fine heights:", GUILayout.Width(120f));
        if (Radio(o.FineHeights == FineHeightsMode.Auto, "auto")) o.FineHeights = FineHeightsMode.Auto;
        if (Radio(o.FineHeights == FineHeightsMode.Off, "off")) o.FineHeights = FineHeightsMode.Off;
        if (Radio(o.FineHeights == FineHeightsMode.Bits4, "4 bits")) o.FineHeights = FineHeightsMode.Bits4;
        if (Radio(o.FineHeights == FineHeightsMode.Bits8, "8 bits")) o.FineHeights = FineHeightsMode.Bits8;
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUILayout.Label("Map edge:", GUILayout.Width(120f));
        if (Radio(o.EdgeDropoff == null, "as the world")) o.EdgeDropoff = null;
        if (Radio(o.EdgeDropoff == true, "rim drop")) o.EdgeDropoff = true;
        if (Radio(o.EdgeDropoff == false, "no edge")) o.EdgeDropoff = false;
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
        o.ZoneBlend = GUILayout.Toggle(o.ZoneBlend, " Heights as the game builds terrain (zone-corner biome blend)");
        o.ForestExact = GUILayout.Toggle(o.ForestExact, " Exact forest (Forestmap Multiply 1 / Add 1; harder to paint by hand)");
        GUILayout.Label($"<color=#94a3b8>{Estimate(o)}</color>", GUI.skin.label);

        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        bool enabled = GUI.enabled;
        GUI.enabled = enabled && shownCanStart && fieldProblem.Length == 0;
        if (GUILayout.Button("Start export", GUILayout.Height(28f))) wantStart = true;
        GUI.enabled = enabled;
        if (GUILayout.Button("Defaults", GUILayout.Width(90f), GUILayout.Height(28f))) wantDefaults = true;
        GUILayout.EndHorizontal();
        if (!shownCanStart && shownReason.Length > 0) GUILayout.Label($"<color=#ffaa33>Cannot export now: {shownReason}.</color>", GUI.skin.label);
        GUILayout.Label($"<color=#94a3b8>Into {WorldExport.ExportsRoot}/&lt;world&gt;/export-&lt;time&gt;/  (console: bw_export help)</color>", GUI.skin.label);
    }

    private static void DrawProgress()
    {
        GUILayout.Label($"Exporting: {WorldExport.Phase} {WorldExport.Progress:0}%", GUI.skin.label);
        Bar(WorldExport.Progress);
        GUILayout.Label($"Overall {WorldExport.Overall:0}%", GUI.skin.label);
        Bar(WorldExport.Overall);
        GUILayout.Label($"<color=#94a3b8>Into {WorldExport.RunningDir}</color>", GUI.skin.label);
        bool enabled = GUI.enabled;
        GUI.enabled = enabled && WorldExport.Phase != "Cancelling";
        if (GUILayout.Button("Cancel", GUILayout.Width(120f), GUILayout.Height(26f))) wantCancel = true;
        GUI.enabled = enabled;
    }

    private static void DrawLast()
    {
        if (shownLast)
        {
            GUILayout.Space(8f);
            GUILayout.Label("<b>Last export</b>", GUI.skin.label);
            GUILayout.Label($"<color=#94a3b8>{WorldExport.LastExportDir}</color>", GUI.skin.label);
            foreach (string line in shownSummary)
                GUILayout.Label(line.StartsWith("WARNING", StringComparison.Ordinal) || line.Contains("WARNING") ? $"<color=#ffaa33>{line}</color>" : line, GUI.skin.label);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open the folder", GUILayout.Width(140f))) wantOpen = WorldExport.LastExportDir;
            if (GUILayout.Button("Copy the folder path", GUILayout.Width(160f))) GUIUtility.systemCopyBuffer = WorldExport.LastExportDir ?? "";
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }
        if (shownError.Length > 0) GUILayout.Label($"<color=#ff7755>Last error: {shownError}</color>", GUI.skin.label);
    }

    // ---- pieces --------------------------------------------------------------------------------------------------------------------

    private static bool Map(bool on, string label, string what)
    {
        GUILayout.BeginHorizontal();
        on = GUILayout.Toggle(on, " " + label, GUILayout.Width(120f));
        GUILayout.Label($"<color=#94a3b8>{what}</color>", GUI.skin.label);
        GUILayout.EndHorizontal();
        return on;
    }

    private static bool Radio(bool on, string label) => GUILayout.Toggle(on, label, GUI.skin.button, GUILayout.ExpandWidth(false)) && !on;

    private static string Field(string label, string value)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label + ":", GUILayout.Width(140f));
        value = GUILayout.TextField(value ?? "", GUILayout.Width(90f));
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
        return value;
    }

    // The three number fields into the options; a field that does not read keeps the last good value and says so. A decimal comma is taken as a point.
    private static void ReadFields(WorldExportOptions o)
    {
        var problems = new List<string>();
        if (TryNumber(amountText, out float amount) && amount > 0f && amount <= WorldExportOptions.MaxHeightmapAmount) o.HeightmapAmount = amount;
        else problems.Add($"Heightmap Amount must be above 0 and at most {WorldExportOptions.MaxHeightmapAmount:0}");
        if (TryNumber(seaLevelText, out float sea) && sea >= 0f && sea <= 1f) o.SeaLevel = sea;
        else problems.Add("Sea Level must be 0 to 1");
        if (TryNumber(heatScaleText, out float heat) && heat > 0f && heat <= WorldExportOptions.MaxHeatScale) o.HeatScale = heat;
        else problems.Add($"Heat Scale must be above 0 and at most {WorldExportOptions.MaxHeatScale:0}");
        fieldProblem = problems.Count == 0 ? "" : string.Join("; ", problems) + ".";
    }

    private static bool TryNumber(string text, out float value)
        => float.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.IsNaN(value) && !float.IsInfinity(value);

    private static string FineInfo(WorldExportOptions o)
    {
        int bits = o.FineBits;
        return bits == 0 ? "." : $", refined to {WorldExportMath.LengthText(WorldExportMath.GreyStepMetres(o.HeightmapAmount) / (1 << bits))} by heightmap-fine.png.";
    }

    // Pixels, a rough size per map before compression, the memory it holds, and a rough time (BC10's measurements; the world and the machine decide).
    private static string Estimate(WorldExportOptions o)
    {
        double mpx = (double)o.Size * o.Size / 1e6;
        int grey16 = (o.Heightmap ? 1 : 0) + (o.Forest ? 1 : 0) + (o.Heat ? 1 : 0);
        int colour = (o.Biomes ? 1 : 0) + (o.AltBiomes ? 1 : 0) + (o.Locations ? 1 : 0) + (o.Paint ? 1 : 0);
        int fine = o.FineBits > 0 ? 1 : 0;
        int grey8 = (o.Lava ? 1 : 0) + (o.Moss ? 1 : 0) + (o.Cold ? 1 : 0) + fine;
        double raw = mpx * (2 * grey16 + 3 * colour + grey8);
        double memory = Math.Min(mpx, 2.1) * 2 * 7 + 70 + (fine > 0 ? Math.Min(mpx, 2.1) * 6 : 0);
        string time = o.Size <= 2048 ? "well under a minute" : o.Size <= 4096 ? "under a minute" : o.Size <= 8192 ? "a minute or two" : "a few minutes";
        return $"{o.Size} x {o.Size} px = {mpx:0.#} million pixels a map, {raw:0} MB for these maps before compression (the PNGs are much smaller). About {memory:0} MB of memory while it runs; {time} (a rough guess).";
    }

    private static void Bar(float percent)
    {
        Rect r = GUILayoutUtility.GetRect(200f, 10f, GUILayout.ExpandWidth(true));
        GUI.Box(r, "");
        GUI.Box(new Rect(r.x, r.y, r.width * Mathf.Clamp01(percent / 100f), r.height), "");
    }

    // ---- after the drawing ----------------------------------------------------------------------------------------------------------

    private static void Act()
    {
        try
        {
            if (wantDefaults)
            {
                wantDefaults = false;
                ResetToDefaults();
            }
            if (wantCancel)
            {
                wantCancel = false;
                WorldExport.Cancel();
            }
            if (wantStart)
            {
                wantStart = false;
                // The export announces itself in the console and the log; a refusal shows as the last error.
                if (!WorldExport.Start(Current.Clone())) ConsolePrint($"World export cannot start: {WorldExport.LastError}");
            }
            if (wantOpen != null)
            {
                string dir = wantOpen;
                wantOpen = null;
                OpenFolder(dir);
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning("[Export] The Export tab: " + ex.Message);
        }
    }

    // Shows a folder in the system's file manager (Unity opens a file:// URL with the desktop's handler); anything that goes wrong is said in the console.
    private static void OpenFolder(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                ConsolePrint($"There is no folder {dir} to open.");
                return;
            }
            Application.OpenURL(new Uri(Path.GetFullPath(dir) + Path.DirectorySeparatorChar).AbsoluteUri);
        }
        catch (Exception ex)
        {
            ConsolePrint($"Could not open {dir}: {ex.Message}. 'Copy the folder path' copies it.");
        }
    }

    private static void ConsolePrint(string line)
    {
        BetterWorldsDirector.Log?.LogInfo("[Export] " + line);
        try
        {
            Console? console = Console.instance;
            if (console != null) console.Print(line);
        }
        catch (Exception) { /* the log has it */ }
    }
}
