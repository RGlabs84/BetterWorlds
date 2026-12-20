// New for BetterWorlds (the seam between the plugin's core and its server and client halves; see design 5.2).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BetterWorlds.Bakes;

// A half of the plugin that has a life of its own: the server half (Server/), the client half (Client/, Proxies/). The module finds every class that
// implements this in its own assembly, makes one of each (a public or internal parameterless constructor) and drives them in the order of Name.
// A part never has to be called by hand, so the core and the halves can be written (and compiled) apart.
//
// All calls are on the main thread and exception-isolated: a part that throws is logged, the others still run.
internal interface IBakedPart
{
  /// <summary>Short name for the log ("server", "client", "proxies"); also the order parts are driven in.</summary>
  string Name { get; }

  /// <summary>
  /// Before anything is patched: report every game member the part needs that this game build lacks (private ones above all, design K12), one
  /// call of <paramref name="missing"/> per member, by name. Any report switches the whole plugin to inert: no patch is applied, no world is
  /// touched, one log line names the first member. Cheap; reflection only.
  /// </summary>
  void SelfCheck(Action<string> missing);

  /// <summary>The plugin's OnDirectorAwake, after the settings are bound and the self-checks passed: apply the part's Harmony patches (<c>harmony.PatchAll(typeof(X))</c> per class).</summary>
  void Install(Harmony harmony);

  /// <summary>
  /// A world's configuration is loaded and BakedStorage.BeginWorld has published the layer (BakedLayerStore.Current is the layer or null). Fired
  /// for the menu world too (<c>world.m_menu</c>); a part ignores that one.
  /// </summary>
  void WorldBegun(World world);

  /// <summary>ZoneSystem.Start has run: the world is up.</summary>
  void WorldLoaded();

  /// <summary>The world is being left (or replaced): the layer has been cleared (BakedLayerStore.Current is null, Changed was raised); drop every per-world thing.</summary>
  void WorldEnded();

  /// <summary>The plugin's Unity Update, once a frame on the main thread, while a world is up.</summary>
  void Frame();
}

// Finds and drives the parts. Internal; the module owns the one instance.
internal static class BakedParts
{
  private static readonly List<IBakedPart> Found = new();
  private static bool discovered;

  internal static IReadOnlyList<IBakedPart> All
  {
    get
    {
      Discover();
      return Found;
    }
  }

  private static void Discover()
  {
    if (discovered)
      return;
    discovered = true;
    foreach (var type in typeof(BakedParts).Assembly.GetTypes())
    {
      if (type.IsAbstract || type.IsInterface || !typeof(IBakedPart).IsAssignableFrom(type))
        continue;
      try
      {
        Found.Add((IBakedPart)Activator.CreateInstance(type, true));
      }
      catch (Exception e)
      {
        BakedLog.Error($"Baked placements: the part {type.Name} could not be made ({e.GetBaseException().Message}); it will not run.");
      }
    }
    Found.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
  }

  internal static void Each(string what, Action<IBakedPart> call)
  {
    foreach (var part in All)
    {
      try
      {
        call(part);
      }
      catch (Exception e)
      {
        BakedLog.Error($"Baked placements: the {part.Name} part threw in {what}: {e}");
      }
    }
  }

  // Runs every part's self-check; the first member any of them reports is the reason the plugin goes inert. Null when all is well.
  internal static string? SelfCheck()
  {
    string? first = null;
    int count = 0;
    foreach (var part in All)
    {
      try
      {
        part.SelfCheck(name =>
        {
          count++;
          first ??= part.Name + ": " + name;
        });
      }
      catch (Exception e)
      {
        count++;
        first ??= part.Name + ": the self-check threw (" + e.GetBaseException().Message + ")";
      }
    }
    return count == 0 ? null : first + (count > 1 ? $" (and {count - 1} more)" : "");
  }
}
