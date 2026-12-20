using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BetterWorlds.Director.Core.AltBiomes;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// Turns the two alt-biome inputs of a world, (a) the alt colours of <c>biomemap.png</c> and (b) <c>altbiomemap.png</c> + <c>altbiomemap.txt</c>, into the one
/// <see cref="IAltBiomeSource"/> the engine plants from (ALTBIOMES-DESIGN 2.3). Deterministic: the key table depends only on the decoded inputs, never on scan order.
///   1. keys 1..n are the legend's classes in file order (colour lines and point lines alike): key == the legend class index;
///   2. then one key per alt colour actually present in biomemap.png, in palette order (the game's list order);
///   3. the total cap is 254 (the legend's own cap included): an alt colour of (a) that does not fit is dropped with a warning, (b) is never dropped.
/// At a cell, <c>key = (b)'s class when it has one, else (a)'s</c>: (b) replaces (a) where it has a colour, so a legend <c>none</c> is the way to protect a pixel that (a) would plant.
/// Both samplers use the very pixel index <see cref="BiomeMapData.Lookup"/> uses for their own raster, so a cell's base label and its alt key always come from the same position.
/// </summary>
internal static class AltSourceBuilder
{
    public const int MaxKeys = 254;

    internal sealed class Result
    {
        public IAltBiomeSource? Source;
        /// <summary>Things that were dropped or look wrong.</summary>
        public readonly List<string> Warnings = new();
        /// <summary>Facts worth one log line (only collected when asked: it scans the alt plane).</summary>
        public readonly List<string> Infos = new();
    }

    /// <summary>The contract entry point: null when nothing would be planted (no alt pixel, no painted overlay pixel, no point plant).</summary>
    public static IAltBiomeSource? Build(BiomeMapData? biome, AltMapData? overlay, string? legendText)
        => BuildFull(biome, overlay, legendText, false).Source;

    public static Result BuildFull(BiomeMapData? biome, AltMapData? overlay, string? legendText, bool collectInfos)
    {
        var result = new Result();

        // the legend: the overlay's own, else the text of altbiomemap.txt (point plants need no image)
        AltLegend? legend = overlay?.Legend ?? (legendText != null ? AltLegend.Parse(legendText, "altbiomemap.txt") : null);
        bool overlayPainted = overlay != null && overlay.PlantedPixels > 0;
        bool biomeAlt = biome != null && biome.HasAlt;

        var classes = new List<AltClass> { new AltClass(0, false, false, "unplanted", Array.Empty<AltEntry>()) };
        var points = new List<AltPoint>();
        if (legend != null)
        {
            for (int i = 1; i < legend.Classes.Count; i++)
            {
                AltLegend.Entry c = legend.Classes[i];
                classes.Add(new AltClass(i, c.IsNone, c.IsPoint, c.Label, c.Entries.ToArray()));
                if (c.IsPoint) points.Add(new AltPoint(c.X, c.Z, i));
            }
        }

        // (a): one key per alt colour present in biomemap.png, in palette order
        var altKey = new int[AltBiomePalette.Count + 1];          // by alt number 1..32; 0 = not planted
        if (biomeAlt)
        {
            uint mask = biome!.AltMask;
            for (int i = 0; i < AltBiomePalette.Count; i++)
            {
                if ((mask & (1u << i)) == 0) continue;
                if (classes.Count > MaxKeys)
                {
                    result.Warnings.Add($"biomemap.png: more than {MaxKeys} planting classes (the legend's plus the alt colours of the map); the pixels of {AltBiomePalette.All[i].Name} and the alt colours after it are not planted.");
                    break;
                }
                AltBiomePalette.Entry e = AltBiomePalette.All[i];
                int key = classes.Count;
                classes.Add(new AltClass(key, false, false, $"#{e.Hex} [{e.Name}] (biomemap.png)", new[] { new AltEntry(e.Name, false) }));
                altKey[i + 1] = key;
            }
        }

        bool any = overlayPainted || points.Count > 0;
        if (biomeAlt)
            for (int a = 1; a <= AltBiomePalette.Count; a++) if (altKey[a] != 0) { any = true; break; }
        if (!any) return result;

        if (collectInfos && biomeAlt && (biome!.AltMask & 0xFu) != 0)
        {
            // Mushroom, Lantern, Bones and Menhir plant on several base biomes: in biomemap.png their colour cannot say which, so the pixel takes the first parent.
            long multi = biome.CountAltValues(1, 4);
            result.Infos.Add($"biomemap.png: {multi} pixel(s) use a multi-biome alt colour (Mushroom, Lantern, Bones or Menhir); their base biome is Meadows (Swamp for Bones). Paint such an alt over a base-coloured pixel in altbiomemap.png to put it on another base biome.");
        }

        result.Source = new LandsAltSource(biome, overlay, altKey, classes.ToArray(), points.ToArray());
        return result;
    }
}

