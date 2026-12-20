namespace BetterWorlds.Weather.Core
{
    /// <summary>
    /// The weather settings in force on this machine. A plain holder (no UI types), so the engines, the systems and <c>WeatherApi</c> can read them on a
    /// server with no studio in sight. The studio tab edits the same object in place and calls <see cref="Touch"/> after a change.
    /// </summary>
    public static class WeatherState
    {
        private static WeatherConfig config = new WeatherConfig();

        public static WeatherConfig Config
        {
            get => config;
            set { config = value ?? new WeatherConfig(); Version++; }
        }

        /// <summary>Counts every replaced or edited configuration, for caches that depend on it.</summary>
        public static int Version { get; private set; }

        public static void Touch() => Version++;
    }
}
