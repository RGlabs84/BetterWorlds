// New for BetterWorlds (P2/P11, design 5.3 "new proofs" a). The layer travels as one world blob over the Director's back channel; these checks drive the REAL transfer code
// (XferClient, ServerJoin, MapCache) through the Director's simulated wire, with VALtima's real layers as the payload, and the commands' view of the push (BakedTransport).
// Better Continents' BakedTransfer, BakedCache and BakedPatch are not ported: their intent (join miss and hit, resume, damage, ceilings, a late joiner, the order of the join)
// is what is proved here, against this channel.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Bakes;
using BetterWorlds.Director.Core;

namespace BakesHarness;

internal static partial class Tests
{
  private const long Gib = 1L << 30;

  private static BlobEntry LayerBlob(byte[] data) =>
    new() { Name = BakedDelivery.BlobName, Kind = BakedDelivery.BlobKind, Bytes = data, Length = data.Length, Sha = FileHash.Sha256Hex(data), AffectsWorldgen = true };

  private static string DeliveryDir(string name)
  {
    string d = Path.Combine(Work, "dl-" + name + "-" + (++fixtureCount));
    Directory.CreateDirectory(d);
    return d;
  }

  // The layers the delivery is proved with: a synthetic one of a few hundred KB that is always there, VALtima's 2.78 MB file, and the 12.5 MB one of world2.
  private static List<(string Label, byte[] Bytes)> DeliveryPayloads()
  {
    var list = new List<(string, byte[])>();
    var synthetic = FxCompiler([FxWall(), FxDoor(), FxRoof(), FxGate(), FxBeam()], 0, 3000, Enumerable.Range(0, 24).Select(i => new ZoneKey(i % 6, i / 6)).ToArray());
    list.Add(("synthetic layer", BytesOf(synthetic)));
    var v = Valtima();
    if (v != null)
      list.Add(("VALtima's 16k layer", v));
    string big = Environment.GetEnvironmentVariable("BW_VALTIMA_BIG")
      ?? Path.Combine(Program.BuildPath("RepoDir") ?? ".", "..", "ValtimaOnline", "worlds", "world2", "placements.bcp");
    if (File.Exists(big))
      list.Add(("VALtima world2 layer", File.ReadAllBytes(big)));
    else
      System.Console.WriteLine($"SKIPPED the 12.5 MB world2 layer: {big} is not here");
    return list;
  }

