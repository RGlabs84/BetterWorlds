// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds (bw_bake, with bc_bake as an alias only when Better Continents is absent).

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Bootstrap;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Bakes;

// bw_bake (design 3.7): the console tool of the baked layer. Built like bw_bcupgrade and Better Continents' bc_twins: not part of any cheat tree, an answer on
// the console that asked and in the log, and a `server` prefix that reaches a dedicated server for admins (ConsoleTools).
//
//   single player        the player
//   a hosted game        the host at their own console; an admin of the host's list through `bw_bake server ...`
//   a dedicated server   an admin through `bw_bake server ...` (the game checks adminlist.txt)
//   any client           the read-only words: info, stats, hide, show
// No devcommands and no Debug Mode are needed. Every word that changes the world is a dry run unless `confirm` is given, and one operation runs at a time.
internal static class BakeCommands
{
  internal const string PrimaryName = "bw_bake";
  // Better Continents' name for the command, kept so that VALtima's rehearsal tools keep working: registered only when Better Continents is not installed.
  internal const string AliasName = "bc_bake";

  /// <summary>Whether the alias may be registered: Better Continents (plugin id BetterContinents) is not loaded and nobody else holds the name.</summary>
  internal static bool AliasAllowed()
  {
    try
    {
      if (Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey("BetterContinents"))
        return false;
    }
    catch (Exception)
    {
      // The chainloader's list is not there (the offline suite): no Better Continents.
    }
    return true;
  }

  private static readonly List<string> Options = new() { "help", "info", "stats", "hide", "show", "list", "check", "load", "undo", "export", "orphans", "drop", "server" };

  /// <summary>Registers bw_bake (and bc_bake when no other mod holds that name) with the game's console. Safe to call again: it replaces its own entries.</summary>
  public static void Register()
  {
    Add(PrimaryName);
    if (AliasAllowed())
      Add(AliasName);
  }

