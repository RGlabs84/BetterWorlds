using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BetterWorlds.Director.Core.AltBiomes;

namespace BetterWorlds.Director.Core;

/// <summary>
/// What the Utilities tab's "Alt biomes" section shows (ALTBIOMES-DESIGN 8.3, P4): whether the engine is installed (or why not), the engine's own summary, the four input files
/// (present, size, synced, SHA-256) and the agreement hashes of the live grid. Plain data and text, so the offline tests can read it without a GUI. Reads only; never writes.
/// </summary>
internal static class AltBiomeStatus
{
    /// <summary>The input files, in the order they are shown: the base map (it can carry alt colours) and the three alt files.</summary>
    internal static readonly string[] Files = ["biomemap.png", "altbiomemap.png", "altbiomemap.txt", "altbiomes.json"];

    /// <summary>The engine's state as the Director knows it: set by <c>BetterWorldsDirector.Awake</c> ("installed", "off: [AltBiomes] Enabled = false", "NOT installed: ...").</summary>
    internal static string EngineState = "not installed yet";

    /// <summary>False when the engine is off or failed to install (the tab colours the line).</summary>
    internal static bool EngineOk;

    /// <summary>The engine's summary lines (the offline tests replace it).</summary>
    internal static Func<IReadOnlyList<string>> SummaryProbe = () => AltBiomeEngine.Summary(false);

    internal sealed class FileRow
    {
        public string Name = "";
        public bool Present;
        public long Bytes;
        public bool Synced;
        public string Where = "";           // "this world", "the templates", "the server's copy"
        public string Sha = "";             // first 12 hex digits, "hashing..." while a big file is being hashed, "" when absent

        public string Text()
        {
            if (!Present) return $"{Name}: absent" + (Synced ? "" : " (not synced)");
            string size = Bytes >= 1048576 ? (Bytes / 1048576.0).ToString("0.0") + " MB" : Bytes >= 1024 ? (Bytes / 1024.0).ToString("0.0") + " KB" : Bytes + " B";
            return $"{Name}: {size} - {Where} - sha256 {Sha}" + (Synced ? " - synced" : " - NOT synced (clients would not get it)");
        }
    }

    // ---- the files

    private static readonly Dictionary<string, (string Stamp, string Sha)> HashCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Hashing = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Lock = new();

    /// <summary>
    /// One row per input file as the active world (or, at the menu, the templates) reads it. <paramref name="waitForHashes"/>: hash a big map now (the tests); the tab passes false and
    /// shows "hashing..." until a worker has finished.
    /// </summary>
    internal static List<FileRow> Rows(bool waitForHashes = false)
    {
        var rows = new List<FileRow>();
        bool remote = WorldConfigStore.IsRemoteClient;
        string where = remote ? "the server's copy" : WorldConfigStore.ActiveWorldDir != null ? "this world" : "the templates";
        foreach (string name in Files)
        {
            var row = new FileRow { Name = name, Where = where, Synced = WorldConfigStore.IsSynced(name) };
            try
            {
                if (WorldConfigStore.IsInlineSyncExtension(name))
                {
                    byte[]? data = WorldConfigStore.ReadBytes(name);
                    if (data != null)
                    {
                        row.Present = true; row.Bytes = data.Length;
                        row.Sha = Short(FileHash.Sha256Hex(data));
                    }
                }
                else
                {
                    string? path = WorldConfigStore.ResolveReadFullPath(name);
                    if (path != null && File.Exists(path))
                    {
                        var fi = new FileInfo(path);
                        row.Present = true; row.Bytes = fi.Length;
                        row.Sha = HashOf(path, fi, waitForHashes);
                    }
                }
            }
            catch (Exception ex)
            {
                row.Sha = "unreadable (" + ex.Message + ")";
            }
            rows.Add(row);
        }
        return rows;
    }

    private static string Short(string hex) => hex.Length > 12 ? hex.Substring(0, 12) : hex;

    private static string HashOf(string path, FileInfo fi, bool wait)
    {
        string stamp = fi.Length + ":" + fi.LastWriteTimeUtc.Ticks;
        lock (Lock)
        {
            if (HashCache.TryGetValue(path, out var c) && c.Stamp == stamp) return c.Sha;
        }
        if (wait) return Store(path, stamp, ComputeHash(path));
        lock (Lock)
        {
            if (!Hashing.Add(path)) return "hashing...";
        }
        Task.Run(() =>
        {
            try { Store(path, stamp, ComputeHash(path)); }
            finally { lock (Lock) Hashing.Remove(path); }
        });
        return "hashing...";
    }

    private static string ComputeHash(string path)
    {
        try
        {
            byte[]? h = FileHash.Sha256(path);
            return h == null ? "unreadable" : Short(FileHash.Hex(h));
        }
        catch (Exception ex) { return "unreadable (" + ex.Message + ")"; }
    }

    private static string Store(string path, string stamp, string sha)
    {
        lock (Lock) HashCache[path] = (stamp, sha);
        return sha;
    }

    /// <summary>
    /// What the engine itself says about being installed, once it says it (<c>AltBiomeEngine.Installed</c> / <c>NotInstalledReason</c>, read by name so the Director builds with or without them): null
    /// while it does not, or when it is installed and the Director's own line already says so.
    /// </summary>
    private static string? EngineSays()
    {
        try
        {
            Type t = typeof(AltBiomeEngine);
            var installed = t.GetProperty("Installed", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null) as bool?;
            if (installed == null) return null;
            string? why = t.GetProperty("NotInstalledReason", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null) as string;
            return installed.Value ? "Engine patches: bound and checked against this game build" : "Engine patches: NOT in use" + (string.IsNullOrEmpty(why) ? "" : " - " + why);
        }
        catch { return null; }
    }

    // ---- the whole section

    /// <summary>The section's lines: the engine's state, its own summary, the files, the hashes of the live grid.</summary>
    internal static List<string> Lines(bool waitForHashes = false)
    {
        var lines = new List<string> { "Engine: " + EngineState };
        string? engineSays = EngineSays();
        if (engineSays != null) lines.Add(engineSays);
        try
        {
            foreach (string s in SummaryProbe()) lines.Add(s);
        }
        catch (Exception ex) { lines.Add("Summary unavailable: " + ex.Message); }
        foreach (FileRow r in Rows(waitForHashes)) lines.Add(r.Text());
        try
        {
            var (grid, assign) = AltBiomeEngine.LastHashes;
            lines.Add(grid == 0 && assign == 0
                ? "Hashes: no alt-biome grid has been built in this session"
                : $"Hashes of the live grid: grid {grid:X8}, assignment {assign:X8} (the same on every machine of a world; compare with the server with bw_altbiomes hash)");
            var (count, area) = AltBiomeEngine.LastChange;
            if (count > 0 && area.HasValue)
                lines.Add($"Last repaint changed the alt biomes of {count} cell(s) between X {area.Value.MinX:0}..{area.Value.MaxX:0} and Z {area.Value.MinZ:0}..{area.Value.MaxZ:0}.");
        }
        catch (Exception ex) { lines.Add("Hashes unavailable: " + ex.Message); }
        return lines;
    }
}
