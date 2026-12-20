// New for BetterWorlds (DUNGEONS-DESIGN.md 7.2, P5): the Dungeons tab of the studio. Not yet tested in game.

using System;
using System.Collections.Generic;
using System.Globalization;
using BetterWorlds.Dungeons.Rules;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Locations.Core;
using UnityEngine;

namespace BetterWorlds.Dungeons;

// F7 > Dungeons: the table (source, revision, warnings), the registry with every dungeon's state and clock, the planned-against-placed chests, the settings, the place panel, and the admin
// buttons. Every button builds the console line and hands it to DungeonCommands.Answer (the code bw_dungeon runs), so the tab and the console can never disagree. On a client the line is sent to the
// server (an admin's button) and its answer comes to the console, not to this tab; the registry lives on the machine that runs the world, so a remote client's tab shows no list.
internal sealed class DungeonsStudioTab
{
    internal const string Command = "bw_dungeon";

    public string TabTitle => "Dungeons";
    public int TabOrder => 85;

    private static GUIStyle? header, sub, warn, mono;
    private Vector2 scroll, listScroll, logScroll, tableScroll;
    private readonly List<string> log = new List<string>();
    private string filter = "";
    private string kindFilter = "all";
    private string selected = "";
    private string placeName = "", placeDonor = "", placeX = "", placeZ = "";
    private bool placePersist = true;
    private string placeResult = "";

    // The settings being edited: the file's key -> the value in the tab (floats for numbers, bool for toggles). Null until the tab is first drawn in a world, and again after Apply or Revert.
    private Dictionary<string, object>? edit;

    // A once-a-second snapshot of what the list needs (the registry, the donors): the IMGUI events come many times a frame.
    private float snapAt = -10f;
    private List<string> donors = new List<string>();
    private IReadOnlyList<DungeonInfo> infos = Array.Empty<DungeonInfo>();

    public void DrawTab(Rect clientArea)
    {
        Init();
        Refresh();
        bool canEdit = StudioAuthority.CanEditWorld;
        bool server = DungeonServer.IsServer(out string why);
        scroll = GUILayout.BeginScrollView(scroll);
        GUILayout.BeginVertical();

        GUILayout.Label("Dungeons", header);
        GUILayout.Label("Every dungeon interior the game builds, the table of dungeons this world adds, and the reset: every few hours of world time, only when nobody is inside, tombstones kept. Not yet tested in game.", sub);
        if (DungeonInert.IsInert)
        {
            GUILayout.Label("Switched off: " + DungeonInert.Reason + ". Update Better Worlds for this game version.", warn);
            GUILayout.EndVertical();
            GUILayout.EndScrollView();
            return;
        }

        DrawHeader(server, why);
        bool was = GUI.enabled;
        GUI.enabled = canEdit && was;
        DrawList(server);
        DrawPlace(server);
        GUI.enabled = was;
        DrawChests(server);
        DrawSettings(canEdit, server);
        DrawTable();
        DrawLog();

        GUILayout.EndVertical();
        GUILayout.EndScrollView();
    }

    // ---------------------------------------------------------------- the header

