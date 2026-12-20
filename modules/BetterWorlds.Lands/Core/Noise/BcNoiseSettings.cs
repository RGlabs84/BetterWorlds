// Derived from Better Continents 10 (LGPL-2.1): Noise.cs (NoiseStackSettings, NoiseSettings, NoiseLayer: the fields, their defaults and CreateNoise).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Lands.Core.Noise;

/// <summary>
/// One FastNoiseLite set-up of a noise layer (BC10's <c>NoiseStackSettings.NoiseSettings</c>, every field by its BC10 name): the noise itself, a warp, a mask or a mask's warp. Read from
/// <c>noisestack.json</c> on the main thread and copied into the immutable runtime (<see cref="BcNoiseStack"/>); never read by a worker.
/// </summary>
internal sealed class BcNoiseSettings
{
    public int Version = 1;

    // Basic
    public FastNoiseLite.NoiseType NoiseType;
    public float Frequency;
    public float Aspect;

    // Fractal settings
    public FastNoiseLite.FractalType FractalType;
    public int FractalOctaves;
    public float FractalLacunarity;
    public float FractalGain;
    public float FractalWeightedStrength;
    public float FractalPingPongStrength;

    // Cellular noise
    public FastNoiseLite.CellularDistanceFunction CellularDistanceFunction;
    public FastNoiseLite.CellularReturnType CellularReturnType;
    public float CellularJitter;

    // Warp
    public FastNoiseLite.DomainWarpType DomainWarpType;
    public float DomainWarpAmp;

    // Filters
    public bool Invert;
    public bool UseSmoothThreshold;
    public float SmoothThresholdStart;
    public float SmoothThresholdEnd = 1;
    public bool UseThreshold;
    public float Threshold;
    public bool UseRange;
    public float RangeStart;
    public float RangeEnd = 1;
    public bool UseOpacity;
    public float Opacity = 1;

    public BcBlendMode BlendMode = BcBlendMode.Normal;

    /// <summary>BC10's <c>NoiseSettings.Default()</c>: what a field a file leaves out takes (and a layer without noise settings).</summary>
    public static BcNoiseSettings Default() => new()
    {
        NoiseType = FastNoiseLite.NoiseType.OpenSimplex2,
        Frequency = 0.0005f,
        Aspect = 1,
        FractalType = FastNoiseLite.FractalType.FBm,
        FractalOctaves = 7,
        FractalLacunarity = 2,
        FractalGain = 0.5f,
        FractalWeightedStrength = 0,
    };

    /// <summary>
    /// BC10's <c>NoiseSettings.CreateNoise</c>: a FastNoiseLite set up from these fields, its frequency divided by the world's GlobalScale (BC10's <c>Settings.GlobalScale</c>; 1 for a world made from the config,
    /// 0.99999994 in the four presets).
    /// </summary>
    public FastNoiseLite CreateNoise(int seed, float globalScale)
    {
        var noise = new FastNoiseLite(seed);

        noise.SetNoiseType(NoiseType);
        noise.SetFrequency(Frequency / globalScale);
        noise.SetFractalType(FractalType);
        noise.SetFractalOctaves(FractalOctaves);
        noise.SetFractalLacunarity(FractalLacunarity);
        noise.SetFractalGain(FractalGain);
        noise.SetFractalWeightedStrength(FractalWeightedStrength);
        noise.SetFractalPingPongStrength(FractalPingPongStrength);

        noise.SetCellularDistanceFunction(CellularDistanceFunction);
        noise.SetCellularReturnType(CellularReturnType);
        noise.SetCellularJitter(CellularJitter);

        noise.SetDomainWarpType(DomainWarpType);
        noise.SetDomainWarpAmp(DomainWarpAmp);
        return noise;
    }
}

/// <summary>One layer (BC10's <c>NoiseStackSettings.NoiseLayer</c>): the noise, and optionally its warp, a mask and the mask's warp (a mask's warp without a mask is not used, as in BC10).</summary>
internal sealed class BcNoiseLayerSettings
{
    public int Version = 1;
    public BcNoiseSettings noiseSettings = BcNoiseSettings.Default();
    public BcNoiseSettings? noiseWarpSettings;
    public BcNoiseSettings? maskSettings;
    public BcNoiseSettings? maskWarpSettings;
}

