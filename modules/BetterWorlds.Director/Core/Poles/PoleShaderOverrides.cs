// Portions derived from Better Continents (PoleShaderOverrides.cs, MIT, by Wubarrk):
// Handles SetRingScale and SetRegionSource requests from other mods via WorldRegionShader.API, gated by Allow Pole Shader Overrides.

using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterWorlds.Director.Core;

internal static class PoleShaderOverrides
{
    private sealed class RegionEntry
    {
        public string Owner = "";
        public Func<float, float, int> RegionAt = (_, _) => 0;
        public int Priority;
        public long Order;
    }

    private static readonly object Gate = new();
    private static readonly List<RegionEntry> regionSources = new();
    private static readonly List<(string Owner, float Scale)> ringScales = new();
    private static long nextOrder;

    internal static bool Effective => BwSync.AllowPoleShaderOverrides?.Value ?? false;

    internal static Func<float, float, int>? Source => ActiveRegionSource(out _);
    internal static bool HasSource => Source != null;
    internal static float? Scale => ActiveRingScale(out _);

    internal static bool SetRingScale(string owner, float scale)
    {
        if (string.IsNullOrWhiteSpace(owner)) return false;
        lock (Gate)
        {
            ringScales.RemoveAll(e => string.Equals(e.Owner, owner, StringComparison.OrdinalIgnoreCase));
            if (scale > 0f && scale != 1f && !float.IsNaN(scale) && !float.IsInfinity(scale))
                ringScales.Add((owner, scale));
        }
        PoleShaderSwap.RefreshState();
        return Effective && HasActiveScale(owner);
    }

    internal static bool SetRegionSource(string owner, Func<float, float, int>? regionAt, int priority)
    {
        if (string.IsNullOrWhiteSpace(owner)) return false;
        lock (Gate)
        {
            regionSources.RemoveAll(e => string.Equals(e.Owner, owner, StringComparison.OrdinalIgnoreCase));
            if (regionAt != null)
                regionSources.Add(new RegionEntry { Owner = owner, RegionAt = regionAt, Priority = priority, Order = ++nextOrder });
        }
        PoleShaderSwap.RefreshState();
        return Effective && regionAt != null;
    }

    private static bool HasActiveScale(string owner)
    {
        lock (Gate)
        {
            if (regionSources.Count > 0) return false;
            return ringScales.Count > 0 && string.Equals(ringScales[ringScales.Count - 1].Owner, owner, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static Func<float, float, int>? ActiveRegionSource(out string? owner)
    {
        owner = null;
        if (!Effective) return null;
        lock (Gate)
        {
            if (regionSources.Count == 0) return null;
            var best = regionSources.OrderByDescending(e => e.Priority).ThenByDescending(e => e.Order).First();
            owner = best.Owner;
            return best.RegionAt;
        }
    }

    internal static float? ActiveRingScale(out string? owner)
    {
        owner = null;
        if (!Effective) return null;
        lock (Gate)
        {
            if (regionSources.Count > 0 || ringScales.Count == 0) return null;
            var last = ringScales[ringScales.Count - 1];
            owner = last.Owner;
            return last.Scale;
        }
    }
}
