// New for BetterWorlds (P2/P11): the Director's offline simulation of the world-data transfer (two endpoints joined by a wire with a flight queue), taken from the Director's own
// harness (scratchpad fix/director/harness/Sim.cs) so that the layer's delivery is proved with the real transfer code: XferClient, ServerJoin, MapCache, the same
// seams Better Continents' ServerTransfer tests used (its protocol is replaced by this channel).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Director.Core;

namespace BakesHarness;


// Simulated two-endpoint link for the world-data transfer (the same seam Better Continents' tests use): what one end sends sits in a flight queue until
// the wire delivers it to the other end's inbox; the number of bytes in flight is the "socket send queue". A scheduler steps every coroutine once per tick.

class SimClock { public float Now; }

class SimEnd : IXferLink
{
    public readonly string Name;
    public SimEnd Peer = null!;
    public readonly SimClock Clock;
    public bool Open = true;
    public readonly List<(string m, byte[] b)> Flight = new();
    public int FlightBytes;
    public readonly Queue<(string m, byte[] b)> Inbox = new();
    public readonly Dictionary<string, Action<ZPackage>> Handlers = new();
    public Func<string, byte[], int, byte[]?>? Filter;
    public readonly Dictionary<string, int> Counts = new();
    public int MaxFlightBytes;
    public int Raised, Restored;

    public SimEnd(string name, SimClock clock) { Name = name; Clock = clock; }

    public bool Connected => Open && Peer.Open;
    public int MaxQueuedChunks { get; set; } = 2;
    public void Send(string method, ZPackage pkg)
    {
        if (!Connected) return;
        byte[] b = pkg.GetArray();
        Flight.Add((method, b));
        FlightBytes += b.Length;
        MaxFlightBytes = Math.Max(MaxFlightBytes, FlightBytes);
        Counts[method] = Counts.TryGetValue(method, out int c) ? c + 1 : 1;
    }
    public int SendQueueSize => FlightBytes;
    public void Flush() { }
    public float Now => Clock.Now;
    public bool RaiseSendRate(string what, long length) { Raised++; return true; }
    public void RestoreSendRate(string why) { Restored++; }
    public int Count(string m) => Counts.TryGetValue(m, out int c) ? c : 0;

    public void Deliver(int budget)
    {
        if (!Connected) return;
        while (Flight.Count > 0 && budget > 0)
        {
            var (m, b) = Flight[0];
            Flight.RemoveAt(0);
            FlightBytes -= b.Length;
            budget -= b.Length;
            int idx = delivered.TryGetValue(m, out int d) ? d : 0;
            delivered[m] = idx + 1;
            byte[]? arrives = Filter == null ? b : Filter(m, b, idx);
            if (arrives != null) Peer.Inbox.Enqueue((m, arrives));
        }
    }
    private readonly Dictionary<string, int> delivered = new();

    public void Dispatch()
    {
        while (Inbox.Count > 0 && Open)
        {
            var (m, b) = Inbox.Dequeue();
            if (Handlers.TryGetValue(m, out var h)) h(new ZPackage(b));
        }
    }

    public void Close()
    {
        Open = false; Peer.Open = false;
        Flight.Clear(); FlightBytes = 0; Peer.Flight.Clear(); Peer.FlightBytes = 0;
        Inbox.Clear(); Peer.Inbox.Clear();
    }
}

class SimWorld
{
    public readonly SimClock Clock = new();
    public float Dt = 1f / 30f;
    public int Budget = 256 * 1024;
    public readonly List<SimEnd> Ends = new();
    public readonly List<IEnumerator> Routines = new();
    public readonly List<Action> Pumps = new();

    public (SimEnd server, SimEnd client) Wire(string name)
    {
        var s = new SimEnd(name + "/server", Clock);
        var c = new SimEnd(name + "/client", Clock);
        s.Peer = c; c.Peer = s;
        Ends.Add(s); Ends.Add(c);
        return (s, c);
    }

    public void Start(IEnumerator routine) => Routines.Add(routine);

    public void Tick()
    {
        Clock.Now += Dt;
        foreach (var e in Ends) e.Deliver(Budget);
        foreach (var e in Ends) e.Dispatch();
        for (int i = Routines.Count - 1; i >= 0; i--)
            if (!Routines[i].MoveNext()) Routines.RemoveAt(i);
        foreach (var p in Pumps.ToArray()) p();
    }

