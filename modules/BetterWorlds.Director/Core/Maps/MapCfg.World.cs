using System;

namespace BetterWorlds.Director.Core.Maps;

public sealed partial class MapCfg
{
    /// <summary>
    /// The current world's map config (or the templates', at the main menu): <c>heightmap.cfg</c> through <see cref="WorldConfigStore"/>; if that is absent or holds no known key, the first other <c>*.cfg</c> in
    /// ordinal order that does (a Better Continents <c>export.cfg</c> or VALtima's <c>valtima-bc.cfg</c> dropped into the folder), exactly the rule BetterLands has always used. Host and single player only:
    /// a remote client has the server's heightmap.cfg or nothing, never a stray local file. <paramref name="source"/> is the file that was read ("heightmap.cfg", "export.cfg (legacy)", or "none").
    /// Never throws.
    /// </summary>
    public static MapCfg ForWorld(out string source)
    {
        source = "none";
        try
        {
            string? text = WorldConfigStore.ReadText(FileName);
            MapCfg cfg = Parse(text);
            if (text != null && cfg.HasKnownKey)
            {
                cfg.Source = FileName;
                source = FileName;
                return cfg;
            }
            if (!WorldConfigStore.IsRemoteClient)
            {
                foreach (string name in WorldConfigStore.ListFiles("*.cfg"))
                {
                    if (name.Equals(FileName, StringComparison.OrdinalIgnoreCase)) continue;
                    MapCfg legacy = Parse(WorldConfigStore.ReadText(name));
                    if (!legacy.HasKnownKey) continue;
                    legacy.Source = name;
                    source = name + " (legacy)";
                    return legacy;
                }
            }
            if (text != null) { cfg.Source = FileName; source = FileName + " (no known key)"; return cfg; }
        }
        catch (Exception ex)
        {
            MapLog.Warn($"[Maps] heightmap.cfg could not be read: {ex.Message}");
        }
        return Empty;
    }

    /// <summary><see cref="ForWorld(out string)"/> without the source.</summary>
    public static MapCfg ForWorld() => ForWorld(out _);
}
