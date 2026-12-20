using System.Collections.Generic;
using System.Threading;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Vegetation.Core
{
    /// <summary>
    /// The clear brush's remembered circles (vegetation.json 'ClearedAreas') as one <see cref="IVegetationClearSource"/> in the Director's VegetationClear registry.
    /// The Director's single InsideClearArea postfix asks it, so a zone the game generates again leaves the brushed circles empty without this module building the game's
    /// private ClearArea type. <see cref="Covers"/> is the exact circle (distance to the centre &lt;= radius), not squares. The circles are read from an immutable snapshot
    /// (x, z, radius triples) that <see cref="Sync"/> swaps in, so <see cref="MayCoverZone"/> and <see cref="Covers"/> are allocation-free and safe on any thread.
    /// </summary>
    internal sealed class ClearBrushSource : VegetationClearSource
    {
        public const string SourceName = "vegetation clear brush";

        private static ClearBrushSource? current;
        private float[] circles = new float[0];

        public override string Name => SourceName;

        /// <summary>Whether a source is registered (for tests and the status line).</summary>
        internal static bool IsRegistered => current != null;

        /// <summary>The circles currently handed to the Director.</summary>
        internal static int CircleCount => current == null ? 0 : Volatile.Read(ref current.circles).Length / 3;

        public override bool MayCoverZone(int zx, int zz)
        {
            float[] c = Volatile.Read(ref circles);
            float zoneX = zx * 64f, zoneZ = zz * 64f;
            for (int i = 0; i + 2 < c.Length; i += 3)
                if (ClearedAreaTiles.ReachesZone(c[i], c[i + 1], c[i + 2], zoneX, zoneZ)) return true;
            return false;
        }

        public override bool Covers(float wx, float wz)
        {
            float[] c = Volatile.Read(ref circles);
            for (int i = 0; i + 2 < c.Length; i += 3)
            {
                float dx = wx - c[i], dz = wz - c[i + 1], r = c[i + 2];
                if (dx * dx + dz * dz <= r * r) return true;
            }
            return false;
        }

        /// <summary>
        /// Brings the registry in line with the current <see cref="VegetationState.Config"/>: registered while there are circles (and the world is not one BC10 generates),
        /// unregistered when there are none. Main thread. Call after the settings are loaded, after the brush remembers a circle and after the circles are forgotten.
        /// </summary>
        internal static void Sync()
        {
            List<ClearedArea>? list = VegetationState.Config?.ClearedAreas;
            if (VegetationState.LegacyWorld || list == null || list.Count == 0) { Remove(); return; }

            var snapshot = new float[list.Count * 3];
            for (int i = 0; i < list.Count; i++)
            {
                snapshot[i * 3] = list[i].x;
                snapshot[i * 3 + 1] = list[i].z;
                snapshot[i * 3 + 2] = list[i].radius;
            }
            if (current == null)
            {
                var src = new ClearBrushSource();
                Volatile.Write(ref src.circles, snapshot);
                current = src;
                VegetationClear.Register(src);
            }
            else Volatile.Write(ref current.circles, snapshot);
            VegetationClear.Changed(current, null);
        }

        /// <summary>Takes the source out of the registry (world unload, no circles left).</summary>
        internal static void Remove()
        {
            ClearBrushSource? src = current;
            if (src == null) return;
            current = null;
            VegetationClear.Unregister(src);
            VegetationClear.Changed(src, null);
        }
    }
}
