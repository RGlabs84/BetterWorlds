// New for BetterWorlds (P2). Offline checks of a world's layer on disk (BakedFiles, BakedState, BakedStorage), of the comparison of two layers and of a client's swap
// (BakedLayerDiff, BakedDelivery), and of the ground memory budget (GroundSet).
//
// The ideas come from Better Continents 10's Tests.Settings (an unreadable layer is kept and not loaded) and Tests.Directory (a new world takes a file byte for byte);
// BC's protocol tests (ServerTransfer, Patch) are about code that this port replaces with the Director's back channel.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Bakes;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private static string Fresh(string name)
  {
    var dir = Path.Combine(Work, "st-" + name + "-" + (++fixtureCount));
    Directory.CreateDirectory(dir);
    return dir;
  }

  private static void StorageFilesTest()
  {
    Section("storage: atomic writes, kept names, comparing a file with a layer");
    var dir = Fresh("files");
    var path = Path.Combine(dir, "a", "placements.bcp");
    BakedFiles.WriteAtomic(path, [1, 2, 3, 4, 5]);
    C(File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }), "a file is written, and its folder made");
    BakedFiles.WriteAtomic(path, [9, 9, 9, 9, 9, 9, 9], 3);
    C(File.ReadAllBytes(path).SequenceEqual(new byte[] { 9, 9, 9 }), "and replaced, with a length");
    C(!Directory.GetFiles(Path.Combine(dir, "a")).Any(f => f.EndsWith(".tmp")), "no temp file is left");
    var blocker = Path.Combine(dir, "blocker");
    File.WriteAllBytes(blocker, [7]);
    bool threw = false;
    try
    {
      BakedFiles.WriteAtomic(Path.Combine(blocker, "x.bcp"), [1]);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
      threw = true;
    }
    C(threw && File.ReadAllBytes(blocker).SequenceEqual(new byte[] { 7 }), "a write that cannot be made throws and leaves what was there");

    C(BakedFiles.KeptName(12, "ABCDEF0123456789") == "layer-r12-abcdef01.bcp" && BakedFiles.Id8("abc") == "abc", "a kept layer is named by revision and the first 8 digits of its id");
    C(BakedFiles.TryParseKept("layer-r12-abcdef01.bcp", out uint r, out string id8) && r == 12 && id8 == "abcdef01", "and the name reads back");
    C(!BakedFiles.TryParseKept("layer-r1.bcp", out _, out _) && !BakedFiles.TryParseKept("layer-r5-abcdefgh.bcp", out _, out _) && !BakedFiles.TryParseKept("layer-rx-abcdef01.bcp", out _, out _)
      && !BakedFiles.TryParseKept("layer-r5-abcdef012.bcp", out _, out _) && !BakedFiles.TryParseKept("dropped-abcdef01.bcp", out _, out _) && !BakedFiles.TryParseKept("layer-r5-abcdef01.bcp.tmp", out _, out _),
      "Better Continents' layer-r<rev>.bcp, non-hex ids and other names are not kept layers");

    var layer = FxCompiler([FxWall(), FxDoor()], 0);
    var file = Path.Combine(dir, "same.bcp");
    File.WriteAllBytes(file, BytesOf(layer));
    C(BakedFiles.SameAs(file, layer), "a file with the layer's bytes is the layer");
    var bytes = BytesOf(layer);
    bytes[100] ^= 1;
    File.WriteAllBytes(file, bytes);
    C(!BakedFiles.SameAs(file, layer) && !BakedFiles.SameAs(Path.Combine(dir, "missing"), layer), "a file that differs in one byte, or is missing, is not");
    File.WriteAllBytes(file, BytesOf(layer).Take(100).ToArray());
    C(!BakedFiles.SameAs(file, layer), "nor a shorter one");

    var big = Path.Combine(dir, "big.bcp");
    using (var f = new FileStream(big, FileMode.Create))
      f.SetLength(BakedFormat.MaxLayer + 1L);
    C(BakedFiles.ReadCapped(big, out string error) == null && error.Contains("256"), "a file over 256 MB is not read: " + error);
    File.Delete(big);
    C(BakedFiles.ReadCapped(Path.Combine(dir, "nope"), out string missing) == null && missing.Length > 0, "a missing file says why");
    C(BakedFiles.SafeName("a/b:c ") .Length > 0 && BakedFiles.SafeName("   ") == "world", "world names are made safe");
  }

  private static void StorageStartTest()
  {
    Section("storage: a world start (design 3.3)");
    var template = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);

    // A new world takes the templates' layer, byte for byte, once.
    var root = Fresh("start-new");
    var templates = Path.Combine(root, "templates");
    var world = Path.Combine(root, "worlds", "w_1");
    Directory.CreateDirectory(templates);
    Directory.CreateDirectory(world);
    File.WriteAllBytes(Path.Combine(templates, "placements.bcp"), BytesOf(template));
    BakedLayerStore.ResetForTests();
    var started = BakedStorage.BeginHostAt(world, true, templates);
    C(started != null && started.Id == template.Id && File.ReadAllBytes(Path.Combine(world, "placements.bcp")).SequenceEqual(BytesOf(template)), "a NEW world takes the templates' layer byte for byte");
    var state = BakeStateFile.TryRead(Path.Combine(world, "bake_state.json"), out _);
    C(state != null && state.AppliedId == template.Id && state.AppliedRevision == 1 && state.PreviousId == "" && state.LoadedBy == "world start", "and bake_state.json records it");
    C(File.Exists(Path.Combine(world, "bake", BakedFiles.KeptName(1, template.Id))), "the applied layer is also kept in bake/");
    C(BakedStorage.Problem == "" && BakedStorage.OwnsWorld && BakedStorage.LayerPath == Path.Combine(world, "placements.bcp"), "no problem; the world owns its layer file");

    // An existing world never adopts the template.
    var rootOld = Fresh("start-old");
    var templatesOld = Path.Combine(rootOld, "templates");
    var worldOld = Path.Combine(rootOld, "worlds", "w_1");
    Directory.CreateDirectory(templatesOld);
    Directory.CreateDirectory(worldOld);
    File.WriteAllBytes(Path.Combine(templatesOld, "placements.bcp"), BytesOf(template));
    var none = BakedStorage.BeginHostAt(worldOld, false, templatesOld);
    C(none == null && !File.Exists(Path.Combine(worldOld, "placements.bcp")) && !File.Exists(Path.Combine(worldOld, "bake_state.json")), "an EXISTING world does not take it: a file dropped into the templates cannot put a town into a world somebody plays in");

    // A new world that starts vanilla (the Director's marker says isolated) takes no template either.
    var rootIso = Fresh("start-isolated");
    var templatesIso = Path.Combine(rootIso, "templates");
    var worldIso = Path.Combine(rootIso, "worlds", "w_1");
    Directory.CreateDirectory(templatesIso);
    Directory.CreateDirectory(worldIso);
    File.WriteAllBytes(Path.Combine(templatesIso, "placements.bcp"), BytesOf(template));
    File.WriteAllText(Path.Combine(worldIso, "bw_world.json"), "{ \"FormatVersion\": 1, \"Isolated\": true }");
    C(BakedStorage.BeginHostAt(worldIso, true, templatesIso) == null && !File.Exists(Path.Combine(worldIso, "placements.bcp")), "a new world marked isolated (templates off, or reset to vanilla) takes no layer either");
    File.WriteAllText(Path.Combine(worldIso, "bw_world.json"), "{ \"FormatVersion\": 1, \"Isolated\": false }");
    C(BakedStorage.BeginHostAt(worldIso, true, templatesIso) != null, "and one that is not marked takes it");
    File.Delete(Path.Combine(worldIso, "bw_world.json"));
    C(!BakedStorage.IsIsolated(worldIso) && !BakedStorage.IsIsolated(Path.Combine(rootIso, "missing")), "no marker, no folder: not isolated");

    // A new world whose template is not a layer.
    var rootBad = Fresh("start-badtemplate");
    var templatesBad = Path.Combine(rootBad, "templates");
    var worldBad = Path.Combine(rootBad, "worlds", "w_1");
    Directory.CreateDirectory(templatesBad);
    Directory.CreateDirectory(worldBad);
    File.WriteAllBytes(Path.Combine(templatesBad, "placements.bcp"), Enumerable.Range(0, 60).Select(i => (byte)i).ToArray());
    var logged = LogHandler.During(() => none = BakedStorage.BeginHostAt(worldBad, true, templatesBad));
    C(none == null && !File.Exists(Path.Combine(worldBad, "placements.bcp")) && BakedStorage.Problem.Contains("not a layer this version can read"), "a template that is not a layer is not copied into the new world: " + BakedStorage.Problem);

    // A world file that is not a layer is kept and not loaded.
    var rootJunk = Fresh("start-junk");
    var worldJunk = Path.Combine(rootJunk, "worlds", "w_1");
    Directory.CreateDirectory(worldJunk);
    var junk = Enumerable.Range(0, 80).Select(i => (byte)(i * 3)).ToArray();
    File.WriteAllBytes(Path.Combine(worldJunk, "placements.bcp"), junk);
    BakedStorage.ResetForTests();
    var junkLayer = BakedStorage.BeginHostAt(worldJunk, false, rootJunk);
    C(junkLayer == null && File.ReadAllBytes(Path.Combine(worldJunk, "placements.bcp")).SequenceEqual(junk) && !File.Exists(Path.Combine(worldJunk, "bake_state.json")) && BakedStorage.Problem.Length > 0,
      "a file that is there and cannot be read is not loaded and not deleted, no state is written, and the reason is kept for 'info': " + BakedStorage.Problem);
    C(BakeReport.InfoLines(null, -1, null, "bw_bake", BakedStorage.Problem)[1].Contains("not a layer this version can read"), "'info' repeats the reason");

    // The file replaced while the server was off is a load onto the layer that was applied.
    var rootOff = Fresh("start-replaced");
    var worldOff = Path.Combine(rootOff, "worlds", "w_1");
    Directory.CreateDirectory(worldOff);
    var sample = MakeSample(51).Layer;
    File.WriteAllBytes(Path.Combine(worldOff, "placements.bcp"), BytesOf(sample));
    var first = BakedStorage.BeginHostAt(worldOff, false, rootOff);
    C(first != null && first.Id == sample.Id, "(a world with the sample layer, which holds records baked in game)");
    var incoming = FxCompiler([FxWall(), FxDoor(), FxRoof()], 3);
    File.WriteAllBytes(Path.Combine(worldOff, "placements.bcp"), BytesOf(incoming));
    logged = LogHandler.During(() => first = BakedStorage.BeginHostAt(worldOff, false, rootOff));
    var merged = first;
    C(merged != null && merged.Revision == sample.Revision + 1 && merged.RecordsOfSource(0) == incoming.RecordsOfSource(0) && merged.RecordsOfSource(1) == sample.RecordsOfSource(1) && merged.RecordsOfSource(2) == sample.RecordsOfSource(2),
      "a file replaced while the server was off is loaded onto the applied layer: the compiler's records are the file's, the records baked in game stay, the revision goes up by one");
    C(File.ReadAllBytes(Path.Combine(worldOff, "placements.bcp")).SequenceEqual(BytesOf(merged)) && File.ReadAllBytes(Path.Combine(worldOff, "bake", "incoming-" + incoming.Id.Substring(0, 8) + ".bcp")).SequenceEqual(BytesOf(incoming)),
      "the merged layer is written back as placements.bcp, and the incoming file is kept as bake/incoming-<id8>.bcp");
    C(merged.Registry.Operations.Last().Kind == OperationKind.Load && merged.Registry.Operations.Last().Who == "world start" && logged.Any(l => l.Contains("loaded as 'load")), "its registry says a load by 'world start'; the log says so: " + string.Join(" | ", logged));
    state = BakeStateFile.TryRead(Path.Combine(worldOff, "bake_state.json"), out _);
    C(state.AppliedId == merged.Id && state.PreviousId == sample.Id && state.IncomingId == incoming.Id, "bake_state.json: applied, previous, and the compile that was merged");
    // The same compile copied in again at the next start (a launcher that does it every time): nothing changes.
    File.WriteAllBytes(Path.Combine(worldOff, "placements.bcp"), BytesOf(incoming));
    var again = BakedStorage.BeginHostAt(worldOff, false, rootOff);
    C(again != null && again.Id == merged.Id && again.Revision == merged.Revision, "the same compile at the next start changes nothing: the revision does not go up each time");
    // A different compile: a new load on top of the merged layer.
    var third = FxCompiler([FxWall(), FxDoor()], 4);
    File.WriteAllBytes(Path.Combine(worldOff, "placements.bcp"), BytesOf(third));
    var next = BakedStorage.BeginHostAt(worldOff, false, rootOff);
    C(next != null && next.Revision == merged.Revision + 1 && next.RecordsOfSource(0) == third.RecordsOfSource(0) && next.RecordsOfSource(1) == sample.RecordsOfSource(1), "and a third one is a load on top of that");

    // The applied layer's kept copy is gone: the file is taken as it is, said.
    var rootGone = Fresh("start-nokept");
    var worldGone = Path.Combine(rootGone, "worlds", "w_1");
    Directory.CreateDirectory(worldGone);
    File.WriteAllBytes(Path.Combine(worldGone, "placements.bcp"), BytesOf(template));
    BakedStorage.BeginHostAt(worldGone, false, rootGone);
    foreach (var kept in Directory.GetFiles(Path.Combine(worldGone, "bake")))
      File.Delete(kept);
    File.WriteAllBytes(Path.Combine(worldGone, "placements.bcp"), BytesOf(incoming));
    logged = LogHandler.During(() => again = BakedStorage.BeginHostAt(worldGone, false, rootGone));
    C(again != null && again.Id == incoming.Id && logged.Any(l => l.Contains("is not kept")), "with no kept copy of the applied layer the file is used as it is, and the log says so");

    // The file is missing but the state says a layer was applied: no layer, nothing removed.
    var rootMissing = Fresh("start-missing");
    var worldMissing = Path.Combine(rootMissing, "worlds", "w_1");
    Directory.CreateDirectory(worldMissing);
    File.WriteAllBytes(Path.Combine(worldMissing, "placements.bcp"), BytesOf(template));
    BakedStorage.BeginHostAt(worldMissing, false, rootMissing);
    File.Delete(Path.Combine(worldMissing, "placements.bcp"));
    logged = LogHandler.During(() => again = BakedStorage.BeginHostAt(worldMissing, false, rootMissing));
    C(again == null && Directory.GetFiles(Path.Combine(worldMissing, "bake"), "layer-r*.bcp").Length == 1 && logged.Any(l => l.Contains("is missing from this world's folder")), "a missing file runs the world without a layer, keeps the kept copy, and says how to bring it back: " + string.Join(" | ", logged));
    C(!File.Exists(Path.Combine(worldMissing, "placements.bcp")), "and nothing is brought back by itself");

    // A layer for a bigger world still loads: the zones outside this world's reach are counted and warned about by the storage's check.
    var far = FxCompiler([FxWall(), FxDoor()], 5, 2, [new ZoneKey(0, 0), new ZoneKey(1594, -1594)]);
    C(far.TryGetZoneRow(1594, -1594, out var farRow) && farRow.Placements == 4 && BakedLayer.Read(BytesOf(far), far.Length, ZoneRange.Format).Zones.Count == 2, "a layer with a record at zone (1594, -1594), the corner of a 100 km world, reads");
    C(Refuses(() => BakedLayer.Read(BytesOf(far), far.Length, new ZoneRange(-1024, 1023)), "outside -1024 to 1023", "zone 1594,-1594"), "and a reader held to Better Continents' range refuses it, naming the zone and the range");
    C(Refuses(() => BakedLayer.Read(BytesOf(far), far.Length, new ZoneRange(-1500, 1500)), "outside -1500 to 1500"), "or to a smaller world's");
  }

  private static void StorageInstallTest()
  {
    Section("storage: installing a layer, the kept layers, the previous one");
    var v1 = FxCompiler([FxWall(), FxDoor()], 0);
    var fx = BakeNewFx("install", v1);
    var store = new BakedStoreAdapter();
    C(store.Folder == Path.Combine(fx.Folder, "bake") && store.WriteProblem() == "", "the store knows its folder and that it can be written");
    C(store.ReadPrevious(fx.Layer, out _) == null, "a world with one layer has no previous one");

    var v2 = FxCompiler([FxWall(), FxDoor(), FxRoof()], 1);
    var layers = new List<BakedLayer> { v1 };
    var built = new LayerPort().BuildLoad(v2, BakeOperations.LoadOperation(1, v2.RecordsOfSource(0), v1.RecordsOfSource(0), "Tester", 1_700_000_001L));
    C(store.Install(built.Layer, "Tester", "load 1", out string error) && error == "", "a layer is installed");
    BakedLayerStore.Set(built.Layer, built.Changed);
    layers.Add(built.Layer);
    C(File.ReadAllBytes(Path.Combine(fx.Folder, "placements.bcp")).SequenceEqual(BytesOf(built.Layer)), "placements.bcp is the new layer");
    var kept = BakedStorage.Kept;
    C(kept.Count == 2 && kept[0].Revision == 2 && kept[1].Revision == 1, "both layers are kept, the newest first: " + string.Join(", ", kept.Select(k => k.Revision)));
    var previous = BakedStorage.PreviousOf(built.Layer);
    C(previous != null && previous.Revision == 1 && previous.Id8 == v1.Id.Substring(0, 8), "the previous layer is found by bake_state.json");
    var read = store.ReadPrevious(built.Layer, out string fileName);
    C(read != null && read.Id == v1.Id && fileName == BakedFiles.KeptName(1, v1.Id), "and read back: " + fileName);
    C(BakedStorage.PreviousOf(v1) == null, "the state is about the applied layer: another layer has no 'previous' in it");

    // Prune: the newest N, never the applied one or the one before it.
    var layersMade = new List<BakedLayer>();
    BakedLayer current = built.Layer;
    for (int i = 0; i < 14; i++)
    {
      var file = FxCompiler([FxWall(), FxDoor(), FxRoof()], 10 + i);
      var b = new LayerPort().BuildLoad(file, BakeOperations.LoadOperation(current.Registry.NextOperation, file.RecordsOfSource(0), current.RecordsOfSource(0), "Tester", 1_700_000_100L + i));
      C(store.Install(b.Layer, "Tester", "load", out _), $"install {i + 1}");
      BakedLayerStore.Set(b.Layer, b.Changed);
      current = b.Layer;
    }
    kept = BakedStorage.Kept;
    C(kept.Count == BakedSettings.KeptLayerCount && kept[0].Revision == current.Revision && kept.Select(k => k.Revision).SequenceEqual(Enumerable.Range(0, kept.Count).Select(n => current.Revision - (uint)n)),
      $"only the newest {BakedSettings.KeptLayerCount} layers are kept: " + string.Join(", ", kept.Select(k => k.Revision)));
    C(BakedStorage.PreviousOf(current) != null && BakedStorage.PreviousOf(current).Revision == current.Revision - 1, "and the previous one is among them");

    // A folder that cannot be written is said before anything is changed.
    var blocked = BakeNewFx("install-blocked", v1);
    Directory.Delete(Path.Combine(blocked.Folder, "bake"), true);
    File.WriteAllBytes(Path.Combine(blocked.Folder, "bake"), [1]);
    var problem = new BakedStoreAdapter().WriteProblem();
    C(problem.Length > 0, "a bake folder that cannot be made is a problem before anything changes: " + problem);
    blocked.Said.Clear();
    BakeLoad(blocked, v2, "confirm");
    C(blocked.Layer.Revision == 1 && blocked.Said.Any(l => l.Contains("so nothing was changed")) && File.ReadAllBytes(Path.Combine(blocked.Folder, "placements.bcp")).SequenceEqual(BytesOf(v1)) && blocked.Events.Count == 0,
      "so a load refuses, with the world as it was: " + string.Join(" | ", blocked.Said));
  }

  private static void LayerDiffTest()
  {
    Section("storage: which zones differ between two layers");
    var a = FxCompiler([FxWall(), FxDoor()], 0);
    C(BakedLayerDiff.ChangedZones(null, a) == null && BakedLayerDiff.ChangedZones(a, null) == null, "with no layer on one side everything is taken as changed (null)");
    C(BakedLayerDiff.ChangedZones(a, a).Length == 0, "a layer against itself: nothing");
    var b = FxCompiler([FxWall(), FxDoor()], 0);
    C(BakedLayerDiff.ChangedZones(a, b).Length == 0, "against an identical one: nothing");
    var edit = a.Edit();
    edit.AddRecords([ZoneRecord.CreateYaw(0, 3, 31, 3, 90)], 3f);
    var c = edit.Build().Layer;
    var diff = BakedLayerDiff.ChangedZones(a, c);
    C(diff.Length == 1 && diff[0] == new ZoneKey(0, 0), "a record added in one zone: that zone");
    var other = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    C(BakedLayerDiff.ChangedZones(a, other) == null, "a palette that differs: everything (the same bytes may mean other pieces)");
    var moved = FxCompiler([FxWall(), FxDoor()], 0, 10, [new ZoneKey(0, 0), new ZoneKey(2, 0)]);
    var diff2 = BakedLayerDiff.ChangedZones(a, moved);
    C(diff2.Length == 2 && diff2.Contains(new ZoneKey(1, 0)) && diff2.Contains(new ZoneKey(2, 0)), "a zone gone and a zone new: both");

    // Terrain: only a ground or paint difference counts.
    var terrain = BakedLayerDiff.TerrainZones(a, c, diff);
    C(terrain.Count == 0, "a record added changes no ground or paint");
    var edit2 = a.Edit();
    edit2.SetSections(new ZoneKey(0, 0), new ZoneSections { Mask = MaskOf(0, 1, 2), Ground = GroundOf(new Lcg(5), 77f), Paint = Enumerable.Range(0, 4096).Select(i => (byte)(i % 4)).ToArray() });
    var d = edit2.Build().Layer;
    var terrainD = BakedLayerDiff.TerrainZones(a, d, BakedLayerDiff.ChangedZones(a, d));
    C(terrainD.Count == 1 && terrainD[0] == new ZoneKey(0, 0), "another ground in one zone: that zone's terrain is built again");
    var edit3 = a.Edit();
    edit3.SetSections(new ZoneKey(0, 0), new ZoneSections { Mask = MaskOf(5) });
    var e = edit3.Build().Layer;
    var terrainE = BakedLayerDiff.TerrainZones(a, e, BakedLayerDiff.ChangedZones(a, e));
    C(terrainE.Count == 1, "ground and paint taken away from a zone: its terrain too");
    var all = BakedLayerDiff.TerrainZones(a, null, null);
    C(all.Count == 1 && all[0] == new ZoneKey(0, 0), "with no layer after it, every zone that had ground or paint");
    var fromNothing = BakedLayerDiff.TerrainZones(null, a, null);
    C(fromNothing.Count == 1, "and the first layer's");
  }

  private static void GroundLazyTest()
  {
    Section("storage: the ground memory budget (design 3.12)");
    long saveBudget = BakedLayer.GroundBudgetBytes;
    int saveCache = BakedLayer.LazyCacheZones;
    try
    {
      // 120 zones with ground; the budget holds 20 of them.
      var random = new Lcg(77);
      var edit = LayerEdit.New("ground");
      edit.PaletteIndexFor(FxWall());
      var grounds = new Dictionary<ZoneKey, ZoneGround>();
      for (int i = 0; i < 120; i++)
      {
        var zone = new ZoneKey(i % 12, i / 12);
        var ground = GroundOf(random, 30f + i);
        grounds[zone] = ground;
        edit.SetSections(zone, new ZoneSections { Ground = ground });
      }
      var bytes = edit.Build().Layer;
      var data = BytesOf(bytes);
      BakedLayer.GroundBudgetBytes = 20L * GroundSet.ZoneBytes;
      BakedLayer.LazyCacheZones = 16;
      var lazy = BakedLayer.Read(data, data.Length, ZoneRange.Format);
      C(lazy.Ground.EagerCount == 20 && lazy.Ground.LazyCount == 100 && lazy.Ground.Count == 120, $"20 zones' ground is held, 100 are decoded when asked for ({lazy.Ground.EagerCount} + {lazy.Ground.LazyCount})");
      BakedLayer.GroundBudgetBytes = long.MaxValue / 4;
      var eager = BakedLayer.Read(data, data.Length, ZoneRange.Format);
      C(eager.Ground.EagerCount == 120 && eager.Ground.LazyCount == 0, "with the default budget all 120 are held");
      int same = 0, checks = 0;
      var points = new Lcg(5);
      for (int i = 0; i < 4000; i++)
      {
        var zone = new ZoneKey(points.Int(12), points.Int(10));
        double x = zone.OriginX + points.Range(0, 64), z = zone.OriginZ + points.Range(0, 64);
        bool a = lazy.Ground.TrySample(x, z, out float ha, out float wa), b = eager.Ground.TrySample(x, z, out float hb, out float wb);
        checks++;
        if (a == b && ha == hb && wa == wb)
          same++;
      }
      C(same == checks, $"lazy and eager answer alike at {checks} points ({same} equal)");
      C(lazy.Ground.CachedCount <= 16, $"the cache holds at most 16 lazily decoded zones ({lazy.Ground.CachedCount})");
      C(!lazy.Ground.TrySample(5000, 5000, out _, out _) && !lazy.Ground.Has(new ZoneKey(500, 500)) && lazy.Ground.Has(new ZoneKey(11, 9)), "a zone without ground answers false, whichever way");
      bool allLazyOk = true;
      foreach (var zone in lazy.Ground.Zones)
        allLazyOk &= lazy.Ground.TryGet(zone, out var g) && g.Base == grounds[zone].Base && g.Heights.SequenceEqual(grounds[zone].Heights) && g.Weights.SequenceEqual(grounds[zone].Weights);
      C(allLazyOk, "every zone's ground decodes to what was written, eager or lazy");

      // Many threads at once (the heightmap builders).
      var failures = 0;
      var threads = Enumerable.Range(0, 8).Select(t => new System.Threading.Thread(() =>
      {
        var r = new Lcg((ulong)(900 + t));
        for (int i = 0; i < 3000; i++)
        {
          var zone = new ZoneKey(r.Int(12), r.Int(10));
          double x = zone.OriginX + r.Range(0, 64), z = zone.OriginZ + r.Range(0, 64);
          bool a = lazy.Ground.TrySample(x, z, out float ha, out float wa), b = eager.Ground.TrySample(x, z, out float hb, out float wb);
          if (a != b || ha != hb || wa != wb)
            System.Threading.Interlocked.Increment(ref failures);
        }
      })).ToList();
      threads.ForEach(t => t.Start());
      threads.ForEach(t => t.Join());
      C(failures == 0 && lazy.Ground.CachedCount <= 16, "eight threads sampling the lazy ground at once agree with the eager one");

      // The layer an edit builds from a lazy layer keeps its answers (the budget applies to it too).
      BakedLayer.GroundBudgetBytes = 20L * GroundSet.ZoneBytes;
      var e2 = lazy.Edit();
      e2.AddRecords([ZoneRecord.CreateYaw(0, 3, 31, 3, 90)], 3f);
      var edited = e2.Build().Layer;
      C(edited.Ground.Count == 120 && edited.Ground.TrySample(grounds.Keys.First().OriginX + 3, grounds.Keys.First().OriginZ + 3, out _, out _), "an edit of a lazy layer keeps all 120 grounds");
    }
    finally
    {
      BakedLayer.GroundBudgetBytes = saveBudget;
      BakedLayer.LazyCacheZones = saveCache;
    }
  }

  private static void GroundHugeTest()
  {
    Section("storage: a layer of 40,000 ground zones stays under its budget (a 100 km world with roads everywhere)");
    long saveBudget = BakedLayer.GroundBudgetBytes;
    try
    {
      // A flat ground compresses to almost nothing, so the file is small while the decoded ground would be 500 MB.
      var edit = LayerEdit.New("huge ground", new ZoneRange(-1700, 1700));
      var heights = new short[BakedFormat.GroundVertices];
      var weights = Enumerable.Repeat((byte)255, BakedFormat.GroundVertices).ToArray();
      int n = 200;
      var sampled = new List<ZoneKey>();
      for (int i = 0; i < 40000; i++)
      {
        var zone = new ZoneKey(-1600 + (i % n) * 16, -1600 + (i / n) * 16);
        edit.SetSections(zone, new ZoneSections { Ground = new ZoneGround(30f + (i % 97), heights, weights) });
        if (i % 1000 == 0)
          sampled.Add(zone);
      }
      var layer = edit.Build().Layer;
      var data = BytesOf(layer);
      BakedLayer.GroundBudgetBytes = 192L * 1024 * 1024;
      long before = GC.GetTotalMemory(true);
      var read = BakedLayer.Read(data, data.Length, new ZoneRange(-1700, 1700));
      long after = GC.GetTotalMemory(true);
      long held = read.Ground.EagerCount * (long)GroundSet.ZoneBytes;
      C(read.Zones.Count == 40000 && read.Ground.Count == 40000 && read.Ground.EagerCount > 10000 && read.Ground.EagerCount < 20000 && held <= 192L * 1024 * 1024, $"192 MB holds {read.Ground.EagerCount} zones' ground; the other {read.Ground.LazyCount} are lazy");
      C(after - before < 320L * 1024 * 1024, $"the layer takes {(after - before) / (1024 * 1024)} MB, not the 500 MB eager ground would");
      bool ok = true;
      foreach (var zone in sampled)
      {
        int i = ((zone.Z + 1600) / 16) * n + (zone.X + 1600) / 16;
        ok &= read.Ground.TrySample(zone.OriginX + 10.5, zone.OriginZ + 10.5, out float h, out float w) && Math.Abs(h - (30f + (i % 97))) < 0.001f && w == 1f;
      }
      C(ok, "the ground of sampled zones, lazy ones included, is what was written");
      GC.KeepAlive(read);
    }
    finally
    {
      BakedLayer.GroundBudgetBytes = saveBudget;
    }
  }

  private static void DeliveryClientTest()
  {
    Section("delivery: a client swaps in the layer the server pushed");
    BakedLayerStore.ResetForTests();
    var a = FxCompiler([FxWall(), FxDoor()], 0);
    var b = FxCompiler([FxWall(), FxDoor()], 1);
    var seen = new List<string>();
    BakedLayerStore.Changed += (old, next, changed) => seen.Add($"{old?.Revision.ToString() ?? "-"}>{next?.Revision.ToString() ?? "-"}:{(changed == null ? "all" : changed.Length.ToString())}");
    int layerChanged = 0;
    BakedPlacements.LayerChanged += () => layerChanged++;
    var logged = LogHandler.During(() => BakedDelivery.SwapTo(a));
    C(BakedLayerStore.Current == a && seen.SequenceEqual(["-" + ">1:all"]) && layerChanged == 1 && BakedPlacements.HasLayer && BakedPlacements.Revision == 1 && BakedPlacements.LayerId == a.Id,
      "the first layer is current, announced to the store's subscribers and the API's event, as 'all zones'");
    C(logged.Any(l => l.Contains("1 zones changed their ground, 1 their paint: the loaded terrain there is built again")), "the log counts the zones whose ground and paint are new (BakedGround and BakedPaint rebuild their terrain): " + string.Join(" | ", logged));
    logged = LogHandler.During(() => BakedDelivery.SwapTo(b));
    C(BakedLayerStore.Current == b && seen.Count == 2 && seen[1].StartsWith("1>1:") && layerChanged == 2, "the next one replaces it and says which zones changed: " + string.Join(" ", seen));
    C(logged.Any(l => l.Contains("1 zones changed their ground")), "and counts its other ground: " + string.Join(" | ", logged));
    BakedDelivery.SwapTo(b);
    C(seen.Count == 2 && layerChanged == 2, "the same layer again changes nothing");
    var withBake = FxCompiler([FxWall()], 0);
    BakedDelivery.SwapTo(withBake);
    C(BakedLayerStore.Current == withBake && seen[2].EndsWith(":all"), "a layer with another palette is announced as a change of everything");
    BakedLayerStore.ResetForTests();
    C(!BakedPlacements.HasLayer && BakedPlacements.Revision == 0 && BakedPlacements.LayerId == "", "no layer: the API says so");
  }

  private static void StorageValtimaTest()
  {
    Section("storage: a new world takes VALtima's real layer from the templates, byte for byte (Better Continents' Tests.Directory, on the per-world folder)");
    if (!NeedValtima("StorageValtima"))
      return;
    var bytes = Valtima();
    var root = Fresh("valtima-new");
    var templates = Path.Combine(root, "templates");
    var world = Path.Combine(root, "worlds", "valtima_1");
    Directory.CreateDirectory(templates);
    Directory.CreateDirectory(world);
    File.WriteAllBytes(Path.Combine(templates, "placements.bcp"), bytes);
    BakedLayerStore.ResetForTests();
    var layer = BakedStorage.BeginHostAt(world, true, templates);
    var copy = File.ReadAllBytes(Path.Combine(world, "placements.bcp"));
    C(layer != null && copy.SequenceEqual(bytes) && Md5(copy, copy.Length) == "e9d8f303b2e582d5ddf668a5be1dae3a", "the world's copy is the template's bytes (md5 e9d8f303...)");
    C(layer.Placements == 702_700 && layer.Zones.Count == 1_365 && layer.Revision == 1 && layer.Producer == "Uo2Bc (VALtimaOnline towns)", "702,700 records in 1,365 zones, revision 1, the compiler's producer string kept: " + layer.Producer);
    C(layer.Id == FileHash.Sha256Hex(bytes) && BakedLayerStore.Current == null, "its id is the SHA-256 of the bytes (the blob's id); the store is the caller's to fill");
    C(File.Exists(Path.Combine(world, "bake", BakedFiles.KeptName(1, layer.Id))) && BakeStateFile.TryRead(Path.Combine(world, "bake_state.json"), out _).AppliedId == layer.Id, "kept in bake/ and recorded in bake_state.json");
    // The second start of the same world: nothing is copied again and nothing changes.
    File.WriteAllBytes(Path.Combine(templates, "placements.bcp"), BytesOf(FxCompiler([FxWall()], 7)));
    var again = BakedStorage.BeginHostAt(world, false, templates);
    C(again != null && again.Id == layer.Id, "the next start finds the same layer; a different file in the templates changes nothing for an existing world");
    // A 16 km world's ground: all of it eager.
    C(layer.Ground.Count == 1_354 && layer.Ground.LazyCount == 0, "its ground (1,354 zones) is held decoded: under the budget, nothing lazy");
  }
}
