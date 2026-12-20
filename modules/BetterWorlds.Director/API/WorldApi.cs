// Portions derived from Better Continents (WorldApi.cs, MIT, by Wubarrk): public WorldApi v1 for BetterWorlds 0.12.0.
// Plain types only so other mods can bind by reflection with no reference to BetterWorlds.Director.dll.

using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;

namespace BetterWorlds;

public static class WorldApi
{
    public const int Version = 1;

    public const string FixSnowPaint = PoleOwners.SnowPaint;
    public const string FixWeather = PoleOwners.Weather;
    public const string FixCalmSea = PoleOwners.CalmSea;
    public const string FixRings = PoleOwners.Rings;
    public const string FixWorldSize = PoleOwners.WorldSizeFix;
    public const string FixShaderSwap = PoleOwners.ShaderSwap;

    public const string OwnerBetterWorlds = PoleOwners.Me;
    public const string OwnerGame = PoleOwners.Game;

    public const string PoleDeepNorth = "deepnorth";
    public const string PoleAshlands = "ashlands";

    public static bool InWorld => WorldConfigStore.InWorld;
    public static bool ShapesWorld => WorldConfigStore.InWorld && !WorldConfigStore.IsLegacyWorld && !BetterWorldsDirector.BC_LegacyMode;
    public static bool EnabledForWorld => WorldConfigStore.InWorld && !WorldConfigStore.IsLegacyWorld;

    public static bool FromServer
    {
        get
        {
            try { return ZNet.instance != null && !ZNet.instance.IsServer(); }
            catch { return false; }
        }
    }

    public static event Action Changed
    {
        add => PoleOwners.Changed += value;
        remove => PoleOwners.Changed -= value;
    }

    public static string ModVersion => BetterWorldsDirector.Version;
    public static string MinimumVersion => BwSync.Floor;
    public static IReadOnlyList<string> ServerOwnedSettings => BwSync.SyncedNames;
    public static bool SettingsLocked => BwSync.Locked;
    public static bool SettingsFromServer => BwSync.FromServer;

    public static float WorldRadius => InWorld ? WorldSize.Current.WorldRadius : 10000f;
    public static float EdgeSize => InWorld ? WorldSize.Current.EdgeSize : 500f;
    public static float TotalRadius => InWorld ? WorldSize.Current.TotalRadius : 10500f;
    public static float Stretch => InWorld ? PoleFixes.CallStretch : 1f;
    public static string SizeSource => PoleOwners.Owner(PoleOwners.WorldSizeFix);

    public static bool IsDeepNorth(float x, float z) => PoleFixes.IsDeepnorthAt(x, z);
    public static bool IsAshlands(float x, float z) => PoleFixes.IsAshlandsAt(x, z);
    public static float CalmSea(float x, float z) => (float)WorldGenerator.DeepNorthWaveFade(x, z);
    public static float AshlandsHeat(float x, float z) => WorldGenerator.GetAshlandsOceanGradient(new UnityEngine.Vector3(x, 0f, z));

    public static bool TryGetRing(string pole, out float centreZ, out float radius, out float wobble, out float frequency)
    {
        centreZ = radius = wobble = frequency = 0f;
        bool deep = pole == PoleDeepNorth;
        if (!deep && pole != PoleAshlands) return false;
        var v = LayoutConstants.Current;
        float s = Stretch;
        if (deep)
        {
            centreZ = -(float)v.DeepNorthYOffset * s;
            radius = (float)v.DeepNorthMinDistance * s;
        }
        else
        {
            centreZ = -v.AshlandsYOffset * s;
            radius = v.AshlandsMinDistance * s;
        }
        wobble = (float)LayoutValues.WobbleMetres * s;
        frequency = 20f;
        return true;
    }

    public static bool PastRing(string pole, float x, float z)
    {
        if (!TryGetRing(pole, out float cz, out float r, out float w, out float f)) return false;
        double dx = x, dz = z - cz;
        double d = Math.Sqrt(dx * dx + dz * dz) + Math.Sin(f * Math.Atan2(x, z)) * w;
        return d > r;
    }

    public static string Owner(string fix) => PoleOwners.Owner(fix);
    public static bool Owns(string fix) => PoleOwners.Owns(fix);
    public static string Describe(string fix) => PoleOwners.Describe(fix);
}
