// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4).

using System;

namespace BetterWorlds.Bakes;

// One operation of the layer's registry, for other mods.
public sealed class BakeInfo
{
  public int Number { get; }
  public OperationKind Kind { get; }
  public OperationState State { get; }
  public DateTime Time { get; }
  public string Who { get; }
  public float X1 { get; }
  public float Z1 { get; }
  public float X2 { get; }
  public float Z2 { get; }
  public float Radius { get; }
  public int Added { get; }
  public int Removed { get; }
  public int Adopted { get; }
  public string Version { get; }

  private BakeInfo(OperationInfo op)
  {
    Number = op.Number;
    Kind = op.Kind;
    State = op.State;
    Time = DateTimeOffset.FromUnixTimeSeconds(op.Time).UtcDateTime;
    Who = op.Who;
    X1 = op.X1;
    Z1 = op.Z1;
    X2 = op.X2;
    Z2 = op.Z2;
    Radius = op.Radius;
    Added = (int)Math.Min(op.Added, int.MaxValue);
    Removed = (int)Math.Min(op.Removed, int.MaxValue);
    Adopted = (int)Math.Min(op.Adopted, int.MaxValue);
    Version = op.Version;
  }

  internal static BakeInfo Of(OperationInfo op) => new(op);
}
