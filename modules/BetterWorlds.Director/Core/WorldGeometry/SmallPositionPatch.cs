// Portions derived from Better Continents 10 (WorldSectors.SmallPosition), LGPL-2.1, by Wubarrk. Adapted for BetterWorlds.
//
// Utils.SmallPosition(Vector3 v) (assembly_utils, called by ZDO.Save) decides whether an object is saved as two shorts instead of three floats: only an object at
// y == 0 (every zone's _ZoneCtrl) whose x and z are whole numbers within a short (+-32,767 m) is. The game's version also answers (true, +-20000) when ONE of the
// two is such a whole number and the other, beyond +-20,000 m, is not: it is beyond a short, or has a fraction. That CLAMPS the position: a _ZoneCtrl of a zone 512 or
// more out (32,768 m and beyond: no short holds it) is saved at 20 km, and comes back from the save 12 km to 80 km from where it was.
//
// This is the game's function without those two clamps. For every position within 20,000 m, and for every position whose coordinates are both whole shorts, it
// answers as the game does. For every other position it answers "no small form", so the full Vector3 is saved: exact at any distance, +-100.5 km included (a float
// is exact at those distances: its resolution is 8 mm at 100 km). ZDO.Save/ZDO.Load then give the position back bit for bit. The network (ZDOMan.SendZDOs) writes the
// full Vector3 anyway.
//
// Patched only while a world has sectors past the game's (a wide or x16 world); a vanilla-size world keeps the game's function, byte for byte.

using UnityEngine;

namespace BetterWorlds.Director.Core;

internal static class SmallPositionPatch
{
    /// <summary>The game's Utils.FloatIsZero: the bits of +0 (not -0).</summary>
    private static unsafe bool IsPositiveZero(float f) => *(int*)&f == 0;

    /// <summary>The game's Utils.SmallPosition without the two clamps: (true, the position as two shorts) when it is exactly two shorts, else (false, zero).</summary>
    internal static (bool, Vector2s) SmallPosition(float x, float y, float z)
    {
        if (!IsPositiveZero(y))
            return (false, Vector2s.zero);
        var item = new Vector2s((short)x, (short)z);
        return ((float)item.x).Equals(x) && ((float)item.y).Equals(z) ? (true, item) : (false, Vector2s.zero);
    }

    /// <summary>The prefix: the parameter is named as the game's (Harmony binds by name).</summary>
    internal static bool Prefix(Vector3 v, ref (bool, Vector2s) __result)
    {
        __result = SmallPosition(v.x, v.y, v.z);
        return false;
    }
}
