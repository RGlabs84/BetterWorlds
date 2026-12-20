// New for BetterWorlds (DUNGEONS-DESIGN.md 2 and 10): the registered dresser and chest-filler implementations, and the keep rules.
// P1: registration and matching only. // P4: the engine calls them (spawner prefix/postfix, chest planner); the built-in "plain" ones answer when nothing matches.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;

namespace BetterWorlds.Dungeons;

internal static class DungeonSeams
{
    private static readonly object Gate = new object();
    private static readonly List<IDungeonDresser> Dressers = new List<IDungeonDresser>();
    private static readonly List<IChestFiller> Fillers = new List<IChestFiller>();
    private static readonly List<Func<ZDOID, int, bool>> KeepRules = new List<Func<ZDOID, int, bool>>();

    /// <summary>Registers (or, for an id already registered, replaces) a dresser.</summary>
    internal static void Register(IDungeonDresser? dresser)
    {
        if (dresser == null) return;
        lock (Gate)
        {
            int at = Dressers.FindIndex(d => string.Equals(d.Id, dresser.Id, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) Dressers[at] = dresser; else Dressers.Add(dresser);
        }
    }

    internal static void Register(IChestFiller? filler)
    {
        if (filler == null) return;
        lock (Gate)
        {
            int at = Fillers.FindIndex(d => string.Equals(d.Id, filler.Id, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) Fillers[at] = filler; else Fillers.Add(filler);
        }
    }

    internal static void AddKeepRule(Func<ZDOID, int, bool>? keep)
    {
        if (keep == null) return;
        lock (Gate) KeepRules.Add(keep);
    }

    /// <summary>The dresser a row means, or null for the built-in plain one. // P4</summary>
    internal static IDungeonDresser? DresserFor(DungeonDef? row)
    {
        lock (Gate)
        {
            int i = DungeonRules.PickSeam(Dressers.ConvertAll(d => d.Id), row?.Dresser);
            return i < 0 ? null : Dressers[i];
        }
    }

    /// <summary>The chest filler a row means, or null for the built-in plain one. // P4</summary>
    internal static IChestFiller? FillerFor(DungeonDef? row)
    {
        lock (Gate)
        {
            int i = DungeonRules.PickSeam(Fillers.ConvertAll(d => d.Id), row?.ChestFiller);
            return i < 0 ? null : Fillers[i];
        }
    }

    /// <summary>True when any registered keep rule keeps this object (a rule that throws keeps it: when in doubt, a reset leaves a thing alone). // P3</summary>
    internal static bool KeepsAny(ZDOID id, int prefabHash)
    {
        Func<ZDOID, int, bool>[] rules;
        lock (Gate) rules = KeepRules.ToArray();
        foreach (Func<ZDOID, int, bool> rule in rules)
        {
            try
            {
                if (rule(id, prefabHash)) return true;
            }
            catch (Exception e)
            {
                DungeonLog.WarnOnce("keeprule", "a keep rule threw (" + e.GetType().Name + ": " + e.Message + "); its object is kept");
                return true;
            }
        }
        return false;
    }
}
