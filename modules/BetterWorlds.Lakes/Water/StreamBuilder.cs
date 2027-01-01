// Ported from Tarn 0.5.0 (Raven Iron: NomadicWar and Wubarrk), with permission.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// Builds the water of planned streams (<see cref="StreamPlan"/>) on the player's machine, a chunk at a time. Valheim ships no river, stream or waterfall of any kind, so a stream
    /// is real water made of short level pieces stepping downhill, exactly as a lake's swim boxes are, drawn with the lakes' own water material:
    ///
    ///   - GENTLE stretches: a ribbon at the planned surface drawn with vanilla's water material (a copy of the zone water template's surface object, kept animated by a collider-less
    ///     WaterVolume, as the lake tiles are), and level swim pieces under it: trigger boxes on the WaterVolume layer, merged while the surface stays within 0.4 m.
    ///   - STEEP stretches: falling water, a ribbon with a generated foam texture scrolling down (Sprites/Default; unlit and fogless, so lit every frame from RenderSettings.ambientLight
    ///     and EnvMan.m_dirLight, both only READ, and faded toward the fog colour), white where steep, clearer where it levels out; mist and a deeper plunge pool at the foot of every
    ///     run of 3 m or more; the fall sound at the biggest.
    ///
    /// Everything here is cosmetic and wrapped in try/catch: a failure switches streams off for the session and says so. Main thread only.
    /// </summary>
    internal static class StreamBuilder
    {
        public const float TileM = 6f, BoxSurfaceStep = 0.4f, BoxMaxM = 16f, MinChunkM = 128f;

        private sealed class ChunkRt
        {
            public bool Built;
            public readonly List<UnityEngine.Object> Owned = new List<UnityEngine.Object>();
            public readonly List<WaterVolume> Volumes = new List<WaterVolume>();
            public readonly List<Material> Sheets = new List<Material>();
            public readonly List<Vector3> SheetMiddles = new List<Vector3>();
            public readonly List<float> SheetRates = new List<float>();
            public readonly List<Color> SheetTints = new List<Color>();
            public readonly List<Mesh> SheetMeshes = new List<Mesh>();
            public readonly List<Vector2[]> SheetUvs = new List<Vector2[]>();         // as laid; SheetNow is what is sent each frame
            public readonly List<Vector2[]> SheetNow = new List<Vector2[]>();
            public readonly List<ParticleSystem> Mists = new List<ParticleSystem>();
            public readonly List<float> MistDrops = new List<float>();
            public Material? MistMat;
            public AudioSource? Sound;
            public int Boxes, Falls;
        }

        private sealed class StreamRt
        {
            public StreamPlan Plan = null!;
            public StreamChunk[] Chunks = Array.Empty<StreamChunk>();
            public ChunkRt[] State = Array.Empty<ChunkRt>();
        }

        private static readonly Dictionary<string, StreamRt> Streams = new Dictionary<string, StreamRt>();
        private static Shader? sheetShader;
        private static Texture2D? mistTex;
        private static Texture2D[]? sheetTexs;
        private static float scroll;
        private static bool dead, loggedFirst;

        public static int StreamCount => Streams.Count;
        public static int BuiltChunks { get { int n = 0; foreach (StreamRt s in Streams.Values) foreach (ChunkRt c in s.State) if (c.Built) n++; return n; } }

        /// <summary>True when a failure switched the streams off for this session.</summary>
        public static bool Dead => dead;

        // ------------------------------------------------------------------ plans in and out

        /// <summary>Registers (or replaces) a stream plan. A replaced stream's built chunks are dropped; the next pass builds the new ones.</summary>
        public static void Set(StreamPlan plan)
        {
            // an identical plan keeps its built chunks (a drain re-plans every second; the water must not blink)
            if (plan.Valid && Streams.TryGetValue(plan.Id, out StreamRt? existing) && existing.Plan.Fingerprint() == plan.Fingerprint()) return;
            Remove(plan.Id);
            if (!plan.Valid) return;
            StreamChunk[] chunks = StreamChunking.Plan(plan);
            var rt = new StreamRt { Plan = plan, Chunks = chunks, State = new ChunkRt[chunks.Length] };
            for (int i = 0; i < chunks.Length; i++) rt.State[i] = new ChunkRt();
            Streams[plan.Id] = rt;
        }

        public static StreamPlan? PlanOf(string id) => Streams.TryGetValue(id, out StreamRt? rt) ? rt.Plan : null;

        public static void Remove(string id)
        {
            if (!Streams.TryGetValue(id, out StreamRt? rt)) return;
            Streams.Remove(id);
            foreach (ChunkRt c in rt.State) DestroyChunk(c);
        }

        public static void ClearAll()
        {
            foreach (StreamRt rt in Streams.Values) foreach (ChunkRt c in rt.State) DestroyChunk(c);
            Streams.Clear();
        }

        /// <summary>World unload: also frees the generated textures.</summary>
        public static void Reset()
        {
            ClearAll();
            if (sheetTexs != null) foreach (Texture2D t in sheetTexs) if (t != null) UnityEngine.Object.Destroy(t);
            if (mistTex != null) UnityEngine.Object.Destroy(mistTex);
            sheetTexs = null; mistTex = null;
            sheetShader = null;
            dead = false;
            loggedFirst = false;
            scroll = 0f;
        }

        private static void DestroyChunk(ChunkRt c)
        {
            foreach (WaterVolume wv in c.Volumes) { if (wv == null) continue; WaterAccess.Tiles.Remove(wv); WaterAccess.CollisionOnly.Remove(wv); }
            foreach (UnityEngine.Object o in c.Owned) if (o != null) UnityEngine.Object.Destroy(o);
            c.Owned.Clear(); c.Volumes.Clear(); c.Sheets.Clear(); c.SheetMiddles.Clear(); c.SheetRates.Clear(); c.SheetTints.Clear(); c.SheetMeshes.Clear(); c.SheetUvs.Clear(); c.SheetNow.Clear(); c.Mists.Clear(); c.MistDrops.Clear();
            c.Sound = null; c.MistMat = null;
            c.Built = false;
        }

        // ------------------------------------------------------------------ the streaming pass (called a few times a second)

        /// <summary>Drops the chunks beyond <paramref name="range"/> + 150 m and builds the nearest unbuilt chunk within <paramref name="range"/> (at most one). Returns true when it built one.</summary>
        public static bool Pass(Vector3 at, float range, string? skipStream = null)
        {
            if (dead) return false;
            try
            {
                float drop = range + 150f;
                foreach (StreamRt rt in Streams.Values)
                    for (int i = 0; i < rt.Chunks.Length; i++)
                        if (rt.State[i].Built && rt.Chunks[i].DistanceTo(at.x, at.z) > drop) DestroyChunk(rt.State[i]);

                StreamRt? bestRt = null; int bestI = -1; float bestD = range;
                foreach (StreamRt rt in Streams.Values)
                {
                    if (rt.Plan.Id == skipStream) continue;
                    for (int i = 0; i < rt.Chunks.Length; i++)
                    {
                        if (rt.State[i].Built) continue;
                        float d = rt.Chunks[i].DistanceTo(at.x, at.z);
                        if (d < bestD) { bestD = d; bestRt = rt; bestI = i; }
                    }
                }
                if (bestRt == null) return false;
                BuildChunk(bestRt, bestI);
                return true;
            }
            catch (Exception ex)
            {
                dead = true;
                Log.Warn($"streams: stopped after an error, no more stream water this session: {ex}");
                return false;
            }
        }

        private static void BuildChunk(StreamRt rt, int index)
        {
            StreamPlan plan = rt.Plan;
            StreamChunk ch = rt.Chunks[index];
            ChunkRt c = rt.State[index];
            c.Built = true;
            try
            {
                WaterVolume? tpl = WaterTemplate.Get();
                if (tpl == null || tpl.m_waterSurface == null) throw new InvalidOperationException("no zone water template");
                EnsureAssets();
                if (ch.Steep)
                {
                    if (!plan.NoFalls)
                    {
                        float w = 0f;
                        for (int i = ch.A; i <= ch.E; i++) w += plan.Width[i];
                        w /= ch.E - ch.A + 1;
                        BuildFall(c, plan, ch.A, ch.E, Mathf.Min(w, (plan.Left[ch.A] + plan.Right[ch.A] + plan.Left[ch.E] + plan.Right[ch.E]) / 2f), WaterSettings.Lift);
                    }
                }
                else BuildWater(c, plan, ch.A, ch.E, tpl);

                // plunge pools, mist and the sound for the runs whose foot is in this chunk
                float biggest = 0f; Vector3 loudest = plan.Points[(ch.A + ch.E) / 2];
                foreach (KeyValuePair<int, float> run in plan.Runs)
                {
                    int foot = run.Key;
                    bool inChunk = (foot >= ch.A && foot < ch.E) || (foot == ch.E && index == rt.Chunks.Length - 1);
                    if (!inChunk || plan.NoFalls) continue;
                    float width = plan.Width[foot];
                    PlungePool(c, plan, foot, run.Value, width, tpl);
                    EnsureMistMaterial(c);
                    var at = new Vector3(plan.Points[foot].x, plan.Surface[foot] + 0.3f, plan.Points[foot].z);
                    AddMist(c, at, run.Value, width, plan.Id);
                    if (run.Value > biggest) { biggest = run.Value; loudest = at; }
                }
                AudioMan? am = AudioMan.instance;
                if (biggest > 0f && am != null && am.m_oceanAudio != null)
                {
                    var go = new GameObject($"betterlakes_stream_{plan.Id}_sound");
                    go.transform.position = loudest;
                    c.Owned.Add(go);
                    AudioSource src = go.AddComponent<AudioSource>();
                    src.clip = am.m_oceanAudio; src.outputAudioMixerGroup = am.m_ambientMixer;
                    src.loop = true; src.spatialBlend = 1f; src.minDistance = 6f; src.maxDistance = 25f + 2f * biggest;
                    src.rolloffMode = AudioRolloffMode.Linear; src.dopplerLevel = 0f; src.pitch = 1.25f;
                    src.volume = WaterSettings.FallVolume;
                    src.Play();
                    c.Sound = src;
                }
                if (!loggedFirst)
                {
                    loggedFirst = true;
                    Log.Info($"streams: first chunk built, from '{plan.Id}': points {ch.A} to {ch.E} of {plan.Points.Length}, {c.Boxes} water piece(s), {c.Falls} fall stretch(es)");
                }
                else Log.Info($"streams: chunk {index + 1} of {rt.Chunks.Length} of '{plan.Id}' built ({c.Boxes} water piece(s), {c.Falls} fall(s))");
            }
            catch (Exception ex)
            {
                DestroyChunk(c);
                c.Built = true;                    // do not retry every pass; the whole feature stops for the session below
                dead = true;
                Log.Error($"streams: building failed, no more stream water this session: {ex}");
            }
        }

        // ------------------------------------------------------------------ gentle water

        /// <summary>A gentle stretch: the water's surface drawn with vanilla's water material, and level swim pieces under it.</summary>
        private static void BuildWater(ChunkRt c, StreamPlan plan, int a, int e, WaterVolume tpl)
        {
            Vector3[] pts = plan.Points;
            int m = e - a + 1;
            var verts = new Vector3[m * 2];
            var uvs = new Vector2[m * 2];
            var tris = new int[(m - 1) * 6];
            float v = 0f;
            for (int k = 0; k < m; k++)
            {
                int i = a + k;
                Vector3 t = pts[Mathf.Min(i + 1, pts.Length - 1)] - pts[Mathf.Max(i - 1, 0)];
                var side = new Vector3(-t.z, 0f, t.x);
                side = side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right;
                var cen = new Vector3(pts[i].x, plan.Surface[i], pts[i].z);
                if (k > 0) v += Vector3.Distance(pts[i - 1], pts[i]) / TileM;
                verts[k * 2] = cen - side * plan.Left[i]; verts[k * 2 + 1] = cen + side * plan.Right[i];
                uvs[k * 2] = new Vector2(0f, v); uvs[k * 2 + 1] = new Vector2(1f, v);
                if (k < m - 1)
                {
                    // wound to face UP: vanilla's water shader culls back faces, so the other winding (which the double-sided falls get away with) draws nothing from above
                    int q = k * 6, r = k * 2;
                    tris[q] = r; tris[q + 1] = r + 1; tris[q + 2] = r + 2;
                    tris[q + 3] = r + 1; tris[q + 4] = r + 3; tris[q + 5] = r + 2;
                }
            }
            Vector3 mid = pts[(a + e) / 2];
            var midAt = new Vector3(mid.x, plan.Surface[(a + e) / 2], mid.z);

            // The surface is a COPY OF VANILLA'S OWN surface object, as a lake tile is, given the stream's mesh in its local space. A bare renderer with the water material draws
            // nothing: the surface's `Water` component hands the shader _VisibleMaxDistance through a property block, and without it every pixel is past the distance and hidden.
            Transform st = tpl.m_waterSurface.transform;
            GameObject surf = UnityEngine.Object.Instantiate(st.gameObject);
            surf.name = $"betterlakes_stream_{plan.Id}_{a}_s";
            foreach (WaterVolume stray in surf.GetComponentsInChildren<WaterVolume>(true))   // never a second ocean
            {
                if (stray.gameObject == surf) UnityEngine.Object.DestroyImmediate(stray);
                else UnityEngine.Object.DestroyImmediate(stray.gameObject);
            }
            foreach (Collider col in surf.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            surf.transform.rotation = st.rotation;
            surf.transform.localScale = st.lossyScale;
            surf.transform.position = midAt;
            c.Owned.Add(surf);
            for (int q = 0; q < verts.Length; q++) verts[q] = surf.transform.InverseTransformPoint(verts[q]);
            var mesh = new Mesh { name = surf.name, vertices = verts, uv = uvs, triangles = tris };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            c.Owned.Add(mesh);
            surf.GetComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = surf.GetComponent<MeshRenderer>();

            // kept animated and given its depth by a collider-less volume, as a lake tile's surface is
            GameObject holder = UnityEngine.Object.Instantiate(tpl.gameObject);
            holder.name = surf.name + "_v";
            foreach (Collider col in holder.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            holder.transform.position = midAt;
            c.Owned.Add(holder);
            WaterVolume wv = holder.GetComponent<WaterVolume>();
            wv.m_waterSurface = mr;
            wv.m_heightmap = null;
            wv.m_forceDepth = -1f;
            wv.m_useGlobalWind = true;
            float depth = plan.Depth;
            WaterAccess.Tiles[wv] = new WaterAccess.Tile { Volume = wv, Depth = new[] { depth, depth, depth, depth }, Centre = holder.transform.position, Visual = false };
            c.Volumes.Add(wv);

            // swim pieces: level boxes, merged while the surface stays within BoxSurfaceStep and the piece is short
            int j = a;
            while (j < e)
            {
                int k = j + 1;
                while (k < e && Mathf.Abs(plan.Surface[k + 1] - plan.Surface[j]) < BoxSurfaceStep && Vector3.Distance(pts[j], pts[k + 1]) < BoxMaxM) k++;
                float surface = 0f, bed = float.MaxValue, wl = 0f, wr = 0f;
                for (int i = j; i <= k; i++) { surface += plan.Surface[i]; bed = Mathf.Min(bed, pts[i].y); wl += plan.Left[i]; wr += plan.Right[i]; }
                surface /= k - j + 1; wl /= k - j + 1; wr /= k - j + 1;
                Box(c, plan.Id, pts[j], pts[k], surface, bed - 1f, wl, wr, depth, mr, tpl);
                j = k;
            }
        }

        /// <summary>A deeper, wider piece at the foot of a fall.</summary>
        private static void PlungePool(ChunkRt c, StreamPlan plan, int foot, float drop, float width, WaterVolume tpl)
        {
            Vector3 p = plan.Points[foot];
            Vector3 dir = plan.Points[Mathf.Min(foot + 1, plan.Points.Length - 1)] - plan.Points[Mathf.Max(foot - 1, 0)];
            dir.y = 0f; dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;
            float half = Mathf.Max(width, 3f) * 0.75f;
            MeshRenderer? surf = c.Volumes.Count > 0 ? c.Volumes[0].m_waterSurface : null;
            if (surf == null) return;      // a chunk with no water surface of its own (a steep chunk): the neighbouring gentle chunk's pool has one
            float w = Mathf.Max(width, plan.Left[foot] + plan.Right[foot]) * 0.75f;
            Box(c, plan.Id, p - dir * half, p + dir * half, plan.Surface[foot], p.y - 2f - drop * 0.05f, w, w, plan.Depth + 1f, surf, tpl);
        }

        /// <param name="left">reach to the left of from->to (the stream's side vector is the box's -x)</param>
        private static void Box(ChunkRt c, string id, Vector3 from, Vector3 to, float surface, float bottom, float left, float right, float depthM, MeshRenderer anySurface, WaterVolume tpl)
        {
            Vector3 d = to - from; d.y = 0f;
            float len = d.magnitude + StreamPlanner.StepM;                    // a step's overlap so pieces leave no gap
            var go = new GameObject($"betterlakes_stream_{id}_box{c.Boxes}");
            go.SetActive(false);
            go.layer = tpl.gameObject.layer;
            go.transform.position = new Vector3((from.x + to.x) / 2f, surface, (from.z + to.z) / 2f);
            go.transform.rotation = d.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(d.normalized, Vector3.up) : Quaternion.identity;
            float top = surface + 3f;
            BoxCollider bc = go.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            bc.size = new Vector3(left + right, top - bottom, len);
            bc.center = new Vector3((left - right) / 2f, (top + bottom) / 2f - surface, 0f);
            WaterVolume wv = go.AddComponent<WaterVolume>();
            wv.m_waterSurface = anySurface;                     // UpdateMaterials needs one; SetupMaterial is skipped for boxes
            wv.m_heightmap = null;
            wv.m_forceDepth = -1f;
            wv.m_useGlobalWind = true;
            wv.m_surfaceOffset = 0f;
            WaterAccess.Tiles[wv] = new WaterAccess.Tile { Volume = wv, Depth = new[] { depthM, depthM, depthM, depthM }, Centre = go.transform.position, Visual = false };
            WaterAccess.CollisionOnly.Add(wv);
            c.Owned.Add(go);
            c.Volumes.Add(wv);
            go.SetActive(true);
            c.Boxes++;
        }

        // ------------------------------------------------------------------ falls

        /// <summary>
        /// A steep stretch: water thrown off the lip in a curve, clear of the rock, drawn as three ragged sheets (body, threads, clumps) and a falling spray.
        /// The pattern is laid by TIME OF FALL, not by length: scrolled at a steady rate it speeds up and stretches on the way down, as falling water does.
        /// </summary>
        private static void BuildFall(ChunkRt c, StreamPlan plan, int a, int e, float width, float lift)
        {
            Vector3[] pts = plan.Points;
            Vector3 top = new Vector3(pts[a].x, plan.Surface[a], pts[a].z), foot = new Vector3(pts[e].x, plan.Surface[e], pts[e].z);
            float length = 0f;
            var along = new float[e - a + 1];
            for (int i = a + 1; i <= e; i++) { length += new Vector2(pts[i].x - pts[i - 1].x, pts[i].z - pts[i - 1].z).magnitude; along[i - a] = length; }
            float drop = Mathf.Max(0.5f, top.y - foot.y);
            int m = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(length * length + drop * drop) / 0.8f), 6, 120) + 1;
            var mid = new Vector3[m];
            for (int k = 0, i = a; k < m; k++)
            {
                float t = k / (float)(m - 1), at = t * length;
                while (i < e - 1 && along[i - a + 1] < at) i++;
                float part = Mathf.Clamp01((at - along[i - a]) / Mathf.Max(0.01f, along[i - a + 1] - along[i - a]));
                Vector3 g = Vector3.Lerp(pts[i], pts[i + 1], part);
                float arc = top.y - drop * t * t;                                 // thrown level off the lip: a parabola, above the straight line down
                float y = k == 0 || k == m - 1 ? arc : Mathf.Max(arc, g.y + lift);
                mid[k] = new Vector3(g.x, y, g.z);
            }
            var time = new float[m];
            float gravity = Mathf.Max(5f, Mathf.Abs(Physics.gravity.y));
            for (int k = 1; k < m; k++)
            {
                float speed = Mathf.Sqrt(9f + 2f * gravity * 0.6f * Mathf.Max(0f, top.y - (mid[k].y + mid[k - 1].y) / 2f));
                time[k] = time[k - 1] + Vector3.Distance(mid[k], mid[k - 1]) / speed;
            }
            //          width, out,  bulge, tiles across, tiles a second, tint,                                  which texture
            AddSheet(c, plan.Id, a, mid, time, width * 1.00f, 0.00f, 0.05f, 1.0f, 0.55f, new Color(0.66f, 0.80f, 0.88f, 0.80f), 0);
            AddSheet(c, plan.Id, a, mid, time, width * 0.96f, 0.22f, 0.09f, 1.6f, 0.80f, new Color(0.92f, 0.97f, 1.00f, 0.95f), 1);
            AddSheet(c, plan.Id, a, mid, time, width * 1.06f, 0.50f, 0.13f, 1.0f, 1.05f, new Color(1.00f, 1.00f, 1.00f, 0.70f), 2);
            if (drop >= 3f) AddSpray(c, plan.Id, top, mid[Mathf.Min(m - 1, 3)] - top, foot, width, drop, time[m - 1]);
            c.Falls++;
        }

        private static void AddSheet(ChunkRt c, string id, int a, Vector3[] mid, float[] time, float width, float outward, float bulge, float tilesAcross, float rate, Color tint, int layer)
        {
            const int cols = 11;
            int m = mid.Length;
            var verts = new Vector3[m * cols]; var uvs = new Vector2[m * cols]; var colors = new Color[m * cols]; var tris = new int[(m - 1) * (cols - 1) * 6];
            float total = Mathf.Max(0.01f, time[m - 1]);
            for (int k = 0; k < m; k++)
            {
                Vector3 t = mid[Mathf.Min(k + 1, m - 1)] - mid[Mathf.Max(k - 1, 0)];
                var side = new Vector3(-t.z, 0f, t.x);
                side = side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right;
                Vector3 normal = Vector3.Cross(t.normalized, side);
                if (normal.y < 0f) normal = -normal;
                float down = k / (float)(m - 1), fell = time[k] / total;
                float open = Mathf.SmoothStep(0f, 1f, Mathf.Min(down * 5f, (1f - down) * 12f + 0.25f));      // tight on the lip, loose in the air
                float half = width * 0.5f * Mathf.Lerp(0.92f, 1.10f, fell);                                   // the sheet spreads as it falls
                for (int x = 0; x < cols; x++)
                {
                    float u = x / (float)(cols - 1), s1 = u * 2f - 1f;
                    float ripple = (Mathf.PerlinNoise(u * 3.3f + layer * 7.7f, time[k] * 2.3f + layer * 3.1f) - 0.5f) * width * 0.16f;
                    float push = (outward + width * bulge * (1f - s1 * s1) + ripple * fell) * open;
                    verts[k * cols + x] = mid[k] + side * (s1 * half) + normal * push;
                    uvs[k * cols + x] = new Vector2(u * tilesAcross, time[k] * rate + layer * 0.37f);
                    // glassy where it bends over the lip, white once it has broken up
                    float white = Mathf.Clamp01(fell * 2.2f);
                    Color col = Color.Lerp(new Color(0.55f, 0.72f, 0.80f, layer == 0 ? 0.75f : 0.25f), Color.white, white);
                    col.a *= Mathf.Clamp01((1f - down) * 14f + 0.35f) * (layer == 2 ? Mathf.Clamp01(fell * 1.8f) : 1f);
                    colors[k * cols + x] = col;
                    if (k < m - 1 && x < cols - 1)
                    {
                        int q = (k * (cols - 1) + x) * 6, p = k * cols + x;
                        tris[q] = p; tris[q + 1] = p + cols; tris[q + 2] = p + 1;
                        tris[q + 3] = p + 1; tris[q + 4] = p + cols; tris[q + 5] = p + cols + 1;
                    }
                }
            }
            var mesh = new Mesh { name = $"betterlakes_stream_{id}_fall{a}_{layer}", vertices = verts, uv = uvs, colors = colors, triangles = tris };
            mesh.MarkDynamic();
            mesh.RecalculateBounds();
            c.Owned.Add(mesh);
            var go = new GameObject(mesh.name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mat = new Material(sheetShader!) { mainTexture = sheetTexs![layer] };
            c.SheetMeshes.Add(mesh); c.SheetUvs.Add(uvs); c.SheetNow.Add((Vector2[])uvs.Clone());
            mat.renderQueue += layer;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat; mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            c.Owned.Add(mat); c.Owned.Add(go);
            c.Sheets.Add(mat); c.SheetRates.Add(rate); c.SheetTints.Add(tint);
            c.SheetMiddles.Add(mid[m / 2]);
        }

        /// <summary>Water that comes loose at the lip and falls beside and in front of the sheets, and the churn where it lands.</summary>
        private static void AddSpray(ChunkRt c, string id, Vector3 top, Vector3 dir, Vector3 foot, float width, float drop, float fall)
        {
            EnsureMistMaterial(c);
            Vector3 flat = new Vector3(foot.x - top.x, 0f, foot.z - top.z);
            float gravity = Mathf.Max(5f, Mathf.Abs(Physics.gravity.y)), air = Mathf.Sqrt(2f * drop / gravity);
            Quaternion look = flat.sqrMagnitude > 0.01f ? Quaternion.LookRotation(flat.normalized) : Quaternion.identity;
            ParticleSystem ps = NewParticles(c, $"betterlakes_stream_{id}_spray", top + Vector3.up * 0.15f, look, 420);
            ParticleSystem.MainModule main = ps.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(air * 0.75f, air * 1.02f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(flat.magnitude / air * 0.85f, flat.magnitude / air * 1.20f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.42f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 1f, 1f, 0.30f), new Color(0.85f, 0.94f, 1f, 0.65f));
            main.gravityModifier = 1f;
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box; shape.scale = new Vector3(width * 1.02f, 0.25f, 0.5f); shape.randomDirectionAmount = 0.05f;
            ParticleSystemRenderer pr = ps.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = ParticleSystemRenderMode.Stretch; pr.velocityScale = 0.07f; pr.lengthScale = 2.2f;
            c.Mists.Add(ps); c.MistDrops.Add(-Mathf.Min(150f, 40f + width * 7f));
            SetMistRate(ps, c.MistDrops[c.MistDrops.Count - 1]);
            ps.Play();

            ParticleSystem churn = NewParticles(c, $"betterlakes_stream_{id}_churn", foot + Vector3.up * 0.12f, Quaternion.identity, 120);
            main = churn.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.9f, 2.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 2.0f);
            main.startSize = new ParticleSystem.MinMaxCurve(1.2f, 3.2f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = new Color(1f, 1f, 1f, 0.42f);
            main.gravityModifier = 0f;
            shape = churn.shape;
            shape.shapeType = ParticleSystemShapeType.Hemisphere; shape.radius = width * 0.45f; shape.rotation = new Vector3(-90f, 0f, 0f);
            ParticleSystem.ColorOverLifetimeModule fade = churn.colorOverLifetime;
            fade.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                         new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0f, 1f) });
            fade.color = grad;
            c.Mists.Add(churn); c.MistDrops.Add(-Mathf.Min(45f, 14f + width * 2f));
            SetMistRate(churn, c.MistDrops[c.MistDrops.Count - 1]);
            churn.Play();
        }

        private static ParticleSystem NewParticles(ChunkRt c, string name, Vector3 at, Quaternion look, int max)
        {
            var go = new GameObject(name);
            go.transform.position = at; go.transform.rotation = look;
            c.Owned.Add(go);
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = ps.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World; main.maxParticles = max;
            ParticleSystemRenderer r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = c.MistMat; r.sortMode = ParticleSystemSortMode.Distance;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return ps;
        }

        private static void EnsureMistMaterial(ChunkRt c)
        {
            if (c.MistMat != null) return;
            c.MistMat = new Material(sheetShader!) { mainTexture = mistTex };
            c.MistMat.renderQueue += 3;
            c.Owned.Add(c.MistMat);
        }

        private static void AddMist(ChunkRt c, Vector3 at, float drop, float width, string id)
        {
            var go = new GameObject($"betterlakes_stream_{id}_mist");
            go.transform.position = at;
            c.Owned.Add(go);
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = ps.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 2.8f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f, 1f + drop * 0.04f);
            main.startSize = new ParticleSystem.MinMaxCurve(1f, 2f + drop * 0.05f);
            main.startColor = new Color(1f, 1f, 1f, 0.12f);
            main.gravityModifier = -0.02f;
            main.maxParticles = 300;
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Hemisphere;
            shape.radius = Mathf.Max(0.8f, width * 0.35f);
            shape.rotation = new Vector3(-90f, 0f, 0f);
            ParticleSystemRenderer r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = c.MistMat;
            r.sortMode = ParticleSystemSortMode.Distance;
            c.Mists.Add(ps); c.MistDrops.Add(drop);
            SetMistRate(ps, drop);
            ps.Play();
        }

        private static void SetMistRate(ParticleSystem ps, float drop)
        {
            ParticleSystem.EmissionModule em = ps.emission;
            em.rateOverTime = drop < 0f ? Mathf.Min(1.5f, WaterSettings.MistAmount) * -drop : WaterSettings.MistAmount * Mathf.Min(40f, 2f + drop);   // below zero: a plain rate (spray, churn)
        }

        private static void EnsureAssets()
        {
            if (sheetShader == null)
            {
                foreach (string name in new[] { "Sprites/Default", "Legacy Shaders/Particles/Alpha Blended", "UI/Default", "Particles/Standard Unlit" })
                {
                    sheetShader = Shader.Find(name);
                    if (sheetShader != null) { Log.Info($"streams: falls use shader '{name}'"); break; }
                }
                if (sheetShader == null) throw new InvalidOperationException("no shader for the falls");
            }
            if (sheetTexs == null) sheetTexs = new[] { SheetTexture(0), SheetTexture(1), SheetTexture(2) };
            if (mistTex == null)
            {
                const int size = 64;
                mistTex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                float half = (size - 1) / 2f;
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float d = Mathf.Sqrt((x - half) * (x - half) + (y - half) * (y - half)) / half;
                        float al = Mathf.Clamp01(1f - d);
                        mistTex.SetPixel(x, y, new Color(1f, 1f, 1f, al * al));
                    }
                mistTex.Apply();
            }
        }

        /// <summary>One sheet's water, seamless up and down, with ragged edges. 0: the body, soft and nearly closed. 1: fine threads. 2: loose white clumps with air between them.</summary>
        private static Texture2D SheetTexture(int layer)
        {
            const int w = 128, h = 256;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float t = y / (float)h;
                for (int x = 0; x < w; x++)
                {
                    float u = x / (float)(w - 1);
                    float n = Mathf.Lerp(Water(layer, x, y), Water(layer, x, y - h), t);
                    float rag = Mathf.Lerp(Mathf.PerlinNoise(y * 0.045f + 20f * layer, u < 0.5f ? 3.3f : 9.1f), Mathf.PerlinNoise((y - h) * 0.045f + 20f * layer, u < 0.5f ? 3.3f : 9.1f), t);
                    float edge = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Mathf.Min(u, 1f - u) - 0.10f * rag) * (layer == 1 ? 14f : 9f)));
                    float al = layer == 0 ? 0.50f + 0.50f * Mathf.Clamp01((n - 0.30f) * 2.0f)
                             : layer == 1 ? Mathf.Clamp01((n - 0.47f) * 4.5f)
                                          : Mathf.Clamp01((n - 0.52f) * 5.0f);
                    float shade = layer == 0 ? Mathf.Lerp(0.72f, 1f, Mathf.Clamp01((n - 0.25f) * 1.8f)) : 1f;
                    px[y * w + x] = new Color(shade, shade, shade, edge * al);
                }
            }
            tex.SetPixels(px);
            tex.Apply(true);
            return tex;
        }

        private static float Water(int layer, float x, float y) =>
            layer == 0 ? Mathf.PerlinNoise(x * 0.10f + 3.1f, y * 0.018f + 50f) * 0.65f + Mathf.PerlinNoise(x * 0.35f + 11f, y * 0.045f + 50f) * 0.35f
            : layer == 1 ? Mathf.PerlinNoise(x * 0.42f + 31f, y * 0.016f + 70f) * 0.55f + Mathf.PerlinNoise(x * 0.13f + 7f, y * 0.040f + 70f) * 0.45f
                         : Mathf.PerlinNoise(x * 0.085f + 61f, y * 0.040f + 90f) * 0.60f + Mathf.PerlinNoise(x * 0.30f + 43f, y * 0.110f + 90f) * 0.40f;

        // ------------------------------------------------------------------ every frame

        private static float lastMist = -1f, lastVolume = -1f;

        public static void Update(float dt)
        {
            if (dead || Streams.Count == 0) return;
            try
            {
                float mist = WaterSettings.MistAmount, volume = WaterSettings.FallVolume;
                bool refresh = mist != lastMist || volume != lastVolume;
                lastMist = mist; lastVolume = volume;
                scroll += dt * WaterSettings.Flow / 2.5f;             // seconds of fall: the sheets' own rates are tiles a second
                if (scroll > 2000f) scroll -= 2000f;              // every rate is a multiple of 0.05: 2000 s is a whole number of tiles
                float alpha = WaterSettings.Opacity;
                Camera? cam = Camera.main;
                Light? sun = EnvMan.instance != null ? EnvMan.instance.m_dirLight : null;
                // the scene's brightness, read only and without its tint: ambient plus some of the sun
                Color amb = RenderSettings.ambientLight;
                float lum = amb.r * 0.3f + amb.g * 0.59f + amb.b * 0.11f;
                if (sun != null) lum += (sun.color.r * 0.3f + sun.color.g * 0.59f + sun.color.b * 0.11f) * sun.intensity * 0.55f;
                lum = Mathf.Clamp(lum, 0.05f, 1.1f);
                var light = new Color(lum * 0.96f, lum * 0.99f, lum, 1f);
                foreach (StreamRt rt in Streams.Values)
                    foreach (ChunkRt c in rt.State)
                    {
                        if (!c.Built) continue;
                        for (int i = 0; i < c.Sheets.Count; i++)
                        {
                            if (c.Sheets[i] == null) continue;
                            float fogKeep = 1f;
                            if (cam != null && RenderSettings.fog)
                            {
                                float d = Vector3.Distance(cam.transform.position, c.SheetMiddles[i]) * RenderSettings.fogDensity;
                                fogKeep = RenderSettings.fogMode == FogMode.ExponentialSquared ? Mathf.Exp(-d * d) : Mathf.Exp(-d);
                            }
                            Color col = Color.Lerp(RenderSettings.fogColor, light, fogKeep);
                            Color tint = c.SheetTints[i];
                            c.Sheets[i].color = new Color(col.r * tint.r, col.g * tint.g, col.b * tint.b, Mathf.Clamp01(alpha * 1.25f) * tint.a * Mathf.Lerp(0.4f, 1f, fogKeep));
                            // the pattern is moved on the mesh: Sprites/Default, the shader the game has, ignores a material's texture offset (so 0.12.0's falls stood still)
                            float shift = Mathf.Repeat(scroll * c.SheetRates[i], 1f);
                            Vector2[] laid = c.SheetUvs[i], now = c.SheetNow[i];
                            for (int q = 0; q < laid.Length; q++) now[q] = new Vector2(laid[q].x, laid[q].y - shift);
                            c.SheetMeshes[i].uv = now;
                        }
                        if (c.MistMat != null) c.MistMat.color = new Color(light.r, light.g, light.b, 1f);
                        if (refresh)
                        {
                            for (int i = 0; i < c.Mists.Count; i++) if (c.Mists[i] != null) SetMistRate(c.Mists[i], c.MistDrops[i]);
                            if (c.Sound != null) c.Sound.volume = volume;
                        }
                    }
            }
            catch (Exception ex)
            {
                dead = true;                                   // a visual that throws once does not throw every frame
                Log.Warn($"streams: drawing stopped after an error: {ex.Message}");
            }
        }

        /// <summary>One line per stream for the console and the tab.</summary>
        public static string Describe()
        {
            int built = 0, total = 0;
            foreach (StreamRt rt in Streams.Values) { total += rt.Chunks.Length; foreach (ChunkRt c in rt.State) if (c.Built) built++; }
            return $"{Streams.Count} stream(s), {built} of {total} chunk(s) built" + (dead ? " (switched off by an error)" : "");
        }
    }
}