/// <summary>
/// <c>noisestack.json</c> (CONTRACT-BC format 9): BetterWorlds' JSON form of BC10's <c>NoiseStackSettings</c>, every field by its BC10 name, plus <c>"version": 1</c> and BC10's world setting
/// <c>GlobalScale</c> (the divisor of every frequency; 1 when left out). Enum fields take BC10's names ("OpenSimplex2", "FBm", "Multiply", ...) or its numbers. A field a layer leaves out takes the value of
/// BC10's <c>NoiseSettings.Default()</c> (OpenSimplex2, frequency 0.0005, aspect 1, FBm, 7 octaves, lacunarity 2, gain 0.5; the filters off; smooth threshold and range ending at 1; opacity 1; Normal).
/// <code>
/// { "version": 1, "GlobalScale": 1,
///   "NoiseLayers": [ { "Version": 1, "noiseSettings": { "NoiseType": "OpenSimplex2", "Frequency": 0.0004, ... }, "noiseWarpSettings": null, "maskSettings": { ... }, "maskWarpSettings": { ... } } ] }
/// </code>
/// </summary>
internal sealed class BcNoiseStackSettings
{
    public const string FileName = LandsFiles.NoiseStack;
    public const int FormatVersion = 1;
    /// <summary>More layers than this are not read (each costs every base height of the world a few noise evaluations).</summary>
    public const int MaxLayers = 32;
    /// <summary>FastNoiseLite's octaves are clamped to this (BC10's editor allowed 1 to 10; a file with thousands would stall every terrain build).</summary>
    public const int MaxOctaves = 16;

    public int Version = FormatVersion;
    public float GlobalScale = 1f;
    public readonly List<BcNoiseLayerSettings> NoiseLayers = new();

    private static readonly string[] SettingsFields =
    {
        "Version", "NoiseType", "Frequency", "Aspect", "FractalType", "FractalOctaves", "FractalLacunarity", "FractalGain", "FractalWeightedStrength", "FractalPingPongStrength",
        "CellularDistanceFunction", "CellularReturnType", "CellularJitter", "DomainWarpType", "DomainWarpAmp", "Invert", "UseSmoothThreshold", "SmoothThresholdStart", "SmoothThresholdEnd",
        "UseThreshold", "Threshold", "UseRange", "RangeStart", "RangeEnd", "UseOpacity", "Opacity", "BlendMode",
    };
    private static readonly string[] LayerFields = { "Version", "noiseSettings", "noiseWarpSettings", "maskSettings", "maskWarpSettings" };

    /// <summary>
    /// Reads a <c>noisestack.json</c> text. False (with <paramref name="error"/>) when it cannot be used at all: not JSON, not an object, no <c>NoiseLayers</c> array, or a newer format. Everything else is read
    /// with a note: an unknown field is ignored, a value that does not read takes its default, the octaves and the layer count are capped. Pure; never throws.
    /// </summary>
    public static bool TryParse(string? text, out BcNoiseStackSettings settings, out string? error, List<string> notes)
    {
        settings = new BcNoiseStackSettings();
        error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = $"{FileName} is empty"; return false; }
        JObject root;
        try
        {
            using var reader = new JsonTextReader(new System.IO.StringReader(text!)) { FloatParseHandling = FloatParseHandling.Double, DateParseHandling = DateParseHandling.None };
            JToken token = JToken.ReadFrom(reader);
            if (token is not JObject o) { error = $"{FileName} is not a JSON object"; return false; }
            root = o;
        }
        catch (Exception ex)
        {
            error = $"{FileName} is not valid JSON ({ex.Message})";
            return false;
        }

        try
        {
            foreach (JProperty p in root.Properties())
                if (!Is(p.Name, "version") && !Is(p.Name, "GlobalScale") && !Is(p.Name, "NoiseLayers"))
                    notes.Add($"unknown field '{p.Name}' ignored");

            JToken? v = Get(root, "version");
            if (v != null)
            {
                if (!TryInt(v, out int version)) notes.Add("'version' is not a number; read as 1");
                else if (version > FormatVersion) { error = $"{FileName} has format version {version}: this BetterWorlds reads {FormatVersion} (a newer BetterWorlds wrote it)"; return false; }
                else settings.Version = version;
            }
            JToken? gs = Get(root, "GlobalScale");
            if (gs != null)
            {
                if (TryFloat(gs, out float g) && g > 0f) settings.GlobalScale = g;
                else notes.Add("'GlobalScale' must be a number above 0; 1 is used");
            }
            JToken? layers = Get(root, "NoiseLayers");
            if (layers is not JArray array) { error = $"{FileName} has no 'NoiseLayers' list"; return false; }
            for (int i = 0; i < array.Count; i++)
            {
                if (settings.NoiseLayers.Count == MaxLayers)
                {
                    notes.Add($"only the first {MaxLayers} layers are used ({array.Count} in the file)");
                    break;
                }
                if (array[i] is not JObject lo) { notes.Add($"layer {i + 1} is not an object; left out"); continue; }
                settings.NoiseLayers.Add(ReadLayer(lo, $"layer {i + 1}", notes));
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"{FileName} could not be read ({ex.Message})";
            return false;
        }
    }

