// Portions derived from Better Continents 10 (compatiblity/EWD.cs, LGPL-2.1, by Wubarrk): Expand World Data's biome names, lava biomes and terrains by reflection.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace BetterWorlds.Director.Core.Ewd;

/// <summary>
/// Expand World Data's biomes, by reflection (BC10's <c>EWD</c> compatibility, extended): its names (<c>BiomeManager.TryGetBiome</c> / <c>TryGetDisplayName</c> / <c>BiomeToDisplayName</c>), its lava biomes
/// (<c>BiomeManager.LavaBiomes</c>, rebuilt on every yaml load, so read each time) and terrains (<c>BiomeManager.GetTerrain</c>). EWD gives an added biome a flag bit in the order of its yaml, so BetterWorlds stores
/// EWD biomes by NAME (<c>biomemap_names.json</c>) and asks for the bit at run time. Bound on the main thread the first time it is asked after EWD's plugin is loaded; a member it cannot bind is said once and then
/// answers as if EWD were not installed. Safe on any thread afterwards (the biome grid's workers ask <see cref="IsLava"/>).
/// </summary>
public static class EwdBiomes
{
    private static volatile IEwdBiomeResolver? overrideResolver;

    /// <summary>What is asked: EWD itself, or the offline tests' fake.</summary>
    public static IEwdBiomeResolver Resolver => overrideResolver ?? Reflected.Instance;

    /// <summary>For the offline tests: a resolver reading the given static BiomeManager type (any of the names EWD has used for it).</summary>
    internal static IEwdBiomeResolver ReflectOn(Type manager) => Reflected.ForManager(manager);

    /// <summary>For the offline tests: answer with <paramref name="fake"/> (null asks EWD again).</summary>
    public static void OverrideForTests(IEwdBiomeResolver? fake) => overrideResolver = fake;

    public static bool Installed => Resolver.Installed;
    public static bool TryGetBiome(string name, out Heightmap.Biome biome) => Resolver.TryGetBiome(name, out biome);
    public static bool TryGetName(Heightmap.Biome biome, out string name) => Resolver.TryGetName(biome, out name);
    public static bool IsLava(Heightmap.Biome biome) => Resolver.IsLava(biome);
    public static Heightmap.Biome Terrain(Heightmap.Biome biome) => Resolver.Terrain(biome);
    public static object? NamesVersion => Resolver.NamesVersion;

    /// <summary>The ten biome names of the game itself (EWD's <c>OriginalBiomes</c>); every other name EWD knows is one of its own.</summary>
    public static bool IsVanillaName(string? name) => EwdBiomeLegend.IsVanillaName(name);

