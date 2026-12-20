using System;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// WORLD-LEVEL terrain brush (design mode): raise, lower, flatten, smooth. It changes the world's GENERATED terrain (what every player and every
/// future player gets), not a zone's TerrainComp. Compare <see cref="SculptBrush"/>, which is a local touch-up that behaves like a hoe.
///
/// EVERY stroke edits the terrain DELTA layer (terrain_delta.png, <see cref="TerrainDeltaLayer"/>): the metres are added on top of the final generated
/// height (vanilla terrain, an imported heightmap.png, the elevation profile and the mountain ranges all come first). So an imported heightmap is never
/// rewritten by brushing, nothing has to be baked into a raster, nothing is re-quantised, and a stroke is a copy-on-write tile update (a few 64 x 64
/// tiles), not a clone of the whole heightmap. Bake the delta into the heightmap in the web studio if a single raster is wanted.
///
/// Every stroke tick publishes a new immutable snapshot (the ground changes under the cursor), and once the stroke ends and rests for a moment the PNG is
/// written and the edit is announced to design mode (<see cref="LandsDesign.Changed"/>), which rebuilds the terrain, regenerates the affected zones
/// and pushes the file to everyone connected. Host / admin only, design mode only.
/// </summary>
internal static class WorldBrush
{
    public static bool Active { get; set; }
    public static WorldBrushMode Mode { get; set; } = WorldBrushMode.Raise;
    public static float Radius { get; set; } = 40f;                // metres, 8..150
    public static float Strength { get; set; } = 6f;               // metres per second at the centre (Raise / Lower) or the pull rate (Level / Smooth)
    public static float TargetLevel { get; set; } = 35f;           // absolute metres for Level
    /// <summary>The hold-key ([Studio] WorldTerrainBrushKey in the Lands config; default H).</summary>
    public static KeyCode Key => LandsKeys.WorldTerrain;

    public const float MinRadius = 8f, MaxRadius = 150f;

    /// <summary>Metres between two pixel centres of the raster a stroke edits (the layer's own, or the size a new one gets).</summary>
    public static float PixelPitch(LandsWorldState state)
    {
        HeightmapParams p = state.Placement;
        int width = state.Delta != null ? state.Delta.Width : TerrainDeltaLayer.DefaultSizeFor(p.Side);
        return TerrainDeltaLayer.PixelMeters(p, width);
    }

    /// <summary>The radius a stroke really edits: <see cref="Radius"/>, raised to 1.5 pixels of the raster where a pixel is wider than the brush (big worlds; see <see cref="WorldBrushMath.MinRadiusInPixels"/>).</summary>
    public static float EffectiveRadius() => WorldBrushMath.EffectiveRadius(Radius, PixelPitch(LandsRuntime.State));

    public static Vector3 LastHit { get; private set; }
    public static bool HasHit { get; private set; }
    public static bool StrokeActive => strokeActive;
    public static string Status { get; private set; } = "";

    /// <summary>The file every stroke edits (never heightmap.png).</summary>
    public static string TargetFile => LandsLoader.DeltaFile;

    /// <summary>Edits that are published but not yet written / announced, as a world area (null with <see cref="PendingWhole"/> = everything).</summary>
    public static WorldRect? PendingArea
    {
        get
        {
            return DeltaWriter.PendingArea;
        }
    }

    public static bool HasPending => DeltaWriter.HasPending;
    public static string LastSaved => DeltaWriter.LastSaved;
    public static string LastError => DeltaWriter.LastError;

    /// <summary>One line for the tab when the live preview was skipped because the brush is too large; empty otherwise.</summary>
    public static string PreviewNote { get; private set; } = "";
    private const int MaxPreviewZones = 400;

    private const float TickInterval = 0.15f;
    private const float VisualInterval = 0.5f;

    private static readonly DeferredRasterWriter DeltaWriter = new(LandsLoader.DeltaFile);

    private static bool strokeActive;
    private static float accum;
    private static float nextVisual;
    private static WorldRect? visualRect;
    private static int strokeTick;           // counts stroke steps; seeds the dithered rounding (see DeltaLayerEditor.AddMetres)

    // working copy (main thread)
    private static DeltaLayerEditor? deltaEditor;
    private static TerrainDeltaLayer? deltaSource;

    /// <summary>Called every frame by the Lands plugin.</summary>
    public static void Tick(float deltaTime)
    {
        float now = Time.unscaledTime;
        DeltaWriter.Pump(now, strokeActive);

        if (!Active)
        {
            if (strokeActive) EndStroke();
            HasHit = false;
            return;
        }

        if (!LandsDesign.CanEditNow(out string reason))
        {
            Status = reason;
            if (strokeActive) EndStroke();
            HasHit = false;
            return;
        }

        HasHit = StudioRaycast.TryGetCrosshairHit(out Vector3 hit, 500f);
        if (HasHit) LastHit = hit;

        bool wants = HasHit && Key != KeyCode.None && Input.GetKey(Key) && !SculptBrush.InputBlocked();
        if (!wants)
        {
            if (strokeActive) EndStroke();
            accum = 0f;
            if (HasHit && !HasPending) Status = $"Ready: {LandsKeys.Hint(Key, LandsKeys.WorldTerrainId)} Edits {TargetFile}.";
            return;
        }

        if (!strokeActive) { strokeActive = true; accum = 0f; }
        accum += deltaTime;
        if (accum >= TickInterval)
        {
            ApplyStroke(accum);
            accum = 0f;
        }
        FlushVisual(now);
    }

