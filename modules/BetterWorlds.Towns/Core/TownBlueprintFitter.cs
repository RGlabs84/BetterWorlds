using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Towns.Core;

public class PlacedBuilding
{
    public BlueprintData Blueprint = new();
    public Vector3 WorldPosition;
    public Quaternion WorldRotation;
    public float Width;
    public float Depth;
    /// <summary>Ground height this building stands on (its footprint is levelled to it when levelling is on).</summary>
    public float LevelY;
}

public class TownPlan
{
    public string TownName = "Frontier Settlement";
    public Vector3 Center;
    public float Radius = 60f;
    public float StreetWidth = 6f;
    public List<PlacedBuilding> Buildings = [];
    /// <summary>Preview of the main street (not built: the street is just the gap between the two rows of lots).</summary>
    public List<Vector3> StreetNodes = [];
}

public static class TownBlueprintFitter
{
    /// <summary>Margin added around a building when its footprint is levelled, and the soft shoulder beyond it.</summary>
    public const float FootprintMargin = 1.5f;

    /// <summary>
    /// Lays the blueprints out in two rows of lots along an east-west street through the town centre. Lots that would reach beyond
    /// the town radius are dropped. Every blueprint is used at most once.
    /// </summary>
    public static TownPlan GeneratePlan(string townName, Vector3 center, float radius, List<BlueprintData> availableBlueprints, float streetWidth = 6f)
    {
        var plan = new TownPlan { TownName = townName, Center = center, Radius = radius, StreetWidth = streetWidth };
        if (availableBlueprints == null || availableBlueprints.Count == 0) return plan;

        WorldGenerator? wg = WorldGenerator.instance;
        float Ground(float x, float z) => Heightmap.GetHeight(new Vector3(x, 0f, z), out float h) ? h : (wg != null ? wg.GetHeight(x, z) : center.y);

        // Street preview
        int streetSteps = 8;
        float halfLength = radius * 0.85f;
        for (int i = 0; i <= streetSteps; i++)
        {
            float t = (float)i / streetSteps;
            float xOffset = Mathf.Lerp(-halfLength, halfLength, t);
            float zOffset = Mathf.Sin(t * Mathf.PI) * (radius * 0.15f);
            Vector3 node = center + new Vector3(xOffset, 0, zOffset);
            node.y = Ground(node.x, node.z);
            plan.StreetNodes.Add(node);
        }

        int bpIndex = 0;
        for (int row = 0; row < 2 && bpIndex < availableBlueprints.Count; row++)
        {
            bool north = row == 0;
            float currentX = -halfLength + (north ? 6f : 10f);
            float limit = halfLength - (north ? 6f : 10f);
            while (currentX < limit && bpIndex < availableBlueprints.Count)
            {
                BlueprintData bp = availableBlueprints[bpIndex];
                float lotWidth = Mathf.Max(bp.Width, 8f);
                float lotDepth = Mathf.Max(bp.Depth, 8f);

                float posX = center.x + currentX + lotWidth * 0.5f;
                float posZ = north
                    ? center.z + streetWidth * 0.5f + lotDepth * 0.5f + 2f
                    : center.z - streetWidth * 0.5f - lotDepth * 0.5f - 2f;

                // Keep the whole lot inside the town circle
                float fx = posX - center.x, fz = posZ - center.z;
                float reach = Mathf.Sqrt((Mathf.Abs(fx) + lotWidth * 0.5f) * (Mathf.Abs(fx) + lotWidth * 0.5f) + (Mathf.Abs(fz) + lotDepth * 0.5f) * (Mathf.Abs(fz) + lotDepth * 0.5f));
                if (reach > radius * 1.05f)
                {
                    currentX += lotWidth + (north ? 5f : 6f);
                    bpIndex++;
                    continue;
                }

                // Ground under the lot: the middle of five samples (centre + four edge midpoints)
                var samples = new[]
                {
                    Ground(posX, posZ), Ground(posX + lotWidth * 0.5f, posZ), Ground(posX - lotWidth * 0.5f, posZ),
                    Ground(posX, posZ + lotDepth * 0.5f), Ground(posX, posZ - lotDepth * 0.5f)
                };
                Array.Sort(samples);
                float levelY = samples[2];

                plan.Buildings.Add(new PlacedBuilding
                {
                    Blueprint = bp,
                    WorldPosition = new Vector3(posX, levelY, posZ),
                    WorldRotation = Quaternion.Euler(0, north ? 180f : 0f, 0),   // doors face the street
                    Width = lotWidth,
                    Depth = lotDepth,
                    LevelY = levelY
                });

                currentX += lotWidth + (north ? 5f : 6f);
                bpIndex++;
            }
        }
        return plan;
    }
}
