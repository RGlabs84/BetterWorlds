# Continents (a Better Continents preset)

One of the four world presets Better Continents 10 offers in its New World screen, converted for BetterWorlds 0.11.2.
It is a noise stack only (no heightmap): the land is made by Better Continents' noise layers at the world's own seed, so
every seed gives a different continents world, and the game's own biome terrain (hills, mountains, rivers) is made over it.

Files:
- `noisestack.json`: the noise layers (Better Continents' NoiseStackSettings as JSON; see the Studio's Noise stack editor).
- `heightmap.cfg`: Sea Level Adjustment 0.52, Heightmap Override All false, Mountains Allowed At Center false, Map Edge Drop-off true.
- `preview.png`: Better Continents' own preview of the preset (one seed).
- `manifest.json`: lets the game import this folder.

Layers:
- 1. OpenSimplex2 FBm x7, frequency 0.0004
- 2. OpenSimplex2 FBm x7, frequency 0.0005, warped (10000 m), masked (warped mask)
- 3. OpenSimplex2 None, frequency 0.0002, warped (7000 m), blend Multiply, smooth threshold 0.2..1

Use it:
- In the Studio: Better Continents presets > Continents, then Export ALL or Send to Game. The preview shows it at your seed.
- In game (host, single player, or an admin on a dedicated server): `bw_import presets`, then `bw_import <number>`. A NEW world made afterwards takes it.
- Only worlds created by BetterWorlds 0.11.2 or later read noisestack.json. Do not put a heightmap.png beside it unless you want the noise laid over it.

Source: Better Continents 10 (LGPL-2.1; see BetterWorlds' THIRD-PARTY-NOTICES.txt), assets/BCAssets/Presets/Continents.BetterContinents and Continents.png.
