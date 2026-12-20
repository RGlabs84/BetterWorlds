// New for BetterWorlds (design 3.3, last paragraph: a save copied to another machine does not carry worlds/<key>/).

using System;
using System.Linq;
using HarmonyLib;

namespace BetterWorlds.Bakes;

// The storage's small share of the world's life that needs a loaded world: when the world loads on the machine that runs it with no layer, and its save holds pieces a layer once
// seeded (they carry bc_bake_id), say so once. The layer lives in the profile folder, not in the save, so a save copied without worlds/<name>_<uid>/ loses its town; the log and
// 'info' name what to copy. Nothing is changed.
internal sealed class BakedStoragePart : IBakedPart
{
  public string Name => "storage";

  public void SelfCheck(Action<string> missing)
  {
    if (AccessTools.Field(typeof(ZDOMan), "m_objectsByID") == null)
      missing("ZDOMan.m_objectsByID");
  }

  public void Install(Harmony harmony) { }

  public void WorldBegun(World world) { }

  public void WorldLoaded()
  {
    if (!BakedStorage.OwnsWorld || BakedLayerStore.Current != null || BakedStorage.Problem.Length > 0)
      return;
    var man = ZDOMan.instance;
    if (man == null)
      return;
    int count = 0;
    foreach (var zdo in man.m_objectsByID.Values)
      if (zdo.IsValid() && ZDOExtraData.GetInt(zdo.m_uid, BakedKeys.Id, out _))
        count++;
    if (count > 0)
      BakedLog.Warn($"Baked placements: this world's save has {count:N0} baked pieces (doors, stations) but no placements.bcp here, so their town will not be drawn or protected. " +
                    $"Copy the world's profile folder with the save: {BakedStorage.WorldFolder}.");
  }

  public void WorldEnded() { }

  public void Frame() { }
}
