using System;
using System.Collections.Generic;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Director.UI;

/// <summary>
/// Modern in-game visual suite for BetterWorlds (F7).
///
/// Input model (audit H2):
///  * While the window is open the mouse cursor is FREE (the game would otherwise keep it locked and hidden), and camera look is
///    paused so moving the cursor doesn't spin the view. Hold the AIM KEY (default LEFT ALT, <c>[Studio] AimKey</c>) to "aim": the cursor locks again, look/move/attack work and
///    crosshair tools (Add Crosshair Point, terrain brush) can be used; release it to click in the window.
///  * Typing in a field blocks the game's input through PlayerController.TakeInput (movement, jump, attack, look) and Player.TakeInput
///    (hotkeys) -- see the Harmony patches in BetterWorldsDirector.
///  * Tabs are cycled with PageUp / PageDown (Tab is the game's Inventory key).
/// </summary>
public static class WorldBuilderStudio
{
    private static bool isVisible = false;
    private static int escClosedFrame = -1;
    public static bool JustClosedByEscape => escClosedFrame == Time.frameCount;
    private static int selectedTabIndex = 0;
    private static Rect windowRect = new(40f, 40f, 820f, 620f);
    private static Vector2 scrollPos;
    private static readonly HashSet<string> FaultedTabs = new();

    private static GUIStyle? tabButtonStyle;
    private static GUIStyle? selectedTabStyle;
    private static GUIStyle? headerStyle;

    public static bool IsVisible => isVisible;

    private static BepInEx.Configuration.ConfigEntry<KeyCode>? aimKeyEntry, toggleKeyEntry, tabPrevKeyEntry, tabNextKeyEntry;
    private static BepInEx.Configuration.ConfigEntry<float>? windowXEntry, windowYEntry;
    private static bool positionRestored;

    /// <summary>The key that opens / closes the studio (<c>[Studio] ToggleKey</c>, default F7).</summary>
    public static KeyCode ToggleKey => toggleKeyEntry != null ? toggleKeyEntry.Value : KeyCode.F7;

    /// <summary>Previous / next studio tab (<c>[Studio] TabPrevKey</c> / <c>TabNextKey</c>, default PageUp / PageDown; Tab itself is the game's Inventory key).</summary>
    public static KeyCode TabPrevKey => tabPrevKeyEntry != null ? tabPrevKeyEntry.Value : KeyCode.PageUp;
    public static KeyCode TabNextKey => tabNextKeyEntry != null ? tabNextKeyEntry.Value : KeyCode.PageDown;

    /// <summary>The key held for aim mode (<c>[Studio] AimKey</c>, default Left Alt).</summary>
    public static KeyCode AimKey => aimKeyEntry != null ? aimKeyEntry.Value : KeyCode.LeftAlt;

    /// <summary>Binds the studio's own settings. Called from the Director's Awake.</summary>
    internal static void Initialize(BepInEx.Configuration.ConfigFile config)
    {
        aimKeyEntry = config.Bind("Studio", "AimKey", KeyCode.LeftAlt,
            "Hold this key while the studio is open to aim: the cursor locks again and look / move / attack work (crosshair tools). " +
            "Default Left Alt. Valheim's own 'Alt Place' (build mode) is Left Shift unless you rebound it; if you rebound Alt Place to this key, pick another one here.");
        toggleKeyEntry = config.Bind("Studio", "ToggleKey", KeyCode.F7, "Opens and closes the BetterWorlds studio. A key the game uses for something else triggers both: the log warns when you pick one.");
        tabPrevKeyEntry = config.Bind("Studio", "TabPrevKey", KeyCode.PageUp, "Previous studio tab (while no text field has focus).");
        tabNextKeyEntry = config.Bind("Studio", "TabNextKey", KeyCode.PageDown, "Next studio tab (while no text field has focus).");
        windowXEntry = config.Bind("Studio", "WindowX", -1f, "Saved horizontal position of the F7 Studio window (-1 = default).");
        windowYEntry = config.Bind("Studio", "WindowY", -1f, "Saved vertical position of the F7 Studio window (-1 = default).");

        // The studio's keys are listed with the other BetterWorlds hotkeys (they only ever fire from the IMGUI event, so they mask nothing), and a clash with the game is reported once.
        StudioHotkeys.Register("studio.toggle", () => ToggleKey, () => false);
        StudioHotkeys.Register("studio.tab.prev", () => TabPrevKey, () => false);
        StudioHotkeys.Register("studio.tab.next", () => TabNextKey, () => false);
        WarnClashes();
        foreach (var entry in new[] { toggleKeyEntry, tabPrevKeyEntry, tabNextKeyEntry, aimKeyEntry })
            entry.SettingChanged += (_, __) => WarnClashes();
    }

