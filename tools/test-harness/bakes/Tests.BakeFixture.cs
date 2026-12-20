// New for BetterWorlds (the Bakes harness). The stand-ins the command and storage tests run the whole runner against: the real LayerPort, the real storage
// on a folder of the run's own, and fakes for the players, the live pieces and the world's objects.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

// The players: counts what was pushed, in what order relative to the disk and the snapshot.
internal sealed class FakeTransport : IBakeTransport
{
  public string Unavailable { get; set; }
  public int Players { get; set; }
  public List<string> Without { get; } = [];
  public IReadOnlyList<string> PlayersWithoutPlugin => Without;
  public List<string> Events;
  public string FolderForDiskCheck;
  public int Pushes;

  public IEnumerator Push(LayerChange change, Action<BakePush> done)
  {
    Pushes++;
    if (change.Layer == null)
    {
      Events?.Add("push none");
      done(new BakePush { Summary = "no layer is left to send" });
      yield break;
    }
    // The order of design 3.7: by the time the players are told, the layer is on the disk and is this machine's current one.
    bool onDisk = FolderForDiskCheck != null && File.Exists(Path.Combine(FolderForDiskCheck, "placements.bcp"))
      && File.ReadAllBytes(Path.Combine(FolderForDiskCheck, "placements.bcp")).AsSpan().SequenceEqual(change.Layer.Bytes.AsSpan(0, change.Layer.Length));
    bool current = ReferenceEquals(BakedLayerStore.Current, change.Layer);
    Events?.Add($"push r{change.Revision} disk={(onDisk ? "ok" : "NO")} current={(current ? "ok" : "NO")}");
    yield return null;
    done(new BakePush { Summary = $"layer revision {change.Revision} sent to {Players} players", Seconds = 0.1 });
  }
}

// The live pieces' reconciliation: records that it was asked, with the layers it was asked about.
internal sealed class FakeReconcile : IBakeReconcile
{
  public List<string> Events;
  public int Previews;
  public List<(uint Before, uint After)> Runs = [];
  public bool Throw;

  public IEnumerator Run(BakedLayer old, LayerChange change, Action<string> say)
  {
    Runs.Add((old?.Revision ?? 0, change.Layer?.Revision ?? 0));
    Events?.Add(change.Layer == null ? "reconcile none" : $"reconcile r{change.Revision}");
    yield return null;
    if (Throw)
      throw new InvalidOperationException("the planner broke");
    say("Baked pieces reconciled: 0 seeded, 0 removed, 3 kept.");
  }

  public IEnumerator Preview(BakedLayer old, BakedLayer next, Action<string> say)
  {
    Previews++;
    yield return null;
    say("The live pieces would follow: 3 kept.");
  }
}

// The world's objects, for check.
internal sealed class FakeWorld : IBakeWorldView
{
  public bool Ready { get; set; } = true;
  public readonly List<(string Name, float X, float Y, float Z, float RotY)> Objects = [];
  public int PrefabOf(string name) => name.GetStableHashCode();

  public void Gather(IReadOnlyList<ZoneKey> zones, List<WorldObject> into)
  {
    foreach (var o in Objects)
      if (zones.Contains(ZoneKey.OfPoint(o.X, o.Z)))
        into.Add(new WorldObject { Prefab = o.Name.GetStableHashCode(), X = o.X, Y = o.Y, Z = o.Z, RotY = o.RotY });
  }
}

internal sealed class BakeFx
{
  public string Root, Folder, Templates;
  public readonly List<string> Said = [];
  public readonly List<string> Events = [];
  public readonly FakeTransport Transport = new();
  public readonly FakeReconcile Reconcile = new();
  public readonly FakeWorld World = new();
  public double Clock;
  public bool WorldReady = true;
  public BakeContext Ctx;
  public BakedLayer Layer => BakedLayerStore.Current;
  public string Said1 => string.Join("\n", Said);

  public BakeContext MakeContext(string name = "bw_bake") => new()
  {
    WorldReady = () => WorldReady,
    Layer = new LayerPort(),
    Transport = Transport,
    Reconcile = Reconcile,
    Store = new BakedStoreAdapter(),
    Say = Said.Add,
    Log = _ => { },
    Clock = () => Clock,
    Who = new BakeWho { Name = "Tester" },
    UnixTime = () => 1_700_000_000L + Events.Count,
    Name = name,
  };
}

internal static partial class Tests
{
  // ---- layers a compiler would write ------------------------------------------------------------------------------------------------

  public static PaletteEntry FxWall() => Entry("stone_wall_2x1", BakedRole.Static, BakedCollision.Boxes, PaletteFlags.UniformScale, boxes: [new Box(0, 500, 0, 2000, 1000, 400)]);
  public static PaletteEntry FxBeam() => Entry("darkwood_beam", BakedRole.Static, BakedCollision.Boxes, boxes: [new Box(0, 100, 0, 3000, 200, 200)]);
  public static PaletteEntry FxRoof() => Entry("darkwood_roof", BakedRole.Static, BakedCollision.Prefab);
  public static PaletteEntry FxDoor() => Entry("wood_door", BakedRole.Live, BakedCollision.Prefab, PaletteFlags.Protect,
    tags: [Tag.OfBool("VALtima_TownPiece", true), Tag.OfString("VALtima_Kind", "door")]);
  public static PaletteEntry FxGate() => Entry("wood_gate", BakedRole.Live, BakedCollision.Prefab, PaletteFlags.Protect, tags: [Tag.OfBool("VALtima_TownPiece", true), Tag.OfString("VALtima_Kind", "door")]);

