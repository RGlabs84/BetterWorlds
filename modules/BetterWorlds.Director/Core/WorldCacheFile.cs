// Derived from Better Continents 10 (LGPL-2.1, by Wubarrk): WorldCacheShare.cs (bc_cache): a file that pre-seeds a client's cache of a big world, the seed folder and the startup scan.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace BetterWorlds.Director.Core;

/// <summary>
/// <c>.bwworld</c>: the blobs a world sends a joining player (its maps and module blobs), in one file a server owner or a modpack hands out, so a player who imports it downloads nothing when they join
/// (matrix 6.5; Better Continents' <c>.bcworld</c>). Imported into the client's <see cref="MapCache"/>, whose ids are the blobs' SHA-256: the server's hello answer then says "load it from your cache" for
/// every one of them. Plain System.IO, so the offline tests drive it against a temp folder.
/// <code>
///   "BWWORLD\n"                         8 bytes
///   int32 little-endian                  the length of the header
///   header                               UTF-8 JSON: { "Format", "Version": 1, "World", "Seed", "BetterWorlds", "Created", "Blobs": [ { "Name", "Kind", "Sha256", "Length" } ] }
///   the blobs' bytes                     in the header's order, nothing between them
/// </code>
/// An import checks the whole layout first, then streams each blob into the cache folder while hashing it; a blob whose SHA-256 is not the one the header names is refused and nothing of it is kept.
/// It never touches a world's profile files: it only ever adds to the cache, and never replaces a blob that is there already.
/// <para>
/// Better Continents' <c>.bcworld</c> is not accepted: it is one Better Continents settings package (the whole world in Better Continents' own serialization, cached under that package's hash), while a
/// BetterWorlds server sends each map as its own blob under the map's hash. Nothing in a <c>.bcworld</c> is a blob a BetterWorlds server asks for, so an import says so instead.
/// </para>
/// </summary>
internal static class WorldCacheFile
{
    internal const string Extension = ".bwworld";
    internal const string BcExtension = ".bcworld";
    internal const int FormatVersion = 1;
    internal const string FormatName = "BetterWorlds world cache";
    internal static readonly byte[] Magic = Encoding.ASCII.GetBytes("BWWORLD\n");
    /// <summary>A header this large is no header (4096 blobs of a few hundred characters each fit in well under 2 MiB).</summary>
    internal const int MaxHeaderBytes = 4 * 1024 * 1024;
    internal const int MaxNameLength = 256;
    internal const int MaxKindLength = 32;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>One blob: what the header says about it, and (export only) where its bytes are.</summary>
    internal sealed class Blob
    {
        public string Name = "";
        public string Kind = "file";
        public string Sha256 = "";
        public long Length;
        [JsonIgnore] public string? Path;
        [JsonIgnore] public byte[]? Bytes;
    }

    internal sealed class Header
    {
        public string Format = FormatName;
        public int Version = FormatVersion;
        public string World = "";
        public string Seed = "";
        public string BetterWorlds = "";
        public string Created = "";
        public List<Blob> Blobs = new();
    }

    internal sealed class ExportResult
    {
        public string FilePath = "";
        public string SidecarPath = "";
        public string Id = "";
        public long Size;
        public int BlobCount;
    }

    /// <summary>What an import did with one file. <see cref="Error"/>: the file was refused as a whole (nothing imported).</summary>
    internal sealed class ImportOutcome
    {
        public string FilePath = "";
        public string World = "";
        public int Imported, Present;
        /// <summary>Blobs of this file the cache no longer holds after the import: its size cap (<c>[Multiplayer] MapCacheMaxMB</c>) pushed them out again.</summary>
        public int EvictedAgain;
        public long ImportedBytes;
        public readonly List<string> Refused = new();
        public string? Error;

        public bool Ok => Error == null && Refused.Count == 0 && EvictedAgain == 0;