  private static void DeliveryJoinTest()
  {
    Section("delivery: a join takes the layer over the back channel (miss), from the cache (hit), and resumes");
    foreach (var (label, data) in DeliveryPayloads())
    {
      var source = BakedLayer.Read(data, data.Length, ZoneRange.Format);
      var blobs = new List<BlobEntry> { LayerBlob(data) };
      int chunks = (data.Length + Xfer.ChunkBytes - 1) / Xfer.ChunkBytes;
      string dir = DeliveryDir("miss");
      StreamSlots.Reset();
      var w = new SimWorld();
      var j = SimJoin.Start(w, "bob", dir, Gib, blobs, new HelloInfo());
      int ticks = w.RunUntil(() => j.Result.Released, 40000);
      C(j.Result.Released && j.Fails.Count == 0 && j.Result.Streamed == 1, $"{label} ({data.Length:N0} bytes): a join miss streams it and releases the join in {ticks} ticks");
      C(j.S.Count(Xfer.Packet) == chunks && j.Client.BytesReceived == data.Length && j.Result.BytesSent == data.Length, $"{chunks} chunks of {Xfer.ChunkBytes / 1024} KiB, every byte once");
      C(j.S.MaxFlightBytes <= 3 * Xfer.ChunkBytes + 4096, $"at most two chunks are in flight (max {j.S.MaxFlightBytes / 1024} KiB)");
      var installed = j.Installed[BakedDelivery.BlobName];
      var bytes = File.ReadAllBytes(installed);
      C(FileHash.Sha256Hex(bytes) == blobs[0].Sha && blobs[0].Sha == source.Id, "the client's SHA-256 is the server's, and it is the layer's own id");
      var read = BakedLayer.Read(bytes, bytes.Length, ZoneRange.Format);
      C(read.Placements == source.Placements && read.Zones.Count == source.Zones.Count && read.Revision == source.Revision && read.Id == source.Id, "and BakedLayer.Read of the installed bytes is the same layer");
      C(Directory.GetFiles(dir, "*", SearchOption.AllDirectories).All(f => f.StartsWith(dir)) && !Directory.GetFiles(dir, "*.part").Any(), "nothing is written outside the cache folder, and no part file is left");
      if (label.StartsWith("synthetic"))
        C(Differ(source, read) == null, "the layer is the same record for record");

      // A rejoin at the same layer: the cache has it, nothing moves.
      var hello = new HelloInfo();
      foreach (string sha in new MapCache(dir, () => Gib).Hashes())
        hello.Held.Add(sha);
      StreamSlots.Reset();
      var w2 = new SimWorld();
      var j2 = SimJoin.Start(w2, "bob-again", dir, Gib, blobs, hello);
      int ticks2 = w2.RunUntil(() => j2.Result.Released, 500);
      C(j2.Result.Released && j2.Result.CacheHits == 1 && j2.S.Count(Xfer.Packet) == 0 && j2.Client.BytesReceived == 0 && ticks2 <= 8, $"a rejoin at the same layer: from the cache, zero packets, {ticks2} ticks");

      // The link is cut after k packets: 1, the middle, the last but one. The reconnect moves only the rest.
      foreach (int k in new[] { 1, Math.Max(2, chunks / 2), Math.Max(2, chunks - 1) })
      {
        if (chunks < 3 && k > 1)
          continue;
        string cdir = DeliveryDir("cut");
        StreamSlots.Reset();
        var w3 = new SimWorld();
        var cut = SimJoin.Start(w3, "dropper", cdir, Gib, blobs, new HelloInfo());
        w3.RunUntil(() => cut.S.Count(Xfer.Packet) >= k, 40000);
        if (k == 1)
          w3.RunUntil(() => cut.Client.BytesReceived > 0, 40000); // the packet is on the wire when the server has sent it, and in the file when the client has it
        cut.S.Close();
        w3.RunUntil(() => cut.Fails.Count > 0, 200);
        long got = cut.Client.BytesReceived;
        C(cut.Fails.Count == 1 && !cut.Result.Released && got > 0 && got < data.Length, $"cut after {k} packets: the client reports it, {got:N0} of {data.Length:N0} bytes are kept as a partial file");
        StreamSlots.Reset();
        var w4 = new SimWorld();
        var back = SimJoin.Resume(w4, "dropper-back", cut, blobs, Gib);
        w4.RunUntil(() => back.Result.Released, 40000);
        C(back.Result.Released && back.Fails.Count == 0 && FileHash.Sha256Hex(File.ReadAllBytes(back.Installed[BakedDelivery.BlobName])) == blobs[0].Sha, $"the reconnect after {k} finishes the file, and the SHA-256 matches");
        if (got <= Xfer.ChunkBytes)
        {
          // The Director's rule (Xfer.ResumeOffset): one packet or less held is not worth a resume; the file comes again whole.
          C(back.Result.BytesSent == data.Length && !back.Log.Any(l => l.Contains("resumed at")), $"a single packet held ({got:N0} bytes) is not resumed: the whole file comes again ({back.Result.BytesSent:N0} bytes)");
          continue;
        }
        C(back.Result.BytesSent < data.Length && back.Result.BytesSent + got >= data.Length, $"only the rest moved ({back.Result.BytesSent:N0} bytes the second time, {got:N0} the first)");
        C(back.Log.Any(l => l.Contains("resumed at")), "the server says it resumed");
      }
    }
  }

  private static void DeliveryChangedLayerTest()
  {
    Section("delivery: a changed layer is another file; damage is caught; nothing half-installed becomes current");
    var a = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0, 4000, Enumerable.Range(0, 16).Select(i => new ZoneKey(i % 4, i / 4)).ToArray());
    var b = FxCompiler([FxWall(), FxDoor(), FxRoof()], 1, 4000, Enumerable.Range(0, 16).Select(i => new ZoneKey(i % 4, i / 4)).ToArray());
    var dataA = BytesOf(a);
    var dataB = BytesOf(b);
    C(dataA.Length > 3 * Xfer.ChunkBytes && a.Id != b.Id, $"(two layers of {dataA.Length:N0} and {dataB.Length:N0} bytes with different ids)");
    string dir = DeliveryDir("changed");
    StreamSlots.Reset();
    var w = new SimWorld();
    var first = SimJoin.Start(w, "bob", dir, Gib, new List<BlobEntry> { LayerBlob(dataA) }, new HelloInfo());
    w.RunUntil(() => first.Client.BytesReceived >= 2 * Xfer.ChunkBytes, 2000);
    first.S.Close();
    w.RunUntil(() => first.Fails.Count > 0, 200);

