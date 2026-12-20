// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds (the layer lives in the world's folder; players get it over the Director's back channel).

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Bakes;

internal static partial class BakeRunner
{
  // What a change of the layer did, for the lines after it.
  internal sealed class ChangeResult
  {
    public bool Ok;
    public BakedLayer? Before;
    public LayerChange Change = null!;
    public int GroundZones;
    public int PaintZones;
  }

  // The steps every change of the layer takes once the dry run is past, in the order of design 3.7: the disk first (a failure changes nothing), then this
  // machine's snapshot, the terrain of the zones whose ground or paint changed, the players, and last the live pieces. A crash at any step is healed by the
  // reconciliation at the next world load, which converges whatever pair of file and objects reached the disk.
  internal static IEnumerator ApplyChange(BakeContext ctx, BuiltLayer built, string reason, ChangeResult result)
  {
    var say = ctx.Say;
    var before = ctx.Layer.Current;
    string problem = ctx.Store.WriteProblem();
    if (problem.Length > 0)
    {
      say($"{ctx.Name}: {problem}, so nothing was changed.");
      yield break;
    }
    if (!ctx.Store.Install(built.Layer, ctx.Who.Name, reason, out string error))
    {
      say($"{ctx.Name}: the layer could not be written ({error}), so nothing was changed.");
      yield break;
    }
    var change = ctx.Layer.Commit(built);
    result.Ok = true;
    result.Before = before;
    result.Change = change;
    // The terrain of the zones whose ground or paint changed is built again by the parts that hear the store (BakedGround on every machine; BakedPaint for the paint source):
    // here they are only counted, for the line the admin reads.
    try
    {
      result.GroundZones = BakedLayerDiff.GroundZones(before, built.Layer, built.Changed).Count;
      result.PaintZones = BakedLayerDiff.PaintZones(before, built.Layer, built.Changed).Count;
    }
    catch (Exception e)
    {
      ctx.Log($"{ctx.Name}: comparing the ground of the new layer failed: {e.GetBaseException().Message}");
    }
    yield return PushAndSay(ctx, change);
    yield return ReconcileAfter(ctx, before, change);
  }

  // What a change did to the terrain, in a line (nothing when neither ground nor paint changed).
  internal static void TerrainLine(BakeContext ctx, ChangeResult result)
  {
    if (result.GroundZones == 0 && result.PaintZones == 0)
      return;
    ctx.Say($"{BakeText.Num(result.GroundZones)} zones changed their ground, {BakeText.Num(result.PaintZones)} their paint: the loaded terrain there is built again.");
  }

  // What the dry run says of the players and of the layer's size.
  private static void PlayersLines(BakeContext ctx, BakedLayer layer, List<string> lines)
  {
    int players = ctx.Transport.Players;
    var without = ctx.Transport.PlayersWithoutPlugin;
    if (players > 0)
      lines.Add($"{players} player{(players == 1 ? "" : "s")} connected; each gets the new layer ({BakeText.About(layer.Length)}; a player who has it already is sent nothing)"
        + (without.Count > 0 ? $". {string.Join(", ", without)} lack{(without.Count == 1 ? "s" : "")} Better Bakes and cannot be sent it" : "") + ".");
  }

  // The file a load names: as typed, else in the bake folder, the world's folder, the templates' folder; the default is the templates' placements.bcp.
  internal static string? ResolveFile(BakeContext ctx, string? typed, out string tried)
  {
    if (string.IsNullOrWhiteSpace(typed))
    {
      tried = Path.Combine(WorldConfigStore.GlobalDir, BakedFiles.LayerFileName);
      return tried;
    }
    tried = typed!;
    if (Path.IsPathRooted(typed) || File.Exists(typed))
      return typed;
    foreach (var folder in new[] { ctx.Store.Folder, BakedStorage.WorldFolder ?? "", WorldConfigStore.GlobalDir })
    {
      if (folder.Length == 0)
        continue;
      string candidate = Path.Combine(folder, typed);
      if (File.Exists(candidate))
        return candidate;
    }
    return typed;
  }

