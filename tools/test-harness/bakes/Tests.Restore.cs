// New for BetterWorlds (P1). LayerEdit.ReplaceAll: a kept layer put back whole, which is what `undo` does. The merge of a compiler's file (ReplaceSource0) is Better Continents' and is
// proved in Tests.Merge.cs; this is the restore beside it: every record of every source, the sections, the palette and the registry of the kept layer come back as the next revision of
// the layer being replaced, whose history stays and whose operation numbers are never reused.
using System;
using System.Collections.Generic;
using System.Linq;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  private static void RestoreAllTest()
  {
    Section("restore: ReplaceAll puts a kept layer back whole (undo)");
    // A kept layer: a compiler's file with two in-game bakes on it.
    var fileA = CompilerFile([Wall(), Door(), Roof()], 0);
    var edit1 = fileA.Edit();
    int beam = edit1.PaletteIndexFor(Beam()), chest = edit1.PaletteIndexFor(Chest());
    ushort op1 = edit1.NextOperationNumber;
    edit1.AddOperation(SampleOperation(op1, OperationKind.BakeArea, 2));
    var main = new ZoneKey(10, 10);
    var far = new ZoneKey(14, 14);
    edit1.AddRecords(
    [
      ZoneRecord.CreateYaw(beam, main.OriginX + 30, 40, main.OriginZ + 30, 45, source: op1, valueSet: 1, seed: 100),
      ZoneRecord.CreateYaw(chest, main.OriginX + 32, 40, main.OriginZ + 30, 0, id: 1, source: op1, valueSet: 0),
      ZoneRecord.CreateYaw(beam, far.OriginX + 3, 41, far.OriginZ + 3, 10, source: op1, valueSet: 1),
    ], 3f);
    var kept = edit1.Build().Layer;

    // The layer after it: another bake (2), the first bake dropped, a compiler's new file loaded.
    var edit2 = kept.Edit();
    ushort op2 = edit2.NextOperationNumber;
    edit2.AddOperation(SampleOperation(op2, OperationKind.BakeBox, 1));
    edit2.AddRecords([ZoneRecord.CreateYaw(beam, far.OriginX + 9, 41, far.OriginZ + 3, 10, source: op2, valueSet: 0)], 3f);
    var withTwo = edit2.Build().Layer;
    var edit3 = withTwo.Edit();
    edit3.RemoveSource(op1);
    edit3.SetOperationState(op1, OperationState.Undone);
    ushort op3 = edit3.NextOperationNumber;
    edit3.AddOperation(new OperationInfo(op3, OperationKind.Drop, OperationState.InLayer, 1_700_000_200L, "Tester", 0, 0, 0, 0, 0, 0, 3, 0, "test"));
    var basis = edit3.Build().Layer;
    C(basis.RecordsOfSource(op1) == 0 && basis.RecordsOfSource(op2) == 1 && kept.RecordsOfSource(op1) == 3 && basis.Revision == kept.Revision + 2, "(the layer to replace: bake 1 dropped, bake 2 added, two revisions on)");

    var restore = basis.Edit();
    restore.ReplaceAll(kept);
    ushort opU = restore.NextOperationNumber;
    restore.AddOperation(new OperationInfo(opU, OperationKind.Load, OperationState.InLayer, 1_700_000_300L, "Tester", 0, 0, 0, 0, 0, (uint)kept.Placements, (uint)basis.Placements, 0, "test"));
    var (restored, changed) = restore.Build();
    C(restored.Revision == basis.Revision + 1, $"the revision is the layer being replaced plus 1 ({restored.Revision}), not the kept layer's ({kept.Revision})");
    C(Lines(restored, r => r.HasSource).SequenceEqual(Lines(kept, r => r.HasSource)) && Lines(restored, r => !r.HasSource).SequenceEqual(Lines(kept, r => !r.HasSource)),
      "every record of every source is the kept layer's: the dropped bake's records are back and the later bake's are gone");
    C(restored.Palette.Select(p => p.Name).SequenceEqual(kept.Palette.Select(p => p.Name)), "the palette is the kept layer's, in its order");
    C(restored.Producer == kept.Producer, "and its producer");
    var ops = restored.Registry.Operations;
    C(ops.Select(o => (int)o.Number).SequenceEqual(new[] { 1, 2, 3, 4 }) && restored.Registry.NextOperation == 5, "the operations are the kept layer's, the history of the layer replaced, and the restore, numbered on (none reused): " + string.Join(",", ops.Select(o => o.Number)));
    var one = ops.First(o => o.Number == 1);
    C(one.State == OperationState.InLayer && one.ValueSets.Length == 2, "bake 1 is in the layer again, with its value sets (the kept layer's registry wins)");
    var two = ops.First(o => o.Number == 2);
    C(two.State == OperationState.Undone && two.ValueSets.Length == 0 && two.IsBake, "bake 2, which the kept layer does not know, is listed as undone with no records or value sets");
    C(ops.First(o => o.Number == 3).Kind == OperationKind.Drop && ops.Last().Kind == OperationKind.Load, "a drop stays as the history it is; the restore is entered as a load");
    C(RestoredSameContent(restored, kept), "the zones, their flags, y bounds, ground, paint and clear masks are the kept layer's");
    // The zones that differ from the layer replaced.
    var diff = BakedLayerDiff.ChangedZones(basis, restored);
    C(changed.Length > 0 && diff != null && changed.SequenceEqual(diff), "the changed zones the edit reports are exactly the zones that differ: " + string.Join(" ", changed.Select(z => z.ToString())));
    C(changed.Contains(main) && changed.Contains(far), "they include the zones where bake 1's records came back and bake 2's went");

    // A layer with nothing before it: the restore into a world that has none.
    var into = LayerEdit.New(null, kept.Range);
    into.ReplaceAll(kept);
    var made = into.Build().Layer;
    C(made.Revision == 1 && made.Placements == kept.Placements, "into a world with no layer it is revision 1");

    // Must come first.
    var late = basis.Edit();
    late.AddRecords([ZoneRecord.CreateYaw(0, 3, 31, 3, 0)], 3f);
    bool refused = false;
    try
    {
      late.ReplaceAll(kept);
    }
    catch (InvalidOperationException)
    {
      refused = true;
    }
    C(refused, "ReplaceAll comes before any other change");
  }

  private static bool RestoredSameContent(BakedLayer a, BakedLayer b)
  {
    if (a.Zones.Count != b.Zones.Count)
      return false;
    for (int i = 0; i < a.Zones.Count; i++)
    {
      var x = a.Zones[i];
      var y = b.Zones[i];
      if (x.Key != y.Key || x.Flags != y.Flags || x.Placements != y.Placements || x.Live != y.Live || x.YMin != y.YMin || x.YMax != y.YMax)
        return false;
      var da = a.Decode(x);
      var db = b.Decode(y);
      if ((da.Ground == null) != (db.Ground == null) || (da.Ground != null && (da.Ground.Base != db.Ground.Base || !da.Ground.Heights.SequenceEqual(db.Ground.Heights) || !da.Ground.Weights.SequenceEqual(db.Ground.Weights))))
        return false;
      if ((da.Paint == null) != (db.Paint == null) || (da.Paint != null && !da.Paint.SequenceEqual(db.Paint)))
        return false;
      if ((da.ClearMask == null) != (db.ClearMask == null) || (da.ClearMask != null && !da.ClearMask.SequenceEqual(db.ClearMask)))
        return false;
    }
    return true;
  }
}
