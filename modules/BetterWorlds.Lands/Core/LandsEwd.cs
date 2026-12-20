using System;
using BetterWorlds.Director.Core.BiomeHost;
using BetterWorlds.Director.Core.Ewd;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// The Expand World Data side of a world's biome map (0.11.2): the legend (<c>biomemap_names.json</c>) and the bits EWD gives its names right now. The legend is fixed with the world; the bits are asked again when
/// EWD rebuilds its names (a yaml load at world start, an automatic regenerate, the names a client receives: <see cref="Refresh"/>), so they are held here and swapped in one write instead of being part of the
/// immutable map. Read by the biome grid's workers: one volatile read, no allocation.
/// </summary>
internal sealed class LandsEwd
{
    public readonly EwdBiomeLegend Legend;
    /// <summary>The file's text as it was read (null when the world has no file: a legend the in-game brush started).</summary>
    public readonly string? Text;
    /// <summary>
    /// A painted EWD biome brings its own heights (EWD's altitude modifiers, and its terrain's height function at the corners of the terrain tiles): a world created by 0.11.2 or later
    /// (<c>MapsWorldFlags.EwdBiomeHeights</c>). Otherwise an EWD pixel is a label only, like every painted pixel before.
    /// </summary>
    public readonly bool Heights;

    // What a new legend is resolved with and whether it brings heights: EWD itself and the world's maps_worldgen.json, wired by the module (BetterLandsModule.OnDirectorAwake), so the loader and the
    // pure code under it need neither (the offline tests compile them alone). Until then: no EWD, labels only.
    private sealed class NoEwd : IEwdBiomeResolver
    {
        public bool Installed => false;
        public bool TryGetBiome(string name, out Heightmap.Biome biome) { biome = Heightmap.Biome.None; return false; }
        public bool TryGetName(Heightmap.Biome biome, out string name) { name = ""; return false; }
        public bool IsLava(Heightmap.Biome biome) => false;
        public Heightmap.Biome Terrain(Heightmap.Biome biome) => biome;
        public object? NamesVersion => null;
        public System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<Heightmap.Biome, string>> Names() => Array.Empty<System.Collections.Generic.KeyValuePair<Heightmap.Biome, string>>();
    }

    private static readonly IEwdBiomeResolver None = new NoEwd();

    /// <summary>Who resolves the names (Expand World Data, by reflection, once the module is up).</summary>
    internal static Func<IEwdBiomeResolver> Resolver = () => None;

    /// <summary>Whether a legend of the loaded world brings heights (the world's flag, once the module is up).</summary>
    internal static Func<bool> HeightsRule = () => false;
    private volatile EwdBiomeLegend.Resolution resolution;

    public LandsEwd(EwdBiomeLegend legend, string? text, EwdBiomeLegend.Resolution resolution, bool heights)
    {
        Legend = legend;
        Text = text;
        this.resolution = resolution;
        Heights = heights;
        gatedNames = new string[legend.Entries.Count];
        for (int i = 0; i < gatedNames.Length; i++) gatedNames[i] = legend.Entries[i].Name;
    }

    private readonly string[] gatedNames;

    /// <summary>
    /// BiomeUpgrade is the registered host and this entry is one of the biomes its pin applies to (<c>[BiomeUpgrade] GatedBiomes</c>, "wastes" by default): its painted pixels count only where BiomeUpgrade
    /// says the point is not legacy, and, being a biome that belongs to BiomeUpgrade, they bring their biome's heights whatever the world's 0.11.2 rule says (the same ground the relabelled Wastes have).
    /// False for every entry while BiomeUpgrade is not installed: painted pixels behave as they always did. Reads the bridge's volatile state; no allocation.
    /// </summary>
    public bool IsGated(BiomeMapData.Id id)
    {
        int i = (int)id - BiomeMapData.EwdBase;
        return (uint)i < (uint)gatedNames.Length && BuBridge.IsGated(gatedNames[i]);
    }

    public EwdBiomeLegend.Resolution Resolution => resolution;

    /// <summary>The biome of an EWD id of the map (None when EWD does not know its name). Thread safe, no allocation.</summary>
    public Heightmap.Biome BiomeOf(BiomeMapData.Id id) => resolution.BiomeOf((int)id - BiomeMapData.EwdBase);

    /// <summary>
    /// Asks EWD again when its names changed since the last time (compared by reference: EWD makes a new dictionary each time). True when a name now has another bit (or none); main thread.
    /// </summary>
    public bool Refresh(IEwdBiomeResolver resolver, out EwdBiomeLegend.Resolution previous)
    {
        previous = resolution;
        object? version;
        try { version = resolver.NamesVersion; }
        catch (Exception) { return false; }
        if (ReferenceEquals(version, previous.NamesVersion)) return false;
        EwdBiomeLegend.Resolution next = Legend.Resolve(resolver);
        resolution = next;
        return !next.SameAs(previous);
    }

    /// <summary>"3 EWD biomes (Frostmarsh, Glowwood, Saltflats)" or with the names EWD does not know.</summary>
    public string Describe()
    {
        EwdBiomeLegend.Resolution r = resolution;
        string names = string.Join(", ", Legend.SortedNames());
        string text = $"{Legend.Entries.Count} EWD biome colour(s) ({names})";
        if (r.Unresolved.Count > 0) text += r.EwdInstalled ? $", unknown to Expand World Data: {string.Join(", ", r.Unresolved)}" : ", Expand World Data is not installed";
        return text + (Heights ? "" : "; labels only (a world made before 0.11.2)");
    }
}
