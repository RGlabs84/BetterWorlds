// New for BetterWorlds (the Director's public facade for the layer's delivery; design 3.13 D1).

using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Bakes;

// The Director's WorldDataPush (a data-only update to every joined BetterWorlds client), behind one small class so that the commands and the offline suite have one place to stand a
// stand-in on. (The terrain of the zones whose ground or paint changed is built again by BakedGround, which hears the store on every machine, and by the ground paint registry.)
internal static class DirectorFacades
{
  // The offline suite replaces these; in the game they are the Director's.
  internal static Func<IReadOnlyList<WorldDataPeer>> PeersSource = () => WorldDataPush.Peers;
  internal static Func<string, WorldDataPushResult> PushSource = name => WorldDataPush.Push(new[] { name }, BetterBakesModule.ModName, BetterBakesModule.ModName);
  internal static Func<int, (bool Done, IReadOnlyList<string> Waiting)> AckedSource = version => { bool done = WorldDataPush.IsAcked(version, out var waiting); return (done, waiting); };

  // The Director's player list: name, whether the vanilla join is done, and whether the player's game runs this plugin.
  public static IReadOnlyList<(string Name, bool Ready, bool HasBakes)> Peers()
  {
    var list = new List<(string, bool, bool)>();
    try
    {
      foreach (var peer in PeersSource())
        list.Add((peer.Name, peer.Ready, peer.Modules.Any(m => string.Equals(m.Id, BetterBakesModule.ModName, StringComparison.Ordinal))));
    }
    catch (Exception e)
    {
      BakedLog.Warn("Baked placements: the Director's player list could not be read (" + e.GetBaseException().Message + ").");
    }
    return list;
  }

  public static BakedPushResult Push(string blobName)
  {
    try
    {
      var result = PushSource(blobName);
      return new BakedPushResult
      {
        Available = true,
        Version = result.Version,
        Queued = result.Queued,
        SkippedMissingModule = result.SkippedMissingModule,
        NotReady = result.NotReady,
      };
    }
    catch (Exception e)
    {
      return new BakedPushResult { Available = false, Note = "the push failed: " + e.GetBaseException().Message };
    }
  }

  public static bool IsAcked(int version, out IReadOnlyList<string> waiting)
  {
    waiting = Array.Empty<string>();
    try
    {
      var answer = AckedSource(version);
      waiting = answer.Waiting ?? Array.Empty<string>();
      return answer.Done;
    }
    catch (Exception e)
    {
      BakedLog.Warn("Baked placements: the acknowledgement check failed (" + e.GetBaseException().Message + ").");
      return true;
    }
  }
}
