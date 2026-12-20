// Derived from Better Continents 10 (LGPL-2.1).

using System;
using UnityEngine;

namespace BetterWorlds.Director.Core.Maps;

public static partial class HighTerrain
{
    // The terrain zone asked about last, which is the one asked about next (a monster is asked about at every physics step).
    private static Heightmap? lastTerrain;

    private static partial void ForgetGround() => lastTerrain = null;

    // The height of the ground at the x and z of a point: the loaded terrain's when it is loaded (what a player's zone always is), else the generator's, which is what the terrain is made from (a dedicated
    // server loads no terrain for the zones around its players). With neither, as far below as can be: the game's own answer.
    private static partial float GroundBelow(float x, float z, float y)
    {
        if (GroundSource != null) return GroundSource(x, z);
        // InInterior is asked about every frame by the weather and the render groups, and must not throw: a zone's terrain that has no heights yet (one that has just been made, or whose generation failed) is
        // answered from the generator instead.
        try
        {
            var position = new Vector3(x, y, z);
            Heightmap? map = lastTerrain;
            if (map != null && map.IsPointInside(position))
            {
                if (map.GetWorldHeight(position, out float cached)) return cached;
            }
            else
            {
                map = Heightmap.FindHeightmap(position);
                lastTerrain = map;
                if (map != null && map.GetWorldHeight(position, out float found)) return found;
            }
        }
        catch (Exception)
        {
            lastTerrain = null;
        }
        return GroundAt(x, z);
    }

    private static partial float GroundAt(float x, float z)
    {
        if (GroundSource != null) return GroundSource(x, z);
        try
        {
            WorldGenerator? generator = WorldGenerator.instance;
            if (generator != null) return generator.GetHeight(x, z);
        }
        catch (Exception)
        {
            // As far below as can be, the game's own answer.
        }
        return float.MinValue / 4f;
    }

    // ---- what the patched game code calls (Unity types) ------------------------------------------------------------------------------------

    /// <summary><c>Character.InInterior(Vector3)</c>, and the two other ways the game asks it. Every call site of the game is rewritten to these (Mono compiles a short method into the methods that call it).</summary>
    public static bool Interior(Vector3 position) => InteriorAt(position.x, position.y, position.z);

    public static bool Interior(Transform me) => Interior(me.position);

    public static bool Interior(Character character) => Interior(character.transform.position);

    public static Vector3 RaiseOrigin(Vector3 origin)
    {
        origin.y = RaiseOriginY(origin.y);
        return origin;
    }

    public static float BlockerLift(Vector3 point) => BlockerLiftAt(point.x, point.y, point.z);
}
