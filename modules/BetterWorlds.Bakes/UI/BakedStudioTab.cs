// New for BetterWorlds (P6: the Baked tab of the studio, design 3.10 item 3).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Bakes;

// F7 > Baked: the layer this machine holds, the layers kept for undo, and the same operations as the console (a dry run first, then confirm), with the drawing's
// settings. Every button runs the console's code: it builds the command line and hands it to BakeCommands, so the tab and 'bw_bake' can never disagree. On a client the line goes to the
// server (an admin's button), whose answer comes back to the console, not to this tab.
internal sealed class BakedStudioTab
{
  public string TabTitle => "Baked";
  public int TabOrder => 75;

  private static GUIStyle? header, sub, warn, mono;
  private Vector2 scroll, keptScroll, logScroll;
  private readonly List<string> log = new();
  private string fileText = "";
  private string source = "templates";
  private string zoneX = "", zoneZ = "";
  private BakedLayer? statsFor;
  private string[] statsLines = Array.Empty<string>();
  private volatile bool counting;

  public void DrawTab(Rect clientArea)
  {
    Init();
    bool canEdit = StudioAuthority.CanEditWorld;
    var layer = BakedLayerStore.Current;
    scroll = GUILayout.BeginScrollView(scroll);
    GUILayout.BeginVertical();

    GUILayout.Label("Baked placements", header);
    GUILayout.Label("Towns held as world data: drawn and solid on every client, no objects, no save size, no network traffic. Only pieces with a state (doors, stations) are real objects.", sub);
    if (BakedInert.IsInert)
      GUILayout.Label("Switched off: this game build lacks " + BakedInert.Reason + ". Update Better Worlds for this game version.", warn);
    if (BakedStorage.Problem.Length > 0)
      GUILayout.Label("This world runs without its layer: " + BakedStorage.Problem, warn);

    // The layer.
    GUILayout.Space(6f);
    GUILayout.Label("The layer", header);
    if (layer == null)
      GUILayout.Label("This world has no baked layer. A new world takes the templates' placements.bcp when it is created; for a world that exists, 'Load' below puts one in.", sub);
    else
    {
      GUILayout.Label($"Revision {layer.Revision}: {BakeText.Num(layer.Placements)} records in {BakeText.Num(layer.Zones.Count)} zones, {BakeText.Bytes(layer.Length)}, made by {layer.Producer}. Id {layer.Id.Substring(0, 8)}.", mono);
      DrawDetails(layer);
    }

    // The operations.
    GUILayout.Space(6f);
    GUILayout.Label("Load a compiler's file (a rebake)", header);
    GUILayout.Label(WorldConfigStore.IsRemoteClient ? "Read-only here: the server runs the world. An admin's buttons send the command to the server; its answer comes back to the console." : "A dry run first: what the file holds, what changes, what the live pieces would do. 'Load' then applies it; 'Undo' goes back.", sub);
    bool was = GUI.enabled;
    GUI.enabled = canEdit && !BakedInert.IsInert;
    GUILayout.BeginHorizontal();
    foreach (var (key, text) in new[] { ("templates", "Templates' file"), ("world", "This world's folder"), ("path", "A path") })
      if (GUILayout.Toggle(source == key, text, "Button", GUILayout.Width(150f)))
        source = key;
    GUILayout.EndHorizontal();
    if (source == "path")
      fileText = GUILayout.TextField(fileText);
    var kept = KeptNow();
    if (kept.Count > 0)
    {
      GUILayout.Label("Kept layers (click to load one):", sub);
      keptScroll = GUILayout.BeginScrollView(keptScroll, GUILayout.Height(Mathf.Min(120f, 24f * kept.Count + 6f)));
      foreach (var k in kept)
        if (GUILayout.Button($"revision {k.Revision}  {k.Id8}  {k.Written.ToLocalTime():yyyy-MM-dd HH:mm}", GUILayout.Height(22f)))
        {
          source = "path";
          fileText = Path.GetFileName(k.Path);
        }
      GUILayout.EndScrollView();
    }
    GUILayout.BeginHorizontal();
    string file = source == "templates" ? "" : source == "world" ? "placements.bcp" : fileText.Trim();
    if (GUILayout.Button("Dry run: load", GUILayout.Height(26f)))
      Run("load " + file);
    if (GUILayout.Button("Load (confirm)", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Load the baked layer"))
      Run("load " + file + " confirm");
    GUILayout.EndHorizontal();
    GUILayout.BeginHorizontal();
    if (GUILayout.Button("Dry run: undo", GUILayout.Height(26f)))
      Run("undo");
    if (GUILayout.Button("Undo (confirm)", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Undo the baked layer"))
      Run("undo confirm");
    GUILayout.EndHorizontal();
    GUI.enabled = was;

    // Checks.
    GUILayout.Space(6f);
    GUILayout.Label("Checks", header);
    GUILayout.BeginHorizontal();
    if (GUILayout.Button("Info", GUILayout.Height(24f))) Run("info");
    if (GUILayout.Button("Operations", GUILayout.Height(24f))) Run("list");
    if (GUILayout.Button("Check the whole layer", GUILayout.Height(24f))) Run("check all");
    GUILayout.EndHorizontal();
    GUILayout.BeginHorizontal();
    GUILayout.Label("Zone", GUILayout.Width(40f));
    zoneX = GUILayout.TextField(zoneX, GUILayout.Width(60f));
    zoneZ = GUILayout.TextField(zoneZ, GUILayout.Width(60f));
    if (GUILayout.Button("Check this zone", GUILayout.Height(22f)) && int.TryParse(zoneX, out int zx) && int.TryParse(zoneZ, out int zz))
      Run($"check {zx} {zz}");
    GUILayout.EndHorizontal();

    // Drawing (this client).
    GUILayout.Space(6f);
    GUILayout.Label("Drawing on this machine", header);
    GUILayout.BeginHorizontal();
    if (GUILayout.Button("Hide baked pieces", GUILayout.Height(24f))) Run("hide");
    if (GUILayout.Button("Show baked pieces", GUILayout.Height(24f))) Run("show");
    if (GUILayout.Button("Drawing statistics", GUILayout.Height(24f))) Run("stats");
    GUILayout.EndHorizontal();
    DrawSettings();

    // What the commands said.
    if (log.Count > 0)
    {
      GUILayout.Space(6f);
      GUILayout.Label("Answers", header);
      logScroll = GUILayout.BeginScrollView(logScroll, GUILayout.Height(160f));
      foreach (var line in log)
        GUILayout.Label(line, mono);
      GUILayout.EndScrollView();
      if (GUILayout.Button("Clear", GUILayout.Width(80f)))
        log.Clear();
    }
    GUILayout.EndVertical();
    GUILayout.EndScrollView();
  }

  public void DrawSceneGizmos() { }

  // The kept layers are a folder listing: read every two seconds, not at every IMGUI event.
  private IReadOnlyList<KeptLayer> keptCache = Array.Empty<KeptLayer>();
  private float keptAt = -10f;

  private IReadOnlyList<KeptLayer> KeptNow()
  {
    float now = Time.realtimeSinceStartup;
    if (now - keptAt > 2f)
    {
      keptAt = now;
      try
      {
        keptCache = BakedStorage.Kept;
      }
      catch (Exception)
      {
        keptCache = Array.Empty<KeptLayer>();
      }
    }
    return keptCache;
  }

  // The roles and sources of the layer, counted once per layer on a worker (700,000 records are about a tenth of a second; five million are not a frame).
  private void DrawDetails(BakedLayer layer)
  {
    if (!ReferenceEquals(statsFor, layer) && !counting)
    {
      counting = true;
      statsFor = layer;
      statsLines = new[] { "counting the records..." };
      ThreadPool.QueueUserWorkItem(_ =>
      {
        try
        {
          var lines = BakeReport.InfoLines(layer, -1, null).Skip(2).ToArray();
          statsLines = lines;
        }
        catch (Exception e)
        {
          statsLines = new[] { "could not count the records: " + e.GetBaseException().Message };
        }
        finally
        {
          counting = false;
        }
      });
    }
    foreach (var line in statsLines)
      GUILayout.Label(line, sub);
  }

  private static void DrawSettings()
  {
    Slider("Draw distance (zones)", BakedSettings.DrawDistance, 1, 8);
    Slider("Draw scale", BakedSettings.DrawScale, 0.5f, 4f);
    Slider("Detail scale", BakedSettings.DetailScale, 0.5f, 4f);
    Slider("Light distance (m)", BakedSettings.LightDistance, 0f, 200f);
    Slider("Light count", BakedSettings.LightCount, 0, 128);
    Slider("Light shadows", BakedSettings.LightShadows, 0, 32);
    Slider("Seat distance (m)", BakedSettings.SeatDistance, 0f, 40f);
    if (BakedSettings.Shadows != null)
    {
      GUILayout.BeginHorizontal();
      GUILayout.Label("Shadows", GUILayout.Width(150f));
      foreach (BakedShadows s in Enum.GetValues(typeof(BakedShadows)))
        if (GUILayout.Toggle(BakedSettings.Shadows.Value == s, s.ToString(), "Button", GUILayout.Width(80f)))
          BakedSettings.Shadows.Value = s;
      GUILayout.EndHorizontal();
    }
  }

  private static void Slider(string label, BepInEx.Configuration.ConfigEntry<int>? entry, int min, int max)
  {
    if (entry == null)
      return;
    GUILayout.BeginHorizontal();
    GUILayout.Label($"{label}: {entry.Value}", GUILayout.Width(220f));
    int v = Mathf.RoundToInt(GUILayout.HorizontalSlider(entry.Value, min, max));
    if (v != entry.Value)
      entry.Value = v;
    GUILayout.EndHorizontal();
  }

  private static void Slider(string label, BepInEx.Configuration.ConfigEntry<float>? entry, float min, float max)
  {
    if (entry == null)
      return;
    GUILayout.BeginHorizontal();
    GUILayout.Label($"{label}: {entry.Value:0.#}", GUILayout.Width(220f));
    float v = GUILayout.HorizontalSlider(entry.Value, min, max);
    if (Mathf.Abs(v - entry.Value) > 0.001f)
      entry.Value = v;
    GUILayout.EndHorizontal();
  }

  // Runs a console line: on the machine that runs the world, or sent to the server for an admin.
  private void Run(string line)
  {
    bool remote = ZNet.instance != null && !ZNet.instance.IsServer();
    Add("> " + BakeCommands.PrimaryName + " " + line);
    if (remote)
    {
      BakeCommands.RunLine("server " + line, Add, BakeCommands.PrimaryName);
      return;
    }
    BakeCommands.RunLine(line, Add, BakeCommands.PrimaryName);
  }

  private void Add(string text)
  {
    log.Add(text);
    while (log.Count > 200)
      log.RemoveAt(0);
    BakedLog.Info(text);
  }

  private static void Init()
  {
    if (header != null)
      return;
    header = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, fontSize = 15 };
    sub = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 12 };
    warn = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 12, normal = { textColor = new Color(1f, 0.6f, 0.2f) } };
    mono = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 12 };
  }
}
