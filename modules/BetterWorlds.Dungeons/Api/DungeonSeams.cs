// The two seams of the BetterDungeons API (DUNGEONS-DESIGN.md section 2): VALtima implements them, the engine calls them (Core/DungeonDress.cs, Core/DungeonChests.cs, Patches/SpawnerPatches.cs).
// A row names its seams ("dresser", "chestFiller"); with no name the only one registered answers, and with none matching the built-in "plain" ones do (Core/PlainDresser.cs: a class key is a
// Valheim prefab name, bodies are not resized so "fit" is left out; the plain filler rolls the row's chests[].items, or leaves the game's loot when the row lists none for the level).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Dungeons;

// ---------------------------------------------------------------- SEAM 1: creature class -> prefab + dressing        [V implements]

public sealed class CreatureSpec
{
    public string Prefab = "";   // the Valheim prefab to make ("Troll")
    public float  Scale  = 1f;   // the class's own body scale on top of the prefab's (UO table: Donor.Scale)
    public int    Level  = 1;    // Valheim stars, 1 = none (Donor.Level)
}

public readonly struct CreatureDress
{
    public string Dungeon { get; }       // DungeonDef.Name
    public string ClassKey { get; }      // the table's creature key ("Troll")
    public CreatureSpec Spec { get; }
    public float FinalScale { get; }     // Spec.Scale x the row's "fit"  (the size the creature will have)
    public Vector3 Home { get; }         // where it was made

    public CreatureDress(string dungeon, string classKey, CreatureSpec spec, float finalScale, Vector3 home)
    {
        Dungeon = dungeon; ClassKey = classKey; Spec = spec; FinalScale = finalScale; Home = home;
    }
}

public interface IDungeonDresser
{
    string Id { get; }                                          // matches DungeonDef.Dresser ("valtima")
    bool TryResolve(string classKey, out CreatureSpec spec);    // false (or a Prefab the game does not have): unknown class, the spawner makes its own creature and the engine logs once
    // Write every ZDO key your look/name/reputation code reads. Called on the SERVER for a creature the donor placed itself (engine replaced it),
    // and on the SPAWNER'S OWNER (any machine) right after CreatureSpawner.Spawn made it; a creature remade by a reset goes through it again. The engine has already
    // written its own keys (bw_dg_of, bw_dg_agent, s_level when above 1, s_spawnPoint). The ZDO is valid for the duration of the call only.
    void WriteKeys(ZDO creature, in CreatureDress dress);
    // Optional, spawner owner only, right after WriteKeys: dress the live object now (VALtima: SpawnLookPatch.Postfix). May be a no-op (also on a headless server).
    void DressNow(Character creature, in CreatureDress dress);
}

// ---------------------------------------------------------------- SEAM 2: chest fill                                   [V implements]

public readonly struct ChestLine
{
    public readonly string Item;
    public readonly int Amount;

    public ChestLine(string item, int amount)
    {
        Item = item; Amount = amount;
    }
}

public readonly struct ChestRequest
{
    public string Dungeon { get; }
    public int Level { get; }                       // the table's chest level (1..9); the filler maps it (VALtima: level N -> loot level N-1)
    public bool IsExtra { get; }                    // one of the engine's placed chests rather than a room's own
    public int Slots { get; }                       // width x height of the container
    public System.Random Rng { get; }
    public Func<string, bool> ItemExists { get; }   // ObjectDB lookup

    public ChestRequest(string dungeon, int level, bool isExtra, int slots, System.Random rng, Func<string, bool> itemExists)
    {
        Dungeon = dungeon; Level = level; IsExtra = isExtra; Slots = slots; Rng = rng; ItemExists = itemExists;
    }
}

public interface IChestFiller
{
    string Id { get; }
    // Items for ONE chest. Amounts above an item's stack size are split by the engine. An empty list leaves the chest empty (the donor's own loot is suppressed).
    // Return null to leave this chest as the game makes it.
    IReadOnlyList<ChestLine>? Fill(in ChestRequest request);
}
