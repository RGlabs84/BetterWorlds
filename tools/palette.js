/**
 * BetterWorlds Master Visual Palette
 * Central color definition matching WorldPalette.cs across all visual tools.
 * Includes official Valheim 1.0.15 base biomes, all 32 Better Continents alt-biomes,
 * rivers, lakes, polar ice ocean, and boiling hot ocean.
 */
(function (root) {
// Wrapped in a function: a top-level `var WorldPalette` would make any page's `const { WorldPalette } = ...` a SyntaxError.
const WorldPalette = root.WorldPalette = {
  // 1. Mountain Range
  mountains: {
    pointNormal: '#CBD5E1',      // Silver Slate
    pointSummit: '#FFFFFF',      // Snow White
    pointSelected: '#F59E0B',    // Radiant Gold/Amber
    lineNormal: '#94A3B8',       // Slate Spine Line
    lineSelected: '#FCD34D',     // Glowing Ridge Crest
    corridorFill: 'rgba(203, 213, 225, 0.22)',
    cragNoise: '#64748B'
  },

  // 2. Rivers
  rivers: {
    headwater: '#7DD3FC',        // Glacial Spring Blue
    pointNormal: '#38BDF8',      // Cyan Stream Point
    pointSelected: '#22D3EE',    // Neon Glint Point
    lineFlow: '#0284C7',         // Azure Midstream
    lineSelected: '#67E8F9',     // Electric Selected Flow
    cascadeMist: '#E0F2FE',      // Foaming Waterfall White
    deltaMouth: '#0369A1'        // Estuary Deep Blue
  },

  // 3. Lakes
  lakes: {
    shorelinePoint: '#06B6D4',   // Turquoise Shore Point
    pointSelected: '#A5F3FC',    // Glint Cyan
    perimeterLine: '#0891B2',    // Basin Contour Line
    lineSelected: '#38BDF8',     // Active Lake Contour
    basinSurface: '#0EA5E9',     // Inland Tarn Blue
    basinShallows: '#38BDF8',    // Sunlit Shallows
    basinAbyssal: '#0F172A',     // Deep Trench Abyss
    weirTrench: '#67E8F9'        // Hoe Weir Drainage
  },

  // 4. Base Biomes (Valheim 1.0.15 & Better Continents standard)
  biomes: {
    meadows: '#4ADE80',          // Lush Emerald Green (#00FF00 / #4ADE80)
    blackForest: '#15803D',      // Deep Conifer Pine (#007F00 / #15803D)
    swamp: '#854D0E',            // Murky Mud Bronze (#7F7F00 / #854D0E)
    mountain: '#F8FAFC',         // Glacial Snow Slate (#FFFFFF / #F8FAFC)
    plains: '#FACC15',           // Golden Rye Wheat (#FFFF00 / #FACC15)
    mistlands: '#A855F7',        // Bioluminescent Orchid (#7F7F7F / #A855F7)
    ocean: '#1D4ED8',            // Deep Royal Blue (#0000FF / #1D4ED8)
    ashlands: '#DC2626',         // Fiery Molten Crimson (#FF0000 / #DC2626)
    deepNorth: '#E0F2FE'         // Subzero Polar Ice (#00FFFF / #E0F2FE)
  },

  // 5. Official Better Continents Alt-Biomes (32 Total from BetterContinents.gpl)
  altBiomes: {
    // Meadows (6)
    darkMeadows: '#2D4613',      // Dark Meadows (RGB: 45, 70, 19)
    peacefulMeadows: '#ADFFDA',  // Peaceful Meadows (RGB: 173, 255, 218)
    dandelionMeadows: '#E5C54B', // Dandelion Meadows (RGB: 229, 197, 75)
    raspberryMeadows: '#C2185B', // Raspberry Meadows (RGB: 194, 24, 91)
    smalltreeMeadows: '#6EC03D', // Smalltree Meadows (RGB: 110, 192, 61)
    birchMeadows: '#CCFFAC',     // Birch Meadows (RGB: 204, 255, 172)

    // Black Forest (7)
    trollBlackForest: '#2C7B76', // Troll Black Forest (RGB: 44, 123, 118)
    rootBlackForest: '#6F5E32',  // Root Black Forest (RGB: 111, 94, 50)
    ruinBlackForest: '#9D6C4B',  // Ruin Black Forest (RGB: 157, 108, 75)
    rockBlackForest: '#5A5264',  // Rock Black Forest (RGB: 90, 82, 100)
    pinetreeBlackForest: '#004754', // Pinetree Black Forest (RGB: 0, 71, 84)
    blueberryBlackForest: '#4A5CB6',// Blueberry Black Forest (RGB: 74, 92, 182)
    kalhyggeBlackForest: '#A9AE34', // Kalhygge Black Forest (RGB: 169, 174, 52)

    // Swamp (4)
    hutSwamp: '#B1332D',         // Hut Swamp (RGB: 177, 51, 45)
    bogSwamp: '#6E2143',         // Bog Swamp (RGB: 110, 33, 67)
    batSwamp: '#382B41',         // Bat Swamp (RGB: 56, 43, 65)
    abominationSwamp: '#95B17E', // Abomination Swamp (RGB: 149, 177, 126)

    // Mountain (3)
    wolfMountain: '#93C7BC',     // Wolf Mountain (RGB: 147, 199, 188)
    drakeMountain: '#5AAAC2',    // Drake Mountain (RGB: 90, 170, 194)
    fortressMountain: '#B697AF', // Fortress Mountain (RGB: 182, 151, 175)

    // Plains (3)
    loxPlains: '#CC605F',        // Lox Plains (RGB: 204, 96, 95)
    goblinPlains: '#FF7622',     // Goblin Plains (RGB: 255, 118, 34)
    deathPlains: '#671E07',      // Death Plains (RGB: 103, 30, 7)

    // Mistlands (5)
    rocklessMistlands: '#D99FE8',// Rockless Mistlands (RGB: 217, 159, 232)
    treesMistlands: '#472577',   // Trees Mistlands (RGB: 71, 37, 119)
    swordsMistlands: '#8A7FDB',  // Swords Mistlands (RGB: 138, 127, 219)
    hareMistlands: '#D56EBB',    // Hare Mistlands (RGB: 213, 110, 187)
    broodSwarmMistlands: '#8E2F8E', // BroodSwarm Mistlands (RGB: 142, 47, 142)

    // Multi-Biome Special Features / Landmarks (4)
    mushroom: '#FF969C',         // Mushroom (RGB: 255, 150, 156)
    lantern: '#F2A300',          // Lantern (RGB: 242, 163, 0)
    bones: '#F8E1B6',            // Bones (RGB: 248, 225, 182)
    menhir: '#DDA776'            // Menhir (RGB: 221, 167, 118)
  },

  // 6. Ocean & Undertow Currents
  ocean: {
    shallowShelf: '#38BDF8',     // Coastal Turquoise Shelf
    coastalAzure: '#2563EB',     // Nearshore Azure
    deepAbyss: '#1D4ED8',        // Deep Royal Blue
    trenchAbyss: '#0F172A',      // Midnight Oceanic Trench
    currentVector: '#00E5FF',    // Undertow Stream Vector
    currentSelected: '#67E8F9',  // Active Stream Path
    tidalDrift: '#60A5FA'        // Swell Current
  },

  // 7. Ashlands Terrain
  ashlands: {
    scorchedEarth: '#7F1D1D',    // Charred Basalt
    lavaCrust: '#B91C1C',        // Molten Red Slag
    brimstoneRock: '#450A0A',    // Volcanic Obsidian
    hotAshFume: '#F97316'        // Thermal Ember
  },

  // 8. Ashlands Hot Water
  ashlandsHotWater: {
    boilingWaterTint: '#FF4500', // Magma Thermal Water
    scaldingSurf: '#EF4444',     // Steaming Surf
    thermalVent: '#F59E0B',      // Boiling Geyser Center
    steamMist: 'rgba(255, 230, 220, 0.65)'
  },

  // 9. Deep North
  deepNorth: {
    permafrost: '#F8FAFC',       // Pure Frozen Glacial Crust
    glacialFloe: '#CBD5E1',      // Drifting Pack Ice
    crevasseIce: '#67E8F9'       // Blue Ice Crevasse
  },

  // 10. Deep North Water
  deepNorthWater: {
    subzeroWater: '#0284C7',     // Decoupled Polar Ocean
    glacialCyanSheen: '#38BDF8', // Crystalline Cyan Sheen
    slushBrine: '#BAE6FD',       // Freezing Frazil Slush
    selectedWater: '#E0F2FE'     // Active Polar Water
  },

  // 11. General Selection & Highlighting
  selection: {
    point: '#F59E0B',            // Neon Amber
    line: '#FCD34D',             // Radiant Gold
    glow: 'rgba(245, 158, 11, 0.4)',
    inactive: '#64748B'          // Dim Gray
  },

  // 12. Master Paintable Swatches (Full 44-swatch Palette)
  paintSwatches: [
    // --- 1. Base Biomes (9) ---
    { id: 'meadows', label: 'Meadows', category: 'Base Biomes', color: '#4ADE80', rgb: { r: 74, g: 222, b: 128 }, gplRgb: { r: 0, g: 255, b: 0 } },
    { id: 'blackForest', label: 'Black Forest', category: 'Base Biomes', color: '#15803D', rgb: { r: 21, g: 128, b: 61 }, gplRgb: { r: 0, g: 127, b: 0 } },
    { id: 'swamp', label: 'Swamp', category: 'Base Biomes', color: '#854D0E', rgb: { r: 133, g: 77, b: 14 }, gplRgb: { r: 127, g: 127, b: 0 } },
    { id: 'mountain', label: 'Mountain', category: 'Base Biomes', color: '#F8FAFC', rgb: { r: 248, g: 250, b: 252 }, gplRgb: { r: 255, g: 255, b: 255 } },
    { id: 'plains', label: 'Plains', category: 'Base Biomes', color: '#FACC15', rgb: { r: 250, g: 204, b: 21 }, gplRgb: { r: 255, g: 255, b: 0 } },
    { id: 'mistlands', label: 'Mistlands', category: 'Base Biomes', color: '#A855F7', rgb: { r: 168, g: 85, b: 247 }, gplRgb: { r: 127, g: 127, b: 127 } },
    { id: 'ocean', label: 'Deep Ocean', category: 'Base Biomes', color: '#1D4ED8', rgb: { r: 29, g: 78, b: 216 }, gplRgb: { r: 0, g: 0, b: 255 } },
    { id: 'ashlands', label: 'Ashlands', category: 'Base Biomes', color: '#DC2626', rgb: { r: 220, g: 38, b: 38 }, gplRgb: { r: 255, g: 0, b: 0 } },
    { id: 'deepNorth', label: 'Deep North', category: 'Base Biomes', color: '#E0F2FE', rgb: { r: 224, g: 242, b: 254 }, gplRgb: { r: 0, g: 255, b: 255 } },

    // --- 2. Meadows Alt-Biomes ---
    { id: 'mushroomMeadows', label: 'Mushroom Meadows', category: 'Meadows Alt', color: '#FF969C', rgb: { r: 255, g: 150, b: 156 }, gplRgb: { r: 255, g: 150, b: 156 } },
    { id: 'darkMeadows', label: 'Dark Meadows', category: 'Meadows Alt', color: '#2D4613', rgb: { r: 45, g: 70, b: 19 }, gplRgb: { r: 45, g: 70, b: 19 } },
    { id: 'peacefulMeadows', label: 'Peaceful Meadows', category: 'Meadows Alt', color: '#ADFFDA', rgb: { r: 173, g: 255, b: 218 }, gplRgb: { r: 173, g: 255, b: 218 } },
    { id: 'dandelionMeadows', label: 'Dandelion Meadows', category: 'Meadows Alt', color: '#E5C54B', rgb: { r: 229, g: 197, b: 75 }, gplRgb: { r: 229, g: 197, b: 75 } },
    { id: 'raspberryMeadows', label: 'Raspberry Meadows', category: 'Meadows Alt', color: '#C2185B', rgb: { r: 194, g: 24, b: 91 }, gplRgb: { r: 194, g: 24, b: 91 } },
    { id: 'smalltreeMeadows', label: 'Smalltree Meadows', category: 'Meadows Alt', color: '#6EC03D', rgb: { r: 110, g: 192, b: 61 }, gplRgb: { r: 110, g: 192, b: 61 } },
    { id: 'birchMeadows', label: 'Birch Meadows', category: 'Meadows Alt', color: '#CCFFAC', rgb: { r: 204, g: 255, b: 172 }, gplRgb: { r: 204, g: 255, b: 172 } },
    { id: 'menhirMeadows', label: 'Menhir Meadows', category: 'Meadows Alt', color: '#DDA776', rgb: { r: 221, g: 167, b: 118 }, gplRgb: { r: 221, g: 167, b: 118 } },

    // --- 3. Black Forest Alt-Biomes ---
    { id: 'mushroomForest', label: 'Mushroom Black Forest', category: 'Black Forest Alt', color: '#FF969C', rgb: { r: 255, g: 150, b: 156 }, gplRgb: { r: 255, g: 150, b: 156 } },
    { id: 'trollBlackForest', label: 'Troll Black Forest', category: 'Black Forest Alt', color: '#2C7B76', rgb: { r: 44, g: 123, b: 118 }, gplRgb: { r: 44, g: 123, b: 118 } },
    { id: 'rootBlackForest', label: 'Root Black Forest', category: 'Black Forest Alt', color: '#6F5E32', rgb: { r: 111, g: 94, b: 50 }, gplRgb: { r: 111, g: 94, b: 50 } },
    { id: 'ruinBlackForest', label: 'Ruin Black Forest', category: 'Black Forest Alt', color: '#9D6C4B', rgb: { r: 157, g: 108, b: 75 }, gplRgb: { r: 157, g: 108, b: 75 } },
    { id: 'rockBlackForest', label: 'Rock Black Forest', category: 'Black Forest Alt', color: '#5A5264', rgb: { r: 90, g: 82, b: 100 }, gplRgb: { r: 90, g: 82, b: 100 } },
    { id: 'pinetreeBlackForest', label: 'Pinetree Black Forest', category: 'Black Forest Alt', color: '#004754', rgb: { r: 0, g: 71, b: 84 }, gplRgb: { r: 0, g: 71, b: 84 } },
    { id: 'blueberryBlackForest', label: 'Blueberry Black Forest', category: 'Black Forest Alt', color: '#4A5CB6', rgb: { r: 74, g: 92, b: 182 }, gplRgb: { r: 74, g: 92, b: 182 } },
    { id: 'kalhyggeBlackForest', label: 'Kalhygge Black Forest', category: 'Black Forest Alt', color: '#A9AE34', rgb: { r: 169, g: 174, b: 52 }, gplRgb: { r: 169, g: 174, b: 52 } },

    // --- 4. Swamp Alt-Biomes ---
    { id: 'hutSwamp', label: 'Hut Swamp', category: 'Swamp Alt', color: '#B1332D', rgb: { r: 177, g: 51, b: 45 }, gplRgb: { r: 177, g: 51, b: 45 } },
    { id: 'bogSwamp', label: 'Bog Swamp', category: 'Swamp Alt', color: '#6E2143', rgb: { r: 110, g: 33, b: 67 }, gplRgb: { r: 110, g: 33, b: 67 } },
    { id: 'batSwamp', label: 'Bat Swamp', category: 'Swamp Alt', color: '#382B41', rgb: { r: 56, g: 43, b: 65 }, gplRgb: { r: 56, g: 43, b: 65 } },
    { id: 'abominationSwamp', label: 'Abomination Swamp', category: 'Swamp Alt', color: '#95B17E', rgb: { r: 149, g: 177, b: 126 }, gplRgb: { r: 149, g: 177, b: 126 } },
    { id: 'bonesSwamp', label: 'Bones Swamp', category: 'Swamp Alt', color: '#F8E1B6', rgb: { r: 248, g: 225, b: 182 }, gplRgb: { r: 248, g: 225, b: 182 } },

    // --- 5. Mountain Alt-Biomes ---
    { id: 'wolfMountain', label: 'Wolf Mountain', category: 'Mountain Alt', color: '#93C7BC', rgb: { r: 147, g: 199, b: 188 }, gplRgb: { r: 147, g: 199, b: 188 } },
    { id: 'drakeMountain', label: 'Drake Mountain', category: 'Mountain Alt', color: '#5AAAC2', rgb: { r: 90, g: 170, b: 194 }, gplRgb: { r: 90, g: 170, b: 194 } },
    { id: 'fortressMountain', label: 'Fortress Mountain', category: 'Mountain Alt', color: '#B697AF', rgb: { r: 182, g: 151, b: 175 }, gplRgb: { r: 182, g: 151, b: 175 } },

    // --- 6. Plains Alt-Biomes ---
    { id: 'loxPlains', label: 'Lox Plains', category: 'Plains Alt', color: '#CC605F', rgb: { r: 204, g: 96, b: 95 }, gplRgb: { r: 204, g: 96, b: 95 } },
    { id: 'goblinPlains', label: 'Goblin Plains', category: 'Plains Alt', color: '#FF7622', rgb: { r: 255, g: 118, b: 34 }, gplRgb: { r: 255, g: 118, b: 34 } },
    { id: 'deathPlains', label: 'Death Plains', category: 'Plains Alt', color: '#671E07', rgb: { r: 103, g: 30, b: 7 }, gplRgb: { r: 103, g: 30, b: 7 } },
    { id: 'menhirPlains', label: 'Menhir Plains', category: 'Plains Alt', color: '#DDA776', rgb: { r: 221, g: 167, b: 118 }, gplRgb: { r: 221, g: 167, b: 118 } },
    { id: 'bonesPlains', label: 'Bones Plains', category: 'Plains Alt', color: '#F8E1B6', rgb: { r: 248, g: 225, b: 182 }, gplRgb: { r: 248, g: 225, b: 182 } },

    // --- 7. Mistlands Alt-Biomes ---
    { id: 'rocklessMistlands', label: 'Rockless Mistlands', category: 'Mistlands Alt', color: '#D99FE8', rgb: { r: 217, g: 159, b: 232 }, gplRgb: { r: 217, g: 159, b: 232 } },
    { id: 'treesMistlands', label: 'Trees Mistlands', category: 'Mistlands Alt', color: '#472577', rgb: { r: 71, g: 37, b: 119 }, gplRgb: { r: 71, g: 37, b: 119 } },
    { id: 'swordsMistlands', label: 'Swords Mistlands', category: 'Mistlands Alt', color: '#8A7FDB', rgb: { r: 138, g: 127, b: 219 }, gplRgb: { r: 138, g: 127, b: 219 } },
    { id: 'hareMistlands', label: 'Hare Mistlands', category: 'Mistlands Alt', color: '#D56EBB', rgb: { r: 213, g: 110, b: 187 }, gplRgb: { r: 213, g: 110, b: 187 } },
    { id: 'broodSwarmMistlands', label: 'BroodSwarm Mistlands', category: 'Mistlands Alt', color: '#8E2F8E', rgb: { r: 142, g: 47, b: 142 }, gplRgb: { r: 142, g: 47, b: 142 } },
    { id: 'bonesMistlands', label: 'Bones Mistlands', category: 'Mistlands Alt', color: '#F8E1B6', rgb: { r: 248, g: 225, b: 182 }, gplRgb: { r: 248, g: 225, b: 182 } },

    // --- 8. Multi-Biome Alt Biomes (4) — plant on several base biomes (BC 0.10 guide, alt-biome table) ---
    { id: 'mushroom', label: 'Mushroom (Meadows / Black Forest)', category: 'Multi-Biome Alt', baseBiomes: ['meadows', 'blackForest'], color: '#FF969C', rgb: { r: 255, g: 150, b: 156 }, gplRgb: { r: 255, g: 150, b: 156 } },
    { id: 'lantern', label: 'Lantern (All Land Biomes)', category: 'Multi-Biome Alt', baseBiomes: ['meadows', 'swamp', 'mountain', 'blackForest', 'plains', 'deepNorth', 'mistlands'], color: '#F2A300', rgb: { r: 242, g: 163, b: 0 }, gplRgb: { r: 242, g: 163, b: 0 } },
    { id: 'bones', label: 'Bones (Swamp / Plains / Mistlands)', category: 'Multi-Biome Alt', baseBiomes: ['swamp', 'plains', 'mistlands'], color: '#F8E1B6', rgb: { r: 248, g: 225, b: 182 }, gplRgb: { r: 248, g: 225, b: 182 } },
    { id: 'menhir', label: 'Menhir (Meadows / Plains)', category: 'Multi-Biome Alt', baseBiomes: ['meadows', 'plains'], color: '#DDA776', rgb: { r: 221, g: 167, b: 118 }, gplRgb: { r: 221, g: 167, b: 118 } },

    // --- 9. Aquatic & Thermal Waters (7) ---
    // tip: what the swatch writes into the game's files (the painter shows it as the swatch's tooltip)
    { id: 'riverFlow', label: 'River Channel', category: 'Water & Oceans', color: '#0284C7', rgb: { r: 2, g: 132, b: 199 },
      tip: 'Carves a channel to sea level; the biome map keeps the land\'s biome under it. For a real river with its own water level and flow, use the Rivers studio.' },
    { id: 'lakeBasin', label: 'Inland Lake / Tarn', category: 'Water & Oceans', color: '#0EA5E9', rgb: { r: 14, g: 165, b: 233 },
      tip: 'Digs a pit (at most 30 m deep) that fills only to sea level; the biome map keeps the land\'s biome. For a lake above sea level, use the Lake Designer.' },
    { id: 'oceanShallows', label: 'Coastal Shallows / Shoal', category: 'Water & Oceans', color: '#38BDF8', rgb: { r: 56, g: 189, b: 248 } },
    { id: 'iceOcean', label: 'Polar Ice Ocean (Deep North)', category: 'Water & Oceans', color: '#0284C7', rgb: { r: 2, g: 132, b: 199 },
      tip: 'Ocean with Deep North cold (polar water); writes coldmap.png.' },
    { id: 'packIceFloe', label: 'Glacial Pack Ice Floe', category: 'Water & Oceans', color: '#BAE6FD', rgb: { r: 186, g: 230, b: 253 },
      tip: 'Shallow ocean (-2 m) with Deep North cold, where the game\'s pack ice drifts; writes coldmap.png.' },
    { id: 'hotOcean', label: 'Boiling Hot Ocean (Ashlands)', category: 'Water & Oceans', color: '#FF4500', rgb: { r: 255, g: 69, b: 0 },
      tip: 'Ocean with Ashlands heat (boiling water); writes heatmap.png.' },
    { id: 'lavaCrust', label: 'Molten Lava Slag Crust', category: 'Water & Oceans', color: '#B91C1C', rgb: { r: 185, g: 28, b: 28 },
      tip: 'Ashlands ground at 2 m that is lava; writes lavamap.png and heatmap.png (lava only burns inside the Ashlands).' },

    // --- 10. No opinion (0.11.2): black in biomemap.png; the game's own rules decide (Expand World Data's, when it is installed) ---
    { id: 'gameDecides', label: 'Game decides (EWD)', category: 'Expand World Data', color: '#000000', rgb: { r: 24, g: 24, b: 27 }, gplRgb: { r: 0, g: 0, b: 0 },
      tip: 'Paints black into biomemap.png: no opinion. The game picks the biome there by its own rules: Expand World Data\'s expand_world.yaml when it is installed, else Valheim\'s. The preview shows what they place, hatched.' }
  ],

  getSwatch(id) {
    if (!id) return this.paintSwatches[0];
    const match = this.paintSwatches.find(s => s.id.toLowerCase() === id.toLowerCase());
    return match || this.paintSwatches[0];
  },

  /**
   * The Expand World Data biomes of the open project as swatches (category "Expand World Data", ids "ewd:<biome name, lower case>"), replacing the previous
   * ones. Each: { id, label (display name), color (preview), rgb, gplRgb (the exact colour biomemap.png gets), ewd: { name, terrain, nature, lava, missing } }.
   * Bumps `ewdVersion` so pages and caches know the list changed.
   */
  setEwdSwatches(list) {
    this.paintSwatches = this.paintSwatches.filter(s => !s.ewd);
    const at = this.paintSwatches.findIndex(s => s.id === 'gameDecides');
    const add = (Array.isArray(list) ? list : []).filter(s => s && s.id && s.ewd);
    this.paintSwatches.splice(at >= 0 ? at + 1 : this.paintSwatches.length, 0, ...add);
    this.ewdVersion = (this.ewdVersion || 0) + 1;
    this._gplCache = null;
  },

  getCategories() {
    const cats = [];
    this.paintSwatches.forEach(sw => {
      if (!cats.includes(sw.category)) cats.push(sw.category);
    });
    return cats;
  },

  // Map a Better Continents biomemap / altbiomemap pixel to a swatch id.
  // BC counts pixels within 20 RGB units of a legend colour as that colour; otherwise take the nearest.
  // Pure black (Biome: None) returns null.
  matchGplColor(r, g, b) {
    if (r < 8 && g < 8 && b < 8) return null;
    if (!this._gplCache) {
      this._gplCache = new Map();
      this._gplList = this.paintSwatches.filter(s => s.gplRgb);
    }
    const key = (r << 16) | (g << 8) | b;
    const hit = this._gplCache.get(key);
    if (hit !== undefined) return hit;
    let best = null, bestD = Infinity;
    for (const s of this._gplList) {
      const dr = s.gplRgb.r - r, dg = s.gplRgb.g - g, db = s.gplRgb.b - b;
      const d = dr * dr + dg * dg + db * db;
      if (d < bestD) { bestD = d; best = s.id; }
    }
    this._gplCache.set(key, best);
    return best;
  },

  // Helper lookup
  getBiomeColor(name) {
    if (!name) return this.biomes.meadows;
    const sw = this.paintSwatches.find(s => s.id.toLowerCase() === name.toLowerCase());
    if (sw) return sw.color;
    const key = name.toLowerCase().replace(/[^a-z]/g, '');
    if (this.biomes[key]) return this.biomes[key];
    if (this.altBiomes[key]) return this.altBiomes[key];
    if (key.includes('mushroom')) return '#FF969C';
    if (key.includes('lantern')) return '#F2A300';
    if (key.includes('bones')) return '#F8E1B6';
    if (key.includes('menhir')) return '#DDA776';
    if (key.includes('hotocean') || key.includes('boiling')) return this.ashlandsHotWater.boilingWaterTint;
    if (key.includes('iceocean') || key.includes('subzero')) return this.deepNorthWater.glacialCyanSheen;
    if (key.includes('river')) return this.rivers.lineFlow;
    if (key.includes('lake')) return this.lakes.basinSurface;
    if (key.includes('ashland')) return this.biomes.ashlands;
    if (key.includes('deepnorth') || key.includes('polar')) return this.biomes.deepNorth;
    if (key.includes('mountain') || key.includes('alpine')) return this.biomes.mountain;
    if (key.includes('swamp') || key.includes('bog')) return this.biomes.swamp;
    if (key.includes('forest') || key.includes('pine')) return this.biomes.blackForest;
    if (key.includes('plains') || key.includes('steppe')) return this.biomes.plains;
    return this.biomes.meadows;
  }
};


// =====================================================================================================================================
// 13. Alt biomes (contract ADDENDUM 4, ALTBIOMES-DESIGN section 7). ONE table: the 32 alt biomes of Valheim 1.0.17 in the game's list order, with the
//     file colour of each (the same colours as AltBiomePalette.cs, BetterContinents.gpl and BC10's palette.json), the base biomes it plants on, and the
//     game's own placement rules (count, chance, minimum distance, region edge window). A pixel of `biomemap.png` in one of these colours is TWO things:
//     the BASE biome of its (first) parent AND an alt biome to plant. classifyPixel mirrors BetterWorlds.Lands BiomeMapData.ClassifyPixel exactly
//     (shared vectors: tools/alt_palette_vectors.json).
// =====================================================================================================================================
const ALT_TOLERANCE = 20;                                         // pixels within this RGB distance of an alt colour count as it (AltBiomePalette.Tolerance)
const BASE_IDS = ['meadows', 'blackForest', 'swamp', 'mountain', 'plains', 'mistlands', 'ashlands', 'deepNorth', 'ocean'];   // BiomeMapData.Id 1..9
const BASE_RGB = [[0, 255, 0], [0, 127, 0], [127, 127, 0], [255, 255, 255], [255, 255, 0], [127, 127, 127], [255, 0, 0], [0, 255, 255], [0, 0, 255]];
const BIOME_BIT = { meadows: 1, swamp: 2, mountain: 4, blackForest: 8, plains: 16, ashlands: 32, deepNorth: 64, ocean: 256, mistlands: 512 };   // Heightmap.Biome flags
const GAME_BIOME_NAME = { meadows: 'Meadows', blackForest: 'BlackForest', swamp: 'Swamp', mountain: 'Mountain', plains: 'Plains', mistlands: 'Mistlands', ashlands: 'AshLands', deepNorth: 'DeepNorth', ocean: 'Ocean' };
const LEGEND_BIOME_ORDER = ['meadows', 'blackForest', 'swamp', 'mountain', 'plains', 'mistlands', 'ashlands', 'deepNorth', 'ocean'];
const FAMILY_CATEGORY = { meadows: 'Meadows Alt', blackForest: 'Black Forest Alt', swamp: 'Swamp Alt', mountain: 'Mountain Alt', plains: 'Plains Alt', mistlands: 'Mistlands Alt' };
// [altIndex, id, name, hex, parents (m_biome order), count min, count max, chance, min distance (m), region edge min, region edge max (cells), incompatible (names)]
const ALT_ROWS = [
    [0, 'mushroom', 'Mushroom', 'FF969C', ['meadows', 'blackForest'], 1, 3, 0.2, 500, 66, 198, []],
    [1, 'lantern', 'Lantern', 'F2A300', ['meadows', 'swamp', 'mountain', 'blackForest', 'plains', 'deepNorth', 'mistlands'], 3, 5, 0.2, 500, 66, 198, []],
    [2, 'bones', 'Bones', 'F8E1B6', ['swamp', 'plains', 'mistlands'], 1, 3, 0.2, 2000, 66, 198, []],
    [3, 'menhir', 'Menhir', 'DDA776', ['meadows', 'plains'], 1, 3, 0.2, 750, 33, 198, ['Birch Meadows']],
    [4, 'darkMeadows', 'Dark Meadows', '2D4613', ['meadows'], 2, 5, 0.5, 1900, 66, 298, []],
    [5, 'peacefulMeadows', 'Peaceful Meadows', 'ADFFDA', ['meadows'], 1, 2, 0.2, 1000, 99, 298, ['Bones', 'Dark Meadows']],
    [6, 'dandelionMeadows', 'Dandelion Meadows', 'E5C54B', ['meadows'], 1, 3, 0.2, 500, 66, 198, []],
    [7, 'raspberryMeadows', 'Raspberry Meadows', 'C2185B', ['meadows'], 1, 3, 0.2, 500, 66, 198, []],
    [8, 'smalltreeMeadows', 'Smalltree Meadows', '6EC03D', ['meadows'], 1, 3, 0.2, 500, 33, 198, []],
    [9, 'birchMeadows', 'Birch Meadows', 'CCFFAC', ['meadows'], 1, 3, 0.2, 500, 66, 198, []],
    [10, 'trollBlackForest', 'Troll Black Forest', '2C7B76', ['blackForest'], 1, 3, 0.2, 750, 66, 198, []],
    [11, 'rootBlackForest', 'Root Black Forest', '6F5E32', ['blackForest'], 1, 4, 0.2, 2000, 99, 298, ['Rock Black Forest', 'Kalhygge Black Forest']],
    [12, 'ruinBlackForest', 'Ruin Black Forest', '9D6C4B', ['blackForest'], 1, 5, 0.2, 500, 33, 198, []],
    [13, 'rockBlackForest', 'Rock Black Forest', '5A5264', ['blackForest'], 1, 5, 0.2, 750, 33, 198, ['Pinetree Black Forest', 'Root Black Forest']],
    [14, 'pinetreeBlackForest', 'Pinetree Black Forest', '004754', ['blackForest'], 1, 5, 0.2, 750, 33, 198, ['Rock Black Forest']],
    [15, 'blueberryBlackForest', 'Blueberry Black Forest', '4A5CB6', ['blackForest'], 1, 5, 0.2, 500, 33, 198, []],
    [16, 'hutSwamp', 'Hut Swamp', 'B1332D', ['swamp'], 1, 3, 0.2, 1500, 33, 198, ['Bog Swamp']],
    [17, 'bogSwamp', 'Bog Swamp', '6E2143', ['swamp'], 1, 5, 0.2, 1500, 33, 144, []],
    [18, 'batSwamp', 'Bat Swamp', '382B41', ['swamp'], 1, 3, 0.2, 2000, 33, 144, []],
    [19, 'abominationSwamp', 'Abomination Swamp', '95B17E', ['swamp'], 1, 3, 0.2, 2000, 66, 144, []],
    [20, 'wolfMountain', 'Wolf Mountain', '93C7BC', ['mountain'], 1, 5, 0.2, 2000, 199, 298, ['Drake Mountain', 'Fortress Mountain']],
    [21, 'drakeMountain', 'Drake Mountain', '5AAAC2', ['mountain'], 1, 3, 0.2, 2000, 199, 298, ['Wolf Mountain', 'Fortress Mountain']],
    [22, 'fortressMountain', 'Fortress Mountain', 'B697AF', ['mountain'], 1, 2, 0.2, 2000, 199, 298, ['Wolf Mountain', 'Drake Mountain']],
    [23, 'loxPlains', 'Lox Plains', 'CC605F', ['plains'], 0, 1, 0.2, 2000, 99, 298, ['Goblin Plains', 'Death Plains']],
    [24, 'goblinPlains', 'Goblin Plains', 'FF7622', ['plains'], 0, 2, 0.2, 2000, 66, 198, ['Lox Plains', 'Death Plains']],
    [25, 'deathPlains', 'Death Plains', '671E07', ['plains'], 0, 1, 0.2, 1000, 99, 298, ['Lox Plains', 'Goblin Plains']],
    [26, 'kalhyggeBlackForest', 'Kalhygge Black Forest', 'A9AE34', ['blackForest'], 1, 2, 0.2, 500, 20, 79, ['Root Black Forest']],
    [27, 'rocklessMistlands', 'Rockless Mistlands', 'D99FE8', ['mistlands'], 2, 5, 0.2, 2000, 99, 598, []],
    [28, 'treesMistlands', 'Trees Mistlands', '472577', ['mistlands'], 1, 5, 0.2, 2000, 59, 298, []],
    [29, 'swordsMistlands', 'Swords Mistlands', '8A7FDB', ['mistlands'], 1, 3, 0.2, 2000, 59, 198, []],
    [30, 'hareMistlands', 'Hare Mistlands', 'D56EBB', ['mistlands'], 1, 3, 0.2, 2000, 59, 198, []],
    [31, 'broodSwarmMistlands', 'BroodSwarm Mistlands', '8E2F8E', ['mistlands'], 1, 3, 0.2, 2000, 59, 198, []],
];
const altList = ALT_ROWS.map(r => {
  const parents = r[4].slice();
  const first = parents.slice().sort((a, b) => BIOME_BIT[a] - BIOME_BIT[b])[0];          // the lowest Heightmap.Biome bit = the base biome biomemap.png gives its pixels
  const rgb = { r: parseInt(r[3].slice(0, 2), 16), g: parseInt(r[3].slice(2, 4), 16), b: parseInt(r[3].slice(4, 6), 16) };
  return {
    altIndex: r[0], id: r[1], name: r[2], label: r[2], hex: r[3], color: '#' + r[3], rgb, rgbInt: (rgb.r << 16) | (rgb.g << 8) | rgb.b,
    parents, firstParent: first, multi: parents.length > 1, category: parents.length > 1 ? 'Multi-Biome Alt' : FAMILY_CATEGORY[first],
    game: { min: r[5], max: r[6], chance: r[7], minDist: r[8], edge: [r[9], r[10]] }, incompatible: r[11]
  };
});
const altById = {}, altByName = {}, altByRgb = new Map();
altList.forEach(a => { altById[a.id] = a; altByName[a.name.toLowerCase()] = a; altByRgb.set(a.rgbInt, a); });
WorldPalette.ALT_TOLERANCE = ALT_TOLERANCE;
WorldPalette.altSwatches = altList;                             // the 32 canonical alt biomes (not the per-parent UI shortcuts of paintSwatches)
WorldPalette.baseIds = BASE_IDS;
WorldPalette.getAlt = (idOrName) => altById[idOrName] || altByName[String(idOrName || '').toLowerCase()] || null;
WorldPalette.gameBiomeName = (base) => GAME_BIOME_NAME[base] || null;

// The per-parent shortcuts of paintSwatches carry { alt, base }: the stroke keeps the swatch id, so the Studio knows the parent a Mushroom was painted on.
const SHORTCUTS = { mushroomMeadows: ['mushroom', 'meadows'], mushroomForest: ['mushroom', 'blackForest'], bonesSwamp: ['bones', 'swamp'], bonesPlains: ['bones', 'plains'], bonesMistlands: ['bones', 'mistlands'], menhirMeadows: ['menhir', 'meadows'], menhirPlains: ['menhir', 'plains'] };
WorldPalette.paintSwatches.forEach(sw => {
  if (SHORTCUTS[sw.id]) { sw.alt = SHORTCUTS[sw.id][0]; sw.base = SHORTCUTS[sw.id][1]; }
  else if (altById[sw.id]) { sw.alt = sw.id; sw.base = altById[sw.id].multi ? null : altById[sw.id].firstParent; }      // single-parent alts and the four generic multi-biome entries
});

/**
 * One pixel of biomemap.png as the game reads it: { base, alt }. base = a base biome id or null (black: the game's own biome decides); alt = a canonical alt id or null.
 * Mirrors BiomeMapData.ClassifyPixel: black (all channels < 8); an exact base colour; an exact alt colour (base = its first parent); else the alt colour within 20 RGB
 * units if it is at least as close as the nearest base colour; else the nearest of the nine base colours (the first on a tie).
 */
WorldPalette.classifyPixel = function (r, g, b) {
  r = r | 0; g = g | 0; b = b | 0;
  if (r < 8 && g < 8 && b < 8) return { base: null, alt: null };
  for (let i = 0; i < 9; i++) { const c = BASE_RGB[i]; if (c[0] === r && c[1] === g && c[2] === b) return { base: BASE_IDS[i], alt: null }; }
  const exact = altByRgb.get(((r & 255) << 16) | ((g & 255) << 8) | (b & 255));
  if (exact) return { base: exact.firstParent, alt: exact.id };
  let best = 0, bestD = Infinity;
  for (let i = 0; i < 9; i++) { const c = BASE_RGB[i], dr = c[0] - r, dg = c[1] - g, db = c[2] - b, d = dr * dr + dg * dg + db * db; if (d < bestD) { bestD = d; best = i; } }
  let near = null, altD = Infinity;
  for (const a of altList) { const dr = a.rgb.r - r, dg = a.rgb.g - g, db = a.rgb.b - b, d = dr * dr + dg * dg + db * db; if (d < altD) { altD = d; near = a; } }
  if (near && altD <= ALT_TOLERANCE * ALT_TOLERANCE && altD <= bestD) return { base: near.firstParent, alt: near.id };
  return { base: BASE_IDS[best], alt: null };
};

/** The paint swatch id that stands for a classified pixel (base biome, single-parent alt, or the per-parent shortcut of a multi-biome alt). null for black. */
WorldPalette.swatchFor = function (base, alt) {
  if (alt) {
    const a = altById[alt];
    if (!a) return base || null;
    if (!a.multi) return a.id;
    const hit = WorldPalette.paintSwatches.find(s => s.alt === a.id && s.base === (base || a.firstParent));
    return hit ? hit.id : a.id;
  }
  return base || null;
};

// Map a Better Continents biomemap / altbiomemap pixel to a swatch id (the importer's entry point). Pure black (Biome: None) returns null.
WorldPalette.matchGplColor = function (r, g, b) {
  if (r < 8 && g < 8 && b < 8) return null;
  if (!this._gplCache) this._gplCache = new Map();
  const key = (r << 16) | (g << 8) | b;
  const hit = this._gplCache.get(key);
  if (hit !== undefined) return hit;
  const c = this.classifyPixel(r, g, b), id = this.swatchFor(c.base, c.alt);
  this._gplCache.set(key, id);
  return id;
};

/** The legend that goes with an alt-biome map that has none: byte for byte Better Continents' palettes/altbiomemap.txt (= AltBiomePalette.DefaultLegend, '\n' line ends). */
WorldPalette.altLegendText = function () {
  const out = [];
  const L = (s) => out.push(s === undefined ? '' : s);
  L('# Better Continents alt-biome legend. The image beside this file plants Valheim 1.0 alt biomes,');
  L('# the same way biomemap.png plants base biomes. One line per planted colour:');
  L('#');
  L('#   <alt biome>[ + <alt biome> ...]: <colour>      plant these alt biomes where the image has this colour');
  L('#   <alt biome>[ + <alt biome> ...]: at <x>, <z>   plant them on the whole region at world position x, z (metres)');
  L('#   none: <colour>                                 a plain region: no alt biome, and no random one either');
  L('#');
  L('# Colours are RRGGBB, #RRGGBB or r,g,b. Pixels within 20 RGB units of a listed colour count as it.');
  L('# Black (000000) and transparent pixels are unplanted: the game\'s own placement decides there.');
  L('# A colour only takes over the base biomes its alt biomes belong to, so painting past a biome edge is');
  L('# harmless: Dark Meadows painted across a meadow and its beach only changes the meadow.');
  L('# Stack alt biomes on one region with +, or by listing the same colour on several lines.');
  L('# Names are the game\'s internal names, case-insensitive (bc_altbiomes names lists them in game).');
  L('#   *      wildcard, plants EVERY matching alt biome that fits the land, e.g. *Mistlands');
  L('#   !Name  force an alt biome the game would refuse here (disabled, wrong base biome, incompatible)');
  L('# Planted regions ignore the game\'s size, distance, height, position and neighbour rules, and count');
  L('# toward the game\'s per-alt-biome maximum when it places the rest at random.');
  L('#');
  L('# Examples (remove the leading # to use them):');
  L('# Dark Meadows + Lantern: 0080C0');
  L('# none: C030F0');
  L('# Troll Black Forest: at 2750, -1210');
  L('#');
  L('# Default palette, one colour per vanilla alt biome (the comment is the land it plants on):');
  const width = Math.max(...altList.map(a => a.name.length + 8));
  for (const a of altList) {
    const list = LEGEND_BIOME_ORDER.filter(b => a.parents.includes(b)).map(b => GAME_BIOME_NAME[b]).join(', ');
    L((a.name + ': ' + a.hex).padEnd(width) + ' # ' + list);
  }
  return out.join('\n') + '\n';
};

function hexToRgb(h) { h = String(h).replace('#', ''); return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)]; }
const toHex = (c) => '#' + c.map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0')).join('').toUpperCase();
/**
 * The colour the Studio's maps draw an alt swatch in: the BASE biome's colour with the alt colour blended in at 55 %, so a patch reads as "this biome, variant X".
 * The swatch chip and the legend show the exact file colour (swatch.color). A base swatch returns its own colour.
 */