    // The server now serves layer B (a rebake while the player was away). The partial of A must not be spliced into B.
    StreamSlots.Reset();
    var w2 = new SimWorld();
    var back = SimJoin.Resume(w2, "bob-back", first, new List<BlobEntry> { LayerBlob(dataB) }, Gib);
    w2.RunUntil(() => back.Result.Released, 40000);
    var installed = File.ReadAllBytes(back.Installed[BakedDelivery.BlobName]);
    C(back.Result.Released && installed.SequenceEqual(dataB) && FileHash.Sha256Hex(installed) == b.Id && back.Result.BytesSent == dataB.Length,
      "resume with a CHANGED layer: the old partial is not spliced in; the whole new layer is sent and equals it");

    // A flipped byte in a packet.
    StreamSlots.Reset();
    var w3 = new SimWorld();
    var bad = SimJoin.Start(w3, "bitflip", DeliveryDir("flip"), Gib, new List<BlobEntry> { LayerBlob(dataA) }, new HelloInfo());
    bad.S.Filter = (m, bytes, idx) => { if (m == Xfer.Packet && idx == 3) { var c = (byte[])bytes.Clone(); c[20 + 50] ^= 0xFF; return c; } return bytes; };
    w3.RunUntil(() => bad.Fails.Count > 0, 4000);
    C(bad.Fails.Count == 1 && bad.Fails[0].Contains("arrived damaged") && bad.Installed.Count == 0 && !bad.Events.Contains("ready"), "a packet with a flipped byte fails its CRC; nothing is installed and the client is not ready: " + (bad.Fails.Count > 0 ? bad.Fails[0] : "-"));

    // A packet whose CRC is right but whose content is not the announced layer: the whole-file SHA-256 refuses it.
    StreamSlots.Reset();
    var w4 = new SimWorld();
    var evil = SimJoin.Start(w4, "evil", DeliveryDir("evil"), Gib, new List<BlobEntry> { LayerBlob(dataA) }, new HelloInfo());
    evil.S.Filter = (m, bytes, idx) =>
    {
      if (m != Xfer.Packet || idx != 2)
        return bytes;
      var p = new ZPackage(bytes);
      int id = p.ReadInt();
      long off = p.ReadLong();
      p.ReadInt();
      byte[] d = p.ReadByteArray();
      d[7] ^= 1;
      var np = new ZPackage();
      np.Write(id);
      np.Write(off);
      np.Write((int)Xfer.Crc32(d, 0, d.Length));
      np.Write(d);
      return np.GetArray();
    };
    w4.RunUntil(() => evil.Fails.Count > 0, 4000);
    C(evil.Fails.Count == 1 && evil.Fails[0].Contains("checksum mismatch") && evil.Installed.Count == 0 && new MapCache(evil.Cache.Directory, () => Gib).Hashes().Count == 0, "tampered content with a valid CRC is refused by the SHA-256: nothing is cached");

