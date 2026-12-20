// New for BetterWorlds (P2: delivery over the Director's map back channel; design 3.4). Replaces Better Continents' BakedTransfer, BakedCache and BakedPatch.

using System;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Bakes;

/// <summary>What a push of the layer to the connected players did (a view of the Director's WorldDataPushResult).</summary>
internal sealed class BakedPushResult
{
  public bool Available;
  public string Note = "";
  public int Version;
  public int Queued;
  public IReadOnlyList<string> SkippedMissingModule = Array.Empty<string>();
  public IReadOnlyList<string> NotReady = Array.Empty<string>();
}

// The layer reaches the players as one world blob (kind "bake-layer", SHA-256, cached on the client, resumed after a drop, queued, with the progress overlay):
// at join by the Director's profile, and during play by WorldDataPush (a data-only update). This class registers the blob, tells the Director when the
// layer changed, and on a client reads what arrived and swaps the snapshot between frames.
internal static class BakedDelivery
{
  public const string BlobName = BakedFiles.LayerFileName;
  public const string BlobKind = "bake-layer";

  private static bool subscribed;

  // ---- server / host ---------------------------------------------------------------------------------------------------------------

  /// <summary>The world began: on the machine that runs it, registers the layer as a world blob (when there is one); on a client nothing.</summary>
  public static void OnWorldBegun()
  {
    if (!BakedStorage.OwnsWorld)
      return;
    if (!subscribed)
    {
      subscribed = true;
      BakedLayerStore.Changed += OnLayerChanged;
    }
    SyncBlob();
  }

  public static void OnWorldEnded()
  {
    ClearPending();
  }

  // The layer was swapped: the blob follows it (registered, re-hashed, or taken away).
  private static void OnLayerChanged(BakedLayer? old, BakedLayer? next, ZoneKey[]? changed)
  {
    if (!BakedStorage.OwnsWorld)
      return;
    SyncBlob();
  }

  private static void SyncBlob()
  {
    var layer = BakedLayerStore.Current;
    if (layer == null)
    {
      WorldConfigStore.UnregisterWorldBlob(BlobName);
      return;
    }
    // The producer runs when a client joins: it hands over the bytes of whatever layer is current then. Registering again replaces the entry (so the next hash is of the new layer)
    // without InvalidateWorldBlob, which would log "frozen for the session" for a layer that WorldDataPush is about to send to the connected players.
    WorldConfigStore.RegisterWorldBlob(BlobName, ProduceBytes, affectsWorldgen: true, kind: BlobKind);
  }

  internal static byte[] ProduceBytes()
  {
    var layer = BakedLayerStore.Current;
    if (layer == null)
      return Array.Empty<byte>();
    if (layer.Bytes.Length == layer.Length)
      return layer.Bytes;
    var copy = new byte[layer.Length];
    Buffer.BlockCopy(layer.Bytes, 0, copy, 0, layer.Length);
    return copy;
  }

  /// <summary>Server/host: sends the layer that is current to every joined BetterWorlds client that has the plugin (a data-only update).</summary>
  public static BakedPushResult PushToPlayers() => DirectorFacades.Push(BlobName);

  /// <summary>Whether every player a push was queued for has answered, left or been given up on.</summary>
  public static bool Acked(int version, out IReadOnlyList<string> waiting) => DirectorFacades.IsAcked(version, out waiting);

  // ---- remote client ---------------------------------------------------------------------------------------------------------------

  /// <summary>Client: the server's copy of the layer (WorldConfigStore.ReadBytes) read and checked, or null with the reason ("" when the server has none).</summary>
  public static BakedLayer? ReadClientCopy(out string error)
  {
    error = "";
    var bytes = WorldConfigStore.ReadBytes(BlobName);
    if (bytes == null || bytes.Length == 0)
      return null;
    try
    {
      BakedLayer.GroundBudgetBytes = BakedSettings.GroundBudgetBytes;
      return BakedLayer.Read(bytes, bytes.Length, ZoneRange.Format);
    }
    catch (BakedFormatException e)
    {
      error = "it is not a layer this version can read: " + e.Message;
      return null;
    }
  }

  private sealed class Pending
  {
    public BakedLayer? Layer;
    public string Error = "";
  }

  private static Pending? ready;
  private static int readsRunning;
  private static bool rereadAsked;

