// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds: the operations a layer file needs (load, undo, drop).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BetterWorlds.Bakes;

// The operations of the baked layer that a compiler's file needs: load (a rebake in a live world), undo, drop. The in-game bake (area, box, unbake) is a later
// release.
//
// Everything the runner does to the game, to the layer and to the clients goes through small interfaces, so that a whole operation runs offline against stand-ins
// (the Bakes harness): the game's own versions are LayerPort (BakeRunner.Layer.cs), BakedTransport (BakeServices.cs), the reconciliation of Live pieces
// (the server half of the plugin) and BakedStore (the world's files, BakedStorage).

// What changed in the layer: the layer now current and the zones whose look changed.
internal sealed class LayerChange
{
  public BakedLayer? Layer { get; init; }
  public ZoneKey[]? Changed { get; init; }
  public uint Revision { get; init; }
  public long Bytes { get; init; }
}

// The layer, as the runner needs it (BakedLayerStore and LayerEdit behind it).
internal interface IBakeLayerPort
{
  // The layer this machine holds now (the reconciliation of Live pieces compares it with the one an edit makes).
  BakedLayer? Current { get; }
  bool HasLayer { get; }
  uint Revision { get; }
  long Bytes { get; }
  // The number the registry gives the next operation (1 without a layer).
  int NextOperation { get; }
  IReadOnlyList<OperationInfo> Operations { get; }
  bool TryGetOperation(int number, out OperationInfo operation);
  // How many records the compiler's file (0) or an in-game bake owns, and how many there are in all.
  long RecordsOfSource(int source);
  long Records { get; }
  // The layer an edit would make, without making it current: the dry runs plan against it, and the disk is written from it before the world changes.
  // Each throws BakedFormatException when the layer cannot hold the result (nothing has changed).
  // A compiler's new file: its records without a source and its sections replace the layer's; every in-game record stays; the operation is entered.
  BuiltLayer BuildLoad(BakedLayer file, OperationInfo operation);
  // The records of the compiler (source 0) or of an in-game bake leave the layer; the operation is entered.
  BuiltLayer BuildDrop(int source, bool compiler, OperationInfo operation);
  // A kept layer put back whole (its records, sections, palette and registry) as the next revision: what 'undo' does.
  BuiltLayer BuildRestore(BakedLayer kept, OperationInfo operation);
  // Makes a built layer current (BakedLayerStore.Set) and says what changed.
  LayerChange Commit(BuiltLayer built);
  // The layer is taken away from the world.
  LayerChange Clear();
}

// A layer an edit made and has not installed.
internal sealed class BuiltLayer
{
  public BakedLayer Layer { get; init; } = null!;
  public ZoneKey[] Changed { get; init; } = Array.Empty<ZoneKey>();
  // Load: the records of the file that an in-game bake owns, which are left out.
  public int LeftOut { get; init; }
}

// What the clients are told, and who they are.
internal sealed class BakePush
{
  // "layer revision 13 sent to 3 players; 3 of 3 ready in 2.4 s", with what did not go as hoped.
  public string Summary { get; init; } = "";
  public double Seconds { get; init; }
}

internal interface IBakeTransport
{
  // Why this build cannot send a changed layer to the players (and so cannot change the world), or null. A dry run works without it.
  string? Unavailable { get; }
  // Remote clients that take part in the world, and those of them that lack the plugin (they are not sent the layer).
  int Players { get; }
  IReadOnlyList<string> PlayersWithoutPlugin { get; }
  // Sends the new layer and waits until every client has it, has left, or has been silent 30 s after its last packet.
  IEnumerator Push(LayerChange change, Action<BakePush> done);
}

// What brings the world's Live pieces to the layer after a change (the server half).
internal interface IBakeReconcile
{
  IEnumerator Run(BakedLayer? old, LayerChange change, Action<string> say);
  // What a run would do for `next`, said and not done (the dry run of a load).
  IEnumerator Preview(BakedLayer? old, BakedLayer? next, Action<string> say);
}

// The world's files: the kept layers and the layer file (BakedStorage behind it).
internal interface IBakeStore
{
  // The world's name for the lines that say where files are; "" when unknown.
  string Folder { get; }
  // Makes a layer the applied one on disk (a kept copy, placements.bcp, bake_state.json). False, and why, when it cannot be done (nothing has changed then).
  bool Install(BakedLayer layer, string who, string reason, out string error);
  // The layer is taken away from the world's files (drop world): where it was moved to.
  bool Remove(BakedLayer layer, string who, out string movedTo, out string error);
  // The kept layer that was applied before `current`, read; null with nothing to say when there is none.
  BakedLayer? ReadPrevious(BakedLayer current, out string fileName);
  // Why the folder cannot be written ("" when it can): asked before anything is changed.
  string WriteProblem();
  // The revisions that have a kept layer.
  ISet<uint> KeptRevisions();
}

