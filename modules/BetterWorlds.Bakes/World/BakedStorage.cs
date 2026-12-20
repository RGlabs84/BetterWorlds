// New for BetterWorlds (P2: per-world storage; design 3.3 and 3.8). Replaces Better Continents' DataKey 70 in the world's settings file.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Bakes;

/// <summary>A layer kept in the world's bake folder (worlds/&lt;key&gt;/bake/layer-r&lt;rev&gt;-&lt;id8&gt;.bcp).</summary>
public sealed class KeptLayer
{
  public string Path = "";
  public uint Revision;
  public string Id8 = "";
  public DateTime Written;
}

// A world's layer on disk. Layout (design 3.2), all inside the world's profile folder worlds/<name>_<uid>/:
//   placements.bcp                       the layer that is applied, exactly its bytes
//   bake_state.json                      what was applied and when (BakeStateFile)
//   bake/layer-r<rev>-<id8>.bcp          the layers kept for undo: every layer that was applied stays here, the newest KeptLayers of them
//   bake/incoming-<id8>.bcp              a file a world start found in place of the applied layer
//   bake/dropped-<id8>.bcp               the layer 'drop world' took away
// The invariant: the layer that is applied is always also in bake/. Nothing here is ever inside the game's save folder.
//
// On a remote client nothing is written: the layer arrived as a world blob and lives in the Director's cache.
internal static class BakedStorage
{
  // Why the world runs without a layer although a file is there, or "" (shown by 'bw_bake info').
  public static string Problem { get; private set; } = "";

  // How many zones of the layer lie outside this world's reach (their records are never reached), as of the last world start.
  public static int ZonesOutsideWorld { get; private set; }

  private static string? worldDir;
  private static string? layerPath;
  private static bool ownsWorld;

  /// <summary>worlds/&lt;key&gt;/placements.bcp of the active world, or null at the menu and on a remote client.</summary>
  public static string? LayerPath => layerPath;

  /// <summary>worlds/&lt;key&gt;/, or null.</summary>
  public static string? WorldFolder => worldDir;

  /// <summary>This machine runs the world (single player, host, dedicated server) and so owns the layer file.</summary>
  public static bool OwnsWorld => ownsWorld;

  public static string BakeFolder => worldDir == null ? "" : Path.Combine(worldDir, BakedFiles.BakeFolderName);
  public static string StatePath => worldDir == null ? "" : Path.Combine(worldDir, BakedFiles.StateFileName);

  // ------------------------------------------------------------------------------------------------ the world's life

  /// <summary>OnWorldConfigLoaded: finds, reads, checks and publishes the world's layer (host/single player/server) or the server's copy (remote client).</summary>
  public static void BeginWorld(World world)
  {
    EndWorld();
    if (WorldConfigStore.IsLegacyWorld)
    {
      BakedLog.Info($"Baked placements: '{world.m_name}' is a Better Continents world; Better Continents runs its baked layer and this plugin stays out.");
      return;
    }
    if (WorldConfigStore.IsRemoteClient)
    {
      BeginClient(world);
      return;
    }
    BeginHost(world);
  }

  /// <summary>OnWorldUnload (and the menu world): drops the snapshot. The kept files stay.</summary>
  public static void EndWorld()
  {
    worldDir = null;
    layerPath = null;
    ownsWorld = false;
    Problem = "";
    ZonesOutsideWorld = 0;
    BakedDelivery.OnWorldEnded();
    if (BakedLayerStore.Current != null)
      BakedLayerStore.Set(null, null);
  }

  private static void BeginClient(World world)
  {
    var layer = BakedDelivery.ReadClientCopy(out string error);
    if (layer == null)
    {
      if (error.Length > 0)
      {
        Problem = error;
        BakedLog.Error($"Baked placements: the server's baked layer for '{world.m_name}' could not be read ({error}). This client draws no baked buildings and will fall through their floors; leave the world and update Better Worlds, or ask the server's admin.");
      }
      return;
    }
    CheckAgainstWorld(layer);
    BakedLayerStore.Set(layer, null);
    BakedLog.Info($"Baked placements: the server's layer (revision {layer.Revision}, {layer.Placements:N0} records in {layer.Zones.Count:N0} zones) is loaded.");
  }

