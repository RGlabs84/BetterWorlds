// New for BetterWorlds (P6/P11). The console tool end to end where no coroutine is needed: a line is parsed, refused or run, and its answer is what the admin reads. The verbs that
// start a coroutine of the plugin's (load, undo, drop) are proved through the runner in Tests.BakeCommands.cs; the plugin object does not exist in this process.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BetterWorlds.Bakes;

namespace BakesHarness;

internal static partial class Tests
{
  private static readonly FieldInfo ZNetInstance = typeof(ZNet).GetField("m_instance", BindingFlags.NonPublic | BindingFlags.Static);
  private static readonly FieldInfo ZNetIsServer = typeof(ZNet).GetField("m_isServer", BindingFlags.NonPublic | BindingFlags.Static);

  // Runs a line as the console would, with a ZNet that says this machine runs the world (or does not), and the answer lines.
  private static List<string> Console_(string line, string name = "bw_bake", bool runsWorld = true, bool worldLoaded = true, FakeWorld world = null)
  {
    var lines = new List<string>();
    var before = ZNetInstance.GetValue(null);
    bool wasServer = (bool)ZNetIsServer.GetValue(null);
    var saveWorld = BakeServices.World;
    var saveWho = BakeCommands.LocalWho;
    var savePlace = BakeCommands.LocalPlace;
    try
    {
      BakeCommands.LocalWho = () => null; // no player at this console: the game's Player class cannot be touched outside the engine
      BakeCommands.LocalPlace = () => null;
      ZNetInstance.SetValue(null, ApiAlive<ZNet>());
      ZNetIsServer.SetValue(null, runsWorld);
      BakeServices.World = world ?? new FakeWorld { Ready = worldLoaded };
      BakeCommands.RunLine(line, lines.Add, name);
    }
    finally
    {
      ZNetInstance.SetValue(null, before);
      ZNetIsServer.SetValue(null, wasServer);
      BakeServices.World = saveWorld;
      BakeCommands.LocalWho = saveWho;
      BakeCommands.LocalPlace = savePlace;
    }
    return lines;
  }

  private static void BakeConsoleTest()
  {
    Section("console: bw_bake lines end to end (help, info, list, export, check, refusals)");
    var layer = FxCompiler([FxWall(), FxDoor(), FxRoof()], 0);
    var fx = BakeNewFx("console", layer);

    var help = Console_("");
    C(help.Count > 8 && help[0] == BakeCommandLine.Usage("bw_bake") && help.Any(l => l.Contains("bw_bake load [file]")), "no words: the usage and the help");
    C(Console_("help", "bc_bake")[0].StartsWith("bc_bake help |"), "under the alias the help names the alias");
    var unknown = Console_("frobnicate");
    C(unknown.Count == 2 && unknown[0].StartsWith("bw_bake: 'frobnicate' is not understood") && unknown[1] == BakeCommandLine.Usage("bw_bake"), "a word it does not know: said, with the usage");

    var info = Console_("info");
    C(info[0].StartsWith("bw_bake info: layer revision 1, 60 records in 2 zones,") && info.Any(l => l.StartsWith("Records by role: Static 40, Live 20.")) && !info.Any(l => l.StartsWith("Live pieces seeded")),
      "info: the layer's lines (the live count is for a world with objects): " + info[0]);
    C(Console_("info", "bc_bake")[0].StartsWith("bc_bake info:"), "under the alias the first line begins with bc_bake, which VALtima's rehearsal reads");
    var list = Console_("list");
    C(list.Count == 1 && list[0].Contains("no operation in the registry"), "list of a compiler's layer: no operation yet");
    BakedLayerStore.Set(null, null);
    C(Console_("info")[0] == "bw_bake info: this world has no baked layer." && Console_("list")[0] == "bw_bake list: this world has no layer.", "without a layer: said");
    BakedLayerStore.Set(layer, null);

    // export
    string target = Path.Combine(fx.Root, "out", "exported.bcp");
    var exported = Console_("export " + target);
    C(exported.Single().StartsWith("bw_bake export: the layer (revision 1, 60 records,") && File.ReadAllBytes(target).SequenceEqual(BytesOf(layer)), "export writes the layer byte for byte: " + exported.Single());
    var defaulted = Console_("export");
    string expected = Path.Combine(fx.Folder, "bake", "export", "placements.bcp");
    C(defaulted.Single().EndsWith(expected + ".") && File.ReadAllBytes(expected).SequenceEqual(BytesOf(layer)), "and with no file, to bake/export/placements.bcp of the world's folder: " + defaulted.Single());
    C(Console_("export /proc/nope/x.bcp").Single().Contains("could not be written"), "a path that cannot be written is said");

    // check
    var check = Console_("check all");
    C(check[0] == "bw_bake check: 60 records in the whole layer (2 zones)." && check[1] == "No problem found.", "check all: " + string.Join(" | ", check));
    var zone = Console_("check 0 0");
    C(zone[0] == "bw_bake check: 30 records in zone 0,0 (1 zones).", "check <zx> <zz>: " + zone[0]);
    C(Console_("check 3").Count == 2 && Console_("check 3")[0].Contains("two numbers"), "a zone needs two numbers");

    // refusals
    var onClient = Console_("load", runsWorld: false);
    C(onClient.Single() == "bw_bake: this runs where the world is. Ask the server: bw_bake server <the same words> (admins only).", "a client may not load: " + onClient.Single());
    C(Console_("list", runsWorld: false).Single().Contains("this runs where the world is"), "nor list");
    C(Console_("info", runsWorld: false)[0].StartsWith("bw_bake info:"), "but a client may ask for info");
    C(Console_("hide", runsWorld: false).Single().Contains("a server has no screen") || Console_("hide", runsWorld: false).Single().Contains("hide"), "and hide, which answers for the drawing it has");
    var noWorld = Console_("load", worldLoaded: false);
    C(noWorld.Single() == "bw_bake: load a world first.", "no world loaded: say so");
    C(Console_("info", worldLoaded: false)[0].StartsWith("bw_bake info:"), "info needs no world (it says there is none, or what the store holds)");
    var inGame = Console_("area 40 town");
    C(inGame.Single().Contains("'area' bakes pieces that players built into the layer. That is a later release") && inGame.Single().Contains("Better Continents 10 does the in-game bake"), "the in-game bake is said to be a later release: " + inGame.Single());
    var orphans = Console_("orphans");
    C(orphans.Single().Contains("the server half of baked placements is not running here"), "without the server half running, orphans says so: " + orphans.Single());
    BakedInert.Set("ZoneSystem.PlaceZoneCtrl");
    C(Console_("list").Single().Contains("switched off") && Console_("list").Single().Contains("ZoneSystem.PlaceZoneCtrl"), "an inert plugin answers a world command with the missing member");
    BakedInert.ResetForTests();
    BakedLayerStore.ResetForTests();
  }
}
