// Portions derived from Better Continents (DebugUtils.AltBiomes.cs "bc ab" and BetterContinents.AltBiomeReport.cs ShowPins / HidePins / Export, LGPL-2.1, by Wubarrk).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BetterWorlds.Director.Core.Export;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// Better Continents' <c>bc ab</c> words that <c>bw_altbiomes</c> did not have (matrix 6.1):
/// <list type="bullet">
/// <item><c>info</c>: the report (<see cref="AltBiomeReport.Summary"/>) and the planted regions; <c>show [filter]</c> / <c>hide</c>: map pins on every region with an alt biome (this machine's map, not
/// saved); <c>export</c>: a PNG of the grid (biome colours, alt-biome regions tinted, planted ones striped, borders dark) and a .txt report. These say where alt biomes are, so on a client they need
/// devcommands, like <c>list</c>.</item>
/// <item><c>overrides</c>, and a value word with no value: what the world uses.</item>
/// <item>The edits (<see cref="AltBiomeEdits"/>): the value words, <c>set</c>, <c>clear</c>, <c>reroll</c>. Where Better Continents changed its settings in memory, these edit the world's
/// <c>altbiomes.json</c> through design mode, as the Studio does: the host writes it, a remote admin's write goes to the server, and the pipeline places the alt biomes again on every machine.
/// A world that is not in design mode is never edited.</item>
/// <item><c>rebuild</c>: the biome grid and its alt biomes built again from the world's files, on the machine that runs the world (design mode; a remote admin's word is sent there).</item>
/// </list>
/// </summary>
internal static class AltBiomeWords
{
    private static readonly string[] Own = { "info", "show", "hide", "export", "rebuild", "overrides" };

    /// <summary>The words this class answers (for the command's tab list and usage).</summary>
    internal static IEnumerable<string> Words => Own.Concat(new[] { "set", "clear", "reroll" }).Concat(AltBiomeEdits.ValueWords);

    internal static bool Handles(string word) => Own.Contains(word) || AltBiomeEdits.IsEditWord(word);

    private static readonly List<Minimap.PinData> Pins = new List<Minimap.PinData>();

