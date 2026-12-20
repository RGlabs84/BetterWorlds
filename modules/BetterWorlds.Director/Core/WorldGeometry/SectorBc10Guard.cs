// Better Continents 10 patches the same game methods for its own wide sectors (its WorldSectors: the same maps, the same transpilers). Both at once cannot work: BC10's transpilers
// are written for the game's original IL and refuse the IL BetterWorlds has already rewritten, and when they refuse, BC10's own protection stops a world whose save has wide
// chunks ("saved with wide sectors, which could not be turned on, so it is not loaded"). BC10 would refuse a world BetterWorlds has just loaded correctly.
//
// So while BetterWorlds looks after a session's sectors (every world but a Better Continents world that BC10 runs), BC10's two observers of the game's load (WorldSectors.MappingLoadPatch
// on ChunkSaveMapping.Load and WorldSectors.LoadChunksPatch on ZDOMan.LoadChunks) are taken off, and they are put back as soon as the session is a Better Continents world's. Nothing else of
// BC10 is touched: the Wide Sectors it switches on by a world's own settings is a Better Continents world, which BetterWorlds leaves to it. When BC10 is not installed, or has changed those
// names, this does nothing.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

internal static class SectorBc10Guard
{
    private const string AssemblyName = "BetterContinents";
    private static readonly string[] Observers = { "BetterContinents.WorldSectors+MappingLoadPatch", "BetterContinents.WorldSectors+LoadChunksPatch" };

    private static readonly List<(MethodBase Target, MethodInfo Patch)> removed = new();
    private static bool announced;

    /// <summary>For the offline tests: where Better Continents 10's assembly is (the default looks in the loaded assemblies).</summary>
    internal static Func<Assembly?> Find = () => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == AssemblyName);

    /// <summary>BC10's observers are off.</summary>
    internal static bool Off => removed.Count > 0;

    private static IEnumerable<MethodBase?> Targets()
    {
        yield return typeof(ChunkSaveMapping).GetMethod(nameof(ChunkSaveMapping.Load));
        yield return typeof(ZDOMan).GetMethod(nameof(ZDOMan.LoadChunks));
    }

    /// <summary>BetterWorlds looks after the session's sectors (<paramref name="betterWorldsOwns"/>) or Better Continents 10 does. Idempotent; never throws.</summary>
    internal static void Sync(Harmony harmony, bool betterWorldsOwns)
    {
        try
        {
            if (betterWorldsOwns)
                TakeOff(harmony);
            else
                PutBack(harmony);
        }
        catch (Exception e)
        {
            WorldSize.Log.Warn($"Sectors: could not look after Better Continents 10's observers of the game's load ({e.Message}).");
        }
    }

    private static void TakeOff(Harmony harmony)
    {
        if (Off || Find() == null)
            return;
        foreach (var target in Targets())
        {
            if (target == null || Harmony.GetPatchInfo(target) is not { } info)
                continue;
            foreach (var patch in info.Postfixes.Where(p => p.PatchMethod.DeclaringType?.FullName is { } name && Observers.Contains(name)).ToList())
            {
                harmony.Unpatch(target, patch.PatchMethod);
                removed.Add((target, patch.PatchMethod));
            }
        }
        if (removed.Count > 0 && !announced)
        {
            announced = true;
            WorldSize.Log.Info($"Sectors: Better Continents 10 is installed; its {removed.Count} observers of the game's load are taken off while BetterWorlds looks after this world's sectors (they come back for a Better Continents world).");
        }
    }

    private static void PutBack(Harmony harmony)
    {
        if (!Off)
            return;
        var again = removed.ToList();
        removed.Clear();
        foreach (var (target, patch) in again)
            harmony.CreateProcessor(target).AddPostfix(new HarmonyMethod(patch)).Patch();   // (the processor: Harmony.Patch's optional parameters differ between HarmonyX and Lib.Harmony)
    }
}
