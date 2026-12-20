// TASK 2: the IUpgradeHost of BetterWorlds - ownership, the state in the profile (new worlds too), the radius, the backup - and the soft dependency: no BiomeUpgrade type is touched without the plugin.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.BiomeHost;

namespace BuHarness;

internal static partial class Tests
{
  private static bool BiomeUpgradeLoaded() => AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "BiomeUpgrade");

  // ONE test, first by name: it must run before anything has loaded BiomeUpgrade.
  public static void A0_SoftDependencyTest()
  {
    Section("soft dependency: without the plugin, BetterWorlds never loads BiomeUpgrade's assembly; with it, the host registers");
    C(!BiomeUpgradeLoaded(), "before the test: the BiomeUpgrade assembly is not loaded in this process");
    Env();                                                    // BepInEx's paths (the Chainloader's static state needs them)
    Chainloader.PluginInfos.Remove(BuRules.PluginGuid);
    C(!BuBridge.TryRegisterHost() && !BuBridge.HostRegistered, "no BiomeUpgrade in the chainloader: TryRegisterHost is false");
    C(!BuBridge.IsGated("wastes") && !BuBridge.IsLegacy(1, 1) && !BuBridge.Covers(1, 1), "gated / legacy / covered all answer 'no' without a host");
    var s = PaintedState(true, false).state;
    C(!LandsCoverageTouch(s), "the Lands labelling and coverage run without the plugin");
    C(!BiomeUpgradeLoaded(), "after all of that the BiomeUpgrade assembly is STILL not loaded");
    // the control: calling the registrar directly (what a missing guard would do) does load it, so the instrument can fail
    ControlLoadsIt();
    C(BiomeUpgradeLoaded(), "control: calling the registrar bypassing the guard loads BiomeUpgrade (so the check above can fail)");
    BuBridge.SetHostRegisteredForTests(false);
    // now with the plugin 'present'
    Chainloader.PluginInfos[BuRules.PluginGuid] = null;
    try
    {
      int logFrom = LogLines.Count;
      C(BuBridge.TryRegisterHost() && BuBridge.HostRegistered, "plugin in the chainloader: TryRegisterHost registers");
      foreach (var line in LogLines.Skip(logFrom)) System.Console.WriteLine("   log: " + line);
      C(HostsRegistered() == 1, "BiomeUpgrade now holds exactly one host named BetterWorlds");
      C(BuBridge.IsGated("wastes") && BuBridge.IsGated("WASTES") && !BuBridge.IsGated("frostmarsh"), "with the host registered, 'wastes' is gated (default config)");
      C(BuBridge.LegacyProbe != null && BuBridge.CoreAgreement != null && BuBridge.CoordinateScaleProbe != null, "the legacy probe, the coordinate scale and the state comparison are wired");
    }
    finally { Chainloader.PluginInfos.Remove(BuRules.PluginGuid); ResetBridge(); }
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static bool LandsCoverageTouch(BetterWorlds.Lands.Core.LandsWorldState s) => BetterWorlds.Lands.Core.LandsCoverage.Covers(s, 100f, 5000f);

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static void ControlLoadsIt() { try { BuRegistrar.Register(); } catch (Exception e) { System.Console.WriteLine("   (control) Register threw " + e.GetType().Name + ": " + e.Message); } }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static int HostsRegistered()
  {
    // the core keeps its hosts in Runtime._hosts (internal): read it, so this works against the real BiomeUpgrade.dll as against the stand-in
    var runtime = typeof(BiomeUpgrade.Game.Api).Assembly.GetType("BiomeUpgrade.Game.Runtime");
    var hosts = (BiomeUpgrade.Game.IUpgradeHost[])runtime.GetField("_hosts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
    return hosts.Count(h => h.Name == "BetterWorlds");
  }

  public static void Host_OwnsTest()
  {
    Section("host: BetterWorlds keeps the state of every world it gives a profile, not of a Better Continents world, and on a client only when the server runs BetterWorlds");
    C(BuRules.Owns(true, false, false, false), "host / single player / server, a normal world: owned");
    C(!BuRules.Owns(true, true, false, false), "a Better Continents world: not owned (BC's host owns it)");
    C(!BuRules.Owns(false, false, false, false), "no world / the menu: not owned");
    C(!BuRules.Owns(true, false, true, false), "a client of a server that sent no BetterWorlds profile: not owned (the default host and BiomeUpgrade's own sync decide)");
    C(BuRules.Owns(true, false, true, true), "a client of a BetterWorlds server: owned (the state is the server's profile)");
    C(!BuRules.Owns(true, true, true, true), "a Better Continents world seen from a client: not owned");
    Env();
    var w = NewWorld("HostOwns", hasSave: true);
    C(HostOwns(w), "BuHost.Owns: a world with a save and no profile yet (BetterWorlds will adopt it): owned");
    WorldConfigStore.LegacyClassifier = x => new LegacyInfo { Kind = LegacyKind.LegacyBC };
    C(!HostOwns(w), "BuHost.Owns: the classifier says Better Continents: not owned");
    WorldConfigStore.LegacyClassifier = x => new LegacyInfo { Kind = LegacyKind.LegacyBCMissingPlugin };
    C(!HostOwns(w), "BuHost.Owns: a Better Continents world whose plugin is missing: not owned");
    WorldConfigStore.LegacyClassifier = x => null;
    WorldConfigStore.EndWorld();
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static bool HostOwns(World w) => new BuHost().Owns(w);

  public static void Host_StateInProfileTest()
  {
    Section("host: SaveState / LoadState keep the state in the world's profile folder, and never disturb how a world is adopted");
    Env();
    Template("lands.json", "{\"profile\":\"t\"}");
    Template("world.json", "{\"WorldRadius\":15700,\"EdgeSize\":300,\"Layout\":\"scaled\"}");
    // (a) a NEW world: BiomeUpgrade writes its Native state before the world has begun
    var w = NewWorld("HostNew");
    string text = MakeStateJson("Native", "created with the biome", holes: 0);
    SaveViaHost(w, text);
    C(!Directory.Exists(ProfileOf(w)), "SaveState before the world began did NOT make the profile folder (that would make BeginWorld treat the world as already adopted)");
    WorldConfigStore.BeginWorld(w);
    BuBridge.FlushPending();
    WorldConfigStore.CommitWorld(w);
    string dir = ProfileOf(w);
    var marker = Newtonsoft.Json.Linq.JObject.Parse(Marker(dir));
    C((string)marker["Origin"] == "new" && File.Exists(Path.Combine(dir, "lands.json")) && File.Exists(Path.Combine(dir, "world.json")), "the world was still adopted as NEW: origin new, templates and size adopted");
    C(File.Exists(Path.Combine(dir, StateName)) && File.ReadAllText(Path.Combine(dir, StateName)) == text, "and the state was written into the new profile by FlushPending");
    C(LoadViaHost(w) == "Native", "LoadState reads it back (mode Native)");
    C(RadiusViaHost() == 15700f, "RealWorldRadius is the world.json radius (15700)");
    // (b) an existing world: save over, .bak
    string v2 = MakeStateJson("Upgraded", "second");
    SaveViaHost(w, v2);
    C(File.ReadAllText(Path.Combine(dir, StateName)) == v2 && File.ReadAllText(Path.Combine(dir, StateName + ".bak")) == text, "a second SaveState replaced it atomically and kept the first as .bak");
    C(LoadViaHost(w) == "Upgraded", "LoadState reads the new one");
    // (c) the running mode is not changed by saving: BuBridge only writes the file
    WorldConfigStore.EndWorld();
    // (d) a world with no state
    var w2 = NewWorld("HostNone");
    WorldConfigStore.BeginWorld(w2); WorldConfigStore.CommitWorld(w2);
    C(LoadViaHost(w2) == null, "a world with no state: LoadState returns null");
    WorldConfigStore.EndWorld();
    // (e) a client may not save
    var w3 = NewWorld("HostClient");
    WorldConfigStore.RemoteProbe = () => true;
    WorldConfigStore.BeginWorld(w3);
    C(SaveThrows(w3, text), "SaveState on a remote client throws");
    WorldConfigStore.EndWorld();
    WorldConfigStore.RemoteProbe = () => false;
    RadiusDefault();
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static void SaveViaHost(World w, string json) => new BuHost().SaveState(w, BiomeUpgrade.Core.UpgradeState.FromJson(json));

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static string LoadViaHost(World w) => new BuHost().LoadState(w)?.Mode.ToString();

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static float RadiusViaHost() => new BuHost().RealWorldRadius;

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static bool SaveThrows(World w, string json) => Throws<InvalidOperationException>(() => new BuHost().SaveState(w, BiomeUpgrade.Core.UpgradeState.FromJson(json)));

  private static void RadiusDefault()
  {
    WorldConfigStore.EndWorld();
    C(RadiusViaHost() == 10000f, "with no world the radius is vanilla's 10000");
  }

  public static void Host_BackupTest()
  {
    Section("host: the backup copies the save (db + fwl and their .old, or a chunked world's folder) and the profile folder, checks every copy, and leaves no half-done folder");
    string root = Dir("backup");
    string saves = Path.Combine(root, "worlds_local"); Directory.CreateDirectory(saves);
    string db = Path.Combine(saves, "W.db"), fwl = Path.Combine(saves, "W.fwl");
    File.WriteAllBytes(db, Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray());
    File.WriteAllText(fwl, "meta"); File.WriteAllText(db + ".old", "old db"); File.WriteAllText(fwl + ".old", "old meta");
    string profile = Path.Combine(root, "profile"); Directory.CreateDirectory(profile);
    File.WriteAllText(Path.Combine(profile, "lands.json"), "{}"); File.WriteAllText(Path.Combine(profile, StateName), MakeStateJson("Upgraded")); File.WriteAllText(Path.Combine(profile, "x.tmp"), "half");
    string folder = BuBackup.Make(new[] { db, fwl }, profile, profile, "pre upgrade!", new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc), out var report);
    C(folder == Path.Combine(profile, "biomeupgrade_backup", "20261124T120000Z_pre_upgrade"), "the folder is named by time and label: " + Path.GetFileName(folder));
    C(File.Exists(Path.Combine(folder, "save", "W.db")) && File.Exists(Path.Combine(folder, "save", "W.fwl")), "db and fwl copied");
    C(File.Exists(Path.Combine(folder, "save", "W.db.old")) && File.Exists(Path.Combine(folder, "save", "W.fwl.old")), "their .old siblings copied");
    C(File.Exists(Path.Combine(folder, "profile", "lands.json")) && File.Exists(Path.Combine(folder, "profile", StateName)), "the profile folder's files copied (state included)");
    C(!File.Exists(Path.Combine(folder, "profile", "x.tmp")), "a stray .tmp is left out");
    C(File.ReadAllBytes(Path.Combine(folder, "save", "W.db")).SequenceEqual(File.ReadAllBytes(db)), "the copy is byte for byte the original");
    C(report.Files == 6 && report.Bytes > 5000, "the report counts 6 files (4 of the save, 2 of the profile) and " + report.Bytes + " bytes");
    C(!Directory.GetDirectories(Path.Combine(profile, "biomeupgrade_backup")).Any(d => d.EndsWith(".partial")), "no .partial folder left");
    C(Throws<IOException>(() => BuBackup.Make(new[] { db }, profile, profile, "pre upgrade!", new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc), out _)), "the same time and label again: refused, nothing overwritten");
    // chunked world: a folder
    string chunks = Path.Combine(saves, "C"); Directory.CreateDirectory(Path.Combine(chunks, "sub"));
    File.WriteAllText(Path.Combine(chunks, "_main.fwl2"), "m"); File.WriteAllText(Path.Combine(chunks, "sub", "_main.1.db2"), "chunk");
    string f2 = BuBackup.Make(new[] { chunks + "/" }, null, root, "chunked", new DateTime(2026, 11, 24, 12, 0, 1, DateTimeKind.Utc), out var r2);
    C(File.Exists(Path.Combine(f2, "save", "C", "_main.fwl2")) && File.Exists(Path.Combine(f2, "save", "C", "sub", "_main.1.db2")) && r2.Files == 2, "a chunked world's folder is copied with its sub-folders (2 files, no profile part)");
    C(Throws<InvalidOperationException>(() => BuBackup.Make(new[] { Path.Combine(saves, "missing.db") }, null, root, "none", DateTime.UtcNow, out _)), "no save file at all: refused (a backup of nothing is not a backup)");
    C(!Directory.Exists(Path.Combine(root, "biomeupgrade_backup", "none")) && !Directory.GetDirectories(Path.Combine(root, "biomeupgrade_backup")).Any(d => d.Contains("_none")), "and no folder was left");
    C(BuBackup.SafeLabel("../../etc") == "etc" && BuBackup.SafeLabel("") == "backup" && BuBackup.SafeLabel("a b/c") == "a_b_c", "labels cannot climb out of the backup folder");
    Skip("BuHost.BackupWorld(World): needs the game's SaveSystem paths (World.GetSavePaths, saves folder); the copying it calls (BuBackup.Make) is tested above");
  }
}
