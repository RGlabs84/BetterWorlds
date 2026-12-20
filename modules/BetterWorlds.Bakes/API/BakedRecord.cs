// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4).

using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Bakes;

// One record of a zone, for other mods (spec 11.3).
public sealed class BakedRecord
{
  // The first candidate prefab the game has; the entry's first when it has none.
  public string Prefab { get; }
  public BakedRole Role { get; }
  // The record's point, and where the prefab's own origin goes (the point less the candidate's anchor, turned and scaled).
  public Vector3 Point { get; }
  public Vector3 Position { get; }
  public Quaternion Rotation { get; }
  public Vector3 Scale { get; }
  // The lasting id of a Live record; HasId says whether there is one.
  public bool HasId { get; }
  public uint Id { get; }
  // The in-game bake that owns the record; 0 is the compiler's file.
  public int Source { get; }
  // The ZDO values every piece of the record's kind has: the entry's tags (bool, int, float or string).
  public IReadOnlyDictionary<string, object> Tags { get; }

  internal BakedRecord(string prefab, BakedRole role, Vector3 point, Vector3 position, Quaternion rotation, Vector3 scale, bool hasId, uint id, int source,
    IReadOnlyDictionary<string, object> tags)
  {
    Prefab = prefab;
    Role = role;
    Point = point;
    Position = position;
    Rotation = rotation;
    Scale = scale;
    HasId = hasId;
    Id = id;
    Source = source;
    Tags = tags;
  }
}