  /// <summary>
  /// An updated blob was installed (a rebake pushed to this client) or the layer file changed on disk. On the machine that runs the world a changed file is
  /// only reported (a layer is applied by 'bw_bake load', never by a file appearing). On a client the new layer is read and checked on a worker and swapped
  /// by <see cref="Frame"/> between frames; the changed zones are rebuilt in the background by the manager.
  /// </summary>
  public static void OnExternalFileChanged(string name)
  {
    if (!string.Equals(name, BlobName, StringComparison.OrdinalIgnoreCase))
      return;
    if (BakedStorage.OwnsWorld)
    {
      HostFileChanged();
      return;
    }
    if (!WorldConfigStore.InWorld)
      return;
    if (Interlocked.CompareExchange(ref readsRunning, 1, 0) != 0)
    {
      // A read is under way: it will read the file again when it ends, so the newest bytes win.
      rereadAsked = true;
      return;
    }
    StartRead();
  }

  private static void StartRead()
  {
    ThreadPool.QueueUserWorkItem(_ =>
    {
      var result = new Pending();
      try
      {
        result.Layer = ReadClientCopy(out result.Error);
      }
      catch (Exception e)
      {
        result.Error = e.GetBaseException().Message;
      }
      Volatile.Write(ref ready, result);
      Interlocked.Exchange(ref readsRunning, 0);
    });
  }

  private static void ClearPending()
  {
    Volatile.Write(ref ready, null);
    rereadAsked = false;
  }

  // Host: placements.bcp in the world folder is not the layer that is applied (a launcher copied a new compile in). Said once per change.
  private static string reportedHostChange = "";

  private static void HostFileChanged()
  {
    var layer = BakedLayerStore.Current;
    string? path = BakedStorage.LayerPath;
    if (path == null || !System.IO.File.Exists(path))
      return;
    if (layer != null && BakedFiles.SameAs(path, layer))
      return;
    string stamp = path + "|" + System.IO.File.GetLastWriteTimeUtc(path).Ticks;
    if (stamp == reportedHostChange)
      return;
    reportedHostChange = stamp;
    BakedLog.Warn("Baked placements: placements.bcp in this world's folder was replaced while the world is running. It is not applied by itself: " +
                  "'bw_bake load' (a dry run) shows what it would do, 'bw_bake load confirm' applies it. Until then the world keeps the layer it has.");
  }

  /// <summary>Main thread, once a frame: swaps in a client copy that a worker finished reading.</summary>
  public static void Frame()
  {
    var done = Volatile.Read(ref ready);
    if (done == null)
      return;
    Volatile.Write(ref ready, null);
    if (rereadAsked && Interlocked.CompareExchange(ref readsRunning, 1, 0) == 0)
    {
      rereadAsked = false;
      StartRead();
      return;
    }
    if (!WorldConfigStore.InWorld || BakedStorage.OwnsWorld)
      return;
    if (done.Layer == null)
    {
      if (done.Error.Length > 0)
        BakedLog.Error("Baked placements: the layer the server pushed could not be read (" + done.Error + "). This client keeps the layer it has.");
      else
        BakedLog.Warn("Baked placements: the server pushed an empty layer; this client keeps the layer it has.");
      return;
    }
    SwapTo(done.Layer);
  }

  // Makes a client's new layer current and tells the terrain about the zones whose ground or paint changed.
  internal static void SwapTo(BakedLayer next)
  {
    var old = BakedLayerStore.Current;
    if (old != null && string.Equals(old.Id, next.Id, StringComparison.Ordinal))
      return;
    var changed = BakedLayerDiff.ChangedZones(old, next);
    BakedLayerStore.Set(next, changed);
    try
    {
      // The terrain of the zones whose ground or paint changed is built again by the parts that hear the store (BakedGround, BakedPaint); here they are only counted for the log.
      var ground = BakedLayerDiff.GroundZones(old, next, changed);
      var paint = BakedLayerDiff.PaintZones(old, next, changed);
      BakedLog.Info($"Baked placements: layer revision {next.Revision} ({next.Placements:N0} records) is current; " +
                    (ground.Count == 0 && paint.Count == 0 ? "no ground or paint changed." : $"{ground.Count:N0} zones changed their ground, {paint.Count:N0} their paint: the loaded terrain there is built again."));
    }
    catch (Exception e)
    {
      BakedLog.Warn("Baked placements: comparing the ground of the new layer failed (" + e.GetBaseException().Message + ").");
    }
  }
}
