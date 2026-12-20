using System;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.AltBiomes;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// In-game biome brush (design mode): paints a biome at the crosshair, with a set radius, into the world's <c>biomemap.png</c> using the Better
/// Continents colours, saves it and announces it to design mode.
///
/// A world that has no biomemap gets a BLANK one on the first stroke (<see cref="BiomeMapEditor.CreateBlank"/>, about 9 m per pixel, the size is
/// logged): only the pixels you paint have an opinion, every other point keeps the game's own biome and BetterLands' elevation rules, so creating the
/// map changes nothing and the first stroke changes exactly its own circle. Painted pixels also win over the Mountains module's forced Mountain label
/// (<see cref="PaintedBiome"/>). Painting a label can never change a height: tile corners always get the natural biome and the label of any other
/// point is undone for the height call that follows it (<see cref="LandsLabeling"/>). What a label does change: vegetation, spawns, locations,
/// weather, music and the ground texture of tiles whose corner sectors change - which is why design mode rebuilds the biome grid and regenerates
/// the zones.
///
/// Alt biomes (ALTBIOMES-DESIGN 6): the palette also lists the game's 32 alt biomes. A stroke of one that plants on a single base biome (28 of them) writes that alt biome's own
/// colour into biomemap.png, which is also its parent biome, so the stroke sets the base biome too. A stroke of Mushroom, Lantern, Bones or Menhir (several base biomes) writes
/// only altbiomemap.png (a blank one is created, like the blank biome map) and leaves the base pixel alone. "Erase" clears both files under the stroke; "Erase alt biomes only"
/// clears the overlay and turns an alt pixel of biomemap.png into its plain parent colour.
///
/// Expand World Data biomes (0.11.2): the palette lists the biomes EWD adds, by name, asked at run time. A stroke of one paints its colour from <c>biomemap_names.json</c> (an entry with a fresh colour is
/// added, and the file written beside biomemap.png, the first time a name is painted). "Game decides (EWD)" paints black: no opinion, so EWD's own placement rules pick the biome there.
/// </summary>
internal static class BiomeBrush
{
    public static bool Active { get; set; }
    private static BiomeMapData.Id biome = BiomeMapData.Id.Meadows;
    private static int alt;
    private static bool eraseAlt;
    private static string? ewdName;
    /// <summary>The base biome the next stroke paints (setting it switches the brush back to a plain biome; None = Erase).</summary>
    public static BiomeMapData.Id Biome { get => biome; set { biome = value; alt = 0; eraseAlt = false; ewdName = null; } }
    /// <summary>The alt biome the next stroke paints (0 = none, 1..32 = the place in <see cref="AltBiomePalette"/> plus 1).</summary>
    public static int Alt { get => alt; set { alt = value < 0 || value > AltBiomePalette.Count ? 0 : value; eraseAlt = false; ewdName = null; } }
    /// <summary>"Erase alt biomes only": the next stroke removes every alt biome and keeps the base biomes.</summary>
    public static bool EraseAltOnly { get => eraseAlt; set { eraseAlt = value; if (value) { alt = 0; ewdName = null; } } }
    /// <summary>The Expand World Data biome (by name) the next stroke paints; null when the brush paints anything else.</summary>
    public static string? EwdName { get => ewdName; set { ewdName = string.IsNullOrEmpty(value) ? null : value; if (ewdName != null) { alt = 0; eraseAlt = false; } } }
    /// <summary>What the next stroke paints.</summary>
    public static BrushPaint Paint => eraseAlt ? BrushPaint.EraseAlt : alt != 0 ? BrushPaint.ForAlt(alt) : ewdName != null ? BrushPaint.ForEwd(ewdName) : BrushPaint.ForBase(biome);
    public static float Radius { get; set; } = 60f;                // metres, 12..400
    /// <summary>The hold-key ([Studio] BiomeBrushKey in the Lands config; default O).</summary>
    public static KeyCode Key => LandsKeys.Biome;

    public const float MinRadius = 12f, MaxRadius = 400f;

    /// <summary>Metres between two pixel centres of the map a stroke edits (the published map's, or the size a new blank one gets).</summary>
    public static float PixelPitch(LandsWorldState state)
    {
        HeightmapParams p = state.Placement;
        int width = state.BiomeMap != null ? state.BiomeMap.Width : BiomeMapEditor.ChooseSize(p.Side);
        return p.Side / Math.Max(1, width - 1);
    }

