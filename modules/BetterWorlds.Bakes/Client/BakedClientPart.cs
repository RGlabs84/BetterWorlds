// New for BetterWorlds (the client half as a part of the plugin: design 5.2; the part seam is Bakes-Core's World/BakedPart.cs).

using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace BetterWorlds.Bakes;

// THE CLIENT HALF'S LIFE. The drawing, the colliders, the zone hold, the lit copies, the seats and the shadow proxies run from one manager that starts
// with the first world of the session (ZNetScene.Awake) and ends with it; this class only checks what the game must have, patches the two
// entry points, and tells the manager when a world ends. A machine with no graphics device (a dedicated server) checks and patches nothing here.
internal sealed class BakedClientPart : IBakedPart
{
  public string Name => "client";

  private static readonly (string Name, Type Type)[] Group =
  [
    ("manager (ZNetScene.Awake)", typeof(BakedClientAttach)),
    ("zone hold (ZNetScene.IsAreaReady)", typeof(BakedZoneHold.IsAreaReadyPatch)),
  ];

  private bool installed;

  /// <summary>The graphics device of this machine. (A field, for the offline tests: Unity's own call is an engine call that cannot run outside the game.)</summary>
  internal static Func<GraphicsDeviceType> DeviceType = () => SystemInfo.graphicsDeviceType;

  /// <summary>No window and no GPU: a dedicated server. Nothing of the client half runs there.</summary>
  internal static bool Headless() => DeviceType() == GraphicsDeviceType.Null;

  public void SelfCheck(Action<string> missing)
  {
    if (Headless())
      return;
    foreach (var member in BakedSelfCheck.Cached().Client)
      missing(member);
  }

  public void Install(Harmony harmony)
  {
    if (installed)
      return;
    installed = true;
    BakeServices.Client = new BakedClientTools();
    if (Headless())
    {
      BakedLog.Info("Baked placements: no graphics device on this machine, so nothing is drawn here (the server half runs).");
      return;
    }
    foreach (var (name, type) in Group)
    {
      try
      {
        harmony.CreateClassProcessor(type).Patch();
      }
      catch (Exception e)
      {
        BakedLog.Error($"Baked placements: could not patch {name}: {e}");
      }
    }
  }

  public void WorldBegun(World world)
  {
  }

  public void WorldLoaded()
  {
  }

  public void WorldEnded() => BakedClient.WorldEnded();

  public void Frame()
  {
  }
}
