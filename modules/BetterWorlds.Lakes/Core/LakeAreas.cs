using BetterWorlds.Director.Core;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>The world rectangle a lake can change, as a pure function (unit-tested): its shelf out to <see cref="LakeBowl.ShelfFactor"/> x radius, plus a small margin.</summary>
    internal static class LakeAreas
    {
        public const float MarginMeters = 16f;

        public static WorldRect OuterRect(float centerX, float centerZ, float radius)
            => WorldRect.FromCenterRadius(centerX, centerZ, LakeBowl.OuterRadius(radius)).Expand(MarginMeters);

        /// <summary>The area an edit that moved / resized a lake changes: where it was and where it is now.</summary>
        public static WorldRect Changed(float oldX, float oldZ, float oldRadius, float newX, float newZ, float newRadius)
            => WorldRect.Union(OuterRect(oldX, oldZ, oldRadius), OuterRect(newX, newZ, newRadius));
    }
}
