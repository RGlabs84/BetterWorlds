using System;
using System.Collections.Generic;
using System.Text;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.AltBiomes;
using BetterWorlds.Director.Core.Ewd;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// What one biome-brush stroke paints (ALTBIOMES-DESIGN 6 / 8.2). Exactly one of four things:
///   * a base biome (<see cref="Base"/>, <see cref="Alt"/> = 0): the pixel takes the biome's colour in biomemap.png and loses any alt biome it had, in biomemap.png AND in the overlay;
///   * Erase (<see cref="Base"/> = None, <see cref="Alt"/> = 0): black = "no opinion", and no alt biome in either file;
///   * a single-parent alt biome (<see cref="Alt"/> = 1..32, not <see cref="OverlayOnly"/>): the (a)-form, the alt biome's own colour in biomemap.png, which is also its parent
///     biome (so the stroke sets the base biome too); an overlay pixel under it is cleared, because the overlay would otherwise win over the (a) colour;
///   * a multi-biome alt (Mushroom, Lantern, Bones, Menhir; <see cref="OverlayOnly"/>): only altbiomemap.png gets the pixel, the base pixel of biomemap.png is left alone;
///   * <see cref="EraseAltOnly"/>: every alt biome under the stroke is removed (the overlay pixel is cleared, an (a) pixel becomes its plain parent colour) and the base biome stays.
/// </summary>
internal readonly struct BrushPaint
{
    /// <summary>The base biome, or (inside <see cref="BiomeMapEditor.Stamp(float, float, float, BrushPaint, out WorldRect?)"/>) the id of an EWD legend entry.</summary>
    public readonly BiomeMapData.Id Base;
    /// <summary>An Expand World Data biome by NAME (0.11.2): the editor finds or adds its legend entry and paints that entry's colour. Null for every other paint.</summary>
    public readonly string? EwdName;
    /// <summary>0 = none, else the place in <see cref="AltBiomePalette"/> plus 1 (the numbers <see cref="BiomeMapData.AltAt"/> returns).</summary>
    public readonly int Alt;
    public readonly bool OverlayOnly;
    public readonly bool EraseAltOnly;

    public BrushPaint(BiomeMapData.Id baseBiome, int alt, bool overlayOnly, bool eraseAltOnly = false, string? ewdName = null)
    {
        Base = baseBiome;
        Alt = alt;
        OverlayOnly = overlayOnly;
        EraseAltOnly = eraseAltOnly;
        EwdName = ewdName;
    }

    public static BrushPaint ForBase(BiomeMapData.Id id) => new(id, 0, false);

    /// <summary>The paint of an Expand World Data biome (its legend entry is found or added when the stroke is made).</summary>
    public static BrushPaint ForEwd(string name) => new(BiomeMapData.Id.None, 0, false, false, name);

    /// <summary>The paint of an alt biome (1..32): the (a)-form for the 28 that plant on one base biome, the overlay for the four that plant on several.</summary>
    public static BrushPaint ForAlt(int alt)
    {
        if (alt < 1 || alt > AltBiomePalette.Count) return ForBase(BiomeMapData.Id.None);
        bool multi = AltBiomePalette.IsMultiParent(alt - 1);
        return new BrushPaint(multi ? BiomeMapData.Id.None : BiomeMapData.AltParentId(alt), alt, multi);
    }

    public static BrushPaint EraseAlt => new(BiomeMapData.Id.None, 0, false, true);

    public bool IsAlt => Alt != 0;
    public bool IsErase => Alt == 0 && !EraseAltOnly && EwdName == null && Base == BiomeMapData.Id.None;

    public override string ToString()
    {
        if (EwdName != null) return EwdName + " (Expand World Data)";
        if (EraseAltOnly) return "Erase alt biomes only";
        if (Alt != 0) return AltBiomePalette.All[Alt - 1].Name;
        return Base == BiomeMapData.Id.None ? "Erase" : Base.ToString();
    }
}