/// <summary>The planting layer of a world as the engine reads it: immutable, thread safe, allocation free in <see cref="KeyAt"/>.</summary>
internal sealed class LandsAltSource : IAltBiomeSource
{
    private readonly BiomeMapData? biome;
    private readonly AltMapData? overlay;
    private readonly int[] altKey;
    private readonly AltClass[] classes;
    private readonly AltPoint[] points;
    private readonly bool hasPainted;
    private string? hash;

    internal LandsAltSource(BiomeMapData? biome, AltMapData? overlay, int[] altKey, AltClass[] classes, AltPoint[] points)
    {
        this.biome = biome != null && biome.HasAlt ? biome : null;
        this.overlay = overlay != null && overlay.PlantedPixels > 0 ? overlay : null;
        this.altKey = altKey;
        this.classes = classes;
        this.points = points;
        bool painted = this.overlay != null;
        if (!painted && this.biome != null)
            for (int a = 1; a < altKey.Length; a++) if (altKey[a] != 0 && (this.biome.AltMask & (1u << (a - 1))) != 0) { painted = true; break; }
        hasPainted = painted;
    }

    public bool HasPaintedCells => hasPainted;

    public IReadOnlyList<AltClass> Classes => classes;

    public IReadOnlyList<AltPoint> Points => points;

    /// <summary>The raster inputs (for the report and the editor; the engine never needs them).</summary>
    internal BiomeMapData? BiomeMap => biome;
    internal AltMapData? Overlay => overlay;

    public int KeyAt(float wx, float wz)
    {
        AltMapData? o = overlay;
        if (o != null)
        {
            int c = o.ClassAt(wx, wz);
            if (c != 0) return c;                               // (b) decides where it has a colour; its class index IS its key
        }
        BiomeMapData? b = biome;
        if (b != null)
        {
            int a = b.AltAt(wx, wz);
            if (a != 0) return altKey[a];
        }
        return 0;
    }

    public string Describe()
    {
        var parts = new List<string>(3);
        if (biome != null)
        {
            int colours = 0;
            for (int a = 1; a < altKey.Length; a++) if (altKey[a] != 0) colours++;
            parts.Add($"{biome.AltPixels} px in {colours} alt colour(s) of biomemap.png");
        }
        if (overlay != null) parts.Add($"{overlay.PlantedPixels} px in {overlay.UsedClasses} legend colour(s) of altbiomemap.png");
        if (points.Length > 0) parts.Add($"{points.Length} point plant(s)");
        return "planting: " + string.Join(", ", parts) + $" ({classes.Length - 1} class(es))";
    }

    public string ContentHash
    {
        get
        {
            string? h = hash;
            if (h != null) return h;
            using var sha = SHA256.Create();
            var buf = new List<byte>(256);
            void Text(string s) { byte[] b = Encoding.UTF8.GetBytes(s ?? ""); buf.AddRange(BitConverter.GetBytes(b.Length)); buf.AddRange(b); }
            void Int(int v) => buf.AddRange(BitConverter.GetBytes(v));
            Text("BWALT1");
            Int(classes.Length);
            foreach (AltClass c in classes)
            {
                Int(c.Key); Int((c.IsNone ? 1 : 0) | (c.IsPoint ? 2 : 0)); Text(c.Label); Int(c.Entries.Count);
                foreach (AltEntry e in c.Entries) { Text(e.Pattern); Int(e.Force ? 1 : 0); }
            }
            Int(points.Length);
            foreach (AltPoint p in points) { buf.AddRange(BitConverter.GetBytes(p.X)); buf.AddRange(BitConverter.GetBytes(p.Z)); Int(p.Key); }
            Int(altKey.Length);
            foreach (int k in altKey) Int(k);
            Int(overlay != null ? 1 : 0);
            if (overlay != null) { Int(overlay.Width); Int(overlay.Height); buf.AddRange(BitConverter.GetBytes(overlay.Parameters.Side)); }
            Int(biome != null ? 1 : 0);
            if (biome != null) { Int(biome.Width); Int(biome.Height); buf.AddRange(BitConverter.GetBytes(biome.Parameters.Side)); }
            byte[] head = buf.ToArray();
            sha.TransformBlock(head, 0, head.Length, null, 0);
            if (overlay != null) { byte[] o = overlay.Classes; sha.TransformBlock(o, 0, (int)Math.Min((long)o.Length, (long)overlay.Width * overlay.Height), null, 0); }
            if (biome != null) biome.HashAltPlane(sha);
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            var sb = new StringBuilder(64);
            foreach (byte x in sha.Hash!) sb.Append(x.ToString("x2", CultureInfo.InvariantCulture));
            return hash = sb.ToString();
        }
    }
}