  // `load [<file>] [confirm]` (design 3.7): a compiler's new file in a running world. The file's records without a source and its zone sections replace the layer's;
  // every in-game record stays; the palette is rebuilt. The layer as it was is kept in the world's bake folder first, so that `undo` goes back. Without confirm
  // it is a dry run that says what would happen, the live pieces' plan included.
  internal static IEnumerator Load(BakeContext ctx, string label, byte[] bytes, BakeWords words, string? typed)
  {
    var say = ctx.Say;
    var layer = ctx.Layer;
    if (!ctx.WorldReady())
    {
      say($"{ctx.Name}: load a world first.");
      yield break;
    }
    BakedLayer file;
    try
    {
      file = BakedLayer.Read(bytes, bytes.Length, ZoneRange.Format);
    }
    catch (BakedFormatException e)
    {
      say($"{ctx.Name}: {label} is not a layer this version can read ({e.Message}). Nothing is changed.");
      yield break;
    }
    bool entered = false;
    try
    {
      if (words.Confirm)
      {
        if (!Enter("a load", true, ctx.Name, out var refusal))
        {
          say(refusal);
          yield break;
        }
        entered = true;
      }
      long incoming = file.RecordsOfSource(0), inGameInFile = file.Placements - incoming;
      long current = layer.RecordsOfSource(0);
      long staying = layer.Records - current;
      var echo = $"load {typed ?? label}";
      int number = Math.Max(layer.NextOperation, 1);
      var operation = BakeOperations.LoadOperation(number, incoming, current, ctx.Who.Name, ctx.UnixTime());
      var lines = new List<string>
      {
        $"{ctx.Name} {echo}: a dry run, nothing changes. '{ctx.Name} {echo} confirm' loads it.",
        $"File: revision {file.Revision}, {BakeText.Num(file.Placements)} records in {BakeText.Num(file.Zones.Count)} zones, {BakeText.Bytes(file.Length)}, made by {file.Producer}.",
        $"It replaces the layer's {BakeText.Num(current)} compiler records with its {BakeText.Num(incoming)}, and the zones' ground, paint and masks with its own; the {BakeText.Num(staying)} records baked in game stay. "
        + (layer.HasLayer ? $"The layer as it is now (revision {layer.Revision}) is kept in the world's bake folder first." : "This world has no layer yet."),
      };
      if (inGameInFile > 0)
        lines.Add($"{BakeText.Num(inGameInFile)} records baked in game are in this file; load replaces only the compiler's records.");
      BuiltLayer? built = null;
      string? cannot = null;
      try
      {
        built = layer.BuildLoad(file, operation);
      }
      catch (BakedFormatException e)
      {
        cannot = e.Message;
      }
      if (!words.Confirm)
      {
        foreach (var line in lines)
          say(line);
        if (cannot != null)
          say($"The layer cannot hold this file with the records that stay: {cannot}.");
        else if (built != null)
        {
          say($"The layer after it: revision {built.Layer.Revision}, {BakeText.Num(built.Layer.Placements)} records, {BakeText.Bytes(built.Layer.Length)}.");
          var extra = new List<string>();
          PlayersLines(ctx, built.Layer, extra);
          foreach (var line in extra)
            say(line);
          yield return PreviewReconcile(ctx, layer.Current, built.Layer);
        }
        if (ctx.Transport.Unavailable is { } soon)
          say($"This machine cannot load: {soon}.");
        else if (ctx.Store.WriteProblem() is { Length: > 0 } unwritable)
          say($"This machine cannot load: {unwritable}.");
        yield break;
      }
      if (cannot != null || built == null)
      {
        say($"{ctx.Name}: the layer cannot hold this file with the records that stay: {cannot}. Nothing is changed.");
        yield break;
      }
      if (ctx.Transport.Unavailable is { } nope)
      {
        say($"{ctx.Name}: {nope}. Nothing is changed.");
        yield break;
      }
      double began = ctx.Clock();
      var result = new ChangeResult();
      yield return ApplyChange(ctx, built, $"load {number}", result);
      if (!result.Ok)
        yield break;
      say($"{ctx.Name}: load {number}: layer revision {result.Change.Revision} ({BakeText.Bytes(result.Change.Bytes)}), {BakeText.Num(incoming)} compiler records." + (built.LeftOut > 0 ? $" {BakeText.Num(built.LeftOut)} records baked in game in the file were left out." : ""));
      TerrainLine(ctx, result);
      BakedApi.RaiseBaked(operation);
      say($"{ctx.Name}: load {number} done in {BakeText.Seconds(ctx.Clock() - began)}." + (result.Before != null ? $" To go back, '{ctx.Name} undo' (or load the file layer-r{result.Before.Revision}-{BakedFiles.Id8(result.Before.Id)}.bcp in {ctx.Store.Folder})." : ""));
      ctx.Who.Notify?.Invoke($"Load {number} done.");
    }
    finally
    {
      Leave(entered);
    }
  }
}