/// <summary>
/// The editable side of <c>biomemap.png</c> and of the alt-biome overlay <c>altbiomemap.png</c> (main thread only). The game never reads this object; it reads the
/// immutable <see cref="BiomeMapData"/> / <see cref="AltMapData"/> that <see cref="Snapshot"/> / <see cref="SnapshotOverlay"/> make.
///
/// biomemap.png: the colours exactly as they are in the file (<see cref="rgb"/>, so alt-biome colours of an imported map survive an edit that does not touch them) next to
/// the classified biome ids and the alt plane the game reads.
///
/// The overlay (optional): one legend class per pixel plus the legend that says what each class plants. It is kept as classes, not as colours: a pixel of a class is written back
/// with the legend's exact colour, everything else as black (unplanted). So editing the overlay in game tidies the image (colours within the tolerance of a legend colour become
/// that colour; transparency, colours that match nothing and base-biome colours become black), and plants exactly what it planted before. A legend line is appended (the
/// editor never rewrites or removes a line) when the brush needs a colour the legend does not list; <see cref="TakeLegendText"/> hands the new text over for altbiomemap.txt.
///
/// A map that does not exist yet is created BLANK (<see cref="CreateBlank"/>, every pixel black = "no opinion", about 9 m per pixel): the game's own
/// biomes, and BetterLands' rule that a biome follows the final elevation where the ground was moved, stay in charge everywhere except under the
/// pixels the player actually paints. Creating the map therefore changes nothing anywhere (no label, no height, no sector), and a later terrain edit
/// still relabels ocean / land / mountain around it. (An earlier version snapshotted every current biome into the new map; that froze all labels, so
/// raising sea floor out of the water no longer made it land.) A blank overlay is created the same way, on the first stroke that needs one.
/// </summary>
internal sealed class BiomeMapEditor
{
    /// <summary>Metres per pixel a new map aims for (the biome grid itself is 12 m).</summary>
    public const float TargetMetersPerPixel = 9f;
    /// <summary>
    /// 6144 pixels is the cap of a NEW map (the editor holds 4 bytes a pixel, 151 MB at the cap, and the PNG is written at that size): 9 m a pixel up to a 55 km square,
    /// 33 m on a 100 km world (the biome grid itself is 12 m, and 28.7 m on the biggest). A map somebody made at up to 8192 pixels is read and edited at its own size.
    /// </summary>
    public const int MinSize = 256, MaxSize = 6144;

    public readonly int Width;
    public readonly int Height;
    public readonly HeightmapParams Parameters;
    private readonly byte[] rgb;
    private readonly byte[] ids;

    private bool biomeDirty;
    // the alt plane of biomemap.png (null while no pixel has an alt biome); snapshots share it until an alt pixel changes
    private byte[]? alts;
    private bool altsDirty;
    private byte[]? altsSnapshot;

    // the overlay layer (null until it exists)
    private byte[]? ocls;
    private int ow, oh;
    private AltLegend? olegend;
    private string? olegendText;        // the text of altbiomemap.txt as it is (or will be) on disk; null = no file, the default legend applies
    private bool overlayDirty;
    private AltMapData? overlaySnapshot;
    private bool legendEdited;

    // the Expand World Data legend (biomemap_names.json) the ids from BiomeMapData.EwdBase up stand for; null = none yet
    private EwdBiomeLegend? ewdLegend;
    private bool ewdEdited;

    private BiomeMapEditor(int width, int height, HeightmapParams p, byte[] rgb, byte[] ids, byte[]? alts)
    {
        Width = width; Height = height; Parameters = p; this.rgb = rgb; this.ids = ids; this.alts = alts;
    }

    /// <summary>The square image size (pixels per side) that covers <paramref name="side"/> metres at about 9 m per pixel.</summary>
    public static int ChooseSize(float side)
    {
        int n = (int)Math.Round(side / TargetMetersPerPixel) + 1;
        return n < MinSize ? MinSize : (n > MaxSize ? MaxSize : n);
    }

    public static BiomeMapEditor FromImage(PngImage image, HeightmapParams p, EwdBiomeLegend? legend = null)
    {
        byte[] rgb = image.ToRgb8();
        int count = image.Width * image.Height;
        var ids = new byte[count];
        byte[]? alts = null;
        int lastKey = -1; byte lastId = 0, lastAlt = 0;
        for (int px = 0, o = 0; px < count; px++, o += 3)
        {
            int key = (rgb[o] << 16) | (rgb[o + 1] << 8) | rgb[o + 2];
            if (key != lastKey)
            {
                lastKey = key;
                lastId = (byte)BiomeMapData.ClassifyPixel(rgb[o], rgb[o + 1], rgb[o + 2], legend, out int alt);
                lastAlt = (byte)alt;
            }
            ids[px] = lastId;
            if (lastAlt != 0)
            {
                alts ??= new byte[count];
                alts[px] = lastAlt;
            }
        }
        return new BiomeMapEditor(image.Width, image.Height, p, rgb, ids, alts) { ewdLegend = legend != null && !legend.IsEmpty ? legend : null };
    }

