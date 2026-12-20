using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The server's immutable copies of the big files it sends. A map is copied into this content-addressed store (hashing while it is copied) when a profile or a
/// design update is built, and every transfer streams from that copy. So an artist's next brush stroke, which rewrites the live file two seconds later, cannot make a
/// transfer in progress fail or send torn data: the copy it started from does not change. Blobs that a queued or running transfer still needs are held and never evicted.
/// </summary>
internal static class ServedStore
{
    internal static long CapBytes = 1L << 30;
    private static MapCache? store;
    private static readonly Dictionary<string, int> Holds = new(StringComparer.OrdinalIgnoreCase);

    private static string Dir()
    {
        string parent = Path.GetDirectoryName(MapCache.DefaultDirectory.TrimEnd('/', '\\')) ?? MapCache.DefaultDirectory;
        return Path.Combine(parent, "served");
    }

    internal static MapCache Store => store ??= new MapCache(Dir(), () => CapBytes);

    internal static void Reset() { store = null; Holds.Clear(); }

    /// <summary>Copies a file into the store and returns its content hash, size and the copy's path. Null if the file is unreadable, empty or over the blob limit.</summary>
    internal static BlobEntry? Snapshot(string path, string name, string kind, bool affectsWorldgen)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > Xfer.MaxBlobBytes) return null;
            MapCache st = Store;
            string? known = FileHash.Sha256Hex(path);                 // cached by size + time + a look at the content
            if (known != null && st.TryGet(known, fi.Length, out string existing))
                return Entry(name, kind, affectsWorldgen, known, fi.Length, existing);

            Directory.CreateDirectory(st.Directory);
            string tmp = Path.Combine(st.Directory, Guid.NewGuid().ToString("N") + ".tmp");
            string sha;
            long length;
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var hash = SHA256.Create())
            {
                var buffer = new byte[256 * 1024];
                long total = 0;
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hash.TransformBlock(buffer, 0, n, null, 0);
                    dst.Write(buffer, 0, n);
                    total += n;
                    if (total > Xfer.MaxBlobBytes) { dst.Dispose(); try { File.Delete(tmp); } catch { } return null; }
                }
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                sha = FileHash.Hex(hash.Hash!);
                length = total;
                dst.Flush(true);
            }
            if (length <= 0) { try { File.Delete(tmp); } catch { } return null; }
            string part = st.PartPathOf(sha);
            if (File.Exists(part)) File.Delete(part);
            File.Move(tmp, part);
            string snap = st.Commit(sha, length, name, kind);
            return Entry(name, kind, affectsWorldgen, sha, length, snap);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[ServedStore] Could not snapshot '{path}': {ex.Message}");
            return null;
        }
    }

    private static BlobEntry Entry(string name, string kind, bool wg, string sha, long length, string path)
        => new BlobEntry { Name = name, Kind = kind, AffectsWorldgen = wg, Sha = sha, Length = length, Path = path, Immutable = true };

    /// <summary>A transfer needs these blobs: they stay until released. Calls nest.</summary>
    internal static void Hold(IEnumerable<BlobEntry> blobs)
    {
        foreach (BlobEntry b in blobs)
        {
            if (!b.Immutable || b.Path == null) continue;
            Holds[b.Sha] = Holds.TryGetValue(b.Sha, out int n) ? n + 1 : 1;
            Store.MarkInUse(b.Sha);
        }
    }

    internal static void Release(IEnumerable<BlobEntry> blobs)
    {
        foreach (BlobEntry b in blobs)
        {
            if (!b.Immutable || b.Path == null) continue;
            if (!Holds.TryGetValue(b.Sha, out int n)) continue;
            if (n <= 1) { Holds.Remove(b.Sha); Store.Unuse(b.Sha); }
            else Holds[b.Sha] = n - 1;
        }
    }
}
