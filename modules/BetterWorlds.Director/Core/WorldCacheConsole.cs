// Derived from Better Continents 10 (LGPL-2.1, by Wubarrk): bc_cache (DebugUtils.Export.cs WorldCacheCommands, WorldCacheShare.cs Export / ImportPath / ListEntries / SeedFromDisk).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BepInEx.Bootstrap;
using BetterWorlds.Director.Core.Export;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

/// <summary>
/// <c>bw_cache</c> (matrix 6.5; Better Continents' <c>bc_cache</c>, also registered under that name when Better Continents is not installed and no other mod holds it): the world cache file
/// (<see cref="WorldCacheFile"/>) that pre-seeds a player's download cache of a big world. Any player, never a cheat: it writes only to its own export folder and only ever adds to its own cache.
/// <list type="bullet">
/// <item><c>export</c>: the host, a single-player game or a dedicated server writes the loaded world's maps and blobs, exactly the ones it sends a joining player. A client writes its own copies of the world
/// it is in (they are the server's, byte for byte), so an admin of a dedicated server makes the file on their own machine.</item>
/// <item><c>export &lt;world&gt;</c>: a world of this machine that is not loaded (the main menu), from its profile folder.</item>
/// <item><c>import &lt;file or folder&gt;</c>: into this machine's cache; every blob's SHA-256 is checked. A .bwworld in BepInEx/config/BetterWorlds/seed/ or anywhere under BepInEx/plugins/ is imported
/// when the game starts (a modpack's package needs nobody to type anything).</item>
/// <item><c>list</c>: what the cache holds.</item>
/// </list>
/// </summary>
public static class WorldCacheConsole
{
    public const string PrimaryName = "bw_cache";
    public const string AliasName = "bc_cache";
    internal const string LogTag = "[WorldCache]";

    private static readonly List<string> Options = new() { "export", "import", "list", "server", "help" };
    private static Terminal.ConsoleCommand? alias;

