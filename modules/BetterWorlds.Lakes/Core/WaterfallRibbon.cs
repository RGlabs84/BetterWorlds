using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>
    /// A visual river / waterfall ribbon that follows a polyline from a lake's outlet down the slope, with scrolling foam and a mist
    /// emitter at the foot. It is a LOCAL EFFECT ONLY: no current, no swimming, no sound, no damage, and it is not networked (every machine
    /// builds the same ribbon from the same lakes.json). Everything it creates (mesh, textures, materials, particle system) is freed by Destroy.
    /// </summary>
    public class WaterfallRibbon
    {
        public string LakeId = "";
        public GameObject? RootObject { get; private set; }

        private Mesh? _mesh;
        private Texture2D? _foamTexture;
        private Texture2D? _mistTexture;
        private Material? _foamMaterial;
        private Material? _mistMaterial;
        private float _scroll;

        /// <param name="path">World positions from the lake outlet downhill (at least two points).</param>
        public void Spawn(IList<Vector3> path, float width = 5f)
        {
            if (RootObject != null || path == null || path.Count < 2) return;

            RootObject = new GameObject("BetterWorlds_Waterfall_" + LakeId);
            RootObject.transform.position = path[0];

            _foamTexture = CreateFoamTexture();
            _mesh = CreateRibbonMesh(path, width);
            var mf = RootObject.AddComponent<MeshFilter>();
            mf.sharedMesh = _mesh;
            var mr = RootObject.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            Shader? shader = FindTransparentShader();
            if (shader != null)
            {
                _foamMaterial = new Material(shader) { color = new Color(0.9f, 0.96f, 1.0f, 0.82f), mainTexture = _foamTexture };
                mr.sharedMaterial = _foamMaterial;
            }
            else
            {
                // No usable shader in this build: show the plain water material (no animation) rather than a pink mesh.
                Material? water = LakeMaterials.GetWaterMaterialTemplate();
                if (water != null)
                {
                    _foamMaterial = new Material(water);
                    LakeMaterials.Configure(_foamMaterial);
                    mr.sharedMaterial = _foamMaterial;
                }
            }

            // Mist at the foot
            var mistGo = new GameObject("WaterfallMist");
            mistGo.transform.SetParent(RootObject.transform, false);
            mistGo.transform.position = path[path.Count - 1];
            var ps = mistGo.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 5f;
            main.loop = true;
            main.startLifetime = 1.6f;
            main.startSpeed = 1.5f;
            main.startSize = new ParticleSystem.MinMaxCurve(2.5f, 4.5f);
            main.startColor = new Color(1f, 1f, 1f, 0.30f);
            main.maxParticles = 80;
            var emission = ps.emission;
            emission.rateOverTime = 20f;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = width * 0.6f;
            var fade = ps.colorOverLifetime;
            fade.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f) });
            fade.color = new ParticleSystem.MinMaxGradient(grad);

            var pr = mistGo.GetComponent<ParticleSystemRenderer>();
            if (pr != null && shader != null)
            {
                _mistTexture = CreateMistTexture();
                _mistMaterial = new Material(shader) { color = Color.white, mainTexture = _mistTexture };
                pr.sharedMaterial = _mistMaterial;
                pr.renderMode = ParticleSystemRenderMode.Billboard;
            }
            else if (pr != null)
            {
                pr.enabled = false;   // a particle renderer without a material draws magenta; better nothing
            }
            ps.Play();
        }

        public void Update(float dt)
        {
            if (_foamMaterial == null || _foamTexture == null) return;
            _scroll = (_scroll + dt * 0.9f) % 1f;
            _foamMaterial.mainTextureOffset = new Vector2(0f, -_scroll);   // texture repeats, so the foam streams downhill
        }

        public void Destroy()
        {
            if (RootObject != null)
            {
                UnityEngine.Object.Destroy(RootObject);
                RootObject = null;
            }
            if (_mesh != null) UnityEngine.Object.Destroy(_mesh);
            if (_foamTexture != null) UnityEngine.Object.Destroy(_foamTexture);
            if (_mistTexture != null) UnityEngine.Object.Destroy(_mistTexture);
            if (_foamMaterial != null) UnityEngine.Object.Destroy(_foamMaterial);
            if (_mistMaterial != null) UnityEngine.Object.Destroy(_mistMaterial);
            _mesh = null;
            _foamTexture = null;
            _mistTexture = null;
            _foamMaterial = null;
            _mistMaterial = null;
        }

        private static Shader? FindTransparentShader()
        {
            string[] names = { "Sprites/Default", "UI/Default", "Legacy Shaders/Particles/Alpha Blended", "Particles/Standard Unlit" };
            foreach (string n in names)
            {
                Shader? s = Shader.Find(n);
                if (s != null && s.isSupported) return s;
            }
            return null;
        }

        /// <summary>Tileable streaky foam: white streaks along V on a translucent blue-white base (deterministic).</summary>
        private static Texture2D CreateFoamTexture()
        {
            const int w = 32, h = 128;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            var rng = new System.Random(1337);
            var streak = new float[w];
            for (int x = 0; x < w; x++) streak[x] = (float)rng.NextDouble();
            var pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = (float)y / h;
                for (int x = 0; x < w; x++)
                {
                    // slow variation along the streak, tileable because it only uses sin of a whole number of periods
                    float phase = streak[x] * Mathf.PI * 2f;
                    float s = 0.5f + 0.5f * Mathf.Sin(v * Mathf.PI * 2f * (2 + (x % 3)) + phase);
                    float a = Mathf.Lerp(0.35f, 1f, s * streak[x] + (1f - streak[x]) * 0.4f);
                    pixels[y * w + x] = new Color(0.85f + 0.15f * s, 0.93f + 0.07f * s, 1f, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private static Texture2D CreateMistTexture()
        {
            const int n = 32;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var pixels = new Color[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float d = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    pixels[y * n + x] = new Color(1f, 1f, 1f, d * d);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        /// <summary>Ribbon along the path in local space (root sits at path[0]); V runs along the path, one repeat per 10 m.</summary>
        private static Mesh CreateRibbonMesh(IList<Vector3> path, float width)
        {
            var mesh = new Mesh { name = "WaterfallRibbonMesh" };
            int n = path.Count;
            var verts = new Vector3[n * 2];
            var uvs = new Vector2[n * 2];
            var tris = new List<int>((n - 1) * 6);

            Vector3 origin = path[0];
            Vector3 lastRight = Vector3.right * (width * 0.5f);
            float length = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector3 prev = path[Mathf.Max(i - 1, 0)];
                Vector3 next = path[Mathf.Min(i + 1, n - 1)];
                Vector3 tangent = next - prev;
                Vector3 right = Vector3.Cross(tangent, Vector3.up);
                right = right.sqrMagnitude < 1e-4f ? lastRight : right.normalized * (width * 0.5f);
                lastRight = right;

                if (i > 0) length += Vector3.Distance(path[i - 1], path[i]);
                Vector3 c = path[i] - origin;
                verts[i * 2] = c - right;
                verts[i * 2 + 1] = c + right;
                float v = length / 10f;
                uvs[i * 2] = new Vector2(0f, v);
                uvs[i * 2 + 1] = new Vector2(1f, v);
            }

            for (int i = 0; i < n - 1; i++)
            {
                int bl = i * 2, br = i * 2 + 1, tl = (i + 1) * 2, tr = (i + 1) * 2 + 1;
                tris.Add(bl); tris.Add(tl); tris.Add(br);
                tris.Add(br); tris.Add(tl); tris.Add(tr);
            }

            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
