// Derived from Better Continents 10 (LGPL-2.1): BetterContinents.WorldGeneratorPatch.cs (InitializePrefix / ApplyNoiseSettings: the noise stack is seeded by the world's seed and spans the maps' square).

using System;
using System.Collections.Generic;
using System.Globalization;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;

namespace BetterWorlds.Lands.Core.Noise;

/// <summary>
/// The loaded world's noise stack (CONTRACT-BC format 9): <c>noisestack.json</c> from the world's profile (a worldgen file synced to clients, frozen with the world, adopted from the templates), read only by a
/// world that applies Better Continents' terrain keys (<c>maps_worldgen.json</c> <c>BcTerrainKeys</c>: made by BetterWorlds 0.11.2 or later), and seeded as BC10 seeds it: the world's seed (<c>World.m_seed</c>),
/// over the maps' square (2 x (World Size + Edge Size)). <see cref="BcHeights"/> carries the stack to the terrain. The console's <c>bw_noise</c> shows it and reloads it in design mode. Main thread.
/// </summary>
internal static class BcNoiseWorld
{
    public const string FileName = BcNoiseStackSettings.FileName;
    public const string Command = "bw_noise";

    /// <summary>The seed of the world being loaded (set when its config loads; a reload uses it again). 0 at the menu.</summary>
    internal static int WorldSeed;

    /// <summary>One line for the log and bw_noise ("" when the world has no stack).</summary>
    internal static string LastSummary { get; private set; } = "";

    /// <summary>The notes of the last read (unknown fields, values that did not read, caps), for bw_noise info.</summary>
    internal static readonly List<string> LastNotes = new();

    /// <summary>
    /// The stack for the state being published: null when the world has no noisestack.json, does not apply the keys (one log line says the file is not used), or the file cannot be read (one error; on a reload the
    /// previous stack stays). The same object as <paramref name="previous"/> when nothing changed (the same text, seed and square), so a reload of an unchanged file makes no new terrain.
    /// </summary>
    public static BcNoiseStack? Load(BcTerrainKeys keys, LandsWorldState s, BcNoiseStack? previous)
    {
        LastSummary = "";
        if (s.LegacyMode || s.LegacyWorld) { LastNotes.Clear(); return null; }
        string? text = WorldConfigStore.ReadText(FileName);
        if (text == null) { LastNotes.Clear(); return null; }
        if (!keys.Applies)
        {
            BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {FileName} is not used: this world does not apply the Better Continents terrain keys (made before BetterWorlds 0.11.2, or upgraded from Better Continents, whose exported heights already hold its noise).");
            LastSummary = $"{FileName} not used (this world does not apply the Better Continents terrain keys)";
            LastNotes.Clear();
            return null;
        }
        float size = s.Placement.Side;
        int seed = WorldSeed;
        if (previous != null && previous.Seed == seed && previous.Size == size && string.Equals(previous.SourceText, text, StringComparison.Ordinal))
        {
            LastSummary = Summary(previous);
            return previous;
        }
        LastNotes.Clear();
        var notes = new List<string>();
        if (!BcNoiseStackSettings.TryParse(text, out BcNoiseStackSettings settings, out string? error, notes))
        {
            string kept = previous != null ? " Keeping the previous noise stack." : " The world is shaped without it.";
            BetterWorldsDirector.Log?.LogError($"[BetterLands] {error}.{kept}");
            LastSummary = $"{FileName} INVALID ({error})";
            return previous;
        }
        foreach (string n in notes) BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {FileName}: {n}.");
        LastNotes.AddRange(notes);
        if (settings.NoiseLayers.Count == 0)
        {
            LastSummary = $"{FileName} has no layers (not used)";
            return null;
        }
        BcNoiseStack stack;
        try
        {
            stack = new BcNoiseStack(size, seed, settings, text);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError($"[BetterLands] {FileName} could not be set up ({ex.Message}).{(previous != null ? " Keeping the previous noise stack." : " The world is shaped without it.")}");
            return previous;
        }
        LastSummary = Summary(stack);
        BetterWorldsDirector.Log?.LogInfo($"[BetterLands] {LastSummary}.");
        return stack;
    }

    private static string Summary(BcNoiseStack stack)
        => $"noise stack ({FileName}): {stack.Settings.Describe()}; seed {stack.Seed}, over {stack.Size.ToString("0", CultureInfo.InvariantCulture)} m";

