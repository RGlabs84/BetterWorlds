// Derived from Better Continents 10 (LGPL-2.1): WorldExportCommands (DebugUtils.Export.cs) and ConsoleTools (the admin a server runs a command for).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// <c>bw_export</c>: the world export for any player, not a cheat (BC10's <c>bc_export</c>, the same words). Gated by Allow Export (the server's say on a client); a client's export holds only the locations
/// the server shows on the map. <c>bw_export server ...</c> asks a dedicated server to export its own world: the game's <c>ZNet.RemoteCommand</c> checks its adminlist.txt and runs the command on its console,
/// and the answers (the export's end too) come back to the admin who asked. <c>bc_export</c> is the same command while Better Continents 10 is not installed (with it, <c>bc_export</c> is BC10's own).
/// </summary>
public static class WorldExportCommands
{
    public const string PrimaryName = "bw_export";
    public const string AliasName = "bc_export";

    public static string Usage(string name = PrimaryName) => $"{name} [status | cancel | server <options> | <options>] - options: {WorldExportOptionsParser.OptionsUsage}";

    /// <summary>The admin a server runs a remote console command for, while the command runs (<see cref="WorldExportRemoteCallerPatch"/>).</summary>
    internal static ZRpc? RemoteCaller;

    private static Terminal.ConsoleCommand? alias;

    /// <summary>Registers bw_export, and bc_export when Better Continents is not loaded and no other mod holds the name. Safe to call again.</summary>
    internal static void Register()
    {
        Add(PrimaryName);
        bool bcLoaded;
        try { bcLoaded = BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("BetterContinents"); }
        catch (Exception) { bcLoaded = false; }
        if (!bcLoaded && ConsoleRoute.NameFree(AliasName, alias)) alias = Add(AliasName);
    }