  private static void BeginHost(World world)
  {
    string? dir = WorldConfigStore.ActiveWorldDir;
    if (string.IsNullOrEmpty(dir))
      return;
    var layer = StartHost(dir!, WorldConfigStore.IsNewWorld, WorldConfigStore.GlobalDir);
    if (layer == null)
      return;
    CheckAgainstWorld(layer);
    BakedLayerStore.Set(layer, null);
    BakedDelivery.OnWorldBegun();
    BakedLog.Info($"Baked placements: layer revision {layer.Revision}, {layer.Placements:N0} records in {layer.Zones.Count:N0} zones ({layer.Length:N0} bytes, made by {layer.Producer}) is applied to '{world.m_name}'.");
  }

  // A world start on a machine that runs the world (design 3.3), without the game: finds the world's file (a new world first takes the templates' layer), reads it,
  // settles it against what the state file says was applied, keeps it, and writes the state. Returns the layer the world runs with, or null (no file, an unreadable file,
  // a missing file). The game-facing part (publishing, the check against the world's size) is BeginHost's; the offline suite calls this through BeginHostAt.
  private static BakedLayer? StartHost(string dir, bool isNewWorld, string templatesFolder)
  {
    worldDir = dir;
    layerPath = Path.Combine(dir, BakedFiles.LayerFileName);
    ownsWorld = true;
    BakedLayer.GroundBudgetBytes = BakedSettings.GroundBudgetBytes;

    // A new world takes the templates' layer, byte for byte, once. An existing world never does (so a file dropped into the templates cannot put a
    // town into a world somebody is playing in), exactly as it never adopts world.json.
    if (isNewWorld && !File.Exists(layerPath))
    {
      if (IsIsolated(dir))
        BakedLog.Info("Baked placements: this new world starts vanilla (the templates are not adopted: AdoptTemplatesIntoNewWorlds is off), so it takes no baked layer either.");
      else
        AdoptTemplate(templatesFolder);
    }

    BakedLayer? layer = null;
    if (File.Exists(layerPath))
    {
      layer = ReadWorldFile(layerPath, "this world's placements.bcp", out string problem);
      if (layer == null)
      {
        Problem = problem;
        BakedLog.Error($"Baked placements: {problem} The world runs WITHOUT a baked layer: nothing is drawn, seeded, reconciled or removed, and the file is kept as it is. 'bw_bake info' repeats this.");
        return null;
      }
    }

    var state = BakeStateFile.TryRead(StatePath, out string stateError);
    if (stateError.Length > 0)
      BakedLog.Warn($"Baked placements: {BakedFiles.StateFileName} could not be read ({stateError}); it is rebuilt from the layer.");

    if (layer != null)
      layer = SettleFileAtStart(layer, state);
    else if (state != null && state.AppliedId.Length > 0)
      BakedLog.Warn($"Baked placements: {BakedFiles.LayerFileName} is missing from this world's folder, but {BakedFiles.StateFileName} says layer {BakedFiles.Id8(state.AppliedId)} (revision {state.AppliedRevision}) was applied. " +
                    $"The world runs without a baked layer and nothing is removed. To bring it back: 'bw_bake load <the kept file in {BakeFolder}>' or copy the kept file back as {BakedFiles.LayerFileName}.");

    if (layer == null)
      return null;
    EnsureKept(layer);
    WriteStateFor(layer, state, "world start");
    return layer;
  }

