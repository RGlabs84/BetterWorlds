// Derived from Better Continents 10 (LGPL-2.1): Patcher.cs's LayerToggles. Written for BetterWorlds (BAKE-DESIGN 3.5).

using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Bakes;

// THE TWO PATCHES THAT FOLLOW THE LAYER. A world with no layer runs the game's WorldGenerator.GetBiomeHeight and ZoneSystem.InsideClearArea untouched;
// the vegetation mask is patched in when a layer becomes current, the ground when that layer has ground, and each is taken out again when it
// is not wanted (a world is left, the layer is dropped, a rebake takes the last ground away). Switched on the main thread, from the one
// handler of BakedLayerStore.Changed (BakedServerPart.OnLayerChanged), BEFORE the terrain is refreshed for a new ground.
//
// Patching and unpatching a method the terrain builder is running is safe: Harmony swaps the method's entry in one step, a call in flight finishes in the
// body it started in, and the next call takes the new one.
internal static class BakedPatches
{
  private static Harmony? harmony;
  private static MethodBase? clearArea, biomeHeight;
  private static MethodInfo? clearAreaPostfix, biomeHeightPostfix;

  /// <summary>Which of the two are in the game now (for `stats`, and the offline tests): the vegetation mask is in through the Director's shared seam
  /// (VegetationViaSeam) or through the plugin's own postfix (VegetationPatched); the ground is the plugin's own postfix.</summary>
  internal static bool VegetationPatched { get; private set; }
  internal static bool VegetationViaSeam { get; private set; }
  internal static bool GroundPatched { get; private set; }

  /// <summary>Whether the mask is given to the Director's seam when it has one (the offline tests turn it off to try the plugin's own postfix).</summary>
  internal static bool UseSeam = true;

  /// <summary>Finds the two targets. A target that is missing is said, and that feature is off.</summary>
  internal static void Init(Harmony instance)
  {
    harmony = instance;
    clearArea = AccessTools.Method(typeof(ZoneSystem), "InsideClearArea");
    clearAreaPostfix = AccessTools.Method(typeof(BakedVegetation.Patch), "Postfix");
    biomeHeight = AccessTools.Method(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight),
      [typeof(Heightmap.Biome), typeof(float), typeof(float), typeof(Color).MakeByRefType(), typeof(bool), typeof(bool)]);
    biomeHeightPostfix = AccessTools.Method(typeof(BakedGround.Patch), "Postfix");
    if (clearArea == null)
      BakedLog.Warn("baked placements: ZoneSystem.InsideClearArea was not found: the layer's vegetation mask is off.");
    if (biomeHeight == null)
      BakedLog.Warn("baked placements: WorldGenerator.GetBiomeHeight(Biome, float, float, out Color, bool, bool) was not found: the layer's ground is off.");
  }

  /// <summary>Switches both to what the layer wants. Idempotent; a patch that fails is logged and costs that feature only.</summary>
  internal static void Update(BakedLayer? layer)
  {
    if (harmony == null && SwitchOverride == null)
      return;
    bool wantVegetation = layer != null && !BakedInert.IsInert;
    bool wantGround = wantVegetation && BakedGround.HasGround(layer);
    // The mask goes through the Director's one shared postfix when this Director has the seam (and its registry takes the source); else through ours on
    // the same method. Never both.
    bool seam = UseSeam && BakedVegetationSeam.Available();
    bool viaSeam = false;
    if (seam && wantVegetation)
      viaSeam = BakedVegetationSeam.Register();
    if (!viaSeam && VegetationViaSeam)
      BakedVegetationSeam.Unregister();
    VegetationViaSeam = viaSeam;
    VegetationPatched = Switch(VegetationPatched, wantVegetation && !viaSeam, clearArea, clearAreaPostfix, null, "ZoneSystem.InsideClearArea, baked vegetation mask");
    var groundMethod = wantGround && biomeHeightPostfix != null
      ? new HarmonyMethod(biomeHeightPostfix) { priority = Priority.Last, after = [BakedGround.ExpandWorldDataGuid] }
      : null;
    GroundPatched = Switch(GroundPatched, wantGround, biomeHeight, biomeHeightPostfix, groundMethod, "WorldGenerator.GetBiomeHeight, baked ground");
  }

  /// <summary>Stands in for Harmony in the offline tests (which patch nothing of the game in their own process): called with (want, name) instead of patching; the answer
  /// is the state the patch is in afterwards.</summary>
  internal static Func<bool, string, bool>? SwitchOverride;

  private static bool Switch(bool on, bool want, MethodBase? target, MethodInfo? postfix, HarmonyMethod? method, string name)
  {
    if (on == want)
      return on;
    if (SwitchOverride != null)
      return SwitchOverride(want, name);
    if (target == null || postfix == null)
      return on;
    try
    {
      Apply(want, target, postfix, method);
      return want;
    }
    catch (Exception e)
    {
      BakedLog.Error($"baked placements: could not {(want ? "patch in" : "take out")} {name}: {e}");
      return on;
    }
  }

  // Harmony's own calls are in a method of their own: the harness runs on Lib.Harmony, which has no HarmonyX overload of Patch, and a method that names one cannot be
  // compiled there even when the call is never made (the offline tests reach Switch through SwitchOverride and never get here).
  [MethodImpl(MethodImplOptions.NoInlining)]
  private static void Apply(bool want, MethodBase target, MethodInfo postfix, HarmonyMethod? method)
  {
    if (want)
      harmony!.Patch(target, postfix: method ?? new HarmonyMethod(postfix));
    else
      harmony!.Unpatch(target, postfix);
  }

  /// <summary>Takes both out (the module is torn down).</summary>
  internal static void Clear() => Update(null);
}
