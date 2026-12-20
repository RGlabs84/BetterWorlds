// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds (the phase 1 verbs, a command name that is a parameter).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterWorlds.Bakes;

// What a bw_bake line asks for (design 3.7).
internal enum BakeVerb
{
  Help,
  Info,
  Stats,
  Hide,
  Show,
  List,
  Check,
  Undo,
  Load,
  Export,
  Orphans,
  // drop compiler | bake <n>
  Drop,
  // drop world: the whole layer leaves the world.
  DropWorld,
  Server,
  // area, box, unbake: the in-game bake, which is a later release.
  InGame,
}

// The words of a command that change what it does.
internal readonly struct BakeWords
{
  // The change is made; without it every world-changing command is a dry run.
  public bool Confirm { get; init; }
  // Orphans destroy: also the ones that hold items. (Kept as a field of its own on BakeCommand.)
  public bool All { get; init; }
}

// A parsed line. Error is set, and nothing else means anything, when the line is not understood.
internal sealed class BakeCommand
{
  public BakeVerb Verb { get; init; }
  public string? Error { get; init; }
  public BakeWords Words { get; init; }
  // Drop bake <n>.
  public int? Number { get; init; }
  // Drop compiler.
  public bool Compiler { get; init; }
  // Load and Export: the file, as typed (null: the default one). Server: the rest of the line.
  public string? Text { get; init; }
  // Check: `all`, or a zone.
  public bool CheckAll { get; init; }
  public int? ZoneX { get; init; }
  public int? ZoneZ { get; init; }
  // Orphans: `destroy`, and `items` (the ones that hold items too).
  public bool Destroy { get; init; }
  public bool Items { get; init; }
}

internal static class BakeCommandLine
{
  public static string Usage(string name) =>
    $"{name} help | info | stats | hide | show | list | check [all | <zx> <zz>] | load [<file>] [confirm] | undo [confirm] | export [<file>] | " +
    "orphans [destroy] [items] [confirm] | drop compiler | bake <n> [confirm] | drop world [confirm] | server <the same>";

  private static BakeCommand Fail(string message) => new() { Verb = BakeVerb.Help, Error = message };

  public static BakeCommand Parse(string text, string name = "bw_bake")
  {
    text = (text ?? "").Trim();
    var all = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
    if (all.Length == 0)
      return new BakeCommand { Verb = BakeVerb.Help };
    var verb = all[0].ToLowerInvariant();
    var rest = all.Skip(1).ToList();
    var low = rest.Select(w => w.ToLowerInvariant()).ToList();
    bool confirm = low.Contains("confirm");
    var args = low.Where(w => w != "confirm").ToList();
    var words = new BakeWords { Confirm = confirm };
    switch (verb)
    {
      case "help":
      case "?":
        return new BakeCommand { Verb = BakeVerb.Help };
      case "info":
      case "stats":
      case "hide":
      case "show":
      case "list":
        if (rest.Count > 0)
          return Fail($"{name} {verb}: takes no more words.");
        return new BakeCommand { Verb = verb switch { "info" => BakeVerb.Info, "stats" => BakeVerb.Stats, "hide" => BakeVerb.Hide, "show" => BakeVerb.Show, _ => BakeVerb.List } };
      case "check":
        {
          if (low.Count == 0)
            return new BakeCommand { Verb = BakeVerb.Check };
          if (low.Count == 1 && low[0] == "all")
            return new BakeCommand { Verb = BakeVerb.Check, CheckAll = true };
          if (low.Count == 2 && Int(low[0], out int zx) && Int(low[1], out int zz))
            return new BakeCommand { Verb = BakeVerb.Check, ZoneX = zx, ZoneZ = zz };
          return Fail($"{name} check: 'all', or a zone as two numbers (check 3 -2).");
        }
      case "area":
      case "box":
      case "unbake":
      case "town":
        return new BakeCommand { Verb = BakeVerb.InGame, Text = verb };
      case "undo":
        {
          if (args.Count > 0)
            return Fail($"{name} undo: only 'confirm' goes with it.");
          return new BakeCommand { Verb = BakeVerb.Undo, Words = words };
        }
      case "load":
      case "export":
        {
          var v = verb == "load" ? BakeVerb.Load : BakeVerb.Export;
          if (verb == "export" && confirm)
            return Fail($"{name} export: takes a file name and no other words.");
          // The file is every word after the verb that is not the command's own, as typed, so a path with spaces needs no quotes. Words are taken from
          // the original line (case kept); a trailing 'confirm' is the command's, one inside a path is not (see FileOf).
          var path = FileOf(rest, verb == "load");
          return new BakeCommand { Verb = v, Words = new BakeWords { Confirm = verb == "load" && TrailingConfirm(rest) }, Text = path.Length == 0 ? null : path };
        }
      case "orphans":
        {
          var destroy = args.Contains("destroy");
          var items = args.Contains("items");
          if (args.Any(a => a != "destroy" && a != "items"))
            return Fail($"{name} orphans: 'destroy', 'items' and 'confirm' only.");
          if (items && !destroy)
            return Fail($"{name} orphans: 'items' goes with 'destroy'.");
          return new BakeCommand { Verb = BakeVerb.Orphans, Words = words, Destroy = destroy, Items = items };
        }
      case "drop":
        {
          if (args.Count == 1 && args[0] == "compiler")
            return new BakeCommand { Verb = BakeVerb.Drop, Words = words, Compiler = true };
          if (args.Count == 2 && args[0] == "bake" && Int(args[1], out int n) && n >= 1 && n <= ushort.MaxValue)
            return new BakeCommand { Verb = BakeVerb.Drop, Words = words, Number = n };
          if (args.Count == 1 && args[0] == "world")
            return new BakeCommand { Verb = BakeVerb.DropWorld, Words = words };
          if (args.Count == 0)
            return Fail($"{name} drop: 'compiler', 'bake <n>' or 'world'.");
          if (args[0] == "bake")
            return Fail($"{name} drop: 'bake <n>' with the number of an in-game bake.");
          return Fail($"{name} drop: 'compiler', 'bake <n>' or 'world'.");
        }
      case "server":
        return new BakeCommand { Verb = BakeVerb.Server, Text = string.Join(" ", all.Skip(1)) };
      default:
        return Fail($"{name}: '{all[0]}' is not understood.");
    }
  }

