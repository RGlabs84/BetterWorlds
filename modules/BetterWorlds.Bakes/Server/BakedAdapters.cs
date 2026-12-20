// Derived from Better Continents 10 (LGPL-2.1): BakeAdapters.cs (BakedReconciler, BakedOrphans). New for BetterWorlds: BakedServerInfo.
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace BetterWorlds.Bakes;

// The commands' seams (Bakes-Core's Commands/BakeServices.cs) over the server half. Thin on purpose: what they decide is BakedReconcile's, and is tested there.

// The Live pieces follow the layer (7.3).
internal sealed class BakedReconciler : IBakeReconcile
{
  public IEnumerator Run(BakedLayer? old, LayerChange change, Action<string> say) => BakedReconcile.Reconcile(old, change.Layer, say);

  // What a run would do, said and not done: the world's pieces and the layer's records, planned. A layer that is dropped (next null) plans every piece away.
  public IEnumerator Preview(BakedLayer? old, BakedLayer? next, Action<string> say)
  {
    ReconcileInput? input = null;
    var gathering = BakedReconcile.Gather(old, next, made => input = made);
    while (gathering.MoveNext())
      yield return gathering.Current;
    if (input == null)
      yield break;
    var plan = BakedReconcile.Plan(input);
    say("The live pieces would follow: " + plan.Summary() + ".");
  }
}

// The containers a layer left standing (orphans).
internal sealed class BakedOrphans : IBakeOrphans
{
  public string? Unavailable => null;

  public IReadOnlyList<BakeOrphan> List() => BakedReconcile.Orphans()
    .Select(o => new BakeOrphan { Id = o.Id, Prefab = o.Prefab, Position = o.Position, Reason = o.Reason, HoldsItems = o.HoldsItems }).ToList();

  public void Destroy(IEnumerable<ZDOID> ids, Action<string> say) => BakedReconcile.DestroyOrphans(ids, say);
}

// What `info` says that only the server half knows: how many Live pieces stand, what is a consumable, and how the ground is held.
internal sealed class BakedServerInfo : IBakeServerInfo
{
  /// <summary>Every object of the world that carries a bake id: one pass over the sector lists and the portals (a command, not a frame). -1 without a world.</summary>
  public int LivePieces()
  {
    var man = BakedReconcile.Objects();
    if (man == null || man.m_objectsBySector == null)
      return -1;
    int count = 0;
    foreach (var list in man.m_objectsBySector)
      if (list != null)
        for (int i = 0; i < list.Count; i++)
        {
          var zdo = list[i];
          if (zdo != null && zdo.IsValid() && zdo.GetInt(BakedKeys.Id, out _))
            count++;
        }
    foreach (var portal in man.GetPortalList())
      if (portal != null && portal.IsValid() && portal.GetInt(BakedKeys.Id, out _))
        count++;
    return count;
  }

  public IEnumerable<string> ConsumableLines(BakedLayer layer)
  {
    foreach (var line in BakedConsumables.InfoLines(layer))
      yield return line;
    var ground = BakedGround.InfoLine();
    if (ground != null)
      yield return ground;
  }
}
