using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Director.Core;

/// <summary>Reassembles a message that was sent in several RPC chunks (the join profile, a design update). One session at a time; a new session replaces a stale one.</summary>
internal sealed class ChunkAssembler
{
    private string? session;
    private byte[]?[]? chunks;
    private int count, have;
    private long bytes;
    private float lastAt;

    public bool Active => session != null;
    public int Have => have;
    public int Count => count;

    public void Reset() { session = null; chunks = null; count = have = 0; bytes = 0; }

    /// <summary>Feeds one chunk. Returns the whole message when the last chunk arrived; null otherwise. Throws <see cref="InvalidDataException"/> past <paramref name="maxBytes"/>.</summary>
    public byte[]? Feed(string sessionId, int index, int total, byte[] part, float now, long maxBytes)
    {
        if (total < 1 || total > 4096 || index < 0 || index >= total) return null;
        if (session != sessionId)
        {
            Reset();
            session = sessionId;
            chunks = new byte[total][];
            count = total;
        }
        lastAt = now;
        if (chunks == null || chunks.Length != total) return null;
        if (chunks[index] == null)
        {
            bytes += part.Length;
            if (bytes > maxBytes) { Reset(); throw new InvalidDataException("the message is unreasonably large"); }
            chunks[index] = part;
            have++;
        }
        if (have < count) return null;
        var blob = new byte[bytes];
        int pos = 0;
        foreach (var c in chunks) { if (c == null) continue; Buffer.BlockCopy(c, 0, blob, pos, c.Length); pos += c.Length; }
        Reset();
        return blob;
    }

    /// <summary>A message whose next chunk has not come for too long (measured from the LAST chunk: a big profile over a slow link is still arriving).</summary>
    public bool TimedOut(float now, float limit) => session != null && now - lastAt > limit;
}

/// <summary>
/// The server's side of a remote admin's upload (BetterWorlds_UploadBegin + UploadPacket). Pure data handling, no game types: it checks every name, size and
/// checksum, buffers the files and, when all of them arrived intact, hands them over. The caller has already checked that the sender is an authenticated admin.
/// Wire (Begin): session, module, regen choice (byte), confirmed (bool), wants-an-offer (bool: a global edit - the server sends the regeneration offer when its rebuild is done), area, file count, then per file: name, length, SHA-256 of the content, SHA-256 of the server copy
/// the editor started from ("" = the file did not exist). A count of 0 is a regeneration request on its own (regen choice 2 or 3).
/// </summary>
internal sealed class UploadReceiver
{
    internal sealed class FileState
    {
        public string Name = "";
        public long Length;
        public string Sha = "";
        public string BaseSha = "";
        public byte[]? Data;
        public long Received;
        public bool Done;
    }

    public string SessionId = "";
    public string Module = "";
    public RegenChoice Regen;
    public bool Confirmed;
    public bool WantOffer;
    public AreaSet? Area;
    /// <summary>The player-builds check of the edit area (asynchronous); the upload is applied once it is answered.</summary>
    public RegenPreview? Gate;
    public bool GateDone;
    public readonly List<FileState> Files = new();
    public float LastActivity;
    private int current;

    /// <summary>All files arrived intact. (Whether the upload may be applied also depends on <see cref="GateDone"/>.)</summary>
    public bool Complete => Files.All(f => f.Done);

    public List<(string name, byte[] data)> Results() => Files.Select(f => (f.Name, f.Data!)).ToList();