  private static bool Int(string text, out int value) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

  // `load`'s last word is `confirm` when it is the word 'confirm' standing last (a path that has the word inside it is a path).
  private static bool TrailingConfirm(List<string> rest) => rest.Count > 0 && rest[rest.Count - 1].Equals("confirm", StringComparison.OrdinalIgnoreCase);

  // The words after the verb, as typed, less a trailing 'confirm' (for load). A quoted path ("C:\\my dir\\placements.bcp") loses its quotes.
  private static string FileOf(List<string> rest, bool dropConfirm)
  {
    var words = new List<string>(rest);
    if (dropConfirm && TrailingConfirm(words))
      words.RemoveAt(words.Count - 1);
    string joined = string.Join(" ", words).Trim();
    if (joined.Length >= 2 && (joined[0] == '"' && joined[joined.Length - 1] == '"' || joined[0] == '\'' && joined[joined.Length - 1] == '\''))
      joined = joined.Substring(1, joined.Length - 2);
    return joined;
  }

  // ------------------------------------------------------------------------------------------------ who may run it

  // Read-only: every machine can run it, a client too.
  internal static bool ReadOnly(BakeVerb verb) => verb is BakeVerb.Help or BakeVerb.Info or BakeVerb.Stats or BakeVerb.Hide or BakeVerb.Show or BakeVerb.Server or BakeVerb.InGame;

  // Why a machine may not run a verb, or null. `runsWorld`: single player, a host or a dedicated server; `inWorld`: a world is loaded.
  internal static string? Refusal(BakeVerb verb, bool runsWorld, bool inWorld, string name)
  {
    if (ReadOnly(verb))
      return null;
    if (!inWorld)
      return "load a world first.";
    if (!runsWorld)
      return $"this runs where the world is. Ask the server: {name} server <the same words> (admins only).";
    return null;
  }
}

// What bw_bake says of a layer and its operations. Pure: the lines are made from a layer, so the tests read them.
internal static class BakeReport
{
  // `info`: what this machine holds. `liveHere`: how many seeded pieces this machine's world holds (-1: not known); `missing`: the prefabs the layer names
  // that this game lacks (null: not known). `problem`: why the world has no layer although a file is there ("" for none).
  internal static List<string> InfoLines(BakedLayer? layer, int liveHere, IReadOnlyList<string>? missing, string name = "bw_bake", string problem = "")
  {
    var lines = new List<string>();
    if (layer == null)
    {
      lines.Add($"{name} info: this world has no baked layer.");
      if (problem.Length > 0)
        lines.Add("The reason: " + problem);
      return lines;
    }
    lines.Add($"{name} info: layer revision {layer.Revision}, {BakeText.Num(layer.Placements)} records in {BakeText.Num(layer.Zones.Count)} zones, {BakeText.Bytes(layer.Length)}, made by {layer.Producer}.");
    lines.Add($"Id {layer.Id.Substring(0, Math.Min(12, layer.Id.Length))}.");
    var roles = new SortedDictionary<BakedRole, long>();
    foreach (var record in layer.AllRecords())
    {
      var role = layer.Palette[record.Palette].Role;
      roles[role] = roles.TryGetValue(role, out var n) ? n + 1 : 1;
    }
    var bySource = layer.RecordsBySource();
    lines.Add("Records by role: " + (roles.Count == 0 ? "none" : string.Join(", ", roles.Select(p => $"{p.Key} {BakeText.Num(p.Value)}"))) + ". By source: "
      + (bySource.Count == 0 ? "none" : string.Join(", ", bySource.Select(p => p.Key == 0 ? $"the compiler's file {BakeText.Num(p.Value)}" : $"bake {p.Key} {BakeText.Num(p.Value)}"))) + ".");
    int ground = layer.Zones.Count(z => z.HasGround), paint = layer.Zones.Count(z => z.HasPaint), masks = layer.Zones.Count(z => z.HasClearMask), clear = layer.Zones.Count(z => z.NoVegetation);
    lines.Add($"Palette {BakeText.Num(layer.Palette.Count)} entries. Ground in {BakeText.Num(ground)} zones, paint in {BakeText.Num(paint)}, clear masks in {BakeText.Num(masks)}, no vegetation at all in {BakeText.Num(clear)}.");
    var ops = layer.Registry.Operations;
    lines.Add(ops.Count == 0 ? "No operation in the registry." : $"{BakeText.Num(ops.Count)} operations in the registry; the next is number {layer.Registry.NextOperation} ('{name} list').");
    if (liveHere >= 0)
      lines.Add($"Live pieces seeded in this world: {BakeText.Num(liveHere)}.");
    if (missing != null)
      lines.Add(missing.Count == 0 ? "Pieces the layer names that this game lacks: none." : $"Pieces the layer names that this game lacks ({missing.Count}): {string.Join(", ", missing.Take(12))}{(missing.Count > 12 ? ", ..." : "")}.");
    return lines;
  }

