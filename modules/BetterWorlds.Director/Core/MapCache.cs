using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace BetterWorlds.Director.Core;

/// <summary>SHA-256 of files, streamed and cached by (size, last write time). Used for sync verification, the map cache and the local-copy index.</summary>
internal static class FileHash
{
    // size + last-write time + a cheap look at the content (first and last 16 KiB): a file rewritten within the timestamp's resolution, or by a tool that
    // restores the time, is rehashed instead of trusted
    private static readonly Dictionary<string, (long len, long ticks, byte[] quick, byte[] hash)> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static byte[] Quick(FileStream fs)
    {
        const int N = 16 * 1024;
        using var sha = SHA256.Create();
        var buf = new byte[N];
        fs.Position = 0;
        int n = fs.Read(buf, 0, (int)Math.Min(N, fs.Length));
        sha.TransformBlock(buf, 0, n, null, 0);
        if (fs.Length > N)
        {
            fs.Position = Math.Max(N, fs.Length - N);
            n = fs.Read(buf, 0, N);
            sha.TransformBlock(buf, 0, n, null, 0);
        }
        sha.TransformFinalBlock(BitConverter.GetBytes(fs.Length), 0, 8);
        fs.Position = 0;
        return sha.Hash!;
    }

    private static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    /// <summary>Null if the file is unreadable.</summary>
    internal static byte[]? Sha256(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            (long len, long ticks, byte[] quick, byte[] hash) cached;
            bool have;
            lock (Cache) have = Cache.TryGetValue(path, out cached);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] quick = Quick(fs);
            if (have && cached.len == fi.Length && cached.ticks == fi.LastWriteTimeUtc.Ticks && Same(cached.quick, quick)) return cached.hash;
            byte[] hash;
            using (var sha = SHA256.Create())
                hash = sha.ComputeHash(fs);
            lock (Cache) Cache[path] = (fi.Length, fi.LastWriteTimeUtc.Ticks, quick, hash);
            return hash;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[FileHash] Could not hash '{path}': {ex.Message}");
            return null;
        }
    }

    internal static string? Sha256Hex(string path)
    {
        byte[]? h = Sha256(path);
        return h == null ? null : Hex(h);
    }

    internal static string Hex(byte[] data)
    {
        var sb = new StringBuilder(data.Length * 2);
        foreach (byte b in data) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    internal static string Sha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(data));
    }

    internal static bool IsSha256Hex(string? s)
    {
        if (s == null || s.Length != 64) return false;
        foreach (char c in s)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
        return true;
    }
}

/// <summary>
/// Client-side content-addressed cache of blobs received from servers (maps, settings packages...).
///
///   &lt;dir&gt;/&lt;sha256&gt;.bin    a finished blob, written under a temporary name and moved into place, so a crash never leaves half a file under its id
///   &lt;dir&gt;/&lt;sha256&gt;.&lt;pid&gt;.part   a blob that is still arriving (kept after an interrupted transfer, so the next connection resumes it; per process, so two game
///                              instances downloading the same blob never write into one file)
///   &lt;dir&gt;/&lt;sha256&gt;.use.&lt;pid&gt;    a lease: this process is using the blob, no other instance may evict it
///   &lt;dir&gt;/index.json        name, size and last use of every entry; it is metadata only: the directory is the truth and the index is rebuilt from it when missing
///
/// LRU eviction keeps the total under the cap and never touches a blob that is in use this session (installed as a server's copy, or just stored).
/// Everything here is plain System.IO, so the offline tests drive it against a temp folder.
/// </summary>
internal sealed class MapCache
{
    internal const string BlobExtension = ".bin";
    internal const string PartExtension = ".part";
    internal const string IndexFileName = "index.json";
    private static readonly TimeSpan PartMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan TmpMaxAge = TimeSpan.FromHours(1);
    private static readonly int Pid = ComputePid();
    private static int ComputePid() { try { return System.Diagnostics.Process.GetCurrentProcess().Id; } catch { return 0; } }

