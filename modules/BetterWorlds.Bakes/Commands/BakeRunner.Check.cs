// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds (the sector-map reach is the world's, not a fixed 16.35 km).

using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterWorlds.Bakes;

// `check`: the layer's data against itself (duplicates, two sources putting one piece in one place, Live records past the world's sector map), and against the
// world (a real piece standing where a record is: a piece built into a baked spot, or one that was left by a bake).
internal static class BakeCheck
{
  // One finding: what is wrong, and where.
  internal sealed class Finding
  {
    public string Kind = "";
    public string Where = "";
  }

  internal static List<string> Lines(IBakeWorldView? world, BakedLayer layer, IReadOnlyList<ZoneKey> zones, string what, ZoneRange reach, string name = "bw_bake")
  {
    var found = Run(world, layer, zones, reach, out long records);
    var lines = new List<string> { $"{name} check: {BakeText.Num(records)} records in {what} ({BakeText.Num(zones.Count)} zones)." };
    if (found.Count == 0)
    {
      lines.Add("No problem found.");
      return lines;
    }
    foreach (var group in found.GroupBy(f => f.Kind))
      lines.Add($"{group.Key}: {BakeText.Num(group.Count())}" + (group.Count() > 0 ? " (e.g. " + string.Join("; ", group.Take(3).Select(f => f.Where)) + ")" : ""));
    return lines;
  }

  private const double OverlapCell = 0.25;
  // How far from a record's point a piece's pivot may be and still be "standing on" it, in metres.
  private const double PlaceMetres = 0.05;

  // The same turn about y, within 0.2 degree (or the given), either side of 360.
  private static bool SameYaw(double a, double b, double within = 0.2)
  {
    double d = Math.Abs(a - b) % 360.0;
    return Math.Min(d, 360.0 - d) <= within;
  }

