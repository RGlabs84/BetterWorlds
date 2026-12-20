using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Live radial sculpt brush. Edits go into each zone's TerrainComp (persistent, replicated through the zone's ZDO, exactly like a hoe),
/// not into the worldgen profile, so they are allowed on a frozen world - but only for the host / an admin (<see cref="StudioAuthority"/>).
///
/// Cost control: vertices are edited at 10 Hz and the zone is rebuilt by a coalesced delayed Poke; the TerrainComp is serialised and
/// pushed to the network at ~1.7 Hz and once when the stroke ends (not every frame, which flooded the ZDO layer).
/// </summary>
public static class SculptBrush
{
    public enum Mode { Raise, Lower, Level, Smooth }

    public static bool Active { get; set; }
    public static Mode CurrentMode { get; set; } = Mode.Raise;
    public static float Radius { get; set; } = 16f;               // metres, 4..64
    /// <summary>Metres per second at the brush centre (Raise / Lower), or the pull rate toward the target (Level / Smooth).</summary>
    public static float Strength { get; set; } = 4f;
    public static float TargetLevelHeight { get; set; } = 35f;     // absolute metres for Level mode

    public static Vector3 LastHitPoint { get; private set; }
    public static bool HasHitPoint { get; private set; }
    public static bool StrokeActive => strokeActive;

    /// <summary>The hold-key ([Studio] LocalSculptKey in the Lands config; default U, because the old default G is the game's radial menu).</summary>
    public static KeyCode SculptKey => LandsKeys.LocalSculpt;
    private const float TickInterval = 0.1f;
    private const float SaveInterval = 0.6f;

    private static bool strokeActive;
    private static float accum;
    private static float sinceSave;
    private static readonly Dictionary<Heightmap, TerrainComp> Dirty = new();
    private static readonly List<Heightmap> Candidates = new();

    /// <summary>Called every frame from the Lands plugin.</summary>
    public static void Tick(float deltaTime)
    {
        if (!Active)
        {
            if (strokeActive) EndStroke();
            HasHitPoint = false;
            return;
        }

        HasHitPoint = StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 300f);
        if (HasHitPoint) LastHitPoint = hit;

        bool wants = HasHitPoint && SculptKey != KeyCode.None && Input.GetKey(SculptKey) && !InputBlocked();
        if (!wants)
        {
            if (strokeActive) EndStroke();
            accum = 0f;
            return;
        }

        if (!strokeActive)
        {
            if (!TryAuthorize()) return;
            strokeActive = true;
            accum = 0f;
            sinceSave = 0f;
        }

