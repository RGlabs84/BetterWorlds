// TASK 4: the state reaches every client before the generator starts, and a client that cannot honour it is told. The wire code (ZRpc, Steam) needs the game; what is decided is tested here.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx.Bootstrap;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.BiomeHost;

namespace BuHarness;

internal static partial class Tests
{
  private static HelloInfo Hello(string director) => new HelloInfo { Protocol = JoinProtocol.Protocol, Director = director, AlgoHash = "H" };

  public static void Sync_ServerGateTest()
  {
    Section("sync (server): a world with a BiomeUpgrade state refuses a BetterWorlds that cannot carry it, as it refuses a worldgen-algorithm mismatch");
    var mods = new List<ModInfo>();
    JoinVerdict V(HelloInfo h, bool wg, bool match, bool state, out string reason)
      => JoinProtocol.Decide(h, wg, match, "0.11.5", "H", mods, 0, out reason, null, state);
    C(V(Hello("0.11.4"), true, true, true, out string r1) == JoinVerdict.Kick && r1.Contains("BiomeUpgrade") && r1.Contains("0.11.5"), "0.11.4 client, state, RequireMatchingClients: removed, and told why: " + r1);
    C(V(Hello("0.11.3"), true, true, true, out _) == JoinVerdict.Kick, "0.11.3 client: removed");
    C(V(Hello("0.11.5"), true, true, true, out string r2) == JoinVerdict.Release && r2 == "", "0.11.5 client: released");
    C(V(Hello("0.12.0"), true, true, true, out _) == JoinVerdict.Release, "0.12.0 client: released (>=, never ==)");
    C(V(Hello("0.11.4"), true, false, true, out string r3) == JoinVerdict.Release && r3.Contains("BiomeUpgrade"), "RequireMatchingClients off: the player stays, the reason is said");
    C(V(Hello("0.11.4"), true, true, false, out string r4) == JoinVerdict.Release && r4 == "", "a world WITHOUT a state asks nothing new of an old client (nothing changed for existing worlds)");
    C(V(null, true, true, true, out _) == JoinVerdict.Kick, "no hello (vanilla) on a worldgen-active world with matching required: removed, as before");
    C(!BuRules.AtLeast("0.11.5-beta", "0.11.5") == false && BuRules.AtLeast("0.11.10", "0.11.5") && !BuRules.AtLeast("0.11.4", "0.11.5") && !BuRules.AtLeast("", "0.11.5") && !BuRules.AtLeast("x", "0.11.5"), "version compare: numeric, suffix ignored, unreadable = older");
    C(BuRules.StateSupportProblem(false, "0.1.0") == null, "no state: no problem for any version");
  }

  public static void Sync_ClientCheckTest()
  {
    Section("sync (client): the profile's state is checked before the world starts: refused when this game cannot honour it, said when it cannot know");
    string upgraded = MakeStateJson("Upgraded"), off = MakeStateJson("Off", holes: 0);
    C(BuRules.ClientCheck(true, upgraded, pluginInstalled: false, "0.11.5", out string m1) == BuClientVerdict.Refuse && m1.Contains("BiomeUpgrade"), "state, BiomeUpgrade missing: the join is refused, with the mod named");
    C(BuRules.ClientCheck(true, upgraded, true, "0.11.5", out string m2) == BuClientVerdict.Ok && m2 == "", "state, BiomeUpgrade installed: fine");
    C(BuRules.ClientCheck(true, off, false, "0.11.5", out _) == BuClientVerdict.Ok, "a state that is Off, no plugin: nothing to honour");
    C(BuRules.ClientCheck(true, "{broken", true, "0.11.5", out string m3) == BuClientVerdict.Warn && m3.Contains(StateName), "an unreadable state, plugin installed: a loud warning naming the file");
    C(BuRules.ClientCheck(true, "{broken", false, "0.11.5", out _) == BuClientVerdict.Refuse, "an unreadable state and no plugin: refused (cannot know it is harmless)");
    C(BuRules.ClientCheck(false, null, true, "0.11.4", out string m4) == BuClientVerdict.Warn && m4.Contains("0.11.4"), "NO state from a server whose BetterWorlds cannot carry one (0.11.4), BiomeUpgrade installed here: warned");
    C(BuRules.ClientCheck(false, null, true, "0.11.5", out _) == BuClientVerdict.Ok, "no state from a server that could carry one: fine");
    C(BuRules.ClientCheck(false, null, false, "0.11.4", out _) == BuClientVerdict.Ok, "no state, no BiomeUpgrade here: nothing to warn about");
  }

