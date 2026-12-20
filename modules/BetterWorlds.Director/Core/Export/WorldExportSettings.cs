// Derived from Better Continents 10 (LGPL-2.1): LiveConfig.cs (the Export group: live, server-authoritative on clients) and SettingsSchema's [09 BetterContinents.Export] keys.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BepInEx.Configuration;
using UnityEngine;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// The world export's settings, section <c>[Export]</c> of the BetterWorlds config, with Better Continents 10's key names and ranges: Allow Export, Hud, Hud Hotkey, Default Size, Default Heightmap Amount,
/// Default Sea Level, Largest Size. They apply at once (Configuration Manager, or an edit of the file: the section is read again when the file changes). On a client, Hud and Allow Export are the SERVER's
/// once it has sent them (<see cref="WorldExportNet"/>); the machine that runs the world (single player, the host, a dedicated server's own console, where an admin's <c>bw_export server</c> runs) may always
/// export. Allow Export turned off while this machine's export runs stops it.
/// </summary>
public static class WorldExportSettings
{
    public const string Section = "Export";

    private static ConfigFile? config;
    private static ConfigEntry<bool>? allowExport, hud;
    private static ConfigEntry<KeyCode>? hudKey;
    private static ConfigEntry<int>? defaultSize, largestSize;
    private static ConfigEntry<float>? defaultAmount, defaultSeaLevel;

    // What the server sent this client this session; null = nothing yet (or this machine runs the world).
    private static bool? serverHud, serverAllowExport;

    /// <summary>Allow Export, Hud and the defaults as this machine's config has them (the built-in values before <see cref="Bind"/>, as in the offline harness).</summary>
    public static bool OwnAllowExport => allowExport?.Value ?? true;
    public static bool OwnHud => hud?.Value ?? false;
    public static KeyCode HudKey => hudKey?.Value ?? KeyCode.F10;

    /// <summary>The largest export this machine makes (Largest Size: 4096, 8192 or 16384).</summary>
    public static int SizeLimit => Math.Max(WorldExportOptions.MinSize, Math.Min(largestSize?.Value ?? WorldExportOptions.MaxSize, WorldExportOptions.MaxSize));

    /// <summary>The server's values while connected (null: none received).</summary>
    internal static (bool? Hud, bool? AllowExport) ServerValues => (serverHud, serverAllowExport);

    /// <summary>This machine is a client of a server (not single player, not the host, not a dedicated server).</summary>
    public static bool IsClient => ZNet.instance != null && !ZNet.instance.IsServer();

    /// <summary>Whether the export status box is on: the server's Hud on its clients once it has sent one, else this game's.</summary>
    public static bool HudEnabled => EffectiveHud(SafeIsClient(), serverHud, OwnHud);

    /// <summary>Why this machine may not run a world export now, or null when it may. Only a client can be refused.</summary>
    public static string? BlockedReason() => BlockedReason(SafeIsClient(), serverAllowExport, OwnAllowExport, WorldExportNet.WaitingForServer);

    // ---- the rules, free of the game (the offline harness checks them) ---------------------------------------------------------------

    internal static bool EffectiveHud(bool isClient, bool? serverValue, bool localValue) => isClient && serverValue.HasValue ? serverValue.Value : localValue;

    /// <summary>
    /// The machine that runs the world may always export. A client follows the server's Allow Export once it has it; while the server's answer is still on its way (<paramref name="waiting"/>) it waits; a
    /// client whose server never answered (an older BetterWorlds) follows its own config, as BC10's clients of older servers did.
    /// </summary>
    internal static string? BlockedReason(bool isClient, bool? serverValue, bool localValue, bool waiting = false)
    {
        if (!isClient) return null;
        if (serverValue.HasValue) return serverValue.Value ? null : "the server does not allow world export (its [Export] Allow Export is off)";
        if (waiting) return "the server's export settings have not arrived yet; try again in a moment";
        return localValue ? null : "Allow Export is off in this game's BetterWorlds config ([Export])";
    }

    /// <summary>BC10's defaults with Default Size (no more than Largest Size), Default Heightmap Amount and Default Sea Level applied.</summary>
    public static WorldExportOptions Defaults()
    {
        var o = new WorldExportOptions();
        if (defaultSize != null) o.Size = Math.Min(defaultSize.Value, SizeLimit);
        if (defaultAmount != null) o.HeightmapAmount = defaultAmount.Value;
        if (defaultSeaLevel != null) o.SeaLevel = defaultSeaLevel.Value;
        return o;
    }