    /// <summary>A map with no opinion anywhere (all pixels black): painting then adds opinions one stroke at a time.</summary>
    public static BiomeMapEditor CreateBlank(HeightmapParams p, int size, EwdBiomeLegend? legend = null)
    {
        if (size < 2) throw new ArgumentException("size");
        return new BiomeMapEditor(size, size, p, new byte[(long)size * size * 3], new byte[(long)size * size], null) { ewdLegend = legend != null && !legend.IsEmpty ? legend : null };
    }

    // ------------------------------------------------------------------ the Expand World Data legend

    /// <summary>The EWD legend the map's EWD ids stand for (null while the map has none).</summary>
    public EwdBiomeLegend? EwdLegend => ewdLegend;

    /// <summary>Takes the legend the world uses (a blank map, or a map whose legend arrived after the editor was made).</summary>
    public void SetEwdLegend(EwdBiomeLegend? legend)
    {
        ewdLegend = legend != null && !legend.IsEmpty ? legend : null;
        ewdEdited = false;
    }

    /// <summary>The new text of biomemap_names.json when a stroke added an entry since the last call (so the file must be written), else null. Cleared by the call.</summary>
    public string? TakeEwdLegendText()
    {
        if (!ewdEdited || ewdLegend == null) return null;
        ewdEdited = false;
        return EwdBiomeLegend.ToJson(ewdLegend.Entries);
    }

    /// <summary>
    /// The map id of an EWD biome by name: its legend entry, or a new one with a colour nothing else on the map uses (the legend only grows, so the ids already painted keep their meaning).
    /// 0 with <paramref name="error"/> when the legend is full.
    /// </summary>
    public int EwdIdFor(string name, out string? error)
    {
        error = null;
        EwdBiomeLegend legend = ewdLegend ?? EwdBiomeLegend.Empty;
        int i = legend.IndexOfName(name);
        if (i < 0)
        {
            if (legend.Entries.Count >= Math.Min(EwdBiomeLegend.MaxEntries, 256 - BiomeMapData.EwdBase))
            {
                error = $"biomemap_names.json already lists {legend.Entries.Count} Expand World Data biomes, the most it can hold, so {name} cannot be added.";
                return 0;
            }
            legend = legend.With(name, ChooseEwdColour(legend, name));
            i = legend.IndexOfName(name);
            ewdLegend = legend;
            ewdEdited = true;
        }
        return BiomeMapData.EwdBase + i;
    }

    /// <summary>
    /// A colour for a new EWD legend entry: from a fixed spread of hues (started by the name, so the same biome tends to get the same colour), the first that is further than twice the alt-biome tolerance
    /// from black, the nine base colours, the 32 alt-biome colours and every colour the legend already has (the legend's own colours are matched exactly, but an anti-aliased neighbour must not be one).
    /// </summary>
    internal static int ChooseEwdColour(EwdBiomeLegend legend, string name)
    {
        int start = 0;
        foreach (char c in name.ToLowerInvariant()) start = (start * 31 + c) & 0x7FFF;
        const int limit = 4 * AltBiomePalette.Tolerance * AltBiomePalette.Tolerance;
        int known = EwdBiomeLegend.KnownColour(name);          // a well-known biome (The Wastes) keeps one colour in every world, when it is free here
        if (known >= 0 && IsFreeEwdColour(legend, known, limit)) return known;
        for (int k = 0; k < 360; k++)
        {
            int h = (start + k * 13) % 360;
            for (int v = 0; v < 3; v++)
            {
                int c = HsvToRgb(h, 0.7f - 0.15f * v, 0.85f - 0.2f * v);
                int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
                if (r * r + g * g + b * b <= limit || BiomeMapData.NearBaseColor(r, g, b, limit) || BiomeMapData.IsReservedColour(c)) continue;
                bool taken = false;
                for (int a = 0; a < AltBiomePalette.Count && !taken; a++)
                {
                    int ac = AltBiomePalette.RgbOf(a);
                    int dr = ((ac >> 16) & 255) - r, dg = ((ac >> 8) & 255) - g, db = (ac & 255) - b;
                    taken = dr * dr + dg * dg + db * db <= limit;
                }
                foreach (EwdBiomeLegend.Entry e in legend.Entries)
                {
                    int dr = e.R - r, dg = e.G - g, db = e.B - b;
                    if (dr * dr + dg * dg + db * db <= limit) { taken = true; break; }
                }
                if (!taken) return c;
            }
        }
        return 0x3F7F5F;          // cannot happen with at most 64 entries
    }

