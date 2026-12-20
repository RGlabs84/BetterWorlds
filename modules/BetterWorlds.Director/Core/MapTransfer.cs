using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace BetterWorlds.Director.Core;

/// <summary>What the transfer code needs of a connection: ZRpc and its socket in the game, a simulated wire in the offline tests (the same split Better Continents uses).</summary>
internal interface IXferLink
{
    bool Connected { get; }
    void Send(string method, ZPackage pkg);
    /// <summary>The bytes the socket still has to send.</summary>
    int SendQueueSize { get; }
    void Flush();
    /// <summary>The clock the waits are made by, in seconds.</summary>
    float Now { get; }
    /// <summary>How many 128 KiB chunks may sit in the socket's queue (2 on Steam; 1 on links with slow pings such as PlayFab, so ZRpc's pings still get through).</summary>
    int MaxQueuedChunks { get; }
    /// <summary>The Steam send rate raised for this connection while data goes over it. False: not changed.</summary>
    bool RaiseSendRate(string what, long length);
    void RestoreSendRate(string why);
}

/// <summary>Wire constants of the blob transfer (see JoinProtocol.Protocol). RPC names are BetterWorlds' own.</summary>
internal static class Xfer
{
    internal const string Hello = "BetterWorlds_Hello";             // client -> server: HelloInfo
    internal const string Cached = "BetterWorlds_XferCached";       // server -> client: (int id, string sha)       "load id X from your cache"
    internal const string Start = "BetterWorlds_XferStart";         // server -> client: (int id, name, kind, long length, sha, long offset)
    internal const string Packet = "BetterWorlds_XferPacket";       // server -> client: (int id, long offset, int crc32, byte[] bytes)
    internal const string Skip = "BetterWorlds_XferSkip";           // client -> server: (sha)    it has this one after all, stop sending it
    internal const string Need = "BetterWorlds_XferNeed";           // client -> server: (sha)    the cached copy was not usable, send it
    internal const string Queued = "BetterWorlds_XferQueued";       // server -> client: (int place, int waiting)   "waiting for other players' downloads"
    internal const string Ready = "BetterWorlds_XferReady";         // client -> server: ()       every blob is installed
    internal const string Failed = "BetterWorlds_XferFailed";       // client -> server: (string reason)

    /// <summary>The packets of a transfer: 128 KiB, up to two in flight (Steam's own limit per message is 512 KiB).
    /// On a slow link (PlayFab / crossplay) the queue is held to one chunk so the connection's pings are not stuck behind data; a transfer over such a link is slow, and that is the limit.</summary>
    internal const int ChunkBytes = 128 * 1024;
    /// <summary>A transfer that moves no byte for this long is given up.</summary>
    internal const float StallSeconds = 30f;
    /// <summary>How long the server waits for the client to confirm that every blob is installed.</summary>
    internal const float ReadySeconds = 60f;
    internal const long MaxBlobBytes = 256L * 1024 * 1024;       // the same limit WorldConfigStore.ReadBytes reads
    internal const long MaxTotalBytes = 512L * 1024 * 1024;

    private static uint[]? crcTable;

