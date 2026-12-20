// New for BetterWorlds (P8 side of P3, design 3.9 and 5.3 d). What the module tells the Director's zone regeneration: a Live piece is an object that stays and protects its zone (the
// int key bc_bake_id, or an orphan's string marker); a zone that holds records is protected as data. The regeneration's own planner is the Director's (its harness proves
// the skip, the radius and "include protected"); this proves the two rules the plugin registers.
using System;
using System.Linq;
using BetterWorlds.Bakes;

namespace BakesHarness;

internal static partial class Tests
{
  private static void ProtectionRulesTest()
  {
    Section("protection: the marks the module gives the Director's regeneration (design 3.9)");
    var seeded = ApiZdo(5001, source: 0, id: 77);
    var idZero = ApiZdo(5002, id: 0);
    var negative = ApiZdo(5003, id: -5);
    var sourceOnly = ApiZdo(5004, source: 3);
    var plain = ApiZdo(5005);
    C(BakedKeys.IsBaked(seeded) && BakedKeys.IsBaked(idZero) && BakedKeys.IsBaked(negative), "a piece with bc_bake_id is baked, whatever the id (0 and negative included: the u32 cast unchecked)");
    C(!BakedKeys.IsBaked(sourceOnly) && !BakedKeys.IsBaked(plain), "bc_bake_src alone is nothing: the key decides, not the prefab");
    var orphan = ApiZdo(5006);
    ZDOExtraData.Set(orphan.m_uid, BakedKeys.Orphan, BakedKeys.OrphanValue(0, 9));
    C(BakedKeys.IsBaked(orphan), "a container the layer left standing (the orphan marker) is baked too: it survives a regeneration");
    C(!BakedKeys.IsBaked(null!), "no object is not baked");

    var layer = FxCompiler([FxWall(), FxDoor()], 0);
    BakedLayerStore.ResetForTests();
    C(BakedZoneProtection.RuleFor(new Vector2s(0, 0)) == null, "with no layer no zone is protected as data");
    BakedLayerStore.Set(layer, null);
    C(BakedZoneProtection.RuleFor(new Vector2s(0, 0)) == "20 baked pieces" && BakedZoneProtection.RuleFor(new Vector2s(1, 0)) == "20 baked pieces", "a zone with records says how many: 20 baked pieces");
    C(BakedZoneProtection.RuleFor(new Vector2s(5, 5)) == null, "a zone the layer does not list: not protected");
    var edit = LayerEdit.New("sections");
    edit.SetSections(new ZoneKey(3, 3), new ZoneSections { Ground = GroundOf(new Lcg(1), 30f), Paint = new byte[4096], Mask = MaskOf(1) });
    edit.SetSections(new ZoneKey(4, 4), new ZoneSections { Flags = ZoneFlags.NoVegetation });
    BakedLayerStore.Set(edit.Build().Layer, null);
    C(BakedZoneProtection.RuleFor(new Vector2s(3, 3)) == null && BakedZoneProtection.RuleFor(new Vector2s(4, 4)) == null, "a zone with only ground, paint, a mask or the no-vegetation flag is terrain data, not a building: not protected");
    var big = LayerEdit.New("many");
    big.PaletteIndexFor(FxWall());
    var records = Enumerable.Range(0, 1402).Select(i => ZoneRecord.CreateYaw(0, -30 + (i % 60) * 0.5, 31, -30 + (i / 60) * 0.03, 0)).ToList();
    big.AddRecords(records, 3f);
    BakedLayerStore.Set(big.Build().Layer, null);
    C(BakedZoneProtection.RuleFor(new Vector2s(0, 0)) == "1,402 baked pieces", "the count is written with thousands separators: " + BakedZoneProtection.RuleFor(new Vector2s(0, 0)));
    BakedLayerStore.ResetForTests();
  }
}
