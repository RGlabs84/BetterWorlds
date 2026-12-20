using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BetterWorlds.Director.Core.Maps;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Per-world configuration store.
///
/// Layout (all under <see cref="GlobalDir"/> = BepInEx/config/BetterWorlds):
///   *.json / *.png / *.cfg                    authoring templates (web studio exports land here)
///   worlds/&lt;safeName&gt;_&lt;uid&gt;/            the profile of one real world (frozen snapshot, plus per-world state)
///   worlds/&lt;key&gt;/bw_world.json              marker (origin, isolated flag)
///
/// Read precedence (<see cref="ReadText"/>, <see cref="ReadBytes"/>, <see cref="Exists"/>):
///   1. remote client, synced inline file: ONLY the server's copy (absent = identity). Never local files.
///   2. active world dir
///   3. global dir -- EXCEPT for worldgen files of a profiled (host / single player) world, and for worlds that were
///      reset to vanilla ("isolated"). Those never fall through to the global templates, so a world's terrain can't
///      change just because somebody edited a template.
/// </summary>
public static class WorldConfigStore
{
    public const string MarkerFileName = "bw_world.json";
    private const string WorldsFolder = "worlds";

    /// <summary>The world's size (radius, edge, layout; CONTRACT A3.1). A canonical template that only NEW worlds adopt, and then frozen for the world's whole life.</summary>
    public const string WorldSizeFileName = "world.json";

    /// <summary>What a refused write of <see cref="WorldSizeFileName"/> says (the launcher, the Studio and the Live Bridge show it as is).</summary>
    public const string WorldSizeFrozenMessage = "a world's size is fixed when it is created; world.json only goes into the templates";

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>Canonical template files adopted into a world (contract section 3). world_layers.json is deliberately absent: layers are per-world state.</summary>
    private static readonly string[] CanonicalTemplates =
    [
        "world.json", "lands.json", "heightmap.png", "heightmap.cfg", "biomemap.png", "altbiomemap.png", "altbiomemap.txt", "altbiomes.json",
        "mountains.json", "lakes.json", "rivers.json", "oceans.json",
        "weather.json", "routes.json", "roads.json", ClearMaskFile.FileName, "towns.json", "better_locations_config.json", "vegetation.json", "better_spawns_config.json"
    ];

    /// <summary>
    /// Worldgen templates that only a NEW world adopts (like world.json), but - unlike it - that stay writable in design mode: roads and rivers carve and paint the ground, so putting
    /// them into a world someone has been playing in would move terrain under their builds. The clear mask (clearmask.clear, a binary served as a "file" blob) keeps trees and rocks off
    /// its marked squares, so a world that is already explored would lose its trees under it in the same way. A world that existed gets them only through a design-mode edit (or the launcher).
    /// "Adopt global templates" skips them for the same reason; "Reset world to vanilla" moves them aside with the rest.
    /// </summary>
    internal static readonly string[] NewWorldsOnlyTemplates = ["roads.json", "rivers.json", ClearMaskFile.FileName];

    /// <summary>The alt-biome files (ALTBIOMES-DESIGN 2.4): worldgen files like biomemap.png, adopted with the other templates (unlike world.json, they may also be sent to a world that exists).</summary>
    internal static readonly string[] AltBiomeFiles = ["altbiomemap.png", "altbiomemap.txt", "altbiomes.json"];