  // Whether the Director marked the world's profile "isolated": it was created with the templates off (or reset to vanilla), and never falls through to them. The marker is a file
  // of the Director's (bw_world.json, member Isolated); a layer template is no more adopted by an isolated world than any other.
  internal static bool IsIsolated(string worldFolder)
  {
    try
    {
      string marker = Path.Combine(worldFolder, WorldConfigStore.MarkerFileName);
      if (!File.Exists(marker))
        return false;
      var json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(marker));
      return json.TryGetValue("Isolated", StringComparison.OrdinalIgnoreCase, out var token) && token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean && (bool)token;
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is Newtonsoft.Json.JsonException)
    {
      return false;
    }
  }

  // The templates' layer for a new world.
  private static void AdoptTemplate(string templatesFolder)
  {
    string template = Path.Combine(templatesFolder, BakedFiles.LayerFileName);
    if (!File.Exists(template))
      return;
    var layer = ReadWorldFile(template, "the templates' placements.bcp", out string problem);
    if (layer == null)
    {
      Problem = problem;
      BakedLog.Error($"Baked placements: {problem} It is not copied into the new world.");
      return;
    }
    try
    {
      BakedFiles.WriteAtomic(layerPath!, layer.Bytes, layer.Length);
      BakedLog.Info($"Baked placements: the new world took the templates' layer (revision {layer.Revision}, {layer.Placements:N0} records).");
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
      Problem = $"the templates' layer could not be copied into the new world ({e.Message}).";
      BakedLog.Error("Baked placements: " + Problem);
    }
  }

  // Reads a layer file the way the world loader does: the format's range (zones outside the world are a warning, not a refusal), the cap, and a
  // problem in words (the first problem and its zone) instead of an exception.
  internal static BakedLayer? ReadWorldFile(string path, string what, out string problem)
  {
    problem = "";
    var bytes = BakedFiles.ReadCapped(path, out string error);
    if (bytes == null)
    {
      problem = $"{what} ({path}) cannot be read: {error}.";
      return null;
    }
    try
    {
      return BakedLayer.Read(bytes, bytes.Length, ZoneRange.Format);
    }
    catch (BakedFormatException e)
    {
      problem = $"{what} ({path}) is not a layer this version can read: {e.Message}.";
      return null;
    }
  }

  // placements.bcp is not what the server applied last (it was replaced while the server was off, or this is the first start with a file in place).
  private static BakedLayer SettleFileAtStart(BakedLayer file, BakeStateFile? state)
  {
    if (state == null || state.AppliedId.Length == 0 || string.Equals(state.AppliedId, file.Id, StringComparison.OrdinalIgnoreCase))
      return file;

    // The same compile that was merged in last time (a launcher that copies it into the folder at every start): the applied layer stays.
    var previous = ReadKept(state.AppliedId);
    if (previous != null && state.IncomingId.Length > 0 && string.Equals(state.IncomingId, file.Id, StringComparison.OrdinalIgnoreCase))
    {
      BakedLog.Info($"Baked placements: placements.bcp is the compile that was loaded before (revision {previous.Revision} applied); nothing changes.");
      return previous;
    }
    if (previous == null)
    {
      BakedLog.Warn($"Baked placements: placements.bcp is not the layer {BakedFiles.Id8(state.AppliedId)} that was applied last, and that layer is not kept in {BakeFolder}; the file is taken as the layer as it is (records baked in game before are not merged).");
      return file;
    }
    return LoadOnto(previous, file, state);
  }

  // A load of `file` onto `previous`, as 'bw_bake load' does it (design 3.8): the compiler's records and every zone's sections replace the previous layer's,
  // records baked in game stay, the revision goes up by one. The result is written back, the incoming file is kept beside it.
  private static BakedLayer LoadOnto(BakedLayer previous, BakedLayer file, BakeStateFile state)
  {
    try
    {
      var edit = previous.Edit(ZoneRange.Format);
      int leftOut = edit.ReplaceSource0(file);
      int number = edit.NextOperationNumber;
      long incoming = file.RecordsOfSource(0), replaced = previous.RecordsOfSource(0);
      edit.EnsureNextOperation(number);
      edit.AddOperation(BakeOperations.LoadOperation(number, incoming, replaced, "world start", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
      var (merged, _) = edit.Build();
      BakedFiles.WriteAtomic(Path.Combine(BakeFolder, $"incoming-{BakedFiles.Id8(file.Id)}.bcp"), file.Bytes, file.Length);
      BakedFiles.WriteAtomic(layerPath!, merged.Bytes, merged.Length);
      state.IncomingId = file.Id;
      BakedLog.Info($"Baked placements: placements.bcp was replaced while the server was off; it is loaded as 'load {number}' onto revision {previous.Revision} " +
                    $"(now revision {merged.Revision}, {merged.Placements:N0} records){(leftOut > 0 ? $"; {leftOut:N0} records baked in game in the file were left out" : "")}. The file is kept as bake/incoming-{BakedFiles.Id8(file.Id)}.bcp.");
      return merged;
    }
    catch (Exception e) when (e is BakedFormatException || e is InvalidOperationException || e is ArgumentException || e is IOException || e is UnauthorizedAccessException)
    {
      BakedLog.Error($"Baked placements: the replaced placements.bcp could not be loaded onto the applied layer ({e.Message}); the file is used as it is.");
      return file;
    }
  }

  // Zones outside the reach of this world's sector map are never generated: the layer still loads, the log says how many records that is.
  private static void CheckAgainstWorld(BakedLayer layer)
  {
    ZonesOutsideWorld = 0;
    var range = ZoneRange.OfWorld();
    if (range == ZoneRange.Format)
      return;
    long records = 0;
    int zones = 0;
    foreach (var row in layer.Zones)
      if (!row.Key.InRange(range))
      {
        zones++;
        records += row.Placements;
      }
    ZonesOutsideWorld = zones;
    if (zones > 0)
      BakedLog.Warn($"Baked placements: {zones:N0} zone(s) of the layer ({records:N0} records) lie outside this world's reach (zones {range.Min} to {range.Max}); they are never reached. " +
                    "A layer made for a bigger world still loads.");
  }

  // ------------------------------------------------------------------------------------------------ the kept layers

  /// <summary>The kept layers, newest first (by revision, then time).</summary>
  public static IReadOnlyList<KeptLayer> Kept
  {
    get
    {
      var list = new List<KeptLayer>();
      string folder = BakeFolder;
      if (folder.Length == 0 || !Directory.Exists(folder))
        return list;
      try
      {
        foreach (var file in Directory.GetFiles(folder, "layer-r*-*.bcp"))
          if (BakedFiles.TryParseKept(Path.GetFileName(file), out uint revision, out string id8))
            list.Add(new KeptLayer { Path = file, Revision = revision, Id8 = id8, Written = File.GetLastWriteTimeUtc(file) });
      }
      catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
      {
        BakedLog.Warn("Baked placements: the bake folder could not be listed (" + e.Message + ").");
      }
      list.Sort((a, b) => a.Revision != b.Revision ? b.Revision.CompareTo(a.Revision) : b.Written.CompareTo(a.Written));
      return list;
    }
  }

  // The kept file of a layer id (the SHA-256 or its first 8 digits), read; null when it is not kept or does not read.
  internal static BakedLayer? ReadKept(string id)
  {
    string id8 = BakedFiles.Id8(id);
    foreach (var kept in Kept)
    {
      if (kept.Id8 != id8)
        continue;
      var layer = ReadWorldFile(kept.Path, "a kept layer", out string problem);
      if (layer != null && layer.Id.StartsWith(id8, StringComparison.OrdinalIgnoreCase))
        return layer;
      if (layer == null)
        BakedLog.Warn("Baked placements: " + problem);
    }
    return null;
  }

  /// <summary>The kept layer that was applied just before <paramref name="current"/> (bake_state.json's PreviousId), or null.</summary>
  public static KeptLayer? PreviousOf(BakedLayer current)
  {
    var state = BakeStateFile.TryRead(StatePath, out _);
    if (state == null || state.PreviousId.Length == 0 || string.Equals(state.AppliedId, state.PreviousId, StringComparison.OrdinalIgnoreCase))
      return null;
    if (state.AppliedId.Length > 0 && !string.Equals(state.AppliedId, current.Id, StringComparison.OrdinalIgnoreCase))
      return null;
    string id8 = BakedFiles.Id8(state.PreviousId);
    return Kept.FirstOrDefault(k => k.Id8 == id8);
  }

  // The invariant: the layer that is applied is always also in bake/.
  private static void EnsureKept(BakedLayer layer)
  {
    try
    {
      string path = Path.Combine(BakeFolder, BakedFiles.KeptName(layer.Revision, layer.Id));
      if (!File.Exists(path) || new FileInfo(path).Length != layer.Length)
        BakedFiles.WriteAtomic(path, layer.Bytes, layer.Length);
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
      BakedLog.Warn($"Baked placements: the applied layer could not be kept in {BakeFolder} ({e.Message}); 'bw_bake undo' will not be able to come back to it.");
    }
  }

  // Deletes kept layers beyond the newest N, never the applied one or the one before it, and every leftover temp file.
  internal static int Prune(string keepId8A, string keepId8B)
  {
    int deleted = 0;
    string folder = BakeFolder;
    if (folder.Length == 0 || !Directory.Exists(folder))
      return 0;
    int keep = BakedSettings.KeptLayerCount;
    var kept = Kept;
    for (int i = keep; i < kept.Count; i++)
    {
      if (kept[i].Id8 == keepId8A || kept[i].Id8 == keepId8B)
        continue;
      try
      {
        File.Delete(kept[i].Path);
        deleted++;
      }
      catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
      {
        BakedLog.Warn("Baked placements: an old kept layer could not be deleted (" + e.Message + ").");
      }
    }
    try
    {
      foreach (var tmp in Directory.GetFiles(folder, "*.tmp"))
        File.Delete(tmp);
      if (layerPath != null)
        foreach (var tmp in Directory.GetFiles(worldDir!, "*.tmp"))
          if (Path.GetFileName(tmp).StartsWith(BakedFiles.LayerFileName, StringComparison.Ordinal) || Path.GetFileName(tmp).StartsWith(BakedFiles.StateFileName, StringComparison.Ordinal))
            File.Delete(tmp);
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
      // A temp file that cannot go now goes next time.
    }
    return deleted;
  }

  // ------------------------------------------------------------------------------------------------ the state file

  private static void WriteStateFor(BakedLayer layer, BakeStateFile? old, string who)
  {
    if (!ownsWorld)
      return;
    bool same = old != null && string.Equals(old.AppliedId, layer.Id, StringComparison.OrdinalIgnoreCase);
    if (same && old!.AppliedRevision == layer.Revision)
      return;
    var state = new BakeStateFile
    {
      AppliedId = layer.Id,
      AppliedRevision = layer.Revision,
      LoadedAt = BakeStateFile.Now(),
      LoadedBy = who,
      PreviousId = same ? old!.PreviousId : old?.AppliedId ?? "",
      NextOperation = layer.Registry.NextOperation,
      IncomingId = old?.IncomingId ?? "",
    };
    try
    {
      state.Write(StatePath);
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
      BakedLog.Warn($"Baked placements: {BakedFiles.StateFileName} could not be written ({e.Message}).");
    }
  }

  // ------------------------------------------------------------------------------------------------ changing the applied layer

  /// <summary>
  /// Makes <paramref name="layer"/> the layer the world's files say is applied: a kept copy, then the atomic write of placements.bcp, then the state file.
  /// Nothing is written until the folder is known to be writable; a failure is returned in words and nothing has changed on disk that matters (a kept copy
  /// may have been written, which is harmless). The caller makes the layer current (BakedLayerStore.Set) afterwards. Used by load, undo and drop.
  /// </summary>
  public static bool Install(BakedLayer layer, string reason, string who, out string error, string incomingId = "")
  {
    error = "";
    if (!ownsWorld || layerPath == null)
    {
      error = "this machine does not run the world, so it does not own the layer file";
      return false;
    }
    try
    {
      Directory.CreateDirectory(BakeFolder);
      var old = BakeStateFile.TryRead(StatePath, out _);
      var current = BakedLayerStore.Current;
      // The layer being replaced stays in the kept folder (the invariant), then the new one is kept, then it is put in place.
      if (current != null)
        EnsureKept(current);
      BakedFiles.WriteAtomic(Path.Combine(BakeFolder, BakedFiles.KeptName(layer.Revision, layer.Id)), layer.Bytes, layer.Length);
      BakedFiles.WriteAtomic(layerPath, layer.Bytes, layer.Length);
      var state = new BakeStateFile
      {
        AppliedId = layer.Id,
        AppliedRevision = layer.Revision,
        LoadedAt = BakeStateFile.Now(),
        LoadedBy = who,
        PreviousId = current != null && !string.Equals(current.Id, layer.Id, StringComparison.OrdinalIgnoreCase) ? current.Id : old?.PreviousId ?? "",
        NextOperation = layer.Registry.NextOperation,
        IncomingId = incomingId.Length > 0 ? incomingId : old?.IncomingId ?? "",
      };
      state.Write(StatePath);
      Prune(BakedFiles.Id8(layer.Id), BakedFiles.Id8(state.PreviousId));
      BakedLog.Info($"Baked placements: {reason}: layer revision {layer.Revision} ({layer.Length:N0} bytes) is applied.");
      return true;
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
    {
      error = e.Message;
      return false;
    }
  }

  /// <summary>As above, for bytes (not parsed here): used by tools that only have the file.</summary>
  public static bool Install(byte[] layerBytes, string reason, out string error)
  {
    try
    {
      var layer = BakedLayer.Read(layerBytes, layerBytes.Length, ZoneRange.Format);
      return Install(layer, reason, "server", out error);
    }
    catch (BakedFormatException e)
    {
      error = e.Message;
      return false;
    }
  }

  /// <summary>
  /// 'drop world': the layer file moves to bake/dropped-&lt;id8&gt;.bcp, the state forgets it; the caller then clears the store. False, and why, when the
  /// folder cannot be written.
  /// </summary>
  public static bool Remove(BakedLayer layer, string who, out string movedTo, out string error)
  {
    movedTo = "";
    error = "";
    if (!ownsWorld || layerPath == null)
    {
      error = "this machine does not run the world, so it does not own the layer file";
      return false;
    }
    try
    {
      Directory.CreateDirectory(BakeFolder);
      EnsureKept(layer);
      movedTo = Path.Combine(BakeFolder, $"dropped-{BakedFiles.Id8(layer.Id)}.bcp");
      BakedFiles.WriteAtomic(movedTo, layer.Bytes, layer.Length);
      if (File.Exists(layerPath))
        File.Delete(layerPath);
      var old = BakeStateFile.TryRead(StatePath, out _);
      new BakeStateFile { AppliedId = "", AppliedRevision = 0, LoadedAt = BakeStateFile.Now(), LoadedBy = who, PreviousId = layer.Id, NextOperation = layer.Registry.NextOperation, IncomingId = old?.IncomingId ?? "" }.Write(StatePath);
      return true;
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
      error = e.Message;
      return false;
    }
  }

  // For the offline suite: forget a world without touching the store's subscribers.
  internal static void ResetForTests()
  {
    worldDir = null;
    layerPath = null;
    ownsWorld = false;
    Problem = "";
    ZonesOutsideWorld = 0;
  }

  // For the offline suite: start a host world at a folder, with no game (WorldConfigStore is not asked). It is the real world start (StartHost) without the publishing.
  internal static BakedLayer? BeginHostAt(string worldFolder, bool isNewWorld, string templatesFolder)
  {
    ResetForTests();
    return StartHost(worldFolder, isNewWorld, templatesFolder);
  }
}

// The operations a load puts in the registry. Pure.
internal static class BakeOperations
{
  // The registry's entry of a load: the compiler's records it adds and the ones it replaces.
  public static OperationInfo LoadOperation(int number, long incoming, long replaced, string who, long unixTime) =>
    new((ushort)number, OperationKind.Load, OperationState.InLayer, unixTime, who, 0f, 0f, 0f, 0f, 0f,
      (uint)Math.Min(incoming, uint.MaxValue), (uint)Math.Min(replaced, uint.MaxValue), 0, BetterBakesModule.ModVersion);

  public static OperationInfo DropOperation(int number, long removed, string who, long unixTime) =>
    new((ushort)number, OperationKind.Drop, OperationState.InLayer, unixTime, who, 0f, 0f, 0f, 0f, 0f, 0, (uint)Math.Min(removed, uint.MaxValue), 0, BetterBakesModule.ModVersion);
}