    private static readonly HashSet<string> WarnedClashes = new();

    /// <summary>Warns (once per key) when a studio key is one the game itself uses in normal play, or when two studio keys are the same.</summary>
    private static void WarnClashes()
    {
        try
        {
            foreach (var (label, key) in new[] { ("ToggleKey", ToggleKey), ("TabPrevKey", TabPrevKey), ("TabNextKey", TabNextKey), ("AimKey", AimKey) })
            {
                string used = VanillaKeys.Describe(key, includeMinor: false);
                if (used.Length > 0 && WarnedClashes.Add(label + key))
                    BetterWorldsDirector.Log?.LogWarning($"[Studio] {label} = {StudioHotkeys.Label(key)} is also used by the game ({used}); pressing it will do both. Pick another key in the [Studio] section of the BepInEx config.");
            }
            if ((ToggleKey == TabPrevKey || ToggleKey == TabNextKey || TabPrevKey == TabNextKey) && WarnedClashes.Add("dup" + ToggleKey + TabPrevKey + TabNextKey))
                BetterWorldsDirector.Log?.LogWarning("[Studio] ToggleKey, TabPrevKey and TabNextKey must be three different keys.");
        }
        catch { /* a warning only */ }
    }

    /// <summary>The aim key is held while the studio is open: cursor locked, game input fully active.</summary>
    public static bool AimMode => isVisible && Input.GetKey(AimKey);

    /// <summary>A studio text field has keyboard focus (and the studio is not in aim mode).</summary>
    public static bool TextFieldFocused
    {
        get
        {
            if (!isVisible || AimMode) return false;
            try { return GUIUtility.keyboardControl != 0; }
            catch { return false; }
        }
    }

    /// <summary>The studio wants the mouse cursor (window open and not aiming).</summary>
    public static bool FreeCursor => isVisible && !AimMode;