  public static void Sync_ProfileFlowTest()
  {
    Section("sync (client): the server's copy of the state is what the client reads, from the join profile, with no file on the client's disk");
    Env();
    string stateText = MakeStateJson("Upgraded", "from the server");
    var w = NewWorld("SyncClient");
    WorldConfigStore.RemoteProbe = () => true;
    WorldConfigStore.BeginWorld(w);
    WorldConfigStore.CommitWorld(w);
    C(WorldConfigStore.IsRemoteClient && !Directory.Exists(ProfileOf(w)), "a remote client with no folder of its own");
    var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [StateName] = Encoding.UTF8.GetBytes(stateText) };
    C(BuBridge.CheckServerProfile(files, "0.11.5") is { } refusal ? refusal.Contains("BiomeUpgrade") : false, "no BiomeUpgrade in the chainloader: CheckServerProfile returns the refusal text");
    Chainloader.PluginInfos[BuRules.PluginGuid] = null;                      // BiomeUpgrade is 'loaded'
    try
    {
      C(BuBridge.CheckServerProfile(files, "0.11.5") == null, "BiomeUpgrade loaded: no refusal");
      WorldConfigStore.SetServerProfile(files, new string[0], new[] { new KeyValuePair<string, bool>(StateName, true) });
      C(WorldConfigStore.Exists(StateName), "the state is visible through the store before the generator starts");
      string text = BuBridge.LoadStateText(w, out string problem);
      C(text == stateText && problem == "", "LoadStateText hands the client the server's exact text");
      C(LoadsAs(text, "Upgraded", 3), "and the core's reader loads it (mode Upgraded, 3 holes)");
      WorldConfigStore.SetServerProfile(new Dictionary<string, byte[]>(), new[] { StateName }, new[] { new KeyValuePair<string, bool>(StateName, true) });
      C(BuBridge.LoadStateText(w, out _) == null && !WorldConfigStore.Exists(StateName), "a server profile without it (the file is absent there): no state, never a stray local copy");
      WorldConfigStore.SetServerProfile(new Dictionary<string, byte[]> { [StateName] = Encoding.UTF8.GetBytes("{nope") }, new string[0], new[] { new KeyValuePair<string, bool>(StateName, true) });
      C(BuBridge.LoadStateText(w, out string bad) == null && bad.Contains("from the server"), "a corrupt server copy: null with the reason: " + bad);
    }
    finally { Chainloader.PluginInfos.Remove(BuRules.PluginGuid); WorldConfigStore.EndWorld(); }
  }

  public static void Sync_JoinProfileCarriesItTest()
  {
    Section("sync (server): the state file is part of the join profile of a world that has one, and absent from the others");
    Env();
    var w = NewWorld("SyncServer");
    WorldConfigStore.BeginWorld(w);
    WorldConfigStore.CommitWorld(w);
    C(WorldConfigStore.SyncedFiles.ContainsKey(StateName) && WorldConfigStore.SyncedFiles[StateName], "registered as a synced worldgen file from the start (before any module registers its own)");
    C(!WorldConfigStore.Exists(StateName) && !BuBridge.ServerWorldHasState(), "a world with no state: the join asks nothing about one");
    BuBridge.StoreState(w, MakeStateJson("Native", "new world", holes: 0));
    C(WorldConfigStore.Exists(StateName) && BuBridge.ServerWorldHasState(), "after the host stored a state the join profile has it (Exists / ServerWorldHasState)");
    C(WorldConfigStore.ReadText(StateName) == File.ReadAllText(Path.Combine(ProfileOf(w), StateName)), "and serves exactly the file's text");
    WorldConfigStore.EndWorld();
  }
}
