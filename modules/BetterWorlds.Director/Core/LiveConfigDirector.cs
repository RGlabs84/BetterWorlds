using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// File system watching for live config edits (global templates and the active world profile), plus host / client role helpers.
/// Multiplayer config sync lives in <see cref="ProfileSync"/>; there is no live re-broadcast of config to connected clients.
/// </summary>
public static class LiveConfigDirector
{
    private static ManualLogSource? Log => BetterWorldsDirector.Log;

    private static FileSystemWatcher? configWatcher;      // GlobalDir
    private static FileSystemWatcher? worldWatcher;       // ActiveWorldDir
    private static string? worldWatcherDir;
    private static readonly object WatcherLock = new();
    private static DateTime startupGraceUntilUtc = DateTime.MinValue;
    private static readonly ConcurrentDictionary<string, DateTime> PendingFileEvents = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A write this process made itself. With <see cref="Hash"/> the watcher drops an event only while the file on disk is exactly what we wrote, so a real
    /// external edit made right after our own write is never swallowed. Without it (deletes / moves, where there is no content) it falls back to a short window.
    /// </summary>
    private sealed class SelfWrite
    {
        public byte[]? Hash;
        public long Length;
        public DateTime UntilUtc;
        public long VerifiedTicks = -1;      // last-write time of the file the hash was last verified against (skips re-hashing for the burst of events one write raises)
        public long VerifiedLength = -1;
    }

    private static readonly ConcurrentDictionary<string, SelfWrite> SelfWrites = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True if this game instance is a remote client connected to a server.</summary>
    public static bool IsClient => ZNet.instance != null && !ZNet.instance.IsServer();

    /// <summary>True if this machine has server authority over the world.</summary>
    public static bool HasAuthority => ZNet.instance == null || ZNet.instance.IsServer();

    public static void Initialize(ConfigFile config, string watchDirectory)
    {
        startupGraceUntilUtc = DateTime.UtcNow.AddSeconds(3.0);
        StartFileWatcher(string.IsNullOrEmpty(watchDirectory) ? WorldConfigStore.GlobalDir : watchDirectory);
    }

    /// <summary>Plugin shutdown: stop and dispose both file watchers.</summary>
    internal static void Shutdown()
    {
        lock (WatcherLock)
        {
            configWatcher?.Dispose();
            configWatcher = null;
            worldWatcher?.Dispose();
            worldWatcher = null;
            worldWatcherDir = null;
        }
    }

    /// <summary>
    /// Marks a file path as being changed by an in-game module so the FileSystemWatcher ignores the self-write. Use the overload with the contents when
    /// the file is written; this one (no content to compare, e.g. a delete or move) only suppresses for two seconds.
    /// </summary>
    public static void RecordSelfWrite(string fullPath)
    {
        if (string.IsNullOrEmpty(fullPath)) return;
        try
        {
            SelfWrites[Path.GetFullPath(fullPath)] = new SelfWrite { UntilUtc = DateTime.UtcNow.AddSeconds(2.0) };
        }
        catch
        {
            // Ignore invalid paths
        }
    }

    /// <summary>Marks a write of exactly <paramref name="contents"/> to <paramref name="fullPath"/>: watcher events are dropped only while the file still holds those bytes.</summary>
    public static void RecordSelfWrite(string fullPath, byte[] contents)
    {
        if (string.IsNullOrEmpty(fullPath)) return;
        if (contents == null) { RecordSelfWrite(fullPath); return; }
        try
        {
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(contents);
            SelfWrites[Path.GetFullPath(fullPath)] = new SelfWrite { Hash = hash, Length = contents.Length, UntilUtc = DateTime.UtcNow.AddSeconds(30.0) };
        }
        catch
        {
            RecordSelfWrite(fullPath);
        }
    }