    /// <summary>
    /// True when the game must not receive movement / attack / hotkey input: a studio text field has keyboard focus, or the (free) mouse
    /// cursor is over the window. Never true in aim mode.
    /// </summary>
    public static bool IsBlockingInput
    {
        get
        {
            if (!isVisible || AimMode) return false;
            try
            {
                if (GUIUtility.keyboardControl != 0) return true;
            }
            catch { /* outside an IMGUI pass the control id may be unavailable */ }
            Vector2 mousePos = new(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            return windowRect.Contains(mousePos);
        }
    }

    /// <summary>Toggles Studio HUD visibility.</summary>
    public static void ToggleVisibility()
    {
        isVisible = !isVisible;
        if (!isVisible) ClearFocus();
    }

    private static void ClearFocus()
    {
        try
        {
            GUI.FocusControl(null);
            GUIUtility.keyboardControl = 0;
        }
        catch { }
    }

    /// <summary>World change: forget per-world UI state.</summary>
    internal static void ResetForWorldChange()
    {
        FaultedTabs.Clear();
        UtilitiesStudioTab.ResetState();
    }

    private static bool GameTextInputActive()
    {
        // Unity null checks on purpose: Chat.instance stays non-null (destroyed) after leaving a world.
        Chat? chat = Chat.instance;
        if (chat != null && chat.HasFocus()) return true;
        return Console.IsVisible();
    }

    /// <summary>Called during IMGUI event loop to handle hotkeys and render the studio window.</summary>
    public static void OnGUI()
    {
        Event e = Event.current;
        if (e == null) return;

        // Better Continents 10's window key, looked up once all plugins are loaded (BC10 may load after the Director).
        BcWindowKey.CheckOnce();

        // Toggle on the toggle key (default F7) key up (ignoring while typing in chat/console)
        if (e.type == EventType.KeyUp && e.keyCode == ToggleKey)
        {
            if (!GameTextInputActive())
            {
                ToggleVisibility();
                BcWindowKey.Pressed(e);
                e.Use();
            }
        }

        if (!isVisible) return;

        // Menus v2.1: close cleanly when the player dies, the pause/inventory/map opens, or HUD is hidden
        if (ShouldAutoClose())
        {
            isVisible = false;
            ClearFocus();
            return;
        }

        // Clear keyboard focus if user clicks outside the window
        if (e.type == EventType.MouseDown && !windowRect.Contains(e.mousePosition))
        {
            ClearFocus();
        }

        // Menus v2.1: Escape clears text focus first, or closes the Studio window cleanly without opening the pause menu
        if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
        {
            if (GUIUtility.keyboardControl != 0)
            {
                ClearFocus();
            }
            else
            {
                isVisible = false;
                escClosedFrame = Time.frameCount;
                ClearFocus();
            }
            e.Use();
            return;
        }

        // Tab cycling (PageUp / PageDown) when no text field has focus. Tab itself is the game's Inventory key.
        if (GUIUtility.keyboardControl == 0 && e.type == EventType.KeyDown && (e.keyCode == TabNextKey || e.keyCode == TabPrevKey))
        {
            var allTabs = ModuleRegistry.AllStudioTabs;
            if (allTabs.Count > 0)
            {
                int step = e.keyCode == TabNextKey ? 1 : -1;
                selectedTabIndex = (selectedTabIndex + step + allTabs.Count) % allTabs.Count;
                e.Use();
            }
        }

        InitStyles();
        if (!positionRestored && windowXEntry != null && windowYEntry != null)
        {
            positionRestored = true;
            if (windowXEntry.Value >= 0f) windowRect.x = windowXEntry.Value;
            if (windowYEntry.Value >= 0f) windowRect.y = windowYEntry.Value;
        }
        windowRect.width = Mathf.Min(820f, Screen.width - 20f);
        windowRect.height = Mathf.Min(640f, Screen.height - 20f);
        float prevX = windowRect.x, prevY = windowRect.y;
        windowRect = GUI.Window(987654, windowRect, DrawWindow, "BetterWorlds Studio - Live World Builder");
        windowRect.x = Mathf.Clamp(windowRect.x, 0f, Mathf.Max(0f, Screen.width - windowRect.width));
        windowRect.y = Mathf.Clamp(windowRect.y, 0f, Mathf.Max(0f, Screen.height - windowRect.height));
        if ((Mathf.Abs(windowRect.x - prevX) > 0.5f || Mathf.Abs(windowRect.y - prevY) > 0.5f) && windowXEntry != null && windowYEntry != null)
        {
            windowXEntry.Value = Mathf.Round(windowRect.x);
            windowYEntry.Value = Mathf.Round(windowRect.y);
        }

        // Allow active tab to draw in-world gizmos/overlays
        var tabs = ModuleRegistry.AllStudioTabs;
        if (selectedTabIndex >= 0 && selectedTabIndex < tabs.Count)
        {
            var tab = tabs[selectedTabIndex];
            if (!FaultedTabs.Contains(tab.TabTitle))
            {
                try
                {
                    tab.DrawSceneGizmos();
                }
                catch (Exception ex) when (ex is not ExitGUIException)
                {
                    Fault(tab, "DrawSceneGizmos", ex);
                }
            }
        }
    }

    private static void Fault(IStudioTab tab, string where, Exception ex)
    {
        if (FaultedTabs.Add(tab.TabTitle))
            BetterWorldsDirector.Log?.LogError($"[WorldBuilderStudio] Tab '{tab.TabTitle}' threw in {where}; it is disabled until you restart the game or change world. {ex}");
    }

    private static void InitStyles()
    {
        if (headerStyle != null) return;

        headerStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft,
            richText = true
        };

        tabButtonStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 12,
            fontStyle = FontStyle.Normal,
            fixedHeight = 28f
        };

        selectedTabStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            fixedHeight = 28f
        };
    }

    private static bool ShouldAutoClose()
    {
        try
        {
            if (Menu.IsVisible()) return true;
            if (InventoryGui.IsVisible()) return true;
            if (Minimap.IsOpen()) return true;
            if (Hud.IsUserHidden()) return true;
            if (Player.m_localPlayer != null && Player.m_localPlayer.IsDead()) return true;
        }
        catch { }
        return false;
    }

    private static void DrawWindow(int windowId)
    {

        // Close button at top right
        if (GUI.Button(new Rect(windowRect.width - 50f, 4f, 44f, 20f), "X"))
        {
            isVisible = false;
            ClearFocus();
        }

        GUILayout.BeginVertical();

        DrawStatusBar();
        string? clash = BcWindowKey.Notice;
        if (clash != null) GUILayout.Label($"<color=#ffaa33>{clash}</color>", headerStyle ?? GUI.skin.label);
        DesignNotices.DrawStrip();
        GUILayout.Space(6f);
        DrawTabButtons();
        GUILayout.Space(6f);

        // Tab Content Area with ScrollView
        scrollPos = GUILayout.BeginScrollView(scrollPos, GUI.skin.box);
        var tabs = ModuleRegistry.AllStudioTabs;
        if (tabs.Count == 0)
        {
            GUILayout.Label("No interactive module tabs registered. Core Director running in headless/vanilla mode.", headerStyle);
        }
        else if (selectedTabIndex >= 0 && selectedTabIndex < tabs.Count)
        {
            var tab = tabs[selectedTabIndex];
            if (FaultedTabs.Contains(tab.TabTitle))
            {
                GUILayout.Label($"The '{tab.TabTitle}' tab hit an error and was disabled. See BepInEx/LogOutput.log.", GUI.skin.label);
            }
            else
            {
                try
                {
                    tab.DrawTab(new Rect(0, 0, windowRect.width - 40f, windowRect.height - 160f));
                }
                catch (Exception ex) when (ex is not ExitGUIException)
                {
                    Fault(tab, "DrawTab", ex);
                    GUIUtility.ExitGUI();      // abort this IMGUI event cleanly (layout groups may be unbalanced)
                }
            }
        }
        GUILayout.EndScrollView();

        DrawFooter();

        // Menus v2.1 footer + Close button + drag by any empty part of the window
        GUILayout.BeginHorizontal(GUI.skin.box);
        GUILayout.Label($"<color=#94a3b8>Esc or {StudioHotkeys.Label(ToggleKey)} closes  •  Drag empty space to move  •  Hold {StudioHotkeys.Label(AimKey)} to aim</color>", headerStyle);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Close", GUILayout.Width(84f), GUILayout.Height(24f)))
        {
            isVisible = false;
            ClearFocus();
        }
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();
        GUI.DragWindow();
    }

    private static void DrawStatusBar()
    {
        GUILayout.BeginHorizontal(GUI.skin.box);

        string worldName = WorldGenerator.instance?.m_world?.m_name ?? "None";
        Vector3 playerPos = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
        string authority = !StudioAuthority.CanEditWorld
            ? "<color=#ffaa33>Read-only (not host/admin)</color>"
            : (LiveConfigDirector.HasAuthority ? "<color=#55ff55>Host/Authority</color>" : "<color=#55ff55>Admin</color>");
        string lockState = WorldConfigStore.WorldgenLocked ? "frozen" : (WorldConfigStore.InWorld ? "UNLOCKED" : "menu");

        GUILayout.Label($"World: <b>{worldName}</b>  |  Pos: ({playerPos.x:F0}, {playerPos.z:F0}) Alt: {playerPos.y:F0}m  |  {authority}  |  Worldgen: {lockState}", headerStyle);

        // Local to this machine and this session (not saved, not synced): see the tooltip.
        BetterWorldsDirector.GlobalEnableNPCs = GUILayout.Toggle(
            BetterWorldsDirector.GlobalEnableNPCs,
            new GUIContent(BetterWorldsDirector.GlobalEnableNPCs ? " NPCs: <color=#55ff55>ON</color>" : " NPCs: <color=#ff5555>OFF</color>",
                "Local switch for new creature spawns on THIS machine, this session only. Not saved, not synced to other players."),
            GUILayout.Width(105f)
        );

        // Read by Lands / Mountains when a world loads, so it only takes effect from the next world load.
        BetterWorldsDirector.BC_LegacyConfig = GUILayout.Toggle(
            BetterWorldsDirector.BC_LegacyConfig,
            new GUIContent(BetterWorldsDirector.BC_LegacyConfig ? " BC Legacy: <color=#ffaa33>ON</color> (new worlds)" : " BC Legacy: off (new worlds)",
                "Better Continents compatibility mode for worlds created or first loaded from now on. A world keeps the value it was created with " +
                $"(this world: {(BetterWorldsDirector.BC_LegacyMode ? "ON" : "off")}); on a server the server's value is used. Saved in the BepInEx config."),
            GUILayout.Width(190f)
        );

        GUILayout.EndHorizontal();
    }

    private static void DrawTabButtons()
    {
        var tabs = ModuleRegistry.AllStudioTabs;
        if (tabs.Count == 0) return;

        int tabsPerRow = 6;
        int totalTabs = tabs.Count;
        int rows = (totalTabs + tabsPerRow - 1) / tabsPerRow;

        for (int r = 0; r < rows; r++)
        {
            GUILayout.BeginHorizontal();
            int startIdx = r * tabsPerRow;
            int endIdx = Mathf.Min(startIdx + tabsPerRow, totalTabs);

            for (int i = startIdx; i < endIdx; i++)
            {
                bool isSelected = i == selectedTabIndex;
                var style = isSelected ? selectedTabStyle : tabButtonStyle;

                if (GUILayout.Button(tabs[i].TabTitle, style, GUILayout.Height(28f), GUILayout.ExpandWidth(true)))
                {
                    selectedTabIndex = i;
                }
            }
            GUILayout.EndHorizontal();
        }
    }

    private static void DrawFooter()
    {
        GUILayout.BeginHorizontal();

        string rebuild = TerrainEditHelper.IsRebuilding ? "Rebuilding terrain..." : "Rebuild Loaded Terrain";
        GUI.enabled = !TerrainEditHelper.IsRebuilding;
        if (GUILayout.Button(rebuild, GUILayout.Height(26f)))
        {
            TerrainEditHelper.InvalidateAndRebuildAllHeightmaps();
        }
        GUI.enabled = true;

        string hint = !string.IsNullOrEmpty(GUI.tooltip)
            ? GUI.tooltip
            : $"Hold {StudioHotkeys.Label(AimKey)} to aim with the crosshair  |  {StudioHotkeys.Label(TabPrevKey)}/{StudioHotkeys.Label(TabNextKey)}: switch tab  |  {StudioHotkeys.Label(ToggleKey)}: close";
        GUILayout.Label($"<color=#94a3b8>{hint}</color>", headerStyle ?? GUI.skin.label);

        GUILayout.EndHorizontal();
    }

    /// <summary>
    /// Better Continents 10's export window opens on its <c>[Export] Window Hotkey</c> (F7 by default) while its <c>Hud</c> is on (off by default; on a client the server's value wins), so with both mods
    /// installed one key can open both windows. Read by reflection (Better Continents may not be installed, and may load after the Director): its plugin's own config entries, and its
    /// <c>LiveConfig.HudEnabled</c> for the Hud a client actually uses. A clash logs one warning and shows one line in the studio (and once a session a message on the screen) naming the keys and how
    /// to change either. Never throws.
    /// </summary>
    private static class BcWindowKey
    {
        private const string BcGuid = "BetterContinents";

        private static bool lookedUp, warned, messaged;
        private static BepInEx.Configuration.ConfigEntryBase? windowKeyEntry, hudEntry;
        private static System.Reflection.PropertyInfo? hudLive;

        /// <summary>The line the studio shows while the keys clash; null when they do not.</summary>
        public static string? Notice { get; private set; }

        /// <summary>First OnGUI: every plugin is loaded by now. Looks Better Continents' entries up and warns once when its window key is the studio's and its Hud is on.</summary>
        public static void CheckOnce()
        {
            if (lookedUp) return;
            lookedUp = true;
            try
            {
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(BcGuid, out BepInEx.PluginInfo info) || info?.Instance == null) return;
                Type plugin = info.Instance.GetType();
                const System.Reflection.BindingFlags Static = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                // Better Continents 10 keeps its bound entries in static fields of the plugin class; the config itself is the fallback, by the entries' names.
                windowKeyEntry = plugin.GetField("ConfigExportWindowKey", Static)?.GetValue(null) as BepInEx.Configuration.ConfigEntryBase;
                hudEntry = plugin.GetField("ConfigExportHud", Static)?.GetValue(null) as BepInEx.Configuration.ConfigEntryBase;
                if ((windowKeyEntry == null || hudEntry == null) && info.Instance.Config is IEnumerable<KeyValuePair<BepInEx.Configuration.ConfigDefinition, BepInEx.Configuration.ConfigEntryBase>> entries)
                    foreach (KeyValuePair<BepInEx.Configuration.ConfigDefinition, BepInEx.Configuration.ConfigEntryBase> kv in entries)
                    {
                        if (!kv.Key.Section.EndsWith("Export", StringComparison.Ordinal)) continue;
                        if (windowKeyEntry == null && kv.Key.Key == "Window Hotkey") windowKeyEntry = kv.Value;
                        else if (hudEntry == null && kv.Key.Key == "Hud") hudEntry = kv.Value;
                    }
                hudLive = plugin.Assembly.GetType("BetterContinents.LiveConfig")?.GetProperty("HudEnabled", Static);
                if (Clashes(out string line))
                {
                    warned = true;
                    BetterWorldsDirector.Log?.LogWarning("[Studio] " + line);
                }
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogInfo($"[Studio] Better Continents' window key could not be read ({ex.Message}); no clash check.");
            }
        }

        /// <summary>The studio's key was pressed: the notice follows the keys and the Hud as they are now (both can change while the game runs).</summary>
        public static void Pressed(Event e)
        {
            if (windowKeyEntry == null) return;
            bool clash = Clashes(out string line);
            // Better Continents only takes the key with no Shift, Ctrl or Alt held.
            if (clash && (e.modifiers & (EventModifiers.Shift | EventModifiers.Control | EventModifiers.Alt | EventModifiers.Command)) != 0) return;
            if (!clash) return;
            if (!warned)
            {
                warned = true;
                BetterWorldsDirector.Log?.LogWarning("[Studio] " + line);
            }
            if (!messaged && isVisible)
            {
                messaged = true;
                try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.TopLeft, $"{StudioHotkeys.Label(ToggleKey)} opens Better Continents' export window too: see the studio's top line."); }
                catch { /* the line in the studio says it */ }
            }
        }

        private static bool Clashes(out string line)
        {
            line = "";
            Notice = null;
            try
            {
                if (windowKeyEntry?.BoxedValue is not KeyCode bcKey || bcKey == KeyCode.None || bcKey != ToggleKey) return false;
                bool hud = hudLive != null ? hudLive.GetValue(null) is true : hudEntry?.BoxedValue is true;
                if (!hud) return false;
                string key = StudioHotkeys.Label(bcKey);
                line = $"{key} opens this studio AND Better Continents' export window (its Hud is on). Change [Studio] ToggleKey in com.wubarrk.betterworlds.cfg, " +
                       "or Window Hotkey (or Hud) in the Export section of BetterContinents.cfg.";
                Notice = line;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