  // "the compiler's file", "records dropped", "40 m around 812, -1206", "box 1, 2 to 3, 4", "the whole world".
  internal static string Where(OperationInfo op)
  {
    string Round(float v) => Math.Round(v).ToString("0", CultureInfo.InvariantCulture);
    if (op.Kind == OperationKind.Load)
      return "the compiler's file";
    if (op.Kind == OperationKind.Drop)
      return "records dropped";
    if (op.X1 == 0f && op.Z1 == 0f && op.X2 == 0f && op.Z2 == 0f && op.Radius == 0f)
      return "the whole world";
    if (op.Radius > 0f)
      return $"{op.Radius.ToString("0.#", CultureInfo.InvariantCulture)} m around {Round((op.X1 + op.X2) / 2f)}, {Round((op.Z1 + op.Z2) / 2f)}";
    return $"box {Round(op.X1)}, {Round(op.Z1)} to {Round(op.X2)}, {Round(op.Z2)}";
  }

  // How an operation stands, in a word.
  internal static string StateWord(OperationInfo op) => op.State == OperationState.Undone ? "undone" : "done";

  // `list`: one line for each operation the layer's registry lists, with whether a kept layer exists for the revision it made. `keptRevisions`: the
  // revisions that have a kept layer file.
  internal static List<string> ListLines(IReadOnlyList<OperationInfo> operations, ISet<uint> keptRevisions, uint currentRevision, string name = "bw_bake")
  {
    var lines = new List<string>();
    if (operations.Count == 0)
    {
      lines.Add($"{name} list: no operation in the registry. A layer made by a compiler has none; '{name} load <file>' is the first.");
      return lines;
    }
    lines.Add($"{name} list: {operations.Count} operation{(operations.Count == 1 ? "" : "s")} (the layers before them are kept in the bake folder: {keptRevisions.Count} kept):");
    foreach (var op in operations.OrderBy(o => o.Number))
    {
      string word = op.Kind switch { OperationKind.BakeArea or OperationKind.BakeBox => "bake", OperationKind.Unbake => "unbake", OperationKind.Load => "load", OperationKind.Drop => "drop", _ => "?" };
      string when = DateTimeOffset.FromUnixTimeSeconds(op.Time).LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
      string count = op.IsBake ? $"+{BakeText.Num(op.Added)}" : op.Kind == OperationKind.Load ? $"+{BakeText.Num(op.Added)} -{BakeText.Num(op.Removed)}" : $"-{BakeText.Num(op.Removed)}";
      lines.Add($"{op.Number,5}  {word,-6}  {when}  {op.Who}  {Where(op)}  {count}  {StateWord(op)}");
    }
    return lines;
  }
}

// The numbers and sizes the commands say, in one form.
internal static class BakeText
{
  internal static string Num(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

  internal static string Bytes(long bytes) =>
    bytes >= 1024 * 1024 ? (bytes / (1024.0 * 1024.0)).ToString("0.##", CultureInfo.InvariantCulture) + " MB"
    : bytes >= 1024 ? (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB" : bytes + " B";

  // "about 0.9 MB".
  internal static string About(long bytes) => "about " + (bytes >= 1024 * 1024 ? (bytes / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.InvariantCulture) + " MB" : Bytes(bytes));

  internal static string Seconds(double seconds) => seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";

  // "+18 KB" or "-3 KB".
  internal static string Signed(long bytes) => (bytes >= 0 ? "+" : "-") + Bytes(Math.Abs(bytes));
}
