// Portions derived from Undertow 1.0.3 (Raven Iron: NomadicWar and Wubarrk), with permission.
using UnityEngine;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>Terrain probe backed by the live world generator (stateless, shared).</summary>
    public sealed class WorldProbe : ITerrainProbe
    {
        public static readonly WorldProbe Instance = new WorldProbe();

        public float HeightAt(float x, float z)
        {
            var wg = WorldGenerator.instance;
            return wg != null ? wg.GetHeight(x, z) : 30f;
        }
    }

    /// <summary>Per-object cache so a ship / swimmer samples the field a few times a second instead of every physics tick.</summary>
    public sealed class DriftCache
    {
        public float NextTime;
        public float X, Z;
        public bool Valid;
        public FieldSample Sample;
    }

    public static class DriftSampling
    {
        public const float RefreshSeconds = 0.4f;
        public const float RefreshMetres = 12f;

        public static double WorldTime()
        {
            var znet = ZNet.instance;
            return znet != null ? znet.GetTimeSeconds() : 0.0;
        }

        public static int Seed()
        {
            var wg = WorldGenerator.instance;
            return wg != null && wg.m_world != null ? wg.m_world.m_seed : 0;
        }

        /// <summary>
        /// The field at a point and time with the weather folded in: the season from BetterWeather and the storm surge of a running storm there (<see cref="WeatherLink"/>; season 0 and surge 1
        /// when BetterWeather is absent or the link is off, which is the plain field). Main thread. Ice floes do NOT use this: their drift is fixed per cell at t = 0 so every client agrees.
        /// </summary>
        public static FieldSample Evaluate(float x, float z, int seed, double worldTime)
            => CurrentField.Evaluate(x, z, seed, worldTime, WeatherLink.SeasonIndex(), WeatherLink.SurgeAt(x, z, worldTime), WorldProbe.Instance, CurrentField.ActiveSettings);

        /// <summary>Evaluates the current field, reusing the cached value unless it is older than 0.4 s or the object moved 12 m.</summary>
        public static FieldSample Get(DriftCache cache, float px, float pz, float now)
        {
            if (cache.Valid && now < cache.NextTime)
            {
                float dx = px - cache.X, dz = pz - cache.Z;
                if (dx * dx + dz * dz < RefreshMetres * RefreshMetres) return cache.Sample;
            }
            cache.Sample = Evaluate(px, pz, Seed(), WorldTime());
            cache.X = px;
            cache.Z = pz;
            cache.NextTime = now + RefreshSeconds;
            cache.Valid = true;
            return cache.Sample;
        }
    }
}