    private static bool IsFreeEwdColour(EwdBiomeLegend legend, int c, int limit)
    {
        int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
        if (r * r + g * g + b * b <= limit || BiomeMapData.NearBaseColor(r, g, b, limit) || BiomeMapData.IsReservedColour(c)) return false;
        for (int a = 0; a < AltBiomePalette.Count; a++)
        {
            int ac = AltBiomePalette.RgbOf(a);
            int dr = ((ac >> 16) & 255) - r, dg = ((ac >> 8) & 255) - g, db = (ac & 255) - b;
            if (dr * dr + dg * dg + db * db <= limit) return false;
        }
        foreach (EwdBiomeLegend.Entry e in legend.Entries)
        {
            int dr = e.R - r, dg = e.G - g, db = e.B - b;
            if (dr * dr + dg * dg + db * db <= limit) return false;
        }
        return true;
    }

    /// <summary>World X / Z of the centre of pixel (px, py) (corner-aligned, like the heightmap).</summary>
    public void PixelToWorld(int px, int py, out float wx, out float wz)
        => TerrainDeltaLayer.PixelToWorld(Parameters, Width, Height, px, py, out wx, out wz);

    // ------------------------------------------------------------------ the overlay layer

    /// <summary>biomemap.png (ids, colours or alt plane) changed since the last <see cref="Snapshot"/>.</summary>
    public bool BiomeChanged => biomeDirty;

    /// <summary>The overlay (pixels or legend) changed since the last <see cref="SnapshotOverlay"/>, or was just created.</summary>
    public bool OverlayChanged => ocls != null && overlayDirty;

    /// <summary>True when the editor holds an overlay (loaded, or created by a stroke).</summary>
    public bool HasOverlay => ocls != null;

    /// <summary>Metres between two pixel centres of the overlay (0 when there is none).</summary>
    public float OverlayPitch => ocls == null ? 0f : Parameters.Side / Math.Max(1, ow - 1);

    /// <summary>The size a blank overlay gets: the biome map's own, capped at <see cref="MaxSize"/> (an 8192 px map is edited at its size, but a NEW image is not that big).</summary>
    public void OverlaySizeForNew(out int width, out int height)
    {
        width = Math.Min(Width, MaxSize);
        height = Math.Min(Height, MaxSize);
    }

    /// <summary>
    /// Takes the overlay the game is using (decoded classes + legend; a copy of the classes is edited) together with the text of altbiomemap.txt (null = no file).
    /// null removes the layer.
    /// </summary>
    public void SetOverlay(AltMapData? data, string? legendText)
    {
        legendEdited = false;
        if (data == null)
        {
            ocls = null; olegend = null; olegendText = legendText; overlaySnapshot = null; overlayDirty = false;
            return;
        }
        ocls = data.CopyClasses();
        ow = data.Width; oh = data.Height;
        olegend = data.Legend;
        olegendText = legendText;
        overlaySnapshot = data;                 // identical content: handing it out again changes nothing
        overlayDirty = false;
    }

    /// <summary>Starts an empty overlay (nothing planted) beside <paramref name="legendText"/> (null = the default legend).</summary>
    public void CreateOverlay(string? legendText)
    {
        OverlaySizeForNew(out ow, out oh);
        ocls = new byte[(long)ow * oh];
        olegendText = legendText;
        olegend = legendText != null ? AltLegend.Parse(legendText, "altbiomemap.txt") : AltLegend.Default;
        overlaySnapshot = null;
        overlayDirty = false;           // nothing painted yet: it is published (and written) with the first pixel
        legendEdited = false;
    }

    /// <summary>The legend text as it is now (null = no altbiomemap.txt; the default legend applies).</summary>
    public string? LegendText => olegendText;