    public int RunUntil(Func<bool> done, int maxTicks)
    {
        int t = 0;
        while (!done() && t < maxTicks) { Tick(); t++; }
        return t;
    }
}

/// <summary>One joining client against one server, over a simulated wire.</summary>
class SimJoin
{
    public SimEnd S = null!, C = null!;
    public MapCache Cache = null!;
    public XferClient Client = null!;
    public ServerPeerState State = new();
    public JoinResult Result = new();
    public List<BlobEntry> Blobs = null!;
    public HelloInfo Hello = null!;
    public readonly List<string> Log = new();
    public readonly List<string> Events = new();
    public readonly List<string> Kicks = new();
    public readonly List<string> Fails = new();
    public readonly Dictionary<string, string> Installed = new();
    public readonly List<int> Percents = new();
    public TransferProgress Progress = new();

    public static SimJoin Start(SimWorld w, string name, string cacheDir, long capBytes, List<BlobEntry> blobs, HelloInfo? hello,
        Func<string, IEnumerable<string>>? local = null, bool withClient = true, Func<BlobEntry, Stream?>? open = null,
        (SimEnd server, SimEnd client)? wire = null, Action? sendProfile = null,
        string endpoint = "", bool safe = false, Func<SendResult, IEnumerator>? pacedProfile = null, float rate = 153600f)
    {
        var j = new SimJoin { Blobs = blobs, Hello = hello ?? new HelloInfo() };
        (j.S, j.C) = wire ?? w.Wire(name);
        j.State.Hello = j.Hello;
        j.Cache = new MapCache(cacheDir, () => capBytes);
        if (withClient)
        {
            j.Client = new XferClient(j.C, j.Cache, local ?? (n => Array.Empty<string>()),
                (b, path) => j.Installed[b.Name] = path, why => j.Fails.Add(why), j.Progress, work => work());
            j.C.Handlers[Xfer.Cached] = p => j.Client.OnCached(p);
            j.C.Handlers[Xfer.Start] = p => j.Client.OnStart(p);
            j.C.Handlers[Xfer.Packet] = p => j.Client.OnPacket(p);
            j.C.Handlers[Xfer.Queued] = p => j.Client.OnQueued(p);
            w.Pumps.Add(() => { j.Client.Pump(); j.Percents.Add(j.Progress.Percent); });
        }
        j.S.Handlers[Xfer.Skip] = p => j.State.OnSkip(p.ReadString());
        j.S.Handlers[Xfer.Need] = p => j.State.OnNeed(p.ReadString());
        j.S.Handlers[Xfer.Ready] = p => { j.State.Ready = true; j.Events.Add("ready"); };
        j.S.Handlers[Xfer.Failed] = p => j.State.ClientFailure = p.ReadString();
        var args = new JoinArgs
        {
            Link = j.S, State = j.State, Blobs = blobs, Who = name,
            SendProfile = () => { j.Events.Add("profile"); if (sendProfile != null) sendProfile(); else if (withClient) j.Client.Begin(blobs, j.Hello); },
            Release = () => j.Events.Add("release"),
            Kick = why => j.Kicks.Add(why),
            Open = open ?? (b => b.Bytes != null ? new MemoryStream(b.Bytes, false) : (b.Path != null ? new FileStream(b.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null)),
            Log = m => j.Log.Add(m),
            EndpointKey = endpoint,
            SendProfilePaced = pacedProfile,
            RateBytesPerSecond = rate
        };
        w.Start(safe ? ServerJoin.RunSafe(args, j.Result) : ServerJoin.Run(args, j.Result));
        return j;
    }

    public static SimJoin Resume(SimWorld w, string name, SimJoin previous, List<BlobEntry> blobs, long capBytes)
    {
        var hello = new HelloInfo();
        var cache = new MapCache(previous.Cache.Directory, () => capBytes);
        foreach (var sha in cache.Hashes()) hello.Held.Add(sha);
        foreach (var (sha, bytes) in cache.Partials()) hello.Partials[sha] = bytes;
        return Start(w, name, previous.Cache.Directory, capBytes, blobs, hello);
    }
}
