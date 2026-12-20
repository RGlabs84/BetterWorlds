using System;

namespace BetterWorlds.Oceans.Core
{
    public static class FlotsamMath
    {
        public static float GatherWeight(in FieldSample sample, float maxSpeed, float minDepth)
        {
            if (sample.Depth <= minDepth) return 0f;
            if (maxSpeed <= 0f) return 0f;

            float slack = 1f - Clamp01(sample.Speed / maxSpeed);
            return slack * slack;
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }
}