    internal static uint Crc32(byte[] data, int offset, int count)
    {
        uint[] table = crcTable ??= BuildCrcTable();
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < count; i++)
            crc = table[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    /// <summary>Where a resumed transfer starts: the bytes the client holds of a partial file, rounded down to a whole packet, never the whole file.</summary>
    internal static long ResumeOffset(long held, long length)
    {
        if (held <= ChunkBytes || length <= ChunkBytes) return 0;
        long usable = Math.Min(held, length) - 1;
        return usable / ChunkBytes * ChunkBytes;
    }

    internal static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>What the client's progress bar shows.</summary>
internal sealed class TransferProgress
{
    /// <summary>The one the overlay draws.</summary>
    internal static readonly TransferProgress Current = new();

    public volatile bool Active;
    public string Phase = "";            // "check", "queued", "download", "install", "start"
    public int QueuePlace, QueueTotal;
    public string Noun = "world maps";
    public long Total;
    public long Done;
    public string File = "";

    public int Percent => Total <= 0 ? 0 : (int)Math.Min(100L, Done * 100L / Total);
    public float Fraction => Total <= 0 ? 0f : (float)Math.Min(1.0, (double)Done / Total);

    public string Text()
    {
        switch (Phase)
        {
            case "check": return "BetterWorlds: checking the " + Noun + " you already have…";
            case "install": return "BetterWorlds: installing the " + Noun + "…";
            case "queued": return $"BetterWorlds: waiting for other players' downloads (place {QueuePlace} of {Math.Max(QueueTotal, QueuePlace)})…";
            case "start": return "BetterWorlds: starting the world…";
            default: return $"BetterWorlds: downloading {Noun} from the server… {Percent}% ({Xfer.Mb(Done)} / {Xfer.Mb(Total)} MB)";
        }
    }

    public void Reset()
    {
        Active = false; Phase = ""; Total = 0; Done = 0; File = ""; Noun = "world maps"; QueuePlace = QueueTotal = 0;
    }
}

/// <summary>The sending side: packets of one blob, with Better Continents' flow control.</summary>
internal sealed class SendResult
{
    public bool Done, Left, TimedOut, Skipped;
    public string? Error;
    public long Sent;
    public float LastPacketAt;
}

internal static class XferSender
{
    /// <summary>
    /// The packets of one blob from <paramref name="startOffset"/>: one 128 KiB packet a frame, up to two chunks in the socket's queue, 30 s for a
    /// packet to find room. Ends with Done, Left (the connection closed), TimedOut (stalled), Skipped (the client has it) or an Error.
    /// </summary>
    internal static IEnumerator SendBlob(IXferLink link, Stream data, long length, long startOffset, int fileId, Func<bool> skipRequested, SendResult result,
        string packetMethod = Xfer.Packet)
    {
        var buffer = new byte[Xfer.ChunkBytes];
        var pkg = new ZPackage();                           // one package for every packet of the blob: its buffer is reused (no large allocation per packet)
        long offset = startOffset;
        if (offset > 0) data.Position = offset;
        while (offset < length)
        {
            if (!link.Connected) { result.Left = true; yield break; }
            if (skipRequested()) { result.Skipped = true; yield break; }

            int n = (int)Math.Min(Xfer.ChunkBytes, length - offset);
            int read = 0;
            while (read < n)
            {
                int r = data.Read(buffer, read, n - read);
                if (r <= 0) break;
                read += r;
            }
            if (read != n) { result.Error = "the file on the server is shorter than announced (it changed while players were joining)"; yield break; }

            pkg.Clear();
            pkg.Write(fileId);
            pkg.Write(offset);
            pkg.Write((int)Xfer.Crc32(buffer, 0, n));
            pkg.WriteBytes(buffer, n);                      // length prefix + bytes, straight from the read buffer (same wire format as ZPackage.Write(byte[]))
            link.Send(packetMethod, pkg);
            link.Flush();                                   // or the queue saturates
            offset += n;
            result.Sent = offset - startOffset;
            result.LastPacketAt = link.Now;

            float timeout = link.Now + Xfer.StallSeconds;
            yield return null;                              // one packet a frame (about 4 MB/s, the pace Better Continents settled on)
            int limit = Math.Max(1, link.MaxQueuedChunks) * Xfer.ChunkBytes;
            while (link.SendQueueSize >= limit && link.Now <= timeout && link.Connected && !skipRequested())
                yield return null;
            if (!link.Connected) { result.Left = true; yield break; }
            if (skipRequested()) { result.Skipped = true; yield break; }
            if (link.Now > timeout) { result.TimedOut = true; yield break; }
        }
        result.Done = true;
    }

    /// <summary>
    /// The profile (or a design update) in 400 KiB messages, paced like a blob: one message a frame, the next only when the socket has room (a profile of a few
    /// MB takes seconds on a 150 KB/s Steam connection that is not raised). The stall limit is measured from the LAST message. Ends with Done, Left or TimedOut.
    /// </summary>
    internal static IEnumerator SendChunkedPaced(IXferLink link, string rpcName, byte[] blob, int protocol, int chunkBytes, SendResult result)
    {
        string session = Guid.NewGuid().ToString("N");
        int count = Math.Max(1, (blob.Length + chunkBytes - 1) / chunkBytes);
        for (int i = 0; i < count; i++)
        {
            if (!link.Connected) { result.Left = true; yield break; }
            int off = i * chunkBytes;
            int len = Math.Min(chunkBytes, blob.Length - off);
            var part = new byte[Math.Max(0, len)];
            if (len > 0) Buffer.BlockCopy(blob, off, part, 0, len);
            var pkg = new ZPackage();
            pkg.Write(protocol);
            pkg.Write(session);
            pkg.Write(i);
            pkg.Write(count);
            pkg.Write(part);
            link.Send(rpcName, pkg);
            link.Flush();
            result.Sent += len;
            float timeout = link.Now + Xfer.StallSeconds;
            yield return null;
            while (link.SendQueueSize >= 2 * chunkBytes && link.Now <= timeout && link.Connected) yield return null;
            if (!link.Connected) { result.Left = true; yield break; }
            if (link.Now > timeout) { result.TimedOut = true; yield break; }
        }
        result.Done = true;
    }
}

/// <summary>ZPackage helper: a byte array written straight from a buffer (the format of <c>ZPackage.Write(byte[])</c>: int length, then the bytes).</summary>
internal static class ZPackageBytes
{
    internal static void WriteBytes(this ZPackage pkg, byte[] buffer, int count)
    {
        pkg.m_writer.Write(count);
        pkg.m_writer.Write(buffer, 0, count);
    }
}

/// <summary>What the server keeps of one connecting client.</summary>
internal sealed class ServerPeerState
{
    public HelloInfo? Hello;
    public bool Ready;
    public string? ClientFailure;
    public readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase);
    public readonly Queue<string> Needs = new();
    private readonly HashSet<string> needHonored = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A new transfer on the same connection (a design update after the join): forget the answers of the last one.</summary>
    public void ResetTransfer() { Ready = false; ClientFailure = null; Skipped.Clear(); Needs.Clear(); needHonored.Clear(); }

    public void OnSkip(string sha) { if (FileHash.IsSha256Hex(sha)) Skipped.Add(sha); }

    /// <summary>The client asks for a blob again. Each blob is honoured at most once per transfer, so a client cannot keep the server sending the same bytes.</summary>
    public void OnNeed(string sha)
    {
        if (!FileHash.IsSha256Hex(sha)) return;
        if (!needHonored.Add(sha)) return;
        Skipped.Remove(sha);
        Needs.Enqueue(sha);
    }
}

internal sealed class JoinArgs
{
    public IXferLink Link = null!;
    public ServerPeerState State = null!;
    public IReadOnlyList<BlobEntry> Blobs = null!;
    public string Who = "a player";
    /// <summary>Sends the profile in one go (small profiles, tests). Ignored when <see cref="SendProfilePaced"/> is set.</summary>
    public Action SendProfile = () => { };
    /// <summary>Sends the profile paced like a blob (a coroutine; sets the result). The Steam send rate is raised first.</summary>
    public Func<SendResult, IEnumerator>? SendProfilePaced;
    public Action Release = () => { };
    public Action<string> Kick = _ => { };
    /// <summary>Opens the blob's bytes for reading; null if it is gone or changed since the profile was built.</summary>
    public Func<BlobEntry, Stream?> Open = _ => null;
    public Action<string> Log = _ => { };
    /// <summary>The player's address without the port: one streaming join per address at a time.</summary>
    public string EndpointKey = "";
    /// <summary>What the send rate is expected to be (bytes/s) when the transfer starts: the absolute deadline of a join is max(5 min, 3 x size / rate).</summary>
    public float RateBytesPerSecond = 153600f;
}

internal sealed class JoinResult
{
    public bool Released, Left, Kicked, ClientFailed;
    public int CacheHits, Streamed;
    public long BytesSent;
}

/// <summary>
/// Streaming is the expensive part of a join: only a couple at a time, and one per address. The others wait in a FIFO queue and are told their place
/// (BetterWorlds_XferQueued), so their client shows "waiting for other players' downloads". A join that needs no streaming (everything cached) never waits.
/// </summary>
internal static class StreamSlots
{
    /// <summary>How many joins stream at once (the offline tests change it).</summary>
    internal static int MaxConcurrent = 2;

