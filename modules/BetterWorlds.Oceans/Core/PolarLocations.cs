using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>Disables / edits ZoneLocations whose biome no longer exists, and restores them afterwards.</summary>
    public static class PolarLocations
    {
        private struct Saved
        {
            public ZoneSystem.ZoneLocation Location;
            public bool Enable;
            public Heightmap.Biome Biome;
        }

        private static readonly List<Saved> Changed = new List<Saved>();

        public static void Apply(ZoneSystem zs)
        {
            Restore();
            PolarSnapshot s = PolarWorldgen.Current;
            if (zs == null || zs.m_locations == null || !s.Any) return;

            Heightmap.Biome removed = Heightmap.Biome.None;
            if (s.RemoveAshlands) removed |= Heightmap.Biome.AshLands;
            if (s.RemoveDeepNorth) removed |= Heightmap.Biome.DeepNorth;

            int disabled = 0, trimmed = 0;
            foreach (var loc in zs.m_locations)
            {
                if (loc == null || (loc.m_biome & removed) == 0) continue;
                Changed.Add(new Saved { Location = loc, Enable = loc.m_enable, Biome = loc.m_biome });
                Heightmap.Biome remaining = loc.m_biome & ~removed;
                if (remaining == Heightmap.Biome.None)
                {
                    loc.m_enable = false;
                    disabled++;
                }
                else
                {
                    loc.m_biome = remaining;
                    trimmed++;
                }
            }
            Debug.Log($"[BetterOceans] Polar removal ({removed}): disabled {disabled} location(s) that only exist there, removed the biome from {trimmed} mixed location(s).");
        }

        public static void Restore()
        {
            foreach (var c in Changed)
            {
                if (c.Location == null) continue;
                c.Location.m_enable = c.Enable;
                c.Location.m_biome = c.Biome;
            }
            Changed.Clear();
        }
    }
}
