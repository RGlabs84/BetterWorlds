// New for BetterWorlds (DUNGEONS-DESIGN.md 4.2, 10): the BepInEx entries of the module (com.wubarrk.betterworlds.dungeons.cfg). The reset settings are NOT here: they are the
// world file's "settings" block (DungeonSettings).

using BepInEx.Configuration;
using BetterWorlds.Dungeons.Rules;

namespace BetterWorlds.Dungeons;

internal static class DungeonCfg
{
    internal const string Section = "Dungeons";

    internal static ConfigEntry<bool>? Enabled, LogEvents;
    internal static ConfigEntry<float>? TickSeconds, EmptyGraceSeconds;

    internal static void Bind(ConfigFile cfg)
    {
        Enabled = cfg.Bind(Section, "Enable Dungeons", true,
            "Server: BetterDungeons manages the world's dungeon interiors: the registry, the table's dungeons, the reset clock. Off: nothing is registered, placed, dressed or reset; what a world already has stays as it is.");
        TickSeconds = cfg.Bind(Section, "Tick Seconds", DungeonRules.DefaultTickSeconds,
            new ConfigDescription("Server: how often the reset clock looks at the dungeons, in real seconds. At most Max Resets Per Tick (world file) dungeons are reset per look.",
                                  new AcceptableValueRange<float>(DungeonRules.MinTickSeconds, 600f)));
        EmptyGraceSeconds = cfg.Bind(Section, "Empty Grace Seconds", DungeonRules.DefaultEmptyGraceSeconds,
            new ConfigDescription("Server: a dungeon is reset by the clock only when nobody has been seen inside for this many real seconds (covers a player mid-teleport or stepping out and back in).",
                                  new AcceptableValueRange<float>(0f, 600f)));
        LogEvents = cfg.Bind(Section, "Log Events", false,
            "Log each reset tick's look at the dungeons (server) and every spawner/chest the engine dresses. Installs, resets and refusals are always logged.");
    }

    internal static bool IsEnabled => Enabled?.Value ?? true;
    internal static float Tick => TickSeconds?.Value ?? DungeonRules.DefaultTickSeconds;
    internal static float Grace => EmptyGraceSeconds?.Value ?? DungeonRules.DefaultEmptyGraceSeconds;
    internal static bool Verbose => LogEvents?.Value ?? false;
}