  // A compiler's layer: `perKind` records of each kind in each of the zones (default (0,0) and (1,0)), with ground, paint and a clear mask in the first, source 0
  // and no registry; `variant` moves the records so that two variants differ. Live kinds get ids that do not repeat.
  public static BakedLayer FxCompiler(PaletteEntry[] kinds, int variant, int perKind = 10, ZoneKey[] zones = null, string producer = "Uo2Bc (test)", bool sections = true)
  {
    zones ??= [new ZoneKey(0, 0), new ZoneKey(1, 0)];
    var edit = LayerEdit.New(producer);
    var random = new Lcg((ulong)(100 + variant));
    var palette = kinds.Select(k => edit.PaletteIndexFor(k)).ToArray();
    uint id = 1;
    foreach (var zone in zones)
    {
      var list = new List<ZoneRecord>();
      for (int k = 0; k < kinds.Length; k++)
        for (int i = 0; i < perKind; i++)
        {
          double x = zone.OriginX + 2 + i * 5 + variant * 0.5, z = zone.OriginZ + 4 + k * 9, y = 31 + (i % 3) * 0.5;
          uint? lasting = kinds[k].Role == BakedRole.Live ? id++ : null;
          list.Add(ZoneRecord.CreateYaw(palette[k], x, y, z, (i * 37 + variant) % 360, null, lasting));
        }
      edit.AddRecords(list, 3f);
    }
    if (sections)
    {
      edit.SetSections(zones[0], new ZoneSections { Mask = MaskOf(0, 1, 2), Ground = GroundOf(random, 31f + variant), Paint = Enumerable.Range(0, 4096).Select(i => (byte)((i + variant) % 4)).ToArray() });
      edit.SetSections(zones[1], new ZoneSections { Flags = ZoneFlags.NoVegetation });
    }
    return edit.Build().Layer;
  }

  public static byte[] BytesOf(BakedLayer layer) => layer.Bytes.Take(layer.Length).ToArray();

  // ---- a world folder and a run -----------------------------------------------------------------------------------------------------

  private static int fixtureCount;

  // A fresh world folder under the run's own, the real storage started on it with `layer` as the file that was there, and the context of a command.
  public static BakeFx BakeNewFx(string name, BakedLayer layer = null)
  {
    BakedLayerStore.ResetForTests();
    BakedStorage.ResetForTests();
    BakeRunner.Reset();
    BakedTransport.Clock = () => 0.0;
    BakedPaint.ResetForTests();
    DirectorFacades.PeersSource = () => Array.Empty<BetterWorlds.Director.Core.WorldDataPeer>();
    DirectorFacades.PushSource = name => new BetterWorlds.Director.Core.WorldDataPushResult();
    DirectorFacades.AckedSource = version => (true, Array.Empty<string>());
    var fx = new BakeFx { Root = Path.Combine(Work, "fx-" + name + "-" + (++fixtureCount)) };
    fx.Folder = Path.Combine(fx.Root, "worlds", "w_1");
    fx.Templates = Path.Combine(fx.Root, "templates");
    Directory.CreateDirectory(fx.Folder);
    Directory.CreateDirectory(fx.Templates);
    if (layer != null)
      File.WriteAllBytes(Path.Combine(fx.Folder, "placements.bcp"), BytesOf(layer));
    var started = BakedStorage.BeginHostAt(fx.Folder, false, fx.Templates);
    BakedLayerStore.Set(started, null);
    fx.Transport.Events = fx.Events;
    fx.Transport.FolderForDiskCheck = fx.Folder;
    fx.Reconcile.Events = fx.Events;
    fx.Ctx = fx.MakeContext();
    return fx;
  }

  // Runs a command's coroutine to its end, as the game's Guard would.
  public static void BakeDrive(IEnumerator routine, BakeFx fx, string what)
  {
    var guard = BakeRunner.Guard(routine, fx.Said.Add, what, fx.Ctx.Name);
    int steps = 0;
    while (guard.MoveNext())
    {
      fx.Clock += 0.1;
      if (++steps > 100000)
        throw new InvalidOperationException("an operation did not end: " + what);
    }
  }

  public static BakeWords WordsOf(string text) => BakeCommandLine.Parse("load x " + text).Words;

  public static void BakeLoad(BakeFx fx, BakedLayer file, string words, string label = "placements.bcp", string typed = null) =>
    BakeDrive(BakeRunner.Load(fx.Ctx, label, BytesOf(file), WordsOf(words), typed), fx, "a load");
}