    /// <summary>Registers bw_cache, and bc_cache when Better Continents is not installed and nobody else holds the name. Safe to call again.</summary>
    public static void Register()
    {
        Add(PrimaryName);
        try
        {
            if (AliasAllowed(CommandHolder(AliasName), alias)) alias = Add(AliasName);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"{LogTag} Could not register the {AliasName} alias: {ex.Message}");
        }
    }

    internal static bool AliasAllowed(object? holder, object? ours)
    {
        try
        {
            if (Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(LegacyContinents.BcPluginGuid)) return false;
        }
        catch (Exception)
        {
            // no chainloader (the offline tests): no Better Continents
        }
        return holder == null || ReferenceEquals(holder, ours);
    }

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
                "[export [world] | import <file or folder> | list | server export | help] - Better Worlds: a .bwworld file that pre-seeds a player's download cache of a big world (" + name + " help)",
                args => RunLine(ConsoleRoute.Rest(args, name), ConsoleRoute.Output(args.Context, LogTag), name),
                isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: () => Options, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"{LogTag} Could not register the {name} console command: {ex.Message}");
            return null;
        }
    }

    // ---- running ------------------------------------------------------------------------------------------------------------------

    internal static void RunLine(string rest, Action<string> say, string name)
    {
        rest = (rest ?? "").Trim();
        int space = rest.IndexOfAny(new[] { ' ', '\t' });
        string word = (space < 0 ? rest : rest.Substring(0, space)).ToLowerInvariant();
        string tail = space < 0 ? "" : rest.Substring(space + 1).Trim().Trim('"');
        switch (word)
        {
            case "":
            case "help":
            case "?":
                Help(say, name);
                break;
            case "export":
                Export(tail, say, name);
                break;
            case "import":
                Import(tail, say, name);
                break;
            case "list":
                List(say, name);
                break;
            case "server":
                if (tail.Length == 0 || tail.StartsWith("server", StringComparison.OrdinalIgnoreCase))
                {
                    say($"{name} server <export | list | import <path on the server>>: runs it on the dedicated server (admins only); the answer comes back here.");
                    return;
                }
                if (!ConsoleRoute.SendToServer(PrimaryName + " " + tail))
                {
                    if (ZNet.instance == null) say($"{name} server: not connected to a server.");
                    else RunLine(tail, say, name);            // this machine is the server
                    return;
                }
                say($"Sent '{PrimaryName} {tail}' to the server (admins only); its answer comes back here.");
                break;
            default:
                say($"{name}: unknown option '{word}'. {name} [export [world] | import <file or folder> | list | server export | help]");
                break;
        }
    }

    private static void Help(Action<string> say, string name)
    {
        say($"{name} [export [world] | import <file or folder> | list | server export | help]");
        say($"  {name} export          the loaded world's maps in one .bwworld file (+ a .txt for whoever gets it). The host, single player or a server writes");
        say("                         what it sends a joining player; a client writes its own copies of the world it is in (the same bytes).");
        say($"  {name} export <world>  a world of this machine that is not loaded, from its profile folder (in the main menu).");
        say($"  {name} import <path>   one .bwworld, or every one under a folder, into your download cache. Every map's SHA-256 is checked; what is there already is kept.");
        say($"  {name} list            what your download cache holds.");
        say($"  {name} server export   a dedicated server's admin: the server writes the file on its own disk (its answer comes back here).");
        say($"A .bwworld in {SeedFolder} or anywhere under BepInEx/plugins is imported when the game starts: a modpack can ship one and players download nothing when they join.");
        say($"The files are written to {ExportFolder}.");
    }

    // ---- folders ------------------------------------------------------------------------------------------------------------------

    /// <summary>BepInEx/config/BetterWorlds/seed: a folder just for these files, so a package can ship nothing else.</summary>
    internal static string SeedFolder => Path.Combine(WorldConfigStore.GlobalDir, "seed");

    /// <summary>Where <c>bw_cache export</c> writes: the save folder's BetterWorlds/cache-files (beside the cache), else the BetterWorlds config folder's.</summary>
    internal static string ExportFolder
    {
        get
        {
            try
            {
                return Path.Combine(Utils.GetSaveDataPath(FileHelpers.FileSource.Local), "BetterWorlds", "cache-files");
            }
            catch (Exception)
            {
                return Path.Combine(WorldConfigStore.GlobalDir, "cache-files");
            }
        }
    }

    // ---- export -------------------------------------------------------------------------------------------------------------------

    private static void Export(string worldArg, Action<string> say, string name)
    {
        List<WorldCacheFile.Blob>? blobs;
        string world, seed;
        var notes = new List<string>();
        string? error;
        bool inWorld = WorldConfigStore.InWorld && ZNet.instance != null;
        string loadedName = WorldGenerator.instance?.m_world?.m_name ?? ZNet.World?.m_name ?? "";
        if (worldArg.Length == 0 || (inWorld && string.Equals(worldArg, loadedName, StringComparison.OrdinalIgnoreCase)))
        {
            if (!inWorld)
            {
                say($"{name} export: no world is loaded. In the main menu, name one: {name} export <world name>.");
                return;
            }
            if (WorldConfigStore.IsLegacyWorld)
            {
                say($"{name} export: this world runs on Better Continents, which sends its own settings package: Better Continents' bc_cache makes its file.");
                return;
            }
            world = loadedName;
            seed = WorldGenerator.instance?.m_world?.m_seedName ?? ZNet.World?.m_seedName ?? "";
            blobs = WorldConfigStore.IsRemoteClient ? ClientBlobs(notes, out error) : HostBlobs(out error);
        }
        else if (inWorld)
        {
            say($"{name} export: '{worldArg}' is not the world that is loaded ('{loadedName}'). Export another world from the main menu.");
            return;
        }
        else
        {
            world = worldArg;
            seed = "";
            blobs = FolderBlobs(worldArg, notes, out error);
        }
        if (blobs == null)
        {
            say($"{name} export: {error}.");
            return;
        }
        if (blobs.Count == 0)
        {
            say($"{name} export: world '{world}' has no maps or blobs that a joining player downloads (its files are all small enough to travel with the join), so there is nothing to pre-seed.");
            return;
        }
        string folder = ExportFolder, version = BetterWorldsDirector.Version;
        DateTime now = DateTime.Now;
        RunInBackground(() =>
        {
            var lines = new List<string>();
            try
            {
                WorldCacheFile.ExportResult r = WorldCacheFile.Write(folder, world, seed, version, blobs, now);
                lines.Add($"{name} export: wrote {r.FilePath} ({r.BlobCount} map(s) and blob(s), {Xfer.Mb(r.Size)} MB, id {r.Id}).");
                lines.Add($"What to tell whoever gets it is in {r.SidecarPath}.");
                foreach (string n in notes) lines.Add("  " + n);
            }
            catch (Exception ex)
            {
                lines.Add($"{name} export: could not write the file: {ex.Message}.");
            }
            return lines;
        }, $"{name} export: writing {blobs.Count} map(s) and blob(s) of '{world}' in the background; the answer follows.", say, name);
    }

    private static string KindOf(string fileName) => fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "map" : "file";

    /// <summary>The blob of one file, hashed now (the hash is cached by size and time, and the synced maps were hashed when the world loaded). Null when it is empty, too large or unreadable.</summary>
    private static WorldCacheFile.Blob? FileBlob(string name, string path, string kind)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > Xfer.MaxBlobBytes) return null;
            string? sha = FileHash.Sha256Hex(path);
            return sha == null ? null : new WorldCacheFile.Blob { Name = name, Kind = kind, Sha256 = sha, Length = fi.Length, Path = path };
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The names whose bytes go to a client as blobs (not inline in the profile), as the server's profile builds them: synced, not a JSON/text file, not a world blob.</summary>
    private static IEnumerable<string> BlobFileNames() =>
        WorldConfigStore.SyncedFiles.Keys.Where(n => !WorldConfigStore.IsInlineSyncExtension(n) && !WorldConfigStore.IsWorldBlob(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

    /// <summary>The host, single player, a dedicated server: what it announces to a joining player (the synced files and the modules' world blobs).</summary>
    private static List<WorldCacheFile.Blob>? HostBlobs(out string? error)
    {
        error = null;
        var list = new List<WorldCacheFile.Blob>();
        foreach (string n in BlobFileNames())
        {
            string? path = WorldConfigStore.ResolveReadFullPath(n);
            if (path == null) continue;
            WorldCacheFile.Blob? b = FileBlob(n, path, KindOf(n));
            if (b != null) list.Add(b);
        }
        foreach (BlobEntry e in WorldConfigStore.ResolveWorldBlobs())
            list.Add(new WorldCacheFile.Blob { Name = e.Name, Kind = e.Kind, Sha256 = e.Sha, Length = e.Length, Path = e.Bytes == null ? e.Path : null, Bytes = e.Bytes });
        return list;
    }

    /// <summary>A client: the server's blobs it installed for this world (from its cache or downloaded; a local file with the same hash counts too).</summary>
    private static List<WorldCacheFile.Blob>? ClientBlobs(List<string> notes, out string? error)
    {
        error = null;
        if (!WorldConfigStore.ServerProfileReceived)
        {
            error = "this server sent no BetterWorlds profile, so it sends no maps either";
            return null;
        }
        List<(string Sha, string Name, string Kind, long Length)> inUse = ProfileSync.ClientCache.InUseEntries();
        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in inUse) if (e.Kind.Length > 0) kinds[e.Sha] = e.Kind;
        var names = new SortedSet<string>(BlobFileNames(), StringComparer.OrdinalIgnoreCase);
        foreach (var e in inUse) if (e.Name.Length > 0) names.Add(e.Name);
        var list = new List<WorldCacheFile.Blob>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string n in names)
        {
            string? path = WorldConfigStore.ServerBinaryPath(n);
            if (path == null || !seen.Add(n)) continue;
            WorldCacheFile.Blob? b = FileBlob(n, path, KindOf(n));
            if (b == null) continue;
            if (kinds.TryGetValue(b.Sha256, out string? kind)) b.Kind = kind;
            list.Add(b);
        }
        if (list.Count == 0)
        {
            error = "none of the server's maps is installed on this machine yet (still downloading, or the world sends none)";
            return null;
        }
        notes.Add("These are your own copies of the server's files (the same bytes, checked by SHA-256 when they arrived).");
        return list;
    }

    /// <summary>A world of this machine that is not loaded: its profile folder (worlds/&lt;name&gt;_&lt;uid&gt;); the most recently used one when several worlds have the name.</summary>
    private static List<WorldCacheFile.Blob>? FolderBlobs(string worldName, List<string> notes, out string? error)
    {
        error = null;
        string root = Path.Combine(WorldConfigStore.GlobalDir, "worlds");
        List<string> dirs = WorldFolders(root, worldName);
        if (dirs.Count == 0)
        {
            error = $"no BetterWorlds world named '{worldName}' on this machine (its profile folder would be in {root})";
            return null;
        }
        if (dirs.Count > 1) notes.Add($"{dirs.Count} worlds are named '{worldName}'; this is {Path.GetFileName(dirs[0])}, the most recently used ({string.Join(", ", dirs.Skip(1).Select(Path.GetFileName))} not).");
        var list = new List<WorldCacheFile.Blob>();
        foreach (string n in BlobFileNames())
        {
            string path = Path.Combine(dirs[0], n);
            if (!File.Exists(path)) continue;
            WorldCacheFile.Blob? b = FileBlob(n, path, KindOf(n));
            if (b != null) list.Add(b);
        }
        notes.Add("Made from the world's profile folder: a blob that a module makes while the world runs (a baked town layer) is only in a file exported inside the world.");
        return list;
    }

    /// <summary>The profile folders of a world name under <paramref name="root"/>: "&lt;SafeName&gt;_&lt;uid&gt;" (or a folder named exactly so), newest marker first.</summary>
    internal static List<string> WorldFolders(string root, string worldName)
    {
        var found = new List<(string Dir, DateTime Time)>();
        try
        {
            if (!Directory.Exists(root)) return new List<string>();
            string safe = WorldConfigStore.SafeName(worldName);
            var pattern = new Regex("^" + Regex.Escape(safe) + "_-?[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (string d in Directory.GetDirectories(root))
            {
                string n = Path.GetFileName(d);
                if (!pattern.IsMatch(n) && !string.Equals(n, worldName, StringComparison.OrdinalIgnoreCase)) continue;
                string marker = Path.Combine(d, WorldConfigStore.MarkerFileName);
                found.Add((d, File.Exists(marker) ? File.GetLastWriteTimeUtc(marker) : Directory.GetLastWriteTimeUtc(d)));
            }
        }
        catch (Exception)
        {
            // unreadable: nothing found
        }
        return found.OrderByDescending(f => f.Time).Select(f => f.Dir).ToList();
    }

    // ---- import and list ----------------------------------------------------------------------------------------------------------

    private static void Import(string text, Action<string> say, string name)
    {
        if (text.Length == 0)
        {
            say($"{name} import: needs a file or folder, e.g. '{name} import MyWorld-<id>{WorldCacheFile.Extension}'.");
            return;
        }
        MapCache cache = ProfileSync.ClientCache;           // made here, on the main thread (as in SeedFromDisk); the cache locks itself, the import runs on a worker
        RunInBackground(() =>
        {
            var lines = new List<string>();
            List<WorldCacheFile.ImportOutcome> outcomes = WorldCacheFile.ImportPath(text, cache, out string? error);
            if (error != null)
            {
                lines.Add($"{name} import: {error}.");
                return lines;
            }
            if (outcomes.Count == 0)
            {
                lines.Add($"{name} import: no {WorldCacheFile.Extension} file found at {text}.");
                return lines;
            }
            foreach (WorldCacheFile.ImportOutcome o in outcomes) lines.Add("  " + o.Describe());
            lines.Add($"{name} import: {outcomes.Count(o => o.Error == null && o.Imported > 0)} file(s) imported, {outcomes.Count(o => o.Error == null && o.Imported == 0 && o.Refused.Count == 0)} already in the cache, "
                + $"{outcomes.Count(o => o.Error != null || o.Refused.Count > 0)} refused or damaged. The cache holds {Xfer.Mb(cache.TotalBytes())} of its {Xfer.Mb(cache.CapBytes)} MB.");
            return lines;
        }, $"{name} import: reading {text} in the background; the answer follows.", say, name);
    }

    // ---- the worker ---------------------------------------------------------------------------------------------------------------

    private static bool busy;

    /// <summary>
    /// Runs an export's write or an import on a worker thread, so a big file never stalls a dedicated server's frames, and says its lines on the main thread when it ends (the console and the remote
    /// admin's answer are main-thread calls). One at a time. Where there is no coroutine host (the offline tests) it runs here and now.
    /// </summary>
    private static void RunInBackground(Func<List<string>> work, string started, Action<string> say, string name)
    {
        if (busy)
        {
            say($"{name}: an export or import is still running; try again when it has answered.");
            return;
        }
        Func<IEnumerator, bool>? starter = WorldExport.Starter;
        if (starter == null)
        {
            foreach (string line in work()) say(line);
            return;
        }
        busy = true;
        Task<List<string>> task = Task.Run(work);
        say(started);
        if (!starter(SayWhenDone(task, say, name)))
        {
            busy = false;
            task.Wait();
            Report(task, say, name);
        }
    }

    private static IEnumerator SayWhenDone(Task<List<string>> task, Action<string> say, string name)
    {
        while (!task.IsCompleted) yield return null;
        busy = false;
        Report(task, say, name);
    }

    private static void Report(Task<List<string>> task, Action<string> say, string name)
    {
        if (task.IsFaulted || task.IsCanceled)
        {
            say($"{name}: failed: {task.Exception?.GetBaseException().Message ?? "cancelled"}.");
            return;
        }
        foreach (string line in task.Result) say(line);
    }

    private static void List(Action<string> say, string name)
    {
        MapCache cache = ProfileSync.ClientCache;
        var entries = cache.List();
        if (entries.Count == 0)
        {
            say($"{name} list: the download cache ({cache.Directory}) is empty.");
            return;
        }
        say($"Download cache {cache.Directory}: {entries.Count} blob(s), {Xfer.Mb(cache.TotalBytes())} of {Xfer.Mb(cache.CapBytes)} MB ([Multiplayer] MapCacheMaxMB), most recently used first:");
        foreach (var e in entries.Take(60))
            say($"  {e.Sha.Substring(0, 12)}  {(e.Name.Length > 0 ? e.Name : "?"),-28} {Xfer.Mb(e.Length),8} MB  {e.LastUsedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}");
        if (entries.Count > 60) say($"  ... {entries.Count - 60} more");
    }

    // ---- the seed scan --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Once, in the background, when the Director starts: every .bwworld in the seed folder and under BepInEx/plugins goes into the download cache (a file whose blobs are all there costs its header
    /// only). One log line when there was anything to look at.
    /// </summary>
    internal static void SeedFromDisk()
    {
        var roots = new List<string>();
        try { roots.Add(SeedFolder); } catch (Exception) { /* no config folder */ }
        try { if (!string.IsNullOrEmpty(BepInEx.Paths.PluginPath)) roots.Add(BepInEx.Paths.PluginPath); } catch (Exception) { /* no BepInEx paths */ }
        MapCache cache = ProfileSync.ClientCache;           // made here, on the main thread: the one instance the hello reads (its lazy field is not made for two threads)
        Task.Run(() =>
        {
            try
            {
                int imported = 0, present = 0;
                foreach (string root in roots)
                {
                    var (i, p) = WorldCacheFile.SeedRoot(root, cache, line => BetterWorldsDirector.Log?.LogWarning($"{LogTag} {line}"));
                    imported += i;
                    present += p;
                }
                if (imported + present > 0)
                    BetterWorldsDirector.Log?.LogInfo($"{LogTag} World cache seeded from {string.Join(" and ", roots)}: {imported} file(s) imported, {present} already in the cache.");
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"{LogTag} The world cache seed scan failed: {ex.Message}");
            }
        });
    }
}
