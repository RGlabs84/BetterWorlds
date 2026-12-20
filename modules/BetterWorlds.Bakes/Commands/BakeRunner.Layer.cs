// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds (the load, drop and restore edits; no journal).

using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterWorlds.Bakes;

// The runner's layer: BakedLayerStore and LayerEdit behind IBakeLayerPort. Each change makes one new layer (the old revision + 1), makes it current and says
// which zones differ, for the push. Palette entries are only ever appended, so a record that stays keeps the index it had.
//
// An edit that cannot be built (the layer would pass a limit of format 1, a number the registry cannot take) throws BakedFormatException with the reason, and
// nothing has changed: the edit is a new layer until it is installed.
internal sealed class LayerPort : IBakeLayerPort
{
  private readonly Func<BakedLayer?> current;
  private readonly Action<BakedLayer?, ZoneKey[]?> install;

  public LayerPort() : this(() => BakedLayerStore.Current, BakedLayerStore.Set)
  {
  }

  public LayerPort(Func<BakedLayer?> current, Action<BakedLayer?, ZoneKey[]?> install)
  {
    this.current = current;
    this.install = install;
  }

  public BakedLayer? Current => current();
  public bool HasLayer => current() != null;
  public uint Revision => current()?.Revision ?? 0;
  public long Bytes => current()?.Length ?? 0;
  public int NextOperation => current()?.Registry.NextOperation ?? 1;
  public IReadOnlyList<OperationInfo> Operations => current()?.Registry.Operations ?? Array.Empty<OperationInfo>();

  public bool TryGetOperation(int number, out OperationInfo operation)
  {
    var layer = current();
    if (layer != null)
      return layer.Registry.TryGet(number, out operation);
    operation = null!;
    return false;
  }

  public long RecordsOfSource(int source) => current()?.RecordsOfSource(source) ?? 0;
  public long Records => current()?.Placements ?? 0;

  // ------------------------------------------------------------------------------------------------ the edits

  public BuiltLayer BuildLoad(BakedLayer file, OperationInfo operation)
  {
    var basis = current();
    int left = 0;
    var made = Guarded(() =>
    {
      var edit = basis != null ? basis.Edit(file.Range) : LayerEdit.New(null, file.Range);
      left = edit.ReplaceSource0(file);
      edit.EnsureNextOperation(operation.Number);
      edit.AddOperation(operation);
      return edit.Build();
    });
    return new BuiltLayer { Layer = made.Layer, Changed = made.Changed, LeftOut = left };
  }

  public BuiltLayer BuildDrop(int source, bool compiler, OperationInfo operation)
  {
    var basis = current() ?? throw new BakedFormatException("this world has no layer");
    var made = Guarded(() =>
    {
      var edit = basis.Edit();
      edit.EnsureNextOperation(operation.Number);
      // The compiler's records are those without a source; an in-game bake's are those that name it.
      if (compiler)
        edit.RemoveWhere(null, r => !r.HasSource);
      else
      {
        edit.RemoveSource(source);
        edit.SetOperationState(source, OperationState.Undone);
      }
      edit.AddOperation(operation);
      return edit.Build();
    });
    return new BuiltLayer { Layer = made.Layer, Changed = made.Changed };
  }

  public BuiltLayer BuildRestore(BakedLayer kept, OperationInfo operation)
  {
    var basis = current();
    var made = Guarded(() =>
    {
      var edit = basis != null ? basis.Edit(kept.Range) : LayerEdit.New(null, kept.Range);
      edit.ReplaceAll(kept);
      edit.EnsureNextOperation(Math.Max(operation.Number, edit.NextOperationNumber));
      edit.AddOperation(WithNumber(operation, edit.NextOperationNumber));
      return edit.Build();
    });
    return new BuiltLayer { Layer = made.Layer, Changed = made.Changed };
  }

  private static OperationInfo WithNumber(OperationInfo op, ushort number) =>
    op.Number == number ? op : new OperationInfo(number, op.Kind, op.State, op.Time, op.Who, op.X1, op.Z1, op.X2, op.Z2, op.Radius, op.Added, op.Removed, op.Adopted, op.Version, op.ValueSets);

  public LayerChange Commit(BuiltLayer built)
  {
    install(built.Layer, built.Changed);
    return new LayerChange { Layer = built.Layer, Changed = built.Changed, Revision = built.Layer.Revision, Bytes = built.Layer.Length };
  }

  public LayerChange Clear()
  {
    install(null, null);
    return new LayerChange { Layer = null, Changed = null, Revision = 0, Bytes = 0 };
  }

  // What an edit throws for a reason that is the layer's or the registry's, as one kind of exception with the words to say.
  private static T Guarded<T>(Func<T> build)
  {
    try
    {
      return build();
    }
    catch (Exception e) when (e is InvalidOperationException or ArgumentException)
    {
      throw new BakedFormatException(e.Message);
    }
  }
}
