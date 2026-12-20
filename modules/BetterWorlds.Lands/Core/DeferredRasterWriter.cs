using System;
using System.Threading;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Saves one raster file (heightmap.png, biomemap.png, terrain_delta.png) after a brush stroke, without stalling the game and without writing a
/// multi-megabyte PNG on every stroke tick:
///   1. the brush publishes its edits to the game IMMEDIATELY (the immutable snapshot), so the ground changes under the cursor;
///   2. <see cref="Edited"/> remembers "this file is behind" together with the world area that changed;
///   3. once no stroke is active and the last edit is <see cref="IdleSeconds"/> old, the PNG is encoded on a thread-pool thread from the
///      immutable snapshot (so the encoder reads data nobody changes);
///   4. back on the main thread the bytes are written through <see cref="WorldConfigStore"/> (which also pushes to clients) and the edit is announced to
///      design mode with the accumulated area (<see cref="LandsDesign.Changed"/>).
/// A refused write (worldgen still frozen, disk error) is retried; the area keeps accumulating meanwhile. Main thread only, except the encode itself.
/// </summary>
internal sealed class DeferredRasterWriter
{
    public const float IdleSeconds = 0.8f;
    private const float RetrySeconds = 6f;

    public readonly string FileName;

    private Func<Func<byte[]>>? prepare;      // runs on the main thread when an encode starts: freezes the data (a copy or an immutable snapshot) and returns the pure encoder
    private bool dirty;
    private float lastEdit;
    private WorldRect? area;
    private bool whole;

    private volatile bool encoding;
    private volatile bool completed;
    private int generation;                   // bumped by Reset: an encode that was in flight across a world change must not write into the new world
    private byte[]? result;
    private Exception? failure;
    private WorldRect? flightArea;
    private bool flightWhole;
    private float retryAt;
    private string? companionFile;            // a small second file that must be on disk before the raster (altbiomemap.txt beside altbiomemap.png)
    private byte[]? companionBytes;

    public string LastError { get; private set; } = "";
    public string LastSaved { get; private set; } = "";

    public DeferredRasterWriter(string fileName) { FileName = fileName; }

    /// <summary>Edits are waiting to be written or announced (also while the encode runs).</summary>
    public bool HasPending => dirty || encoding || completed;

    /// <summary>The world area of the edits that are not announced yet (null with <see cref="PendingWhole"/> = everything).</summary>
    public WorldRect? PendingArea => flightWhole || whole ? null : WorldRect.Union(area, flightArea);
    public bool PendingWhole => whole || flightWhole;

    /// <param name="prepareEncode">Called on the main thread when the write starts; returns a function that encodes data nobody changes any more (the
    /// raster of a brush that keeps editing must be copied here, an immutable snapshot can be captured as it is).</param>
    public void Edited(Func<Func<byte[]>> prepareEncode, WorldRect? changedArea, bool changedWhole, float now)
    {
        prepare = prepareEncode;
        dirty = true;
        lastEdit = now;
        if (changedWhole) whole = true;
        else area = WorldRect.Union(area, changedArea);
    }

    /// <summary>
    /// A small file that goes with the raster and must be written first (the legend a new overlay colour needs): written, then announced together with the raster. Main thread.
    /// The newest bytes for a name win; it stays queued across a refused write.
    /// </summary>
    public void SetCompanion(string fileName, byte[] bytes)
    {
        companionFile = fileName;
        companionBytes = bytes;
    }

