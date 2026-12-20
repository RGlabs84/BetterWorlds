using System;
using System.Threading;

namespace BetterWorlds.Lakes.Rivers
{
    /// <summary>
    /// Switch for the river carve on the current thread. The planner, the stream bake, the lake shapes and the Studio's checks read the NATURAL ground (what the
    /// world generates without any river) inside <c>using (RiverCarve.Suppress())</c>; the <c>GetBiomeHeight</c> postfix then returns the height untouched.
    /// A [ThreadStatic] counter: it only affects the thread that took it, so the heightmap builder's workers keep carving while a harness thread reads natural ground.
    /// </summary>
    internal static class RiverCarve
    {
        [ThreadStatic] private static int depth;

        /// <summary>True while this thread holds a <see cref="Suppress"/> scope.</summary>
        internal static bool Suppressed => depth > 0;

        /// <summary>Suppresses the carve on this thread until the scope is disposed (nests). Dispose it on the same thread.</summary>
        public static Scope Suppress()
        {
            depth++;
            return new Scope(Thread.CurrentThread.ManagedThreadId);
        }

        public readonly struct Scope : IDisposable
        {
            private readonly int thread;
            internal Scope(int thread) { this.thread = thread; }

            public void Dispose()
            {
                if (thread == Thread.CurrentThread.ManagedThreadId && depth > 0) depth--;
            }
        }
    }

    /// <summary>
    /// The proof line of the carve ("a silent success and a silent no-op look the same"): the first time the postfix lowers a height it parks the fact here (worker
    /// threads must not log), and the module's Update prints it from the main thread.
    /// </summary>
    internal static class CarveProof
    {
        private static int taken;
        private static volatile string? pending;
        private static int logged;

        /// <summary>Called from the worker threads; cheap after the first call.</summary>
        internal static void First(float x, float z, float delta, RiverSet set)
        {
            if (Interlocked.Exchange(ref taken, 1) != 0) return;
            string id = "?";
            try { if (set.TryNearest(x, z, 400f, out RiverHit hit)) id = hit.River.Id; } catch (Exception) { /* the id is cosmetic */ }
            pending = $"river carve: first height changed at ({x:0}, {z:0}) by {delta:0.0} m (river '{id}')";
        }

        /// <summary>Main thread: the line to log, once, or null.</summary>
        internal static string? Take()
        {
            string? p = pending;
            if (p == null || Interlocked.Exchange(ref logged, 1) != 0) return null;
            return p;
        }

        internal static void Reset()
        {
            Interlocked.Exchange(ref taken, 0);
            Interlocked.Exchange(ref logged, 0);
            pending = null;
        }
    }
}
