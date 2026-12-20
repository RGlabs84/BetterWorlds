using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Mountains.Core;

/// <summary>One spine node: world X/Z in metres and the peak height at that node as an ABSOLUTE world Y (sea level = 30).</summary>
[Serializable]
public class MountainNode
{
    public float x;
    public float z;
    public float height; // absolute peak Y at this dot; the game clamps the interpolated peak to 50..600

    public MountainNode() {}

    public MountainNode(float x, float z, float height)
    {
        this.x = x;
        this.z = z;
        this.height = height;
    }

    /// <summary>Derived; never serialised (it would only duplicate x/z).</summary>
    [Newtonsoft.Json.JsonIgnore]
    public Vector2 Position2D => new(x, z);

    public MountainNode Clone() => new(x, z, height);
}

/// <summary>
/// One mountain range. The JSON shape (data contract) is exactly
/// { "name", "enabled", "width", "maxHeight", "sharpness", "jaggedness", "nodes": [ { "x", "z", "height" } ] }.
/// </summary>
[Serializable]
public class MountainRange
{
    public const float MinPeak = 50f;
    public const float MaxPeak = 600f;

    public string name = "New Mountain Range";
    public bool enabled = true;
    public float width = 500f;          // corridor width in metres (the ridge reaches 0 at +/- width/2)
    public float maxHeight = 280f;      // default peak for new dots, absolute Y, 50..600
    public float sharpness = 1.2f;      // 0.6 = gentle dome, 1.2 = natural slope, 2.5 = razor ridge
    public float jaggedness = 0.20f;    // 0 = smooth, 0.2 = natural crags, 0.5 = fractured faces
    public List<MountainNode> nodes = new();

    public void AddDot(Vector3 worldPos, float? customHeight = null)
    {
        float h = customHeight ?? maxHeight;
        nodes.Add(new MountainNode(worldPos.x, worldPos.z, Mathf.Clamp(h, MinPeak, MaxPeak)));
    }

    public MountainRange Clone()
    {
        var copy = new MountainRange
        {
            name = name, enabled = enabled, width = width, maxHeight = maxHeight, sharpness = sharpness, jaggedness = jaggedness,
            nodes = new List<MountainNode>(nodes.Count)
        };
        foreach (MountainNode n in nodes) copy.nodes.Add(n.Clone());
        return copy;
    }
}