    internal static void Run(string word, string rest, Action<string> say)
    {
        switch (word)
        {
            case "info":
            case "show":
            case "export":
            {
                AltBiomeWorldData? data = AltBiomeReport.LiveData();
                if (data == null)
                {
                    say("No alt biome data yet: load a world first.");
                    return;
                }
                if (ZNet.instance != null && !ZNet.instance.IsServer() && !Terminal.m_cheat)
                {
                    say($"bw_altbiomes {word} reveals where the alt biomes are; it needs devcommands on a client.");
                    return;
                }
                if (word == "info")
                {
                    foreach (string l in AltBiomeReport.Summary(data, detailed: false, "bw_altbiomes info")) say(l);
                    foreach (string l in AltBiomeReport.PlantedLines(data, 40)) say(l);
                }
                else if (word == "show") say(ShowPins(data, rest));
                else Export(data, say);
                return;
            }
            case "hide":
                say(HidePins());
                return;
            case "overrides":
            {
                string text = AltBiomeEngine.Snapshot.Options.FormatOverrides();
                say(text.Length == 0 ? "No alt-biome overrides." : text);
                return;
            }
            case "rebuild":
                Rebuild(say);
                return;
        }
        if (AltBiomeEdits.IsValueWord(word) && rest.Length == 0)
        {
            say($"{word} = {AltBiomeEdits.Describe(AltBiomeEngine.Snapshot.Options, word)} ({AltBiomeEdits.Accepts(word)}). 'bw_altbiomes {word} <value>' changes it in design mode.");
            return;
        }
        Edit(word, rest, say);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- edits

    /// <summary>Why this machine may not edit the world's alt-biome files now (null when it may).</summary>
    private static string? EditRefusal()
    {
        if (!WorldConfigStore.InWorld) return "load a world first";
        if (WorldConfigStore.IsLegacyWorld) return "this world runs on Better Continents; its own 'bc ab' words edit it";
        if (!DesignMode.Active) return $"{AltBiomeEdits.FileName} is frozen with the world: turn on design mode (F7 > Utilities) to change it while the world runs";
        if (!DesignMode.CanEdit) return "only the host or an admin can change the world";
        return null;
    }

    private static void Edit(string word, string rest, Action<string> say)
    {
        string? refusal = EditRefusal();
        if (refusal != null)
        {
            say($"bw_altbiomes {word}: {refusal}. Nothing was changed.");
            return;
        }
        string? current = WorldConfigStore.ReadText(AltBiomeEdits.FileName);
        var random = new System.Random();
        if (!AltBiomeEdits.TryEdit(current, word, rest, () => random.Next(int.MinValue, int.MaxValue), out string json, out string message, out string error))
        {
            say($"bw_altbiomes {word}: {error}.");
            return;
        }
        if (word == "set")
        {
            string[] parts = rest.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string name = string.Join(" ", parts.Take(Math.Max(0, parts.Length - 2)));
            bool known = AltBiomeOptions.IsPattern(name)
                ? AltBiomeList.m_altBiomes.Count == 0 || AltBiomeList.m_altBiomes.Any(a => AltBiomeOptions.GlobMatches(name, a.m_name ?? ""))
                : AltBiomeList.m_altBiomes.Count == 0 || AltBiomeList.m_altBiomes.Any(a => string.Equals(a.m_name, name, StringComparison.OrdinalIgnoreCase));
            if (!known) say($"Note: no loaded alt biome matches '{name}' (bw_altbiomes names lists them).");
        }
        if (!WorldConfigStore.WriteText(AltBiomeEdits.FileName, json))
        {
            say($"bw_altbiomes {word}: {AltBiomeEdits.FileName} could not be written (see the log). Nothing was changed.");
            return;
        }
        // As the Studio and the Live Bridge do: the modules read the file again (BetterLands publishes the new options), then the design pipeline pushes it and places the alt biomes again
        // everywhere. On a remote admin's machine the write was staged and this uploads it; the server applies it the same way.
        try { ModuleRegistry.DispatchExternalFileChanged(WorldConfigStore.ResolveWritePath(AltBiomeEdits.FileName)); }
        catch (Exception ex) { say($"bw_altbiomes {word}: the alt-biome settings could not be read again here ({ex.Message})."); }
        DesignMode.NotifyWorldgenChanged("bw_altbiomes", new[] { AltBiomeEdits.FileName }, (Rect?)null);
        say($"{AltBiomeEdits.FileName}: {message}. " + (WorldConfigStore.IsRemoteClient
            ? "Sent to the server, which places the alt biomes again for everyone."
            : "The alt biomes are placed again (design mode sends the change to every player); the zones are regenerated when you choose it in the design offer."));
    }

    private static void Rebuild(Action<string> say)
    {
        string? refusal = EditRefusal();
        if (refusal != null)
        {
            say($"bw_altbiomes rebuild: {refusal}.");
            return;
        }
        if (WorldConfigStore.IsRemoteClient)
        {
            say(ConsoleRoute.SendToServer("bw_altbiomes rebuild")
                ? "bw_altbiomes rebuild: sent to the server (it rebuilds its grid; every client already builds the same one from the same files)."
                : "bw_altbiomes rebuild: not connected.");
            return;
        }
        say("Rebuilding the biome grid, its regions and their alt biomes from this world's files...");
        BiomeGridRebuilder.RebuildAsync("bw_altbiomes rebuild", (WorldRect?)null, ok =>
        {
            int tiles = 0;
            try { if (ok) tiles = AltBiomeLive.RefreshLoadedHeightmaps(); } catch (Exception) { /* the tiles re-read on their own later */ }
            say(ok
                ? $"bw_altbiomes rebuild: done, {tiles} loaded terrain tile(s) re-read their regions. The zones are not regenerated: F7 > Utilities, or bw_zonesreset, does that."
                : "bw_altbiomes rebuild: the grid was not rebuilt (" + BiomeGridRebuilder.LastSummary + ").");
        });
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- pins

    private static string ShowPins(AltBiomeWorldData data, string filter)
    {
        Minimap? map = Minimap.instance;
        if (map == null) return "This machine has no map to pin on (a dedicated server).";
        HidePins();
        GridState state = AltBiomeRegions.StateOf(data);
        AltBiomeRegions.EnsureFacts(data);
        filter = (filter ?? "").Trim();
        foreach (BiomeSector sector in data.Sectors)
        {
            if (sector.AltBiomes.Count == 0) continue;
            string names = string.Join(", ", sector.AltBiomes.Select(a => a.m_name));
            if (filter.Length > 0 && names.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            string label = $"{names} (#{AltBiomeRegions.FactsOf(data, sector).Id}{(AltBiomeReport.IsPlanted(state, sector) ? ", planted" : "")})";
            Pins.Add(map.AddPin(new Vector3(sector.Center.x, 0f, sector.Center.y), Minimap.PinType.Icon3, label, false, false));
        }
        return $"Pinned {Pins.Count} alt-biome region(s){(filter.Length > 0 ? " matching '" + filter + "'" : "")} on your map (not saved; 'bw_altbiomes hide' removes them).";
    }

    private static string HidePins()
    {
        Minimap? map = Minimap.instance;
        int n = 0;
        if (map != null)
            foreach (Minimap.PinData pin in Pins)
            {
                try { map.RemovePin(pin); n++; }
                catch (Exception) { /* the map was rebuilt: the pin is gone already */ }
            }
        Pins.Clear();
        return $"Removed {n} alt-biome pin(s).";
    }

    // ---------------------------------------------------------------------------------------------------------------------------------- export

    private static readonly Dictionary<Heightmap.Biome, int> BiomeRgb = new Dictionary<Heightmap.Biome, int>
    {
        [Heightmap.Biome.Meadows] = 0x00FF00, [Heightmap.Biome.BlackForest] = 0x007F00, [Heightmap.Biome.Swamp] = 0x7F7F00, [Heightmap.Biome.Mountain] = 0xFFFFFF,
        [Heightmap.Biome.Plains] = 0xFFFF00, [Heightmap.Biome.Mistlands] = 0x7F7F7F, [Heightmap.Biome.AshLands] = 0xFF0000, [Heightmap.Biome.DeepNorth] = 0x00FFFF,
        [Heightmap.Biome.Ocean] = 0x0000FF,
    };

    /// <summary>The PNG's side at most: a bigger grid is drawn every n-th point.</summary>
    internal const int MaxExportSide = 4096;

    /// <summary>An alt biome's tint: its default legend colour, or a colour made from its name for a modded one.</summary>
    private static int AltRgb(string? name)
    {
        int i = AltBiomePalette.IndexOf(name);
        if (i >= 0) return AltBiomePalette.RgbOf(i);
        Color c = Color.HSVToRGB((uint)AltBiomeOptions.StableHash(name ?? "") % 360u / 360f, 0.9f, 1f);
        return ((int)(c.r * 255f) << 16) | ((int)(c.g * 255f) << 8) | (int)(c.b * 255f);
    }

    private static int Lerp(int a, int b, float t)
    {
        int ch(int shift) => (int)Math.Round(((a >> shift) & 255) + ((((b >> shift) & 255) - ((a >> shift) & 255)) * t));
        return (ch(16) << 16) | (ch(8) << 8) | ch(0);
    }

    private static void Export(AltBiomeWorldData data, Action<string> say)
    {
        try
        {
            GridState state = AltBiomeRegions.StateOf(data);
            AltBiomeRegions.EnsureFacts(data);
            string world = WorldGenerator.instance?.m_world?.m_name ?? ZNet.World?.m_name ?? "world";
            string dir;
            try { dir = Path.Combine(Utils.GetSaveDataPath(FileHelpers.FileSource.Local), "BetterWorlds", "altbiomes"); }
            catch (Exception) { dir = Path.Combine(WorldConfigStore.GlobalDir, "altbiomes"); }
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture);
            string baseName = $"{WorldCacheFile.SafeFileName(world)}-altbiomes-{stamp}";
            string png = Path.Combine(dir, baseName + ".png");
            string txt = Path.Combine(dir, baseName + ".txt");

            int size = data.Size;
            int step = Math.Max(1, (size + MaxExportSide - 1) / MaxExportSide);
            int side = (size + step - 1) / step;
            BiomeSector?[,] sectors = data.PointSectors;
            using (var writer = new ExportPngWriter(png, side, side, 3, 8))
            {
                var row = new byte[writer.RowBytes];
                // file row 0 is the north: the grid's highest y (world z grows with y)
                for (int r = 0; r < side; r++)
                {
                    int y = size - 1 - r * step;
                    for (int c = 0; c < side; c++)
                    {
                        int x = c * step;
                        BiomeSector? s = sectors[x, y];
                        int rgb = s != null && BiomeRgb.TryGetValue(s.Biome, out int b) ? b : s != null ? 0x404040 : 0;
                        if (s != null && s.AltBiomes.Count > 0) rgb = Lerp(rgb, AltRgb(s.AltBiomes[0].m_name), 0.7f);
                        if (s != null && AltBiomeReport.IsPlanted(state, s) && ((x / step + y / step) & 7) == 0) rgb = 0xFF00FF;
                        bool border = s != null && x >= step && y >= step && x + step < size && y + step < size
                                      && (sectors[x - step, y] != s || sectors[x + step, y] != s || sectors[x, y - step] != s || sectors[x, y + step] != s);
                        if (border) rgb = Lerp(rgb, 0, 0.5f);
                        row[c * 3] = (byte)(rgb >> 16);
                        row[c * 3 + 1] = (byte)(rgb >> 8);
                        row[c * 3 + 2] = (byte)rgb;
                    }
                    writer.WriteRows(row, 0, 1);
                }
                writer.Complete();
            }

            var lines = AltBiomeReport.Summary(data, detailed: false, "export");
            lines.AddRange(AltBiomeReport.PlantedLines(data, int.MaxValue));
            lines.Add("");
            lines.Add($"The PNG: {side} x {side} px, north up, one pixel per {(step == 1 ? "grid point" : step + " grid points")} ({F(AltBiomePlacement.CellMetres(data) * step)} m).");
            lines.Add("Legend (the tint of a region whose first alt biome is):");
            foreach (AltBiome alt in AltBiomeList.m_altBiomes.Where(a => a.Sectors.Count > 0))
                lines.Add($"  #{AltRgb(alt.m_name):X6} {alt.m_name}");
            lines.Add("  magenta stripes: a planted region; darkened pixels: region borders");
            lines.Add("");
            lines.Add("Regions with alt biomes:");
            lines.AddRange(AltBiomeReport.ListSectors(data, "", int.MaxValue));
            lines.Add("");
            lines.Add("All regions:");
            lines.AddRange(AltBiomeReport.ListSectors(data, "all", int.MaxValue));
            File.WriteAllLines(txt, lines);
            say($"Alt-biome map exported to {png} (report: {txt}).");
        }
        catch (Exception ex)
        {
            say($"bw_altbiomes export failed: {ex.Message}");
        }
    }

    private static string F(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);
}
