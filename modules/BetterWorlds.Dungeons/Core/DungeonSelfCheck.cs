// New for BetterWorlds (CONTRACT A5.6, DUNGEONS-DESIGN.md 8): the members this module needs from the Director and from Locations, looked up by name when the plugin starts. A
// build that lacks one switches the module inert with one clear log line instead of throwing at the first world. No module assumes another's version.

using System;
using System.Reflection;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Locations.Core;

namespace BetterWorlds.Dungeons;

/// <summary>The module's inert switch: set by <see cref="DungeonSelfCheck"/>, read by the API and the hooks.</summary>
internal static class DungeonInert
{
    internal static string? Reason;
    internal static bool IsInert => Reason != null;
    internal static void Set(string reason) => Reason = reason;
}

internal static class DungeonSelfCheck
{
    // The Director and Locations of this BetterWorlds release (the members below are looked for by name, never compared by version number). ProtectionOf is called by the install (P2); AddZoneProtectionRule, IsBusy, ZonesReset and MapsConsole.Register by the
    // reset engine and the commands (P3), listed now so a Director that lacks one is named at start.
    private static readonly (Type Type, string Member)[] Needed =
    {
        (typeof(WorldConfigStore), "RegisterSyncedFile"),
        (typeof(WorldConfigStore), "ReadText"),
        (typeof(WorldConfigStore), "WriteText"),
        (typeof(WorldConfigStore), "GlobalDir"),
        (typeof(WorldConfigStore), "RequireModuleForJoin"),
        (typeof(WorldConfigStore), "ReleaseModuleForJoin"),
        (typeof(LocationApi), "IsDefaultPlacementKept"),
        (typeof(LocationApi), "GroupMembers"),
        (typeof(LocationApi), "FindInstances"),
        (typeof(ZoneRegenerator), "ProtectionOf"),
        (typeof(ZoneRegenerator), "AddZoneProtectionRule"),
        (typeof(ZoneRegenerator), "IsBusy"),
        (typeof(ZoneRegenerator), "ZonesReset"),
        (typeof(MapsConsole), "Register"),
    };

    /// <summary>Null when everything is there; else the first missing member, as a sentence.</summary>
    internal static string? Run()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        foreach ((Type type, string member) in Needed)
        {
            try
            {
                if (type.GetMember(member, all).Length == 0)
                    return type.FullName + "." + member + " is missing (an older " + type.Assembly.GetName().Name + " than BetterDungeons needs)";
            }
            catch (Exception e)
            {
                return type.FullName + "." + member + " could not be checked (" + e.GetType().Name + ")";
            }
        }
        return null;
    }
}
