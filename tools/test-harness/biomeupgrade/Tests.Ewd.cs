// TASK 3: Expand World Data biomes by NAME. The map stores a legend index, EWD gives the bit at run time; a name is looked up again after EWD rebuilds; the 1.79 type move is bound either way.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Lands.Core;

// The two shapes of EWD's BiomeManager: until 1.78 ExpandWorldData.BiomeManager, from 1.79 ExpandWorldData.Biome.BiomeManager (same members; source:
// libs-Tools/1.0/thirdparty/expand-world-data-2026-10-26/src/ExpandWorldData/biome/BiomeManager.cs:30,85,95,98,107). Static state, as EWD's.
namespace ExpandWorldData.Biome
{
  public static class BiomeManager
  {
    public static Heightmap.Biome LavaBiomes = Heightmap.Biome.AshLands;
    public static Dictionary<Heightmap.Biome, string> BiomeToDisplayName = new() { [Heightmap.Biome.Meadows] = "Meadows" };
    private static Dictionary<string, Heightmap.Biome> nameToBiome = new(StringComparer.OrdinalIgnoreCase) { ["meadows"] = Heightmap.Biome.Meadows };
    public static void Load(params string[] yamlOrder)
    {
      var display = new Dictionary<Heightmap.Biome, string> { [Heightmap.Biome.Meadows] = "Meadows" };
      var lookup = new Dictionary<string, Heightmap.Biome>(StringComparer.OrdinalIgnoreCase) { ["meadows"] = Heightmap.Biome.Meadows };
      int bit = 1024;                      // EWD numbers new biomes from 1024 in yaml order
      foreach (string n in yamlOrder) { display[(Heightmap.Biome)bit] = n; lookup[n] = (Heightmap.Biome)bit; bit <<= 1; }
      BiomeToDisplayName = display;        // a NEW dictionary each load, as EWD does (BiomeManager.cs:192,201)
      nameToBiome = lookup;
    }
    public static bool TryGetBiome(string name, out Heightmap.Biome biome) => nameToBiome.TryGetValue(name, out biome);
    public static bool TryGetDisplayName(Heightmap.Biome biome, out string name) => BiomeToDisplayName.TryGetValue(biome, out name);
    public static Heightmap.Biome GetTerrain(Heightmap.Biome biome) => biome == (Heightmap.Biome)1024 ? Heightmap.Biome.DeepNorth : biome;
  }
}

namespace BuHarness
{
  internal static partial class Tests
  {
    private static EwdBiomeLegend Legend(params (string name, int rgb)[] items)
      => EwdBiomeLegend.Parse(EwdBiomeLegend.ToJson(items.Select(i => new EwdBiomeLegend.Entry(i.rgb, i.name))), BiomeMapData_IsReserved, out _);

    private static bool BiomeMapData_IsReserved(int rgb) => BiomeMapDataFacade.IsReserved(rgb);

    private sealed class FakeEwd : IEwdBiomeResolver
    {
      public readonly Dictionary<string, Heightmap.Biome> Names = new(StringComparer.OrdinalIgnoreCase);
      private object version = new object();
      public bool Installed { get; set; } = true;
      public FakeEwd(params string[] yamlOrder) { Load(yamlOrder); }
      public void Load(params string[] yamlOrder)
      {
        Names.Clear();
        int bit = 1024;
        foreach (string n in yamlOrder) { Names[n] = (Heightmap.Biome)bit; bit <<= 1; }
        version = new object();            // EWD makes a new names object on every load
      }
      public bool TryGetBiome(string name, out Heightmap.Biome biome) => Names.TryGetValue(name, out biome);
      public bool TryGetName(Heightmap.Biome biome, out string name) { name = Names.FirstOrDefault(kv => kv.Value == biome).Key ?? ""; return name.Length > 0; }
      public bool IsLava(Heightmap.Biome biome) => false;
      public Heightmap.Biome Terrain(Heightmap.Biome biome) => biome;
      public object NamesVersion => version;
      public IReadOnlyList<KeyValuePair<Heightmap.Biome, string>> Names_() => Names.Select(kv => new KeyValuePair<Heightmap.Biome, string>(kv.Value, kv.Key)).ToList();
      IReadOnlyList<KeyValuePair<Heightmap.Biome, string>> IEwdBiomeResolver.Names() => Names_();
    }

    private const int WastesRgb = (217 << 16) | (153 << 8) | 64;
    private const int FrostRgb = (90 << 16) | (200 << 8) | 230;