  internal static List<Finding> Run(IBakeWorldView? world, BakedLayer layer, IReadOnlyList<ZoneKey> zones, ZoneRange reach, out long records)
  {
    var found = new List<Finding>();
    records = 0;
    foreach (var zone in zones)
    {
      if (!layer.TryGetZoneRow(zone, out var row) || row.Placements == 0)
        continue;
      var data = layer.Decode(row);
      records += data.Count;
      var cells = new Dictionary<(string Name, long X, long Z), List<int>>();
      var items = new List<(string Name, double X, double Y, double Z, double Yaw, int Source, BakedRole Role)>(data.Count);
      for (int k = 0; k < data.Count; k++)
      {
        var record = data.Record(k);
        var entry = layer.Palette[record.Palette];
        items.Add((entry.Name, record.WorldX, record.WorldY, record.WorldZ, BakedFormat.YawDegrees(record.Yaw), record.SourceNumber, entry.Role));
        var key = (entry.Name, (long)Math.Floor(record.WorldX / 0.5), (long)Math.Floor(record.WorldZ / 0.5));
        if (!cells.TryGetValue(key, out var list))
          cells[key] = list = new List<int>();
        list.Add(k);
      }
      bool outsideReach = !zone.InRange(reach);
      for (int k = 0; k < items.Count; k++)
      {
        var a = items[k];
        string at = $"{a.Name} at {a.X:0.##}, {a.Y:0.##}, {a.Z:0.##}";
        if (a.Role == BakedRole.Live && outsideReach)
          found.Add(new Finding { Kind = $"Live records outside the sector map's reach (zones {reach.Min} to {reach.Max}): they are seeded and filed in sector 0, which works but is searched slowly", Where = at });
        for (long dx = -1; dx <= 1; dx++)
          for (long dz = -1; dz <= 1; dz++)
          {
            if (!cells.TryGetValue((a.Name, (long)Math.Floor(a.X / 0.5) + dx, (long)Math.Floor(a.Z / 0.5) + dz), out var near))
              continue;
            foreach (int j in near)
            {
              if (j <= k)
                continue;
              var b = items[j];
              double dxm = a.X - b.X, dym = a.Y - b.Y, dzm = a.Z - b.Z;
              double dist = Math.Sqrt(dxm * dxm + dym * dym + dzm * dzm);
              double dyaw = Math.Abs(a.Yaw - b.Yaw);
              dyaw = Math.Min(dyaw, 360.0 - dyaw);
              if (dist <= 0.01 && dyaw <= 1.0)
                found.Add(new Finding { Kind = "Duplicates (the same kind within a centimetre and a degree)", Where = at });
              else if (a.Source != b.Source && dist <= 0.5 && dyaw <= 5.0)
                found.Add(new Finding { Kind = "Records of two sources in one place (within half a metre and 5 degrees)", Where = $"{at} (sources {a.Source} and {b.Source})" });
            }
          }
      }
      // Real pieces standing where a record is, or straight under one.
      if (world != null && world.Ready)
      {
        var objects = new List<WorldObject>();
        world.Gather(new[] { zone }, objects);
        // Filed by prefab and a 25 cm cell, so that a zone with 30,000 pieces is not looked through for each record.
        var filed = new Dictionary<(int Prefab, long X, long Z), List<int>>();
        for (int j = 0; j < objects.Count; j++)
        {
          var key = (objects[j].Prefab, (long)Math.Floor(objects[j].X / OverlapCell), (long)Math.Floor(objects[j].Z / OverlapCell));
          if (!filed.TryGetValue(key, out var list))
            filed[key] = list = new List<int>();
          list.Add(j);
        }
        for (int k = 0; k < items.Count; k++)
        {
          var a = items[k];
          if (a.Role == BakedRole.Live)
            continue;
          int hash = world.PrefabOf(a.Name);
          if (hash == 0)
            continue;
          bool onIt = false, below = false, close = false;
          double belowBy = 0;
          long cx = (long)Math.Floor(a.X / OverlapCell), cz = (long)Math.Floor(a.Z / OverlapCell);
          for (long dx = -1; dx <= 1 && !onIt; dx++)
            for (long dz = -1; dz <= 1 && !onIt; dz++)
            {
              if (!filed.TryGetValue((hash, cx + dx, cz + dz), out var near))
                continue;
              foreach (int j in near)
              {
                var o = objects[j];
                if (Math.Abs(o.X - a.X) <= PlaceMetres && Math.Abs(o.Y - a.Y) <= PlaceMetres && Math.Abs(o.Z - a.Z) <= PlaceMetres)
                {
                  onIt = true;
                  break;
                }
                // Close by and turned about the same way: a piece that moved a little.
                double dxm = o.X - a.X, dym = o.Y - a.Y, dzm = o.Z - a.Z;
                if (!close && dxm * dxm + dym * dym + dzm * dzm <= 0.25 * 0.25 && SameYaw(o.RotY, a.Yaw, 5.0))
                  close = true;
                // Straight under the record, turned the same way: what a piece that dropped (StaticPhysics) looks like.
                if (!below && Math.Abs(o.X - a.X) <= PlaceMetres && Math.Abs(o.Z - a.Z) <= PlaceMetres && o.Y < a.Y - 0.05 && SameYaw(o.RotY, a.Yaw))
                {
                  below = true;
                  belowBy = a.Y - o.Y;
                }
              }
            }
          string at = $"{a.Name} at {a.X:0.##}, {a.Y:0.##}, {a.Z:0.##}";
          if (onIt)
            found.Add(new Finding { Kind = "Records with a real piece of the same kind standing there (a piece built into a baked spot, or one left by a bake)", Where = at });
          else if (below)
            found.Add(new Finding { Kind = "Records with a real piece of the same kind straight under them (a piece that dropped, or one built under a baked piece)", Where = $"{at}, a real one {belowBy:0.##} m lower" });
          else if (close)
            found.Add(new Finding { Kind = "Records with a real piece of the same kind close by (within 25 cm: a piece that was moved a little)", Where = at });
        }
      }
    }
    return found;
  }
}