    /// <summary>One stroke step at the aimed point (the "single step" button).</summary>
    public static void ApplyStep(float seconds)
    {
        if (!HasHit || !LandsDesign.CanEditNow(out _)) return;
        ApplyStroke(Mathf.Max(0.05f, seconds));
        EndStroke();
    }

    public static void Reset()
    {
        strokeActive = false;
        accum = 0f;
        visualRect = null;
        deltaEditor = null; deltaSource = null;
        HasHit = false;
        Active = false;
        Status = "";
        PreviewNote = "";
        DeltaWriter.Reset();
    }

    /// <summary>World unload: write what is pending while the world's folder is still active.</summary>
    public static void FlushOnUnload()
    {
        DeltaWriter.FlushBlocking();
    }

    private static void EndStroke()
    {
        strokeActive = false;
        FlushVisual(Time.unscaledTime, force: true);
    }

    // ------------------------------------------------------------------ one stroke tick

    private static void ApplyStroke(float seconds)
    {
        WorldGenerator? wg = WorldGenerator.instance;
        if (wg == null) return;
        LandsWorldState state = LandsRuntime.State;
        float now = Time.unscaledTime;
        Func<float, float, float> sample = (x, z) => wg.GetHeight(x, z);

        WorldRect? touched = StrokeOnDelta(state, sample, seconds, now);
        if (touched.HasValue)
        {
            visualRect = WorldRect.Union(visualRect, touched);
            Status = $"Editing {TargetFile}: {LandsDesign.Describe(PendingArea ?? touched)} will be regenerated when you let go.";
        }
    }

    private static WorldRect? StrokeOnDelta(LandsWorldState state, Func<float, float, float> sample, float seconds, float now)
    {
        // The editor continues from the layer WE last published; if anything else replaced the layer meanwhile (a file reload, a studio push), start over from it.
        bool sameLayer = ReferenceEquals(deltaSource, state.Delta) || (state.Delta == null && deltaSource != null && deltaSource.IsEmpty);
        if (deltaEditor == null || !sameLayer)
        {
            deltaEditor = state.Delta != null
                ? DeltaLayerEditor.From(state.Delta)
                : DeltaLayerEditor.CreateNew(TerrainDeltaLayer.DefaultSizeFor(state.Placement.Side), TerrainDeltaLayer.DefaultSizeFor(state.Placement.Side), state.Placement);
            deltaSource = state.Delta;
        }
        DeltaLayerEditor editor = deltaEditor;
        int tick = unchecked(++strokeTick);
        float radius = WorldBrushMath.EffectiveRadius(Radius, TerrainDeltaLayer.PixelMeters(editor.Parameters, editor.Width));
        WorldRect? r = WorldBrushMath.Stroke(editor.Parameters, editor.Width, editor.Height, LastHit.x, LastHit.z, radius, Mode, Strength, TargetLevel, seconds,
                                             sample, (px, py, change) => editor.AddMetres(px, py, change, tick));
        if (!r.HasValue) return null;

        TerrainDeltaLayer snap = editor.Snapshot();
        deltaSource = snap;
        LandsRuntime.Publish(LandsRuntime.State.With(delta: snap));
        DeltaWriter.Edited(() => { TerrainDeltaLayer frozen = snap; return () => frozen.EncodePng(); }, r, false, now);
        return r;
    }

    // ------------------------------------------------------------------ local preview

    /// <summary>
    /// While painting, rebuild the touched zones every half second so the ground follows the brush (the scheduler is asynchronous and cheap per frame).
    /// The authoritative rebuild, the object regeneration and the push to other players happen when the stroke is written and announced.
    /// </summary>
    private static void FlushVisual(float now, bool force = false)
    {
        if (!visualRect.HasValue) return;
        if (!force && now < nextVisual) return;
        if (TerrainEditHelper.IsRebuilding && !force) return;
        nextVisual = now + VisualInterval;

        AreaMath.ZoneRange(visualRect.Value, out int x0, out int x1, out int z0, out int z1);
        visualRect = null;
        long zoneCount = (long)(x1 - x0 + 1) * (z1 - z0 + 1);
        if (zoneCount > MaxPreviewZones)
        {
            // too many zones to rebuild while the mouse button is down: say so, or the stroke looks like it does nothing
            PreviewNote = $"Live preview skipped ({zoneCount} zones in one step, the limit is {MaxPreviewZones}); the ground updates when you let go.";
            return;
        }
        PreviewNote = "";
        var zones = new System.Collections.Generic.HashSet<(int x, int z)>();
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
                zones.Add((x, z));
        TerrainEditHelper.RebuildZones(zones);
    }
}