    // And a layer that arrives whole but is not a layer: the client's reader refuses it, and the client keeps the layer it has.
    BakedLayerStore.ResetForTests();
    var junk = new byte[4096];
    new Random(5).NextBytes(junk);
    C(Refuses(() => BakedLayer.Read(junk, junk.Length, ZoneRange.Format), "CRC"), "bytes that are no layer are refused by the reader (a store that held a layer keeps it)");
  }

  private static void DeliveryCeilingsTest()
  {
    Section("delivery: the ceilings agree");
    C(BakedFormat.MaxLayer == Xfer.MaxBlobBytes, $"a layer's ceiling ({BakedFormat.MaxLayer / (1024 * 1024)} MiB) is the back channel's blob ceiling ({Xfer.MaxBlobBytes / (1024 * 1024)} MiB)");
    C(BakedFormat.MaxLayer == (int)WorldConfigStore.MaxReadBytes, "and the longest file the store reads");
    var huge = new byte[BakedFormat.MaxLayer + 1];
    C(Refuses(() => BakedLayer.Read(huge, huge.Length, ZoneRange.Format), "256"), "one byte more is refused by the reader");
    huge = null;

    Section("delivery: the blob's bytes are the current layer's");
    BakedLayerStore.ResetForTests();
    C(BakedDelivery.ProduceBytes().Length == 0, "with no layer the producer gives nothing");
    var layer = FxCompiler([FxWall(), FxDoor()], 0);
    BakedLayerStore.Set(layer, null);
    C(BakedDelivery.ProduceBytes().SequenceEqual(BytesOf(layer)) && ReferenceEquals(BakedDelivery.ProduceBytes(), layer.Bytes), "with a layer, exactly its bytes (the same array, no copy)");
    var longer = new byte[layer.Length + 100];
    Buffer.BlockCopy(layer.Bytes, 0, longer, 0, layer.Length);
    var shortRead = BakedLayer.Read(longer, layer.Length, ZoneRange.Format);
    BakedLayerStore.Set(shortRead, null);
    C(BakedDelivery.ProduceBytes().Length == layer.Length && BakedDelivery.ProduceBytes().SequenceEqual(BytesOf(layer)), "a layer read from a longer buffer gives exactly its own length");
    BakedLayerStore.ResetForTests();
  }

  private static void DeliveryPushTest()
  {
    Section("delivery: pushing a rebake to the players (the commands' view of WorldDataPush)");
    BakedLayerStore.ResetForTests();
    BakedStorage.ResetForTests();
    double now = 0;
    BakedTransport.Clock = () => now;
    BakedTransport.WaitSeconds = 30.0;
    var layer = FxCompiler([FxWall(), FxDoor()], 0);
    var change = new LayerChange { Layer = layer, Changed = null, Revision = layer.Revision, Bytes = layer.Length };
    BakePush push = null;
    string Run(Func<double, bool> acked, Action<double> tick = null)
    {
      push = null;
      var transport = new BakedTransport();
      var routine = transport.Push(change, p => push = p);
      int guard = 0;
      while (routine.MoveNext() && guard++ < 100000)
      {
        now += 0.5;
        tick?.Invoke(now);
      }
      return push?.Summary ?? "";
    }

    var peers = new List<WorldDataPeer>
    {
      new() { Name = "Ann", Ready = true, Modules = new[] { ("BetterBakes", BetterBakesModule.ModVersion) } },
      new() { Name = "Bob", Ready = true, Modules = new[] { ("BetterLands", "9") } },
      new() { Name = "Cy", Ready = false, Modules = new[] { ("BetterBakes", BetterBakesModule.ModVersion) } },
    };
    DirectorFacades.PeersSource = () => peers;
    var transport0 = new BakedTransport();
    C(transport0.Players == 2 && transport0.PlayersWithoutPlugin.SequenceEqual(new[] { "Bob" }), "the commands see the players who are in (not Cy, still joining) and who of them lacks the plugin");

    // No facade answer: said, not thrown.
    DirectorFacades.PushSource = name => throw new InvalidOperationException("no data push");
    BakedStorage.BeginHostAt(Fresh("push"), false, Fresh("push-t"));
    string text = Run(_ => true);
    C(text.Contains("could not be sent") && text.Contains("no data push") && text.Contains("when they next join"), "a push that cannot go says so and that the players get the layer when they join: " + text);

    // Everyone answers after 3 s.
    int queuedFor = 7;
    DirectorFacades.PushSource = name => new WorldDataPushResult { Version = queuedFor, Queued = 1, SkippedMissingModule = new[] { "Bob" }, NotReady = new[] { "Cy" } };
    double began = 0;
    DirectorFacades.AckedSource = version => version == queuedFor && now - began >= 3.0 ? (true, Array.Empty<string>()) : (false, new[] { "Ann" });
    now = 100; began = 100;
    text = Run(_ => true);
    C(text.Contains($"layer revision {layer.Revision} sent to 1 player; 1 of 1 ready in 3.0 s") && text.Contains("Bob lacks Better Bakes and was not sent it"), "everyone answers: the summary counts them and names the player who lacks the plugin: " + text);

    // Someone does not answer: the wait ends 30 s after the send and the straggler is named.
    DirectorFacades.AckedSource = version => (false, new[] { "Ann" });
    now = 200;
    text = Run(_ => false);
    C(text.Contains("0 of 1 ready in 30.") && text.Contains("no answer in 30 s from Ann") && text.Contains("the operation went on without them") && now >= 230, "a silent player ends the wait after 30 s and is named: " + text);

    // Nobody is queued.
    DirectorFacades.PushSource = name => new WorldDataPushResult { Version = 0, Queued = 0, SkippedMissingModule = new[] { "Bob" } };
    text = Run(_ => true);
    C(text.Contains("no player to send it to") && text.Contains("Bob lacks Better Bakes and cannot join this world"), "nobody to send to: said, with the player who cannot join: " + text);
    peers.Clear();
    DirectorFacades.PushSource = name => new WorldDataPushResult();
    text = Run(_ => true);
    C(text.Contains("no player to send it to") && !text.Contains("lack"), "an empty server: no player");

    // A change that leaves no layer has nothing to send.
    var none = new LayerChange { Layer = null };
    push = null;
    var r = new BakedTransport().Push(none, p => push = p);
    while (r.MoveNext()) { }
    C(push != null && push.Summary == "no layer is left to send", "a world left with no layer sends nothing");
    BakedTransport.Clock = () => 0.0;
  }
}