WorldPalette.previewColor = function (swatchOrId) {
  const sw = typeof swatchOrId === 'string' ? this.getSwatch(swatchOrId) : swatchOrId;
  if (!sw) return this.biomes.meadows;
  const alt = sw.alt ? altById[sw.alt] : null;
  if (!alt) return sw.color;
  const base = sw.base || alt.firstParent;
  const bc = hexToRgb(this.biomes[base] || this.biomes.meadows), ac = [alt.rgb.r, alt.rgb.g, alt.rgb.b];
  return toHex(bc.map((v, i) => v * 0.45 + ac[i] * 0.55));
};

/** Plain-text tooltip of an alt biome: where it plants, what it does to the base biome, the game's own placement numbers and the quota sentence. */
WorldPalette.describeAlt = function (idOrSwatch, opts) {
  const sw = typeof idOrSwatch === 'object' ? idOrSwatch : null;
  const a = altById[sw ? sw.alt : idOrSwatch] || null;
  if (!a) return '';
  const names = a.parents.map(p => GAME_BIOME_NAME[p]);
  const baseNote = a.multi
    ? `A colour cannot say which base biome it sits on: the base biome is chosen when you paint (${sw && sw.base ? GAME_BIOME_NAME[sw.base] : 'the land under the stroke if it is one of its parents, else ' + GAME_BIOME_NAME[a.firstParent]}) and the alt colour goes into altbiomemap.png.`
    : `Also sets the base biome to ${GAME_BIOME_NAME[a.firstParent]} (biomemap.png carries both).`;
  const g = a.game;
  const kmScale = opts && opts.layoutRatio && opts.layoutRatio !== 1 ? ` At this world size the random rules scale by x${(+opts.layoutRatio.toFixed(3))}.` : '';
  return `${a.name} (${a.hex}): plants on ${names.join(', ')}. ${baseNote}\n` +
    `The game places ${g.min === g.max ? g.min : g.min + '-' + g.max} per world on its own (chance ${Math.round(g.chance * 100)}%, at least ${g.minDist.toLocaleString('en-US')} m from the centre, region ${g.edge[0]}-${g.edge[1]} cells wide).` +
    (a.incompatible.length ? ` Not next to: ${a.incompatible.join(', ')}.` : '') + kmScale + '\n' +
    `Planted regions count toward the game's minimum and maximum: plant one and the game may still add some at random (Mode "Random"; "PlantedOnly" keeps exactly what you paint).`;
};

if (typeof module !== 'undefined' && module.exports) {
  module.exports = WorldPalette;
}
})(typeof window !== 'undefined' ? window : globalThis);
