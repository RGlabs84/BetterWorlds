// Written for BetterWorlds (ROADS-DESIGN 3.4, the shared vegetation-clear seam; asked for by the Roads owner in REQUESTS.md).

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Bakes;

// THE LAYER'S VEGETATION MASK, AS A SOURCE OF THE DIRECTOR'S SEAM. The Director has ONE postfix on ZoneSystem.InsideClearArea and asks every registered source
// (roads, lake beds, clear masks, the clear brush, this layer) whether a candidate point of PlaceVegetation is to stay bare: one patch, one list for `bw_roads
// check` and the proof-of-life log. This is the layer's source: it answers with BakedVegetation's rule (zone flag 16, or a set 4 m cell of the zone's effective
// mask) and works a zone's mask out in PrepareZone, on the main thread before the zone's vegetation is placed (K5).
//
// A Director that has no such seam (an older one next to this plugin) is not an error: BakedPatches then keeps the plugin's own postfix on the same method, as
// Better Continents 10 did. The two are never both on: they would only OR the same answer twice.
internal sealed class BakedVegetationSource : VegetationClearSource
{
  public override string Name => "bake layer";

  public override bool MayCoverZone(int zx, int zz) => BakedVegetation.MayCover(zx, zz);

  public override void PrepareZone(int zx, int zz) => BakedVegetation.Prepare(zx, zz);

  public override bool Covers(float wx, float wz) => BakedVegetation.Covers(wx, wz);
}

// The only code that names the Director's seam, so that a Director without it never loads these types (a class is loaded when the first method that mentions it
// runs: the checks below look the seam up by name first, and these methods are only entered when it is there).
internal static class BakedVegetationSeam
{
  private static BakedVegetationSource? source;

  /// <summary>Whether this Director has the shared vegetation-clear seam.</summary>
  internal static bool Available()
  {
    try
    {
      var type = Type.GetType("BetterWorlds.Director.Core.VegetationClear, BetterWorlds.Director");
      var contract = Type.GetType("BetterWorlds.Director.Core.IVegetationClearSource, BetterWorlds.Director");
      return type != null && contract != null && type.GetMethod("Register", new[] { contract }) != null && type.GetMethod("Unregister", new[] { contract }) != null;
    }
    catch (Exception)
    {
      return false;
    }
  }

  /// <summary>Whether the layer's source is registered now.</summary>
  internal static bool Registered => source != null;

  /// <summary>Registers the layer's source (idempotent). False if the Director's registry threw.</summary>
  [MethodImpl(MethodImplOptions.NoInlining)]
  internal static bool Register()
  {
    if (source != null)
      return true;
    try
    {
      var made = new BakedVegetationSource();
      VegetationClear.Register(made);
      source = made;
      return true;
    }
    catch (Exception e)
    {
      BakedLog.Warn("Baked placements: the layer's vegetation mask could not be registered with the Director (" + e.GetBaseException().Message + ").");
      return false;
    }
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  internal static void Unregister()
  {
    var made = source;
    if (made == null)
      return;
    source = null;
    try
    {
      VegetationClear.Unregister(made);
    }
    catch (Exception e)
    {
      BakedLog.Warn("Baked placements: the layer's vegetation mask could not be taken out of the Director's registry (" + e.GetBaseException().Message + ").");
    }
  }

  /// <summary>Says that what the layer keeps clear changed in these zones (null: everywhere); the road sweep and the Studio listen.</summary>
  [MethodImpl(MethodImplOptions.NoInlining)]
  internal static void Changed(ZoneKey[]? zones)
  {
    var made = source;
    if (made == null)
      return;
    try
    {
      List<Vector2s>? list = null;
      if (zones != null)
      {
        list = new List<Vector2s>(zones.Length);
        foreach (var zone in zones)
          list.Add(zone.ToVector2s());
      }
      VegetationClear.Changed(made, list);
    }
    catch (Exception e)
    {
      BakedLatch.Report("vegetation mask changed", e);
    }
  }
}