    /// <summary>True if this watcher event is the echo of our own write (see <see cref="SelfWrite"/>).</summary>
    private static bool IsSelfWriteEcho(string normalizedPath, DateTime nowUtc)
    {
        if (!SelfWrites.TryGetValue(normalizedPath, out SelfWrite? sw)) return false;
        if (sw.Hash == null) return nowUtc < sw.UntilUtc;           // delete / move: time is all we have
        if (nowUtc >= sw.UntilUtc) { SelfWrites.TryRemove(normalizedPath, out _); return false; }
        try
        {
            var fi = new FileInfo(normalizedPath);
            if (!fi.Exists) return true;                            // the echo of a removal / replace in progress
            if (fi.Length != sw.Length) { SelfWrites.TryRemove(normalizedPath, out _); return false; }
            if (fi.LastWriteTimeUtc.Ticks == sw.VerifiedTicks && fi.Length == sw.VerifiedLength) return true;
            byte[] hash;
            using (var fs = new FileStream(normalizedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sha = SHA256.Create())
                hash = sha.ComputeHash(fs);
            bool same = hash.Length == sw.Hash.Length;
            for (int i = 0; same && i < hash.Length; i++) same = hash[i] == sw.Hash[i];
            if (same) { sw.VerifiedTicks = fi.LastWriteTimeUtc.Ticks; sw.VerifiedLength = fi.Length; return true; }
            SelfWrites.TryRemove(normalizedPath, out _);            // somebody else wrote different bytes: a real edit
            return false;
        }
        catch (IOException)
        {
            return nowUtc < sw.UntilUtc;                            // still being written / locked: our own write is the likely cause
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Drains queued FileSystemWatcher events on the Unity main thread.
    /// </summary>
    public static void ProcessPendingMainThreadEvents()
    {
        if (SelfWrites.Count > 64)
        {
            DateTime cutoff = DateTime.UtcNow;
            foreach (var kv in SelfWrites.ToArray())
                if (kv.Value.UntilUtc < cutoff) SelfWrites.TryRemove(kv.Key, out _);
        }
        if (PendingFileEvents.IsEmpty) return;

        DateTime now = DateTime.UtcNow;
        foreach (var kvp in PendingFileEvents.ToArray())
        {
            // Wait 150ms after the last write event for this file so partial writes settle
            if ((now - kvp.Value).TotalMilliseconds < 150) continue;

            if (PendingFileEvents.TryRemove(kvp.Key, out _))
            {
                if (!File.Exists(kvp.Key)) continue;
                // Skip events that cannot change what ReadText returns (global copy shadowed by the world's frozen profile, server-synced file on a client...).
                if (!WorldConfigStore.IsEffectivePath(kvp.Key)) continue;
                Log?.LogInfo($"[LiveConfigDirector] Detected disk change: {Path.GetFileName(kvp.Key)}");
                ModuleRegistry.DispatchExternalFileChanged(kvp.Key);
                string changed = Path.GetFileName(kvp.Key);
                ProfileSync.NotifyWritten(changed);      // hosts push edited runtime files to connected players
                // An edit made outside the game (a text editor, the web studio) to a worldgen input in design mode: push it and rebuild, but do not
                // regenerate objects (nobody said which area changed; the studio / console do that on purpose).
                if (DesignMode.CanEdit && !WorldConfigStore.IsRemoteClient && WorldConfigStore.IsSynced(changed) && (WorldConfigStore.IsWorldgenFile(changed) || !WorldConfigStore.IsInlineSyncExtension(changed)))
                    DesignMode.Notify("file watcher", new[] { changed }, (WorldRect?)null, regenerate: false);
            }
        }
    }

    private static void StartFileWatcher(string directory)
    {
        lock (WatcherLock)
        {
            configWatcher?.Dispose();
            configWatcher = CreateWatcher(directory);
            if (configWatcher != null)
                Log?.LogInfo($"[LiveConfigDirector] Watching global templates for live edits: {directory}");
        }
    }

    /// <summary>Point the second watcher at the active world's profile folder (null = stop). Called by <see cref="WorldConfigStore"/> on world init / unload.</summary>
    internal static void RetargetWorldWatcher(string? directory)
    {
        lock (WatcherLock)
        {
            if (string.Equals(worldWatcherDir, directory, StringComparison.OrdinalIgnoreCase) && (directory == null || worldWatcher != null))
                return;
            worldWatcher?.Dispose();
            worldWatcher = null;
            worldWatcherDir = directory;
            if (directory != null && Directory.Exists(directory))
            {
                worldWatcher = CreateWatcher(directory);
                if (worldWatcher != null) Log?.LogInfo($"[LiveConfigDirector] Watching world profile for live edits: {directory}");
            }
        }
    }

    /// <summary>The world profile folder may be created lazily (first write); start watching it then.</summary>
    internal static void EnsureWorldWatcher()
    {
        string? dir = WorldConfigStore.ActiveWorldDir;
        if (dir == null) return;
        lock (WatcherLock)
        {
            if (worldWatcher != null && string.Equals(worldWatcherDir, dir, StringComparison.OrdinalIgnoreCase)) return;
        }
        // The folder may not exist yet at this point (called right after CreateDirectory by the writer, which is fine).
        RetargetWorldWatcher(dir);
    }

    private static FileSystemWatcher? CreateWatcher(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return null;
            var w = new FileSystemWatcher(directory)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                Filter = "*.*",
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024
            };
            w.Changed += OnFileChanged;
            w.Created += OnFileChanged;
            // Editors that save atomically (write temp file, rename over the original) only raise Renamed for the real file name.
            w.Renamed += OnFileRenamed;
            w.EnableRaisingEvents = true;
            return w;
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[LiveConfigDirector] Failed to start file watcher on '{directory}': {ex.Message}");
            return null;
        }
    }

    private static void OnFileRenamed(object sender, RenamedEventArgs e) => OnFileChanged(sender, e);

    private static void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        DateTime now = DateTime.UtcNow;
        if (now < startupGraceUntilUtc) return;

        try
        {
            if (WorldConfigStore.IsJunk(e.FullPath)) return;   // *.tmp / *.bak / editor swap files / the world marker
            string normalized = Path.GetFullPath(e.FullPath);
            if (IsSelfWriteEcho(normalized, now)) return;
            PendingFileEvents[normalized] = now;
        }
        catch
        {
            // Ignore transient IO paths
        }
    }
}