        /// <summary>One line for <c>bw_cache import</c> and the seed scan's log.</summary>
        public string Describe()
        {
            string name = System.IO.Path.GetFileName(FilePath);
            if (Error != null) return $"{name}: refused ({Error})";
            string text = $"{name}: world '{World}', {Imported} blob(s) imported ({Xfer.Mb(ImportedBytes)} MB), {Present} already in the cache";
            if (EvictedAgain > 0) text += $"; {EvictedAgain} of them did not fit under the cache's size cap ([Multiplayer] MapCacheMaxMB) and were dropped again: raise it and import again";
            return Refused.Count == 0 ? text : text + $", {Refused.Count} REFUSED (the SHA-256 of its bytes is not the one the file names: {string.Join(", ", Refused)})";
        }
    }

    // ---- ids ------------------------------------------------------------------------------------------------------------------------

    /// <summary>The file's id: the first 12 hex digits of the SHA-256 of its blobs' "sha length" lines, sorted. The same blobs give the same id, in any order.</summary>
    internal static string IdOf(IEnumerable<Blob> blobs)
    {
        var lines = blobs.Select(b => b.Sha256.ToLowerInvariant() + " " + b.Length.ToString(CultureInfo.InvariantCulture)).Distinct().OrderBy(s => s, StringComparer.Ordinal);
        return FileHash.Sha256Hex(Encoding.ASCII.GetBytes(string.Join("\n", lines))).Substring(0, 12);
    }

