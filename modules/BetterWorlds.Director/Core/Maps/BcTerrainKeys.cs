// Derived from Better Continents 10 (LGPL-2.1): the terrain settings of SettingsSchema.cs and BetterContinentsSettings.cs (names, ranges, defaults).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// Better Continents 10's terrain keys of a world's <c>heightmap.cfg</c> (CONTRACT-BC format 5), as the world applies them. A world applies them only when its <c>maps_worldgen.json</c> says
/// <c>BcTerrainKeys</c> (format 6: a world created by BetterWorlds 0.11.2 or later, or a raw Better Continents project imported into one); any other world gets <see cref="Off"/>, every key at what a missing key
/// means, so it is exactly the world it was in 0.11.1.
/// <para>
/// A missing key means what it always meant in BetterWorlds (the heightmap overrides everything): Blend 1, Add 0, Mask 0, Override All on, Alpha off, Mountain and Mistlands Noise 0, mountains allowed at the
/// centre, the map edge as BetterWorlds makes it. The keys BetterWorlds never had a meaning for take BC10's defaults: Rivers on, both gaps off, Roughmap Blend 1. A value is clamped to BC10's range (BepInEx's
/// <c>AcceptableValueRange</c> did that to a BC10 config), with a note.
/// </para>
/// Immutable; published by the maps core when a world's config loads (<see cref="Current"/>), read by BetterLands (the heights) and the world's edge.
/// </summary>
public sealed class BcTerrainKeys
{
    /// <summary>A world that does not apply the keys, and the menu.</summary>
    public static readonly BcTerrainKeys Off = new(false);

    /// <summary>The world's <c>BcTerrainKeys</c> rule: the keys below apply.</summary>
    public readonly bool Applies;
    /// <summary><c>Heightmap Blend</c> 0..1: <c>Lerp(0, h * Amount, Blend)</c>.</summary>
    public readonly float Blend = 1f;
    /// <summary><c>Heightmap Add</c> -1..1: <c>+ h * Add</c>.</summary>
    public readonly float Add;
    /// <summary><c>Heightmap Mask</c> 0..1: <c>Lerp(b, b * h, Mask)</c>.</summary>
    public readonly float Mask;
    /// <summary><c>Heightmap Override All</c>: off makes the game's own biome heights over the heightmap's base height (not Better Continents' older "game-terrain mode", which has no heightmap at all).</summary>
    public readonly bool OverrideAll = true;
    /// <summary><c>Heightmap Alpha</c>: the heightmap's alpha blends its base height with the game's own.</summary>
    public readonly bool Alpha;
    /// <summary><c>Roughmap Blend</c> 0..1 (with roughmap.png, Override All off).</summary>
    public readonly float RoughmapBlend = 1f;
    /// <summary><c>Mountain Noise</c> 0..5 (Override All on).</summary>
    public readonly float MountainNoise;
    /// <summary><c>Mistlands Noise</c> 0..5 (Override All on).</summary>
    public readonly float MistlandsNoise;
    /// <summary><c>Mountains Allowed At Center</c>: false lowers the base height above 0.28 within the game's mountain-free distance of the centre.</summary>
    public readonly bool MountainsAllowedAtCenter = true;
    /// <summary><c>Map Edge Drop-off</c>: false is Better Continents' "no edge": no drop-off in the heights, and no ship push, edge kill or edge water.</summary>
    public readonly bool MapEdgeDropoff = true;
    /// <summary>
    /// <c>Map Edge Drop-off = true</c> written in the cfg (main, 2026-10-20): Better Continents 10's V3 drop-off of the heights past World Size (towards -0.2 at the edge, -2 over the last 10 m), with
    /// Heightmap Override All on too, as BC10's base height has it. A missing key keeps BetterWorlds' edge as it always was (the heightmap's heights up to the edge). With Override All off the drop-off is in
    /// the base height whenever the key is not false, as in Better Continents.
    /// </summary>
    public readonly bool RimDropOff;
    /// <summary><c>Rivers</c> (Override All off): false keeps the game's rivers out of the biome heights.</summary>
    public readonly bool Rivers = true;
    /// <summary><c>Ashlands Gap</c> (Override All off): the game's flattening around the Ashlands ring.</summary>
    public readonly bool AshlandsGap;
    /// <summary><c>Deep North Gap</c> (Override All off): the game's flattening around the Deep North ring.</summary>
    public readonly bool DeepNorthGap;

    private BcTerrainKeys(bool applies) { Applies = applies; }