    private static readonly List<object> Waiting = new();
    private static readonly Dictionary<object, string> Active = new();

    internal static int ActiveCount => Active.Count;
    internal static int WaitingCount => Waiting.Count;

    internal static void Reset() { Waiting.Clear(); Active.Clear(); }

    internal static void Enter(object token) { if (!Waiting.Contains(token)) Waiting.Add(token); }
    internal static void Leave(object token) { Waiting.Remove(token); Active.Remove(token); }

    /// <summary>1-based place in the queue (0 when the token is not waiting).</summary>
    internal static int Place(object token) { int i = Waiting.IndexOf(token); return i < 0 ? 0 : i + 1; }

    /// <summary>Takes a slot if this token is the first waiting one that may run now (slots left, its address not streaming already).</summary>
    internal static bool TryAcquire(object token, string endpoint)
    {
        if (Active.Count >= Math.Max(1, MaxConcurrent)) return false;
        foreach (object w in Waiting)
        {
            string key = EndpointOf(w);
            if (!string.IsNullOrEmpty(key) && Active.ContainsValue(key)) continue;     // its address is streaming: the next in line may go
            if (w != token) return false;                                              // somebody earlier in line goes first
            Waiting.Remove(token);
            Active[token] = key;
            return true;
        }
        return false;
    }

    private static readonly Dictionary<object, string> Endpoints = new();
    internal static void Register(object token, string endpoint) { Endpoints[token] = endpoint; }
    internal static void Unregister(object token) { Endpoints.Remove(token); }
    private static string EndpointOf(object token) => Endpoints.TryGetValue(token, out string? e) ? e : "";
}

/// <summary>The server's side of a join that has blobs to deliver (Better Continents' SendSettings, for any number of blobs).</summary>
internal static class ServerJoin
{
    /// <summary>A join may not send more than this in total (two full-size joins' worth), however often the client asks.</summary>
    internal static long MaxJoinBytes = Xfer.MaxTotalBytes * 2;

    /// <summary>
    /// Runs a join and never lets it hang: an exception anywhere in the transfer (a data error, a dead link) removes the player instead of leaving their
    /// PeerInfo held forever.
    /// </summary>
    internal static IEnumerator RunSafe(JoinArgs a, JoinResult result)
    {
        IEnumerator inner = Run(a, result);
        while (true)
        {
            bool more;
            try
            {
                more = inner.MoveNext();
            }
            catch (Exception ex)
            {
                result.Kicked = true;
                try { a.Log($"The transfer to {a.Who} failed: {ex.Message}"); } catch { /* logging must not matter */ }
                try { a.Kick("an internal error ended the transfer"); } catch { /* the connection may be gone */ }
                try { (inner as IDisposable)?.Dispose(); } catch { /* runs the cleanup blocks */ }
                yield break;
            }
            if (!more) yield break;
            yield return null;
        }
    }