    /// <summary>Reads the Begin message. Returns an error text, or null when the upload is acceptable.</summary>
    public string? Begin(ZPackage pkg, float now)
    {
        LastActivity = now;
        SessionId = pkg.ReadString();
        if (SessionId.Length > 64) SessionId = SessionId.Substring(0, 64);
        Module = ProfileSync.Sanitize(pkg.ReadString());
        int regen = pkg.ReadByte();
        if (regen < 0 || regen > (int)RegenChoice.World) return "unknown regeneration choice";
        Regen = (RegenChoice)regen;
        Confirmed = pkg.ReadBool();
        WantOffer = pkg.ReadBool();
        bool hasArea = pkg.ReadBool();
        if (hasArea)
        {
            Area = AreaSet.Read(pkg);
            if (Area == null) return "the area is not valid (1 to " + AreaSet.MaxRects + " finite rectangles)";
        }
        int n = pkg.ReadInt();
        if (n < 0 || n > 64) return "an upload holds up to 64 files";
        if (n == 0 && Regen < RegenChoice.Loaded) return "an upload without files must ask for a regeneration";
        long total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < n; i++)
        {
            var f = new FileState { Name = pkg.ReadString(), Length = pkg.ReadLong(), Sha = pkg.ReadString(), BaseSha = pkg.ReadString() };
            string shown = ProfileSync.Sanitize(f.Name);
            string? why = DesignMode.CheckUploadName(f.Name);
            if (why != null) return $"{shown}: {why}";
            if (!seen.Add(f.Name)) return $"{shown} appears twice";
            bool text = !f.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !ClearMaskFile.IsClearMask(f.Name);      // pictures and the clear mask are binaries (the large cap)
            long cap = text ? DesignMode.MaxUploadJsonBytes : DesignMode.MaxUploadFileBytes;
            if (f.Length <= 0 || f.Length > cap) return $"{shown}: {Xfer.Mb(f.Length)} MB is outside the allowed 0..{cap / 1048576} MB";
            if (!FileHash.IsSha256Hex(f.Sha)) return $"{shown}: malformed checksum";
            if (f.BaseSha.Length != 0 && !FileHash.IsSha256Hex(f.BaseSha)) return $"{shown}: malformed base checksum";
            total += f.Length;
            Files.Add(f);
        }
        if (total > DesignMode.MaxUploadTotalBytes) return $"the upload is {Xfer.Mb(total)} MB, more than the {DesignMode.MaxUploadTotalBytes / 1048576} MB allowed at once";
        return null;
    }

    /// <summary>One packet (file index, offset, CRC32, bytes). Returns an error text, or null.</summary>
    public string? OnPacket(ZPackage pkg, float now)
    {
        LastActivity = now;
        int idx = pkg.ReadInt();
        long offset = pkg.ReadLong();
        int crc = pkg.ReadInt();
        byte[] bytes = pkg.ReadByteArray();
        if (idx != current || idx < 0 || idx >= Files.Count) return "a packet arrived for the wrong file";
        FileState f = Files[idx];
        string shown = ProfileSync.Sanitize(f.Name);
        if (offset != f.Received) return $"{shown}: packets out of order";
        if (bytes.Length == 0 || bytes.Length > Xfer.ChunkBytes || f.Received + bytes.Length > f.Length) return $"{shown}: more data than announced";
        if ((int)Xfer.Crc32(bytes, 0, bytes.Length) != crc) return $"{shown}: a packet arrived damaged";
        f.Data ??= new byte[f.Length];
        Buffer.BlockCopy(bytes, 0, f.Data, (int)f.Received, bytes.Length);
        f.Received += bytes.Length;
        if (f.Received < f.Length) return null;

        if (!string.Equals(FileHash.Sha256Hex(f.Data), f.Sha, StringComparison.OrdinalIgnoreCase)) return $"{shown}: checksum mismatch";
        string? bad = DesignMode.CheckUploadContent(f.Name, f.Data);
        if (bad != null) return $"{shown}: {bad}";
        f.Done = true;
        current++;
        return null;
    }
}

/// <summary>The admin client's side of an upload: what the server answered. Kind 1 = "these zones hold player builds, confirm first".</summary>
internal sealed class AdminUploadState
{
    public bool Rejected;            // the server answered before the end: stop sending
    public bool Answered;
    public bool Ok;
    public string Message = "";
    public byte Kind;
    public readonly List<(int x, int z)> Zones = new();
    public int ZonesTotal;
    public bool Incomplete;
}