    private void DrawHeader(bool server, string why)
    {
        GUILayout.Space(6f);
        GUILayout.Label("The table and the clock", header);
        DungeonTableView t = SafeTable();
        GUILayout.Label((DungeonCfg.IsEnabled ? "On" : "Switched off in the config (the module does nothing)") + ". Table: " + StudioRules.TableText(t.Source, t.HasTable, t.Rows.Count, t.Revision) + ".", sub);
        if (t.Error != null)
            GUILayout.Label("The table could not be read: " + t.Error, warn);
        for (int i = 0; i < t.Warnings.Count && i < 5; i++)
            GUILayout.Label("warning: " + t.Warnings[i], warn);
        if (t.Warnings.Count > 5)
            GUILayout.Label("... and " + (t.Warnings.Count - 5) + " more warning(s) in the log.", sub);
        GUILayout.Label(StudioRules.JoinText(DungeonTables.JoinRequired, BetterDungeonsModule.ModVersion) + ".", sub);
        if (!server)
        {
            GUILayout.Label(WorldConfigStore.IsRemoteClient || (ZNet.instance != null && !ZNet.instance.IsServer())
                ? "This machine does not run the world: the registry is on the server. An admin's buttons send the console command to the server; its answer comes to the console."
                : "No registry here: " + why + ".", sub);
            return;
        }
        int table = 0;
        foreach (DungeonInfo d in infos)
            if (d.Kind == DungeonKind.Table) table++;
        GUILayout.Label(infos.Count + " dungeon(s) known: " + table + " of the table, " + (infos.Count - table) + " the game's own; " + DungeonTag.Adopted + " adopted at start, " + DungeonTag.Untraceable +
                        " untraceable (left alone). TrollCave02 and BearCave have no generator and are never managed.", sub);
        string clock = DungeonReset.Paused ? "PAUSED for this session"
            : DungeonReset.LastBlock == TickBlock.None ? "running" : "waiting (" + DungeonReset.LastBlock + ")";
        bool design = false;
        try { design = DesignMode.Active && DungeonApi.Settings.PauseInDesignMode; } catch (Exception) { }
        GUILayout.Label("Reset clock: " + clock + (design ? "; design mode pauses it" : "") + ". " + DungeonReset.LastCandidates + " due now; " + DungeonReset.TotalResets + " reset(s) and " +
                        DungeonReset.TotalRollbacks + " rolled back this session.", sub);
    }

    // ---------------------------------------------------------------- the list

    private void DrawList(bool server)
    {
        GUILayout.Space(6f);
        GUILayout.Label("Registry", header);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Filter", GUILayout.Width(40f));
        filter = GUILayout.TextField(filter, GUILayout.Width(180f));
        foreach (string k in new[] { "all", "table", "game" })
            if (GUILayout.Toggle(kindFilter == k, k, "Button", GUILayout.Width(60f)))
                kindFilter = k;
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        if (GUILayout.Button(DungeonReset.Paused ? "Resume the clock" : "Pause the clock", GUILayout.Height(24f))) Run(DungeonReset.Paused ? "resume" : "pause");
        if (GUILayout.Button("Reset the due ones", GUILayout.Height(24f))) Run("reset due");
        if (GUILayout.Button("Reload the table", GUILayout.Height(24f))) Run("reload");
        if (GUILayout.Button("Placement report", GUILayout.Height(24f))) Run("report");
        GUILayout.EndHorizontal();
        if (!server)
            return;
        if (infos.Count == 0)
        {
            GUILayout.Label(DungeonApi.IsReady ? "No dungeon is known in this world yet." : "The first look at the world is not done yet.", sub);
            return;
        }
        var shown = new List<DungeonInfo>();
        Vector3? at = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : (Vector3?)null;
        foreach (DungeonInfo d in infos)
        {
            if (kindFilter == "table" && d.Kind != DungeonKind.Table) continue;
            if (kindFilter == "game" && d.Kind != DungeonKind.Game) continue;
            if (!StudioRules.Matches(filter, d.Id, d.Zone.x + "," + d.Zone.y, d.Kind == DungeonKind.Table ? "table" : "game", StudioRules.StateWord(d.State))) continue;
            shown.Add(d);
        }
        shown.Sort((a, b) =>
        {
            if (at.HasValue)
            {
                int n = Flat(a, at.Value).CompareTo(Flat(b, at.Value));
                if (n != 0) return n;
            }
            else if (a.Kind != b.Kind)
                return a.Kind == DungeonKind.Table ? -1 : 1;
            return string.CompareOrdinal(a.Id, b.Id);
        });
        GUILayout.Label(shown.Count + " shown" + (at.HasValue ? ", nearest first" : "") + ".", sub);
        listScroll = GUILayout.BeginScrollView(listScroll, GUILayout.Height(Mathf.Min(300f, 28f * shown.Count + 10f)));
        for (int i = 0; i < shown.Count && i < 200; i++)
            DrawRow(shown[i]);
        GUILayout.EndScrollView();
        DungeonInfo? sel = Find(selected);
        if (sel != null)
        {
            GUILayout.Label("Selected: " + sel.Id, sub);
            foreach (string line in DetailLines(sel))
                GUILayout.Label(line, mono);
        }
    }