    private static BcNoiseLayerSettings ReadLayer(JObject o, string where, List<string> notes)
    {
        var layer = new BcNoiseLayerSettings();
        foreach (JProperty p in o.Properties())
            if (Array.FindIndex(LayerFields, f => Is(f, p.Name)) < 0) notes.Add($"{where}: unknown field '{p.Name}' ignored");
        JToken? v = Get(o, "Version");
        if (v != null && TryInt(v, out int version)) layer.Version = version;
        JToken? n = Get(o, "noiseSettings");
        if (n is JObject no) layer.noiseSettings = ReadSettings(no, where + " noise", notes);
        else notes.Add($"{where}: no noiseSettings; BC10's default noise is used");
        layer.noiseWarpSettings = Optional(o, "noiseWarpSettings", where + " noise warp", notes);
        layer.maskSettings = Optional(o, "maskSettings", where + " mask", notes);
        layer.maskWarpSettings = Optional(o, "maskWarpSettings", where + " mask warp", notes);
        if (layer.maskSettings == null && layer.maskWarpSettings != null) notes.Add($"{where}: maskWarpSettings without maskSettings is not used (as in Better Continents)");
        return layer;
    }

    private static BcNoiseSettings? Optional(JObject o, string name, string where, List<string> notes)
    {
        JToken? t = Get(o, name);
        if (t == null || t.Type == JTokenType.Null) return null;
        if (t is JObject so) return ReadSettings(so, where, notes);
        notes.Add($"{where}: '{name}' is neither an object nor null; left out");
        return null;
    }

    private static BcNoiseSettings ReadSettings(JObject o, string where, List<string> notes)
    {
        BcNoiseSettings s = BcNoiseSettings.Default();
        foreach (JProperty p in o.Properties())
        {
            int field = Array.FindIndex(SettingsFields, f => Is(f, p.Name));
            if (field < 0) { notes.Add($"{where}: unknown field '{p.Name}' ignored"); continue; }
            JToken t = p.Value;
            string name = SettingsFields[field];
            bool ok = true;
            switch (name)
            {
                case "Version": ok = TryInt(t, out s.Version); break;
                case "NoiseType": ok = TryEnum(t, ref s.NoiseType); break;
                case "Frequency": ok = TryFloat(t, out s.Frequency); break;
                case "Aspect": ok = TryFloat(t, out s.Aspect); break;
                case "FractalType": ok = TryEnum(t, ref s.FractalType); break;
                case "FractalOctaves":
                    ok = TryInt(t, out int octaves);
                    if (ok)
                    {
                        int c = octaves < 1 ? 1 : (octaves > MaxOctaves ? MaxOctaves : octaves);
                        if (c != octaves) notes.Add($"{where}: FractalOctaves {octaves} is outside 1 to {MaxOctaves}; {c} is used");
                        s.FractalOctaves = c;
                    }
                    break;
                case "FractalLacunarity": ok = TryFloat(t, out s.FractalLacunarity); break;
                case "FractalGain": ok = TryFloat(t, out s.FractalGain); break;
                case "FractalWeightedStrength": ok = TryFloat(t, out s.FractalWeightedStrength); break;
                case "FractalPingPongStrength": ok = TryFloat(t, out s.FractalPingPongStrength); break;
                case "CellularDistanceFunction": ok = TryEnum(t, ref s.CellularDistanceFunction); break;
                case "CellularReturnType": ok = TryEnum(t, ref s.CellularReturnType); break;
                case "CellularJitter": ok = TryFloat(t, out s.CellularJitter); break;
                case "DomainWarpType": ok = TryEnum(t, ref s.DomainWarpType); break;
                case "DomainWarpAmp": ok = TryFloat(t, out s.DomainWarpAmp); break;
                case "Invert": ok = TryBool(t, out s.Invert); break;
                case "UseSmoothThreshold": ok = TryBool(t, out s.UseSmoothThreshold); break;
                case "SmoothThresholdStart": ok = TryFloat(t, out s.SmoothThresholdStart); break;
                case "SmoothThresholdEnd": ok = TryFloat(t, out s.SmoothThresholdEnd); break;
                case "UseThreshold": ok = TryBool(t, out s.UseThreshold); break;
                case "Threshold": ok = TryFloat(t, out s.Threshold); break;
                case "UseRange": ok = TryBool(t, out s.UseRange); break;
                case "RangeStart": ok = TryFloat(t, out s.RangeStart); break;
                case "RangeEnd": ok = TryFloat(t, out s.RangeEnd); break;
                case "UseOpacity": ok = TryBool(t, out s.UseOpacity); break;
                case "Opacity": ok = TryFloat(t, out s.Opacity); break;
                case "BlendMode": ok = TryEnum(t, ref s.BlendMode); break;
            }
            if (!ok)
            {
                // the field keeps BC10's default (TryFloat / TryInt / TryBool wrote the default back where they failed)
                RestoreDefault(s, name);
                notes.Add($"{where}: {name} = {Short(t)} does not read; BC10's default is used");
            }
        }
        return s;
    }

