using System;
using System.Reflection;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// The season and the storm surge of BetterWeather, bound by reflection to <c>BetterWorlds.Weather.WeatherApi</c> (modules only reference the Director, never each other).
    /// SOFT: with no Weather module (or one whose API lacks a member) the season is 0 and the surge is 1, which is exactly the field this module produced before the link existed.
    /// Members read: <c>int SeasonIndex</c> (0 Spring .. 3 Winter), <c>float SurgeFactorAt(x, z, netTimeSeconds, peak)</c>, <c>string StatusLine</c> (optional).
    /// Call from the main thread (the sky part of the Weather API reads EnvMan). The binding is looked for again every few seconds until it is found, since plugin load order is not fixed.
    /// </summary>
    public static class WeatherLink
    {
        public const string ApiType = "BetterWorlds.Weather.WeatherApi";
        public const string ApiAssembly = "BetterWorlds.Weather";
        private const int RetryMs = 5000;

        /// <summary>Off = the link is not consulted at all (oceans.json <c>WeatherCurrentsEnabled</c>).</summary>
        public static bool Enabled = true;
        /// <summary>Peak of the storm surge (oceans.json <c>StormSurgeMultiplier</c>, 1..4): a running storm multiplies the current by up to this. 1 = no surge.</summary>
        public static float StormSurgePeak = 1.6f;

        private static readonly string[] SeasonNames = { "Spring", "Summer", "Fall", "Winter" };

        private static Func<int>? _season;
        private static Func<float, float, double, float, float>? _surge;
        private static Func<string>? _status;
        private static bool _looked;
        private static int _lastLook;
        private static bool _failedLogged;

        /// <summary>True once the Weather API is bound.</summary>
        public static bool Bound => _season != null || _surge != null;

        /// <summary>0 Spring .. 3 Winter, or 0 when the link is off or BetterWeather is absent (the field then rotates and weighs nothing).</summary>
        public static int SeasonIndex()
        {
            if (!Enabled || !EnsureBound() || _season == null) return 0;
            try
            {
                int s = _season();
                return s < 0 || s > 3 ? 0 : s;
            }
            catch (Exception ex) { Drop("SeasonIndex", ex); return 0; }
        }

        /// <summary>Current multiplier at a point: 1 with no storm, no Weather, the link off or a peak of 1; up to <see cref="StormSurgePeak"/> inside a storm.</summary>
        public static float SurgeAt(float x, float z, double netTimeSeconds)
        {
            float peak = StormSurgePeak;
            if (!Enabled || !(peak > 1f) || !EnsureBound() || _surge == null) return 1f;
            try
            {
                float f = _surge(x, z, netTimeSeconds, peak);
                if (float.IsNaN(f) || float.IsInfinity(f)) return 1f;
                return f < 1f ? 1f : (f > peak ? peak : f);
            }
            catch (Exception ex) { Drop("SurgeFactorAt", ex); return 1f; }
        }

        /// <summary>One line for the Oceans tab: what the link is doing right now.</summary>
        public static string StatusLine()
        {
            if (!Enabled) return "Weather link: off (the currents ignore season and storms).";
            if (!EnsureBound()) return "Weather link: BetterWeather is not installed; the currents do not follow the season and storms add no surge.";
            string text = "";
            try { if (_status != null) text = _status() ?? ""; } catch { text = ""; }
            string surge = StormSurgePeak > 1f && _surge != null ? $"storm surge up to {StormSurgePeak:0.0#}x" : "no storm surge";
            return "Weather link: season " + (_season != null ? SeasonNames[SeasonIndex()] : "not available") + ", " + surge + (text.Length > 0 ? " (" + text + ")" : "") + ".";
        }

        private static bool EnsureBound()
        {
            if (Bound) return true;
            int now = Environment.TickCount;
            if (_looked && unchecked(now - _lastLook) < RetryMs) return false;
            _looked = true;
            _lastLook = now;
            Type? api = null;
            try
            {
                api = Type.GetType(ApiType + ", " + ApiAssembly, false);
                if (api == null)
                    foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                        if (a.GetName().Name == ApiAssembly) { api = a.GetType(ApiType, false); break; }
            }
            catch { api = null; }
            if (api != null) Bind(api);
            return Bound;
        }

        /// <summary>Binds the members of a type shaped like WeatherApi (public statics). Public so a test can bind a stand-in; returns whether anything bound.</summary>
        public static bool Bind(Type api)
        {
            _season = null;
            _surge = null;
            _status = null;
            try
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
                MethodInfo? season = api.GetProperty("SeasonIndex", flags)?.GetGetMethod();
                if (season != null && season.ReturnType == typeof(int)) _season = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), season);
                MethodInfo? surge = api.GetMethod("SurgeFactorAt", flags, null, new[] { typeof(float), typeof(float), typeof(double), typeof(float) }, null);
                if (surge != null && surge.ReturnType == typeof(float)) _surge = (Func<float, float, double, float, float>)Delegate.CreateDelegate(typeof(Func<float, float, double, float, float>), surge);
                MethodInfo? status = api.GetProperty("StatusLine", flags)?.GetGetMethod();
                if (status != null && status.ReturnType == typeof(string)) _status = (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), status);
            }
            catch (Exception ex)
            {
                _season = null;
                _surge = null;
                _status = null;
                Log("[BetterOceans] The Weather API could not be bound (" + ex.Message + "); the currents ignore season and storms.");
            }
            return Bound;
        }

        /// <summary>Forgets the binding (a test, or a new world); the next call looks again.</summary>
        public static void Reset()
        {
            _season = null;
            _surge = null;
            _status = null;
            _looked = false;
            _failedLogged = false;
        }

        // A Weather member that throws is dropped for the session (this runs in the physics step; one bad call must not become one exception per tick).
        private static void Drop(string member, Exception ex)
        {
            if (member == "SeasonIndex") _season = null; else _surge = null;
            if (!_failedLogged) { _failedLogged = true; Log("[BetterOceans] WeatherApi." + member + " threw (" + ex.GetType().Name + ": " + ex.Message + "); that part of the link is off."); }
        }

        /// <summary>Where the one-off messages go (the offline tests replace it).</summary>
        public static Action<string> Log = m => UnityEngine.Debug.LogWarning(m);
    }
}
