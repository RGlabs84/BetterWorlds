// Derived from Better Continents 10 (LGPL-2.1): the zone-lookup and destroy helpers of ZoneRegen.cs, which Better Continents 10 took from the same code. New for BetterWorlds (BAKE-DESIGN 3.12):
// the sector scheme no longer matters to the callers.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Bakes;

// WHERE THE OBJECTS OF A ZONE ARE (BAKE-DESIGN 3.12, "Finding the objects of a zone").
//
// The game files a ZDO under a sector (ZDOMan.m_objectsBySector, and m_portalObjects for portals), and ZoneSystem.SectorToIndex says which
// sector a zone has. The Director patches SectorToIndex to the sector scheme of the running world (vanilla 512 x 512, BC10's wide 2048 x 2048,
// or the x16 scheme beyond 65.4 km), so the same few lines find a zone's objects in all three. Zones past a scheme's reach all share sector 0,
// which also holds the zone that really has it, so each object is tested by its own position: that is what makes the lookup right, and what
// makes it slow for those zones (one search of the whole shared list; `bw_bake check` names Live records there).
//
// Nothing in here is proportional to the world's area: a lookup reads up to four lists (the zone's and its three upper neighbours'), and Index reads each list the asked zones can have once.
internal static class BakedZoneObjects
{
  /// <summary>The sector a zone is filed under: the game's own ZoneSystem.SectorToIndex, which the Director patches to the world's sector scheme. (A field, for
  /// the offline tests, which stand in the three schemes without patching the game.)</summary>
  internal static Func<Vector2s, ZoneSystem.SectorIndex> SectorOf = zone => ZoneSystem.SectorToIndex(zone);

  /// <summary>The objects of the world whose position is in <paramref name="zone"/>.</summary>
  internal static List<ZDO> In(Vector2s zone)
  {
    var man = Objects();
    return man == null ? new List<ZDO>() : In(man, zone);
  }

  /// <summary>As above, for a given object manager. The lists of the zone and of its three upper neighbours are read (see <see cref="FiledUnder"/>), and an object is
  /// kept when its exact zone (ZoneKey.OfPoint) is the asked one.</summary>
  internal static List<ZDO> In(ZDOMan man, Vector2s zone)
  {
    var result = new List<ZDO>();
    var want = ZoneKey.Of(zone);
    var sectors = man.m_objectsBySector;
    var seen = new HashSet<uint>();
    foreach (var filed in FiledUnder(want))
    {
      var index = SectorOf(filed.ToVector2s());
      if (!seen.Add(index.Sector))
        continue;
      if (sectors != null && index.Sector < sectors.Length)
        Take(sectors[index.Sector], want, result);
      if (man.m_portalObjects.TryGetValue(index, out var portals))
        Take(portals, want, result);
    }
    return result;
  }

  private static void Take(List<ZDO>? list, ZoneKey want, List<ZDO> into)
  {
    if (list == null)
      return;
    for (int i = 0; i < list.Count; i++)
    {
      var zdo = list[i];
      if (zdo != null && zdo.IsValid() && ZoneKey.OfPoint(zdo.GetPosition()) == want)
        into.Add(zdo);
    }
  }

  /// <summary>The zones an object of <paramref name="zone"/> can be filed under. The game files a ZDO under the sector of ZoneSystem.GetZone, which is float arithmetic:
  /// Utils.FloorToInt((x + 32.0) / 64.0) is (int)(f + 64000f) - 64000, and that rounds a point up to about 12 cm (25 cm beyond 98 km) BELOW a zone's upper border (+x, +z)
  /// up into the zone above, never down. ZoneKey.OfPoint, and the layer's records, are exact. So an object of the zone is in the lists of the zone, of the zone to its +x,
  /// of the one to its +z and of the one to its +x+z, and only there.</summary>
  private static IEnumerable<ZoneKey> FiledUnder(ZoneKey zone)
  {
    yield return zone;
    yield return new ZoneKey(zone.X + 1, zone.Z);
    yield return new ZoneKey(zone.X, zone.Z + 1);
    yield return new ZoneKey(zone.X + 1, zone.Z + 1);
  }

  /// <summary>The objects of several zones in one pass: each sector list the zones can have is read once (zones that share a sector, the zones
  /// beyond a scheme's reach among them, cost one read together). Every asked zone has a list in the result, empty when it has no objects.</summary>
  internal static Dictionary<ZoneKey, List<ZDO>> Index(IEnumerable<ZoneKey> zones)
  {
    var result = new Dictionary<ZoneKey, List<ZDO>>();
    var man = Objects();
    var bySector = new Dictionary<uint, HashSet<ZoneKey>>();
    foreach (var zone in zones)
    {
      if (result.ContainsKey(zone))
        continue;
      result[zone] = new List<ZDO>();
      foreach (var filed in FiledUnder(zone))
      {
        uint sector = SectorOf(filed.ToVector2s()).Sector;
        if (!bySector.TryGetValue(sector, out var wanted))
          bySector[sector] = wanted = new HashSet<ZoneKey>();
        wanted.Add(zone);
      }
    }
    if (man == null || bySector.Count == 0)
      return result;
    var sectors = man.m_objectsBySector;
    foreach (var pair in bySector)
    {
      if (sectors != null && pair.Key < sectors.Length)
        Sort(sectors[pair.Key], pair.Value, result);
      if (man.m_portalObjects.TryGetValue(new ZoneSystem.SectorIndex { Sector = pair.Key }, out var portals))
        Sort(portals, pair.Value, result);
    }
    return result;
  }

  private static void Sort(List<ZDO>? list, HashSet<ZoneKey> wanted, Dictionary<ZoneKey, List<ZDO>> into)
  {
    if (list == null)
      return;
    for (int i = 0; i < list.Count; i++)
    {
      var zdo = list[i];
      if (zdo == null || !zdo.IsValid())
        continue;
      var key = ZoneKey.OfPoint(zdo.GetPosition());
      if (wanted.Contains(key))
        into[key].Add(zdo);
    }
  }

  // ---- the game's own calls that need the engine (fields, for the offline tests to stand in for) --------------------------------------

  /// <summary>ZDOMan.SendDestroyed, which ZDOMan.Update runs every frame: the destroy queue goes to every machine, this one included at once
  /// (ZRoutedRpc.InvokeRoutedRPC handles a message for everybody here first), and ZDOMan.HandleDestroyedZDO takes each object off its sector's
  /// list. It is private in the game; a change of that is caught by the startup self-check.</summary>
  internal static Action SendDestroyQueue = () => ZDOMan.instance.SendDestroyed();

  internal static void SendQueued() => SendDestroyQueue();

  /// <summary>The loaded object of a ZDO, and how it is destroyed (ZNetScene.Destroy hands an owned one to ZDOMan).</summary>
  internal static Func<ZDO, ZNetView?> FindView = zdo => ZNetScene.instance == null ? null : ZNetScene.instance.FindInstance(zdo);
  internal static Action<ZNetView> DestroyView = view => ZNetScene.instance.Destroy(view.gameObject);
  internal static Func<ZDOMan?> Objects = () => ZDOMan.instance;

  /// <summary>Destroys a piece as the game does: this machine takes it over first (without a revision bump: it is about to go), and an instance
  /// goes with its object. The destroy queue is NOT sent here (the caller sends it once for a batch).</summary>
  internal static bool Destroy(ZDO zdo)
  {
    zdo.SetOwnerInternal(ZDOMan.GetSessionID());
    var view = FindView(zdo);
    if (view)
      DestroyView(view!);
    else
      Objects()!.DestroyZDO(zdo);
    return true;
  }
}
