// New for BetterWorlds (BAKE-DESIGN 3.12 and 5.3 c): the objects of a zone, found through the game's sector function, in every sector scheme.
//
// The Director patches ZoneSystem.SectorToIndex to the world's scheme; BakedZoneObjects asks it (the SectorOf seam stands the Director's own SectorScheme in, so
// the three schemes run here without patching the game) and then tests each object of the sector's list by its own position. A ZDOMan is made without the game
// around it, with the scheme's real array length, and filled the way the game fills it: each object under the sector of its zone.
using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Bakes;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private static (string Name, SectorScheme Scheme)[] RtSchemes() =>
  [
    ("vanilla", SectorScheme.Vanilla),
    ("wide", SectorScheme.Wide),
    ("x16 (a 100 km world)", SectorScheme.ForReach(102_000f)),
  ];

  private static ZoneSystem.SectorIndex RtSector(SectorScheme scheme, Vector2s zone) => new() { Sector = scheme.SectorToIndex(zone.x, zone.y) };

  // The game's own float arithmetic for the sector of a point (ZoneSystem.GetSectorIndex: Utils.FloorToInt((p + 32f) / 64f), FloorToInt(f) = (int)(f + 64000f) - 64000).
  // It puts a point up to about 12 cm (25 cm past 98 km) BELOW a zone's upper border into the zone above; ZoneKey.OfPoint is exact. Finding A.
  private static int RtFloorToInt(float f) => (int)(f + 64000f) - 64000;
  private static Vector2s RtFiledZone(Vector3 p) => new(RtFloorToInt((p.x + 32f) / 64f), RtFloorToInt((p.z + 32f) / 64f));

  // Files an object the way the game does: the sector of the float zone, or the portal list of that sector.
  private static void RtFile(ZDOMan man, SectorScheme scheme, ZDO zdo, bool portal = false)
  {
    var sector = RtSector(scheme, RtFiledZone(zdo.GetPosition()));
    if (portal)
    {
      var portals = RtKit.Get<Dictionary<ZoneSystem.SectorIndex, List<ZDO>>>(man, "m_portalObjects");
      if (!portals.TryGetValue(sector, out var list))
        portals[sector] = list = [];
      list.Add(zdo);
      return;
    }
    var sectors = RtKit.Get<List<ZDO>[]>(man, "m_objectsBySector");
    (sectors[sector.Sector] ??= []).Add(zdo);
  }

  public static void RtZoneObjectsSchemesTest()
  {
    Section("zone objects: found by the sector function in the vanilla, wide and x16 schemes, own sector or shared");
    var before = BakedZoneObjects.SectorOf;
    var objectsBefore = BakedZoneObjects.Objects;
    try
    {
      foreach (var (name, scheme) in RtSchemes())
      {
        BakedZoneObjects.SectorOf = zone => RtSector(scheme, zone);
        var man = RtKit.Man(scheme.Width);
        BakedZoneObjects.Objects = () => man;
        C(RtKit.Get<List<ZDO>[]>(man, "m_objectsBySector").Length == scheme.ArrayLength, $"{name}: the sector array has the scheme's length ({scheme.ArrayLength:N0})");
        // zones that are in the scheme's reach, at its edges, and well beyond it; the vanilla map's reach is 256, the wide map's 1,024
        var zones = new List<Vector2s>
        {
          new(0, 0), new(10, -20), new(-256, -256), new(255, 255), new(256, 0), new(300, 300), new(-300, 40),
          new(1000, 1000), new(-1024, 1023), new(1023, -1024), new(1024, 1024), new(1500, -1500), new(1594, 1594), new(-1594, -1594), new(2000, 2000),
        };
        var objects = new Dictionary<Vector2s, List<ZDO>>();
        int filedUp = 0;
        foreach (var zone in zones)
        {
          // four objects in the zone, one near three of its corners and one at its centre; zone (z) is centred on 64 z
          var list = new List<ZDO>();
          // (31.9 m from the centre, 0.1 m inside the border: that is inside the band below an upper border in which the game's float arithmetic files a point one zone up
          // (RtFiledZone), so the objects at (+31.9, +31.9) are filed under another zone than their own and In must still find them)
          foreach (var (dx, dz) in new[] { (0f, 0f), (31.9f, -31.9f), (-31.9f, 31.9f), (31.9f, 31.9f) })
          {
            var zdo = RtKit.Zdo(zone.x * 64f + dx, zone.y * 64f + dz, 101);
            RtFile(man, scheme, zdo);
            list.Add(zdo);
            if (RtFiledZone(zdo.GetPosition()) != zone)
              filedUp++;
          }
          objects[zone] = list;
        }
        C(filedUp > 0, $"{name}: the test pieces include some that the game's float arithmetic files under the zone above their own ({filedUp} of {zones.Count * 4})");
        int wrong = 0, missing = 0, extra = 0;
        foreach (var zone in zones)
        {
          var found = BakedZoneObjects.In(man, zone);
          foreach (var zdo in objects[zone])
            if (!found.Contains(zdo))
              missing++;
          foreach (var zdo in found)
            if (!objects[zone].Contains(zdo))
              extra++;
          if (found.Count != 4)
            wrong++;
        }
        C(missing == 0 && extra == 0 && wrong == 0, $"{name}: each of {zones.Count} zones gives its own four objects and nobody else's ({missing} missing, {extra} from other zones, {wrong} wrong counts)");

        // A zone with no object at all is empty, wherever it is.
        C(BakedZoneObjects.In(man, new Vector2s(77, 78)).Count == 0 && BakedZoneObjects.In(man, new Vector2s(1800, -1700)).Count == 0, $"{name}: a zone with no objects gives none, in its own sector or the shared one");

        // The zones past the scheme's reach share a sector with each other (and zone 0 of the array): the lookup still separates them by position.
        var shared = zones.Where(z => !scheme.HasOwnSector(z.x, z.y)).ToList();
        C(name == "x16 (a 100 km world)" ? shared.Count >= 1 : shared.Count >= 3, $"{name}: {shared.Count} of the test zones have no sector of their own");
        if (shared.Count >= 2)
        {
          var sector0 = RtKit.Get<List<ZDO>[]>(man, "m_objectsBySector")[0];
          C(sector0 != null && sector0.Count >= 3 * shared.Count, $"{name}: and their objects all sit in the one shared list ({sector0?.Count} objects)");
          bool separated = shared.All(z => BakedZoneObjects.In(man, z).Count == 4);
          C(separated, $"{name}: and each of those zones still gets exactly its own objects");
        }

        // The portals the game keeps apart from the sector lists.
        var portalZone = new Vector2s(5, 5);
        var portal = RtKit.Zdo(5 * 64f + 1f, 5 * 64f - 1f, 202);
        RtFile(man, scheme, portal, portal: true);
        var withPortal = BakedZoneObjects.In(man, portalZone);
        C(withPortal.Contains(portal), $"{name}: a portal of the zone is found in the portal list of its sector");

        // An object the game has taken out (an invalid ZDO) is not given.
        var dead = RtKit.Zdo(5 * 64f, 5 * 64f, 303);
        RtKit.Set(dead, "m_prefab", -1);
        RtFile(man, scheme, dead);
        C(!BakedZoneObjects.In(man, portalZone).Contains(dead), $"{name}: an object that is not valid any more is not given");

        // Index: the same answer for many zones in one pass, and one list read for the zones that share a sector.
        var index = BakedZoneObjects.Index(zones.Select(ZoneKey.Of));
        bool same = zones.All(z => index.TryGetValue(ZoneKey.Of(z), out var list) && list.Count == BakedZoneObjects.In(man, z).Count);
        C(same, $"{name}: Index gives every asked zone the answer In gives it ({index.Count} zones in one pass)");
      }
    }
    finally
    {
      BakedZoneObjects.SectorOf = before;
      BakedZoneObjects.Objects = objectsBefore;
    }
  }
}