    private BcTerrainKeys(float blend, float add, float mask, bool overrideAll, bool alpha, float roughmapBlend, float mountainNoise, float mistlandsNoise, bool mountainsAllowedAtCenter,
                          bool mapEdgeDropoff, bool rivers, bool ashlandsGap, bool deepNorthGap, bool rimDropOff = false)
    {
        Applies = true;
        Blend = blend;
        Add = add;
        Mask = mask;
        OverrideAll = overrideAll;
        Alpha = alpha;
        RoughmapBlend = roughmapBlend;
        MountainNoise = mountainNoise;
        MistlandsNoise = mistlandsNoise;
        MountainsAllowedAtCenter = mountainsAllowedAtCenter;
        MapEdgeDropoff = mapEdgeDropoff;
        RimDropOff = mapEdgeDropoff && rimDropOff;
        Rivers = rivers;
        AshlandsGap = ashlandsGap;
        DeepNorthGap = deepNorthGap;
    }

    /// <summary>For the offline tests: the keys a world that applies them reads from these values.</summary>
    public static BcTerrainKeys Make(float blend = 1f, float add = 0f, float mask = 0f, bool overrideAll = true, bool alpha = false, float roughmapBlend = 1f, float mountainNoise = 0f, float mistlandsNoise = 0f,
                                     bool mountainsAllowedAtCenter = true, bool mapEdgeDropoff = true, bool rivers = true, bool ashlandsGap = false, bool deepNorthGap = false, bool rimDropOff = false)
        => new(blend, add, mask, overrideAll, alpha, roughmapBlend, mountainNoise, mistlandsNoise, mountainsAllowedAtCenter, mapEdgeDropoff, rivers, ashlandsGap, deepNorthGap, rimDropOff);

    /// <summary>Blend, Add and Mask reshape the heightmap's value (<c>ApplyHeightmap</c>); at 1, 0, 0 it is read as it always was.</summary>
    public bool ShapesHeightmap => Blend != 1f || Add != 0f || Mask != 0f;

    /// <summary>Override All off: the game's own biome heights are made over the heightmap's base height.</summary>
    public bool GameTerrain => !OverrideAll;

    /// <summary>The Mountain or Mistlands noise is added (only with Override All on, as in Better Continents).</summary>
    public bool Noise => OverrideAll && (MountainNoise > 0.0001f || MistlandsNoise > 0.0001f);

    /// <summary>Every key is at what a missing key means: the world is shaped exactly as one made by 0.11.1.</summary>
    public bool AllMissing => !ShapesHeightmap && OverrideAll && !Alpha && MountainNoise == 0f && MistlandsNoise == 0f && MountainsAllowedAtCenter && MapEdgeDropoff && !RimDropOff;

    /// <summary>The keys of <paramref name="cfg"/> for a world whose rule is <paramref name="applies"/>. Notes say what was clamped or not read. Pure; never throws.</summary>
    public static BcTerrainKeys From(MapCfg cfg, bool applies, List<string>? notes = null)
    {
        if (!applies || cfg == null) return Off;
        return new BcTerrainKeys(
            Number(cfg, MapCfg.HeightmapBlend, 1f, 0f, 1f, notes),
            Number(cfg, MapCfg.HeightmapAdd, 0f, -1f, 1f, notes),
            Number(cfg, MapCfg.HeightmapMask, 0f, 0f, 1f, notes),
            Flag(cfg, MapCfg.HeightmapOverrideAll, true, notes),
            Flag(cfg, MapCfg.HeightmapAlpha, false, notes),
            Number(cfg, MapCfg.RoughmapBlend, 1f, 0f, 1f, notes),
            Number(cfg, MapCfg.MountainNoise, 0f, 0f, 5f, notes),
            Number(cfg, MapCfg.MistlandsNoise, 0f, 0f, 5f, notes),
            Flag(cfg, MapCfg.MountainsAllowedAtCenter, true, notes),
            Flag(cfg, MapCfg.MapEdgeDropoff, true, notes),
            Flag(cfg, MapCfg.Rivers, true, notes),
            Flag(cfg, MapCfg.AshlandsGap, false, notes),
            Flag(cfg, MapCfg.DeepNorthGap, false, notes),
            cfg.TryBool(MapCfg.MapEdgeDropoff, out bool explicitEdge) && explicitEdge);
    }

    /// <summary>
    /// The edge part of <c>Map Edge Drop-off = false</c> (CONTRACT-BC format 6b, <c>BcEdgeKey</c>): true when the world's rule allows it and the cfg says false, so the ship push, the edge kill, the edge water and
    /// the edge wind never come. Its own rule, apart from the terrain keys: a world upgraded from Better Continents applies it (an edgeless BC world stays edgeless) though its heights ignore the keys. Pure.
    /// </summary>
    public static bool NoEdgeChecks(MapCfg? cfg, bool bcEdgeKey) => bcEdgeKey && cfg != null && cfg.TryBool(MapCfg.MapEdgeDropoff, out bool edge) && !edge;