    public static void Ewd_ByNameNotByIdTest()
    {
      Section("EWD biomes: the map stores a legend index; the bit comes from EWD's NAME at run time, whatever order its yaml loads in");
      var legend = Legend(("wastes", WastesRgb), ("frostmarsh", FrostRgb));
      C(legend.Entries.Count == 2 && legend.Warnings.Count == 0, "a legend with wastes and frostmarsh parses with no warning");
      C(legend.IndexOfRgb(WastesRgb) == 0 && legend.IndexOfName("WASTES") == 0, "wastes is entry 0 by its colour and by its name (any case)");
      var a = new FakeEwd("wastes", "frostmarsh");           // yaml order A: wastes first
      var ra = legend.Resolve(a);
      C(ra.BiomeOf(0) == (Heightmap.Biome)1024 && ra.BiomeOf(1) == (Heightmap.Biome)2048, "order A: wastes = 1024, frostmarsh = 2048");
      var b = new FakeEwd("frostmarsh", "extra", "wastes");   // yaml order B: another mod's yaml loads first and one more biome sits between
      var rb = legend.Resolve(b);
      C(rb.BiomeOf(0) == (Heightmap.Biome)4096 && rb.BiomeOf(1) == (Heightmap.Biome)1024, "order B: wastes = 4096, frostmarsh = 1024 (the same legend entries, other bits)");
      C(!ra.SameAs(rb), "the two resolutions differ: an id stored in a file would have meant another biome");
      C(ra.Unresolved.Count == 0 && rb.Unresolved.Count == 0, "no name unresolved in either order");
      // the map's ids do not depend on EWD at all
      C(BiomeMapDataFacade.EwdBase == 10 && BiomeMapDataFacade.IdOf(0) == 10 && BiomeMapDataFacade.IdOf(1) == 11, "the map's ids are EwdBase + the legend index (10, 11), never an EWD bit");
    }

    public static void Ewd_UnresolvedAndLostTest()
    {
      Section("EWD biomes: a name EWD does not know is warned about by name; a name that disappears after a reload is a loud error");
      var legend = Legend(("wastes", WastesRgb), ("frostmarsh", FrostRgb));
      var ewd = new FakeEwd("wastes", "frostmarsh");
      var first = legend.Resolve(ewd);
      var lands = new LandsEwd(legend, null, first, heights: true);
      C(!lands.Refresh(ewd, out _), "nothing changed: Refresh says no");
      ewd.Load("frostmarsh");                                 // the Wastes yaml is gone after a reload
      bool changed = lands.Refresh(ewd, out var before);
      C(changed && ReferenceEquals(before, first), "EWD rebuilt its names without wastes: Refresh sees it and hands back the old resolution");
      C(lands.Resolution.BiomeOf(0) == Heightmap.Biome.None && lands.Resolution.BiomeOf(1) == (Heightmap.Biome)1024, "wastes now reads as no opinion, frostmarsh follows its new bit (1024)");
      var lost = lands.Resolution.LostSince(legend, before);
      C(lost.Count == 1 && lost[0] == "wastes", "LostSince names exactly the biome that went: wastes");
      C(lands.Resolution.Unresolved.Count == 1 && lands.Resolution.Unresolved[0] == "wastes", "Unresolved lists it too");
      string warning = EwdBiomeLegend.UnresolvedWarning(lands.Resolution);
      C(warning != null && warning.Contains("wastes") && warning.Contains("does not know"), "the warning names the biome: " + warning);
      // a name that never resolved is not 'lost'
      var never = new FakeEwd("frostmarsh");
      var l2 = new LandsEwd(legend, null, legend.Resolve(never), true);
      never.Load("frostmarsh", "other");
      l2.Refresh(never, out var before2);
      C(l2.Resolution.LostSince(legend, before2).Count == 0, "a name that never resolved is reported as unresolved, not as lost");
      // EWD not installed
      var none = new FakeEwd("wastes") { Installed = false };
      var rn = legend.Resolve(none);
      C(rn.Unresolved.Count == 2 && !rn.EwdInstalled, "no EWD: every name unresolved");
      C(EwdBiomeLegend.UnresolvedWarning(rn).Contains("not installed"), "and the warning says EWD is not installed");
      // vanilla names and multi-bit answers are never taken as an EWD biome
      var odd = Legend(("Meadows", WastesRgb));
      C(odd.Resolve(ewd).Unresolved.Count == 1, "a vanilla name in an EWD legend reads as no opinion");
    }

