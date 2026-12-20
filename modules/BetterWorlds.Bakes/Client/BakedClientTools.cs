// Derived from Better Continents 10 (LGPL-2.1): BakeAdapters.cs (BakedClientTools).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4).

using System;
using System.Collections.Generic;

namespace BetterWorlds.Bakes;

// The drawing on this machine, as the commands reach it (Bakes-Core's Commands/BakeServices.cs): counts, off and on, and what the layer names that this game lacks.
internal sealed class BakedClientTools : IBakeClientTools
{
  public string? Unavailable => BakedClientPart.Headless() ? "this machine has no graphics device, so it draws nothing (a server has no screen)" : null;

  public void Stats(Action<string> say) => BakedClient.Stats(say);

  public void Hide() => BakedClient.Hide();

  public void Show() => BakedClient.Show();

  public IReadOnlyList<string>? MissingKinds() => BakedKinds.Missing;
}
