// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Bakes;

// The keys of the ZDO values that make a piece a baked layer's (spec 6.4): its source and id, the revision that made or kept it, and
// whether it is protected; and the key of a piece that was a layer's and is not any more (an orphan). Names for the logs and tools, and the
// game's stable hashes of them for ZDO.Set and ZDO.Get.
//
// THE NAMES DO NOT CHANGE: they are in every save a Better Continents 10 world has made (every Live piece of every VALtima world), and
// reconciliation finds a seeded piece by them. A rename would make every door be seeded a second time.
internal static class BakedKeys
{
  public const string SrcName = BakedFormat.KeySource;
  public const string IdName = BakedFormat.KeyId;
  public const string RevName = BakedFormat.KeyRevision;
  public const string ProtectName = BakedFormat.KeyProtect;
  // A string "<source>/<id>": the piece a layer once held and no longer does, which stays where it is (a container that holds items).
  public const string OrphanName = "bc_bake_orphan";
  public const string SeedName = BakedFormat.KeySeed;
  public const string MatVarName = BakedFormat.KeyMatVar;

  // bc_bake_src (int): the in-game bake that owns the piece, 0 for the compiler's file.
  public static readonly int Src = SrcName.GetStableHashCode();
  // bc_bake_id (int): the record's lasting id (the u32 cast unchecked).
  public static readonly int Id = IdName.GetStableHashCode();
  // bc_bake_rev (int): the revision of the layer that seeded or last kept the piece.
  public static readonly int Rev = RevName.GetStableHashCode();
  // bc_protect (bool, stored as an int 1 or 0): no damage, no removal.
  public static readonly int Protect = ProtectName.GetStableHashCode();
  public static readonly int Orphan = OrphanName.GetStableHashCode();
  // RandMatSeed (int, 0 to 12344): RandomMaterialValues' seed.
  public static readonly int Seed = SeedName.GetStableHashCode();

  // Valheim saves its portals in a file of their own, which a save rewrites only when a portal was made, removed or relinked
  // (ZDOMan.SetDirtyPortals); a value set on a portal that exists marks only its sector, which holds no portal, so the change is lost at the
  // next save and the portal loads without it (a town portal adopted by a bake would load without its keys and be seeded a second time).
  // Every place that changes a key on an object that exists already calls this after it. Nothing for any other object.
  public static void Changed(ZDO zdo)
  {
    var game = Game.instance;
    if (game != null && ZDOMan.instance != null && game.PortalPrefabHash.Contains(zdo.GetPrefab()))
      ZDOMan.instance.SetDirtyPortals();
  }

  // The key of MaterialVariation slot i ("MatVar" + i).
  public static int MatVar(int slot) => (MatVarName + slot).GetStableHashCode();
  public static string MatVarKey(int slot) => MatVarName + slot;

  // What an orphan's key holds, and back.
  public static string OrphanValue(int source, uint id) => source + "/" + id;

  public static bool TryParseOrphan(string? value, out int source, out uint id)
  {
    source = 0;
    id = 0;
    if (string.IsNullOrEmpty(value))
      return false;
    int slash = value!.IndexOf('/');
    return slash > 0 && int.TryParse(value.Substring(0, slash), out source) && uint.TryParse(value.Substring(slash + 1), out id);
  }

  // The four keys a seeded piece carries (its bake keys), in the order they are written.
  public static IEnumerable<int> BakeKeys => new[] { Src, Id, Rev, Protect };

  // Whether a ZDO is a baked layer's: it has a lasting id, or it is an orphan (a container the layer left standing). The rule the zone
  // regeneration uses to keep a baked piece through a design-mode regeneration and to protect its zone (design 3.9 rule 1). An int key, so
  // ZoneRegenerator.ProtectStringKey (string keys) cannot say it.
  public static bool IsBaked(ZDO zdo)
  {
    if (zdo == null)
      return false;
    return zdo.GetInt(Id, out _) || zdo.GetString(Orphan, "").Length > 0;
  }
}

// What the rest of the mod calls to raise the public events of BakedPlacements, and the one place that logs through the plugin's logger.
internal static class BakedApi
{
  // After every key of a seeded piece is written, while the seeding instance still exists (spec 0.1 item 4). `instance` is null where none
  // exists.
  internal static void RaiseLiveSeeded(ZDO zdo, GameObject? instance, int source, uint id) => BakedPlacements.RaiseLiveSeeded(zdo, instance, source, id);

  internal static void RaiseLayerChanged() => BakedPlacements.RaiseLayerChanged();

  // After a load (phase 1) and after a bake, an unbake or an undo (phase 3).
  internal static void RaiseBaked(OperationInfo operation) => BakedPlacements.RaiseBaked(BakeInfo.Of(operation));
  internal static void RaiseUnbaked(OperationInfo operation) => BakedPlacements.RaiseUnbaked(BakeInfo.Of(operation));

  // Calls the handlers of an event one by one: a handler of another mod that throws must stop neither the work of this one nor the handlers
  // after it. A failure is logged, with `what` before it.
  internal static void Each<T>(T? handlers, Action<T> call, string what = "A handler of the baked placements API threw") where T : Delegate
  {
    if (handlers == null)
      return;
    foreach (var handler in handlers.GetInvocationList())
    {
      try
      {
        call((T)handler);
      }
      catch (Exception e)
      {
        BakedLog.Error(what + ": " + e);
      }
    }
  }
}
