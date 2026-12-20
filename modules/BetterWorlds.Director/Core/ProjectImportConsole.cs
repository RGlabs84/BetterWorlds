// Derived from Better Continents 10 (LGPL-2.1): bc_import (DebugUtils.Export.cs, WorldImport.cs): list the world exports, import one by number, name or path.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Bootstrap;
using BetterWorlds.API;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// <c>bw_import</c> (matrix 6.6; Better Continents' <c>bc_import</c>, also registered under that name when Better Continents is not installed and no other mod holds it): imports a Better Continents world export,
/// a Better Continents project or a BetterWorlds project folder into the global templates, as the Utilities tab's import does (<see cref="ProjectImporter.ImportProject"/>), for a dedicated server too, which has no
/// Utilities tab. A new world made afterwards adopts the templates.
/// <list type="bullet">
/// <item><c>list</c>: the folders it can see (Better Continents' exports in the save folder, BepInEx/config/BetterContinents, the upgrade's own exports, BetterWorlds' projects folder), newest first, numbered;
/// then Better Continents' four presets (Continents, Pangaea, Swirls, Vanillaish) as the package ships them, <c>Studio/presets/&lt;Name&gt;</c> beside the plugin (<c>presets</c> lists only those).</item>
/// <item><c>&lt;number&gt;</c> (of the last list), <c>newest</c>, a folder's path, or the end of one ("MyWorld/export-20261020-1200"): imports it.</item>
/// <item><c>status</c>: the last import's report.</item>
/// </list>
/// It runs where the templates are: the main menu, single player, the host. Typed on a client of a server (a dedicated one included), it is sent to the server (<see cref="ConsoleRoute.SendToServer"/>),
/// which runs it for an admin (the game's admin list; anyone else gets "You are not admin"), the answer coming back to that admin's console.
/// </summary>
public static class ProjectImportConsole
{
    public const string PrimaryName = "bw_import";
    public const string AliasName = "bc_import";

    private static readonly List<string> Options = new() { "list", "presets", "status", "newest", "help" };

    /// <summary>The folders of the last <c>list</c>, in its order (what a number picks).</summary>
    private static List<string> lastList = new();

    /// <summary>The admin a server runs a remote console command for (set by <see cref="ProjectImportRemoteCallerPatch"/> while ZNet.InternalCommand runs).</summary>
    internal static ZRpc? RemoteCaller;

    private static Terminal.ConsoleCommand? alias;