  private static void Add(string name)
  {
    // Named arguments: 1.0.15 inserted hideBehindDevCommands into the constructor (Terminal.cs:152).
    new Terminal.ConsoleCommand(name,
      "[help | info | list | check | load | undo | export | orphans | drop ... | server ...] - Better Worlds: the baked layer of towns held as world data (" + name + " help)",
      args => Run(args, name),
      isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
      optionsFetcher: () => Options, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
  }

  // The answer goes to the console that asked, the log, and the admin a server runs it for (ConsoleTools).
  private static void Run(Terminal.ConsoleEventArgs args, string name) => RunLine(ConsoleTools.Rest(args, name), ConsoleTools.Output(args.Context), name);

  /// <summary>
  /// Runs a command line as the console would (the studio's buttons use it). <paramref name="server"/>: send it to the machine that runs the world when this
  /// is not that machine (an admin's button on a client).
  /// </summary>
  public static void RunLine(string line, Terminal? console, bool server)
  {
    var output = ConsoleTools.Output(console);
    if (server && ZNet.instance != null && !ZNet.instance.IsServer())
    {
      SendToServer(line, output, PrimaryName);
      return;
    }
    RunLine(line, output, PrimaryName);
  }

  internal static void RunLine(string text, Action<string> output, string name)
  {
    var command = BakeCommandLine.Parse(text, name);
    if (command.Error != null)
    {
      output(command.Error);
      output(BakeCommandLine.Usage(name));
      return;
    }
    var net = ZNet.instance;
    bool inWorld = BakeServices.World.Ready;
    var refusal = BakeCommandLine.Refusal(command.Verb, net != null && net.IsServer(), inWorld, name);
    if (refusal != null)
    {
      output($"{name}: {refusal}");
      return;
    }
    switch (command.Verb)
    {
      case BakeVerb.Help:
        Help(output, name);
        return;
      case BakeVerb.Server:
        SendToServer(command.Text ?? "", output, name);
        return;
      case BakeVerb.Info:
        Info(output, name);
        return;
      case BakeVerb.Stats:
      case BakeVerb.Hide:
      case BakeVerb.Show:
        ClientTool(command.Verb, output, name);
        return;
      case BakeVerb.InGame:
        output($"{name}: '{command.Text}' bakes pieces that players built into the layer. That is a later release of Better Worlds. "
          + "This one loads layers a compiler made ('load'), goes back ('undo'), and checks and exports them. Better Continents 10 does the in-game bake in its own worlds.");
        return;
    }
    if (BakedInert.IsInert)
    {
      output($"{name}: baked placements are switched off: this game build lacks {BakedInert.Reason}.");
      return;
    }
    var who = WhoIsAsking();
    var ctx = BakeRuntime.Context(output, who, name);
    if (ctx == null)
    {
      output($"{name}: load a world first.");
      return;
    }
    switch (command.Verb)
    {
      case BakeVerb.List:
        {
          var layer = BakedLayerStore.Current;
          if (layer == null)
          {
            output($"{name} list: this world has no layer.");
            return;
          }
          foreach (var line in BakeReport.ListLines(layer.Registry.Operations, ctx.Store.KeptRevisions(), layer.Revision, name))
            output(line);
          return;
        }
      case BakeVerb.Check:
        Check(command, output, name);
        return;
      case BakeVerb.Export:
        Export(command.Text, output, name);
        return;
      case BakeVerb.Orphans:
        Orphans(command, output, name);
        return;
      case BakeVerb.Undo:
        Start(BakeRunner.Undo(ctx, command.Words), "an undo", output, name);
        return;
      case BakeVerb.Drop:
        Start(BakeRunner.Drop(ctx, new DropScope { Compiler = command.Compiler, Bake = command.Number ?? 0 }, command.Words), "a drop", output, name);
        return;
      case BakeVerb.DropWorld:
        Start(BakeRunner.DropWorld(ctx, command.Words), "a drop of the world's layer", output, name);
        return;
      case BakeVerb.Load:
        Load(ctx, command, output, name);
        return;
    }
  }

  // An operation is a coroutine of the plugin; Guard says what goes wrong when it throws, and keeps nesting honest.
  private static void Start(IEnumerator routine, string what, Action<string> output, string name)
  {
    var host = BetterBakesModule.Instance;
    if (host == null)
    {
      output($"{name}: the plugin is not running.");
      return;
    }
    host.StartCoroutine(BakeRunner.Guard(routine, output, what, name));
  }

  // ------------------------------------------------------------------------------------------------ who asks, and where

  // Who runs the command: the player at this console, or the admin the server runs it for.
  private static BakeWho WhoIsAsking()
  {
    var net = ZNet.instance;
    var caller = ConsoleTools.RemoteCaller;
    if (caller != null && net != null)
    {
      var peer = net.GetPeer(caller);
      if (peer != null)
        return new BakeWho
        {
          Name = string.IsNullOrEmpty(peer.m_playerName) ? "an admin" : peer.m_playerName,
          Notify = text => Tell(peer, text),
        };
    }
    var localWho = LocalWho();
    if (localWho != null)
      return localWho;
    return new BakeWho { Name = "server console" };
  }

  // The player at this machine's console, if there is one. (A field, for the offline tests: the game's Player class cannot be touched outside the engine.)
  internal static Func<BakeWho?> LocalWho = () =>
  {
    var local = Player.m_localPlayer;
    if (local == null)
      return null;
    return new BakeWho
    {
      Name = local.GetPlayerName(),
      Notify = text => MessageHud.instance?.ShowMessage(MessageHud.MessageType.TopLeft, text),
    };
  };

  // One top-left message on an admin's screen.
  private static void Tell(ZNetPeer peer, string text)
  {
    try
    {
      ZRoutedRpc.instance?.InvokeRoutedRPC(peer.m_uid, "ShowMessage", (int)MessageHud.MessageType.TopLeft, text);
    }
    catch (Exception)
    {
      // The admin left.
    }
  }

  // Where the one who asks stands: the host's player, or the admin's peer; null at a server's own console.
  private static (float x, float z)? CallerPlace()
  {
    var net = ZNet.instance;
    var caller = ConsoleTools.RemoteCaller;
    if (caller != null && net != null && net.GetPeer(caller) is { } peer)
    {
      var at = peer.GetRefPos();
      return (at.x, at.z);
    }
    return LocalPlace();
  }

  // Where the player at this machine's console stands, if there is one (a field for the offline tests, as LocalWho is).
  internal static Func<(float x, float z)?> LocalPlace = () =>
  {
    var local = Player.m_localPlayer;
    if (local == null)
      return null;
    var at = local.transform.position;
    return (at.x, at.z);
  };

  // ------------------------------------------------------------------------------------------------ the words that are not operations

  private static void SendToServer(string rest, Action<string> output, string name)
  {
    var net = ZNet.instance;
    if (net == null)
    {
      output($"{name} server: not connected to a server.");
      return;
    }
    // A line the server would refuse is said here, before it travels.
    var command = BakeCommandLine.Parse(rest, name);
    if (command.Error != null)
    {
      output(command.Error);
      return;
    }
    string line = (name + " " + rest).Trim();
    if (net.IsServer())
    {
      // This machine runs the world; ZNet.RemoteCommand would log a null peer here.
      Console.instance.TryRunCommand(line);
      return;
    }
    net.RemoteCommand(line);
    output("Asked the server (admins only); its answer comes back here and goes to its log.");
  }

  private static void Help(Action<string> output, string name)
  {
    output(BakeCommandLine.Usage(name));
    output($"{name} works on the world's baked layer: a town held as world data, not objects. Every piece in it is drawn and solid on every client at no cost in instances, save size or network traffic; only pieces with a state (doors, stations) are real objects.");
    output($"{name} info | list | check [all | zx zz]   what this machine holds, the operations, and checks of the layer against itself and the world.");
    output($"{name} load [file]                         a compiler's placements.bcp into the running world (a dry run unless 'confirm'). The layer as it was is kept in the world's bake folder. Without a file: the templates' placements.bcp.");
    output($"{name} undo                                goes back to the layer that was applied before (kept in the bake folder); a second undo goes forward again.");
    output($"{name} export [file]                       writes the layer as it is (default: the world's bake/export folder).");
    output($"{name} drop compiler | bake n | world       takes records (or the whole layer) out without making pieces; 'undo' brings a drop back.");
    output($"{name} orphans [destroy [items]]           live pieces whose record is gone and that hold items (a chest) stay where they are; this lists them.");
    output($"{name} stats | hide | show                 on a client: what the drawing costs, and the drawing off and on (for timing).");
    output($"{name} server ...                          the same on a dedicated server, for admins.");
    output("Every world-changing word is a dry run until you add 'confirm'. A crash or a cut save is healed at the next world load by the reconciliation, which makes every live piece exist exactly once.");
  }

  private static void ClientTool(BakeVerb verb, Action<string> output, string name)
  {
    var tools = BakeServices.Client;
    if (tools.Unavailable != null)
    {
      output($"{name} {verb.ToString().ToLowerInvariant()}: {tools.Unavailable}.");
      return;
    }
    switch (verb)
    {
      case BakeVerb.Stats:
        tools.Stats(output);
        break;
      case BakeVerb.Hide:
        tools.Hide();
        output($"{name} hide: this client's drawing of baked pieces is off; the colliders stay. '{name} show' draws them again.");
        break;
      default:
        tools.Show();
        output($"{name} show: this client draws baked pieces again.");
        break;
    }
  }

  private static void Info(Action<string> output, string name)
  {
    int live = -1;
    if (ZNet.instance != null && ZNet.instance.IsServer() && ZDOMan.instance != null)
      live = ZDOMan.instance.m_objectsByID.Values.Count(z => z.IsValid() && ZDOExtraData.GetInt(z.m_uid, BakedKeys.Id, out _));
    var layer = BakedLayerStore.Current;
    foreach (var line in BakeReport.InfoLines(layer, live, BakeServices.Client.MissingKinds(), name, BakedStorage.Problem))
      output(line);
    // What is a consumable is the game's prefabs' to say: only where a world is up.
    if (layer != null && ZNetScene.instance != null)
      foreach (var line in BakeServices.Server.ConsumableLines(layer))
        output(line);
    if (BakedInert.IsInert)
      output($"Baked placements are switched off: this game build lacks {BakedInert.Reason}.");
    if (BakedStorage.ZonesOutsideWorld > 0)
      output($"{BakeText.Num(BakedStorage.ZonesOutsideWorld)} zones of the layer lie outside this world's reach and are never reached.");
  }

  private static void Orphans(BakeCommand command, Action<string> output, string name)
  {
    var orphans = BakeServices.Orphans;
    if (orphans.Unavailable != null)
    {
      output($"{name} orphans: {orphans.Unavailable}.");
      return;
    }
    var list = orphans.List();
    if (list.Count == 0)
    {
      output($"{name} orphans: none. Every live piece of the layer has its record.");
      return;
    }
    foreach (var orphan in list.Take(40))
      output($"{orphan.Prefab} at {orphan.Position.x:0}, {orphan.Position.y:0}, {orphan.Position.z:0}: {orphan.Reason}{(orphan.HoldsItems ? " (holds items)" : "")}");
    if (list.Count > 40)
      output($"... and {list.Count - 40} more.");
    var chosen = list.Where(o => command.Items || !o.HoldsItems).ToList();
    if (!command.Destroy)
    {
      output($"{list.Count} orphans, {list.Count(o => o.HoldsItems)} holding items. '{name} orphans destroy' shows what would go; 'items' takes the ones that hold items too.");
      return;
    }
    if (!command.Words.Confirm)
    {
      output($"{name} orphans destroy: a dry run, nothing changes. {chosen.Count} of {list.Count} would be destroyed" + (command.Items ? "" : " (the ones that hold items stay; add 'items')") + ". Add 'confirm'.");
      return;
    }
    orphans.Destroy(chosen.Select(o => o.Id), output);
  }

  // ------------------------------------------------------------------------------------------------ export, load, check

  private static void Export(string? file, Action<string> output, string name)
  {
    var layer = BakedLayerStore.Current;
    if (layer == null)
    {
      output($"{name} export: this world has no layer.");
      return;
    }
    string path = file ?? Path.Combine(BakedStorage.BakeFolder.Length > 0 ? BakedStorage.BakeFolder : WorldConfigStore.GlobalDir, "export", BakedFiles.LayerFileName);
    try
    {
      BakedFiles.WriteAtomic(path, layer.Bytes, layer.Length);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
      output($"{name} export: {path} could not be written ({e.Message}).");
      return;
    }
    output($"{name} export: the layer (revision {layer.Revision}, {BakeText.Num(layer.Placements)} records, {BakeText.Bytes(layer.Length)}) is written to {path}.");
  }

  private static void Load(BakeContext ctx, BakeCommand command, Action<string> output, string name)
  {
    string? path = BakeRunner.ResolveFile(ctx, command.Text, out string tried);
    if (path == null || !File.Exists(path))
    {
      output(command.Text == null
        ? $"{name} load: there is no placements.bcp in the templates' folder ({WorldConfigStore.GlobalDir}). Give the file: '{name} load <file>'."
        : $"{name} load: {tried} cannot be found (it is looked for as typed, then in this world's bake folder, the world's folder and the templates' folder).");
      return;
    }
    var bytes = BakedFiles.ReadCapped(path, out string error);
    if (bytes == null)
    {
      output($"{name} load: {path} cannot be read ({error}).");
      return;
    }
    // The dry run echoes the words that make the command again: the file as typed, or for the default one its full path, so that 'confirm' typed back loads the same file
    // (a bare name would find the world's own placements.bcp first).
    Start(BakeRunner.Load(ctx, Path.GetFileName(path), bytes, command.Words, command.Text ?? path), "a load", output, name);
  }

  private static void Check(BakeCommand command, Action<string> output, string name)
  {
    var layer = BakedLayerStore.Current;
    if (layer == null)
    {
      output($"{name} check: this world has no layer.");
      return;
    }
    List<ZoneKey> zones;
    string what;
    var place = CallerPlace();
    if (command.CheckAll || (command.ZoneX == null && place == null))
    {
      zones = layer.Zones.Where(z => z.Placements > 0).Select(z => z.Key).ToList();
      what = "the whole layer";
    }
    else if (command.ZoneX is { } zx && command.ZoneZ is { } zz)
    {
      zones = new List<ZoneKey> { new ZoneKey(zx, zz) };
      what = $"zone {zx},{zz}";
    }
    else
    {
      var at = place!.Value;
      zones = new List<ZoneKey> { ZoneKey.OfPoint(at.x, at.z) };
      what = $"your zone {zones[0]}";
    }
    foreach (var line in BakeCheck.Lines(BakeServices.World, layer, zones, what, ZoneRange.OfWorld(), name))
      output(line);
  }
}
