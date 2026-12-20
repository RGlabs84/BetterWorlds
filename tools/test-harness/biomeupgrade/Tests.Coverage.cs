// TASK 2 (CoversPoint) and the pin on painted biomes: what the painted map decides, what BiomeUpgrade's legacy answer takes away, the no-allocation promise of the builder-thread functions.
using System;
using System.Reflection;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.BiomeHost;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Lands.Core;
using BetterWorlds.Director.Core.Maps;

namespace BuHarness;

internal static partial class Tests
{
  // A 10 x 10 map over a 2000 m square (R = 1000, no edge): column 0..9 west to east, row 0 = north. Pixel centres are 222 m apart.
  //   row 0 (z = +1000): all black     row 1 (z = +778): Meadows (1)   row 2 (z = +556): wastes (legend 0)   row 3 (z = +333): frostmarsh (legend 1) - a name EWD does not know
  private static (LandsWorldState state, LandsEwd ewd) PaintedState(bool ewdKnowsWastes, bool heightsRule)
  {
    const int n = 10;
    var ids = new byte[n * n];
    for (int x = 0; x < n; x++)
    {
      ids[1 * n + x] = (byte)BiomeMapData.Id.Meadows;
      ids[2 * n + x] = (byte)BiomeMapData.EwdBase;
      ids[3 * n + x] = (byte)(BiomeMapData.EwdBase + 1);
    }
    var map = BiomeMapData.FromGrids(MapGrid8.FromArray(n, n, ids), null, new HeightmapParams(1000f, 0f, 1f, 0.5f));
    var legend = Legend(("wastes", WastesRgb), ("frostmarsh", FrostRgb));
    var fake = ewdKnowsWastes ? new FakeEwd("wastes") : new FakeEwd("somethingelse");
    var ewd = new LandsEwd(legend, null, legend.Resolve(fake), heightsRule);
    var s = new LandsWorldState(LandsProfile.Identity, null, map, false, ewd: ewd);
    return (s, ewd);
  }

  private static float RowZ(int row) => 1000f - row * (2000f / 9f);

  private static void ResetBridge()
  {
    BuBridge.CoverageProbe = null;
    BuBridge.LegacyProbe = null;
    BuBridge.SetHostRegisteredForTests(false);
    BuBridge.SetGatedForTests("wastes");
    BuBridge.CoordinateScaleProbe = null;
  }

  public static void Coverage_PaintedMapTest()
  {
    Section("CoversPoint: the painted biome map decides a point where it has an opinion, and nowhere else");
    ResetBridge();
    var (s, ewd) = PaintedState(ewdKnowsWastes: true, heightsRule: false);
    float x = 100f;
    C(!LandsCoverage.Covers(s, x, RowZ(0)), "a black pixel: no opinion, not covered");
    C(LandsCoverage.Covers(s, x, RowZ(1)), "a painted Meadows pixel: covered");
    C(LandsCoverage.Covers(s, x, RowZ(2)), "a painted wastes pixel EWD knows: covered");
    C(!LandsCoverage.Covers(s, x, RowZ(3)), "a painted name EWD does not know (frostmarsh): no opinion, not covered");
    C(!LandsCoverage.Covers(s, 5000f, 0f) && !LandsCoverage.Covers(s, 0f, -5000f), "outside the image: not covered");
    C(!LandsCoverage.Covers(LandsWorldState.Inert, x, RowZ(1)), "an inert state (no map, or a Better Continents world): nothing covered");
    var (s2, _) = PaintedState(ewdKnowsWastes: false, heightsRule: false);
    C(!LandsCoverage.Covers(s2, x, RowZ(2)), "wastes painted but EWD has no such biome (the Wastes mod is missing): not covered");
    // the same through the bridge BiomeUpgrade's host calls
    LandsRuntime.Publish(s);
    BuBridge.CoverageProbe = LandsCoverage.Covers;
    C(BuBridge.Covers(x, RowZ(1)) && !BuBridge.Covers(x, RowZ(0)), "BuBridge.Covers follows the published state");
    BuBridge.CoverageProbe = (_, _) => throw new InvalidOperationException("boom");
    C(!BuBridge.Covers(x, RowZ(1)), "a probe that throws answers false (the relabel then decides)");
    ResetBridge();
    LandsRuntime.Reset();
  }

