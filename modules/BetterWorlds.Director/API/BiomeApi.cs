// Portions derived from Better Continents (BiomeApi.cs, MIT, by Wubarrk): public BiomeApi for BetterWorlds 0.12.0.
// Thread-safe biome registration ("wastes" pre-registered in D99940), CoversBiome(x,z), and EdgeDistance(x,z).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Ewd;
using UnityEngine;

namespace BetterWorlds;

public static class BiomeApi
{
    public static readonly Color32 WastesColour = new(217, 153, 64, 255);
    public const string WastesName = "wastes";

    private static readonly ConcurrentDictionary<string, Color32> Registrations = new(StringComparer.OrdinalIgnoreCase)
    {
        [WastesName] = WastesColour,
    };
    private static int registrationVersion;

    /// <summary>Hook wired by BetterWorlds.Lands to query painted biome coverage and approximate edge distance at (x, z).</summary>
    public static volatile Func<float, float, Heightmap.Biome, (bool covered, float edgeDist)>? CoverageProbe;

    public static void RegisterBiome(string ewdName, Color32 colour)
    {
        if (string.IsNullOrWhiteSpace(ewdName))
            throw new ArgumentException("a biome needs a name", nameof(ewdName));
        var name = ewdName.Trim();
        colour.a = 255;
        if (Registrations.TryGetValue(name, out var existing) && existing.r == colour.r && existing.g == colour.g && existing.b == colour.b)
            return;
        Registrations[name] = colour;
        Interlocked.Increment(ref registrationVersion);
        BetterWorldsDirector.Log?.LogInfo($"[BiomeApi] \"{name}\" registered with colour {colour.r:X2}{colour.g:X2}{colour.b:X2}.");
    }

    public static void RegisterBiome(string ewdName, byte r, byte g, byte b) => RegisterBiome(ewdName, new Color32(r, g, b, 255));

    public static bool RegisterBiome(string ewdName, string colour)
    {
        if (!TryParseColor32(colour, out var parsed))
            return false;
        RegisterBiome(ewdName, parsed);
        return true;
    }

    public static bool IsRegistered(string ewdName) => !string.IsNullOrWhiteSpace(ewdName) && Registrations.ContainsKey(ewdName.Trim());

    public static IReadOnlyList<(string Name, Color32 Colour)> Registered =>
        Registrations.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => (kv.Key, kv.Value)).ToArray();

    internal static int RegistrationVersion => Volatile.Read(ref registrationVersion);

    public static bool CoversBiome(float x, float z)
    {
        var probe = CoverageProbe;
        if (probe != null) return probe(x, z, Heightmap.Biome.None).covered;
        return BetterWorlds.Director.Core.BiomeHost.BuBridge.Covers(x, z);
    }

    public static bool CoversBiome(string ewdName, float x, float z)
    {
        if (!TryResolve(ewdName, out var biome)) return false;
        return CoversBiome(biome, x, z);
    }

    public static bool CoversBiome(Heightmap.Biome biome, float x, float z)
    {
        if (biome == Heightmap.Biome.None) return false;
        var probe = CoverageProbe;
        if (probe != null) return probe(x, z, biome).covered;
        return false;
    }

    public static float EdgeDistance(float x, float z)
    {
        var probe = CoverageProbe;
        return probe != null ? probe(x, z, Heightmap.Biome.None).edgeDist : 0f;
    }

    public static float EdgeDistance(string ewdName, float x, float z) =>
        TryResolve(ewdName, out var biome) ? EdgeDistance(biome, x, z) : 0f;

    public static float EdgeDistance(Heightmap.Biome biome, float x, float z)
    {
        if (biome == Heightmap.Biome.None) return 0f;
        var probe = CoverageProbe;
        return probe != null ? probe(x, z, biome).edgeDist : 0f;
    }

    private static bool TryResolve(string ewdName, out Heightmap.Biome biome)
    {
        biome = Heightmap.Biome.None;
        if (string.IsNullOrWhiteSpace(ewdName)) return false;
        if (EwdBiomes.TryGetBiome(ewdName.Trim(), out biome) && biome != Heightmap.Biome.None) return true;
        return Enum.TryParse(ewdName.Trim(), ignoreCase: true, out biome) && biome != Heightmap.Biome.None;
    }

    private static bool TryParseColor32(string text, out Color32 colour)
    {
        colour = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
        if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
        {
            colour = new Color32((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF), 255);
            return true;
        }
        var parts = s.Split(',');
        if (parts.Length == 3
            && byte.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r)
            && byte.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g)
            && byte.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b))
        {
            colour = new Color32(r, g, b, 255);
            return true;
        }
        return false;
    }
}