    /// <summary>Metres between two pixel centres of altbiomemap.png: the published overlay's, or the size a new blank one gets.</summary>
    public static float OverlayPitch(LandsWorldState state)
    {
        if (state.AltOverlay != null) return state.Placement.Side / Math.Max(1, state.AltOverlay.Width - 1);
        int width = Math.Min(state.BiomeMap != null ? state.BiomeMap.Width : BiomeMapEditor.ChooseSize(state.Placement.Side), BiomeMapEditor.MaxSize);
        return state.Placement.Side / Math.Max(1, width - 1);
    }

    /// <summary>The radius a stroke really paints: <see cref="Radius"/>, raised to 1.5 pixels of the map where a pixel is wider than the brush (big worlds). A multi-biome alt stroke paints into the overlay, so the overlay's pixel counts.</summary>
    public static float EffectiveRadius()
    {
        LandsWorldState state = LandsRuntime.State;
        return WorldBrushMath.EffectiveRadius(Radius, Paint.OverlayOnly ? OverlayPitch(state) : PixelPitch(state));
    }

    public static Vector3 LastHit { get; private set; }
    public static bool HasHit { get; private set; }
    public static bool StrokeActive => strokeActive;
    public static string Status { get; private set; } = "";
    public static bool HasPending => Writer.HasPending || AltWriter.HasPending;
    public static WorldRect? PendingArea => WorldRect.Union(Writer.PendingArea, AltWriter.PendingArea);
    public static string LastSaved => Join(Writer.LastSaved, AltWriter.LastSaved);
    public static string LastError => Join(Writer.LastError, AltWriter.LastError);

    private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + "; " + b;
    /// <summary>The size of the biomemap the brush is editing (0 when the world has none yet).</summary>
    public static string MapDescription
    {
        get
        {
            BiomeMapData? m = LandsRuntime.State.BiomeMap;
            return m == null ? "none yet (a blank one is created on the first stroke)" : $"{m.Width}x{m.Height} px, {m.Parameters.Side / (m.Width - 1):F1} m per pixel";
        }
    }

    /// <summary>The overlay: "none yet", or its size and how many pixels plant something, and which legend decodes it.</summary>
    public static string OverlayDescription
    {
        get
        {
            LandsWorldState s = LandsRuntime.State;
            AltMapData? o = s.AltOverlay;
            if (o == null) return "none yet (a blank one is created when you first paint Mushroom, Lantern, Bones or Menhir)";
            return $"{o.Width}x{o.Height} px, {o.Parameters.Side / (o.Width - 1):F1} m per pixel, {o.PlantedPixels} planted pixel(s); legend: {(s.AltLegendText != null ? LandsLoader.AltLegendFile : "the default legend")}";
        }
    }

    private const float TickInterval = 0.1f;

    private static readonly DeferredRasterWriter Writer = new(LandsLoader.BiomemapFile);
    private static readonly DeferredRasterWriter AltWriter = new(LandsLoader.AltMapFile);
    private static bool strokeActive;
    private static float accum;
    private static BiomeMapEditor? editor;
    private static BiomeMapData? editorSource;
    // what the editor's overlay layer was made from / last published as: a different object in the world state means somebody else replaced it
    private static AltMapData? overlaySource;
    private static string? legendSource;

    public static void Tick(float deltaTime)
    {
        float now = Time.unscaledTime;
        Writer.Pump(now, strokeActive);
        AltWriter.Pump(now, strokeActive);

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
            if (HasHit && !HasPending) Status = $"Ready: {LandsKeys.Hint(Key, LandsKeys.BiomeId)} Paints {Label()}.";
            return;
        }

