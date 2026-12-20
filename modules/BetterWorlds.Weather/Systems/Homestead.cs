// Ported from Ragnarok's Wrath 0.29.0 (Raven Iron: NomadicWar and Wubarrk), with permission. (Core/Homestead.cs)
using System;
using System.Collections.Generic;
using BetterWorlds.Weather.Core;
using UnityEngine;

namespace BetterWorlds.Weather.Systems
{
    /// <summary>
    /// Is this position near anything player-built? "Player-built" means any object carrying a builder id (<c>creator</c>): pieces and plants alike.
    /// The storm scheduler asks it to anchor storms on players in the wild, and it fails OPEN (an uncheckable world counts as wild): a storm still does
    /// real work without a base to threaten, so a broken scan must dull the filter, never kill the weather.
    /// Scans the 3x3 sectors around the position through the game's own index (<c>ZDOMan.FindSectorObjects</c>), which bounds an honest radius at 64 m
    /// (the setting's limit agrees). Distances are XZ-planar: vertical distance means nothing for "near this ground".
    /// </summary>
    internal static class Homestead
    {
        public static bool IsNearPlayerBuilt(Vector3 pos, float radius, List<ZDO> scratch, bool resultWhenUncheckable)
        {
            if (radius <= 0f) return false;

            try
            {
                ZDOMan? man = ZDOMan.instance;
                if (man == null) return resultWhenUncheckable;

                scratch.Clear();
                // classic: true is load-bearing: without it the near ring is filtered by ZonesWithinRadius (a circle, not our square) and the distant loop
                // runs from 1 instead of near + 1, sweeping the same ring twice. With it, (near 1, far 0) is one full 3x3 block of sectors and nothing beyond.
                man.FindSectorObjects(ZoneSystem.GetZone(pos), new SimulationDistance(1, 0, classic: true), scratch);

                float sqr = radius * radius;
                for (int i = 0; i < scratch.Count; i++)
                {
                    ZDO zdo = scratch[i];
                    if (zdo == null || !zdo.IsValid()) continue;
                    if (zdo.GetLong(ZDOVars.s_creator, 0L) == 0) continue;

                    Vector3 p = zdo.GetPosition();
                    float dx = p.x - pos.x;
                    float dz = p.z - pos.z;
                    if (dx * dx + dz * dz <= sqr) return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                WeatherLog.Warn($"[BetterWeather] The player-built scan failed ({ex.Message}); the position counts as {(resultWhenUncheckable ? "a homestead" : "the wild")}.");
                return resultWhenUncheckable;
            }
        }
    }
}