    private static Terminal.ConsoleCommand? Add(string name)
    {
        try
        {
            return new Terminal.ConsoleCommand(name,
                "[status | cancel | server ... | size and options] - BetterWorlds: export the loaded world as a Studio project folder (" + name + " help)",
                args => RunLine(Rest(args, name), Output(args.Context), name),
                isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: () => new List<string> { "status", "cancel", "server", "help" }
                    .Concat(new[] { 1024, 2048, 4096, 8192, 16384 }.Where(s => s <= WorldExportSettings.SizeLimit).Select(s => s.ToString(CultureInfo.InvariantCulture))).ToList(),
                alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[Export] Could not register the {name} console command: {ex.Message}");
            return null;
        }
    }

    // The console that asked, the log, and the admin a server runs it for.
    private static Action<string> Output(Terminal? console)
    {
        ZRpc? caller = RemoteCaller;
        return line =>
        {
            try { console?.AddString(line); }
            catch (Exception) { /* the console that asked is gone */ }
            BetterWorldsDirector.Log?.LogInfo("[Export] " + line);
            if (caller == null) return;
            try { ZNet.instance?.RemotePrint(caller, line); }
            catch (Exception) { /* the admin left */ }
        };
    }

    // The admin's console alone, for what the export says later (its end); null when no admin asked.
    private static Action<string>? RemoteEcho()
    {
        ZRpc? caller = RemoteCaller;
        if (caller == null) return null;
        return line =>
        {
            try { ZNet.instance?.RemotePrint(caller, line); }
            catch (Exception) { /* the admin left */ }
        };
    }

    // Everything after the command's name.
    private static string Rest(Terminal.ConsoleEventArgs args, string name)
    {
        string line = args.FullLine ?? "";
        return line.Length >= name.Length && line.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            ? line.Substring(name.Length).Trim()
            : string.Join(" ", (args.Args ?? new string[0]).Skip(1)).Trim();
    }

    /// <summary>One command line (the words after the name).</summary>
    internal static void RunLine(string rest, Action<string> output, string name = PrimaryName)
    {
        string trimmed = (rest ?? "").Trim();
        string[] words = trimmed.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
        string sub = words.Length > 0 ? words[0].ToLowerInvariant() : "";
        string tail = words.Length > 1 ? words[1].Trim() : "";
        switch (sub)
        {
            case "help":
                Help(output, name);
                break;
            case "status":
                foreach (string line in WorldExport.StatusLines()) output(line);
                break;
            case "cancel":
                Cancel(output);
                break;
            case "server":
                SendToServer(tail, output, name);
                break;
            default:
                Start(trimmed, output, name);
                break;
        }
    }

    public static void Help(Action<string> output, string name = PrimaryName)
    {
        output(Usage(name));
        output("Writes a BetterWorlds project folder from the loaded world as the game draws it: heightmap.png (+ heightmap-fine.png), biomemap.png (+ biomemap_names.json),");
        output("forestmap.png, heatmap.png, coldmap.png, lavamap.png, mossmap.png, paintmap.png, altbiomemap.png, locationmap.png, heightmap.cfg, world.json, README.txt, manifest.json.");
        output($"size: {WorldExportOptions.MinSize} to {WorldExportSettings.SizeLimit} pixels a side; amount: the Heightmap Amount the heights are encoded for (above 0, at most {WorldExportOptions.MaxHeightmapAmount:0}).");
        output("fine: heightmap-fine.png, 4 bits (a sixteenth of a grey step) or 8 bits more of height; auto makes it with 4 bits where a step is above 1.5 cm (an amount above about 5).");
        output("edge: auto = as the world; on = Better Continents' rim drop past World Size; off = no world edge at all. forest: additive (paintable) or exact.");
        output($"Into {WorldExport.ExportsRoot}/<world>/export-<time>/. Import it with the Studio (F7) > Utilities & Layers > Scan for projects > Import.");
        output($"Defaults, from [Export] in the BetterWorlds config: {WorldExportSettings.Defaults()}");
        output($"'{name} server <options>' exports on the dedicated server (admins only); '{name} server status' and '{name} server cancel' go the same way.");
    }

    private static void Start(string text, Action<string> output, string name)
    {
        if (!WorldExportOptionsParser.TryParse(text, WorldExportSettings.Defaults(), out WorldExportOptions options, out string error))
        {
            output($"{name}: {error}");
            output(Usage(name));
            return;
        }
        if (!WorldExport.CanExport(out string reason))
        {
            output($"World export cannot start: {reason}.");
            return;
        }
        if (WorldExport.Start(options))
        {
            // An export a server runs for an admin tells them when it ends.
            WorldExport.Echo = RemoteEcho();
            output($"World export running into {WorldExport.RunningDir}; '{name} status' shows progress, '{name} cancel' stops it.");
        }
        else output($"World export cannot start: {WorldExport.LastError}");
    }

    private static void Cancel(Action<string> output)
    {
        if (!WorldExport.IsRunning)
        {
            output("No world export is running.");
            return;
        }
        WorldExport.Cancel();
        output("World export: cancelling; its partial files will be deleted.");
    }

    // The dedicated server exports its own world (every location, its own files): ZNet.RemoteCommand has the server check adminlist.txt and run the command on its console.
    private static void SendToServer(string options, Action<string> output, string name)
    {
        ZNet? net = ZNet.instance;
        if (net == null)
        {
            output($"{name} server: not connected to a server.");
            return;
        }
        string word = options.Trim().ToLowerInvariant();
        bool control = word == "status" || word == "cancel";
        if (net.IsServer())
        {
            // This machine runs the world.
            if (word == "status") foreach (string line in WorldExport.StatusLines()) output(line);
            else if (word == "cancel") Cancel(output);
            else Start(options, output, name);
            return;
        }
        if (!control && !WorldExportOptionsParser.TryParse(options, new WorldExportOptions(), out _, out string error))
        {
            output($"{name}: {error}");
            return;
        }
        net.RemoteCommand((PrimaryName + " " + options).Trim());
        output(control
            ? $"Sent '{word}' to the server (admins only); its answer comes back here and goes to its log."
            : "Asked the server to export its world (admins only). It writes under its own BepInEx/config/BetterWorlds/projects; its answer and the export's end come back here and go to its log.");
    }
}

/// <summary>Remembers who sent a remote console command while the server runs it, so <c>bw_export</c> answers the admin too.</summary>
[HarmonyPatch(typeof(ZNet), "InternalCommand")]
internal static class WorldExportRemoteCallerPatch
{
    private static void Prefix(ZRpc rpc) => WorldExportCommands.RemoteCaller = rpc;
    private static void Finalizer() => WorldExportCommands.RemoteCaller = null;
}

/// <summary>The game builds its command table when the terminal first opens: register bw_export again then.</summary>
[HarmonyPatch(typeof(Terminal), "InitTerminal")]
internal static class WorldExportTerminalPatch
{
    private static void Postfix()
    {
        try { WorldExportCommands.Register(); }
        catch (Exception) { /* the command is missing, nothing else */ }
    }
}
