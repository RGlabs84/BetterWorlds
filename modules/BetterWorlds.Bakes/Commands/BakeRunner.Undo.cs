// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds (undo and drop work on the layers kept in the world's bake folder).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace BetterWorlds.Bakes;

// Which records a drop takes out: the compiler's, or those of one in-game bake.
internal sealed class DropScope
{
  public bool Compiler { get; init; }
  public int Bake { get; init; }

  public string Words => Compiler ? "compiler" : "bake " + Bake;
}

internal static partial class BakeRunner
{
  // `undo [confirm]` (design 3.7, 3.8): the layer goes back to the one that was applied before the newest change, from the copy kept in the world's bake folder.
  // Its records, sections, palette and registry come back as the next revision (the revision keeps counting up), so the live pieces follow by the same
  // reconciliation as any other change. A second undo goes forward again: the layer it replaced is kept too.
  internal static IEnumerator Undo(BakeContext ctx, BakeWords words)
  {
    var say = ctx.Say;
    var layer = ctx.Layer;
    if (!ctx.WorldReady())
    {
      say($"{ctx.Name}: load a world first.");
      yield break;
    }
    var current = layer.Current;
    if (current == null)
    {
      say($"{ctx.Name} undo: this world has no layer.");
      yield break;
    }
    bool entered = false;
    try
    {
      if (words.Confirm)
      {
        if (!Enter("an undo", true, ctx.Name, out var refusal))
        {
          say(refusal);
          yield break;
        }
        entered = true;
      }
      var kept = ctx.Store.ReadPrevious(current, out string fileName);
      if (kept == null)
      {
        say($"{ctx.Name} undo: there is no earlier layer kept for this world (in {ctx.Store.Folder}), so there is nothing to go back to. A file kept there can still be loaded: '{ctx.Name} load <file>'.");
        yield break;
      }
      int number = Math.Max(layer.NextOperation, 1);
      var operation = new OperationInfo((ushort)number, OperationKind.Load, OperationState.InLayer, ctx.UnixTime(), ctx.Who.Name, 0f, 0f, 0f, 0f, 0f,
        (uint)Math.Min(kept.Placements, uint.MaxValue), (uint)Math.Min(current.Placements, uint.MaxValue), 0, BetterBakesModule.ModVersion);
      BuiltLayer? built = null;
      string? cannot = null;
      try
      {
        built = layer.BuildRestore(kept, operation);
      }
      catch (BakedFormatException e)
      {
        cannot = e.Message;
      }
      var newest = current.Registry.Operations.Count > 0 ? current.Registry.Operations[current.Registry.Operations.Count - 1] : null;
      var lines = new List<string>
      {
        $"{ctx.Name} undo: a dry run, nothing changes. '{ctx.Name} undo confirm' goes back.",
        $"The layer goes back to the one kept in {fileName}: revision {kept.Revision}, {BakeText.Num(kept.Placements)} records in {BakeText.Num(kept.Zones.Count)} zones, {BakeText.Bytes(kept.Length)}."
        + (newest != null ? $" It undoes the newest operation of the layer it replaces ({BakeReport.Where(newest)}, number {newest.Number})." : ""),
        $"It replaces the layer that is applied now (revision {current.Revision}, {BakeText.Num(current.Placements)} records) and becomes revision {(built?.Layer.Revision ?? current.Revision + 1)}; "
        + "the layer it replaces is kept too, so a second undo goes forward again.",
      };
      if (!words.Confirm)
      {
        foreach (var line in lines)
          say(line);
        if (cannot != null)
          say($"The layer cannot hold that: {cannot}.");
        else if (built != null)
        {
          var extra = new List<string>();
          PlayersLines(ctx, built.Layer, extra);
          foreach (var line in extra)
            say(line);
          yield return PreviewReconcile(ctx, current, built.Layer);
        }
        if (ctx.Transport.Unavailable is { } soon)
          say($"This machine cannot undo: {soon}.");
        yield break;
      }
      if (cannot != null || built == null)
      {
        say($"{ctx.Name} undo: the layer cannot hold that: {cannot}. Nothing is changed.");
        yield break;
      }
      if (ctx.Transport.Unavailable is { } nope)
      {
        say($"{ctx.Name}: {nope}. Nothing is changed.");
        yield break;
      }
      double began = ctx.Clock();
      var result = new ChangeResult();
      yield return ApplyChange(ctx, built, $"undo {number}", result);
      if (!result.Ok)
        yield break;
      say($"{ctx.Name}: undo {number}: layer revision {result.Change.Revision} ({BakeText.Bytes(result.Change.Bytes)}), the contents of revision {kept.Revision}.");
      TerrainLine(ctx, result);
      BakedApi.RaiseBaked(operation);
      say($"{ctx.Name}: undo {number} done in {BakeText.Seconds(ctx.Clock() - began)}.");
      ctx.Who.Notify?.Invoke($"Undo {number} done.");
    }
    finally
    {
      Leave(entered);
    }
  }

