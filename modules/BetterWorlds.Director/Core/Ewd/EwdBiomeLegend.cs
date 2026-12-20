using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Director.Core.Ewd;

/// <summary>
/// <c>biomemap_names.json</c>, the legend of the Expand World Data (EWD) biomes a <c>biomemap.png</c> paints (CONTRACT 0.11.2 format 3): one exact colour per EWD biome, by NAME, because EWD gives its biomes their
/// flag bits in the order of its yaml (so a bit stored in a file would read another biome after the yaml changes). The Studio writes it beside the biome map, and only when the map uses EWD biomes; it is a worldgen
/// file (synced, frozen with the world, adopted from the templates).
/// <code>{ "version": 1, "biomes": [ { "rgb": [r, g, b], "name": "&lt;EWD biome name, as its expand_biomes*.yaml 'biome'&gt;" } ] }</code>
/// Every colour is matched exactly (no snapping), and may not be black or any colour the biome map already gives a meaning (the nine base colours and the 32 alt-biome colours): such an entry is left out with
/// a warning. Parsing is pure; <see cref="Resolve"/> asks EWD (or a fake) for the bits. Immutable.
/// </summary>
public sealed class EwdBiomeLegend
{
    public const string FileName = "biomemap_names.json";
    public const int Version = 1;
    /// <summary>EWD adds at most 23 biomes; a legend may list a few colours more (two colours for one biome), never more than this.</summary>
    public const int MaxEntries = 64;

    public sealed class Entry
    {
        /// <summary>The colour as <c>R &lt;&lt; 16 | G &lt;&lt; 8 | B</c>.</summary>
        public readonly int Rgb;
        public readonly string Name;
        public Entry(int rgb, string name) { Rgb = rgb; Name = name; }
        public byte R => (byte)(Rgb >> 16);
        public byte G => (byte)(Rgb >> 8);
        public byte B => (byte)Rgb;
    }

    /// <summary>The legend without entries (no file, or a file that lists nothing usable).</summary>
    public static readonly EwdBiomeLegend Empty = new(new List<Entry>(), new List<string>());

    private readonly Dictionary<int, int> byRgb = new();

    public IReadOnlyList<Entry> Entries { get; }
    /// <summary>What was wrong with the file, one line each (an entry left out, an unknown version); empty when all is well.</summary>
    public IReadOnlyList<string> Warnings { get; }
    public bool IsEmpty => Entries.Count == 0;

    private EwdBiomeLegend(List<Entry> entries, List<string> warnings)
    {
        Entries = entries;
        Warnings = warnings;
        for (int i = 0; i < entries.Count; i++) byRgb[entries[i].Rgb] = i;
    }

    /// <summary>The place in <see cref="Entries"/> of an exact colour, or -1.</summary>
    public int IndexOfRgb(int rgb) => byRgb.TryGetValue(rgb & 0xFFFFFF, out int i) ? i : -1;