        if (!strokeActive) { strokeActive = true; accum = 0f; }
        accum += deltaTime;
        if (accum >= TickInterval)
        {
            Stamp(accum);
            accum = 0f;
        }
    }

    public static void Reset()
    {
        strokeActive = false;
        accum = 0f;
        editor = null; editorSource = null; overlaySource = null; legendSource = null;
        HasHit = false;
        Active = false;
        Status = "";
        Writer.Reset();
        AltWriter.Reset();
    }

    public static void FlushOnUnload()
    {
        Writer.FlushBlocking();
        AltWriter.FlushBlocking();
    }

    /// <summary>One stamp at the aimed point (the "paint once" button).</summary>
    public static void StampOnce()
    {
        if (!HasHit || !LandsDesign.CanEditNow(out _)) return;
        Stamp(0.1f);
        EndStroke();
    }

    private static void EndStroke()
    {
        strokeActive = false;
    }

    public static string Label(BiomeMapData.Id id) => id == BiomeMapData.Id.None
        ? (EwdBiomes.Installed ? "Game decides (no opinion: Expand World Data's or the game's own biome)" : "Erase (no opinion: the game's own biome)")
        : id.ToString();

    /// <summary>What the next stroke paints, in words (with what it does to the base biome).</summary>
    public static string Label()
    {
        BrushPaint p = Paint;
        if (p.EwdName != null)
            return EwdBiomes.TryGetBiome(p.EwdName, out _)
                ? $"{p.EwdName} (an Expand World Data biome; its colour is listed in {LandsLoader.BiomeNamesFile})"
                : $"{p.EwdName} (Expand World Data does not know this name now: it reads as no opinion until it does)";
        if (p.EraseAltOnly) return "Erase alt biomes only (the base biomes stay)";
        if (p.Alt != 0)
        {
            AltBiomePalette.Entry e = AltBiomePalette.All[p.Alt - 1];
            return p.OverlayOnly
                ? $"{e.Name} (plants on {AltBiomePalette.BiomeList(e.Parents)}; written to altbiomemap.png, the base biome is left alone)"
                : $"{e.Name} (also sets the base biome to {BiomeMapData.AltParentId(p.Alt)})";
        }
        return Label(p.Base);
    }

    // ------------------------------------------------------------------ one stamp

    private static bool EnsureEditor(LandsWorldState state)
    {
        bool fresh = false;
        if (state.BiomeMap == null)
        {
            // No map is published. Keep a blank editor we created ourselves (nothing painted yet, or the first stamp not published yet); start a new blank one
            // if we had published a map that is gone now (file deleted, world replaced) or the placement changed under it.
            bool usable = editor != null && editorSource == null && editor.Parameters.Equals(state.Placement);
            if (!usable)
            {
                int size = BiomeMapEditor.ChooseSize(state.Placement.Side);
                editor = BiomeMapEditor.CreateBlank(state.Placement, size, state.Ewd?.Legend);
                editorSource = null;
                fresh = true;
                BetterWorldsDirector.Log?.LogInfo($"[BetterLands] Creating a blank biomemap.png: {size}x{size} px over {state.Placement.Side:F0} m = {state.Placement.Side / (size - 1):F2} m per pixel (only painted pixels get an opinion).");
            }
        }
        else if (state.BiomeMap.Tiled)
        {
            // A map more than 8192 px across is held as compressed tiles; the brush edits flat arrays, so it is not offered there (a 16k map would also not fit the editor's 400 MB decoder).
            Status = $"biomemap.png ({state.BiomeMap.Width} x {state.BiomeMap.Height} px) is held as compressed tiles and cannot be painted in game; edit it in the web studio.";
            return false;
        }
        else if (editor == null || !ReferenceEquals(editorSource, state.BiomeMap))
        {
            // The published map is not the one we edit (loaded from disk, replaced by a studio push): edit exactly what the game is using now.
            byte[]? bytes = WorldConfigStore.ReadBytes(LandsLoader.BiomemapFile);
            if (bytes == null)
            {
                Status = "biomemap.png is not on disk (the map the game uses came from somewhere else); reload the world files before painting.";
                return false;
            }
            try
            {
                editor = BiomeMapEditor.FromImage(PngDecoder.Decode(bytes), state.BiomeMap.Parameters, state.Ewd?.Legend);
                editor.SeedAltSnapshot(state.BiomeMap);
                editorSource = state.BiomeMap;
                fresh = true;
            }
            catch (Exception ex)
            {
                Status = "biomemap.png could not be read for editing: " + ex.Message;
                return false;
            }
        }

        // the overlay layer follows what the world uses; a blank one we made ourselves (not published yet) is kept
        BiomeMapEditor ed = editor!;
        if (fresh || !ReferenceEquals(overlaySource, state.AltOverlay) || !string.Equals(legendSource, state.AltLegendText, StringComparison.Ordinal))
        {
            ed.SetOverlay(state.AltOverlay, state.AltLegendText);
            overlaySource = state.AltOverlay;
            legendSource = state.AltLegendText;
        }
        return true;
    }

    /// <summary>
    /// A multi-biome alt stroke creates altbiomemap.png when the world has none. A file that is there but is not in use (it could not be read: the banner on the tab says so) must not be
    /// overwritten by a blank one - the user may still want to repair it. A copy of biomemap.png (which the loader ignores on purpose) may be replaced.
    /// </summary>
    private static bool MayCreateOverlay(out string why)
    {
        why = "";
        if (!WorldConfigStore.Exists(LandsLoader.AltMapFile)) return true;
        byte[]? alt = WorldConfigStore.ReadBytes(LandsLoader.AltMapFile);
        byte[]? biomes = WorldConfigStore.ReadBytes(LandsLoader.BiomemapFile);
        if (alt != null && biomes != null && alt.AsSpan().SequenceEqual(biomes)) return true;
        why = $"{LandsLoader.AltMapFile} is in this world's folder but BetterLands is not using it (see the alt-biome warning under 'Imported maps'). Fix or move it before painting Mushroom, Lantern, Bones or Menhir; it was left untouched.";
        return false;
    }

    private static void Stamp(float seconds)
    {
        LandsWorldState state = LandsRuntime.State;
        BrushPaint paint = Paint;
        if (paint.OverlayOnly && state.AltOverlay == null && !(editor != null && editor.HasOverlay) && !MayCreateOverlay(out string refused))
        {
            Status = refused;
            return;
        }
        if (!EnsureEditor(state)) return;
        BiomeMapEditor ed = editor!;
        float pitch = paint.OverlayOnly ? (ed.HasOverlay ? ed.OverlayPitch : OverlayPitchForNew(ed)) : ed.Parameters.Side / Math.Max(1, ed.Width - 1);
        float radius = WorldBrushMath.EffectiveRadius(Radius, pitch);
        int count = ed.Stamp(LastHit.x, LastHit.z, radius, paint, out WorldRect? changed);
        if (ed.LastError != null) { Status = ed.LastError; return; }
        if (count == 0 || !changed.HasValue) return;          // nothing differed: a blank map is published with the first real change
        Publish(ed, changed.Value);
        Status = $"Painting {paint}: {LandsDesign.Describe(PendingArea ?? changed)} will be regenerated when you let go.";
    }

    private static float OverlayPitchForNew(BiomeMapEditor ed)
    {
        ed.OverlaySizeForNew(out int w, out _);
        return ed.Parameters.Side / Math.Max(1, w - 1);
    }

    private static void Publish(BiomeMapEditor ed, WorldRect changed)
    {
        float now = Time.unscaledTime;
        LandsWorldState current = LandsRuntime.State;
        BiomeMapData? map = null;
        AltMapData? overlay = null;
        if (ed.BiomeChanged)
        {
            map = ed.Snapshot();
            editorSource = map;
        }
        bool overlayChanged = ed.OverlayChanged;
        string? legend = ed.TakeLegendText();
        if (overlayChanged)
        {
            overlay = ed.SnapshotOverlay();
            overlaySource = overlay;
            legendSource = ed.LegendText;
        }
        else if (legend != null) legendSource = ed.LegendText;

        // a stroke that added an EWD biome to the legend: the world takes the new legend (with its names asked of EWD now), and biomemap_names.json is written before biomemap.png
        string? ewdText = ed.TakeEwdLegendText();
        LandsEwd? ewd = null;
        if (ewdText != null && ed.EwdLegend != null)
        {
            bool heights = current.Ewd?.Heights ?? MapsWorldFlags.Current.EwdBiomeHeights;
            ewd = new LandsEwd(ed.EwdLegend, ewdText, ed.EwdLegend.Resolve(EwdBiomes.Resolver), heights);
            LandsLoader.ReportUnresolved(ewd.Resolution);
        }

        LandsRuntime.Publish(current.With(biomeMap: map, altOverlay: overlay, altLegendText: legend, ewd: ewd));
        if (ewdText != null) Writer.SetCompanion(LandsLoader.BiomeNamesFile, new UTF8Encoding(false).GetBytes(ewdText));
        if (map != null) Writer.Edited(ed.PrepareEncode, changed, false, now);
        if (overlayChanged)
        {
            AltWriter.Edited(() => ed.PrepareEncodeAlt() ?? (() => Array.Empty<byte>()), changed, false, now);
            if (legend != null) AltWriter.SetCompanion(LandsLoader.AltLegendFile, new UTF8Encoding(false).GetBytes(legend));
        }
        else if (legend != null)
        {
            // a legend line without a pixel to go with it cannot happen (the line is added for a stroke that paints), but never lose the text
            AltWriter.SetCompanion(LandsLoader.AltLegendFile, new UTF8Encoding(false).GetBytes(legend));
        }
    }
}