    /// <summary>
    /// The new text of altbiomemap.txt when the editor appended a line since the last call (so the file must be written), else null. Cleared by the call: hand the text to the writer.
    /// </summary>
    public string? TakeLegendText()
    {
        if (!legendEdited) return null;
        legendEdited = false;
        return olegendText;
    }

    /// <summary>The overlay's legend class for an alt biome (1..32) and the reason when there is none and none can be added.</summary>
    public int ClassFor(int alt, out string? error)
    {
        error = null;
        if (olegend == null) { error = "there is no overlay"; return 0; }
        int found = FindClass(olegend, alt);
        if (found != 0) return found;

        AltBiomePalette.Entry e = AltBiomePalette.All[alt - 1];
        if (olegend.Classes.Count > AltLegend.MaxEntries)
        {
            error = $"altbiomemap.txt already has {AltLegend.MaxEntries} entries, the most a legend can hold, so {e.Name} cannot be added. Remove a line you do not use.";
            return 0;
        }
        int colour = ChooseLegendColour(olegend, e.Rgb);
        var sb = new StringBuilder(olegendText ?? AltBiomePalette.DefaultLegend);    // no file yet: the default legend is the base, written out with the new line
        if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
        sb.Append(e.Name).Append(": ").Append(colour.ToString("X6")).Append(" # added by the in-game biome brush\n");
        string text = sb.ToString();
        AltLegend legend = AltLegend.Parse(text, "altbiomemap.txt");
        found = FindClass(legend, alt);
        if (found == 0)
        {
            error = $"the line for {e.Name} could not be added to altbiomemap.txt";
            return 0;
        }
        // the earlier classes keep their numbers: a line was appended, nothing moved
        olegendText = text;
        olegend = legend;
        legendEdited = true;
        overlayDirty = true;
        return found;
    }

