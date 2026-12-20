// Derived from Better Continents 10 (LGPL-2.1): ExportHud's status box (ExportHud.cs: DrawStatusBox, HandleHotkeys, the hiding rules).

using System;
using System.Collections;
using UnityEngine;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// The world export's own component (one hidden object that lives for the whole game): it steps the export's coroutine, keeps the server's settings coming (<see cref="WorldExportNet.Tick"/>), reads the
/// <c>[Export]</c> section again after an edit of the file, and draws the status box: while <c>[Export] Hud</c> is on (the server's value on its clients), a small box with what the export is doing, shown by
/// itself while an export runs and for half a minute after it ends, and shown or hidden with the Hud Hotkey (a plain key press, never while the player types). The game's menu, its own "hide the HUD" and a
/// headless server hide it. Nothing here ever throws into Unity.
/// </summary>
internal sealed class ExportBehaviour : MonoBehaviour
{
    private static ExportBehaviour? instance;
    private static bool boxToggled;
    private static int seenGeneration;
    private static float endedAt = -1000f;
    private static GUIStyle? text;

    /// <summary>Creates the component once (the Director's Awake, through the module).</summary>
    internal static void Ensure()
    {
        if (instance != null) return;
        var go = new GameObject("BetterWorlds.Export");
        DontDestroyOnLoad(go);
        go.hideFlags = HideFlags.HideAndDontSave;
        instance = go.AddComponent<ExportBehaviour>();
        WorldExport.Starter = routine =>
        {
            if (instance == null) return false;
            instance.StartCoroutine(routine);
            return true;
        };
    }

    private void Update()
    {
        try
        {
            WorldExportNet.Tick();
            WorldExportSettings.Update();
            if (WorldExport.Generation != seenGeneration)
            {
                seenGeneration = WorldExport.Generation;
                endedAt = Time.realtimeSinceStartup;
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning("[Export] " + ex.Message);
        }
    }

    private void OnGUI()
    {
        try
        {
            Event? e = Event.current;
            if (e == null || !WorldExportSettings.HudEnabled || !InWorldWithScreen()) return;
            // A plain key press only, on key up, never while the player types: the key toggles the box.
            KeyCode key = WorldExportSettings.HudKey;
            if (e.type == EventType.KeyUp && key != KeyCode.None && e.keyCode == key && (e.modifiers & (EventModifiers.Shift | EventModifiers.Control | EventModifiers.Alt | EventModifiers.Command)) == 0
                && !Typing())
            {
                boxToggled = !boxToggled;
                e.Use();
            }
            bool recent = Time.realtimeSinceStartup - endedAt < 30f;
            if (!(boxToggled || WorldExport.IsRunning || recent)) return;
            if (HiddenByGame()) return;
            DrawBox();
        }
        catch (ExitGUIException)
        {
            throw;
        }
        catch (Exception)
        {
            // The box is a help, never a problem.
        }
    }

    private static bool InWorldWithScreen()
    {
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return false;
        WorldGenerator? wg = WorldGenerator.instance;
        return ZNet.instance != null && wg != null && wg.m_world != null && !wg.m_world.m_menu;
    }

    private static bool HiddenByGame()
    {
        try
        {
            return Menu.IsVisible() || Hud.IsUserHidden();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool Typing()
    {
        try
        {
            Chat? chat = Chat.instance;
            if (chat != null && chat.HasFocus()) return true;
            if (Console.IsVisible() || TextInput.IsVisible() || Minimap.InTextInput()) return true;
            return UI.WorldBuilderStudio.TextFieldFocused;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void DrawBox()
    {
        text ??= new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true, fontSize = 12 };
        float w = 360f, h = 92f;
        var rect = new Rect(Screen.width - w - 20f, 20f, w, h);
        GUI.Box(rect, "");
        GUILayout.BeginArea(new Rect(rect.x + 8f, rect.y + 6f, rect.width - 16f, rect.height - 12f));
        GUILayout.Label("<b><color=#e7c66b>World export</color></b>", text);
        if (WorldExport.IsRunning)
        {
            GUILayout.Label($"{WorldExport.Phase} {WorldExport.Progress:0}%  (overall {WorldExport.Overall:0}%)", text);
            Rect bar = GUILayoutUtility.GetRect(rect.width - 16f, 8f);
            GUI.Box(bar, "");
            GUI.Box(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(WorldExport.Overall / 100f), bar.height), "");
        }
        else if (WorldExport.LastError != null)
            GUILayout.Label($"<color=#ff7755>{WorldExport.Phase}: {WorldExport.LastError}</color>", text);
        else if (WorldExport.LastExportDir != null)
            GUILayout.Label($"{WorldExport.Phase}: {WorldExport.LastExportDir}", text);
        else
            GUILayout.Label("No export yet: the Studio's Export tab, or bw_export in the console (F5).", text);
        GUILayout.EndArea();
    }

    /// <summary>For the offline harness: steps a coroutine to its end on the calling thread, a millisecond between steps.</summary>
    internal static void RunToEnd(IEnumerator routine, int timeoutMs = 600000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (routine.MoveNext())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("the export did not end in time");
            System.Threading.Thread.Sleep(1);
        }
    }
}
