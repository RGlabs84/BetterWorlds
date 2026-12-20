// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Globalization;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// Builds the forest state of a world from its map config and its <c>forestmap.png</c> (pure: bytes and text in, <see cref="ForestState"/> out). A world is "configured" for forest when its cfg has any Forest key or it has
/// a forest map; a world that is not leaves the game's forest alone (no patch). Defaults are Better Continents': Forest Scale 0.5 (the game's own size), Forest Amount 0.5 (neutral), Forest Factor Overrides All Trees false,
/// Forestmap Multiply 1, Forestmap Add 1.
/// </summary>
public static class ForestLoader
{
    public const string FileName = MapFiles.Forestmap;

    public sealed class Result
    {
        public ForestState State = ForestState.Vanilla;
        /// <summary>The world has forest settings or a forest map (it may still need no patch).</summary>
        public bool Configured;
        /// <summary>Lines for the log.</summary>
        public readonly List<MapNote> Notes = new List<MapNote>();
        /// <summary>One line for the Utilities tab ("forestmap.png 8001 x 8001 ..., Multiply 0 / Add 1, trees follow the forest factor").</summary>
        public string Summary = "none";
    }

    public static readonly string[] Keys =
    {
        MapCfg.ForestScale, MapCfg.ForestAmount, MapCfg.ForestFactorOverridesAllTrees, MapCfg.ForestmapMultiply, MapCfg.ForestmapAdd,
    };

    /// <summary>True when the cfg has any Forest key.</summary>
    public static bool HasForestKeys(MapCfg cfg)
    {
        foreach (string k in Keys) if (cfg.Has(k)) return true;
        return false;
    }

    private static float Setting(MapCfg cfg, string key, float fallback, float min, float max, Result r)
    {
        if (!cfg.Has(key)) return fallback;
        if (!cfg.TryFloat(key, out float v))
        {
            cfg.TryString(key, out string raw);
            r.Notes.Add(new MapNote(MapNoteLevel.Warning, $"Forest: {key} = '{raw}' is not a number; {Fmt(fallback)} is used."));
            return fallback;
        }
        float c = MapMath.Clamp(v, min, max);
        if (c != v) r.Notes.Add(new MapNote(MapNoteLevel.Warning, $"Forest: {key} = {Fmt(v)} is outside {Fmt(min)} to {Fmt(max)}; {Fmt(c)} is used."));
        return c;
    }

    private static string Fmt(float f) => f.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads the settings and decodes the map. <paramref name="mapBytes"/> is the forestmap.png file or null for none; a map that cannot be read is reported and left out (the amount offset still applies).
    /// </summary>
    public static Result Build(MapCfg cfg, MapSquare square, byte[]? mapBytes)
    {
        var r = new Result();
        r.Configured = HasForestKeys(cfg) || mapBytes != null;
        if (!r.Configured) return r;

        float scaleSetting = Setting(cfg, MapCfg.ForestScale, 0.5f, 0f, 10f, r);
        float amountSetting = Setting(cfg, MapCfg.ForestAmount, 0.5f, 0f, 1f, r);
        float multiply = Setting(cfg, MapCfg.ForestmapMultiply, 1f, 0f, 1f, r);
        float add = Setting(cfg, MapCfg.ForestmapAdd, 1f, 0f, 1f, r);
        bool overrides = false;
        if (cfg.Has(MapCfg.ForestFactorOverridesAllTrees) && !cfg.TryBool(MapCfg.ForestFactorOverridesAllTrees, out overrides))
            r.Notes.Add(new MapNote(MapNoteLevel.Warning, "Forest: Forest Factor Overrides All Trees must be true or false; false is used."));

        ForestMapData? map = null;
        string mapText = "no forestmap.png";
        MapDecodeFailure.Resolve(FileName);
        if (mapBytes != null)
        {
            MapGrid16? grid = MapLoader.Grey16(mapBytes, FileName, out string? problem);
            if (grid == null)
            {
                r.Notes.Add(new MapNote(MapNoteLevel.Error, $"Forest: {problem} The forest map is not used."));
                // (the note is the error in the log; a client of a server that reads this map must not go on without it, a host shows it in the Utilities status)
                MapDecodeFailure.Report(FileName, problem ?? $"{FileName} could not be read", "The forest map is not used (the forest factor is the game's own).", alreadyLogged: true);
                mapText = "forestmap.png UNREADABLE";
            }
            else
            {
                map = new ForestMapData(grid);
                mapText = "forestmap.png " + grid.Describe();
            }
        }

        float scale = ForestMath.FeatureScaleCurve(scaleSetting);
        float offset = ForestMath.AmountOffsetOf(amountSetting);
        r.State = new ForestState(scale, offset, multiply, add, overrides, map, square);
        r.Summary = $"{mapText}; Multiply {Fmt(multiply)} / Add {Fmt(add)}; scale {Fmt(scaleSetting)} (x{scale:0.#######}), amount {Fmt(amountSetting)}"
                    + (overrides ? "; every tree follows the forest factor" : "")
                    + (r.State.NeedsPatch ? "" : "; nothing to patch");
        return r;
    }
}