    /// <summary>Registers bw_import, and bc_import when Better Continents is not installed and nobody else holds the name. Safe to call again.</summary>
    public static void Register()
    {
        Add(PrimaryName);
        try
        {
            if (AliasAllowed(CommandHolder(AliasName), alias)) alias = Add(AliasName);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProjectImport] Could not register the {AliasName} alias: {ex.Message}");
        }
    }

    /// <summary>
    /// Whether the alias may be registered: Better Continents (which has its own bc_import) is not loaded, and the name is free or ours already. Pure but for the plugin list; <paramref name="holder"/> is the
    /// command that holds the name now (null: free).
    /// </summary>
    internal static bool AliasAllowed(object? holder, object? ours)
    {
        try
        {
            if (Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(LegacyContinents.BcPluginGuid)) return false;
        }
        catch (Exception)
        {
            // the chainloader's list is not there (the offline tests): no Better Continents
        }
        return holder == null || ReferenceEquals(holder, ours);
    }

    // The game's command table is protected: read through reflection, so a game build that renames it only costs the alias.
    private static object? CommandHolder(string name)
    {
        try
        {
            if (AccessTools.Field(typeof(Terminal), "commands")?.GetValue(null) is System.Collections.IDictionary table && table.Contains(name)) return table[name];
        }
        catch (Exception)
        {
            // unknown: treat as free
        }
        return null;
    }

    private static Terminal.ConsoleCommand? Add(string name)
    {
        try
        {
            return new Terminal.ConsoleCommand(name,
                "[list | presets | <number> | newest | <folder> | status | help] - Better Worlds: import a Better Continents world export, project or preset into the templates (" + name + " help)",
                args => RunLine(Rest(args, name), Output(args.Context), name),
                // Valid everywhere, the main menu included (onlyServer would make it invalid without a ZNet, 1.0.17-1.0.20); RunLine itself sends a client's line to its server
                // (the game's own remoteCommand forwards only a command that is NOT valid on the client, and the void-action constructor ignores onlyAdmin)
                isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: () => Options, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ProjectImport] Could not register the {name} console command: {ex.Message}");
            return null;
        }
    }

    // ---- the console that asked, the log, and the admin a server runs it for -------------------------------------------------------

    private static Action<string> Output(Terminal? console)
    {
        ZRpc? caller = RemoteCaller;
        return line =>
        {
            try { console?.AddString(line); }
            catch (Exception) { /* the console that asked is gone */ }
            BetterWorldsDirector.Log?.LogInfo("[ProjectImport] " + line);
            if (caller == null) return;
            try { ZNet.instance?.RemotePrint(caller, line); }
            catch (Exception) { /* the admin left */ }
        };
    }

    // Everything after the command's name, so a path with spaces needs no quotes.
    private static string Rest(Terminal.ConsoleEventArgs args, string name)
    {
        string line = args.FullLine ?? "";
        return line.Length >= name.Length && line.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            ? line.Substring(name.Length).Trim()
            : string.Join(" ", (args.Args ?? new string[0]).Skip(1)).Trim();
    }

    // ---- parsing (pure, for the offline tests) -----------------------------------------------------------------------------------------

    public enum Verb { Help, List, Status, Newest, Number, Folder, Presets }

    /// <summary>What a command line asks for: the verb and its argument (the number, or the folder text). An empty line is help.</summary>
    public static Verb Parse(string? text, out string argument, out int number)
    {
        argument = (text ?? "").Trim().Trim('"');
        number = 0;
        string word = argument.ToLowerInvariant();
        if (word.Length == 0 || word == "help" || word == "?") return Verb.Help;
        if (word == "list") return Verb.List;
        if (word == "presets" || word == "preset") return Verb.Presets;
        if (word == "status") return Verb.Status;
        if (word == "newest" || word == "latest") return Verb.Newest;
        if (int.TryParse(word, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number)) return Verb.Number;
        return Verb.Folder;
    }

    /// <summary>
    /// The folder a text names among <paramref name="known"/>: an existing path as it is, else the first known folder whose path ends with the text (any case, either slash), else null. Pure but for the
    /// file system check.
    /// </summary>
    public static string? Resolve(string text, IReadOnlyList<string> known)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            if (Directory.Exists(text) || (File.Exists(text) && text.EndsWith(".json", StringComparison.OrdinalIgnoreCase))) return Path.GetFullPath(text);
        }
        catch (Exception)
        {
            // not a path
        }
        string want = Norm(text).TrimEnd('/');
        foreach (string k in known)
        {
            string n = Norm(k).TrimEnd('/');
            if (n.Equals(want, StringComparison.OrdinalIgnoreCase) || n.EndsWith("/" + want, StringComparison.OrdinalIgnoreCase)) return k;
        }
        return null;
    }

    private static string Norm(string p) => p.Replace('\\', '/');

    /// <summary>True on a client of a server (a dedicated one, or another player's game): the templates are on the server, so the line is sent there. False at the main menu, in single player and on the host. Pure.</summary>
    public static bool SendsToServer(bool hasNet, bool isServer) => hasNet && !isServer;

    // ---- running ---------------------------------------------------------------------------------------------------------------------

    internal static void RunLine(string text, Action<string> output, string name)
    {
        Verb verb = Parse(text, out string argument, out int number);
        if (verb == Verb.Help)
        {
            Help(output, name);
            return;
        }
        ZNet? net = ZNet.instance;
        if (SendsToServer(net != null, net != null && net.IsServer()))
        {
            output(ConsoleRoute.SendToServer((PrimaryName + " " + text).Trim())
                ? $"Sent '{(PrimaryName + " " + text).Trim()}' to the server (admins only): it imports into the server's templates, and its answer comes back here."
                : $"{name}: not connected to a server.");
            return;
        }
        if (verb == Verb.Status)
        {
            output(ProjectImporter.HasActiveProject ? $"{name}: last import '{ProjectImporter.ActiveProjectName}' from {ProjectImporter.ActiveProjectPath}" : $"{name}: nothing imported in this session");
            if (ProjectImporter.LastReport.Length > 0) output(ProjectImporter.LastReport);
            return;
        }
        List<string> exports = Folders();
        List<string> presets = PresetFolders();
        // the numbers run on: the exports (newest first), then the presets (a "presets" source beside them)
        List<string> folders = exports.Concat(presets.Where(p => !exports.Any(e => SamePath(e, p)))).ToList();
        if (verb == Verb.List || verb == Verb.Presets)
        {
            bool onlyPresets = verb == Verb.Presets;
            lastList = onlyPresets ? presets : folders;
            if (!onlyPresets && exports.Count == 0)
                output($"{name}: no export or project folder found. Better Continents writes its exports to <save folder>/BetterContinents/<world>/; a folder elsewhere can be named by its path.");
            else if (!onlyPresets)
            {
                output($"{name}: {exports.Count} folder(s), newest first ({name} <number> imports one):");
                for (int i = 0; i < exports.Count; i++)
                    output($"  {i + 1}. {exports[i]} ({ProjectImporter.DetectProjectVersion(exports[i])}, {Age(exports[i])})");
            }
            if (presets.Count == 0)
            {
                if (onlyPresets) output($"{name}: no Better Continents preset found (the package ships them in Studio/presets beside the plugin: {PresetRootsText()}).");
                return;
            }
            output($"{name}: Better Continents presets (noise only; a new world takes the preset's noise at its own seed, as in Better Continents):");
            int first = onlyPresets ? 0 : folders.Count - presets.Count;
            for (int i = 0; i < presets.Count; i++)
                output($"  {first + i + 1}. {Path.GetFileName(presets[i].TrimEnd('/', '\\'))}  ({presets[i]})");
            return;
        }
        string? folder = verb switch
        {
            Verb.Newest => exports.FirstOrDefault(),
            Verb.Number => number >= 1 && number <= (lastList.Count > 0 ? lastList : folders).Count ? (lastList.Count > 0 ? lastList : folders)[number - 1] : null,
            _ => Resolve(argument, folders),
        };
        if (folder == null)
        {
            output(verb == Verb.Number ? $"{name}: there is no folder {number} ('{name} list' shows them)." :
                   verb == Verb.Newest ? $"{name}: no export or project folder found." : $"{name}: '{argument}' is not a folder, nor the end of one '{name} list' shows.");
            return;
        }
        output($"{name}: importing {folder} ...");
        bool ok = ProjectImporter.ImportProject(folder);
        output((ok ? "" : "Not imported: ") + ProjectImporter.LastReport);
        if (ok && IsPreset(folder)) output(PresetNote(name));
    }

    // ---- Better Continents' presets (WP-6): the package's Studio/presets/<Name>/ (noisestack.json + heightmap.cfg) --------------------------------------

    /// <summary>A preset folder: noisestack.json and heightmap.cfg (and no heightmap.png: the noise is the whole world).</summary>
    internal static bool IsPreset(string dir)
    {
        try { return File.Exists(Path.Combine(dir, "noisestack.json")) && File.Exists(Path.Combine(dir, "heightmap.cfg")) && !File.Exists(Path.Combine(dir, "heightmap.png")); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Where the package's presets are: <c>Studio/presets</c> beside the plugin's DLLs (a mod manager unpacks the package's <c>plugins/</c> and <c>Studio/</c> into one folder), or one folder up (the package as
    /// it is in the zip). Pure but for the plugin's location.
    /// </summary>
    internal static List<string> PresetRoots()
    {
        var roots = new List<string>();
        try
        {
            string? dll = Path.GetDirectoryName(typeof(ProjectImportConsole).Assembly.Location);
            if (!string.IsNullOrEmpty(dll))
            {
                roots.Add(Path.Combine(dll!, "Studio", "presets"));
                string? up = Path.GetDirectoryName(dll!.TrimEnd('/', '\\'));
                if (!string.IsNullOrEmpty(up)) roots.Add(Path.Combine(up!, "Studio", "presets"));
            }
        }
        catch (Exception) { /* no plugin location (the offline tests) */ }
        return roots;
    }

    private static string PresetRootsText() => string.Join(" or ", PresetRoots());

    /// <summary>The preset folders under <paramref name="roots"/> (default: <see cref="PresetRoots"/>), by name (Continents, Pangaea, Swirls, Vanillaish).</summary>
    internal static List<string> PresetFolders(IEnumerable<string>? roots = null)
    {
        var found = new List<string>();
        foreach (string root in roots ?? PresetRoots())
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string d in Directory.GetDirectories(root))
                    if (IsPreset(d) && !found.Any(f => SamePath(f, d))) found.Add(Path.GetFullPath(d));
            }
            catch (Exception) { /* unreadable */ }
        }
        return found.OrderBy(d => Path.GetFileName(d.TrimEnd('/', '\\')), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>What a preset import adds to the report: the noise needs a NEW world (the import put an earlier heightmap.png and biome map in the templates aside, ProjectImporter).</summary>
    private static string PresetNote(string name)
        => $"{name}: a Better Continents preset is noise only: a NEW world made now takes noisestack.json and heightmap.cfg, and gets its terrain from the noise at its own seed.";

    private static void Help(Action<string> output, string name)
    {
        output($"{name}: imports a Better Continents world export, a Better Continents project, one of its presets or a BetterWorlds project folder into the templates (BepInEx/config/BetterWorlds);");
        output("worlds created afterwards adopt them. A world that exists keeps its own maps.");
        output($"{name} list                 the folders it can see, newest first, then Better Continents' presets");
        output($"{name} presets              only the presets (Continents, Pangaea, Swirls, Vanillaish)");
        output($"{name} <number>             import that folder of the last list");
        output($"{name} newest               import the newest folder");
        output($"{name} <folder>             import a folder by its path, or the end of one the list shows");
        output($"{name} status               the last import's report");
        output("It runs at the main menu, in single player and on the host. On a client of a server (a dedicated one too) it is sent to the server, which runs it for an admin; the answer comes back here.");
    }

    private static string Age(string folder)
    {
        try
        {
            TimeSpan age = DateTime.Now - Stamp(folder);
            return age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : age.TotalDays < 2 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} days ago";
        }
        catch (Exception) { return "?"; }
    }

    private static DateTime Stamp(string folder)
    {
        try
        {
            string manifest = Path.Combine(folder, "manifest.json");
            return File.Exists(manifest) ? File.GetLastWriteTime(manifest) : Directory.GetLastWriteTime(folder);
        }
        catch (Exception) { return DateTime.MinValue; }
    }

    /// <summary>Every export or project folder this machine can see, newest first: the importer's usual places, the save folder's BetterContinents/ (a dedicated server's -savedir too) and the upgrade's exports.</summary>
    internal static List<string> Folders()
    {
        var all = new List<string>(ProjectImporter.DetectAvailableProjectFolders());
        var roots = new List<string>();
        try
        {
            string worlds = SaveSystem.GetWorldsSaveRootPath(FileHelpers.FileSource.Local);
            string? save = string.IsNullOrEmpty(worlds) ? null : Path.GetDirectoryName(worlds.TrimEnd('/', '\\'));
            if (save != null) roots.Add(Path.Combine(save, "BetterContinents"));
        }
        catch (Exception) { /* no save folder */ }
        roots.Add(Path.Combine(WorldConfigStore.GlobalDir, "legacy_bc_exports"));
        foreach (string root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string d in new[] { root }.Concat(Directory.GetDirectories(root, "*", SearchOption.AllDirectories)))
                    if (ProjectImporter.IsProjectFolder(d) && !all.Any(a => SamePath(a, d))) all.Add(d);
            }
            catch (Exception) { /* unreadable */ }
        }
        return all.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(Stamp).ToList();
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }
}

