// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Lakes.Rivers;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// Plans streams that need the ground (Tarn's steepest-descent walk from a lake's outlet, up to about 24,000 generator samples; an authored stream with no bedY, drawn on the ground)
    /// on a worker thread, where Tarn did it on the main thread ("not measured"). One background thread, jobs in order; results are delivered on the main thread by <see cref="Pump"/>.
    /// Also runs the planner for <c>bw_water bake</c>. The ground is the natural generator ground with the river carve suppressed (<see cref="ShapeService.GroundSource"/>).
    /// </summary>
    internal static class StreamPlanService
    {
        public sealed class Job
        {
            public string Key = "";
            public long Stamp;
            public Func<Func<float, float, float>, CancellationToken, StreamPlan?> Work = (g, t) => null;
            public Action<StreamPlan>? Done;
            public StreamPlan? Result;
            public int Generation;
        }

        private static readonly object Gate = new object();
        private static readonly Queue<Job> Queue = new Queue<Job>();
        private static readonly ConcurrentQueue<Job> Finished = new ConcurrentQueue<Job>();
        private static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        private static Thread? worker;
        private static volatile bool stopping;
        private static int generation;
        private static CancellationTokenSource cts = new CancellationTokenSource();
        private static readonly HashSet<string> Pending = new HashSet<string>();

        /// <summary>Raised on the main thread when a plan is ready: the job's key and stamp, and the plan.</summary>
        public static event Action<string, long, StreamPlan>? Planned;

        public static bool IsPending(string key) { lock (Gate) return Pending.Contains(key); }

        /// <summary>Queues a job unless one with the same key is already waiting or running.</summary>
        public static bool Request(Job job)
        {
            lock (Gate)
            {
                if (!Pending.Add(job.Key)) return false;
                job.Generation = Volatile.Read(ref generation);
                Queue.Enqueue(job);
                if (worker == null)
                {
                    worker = new Thread(Loop) { IsBackground = true, Name = "BetterLakes.Plan", Priority = ThreadPriority.BelowNormal };
                    worker.Start();
                }
            }
            Wake.Set();
            return true;
        }

        public static void Pump()
        {
            int n = 0;
            while (n++ < 4 && Finished.TryDequeue(out Job? j))
            {
                lock (Gate) Pending.Remove(j.Key);
                if (j.Generation != Volatile.Read(ref generation) || j.Result == null) continue;
                try
                {
                    j.Done?.Invoke(j.Result);
                    Planned?.Invoke(j.Key, j.Stamp, j.Result);
                }
                catch (Exception ex) { Log.Warn($"a stream plan listener failed: {ex.Message}"); }
            }
        }

        public static void Clear()
        {
            Thread? w;
            lock (Gate)
            {
                Interlocked.Increment(ref generation);
                cts.Cancel();
                Queue.Clear();
                Pending.Clear();
                stopping = true;
                w = worker;
                worker = null;
            }
            Wake.Set();
            if (w != null) { try { w.Join(3000); } catch (Exception) { /* background thread */ } }
            while (Finished.TryDequeue(out _)) { }
            lock (Gate) { cts = new CancellationTokenSource(); stopping = false; }
        }

        private static void Loop()
        {
            while (!stopping)
            {
                Job? job = null;
                CancellationToken token;
                lock (Gate)
                {
                    if (Queue.Count > 0) job = Queue.Dequeue();
                    token = cts.Token;
                }
                if (job == null) { Wake.WaitOne(500); continue; }
                try
                {
                    Func<float, float, float>? ground = ShapeService.GroundSource();
                    if (ground == null) throw new InvalidOperationException("no world generator");
                    using (RiverCarve.Suppress()) job.Result = job.Work(ground, token);
                }
                catch (OperationCanceledException) { job.Result = null; }
                catch (Exception ex)
                {
                    Log.Warn($"stream plan '{job.Key}' failed: {ex.Message}");
                    job.Result = null;
                }
                Finished.Enqueue(job);
            }
        }
    }
}
