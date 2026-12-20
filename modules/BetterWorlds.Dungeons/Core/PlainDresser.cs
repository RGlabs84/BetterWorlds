// New for BetterWorlds (DUNGEONS-DESIGN.md 11.12): the built-in "plain" dresser and chest filler, so BetterDungeons works without VALtima. They answer when no registered seam matches a row.
// Plain dresser: a creature class key IS a Valheim prefab name ("Troll", "Skeleton"); it makes the prefab as the game does (no body scale, no tint, no name: so a row's "fit" is left out for it
// and the path agent stays the prefab's own) with the stars the engine keeps from the spawner. Plain filler: the row's chests[].items for the chest's level (item, min, max, chance), or the game's
// own loot when the row lists none for that level.

using System;
using System.Collections.Generic;
using BetterWorlds.Dungeons.Rules;

namespace BetterWorlds.Dungeons;

internal sealed class PlainDresser : IDungeonDresser
{
    internal const string PlainId = "plain";
    internal static readonly PlainDresser Instance = new PlainDresser();

    public string Id => PlainId;

    /// <summary>A class key is a prefab name of a creature (a Character with an AI) the game has.</summary>
    public bool TryResolve(string classKey, out CreatureSpec spec)
    {
        spec = new CreatureSpec();
        if (string.IsNullOrEmpty(classKey) || ZNetScene.instance == null) return false;
        UnityEngine.GameObject? prefab = ZNetScene.instance.GetPrefab(classKey);
        if (prefab == null || prefab.GetComponent<Character>() == null) return false;
        spec = new CreatureSpec { Prefab = classKey, Scale = 1f, Level = 1 };
        return true;
    }

    /// <summary>Nothing to add: the engine wrote bw_dg_of, bw_dg_agent and s_level.</summary>
    public void WriteKeys(ZDO creature, in CreatureDress dress)
    {
    }

    public void DressNow(Character creature, in CreatureDress dress)
    {
    }
}

internal sealed class PlainFiller : IChestFiller
{
    internal const string PlainId = "plain";
    internal static readonly PlainFiller Instance = new PlainFiller();

    public string Id => PlainId;

    public IReadOnlyList<ChestLine>? Fill(in ChestRequest r)
    {
        DungeonDef? row = DungeonTables.Current.ByName(r.Dungeon);
        IReadOnlyList<ChestItem>? items = DressRules.ItemsFor(row?.Chests, r.Level);
        if (items == null) return null;
        var lines = new List<ChestLine>();
        foreach (LootLine l in DressRules.RollItems(items, r.Rng, r.ItemExists)) lines.Add(new ChestLine(l.Item, l.Amount));
        return lines;
    }
}