    /// <summary>The biomes EWD adds (not the game's ten), sorted by name: what a biome picker offers beside the game's own. Empty without EWD.</summary>
    public static List<KeyValuePair<Heightmap.Biome, string>> AddedBiomes()
    {
        var list = new List<KeyValuePair<Heightmap.Biome, string>>();
        foreach (var kv in Resolver.Names())
            if (!IsVanillaName(kv.Value) && kv.Key != Heightmap.Biome.None && !string.IsNullOrEmpty(kv.Value)) list.Add(kv);
        list.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>A biome's name for a person: EWD's name when it has one, else the game's (an EWD biome would otherwise print as a number).</summary>
    public static string DisplayName(Heightmap.Biome biome)
        => TryGetName(biome, out string name) && !string.IsNullOrEmpty(name) ? name : biome.ToString();

    // ---- EWD itself, by reflection ------------------------------------------------------------------------------------------

    internal sealed class Reflected : IEwdBiomeResolver
    {
        internal static readonly Reflected Instance = new();

        private delegate bool TryGetBiomeHandler(string name, out Heightmap.Biome biome);
        private delegate bool TryGetNameHandler(Heightmap.Biome biome, out string name);

        private readonly object gate = new();
        private volatile bool bound;
        private volatile TryGetBiomeHandler? byName;
        private volatile TryGetNameHandler? byBiome;
        private volatile Func<Heightmap.Biome>? lavaBiomes;
        private volatile Func<Heightmap.Biome, Heightmap.Biome>? terrain;
        private volatile Func<object?>? displayNames;

        public bool Installed => forcedInstalled || ExpandWorldCompat.ExpandWorldDataInstalled;

        /// <summary>A resolver that is already bound to <paramref name="manager"/> (the offline tests hand in a type of their own; the game binds the plugin's).</summary>
        internal static Reflected ForManager(Type manager)
        {
            var r = new Reflected { forcedInstalled = true };
            r.BindManager(manager);
            return r;
        }

        private bool forcedInstalled;

        // Binds once EWD's plugin instance exists (it may load after the Director). Never throws.
        private void Bind()
        {
            if (bound || !Installed) return;
            lock (gate)
            {
                if (bound) return;
                try
                {
                    if (!Chainloader.PluginInfos.TryGetValue(ExpandWorldCompat.ExpandWorldDataGuid, out var info) || info == null || (object?)info.Instance == null) return;
                    bound = true;
                    Assembly ewd = ((object)info.Instance).GetType().Assembly;
                    Type? manager = EwdTypeNames.Find(ewd, EwdTypeNames.BiomeManager, out string? foundName);
                    if (manager == null)
                    {
                        WorldSize.Log.Warn("Expand World Data compatibility: no BiomeManager type found (tried " + string.Join(", ", EwdTypeNames.BiomeManager) + "; Expand World Data may have changed its API again): its biomes cannot be read by name, so biomes painted by name read as no opinion.");
                        return;
                    }
                    WorldSize.Log.Info("Expand World Data compatibility: biome names are read from " + foundName + ".");
                    BindManager(manager);
                }
                catch (Exception ex)
                {
                    byName = null; byBiome = null; lavaBiomes = null; terrain = null; displayNames = null;
                    WorldSize.Log.Warn($"Expand World Data compatibility: failed to bind its biome data ({ex.Message}); its biomes cannot be read by name.");
                }
            }
        }

        private void BindManager(Type manager)
        {
            bound = true;
            MethodInfo? n = AccessTools.Method(manager, "TryGetBiome", new[] { typeof(string), typeof(Heightmap.Biome).MakeByRefType() });
            MethodInfo? b = AccessTools.Method(manager, "TryGetDisplayName", new[] { typeof(Heightmap.Biome), typeof(string).MakeByRefType() });
            if (n != null && n.IsStatic && n.ReturnType == typeof(bool)) byName = (TryGetBiomeHandler)Delegate.CreateDelegate(typeof(TryGetBiomeHandler), n);
            if (b != null && b.IsStatic && b.ReturnType == typeof(bool)) byBiome = (TryGetNameHandler)Delegate.CreateDelegate(typeof(TryGetNameHandler), b);
            FieldInfo? lava = AccessTools.Field(manager, "LavaBiomes");
            if (lava != null && lava.IsStatic && lava.FieldType == typeof(Heightmap.Biome))
                lavaBiomes = Expression.Lambda<Func<Heightmap.Biome>>(Expression.Field(null, lava)).Compile();
            MethodInfo? t = AccessTools.Method(manager, "GetTerrain", new[] { typeof(Heightmap.Biome) });
            if (t != null && t.IsStatic && t.ReturnType == typeof(Heightmap.Biome))
                terrain = (Func<Heightmap.Biome, Heightmap.Biome>)Delegate.CreateDelegate(typeof(Func<Heightmap.Biome, Heightmap.Biome>), t);
            FieldInfo? names = AccessTools.Field(manager, "BiomeToDisplayName");
            if (names != null && names.IsStatic && typeof(IDictionary).IsAssignableFrom(names.FieldType))
                displayNames = Expression.Lambda<Func<object?>>(Expression.Convert(Expression.Field(null, names), typeof(object))).Compile();
            if (byName == null || byBiome == null)
                WorldSize.Log.Warn("Expand World Data compatibility: BiomeManager.TryGetBiome or TryGetDisplayName not found (Expand World Data may have changed its API); biomemap_names.json cannot be read.");
            if (lavaBiomes == null)
                WorldSize.Log.Warn("Expand World Data compatibility: BiomeManager.LavaBiomes not found (Expand World Data may have changed its API); its lava biomes are not hot on a biome map.");
            if (displayNames == null)
                WorldSize.Log.Warn("Expand World Data compatibility: BiomeManager.BiomeToDisplayName not found (Expand World Data may have changed its API); the biome pickers list only the game's biomes.");
        }

        public bool TryGetBiome(string name, out Heightmap.Biome biome)
        {
            biome = Heightmap.Biome.None;
            Bind();
            TryGetBiomeHandler? f = byName;
            if (f == null || string.IsNullOrEmpty(name)) return false;
            try { return f(name, out biome); }
            catch (Exception) { biome = Heightmap.Biome.None; return false; }
        }

        public bool TryGetName(Heightmap.Biome biome, out string name)
        {
            name = "";
            Bind();
            TryGetNameHandler? f = byBiome;
            if (f == null) return false;
            try { return f(biome, out name) && !string.IsNullOrEmpty(name); }
            catch (Exception) { name = ""; return false; }
        }

        public bool IsLava(Heightmap.Biome biome)
        {
            Func<Heightmap.Biome>? f = lavaBiomes;
            if (f == null)
            {
                if (bound) return false;
                Bind();
                f = lavaBiomes;
                if (f == null) return false;
            }
            try { return (f() & biome) != Heightmap.Biome.None; }
            catch (Exception) { lavaBiomes = null; return false; }
        }

        public Heightmap.Biome Terrain(Heightmap.Biome biome)
        {
            Bind();
            Func<Heightmap.Biome, Heightmap.Biome>? f = terrain;
            if (f == null) return biome;
            try { return f(biome); }
            catch (Exception) { return biome; }
        }

        public object? NamesVersion
        {
            get
            {
                Bind();
                Func<object?>? f = displayNames;
                if (f == null) return null;
                try { return f(); }
                catch (Exception) { return null; }
            }
        }

        public IReadOnlyList<KeyValuePair<Heightmap.Biome, string>> Names()
        {
            var list = new List<KeyValuePair<Heightmap.Biome, string>>();
            if (NamesVersion is not IDictionary dict) return list;
            try
            {
                foreach (DictionaryEntry e in dict)
                    if (e.Key is Heightmap.Biome b && e.Value is string s) list.Add(new KeyValuePair<Heightmap.Biome, string>(b, s));
            }
            catch (Exception) { /* EWD replaced the dictionary while it was read (it assigns a new one, so this is rare): what was read stands */ }
            return list;
        }
    }
}