internal static class AdminUpload
{
    internal const string Begin = "BetterWorlds_UploadBegin";
    internal const string Packet = "BetterWorlds_UploadPacket";
    internal const string Result = "BetterWorlds_UploadResult";

    internal static IEnumerator Run(IXferLink link, string sessionId, string module, RegenChoice regen, bool confirmed, bool wantOffer, AreaSet? area,
        IReadOnlyList<(string name, byte[] data)> files, IReadOnlyList<string> bases, AdminUploadState state)
    {
        var begin = new ZPackage();
        begin.Write(sessionId);
        begin.Write(module);
        begin.Write((byte)regen);
        begin.Write(confirmed);
        begin.Write(wantOffer);
        begin.Write(area != null);
        area?.Write(begin);
        begin.Write(files.Count);
        for (int i = 0; i < files.Count; i++)
        {
            begin.Write(files[i].name);
            begin.Write((long)files[i].data.Length);
            begin.Write(FileHash.Sha256Hex(files[i].data));
            begin.Write(i < bases.Count ? bases[i] : "");
        }
        link.Send(Begin, begin);

        for (int i = 0; i < files.Count; i++)
        {
            var sr = new SendResult();
            var it = XferSender.SendBlob(link, new MemoryStream(files[i].data, false), files[i].data.Length, 0, i, () => state.Rejected || state.Answered, sr, Packet);
            while (it.MoveNext()) yield return null;
            if (state.Rejected || state.Answered) yield break;
            if (sr.Left) { state.Answered = true; state.Ok = false; state.Message = "the connection to the server was lost during the upload"; yield break; }
            if (sr.TimedOut) { state.Answered = true; state.Ok = false; state.Message = "the upload stalled for 30 s"; yield break; }
            if (sr.Error != null) { state.Answered = true; state.Ok = false; state.Message = sr.Error; yield break; }
        }

        float deadline = link.Now + 60f;
        while (!state.Answered && link.Connected && link.Now < deadline) yield return null;
        if (!state.Answered)
        {
            state.Answered = true; state.Ok = false;
            state.Message = link.Connected ? "the server did not answer within 60 s" : "the connection to the server was lost";
        }
    }
}

/// <summary>
/// Structural check of an uploaded PNG: the signature, the chunk sequence with every CRC, the header (size, bit depth, colour type) against what the file is
/// used for, and a cap on the decoded size. It does not decompress anything. What each file may be is a table here; the module that reads the file decides
/// what it can really use, so the table is deliberately generous within the module's own limits (16384 px for the maps read row by row, 8192 px for the others).
/// </summary>
internal static class PngValidator
{
    /// <summary>The largest picture side a map may have (MAPS-DESIGN D8): the streaming row reader and the tile store read up to this. An old whole-image decoder (terrain_delta.png and the others below) is still held to <see cref="DecoderCeilingBytes"/>.</summary>
    internal const int MaxDimension = 16384;

