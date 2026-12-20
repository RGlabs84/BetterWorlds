// The BiomeUpgrade state file in a world's profile folder: what is stored, how (atomic, a .bak), what an older BetterWorlds does with it, and a newer schema.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.BiomeHost;

namespace BuHarness;

internal static partial class Tests
{
  private const string StateName = "biomeupgrade_state.json";

  // A state as the core writes it (UpgradeState.ToJson of the linked core source), built in a separate method so only the tests that need BiomeUpgrade load it.
  [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
  private static string MakeStateJson(string mode, string note = "t", int holes = 3)
  {
    var zones = Enumerable.Range(0, holes).Select(i => new BiomeUpgrade.Core.ZoneId(i, -i)).ToArray();
    var m = mode == "Native" ? BiomeUpgrade.Core.WorldMode.Native : mode == "Upgraded" ? BiomeUpgrade.Core.WorldMode.Upgraded : BiomeUpgrade.Core.WorldMode.Off;
    return new BiomeUpgrade.Core.UpgradeState(m, "wastes", "W", 42, 20000f, holes > 0 ? BiomeUpgrade.Core.PinKind.Holes : BiomeUpgrade.Core.PinKind.None, 0f, zones, 2, 638000000000000000L, note).ToJson();
  }

  public static void State_PeekTest()
  {
    Section("state file: what counts as a state");
    string upgraded = MakeStateJson("Upgraded");
    var p = BuStateFile.Peek(upgraded);
    C(p.Ok && p.Schema == 1 && p.Mode == "Upgraded" && p.Active, "the core's own ToJson reads back (schema 1, mode Upgraded, active)");
    C(BuStateFile.Peek(MakeStateJson("Off", holes: 0)).Active == false, "mode Off is not active");
    C(!BuStateFile.Peek("").Ok && !BuStateFile.Peek(null).Ok && !BuStateFile.Peek("   ").Ok, "empty text is not a state");
    C(!BuStateFile.Peek("[1,2]").Ok, "a JSON array is not a state");
    C(!BuStateFile.Peek("{\"mode\":\"Upgraded\"}").Ok, "no schema: not a state");
    C(!BuStateFile.Peek("{\"schema\":\"1\",\"mode\":\"Upgraded\"}").Ok, "a text schema: not a state");
    C(!BuStateFile.Peek("{\"schema\":0}").Ok && !BuStateFile.Peek("{\"schema\":-3}").Ok, "schema below 1: not a state");
    C(!BuStateFile.Peek("{not json").Ok, "broken JSON is not a state");
    C(BuStateFile.Peek("{\"schema\":1}").Active, "a state with no mode counts as active (an unreadable mode is never skipped silently)");
    C(BuStateFile.Peek("{not json").Active, "an unreadable file counts as active too");
  }

  public static void State_ForwardCompatTest()
  {
    Section("state file: a NEWER schema with fields this version does not know still loads (readers use >=, never ==)");
    string future = "{\"schema\":7,\"mode\":\"Upgraded\",\"biome\":\"wastes\",\"world\":\"W\",\"seed\":42,\"realRadius\":20000,\"pin\":\"Holes\",\"innerRadiusReal\":0,\"paddingZones\":2," +
                    "\"cutoverUtcTicks\":1,\"note\":\"n\",\"holeZones\":[1,2,3,4],\"futureField\":{\"a\":[1,2,3]},\"anotherNewThing\":true}";
    var p = BuStateFile.Peek(future);
    C(p.Ok && p.Schema == 7 && p.Mode == "Upgraded", "Peek accepts schema 7 with unknown members");
    C(LoadsAs(future, "Upgraded", 2), "the core's reader (UpgradeState.TryFromJson) loads it: mode Upgraded, 2 hole zones");
    string unknownMode = "{\"schema\":2,\"mode\":\"Frobnicate\",\"holeZones\":[]}";
    C(BuStateFile.Peek(unknownMode).Ok, "an unknown mode name is still a state for BetterWorlds");
    C(LoadsAs(unknownMode, "Off", 0), "and reads as the safe value Off in the core (inert)");
  }

  [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
  private static bool LoadsAs(string json, string mode, int holes)
  {
    bool ok = BiomeUpgrade.Core.UpgradeState.TryFromJson(json, out var s, out _);
    return ok && s.Mode.ToString() == mode && s.HoleZones.Length == holes;
  }

  public static void State_WriteReadTest()
  {
    Section("state file: written atomically, the previous version kept as .bak, read back, never garbage");
    string dir = Dir("statefile");
    string path = Path.Combine(dir, StateName);
    string v1 = MakeStateJson("Upgraded", "first"), v2 = MakeStateJson("Upgraded", "second");
    C(BuStateFile.Write(dir, v1, out string e1) && File.Exists(path) && !File.Exists(path + ".bak"), "first write: file there, no .bak yet (" + e1 + ")");
    C(BuStateFile.Read(dir, out string src, out string prob) == v1 && src == "file" && prob == "", "read back the first");
    C(BuStateFile.Write(dir, v2, out _) && File.ReadAllText(path) == v2 && File.ReadAllText(path + ".bak") == v1, "second write: file is v2, .bak is v1");
    C(Directory.GetFiles(dir, "*.tmp").Length == 0, "no temporary file left");
    // writing the same text again changes nothing
    var bakTime = File.GetLastWriteTimeUtc(path + ".bak");
    System.Threading.Thread.Sleep(30);
    C(BuStateFile.Write(dir, v2, out _) && File.ReadAllText(path + ".bak") == v1 && File.GetLastWriteTimeUtc(path + ".bak") == bakTime, "the same text again: no new .bak (v1 stays the previous version)");
    // garbage is refused and nothing changes
    C(!BuStateFile.Write(dir, "oops", out string err) && err.Length > 0 && File.ReadAllText(path) == v2, "a text that is not a state is refused and the file is untouched");
    C(!BuStateFile.Write(Path.Combine(dir, "nope"), v1, out string err2) && err2.Contains("does not exist"), "a profile folder that does not exist is refused: nothing makes it");
    C(!Directory.Exists(Path.Combine(dir, "nope")), "and it was not created");
  }

  public static void State_DamagedTest()
  {
    Section("state file: a damaged file falls back to the .bak, and a damaged file never overwrites a good .bak");
    string dir = Dir("statedamaged");
    string path = Path.Combine(dir, StateName);
    string v1 = MakeStateJson("Upgraded", "one"), v2 = MakeStateJson("Upgraded", "two"), v3 = MakeStateJson("Upgraded", "three");
    BuStateFile.Write(dir, v1, out _); BuStateFile.Write(dir, v2, out _);
    File.WriteAllText(path, "{ truncated");                                   // the file is damaged (a power cut mid-write on a file system without atomic rename)
    string got = BuStateFile.Read(dir, out string src, out string prob);
    C(got == v1 && src == "backup" && prob.Contains("previous version"), "the damaged file reads as the .bak (v1), and says so");
    C(BuStateFile.Write(dir, v3, out _), "a new write over the damaged file succeeds");
    C(File.ReadAllText(path) == v3, "the file is v3");
    C(File.ReadAllText(path + ".bak") == v1, "the good .bak (v1) was NOT replaced by the damaged file's text");
    // both unusable
    File.WriteAllText(path, "x"); File.WriteAllText(path + ".bak", "y");
    C(BuStateFile.Read(dir, out src, out prob) == null && src == "" && prob.Length > 0, "file and .bak both unusable: null, with the reason");
    // missing file, good .bak (a crash between the delete and the move of the fallback path)
    File.Delete(path); File.WriteAllText(path + ".bak", v2);
    C(BuStateFile.Read(dir, out src, out prob) == v2 && src == "backup", "a missing file with a good .bak reads the .bak");
    // nothing at all
    string empty = Dir("stateempty");
    C(BuStateFile.Read(empty, out src, out prob) == null && prob == "", "no file, no .bak: null and no complaint");
    C(BuStateFile.Read(null, out _, out _) == null, "no folder: null");
  }

  public static void State_InterruptedWriteTest()
  {
    Section("state file: a write that dies halfway leaves the old file whole");
    string dir = Dir("stateinterrupted");
    string v1 = MakeStateJson("Upgraded", "one");
    BuStateFile.Write(dir, v1, out _);
    // the writer's temporary file is what a dead writer leaves behind: half a file next to the real one
    File.WriteAllText(Path.Combine(dir, StateName + ".deadbeef.tmp"), "{\"schema\":1,\"mode\":\"Upg");
    C(BuStateFile.Read(dir, out string src, out _) == v1 && src == "file", "the real file is read, the stray .tmp is ignored");
    C(WorldConfigStore.IsJunk(Path.Combine(dir, StateName + ".deadbeef.tmp")), "the Director treats the stray .tmp as junk (never synced, never adopted)");
  }

  public static void State_StoreRulesTest()
  {
    Section("state file: BetterWorlds' world store never adopts, resets or shares it, syncs it as a worldgen file, and an older BetterWorlds knows no such name");
    Env();
    C(!WorldConfigStore.IsCanonicalTemplate(StateName), "not a canonical template (an older BetterWorlds' lists never name it)");
    var names = (System.Collections.Generic.IEnumerable<string>)typeof(WorldConfigStore).GetMethod("TemplateNames", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { true });
    C(!names.Contains(StateName, StringComparer.OrdinalIgnoreCase), "TemplateNames (Adopt / Reset) does not list it");
    C(WorldConfigStore.IsPerWorldOnly(StateName), "it is per-world only (name ends in _state.json): never read from the global folder");
    C(WorldConfigStore.IsSynced(StateName) && WorldConfigStore.IsWorldgenFile(StateName), "it is synced as a worldgen file");
    C(WorldConfigStore.IsInlineSyncExtension(StateName), "inline in the join profile (no map transfer)");
    // adopt + reset leave it alone
    Template("lands.json", "{}");
    Template(StateName, MakeStateJson("Upgraded", "global copy"));
    var w = NewWorld("StateStoreRules");
    WorldConfigStore.BeginWorld(w);
    string dir = ProfileOf(w);
    C(!File.Exists(Path.Combine(dir, StateName)), "a copy of it in the GLOBAL folder is not adopted into a new world");
    WorldConfigStore.CommitWorld(w);
    string own = MakeStateJson("Upgraded", "the world's own");
    BuStateFile.Write(dir, own, out _);
    WorldConfigStore.ResetWorldToVanilla();
    C(File.Exists(Path.Combine(dir, StateName)) && File.ReadAllText(Path.Combine(dir, StateName)) == own, "'Reset world to vanilla' leaves the state in place");
    WorldConfigStore.AdoptGlobalTemplatesIntoWorld();
    C(File.ReadAllText(Path.Combine(dir, StateName)) == own, "'Adopt global templates' does not overwrite it");
    C(WorldConfigStore.ReadText(StateName) == own, "WorldConfigStore.ReadText serves it from the world's folder");
  }
}