/// <summary>Registers bw_import when the Director starts (a module of its own, found by the registry like every other).</summary>
public sealed class ProjectImportConsoleModule : IBetterWorldsModule
{
    public string Id => "BetterImport";
    public string Name => "Project import console (bw_import)";
    public string Version => BetterWorldsDirector.Version;
    public bool IsEnabled { get; set; } = true;
    public int Priority => 200;

    public void OnDirectorAwake()
    {
        try { ProjectImportConsole.Register(); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ProjectImport] bw_import could not be registered: {ex.Message}"); }
    }

    public void OnWorldConfigLoaded(World world) { }
    public void OnWorldInit(WorldGenerator worldGen) { }
    public void OnWorldLoaded() { }
    public void OnWorldUnload() { }
    public void OnHeightmapRebuilt(Heightmap heightmap) { }
    public void OnZoneGenerated(ZoneSystem zoneSystem, Vector3 referencePosition) { }
    public void OnGUI() { }
}

/// <summary>Remembers who sent a remote console command while the server runs it (<see cref="ProjectImportConsole.RemoteCaller"/>), so bw_import answers the admin too.</summary>
[HarmonyPatch(typeof(ZNet), "InternalCommand")]
internal static class ProjectImportRemoteCallerPatch
{
    private static void Prefix(ZRpc rpc) => ProjectImportConsole.RemoteCaller = rpc;
    private static void Finalizer() => ProjectImportConsole.RemoteCaller = null;
}

/// <summary>Vanilla builds its command table when the terminal first opens: register bw_import again then.</summary>
[HarmonyPatch(typeof(Terminal), "InitTerminal")]
internal static class ProjectImportTerminalPatch
{
    private static void Postfix()
    {
        try { ProjectImportConsole.Register(); }
        catch (Exception ex) { BetterWorldsDirector.Log?.LogWarning($"[ProjectImport] bw_import could not be registered again: {ex.Message}"); }
    }
}