    // (colour type, bit depth) pairs a file may have. Names not listed accept any valid PNG within the size limits.
    private static readonly Dictionary<string, (int colorType, int bitDepth)[]> Roles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["heightmap.png"] = new[] { (0, 8), (0, 16), (2, 8), (2, 16), (4, 8), (4, 16), (6, 8), (6, 16) },
        ["biomemap.png"] = new[] { (2, 8), (6, 8), (0, 8), (3, 1), (3, 2), (3, 4), (3, 8) },
        // The alt-biome overlay (BC10's altbiomemap.png): the same as biomemap.png, plus grey+alpha (alpha < 128 = unplanted, read from RGBA / LA only).
        ["altbiomemap.png"] = new[] { (2, 8), (6, 8), (0, 8), (4, 8), (3, 1), (3, 2), (3, 4), (3, 8) },
        // The delta decoder reads 16-bit grey only: 8 bits (128 comes out as +1.28 m) and colour files are misread, and zero could not be represented.
        ["terrain_delta.png"] = new[] { (0, 16) },
    };

    // Files whose decoder needs two pixels each way (a delta of 1 px has no neighbour to blend with).
    private static readonly HashSet<string> MinTwoPixels = new(StringComparer.OrdinalIgnoreCase) { "terrain_delta.png" };

    /// <summary>The whole-image decoders refuse an image whose decoding would need more than this: the expected inflated bytes, the output pixels and the compressed data together.</summary>
    internal const long DecoderCeilingBytes = 400L * 1024 * 1024;

    /// <summary>
    /// Pictures that are read row by row (the map registry's files, and heightmap.png and biomemap.png since the Lands loader reads them through the Maps core's MapLoader): their memory does not grow with
    /// the picture, so they are not held to <see cref="DecoderCeilingBytes"/>. Instead the stated size must be possible for the image data that is there (a deflate stream cannot pack more than
    /// 1032:1), so a hostile header cannot promise a gigantic picture in a few bytes.
    /// </summary>
    internal static bool IsRowRead(string fileName) => MapFiles.IsMapFile(fileName) || RowReadExtra.Contains(fileName);

    /// <summary>
    /// Other pictures read row by row (a loader that has moved to the row reader asks for its file to be listed here): heightmap.png and biomemap.png (BetterLands, through MapLoader; tiled above 8192 px).
    /// NOT listed, because their loaders still decode the whole picture and keep the ceiling: altbiomemap.png (AltMapData.FromImage; the editor's blank overlay is at most 6144 px) and terrain_delta.png.
    /// </summary>
    internal static readonly HashSet<string> RowReadExtra = new(StringComparer.OrdinalIgnoreCase) { "heightmap.png", "biomemap.png" };

    private static int Channels(int colorType) => colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };

    private static bool ValidDepth(int colorType, int bitDepth) => colorType switch
    {
        0 => bitDepth is 1 or 2 or 4 or 8 or 16,
        2 => bitDepth is 8 or 16,
        3 => bitDepth is 1 or 2 or 4 or 8,
        4 => bitDepth is 8 or 16,
        6 => bitDepth is 8 or 16,
        _ => false
    };

    private static uint BE32(byte[] d, int o) => (uint)(d[o] << 24 | d[o + 1] << 16 | d[o + 2] << 8 | d[o + 3]);

    /// <summary>Null when the image is acceptable for <paramref name="fileName"/>; otherwise why not.</summary>
    internal static string? Validate(string fileName, byte[] d)
    {
        if (d.Length < 8 + 25 || d[0] != 0x89 || d[1] != 0x50 || d[2] != 0x4E || d[3] != 0x47 || d[4] != 0x0D || d[5] != 0x0A || d[6] != 0x1A || d[7] != 0x0A)
            return "not a PNG image";
        int pos = 8;
        int chunks = 0;
        bool sawHeader = false, sawIdat = false, sawEnd = false, sawPalette = false;
        int colorType = 0, bitDepth = 0, interlace = 0;
        uint width = 0, height = 0;
        long idatBytes = 0;
        while (pos + 12 <= d.Length)
        {
            if (++chunks > 100_000) return "too many chunks";
            long len = BE32(d, pos);
            if (len > int.MaxValue || pos + 12L + len > d.Length) return "a chunk is longer than the file";
            string type = Encoding.ASCII.GetString(d, pos + 4, 4);
            foreach (char c in type) if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return "a chunk has an invalid type";
            uint stored = BE32(d, pos + 8 + (int)len);
            uint computed = Xfer.Crc32(d, pos + 4, 4 + (int)len);
            if (stored != computed) return $"chunk {type} has a bad checksum";

            if (!sawHeader)
            {
                if (type != "IHDR" || len != 13) return "the first chunk is not a valid header";
                uint w = BE32(d, pos + 8), h = BE32(d, pos + 12);
                bitDepth = d[pos + 16]; colorType = d[pos + 17];
                int compression = d[pos + 18], filter = d[pos + 19];
                interlace = d[pos + 20];
                width = w; height = h;
                if (w == 0 || h == 0 || w > MaxDimension || h > MaxDimension) return $"{w} x {h} px is outside 1..{MaxDimension}";
                if (MinTwoPixels.Contains(fileName) && (w < 2 || h < 2)) return $"{fileName} must be at least 2 x 2 px, this is {w} x {h}";
                if (compression != 0 || filter != 0 || interlace > 1) return "unsupported compression / filter / interlace method";
                if (!ValidDepth(colorType, bitDepth)) return $"invalid bit depth {bitDepth} for colour type {colorType}";
                if (Roles.TryGetValue(fileName, out var allowed) && Array.IndexOf(allowed, (colorType, bitDepth)) < 0)
                    return $"{fileName} must be {string.Join(" / ", allowed.Select(a => Describe(a.colorType, a.bitDepth)))}, this is {Describe(colorType, bitDepth)}";
                string? mapRole = MapFiles.CheckPngRole(fileName, colorType, bitDepth);          // the map registry's rows (fine heights, forest, location map, heat map)
                if (mapRole != null) return mapRole;
                sawHeader = true;
            }
            else
            {
                if (type == "IHDR") return "a second header chunk";
                if (type == "PLTE") { if (sawIdat) return "the palette comes after the image data"; sawPalette = true; }
                else if (type == "IDAT") { sawIdat = true; idatBytes += len; }
                else if (type == "IEND") { if (len != 0) return "a bad end chunk"; sawEnd = true; pos += 12; break; }
                else if (char.IsUpper(type[0]) && type != "tRNS") return $"unknown critical chunk {type}";
            }
            pos += 12 + (int)len;
        }
        if (!sawHeader) return "no header chunk";
        if (!sawIdat || idatBytes == 0) return "no image data";
        if (colorType == 3 && !sawPalette) return "a palette image without a palette";
        if (!sawEnd) return "no end chunk";
        if (pos != d.Length) return "data after the end chunk";

        // What the decoder will need (it refuses the file otherwise, after the upload was accepted, and the old map stays): the inflated scanlines, the output pixels, the compressed data.
        long channels = Channels(colorType);
        long bits = channels * bitDepth;
        long expected;
        if (interlace == 1)
        {
            // Adam7: seven passes, each a smaller image with its own scanlines
            int[] xs = { 0, 4, 0, 2, 0, 1, 0 }, ys = { 0, 0, 4, 0, 2, 0, 1 }, dx = { 8, 8, 4, 4, 2, 2, 1 }, dy = { 8, 8, 8, 4, 4, 2, 2 };
            expected = 0;
            for (int i = 0; i < 7; i++)
            {
                long pw = width > xs[i] ? (width - xs[i] + dx[i] - 1) / dx[i] : 0, ph = height > ys[i] ? (height - ys[i] + dy[i] - 1) / dy[i] : 0;
                if (pw > 0 && ph > 0) expected += ph * (1 + ((pw * bits + 7) >> 3));
            }
        }
        else expected = (long)height * (1 + (((long)width * bits + 7) >> 3));
        long outBytes = (long)width * height * (colorType == 3 ? 3 : channels) * (bitDepth == 16 ? 2 : 1);
        if (IsRowRead(fileName))
        {
            if (expected > idatBytes * 1032L + 4096) return $"{width} x {height} px {Describe(colorType, bitDepth)} cannot be stored in {idatBytes:N0} bytes of image data";
            return null;
        }
        if (expected + outBytes + idatBytes > DecoderCeilingBytes) return $"{width} x {height} px {Describe(colorType, bitDepth)} is too large to decode (it needs {expected + outBytes + idatBytes:N0} bytes, the decoder allows {DecoderCeilingBytes:N0})";
        return null;
    }

    private static string Describe(int colorType, int bitDepth)
        => (colorType switch { 0 => "grayscale", 2 => "RGB", 3 => "palette", 4 => "grayscale+alpha", 6 => "RGBA", _ => "colour type " + colorType }) + " " + bitDepth + "-bit";
}