    /// <summary>Call every frame. <paramref name="strokeActive"/> postpones the write until the stroke ends.</summary>
    public void Pump(float now, bool strokeActive)
    {
        if (completed) FinishOnMainThread(now);
        if (encoding || completed || !dirty || strokeActive) return;
        if (now - lastEdit < IdleSeconds || now < retryAt) return;

        Func<Func<byte[]>>? prep = prepare;
        if (prep == null) { dirty = false; return; }
        Func<byte[]> job;
        try { job = prep(); }
        catch (Exception ex)
        {
            LastError = "could not prepare " + FileName + ": " + ex.Message;
            BetterWorldsDirector.Log?.LogError($"[BetterLands] {LastError}");
            retryAt = now + RetrySeconds;
            return;
        }
        flightArea = area; flightWhole = whole;
        area = null; whole = false; dirty = false;
        encoding = true;
        int gen = Volatile.Read(ref generation);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            byte[]? bytes = null; Exception? error = null;
            try { bytes = job(); }
            catch (Exception ex) { error = ex; }
            finally
            {
                if (gen == Volatile.Read(ref generation)) { result = bytes; failure = error; completed = true; }
                encoding = false;
            }
        });
    }

    private void FinishOnMainThread(float now)
    {
        completed = false;
        byte[]? bytes = result; result = null;
        Exception? ex = failure; failure = null;
        WorldRect? a = flightArea; bool w = flightWhole;
        flightArea = null; flightWhole = false;

        if (ex != null || bytes == null)
        {
            LastError = "could not encode " + FileName + ": " + (ex?.Message ?? "no data");
            BetterWorldsDirector.Log?.LogError($"[BetterLands] {LastError}");
            Requeue(a, w, now);
            return;
        }

        string? companion = companionFile;
        if (companion != null && companionBytes != null)
        {
            if (!WorldConfigStore.WriteBytes(companion, companionBytes))
            {
                LastError = $"{companion} was not written (the world's worldgen files are locked or the disk refused); will retry";
                Requeue(a, w, now);
                return;
            }
            BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {companion} saved ({companionBytes.Length} bytes).");
        }
        else companion = null;

        if (!WorldConfigStore.WriteBytes(FileName, bytes))
        {
            LastError = $"{FileName} was not written (the world's worldgen files are locked or the disk refused); will retry";
            Requeue(a, w, now);
            return;
        }

        if (companion != null) { companionFile = null; companionBytes = null; }       // both are on disk now (a refused raster write above retries the pair)
        LastError = "";
        LastSaved = $"{FileName} saved ({bytes.Length / 1024} KiB)";
        BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {LastSaved}.");
        LandsDesign.Changed(companion != null ? new[] { companion, FileName } : new[] { FileName }, w ? null : a);
    }

    private void Requeue(WorldRect? a, bool w, float now)
    {
        dirty = true;
        if (w) whole = true; else area = WorldRect.Union(area, a);
        retryAt = now + RetrySeconds;
    }

    /// <summary>
    /// World unload / quit: write what is pending right now (the world's folder is still active), without announcing it. Everything that can be pending is
    /// covered: edits that never started to encode (<c>dirty</c>), an encode still running (it is discarded by <see cref="Reset"/>, so the newest snapshot
    /// is encoded again here), and an encode that FINISHED but was not collected by <see cref="Pump"/> yet (its bytes are written as they are, unless newer
    /// edits arrived after it started, in which case the newest snapshot wins).
    /// </summary>
    public void FlushBlocking()
    {
        try
        {
            bool finished = completed;
            byte[]? ready = finished && failure == null ? result : null;
            byte[]? bytes = null;
            if (ready != null && !dirty)
            {
                bytes = ready;                                   // the finished encode IS the newest data
            }
            else if (dirty || encoding || finished)
            {
                Func<Func<byte[]>>? prep = prepare;              // the newest snapshot the brush handed over
                if (prep != null) bytes = prep()();
            }
            if (bytes != null)
            {
                if (companionFile != null && companionBytes != null) WorldConfigStore.WriteBytes(companionFile, companionBytes);
                if (WorldConfigStore.WriteBytes(FileName, bytes))
                    BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {FileName} saved on unload ({bytes.Length / 1024} KiB).");
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] Could not save {FileName} on unload: {ex.Message}");
        }
        finally
        {
            Reset();
        }
    }

    public void Reset()
    {
        prepare = null; dirty = false; area = null; whole = false;
        companionFile = null; companionBytes = null;
        flightArea = null; flightWhole = false; retryAt = 0f; LastError = "";
        completed = false; result = null; failure = null;
        Interlocked.Increment(ref generation);
    }
}
