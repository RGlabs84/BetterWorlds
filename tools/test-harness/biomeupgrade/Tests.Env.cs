// The Director's world store needs BepInEx's paths and its two config entries; this sets them up once, in a folder of this run's own, and gives each test a clean slate of templates.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BetterWorlds.Director.Core;

namespace BuHarness;

internal static partial class Tests
{
  private static bool envReady;
  private static ConfigFile envConfig;
  public static string GlobalDir;
  /// <summary>Everything the Director logged through its BepInEx log source, as "[Level] text".</summary>
  public static readonly List<string> LogLines = new();

  /// <summary>BepInEx's config folder inside this run's work folder; the Director's two [Worlds] entries bound; the global template folder empty.</summary>
  public static void Env()
  {
    if (!envReady)
    {
      var game = Dir("game");
      var setPaths = typeof(BepInEx.Paths).GetMethod("SetExecutablePath", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
      setPaths.Invoke(null, new object[] { Path.Combine(game, "valheim.x86_64"), Path.Combine(game, "BepInEx"), null, null });
      Directory.CreateDirectory(BepInEx.Paths.ConfigPath);
      envConfig = new ConfigFile(Path.Combine(BepInEx.Paths.ConfigPath, "harness.cfg"), true);
      var src = new BepInEx.Logging.ManualLogSource("harness");
      src.LogEvent += (_, e) => { lock (LogLines) LogLines.Add($"[{e.Level}] {e.Data}"); };
      typeof(BetterWorldsDirector).GetProperty("Log").SetValue(null, src);
      WorldConfigStore.Initialize(envConfig);
      WorldConfigStore.RegisterSyncedFile("biomemap_names.json", true);      // what BetterLands registers when it wakes (the Director's own store knows only world.json and the state)
      envReady = true;
    }
    GlobalDir = WorldConfigStore.GlobalDir;
    foreach (var f in Directory.GetFiles(GlobalDir)) File.Delete(f);
    foreach (var d in Directory.GetDirectories(GlobalDir)) Directory.Delete(d, true);
    WorldConfigStore.EndWorld();
    WorldConfigStore.RemoteProbe = () => false;
    WorldConfigStore.HasSaveDbProbe = w => false;
    WorldConfigStore.LegacyClassifier = w => null;
    SetAdopt(true, true);
  }

  public static void SetAdopt(bool intoNew, bool intoLegacy)
  {
    var t = typeof(WorldConfigStore);
    ((ConfigEntry<bool>)t.GetField("adoptIntoNew", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Value = intoNew;
    ((ConfigEntry<bool>)t.GetField("adoptIntoLegacy", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Value = intoLegacy;
  }

  public static void Template(string name, string text) => File.WriteAllText(Path.Combine(GlobalDir, name), text);

  public static long uidCounter = 1000;

  public static World NewWorld(string name, bool hasSave = false)
  {
    var w = new World { m_name = name, m_seedName = "seedname", m_uid = ++uidCounter, m_seed = 12345 };     // (not World(name, seed): that one calls Utils.GenerateUID, a Unity call)
    WorldConfigStore.HasSaveDbProbe = x => hasSave;
    return w;
  }

  public static string ProfileOf(World w) => Path.Combine(GlobalDir, "worlds", WorldConfigStore.BuildKey(w));

  public static void Reload(World w, bool hasSave)
  {
    WorldConfigStore.EndWorld();
    WorldConfigStore.HasSaveDbProbe = x => hasSave;
    WorldConfigStore.BeginWorld(w);
    BetterWorlds.Director.Core.BiomeHost.BuBridge.FlushPending();
    WorldConfigStore.CommitWorld(w);
  }

  public static string Marker(string profileDir) => File.ReadAllText(Path.Combine(profileDir, "bw_world.json"));
}
