using BepInEx;
using BetterWorlds.API;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Caves;

/// <summary>
/// Reserved placeholder for a future caves module. It is NOT implemented: no caves are generated, no Harmony patches are applied, no
/// config is read or written, there is no Studio tab, and the Director never calls it (IsEnabled is false). It exists so the name and the
/// <see cref="ICaveModule"/> hook are reserved.
/// </summary>
[BepInPlugin("com.wubarrk.betterworlds.caves", "BetterCaves", "0.11.0")]
[BepInDependency(BetterWorldsDirector.Guid, BepInDependency.DependencyFlags.HardDependency)]
public class CaveHookStub : BetterWorldsModuleBase, ICaveModule
{
    public override string Id => "BetterCaves";
    public override string Name => "Better Caves (reserved, not implemented)";
    public override string Version => "0.11.0";
    public override int Priority => 50;

    // Disabled: nothing to run until a real implementation exists.
    public override bool IsEnabled { get; set; } = false;

    public override void OnDirectorAwake()
    {
        // Intentionally empty. Registration with the Director happens in BetterWorldsModuleBase.Awake().
    }

    /// <summary>Always false: there are no carved voids.</summary>
    public bool IsSubterraneanVoid(float wx, float wy, float wz) => false;
}