  public static void Coverage_PinTest()
  {
    Section("the pin: a painted biome BiomeUpgrade gates has no opinion on legacy ground, and brings its heights elsewhere");
    ResetBridge();
    var (s, ewd) = PaintedState(ewdKnowsWastes: true, heightsRule: false);
    float x = 100f, zWastes = RowZ(2), zMeadows = RowZ(1);
    var probe = new NoProbe();
    // BiomeUpgrade absent: today's behaviour, exactly
    var r = LandsLabeling.Resolve(ref probe, s, x, zWastes, Heightmap.Biome.Plains, out bool painted, out bool bearing);
    C(r == (Heightmap.Biome)1024 && painted && !bearing, "no BiomeUpgrade: painted wastes is a label only on a world made before 0.11.2 (heights rule off), as it always was");
    C(!ewd.IsGated(BiomeMapData.Id.Meadows) && !ewd.IsGated((BiomeMapData.Id)BiomeMapData.EwdBase), "no BiomeUpgrade: nothing is gated");
    // BiomeUpgrade is the host; the point is legacy (explored ground, or the river pass, or no state)
    BuBridge.SetHostRegisteredForTests(true);
    BuBridge.LegacyProbe = (px, pz, pre) => true;
    r = LandsLabeling.Resolve(ref probe, s, x, zWastes, Heightmap.Biome.Plains, out painted, out bearing);
    C(r == Heightmap.Biome.Plains && !painted && !bearing, "legacy point: the painted wastes pixel is ignored, the natural biome (Plains) stands");
    C(!LandsCoverage.Covers(s, x, zWastes), "and the point is not 'covered' (BiomeUpgrade's own pin keeps its relabel out there anyway)");
    r = LandsLabeling.Resolve(ref probe, s, x, zMeadows, Heightmap.Biome.Plains, out painted, out bearing);
    C(r == Heightmap.Biome.Meadows && painted, "a painted BASE biome is never gated: Meadows still applies on legacy ground");
    // not legacy (a new world, or outside the pin)
    BuBridge.LegacyProbe = (px, pz, pre) => false;
    r = LandsLabeling.Resolve(ref probe, s, x, zWastes, Heightmap.Biome.Plains, out painted, out bearing);
    C(r == (Heightmap.Biome)1024 && painted && bearing, "not legacy: painted wastes applies AND brings its biome's heights even on a world whose heights rule is off");
    C(LandsCoverage.Covers(s, x, zWastes), "and the point is covered");
    // tile corners: (64 i - 32): the height-function labels
    float cx = 96f, cz = 480f;            // (96 + 32) and (480 + 32) are multiples of 64; z = 480 reads the wastes row
    C(LandsBiomeRules.IsTileCorner(cx, cz), "(96, 480) is a tile corner");
    var rowOfCorner = MapRowOf(cz);
    r = LandsLabeling.Resolve(ref probe, s, cx, cz, Heightmap.Biome.Plains, out painted, out bearing);
    C(rowOfCorner == 2 ? (r == (Heightmap.Biome)1024 && bearing) : true, "a tile corner on a wastes pixel (not legacy): the label is returned so the four-corner blend blends the biome (row " + rowOfCorner + ")");
    BuBridge.LegacyProbe = (px, pz, pre) => true;
    r = LandsLabeling.Resolve(ref probe, s, cx, cz, Heightmap.Biome.Plains, out painted, out bearing);
    C(r == Heightmap.Biome.Plains && !painted, "the same corner on legacy ground: the natural biome");
    // gated names come from the config
    BuBridge.SetGatedForTests("frostmarsh");
    C(!ewd.IsGated((BiomeMapData.Id)BiomeMapData.EwdBase) && ewd.IsGated((BiomeMapData.Id)(BiomeMapData.EwdBase + 1)), "[BiomeUpgrade] GatedBiomes decides which names are gated");
    C(BuRules.ParseGated("wastes, Frost;marsh  x").Count == 4 && BuRules.ParseGated(null).Count == 0, "the config text is split on comma, semicolon and space");
    ResetBridge();
  }