    internal static IEnumerator Run(JoinArgs a, JoinResult result)
    {
        IXferLink link = a.Link;
        HelloInfo? hello = a.State.Hello;
        var token = new object();
        bool raised = false;
        bool queued = false;
        try
        {
            // what has to be sent, and what the client says it holds
            var pending = new List<int>();
            for (int i = 0; i < a.Blobs.Count; i++)
                if (!(hello != null && hello.Has(a.Blobs[i].Sha))) pending.Add(i);
            long toSend = pending.Sum(i => a.Blobs[i].Length);
            float started = link.Now;
            float joinDeadline = started + Math.Max(300f, 3f * (toSend + 1_000_000f) / Math.Max(a.RateBytesPerSecond, 1f));

            // 1) the send rate goes up BEFORE the profile: a big profile at Valheim's 150 KB/s would not arrive in time
            if (toSend > 0) raised = link.RaiseSendRate("world data", toSend);

            // 2) the profile (JSON inline, the blob manifest), paced
            if (a.SendProfilePaced != null)
            {
                var sr = new SendResult();
                var it = a.SendProfilePaced(sr);
                while (it.MoveNext()) yield return null;
                if (sr.Left) { result.Left = true; yield break; }
                if (sr.TimedOut) { result.Kicked = true; a.Kick($"sending the profile stalled for {Xfer.StallSeconds:0} s"); yield break; }
            }
            else a.SendProfile();

            // 3) a blob the client lists in its cache is not sent: "load id X from your cache"
            for (int i = 0; i < a.Blobs.Count; i++)
            {
                BlobEntry b = a.Blobs[i];
                if (hello != null && hello.Has(b.Sha))
                {
                    var pkg = new ZPackage();
                    pkg.Write(i);
                    pkg.Write(b.Sha);
                    link.Send(Xfer.Cached, pkg);
                    result.CacheHits++;
                }
            }
            a.Log($"{a.Who} joins: {a.Blobs.Count} blob(s), {result.CacheHits} already in its cache, {pending.Count} to send ({Xfer.Mb(toSend)} MB).");

            // 4) the rest, one after the other - when a streaming slot is free
            if (pending.Count > 0)
            {
                StreamSlots.Register(token, a.EndpointKey);
                StreamSlots.Enter(token);
                queued = true;
                float lastNotice = -100f;
                int lastPlace = -1, lastTotal = -1;
                while (!StreamSlots.TryAcquire(token, a.EndpointKey))
                {
                    if (!link.Connected) { result.Left = true; yield break; }
                    if (a.State.ClientFailure != null) { result.ClientFailed = true; a.Kick("the transfer failed on your side: " + a.State.ClientFailure); yield break; }
                    if (link.Now > joinDeadline) { result.Kicked = true; a.Kick("waiting for other players' downloads took too long"); yield break; }
                    int place = StreamSlots.Place(token), waiting = StreamSlots.WaitingCount;
                    if (place != lastPlace || waiting != lastTotal || link.Now - lastNotice > 4f)
                    {
                        // told at once when the place changes, and every few seconds so the client does not think the server went quiet
                        lastNotice = link.Now; lastPlace = place; lastTotal = waiting;
                        var qp = new ZPackage();
                        qp.Write(place);
                        qp.Write(waiting);
                        link.Send(Xfer.Queued, qp);
                    }
                    yield return null;
                }
                joinDeadline = link.Now + Math.Max(300f, 3f * (toSend + 1_000_000f) / Math.Max(a.RateBytesPerSecond, 1f));

                foreach (int i in pending)
                {
                    var one = new SendResult();
                    var it = StreamOne(a, i, one, result, joinDeadline);
                    while (it.MoveNext()) yield return null;
                    if (one.Left) { result.Left = true; yield break; }
                    if (one.TimedOut) { result.Kicked = true; a.Kick(one.Error ?? $"sending {a.Blobs[i].Name} stalled for {Xfer.StallSeconds:0} s"); yield break; }
                    if (one.Error != null) { result.Kicked = true; a.Kick(one.Error); yield break; }
                }
                StreamSlots.Leave(token);                   // the slot is free for the next player while this client verifies and installs
                queued = false;
            }

            // 5) wait for the client to confirm; serve a blob it could not load from its cache (each blob once, a bounded number of bytes, a hard deadline)
            float readyDeadline = link.Now + Xfer.ReadySeconds;
            while (!a.State.Ready)
            {
                if (!link.Connected) { result.Left = true; yield break; }
                if (a.State.ClientFailure != null)
                {
                    result.ClientFailed = true;
                    a.Log($"{a.Who} could not take the world data and is leaving: {a.State.ClientFailure}");
                    a.Kick("the transfer failed on your side: " + a.State.ClientFailure);
                    yield break;
                }
                if (link.Now > joinDeadline) { result.Kicked = true; a.Kick("the world data took too long to deliver"); yield break; }
                if (a.State.Needs.Count > 0)
                {
                    string sha = a.State.Needs.Dequeue();
                    int idx = -1;
                    for (int i = 0; i < a.Blobs.Count; i++) if (string.Equals(a.Blobs[i].Sha, sha, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                    if (idx < 0) continue;                  // not something this world announced: ignored
                    if (result.BytesSent + a.Blobs[idx].Length > MaxJoinBytes) { result.Kicked = true; a.Kick("you asked for more data than a join may take"); yield break; }
                    if (!queued) { StreamSlots.Register(token, a.EndpointKey); StreamSlots.Enter(token); queued = true; }
                    while (!StreamSlots.TryAcquire(token, a.EndpointKey))
                    {
                        if (!link.Connected) { result.Left = true; yield break; }
                        if (link.Now > joinDeadline) { result.Kicked = true; a.Kick("waiting for other players' downloads took too long"); yield break; }
                        yield return null;
                    }
                    if (!raised) raised = link.RaiseSendRate("world data", a.Blobs[idx].Length);
                    var one = new SendResult();
                    var it = StreamOne(a, idx, one, result, joinDeadline);
                    while (it.MoveNext()) yield return null;
                    if (one.Left) { result.Left = true; yield break; }
                    if (one.TimedOut) { result.Kicked = true; a.Kick(one.Error ?? $"sending {a.Blobs[idx].Name} stalled for {Xfer.StallSeconds:0} s"); yield break; }
                    if (one.Error != null) { result.Kicked = true; a.Kick(one.Error); yield break; }
                    StreamSlots.Leave(token);               // the slot goes back after each served blob; the client has to queue again for another one
                    queued = false;
                    readyDeadline = link.Now + Xfer.ReadySeconds;
                    continue;
                }
                if (link.Now > readyDeadline)
                {
                    result.Kicked = true;
                    a.Kick($"your game did not confirm the world data within {Xfer.ReadySeconds:0} s");
                    yield break;
                }
                yield return null;
            }
        }
        finally
        {
            StreamSlots.Leave(token);
            StreamSlots.Unregister(token);
            if (raised) link.RestoreSendRate("join transfer over");
        }

        // 6) only now does vanilla PeerInfo run
        a.Release();
        result.Released = true;
    }

    private static IEnumerator StreamOne(JoinArgs a, int id, SendResult one, JoinResult total, float joinDeadline)
    {
        BlobEntry b = a.Blobs[id];
        long resume = 0;
        if (a.State.Hello != null && a.State.Hello.Partials.TryGetValue(b.Sha, out long held)) resume = Xfer.ResumeOffset(held, b.Length);

        Stream? data = a.Open(b);
        if (data == null)
        {
            one.Error = $"{b.Name} changed on the server while you were joining (reconnect to get the new one)";
            yield break;
        }
        try
        {
            var start = new ZPackage();
            start.Write(id);
            start.Write(b.Name);
            start.Write(b.Kind);
            start.Write(b.Length);
            start.Write(b.Sha);
            start.Write(resume);
            a.Link.Send(Xfer.Start, start);

            float t0 = a.Link.Now;
            Func<bool> stop = () => a.State.Skipped.Contains(b.Sha) || a.Link.Now > joinDeadline;
            var it = XferSender.SendBlob(a.Link, data, b.Length, resume, id, stop, one);
            while (it.MoveNext()) yield return null;
            total.BytesSent += one.Sent;
            if (one.Skipped && a.Link.Now > joinDeadline && !a.State.Skipped.Contains(b.Sha))
            {
                one.Skipped = false;
                one.TimedOut = true;
                one.Error = "the world data took too long to deliver";
            }
            else if (one.Done)
            {
                total.Streamed++;
                float secs = Math.Max(a.Link.Now - t0, 0.001f);
                a.Log($"Sent {b.Name} ({Xfer.Mb(one.Sent)} MB{(resume > 0 ? $", resumed at {Xfer.Mb(resume)} MB" : "")}) to {a.Who} in {secs:0.0} s ({one.Sent / 1048576.0 / secs:0.0} MB/s).");
            }
            else if (one.Skipped)
            {
                a.Log($"{a.Who} already has {b.Name}; stopped after {Xfer.Mb(one.Sent)} MB.");
            }
        }
        finally
        {
            data.Dispose();
        }
    }
}

/// <summary>
/// The client's side: checks what it already holds (cache, then its own copies of the file), receives the rest packet by packet into the cache,
/// verifies every packet (CRC32) and every blob (SHA-256), installs the blobs as the server's copy for the session and finally says Ready.
/// All state changes happen on the main thread (<see cref="Pump"/> drains what the worker thread posted).
/// </summary>
internal sealed class XferClient
{
    private readonly IXferLink server;
    private readonly MapCache cache;
    private readonly Func<string, IEnumerable<string>> localCandidates;
    private readonly Action<BlobEntry, string> install;
    private readonly Action<string> onFail;
    private readonly Action<Action> background;
    private readonly ConcurrentQueue<Action> posted = new();

    private BlobEntry[] blobs = Array.Empty<BlobEntry>();
    private bool[] installed = Array.Empty<bool>();
    private HashSet<string> helloHeld = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, long> helloPartials = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> cachedClaims = new();
    private readonly HashSet<int> ignoredIds = new();
    private readonly HashSet<int> needSent = new();
    private Receiving? current;
    private bool begun, located, locating;
    private int verifying;
    private readonly bool isJoin;
    private float lastActivity, beganAt;

    public bool Done { get; private set; }
    public bool Failed { get; private set; }
    public string? FailReason { get; private set; }
    public TransferProgress Progress { get; }
    public long BytesReceived { get; private set; }
    /// <summary>Some blob has not been installed yet: the vanilla PeerInfo must not run.</summary>
    public bool Pending => begun && !Done && !Failed;

    private sealed class Receiving
    {
        public int Id;
        public BlobEntry E = null!;
        public FileStream Fs = null!;
        public SHA256? Hash;                      // null for a resumed download: the whole file is hashed on the worker when it is complete
        public long Received;
        public long Start;
        public float StartedAt;
    }

    public XferClient(IXferLink server, MapCache cache, Func<string, IEnumerable<string>> localCandidates, Action<BlobEntry, string> install,
        Action<string> onFail, TransferProgress? progress = null, Action<Action>? background = null, bool isJoin = true)
    {
        this.isJoin = isJoin;
        this.server = server;
        this.cache = cache;
        this.localCandidates = localCandidates;
        this.install = install;
        this.onFail = onFail;
        Progress = progress ?? TransferProgress.Current;
        this.background = background ?? (work => System.Threading.Tasks.Task.Run(work));
    }

    // ---- start ---------------------------------------------------------------------------------------------------------------------

    /// <summary>The server's profile announced these blobs (in this order: the ids the server uses). <paramref name="hello"/> is what this client told the server it holds.</summary>
    public void Begin(IReadOnlyList<BlobEntry> manifest, HelloInfo hello)
    {
        if (begun) return;
        begun = true;
        blobs = manifest.ToArray();
        installed = new bool[blobs.Length];
        helloHeld = new HashSet<string>(hello.Held, StringComparer.OrdinalIgnoreCase);
        helloPartials = new Dictionary<string, long>(hello.Partials, StringComparer.OrdinalIgnoreCase);
        lastActivity = beganAt = server.Now;

        long total = 0;
        foreach (BlobEntry b in blobs)
        {
            if (b.Length <= 0 || b.Length > Xfer.MaxBlobBytes)
            {
                Fail($"BetterWorlds: the server announced {b.Name} with an unacceptable size ({Xfer.Mb(b.Length)} MB; the limit is {Xfer.MaxBlobBytes / 1048576} MB per file).", keepPart: false);
                return;
            }
            if (!FileHash.IsSha256Hex(b.Sha))
            {
                Fail($"BetterWorlds: the server announced {b.Name} with a malformed checksum.", keepPart: false);
                return;
            }
            total += b.Length;
        }
        if (total > Xfer.MaxTotalBytes)
        {
            Fail($"BetterWorlds: the server's world data is {Xfer.Mb(total)} MB, more than the {Xfer.MaxTotalBytes / 1048576} MB this game accepts.", keepPart: false);
            return;
        }

        bool allMaps = blobs.All(b => b.Kind == "file" || b.Kind == "map");
        Progress.Reset();
        Progress.Active = false;            // the bar appears when a download starts (or when checking local copies takes noticeable time), not for an instant cache hit
        Progress.Phase = "check";
        Progress.Noun = allMaps ? "world maps" : "world data";
        Progress.Total = blobs.Where(b => !helloHeld.Contains(b.Sha)).Sum(b => b.Length);

        locating = true;
        var snapshot = blobs;
        background(() =>
        {
            var found = new List<(int id, string path, bool fromCache)>();
            try
            {
                for (int i = 0; i < snapshot.Length; i++)
                {
                    var hit = Locate(snapshot[i], out bool fromCache);
                    if (hit != null) found.Add((i, hit, fromCache));
                }
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[MapTransfer] Checking local copies failed: {ex.Message}");
            }
            posted.Enqueue(() => OnLocated(found));
        });
    }

    private string? Locate(BlobEntry b, out bool fromCache)
    {
        fromCache = false;
        if (cache.TryGet(b.Sha, b.Length, out string cached))
        {
            if (string.Equals(FileHash.Sha256Hex(cached), b.Sha, StringComparison.OrdinalIgnoreCase)) { fromCache = true; return cached; }
            BetterWorldsDirector.Log?.LogWarning($"[MapTransfer] The cached copy of {b.Name} is damaged; it will be downloaded again.");
            cache.Delete(b.Sha);
        }
        foreach (string path in localCandidates(b.Name))
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length != b.Length) continue;
                if (string.Equals(FileHash.Sha256Hex(path), b.Sha, StringComparison.OrdinalIgnoreCase)) return path;
            }
            catch { /* next candidate */ }
        }
        return null;
    }

