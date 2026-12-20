// Portions derived from Undertow 1.0.3 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;

namespace BetterWorlds.Oceans.Core
{
    public interface ITerrainProbe
    {
        float HeightAt(float x, float z);
    }

    public enum CurrentTerm
    {
        Land,
        Shallows,
        Drift,
        Coastal,
        Race,
        Slack,
        Stream
    }

    public struct FieldSample
    {
        public float X, Z;
        public float Speed;
        public float Depth;
        public float TidePhase01;
        public float StormSurge;
        public CurrentTerm Dominant;
    }

    public struct FieldSettings
    {
        public float WaterLevel;
        public float MaxSpeed;
        public float TidePeriodSeconds;
        public float TideAmplitude;
        public float CoastalStrength;
        public float ShelfDepth;
        public float ShallowFadeDepth;
        public float MaxRaceMultiplier;

        /// <summary>Authored current streams (immutable snapshot). Null / empty = procedural field only.</summary>
        public StreamData[]? Streams;

        public static FieldSettings Defaults => new FieldSettings
        {
            WaterLevel = 30f,
            MaxSpeed = 1.25f,
            TidePeriodSeconds = 1200f,
            TideAmplitude = 0.35f,
            CoastalStrength = 0.75f,
            ShelfDepth = 28f,
            ShallowFadeDepth = 8f,
            MaxRaceMultiplier = 1.6f
        };
    }

    public static class CurrentField
    {
        public const float SlackSpeed = 0.144f;

        /// <summary>Absolute ceiling (m/s) for procedural + authored current combined.</summary>
        public const float StreamHardMax = 4.5f;
        public static FieldSettings ActiveSettings = FieldSettings.Defaults;

        private const float Wave1 = 6000f;
        private const float Wave2 = 3500f;
        private const float Wave3 = 1800f;

        private const float Weight1 = 1.0f;
        private const float Weight2 = 0.6f;
        private const float Weight3 = 0.35f;

        private const float GradientStep = 24f;
        private static readonly float[] RaceProbeDistances = { 64f, 160f };

        private const float SeasonRotationDegrees = 15f;
        private static readonly float[] SeasonMagnitude = { 0.95f, 0.8f, 1.1f, 1.25f };

        public static float TidePhase01(double worldTimeSeconds, float tidePeriodSeconds)
        {
            if (tidePeriodSeconds <= 0f) return 0f;
            double turns = worldTimeSeconds / tidePeriodSeconds;
            double frac = turns - Math.Floor(turns);
            return (float)frac;
        }

