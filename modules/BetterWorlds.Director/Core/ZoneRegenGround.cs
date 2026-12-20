using System;
using System.IO;

namespace BetterWorlds.Director.Core;

// ====================================================================================================================================
// What a zone's terrain compiler (the "_TerrainCompiler" object: hoe work, paths, cultivated fields, BetterWorlds' routes, lakes and
// sculpting) holds, read from its saved bytes, with the game kept out of it (no UnityEngine, no Valheim types) so that the offline
// harness drives it too. ZoneRegenerator uses it for two things:
//   - a compiler with no edits is just an empty shell the game makes whenever somebody works the ground: it is destroyed with the rest of
//     a reset zone (Better Continents 1.0 does the same); a compiler WITH edits stays (the edits are the player's or BetterWorlds' own);
//   - the cultivated ground of the zone, to tell a planted crop from a wild plant of the same prefab (see PrefabRules.AmbiguousCrops).
//
// The bytes are TerrainComp.Save's ZPackage, after Utils.Decompress (TerrainComp.cs of 1.0.17):
//     int version (1), int operations, Vector3 lastOpPoint (3 floats), float lastOpRadius,
//     int n, then n x { bool modified, [float level, float smooth] if modified },         // heights, (width + 1)^2 entries
//     int m, then m x { bool modified, [float r, g, b, a] if modified }                    // paint,   (width + 1)^2 entries
// ====================================================================================================================================

/// <summary>The cultivated ground of one zone: which vertices of its paint mask a cultivator painted (green above one half, Heightmap.IsCultivated).</summary>
internal sealed class CultivationMask
{
    private readonly bool[] cultivated;
    private readonly int pitch;
    private readonly double scale;

    internal CultivationMask(bool[] cultivated, int pitch, double zoneSize)
    {
        this.cultivated = cultivated;
        this.pitch = pitch;
        scale = zoneSize / (pitch - 1);
    }

    /// <summary>How many vertices are cultivated.</summary>
    public int Count
    {
        get
        {
            int n = 0;
            foreach (bool b in cultivated) if (b) n++;
            return n;
        }
    }

    /// <summary>
    /// Heightmap.IsCultivated for a point given relative to the zone's centre (the heightmap's own position): the same vertex arithmetic as
    /// Heightmap.WorldToVertexMask, floor(d / scale + 0.5 + (width + 1) / 2) with the integer half.
    /// </summary>
    public bool IsCultivated(double dx, double dz)
    {
        int half = pitch / 2;           // (m_width + 1) / 2 with m_width = pitch - 1
        int x = (int)Math.Floor(dx / scale + 0.5 + half);
        int y = (int)Math.Floor(dz / scale + 0.5 + half);
        if (x < 0 || y < 0 || x >= pitch || y >= pitch) return false;
        return cultivated[y * pitch + x];
    }
}

internal static class TerrainCompData
{
    /// <summary>Zones are 64 m; a compiler covers exactly one.</summary>
    public const double ZoneSize = 64.0;

    private sealed class Parsed
    {
        public bool Valid;
        public int HeightEdits;
        public int PaintEdits;
        public bool[]? Cultivated;
        public int Pitch;
    }

    /// <summary>
    /// Whether the saved compiler data holds any edit. Unreadable or unknown data counts as edits: it may be somebody's work, and keeping
    /// a compiler is the safe side. No data at all (null, empty) is no edit.
    /// </summary>
    public static bool HasEdits(byte[]? raw)
    {
        if (raw == null || raw.Length == 0) return false;
        Parsed p = Parse(raw, wantCultivation: false);
        return !p.Valid || p.HeightEdits > 0 || p.PaintEdits > 0;
    }

    /// <summary>The cultivated ground in the saved compiler data; null when there is none (or the data is not in the layout this knows).</summary>
    public static CultivationMask? CultivationOf(byte[]? raw)
    {
        if (raw == null || raw.Length == 0) return null;
        Parsed p = Parse(raw, wantCultivation: true);
        if (!p.Valid || p.Cultivated == null) return null;
        bool any = false;
        foreach (bool b in p.Cultivated) if (b) { any = true; break; }
        return any ? new CultivationMask(p.Cultivated, p.Pitch, ZoneSize) : null;
    }

    private static Parsed Parse(byte[] raw, bool wantCultivation)
    {
        var result = new Parsed();
        try
        {
            using (var stream = new MemoryStream(raw, false))
            using (var reader = new BinaryReader(stream))
            {
                int version = reader.ReadInt32();
                if (version != 1) return result;
                reader.ReadInt32();                                 // operations
                reader.ReadSingle(); reader.ReadSingle(); reader.ReadSingle();       // last operation point
                reader.ReadSingle();                                // last operation radius
                int heights = reader.ReadInt32();
                if (heights < 0 || heights > 1 << 20) return result;
                for (int i = 0; i < heights; i++)
                {
                    if (reader.ReadBoolean())
                    {
                        reader.ReadSingle(); reader.ReadSingle();
                        result.HeightEdits++;
                    }
                }
                int paints = reader.ReadInt32();
                if (paints < 0 || paints > 1 << 20) return result;
                int pitch = (int)Math.Round(Math.Sqrt(paints));
                bool square = pitch >= 2 && pitch * pitch == paints;
                bool[]? cultivated = wantCultivation && square ? new bool[paints] : null;
                for (int j = 0; j < paints; j++)
                {
                    if (!reader.ReadBoolean()) continue;
                    reader.ReadSingle();                            // r
                    float g = reader.ReadSingle();
                    reader.ReadSingle(); reader.ReadSingle();       // b, a
                    result.PaintEdits++;
                    if (cultivated != null && g > 0.5f) cultivated[j] = true;
                }
                result.Cultivated = cultivated;
                result.Pitch = pitch;
                result.Valid = true;
            }
        }
        catch (Exception)
        {
            // (a truncated or foreign layout: not valid, which HasEdits reads as "keep it")
            result.Valid = false;
        }
        return result;
    }
}