    // ---- binding --------------------------------------------------------------------------------------------------------------------

    /// <summary>Binds the [Export] keys (once) and starts watching the config file for edits.</summary>
    internal static void Bind(ConfigFile file)
    {
        if (config != null) return;
        config = file;
        allowExport = file.Bind(Section, "Allow Export", true,
            "Whether players connected to this server may export the world (bw_export, and Start in the Studio's Export tab). The machine that runs the world always may: single player, the host, and a " +
            "dedicated server's own console (where an admin's 'bw_export server' runs). Applies at once, also to connected players. On a client, the server's value is used instead of this one.");
        hud = file.Bind(Section, "Hud", false,
            "Shows the world export's status box in game (its Hud Hotkey shows and hides it); the Studio's Export tab is there either way. Applies at once. On a client connected to a BetterWorlds server, the " +
            "server's value is used instead.");
        hudKey = file.Bind(Section, "Hud Hotkey", KeyCode.F10,
            "Shows or hides the export status box (with no Shift, Ctrl or Alt held; only while Hud is on). None = no key. Not F7: that is the Studio's key.");
        defaultSize = file.Bind(Section, "Default Size", 4096,
            new ConfigDescription("Pixels per side of an export when bw_export is given no size, and the Export tab's first choice. 2048 and up keep the alt-biome map exact on the game's 12 m grid; every player joining a " +
                                  "world built from the maps downloads them.", new AcceptableValueRange<int>(WorldExportOptions.MinSize, WorldExportOptions.MaxSize)));
        defaultAmount = file.Bind(Section, "Default Heightmap Amount", 1f,
            new ConfigDescription("The Heightmap Amount an export encodes its heights for, unless bw_export or the Export tab says otherwise (heightmap.cfg records it). 1 spans -30 m to 170 m at Sea Level 0.5 and clips " +
                                  "higher ground; 2 spans -30 m to 370 m and keeps every vanilla mountain; 81, the largest, spans -30 m to 16,170 m.", new AcceptableValueRange<float>(0.01f, WorldExportOptions.MaxHeightmapAmount)));
        defaultSeaLevel = file.Bind(Section, "Default Sea Level", 0.5f,
            new ConfigDescription("The Sea Level Adjustment an export encodes its heights for, unless bw_export or the Export tab says otherwise.", new AcceptableValueRange<float>(0f, 1f)));
        largestSize = file.Bind(Section, "Largest Size", WorldExportOptions.MaxSize,
            new ConfigDescription("The largest export, in pixels a side, that this machine makes: the Export tab offers sizes up to it, bw_export refuses bigger ones, and a larger Default Size is used as this. " +
                                  "A 16384 px export takes a dedicated server a few minutes.", new AcceptableValueList<int>(4096, 8192, 16384)));
        allowExport.SettingChanged += (_, __) => OwnValueChanged();
        hud.SettingChanged += (_, __) => OwnValueChanged();
        if (hudKey.Value == KeyCode.F7)
            BetterWorldsDirector.Log?.LogWarning("[Export] [Export] Hud Hotkey is F7, the Studio's key: pressing it does both. Pick another key.");
        StudioHotkeys.Register("export.hud", () => HudKey, () => false);
        StartWatcher(file);
    }

    // Hud or Allow Export changed in this game's config.
    private static void OwnValueChanged()
    {
        bool h = OwnHud, allow = OwnAllowExport;
        ZNet? net = ZNet.instance;
        if (net != null && net.IsServer())
        {
            // This machine runs the world, so its values are the server's: every connected client follows.
            WorldExport.Say($"BetterWorlds export settings: status box {(h ? "on" : "off")}, players {(allow ? "may" : "may not")} export the world. Sending them to the connected clients.");
            WorldExportNet.SendToAll();
        }
        else if (SafeIsClient() && (serverHud.HasValue || serverAllowExport.HasValue))
            WorldExport.Say("BetterWorlds export settings changed in this game's config; the server's Hud and Allow Export apply while connected to it.");
        EnforceAllowed();
    }