        public static FieldSample Evaluate(
            float x, float z,
            int seed,
            double worldTimeSeconds,
            int seasonIndex,
            float stormSurge,
            ITerrainProbe probe,
            FieldSettings s)
        {
            var result = new FieldSample
            {
                TidePhase01 = TidePhase01(worldTimeSeconds, s.TidePeriodSeconds)
            };

            if (probe == null) return result;

            float height = probe.HeightAt(x, z);
            float depth = s.WaterLevel - height;
            result.Depth = depth;

            if (depth <= 0f)
            {
                result.Dominant = CurrentTerm.Land;
                return result;
            }

            double tideRadians = result.TidePhase01 * 2.0 * Math.PI;
            float tideSin = (float)Math.Sin(tideRadians);

            // Open ocean stream gradient
            float season = SeasonRotationDegrees * (float)DEG2RAD * NormaliseSeason(seasonIndex);
            StreamGradient(x, z, seed, season, out float u, out float v);

            float magnitude = SeasonMagnitude[NormaliseSeasonIndex(seasonIndex)] * (1f + s.TideAmplitude * tideSin);
            u *= magnitude;
            v *= magnitude;

            // Shoreline steering
            float hEast  = probe.HeightAt(x + GradientStep, z);
            float hWest  = probe.HeightAt(x - GradientStep, z);
            float hNorth = probe.HeightAt(x, z + GradientStep);
            float hSouth = probe.HeightAt(x, z - GradientStep);

            float gx = hEast - hWest;
            float gz = hNorth - hSouth;
            float gLen = (float)Math.Sqrt(gx * gx + gz * gz);

            bool coastal = false;
            if (gLen > 1e-4f && depth < s.ShelfDepth)
            {
                gx /= gLen;
                gz /= gLen;

                float tangentX = -gz;
                float tangentZ = gx;

                float shelf = 1f - Clamp01(depth / s.ShelfDepth);
                float coastalSpeed = s.CoastalStrength * shelf * tideSin;

                const float onshoreShare = 0.15f;
                float onshore = Math.Abs(coastalSpeed) * onshoreShare;

                u += tangentX * coastalSpeed + gx * onshore;
                v += tangentZ * coastalSpeed + gz * onshore;

                coastal = shelf > 0.35f;
            }

            // Races / Constrictions
            float speed = (float)Math.Sqrt(u * u + v * v);
            bool race = false;
            if (speed > 1e-4f)
            {
                float dirX = u / speed;
                float dirZ = v / speed;

                float bestSqueeze = 0f;
                for (int i = 0; i < RaceProbeDistances.Length; i++)
                {
                    float d = RaceProbeDistances[i];
                    float hLeft  = probe.HeightAt(x - dirZ * d, z + dirX * d);
                    float hRight = probe.HeightAt(x + dirZ * d, z - dirX * d);

                    float riseLeft  = hLeft  - height;
                    float riseRight = hRight - height;
                    if (riseLeft <= 0f || riseRight <= 0f) continue;

                    float squeeze = Clamp01(Math.Min(riseLeft, riseRight) / 20f);
                    if (squeeze > bestSqueeze) bestSqueeze = squeeze;
                }

                if (bestSqueeze > 0f)
                {
                    float multiplier = 1f + (s.MaxRaceMultiplier - 1f) * bestSqueeze;
                    u *= multiplier;
                    v *= multiplier;
                    speed *= multiplier;
                    race = bestSqueeze > 0.25f;
                }
            }

            // Authored current streams (studio "CurrentStreams") add on top of the procedural field.
            float streamMag = 0f;
            if (s.Streams != null && s.Streams.Length > 0)
            {
                StreamData.Sample(x, z, s.Streams, s.MaxSpeed, out float su, out float sv);
                if (su != 0f || sv != 0f)
                {
                    u += su;
                    v += sv;
                    streamMag = (float)Math.Sqrt(su * su + sv * sv);
                    speed = (float)Math.Sqrt(u * u + v * v);
                }
            }

            // Shallow fade near shoreline
            float shallowFade = Clamp01(depth / Math.Max(0.01f, s.ShallowFadeDepth));
            u *= shallowFade;
            v *= shallowFade;
            speed *= shallowFade;

            // Storm surge
            if (stormSurge > 0f && Math.Abs(stormSurge - 1f) > 1e-4f)
            {
                u *= stormSurge;
                v *= stormSurge;
                speed *= stormSurge;
            }

            // Ceiling clamp (an authored stream may exceed the procedural ceiling, up to a hard cap)
            float ceiling = s.MaxSpeed;
            if (streamMag > 0f) ceiling = Math.Min(s.MaxSpeed + streamMag * shallowFade, StreamHardMax);
            if (speed > ceiling && speed > 1e-6f)
            {
                float scale = ceiling / speed;
                u *= scale;
                v *= scale;
                speed = ceiling;
            }

            if (float.IsNaN(u) || float.IsInfinity(u) || float.IsNaN(v) || float.IsInfinity(v))
            {
                u = 0f;
                v = 0f;
                speed = 0f;
            }

            result.X = u;
            result.Z = v;
            result.Speed = speed;
            result.StormSurge = stormSurge;
            result.Dominant = streamMag * shallowFade > 0.25f * s.MaxSpeed ? CurrentTerm.Stream : Classify(speed, shallowFade, coastal, race);
            return result;
        }

        private static CurrentTerm Classify(float speed, float shallowFade, bool coastal, bool race)
        {
            if (shallowFade < 0.5f) return CurrentTerm.Shallows;
            if (speed < SlackSpeed) return CurrentTerm.Slack;
            if (race) return CurrentTerm.Race;
            if (coastal) return CurrentTerm.Coastal;
            return CurrentTerm.Drift;
        }

        private static void StreamGradient(float x, float z, int seed, float rotation, out float u, out float v)
        {
            u = 0f;
            v = 0f;

            AddWave(x, z, seed, 1, Wave1, Weight1, rotation, ref u, ref v);
            AddWave(x, z, seed, 2, Wave2, Weight2, rotation, ref u, ref v);
            AddWave(x, z, seed, 3, Wave3, Weight3, rotation, ref u, ref v);

            float norm = Weight1 + Weight2 + Weight3;
            u /= norm;
            v /= norm;
        }