    /// <summary>Free bytes on the volume holding a folder (the offline tests replace it).</summary>
    internal static Func<string, long> FreeSpaceProvider = dir =>
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(dir)) ?? dir;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return long.MaxValue; }       // unknown: do not block
    };

    internal static Func<int, bool> PidAlive = pid =>
    {
        try { System.Diagnostics.Process.GetProcessById(pid); return true; }
        catch (ArgumentException) { return false; }
        catch { return true; }                 // cannot tell: assume it is
    };

    /// <summary>Free bytes where the cache lives.</summary>
    public long FreeBytes() => FreeSpaceProvider(Directory);

    private readonly object gate = new();
    private readonly Func<long> capBytes;
    private Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> inUse = new(StringComparer.OrdinalIgnoreCase);
    private bool loaded, dirty;

    internal sealed class Entry
    {
        public long Length;
        public string Name = "";
        public string Kind = "";
        public long LastUsedTicks;
    }

    internal sealed class IndexFile
    {
        public int Version = 1;
        public Dictionary<string, Entry> Entries = new();
    }

    public string Directory { get; }

    public MapCache(string directory, Func<long> capBytes)
    {
        Directory = directory;
        this.capBytes = capBytes;
    }

    // ---- the game's cache folder ---------------------------------------------------------------------------------------------------

    private static string? defaultDir;

    /// <summary>The overridable folder (tests). Default: Valheim's local save data / BetterWorlds / cache, else the BetterWorlds config folder.</summary>
    internal static string DefaultDirectory
    {
        get => defaultDir ??= ComputeDefaultDirectory();
        set => defaultDir = value;
    }

    private static string ComputeDefaultDirectory()
    {
        try
        {
            return Path.Combine(Utils.GetSaveDataPath(FileHelpers.FileSource.Local), "BetterWorlds", "cache");
        }
        catch (Exception)
        {
            return Path.Combine(WorldConfigStore.GlobalDir, "cache");
        }
    }

    // ---- paths ---------------------------------------------------------------------------------------------------------------------

    public string PathOf(string sha) => Path.Combine(Directory, sha + BlobExtension);
    public string PartPathOf(string sha) => Path.Combine(Directory, sha + "." + Pid + PartExtension);
    private string LeasePathOf(string sha) => Path.Combine(Directory, sha + ".use." + Pid);

    /// <summary>Splits "sha.pid.part" / "sha.part" into its parts. pid -1 = the old unnumbered name.</summary>
    private static bool ParsePart(string file, out string sha, out int pid)
    {
        sha = ""; pid = -1;
        string name = Path.GetFileName(file);
        if (!name.EndsWith(PartExtension, StringComparison.OrdinalIgnoreCase)) return false;
        string stem = name.Substring(0, name.Length - PartExtension.Length);
        int dot = stem.IndexOf('.');
        string shaPart = dot < 0 ? stem : stem.Substring(0, dot);
        if (!FileHash.IsSha256Hex(shaPart.ToLowerInvariant())) return false;
        sha = shaPart.ToLowerInvariant();
        if (dot >= 0 && !int.TryParse(stem.Substring(dot + 1), out pid)) return false;
        return true;
    }

    /// <summary>The parts another running instance is writing right now are none of our business; ours and orphans (dead process, old names) are.</summary>
    private bool IsUsablePart(int pid) => pid == Pid || pid < 0 || !PidAlive(pid);

    // ---- loading -------------------------------------------------------------------------------------------------------------------

    private void EnsureLoaded()
    {
        if (loaded) return;
        loaded = true;
        var map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string idx = Path.Combine(Directory, IndexFileName);
            if (File.Exists(idx))
            {
                var parsed = JsonConvert.DeserializeObject<IndexFile>(File.ReadAllText(idx));
                if (parsed?.Entries != null)
                    foreach (var kv in parsed.Entries)
                        if (kv.Value != null && FileHash.IsSha256Hex(kv.Key)) map[kv.Key] = kv.Value;
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[MapCache] The cache index could not be read ({ex.Message}); rebuilding it from the folder.");
        }

        // The directory is the truth: drop index entries without a file, adopt files without an entry.
        try
        {
            if (System.IO.Directory.Exists(Directory))
            {
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in System.IO.Directory.GetFiles(Directory, "*" + BlobExtension))
                {
                    string sha = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    if (!FileHash.IsSha256Hex(sha)) continue;
                    var fi = new FileInfo(f);
                    present.Add(sha);
                    if (!map.TryGetValue(sha, out Entry? e)) map[sha] = new Entry { Length = fi.Length, LastUsedTicks = fi.LastWriteTimeUtc.Ticks };
                    else if (e.Length != fi.Length) { e.Length = fi.Length; }
                }
                foreach (string sha in map.Keys.Where(k => !present.Contains(k)).ToList()) map.Remove(sha);

                // abandoned partial downloads
                foreach (string f in System.IO.Directory.GetFiles(Directory, "*" + PartExtension))
                {
                    try
                    {
                        if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > PartMaxAge) File.Delete(f);
                    }
                    catch { /* best effort */ }
                }
                foreach (string f in System.IO.Directory.GetFiles(Directory, "*.tmp"))
                {
                    // only old ones: a fresh one may be another instance's index being written right now
                    try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TmpMaxAge) File.Delete(f); } catch { /* best effort */ }
                }
                foreach (string f in System.IO.Directory.GetFiles(Directory, "*.use.*"))
                {
                    // leases of processes that are gone
                    try
                    {
                        string ext = Path.GetExtension(f).TrimStart('.');
                        if (int.TryParse(ext, out int lp) && lp != Pid && !PidAlive(lp)) File.Delete(f);
                    }
                    catch { /* best effort */ }
                }
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[MapCache] Could not scan the cache folder '{Directory}': {ex.Message}");
        }
        entries = map;
    }

    // ---- queries -------------------------------------------------------------------------------------------------------------------

    /// <summary>The hashes of every finished blob (the list the hello carries).</summary>
    public List<string> Hashes()
    {
        lock (gate)
        {
            EnsureLoaded();
            return entries.Keys.ToList();
        }
    }

    /// <summary>Partially received blobs as (sha, bytes held), for the hello (resume): the largest usable part of each blob.</summary>
    public List<(string sha, long bytes)> Partials()
    {
        var best = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        lock (gate)
        {
            EnsureLoaded();
            try
            {
                if (!System.IO.Directory.Exists(Directory)) return new List<(string, long)>();
                foreach (string f in System.IO.Directory.GetFiles(Directory, "*" + PartExtension))
                {
                    if (!ParsePart(f, out string sha, out int pid) || !IsUsablePart(pid) || entries.ContainsKey(sha)) continue;
                    long len = new FileInfo(f).Length;
                    if (len > 0 && (!best.TryGetValue(sha, out long cur) || len > cur)) best[sha] = len;
                }
            }
            catch { /* best effort */ }
        }
        return best.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>
    /// For a resumed download: makes the largest usable part of <paramref name="sha"/> this process' own part file (an orphan of a dead process is moved over)
    /// and returns its path and length. Null if there is none.
    /// </summary>
    public string? AdoptPart(string sha, out long length)
    {
        length = 0;
        lock (gate)
        {
            try
            {
                string own = PartPathOf(sha);
                string? bestPath = null;
                long bestLen = -1;
                if (System.IO.Directory.Exists(Directory))
                    foreach (string f in System.IO.Directory.GetFiles(Directory, sha + "*" + PartExtension))
                    {
                        if (!ParsePart(f, out string s2, out int pid) || !string.Equals(s2, sha, StringComparison.OrdinalIgnoreCase) || !IsUsablePart(pid)) continue;
                        long len = new FileInfo(f).Length;
                        if (len > bestLen) { bestLen = len; bestPath = f; }
                    }
                if (bestPath == null || bestLen <= 0) return null;
                if (!string.Equals(Path.GetFullPath(bestPath), Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(own)) File.Delete(own);
                    File.Move(bestPath, own);
                }
                length = bestLen;
                return own;
            }
            catch { return null; }
        }
    }

    /// <summary>All partly received bytes (every process' parts that are still around).</summary>
    public long PartBytes()
    {
        long total = 0;
        try
        {
            if (System.IO.Directory.Exists(Directory))
                foreach (string f in System.IO.Directory.GetFiles(Directory, "*" + PartExtension)) total += new FileInfo(f).Length;
        }
        catch { /* best effort */ }
        return total;
    }

    public long TotalBytes()
    {
        lock (gate)
        {
            EnsureLoaded();
            return entries.Values.Sum(e => e.Length);
        }
    }

    public bool Contains(string sha)
    {
        lock (gate)
        {
            EnsureLoaded();
            return entries.ContainsKey(sha);
        }
    }

    /// <summary>The path of a finished blob if it is here with the expected size (its use is noted). The content is not re-hashed here.</summary>
    public bool TryGet(string sha, long expectedLength, out string path)
    {
        path = PathOf(sha);
        lock (gate)
        {
            EnsureLoaded();
            if (!entries.TryGetValue(sha, out Entry? e)) return false;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length != e.Length || (expectedLength >= 0 && fi.Length != expectedLength))
                {
                    if (!fi.Exists || fi.Length != e.Length) { entries.Remove(sha); dirty = true; }
                    return false;
                }
            }
            catch { return false; }
            e.LastUsedTicks = DateTime.UtcNow.Ticks;
            dirty = true;
            return true;
        }
    }

    // ---- use tracking --------------------------------------------------------------------------------------------------------------

    /// <summary>The blob is used by this session: it is never evicted, and a lease file tells other game instances sharing this folder.</summary>
    public void MarkInUse(string sha)
    {
        lock (gate)
        {
            inUse.Add(sha);
            try { if (System.IO.Directory.Exists(Directory)) File.WriteAllBytes(LeasePathOf(sha), Array.Empty<byte>()); } catch { /* best effort */ }
        }
    }

    public void ClearInUse()
    {
        lock (gate)
        {
            foreach (string sha in inUse) { try { File.Delete(LeasePathOf(sha)); } catch { /* best effort */ } }
            inUse.Clear();
        }
    }

    /// <summary>The blob is no longer needed by this session (it can be evicted again).</summary>
    public void Unuse(string sha)
    {
        lock (gate)
        {
            if (inUse.Remove(sha)) { try { File.Delete(LeasePathOf(sha)); } catch { /* best effort */ } }
        }
    }

    /// <summary>Another running game instance holds a lease on the blob.</summary>
    private bool HasForeignLease(string sha)
    {
        try
        {
            foreach (string f in System.IO.Directory.GetFiles(Directory, sha + ".use.*"))
                if (int.TryParse(Path.GetExtension(f).TrimStart('.'), out int pid) && pid != Pid && PidAlive(pid)) return true;
        }
        catch { /* assume none */ }
        return false;
    }

    // ---- writing -------------------------------------------------------------------------------------------------------------------

    /// <summary>Moves a finished part file into place under its hash (the part must have the announced length). The blob is in use from now on.</summary>
    public string Commit(string sha, long length, string name, string kind)
    {
        lock (gate)
        {
            EnsureLoaded();
            string part = PartPathOf(sha);
            var fi = new FileInfo(part);
            if (!fi.Exists || fi.Length != length) throw new IOException($"the received file has {(fi.Exists ? fi.Length : 0)} bytes, expected {length}");
            string dest = PathOf(sha);
            if (File.Exists(dest) && new FileInfo(dest).Length == length)
            {
                // another instance finished the same blob first: keep it (it may be in use), drop ours
                File.Delete(part);
            }
            else
            {
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
            }
            entries[sha] = new Entry { Length = length, Name = name, Kind = kind, LastUsedTicks = DateTime.UtcNow.Ticks };
            inUse.Add(sha);
            dirty = true;
            EvictLocked(sha);
            SaveIndexLocked();
            return dest;
        }
    }

    /// <summary>Stores bytes made on this machine (a remote admin's own edit) as a cached blob and returns its path. The blob is in use from now on.</summary>
    public string StoreBytes(string name, string kind, byte[] data)
    {
        string sha = FileHash.Sha256Hex(data);
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllBytes(PartPathOf(sha), data);
        return Commit(sha, data.Length, name, kind);
    }

    /// <summary>
    /// Moves a file that was already verified to hold <paramref name="sha"/> (a <c>bw_cache import</c>, <see cref="WorldCacheFile"/>) into place under its hash. Not in use: it is the newest entry, so
    /// eviction takes it last; a blob that is here already keeps its copy and the file is dropped. Returns the blob's path.
    /// </summary>
    public string Adopt(string sha, long length, string name, string kind, string verifiedPath)
    {
        lock (gate)
        {
            EnsureLoaded();
            var fi = new FileInfo(verifiedPath);
            if (!fi.Exists || fi.Length != length) throw new IOException($"the imported file has {(fi.Exists ? fi.Length : 0)} bytes, expected {length}");
            string dest = PathOf(sha);
            if (File.Exists(dest) && new FileInfo(dest).Length == length)
                File.Delete(verifiedPath);
            else
            {
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(verifiedPath, dest);
            }
            entries[sha] = new Entry { Length = length, Name = name, Kind = kind, LastUsedTicks = DateTime.UtcNow.Ticks };
            dirty = true;
            EvictLocked(sha);
            SaveIndexLocked();
            return dest;
        }
    }

    /// <summary>The blobs this session uses (installed from the cache or received), with the name, kind and size the index has for each (<c>bw_cache export</c> on a client).</summary>
    public List<(string Sha, string Name, string Kind, long Length)> InUseEntries()
    {
        lock (gate)
        {
            EnsureLoaded();
            var list = new List<(string, string, string, long)>();
            foreach (string sha in inUse)
                if (entries.TryGetValue(sha, out Entry? e)) list.Add((sha, e.Name, e.Kind, e.Length));
            return list;
        }
    }

    /// <summary>Every finished blob with the index's facts, most recently used first (<c>bw_cache list</c>).</summary>
    public List<(string Sha, string Name, string Kind, long Length, DateTime LastUsedUtc)> List()
    {
        lock (gate)
        {
            EnsureLoaded();
            return entries.OrderByDescending(kv => kv.Value.LastUsedTicks)
                .Select(kv => (kv.Key, kv.Value.Name, kv.Value.Kind, kv.Value.Length, new DateTime(Math.Max(0L, Math.Min(kv.Value.LastUsedTicks, DateTime.MaxValue.Ticks)), DateTimeKind.Utc)))
                .ToList();
        }
    }

    /// <summary>The cap the cache keeps itself under, in bytes.</summary>
    public long CapBytes => Math.Max(0, capBytes());

    /// <summary>Removes a finished blob (it failed verification, or the user cleared it).</summary>
    public void Delete(string sha)
    {
        lock (gate)
        {
            EnsureLoaded();
            try { File.Delete(PathOf(sha)); } catch { /* best effort */ }
            if (entries.Remove(sha)) dirty = true;
        }
    }

    public void DeletePart(string sha)
    {
        try { File.Delete(PartPathOf(sha)); } catch { /* best effort */ }
    }

    public void Flush()
    {
        lock (gate)
        {
            if (dirty) SaveIndexLocked();
        }
    }

    // ---- eviction ------------------------------------------------------------------------------------------------------------------

    /// <summary>Deletes least recently used blobs until the cache fits its cap; blobs in use (and <paramref name="keep"/>) stay. Returns the evicted hashes.</summary>
    public List<string> Evict(string? keep = null)
    {
        lock (gate)
        {
            EnsureLoaded();
            var evicted = EvictLocked(keep);
            if (evicted.Count > 0) SaveIndexLocked();
            return evicted;
        }
    }

    private List<string> EvictLocked(string? keep)
    {
        var evicted = new List<string>();
        long cap = Math.Max(0, capBytes());
        long total = entries.Values.Sum(e => e.Length);
        // partly received files count against the cap too: orphans (dead process, oldest first) go before any finished blob
        long parts = PartBytes();
        if (total + parts > cap && parts > 0)
        {
            try
            {
                foreach (string f in System.IO.Directory.GetFiles(Directory, "*" + PartExtension).OrderBy(x => File.GetLastWriteTimeUtc(x)))
                {
                    if (total + parts <= cap) break;
                    if (!ParsePart(f, out _, out int pid) || pid == Pid || !IsUsablePart(pid)) continue;
                    long len = new FileInfo(f).Length;
                    try { File.Delete(f); parts -= len; } catch { /* in use */ }
                }
            }
            catch { /* best effort */ }
        }
        total += Math.Max(0, parts);
        if (total <= cap) return evicted;
        foreach (var kv in entries.OrderBy(k => k.Value.LastUsedTicks).ToList())
        {
            if (total <= cap) break;
            if (inUse.Contains(kv.Key) || string.Equals(kv.Key, keep, StringComparison.OrdinalIgnoreCase) || HasForeignLease(kv.Key)) continue;
            try { File.Delete(PathOf(kv.Key)); }
            catch { continue; }                       // locked (another instance reading it): leave it
            total -= kv.Value.Length;
            entries.Remove(kv.Key);
            evicted.Add(kv.Key);
            dirty = true;
        }
        if (total > cap)
            BetterWorldsDirector.Log?.LogInfo($"[MapCache] The cache is {total / (1024 * 1024)} MiB, over its {cap / (1024 * 1024)} MiB cap, but everything left is in use.");
        else if (evicted.Count > 0)
            BetterWorldsDirector.Log?.LogInfo($"[MapCache] Evicted {evicted.Count} least recently used blob(s) to stay under {cap / (1024 * 1024)} MiB.");
        return evicted;
    }

    private void SaveIndexLocked()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var file = new IndexFile { Entries = new Dictionary<string, Entry>(entries) };
            string path = Path.Combine(Directory, IndexFileName);
            string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(file, Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            dirty = false;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[MapCache] Could not write the cache index: {ex.Message}");
        }
    }
}
