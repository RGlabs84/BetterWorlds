using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core.Maps;
using UnityEngine;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// Deep North pack ice.
    /// <para>
    /// DESIGN: the floes are a pure, deterministic function of (world seed, ZNet time). Every client computes the same floes at the same
    /// places without any networking, spawns plain renderers (no collider, no Rigidbody, no ZDO) for the ones near the local player and
    /// moves them with a closed-form formula, so nothing is simulated and nothing can push a player or an object around.
    /// Hull damage is done only by the owner of the ship the local player is aboard, so a ship is never hit twice or by ice only somebody
    /// else can see.
    /// </para>
    /// <para>
    /// WHERE: in the Deep North the game itself has (<see cref="DeepNorthArea"/>): the cold map, or the painted biome map of a world created by 0.11.2 or later, when the world's
    /// <c>IsDeepnorth</c> reads one; the game's own ring otherwise, exactly as before.
    /// </para>
    /// </summary>
    public static class IceFloeManager
    {
        public static bool Enabled = true;
        public static float Density = 0.6f;
        public static float DriftSpeed = 0.2f;
        public static bool HullDamageEnabled = true;
        public static float HullDamageMultiplier = 1.5f;

        private const float CellSize = 160f;
        private const int CellRadius = 2;            // cells around the player that are generated
        private const float ViewRadius = 300f;       // floes farther than this are not rendered
        private const int FloesPerCell = 3;
        private const int CellsPerRefresh = 3;       // new cells built per frame (each samples the terrain once per floe)
        private const int MaxActiveAtFullDensity = 24;
        private const float RefreshSeconds = 1.5f;
        private const float EdgeFadeMetres = 14f;
        private const float WaterY = 30f;
        private const float ShipRadius = 3.5f;

        private sealed class FloeSeed
        {
            public float Ox, Oz;                      // origin of the owning cell
            public float Bx, Bz;                      // start position inside the cell
            public float Vx, Vz;                      // drift (m/s), before the DriftSpeed multiplier
            public float Radius, YScale;
            public float Rot0, RotSpeed;
            public float Rank;                        // 0..1: shown while Rank < Density
        }

        private sealed class Cell
        {
            public int Cx, Cz;
            public FloeSeed[] Floes = Array.Empty<FloeSeed>();
        }

        private sealed class ActiveFloe
        {
            public GameObject Root = null!;
            public FloeSeed Seed = null!;
            public Vector3 Pos;
            public Vector3 Vel;
            public float Scale;
            public bool Visible;
            public float NextWaterCheck;
            public bool Shallow;
        }

        private static readonly Dictionary<long, Cell> Cells = new Dictionary<long, Cell>();
        private static readonly List<ActiveFloe> Active = new List<ActiveFloe>();
        private static readonly List<ActiveFloe> Spare = new List<ActiveFloe>();
        private static readonly List<KeyValuePair<float, FloeSeed>> Candidates = new List<KeyValuePair<float, FloeSeed>>();

        private static Material? _iceMaterial;
        private static Mesh? _floeMesh;
        private static float _nextRefresh;
        private static Vector3 _lastRefreshPos = new Vector3(float.MaxValue, 0f, 0f);
        private static float _lastShipHit;
        private static int _seed;

        public static int ActiveCount => Active.Count;

        /// <summary>Forget the generated cells (their drift was taken from the current field, which just changed).</summary>
        public static void InvalidateCells()
        {
            Cells.Clear();
            _nextRefresh = 0f;
        }

        /// <summary>Destroys every floe object, forgets the generated cells and frees the shared mesh / material.</summary>
        public static void ClearAll()
        {
            foreach (var f in Active) DestroyFloe(f);
            foreach (var f in Spare) DestroyFloe(f);
            Active.Clear();
            Spare.Clear();
            Cells.Clear();
            Candidates.Clear();
            _lastRefreshPos = new Vector3(float.MaxValue, 0f, 0f);
            _nextRefresh = 0f;
            if (_iceMaterial != null) UnityEngine.Object.Destroy(_iceMaterial);
            if (_floeMesh != null) UnityEngine.Object.Destroy(_floeMesh);
            _iceMaterial = null;
            _floeMesh = null;
        }

        public static void Update(float dt, Vector3 playerPos)
        {
            if (!Enabled || WorldGenerator.instance == null || WorldGenerator.instance.m_world == null)
            {
                if (Active.Count > 0 || Cells.Count > 0) ClearAll();
                return;
            }

            float now = Time.time;
            double t = DriftSampling.WorldTime();

            Vector3 moved = playerPos - _lastRefreshPos;
            if (now >= _nextRefresh || moved.x * moved.x + moved.z * moved.z > 60f * 60f)
            {
                _nextRefresh = now + RefreshSeconds;
                _lastRefreshPos = playerPos;
                Refresh(playerPos, t, now);
            }

            for (int i = 0; i < Active.Count; i++)
            {
                MoveFloe(Active[i], t, now);
            }

            if (HullDamageEnabled) CheckShip(now);
        }

        // ---------------------------------------------------------------- generation

        private static void Refresh(Vector3 player, double t, float now)
        {
            _seed = WorldGenerator.instance.m_world.m_seed;
            Candidates.Clear();
            int built = 0;
            bool incomplete = false;

            // Only near (or in) the Deep North; a removed Deep North has no ice.
            bool mapped = DeepNorthArea.MapDriven;
            bool near = !PolarWorldgen.Current.RemoveDeepNorth && (mapped || PolarWorldgen.DeepNorthRing(player.x, player.z) > -(ViewRadius + CellSize));
            if (near && player.y <= 40f)
            {
                int pcx = Mathf.FloorToInt(player.x / CellSize);
                int pcz = Mathf.FloorToInt(player.z / CellSize);
                for (int cz = pcz - CellRadius; cz <= pcz + CellRadius; cz++)
                {
                    for (int cx = pcx - CellRadius; cx <= pcx + CellRadius; cx++)
                    {
                        if (mapped ? !DeepNorthArea.CellTouches(cx * CellSize, cz * CellSize, CellSize) : PolarWorldgen.DeepNorthRing((cx + 0.5f) * CellSize, (cz + 0.5f) * CellSize) < -CellSize) continue;
                        // Building a cell costs terrain samples: at most CellsPerRefresh new cells per call, the rest on the following frames.
                        if (!HaveCell(cx, cz) && built >= CellsPerRefresh) { incomplete = true; continue; }
                        if (!HaveCell(cx, cz)) built++;
                        Cell cell = GetCell(cx, cz);
                        foreach (FloeSeed seed in cell.Floes)
                        {
                            if (seed.Rank >= Density) continue;
                            Vector3 p = PositionAt(seed, t, out float scale);
                            if (scale <= 0.05f) continue;
                            float dx = p.x - player.x, dz = p.z - player.z;
                            float d2 = dx * dx + dz * dz;
                            if (d2 > ViewRadius * ViewRadius) continue;
                            if (!DeepNorthArea.Contains(p.x, p.z, mapped)) continue;
                            Candidates.Add(new KeyValuePair<float, FloeSeed>(d2, seed));
                        }
                    }
                }
                TrimCells(pcx, pcz);
            }

            if (incomplete) _nextRefresh = now;   // continue with the next cells on the next frame
            Candidates.Sort((a, b) => a.Key.CompareTo(b.Key));
            int max = Mathf.Clamp(Mathf.RoundToInt(Density * MaxActiveAtFullDensity), 0, MaxActiveAtFullDensity);
            int want = Math.Min(max, Candidates.Count);

            // Keep floes that are still wanted, recycle the rest.
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                ActiveFloe f = Active[i];
                int idx = -1;
                for (int c = 0; c < want; c++)
                {
                    if (ReferenceEquals(Candidates[c].Value, f.Seed)) { idx = c; break; }
                }
                if (idx < 0 || f.Root == null)
                {
                    Retire(f);
                    Active.RemoveAt(i);
                }
            }

            for (int c = 0; c < want; c++)
            {
                FloeSeed seed = Candidates[c].Value;
                bool have = false;
                for (int i = 0; i < Active.Count; i++)
                {
                    if (ReferenceEquals(Active[i].Seed, seed)) { have = true; break; }
                }
                if (!have)
                {
                    ActiveFloe? f = Acquire(seed);
                    if (f != null) Active.Add(f);
                }
            }
        }

        private static bool HaveCell(int cx, int cz) => Cells.ContainsKey(((long)cx << 32) ^ (uint)cz);

        private static Cell GetCell(int cx, int cz)
        {
            long key = ((long)cx << 32) ^ (uint)cz;
            if (Cells.TryGetValue(key, out Cell cell)) return cell;

            cell = new Cell { Cx = cx, Cz = cz };
            var rng = new System.Random(unchecked(_seed * 73856093 ^ cx * 19349663 ^ cz * 83492791));
            float ox = cx * CellSize, oz = cz * CellSize;

            // Drift of the cell: the procedural current at its centre at t = 0, so every client agrees.
            // Season 0 and surge 1 on purpose (not WeatherLink): a cell is made once, when a client first needs it, so a season or a storm read here would differ from client to client.
            FieldSample s = CurrentField.Evaluate(ox + CellSize * 0.5f, oz + CellSize * 0.5f, _seed, 0.0, 0, 1.0f, WorldProbe.Instance, CurrentField.ActiveSettings);

            var list = new List<FloeSeed>(FloesPerCell);
            for (int i = 0; i < FloesPerCell; i++)
            {
                var f = new FloeSeed
                {
                    Ox = ox,
                    Oz = oz,
                    Bx = (float)rng.NextDouble() * CellSize,
                    Bz = (float)rng.NextDouble() * CellSize,
                    Radius = 4f + (float)rng.NextDouble() * 8f,
                    YScale = 0.6f + (float)rng.NextDouble() * 0.8f,
                    Rot0 = (float)rng.NextDouble() * 360f,
                    RotSpeed = ((float)rng.NextDouble() - 0.5f) * 4f,
                    Rank = (float)rng.NextDouble()
                };
                float mult = 0.8f + (float)rng.NextDouble() * 0.5f;
                f.Vx = s.X * mult;
                f.Vz = s.Z * mult;

                // Deep water only (sampled once at the start position; drifting floes are re-checked while active).
                float h = WorldGenerator.instance.GetHeight(ox + f.Bx, oz + f.Bz);
                if (h < 22f) list.Add(f);
            }
            cell.Floes = list.ToArray();
            Cells[key] = cell;
            return cell;
        }

        private static void TrimCells(int pcx, int pcz)
        {
            if (Cells.Count <= (2 * CellRadius + 1) * (2 * CellRadius + 1) * 3) return;
            List<long>? drop = null;
            foreach (var kv in Cells)
            {
                if (Math.Abs(kv.Value.Cx - pcx) > CellRadius + 2 || Math.Abs(kv.Value.Cz - pcz) > CellRadius + 2)
                    (drop ??= new List<long>()).Add(kv.Key);
            }
            if (drop != null) foreach (long k in drop) Cells.Remove(k);
        }

        // ---------------------------------------------------------------- motion

        /// <summary>Closed-form position of a floe at world time <paramref name="t"/>; wraps inside its cell and shrinks to nothing at the wrap.</summary>
        private static Vector3 PositionAt(FloeSeed f, double t, out float scale)
        {
            double k = DriftSpeed;
            double lx = (f.Bx + f.Vx * k * t) % CellSize;
            double lz = (f.Bz + f.Vz * k * t) % CellSize;
            if (lx < 0) lx += CellSize;
            if (lz < 0) lz += CellSize;

            float ex = Mathf.Min((float)lx, CellSize - (float)lx);
            float ez = Mathf.Min((float)lz, CellSize - (float)lz);
            float fade = Mathf.Clamp01(Mathf.Min(ex, ez) / EdgeFadeMetres);
            scale = fade * fade * (3f - 2f * fade);
            return new Vector3(f.Ox + (float)lx, WaterY, f.Oz + (float)lz);
        }

        private static void MoveFloe(ActiveFloe f, double t, float now)
        {
            if (f.Root == null) return;
            f.Pos = PositionAt(f.Seed, t, out f.Scale);
            f.Vel = new Vector3(f.Seed.Vx, 0f, f.Seed.Vz) * DriftSpeed;

            if (now >= f.NextWaterCheck)
            {
                f.NextWaterCheck = now + 1f + (f.Seed.Rank * 0.5f);
                f.Shallow = WorldGenerator.instance.GetHeight(f.Pos.x, f.Pos.z) >= 24f || !DeepNorthArea.Contains(f.Pos.x, f.Pos.z, DeepNorthArea.MapDriven);
            }

            bool show = !f.Shallow && f.Scale > 0.02f;
            if (show != f.Visible)
            {
                f.Visible = show;
                f.Root.SetActive(show);
            }
            if (!show) return;

            Transform tr = f.Root.transform;
            tr.position = f.Pos;
            tr.rotation = Quaternion.Euler(0f, f.Seed.Rot0 + (float)((f.Seed.RotSpeed * t) % 360.0), 0f);
            float r = f.Seed.Radius * f.Scale;
            tr.localScale = new Vector3(r, f.Seed.YScale * f.Scale, r);
        }

        // ---------------------------------------------------------------- pooling

        private static ActiveFloe? Acquire(FloeSeed seed)
        {
            if (!EnsureAssets()) return null;
            ActiveFloe f;
            if (Spare.Count > 0)
            {
                f = Spare[Spare.Count - 1];
                Spare.RemoveAt(Spare.Count - 1);
                if (f.Root == null) return Acquire(seed);
            }
            else
            {
                var go = new GameObject("BetterWorlds_IceFloe");
                go.AddComponent<MeshFilter>().sharedMesh = _floeMesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = _iceMaterial;
                f = new ActiveFloe { Root = go };
            }
            f.Seed = seed;
            f.Visible = false;
            f.Shallow = false;
            f.NextWaterCheck = 0f;
            f.Root.SetActive(false);
            return f;
        }

        private static void Retire(ActiveFloe f)
        {
            if (f.Root == null) return;
            f.Root.SetActive(false);
            f.Visible = false;
            if (Spare.Count < 32) Spare.Add(f);
            else UnityEngine.Object.Destroy(f.Root);
        }

        private static void DestroyFloe(ActiveFloe f)
        {
            if (f.Root != null) UnityEngine.Object.Destroy(f.Root);
        }

        // ---------------------------------------------------------------- hull damage (owner only)

        private static void CheckShip(float now)
        {
            if (now - _lastShipHit < 1.5f) return;
            Player? player = Player.m_localPlayer;
            Ship? ship = Ship.GetLocalShip();
            if (player == null || ship == null || !ship.IsPlayerInBoat(player)) return;

            ZNetView? nview = ship.m_nview;
            Rigidbody? body = ship.m_body;
            if (nview == null || body == null || !nview.IsValid() || !nview.IsOwner()) return;

            Vector3 shipPos = ship.transform.position;
            for (int i = 0; i < Active.Count; i++)
            {
                ActiveFloe f = Active[i];
                if (!f.Visible || f.Scale < 0.6f) continue;

                float dx = shipPos.x - f.Pos.x, dz = shipPos.z - f.Pos.z;
                float reach = f.Seed.Radius * f.Scale + ShipRadius;
                if (dx * dx + dz * dz > reach * reach) continue;

                Vector3 relVel = body.linearVelocity - f.Vel;
                relVel.y = 0f;
                float impact = relVel.magnitude;
                if (impact <= 1.8f) continue;

                _lastShipHit = now;
                float damage = (impact - 1.2f) * 14f * HullDamageMultiplier;
                var hit = new HitData
                {
                    m_point = f.Pos,
                    m_dir = relVel.normalized,
                    m_hitType = HitData.HitType.Impact
                };
                hit.m_damage.m_blunt = damage;

                IDestructible? destructible = ship.m_destructible;
                if (destructible is UnityEngine.Object o && o == null) destructible = null;
                destructible?.Damage(hit);

                // small bump, bounded: at most 0.6 m/s of velocity change, owner only
                Vector3 push = new Vector3(dx, 0f, dz);
                if (push.sqrMagnitude > 1e-4f) body.AddForce(push.normalized * 0.6f, ForceMode.VelocityChange);

                if (DamageText.instance != null)
                {
                    DamageText.instance.ShowText(DamageText.TextType.Normal, shipPos + Vector3.up * 2f, $"ICE IMPACT! {Mathf.RoundToInt(damage)}", true);
                }
                return;
            }
        }

        // ---------------------------------------------------------------- assets

        private static bool EnsureAssets()
        {
            if (_floeMesh == null) _floeMesh = CreateDiscMesh(12);
            if (_iceMaterial == null)
            {
                Shader? shader = Shader.Find("Custom/Piece") ?? Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                if (shader == null) return false;
                _iceMaterial = new Material(shader);
                if (_iceMaterial.HasProperty("_Color")) _iceMaterial.color = new Color(0.88f, 0.94f, 1.0f, 0.95f);
            }
            return true;
        }

        private static Mesh CreateDiscMesh(int segments)
        {
            var mesh = new Mesh { name = "ProceduralIceFloe" };
            var verts = new List<Vector3> { new Vector3(0f, 0.2f, 0f) };
            var tris = new List<int>();

            for (int i = 0; i < segments; i++)
            {
                float angle = (float)i / segments * Mathf.PI * 2f;
                float r = 1.0f + 0.15f * Mathf.Sin(angle * 3f);
                verts.Add(new Vector3(Mathf.Cos(angle) * r, 0f, Mathf.Sin(angle) * r));
            }
            for (int i = 1; i <= segments; i++)
            {
                int next = (i % segments) + 1;
                tris.Add(0);
                tris.Add(next);
                tris.Add(i);
            }

            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