    private void OnLocated(List<(int id, string path, bool fromCache)> found)
    {
        if (Failed || Done) return;
        locating = false;
        located = true;
        lastActivity = server.Now;
        foreach (var (id, path, fromCache) in found)
        {
            if (installed[id]) continue;
            if (current != null && current.Id == id) AbandonCurrent(keepPart: false);
            Install(id, path, fromCache);
            if (!helloHeld.Contains(blobs[id].Sha)) SendSimple(Xfer.Skip, blobs[id].Sha);      // it was already on its way: stop it
        }
        // the server told us to load these from the cache, but they are not there (or not intact): ask for them
        foreach (int id in cachedClaims)
            if (!installed[id]) RequestDownload(id);
        // the bar counts what has to be (or was) downloaded: every blob without a local copy, whole
        var local = new HashSet<int>(found.Select(f => f.id));
        Progress.Total = blobs.Select((b, i) => (b, i)).Where(t => !local.Contains(t.i)).Sum(t => t.b.Length);
        Progress.Phase = AllInstalled() ? "install" : "download";
        if (AllInstalled()) Finish();
    }

    private bool AllInstalled()
    {
        if (verifying > 0) return false;
        foreach (bool b in installed) if (!b) return false;
        return true;
    }

    private void Install(int id, string path, bool fromCache)
    {
        BlobEntry b = blobs[id];
        try
        {
            install(b, path);
        }
        catch (Exception ex)
        {
            Fail($"BetterWorlds: could not install {b.Name} ({ex.Message}).", keepPart: false);
            return;
        }
        if (fromCache) cache.MarkInUse(b.Sha);
        installed[id] = true;
    }