    private static float Number(MapCfg cfg, string key, float missing, float min, float max, List<string>? notes)
    {
        if (!cfg.Has(key)) return missing;
        if (!cfg.TryFloat(key, out float v))
        {
            cfg.TryString(key, out string raw);
            notes?.Add($"{key} = '{raw}' is not a number; {F(missing)} is used.");
            return missing;
        }
        if (v < min || v > max)
        {
            float c = v < min ? min : max;
            notes?.Add($"{key} = {F(v)} is outside Better Continents' range {F(min)} to {F(max)}; {F(c)} is used.");
            return c;
        }
        return v;
    }

    private static bool Flag(MapCfg cfg, string key, bool missing, List<string>? notes)
    {
        if (!cfg.Has(key)) return missing;
        if (cfg.TryBool(key, out bool b)) return b;
        cfg.TryString(key, out string raw);
        notes?.Add($"{key} = '{raw}' is not true or false; {(missing ? "true" : "false")} is used.");
        return missing;
    }

    private static string F(float f) => f.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>
    /// One line for the log and the F7 Lands tab: the rule, and the keys that differ from what a missing key means ("Better Continents terrain keys: on (Heightmap Blend 0.5, Override All off)", "... on, all at their
    /// defaults", "... off: this world was made before BetterWorlds 0.11.2 (heightmap.cfg's Blend / Add / Mask / ... are not applied)").
    /// </summary>
    public string Describe()
    {
        if (!Applies) return "Better Continents terrain keys: off for this world (made before BetterWorlds 0.11.2, or upgraded from Better Continents, whose exported heights already hold them)";
        var sb = new StringBuilder();
        void Put(string s) { sb.Append(sb.Length == 0 ? "" : ", ").Append(s); }
        if (Blend != 1f) Put("Heightmap Blend " + F(Blend));
        if (Add != 0f) Put("Heightmap Add " + F(Add));
        if (Mask != 0f) Put("Heightmap Mask " + F(Mask));
        if (!OverrideAll) Put("Override All off (the game's biome heights over the heightmap)");
        if (Alpha) Put("Heightmap Alpha");
        if (!OverrideAll && RoughmapBlend != 1f) Put("Roughmap Blend " + F(RoughmapBlend));
        if (MountainNoise != 0f) Put("Mountain Noise " + F(MountainNoise) + (OverrideAll ? "" : " (no effect: Override All is off)"));
        if (MistlandsNoise != 0f) Put("Mistlands Noise " + F(MistlandsNoise) + (OverrideAll ? "" : " (no effect: Override All is off)"));
        if (!MountainsAllowedAtCenter) Put("no mountains at the centre");
        if (!MapEdgeDropoff) Put("no map edge (no drop-off, ship push, edge kill or edge water)");
        else if (RimDropOff && OverrideAll) Put("Map Edge Drop-off (the heights drop away past World Size, as in Better Continents)");
        if (!OverrideAll)
        {
            if (!Rivers) Put("Rivers off");
            Put(AshlandsGap ? "Ashlands Gap on" : "Ashlands Gap off");
            Put(DeepNorthGap ? "Deep North Gap on" : "Deep North Gap off");
        }
        return sb.Length == 0 ? "Better Continents terrain keys: on, all at their defaults (the world is shaped as 0.11.1 shaped it)" : "Better Continents terrain keys: on (" + sb + ")";
    }

    public override string ToString() => Describe();

    // ---- the loaded world's keys -----------------------------------------------------------------------------------------------------------

    private static BcTerrainKeys current = Off;

    /// <summary>The keys of the loaded world (<see cref="Off"/> at the menu and on a world that does not apply them). Safe on any thread.</summary>
    public static BcTerrainKeys Current => Volatile.Read(ref current);

    /// <summary>Told after a new set is published (main thread). Nothing listens today (review R8-1): the readers take <see cref="Current"/> when they need it.</summary>
    public static event Action<BcTerrainKeys>? Published;

    public static void Publish(BcTerrainKeys? keys)
    {
        keys ??= Off;
        BcTerrainKeys previous = Volatile.Read(ref current);
        Volatile.Write(ref current, keys);
        if (!ReferenceEquals(previous, keys))
        {
            try { Published?.Invoke(keys); }
            catch (Exception ex) { MapLog.Warn($"[Maps] A listener of the Better Continents terrain keys failed: {ex.Message}"); }
        }
    }
}
