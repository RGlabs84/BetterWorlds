// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4).

using System;
using System.Threading;

namespace BetterWorlds.Bakes;

// The layer of the world this machine is in. A reader on any thread takes Current once and uses that reference: a layer is a snapshot and
// never changes. Set swaps it whole and says what changed. In Better Continents the layer lived in the active settings; here it is a field of its
// own, and the world's life (BakedStorage) is what fills and clears it.
public static class BakedLayerStore
{
  private static BakedLayer? current;

  // The current layer; null in a world without one (and in the main menu).
  public static BakedLayer? Current => Volatile.Read(ref current);

  public static bool HasLayer => Current != null;

  // After a new layer is current: (the old one, the new one, the zones whose look changed). Raised on the thread that called Set, which is
  // the main thread; a handler that works on another thread hands it the snapshot. The zones are null when everything changed (a
  // first layer, a world change, a reset). Each subscriber is called on its own: one that throws is logged and the others still hear of it.
  public static event Action<BakedLayer?, BakedLayer?, ZoneKey[]?>? Changed;

  // Makes `next` the current layer; null clears it (a world ends, a client session starts or ends). `changed`: the zones that differ from the
  // old layer (what LayerEdit.Build returned), or null for all of them. Main thread.
  public static void Set(BakedLayer? next, ZoneKey[]? changed)
  {
    var old = Interlocked.Exchange(ref current, next);
    if (ReferenceEquals(old, next))
      return;
    BakedApi.Each(Changed, handler => handler(old, next, changed), "A handler of the baked layer store threw");
    BakedApi.RaiseLayerChanged();
  }

  // For the offline suite: forget the layer and every subscriber, without raising anything.
  internal static void ResetForTests()
  {
    Interlocked.Exchange(ref current, null);
    Changed = null;
  }
}