    private void RequestDownload(int id)
    {
        if (!needSent.Add(id)) return;
        SendSimple(Xfer.Need, blobs[id].Sha);
    }

    // ---- server messages -----------------------------------------------------------------------------------------------------------

    /// <summary>"Load id X from your cache."</summary>
    public void OnCached(ZPackage pkg)
    {
        if (!begun || Failed || Done) return;
        int id = pkg.ReadInt();
        string sha = pkg.ReadString();
        if (id < 0 || id >= blobs.Length || !string.Equals(blobs[id].Sha, sha, StringComparison.OrdinalIgnoreCase))
        {
            Fail("BetterWorlds: the server referred to a file it never announced.", keepPart: false);
            return;
        }
        lastActivity = server.Now;
        if (installed[id]) return;
        cachedClaims.Add(id);
        if (located) RequestDownload(id);          // our own check found nothing, so the claim of the cache was wrong
    }

    /// <summary>"Waiting for other players' downloads": the server keeps the connection alive and tells us our place.</summary>
    public void OnQueued(ZPackage pkg)
    {
        if (!begun || Failed || Done) return;
        int place = pkg.ReadInt();
        int total = pkg.ReadInt();
        lastActivity = server.Now;
        Progress.QueuePlace = Math.Max(1, place);
        Progress.QueueTotal = Math.Max(total, place);
        Progress.Phase = "queued";
        Progress.Active = true;
    }