    /// <summary>The place of the first entry with this name (any case), or -1.</summary>
    public int IndexOfName(string name)
    {
        for (int i = 0; i < Entries.Count; i++)
            if (string.Equals(Entries[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>
    /// Returns a legend that includes any biomes registered in <see cref="BiomeApi"/> (e.g. "wastes" in D99940) whose name and exact RGB
    /// are not already listed in this legend and not reserved. Explicit entries in biomemap_names.json always win.
    /// </summary>
    public EwdBiomeLegend WithRegisteredDefaults(IEwdBiomeResolver resolver, Func<int, bool>? reserved)
    {
        if (resolver == null || !resolver.Installed) return this;
        var registered = BiomeApi.Registered;
        if (registered.Count == 0) return this;

        List<Entry>? merged = null;
        for (int i = 0; i < registered.Count; i++)
        {
            var (name, colour) = registered[i];
            if (string.IsNullOrWhiteSpace(name) || IsVanillaName(name)) continue;
            if (!resolver.TryGetBiome(name, out Heightmap.Biome b) || b == Heightmap.Biome.None) continue;
            if (IndexOfName(name) >= 0) continue;
            int rgb = (colour.r << 16) | (colour.g << 8) | colour.b;
            if (IsBlack(rgb) || IndexOfRgb(rgb) >= 0 || (reserved != null && reserved(rgb))) continue;
            merged ??= new List<Entry>(Entries);
            if (merged.Count >= MaxEntries) break;
            if (merged.Exists(e => e.Rgb == rgb || string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
            merged.Add(new Entry(rgb, name));
        }
        if (merged == null) return this;
        return new EwdBiomeLegend(merged, new List<string>(Warnings));
    }

    /// <summary>The distinct names, sorted (ordinal, ignoring case): what the join check and the log say.</summary>
    public List<string> SortedNames()
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Entry e in Entries) set.Add(e.Name);
        return new List<string>(set);
    }

    /// <summary>
    /// Reads the file. Never throws: text that is not a legend gives <see cref="Empty"/> and <paramref name="error"/>. <paramref name="reserved"/> says whether a colour already has a meaning on the biome map
    /// (black, the nine base colours, the 32 alt-biome colours); such an entry is left out with a warning, as is a duplicate colour, a colour that is not three numbers from 0 to 255, or an empty name.
    /// </summary>
    public static EwdBiomeLegend Parse(string? text, Func<int, bool>? reserved, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text)) return Empty;
        JObject root;
        try
        {
            root = JObject.Parse(text!);
        }
        catch (Exception ex)
        {
            error = $"{FileName} is not valid JSON ({ex.Message})";
            return Empty;
        }
        var warnings = new List<string>();
        var entries = new List<Entry>();
        try
        {
            JToken? v = root["version"];
            if (v != null && v.Type == JTokenType.Integer && v.Value<int>() > Version)
                warnings.Add($"{FileName} is version {v.Value<int>()}; this BetterWorlds reads version {Version} and may miss what is new in it.");
            if (root["biomes"] is not JArray list)
            {
                error = $"{FileName} has no \"biomes\" list";
                return Empty;
            }
            var seen = new HashSet<int>();
            int n = 0;
            foreach (JToken item in list)
            {
                n++;
                if (entries.Count >= MaxEntries) { warnings.Add($"{FileName}: only the first {MaxEntries} entries are read."); break; }
                if (item is not JObject o) { warnings.Add($"{FileName}: entry {n} is not an object; left out."); continue; }
                string name = (o["name"]?.Type == JTokenType.String ? o["name"]!.Value<string>() : null)?.Trim() ?? "";
                if (name.Length == 0) { warnings.Add($"{FileName}: entry {n} has no name; left out."); continue; }
                if (!TryRgb(o["rgb"], out int rgb)) { warnings.Add($"{FileName}: '{name}' (entry {n}) needs \"rgb\": [r, g, b] with numbers from 0 to 255; left out."); continue; }
                string colour = Describe(rgb);
                if (IsBlack(rgb)) { warnings.Add($"{FileName}: '{name}' has the colour {colour}, which is black (no opinion) on the biome map; left out."); continue; }
                if (reserved != null && reserved(rgb)) { warnings.Add($"{FileName}: '{name}' has the colour {colour}, which the biome map already gives a base or alt biome; left out."); continue; }
                if (!seen.Add(rgb)) { warnings.Add($"{FileName}: the colour {colour} is listed twice; '{name}' is left out."); continue; }
                entries.Add(new Entry(rgb, name));
            }
        }
        catch (Exception ex)
        {
            error = $"{FileName} could not be read ({ex.Message})";
            return Empty;
        }
        return new EwdBiomeLegend(entries, warnings);
    }

    /// <summary>The file's text for these entries (what the in-game brush writes).</summary>
    public static string ToJson(IEnumerable<Entry> entries)
    {
        var biomes = new JArray();
        foreach (Entry e in entries)
            biomes.Add(new JObject { ["rgb"] = new JArray(e.R, e.G, e.B), ["name"] = e.Name });
        var root = new JObject { ["version"] = Version, ["biomes"] = biomes };
        return root.ToString(Newtonsoft.Json.Formatting.Indented);
    }

    /// <summary>This legend with one more entry (a colour that is not in it yet); the legend itself when the name is already there.</summary>
    public EwdBiomeLegend With(string name, int rgb)
    {
        if (IndexOfName(name) >= 0) return this;
        var list = new List<Entry>(Entries) { new Entry(rgb & 0xFFFFFF, name) };
        return new EwdBiomeLegend(list, new List<string>());
    }

    private static bool TryRgb(JToken? token, out int rgb)
    {
        rgb = 0;
        if (token is not JArray a || a.Count != 3) return false;
        int v = 0;
        for (int i = 0; i < 3; i++)
        {
            if (a[i].Type != JTokenType.Integer) return false;
            long c = a[i].Value<long>();
            if (c < 0 || c > 255) return false;
            v = (v << 8) | (int)c;
        }
        rgb = v;
        return true;
    }

    /// <summary>What the biome map reads as black (no opinion): every channel below 8.</summary>
    public static bool IsBlack(int rgb) => ((rgb >> 16) & 255) < 8 && ((rgb >> 8) & 255) < 8 && (rgb & 255) < 8;

    public static string Describe(int rgb) => string.Format(CultureInfo.InvariantCulture, "({0}, {1}, {2})", (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    // ---- resolving the names through EWD ----------------------------------------------------------------------------------------------

    /// <summary>The bits EWD gives this legend's names right now. Immutable.</summary>
    public sealed class Resolution
    {
        /// <summary>The biome of entry i (None when EWD does not know the name, or is not installed).</summary>
        public readonly Heightmap.Biome[] Biomes;
        /// <summary>The names EWD did not resolve, sorted, without duplicates.</summary>
        public readonly IReadOnlyList<string> Unresolved;
        public readonly bool EwdInstalled;
        /// <summary>EWD's names object the resolution was made from (<see cref="IEwdBiomeResolver.NamesVersion"/>), to see when it is out of date.</summary>
        public readonly object? NamesVersion;

        internal Resolution(Heightmap.Biome[] biomes, List<string> unresolved, bool installed, object? version)
        {
            Biomes = biomes;
            Unresolved = unresolved;
            EwdInstalled = installed;
            NamesVersion = version;
        }

        public static readonly Resolution None = new(new Heightmap.Biome[0], new List<string>(), false, null);

        /// <summary>The biome of entry <paramref name="index"/>, None for any other number. Thread safe, no allocation.</summary>
        public Heightmap.Biome BiomeOf(int index) => (uint)index < (uint)Biomes.Length ? Biomes[index] : Heightmap.Biome.None;

        /// <summary>
        /// The names that had a bit in <paramref name="previous"/> and have none now (Expand World Data rebuilt its names and no longer knows them: its yaml lost the biome, or the mod that adds it is gone). Sorted,
        /// without duplicates. A name that never resolved is not listed: <see cref="Unresolved"/> says that one. Both resolutions must come from the same legend.
        /// </summary>
        public List<string> LostSince(EwdBiomeLegend legend, Resolution previous)
        {
            var lost = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            if (previous == null || legend == null) return new List<string>();
            int n = Math.Min(Math.Min(Biomes.Length, previous.Biomes.Length), legend.Entries.Count);
            for (int i = 0; i < n; i++)
                if (previous.Biomes[i] != Heightmap.Biome.None && Biomes[i] == Heightmap.Biome.None) lost.Add(legend.Entries[i].Name);
            return new List<string>(lost);
        }

        /// <summary>Same entries, same bits.</summary>
        public bool SameAs(Resolution other)
        {
            if (other == null || other.Biomes.Length != Biomes.Length) return false;
            for (int i = 0; i < Biomes.Length; i++) if (Biomes[i] != other.Biomes[i]) return false;
            return true;
        }
    }

    /// <summary>
    /// Asks <paramref name="resolver"/> for the bit of every name. A name it does not know, a vanilla name (the legend is for EWD's own biomes; the nine base colours paint the game's) and a multi-bit answer read as
    /// None (no opinion). Without EWD every name is unresolved.
    /// </summary>
    public Resolution Resolve(IEwdBiomeResolver resolver)
    {
        var biomes = new Heightmap.Biome[Entries.Count];
        var unresolved = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        bool installed = false;
        object? version = null;
        try
        {
            installed = resolver.Installed;
            version = installed ? resolver.NamesVersion : null;
        }
        catch (Exception) { installed = false; }
        for (int i = 0; i < Entries.Count; i++)
        {
            Entry e = Entries[i];
            Heightmap.Biome b = Heightmap.Biome.None;
            try
            {
                if (installed && !IsVanillaName(e.Name) && resolver.TryGetBiome(e.Name, out Heightmap.Biome found) && IsSingleBit(found)) b = found;
            }
            catch (Exception) { b = Heightmap.Biome.None; }
            biomes[i] = b;
            if (b == Heightmap.Biome.None) unresolved.Add(e.Name);
        }
        return new Resolution(biomes, new List<string>(unresolved), installed, version);
    }

    /// <summary>
    /// Colours the Studio and the in-game brush give well-known EWD biomes, so that the same biome has the same colour in every world's legend. Only a hint: a colour that is not free on a map (it
    /// is black, a base or alt-biome colour, or already in the legend) is not used and the usual choice is made. Keys are lower case.
    /// <c>wastes</c>: The Wastes (MonkeyMagicMan, <c>expand_biomes_wastes.yaml</c>), EWD's own map colour <c>0.85, 0.6, 0.25</c> as bytes.
    /// </summary>
    public static readonly System.Collections.Generic.IReadOnlyDictionary<string, int> KnownColours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["wastes"] = (217 << 16) | (153 << 8) | 64
    };

    /// <summary>The known colour of a biome name (<see cref="KnownColours"/>), or -1.</summary>
    public static int KnownColour(string? name) => name != null && KnownColours.TryGetValue(name.Trim(), out int c) ? c : -1;

    /// <summary>The ten biome names of the game itself (EWD's <c>OriginalBiomes</c>); every other name EWD knows is one of its own. A legend lists EWD's own biomes only.</summary>
    public static bool IsVanillaName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (string v in VanillaNames)
            if (string.Equals(v, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static readonly string[] VanillaNames = { "None", "Meadows", "Swamp", "Mountain", "BlackForest", "Plains", "AshLands", "DeepNorth", "Ocean", "Mistlands" };

    private static bool IsSingleBit(Heightmap.Biome b)
    {
        uint v = unchecked((uint)(int)b);
        return v != 0 && (v & (v - 1)) == 0;
    }

    /// <summary>
    /// The one warning a host logs for the names that read as no opinion (null when every name resolved): EWD is not installed, or does not know these names. The black pixels' rule then applies there
    /// (EWD's own placement, or the game's).
    /// </summary>
    public static string? UnresolvedWarning(Resolution r, string mapFile = "biomemap.png")
    {
        if (r.Unresolved.Count == 0) return null;
        string names = string.Join(", ", r.Unresolved);
        return r.EwdInstalled
            ? $"{FileName} names biome(s) Expand World Data does not know: {names}. Their colours on {mapFile} read as no opinion (black) until its expand_biomes*.yaml has them."
            : $"{FileName} names Expand World Data biome(s) ({names}), but Expand World Data is not installed: their colours on {mapFile} read as no opinion (black).";
    }

    /// <summary>
    /// Why a client of somebody else's server cannot play this world (null when every name resolved): the server may paint these biomes and its client would not. Said with the names, as the join refusal
    /// (through <c>MapDecodeFailure</c>, which names the file). Only a client WITHOUT Expand World Data is refused: EWD syncs the server's expand_biomes yaml to its clients, so a client
    /// with EWD knows exactly the names the server knows, and a name both lack reads as no opinion on both (the client warns, as the host does).
    /// </summary>
    public static string? ClientRefusal(Resolution r)
    {
        if (r.Unresolved.Count == 0 || r.EwdInstalled) return null;
        return "this world's biome map uses Expand World Data biomes (" + string.Join(", ", r.Unresolved)
               + ") and Expand World Data is not installed on your machine. Install the same Expand World Data as the server";
    }
}
