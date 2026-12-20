// Portions derived from Undertow 1.0.3 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Oceans.Core
{
    public static class DriftForce
    {
        // The drift fades out towards the world's edge so it never fights the game's own push back. Both distances are measured from the
        // world's TOTAL radius (world radius + edge size; vanilla 10000 + 500 = 10500), with vanilla's offsets:
        //   * the game's push back (Ship.ApplyEdgeForce, Player.EdgeOfWorldKill) starts 80 m inside the total radius (vanilla 10420 = 10500 - 80;
        //     the edge patches move that constant to total - 80), so the drift is gone by then;
        //   * the fade starts 300 m inside it (10200 = 10500 - 300).
        public const float EdgeFadeStartInset = 300f;
        public const float EdgeFadeEndInset = 80f;

        /// <summary>The fade's start in a vanilla-sized world (10500 - 300). Kept for callers and tests of the vanilla values; use <see cref="EdgeFadeStartFor"/> for the loaded world.</summary>
        public const float EdgeFadeStart = 10200f;
        /// <summary>The fade's end in a vanilla-sized world (10500 - 80).</summary>
        public const float EdgeFadeEnd = 10420f;

        public static float EdgeFadeStartFor(float totalRadius) => totalRadius - EdgeFadeStartInset;
        public static float EdgeFadeEndFor(float totalRadius) => totalRadius - EdgeFadeEndInset;

        /// <summary>1 inside the fade's start, 0 from its end, linear between, for the loaded world (<c>WorldSize.Current.TotalRadius</c>, read once).</summary>
        public static float EdgeFade(float distanceFromCentre) => EdgeFade(distanceFromCentre, WorldSize.Current.TotalRadius);

        /// <summary>The same fade for a world with this total radius (world radius + edge size).</summary>
        public static float EdgeFade(float distanceFromCentre, float totalRadius)
        {
            float start = EdgeFadeStartFor(totalRadius), end = EdgeFadeEndFor(totalRadius);
            if (distanceFromCentre <= start) return 1f;
            if (distanceFromCentre >= end) return 0f;
            return 1f - (distanceFromCentre - start) / (end - start);
        }

        public static void Compute(
            float waterX, float waterZ,
            float hullAlongCurrent,
            float strength, float dt,
            float crewFactor, float edgeFade,
            out float dvx, out float dvz)
        {
            dvx = 0f;
            dvz = 0f;

            float waterSpeed = (float)Math.Sqrt(waterX * waterX + waterZ * waterZ);
            if (waterSpeed <= 1e-5f) return;

            float head = 1f - (hullAlongCurrent / waterSpeed);
            if (head > 1f) head = 1f;
            else if (head < 0f) head = 0f;

            float k = strength * dt * head;

            if (k > 1f) k = 1f;
            else if (k < 0f) k = 0f;

            k *= crewFactor * edgeFade;

            dvx = waterX * k;
            dvz = waterZ * k;
        }
    }

    public static class SwimDrift
    {
        public static void Compute(
            float waterX, float waterZ,
            float driftFactor, float swimSpeed, float maxShareOfSwimSpeed,
            float swimAcceleration,
            out float dvx, out float dvz)
        {
            dvx = 0f;
            dvz = 0f;

            if (driftFactor <= 0f || swimAcceleration <= 0f) return;

            float desiredX = waterX * driftFactor;
            float desiredZ = waterZ * driftFactor;

            float speed = (float)Math.Sqrt(desiredX * desiredX + desiredZ * desiredZ);
            if (speed <= 1e-5f) return;

            float ceiling = swimSpeed * Clamp01(maxShareOfSwimSpeed);
            if (ceiling <= 0f) return;

            if (speed > ceiling)
            {
                float scale = ceiling / speed;
                desiredX *= scale;
                desiredZ *= scale;
            }

            dvx = desiredX * swimAcceleration;
            dvz = desiredZ * swimAcceleration;
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }
}
