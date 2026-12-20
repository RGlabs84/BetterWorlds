using System.Collections.Generic;
using BepInEx.Configuration;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// The hold-to-use keys of the three Lands brushes, as BepInEx config entries (section [Studio] of this plugin's config, com.wubarrk.betterworlds.lands.cfg).
/// The defaults are letters that Valheim 1.0.17 does not use at all, not even with cheats (see <see cref="VanillaKeys"/>): U local sculpt, H world terrain
/// brush, O biome brush. (The old local-sculpt key G is the game's radial menu, B is a cheat key, J is the join-code popup.) A key can be set to None to
/// switch the hold-key off (the "once" buttons in the studio still work). A key that does clash with the game is warned about in the log and in the
/// studio, and registered with <see cref="StudioHotkeys"/> so the Director's ZInput hooks hide it from the game's own actions while the brush holds it.
/// </summary>
internal static class LandsKeys
{
    public const string Section = "Studio";

    private static ConfigEntry<KeyCode>? sculpt, world, biome;

    /// <summary>The ids the three brushes register with <see cref="StudioHotkeys"/> (also the "self" of the clash check).</summary>
    public const string SculptId = "BetterLands.LocalSculpt", WorldTerrainId = "BetterLands.WorldTerrain", BiomeId = "BetterLands.Biome";

    // a clash warning is logged once per (setting, key, reason), however many config changes re-run the check
    private static readonly HashSet<string> Warned = new();

    public static KeyCode LocalSculpt => sculpt != null ? sculpt.Value : KeyCode.U;
    public static KeyCode WorldTerrain => world != null ? world.Value : KeyCode.H;
    public static KeyCode Biome => biome != null ? biome.Value : KeyCode.O;

    public static void Bind(ConfigFile config)
    {
        string note = " Defaults avoid every key Valheim uses; free letters are H, I, O, P, U, Y. None switches the hold-key off. Changes apply at once.";
        sculpt = config.Bind(Section, "LocalSculptKey", KeyCode.U,
            "Hold this key while aiming at the ground to sculpt with the LOCAL touch-up brush (stored in the zone like hoe work)." + note);
        world = config.Bind(Section, "WorldTerrainBrushKey", KeyCode.H,
            "Hold this key while aiming to reshape the WORLD with the terrain brush (design mode: raise / lower / flatten / smooth the generated terrain)." + note);
        biome = config.Bind(Section, "BiomeBrushKey", KeyCode.O,
            "Hold this key while aiming to paint a biome with the biome brush (design mode)." + note);

        sculpt.SettingChanged += (_, _) => Validate();
        world.SettingChanged += (_, _) => Validate();
        biome.SettingChanged += (_, _) => Validate();

        // The game must not also act on the key while a brush that is switched on holds it.
        StudioHotkeys.Register(SculptId, () => LocalSculpt, () => SculptBrush.Active);
        StudioHotkeys.Register(WorldTerrainId, () => WorldTerrain, () => WorldBrush.Active);
        StudioHotkeys.Register(BiomeId, () => Biome, () => BiomeBrush.Active);
        Validate();
    }

    public static void Unbind()
    {
        StudioHotkeys.Unregister(SculptId);
        StudioHotkeys.Unregister(WorldTerrainId);
        StudioHotkeys.Unregister(BiomeId);
    }

    /// <summary>
    /// Why this key is a poor choice for the tool <paramref name="selfId"/> (what Valheim or BetterWorlds already does with it), or "" if it is free. Besides the
    /// game's own bindings (<see cref="VanillaKeys"/>), the clash check reads the <see cref="StudioHotkeys"/> registry, so EVERY tool of every module that
    /// registers its key (the studio's own keys, the three Lands brushes, any future tool) is compared, not a hand-kept list.
    /// </summary>
    public static string Problem(KeyCode key, string? selfId = null)
    {
        if (key == KeyCode.None) return "";
        var parts = new List<string>();
        string vanilla = VanillaKeys.Describe(key, includeMinor: false);
        if (vanilla.Length > 0) parts.Add("Valheim uses " + StudioHotkeys.Label(key) + " for: " + vanilla);
        else
        {
            string minor = VanillaKeys.Describe(key, includeMinor: true);
            if (minor.Length > 0) parts.Add("Valheim also reads " + StudioHotkeys.Label(key) + " for: " + minor + " (cheats, menus or a modifier only)");
        }
        foreach (string id in StudioHotkeys.ToolsUsing(key, selfId)) parts.Add(DescribeTool(id));
        // the aim key is read directly by the studio, it is not a registered tool
        if (key == WorldBuilderStudio.AimKey) parts.Add("it is the studio's aim key ([Studio] AimKey)");
        return string.Join("; ", parts);
    }

    private static string DescribeTool(string id) => id switch
    {
        "studio.toggle" => "it opens / closes the studio ([Studio] ToggleKey)",
        "studio.tab.prev" => "it is the studio's previous-tab key ([Studio] TabPrevKey)",
        "studio.tab.next" => "it is the studio's next-tab key ([Studio] TabNextKey)",
        SculptId => "BetterLands' local sculpt brush uses it too ([Studio] LocalSculptKey)",
        WorldTerrainId => "BetterLands' world terrain brush uses it too ([Studio] WorldTerrainBrushKey)",
        BiomeId => "BetterLands' biome brush uses it too ([Studio] BiomeBrushKey)",
        _ => "the tool '" + id + "' uses it too"
    };

    private static void Validate()
    {
        Report("LocalSculptKey", LocalSculpt, SculptId);
        Report("WorldTerrainBrushKey", WorldTerrain, WorldTerrainId);
        Report("BiomeBrushKey", Biome, BiomeId);
    }

    private static void Report(string setting, KeyCode key, string selfId)
    {
        string problem = Problem(key, selfId);
        if (problem.Length == 0) return;
        if (!Warned.Add(setting + "|" + key + "|" + problem)) return;
        BetterWorldsDirector.Log?.LogWarning($"[BetterLands] [{Section}] {setting} = {key}: {problem}. " +
            (StudioHotkeys.HookInstalled ? "The game's action is hidden while the brush holds the key." : "The game's own action may fire too; pick another key (free letters: H I O P U Y)."));
    }

    /// <summary>A line for the studio under a brush's switch: the key to hold, and a warning if it clashes.</summary>
    public static string Hint(KeyCode key, string? selfId = null)
    {
        if (key == KeyCode.None) return "The hold-key is switched off in the config ([Studio]); use the button below.";
        string problem = Problem(key, selfId);
        string text = $"Hold [{StudioHotkeys.Label(key)}] while aiming (hold {StudioHotkeys.Label(WorldBuilderStudio.AimKey)} to aim).";
        if (problem.Length == 0) return text;
        return text + " <color=#ffaa33>Clash: " + problem + ". " +
               (StudioHotkeys.HookInstalled ? "The game's action is hidden while you hold it." : "Change it in the config ([Studio]).") + "</color>";
    }
}