        accum += deltaTime;
        sinceSave += deltaTime;
        if (accum >= TickInterval)
        {
            ApplyStroke(accum);
            accum = 0f;
        }
        if (sinceSave >= SaveInterval)
        {
            FlushSaves();
            sinceSave = 0f;
        }
    }

    private static float nextDeniedAt;

    /// <summary>
    /// Edit permission without a log line per frame: the stroke is polled every frame while the hold-key is held, and RequireEdit logs a warning on
    /// every denial, so a non-admin holding the key would flood the log. The denial is reported (log + on-screen note) at most every 3 s.
    /// </summary>
    private static bool TryAuthorize()
    {
        if (StudioAuthority.CanEditWorld) return true;
        float now = Time.unscaledTime;
        if (now >= nextDeniedAt)
        {
            nextDeniedAt = now + 3f;
            StudioAuthority.RequireEdit("Sculpt terrain");
        }
        return false;
    }

    /// <summary>One stroke step of the given duration at the current hit point (also used by the "single step" button).</summary>
    public static void ApplyStep(float seconds)
    {
        if (!HasHitPoint) return;
        if (!TryAuthorize()) return;
        ApplyStroke(Mathf.Max(0.01f, seconds));
        FlushSaves();
    }

    public static void Reset()
    {
        strokeActive = false;
        accum = 0f;
        sinceSave = 0f;
        Dirty.Clear();
        Candidates.Clear();
        HasHitPoint = false;
        Active = false;
        nextDeniedAt = 0f;
    }

    internal static bool InputBlocked()
    {
        try
        {
            if (GUIUtility.keyboardControl != 0) return true;
            if (Chat.instance != null && Chat.instance.HasFocus()) return true;
            if (Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible() || InventoryGui.IsVisible()) return true;
        }
        catch
        {
            // UI singletons may be mid-teardown; treat as blocked
            return true;
        }
        return false;
    }

    private static void EndStroke()
    {
        FlushSaves();
        strokeActive = false;
    }

    private static void FlushSaves()
    {
        if (Dirty.Count == 0) return;
        foreach (var pair in Dirty)
        {
            Heightmap hm = pair.Key;
            TerrainComp comp = pair.Value;
            if (hm == null || comp == null) continue;
            comp.m_operations++;
            comp.m_lastOpPoint = LastHitPoint;
            comp.m_lastOpRadius = Radius;
            comp.Save(false);
        }
        if (ClutterSystem.instance != null)
            ClutterSystem.instance.ResetGrass(LastHitPoint, Mathf.Max(Radius, 32f));
        Dirty.Clear();
    }

    private static void ApplyStroke(float seconds)
    {
        var all = Heightmap.s_heightmaps;
        if (all == null) return;

        Vector2 center = new Vector2(LastHitPoint.x, LastHitPoint.z);
        float delta = Strength * seconds;

        Candidates.Clear();
        foreach (Heightmap hm in all)
        {
            if (hm == null || hm.m_isDistantLod || hm.m_heights == null) continue;
            Vector3 p = hm.transform.position;
            float halfDiagonal = hm.m_width * hm.m_scale * 0.75f;
            if (Vector2.Distance(new Vector2(p.x, p.z), center) <= Radius + halfDiagonal) Candidates.Add(hm);
        }

        foreach (Heightmap hm in Candidates)
        {
            TerrainComp? compiler = TerrainEditHelper.PrepareCompiler(hm);
            if (compiler == null) continue;

            int stride = hm.m_width + 1;
            float[]? snapshot = CurrentMode == Mode.Smooth ? hm.m_heights.ToArray() : null;
            bool modified = false;

            for (int z = 0; z < stride; z++)
            {
                for (int x = 0; x < stride; x++)
                {
                    Vector3 worldPos = TerrainEditHelper.GetVertexWorldPos(hm, x, z);
                    float dist = Vector2.Distance(new Vector2(worldPos.x, worldPos.z), center);
                    if (dist >= Radius) continue;

                    float falloff = (Mathf.Cos((dist / Radius) * Mathf.PI) + 1f) * 0.5f;   // smooth bell
                    float current = worldPos.y;
                    float target = current;

                    switch (CurrentMode)
                    {
                        case Mode.Raise: target = current + delta * falloff; break;
                        case Mode.Lower: target = current - delta * falloff; break;
                        case Mode.Level:
                            target = Mathf.Lerp(current, TargetLevelHeight, Mathf.Clamp01(falloff * delta * 0.5f));
                            break;
                        case Mode.Smooth:
                        {
                            float avg = NeighbourAverage(snapshot!, stride, x, z) + hm.transform.position.y;
                            target = Mathf.Lerp(current, avg, Mathf.Clamp01(falloff * delta * 0.6f));
                            break;
                        }
                    }

                    if (Math.Abs(target - current) > 0.001f)
                    {
                        TerrainEditHelper.SetVertexWorldHeight(hm, compiler, x, z, target);
                        modified = true;
                    }
                }
            }

            if (modified)
            {
                Dirty[hm] = compiler;
                hm.Poke(1, false);   // delayed: all pokes of this frame collapse into one Regenerate in LateUpdate
            }
        }
    }

    private static float NeighbourAverage(float[] heights, int stride, int x, int z)
    {
        float sum = 0f;
        int n = 0;
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0) continue;
                int nx = x + dx, nz = z + dz;
                if (nx < 0 || nz < 0 || nx >= stride || nz >= stride) continue;
                sum += heights[nz * stride + nx];
                n++;
            }
        }
        return n == 0 ? heights[z * stride + x] : sum / n;
    }
}
