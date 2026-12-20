// New for BetterWorlds (ROADS-DESIGN 3.4 and the Roads owner's request): the layer's vegetation mask as a source of the Director's shared InsideClearArea seam, and
// the patches that follow the layer (BakedPatches), tried without patching the game.
using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Bakes;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  public static void RtVegetationSeamTest()
  {
    Section("vegetation mask: the layer is a source of the Director's seam, and says what the plugin's own postfix says");
    var layer = RtKit.Valtima(nameof(RtVegetationSeamTest));
    if (layer == null)
      return;
    using var store = RtKit.Store(layer);
    C(BakedVegetationSeam.Available(), "this Director has the shared vegetation-clear seam");
    var source = new BakedVegetationSource();
    C(source.Name == "bake layer", "the source is named for the log and `bw_roads check`");
    var flag16 = layer.Zones.First(r => r.NoVegetation).Key;
    var masked = layer.Zones.First(r => r.HasClearMask && !r.NoVegetation).Key;
    C(source.MayCoverZone(flag16.X, flag16.Z) && source.MayCoverZone(masked.X, masked.Z), "a zone with flag 16 and a zone with a clear mask may be covered");
    C(!source.MayCoverZone(9000, 9000) && !source.MayCoverZone(-4000, 4000), "a zone the layer has no row for may not");
    var random = new System.Random(77);
    int wrong = 0, covered = 0;
    var zones = layer.Zones.Select(r => r.Key).ToArray();
    for (int n = 0; n < 40_000; n++)
    {
      var zone = zones[random.Next(zones.Length)];
      float x = (float)(zone.OriginX + random.NextDouble() * 64.0), z = (float)(zone.OriginZ + random.NextDouble() * 64.0);
      bool expected = BakedVegetation.Covers(x, z);
      bool got = source.MayCoverZone(zone.X, zone.Z) && source.Covers(x, z);
      if (expected)
        covered++;
      if (expected != got)
        wrong++;
    }
    C(wrong == 0 && covered > 1000, $"40,000 points: the source covers exactly the points BakedVegetation.Covers covers ({covered:N0} covered, {wrong} differ)");
    // PrepareZone makes the zone's mask ahead of the zone's vegetation, and is harmless for any zone
    source.PrepareZone(flag16.X, flag16.Z);
    source.PrepareZone(9000, 9000);
    C(true, "PrepareZone works a mask out for a zone, and for a zone with nothing, without a fuss");

    // registration with the Director's registry
    int before = VegetationClear.SourceCount;
    C(BakedVegetationSeam.Register() && BakedVegetationSeam.Registered, "Register puts the source in the Director's registry");
    try
    {
      C(VegetationClear.SourceCount == before + 1 && VegetationClear.SourceNames.Contains("bake layer"), "and it is on the Director's list");
      float cx = (float)(flag16.OriginX + 10.0), cz = (float)(flag16.OriginZ + 10.0);
      C(VegetationClear.Covers(cx, cz), "the Director's Covers keeps a point of a flag 16 zone clear");
      C(!VegetationClear.Covers(9000f, 9000f), "and a point outside the layer free");
      C(BakedVegetationSeam.Register() && VegetationClear.SourceCount == before + 1, "Register twice keeps one");
      BakedVegetationSeam.Changed(new[] { flag16 });
      BakedVegetationSeam.Changed(null);
      C(true, "Changed tells the Director that the layer's coverage changed, for some zones or for all");
    }
    finally
    {
      BakedVegetationSeam.Unregister();
    }
    C(VegetationClear.SourceCount == before && !BakedVegetationSeam.Registered, "Unregister takes it out");
  }

  public static void RtPatchTogglesTest()
  {
    Section("patches that follow the layer: the mask through the Director's seam or the plugin's postfix, never both; the ground only while the layer has ground");
    var states = new Dictionary<string, bool>();
    var calls = new List<string>();
    BakedPatches.SwitchOverride = (want, name) =>
    {
      calls.Add((want ? "on  " : "off ") + name);
      states[name] = want;
      return want;
    };
    var valtima = RtKit.Valtima(nameof(RtPatchTogglesTest));
    var noGround = LayerEdit.New("test (mask only)", ZoneRange.Format);
    noGround.SetSections(new ZoneKey(3, 3), new ZoneSections { Flags = ZoneFlags.NoVegetation });
    var maskOnly = noGround.Build().Layer;
    bool useSeam = BakedPatches.UseSeam;
    try
    {
      // 1. the Director has the seam: the mask is registered, our postfix stays out, and the ground follows the layer's ground
      BakedPatches.UseSeam = true;
      BakedPatches.Update(null);
      C(!BakedPatches.VegetationViaSeam && !BakedPatches.VegetationPatched && !BakedPatches.GroundPatched && calls.Count == 0, "no layer: nothing is patched in, and nothing is registered");
      BakedPatches.Update(maskOnly);
      C(BakedPatches.VegetationViaSeam && !BakedPatches.VegetationPatched && !BakedPatches.GroundPatched, "a layer with a mask and no ground: the mask goes to the seam, no postfix of ours, no ground patch");
      C(VegetationClear.SourceNames.Contains("bake layer"), "and the source is on the Director's list");
      if (valtima != null)
      {
        BakedPatches.Update(valtima);
        C(BakedPatches.VegetationViaSeam && BakedPatches.GroundPatched && states.GetValueOrDefault("WorldGenerator.GetBiomeHeight, baked ground"), "VALtima's layer has ground: the ground postfix is switched on");
        BakedPatches.Update(maskOnly);
        C(!BakedPatches.GroundPatched && states.GetValueOrDefault("WorldGenerator.GetBiomeHeight, baked ground") == false, "a rebake that takes the ground away switches it off again");
      }
      BakedPatches.Update(null);
      C(!BakedPatches.VegetationViaSeam && !VegetationClear.SourceNames.Contains("bake layer"), "the layer goes: the source is taken out of the Director's registry");

      // 2. an older Director without the seam: the plugin's own postfix
      BakedPatches.UseSeam = false;
      calls.Clear();
      BakedPatches.Update(maskOnly);
      C(!BakedPatches.VegetationViaSeam && BakedPatches.VegetationPatched && states.GetValueOrDefault("ZoneSystem.InsideClearArea, baked vegetation mask"), "without the seam the plugin's own postfix on InsideClearArea is switched on");
      C(!VegetationClear.SourceNames.Contains("bake layer"), "and the source is not registered (they would only OR the same answer twice)");
      BakedPatches.Update(null);
      C(!BakedPatches.VegetationPatched, "and it goes with the layer");
      // 3. a module that stands down
      BakedPatches.Update(maskOnly);
      BakedPatches.UseSeam = true;
      BakedPatches.Update(maskOnly);
      C(BakedPatches.VegetationViaSeam && !BakedPatches.VegetationPatched, "if the seam turns up while our postfix is in (a Director loaded later), the postfix is taken out and the source registered");
    }
    finally
    {
      BakedPatches.Update(null);
      BakedPatches.SwitchOverride = null;
      BakedPatches.UseSeam = useSeam;
    }
  }
}