    private static void RestoreDefault(BcNoiseSettings s, string name)
    {
        BcNoiseSettings d = BcNoiseSettings.Default();
        switch (name)
        {
            case "Version": s.Version = d.Version; break;
            case "Frequency": s.Frequency = d.Frequency; break;
            case "Aspect": s.Aspect = d.Aspect; break;
            case "FractalLacunarity": s.FractalLacunarity = d.FractalLacunarity; break;
            case "FractalGain": s.FractalGain = d.FractalGain; break;
            case "FractalWeightedStrength": s.FractalWeightedStrength = d.FractalWeightedStrength; break;
            case "FractalPingPongStrength": s.FractalPingPongStrength = d.FractalPingPongStrength; break;
            case "FractalOctaves": s.FractalOctaves = d.FractalOctaves; break;
            case "CellularJitter": s.CellularJitter = d.CellularJitter; break;
            case "DomainWarpAmp": s.DomainWarpAmp = d.DomainWarpAmp; break;
            case "Invert": s.Invert = d.Invert; break;
            case "UseSmoothThreshold": s.UseSmoothThreshold = d.UseSmoothThreshold; break;
            case "SmoothThresholdStart": s.SmoothThresholdStart = d.SmoothThresholdStart; break;
            case "SmoothThresholdEnd": s.SmoothThresholdEnd = d.SmoothThresholdEnd; break;
            case "UseThreshold": s.UseThreshold = d.UseThreshold; break;
            case "Threshold": s.Threshold = d.Threshold; break;
            case "UseRange": s.UseRange = d.UseRange; break;
            case "RangeStart": s.RangeStart = d.RangeStart; break;
            case "RangeEnd": s.RangeEnd = d.RangeEnd; break;
            case "UseOpacity": s.UseOpacity = d.UseOpacity; break;
            case "Opacity": s.Opacity = d.Opacity; break;
            // (an enum that does not read is left as it was: TryEnum writes nothing then)
        }
    }

    // ---- reading JSON values (a file written by hand may say 1 or 1.0 or "1"; floats must be finite) --------------------------------------------------

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static JToken? Get(JObject o, string name)
    {
        foreach (JProperty p in o.Properties()) if (Is(p.Name, name)) return p.Value;
        return null;
    }

    private static bool TryFloat(JToken t, out float value)
    {
        value = 0f;
        double d;
        if (t.Type == JTokenType.Float || t.Type == JTokenType.Integer) d = t.Value<double>();
        else if (t.Type == JTokenType.String && double.TryParse(t.Value<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)) d = parsed;
        else return false;
        float f = (float)d;
        if (float.IsNaN(f) || float.IsInfinity(f)) return false;
        value = f;
        return true;
    }