    /// <summary>A file name made of a world's name (the characters a file name cannot hold become '_').</summary>
    internal static string SafeFileName(string? name)
    {
        char[] bad = System.IO.Path.GetInvalidFileNameChars();
        string s = new string((name ?? "").Select(c => bad.Contains(c) || c == '/' || c == '\\' || c == ':' ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "world" : s;
    }

    // ---- export -------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Writes "&lt;world&gt;-&lt;id&gt;.bwworld" and a "&lt;same&gt;.txt" for whoever receives it into <paramref name="outputDir"/>. Every blob must carry its SHA-256 and length; the bytes are hashed again
    /// while they are written, and a blob that changed since it was hashed fails the export (no file is left behind). Throws on failure.
    /// </summary>
    internal static ExportResult Write(string outputDir, string worldName, string seedName, string version, IReadOnlyList<Blob> blobs, DateTime now)
    {
        if (blobs.Count == 0) throw new InvalidOperationException("the world has no maps or blobs to put in the file");
        foreach (Blob b in blobs)
        {
            if (!FileHash.IsSha256Hex(b.Sha256)) throw new InvalidOperationException($"{b.Name} has no SHA-256");
            if (b.Length <= 0 || b.Length > Xfer.MaxBlobBytes) throw new InvalidOperationException($"{b.Name} is {Xfer.Mb(b.Length)} MB; a blob is 1 byte to {Xfer.MaxBlobBytes / 1048576} MB");
            if (b.Path == null && b.Bytes == null) throw new InvalidOperationException($"{b.Name} has no bytes");
        }
        var header = new Header
        {
            World = worldName ?? "",
            Seed = seedName ?? "",
            BetterWorlds = version ?? "",
            Created = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Blobs = blobs.Select(b => new Blob { Name = b.Name, Kind = b.Kind, Sha256 = b.Sha256.ToLowerInvariant(), Length = b.Length }).ToList(),
        };
        string id = IdOf(header.Blobs);
        string baseName = $"{SafeFileName(worldName)}-{id}";
        Directory.CreateDirectory(outputDir);
        string filePath = System.IO.Path.Combine(outputDir, baseName + Extension);
        string sidecarPath = System.IO.Path.Combine(outputDir, baseName + ".txt");
        string tmp = filePath + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
        byte[] json = Utf8NoBom.GetBytes(JsonConvert.SerializeObject(header, Formatting.Indented));
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(Magic, 0, Magic.Length);
                fs.Write(BitConverter.GetBytes(json.Length), 0, 4);       // (little-endian on every machine the game runs on)
                fs.Write(json, 0, json.Length);
                var buffer = new byte[256 * 1024];
                foreach (Blob b in blobs)
                {
                    using var sha = SHA256.Create();
                    long written = 0;
                    using (Stream src = b.Bytes != null ? new MemoryStream(b.Bytes, false) : new FileStream(b.Path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        int n;
                        while (written < b.Length && (n = src.Read(buffer, 0, (int)Math.Min(buffer.Length, b.Length - written))) > 0)
                        {
                            sha.TransformBlock(buffer, 0, n, null, 0);
                            fs.Write(buffer, 0, n);
                            written += n;
                        }
                        if (written != b.Length || src.ReadByte() >= 0)
                            throw new IOException($"{b.Name} changed while it was exported (its size is not {b.Length} bytes any more); try again");
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    if (!string.Equals(FileHash.Hex(sha.Hash!), b.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"{b.Name} changed while it was exported (its SHA-256 is not the one it was announced with); try again");
                }
                fs.Flush(true);
            }
            if (File.Exists(filePath)) File.Delete(filePath);
            File.Move(tmp, filePath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
        long size = new FileInfo(filePath).Length;
        File.WriteAllText(sidecarPath, Sidecar(header, id, size), Utf8NoBom);
        return new ExportResult { FilePath = filePath, SidecarPath = sidecarPath, Id = id, Size = size, BlobCount = blobs.Count };
    }

    private static string Sidecar(Header h, string id, long size)
    {
        var lines = new List<string>
        {
            $"BetterWorlds world cache: {h.World}",
            $"Seed: {h.Seed}",
            $"BetterWorlds version: {h.BetterWorlds}",
            $"Id: {id}",
            $"Size: {size} bytes ({h.Blobs.Count} map(s) and blob(s), {Xfer.Mb(h.Blobs.Sum(b => b.Length))} MB)",
            $"Date: {h.Created}",
            "",
            $"Player: before you join \"{h.World}\", drop this file into BepInEx/config/BetterWorlds/seed/ (it is imported the next time the game starts),",
            "or run 'bw_cache import <path to this file>' once in the game's console (F5). Either way the world's maps come from your own disk instead of the server.",
            "The file only adds to BetterWorlds' download cache; it changes no world and no setting. A world that changes its maps later sends the changed ones as usual.",
            "",
            "Contents:",
        };
        lines.AddRange(h.Blobs.Select(b => $"  {b.Name} ({b.Kind}, {b.Length} bytes, SHA-256 {b.Sha256})"));
        return string.Join("\n", lines) + "\n";
    }

    // ---- import -------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Reads and checks the layout of a .bwworld without reading its blobs: the magic, a header that parses, a known version, sane names, ids and sizes, and a file exactly as long as the header says.
    /// False with a readable <paramref name="error"/> otherwise (a Better Continents <c>.bcworld</c> is named as one).
    /// </summary>
    internal static bool TryReadHeader(Stream s, out Header header, out long dataStart, out string error)
    {
        header = new Header();
        dataStart = 0;
        error = "";
        long fileLength = s.Length;
        var head = new byte[Magic.Length + 4];
        if (fileLength < head.Length || ReadFully(s, head, head.Length) != head.Length)
        {
            error = "too small to be a .bwworld file";
            return false;
        }
        for (int i = 0; i < Magic.Length; i++)
        {
            if (head[i] == Magic[i]) continue;
            int bcVersion = BitConverter.ToInt32(head, 0);
            error = bcVersion == -1 || (bcVersion >= 1 && bcVersion <= 64)
                ? "this is a Better Continents .bcworld (one Better Continents settings package). A world that runs on Better Continents uses Better Continents' own cache (its bc_cache); a BetterWorlds server sends its maps as separate files, so ask for its .bwworld"
                : "not a .bwworld file (bad header)";
            return false;
        }
        int length = BitConverter.ToInt32(head, Magic.Length);
        if (length < 2 || length > MaxHeaderBytes || length > fileLength - head.Length)
        {
            error = "damaged (the header's length is impossible)";
            return false;
        }
        var json = new byte[length];
        if (ReadFully(s, json, length) != length)
        {
            error = "damaged (the header is cut short)";
            return false;
        }
        Header? parsed;
        try
        {
            parsed = JsonConvert.DeserializeObject<Header>(Utf8NoBom.GetString(json));
        }
        catch (Exception ex)
        {
            error = "damaged (the header does not read: " + ex.Message + ")";
            return false;
        }
        if (parsed == null || parsed.Blobs == null)
        {
            error = "damaged (the header is empty)";
            return false;
        }
        if (parsed.Version > FormatVersion || parsed.Version < 1)
        {
            error = $"made by a newer BetterWorlds (format version {parsed.Version}; this one reads {FormatVersion})";
            return false;
        }
        if (parsed.Blobs.Count == 0 || parsed.Blobs.Count > HelloInfo.MaxEntries)
        {
            error = $"damaged ({parsed.Blobs.Count} blobs)";
            return false;
        }
        long total = 0;
        foreach (Blob b in parsed.Blobs)
        {
            if (b == null) { error = "damaged (an empty blob entry)"; return false; }
            b.Sha256 = (b.Sha256 ?? "").ToLowerInvariant();
            b.Name ??= "";
            b.Kind ??= "file";
            if (!FileHash.IsSha256Hex(b.Sha256)) { error = $"damaged ({Show(b.Name)} has no valid SHA-256)"; return false; }
            if (b.Length <= 0 || b.Length > Xfer.MaxBlobBytes) { error = $"damaged ({Show(b.Name)} claims {b.Length} bytes)"; return false; }
            if (b.Name.Length == 0 || b.Name.Length > MaxNameLength || b.Name.Any(char.IsControl)) { error = "damaged (a blob has an unusable name)"; return false; }
            if (b.Kind.Length == 0 || b.Kind.Length > MaxKindLength || b.Kind.Any(char.IsControl)) { error = $"damaged ({Show(b.Name)} has an unusable kind)"; return false; }
            total += b.Length;
        }
        if (total > Xfer.MaxTotalBytes)
        {
            error = $"{Xfer.Mb(total)} MB of blobs, more than the {Xfer.MaxTotalBytes / 1048576} MB a world may send";
            return false;
        }
        dataStart = head.Length + length;
        if (fileLength != dataStart + total)
        {
            error = fileLength < dataStart + total ? "cut short (it holds fewer bytes than its header lists)" : "damaged (bytes after the last blob)";
            return false;
        }
        header = parsed;
        return true;
    }

    private static string Show(string? name) => string.IsNullOrEmpty(name) ? "a blob" : name!.Length > 40 ? name.Substring(0, 40) + "..." : name;

    private static int ReadFully(Stream s, byte[] buffer, int count)
    {
        int offset = 0, n;
        while (offset < count && (n = s.Read(buffer, offset, count - offset)) > 0) offset += n;
        return offset;
    }

    /// <summary>
    /// Imports one .bwworld into <paramref name="cache"/>: every blob the cache lacks is streamed into a temporary file in the cache folder while it is hashed, and adopted under its id only when the hash is
    /// the one the header names. Blobs the cache has are skipped, never overwritten. Never throws.
    /// </summary>
    internal static ImportOutcome Import(string file, MapCache cache)
    {
        var outcome = new ImportOutcome { FilePath = file };
        try
        {
            if (file.EndsWith(BcExtension, StringComparison.OrdinalIgnoreCase) && !LooksLikeBwworld(file))
            {
                outcome.Error = "this is a Better Continents .bcworld (one Better Continents settings package). A world that runs on Better Continents uses Better Continents' own cache (its bc_cache); a BetterWorlds server sends its maps as separate files, so ask for its .bwworld";
                return outcome;
            }
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!TryReadHeader(fs, out Header header, out long dataStart, out string error))
            {
                outcome.Error = error;
                return outcome;
            }
            outcome.World = header.World;
            Directory.CreateDirectory(cache.Directory);
            fs.Position = dataStart;
            var buffer = new byte[256 * 1024];
            foreach (Blob b in header.Blobs)
            {
                long start = fs.Position;
                if (cache.Contains(b.Sha256))
                {
                    outcome.Present++;
                    fs.Position = start + b.Length;
                    continue;
                }
                string tmp = System.IO.Path.Combine(cache.Directory, b.Sha256 + ".import." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp");
                bool keep = false;
                try
                {
                    string got;
                    using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var sha = SHA256.Create())
                    {
                        long left = b.Length;
                        int n;
                        while (left > 0 && (n = fs.Read(buffer, 0, (int)Math.Min(buffer.Length, left))) > 0)
                        {
                            sha.TransformBlock(buffer, 0, n, null, 0);
                            dst.Write(buffer, 0, n);
                            left -= n;
                        }
                        if (left != 0) throw new IOException("the file ended inside " + b.Name);
                        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                        got = FileHash.Hex(sha.Hash!);
                        dst.Flush(true);
                    }
                    if (!string.Equals(got, b.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        outcome.Refused.Add(b.Name);
                        continue;
                    }
                    cache.Adopt(b.Sha256, b.Length, b.Name, b.Kind, tmp);
                    keep = true;
                    outcome.Imported++;
                    outcome.ImportedBytes += b.Length;
                }
                finally
                {
                    if (!keep) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ } }
                    fs.Position = start + b.Length;
                }
            }
            outcome.EvictedAgain = header.Blobs.Where(b => !outcome.Refused.Contains(b.Name)).Select(b => b.Sha256).Distinct().Count(sha => !cache.Contains(sha));
        }
        catch (Exception ex)
        {
            outcome.Error = "could not be read or stored: " + ex.Message;
        }
        return outcome;
    }

    private static bool LooksLikeBwworld(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[Magic.Length];
            return ReadFully(fs, head, head.Length) == head.Length && head.SequenceEqual(Magic);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IEnumerable<string> FindFiles(string root, bool withBc) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || (withBc && f.EndsWith(BcExtension, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// <c>bw_cache import &lt;file or folder&gt;</c>: a folder is searched (with its subfolders) for .bwworld files, any case; a file is tried as given, whatever its name. Never throws; a bad file is
    /// one refused outcome. <paramref name="error"/> is set when the path itself is unusable.
    /// </summary>
    internal static List<ImportOutcome> ImportPath(string fileOrFolder, MapCache cache, out string? error)
    {
        error = null;
        var results = new List<ImportOutcome>();
        string text = (fileOrFolder ?? "").Trim().Trim('"');
        if (text.Length == 0)
        {
            error = "no file or folder given";
            return results;
        }
        string full;
        try
        {
            full = System.IO.Path.GetFullPath(text);
        }
        catch (Exception ex)
        {
            error = "bad path: " + ex.Message;
            return results;
        }
        if (Directory.Exists(full))
        {
            List<string> files;
            try
            {
                files = FindFiles(full, withBc: true).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex)
            {
                error = $"cannot list {full}: {ex.Message}";
                return results;
            }
            foreach (string f in files) results.Add(Import(f, cache));
            return results;
        }
        if (File.Exists(full))
        {
            results.Add(Import(full, cache));
            return results;
        }
        error = $"{full} does not exist";
        return results;
    }

    // ---- the seed folder ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Imports every .bwworld under one folder (the seed folder, or BepInEx's plugin folder, where a modpack's package lands). A file whose blobs are all in the cache costs its header only. Problems are
    /// passed to <paramref name="warn"/>; never throws. Returns the files that brought something new, and those whose blobs were all there.
    /// </summary>
    internal static (int Imported, int Present) SeedRoot(string root, MapCache cache, Action<string>? warn)
    {
        int imported = 0, present = 0;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return (0, 0);
        List<string> files;
        try
        {
            files = FindFiles(root, withBc: false).ToList();
        }
        catch (Exception ex)
        {
            warn?.Invoke($"World cache seed: could not scan {root}: {ex.Message}");
            return (0, 0);
        }
        foreach (string f in files)
        {
            ImportOutcome o = Import(f, cache);
            if (!o.Ok) warn?.Invoke("World cache seed: " + o.Describe());
            if (o.Error != null) continue;
            if (o.Imported > 0) imported++;
            else if (o.Refused.Count == 0) present++;
        }
        return (imported, present);
    }
}
