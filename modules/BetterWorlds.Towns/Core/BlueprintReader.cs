using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace BetterWorlds.Towns.Core;

public class BlueprintData
{
    public string Name = "";
    public string FilePath = "";
    public Vector3 MinBounds = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
    public Vector3 MaxBounds = new Vector3(float.MinValue, float.MinValue, float.MinValue);
    public List<PieceEntry> Pieces = [];
    /// <summary>Pieces dropped because they sat far above or below the rest (area-copy strays, dungeon fragments).</summary>
    public int DroppedStrays;
    /// <summary>Pieces dropped because the blueprint exceeds <see cref="BlueprintReader.MaxPieces"/>.</summary>
    public int DroppedOverLimit;

    public float Width => Mathf.Max(1f, MaxBounds.x - MinBounds.x);
    public float Depth => Mathf.Max(1f, MaxBounds.z - MinBounds.z);
    public float Height => Mathf.Max(1f, MaxBounds.y - MinBounds.y);
    public Vector3 Center => (MinBounds + MaxBounds) * 0.5f;

    public class PieceEntry
    {
        public string Prefab = "";
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Scale = Vector3.one;
    }
}

/// <summary>
/// Reads PlanBuild / Infinity Hammer <c>.blueprint</c> files and BuildShare <c>.vbuild</c> files.
///
/// .blueprint:  after the "#Pieces" header, one piece per line:
///              name;category;x;y;z;qx;qy;qz;qw;info;scaleX;scaleY;scaleZ;data   (positions relative to the blueprint centre)
/// .vbuild:     one piece per line, ROTATION FIRST, position LAST (whitespace separated):
///              6 fields:  name qy qw x y z              (rotation about the vertical axis only: quaternion y and w)
///              8 fields:  name qx qy qz qw x y z        (full quaternion)
/// </summary>
public static class BlueprintReader
{
    /// <summary>Hard cap per blueprint, so one oversized file cannot freeze the game or flood the network.</summary>
    public const int MaxPieces = 8000;

    public static BlueprintData? Load(string filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;

        try
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            BlueprintData? data = ext == ".blueprint" ? LoadBlueprint(filePath) : ext == ".vbuild" ? LoadVBuild(filePath) : null;
            if (data == null) return null;
            DropStrays(data);
            return data.Pieces.Count == 0 ? null : data;
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[BetterTowns] Could not read blueprint '{Path.GetFileName(filePath)}': {ex.Message}");
            return null;
        }
    }

    private static bool TryF(string s, out float f) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && !float.IsNaN(f) && !float.IsInfinity(f);

    private static BlueprintData? LoadBlueprint(string filePath)
    {
        var data = new BlueprintData { Name = Path.GetFileNameWithoutExtension(filePath), FilePath = filePath };
        bool inPieces = false;

        foreach (string rawLine in File.ReadLines(filePath))
        {
            string line = rawLine.Trim().TrimStart('﻿');
            if (line.Length == 0) continue;

            if (line.StartsWith("#Pieces", StringComparison.OrdinalIgnoreCase)) { inPieces = true; continue; }
            if (line[0] == '#') { if (inPieces && !line.StartsWith("#Pieces", StringComparison.OrdinalIgnoreCase)) inPieces = false; continue; }   // another section (#Terrain, #SnapPoints ...) ends the piece list
            if (!inPieces) continue;

            string[] parts = line.Split(';');
            if (parts.Length < 9) continue;
            if (!TryF(parts[2], out float x) || !TryF(parts[3], out float y) || !TryF(parts[4], out float z) ||
                !TryF(parts[5], out float qx) || !TryF(parts[6], out float qy) || !TryF(parts[7], out float qz) || !TryF(parts[8], out float qw))
                continue;

            var piece = new BlueprintData.PieceEntry
            {
                Prefab = parts[0].Trim(),
                Position = new Vector3(x, y, z),
                Rotation = Normalized(qx, qy, qz, qw)
            };
            if (parts.Length >= 13 && TryF(parts[10], out float sx) && TryF(parts[11], out float sy) && TryF(parts[12], out float sz) && sx > 0f && sy > 0f && sz > 0f)
                piece.Scale = new Vector3(sx, sy, sz);
            Add(data, piece);
        }
        return data;
    }

    private static BlueprintData? LoadVBuild(string filePath)
    {
        var data = new BlueprintData { Name = Path.GetFileNameWithoutExtension(filePath), FilePath = filePath };
        char[] sep = { ' ', '\t' };

        foreach (string rawLine in File.ReadLines(filePath))
        {
            string line = rawLine.Trim().TrimStart('﻿');
            if (line.Length == 0 || line[0] == '#') continue;

            string[] p = line.Split(sep, StringSplitOptions.RemoveEmptyEntries);
            Quaternion rot;
            Vector3 pos;
            if (p.Length >= 8)
            {
                // name qx qy qz qw x y z
                if (!TryF(p[1], out float qx) || !TryF(p[2], out float qy) || !TryF(p[3], out float qz) || !TryF(p[4], out float qw) ||
                    !TryF(p[5], out float x) || !TryF(p[6], out float y) || !TryF(p[7], out float z)) continue;
                rot = Normalized(qx, qy, qz, qw);
                pos = new Vector3(x, y, z);
            }
            else if (p.Length == 6)
            {
                // name qy qw x y z   (yaw-only rotation)
                if (!TryF(p[1], out float qy) || !TryF(p[2], out float qw) ||
                    !TryF(p[3], out float x) || !TryF(p[4], out float y) || !TryF(p[5], out float z)) continue;
                rot = Normalized(0f, qy, 0f, qw);
                pos = new Vector3(x, y, z);
            }
            else continue;

            Add(data, new BlueprintData.PieceEntry { Prefab = p[0], Position = pos, Rotation = rot });
        }
        return data;
    }

    private static Quaternion Normalized(float x, float y, float z, float w)
    {
        float m = Mathf.Sqrt(x * x + y * y + z * z + w * w);
        if (m < 1e-6f) return Quaternion.identity;
        return new Quaternion(x / m, y / m, z / m, w / m);
    }

    private static void Add(BlueprintData data, BlueprintData.PieceEntry piece)
    {
        if (data.Pieces.Count >= MaxPieces) { data.DroppedOverLimit++; return; }
        data.Pieces.Add(piece);
    }

    // Area copies sometimes carry pieces kilometres above the build (dungeon fragments). They would stretch the footprint and the plot.
    private static void DropStrays(BlueprintData data)
    {
        if (data.Pieces.Count > 0)
        {
            var ys = new List<float>(data.Pieces.Count);
            foreach (var p in data.Pieces) ys.Add(p.Position.y);
            ys.Sort();
            float median = ys[ys.Count / 2];
            data.Pieces.RemoveAll(p =>
            {
                if (Mathf.Abs(p.Position.y - median) > 150f) { data.DroppedStrays++; return true; }
                return false;
            });
        }

        data.MinBounds = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        data.MaxBounds = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        foreach (var p in data.Pieces)
        {
            data.MinBounds = Vector3.Min(data.MinBounds, p.Position);
            data.MaxBounds = Vector3.Max(data.MaxBounds, p.Position);
        }
        if (data.DroppedStrays > 0 || data.DroppedOverLimit > 0)
            Plugin.Log?.LogInfo($"[BetterTowns] '{data.Name}': dropped {data.DroppedStrays} stray piece(s) and {data.DroppedOverLimit} piece(s) over the {MaxPieces} limit.");
    }
}