  private static int MapRowOf(float z) => (int)(((1000f - z) / 2000f) * 9f + 0.5f);

  private struct NoProbe : IHeightProbe
  {
    public float FinalHeight(Heightmap.Biome biome, float wx, float wz) => 50f;
  }

  public static void Coverage_ThreadRulesTest()
  {
    Section("builder-thread rules: the coverage and pin functions allocate nothing, take no lock and survive a throwing probe");
    ResetBridge();
    var (s, _) = PaintedState(true, true);
    LandsRuntime.Publish(s);
    BuBridge.CoverageProbe = LandsCoverage.Covers;
    BuBridge.SetHostRegisteredForTests(true);
    BuBridge.LegacyProbe = (px, pz, pre) => pz < 600f;
    void Spin(int n)
    {
      bool any = false;
      for (int i = 0; i < n; i++)
      {
        float z = RowZ(i % 4);
        any ^= BuBridge.Covers(i % 1500, z);
        any ^= BuBridge.IsLegacy(i % 1500, z);
      }
      if (any && Checks < 0) throw new Exception("never");
    }
    Spin(200000);                                  // warm up: JIT tiers, delegates, thread statics (a one-time cost is not a per-call allocation)
    long a = Allocated(() => Spin(1000000));
    C(a < 1024, "1,000,000 calls of Covers and IsLegacy allocated " + a + " bytes (a per-call allocation would be at least 24,000,000; allowed: under 1 KiB of runtime noise)");
    // a control that can fail: a call that does allocate shows up in the same instrument
    long control = Allocated(() => { var l = new System.Collections.Generic.List<int>(); for (int i = 0; i < 100; i++) l.Add(i); });
    C(control > 0, "the instrument sees an allocation (control: " + control + " bytes)");
    BuBridge.LegacyProbe = (px, pz, pre) => throw new InvalidOperationException("boom");
    C(BuBridge.IsLegacy(0, 0), "a legacy probe that throws answers 'legacy' (a failing check must never let a new biome reach explored ground)");
    // BiomeUpgrade passes REAL metres and wants real metres back; BetterLands lives in game coordinates (they differ only under Expand World Size's stretch, which BetterWorlds asks to be 1)
    float askedX = 0, askedZ = 0;
    BuBridge.LegacyProbe = (px, pz, pre) => { askedX = px; askedZ = pz; return pre; };
    BuBridge.CoordinateScaleProbe = () => 2f;
    BuBridge.IsLegacy(100f, 50f);
    C(askedX == 200f && askedZ == 100f, "stretch 2: a game coordinate (100, 50) is asked as real metres (200, 100): " + askedX + ", " + askedZ);
    C(!BuBridge.IsLegacy(100f, 50f), "and the preGeneration argument is false (BiomeUpgrade tracks Pregenerate itself)");
    float probedX = 0;
    BuBridge.CoverageProbe = (px, pz) => { probedX = px; return true; };
    BuBridge.Covers(200f, 100f);
    C(probedX == 100f, "stretch 2: CoversPoint(real 200) reads BetterLands' map at game 100 (" + probedX + ")");
    BuBridge.CoordinateScaleProbe = () => 0f;
    BuBridge.Covers(200f, 100f);
    C(probedX == 200f, "a scale of 0 (nonsense) counts as 1");
    BuBridge.CoordinateScaleProbe = () => throw new InvalidOperationException("boom");
    BuBridge.Covers(200f, 100f);
    C(probedX == 200f, "a scale probe that throws counts as 1");
    ResetBridge();
    LandsRuntime.Reset();
  }
}