    private static bool TryInt(JToken t, out int value)
    {
        value = 0;
        if (t.Type == JTokenType.Integer)
        {
            long l = t.Value<long>();
            if (l < int.MinValue || l > int.MaxValue) return false;
            value = (int)l;
            return true;
        }
        if (t.Type == JTokenType.Float)
        {
            double d = t.Value<double>();
            if (Math.Floor(d) != d || d < int.MinValue || d > int.MaxValue) return false;
            value = (int)d;
            return true;
        }
        return t.Type == JTokenType.String && int.TryParse(t.Value<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryBool(JToken t, out bool value)
    {
        value = false;
        if (t.Type == JTokenType.Boolean) { value = t.Value<bool>(); return true; }
        if (t.Type == JTokenType.String)
        {
            string s = (t.Value<string>() ?? "").Trim();
            if (Is(s, "true")) { value = true; return true; }
            if (Is(s, "false")) return true;
        }
        return false;
    }

    /// <summary>An enum by its name (any case) or its number; false, leaving <paramref name="value"/> as it was, for anything else.</summary>
    private static bool TryEnum<T>(JToken t, ref T value) where T : struct, Enum
    {
        if (t.Type == JTokenType.String)
        {
            string s = (t.Value<string>() ?? "").Trim();
            foreach (T e in (T[])Enum.GetValues(typeof(T)))
                if (Is(e.ToString(), s)) { value = e; return true; }
            return false;
        }
        if (TryInt(t, out int n) && Enum.IsDefined(typeof(T), n))
        {
            value = (T)Enum.ToObject(typeof(T), n);
            return true;
        }
        return false;
    }

    private static string Short(JToken t)
    {
        string s = t.ToString(Formatting.None);
        return s.Length > 40 ? s.Substring(0, 40) + "..." : s;
    }

    // ---- describing it (the log, bw_noise info, the F7 Lands tab) -----------------------------------------------------------------------------------

    /// <summary>One line: the layers in a few words each ("3 layers: OpenSimplex2 FBm x7 f0.0004; ... warp, mask; ... Multiply").</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.Append(NoiseLayers.Count).Append(NoiseLayers.Count == 1 ? " layer" : " layers");
        if (GlobalScale != 1f) sb.Append(" (GlobalScale ").Append(F(GlobalScale)).Append(')');
        for (int i = 0; i < NoiseLayers.Count; i++)
        {
            BcNoiseLayerSettings l = NoiseLayers[i];
            sb.Append(i == 0 ? ": " : "; ").Append(Brief(l.noiseSettings));
            if (l.noiseWarpSettings != null) sb.Append(", warp ").Append(l.noiseWarpSettings.FractalType == FastNoiseLite.FractalType.None ? "" : l.noiseWarpSettings.FractalType + " ").Append(F(l.noiseWarpSettings.DomainWarpAmp)).Append(" m");
            if (l.maskSettings != null) sb.Append(", mask").Append(l.maskWarpSettings != null ? " (warped)" : "");
            if (l.noiseSettings.BlendMode != BcBlendMode.Normal) sb.Append(", ").Append(l.noiseSettings.BlendMode);
        }
        return sb.ToString();
    }

    /// <summary>One line per layer and part, every field (bw_noise info full).</summary>
    public IEnumerable<string> Dump()
    {
        for (int i = 0; i < NoiseLayers.Count; i++)
        {
            BcNoiseLayerSettings l = NoiseLayers[i];
            yield return $"Layer {i + 1}:";
            yield return "  noise: " + Full(l.noiseSettings);
            if (l.noiseWarpSettings != null) yield return "  noise warp: " + Full(l.noiseWarpSettings);
            if (l.maskSettings != null) yield return "  mask: " + Full(l.maskSettings);
            if (l.maskSettings != null && l.maskWarpSettings != null) yield return "  mask warp: " + Full(l.maskWarpSettings);
        }
    }

    private static string Brief(BcNoiseSettings s)
        => $"{s.NoiseType} {(s.FractalType == FastNoiseLite.FractalType.None ? "" : s.FractalType + " x" + s.FractalOctaves + " ")}f{F(s.Frequency)}";

    private static string Full(BcNoiseSettings s)
    {
        var sb = new StringBuilder();
        sb.Append($"{s.NoiseType}, frequency {F(s.Frequency)}, aspect {F(s.Aspect)}, {s.FractalType}");
        if (s.FractalType != FastNoiseLite.FractalType.None) sb.Append($" x{s.FractalOctaves} (lacunarity {F(s.FractalLacunarity)}, gain {F(s.FractalGain)}, weighted {F(s.FractalWeightedStrength)}, ping-pong {F(s.FractalPingPongStrength)})");
        if (s.NoiseType == FastNoiseLite.NoiseType.Cellular) sb.Append($", cellular {s.CellularDistanceFunction} {s.CellularReturnType} jitter {F(s.CellularJitter)}");
        if (s.DomainWarpAmp != 0f) sb.Append($", warp {s.DomainWarpType} {F(s.DomainWarpAmp)}");
        if (s.Invert) sb.Append(", inverted");
        if (s.UseSmoothThreshold) sb.Append($", smooth threshold {F(s.SmoothThresholdStart)} to {F(s.SmoothThresholdEnd)}");
        if (s.UseRange) sb.Append($", range {F(s.RangeStart)} to {F(s.RangeEnd)}");
        if (s.UseThreshold) sb.Append($", threshold {F(s.Threshold)}");
        if (s.UseOpacity) sb.Append($", opacity {F(s.Opacity)}");
        sb.Append($", blend {s.BlendMode}");
        return sb.ToString();
    }

    private static string F(float f) => f.ToString("0.#######", CultureInfo.InvariantCulture);
}