    /// <summary>Worldgen inputs used until a module registers its own flag via <see cref="RegisterSyncedFile"/>.</summary>
    private static readonly HashSet<string> DefaultWorldgenFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "world.json", "lands.json", "heightmap.png", "heightmap.cfg", "biomemap.png", "biomemap_names.json", "maps_worldgen.json", "altbiomemap.png", "altbiomemap.txt", "altbiomes.json", "mountains.json", "oceans_worldgen.json",
        "rivers.json", "roads.json", ClearMaskFile.FileName
    };

    /// <summary>
    /// Files the server provides to clients (name -> affects worldgen). world.json (the world's size) is the Director's own and is there from the start, before any module registers its files:
    /// it travels in the join profile like any worldgen input, so a client builds the world the host built (CONTRACT A3.1).
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> Synced = new(StringComparer.OrdinalIgnoreCase)
    {
        [WorldSizeFileName] = true,
        // The BiomeUpgrade state of the world (an added biome such as The Wastes, and where it applies): written only by the BiomeUpgrade host adapter, carried to clients in the join profile like a worldgen
        // input, so every peer generates the same ground. Absent from most worlds (then nothing is sent). Never adopted, reset or shared: see TemplateNames and IsPerWorldOnly.
        [BiomeHost.BuStateFile.FileName] = true
    };

    /// <summary>
    /// Server-only files (<see cref="RegisterServerOnlyFile"/>): name -> affects worldgen. The map registry's server-only rows (the location map) are there from the start, so a game without the
    /// module that reads them still never offers them to a client or reads them on one.
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> ServerOnly = SeedServerOnly();

    private static ConcurrentDictionary<string, bool> SeedServerOnly()
    {
        var d = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (MapFileInfo f in MapFiles.All) if (f.Sync == MapFileSync.ServerOnly) d[f.Name] = f.Worldgen;
        return d;
    }
    /// <summary>The server's synced-file flags for the current connection (remote client only). Never merged into <see cref="Synced"/>, which is this machine's own registrations.</summary>
    private static volatile ConcurrentDictionary<string, bool> serverSynced = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ServerLock = new();
    private static Dictionary<string, byte[]> serverFiles = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> serverAbsent = new(StringComparer.OrdinalIgnoreCase);   // synced files the server does not have (so a local copy must not be used)
    private static Dictionary<string, string> serverBinaries = new(StringComparer.OrdinalIgnoreCase);   // blob name -> the file holding the server's copy on this client (cache or own file)
    private static HashSet<string> serverBlobNames = new(StringComparer.OrdinalIgnoreCase);             // names the server's profile announced as blobs (never read as inline JSON)
    private static volatile bool serverProfileReceived;
    private static readonly ConcurrentDictionary<string, byte> WarnedOnce = new(StringComparer.OrdinalIgnoreCase);

    private static string? globalDir;
    private static string? activeWorldDir;
    private static string? activeWorldKey;
    private static volatile bool inWorld;
    private static volatile bool isNewWorld;
    private static volatile bool isRemoteClient;
    private static volatile bool allowLiveWorldgenEdits;
    private static volatile bool isolated;
    private static volatile bool profiled;
    private static volatile bool isLegacyWorld;        // a Better Continents v11 / v12 world (BC10 shapes its terrain): BetterWorlds stays out of it
    private static volatile bool designModeState;      // the world's design-mode flag (marker on the host, the server's value on a client)
    private static int serverDesignState = -1;         // what the server told us (remote clients): -1 unknown, 0 off, 1 on

    private static ConfigEntry<bool>? adoptIntoNew;
    private static ConfigEntry<bool>? adoptIntoLegacy;

    // ------------------------------------------------------------------ public state

    /// <summary>BepInEx/config/BetterWorlds: authoring templates (studio exports land here).</summary>
    public static string GlobalDir => globalDir ??= EnsureGlobalDir();

    /// <summary>BepInEx/config/BetterWorlds/worlds/&lt;safeName&gt;_&lt;uid&gt;/. Null at the menu / menu world. Set (but possibly not yet created on disk) from <c>OnWorldConfigLoaded</c> on.</summary>
    public static string? ActiveWorldDir => Volatile.Read(ref activeWorldDir);

    public static string? ActiveWorldKey => Volatile.Read(ref activeWorldKey);

    /// <summary>A real (non-menu) world is initialised and not yet unloaded. Becomes true only AFTER <c>OnWorldConfigLoaded</c> has been dispatched.</summary>
    public static bool InWorld => inWorld;

    /// <summary>The world had no save DB and no BW world profile when it was initialised.</summary>
    public static bool IsNewWorld => isNewWorld;

    /// <summary>Connected as a client to somebody else's server (not host, not single player, not dedicated server).</summary>
    public static bool IsRemoteClient => isRemoteClient;

    /// <summary>Worldgen inputs are frozen while <see cref="InWorld"/> unless this is set. Reset to false on every world init and unload. Cannot be set on remote clients.</summary>
    public static bool AllowLiveWorldgenEdits
    {
        get => allowLiveWorldgenEdits;
        set
        {
            if (value && isRemoteClient)
            {
                Warn("allow-live-remote", "Live worldgen edits are not possible on a remote client; the server's profile is authoritative.");
                return;
            }
            if (value && !StudioAuthority.RequireEdit("Unlock live worldgen edits")) return;
            if (allowLiveWorldgenEdits != value)
            {
                allowLiveWorldgenEdits = value;
                Log?.LogWarning(value
                    ? "[WorldConfigStore] LIVE WORLDGEN EDITS UNLOCKED for this session: terrain edits will not move already-placed trees, rocks, buildings or locations."
                    : "[WorldConfigStore] Worldgen inputs frozen again.");
            }
        }
    }

    /// <summary>
    /// Worldgen inputs are frozen for this machine. Not frozen while the world's design mode is on and this machine may edit (host / single player /
    /// dedicated server / admin): then worldgen files may be written and republished live (see <see cref="DesignMode"/>).
    /// </summary>
    public static bool WorldgenLocked => inWorld && !allowLiveWorldgenEdits && !DesignMode.EditorActive;

    /// <summary>The world is a Better Continents v11 / v12 world that runs on the BC10 plugin: BetterWorlds worldgen, design mode and its profile are off for it.</summary>
    public static bool IsLegacyWorld => isLegacyWorld;

    /// <summary>The world's design-mode flag, whoever asks (see <see cref="DesignMode.Active"/> for the full condition).</summary>
    internal static bool DesignModeFlag => designModeState;

    private static BepInEx.Logging.ManualLogSource? Log => BetterWorldsDirector.Log;

    // ------------------------------------------------------------------ initialisation

    internal static void Initialize(ConfigFile? config)
    {
        _ = GlobalDir;
        if (config == null) return;
        try
        {
            adoptIntoNew = config.Bind("Worlds", "AdoptTemplatesIntoNewWorlds", true,
                "When a brand-new world is created, snapshot the current templates in BepInEx/config/BetterWorlds into the world's own profile folder. " +
                "Set to false to always start new worlds as vanilla (identity).");
            adoptIntoLegacy = config.Bind("Worlds", "AdoptTemplatesIntoLegacyWorlds", true,
                "When a world made before per-world profiles existed (BetterWorlds 1.1.0 or earlier: it has a save but no profile folder) is first loaded, snapshot the current templates into it once. " +
                "This matches 1.1.0 behaviour so existing worlds keep their look. Set to false to treat such worlds as vanilla.");
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not bind config entries: {ex.Message}");
        }
    }

    private static string EnsureGlobalDir()
    {
        string dir = Path.Combine(Paths.ConfigPath, "BetterWorlds");
        try { Directory.CreateDirectory(dir); } catch { /* reported on first write */ }
        return dir;
    }

    // ------------------------------------------------------------------ reads

    /// <summary>Largest file <see cref="ReadBytes"/> loads into memory (rasters are the only legitimately big inputs; syncing hashes them by streaming instead).</summary>
    public const long MaxReadBytes = 256L * 1024 * 1024;

    /// <summary>Largest file <see cref="ReadText"/> loads: configs are JSON / cfg, a bigger one is a mistake (or an attack), not a config.</summary>
    public const long MaxReadTextBytes = 32L * 1024 * 1024;

    public static string? ReadText(string fileName)
    {
        byte[]? bytes = ReadBytesCapped(fileName, MaxReadTextBytes);
        if (bytes == null) return null;
        // strip UTF-8 BOM if present
        int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Utf8NoBom.GetString(bytes, skip, bytes.Length - skip);
    }

    public static byte[]? ReadBytes(string fileName) => ReadBytesCapped(fileName, MaxReadBytes);

    private static byte[]? ReadBytesCapped(string fileName, long maxBytes)
    {
        if (!TryNormalize(fileName, out string name)) return null;
        if (isRemoteClient && ServerOnly.ContainsKey(name)) return null;       // the server's business: a client never reads it (nor a stray local copy of it)

        if (isRemoteClient && IsInlineSynced(name))
        {
            byte[]? served;
            lock (ServerLock)
            {
                served = serverFiles.TryGetValue(name, out byte[]? data) ? data : null;
            }
            if (served != null && served.Length > maxBytes)
            {
                Warn("toolarge:" + name, $"[WorldConfigStore] The server's '{name}' is {served.Length / (1024 * 1024)} MiB, larger than the {maxBytes / (1024 * 1024)} MiB limit; ignored.");
                return null;
            }
            return served;
        }
        if (isRemoteClient && IsSynced(name))
        {
            lock (ServerLock)
            {
                if (!serverProfileReceived || serverAbsent.Contains(name)) return null;   // server has none (or no profile): identity, never the local copy
            }
        }

        string? path = ResolveReadPath(name);
        if (path == null) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > maxBytes)
            {
                Warn("toolarge:" + path, $"[WorldConfigStore] '{path}' is {fs.Length / (1024 * 1024)} MiB, larger than the {maxBytes / (1024 * 1024)} MiB limit for reading it as {(maxBytes == MaxReadTextBytes ? "text" : "bytes")}; ignored.");
                return null;
            }
            var buffer = new byte[fs.Length];
            int read = 0;
            while (read < buffer.Length)
            {
                int n = fs.Read(buffer, read, buffer.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read != buffer.Length) Array.Resize(ref buffer, read);
            return buffer;
        }
        catch (Exception ex)
        {
            Warn("read:" + path, $"[WorldConfigStore] Could not read '{path}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Streams the file <see cref="ReadBytes"/> would return (same precedence, same server-copy rules on a remote client), without loading it into memory.
    /// Meant for big blobs (maps, a settings package of 50 MB+). The caller disposes the stream. Null if there is no such file.
    /// </summary>
    public static Stream? OpenRead(string fileName)
    {
        if (!TryNormalize(fileName, out string name)) return null;
        if (isRemoteClient && ServerOnly.ContainsKey(name)) return null;
        if (isRemoteClient && IsInlineSynced(name))
        {
            byte[]? data = ReadBytes(name);
            return data == null ? null : new MemoryStream(data, false);
        }
        if (isRemoteClient && IsSynced(name))
        {
            lock (ServerLock) { if (!serverProfileReceived || serverAbsent.Contains(name)) return null; }
        }
        string? path = ResolveReadPath(name);
        if (path == null) return null;
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex)
        {
            Warn("open:" + path, $"[WorldConfigStore] Could not open '{path}': {ex.Message}");
            return null;
        }
    }

    public static bool Exists(string fileName)
    {
        if (!TryNormalize(fileName, out string name)) return false;
        if (isRemoteClient && ServerOnly.ContainsKey(name)) return false;
        if (isRemoteClient && IsInlineSynced(name))
        {
            lock (ServerLock) return serverFiles.ContainsKey(name);
        }
        if (isRemoteClient && IsSynced(name))
        {
            lock (ServerLock) { if (!serverProfileReceived || serverAbsent.Contains(name)) return false; }
        }
        return ResolveReadPath(name) != null;
    }

    /// <summary>
    /// Names (not paths) of files matching <paramref name="searchPattern"/> (for example "*.cfg") that the read precedence can see, sorted ordinally.
    /// Additive helper for "first *.cfg" style fallbacks.
    /// </summary>
    public static IReadOnlyList<string> ListFiles(string searchPattern)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        try
        {
            string? wd = ActiveWorldDir;
            if (wd != null && Directory.Exists(wd))
            {
                foreach (string f in Directory.GetFiles(wd, searchPattern, SearchOption.TopDirectoryOnly))
                    if (!IsJunk(f)) names.Add(Path.GetFileName(f));
            }
            if (Directory.Exists(GlobalDir))
            {
                foreach (string f in Directory.GetFiles(GlobalDir, searchPattern, SearchOption.TopDirectoryOnly))
                {
                    if (IsJunk(f)) continue;
                    string n = Path.GetFileName(f);
                    if (ResolveReadPath(n) != null) names.Add(n);
                }
            }
        }
        catch (Exception ex)
        {
            Warn("list:" + searchPattern, $"[WorldConfigStore] ListFiles('{searchPattern}') failed: {ex.Message}");
        }
        return names.ToList();
    }

    /// <summary>One of the config files a BetterWorlds world can have (the canonical templates, the terrain-delta layer and the oceans worldgen file).</summary>
    internal static bool IsCanonicalTemplate(string name)
        => CanonicalTemplates.Contains(name, StringComparer.OrdinalIgnoreCase)
           || ServerOnly.ContainsKey(name)
           || MapFiles.IsMapFile(name)
           || name.Equals("terrain_delta.png", StringComparison.OrdinalIgnoreCase)
           || name.Equals("oceans_worldgen.json", StringComparison.OrdinalIgnoreCase);

    /// <summary>world.json (any case): the world's size, which is frozen with the world.</summary>
    internal static bool IsWorldSizeFile(string? name)
        => name != null && name.Equals(WorldSizeFileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Per-world state that must never fall back to (or be shared through) the global folder.</summary>
    internal static bool IsPerWorldOnly(string name)
        => name.Equals("world_layers.json", StringComparison.OrdinalIgnoreCase)
           || (name.StartsWith("layer_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".undo", StringComparison.OrdinalIgnoreCase))
           || name.EndsWith("_state.json", StringComparison.OrdinalIgnoreCase);       // module bookkeeping: routes_state.json, towns_state.json, ...

    private static string? ResolveReadPath(string name)
    {
        // A Better Continents world is identity for BetterWorlds worldgen, even if a profile folder with old files exists.
        if (isLegacyWorld && IsWorldgenFile(name)) return null;
        if (isRemoteClient && ServerOnly.ContainsKey(name)) return null;
        string? wd = ActiveWorldDir;
        if (!isRemoteClient && wd != null && IsWorldSizeFile(name))
        {
            // A world reads its OWN world.json and nothing else: a template can never change the size of a world that exists (the templates only reach a NEW world, at creation).
            string sp = Path.Combine(wd, name);
            return File.Exists(sp) ? sp : null;
        }
        if (IsPerWorldOnly(name))
        {
            if (wd == null) return null;
            string pp = Path.Combine(wd, name);
            return File.Exists(pp) ? pp : null;
        }
        // A remote client's synced binary (PNG, blob) is the server's copy, installed by the map transfer: a cached file or a local file with the same SHA-256.
        if (isRemoteClient && IsSynced(name))
        {
            string? installedPath;
            lock (ServerLock) serverBinaries.TryGetValue(name, out installedPath);
            if (installedPath == null) return null;
            if (File.Exists(installedPath)) return installedPath;
            ProfileSync.ReportMissingBlob(name);        // the server's file was installed and is gone now: not silently vanilla terrain
            return null;
        }
        if (wd != null)
        {
            string wp = Path.Combine(wd, name);
            if (File.Exists(wp)) return wp;
            // A profiled (host / single player) world never falls back to global for worldgen files, nor when reset to vanilla.
            if (!isRemoteClient && (isolated || (profiled && IsWorldgenFile(name)))) return null;
        }
        string gp = Path.Combine(GlobalDir, name);
        return File.Exists(gp) ? gp : null;
    }

    /// <summary>Full path <see cref="ReadBytes"/> would read (host / single player / server side), or null. Used to hash big PNGs without loading them.</summary>
    internal static string? ResolveReadFullPath(string fileName)
        => TryNormalize(fileName, out string name) ? ResolveReadPath(name) : null;

    /// <summary>True if <paramref name="fullPath"/> is the file that <see cref="ReadText"/> would currently return for its name (used to drop watcher events that cannot change anything).</summary>
    internal static bool IsEffectivePath(string fullPath)
    {
        try
        {
            string name = Path.GetFileName(fullPath);
            if (!TryNormalize(name, out name)) return false;
            if (string.Equals(name, MarkerFileName, StringComparison.OrdinalIgnoreCase)) return false;
            if (IsWorldSizeFile(name) && ActiveWorldDir != null)
            {
                // Changed on disk while its world is loaded (a hand edit): the size was applied when the world began and cannot change now.
                if (!isRemoteClient && IsInActiveWorldDir(fullPath))
                    Warn("worldsize-disk", "[WorldConfigStore] world.json of this world changed on disk; ignored. " + WorldSizeFrozenMessage + ".");
                return false;
            }
            if (isRemoteClient && IsInlineSynced(name)) return false;
            string? resolved = ResolveReadPath(name);
            if (resolved == null) return false;
            return string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(fullPath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private static bool IsInActiveWorldDir(string fullPath)
    {
        string? wd = ActiveWorldDir;
        if (wd == null) return false;
        try
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(fullPath));
            return dir != null && string.Equals(dir.TrimEnd('/', '\\'), Path.GetFullPath(wd).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ writes

    /// <summary>Full path a write of <paramref name="fileName"/> would go to: the active world dir when a world is active, otherwise <see cref="GlobalDir"/>.</summary>
    public static string ResolveWritePath(string fileName)
    {
        TryNormalize(fileName, out string name);
        return Path.Combine(ActiveWorldDir ?? GlobalDir, name);
    }

    public static bool WriteText(string fileName, string contents)
        => WriteBytes(fileName, Utf8NoBom.GetBytes(contents ?? ""));

    public static bool WriteBytes(string fileName, byte[] contents)
    {
        if (!TryNormalize(fileName, out string name))
        {
            Log?.LogWarning($"[WorldConfigStore] Refusing to write invalid file name '{fileName}'.");
            return false;
        }
        if (contents == null) return false;
        if (RefuseWorldSizeWrite(name)) return false;               // before the remote-admin staging below: nobody edits a world's size, not in design mode, not with the session unlock

        if (isRemoteClient && IsSynced(name))
        {
            // A remote admin in design mode edits through the server: the write is kept here as the editor's own view and uploaded (DesignMode / ProfileSync).
            if (DesignMode.CanEdit && ProfileSync.StageAdminWrite(name, contents)) return true;
            Warn("write-remote:" + name, $"[WorldConfigStore] '{name}' is provided by the server; a remote client cannot change it" +
                (DesignMode.Active ? " (design mode is on, but only the host or an admin may edit)." : " (the world is not in design mode)."));
            return false;
        }
        if (WorldgenLocked && IsWorldgenFile(name) && ActiveWorldDir != null)
        {
            Warn("write-locked:" + name,
                $"[WorldConfigStore] '{name}' is a worldgen input and this world is frozen. Not written. " +
                "Use WriteGlobalText/WriteGlobalBytes to save it as a template for new worlds, or unlock live worldgen edits first.");
            return false;
        }
        string dir = ActiveWorldDir ?? GlobalDir;
        bool ok = AtomicWrite(Path.Combine(dir, name), contents);
        if (ok) ProfileSync.NotifyWritten(name);       // a host pushes changed runtime files to connected clients
        return ok;
    }

    /// <summary>
    /// True (with a warning) when <paramref name="name"/> is world.json and a world is loaded: the world's size is frozen. With no world loaded the write goes to the
    /// templates, and <see cref="WriteGlobalBytes"/> always does; both only ever reach NEW worlds.
    /// </summary>
    private static bool RefuseWorldSizeWrite(string name)
    {
        if (!IsWorldSizeFile(name) || ActiveWorldDir == null) return false;
        Warn("write-worldsize", "[WorldConfigStore] Refusing to write world.json: " + WorldSizeFrozenMessage + ".");
        return true;
    }

    /// <summary>Writes into <see cref="GlobalDir"/> (authoring templates for future worlds) regardless of the active world. Additive helper.</summary>
    public static bool WriteGlobalText(string fileName, string contents)
        => WriteGlobalBytes(fileName, Utf8NoBom.GetBytes(contents ?? ""));

    public static bool WriteGlobalBytes(string fileName, byte[] contents)
    {
        if (!TryNormalize(fileName, out string name) || contents == null) return false;
        return AtomicWrite(Path.Combine(GlobalDir, name), contents);
    }

    /// <summary>
    /// Writes several files of the active world as ONE change: every file goes to a temporary name first, and only when all of them are on disk are they swapped
    /// into place. If anything fails the files already swapped are put back, so a reader never sees half of an edit. The same rules as <see cref="WriteBytes"/> apply
    /// (frozen worldgen, server-provided files). Returns false with <paramref name="error"/> and changes nothing visible.
    /// </summary>
    internal static bool WriteBatch(IReadOnlyList<(string name, byte[] data)> files, out string error)
    {
        error = "";
        var norm = new List<(string name, byte[] data)>();
        foreach (var (fileName, data) in files)
        {
            if (!TryNormalize(fileName, out string name) || data == null) { error = $"bad file name '{fileName}'"; return false; }
            if (RefuseWorldSizeWrite(name)) { error = WorldSizeFrozenMessage; return false; }
            if (isRemoteClient && IsSynced(name)) { error = $"'{name}' is provided by the server"; return false; }
            if (WorldgenLocked && IsWorldgenFile(name) && ActiveWorldDir != null) { error = $"'{name}' is a worldgen input and this world is frozen"; return false; }
            norm.Add((name, data));
        }
        string dir = ActiveWorldDir ?? GlobalDir;
        var temps = new List<(string tmp, string path, byte[] data)>();
        var undo = new List<(string path, string? backup)>();
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var (name, data) in norm)
            {
                string path = Path.Combine(dir, name);
                string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                temps.Add((tmp, path, data));
            }
            foreach (var (tmp, path, data) in temps)
            {
                string? rollback = null;
                if (File.Exists(path))
                {
                    rollback = path + ".rb" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    File.Copy(path, rollback, true);
                }
                undo.Add((path, rollback));
                LiveConfigDirector.RecordSelfWrite(path, data);
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, path + ".bak"); }
                    catch { MoveOver(tmp, path); }
                }
                else File.Move(tmp, path);
            }
            foreach (var (_, rb) in undo) if (rb != null) { try { File.Delete(rb); } catch { /* best effort */ } }
            foreach (var (name, _) in norm) ProfileSync.NotifyWritten(name);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            var stuck = new List<string>();
            foreach (var (path, rb) in undo)
            {
                try
                {
                    if (rb != null) MoveOver(rb, path);
                    else if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception undoError)
                {
                    stuck.Add(rb != null ? $"'{path}' (its previous content is in '{rb}': {undoError.Message})" : $"'{path}' (new, could not be removed: {undoError.Message})");
                }
            }
            foreach (var (tmp, _, _) in temps) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            if (stuck.Count == 0)
                Log?.LogWarning($"[WorldConfigStore] A batch of {norm.Count} file(s) could not be written and was rolled back: {ex.Message}");
            else
            {
                error += $"; {stuck.Count} file(s) could not be put back (see the server's log)";
                Log?.LogError($"[WorldConfigStore] A batch of {norm.Count} file(s) could not be written ({ex.Message}) and was NOT fully rolled back: {string.Join("; ", stuck)}. " +
                              "Copy each previous content back over its file by hand (with the server stopped), or upload the edit again.");
            }
            return false;
        }
    }

    /// <summary>
    /// Puts <paramref name="source"/> in the place of <paramref name="dest"/> by a rename, never a copy: a copy opens the destination for writing, and that fails
    /// while anything else has it open (the world watcher hashing it, a join reading it: .NET's advisory locks, Mono's share table); a rename does not.
    /// File.Replace first, then delete and move; five tries over at most about 160 ms (this can run on the main thread). Throws the last error.
    /// </summary>
    private static void MoveOver(string source, string dest)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) Thread.Sleep(40);
            try
            {
                if (File.Exists(dest)) File.Replace(source, dest, null);
                else File.Move(source, dest);
                return;
            }
            catch (Exception e) { last = e; }
            try
            {
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(source, dest);
                return;
            }
            catch (Exception e) { last = e; }
        }
        throw last ?? new IOException($"'{source}' could not be moved to '{dest}'");
    }

    private static bool AtomicWrite(string path, byte[] data)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
                LiveConfigDirector.EnsureWorldWatcher();
            }

            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }

            LiveConfigDirector.RecordSelfWrite(path, data);
            if (File.Exists(path))
            {
                string bak = path + ".bak";
                try
                {
                    File.Replace(tmp, path, bak);
                }
                catch (Exception)
                {
                    // Replace is not available everywhere (some Mono/Wine file systems); do it by hand, still keeping a .bak. By a rename, not a copy (MoveOver).
                    try { File.Copy(path, bak, true); } catch { /* best effort */ }
                    MoveOver(tmp, path);
                }
            }
            else
            {
                File.Move(tmp, path);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log?.LogError($"[WorldConfigStore] Failed to write '{path}': {ex.Message}");
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
    }

    // ------------------------------------------------------------------ synced file registry (phase 2 sends them)

    /// <summary>
    /// Declare a file the server must provide to clients. JSON/cfg/txt are sent inline in the join profile; anything else (PNG maps) is delivered over the
    /// map-transfer back channel: content-addressed by SHA-256, streamed in 128 KiB packets, cached on the client, resumed after a dropped connection.
    /// <paramref name="affectsWorldgen"/> = the file changes terrain / biomes / generation, so it is frozen with the world.
    /// </summary>
    public static void RegisterSyncedFile(string fileName, bool affectsWorldgen)
    {
        if (!TryNormalize(fileName, out string name)) return;
        Synced[name] = affectsWorldgen;
        ProfileSync.InvalidatePrepared();
    }

    // ------------------------------------------------------------------ world blobs (API for modules)

    private sealed class WorldBlob
    {
        public string Name = "";
        public string Kind = "blob";
        public bool AffectsWorldgen;
        public string? Path;
        public Func<byte[]>? Producer;
        public byte[]? Bytes;          // produced once, held until invalidated
        public string? Sha;
    }

    private static readonly object BlobLock = new();
    private static readonly List<WorldBlob> WorldBlobRegistry = new();

    /// <summary>
    /// Server / host side. Makes a file part of THIS world's profile: every BetterWorlds client that joins gets it over the map-transfer back channel
    /// (content-addressed by SHA-256, cached on the client, resumed after a dropped connection) before the world is generated, and the module on the client
    /// reads it with <see cref="ReadBytes"/>(<paramref name="name"/>) exactly like a synced map. Use it for per-world binaries that are not files in the
    /// config folder (for example a Better Continents settings package). Call it after the world's config is loaded (OnWorldConfigLoaded); registrations
    /// are dropped when the world unloads. Re-registering a name replaces it. <paramref name="name"/> is a plain file name (no folders);
    /// <paramref name="kind"/> is a short label for logs / UI ("map", "bc-settings", ...); <paramref name="affectsWorldgen"/> = the blob changes terrain
    /// (clients that don't match the server's BetterWorlds are refused for a world that has any worldgen input). Limits: 256 MiB per blob, 512 MiB per join.
    /// The file is read when a client joins; if it changes later, call <see cref="InvalidateWorldBlob"/> (clients already in the world keep the version they joined with).
    /// </summary>
    public static void RegisterWorldBlob(string name, string filePath, bool affectsWorldgen, string kind = "blob")
        => AddWorldBlob(new WorldBlob { Path = filePath, AffectsWorldgen = affectsWorldgen, Kind = kind }, name);

    /// <summary>Same, for bytes a module produces. <paramref name="producer"/> runs once per registration (and again after <see cref="InvalidateWorldBlob"/>) on the main thread; the result is kept in memory.</summary>
    public static void RegisterWorldBlob(string name, Func<byte[]> producer, bool affectsWorldgen, string kind = "blob")
        => AddWorldBlob(new WorldBlob { Producer = producer, AffectsWorldgen = affectsWorldgen, Kind = kind }, name);

    public static bool UnregisterWorldBlob(string name)
    {
        if (!TryNormalize(name, out string n)) return false;
        bool removed;
        lock (BlobLock) removed = WorldBlobRegistry.RemoveAll(b => string.Equals(b.Name, n, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) ProfileSync.InvalidatePrepared();
        return removed;
    }

    /// <summary>The blob's content changed: the next client that joins gets the new one (the file is re-hashed / the producer runs again).</summary>
    public static void InvalidateWorldBlob(string name)
    {
        if (!TryNormalize(name, out string n)) return;
        lock (BlobLock)
        {
            foreach (WorldBlob b in WorldBlobRegistry)
                if (string.Equals(b.Name, n, StringComparison.OrdinalIgnoreCase)) { b.Bytes = null; b.Sha = null; }
        }
        ProfileSync.NotifyBlobChanged(n);
    }

    private static void AddWorldBlob(WorldBlob blob, string name)
    {
        if (!TryNormalize(name, out string n))
        {
            Log?.LogWarning($"[WorldConfigStore] Refusing to register a world blob with the invalid name '{name}'.");
            return;
        }
        blob.Name = n;
        if (string.IsNullOrWhiteSpace(blob.Kind)) blob.Kind = "blob";
        lock (BlobLock)
        {
            WorldBlobRegistry.RemoveAll(b => string.Equals(b.Name, n, StringComparison.OrdinalIgnoreCase));
            WorldBlobRegistry.Add(blob);
        }
        ProfileSync.InvalidatePrepared();
    }

    /// <summary>How many blobs modules registered for this world, whether any affects worldgen, and their names - without producing or hashing anything.</summary>
    internal static (int count, bool worldgen) WorldBlobInfo(out HashSet<string> names)
    {
        names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool wg = false;
        lock (BlobLock)
        {
            foreach (WorldBlob b in WorldBlobRegistry) { names.Add(b.Name); wg |= b.AffectsWorldgen; }
            return (WorldBlobRegistry.Count, wg);
        }
    }

    private static readonly HashSet<string> RuntimeRequired = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Server / host side. This world cannot be shown right by a game that lacks module <paramref name="moduleId"/> (its Id, for example "BetterDungeons") at the SAME version as the server's:
    /// a client without it (or with another version, or with it switched off) is refused at PeerInfo with the module named, whatever [Multiplayer] RequireMatchingClients says. The same
    /// rule a bake-layer blob applies to BetterBakes, for a module that only knows at runtime (BetterDungeons: its table has creatures or chests). It does NOT make the module a worldgen
    /// module (no worldgen hash, no terrain claim). Call it after the world's config is loaded; the requirement is dropped when the world unloads, or with <see cref="ReleaseModuleForJoin"/>.
    /// A module that this machine does not run (or runs switched off) imposes nothing. Calling it again for the same id does nothing.
    /// </summary>
    public static void RequireModuleForJoin(string moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId)) return;
        bool added;
        lock (BlobLock) added = RuntimeRequired.Add(moduleId.Trim());
        if (added) ProfileSync.InvalidatePrepared();
    }

    /// <summary>Takes the requirement of <see cref="RequireModuleForJoin"/> back (the module's data lost what needed it, for example after a table reload).</summary>
    public static void ReleaseModuleForJoin(string moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId)) return;
        bool removed;
        lock (BlobLock) removed = RuntimeRequired.Remove(moduleId.Trim());
        if (removed) ProfileSync.InvalidatePrepared();
    }

    /// <summary>The module ids <see cref="RequireModuleForJoin"/> asked for in this world.</summary>
    internal static List<string> RuntimeRequiredModules()
    {
        lock (BlobLock) return RuntimeRequired.ToList();
    }

    /// <summary>Every module the join needs on the other side: those of the world blobs (bake-layer -> BetterBakes) and those modules asked for at runtime.</summary>
    internal static List<string> JoinRequiredModules()
        => JoinProtocol.RequiredModulesFor(WorldBlobKinds(), RuntimeRequiredModules());

    /// <summary>The kinds of the world blobs modules registered (cheap: no producing, no hashing).</summary>
    internal static List<string> WorldBlobKinds()
    {
        lock (BlobLock) return WorldBlobRegistry.Select(b => b.Kind).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static bool IsWorldBlob(string name)
    {
        lock (BlobLock) return WorldBlobRegistry.Any(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The blobs of the active world as profile entries (hash and length resolved now). Producer failures are logged and the blob left out.</summary>
    internal static List<BlobEntry> ResolveWorldBlobs()
    {
        var result = new List<BlobEntry>();
        WorldBlob[] regs;
        lock (BlobLock) regs = WorldBlobRegistry.ToArray();
        foreach (WorldBlob b in regs)
        {
            try
            {
                var e = new BlobEntry { Name = b.Name, Kind = b.Kind, AffectsWorldgen = b.AffectsWorldgen };
                if (b.Path != null)
                {
                    if (!File.Exists(b.Path)) { Log?.LogWarning($"[WorldConfigStore] World blob '{b.Name}': '{b.Path}' does not exist; not sent."); continue; }
                    BlobEntry? snap = ServedStore.Snapshot(b.Path, b.Name, b.Kind, b.AffectsWorldgen);     // an immutable copy: a rewrite of the file never disturbs a transfer
                    if (snap == null) continue;
                    result.Add(snap);
                    continue;
                }
                else
                {
                    byte[]? bytes = b.Bytes;
                    if (bytes == null)
                    {
                        bytes = b.Producer!();
                        if (bytes == null) { Log?.LogWarning($"[WorldConfigStore] World blob '{b.Name}': the producer returned nothing; not sent."); continue; }
                        b.Bytes = bytes;
                        b.Sha = FileHash.Sha256Hex(bytes);
                    }
                    e.Bytes = bytes; e.Length = bytes.Length; e.Sha = b.Sha ?? FileHash.Sha256Hex(bytes); e.Immutable = true;
                }
                if (e.Length <= 0 || e.Length > Xfer.MaxBlobBytes)
                {
                    Log?.LogWarning($"[WorldConfigStore] World blob '{b.Name}' is {e.Length / (1024 * 1024)} MiB; blobs must be 1 byte to {Xfer.MaxBlobBytes / (1024 * 1024)} MiB. Not sent.");
                    continue;
                }
                result.Add(e);
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[WorldConfigStore] World blob '{b.Name}' could not be prepared: {ex.Message}");
            }
        }
        return result;
    }

    /// <summary>
    /// A file only the machine that runs the world uses (a location pin map: the server places the locations, clients only learn where they ended up). Like any worldgen template a new world
    /// adopts it and Reset moves it aside, and it is frozen with the world; unlike a synced file it is NEVER offered in the join profile, never pushed in a design update and never read on a
    /// remote client (whatever copy lies in its folders). Call from <c>OnDirectorAwake</c>, like <see cref="RegisterSyncedFile"/>.
    /// </summary>
    public static void RegisterServerOnlyFile(string fileName, bool affectsWorldgen)
    {
        if (!TryNormalize(fileName, out string name)) return;
        if (IsWorldSizeFile(name)) return;
        ServerOnly[name] = affectsWorldgen;
        ProfileSync.InvalidatePrepared();
    }

    /// <summary>Registered with <see cref="RegisterServerOnlyFile"/>.</summary>
    public static bool IsServerOnly(string fileName) => TryNormalize(fileName, out string n) && ServerOnly.ContainsKey(n);

    public static bool IsSynced(string fileName) => TryNormalize(fileName, out string n) && IsSyncedName(n);

    private static bool IsSyncedName(string n) => Synced.ContainsKey(n) || (isRemoteClient && serverSynced.ContainsKey(n));

    public static bool IsWorldgenFile(string fileName)
    {
        if (!TryNormalize(fileName, out string n)) return false;
        if (IsWorldSizeFile(n)) return true;                       // always: no server can declare the size "runtime", and it is frozen with the world
        if (ServerOnly.TryGetValue(n, out bool serverOnlyFlag)) return serverOnlyFlag;
        if (isRemoteClient && serverSynced.TryGetValue(n, out bool serverFlag)) return serverFlag;     // the server's classification wins on a client
        if (Synced.TryGetValue(n, out bool flag)) return flag;
        if (DefaultWorldgenFiles.Contains(n)) return true;
        MapFileInfo? mapFile = MapFiles.Find(n);
        if (mapFile != null) return mapFile.Worldgen;                // the map registry's rows (the fine heights, the forest, the location map, the heat map)
        string ext = Path.GetExtension(n);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase) || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Registered synced files and their worldgen flag (for the multiplayer profile).</summary>
    internal static IReadOnlyDictionary<string, bool> SyncedFiles => Synced;

    internal static bool IsInlineSyncExtension(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInlineSynced(string name)
    {
        if (!IsSyncedName(name) || !IsInlineSyncExtension(name)) return false;
        if (isRemoteClient)
        {
            lock (ServerLock) { if (serverBlobNames.Contains(name)) return false; }      // a blob that happens to be called *.json
        }
        return true;
    }

    /// <summary>Install the server's profile for this session (clients only; nothing is written to disk).</summary>
    internal static void SetServerProfile(IDictionary<string, byte[]> files, IEnumerable<string> absentNames, IEnumerable<KeyValuePair<string, bool>>? syncedFlags = null)
    {
        lock (ServerLock)
        {
            serverFiles = new Dictionary<string, byte[]>(files, StringComparer.OrdinalIgnoreCase);
            serverAbsent = new HashSet<string>(absentNames, StringComparer.OrdinalIgnoreCase);
            var flags = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (syncedFlags != null)
                foreach (var kv in syncedFlags)
                    if (TryNormalize(kv.Key, out string n)) flags[n] = kv.Value;
            serverSynced = flags;
            serverBinaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            serverBlobNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            serverProfileReceived = true;
        }
    }

    /// <summary>The blobs the server's profile announced (names only; their bytes arrive through the map transfer and are installed with <see cref="SetServerBinary"/>).</summary>
    internal static void SetServerBlobNames(IEnumerable<string> names)
    {
        lock (ServerLock)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string n in names) if (TryNormalize(n, out string nn)) set.Add(nn);
            serverBlobNames = set;
        }
    }

    /// <summary>Installs the server's copy of a blob on this client for the session: <see cref="ReadBytes"/> returns the file's content from now on.</summary>
    internal static void SetServerBinary(string name, string fullPath)
    {
        if (!TryNormalize(name, out string n)) throw new ArgumentException("bad blob name '" + name + "'");
        lock (ServerLock)
        {
            if (!serverBlobNames.Contains(n) && !IsSyncedName(n)) throw new InvalidOperationException("'" + n + "' was not announced by the server");
            var copy = new Dictionary<string, string>(serverBinaries, StringComparer.OrdinalIgnoreCase) { [n] = fullPath };
            serverBinaries = copy;
        }
    }

    /// <summary>The file holding the server's copy of a blob on this client, or null.</summary>
    internal static string? ServerBinaryPath(string name)
    {
        if (!TryNormalize(name, out string n)) return null;
        lock (ServerLock) return serverBinaries.TryGetValue(n, out string? p) ? p : null;
    }

    internal static bool ServerBinaryInstalled(string name)
    {
        lock (ServerLock) return serverBinaries.ContainsKey(name);
    }

    internal static bool ServerProfileReceived => serverProfileReceived;

    /// <summary>
    /// Live update of one runtime (non-worldgen) inline file sent by the server while connected. Returns false when the file is not an
    /// inline-synced runtime file or no profile has been installed yet. <paramref name="data"/> null = the server no longer has the file.
    /// </summary>
    internal static bool UpdateServerFile(string fileName, byte[]? data)
    {
        if (!TryNormalize(fileName, out string name)) return false;
        if (!isRemoteClient || !IsInlineSynced(name) || IsWorldgenFile(name)) return false;
        lock (ServerLock)
        {
            if (!serverProfileReceived) return false;
            var copy = new Dictionary<string, byte[]>(serverFiles, StringComparer.OrdinalIgnoreCase);
            var absent = new HashSet<string>(serverAbsent, StringComparer.OrdinalIgnoreCase);
            if (data == null) { copy.Remove(name); absent.Add(name); }
            else { copy[name] = data; absent.Remove(name); }
            serverFiles = copy;
            serverAbsent = absent;
        }
        return true;
    }

    /// <summary>
    /// A design-mode update from the server: replaces the client's view of one inline file (worldgen allowed, which a live runtime push is not).
    /// <paramref name="data"/> null = the server no longer has the file. Returns false when this is not a remote client with a profile.
    /// </summary>
    internal static bool ApplyServerFile(string fileName, byte[]? data, bool affectsWorldgen)
    {
        if (!TryNormalize(fileName, out string name) || !isRemoteClient) return false;
        if (IsWorldSizeFile(name)) { Warn("server-worldsize", "[WorldConfigStore] The server tried to change world.json during the session; ignored. " + WorldSizeFrozenMessage + "."); return false; }
        lock (ServerLock)
        {
            if (!serverProfileReceived) return false;
            var copy = new Dictionary<string, byte[]>(serverFiles, StringComparer.OrdinalIgnoreCase);
            var absent = new HashSet<string>(serverAbsent, StringComparer.OrdinalIgnoreCase);
            if (data == null) { copy.Remove(name); absent.Add(name); }
            else { copy[name] = data; absent.Remove(name); }
            serverFiles = copy;
            serverAbsent = absent;
            serverSynced[name] = affectsWorldgen;
        }
        return true;
    }

    /// <summary>A design-mode update announces a blob (or a changed one): its name and worldgen flag become part of the session's overlay; the bytes follow with <see cref="SetServerBinary"/>.</summary>
    internal static void AddServerBlob(string fileName, bool affectsWorldgen)
    {
        if (!TryNormalize(fileName, out string name) || !isRemoteClient) return;
        if (IsWorldSizeFile(name)) return;
        lock (ServerLock)
        {
            var set = new HashSet<string>(serverBlobNames, StringComparer.OrdinalIgnoreCase) { name };
            serverBlobNames = set;
            serverSynced[name] = affectsWorldgen;
            serverAbsent.Remove(name);
        }
    }

    /// <summary>A design-mode update says the server no longer has this blob.</summary>
    internal static void RemoveServerBinary(string fileName)
    {
        if (!TryNormalize(fileName, out string name) || !isRemoteClient) return;
        if (IsWorldSizeFile(name)) return;
        lock (ServerLock)
        {
            if (serverBinaries.ContainsKey(name))
                serverBinaries = new Dictionary<string, string>(serverBinaries.Where(kv => !string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.OrdinalIgnoreCase);
            var absent = new HashSet<string>(serverAbsent, StringComparer.OrdinalIgnoreCase) { name };
            serverAbsent = absent;
        }
    }

    private static int legacyOverrideState = -1;          // -1 none, 0 off, 1 on
    private static int serverLegacyState = -1;            // what the server told us (remote clients)

    /// <summary>
    /// The BC Legacy mode this world was created / first loaded with (frozen in the world's marker), or the server's value on a remote client.
    /// Null at the menu, where the BepInEx config value applies. Modules read it through <c>BetterWorldsDirector.BC_LegacyMode</c>.
    /// </summary>
    internal static bool? LegacyModeOverride => legacyOverrideState < 0 ? null : legacyOverrideState == 1;

    internal static void SetServerLegacy(bool legacy) => serverLegacyState = legacy ? 1 : 0;

    /// <summary>The server's design-mode flag (profile, and a later change): a remote client mirrors it.</summary>
    internal static void SetServerDesignMode(bool on)
    {
        serverDesignState = on ? 1 : 0;
        if (isRemoteClient) designModeState = on && !isLegacyWorld;
    }

    /// <summary>Host / single player / server: turns the world's design mode on or off and writes it to the marker. Returns the new value.</summary>
    internal static bool SetDesignModeFlag(bool on)
    {
        if (isRemoteClient || isLegacyWorld) return designModeState;
        designModeState = on;
        UpdateMarker(m => m.DesignMode = on);
        ProfileSync.InvalidatePrepared();
        return designModeState;
    }

    internal static void ClearServerProfile()
    {
        lock (ServerLock)
        {
            serverFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            serverAbsent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            serverSynced = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            serverBinaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            serverBlobNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            serverProfileReceived = false;
            serverLegacyState = -1;
            serverDesignState = -1;
        }
    }

    /// <summary>
    /// Removes a file from the ACTIVE WORLD folder (never the global one). The file is renamed to &lt;name&gt;.bak, not deleted.
    /// Returns false if there was nothing to remove.
    /// </summary>
    public static bool RemoveFile(string fileName)
    {
        if (!TryNormalize(fileName, out string name)) return false;
        string? wd = ActiveWorldDir;
        if (wd == null || isRemoteClient) return false;
        if (IsWorldSizeFile(name))
        {
            Warn("remove-worldsize", "[WorldConfigStore] Refusing to remove world.json: " + WorldSizeFrozenMessage + ".");
            return false;
        }
        try
        {
            string p = Path.Combine(wd, name);
            if (!File.Exists(p)) return false;
            LiveConfigDirector.RecordSelfWrite(p);
            string bak = p + ".bak";
            if (File.Exists(bak)) File.Delete(bak);
            File.Move(p, bak);
            return true;
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not remove '{name}': {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ adopt / reset

    /// <summary>Copy the global templates into the active world dir (admin / host only). Takes effect for worldgen the next time the world loads.</summary>
    public static void AdoptGlobalTemplatesIntoWorld()
    {
        if (ActiveWorldDir == null)
        {
            Log?.LogWarning("[WorldConfigStore] AdoptGlobalTemplatesIntoWorld: no active world.");
            return;
        }
        if (isRemoteClient)
        {
            Log?.LogWarning("[WorldConfigStore] AdoptGlobalTemplatesIntoWorld: not available on a remote client.");
            return;
        }
        if (isLegacyWorld)
        {
            Log?.LogWarning("[WorldConfigStore] AdoptGlobalTemplatesIntoWorld: this is a Better Continents world; upgrade it to v13 first (Utilities tab).");
            return;
        }
        if (!StudioAuthority.RequireEdit("Adopt global templates")) return;

        int n = AdoptCore("manual");
        isolated = false;
        UpdateMarker(m => m.Isolated = false);
        Log?.LogWarning($"[WorldConfigStore] Adopted {n} global template file(s) into world '{ActiveWorldKey}'. " +
                        "They take effect the next time this world loads; terrain, trees and buildings that already exist were generated with the previous profile and will not move." +
                        AltAdoptionNote(ActiveWorldDir));
    }

    /// <summary>
    /// What to add to an adoption warning when the world's folder now holds alt-biome input (altbiomemap.png / .txt, altbiomes.json, or a biomemap.png that may carry alt colours): in a world that has
    /// been played, alt biomes change at once for spawns, weather and music (zones that were generated keep their vegetation). Empty when there is none.
    /// </summary>
    internal static string AltAdoptionNote(string? dir)
    {
        if (dir == null) return "";
        try
        {
            bool alt = AltBiomeFiles.Any(f => File.Exists(Path.Combine(dir, f)));
            if (!alt && !File.Exists(Path.Combine(dir, "biomemap.png"))) return "";
            return alt
                ? " The adopted files include alt-biome input (" + string.Join(", ", AltBiomeFiles.Where(f => File.Exists(Path.Combine(dir, f)))) + "): in a world that has been played its alt biomes change at once for spawns, weather, music and the level-up chance; zones that were generated before keep their vegetation."
                : " The adopted biomemap.png may carry alt-biome colours: in a world that has been played they change its alt biomes at once for spawns, weather, music and the level-up chance; zones that were generated before keep their vegetation.";
        }
        catch { return ""; }
    }

    /// <summary>Remove the active world's profile files (identity profile). Files are moved to a timestamped backup folder, never deleted.</summary>
    public static void ResetWorldToVanilla()
    {
        string? wd = ActiveWorldDir;
        if (wd == null)
        {
            Log?.LogWarning("[WorldConfigStore] ResetWorldToVanilla: no active world.");
            return;
        }
        if (isRemoteClient)
        {
            Log?.LogWarning("[WorldConfigStore] ResetWorldToVanilla: not available on a remote client.");
            return;
        }
        if (isLegacyWorld)
        {
            Log?.LogWarning("[WorldConfigStore] ResetWorldToVanilla: this is a Better Continents world; BetterWorlds worldgen is already off for it.");
            return;
        }
        if (!StudioAuthority.RequireEdit("Reset world to vanilla")) return;

        int moved = 0;
        try
        {
            if (Directory.Exists(wd))
            {
                string backup = Path.Combine(wd, "_reset_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
                foreach (string name in TemplateNames(includeGlobal: false))
                {
                    string src = Path.Combine(wd, name);
                    if (!File.Exists(src)) continue;
                    Directory.CreateDirectory(backup);
                    LiveConfigDirector.RecordSelfWrite(src);
                    File.Move(src, Path.Combine(backup, name));
                    moved++;
                }
            }
        }
        catch (Exception ex)
        {
            Log?.LogError($"[WorldConfigStore] ResetWorldToVanilla failed after {moved} file(s): {ex.Message}");
        }

        isolated = true;
        UpdateMarker(m => m.Isolated = true);
        Log?.LogWarning($"[WorldConfigStore] World '{ActiveWorldKey}' reset to vanilla: {moved} profile file(s) moved to _reset_backup_*. " +
                        "This applies the next time the world loads; the current session keeps its loaded profile. The world keeps its size (world.json): a world's size is fixed when it is created.");
    }

    private static IEnumerable<string> TemplateNames(bool includeGlobal)
    {
        var set = new SortedSet<string>(CanonicalTemplates, StringComparer.OrdinalIgnoreCase);
        foreach (string s in Synced.Keys) set.Add(s);
        try
        {
            string? wd = ActiveWorldDir;
            if (wd != null && Directory.Exists(wd))
                foreach (string f in Directory.GetFiles(wd, "*.cfg")) set.Add(Path.GetFileName(f));
            if (includeGlobal && Directory.Exists(GlobalDir))
                foreach (string f in Directory.GetFiles(GlobalDir, "*.cfg")) set.Add(Path.GetFileName(f));
        }
        catch { /* listing is best effort */ }
        foreach (string s in ServerOnly.Keys) set.Add(s);
        foreach (string s in MapFiles.TemplateNames) set.Add(s);
        set.Remove("world_layers.json");
        set.Remove(WorldSizeFileName);                  // never copied, moved or reset like the other templates: only a NEW world adopts it (AdoptWorldSize), and then it stays
        set.Remove(BiomeHost.BuStateFile.FileName);     // the BiomeUpgrade state is the world's own record of an upgrade: "Reset world to vanilla" and "Adopt global templates" never touch it
        set.Remove(Maps.MapsWorldFlags.FileName);       // the rules a world was CREATED with (maps_worldgen.json): written once by MapsWorldFlags.Decide, never adopted over an old world, never reset
        return set;
    }

    private static int AdoptCore(string origin)
    {
        string? wd = ActiveWorldDir;
        if (wd == null) return 0;
        int copied = 0;
        foreach (string name in TemplateNames(includeGlobal: true))
        {
            if (origin != "new" && NewWorldsOnlyTemplates.Contains(name, StringComparer.OrdinalIgnoreCase))      // roads and rivers: a world that existed keeps its ground
            {
                if (File.Exists(Path.Combine(GlobalDir, name)))
                    Log?.LogInfo($"[WorldConfigStore] '{name}' is only adopted by a world that is new: this world ({origin}) keeps the ground it was generated with. Put the file in the world's profile folder by hand to use it.");
                continue;
            }
            string src = Path.Combine(GlobalDir, name);
            if (!File.Exists(src)) continue;
            try
            {
                Directory.CreateDirectory(wd);
                // Copy via bytes so the atomic writer keeps a .bak of anything it overwrites.
                if (AtomicWrite(Path.Combine(wd, name), File.ReadAllBytes(src))) copied++;
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[WorldConfigStore] Could not adopt '{name}' ({origin}): {ex.Message}");
            }
        }
        // The world's size is adopted by a NEW world only (CONTRACT A3.1): a world that existed before, with or without a profile, stays at the size it was made at.
        if (origin == "new" && AdoptWorldSize(wd)) copied++;
        return copied;
    }

    /// <summary>
    /// A new world takes the template's world.json, written in its canonical form (clamped; see <see cref="WorldSizeControl"/>). An unreadable template adopts nothing: the world is vanilla size.
    /// </summary>
    private static bool AdoptWorldSize(string wd)
    {
        string src = Path.Combine(GlobalDir, WorldSizeFileName);
        if (!File.Exists(src)) return false;
        try
        {
            string text = Utf8NoBom.GetString(File.ReadAllBytes(src));
            WorldGeometry g = WorldSizeControl.Parse(text, "the world.json template", out bool readable);
            if (!readable)
            {
                Log?.LogWarning("[WorldConfigStore] The world.json template is unreadable; this new world is vanilla size.");
                return false;
            }
            Directory.CreateDirectory(wd);
            // The sector map the world is created with is written once, here, and frozen with it (Sectors of the sector code: "vanilla", "wide" or "x16-N").
            var sectors = new JObject { ["Sectors"] = WorldSectors.RecordFor(g) };
            return AtomicWrite(Path.Combine(wd, WorldSizeFileName), Utf8NoBom.GetBytes(CanonicalText(g, sectors)));
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not adopt the world.json template: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ world lifecycle (called by WorldLifecycle only)

    /// <summary>Is this game a client of somebody else's server (the offline tests replace it; ZNet cannot be built outside Unity).</summary>
    internal static Func<bool> RemoteProbe = () => ZNet.instance != null && !ZNet.instance.IsServer();

    /// <summary>Does the world already have a save (the offline tests replace it; the game's save paths need Unity).</summary>
    internal static Func<World, bool> HasSaveDbProbe = WorldHasSaveDb;

    /// <summary>How a world is checked for Better Continents v11 / v12 (the offline tests replace it).</summary>
    internal static Func<World, LegacyInfo?> LegacyClassifier = DefaultClassify;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static LegacyInfo? DefaultClassify(World world)
    {
        try { return LegacyContinents.Classify(world); }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not check '{world.m_name}' for Better Continents: {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ the world's size (CONTRACT A3.1 / A3.3)

    private static volatile WorldGeometry? activeGeometry;
    private static volatile bool worldSizeKnown;

    /// <summary>
    /// The size the active world runs at: what its world.json said when the world began (the server's, on a remote client), the size it was first loaded with if that file
    /// went missing or was edited, or vanilla (no world.json, a Better Continents world, the menu). Equals <c>WorldSize.Current</c> once applied.
    /// </summary>
    public static WorldGeometry ActiveGeometry => activeGeometry ?? WorldGeometry.Vanilla;

    /// <summary>
    /// A real world has begun and its size has been applied: true from the end of <c>BeginWorld</c> (so during <c>OnWorldConfigLoaded</c>, which <see cref="InWorld"/> is not yet)
    /// until the world unloads. False at the menu: there <c>WorldSize.Current</c> is vanilla whatever the templates say.
    /// </summary>
    public static bool WorldSizeKnown => worldSizeKnown;

    /// <summary>Works out the world's size once, from the files of the world that just began, and applies it. Never throws.</summary>
    private static void ResolveWorldSize(World? world)
    {
        try
        {
            if (world == null || world.m_menu)
            {
                WorldSizeControl.Apply(WorldGeometry.Vanilla, "menu");
                return;
            }
            WorldGeometry g;
            string what;
            if (isLegacyWorld)
            {
                // A Better Continents world is shaped (and sized) by the Better Continents plugin: nothing of ours is applied. Its upgrade will leave a world.json for the next load.
                g = WorldGeometry.Vanilla;
                what = "Better Continents world (BC10 runs its own size)";
                ForgetRecordedSize();
            }
            else if (isRemoteClient)
            {
                g = WorldSizeControl.Parse(ReadText(WorldSizeFileName), "the server's world.json", out _);
                what = "server profile";
            }
            else
            {
                g = ResolveHostSize(out what);
            }
            activeGeometry = g;
            worldSizeKnown = true;
            WorldSizeControl.Apply(g, $"world '{world.m_name}' ({what})");
        }
        catch (Exception ex)
        {
            Log?.LogError($"[WorldConfigStore] Could not resolve the size of world '{world?.m_name}': {ex}");
        }
    }

    /// <summary>
    /// Host / single player / dedicated server. The world's size is world.json in its own folder. The first time the world is loaded that file (or its absence) is also written to the
    /// marker, and from then on the marker's record wins over a file that went missing, was edited, is unreadable or appeared where there was none (the file is put back, or moved aside to
    /// world.json.bak): a size that changed under a world would shear its terrain, its locations and its save apart, and a 100 km save is not something to lose to a stray edit.
    /// </summary>
    private static WorldGeometry ResolveHostSize(out string what)
    {
        string? wd = ActiveWorldDir;
        string path = wd == null ? "" : Path.Combine(wd, WorldSizeFileName);
        string? text = ReadText(WorldSizeFileName);
        WorldGeometry fromFile = WorldSizeControl.Parse(text, "the world's world.json", out bool readable);
        JObject? fileObj = readable ? TryObject(text) : null;
        JObject? rec = RecordedSize();
        if (rec == null)
        {
            if (readable && fileObj != null)
            {
                what = "world.json";
                RecordSize(fileObj);
                return fromFile;
            }
            what = text == null ? "no world.json: vanilla size" : "world.json unreadable: vanilla size";
            RecordSize(new JObject());
            if (text != null && wd != null) MoveSizeFileAside(path, "unreadable");
            return WorldGeometry.Vanilla;
        }
        if (rec.Count == 0)
        {
            // The world was loaded without a world.json: vanilla size for good.
            what = "recorded size (vanilla)";
            if (fileObj != null && fileObj.Count == 0) { what = "world.json"; return WorldGeometry.Vanilla; }       // a world.json that is just {}: the same thing
            if (text != null || (wd != null && File.Exists(path)))
            {
                Log?.LogWarning($"[WorldConfigStore] A world.json appeared in this world's folder, but the world was created without one (vanilla size). {WorldSizeFrozenMessage}: ignoring it (moved to world.json.bak).");
                if (wd != null) MoveSizeFileAside(path, "appeared");
            }
            return WorldGeometry.Vanilla;
        }
        WorldGeometry recorded = WorldSizeControl.Parse(rec.ToString(Formatting.None), "the world's recorded size", out _);
        if (readable && fileObj != null && fromFile.SameAs(recorded) && string.Equals(SectorsToken(fileObj), SectorsToken(rec), StringComparison.Ordinal))
        {
            what = "world.json";
            return fromFile;
        }
        what = "recorded size";
        Log?.LogWarning(readable
            ? $"[WorldConfigStore] world.json of this world says {WorldSizeControl.Describe(fromFile)} but the world was created at {WorldSizeControl.Describe(recorded)}. {WorldSizeFrozenMessage}: keeping {WorldSizeControl.Describe(recorded)} and restoring world.json (the edited file is kept as world.json.bak)."
            : $"[WorldConfigStore] world.json of this world is missing or unreadable, but the world was created at {WorldSizeControl.Describe(recorded)}. Keeping that size and restoring world.json.");
        if (wd != null)
        {
            AtomicWrite(path, Utf8NoBom.GetBytes(CanonicalText(recorded, rec)));
            ProfileSync.InvalidatePrepared();
        }
        return recorded;
    }

    private static JObject? TryObject(string? text)
    {
        try { return text == null ? null : JToken.Parse(text) as JObject; }
        catch { return null; }
    }

    /// <summary>The world.json "Sectors" member (the sector map the world was created with; written by <see cref="AdoptWorldSize"/>), or null.</summary>
    private static string? SectorsToken(JObject o)
    {
        JToken? t = o.GetValue("Sectors", StringComparison.OrdinalIgnoreCase);
        return t == null || t.Type != JTokenType.String ? null : ((string?)t)?.Trim();
    }

    /// <summary><c>g.ToJson()</c> with the record's "Sectors" member (the geometry does not carry it yet, or does and ToJson has it already).</summary>
    private static string CanonicalText(WorldGeometry g, JObject? source)
    {
        string text = g.ToJson();
        string? token = source == null ? null : SectorsToken(source);
        if (string.IsNullOrEmpty(token) || text.Contains("\"Sectors\"")) return text;
        int close = text.LastIndexOf('}');
        return close < 0 ? text : text.Substring(0, close).TrimEnd() + ", \"Sectors\": " + JsonConvert.ToString(token) + " }\n";
    }

    private static void MoveSizeFileAside(string path, string why)
    {
        try
        {
            if (!File.Exists(path)) return;
            LiveConfigDirector.RecordSelfWrite(path);
            string bak = path + ".bak";
            if (File.Exists(bak)) File.Delete(bak);
            File.Move(path, bak);
            ProfileSync.InvalidatePrepared();
        }
        catch (Exception ex) { Log?.LogWarning($"[WorldConfigStore] Could not move the {why} world.json aside: {ex.Message}"); }
    }

    private static JObject? RecordedSize()
    {
        string? wd = ActiveWorldDir;
        return wd == null ? null : ReadMarker(wd)?.WorldSize;
    }

    private static void RecordSize(JObject size)
    {
        try { UpdateMarker(m => m.WorldSize = size); }
        catch (Exception ex) { Log?.LogWarning($"[WorldConfigStore] Could not record the world's size in its marker: {ex.Message}"); }
    }

    /// <summary>A world that is (again) a Better Continents world has no size of ours: a later upgrade writes a fresh world.json, which must not be overruled by an old record.</summary>
    private static void ForgetRecordedSize()
    {
        string? wd = ActiveWorldDir;
        if (wd == null || isRemoteClient) return;
        WorldMarker? m = ReadMarker(wd);
        if (m != null && m.WorldSize != null) UpdateMarker(x => x.WorldSize = null);
    }

    /// <summary>
    /// The Better Continents upgrade's way to give the world it is upgrading its size (CONTRACT A3.6): the one writer of a world's world.json besides adoption. Host / single player only, and
    /// only while the world IS a Better Continents world (the import samples the running world). <paramref name="json"/> must be a readable world.json that needs no clamping.
    /// Written atomically (the file it replaces is kept as .bak) in its canonical form. It does NOT change the size the running world uses: the new size is read when the world is loaded again.
    /// </summary>
    internal static bool WriteWorldSizeForUpgrade(string json, out string error)
    {
        error = "";
        string? wd = ActiveWorldDir;
        if (wd == null || isRemoteClient || !profiled) { error = "no host world is loaded"; return false; }
        WorldMarker? m = ReadMarker(wd);
        if (!isLegacyWorld) { error = "the world is not a Better Continents world that is being upgraded; " + WorldSizeFrozenMessage; return false; }
        WorldGeometry g = WorldSizeControl.Parse(json, "the upgrade's world.json", out bool readable, out string? note);
        if (!readable) { error = "world.json is not readable: " + note; return false; }
        if (note != null) { error = "world.json is outside what a world can be: " + note; return false; }
        bool ok = AtomicWrite(Path.Combine(wd, WorldSizeFileName), Utf8NoBom.GetBytes(g.ToJson()));
        if (!ok) { error = "world.json could not be written"; return false; }
        if (m != null && m.WorldSize != null) UpdateMarker(x => x.WorldSize = null);    // the record is taken again from the new file at the next load
        ProfileSync.InvalidatePrepared();
        Log?.LogInfo($"[WorldConfigStore] Better Continents upgrade: world.json written ({WorldSizeControl.Describe(g)}). The world uses it from its next load.");
        return true;
    }

    /// <summary>
    /// The upgrade's revert: moves world.json aside (world.json.bak) and forgets the recorded size, so the world is a Better Continents world again. Host / single player, for a Better Continents world or
    /// one whose marker carries an upgrade. The running session keeps its size; the next load is a Better Continents world.
    /// </summary>
    internal static bool RemoveWorldSizeForUpgrade(out string error)
    {
        error = "";
        string? wd = ActiveWorldDir;
        if (wd == null || isRemoteClient || !profiled) { error = "no host world is loaded"; return false; }
        WorldMarker? m = ReadMarker(wd);
        if (!(isLegacyWorld || (m != null && !string.IsNullOrEmpty(m.BcUpgrade)))) { error = "the world is not a Better Continents world that is being upgraded; " + WorldSizeFrozenMessage; return false; }
        try
        {
            string p = Path.Combine(wd, WorldSizeFileName);
            if (File.Exists(p))
            {
                LiveConfigDirector.RecordSelfWrite(p);
                string bak = p + ".bak";
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(p, bak);
            }
            ForgetRecordedSize();
            ProfileSync.InvalidatePrepared();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Starts a world (or the menu world): resolves its folder, marker and profile, then its SIZE (<c>world.json</c>) and applies it (<see cref="WorldSizeControl"/>) - all before
    /// <c>OnWorldConfigLoaded</c> is dispatched, before the world pregenerates and, on the host, before the save's ZDOs are read (CONTRACT A3.3).
    /// </summary>
    internal static void BeginWorld(World? world)
    {
        activeGeometry = null;
        worldSizeKnown = false;
        BeginWorldCore(world);
        ResolveWorldSize(world);
    }

    private static void BeginWorldCore(World? world)
    {
        ProfileSync.InvalidatePrepared();
        allowLiveWorldgenEdits = false;
        inWorld = false;
        isNewWorld = false;
        isolated = false;
        profiled = false;
        isLegacyWorld = false;
        designModeState = false;

        if (world == null || world.m_menu)
        {
            isRemoteClient = false;
            legacyOverrideState = -1;
            Volatile.Write(ref activeWorldDir, null);
            Volatile.Write(ref activeWorldKey, null);
            ClearServerProfile();
            LiveConfigDirector.RetargetWorldWatcher(null);
            return;
        }

        bool remote = RemoteProbe();
        isRemoteClient = remote;
        string key = BuildKey(world);
        string dir = Path.Combine(GlobalDir, WorldsFolder, key);
        if (!Directory.Exists(dir))
        {
            // A save that was renamed or copied keeps its uid: reuse the profile folder it already has (otherwise the world would adopt the
            // global templates a second time and silently lose the look it was created with).
            string? sameUid = FindProfileDirByUid(world);
            if (sameUid != null)
            {
                Log?.LogInfo($"[WorldConfigStore] World '{world.m_name}' (uid {world.m_uid}) has no folder '{key}' but '{Path.GetFileName(sameUid)}' belongs to the same world uid (renamed or copied save): using it.");
                dir = sameUid;
                key = Path.GetFileName(sameUid);
            }
        }
        Volatile.Write(ref activeWorldKey, key);
        Volatile.Write(ref activeWorldDir, dir);

        LegacyInfo? legacy = LegacyClassifier(world);
        bool legacyBc = legacy != null && legacy.IsLegacy;

        if (remote)
        {
            // Server-authoritative. The server's files were (or will be) installed with SetServerProfile; keep them.
            profiled = false;
            isLegacyWorld = legacyBc;                      // BC10 runs this world on the client too (it got the settings from the server): BetterWorlds stays out
            designModeState = !legacyBc && serverDesignState == 1;
            legacyOverrideState = serverLegacyState;       // the server decides; -1 (no profile) = the local config value
            if (Directory.Exists(dir)) isolated = ReadMarker(dir)?.Isolated ?? false;
            LiveConfigDirector.RetargetWorldWatcher(Directory.Exists(dir) ? dir : null);
            Log?.LogInfo($"[WorldConfigStore] Remote client in world '{world.m_name}' ({key}): server-synced files only for synced configs.");
            return;
        }

        ClearServerProfile();
        profiled = true;
        bool hasDir = Directory.Exists(dir);
        bool hasDb = HasSaveDbProbe(world);

        if (legacyBc)
        {
            // A Better Continents v11 / v12 world: identity. No template adoption, nothing copied from the global folder; only the marker is written
            // (and BcLegacy, the Lands height-formula toggle that has nothing to do with this, is left alone).
            isLegacyWorld = true;
            isolated = true;
            designModeState = false;
            try
            {
                Directory.CreateDirectory(dir);
                WorldMarker? m0 = hasDir ? ReadMarker(dir) : null;
                if (m0 == null)
                {
                    WriteMarker(dir, new WorldMarker
                    {
                        FormatVersion = 1, WorldName = world.m_name, Uid = world.m_uid,
                        Created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                        Origin = "legacy-bc", Isolated = true, ModVersion = BetterWorldsDirector.Version, DesignMode = false
                    });
                }
                else if (m0.Origin != "legacy-bc" || !m0.Isolated || m0.DesignMode != false)
                {
                    UpdateMarker(m => { m.Origin = "legacy-bc"; m.Isolated = true; m.DesignMode = false; });
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[WorldConfigStore] Could not write the marker of legacy world '{world.m_name}': {ex.Message}");
            }
            legacyOverrideState = -1;
            LiveConfigDirector.RetargetWorldWatcher(Directory.Exists(dir) ? dir : null);
            Log?.LogWarning($"[WorldConfigStore] '{world.m_name}' is a Better Continents world ({legacy}). BetterWorlds worldgen stays identity and design mode is off; the world runs on the Better Continents plugin.");
            return;
        }

        if (!hasDir)
        {
            string origin = hasDb ? "legacy" : "new";
            bool adopt = hasDb ? (adoptIntoLegacy?.Value ?? true) : (adoptIntoNew?.Value ?? true);
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                Log?.LogError($"[WorldConfigStore] Could not create world profile folder '{dir}': {ex.Message}");
            }

            int adopted = adopt ? AdoptCore(origin) : 0;
            isolated = !adopt;
            WriteMarker(dir, new WorldMarker
            {
                FormatVersion = 1,
                WorldName = world.m_name,
                Uid = world.m_uid,
                Created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Origin = origin,
                Isolated = isolated,
                ModVersion = BetterWorldsDirector.Version,
                BcLegacy = BetterWorldsDirector.BC_LegacyConfig
            });
            legacyOverrideState = BetterWorldsDirector.BC_LegacyConfig ? 1 : 0;
            designModeState = !hasDb;               // a NEW world starts in design mode; a world that already has a save (adopted 1.1.0 world) does not
            UpdateMarker(m => m.DesignMode = designModeState);

            if (hasDb)
            {
                Log?.LogWarning(
                    $"[WorldConfigStore] World '{world.m_name}' was created before per-world profiles (BetterWorlds 1.1.0 or earlier). " +
                    (adopt
                        ? $"Adopted the current global templates ({adopted} file(s)) into its own profile folder '{key}' ONCE so it keeps the look it had in 1.1.0. "
                        : "Treating it as vanilla (AdoptTemplatesIntoLegacyWorlds = false). ") +
                    "From now on the world only uses its own profile; changing the global templates will not change it. " +
                    "Open the F7 Studio > Utilities tab for 'Reset world to vanilla' or 'Adopt global templates' (both take effect the next time the world loads)." +
                    (adopt ? AltAdoptionNote(dir) : ""));
            }
            else
            {
                isNewWorld = true;
                Log?.LogInfo(adopt
                    ? $"[WorldConfigStore] New world '{world.m_name}': snapshotted {adopted} global template file(s) into profile '{key}'."
                    : $"[WorldConfigStore] New world '{world.m_name}': starting vanilla (AdoptTemplatesIntoNewWorlds = false), profile '{key}'.");
            }
        }
        else
        {
            WorldMarker? marker = ReadMarker(dir);
            isolated = marker?.Isolated ?? false;
            designModeState = marker?.DesignMode ?? false;
            if (marker != null && marker.DesignMode == null) UpdateMarker(m => m.DesignMode = false);
            if (marker != null && marker.WorldName != world.m_name) UpdateMarker(m => m.WorldName = world.m_name);
            if (marker == null)
            {
                // A folder somebody created by hand (or a pre-marker build): accept it as the profile, add the marker.
                WriteMarker(dir, new WorldMarker
                {
                    FormatVersion = 1, WorldName = world.m_name, Uid = world.m_uid,
                    Created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    Origin = "manual", Isolated = false, ModVersion = BetterWorldsDirector.Version,
                    BcLegacy = BetterWorldsDirector.BC_LegacyConfig, DesignMode = false
                });
                legacyOverrideState = BetterWorldsDirector.BC_LegacyConfig ? 1 : 0;
            }
            else if (marker.BcLegacy.HasValue)
            {
                legacyOverrideState = marker.BcLegacy.Value ? 1 : 0;
            }
            else
            {
                // Profile whose marker has no BcLegacy yet (an early build of this release): freeze whatever the config says now, once.
                bool now = BetterWorldsDirector.BC_LegacyConfig;
                legacyOverrideState = now ? 1 : 0;
                UpdateMarker(m => m.BcLegacy = now);
            }
        }

        LiveConfigDirector.RetargetWorldWatcher(dir);
    }

    internal static void CommitWorld(World? world)
    {
        inWorld = world != null && !world.m_menu;
    }

    internal static void EndWorld(bool keepServerProfile = false)
    {
        activeGeometry = null;
        worldSizeKnown = false;
        // Back to vanilla geometry for the menu. Not when the server's profile is being kept: that is a join whose world is about to begin (and applies its own size right after).
        if (!keepServerProfile) WorldSizeControl.ResetToVanilla("world unloaded");
        inWorld = false;
        allowLiveWorldgenEdits = false;
        isNewWorld = false;
        isRemoteClient = false;
        isolated = false;
        profiled = false;
        isLegacyWorld = false;
        designModeState = false;
        legacyOverrideState = -1;
        Volatile.Write(ref activeWorldDir, null);
        Volatile.Write(ref activeWorldKey, null);
        lock (BlobLock) { WorldBlobRegistry.Clear(); RuntimeRequired.Clear(); }                // blobs and join requirements belong to the world that registered them
        ProfileSync.InvalidatePrepared();
        if (!keepServerProfile) ClearServerProfile();
        LiveConfigDirector.RetargetWorldWatcher(null);
    }

    private static bool WorldHasSaveDb(World world)
    {
        try
        {
            FileHelpers.FileSource src = world.m_fileSource;
            if (world.IsChunkedSave())
            {
                string saveDir = world.GetSaveDirectory(src);
                string db2 = saveDir + "_main." + world.SaveNumber() + ".db2";
                if (FileHelpers.Exists(db2, src)) return true;
                if (src != FileHelpers.FileSource.Cloud && Directory.Exists(saveDir) && Directory.GetFiles(saveDir, "*.db2").Length > 0)
                    return true;
            }
            return FileHelpers.Exists(world.GetDBPath(), src);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not check the save database of '{world.m_name}': {ex.Message}");
            return false;
        }
    }

    internal static string BuildKey(World world)
        => SafeName(world.m_name) + "_" + world.m_uid.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The profile folder this world already has on this machine (its own key, or the folder of the same world uid after a rename or copy), WITHOUT making anything: <see cref="BeginWorld"/> decides a world is new
    /// by the folder's absence, so nothing outside it may create the folder first. Null at the menu, for a world with no folder yet, and on a client of somebody else's server (its files are the server's).
    /// </summary>
    internal static string? ExistingProfileDir(World? world)
    {
        if (world == null || world.m_menu) return null;
        try
        {
            string? active = ActiveWorldDir;
            if (active != null && Directory.Exists(active) && !isRemoteClient)
            {
                string activeKey = Path.GetFileName(active.TrimEnd('/', '\\'));
                if (activeKey == BuildKey(world)) return active;
                WorldMarker? am = ReadMarker(active);
                if (am != null && am.Uid != 0 && am.Uid == world.m_uid) return active;
            }
            string dir = Path.Combine(GlobalDir, WorldsFolder, BuildKey(world));
            if (Directory.Exists(dir)) return dir;
            return FindProfileDirByUid(world);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not look for the profile folder of '{world.m_name}': {ex.Message}");
            return null;
        }
    }

    /// <summary>The marker of a profile folder says it belongs to a Better Continents world that BetterWorlds only stands beside (<c>Origin = legacy-bc</c>).</summary>
    internal static bool IsBetterContinentsProfile(string? dir)
    {
        if (dir == null) return false;
        WorldMarker? m = ReadMarker(dir);
        return m != null && string.Equals(m.Origin, "legacy-bc", StringComparison.Ordinal);
    }

    /// <summary>An existing <c>worlds/&lt;anything&gt;_&lt;uid&gt;</c> folder for this world's uid (most recently used if several), or null.</summary>
    private static string? FindProfileDirByUid(World world)
    {
        if (world.m_uid == 0) return null;
        try
        {
            string root = Path.Combine(GlobalDir, WorldsFolder);
            if (!Directory.Exists(root)) return null;
            string suffix = "_" + world.m_uid.ToString(CultureInfo.InvariantCulture);
            string? best = null;
            DateTime bestTime = DateTime.MinValue;
            int matches = 0;
            foreach (string d in Directory.GetDirectories(root, "*" + suffix))
            {
                string n = Path.GetFileName(d);
                if (n.Length <= suffix.Length || !n.EndsWith(suffix, StringComparison.Ordinal)) continue;
                WorldMarker? m = ReadMarker(d);
                if (m != null && m.Uid != 0 && m.Uid != world.m_uid) continue;
                matches++;
                string marker = Path.Combine(d, MarkerFileName);
                DateTime t = File.Exists(marker) ? File.GetLastWriteTimeUtc(marker) : Directory.GetLastWriteTimeUtc(d);
                if (best == null || t > bestTime) { best = d; bestTime = t; }
            }
            if (matches > 1)
                Log?.LogWarning($"[WorldConfigStore] {matches} profile folders share world uid {world.m_uid}; using '{Path.GetFileName(best)}' (the most recently used).");
            return best;
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not look for an existing profile of uid {world.m_uid}: {ex.Message}");
            return null;
        }
    }

    internal static string SafeName(string? name)
    {
        var sb = new StringBuilder();
        foreach (char c in name ?? "")
        {
            if (sb.Length >= 40) break;
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-')
                sb.Append(c);
            else if (sb.Length > 0 && sb[sb.Length - 1] != '_')
                sb.Append('_');
        }
        string s = sb.ToString().Trim('_');
        return s.Length == 0 ? "world" : s;
    }

    // ------------------------------------------------------------------ marker

    private sealed class WorldMarker
    {
        public int FormatVersion = 1;
        public string WorldName = "";
        public long Uid;
        public string Created = "";
        public string Origin = "";
        public bool Isolated;
        public string ModVersion = "";
        /// <summary>BC Legacy mode frozen for this world (null in markers written before it existed).</summary>
        public bool? BcLegacy;
        /// <summary>Design mode (live worldgen editing with everyone connected): true for new worlds, false for adopted / legacy worlds, null in markers that predate it (= off).</summary>
        public bool? DesignMode;
        /// <summary>Annotation written by the Better Continents upgrade (LegacyContinents); kept across rewrites of this file.</summary>
        public string BcUpgrade = "";
        /// <summary>
        /// The world's world.json as it was when the world was first loaded (null = not recorded yet; <c>{}</c> = the world had none: vanilla size). A world's size is fixed when it is created: a world.json
        /// that is later missing, edited, or dropped into a folder that had none does not change it - this record is what the world keeps.
        /// </summary>
        public JObject? WorldSize;
    }

    private static WorldMarker? ReadMarker(string dir)
    {
        try
        {
            string p = Path.Combine(dir, MarkerFileName);
            if (!File.Exists(p)) return null;
            return BetterJson.TryDeserialize(File.ReadAllText(p), out WorldMarker? m, out _) ? m : null;
        }
        catch
        {
            return null;
        }
    }

    private static void WriteMarker(string dir, WorldMarker marker)
    {
        try
        {
            AtomicWrite(Path.Combine(dir, MarkerFileName), Utf8NoBom.GetBytes(BetterJson.ToJson(marker, true)));
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldConfigStore] Could not write world marker: {ex.Message}");
        }
    }

    private static void UpdateMarker(Action<WorldMarker> edit)
    {
        string? wd = ActiveWorldDir;
        if (wd == null || isRemoteClient) return;
        WorldMarker m = ReadMarker(wd) ?? new WorldMarker { Created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), Origin = "manual", ModVersion = BetterWorldsDirector.Version };
        edit(m);
        WriteMarker(wd, m);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Only plain top-level file names are allowed (no separators, no traversal).</summary>
    private static bool TryNormalize(string? fileName, out string name)
    {
        name = "";
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        string n = fileName!.Trim();
        if (n.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 || n == "." || n == ".." || n.Contains(".."))
        {
            Warn("badname:" + n, $"[WorldConfigStore] Rejected file name '{n}'.");
            return false;
        }
        if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        name = n;
        return true;
    }

    internal static bool IsJunk(string path)
    {
        string n = Path.GetFileName(path);
        if (n.Length == 0) return true;
        string ext = Path.GetExtension(n);
        return ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bak", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".swp", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith("~", StringComparison.Ordinal)
            || n.StartsWith(".", StringComparison.Ordinal)
            || string.Equals(n, MarkerFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static void Warn(string key, string message)
    {
        if (WarnedOnce.TryAdd(key, 0)) Log?.LogWarning(message);
    }
}