    public static void Ewd_WastesLegendEntryTest()
    {
      Section("EWD biomes: `wastes` has a fixed legend colour (217, 153, 64) that is valid, free and chosen by the brush");
      C(EwdBiomeLegend.KnownColour("wastes") == WastesRgb && EwdBiomeLegend.KnownColour("Wastes") == WastesRgb, "KnownColour('wastes') = (217, 153, 64), any case");
      C(EwdBiomeLegend.KnownColour("nothing") == -1, "an unknown name has none");
      C(!BiomeMapDataFacade.IsReserved(WastesRgb), "the colour is not black, a base colour or an alt-biome colour");
      C(BiomeMapDataFacade.ChooseColour(EwdBiomeLegend.Empty, "wastes") == WastesRgb, "the in-game brush gives a new 'wastes' entry exactly that colour");
      var taken = Legend(("other", WastesRgb));
      int fallback = BiomeMapDataFacade.ChooseColour(taken, "wastes");
      C(fallback != WastesRgb && !BiomeMapDataFacade.IsReserved(fallback), "when the colour is already used by another entry the brush picks another free colour (" + fallback.ToString("X6") + ")");
      string sample = EwdBiomeLegend.ToJson(new[] { new EwdBiomeLegend.Entry(WastesRgb, "wastes") });
      var parsed = EwdBiomeLegend.Parse(sample, BiomeMapData_IsReserved, out var err);
      C(err == null && parsed.Entries.Count == 1 && parsed.Entries[0].Name == "wastes" && parsed.Entries[0].Rgb == WastesRgb, "the sample biomemap_names.json parses back to the same entry");
      C(sample.Contains("217") && sample.Contains("153") && sample.Contains("64") && sample.Contains("\"wastes\""), "and reads { rgb: [217, 153, 64], name: wastes }");
    }

    public static void Ewd_TypeMoveTest()
    {
      Section("EWD biomes: EWD 1.79 moved BiomeManager and WorldInfo into namespaces; both names are bound, the new one first");
      C(EwdTypeNames.BiomeManager[0] == "ExpandWorldData.Biome.BiomeManager" && EwdTypeNames.BiomeManager[1] == "ExpandWorldData.BiomeManager", "BiomeManager: 1.79 name first, then the flat one");
      C(EwdTypeNames.WorldInfo[0] == "ExpandWorldData.Compatibility.WorldInfo" && EwdTypeNames.WorldInfo[1] == "ExpandWorldData.WorldInfo", "WorldInfo: 1.79 name first, then the flat one");
      Assembly Make(string typeName)
      {
        var ab = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FakeEwd" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        var mb = ab.DefineDynamicModule("m");
        if (typeName != null) mb.DefineType(typeName, TypeAttributes.Public | TypeAttributes.Class).CreateType();
        return ab;
      }
      var oldOnly = Make("ExpandWorldData.BiomeManager");
      var newOnly = Make("ExpandWorldData.Biome.BiomeManager");
      var both = Make(null);
      var bothMod = ((AssemblyBuilder)both).GetDynamicModule("m");
      var none = Make("Something.Else");
      C(EwdTypeNames.Find(oldOnly, EwdTypeNames.BiomeManager, out string f1) != null && f1 == "ExpandWorldData.BiomeManager", "EWD 1.73 to 1.78: finds ExpandWorldData.BiomeManager");
      C(EwdTypeNames.Find(newOnly, EwdTypeNames.BiomeManager, out string f2) != null && f2 == "ExpandWorldData.Biome.BiomeManager", "EWD 1.79 and later: finds ExpandWorldData.Biome.BiomeManager");
      C(EwdTypeNames.Find(none, EwdTypeNames.BiomeManager, out string f3) == null && f3 == null, "an EWD that has neither: null (the caller says so loudly)");
      C(EwdTypeNames.Find(null, EwdTypeNames.BiomeManager, out _) == null, "no assembly: null, no throw");
      // the binder reads the 1.79 shape end to end (this very assembly holds ExpandWorldData.Biome.BiomeManager above)
      ExpandWorldData.Biome.BiomeManager.Load("wastes", "frostmarsh");
      var thisAsm = typeof(Tests).Assembly;
      var type = EwdTypeNames.Find(thisAsm, EwdTypeNames.BiomeManager, out string foundHere);
      C(type != null && foundHere == "ExpandWorldData.Biome.BiomeManager", "this assembly's fake is found under the 1.79 name");
      var r = EwdBiomes.ReflectOn(type);
      C(r.Installed && r.TryGetBiome("wastes", out var wb) && wb == (Heightmap.Biome)1024, "the reflected resolver finds wastes = 1024 by name");
      C(r.TryGetName((Heightmap.Biome)2048, out string nm) && nm == "frostmarsh", "and names bit 2048 frostmarsh");
      C(r.Terrain((Heightmap.Biome)1024) == Heightmap.Biome.DeepNorth, "GetTerrain is bound (The Wastes' ground is DeepNorth's)");
      C(r.IsLava(Heightmap.Biome.AshLands) && !r.IsLava((Heightmap.Biome)1024), "LavaBiomes is bound");
      object v1 = r.NamesVersion;
      ExpandWorldData.Biome.BiomeManager.Load("frostmarsh", "wastes");        // a reload with another yaml order
      C(!ReferenceEquals(v1, r.NamesVersion) && r.TryGetBiome("wastes", out wb) && wb == (Heightmap.Biome)2048, "after EWD reloads (another yaml order) the NamesVersion object differs and wastes now resolves to 2048");
      C(!r.TryGetBiome("", out _) && !r.TryGetBiome("nonesuch", out _), "an empty or unknown name does not resolve");
    }
  }
}
