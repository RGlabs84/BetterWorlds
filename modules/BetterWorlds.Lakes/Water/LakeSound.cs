// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// A quiet water sound near lakes: vanilla's own ocean loop (AudioMan.m_oceanAudio) through vanilla's ambient mixer, at the nearest lake tile, rising with the wind like the
    /// sea's. Cosmetic: any failure turns it off for the session.
    /// </summary>
    internal static class LakeSound
    {
        private static AudioSource? src;
        private static float timer;
        private static Vector3 target;
        private static bool near, dead;

        internal static void Update(float dt)
        {
            if (dead) return;
            try
            {
                AudioMan? am = AudioMan.instance;
                if (am == null || WaterAccess.Tiles.Count == 0 || WaterSettings.LakeVol <= 0f)
                {
                    if (src != null) src.volume = Mathf.MoveTowards(src.volume, 0f, 0.2f * dt);
                    return;
                }
                if (src == null)
                {
                    var go = new GameObject("betterlakes_lake_ambient");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    src = go.AddComponent<AudioSource>();
                    src.clip = am.m_oceanAudio;
                    src.outputAudioMixerGroup = am.m_ambientMixer;
                    src.loop = true; src.spatialBlend = 0.8f; src.minDistance = 12f; src.maxDistance = 70f;
                    src.rolloffMode = AudioRolloffMode.Linear; src.dopplerLevel = 0f; src.volume = 0f;
                    src.Play();
                }
                timer += dt;
                if (timer > 1f)
                {
                    timer = 0f;
                    WaterRuntime.ListenerPosition(out Vector3 ear);
                    if (Camera.main != null) ear = Camera.main.transform.position;
                    float best = float.MaxValue;
                    foreach (WaterAccess.Tile t in WaterAccess.Tiles.Values)
                    {
                        if (t.Volume == null || !t.Visual) continue;
                        var p = new Vector3(Mathf.Clamp(ear.x, t.Centre.x - 32f, t.Centre.x + 32f), t.Centre.y, Mathf.Clamp(ear.z, t.Centre.z - 32f, t.Centre.z + 32f));
                        float d = (p - ear).sqrMagnitude;
                        if (d < best) { best = d; target = p; }
                    }
                    near = best < 80f * 80f;
                }
                float wind = EnvMan.instance != null ? EnvMan.instance.GetWindIntensity() : 0.5f;
                float goal = near ? WaterSettings.LakeVol * Mathf.Lerp(0.4f, 1f, wind) : 0f;
                src.volume = Mathf.MoveTowards(src.volume, goal, 0.15f * dt);
                src.transform.position = Vector3.Lerp(src.transform.position, target, 0.1f);
            }
            catch (Exception ex)
            {
                dead = true;
                Log.Warn($"lake sound off: {ex.Message}");
            }
        }

        /// <summary>The world is being left: silence and forget the source (it lives under DontDestroyOnLoad).</summary>
        internal static void Reset()
        {
            if (src != null) { try { UnityEngine.Object.Destroy(src.gameObject); } catch (Exception) { /* cosmetic */ } }
            src = null;
            near = false;
            timer = 0f;
        }
    }
}