    /// <summary>The class that plants exactly this one alt biome (one colour line, one name, not forced), or 0.</summary>
    internal static int FindClass(AltLegend legend, int alt)
    {
        string name = AltBiomePalette.All[alt - 1].Name;
        for (int i = 1; i < legend.Classes.Count; i++)
        {
            AltLegend.Entry c = legend.Classes[i];
            if (c.IsPoint || c.IsNone || c.Entries.Count != 1) continue;
            AltEntry only = c.Entries[0];
            if (!only.Force && string.Equals(only.Pattern, name, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return 0;
    }

    /// <summary>
    /// A colour for a new legend line: the alt biome's own palette colour when nothing in the legend is near it (the palette colours are far apart from each other and from the base
    /// biome colours, so this is the usual case); otherwise the first of a fixed set of well spread colours that is further than twice the tolerance from every legend colour, every
    /// base biome colour and black.
    /// </summary>
    internal static int ChooseLegendColour(AltLegend legend, int preferred)
    {
        if (IsFree(legend, preferred)) return preferred;
        for (int h = 0; h < 360; h += 7)
        {
            for (int v = 0; v < 3; v++)
            {
                int c = HsvToRgb(h, 0.85f - 0.2f * v, 0.95f - 0.15f * v);
                if (IsFree(legend, c)) return c;
            }
        }
        return preferred;          // cannot happen with 254 entries at most; the parser warns about the closeness
    }

    private static bool IsFree(AltLegend legend, int rgbColour)
    {
        int r = (rgbColour >> 16) & 255, g = (rgbColour >> 8) & 255, b = rgbColour & 255;
        const int limit = 4 * AltBiomePalette.Tolerance * AltBiomePalette.Tolerance;
        if (r * r + g * g + b * b <= limit) return false;
        if (BiomeMapData.NearBaseColor(r, g, b, limit)) return false;
        for (int i = 1; i < legend.Classes.Count; i++)
        {
            AltLegend.Entry c = legend.Classes[i];
            if (c.IsPoint) continue;
            int dr = c.R - r, dg = c.G - g, db = c.B - b;
            if (dr * dr + dg * dg + db * db <= limit) return false;
        }
        return true;
    }

    private static int HsvToRgb(float hDeg, float s, float v)
    {
        float c = v * s, hp = hDeg / 60f, x = c * (1f - Math.Abs(hp % 2f - 1f)), m = v - c;
        float r = 0, g = 0, b = 0;
        switch ((int)hp)
        {
            case 0: r = c; g = x; break;
            case 1: r = x; g = c; break;
            case 2: g = c; b = x; break;
            case 3: g = x; b = c; break;
            case 4: r = x; b = c; break;
            default: r = c; b = x; break;
        }
        return ((int)Math.Round((r + m) * 255f) << 16) | ((int)Math.Round((g + m) * 255f) << 8) | (int)Math.Round((b + m) * 255f);
    }

    // ------------------------------------------------------------------ painting

    /// <summary>
    /// Paints every pixel whose centre is within <paramref name="radius"/> of (cx, cz) with <paramref name="id"/> (None = black, "no opinion"; any alt biome under it goes too).
    /// </summary>
    public int Stamp(float cx, float cz, float radius, BiomeMapData.Id id, out WorldRect? changed)
        => Stamp(cx, cz, radius, BrushPaint.ForBase(id), out changed);

    /// <summary>
    /// Paints a stroke (see <see cref="BrushPaint"/>). Returns the number of pixels that actually changed, in both rasters together; <paramref name="changed"/> is their bounding box in
    /// world metres (half a pixel of margin). <paramref name="radius"/> applies to biomemap.png; the overlay uses at least 1.5 of its own pixels. A multi-biome alt needs the overlay: a blank
    /// one is created, and a legend line appended when the legend lacks the colour; if that is impossible nothing is painted and <see cref="LastError"/> says why.
    /// </summary>
    public int Stamp(float cx, float cz, float radius, BrushPaint paint, out WorldRect? changed)
    {
        changed = null;
        LastError = null;
        if (!(radius > 0f) || float.IsNaN(cx) || float.IsNaN(cz)) return 0;

        // an EWD biome by name: its legend entry's id (an entry is added the first time; it stays even if this stroke hits nothing, it changes no pixel)
        if (paint.EwdName != null)
        {
            int ewdId = EwdIdFor(paint.EwdName, out string? ewdError);
            if (ewdId == 0) { LastError = ewdError; return 0; }
            paint = BrushPaint.ForBase((BiomeMapData.Id)ewdId);
        }

        // what the overlay raster does for this stroke
        bool overlayWrites = paint.OverlayOnly;
        int overlayClass = 0;
        bool createdOverlay = false;
        string? savedText = olegendText; AltLegend? savedLegend = olegend; bool savedEdited = legendEdited, savedDirty = overlayDirty;
        if (overlayWrites)
        {
            if (ocls == null) { CreateOverlay(olegendText); createdOverlay = true; }
            overlayClass = ClassFor(paint.Alt, out string? error);
            if (overlayClass == 0)
            {
                LastError = error;
                if (createdOverlay) { ocls = null; overlaySnapshot = null; olegend = savedLegend; }
                return 0;
            }
        }

        int total = 0;
        WorldRect? box = null;
        if (!paint.OverlayOnly) total += StampBiomeMap(cx, cz, radius, paint, ref box);
        // every other kind of stroke says "this pixel is X" about the whole cell, so it also clears the overlay under it (the overlay would otherwise win over the new colour)
        if (ocls != null) total += StampOverlay(cx, cz, radius, overlayWrites ? overlayClass : 0, ref box);
        changed = box;
        if (total == 0 && overlayWrites)
        {
            // the stroke hit nothing (off the map): the overlay it made and the legend line it added are taken back, so a later stroke of another kind publishes nothing extra
            olegendText = savedText; olegend = savedLegend; legendEdited = savedEdited; overlayDirty = savedDirty;
            if (createdOverlay) { ocls = null; overlaySnapshot = null; }
        }
        return total;
    }

    /// <summary>Why the last stroke painted nothing although it hit the map (null otherwise).</summary>
    public string? LastError { get; private set; }

    private int StampBiomeMap(float cx, float cz, float radius, BrushPaint paint, ref WorldRect? box)
    {
        WorldBrushMath.PixelWindow(Parameters, Width, Height, cx, cz, radius, out int x0, out int y0, out int x1, out int y1);
        if (x1 < x0 || y1 < y0) return 0;

        // what a pixel becomes: (id, alt, colour); the alt-only eraser keeps each pixel's base biome and turns an (a) pixel into the plain colour of that biome
        byte tid = (byte)paint.Base, talt = 0, tr = 0, tg = 0, tb = 0;
        bool altEraser = paint.EraseAltOnly;
        if (paint.Alt != 0)
        {
            tid = (byte)BiomeMapData.AltParentId(paint.Alt);
            talt = (byte)paint.Alt;
            BiomeMapData.AltColor(paint.Alt, out tr, out tg, out tb);
        }
        else if (!altEraser)
        {
            BiomeMapData.ColorOf(paint.Base, ewdLegend, out tr, out tg, out tb);
        }

        float r2 = radius * radius;
        int count = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int py = y0; py <= y1; py++)
        {
            for (int px = x0; px <= x1; px++)
            {
                PixelToWorld(px, py, out float wx, out float wz);
                float dx = wx - cx, dz = wz - cz;
                if (dx * dx + dz * dz > r2) continue;
                int i = py * Width + px;
                int o = i * 3;
                byte curAlt = alts == null ? (byte)0 : alts[i];
                byte id = tid, alt = talt, r = tr, g = tg, b = tb;
                if (altEraser)
                {
                    if (curAlt == 0) continue;                       // only alt pixels change
                    id = ids[i];
                    alt = 0;
                    BiomeMapData.ColorOf((BiomeMapData.Id)id, out r, out g, out b);
                }
                if (ids[i] == id && curAlt == alt && rgb[o] == r && rgb[o + 1] == g && rgb[o + 2] == b) continue;
                ids[i] = id;
                rgb[o] = r; rgb[o + 1] = g; rgb[o + 2] = b;
                if (curAlt != alt)
                {
                    if (alts == null) alts = new byte[(long)Width * Height];
                    alts[i] = alt;
                    altsDirty = true;
                }
                count++;
                if (px < minX) minX = px; if (px > maxX) maxX = px;
                if (py < minY) minY = py; if (py > maxY) maxY = py;
            }
        }
        if (count == 0) return 0;
        biomeDirty = true;

        float half = TerrainDeltaLayer.PixelMeters(Parameters, Width) * 0.5f;
        PixelToWorld(minX, maxY, out float left, out float bottom);      // row maxY is the southern-most
        PixelToWorld(maxX, minY, out float right, out float top);
        box = WorldRect.Union(box, new WorldRect(left - half, bottom - half, right + half, top + half));
        return count;
    }

    /// <summary>Sets the pixels of the stroke's circle in the overlay to <paramref name="cls"/> (0 clears them).</summary>
    private int StampOverlay(float cx, float cz, float radius, int cls, ref WorldRect? box)
    {
        byte[] plane = ocls!;
        float pitch = Parameters.Side / Math.Max(1, ow - 1);
        float rr = WorldBrushMath.EffectiveRadius(radius, pitch);
        WorldBrushMath.PixelWindow(Parameters, ow, oh, cx, cz, rr, out int x0, out int y0, out int x1, out int y1);
        if (x1 < x0 || y1 < y0) return 0;

        float r2 = rr * rr;
        byte target = (byte)cls;
        int count = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int py = y0; py <= y1; py++)
        {
            for (int px = x0; px <= x1; px++)
            {
                TerrainDeltaLayer.PixelToWorld(Parameters, ow, oh, px, py, out float wx, out float wz);
                float dx = wx - cx, dz = wz - cz;
                if (dx * dx + dz * dz > r2) continue;
                int i = py * ow + px;
                if (plane[i] == target) continue;
                plane[i] = target;
                count++;
                if (px < minX) minX = px; if (px > maxX) maxX = px;
                if (py < minY) minY = py; if (py > maxY) maxY = py;
            }
        }
        if (count == 0) return 0;
        overlayDirty = true;

        float half = pitch * 0.5f;
        TerrainDeltaLayer.PixelToWorld(Parameters, ow, oh, minX, maxY, out float left, out float bottom);
        TerrainDeltaLayer.PixelToWorld(Parameters, ow, oh, maxX, minY, out float right, out float top);
        box = WorldRect.Union(box, new WorldRect(left - half, bottom - half, right + half, top + half));
        return count;
    }

    // ------------------------------------------------------------------ what the game and the files get

    /// <summary>
    /// An immutable map with the current ids (copies one byte per pixel). The alt plane is the SAME array object as in the previous snapshot while no alt pixel changed in between,
    /// so a stroke of plain base paint is recognisably not an alt-biome change (<see cref="LandsWorldState.With"/> compares the plane objects).
    /// </summary>
    public BiomeMapData Snapshot()
    {
        biomeDirty = false;
        byte[]? plane = null;
        if (alts != null)
        {
            if (altsDirty || altsSnapshot == null) { altsSnapshot = (byte[])alts.Clone(); altsDirty = false; }
            plane = altsSnapshot;
        }
        return BiomeMapData.FromPlanes(Width, Height, (byte[])ids.Clone(), plane, Parameters);
    }

    /// <summary>
    /// Tells the editor that <paramref name="published"/> is the map it was made from (same content as its alt plane), so its next <see cref="Snapshot"/> hands out the published map's own
    /// alt plane until an alt pixel changes. Without this the first stroke after a load would look like an alt-biome change (a new plane object with the same content).
    /// </summary>
    public void SeedAltSnapshot(BiomeMapData published)
    {
        byte[]? theirs = published.AltPlane;
        if (alts == null || theirs == null || published.Width != Width || published.Height != Height) return;
        long n = (long)Width * Height;
        if (alts.Length < n || theirs.Length < n) return;
        if (new ReadOnlySpan<byte>(alts, 0, (int)n).SequenceEqual(new ReadOnlySpan<byte>(theirs, 0, (int)n)))
        {
            altsSnapshot = theirs;
            altsDirty = false;
        }
    }

    /// <summary>The overlay as the game would read it (null when the editor has none). The same object again while nothing changed.</summary>
    public AltMapData? SnapshotOverlay()
    {
        if (ocls == null || olegend == null) return null;
        if (overlaySnapshot != null && !overlayDirty) return overlaySnapshot;
        overlaySnapshot = AltMapData.FromClasses(ow, oh, (byte[])ocls.Clone(), olegend, Parameters);
        overlayDirty = false;
        return overlaySnapshot;
    }

    /// <summary>The biomemap.png content: 8-bit RGB, colours as painted (or as imported, for untouched pixels).</summary>
    public byte[] EncodePng() => PngEncoder.EncodeRgb8(Width, Height, rgb);

    /// <summary>Copies the pixels now (main thread) and returns the encoder for the copy, so the PNG can be written on another thread while painting goes on.</summary>
    public Func<byte[]> PrepareEncode()
    {
        byte[] copy = (byte[])rgb.Clone();
        int w = Width, h = Height;
        return () => PngEncoder.EncodeRgb8(w, h, copy);
    }

    /// <summary>
    /// The altbiomemap.png content: 8-bit RGB, every class in its legend colour, everything else black. null when the editor has no overlay at all. An overlay with no planted pixel is
    /// still written (an all-black image), so a file that held pixels before does not come back on the next load.
    /// </summary>
    public byte[]? EncodeAltPng() => PrepareEncodeAlt()?.Invoke();

    /// <summary>As <see cref="PrepareEncode"/> for the overlay: copies the classes now, null when there is no overlay.</summary>
    public Func<byte[]>? PrepareEncodeAlt()
    {
        if (ocls == null || olegend == null) return null;
        byte[] copy = (byte[])ocls.Clone();
        int w = ow, h = oh;
        var colour = new int[256];
        for (int i = 1; i < olegend.Classes.Count && i < 256; i++)
            if (!olegend.Classes[i].IsPoint) colour[i] = olegend.Classes[i].Rgb;
        return () => PngEncoder.EncodeRgb8(w, h, (y, dst, o) =>
        {
            int src = y * w;
            for (int x = 0; x < w; x++)
            {
                int c = colour[copy[src + x]];
                dst[o++] = (byte)(c >> 16);
                dst[o++] = (byte)(c >> 8);
                dst[o++] = (byte)c;
            }
        });
    }

    /// <summary>The id at a pixel (tests and the UI).</summary>
    public BiomeMapData.Id IdAt(int px, int py) => (BiomeMapData.Id)ids[py * Width + px];

    /// <summary>The alt biome at a pixel of biomemap.png (0 none, else the place in the palette plus 1).</summary>
    public int AltAtPixel(int px, int py) => alts == null ? 0 : alts[py * Width + px];

    /// <summary>The overlay's legend class at one of ITS pixels (0 when unplanted or there is no overlay).</summary>
    public int OverlayClassAt(int px, int py) => ocls == null ? 0 : ocls[py * ow + px];

    public int OverlayWidth => ow;
    public int OverlayHeight => oh;
}