    private static float Flat(DungeonInfo d, Vector3 p)
    {
        float dx = d.Entrance.x - p.x, dz = d.Entrance.z - p.z;
        return dx * dx + dz * dz;
    }

    private void DrawRow(DungeonInfo d)
    {
        GUILayout.BeginHorizontal();
        string line = d.Id + "  [" + StudioRules.StateWord(d.State) + "]  " + DungeonCommands.ClockText(d) + ", " + d.Resets + " reset(s), " + (d.Touched ? "touched" : "untouched");
        if (GUILayout.Toggle(selected == d.Id, line, "Button", GUILayout.Height(24f)))
            selected = d.Id;
        else if (selected == d.Id)
            selected = "";
        if (GUILayout.Button("Status", GUILayout.Width(56f), GUILayout.Height(24f))) { selected = d.Id; Run("status " + d.Id); }
        if (GUILayout.Button("Reset", GUILayout.Width(52f), GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Reset a dungeon")) Run("reset " + d.Id);
        if (GUILayout.Button("Force", GUILayout.Width(52f), GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Force a dungeon reset")) Run("reset " + d.Id + " force");
        if (GUILayout.Button("Clock now", GUILayout.Width(72f), GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Restart a dungeon's clock")) Run("clock " + d.Id + " now");
        if (GUILayout.Button("Copy mouth", GUILayout.Width(84f), GUILayout.Height(24f)))
        {
            GUIUtility.systemCopyBuffer = StudioRules.MouthText(d.Entrance.x, d.Entrance.z);
            Add("copied the mouth of " + d.Id + ": " + GUIUtility.systemCopyBuffer);
        }
        GUILayout.EndHorizontal();
    }

    private List<string> DetailLines(DungeonInfo d)
    {
        var lines = new List<string>();
        lines.Add($"zone {d.Zone.x},{d.Zone.y} at ({d.Entrance.x:0}, {d.Entrance.z:0}); location {d.Location}; donor {d.Donor}; seed {d.Seed}; state {d.State}");
        lines.Add("box " + d.Interior);
        if (d.Kind == DungeonKind.Table && DungeonChests.LastPlans.TryGetValue(d.Name, out ChestAllocation? plan))
            lines.Add("chests: " + StudioRules.ChestSummary(plan));
        AddCounts(d, lines);
        return lines;
    }

    private static void AddCounts(DungeonInfo d, List<string> lines)
    {
        DressCounts c = DungeonDress.CountsFor(d.Zone);
        if (d.Kind == DungeonKind.Table)
            lines.Add($"last dressing: {c.Chests} chest(s), {c.Spawners} spawner(s), {c.Creatures} creature(s)");
    }

    private DungeonInfo? Find(string id)
    {
        if (id.Length == 0)
            return null;
        foreach (DungeonInfo d in infos)
            if (d.Id == id) return d;
        return null;
    }

    // ---------------------------------------------------------------- the place panel

    private void DrawPlace(bool server)
    {
        GUILayout.Space(6f);
        GUILayout.Label("Place a dungeon", header);
        GUILayout.Label("Pins a vanilla dungeon at coordinates (not yet generated: the game builds it there) or installs it into a zone that is generated and holds no base. 'Persist' writes it into the table so it survives.", sub);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Name", GUILayout.Width(40f));
        placeName = GUILayout.TextField(placeName, GUILayout.Width(150f));
        GUILayout.Label("Donor", GUILayout.Width(44f));
        placeDonor = GUILayout.TextField(placeDonor, GUILayout.Width(150f));
        GUILayout.EndHorizontal();
        if (donors.Count > 0)
        {
            GUILayout.BeginHorizontal();
            int shownDonors = 0;
            foreach (string donor in donors)
            {
                if (shownDonors == 8)
                    break;
                if (GUILayout.Toggle(placeDonor == donor, donor, "Button", GUILayout.Height(20f)))
                    placeDonor = donor;
                shownDonors++;
            }
            GUILayout.EndHorizontal();
        }
        GUILayout.BeginHorizontal();
        GUILayout.Label("X", GUILayout.Width(16f));
        placeX = GUILayout.TextField(placeX, GUILayout.Width(80f));
        GUILayout.Label("Z", GUILayout.Width(16f));
        placeZ = GUILayout.TextField(placeZ, GUILayout.Width(80f));
        if (GUILayout.Button("Use my position", GUILayout.Height(22f)) && Player.m_localPlayer != null)
        {
            Vector3 p = Player.m_localPlayer.transform.position;
            placeX = p.x.ToString("0", CultureInfo.InvariantCulture);
            placeZ = p.z.ToString("0", CultureInfo.InvariantCulture);
        }
        placePersist = GUILayout.Toggle(placePersist, "Persist to table");
        GUILayout.EndHorizontal();
        if (GUILayout.Button("Place", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Place a dungeon"))
        {
            if (!StudioRules.IsOneWord(placeName) || !StudioRules.IsOneWord(placeDonor)
                || !float.TryParse(placeX, NumberStyles.Float, CultureInfo.InvariantCulture, out float x) || !float.TryParse(placeZ, NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                placeResult = "Name and donor are one word each (no blanks), X and Z numbers.";
            else
            {
                placeResult = "";
                Run($"place {placeName} {placeDonor} {x.ToString("0.#", CultureInfo.InvariantCulture)} {z.ToString("0.#", CultureInfo.InvariantCulture)}" + (placePersist ? " persist" : ""));
            }
        }
        if (placeResult.Length > 0)
            GUILayout.Label(placeResult, warn);
    }

    // ---------------------------------------------------------------- planned against placed

    private void DrawChests(bool server)
    {
        GUILayout.Space(6f);
        GUILayout.Label("Chests: planned against placed", header);
        DungeonTableView t = SafeTable();
        int shown = 0;
        foreach (DungeonDef row in t.Rows)
        {
            if (!row.HasDressing || row.Chests.Count == 0)
                continue;
            ChestAllocation? plan = null;
            if (server)
                DungeonChests.LastPlans.TryGetValue(row.Name, out plan);
            GUILayout.Label(row.Name + ": " + (server ? StudioRules.ChestSummary(plan) : "the plan is made on the server"), mono);
            shown++;
        }
        if (shown == 0)
            GUILayout.Label("No row of the table has chests.", sub);
    }

    // ---------------------------------------------------------------- settings

    private void DrawSettings(bool canEdit, bool server)
    {
        GUILayout.Space(6f);
        GUILayout.Label("Settings", header);
        DungeonSettings s = DungeonApi.Settings;
        DungeonTableView t = SafeTable();
        bool fromProvider = t.Source == DungeonTableView.FromProvider;
        bool writable = canEdit && server && !fromProvider;
        if (fromProvider)
            GUILayout.Label("The table comes from another mod (a provider), so its settings are that mod's: they are shown here and not written to a file.", sub);
        else if (!server)
            GUILayout.Label("The settings live in this world's " + DungeonTables.FileName + " on the server; edit that file there. Shown here as the server last synced them.", sub);
        else
            GUILayout.Label("The \"settings\" block of this world's " + DungeonTables.FileName + ", live. 'Apply' writes the file (a .bak is kept) and reads the table again.", sub);
        string[] overridden = s.Overridden();
        if (overridden.Length > 0)
            GUILayout.Label("Set by code and not by the file: " + string.Join(", ", overridden) + ". The file cannot change those while the code holds them.", warn);

        edit ??= Current(s);
        bool was = GUI.enabled;
        GUI.enabled = was && writable;
        foreach (StudioSetting def in StudioRules.Settings)
        {
            if (!edit.TryGetValue(def.Key, out object? value))
                continue;
            GUILayout.BeginHorizontal();
            if (def.Kind == 'b')
            {
                bool b = GUILayout.Toggle((bool)value, def.Label);
                edit[def.Key] = b;
            }
            else
            {
                float f = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                GUILayout.Label(def.Label + ": " + (def.Kind == 'i' ? ((int)f).ToString(CultureInfo.InvariantCulture) : f.ToString("0.##", CultureInfo.InvariantCulture)), GUILayout.Width(380f));
                float nv = GUILayout.HorizontalSlider(f, def.Min, def.Max);
                if (def.Kind == 'i') nv = Mathf.Round(nv); else nv = Mathf.Round(nv * 20f) / 20f;
                if (!Mathf.Approximately(nv, Mathf.Round(f * (def.Kind == 'i' ? 1f : 20f)) / (def.Kind == 'i' ? 1f : 20f)))
                    edit[def.Key] = nv;
            }
            GUILayout.EndHorizontal();
        }
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Apply (write the file)", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Change the dungeon settings"))
            ApplySettings();
        GUI.enabled = was;
        if (GUILayout.Button("Revert", GUILayout.Height(26f)))
            edit = Current(s);
        GUILayout.EndHorizontal();
    }

    private static Dictionary<string, object> Current(DungeonSettings s) => new Dictionary<string, object>
    {
        ["resetHours"] = s.ResetHours, ["resetGameDungeons"] = s.ResetGameDungeons, ["gameResetHours"] = s.GameResetHours, ["skipUntouched"] = s.SkipUntouched,
        ["pauseInDesignMode"] = s.PauseInDesignMode, ["respawnMultiplier"] = s.RespawnMultiplier, ["extraChestScale"] = s.ExtraChestScale, ["maxResetsPerTick"] = (float)s.MaxResetsPerTick,
    };

    private void ApplySettings()
    {
        if (edit == null)
            return;
        // Only what changed from the live value goes to the file; the rest of the file stays as it is.
        Dictionary<string, object> now = Current(DungeonApi.Settings);
        var changed = new Dictionary<string, object>();
        foreach (KeyValuePair<string, object> kv in edit)
            if (!now.TryGetValue(kv.Key, out object? old) || old == null || !old.Equals(kv.Value))
                changed[kv.Key] = kv.Value;
        if (changed.Count == 0)
        {
            Add("settings: nothing changed");
            return;
        }
        string? existing = WorldConfigStore.ReadText(DungeonTables.FileName);
        if (!StudioRules.SetSettings(existing, changed, out string text, out string? error))
        {
            Add("settings: " + error);
            return;
        }
        if (!WorldConfigStore.WriteText(DungeonTables.FileName, text))
        {
            Add("settings: the file could not be written (see the log)");
            return;
        }
        Add("settings written: " + string.Join(", ", changed.Keys));
        try
        {
            DungeonApi.ReloadTable();
        }
        catch (Exception e)
        {
            Add("the table could not be read again: " + e.Message);
        }
        edit = null;
    }

    // ---------------------------------------------------------------- the table's rows, read only

    private void DrawTable()
    {
        DungeonTableView t = SafeTable();
        GUILayout.Space(6f);
        GUILayout.Label("The table's rows (read only)", header);
        if (t.Rows.Count == 0)
        {
            GUILayout.Label("The table has no rows. Edit " + DungeonTables.FileName + " in this world's folder, or place a dungeon above with 'Persist'.", sub);
            return;
        }
        tableScroll = GUILayout.BeginScrollView(tableScroll, GUILayout.Height(Mathf.Min(160f, 20f * t.Rows.Count + 8f)));
        foreach (DungeonDef r in t.Rows)
            GUILayout.Label($"{r.Name}: {r.Donor} as {r.Alias}" + (r.Place ? ", placed at its coordinates" : "") + $"; {r.Creatures.Count} creature(s), {r.Chests.Count} chest level(s)" +
                            (r.Dresser.Length > 0 ? ", dresser " + r.Dresser : "") + (r.ChestFiller.Length > 0 ? ", filler " + r.ChestFiller : ""), mono);
        GUILayout.EndScrollView();
    }

    // ---------------------------------------------------------------- the console's answers

    private void DrawLog()
    {
        if (log.Count == 0)
            return;
        GUILayout.Space(6f);
        GUILayout.Label("Answers", header);
        logScroll = GUILayout.BeginScrollView(logScroll, GUILayout.Height(180f));
        foreach (string line in log)
            GUILayout.Label(line, mono);
        GUILayout.EndScrollView();
        if (GUILayout.Button("Clear", GUILayout.Width(80f)))
            log.Clear();
    }

    // ---------------------------------------------------------------- gizmos

    // A ring at each mouth in the colour of its state, and the surface zone square a player must stay out of for a plain admin reset (the mouth is clear when nobody is in that zone).
    public void DrawSceneGizmos()
    {
        if (DungeonInert.IsInert || !DungeonServer.IsServer(out _))
            return;
        Camera? cam = Camera.main;
        Vector3 from = cam != null ? cam.transform.position : (Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero);
        foreach (DungeonInfo d in DungeonApi.All)
        {
            if (Flat(d, from) > 400f * 400f)
                continue;
            Color col = ColorOf(d.State);
            Vector3 mouth = d.Entrance + Vector3.up * 1.5f;
            SceneOverlayGui.DrawWireCircleXZ(mouth, 6f, col, 24);
            SceneOverlayGui.DrawLabel(mouth + Vector3.up * 2f, d.Id + " " + StudioRules.StateWord(d.State), col);
            if (selected == d.Id)
            {
                Vector3 c = ZoneSystem.GetZonePos(d.Zone);
                c.y = d.Entrance.y + 1.5f;
                float h = 32f;
                Vector3 a = c + new Vector3(-h, 0, -h), b = c + new Vector3(h, 0, -h), e = c + new Vector3(h, 0, h), f = c + new Vector3(-h, 0, h);
                SceneOverlayGui.DrawLine3D(a, b, col);
                SceneOverlayGui.DrawLine3D(b, e, col);
                SceneOverlayGui.DrawLine3D(e, f, col);
                SceneOverlayGui.DrawLine3D(f, a, col);
            }
        }
    }

    private static Color ColorOf(DungeonState s)
    {
        switch (s)
        {
            case DungeonState.Due: return new Color(1f, 0.85f, 0.2f, 0.9f);
            case DungeonState.Occupied: return new Color(1f, 0.35f, 0.3f, 0.9f);
            case DungeonState.Resetting: return new Color(0.4f, 0.7f, 1f, 0.9f);
            case DungeonState.Paused:
            case DungeonState.Disabled: return new Color(0.7f, 0.7f, 0.7f, 0.8f);
            default: return new Color(0.4f, 0.9f, 0.5f, 0.85f);
        }
    }

    // ---------------------------------------------------------------- commands

    // Runs a console line: on the machine that runs the world, or sent to the server for an admin. The tab and the console parse the same words.
    private void Run(string line)
    {
        Add("> " + Command + " " + line);
        if (DungeonServer.IsServer(out string why))
        {
            foreach (string answer in DungeonCommands.Answer(StudioRules.Words(line)))
                Add(answer);
            return;
        }
        ZNet? net = ZNet.instance;
        if (net == null)
        {
            Add(Command + ": no world is running");
            return;
        }
        if (net.IsServer())
        {
            Add(Command + ": " + why);
            return;
        }
        net.RemoteCommand(Command + " " + line);
        Add("sent to the server; its answer comes to the console");
    }

    private void Add(string text)
    {
        log.Add(text);
        while (log.Count > 200)
            log.RemoveAt(0);
        DungeonLog.Info(text);
    }

    private static DungeonTableView SafeTable()
    {
        try
        {
            return DungeonApi.Table;
        }
        catch (Exception)
        {
            return DungeonTableView.Empty;
        }
    }

    // The registry and the donors once a second.
    private void Refresh()
    {
        float now = Time.realtimeSinceStartup;
        if (now - snapAt < 1f)
            return;
        snapAt = now;
        try
        {
            infos = DungeonApi.All;
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            IReadOnlyList<string>? members = null;
            try { members = LocationApi.GroupMembers("@dungeons"); } catch (Exception) { }
            if (members != null)
                foreach (string m in members)
                    if (Array.IndexOf(ResetEngineRules.NoGenerator, m) < 0 && seen.Add(m)) list.Add(m);
            foreach (DungeonDef r in SafeTable().Rows)
                if (r.Donor.Length > 0 && seen.Add(r.Donor)) list.Add(r.Donor);
            list.Sort(StringComparer.Ordinal);
            donors = list;
        }
        catch (Exception e)
        {
            DungeonLog.WarnOnce("tabrefresh", "the Dungeons tab could not read the registry (" + e.GetType().Name + ": " + e.Message + ")");
        }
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