    /// <summary>The menu, a world's unload: nothing of the last world stays.</summary>
    public static void Reset()
    {
        WorldSeed = 0;
        LastSummary = "";
        LastNotes.Clear();
    }

    // ---- bw_noise ---------------------------------------------------------------------------------------------------------------------------------------

    public static void RegisterConsole()
    {
        try
        {
            MapsConsole.Register(Command,
                "Better Continents' noise stack (noisestack.json): bw_noise info [full] | reload (design mode) | help",
                (args, say) => Run(args, say));
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[BetterLands] {Command} could not be registered: {ex.Message}");
        }
    }

    /// <summary>The words after the command and a printer. Pure but for the world's state it reports and the reload it asks for.</summary>
    internal static void Run(string[] args, Action<string> say)
    {
        string verb = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "info";
        switch (verb)
        {
            case "info":
            case "":
                Info(say, args.Length > 1 && args[1].Trim().Equals("full", StringComparison.OrdinalIgnoreCase));
                return;
            case "reload":
                Reload(say);
                return;
            default:
                Help(say);
                return;
        }
    }

    private static void Help(Action<string> say)
    {
        say($"{Command} info          the noise stack this world uses: its layers, the seed, the file");
        say($"{Command} info full     every field of every layer");
        say($"{Command} reload        read {FileName} again and regenerate (design mode only; edit the file or use the Studio's layer editor)");
        say($"{FileName} (Better Continents' noise layers) shapes worlds made by BetterWorlds 0.11.2 or later; with no heightmap.png it is the whole world, as Better Continents' presets.");
    }

    private static void Info(Action<string> say, bool full)
    {
        if (!WorldConfigStore.InWorld) { say($"{Command}: no world is loaded here."); return; }
        BcHeights? bc = BcHeights.Current;
        BcNoiseStack? stack = bc?.Noise;
        bool fileThere = WorldConfigStore.Exists(FileName);
        if (stack == null)
        {
            say(LastSummary.Length > 0 ? $"{Command}: {LastSummary}." :
                fileThere ? $"{Command}: {FileName} is in this world's folder but no noise stack is in use." :
                $"{Command}: this world has no {FileName} (no Better Continents noise layers).");
            return;
        }
        say($"{Command}: {Summary(stack)}.");
        say($"  file: {FileName} in this world's folder ({(WorldConfigStore.IsRemoteClient ? "the server's copy" : "frozen with the world; edit it in design mode")}); world seed {stack.Seed} (BC10's seeding: layer i uses seed x 31 x (i + 3)).");
        say("  " + (bc!.Heights == null ? "no heightmap.png: the noise is the whole world's base height, under the game's own biome heights (as a Better Continents preset)" :
                    bc.GameTerrain ? "laid over heightmap.png's base height, under the game's own biome heights (Heightmap Override All off)" :
                                     "laid over heightmap.png's base height; the heights are the base height x 200 (Heightmap Override All on)"));
        for (int i = 0; i < stack.LayerCount; i++)
        {
            BcNoiseLayer l = stack.Layer(i);
            say($"  layer {i + 1}: seed {l.Seed}, noise range {F(l.Noise.Min)} to {F(l.Noise.Max)}" + (l.Mask != null ? $", mask range {F(l.Mask.Min)} to {F(l.Mask.Max)}" : ""));
        }
        if (full) foreach (string line in stack.Settings.Dump()) say("  " + line);
        foreach (string n in LastNotes) say("  note: " + n);
    }

    private static void Reload(Action<string> say)
    {
        if (!WorldConfigStore.InWorld) { say($"{Command}: no world is loaded here."); return; }
        if (WorldConfigStore.IsRemoteClient) { say($"{Command}: the server owns this world's {FileName}; ask on the server (an admin's console command runs there)."); return; }
        if (LandsDesign.ReloadFrozen)
        {
            say($"{Command}: this world's terrain is frozen. Turn on design mode (F7 > Utilities) to apply a changed {FileName}.");
            return;
        }
        BetterLandsModule? module = BetterLandsModule.Instance;
        if (module == null) { say($"{Command}: BetterLands is not running."); return; }
        bool ok = module.ReloadFromDisk($"{Command} reload");
        say(ok ? $"{Command}: reloaded. {(LastSummary.Length > 0 ? LastSummary : "No noise stack is in use.")}" : $"{Command}: nothing was reloaded (see the log).");
    }

    private static string F(float f) => f.ToString("0.####", CultureInfo.InvariantCulture);
}
