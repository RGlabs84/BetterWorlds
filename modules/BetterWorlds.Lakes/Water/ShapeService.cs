// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Lakes.Rivers;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>What <see cref="ShapeService.Status"/> says about a lake's shape.</summary>
    internal enum ShapeState : byte { None, Queued, Running, Ready, Failed }

    /// <summary>
    /// Makes lake shapes on worker threads (Tarn made them a few rows a frame on the main thread, and kept every one for the session). A shape is the sampled ground over a
    /// lake's box and its flood (<see cref="LakeShape"/>); shaping the biggest allowed lake is 1.8 million generator samples, seconds of work, which must never block a frame.
    ///
    /// Two worker threads (below normal priority) take jobs nearest-first. Results are delivered on the main thread by <see cref="Pump"/>. Every job reads the natural ground
    /// from <see cref="GroundSource"/> (the world generator with the river carve suppressed) and the lake's immutable <see cref="LakeShapeSpec"/>, never a live object. The whole
    /// service is reset by <see cref="Clear"/> when the world unloads: running jobs are cancelled between rows and their results dropped.
    /// </summary>
    internal static class ShapeService
    {
        /// <summary>Returns the natural-ground function of the live world generator (thread-safe), or null when there is no world. Set by the runtime; the harness sets a synthetic one.</summary>
        public static Func<Func<float, float, float>?> GroundSource = () => null;

        /// <summary>A shape finished (main thread, from <see cref="Pump"/>): the lake id and the shape.</summary>
        public static event Action<string, LakeShape>? Ready;

        /// <summary>A shape could not be made (main thread): the lake id and why.</summary>
        public static event Action<string, string>? Failed;

        private sealed class Entry
        {
            public string Id = "";
            public long Key;
            public LakeShapeSpec Spec;
            public volatile LakeShape? Shape;
            public volatile string? Error;
            public volatile int State;                      // ShapeState
            public float Priority;
            public int Generation;
            public ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public bool WantHeights;                        // a re-sample job after the heights were released
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>();
        private static readonly List<Entry> Queue = new List<Entry>();
        private static readonly ConcurrentQueue<Entry> Finished = new ConcurrentQueue<Entry>();
        private static Thread[]? workers;
        private static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        private static volatile bool stopping;
        private static int generation;
        private static CancellationTokenSource cts = new CancellationTokenSource();
        private static int workerCount = 2;

        /// <summary>Test hook: how many worker threads to start (1 to 4).</summary>
        public static int Workers { get => workerCount; set => workerCount = Math.Max(1, Math.Min(4, value)); }

        /// <summary>A shape stays valid while the lake's level is within this many metres of the level it was flooded at (Tarn's rule: the drain reshapes a lake a metre away).</summary>
        public const float LevelTolerance = 1f;

        private static bool Fresh(Entry e, WaterLake l, in LakeShapeSpec spec)
        {
            LakeShape? s = e.Shape;
            return s != null && e.Key == spec.Key() && Math.Abs(s.FloodLevel - l.Level) <= LevelTolerance;
        }

        // ------------------------------------------------------------------ queries

        /// <summary>The lake's shape when it is ready and still valid for the lake, else null. The first call for a lake (or after it changed) queues the job; never blocks.</summary>
        public static LakeShape? TryGet(WaterLake l, float priority = 0f)
        {
            LakeShapeSpec spec = l.Spec();
            lock (Gate)
            {
                Entries.TryGetValue(l.Id, out Entry? e);
                if (e != null && Fresh(e, l, spec)) return e.Shape;
                if (e != null && (e.State == (int)ShapeState.Queued || e.State == (int)ShapeState.Running) && e.Key == spec.Key() && Math.Abs(e.Spec.Level - l.Level) <= LevelTolerance)
                {
                    if (priority < e.Priority) e.Priority = priority;
                    return null;
                }
                if (e != null && e.State == (int)ShapeState.Failed && e.Key == spec.Key() && Math.Abs(e.Spec.Level - l.Level) <= LevelTolerance) return null;     // failed for these inputs: not retried until they change
                Enqueue(l.Id, spec, priority, e);
                return null;
            }
        }

        /// <summary>Where the lake's shape is: queued, running, ready or failed (for the Studio line and the log).</summary>
        public static ShapeState Status(WaterLake l, out string? error)
        {
            LakeShapeSpec spec = l.Spec();
            lock (Gate)
            {
                error = null;
                if (!Entries.TryGetValue(l.Id, out Entry? e)) return ShapeState.None;
                error = e.Error;
                if (e.State == (int)ShapeState.Ready && !Fresh(e, l, spec)) return ShapeState.None;
                return (ShapeState)e.State;
            }
        }

        /// <summary>The shape that was last made for a lake whatever its level or settings now are (a stale shape is better than none for a display), or null.</summary>
        public static LakeShape? Latest(string id)
        {
            lock (Gate) return Entries.TryGetValue(id, out Entry? e) ? e.Shape : null;
        }

        /// <summary>
        /// The shape, now: ready, or waited for, or made on the calling thread. For <c>PlaceVegetation</c>, which cannot wait a frame (a zone must be generated with the beds
        /// cleared). Logs when it took over 20 ms. Returns null only when there is no world or the job was cancelled.
        /// </summary>
        public static LakeShape? GetBlocking(WaterLake l, int timeoutMs)
        {
            LakeShapeSpec spec = l.Spec();
            Entry? e;
            lock (Gate)
            {
                Entries.TryGetValue(l.Id, out e);
                if (e != null && Fresh(e, l, spec)) return e.Shape;
                if (e == null || e.Key != spec.Key() || Math.Abs(e.Spec.Level - l.Level) > LevelTolerance || e.State == (int)ShapeState.Failed) e = Enqueue(l.Id, spec, -1f, e);
                else e.Priority = -1f;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (e.State == (int)ShapeState.Running || e.State == (int)ShapeState.Queued)
            {
                if (e.Done.Wait(Math.Max(1, timeoutMs)) && e.Shape != null) { Slow(l, sw, "waited for its job"); return e.Shape; }
            }
            else if (e.Shape != null) return e.Shape;
            // not done in time (or no workers): make it here
            Func<float, float, float>? ground = SafeGround();
            if (ground == null) return null;
            LakeShape? made;
            try
            {
                using (RiverCarve.Suppress()) made = LakeShape.Compute(spec, ground, CancellationToken.None);
            }
            catch (Exception ex)
            {
                lock (Gate) { e.Error = ex.Message; e.State = (int)ShapeState.Failed; }
                Log.Warn($"lake '{l.Id}': the shape could not be made: {ex.Message}");
                return null;
            }
            lock (Gate)
            {
                if (Entries.TryGetValue(l.Id, out Entry? cur) && cur == e) { e.Shape = made; e.State = (int)ShapeState.Ready; e.Error = null; e.Done.Set(); }
            }
            Slow(l, sw, "shaped on the spot");
            return made;
        }

        private static void Slow(WaterLake l, System.Diagnostics.Stopwatch sw, string how)
        {
            if (sw.Elapsed.TotalMilliseconds > 20.0) Log.Info($"lake beds: lake '{l.Id}' {how} for zone generation in {sw.Elapsed.TotalMilliseconds:0} ms");
        }

        /// <summary>Makes sure the sampled ground of a ready shape is there (the heights are released when a lake is far from everyone). True when it is; otherwise a re-sample job is queued.</summary>
        public static bool EnsureHeights(WaterLake l, float priority = 0f)
        {
            lock (Gate)
            {
                if (!Entries.TryGetValue(l.Id, out Entry? e) || e.Shape == null) return false;
                if (e.Shape.HasHeights) return true;
                if (e.State == (int)ShapeState.Running || e.State == (int)ShapeState.Queued) return false;
                e.WantHeights = true;
                e.Priority = priority;
                e.State = (int)ShapeState.Queued;
                e.Done.Reset();
                Queue.Add(e);
                StartWorkers();
                Wake.Set();
                return false;
            }
        }

        /// <summary>Lets go of a shape's sampled ground (kept bitsets stay): the lake is not near anyone.</summary>
        public static void ReleaseHeights(string id)
        {
            lock (Gate)
            {
                if (Entries.TryGetValue(id, out Entry? e) && e.Shape != null && e.State == (int)ShapeState.Ready) e.Shape.ReleaseHeights();
            }
        }

        // ------------------------------------------------------------------ invalidation

        /// <summary>Forgets one lake's shape (its level, box or ground changed): cancels its job, rebuilt on the next <see cref="TryGet"/>.</summary>
        public static void Invalidate(string id)
        {
            lock (Gate)
            {
                if (Entries.TryGetValue(id, out Entry? e))
                {
                    Queue.Remove(e);
                    e.Generation = -1;                      // a job already running drops its result
                    Entries.Remove(id);
                    e.Done.Set();
                }
            }
        }

        /// <summary>Forgets every shape (the ground changed: a design edit applied) but keeps the workers.</summary>
        public static void InvalidateAll()
        {
            lock (Gate)
            {
                foreach (Entry e in Entries.Values) { e.Generation = -1; e.Done.Set(); }
                Entries.Clear();
                Queue.Clear();
            }
        }

        /// <summary>The world is being left: cancel everything, forget everything, stop the workers.</summary>
        public static void Clear()
        {
            Thread[]? w;
            lock (Gate)
            {
                Interlocked.Increment(ref generation);
                cts.Cancel();
                foreach (Entry e in Entries.Values) { e.Generation = -1; e.Done.Set(); }
                Entries.Clear();
                Queue.Clear();
                stopping = true;
                w = workers;
                workers = null;
            }
            Wake.Set();
            if (w != null) foreach (Thread t in w) { try { t.Join(3000); } catch (Exception) { /* a worker that does not end is background and dies with the process */ } }
            while (Finished.TryDequeue(out _)) { }
            lock (Gate)
            {
                cts = new CancellationTokenSource();
                stopping = false;
            }
        }

        // ------------------------------------------------------------------ main thread

        /// <summary>Main thread, every frame: delivers finished shapes to <see cref="Ready"/> / <see cref="Failed"/>.</summary>
        public static void Pump()
        {
            int n = 0;
            while (n++ < 8 && Finished.TryDequeue(out Entry? e))
            {
                if (e.Generation != Volatile.Read(ref generation)) continue;
                LakeShape? s = e.Shape;
                try
                {
                    if (e.State == (int)ShapeState.Ready && s != null) Ready?.Invoke(e.Id, s);
                    else if (e.State == (int)ShapeState.Failed) Failed?.Invoke(e.Id, e.Error ?? "unknown");
                }
                catch (Exception ex) { Log.Warn($"a lake shape listener failed: {ex.Message}"); }
            }
        }

        /// <summary>How many jobs are queued or running.</summary>
        public static int Pending
        {
            get
            {
                lock (Gate)
                {
                    int n = 0;
                    foreach (Entry e in Entries.Values) if (e.State == (int)ShapeState.Queued || e.State == (int)ShapeState.Running) n++;
                    return n;
                }
            }
        }

        public static int Count { get { lock (Gate) return Entries.Count; } }

        // ------------------------------------------------------------------ workers

        private static Entry Enqueue(string id, in LakeShapeSpec spec, float priority, Entry? old)
        {
            // a job for a changed lake replaces the old entry: a running old job drops its result when it finishes
            if (old != null) { Queue.Remove(old); old.Generation = -1; old.Done.Set(); }
            var e = new Entry { Id = id, Key = spec.Key(), Spec = spec, Priority = priority, Generation = Volatile.Read(ref generation), State = (int)ShapeState.Queued };
            Entries[id] = e;
            Queue.Add(e);
            StartWorkers();
            Wake.Set();
            return e;
        }

        private static void StartWorkers()
        {
            if (workers != null) return;
            var w = new Thread[workerCount];
            for (int i = 0; i < w.Length; i++)
            {
                w[i] = new Thread(WorkerLoop) { IsBackground = true, Name = "BetterLakes.Shape" + i, Priority = ThreadPriority.BelowNormal };
                w[i].Start();
            }
            workers = w;
        }

        private static Func<float, float, float>? SafeGround()
        {
            try { return GroundSource(); }
            catch (Exception) { return null; }
        }

        private static void WorkerLoop()
        {
            while (!stopping)
            {
                Entry? job = null;
                CancellationToken token;
                lock (Gate)
                {
                    int best = -1;
                    float bp = float.MaxValue;
                    for (int i = 0; i < Queue.Count; i++)
                        if (Queue[i].Priority < bp) { bp = Queue[i].Priority; best = i; }
                    if (best >= 0)
                    {
                        job = Queue[best];
                        Queue.RemoveAt(best);
                        job.State = (int)ShapeState.Running;
                    }
                    token = cts.Token;
                }
                if (job == null) { Wake.WaitOne(500); continue; }
                Run(job, token);
                lock (Gate) { if (Queue.Count > 0) Wake.Set(); }
            }
        }

        private static void Run(Entry job, CancellationToken token)
        {
            try
            {
                Func<float, float, float>? ground = SafeGround();
                if (ground == null) throw new InvalidOperationException("no world generator");
                LakeShape shape;
                bool resample = job.WantHeights && job.Shape != null;
                using (RiverCarve.Suppress())
                {
                    if (resample)
                    {
                        shape = job.Shape!;
                        shape.Sample(ground, token);
                    }
                    else shape = LakeShape.Compute(job.Spec, ground, token);
                }
                lock (Gate)
                {
                    if (job.Generation < 0 || job.Generation != Volatile.Read(ref generation)) return;     // cancelled or replaced while running
                    job.Shape = shape;
                    job.WantHeights = false;
                    job.Error = null;
                    job.State = (int)ShapeState.Ready;
                    job.Done.Set();
                }
                if (!resample) Finished.Enqueue(job);
            }
            catch (OperationCanceledException)
            {
                lock (Gate) { job.Done.Set(); }
            }
            catch (Exception ex)
            {
                lock (Gate)
                {
                    if (job.Generation < 0 || job.Generation != Volatile.Read(ref generation)) return;
                    job.Error = ex.Message;
                    job.State = (int)ShapeState.Failed;
                    job.Done.Set();
                }
                Finished.Enqueue(job);
            }
        }
    }
}
