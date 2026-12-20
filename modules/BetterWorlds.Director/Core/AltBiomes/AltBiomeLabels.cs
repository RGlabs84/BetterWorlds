// New for BetterWorlds (2026-10-19, final-test finding P8: the game's alt biomes set no name, so the HUD said "Meadows" on a Dandelion Meadows swatch).
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace BetterWorlds.Director.Core.AltBiomes;

/// <summary>
/// The name of a biome sector that has alt biomes. The game's own alt biomes ("Dandelion Meadows" and the others) set none of <c>m_nameOverride</c>, <c>m_namePrefix</c>, <c>m_nameSuffix</c>, so
/// <c>BiomeSector.GetName()</c> answers with the plain biome name and neither the corner label nor the map's label tells a swatch from the meadow round it. With the BetterWorlds alt-biome engine
/// running, a sector whose alt biomes name nothing is called after its first alt biome (<c>m_name</c>); an alt biome that does name itself is left alone, and so is the debug name.
/// <para>
/// Where the name shows: <c>Minimap.UpdateBiome</c> calls <c>GetName()</c> for the small corner label (<c>m_biomeNameSmall</c>) when the player's sector changes and for the large map's label
/// (<c>m_biomeNameLarge</c>) under the cursor; those are the only readers on a normal walk. <c>Minimap.OnLanguageChange</c> sets the small label from the biome enum, which would put the plain name back
/// until the next sector change, so it is patched too. The game's discovery list (<c>Player.AddKnownBiome</c>) is keyed by <c>GetName()</c>: the first visit to a named alt biome shows the game's
/// "new biome" banner once, as a named alt biome is meant to.
/// </para>
/// </summary>
internal static class AltBiomeLabels
{
    private static ConfigEntry<bool>? entry;

    /// <summary>Harness switches: null = read the config / the engine.</summary>
    internal static bool? ShowOverride, ActiveOverride;

    internal static bool Show => ShowOverride ?? entry?.Value ?? true;

    internal static bool EngineActive
    {
        get
        {
            if (ActiveOverride != null) return ActiveOverride.Value;
            try { return AltBiomeEngine.Active; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>The Director's config file, once at start: <c>[AltBiomes] ShowAltBiomeNames</c> (default true).</summary>
    internal static void Bind(ConfigFile config)
    {
        entry = config.Bind("AltBiomes", "ShowAltBiomeNames", true,
            "Show the alt biome's own name (for example \"Dandelion Meadows\") in the corner label and on the map instead of the plain biome name, when the BetterWorlds alt-biome engine is running and " +
            "the game's alt biome sets no name of its own. false = the plain biome name as in vanilla. This only changes what this client shows; it needs no restart.");
    }

    /// <summary>
    /// The rule. The raw (not yet localised) name to show for a sector with these alt biomes, or null to leave the game's answer: debug names are the game's; with the engine off or the switch off the
    /// game's answer stands; an alt biome that sets an override, a prefix or a suffix names the sector itself (the game's code handles it); no alt biome, or a first one without a name, has nothing to show.
    /// </summary>
    internal static string? NameFor(IList<AltBiome>? alts, bool debug, bool engineActive, bool show)
    {
        if (debug || !engineActive || !show || alts == null || alts.Count == 0) return null;
        for (int i = 0; i < alts.Count; i++)
        {
            AltBiome a = alts[i];
            if (a == null) continue;
            if (!string.IsNullOrEmpty(a.m_nameOverride) || !string.IsNullOrEmpty(a.m_namePrefix) || !string.IsNullOrEmpty(a.m_nameSuffix)) return null;
        }
        AltBiome? first = alts[0];
        return first == null || string.IsNullOrEmpty(first.m_name) ? null : first.m_name;
    }

    /// <summary>The name the HUD shows for this sector now, or null when the game's own is right.</summary>
    internal static string? ShownName(BiomeSector? sector, bool debug)
    {
        if (sector == null) return null;
        string? raw = NameFor(sector.AltBiomes, debug, EngineActive, Show);
        if (raw == null) return null;
        try { return Localization.instance != null ? Localization.instance.Localize(raw) : raw; }
        catch (Exception) { return raw; }
    }
}

/// <summary>BiomeSector.GetName(bool debug), postfix: see <see cref="AltBiomeLabels"/>. Cheap: a sector without alt biomes (almost all of them) returns after one list-count read.</summary>
[HarmonyPatch(typeof(BiomeSector), nameof(BiomeSector.GetName))]
internal static class BiomeSectorNamePatch
{
    private static void Postfix(BiomeSector __instance, bool debug, ref string __result)
    {
        if (debug || __instance.AltBiomes.Count == 0) return;
        try
        {
            string? shown = AltBiomeLabels.ShownName(__instance, debug);
            if (shown != null) __result = shown;
        }
        catch (Exception) { /* the game's name stands */ }
    }
}

/// <summary>
/// Minimap.OnLanguageChange(), postfix: the game sets the small corner label from the biome ENUM here ("$biome_meadows"), which is the plain name; put the sector's alt name back. Only for a sector that has
/// one to show, so every other label is the game's.
/// </summary>
[HarmonyPatch(typeof(Minimap), "OnLanguageChange")]
internal static class MinimapLanguageLabelPatch
{
    private static readonly AccessTools.FieldRef<Minimap, BiomeSector>? CurrentSector = Find();

    private static AccessTools.FieldRef<Minimap, BiomeSector>? Find()
    {
        try { return AccessTools.FieldRefAccess<Minimap, BiomeSector>("m_biome"); }
        catch (Exception) { return null; }
    }

    private static void Postfix(Minimap __instance)
    {
        try
        {
            if (CurrentSector == null || __instance.m_biomeNameSmall == null) return;
            BiomeSector sector = CurrentSector(__instance);
            string? shown = AltBiomeLabels.ShownName(sector, debug: false);
            if (shown != null) __instance.m_biomeNameSmall.text = shown;
        }
        catch (Exception) { /* the game's label stands */ }
    }
}
