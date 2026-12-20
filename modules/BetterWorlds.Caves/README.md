# BetterWorlds.Caves (reserved: NOT implemented)

> **Status:** reserved placeholder. This plugin loads, registers itself with the Director and does nothing else.
> There are no caves, no Studio tab, no Harmony patches, no config files and no terrain changes.

## What it is today
`BetterWorlds.Caves` reserves the name and the Director hook for a possible future module that would add seamless hollow
caverns, sea caves and cliffside grottos to Valheim. Nothing of that exists yet. Loading the plugin has no gameplay effect:

- `IsEnabled` is `false`, so the Director never calls its world lifecycle methods;
- `ICaveModule.IsSubterraneanVoid` always returns `false`, and nothing in the suite calls it yet.

If you do not want the placeholder, delete `BetterWorlds.Caves.dll`: no other BetterWorlds module depends on it.

## The hook (what the Director really defines)
```csharp
namespace BetterWorlds.API;

public interface ICaveModule : IBetterWorldsModule
{
    /// Is a world coordinate inside a carved subterranean void?
    bool IsSubterraneanVoid(float wx, float wy, float wz);
}
```
Earlier versions also declared `ApplyCavernCarving(Heightmap, Span<float>)` (removed after 1.1.0 so the suite does not depend on
`System.Memory`) and earlier drafts of this README listed `InjectCavernGeometry`, which was never part of the interface.

## Design notes for whoever builds it
- Cave interiors must be generated deterministically from the world seed and the world's profile, like every other worldgen input, and be
  provided to clients by the server (`WorldConfigStore.RegisterSyncedFile`, worldgen flag), or client and server terrains will differ.
- Heightmap collision is a single height field per zone, so a real overhang or room needs separate collision meshes or dungeon-style
  interiors; carving the heightmap alone can only cut vertical shafts and portals.
