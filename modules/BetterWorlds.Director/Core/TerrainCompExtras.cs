using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// Persistent "excess" terrain delta (audit H22).
///
/// Vanilla TerrainComp clamps m_levelDelta to +/-8 m, and every hoe / pickaxe / cultivator use re-clamps it, so a 20 m lake crater written
/// straight into m_levelDelta snaps back to 8 m the first time a player digs next to it. BetterWorlds therefore stores at most +/-8 m in the
/// vanilla arrays (what vanilla clients and tools understand) and keeps everything beyond that here, as a sparse side table that is saved in
/// the SAME TerrainComp ZDO under its own key ("BW_TCX"). Vanilla tools never touch it, it syncs to peers through the normal ZDO path, and the
/// ApplyToHeightmap postfix adds it back on top of the vanilla result. Peers without BetterWorlds ignore the key and see the +/-8 m part.
/// </summary>
internal static class TerrainCompExtras
{
    internal const string ZdoKey = "BW_TCX";
    private const int FormatVersion = 1;          // raw: [1][count][(index, delta) x count]
    private const int GzipFormatVersion = 2;      // [2][gzip of the raw layout]; written only when it is smaller
    private const int MaxInflatedBytes = 4 * 1024 * 1024;

    private sealed class Data
    {
        public float[] Delta = Array.Empty<float>();
        public bool Dirty;
    }

    private static readonly ConditionalWeakTable<TerrainComp, Data> Table = new();

    internal static float Get(TerrainComp tc, int idx)
    {
        if (tc != null && Table.TryGetValue(tc, out Data? d) && idx >= 0 && idx < d.Delta.Length) return d.Delta[idx];
        return 0f;
    }

    /// <summary>The live array (null if this TerrainComp has no excess deltas). Read-only for callers.</summary>
    internal static float[]? Raw(TerrainComp tc)
    {
        return tc != null && Table.TryGetValue(tc, out Data? d) && d.Delta.Length > 0 ? d.Delta : null;
    }

    internal static void Set(TerrainComp tc, int idx, float value)
    {
        if (tc == null || tc.m_modifiedHeight == null) return;
        int len = tc.m_modifiedHeight.Length;
        if (idx < 0 || idx >= len) return;
        if (float.IsNaN(value) || float.IsInfinity(value)) value = 0f;
        if (Mathf.Abs(value) < 1e-4f) value = 0f;

        Data d = Table.GetOrCreateValue(tc);
        if (d.Delta.Length != len)
        {
            if (value == 0f) return;
            d.Delta = new float[len];
        }
        if (d.Delta[idx] == value) return;
        d.Delta[idx] = value;
        d.Dirty = true;
    }

    // ---- Harmony glue (see BetterWorldsDirector) ---------------------------------------------------

    /// <summary>TerrainComp.Save prefix: write the side table into the ZDO BEFORE vanilla writes TCData, so vanilla's m_lastDataRevision covers both.</summary>
    internal static void BeforeSave(TerrainComp tc, bool paintOnly)
    {
        try
        {
            if (paintOnly || tc == null || !tc.m_initialized || tc.m_nview == null || !tc.m_nview.IsValid() || !tc.m_nview.IsOwner()) return;
            if (!Table.TryGetValue(tc, out Data? d) || !d.Dirty) return;
            tc.m_nview.GetZDO().Set(ZdoKey, Serialize(d.Delta));
            d.Dirty = false;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[TerrainCompExtras] Save failed: {ex.Message}");
        }
    }

    /// <summary>TerrainComp.Load postfix (runs before CheckLoad pokes the heightmap).</summary>
    internal static void AfterLoad(TerrainComp tc, bool loaded)
    {
        try
        {
            if (!loaded || tc == null || tc.m_nview == null || !tc.m_nview.IsValid()) return;
            byte[]? bytes = tc.m_nview.GetZDO().GetByteArray(ZdoKey, null);
            int len = tc.m_modifiedHeight?.Length ?? 0;
            if (len == 0) return;

            if (bytes == null || bytes.Length == 0)
            {
                if (Table.TryGetValue(tc, out Data? existing)) { existing.Delta = Array.Empty<float>(); existing.Dirty = false; }
                return;
            }
            float[] arr = Deserialize(bytes, len);
            Data d = Table.GetOrCreateValue(tc);
            d.Delta = arr;
            d.Dirty = false;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[TerrainCompExtras] Load failed: {ex.Message}");
        }
    }

    /// <summary>Adds the side table on top of the heights vanilla (and the legacy over-8 branch) produced.</summary>
    internal static void Apply(TerrainComp tc, System.Collections.Generic.List<float> heights)
    {
        float[]? raw = Raw(tc);
        if (raw == null || heights == null) return;
        int n = Mathf.Min(raw.Length, heights.Count);
        for (int i = 0; i < n; i++)
        {
            float e = raw[i];
            if (e != 0f) heights[i] += e;
        }
    }

    private static byte[] Serialize(float[] delta)
    {
        byte[] raw = SerializeRaw(delta);
        if (raw.Length < 128) return raw;
        try
        {
            using var ms = new MemoryStream(raw.Length / 2 + 16);
            using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) bw.Write(GzipFormatVersion);
            using (var gz = new GZipStream(ms, CompressionMode.Compress, true)) gz.Write(raw, 0, raw.Length);
            byte[] packed = ms.ToArray();
            if (packed.Length < raw.Length) return packed;
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[TerrainCompExtras] Could not compress the side table, storing it raw: {ex.Message}");
        }
        return raw;
    }

    private static byte[] SerializeRaw(float[] delta)
    {
        int count = 0;
        for (int i = 0; i < delta.Length; i++) if (delta[i] != 0f) count++;
        if (count == 0) return Array.Empty<byte>();

        using var ms = new MemoryStream(8 + count * 8);
        using var bw = new BinaryWriter(ms);
        bw.Write(FormatVersion);
        bw.Write(count);
        for (int i = 0; i < delta.Length; i++)
        {
            if (delta[i] == 0f) continue;
            bw.Write(i);
            bw.Write(delta[i]);
        }
        bw.Flush();
        return ms.ToArray();
    }

    private static float[] Deserialize(byte[] data, int length)
    {
        var arr = new float[length];
        if (data.Length < 4) return arr;
        if (BitConverter.ToInt32(data, 0) == GzipFormatVersion)
        {
            try
            {
                using var packed = new MemoryStream(data, 4, data.Length - 4);
                using var gz = new GZipStream(packed, CompressionMode.Decompress);
                using var inflated = new MemoryStream();
                var buffer = new byte[16384];
                int total = 0, n;
                while ((n = gz.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += n;
                    if (total > MaxInflatedBytes) return arr;       // not something we wrote
                    inflated.Write(buffer, 0, n);
                }
                data = inflated.ToArray();
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[TerrainCompExtras] Unreadable side table ignored: {ex.Message}");
                return arr;
            }
        }
        using var ms = new MemoryStream(data);
        using var br = new BinaryReader(ms);
        int version = br.ReadInt32();
        if (version != FormatVersion) return arr;
        int count = br.ReadInt32();
        for (int k = 0; k < count && ms.Position + 8 <= ms.Length; k++)
        {
            int idx = br.ReadInt32();
            float v = br.ReadSingle();
            if (idx >= 0 && idx < length && !float.IsNaN(v) && !float.IsInfinity(v)) arr[idx] = v;
        }
        return arr;
    }
}
