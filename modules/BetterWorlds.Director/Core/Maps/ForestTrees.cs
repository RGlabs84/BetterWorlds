// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// "Forest Factor Overrides All Trees": every tree entry of <c>ZoneSystem.m_vegetation</c> follows the forest factor, in every biome (<c>m_inForest = true</c>, thresholds 0 to 1.15), which is how a forest map places
/// trees where the map says and nowhere else. Better Continents sets this in <c>WorldGenerator.Initialize</c> and never undoes it; here it is applied in <c>OnWorldLoaded</c> (the vegetation list certainly exists), on the host
/// only (only the host places vegetation), with the three fields of each entry saved first and put back when the world ends, so a second world in the same session starts from the game's own list.
/// </summary>
internal static class ForestTrees
{
    /// <summary>The names of the tree prefabs (BC10's <c>TreePrefixes</c>, matched exactly).</summary>
    internal static readonly string[] TreePrefixes =
    {
        "FirTree",
        "Pinetree_01",
        "SwampTree2_darkland",
        "SwampTree1",
        "SwampTree2",
        "FirTree_small",
        "FirTree_small_dead",
        "HugeRoot1",
        "SwampTree2_log",
        "FirTree_oldLog",
        "vertical_web",
        "horizontal_web",
        "tunnel_web",
    };

    /// <summary>The threshold every tree entry gets at the top: above the game's highest forest factor (1.85) that still counts as forest.</summary>
    internal const float ThresholdMax = 1.15f;

    private sealed class Saved
    {
        public ZoneSystem.ZoneVegetation Entry = null!;
        public bool InForest;
        public float Min, Max;
    }

    private static readonly List<Saved> SavedEntries = new List<Saved>();

    /// <summary>How many entries are overridden now.</summary>
    internal static int Count => SavedEntries.Count;

    internal static bool IsTree(string? prefabName)
    {
        if (prefabName == null) return false;
        for (int i = 0; i < TreePrefixes.Length; i++)
            if (string.Equals(TreePrefixes[i], prefabName, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Overrides the tree entries of <paramref name="zones"/> (saving their fields first). Returns how many it changed. Safe to call twice.</summary>
    internal static int Apply(ZoneSystem zones)
    {
        Restore();
        int n = 0;
        if (zones == null || zones.m_vegetation == null) return 0;
        foreach (ZoneSystem.ZoneVegetation v in zones.m_vegetation)
        {
            if (v == null || v.m_prefab == null || !IsTree(v.m_prefab.name)) continue;
            SavedEntries.Add(new Saved { Entry = v, InForest = v.m_inForest, Min = v.m_forestTresholdMin, Max = v.m_forestTresholdMax });
            v.m_inForest = true;
            v.m_forestTresholdMin = 0f;
            v.m_forestTresholdMax = ThresholdMax;
            n++;
        }
        return n;
    }

    /// <summary>Puts every overridden entry back as the game had it (world end).</summary>
    internal static void Restore()
    {
        foreach (Saved s in SavedEntries)
        {
            try
            {
                s.Entry.m_inForest = s.InForest;
                s.Entry.m_forestTresholdMin = s.Min;
                s.Entry.m_forestTresholdMax = s.Max;
            }
            catch (Exception) { /* a vegetation list that is gone */ }
        }
        SavedEntries.Clear();
    }
}
