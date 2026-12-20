// New for BetterWorlds (DUNGEONS-DESIGN.md 2): everything that changes the world is server only (dedicated server, listen host, single player).

namespace BetterWorlds.Dungeons;

internal static class DungeonServer
{
    /// <summary>True on the machine that has the world's ZDOs: <c>ZNet.instance.IsServer()</c>. The reason is set when it is not.</summary>
    internal static bool IsServer(out string why)
    {
        why = "";
        if (DungeonInert.IsInert) { why = "BetterDungeons is inactive: " + DungeonInert.Reason; return false; }
        if (!DungeonCfg.IsEnabled) { why = "BetterDungeons is switched off in its config"; return false; }
        ZNet? z = ZNet.instance;
        if (z == null) { why = "no world is running"; return false; }
        if (!z.IsServer()) { why = "not the server"; return false; }
        return true;
    }
}