        private static void AddWave(float x, float z, int seed, int index,
                                    float wavelength, float weight, float rotation,
                                    ref float u, ref float v)
        {
            float angle = Hash01(seed, index * 7919) * (float)(2.0 * Math.PI) + rotation;
            float phase = Hash01(seed, index * 104729) * (float)(2.0 * Math.PI);

            float dirX = (float)Math.Cos(angle);
            float dirZ = (float)Math.Sin(angle);

            float k = (float)(2.0 * Math.PI) / wavelength;
            float arg = k * (x * dirX + z * dirZ) + phase;
            float c = (float)Math.Cos(arg);

            u += weight * dirZ * c;
            v += -weight * dirX * c;
        }

        private const double DEG2RAD = Math.PI / 180.0;

        private static int NormaliseSeasonIndex(int seasonIndex)
        {
            int i = seasonIndex % 4;
            if (i < 0) i += 4;
            return i;
        }

        private static float NormaliseSeason(int seasonIndex) => NormaliseSeasonIndex(seasonIndex);

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        private static float Hash01(int seed, int salt)
        {
            unchecked
            {
                uint h = (uint)seed * 2654435761u ^ (uint)salt * 2246822519u;
                h ^= h >> 15;
                h *= 2246822519u;
                h ^= h >> 13;
                h *= 3266489917u;
                h ^= h >> 16;
                return (h & 0xFFFFFFu) / (float)0x1000000;
            }
        }
    }
}

namespace BetterWorlds.Oceans.Core
{
    /// <summary>Immutable runtime form of one authored <see cref="CurrentStream"/> (flat arrays, precomputed bounds).</summary>
    public sealed class StreamData
    {
        public readonly float Speed;
        public readonly float Width;
        public readonly float[] Px;
        public readonly float[] Pz;
        private readonly float minX, maxX, minZ, maxZ;

        private StreamData(float speed, float width, float[] px, float[] pz)
        {
            Speed = speed;
            Width = width;
            Px = px;
            Pz = pz;
            minX = minZ = float.MaxValue;
            maxX = maxZ = float.MinValue;
            for (int i = 0; i < px.Length; i++)
            {
                if (px[i] < minX) minX = px[i];
                if (px[i] > maxX) maxX = px[i];
                if (pz[i] < minZ) minZ = pz[i];
                if (pz[i] > maxZ) maxZ = pz[i];
            }
        }

        public static StreamData[]? Build(System.Collections.Generic.List<CurrentStream>? streams)
        {
            if (streams == null || streams.Count == 0) return null;
            var list = new System.Collections.Generic.List<StreamData>();
            foreach (var st in streams)
            {
                if (st == null || st.points == null || st.points.Count < 2 || st.speed <= 0f) continue;
                var px = new float[st.points.Count];
                var pz = new float[st.points.Count];
                for (int i = 0; i < px.Length; i++)
                {
                    px[i] = st.points[i].x;
                    pz[i] = st.points[i].z;
                }
                list.Add(new StreamData(st.speed, st.width, px, pz));
            }
            return list.Count == 0 ? null : list.ToArray();
        }

        /// <summary>
        /// Velocity added by all streams at (x, z). Each stream contributes along the direction of its nearest segment, scaled by
        /// <c>speed / 8 * maxSpeed</c> (the studio's formula without its 1.6 preview boost) and a smoothstep falloff across the corridor.
        /// </summary>
        public static void Sample(float x, float z, StreamData[] streams, float maxSpeed, out float u, out float v)
        {
            u = 0f;
            v = 0f;
            for (int k = 0; k < streams.Length; k++)
            {
                StreamData st = streams[k];
                float w = st.Width;
                if (x < st.minX - w || x > st.maxX + w || z < st.minZ - w || z > st.maxZ + w) continue;

                float bestD2 = float.MaxValue;
                float bdx = 0f, bdz = 0f;
                for (int i = 0; i < st.Px.Length - 1; i++)
                {
                    float ax = st.Px[i], az = st.Pz[i];
                    float sx = st.Px[i + 1] - ax, sz = st.Pz[i + 1] - az;
                    float len2 = sx * sx + sz * sz;
                    if (len2 < 1e-6f) continue;
                    float t = ((x - ax) * sx + (z - az) * sz) / len2;
                    if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                    float dx = x - (ax + sx * t), dz = z - (az + sz * t);
                    float d2 = dx * dx + dz * dz;
                    if (d2 < bestD2)
                    {
                        bestD2 = d2;
                        float inv = 1f / (float)Math.Sqrt(len2);
                        bdx = sx * inv;
                        bdz = sz * inv;
                    }
                }
                if (bestD2 >= w * w) continue;

                float f = 1f - (float)Math.Sqrt(bestD2) / w;
                f = f * f * (3f - 2f * f);
                float mag = st.Speed / 8f * maxSpeed * f;
                u += bdx * mag;
                v += bdz * mag;
            }
        }
    }
}