    public void OnStart(ZPackage pkg)
    {
        if (!begun || Failed || Done) return;
        int id = pkg.ReadInt();
        string name = pkg.ReadString();
        string kind = pkg.ReadString();
        long length = pkg.ReadLong();
        string sha = pkg.ReadString();
        long offset = pkg.ReadLong();
        lastActivity = server.Now;

        if (id < 0 || id >= blobs.Length || blobs[id].Name != name || blobs[id].Length != length || !string.Equals(blobs[id].Sha, sha, StringComparison.OrdinalIgnoreCase))
        {
            Fail($"BetterWorlds: the server tried to send {name} ({Xfer.Mb(length)} MB), which its profile never announced.", keepPart: false);
            return;
        }
        if (length > Xfer.MaxBlobBytes)
        {
            Fail($"BetterWorlds: the server tried to send {name} at {Xfer.Mb(length)} MB; the limit is {Xfer.MaxBlobBytes / 1048576} MB per file.", keepPart: false);
            return;
        }
        if (installed[id])
        {
            ignoredIds.Add(id);
            SendSimple(Xfer.Skip, sha);
            return;
        }
        if (current != null)
        {
            Fail($"BetterWorlds: the server started {name} before it finished {current.E.Name}.", keepPart: true);
            return;
        }
        if (offset < 0 || offset >= length || (offset > 0 && (!helloPartials.TryGetValue(sha, out long held) || held < offset)))
        {
            Fail($"BetterWorlds: the server tried to resume {name} at an offset this game did not ask for.", keepPart: false);
            return;
        }

        try
        {
            System.IO.Directory.CreateDirectory(cache.Directory);
            long stillNeeded = 0;
            for (int i = 0; i < blobs.Length; i++) if (!installed[i]) stillNeeded += blobs[i].Length;
            long free = cache.FreeBytes();
            if (free < stillNeeded - Math.Max(0, offset) + 64L * 1024 * 1024)
            {
                Fail($"BetterWorlds: not enough disk space for the world data: it needs about {Xfer.Mb(stillNeeded)} MB and only {Xfer.Mb(Math.Max(0, free))} MB are free where the cache lives ({cache.Directory}). Free some space and reconnect.", keepPart: true);
                return;
            }

            string part = cache.PartPathOf(sha);
            SHA256? hash = null;
            FileStream fs;
            if (offset > 0)
            {
                // resume: this process' own part, or the largest orphan of a dead one; its bytes are hashed together with the rest on the worker at the end
                string? adopted = cache.AdoptPart(sha, out long adoptedLength);
                if (adopted == null || adoptedLength < offset) throw new IOException("the partly received file is no longer there");
                fs = new FileStream(adopted, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                fs.SetLength(offset);
                fs.Position = offset;
                Progress.Done += offset;
            }
            else
            {
                hash = SHA256.Create();
                fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read);
            }
            current = new Receiving { Id = id, E = blobs[id], Fs = fs, Hash = hash, Received = offset, Start = offset, StartedAt = server.Now };
        }
        catch (Exception ex)
        {
            cache.DeletePart(sha);
            Fail($"BetterWorlds: could not write the map cache ({ex.Message}).", keepPart: false);
            return;
        }
        Progress.Phase = "download";
        Progress.File = name;
        Progress.Active = true;
    }

    public void OnPacket(ZPackage pkg)
    {
        if (!begun || Failed || Done) return;
        int id = pkg.ReadInt();
        long offset = pkg.ReadLong();
        int crc = pkg.ReadInt();
        byte[] bytes = pkg.ReadByteArray();
        lastActivity = server.Now;
        if (ignoredIds.Contains(id)) return;
        Receiving? r = current;
        if (r == null || r.Id != id)
        {
            // a packet for a blob we dropped (we found a copy meanwhile) is expected for a moment
            if (id >= 0 && id < blobs.Length && installed[id]) return;
            Fail("BetterWorlds: the server sent data for a file it had not started.", keepPart: true);
            return;
        }
        if (offset != r.Received)
        {
            Fail($"BetterWorlds: {r.E.Name} arrived out of order. Reconnect to try again.", keepPart: true);
            return;
        }
        if (bytes.Length == 0 || bytes.Length > Xfer.ChunkBytes || r.Received + bytes.Length > r.E.Length)
        {
            Fail($"BetterWorlds: the server sent more of {r.E.Name} than it announced.", keepPart: false);
            return;
        }
        if ((int)Xfer.Crc32(bytes, 0, bytes.Length) != crc)
        {
            Fail($"BetterWorlds: a piece of {r.E.Name} arrived damaged. Reconnect to try again.", keepPart: true);
            return;
        }
        try
        {
            r.Fs.Write(bytes, 0, bytes.Length);
        }
        catch (Exception ex)
        {
            Fail($"BetterWorlds: could not write the map cache ({ex.Message}).", keepPart: true);
            return;
        }
        r.Hash?.TransformBlock(bytes, 0, bytes.Length, null, 0);
        r.Received += bytes.Length;
        BytesReceived += bytes.Length;
        Progress.Done += bytes.Length;
        if (r.Received == r.E.Length) CompleteCurrent();
    }