    /// <summary>A client receives the server's values: they stand in for its own until the connection ends.</summary>
    internal static void ReceiveServerValues(bool h, bool allow)
    {
        bool first = !serverHud.HasValue;
        bool changed = serverHud != h || serverAllowExport != allow;
        serverHud = h;
        serverAllowExport = allow;
        string text = $"export status box {(h ? "on" : "off")}, world export {(allow ? "allowed" : "not allowed")}";
        if (first) BetterWorldsDirector.Log?.LogInfo($"[Export] The server's export settings apply while connected: {text}.");
        else if (changed) WorldExport.Say($"BetterWorlds: the server changed its export settings: {text}.");
        EnforceAllowed();
    }

    /// <summary>A new session, or the connection ended: this game's own values apply again.</summary>
    internal static void ClearServerValues()
    {
        if (serverHud.HasValue || serverAllowExport.HasValue) BetterWorldsDirector.Log?.LogInfo("[Export] Export settings: this game's own config applies again.");
        serverHud = null;
        serverAllowExport = null;
    }

    // Allow Export turned off for this machine while its export runs: stop it, as the server (or the player) asked.
    private static void EnforceAllowed()
    {
        if (!WorldExport.IsRunning) return;
        string? reason = BlockedReason();
        if (reason == null) return;
        WorldExport.Say($"World export stopped: {reason}.", warning: true);
        WorldExport.Cancel();
    }

    private static bool SafeIsClient()
    {
        try { return IsClient; }
        catch (Exception) { return false; }
    }

    // ---- an edit of the config file applies at once (the [Export] section only) --------------------------------------------------------

    // BepInEx reads its file once. The watcher notes a change on its own thread (a timestamp and a flag: nothing else is safe there); Update, on the main thread, reads the [Export] section again once the
    // file has been quiet for half a second. Only this section's values are set, so no other BetterWorlds setting is touched by an edit elsewhere in the file.
    private static readonly long DebounceTicks = TimeSpan.FromMilliseconds(500).Ticks;
    private static FileSystemWatcher? watcher;
    private static long lastChangeTicks;
    private static volatile bool changePending;

    private static void StartWatcher(ConfigFile file)
    {
        try
        {
            string path = file.ConfigFilePath;
            string? dir = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return;
            watcher = new FileSystemWatcher(dir, name) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size, IncludeSubdirectories = false };
            watcher.Changed += (_, __) => MarkChanged();
            watcher.Created += (_, __) => MarkChanged();
            watcher.Renamed += (_, __) => MarkChanged();
            watcher.Error += (_, __) => MarkChanged();
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            watcher?.Dispose();
            watcher = null;
            BetterWorldsDirector.Log?.LogInfo($"[Export] The config file is not watched ({ex.Message}); an edit of [Export] applies after a restart, a change in Configuration Manager at once.");
        }
    }

    private static void MarkChanged()
    {
        Interlocked.Exchange(ref lastChangeTicks, DateTime.UtcNow.Ticks);
        changePending = true;
    }

    /// <summary>Main thread, every frame.</summary>
    internal static void Update()
    {
        if (!changePending || DateTime.UtcNow.Ticks - Interlocked.Read(ref lastChangeTicks) < DebounceTicks) return;
        changePending = false;
        ReloadSection();
    }

    private static void ReloadSection()
    {
        ConfigFile? file = config;
        if (file == null) return;
        Dictionary<string, string> values;
        try { values = ReadSection(File.ReadAllText(file.ConfigFilePath), Section); }
        catch (Exception) { return; }      // the next change reads it again
        bool saveOnSet = file.SaveOnConfigSet;
        file.SaveOnConfigSet = false;      // the values come from the file: writing them back would wake the watcher again
        try
        {
            foreach (ConfigEntryBase? entry in new ConfigEntryBase?[] { allowExport, hud, hudKey, defaultSize, defaultAmount, defaultSeaLevel, largestSize })
            {
                if (entry == null || !values.TryGetValue(entry.Definition.Key, out string? text)) continue;
                try
                {
                    if (entry.GetSerializedValue() != text) entry.SetSerializedValue(text);
                }
                catch (Exception) { /* a value that does not read keeps the old one */ }
            }
        }
        finally
        {
            file.SaveOnConfigSet = saveOnSet;
        }
    }

    /// <summary>The <c>Key = value</c> lines of one <c>[section]</c> of a BepInEx config text. Pure.</summary>
    internal static Dictionary<string, string> ReadSection(string text, string section)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        bool inside = false;
        foreach (string raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[')
            {
                inside = line.EndsWith("]", StringComparison.Ordinal) && line.Substring(1, line.Length - 2).Trim() == section;
                continue;
            }
            if (!inside) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }
        return values;
    }
}
