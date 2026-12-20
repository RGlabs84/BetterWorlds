// Portions derived from Better Continents (WorldRegionShaderApi.cs, MIT, by Wubarrk): WorldRegionShader.API v1 hosted by BetterWorlds 0.12.0.
// Plain signatures with no nullable annotations for reflection callers.
#nullable disable

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace WorldRegionShader;

public static class API
{
    public const int Version = 1;
    public const string Host = "BetterWorlds";

    public static string Mode => PoleShaderSwap.Mode;

    public static event Action Changed
    {
        add => PoleShaderSwap.Changed += value;
        remove => PoleShaderSwap.Changed -= value;
    }

    public static IReadOnlyList<string> CoveredShaders => PoleShaderSwap.CoveredNames;

    public static bool IsCopy(Shader shader) => shader != null && PoleShaderSwap.IsCopyId(shader.GetInstanceID());

    public static Shader GameShader(Shader shader)
    {
        if (shader == null || !PoleShaderSwap.IsCopyId(shader.GetInstanceID()))
            return shader;
        var original = PoleShaderSwap.OriginalFor(shader.name);
        return original != null ? original : shader;
    }

    public static Shader CurrentFor(string gameShaderName)
    {
        if (string.IsNullOrEmpty(gameShaderName))
            return null;
        return PoleShaderSwap.Plain(gameShaderName) ?? PoleShaderSwap.OriginalFor(gameShaderName);
    }

    public const int RegionNone = 0, RegionDeepNorth = 1, RegionAshlands = 2;

    public static float RingScale => PoleShaderSwap.LoadedScale;

    public static int GroundRegionAt(float x, float z)
    {
        bool covered = PoleShaderSwap.Loaded && PoleShaderSwap.Covers(PoleShaderSwap.TerrainShaderName);
        if (covered && PoleShaderSwap.LoadedRegions)
            return RegionNone;
        return ByRings(x, z, covered ? PoleShaderSwap.LoadedScale : 1f);
    }

    public static int RegionAt(float x, float z)
    {
        if (PoleShaderSwap.Loaded && PoleShaderSwap.LoadedRegions)
            return PoleShaderSwap.ObjectLook(x, z);
        return ByRings(x, z, PoleShaderSwap.Loaded ? PoleShaderSwap.LoadedScale : 1f);
    }

    public static bool OverridesAllowed => PoleShaderOverrides.Effective;

    public static bool SetRingScale(string owner, float scale) => PoleShaderOverrides.SetRingScale(owner, scale);

    public static bool SetRegionSource(string owner, Func<float, float, int> regionAt, int priority) => PoleShaderOverrides.SetRegionSource(owner, regionAt, priority);

    private static int ByRings(float x, float z, float scale)
    {
        if (scale > 0f && scale != 1f)
        {
            x /= scale;
            z /= scale;
        }
        return PoleShaderSwap.GameDeepRing(x, z) ? RegionDeepNorth : PoleShaderSwap.GameAshRing(x, z) ? RegionAshlands : RegionNone;
    }
}
