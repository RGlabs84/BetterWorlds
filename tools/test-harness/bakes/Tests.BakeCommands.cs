// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); rewritten for the phase 1 bw_bake.
//
// Offline checks of bw_bake (BakeCommandLine.cs, BakeCommands.cs, BakeRunner*.cs): what a line means, who may run it, what info and list say, a load of a
// compiler's file, undo and drop, and the checks of a layer.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private static BakeCommand BakeParse(string line, string name = "bw_bake") => BakeCommandLine.Parse(line, name);

  private static void BakeCommandLineTest()
  {
    Section("commands: what a line means");
    var empty = BakeParse("");
    C(empty.Verb == BakeVerb.Help && empty.Error == null && BakeParse("help").Verb == BakeVerb.Help && BakeParse("  ?  ").Verb == BakeVerb.Help, "no words, 'help' and '?' are the help");
    foreach (var (word, verb) in new[] { ("info", BakeVerb.Info), ("stats", BakeVerb.Stats), ("hide", BakeVerb.Hide), ("show", BakeVerb.Show), ("list", BakeVerb.List) })
      C(BakeParse(word).Verb == verb && BakeParse(word.ToUpperInvariant()).Verb == verb && BakeParse(word + " now").Error != null && BakeParse(word + " confirm").Error != null,
        $"'{word}' is {verb}, in any case, and takes no more words");

    foreach (var word in new[] { "area 40", "box 1 2 3 4", "unbake world", "town" })
      C(BakeParse(word).Verb == BakeVerb.InGame && BakeParse(word).Error == null, $"'{word}' is the in-game bake, which is a later release");

    C(BakeParse("undo").Verb == BakeVerb.Undo && !BakeParse("undo").Words.Confirm && BakeParse("undo confirm").Words.Confirm && BakeParse("undo 7").Error != null && BakeParse("undo town").Error != null, "undo [confirm]");
    var drop = BakeParse("drop bake 3 confirm");
    C(drop.Verb == BakeVerb.Drop && drop.Number == 3 && drop.Words.Confirm && !drop.Compiler && BakeParse("drop compiler").Compiler && BakeParse("drop").Error != null && BakeParse("drop bake").Error != null
      && BakeParse("drop bake x").Error != null && BakeParse("drop compiler 3").Error != null && BakeParse("drop bake 0").Error != null && BakeParse("drop bake 70000").Error != null, "drop compiler | bake n [confirm]");
    var world = BakeParse("drop world confirm");
    C(world.Verb == BakeVerb.DropWorld && world.Words.Confirm && BakeParse("drop world").Verb == BakeVerb.DropWorld && !BakeParse("drop world").Words.Confirm && BakeParse("drop My World").Error != null,
      "drop world [confirm] (the main menu's 'drop <world>' of Better Continents does not exist here)");

    var load = BakeParse("load C:\\maps\\My Town\\placements.bcp confirm");
    C(load.Verb == BakeVerb.Load && load.Text == "C:\\maps\\My Town\\placements.bcp" && load.Words.Confirm, "load takes a path with spaces as typed, and a trailing confirm: " + load.Text);
    C(BakeParse("load").Text == null && BakeParse("load confirm").Text == null && BakeParse("load confirm").Words.Confirm && !BakeParse("load").Words.Confirm, "load [file] [confirm]; no file means the templates'");
    C(BakeParse("load /a/confirm dir/p.bcp").Text == "/a/confirm dir/p.bcp" && !BakeParse("load /a/confirm dir/p.bcp").Words.Confirm, "a path with the word confirm inside it is a path");
    C(BakeParse("load \"/a b/c d.bcp\" confirm").Text == "/a b/c d.bcp", "a quoted path loses its quotes: " + BakeParse("load \"/a b/c d.bcp\" confirm").Text);
    C(BakeParse("export /tmp/a b.bcp").Text == "/tmp/a b.bcp" && BakeParse("export").Text == null && BakeParse("export x confirm").Error != null, "export [file]");
    var orphans = BakeParse("orphans destroy items confirm");
    C(orphans.Verb == BakeVerb.Orphans && orphans.Destroy && orphans.Items && orphans.Words.Confirm && !BakeParse("orphans").Destroy && BakeParse("orphans items").Error != null && BakeParse("orphans burn").Error != null,
      "orphans [destroy [items]] [confirm]");
    var check = BakeParse("check");
    C(check.Verb == BakeVerb.Check && !check.CheckAll && BakeParse("check all").CheckAll && BakeParse("check 3 -2").ZoneX == 3 && BakeParse("check 3 -2").ZoneZ == -2 && BakeParse("check 3").Error != null && BakeParse("check x y").Error != null,
      "check [all | zx zz]");
    var server = BakeParse("server load /a/b.bcp confirm");
    C(server.Verb == BakeVerb.Server && server.Text == "load /a/b.bcp confirm", "'server' hands the rest on as it is");
    C(BakeParse("frobnicate").Error!.Contains("'frobnicate' is not understood") && BakeParse("bake").Error != null, "a word it does not know is said");
    C(BakeParse("frobnicate", "bc_bake").Error!.StartsWith("bc_bake:") && BakeParse("info now", "bc_bake").Error!.StartsWith("bc_bake info:"), "every line begins with the name that was typed");
    C(BakeCommandLine.Usage("bw_bake").Contains("load [<file>]") && BakeCommandLine.Usage("bc_bake").StartsWith("bc_bake help") && !BakeCommandLine.Usage("bw_bake").Contains("unbake"), "the usage lists the words, under the typed name");

    Section("commands: who may run what");
    foreach (var verb in new[] { BakeVerb.Help, BakeVerb.Info, BakeVerb.Stats, BakeVerb.Hide, BakeVerb.Show, BakeVerb.InGame })
      C(BakeCommandLine.Refusal(verb, false, false, "bw_bake") == null && BakeCommandLine.Refusal(verb, false, true, "bw_bake") == null, $"{verb} runs on any machine, a client too");
    C(BakeCommandLine.Refusal(BakeVerb.Server, false, false, "bw_bake") == null, "'server' too (it only asks one)");
    foreach (var verb in new[] { BakeVerb.List, BakeVerb.Check, BakeVerb.Undo, BakeVerb.Load, BakeVerb.Export, BakeVerb.Orphans, BakeVerb.Drop, BakeVerb.DropWorld })
    {
      C(BakeCommandLine.Refusal(verb, true, true, "bw_bake") == null, $"{verb} runs where the world is");
      C((BakeCommandLine.Refusal(verb, false, true, "bc_bake") ?? "").Contains("bc_bake server"), $"{verb} on a client points to 'bc_bake server' under the typed name");
      C((BakeCommandLine.Refusal(verb, true, false, "bw_bake") ?? "").Contains("load a world first"), $"{verb} with no world loaded says so");
    }
  }

  private static void BakeAliasTest()
  {
    Section("commands: bc_bake is an alias only where Better Continents is absent");
    C(BakeCommands.PrimaryName == "bw_bake" && BakeCommands.AliasName == "bc_bake", "the two names");
    // The offline run has no chainloader: no Better Continents, so the alias is allowed.
    C(BakeCommands.AliasAllowed(), "with no Better Continents plugin loaded the alias is allowed");
  }

  private static void BakeReportTest()
  {
    Section("commands: what info and list say");
    var none = BakeReport.InfoLines(null, -1, null);
    C(none.Count == 1 && none[0] == "bw_bake info: this world has no baked layer.", "info of a world without a layer");
    var why = BakeReport.InfoLines(null, -1, null, "bw_bake", "this world's placements.bcp is damaged");
    C(why.Count == 2 && why[1].StartsWith("The reason: this world's placements.bcp is damaged"), "and of a world whose file could not be read");

    var compiler = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    var info = BakeReport.InfoLines(compiler, 2, ["pine_special", "other"], "bc_bake");
    var text = string.Join("\n", info);
    C(info[0].StartsWith("bc_bake info: layer revision 1, 60 records in 2 zones,") && info[0].Contains("made by Uo2Bc (test)"), "info: the revision, records, zones and producer, under the typed name: " + info[0]);
    C(text.Contains("Records by role: Static 40, Live 20.") && text.Contains("By source: the compiler's file 60."), "by role and by source: " + text);
    C(text.Contains("Palette 3 entries. Ground in 1 zones, paint in 1, clear masks in 1, no vegetation at all in 1.") && text.Contains("No operation in the registry.") && text.Contains("Live pieces seeded in this world: 2.")
      && text.Contains("lacks (2): pine_special, other."), "the palette, the sections, the registry, the live pieces and the prefabs this game lacks: " + text);
    C(text.Contains("Id " + compiler.Id.Substring(0, 12) + "."), "the first 12 digits of the SHA-256 id");

    // list
    var fx = BakeNewFx("report", compiler);
    BakeLoad(fx, FxCompiler([FxWall(), FxDoor(), FxRoof(), FxGate()], 1), "confirm");
    var lines = BakeReport.ListLines(fx.Layer.Registry.Operations, fx.Ctx.Store.KeptRevisions(), fx.Layer.Revision);
    C(lines[0].StartsWith("bw_bake list: 1 operation (the layers before them are kept in the bake folder: 2 kept)") && lines.Count == 2, "list: a header and a line for each operation: " + string.Join(" | ", lines));
    C(lines[1].Contains("load") && lines[1].Contains("Tester") && lines[1].Contains("the compiler's file") && lines[1].Contains("+80 -60") && lines[1].EndsWith("done"), "a load: " + lines[1]);
    var empty = BakeReport.ListLines([], new HashSet<uint>(), 1);
    C(empty.Count == 1 && empty[0].Contains("no operation in the registry"), "a layer with no operation");
  }

  private static void BakeLoadTest()
  {
    Section("load: a compiler's new file in the running world (design 3.7)");
    var original = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    var fx = BakeNewFx("load", original);
    C(fx.Layer.Revision == 1 && fx.Layer.Placements == 60, "(the world has the compiler's layer, revision 1, 60 records)");
    var other = FxCompiler([FxWall(), FxDoor(), FxRoof(), FxGate()], 1);
    var bytes = BytesOf(other);

    fx.Said.Clear();
    BakeLoad(fx, other, "", "placements.bcp", "placements.bcp");
    var dry = string.Join("\n", fx.Said);
    C(fx.Events.Count == 0 && fx.Transport.Pushes == 0 && dry.Contains("bw_bake load placements.bcp: a dry run, nothing changes. 'bw_bake load placements.bcp confirm' loads it.") && dry.Contains("File: revision 1, 80 records in 2 zones"),
      "a dry run says what the file holds and changes nothing: " + dry);
    C(dry.Contains("It replaces the layer's 60 compiler records with its 80") && dry.Contains("the 0 records baked in game stay.") && dry.Contains("kept in the world's bake folder first"), "and what it replaces");
    C(dry.Contains("The layer after it: revision 2, 80 records, ") && dry.Contains("The live pieces would follow: 3 kept.") && fx.Reconcile.Previews == 1,
      "the dry run builds the merged layer and has the live pieces' planner say what it would do: " + dry);
    C(fx.Layer.Revision == 1 && Directory.GetFiles(Path.Combine(fx.Folder, "bake"), "layer-r*.bcp").Length == 1, "and the layer it built for that is dropped (nothing was written but what the world start wrote: one kept layer)");

    fx.Said.Clear();
    BakeLoad(fx, other, "confirm", "placements.bcp", "placements.bcp");
    C(fx.Events.SequenceEqual(["push r2 disk=ok current=ok", "reconcile r2"]), "by the time the players are told the layer is on the disk and current, then the live pieces follow: " + string.Join(" > ", fx.Events));
    C(fx.Layer.Revision == 2 && fx.Layer.Placements == 80 && fx.Layer.Registry.Operations.Single().Kind == OperationKind.Load && fx.Layer.Registry.Operations.Single().Added == 80 && fx.Layer.Registry.Operations.Single().Removed == 60,
      "revision 2 holds the file's 80 records, and the registry says a load added 80 and removed 60");
    var kept = Directory.GetFiles(Path.Combine(fx.Folder, "bake"), "layer-r*.bcp").Select(Path.GetFileName).OrderBy(n => n).ToList();
    C(kept.Count == 2 && kept[0].StartsWith("layer-r1-" + original.Id.Substring(0, 8)) && kept[1].StartsWith("layer-r2-" + fx.Layer.Id.Substring(0, 8)), "the layer as it was and the new one are kept, named by revision and id: " + string.Join(", ", kept));
    C(File.ReadAllBytes(Path.Combine(fx.Folder, "bake", kept[0])).SequenceEqual(BytesOf(original)), "the layer as it was is kept byte for byte");
    C(File.ReadAllBytes(Path.Combine(fx.Folder, "placements.bcp")).SequenceEqual(BytesOf(fx.Layer)), "placements.bcp is the new layer, byte for byte");
    var state = BakeStateFile.TryRead(Path.Combine(fx.Folder, "bake_state.json"), out _);
    C(state != null && state.AppliedId == fx.Layer.Id && state.AppliedRevision == 2 && state.PreviousId == original.Id && state.LoadedBy == "Tester", "bake_state.json says what is applied and what was before");
    C(fx.Said.Any(l => l.StartsWith("bw_bake: load 1: layer revision 2")) && fx.Said.Any(l => l.Contains("To go back, 'bw_bake undo'")), "what it says: " + string.Join(" | ", fx.Said));
    C(!Directory.GetFiles(fx.Folder, "*", SearchOption.AllDirectories).Any(f => f.EndsWith(".tmp") || f.EndsWith(".bcj") || f.EndsWith(".state")), "no temp file and no journal is left");

    Section("load: the second load, in-game records, and what a load refuses");
    BakeRunner.Reset();
    fx.Said.Clear();
    BakeLoad(fx, FxCompiler([FxWall(), FxDoor()], 2), "confirm");
    C(fx.Layer.Revision == 3 && fx.Layer.Registry.Operations.Count == 2 && fx.Layer.Registry.Operations[1].Number == 2, "a second load: revision 3, two loads in the registry, numbered 1 and 2");
    C(Directory.GetFiles(Path.Combine(fx.Folder, "bake"), "layer-r*.bcp").Length == 3, "three layers are kept");

    var bad = BakeNewFx("load-bad", FxCompiler([FxWall(), FxDoor()], 0));
    BakeDrive(BakeRunner.Load(bad.Ctx, "junk.bcp", Enumerable.Range(0, 40).Select(i => (byte)(i + 1)).ToArray(), WordsOf("confirm"), "junk.bcp"), bad, "a load");
    C(bad.Said.Single().StartsWith("bw_bake: junk.bcp is not a layer this version can read") && bad.Events.Count == 0 && bad.Layer.Revision == 1, "a file that is not a layer changes nothing: " + string.Join(" | ", bad.Said));

    var running = BakeNewFx("load-busy", FxCompiler([FxWall(), FxDoor()], 0));
    BakeRunner.Enter("a load", true, "bw_bake", out _);
    BakeLoad(running, FxCompiler([FxWall()], 1), "confirm");
    C(running.Said.Single().Contains("a load is still running") && running.Layer.Revision == 1, "one operation runs at a time: " + string.Join(" | ", running.Said));
    BakeRunner.Reset();
    running.Said.Clear();
    BakeLoad(running, FxCompiler([FxWall()], 1), "");
    C(running.Said.Any(l => l.Contains("a dry run")), "but a dry run may always go");

    var noTransport = BakeNewFx("load-nopush", FxCompiler([FxWall(), FxDoor()], 0));
    noTransport.Transport.Unavailable = "this machine does not run the world, so it has no players to send a layer to";
    BakeLoad(noTransport, FxCompiler([FxWall()], 1), "confirm");
    C(noTransport.Layer.Revision == 1 && noTransport.Said.Single().EndsWith("Nothing is changed.") && !File.Exists(Path.Combine(noTransport.Folder, "bake", "layer-r2.bcp")), "a machine that does not run the world changes nothing: " + string.Join(" | ", noTransport.Said));

    var nothing = BakeNewFx("load-noworld", FxCompiler([FxWall(), FxDoor()], 0));
    nothing.WorldReady = false;
    BakeLoad(nothing, FxCompiler([FxWall()], 1), "confirm");
    C(nothing.Said.Single() == "bw_bake: load a world first." && nothing.Layer.Revision == 1, "no world, no load");

    Section("load: a world with no layer, the alias name, and a crash in the reconciliation");
    var blank = BakeNewFx("load-blank");
    C(blank.Layer == null, "(a world with no layer)");
    var first = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    blank.Said.Clear();
    BakeLoad(blank, first, "");
    C(blank.Said.Any(l => l.Contains("This world has no layer yet.")) && blank.Said.Any(l => l.Contains("The layer after it: revision 1, 60 records")), "a dry run in a world without a layer: " + string.Join(" | ", blank.Said));
    blank.Said.Clear();
    BakeLoad(blank, first, "confirm");
    C(blank.Layer != null && blank.Layer.Revision == 1 && blank.Layer.Placements == 60 && File.Exists(Path.Combine(blank.Folder, "placements.bcp")) && !blank.Said.Any(l => l.Contains("To go back")), "the first layer: revision 1, on disk, nothing to go back to");

    var alias = BakeNewFx("load-alias", FxCompiler([FxWall(), FxDoor()], 0));
    alias.Ctx = alias.MakeContext("bc_bake");
    BakeLoad(alias, FxCompiler([FxWall()], 1), "", "p.bcp", "p.bcp");
    C(alias.Said.All(l => l.StartsWith("bc_bake") || l.StartsWith("File:") || l.StartsWith("It replaces") || l.StartsWith("The layer after") || l.StartsWith("The live") || char.IsDigit(l[0])), "every line of the typed name's own begins with it: " + string.Join(" | ", alias.Said));

    var broken = BakeNewFx("load-reconcile", FxCompiler([FxWall(), FxDoor()], 0));
    broken.Reconcile.Throw = true;
    BakeLoad(broken, FxCompiler([FxWall(), FxDoor(), FxGate()], 1), "confirm");
    C(broken.Layer.Revision == 2 && File.ReadAllBytes(Path.Combine(broken.Folder, "placements.bcp")).SequenceEqual(BytesOf(broken.Layer)) && broken.Said.Any(l => l.Contains("stopped on an error")) && BakeRunner.Running == null,
      "a reconciliation that throws leaves the layer applied on disk and in memory (the next world load reconciles), says so, and frees the lock: " + string.Join(" | ", broken.Said));
  }

  private static void BakeUndoTest()
  {
    Section("undo: the layer before, from the kept copy");
    var v1 = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    var v2 = FxCompiler([FxWall(), FxDoor(), FxRoof(), FxGate()], 1);
    var fx = BakeNewFx("undo", v1);
    fx.Said.Clear();
    BakeDrive(BakeRunner.Undo(fx.Ctx, WordsOf("confirm")), fx, "an undo");
    C(fx.Said.Single().Contains("there is no earlier layer kept") && fx.Layer.Revision == 1, "with nothing before it there is nothing to undo: " + string.Join(" | ", fx.Said));

    BakeLoad(fx, v2, "confirm");
    fx.Said.Clear();
    fx.Events.Clear();
    BakeDrive(BakeRunner.Undo(fx.Ctx, WordsOf("")), fx, "an undo");
    var dry = string.Join("\n", fx.Said);
    C(fx.Layer.Revision == 2 && fx.Events.Count == 0 && dry.Contains("a dry run, nothing changes. 'bw_bake undo confirm' goes back.") && dry.Contains("revision 1, 60 records in 2 zones") && dry.Contains("becomes revision 3")
      && dry.Contains("The live pieces would follow"), "the dry run names the kept file and the result: " + dry);
    fx.Said.Clear();
    BakeDrive(BakeRunner.Undo(fx.Ctx, WordsOf("confirm")), fx, "an undo");
    C(fx.Layer.Revision == 3 && fx.Layer.Placements == 60 && Differ(StripRegistry(fx.Layer), v1) == null, "undo confirm: the contents of revision 1 come back as revision 3");
    C(fx.Events.SequenceEqual(["push r3 disk=ok current=ok", "reconcile r3"]), "the same order as a load: " + string.Join(" > ", fx.Events));
    C(fx.Layer.Registry.Operations.Count == 2 && fx.Layer.Registry.Operations[1].Kind == OperationKind.Load && fx.Layer.Registry.Operations[1].Number == 2, "the registry has the load and the undo, numbered 1 and 2");
    var state = BakeStateFile.TryRead(Path.Combine(fx.Folder, "bake_state.json"), out _);
    C(state.AppliedId == fx.Layer.Id && state.PreviousId == v2Applied(fx, v2), "bake_state.json: the layer the undo replaced is the previous one, so a second undo goes forward");
    fx.Said.Clear();
    BakeDrive(BakeRunner.Undo(fx.Ctx, WordsOf("confirm")), fx, "an undo");
    C(fx.Layer.Revision == 4 && fx.Layer.Placements == 80, "a second undo goes forward again (80 records, revision 4)");
  }

  // The layer that was applied after the first load (revision 2): found by its kept file.
  private static string v2Applied(BakeFx fx, BakedLayer v2)
  {
    var kept = Directory.GetFiles(Path.Combine(fx.Folder, "bake"), "layer-r2-*.bcp").Single();
    return BakedLayer.Read(File.ReadAllBytes(kept), (int)new FileInfo(kept).Length, ZoneRange.Format).Id;
  }

  // The layer without the operations a load or an undo added, to compare its records and sections with another.
  private static BakedLayer StripRegistry(BakedLayer layer)
  {
    var edit = layer.Edit();
    edit.DropRegistry();
    return edit.Build().Layer;
  }

  private static void BakeDropTest()
  {
    Section("drop: records out without making pieces");
    var v1 = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    var fx = BakeNewFx("drop", v1);
    fx.Said.Clear();
    BakeDrive(BakeRunner.Drop(fx.Ctx, new DropScope { Compiler = true }, WordsOf("")), fx, "a drop");
    var dry = string.Join("\n", fx.Said);
    C(fx.Layer.Revision == 1 && dry.Contains("a dry run, nothing changes. 'bw_bake drop compiler confirm' drops.") && dry.Contains("60 records from the compiler's file") && dry.Contains("20 of them are Live records")
      && dry.Contains("stone_wall_2x1 20") && dry.Contains("The live pieces would follow"), "the dry run counts the records and the Live ones: " + dry);
    fx.Said.Clear();
    BakeDrive(BakeRunner.Drop(fx.Ctx, new DropScope { Compiler = true }, WordsOf("confirm")), fx, "a drop");
    C(fx.Layer.Revision == 2 && fx.Layer.Placements == 0 && fx.Layer.Registry.Operations.Single().Kind == OperationKind.Drop && fx.Layer.Registry.Operations.Single().Removed == 60, "the compiler's records are gone, the registry says a drop of 60");
    C(fx.Events.SequenceEqual(["push r2 disk=ok current=ok", "reconcile r2"]), "pushed after the disk, reconciled last: " + string.Join(" > ", fx.Events));
    C(fx.Layer.Zones.Any(z => z.HasGround) && fx.Layer.Zones.Any(z => z.HasClearMask), "the sections of the compiler's file stay");
    fx.Said.Clear();
    BakeDrive(BakeRunner.Undo(fx.Ctx, WordsOf("confirm")), fx, "an undo");
    C(fx.Layer.Placements == 60 && fx.Layer.Revision == 3, "undo brings a drop back (60 records, revision 3)");

    fx.Said.Clear();
    BakeDrive(BakeRunner.Drop(fx.Ctx, new DropScope { Bake = 4 }, WordsOf("confirm")), fx, "a drop");
    C(fx.Said.Single().Contains("does not list a bake 4") && fx.Layer.Revision == 3, "a bake the layer does not list: " + string.Join(" | ", fx.Said));
    var blank = BakeNewFx("drop-blank");
    BakeDrive(BakeRunner.Drop(blank.Ctx, new DropScope { Compiler = true }, WordsOf("confirm")), blank, "a drop");
    C(blank.Said.Single().Contains("this world has no layer"), "a world without a layer");
    var emptyOnes = BakeNewFx("drop-empty", FxCompiler([FxWall()], 0));
    BakeDrive(BakeRunner.Drop(emptyOnes.Ctx, new DropScope { Compiler = true }, WordsOf("confirm")), emptyOnes, "a drop");
    BakeRunner.Reset();
    emptyOnes.Said.Clear();
    BakeDrive(BakeRunner.Drop(emptyOnes.Ctx, new DropScope { Compiler = true }, WordsOf("confirm")), emptyOnes, "a drop");
    C(emptyOnes.Said.Single().Contains("nothing to drop"), "nothing left to drop: " + string.Join(" | ", emptyOnes.Said));

    Section("drop world: the layer leaves the world");
    var world = BakeNewFx("dropworld", v1);
    world.Said.Clear();
    BakeDrive(BakeRunner.DropWorld(world.Ctx, WordsOf("")), world, "a drop of the world's layer");
    C(world.Layer != null && File.Exists(Path.Combine(world.Folder, "placements.bcp")) && string.Join("\n", world.Said).Contains("'bw_bake drop world confirm' removes the world's layer"), "the dry run changes nothing: " + string.Join(" | ", world.Said));
    world.Said.Clear();
    BakeDrive(BakeRunner.DropWorld(world.Ctx, WordsOf("confirm")), world, "a drop of the world's layer");
    var movedTo = Path.Combine(world.Folder, "bake", "dropped-" + v1.Id.Substring(0, 8) + ".bcp");
    C(world.Layer == null && !File.Exists(Path.Combine(world.Folder, "placements.bcp")) && File.Exists(movedTo) && File.ReadAllBytes(movedTo).SequenceEqual(BytesOf(v1)), "the file moves to bake/dropped-<id8>.bcp and the store is empty");
    C(world.Events.SequenceEqual(["push none", "reconcile none"]), "the players and the live pieces are told the layer is gone: " + string.Join(" > ", world.Events));
    C(world.Said.Any(l => l.Contains("keep drawing the layer until they leave and join again")), "and the connected players are told to rejoin: " + string.Join(" | ", world.Said));
    var state = BakeStateFile.TryRead(Path.Combine(world.Folder, "bake_state.json"), out _);
    C(state != null && state.AppliedId == "" && state.PreviousId == v1.Id, "bake_state.json forgets the applied layer");
    world.Said.Clear();
    BakeRunner.Reset();
    BakeLoad(world, v1, "confirm", "dropped.bcp", movedTo);
    C(world.Layer != null && world.Layer.Revision == 1 && world.Layer.Placements == 60 && world.Layer.RecordsOfSource(0) == 60, "loading the dropped file brings the layer back");
  }

  private static void BakeCheckTest()
  {
    Section("check: duplicates, two sources in one place, Live records past the world's reach, real pieces on records");
    var layer = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    var reach = new ZoneRange(-256, 255);
    var clean = BakeCheck.Lines(null, layer, layer.Zones.Where(z => z.Placements > 0).Select(z => z.Key).ToList(), "the whole layer", reach);
    C(clean[0] == "bw_bake check: 60 records in the whole layer (2 zones)." && clean[1] == "No problem found.", "a clean layer: " + string.Join(" | ", clean));

    var edit = layer.Edit();
    var wall = layer.AllRecords().First(r => layer.Palette[r.Palette].Name == "stone_wall_2x1");
    edit.AddRecords([wall], 3f);
    var otherSource = wall;
    otherSource.X = (ushort)(otherSource.X + 100);
    // Two sources need a registry: a bake the layer lists.
    var withBake = layer.Edit();
    withBake.AddOperation(new OperationInfo(1, OperationKind.BakeArea, OperationState.InLayer, 1_700_000_000L, "Tester", 0, 0, 0, 0, 40f, 1, 0, 0, "test", [SampleValueSet(0)]));
    otherSource.Flags |= RecordFlags.Source;
    otherSource.Source = 1;
    otherSource.ValueSet = 0;
    withBake.AddRecords([otherSource], 3f);
    var far = new ZoneKey(300, 0);
    int doorIndex = withBake.PaletteIndexFor(FxDoor());
    withBake.AddRecords([ZoneRecord.CreateYaw(doorIndex, far.OriginX + 4, 30, far.OriginZ + 4, 0, null, 7777u)], 3f);
    var (broken, _) = withBake.Build();
    var zones = broken.Zones.Where(z => z.Placements > 0).Select(z => z.Key).ToList();
    var world = new FakeWorld();
    var realWall = wall;
    world.Objects.Add(("stone_wall_2x1", (float)realWall.WorldX, (float)realWall.WorldY, (float)realWall.WorldZ, (float)BakedFormat.YawDegrees(realWall.Yaw)));
    var findings = BakeCheck.Run(world, broken, zones, reach, out long records);
    var kinds = findings.GroupBy(f => f.Kind).ToDictionary(g => g.Key, g => g.Count());
    C(records == 62 && kinds.Any(k => k.Key.StartsWith("Records of two sources")) && kinds.Any(k => k.Key.StartsWith("Live records outside the sector map's reach (zones -256 to 255)")) && kinds.Any(k => k.Key.StartsWith("Records with a real piece")),
      "the findings: " + string.Join("; ", kinds.Select(k => $"{k.Key.Substring(0, Math.Min(34, k.Key.Length))}.. {k.Value}")));
    C(BakeCheck.Run(world, broken, zones, new ZoneRange(-1024, 1023), out _).All(f => !f.Kind.StartsWith("Live records outside")), "a Live record at zone 300 is fine in a world whose sector map reaches it");
    var dupEdit = layer.Edit();
    dupEdit.AddRecords([wall], 3f);
    var duplicated = dupEdit.Build().Layer;
    C(BakeCheck.Run(null, duplicated, duplicated.Zones.Where(z => z.Placements > 0).Select(z => z.Key).ToList(), reach, out _).Any(f => f.Kind.StartsWith("Duplicates")), "the same record twice is a duplicate");
  }
}