    private void CompleteCurrent()
    {
        Receiving r = current!;
        current = null;
        try
        {
            r.Fs.Flush();
            r.Fs.Dispose();
        }
        catch (Exception ex)
        {
            cache.DeletePart(r.E.Sha);
            Fail($"BetterWorlds: could not store {r.E.Name} in the map cache ({ex.Message}).", keepPart: false);
            return;
        }
        if (r.Hash == null)
        {
            // a resumed download: hash the whole file off the main thread
            verifying++;
            string part = cache.PartPathOf(r.E.Sha);
            background(() =>
            {
                string? got = null;
                try
                {
                    using var fs = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var sha = SHA256.Create();
                    got = FileHash.Hex(sha.ComputeHash(fs));
                }
                catch { /* reported as a mismatch */ }
                posted.Enqueue(() => { verifying--; FinishReceived(r, got); });
            });
            return;
        }
        r.Hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        string hex = FileHash.Hex(r.Hash.Hash!);
        r.Hash.Dispose();
        FinishReceived(r, hex);
    }

    private void FinishReceived(Receiving r, string? got)
    {
        if (Failed || Done) return;
        try
        {
            if (got == null || !string.Equals(got, r.E.Sha, StringComparison.OrdinalIgnoreCase))
            {
                cache.DeletePart(r.E.Sha);
                Fail($"BetterWorlds: {r.E.Name} arrived damaged (checksum mismatch). Reconnect to try again.", keepPart: false);
                return;
            }
            string path = cache.Commit(r.E.Sha, r.E.Length, r.E.Name, r.E.Kind);
            Install(r.Id, path, fromCache: false);
            if (Failed) return;
            BetterWorldsDirector.Log?.LogInfo($"[MapTransfer] Received {r.E.Name} ({Xfer.Mb(r.E.Length)} MB) in {Math.Max(server.Now - r.StartedAt, 0.001f):0.0} s.");
        }
        catch (Exception ex)
        {
            cache.DeletePart(r.E.Sha);
            Fail($"BetterWorlds: could not store {r.E.Name} in the map cache ({ex.Message}).", keepPart: false);
            return;
        }
        if (located && AllInstalled()) Finish();
    }

    // ---- every frame ---------------------------------------------------------------------------------------------------------------

    public void Pump()
    {
        while (posted.TryDequeue(out Action? a)) a();
        if (!begun || Done || Failed) return;
        if (!server.Connected)
        {
            Fail("BetterWorlds: the connection to the server was lost while the world data was being sent. Reconnect to continue where it stopped.", keepPart: true);
            return;
        }
        if (locating || verifying > 0)
        {
            lastActivity = server.Now;                      // hashing a big local file is not a stall
            if (server.Now - beganAt > 0.75f) Progress.Active = true;
        }
        else if (server.Now - lastActivity > Xfer.StallSeconds)
            Fail($"BetterWorlds: the server stopped sending the world data (nothing for {Xfer.StallSeconds:0} s). Reconnect to continue where it stopped.", keepPart: true);
    }

    // ---- ending --------------------------------------------------------------------------------------------------------------------

    private void Finish()
    {
        if (Done || Failed) return;
        Done = true;
        // a join that really transferred (or took a while) shows "starting the world..." until the vanilla PeerInfo arrives; an instant cache hit shows nothing
        bool showStart = isJoin && (BytesReceived > 0 || server.Now - beganAt > 0.75f);
        Progress.Active = showStart;
        if (showStart) Progress.Phase = "start";
        cache.Flush();
        server.Send(Xfer.Ready, new ZPackage());
    }

    private void AbandonCurrent(bool keepPart)
    {
        Receiving? r = current;
        if (r == null) return;
        current = null;
        ignoredIds.Add(r.Id);
        try { r.Fs.Flush(); r.Fs.Dispose(); r.Hash?.Dispose(); } catch { /* closing */ }
        if (!keepPart) cache.DeletePart(r.E.Sha);
        Progress.Done = Math.Max(0, Progress.Done - r.Received);
    }

    /// <summary>The connection ended or the game left the server: stop quietly (the partly received file stays for the next time).</summary>
    public void Close()
    {
        if (current != null) AbandonCurrent(keepPart: true);
        Progress.Active = false;
        begun = false;
    }

    private void Fail(string reason, bool keepPart)
    {
        if (Failed || Done) return;
        Failed = true;
        FailReason = reason;
        if (current != null) AbandonCurrent(keepPart);
        Progress.Active = false;
        try
        {
            if (server.Connected)
            {
                var pkg = new ZPackage();
                pkg.Write(reason);
                server.Send(Xfer.Failed, pkg);
            }
        }
        catch { /* the connection is going anyway */ }
        onFail(reason);
    }

    private void SendSimple(string method, string sha)
    {
        var pkg = new ZPackage();
        pkg.Write(sha);
        server.Send(method, pkg);
    }
}