  // `drop compiler | bake <n> [confirm]`: the records leave the layer without making pieces. Their Live pieces go with them, as the reconciliation removes any piece
  // whose record is gone (a chest that holds items stays as an orphan). `undo` puts them back from the kept layer.
  internal static IEnumerator Drop(BakeContext ctx, DropScope scope, BakeWords words)
  {
    var say = ctx.Say;
    var layer = ctx.Layer;
    if (!ctx.WorldReady())
    {
      say($"{ctx.Name}: load a world first.");
      yield break;
    }
    var current = layer.Current;
    if (current == null)
    {
      say($"{ctx.Name}: this world has no layer.");
      yield break;
    }
    if (!scope.Compiler && !(layer.TryGetOperation(scope.Bake, out var bake) && bake.IsBake && bake.State == OperationState.InLayer))
    {
      say($"{ctx.Name}: the layer does not list a bake {scope.Bake} that is in it.");
      yield break;
    }
    bool entered = false;
    try
    {
      if (words.Confirm)
      {
        if (!Enter("a drop", true, ctx.Name, out var refusal))
        {
          say(refusal);
          yield break;
        }
        entered = true;
      }
      long count = layer.RecordsOfSource(scope.Compiler ? 0 : scope.Bake);
      var echo = "drop " + scope.Words;
      if (count == 0)
      {
        say($"{ctx.Name}: nothing to drop: the layer holds no {(scope.Compiler ? "compiler's records" : "records of bake " + scope.Bake)}.");
        yield break;
      }
      long live = 0;
      var kinds = new Dictionary<string, int>();
      foreach (var record in current.AllRecords())
      {
        if (scope.Compiler ? record.HasSource : !(record.HasSource && record.Source == scope.Bake))
          continue;
        var entry = current.Palette[record.Palette];
        if (entry.Role == BakedRole.Live)
          live++;
        kinds[entry.Name] = kinds.TryGetValue(entry.Name, out var n) ? n + 1 : 1;
      }
      int number = Math.Max(layer.NextOperation, 1);
      var operation = BakeOperations.DropOperation(number, count, ctx.Who.Name, ctx.UnixTime());
      BuiltLayer? built = null;
      string? cannot = null;
      try
      {
        built = layer.BuildDrop(scope.Compiler ? 0 : scope.Bake, scope.Compiler, operation);
      }
      catch (BakedFormatException e)
      {
        cannot = e.Message;
      }
      var lines = new List<string>
      {
        $"{ctx.Name} {echo}: a dry run, nothing changes. '{ctx.Name} {echo} confirm' drops.",
        $"This layer holds {BakeText.Num(count)} {(scope.Compiler ? "records from the compiler's file" : "pieces baked in bake " + scope.Bake)} ({KindsText(kinds)}). Dropping takes them out of the world: they are not made into pieces.",
        $"'{ctx.Name} undo' brings a drop back while its layer is kept in the world's bake folder.",
      };
      if (live > 0)
        lines.Add($"{BakeText.Num(live)} of them are Live records: their pieces go too (a chest that holds items stays where it is, as an orphan: '{ctx.Name} orphans').");
      if (scope.Compiler)
        lines.Add("The ground, paint and masks of the compiler's file stay; the next load of the compiler's file brings its records back.");
      if (!words.Confirm)
      {
        foreach (var line in lines)
          say(line);
        if (cannot != null)
          say($"The layer cannot hold that: {cannot}.");
        else if (built != null)
          yield return PreviewReconcile(ctx, current, built.Layer);
        if (ctx.Transport.Unavailable is { } soon)
          say($"This machine cannot drop: {soon}.");
        yield break;
      }
      if (cannot != null || built == null)
      {
        say($"{ctx.Name}: the layer cannot hold that: {cannot}. Nothing is changed.");
        yield break;
      }
      if (ctx.Transport.Unavailable is { } nope)
      {
        say($"{ctx.Name}: {nope}. Nothing is changed.");
        yield break;
      }
      double began = ctx.Clock();
      var result = new ChangeResult();
      yield return ApplyChange(ctx, built, $"drop {number}", result);
      if (!result.Ok)
        yield break;
      BakedApi.RaiseBaked(operation);
      ctx.Who.Notify?.Invoke($"Drop {number} done: {BakeText.Num(count)} records.");
      say($"{ctx.Name}: drop {number} done in {BakeText.Seconds(ctx.Clock() - began)}: {BakeText.Num(count)} records out of the layer (revision {result.Change.Revision}). '{ctx.Name} undo' puts them back.");
    }
    finally
    {
      Leave(entered);
    }
  }

  // `drop world [confirm]`: the layer leaves the world. Its file moves to bake/dropped-<id8>.bcp; the live pieces follow by the reconciliation (the keys of a
  // piece nobody reads any more stay on it); protection stops; the statics are no longer drawn by anyone who has the news.
  internal static IEnumerator DropWorld(BakeContext ctx, BakeWords words)
  {
    var say = ctx.Say;
    var layer = ctx.Layer;
    if (!ctx.WorldReady())
    {
      say($"{ctx.Name}: load a world first.");
      yield break;
    }
    var current = layer.Current;
    if (current == null)
    {
      say($"{ctx.Name} drop world: this world has no layer.");
      yield break;
    }
    bool entered = false;
    try
    {
      if (words.Confirm)
      {
        if (!Enter("a drop of the world's layer", true, ctx.Name, out var refusal))
        {
          say(refusal);
          yield break;
        }
        entered = true;
      }
      long inGame = current.Placements - current.RecordsOfSource(0);
      var lines = new List<string>
      {
        $"{ctx.Name} drop world: a dry run, nothing changes. '{ctx.Name} drop world confirm' removes the world's layer.",
        $"The world's layer (revision {current.Revision}, {BakeText.Num(current.Placements)} records in {BakeText.Num(current.Zones.Count)} zones) leaves the world. Its file is kept as bake/dropped-{BakedFiles.Id8(current.Id)}.bcp in {ctx.Store.Folder.Replace('\\', '/')}: "
        + $"'{ctx.Name} load' of that file brings it back.",
        "Nothing is drawn or protected for the world any more, its ground and paint go back to the world's own, and the live pieces follow (a chest that holds items stays where it is, as an orphan).",
      };
      if (inGame > 0)
        lines.Add($"{BakeText.Num(inGame)} of its records were baked in game; they leave with it (the kept file holds them).");
      if (!words.Confirm)
      {
        foreach (var line in lines)
          say(line);
        yield return PreviewReconcile(ctx, current, null);
        if (ctx.Transport.Unavailable is { } soon)
          say($"This machine cannot drop the layer: {soon}.");
        yield break;
      }
      if (ctx.Transport.Unavailable is { } nope)
      {
        say($"{ctx.Name}: {nope}. Nothing is changed.");
        yield break;
      }
      string problem = ctx.Store.WriteProblem();
      if (problem.Length > 0)
      {
        say($"{ctx.Name}: {problem}, so nothing was changed.");
        yield break;
      }
      double began = ctx.Clock();
      if (!ctx.Store.Remove(current, ctx.Who.Name, out string movedTo, out string error))
      {
        say($"{ctx.Name}: the layer could not be moved out of the world's folder ({error}), so nothing was changed.");
        yield break;
      }
      var change = ctx.Layer.Clear();
      // Its ground and paint go with it: the parts that hear the store build the terrain of those zones again.
      int groundZones = BakedLayerDiff.GroundZones(current, null, null).Count;
      int paintZones = BakedLayerDiff.PaintZones(current, null, null).Count;
      yield return PushAndSay(ctx, change);
      yield return ReconcileAfter(ctx, current, change);
      say($"{ctx.Name}: the layer is gone from this world; its file is {movedTo}. {BakeText.Num(groundZones)} zones had ground and {BakeText.Num(paintZones)} had paint: the loaded terrain there is built again.");
      say("Players who are in the world now keep drawing the layer until they leave and join again.");
      say($"{ctx.Name}: drop world done in {BakeText.Seconds(ctx.Clock() - began)}. To bring the layer back: '{ctx.Name} load {movedTo}'.");
      ctx.Who.Notify?.Invoke("The world's baked layer was dropped.");
    }
    finally
    {
      Leave(entered);
    }
  }

  // "stone_wall_2x1 1,204, wood_floor 980 and 18 more kinds".
  internal static string KindsText(Dictionary<string, int> kinds, int show = 3)
  {
    if (kinds.Count == 0)
      return "no kinds";
    var top = kinds.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(show).Select(p => $"{p.Key} {BakeText.Num(p.Value)}").ToList();
    return string.Join(", ", top) + (kinds.Count > show ? $" and {kinds.Count - show} more kinds" : "");
  }
}
