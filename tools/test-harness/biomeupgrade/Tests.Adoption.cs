// TASK 1: does BetterWorlds adopt a "legacy" world (a save with no BetterWorlds profile)? These run WorldConfigStore.BeginWorld itself (the code that decides), offline, with the probes it
// was written to have (HasSaveDbProbe, RemoteProbe, LegacyClassifier). The answer is in docs/BIOMEUPGRADE.md with the file and line of each branch.
using System;
using System.IO;
using BetterWorlds.Director.Core;
using Newtonsoft.Json.Linq;

namespace BuHarness;

internal static partial class Tests
{
  private static void Templates()
  {
    Template("lands.json", "{\"profile\":\"harness\"}");
    Template("mountains.json", "{\"ranges\":[]}");
    Template("biomemap_names.json", "{\"version\":1,\"biomes\":[]}");
    Template("roads.json", "{\"roads\":[]}");          // new worlds only
    Template("rivers.json", "{\"rivers\":[]}");        // new worlds only
    Template("world.json", "{\"WorldRadius\":15700,\"EdgeSize\":300,\"Layout\":\"scaled\"}");   // new worlds only
  }

  private static bool Has(string dir, string name) => File.Exists(Path.Combine(dir, name));

  public static void Adoption_NewWorldTest()
  {
    Section("adoption: a NEW world (no save, no profile) adopts every template, the size too, and starts in design mode");
    Env(); Templates();
    var w = NewWorld("AdoptNew");
    WorldConfigStore.BeginWorld(w);
    string dir = ProfileOf(w);
    var marker = JObject.Parse(Marker(dir));
    C(Directory.Exists(dir), "the profile folder was made");
    C((string)marker["Origin"] == "new", "marker origin is 'new' (" + marker["Origin"] + ")");
    C(Has(dir, "lands.json") && Has(dir, "mountains.json") && Has(dir, "biomemap_names.json"), "lands.json, mountains.json and biomemap_names.json were adopted");
    C(Has(dir, "roads.json") && Has(dir, "rivers.json"), "a new world also takes roads.json and rivers.json");
    C(Has(dir, "world.json"), "a new world takes world.json (its size)");
    C(WorldConfigStore.IsNewWorld && (bool)marker["DesignMode"], "IsNewWorld and DesignMode true");
    C(!(bool)marker["Isolated"], "not isolated");
    C(WorldConfigStore.ActiveGeometry.WorldRadius == 15700f, "the world runs at the template's radius 15700 (" + WorldConfigStore.ActiveGeometry.WorldRadius + ")");
  }

  public static void Adoption_LegacyWorldTest()
  {
    Section("adoption: a LEGACY world (a save, no profile) DOES adopt the current templates once (default AdoptTemplatesIntoLegacyWorlds = true) - but not roads, rivers or size");
    Env(); Templates();
    var w = NewWorld("AdoptLegacy", hasSave: true);
    WorldConfigStore.BeginWorld(w);
    string dir = ProfileOf(w);
    var marker = JObject.Parse(Marker(dir));
    C((string)marker["Origin"] == "legacy", "marker origin is 'legacy' (" + marker["Origin"] + ")");
    C(Has(dir, "lands.json") && Has(dir, "mountains.json") && Has(dir, "biomemap_names.json"), "the global templates ARE copied into the legacy world's profile");
    C(!Has(dir, "roads.json") && !Has(dir, "rivers.json"), "roads.json and rivers.json are NOT (a world that existed keeps its ground)");
    C(!Has(dir, "world.json"), "world.json is NOT (a world that existed keeps its size)");
    C(!WorldConfigStore.IsNewWorld, "IsNewWorld is false");
    C(!(bool)marker["DesignMode"], "design mode is off");
    C(!(bool)marker["Isolated"], "not isolated (it adopted)");
    C(WorldConfigStore.ActiveGeometry.IsVanilla, "the world stays vanilla size");
  }

  public static void Adoption_LegacyWorldOptOutTest()
  {
    Section("adoption: AdoptTemplatesIntoLegacyWorlds = false makes the legacy world's profile an empty, isolated one");
    Env(); Templates(); SetAdopt(true, false);
    var w = NewWorld("AdoptLegacyOff", hasSave: true);
    WorldConfigStore.BeginWorld(w);
    string dir = ProfileOf(w);
    var marker = JObject.Parse(Marker(dir));
    C(Directory.Exists(dir) && !Has(dir, "lands.json") && !Has(dir, "mountains.json"), "the profile folder exists and holds no template");
    C((bool)marker["Isolated"], "isolated (treated as vanilla)");
    C((string)marker["Origin"] == "legacy", "origin legacy");
  }

  public static void Adoption_SecondLoadTest()
  {
    Section("adoption: a world with a profile never adopts again, whatever the templates say now");
    Env(); Templates();
    var w = NewWorld("AdoptTwice", hasSave: true);
    WorldConfigStore.BeginWorld(w);
    string dir = ProfileOf(w);
    File.WriteAllText(Path.Combine(dir, "lands.json"), "{\"profile\":\"edited by the world\"}");
    Template("lands.json", "{\"profile\":\"changed template\"}");
    Template("heightmap.cfg", "World Size = 1");
    Reload(w, hasSave: true);
    C(File.ReadAllText(Path.Combine(dir, "lands.json")).Contains("edited by the world"), "the world's own lands.json is untouched");
    C(!Has(dir, "heightmap.cfg"), "a template added later is not adopted by the existing profile");
  }

  public static void Adoption_BetterContinentsTest()
  {
    Section("adoption: a Better Continents world gets an isolated 'legacy-bc' marker and adopts NOTHING (BC's host owns it)");
    Env(); Templates();
    var w = NewWorld("AdoptBc", hasSave: true);
    WorldConfigStore.LegacyClassifier = x => new LegacyInfo { Kind = LegacyKind.LegacyBC };
    WorldConfigStore.BeginWorld(w);
    string dir = ProfileOf(w);
    var marker = JObject.Parse(Marker(dir));
    C((string)marker["Origin"] == "legacy-bc" && (bool)marker["Isolated"], "origin legacy-bc, isolated");
    C(!Has(dir, "lands.json") && !Has(dir, "mountains.json"), "no template adopted");
    C(WorldConfigStore.IsLegacyWorld, "IsLegacyWorld");
    C(WorldConfigStore.IsBetterContinentsProfile(dir), "IsBetterContinentsProfile(dir) is true");
  }

  public static void Adoption_RemoteClientTest()
  {
    Section("adoption: a client of somebody else's server makes no profile folder at all");
    Env(); Templates();
    var w = NewWorld("AdoptRemote");
    WorldConfigStore.RemoteProbe = () => true;
    WorldConfigStore.BeginWorld(w);
    C(!Directory.Exists(ProfileOf(w)), "no folder made");
    C(WorldConfigStore.IsRemoteClient, "IsRemoteClient");
  }
}