// Who runs a command: for the registry, and the message at the top left of an admin's screen when an operation ends.
internal sealed class BakeWho
{
  public string Name { get; init; } = "server console";
  public Action<string>? Notify { get; init; }
}

// Everything one run needs.
internal sealed class BakeContext
{
  public Func<bool> WorldReady { get; init; } = () => true;
  public IBakeLayerPort Layer { get; init; } = null!;
  public IBakeTransport Transport { get; init; } = null!;
  public IBakeReconcile? Reconcile { get; init; }
  public IBakeStore Store { get; init; } = null!;
  public Action<string> Say { get; init; } = _ => { };
  // The log (the console's lines reach it as well, but not the detail an operation adds for whoever reads the log).
  public Action<string> Log { get; init; } = _ => { };
  // Seconds, always going forward.
  public Func<double> Clock { get; init; } = () => Time.realtimeSinceStartup;
  public BakeWho Who { get; init; } = new();
  public Func<long> UnixTime { get; init; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
  // The name the command was typed with (bw_bake, or the alias bc_bake): every line begins with it.
  public string Name { get; init; } = "bw_bake";
  // Whether a world file exists to be loaded from (the default file): used by the tests.
  public Func<string, byte[]?> ReadFile { get; init; } = path => BakedFiles.ReadCapped(path, out _);
}

internal static partial class BakeRunner
{
  // The operation that is under way on this machine (one at a time per world), or null.
  internal static string? Running { get; private set; }

  // Starts an operation; false, and the line to say, when one is under way already. A dry run changes nothing and may always go.
  internal static bool Enter(string what, bool confirm, string name, out string refusal)
  {
    refusal = "";
    if (!confirm)
      return true;
    if (Running != null)
    {
      refusal = $"{name}: {Running} is still running. One operation runs at a time: wait for its last line.";
      return false;
    }
    Running = what;
    return true;
  }

  internal static void Leave(bool entered)
  {
    if (entered)
      Running = null;
  }

  // Forgets an operation that was under way (a world that is loaded again, the tests).
  internal static void Reset() => Running = null;

  // Runs an operation to its end, flattening the routines it yields (so that what they throw is seen here), and saying what went wrong when something throws
  // (the game's coroutine would only log it, and the admin would wait for lines that never come).
  internal static IEnumerator Guard(IEnumerator inner, Action<string> say, string what, string name = "bw_bake")
  {
    var stack = new Stack<IEnumerator>();
    stack.Push(inner);
    while (stack.Count > 0)
    {
      object? current = null;
      bool more;
      var top = stack.Peek();
      try
      {
        more = top.MoveNext();
        if (more)
          current = top.Current;
      }
      catch (BakeStopException e)
      {
        say($"{name}: {what} stopped: {e.Message}");
        Running = null;
        yield break;
      }
      catch (Exception e)
      {
        BakedLog.Error($"{name}: {what} threw: {e}");
        say($"{name}: {what} stopped on an error: {e.Message}. The log has it. Nothing is left half done on disk; run 'info' to see the layer the world has.");
        Running = null;
        yield break;
      }
      if (!more)
      {
        stack.Pop();
        continue;
      }
      if (current is IEnumerator nested)
      {
        stack.Push(nested);
        continue;
      }
      yield return current;
    }
  }

  // Waits for the clients to have the change and says how it went.
  internal static IEnumerator PushAndSay(BakeContext ctx, LayerChange change)
  {
    BakePush? push = null;
    yield return ctx.Transport.Push(change, p => push = p);
    if (push != null && push.Summary.Length > 0)
      ctx.Say($"{ctx.Name}: " + push.Summary + ".");
  }

  // The reconciliation of Live pieces with the layer that was just made current, if the server half is there.
  internal static IEnumerator ReconcileAfter(BakeContext ctx, BakedLayer? old, LayerChange change)
  {
    if (ctx.Reconcile == null)
      yield break;
    yield return ctx.Reconcile.Run(old, change, ctx.Say);
  }

  // The reconciliation's plan for `next`, said and not done.
  internal static IEnumerator PreviewReconcile(BakeContext ctx, BakedLayer? old, BakedLayer? next)
  {
    if (ctx.Reconcile == null)
      yield break;
    yield return ctx.Reconcile.Preview(old, next, ctx.Say);
  }
}

// A stop that is the operation's own: its message is for the admin, and nothing is logged as an error.
internal sealed class BakeStopException : Exception
{
  public BakeStopException(string message) : base(message)
  {
  }
}
