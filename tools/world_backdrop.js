/**
 * BetterWorlds v0.11.3 — Universal World Backdrop, Shared Project Store & Interactive Canvas Editor
 * Provides:
 *  1. Synchronized WorldState & ProjectStore (mountains, lakes, routes, towns, locations, layers, oceans, weather, vegetation, spawns)
 *     with raster-aware undo/redo, quota-error reporting and schema migration.
 *  2. A cached TerrainGenerator. The base terrain is a FLOAT elevation raster (bilinear, same sampling as the game's
 *     HeightmapImageSampler) or the procedural preview; mountain spines / lake basins / layers / paint strokes sit on top.
 *  3. Universal CanvasEditor with Select/Move (V), Draw/Add (A), Freehand Lasso (L), Box Marquee (M),
 *     Cut (Ctrl+X), Copy (Ctrl+C), Paste (Ctrl+V), Delete (Del), Rotate (R) and Undo/Redo (Ctrl+Z / Ctrl+Y).
 *  4. GameExport: builds the exact files the game reads (heightmap.png 16-bit + heightmap.cfg, biomemap.png, and the
 *     canonical module JSON files) from the studio project.
 *
 * DATUM: inside the studio every elevation is "metres above sea" (sea = 0). The game uses absolute world Y with sea = 30.
 * GameExport adds SEA_Y (30) on export; imports subtract it. Never write studio-datum numbers into a game file directly.
 */

(function (root, factory) {
  if (typeof define === 'function' && define.amd) {
    define(['palette'], factory);
  } else if (typeof module === 'object' && module.exports) {
    module.exports = factory(require('./palette'));
  } else {
    root.BetterWorldsEngine = factory(root.WorldPalette);
  }
})(typeof self !== 'undefined' ? self : this, function (WorldPalette) {
  'use strict';

  const VERSION = '0.11.3';
  const SEA_Y = 30;                       // Valheim sea surface (absolute world Y)
  const SCHEMA_VERSION = 2;               // ProjectStore schema (migrations in migrateProject)
  const STORAGE_KEY = 'BetterWorlds_GlobalState';
  const PROJECT_KEY = 'BetterWorlds_ProjectStore_v102';
  const CLIPBOARD_KEY = 'BetterWorlds_Clipboard_v102';
  const TAB_ID = 'tab_' + Math.random().toString(36).slice(2, 10) + Date.now().toString(36);

  const GameDatum = {
    SEA_Y,
    toGameY: (studioY) => Number(studioY) + SEA_Y,
    fromGameY: (gameY) => Number(gameY) - SEA_Y
  };

  // --- World size (contract ADDENDUM 3): the radius and edge are set when a world is created and live in world.json ---
  const WORLD_RADIUS_MIN = 2000, WORLD_RADIUS_MAX = 100000, WORLD_RADIUS_VANILLA = 10000;   // A3.1 clamps (metres)
  const EDGE_SIZE_MIN = 50, EDGE_SIZE_MAX = 2000, EDGE_SIZE_DEFAULT = 500;                   // A3.1 clamps (metres)
  const WORLD_LAYOUTS = ['scaled', 'vanilla'];
  const WORLD_SIZE_PRESETS = [                         // the quick-pick radii (hub pills, pop-over, New World, shared toolbar)
    { radius: 10000, short: '10 km', name: 'Vanilla', long: '10,000 m radius (20 km wide - Standard Valheim)' },
    { radius: 16350, short: '16.35 km', name: 'Medium', long: '16,350 m radius (32.7 km wide)' },
    { radius: 24500, short: '24.5 km', name: 'Large', long: '24,500 m radius (49 km wide)' },
    { radius: 32764, short: '32.7 km', name: 'Epic', long: '32,764 m radius (65.5 km wide)' },
    { radius: 65000, short: '65 km', name: 'Huge', long: '65,000 m radius (130 km wide)' },
    { radius: 100000, short: '100 km', name: 'Maximum', long: '100,000 m radius (200 km wide - the maximum)' }
  ];
  const SECTOR_RING_VANILLA_M = 16350, SECTOR_RING_WIDE_M = 65536;   // where the game's 512 x 512 sectors end; the zones -1024..1023 limit (64 m zones)
  /** A finite number clamped to [lo, hi]; anything else falls back to `dflt` (the same rule the game applies to world.json). */
  function clampTo(v, lo, hi, dflt) {
    // like the game's reader: null, "", true / false and anything that is not a number are "not a number" -> the default (Number(null) would be 0)
    if (v === null || v === undefined || typeof v === 'boolean' || (typeof v === 'string' && v.trim() === '')) return dflt;
    const n = Number(v);
    if (!Number.isFinite(n)) return dflt;
    return Math.min(hi, Math.max(lo, n));
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 0B. Studio diagnostics: a performance trail for "world building got laggy, then locked up" reports. Browser
  // only (the Node test harness requires this file too, so everything here is guarded). Logs go to the console
  // AND, best-effort, to the launcher's /api/log (betterworlds.py appends them to a file on disk): a log line sent
  // right BEFORE a heavy synchronous operation starts survives even if that operation then hangs the tab, which is
  // the only way to see what was running just before a lockup. keepalive lets the request outlive a page teardown.
  // ---------------------------------------------------------------------------------------------------------------
  const BW_HAS_WINDOW = typeof window !== 'undefined';
  const BW_HAS_FETCH = typeof fetch === 'function';
  const BW_HAS_PERF = typeof performance !== 'undefined' && typeof performance.now === 'function';
  const bwNow = () => (BW_HAS_PERF ? performance.now() : Date.now());

  const StudioDiag = {
    _seq: 0, _lastHeartbeat: 0, _lastHitchLog: 0, _hitchesSinceHeartbeat: 0, _worstFrameSinceHeartbeat: 0,
    _rafHandle: null, _snapshotFn: null,

    /** One structured log line. `data` is a plain object of extra fields (byte sizes, durations, dimensions, ...). */
    mark(level, event, data) {
      const line = Object.assign({ t: Date.now(), seq: ++this._seq, level, event,
        page: BW_HAS_WINDOW ? String(location.pathname).split('/').pop() || 'index.html' : 'node' }, data || {});
      try { (level === 'error' ? console.error : level === 'warn' ? console.warn : console.log)('[BWStudio]', event, data || ''); } catch (e) { /* ignore */ }
      if (!BW_HAS_WINDOW || !BW_HAS_FETCH) return;
      try {
        fetch('/api/log', {
          method: 'POST', keepalive: true,
          headers: { 'Content-Type': 'application/json', 'X-BetterWorlds-Launcher': '1' },
          body: JSON.stringify(line)
        }).catch(() => {});
      } catch (e) { /* a page about to unload, or fetch unavailable: the console line above is what we keep */ }
    },

    /** Runs `fn` (sync), logging before it starts and how long it took after - the "before" line is what a hang leaves behind. */
    timeSync(event, data, fn) {
      this.mark('info', event + '.start', data);
      const t0 = bwNow();
      try { return fn(); }
      finally {
        const ms = Math.round(bwNow() - t0);
        this.mark(ms > 1000 ? 'warn' : 'info', event + '.done', Object.assign({}, data, { ms }));
      }
    },

    /** Lets a piece that knows about undo-stack / raster memory contribute counters to every hitch/heartbeat line. */
    configureSnapshot(fn) { this._snapshotFn = fn; },
    _snapshot() { try { return this._snapshotFn ? this._snapshotFn() : {}; } catch (e) { return {}; } },

    /** Frame-hitch + heartbeat watchdog (requestAnimationFrame-based). No-op outside a browser, and only ever started once. */
    startWatchdog() {
      if (!BW_HAS_WINDOW || typeof requestAnimationFrame !== 'function' || this._rafHandle) return;
      const HITCH_MS = 300, HITCH_COOLDOWN_MS = 3000, HEARTBEAT_MS = 15000;
      let last = bwNow();
      const tick = () => {
        const now = bwNow();
        const dt = now - last;
        last = now;
        if (dt > this._worstFrameSinceHeartbeat) this._worstFrameSinceHeartbeat = dt;
        if (dt >= HITCH_MS) {
          this._hitchesSinceHeartbeat++;
          if (now - this._lastHitchLog >= HITCH_COOLDOWN_MS) {
            this._lastHitchLog = now;
            this.mark('warn', 'frame.hitch', Object.assign({ ms: Math.round(dt) }, this._snapshot()));
          }
        }
        if (now - this._lastHeartbeat >= HEARTBEAT_MS) {
          this._lastHeartbeat = now;
          const mem = (BW_HAS_PERF && performance.memory)
            ? { usedMb: Math.round(performance.memory.usedJSHeapSize / 1048576), limitMb: Math.round(performance.memory.jsHeapSizeLimit / 1048576) }
            : null;
          this.mark('info', 'heartbeat', Object.assign({ hitches: this._hitchesSinceHeartbeat, worstMs: Math.round(this._worstFrameSinceHeartbeat), mem }, this._snapshot()));
          this._hitchesSinceHeartbeat = 0;
          this._worstFrameSinceHeartbeat = 0;
        }
        this._rafHandle = requestAnimationFrame(tick);
      };
      this._rafHandle = requestAnimationFrame(tick);
      try {
        window.addEventListener('error', (e) => this.mark('error', 'window.error', { message: String((e && e.message) || e), stack: e && e.error && e.error.stack ? String(e.error.stack).slice(0, 2000) : undefined }));
        window.addEventListener('unhandledrejection', (e) => this.mark('error', 'unhandledrejection', { reason: String(e && e.reason && e.reason.message || e && e.reason) }));
      } catch (e) { /* ignore */ }
    }
  };

  // --- alt biomes (contract ADDENDUM 4, ALTBIOMES-DESIGN 3.2): the options file altbiomes.json. Field names are the C# DTO names, one casing only. ---
  const ALT_MODES = ['Random', 'PlantedOnly', 'Off'];
  const ALT_OPTION_KEYS = ['Mode', 'Grid', 'FixedSeed', 'ChanceMultiplier', 'AmountMultiplier', 'AmountScale', 'RegionSizeScale', 'DistanceScale', 'MinSectorThickness', 'MeanSectorHeight', 'FixNeighbourCheck', 'Overrides'];
  function altOptionDefaults() {
    return { Mode: 'Random', FixedSeed: null, ChanceMultiplier: 1, AmountMultiplier: 1, AmountScale: 'none', RegionSizeScale: null, DistanceScale: null,
      MinSectorThickness: 0, MeanSectorHeight: false, FixNeighbourCheck: false, Overrides: {} };
  }
  /** Case-insensitive member read (these files are read case-insensitively; writers use exactly one casing). */
  function altGet(o, name) {
    if (!o || typeof o !== 'object') return undefined;
    const ln = name.toLowerCase();
    for (const k of Object.keys(o)) if (k.toLowerCase() === ln) return o[k];
    return undefined;
  }
  /** Any input -> a complete, clamped options object in the file's key order (ranges of the design's table; unknown keys dropped). */
  function normalizeAltOptions(o) {
    const d = altOptionDefaults();
    if (!o || typeof o !== 'object' || Array.isArray(o)) return d;
    const num = (v) => (typeof v === 'number' && Number.isFinite(v)) ? v : (typeof v === 'string' && v.trim() !== '' && Number.isFinite(Number(v)) ? Number(v) : null);
    const out = {};
    const mode = String(altGet(o, 'Mode') == null ? '' : altGet(o, 'Mode')).trim().toLowerCase();
    out.Mode = ALT_MODES.find(m => m.toLowerCase() === mode) || d.Mode;
    // Grid (0.11.2, BC10's names): kept only when the options say it, so a file without it stays without it (the game's AltBiomeOptions.Grid)
    const grid = String(altGet(o, 'Grid') == null ? '' : altGet(o, 'Grid')).trim().toLowerCase();
    if (grid === 'worldedge') out.Grid = 'WorldEdge';
    else if (grid === 'vanilla') out.Grid = 'Vanilla';
    const seed = altGet(o, 'FixedSeed');
    out.FixedSeed = (typeof seed === 'number' && Number.isFinite(seed)) ? seed : (typeof seed === 'string' && seed.trim() !== '' ? seed.trim() : null);
    const cm = num(altGet(o, 'ChanceMultiplier')), am = num(altGet(o, 'AmountMultiplier'));
    out.ChanceMultiplier = cm === null ? d.ChanceMultiplier : Math.min(10, Math.max(0, cm));
    out.AmountMultiplier = am === null ? d.AmountMultiplier : Math.min(10, Math.max(0, am));
    out.AmountScale = String(altGet(o, 'AmountScale') == null ? '' : altGet(o, 'AmountScale')).trim().toLowerCase() === 'area' ? 'area' : 'none';
    const rs = num(altGet(o, 'RegionSizeScale')), ds = num(altGet(o, 'DistanceScale')), mt = num(altGet(o, 'MinSectorThickness'));
    out.RegionSizeScale = rs === null ? null : Math.min(50, Math.max(0.1, rs));
    out.DistanceScale = ds === null ? null : Math.min(10, Math.max(0, ds));
    out.MinSectorThickness = mt === null ? d.MinSectorThickness : Math.min(20, Math.max(0, mt));
    out.MeanSectorHeight = altGet(o, 'MeanSectorHeight') === true;
    out.FixNeighbourCheck = altGet(o, 'FixNeighbourCheck') === true;
    const ov = altGet(o, 'Overrides');
    out.Overrides = {};
    if (ov && typeof ov === 'object' && !Array.isArray(ov)) {
      Object.keys(ov).forEach(k => { const v = ov[k]; if (k.trim() && ((v && typeof v === 'object' && !Array.isArray(v)) || typeof v === 'string')) out.Overrides[k] = JSON.parse(JSON.stringify(v)); });
    }
    return out;
  }
  const clampWorldRadius = (v) => clampTo(v, WORLD_RADIUS_MIN, WORLD_RADIUS_MAX, WORLD_RADIUS_VANILLA);
  const clampEdgeSize = (v) => clampTo(v, EDGE_SIZE_MIN, EDGE_SIZE_MAX, EDGE_SIZE_DEFAULT);
  /** The layout ratio the game uses (LayoutRatio): WorldRadius / 10000 for the "scaled" layout, 1 for "vanilla". */
  function layoutRatio(state) {
    const st = state || {};
    if (st.worldLayout === 'vanilla') return 1;
    return Math.fround(clampWorldRadius(st.worldSize)) / WORLD_RADIUS_VANILLA;      // WorldRadius is a float in the game; the ratio is a double
  }
  /**
   * The numbers the game's layout transpilers write for a world (Geometry-Layout's LayoutValues, contract A3.5): Valheim's biome bands, the Ashlands
   * and Deep North rings and the alt-biome grid / minimap at the world's size. f(v) = (float)(v * r), d(v) = v * r with r = the layout ratio.
   * The wobble (100 m), the 400 m ring gaps and the 300 m Ashlands heat gradient are never scaled. Memoised: the preview asks per pixel.
   */
  let _lvKey = '', _lvVal = null;
  function layoutValues(state) {
    const st = state || {};
    const R = clampWorldRadius(st.worldSize), E = clampEdgeSize(st.edgeSize), layout = st.worldLayout === 'vanilla' ? 'vanilla' : 'scaled';
    const key = R + '|' + E + '|' + layout;
    if (key === _lvKey) return _lvVal;
    const r = layout === 'vanilla' ? 1 : Math.fround(R) / WORLD_RADIUS_VANILLA, f = (v) => Math.fround(v * r), d = (v) => v * r;
    const total = Math.fround(R) + Math.fround(E);
    const half = 1024 * total / 10500;
    const patched = layout === 'scaled' && !(R === WORLD_RADIUS_VANILLA && E === EDGE_SIZE_DEFAULT);   // the layout group is off for vanilla's own size and for Layout "vanilla"
    const wide = patched && half > 4096;                                              // past 8192 points a side the grid's points grow instead
    const gridSize = patched ? (wide ? 8192 : 2 * Math.ceil(half)) : 2048;
    const gridPixel = patched ? (wide ? Math.fround(12 * half / 4096) : 12) : 12;
    _lvKey = key;
    _lvVal = {
      ratio: r, worldRadius: R, edgeSize: E, totalRadius: total, layout,
      swampMin: f(2000), swampMax: Math.fround(6000 * Math.fround(r)), swampMaxOldWorlds: Math.fround(8000 * Math.fround(r)),
      mistlandsMin: d(6000), mistlandsMax: f(10000), plainsMin: d(3000), plainsMax: f(8000),
      blackForestPatchMin: d(600), blackForestPatchMax: f(6000), blackForestAllMin: d(5000),
      ashlandsYOffset: f(-4000), ashlandsMinDistance: f(12000), deepNorthYOffset: d(4000), deepNorthMinDistance: d(12000), deepNorthGapYOffset: f(4000),
      lakeAndStreamAndLocationRadius: layout === 'vanilla' ? WORLD_RADIUS_VANILLA : Math.fround(R),
      gridSize, gridPixel, gridHalf: gridSize / 2, gridHalfPixel: gridPixel / 2, gridEdgeRadiusSqr: Math.fround(total * total),
      minimapFactor: patched ? Math.fround(total / 10500) : 1
    };
    return _lvVal;
  }
  /** Brushes, zoom limits and similar UI lengths grow with the world but never shrink below their 10 km values. */
  const sizeUiScale = (state) => Math.max(1, clampWorldRadius(state && state.worldSize) / WORLD_RADIUS_VANILLA);

  /**
   * How much of the world's disc the game's own Ashlands and Deep North rings take at this size and layout (0..1 each; sampled on a 96 x 96 grid).
   * Vanilla's 10 km world: about 0.09 Ashlands and 0.09 Deep North. With the "vanilla" layout the rings stay at Valheim's 12 km whatever the radius, so on
   * a big world they swallow the outer world (a 16.35 km world: ~46 % Ashlands; 32.7 km: ~87 %), which is the game's behaviour and easy to miss.
   */
  function polarCoverage(state) {
    const st = state || {};
    const R = clampWorldRadius(st.worldSize), k = layoutRatio(st), N = 96;
    const wa = (x, z) => Math.fround(Math.sin(Math.fround(Math.atan2(x, z)) * 20));
    let n = 0, ash = 0, north = 0;
    for (let i = 0; i < N; i++) for (let j = 0; j < N; j++) {
      const x = ((i + 0.5) / N - 0.5) * 2 * R, z = ((j + 0.5) / N - 0.5) * 2 * R;
      if (x * x + z * z > R * R) continue;
      n++;
      const za = z + Math.fround(-4000 * k), zn = z + 4000 * k;
      const inAsh = Math.sqrt(x * x + za * za) > Math.fround(12000 * k) + wa(x, z) * 100;
      if (inAsh) ash++;
      else if (Math.sqrt(x * x + zn * zn) > 12000 * k + wa(x, z) * 100) north++;
    }
    return { ashlands: n ? ash / n : 0, deepNorth: n ? north / n : 0 };
  }

  /** A warning for a world whose layout leaves the game's rings at Valheim's 12 km on a bigger world (null when there is nothing to say). */
  function layoutWarning(state) {
    const st = state || {};
    if (st.worldLayout !== 'vanilla' || clampWorldRadius(st.worldSize) <= WORLD_RADIUS_VANILLA + 500) return null;
    const c = polarCoverage(st), pct = (v) => Math.round(v * 100) + '%';
    return `Vanilla layout on a ${(clampWorldRadius(st.worldSize) / 1000).toLocaleString('en-US', { maximumFractionDigits: 2 })} km world: the game keeps its Ashlands and Deep North ` +
      `rings at Valheim's 12 km, so the Ashlands (and their boiling sea) cover about ${pct(c.ashlands)} of this world and the Deep North ${pct(c.deepNorth)}: ` +
      `the whole outer world to the south, east and west. Choose the scaled layout to grow the rings with the world, or give the world a heat map / cold map ` +
      `(Painter: Heat, Cold & Lava Maps), which replaces the rings.`;
  }

  const WorldSizeInfo = {
    RADIUS_MIN: WORLD_RADIUS_MIN, RADIUS_MAX: WORLD_RADIUS_MAX, RADIUS_VANILLA: WORLD_RADIUS_VANILLA,
    EDGE_MIN: EDGE_SIZE_MIN, EDGE_MAX: EDGE_SIZE_MAX, EDGE_DEFAULT: EDGE_SIZE_DEFAULT,
    SECTOR_RING_VANILLA_M, SECTOR_RING_WIDE_M,
    LAYOUTS: WORLD_LAYOUTS, PRESETS: WORLD_SIZE_PRESETS,
    clampRadius: clampWorldRadius, clampEdge: clampEdgeSize, layoutRatio, layoutValues, uiScale: sizeUiScale, polarCoverage, layoutWarning
  };

  const DEFAULT_STATE = {
    worldSize: 10000,
    edgeSize: 500,
    worldLayout: 'scaled',       // world.json "Layout": "scaled" (Valheim's own layout scales with the radius) or "vanilla" (only the edge moves)
    worldSeed: 'BetterWorlds',
    continentSize: 0.52,
    mountainsAmount: 0.55,
    seaLevel: 0,                 // metres the sea is raised (+) / lowered (-) relative to the heightmap baseline
    heightmapAmount: 1.0,
    oceanChannels: true,
    rivers: true,
    edgeDropOff: true,
    mountainsAllowedAtCenter: false,
    highTerrain: false,
    ridgeScale: 1.0,
    roughness: 1.0,
    backdropMode: 'biomes',
    backdropOpacity: 0.92,
    sunAzimuth: 315,
    sunElevation: 45,
    contourInterval: 25,
    showSectors: true,
    showGrid: true,
    waterShimmer: true,
    blankCanvas: false,
    blankElevation: -15,
    customBackdropUrl: null,
    bcKeys: null,                // Better Continents 10's heightmap.cfg keys (format 5 terrain keys + the forest keys): bcKeysOf(); null = every key missing
    cfgPassthrough: null,        // [{ key, value }]: heightmap.cfg lines of a loaded world the Studio has no control for; written back unchanged (cfgKeysPanel lists them)
    bcLayerOverlay: false,       // the Painter's roughness / game-terrain overlay
    noiseStack: null             // Better Continents' noise stack (section 4I, noise_ui.js): { stack, mode: 'world' | 'over', preset } or null
  };

  // ---- Better Continents 10's heightmap.cfg keys (contract 0.11.2-BC formats 5 and 6; the forest keys, matrix 3.4-3.9) -----------------------------
  // Names and ranges are BC10's exactly (BetterContinents10/SettingsSchema.cs). `missing` is what the game reads when the key is not in the file (format 6):
  // a key whose absence already meant something in BetterWorlds keeps that meaning (Override All on, Blend 1, Add 0, Mask 0, no alpha, no noise, mountains
  // allowed at the centre, BetterWorlds' edge), the keys of a mode BetterWorlds never had take BC10's own defaults (Rivers on, no gaps, Roughmap Blend 1),
  // and the forest keys are BC10's defaults (the game's ForestLoader). The Studio writes a key only when its value differs from `missing`.
  // gate: 'terrain' = only worlds created by BetterWorlds 0.11.2 or later (maps_worldgen.json BcTerrainKeys); 'off' = only with Override All off;
  // 'rough' = only with Override All off and a roughmap.png; null = every world. Order = BC10's order in BetterContinents.cfg.
  const BC_KEYS = [
    { id: 'ashlandsGap', key: 'Ashlands Gap', type: 'bool', missing: false, group: 'terrain', gate: 'off' },
    { id: 'deepNorthGap', key: 'Deep North Gap', type: 'bool', missing: false, group: 'terrain', gate: 'off' },
    { id: 'rivers', key: 'Rivers', type: 'bool', missing: true, group: 'terrain', gate: 'off' },
    // keepExplicit: "Map Edge Drop-off = true" written in the cfg differs from a missing key (Better Continents' rim drop in the heights, also with Override All on), so a read `true` is kept
    // (bcKeysClean's mapEdgeDropOffExplicit) and written back; the Studio's own default writes nothing
    { id: 'mapEdgeDropOff', key: 'Map Edge Drop-off', type: 'bool', missing: true, group: 'terrain', gate: 'terrain', keepExplicit: true },
    { id: 'mountainsAllowedAtCenter', key: 'Mountains Allowed At Center', type: 'bool', missing: true, group: 'terrain', gate: 'terrain' },
    { id: 'mountainNoise', key: 'Mountain Noise', type: 'float', min: 0, max: 5, missing: 0, group: 'terrain', gate: 'terrain' },
    { id: 'mistlandsNoise', key: 'Mistlands Noise', type: 'float', min: 0, max: 5, missing: 0, group: 'terrain', gate: 'terrain' },
    { id: 'heightmapBlend', key: 'Heightmap Blend', type: 'float', min: 0, max: 1, missing: 1, group: 'terrain', gate: 'terrain' },
    { id: 'heightmapAdd', key: 'Heightmap Add', type: 'float', min: -1, max: 1, missing: 0, group: 'terrain', gate: 'terrain' },
    { id: 'heightmapMask', key: 'Heightmap Mask', type: 'float', min: 0, max: 1, missing: 0, group: 'terrain', gate: 'terrain' },
    { id: 'overrideAll', key: 'Heightmap Override All', type: 'bool', missing: true, group: 'terrain', gate: 'terrain' },
    { id: 'heightmapAlpha', key: 'Heightmap Alpha', type: 'bool', missing: false, group: 'terrain', gate: 'terrain' },
    { id: 'roughmapBlend', key: 'Roughmap Blend', type: 'float', min: 0, max: 1, missing: 1, group: 'terrain', gate: 'rough' },
    // 'precision' = worlds created by BetterWorlds 0.11.2 or later (maps_worldgen.json BiomePrecision). A whole number; the game reads anything else as 0 (off).
    { id: 'biomePrecision', key: 'Biome precision', type: 'int', min: 0, max: 31, missing: 0, group: 'biome', gate: 'precision' },
    { id: 'forestScale', key: 'Forest Scale', type: 'float', min: 0, max: 10, missing: 0.5, group: 'forest', gate: null },
    { id: 'forestAmount', key: 'Forest Amount', type: 'float', min: 0, max: 1, missing: 0.5, group: 'forest', gate: null },
    { id: 'forestOverridesAllTrees', key: 'Forest Factor Overrides All Trees', type: 'bool', missing: false, group: 'forest', gate: null },
    { id: 'forestmapMultiply', key: 'Forestmap Multiply', type: 'float', min: 0, max: 1, missing: 1, group: 'forest', gate: null },
    { id: 'forestmapAdd', key: 'Forestmap Add', type: 'float', min: 0, max: 1, missing: 1, group: 'forest', gate: null }
  ];
  const BC_KEY_BY_NAME = new Map(BC_KEYS.map(k => [k.key.toLowerCase(), k]));

  /** A complete, clamped key set from any object (missing or unreadable members take their `missing` value; floats keep 6 significant digits). */
  function bcKeysClean(src) {
    const s = (src && typeof src === 'object') ? src : {};
    const out = {};
    BC_KEYS.forEach(k => {
      const v = s[k.id];
      if (k.type === 'bool') { out[k.id] = typeof v === 'boolean' ? v : k.missing; return; }
      const n = (v === null || v === undefined || v === '' || typeof v === 'boolean') ? NaN : Number(v);
      if (k.type === 'int') { out[k.id] = Number.isFinite(n) ? Math.min(k.max, Math.max(k.min, Math.trunc(n))) : k.missing; return; }
      out[k.id] = Number.isFinite(n) ? Number(Math.min(k.max, Math.max(k.min, n)).toPrecision(6)) : k.missing;
    });
    // a key the cfg says explicitly at its missing value (only keepExplicit keys: Map Edge Drop-off = true) stays explicit, so it is written back
    BC_KEYS.forEach(k => { if (k.keepExplicit) out[k.id + 'Explicit'] = s[k.id + 'Explicit'] === true && out[k.id] === k.missing; });
    return out;
  }
  /** The project's keys (state.bcKeys), complete. */
  const bcKeysOf = (state) => bcKeysClean(state && state.bcKeys);
  /** The heightmap.cfg lines of the keys that differ from their missing value, in BC10's order (booleans lower-case, floats invariant). */
  function bcKeysCfgLines(keys) {
    const b = bcKeysClean(keys);
    return BC_KEYS.filter(k => b[k.id] !== k.missing || (k.keepExplicit && b[k.id + 'Explicit'])).map(k => k.key + ' = ' + (k.type === 'bool' ? (b[k.id] ? 'true' : 'false') : String(b[k.id])));
  }
  /**
   * One heightmap.cfg line read as the game reads it (MapCfg: keys without regard to case, the value is the rest of the line, a float in the invariant
   * culture, a boolean only "true" / "false"). Returns { id, value } for a key of BC_KEYS (value null when it does not read: the game then uses `missing`),
   * or null for any other key. The value is not clamped here (bcKeysClean clamps, as the game does).
   */
  function bcKeysParse(key, value) {
    const k = BC_KEY_BY_NAME.get(String(key || '').trim().toLowerCase().replace(/\s+/g, ' '));
    if (!k) return null;
    const v = String(value == null ? '' : value).trim();
    if (k.type === 'bool') return { id: k.id, value: /^true$/i.test(v) ? true : (/^false$/i.test(v) ? false : null) };
    const num = /^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$/.test(v) ? parseFloat(v) : null;
    // an int key (Biome precision): a whole number, or a float that is one ("5.0"); anything else is unreadable (GroundMapsModule.PrecisionOf)
    if (k.type === 'int') return { id: k.id, value: num !== null && Number.isFinite(num) && Math.floor(num) === num && Math.abs(num) <= 1e6 ? num : null };
    return { id: k.id, value: num };
  }
  /**
   * Map Edge Drop-off's three meanings (contract 0.11.2-BC format 6b): 'game' = no key (BetterWorlds' edge), 'drop' = "= true" written (Better Continents' rim drop
   * in the heights, with Override All on too), 'none' = "= false" (no edge). A checkbox cannot hold three, so the World settings card offers a choice.
   */
  function bcEdgeChoice(keys) {
    const b = bcKeysClean(keys);
    return !b.mapEdgeDropOff ? 'none' : (b.mapEdgeDropOffExplicit ? 'drop' : 'game');
  }
  /** The keys with Map Edge Drop-off set to one of bcEdgeChoice's meanings (complete, clamped). */
  function bcKeysWithEdge(keys, choice) {
    return bcKeysClean(Object.assign({}, bcKeysClean(keys), { mapEdgeDropOff: choice !== 'none', mapEdgeDropOffExplicit: choice === 'drop' }));
  }

  /**
   * Better Continents 10's terrain maths, ported from its source (pure: no state). Units: base heights in BC10's units (x 200 = absolute metres, the sea at
   * 30 m = 0.15); h = a heightmap value 0..1; positions in world metres. Every function names its source.
   */
  const BcTerrain = (() => {
    const f = Math.fround;
    const clamp01 = (v) => (v < 0 ? 0 : (v > 1 ? 1 : v));
    const lerp = (a, b, t) => a + (b - a) * clamp01(t);                       // Mathf.Lerp
    const lerpStep = (l, h, v) => clamp01((v - l) / (h - l));                // Utils.LerpStep
    const MIN_MOUNTAIN_DISTANCE = 1000;                                       // WorldGenerator.m_minMountainDistance (BC10 does not scale it)
    return {
      MIN_MOUNTAIN_DISTANCE, lerp, lerpStep, clamp01,
      /** BetterContinentsSettings.ApplyHeightmap(x, y, 0) (BetterContinents.BetterContinentsSettings.cs:867-877): the heightmap's share of the base height. */
      applyHeightmap(h, amount, keys) {
        if (keys.heightmapBlend === 0 && keys.heightmapAdd === 0 && keys.heightmapMask === 0) return 0;
        const blended = lerp(0, h * amount, keys.heightmapBlend);
        return lerp(blended, blended * h, keys.heightmapMask) + h * keys.heightmapAdd;
      },
      /** WorldGeometry.DropOff (BC10 WorldGeometry.cs:47-60): past R down towards -0.2 at T, and to -2 over the last 10 m. */
      dropOff(base, dist, R, T) {
        if (dist <= R) return base;
        let b = lerp(base, -0.2, lerpStep(R, T, dist));
        if (dist > T - 10) b = lerp(b, -2, lerpStep(T - 10, T, dist));
        return b;
      },
      /** GetBaseHeightV3's "avoid mountains in the center" (BetterContinents.WorldGeneratorPatch.cs:381-386): above 0.38 within 1 km squashed to 0.38. */
      centreClamp(base, dist, md) {
        const m = md === undefined ? MIN_MOUNTAIN_DISTANCE : md;
        if (!(dist < m && base > 0.28)) return base;
        const t3 = clamp01((base - 0.28) / 0.099999994);
        return lerp(lerp(0.28, 0.38, t3), base, lerpStep(m - 400, m, dist));
      },
      /**
       * GetBaseHeightV3 (BetterContinents.WorldGeneratorPatch.cs:363-388) from a heightmap value: ApplyHeightmap, - 0.15 + Sea Level Adjustment (BC10's
       * field, Lerp(1, -1, cfg value), here 1 - 2 sla as BetterWorlds' decode has it), the edge drop-off when `dropOff` ({ R, T }) is given, the centre clamp.
       */
      baseV3(h, amount, sla, keys, dist, dropOff) {
        let b = this.applyHeightmap(h, amount, keys) - 0.15 + (1 - 2 * sla);
        if (dropOff) b = this.dropOff(b, dist, dropOff.R, dropOff.T);
        if (!keys.mountainsAllowedAtCenter) b = this.centreClamp(b, dist);
        return b;
      },
      /** GetBaseHeightPrefixV3Alpha + PostfixV3Alpha (BetterContinents.WorldGeneratorPatch.cs:86-103): the game's base where alpha is 0, BC's where 1. */
      alphaBlend(gameBase, bcBase, alpha) {
        if (alpha <= 0) return gameBase;
        if (alpha >= 1) return bcBase;
        return lerp(gameBase, bcBase, alpha);
      },
      /** ApplyRoughmap (BetterContinents.BetterContinentsSettings.cs:879-886): Lerp(smooth, rough, r x Roughmap Blend), in metres. */
      roughLerp(smooth, rough, r, blend) { return lerp(smooth, rough, r * blend); },
      /** WorldGenerator.BaseHeightTilt over a base-height function (the patched GetBaseHeight in BC10). */
      tilt(baseAt, wx, wy) {
        wx = f(wx); wy = f(wy);
        const b1 = f(baseAt(f(wx - 1), wy)), b2 = f(baseAt(f(wx + 1), wy)), b3 = f(baseAt(wx, f(wy - 1))), b4 = f(baseAt(wx, f(wy + 1)));
        return f(Math.abs(f(b2 - b1)) + Math.abs(f(b3 - b4)));
      },
      /**
       * ComputeProceduralBiomeNoise, Mountain / DeepNorth branch (BetterContinents.WorldGeneratorPatch.cs:127-152), in metres: 0 below 30 m, fading in over 20 m.
       * perlin = Mathf.PerlinNoise(float, float); off3 = WorldGenerator.m_offset3; tilt = BaseHeightTilt at the point.
       */
      mountainNoise(wx, wy, smoothHeight, tilt, scale, off3, perlin) {
        if (!(scale > 0.0001)) return 0;
        const fade = clamp01(f(f(f(smoothHeight) - 30) / 20));
        if (fade <= 0) return 0;
        const nx = f(wx) + 100000.0 + f(off3), ny = f(wy) + 100000.0 + f(off3);
        const p = (k) => perlin(f(nx * k), f(ny * k));
        const p1 = p(0.01), p2 = p(0.02), p3 = p(0.05), p4 = p(0.1);
        let n5 = f(p1 * p2);
        n5 = f(n5 + f(f(f(p3 * p4) * n5) * 0.5));
        const micro = f(f(p(0.1) * f(0.01)) + f(p(0.4) * f(0.003)));
        const ridgeTilt = f(f(p(0.2) * 2) * f(tilt));
        return f(f(f(f(f(f(f(0.2) * n5) + micro) + ridgeTilt) * 200) * f(scale)) * fade);
      },
      /** ComputeProceduralBiomeNoise, Mistlands branch (:153-173): stepped crags above 10 m, fading in over 15 m; off4 = WorldGenerator.m_offset4. */
      mistlandsNoise(wx, wy, smoothHeight, scale, off4, perlin) {
        if (!(scale > 0.0001)) return 0;
        const fade = clamp01(f(f(f(smoothHeight) - 10) / 15));
        if (fade <= 0) return 0;
        const nx = f(wx) + 100000.0 + f(off4), ny = f(wy) + 100000.0 + f(off4);
        const p = (k) => perlin(f(nx * k * 0.7), f(ny * k * 0.7));
        let m1 = f(p(0.02) * p(0.04));
        m1 = f(m1 + f(f(f(p(0.03) * p(0.05)) * m1) * 0.5));
        const pw = f(Math.pow(Math.max(0, m1), f(1.5)));
        return f(f(f(f(f(0.4) * pw) * 200) * f(scale)) * fade);
      },
      /**
       * The game's own biome height over a base-height function (vanilla WorldGenerator.Get*Height, Valheim 1.0.17), in BC10 units, for the "Override All
       * off" preview. APPROXIMATE: no AddRivers (the game's river network is not ported) and the Ashlands' cellular lava terraces are left out.
       * biome: 'meadows' | 'swamp' | 'mountain' | 'blackforest' | 'plains' | 'ashlands' | 'deepnorth' | 'ocean' | 'mistlands'.
       */
      gameBiomeHeight(biome, wx, wy, baseAt, off, perlin) {
        const P = (x, y) => perlin(f(x), f(y));                              // DUtils.PerlinNoise(double, double)
        const b = baseAt(wx, wy);
        const ox = wx + 100000.0 + off.offset3, oy = wy + 100000.0 + off.offset3;
        const n = (k) => P(ox * k, oy * k);
        const hills = () => { let v = n(0.01) * n(0.02); v += n(0.05) * n(0.1) * v * 0.5; return v; };
        const detail = (h) => h + n(0.1) * 0.01 + n(0.4) * 0.003;
        const lowland = (base) => {                                          // GetMeadowsHeight / GetPlainsHeight: hills, flattened above 30 m on low ground
          let h = base + hills() * 0.1;
          const over = h - 0.15, t = clamp01(base / 0.4);
          if (over > 0) h -= over * (1 - t) * 0.75;
          return detail(h);
        };
        switch (biome) {
          case 'swamp': {                                                     // GetMarshHeight: a fixed marsh level, no base height
            const mx = wx + 100000.0, my = wy + 100000.0, q = (k) => P(mx * k, my * k);
            return 0.137 + q(0.04) * q(0.08) * 0.03 + q(0.1) * 0.01 + q(0.4) * 0.003;
          }
          case 'meadows': case 'plains': return lowland(b);
          case 'blackforest': return detail(b + hills() * 0.1);
          case 'deepnorth': return lowland(b + 0.1);
          case 'mountain': {                                                  // GetSnowMountainHeight: everything above 80 m doubles
            const t = this.tilt(baseAt, wx, wy);
            let h = b + (b - 0.4) + hills() * 0.2;
            return detail(h) + n(0.2) * 2 * t;
          }
          case 'mistlands': {                                                 // GetMistlandsHeight: crags stepped every 0.5 m
            const q = (k) => P(ox * k * 0.7, oy * k * 0.7);
            let c = q(0.02) * q(0.04);
            c += q(0.03) * q(0.05) * c * 0.5;
            c = c > 0 ? Math.pow(c, 1.5) : c;
            let h = b + c * 0.4;
            const w = clamp01(c * 7);
            h += n(0.1) * 0.03 * w + n(0.4) * 0.01 * w;
            const a = h + n(0.4) * 0.002, stepped = Math.ceil(h * 400) / 400;
            return lerp(a, stepped, w);
          }
          case 'ashlands': return detail(lerp(b, 0.15, 0.75) + 0.02);         // GetAshlandsHeight without its cellular terraces (approximate)
          default: return b;                                                  // GetOceanHeight (and anything unknown)
        }
      }
    };
  })();

  /** Sea offset in metres used by the heightmap decode (game: (1 - 2*SLA) * 200 == -(SLA-0.5)*400). */
  function seaOffsetMeters(state) {
    if (state && typeof state.seaLevel === 'number' && isFinite(state.seaLevel)) return state.seaLevel;
    if (state && typeof state.seaLevelAdjustment === 'number' && isFinite(state.seaLevelAdjustment)) {
      return (state.seaLevelAdjustment - 0.5) * 400.0;
    }
    return 0;
  }

  // Coast width (project.coastWidth, metres): the run over which land / mountain paint climbs from the sea floor to its full height, measured inwards from the paint's
  // edge. Without it the brush lifted sea to land in ONE map pixel: on a blank canvas the sea floor (-15 m) became +18 m inside 6-10 m, a sheer 33 m wall around every coast
  // (final test P5). 140 m is a 13 degree beach for that 33 m rise (mean 1 : 4.2; steepest 1 : 2.8 where the smoothstep profile is at its middle, 0.35 m per metre, 1.5 m per
  // 4.4 m map pixel); the waterline of a blank-canvas shore sits ~66 m inside the paint edge and the beach is ~75 m of dry slope. 0 gives the old wall back. The ramp is
  // never narrower than 3 pixels of a 2048 px heightmap (COAST_MIN_PX; a 100 km world: ~300 m), which is as fine as the game's map can show it.
  // The coast field (a distance map of the shore paint, see _coastField) is built on a grid of ~COAST_CELLS_PER_WIDTH cells per ramp, 256..2048 cells a side.
  const COAST_WIDTH_DEFAULT = 140, COAST_WIDTH_MAX = 2000, COAST_MIN_PX = 3, COAST_CELLS_PER_WIDTH = 12, COAST_GRID_MIN = 256, COAST_GRID_MAX = 2048;
  function coastWidthOf(proj) {
    return clampTo(proj ? proj.coastWidth : undefined, 0, COAST_WIDTH_MAX, COAST_WIDTH_DEFAULT);
  }
  /** Paint that sets the ground to a fixed level (water, ice, river / lake beds) is not shore paint; everything else raises low ground to its level. */
  const FIXED_LEVEL_PAINT = new Set(['ocean', 'deepocean', 'oceanshallows', 'iceocean', 'hotocean', 'packicefloe', 'riverflow', 'lakebasin', 'gamedecides']);
  /** The base biome whose terrain an Expand World Data swatch takes (its yaml "terrain"), or null. */
  const ewdTerrainOf = (id) => {
    const sw = WorldPalette && Array.isArray(WorldPalette.paintSwatches) ? WorldPalette.paintSwatches.find(s => s.ewd && s.id === id) : null;
    return sw ? sw.ewd.terrain : null;
  };
  const isRaisingPaint = (stroke) => {
    if (!stroke) return false;
    const id = String(stroke.swatchId || '').toLowerCase();
    return !FIXED_LEVEL_PAINT.has(id) && !(id.startsWith('ewd:') && ewdTerrainOf(id) === 'ocean');
  };
  /** Fingerprint of what the coast field takes from the paint: the strokes in order, shore paint or not, their shapes (to 0.1 m). Two 32-bit hashes in one string. */
  function coastSignature(strokes) {
    let h1 = 17, h2 = 5381;
    const mix = (v) => { const q = Math.round(Number(v) * 10) | 0; h1 = (Math.imul(h1, 31) + q) | 0; h2 = (Math.imul(h2 ^ q, 16777619)) | 0; };
    for (let i = 0; i < strokes.length; i++) {
      const s = strokes[i];
      if (!s) { mix(-1); continue; }
      const poly = Array.isArray(s.polygon) && s.polygon.length >= 3, pts = poly ? s.polygon : (Array.isArray(s.points) ? s.points : []);
      mix(isRaisingPaint(s) ? 1 : 2); mix(poly ? 3 : 4); mix(poly ? 0 : (s.radius || 450)); mix(pts.length);
      for (let j = 0; j < pts.length; j++) { const p = xzOf(pts[j]); mix(p[0]); mix(p[1]); }
    }
    return strokes.length + ':' + h1 + ':' + h2;
  }

  // ---------------------------------------------------------------------------------------------------------------
  // Project schema helpers
  // ---------------------------------------------------------------------------------------------------------------
  /** An empty, valid project: every section exists but holds no sample content. */
  function emptyProject() {
    return {
      projectName: 'New World',
      projectVersion: 13,
      schema: SCHEMA_VERSION,
      mountains: { ranges: [] },
      lakes: {
        FastMergeEnabled: true, ElevatedLakesEnabled: true, RiversAndWaterfallsEnabled: true, LakeDrainageEnabled: true,
        DrainageTimeScale: 1.0, RefillPerHour: 0.5, Lakes: []
      },
      routes: { AutoCarveOnLoad: false, Routes: [] },
      towns: { Towns: [] },
      locations: { cairnWaymarkers: [], customLocations: [] },
      layers: { Layers: [] },
      oceans: { enabled: true, currents: [] },
      weather: { patterns: [], squalls: [] },
      spawns: { zones: [] },
      flora: { zones: [] },
      rivers: { Version: 1, Settings: {}, Rivers: [] },       // rivers.json (WATER-DESIGN 4.1) with SEA-RELATIVE bedY; GameExport adds +30
      altBiomes: null,                                        // altbiomes.json options (ALTBIOMES-DESIGN 3.2); null = no file (the game's defaults, Mode Random)
      paintStrokes: [],
      coastWidth: COAST_WIDTH_DEFAULT                         // metres: how far inland painted land climbs from the sea floor (0 = a sheer wall); a project without it gets the default
    };
  }

  /** Sample project shown on first run. All elevations are studio datum (sea = 0). */
  function makeDefaultProject() {
    const p = emptyProject();
    p.projectName = 'Default World';
    p.mountains.ranges.push({
      id: 'range_dragonspine', name: 'Dragonspine Mountains', enabled: true,
      width: 900, maxHeight: 420, sharpness: 1.2, jaggedness: 0.2,
      nodes: [
        { x: -3500, z: 2000, height: 300 },
        { x: -1200, z: 3200, height: 420 },
        { x: 1500, z: 4100, height: 380 },
        { x: 4200, z: 3600, height: 280 }
      ]
    });
    p.lakes.Lakes.push(
      {
        Id: 'lake1', Name: 'Mistveil Tarn', Center: { x: 1200, y: 85, z: 2400 }, WaterLevel: 85, Radius: 380, BedDepth: 14,
        CurrentLevel: 85, HasRiverOutlet: true, HasWaterfall: true, OutletPoints: [{ x: 1650, z: 1950 }, { x: 2150, z: 1450 }]
      },
      {
        Id: 'lake2', Name: 'Gryphon Caldera', Center: { x: -2100, y: 140, z: -1800 }, WaterLevel: 140, Radius: 440, BedDepth: 22,
        CurrentLevel: 140, HasRiverOutlet: true, HasWaterfall: true, OutletPoints: [{ x: -1650, z: -2250 }, { x: -1150, z: -2750 }]
      }
    );
    p.routes.Routes.push({
      Id: 'route_main', Name: "Royal King's Highway", RouteName: "Royal King's Highway", Style: 1, Theme: 'Royal', Width: 5.0,
      ColorHex: '#fbbf24', StartPointName: 'Origin Keep', EndPointName: 'Valgard Citadel', MaxGrade: 0.20, AutoBridges: true, Enabled: true,
      StartPoint: { x: -2500, y: 35, z: -1000 }, EndPoint: { x: 3200, y: 40, z: 3100 },
      Waypoints: [
        { x: -2500, y: 35, z: -1000 }, { x: -800, y: 55, z: 200 }, { x: 1400, y: 70, z: 1800 }, { x: 3200, y: 40, z: 3100 }
      ]
    });
    p.towns.Towns.push({
      Id: 'town_valgard', TownName: 'Valgard Frontier', Center: { x: 1400, y: 42, z: 1800 }, Radius: 90,
      SpawnNPCs: true, IsHostileStronghold: false, IsLiberated: true, StrongholdFaction: 'Greydwarf', GuardCount: 4, CitizenCount: 6,
      Buildings: [   // preview-only: the game does not place these
        { BlueprintName: 'crimsonchaostownhall.blueprint', Offset: { x: 0, y: 0, z: 18 }, RotationY: 180 },
        { BlueprintName: 'builder-tavern-001.blueprint', Offset: { x: -24, y: 0, z: 16 }, RotationY: 180 },
        { BlueprintName: 'village-blackforge.blueprint', Offset: { x: 24, y: 0, z: 16 }, RotationY: 180 },
        { BlueprintName: 'boom-bakery.blueprint', Offset: { x: -18, y: 0, z: -16 }, RotationY: 0 },
        { BlueprintName: 'shop.blueprint', Offset: { x: 18, y: 0, z: -16 }, RotationY: 0 }
      ]
    });
    Object.assign(p.locations, {
      enableStabilityFilter: false, maxFootprintSlopeDelta: 16.0, enableWaterClearanceFilter: false, waterClearanceMargin: 1.5,
      enableMountainSafety: true, maxMountainLocationAltitude: 3500, enableCairnWaymarking: true
    });
    p.locations.cairnWaymarkers.push(
      { name: 'Sacrificial Stones Hub', x: 0, y: 2, z: 0, hasBeaconLight: true },
      { name: 'North Ridge Beacon', x: 1200, y: 35, z: 1800, hasBeaconLight: true },
      { name: 'Alpine Pass Cairn', x: 2400, y: 90, z: 3500, hasBeaconLight: true },
      { name: 'West Coast Headland', x: -1800, y: 10, z: 2200, hasBeaconLight: true }
    );
    p.layers.Layers.push({
      Id: 'layer_citadel_plateau', Name: 'Valgard Citadel Plateau', Type: 0, LayerType: 'elevation', IsEnabled: true, IsBaked: true,
      ElevationValue: 38, FeatherWidth: 25,
      PolygonPoints: [{ x: 1100, z: 1550 }, { x: 1700, z: 1550 }, { x: 1700, z: 2050 }, { x: 1100, z: 2050 }]
    });
    p.oceans = {
      enabled: true, gyreSpeed: 10.0, coriolisStrength: 0.7, eddyTurbulence: 2.5, shipDriftMultiplier: 1.0,
      currents: [
        {
          id: 'cur_north_stream', name: 'Boreal Gulf Stream', speed: 12.0, width: 950, color: '#00f2fe',
          points: [{ x: -6200, z: 1500 }, { x: -4200, z: 4600 }, { x: -800, z: 6400 }, { x: 3400, z: 5600 }, { x: 6000, z: 2600 }]
        },
        {
          id: 'cur_south_drift', name: 'Ashland Thermal Current', speed: 14.5, width: 1100, color: '#38bdf8',
          points: [{ x: 5800, z: -2200 }, { x: 2800, z: -5600 }, { x: -1600, z: -6500 }, { x: -5400, z: -3800 }]
        }
      ]
    };
    p.weather = {
      globalWindSpeed: 12.0, windAngleDeg: 45, orographicLift: 1.4, rainShadowDryness: 0.75,
      patterns: [
        { id: 'pat_polar_jet', name: 'Northern Polar Jet Stream', type: 'SnowStorm', speed: 22, width: 1200,
          points: [{ x: -6400, z: 5200 }, { x: -2400, z: 6200 }, { x: 2100, z: 5800 }, { x: 6100, z: 4200 }] },
        { id: 'pat_mid_storm', name: 'Midland Storm Track', type: 'ThunderStorm', speed: 18, width: 1100,
          points: [{ x: -6800, z: -800 }, { x: -2500, z: 600 }, { x: 1800, z: 1400 }, { x: 6200, z: 2600 }] },
        { id: 'pat_ash_gale', name: 'Ashlands Thermal Gale', type: 'CinderRain', speed: 20, width: 1050,
          points: [{ x: 5400, z: -5800 }, { x: 1200, z: -4800 }, { x: -3400, z: -5500 }] }
      ],
      squalls: [
        { id: 'sq_1', name: 'North Sea Tempest', x: -3200, z: 4500, vx: 38, vz: -14, radius: 1450, type: 'storm' },
        { id: 'sq_2', name: 'Mistlands Gale Front', x: 3800, z: -2200, vx: -32, vz: 22, radius: 1250, type: 'gale' },
        { id: 'sq_3', name: 'Polar Blizzard Cell', x: 900, z: 6800, vx: 18, vz: -28, radius: 1600, type: 'blizzard' }
      ]
    };
    p.spawns.zones = [
      { id: 'sp_1', name: 'Origin Safe Sanctuary', x: 0, z: 0, radius: 950, type: 'sanctuary', densityMult: 0.2, levelBonus: 0 },
      { id: 'sp_2', name: 'Dragonspine Apex Hunt', x: 1500, z: 4100, radius: 1100, type: 'apex', densityMult: 1.8, levelBonus: 2 },
      { id: 'sp_3', name: 'Ashland Vanguard Lair', x: -1800, z: -6200, radius: 1300, type: 'boss_lair', densityMult: 2.2, levelBonus: 2 }
    ];
    p.flora.zones = [
      { id: 'fl_1', name: 'Elderwood Sacred Grove', x: -1600, z: 1200, radius: 900, type: 'dense_grove', densityMult: 1.9, scaleMult: 1.35 },
      { id: 'fl_2', name: 'Valgard Meadow Clearing', x: 1400, z: 1800, radius: 650, type: 'clearing', densityMult: 0.15, scaleMult: 0.85 },
      { id: 'fl_3', name: 'Mistveil Ancient Canopy', x: 3100, z: -1500, radius: 1100, type: 'ancient_canopy', densityMult: 1.6, scaleMult: 1.6 }
    ];
    return normalizeProject(p);
  }

  /** C# WorldLayer.Type enum ints (BetterWorlds.Director.Core.LayerType). */
  const LAYER_TYPE_INT = { elevation: 0, splat: 1, foliage: 2, town: 3, water: 4, territory: 5, smellatory: 5 };
  const LAYER_TYPE_NAME = ['elevation', 'splat', 'foliage', 'town', 'water', 'territory'];

  function layerTypeInt(layer) {
    if (layer == null) return 0;
    if (typeof layer.Type === 'number' && layer.Type >= 0 && layer.Type <= 5) {
      // Legacy 1.1.0 data wrote Type=1 for every non-elevation action; the textual action is authoritative there.
      const t = String(layer.LayerType || layer.Action || '').toLowerCase();
      if (layer.Type === 1 && LAYER_TYPE_INT[t] !== undefined) return LAYER_TYPE_INT[t];
      return layer.Type;
    }
    const t = String(layer.Type || layer.LayerType || layer.Action || '').toLowerCase();
    if (t === 'shapeelevation') return 0;
    if (t === 'splatmappaint') return 1;
    if (t === 'foliageclearing') return 2;
    if (t === 'bakedtown') return 3;
    if (t === 'watervolume') return 4;
    if (t === 'territoryzone') return 5;
    return LAYER_TYPE_INT[t] !== undefined ? LAYER_TYPE_INT[t] : 0;
  }

  function weatherSquallFlat(sq) {
    if (!sq) return sq;
    if (sq.x === undefined && sq.center) { sq.x = Number(sq.center.x) || 0; sq.z = Number(sq.center.z) || 0; }
    if (sq.vx === undefined && sq.velocity) { sq.vx = Number(sq.velocity.x) || 0; sq.vz = Number(sq.velocity.z) || 0; }
    if (!Number.isFinite(sq.x)) sq.x = 0;
    if (!Number.isFinite(sq.z)) sq.z = 0;
    return sq;
  }

  /**
   * Bring any stored/imported project to the current schema. Idempotent. Mutates and returns `p`.
   *  - every section exists (empty, never demo content)
   *  - mountain ranges: C# field names (width/maxHeight/nodes) are canonical, studio aliases (points/ridgeWidth/peakElevation) mirrored
   *  - lakes: WaterLevel/BedDepth canonical, WaterSurfaceElevation/MaxBasinDepth mirrored
   *  - layers: Type holds the C# enum int, ElevationValue canonical (TargetElevation mirrored), the three polygon arrays are one array
   *  - weather: patterns + flat squalls (older builds wrote stormTracks and center/velocity)
   */
  function normalizeProject(p) {
    if (!p || typeof p !== 'object') p = emptyProject();
    const e = emptyProject();
    for (const k of Object.keys(e)) {
      if (p[k] === undefined || p[k] === null) p[k] = e[k];
    }
    if (!p.mountains || typeof p.mountains !== 'object') p.mountains = { ranges: [] };
    if (Array.isArray(p.mountains)) p.mountains = { ranges: p.mountains };
    if (!Array.isArray(p.mountains.ranges)) p.mountains.ranges = [];
    p.mountains.ranges.forEach((r, i) => {
      if (!r || typeof r !== 'object') return;
      if (r.enabled === undefined) r.enabled = true;
      if (!r.id) r.id = 'range_' + i + '_' + Math.random().toString(36).slice(2, 6);
      const pts = Array.isArray(r.nodes) && r.nodes.length ? r.nodes : (Array.isArray(r.points) ? r.points : (Array.isArray(r.Nodes) ? r.Nodes : []));
      r.nodes = pts;
      r.points = pts;
      delete r.Nodes;
      const w = Number(r.width ?? r.ridgeWidth ?? r.RidgeWidth);
      r.width = Number.isFinite(w) && w > 0 ? w : 600;
      const mh = Number(r.maxHeight ?? r.peakElevation ?? r.PeakElevation);
      r.maxHeight = Number.isFinite(mh) && mh > 0 ? mh : 280;
      r.ridgeWidth = r.width;
      r.peakElevation = r.maxHeight;
      if (!Number.isFinite(Number(r.sharpness))) r.sharpness = 1.2;
      if (!Number.isFinite(Number(r.jaggedness))) r.jaggedness = 0.2;
      pts.forEach(n => {
        if (!n) return;
        if (n.x === undefined && n.X !== undefined) n.x = n.X;
        if (n.z === undefined && n.Z !== undefined) n.z = n.Z;
        if (n.z === undefined && n.y !== undefined && n.height !== undefined) n.z = n.y;   // legacy 2D {x, y} points
        if (!Number.isFinite(Number(n.height))) n.height = r.maxHeight;
      });
    });

    if (!p.lakes || typeof p.lakes !== 'object') p.lakes = e.lakes;
    if (!Array.isArray(p.lakes.Lakes)) p.lakes.Lakes = Array.isArray(p.lakes.lakes) ? p.lakes.lakes : [];
    delete p.lakes.lakes;
    p.lakes.Lakes.forEach(lk => {
      if (!lk) return;
      if (!lk.Center && lk.center) lk.Center = lk.center;
      delete lk.center;
      if (!lk.Center) lk.Center = { x: Number(lk.x) || 0, y: 0, z: Number(lk.z) || 0 };
      const wl = Number(lk.WaterLevel ?? lk.WaterSurfaceElevation ?? 85);
      lk.WaterLevel = Number.isFinite(wl) ? wl : 85;
      lk.WaterSurfaceElevation = lk.WaterLevel;
      const bd = Number(lk.BedDepth ?? lk.MaxBasinDepth ?? 12);
      lk.BedDepth = Number.isFinite(bd) ? bd : 12;
      lk.MaxBasinDepth = lk.BedDepth;
      if (!Number.isFinite(Number(lk.Radius))) lk.Radius = 350;
      if (!Number.isFinite(Number(lk.CurrentLevel))) lk.CurrentLevel = lk.WaterLevel;
    });

    if (!p.routes || typeof p.routes !== 'object') p.routes = e.routes;
    if (!Array.isArray(p.routes.Routes)) p.routes.Routes = Array.isArray(p.routes.routes) ? p.routes.routes : [];
    delete p.routes.routes;
    p.routes.Routes.forEach(rt => {
      if (!rt) return;
      if (!Array.isArray(rt.Waypoints)) rt.Waypoints = Array.isArray(rt.waypoints) ? rt.waypoints : [];
      delete rt.waypoints;
      if (!rt.Name && rt.RouteName) rt.Name = rt.RouteName;
      if (!rt.RouteName && rt.Name) rt.RouteName = rt.Name;
      if (!rt.StartPoint && rt.PointA) rt.StartPoint = rt.PointA;
      if (!rt.EndPoint && rt.PointB) rt.EndPoint = rt.PointB;
    });

    if (!p.towns || typeof p.towns !== 'object') p.towns = e.towns;
    if (!Array.isArray(p.towns.Towns)) p.towns.Towns = Array.isArray(p.towns.towns) ? p.towns.towns : [];
    delete p.towns.towns;

    if (!p.locations || typeof p.locations !== 'object') p.locations = e.locations;
    if (!Array.isArray(p.locations.cairnWaymarkers)) p.locations.cairnWaymarkers = Array.isArray(p.locations.cairns) ? p.locations.cairns : [];
    delete p.locations.cairns;
    if (!Array.isArray(p.locations.customLocations)) p.locations.customLocations = [];
    p.locations.cairnWaymarkers.forEach(c => {
      if (!c) return;
      if (c.x === undefined) c.x = Number(c.wx ?? c.position?.x) || 0;
      if (c.z === undefined) c.z = Number(c.wz ?? c.position?.z) || 0;
      if (c.y === undefined) c.y = Number(c.position?.y) || 0;
    });

    if (!p.layers || typeof p.layers !== 'object') p.layers = e.layers;
    if (!Array.isArray(p.layers.Layers)) p.layers.Layers = Array.isArray(p.layers.layers) ? p.layers.layers : [];
    delete p.layers.layers;
    p.layers.Layers.forEach(l => {
      if (!l) return;
      const verts = l.PolygonPoints || l.Vertices || l.Polygon || [];
      l.PolygonPoints = verts; l.Vertices = verts; l.Polygon = verts;
      const t = layerTypeInt(l);
      l.Type = t;
      l.LayerType = LAYER_TYPE_NAME[t] || 'elevation';
      if (l.IsEnabled === undefined) l.IsEnabled = true;
      const ev = Number(l.ElevationValue ?? l.TargetElevation);
      l.ElevationValue = Number.isFinite(ev) ? ev : 35;
      l.TargetElevation = l.ElevationValue;
      delete l.Action;
    });

    if (!p.weather || typeof p.weather !== 'object') p.weather = e.weather;
    if (!Array.isArray(p.weather.patterns)) {
      p.weather.patterns = Array.isArray(p.weather.weatherPatterns) ? p.weather.weatherPatterns
        : (Array.isArray(p.weather.stormTracks) ? p.weather.stormTracks : []);
    }
    delete p.weather.weatherPatterns;
    delete p.weather.stormTracks;
    if (!Array.isArray(p.weather.squalls)) p.weather.squalls = [];
    p.weather.squalls.forEach(weatherSquallFlat);

    if (!p.oceans || typeof p.oceans !== 'object') p.oceans = e.oceans;
    if (!Array.isArray(p.oceans.currents)) p.oceans.currents = Array.isArray(p.oceans.CurrentStreams) ? p.oceans.CurrentStreams : [];
    if (!p.spawns || typeof p.spawns !== 'object') p.spawns = e.spawns;
    if (!p.flora || typeof p.flora !== 'object') p.flora = e.flora;
    // rivers: { Version, Settings, Rivers: [...] } exactly the rivers.json members (the river studio writes ProjectStore.get().rivers itself);
    // everything inside a river is kept as the studio wrote it, only the structure is made safe.
    if (Array.isArray(p.rivers)) p.rivers = { Version: 1, Settings: {}, Rivers: p.rivers };
    if (!p.rivers || typeof p.rivers !== 'object') p.rivers = e.rivers;
    if (!Array.isArray(p.rivers.Rivers)) p.rivers.Rivers = Array.isArray(p.rivers.rivers) ? p.rivers.rivers : [];
    delete p.rivers.rivers;
    if (!p.rivers.Settings || typeof p.rivers.Settings !== 'object' || Array.isArray(p.rivers.Settings)) p.rivers.Settings = {};
    if (p.rivers.Version === undefined) p.rivers.Version = 1;
    p.rivers.Rivers = p.rivers.Rivers.filter(r => r && typeof r === 'object' && !Array.isArray(r));
    p.rivers.Rivers.forEach(r => {       // the compact point form [x, z, width, bedY] is read, the project keeps objects (the studios and the overview edit objects)
      if (!Array.isArray(r.points)) return;
      r.points = r.points.map(pt => {
        if (!Array.isArray(pt)) return pt;
        const a = riverPointArr(pt);
        if (!Number.isFinite(a[0]) || !Number.isFinite(a[1])) return null;
        const o = { x: a[0], z: a[1] };
        if (a[2] !== null) o.width = a[2];
        if (a[3] !== null) o.bedY = a[3];
        return o;
      }).filter(pt => pt && typeof pt === 'object');
    });
    if (!Array.isArray(p.paintStrokes)) p.paintStrokes = [];
    p.paintStrokes.forEach(s => { if (s) delete s._aabb; });
    p.coastWidth = coastWidthOf(p);      // a clamped number; a project saved before the coast width existed takes the default (its re-exports get sloped shores)
    p.altBiomes = (p.altBiomes === null || p.altBiomes === undefined || typeof p.altBiomes !== 'object') ? null : normalizeAltOptions(p.altBiomes);
    p.schema = SCHEMA_VERSION;
    return p;
  }

  /**
   * Spawn / flora zones as the hub edits them: `zones`. The Spawns / Vegetation studios keep their own `customZones`
   * (the exported shape), mirror it into `zones` and adopt hub edits, so the hub reads and writes `zones` only.
   */
  function zonesOf(section) {
    if (!section) return [];
    if (!Array.isArray(section.zones)) section.zones = [];
    return section.zones;
  }

  /** v1 -> v2: studio datum is unchanged (still sea = 0); only the structure is normalised. */
  function migrateProject(raw) {
    const p = normalizeProject(raw);
    return p;
  }

  const DEFAULT_PROJECT = makeDefaultProject();

  function deepClone(obj) {
    return JSON.parse(JSON.stringify(obj));
  }

  function escapeHtml(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  // ---------------------------------------------------------------------------------------------------------------
  // Geometry helpers
  // ---------------------------------------------------------------------------------------------------------------
  /** [x, z] of any point-like object: {x,z}, {X,Z}, {wx,wz}, {x,y} (legacy 2D). */
  function xzOf(p) {
    if (!p) return [0, 0];
    const x = p.x !== undefined ? p.x : (p.X !== undefined ? p.X : (p.wx !== undefined ? p.wx : 0));
    const z = p.z !== undefined ? p.z : (p.Z !== undefined ? p.Z : (p.wz !== undefined ? p.wz : (p.y !== undefined ? p.y : 0)));
    return [Number(x), Number(z)];
  }

  function isPointInPolygon2D(wx, wz, poly) {
    if (!poly || poly.length < 3) return false;
    let inside = false;
    for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
      const xi = poly[i].x !== undefined ? poly[i].x : poly[i].wx;
      const zi = poly[i].z !== undefined ? poly[i].z : (poly[i].wz !== undefined ? poly[i].wz : poly[i].y);
      const xj = poly[j].x !== undefined ? poly[j].x : poly[j].wx;
      const zj = poly[j].z !== undefined ? poly[j].z : (poly[j].wz !== undefined ? poly[j].wz : poly[j].y);
      const intersect = ((zi > wz) !== (zj > wz)) &&
        (wx < ((xj - xi) * (wz - zi)) / ((zj - zi) || 1e-7) + xi);
      if (intersect) inside = !inside;
    }
    return inside;
  }

  function distToSegment2D(px, pz, ax, az, bx, bz) {
    const dx = bx - ax;
    const dz = bz - az;
    const lenSq = dx * dx + dz * dz;
    if (lenSq < 1e-6) return Math.hypot(px - ax, pz - az);
    const t = Math.max(0, Math.min(1, ((px - ax) * dx + (pz - az) * dz) / lenSq));
    return Math.hypot(px - (ax + t * dx), pz - (az + t * dz));
  }

  /** True if segments AB and CD touch or cross. */
  function segmentsIntersect2D(ax, az, bx, bz, cx, cz, dx, dz) {
    const o = (px, pz, qx, qz, rx, rz) => (qx - px) * (rz - pz) - (qz - pz) * (rx - px);
    const onSeg = (px, pz, qx, qz, rx, rz) =>
      Math.min(px, qx) - 1e-9 <= rx && rx <= Math.max(px, qx) + 1e-9 && Math.min(pz, qz) - 1e-9 <= rz && rz <= Math.max(pz, qz) + 1e-9;
    const o1 = o(ax, az, bx, bz, cx, cz);
    const o2 = o(ax, az, bx, bz, dx, dz);
    const o3 = o(cx, cz, dx, dz, ax, az);
    const o4 = o(cx, cz, dx, dz, bx, bz);
    if (((o1 > 0 && o2 < 0) || (o1 < 0 && o2 > 0)) && ((o3 > 0 && o4 < 0) || (o3 < 0 && o4 > 0))) return true;
    if (o1 === 0 && onSeg(ax, az, bx, bz, cx, cz)) return true;
    if (o2 === 0 && onSeg(ax, az, bx, bz, dx, dz)) return true;
    if (o3 === 0 && onSeg(cx, cz, dx, dz, ax, az)) return true;
    if (o4 === 0 && onSeg(cx, cz, dx, dz, bx, bz)) return true;
    return false;
  }

  /** True if the segment A-B has an endpoint inside `poly` or crosses any polygon edge. */
  function segmentIntersectsPolygon(ax, az, bx, bz, poly) {
    if (!poly || poly.length < 3) return false;
    if (isPointInPolygon2D(ax, az, poly) || isPointInPolygon2D(bx, bz, poly)) return true;
    for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
      const [px, pz] = xzOf(poly[j]);
      const [qx, qz] = xzOf(poly[i]);
      if (segmentsIntersect2D(ax, az, bx, bz, px, pz, qx, qz)) return true;
    }
    return false;
  }

  /** True if the circle (centre, radius) overlaps the polygon area. */
  function circleIntersectsPolygon(cx, cz, r, poly) {
    if (!poly || poly.length < 3) return false;
    if (isPointInPolygon2D(cx, cz, poly)) return true;
    for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
      const [px, pz] = xzOf(poly[j]);
      const [qx, qz] = xzOf(poly[i]);
      if (distToSegment2D(cx, cz, px, pz, qx, qz) <= r) return true;
    }
    return false;
  }

  /** True if two polygons overlap (any vertex containment or edge crossing). */
  function polygonsIntersect2D(a, b) {
    if (!a || !b || a.length < 3 || b.length < 3) return false;
    for (const p of a) { const [x, z] = xzOf(p); if (isPointInPolygon2D(x, z, b)) return true; }
    for (const p of b) { const [x, z] = xzOf(p); if (isPointInPolygon2D(x, z, a)) return true; }
    for (let i = 0, j = a.length - 1; i < a.length; j = i++) {
      const [ax, az] = xzOf(a[j]); const [bx, bz] = xzOf(a[i]);
      if (segmentIntersectsPolygon(ax, az, bx, bz, b)) return true;
    }
    return false;
  }

  function distToPolyline2D(px, pz, pts, maxDist = Infinity) {
    if (!Array.isArray(pts) || pts.length === 0) return Infinity;
    if (pts.length === 1) {
      const [x0, z0] = xzOf(pts[0]);
      return Math.hypot(px - x0, pz - z0);
    }
    let minD = Infinity;
    for (let i = 0; i < pts.length - 1; i++) {
      const [ax, az] = xzOf(pts[i]);
      const [bx, bz] = xzOf(pts[i + 1]);

      if (maxDist !== Infinity) {
        const segMinX = Math.min(ax, bx) - maxDist;
        const segMaxX = Math.max(ax, bx) + maxDist;
        const segMinZ = Math.min(az, bz) - maxDist;
        const segMaxZ = Math.max(az, bz) + maxDist;
        if (px < segMinX || px > segMaxX || pz < segMinZ || pz > segMaxZ) continue;
      }

      const d = distToSegment2D(px, pz, ax, az, bx, bz);
      if (d <= maxDist) return d;
      if (d < minD) minD = d;
    }
    return minD;
  }

  function strokeBounds(stroke) {
    if (!stroke) return null;
    if (!stroke._aabb) {
      let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
      const pts = stroke.polygon || stroke.points;
      if (!Array.isArray(pts) || pts.length === 0) return null;
      for (let i = 0; i < pts.length; i++) {
        const [px, pz] = xzOf(pts[i]);
        if (px < minX) minX = px;
        if (px > maxX) maxX = px;
        if (pz < minZ) minZ = pz;
        if (pz > maxZ) maxZ = pz;
      }
      const r = stroke.polygon ? 0 : (stroke.radius || 450);
      // Non-enumerable so JSON snapshots / localStorage never carry a stale bounding box.
      Object.defineProperty(stroke, '_aabb', {
        value: { minX: minX - r, maxX: maxX + r, minZ: minZ - r, maxZ: maxZ + r },
        enumerable: false, writable: true, configurable: true
      });
    }
    return stroke._aabb;
  }

  function isPointInPaintStroke(wx, wz, stroke) {
    if (!stroke) return false;
    const b = strokeBounds(stroke);
    if (!b) return false;
    if (wx < b.minX || wx > b.maxX || wz < b.minZ || wz > b.maxZ) {
      return false;
    }
    if (Array.isArray(stroke.polygon) && stroke.polygon.length >= 3) {
      return isPointInPolygon2D(wx, wz, stroke.polygon);
    }
    if (Array.isArray(stroke.points) && stroke.points.length > 0) {
      const r = stroke.radius || 450;
      if (stroke.points.length === 1) {
        const [px, pz] = xzOf(stroke.points[0]);
        return Math.hypot(wx - px, wz - pz) <= r;
      }
      return distToPolyline2D(wx, wz, stroke.points, r) <= r;
    }
    return false;
  }


  /** Paint strokes whose path touches the region (any point inside, or any segment crossing the boundary). */
  function getPaintStrokesInRegion(proj, polyWorld) {
    if (!polyWorld || polyWorld.length < 3 || !proj || !Array.isArray(proj.paintStrokes)) return [];
    return proj.paintStrokes.filter(s => {
      if (!s) return false;
      if (Array.isArray(s.polygon) && s.polygon.length >= 3) return polygonsIntersect2D(s.polygon, polyWorld);
      const pts = (s.points || []).map(xzOf);
      if (pts.length === 0) return false;
      if (pts.length === 1) return circleIntersectsPolygon(pts[0][0], pts[0][1], s.radius || 450, polyWorld);
      for (let i = 0; i < pts.length - 1; i++) {
        if (segmentIntersectsPolygon(pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1], polyWorld)) return true;
      }
      return false;
    });
  }

  function translatePaintStrokes(strokes, dx, dz) {
    strokes.forEach(s => {
      (s.points || s.polygon || []).forEach(pt => {
        if (pt.x !== undefined) pt.x = Math.round(pt.x + dx);
        if (pt.z !== undefined) pt.z = Math.round(pt.z + dz);
      });
      delete s._aabb;
    });
  }

  /** Small non-blocking toast used by the engine (storage errors, exports, ...). Safe without a DOM. */
  function engineToast(msg, kind) {
    if (typeof document === 'undefined' || !document.body) { try { console.warn('[BetterWorlds]', msg); } catch (e) {} return; }
    let toast = document.getElementById('bw-engine-toast');
    if (!toast) {
      toast = document.createElement('div');
      toast.id = 'bw-engine-toast';
      toast.style.cssText = 'position:fixed; bottom:24px; left:50%; transform:translateX(-50%); max-width:70vw; padding:10px 18px; border-radius:8px; font:600 0.82rem -apple-system,Segoe UI,sans-serif; color:#fff; z-index:2000000; pointer-events:none; transition:opacity 0.3s; box-shadow:0 8px 30px rgba(0,0,0,0.6);';
      document.body.appendChild(toast);
    }
    toast.style.background = kind === 'error' ? 'rgba(220,38,38,0.96)' : (kind === 'warn' ? 'rgba(217,119,6,0.96)' : 'rgba(16,185,129,0.95)');
    toast.textContent = msg;
    toast.style.opacity = '1';
    clearTimeout(toast._timer);
    toast._timer = setTimeout(() => { toast.style.opacity = '0'; }, kind === 'error' ? 7000 : 3500);
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 1. Persistent shared world state
  // ---------------------------------------------------------------------------------------------------------------
  class WorldStateManager {
    constructor() {
      this.state = Object.assign({}, DEFAULT_STATE);
      this.listeners = [];
      this.load();

      if (typeof window !== 'undefined') {
        window.addEventListener('storage', (e) => {
          if (e.key === STORAGE_KEY && e.newValue) {
            try {
              const incoming = JSON.parse(e.newValue);
              this.state = Object.assign({}, this.state, this._clean(incoming));
              this.notify();
            } catch (err) {
              console.error('[WorldState] Failed to parse storage update:', err);
            }
          }
        });
      }
    }

    /** Older builds stored the sea offset as seaLevelAdjustment (0..1) and/or a rounded seaLevel. One truth now: seaLevel in metres. */
    _clean(s) {
      const out = Object.assign({}, s);
      if (typeof out.seaLevelAdjustment === 'number' && isFinite(out.seaLevelAdjustment) &&
          (typeof out.seaLevel !== 'number' || out.seaLevel === 0) && Math.abs(out.seaLevelAdjustment - 0.5) > 1e-9) {
        out.seaLevel = (out.seaLevelAdjustment - 0.5) * 400.0;
      }
      delete out.seaLevelAdjustment;
      if (out.backdropMode === 'heightmap' || !out.backdropMode) out.backdropMode = 'biomes';
      // World size: the game clamps world.json to these ranges (A3.1), so the Studio never holds a value the game would change.
      if (out.worldSize !== undefined) out.worldSize = clampWorldRadius(out.worldSize);
      if (out.edgeSize !== undefined) out.edgeSize = clampEdgeSize(out.edgeSize);
      if (out.worldLayout !== undefined && !WORLD_LAYOUTS.includes(out.worldLayout)) out.worldLayout = 'scaled';
      // Better Continents' keys: always complete and clamped (a new object every time, so caches keyed on it see the change)
      if (out.bcKeys !== undefined && out.bcKeys !== null) out.bcKeys = bcKeysClean(out.bcKeys);
      if (out.cfgPassthrough !== undefined && out.cfgPassthrough !== null) {
        out.cfgPassthrough = Array.isArray(out.cfgPassthrough)
          ? out.cfgPassthrough.filter(p => p && typeof p.key === 'string' && p.key.trim() !== '' && !/[=\r\n]/.test(p.key)).map(p => ({ key: p.key.trim(), value: String(p.value == null ? '' : p.value).replace(/[\r\n]+/g, ' ').trim() })).slice(0, 256)
          : null;
      }
      return out;
    }

    load() {
      if (typeof localStorage === 'undefined') return;
      try {
        const raw = localStorage.getItem(STORAGE_KEY);
        if (raw) {
          const parsed = JSON.parse(raw);
          this.state = Object.assign({}, DEFAULT_STATE, this._clean(parsed));
        }
      } catch (e) {
        console.warn('[WorldState] Using default state:', e);
      }
    }

    save() {
      if (typeof localStorage === 'undefined') return;
      try {
        localStorage.setItem(STORAGE_KEY, JSON.stringify(this.state));
      } catch (e) {
        console.warn('[WorldState] Error saving state:', e);
        engineToast('Could not save world settings to browser storage: ' + (e && e.name ? e.name : e), 'error');
      }
    }

    get() {
      return Object.assign({}, this.state);
    }

    set(partial) {
      const changed = this._clean(Object.assign({}, partial));
      this.state = Object.assign({}, this.state, changed);
      this.save();
      this.notify(changed);
    }

    addListener(fn) {
      if (typeof fn === 'function') this.listeners.push(fn);
    }

    removeListener(fn) {
      this.listeners = this.listeners.filter(l => l !== fn);
    }

    notify(changed) {
      for (const listener of this.listeners.slice()) {
        const t0 = bwNow();
        try { listener(this.state, changed); } catch (err) { console.error(err); }
        const ms = bwNow() - t0;
        if (ms > 500) StudioDiag.mark('warn', 'state.notify.slowListener', { ms: Math.round(ms), listener: String(listener).slice(0, 200) });
      }
    }
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 1B. Shared project store with raster-aware undo/redo & clipboard
  // ---------------------------------------------------------------------------------------------------------------
  const UNDO_LIMIT = 60;

  class ProjectStoreManager {
    constructor() {
      this.data = deepClone(DEFAULT_PROJECT);
      this.listeners = [];
      this.undoStack = [];   // { json, patches: [rasterPatch], rasterSet: {before, after} | null }
      this.redoStack = [];
      this.clipboard = null;
      this.version = 0;      // bumps on every change; part of the backdrop cache key
      this.saveVersion = 0;  // bumps on every save() = a COMMITTED edit (a live drag only touch()es); the rivers' share of the backdrop key follows it
      this.lastSaveError = null;
      this._lastQuotaToast = 0;
      this._silent = 0;
      this.load();

      if (typeof window !== 'undefined') {
        window.addEventListener('storage', (e) => {
          if (e.key === PROJECT_KEY && e.newValue) {
            try {
              this.data = migrateProject(JSON.parse(e.newValue));
              this.undoStack = [];
              this.redoStack = [];
              this.notify();
            } catch (err) {
              console.error('[ProjectStore] Storage sync error:', err);
            }
          }
        });
      }
    }

    load() {
      if (typeof localStorage === 'undefined') return;
      try {
        const raw = localStorage.getItem(PROJECT_KEY);
        if (raw) {
          // Missing sections become EMPTY (never demo content); old schemas are normalised.
          this.data = migrateProject(JSON.parse(raw));
        }
      } catch (e) {
        console.warn('[ProjectStore] Using default project data:', e);
      }
    }

    /** Persist + notify. `recordHistory` is accepted for backwards compatibility (history is explicit via snapshot()). */
    save(/* recordHistory */) {
      this.version++;
      this.saveVersion++;
      this._persist();
      this.notify();
    }

    _persist() {
      if (typeof localStorage === 'undefined') return;
      try {
        localStorage.setItem(PROJECT_KEY, JSON.stringify(this.data));
        this.lastSaveError = null;
      } catch (e) {
        this.lastSaveError = e;
        console.warn('[ProjectStore] Save error:', e);
        const now = Date.now();
        if (now - this._lastQuotaToast > 8000) {
          this._lastQuotaToast = now;
          const quota = e && (e.name === 'QuotaExceededError' || e.code === 22);
          engineToast(quota
            ? 'Browser storage is full: your latest edits are NOT saved. Export the project (Project tab) and clear old paint strokes.'
            : 'Could not save the project to browser storage: ' + (e && e.message ? e.message : e), 'error');
        }
        if (typeof window !== 'undefined' && typeof CustomEvent === 'function') {
          try { window.dispatchEvent(new CustomEvent('betterworlds:save_error', { detail: { error: String(e && e.name || e) } })); } catch (x) {}
        }
      }
    }

    /** Mark the project changed without persisting (used by live drags so caches can see it). */
    touch() { this.version++; }

    /**
     * Push an undo point (project JSON + any raster edits recorded until the next snapshot).
     * A snapshot identical to the previous one is dropped, so click-only interactions don't flood the stack.
     */
    snapshot() {
      const t0 = bwNow();
      const json = JSON.stringify(this.data);
      const top = this.undoStack[this.undoStack.length - 1];
      const dup = top && top.json === json && top.patches.length === 0 && !top.rasterSet && !top.deltaSet && !(top.deltaPatches && top.deltaPatches.length);
      StudioDiag.mark('info', 'snapshot', {
        ms: Math.round(bwNow() - t0), bytes: json.length * 2, dup: !!dup, depthBefore: this.undoStack.length,
        stack: (new Error().stack || '').split('\n').slice(1, 6).join(' | ')
      });
      if (dup) return top;
      const entry = { json, patches: [], rasterSet: null };
      this.undoStack.push(entry);
      if (this.undoStack.length > UNDO_LIMIT) this.undoStack.shift();
      this.redoStack = [];
      return entry;
    }

    /** The entry raster edits made right now should be attached to (the newest undo point). */
    currentUndoEntry() {
      if (this.undoStack.length === 0) this.snapshot();
      return this.undoStack[this.undoStack.length - 1];
    }

    /** Rough retained bytes of the undo/redo stacks (diagnostics only): every typed-array buffer plus each entry's JSON string. */
    estimateUndoBytes() {
      let bytes = 0;
      const addRaster = (r) => { if (!r) return; if (r.elev) bytes += r.elev.byteLength; if (r.biome) bytes += r.biome.byteLength; };
      const addPatches = (arr) => { if (!Array.isArray(arr)) return; for (const p of arr) { if (p && p.elev) bytes += p.elev.byteLength; if (p && p.biome) bytes += p.biome.byteLength; } };
      for (const entry of this.undoStack.concat(this.redoStack)) {
        if (!entry) continue;
        bytes += (entry.json ? entry.json.length * 2 : 0);
        addPatches(entry.patches);
        addPatches(entry.deltaPatches);
        if (entry.rasterSet) { addRaster(entry.rasterSet.before); addRaster(entry.rasterSet.after); }
      }
      return bytes;
    }

    undo() {
      if (this.undoStack.length === 0) return false;
      const entry = this.undoStack.pop();
      const redo = { json: JSON.stringify(this.data), patches: [], rasterSet: entry.rasterSet, deltaSet: entry.deltaSet, deltaPatches: [] };
      TerrainGenerator.applyUndoEntry(entry, redo, 'undo');
      this.redoStack.push(redo);
      this.data = migrateProject(JSON.parse(entry.json));
      this.save();
      return true;
    }

    redo() {
      if (this.redoStack.length === 0) return false;
      const entry = this.redoStack.pop();
      const undo = { json: JSON.stringify(this.data), patches: [], rasterSet: entry.rasterSet, deltaSet: entry.deltaSet, deltaPatches: [] };
      TerrainGenerator.applyUndoEntry(entry, undo, 'redo');
      this.undoStack.push(undo);
      this.data = migrateProject(JSON.parse(entry.json));
      this.save();
      return true;
    }

    get() {
      return this.data;
    }

    updateSection(section, val, recordUndo = true) {
      if (recordUndo) this.snapshot();
      this.data[section] = val;
      this.save();
    }

    /**
     * Replace every module (mountains, lakes, routes, towns, locations, layers, oceans, weather, spawns, flora, paint) with an EMPTY project of the
     * given name, keeping the world settings and the terrain raster. Undoable. The caller then fills it (e.g. "Load from Game") and calls save().
     */
    replaceModules(name) {
      this.snapshot();
      const fresh = emptyProject();
      fresh.projectName = name || this.data.projectName || 'Imported World';
      if (this.data.coastWidth !== undefined) fresh.coastWidth = this.data.coastWidth;       // a terrain setting like the world settings: it stays
      this.data = normalizeProject(fresh);
      this.version++;
      return this.data;
    }

    /** Reset the project AND the terrain raster to the shipped defaults (undoable). */
    resetToDefault() {
      this.snapshot();
      this.data = deepClone(DEFAULT_PROJECT);
      TerrainGenerator.replaceRaster(null);
      if (TerrainGenerator.deltaLayer) TerrainGenerator.setDeltaLayer(null);      // the terrain delta layer belongs to the world that is being replaced
      if (TerrainGenerator.altLayer) TerrainGenerator.setAltLayer(null);          // so does the alt-biome overlay
      if (HAZARD_KINDS.some(k => TerrainGenerator.hazardLayers()[k])) TerrainGenerator.setHazardLayers(null);   // and the heat / cold / lava maps
      if (bcMapsLib()) bcMapsLib().reset();                                        // and Better Continents' other maps (bc_maps.js)
      this.save();
    }

    /**
     * Create a fresh world.
     * options.silent: persist but do not notify listeners (the caller reloads the page so open sub-studios
     * cannot write their stale state back into the new world).
     */
    createNewWorld(options = {}) {
      this.snapshot();
      const radius = clampWorldRadius(options.worldSize || options.radius || WORLD_RADIUS_VANILLA);
      const edge = clampEdgeSize(options.edgeSize != null ? options.edgeSize : State.get().edgeSize);
      const name = options.name || options.projectName || 'New World';
      const seed = options.seed || options.worldSeed || ('Valheim_' + Math.floor(1000 + Math.random() * 9000));
      const archetype = options.archetype || 'blank';
      const r = (f) => Math.round(radius * f);
      const stamp = Date.now();

      const cleanProject = emptyProject();
      cleanProject.projectName = name;

      if (archetype === 'mountains' || archetype === 'pangea') {
        cleanProject.mountains.ranges.push({
          id: 'range_' + stamp, name: 'Titan Spine', enabled: true,
          width: Math.max(300, r(0.1)), maxHeight: 420, sharpness: 1.2, jaggedness: 0.2,
          nodes: [
            { x: -r(0.35), z: r(0.2), height: 300 },
            { x: 0, z: r(0.32), height: 420 },
            { x: r(0.35), z: r(0.18), height: 330 }
          ]
        });
      }

      if (archetype === 'polar_volcanic') {
        cleanProject.oceans.currents.push({
          id: 'current_polar_' + stamp, name: 'Arctic Polar Pack Drift', speed: 3.2, width: r(0.12), color: '#38bdf8',
          points: [{ x: -r(0.65), z: r(0.72) }, { x: 0, z: r(0.82) }, { x: r(0.65), z: r(0.72) }]
        });
        cleanProject.oceans.currents.push({
          id: 'current_ash_' + stamp, name: 'Boiling Ashlands Thermal Flow', speed: 4.0, width: r(0.14), color: '#ff4500',
          points: [{ x: -r(0.65), z: -r(0.72) }, { x: 0, z: -r(0.82) }, { x: r(0.65), z: -r(0.72) }]
        });
        cleanProject.weather.squalls.push({
          id: 'squall_blizzard_' + stamp, name: 'Deep North Whiteout', type: 'blizzard',
          x: 0, z: r(0.75), vx: 12, vz: -4, radius: r(0.2)
        });
      }

      if (archetype === 'kingdoms') {
        cleanProject.towns.Towns.push({
          Id: 'town_capital_' + stamp, TownName: 'Origin Keep', Center: { x: -r(0.16), y: 35, z: 0 }, Radius: 90,
          SpawnNPCs: true, IsHostileStronghold: false, IsLiberated: true, StrongholdFaction: 'Greydwarf', GuardCount: 4, CitizenCount: 8, Buildings: []
        });
        cleanProject.towns.Towns.push({
          Id: 'town_port_' + stamp, TownName: 'Valgard Harbor', Center: { x: r(0.22), y: 32, z: r(0.14) }, Radius: 85,
          SpawnNPCs: true, IsHostileStronghold: false, IsLiberated: true, StrongholdFaction: 'Greydwarf', GuardCount: 3, CitizenCount: 6, Buildings: []
        });
        cleanProject.routes.Routes.push({
          Id: 'route_highway_' + stamp, Name: "King's Highway", RouteName: "King's Highway", Style: 1, Theme: 'Royal', Width: 5.0,
          ColorHex: '#fbbf24', MaxGrade: 0.2, AutoBridges: true, Enabled: true,
          StartPoint: { x: -r(0.16), y: 35, z: 0 }, EndPoint: { x: r(0.22), y: 32, z: r(0.14) },
          Waypoints: [
            { x: -r(0.16), y: 35, z: 0 }, { x: 0, y: 38, z: r(0.08) }, { x: r(0.22), y: 32, z: r(0.14) }
          ]
        });
        cleanProject.locations.cairnWaymarkers.push(
          { id: 'cairn_1', name: 'Origin Marker', x: -r(0.16), y: 5, z: 0, hasBeaconLight: true },
          { id: 'cairn_2', name: 'Midway Cairn', x: 0, y: 8, z: r(0.08), hasBeaconLight: true },
          { id: 'cairn_3', name: 'Harbor Cairn', x: r(0.22), y: 2, z: r(0.14), hasBeaconLight: true }
        );
      }

      this.data = normalizeProject(cleanProject);
      TerrainGenerator.replaceRaster(null);
      if (TerrainGenerator.deltaLayer) TerrainGenerator.setDeltaLayer(null);
      if (TerrainGenerator.altLayer) TerrainGenerator.setAltLayer(null);
      if (HAZARD_KINDS.some(k => TerrainGenerator.hazardLayers()[k])) TerrainGenerator.setHazardLayers(null);
      if (BC_LAYER_KINDS.some(k => TerrainGenerator.bcLayers()[k])) TerrainGenerator.setBcLayers(null);
      if (bcMapsLib()) bcMapsLib().reset();             // the spawn / vegetation / paint / moss / terrain / forest maps and the mask (bc_maps.js)

      const stateUpdates = {
        worldSize: radius,
        edgeSize: edge,
        worldLayout: 'scaled',         // a world made in the Studio gets the scaled layout (world.json "Layout")
        loadedWorldSize: null,         // no world is loaded from the game any more
        worldSeed: seed,
        blankCanvas: (archetype === 'blank'),
        blankElevation: (options.baselineElevation != null ? Number(options.baselineElevation) : -15),
        seaLevel: 0,
        heightmapAmount: 1.0,
        bcKeys: null,                  // a new world starts with every Better Continents key at what a missing key means
        cfgPassthrough: null,
        noiseStack: null               // and without Better Continents' noise stack (section 4I)
      };

      if (archetype === 'blank') {
        stateUpdates.continentSize = 0.05;
        stateUpdates.mountainsAmount = 0.0;
        stateUpdates.rivers = false;
        stateUpdates.highTerrain = false;
      } else if (archetype === 'pangea') {
        stateUpdates.continentSize = 0.85;
        stateUpdates.mountainsAmount = 0.8;
        stateUpdates.rivers = true;
      } else if (archetype === 'mountains') {
        stateUpdates.continentSize = 0.7;
        stateUpdates.mountainsAmount = 0.9;
        stateUpdates.rivers = true;
      } else {
        stateUpdates.continentSize = 0.52;
        stateUpdates.mountainsAmount = 0.55;
        stateUpdates.rivers = true;
      }

      State.set(stateUpdates);
      TerrainGenerator.invalidateCache();
      this.version++;
      this._persist();
      if (!options.silent) this.notify();
      return this.data;
    }

    setClipboard(payload) {
      this.clipboard = payload;
      if (typeof localStorage === 'undefined') return;
      try {
        // Heavy typed arrays / canvases stay in memory only (cross-tab paste carries entities, not terrain).
        const serializable = Object.assign({}, payload);
        if (serializable.mapChunk) {
          serializable.mapChunk = {
            cx: serializable.mapChunk.cx, cz: serializable.mapChunk.cz,
            pW: serializable.mapChunk.pW, pH: serializable.mapChunk.pH,
            polyWorld: serializable.mapChunk.polyWorld, terrainNotShared: true
          };
        }
        localStorage.setItem(CLIPBOARD_KEY, JSON.stringify(serializable));
      } catch (e) { /* clipboard is best-effort */ }
    }

    getClipboard() {
      if (this.clipboard) return this.clipboard;
      if (typeof localStorage === 'undefined') return null;
      try {
        const raw = localStorage.getItem(CLIPBOARD_KEY);
        return raw ? JSON.parse(raw) : null;
      } catch (e) {
        return null;
      }
    }

    addListener(fn) {
      if (typeof fn === 'function') this.listeners.push(fn);
    }

    removeListener(fn) {
      this.listeners = this.listeners.filter(l => l !== fn);
    }

    notify() {
      this.version++;
      StudioDiag.mark('info', 'project.notify', { listeners: this.listeners.length, stack: (new Error().stack || '').split('\n').slice(2, 6).join(' | ') });
      for (const fn of this.listeners.slice()) {
        const t0 = bwNow();
        try { fn(this.data); } catch (e) { console.error(e); }
        const ms = bwNow() - t0;
        if (ms > 500) StudioDiag.mark('warn', 'project.notify.slowListener', { ms: Math.round(ms), listener: String(fn).slice(0, 200) });
      }
    }
  }

  const State = new WorldStateManager();
  const ProjectStore = new ProjectStoreManager();

  // --- 2. Fast Deterministic Procedural Noise & Terrain Generator ---
  class FastNoise {
    constructor(seedStr = 'BetterWorlds') {
      this.seed = this.hashString(String(seedStr));
      this.perm = new Uint8Array(512);
      this.initPermutation();
    }

    hashString(str) {
      let hash = 2166136261;
      for (let i = 0; i < str.length; i++) {
        hash ^= str.charCodeAt(i);
        hash = Math.imul(hash, 16777619);
      }
      return hash >>> 0;
    }

    initPermutation() {
      const p = new Uint8Array(256);
      for (let i = 0; i < 256; i++) p[i] = i;
      let s = this.seed;
      for (let i = 255; i > 0; i--) {
        s = (Math.imul(s, 1103515245) + 12345) & 0x7fffffff;
        const j = s % (i + 1);
        const temp = p[i];
        p[i] = p[j];
        p[j] = temp;
      }
      for (let i = 0; i < 512; i++) {
        this.perm[i] = p[i & 255];
      }
    }

    grad(hash, x, y) {
      const h = hash & 7;
      const u = h < 4 ? x : y;
      const v = h < 4 ? y : x;
      return ((h & 1) ? -u : u) + ((h & 2) ? -2.0 * v : 2.0 * v);
    }

    noise2D(x, y) {
      const X = Math.floor(x) & 255;
      const Y = Math.floor(y) & 255;
      const xf = x - Math.floor(x);
      const yf = y - Math.floor(y);

      const u = xf * xf * xf * (xf * (xf * 6 - 15) + 10);
      const v = yf * yf * yf * (yf * (yf * 6 - 15) + 10);

      const A = this.perm[X] + Y;
      const B = this.perm[X + 1] + Y;

      const g00 = this.grad(this.perm[A], xf, yf);
      const g10 = this.grad(this.perm[B], xf - 1, yf);
      const g01 = this.grad(this.perm[A + 1], xf, yf - 1);
      const g11 = this.grad(this.perm[B + 1], xf - 1, yf - 1);

      const x1 = g00 + u * (g10 - g00);
      const x2 = g01 + u * (g11 - g01);

      return x1 + v * (x2 - x1);
    }

    fBm(x, y, octaves = 4, lacunarity = 2.0, gain = 0.5) {
      let sum = 0;
      let amp = 1.0;
      let freq = 1.0;
      let maxAmp = 0;
      for (let i = 0; i < octaves; i++) {
        sum += this.noise2D(x * freq, y * freq) * amp;
        maxAmp += amp;
        freq *= lacunarity;
        amp *= gain;
      }
      return sum / maxAmp;
    }

    ridgedNoise(x, y, octaves = 3) {
      let sum = 0;
      let amp = 1.0;
      let freq = 1.0;
      let weight = 1.0;
      for (let i = 0; i < octaves; i++) {
        let n = Math.abs(this.noise2D(x * freq, y * freq));
        n = 1.0 - n;
        n = n * n;
        sum += n * amp * weight;
        weight = Math.min(1.0, n * 2.0);
        freq *= 2.1;
        amp *= 0.5;
      }
      return sum;
    }
  }

  // Classic improved Perlin noise (fixed permutation, world-independent) used for the mountain "crag" term,
  // mirroring the shape (not the exact values) of UnityEngine.Mathf.PerlinNoise which the game uses there.
  const PERLIN_PERM = (function () {
    const p = [151,160,137,91,90,15,131,13,201,95,96,53,194,233,7,225,140,36,103,30,69,142,8,99,37,240,21,10,23,190,6,148,247,120,234,75,0,26,197,62,94,252,219,203,117,35,11,32,57,177,33,88,237,149,56,87,174,20,125,136,171,168,68,175,74,165,71,134,139,48,27,166,77,146,158,231,83,111,229,122,60,211,133,230,220,105,92,41,55,46,245,40,244,102,143,54,65,25,63,161,1,216,80,73,209,76,132,187,208,89,18,169,200,196,135,130,116,188,159,86,164,100,109,198,173,186,3,64,52,217,226,250,124,123,5,202,38,147,118,126,255,82,85,212,207,206,59,227,47,16,58,17,182,189,28,42,223,183,170,213,119,248,152,2,44,154,163,70,221,153,101,155,167,43,172,9,129,22,39,253,19,98,108,110,79,113,224,232,178,185,112,104,218,246,97,228,251,34,242,193,238,210,144,12,191,179,162,241,81,51,145,235,249,14,239,107,49,192,214,31,181,199,106,157,184,84,204,176,115,121,50,45,127,4,150,254,138,236,205,93,222,114,67,29,24,72,243,141,128,195,78,66,215,61,156,180];
    const perm = new Uint8Array(512);
    for (let i = 0; i < 512; i++) perm[i] = p[i & 255];
    return perm;
  })();

  function perlin01(x, y) {
    const P = PERLIN_PERM;
    const X = Math.floor(x) & 255, Y = Math.floor(y) & 255;
    x -= Math.floor(x); y -= Math.floor(y);
    const fade = (t) => t * t * t * (t * (t * 6 - 15) + 10);
    const u = fade(x), v = fade(y);
    const grad = (h, gx, gy) => { const k = h & 3; return (k === 0 ? gx + gy : k === 1 ? -gx + gy : k === 2 ? gx - gy : -gx - gy); };
    const A = P[X] + Y, B = P[X + 1] + Y;
    const n = (1 - v) * ((1 - u) * grad(P[A], x, y) + u * grad(P[B], x - 1, y)) +
              v * ((1 - u) * grad(P[A + 1], x, y - 1) + u * grad(P[B + 1], x - 1, y - 1));
    return Math.max(0, Math.min(1, n * 0.5 + 0.5));
  }



  /**
   * The game's CragNoise (BetterWorlds.Mountains.MountainSet): deterministic 2D gradient noise from integer hashing, frequency 0.012.
   * Same constants and operation order as the C#, so the preview's crags are the game's crags. Roughly -1..1.
   */
  const cragNoise = (function () {
    const FREQ = 0.012;
    const fade = (t) => t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
    const hash = (x, z) => {
      let h = (Math.imul(x, 0x9E3779B1) ^ Math.imul(z, 0x85EBCA77)) >>> 0;
      h = (h ^ (h >>> 15)) >>> 0;
      h = Math.imul(h, 0x2C1B3C6D) >>> 0;
      h = (h ^ (h >>> 12)) >>> 0;
      h = Math.imul(h, 0x297A2D39) >>> 0;
      h = (h ^ (h >>> 15)) >>> 0;
      return h;
    };
    const grad = (h, x, z) => {
      switch (h & 7) {
        case 0: return x + z;
        case 1: return -x + z;
        case 2: return x - z;
        case 3: return -x - z;
        case 4: return x;
        case 5: return -x;
        case 6: return z;
        default: return -z;
      }
    };
    function sampleAt(x, z, freq) {
      const px = x * freq + 123.4, pz = z * freq + 567.8;
      const fxFloor = Math.floor(px), fzFloor = Math.floor(pz);
      const xi = fxFloor | 0, zi = fzFloor | 0;
      const fx = px - fxFloor, fz = pz - fzFloor;
      const u = fade(fx), v = fade(fz);
      const n00 = grad(hash(xi, zi), fx, fz);
      const n10 = grad(hash(xi + 1, zi), fx - 1.0, fz);
      const n01 = grad(hash(xi, zi + 1), fx, fz - 1.0);
      const n11 = grad(hash(xi + 1, zi + 1), fx - 1.0, fz - 1.0);
      const nx0 = n00 + u * (n10 - n00), nx1 = n01 + u * (n11 - n01);
      const n = nx0 + v * (nx1 - nx0);
      return n < -1.0 ? -1.0 : (n > 1.0 ? 1.0 : n);
    }
    function cragNoise(x, z) { return sampleAt(x, z, FREQ); }
    cragNoise.sampleAt = sampleAt;
    cragNoise.ridgedFbm = function (x, z) {
      const wx = x + sampleAt(x + 31.7, z - 19.3, 0.0014) * 140;
      const wz = z + sampleAt(x - 47.1, z + 63.9, 0.0014) * 140;
      let sum = 0, amp = 0.50, weight = 1, freq = 0.0018;
      for (let o = 0; o < 5; o++) {
        const n = sampleAt(wx, wz, freq);
        let r = 1 - Math.abs(n);
        r = r * r;
        r *= weight;
        weight = r * 1.85;
        if (weight < 0.15) weight = 0.15;
        else if (weight > 1) weight = 1;
        sum += r * amp;
        freq *= 2.12;
        amp *= 0.48;
      }
      return sum < 0 ? 0 : (sum > 1 ? 1 : sum);
    };
    return cragNoise;
  })();


  /**
   * The game's LakeBowl.Target / TargetWithLip (BetterWorlds.Lakes): the ground height an excavated or worldgen-carved lake leaves at distance `dist` from its centre.
   */
  function lakeBowlTarget(dist, radius, waterLevel, bedDepth, ground, lipHeight) {
    const RIM_DEPTH = 0.2, LIP_HEIGHT = (lipHeight != null ? lipHeight : 0.35), LIP_RISE = 4, SHELF = 1.35;
    if (dist < radius) {
      const norm = dist / radius;
      const bowl = 0.5 * (1 + Math.cos(norm * Math.PI));
      return (waterLevel - RIM_DEPTH) - bedDepth * bowl;
    }
    const outer = radius * SHELF;
    if (dist >= outer) return ground;
    const t = (dist - radius) / (outer - radius);
    const sm = t * t * (3 - 2 * t);
    let r = (dist - radius) / LIP_RISE;
    r = r < 0 ? 0 : (r > 1 ? 1 : r);
    r = r * r * (3 - 2 * r);
    const lip = (waterLevel - RIM_DEPTH) + (LIP_HEIGHT + RIM_DEPTH) * r;
    return lip + (ground - lip) * sm;
  }
  function lakeBasinShoreFactor(dx, dz, cx, cz) {
    const ang = Math.atan2(dz, dx);
    const seed = cx * 0.0173 + cz * 0.0291;
    const w = 0.55 * Math.sin(ang * 2 + seed)
            + 0.30 * Math.sin(ang * 3 - seed * 1.7)
            + 0.15 * Math.sin(ang * 5 + seed * 2.3);
    return 1 + 0.16 * w;
  }
  // ---------------------------------------------------------------------------------------------------------------
  // 2c. Polar rings: a port of BetterOceans' PolarWorldgen.cs (and vanilla WorldGenerator.IsAshlands / IsDeepnorth / GetAshlandsOceanGradient).
  //     ABSOLUTE metres. +Z is north (Deep North), -Z south (Ashlands).
  //     LAYOUT SCALING (contract A3.1, same numbers as the game's layout transpilers, BC10 WorldSizeHelper.Layout): with the "scaled" layout the ring
  //     radius (12000) and the ring centre offset (+-4000) are multiplied by the layout ratio k = WorldRadius / 10000 (a float for the Ashlands fields,
  //     a double for the Deep North constants, exactly as the transpilers write them). NOT scaled: the 100 m WorldAngle wobble, the 300 m boiling
  //     gradient, the 250 m blend, the -28 m floor. k defaults to the ratio of the current project, so a page that calls a function without k gets the
  //     rings of the world it shows.
  // ---------------------------------------------------------------------------------------------------------------
  const Polar = (() => {
    const ASH_MIN = 12000, ASH_Y_OFFSET = -4000, DN_MIN = 12000, DN_Y_OFFSET = 4000;
    const BLEND_M = 250;          // PolarWorldgen.BlendMetres: land is blended down to the floor over this distance past the ring
    const FLOOR_Y = -28;          // PolarWorldgen.FloorY (absolute world Y)
    const SEA_Y_ABS = 30;         // PolarWorldgen.SeaLevelY
    const f = Math.fround;
    const kOf = (k) => (k === undefined || k === null) ? layoutRatio(State.state) : k;
    // WorldGenerator.WorldAngle: (float)Math.Sin((float)((double)(float)Math.Atan2(wx, wy) * 20.0))
    const worldAngle = (x, z) => f(Math.sin(f(Math.atan2(x, z)) * 20));
    return {
      BLEND_M, FLOOR_Y, SEA_Y_ABS, ASH_MIN, ASH_Y_OFFSET, DN_MIN, DN_Y_OFFSET,
      worldAngle,
      /** The layout ratio of the current project (WorldRadius / 10000 for the scaled layout, 1 for vanilla). */
      ratio: () => layoutRatio(State.state),
      /** Signed distance (m) past the Ashlands ring: > 0 = inside the Ashlands (WorldGenerator.IsAshlands). k = layout ratio. */
      ashlandsRing(x, z, k) {
        k = kOf(k);
        const zc = z + f(ASH_Y_OFFSET * k);
        return Math.sqrt(x * x + zc * zc) - (f(ASH_MIN * k) + worldAngle(x, z) * 100);
      },
      /** Signed distance (m) past the Deep North ring (WorldGenerator.IsDeepnorth). */
      deepNorthRing(x, z, k) {
        k = kOf(k);
        const zc = z + DN_Y_OFFSET * k;
        return Math.sqrt(x * x + zc * zc) - (DN_MIN * k + worldAngle(x, z) * 100);
      },
      /** WorldGenerator.GetAshlandsOceanGradient: the boiling-sea heat starts at 0 and reaches 1 after 300 m (note: the wobble uses z + offset). */
      ashlandsGradient(x, z, k) {
        k = kOf(k);
        const zc = z + f(ASH_Y_OFFSET * k);
        return (Math.sqrt(x * x + zc * zc) - (f(ASH_MIN * k) + worldAngle(x, zc) * 100)) / 300;
      },
      /**
       * The height multiplier of vanilla's CreateAshlandsGap x CreateDeepNorthGap: 1 away from the rings, 0 ON a ring, smoothstep over GAP_M (400 m, not scaled)
       * on both sides, so the land is cut by a narrow strait around each ring. The game multiplies every biome height by it (GetBiomeHeight).
       */
      GAP_M: 400,
      gap(x, z, k) {
        const sm = (d) => { const v = Math.min(1, Math.abs(d) / 400); return v * v * (3 - 2 * v); };
        const a = this.ashlandsRing(x, z, k), n = this.deepNorthRing(x, z, k);
        return sm(a) * sm(n);
      },
      /** 0 at the ring, 1 at BLEND_M inside it (smoothstep). */
      blend(r) {
        if (r <= 0) return 0;
        const t = r / BLEND_M;
        return t >= 1 ? 1 : t * t * (3 - 2 * t);
      },
      /** The height after polar removal, absolute world Y in and out: land is pushed down toward FLOOR_Y, never raised. */
      lower(hAbs, x, z, rmAsh, rmNorth, k) {
        k = kOf(k);
        let h = hAbs;
        if (rmAsh) { const w = this.blend(this.ashlandsRing(x, z, k)); if (w > 0) h += (Math.min(h, FLOOR_Y) - h) * w; }
        if (rmNorth) { const w = this.blend(this.deepNorthRing(x, z, k)); if (w > 0) h += (Math.min(h, FLOOR_Y) - h) * w; }
        return h;
      },
      /**
       * The label rule inside a removed ring (WorldGenPolarPatch): a removed biome's own label, or anything past the blend band, is Ocean; inside the
       * band a point keeps the label it came with while it is still dry land (final height above sea level). Returns true when the point must be Ocean.
       * `elevStudio` is the FINAL height in the studio datum (sea level = 0).
       */
      removedMakesOcean(x, z, elevStudio, rmAsh, rmNorth, k) {
        k = kOf(k);
        if (rmAsh) { const r = this.ashlandsRing(x, z, k); if (r > 0 && (r >= BLEND_M || elevStudio <= 0)) return true; }
        if (rmNorth) { const r = this.deepNorthRing(x, z, k); if (r > 0 && (r >= BLEND_M || elevStudio <= 0)) return true; }
        return false;
      },
      /** Water tint at a point: ash = boiling-red share 0..1 (gradient, only where Ashlands exist), ice = Deep North polar water. Removed poles never tint. */
      waterTint(x, z, rmAsh, rmNorth, ashTint, k) {
        k = kOf(k);
        let ash = 0, ice = false;
        if (!rmAsh && ashTint !== false) { const g = this.ashlandsGradient(x, z, k); if (g > 0) ash = g >= 1 ? 1 : g; }
        // vanilla tests IsAshlands first: inside the Ashlands ring (also where Ashlands were removed) the water is never Deep North ice
        if (!rmNorth && this.deepNorthRing(x, z, k) > 0 && !(this.ashlandsRing(x, z, k) > 0)) ice = true;
        return { ash, ice };
      }
    };
  })();

  /** The polar flags the whole studio agrees on (the same rule GameExport uses): the oceans block of the project, else its config, or the shared state. */
  function polarFlags(proj, state) {
    const O = proj && proj.oceans;
    const ra = (O && O.RemoveAshlands !== undefined) ? !!O.RemoveAshlands : !!(O && O.config && O.config.RemoveAshlands);
    const rn = (O && O.RemoveDeepNorth !== undefined) ? !!O.RemoveDeepNorth : !!(O && O.config && O.config.RemoveDeepNorth);
    const ashTint = !(O && O.config && O.config.AshlandsWaterEnabled === false);
    return { ash: ra || !!(state && state.removeAshlands), north: rn || !!(state && state.removeDeepNorth), ashTint };
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 3. World generator: elevation raster (float, undoable), biomes & topography
  // ---------------------------------------------------------------------------------------------------------------
  const RASTER_RES = 1024;           // working resolution of a baked / imported raster
  const OCEAN_EDIT_ELEV = -80.0;     // elevation "Delete region" writes (studio datum)
  const OCEAN_BIOME_RGB = [0, 0, 255];

  // ---- the river carve (WATER-DESIGN 3.3.3): its JavaScript twin is river-builder/river_carve.js, the one copy (owned by Water; parity-tested
  //      against the C# carve). world_backdrop.js loads it itself, next to its own folder, so every page that shows terrain gets the channels;
  //      where it cannot be loaded the carve is simply absent (the preview shows no channel, nothing else changes).
  let riverCarveLib = (typeof RiverCarve !== 'undefined') ? RiverCarve : null;
  const ownScriptSrc = (typeof document !== 'undefined' && document.currentScript && document.currentScript.src) ? document.currentScript.src : '';
  (function loadRiverCarve() {
    if (riverCarveLib) return;
    try {
      if (typeof document === 'undefined') { if (typeof require === 'function') riverCarveLib = require('./river-builder/river_carve.js'); return; }
      if (!ownScriptSrc) return;
      const url = ownScriptSrc.replace(/[^\/]*$/, '') + 'river-builder/river_carve.js';
      if (document.readyState === 'loading') document.write('<script src="' + url + '"><\/script>');       // runs before the page's next script
      else {
        const sc = document.createElement('script');
        sc.src = url;
        sc.onload = () => { riverCarveLib = (typeof RiverCarve !== 'undefined') ? RiverCarve : null; if (riverCarveLib && ProjectStore) ProjectStore.touch(); };
        (document.head || document.documentElement).appendChild(sc);
      }
    } catch (e) { /* no carve */ }
  })();

  // ---- roads.json (the Roads module): route-builder/roads_json.js is the one copy of the canonical writer and the converters (owned by Roads). Loaded like the
  //      river carve; where it cannot be loaded, routes marked World stay in routes.json and no roads.json is written or read.
  let roadsLibLoaded = (typeof RoadsJson !== 'undefined') ? RoadsJson : null;
  (function loadRoadsJson() {
    if (roadsLibLoaded) return;
    try {
      if (typeof document === 'undefined') { if (typeof require === 'function') roadsLibLoaded = require('./route-builder/roads_json.js'); return; }
      if (!ownScriptSrc) return;
      const url = ownScriptSrc.replace(/[^\/]*$/, '') + 'route-builder/roads_json.js';
      if (document.readyState === 'loading') document.write('<script src="' + url + '"><\/script>');
      else {
        const sc = document.createElement('script');
        sc.src = url;
        sc.onload = () => { roadsLibLoaded = (typeof RoadsJson !== 'undefined') ? RoadsJson : null; if (roadsLibLoaded && ProjectStore) ProjectStore.touch(); };
        (document.head || document.documentElement).appendChild(sc);
      }
    } catch (e) { /* no roads.json */ }
  })();
  function roadsLib() { return roadsLibLoaded || ((typeof RoadsJson !== 'undefined') ? (roadsLibLoaded = RoadsJson) : null); }

  // ---- Expand World Data (0.11.2): ewd.js (EWD's files, its BiomeCalculator, Unity's noise) and the YAML reader it needs, lib/js-yaml.min.js (vendored,
  //      MIT). Loaded like the river carve, next to this file, so every page that shows terrain gets them; without them the Studio has no EWD biomes.
  let ewdLib = (typeof BetterWorldsEWD !== 'undefined') ? BetterWorldsEWD : null;
  (function loadEwd() {
    if (ewdLib) return;
    try {
      if (typeof document === 'undefined') { if (typeof require === 'function') ewdLib = require('./ewd.js'); return; }
      if (!ownScriptSrc) return;
      const base = ownScriptSrc.replace(/[^\/]*$/, '');
      const urls = (typeof jsyaml === 'undefined' ? [base + 'lib/js-yaml.min.js'] : []).concat([base + 'ewd.js']);
      if (document.readyState === 'loading') urls.forEach(u => document.write('<script src="' + u + '"><\/script>'));
      else {
        urls.forEach((u, i) => {
          const sc = document.createElement('script');
          sc.src = u; sc.async = false;           // in order: the reader before ewd.js
          if (i === urls.length - 1) sc.onload = () => { ewdLib = (typeof BetterWorldsEWD !== 'undefined') ? BetterWorldsEWD : null; if (ewdLib && ProjectStore) ProjectStore.touch(); };
          (document.head || document.documentElement).appendChild(sc);
        });
      }
    } catch (e) { /* no EWD support */ }
  })();

  // ---- Better Continents' other maps (0.11.2, WP-9 part 2): bc_maps.js (spawn, vegetation, paint, moss, terrain, forest maps and the location exclusion
  //      mask: their legends, layers, export, import, overlay and brush). Loaded like ewd.js; without it those maps are neither painted nor sent.
  let bcMapsLoaded = (typeof BetterWorldsBcMaps !== 'undefined') ? BetterWorldsBcMaps : null;
  (function loadBcMaps() {
    if (bcMapsLoaded) return;
    try {
      if (typeof document === 'undefined') { if (typeof require === 'function') bcMapsLoaded = require('./bc_maps.js'); return; }
      if (!ownScriptSrc) return;
      const url = ownScriptSrc.replace(/[^\/]*$/, '') + 'bc_maps.js';
      if (document.readyState === 'loading') document.write('<script src="' + url + '"><\/script>');
      else {
        const sc = document.createElement('script');
        sc.src = url;
        sc.onload = () => { bcMapsLoaded = (typeof BetterWorldsBcMaps !== 'undefined') ? BetterWorldsBcMaps : null; if (bcMapsLoaded && ProjectStore) ProjectStore.touch(); };
        (document.head || document.documentElement).appendChild(sc);
      }
    } catch (e) { /* no BC maps */ }
  })();
  function bcMapsLib() { return bcMapsLoaded || ((typeof BetterWorldsBcMaps !== 'undefined') ? (bcMapsLoaded = BetterWorldsBcMaps) : null); }

  // ---- Better Continents' noise stack (0.11.2, WP-6): noise.js (BC10's noise layers, noisestack.json) on lib/FastNoiseLite.js (fastnoise-lite 1.1.1, vendored,
  //      MIT). Loaded like ewd.js; without them a project's noise stack is neither previewed nor exported (the noise card says so). Section 4I.
  let noiseLibLoaded = (typeof BetterWorldsNoise !== 'undefined') ? BetterWorldsNoise : null;
  (function loadNoise() {
    if (noiseLibLoaded) return;
    try {
      if (typeof document === 'undefined') { if (typeof require === 'function') noiseLibLoaded = require('./noise.js'); return; }
      if (!ownScriptSrc) return;
      const base = ownScriptSrc.replace(/[^\/]*$/, '');
      const urls = (typeof FastNoiseLite === 'undefined' ? [base + 'lib/FastNoiseLite.js'] : []).concat([base + 'noise.js']);
      if (document.readyState === 'loading') urls.forEach(u => document.write('<script src="' + u + '"><\/script>'));
      else {
        urls.forEach((u, i) => {
          const sc = document.createElement('script');
          sc.src = u; sc.async = false;           // in order: FastNoiseLite before noise.js
          if (i === urls.length - 1) sc.onload = () => { noiseLibLoaded = (typeof BetterWorldsNoise !== 'undefined') ? BetterWorldsNoise : null; if (noiseLibLoaded && ProjectStore) ProjectStore.touch(); };
          (document.head || document.documentElement).appendChild(sc);
        });
      }
    } catch (e) { /* no noise stack */ }
  })();
  function noiseLib() { return noiseLibLoaded || ((typeof BetterWorldsNoise !== 'undefined') ? (noiseLibLoaded = BetterWorldsNoise) : null); }
  function ewdLibrary() { return ewdLib || ((typeof BetterWorldsEWD !== 'undefined') ? (ewdLib = BetterWorldsEWD) : null); }

  class WorldTerrainGenerator {
    constructor() {
      this.noise = null;
      this.cachedSeed = null;
      this.cachedCanvas = null;
      this.cachedHash = null;
      this.cache = new Map();
      this.mapVersion = 1;
      this.importedMaps = null;     // float raster, see _newRaster()
      this.deltaLayer = null;       // terrain_delta.png layer, kept separate from the terrain (see s04d)
      this.altLayer = null;         // altbiomemap.png + altbiomemap.txt as the game wrote them (ALTBIOMES-DESIGN 2.2 (b)); see the alt layer methods
      this._deltaTimer = null; this._deltaStroke = null; this._deltaOn = undefined;
      this.deferRegen = false;      // true while the user drags/paints: keep showing the cached backdrop
      this.liveSize = 0;            // >0: render the backdrop at this (smaller) size while a brush is down
      this._strokeGrid = null;
      this._persistTimer = null;
      this._dbPromise = null;
      this._strokeSession = null;
      this._restoring = null;
      this.ready = Promise.resolve();

      // Cross-tab Synchronization Channel for instant map propagation. One channel object per tab; messages carry the
      // sender's tab id and a tab never reacts to its own message.
      if (typeof BroadcastChannel !== 'undefined') {
        try {
          this.syncBc = new BroadcastChannel('BetterWorlds_Maps_Sync');
          this.syncBc.onmessage = (e) => {
            const d = e.data;
            if (!d || d.tab === TAB_ID) return;
            if (d.type === 'MAPS_UPDATED') {
              this.restoreImportedMaps();
            } else if (d.type === 'MAPS_CLEARED') {
              this._setRaster(null);
              this._afterRasterChange();
            } else if (d.type === 'DELTA_UPDATED') {
              this._restoreClearsMemory = true;
              this.restoreDeltaLayer();
            } else if (d.type === 'ALT_UPDATED') {
              this._restoreClearsMemory = true;
              this.restoreAltLayer();
            } else if (d.type === 'HAZ_UPDATED') {
              this._restoreClearsMemory = true;
              this.restoreHazardLayers();
            } else if (d.type === 'BCL_UPDATED') {
              this._restoreClearsMemory = true;
              this.restoreBcLayers();
            }
          };
        } catch (e) { /* no BroadcastChannel */ }
      }
      if (typeof window !== 'undefined') {
        window.addEventListener('pagehide', () => { try { this.flushPersist(); } catch (e) {} });
      }
    }

    getNoise(seed) {
      if (!this.noise || this.cachedSeed !== seed) {
        this.noise = new FastNoise(seed);
        this.cachedSeed = seed;
      }
      return this.noise;
    }

    // --- raster object ---------------------------------------------------------------------------------------
    /**
     * Raster layout (all arrays row-major, row 0 = NORTH edge, same as the game's heightmap.png):
     *   elev  Float32Array(W*H)       metres, relative to the heightmap's own baseline ("raw"): studio elevation = raw - seaOffset
     *   biome Uint8ClampedArray(W*H*4) RGBA biome colours (Better Continents legend)
     * Sample (px,py) is at u = px/(W-1), v = py/(H-1); world = ((u-0.5)*side, (0.5-v)*side) with side = 2*(worldSize+edgeSize).
     */
    _newRaster(meta, W, H) {
      return Object.assign({
        worldSize: 10000, nativeWorldSize: 10000, edgeSize: 500, heightmapAmount: 1.0, seaLevelAdjustment: 0.5,
        tag: 'raster', version: 0
      }, meta || {}, {
        width: W, height: H,
        elev: (meta && meta.elev) || null, biome: (meta && meta.biome) || null,
        hasHeight: !!(meta && meta.elev), hasBiome: !!(meta && meta.biome)
      });
    }

    _rasterSide(maps, state) {
      const R = (maps && maps.worldSize) ? maps.worldSize : state.worldSize;
      return 2 * (R + (state.edgeSize != null ? state.edgeSize : (maps && maps.edgeSize) || 0));
    }

    _setRaster(maps) {
      this.mapVersion = (this.mapVersion || 0) + 1;
      if (maps) {
        maps.version = this.mapVersion;
        if (!maps.nativeWorldSize && maps.worldSize) maps.nativeWorldSize = maps.worldSize;
      }
      this.importedMaps = maps || null;
      this.invalidateCache();
    }

    /** Replace the whole raster (import, new world, reset). Undoable: recorded on the current undo entry. */
    replaceRaster(newMaps) {
      const old = this.importedMaps;
      const entry = ProjectStore.currentUndoEntry();
      entry.rasterSet = { before: entry.rasterSet ? entry.rasterSet.before : old, after: newMaps || null };
      this._setRaster(newMaps);
      this._schedulePersist();
    }

    // Legacy / public API -------------------------------------------------------------------------------------
    /** Accepts a new-style raster, or the 1.1.0 shape {heightmapData, biomemapData: ImageData, heightmapAmount, ...}. */
    setImportedMaps(maps, persist = true) {
      const m = this._coerceRaster(maps);
      if (persist) {
        this.replaceRaster(m);
      } else {
        this._setRaster(m);
      }
    }

    clearImportedMaps(persist = true) {
      if (persist) this.replaceRaster(null); else this._setRaster(null);
    }

    _coerceRaster(maps) {
      if (!maps) return null;
      if (maps.elev || maps.biome) return maps;
      const hm = maps.heightmapData, bm = maps.biomemapData;
      const W = (hm || bm).width, H = (hm || bm).height;
      const A = maps.heightmapAmount || 1.0;
      const out = this._newRaster(maps, W, H);
      if (hm) {
        out.elev = new Float32Array(W * H);
        for (let i = 0; i < W * H; i++) out.elev[i] = (hm.data[i * 4] / 255.0 * A - 0.30) * 200.0;
        out.hasHeight = true;
      }
      if (bm) {
        out.biome = new Uint8ClampedArray(bm.data);
        out.hasBiome = true;
      }
      delete out.heightmapData; delete out.biomemapData;
      return out;
    }

    // --- persistence (IndexedDB, ArrayBuffers) ------------------------------------------------------------------
    openDB() {
      if (typeof indexedDB === 'undefined') return Promise.resolve(null);
      if (this._dbPromise) return this._dbPromise;
      this._dbPromise = new Promise((resolve) => {
        let req;
        try { req = indexedDB.open('BetterWorldsCache', 1); } catch (e) { resolve(null); return; }
        req.onupgradeneeded = () => {
          const db = req.result;
          if (!db.objectStoreNames.contains('maps')) db.createObjectStore('maps');
        };
        req.onsuccess = () => {
          const db = req.result;
          db.onversionchange = () => { try { db.close(); } catch (e) {} this._dbPromise = null; };
          resolve(db);
        };
        req.onerror = () => { this._dbPromise = null; resolve(null); };
        req.onblocked = () => { /* another tab holds an old connection; retry on next persist */ };
      });
      return this._dbPromise;
    }

    _schedulePersist() {
      clearTimeout(this._persistTimer);
      this._persistTimer = setTimeout(() => { this._persistTimer = null; this.persistImportedMaps(this.importedMaps); }, 400);
    }

    /**
     * Resolves when every raster write that is pending (debounce timer) OR already running (an IndexedDB transaction in flight)
     * has finished. Used before leaving the page: a transaction abandoned mid-write is lost.
     */
    flushPersist() {
      let p = null;
      if (this._persistTimer) {
        clearTimeout(this._persistTimer);
        this._persistTimer = null;
        p = this.persistImportedMaps(this.importedMaps);
      }
      if (this._deltaTimer) {
        clearTimeout(this._deltaTimer);
        this._deltaTimer = null;
        p = this.persistDelta(this.deltaLayer);
      }
      return p || this._persisting || Promise.resolve();
    }

    /** True while a raster / delta-layer write is queued or running. */
    isPersisting() { return !!(this._persistTimer || this._deltaTimer || this._persisting); }

    /** Tracked, serialised wrapper: writes never overlap, so an older snapshot can not land after a newer one, and flushPersist() can wait for them. */
    persistImportedMaps(maps) {
      const prev = this._persisting || Promise.resolve();
      const p = prev.catch(() => {}).then(() => this._persistNow(maps));
      this._persisting = p;
      const clear = () => { if (this._persisting === p) this._persisting = null; };
      p.then(clear, clear);
      return p;
    }

    async _persistNow(maps) {
      // Every persist clones BOTH full-world buffers (elev + biome) synchronously before handing them to IndexedDB -
      // on a big world that is a big, repeated main-thread memcpy, debounced but run again on every edit burst.
      const elevBytes = maps && maps.elev ? maps.elev.byteLength : 0;
      const biomeBytes = maps && maps.biome ? maps.biome.byteLength : 0;
      StudioDiag.mark('info', 'persist.start', { elevBytes, biomeBytes, width: maps && maps.width, height: maps && maps.height });
      const t0 = bwNow();
      let db = null;
      try {
        db = await this.openDB();
        if (!db) return false;
        const sliceT0 = bwNow();
        const elevBuffer = maps && maps.elev ? maps.elev.buffer.slice(0) : null;
        const biomeBuffer = maps && maps.biome ? maps.biome.buffer.slice(0) : null;
        const sliceMs = Math.round(bwNow() - sliceT0);
        const tx = db.transaction('maps', 'readwrite');
        const store = tx.objectStore('maps');
        if (!maps) {
          store.delete('active_maps');
        } else {
          store.put({
            format: 2, ts: Date.now(),
            worldSize: maps.worldSize, nativeWorldSize: maps.nativeWorldSize || maps.worldSize, edgeSize: maps.edgeSize,
            heightmapAmount: maps.heightmapAmount, seaLevelAdjustment: maps.seaLevelAdjustment, tag: maps.tag,
            width: maps.width, height: maps.height, hasHeight: !!maps.hasHeight, hasBiome: !!maps.hasBiome,
            elevBuffer, biomeBuffer
          }, 'active_maps');
        }
        await new Promise((resolve, reject) => {
          tx.oncomplete = () => resolve();
          tx.onerror = () => reject(tx.error);
          tx.onabort = () => reject(tx.error || new Error('transaction aborted'));
        });
        if (this.syncBc) {
          try { this.syncBc.postMessage({ type: maps ? 'MAPS_UPDATED' : 'MAPS_CLEARED', tab: TAB_ID, ts: Date.now() }); } catch (e) {}
        }
        const totalMs = Math.round(bwNow() - t0);
        StudioDiag.mark(totalMs > 1000 || sliceMs > 300 ? 'warn' : 'info', 'persist.done', { elevBytes, biomeBytes, sliceMs, totalMs });
        return true;
      } catch (err) {
        StudioDiag.mark('error', 'persist.failed', { elevBytes, biomeBytes, error: String(err && err.message || err) });
        console.warn('Could not persist the terrain raster to browser storage:', err);
        const quota = err && (err.name === 'QuotaExceededError' || /quota/i.test(String(err.message)));
        engineToast(quota
          ? 'Browser storage is full: the edited terrain raster could not be saved (it stays in memory until you close this tab). Export heightmap.png now.'
          : 'Could not save the terrain raster to browser storage: ' + (err && err.message ? err.message : err), 'error');
        return false;
      }
    }

    /** Load the saved raster (if any). Resolves when finished. Never overrides the user's world-size setting. */
    restoreImportedMaps() {
      this._restoring = (async () => {
        try {
          const db = await this.openDB();
          if (!db) return;
          const res = await new Promise((resolve) => {
            const req = db.transaction('maps', 'readonly').objectStore('maps').get('active_maps');
            req.onsuccess = () => resolve(req.result);
            req.onerror = () => resolve(null);
          });
          if (!res) { if (this.importedMaps && this._restoreClearsMemory) { this._setRaster(null); } this._afterRasterChange(); return; }
          let maps = null;
          if (res.format === 2) {
            const W = res.width, H = res.height;
            const elev = res.elevBuffer ? new Float32Array(res.elevBuffer) : null;
            const biome = res.biomeBuffer ? new Uint8ClampedArray(res.biomeBuffer) : null;
            if ((elev && elev.length !== W * H) || (biome && biome.length !== W * H * 4)) return;
            maps = this._newRaster({
              worldSize: res.worldSize, nativeWorldSize: res.nativeWorldSize, edgeSize: res.edgeSize,
              heightmapAmount: res.heightmapAmount, seaLevelAdjustment: res.seaLevelAdjustment, tag: res.tag, elev, biome
            }, W, H);
          } else {
            // 1.1.0 record: 8-bit RGBA ImageData buffers -> float raster
            const A = res.heightmapAmount || 1.0;
            const h = res.heightmap, b = res.biomemap;
            const W = (h || b).width, H = (h || b).height;
            let elev = null, biome = null;
            if (h && h.buffer) {
              const u8 = new Uint8Array(h.buffer);
              if (u8.length === W * H * 4) {
                elev = new Float32Array(W * H);
                for (let i = 0; i < W * H; i++) elev[i] = (u8[i * 4] / 255.0 * A - 0.30) * 200.0;
              }
            }
            if (b && b.buffer) {
              const u8 = new Uint8ClampedArray(b.buffer);
              if (u8.length === W * H * 4) biome = new Uint8ClampedArray(u8);
            }
            if (!elev && !biome) return;
            maps = this._newRaster({
              worldSize: res.worldSize, nativeWorldSize: res.nativeWorldSize || res.worldSize, edgeSize: res.edgeSize,
              heightmapAmount: A, seaLevelAdjustment: res.seaLevelAdjustment, tag: 'legacy', elev, biome
            }, W, H);
          }
          this._setRaster(maps);
          this._afterRasterChange();
        } catch (err) {
          console.warn('Could not restore the terrain raster from browser storage:', err);
        }
      })();
      this.ready = this._restoring;
      return this._restoring;
    }

    /** Redraw hooks after the raster changed underneath the page (restore, cross-tab update, undo). */
    _afterRasterChange() {
      this.invalidateCache();
      if (typeof window === 'undefined') return;
      try { if (typeof WorldBackdrop !== 'undefined' && WorldBackdrop.invalidate) WorldBackdrop.invalidate(); } catch (e) {}
      ProjectStore.notify();
      // NOT 'render': in the sub-studios it IS the requestAnimationFrame loop and calling it would start another one
      for (const fn of ['drawOverview', 'draw', 'redraw', 'drawMap', 'updateUI']) {
        if (typeof window[fn] === 'function') { try { window[fn](); } catch (e) {} }
      }
    }

    // --- undo support ------------------------------------------------------------------------------------------
    _capturePatch(maps, x0, y0, x1, y1, withBiome) {
      x0 = Math.max(0, x0); y0 = Math.max(0, y0);
      x1 = Math.min(maps.width - 1, x1); y1 = Math.min(maps.height - 1, y1);
      if (x1 < x0 || y1 < y0) return null;
      const w = x1 - x0 + 1, h = y1 - y0 + 1;
      const patch = { x0, y0, w, h, W: maps.width, H: maps.height, elev: null, biome: null };
      if (maps.elev) {
        patch.elev = new Float32Array(w * h);
        for (let y = 0; y < h; y++) patch.elev.set(maps.elev.subarray((y0 + y) * maps.width + x0, (y0 + y) * maps.width + x0 + w), y * w);
      }
      if (maps.biome && withBiome !== false) {
        patch.biome = new Uint8ClampedArray(w * h * 4);
        for (let y = 0; y < h; y++) patch.biome.set(maps.biome.subarray(((y0 + y) * maps.width + x0) * 4, ((y0 + y) * maps.width + x0 + w) * 4), y * w * 4);
      }
      return patch;
    }

    /** Remember the region of the raster that is about to change so Undo can restore it. */
    _recordRegion(maps, x0, y0, x1, y1, withBiome) {
      const patch = this._capturePatch(maps, x0, y0, x1, y1, withBiome);
      if (patch) ProjectStore.currentUndoEntry().patches.push(patch);
    }

    /** Write `patch` into the live raster and return a patch holding what was there before (so the swap is its own inverse). */
    _swapPatch(patch) {
      const m = this.importedMaps;
      if (!m || m.width !== patch.W || m.height !== patch.H) return null;
      const out = this._capturePatch(m, patch.x0, patch.y0, patch.x0 + patch.w - 1, patch.y0 + patch.h - 1, !!patch.biome);
      if (!out) return null;
      for (let y = 0; y < patch.h; y++) {
        if (patch.elev && m.elev) m.elev.set(patch.elev.subarray(y * patch.w, (y + 1) * patch.w), (patch.y0 + y) * m.width + patch.x0);
        if (patch.biome && m.biome) m.biome.set(patch.biome.subarray(y * patch.w * 4, (y + 1) * patch.w * 4), ((patch.y0 + y) * m.width + patch.x0) * 4);
      }
      return out;
    }

    /**
     * Apply an undo/redo entry to the raster. `target` receives the inverse so the opposite action works.
     * Undo: patches first (they belong to the "after" raster), then switch raster. Redo: switch raster, then patches.
     */
    applyUndoEntry(entry, target, direction) {
      const swapAll = () => {
        for (let i = entry.patches.length - 1; i >= 0; i--) {
          const sw = this._swapPatch(entry.patches[i]);
          if (sw) target.patches.push(sw);
        }
      };
      const swapDelta = () => {
        const dp = entry.deltaPatches || [];
        for (let i = dp.length - 1; i >= 0; i--) {
          const sw = this._swapDeltaPatch(dp[i]);
          if (sw) (target.deltaPatches = target.deltaPatches || []).push(sw);
        }
      };
      if (direction === 'undo') {
        swapAll();
        swapDelta();
        if (entry.rasterSet) this._setRaster(entry.rasterSet.before);
        if (entry.deltaSet) this._setDelta(entry.deltaSet.before);
        if (entry.altSet) { this._setAlt(entry.altSet.before); clearTimeout(this._altTimer); this._altTimer = null; this.persistAlt(this.altLayer); }
        if (entry.hazSet) { this._setHazardLayers(entry.hazSet.before); clearTimeout(this._hazTimer); this._hazTimer = null; this.persistHazards(this.hazardLayers()); }
        if (entry.bcSet) { this._setBcLayers(entry.bcSet.before); clearTimeout(this._bclTimer); this._bclTimer = null; this.persistBcLayers(this.bcLayers()); }
        if (entry.bcmSet && bcMapsLib()) { bcMapsLib().applyUndo(entry.bcmSet, 'undo'); target.bcmSet = entry.bcmSet; }      // bc_maps.js: the imported BC maps
      } else {
        if (entry.rasterSet) this._setRaster(entry.rasterSet.after);
        if (entry.deltaSet) this._setDelta(entry.deltaSet.after);
        if (entry.altSet) { this._setAlt(entry.altSet.after); clearTimeout(this._altTimer); this._altTimer = null; this.persistAlt(this.altLayer); }
        if (entry.hazSet) { this._setHazardLayers(entry.hazSet.after); clearTimeout(this._hazTimer); this._hazTimer = null; this.persistHazards(this.hazardLayers()); }
        if (entry.bcSet) { this._setBcLayers(entry.bcSet.after); clearTimeout(this._bclTimer); this._bclTimer = null; this.persistBcLayers(this.bcLayers()); }
        if (entry.bcmSet && bcMapsLib()) { bcMapsLib().applyUndo(entry.bcmSet, 'redo'); target.bcmSet = entry.bcmSet; }
        swapAll();
        swapDelta();
      }
      if (entry.deltaSet || (entry.deltaPatches && entry.deltaPatches.length)) {
        if (this.deltaLayer) { this.mapVersion++; this.deltaLayer.version = this.mapVersion; this.deltaLayer._stats = null; this.deltaLayer._overlay = null; this.invalidateCache(); }
        clearTimeout(this._deltaTimer); this._deltaTimer = null;
        this.persistDelta(this.deltaLayer);
      }
      if (entry.patches.length || entry.rasterSet) {
        this.mapVersion++;
        this.invalidateCache();
        // Undo/redo persist immediately: a reload right after must not resurrect an undone edit from the saved raster.
        clearTimeout(this._persistTimer);
        this._persistTimer = null;
        this.persistImportedMaps(this.importedMaps);
      }
    }

    // --- raster creation ("bake") -------------------------------------------------------------------------------
    /**
     * Make sure an editable raster exists (height + biome). Called ONLY by operations that change terrain, never by
     * select/copy. Elevation is stored as a float (no range cap); the raster is created without altering what the
     * terrain looks like (vector features stay vector).
     */
    ensureEditableMaps(state) {
      const m = this.importedMaps;
      if (m && m.hasHeight && m.hasBiome) return m;
      const W = m ? m.width : RASTER_RES, H = m ? m.height : RASTER_RES;
      const R = m && m.worldSize ? m.worldSize : state.worldSize;
      const edge = state.edgeSize || 0;
      const side = 2 * (R + edge);
      const sea = seaOffsetMeters(state);
      const needHeight = !(m && m.hasHeight), needBiome = !(m && m.hasBiome);
      const elev = needHeight ? new Float32Array(W * H) : m.elev;
      const biome = needBiome ? new Uint8ClampedArray(W * H * 4) : m.biome;
      // First raster-editing operation on a procedural (never-imported) world bakes the WHOLE world, pixel by pixel,
      // synchronously on the main thread: W*H samples, each a noise/biome evaluation. On a big world this is the
      // "it got laggy" moment, so it is timed and logged - the .start line survives even if the bake itself hangs.
      StudioDiag.timeSync('bake.ensureEditableMaps', { W, H, pixels: W * H, needHeight, needBiome }, () => {
        for (let py = 0; py < H; py++) {
          const wz = (0.5 - py / (H - 1)) * side;
          for (let px = 0; px < W; px++) {
            const wx = (px / (W - 1) - 0.5) * side;
            const idx = py * W + px;
            const base = this.sampleBase(wx, wz, state);
            if (needHeight) elev[idx] = base + sea;
            if (needBiome) {
              const rgb = this.getBiomeRGB(this.sampleBiome(wx, wz, base, state, { skipPaint: true }));
              biome[idx * 4] = rgb.r; biome[idx * 4 + 1] = rgb.g; biome[idx * 4 + 2] = rgb.b; biome[idx * 4 + 3] = 255;
            }
          }
        }
      });
      const nm = this._newRaster({
        worldSize: R, nativeWorldSize: (m && m.nativeWorldSize) || R, edgeSize: edge, heightmapAmount: (m && m.heightmapAmount) || 1.0,
        seaLevelAdjustment: 0.5 + sea / 400.0, tag: m ? m.tag : 'baked', elev, biome
      }, W, H);
      this.replaceRaster(nm);
      return nm;
    }

    // --- region geometry helpers -------------------------------------------------------------------------------------
    _polyBounds(poly) {
      let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
      for (const p of poly) {
        const [x, z] = xzOf(p);
        if (x < minX) minX = x;
        if (x > maxX) maxX = x;
        if (z < minZ) minZ = z;
        if (z > maxZ) maxZ = z;
      }
      return { minX, maxX, minZ, maxZ, cx: (minX + maxX) / 2, cz: (minZ + maxZ) / 2 };
    }

    /** Pixel bounding box (clamped) of a world rectangle for a raster geometry. */
    _pixelBox(minX, maxX, minZ, maxZ, side, W, H) {
      const u0 = minX / side + 0.5, u1 = maxX / side + 0.5;
      const v0 = 0.5 - maxZ / side, v1 = 0.5 - minZ / side;
      return {
        x0: Math.max(0, Math.floor(u0 * (W - 1)) - 1), x1: Math.min(W - 1, Math.ceil(u1 * (W - 1)) + 1),
        y0: Math.max(0, Math.floor(v0 * (H - 1)) - 1), y1: Math.min(H - 1, Math.ceil(v1 * (H - 1)) + 1)
      };
    }

    /**
     * Copy the BASE terrain (raster or procedural base; vector features are NOT baked in) under `polyWorld`.
     * Non-mutating: never creates or alters the raster.
     */
    extractMapChunk(polyWorld, state) {
      if (!polyWorld || polyWorld.length < 3) return null;
      const m = this.importedMaps;
      const W = m ? m.width : RASTER_RES, H = m ? m.height : RASTER_RES;
      const R = m && m.worldSize ? m.worldSize : state.worldSize;
      const side = 2 * (R + (state.edgeSize || 0));
      const sea = seaOffsetMeters(state);
      const b = this._polyBounds(polyWorld);
      const box = this._pixelBox(b.minX, b.maxX, b.minZ, b.maxZ, side, W, H);
      const pW = box.x1 - box.x0 + 1, pH = box.y1 - box.y0 + 1;
      if (pW <= 0 || pH <= 0) return null;

      const elevData = new Float32Array(pW * pH);
      const biomeData = new Uint8ClampedArray(pW * pH * 4);
      const mask = new Uint8Array(pW * pH);
      let insideCount = 0;
      for (let py = box.y0; py <= box.y1; py++) {
        const wz = (0.5 - py / (H - 1)) * side;
        for (let px = box.x0; px <= box.x1; px++) {
          const wx = (px / (W - 1) - 0.5) * side;
          if (!isPointInPolygon2D(wx, wz, polyWorld)) continue;
          const li = (py - box.y0) * pW + (px - box.x0);
          mask[li] = 1;
          insideCount++;
          const gi = py * W + px;
          let rawElev, rgb;
          if (m && m.hasHeight) rawElev = m.elev[gi]; else rawElev = this.sampleBase(wx, wz, state) + sea;
          if (m && m.hasBiome) rgb = { r: m.biome[gi * 4], g: m.biome[gi * 4 + 1], b: m.biome[gi * 4 + 2] };
          else rgb = this.getBiomeRGB(this.sampleBiome(wx, wz, rawElev - sea, state, { skipPaint: true }));
          elevData[li] = rawElev;
          biomeData[li * 4] = rgb.r; biomeData[li * 4 + 1] = rgb.g; biomeData[li * 4 + 2] = rgb.b; biomeData[li * 4 + 3] = 255;
        }
      }
      const chunk = {
        cx: b.cx, cz: b.cz, minX: b.minX, maxX: b.maxX, minZ: b.minZ, maxZ: b.maxZ,
        W, H, side, minPX: box.x0, maxPX: box.x1, minPY: box.y0, maxPY: box.y1, pW, pH,
        polyWorld: deepClone(polyWorld), elevData, biomeData, mask, insideCount
      };
      if (typeof document !== 'undefined') {
        try { chunk.ghostCanvas = this.renderGhostCanvas(chunk); } catch (e) {}
      }
      return chunk;
    }

    renderGhostCanvas(chunk) {
      if (!chunk || !chunk.mask || typeof document === 'undefined') return null;
      const ghost = document.createElement('canvas');
      ghost.width = chunk.pW;
      ghost.height = chunk.pH;
      const gctx = ghost.getContext('2d');
      const imgData = gctx.createImageData(chunk.pW, chunk.pH);
      const d = imgData.data;
      for (let i = 0; i < chunk.pW * chunk.pH; i++) {
        if (chunk.mask[i] !== 1) continue;
        const o = i * 4;
        d[o] = chunk.biomeData[o]; d[o + 1] = chunk.biomeData[o + 1]; d[o + 2] = chunk.biomeData[o + 2];
        d[o + 3] = 230;
      }
      gctx.putImageData(imgData, 0, 0);
      return ghost;
    }

    _oceanRaw(state) { return OCEAN_EDIT_ELEV + seaOffsetMeters(state); }

    /** Erase the region to deep ocean (raster only; undoable). */
    clearMapRegion(polyWorld, state) {
      if (!polyWorld || polyWorld.length < 3) return;
      const m = this.ensureEditableMaps(state);
      const side = this._rasterSide(m, state);
      const b = this._polyBounds(polyWorld);
      const box = this._pixelBox(b.minX, b.maxX, b.minZ, b.maxZ, side, m.width, m.height);
      this._recordRegion(m, box.x0, box.y0, box.x1, box.y1, true);
      const oceanRaw = this._oceanRaw(state);
      for (let py = box.y0; py <= box.y1; py++) {
        const wz = (0.5 - py / (m.height - 1)) * side;
        for (let px = box.x0; px <= box.x1; px++) {
          const wx = (px / (m.width - 1) - 0.5) * side;
          if (!isPointInPolygon2D(wx, wz, polyWorld)) continue;
          const i = py * m.width + px;
          m.elev[i] = oceanRaw;
          m.biome[i * 4] = OCEAN_BIOME_RGB[0]; m.biome[i * 4 + 1] = OCEAN_BIOME_RGB[1]; m.biome[i * 4 + 2] = OCEAN_BIOME_RGB[2]; m.biome[i * 4 + 3] = 255;
        }
      }
      this._rasterEdited();
    }

    /** Fit-to-disc: stretch the raster over a new world radius (or restore its native radius). */
    setRasterWorldSize(size) {
      const m = this.importedMaps;
      if (!m || !(size > 0)) return;
      if (!m.nativeWorldSize) m.nativeWorldSize = m.worldSize || size;
      m.worldSize = size;
      this._rasterEdited();
    }

    _rasterEdited() {
      this.mapVersion = (this.mapVersion || 0) + 1;
      if (this.importedMaps) this.importedMaps.version = this.mapVersion;
      this.invalidateCache();
      this._schedulePersist();
    }

    /**
     * Stamp a chunk (from extractMapChunk) with its centre at (targetCx, targetCz), optionally rotated by angleRad
     * about its own centre. Backward-mapped: every destination pixel pulls from the chunk, so there are no holes.
     * Returns the polygon the chunk now occupies.
     */
    pasteMapChunk(chunk, targetCx, targetCz, state, angleRad = 0, pivotWorld = null) {
      if (!chunk || !chunk.mask) return null;
      const m = this.ensureEditableMaps(state);
      const side = this._rasterSide(m, state);
      const W = m.width, H = m.height;
      // Rotation (if any) is about `pivotWorld` in the source frame; the result is then translated so the chunk
      // centre lands on the target. For a pure move/paste angle = 0.
      const cosA = Math.cos(angleRad), sinA = Math.sin(angleRad);
      const pv = pivotWorld || { x: chunk.cx, z: chunk.cz };
      const dxT = targetCx - chunk.cx, dzT = targetCz - chunk.cz;
      const fwd = (x, z) => {         // source world -> destination world
        const ox = x - pv.x, oz = z - pv.z;
        return { x: pv.x + ox * cosA - oz * sinA + dxT, z: pv.z + ox * sinA + oz * cosA + dzT };
      };
      const newPoly = chunk.polyWorld.map(p => { const [x, z] = xzOf(p); const q = fwd(x, z); return { x: Math.round(q.x), z: Math.round(q.z) }; });
      const nb = this._polyBounds(newPoly);
      const box = this._pixelBox(nb.minX, nb.maxX, nb.minZ, nb.maxZ, side, W, H);
      this._recordRegion(m, box.x0, box.y0, box.x1, box.y1, true);
      const cs = chunk.side, cW = chunk.W, cH = chunk.H;
      for (let py = box.y0; py <= box.y1; py++) {
        const dwz = (0.5 - py / (H - 1)) * side;
        for (let px = box.x0; px <= box.x1; px++) {
          const dwx = (px / (W - 1) - 0.5) * side;
          // destination -> source (inverse rotation about pivot, minus translation)
          const ox = dwx - dxT - pv.x, oz = dwz - dzT - pv.z;
          const sx = pv.x + ox * cosA + oz * sinA;
          const sz = pv.z - ox * sinA + oz * cosA;
          const spx = Math.round((sx / cs + 0.5) * (cW - 1)) - chunk.minPX;
          const spy = Math.round((0.5 - sz / cs) * (cH - 1)) - chunk.minPY;
          if (spx < 0 || spx >= chunk.pW || spy < 0 || spy >= chunk.pH) continue;
          const li = spy * chunk.pW + spx;
          if (chunk.mask[li] !== 1) continue;
          const di = py * W + px;
          m.elev[di] = chunk.elevData[li];
          m.biome[di * 4] = chunk.biomeData[li * 4]; m.biome[di * 4 + 1] = chunk.biomeData[li * 4 + 1];
          m.biome[di * 4 + 2] = chunk.biomeData[li * 4 + 2]; m.biome[di * 4 + 3] = 255;
        }
      }
      this._rasterEdited();
      return newPoly;
    }

    moveMapRegion(polyWorld, dx, dz, state) {
      if (!polyWorld || polyWorld.length < 3 || (dx === 0 && dz === 0)) return polyWorld;
      // clearMapRegion / pasteMapChunk both call ensureEditableMaps(): on a world with no raster yet, the FIRST
      // call here bakes the whole world (logged separately, bake.ensureEditableMaps) before this op can even start.
      return StudioDiag.timeSync('selection.moveMapRegion', { hadRaster: !!(this.importedMaps && this.importedMaps.hasHeight) }, () => {
        const chunk = this.extractMapChunk(polyWorld, state);
        if (!chunk || chunk.insideCount === 0) return polyWorld;
        this.clearMapRegion(polyWorld, state);
        return this.pasteMapChunk(chunk, chunk.cx + dx, chunk.cz + dz, state);
      });
    }

    /** Rotate the terrain under `polyWorld` about `pivot` ({x,z}, default: polygon bounding-box centre). */
    rotateMapRegion(polyWorld, angleDeg, state, pivot) {
      if (!polyWorld || polyWorld.length < 3) return polyWorld;
      const chunk = this.extractMapChunk(polyWorld, state);
      if (!chunk || chunk.insideCount === 0) return polyWorld;
      this.clearMapRegion(polyWorld, state);
      const pv = pivot || { x: chunk.cx, z: chunk.cz };
      // destination centre = rotated source centre
      const rad = (angleDeg * Math.PI) / 180, c = Math.cos(rad), s = Math.sin(rad);
      const ox = chunk.cx - pv.x, oz = chunk.cz - pv.z;
      const ncx = pv.x + ox * c - oz * s, ncz = pv.z + ox * s + oz * c;
      // pasteMapChunk applies rotation about pivot and then translates by (target - chunk centre); passing the
      // un-rotated centre as target makes the net transform a pure rotation about the pivot.
      return this.pasteMapChunk(chunk, chunk.cx, chunk.cz, state, rad, pv) || null;
    }

    // --- brush sculpting (Painter) ----------------------------------------------------------------------------------
    beginSculptStroke(state) {
      const m = this.ensureEditableMaps(state);
      this._strokeSession = { before: m.elev.slice(), dirty: null, W: m.width, H: m.height };
      return m;
    }

    /** One brush stamp. mode: raise | lower | level | smooth. strength 0..1, radius metres, target = level height (studio datum). */
    sculptStamp(wx, wz, radius, mode, strength, targetElev, state) {
      const m = this.importedMaps;
      if (!m || !m.elev || !this._strokeSession) return;
      const side = this._rasterSide(m, state);
      const W = m.width, H = m.height;
      const box = this._pixelBox(wx - radius, wx + radius, wz - radius, wz + radius, side, W, H);
      const sea = seaOffsetMeters(state);
      const e = m.elev;
      const amount = Math.max(0, Math.min(1, strength));
      let tmp = null;
      if (mode === 'smooth') tmp = e.slice();
      const rawTarget = targetElev + sea;
      for (let py = box.y0; py <= box.y1; py++) {
        const wz2 = (0.5 - py / (H - 1)) * side;
        for (let px = box.x0; px <= box.x1; px++) {
          const wx2 = (px / (W - 1) - 0.5) * side;
          const d = Math.hypot(wx2 - wx, wz2 - wz);
          if (d >= radius) continue;
          const fall = 0.5 * (1 + Math.cos((d / radius) * Math.PI));
          const i = py * W + px;
          if (mode === 'raise') e[i] += 8 * amount * fall;
          else if (mode === 'lower') e[i] -= 8 * amount * fall;
          else if (mode === 'level') e[i] += (rawTarget - e[i]) * Math.min(1, amount * fall * 0.6);
          else if (mode === 'smooth') {
            let sum = 0, n = 0;
            for (let oy = -1; oy <= 1; oy++) for (let ox = -1; ox <= 1; ox++) {
              const xx = px + ox, yy = py + oy;
              if (xx < 0 || yy < 0 || xx >= W || yy >= H) continue;
              sum += tmp[yy * W + xx]; n++;
            }
            e[i] += (sum / n - e[i]) * Math.min(1, amount * fall * 0.8);
          }
        }
      }
      const dd = this._strokeSession.dirty;
      this._strokeSession.dirty = dd
        ? { x0: Math.min(dd.x0, box.x0), y0: Math.min(dd.y0, box.y0), x1: Math.max(dd.x1, box.x1), y1: Math.max(dd.y1, box.y1) }
        : { x0: box.x0, y0: box.y0, x1: box.x1, y1: box.y1 };
      this.mapVersion++;
      this.invalidateCache();
    }

    endSculptStroke() {
      const s = this._strokeSession;
      this._strokeSession = null;
      const m = this.importedMaps;
      if (!s || !m || !s.dirty) return;
      const d = s.dirty, w = d.x1 - d.x0 + 1, h = d.y1 - d.y0 + 1;
      const patch = { x0: d.x0, y0: d.y0, w, h, W: s.W, H: s.H, elev: new Float32Array(w * h), biome: null };
      for (let y = 0; y < h; y++) patch.elev.set(s.before.subarray((d.y0 + y) * s.W + d.x0, (d.y0 + y) * s.W + d.x0 + w), y * w);
      ProjectStore.currentUndoEntry().patches.push(patch);
      this._rasterEdited();
    }

    // --- sampling ----------------------------------------------------------------------------------------------------
    invalidateCache() {
      this.cachedHash = null;
      this.cachedCanvas = null;
      this._hazCache = null;
      this._bcCtxCache = null;        // section 4H: the keys' preview context and the roughness / game-terrain grids
      this._bcLayerCache = null;
      this._coastDirty = true;        // the paint may have changed: the next shore sample compares the strokes' fingerprint before it trusts the coast field
      if (this.cache) this.cache.clear();
    }

    /** Bilinear raw metres from the raster at a world position (same sampling as HeightmapImageSampler). null = outside. */
    _rasterElev(m, wx, wz, side) {
      const u = wx / side + 0.5;
      const v = 0.5 - wz / side;
      if (u < 0 || u > 1 || v < 0 || v > 1) return null;
      const W = m.width, H = m.height;
      const fx = u * (W - 1), fy = v * (H - 1);
      const x0 = Math.min(W - 1, Math.floor(fx)), y0 = Math.min(H - 1, Math.floor(fy));
      const x1 = Math.min(W - 1, x0 + 1), y1 = Math.min(H - 1, y0 + 1);
      const tx = fx - x0, ty = fy - y0;
      const e = m.elev;
      const a = e[y0 * W + x0], b = e[y0 * W + x1], c = e[y1 * W + x0], d = e[y1 * W + x1];
      const top = a + (b - a) * tx, bottom = c + (d - c) * tx;
      return top + (bottom - top) * ty;
    }

    getActivePaintStroke(wx, wz) {
      const g = this._strokeGrid;
      if (g) {
        let px, py;
        if (g.corner) {         // export convention: pixel i is at u = i/(W-1)
          px = Math.round((wx / (2 * g.ext) + 0.5) * (g.W - 1));
          py = Math.round((0.5 - wz / (2 * g.ext)) * (g.H - 1));
        } else {                // backdrop convention: pixel i is at (i - W/2)/(W/2) * ext
          px = Math.round(wx / g.ext * g.hw + g.hw);
          py = Math.round(g.hh - wz / g.ext * g.hh);
        }
        if (px < 0 || py < 0 || px >= g.W || py >= g.H) return null;
        const i = g.data[py * g.W + px];
        return i >= 0 ? g.strokes[i] : null;
      }
      const proj = ProjectStore.get();
      if (!proj || !Array.isArray(proj.paintStrokes) || proj.paintStrokes.length === 0) return null;
      for (let i = proj.paintStrokes.length - 1; i >= 0; i--) {
        const s = proj.paintStrokes[i];
        if (isPointInPaintStroke(wx, wz, s)) return s;
      }
      return null;
    }

    /** The project's coast width as saved (metres; the default when the project has none), and what is applied for this world: { width, effective, pixel, default, max }. */
    coastInfo(state) {
      const st = state || State.get(), side = 2 * ((Number(st.worldSize) || 0) + (Number(st.edgeSize) || 0));
      const width = coastWidthOf(ProjectStore.get()), pixel = side / 2047;
      return { width, effective: width > 0 ? Math.max(width, COAST_MIN_PX * pixel) : 0, pixel, default: COAST_WIDTH_DEFAULT, max: COAST_WIDTH_MAX };
    }

    /** Set the project's coast width (undoable, saved with the project). Returns false when nothing changed. */
    setCoastWidth(metres) {
      const proj = ProjectStore.get(), v = clampTo(metres, 0, COAST_WIDTH_MAX, COAST_WIDTH_DEFAULT);
      if (proj.coastWidth === v) return false;
      ProjectStore.snapshot();
      proj.coastWidth = v;
      this.invalidateCache();
      ProjectStore.save();
      return true;
    }

    /** Rasterise paint strokes (later strokes win) onto a W*H grid whose half-extent is `ext` metres. O(1) lookups afterwards. */
    _buildStrokeGrid(W, H, ext, corner) {
      const proj = ProjectStore.get();
      const strokes = proj && Array.isArray(proj.paintStrokes) ? proj.paintStrokes : [];
      if (strokes.length === 0 || strokes.length > 32000) return null;
      // isPointInPolygon2D below is O(vertices) per pixel per polygon stroke: a lasso-fill stroke's polygon has one vertex
      // per mousemove sample while it was drawn, uncapped, so a slow freehand drag can leave a stroke with thousands of
      // vertices - every render of every canvas size (thumbnail, overview, the painter's own view) re-rasterises all of
      // them from scratch (no cache survives invalidateCache()). Logged so a slow render can be pinned on this directly.
      const t0 = bwNow();
      let polyVertices = 0, maxPolyVertices = 0;
      for (const s of strokes) { if (Array.isArray(s.polygon)) { polyVertices += s.polygon.length; if (s.polygon.length > maxPolyVertices) maxPolyVertices = s.polygon.length; } }
      const data = new Int16Array(W * H).fill(-1);
      const hw = W / 2, hh = H / 2;
      const toPx = corner ? (wx) => (wx / (2 * ext) + 0.5) * (W - 1) : (wx) => wx / ext * hw + hw;
      const toPy = corner ? (wz) => (0.5 - wz / (2 * ext)) * (H - 1) : (wz) => hh - wz / ext * hh;
      const fromPx = corner ? (px) => (px / (W - 1) - 0.5) * 2 * ext : (px) => (px - hw) / hw * ext;
      const fromPy = corner ? (py) => (0.5 - py / (H - 1)) * 2 * ext : (py) => (hh - py) / hh * ext;
      strokes.forEach((s, idx) => {
        if (Array.isArray(s.polygon) && s.polygon.length >= 3) {
          const b = strokeBounds(s);
          if (!b) return;
          const x0 = Math.max(0, Math.floor(toPx(b.minX))), x1 = Math.min(W - 1, Math.ceil(toPx(b.maxX)));
          const y0 = Math.max(0, Math.floor(toPy(b.maxZ))), y1 = Math.min(H - 1, Math.ceil(toPy(b.minZ)));
          // Scanline fill, not a per-pixel isPointInPolygon2D test: that was O(vertices) PER PIXEL in the bbox, so a
          // handful of paint-fill strokes over a big canvas (any one of the painter's own view, the overview, the nav
          // bar's thumbnail - rebuilt from scratch on every edit) cost strokes x bbox_pixels x vertices and could run
          // for seconds. This walks each scanline's edge crossings once (same even-odd rule as isPointInPolygon2D) and
          // fills the spans between them, so the cost is strokes x (vertices x rows + bbox_pixels) instead.
          const poly = s.polygon, n = poly.length;
          const px0 = poly.map(xzOf);
          const xs = [];
          for (let py = y0; py <= y1; py++) {
            const wz = fromPy(py);
            xs.length = 0;
            for (let i = 0, j = n - 1; i < n; j = i++) {
              const xi = px0[i][0], zi = px0[i][1], xj = px0[j][0], zj = px0[j][1];
              if ((zi > wz) !== (zj > wz)) xs.push(xi + ((xj - xi) * (wz - zi)) / ((zj - zi) || 1e-7));
            }
            if (xs.length < 2) continue;
            xs.sort((a, c) => a - c);
            const row = py * W;
            for (let k = 0; k + 1 < xs.length; k += 2) {
              const pa = toPx(xs[k]), pb = toPx(xs[k + 1]);
              const xa = Math.max(x0, Math.ceil(Math.min(pa, pb) - 1e-6)), xb = Math.min(x1, Math.floor(Math.max(pa, pb) + 1e-6));
              for (let px = xa; px <= xb; px++) data[row + px] = idx;
            }
          }
        } else if (Array.isArray(s.points) && s.points.length > 0) {
          const r = s.radius || 450;
          const pts = s.points.map(xzOf);
          const stamp = (ax, az, bx, bz) => {
            const x0 = Math.max(0, Math.floor(toPx(Math.min(ax, bx) - r))), x1 = Math.min(W - 1, Math.ceil(toPx(Math.max(ax, bx) + r)));
            const y0 = Math.max(0, Math.floor(toPy(Math.max(az, bz) + r))), y1 = Math.min(H - 1, Math.ceil(toPy(Math.min(az, bz) - r)));
            for (let py = y0; py <= y1; py++) {
              const wz = fromPy(py);
              for (let px = x0; px <= x1; px++) {
                if (distToSegment2D(fromPx(px), wz, ax, az, bx, bz) <= r) data[py * W + px] = idx;
              }
            }
          };
          if (pts.length === 1) stamp(pts[0][0], pts[0][1], pts[0][0], pts[0][1]);
          else for (let i = 0; i < pts.length - 1; i++) stamp(pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1]);
        }
      });
      const ms = Math.round(bwNow() - t0);
      if (ms > 200) StudioDiag.mark('warn', 'buildStrokeGrid.slow', { ms, W, H, strokeCount: strokes.length, polyVertices, maxPolyVertices });
      return { W, H, hw, hh, ext, corner: !!corner, data, strokes };
    }

    /**
     * True while the ground under the paint is the Studio's own sketch: no terrain raster, or the raster the Raise / Lower brushes baked from the sketch (tag 'baked', see
     * ensureEditableMaps). Anything else (an imported or loaded heightmap or biome map) is somebody else's land.
     */
    _sketchTerrain() {
      const m = this.importedMaps;
      return !m || (!!m.hasHeight && m.tag === 'baked');
    }

    /**
     * Elevation the paint brush forces (studio datum). Paint that raises ground (land biomes, mountains, lava crust) lifts ground to its level along a coast ramp that grows
     * with the distance from the paint's edge (_coastWeight), so a shore slopes instead of standing as a one-pixel wall.
     *  - Sketch terrain (_sketchTerrain): ANY ground below the paint's level is lifted toward it (base + (level - base) * weight), higher ground keeps its height: painted land
     *    is "at least +18 m here" (mountains 160, lava crust 2), with no step at the 0 m contour where raised ground meets lifted sea floor. The Lower brush can therefore not
     *    dig below that level inside the paint; it still digs raised ground above it.
     *  - An imported / loaded terrain: only SEA FLOOR (elevation <= 0) is lifted, land that is already above the sea is never moved (so a hollow of imported land under paint stays
     *    a hollow, and the sea floor beside it is lifted to +18 m: a trench along the 0 m contour, as before).
     * Fixed-level paint (water, ice, river / lake beds) and lava crust over ground at its level or above ignore all this and keep their old rules.
     */
    _paintElevation(elevation, stroke, wx, wz, state) {
      let swId = (stroke.swatchId || '').toLowerCase();
      if (swId === 'gamedecides') return elevation;                 // no opinion: the ground stays as it is
      if (swId.startsWith('ewd:')) {                                // an Expand World Data biome is raised like its base terrain biome
        const t = ewdTerrainOf(swId);
        swId = t === 'ocean' ? 'ocean' : (t === 'mountain' ? 'mountain' : 'meadows');
      }
      if (swId === 'ocean' || swId === 'deepocean') return -80.0;
      if (swId === 'oceanshallows') return -8.0;
      if (swId === 'iceocean' || swId === 'hotocean') return -60.0;
      if (swId === 'packicefloe') return -2.0;
      if (swId === 'riverflow') return Math.min(elevation, -4.0);
      if (swId === 'lakebasin') return Math.min(elevation, Math.max(-14.0, elevation - 30.0));     // a pit at most 30 m deep: it holds water only where that reaches below the sea
      const sketch = this._sketchTerrain(), lifts = (target) => sketch ? elevation < target : elevation <= 0;
      if (swId === 'lavacrust') return lifts(2.0) ? this._coastLift(elevation, 2.0, wx, wz, state) : 2.0;           // a fixed 2 m crust: ground above it is still set down to it
      if (swId.includes('mountain')) return lifts(160.0) ? this._coastLift(elevation, 160.0, wx, wz, state) : Math.max(elevation, 160.0);
      // Land biomes: painting land over water raises it to dry land; ground that is already higher keeps its shape.
      return lifts(18.0) ? this._coastLift(elevation, 18.0, wx, wz, state) : elevation;
    }

    /** `elevation` raised towards `target` by the shore ramp at this point (the full step where there is no ramp: coast width 0, no field). */
    _coastLift(elevation, target, wx, wz, state) {
      const w = this._coastWeight(wx, wz, state);
      return w >= 1 ? target : elevation + (target - elevation) * w;
    }

    /**
     * 0..1: how far up the shore ramp a point of shore paint stands (smoothstep of the coast field at the point, bilinear). 1 = full height. The field is the same
     * function of (strokes, coast width, world extent) wherever it is sampled, so the preview, the 3D view, the exported heightmap and sampleElevation agree.
     */
    _coastWeight(wx, wz, state) {
      const f = this._coastField(state);
      if (!f) return 1;
      const G = f.G, u = (wx / f.side + 0.5) * (G - 1), v = (0.5 - wz / f.side) * (G - 1);
      if (!(u >= 0 && u <= G - 1 && v >= 0 && v <= G - 1)) return 1;           // beyond the world's square (and NaN): no ramp
      const x0 = Math.min(G - 2, Math.floor(u)), y0 = Math.min(G - 2, Math.floor(v)), fx = u - x0, fy = v - y0, T = f.T, i = y0 * G + x0;
      const t = (T[i] * (1 - fx) + T[i + 1] * fx) * (1 - fy) + (T[i + G] * (1 - fx) + T[i + G + 1] * fx) * fy;
      return t >= 1 ? 1 : (t <= 0 ? 0 : t * t * (3 - 2 * t));
    }

    /** The coast field for the current paint, or null when there is no ramp to apply (coast width 0, no shore paint). Rebuilt only when the paint, the width or the world extent changes. */
    _coastField(state) {
      const proj = ProjectStore.get();
      const strokes = proj && proj.paintStrokes;
      const width = coastWidthOf(proj);
      if (!(width > 0) || !Array.isArray(strokes) || strokes.length === 0 || strokes.length > 32000) return null;
      const R = Number(state && state.worldSize) || 0, E = Number(state && state.edgeSize) || 0;
      const c = this._coast, ver = ProjectStore.version;
      if (c && c.ver === ver && !this._coastDirty && c.strokes === strokes && c.n === strokes.length && c.width === width && c.R === R && c.E === E) return c.field;
      const sig = coastSignature(strokes);
      if (c && c.sig === sig && c.width === width && c.R === R && c.E === E) { c.ver = ver; c.strokes = strokes; c.n = strokes.length; this._coastDirty = false; return c.field; }
      const field = this._buildCoastField(strokes, width, R, E);
      this._coast = { ver, strokes, n: strokes.length, sig, width, R, E, field };
      this._coastDirty = false;
      return field;
    }

    /**
     * { T: Float32Array(G*G), G, side }: per cell of the world square (corner convention, like the export grids) the position of the cell on its shore ramp, 0 at the edge of the
     * shore paint to 1 at a full ramp width inside it (0 outside the paint). The distance to the paint's edge is an exact Euclidean distance transform of the paint mask (later
     * strokes win, water strokes are not shore) less half a cell; the ramp is `width`, or the local thickness of the paint where that is smaller (an islet or a thin strip
     * still rises to its full height at its middle instead of staying awash), and never narrower than COAST_MIN_PX pixels of a 2048 px heightmap.
     */
    _buildCoastField(strokes, width, R, E) {
      const side = 2 * (R + E);
      if (!(side > 0)) return null;
      const effW = Math.max(width, COAST_MIN_PX * side / 2047);
      const G = Math.max(COAST_GRID_MIN, Math.min(COAST_GRID_MAX, Math.ceil(side / (effW / COAST_CELLS_PER_WIDTH))));
      const grid = this._buildStrokeGrid(G, G, side / 2, true);
      if (!grid) return null;
      const cell = side / (G - 1), raising = strokes.map(isRaisingPaint), data = grid.data;
      let minX = G, maxX = -1, minY = G, maxY = -1;
      for (let y = 0; y < G; y++) {
        const row = y * G;
        for (let x = 0; x < G; x++) {
          const k = data[row + x];
          if (k >= 0 && raising[k]) { if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
        }
      }
      const T = new Float32Array(G * G), field = { T, G, side };
      if (maxX < 0) return field;
      // the box of the shore paint plus a ring of cells outside it (cells beyond the box are not paint, so nothing nearer than that ring can matter), clipped to the grid
      const x0 = Math.max(0, minX - 1), x1 = Math.min(G - 1, maxX + 1), y0 = Math.max(0, minY - 1), y1 = Math.min(G - 1, maxY + 1), bw = x1 - x0 + 1, bh = y1 - y0 + 1;
      const BIG = 1e9, f = new Float32Array(bw * bh), d2 = new Float32Array(bw * bh);
      for (let y = 0; y < bh; y++) for (let x = 0; x < bw; x++) { const k = data[(y0 + y) * G + x0 + x]; f[y * bw + x] = (k >= 0 && raising[k]) ? BIG : 0; }
      const n = Math.max(bw, bh), v = new Int32Array(n), z = new Float64Array(n + 1), col = new Float32Array(n), out = new Float32Array(n);
      const edt = (len) => {                                                        // 1-D squared distance transform of col[0..len) into out[0..len) (Felzenszwalb & Huttenlocher)
        let k = 0; v[0] = 0; z[0] = -Infinity; z[1] = Infinity;
        for (let q = 1; q < len; q++) {
          let s = ((col[q] + q * q) - (col[v[k]] + v[k] * v[k])) / (2 * q - 2 * v[k]);
          while (s <= z[k]) { k--; s = ((col[q] + q * q) - (col[v[k]] + v[k] * v[k])) / (2 * q - 2 * v[k]); }
          k++; v[k] = q; z[k] = s; z[k + 1] = Infinity;
        }
        k = 0;
        for (let q = 0; q < len; q++) { while (z[k + 1] < q) k++; out[q] = (q - v[k]) * (q - v[k]) + col[v[k]]; }
      };
      for (let x = 0; x < bw; x++) { for (let y = 0; y < bh; y++) col[y] = f[y * bw + x]; edt(bh); for (let y = 0; y < bh; y++) d2[y * bw + x] = out[y]; }
      for (let y = 0; y < bh; y++) { const o = y * bw; for (let x = 0; x < bw; x++) col[x] = d2[o + x]; edt(bw); for (let x = 0; x < bw; x++) d2[o + x] = out[x]; }
      // metres from the paint's edge (the nearest non-paint cell centre is half a cell beyond the edge); no non-paint cell in the grid at all: infinitely deep
      const dist = d2;                                                              // reused in place
      for (let i = 0; i < dist.length; i++) { const q = d2[i]; dist[i] = f[i] === 0 ? 0 : (q >= BIG / 2 ? BIG : Math.max(0, Math.sqrt(q) - 0.5) * cell); }
      // the local thickness: the deepest the paint gets within one ramp width (a square window, separable running maximum)
      const rad = Math.max(1, Math.ceil(effW / cell)), mx = new Float32Array(bw * bh), dq = new Int32Array(n + 1);
      const runMax = (len) => {                                                     // out[i] = max(col[i - rad .. i + rad]) with a monotonic queue
        let head = 0, tail = 0, nextIn = 0;
        for (let i = 0; i < len; i++) {
          const hi = Math.min(len - 1, i + rad);
          while (nextIn <= hi) { while (tail > head && col[dq[tail - 1]] <= col[nextIn]) tail--; dq[tail++] = nextIn++; }
          while (dq[head] < i - rad) head++;
          out[i] = col[dq[head]];
        }
      };
      for (let y = 0; y < bh; y++) { const o = y * bw; for (let x = 0; x < bw; x++) col[x] = dist[o + x]; runMax(bw); for (let x = 0; x < bw; x++) mx[o + x] = out[x]; }
      for (let x = 0; x < bw; x++) { for (let y = 0; y < bh; y++) col[y] = mx[y * bw + x]; runMax(bh); for (let y = 0; y < bh; y++) mx[y * bw + x] = out[y]; }
      for (let y = 0; y < bh; y++) {
        const o = y * bw, to = (y0 + y) * G + x0;
        for (let x = 0; x < bw; x++) {
          const dm = dist[o + x];
          if (dm <= 0) continue;
          const run = Math.min(effW, mx[o + x]);
          T[to + x] = dm >= run ? 1 : dm / run;
        }
      }
      return field;
    }

    _procedural(wx, wz, state, R) {
      const noise = this.getNoise(state.worldSeed);
      const d = Math.hypot(wx, wz) / R;
      let elevation;

      const edgeThreshold = Math.max(0.85, (R - state.edgeSize) / R);
      if (state.edgeDropOff && d > edgeThreshold) {
        const falloff = (d - edgeThreshold) / (1.0 - edgeThreshold);
        this._edgeHit = true;
        return -120 * Math.min(1.0, Math.pow(falloff, 1.8)) + (state.seaLevel || 0);
      }

      const continentScale = 2.4 / (state.continentSize || 0.5);
      const nx = (wx / R) * continentScale;
      const nz = (wz / R) * continentScale;

      const baseContinents = noise.fBm(nx, nz, 4, 2.0, 0.5);
      const landBias = (state.continentSize - 0.5) * 1.4;
      elevation = (baseContinents + landBias) * 55;

      if (state.oceanChannels) {
        const channelNoise = Math.abs(noise.noise2D(nx * 1.5 + 13.5, nz * 1.5 - 7.2));
        if (channelNoise < 0.12 && elevation > -5) {
          elevation -= (0.12 - channelNoise) * 120;
        }
      }

      const mScale = 3.5 * state.ridgeScale;
      const mx = (wx / R) * mScale + 55.0;
      const mz = (wz / R) * mScale + 33.0;
      const ridgeVal = noise.ridgedNoise(mx, mz, 3);

      let centerInhibition = 1.0;
      if (!state.mountainsAllowedAtCenter) {
        centerInhibition = Math.min(1.0, Math.max(0.0, (d - 0.12) / 0.15));
      }

      // Mountains grow on land only. The land mask fades in over the first 25 m above the -5 m threshold (a hard `elevation > -5` switch
      // put 500 m vertical cliffs along every coast where a ridge met the sea, which no heightmap can encode and the 3D view showed as walls).
      const landT = Math.min(1, Math.max(0, (elevation + 5) / 25));
      const landW = landT * landT * (3 - 2 * landT);
      if (landW > 0) {
        const mountainFactor = state.mountainsAmount * centerInhibition;
        const mountainHeight = Math.pow(Math.max(0, ridgeVal - 0.35), 2.2) * 450 * mountainFactor * landW;
        elevation += mountainHeight;
        if (state.highTerrain && mountainHeight > 100) {
          // High terrain exaggerates tall ridges. It ramps in over 100..200 m of ridge height (it used to switch on at 100 m with a 180 m step).
          const ht = Math.min(1, (mountainHeight - 100) / 100);
          elevation += mountainHeight * 1.8 * (ht * ht * (3 - 2 * ht));
        }
      }

      if (state.rivers && elevation > 8 && elevation < 180) {
        const riverVal = Math.abs(noise.noise2D(nx * 3.2 - 20.0, nz * 3.2 + 10.0));
        if (riverVal < 0.035) elevation = Math.max(0, elevation - (0.035 - riverVal) * 450);
      }

      if (elevation > 0) {
        elevation += noise.noise2D(nx * 12.0, nz * 12.0) * 4 * state.roughness;
      }

      // The game clamps mountain peaks to 600 m absolute (570 studio): soft-saturate the procedural preview into that range
      // (a hard clamp would leave flat plateaus).
      if (elevation > 350) elevation = 350 + 220 * Math.tanh((elevation - 350) / 220);
      // vanilla cuts a 400 m strait around the Ashlands and Deep North rings (CreateAshlandsGap / CreateDeepNorthGap multiply the height); the rings
      // follow the layout, the 400 m does not
      if (elevation > 0) elevation *= Polar.gap(wx, wz, layoutRatio(state));
      return elevation - (state.seaLevel || 0);
    }

    /**
     * Base terrain in studio datum (sea = 0): the elevation raster (bilinear) if one exists, otherwise the biome-derived
     * plateau / blank canvas / procedural preview. No mountains, lakes, layers or paint.
     */
    sampleBase(wx, wz, state) {
      this._edgeHit = false;
      const m = this.importedMaps;
      const R = (m && m.worldSize) ? m.worldSize : state.worldSize;
      if (m && m.hasHeight) {
        const raw = this._rasterElev(m, wx, wz, this._rasterSide(m, state));
        if (raw === null) return -120.0;           // outside the map: ocean abyss (the game falls back to vanilla terrain here)
        return raw - seaOffsetMeters(state);
      }
      if (m && m.hasBiome) {
        const b = this.sampleBiome(wx, wz, 10, state, { skipPaint: true });
        let e;
        if (b === 'ocean') e = -35.0;
        else if (b.includes('mountain')) e = 160.0;
        else if (b.includes('swamp')) e = 2.0;
        else if (b.includes('deepNorth')) e = 80.0;
        else if (b.includes('mistlands')) e = 65.0;
        else e = 28.0;
        return e - seaOffsetMeters(state);
      }
      if (state.blankCanvas) {
        return (state.blankElevation != null ? state.blankElevation : -15) - (state.seaLevel || 0);
      }
      return this._procedural(wx, wz, state, R);
    }

    /**
     * Mountain contribution: a line-by-line port of the game's MountainSet.Apply (BetterWorlds.Mountains), crag noise included
     * (CragNoise is pure integer hashing, so this matches the game to float precision).
     *   per segment a->b: t = projection (0..1), dist = distance to the spine, half = max(width/2, 10)
     *   peak     = clamp(lerp(a.h, b.h, t), 50, 600) * (1 - 0.15 sin(pi t))          (absolute Y, saddle between nodes)
     *   falloff  = cos(dist/half * pi/2) ^ clamp(sharpness, 0.5, 3); crags: += noise * jaggedness * 0.18 * sin(dist/half * pi), clamped 0..1
     *   delta    = falloff * (peak - base);  result = base + max(0, max delta) + min(0, min delta)
     * i.e. terrain below the peak is raised toward it AND terrain above the peak is brought down toward it.
     */
    _mountainElevation(wx, wz, baseRel, ranges) {
      const baseAbs = baseRel + SEA_Y;
      if (!Number.isFinite(baseAbs)) return baseRel;
      let raise = 0, lower = 0;
      for (const range of ranges) {
        if (!range || range.enabled === false) continue;
        const nodes = range.nodes || range.points;
        if (!nodes || nodes.length < 2) continue;
        const width = Number.isFinite(Number(range.width)) ? Number(range.width) : 500;
        const halfWidth = Math.max(width * 0.5, 10);
        const sharp = Number.isFinite(Number(range.sharpness)) ? Math.min(3.0, Math.max(0.5, Number(range.sharpness))) : 1.2;
        const jag = Number.isFinite(Number(range.jaggedness)) ? Math.min(1.0, Math.max(0, Number(range.jaggedness))) : 0.2;
        const fallbackH = Number.isFinite(Number(range.maxHeight)) ? Number(range.maxHeight) : 280;
        for (let i = 0; i < nodes.length - 1; i++) {
          const a = nodes[i], b = nodes[i + 1];
          if (!a || !b) continue;
          const ax = a.x, az = a.z, bx = b.x, bz = b.z;
          if (!Number.isFinite(ax) || !Number.isFinite(az) || !Number.isFinite(bx) || !Number.isFinite(bz)) continue;
          const abx = bx - ax, abz = bz - az;
          const lenSq = abx * abx + abz * abz;
          if (!(lenSq >= 1)) continue;
          const segLen = Math.sqrt(lenSq);
          const invLen = 1 / segLen;
          let t = ((wx - ax) * abx + (wz - az) * abz) / lenSq;
          t = t < 0 ? 0 : (t > 1 ? 1 : t);
          const dist = Math.hypot(wx - (ax + t * abx), wz - (az + t * abz));
          if (dist >= halfWidth) continue;
          const ha = (Number.isFinite(Number(a.height)) ? Number(a.height) : fallbackH) + SEA_Y;
          const hb = (Number.isFinite(Number(b.height)) ? Number(b.height) : fallbackH) + SEA_Y;
          let peak = ha + (hb - ha) * t;
          peak = peak < 50 ? 50 : (peak > 600 ? 600 : peak);
          const saddleDepth = 0.15 + jag * 0.22;
          peak *= 1 - Math.sin(t * Math.PI) * saddleDepth;
          const normDist = dist / halfWidth;
          let effDist = normDist;
          let alpine = 0.5;
          let spur = 0.5;
          if (jag > 0.01) {
            const warp = cragNoise.sampleAt(wx, wz, 0.0016) * (jag * 0.44) * (1 - normDist);
            effDist = normDist + warp;
            effDist = effDist < 0 ? 0 : (effDist > 1 ? 1 : effDist);
            alpine = cragNoise.ridgedFbm(wx, wz);
            const along = t * segLen;
            const across = ((wx - ax) * (-abz) + (wz - az) * abx) * invLen;
            const spurRaw = 1 - Math.abs(cragNoise.sampleAt(along * 0.0034 + warp * 2.1, across * 0.00095, 1.0));
            spur = spurRaw * spurRaw;
            peak *= 1 + (alpine - 0.44) * (jag * 0.65);
            peak = peak < 50 ? 50 : (peak > 600 ? 600 : peak);
          }
          let falloff = Math.pow(Math.cos(effDist * (Math.PI * 0.5)), sharp);
          let benchMeters = 0;
          if (jag > 0.01) {
            const flankMask = Math.sin(effDist * Math.PI);
            const relief = 0.58 * alpine + 0.42 * spur;
            const shaped = 0.36 + 1.24 * relief;
            const blend = 1 + (shaped - 1) * jag * flankMask;
            falloff = falloff * blend;
            falloff = falloff < 0 ? 0 : (falloff > 1 ? 1 : falloff);
            const approxY = baseAbs + falloff * (peak - baseAbs);
            benchMeters = Math.sin(approxY * 0.16) * (2.6 * jag) * flankMask * (1 - normDist);
          }
          const delta = falloff * (peak - baseAbs) + benchMeters;
          if (delta > raise) raise = delta; else if (delta < lower) lower = delta;
        }
      }
      return baseAbs + raise + lower - SEA_Y;
    }

    /**
     * Full preview elevation (studio datum), in the order of the game's GetBiomeHeight postfixes: the exported ground (base + paint strokes, which travel in
     * heightmap.png), mountain spines, the terrain delta, the river carve (320), then lake bowls, baked layers and polar removal.
     */
    sampleElevation(wx, wz, state) {
      let elevation = this.sampleExportElevation(wx, wz, state);
      this._bcShift = 0;
      if (this._edgeHit) return elevation;
      // 1b. Better Continents' terrain keys (section 4H): what the game makes of the heightmap with Blend / Add / Mask, Override All, Alpha, the roughmap,
      //     the centre clamp and the Mountain / Mistlands noise. The labels stay the design's (_bcShift lets the backdrop take it back out).
      if (this.bcPreviewActive(state)) {
        const e0 = elevation;
        elevation = this.bcGameElevation(elevation, wx, wz, state);
        this._bcShift = elevation - e0;
      }
      const R = (this.importedMaps && this.importedMaps.worldSize) ? this.importedMaps.worldSize : state.worldSize;
      const proj = ProjectStore.get();

      // 2. Mountain spines
      if (proj && proj.mountains && Array.isArray(proj.mountains.ranges) && proj.mountains.ranges.length) {
        elevation = this._mountainElevation(wx, wz, elevation, proj.mountains.ranges);
      }

      // 2b. Terrain delta layer: the game adds it to the final height after Lands and Mountains. Only when the preview IS the game's terrain
      //     (a raster exists, or the maps travel with the export); on the procedural preview it is shown as shading instead.
      if (this.deltaLayer && this._deltaActive()) elevation += this.sampleDelta(wx, wz);

      // 2b2. Worldgen carved lake basins (CarveBasin === true): mirrors Patch_LakeBasins_GetBiomeHeight (Priority 325, before river carve so outlet rivers/waterfalls cut through the rim).
      const lakesList = (proj && proj.lakes && Array.isArray(proj.lakes.Lakes)) ? proj.lakes.Lakes : [];
      for (let li = 0; li < lakesList.length; li++) {
        const lake = lakesList[li];
        const c = lake && lake.Center;
        if (!c || lake.CarveBasin !== true) continue;
        const rr = Number(lake.Radius);
        const r = Number.isFinite(rr) ? Math.min(2000, Math.max(5, rr)) : 60;
        const dx = wx - c.x, dz = wz - c.z;
        const d = Math.hypot(dx, dz);
        const rEff = r * lakeBasinShoreFactor(dx, dz, c.x, c.z);
        if (d >= rEff * 1.35) continue;
        const wlRaw = Number(lake.WaterLevel ?? lake.WaterSurfaceElevation);
        const waterElev = Number.isFinite(wlRaw) ? Math.min(570, Math.max(0, wlRaw)) : 55;
        const bdRaw = Number(lake.BedDepth ?? lake.MaxBasinDepth);
        const bedDepth = Number.isFinite(bdRaw) ? Math.min(60, Math.max(1, bdRaw)) : 12;
        elevation = lakeBowlTarget(d, rEff, waterElev, bedDepth, elevation, 3.2);
      }

      // 2c. River carve (rivers.json): the game's GetBiomeHeight postfix runs right after the delta/basins (Harmony priority 320) and only lowers the ground.
      //     Studio datum (sea = 0), so the same call as the game's with seaRelative.
      const rset = this._riverSet(proj, state);
      if (rset) elevation = riverCarveLib.apply(rset, wx, wz, elevation);

      // 3. Runtime-excavated lake basins (Excavated === true).
      for (let li = 0; li < lakesList.length; li++) {
        const lake = lakesList[li];
        const c = lake && lake.Center;
        if (!c || lake.Excavated !== true || lake.CarveBasin === true) continue;
        const rr = Number(lake.Radius);
        const r = Number.isFinite(rr) ? Math.min(2000, Math.max(5, rr)) : 350;
        const d = Math.hypot(wx - c.x, wz - c.z);
        if (d >= r * 1.35) continue;
        const wlRaw = Number(lake.WaterLevel ?? lake.WaterSurfaceElevation);
        const waterElev = Number.isFinite(wlRaw) ? Math.min(570, Math.max(0, wlRaw)) : 85;
        const bdRaw = Number(lake.BedDepth ?? lake.MaxBasinDepth);
        const bedDepth = Number.isFinite(bdRaw) ? Math.min(60, Math.max(1, bdRaw)) : 18;
        elevation = lakeBowlTarget(d, r, waterElev, bedDepth, elevation);
      }

      // 4. Baked polygon layers: the game's ShapeFillEngine.FillElevationCore. Weight 1 inside the polygon, a smoothstep skirt of FeatherWidth
      //    metres outside it, times Opacity; height = lerp(current, target, weight). Shape-elevation and baked-town layers aim at their
      //    ElevationValue, water-volume layers at ElevationValue - 4 m.
      if (proj && proj.layers && Array.isArray(proj.layers.Layers)) {
        for (const layer of proj.layers.Layers) {
          if (!layer || !layer.IsBaked || layer.IsEnabled === false) continue;
          const lt = layerTypeInt(layer);
          if (lt !== 0 && lt !== 3 && lt !== 4) continue;
          const poly = layer.PolygonPoints || layer.Polygon || layer.Vertices;
          if (!Array.isArray(poly) || poly.length < 3) continue;
          const target = Number(layer.ElevationValue ?? layer.TargetElevation ?? 35) - (lt === 4 ? 4 : 0);
          if (!Number.isFinite(target)) continue;
          const featherRaw = Number(layer.FeatherWidth);
          const feather = Math.max(0, Number.isFinite(featherRaw) ? featherRaw : 8);
          const opRaw = Number(layer.Opacity);
          const opacity = Math.min(1, Math.max(0, Number.isFinite(opRaw) ? opRaw : 1));
          let w;
          if (isPointInPolygon2D(wx, wz, poly)) w = 1;
          else if (feather > 0.01) {
            let edge = Infinity;
            for (let i = 0; i < poly.length; i++) {
              const a = xzOf(poly[i]), b = xzOf(poly[(i + 1) % poly.length]);
              const dd = distToSegment2D(wx, wz, a[0], a[1], b[0], b[1]);
              if (dd < edge) { edge = dd; if (edge === 0) break; }
            }
            if (edge >= feather) continue;
            const tt = 1 - edge / feather;
            w = tt * tt * (3 - 2 * tt);
          } else continue;
          w *= opacity;
          if (w > 0.001) elevation = elevation + (target - elevation) * w;
        }
      }

      // 5. (Paint strokes are part of the exported ground, applied first: the game reads them from heightmap.png, so the river carve and the delta sit on top.)

      // 6. Polar landmass exclusion
      //    The game's rings (absolute metres), blended down to the -28 m floor over 250 m (see Polar / PolarWorldgen.cs).
      const pf = polarFlags(proj, state);
      if (pf.ash || pf.north) elevation = Polar.lower(elevation + SEA_Y, wx, wz, pf.ash, pf.north, layoutRatio(state)) - SEA_Y;
      return elevation;
    }

    /** The indexed river set for the project's rivers (rebuilt when the project changes), or null: no rivers, or no carve library. */
    _riverSet(proj, state) {
      if (this._noRivers) return null;       // withoutRivers(): the natural ground
      const lib = riverCarveLib || (riverCarveLib = (typeof RiverCarve !== 'undefined') ? RiverCarve : null);
      const sec = proj && proj.rivers;
      if (!lib || !sec || !Array.isArray(sec.Rivers) || sec.Rivers.length === 0) return null;
      // a point beyond the world (radius + edge) is dropped by the game (outside-world), so the preview does not carve it either
      const total = (state && Number.isFinite(Number(state.worldSize)) && Number.isFinite(Number(state.edgeSize))) ? Number(state.worldSize) + Number(state.edgeSize) : undefined;
      const c = this._riverCache, ver = ProjectStore.version;
      if (c && c.sec === sec && c.ver === ver && c.total === total) return c.set;
      let set = null;
      try { const b = lib.build(sec, total === undefined ? { seaRelative: true } : { seaRelative: true, worldTotalRadius: total }); set = b && !b.empty ? b : null; } catch (e) { set = null; }
      this._riverCache = { sec, ver, total, set };
      return set;
    }

    /**
     * Runs fn() with the river carve switched off: sampleElevation (and the backdrop's cache key) see the NATURAL ground. fn may return a promise; the switch
     * is restored when it settles. Pages that need the ground without channels (the river builder) use this instead of nulling proj.rivers.
     */
    withoutRivers(fn) {
      const prev = this._noRivers;
      this._noRivers = true;
      let r;
      try { r = fn(); } catch (e) { this._noRivers = prev; throw e; }
      if (r && typeof r.then === 'function') return r.then(v => { this._noRivers = prev; return v; }, e => { this._noRivers = prev; throw e; });
      this._noRivers = prev;
      return r;
    }

    /** The part of the terrain the game's heightmap carries: base raster/procedural + paint-brush elevation. */
    sampleExportElevation(wx, wz, state) {
      let e = this.sampleBase(wx, wz, state);
      if (this._edgeHit) return e;
      const stroke = this.getActivePaintStroke(wx, wz);
      if (stroke) e = this._paintElevation(e, stroke, wx, wz, state);
      return e;
    }

    /**
     * The biome label (a base biome id, or a swatch id of the paint palette) at a point. An imported altbiomemap.png shows its alt biomes here (preview
     * only; the file itself is exported untouched): where it has a colour the game reads as a palette alt biome whose parents include the land's base biome,
     * the label becomes that alt's swatch. A painted stroke always wins. opts.skipPaint / opts.skipAlt: the label without strokes / without the overlay.
     */
    sampleBiome(wx, wz, elev, state, opts) {
      const label = this._sampleBiomeBase(wx, wz, elev, state, opts);
      const L = this.altLayer;
      if (!L || !L.rgb || (opts && opts.skipAlt)) return label;
      if (!(opts && opts.skipPaint)) { const stroke = this.getActivePaintStroke(wx, wz); if (stroke && stroke.swatchId) return label; }
      const sw = this._swatchOf(label);
      const base = sw ? (sw.alt ? (sw.base || (WorldPalette.getAlt(sw.alt) || {}).firstParent) : sw.id) : String(label);
      if (!WorldPalette.baseIds || !WorldPalette.baseIds.includes(base) || base === 'ocean') return label;      // only land takes an alt biome
      const side = this.importedMaps ? this._rasterSide(this.importedMaps, state) : 2 * (state.worldSize + (state.edgeSize || 0));
      const q = this._altRaw(L, wx, wz, side);
      if (!q || (q[0] < 8 && q[1] < 8 && q[2] < 8)) return label;
      const c = WorldPalette.classifyPixel(q[0], q[1], q[2]);
      if (!c.alt) return label;
      const alt = WorldPalette.getAlt(c.alt);
      if (!alt || !alt.parents.includes(base)) return label;
      return WorldPalette.swatchFor(base, alt.id) || label;
    }

    /** The overlay's raw colour [r, g, b] at a world point (nearest pixel, corner-aligned like the biome map), or null outside the square. */
    _altRaw(L, wx, wz, side) {
      const u = wx / side + 0.5, v = 0.5 - wz / side;
      if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) return null;
      const x = Math.min(L.width - 1, Math.max(0, Math.round(u * (L.width - 1))));
      const y = Math.min(L.height - 1, Math.max(0, Math.round(v * (L.height - 1))));
      const o = (y * L.width + x) * 3;
      return [L.rgb[o], L.rgb[o + 1], L.rgb[o + 2]];
    }

    _sampleBiomeBase(wx, wz, elev, state, opts) {
      if (this.noiseWorld(state)) return 'gameDecides';           // section 4I: the noise alone shapes the world; the game decides its biomes (no biomemap.png)
      const m = this.importedMaps;
      const proj = ProjectStore.get();
      const pf = polarFlags(proj, state);
      const rmAsh = pf.ash, rmNorth = pf.north;
      // The game lays its biome bands, rings and gaps out by distance from the centre; with the scaled layout (contract A3.1) all of them are
      // vanilla's metres x k, k = WorldRadius / 10000 (layoutValues has the numbers). R is "10 km of this world": the Studio's noise is sampled
      // in fractions of it, so the patches grow with the world like the bands. (For the vanilla layout k = 1: absolute metres.)
      const k = layoutRatio(state);
      const R = WORLD_RADIUS_VANILLA * k;

      // 1. Paint strokes override the biome
      if (!(opts && opts.skipPaint)) {
        const stroke = this.getActivePaintStroke(wx, wz);
        if (stroke && stroke.swatchId) {
          const lower = stroke.swatchId.toLowerCase();
          if (lower === 'ocean' || lower === 'deepocean' || lower === 'oceanshallows' || lower === 'iceocean' || lower === 'hotocean' || lower === 'packicefloe') {
            return 'ocean';
          }
          if (lower === 'gamedecides') return 'gameDecides';
          return stroke.swatchId;
        }
      }

      // Imported / baked Better Continents biome raster (nearest pixel)
      if (m && m.hasBiome) {
        const side = this._rasterSide(m, state);
        const u = (wx / side) + 0.5;
        const v = 0.5 - (wz / side);
        if (u >= 0 && u <= 1 && v >= 0 && v <= 1) {
          const px = Math.min(m.width - 1, Math.max(0, Math.round(u * (m.width - 1))));
          const py = Math.min(m.height - 1, Math.max(0, Math.round(v * (m.height - 1))));
          const idx = (py * m.width + px) * 4;
          const r = m.biome[idx], g = m.biome[idx + 1], b = m.biome[idx + 2];
          // black (all channels < 8, the game's BiomeMapData) is "no opinion": the game decides there, and an export keeps it black
          if (r < 8 && g < 8 && b < 8) return 'gameDecides';
          let label = elev <= 0 ? 'ocean' : 'meadows';
          const ewdHit = this._ewdRgb && this._ewdRgb.get((r << 16) | (g << 8) | b);
          if (ewdHit) label = ewdHit;                               // an Expand World Data colour of the map's biomemap_names.json (exact, as the game reads it)
          else if (WorldPalette && typeof WorldPalette.matchGplColor === 'function') {
            const matched = WorldPalette.matchGplColor(r, g, b);
            if (matched) label = matched;
          }
          // polar removal acts on the raster's labels too (the game's biome postfix runs after the map): a removed pole's own label, or anything
          // past the blend band, is Ocean; dry land inside the band keeps its label until the height sinks below the sea
          if (rmAsh || rmNorth) {
            const low = String(label).toLowerCase();
            if ((rmAsh && low === 'ashlands') || (rmNorth && low === 'deepnorth') || Polar.removedMakesOcean(wx, wz, elev, rmAsh, rmNorth, k)) return 'ocean';
          }
          return label;
        }
        return 'ocean';
      }

      if (proj && proj.ewd && proj.ewd.ewdWorld) return 'gameDecides';         // an "EWD world": wherever nothing is painted, Expand World Data decides
      if (elev <= 0) return 'ocean';
      // the game's rings (absolute metres). A removed pole: Ocean past the blend band, ordinary land biomes while the blended height is still dry.
      // Vanilla's GetBiome tests IsAshlands before IsDeepnorth, so where both rings hold (only far outside a scaled world: a vanilla-layout world
      // wider than 16 km) the Ashlands win.
      if (Polar.ashlandsRing(wx, wz, k) > 0) {
        if (!rmAsh) return 'ashlands';
        if (Polar.removedMakesOcean(wx, wz, elev, true, false, k)) return 'ocean';
      } else if (Polar.deepNorthRing(wx, wz, k) > 0) {
        if (!rmNorth) return 'deepNorth';
        if (Polar.removedMakesOcean(wx, wz, elev, false, true, k)) return 'ocean';
      }
      if (elev >= 120) return 'mountain';

      // Valheim's own biome bands (WorldGenerator.GetBiome), in metres from the centre, at the numbers the layout transpilers write for this world
      // (layoutValues: vanilla's 2000 / 6000 / 3000 / 8000 / 600 / 5000 ... x the layout ratio). The wobble (WorldAngle x 100) is added to the
      // double bands and is NOT scaled. The patchiness inside a band comes from the Studio's own noise: this is a preview, not Valheim's noise.
      const lv = layoutValues(state);
      const num = Math.hypot(wx, wz);
      const wob = Polar.worldAngle(wx, wz) * 100;

      if (elev < 18 && num > lv.swampMin && num < lv.swampMax) {
        const noise = this.getNoise(state.worldSeed);
        const sw = noise.noise2D((wx / R) * 5 + 10, (wz / R) * 5 + 20);
        if (sw > 0.3) return 'swamp';
      }

      if (num > lv.mistlandsMin + wob && num < lv.mistlandsMax) {
        const noise = this.getNoise(state.worldSeed);
        const mm = noise.noise2D((wx / R) * 4, (wz / R) * 4);
        if (mm > 0.15) return 'mistlands';
      }

      if (elev >= 18 && elev < 90 && num > lv.plainsMin + wob && num < lv.plainsMax) {
        const noise = this.getNoise(state.worldSeed);
        const pl = noise.noise2D((wx / R) * 4.2 - 40, (wz / R) * 4.2 + 8);
        if (pl > 0.2) return 'plains';
      }

      if (num > lv.blackForestPatchMin + wob && num < lv.blackForestPatchMax) {
        const noise = this.getNoise(state.worldSeed);
        const mf = noise.noise2D((wx / R) * 6, (wz / R) * 6);
        if (mf > 0.05) return 'blackForest';
      }

      if (num > lv.blackForestAllMin + wob) return 'blackForest';
      return 'meadows';
    }

    /**
     * The rivers' share of the backdrop cache key (null: no rivers, or inside withoutRivers). The rivers stay IN the backdrop, but a live drag only touch()es the
     * project store, so the share follows a COMMIT at once (ProjectStore.save: pointer-up, an undo, an import) and a change that is never saved once it has been
     * still for RIVER_COMMIT_MS (then the store notifies, so the page redraws). In between the key stays, the cached backdrop is reused, and a drag does not
     * regenerate the 1024 x 1024 picture on every step.
     */
    _riverKeyPart(proj) {
      const rv = this._noRivers ? null : (proj.rivers && proj.rivers.Rivers);
      if (!Array.isArray(rv)) return null;
      const live = riverShapeHash(proj.rivers), sv = ProjectStore.saveVersion || 0;
      const s = this._rvk || (this._rvk = { key: null, live: null, saveVer: sv, timer: 0 });
      if (s.key === null || live === s.key || sv !== s.saveVer) {
        s.key = live; s.saveVer = sv;
        if (s.timer) { clearTimeout(s.timer); s.timer = 0; }
        return s.key;
      }
      s.live = live;
      if (s.timer) clearTimeout(s.timer);
      s.timer = setTimeout(() => { s.timer = 0; s.key = s.live; s.saveVer = ProjectStore.saveVersion || 0; try { ProjectStore.notify(); } catch (e) { /* a listener failed */ } }, RIVER_COMMIT_MS);
      if (s.timer && typeof s.timer.unref === 'function') s.timer.unref();
      return s.key;
    }

    /** The rivers' live shape hash, with none of _riverKeyPart's debounce (and so none of its timers): for callers that only READ the design (the boss check's cache key). */
    _riverLiveKey(proj) {
      const rv = this._noRivers ? null : (proj.rivers && proj.rivers.Rivers);
      return Array.isArray(rv) ? riverShapeHash(proj.rivers) : null;
    }

    /** Cheap numeric fingerprint of everything that changes the terrain, including POSITIONS (drags change it). live: read the rivers as they are now, without touching the debounce of _riverKeyPart. */
    _featureSignature(proj, live) {
      let h = 17;
      const mix = (v) => { h = (Math.imul(h, 31) + (Math.round(Number(v) * 10) | 0)) | 0; };
      if (!proj) return '0';
      const mt = proj.mountains && proj.mountains.ranges;
      if (Array.isArray(mt)) mt.forEach(r => {
        mix(r.enabled === false ? 0 : 1); mix(r.width); mix(r.maxHeight); mix(r.sharpness); mix(r.jaggedness);
        (r.nodes || r.points || []).forEach(n => { mix(n.x); mix(n.z); mix(n.height); });
      });
      const lk = proj.lakes && proj.lakes.Lakes;
      if (Array.isArray(lk)) lk.forEach(l => { mix(l.Center && l.Center.x); mix(l.Center && l.Center.z); mix(l.WaterLevel); mix(l.Radius); mix(l.BedDepth); mix(l.Excavated === true ? 1 : 2); });
      const rk = live ? this._riverLiveKey(proj) : this._riverKeyPart(proj);
      if (rk !== null) mix(rk);
      const ly = proj.layers && proj.layers.Layers;
      if (Array.isArray(ly)) ly.forEach(l => {
        mix(l.IsBaked ? 1 : 0); mix(l.IsEnabled === false ? 0 : 1); mix(layerTypeInt(l)); mix(l.ElevationValue ?? l.TargetElevation);
        (l.PolygonPoints || l.Vertices || []).forEach(v => { mix(v.x); mix(v.z); });
      });
      mix(coastWidthOf(proj));
      if (Array.isArray(proj.paintStrokes)) proj.paintStrokes.forEach(s => {
        mix(s.radius); mix((s.swatchId || '').length);
        const pts = s.points || s.polygon || [];
        mix(pts.length);
        for (let i = 0; i < pts.length; i += Math.max(1, Math.floor(pts.length / 6))) { mix(pts[i].x); mix(pts[i].z); }
        if (pts.length) { mix(pts[pts.length - 1].x); mix(pts[pts.length - 1].z); }
      });
      mix(proj.oceans && proj.oceans.RemoveAshlands ? 1 : 0);
      mix(proj.oceans && proj.oceans.RemoveDeepNorth ? 1 : 0);
      mix(proj.oceans && proj.oceans.config && proj.oceans.config.AshlandsWaterEnabled === false ? 1 : 0);
      return String(h);
    }

    computeStateHash(state, width, height, live) {
      const proj = ProjectStore.get();
      const m = this.importedMaps;
      const mapSig = m
        ? `${m.tag || 'map'}:${m.worldSize || 0}:${m.version || this.mapVersion || 0}:${m.width}x${m.height}:${m.hasHeight ? 'h' : '0'}${m.hasBiome ? 'b' : '0'}`
        : `nomap:${this.mapVersion || 0}`;
      const deltaSig = (this.deltaLayer ? `d${this.deltaLayer.version}:${this._deltaActive() ? 1 : 0}` : 'd0') + (this.altLayer ? `a${this.altLayer.version}` : 'a0');
      return [
        state.worldSize, state.edgeSize, state.worldLayout, state.worldSeed, state.continentSize, state.mountainsAmount, state.seaLevel,
        state.oceanChannels, state.rivers, state.edgeDropOff, state.mountainsAllowedAtCenter, state.highTerrain,
        state.ridgeScale, state.roughness, state.blankCanvas, state.blankElevation, state.removeAshlands, state.removeDeepNorth,
        state.backdropMode, state.sunAzimuth, state.sunElevation, state.contourInterval,
        this._featureSignature(proj, live), mapSig, deltaSig, width, height,
        state.hazardOverlay ? 1 : 0, JSON.stringify(hazardOptions(proj)), this.ewdKey ? this.ewdKey() : '',
        this.bcKey ? this.bcKey(state, proj) : ''
      ].join('|');
    }

    generateBackdropCanvas(state, targetWidth = 512, targetHeight = 512) {
      // While the user drags / paints, keep showing the last canvas (it is regenerated once when the interaction ends).
      if (this.deferRegen && this.cachedCanvas && this.cachedCanvas.width === targetWidth && this.cachedCanvas.height === targetHeight) {
        return this.cachedCanvas;
      }
      this.syncEwd();                 // the project's Expand World Data swatches (no-op when unchanged)
      const hash = this.computeStateHash(state, targetWidth, targetHeight);
      const cacheKey = `${hash}_${targetWidth}x${targetHeight}`;
      if (this.cache && this.cache.has(cacheKey)) {
        return this.cache.get(cacheKey);
      }
      if (this.cachedCanvas && this.cachedHash === hash && this.cachedCanvas.width === targetWidth && this.cachedCanvas.height === targetHeight) {
        return this.cachedCanvas;
      }

      const canvas = document.createElement('canvas');
      canvas.width = targetWidth;
      canvas.height = targetHeight;
      const ctx = canvas.getContext('2d');
      const imgData = ctx.createImageData(targetWidth, targetHeight);
      const data = imgData.data;

      const R = state.worldSize;
      const cx = targetWidth / 2;
      const cy = targetHeight / 2;
      const radiusPx = targetWidth / 2;

      const azRad = (state.sunAzimuth * Math.PI) / 180;
      const elRad = (state.sunElevation * Math.PI) / 180;
      const Lx = Math.cos(elRad) * Math.sin(azRad);
      const Ly = -Math.cos(elRad) * Math.cos(azRad);
      const Lz = Math.sin(elRad);

      const elevGrid = new Float32Array(targetWidth * targetHeight);
      const bcShift = this.bcPreviewActive(state) ? new Float32Array(targetWidth * targetHeight) : null;      // section 4H: labels from the design's heights
      const stepM = (2 * R) / targetWidth;

      const polar = polarFlags(ProjectStore.get(), state);
      const layoutK = layoutRatio(state);            // polar rings follow the layout (contract A3.1)
      const reliefK = 4.0 * sizeUiScale(state);      // slopes get flatter per pixel as the world grows: keep the shaded relief readable at 100 km
      const prevGrid = this._strokeGrid;
      const genT0 = bwNow();
      const hazCallsBefore = this._hazCallCount || 0, hazMissesBefore = this._hazMissCount || 0, hazMissMsBefore = this._hazMissMs || 0;
      this._strokeGrid = this._buildStrokeGrid(targetWidth, targetHeight, R);
      const genTStroke = bwNow();
      let genTElev = genTStroke, genTLabels = genTStroke, genTMain = genTStroke, genTGd = genTStroke, genTHazard = genTStroke;
      try {
      for (let py = 0; py < targetHeight; py++) {
        const wz = ((cy - py) / radiusPx) * R;
        for (let px = 0; px < targetWidth; px++) {
          const wx = ((px - cx) / radiusPx) * R;
          const idx = py * targetWidth + px;
          const dPx = Math.hypot(px - cx, py - cy);

          if (dPx > radiusPx) {
            elevGrid[idx] = -999;
          } else {
            elevGrid[idx] = this.sampleElevation(wx, wz, state);
            if (bcShift) bcShift[idx] = this._bcShift || 0;
          }
        }
      }
      genTElev = bwNow();

      // The labels first: where the game decides (black in biomemap.png), the biome the game itself puts there (gd marks those pixels for the hatching);
      // an Expand World Data biome with altitude rules shows them on the preview heights (approximate: the game applies them to its own height).
      const pre = new Array(targetWidth * targetHeight), gd = new Uint8Array(targetWidth * targetHeight);
      let anyGd = false;
      const ewdSync = this._ewdSync, ewdL = ewdLibrary();
      const heightRules = !!(ewdL && ewdSync && [...ewdSync.swatches.values()].some(sw => sw.ewd.data));
      for (let py = 0; py < targetHeight; py++) {
        const wz = ((cy - py) / radiusPx) * R;
        for (let px = 0; px < targetWidth; px++) {
          const idx = py * targetWidth + px;
          if (elevGrid[idx] <= -900) continue;
          const wx = ((px - cx) / radiusPx) * R;
          const d = this.displayBiome(wx, wz, bcShift ? elevGrid[idx] - bcShift[idx] : elevGrid[idx], state);
          pre[idx] = d.label;
          if (d.gameDecides) { gd[idx] = 1; anyGd = true; }
          if (heightRules && typeof d.label === 'string' && d.label.startsWith('ewd:')) {
            const sw = ewdSync.swatches.get(d.label);
            if (sw && sw.ewd.data) elevGrid[idx] = ewdL.applyHeight(elevGrid[idx], sw.ewd.data);
          }
        }
      }

      genTLabels = bwNow();
      // alt-biome patches get a darker outline so they read as "this biome, variant X" (relief and biome atlas only)
      const labels = (state.backdropMode === 'relief' || state.backdropMode === 'biomes') ? new Array(targetWidth * targetHeight) : null;
      let anyAlt = false;
      for (let py = 0; py < targetHeight; py++) {
        const wz = ((cy - py) / radiusPx) * R;
        for (let px = 0; px < targetWidth; px++) {
          const idx = py * targetWidth + px;
          const pixelOffset = idx * 4;
          const elev = elevGrid[idx];

          if (elev <= -900) {
            data[pixelOffset] = 6;
            data[pixelOffset + 1] = 10;
            data[pixelOffset + 2] = 16;
            data[pixelOffset + 3] = 255;
            continue;
          }

          const wx = ((px - cx) / radiusPx) * R;
          const biome = pre[idx];
          if (labels) { labels[idx] = biome; if (!anyAlt && this.isAltLabel(biome)) anyAlt = true; }
          // polar water tints follow the game's rings; a removed pole renders as ordinary ocean
          const tint = this.waterTintAt(wx, wz, state, polar, layoutK);      // the heat / cold maps when the project writes them, else the game's rings

          let shade = 1.0;
          if (px > 0 && px < targetWidth - 1 && py > 0 && py < targetHeight - 1 && elev > -50) {
            const dzdx = (elevGrid[idx + 1] - elevGrid[idx - 1]) / (2 * stepM);
            const dzdy = (elevGrid[idx + targetWidth] - elevGrid[idx - targetWidth]) / (2 * stepM);
            const Nx = -dzdx * reliefK;
            const Ny = -dzdy * reliefK;
            const Nz = 1.0;
            const len = Math.hypot(Nx, Ny, Nz);
            const dot = (Nx * Lx + Ny * Ly + Nz * Lz) / len;
            shade = Math.max(0.25, Math.min(1.4, dot * 0.75 + 0.65));
          }

          let r = 30, g = 50, b = 70;

          if (state.backdropMode === 'relief') {
            const isOceanBiome = (biome === 'ocean' || biome === 'deepOcean' || biome === 'oceanShallows' || biome === 'iceOcean' || biome === 'hotOcean');
            const isWater = isOceanBiome || (elev <= 0 && (!this.importedMaps || elev <= -15));

            if (isWater) {
              if (tint.ice) {
                // Deep North Polar Subzero Water & Ice Sheen (only where the Deep North exists and is not removed)
                r = 2; g = 132; b = 199;
                if ((px * 3 + py * 7) % 31 === 0) { r = 186; g = 230; b = 253; }
              } else {
                const depthRatio = Math.min(1.0, Math.abs(elev) / 80);
                r = Math.round(34 * (1 - depthRatio) + 24 * depthRatio);
                g = Math.round(180 * (1 - depthRatio) + 70 * depthRatio);
                b = Math.round(240 * (1 - depthRatio) + 210 * depthRatio);
                if (tint.ash > 0) {
                  // Ashlands Boiling Ocean: fades in over the first 300 m past the ring, like the game's GetAshlandsOceanGradient
                  r = Math.round(r * (1 - tint.ash) + 255 * tint.ash);
                  g = Math.round(g * (1 - tint.ash) + 69 * tint.ash);
                  b = Math.round(b * (1 - tint.ash));
                }
              }
            } else {
              const baseColor = this.getBiomeRGB(biome);
              r = Math.min(255, Math.round(baseColor.r * shade));
              g = Math.min(255, Math.round(baseColor.g * shade));
              b = Math.min(255, Math.round(baseColor.b * shade));

              if (elev > 220) {
                const snowT = Math.min(1.0, (elev - 220) / 120);
                r = Math.round(r * (1 - snowT) + 245 * snowT);
                g = Math.round(g * (1 - snowT) + 250 * snowT);
                b = Math.round(b * (1 - snowT) + 255 * snowT);
              }
            }
          } else if (state.backdropMode === 'biomes') {
            const isOceanBiome = (biome === 'ocean' || biome === 'deepOcean' || biome === 'oceanShallows' || biome === 'iceOcean' || biome === 'hotOcean');
            const isWater = isOceanBiome || (elev <= 0 && (!this.importedMaps || elev <= -15));

            if (isWater) {
              if (tint.ice) {
                // Polar Ice Ocean (the game's Deep North ring; not when it is removed)
                r = 2; g = 132; b = 199;
                if ((px * 5 + py * 11) % 29 === 0) { r = 186; g = 230; b = 253; }
              } else {
                if (elev > -15) { r = 56; g = 189; b = 248; }      // Coastal Shallows
                else { r = 29; g = 78; b = 216; }                  // Deep Royal Blue
                if (tint.ash > 0) {
                  // Ashlands Boiling Ocean (the game's Ashlands ring; not when it is removed)
                  r = Math.round(r * (1 - tint.ash) + 255 * tint.ash);
                  g = Math.round(g * (1 - tint.ash) + 69 * tint.ash);
                  b = Math.round(b * (1 - tint.ash));
                }
              }
            } else {
              const col = this.getBiomeRGB(biome);
              const lightMultiplier = (shade * 0.65 + 0.35);
              r = Math.min(255, Math.round(col.r * lightMultiplier));
              g = Math.min(255, Math.round(col.g * lightMultiplier));
              b = Math.min(255, Math.round(col.b * lightMultiplier));
            }
          } else if (state.backdropMode === 'topographic') {
            const interval = state.contourInterval || 25;
            const isContour = Math.abs(elev % interval) < 1.8;
            const isMajor = Math.abs(elev % (interval * 4)) < 2.2;

            if (elev <= 0) {
              r = 20; g = 60; b = 140;
            } else {
              const elevTier = Math.min(1.0, elev / 350);
              r = Math.round(45 + elevTier * 160);
              g = Math.round(140 - elevTier * 40);
              b = Math.round(70 + elevTier * 120);
            }

            if (isMajor) {
              r = 255; g = 255; b = 255;
            } else if (isContour) {
              r = Math.min(255, r + 50);
              g = Math.min(255, g + 50);
              b = Math.min(255, b + 50);
            }
          } else if (state.backdropMode === 'heightmap') {
            if (elev <= 0) {
              const norm = Math.round(30 + Math.max(0, (elev + 100) / 100) * 30);
              r = norm; g = Math.round(norm * 1.15); b = Math.round(norm * 1.4);
            } else {
              const norm = Math.min(255, Math.round(65 + (elev / 350) * 190));
              r = norm; g = norm; b = norm;
            }
          } else if (state.backdropMode === 'satellite') {
            if (elev <= 0) {
              const d = Math.abs(elev) / 80;
              r = Math.round(16 + d * 8);
              g = Math.round(110 - d * 35);
              b = Math.round(195 - d * 45);
            } else {
              if (elev > 180) {
                r = Math.round(230 * shade); g = Math.round(235 * shade); b = Math.round(245 * shade);
              } else if (elev > 90) {
                r = Math.round(130 * shade); g = Math.round(125 * shade); b = Math.round(115 * shade);
              } else if (biome === 'ashlands') {
                r = Math.round(120 * shade); g = Math.round(35 * shade); b = Math.round(25 * shade);
              } else {
                r = Math.round(65 * shade); g = Math.round(125 * shade); b = Math.round(55 * shade);
              }
            }
          }

          data[pixelOffset] = r;
          data[pixelOffset + 1] = g;
          data[pixelOffset + 2] = b;
          data[pixelOffset + 3] = 255;
        }
      }

      if (labels && anyAlt) {
        for (let py = 0; py < targetHeight; py++) {
          for (let px = 0; px < targetWidth; px++) {
            const i = py * targetWidth + px, l0 = labels[i];
            if (!l0 || !this.isAltLabel(l0)) continue;
            if ((px > 0 && labels[i - 1] !== l0) || (px < targetWidth - 1 && labels[i + 1] !== l0) || (py > 0 && labels[i - targetWidth] !== l0) || (py < targetHeight - 1 && labels[i + targetWidth] !== l0)) {
              const o = i * 4;
              data[o] = (data[o] * 0.5) | 0; data[o + 1] = (data[o + 1] * 0.5) | 0; data[o + 2] = (data[o + 2] * 0.5) | 0;
            }
          }
        }
      }

      genTMain = bwNow();
      // where the game decides: a light diagonal hatching and a dark outline, so it reads apart from painted ground (relief and biome atlas). Not on a
      // noise world (section 4I), where the game decides everywhere.
      if (labels && anyGd && !this.noiseWorld(state)) {
        for (let py = 0; py < targetHeight; py++) {
          for (let px = 0; px < targetWidth; px++) {
            const i = py * targetWidth + px;
            if (!gd[i]) continue;
            const o = i * 4;
            const edge = (px > 0 && !gd[i - 1] && elevGrid[i - 1] > -900) || (px < targetWidth - 1 && !gd[i + 1] && elevGrid[i + 1] > -900) ||
              (py > 0 && !gd[i - targetWidth] && elevGrid[i - targetWidth] > -900) || (py < targetHeight - 1 && !gd[i + targetWidth] && elevGrid[i + targetWidth] > -900);
            if (edge) { data[o] = (data[o] * 0.45) | 0; data[o + 1] = (data[o + 1] * 0.45) | 0; data[o + 2] = (data[o + 2] * 0.45) | 0; }
            else if ((px + py) % 9 === 0) { data[o] = (data[o] * 0.55 + 115) | 0; data[o + 1] = (data[o + 1] * 0.55 + 115) | 0; data[o + 2] = (data[o + 2] * 0.55 + 115) | 0; }
          }
        }
      }

      genTGd = bwNow();
      // the heat / cold / lava maps the export writes, as a translucent overlay (heat red, cold cyan, lava orange hatching); only maps the project writes
      if (state.hazardOverlay) {
        const hz = this.hazardPreview(state);
        if (hz.heat || hz.cold || hz.lava) {
          for (let py = 0; py < targetHeight; py++) {
            const wz = ((cy - py) / radiusPx) * R;
            for (let px = 0; px < targetWidth; px++) {
              const idx = py * targetWidth + px;
              if (elevGrid[idx] <= -900) continue;
              const wx = ((px - cx) / radiusPx) * R, o = idx * 4;
              const h = hz.heat ? this.hazardAt('heat', wx, wz, state) : 0, c = hz.cold ? this.hazardAt('cold', wx, wz, state) : 0, l = hz.lava ? this.hazardAt('lava', wx, wz, state) : 0;
              if (h > 0) { const a = 0.25 + 0.35 * Math.min(1, h * 2); data[o] = Math.round(data[o] * (1 - a) + 255 * a); data[o + 1] = Math.round(data[o + 1] * (1 - a) + 40 * a); data[o + 2] = Math.round(data[o + 2] * (1 - a) + 20 * a); }
              if (c > 0) { const a = 0.25 + 0.35 * Math.min(1, c * 2); data[o] = Math.round(data[o] * (1 - a) + 60 * a); data[o + 1] = Math.round(data[o + 1] * (1 - a) + 230 * a); data[o + 2] = Math.round(data[o + 2] * (1 - a) + 255 * a); }
              if (l > 0 && ((px + py) & 3) === 0) { data[o] = 255; data[o + 1] = 150; data[o + 2] = 20; }
            }
          }
        }
      }

      genTHazard = bwNow();
      // section 4H: the roughness (violet) and where the game's own terrain shows through heightmap.png's alpha (green hatching)
      if (state.bcLayerOverlay) {
        const lp = this.bcLayerPreview(state);
        if (lp.rough || lp.game) {
          for (let py = 0; py < targetHeight; py++) {
            const wz = ((cy - py) / radiusPx) * R;
            for (let px = 0; px < targetWidth; px++) {
              const idx = py * targetWidth + px;
              if (elevGrid[idx] <= -900) continue;
              const wx = ((px - cx) / radiusPx) * R, o = idx * 4;
              const rg = lp.rough ? this.bcLayerAt('rough', wx, wz, state) : 0, gm = lp.game ? this.bcLayerAt('game', wx, wz, state) : 0;
              if (rg > 0) { const a = 0.2 + 0.4 * rg; data[o] = Math.round(data[o] * (1 - a) + 170 * a); data[o + 1] = Math.round(data[o + 1] * (1 - a) + 90 * a); data[o + 2] = Math.round(data[o + 2] * (1 - a) + 255 * a); }
              if (gm > 0 && ((px - py) & 3) === 0) { const a = 0.35 + 0.6 * gm; data[o] = Math.round(data[o] * (1 - a) + 60 * a); data[o + 1] = Math.round(data[o + 1] * (1 - a) + 255 * a); data[o + 2] = Math.round(data[o + 2] * (1 - a) + 120 * a); }
            }
          }
        }
      }

      } finally {
        this._strokeGrid = prevGrid;
      }

      ctx.putImageData(imgData, 0, 0);

      if (this.cache) {
        this.cache.set(cacheKey, canvas);
      }
      this.cachedCanvas = canvas;
      this.cachedHash = hash;
      const genMs = Math.round(bwNow() - genT0);
      if (genMs > 200) {
        StudioDiag.mark('warn', 'generateBackdropCanvas.slow', {
          ms: genMs, W: targetWidth, H: targetHeight, hazardOverlay: !!state.hazardOverlay, bcLayerOverlay: !!state.bcLayerOverlay,
          strokeGridMs: Math.round(genTStroke - genT0), elevationMs: Math.round(genTElev - genTStroke), labelsMs: Math.round(genTLabels - genTElev),
          mainColorMs: Math.round(genTMain - genTLabels), gameDecidesMs: Math.round(genTGd - genTMain),
          hazardOverlayMs: Math.round(genTHazard - genTGd), bcLayerOverlayMs: Math.round(bwNow() - genTHazard),
          hazCalls: (this._hazCallCount || 0) - hazCallsBefore, hazMisses: (this._hazMissCount || 0) - hazMissesBefore,
          hazMissMs: Math.round((this._hazMissMs || 0) - hazMissMsBefore)
        });
      }
      return canvas;
    }

    /** The paint swatch of a biome label / swatch id, memoised (null: not a swatch). */
    _swatchOf(biome) {
      const m = this._swMemo || (this._swMemo = new Map());
      let sw = m.get(biome);
      if (sw === undefined) {
        const id = String(biome || '').toLowerCase();
        sw = (WorldPalette && Array.isArray(WorldPalette.paintSwatches)) ? (WorldPalette.paintSwatches.find(s => s.id && s.id.toLowerCase() === id) || null) : null;
        m.set(biome, sw);
      }
      return sw;
    }

    /** True when a label is one of the alt-biome swatches (a patch the game plants an alt biome on). */
    isAltLabel(biome) { const sw = this._swatchOf(biome); return !!(sw && sw.alt); }

    /**
     * Display colour of a biome / swatch id (studio visuals). An alt-biome swatch shows its BASE biome's colour with the alt colour blended in at 55 %
     * (WorldPalette.previewColor), so a patch reads as "this biome, variant X"; the swatch chips and the legend show the exact file colour.
     */
    getBiomeRGB(biome) {
      const memo = this._rgbMemo || (this._rgbMemo = new Map());
      const hit = memo.get(biome);
      if (hit) return hit;
      const rgb = this._biomeRGBUncached(biome);
      memo.set(biome, rgb);
      return rgb;
    }

    _biomeRGBUncached(biome) {
      if (WorldPalette && Array.isArray(WorldPalette.paintSwatches)) {
        const sw = this._swatchOf(biome);
        if (sw && sw.alt && typeof WorldPalette.previewColor === 'function') {
          const hx = String(WorldPalette.previewColor(sw)).replace('#', '');
          return { r: parseInt(hx.slice(0, 2), 16), g: parseInt(hx.slice(2, 4), 16), b: parseInt(hx.slice(4, 6), 16) };
        }
        if (sw && sw.rgb) return sw.rgb;
      }
      switch (biome) {
        case 'meadows': return { r: 74, g: 222, b: 128 };
        case 'blackForest': return { r: 21, g: 128, b: 61 };
        case 'swamp': return { r: 133, g: 77, b: 14 };
        case 'mountain': return { r: 226, g: 232, b: 240 };
        case 'plains': return { r: 250, g: 204, b: 21 };
        case 'mistlands': return { r: 168, g: 85, b: 247 };
        case 'ocean': return { r: 29, g: 78, b: 216 };
        case 'ashlands': return { r: 220, g: 38, b: 38 };
        case 'deepNorth': return { r: 224, g: 242, b: 254 };
        case 'iceOcean': return { r: 56, g: 189, b: 248 };
        case 'hotOcean': return { r: 255, g: 69, b: 0 };
        case 'riverFlow': return { r: 2, g: 132, b: 199 };
        case 'lakeBasin': return { r: 14, g: 165, b: 233 };
        default: return { r: 74, g: 222, b: 128 };
      }
    }

    /** Id of the base biome an alt-biome swatch belongs to ("darkMeadows" -> "meadows"); multi-biome swatches use their first base biome. */
    baseBiomeOfSwatch(biome) {
      const id = String(biome || '').toLowerCase();
      const sw = WorldPalette && Array.isArray(WorldPalette.paintSwatches) ? WorldPalette.paintSwatches.find(s => s.id && s.id.toLowerCase() === id) : null;
      if (!sw) return id;
      if (Array.isArray(sw.baseBiomes) && sw.baseBiomes.length) return String(sw.baseBiomes[0]).toLowerCase();
      const cat = String(sw.category || '').toLowerCase();
      if (/ alt$/.test(cat)) return cat.replace(/ alt$/, '').replace(/\s+/g, '');      // "black forest alt" -> "blackforest"
      return id;
    }

    /**
     * The colour biomemap.png gets for a biome / swatch id (the game's legend colours). Water swatches that have no legend entry collapse to ocean; lava
     * crust to Ashlands. ALT BIOMES are written, never folded (ALTBIOMES-DESIGN 2.2 (a)): a single-parent alt swatch writes its own file colour, which the
     * game reads as "base biome = its parent AND plant this alt biome". A multi-biome alt (Mushroom, Lantern, Bones, Menhir) cannot say which base biome it
     * sits on, so biomemap.png gets the colour of the base biome chosen for it and the alt itself goes to altbiomemap.png (GameExport.biomeMaps).
     * naturalBase: the base biome of the land under the stroke, used when a generic multi-biome swatch has no chosen base (ignored otherwise).
     */
    getBiomeGplRGB(biome, naturalBase) {
      const id = String(biome || '').toLowerCase();
      const sw = this._swatchOf(biome);
      if (sw && sw.gplRgb) {
        if (sw.alt && WorldPalette.getAlt) {
          const alt = WorldPalette.getAlt(sw.alt);
          if (alt && alt.multi) {
            let base = sw.base || null;
            if (!base) base = (naturalBase && alt.parents.includes(naturalBase)) ? naturalBase : alt.firstParent;
            const bs = WorldPalette.paintSwatches.find(x => x.id === base);
            return (bs && bs.gplRgb) ? bs.gplRgb : { r: 0, g: 255, b: 0 };
          }
        }
        return sw.gplRgb;
      }
      if (id === 'lavacrust') return { r: 255, g: 0, b: 0 };
      if (id === 'ocean' || id === 'deepocean' || id === 'oceanshallows' || id === 'iceocean' || id === 'hotocean' ||
          id === 'packicefloe' || id === 'riverflow' || id === 'lakebasin') return { r: 0, g: 0, b: 255 };
      return { r: 0, g: 255, b: 0 };
    }

    /**
     * The label biomemap.png gets at a point. A River Channel or Inland Lake stroke is a cut in the terrain, not a biome: the map keeps the biome of the land
     * under it (the next stroke below that is not a channel, else the unpainted land at its height before the cut), as the game's own rivers keep theirs.
     * An Ocean-biome channel would bring sea serpents and ocean weather inland.
     */
    exportLabel(wx, wz, elev, state) {
      const label = this.sampleBiome(wx, wz, elev, state, { skipAlt: true });
      const low = String(label || '').toLowerCase();
      if (low !== 'riverflow' && low !== 'lakebasin') return label;
      const proj = ProjectStore.get(), strokes = Array.isArray(proj && proj.paintStrokes) ? proj.paintStrokes : [];
      for (let i = strokes.length - 1; i >= 0; i--) {
        const s = strokes[i];
        const id = s && s.swatchId ? String(s.swatchId).toLowerCase() : '';
        if (!id || id === 'riverflow' || id === 'lakebasin' || !isPointInPaintStroke(wx, wz, s)) continue;
        if (id === 'ocean' || id === 'deepocean' || id === 'oceanshallows' || id === 'iceocean' || id === 'hotocean' || id === 'packicefloe') return 'ocean';
        return s.swatchId;
      }
      return this.sampleBiome(wx, wz, this.sampleBase(wx, wz, state), state, { skipPaint: true, skipAlt: true });
    }

    /** The multi-biome alt (a palette alt object) a label plants through altbiomemap.png, or null. */
    multiAltOf(label) {
      const sw = this._swatchOf(label);
      if (!sw || !sw.alt || !WorldPalette.getAlt) return null;
      const a = WorldPalette.getAlt(sw.alt);
      return a && a.multi ? a : null;
    }

    // --- game export grids ---------------------------------------------------------------------------------------------
    /**
     * Sample the terrain the game's heightmap should carry over the FULL square 2*(R+Edge), row 0 = north.
     * Base terrain + paint-brush elevation only (mountains / lakes / layers are applied by their own modules in game).
     * Returns { W, H, side, elev: Float32Array (studio datum), min, max }.
     */
    async exportElevationGrid(state, res, onProgress) {
      // The exported maps cover the PROJECT's world (heightmap.cfg World Size / Edge Size = world.json's radius and edge): a raster that keeps its
      // native size (Fit to Disc off) sits inside it with ocean around, exactly as the preview shows it.
      const R = state.worldSize;
      const side = 2 * (R + (state.edgeSize || 0));
      const W = res, H = res;
      const elev = new Float32Array(W * H);
      let min = Infinity, max = -Infinity;
      const prev = this._strokeGrid;
      try {
        this._strokeGrid = this._buildStrokeGrid(W, H, side / 2, true);
        for (let py = 0; py < H; py++) {
          const wz = (0.5 - py / (H - 1)) * side;
          for (let px = 0; px < W; px++) {
            const wx = (px / (W - 1) - 0.5) * side;
            const e = this.sampleExportElevation(wx, wz, state);
            elev[py * W + px] = e;
            if (e < min) min = e;
            if (e > max) max = e;
          }
          if ((py & 31) === 31) {
            if (onProgress) onProgress(py / H);
            await new Promise(r => setTimeout(r, 0));
          }
        }
      } finally {
        this._strokeGrid = prev;
      }
      return { W, H, side, R, edge: state.edgeSize || 0, elev, min, max };
    }

    /**
     * RGB (3 bytes/pixel) Better Continents biomemap over the full square; uses the final biome incl. paint strokes.
     * Also builds the alt-biome overlay (altbiomemap.png, 3 bytes/pixel, black = unplanted) when the project has anything for it: a multi-biome alt stroke,
     * or an imported altbiomemap.png (kept pixel for pixel, except where a stroke is painted over it). Returns alt = null when there is nothing to write.
     * alt = { rgb, any, planted: Set(alt ids written from strokes), strokeOverLayer }.
     */
    async exportBiomeGrid(state, res, onProgress, opts) {
      const R = state.worldSize;
      const side = 2 * (R + (state.edgeSize || 0));
      const W = res, H = res;
      const rgb = new Uint8Array(W * H * 3);
      const proj = ProjectStore.get();
      const layer = this.altLayer && this.altLayer.rgb ? this.altLayer : null;
      const strokes = (proj && Array.isArray(proj.paintStrokes)) ? proj.paintStrokes : [];
      const hasMultiStroke = strokes.some(s => s && this.multiAltOf(s.swatchId));
      const wantAlt = !!layer || hasMultiStroke;
      const ov = wantAlt ? new Uint8Array(W * H * 3) : null;
      const planted = new Set();
      let any = false;
      this.syncEwd();
      const ewdUsed = new Set();               // the Expand World Data biomes this map paints (biomemap_names.json lists them)
      const prev = this._strokeGrid;
      try {
        this._strokeGrid = this._buildStrokeGrid(W, H, side / 2, true);
        for (let py = 0; py < H; py++) {
          const wz = (0.5 - py / (H - 1)) * side;
          for (let px = 0; px < W; px++) {
            const wx = (px / (W - 1) - 0.5) * side;
            const e = this.sampleExportElevation(wx, wz, state);
            const label = this.exportLabel(wx, wz, e, state);     // the overlay is exported as it is, not through the labels
            const multi = this.multiAltOf(label);
            let natural = null;
            if (multi) {
              const nl = this.sampleBiome(wx, wz, e, state, { skipPaint: true, skipAlt: true });
              const ns = this._swatchOf(nl);
              natural = ns && ns.alt ? (ns.base || (WorldPalette.getAlt(ns.alt) || {}).firstParent) : nl;
            }
            const c = this.getBiomeGplRGB(label, natural);
            const o = (py * W + px) * 3;
            rgb[o] = c.r; rgb[o + 1] = c.g; rgb[o + 2] = c.b;
            if (typeof label === 'string' && label.startsWith('ewd:')) ewdUsed.add(label);
            if (ov) {
              const stroke = this.getActivePaintStroke(wx, wz);
              if (stroke && stroke.swatchId) {
                if (multi) { ov[o] = multi.rgb.r; ov[o + 1] = multi.rgb.g; ov[o + 2] = multi.rgb.b; planted.add(multi.id); any = true; }
              } else if (layer) {
                const q = this._altRaw(layer, wx, wz, side);
                if (q) { ov[o] = q[0]; ov[o + 1] = q[1]; ov[o + 2] = q[2]; if (q[0] > 7 || q[1] > 7 || q[2] > 7) any = true; }
              }
            }
          }
          if ((py & 31) === 31) {
            if (onProgress) onProgress(py / H);
            await new Promise(r => setTimeout(r, 0));
          }
        }
      } finally {
        this._strokeGrid = prev;
      }
      return { W, H, side, rgb, ewdUsed, alt: wantAlt && (any || layer) ? { rgb: ov, any, planted, strokeOverLayer: !!layer && strokes.length > 0 } : null };
    }
  }

  const TerrainGenerator = new WorldTerrainGenerator();


  // ---------------------------------------------------------------------------------------------------------------
  // 4D. Terrain delta layer (terrain_delta.png), the in-game terrain brush's output on worlds without a heightmap.
  //
  // FORMAT (BetterWorlds.Lands TerrainDeltaLayer): 16-bit greyscale PNG, one big-endian sample per pixel. deltaMetres = (sample - 32768) * 0.01
  // (32768 = no change, 1 cm resolution, -327.68 .. +327.67 m). Same square as heightmap.png: side = 2 * (World Size + Edge Size), centred on
  // the origin, top row = north, left column = west, pixel CENTRES on the square's edges:
  //     X = (px / (W - 1) - 0.5) * side        Z = (0.5 - py / (H - 1)) * side
  // Bilinear between pixels, zero outside the square. Any size 2..8192 per side (the game writes 4096). The game adds it to the FINAL height
  // (after Lands and Mountains, before Oceans).
  //
  // In the studio the layer is kept SEPARATE from the terrain: `TerrainGenerator.deltaLayer`. The procedural preview is not Valheim's noise, so
  // adding the delta to it would mislead; it is shown as relief / contour shading on the overview instead. When a terrain raster exists the
  // preview IS the game's terrain, so the delta is part of the preview, and "Bake" adds it into the raster (the layer then disappears).
  // The original PNG bytes are kept, so sending an untouched layer back is byte-identical.
  // ---------------------------------------------------------------------------------------------------------------
  const DELTA_ZERO = 32768, DELTA_UNIT = 0.01, DELTA_MAX_SIZE = 8192, DELTA_DEFAULT_SIZE = 4096;
  const deltaSide = (L) => 2 * (L.worldSize + L.edgeSize);

  Object.assign(WorldTerrainGenerator.prototype, {
    /** layer = { width, height, samples: Uint16Array(W*H), worldSize, edgeSize, png: Uint8Array|null (the file as received), dirty, version } */
    _newDelta(meta) {
      return {
        width: meta.width, height: meta.height, samples: meta.samples,
        worldSize: Number(meta.worldSize) > 0 ? Number(meta.worldSize) : 10000,
        edgeSize: Number.isFinite(Number(meta.edgeSize)) && Number(meta.edgeSize) >= 0 ? Number(meta.edgeSize) : 500,
        png: meta.png || null, dirty: !!meta.dirty, version: 0
      };
    },

    /** An empty (all zero) layer over the given world, for the studio's own delta brush. */
    createEmptyDelta(size, worldSize, edgeSize) {
      const W = Math.max(2, Math.min(DELTA_MAX_SIZE, size || DELTA_DEFAULT_SIZE));
      return this._newDelta({ width: W, height: W, samples: new Uint16Array(W * W).fill(DELTA_ZERO), worldSize, edgeSize, png: null, dirty: true });
    },

    /** Decode a terrain_delta.png. footprint = { worldSize, edgeSize } (from heightmap.cfg; defaults 10000 / 500). Throws an Error with a readable message. */
    async decodeDelta(bytes, footprint) {
      const u8 = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
      const png = await PngCodec.decode(u8);
      if (!png) throw new Error('terrain_delta.png is not a PNG this studio can read (it must be a non-interlaced PNG)');
      if (png.colorType !== 0 || png.bitDepth !== 16) throw new Error(`terrain_delta.png must be a 16-bit greyscale PNG (this one is colour type ${png.colorType}, ${png.bitDepth}-bit)`);
      const W = png.width, H = png.height;
      if (W < 2 || H < 2 || W > DELTA_MAX_SIZE || H > DELTA_MAX_SIZE) throw new Error(`terrain_delta.png is ${W}x${H}; the game accepts 2 to ${DELTA_MAX_SIZE} pixels per side`);
      const samples = new Uint16Array(W * H);
      const d = png.data, stride = png.stride;
      for (let y = 0; y < H; y++) {
        let o = y * stride;
        const row = y * W;
        for (let x = 0; x < W; x++, o += 2) samples[row + x] = (d[o] << 8) | d[o + 1];
      }
      const f = footprint || {};
      return this._newDelta({ width: W, height: H, samples, worldSize: f.worldSize, edgeSize: f.edgeSize, png: u8.slice(), dirty: false });
    },

    _setDelta(layer) {
      this.mapVersion = (this.mapVersion || 0) + 1;
      if (layer) layer.version = this.mapVersion;
      this.deltaLayer = layer || null;
      this.invalidateCache();
    },

    /** Replace / remove the layer. Undoable: recorded on the current undo entry. */
    setDeltaLayer(layer) {
      const old = this.deltaLayer || null;
      const entry = ProjectStore.currentUndoEntry();
      entry.deltaSet = { before: entry.deltaSet ? entry.deltaSet.before : old, after: layer || null };
      this._setDelta(layer);
      this._scheduleDeltaPersist();
      try { ProjectStore.notify(); } catch (e) { /* page not ready */ }
    },
    clearDeltaLayer() { this.setDeltaLayer(null); },

    /** Delta in metres at (wx, wz): bilinear, 0 outside the square. */
    sampleDelta(wx, wz, layer) {
      const L = layer || this.deltaLayer;
      if (!L) return 0;
      const side = deltaSide(L);
      const u = wx / side + 0.5, v = 0.5 - wz / side;
      if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) return 0;     // NaN fails every comparison
      const W = L.width, H = L.height, s = L.samples;
      const px = u * (W - 1), py = v * (H - 1);
      let x0 = Math.floor(px), y0 = Math.floor(py);
      if (x0 > W - 1) x0 = W - 1;
      if (y0 > H - 1) y0 = H - 1;
      const x1 = x0 + 1 < W ? x0 + 1 : x0, y1 = y0 + 1 < H ? y0 + 1 : y0;
      const fx = px - x0, fy = py - y0;
      const r0 = y0 * W, r1 = y1 * W;
      const top = s[r0 + x0] + (s[r0 + x1] - s[r0 + x0]) * fx;
      const bot = s[r1 + x0] + (s[r1 + x1] - s[r1 + x0]) * fx;
      return (top + (bot - top) * fy - DELTA_ZERO) * DELTA_UNIT;
    },

    /** Is the delta part of sampleElevation()? With a terrain raster yes (the preview is the game's terrain); GameExport can force it on/off while sampling. */
    _deltaActive() {
      if (!this.deltaLayer) return false;
      if (this._deltaOn !== undefined) return this._deltaOn;
      return !!(this.importedMaps && this.importedMaps.hasHeight);
    },

    deltaStats(layer) {
      const L = layer || this.deltaLayer;
      if (!L) return null;
      if (L._stats && L._stats.version === L.version && !L.dirty) return L._stats;
      let min = 65535, max = 0, nz = 0;
      const s = L.samples;
      for (let i = 0; i < s.length; i++) { const v = s[i]; if (v < min) min = v; if (v > max) max = v; if (v !== DELTA_ZERO) nz++; }
      const st = { version: L.version, minM: (min - DELTA_ZERO) * DELTA_UNIT, maxM: (max - DELTA_ZERO) * DELTA_UNIT, changedPct: 100 * nz / s.length, width: L.width, height: L.height, worldSize: L.worldSize, edgeSize: L.edgeSize };
      L._stats = st;
      return st;
    },

    /**
     * The bytes of terrain_delta.png for this layer. Unchanged since it was received => the SAME bytes (round trips are byte-identical).
     * `footprint` ({ worldSize, edgeSize }) is the World Size / Edge Size the game will read from heightmap.cfg: when it differs from the layer's
     * the layer is resampled into it (so it keeps covering the same ground) and re-encoded.
     */
    async deltaFileBytes(layer, footprint) {
      const L = layer || this.deltaLayer;
      if (!L) return null;
      const same = !footprint || (Math.round(footprint.worldSize) === Math.round(L.worldSize) && Math.round(footprint.edgeSize) === Math.round(L.edgeSize));
      if (same && L.png && !L.dirty) return { bytes: L.png, resampled: false };
      let samples = L.samples, note = null;
      if (!same) {
        const T = this._newDelta({ width: L.width, height: L.height, samples: new Uint16Array(L.width * L.height), worldSize: footprint.worldSize, edgeSize: footprint.edgeSize });
        const side = deltaSide(T), W = T.width, H = T.height;
        for (let py = 0; py < H; py++) {
          const wz = (0.5 - py / (H - 1)) * side;
          for (let px = 0; px < W; px++) {
            const wx = (px / (W - 1) - 0.5) * side;
            const m = this.sampleDelta(wx, wz, L);
            T.samples[py * W + px] = Math.max(0, Math.min(65535, Math.round(m / DELTA_UNIT) + DELTA_ZERO));
          }
          if ((py & 63) === 63) await new Promise(r => setTimeout(r, 0));
        }
        samples = T.samples;
        note = `terrain_delta.png was resampled from World Size ${Math.round(L.worldSize)} / Edge ${Math.round(L.edgeSize)} to ${Math.round(footprint.worldSize)} / ${Math.round(footprint.edgeSize)} so it keeps covering the same ground`;
      }
      return { bytes: await PngCodec.encode(L.width, L.height, samples, 'gray16'), resampled: !same, note };
    },

    /** Add the delta into the terrain raster (undoable) and remove the layer. Returns { pixels, maxAbs }. Needs a raster with heights. */
    bakeDeltaIntoRaster(state) {
      const L = this.deltaLayer, m = this.importedMaps;
      if (!L) throw new Error('there is no terrain delta layer');
      if (!m || !m.hasHeight) throw new Error('there is no terrain raster to bake it into');
      const W = m.width, H = m.height;
      const side = this._rasterSide(m, state || State.get());
      const elev = new Float32Array(m.elev);
      let pixels = 0, maxAbs = 0;
      const half = deltaSide(L) / 2;
      for (let py = 0; py < H; py++) {
        const wz = (0.5 - py / (H - 1)) * side;
        if (Math.abs(wz) > half) continue;
        const row = py * W;
        for (let px = 0; px < W; px++) {
          const wx = (px / (W - 1) - 0.5) * side;
          const d = this.sampleDelta(wx, wz, L);
          if (d !== 0) { elev[row + px] += d; pixels++; if (Math.abs(d) > maxAbs) maxAbs = Math.abs(d); }
        }
      }
      ProjectStore.snapshot();
      const nm = this._newRaster(Object.assign({}, m, { elev, biome: m.biome, tag: m.tag || 'imported' }), W, H);
      this.replaceRaster(nm);
      this.setDeltaLayer(null);
      return { pixels, maxAbs };
    },

    /**
     * Relief / contour shading of the delta for the overview: a canvas covering the layer's square (north up). Raised ground is warm, lowered
     * ground cool, strength follows the size of the change, hill-shading gives the relief and thin contour lines mark every `interval` metres.
     * Cached per layer version. Returns { canvas, side, scale, interval } or null.
     */
    renderDeltaOverlay(size, state) {
      const L = this.deltaLayer;
      if (!L || typeof document === 'undefined') return null;
      const S = Math.max(64, Math.min(2048, size || 1024));
      if (L._overlay && L._overlay.version === L.version && L._overlay.size === S && !L.dirty) return L._overlay;
      const side = deltaSide(L);
      const vals = new Float32Array(S * S);
      let maxAbs = 0;
      const abs = [];
      for (let j = 0; j < S; j++) {
        const wz = (0.5 - j / (S - 1)) * side;
        for (let i = 0; i < S; i++) {
          const d = this.sampleDelta((i / (S - 1) - 0.5) * side, wz, L);
          vals[j * S + i] = d;
          const a = Math.abs(d); if (a > maxAbs) maxAbs = a;
          if (a > 0.02 && ((i * 7 + j * 13) % 29) === 0) abs.push(a);
        }
      }
      abs.sort((a, b) => a - b);
      const scale = Math.max(3, abs.length ? abs[Math.floor(abs.length * 0.97)] : 3);
      const nice = [0.5, 1, 2, 5, 10, 20, 25, 50, 100];
      const raw = scale / 5;
      const interval = nice.find(n => n >= raw) || 100;
      const cv = document.createElement('canvas'); cv.width = cv.height = S;
      const ctx = cv.getContext('2d'); const img = ctx.createImageData(S, S); const px = img.data;
      const cell = side / (S - 1);
      const lx = -0.6, lz = 0.8;                                       // light from the north-west
      for (let j = 0; j < S; j++) {
        for (let i = 0; i < S; i++) {
          const k = j * S + i, d = vals[k];
          const a = Math.abs(d);
          if (a < 0.02) continue;
          const gx = ((i < S - 1 ? vals[k + 1] : d) - (i > 0 ? vals[k - 1] : d)) / (2 * cell);
          const gz = ((j > 0 ? vals[k - S] : d) - (j < S - 1 ? vals[k + S] : d)) / (2 * cell);      // +z = north = up the image
          const shade = Math.max(-1, Math.min(1, (gx * lx + gz * lz) * (60 / Math.max(1, scale / 30))));
          const t = Math.min(1, a / scale);
          let r, g, b;
          if (d > 0) { r = 255; g = 120; b = 40; } else { r = 50; g = 140; b = 255; }
          const light = 1 + 0.45 * shade;
          r = Math.min(255, r * light); g = Math.min(255, g * light); b = Math.min(255, b * light);
          let alpha = 0.18 + 0.62 * Math.pow(t, 0.7);
          const m = d / interval;
          if (Math.abs(m - Math.round(m)) < 0.035 * Math.max(1, scale / interval / 5)) { r *= 0.35; g *= 0.35; b *= 0.35; alpha = Math.min(0.95, alpha + 0.3); }
          const o = k * 4;
          px[o] = r; px[o + 1] = g; px[o + 2] = b; px[o + 3] = Math.round(alpha * 255);
        }
      }
      ctx.putImageData(img, 0, 0);
      L._overlay = { version: L.version, size: S, canvas: cv, side, scale, interval, maxAbs };
      return L._overlay;
    },

    // --- the studio's own delta brush (raise / lower / smooth) ---------------------------------------------------
    /** Begin a stroke. Creates an empty 4096 layer over the current world when there is none. The stroke is ONE undo step. */
    beginDeltaStroke(state) {
      ProjectStore.snapshot();           // first: creating the layer and the stroke's patches then share ONE undo step
      let L = this.deltaLayer;
      if (!L) {
        const st = state || State.get();
        L = this.createEmptyDelta(DELTA_DEFAULT_SIZE, st.worldSize, st.edgeSize != null ? st.edgeSize : 500);
        this.setDeltaLayer(L);
      }
      this._deltaStroke = { L, before: new Uint16Array(L.samples), minX: L.width, minY: L.height, maxX: -1, maxY: -1 };
      return L;
    },

    /**
     * Stamp the brush at world (wx, wz). mode 'raise' | 'lower' | 'smooth'; radius in metres; strength 0..1 (raise / lower: metres per stamp =
     * strength * 2 m at the centre, smooth: blend amount). Smooth falloff (cosine).
     */
    deltaStamp(wx, wz, radius, mode, strength) {
      const S = this._deltaStroke; if (!S) return;
      const L = S.L, W = L.width, H = L.height, side = deltaSide(L);
      const cx = (wx / side + 0.5) * (W - 1), cy = (0.5 - wz / side) * (H - 1);
      const rpx = radius / side * (W - 1);
      const x0 = Math.max(0, Math.floor(cx - rpx)), x1 = Math.min(W - 1, Math.ceil(cx + rpx));
      const y0 = Math.max(0, Math.floor(cy - rpx)), y1 = Math.min(H - 1, Math.ceil(cy + rpx));
      if (x1 < x0 || y1 < y0) return;
      const s = L.samples;
      const stepUnits = Math.max(1, Math.round(strength * 2 / DELTA_UNIT));           // units of 1 cm
      let avg = 0;
      if (mode === 'smooth') {
        let sum = 0, n = 0;
        for (let y = y0; y <= y1; y++) for (let x = x0; x <= x1; x++) { const d = Math.hypot(x - cx, y - cy); if (d <= rpx) { sum += s[y * W + x]; n++; } }
        avg = n ? sum / n : DELTA_ZERO;
      }
      for (let y = y0; y <= y1; y++) {
        for (let x = x0; x <= x1; x++) {
          const d = Math.hypot(x - cx, y - cy);
          if (d > rpx) continue;
          const f = 0.5 * (1 + Math.cos(Math.PI * d / Math.max(1e-6, rpx)));
          const i = y * W + x;
          let v = s[i];
          if (mode === 'raise') v += stepUnits * f;
          else if (mode === 'lower') v -= stepUnits * f;
          else v += (avg - v) * Math.min(1, strength * 0.6) * f;
          s[i] = Math.max(0, Math.min(65535, Math.round(v)));
        }
      }
      if (x0 < S.minX) S.minX = x0; if (y0 < S.minY) S.minY = y0; if (x1 > S.maxX) S.maxX = x1; if (y1 > S.maxY) S.maxY = y1;
      L.dirty = true; L.png = null;
      this._deltaTouched();
    },

    endDeltaStroke() {
      const S = this._deltaStroke; this._deltaStroke = null;
      if (!S || S.maxX < 0) return;
      const L = S.L, w = S.maxX - S.minX + 1, h = S.maxY - S.minY + 1;
      const before = new Uint16Array(w * h), after = new Uint16Array(w * h);
      for (let y = 0; y < h; y++) {
        const o = (S.minY + y) * L.width + S.minX;
        before.set(S.before.subarray(o, o + w), y * w);
        after.set(L.samples.subarray(o, o + w), y * w);
      }
      const entry = ProjectStore.currentUndoEntry();
      (entry.deltaPatches = entry.deltaPatches || []).push({ x0: S.minX, y0: S.minY, w, h, W: L.width, H: L.height, data: before });
      this._deltaTouched(true);
      this._scheduleDeltaPersist();
    },

    _deltaTouched(final) {
      const L = this.deltaLayer; if (!L) return;
      this.mapVersion = (this.mapVersion || 0) + 1;
      L.version = this.mapVersion; L._stats = null; L._overlay = null;
      this.invalidateCache();
      if (final) { try { ProjectStore.notify(); } catch (e) { /* page not ready */ } }
    },

    /** Write a stored delta patch into the live layer and return the patch that undoes it. */
    _swapDeltaPatch(p) {
      const L = this.deltaLayer;
      if (!L || L.width !== p.W || L.height !== p.H) return null;
      const out = { x0: p.x0, y0: p.y0, w: p.w, h: p.h, W: p.W, H: p.H, data: new Uint16Array(p.w * p.h) };
      for (let y = 0; y < p.h; y++) {
        const o = (p.y0 + y) * L.width + p.x0;
        out.data.set(L.samples.subarray(o, o + p.w), y * p.w);
        L.samples.set(p.data.subarray(y * p.w, (y + 1) * p.w), o);
      }
      L.dirty = true; L.png = null;
      return out;
    },

    // --- persistence (IndexedDB key 'delta_layer') ------------------------------------------------------------------
    _scheduleDeltaPersist() {
      clearTimeout(this._deltaTimer);
      this._deltaTimer = setTimeout(() => { this._deltaTimer = null; this.persistDelta(this.deltaLayer); }, 600);
    },

    persistDelta(layer) {
      const prev = this._persisting || Promise.resolve();
      const p = prev.catch(() => {}).then(() => this._persistDeltaNow(layer));
      this._persisting = p;
      const clear = () => { if (this._persisting === p) this._persisting = null; };
      p.then(clear, clear);
      return p;
    },

    async _persistDeltaNow(layer) {
      try {
        const db = await this.openDB();
        if (!db) return false;
        const tx = db.transaction('maps', 'readwrite');
        const store = tx.objectStore('maps');
        if (!layer) store.delete('delta_layer');
        else store.put({
          format: 1, ts: Date.now(), width: layer.width, height: layer.height, worldSize: layer.worldSize, edgeSize: layer.edgeSize, dirty: !!layer.dirty,
          samplesBuffer: layer.samples.buffer.slice(0), png: layer.png ? layer.png.buffer.slice(layer.png.byteOffset, layer.png.byteOffset + layer.png.byteLength) : null
        }, 'delta_layer');
        await new Promise((resolve, reject) => { tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('transaction aborted')); });
        if (this.syncBc) { try { this.syncBc.postMessage({ type: 'DELTA_UPDATED', tab: TAB_ID, ts: Date.now() }); } catch (e) { /* no channel */ } }
        return true;
      } catch (err) {
        console.warn('Could not persist the terrain delta layer to browser storage:', err);
        engineToast('Could not save the terrain delta layer to browser storage: ' + (err && err.message ? err.message : err), 'error');
        return false;
      }
    },

    restoreDeltaLayer() {
      const p = (async () => {
        try {
          const db = await this.openDB();
          if (!db) return;
          const res = await new Promise((resolve) => {
            const req = db.transaction('maps', 'readonly').objectStore('maps').get('delta_layer');
            req.onsuccess = () => resolve(req.result); req.onerror = () => resolve(null);
          });
          if (!res) { if (this.deltaLayer && this._restoreClearsMemory) this._setDelta(null); this._afterRasterChange(); return; }
          if (res.format !== 1 || !res.samplesBuffer) return;
          const samples = new Uint16Array(res.samplesBuffer);
          if (samples.length !== res.width * res.height) return;
          const layer = this._newDelta({ width: res.width, height: res.height, samples, worldSize: res.worldSize, edgeSize: res.edgeSize, png: res.png ? new Uint8Array(res.png) : null, dirty: !!res.dirty });
          this._setDelta(layer);
          this._afterRasterChange();
        } catch (err) { console.warn('Could not restore the terrain delta layer from browser storage:', err); }
      })();
      this.ready = Promise.all([this.ready, p]);
      return p;
    },

    // --- the alt-biome overlay (altbiomemap.png + altbiomemap.txt, as the game wrote them) -----------------------------------------------
    // The game's own two files, kept opaque: the PNG bytes and the legend text travel back out unchanged unless a stroke is painted over the map. A copy of
    // the pixels (<= 2048 px, black = unplanted, alpha < 128 = unplanted) serves the preview and the merge.
    _newAlt(o) { return Object.assign({ width: 0, height: 0, rgb: null, png: null, legend: null, version: 0 }, o); },

    /** Decode altbiomemap.png (Uint8Array) + its legend text (string | null) into a layer. Never throws; a PNG the decoder cannot read is kept opaque (rgb null). */
    async decodeAlt(pngBytes, legendText) {
      const bytes = pngBytes instanceof Uint8Array ? pngBytes : new Uint8Array(pngBytes);
      let png = null;
      try { png = await PngCodec.decode(bytes); } catch (e) { png = null; }
      if (!png) return this._newAlt({ png: bytes.slice(), legend: legendText == null ? null : String(legendText), undecoded: true });
      const MAXD = 2048, k = Math.min(1, MAXD / Math.max(png.width, png.height));
      const dw = Math.max(1, Math.round(png.width * k)), dh = Math.max(1, Math.round(png.height * k));
      const rgb = new Uint8Array(dw * dh * 3), px = [0, 0, 0];
      const hasAlpha = png.colorType === 6 || png.colorType === 4;
      for (let dy = 0; dy < dh; dy++) {
        const y = Math.min(png.height - 1, Math.floor((dy + 0.5) * png.height / dh));
        for (let dx = 0; dx < dw; dx++) {
          const x = Math.min(png.width - 1, Math.floor((dx + 0.5) * png.width / dw));
          const o = (dy * dw + dx) * 3;
          if (hasAlpha && PngCodec.sample(png, x, y, png.colorType === 6 ? 3 : 1) * 255 < 128) continue;      // transparent = unplanted (stays black)
          PngCodec.rgbAt(png, x, y, px);
          rgb[o] = px[0]; rgb[o + 1] = px[1]; rgb[o + 2] = px[2];
        }
      }
      return this._newAlt({ width: dw, height: dh, rgb, png: bytes.slice(), legend: legendText == null ? null : String(legendText) });
    },

    _setAlt(layer) {
      this.mapVersion = (this.mapVersion || 0) + 1;
      if (layer) layer.version = this.mapVersion;
      this.altLayer = layer || null;
      this.invalidateCache();
    },

    /** Replace / remove the overlay. Undoable: recorded on the current undo entry. */
    setAltLayer(layer) {
      const old = this.altLayer || null;
      const entry = ProjectStore.currentUndoEntry();
      entry.altSet = { before: entry.altSet ? entry.altSet.before : old, after: layer || null };
      this._setAlt(layer);
      this._scheduleAltPersist();
      try { ProjectStore.notify(); } catch (e) { /* page not ready */ }
    },
    clearAltLayer() { this.setAltLayer(null); },

    _scheduleAltPersist() {
      clearTimeout(this._altTimer);
      this._altTimer = setTimeout(() => { this._altTimer = null; this.persistAlt(this.altLayer); }, 600);
    },

    persistAlt(layer) {
      const prev = this._persisting || Promise.resolve();
      const p = prev.catch(() => {}).then(() => this._persistAltNow(layer));
      this._persisting = p;
      const clear = () => { if (this._persisting === p) this._persisting = null; };
      p.then(clear, clear);
      return p;
    },

    async _persistAltNow(layer) {
      try {
        const db = await this.openDB();
        if (!db) return false;
        const tx = db.transaction('maps', 'readwrite');
        const store = tx.objectStore('maps');
        if (!layer) store.delete('alt_layer');
        else store.put({ format: 1, ts: Date.now(), png: layer.png ? layer.png.buffer.slice(layer.png.byteOffset, layer.png.byteOffset + layer.png.byteLength) : null, legend: layer.legend }, 'alt_layer');
        await new Promise((resolve, reject) => { tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('transaction aborted')); });
        if (this.syncBc) { try { this.syncBc.postMessage({ type: 'ALT_UPDATED', tab: TAB_ID, ts: Date.now() }); } catch (e) { /* no channel */ } }
        return true;
      } catch (err) {
        console.warn('Could not persist the alt-biome overlay to browser storage:', err);
        engineToast('Could not save the alt-biome overlay (altbiomemap.png) to browser storage: ' + (err && err.message ? err.message : err), 'error');
        return false;
      }
    },

    restoreAltLayer() {
      const p = (async () => {
        try {
          const db = await this.openDB();
          if (!db) return;
          const res = await new Promise((resolve) => {
            const req = db.transaction('maps', 'readonly').objectStore('maps').get('alt_layer');
            req.onsuccess = () => resolve(req.result); req.onerror = () => resolve(null);
          });
          if (!res) { if (this.altLayer && this._restoreClearsMemory) this._setAlt(null); return; }
          if (res.format !== 1 || !res.png) return;
          const layer = await this.decodeAlt(new Uint8Array(res.png), res.legend);
          this._setAlt(layer);
          this._afterRasterChange();
        } catch (err) { console.warn('Could not restore the alt-biome overlay from browser storage:', err); }
      })();
      this.ready = Promise.all([this.ready, p]);
      return p;
    }
  });

  // ---------------------------------------------------------------------------------------------------------------
  // 4F. Heat, cold and lava layers: heatmap.png, coldmap.png and lavamap.png (contract 0.11.2 format 1; the game's BetterOceans reads them).
  //
  // FORMAT: one grey PNG each over the map square (side = 2 * (World Size + Edge Size), row 0 = north, pixel centres on the square's edges, as
  // heightmap.png); the Studio writes 16-bit, the game reads any PNG by its BT.709 luminance. value 0..1; heat = Heatmap Scale x value and
  // cold = Coldmap Scale x value (heightmap.cfg, 0..100, default 10). The game: IsAshlands = heat > 0 and the sea's boiling gradient = heat - 0.00001;
  // IsDeepnorth = cold > 0. A world with one of these maps takes it EVERYWHERE, in place of both the game's ring and the 0.11.2 painted-biome fallback.
  //
  // So a map the Studio writes is the union of everything that is hot (cold) in the design, never only the brush:
  //   - paint whose swatch carries the hazard (heat: Boiling Hot Ocean, Ashlands, Lava Crust; cold: Polar Ice Ocean, Pack Ice, Deep North), value 1
  //     with a feathered edge (0 at the paint's edge, 1 after HAZARD_FEATHER_M inside it); the topmost stroke at a point decides, as for the biome;
  //   - where nobody painted (the procedural land, a black "Game decides" pixel, an imported biome map's black): the game's own ring, unless the
  //     pole is removed, valued clamp01(distance past the ring / (300 m x scale)) so heat = scale x value is vanilla's own gradient for 3 km;
  //   - an imported map (Load from Game) stands in for the ring: it IS the game's answer where nothing was painted;
  //   - the heat / cold / lava brush (proj.hazards.strokes), applied last, in order: paint raises the value to the brush's strength, erase cools.
  // A project writes a map only when it has CONTENT for it (an imported map, a brush stroke, a stroke of a trigger swatch, or "derive from the biomes"
  // ticked); a project without one leaves the game's own rules (ring, or the painted-biome fallback of 0.11.2 worlds) alone.
  // lavamap.png (where the Ashlands ground is lava, white) is written from Lava Crust paint and the lava brush only; it has no ring. It is grey + alpha:
  // opaque where the design decides (Lava Crust paint, the lava brush and its eraser, an imported map's opaque pixels), transparent everywhere else,
  // where the game keeps its own lava. An imported map without alpha is opaque everywhere, as Better Continents read it.
  // ---------------------------------------------------------------------------------------------------------------
  const HAZARD_KINDS = ['heat', 'cold', 'lava'];
  const HAZARD_FILE = { heat: 'heatmap.png', cold: 'coldmap.png', lava: 'lavamap.png' };
  const HAZARD_SCALE_KEY = { heat: 'Heatmap Scale', cold: 'Coldmap Scale' };
  const HAZARD_SCALE_DEFAULT = 10, HAZARD_SCALE_MAX = 100;
  const HAZARD_FEATHER_M = 300;                    // the painted value climbs 0 -> 1 over this distance inside the paint's edge (vanilla's 300 m sea gradient)
  const HAZARD_PREVIEW_GRID = 512;                 // the preview's grid (the export computes at the export resolution)
  const HAZARD_MIN = 1 / 65535;                    // the smallest value a 16-bit map holds: "just inside"
  const HAZARD_OPINION_ALPHA = 8;                  // lavamap.png: a pixel with alpha below this keeps the game's own lava (BetterOceans' LavaMapData.OpinionAlpha)
  // swatches whose paint carries the hazard under it, and the ones whose paint alone makes the project write the map
  const HAZARD_PAINT = { heat: new Set(['hotocean', 'ashlands', 'lavacrust']), cold: new Set(['iceocean', 'packicefloe', 'deepnorth']), lava: new Set(['lavacrust']) };
  const HAZARD_TRIGGERS = { heat: new Set(['hotocean', 'lavacrust']), cold: new Set(['iceocean', 'packicefloe']), lava: new Set(['lavacrust']) };
  const HAZARD_BASE = { heat: 'ashlands', cold: 'deepNorth' };     // the base biome of an imported biome map that carries the hazard

  /** proj.hazards, complete and clamped: { heatScale, coldScale, deriveHeat, deriveCold, strokes: [{ id, layer, mode, strength, radius, points }] }. */
  function hazardOptions(proj) {
    const h = (proj && proj.hazards && typeof proj.hazards === 'object') ? proj.hazards : {};
    const sc = (v) => clampTo(v, 0, HAZARD_SCALE_MAX, HAZARD_SCALE_DEFAULT);
    const strokes = Array.isArray(h.strokes) ? h.strokes.filter(s => s && HAZARD_KINDS.includes(s.layer) && Array.isArray(s.points) && s.points.length) : [];
    return { heatScale: sc(h.heatScale), coldScale: sc(h.coldScale), deriveHeat: h.deriveHeat === true, deriveCold: h.deriveCold === true, strokes };
  }

  /** The scale the game multiplies a value by (lava has none: 1). */
  function hazardScale(kind, proj) {
    const o = hazardOptions(proj);
    return kind === 'heat' ? o.heatScale : (kind === 'cold' ? o.coldScale : 1);
  }

  /** 0..1 weight of a soft brush stamp (full inside 65 % of the radius, smooth to 0 at the rim). */
  function brushWeight(dist, radius) {
    if (dist >= radius) return 0;
    const t = (radius - dist) / Math.max(1e-6, radius * 0.35);
    if (t >= 1) return 1;
    return t * t * (3 - 2 * t);
  }

  Object.assign(WorldTerrainGenerator.prototype, {
    /** layer = { kind, width, height, values: Float32Array (0..1, <= 2048 px), worldSize, edgeSize, png: Uint8Array (the file as received), version } */
    async decodeHazard(kind, pngBytes, footprint) {
      const bytes = pngBytes instanceof Uint8Array ? pngBytes : new Uint8Array(pngBytes);
      const png = await PngCodec.decode(bytes);
      if (!png) throw new Error(HAZARD_FILE[kind] + ' is not a PNG this studio can read (it must be a non-interlaced PNG)');
      const MAXD = 2048, k = Math.min(1, MAXD / Math.max(png.width, png.height));
      const dw = Math.max(1, Math.round(png.width * k)), dh = Math.max(1, Math.round(png.height * k));
      const values = new Float32Array(dw * dh), px = [0, 0, 0];
      const grey = png.colorType === 0 || png.colorType === 4;
      // the lava map's alpha: below HAZARD_OPINION_ALPHA the game keeps its own lava (grey + alpha or RGBA; heat and cold ignore alpha)
      const aCh = kind !== 'lava' ? -1 : (png.colorType === 4 ? 1 : (png.colorType === 6 ? 3 : -1));
      const alpha = aCh >= 0 ? new Uint8Array(dw * dh) : null;
      for (let dy = 0; dy < dh; dy++) {
        const y = Math.min(png.height - 1, Math.floor((dy + 0.5) * png.height / dh));
        for (let dx = 0; dx < dw; dx++) {
          const x = Math.min(png.width - 1, Math.floor((dx + 0.5) * png.width / dw));
          let v;
          if (grey) v = PngCodec.sample(png, x, y, 0);
          else { PngCodec.rgbAt(png, x, y, px); v = (px[0] * 0.2126 + px[1] * 0.7152 + px[2] * 0.0722) / 255; }      // BT.709 (as the game)
          values[dy * dw + dx] = v;
          if (alpha) alpha[dy * dw + dx] = Math.round(PngCodec.sample(png, x, y, aCh) * 255);
        }
      }
      const f = footprint || {};
      return { kind, width: dw, height: dh, values, worldSize: Number(f.worldSize) > 0 ? Number(f.worldSize) : 10000,
        edgeSize: Number.isFinite(Number(f.edgeSize)) && Number(f.edgeSize) >= 0 ? Number(f.edgeSize) : 500,
        png: bytes.slice(), srcWidth: png.width, srcHeight: png.height, version: 0, alpha: alpha && alpha.some(a => a < 255) ? alpha : null };
    },

    /** The imported layers { heat, cold, lava } (each null when absent). */
    hazardLayers() { return this._hazLayers || (this._hazLayers = { heat: null, cold: null, lava: null }); },

    _setHazardLayers(layers) {
      this.mapVersion = (this.mapVersion || 0) + 1;
      const out = { heat: null, cold: null, lava: null };
      HAZARD_KINDS.forEach(k => { if (layers && layers[k]) { out[k] = layers[k]; out[k].version = this.mapVersion; } });
      this._hazLayers = out;
      this._hazCache = null;
      this.invalidateCache();
    },

    /** Replace the imported layers (Load from Game; undoable, saved in browser storage like the alt-biome overlay). */
    setHazardLayers(layers) {
      const old = this.hazardLayers();
      const entry = ProjectStore.currentUndoEntry();
      entry.hazSet = { before: entry.hazSet ? entry.hazSet.before : old, after: layers || null };
      this._setHazardLayers(layers);
      clearTimeout(this._hazTimer);
      this._hazTimer = setTimeout(() => { this._hazTimer = null; this.persistHazards(this.hazardLayers()); }, 600);
      try { ProjectStore.notify(); } catch (e) { /* page not ready */ }
    },

    persistHazards(layers) {
      const prev = this._persisting || Promise.resolve();
      const p = prev.catch(() => {}).then(async () => {
        try {
          const db = await this.openDB();
          if (!db) return false;
          const tx = db.transaction('maps', 'readwrite');
          const store = tx.objectStore('maps');
          const rec = { format: 1, ts: Date.now() };
          let any = false;
          HAZARD_KINDS.forEach(k => {
            const L = layers && layers[k];
            if (!L) return;
            any = true;
            rec[k] = { png: L.png.buffer.slice(L.png.byteOffset, L.png.byteOffset + L.png.byteLength), worldSize: L.worldSize, edgeSize: L.edgeSize };
          });
          if (any) store.put(rec, 'hazard_layers'); else store.delete('hazard_layers');
          await new Promise((resolve, reject) => { tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('transaction aborted')); });
          if (this.syncBc) { try { this.syncBc.postMessage({ type: 'HAZ_UPDATED', tab: TAB_ID, ts: Date.now() }); } catch (e) { /* no channel */ } }
          return true;
        } catch (err) {
          console.warn('Could not persist the heat / cold / lava maps to browser storage:', err);
          engineToast('Could not save the heat / cold / lava maps to browser storage: ' + (err && err.message ? err.message : err), 'error');
          return false;
        }
      });
      this._persisting = p;
      const clear = () => { if (this._persisting === p) this._persisting = null; };
      p.then(clear, clear);
      return p;
    },

    restoreHazardLayers() {
      const p = (async () => {
        try {
          const db = await this.openDB();
          if (!db) return;
          const res = await new Promise((resolve) => {
            const req = db.transaction('maps', 'readonly').objectStore('maps').get('hazard_layers');
            req.onsuccess = () => resolve(req.result); req.onerror = () => resolve(null);
          });
          if (!res || res.format !== 1) { if (this._restoreClearsMemory) this._setHazardLayers(null); return; }
          const out = {};
          for (const k of HAZARD_KINDS) if (res[k] && res[k].png) out[k] = await this.decodeHazard(k, new Uint8Array(res[k].png), res[k]);
          this._setHazardLayers(out);
          this._afterRasterChange();
        } catch (err) { console.warn('Could not restore the heat / cold / lava maps from browser storage:', err); }
      })();
      this.ready = Promise.all([this.ready, p]);
      return p;
    },

    /** True when the project writes this map: an imported one, a brush stroke, a stroke of a trigger swatch, or "derive from the biomes" ticked. */
    hazardContent(kind, proj) {
      proj = proj || ProjectStore.get();
      if (this.hazardLayers()[kind]) return true;
      const o = hazardOptions(proj);
      if (o.strokes.some(s => s.layer === kind)) return true;
      if ((kind === 'heat' && o.deriveHeat) || (kind === 'cold' && o.deriveCold)) return true;
      const strokes = Array.isArray(proj && proj.paintStrokes) ? proj.paintStrokes : [];
      const trig = HAZARD_TRIGGERS[kind];
      return strokes.some(s => s && trig.has(String(s.swatchId || '').toLowerCase()));
    },

    /** True when something here changes an imported map: paint that carries this hazard (or a "Game decides" stroke), or a brush stroke. */
    hazardTouched(kind, proj) {
      proj = proj || ProjectStore.get();
      if (hazardOptions(proj).strokes.some(s => s.layer === kind)) return true;
      const strokes = Array.isArray(proj && proj.paintStrokes) ? proj.paintStrokes : [];
      return strokes.some(s => s && s.swatchId && (this._hazardPaints(kind, s.swatchId) || String(s.swatchId).toLowerCase() === 'gamedecides'));
    },

    /** Does the topmost label of a stroke carry this hazard? (EWD lava biomes are hot: hazardHotLabel hook) */
    _hazardPaints(kind, swatchId) {
      const id = String(swatchId || '').toLowerCase();
      if (HAZARD_PAINT[kind].has(id)) return true;
      return kind === 'heat' && typeof this.hazardHotLabel === 'function' && this.hazardHotLabel(id);
    },

    /**
     * The value grid of one map over the map square (corner convention, row 0 = north): Float32Array(G * G) of 0..1. See the section comment for the
     * union. state: the world (R, edge, layout, polar removal); G: pixels a side.
     */
    hazardGrid(kind, state, G) {
      this.syncEwd();                     // an imported map's Expand World Data colours (biomemap_names.json) must read as EWD biomes here
      const proj = ProjectStore.get();
      const R = Number(state.worldSize) || WORLD_RADIUS_VANILLA, E = Number(state.edgeSize) || 0, side = 2 * (R + E), ext = side / 2;
      const out = new Float32Array(G * G);
      const pf = polarFlags(proj, state), k = layoutRatio(state), scale = hazardScale(kind, proj);
      const imported = this.hazardLayers()[kind];
      const sg = this._buildStrokeGrid(G, G, ext, true);
      const m = (this.importedMaps && this.importedMaps.hasBiome) ? this.importedMaps : null;
      const mSide = m ? this._rasterSide(m, state) : 0;
      const painted = new Uint8Array(G * G);
      const opinion = kind === 'lava' ? new Uint8Array(G * G) : null;     // the lava map's opaque pixels (see the section comment)
      let anyPaint = false;
      const ewdBoil = kind === 'heat' && this.ewdBoilAt(0, 0, state) !== null;           // with Expand World Data its GetBoiling is the game's answer, not the ring
      const ringValue = (wx, wz) => {
        if (kind === 'heat' && ewdBoil) {
          if (pf.ash) return 0;
          const b = this.ewdBoilAt(wx, wz, state);
          return b > 0 ? Math.max(HAZARD_MIN, scale > 0 ? Math.min(1, b / scale) : 1) : 0;
        }
        if (kind === 'heat') {
          if (pf.ash || !(Polar.ashlandsRing(wx, wz, k) > 0)) return 0;
          const g = Polar.ashlandsGradient(wx, wz, k);
          return Math.max(HAZARD_MIN, scale > 0 ? Math.min(1, g / scale) : 1);
        }
        if (kind === 'cold') {
          if (pf.north || !(Polar.deepNorthRing(wx, wz, k) > 0)) return 0;
          const d = Polar.deepNorthRing(wx, wz, k) / 300;
          return Math.max(HAZARD_MIN, scale > 0 ? Math.min(1, d / scale) : 1);
        }
        return 0;
      };
      const importedIndex = (wx, wz) => {
        const L = imported, s = 2 * (L.worldSize + L.edgeSize);
        const u = wx / s + 0.5, v = 0.5 - wz / s;
        if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) return -1;
        return Math.min(L.height - 1, Math.round(v * (L.height - 1))) * L.width + Math.min(L.width - 1, Math.round(u * (L.width - 1)));
      };
      const importedValue = (wx, wz) => { const j = importedIndex(wx, wz); return j < 0 ? 0 : imported.values[j]; };
      const importedOpinion = (wx, wz) => { const j = importedIndex(wx, wz); return j >= 0 && !(imported.alpha && imported.alpha[j] < HAZARD_OPINION_ALPHA) ? 1 : 0; };
      // the game's answer where nobody painted: the imported map, else the ring (an imported biome map's own Ashlands / Deep North count as painted)
      const unpainted = (wx, wz, i) => {
        if (imported) return importedValue(wx, wz);
        if (m) {
          const u = wx / mSide + 0.5, v = 0.5 - wz / mSide;
          if (u >= 0 && u <= 1 && v >= 0 && v <= 1) {
            const idx = (Math.min(m.height - 1, Math.max(0, Math.round(v * (m.height - 1)))) * m.width + Math.min(m.width - 1, Math.max(0, Math.round(u * (m.width - 1))))) * 4;
            const r = m.biome[idx], g = m.biome[idx + 1], b = m.biome[idx + 2];
            if (!(r < 8 && g < 8 && b < 8)) {
              const lbl = this.rasterLabel ? this.rasterLabel(r, g, b) : null;
              const base = lbl && lbl.ewd ? null : (lbl ? lbl.base : WorldPalette.classifyPixel(r, g, b).base);
              if ((HAZARD_BASE[kind] && base === HAZARD_BASE[kind]) || (lbl && lbl.ewd && this._hazardPaints(kind, lbl.id))) { painted[i] = 1; anyPaint = true; return 0; }
              return 0;
            }
          }
        }
        return ringValue(wx, wz);
      };
      for (let py = 0; py < G; py++) {
        const wz = (0.5 - py / (G - 1)) * side;
        for (let px = 0; px < G; px++) {
          const wx = (px / (G - 1) - 0.5) * side, i = py * G + px;
          const si = sg ? sg.data[i] : -1;
          const s = si >= 0 ? sg.strokes[si] : null;
          if (s && s.swatchId) {
            const id = String(s.swatchId).toLowerCase();
            if (this._hazardPaints(kind, id)) { painted[i] = 1; anyPaint = true; if (opinion) opinion[i] = 1; }
            else if (id === 'gamedecides') {      // black paint over anything: the game's own answer
              out[i] = imported ? importedValue(wx, wz) : ringValue(wx, wz);
              if (opinion && imported) opinion[i] = importedOpinion(wx, wz);
            }
          } else {
            out[i] = unpainted(wx, wz, i);
            if (opinion && imported) opinion[i] = importedOpinion(wx, wz);
          }
        }
      }
      if (anyPaint) {
        // distance (m) from each painted pixel to the nearest pixel that is neither painted nor hot: a chamfer transform (1, sqrt 2)
        const INF = 1e9, d = new Float32Array(G * G), px = side / (G - 1), D2 = Math.SQRT2;
        for (let i = 0; i < G * G; i++) d[i] = (painted[i] || out[i] > 0) ? INF : 0;
        for (let y = 0; y < G; y++) for (let x = 0; x < G; x++) {
          const i = y * G + x; let v = d[i]; if (v === 0) continue;
          if (x > 0) v = Math.min(v, d[i - 1] + 1);
          if (y > 0) { v = Math.min(v, d[i - G] + 1); if (x > 0) v = Math.min(v, d[i - G - 1] + D2); if (x < G - 1) v = Math.min(v, d[i - G + 1] + D2); }
          d[i] = v;
        }
        for (let y = G - 1; y >= 0; y--) for (let x = G - 1; x >= 0; x--) {
          const i = y * G + x; let v = d[i]; if (v === 0) continue;
          if (x < G - 1) v = Math.min(v, d[i + 1] + 1);
          if (y < G - 1) { v = Math.min(v, d[i + G] + 1); if (x < G - 1) v = Math.min(v, d[i + G + 1] + D2); if (x > 0) v = Math.min(v, d[i + G - 1] + D2); }
          d[i] = v;
        }
        const F = Math.max(HAZARD_FEATHER_M, 2 * px);
        for (let i = 0; i < G * G; i++) {
          if (!painted[i]) continue;
          const dm = d[i] >= INF ? F : d[i] * px;
          const t = Math.min(1, dm / F), w = t * t * (3 - 2 * t);
          out[i] = Math.max(out[i], Math.max(HAZARD_MIN, w));
        }
      }
      // the brush, in order
      const strokes = hazardOptions(proj).strokes.filter(s => s.layer === kind);
      const toPx = (wx) => (wx / side + 0.5) * (G - 1), toPy = (wz) => (0.5 - wz / side) * (G - 1);
      for (const s of strokes) {
        const r = Math.max(1, Number(s.radius) || 450), str = Math.min(1, Math.max(0, Number(s.strength) || 0)), erase = s.mode === 'erase';
        const pts = s.points.map(xzOf);
        const segs = pts.length === 1 ? [[pts[0], pts[0]]] : pts.slice(1).map((p, j) => [pts[j], p]);
        const touched = new Map();
        for (const [a, b] of segs) {
          const x0 = Math.max(0, Math.floor(toPx(Math.min(a[0], b[0]) - r))), x1 = Math.min(G - 1, Math.ceil(toPx(Math.max(a[0], b[0]) + r)));
          const y0 = Math.max(0, Math.floor(toPy(Math.max(a[1], b[1]) + r))), y1 = Math.min(G - 1, Math.ceil(toPy(Math.min(a[1], b[1]) - r)));
          for (let py = y0; py <= y1; py++) {
            const wz = (0.5 - py / (G - 1)) * side;
            for (let px = x0; px <= x1; px++) {
              const wx = (px / (G - 1) - 0.5) * side, w = brushWeight(distToSegment2D(wx, wz, a[0], a[1], b[0], b[1]), r);
              if (w <= 0) continue;
              const i = py * G + px, prev = touched.get(i);
              if (prev === undefined || w > prev) touched.set(i, w);
            }
          }
        }
        touched.forEach((w, i) => {
          if (erase) { out[i] = out[i] * (1 - w * (str || 1)); if (opinion) opinion[i] = 1; }
          else if (str > 0) { out[i] = Math.max(out[i], Math.max(HAZARD_MIN, str * w)); if (opinion) opinion[i] = 1; }
        });
      }
      if (opinion) out.opinion = opinion;
      return out;
    },

    /** The preview's grids { heat, cold, lava } (null for a map the project does not write), cached on what they depend on. */
    hazardPreview(state) {
      this._hazCallCount = (this._hazCallCount || 0) + 1;
      // asked up to 3x PER PIXEL by the preview (waterTintAt + the overlay pass): millions of calls per redraw, almost all cache hits, so the
      // hit path must do no allocation at all. A string key built by concatenation is itself an allocation on every call, cache hit or not -
      // that cost alone (not hazardOptions()/polarFlags(), fixed separately) was the rest of this function's per-redraw time. Compared as plain
      // primitives instead: nothing is computed or allocated unless something actually changed.
      const proj = ProjectStore.get();
      const pv = ProjectStore.version, sv = ProjectStore.saveVersion || 0, mv = this.mapVersion || 0;
      const ws = state.worldSize, es = state.edgeSize, wl = state.worldLayout, ra = state.removeAshlands, rn = state.removeDeepNorth;
      const psLen = proj.paintStrokes ? proj.paintStrokes.length : 0, ewdRev = proj.ewd ? proj.ewd.rev : null;
      const c0 = this._hazCache;
      if (c0 && c0.pv === pv && c0.sv === sv && c0.mv === mv && c0.ws === ws && c0.es === es && c0.wl === wl &&
          c0.ra === ra && c0.rn === rn && c0.psLen === psLen && c0.ewdRev === ewdRev) return c0;
      this._hazMissCount = (this._hazMissCount || 0) + 1;
      const missT0 = bwNow();
      const o = hazardOptions(proj), pf = polarFlags(proj, state);
      const G = HAZARD_PREVIEW_GRID, R = Number(ws) || WORLD_RADIUS_VANILLA, side = 2 * (R + (Number(es) || 0));
      const c = { pv, sv, mv, ws, es, wl, ra, rn, psLen, ewdRev, G, side, scale: { heat: o.heatScale, cold: o.coldScale, lava: 1 } };
      HAZARD_KINDS.forEach(k => { c[k] = this.hazardContent(k, proj) ? this.hazardGrid(k, state, G) : null; });
      this._hazCache = c;
      this._hazMissMs = (this._hazMissMs || 0) + (bwNow() - missT0);
      return c;
    },

    /** One map's value at a world point from the preview grids (nearest pixel); null when the project does not write that map. */
    hazardAt(kind, wx, wz, state) {
      const c = this.hazardPreview(state || State.get());
      const g = c[kind];
      if (!g) return null;
      const u = wx / c.side + 0.5, v = 0.5 - wz / c.side;
      if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) return 0;
      return g[Math.round(v * (c.G - 1)) * c.G + Math.round(u * (c.G - 1))];
    },

    /**
     * The water tint the game shows at a point: { ash: boiling share 0..1, ice: polar water }. A project with a heat (cold) map: the map's gradient
     * (heat - 0.00001) and cold > 0, as the game reads them; without one: the game's rings. Removed poles never tint (the polar removal wins in game).
     */
    waterTintAt(wx, wz, state, polar, k) {
      const t = Polar.waterTint(wx, wz, polar.ash, polar.north, polar.ashTint, k);
      const heat = this.hazardAt('heat', wx, wz, state);
      if (heat !== null) t.ash = (polar.ash || polar.ashTint === false) ? 0 : Math.max(0, Math.min(1, this._hazCache.scale.heat * heat - 0.00001));
      else {
        const boil = this.ewdBoilAt(wx, wz, state);                  // Expand World Data answers the sea's gradient from its world yaml (GetBoiling)
        if (boil !== null) t.ash = (polar.ash || polar.ashTint === false) ? 0 : Math.max(0, Math.min(1, boil));
      }
      const cold = this.hazardAt('cold', wx, wz, state);
      if (cold !== null) t.ice = !polar.north && cold > 0;
      return t;
    }
  });

  // ---------------------------------------------------------------------------------------------------------------
  // 4H. Better Continents 10's terrain keys in the Studio (contract 0.11.2-BC formats 5-7): the keys (state.bcKeys, see BC_KEYS), the roughness layer
  //     (roughmap.png), the game-terrain layer (heightmap.png's alpha with Heightmap Alpha) and the preview of what the game makes of them.
  //
  // THE PREVIEW (bcGameElevation, called by sampleElevation on the heightmap's height before mountains, the delta, rivers and lakes). The design's height e
  // (studio datum) is what heightmap.png encodes: h = (e - lo) / span with the export's own range (GameExport.heightmap: Heightmap Amount = span / 200,
  // Sea Level Adjustment from lo). From h the game builds BC10's GetBaseHeightV3: ApplyHeightmap (Blend / Add / Mask), - 0.15 + sea level, the edge drop-off
  // (only with Override All off: with it on, BetterWorlds keeps its own edge, format 6), the centre clamp (Mountains Allowed At Center off), then the alpha
  // blend with the game's own base height (Heightmap Alpha, where the game-terrain layer is painted). Override All on: height = base x 200 + the Mountain /
  // Mistlands noise. Override All off: the game's own biome height over that base (approximate: the game's rivers and the Ashlands' lava terraces are not
  // ported), the Ashlands / Deep North gaps when they are on, and with a roughmap BC10's lerp from the smooth base to it. The labels stay the design's: the
  // biome map the export writes does not change with the keys.
  // The game applies the keys only to worlds created by BetterWorlds 0.11.2 or later (maps_worldgen.json BcTerrainKeys); the preview shows that world.
  //
  // THE LAYERS: value 0..1 over the map square (as the heat map). rough: white = the biome's own rough ground (BC10 Roughmap File); game: 1 = the game's
  // own terrain shows (alpha 0 in heightmap.png), 0 = the heightmap's (alpha 1). Each is an imported layer (Load from Game: roughmap.png, heightmap.png's
  // alpha) plus brush strokes in proj.bcLayers (paint raises to the brush strength, erase lowers), applied in order.
  // ---------------------------------------------------------------------------------------------------------------
  const BC_LAYER_KINDS = ['rough', 'game'];
  const BC_LAYER_PREVIEW_GRID = 512;
  const ROUGHMAP_FILE = 'roughmap.png';
  // The heightmap.cfg keys the Studio has a control for (everything else of a loaded cfg is kept as it was: state.cfgPassthrough)
  const CFG_MODELED_KEYS = new Set(['world size', 'edge size', 'heightmap amount', 'default heightmap amount', 'sea level adjustment', 'heatmap scale', 'coldmap scale',
    'override start position', 'start position x', 'start position y'].concat(BC_KEYS.map(k => k.key.toLowerCase())));

  /** proj.bcLayers, complete: { strokes: [{ id, layer: 'rough' | 'game', mode: 'paint' | 'erase', strength 0..1, radius m, points: [{ x, z }] }] }. */
  function bcLayerOptions(proj) {
    const o = (proj && proj.bcLayers && typeof proj.bcLayers === 'object') ? proj.bcLayers : {};
    const strokes = Array.isArray(o.strokes) ? o.strokes.filter(s => s && BC_LAYER_KINDS.includes(s.layer) && Array.isArray(s.points) && s.points.length) : [];
    return { strokes };
  }

  /**
   * proj.startPosition, complete: { override, x, z } (heightmap.cfg Override Start Position, Start Position X, Start Position Y; BC10's "Y" is the
   * world's z). The game places the StartTemple there on a new world (Loc/LocationMapPass.cs), refused outside World Size + Edge Size.
   */
  function startPositionOf(proj) {
    const s = (proj && proj.startPosition && typeof proj.startPosition === 'object') ? proj.startPosition : {};
    const n = (v) => { const x = Number(v); return Number.isFinite(x) ? Math.max(-1000000, Math.min(1000000, Math.round(x * 100) / 100)) : 0; };
    return { override: s.override === true, x: n(s.x), z: n(s.z) };
  }
  /** The start position's heightmap.cfg lines (none unless the override is on). */
  function startPositionCfgLines(proj) {
    const s = startPositionOf(proj);
    return s.override ? ['Override Start Position = true', 'Start Position X = ' + String(s.x), 'Start Position Y = ' + String(s.z)] : [];
  }

  // What the game does with each heightmap.cfg key: [reads, why]. The keys of BC_KEYS take theirs from their gate (cfgKeyInfo). Keep this table current when
  // the game starts reading a key (Biome precision, ...).
  const CFG_KEY_INFO = {
    'world size': [true, 'places the maps on the world (world.json sets the world\'s own size)'],
    'edge size': [true, 'places the maps on the world'],
    'heightmap amount': [true, 'heightmap.png\'s height range'],
    'default heightmap amount': [true, 'stands in for a missing Heightmap Amount'],
    'sea level adjustment': [true, 'heightmap.png\'s sea level'],
    'heatmap scale': [true, 'heat = scale x heatmap.png'],
    'coldmap scale': [true, 'cold = scale x coldmap.png'],
    'override start position': [true, 'new worlds: the StartTemple goes to Start Position X / Y'],
    'start position x': [true, 'with Override Start Position'],
    'start position y': [true, 'with Override Start Position (the world\'s z)'],
    'skip default locations': [true, 'BetterLocations skips the game\'s own locations'],
    'high terrain': [true, 'the game\'s height rules for high ground (Auto / On / Off)'],
    'location pin grid': [true, 'where locationmap.png pins land (Exact / Corner)'],
    'biome precision': [true, 'new worlds only (0.11.2+): the ground follows the biome map on N + 1 cells per 64 m zone'],
    'continent size': [false, 'no effect in Better Continents 10 either: worlds made since its settings v7 use GetBaseHeightV3, which has no Continent Size'],
    'seed': [false, 'the world\'s seed is chosen when the world is created'],
    'mountains amount': [false, 'Better Continents 0.x only (settings v1-6)'],
    'ridge scale': [false, 'Better Continents 0.x only (settings v1-6)'],
    'ocean channels': [false, 'Better Continents 0.x only (settings v1-6)'],
    'sea level': [false, 'not a key the game reads (Sea Level Adjustment is)'],
    'ashlands water': [false, 'BetterOceans has its own Ashlands water setting'],
    'deep north water': [false, 'BetterOceans keeps the calm Deep North sea on the game\'s ring'],
    'directory': [false, 'BetterWorlds reads the maps from the world\'s own folder'],
    'enabled': [false, 'a Better Continents mod setting'],
    'debug mode': [false, 'a Better Continents mod setting'],
    'override version': [false, 'a Better Continents mod setting']
  };
  /** { reads, why } for one heightmap.cfg key (any case). */
  function cfgKeyInfo(key) {
    const low = String(key || '').trim().toLowerCase().replace(/\s+/g, ' ');
    const k = BC_KEY_BY_NAME.get(low);
    if (k) {
      if (k.gate === 'terrain') return { reads: true, why: 'new worlds only (created by BetterWorlds 0.11.2 or later)' };
      if (k.gate === 'off') return { reads: true, why: 'new worlds only (0.11.2+), and only with Heightmap Override All off' };
      if (k.gate === 'rough') return { reads: true, why: 'new worlds only (0.11.2+), only with Heightmap Override All off and a roughmap.png' };
      if (k.gate === 'precision') return { reads: true, why: 'new worlds only (created by BetterWorlds 0.11.2 or later): the ground follows the biome map on N + 1 cells per 64 m zone (0 = off, at most 31)' };
      return { reads: true, why: 'every world (BetterWorlds\' forest)' };
    }
    const i = CFG_KEY_INFO[low];
    if (i) return { reads: i[0], why: i[1] };
    if (/ file$/.test(low)) return { reads: false, why: 'BetterWorlds reads the maps from the world\'s own folder, by their standard names' };
    return { reads: false, why: 'not a key BetterWorlds knows' };
  }
  /**
   * Every heightmap.cfg line the project holds, as the export writes it: [{ key, value, reads, why, source: 'studio' | 'kept' }]. Heightmap Amount and
   * Sea Level Adjustment are the project's; the export may widen them to fit the terrain.
   */
  function cfgKeysReport(state, proj) {
    const st = state || State.get(), p = proj || ProjectStore.get(), out = [];
    const add = (line, source) => { const eq = line.indexOf('='); const key = line.slice(0, eq).trim(); out.push(Object.assign({ key, value: line.slice(eq + 1).trim(), source }, cfgKeyInfo(key))); };
    add('World Size = ' + Math.round(clampWorldRadius(st.worldSize)), 'studio');
    add('Edge Size = ' + Math.round(clampEdgeSize(st.edgeSize)), 'studio');
    add('Heightmap Amount = ' + String(+Number(st.heightmapAmount || 1).toPrecision(6)), 'studio');
    add('Sea Level Adjustment = ' + String(+(0.5 + (Number(st.seaLevel) || 0) / 400).toPrecision(6)), 'studio');
    const o = hazardOptions(p);
    if (TerrainGenerator.hazardContent('heat', p)) add('Heatmap Scale = ' + o.heatScale, 'studio');
    if (TerrainGenerator.hazardContent('cold', p)) add('Coldmap Scale = ' + o.coldScale, 'studio');
    bcKeysCfgLines(st.bcKeys).forEach(l => add(l, 'studio'));
    startPositionCfgLines(p).forEach(l => add(l, 'studio'));
    (st.cfgPassthrough || []).filter(q => !CFG_MODELED_KEYS.has(q.key.toLowerCase().replace(/\s+/g, ' '))).forEach(q => add(q.key + ' = ' + q.value, 'kept'));
    return out;
  }

  /** The start position marker (a gold star with a dark rim and "Start"), r = its radius in canvas units. Shared by the hub and the Locations studio. */
  function drawStartMarker(ctx, x, y, r) {
    ctx.save();
    ctx.setLineDash([]);
    ctx.beginPath();
    for (let i = 0; i < 10; i++) {
      const a = -Math.PI / 2 + i * Math.PI / 5, rr = (i % 2 === 0) ? r : r * 0.45;
      if (i === 0) ctx.moveTo(x + rr * Math.cos(a), y + rr * Math.sin(a)); else ctx.lineTo(x + rr * Math.cos(a), y + rr * Math.sin(a));
    }
    ctx.closePath();
    ctx.fillStyle = '#facc15'; ctx.fill();
    ctx.lineWidth = Math.max(0.5, r * 0.18); ctx.strokeStyle = '#1c1917'; ctx.stroke();
    ctx.font = '700 ' + Math.max(6, r * 1.1) + 'px sans-serif'; ctx.textAlign = 'center'; ctx.textBaseline = 'top';
    ctx.lineWidth = Math.max(1, r * 0.3); ctx.strokeText('Start', x, y + r * 1.1); ctx.fillStyle = '#fde68a'; ctx.fillText('Start', x, y + r * 1.1);
    ctx.restore();
  }

  /** The vanilla biome name of a Studio label (the swatch's base biome; water swatches are Ocean, lava crust Ashlands). EWD biomes: their terrain, or 'none'. */
  function bcBiomeName(gen, label, forNoise) {
    const raw = String(label || '');
    if (raw.toLowerCase().startsWith('ewd:')) {
      if (forNoise) return 'none';                                    // BC10 tests the biome bit: an EWD biome is none of Mountain / DeepNorth / Mistlands
      const t = ewdTerrainOf(raw);
      return t ? String(t).toLowerCase() : 'meadows';
    }
    const id = gen.baseBiomeOfSwatch(raw);
    if (['ocean', 'deepocean', 'oceanshallows', 'iceocean', 'hotocean', 'packicefloe', 'riverflow', 'lakebasin'].includes(id)) return 'ocean';
    if (id === 'lavacrust') return 'ashlands';
    return id;
  }

  Object.assign(WorldTerrainGenerator.prototype, {
    /** The imported layers { rough, game } (each null when absent): { kind, width, height, values: Float32Array 0..1, worldSize, edgeSize, png, version }. */
    bcLayers() { return this._bcL || (this._bcL = { rough: null, game: null }); },

    _setBcLayers(layers) {
      this.mapVersion = (this.mapVersion || 0) + 1;
      const out = { rough: null, game: null };
      BC_LAYER_KINDS.forEach(k => { if (layers && layers[k]) { out[k] = layers[k]; out[k].version = this.mapVersion; } });
      this._bcL = out;
      this._bcCtxCache = null;
      this._bcLayerCache = null;
      this.invalidateCache();
    },

    /** Replace the imported layers (Load from Game, the file import; undoable, saved in browser storage like the heat / cold / lava maps). */
    setBcLayers(layers) {
      const old = this.bcLayers();
      const entry = ProjectStore.currentUndoEntry();
      entry.bcSet = { before: entry.bcSet ? entry.bcSet.before : old, after: layers || null };
      this._setBcLayers(layers);
      clearTimeout(this._bclTimer);
      this._bclTimer = setTimeout(() => { this._bclTimer = null; this.persistBcLayers(this.bcLayers()); }, 600);
      try { ProjectStore.notify(); } catch (e) { /* page not ready */ }
    },

    persistBcLayers(layers) {
      const prev = this._persisting || Promise.resolve();
      const p = prev.catch(() => {}).then(async () => {
        try {
          const db = await this.openDB();
          if (!db) return false;
          const tx = db.transaction('maps', 'readwrite');
          const store = tx.objectStore('maps');
          const rec = { format: 1, ts: Date.now() };
          let any = false;
          BC_LAYER_KINDS.forEach(k => {
            const L = layers && layers[k];
            if (!L) return;
            any = true;
            rec[k] = { width: L.width, height: L.height, values: L.values.buffer.slice(L.values.byteOffset, L.values.byteOffset + L.values.byteLength),
              png: L.png ? L.png.buffer.slice(L.png.byteOffset, L.png.byteOffset + L.png.byteLength) : null, worldSize: L.worldSize, edgeSize: L.edgeSize,
              srcWidth: L.srcWidth, srcHeight: L.srcHeight };
          });
          if (any) store.put(rec, 'bc_layers'); else store.delete('bc_layers');
          await new Promise((resolve, reject) => { tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('transaction aborted')); });
          if (this.syncBc) { try { this.syncBc.postMessage({ type: 'BCL_UPDATED', tab: TAB_ID, ts: Date.now() }); } catch (e) { /* no channel */ } }
          return true;
        } catch (err) {
          console.warn('Could not persist the roughness / game-terrain layers to browser storage:', err);
          engineToast('Could not save the roughness / game-terrain layers to browser storage: ' + (err && err.message ? err.message : err), 'error');
          return false;
        }
      });
      this._persisting = p;
      const clear = () => { if (this._persisting === p) this._persisting = null; };
      p.then(clear, clear);
      return p;
    },

    restoreBcLayers() {
      const p = (async () => {
        try {
          const db = await this.openDB();
          if (!db) return;
          const res = await new Promise((resolve) => {
            const req = db.transaction('maps', 'readonly').objectStore('maps').get('bc_layers');
            req.onsuccess = () => resolve(req.result); req.onerror = () => resolve(null);
          });
          if (!res || res.format !== 1) { if (this._restoreClearsMemory) this._setBcLayers(null); return; }
          const out = {};
          BC_LAYER_KINDS.forEach(k => {
            const r = res[k];
            if (!r || !r.values) return;
            const values = new Float32Array(r.values);
            if (values.length !== r.width * r.height) return;
            out[k] = { kind: k, width: r.width, height: r.height, values, png: r.png ? new Uint8Array(r.png) : null, worldSize: r.worldSize, edgeSize: r.edgeSize,
              srcWidth: r.srcWidth || r.width, srcHeight: r.srcHeight || r.height, version: 0 };
          });
          this._setBcLayers(out);
          this._afterRasterChange();
        } catch (err) { console.warn('Could not restore the roughness / game-terrain layers from browser storage:', err); }
      })();
      this.ready = Promise.all([this.ready, p]);
      return p;
    },

    /** A grey layer from PNG bytes: channel 'luma' (BT.709 luminance of any PNG, as the game reads a roughmap) or 'alpha'; at most 2048 px a side. */
    async _decodeBcLayer(kind, pngBytes, footprint, channel) {
      const bytes = pngBytes instanceof Uint8Array ? pngBytes : new Uint8Array(pngBytes);
      const png = await PngCodec.decode(bytes);
      if (!png) throw new Error((kind === 'rough' ? ROUGHMAP_FILE : 'heightmap.png') + ' is not a PNG this studio can read (it must be a non-interlaced PNG)');
      const aCh = png.colorType === 4 ? 1 : (png.colorType === 6 ? 3 : -1);
      if (channel === 'alpha' && aCh < 0) return null;
      const MAXD = 2048, k = Math.min(1, MAXD / Math.max(png.width, png.height));
      const dw = Math.max(1, Math.round(png.width * k)), dh = Math.max(1, Math.round(png.height * k));
      const values = new Float32Array(dw * dh), px = [0, 0, 0];
      const grey = png.colorType === 0 || png.colorType === 4;
      let any = false;
      for (let dy = 0; dy < dh; dy++) {
        const y = Math.min(png.height - 1, Math.floor((dy + 0.5) * png.height / dh));
        for (let dx = 0; dx < dw; dx++) {
          const x = Math.min(png.width - 1, Math.floor((dx + 0.5) * png.width / dw));
          let v;
          if (channel === 'alpha') v = 1 - PngCodec.sample(png, x, y, aCh);           // the game's terrain shows where the heightmap is transparent
          else if (grey) v = PngCodec.sample(png, x, y, 0);
          else { PngCodec.rgbAt(png, x, y, px); v = (px[0] * 0.2126 + px[1] * 0.7152 + px[2] * 0.0722) / 255; }
          values[dy * dw + dx] = v;
          if (v > 0) any = true;
        }
      }
      if (channel === 'alpha' && !any) return null;                                     // fully opaque: the heightmap everywhere, nothing to keep
      const f = footprint || {};
      return { kind, width: dw, height: dh, values, worldSize: Number(f.worldSize) > 0 ? Number(f.worldSize) : 10000,
        edgeSize: Number.isFinite(Number(f.edgeSize)) && Number(f.edgeSize) >= 0 ? Number(f.edgeSize) : 500,
        png: kind === 'rough' ? bytes.slice() : null, srcWidth: png.width, srcHeight: png.height, version: 0 };
    },
    /** roughmap.png (any PNG, read by its luminance) placed by heightmap.cfg's World Size / Edge Size. */
    decodeRoughmap(pngBytes, footprint) { return this._decodeBcLayer('rough', pngBytes, footprint, 'luma'); },
    /** heightmap.png's alpha as the game-terrain layer (1 - alpha), or null when the PNG has no alpha or is opaque everywhere. */
    decodeHeightAlpha(pngBytes, footprint) { return this._decodeBcLayer('game', pngBytes, footprint, 'alpha'); },

    /** True when the project has content for a layer: an imported layer or a brush stroke. */
    bcLayerContent(kind, proj) {
      if (this.bcLayers()[kind]) return true;
      return bcLayerOptions(proj || ProjectStore.get()).strokes.some(s => s.layer === kind);
    },
    /** True when a brush stroke changes the imported layer. */
    bcLayerTouched(kind, proj) { return bcLayerOptions(proj || ProjectStore.get()).strokes.some(s => s.layer === kind); },

    /** The layer's value grid over the map square (corner convention, row 0 = north): Float32Array(G * G) of 0..1. */
    bcLayerGrid(kind, state, G) {
      const proj = ProjectStore.get();
      const R = Number(state.worldSize) || WORLD_RADIUS_VANILLA, E = Number(state.edgeSize) || 0, side = 2 * (R + E);
      const out = new Float32Array(G * G);
      const L = this.bcLayers()[kind];
      if (L) {
        const s = 2 * (L.worldSize + L.edgeSize);
        for (let py = 0; py < G; py++) {
          const wz = (0.5 - py / (G - 1)) * side, v = 0.5 - wz / s;
          if (!(v >= 0 && v <= 1)) continue;
          const row = Math.min(L.height - 1, Math.round(v * (L.height - 1))) * L.width;
          for (let px = 0; px < G; px++) {
            const wx = (px / (G - 1) - 0.5) * side, u = wx / s + 0.5;
            if (u >= 0 && u <= 1) out[py * G + px] = L.values[row + Math.min(L.width - 1, Math.round(u * (L.width - 1)))];
          }
        }
      }
      const toPx = (wx) => (wx / side + 0.5) * (G - 1), toPy = (wz) => (0.5 - wz / side) * (G - 1);
      for (const s of bcLayerOptions(proj).strokes.filter(q => q.layer === kind)) {
        const r = Math.max(1, Number(s.radius) || 450), str = Math.min(1, Math.max(0, Number(s.strength) || 0)), erase = s.mode === 'erase';
        const pts = s.points.map(xzOf);
        const segs = pts.length === 1 ? [[pts[0], pts[0]]] : pts.slice(1).map((p, j) => [pts[j], p]);
        const touched = new Map();
        for (const [a, b] of segs) {
          const x0 = Math.max(0, Math.floor(toPx(Math.min(a[0], b[0]) - r))), x1 = Math.min(G - 1, Math.ceil(toPx(Math.max(a[0], b[0]) + r)));
          const y0 = Math.max(0, Math.floor(toPy(Math.max(a[1], b[1]) + r))), y1 = Math.min(G - 1, Math.ceil(toPy(Math.min(a[1], b[1]) - r)));
          for (let py = y0; py <= y1; py++) {
            const wz = (0.5 - py / (G - 1)) * side;
            for (let px = x0; px <= x1; px++) {
              const wx = (px / (G - 1) - 0.5) * side, w = brushWeight(distToSegment2D(wx, wz, a[0], a[1], b[0], b[1]), r);
              if (w <= 0) continue;
              const i = py * G + px, prev = touched.get(i);
              if (prev === undefined || w > prev) touched.set(i, w);
            }
          }
        }
        touched.forEach((w, i) => {
          if (erase) out[i] = out[i] * (1 - w * (str || 1));
          else if (str > 0) out[i] = Math.max(out[i], str * w);
        });
      }
      return out;
    },

    /** The preview's grids { rough, game } (null for a layer the project has no content for), cached on what they depend on. */
    bcLayerPreview(state) {
      const proj = ProjectStore.get();
      const key = ProjectStore.version + '|' + (ProjectStore.saveVersion || 0) + '|' + (this.mapVersion || 0) + '|' + state.worldSize + '|' + state.edgeSize;
      if (this._bcLayerCache && this._bcLayerCache.key === key) return this._bcLayerCache;
      const G = BC_LAYER_PREVIEW_GRID, R = Number(state.worldSize) || WORLD_RADIUS_VANILLA, side = 2 * (R + (Number(state.edgeSize) || 0));
      const c = { key, G, side };
      BC_LAYER_KINDS.forEach(k => { c[k] = this.bcLayerContent(k, proj) ? this.bcLayerGrid(k, state, G) : null; });
      this._bcLayerCache = c;
      return c;
    },

    /** One layer's value at a world point (nearest pixel of the preview grid); null when the project has no content for it. */
    bcLayerAt(kind, wx, wz, state) {
      const c = this.bcLayerPreview(state || State.get());
      const g = c[kind];
      if (!g) return null;
      const u = wx / c.side + 0.5, v = 0.5 - wz / c.side;
      if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) return 0;
      return g[Math.round(v * (c.G - 1)) * c.G + Math.round(u * (c.G - 1))];
    },

    /** Part of the backdrop's cache key: the keys and the layers. */
    bcKey(state, proj) {
      const lo = bcLayerOptions(proj);
      return JSON.stringify(bcKeysOf(state)) + ':' + (this._bcL ? (this._bcL.rough ? this._bcL.rough.version : 0) + '/' + (this._bcL.game ? this._bcL.game.version : 0) : '0/0') +
        ':' + lo.strokes.length + ':' + lo.strokes.reduce((a, s) => a + s.points.length, 0) + ':' + (state.bcLayerOverlay ? 1 : 0) + ':' + state.heightmapAmount +
        ':' + this.noiseKey(state);
    },

    /** The preview's context, cached per state.bcKeys object, project / map version and world: { keys, active, R, T, off, perlin, vbase, alpha, rough, enc }. */
    _bcCtx(state) {
      const c0 = this._bcCtxCache;
      if (c0 && c0.ref === state.bcKeys && c0.ver === ProjectStore.version && c0.sv === (ProjectStore.saveVersion || 0) && c0.mv === (this.mapVersion || 0) &&
          c0.ws === state.worldSize && c0.es === state.edgeSize && c0.seed === state.worldSeed && c0.amt === state.heightmapAmount && c0.sea === state.seaLevel &&
          c0.blank === state.blankCanvas && c0.cs === state.continentSize && c0.ma === state.mountainsAmount && c0.lay === state.worldLayout &&
          c0.be === state.blankElevation && c0.rs === state.ridgeScale && c0.ro === state.roughness && c0.oc === state.oceanChannels && c0.gr === state.rivers &&
          c0.ge === state.edgeDropOff && c0.gm === state.mountainsAllowedAtCenter && c0.ht === state.highTerrain && c0.ns === state.noiseStack && c0.nl === noiseLib()) return c0;
      const keys = bcKeysOf(state), proj = ProjectStore.get(), lib = ewdLibrary();
      const R = Number(state.worldSize) || WORLD_RADIUS_VANILLA, T = R + (Number(state.edgeSize) || 0);
      const alpha = keys.heightmapAlpha && this.bcLayerContent('game', proj);
      const noise = this._noiseCtx(state);                       // section 4I: Better Continents' noise stack
      const active = keys.heightmapBlend !== 1 || keys.heightmapAdd !== 0 || keys.heightmapMask !== 0 || !keys.overrideAll || !keys.mountainsAllowedAtCenter ||
        keys.mountainNoise > 0 || keys.mistlandsNoise > 0 || alpha || (keys.mapEdgeDropOff && keys.mapEdgeDropOffExplicit) || !!noise;
      const c = {
        ref: state.bcKeys, ver: ProjectStore.version, sv: ProjectStore.saveVersion || 0, mv: this.mapVersion || 0, ws: state.worldSize, es: state.edgeSize,
        seed: state.worldSeed, amt: state.heightmapAmount, sea: state.seaLevel, blank: state.blankCanvas, cs: state.continentSize, ma: state.mountainsAmount, lay: state.worldLayout,
        be: state.blankElevation, rs: state.ridgeScale, ro: state.roughness, oc: state.oceanChannels, gr: state.rivers, ge: state.edgeDropOff, gm: state.mountainsAllowedAtCenter, ht: state.highTerrain,
        keys, active, R, T, alpha, rough: (!keys.overrideAll || !!(noise && noise.mode === 'world')) && this.bcLayerContent('rough', proj), noise, ns: state.noiseStack, nl: noiseLib(),
        off: lib ? lib.worldOffsets(state.worldSeed) : null, perlin: lib ? lib.unityPerlin : null, vbase: lib ? lib.vanillaBaseHeight : null, enc: null
      };
      this._bcCtxCache = c;
      return c;
    },

    /** True when the keys change the heights the game makes from the heightmap (cheap: asked per sample). */
    bcPreviewActive(state) { return !!(state && this._bcCtx(state).active); },

    /** The export's heightmap encoding { lo, span } (studio metres at value 0, metres per full range): see GameExport.heightmap. */
    _bcEncoding(state) {
      const m = this.importedMaps;
      if (m && m.hasHeight && Number.isFinite(state.heightmapAmount) && state.heightmapAmount > 0) return { lo: -(state.seaLevel || 0) - 60, span: state.heightmapAmount * 200, exact: true };
      // otherwise the export takes the range of the whole design; estimated here on a 129 x 129 grid with the export's own rounding
      const G = 129, side = 2 * (Number(state.worldSize) + (Number(state.edgeSize) || 0)), hit = this._edgeHit;
      let min = Infinity, max = -Infinity;
      for (let py = 0; py < G; py++) {
        const wz = (0.5 - py / (G - 1)) * side;
        for (let px = 0; px < G; px++) {
          const e = this.sampleExportElevation((px / (G - 1) - 0.5) * side, wz, state);
          if (e < min) min = e;
          if (e > max) max = e;
        }
      }
      this._edgeHit = hit;
      if (!Number.isFinite(min)) return { lo: -(state.seaLevel || 0) - 60, span: 200, exact: false };
      const lo = Math.floor(min) - 1, hi = Math.ceil(max) + 1;
      return { lo, span: Math.max(hi - lo, 20), exact: false };
    },

    /** The heightmap's height at another point (for the tilt and the game's biome functions), leaving the caller's edge flag alone. */
    _bcDesignAt(wx, wz, state) {
      const hit = this._edgeHit;
      const e = this.sampleExportElevation(wx, wz, state);
      this._edgeHit = hit;
      return e;
    },

    /** The vanilla biome at a point for BC10's maths (the design's label; "Game decides" resolved as the game would). */
    _bcBiome(wx, wz, e, state, forNoise) {
      let label = this.sampleBiome(wx, wz, e, state, { skipAlt: true });
      if (label === 'gameDecides') label = this.resolveGameDecides(wx, wz, e, state);
      return bcBiomeName(this, label, forNoise);
    },

    /** What the game makes of the design's height e (studio datum) at a point with the format-5 keys (studio datum). See the section comment. */
    bcGameElevation(e, wx, wz, state) {
      const c = this._bcCtx(state), k = c.keys;
      if (!c.active) return e;
      // section 4I: the noise stack. The whole world ('world'): no heightmap, so Override All does not apply (BC10) and the design's heights are not read;
      // over the heightmap ('over'): BC10's ApplyHeightmap, then the stack (noise.js cached(): the layers on a grid, laid over the value per sample).
      const nz = c.noise, nzWorld = !!(nz && nz.mode === 'world');
      const overrideAll = k.overrideAll && !nzWorld;
      const enc = nzWorld ? { lo: -60 - (Number(state.seaLevel) || 0), span: 200 } : (c.enc || (c.enc = this._bcEncoding(state)));
      // Override All on reads the sea level unclamped (BetterWorlds' metres decode, TrySample); the GetBaseHeight path of Override All off clamps it to 0..1 as
      // BC10's Lerp(1, -1, s) does (L's TrySampleBase). They differ only for an export range below -260 m or above +140 m at value 0.
      const sla0 = (1 - (60 + enc.lo) / 200) / 2, A = enc.span / 200, sla = overrideAll ? sla0 : BcTerrain.clamp01(sla0);
      // the rim drop: with Override All off unless the key is false; with it on only for an explicit "Map Edge Drop-off = true" (BC10's V3; a missing key = BetterWorlds' edge)
      const drop = (k.mapEdgeDropOff && (!overrideAll || k.mapEdgeDropOffExplicit)) ? { R: c.R, T: c.T } : null;
      const baseOf = (ee, x, z) => {
        const h = BcTerrain.clamp01((ee - enc.lo) / enc.span);
        let b;
        if (nz) {
          b = nz.cache.apply(x, z, nzWorld ? 0 : BcTerrain.applyHeightmap(h, A, k)) - 0.15 + (1 - 2 * sla);
          const d = Math.hypot(x, z);
          if (drop) b = BcTerrain.dropOff(b, d, drop.R, drop.T);
          if (!k.mountainsAllowedAtCenter) b = BcTerrain.centreClamp(b, d);
        } else b = BcTerrain.baseV3(h, A, sla, k, Math.hypot(x, z), drop);
        if (c.alpha && c.vbase && !nzWorld) {
          const g = this.bcLayerAt('game', x, z, state);
          if (g > 0) b = BcTerrain.alphaBlend(c.vbase(x, z, c.off, { radius: c.R, totalRadius: c.T }), b, 1 - g);
        }
        return b;
      };
      const b0 = baseOf(e, wx, wz);
      const baseAt = (x, z) => (x === wx && z === wz) ? b0 : baseOf(nzWorld ? 0 : this._bcDesignAt(x, z, state), x, z);
      let Y = b0 * 200;
      if (overrideAll) {
        if ((k.mountainNoise > 0 || k.mistlandsNoise > 0) && c.perlin) {
          const biome = this._bcBiome(wx, wz, e, state, true);
          if ((biome === 'mountain' || biome === 'deepnorth') && k.mountainNoise > 0 && Y > 30) Y += BcTerrain.mountainNoise(wx, wz, Y, BcTerrain.tilt(baseAt, wx, wz), k.mountainNoise, c.off.offset3, c.perlin);
          else if (biome === 'mistlands' && k.mistlandsNoise > 0 && Y > 10) Y += BcTerrain.mistlandsNoise(wx, wz, Y, k.mistlandsNoise, c.off.offset4, c.perlin);
        }
      } else if (c.perlin) {
        let game;
        if (Math.hypot(wx, wz) > c.T) game = -400;                                           // past the edge: the game's -2 x 200
        else {
          game = BcTerrain.gameBiomeHeight(this._bcBiome(wx, wz, e, state, false), wx, wz, baseAt, c.off, c.perlin) * 200;
          const kk = layoutRatio(state), sm = (d) => { const v = Math.min(1, Math.abs(d) / 400); return v * v * (3 - 2 * v); };
          if (k.ashlandsGap) game *= sm(Polar.ashlandsRing(wx, wz, kk));                  // CreateAshlandsGap, kept only when the key is on (BC10 Patcher.cs:308-313)
          if (k.deepNorthGap) game *= sm(Polar.deepNorthRing(wx, wz, kk));
        }
        Y = c.rough ? BcTerrain.roughLerp(Y, game, this.bcLayerAt('rough', wx, wz, state) || 0, k.roughmapBlend) : game;
      }
      return Y - SEA_Y;
    }
  });

  // ---------------------------------------------------------------------------------------------------------------
  // 4I. Better Continents 10's noise stack in the Studio (contract 0.11.2-BC format 9; agent N). state.noiseStack = { stack, mode, preset } or null
  // (noise_ui.js edits it; noise.js has the maths, the game's port's twin):
  //   stack  noisestack.json's content (noise.js clean());
  //   mode   'world': the noise IS the world's base height (BC10's preset worlds). No heightmap.png and no biomemap.png are exported; Heightmap Override All
  //          does not apply (BC10 needs a heightmap for it), so the game's own biome terrain is made over the noise, and the game decides the biomes
  //          (the preview: the game's GetBiome over the noise, gameBiomeAt). 'over': the stack laid over the heightmap's base height (BC10's ApplyHeightmap).
  // The game's sea level is the Studio's (Sea Level Adjustment = 0.5 + seaLevel / 400). Seed: the project's world seed (Valheim's GetStableHashCode);
  // square: 2 x (World Size + Edge Size). The preview samples the layers on a NOISE_GRID grid (noise.js cached()); the export writes the stack itself.
  // ---------------------------------------------------------------------------------------------------------------
  const NOISE_GRID = 768;
  /** The project's noise stack ({ stack, mode, preset }, cleaned), or null (none, an unusable one, or noise.js not loaded). */
  function noiseStateOf(state) {
    const v = state && state.noiseStack, N = noiseLib();
    if (!v || typeof v !== 'object' || !N) return null;
    const c = N.clean(v.stack);
    if (c.error || !c.stack.NoiseLayers.length) return null;
    return { stack: c.stack, mode: v.mode === 'over' ? 'over' : 'world', preset: typeof v.preset === 'string' ? v.preset : null };
  }

  Object.assign(WorldTerrainGenerator.prototype, {
    /** Everything the noise preview depends on ('' without a stack). Memoised on the state's object: gameBiomeAt asks it per sample. */
    noiseKey(state) {
      const v = state && state.noiseStack;
      if (!v) return '';
      const lib = noiseLib();
      if (this._noiseKeyMemo && this._noiseKeyMemo.ref === v && this._noiseKeyMemo.lib === lib) return this._noiseKeyMemo.key;
      const key = JSON.stringify(v) + (lib ? '' : ':unloaded');
      this._noiseKeyMemo = { ref: v, lib, key };
      return key;
    },

    /** What the game's own biome over the noise depends on ('' without a stack), for gameBiomeAt's grid. Memoised: asked per sample. */
    _noiseSimKey(state) {
      if (!this._noiseCtx(state)) return '';
      const m = this._noiseSimMemo, mv = this.mapVersion || 0, pv = ProjectStore.version;
      if (m && m.ns === state.noiseStack && m.bc === state.bcKeys && m.sea === state.seaLevel && m.mv === mv && m.pv === pv && m.lib === noiseLib()) return m.key;
      const key = this.noiseKey(state) + ':' + state.seaLevel + ':' + JSON.stringify(bcKeysOf(state)) + ':' + mv + ':' + pv;
      this._noiseSimMemo = { ns: state.noiseStack, bc: state.bcKeys, sea: state.seaLevel, mv, pv, lib: noiseLib(), key };
      return key;
    },

    /** True when the noise stack alone shapes the world (mode 'world'). */
    noiseWorld(state) { const n = this._noiseCtx(state); return !!(n && n.mode === 'world'); },

    /** { mode, preset, rt (noise.js build), cache (cached()) } at the project's seed and square, or null. Memoised on the state's object, the seed and the size. */
    _noiseCtx(state) {
      if (!state) return null;
      const ref = state.noiseStack, N = noiseLib();
      const size = 2 * ((Number(state.worldSize) || WORLD_RADIUS_VANILLA) + (Number(state.edgeSize) || 0));
      const c0 = this._noiseCtxCache;
      if (c0 && c0.ref === ref && c0.seed === state.worldSeed && c0.size === size && c0.lib === N) return c0.ctx;
      let ctx = null;
      const ns = noiseStateOf(state);
      if (ns) {
        try {
          const rt = N.build(ns.stack, N.worldSeed(state.worldSeed), size);
          ctx = { mode: ns.mode, preset: ns.preset, rt, cache: N.cached(rt, NOISE_GRID) };
        } catch (e) { ctx = null; }
      }
      this._noiseCtxCache = { ref, seed: state.worldSeed, size, lib: N, ctx };
      return ctx;
    },

    /** The game's GetBaseHeight on a noise world (BC10's V3 with the stack; units of 200 m), for the game's own biome (gameBiomeAt). */
    noiseBaseAt(wx, wz, state) {
      const n = this._noiseCtx(state);
      if (!n) return 0;
      const k = bcKeysOf(state), R = Number(state.worldSize) || WORLD_RADIUS_VANILLA, T = R + (Number(state.edgeSize) || 0);
      let applied = 0, sla = BcTerrain.clamp01(0.5 + (Number(state.seaLevel) || 0) / 400);
      if (n.mode === 'over') {
        const c = this._bcCtx(state), enc = c.enc || (c.enc = this._bcEncoding(state));
        applied = BcTerrain.applyHeightmap(BcTerrain.clamp01((this._bcDesignAt(wx, wz, state) - enc.lo) / enc.span), enc.span / 200, k);
        sla = BcTerrain.clamp01((1 - (60 + enc.lo) / 200) / 2);
      }
      let b = n.cache.apply(wx, wz, applied) - 0.15 + (1 - 2 * sla);
      const d = Math.hypot(wx, wz);
      if (k.mapEdgeDropOff && (n.mode === 'world' || !k.overrideAll || k.mapEdgeDropOffExplicit)) b = BcTerrain.dropOff(b, d, R, T);
      if (!k.mountainsAllowedAtCenter) b = BcTerrain.centreClamp(b, d);
      return b;
    },

    /**
     * What the export writes for the noise stack, or null: { mode, text (noisestack.json), object (the same, parsed), cfg(proj) (heightmap.cfg for the
     * noise alone: World Size / Edge Size, Sea Level Adjustment, the Better Continents keys, no heightmap), info (the delta's footprint), note }.
     */
    noiseExport(state) {
      const n = this._noiseCtx(state), N = noiseLib();
      if (!n || !N) return null;
      const R = Math.round(clampWorldRadius(state.worldSize)), E = Math.round(clampEdgeSize(state.edgeSize));
      const sla = BcTerrain.clamp01(0.5 + (Number(state.seaLevel) || 0) / 400);
      const text = N.toJson(n.rt.stack);
      const info = { worldSize: R, edgeSize: E, A: 1, SLA: sla };
      return {
        mode: n.mode, text, object: JSON.parse(text), info,
        cfg: (proj) => GameExport.heightmapCfg(info, state, proj).replace(/## heightmap\.png covers[^\n]*\n## Y\(metres[^\n]*\n/,
          '## noise only: no heightmap.png. noisestack.json (Better Continents\' noise layers, at the world\'s seed) is the base height, and the game makes its own biome terrain over it.\n'),
        note: n.mode === 'world'
          ? 'noisestack.json shapes the whole world: no heightmap.png or biomemap.png is written (the game decides the biomes over the noise, as on a Better Continents preset world)'
          : 'noisestack.json is laid over heightmap.png (Better Continents\' noise layers)'
      };
    }
  });

  // ---------------------------------------------------------------------------------------------------------------
  // 4G. Expand World Data (EWD 1.73) in the Studio (contract 0.11.2 formats 3 and 4)
  //
  // proj.ewd = { version: 1, rev, source, loadedAt, files: [{ path, kind, size }], order, biomes: [BiomeYaml], world: [WorldYaml] | null, config,
  //              colours: { lower name -> [r, g, b] }, ewdWorld, warnings }: EWD's biome set and world rules as they were loaded (from a profile through
  //              the launcher, or picked files), so a saved project reopens without the files.
  // proj.ewdNames = { lower -> name exactly as in the yaml } for every EWD biome this project has met (a biome that left the files keeps its name).
  // proj.biomeLegend = [{ rgb, name }]: the biomemap_names.json that came with a world (Load from Game).
  // Labels: an EWD biome is "ewd:<lower name>" (a swatch of category "Expand World Data"); "gameDecides" is black in biomemap.png (no opinion). The
  // preview shows what the game puts there: EWD's BiomeCalculator (ewd.js, at the world's seed and size), or Valheim's own GetBiome without EWD, then
  // BetterWorlds' own relabelling on the final elevation (LandsLabeling: ocean below -26 m, Mountain above 50 m, a lifted sea floor / lowered mountain
  // falls back to Meadows / Black Forest), hatched so it reads as "the game decides".
  // ---------------------------------------------------------------------------------------------------------------
  const EWD_CATEGORY = 'Expand World Data';
  /** The project uses Expand World Data's rules: its files are loaded, or it is marked an EWD world (EWD's default world data then), and World data is on. */
  const ewdActive = (proj) => {
    const e = proj && proj.ewd;
    return !!(e && ((Array.isArray(e.files) && e.files.length) || e.ewdWorld) && !(e.config && e.config.worldData === false));
  };
  const EWD_SIM_GRID = 1024;                                // the preview's cache of the game's own biome (nearest cell; the export never uses it)

  Object.assign(WorldTerrainGenerator.prototype, {
    /** Everything the EWD swatches depend on (cheap; the backdrop and hazard caches include it). */
    ewdKey() {
      const p = ProjectStore.get();
      const e = p && p.ewd, L = p && Array.isArray(p.biomeLegend) ? p.biomeLegend : null, S = p && Array.isArray(p.paintStrokes) ? p.paintStrokes : null;
      return (e ? (e.rev || 0) + ':' + (e.ewdWorld ? 1 : 0) + ':' + (Array.isArray(e.biomes) ? e.biomes.length : 0) : '-') + '|' + (L ? L.length + (L.length ? L[0].name + L[L.length - 1].name : '') : '') +
        '|' + (S ? S.length : 0) + '|' + (ewdLibrary() ? 1 : 0);
    },

    /**
     * Bring the palette's EWD swatches, the colours and the raster lookup in line with the project (no-op when nothing changed). Returns
     * { key, reg (ewd.js registry or null), swatches: Map(id -> swatch), byRgb: Map(int -> id) }.
     */
    syncEwd() {
      const proj = ProjectStore.get();
      const key = this.ewdKey();
      if (this._ewdSync && this._ewdSync.key === key && this._ewdSync.proj === proj) return this._ewdSync;
      const lib = ewdLibrary();
      const e = proj && proj.ewd && typeof proj.ewd === 'object' ? proj.ewd : null;
      const reg = lib && e ? lib.registry(Array.isArray(e.biomes) ? e.biomes : []) : null;
      const names = Object.assign({}, proj && proj.ewdNames && typeof proj.ewdNames === 'object' ? proj.ewdNames : {});
      const keep = Object.assign({}, e && e.colours && typeof e.colours === 'object' ? e.colours : {});
      (Array.isArray(proj && proj.biomeLegend) ? proj.biomeLegend : []).forEach(x => { const low = String(x.name).toLowerCase(); keep[low] = x.rgb; if (!names[low]) names[low] = x.name; });
      // the custom biomes of the set, then every name the design still uses that the set lacks (kept, marked missing)
      const list = reg ? reg.custom.map(b => ({ name: b.name, b })) : [];
      const have = new Set(list.map(x => String(x.name).toLowerCase()));
      const used = this.ewdUsedNames(proj);
      used.forEach(low => { if (!have.has(low)) { list.push({ name: names[low] || low, b: null }); have.add(low); } });
      const reserved = [];
      if (WorldPalette) {
        WorldPalette.paintSwatches.forEach(sw => { if (sw.gplRgb && !sw.ewd && sw.id !== 'gameDecides') reserved.push([sw.gplRgb.r, sw.gplRgb.g, sw.gplRgb.b]); });
        (WorldPalette.altSwatches || []).forEach(a => reserved.push([a.rgb.r, a.rgb.g, a.rgb.b]));
      }
      const colours = lib ? lib.assignColours(list.map(x => ({ name: x.name, mapColor: x.b ? x.b.mapColor : null })), reserved, keep) : new Map();
      const hex = (c) => '#' + c.map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0')).join('').toUpperCase();
      const toRgb255 = (c) => [c.r, c.g, c.b].map(v => Math.round(Math.max(0, Math.min(1, v)) * 255));
      const swatches = list.map(x => {
        const low = String(x.name).toLowerCase(), file = colours.get(low) || [128, 128, 128], b = x.b;
        const show = b && b.mapColor ? toRgb255(b.mapColor) : (b && b.terrainColor ? toRgb255(b.terrainColor) : file);
        const tip = b
          ? `Expand World Data biome "${b.name}"${b.display && b.display !== b.name ? ' ("' + b.display + '")' : ''}` + (b.terrain ? `: the terrain of ${b.terrain}` : '') +
            (b.nature && b.nature !== b.terrain ? `, the nature of ${b.nature}` : '') + (b.lava ? '; lava (hot when a heat map is written)' : '') +
            `. biomemap.png gets ${hex(file)} and biomemap_names.json names it, so the game finds it by name.`
          : `"${x.name}" is painted in this design but is not in the loaded Expand World Data files: the game reads it as no opinion (and warns) unless its EWD knows the name.`;
        return { id: 'ewd:' + low, label: b ? (b.display || b.name) : x.name + ' (not in the EWD files)', category: EWD_CATEGORY, color: hex(show),
          rgb: { r: show[0], g: show[1], b: show[2] }, gplRgb: { r: file[0], g: file[1], b: file[2] }, tip,
          ewd: { name: b ? b.name : x.name, terrain: b ? b.terrain : null, nature: b ? b.nature : null, lava: !!(b && b.lava), data: b ? b.data : null, missing: !b } };
      });
      if (WorldPalette && typeof WorldPalette.setEwdSwatches === 'function') WorldPalette.setEwdSwatches(swatches);
      this._swMemo = null; this._rgbMemo = null;
      const byRgb = new Map(), byId = new Map();
      swatches.forEach(sw => { byRgb.set((sw.gplRgb.r << 16) | (sw.gplRgb.g << 8) | sw.gplRgb.b, sw.id); byId.set(sw.id, sw); });
      this._ewdRgb = byRgb;
      this._ewdSync = { key, proj, reg, swatches: byId, byRgb, lib };
      this._ewdSim = null;
      this.invalidateCache();
      return this._ewdSync;
    },

    /** The lower-case EWD names this design uses: painted strokes and the imported map's legend. */
    ewdUsedNames(proj) {
      proj = proj || ProjectStore.get();
      const out = new Set();
      (Array.isArray(proj && proj.paintStrokes) ? proj.paintStrokes : []).forEach(s => { const id = String(s && s.swatchId || '').toLowerCase(); if (id.startsWith('ewd:')) out.add(id.slice(4)); });
      (Array.isArray(proj && proj.biomeLegend) ? proj.biomeLegend : []).forEach(x => out.add(String(x.name).toLowerCase()));
      return [...out];
    },

    /** A pixel of an imported biome map: { ewd: true, id } for a colour of its biomemap_names.json, else { base } (WorldPalette.classifyPixel). */
    rasterLabel(r, g, b) {
      const id = this._ewdRgb && this._ewdRgb.get((r << 16) | (g << 8) | b);
      return id ? { ewd: true, id } : { base: WorldPalette.classifyPixel(r, g, b).base };
    },

    /** An EWD biome with lava counts as hot in the heat map the Studio writes (as G's fallback counts it in game). */
    hazardHotLabel(id) {
      if (!String(id).startsWith('ewd:')) return false;
      const sw = this._swatchOf(id);
      return !!(sw && sw.ewd && sw.ewd.lava);
    },

    /** The Studio label of a Heightmap.Biome bit (vanilla -> base id, an EWD biome -> its swatch id; anything else Ocean). */
    _labelOfBit(bit, reg) {
      const lib = ewdLibrary();
      if (lib && lib.STUDIO_ID[bit]) return lib.STUDIO_ID[bit];
      const b = reg && reg.byBit.get(bit);
      return b && !b.vanilla ? 'ewd:' + String(b.name).toLowerCase() : 'ocean';
    },

    /**
     * The game's own biome at a point (before BetterWorlds' relabelling): EWD's BiomeCalculator when the project has EWD files and their "World data" is on,
     * else Valheim's GetBiome. Seed: the project's world seed (World Settings); size: the world's radius and edge. Cached on a grid (preview only).
     */
    gameBiomeAt(wx, wz, state) {
      const lib = ewdLibrary();
      if (!lib) return null;
      const sync = this.syncEwd(), proj = ProjectStore.get();
      const R = Number(state.worldSize) || WORLD_RADIUS_VANILLA, E = Number(state.edgeSize) || 0, side = 2 * (R + E);
      const e = proj && proj.ewd;
      const useEwd = ewdActive(proj);
      const pf = polarFlags(proj, state), lv = layoutValues(state), k = layoutRatio(state);
      // the game's own biome depends on the EWD set, the seed and the world's size (and, without EWD, on the heat / cold maps), not on the paint
      const key = (e ? e.rev + ':' + (e.config ? JSON.stringify(e.config) : '') : '-') + '|' + (sync.reg ? 1 : 0) + '|' + state.worldSeed + '|' + R + '|' + E + '|' + state.worldLayout + '|' +
        (useEwd ? 1 : 0) + '|' + (useEwd ? '' : (this.mapVersion || 0) + ':' + ProjectStore.saveVersion + ':' + state.removeAshlands + ':' + state.removeDeepNorth) +
        '|' + this._noiseSimKey(state);
      let S = this._ewdSim;
      if (!S || S.key !== key) {
        const off = lib.worldOffsets(state.worldSeed == null ? '' : String(state.worldSeed));
        const world = { radius: R, totalRadius: R + E };
        // the game's base height: the noise stack's when the project has one (section 4I: GetBaseHeight is BC10's V3 there), else Valheim's own
        const base = this._noiseCtx(state) ? ((x, z) => this.noiseBaseAt(x, z, state)) : (x, z) => lib.vanillaBaseHeight(x, z, off, { radius: R, totalRadius: R + E });
        let fn;
        if (useEwd) {
          const calc = lib.calculator({ biomes: e.biomes || [], world: e.world || null, config: e.config || null }, world, off, base);
          fn = (x, z) => calc.sample(x, z);                          // { bit, boil }: EWD answers IsAshlands / the sea's gradient too (GetBoiling)
        } else {
          const hz = {
            isAshlands: (x, z) => { const h = this.hazardAt('heat', x, z, state); return h !== null ? h > 0 : Polar.ashlandsRing(x, z, k) > 0; },
            isDeepnorth: (x, z) => { const c = this.hazardAt('cold', x, z, state); return c !== null ? c > 0 : Polar.deepNorthRing(x, z, k) > 0; }
          };
          fn = (x, z) => ({ bit: lib.vanillaBiome(x, z, off, lv, hz, base(x, z)), boil: 0 });
        }
        S = this._ewdSim = { key, ewd: useEwd, G: EWD_SIM_GRID, side, bits: new Int32Array(EWD_SIM_GRID * EWD_SIM_GRID), boil: new Float32Array(EWD_SIM_GRID * EWD_SIM_GRID),
          done: new Uint8Array(EWD_SIM_GRID * EWD_SIM_GRID), fn, reg: sync.reg, pf, lv };
      }
      const i = this._gameCell(S, wx, wz);
      return i < 0 ? 'ocean' : this._labelOfBit(S.bits[i], S.reg);
    },

    /** The cell of the game-biome grid at a point (computed on first use), or -1 outside the square. */
    _gameCell(S, wx, wz) {
      const u = wx / S.side + 0.5, v = 0.5 - wz / S.side;
      if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) return -1;
      const px = Math.round(u * (S.G - 1)), py = Math.round(v * (S.G - 1)), i = py * S.G + px;
      if (!S.done[i]) { const r = S.fn((px / (S.G - 1) - 0.5) * S.side, (0.5 - py / (S.G - 1)) * S.side); S.bits[i] = r.bit; S.boil[i] = r.boil; S.done[i] = 1; }
      return i;
    },

    /**
     * Expand World Data's boiling at a point (BiomeCalculator.GetBoiling: EWD's IsAshlands is boiling > 0, its sea gradient is the value), or null when the project
     * has no EWD files with World data on (then the game's own ring applies).
     */
    ewdBoilAt(wx, wz, state) {
      if (!ewdActive(ProjectStore.get()) || !ewdLibrary()) return null;
      this.gameBiomeAt(wx, wz, state);                               // builds / reuses the grid
      const S = this._ewdSim;
      if (!S || !S.ewd) return null;
      const i = this._gameCell(S, wx, wz);
      return i < 0 ? -1 : S.boil[i];
    },

    /**
     * What the preview shows where the game decides: the game's own biome, then BetterWorlds' relabelling on the final elevation (studio datum) as
     * LandsLabeling does on a world with an imported heightmap, then the polar removal.
     */
    resolveGameDecides(wx, wz, elev, state) {
      let label = this.gameBiomeAt(wx, wz, state);
      if (!label) return elev <= 0 ? 'ocean' : 'meadows';
      if (this.noiseWorld(state)) {
        // the noise alone (section 4I): no heightmap, so BetterWorlds relabels nothing; the game's own biome over the noise, then the polar removal
        const pf0 = polarFlags(ProjectStore.get(), state);
        return (pf0.ash && label === 'ashlands') || (pf0.north && label === 'deepNorth') ? 'ocean' : label;
      }
      if (label !== 'ashlands' && label !== 'deepNorth') {
        if (elev <= -26) label = 'ocean';
        else if (elev >= 50) label = 'mountain';
        else if (label === 'ocean' || label === 'mountain') {
          const lim = layoutValues(state).blackForestAllMin;
          label = (wx * wx + wz * wz) > lim * lim ? 'blackForest' : 'meadows';
        }
      }
      const pf = polarFlags(ProjectStore.get(), state), k = layoutRatio(state);
      if ((pf.ash && label === 'ashlands') || (pf.north && label === 'deepNorth') || Polar.removedMakesOcean(wx, wz, elev, pf.ash, pf.north, k)) label = 'ocean';
      return label;
    },

    /** The label the preview shows at a point and whether the game decides it: { label, gameDecides }. */
    displayBiome(wx, wz, elev, state) {
      const l = this.sampleBiome(wx, wz, elev, state);
      if (l !== 'gameDecides') return { label: l, gameDecides: false };
      return { label: this.resolveGameDecides(wx, wz, elev, state), gameDecides: true };
    },

    /**
     * Load a set of EWD files into the project (undoable, saved with it). files: [{ path (relative to BepInEx/config/expand_world), text, kind? }],
     * cfgText: expand_world_data.cfg or null, source: a label ("profile Alpha", "files"). Returns { biomes, warnings, missing: [names used here that the
     * new set lacks] }. Throws when the EWD support (ewd.js / js-yaml) is not loaded.
     */
    loadEwdFiles(files, cfgText, source, opts) {
      const lib = ewdLibrary(), inPlace = !!(opts && opts.inPlace);         // inPlace: part of a bigger change the caller snapshots and saves (Load from Game)
      if (!lib || !lib.hasYaml()) throw new Error('the Expand World Data support (ewd.js and lib/js-yaml.min.js) is not loaded');
      const set = lib.loadFiles(files, cfgText);
      const reg = lib.registry(set.biomes);
      const proj = ProjectStore.get();
      const used = this.ewdUsedNames(proj);
      const missing = used.filter(n => !reg.byName.has(n));
      if (!inPlace) ProjectStore.snapshot();
      const prev = proj.ewd && typeof proj.ewd === 'object' ? proj.ewd : {};
      proj.ewd = {
        version: 1, rev: (prev.rev || 0) + 1, source: String(source || 'files'), loadedAt: new Date().toISOString(),
        files: (files || []).map(f0 => ({ path: String(f0.path || f0.name || ''), kind: f0.kind || lib.fileKind(f0.path || f0.name), size: String(f0.text || '').length })),
        order: set.order, biomes: set.biomes.map(o => Object.assign({}, o)), world: set.world ? set.world.map(o => Object.assign({}, o)) : null, config: set.config,
        colours: prev.colours && typeof prev.colours === 'object' ? prev.colours : {}, ewdWorld: !!prev.ewdWorld,
        warnings: set.warnings.concat(reg.errors)
      };
      proj.ewdNames = Object.assign({}, proj.ewdNames || {});
      reg.custom.forEach(b => { proj.ewdNames[String(b.name).toLowerCase()] = b.name; });
      const sync = this.syncEwd();                                  // assigns the colours; remember them so they never move
      sync.swatches.forEach(sw => { if (!sw.ewd.missing) proj.ewd.colours[sw.id.slice(4)] = [sw.gplRgb.r, sw.gplRgb.g, sw.gplRgb.b]; });
      if (!inPlace) ProjectStore.save();
      this.invalidateCache();
      return { biomes: reg.custom.length, warnings: proj.ewd.warnings.slice(), missing: missing.map(n => proj.ewdNames[n] || n) };
    },

    /** Forget the EWD files (undoable). Painted EWD biomes stay (as "not in the EWD files"). */
    clearEwd() {
      const proj = ProjectStore.get();
      if (!proj.ewd) return false;
      ProjectStore.snapshot();
      proj.ewd = null;
      ProjectStore.save();
      this.syncEwd();
      this.invalidateCache();
      return true;
    },

    /** Mark the project an "EWD world": wherever nothing is painted, the game (Expand World Data) decides; biomemap.png is black there. */
    setEwdWorld(on) {
      const proj = ProjectStore.get();
      ProjectStore.snapshot();
      if (!proj.ewd || typeof proj.ewd !== 'object') proj.ewd = { version: 1, rev: 0, source: null, biomes: [], world: null, config: null, colours: {}, ewdWorld: false, warnings: [], files: [] };
      proj.ewd.ewdWorld = !!on;
      proj.ewd.rev = (proj.ewd.rev || 0) + 1;
      ProjectStore.save();
      this.syncEwd();
      this.invalidateCache();
    },

    /** The legend of a world's biomemap.png (biomemap_names.json) -> proj.biomeLegend (Load from Game). Returns the parse errors. */
    setBiomeLegend(obj) {
      const lib = ewdLibrary(), proj = ProjectStore.get();
      if (!obj) { proj.biomeLegend = null; return []; }
      const r = lib ? lib.parseLegend(obj) : { map: new Map(), errors: ['ewd.js is not loaded'] };
      proj.biomeLegend = [...r.map.entries()].map(([k, name]) => ({ rgb: k.split(',').map(Number), name }));
      proj.ewdNames = Object.assign({}, proj.ewdNames || {});
      proj.biomeLegend.forEach(x => { const low = x.name.toLowerCase(); if (!proj.ewdNames[low]) proj.ewdNames[low] = x.name; });
      return r.errors;
    },

    /** One line for the UI: what EWD set the project has. */
    ewdSummary() {
      const proj = ProjectStore.get(), e = proj && proj.ewd, sync = this.syncEwd();
      const n = sync.reg ? sync.reg.custom.length : 0;
      const missing = [...sync.swatches.values()].filter(sw => sw.ewd.missing).map(sw => sw.ewd.name);
      return { loaded: !!(e && (e.files || []).length), source: e ? e.source : null, loadedAt: e ? e.loadedAt : null, biomes: n, files: e ? (e.files || []).map(x => x.path) : [],
        order: e ? e.order : null, worldRules: e && e.world ? e.world.length : 0, ewdWorld: !!(e && e.ewdWorld), warnings: e ? (e.warnings || []) : [], missing,
        legacy: !!(e && e.config && e.config.legacyGeneration), worldData: !(e && e.config && e.config.worldData === false) };
    }
  });
  // ---------------------------------------------------------------------------------------------------------------
  // 3B. PNG / ZIP codec (no external libraries) — 16-bit grayscale export, exact (colour-management-free) import
  // ---------------------------------------------------------------------------------------------------------------
  const CRC_TABLE = (function () {
    const t = new Uint32Array(256);
    for (let n = 0; n < 256; n++) {
      let c = n;
      for (let k = 0; k < 8; k++) c = (c & 1) ? (0xEDB88320 ^ (c >>> 1)) : (c >>> 1);
      t[n] = c >>> 0;
    }
    return t;
  })();

  function crc32(bytes, start = 0, end = bytes.length, crc = 0) {
    let c = (crc ^ 0xFFFFFFFF) >>> 0;
    for (let i = start; i < end; i++) c = CRC_TABLE[(c ^ bytes[i]) & 0xFF] ^ (c >>> 8);
    return (c ^ 0xFFFFFFFF) >>> 0;
  }

  function adler32(bytes) {
    let a = 1, b = 0;
    const MOD = 65521;
    for (let i = 0; i < bytes.length; i += 3800) {
      const end = Math.min(bytes.length, i + 3800);
      for (let j = i; j < end; j++) { a += bytes[j]; b += a; }
      a %= MOD; b %= MOD;
    }
    return ((b << 16) | a) >>> 0;
  }

  /** zlib stream made only of "stored" deflate blocks (valid everywhere, used when CompressionStream is unavailable). */
  function zlibStored(u8) {
    const blocks = Math.max(1, Math.ceil(u8.length / 65535));
    const out = new Uint8Array(2 + u8.length + blocks * 5 + 4);
    let o = 0;
    out[o++] = 0x78; out[o++] = 0x01;
    for (let i = 0; i < blocks; i++) {
      const start = i * 65535, len = Math.min(65535, u8.length - start);
      out[o++] = (i === blocks - 1) ? 1 : 0;
      out[o++] = len & 0xFF; out[o++] = len >>> 8;
      out[o++] = (~len) & 0xFF; out[o++] = ((~len) >>> 8) & 0xFF;
      out.set(u8.subarray(start, start + len), o); o += len;
    }
    const ad = adler32(u8);
    out[o++] = ad >>> 24; out[o++] = (ad >>> 16) & 255; out[o++] = (ad >>> 8) & 255; out[o++] = ad & 255;
    return out;
  }

  async function streamTransform(u8, ctor, format) {
    const stream = new Blob([u8]).stream().pipeThrough(new ctor(format));
    return new Uint8Array(await new Response(stream).arrayBuffer());
  }

  async function zlibDeflate(u8) {
    if (typeof CompressionStream === 'function' && typeof Blob === 'function') {
      try { return await streamTransform(u8, CompressionStream, 'deflate'); } catch (e) { /* fall through */ }
    }
    return zlibStored(u8);
  }

  async function zlibInflate(u8) {
    if (typeof DecompressionStream !== 'function') throw new Error('DecompressionStream is not available in this browser');
    return streamTransform(u8, DecompressionStream, 'deflate');
  }

  function pngChunk(type, data) {
    const out = new Uint8Array(12 + data.length);
    const dv = new DataView(out.buffer);
    dv.setUint32(0, data.length);
    for (let i = 0; i < 4; i++) out[4 + i] = type.charCodeAt(i);
    out.set(data, 8);
    dv.setUint32(8 + data.length, crc32(out, 4, 8 + data.length));
    return out;
  }

  const PngCodec = {
    crc32, adler32, zlibDeflate, zlibInflate,

    /**
     * Encode a PNG. samples = Uint16Array (gray16; graya16 interleaved grey, alpha), Uint8Array (gray8 / rgb8), row-major. Up filter on every row.
     * kind: 'gray16' | 'graya16' | 'gray8' | 'rgb8'
     */
    async encode(width, height, samples, kind) {
      const wide = kind === 'gray16' || kind === 'graya16';
      const ch = kind === 'rgb8' ? 3 : (kind === 'graya16' ? 2 : 1);
      const bytesPer = wide ? 2 : 1;
      const stride = width * ch * bytesPer;
      const raw = new Uint8Array((stride + 1) * height);
      let src;
      if (wide) {
        src = new Uint8Array(samples.length * 2);
        for (let i = 0; i < samples.length; i++) { src[i * 2] = samples[i] >>> 8; src[i * 2 + 1] = samples[i] & 255; }
      } else {
        src = samples;
      }
      for (let y = 0; y < height; y++) {
        const ro = y * (stride + 1), so = y * stride;
        if (y === 0) {
          raw[ro] = 0;
          raw.set(src.subarray(so, so + stride), ro + 1);
        } else {
          raw[ro] = 2;      // Up
          const po = so - stride;
          for (let i = 0; i < stride; i++) raw[ro + 1 + i] = (src[so + i] - src[po + i]) & 255;
        }
      }
      const ihdr = new Uint8Array(13);
      const dv = new DataView(ihdr.buffer);
      dv.setUint32(0, width); dv.setUint32(4, height);
      ihdr[8] = wide ? 16 : 8;
      ihdr[9] = kind === 'rgb8' ? 2 : (kind === 'graya16' ? 4 : 0);
      const idat = await zlibDeflate(raw);
      const parts = [
        new Uint8Array([137, 80, 78, 71, 13, 10, 26, 10]),
        pngChunk('IHDR', ihdr), pngChunk('IDAT', idat), pngChunk('IEND', new Uint8Array(0))
      ];
      let total = 0; parts.forEach(p => total += p.length);
      const out = new Uint8Array(total);
      let o = 0; parts.forEach(p => { out.set(p, o); o += p.length; });
      return out;
    },

    /**
     * Decode a non-interlaced PNG into raw samples WITHOUT any colour management or bit-depth reduction.
     * Returns { width, height, bitDepth, colorType, channels, data (unfiltered scanlines, tightly packed), stride, palette } or null.
     */
    async decode(buffer) {
      const u8 = buffer instanceof Uint8Array ? buffer : new Uint8Array(buffer);
      const sig = [137, 80, 78, 71, 13, 10, 26, 10];
      for (let i = 0; i < 8; i++) if (u8[i] !== sig[i]) return null;
      const dv = new DataView(u8.buffer, u8.byteOffset, u8.byteLength);
      let o = 8, width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0, palette = null;
      const idats = [];
      while (o + 8 <= u8.length) {
        const len = dv.getUint32(o);
        const type = String.fromCharCode(u8[o + 4], u8[o + 5], u8[o + 6], u8[o + 7]);
        const body = u8.subarray(o + 8, o + 8 + len);
        if (type === 'IHDR') {
          width = dv.getUint32(o + 8); height = dv.getUint32(o + 12);
          bitDepth = u8[o + 16]; colorType = u8[o + 17]; interlace = u8[o + 20];
        } else if (type === 'PLTE') {
          palette = body.slice();
        } else if (type === 'IDAT') {
          idats.push(body);
        } else if (type === 'IEND') break;
        o += 12 + len;
      }
      if (!width || !height || interlace !== 0 || !idats.length) return null;
      const channels = { 0: 1, 2: 3, 3: 1, 4: 2, 6: 4 }[colorType];
      if (!channels || ![1, 2, 4, 8, 16].includes(bitDepth)) return null;
      let total = 0; idats.forEach(p => total += p.length);
      const comp = new Uint8Array(total);
      let co = 0; idats.forEach(p => { comp.set(p, co); co += p.length; });
      const raw = await zlibInflate(comp);
      const bitsPerPixel = channels * bitDepth;
      const stride = Math.ceil(width * bitsPerPixel / 8);
      const bpp = Math.max(1, bitsPerPixel >> 3);
      if (raw.length < (stride + 1) * height) return null;
      const data = new Uint8Array(stride * height);
      for (let y = 0; y < height; y++) {
        const f = raw[y * (stride + 1)];
        const ro = y * (stride + 1) + 1, d = y * stride, p = d - stride;
        for (let i = 0; i < stride; i++) {
          const x = raw[ro + i];
          const a = i >= bpp ? data[d + i - bpp] : 0;
          const b = y > 0 ? data[p + i] : 0;
          const c = (i >= bpp && y > 0) ? data[p + i - bpp] : 0;
          let v;
          switch (f) {
            case 0: v = x; break;
            case 1: v = x + a; break;
            case 2: v = x + b; break;
            case 3: v = x + ((a + b) >> 1); break;
            case 4: {
              const pa = Math.abs(b - c), pb = Math.abs(a - c), pc = Math.abs(a + b - 2 * c);
              v = x + ((pa <= pb && pa <= pc) ? a : (pb <= pc ? b : c));
              break;
            }
            default: return null;
          }
          data[d + i] = v & 255;
        }
      }
      return { width, height, bitDepth, colorType, channels, data, stride, palette };
    },

    /** Value of channel `ch` of pixel (x,y) normalised to 0..1 (no gamma, no colour management). */
    sample(png, x, y, ch) {
      const { data, stride, bitDepth, channels } = png;
      if (bitDepth === 8) return data[y * stride + x * channels + ch] / 255;
      if (bitDepth === 16) { const i = y * stride + (x * channels + ch) * 2; return ((data[i] << 8) | data[i + 1]) / 65535; }
      const bit = (x * channels + ch) * bitDepth;
      const byte = data[y * stride + (bit >> 3)];
      const shift = 8 - bitDepth - (bit & 7);
      return ((byte >> shift) & ((1 << bitDepth) - 1)) / ((1 << bitDepth) - 1);
    },

    /** Height value 0..1 of a pixel: gray / gray+alpha use the gray channel; RGB(A) uses red (shaded previews); palette uses the palette red. */
    heightAt(png, x, y) {
      if (png.colorType === 3) {
        const idx = Math.round(this.sample(png, x, y, 0) * ((1 << png.bitDepth) - 1));
        return (png.palette ? png.palette[idx * 3] : idx) / 255;
      }
      return this.sample(png, x, y, 0);
    },

    rgbAt(png, x, y, out) {
      if (png.colorType === 3) {
        const idx = Math.round(this.sample(png, x, y, 0) * ((1 << png.bitDepth) - 1));
        const p = png.palette || new Uint8Array(768);
        out[0] = p[idx * 3]; out[1] = p[idx * 3 + 1]; out[2] = p[idx * 3 + 2];
      } else if (png.colorType === 0 || png.colorType === 4) {
        const g = Math.round(this.sample(png, x, y, 0) * 255);
        out[0] = out[1] = out[2] = g;
      } else {
        out[0] = Math.round(this.sample(png, x, y, 0) * 255);
        out[1] = Math.round(this.sample(png, x, y, 1) * 255);
        out[2] = Math.round(this.sample(png, x, y, 2) * 255);
      }
    },

    /**
     * Read a map image for the studio.
     *   kind 'height': returns { width, height, norm: Float32Array (0..1, area-averaged), bitDepth, via }
     *   kind 'biome' : returns { width, height, rgba: Uint8ClampedArray (nearest-neighbour, no blending), via }
     * Aspect ratio is preserved; the longest side is at most maxDim. Falls back to a canvas decode (colour management
     * switched off) only for PNG variants the built-in decoder does not handle.
     */
    async readMapImage(file, kind, maxDim = RASTER_RES) {
      let buf;
      try { buf = await file.arrayBuffer(); } catch (e) { return null; }
      let png = null;
      try { png = await this.decode(buf); } catch (e) { png = null; }
      if (png) {
        const sw = png.width, sh = png.height;
        const k = Math.min(1, maxDim / Math.max(sw, sh));
        const dw = Math.max(1, Math.round(sw * k)), dh = Math.max(1, Math.round(sh * k));
        if (kind === 'height') {
          const norm = new Float32Array(dw * dh);
          for (let dy = 0; dy < dh; dy++) {
            const y0 = Math.floor(dy * sh / dh), y1 = Math.max(y0 + 1, Math.floor((dy + 1) * sh / dh));
            for (let dx = 0; dx < dw; dx++) {
              const x0 = Math.floor(dx * sw / dw), x1 = Math.max(x0 + 1, Math.floor((dx + 1) * sw / dw));
              let sum = 0, n = 0;
              for (let y = y0; y < y1; y++) for (let x = x0; x < x1; x++) { sum += this.heightAt(png, x, y); n++; }
              norm[dy * dw + dx] = sum / n;
            }
          }
          return { width: dw, height: dh, norm, bitDepth: png.bitDepth, via: 'png-decoder' };
        }
        const rgba = new Uint8ClampedArray(dw * dh * 4);
        const px = [0, 0, 0];
        for (let dy = 0; dy < dh; dy++) {
          const y = Math.min(sh - 1, Math.floor((dy + 0.5) * sh / dh));
          for (let dx = 0; dx < dw; dx++) {
            const x = Math.min(sw - 1, Math.floor((dx + 0.5) * sw / dw));
            this.rgbAt(png, x, y, px);
            const o = (dy * dw + dx) * 4;
            rgba[o] = px[0]; rgba[o + 1] = px[1]; rgba[o + 2] = px[2]; rgba[o + 3] = 255;
          }
        }
        return { width: dw, height: dh, rgba, bitDepth: png.bitDepth, via: 'png-decoder' };
      }
      // Canvas fallback (JPEG, interlaced PNG, ...). 8-bit, sRGB conversion disabled.
      if (typeof createImageBitmap !== 'function' || typeof document === 'undefined') return null;
      let bmp;
      try { bmp = await createImageBitmap(new Blob([buf]), { colorSpaceConversion: 'none', premultiplyAlpha: 'none' }); } catch (e) { return null; }
      const k = Math.min(1, maxDim / Math.max(bmp.width, bmp.height));
      const dw = Math.max(1, Math.round(bmp.width * k)), dh = Math.max(1, Math.round(bmp.height * k));
      const cv = document.createElement('canvas');
      cv.width = dw; cv.height = dh;
      const cx = cv.getContext('2d', { willReadFrequently: true });
      cx.imageSmoothingEnabled = kind === 'height';
      cx.drawImage(bmp, 0, 0, dw, dh);
      if (bmp.close) bmp.close();
      const img = cx.getImageData(0, 0, dw, dh);
      if (kind === 'height') {
        const norm = new Float32Array(dw * dh);
        for (let i = 0; i < dw * dh; i++) norm[i] = img.data[i * 4] / 255;
        return { width: dw, height: dh, norm, bitDepth: 8, via: 'canvas' };
      }
      return { width: dw, height: dh, rgba: new Uint8ClampedArray(img.data), bitDepth: 8, via: 'canvas' };
    }
  };

  /** Minimal "stored" ZIP writer so the whole export can be one download. files: [{ name, data: Uint8Array }] */
  function zipStore(files) {
    const enc = new TextEncoder();
    const now = new Date();
    const dosTime = (now.getHours() << 11) | (now.getMinutes() << 5) | (now.getSeconds() >> 1);
    const dosDate = ((now.getFullYear() - 1980) << 9) | ((now.getMonth() + 1) << 5) | now.getDate();
    const chunks = [], central = [];
    let offset = 0;
    for (const f of files) {
      const name = enc.encode(f.name);
      const crc = crc32(f.data);
      const lh = new Uint8Array(30 + name.length);
      const dv = new DataView(lh.buffer);
      dv.setUint32(0, 0x04034b50, true); dv.setUint16(4, 20, true); dv.setUint16(6, 0x0800, true); dv.setUint16(8, 0, true);
      dv.setUint16(10, dosTime, true); dv.setUint16(12, dosDate, true); dv.setUint32(14, crc, true);
      dv.setUint32(18, f.data.length, true); dv.setUint32(22, f.data.length, true); dv.setUint16(26, name.length, true); dv.setUint16(28, 0, true);
      lh.set(name, 30);
      chunks.push(lh, f.data);
      const ch = new Uint8Array(46 + name.length);
      const cv = new DataView(ch.buffer);
      cv.setUint32(0, 0x02014b50, true); cv.setUint16(4, 20, true); cv.setUint16(6, 20, true); cv.setUint16(8, 0x0800, true);
      cv.setUint16(10, 0, true); cv.setUint16(12, dosTime, true); cv.setUint16(14, dosDate, true); cv.setUint32(16, crc, true);
      cv.setUint32(20, f.data.length, true); cv.setUint32(24, f.data.length, true); cv.setUint16(28, name.length, true);
      cv.setUint32(42, offset, true);
      ch.set(name, 46);
      central.push(ch);
      offset += lh.length + f.data.length;
    }
    let cdSize = 0; central.forEach(c => cdSize += c.length);
    const end = new Uint8Array(22);
    const ev = new DataView(end.buffer);
    ev.setUint32(0, 0x06054b50, true); ev.setUint16(8, files.length, true); ev.setUint16(10, files.length, true);
    ev.setUint32(12, cdSize, true); ev.setUint32(16, offset, true);
    const all = [...chunks, ...central, end];
    let total = 0; all.forEach(c => total += c.length);
    const out = new Uint8Array(total);
    let o = 0; all.forEach(c => { out.set(c, o); o += c.length; });
    return out;
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 3C. GameExport: the exact files the game reads. Studio datum (sea = 0) is converted to absolute Y (sea = 30) here.
  // ---------------------------------------------------------------------------------------------------------------
  const num = (v, d) => { const n = Number(v); return Number.isFinite(n) ? Math.round(n * 100) / 100 : d; };
  const absY = (studioY) => num(Number(studioY) + SEA_Y, SEA_Y);
  const lakeRange = (v, d, lo, hi) => { const n = Number(v); return Math.min(hi, Math.max(lo, Number.isFinite(n) && v !== null && v !== '' ? n : d)); };
  const clampAbs = (v) => Math.max(50, Math.min(600, v));

  function sampleRouteY(x, z, state) {
    return TerrainGenerator.sampleElevation(x, z, state);
  }

  // ---- defaults / shapes of the sub-studio modules: identical to what each studio's own Export button writes (C# field names) ----
  const OCEAN_DEFAULTS = {
    CurrentsEnabled: true, MaxCurrentSpeed: 1.25, TidePeriodSeconds: 1200, TideAmplitude: 0.35, CoastalStrength: 0.65,
    SwimmerDriftFactor: 0.25, ShipDriftFactor: 0.85, VisualDriftLines: true,
    WeatherCurrentsEnabled: true, StormSurgeMultiplier: 1.6,
    FlotsamEnabled: true, FlotsamDensity: 0.5,
    RemoveAshlands: false, RemoveDeepNorth: false,
    AshlandsWaterEnabled: true, BoilingDamageSwimmers: true, BoilingDamageShips: true, BoilingOceanDistanceOffset: 0,
    DeepNorthPolarEnabled: true, DeepNorthWaveCalmFactor: 0.85, DeepNorthPackIceEnabled: true, DeepNorthIceDensity: 0.60,
    DeepNorthIceDriftSpeed: 0.20, DeepNorthIceHullDamage: true, DeepNorthIceDamageMultiplier: 1.5,
    DeepNorthHypothermiaEnabled: true, DeepNorthHypothermiaRate: 2.0
  };
  const VEG_DEFAULTS = {
    DeduplicationEnabled: true, GlobalDensityMultiplier: 1.0, TreeScaleVariance: 1.0, TreelineAltitude: 180.0, EnableTreelineFade: false,
    MeadowsMultiplier: 1.0, BlackForestMultiplier: 1.0, SwampMultiplier: 1.0, MountainMultiplier: 1.0, PlainsMultiplier: 1.0,
    MistlandsMultiplier: 1.0, AshlandsMultiplier: 1.0, DeepNorthMultiplier: 1.0
  };
  const SPAWN_DEFAULTS = {
    enableEcology: true, globalSpawnMultiplier: 1.0, liftPeakAltitude: true, peakMaxAltitude: 4000, peakMaxTilt: 65, peakStartAltitude: 100,
    enableSanctuary: true, sanctuaryRadius: 500, enableApexWilderness: true, apexWildernessRadius: 5000, apexStarBonus: 0.25
  };
  /** Keep only the known keys, each with the right type (otherwise the default). */
  // ---- rivers.json (WATER-DESIGN 4.1): one river or stream = { id, name, kind, source, mouth, enabled?, depth?, clear?, points: [{ x, z, width?, bedY? }] }.
  //      The project keeps this shape with SEA-RELATIVE bedY; GameExport adds +30, the importer subtracts 30 (CONTRACT section 2).
  const RIVER_SETTING_KEYS = ['RiverDepth', 'RiverWidth', 'StreamWidth', 'RiverBankRun', 'StreamBankRun', 'StreamDepth', 'FallSlope', 'MaxCut', 'ClearBeds', 'BedShore', 'MapRivers'];
  /** A river point in any shape (object, or the compact array [x, z, width, bedY] with null gaps) as [x, z, width|null, bedY|null] (NaN-free for x / z or NaN). */
  function riverPointArr(pt) {
    const fin = (v) => (typeof v === 'number' && Number.isFinite(v)) ? v : null;
    if (Array.isArray(pt)) return [fin(pt[0]) ?? NaN, fin(pt[1]) ?? NaN, fin(pt[2]), fin(pt[3])];
    if (!pt || typeof pt !== 'object') return [NaN, NaN, null, null];
    const g = (k) => { for (const key of Object.keys(pt)) if (key.toLowerCase() === k) return pt[key]; return undefined; };
    return [fin(g('x')) ?? NaN, fin(g('z')) ?? NaN, fin(g('width')), fin(g('bedy'))];
  }
  const RIVER_COMMIT_MS = 500;      // a river change that is never saved reaches the backdrop key after it has been still this long
  /** A number that changes with everything about the rivers that changes the ground (settings, order, kind, depth, every point incl. width / bedY). */
  function riverShapeHash(R) {
    let h = 29;
    const mix = (v) => { h = (Math.imul(h, 31) + (Math.round(Number(v) * 10) | 0)) | 0; };
    const rs = R.Settings || {};
    for (const k of RIVER_SETTING_KEYS) { const v = rs[k]; mix(typeof v === 'boolean' ? (v ? 1 : 2) : v); }
    R.Rivers.forEach(r => {
      mix(r.enabled === false ? 0 : 1); mix(r.kind === 'stream' ? 1 : 2); mix(r.depth); mix(String(r.id || '').length);
      const pts = Array.isArray(r.points) ? r.points : [];
      mix(pts.length);
      pts.forEach(pt => { const a = riverPointArr(pt); mix(a[0]); mix(a[1]); mix(a[2]); mix(a[3]); });
    });
    return h;
  }
  /** Case-insensitive member read (rivers.json keys are case-insensitive on read; writers use exactly the case shown, once). */
  function ciGet(o, name) {
    if (!o || typeof o !== 'object') return undefined;
    const ln = name.toLowerCase();
    for (const k of Object.keys(o)) if (k.toLowerCase() === ln) return o[k];
    return undefined;
  }
  /** One river / stream in the file shape. dBed: added to bedY (+30 on export, -30 on import). null when it has fewer than two usable points. */
  function riverToFile(r, dBed) {
    if (!r || typeof r !== 'object') return null;
    const arr = Array.isArray(ciGet(r, 'points')) ? ciGet(r, 'points') : [];
    const pts = [];
    for (const raw of arr) {
      const a = riverPointArr(raw);
      if (!Number.isFinite(a[0]) || !Number.isFinite(a[1])) continue;
      const o = { x: num(a[0], 0), z: num(a[1], 0) };
      if (a[2] !== null) o.width = num(a[2], 0);
      if (a[3] !== null) o.bedY = num(a[3] + dBed, 0);
      pts.push(o);
    }
    if (pts.length < 2) return null;
    const idv = ciGet(r, 'id'), namev = ciGet(r, 'name');
    const id = (typeof idv === 'string' || typeof idv === 'number') ? String(idv) : '';
    if (!id) return null;
    const out = { id };
    if (typeof namev === 'string' && namev.trim()) out.name = namev;
    out.kind = String(ciGet(r, 'kind') || 'river').toLowerCase() === 'stream' ? 'stream' : 'river';
    const link = (v) => (typeof v === 'string' && v.trim()) ? v.trim() : null;
    out.source = link(ciGet(r, 'source'));
    out.mouth = link(ciGet(r, 'mouth'));
    if (ciGet(r, 'enabled') === false) out.enabled = false;
    const dep = ciGet(r, 'depth'), clr = ciGet(r, 'clear');
    if (typeof dep === 'number' && Number.isFinite(dep)) out.depth = num(dep, 0);
    if (typeof clr === 'number' && Number.isFinite(clr)) out.clear = num(clr, 0);
    out.points = pts;
    return out;
  }
  function riverSettingsToFile(S) {
    const out = {};
    if (!S || typeof S !== 'object') return out;
    for (const k of RIVER_SETTING_KEYS) {
      const v = ciGet(S, k);
      if (typeof v === 'boolean') out[k] = v;
      else if (typeof v === 'number' && Number.isFinite(v)) out[k] = v;
    }
    return out;
  }

  /** Does a legend (altbiomemap.txt text) name this colour (hex RRGGBB)? Comments and point lines are skipped; RRGGBB, #RRGGBB and r,g,b are read. */
  function legendNamesColour(text, hex) {
    if (typeof text !== 'string') return false;
    const want = String(hex).replace('#', '').toUpperCase();
    for (const raw of text.split(/\r?\n/)) {
      if (/^\s*#/.test(raw)) continue;
      const line = raw.replace(/\s+#(?![0-9a-fA-F]{6}\b).*$/, '');
      const m = /^[^:]*:\s*(.+?)\s*$/.exec(line);
      if (!m) continue;
      const rhs = m[1];
      if (/^(at\b|@)/i.test(rhs)) continue;
      const h = /^#?([0-9a-fA-F]{6})$/.exec(rhs);
      if (h && h[1].toUpperCase() === want) return true;
      const t = /^(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})$/.exec(rhs);
      if (t && [t[1], t[2], t[3]].map(v => (+v).toString(16).padStart(2, '0')).join('').toUpperCase() === want) return true;
    }
    return false;
  }
  /** The legend that goes with a merged overlay: the imported text plus a `Name: RRGGBB` line for every alt colour painted here that it does not name. null stays null. */
  function mergeAltLegend(legend, plantedIds) {
    if (legend == null) return null;                    // no custom legend: the game's default legend already names every palette colour
    const add = [];
    for (const id of plantedIds) {
      const a = WorldPalette.getAlt ? WorldPalette.getAlt(id) : null;
      if (a && !legendNamesColour(legend, a.hex)) add.push(a.name + ': ' + a.hex);
    }
    return add.length ? legend.replace(/\s*$/, '\n') + add.join('\n') + '\n' : legend;
  }

  function pickKnown(src, defaults) {
    const out = {};
    Object.keys(defaults).forEach(k => {
      const v = src ? src[k] : undefined;
      out[k] = (typeof v === typeof defaults[k] && (typeof v !== 'number' || Number.isFinite(v))) ? v : defaults[k];
    });
    return out;
  }
  const DEMO_NAMES = {
    mountains: ['Dragonspine Mountains'], lakes: ['Mistveil Tarn', 'Gryphon Caldera'], routes: ["Royal King's Highway"], towns: ['Valgard Frontier'],
    layers: ['Valgard Citadel Plateau'],
    pins: ['Sacrificial Stones Hub', 'North Ridge Beacon', 'Alpine Pass Cairn', 'West Coast Headland'],
    seeds: ['Eikthyr Altar', 'The Elder Altar', 'Bonemass Altar', 'Moder Altar', 'Yagluth Altar', 'The Queen Altar', 'Fader Altar',
            'Burial Chambers #1', 'Sunken Crypt #1', 'Frost Cave Summit', 'Trader Haldor Camp'],
    oceans: ['Boreal Gulf Stream', 'Ashland Thermal Current'],
    weather: ['Northern Polar Jet Stream', 'Midland Storm Track', 'Ashlands Thermal Gale', 'North Sea Tempest', 'Mistlands Gale Front', 'Polar Blizzard Cell'],
    spawns: ['Origin Safe Sanctuary', 'Dragonspine Apex Hunt', 'Ashland Vanguard Lair'],
    flora: ['Elderwood Sacred Grove', 'Valgard Meadow Clearing', 'Mistveil Ancient Canopy']
  };
  const STREAM_COLORS = ['#00e5ff', '#38bdf8', '#2dd4bf', '#a78bfa', '#f472b6', '#fbbf24'];
  const REAL_ENV_NAMES = new Set(['', 'Clear', 'Misty', 'DeepForest Mist', 'Heath clear', 'LightRain', 'Rain', 'ThunderStorm', 'SwampRain', 'Snow', 'SnowStorm',
    'Twilight_Clear', 'Twilight_Snow', 'Twilight_SnowStorm', 'Ashlands_ashrain', 'Ashlands_CinderRain', 'Ashlands_storm', 'Ashlands_misty',
    'Ashlands_meteorshower', 'Ashlands_SeaStorm', 'Mistlands_clear', 'Mistlands_rain', 'Mistlands_thunder']);
  const spawnHubSig = zs => JSON.stringify((zs || []).map(z => [z.name, z.x, z.z, z.radius, z.type, z.levelBonus]));
  const floraHubSig = zs => JSON.stringify((zs || []).map(z => [z.name, z.x, z.z, z.radius, z.type, z.densityMult]));
  const spawnCategory = c => ['sanctuary', 'peaks', 'apex'].includes(c) ? c : 'apex';     // the game knows three zone types; the hub's boss_lair is apex
  function studioSpawnZone(z) {
    return {
      name: z.name || 'Spawn Zone', x: num(z.x, 0), z: num(z.z, 0), radius: num(z.radius || 500, 500),
      color: z.color || (z.type === 'sanctuary' ? '#22dd77' : z.type === 'apex' ? '#ff3355' : '#ff8833'),
      category: spawnCategory(z.category || z.type),
      starBonus: z.starBonus != null ? num(z.starBonus, 25) : (z.levelBonus != null ? num(z.levelBonus * 20, 25) : 25)
    };
  }
  function studioFloraZone(z) {
    return {
      name: z.name || 'Flora Zone', x: num(z.x, 0), z: num(z.z, 0), radius: num(z.radius || 500, 500), color: z.color || '#2ecc71',
      category: z.category || z.type || 'oak', density: num(z.density || z.densityMult || 1.5, 1.5)
    };
  }

  /**
   * Are route / town / pin heights sampled from the studio terrain? Yes when a terrain raster is loaded, or when the caller says the maps
   * travel with the export (opts.sampleTerrain = true: the game will then use exactly this terrain). Otherwise the heights are written
   * as 0 and the game snaps them to its own terrain (the preview is not Valheim's noise).
   */
  function terrainIsGameTerrain(opts) {
    if (opts && opts.sampleTerrain !== undefined) return !!opts.sampleTerrain;
    return !!(TerrainGenerator.importedMaps && TerrainGenerator.importedMaps.hasHeight);
  }

  const GameExport = {
    SEA_Y,

    mountains(proj) {
      const ranges = (proj && proj.mountains && proj.mountains.ranges) || [];
      return {
        ranges: ranges.filter(r => r && (r.nodes || r.points || []).length > 0).map(r => ({
          name: r.name || 'Mountain Range',
          enabled: r.enabled !== false,
          width: num(r.width, 600),
          maxHeight: clampAbs(num(Number(r.maxHeight) + SEA_Y, 280)),
          sharpness: num(r.sharpness, 1.2),
          jaggedness: num(r.jaggedness, 0.2),
          nodes: (r.nodes || r.points || []).map(n => ({
            x: num(n.x, 0), z: num(n.z, 0),
            height: clampAbs(num(Number(Number.isFinite(Number(n.height)) ? n.height : r.maxHeight) + SEA_Y, 280))
          }))
        }))
      };
    },

    lakes(proj) {
      const L = (proj && proj.lakes) || {};
      const out = {
        FastMergeEnabled: L.FastMergeEnabled !== false,
        ElevatedLakesEnabled: L.ElevatedLakesEnabled !== false,
        RiversAndWaterfallsEnabled: L.RiversAndWaterfallsEnabled !== false,
        LakeDrainageEnabled: L.LakeDrainageEnabled !== false,
        DrainageTimeScale: num(L.DrainageTimeScale, 1.0),
        RefillPerHour: num(L.RefillPerHour, 0.5),
        // the game's newer lakes.json keys (defaults and ranges as lake_builder.html buildLakesExport writes them)
        LakeBodies: L.LakeBodies === 'disc' ? 'disc' : 'basin',
        DepthScale: lakeRange(L.DepthScale, 0.5, 0, 3),
        LakeBedClearing: L.LakeBedClearing !== false,
        LakeBedShore: lakeRange(L.LakeBedShore, 2, 0, 10),
        AutoStreams: L.AutoStreams === true,
        AutoStreamWidth: lakeRange(L.AutoStreamWidth, 4, 1, 30),
        AutoStreamDepth: lakeRange(L.AutoStreamDepth, 0.6, 0.2, 3),
        AutoStreamMaxLength: lakeRange(L.AutoStreamMaxLength, 3000, 50, 10000),
        Lakes: []
      };
      (L.Lakes || []).forEach(lk => {
        if (!lk) return;
        const level = absY(lk.WaterLevel ?? lk.WaterSurfaceElevation ?? 85);
        const c = lk.Center || { x: lk.x || 0, z: lk.z || 0 };
        const outlets = Array.isArray(lk.OutletPoints) ? lk.OutletPoints.map(p => ({ x: num(p.x, 0), y: num(level - 2, 30), z: num(p.z, 0) })) : [];
        const o = {
          Id: lk.Id || ('lake_' + out.Lakes.length),
          Name: lk.Name || 'Lake',
          Center: { x: num(c.x, 0), y: level, z: num(c.z, 0) },
          WaterLevel: level,
          Radius: num(lk.Radius, 60),
          BedDepth: num(lk.BedDepth ?? lk.MaxBasinDepth, 12),
          CurrentLevel: level,
          HasRiverOutlet: lk.HasRiverOutlet !== false,
          HasWaterfall: lk.HasWaterfall !== false,
          CarveBasin: lk.CarveBasin === true,
          Excavated: false      // the game's runtime state (an admin's Excavate dug the bowl into one world), never a template value: a new world has no dug bowl
        };
        { const wl = Number(lk.WaterLevel ?? lk.WaterSurfaceElevation ?? 85), cur = Number(lk.CurrentLevel ?? wl);
          if (cur < wl - 0.0005 && cur > 0) o.CurrentLevel = Math.round((cur + SEA_Y) * 100) / 100; }      // a drained lake keeps its level
        if (outlets.length) { o.OutletPos = outlets[0]; o.OutletPoints = outlets; }
        const op = lk.OutletPos;
        if (op && Number.isFinite(Number(op.x)) && Number.isFinite(Number(op.z))) o.OutletPos = { x: Number(op.x), y: Number.isFinite(Number(op.y)) ? Number(op.y) : level, z: Number(op.z) };      // as the lake builder keeps it (game Y)
        const bx = lk.Box;
        if (bx && [bx.MinX, bx.MinZ, bx.MaxX, bx.MaxZ].every(v => Number.isFinite(Number(v)))) o.Box = { MinX: Math.min(+bx.MinX, +bx.MaxX), MinZ: Math.min(+bx.MinZ, +bx.MaxZ), MaxX: Math.max(+bx.MinX, +bx.MaxX), MaxZ: Math.max(+bx.MinZ, +bx.MaxZ) };
        const ct = lk.Cut;      // written by the game when a trench drains the lake: carried verbatim, Floor stays absolute game Y (no +30 / -30)
        if (ct && typeof ct === 'object' && [ct.X, ct.Z, ct.Floor, ct.Width].every(v => Number.isFinite(Number(v)))) o.Cut = { X: Number(ct.X), Z: Number(ct.Z), Floor: Number(ct.Floor), Width: Number(ct.Width) };
        out.Lakes.push(o);
      });
      return out;
    },

    /**
     * Routes. With a terrain raster loaded the preview terrain is the game's base terrain, so waypoint heights are
     * sampled from it (densified to ~120 m, lightly smoothed). Without one, y is written as 0 and the game snaps
     * every waypoint to the real terrain at load.
     */
    routes(proj, state, opts) {
      const st = state || State.get();
      const R = (proj && proj.routes) || {};
      const haveTerrain = terrainIsGameTerrain(opts);
      const out = { AutoCarveOnLoad: !!R.AutoCarveOnLoad, Routes: [] };
      const worldRoads = !!roadsLib();       // routes that carry World: true are roads.json's (built into world generation), the others stay routes.json's
      (R.Routes || []).forEach(rt => {
        if (!rt) return;
        if (worldRoads && rt.World === true) return;
        const wps = (rt.Waypoints || []).map(xzOf);
        let pts = [];
        if (wps.length >= 2 && haveTerrain) {
          const step = 120;
          for (let i = 0; i < wps.length - 1; i++) {
            const [ax, az] = wps[i], [bx, bz] = wps[i + 1];
            const n = Math.max(1, Math.ceil(Math.hypot(bx - ax, bz - az) / step));
            for (let k = 0; k < n; k++) pts.push([ax + (bx - ax) * k / n, az + (bz - az) * k / n]);
          }
          pts.push(wps[wps.length - 1]);
          let ys = pts.map(p => sampleRouteY(p[0], p[1], st));
          for (let pass = 0; pass < 2; pass++) {      // 3-tap smoothing keeps the road from following every bump
            const c = ys.slice();
            for (let i = 1; i < ys.length - 1; i++) ys[i] = (c[i - 1] + c[i] * 2 + c[i + 1]) / 4;
          }
          pts = pts.map((p, i) => ({ x: num(p[0], 0), y: num(Math.max(SEA_Y + 1, ys[i] + SEA_Y), SEA_Y + 1), z: num(p[1], 0) }));
        } else {
          pts = wps.map(p => ({ x: num(p[0], 0), y: 0, z: num(p[1], 0) }));
        }
        if (pts.length < 2) return;
        out.Routes.push({
          Id: rt.Id || ('route_' + out.Routes.length),
          Name: rt.Name || rt.RouteName || 'Route',
          Style: Number.isFinite(Number(rt.Style)) ? Number(rt.Style) : 1,
          Width: num(rt.Width, 4),
          MaxGrade: num(rt.MaxGrade, 0.2),
          AutoBridges: rt.AutoBridges !== false,
          Enabled: rt.Enabled !== false,
          ColorHex: rt.ColorHex || '#fbbf24',
          StartPointName: rt.StartPointName || 'Start',
          StartPoint: Object.assign({}, pts[0]),
          EndPointName: rt.EndPointName || 'End',
          EndPoint: Object.assign({}, pts[pts.length - 1]),
          Waypoints: pts
        });
      });
      return out;
    },

    towns(proj, state, opts) {
      const st = state || State.get();
      const haveTerrain = terrainIsGameTerrain(opts);
      const towns = ((proj && proj.towns && proj.towns.Towns) || []).filter(Boolean).map(tw => {
        const c = tw.Center || { x: tw.x || 0, y: 0, z: tw.z || 0 };
        // Same rule as routes: with a terrain raster the preview IS the game's terrain, so sample it; without one the stored y is only
        // a preview guess (the procedural preview is not Valheim's noise), so write 0 = "use the terrain height" and let the game snap.
        const y = haveTerrain ? Math.max(SEA_Y + 1, TerrainGenerator.sampleElevation(c.x, c.z, st) + SEA_Y) : 0;
        return {
          Name: tw.TownName || tw.Name || 'Town',
          Center: { x: num(c.x, 0), y: num(y, SEA_Y), z: num(c.z, 0) },
          Radius: num(tw.Radius, 60),
          SpawnNPCs: tw.SpawnNPCs !== false,
          IsHostileStronghold: !!tw.IsHostileStronghold,
          IsLiberated: tw.IsLiberated !== undefined ? !!tw.IsLiberated : !tw.IsHostileStronghold,
          StrongholdFaction: tw.StrongholdFaction || 'Greydwarf'
        };
      });
      return { towns };
    },

    locations(proj, state, opts) {
      const L = (proj && proj.locations) || {};
      const st = state || State.get();
      const haveTerrain = terrainIsGameTerrain(opts);
      // configVersion 2 tells the game this file was written by a release that has the flag (0.11.0 on; files without it are
      // treated as files from BetterWorlds 1.1.0 or earlier, whose "placement filter ON" was a default, not a choice, and are
      // ignored for that flag). The game keys on this number, never on the product version.
      const out = { configVersion: 2 };
      ['maxFootprintSlopeDelta', 'enableWaterClearanceFilter', 'waterClearanceMargin',
       'enableMountainSafety', 'maxMountainLocationAltitude', 'enableCairnWaymarking', 'enableCustomLocationSeeding'].forEach(k => {
        if (L[k] !== undefined) out[k] = L[k];
      });
      // quantityScale (A3.5, Placement): "area" (default) | "vanilla" | a number 0.1..100. Written only when the project holds a value (the Locations
      // studio sets it); strings for the two words, a number for a number, a numeric string becomes the number, anything else "area" (as the game reads it).
      if (L.quantityScale !== undefined && L.quantityScale !== null) {
        const q = L.quantityScale;
        if (typeof q === 'number' && Number.isFinite(q)) out.quantityScale = Math.min(100, Math.max(0.1, q));
        else if (typeof q === 'string' && /^(area|vanilla)$/i.test(q.trim())) out.quantityScale = q.trim().toLowerCase();
        else if (typeof q === 'string' && q.trim() !== '' && Number.isFinite(Number(q))) out.quantityScale = Math.min(100, Math.max(0.1, Number(q)));
        else out.quantityScale = 'area';
      }
      // Default-location handling (MAPS-DESIGN, Maps): three optional members, written only when the project holds them (absent skipDefaultLocations: heightmap.cfg's
      // Skip Default Locations decides). Load from Game keeps them (the locations branch of importGameJson copies every member).
      if (typeof L.skipDefaultLocations === 'boolean') out.skipDefaultLocations = L.skipDefaultLocations;
      if (Array.isArray(L.keepDefaultLocations)) out.keepDefaultLocations = L.keepDefaultLocations.filter(v => typeof v === 'string' && v.trim() !== '').map(v => v.trim().slice(0, 128)).slice(0, 512);
      if (L.defaultLocationQuantities && typeof L.defaultLocationQuantities === 'object' && !Array.isArray(L.defaultLocationQuantities)) {
        const dq = {};
        Object.keys(L.defaultLocationQuantities).forEach(k => {
          const n = Math.round(Number(L.defaultLocationQuantities[k]));
          if (k.trim() !== '' && Number.isFinite(n) && n >= 1) dq[k.trim().slice(0, 128)] = Math.min(1000000, n);
        });
        out.defaultLocationQuantities = dq;
      }
      // The placement filter is opt-in: it is on only when the user switched it on in the Locations studio (which records that choice).
      out.enableStabilityFilter = L._stabilityUserSet === true && L.enableStabilityFilter === true;
      // Pins: the Locations studio stores {name, wx, wz, position:{x,y,z}}; the hub stores {name, x, y, z}. Accept both.
      const pinXZ = (c) => [num(c.x ?? c.wx ?? (c.position && c.position.x), 0), num(c.z ?? c.wz ?? (c.position && c.position.z), 0)];
      out.cairnWaymarkers = (L.cairnWaymarkers || []).filter(Boolean).map(c => {
        const [px, pz] = pinXZ(c);
        return {
          // y: 0 = "use the terrain height" (the pin is a local minimap marker). The stored y is a placeholder, never a real height.
          name: c.name || 'Cairn', x: px,
          y: haveTerrain ? Math.max(SEA_Y + 1, num(TerrainGenerator.sampleElevation(px, pz, st) + SEA_Y, SEA_Y + 1)) : 0,
          z: pz, hasBeaconLight: c.hasBeaconLight !== false
        };
      });
      // canonical CustomLocationSeed fields only (the studio keeps extra preview fields in the project that C# has no member for)
      out.customLocations = (L.customLocations || []).filter(c => c && c.prefabName).map(c => ({
        prefabName: String(c.prefabName), name: c.name || String(c.prefabName), category: c.category || 'dungeon',
        x: num(c.x ?? c.wx, 0), y: num(c.y, 0), z: num(c.z ?? c.wz, 0), rotation: num(c.rotation, 0), forcePlacement: c.forcePlacement !== false
      }));
      return out;
    },

    layers(proj) {
      const layers = ((proj && proj.layers && proj.layers.Layers) || []).filter(Boolean).map(l => {
        const t = layerTypeInt(l);
        const ev = Number(l.ElevationValue ?? l.TargetElevation ?? 35);
        const poly = l.PolygonPoints || l.Vertices || l.Polygon || [];
        const o = {
          Id: l.Id || ('layer_' + Math.random().toString(36).slice(2, 8)),
          Name: l.Name || 'Layer',
          Type: t,
          IsEnabled: l.IsEnabled !== false,
          IsBaked: false,          // the game bakes it when the player presses Bake (the studio's "baked" only means "shown in the preview")
          Opacity: Number.isFinite(Number(l.Opacity)) ? Number(l.Opacity) : 1.0,
          ElevationValue: absY(ev),
          FeatherWidth: num(l.FeatherWidth, 8),
          PolygonPoints: poly.map(p => ({ x: num(xzOf(p)[0], 0), y: absY(ev), z: num(xzOf(p)[1], 0) }))
        };
        if (Number.isFinite(Number(l.PaintType))) o.PaintType = Number(l.PaintType);
        return o;
      });
      return { Layers: layers };
    },

    /**
     * heightmap.cfg using exactly the keys HeightmapImageSampler.TryLoadConfig reads, then (section 4H) Better Continents' terrain and forest keys that differ
     * from what a missing key means, the start position, and the lines of a loaded world's cfg the Studio has no control for (kept unchanged).
     */
    heightmapCfg(info, state, proj) {
      const f = (v) => String(+Number(v).toPrecision(9));
      const lines = [
        '## BetterWorlds studio export (v' + VERSION + ')',
        '## heightmap.png covers the FULL square 2*(World Size + Edge Size); top row = north.',
        '## Y(metres, absolute) = 30 + (value/max * Heightmap Amount - 0.30) * 200 + (1 - 2 * Sea Level Adjustment) * 200',
        '[World]',
        'World Size = ' + Math.round(info.worldSize),
        'Edge Size = ' + Math.round(info.edgeSize),
        'Heightmap Amount = ' + f(info.A),
        'Sea Level Adjustment = ' + f(info.SLA)
      ];
      const bc = state ? bcKeysCfgLines(state.bcKeys) : [];
      if (bc.length) lines.push('## Better Continents 10 keys (written only when they differ from the default; the terrain keys apply to worlds created by BetterWorlds 0.11.2 or later)', ...bc);
      const sp = startPositionCfgLines(proj || (state ? ProjectStore.get() : null));
      if (sp.length) lines.push('## start position: Start Position Y is the world\'s z', ...sp);
      const kept = (state && Array.isArray(state.cfgPassthrough)) ? state.cfgPassthrough.filter(q => !CFG_MODELED_KEYS.has(q.key.toLowerCase().replace(/\s+/g, ' '))) : [];
      if (kept.length) lines.push('## kept from the loaded world\'s heightmap.cfg', ...kept.map(q => q.key + ' = ' + q.value));
      lines.push('');
      return lines.join('\n');
    },

    /**
     * Encode the studio terrain as the game's heightmap. The encoding range is taken from the real min/max so nothing
     * is clipped; the matching Heightmap Amount / Sea Level Adjustment are written to heightmap.cfg.
     * opts: { resolution = 2048, bits = 16, onProgress }
     */
    async heightmap(state, opts = {}) {
      const res = opts.resolution || 2048;
      const bits = opts.bits === 8 ? 8 : 16;
      const grid = await TerrainGenerator.exportElevationGrid(state, res, opts.onProgress);
      let lo = Math.floor(grid.min) - 1, hi = Math.ceil(grid.max) + 1;
      let span = Math.max(hi - lo, 20);
      // A terrain that was imported (or loaded from the game) keeps ITS range as long as everything still fits in it: re-exporting an
      // unchanged map then reproduces the same 16-bit values and the same heightmap.cfg (export -> load -> export is lossless).
      const m = TerrainGenerator.importedMaps;
      if (m && m.hasHeight && Number.isFinite(state.heightmapAmount) && state.heightmapAmount > 0) {
        const span0 = state.heightmapAmount * 200, lo0 = -(state.seaLevel || 0) - 60;
        if (grid.min >= lo0 - 1e-6 && grid.max <= lo0 + span0 + 1e-6) { lo = lo0; span = span0; }
      }
      const A = span / 200;
      const o = 60 + lo;                          // (1 - 2*SLA) * 200
      const SLA = (1 - o / 200) / 2;
      // Heightmap Alpha (section 4H): 16-bit grey + alpha, opaque where the heightmap decides, transparent where the game's own terrain shows (the game-terrain layer)
      const alpha = bcKeysOf(state).heightmapAlpha;
      const game = alpha && TerrainGenerator.bcLayerContent('game') ? TerrainGenerator.bcLayerGrid('game', state, res) : null;
      const wide = bits === 16 || alpha;
      const maxV = wide ? 65535 : 255;
      const vals = wide ? new Uint16Array(res * res * (alpha ? 2 : 1)) : new Uint8Array(res * res);
      for (let i = 0; i < res * res; i++) {
        let n = (grid.elev[i] - lo) / span;
        n = n < 0 ? 0 : (n > 1 ? 1 : n);
        if (alpha) { vals[2 * i] = Math.round(n * maxV); vals[2 * i + 1] = game ? Math.round((1 - Math.max(0, Math.min(1, game[i]))) * 65535) : 65535; }
        else vals[i] = Math.round(n * maxV);
      }
      const png = await PngCodec.encode(res, res, vals, alpha ? 'graya16' : (bits === 16 ? 'gray16' : 'gray8'));
      const info = { worldSize: grid.R, edgeSize: grid.edge, A, SLA, lo, span, min: grid.min, max: grid.max, bits: wide ? 16 : 8, resolution: res, alpha };
      return { png, cfg: this.heightmapCfg(info, state), info };
    },

    async biomemap(state, opts = {}) {
      return (await this.biomeMaps(state, opts)).biomemap;
    },

    /**
     * biomemap.png in the (a)-form (alt colours written: a pixel in one of the 32 alt colours is its parent's base biome AND an alt biome to plant) plus the
     * alt-biome overlay when the project has one. Returns { biomemap, altbiomemap, altlegend, altNote, planted }:
     *  - altbiomemap (PNG bytes, black = unplanted) is written only for what biomemap.png cannot say: a multi-biome alt (Mushroom, Lantern, Bones, Menhir) painted
     *    here, or an overlay imported from the game. An imported overlay that nothing was painted over goes back byte for byte with its own legend.
     *  - altlegend (text | null): null = the game's default legend (never written behind the user's back); an imported legend is passed through, and a line is
     *    appended for every alt colour painted here that it does not name.
     */
    async biomeMaps(state, opts = {}) {
      const res = opts.resolution || 2048;
      const g = await TerrainGenerator.exportBiomeGrid(state, res, opts.onProgress, {});
      const biomemap = await PngCodec.encode(res, res, g.rgb, 'rgb8');
      const out = { biomemap, altbiomemap: null, altlegend: null, altNote: null, planted: g.alt ? [...g.alt.planted] : [], names: null, namesNote: null };
      // biomemap_names.json (contract 0.11.2 format 3): only when the map paints Expand World Data biomes; names exactly as in expand_biomes*.yaml
      if (g.ewdUsed && g.ewdUsed.size) {
        const lib = ewdLibrary(), sync = TerrainGenerator._ewdSync;
        const used = [...g.ewdUsed].map(id => sync && sync.swatches.get(id)).filter(Boolean).map(sw => ({ rgb: [sw.gplRgb.r, sw.gplRgb.g, sw.gplRgb.b], name: sw.ewd.name, missing: sw.ewd.missing }));
        out.names = lib ? lib.legendJson(used) : { version: 1, biomes: used.map(u => ({ rgb: u.rgb, name: u.name })) };
        const miss = used.filter(u => u.missing).map(u => u.name);
        if (miss.length) out.namesNote = 'biomemap_names.json names ' + miss.join(', ') + ', which the loaded Expand World Data files do not have: the game reads ' + (miss.length === 1 ? 'it' : 'them') + ' as no opinion unless its EWD knows the name.';
      }
      const L = TerrainGenerator.altLayer;
      if (L && L.undecoded) {
        out.altbiomemap = L.png; out.altlegend = L.legend;
        if (out.planted.length) out.altNote = 'The altbiomemap.png of this world could not be decoded here, so it is sent as it came; the multi-biome alt strokes painted here (' + out.planted.length + ') are not in it.';
      } else if (g.alt) {
        if (L && !g.alt.strokeOverLayer) { out.altbiomemap = L.png; out.altlegend = L.legend; }
        else {
          out.altbiomemap = await PngCodec.encode(res, res, g.alt.rgb, 'rgb8');
          out.altlegend = mergeAltLegend(L ? L.legend : null, g.alt.planted);
          if (L) out.altNote = 'altbiomemap.png was re-sampled at ' + res + ' x ' + res + ' to include what you painted over it.';
        }
      }
      return out;
    },

    /**
     * heatmap.png / coldmap.png / lavamap.png for every map the project writes (section 4F): { files: [{ name, data }], cfgLines: ['Heatmap Scale = 10', ...], notes }.
     * An imported map that nothing here changed goes back byte for byte; anything else is computed at `resolution` over the project's square (16-bit grey).
     */
    async hazardMaps(state, opts = {}) {
      const res = opts.resolution || 2048;
      const proj = ProjectStore.get(), o = hazardOptions(proj), pf = polarFlags(proj, state);
      const out = { files: [], cfgLines: [], notes: [], kinds: [] };
      for (const kind of HAZARD_KINDS) {
        if (!TerrainGenerator.hazardContent(kind, proj)) continue;
        const L = TerrainGenerator.hazardLayers()[kind];
        const sameSquare = L && Math.round(L.worldSize) === Math.round(state.worldSize) && Math.round(L.edgeSize) === Math.round(state.edgeSize || 0);
        let bytes;
        if (L && sameSquare && !TerrainGenerator.hazardTouched(kind, proj)) bytes = L.png;
        else {
          const g = TerrainGenerator.hazardGrid(kind, state, res);
          const op = g.opinion && g.opinion.some(a => !a) ? g.opinion : null;      // the lava map: transparent where the game keeps its own lava
          const vals = new Uint16Array(res * res * (op ? 2 : 1));
          for (let i = 0; i < res * res; i++) {
            const v = Math.round(Math.max(0, Math.min(1, g[i])) * 65535);
            if (op) { vals[2 * i] = op[i] ? v : 0; vals[2 * i + 1] = op[i] ? 65535 : 0; } else vals[i] = v;
          }
          bytes = await PngCodec.encode(res, res, vals, op ? 'graya16' : 'gray16');
          if (L) out.notes.push(HAZARD_FILE[kind] + ' was re-sampled at ' + res + ' x ' + res + ' to include what changed here.');
        }
        out.files.push({ name: HAZARD_FILE[kind], data: bytes });
        out.kinds.push(kind);
        if (HAZARD_SCALE_KEY[kind]) out.cfgLines.push(HAZARD_SCALE_KEY[kind] + ' = ' + String(kind === 'heat' ? o.heatScale : o.coldScale));
      }
      if (out.kinds.includes('lava')) out.notes.push('lavamap.png decides the lava on Ashlands ground where it is opaque: Lava Crust paint, the lava brush (its eraser means no lava there) and an imported map\'s own pixels. Everywhere else it is transparent and the game keeps its own lava (worlds created by BetterWorlds 0.11.2 or later).');
      if (pf.ash && out.kinds.includes('heat')) out.notes.push('Remove Ashlands is on: the game removes every Ashlands, so heatmap.png has no effect while it stays on.');
      const rm = await this.roughmap(state, opts);            // section 4H: roughmap.png travels with the other maps
      if (rm) { out.files.push({ name: ROUGHMAP_FILE, data: rm.data }); if (rm.note) out.notes.push(rm.note); }
      // bc_maps.js: the spawn / vegetation / paint / moss / terrain / forest maps and the location exclusion mask travel with them too; their legends (.txt) in out.texts
      out.texts = out.texts || [];
      if (bcMapsLib()) { const bm = await bcMapsLib().exportFiles(state, proj, opts); bm.files.forEach(f => out.files.push(f)); bm.texts.forEach(t => out.texts.push(t)); bm.notes.forEach(n => out.notes.push(n)); }
      if (pf.north && out.kinds.includes('cold')) out.notes.push('Remove Deep North is on: the game removes the Deep North, so coldmap.png has no effect while it stays on.');
      return out;
    },

    /**
     * roughmap.png (section 4H; Better Continents' Roughmap File): 16-bit grey over the map square, row 0 north, white = the biome's own rough ground. Written
     * only when the project has roughness (an imported map or a brush stroke); an imported map nothing changed goes back byte for byte. null when none.
     */
    async roughmap(state, opts = {}) {
      if (!TerrainGenerator.bcLayerContent('rough')) return null;
      const res = opts.resolution || 2048, L = TerrainGenerator.bcLayers().rough;
      const sameSquare = L && Math.round(L.worldSize) === Math.round(state.worldSize) && Math.round(L.edgeSize) === Math.round(state.edgeSize || 0);
      const keys = bcKeysOf(state);
      const note = keys.overrideAll ? 'roughmap.png has an effect only with Heightmap Override All off (World settings > Better Continents keys); the game ignores it while Override All is on.' : null;
      if (L && L.png && sameSquare && !TerrainGenerator.bcLayerTouched('rough')) return { data: L.png, note };
      const g = TerrainGenerator.bcLayerGrid('rough', state, res), vals = new Uint16Array(res * res);
      for (let i = 0; i < vals.length; i++) vals[i] = Math.round(Math.max(0, Math.min(1, g[i])) * 65535);
      return { data: await PngCodec.encode(res, res, vals, 'gray16'), note: (L ? 'roughmap.png was re-sampled at ' + res + ' x ' + res + ' to include what changed here. ' : '') + (note || '') || null };
    },

    /** heightmap.cfg with the scale keys of the maps that travel with it. */
    withHazardKeys(cfg, hz) {
      if (!hz || !hz.cfgLines.length) return cfg;
      return String(cfg).replace(/\n*$/, '\n') + '## heatmap.png / coldmap.png: heat (cold) = scale x value; Ashlands where heat > 0, Deep North where cold > 0 (0..100)\n' + hz.cfgLines.join('\n') + '\n';
    },

    /** True when Export ALL / Send to Game will carry an altbiomemap.png: an overlay from the game, or a multi-biome alt stroke. */
    altOverlayPlanned(proj) {
      const strokes = (proj && Array.isArray(proj.paintStrokes)) ? proj.paintStrokes : [];
      return !!(TerrainGenerator.altLayer || strokes.some(s => s && TerrainGenerator.multiAltOf(s.swatchId)));
    },

    /** Studio project file (studio datum, re-importable into the studio). NOT a game file. */
    projectFile(state, proj) {
      return {
        Format: 'BetterWorlds', Version: 13, StudioSchema: SCHEMA_VERSION, Datum: 'studio (sea = 0)',
        ProjectName: proj.projectName || 'BetterWorlds Project', Seed: state.worldSeed,
        WorldSize: state.worldSize, EdgeSize: state.edgeSize, Layout: state.worldLayout === 'vanilla' ? 'vanilla' : 'scaled',
        ContinentSize: state.continentSize, MountainsAmount: state.mountainsAmount,
        SeaLevel: state.seaLevel, HeightmapAmount: state.heightmapAmount, OceanChannels: state.oceanChannels, Rivers: state.rivers,
        EdgeDropOff: state.edgeDropOff, MountainsAllowedAtCenter: state.mountainsAllowedAtCenter, HighTerrain: state.highTerrain,
        RidgeScale: state.ridgeScale, BcKeys: bcKeysOf(state), CfgPassthrough: state.cfgPassthrough || [], NoiseStack: state.noiseStack || null, Modules: proj, Timestamp: new Date().toISOString()
      };
    },

    // Sub-studio modules (oceans / weather / spawns / vegetation). The hub and the sub-studios share one project: the hub keeps a
    // simple model (oceans.currents, weather.patterns/squalls, spawns.zones, flora.zones), and each studio adds its full config
    // (`.config` / `.settings`) and its exact-shape list (`customZones`) next to it. These functions rebuild exactly what the studio's own
    // "Export" button writes, FROM THE SAME STORE, and fall back to the studio defaults when the hub has data for a module but the
    // studio never saved a config. They return null only when the project has nothing at all for that module.
    // Zone lists follow the studios' rule: if the hub changed `zones` since the studio last mirrored them (signature differs), the hub's
    // version wins, so an export never carries stale positions.

    oceans(proj, state) {
      const O = proj && proj.oceans;
      const st = state || State.get();
      const ra = (O && O.RemoveAshlands !== undefined) ? !!O.RemoveAshlands : !!(O && O.config && O.config.RemoveAshlands);
      const rn = (O && O.RemoveDeepNorth !== undefined) ? !!O.RemoveDeepNorth : !!(O && O.config && O.config.RemoveDeepNorth);
      const removeAsh = ra || !!(st && st.removeAshlands), removeNorth = rn || !!(st && st.removeDeepNorth);
      const streams = O && Array.isArray(O.currents) ? O.currents : [];
      if (!O || !(O.config || streams.length || removeAsh || removeNorth)) return null;
      const out = pickKnown(Object.assign({}, O.config || {}, { RemoveAshlands: removeAsh, RemoveDeepNorth: removeNorth }), OCEAN_DEFAULTS);
      out.StormSurgeMultiplier = Math.min(4, Math.max(1, out.StormSurgeMultiplier));     // the game clamps 1..4 as well
      out.CurrentStreams = streams.filter(Boolean).map((c, i) => ({
        id: c.id || ('cur_' + i), name: String(c.name || ('Ocean Stream #' + (i + 1))).trim(), speed: num(c.speed || 12, 12), width: num(c.width || 950, 950),
        color: c.color || STREAM_COLORS[i % STREAM_COLORS.length],
        points: (c.points || []).map(p => ({ x: Math.round(xzOf(p)[0]), z: Math.round(xzOf(p)[1]) }))
      }));
      return out;
    },

    weather(proj) {
      const W = proj && proj.weather;
      const patterns = W && Array.isArray(W.patterns) ? W.patterns : [], squalls = W && Array.isArray(W.squalls) ? W.squalls : [];
      if (!W || !(W.config || patterns.length || squalls.length)) return null;
      const c = W.config || {};
      const n = (v, d) => (typeof v === 'number' && Number.isFinite(v)) ? v : d;
      const forced = n(c.ForcedWindAngle, -1) >= 0 && n(c.ForcedWindIntensity, -1) >= 0;
      // The four additive members of the weather module (Ragnarok's Wrath port): carried only when the project holds them, so an old project
      // exports exactly what it did before. Same ranges and defaults as tools/weather-radar/weather_radar.html (the game clamps again on load).
      const cl = (v, lo, hi, d) => Math.min(hi, Math.max(lo, n(v, d)));
      const sky = (v, d) => (typeof v === 'string' && v.trim() && (REAL_ENV_NAMES.has(v.trim()) || v.trim() === 'Eikthyr')) ? v.trim() : d;
      const extras = {};
      if (c.BiomeSkies !== undefined) extras.BiomeSkies = c.BiomeSkies !== false;
      if (c.CellSurge !== undefined) extras.CellSurge = c.CellSurge !== false;
      if (c.StormEvents && typeof c.StormEvents === 'object' && !Array.isArray(c.StormEvents)) {
        const o = c.StormEvents;
        extras.StormEvents = {
          Mode: String(o.Mode || 'auto').trim().toLowerCase() === 'off' ? 'off' : 'auto',
          MinIntervalSeconds: cl(o.MinIntervalSeconds, 60, 86400, 3600), MaxIntervalSeconds: cl(o.MaxIntervalSeconds, 120, 172800, 10800),
          DurationSeconds: cl(o.DurationSeconds, 30, 3600, 300), RangeMeters: cl(o.RangeMeters, 32, 1024, 96), AvoidBaseMeters: cl(o.AvoidBaseMeters, 0, 64, 30),
          ForceWeather: o.ForceWeather === true,
          WetEnvironment: sky(o.WetEnvironment, 'ThunderStorm'), DryEnvironment: sky(o.DryEnvironment, 'Eikthyr'),
          DryChance: cl(o.DryChance, 0, 1, 0.5), Announce: o.Announce !== false
        };
      }
      if (c.Seasons && typeof c.Seasons === 'object' && !Array.isArray(c.Seasons)) {
        const o = c.Seasons, m = String(o.Mode || 'auto').trim().toLowerCase();
        extras.Seasons = { Mode: (m === 'own' || m === 'off') ? m : 'auto', LengthDays: Math.round(cl(o.LengthDays, 1, 120, 7)), Announce: o.Announce !== false };
      }
      return Object.assign({
        DynamicSquallsEnabled: c.DynamicSquallsEnabled !== false,
        SquallSpeed: n(c.SquallSpeed, 15), StormFrequency: n(c.StormFrequency, 0.35), StormCellRadius: n(c.StormCellRadius, 2500),
        GlobalWindMultiplier: n(c.GlobalWindMultiplier, 1),
        ForcedWindAngle: forced ? c.ForcedWindAngle : -1, ForcedWindIntensity: forced ? c.ForcedWindIntensity : -1,
        ForcedWeatherName: REAL_ENV_NAMES.has(c.ForcedWeatherName || '') ? (c.ForcedWeatherName || '') : '',
        DeepNorthWeatherMapSync: c.DeepNorthWeatherMapSync !== false
      }, extras, {
        // a storm track needs a direction (first point to last): the game's loader drops a pattern with fewer than two usable points, so it is not written
        WeatherPatterns: patterns.filter(p => p && Array.isArray(p.points) && p.points.filter(pt => { const q = xzOf(pt); return Number.isFinite(q[0]) && Number.isFinite(q[1]); }).length >= 2).map((p, i) => ({
          id: p.id || ('pat_' + i), name: p.name || ('Weather Pattern #' + (i + 1)),
          type: p.type === 'CinderRain' ? 'Ashlands_CinderRain' : (p.type || 'ThunderStorm'),
          speed: num(p.speed || 18, 18), width: num(p.width || 1100, 1100),
          points: (p.points || []).map(pt => ({ x: Math.round(xzOf(pt)[0]), z: Math.round(xzOf(pt)[1]) }))
        })),
        Squalls: squalls.filter(Boolean).map((q, i) => ({
          id: q.id || ('sq_' + i), name: q.name || ('Squall Cell #' + (i + 1)), x: Math.round(q.x ?? -3200), z: Math.round(q.z ?? 4500),
          vx: q.vx ?? 36, vz: q.vz ?? -14, radius: q.radius || 1500, type: q.type || 'storm'
        }))
      });
    },

    /** rivers.json (WATER-DESIGN 4.1): null when the project has no river with two usable points. bedY goes out as absolute game Y (+30). */
    rivers(proj) {
      const R = proj && proj.rivers;
      if (!R || !Array.isArray(R.Rivers)) return null;
      const rivers = R.Rivers.map(r => riverToFile(r, SEA_Y)).filter(Boolean);
      if (!rivers.length) return null;
      return { Version: 1, Settings: riverSettingsToFile(R.Settings), Rivers: rivers };
    },

    /**
     * roads.json (Roads module, built into world generation: new worlds and design mode only): the project's routes that carry World: true, as the parsed net
     * ({ Format, PaintMapClears, Roads }). null when there is none or roads_json.js is not loaded. The bytes of a file come from fileText().
     */
    roads(proj) {
      const lib = roadsLib();
      const R = proj && proj.routes;
      if (!lib || !R || !Array.isArray(R.Routes)) return null;
      const net = lib.fromProjectRoutes(R.Routes, { snap: true });
      if (!net || !net.Roads || !net.Roads.length) return null;
      return JSON.parse(lib.write(net));
    },

    /** The text of one module file: roads.json is RoadsJson's canonical text (byte-identical to the game's writer), every other file is indented JSON. */
    fileText(name, value) {
      const lib = name === 'roads.json' ? roadsLib() : null;
      return lib ? lib.write(value) : JSON.stringify(value, null, 2);
    },

    /** altbiomes.json (ALTBIOMES-DESIGN 3.2): written when the project holds options (the Alt biomes panel creates them), every key, in the file's order. */
    altbiomes(proj) {
      const o = proj && proj.altBiomes;
      if (!o || typeof o !== 'object') return null;
      return normalizeAltOptions(o);
    },

    spawns(proj) {
      const S = proj && proj.spawns;
      if (!S) return null;
      const hubEdited = Array.isArray(S.zones) && spawnHubSig(S.zones) !== S._zonesSig;
      const raw = hubEdited ? S.zones : (S.customZones || S.zones);
      const zones = Array.isArray(raw) ? raw.filter(Boolean).map(studioSpawnZone) : [];
      if (!S.settings && zones.length === 0) return null;
      return Object.assign(pickKnown(S.settings || {}, SPAWN_DEFAULTS), { customZones: zones });
    },

    vegetation(proj) {
      const F = proj && proj.flora;
      if (!F) return null;
      const hubEdited = Array.isArray(F.zones) && floraHubSig(F.zones) !== F._zonesSig;
      const raw = hubEdited ? F.zones : (F.customZones || F.zones);
      const zones = Array.isArray(raw) ? raw.filter(Boolean).map(studioFloraZone) : [];
      if (!F.config && zones.length === 0) return null;
      return Object.assign(pickKnown(F.config || {}, VEG_DEFAULTS), { customZones: zones });
    },

    /**
     * The built-in DEMO content (the default project and the Locations studio's first-run seeds) that is still in the project, by name:
     * { section: [names] }. Empty object = nothing left from the demo. Used to warn before an export would put demo content in a real game.
     */
    demoContent(proj) {
      const found = {};
      const add = (sec, names, list) => { const hit = (list || []).filter(Boolean).map(x => x && (x.name || x.Name || x.TownName || x.Id || '')).filter(n => names.includes(n)); if (hit.length) found[sec] = hit; };
      const P = proj || {};
      add('mountains', DEMO_NAMES.mountains, P.mountains && P.mountains.ranges);
      add('lakes', DEMO_NAMES.lakes, P.lakes && P.lakes.Lakes);
      add('routes', DEMO_NAMES.routes, P.routes && P.routes.Routes);
      add('towns', DEMO_NAMES.towns, P.towns && P.towns.Towns);
      add('layers', DEMO_NAMES.layers, P.layers && P.layers.Layers);
      add('locations', DEMO_NAMES.pins, P.locations && P.locations.cairnWaymarkers);
      add('locations', DEMO_NAMES.seeds, P.locations && P.locations.customLocations);
      add('oceans', DEMO_NAMES.oceans, P.oceans && P.oceans.currents);
      add('weather', DEMO_NAMES.weather, [].concat((P.weather && P.weather.patterns) || [], (P.weather && P.weather.squalls) || []));
      add('spawns', DEMO_NAMES.spawns, [].concat((P.spawns && P.spawns.zones) || [], (P.spawns && P.spawns.customZones) || []));
      add('flora', DEMO_NAMES.flora, [].concat((P.flora && P.flora.zones) || [], (P.flora && P.flora.customZones) || []));
      Object.keys(found).forEach(k => { found[k] = Array.from(new Set(found[k])); });
      return found;
    },

    // ---- boss altars and key locations: can the game place them in this design? ------------------------------------------------------
    /**
     * Rules of the locations whose absence ruins a world, from the game data of 1.0.15: BetterContinents10/.work/BetterContinents-TestMaps/locations/
     * locations_1.0.15_summary.txt (the ZoneSystem location lists read from the game's assets: biome, m_minAltitude..m_maxAltitude, m_minDistance..m_maxDistance,
     * m_maxTerrainDelta, m_exteriorRadius, m_biomeArea) and docs/agent-skill/betterworlds/reference/placement.md "Boss rules from the 1.0.15 game data". Altitude is metres
     * above the water (studio datum). Distances are VANILLA metres from the centre (0 = no limit); the game scales them by the layout ratio
     * (LayoutPatches.GenerateLocationsTranspiler: m_minDistance and m_maxDistance x WorldRadius / 10000 in a "scaled" world). Flatness: the game takes ten random heights within
     * the location's exterior radius (WorldGenerator.GetTerrainDelta) and wants highest - lowest <= the maximum delta. median: the zone must be Median (its centre and the
     * eight points 64 m around it share one biome); Hildir's camp takes Everything. Not checked: forest, similar-location spacing and the 64 m zone being free.
     * [prefab, who, biome, min altitude, max altitude, min distance, max distance, max terrain delta, exterior radius, median]
     */
    BOSS_RULES: [
      ['Eikthyrnir', 'Eikthyr', 'meadows', 1, 1000, 0, 1000, 3, 10, true],
      ['GDKing', 'The Elder', 'blackForest', 1, 1000, 1000, 7000, 5, 25, true],
      ['Bonemass', 'Bonemass', 'swamp', 0, 2, 2000, 10000, 4, 19.79, true],
      ['Dragonqueen', 'Moder', 'mountain', 150, 500, 0, 8000, 4, 12, true],
      ['GoblinKing', 'Yagluth', 'plains', 1, 1000, 0, 0, 4, 32, true],
      ['FaderLocation', 'Fader', 'ashlands', 1, 300, 0, 0, 40, 32, true],
      ['Mistlands_DvergrBossEntrance1', 'The Queen', 'mistlands', 1, 20, 0, 0, 40, 32, true],
      ['Vendor_BlackForest', 'Haldor the trader', 'blackForest', 1, 1000, 1500, 0, 2, 12, true],
      ['Hildir_camp', "Hildir's camp", 'meadows', 1, 1000, 3000, 8000, 2, 24, false],
      ['StartTemple', 'the start temple', 'meadows', 3, 1000, 0, 10000, 3, 25, true]
    ],
    BOSS_BIOME_NAME: { meadows: 'Meadows', blackForest: 'Black Forest', swamp: 'Swamp', mountain: 'Mountain', plains: 'Plains', mistlands: 'Mistlands', ashlands: 'Ashlands', deepNorth: 'Deep North' },
    BOSS_ALIASES: { moder: 'Dragonqueen', seekerqueen: 'Mistlands_DvergrBossEntrance1', haldor: 'Vendor_BlackForest', eikthyr: 'Eikthyrnir', yagluth: 'GoblinKing', theelder: 'GDKing' },

    /**
     * Which of BOSS_RULES the game cannot place in this design. A location is satisfied by ANY point that has the biome the exported biomemap.png gives it, an altitude in range,
     * a distance from the centre inside its window (x the layout ratio), ground flat enough (the height range over seven points inside the exterior radius, a lucky draw of the
     * game's ten random ones) and a Median zone; or by a seed in the Locations studio (customLocations) with forcePlacement (a seed without it must pass the same biome and altitude
     * test where it stands). A project that skips the default locations (skipDefaultLocations) and does not keep a boss has none to place: no warning for it. The world is read on
     * a 320 x 320 grid and refined (4 x 4 points) around every cell that has the biome in or next to it; where the check would be too long it gives the benefit of the doubt.
     * Async (yields to the page); the answer is cached per design (bossKey).
     * Returns { ratio, radius, checked, problems: [{ prefab, who, biome, biomeName, minAlt, maxAlt, from, to, why }], seeded: [prefab], skipped: [prefab] }.
     */
    async bossAltars(state, proj) {
      const st = state || State.get(), P = proj || ProjectStore.get(), L = (P && P.locations) || {};
      const R = Number(st.worldSize) > 0 ? Number(st.worldSize) : WORLD_RADIUS_VANILLA, k = layoutRatio(st);
      const key = this.bossKey(st, P);
      if (this._bossCache && this._bossCache.key === key) return this._bossCache.result;
      const canon = (n) => { const t = String(n || '').trim(); return (this.BOSS_ALIASES[t.toLowerCase()] || t).toLowerCase(); };
      const keepers = Array.isArray(L.keepDefaultLocations) ? L.keepDefaultLocations.filter(v => typeof v === 'string' && v.trim()).map(v => v.trim().toLowerCase()) : [];
      const kept = (prefab) => { const p = prefab.toLowerCase(); return keepers.some(t => t === p || (t.length > 2 && t.startsWith('*') && t.endsWith('*') ? p.includes(t.slice(1, -1)) : (t.endsWith('*') ? p.startsWith(t.slice(0, -1)) : (t.startsWith('*') && p.endsWith(t.slice(1)))))); };
      const seeds = L.enableCustomLocationSeeding === false ? [] : (Array.isArray(L.customLocations) ? L.customLocations : []).filter(c => c && c.prefabName)
        .map(c => ({ prefab: canon(c.prefabName), x: Number(c.x ?? c.wx) || 0, z: Number(c.z ?? c.wz) || 0, force: c.forcePlacement !== false }));
      const memo = new Map();
      // The base biome the exported biomemap.png gives a point (the label's file colour through the game's own pixel classifier); ex = the exported ground height there.
      const biomeOf = (wx, wz, ex) => {
        let label = TerrainGenerator.exportLabel(wx, wz, ex, st);
        if (label === 'gameDecides') { const g0 = TerrainGenerator.resolveGameDecides(wx, wz, ex, st); return String(g0).startsWith('ewd:') ? null : g0; }   // the game's own biome there
        if (typeof label === 'string' && label.startsWith('ewd:')) return null;                  // an Expand World Data biome is none of the base biomes
        const multi = TerrainGenerator.multiAltOf(label);
        let natural = null;
        if (multi) {
          const nl = TerrainGenerator.sampleBiome(wx, wz, ex, st, { skipPaint: true, skipAlt: true }), ns = TerrainGenerator._swatchOf(nl);
          natural = ns && ns.alt ? (ns.base || (WorldPalette.getAlt(ns.alt) || {}).firstParent) : nl;
        } else if (memo.has(label)) return memo.get(label);
        const c = TerrainGenerator.getBiomeGplRGB(label, natural), b = WorldPalette.classifyPixel(c.r, c.g, c.b).base;
        if (!multi) memo.set(label, b);
        return b;
      };
      // { b: base biome | null, e: altitude }. The altitude (everything the game adds to the heightmap) is only worked out where there is land to ask about.
      const sample = (wx, wz) => {
        const ex = TerrainGenerator.sampleExportElevation(wx, wz, st), b = biomeOf(wx, wz, ex);
        return { b, e: (b === null || b === 'ocean') ? ex : TerrainGenerator.sampleElevation(wx, wz, st) };
      };
      const rules = [], seeded = [], skipped = [];
      for (const r of this.BOSS_RULES) {
        const prefab = r[0], low = prefab.toLowerCase();
        const mine = seeds.filter(s => s.prefab === low && Math.hypot(s.x, s.z) <= R);
        if (mine.some(s => s.force || (() => { const q = sample(s.x, s.z); return q.b === r[2] && q.e >= r[3] && q.e <= r[4]; })())) { seeded.push(prefab); continue; }
        if (L.skipDefaultLocations === true && prefab !== 'StartTemple' && !kept(prefab)) { skipped.push(prefab); continue; }
        rules.push({ prefab, who: r[1], biome: r[2], minAlt: r[3], maxAlt: r[4], from: r[5] * k, to: r[6] > 0 ? r[6] * k : 0, maxDelta: r[7], radius: r[8], median: r[9],
          found: false, unsure: false, seen: 0, inAlt: 0, flat: 0, lo: Infinity, hi: -Infinity, zoneTests: 0 });
      }
      const result = { ratio: k, radius: R, checked: this.BOSS_RULES.length, problems: [], seeded, skipped };
      if (rules.length) {
        let t0 = Date.now();
        const yieldNow = async () => { if (Date.now() - t0 > 30) { await new Promise(r => setTimeout(r, 0)); t0 = Date.now(); } };
        const N = 320, s1 = 2 * R / N, cb = new Uint8Array(N * N), ce = new Float32Array(N * N), ids = [''].concat(WorldPalette.baseIds);
        const cx = (i) => ((i + 0.5) / N - 0.5) * 2 * R, cz = (j) => (0.5 - (j + 0.5) / N) * 2 * R;
        for (let j = 0; j < N; j++) {
          for (let i = 0; i < N; i++) {
            const wx = cx(i), wz = cz(j);
            if (wx * wx + wz * wz > R * R) continue;
            const q = sample(wx, wz);
            cb[j * N + i] = Math.max(0, ids.indexOf(q.b)); ce[j * N + i] = q.e;
          }
          await yieldNow();
        }
        const medianOk = (wx, wz) => {            // the game's GetBiomeArea: the zone's centre and the eight points 64 m around it share one biome
          const zx = Math.round(wx / 64) * 64, zz = Math.round(wz / 64) * 64, c0 = sample(zx, zz).b;
          for (const [ox, oz] of [[-64, -64], [64, -64], [64, 64], [-64, 64], [-64, 0], [64, 0], [0, -64], [0, 64]]) if (sample(zx + ox, zz + oz).b !== c0) return false;
          return true;
        };
        const flatOk = (r, wx, wz, e) => {         // the height range over the point and six more on a circle of 0.6 of the exterior radius
          let lo = e, hi = e;
          for (let a = 0; a < 6; a++) { const h = TerrainGenerator.sampleElevation(wx + Math.cos(a * Math.PI / 3) * r.radius * 0.6, wz + Math.sin(a * Math.PI / 3) * r.radius * 0.6, st); if (h < lo) lo = h; if (h > hi) hi = h; }
          return hi - lo <= r.maxDelta;
        };
        const consider = (r, wx, wz, e, b) => {    // one point against a rule
          const d = Math.hypot(wx, wz);
          if (b !== r.biome || d < r.from || (r.to > 0 && d > r.to) || d > R) return false;
          r.seen++; if (e < r.lo) r.lo = e; if (e > r.hi) r.hi = e;
          if (e < r.minAlt || e > r.maxAlt) return false;
          r.inAlt++;
          if (!flatOk(r, wx, wz, e)) return false;
          r.flat++;
          if (!r.median) return true;
          if (++r.zoneTests > 3000) { r.unsure = true; return true; }
          return medianOk(wx, wz);
        };
        for (const r of rules) {
          const bi = ids.indexOf(r.biome);
          for (let j = 0; j < N && !r.found; j++) {                       // the cell centres
            for (let i = 0; i < N && !r.found; i++) if (cb[j * N + i] === bi && consider(r, cx(i), cz(j), ce[j * N + i], r.biome)) r.found = true;
            await yieldNow();
          }
          let blocks = 0;
          for (let j = 0; j < N && !r.found && !r.unsure; j++) {         // 4 x 4 points in every cell with the biome in it or next to it, inside the window (or at its edge)
            for (let i = 0; i < N && !r.found && !r.unsure; i++) {
              let near = false;
              for (let dj = -1; dj <= 1 && !near; dj++) for (let di = -1; di <= 1; di++) { const jj = j + dj, ii = i + di; if (jj >= 0 && ii >= 0 && jj < N && ii < N && cb[jj * N + ii] === bi) { near = true; break; } }
              if (!near) continue;
              const x0 = cx(i), z0 = cz(j), dc = Math.hypot(x0, z0);
              if (dc + s1 < r.from || (r.to > 0 && dc - s1 > r.to) || dc - s1 > R) continue;
              if (++blocks > 4000) { r.unsure = true; break; }
              for (let b = 0; b < 16 && !r.found; b++) {
                const wx = x0 + (((b & 3) + 0.5) / 4 - 0.5) * s1, wz = z0 + (((b >> 2) + 0.5) / 4 - 0.5) * s1, q = sample(wx, wz);
                if (consider(r, wx, wz, q.e, q.b)) r.found = true;
              }
              await yieldNow();
            }
          }
          if (r.found || r.unsure) continue;       // placeable (a check that would take too long is not warned about)
          const BN = this.BOSS_BIOME_NAME[r.biome], m = (v) => Math.round(v).toLocaleString('en-US');
          const win = r.from > 0 && r.to > 0 ? `between ${m(r.from)} and ${m(r.to)} m of the centre` : (r.to > 0 ? `within ${m(r.to)} m of the centre` : (r.from > 0 ? `farther than ${m(r.from)} m from the centre` : 'anywhere in the world'));
          const why = r.seen === 0 ? `no ${BN} ${win}, at any altitude`
            : (r.inAlt === 0 ? `the ${BN} ${win} lies at ${m(r.lo)} to ${m(r.hi)} m above the sea, the game wants ${r.minAlt} to ${r.maxAlt} m`
              : (r.flat === 0 ? `the ${BN} ${win} at ${r.minAlt} to ${r.maxAlt} m is too uneven: the game wants the ground within ${r.maxDelta} m of level across ${m(2 * r.radius)} m`
                : `the ${BN} ${win} is in patches too small: the game wants a zone and the eight points 64 m around it all ${BN}`));
          result.problems.push({ prefab: r.prefab, who: r.who, biome: r.biome, biomeName: BN, minAlt: r.minAlt, maxAlt: r.maxAlt, from: r.from, to: r.to, why });
        }
      }
      this._bossCache = { key, result };
      return result;
    },

    /** The cache key of the boss check: everything it reads (terrain, paint, the Locations studio's seeds and default-location settings, the layout). */
    bossKey(state, proj) {
      const L = (proj && proj.locations) || {};
      return [TerrainGenerator.computeStateHash(state || State.get(), 0, 0, true), L.enableCustomLocationSeeding, L.skipDefaultLocations, JSON.stringify(L.keepDefaultLocations || null),
        JSON.stringify((L.customLocations || []).map(c => c && [c.prefabName, c.x ?? c.wx, c.z ?? c.wz, c.forcePlacement]))].join('|');
    },

    /** The answer for the current design if it is already known (no scan), else null. */
    bossAltarsCached(state, proj) {
      const c = this._bossCache;
      return c && c.key === this.bossKey(state || State.get(), proj || ProjectStore.get()) ? c.result : null;
    },

    /**
     * The boss-altar warning for a panel: `host` shows it only while wantTerrain() is true (without the maps the game builds the terrain itself, with its own biomes and bosses).
     * Follows the project (250 ms after the last change, the scan starts after 500 ms). A warning, never a block. Returns { refresh }.
     */
    mountBossWarning(host, opts) {
      const want = (opts && typeof opts.wantTerrain === 'function') ? opts.wantTerrain : () => true;
      const tag = typeof document !== 'undefined' ? document.querySelector('script[src*="world_backdrop.js"]') : null;
      const prefix = tag && (tag.getAttribute('src') || '').startsWith('../') ? '../' : './';
      let token = 0, scanTimer = 0, changeTimer = 0;
      const paint = (r) => {
        if (!r.problems.length) {
          host.style.cssText = 'font-size:0.74rem; color:#94a3b8; line-height:1.4;';
          host.textContent = `Boss altars: the game can place all ${r.checked - r.skipped.length} key locations (bosses, Haldor, Hildir's camp, the start temple) in this design` + (r.seeded.length ? ` (${r.seeded.length} of them seeded in the Locations studio).` : '.');
          return;
        }
        const n = r.problems.length, ratio = Math.round(r.ratio * 1000) / 1000;
        host.style.cssText = 'border:1px solid #92400e; background:rgba(120,53,15,0.22); border-radius:8px; padding:8px 10px; color:#fcd34d; font-size:0.78rem; line-height:1.45;';
        host.innerHTML = `<b>Boss altars: the game cannot place ${n} of ${r.checked} key locations in this design.</b> `
          + `<span style="color:#cbd5e1;">A new world made from these maps would have no ${r.problems.map(p => escapeHtml(p.who)).join(', ')}. Distances are the game's, x${ratio} for this world's layout.</span>`
          + `<ul style="margin:4px 0 0 16px; padding:0; color:#fde68a;">${r.problems.map(p => `<li><b>${escapeHtml(p.who)}</b> (<code>${escapeHtml(p.prefab)}</code>): ${escapeHtml(p.why)}.</li>`).join('')}</ul>`
          + `<div style="margin-top:4px; color:#cbd5e1;">To fix it, paint that biome inside the window (at the altitude it needs), or seed the altar in the <a href="${prefix}location-studio/locations_studio.html" style="color:#22d3ee;">Locations studio</a> `
          + `(a seed with forcePlacement is placed wherever you put it). This is only a warning: nothing is blocked.</div>`;
      };
      const refresh = () => {
        if (typeof document !== 'undefined' && !host.isConnected) { ProjectStore.removeListener(onChange); State.removeListener(onChange); return; }
        clearTimeout(scanTimer);
        if (!want()) { token++; host.style.display = 'none'; return; }
        const cached = GameExport.bossAltarsCached(State.get(), ProjectStore.get());
        if (cached) { token++; paint(cached); return; }
        host.style.cssText = 'font-size:0.74rem; color:#94a3b8;'; host.textContent = 'Checking where the bosses can be placed...';
        const mine = ++token;
        scanTimer = setTimeout(async () => {
          try { const r = await GameExport.bossAltars(State.get(), ProjectStore.get()); if (mine === token) paint(r); }
          catch (e) { if (mine === token) { host.style.cssText = 'font-size:0.74rem; color:#94a3b8;'; host.textContent = 'Boss altar check failed: ' + (e && e.message ? e.message : e); } }
        }, 500);
      };
      const onChange = () => { clearTimeout(changeTimer); changeTimer = setTimeout(refresh, 250); };
      ProjectStore.addListener(onChange); State.addListener(onChange);
      refresh();
      return { refresh };
    },

    /** The module JSON files (canonical names); only modules the project has data for. */
    jsonFiles(proj, state, opts) {
      // Heights sampled for routes / towns / pins include the terrain delta layer exactly when the game will use the studio terrain.
      const prevDelta = TerrainGenerator._deltaOn;
      if (TerrainGenerator.deltaLayer) TerrainGenerator._deltaOn = terrainIsGameTerrain(opts);
      try {
        const files = {
          'mountains.json': this.mountains(proj),
          'lakes.json': this.lakes(proj),
          'routes.json': this.routes(proj, state, opts),
          'towns.json': this.towns(proj, state, opts),
          'better_locations_config.json': this.locations(proj, state, opts),
          'world_layers.json': this.layers(proj)
        };
        const extra = { 'oceans.json': this.oceans(proj, state), 'weather.json': this.weather(proj), 'better_spawns_config.json': this.spawns(proj), 'vegetation.json': this.vegetation(proj), 'rivers.json': this.rivers(proj), 'roads.json': this.roads(proj), 'altbiomes.json': this.altbiomes(proj) };
        Object.keys(extra).forEach(k => { if (extra[k]) files[k] = extra[k]; });
        return files;
      } finally { TerrainGenerator._deltaOn = prevDelta; }
    },

    /**
     * terrain_delta.png for the project's delta layer, or null when it has none (a delta that was baked into the raster is gone, so it is never sent).
     * footprint = the World Size / Edge Size of the heightmap.cfg that travels with it (null: the game keeps the cfg it has, the bytes go unchanged).
     * Returns { name, bytes: Uint8Array, resampled, note }.
     */
    async deltaFile(footprint) {
      const L = TerrainGenerator.deltaLayer;
      if (!L) return null;
      const r = await TerrainGenerator.deltaFileBytes(L, footprint);
      return { name: 'terrain_delta.png', bytes: r.bytes, resampled: !!r.resampled, note: r.note || null };
    },

    /**
     * world.json (contract A3.1): the world's size, fixed when the world is created. { WorldRadius, EdgeSize, Layout }, clamped like the game
     * clamps it (radius 2000..100000, edge 50..2000). heightmap.cfg's World Size / Edge Size are written from the same project values.
     */
    worldJson(state) {
      const st = state || State.get();
      return {
        WorldRadius: Math.round(clampWorldRadius(st.worldSize)),
        EdgeSize: Math.round(clampEdgeSize(st.edgeSize)),
        Layout: st.worldLayout === 'vanilla' ? 'vanilla' : 'scaled'
      };
    },

    /** One line for panels: what a new world made from these templates gets. */
    describeWorldSize(state) {
      const w = this.worldJson(state);
      return `radius ${w.WorldRadius.toLocaleString('en-US')} m + edge ${w.EdgeSize.toLocaleString('en-US')} m (${w.Layout})`;
    },

    /**
     * The one-file config bundle: { version, files: { "<canonical file name>": <json> } } (same map as the Live Bridge /api/sync_all body).
     * opts.includeWorld adds world.json: a bundle that is IMPORTED into the templates may carry it; a bundle that is pushed live must not
     * (the size is fixed when a world is created, so the Live Bridge never takes it).
     */
    bundle(proj, state, opts) {
      const files = this.jsonFiles(proj, state, opts);
      if (opts && opts.includeWorld) files['world.json'] = this.worldJson(state);
      return { version: VERSION, files };
    },

    /**
     * Every file for a world as [{ name, data: Uint8Array, mime }]. includeTerrain adds heightmap.png / heightmap.cfg / biomemap.png.
     */
    async buildFiles(state, proj, opts = {}) {
      const enc = new TextEncoder();
      const files = [];
      // When the maps are part of the export, the game's terrain IS the studio terrain: route / town / pin heights are sampled from it.
      const json = this.jsonFiles(proj, state, { sampleTerrain: opts.includeTerrain !== false ? true : undefined });
      if (opts.includeWorld !== false) json['world.json'] = this.worldJson(state);       // A3.1: world.json travels with Export ALL (it goes into the templates)
      for (const name of Object.keys(json)) {
        files.push({ name, mime: 'application/json', data: enc.encode(this.fileText(name, json[name])) });
      }
      let info = null, altNote = null, hazardNotes = [];
      // section 4I: Better Continents' noise stack travels with the terrain; the noise alone ('world') writes no heightmap.png or biomemap.png
      const nzx = opts.includeTerrain !== false ? TerrainGenerator.noiseExport(state) : null;
      if (nzx) files.push({ name: 'noisestack.json', mime: 'application/json', data: enc.encode(nzx.text) });
      if (nzx && nzx.mode === 'world') {
        info = nzx.info;
        const hz = await this.hazardMaps(state, { resolution: opts.resolution });
        files.push({ name: 'heightmap.cfg', mime: 'text/plain', data: enc.encode(this.withHazardKeys(nzx.cfg(proj), hz)) });
        hz.files.forEach(f => files.push({ name: f.name, mime: 'image/png', data: f.data }));
        (hz.texts || []).forEach(t => files.push({ name: t.name, mime: 'text/plain', data: enc.encode(t.text) }));
        hazardNotes = hz.notes.concat([nzx.note]);
      } else if (opts.includeTerrain !== false) {
        if (nzx) hazardNotes.push(nzx.note);
        const hm = await this.heightmap(state, { resolution: opts.resolution, bits: opts.bits, onProgress: opts.onProgress && ((p) => opts.onProgress(p * 0.6)) });
        info = hm.info;
        const hz = await this.hazardMaps(state, { resolution: opts.resolution });
        files.push({ name: 'heightmap.png', mime: 'image/png', data: hm.png });
        files.push({ name: 'heightmap.cfg', mime: 'text/plain', data: enc.encode(this.withHazardKeys(hm.cfg, hz)) });
        hz.files.forEach(f => files.push({ name: f.name, mime: 'image/png', data: f.data }));
        (hz.texts || []).forEach(t => files.push({ name: t.name, mime: 'text/plain', data: enc.encode(t.text) }));      // the BC maps' legends (bc_maps.js)
        hazardNotes = hz.notes;
        const bm = await this.biomeMaps(state, { resolution: opts.resolution, onProgress: opts.onProgress && ((p) => opts.onProgress(0.6 + p * 0.4)) });
        files.push({ name: 'biomemap.png', mime: 'image/png', data: bm.biomemap });
        if (bm.names) files.push({ name: 'biomemap_names.json', mime: 'application/json', data: enc.encode(JSON.stringify(bm.names, null, 2) + '\n') });
        if (bm.namesNote) hazardNotes.push(bm.namesNote);
        if (bm.altbiomemap) {
          files.push({ name: 'altbiomemap.png', mime: 'image/png', data: bm.altbiomemap });
          if (bm.altlegend != null) files.push({ name: 'altbiomemap.txt', mime: 'text/plain', data: enc.encode(bm.altlegend) });
        }
        altNote = bm.altNote;
      }
      let deltaNote = null;
      if (opts.includeDelta !== false && TerrainGenerator.deltaLayer) {
        const d = await this.deltaFile(info ? { worldSize: info.worldSize, edgeSize: info.edgeSize } : null);
        files.push({ name: 'terrain_delta.png', mime: 'image/png', data: d.bytes });
        deltaNote = d.note;
      }
      return { files, info, deltaNote, altNote, hazardNotes };
    },

    zip(files) { return zipStore(files); },

    /** Browser download of bytes / text. */
    download(name, data, mime) {
      if (typeof document === 'undefined') return;
      const blob = new Blob([data], { type: mime || 'application/octet-stream' });
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = name;
      document.body.appendChild(a);
      a.click();
      setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 2000);
    },

    // ---- import: game files (absolute Y) -> studio project (sea = 0) ------------------------------------------------
    /**
     * Merge a parsed game-format JSON object into `proj`. Returns the section name it handled, or null.
     * fileName is used only to disambiguate; the shape is checked first.
     */
    importGameJson(proj, fileName, data, ctx) {
      if (!data || typeof data !== 'object') return null;
      const name = String(fileName || '').toLowerCase();
      const sub = (v) => Number.isFinite(Number(v)) ? Number(v) - SEA_Y : v;
      // Config bundle { version, files: { name: json } }: import every file in it
      if (data.files && typeof data.files === 'object' && !Array.isArray(data.files)) {
        const handled = [];
        Object.keys(data.files).forEach(k => { const h = this.importGameJson(proj, k, data.files[k], ctx); if (h) handled.push(h); });
        return handled.length ? handled.join('+') : null;
      }
      // world.json (A3.1): the world's size. It belongs to the world settings, not to the project, so it is handed back through ctx.world
      // ({ worldSize, edgeSize, layout }, clamped like the game clamps it) and the caller applies it with WorldState.set. Without a ctx it is ignored.
      if (name === 'world.json' || (name === '' && data.WorldRadius !== undefined && data.EdgeSize !== undefined)) {
        if (!ctx) return null;
        ctx.world = {
          worldSize: Math.round(clampWorldRadius(data.WorldRadius)),
          edgeSize: Math.round(clampEdgeSize(data.EdgeSize)),
          layout: String(data.Layout || 'scaled').toLowerCase() === 'vanilla' ? 'vanilla' : 'scaled'
        };
        return 'world';
      }
      const stripKeys = (o, keys) => { const c = JSON.parse(JSON.stringify(o)); keys.forEach(k => delete c[k]); return c; };
      if (Array.isArray(data.CurrentStreams)) {
        proj.oceans = proj.oceans || {};
        proj.oceans.config = stripKeys(data, ['CurrentStreams']);
        proj.oceans.currents = JSON.parse(JSON.stringify(data.CurrentStreams));
        proj.oceans.RemoveAshlands = !!data.RemoveAshlands; proj.oceans.RemoveDeepNorth = !!data.RemoveDeepNorth;
        return 'oceans';
      }
      if (Array.isArray(data.WeatherPatterns) || Array.isArray(data.Squalls)) {
        proj.weather = proj.weather || {};
        proj.weather.config = stripKeys(data, ['WeatherPatterns', 'Squalls']);
        proj.weather.patterns = JSON.parse(JSON.stringify(data.WeatherPatterns || []));
        proj.weather.squalls = JSON.parse(JSON.stringify(data.Squalls || []));
        return 'weather';
      }
      if (Array.isArray(data.customZones)) {
        const isFlora = name.includes('vegetation') || name.includes('flora');
        const key = isFlora ? 'flora' : 'spawns';
        proj[key] = proj[key] || {};
        proj[key].customZones = JSON.parse(JSON.stringify(data.customZones));
        proj[key][isFlora ? 'config' : 'settings'] = stripKeys(data, ['customZones']);
        // Mirror into the hub's zone list exactly like the studios do (and record the signature), otherwise a hub-edit would be assumed
        proj[key].zones = data.customZones.filter(Boolean).map((z, i) => isFlora
          ? { id: 'fl_' + (i + 1), name: z.name, x: z.x, z: z.z, radius: z.radius, type: z.category, densityMult: z.density, scaleMult: 1 }
          : { id: 'sp_' + (i + 1), name: z.name, x: z.x, z: z.z, radius: z.radius, type: z.category,
              densityMult: z.category === 'sanctuary' ? 0.2 : Math.round((1 + (z.starBonus || 0) / 100) * 100) / 100, levelBonus: Math.round((z.starBonus || 0) / 20) });
        proj[key]._zonesSig = (isFlora ? floraHubSig : spawnHubSig)(proj[key].zones);
        return isFlora ? 'vegetation' : 'spawns';
      }
      if (Array.isArray(data.ranges) && (name.includes('mountain') || !name)) {
        proj.mountains = { ranges: data.ranges.map(r => Object.assign({}, r, {
          maxHeight: sub(r.maxHeight), nodes: (r.nodes || r.points || []).map(n => Object.assign({}, n, { height: sub(n.height) }))
        })) };
        return 'mountains';
      }
      // altbiomes.json: the options of the game's random alt-biome placement. Absent members take the defaults; the project keeps a complete object.
      if (name === 'altbiomes.json' || (name === '' && ALT_MODES.some(m => m.toLowerCase() === String(altGet(data, 'Mode') || '').toLowerCase()) && (altGet(data, 'Overrides') !== undefined || altGet(data, 'ChanceMultiplier') !== undefined))) {
        proj.altBiomes = normalizeAltOptions(data);
        return 'altbiomes';
      }
      // rivers.json: { Version, Settings, Rivers: [...] } (keys case-insensitive; points as objects or compact arrays). bedY is absolute game Y in the file.
      if (name === 'rivers.json' || (Array.isArray(ciGet(data, 'Rivers')) && !Array.isArray(data.Lakes) && !Array.isArray(data.lakes))) {
        const rivers = (ciGet(data, 'Rivers') || []).map(r => riverToFile(r, -SEA_Y)).filter(Boolean);
        proj.rivers = { Version: 1, Settings: riverSettingsToFile(ciGet(data, 'Settings')), Rivers: rivers };
        return 'rivers';
      }
      if (Array.isArray(data.Lakes) || Array.isArray(data.lakes)) {
        const arr = data.Lakes || data.lakes;
        proj.lakes = Object.assign({}, proj.lakes, data, { Lakes: arr.map(lk => {
          const o = Object.assign({}, lk);
          o.WaterLevel = sub(lk.WaterLevel ?? lk.WaterSurfaceElevation);
          o.CurrentLevel = sub(lk.CurrentLevel ?? lk.WaterLevel);
          if (o.Center) o.Center = Object.assign({}, o.Center, { y: sub(o.Center.y) });
          delete o.lakes;
          return o;
        }) });
        delete proj.lakes.lakes;
        return 'lakes';
      }
      // roads.json (the game's file) or a VALtima UO routes file: roads become Studio routes with World: true (sea = 0). A game roads.json is the whole net, so it
      // replaces the World routes; a UO file adds to them (same Id replaces). UO town streets only with ctx.uoStreets (default off). Routes without World stay.
      { const rl = roadsLib(), kind = rl ? rl.detect(data) : '';
        if (kind === 'roads' || kind === 'uo' || kind === 'valtima') {
          let net = data, report = null;
          if (kind === 'uo') { const r = rl.fromUo(data, { streets: !!(ctx && ctx.uoStreets) }); net = r.net; report = r.report; }
          else if (kind === 'valtima') { const r = rl.fromValtimaRoads(data); net = r.net; report = r.report; }
          if (!net || !Array.isArray(net.Roads)) return null;
          const incoming = rl.toProjectRoutes(net, () => 0);
          const old = (proj.routes && Array.isArray(proj.routes.Routes)) ? proj.routes.Routes : [];
          const ids = new Set(incoming.map(r => String(r.Id).toLowerCase()));
          const kept = old.filter(r => r && !(r.World === true && (kind === 'roads' || ids.has(String(r.Id).toLowerCase()))));
          proj.routes = Object.assign({}, proj.routes, { Routes: kept.concat(incoming) });
          if (ctx) ctx.roadsNote = incoming.length + ' road' + (incoming.length === 1 ? '' : 's') + (report ? ' (' + (report.streets ? report.roads + ' roads + ' + report.streets + ' streets' : 'town streets left out') + ')' : '');
          return 'roads';
        } }
      if (Array.isArray(data.Routes) || Array.isArray(data.routes)) {
        const arr = data.Routes || data.routes;
        proj.routes = Object.assign({}, proj.routes, data, { Routes: arr.map(rt => {
          const o = Object.assign({}, rt);
          const fix = (p) => (p && p.y !== undefined) ? Object.assign({}, p, { y: p.y > 0 ? sub(p.y) : 0 }) : p;
          o.Waypoints = (rt.Waypoints || rt.waypoints || []).map(fix);
          o.StartPoint = fix(rt.StartPoint || rt.PointA);
          o.EndPoint = fix(rt.EndPoint || rt.PointB);
          delete o.waypoints; delete o.PointA; delete o.PointB;
          return o;
        }) });
        delete proj.routes.routes;
        return 'routes';
      }
      if (Array.isArray(data.towns) || Array.isArray(data.Towns)) {
        const arr = data.towns || data.Towns;
        proj.towns = { Towns: arr.map(t => {
          const o = Object.assign({}, t);
          o.TownName = t.TownName || t.Name;
          if (o.Center) o.Center = Object.assign({}, o.Center, { y: o.Center.y > 0 ? sub(o.Center.y) : 0 });      // 0 = "the game snaps it to the terrain"
          return o;
        }) };
        return 'towns';
      }
      if (Array.isArray(data.cairnWaymarkers) || Array.isArray(data.customLocations)) {
        proj.locations = Object.assign({}, proj.locations, data);
        proj.locations.cairnWaymarkers = (data.cairnWaymarkers || []).map(c => {
          const x = c.x !== undefined ? c.x : (c.wx !== undefined ? c.wx : c.position && c.position.x);
          const z = c.z !== undefined ? c.z : (c.wz !== undefined ? c.wz : c.position && c.position.z);
          const y = c.y !== undefined ? c.y : (c.position && c.position.y);
          return Object.assign({}, c, { x, z, y: y > 0 ? sub(y) : 0 });      // 0 = "use the terrain height"
        });
        return 'locations';
      }
      if (Array.isArray(data.Layers) || Array.isArray(data.layers)) {
        const arr = data.Layers || data.layers;
        proj.layers = { Layers: arr.map(l => {
          const o = Object.assign({}, l);
          o.ElevationValue = sub(l.ElevationValue ?? l.TargetElevation);
          o.TargetElevation = o.ElevationValue;
          o.PolygonPoints = (l.PolygonPoints || l.Vertices || l.Polygon || []).map(p => Object.assign({}, p, { y: sub(p.y) }));
          o.IsBaked = true;      // shown in the preview
          delete o.Vertices; delete o.Polygon;
          return o;
        }) };
        return 'layers';
      }
      return null;
    }
  };


  // ---------------------------------------------------------------------------------------------------------------
  // 10. Launcher: send the studio's world straight into a mod-manager profile (r2modman, Gale, Thunderstore Mod Manager, Steam game
  //     folder, dedicated server) and load it back after tweaking it in game. Talks to tools/betterworlds.py over the SAME origin
  //     (http://127.0.0.1:<port>/api/*, every call carries X-BetterWorlds-Launcher: 1). From file:// there is no launcher: the panel says so
  //     and keeps the zip export as the fallback.
  // ---------------------------------------------------------------------------------------------------------------
  const Launcher = (() => {
    const HEADERS = { 'X-BetterWorlds-Launcher': '1' };
    const KIND_LABEL = { r2modman: 'r2modman', gale: 'Gale', thunderstore: 'Thunderstore Mod Manager', game: 'Steam / game folder', server: 'Dedicated server', custom: 'Custom folder' };
    const KIND_ORDER = ['r2modman', 'gale', 'thunderstore', 'game', 'server', 'custom'];
    const CHOICE_KEY = 'bw_launcher_choice';
    const shared = { info: null, targets: null, defaultId: null, hereId: null };

    // ---- plumbing ------------------------------------------------------------------------------------------------
    /** Never throws: { ok, status, data, error }. */
    async function call(method, path, body, timeoutMs) {
      const ctrl = typeof AbortController === 'function' ? new AbortController() : null;
      const timer = ctrl ? setTimeout(() => ctrl.abort(), timeoutMs || 15000) : null;
      try {
        const res = await fetch(path, {
          method, headers: Object.assign({}, HEADERS, body !== undefined ? { 'Content-Type': 'application/json' } : {}),
          body: body !== undefined ? JSON.stringify(body) : undefined, signal: ctrl ? ctrl.signal : undefined
        });
        let data = null;
        try { data = await res.json(); } catch (e) { data = null; }
        const ok = res.ok && !(data && data.ok === false);
        const error = ok ? null : ((data && (data.error || data.message)) ? String(data.error || data.message) : `HTTP ${res.status}`);
        return { ok, status: res.status, data, error };
      } catch (err) {
        return { ok: false, status: 0, data: null, error: err && err.name === 'AbortError' ? 'the launcher did not answer in time' : 'cannot reach the launcher (is betterworlds.py still running?)' };
      } finally { if (timer) clearTimeout(timer); }
    }

    function isHttpPage() { return typeof location !== 'undefined' && /^https?:$/.test(location.protocol); }

    /** { available, version } — available only when this page is served by the launcher. Cached; force re-checks. */
    async function detect(force) {
      if (shared.info && !force) return shared.info;
      if (!isHttpPage()) return (shared.info = { available: false, reason: 'file' });
      const r = await call('GET', '/api/info', undefined, 4000);
      shared.info = (r.ok && r.data && r.data.launcher)
        ? { available: true, version: r.data.version }
        : { available: false, reason: 'no-launcher', error: r.error };
      return shared.info;
    }

    async function listTargets(force) {
      if (shared.targets && !force) return { ok: true, targets: shared.targets, defaultId: shared.defaultId };
      const r = await call('GET', '/api/targets');
      if (!r.ok || !r.data || !Array.isArray(r.data.targets)) return { ok: false, error: r.error || 'the launcher returned no target list', targets: [] };
      shared.targets = r.data.targets; shared.defaultId = r.data.defaultId || null; shared.hereId = r.data.hereId || null;
      return { ok: true, targets: shared.targets, defaultId: shared.defaultId };
    }

    async function addCustom(path) {
      const r = await call('POST', '/api/targets/custom', { path: String(path || '').trim() });
      if (r.ok) shared.targets = null;
      return r;
    }

    const install = (payload) => call('POST', '/api/install', payload, 180000);
    const fetchWorld = (target, dest) => call('GET', `/api/world?target=${encodeURIComponent(target)}&dest=${encodeURIComponent(dest)}`, undefined, 60000);
    /** Expand World Data's yaml of a target (read only): { present, dir, files: [{ path, kind, size, text }], cfg, skipped }. */
    const fetchEwd = (target) => call('GET', `/api/ewd?target=${encodeURIComponent(target)}`, undefined, 30000);

    function bytesToB64(u8) {
      let s = '';
      for (let i = 0; i < u8.length; i += 0x8000) s += String.fromCharCode.apply(null, u8.subarray(i, i + 0x8000));
      return btoa(s);
    }
    function b64ToBytes(b64) {
      const bin = atob(b64); const u8 = new Uint8Array(bin.length);
      for (let i = 0; i < bin.length; i++) u8[i] = bin.charCodeAt(i);
      return u8;
    }

    function readChoice() { try { return JSON.parse(localStorage.getItem(CHOICE_KEY) || '{}') || {}; } catch (e) { return {}; } }
    function saveChoice(c) { try { localStorage.setItem(CHOICE_KEY, JSON.stringify(Object.assign(readChoice(), c))); } catch (e) { /* storage blocked */ } }

    const haveRaster = () => !!(TerrainGenerator.importedMaps && TerrainGenerator.importedMaps.hasHeight);
    const WORLD_JSON_NOT_TO_WORLD = "world.json was not sent: a world's size is fixed when it is created; world.json only goes into the templates.";

    /**
     * The install payload from the studio's GameExport (studio datum sea = 0 -> absolute Y, sea = 30, is done there).
     * opts: { target, dest, includeTerrain, includeModules, resolution, onProgress }
     * -> { payload: { target, dest, files, text, binary }, notes: [], info }
     */
    async function buildPayload(opts) {
      const st = State.get(), proj = ProjectStore.get();
      const dest = opts.dest || 'templates';
      const files = {}, text = {}, binary = {}, notes = [];
      let info = null;
      const wantTerrain = !!opts.includeTerrain;
      if (opts.includeModules !== false) {
        // the maps travel with the files => the game will use exactly this terrain => heights of routes / towns / pins are sampled from it
        const json = GameExport.jsonFiles(proj, st, { sampleTerrain: (wantTerrain || haveRaster()) ? true : false });
        Object.keys(json).forEach(name => {
          if (name === 'world_layers.json' && dest === 'templates') { notes.push('world_layers.json is not sent to the templates: layers belong to one world.'); return; }
          files[name] = json[name];
        });
      }
      // world.json (A3.1): the world's size is fixed when a world is created, so it goes into the global templates only. For a world the launcher
      // refuses it ("a world's size is fixed when it is created; world.json only goes into the templates"), so it is left out and the user is told.
      if (opts.includeWorld !== false) {
        if (dest === 'templates') files['world.json'] = GameExport.worldJson(st);
        else notes.push(WORLD_JSON_NOT_TO_WORLD);
      }
      // section 4I: Better Continents' noise stack travels with the terrain; the noise alone ('world') sends no heightmap.png or biomemap.png
      const nzx = wantTerrain ? TerrainGenerator.noiseExport(st) : null;
      if (nzx) { files['noisestack.json'] = nzx.object; notes.push(nzx.note); }
      if (nzx && nzx.mode === 'world') {
        info = nzx.info;
        const hz = await GameExport.hazardMaps(st, { resolution: opts.resolution || 2048 });
        text['heightmap.cfg'] = GameExport.withHazardKeys(nzx.cfg(proj), hz);
        hz.files.forEach(f => { binary[f.name] = bytesToB64(f.data); });
        (hz.texts || []).forEach(t => { text[t.name] = t.text; });
        hz.notes.forEach(n => notes.push(n));
      } else if (wantTerrain) {
        const res = opts.resolution || 2048;
        const hm = await GameExport.heightmap(st, { resolution: res, onProgress: opts.onProgress && (p => opts.onProgress(p * 0.6)) });
        info = hm.info;
        const hz = await GameExport.hazardMaps(st, { resolution: res });
        binary['heightmap.png'] = bytesToB64(hm.png);
        text['heightmap.cfg'] = GameExport.withHazardKeys(hm.cfg, hz);
        hz.files.forEach(f => { binary[f.name] = bytesToB64(f.data); });
        (hz.texts || []).forEach(t => { text[t.name] = t.text; });          // the BC maps' legends (spawnmap.txt, ...): text files
        hz.notes.forEach(n => notes.push(n));
        const bm = await GameExport.biomeMaps(st, { resolution: res, onProgress: opts.onProgress && (p => opts.onProgress(0.6 + p * 0.4)) });
        binary['biomemap.png'] = bytesToB64(bm.biomemap);
        if (bm.names) files['biomemap_names.json'] = bm.names;          // the EWD biomes the map paints, by colour and name
        if (bm.namesNote) notes.push(bm.namesNote);
        if (bm.altbiomemap) {      // multi-biome alts painted here, or the overlay that came from the game (ALTBIOMES-DESIGN 2.2 (b))
          binary['altbiomemap.png'] = bytesToB64(bm.altbiomemap);
          if (bm.altlegend != null) text['altbiomemap.txt'] = bm.altlegend;
        }
        if (bm.altNote) notes.push(bm.altNote);
      }
      // The terrain delta layer (the in-game brush's terrain_delta.png): sent UNCHANGED (same bytes) unless it was edited here or the
      // heightmap.cfg that travels with it has another World Size / Edge Size (then it is resampled so it keeps covering the same ground).
      // A delta that was baked into the raster no longer exists, so it is never sent.
      if (opts.includeDelta !== false && TerrainGenerator.deltaLayer) {
        const d = await GameExport.deltaFile(info ? { worldSize: info.worldSize, edgeSize: info.edgeSize } : null);
        binary['terrain_delta.png'] = bytesToB64(d.bytes);
        if (d.note) notes.push(d.note);
      }
      return { payload: { target: opts.target, dest, files, text, binary }, notes, info };
    }

    /** Zip fallback (works from file:// too). */
    async function downloadZip(opts) {
      const st = State.get(), proj = ProjectStore.get();
      const { files } = await GameExport.buildFiles(st, proj, { includeTerrain: !!opts.includeTerrain, includeDelta: opts.includeDelta !== false, includeWorld: opts.includeWorld !== false, resolution: opts.resolution, onProgress: opts.onProgress });
      const seed = String(st.worldSeed || 'world').replace(/[^A-Za-z0-9_-]+/g, '_');
      GameExport.download(`betterworlds_game_files_${seed}.zip`, GameExport.zip(files), 'application/zip');
      return files.length;
    }

    function enginePrefix() {
      const tag = typeof document !== 'undefined' ? document.querySelector('script[src*="world_backdrop.js"]') : null;
      return tag && (tag.getAttribute('src') || '').startsWith('../') ? '../' : './';
    }
    function ensureLiveBridge() {
      if (typeof window === 'undefined') return Promise.resolve(null);
      if (window.LiveBridge) return Promise.resolve(window.LiveBridge);
      return new Promise(resolve => {
        const s = document.createElement('script');
        s.src = enginePrefix() + 'live-bridge/live_bridge.js';
        s.onload = () => resolve(window.LiveBridge || null);
        s.onerror = () => resolve(null);
        document.head.appendChild(s);
      });
    }

    // ---- UI ------------------------------------------------------------------------------------------------------
    function injectStyle() {
      if (typeof document === 'undefined' || document.getElementById('bw-send-style')) return;
      const st = document.createElement('style');
      st.id = 'bw-send-style';
      st.textContent = `
        .bw-send { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; color: #cbd5e1; font-size: 0.78rem; line-height: 1.4; display: flex; flex-direction: column; gap: 8px; }
        .bw-send h4 { margin: 0; font-size: 0.9rem; color: #f1f5f9; display: flex; align-items: center; gap: 8px; }
        .bw-send h4 small { color: #64748b; font-weight: 500; font-size: 0.7rem; }
        .bw-send label.bw-row { display: flex; flex-direction: column; gap: 3px; color: #94a3b8; font-size: 0.72rem; }
        .bw-send select, .bw-send input[type=text] { background: #0f1b2a; border: 1px solid #334155; color: #f1f5f9; padding: 5px 8px; border-radius: 6px; font-size: 0.78rem; width: 100%; box-sizing: border-box; }
        .bw-send .bw-check { display: flex; align-items: flex-start; gap: 6px; cursor: pointer; color: #cbd5e1; }
        .bw-send .bw-check input { margin-top: 2px; }
        .bw-send button { background: #1e293b; color: #e2e8f0; border: 1px solid #334155; border-radius: 6px; padding: 6px 10px; font-size: 0.78rem; cursor: pointer; font-weight: 600; }
        .bw-send button:hover:not(:disabled) { background: #273449; border-color: #00e5ff; }
        .bw-send button:disabled { opacity: 0.5; cursor: not-allowed; }
        .bw-send button.bw-primary { background: linear-gradient(135deg, #0891b2, #0e7490); border-color: #22d3ee; color: #fff; }
        .bw-send .bw-box { background: rgba(15, 27, 42, 0.8); border: 1px solid #243449; border-radius: 8px; padding: 8px 10px; }
        .bw-send .bw-ok { color: #6ee7b7; } .bw-send .bw-err { color: #fda4af; } .bw-send .bw-warn { color: #fcd34d; } .bw-send .bw-dim { color: #94a3b8; }
        .bw-send code { background: #0f1b2a; padding: 1px 5px; border-radius: 4px; color: #a5f3fc; word-break: break-all; }
        .bw-send ul { margin: 4px 0 0 16px; padding: 0; }
        #bw-send-modal { position: fixed; inset: 0; z-index: 1000000; background: rgba(2, 6, 12, 0.72); display: flex; align-items: flex-start; justify-content: center; padding: 56px 12px 12px; overflow-y: auto; }
        #bw-send-modal .bw-send-card { background: #0b1522; border: 1px solid rgba(0, 229, 255, 0.3); border-radius: 12px; padding: 14px 16px; width: min(560px, 100%); box-shadow: 0 12px 48px rgba(0,0,0,0.7); position: relative; }
        #bw-send-modal .bw-send-x { position: absolute; top: 8px; right: 10px; background: transparent; border: none; color: #94a3b8; font-size: 1.1rem; cursor: pointer; }
      `;
      document.head.appendChild(st);
    }

    const esc = (s) => escapeHtml(String(s == null ? '' : s));
    const fmtDate = (m) => { if (m == null || m === '') return ''; const d = new Date(typeof m === 'number' && m < 1e12 ? m * 1000 : m); return isNaN(d) ? String(m) : d.toLocaleString(); };

    /**
     * Mount the Send / Load panel into `host`. opts.load: show "Load from Game" (needs window.bwLoadFromGame, defined by the Overview).
     * Returns { refresh() }.
     */
    function mountPanel(host, opts) {
      opts = opts || {};
      injectStyle();
      const root = document.createElement('div');
      root.className = 'bw-send';
      host.innerHTML = '';
      host.appendChild(root);
      const canLoad = !!opts.load && typeof window.bwLoadFromGame === 'function';
      root.innerHTML = `
        <h4>🚀 Send to Game <small data-ref="ver"></small></h4>
        <div data-ref="offline" class="bw-box" style="display:none;"></div>
        <div data-ref="online" style="display:none; flex-direction:column; gap:8px;">
          <label class="bw-row">Target (mod manager profile / game / server)
            <div style="display:flex; gap:6px;"><select data-ref="target" style="flex:1; min-width:0; width:auto;"></select><button type="button" data-ref="reload" title="Look for profiles again" style="flex:0 0 auto;">↻</button></div>
          </label>
          <div data-ref="targetInfo" class="bw-dim"></div>
          <details data-ref="customBox"><summary class="bw-dim" style="cursor:pointer;">Add a folder that is not listed...</summary>
            <div style="display:flex; gap:6px; margin-top:6px;"><input type="text" data-ref="customPath" placeholder="Path to a profile or BepInEx/config/BetterWorlds folder"><button type="button" data-ref="customAdd">Add</button></div>
            <div data-ref="customMsg" style="margin-top:4px;"></div>
          </details>
          <label class="bw-row">Destination
            <select data-ref="dest"></select>
          </label>
        </div>
        <div class="bw-box" style="display:flex; flex-direction:column; gap:6px;">
          <label class="bw-check"><input type="checkbox" data-ref="terrain"><span><b>Terrain maps</b> (heightmap.png + heightmap.cfg + biomemap.png; heat / cold / lava maps, roughmap.png, biomemap_names.json and Better Continents' spawn / vegetation / paint / moss / terrain / forest maps and exclusion mask when the project has them) <span data-ref="terrainHint" class="bw-dim"></span></span></label>
          <div style="display:flex; align-items:center; gap:8px; margin-left:22px;"><span class="bw-dim">Raster size</span>
            <select data-ref="res" style="width:auto;"><option value="1024">1024 x 1024</option><option value="2048" selected>2048 x 2048</option><option value="4096">4096 x 4096 (slow, 32 MB)</option></select></div>
          <label class="bw-check" data-ref="deltaRow" style="display:none;"><input type="checkbox" data-ref="delta" checked><span><b>Terrain delta</b> (terrain_delta.png: the in-game terrain brush layer) <span data-ref="deltaHint" class="bw-dim"></span></span></label>
          <label class="bw-check"><input type="checkbox" data-ref="modules" checked><span><b>Module files</b> (mountains, lakes, routes, towns, locations, layers, oceans, weather, spawns, vegetation)</span></label>
          <label class="bw-check" data-ref="worldRow"><input type="checkbox" data-ref="world" checked><span><b>World size</b> (world.json: radius, edge, layout) <span data-ref="worldHint" class="bw-dim"></span></span></label>
          <div data-ref="summary" class="bw-dim"></div>
          <div data-ref="boss"></div>
        </div>
        <div style="display:flex; gap:8px; flex-wrap:wrap;">
          <button type="button" class="bw-primary" data-ref="send" style="flex:1; min-width:150px;">🚀 Send to game</button>
          <button type="button" data-ref="zip" title="Download the same files as a .zip and copy them in yourself">📦 Download .zip instead</button>
        </div>
        <div data-ref="status" class="bw-dim"></div>
        <div data-ref="result" class="bw-box" style="display:none;"></div>
        <div data-ref="live" class="bw-box" style="display:none;"></div>
        <div data-ref="next" class="bw-dim"></div>
        ${canLoad ? `
        <div data-ref="loadBox" class="bw-box" style="display:none; flex-direction:column; gap:6px;">
          <b style="color:#f1f5f9;">⬇ Load from Game</b>
          <div class="bw-dim">Pull the world you tweaked in game back into the studio (the target and destination chosen above).</div>
          <div><button type="button" data-ref="load">Load from game...</button></div>
          <div data-ref="loadConfirm" style="display:none;"></div>
          <div data-ref="loadMsg"></div>
        </div>` : `<div data-ref="loadHint" class="bw-dim" style="display:none;">To load a world back from the game, open the <a href="${enginePrefix()}index.html" style="color:#22d3ee;">Overview</a> (Send to Game panel).</div>`}
      `;
      const $ = (name) => root.querySelector(`[data-ref="${name}"]`);
      const R = { terrainTouched: false, last: null };
      let bossWarn = null;       // the boss-altar warning (GameExport.mountBossWarning): shown while the terrain maps are part of what is sent

      const selectedTarget = () => (shared.targets || []).find(t => t.id === $('target').value) || null;
      const selectedDest = () => $('dest').value || 'templates';
      const selectedWorld = () => { const t = selectedTarget(), d = selectedDest(); return t && d.startsWith('world:') ? (t.worlds || []).find(w => 'world:' + w.key === d) || { key: d.slice(6), name: d.slice(6) } : null; };

      function renderTargets() {
        const sel = $('target'); sel.innerHTML = '';
        const targets = shared.targets || [];
        const byKind = {};
        targets.forEach(t => { (byKind[t.kind] = byKind[t.kind] || []).push(t); });
        const kinds = KIND_ORDER.filter(k => byKind[k]).concat(Object.keys(byKind).filter(k => !KIND_ORDER.includes(k)));
        kinds.forEach(k => {
          const g = document.createElement('optgroup'); g.label = KIND_LABEL[k] || k;
          byKind[k].forEach(t => {
            const o = document.createElement('option'); o.value = t.id;
            const bw = t.betterWorlds || {};
            o.textContent = `${t.name} - ${bw.installed ? 'BetterWorlds ' + (bw.version ? 'v' + String(bw.version).replace(/^v/i, '') : 'installed') : 'BetterWorlds not installed'}` + (t.here ? ' (this Studio\'s profile)' : '');
            g.appendChild(o);
          });
          sel.appendChild(g);
        });
        // the profile the launcher runs from (a mod-manager install) comes first; otherwise the last choice, then the launcher's default
        const want = shared.hereId && !shared.hereOffered ? shared.hereId : readChoice().target;
        shared.hereOffered = true;
        const ids = targets.map(t => t.id);
        sel.value = ids.includes(want) ? want : (ids.includes(shared.defaultId) ? shared.defaultId : (ids[0] || ''));
        renderTargetInfo(); renderDest();
      }
      function renderTargetInfo() {
        const t = selectedTarget(); const box = $('targetInfo');
        if (!t) { box.innerHTML = ''; return; }
        const bw = t.betterWorlds || {};
        box.innerHTML = `<code>${esc(t.configDir)}</code><br>` + (bw.installed
          ? `<span class="bw-ok">BetterWorlds ${esc(bw.version ? 'v' + String(bw.version).replace(/^v/i, '') : '')} is installed here.</span>`
          : '<span class="bw-warn">BetterWorlds is not installed in this profile: the files are written, but nothing will read them until you install it.</span>');
      }
      function renderDest() {
        const sel = $('dest'); sel.innerHTML = '';
        const t = selectedTarget();
        const add = (v, label) => { const o = document.createElement('option'); o.value = v; o.textContent = label; sel.appendChild(o); };
        add('templates', 'Templates for new worlds');
        (t && t.worlds || []).slice().sort((a, b) => String(b.modified || '').localeCompare(String(a.modified || ''))).forEach(w => {
          add('world:' + w.key, `World: ${w.name || w.key}${w.modified ? ' (modified ' + fmtDate(w.modified) + ')' : ''}`);
        });
        const want = readChoice().dest;
        sel.value = [...sel.options].some(o => o.value === want) ? want : 'templates';
        renderNext(); updateSummary();
      }
      function renderNext() {
        const d = selectedDest();
        $('next').innerHTML = d === 'templates'
          ? '<b>What happens next:</b> templates are copied into every <b>new</b> world you create from now on. Worlds that already exist are not touched.'
          : '<b>What happens next:</b> a running game in <b>design mode</b> picks the module files up live; otherwise they apply the next time the world loads. Terrain files (heightmap / biomemap) need design mode or the unlock (Utilities tab) and a reload of the world.';
      }
      function updateSummary() {
        const parts = [];
        const wantT = $('terrain').checked, wantM = $('modules').checked;
        if (wantM) {
          const n = Object.keys(GameExport.jsonFiles(ProjectStore.get(), State.get(), { sampleTerrain: wantT || haveRaster() })).length - (selectedDest() === 'templates' ? 1 : 0);
          parts.push(`${n} module file(s)`);
        }
        // world.json (A3.1) goes into the templates only: for a world the row is disabled and says why
        const isTpl = selectedDest() === 'templates';
        if (!isTpl) { if (!R.worldOff) { R.worldWas = $('world').checked; R.worldOff = true; } $('world').checked = false; }
        else if (R.worldOff) { $('world').checked = R.worldWas !== false; R.worldOff = false; }
        $('world').disabled = !isTpl;
        $('worldHint').textContent = isTpl
          ? `(${GameExport.describeWorldSize(State.get())}; applies only to worlds created from these templates)`
          : "(not sent to a world: a world's size is fixed when it is created; world.json only goes into the templates)";
        if (isTpl && $('world').checked) parts.push('world.json');
        if (wantT) parts.push(`heightmap.png, heightmap.cfg, biomemap.png (${$('res').value} x ${$('res').value})`);
        if (wantT && GameExport.altOverlayPlanned(ProjectStore.get())) parts.push('altbiomemap.png' + (TerrainGenerator.altLayer && TerrainGenerator.altLayer.legend != null ? ' + altbiomemap.txt' : ''));
        if (wantT) HAZARD_KINDS.forEach(k => { if (TerrainGenerator.hazardContent(k)) parts.push(HAZARD_FILE[k]); });
        const P0 = ProjectStore.get();
        const ewdPaint = (P0.paintStrokes || []).some(s0 => String(s0 && s0.swatchId || '').startsWith('ewd:'));
        const ewdMap = !!(TerrainGenerator.importedMaps && TerrainGenerator.importedMaps.hasBiome && (P0.biomeLegend || []).length);
        if (wantT && (ewdPaint || ewdMap)) parts.push('biomemap_names.json (Expand World Data biomes)');
        const dl = TerrainGenerator.deltaLayer;
        $('deltaRow').style.display = dl ? '' : 'none';
        if (dl) { const ds = TerrainGenerator.deltaStats(dl); $('deltaHint').textContent = `(${ds.width}x${ds.height}, ${ds.minM.toFixed(1)} .. +${ds.maxM.toFixed(1)} m, ${ds.changedPct.toFixed(1)}% of the map changed${dl.dirty ? ', edited in the studio' : ', exactly as it came from the game'})`; }
        if (dl && $('delta').checked) parts.push('terrain_delta.png');
        let html = parts.length ? 'Will send: ' + esc(parts.join(' + ')) + '.' : '<span class="bw-warn">Nothing selected.</span>';
        if (wantM && selectedDest() === 'templates') html += ' <span class="bw-dim">(world_layers.json belongs to one world, so it is not part of the templates.)</span>';
        if (wantM && GameExport.altbiomes(ProjectStore.get())) html += ' <span class="bw-dim">altbiomes.json (' + esc(GameExport.altbiomes(ProjectStore.get()).Mode) + ') shapes the alt biomes: like the maps it is frozen with a world unless design mode is on.</span>';
        if (wantM && GameExport.rivers(ProjectStore.get())) html += selectedDest() === 'templates'
          ? ' <span class="bw-dim">rivers.json carves the ground: new worlds made from the templates get these rivers.</span>'
          : ' <span class="bw-dim">rivers.json carves the ground: an existing world takes it only in design mode (otherwise at the next new world).</span>';
        if (wantM && GameExport.roads(ProjectStore.get())) html += selectedDest() === 'templates'
          ? ' <span class="bw-dim">roads.json is built into world generation: new worlds made from the templates get these roads.</span>'
          : ' <span class="bw-dim">roads.json is built into world generation: an existing world takes it only in design mode (otherwise at the next new world).</span>';
        if (!wantT && !haveRaster()) html += ' <span class="bw-dim">Route / town / pin heights are written as 0 (the game snaps them to its own terrain).</span>';
        if (wantT && !haveRaster()) html += ' <span class="bw-warn">No terrain was imported or sculpted: the maps hold the studio\'s generated preview terrain.</span>';
        { const ls = State.get().loadedWorldSize, wNow = selectedWorld();
          if (!isTpl && ls && wNow && (wNow.name || wNow.key) === ls.label && (Math.round(ls.worldSize) !== Math.round(State.get().worldSize) || Math.round(ls.edgeSize) !== Math.round(State.get().edgeSize))) {
            html += ` <span class="bw-warn">This world's size is fixed: radius ${Math.round(ls.worldSize).toLocaleString('en-US')} m + edge ${Math.round(ls.edgeSize).toLocaleString('en-US')} m (when it was loaded). The project now says radius ${Math.round(State.get().worldSize).toLocaleString('en-US')} m + edge ${Math.round(State.get().edgeSize).toLocaleString('en-US')} m` +
              (wantT ? ', and the heightmap.cfg you send carries those values, so the game would place the maps for the wrong size. Set the project back to the world\'s size or send to the templates.' : '; only the maps would carry it, and you are not sending them.') + '</span>';
          } }
        { const m = TerrainGenerator.importedMaps, stNow = State.get();
          if (wantT && m && m.worldSize && Math.round(m.worldSize) !== Math.round(stNow.worldSize)) {
            html += ` <span class="bw-dim">The imported terrain keeps its native radius of ${Math.round(m.worldSize).toLocaleString('en-US')} m inside the ${Math.round(stNow.worldSize).toLocaleString('en-US')} m world (Fit to Disc is off); the maps cover the whole world, ocean around it.</span>`;
          } }
        const demo = GameExport.demoContent(ProjectStore.get());
        const keys = Object.keys(demo);
        if (wantM && keys.length) html += ` <span class="bw-warn" title="${esc(keys.map(k => k + ': ' + demo[k].join(', ')).join('\n'))}">Demo content from the default world is still in the project (${esc(keys.map(k => k + ' x' + demo[k].length).join(', '))}); hover for the names. Delete it or start a New World if you do not want it in your game.</span>`;
        $('summary').innerHTML = html;
        $('send').disabled = !parts.length || !selectedTarget();
        if (bossWarn) bossWarn.refresh();
      }

      function setStatus(msg, cls) { $('status').className = cls || 'bw-dim'; $('status').textContent = msg || ''; }

      async function refresh(force) {
        const info = await detect(force);
        $('ver').textContent = info.available ? `launcher v${info.version || '?'}` : '';
        const off = $('offline'), on = $('online');
        if (!info.available) {
          on.style.display = 'none'; off.style.display = '';
          off.innerHTML = `<b class="bw-warn">Start the launcher (betterworlds.py) to send worlds straight into your mod manager profile.</b>
            <div class="bw-dim" style="margin-top:4px;">Run <code>python tools/betterworlds.py</code> and open the address it prints (<code>http://127.0.0.1:&lt;port&gt;/</code>). ${info.reason === 'file' ? 'This page was opened from a file (file://), so there is no launcher to talk to.' : 'This page is not served by the launcher' + (info.error ? ' (' + esc(info.error) + ')' : '') + '.'}<br>Until then, use <b>Download .zip</b> and copy the files into <code>BepInEx/config/BetterWorlds/</code> yourself.</div>`;
          $('send').disabled = true;
          if (!R.terrainTouched) $('terrain').checked = haveRaster();
          if ($('loadBox')) $('loadBox').style.display = 'none';
          if ($('loadHint')) $('loadHint').style.display = 'none';
          $('next').textContent = '';
          updateSummaryOffline();
          return;
        }
        off.style.display = 'none'; on.style.display = 'flex';
        const t = await listTargets(force);
        if (!t.ok) {
          on.style.display = 'none'; off.style.display = '';
          off.innerHTML = `<b class="bw-err">The launcher is running but gave no target list: ${esc(t.error)}</b>`;
          return;
        }
        if (!t.targets.length) {
          on.style.display = 'none'; off.style.display = '';
          off.innerHTML = '<b class="bw-warn">The launcher found no mod-manager profile, game or server folder.</b><div class="bw-dim">Add a folder below (a profile folder or a <code>BepInEx/config/BetterWorlds</code> folder).</div>' +
            '<div style="display:flex; gap:6px; margin-top:6px;"><input type="text" data-ref="customPath2" placeholder="Path" style="flex:1;"><button type="button" data-ref="customAdd2">Add</button></div><div data-ref="customMsg2"></div>';
          const add2 = off.querySelector('[data-ref="customAdd2"]');
          add2.onclick = async () => { const r = await addCustom(off.querySelector('[data-ref="customPath2"]').value); if (r.ok) refresh(true); else off.querySelector('[data-ref="customMsg2"]').innerHTML = `<span class="bw-err">${esc(r.error)}</span>`; };
          return;
        }
        renderTargets();
        if ($('loadBox')) $('loadBox').style.display = 'flex';
        if ($('loadHint')) $('loadHint').style.display = '';
        if (!R.terrainTouched) $('terrain').checked = haveRaster();
        $('terrainHint').textContent = haveRaster() ? '(your imported / sculpted terrain)' : '(none imported or sculpted: off by default, the maps would be the generated preview)';
        updateSummary();
      }
      function updateSummaryOffline() {
        const wantT = $('terrain').checked;
        $('deltaRow').style.display = TerrainGenerator.deltaLayer ? '' : 'none';
        $('worldHint').textContent = `(${GameExport.describeWorldSize(State.get())}; the .zip goes into the templates folder)`;
        $('summary').innerHTML = `The .zip would hold ${Object.keys(GameExport.jsonFiles(ProjectStore.get(), State.get(), { sampleTerrain: wantT || haveRaster() })).length} module file(s)` + ($('world').checked ? ' + world.json' : '') + (wantT ? ' + the three terrain files' + (GameExport.altOverlayPlanned(ProjectStore.get()) ? ' + the alt-biome overlay' : '') : '') + '.';
        if (bossWarn) bossWarn.refresh();
      }

      // ---- events ----
      $('target').addEventListener('change', () => { saveChoice({ target: $('target').value }); renderTargetInfo(); renderDest(); });
      $('dest').addEventListener('change', () => { saveChoice({ dest: $('dest').value }); renderNext(); updateSummary(); $('live').style.display = 'none'; });
      $('delta').addEventListener('change', () => (shared.info && shared.info.available ? updateSummary : updateSummaryOffline)());
      $('terrain').addEventListener('change', () => { R.terrainTouched = true; (shared.info && shared.info.available ? updateSummary : updateSummaryOffline)(); });
      $('modules').addEventListener('change', () => (shared.info && shared.info.available ? updateSummary : updateSummaryOffline)());
      $('world').addEventListener('change', () => (shared.info && shared.info.available ? updateSummary : updateSummaryOffline)());
      $('res').addEventListener('change', () => (shared.info && shared.info.available ? updateSummary : updateSummaryOffline)());
      $('reload').addEventListener('click', () => refresh(true));
      $('customAdd').addEventListener('click', async () => {
        const r = await addCustom($('customPath').value);
        $('customMsg').innerHTML = r.ok ? '<span class="bw-ok">Added.</span>' : `<span class="bw-err">${esc(r.error)}</span>`;
        if (r.ok) {
          $('customPath').value = '';
          const newId = r.data && ((r.data.target && r.data.target.id) || r.data.id);       // the launcher answers { ok, target: {id, ...} }
          await refresh(true);
          if (newId && [...$('target').options].some(o => o.value === newId)) { $('target').value = newId; saveChoice({ target: newId }); renderTargetInfo(); renderDest(); }
        }
      });
      const hubRes = typeof document !== 'undefined' ? document.getElementById('selExportRes') : null;
      if (hubRes && hubRes.value) $('res').value = hubRes.value;

      $('zip').addEventListener('click', async () => {
        $('zip').disabled = true;
        try {
          setStatus('Building the .zip...');
          const n = await downloadZip({ includeTerrain: $('terrain').checked, includeDelta: $('delta').checked, includeWorld: $('world').checked, resolution: parseInt($('res').value, 10), onProgress: p => setStatus(`Building the .zip ${Math.round(p * 100)}%`) });
          setStatus(`${n} files in the .zip: extract it into BepInEx/config/BetterWorlds/.`, 'bw-ok');
        } catch (e) { setStatus('Could not build the .zip: ' + (e && e.message ? e.message : e), 'bw-err'); }
        $('zip').disabled = false;
      });

      $('send').addEventListener('click', async () => {
        const target = selectedTarget(); if (!target) return;
        const dest = selectedDest();
        $('send').disabled = true; $('result').style.display = 'none'; $('result').innerHTML = ''; $('live').style.display = 'none'; $('live').innerHTML = '';
        saveChoice({ target: target.id, dest });
        try {
          setStatus('Building the files...');
          const built = await buildPayload({
            target: target.id, dest, includeTerrain: $('terrain').checked, includeModules: $('modules').checked, includeDelta: $('delta').checked, includeWorld: $('world').checked || dest !== 'templates',
            resolution: parseInt($('res').value, 10), onProgress: p => setStatus(`Building the files ${Math.round(p * 100)}%`)
          });
          setStatus(`Sending ${Object.keys(built.payload.files).length + Object.keys(built.payload.binary).length + Object.keys(built.payload.text).length} file(s) to ${target.name}...`);
          const r = await install(built.payload);
          const box = $('result'); box.style.display = '';
          if (!r.ok) {
            setStatus('');
            box.innerHTML = `<b class="bw-err">Nothing was installed: ${esc(r.error)}</b>` + (r.status ? `<div class="bw-dim">The launcher answered HTTP ${r.status}.</div>` : '') +
              (built.payload.binary['terrain_delta.png'] && /terrain_delta|not (an )?allowed|whitelist|canonical/i.test(r.error) ? '<div class="bw-warn">This launcher may not know terrain_delta.png yet (update betterworlds.py), or untick "Terrain delta" to send the rest.</div>' : '') +
              '<div class="bw-dim">Your project is unchanged. You can retry, pick another target, or use Download .zip.</div>';
          } else {
            setStatus('');
            const d = r.data || {};
            const written = Array.isArray(d.written) ? d.written : [];
            const warnings = Array.isArray(d.warnings) ? d.warnings : [];
            box.innerHTML = `<b class="bw-ok">Installed ${written.length} file(s) into ${esc(target.name)} (${esc(dest === 'templates' ? 'templates' : 'world ' + dest.slice(6))}).</b>` +
              (written.length ? `<ul>${written.map(w => `<li><code>${esc(typeof w === 'string' ? w : (w.path || w.name || JSON.stringify(w)))}</code></li>`).join('')}</ul>` : '') +
              (d.backupDir ? `<div class="bw-dim" style="margin-top:4px;">Previous files were backed up to <code>${esc(d.backupDir)}</code></div>` : '<div class="bw-dim" style="margin-top:4px;">Nothing needed a backup.</div>') +
              (warnings.length ? `<div class="bw-warn" style="margin-top:4px;"><b>Warnings</b><ul>${warnings.map(w => `<li>${esc(w)}</li>`).join('')}</ul></div>` : '') +
              (built.notes.length ? `<div class="bw-dim" style="margin-top:4px;">${built.notes.map(esc).join(' ')}</div>` : '');
            R.last = { built, target, dest };
            offerLive(built, target, dest);
            listTargets(true).then(() => {      // the list is re-read (the worlds' dates changed) but the old one stays valid meanwhile: with it nulled, a Load or Send click in that window did nothing
              if (root.isConnected) { const keepT = $('target').value, keepD = $('dest').value; renderTargets(); $('target').value = keepT; renderTargetInfo(); renderDest(); $('dest').value = keepD; } });
          }
        } catch (e) {
          setStatus('');
          $('result').style.display = ''; $('result').innerHTML = `<b class="bw-err">Could not build the files: ${esc(e && e.message ? e.message : e)}</b>`;
        }
        updateSummary();
      });

      // ---- apply live through the Live Bridge (JSON only; the maps are read from disk by the game) ----
      async function offerLive(built, target, dest) {
        const box = $('live');
        if (!dest.startsWith('world:')) { box.style.display = 'none'; return; }
        const world = selectedWorld();
        box.style.display = ''; box.innerHTML = '<span class="bw-dim">Checking the Live Bridge...</span>';
        const lb = await ensureLiveBridge();
        if (!lb) { box.innerHTML = '<span class="bw-dim">Live apply is not available on this page.</span>'; return; }
        if (!lb.hasToken()) {
          box.innerHTML = '<b>Apply live?</b> <span class="bw-dim">Paste the Live Bridge token (game: F7 > Utilities; needs <code>[LiveBridge] Enabled = true</code>) to push these module files into the running game without a reload.</span>' +
            '<div style="display:flex; gap:6px; margin-top:6px;"><input type="text" data-ref="lbToken" placeholder="token" style="flex:1;"><button type="button" data-ref="lbConnect">Connect</button></div><div data-ref="lbMsg" class="bw-dim"></div>';
          box.querySelector('[data-ref="lbConnect"]').onclick = async () => { await lb.setToken(box.querySelector('[data-ref="lbToken"]').value); offerLive(built, target, dest); };
          return;
        }
        await lb.checkStatus();
        const st = lb.getStatus();
        if (!lb.isConnected() || !st) { box.innerHTML = `<span class="bw-dim">Live Bridge: ${esc(lb.getLastResult() && lb.getLastResult().message || 'not connected')} The files apply the next time the world loads.</span>`; return; }
        if (!st.inWorld) { box.innerHTML = '<span class="bw-dim">The game is at the main menu, so there is nothing to apply live. The files apply the next time the world loads.</span>'; return; }
        const norm = (x) => String(x || '').trim().toLowerCase();
        const same = world && (norm(st.worldName) === norm(world.name) || norm(world.key).startsWith(norm(st.worldName) + '_') || norm(st.worldName) === norm(world.key));
        if (!same) { box.innerHTML = `<span class="bw-dim">The running game has the world <b>${esc(st.worldName)}</b> loaded, not <b>${esc(world ? world.name : dest)}</b>, so live apply is not offered.</span>`; return; }
        const n = Object.keys(built.payload.files).length;
        if (!n) { box.innerHTML = '<span class="bw-dim">Only terrain maps were sent: the game reads them from disk (design mode or the unlock, then reload the world).</span>'; return; }
        box.innerHTML = `<b class="bw-ok">${esc(st.worldName)} is running.</b> <span class="bw-dim">Apply the ${n} module file(s) live now (terrain maps are read from disk by the game).</span><div style="margin-top:6px;"><button type="button" class="bw-primary" data-ref="lbApply">Apply live in the running game</button></div><div data-ref="lbMsg" style="margin-top:4px;"></div>`;
        box.querySelector('[data-ref="lbApply"]').onclick = async () => {
          const res = await lb.syncAll(built.payload.files);
          box.querySelector('[data-ref="lbMsg"]').innerHTML = `<span class="${res.ok ? 'bw-ok' : 'bw-warn'}">${esc(lb.summarizeSync(res))}</span>` + (built.payload.binary['heightmap.png'] ? '<div class="bw-dim">heightmap.png / biomemap.png are not sent over the bridge: the game reads them from disk.</div>' : '');
        };
      }

      // ---- Load from Game ----
      if (canLoad) {
        $('load').addEventListener('click', async () => {
          const target = selectedTarget(); if (!target) return;
          const dest = selectedDest();
          $('loadMsg').innerHTML = '<span class="bw-dim">Reading from the game folder...</span>'; $('loadConfirm').style.display = 'none';
          const r = await fetchWorld(target.id, dest);
          if (!r.ok) { $('loadMsg').innerHTML = `<span class="bw-err">Could not read it: ${esc(r.error)}</span>`; return; }
          const d = r.data || {};
          const files = d.files || {}, text = d.text || {}, binary = d.binary || {}, ewd = d.ewd || null;
          const names = Object.keys(files).concat(Object.keys(text), Object.keys(binary));
          if (ewd && ewd.present && Array.isArray(ewd.files) && ewd.files.length) names.push(`Expand World Data: ${ewd.files.length} yaml file(s)`);
          if (!names.length) { $('loadMsg').innerHTML = `<span class="bw-warn">There is nothing in ${esc(dest === 'templates' ? 'the templates' : 'that world')} to load.</span>`; return; }
          const label = dest === 'templates' ? `${target.name} templates` : ((selectedWorld() || {}).name || dest.slice(6));
          $('loadMsg').innerHTML = '';
          const box = $('loadConfirm'); box.style.display = '';
          box.innerHTML = `<div class="bw-warn"><b>Replace the current project?</b> This loads <b>${names.length}</b> file(s) (${esc(names.join(', '))}) from <b>${esc(label)}</b> and replaces the modules of your current project${(binary['heightmap.png'] ? ' and its terrain' : '')}. Ctrl+Z in the Overview undoes it.</div>` +
            '<div style="display:flex; gap:6px; margin-top:6px;"><button type="button" class="bw-primary" data-ref="loadYes">Replace project</button><button type="button" data-ref="loadNo">Cancel</button></div>';
          box.querySelector('[data-ref="loadNo"]').onclick = () => { box.style.display = 'none'; $('loadMsg').innerHTML = '<span class="bw-dim">Cancelled: nothing changed.</span>'; };
          box.querySelector('[data-ref="loadYes"]').onclick = async () => {
            box.style.display = 'none'; $('loadMsg').innerHTML = '<span class="bw-dim">Loading...</span>';
            try {
              const notes = await window.bwLoadFromGame({ files, text, binary, ewd }, label, { dest, targetName: target.name });
              $('loadMsg').innerHTML = `<span class="bw-ok">Loaded ${esc(label)}.</span> <span class="bw-dim">${esc((notes || []).join('; '))}</span>`;
              updateSummary();
            } catch (e) { $('loadMsg').innerHTML = `<span class="bw-err">Loading failed: ${esc(e && e.message ? e.message : e)}. The project was left as it was.</span>`; }
          };
        });
      }

      // keep the "what will be sent" line (and the delta toggle) current while the project changes
      let summaryTimer = null;
      const onProject = () => {
        if (!root.isConnected) { ProjectStore.removeListener(onProject); State.removeListener(onProject); return; }
        clearTimeout(summaryTimer);
        summaryTimer = setTimeout(() => (shared.info && shared.info.available ? updateSummary : updateSummaryOffline)(), 250);
      };
      ProjectStore.addListener(onProject);
      State.addListener(onProject);          // the world.json line follows the project's radius / edge / layout

      bossWarn = GameExport.mountBossWarning($('boss'), { wantTerrain: () => $('terrain').checked });
      refresh(false);
      return { refresh, root };
    }

    /** Modal around a fresh panel (the NavBar button). */
    function openModal() {
      if (typeof document === 'undefined') return;
      let m = document.getElementById('bw-send-modal');
      if (m) { m.remove(); }
      injectStyle();
      m = document.createElement('div'); m.id = 'bw-send-modal';
      m.innerHTML = '<div class="bw-send-card"><button type="button" class="bw-send-x" title="Close">×</button><div data-ref="host"></div></div>';
      document.body.appendChild(m);
      const close = () => { m.remove(); document.removeEventListener('keydown', onKey, true); };
      const onKey = (e) => { if (e.key === 'Escape') { e.stopPropagation(); close(); } };
      document.addEventListener('keydown', onKey, true);
      m.addEventListener('mousedown', (e) => { if (e.target === m) close(); });
      m.querySelector('.bw-send-x').onclick = close;
      mountPanel(m.querySelector('[data-ref="host"]'), { load: true });
      return m;
    }

    return { detect, listTargets, addCustom, install, fetchWorld, fetchEwd, buildPayload, downloadZip, mountPanel, openModal, b64ToBytes, bytesToB64, readChoice, saveChoice, _shared: shared };
  })();
  // --- 4. Universal Interactive Selection, Lasso, Cut/Copy/Paste & Undo Overlay ---
  class UniversalCanvasOverlay {
    constructor(canvas, container, options = {}) {
      this.canvas = canvas;
      this.container = container;
      this.options = options;
      this.mode = 'draw'; // 'draw' | 'select' | 'lasso' | 'box'
      this.lassoScreenPts = [];
      this.lassoWorldPts = [];
      this.boxStart = null;
      this.boxEnd = null;
      this.isDrawingSelection = false;
      this.isDraggingSelection = false;
      this.dragLastWorld = null;
      this.lastMouseWorld = { wx: 0, wz: 0 };
      this.selectedItems = []; // Array of { kind, data, getPos, setPos, remove, clone }
      this.statusToast = null;
      this._dragSnapshotPending = false;
      this._regionDragsRaster = false;
      this.paintStrokeSessions = 0;

      this.createOverlayCanvas();
      this.bindEvents();
    }

    createOverlayCanvas() {
      const overlay = document.createElement('canvas');
      overlay.width = this.canvas.width;
      overlay.height = this.canvas.height;
      overlay.style.position = 'absolute';
      overlay.style.pointerEvents = 'none';
      overlay.style.zIndex = '50';
      overlay.style.background = 'transparent';
      overlay.style.border = 'none';
      overlay.style.boxShadow = 'none';
      overlay.style.borderRadius = window.getComputedStyle(this.canvas).borderRadius || '50%';
      overlay.className = 'bw-selection-overlay';
      this.overlayCanvas = overlay;
      this.overlayCtx = overlay.getContext('2d');

      const syncPos = () => {
        if (!this.canvas.parentElement) return;
        // The host may resize its canvas after the overlay was created (painter.html does): keep the pixel buffer in step.
        if (overlay.width !== this.canvas.width || overlay.height !== this.canvas.height) {
          overlay.width = this.canvas.width;
          overlay.height = this.canvas.height;
        }
        const cRect = this.canvas.getBoundingClientRect();
        const pRect = this.container.getBoundingClientRect();
        overlay.style.left = (cRect.left - pRect.left) + 'px';
        overlay.style.top = (cRect.top - pRect.top) + 'px';
        overlay.style.width = cRect.width + 'px';
        overlay.style.height = cRect.height + 'px';
      };

      this.container.appendChild(overlay);
      setTimeout(syncPos, 50);
      window.addEventListener('resize', syncPos);
      this.syncPos = syncPos;

      const toast = document.createElement('div');
      toast.style.cssText = 'position:absolute; bottom:20px; left:50%; transform:translateX(-50%); background:rgba(14,22,34,0.95); border:1px solid #38bdf8; color:#fff; padding:7px 16px; border-radius:20px; font-size:0.78rem; font-weight:600; z-index:1200; pointer-events:none; opacity:0; transition:opacity 0.2s; box-shadow:0 6px 20px rgba(0,0,0,0.6);';
      this.container.appendChild(toast);
      this.statusToast = toast;
    }

    showToast(msg) {
      if (!this.statusToast) return;
      this.statusToast.textContent = msg;
      this.statusToast.style.opacity = '1';
      clearTimeout(this._toastTimer);
      this._toastTimer = setTimeout(() => {
        this.statusToast.style.opacity = '0';
      }, 2400);
    }

    screenToWorld(sx, sy) {
      if (this.options.screenToWorld) return this.options.screenToWorld(sx, sy);
      const R = State.get().worldSize || 10000;
      const cx = this.canvas.width / 2;
      const cy = this.canvas.height / 2;
      const scale = cx / R;
      return {
        wx: (sx - cx) / scale,
        wz: -(sy - cy) / scale
      };
    }

    worldToScreen(wx, wz) {
      if (this.options.worldToScreen) return this.options.worldToScreen(wx, wz);
      const R = State.get().worldSize || 10000;
      const cx = this.canvas.width / 2;
      const cy = this.canvas.height / 2;
      const scale = cx / R;
      return {
        sx: cx + wx * scale,
        sy: cy - wz * scale
      };
    }

    // Collect all selectable world entities on the current page (or ProjectStore)
    collectItems() {
      if (typeof this.options.getItems === 'function') {
        return this.options.getItems();
      }
      const items = [];
      const w = window;

      // 1. Mountain Builder `ranges` and `dots`
      if (Array.isArray(w.ranges)) {
        w.ranges.forEach((r) => {
          const pts = r.points || r.nodes || [];
          pts.forEach((d, idx) => {
            items.push({
              kind: 'mountain_dot',
              index: idx,
              data: d,
              getPos: () => ({ wx: d.x, wz: d.z }),
              setPos: (nx, nz) => { d.x = Math.round(nx); d.z = Math.round(nz); r.nodes = r.points = pts; },
              remove: () => { const i = pts.indexOf(d); if (i >= 0) pts.splice(i, 1); },
              clone: (dx, dz) => pts.push({ x: Math.round(d.x + dx), z: Math.round(d.z + dz), height: d.height || 1200 })
            });
          });
        });
      } else if (Array.isArray(w.dots)) {
        w.dots.forEach((d, idx) => {
          items.push({
            kind: 'mountain_dot',
            index: idx,
            data: d,
            getPos: () => ({ wx: d.x, wz: d.z }),
            setPos: (nx, nz) => { d.x = Math.round(nx); d.z = Math.round(nz); },
            remove: () => { const i = w.dots.indexOf(d); if (i >= 0) w.dots.splice(i, 1); },
            clone: (dx, dz) => w.dots.push({ x: Math.round(d.x + dx), z: Math.round(d.z + dz), height: d.height || 1200 })
          });
        });
      }

      // 1B. Ocean Currents `currents`
      if (Array.isArray(w.currents)) {
        w.currents.forEach((cur) => {
          if (Array.isArray(cur.points)) {
            cur.points.forEach((pt, idx) => {
              items.push({
                kind: 'ocean_point',
                current: cur,
                index: idx,
                data: pt,
                getPos: () => ({ wx: pt.x, wz: pt.z }),
                setPos: (nx, nz) => { pt.x = Math.round(nx); pt.z = Math.round(nz); },
                remove: () => { const i = cur.points.indexOf(pt); if (i >= 0) cur.points.splice(i, 1); },
                clone: (dx, dz) => cur.points.push({ x: Math.round(pt.x + dx), z: Math.round(pt.z + dz) })
              });
            });
          }
        });
      }

      // 2. Lake Designer `config.Lakes` + River Outlet Points
      if (w.config && Array.isArray(w.config.Lakes)) {
        w.config.Lakes.forEach((lk, idx) => {
          items.push({
            kind: 'lake',
            index: idx,
            data: lk,
            getPos: () => ({ wx: lk.Center.x, wz: lk.Center.z }),
            setPos: (nx, nz) => { lk.Center.x = Math.round(nx); lk.Center.z = Math.round(nz); },
            remove: () => { const i = w.config.Lakes.indexOf(lk); if (i >= 0) w.config.Lakes.splice(i, 1); },
            clone: (dx, dz) => {
              const copy = deepClone(lk);
              copy.Id = 'lake_' + Math.random().toString(36).slice(2, 8);
              copy.Name = (lk.Name || 'Lake') + ' (Copy)';
              copy.Center.x = Math.round(lk.Center.x + dx);
              copy.Center.z = Math.round(lk.Center.z + dz);
              w.config.Lakes.push(copy);
            }
          });
          if (Array.isArray(lk.OutletPoints)) {
            lk.OutletPoints.forEach((op, oIdx) => {
              items.push({
                kind: 'lake_outlet_point',
                index: oIdx,
                data: op,
                getPos: () => ({ wx: op.x, wz: op.z }),
                setPos: (nx, nz) => { op.x = Math.round(nx); op.z = Math.round(nz); },
                remove: () => { const i = lk.OutletPoints.indexOf(op); if (i >= 0) lk.OutletPoints.splice(i, 1); },
                clone: (dx, dz) => lk.OutletPoints.push({ x: Math.round(op.x + dx), z: Math.round(op.z + dz) })
              });
            });
          }
        });
      }

      // 3. Route Builder `config.Routes` waypoints
      if (w.config && Array.isArray(w.config.Routes)) {
        w.config.Routes.forEach((rt) => {
          if (Array.isArray(rt.Waypoints)) {
            rt.Waypoints.forEach((wp, idx) => {
              items.push({
                kind: 'route_waypoint',
                route: rt,
                index: idx,
                data: wp,
                getPos: () => ({ wx: wp.x, wz: wp.z }),
                setPos: (nx, nz) => { wp.x = Math.round(nx); wp.z = Math.round(nz); },
                remove: () => { const i = rt.Waypoints.indexOf(wp); if (i >= 0) rt.Waypoints.splice(i, 1); },
                clone: (dx, dz) => rt.Waypoints.push({ x: Math.round(wp.x + dx), y: wp.y, z: Math.round(wp.z + dz) })
              });
            });
          }
        });
      }

      // 4. Locations Studio `waymarkers`
      if (Array.isArray(w.waymarkers)) {
        w.waymarkers.forEach((wm, idx) => {
          items.push({
            kind: 'waymarker',
            index: idx,
            data: wm,
            getPos: () => ({
              wx: wm.wx !== undefined ? wm.wx : (wm.x !== undefined ? wm.x : (wm.position?.x || 0)),
              wz: wm.wz !== undefined ? wm.wz : (wm.z !== undefined ? wm.z : (wm.position?.z || 0))
            }),
            setPos: (nx, nz) => {
              wm.wx = Math.round(nx);
              wm.wz = Math.round(nz);
              wm.x = wm.wx;
              wm.z = wm.wz;
              if (wm.position) { wm.position.x = wm.wx; wm.position.z = wm.wz; }
            },
            remove: () => { const i = w.waymarkers.indexOf(wm); if (i >= 0) w.waymarkers.splice(i, 1); },
            clone: (dx, dz) => {
              const cx = (wm.wx !== undefined ? wm.wx : (wm.x || 0)) + dx;
              const cz = (wm.wz !== undefined ? wm.wz : (wm.z || 0)) + dz;
              w.waymarkers.push({
                name: (wm.name || 'Cairn') + ' Copy',
                type: wm.type || 'cairn',
                wx: Math.round(cx),
                wz: Math.round(cz),
                x: Math.round(cx),
                y: (wm.y ?? 0),
                z: Math.round(cz),
                position: { x: Math.round(cx), y: (wm.y ?? 0), z: Math.round(cz) },
                hasBeaconLight: true
              });
            }
          });
        });
      }

      // 5. Town Builder `fittedLots`
      if (Array.isArray(w.fittedLots)) {
        w.fittedLots.forEach((lot, idx) => {
          items.push({
            kind: 'town_lot',
            index: idx,
            data: lot,
            getPos: () => ({ wx: lot.x, wz: lot.z }),
            setPos: (nx, nz) => { lot.x = Math.round(nx); lot.z = Math.round(nz); },
            remove: () => { const i = w.fittedLots.indexOf(lot); if (i >= 0) w.fittedLots.splice(i, 1); },
            clone: (dx, dz) => w.fittedLots.push({ bp: lot.bp, x: Math.round(lot.x + dx), z: Math.round(lot.z + dz), rot: lot.rot })
          });
        });
      }

      // 6. Weather Radar `squalls` and `weatherPatterns`
      if (Array.isArray(w.weatherPatterns)) {
        w.weatherPatterns.forEach((pat) => {
          if (Array.isArray(pat.points)) {
            pat.points.forEach((pt, idx) => {
              items.push({
                kind: 'weather_pattern_point',
                pattern: pat,
                index: idx,
                data: pt,
                getPos: () => ({ wx: pt.x, wz: pt.z }),
                setPos: (nx, nz) => { pt.x = Math.round(nx); pt.z = Math.round(nz); },
                remove: () => { const i = pat.points.indexOf(pt); if (i >= 0) pat.points.splice(i, 1); },
                clone: (dx, dz) => pat.points.push({ x: Math.round(pt.x + dx), z: Math.round(pt.z + dz) })
              });
            });
          }
        });
      }
      if (Array.isArray(w.squalls)) {
        w.squalls.forEach((sq, idx) => {
          items.push({
            kind: 'squall',
            index: idx,
            data: sq,
            getPos: () => ({ wx: sq.x, wz: sq.z }),
            setPos: (nx, nz) => { sq.x = Math.round(nx); sq.z = Math.round(nz); },
            remove: () => { const i = w.squalls.indexOf(sq); if (i >= 0) w.squalls.splice(i, 1); },
            clone: (dx, dz) => w.squalls.push(Object.assign({}, deepClone(sq), { id: 'sq_' + Date.now(), x: Math.round(sq.x + dx), z: Math.round(sq.z + dz) }))
          });
        });
      }

      // 7. Spawns Studio `spawnZones`
      if (Array.isArray(w.spawnZones)) {
        w.spawnZones.forEach((zn, idx) => {
          items.push({
            kind: 'spawn_zone',
            index: idx,
            data: zn,
            getPos: () => ({ wx: zn.x, wz: zn.z }),
            setPos: (nx, nz) => { zn.x = Math.round(nx); zn.z = Math.round(nz); },
            remove: () => { const i = w.spawnZones.indexOf(zn); if (i >= 0) w.spawnZones.splice(i, 1); },
            clone: (dx, dz) => w.spawnZones.push(Object.assign({}, deepClone(zn), { id: 'sp_' + Date.now(), x: Math.round(zn.x + dx), z: Math.round(zn.z + dz) }))
          });
        });
      }

      // 8. Flora Studio `floraZones`
      if (Array.isArray(w.floraZones)) {
        w.floraZones.forEach((zn, idx) => {
          items.push({
            kind: 'flora_zone',
            index: idx,
            data: zn,
            getPos: () => ({ wx: zn.x, wz: zn.z }),
            setPos: (nx, nz) => { zn.x = Math.round(nx); zn.z = Math.round(nz); },
            remove: () => { const i = w.floraZones.indexOf(zn); if (i >= 0) w.floraZones.splice(i, 1); },
            clone: (dx, dz) => w.floraZones.push(Object.assign({}, deepClone(zn), { id: 'fl_' + Date.now(), x: Math.round(zn.x + dx), z: Math.round(zn.z + dz) }))
          });
        });
      }

      // 9. Optional ProjectStore fallback. Opt-in per page (options.storeFallback = ['towns','routes']) so a studio never
      //    silently selects, moves or deletes another studio's data.
      const fb = Array.isArray(this.options.storeFallback) ? this.options.storeFallback : null;
      if (fb && typeof ProjectStore !== 'undefined' && ProjectStore.get) {
        const proj = ProjectStore.get();
        if (proj) {
          // Towns
          if (fb.includes('towns') && Array.isArray(proj.towns?.Towns) && (!Array.isArray(w.fittedLots) || w.fittedLots.length === 0)) {
            proj.towns.Towns.forEach((tw, idx) => {
              items.push({
                kind: 'town',
                index: idx,
                data: tw,
                getPos: () => {
                  const c = tw.Center || tw.center || tw.Position || tw.position || tw;
                  return { wx: c.x ?? c.X ?? 0, wz: c.z ?? c.Z ?? 0 };
                },
                setPos: (nx, nz) => {
                  const curX = tw.Center?.x ?? tw.x ?? 0;
                  const curZ = tw.Center?.z ?? tw.z ?? 0;
                  const dx = Math.round(nx) - curX;
                  const dz = Math.round(nz) - curZ;
                  const updatePt = (pt) => {
                    if (!pt) return;
                    if (pt.x !== undefined) pt.x = Math.round(pt.x + dx);
                    if (pt.X !== undefined) pt.X = Math.round(pt.X + dx);
                    if (pt.z !== undefined) pt.z = Math.round(pt.z + dz);
                    if (pt.Z !== undefined) pt.Z = Math.round(pt.Z + dz);
                  };
                  updatePt(tw.Center);
                  updatePt(tw.center);
                  updatePt(tw.Position);
                  updatePt(tw.position);
                  if (tw.x !== undefined) tw.x = Math.round(tw.x + dx);
                  if (tw.z !== undefined) tw.z = Math.round(tw.z + dz);
                  const bList = Array.isArray(tw.Buildings) ? tw.Buildings : (Array.isArray(tw.buildings) ? tw.buildings : []);
                  bList.forEach(b => {
                    updatePt(b.Position);
                    updatePt(b.position);
                    if (b.x !== undefined && b.z !== undefined && !b.Offset) {
                      b.x = Math.round(b.x + dx);
                      b.z = Math.round(b.z + dz);
                    }
                  });
                },
                remove: () => { const i = proj.towns.Towns.indexOf(tw); if (i >= 0) proj.towns.Towns.splice(i, 1); },
                clone: (dx, dz) => {
                  const copy = deepClone(tw);
                  copy.TownName = (tw.TownName || 'Town') + ' (Copy)';
                  if (copy.Center) { copy.Center.x = Math.round(copy.Center.x + dx); copy.Center.z = Math.round(copy.Center.z + dz); }
                  proj.towns.Towns.push(copy);
                }
              });
            });
          }

          // Routes
          if (fb.includes('routes') && Array.isArray(proj.routes?.Routes) && (!w.config || !Array.isArray(w.config.Routes))) {
            proj.routes.Routes.forEach(rt => {
              if (Array.isArray(rt.Waypoints)) {
                rt.Waypoints.forEach((wp, idx) => {
                  items.push({
                    kind: 'route_waypoint',
                    route: rt,
                    index: idx,
                    data: wp,
                    getPos: () => {
                      const c = wp.Position || wp.position || wp;
                      return { wx: c.x ?? c.X ?? 0, wz: c.z ?? c.Z ?? 0 };
                    },
                    setPos: (nx, nz) => {
                      const c = wp.Position || wp;
                      if (c.x !== undefined) c.x = Math.round(nx);
                      if (c.X !== undefined) c.X = Math.round(nx);
                      if (c.z !== undefined) c.z = Math.round(nz);
                      if (c.Z !== undefined) c.Z = Math.round(nz);
                      if (wp.x !== undefined) wp.x = Math.round(nx);
                      if (wp.z !== undefined) wp.z = Math.round(nz);
                    },
                    remove: () => { const i = rt.Waypoints.indexOf(wp); if (i >= 0) rt.Waypoints.splice(i, 1); },
                    clone: (dx, dz) => rt.Waypoints.push({ x: Math.round(wp.x + dx), y: wp.y, z: Math.round(wp.z + dz) })
                  });
                });
              }
            });
          }
        }
      }

      return items;
    }

    refreshHost() {
      if (typeof this.options.onRefresh === 'function') this.options.onRefresh();
      if (typeof window.draw === 'function') window.draw();
      // NOT window.render(): in the sub-studios `render` IS the requestAnimationFrame loop, and calling it starts another endless loop every time.
      // Those loops already repaint every frame, so the next frame shows the change.
      if (typeof window.drawMap === 'function') window.drawMap();
      if (typeof window.updateUI === 'function') window.updateUI();
      if (typeof window.updateSim === 'function') window.updateSim();
      if (typeof window.drawOverview === 'function') window.drawOverview();
      this.drawOverlay();
    }

    setMode(newMode) {
      this.mode = newMode;
      if (this.toolbarEl) {
        this.toolbarEl.querySelectorAll('[data-bw-tool]').forEach(btn => {
          btn.classList.toggle('active', btn.dataset.bwTool === newMode);
        });
      }
      this.canvas.style.cursor = newMode === 'select' ? 'move' : 'crosshair';
      if (newMode === 'paint') {
        const sw = (WorldPalette && WorldPalette.getSwatch) ? WorldPalette.getSwatch(this.activePaintSwatch || 'meadows') : { label: 'Meadows' };
        this.showToast(`🎨 Paint Brush: ${sw.label} (Radius: ${this.paintBrushRadius || 450}m)`);
      } else {
        this.showToast(`Tool: ${newMode.toUpperCase()}`);
      }
      this.drawOverlay();
    }

    setPaintSwatch(swatchId) {
      this.activePaintSwatch = swatchId;
      const sw = (WorldPalette && WorldPalette.getSwatch) ? WorldPalette.getSwatch(swatchId) : { id: swatchId, label: swatchId, color: '#4ADE80' };
      if (this.toolbarEl) {
        const dot = this.toolbarEl.querySelector('#bw-active-swatch-dot');
        if (dot) dot.style.background = sw.color;
        this.toolbarEl.querySelectorAll('.bw-pal-swatch').forEach(el => {
          el.classList.toggle('active', el.dataset.swatch === swatchId);
        });
      }
      this.setMode('paint');
    }

    fillLassoWithPaint() {
      if (!this.lassoWorldPts || this.lassoWorldPts.length < 3) {
        this.showToast('Draw a Lasso (L) or Box (M) region first to fill!');
        return;
      }
      const sw = (WorldPalette && WorldPalette.getSwatch) ? WorldPalette.getSwatch(this.activePaintSwatch || 'meadows') : { id: 'meadows', label: 'Meadows', color: '#4ADE80' };
      StudioDiag.mark('info', 'fillLassoWithPaint.vertices', { count: this.lassoWorldPts.length });
      ProjectStore.snapshot();
      const proj = ProjectStore.get();
      if (!Array.isArray(proj.paintStrokes)) proj.paintStrokes = [];
      proj.paintStrokes.push({
        id: 'paint_poly_' + Date.now(),
        swatchId: sw.id,
        color: sw.color,
        polygon: deepClone(this.lassoWorldPts)
      });
      TerrainGenerator.invalidateCache();
      ProjectStore.save();
      this.refreshHost();
      this.showToast(`🎨 Filled Lasso Region with ${sw.label}`);
    }

    clearPaintStrokes() {
      const proj = ProjectStore.get();
      if (!Array.isArray(proj.paintStrokes) || proj.paintStrokes.length === 0) return;
      ProjectStore.snapshot();
      proj.paintStrokes = [];
      TerrainGenerator.invalidateCache();
      ProjectStore.save();
      this.refreshHost();
      this.showToast('🧹 Cleared painted biome/water strokes');
    }

    triggerNewItem() {
      this.setMode('draw');
      if (typeof this.options.onNewItem === 'function') {
        this.options.onNewItem();
      } else if (typeof window.onBwNewItem === 'function') {
        window.onBwNewItem();
      } else {
        this.showToast('➕ Ready to plot on canvas (Click map to place)');
      }
      this.refreshHost();
    }

    /** Backdrop caches follow data, not pixels: call after any entity-only change. */
    invalidateBackdrop() {
      TerrainGenerator.invalidateCache();
    }

    _isTyping() {
      const ae = document.activeElement;
      if (!ae) return false;
      if (['INPUT', 'TEXTAREA', 'SELECT'].includes(ae.tagName)) return true;
      return !!ae.isContentEditable;
    }

    _modalOpen() {
      const m = document.getElementById('newWorldModal');
      return !!(m && m.style.display === 'flex');
    }

    _regionPoly() {
      return (this.lassoWorldPts && this.lassoWorldPts.length >= 3) ? this.lassoWorldPts : null;
    }

    _beginDrag(w) {
      this.isDraggingSelection = true;
      this.dragStartWorld = { wx: w.wx, wz: w.wz };
      this.dragLastWorld = w;
      this._dragSnapshotPending = true;
      const poly = this._regionPoly();
      this.dragOriginPoly = poly ? deepClone(poly) : null;
      this._dragOrigPos = this.selectedItems.map(it => it.getPos());
      TerrainGenerator.deferRegen = true;
    }

    bindEvents() {
      const L = (target, type, fn, opts) => { target.addEventListener(type, fn, opts); (this._listeners = this._listeners || []).push([target, type, fn, opts]); };
      this._spaceDown = false;

      // Capture phase on the canvas so Paint / Lasso / Box / Select intercept before the page's own click handler.
      L(this.canvas, 'mousedown', (e) => {
        // Pan gestures (middle button, Alt-drag, Space-drag) belong to UniversalCanvasZoom: never swallow them.
        if (e.button !== 0 || e.altKey || this._spaceDown) return;
        if (this.mode === 'draw') return;
        this.syncPos();
        const rect = this.canvas.getBoundingClientRect();
        const sx = (e.clientX - rect.left) * (this.canvas.width / rect.width);
        const sy = (e.clientY - rect.top) * (this.canvas.height / rect.height);
        const w = this.screenToWorld(sx, sy);

        if (this.mode === 'paint') {
          e.stopImmediatePropagation();
          e.preventDefault();
          ProjectStore.snapshot();
          const proj = ProjectStore.get();
          if (!Array.isArray(proj.paintStrokes)) proj.paintStrokes = [];
          const sw = (WorldPalette && WorldPalette.getSwatch) ? WorldPalette.getSwatch(this.activePaintSwatch || 'meadows') : { id: 'meadows', color: '#4ADE80' };
          this._activeStroke = {
            id: 'paint_' + Date.now(),
            swatchId: sw.id,
            color: sw.color,
            radius: this.paintBrushRadius || 450,
            points: [{ x: Math.round(w.wx), z: Math.round(w.wz) }]
          };
          proj.paintStrokes.push(this._activeStroke);
          this.isPaintingStroke = true;
          TerrainGenerator.deferRegen = true;      // one regeneration when the stroke ends, not one per point
          this.drawOverlay();
          return;
        }

        if (this.mode === 'lasso') {
          e.stopImmediatePropagation();
          e.preventDefault();
          this.isDrawingSelection = true;
          this.lassoScreenPts = [{ sx, sy }];
          this.lassoWorldPts = [{ x: w.wx, z: w.wz }];
          this.drawOverlay();
          return;
        }

        if (this.mode === 'box') {
          e.stopImmediatePropagation();
          e.preventDefault();
          this.isDrawingSelection = true;
          this.boxStart = { sx, sy, wx: w.wx, wz: w.wz };
          this.boxEnd = { sx, sy, wx: w.wx, wz: w.wz };
          this.drawOverlay();
          return;
        }

        if (this.mode === 'select') {
          e.stopImmediatePropagation();
          e.preventDefault();
          const items = this.collectItems();
          let hit = null;
          let bestDist = 22;
          for (const it of items) {
            const p = it.getPos();
            const sp = this.worldToScreen(p.wx, p.wz);
            const d = Math.hypot(sp.sx - sx, sp.sy - sy);
            if (d < bestDist) { bestDist = d; hit = it; }
          }
          const region = this._regionPoly();
          const clickedInRegion = !!(region && isPointInPolygon2D(w.wx, w.wz, region));

          if (hit) {
            const idx = this.selectedItems.findIndex(s => s.data === hit.data);
            if (e.shiftKey) {
              if (idx >= 0) this.selectedItems.splice(idx, 1);          // toggle: never the same item twice
              else this.selectedItems.push(hit);
            } else if (idx < 0) {
              // Clicking an entity that is not part of the selection replaces it, region included, so the region's
              // terrain is never dragged along with an unrelated item.
              this.selectedItems = [hit];
              this.lassoWorldPts = []; this.lassoScreenPts = [];
            }
            if (!(e.shiftKey && idx >= 0)) {
              this._beginDrag(w);
              this.showToast(`Selected ${this.selectedItems.length} item(s) — drag to move, R to rotate, Ctrl+C/X/V or Del`);
            }
          } else if (clickedInRegion) {
            this._beginDrag(w);
          } else if (!e.shiftKey) {
            this.selectedItems = [];
            this.lassoScreenPts = [];
            this.lassoWorldPts = [];
          }
          this.drawOverlay();
          return;
        }
      }, true);

      // Block the page's click when a tool mode owns the mouse
      L(this.canvas, 'click', (e) => {
        if (this.mode !== 'draw' && e.button === 0 && !e.altKey && !this._spaceDown) {
          e.stopImmediatePropagation();
          e.preventDefault();
        }
      }, true);

      L(window, 'mousemove', (e) => {
        const rect = this.canvas.getBoundingClientRect();
        const sx = (e.clientX - rect.left) * (this.canvas.width / rect.width);
        const sy = (e.clientY - rect.top) * (this.canvas.height / rect.height);
        if (sx >= 0 && sx <= this.canvas.width && sy >= 0 && sy <= this.canvas.height) {
          this.lastMouseWorld = this.screenToWorld(sx, sy);
        }

        if (this.isPaintingStroke && this.mode === 'paint' && this._activeStroke) {
          const w = this.screenToWorld(sx, sy);
          const pts = this._activeStroke.points;
          const last = pts[pts.length - 1];
          if (!last || Math.hypot(w.wx - last.x, w.wz - last.z) > (this._activeStroke.radius || 450) * 0.25) {
            pts.push({ x: Math.round(w.wx), z: Math.round(w.wz) });
            delete this._activeStroke._aabb;
            this.drawOverlay();           // the in-progress stroke is drawn on the overlay; no backdrop regeneration
          }
          return;
        }

        if (this.isDrawingSelection && this.mode === 'lasso') {
          // Decimated by screen distance (like the paint brush's own stroke points): an undecimated lasso picks up one
          // vertex per mousemove, so a slow multi-second drag could leave a polygon with thousands of points. Every
          // later render that samples paint strokes does an O(vertices) point-in-polygon test per pixel per stroke, so
          // that polygon would make every repaint of every open canvas (thumbnail, overview, the painter itself) slower
          // forever after - the LASSO_MIN_PX gap plus the LASSO_MAX_POINTS cap keep that bounded.
          const lastS = this.lassoScreenPts[this.lassoScreenPts.length - 1];
          if (lastS && Math.hypot(sx - lastS.sx, sy - lastS.sy) < 4) { this.drawOverlay(); return; }
          if (this.lassoScreenPts.length >= 2000) { this.drawOverlay(); return; }
          const w = this.screenToWorld(sx, sy);
          this.lassoScreenPts.push({ sx, sy });
          this.lassoWorldPts.push({ x: w.wx, z: w.wz });
          this.drawOverlay();
        } else if (this.isDrawingSelection && this.mode === 'box') {
          const w = this.screenToWorld(sx, sy);
          this.boxEnd = { sx, sy, wx: w.wx, wz: w.wz };
          this.drawOverlay();
        } else if (this.isDraggingSelection && this.dragLastWorld) {
          const w = this.screenToWorld(sx, sy);
          const totalDx = w.wx - this.dragStartWorld.wx;
          const totalDz = w.wz - this.dragStartWorld.wz;
          if (this._dragSnapshotPending) {
            if (Math.hypot(totalDx, totalDz) < 0.5) return;
            ProjectStore.snapshot();            // one undo point, taken when the drag really starts
            this._dragSnapshotPending = false;
          }
          this.dragLastWorld = w;
          // Absolute from the drag start: no accumulated rounding, no items stuck at high zoom.
          this.selectedItems.forEach((it, i) => {
            const o = this._dragOrigPos[i];
            if (o) it.setPos(o.wx + totalDx, o.wz + totalDz);
          });
          if (this.dragOriginPoly) this.lassoWorldPts = this.dragOriginPoly.map(p => ({ x: p.x + totalDx, z: p.z + totalDz }));
          ProjectStore.touch();
          this.refreshHost();
        }
      });

      L(window, 'mouseup', () => {
        if (this.isPaintingStroke) {
          this.isPaintingStroke = false;
          if (this._activeStroke) delete this._activeStroke._aabb;
          this._activeStroke = null;
          TerrainGenerator.deferRegen = false;
          TerrainGenerator.invalidateCache();
          ProjectStore.save();
          this.refreshHost();
        }
        if (this.isDrawingSelection) {
          this.isDrawingSelection = false;
          if (this.mode === 'lasso' && this.lassoWorldPts.length >= 3) {
            const poly = this.lassoWorldPts;
            this.selectedItems = this.collectItems().filter(it => { const p = it.getPos(); return isPointInPolygon2D(p.wx, p.wz, poly); });
            this.setMode('select');
            this.showToast(`Lasso selected map region & ${this.selectedItems.length} item(s)`);
          } else if (this.mode === 'box' && this.boxStart && this.boxEnd) {
            const minX = Math.min(this.boxStart.wx, this.boxEnd.wx);
            const maxX = Math.max(this.boxStart.wx, this.boxEnd.wx);
            const minZ = Math.min(this.boxStart.wz, this.boxEnd.wz);
            const maxZ = Math.max(this.boxStart.wz, this.boxEnd.wz);
            if (maxX - minX < 20 || maxZ - minZ < 20) {
              this.lassoWorldPts = []; this.lassoScreenPts = [];
              this.showToast('Box too small: drag a larger area');
            } else {
              this.lassoWorldPts = [{ x: minX, z: minZ }, { x: maxX, z: minZ }, { x: maxX, z: maxZ }, { x: minX, z: maxZ }];
              this.selectedItems = this.collectItems().filter(it => { const p = it.getPos(); return p.wx >= minX && p.wx <= maxX && p.wz >= minZ && p.wz <= maxZ; });
              this.setMode('select');
              this.showToast(`Box selected map region & ${this.selectedItems.length} item(s)`);
            }
          }
          this.drawOverlay();
        }
        if (this.isDraggingSelection) {
          this.isDraggingSelection = false;
          TerrainGenerator.deferRegen = false;
          const moved = !this._dragSnapshotPending;       // snapshot flag still pending = the pointer never moved
          if (moved && this.dragStartWorld && this.dragLastWorld) {
            const totalDx = this.dragLastWorld.wx - this.dragStartWorld.wx;
            const totalDz = this.dragLastWorld.wz - this.dragStartWorld.wz;
            const src = this.dragOriginPoly;
            if (Math.hypot(totalDx, totalDz) > 10 && src && src.length >= 3) {
              const strokes = getPaintStrokesInRegion(ProjectStore.get(), src);
              const newPoly = TerrainGenerator.moveMapRegion(src, totalDx, totalDz, State.get());
              if (newPoly) this.lassoWorldPts = newPoly;
              translatePaintStrokes(strokes, Math.round(totalDx), Math.round(totalDz));
              this.showToast(`Moved map region & ${this.selectedItems.length} item(s)`);
            }
            TerrainGenerator.invalidateCache();
            ProjectStore.save();
            this.refreshHost();
          }
          this._dragSnapshotPending = false;
          this.dragStartWorld = null;
          this.dragOriginPoly = null;
        }
      });

      L(window, 'keydown', (e) => {
        if (e.code === 'Space' && !this._isTyping()) { this._spaceDown = true; window.__bwSpaceDown = true; }
        if (this.options.disableKeys || e.defaultPrevented) return;
        if (this._isTyping() || this._modalOpen()) return;
        const ctrl = e.ctrlKey || e.metaKey;
        const key = e.key.toLowerCase();

        if (ctrl && key === 'c') { e.preventDefault(); this.copySelection(); }
        else if (ctrl && key === 'x') { e.preventDefault(); this.cutSelection(); }
        else if (ctrl && key === 'v') { e.preventDefault(); this.pasteSelection(); }
        else if (ctrl && key === 'z' && !e.shiftKey) { e.preventDefault(); this.undo(); }
        else if (ctrl && (key === 'y' || (key === 'z' && e.shiftKey))) { e.preventDefault(); this.redo(); }
        else if (e.key === 'Delete' || e.key === 'Backspace') {
          const ae = document.activeElement;
          const bodyFocus = !ae || ae === document.body || ae === this.canvas;
          if (bodyFocus && (this.selectedItems.length > 0 || this._regionPoly())) {
            e.preventDefault();
            this.deleteSelection();
          }
        } else if (!ctrl && !e.altKey) {
          if (key === 'n') { e.preventDefault(); this.triggerNewItem(); }
          else if (key === 'r') { e.preventDefault(); this.rotateSelection(e.shiftKey ? -45 : 45); }
          else if (key === 'b') this.setMode('paint');
          else if (key === 'v') this.setMode('select');
          else if (key === 'a') this.setMode('draw');
          else if (key === 'l') this.setMode('lasso');
          else if (key === 'm') this.setMode('box');
        }
      });
      L(window, 'keyup', (e) => { if (e.code === 'Space') { this._spaceDown = false; window.__bwSpaceDown = false; } });
      L(window, 'blur', () => { this._spaceDown = false; window.__bwSpaceDown = false; });
    }

    /** Remove every listener / element this overlay added (pages that rebuild their toolbar can call it). */
    destroy() {
      (this._listeners || []).forEach(([t, ty, fn, o]) => t.removeEventListener(ty, fn, o));
      this._listeners = [];
      window.removeEventListener('resize', this.syncPos);
      if (this.overlayCanvas && this.overlayCanvas.parentNode) this.overlayCanvas.parentNode.removeChild(this.overlayCanvas);
      if (this.statusToast && this.statusToast.parentNode) this.statusToast.parentNode.removeChild(this.statusToast);
    }

    /** Centre of rotation shared by the terrain raster AND the entities: centre of the box around the region and all selected items. */
    _selectionPivot() {
      let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
      const add = (x, z) => { if (x < minX) minX = x; if (x > maxX) maxX = x; if (z < minZ) minZ = z; if (z > maxZ) maxZ = z; };
      const region = this._regionPoly();
      if (region) region.forEach(p => add(p.x, p.z));
      this.selectedItems.forEach(it => { const p = it.getPos(); add(p.wx, p.wz); });
      if (!Number.isFinite(minX)) return null;
      return { x: (minX + maxX) / 2, z: (minZ + maxZ) / 2 };
    }

    copySelection() {
      const region = this._regionPoly();
      if (this.selectedItems.length === 0 && !region) {
        this.showToast('Nothing selected to copy (Use Lasso [L], Box [M], or Select [V])');
        return;
      }
      let cx = 0, cz = 0;
      const serialized = this.selectedItems.map(it => {
        const p = it.getPos();
        cx += p.wx; cz += p.wz;
        return { kind: it.kind, wx: p.wx, wz: p.wz, data: deepClone(it.data) };
      });
      if (serialized.length > 0) { cx /= serialized.length; cz /= serialized.length; }
      else if (region) { const b = TerrainGenerator._polyBounds(region); cx = b.cx; cz = b.cz; }

      // Non-mutating: copying never touches or creates the terrain raster.
      const mapChunk = region ? TerrainGenerator.extractMapChunk(region, State.get()) : null;
      const strokes = region ? getPaintStrokesInRegion(ProjectStore.get(), region).map(s => deepClone(s)) : [];

      this._localClipboard = {
        center: { wx: cx, wz: cz }, items: serialized, itemsRef: this.selectedItems.slice(),
        lassoPolygon: region ? deepClone(region) : null, mapChunk, paintStrokes: strokes
      };
      ProjectStore.setClipboard({
        center: { wx: cx, wz: cz }, items: serialized, lassoPolygon: region ? deepClone(region) : null, mapChunk, paintStrokes: strokes
      });
      this.showToast(`📋 Copied ${mapChunk ? 'map region & ' : ''}${serialized.length} item(s) to clipboard`);
    }

    cutSelection() {
      const region = this._regionPoly();
      if (this.selectedItems.length === 0 && !region) {
        this.showToast('Nothing selected to cut');
        return;
      }
      this.copySelection();
      this._eraseSelection('Cut');
    }

    deleteSelection() {
      const region = this._regionPoly();
      if (this.selectedItems.length === 0 && !region) {
        this.showToast('Nothing selected to delete');
        return;
      }
      this._eraseSelection('Erased');
    }

    _eraseSelection(verb) {
      const region = this._regionPoly();
      ProjectStore.snapshot();
      if (region) {
        const strokes = getPaintStrokesInRegion(ProjectStore.get(), region);
        TerrainGenerator.clearMapRegion(region, State.get());
        if (strokes.length) ProjectStore.get().paintStrokes = ProjectStore.get().paintStrokes.filter(s => !strokes.includes(s));
        this.lassoScreenPts = [];
        this.lassoWorldPts = [];
      }
      const count = this.selectedItems.length;
      this.selectedItems.forEach(it => it.remove && it.remove());
      this.selectedItems = [];
      TerrainGenerator.invalidateCache();
      ProjectStore.save();
      this.refreshHost();
      this.showToast(`${verb === 'Cut' ? '✂️ Cut' : '🗑️ Erased'} ${region ? 'map region to ocean & ' : ''}${count} item(s)`);
    }

    rotateSelection(angleDeg = 45) {
      const region = this._regionPoly();
      if (this.selectedItems.length === 0 && !region) {
        this.showToast('Nothing selected to rotate (Use Lasso [L] or Select [V])');
        return;
      }
      const pivot = this._selectionPivot();
      ProjectStore.snapshot();
      const rad = (angleDeg * Math.PI) / 180;
      const cos = Math.cos(rad), sin = Math.sin(rad);
      const rotatePt = (px, pz) => {
        const ox = px - pivot.x, oz = pz - pivot.z;
        return { x: Math.round(pivot.x + ox * cos - oz * sin), z: Math.round(pivot.z + ox * sin + oz * cos) };
      };
      if (region) {
        const strokes = getPaintStrokesInRegion(ProjectStore.get(), region);
        const rotPoly = TerrainGenerator.rotateMapRegion(region, angleDeg, State.get(), pivot);
        if (rotPoly) this.lassoWorldPts = rotPoly;
        strokes.forEach(s => {
          (s.points || s.polygon || []).forEach(pt => { const r = rotatePt(pt.x, pt.z); pt.x = r.x; pt.z = r.z; });
          delete s._aabb;
        });
      }
      this.selectedItems.forEach(it => {
        const p = it.getPos();
        const r = rotatePt(p.wx, p.wz);
        it.setPos(r.x, r.z);
      });
      TerrainGenerator.invalidateCache();
      ProjectStore.save();
      this.refreshHost();
      this.showToast(`🔄 Rotated ${region ? 'map region & ' : ''}${this.selectedItems.length} item(s) ${angleDeg}°`);
    }

    pasteSelection() {
      const clip = this._localClipboard || ProjectStore.getClipboard();
      if (!clip || (!clip.items?.length && !clip.lassoPolygon?.length && !clip.mapChunk)) {
        this.showToast('Clipboard is empty');
        return;
      }
      const target = this.lastMouseWorld || { wx: clip.center.wx + 400, wz: clip.center.wz - 400 };
      const dx = (target.wx - clip.center.wx) || 400;
      const dz = (target.wz - clip.center.wz) || -400;
      const haveRefs = !!(this._localClipboard && this._localClipboard.itemsRef && this._localClipboard.itemsRef.length);
      const haveTerrain = !!(clip.mapChunk && clip.mapChunk.mask);
      if (!haveRefs && !haveTerrain && !(clip.paintStrokes && clip.paintStrokes.length)) {
        this.showToast('This clipboard came from another tab/page: copy again in this page (terrain and entities cannot be shared across pages)');
        return;
      }
      ProjectStore.snapshot();
      if (haveTerrain) {
        const newPoly = TerrainGenerator.pasteMapChunk(clip.mapChunk, target.wx, target.wz, State.get());
        if (newPoly) this.lassoWorldPts = newPoly;
      }
      if (haveRefs) this._localClipboard.itemsRef.forEach(it => { if (it.clone) it.clone(dx, dz); });
      if (Array.isArray(clip.paintStrokes) && clip.paintStrokes.length) {
        const proj = ProjectStore.get();
        clip.paintStrokes.forEach(s => {
          const c = deepClone(s);
          c.id = 'paint_copy_' + Date.now() + '_' + Math.random().toString(36).slice(2, 6);
          const odx = Math.round(target.wx - clip.center.wx), odz = Math.round(target.wz - clip.center.wz);
          (c.points || c.polygon || []).forEach(pt => { pt.x = Math.round(pt.x + odx); pt.z = Math.round(pt.z + odz); });
          proj.paintStrokes.push(c);
        });
      }
      TerrainGenerator.invalidateCache();
      ProjectStore.save();
      this.refreshHost();
      this.setMode('select');
      this.showToast(`📌 Pasted ${haveTerrain ? 'map region & ' : ''}items`);
    }

    undo() {
      if (ProjectStore.undo()) {
        this.selectedItems = []; this.lassoWorldPts = []; this.lassoScreenPts = [];
        TerrainGenerator.invalidateCache();
        this.refreshHost();
        this.showToast('↩️ Undo');
      } else {
        this.showToast('Nothing to undo');
      }
    }

    redo() {
      if (ProjectStore.redo()) {
        this.selectedItems = []; this.lassoWorldPts = []; this.lassoScreenPts = [];
        TerrainGenerator.invalidateCache();
        this.refreshHost();
        this.showToast('↪️ Redo');
      } else {
        this.showToast('Nothing to redo');
      }
    }

    drawOverlay() {
      if (!this.overlayCtx) return;
      if (this.overlayCanvas.width !== this.canvas.width || this.overlayCanvas.height !== this.canvas.height) this.syncPos();
      const ctx = this.overlayCtx;
      ctx.clearRect(0, 0, this.overlayCanvas.width, this.overlayCanvas.height);

      // 0. In-progress paint stroke (drawn here so painting never regenerates the terrain backdrop)
      if (this.isPaintingStroke && this._activeStroke && this._activeStroke.points.length) {
        const s = this._activeStroke;
        const pxPerM = Math.abs(this.worldToScreen(1, 0).sx - this.worldToScreen(0, 0).sx);
        ctx.save();
        ctx.lineCap = 'round'; ctx.lineJoin = 'round';
        ctx.lineWidth = Math.max(3, (s.radius || 450) * 2 * pxPerM);
        ctx.strokeStyle = s.color || '#4ade80';
        ctx.fillStyle = s.color || '#4ade80';
        ctx.globalAlpha = 0.7;
        if (s.points.length === 1) {
          const sp = this.worldToScreen(s.points[0].x, s.points[0].z);
          ctx.beginPath(); ctx.arc(sp.sx, sp.sy, ctx.lineWidth / 2, 0, Math.PI * 2); ctx.fill();
        } else {
          ctx.beginPath();
          s.points.forEach((pt, i) => { const sp = this.worldToScreen(pt.x, pt.z); if (i === 0) ctx.moveTo(sp.sx, sp.sy); else ctx.lineTo(sp.sx, sp.sy); });
          ctx.stroke();
        }
        ctx.restore();
      }

      // 1. Lasso / region polygon
      if (this.lassoWorldPts.length >= 2) {
        ctx.save();
        ctx.beginPath();
        this.lassoWorldPts.forEach((pt, idx) => {
          const sp = this.worldToScreen(pt.x, pt.z);
          if (idx === 0) ctx.moveTo(sp.sx, sp.sy);
          else ctx.lineTo(sp.sx, sp.sy);
        });
        if (!this.isDrawingSelection) ctx.closePath();
        ctx.fillStyle = 'rgba(56, 189, 248, 0.14)';
        ctx.fill();
        ctx.strokeStyle = '#38bdf8';
        ctx.lineWidth = 2;
        ctx.setLineDash([6, 4]);
        ctx.stroke();
        ctx.restore();
      }

      // 2. Box marquee while dragging
      if (this.isDrawingSelection && this.mode === 'box' && this.boxStart && this.boxEnd) {
        ctx.save();
        const x = Math.min(this.boxStart.sx, this.boxEnd.sx);
        const y = Math.min(this.boxStart.sy, this.boxEnd.sy);
        const w = Math.abs(this.boxEnd.sx - this.boxStart.sx);
        const h = Math.abs(this.boxEnd.sy - this.boxStart.sy);
        ctx.fillStyle = 'rgba(251, 191, 36, 0.14)';
        ctx.fillRect(x, y, w, h);
        ctx.strokeStyle = '#fbbf24';
        ctx.lineWidth = 2;
        ctx.setLineDash([6, 4]);
        ctx.strokeRect(x, y, w, h);
        ctx.restore();
      }

      // 3. Selected items
      if (this.selectedItems.length > 0) {
        ctx.save();
        this.selectedItems.forEach(it => {
          const p = it.getPos();
          const sp = this.worldToScreen(p.wx, p.wz);
          ctx.strokeStyle = '#00ffcc';
          ctx.lineWidth = 2.5;
          ctx.beginPath();
          ctx.arc(sp.sx, sp.sy, 11, 0, Math.PI * 2);
          ctx.stroke();
        });
        ctx.restore();
      }
    }
  }

  // --- 5. Submodule World Backdrop Renderer & Injected Studio Edit Bar ---
  const WorldBackdrop = {
    state: State,
    project: ProjectStore,
    generator: TerrainGenerator,

    /** The game's polar ring maths (port of PolarWorldgen.cs), for pages that draw their own polar overlays. */
    polar: Polar,
    polarFlags,

    invalidate() {
      TerrainGenerator.invalidateCache();
    },

    createNewWorld(options) {
      const proj = ProjectStore.createNewWorld(options);
      this.invalidate();
      return proj;
    },

    openNewWorldModal(options = {}) {
      let modal = document.getElementById('newWorldModal');
      if (!modal) {
        modal = document.createElement('div');
        modal.className = 'modal-overlay';
        modal.id = 'newWorldModal';
        modal.style.cssText = 'position:fixed; top:0; left:0; right:0; bottom:0; background:rgba(4,7,12,0.85); backdrop-filter:blur(8px); display:flex; align-items:center; justify-content:center; z-index:99999; font-family:-apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;';
        modal.innerHTML = `
          <div class="modal-content" style="background:#0b131e; border:1px solid #10b981; border-radius:14px; width:760px; max-width:95vw; padding:24px; box-shadow:0 20px 60px rgba(0,0,0,0.85); color:#e2e8f0;">
            <div style="display:flex; justify-content:space-between; align-items:center; border-bottom:1px solid #1e2e42; padding-bottom:12px; margin-bottom:16px;">
              <div style="font-size:1.2rem; font-weight:800; color:#fff; display:flex; align-items:center; gap:8px;">
                <span>✨ Create New World</span>
                <span style="background:rgba(16,185,129,0.18); border:1px solid #10b981; color:#6ee7b7; padding:2px 8px; border-radius:6px; font-size:0.7rem; font-weight:700;">Fresh Canvas</span>
              </div>
              <button type="button" id="nwCloseBtn" style="background:none; border:none; color:#94a3b8; font-size:1.3rem; cursor:pointer;">✕</button>
            </div>
            <div style="display:grid; grid-template-columns:1fr 1fr; gap:16px;">
              <div style="display:flex; flex-direction:column; gap:12px;">
                <div>
                  <label style="display:block; font-size:0.75rem; font-weight:700; color:#38bdf8; margin-bottom:4px;">WORLD NAME</label>
                  <div style="display:flex; gap:6px;">
                    <input type="text" id="nwWorldName" value="Valgard Reach" style="flex:1; background:#121d2b; border:1px solid #23374d; border-radius:8px; padding:7px 10px; color:#fff; font-size:0.85rem; font-weight:600;">
                    <button type="button" id="nwRollNameBtn" style="background:#172435; border:1px solid #23374d; color:#cbd5e1; border-radius:8px; padding:6px 10px; cursor:pointer;" title="Roll Random Name">🎲</button>
                  </div>
                </div>
                <div>
                  <label style="display:block; font-size:0.75rem; font-weight:700; color:#38bdf8; margin-bottom:4px;">WORLD SEED</label>
                  <div style="display:flex; gap:6px;">
                    <input type="text" id="nwWorldSeed" value="BetterWorlds_9142" style="flex:1; background:#121d2b; border:1px solid #23374d; border-radius:8px; padding:7px 10px; color:#38bdf8; font-family:monospace; font-size:0.85rem;">
                    <button type="button" id="nwRollSeedBtn" style="background:#172435; border:1px solid #23374d; color:#cbd5e1; border-radius:8px; padding:6px 10px; cursor:pointer;" title="Roll Random Seed">🎲</button>
                  </div>
                </div>
                <div>
                  <label style="display:block; font-size:0.75rem; font-weight:700; color:#38bdf8; margin-bottom:4px;">WORLD RADIUS</label>
                  <select id="nwWorldRadius" style="width:100%; background:#121d2b; border:1px solid #23374d; border-radius:8px; padding:7px 10px; color:#fff; font-size:0.82rem; font-weight:600;">
                    ${WORLD_SIZE_PRESETS.map(pr => `<option value="${pr.radius}"${pr.radius === 10000 ? ' selected' : ''}>${pr.long}</option>`).join('')}
                  </select>
                  <div style="display:flex; gap:8px; align-items:center; margin-top:6px;">
                    <span style="font-size:0.7rem; color:#94a3b8; white-space:nowrap;">or type a radius (m)</span>
                    <input type="number" id="nwWorldRadiusCustom" min="${WORLD_RADIUS_MIN}" max="${WORLD_RADIUS_MAX}" step="100" placeholder="${WORLD_RADIUS_MIN} to ${WORLD_RADIUS_MAX}" style="flex:1; min-width:0; background:#121d2b; border:1px solid #23374d; border-radius:8px; padding:5px 8px; color:#fff; font-size:0.8rem;">
                  </div>
                </div>
                <div>
                  <label style="display:block; font-size:0.75rem; font-weight:700; color:#38bdf8; margin-bottom:4px;">EDGE SIZE (m)</label>
                  <input type="number" id="nwEdgeSize" value="${EDGE_SIZE_DEFAULT}" min="${EDGE_SIZE_MIN}" max="${EDGE_SIZE_MAX}" step="10" style="width:100%; box-sizing:border-box; background:#121d2b; border:1px solid #23374d; border-radius:8px; padding:7px 10px; color:#fff; font-size:0.82rem; font-weight:600;">
                  <div style="font-size:0.68rem; color:#94a3b8; margin-top:4px; line-height:1.35;">${EDGE_SIZE_MIN} to ${EDGE_SIZE_MAX} m. The land drops into the ocean over this distance past the radius.</div>
                </div>
                <div style="font-size:0.7rem; color:#fcd34d; line-height:1.4; background:rgba(245,158,11,0.08); border:1px solid rgba(245,158,11,0.35); border-radius:8px; padding:6px 9px;">
                  A world's size is fixed when the world is created. The Studio writes it to <b>world.json</b>, which goes into the global templates only: new worlds made from them get this size, worlds that already exist keep theirs.
                </div>
                <div>
                  <label style="display:block; font-size:0.75rem; font-weight:700; color:#38bdf8; margin-bottom:4px;">OCEAN BASELINE ELEVATION</label>
                  <select id="nwBaselineElev" style="width:100%; background:#121d2b; border:1px solid #23374d; border-radius:8px; padding:7px 10px; color:#fff; font-size:0.82rem; font-weight:600;">
                    <option value="-15" selected>Calm Deep Sea (-15m sea level)</option>
                    <option value="-5">Shallow Shoals & Lagoons (-5m)</option>
                    <option value="15">Elevated Shelf (+15m land)</option>
                  </select>
                </div>
              </div>
              <div style="display:flex; flex-direction:column; gap:6px;">
                <label style="display:block; font-size:0.75rem; font-weight:700; color:#38bdf8; margin-bottom:2px;">CHOOSE STARTER ARCHETYPE</label>
                <label class="nw-arch-card" data-arch="blank" style="display:flex; gap:8px; padding:8px 10px; background:#142334; border:1px solid #10b981; border-radius:8px; cursor:pointer; align-items:center;">
                  <input type="radio" name="nwArch" value="blank" checked style="accent-color:#10b981;">
                  <div>
                    <div style="font-weight:700; color:#fff; font-size:0.82rem;">🌊 Blank Ocean Canvas (Clean Slate)</div>
                    <div style="font-size:0.7rem; color:#94a3b8;">Flat calm ocean with 0 default objects. Clean slate ready for sculpting and painting.</div>
                  </div>
                </label>
                <label class="nw-arch-card" data-arch="archipelago" style="display:flex; gap:8px; padding:8px 10px; background:#101a26; border:1px solid #23374d; border-radius:8px; cursor:pointer; align-items:center;">
                  <input type="radio" name="nwArch" value="archipelago" style="accent-color:#10b981;">
                  <div>
                    <div style="font-weight:700; color:#fff; font-size:0.82rem;">🌲 Procedural Archipelago (studio preview noise)</div>
                    <div style="font-size:0.7rem; color:#94a3b8;">Studio preview terrain from your seed with clean starter lists. The game only uses it if you export heightmap.png.</div>
                  </div>
                </label>
                <label class="nw-arch-card" data-arch="mountains" style="display:flex; gap:8px; padding:8px 10px; background:#101a26; border:1px solid #23374d; border-radius:8px; cursor:pointer; align-items:center;">
                  <input type="radio" name="nwArch" value="mountains" style="accent-color:#10b981;">
                  <div>
                    <div style="font-weight:700; color:#fff; font-size:0.82rem;">🏔️ Pangea & Mountain Spines</div>
                    <div style="font-size:0.7rem; color:#94a3b8;">Massive central continental landmass flanked by alpine peaks and high ridges.</div>
                  </div>
                </label>
                <label class="nw-arch-card" data-arch="polar_volcanic" style="display:flex; gap:8px; padding:8px 10px; background:#101a26; border:1px solid #23374d; border-radius:8px; cursor:pointer; align-items:center;">
                  <input type="radio" name="nwArch" value="polar_volcanic" style="accent-color:#10b981;">
                  <div>
                    <div style="font-weight:700; color:#fff; font-size:0.82rem;">❄️ Polar North & Boiling Ashlands</div>
                    <div style="font-size:0.7rem; color:#94a3b8;">Arctic pack drift in the north, boiling lava undertow in the south, central islands.</div>
                  </div>
                </label>
                <label class="nw-arch-card" data-arch="kingdoms" style="display:flex; gap:8px; padding:8px 10px; background:#101a26; border:1px solid #23374d; border-radius:8px; cursor:pointer; align-items:center;">
                  <input type="radio" name="nwArch" value="kingdoms" style="accent-color:#10b981;">
                  <div>
                    <div style="font-weight:700; color:#fff; font-size:0.82rem;">🏰 Frontier Kingdoms & Royal Roads</div>
                    <div style="font-size:0.7rem; color:#94a3b8;">Continental realm pre-seeded with frontier settlements, royal roads, and cairns.</div>
                  </div>
                </label>
              </div>
            </div>
            <div style="display:flex; justify-content:flex-end; gap:10px; margin-top:16px; padding-top:12px; border-top:1px solid #1e2e42;">
              <button type="button" id="nwCancelBtn" style="background:#172435; border:1px solid #23374d; color:#cbd5e1; padding:7px 16px; border-radius:8px; cursor:pointer;">Cancel</button>
              <button type="button" id="nwConfirmBtn" style="background:#10b981; border:1px solid #059669; color:#fff; padding:7px 20px; border-radius:8px; font-weight:700; cursor:pointer; box-shadow:0 0 15px rgba(16,185,129,0.35);">✨ Create New World</button>
            </div>
          </div>
        `;
        document.body.appendChild(modal);

        const names = ["Valgard Reach", "Yggdrasil Realm", "Midgard Prime", "Aethelgard", "Vanaheim Caldera", "Skirnir's Domain", "Fenrir's Crossing", "Asgardian Fjord", "Helheim Deep", "Bifrost Basin"];
        modal.querySelector('#nwCloseBtn').onclick = () => { modal.style.display = 'none'; };
        modal.querySelector('#nwCancelBtn').onclick = () => { modal.style.display = 'none'; };
        modal.querySelector('#nwRollNameBtn').onclick = () => {
          modal.querySelector('#nwWorldName').value = names[Math.floor(Math.random() * names.length)];
        };
        modal.querySelector('#nwRollSeedBtn').onclick = () => {
          modal.querySelector('#nwWorldSeed').value = 'BetterWorlds_' + Math.floor(1000 + Math.random() * 9000);
        };
        modal.querySelectorAll('.nw-arch-card').forEach(card => {
          card.onclick = () => {
            modal.querySelectorAll('.nw-arch-card').forEach(c => {
              c.style.borderColor = '#23374d';
              c.style.background = '#101a26';
              const r = c.querySelector('input[type="radio"]');
              if (r) r.checked = false;
            });
            card.style.borderColor = '#10b981';
            card.style.background = '#142334';
            const r = card.querySelector('input[type="radio"]');
            if (r) r.checked = true;
          };
        });
        modal.querySelector('#nwConfirmBtn').onclick = () => {
          const name = modal.querySelector('#nwWorldName').value.trim() || 'New World';
          const seed = modal.querySelector('#nwWorldSeed').value.trim() || 'BetterWorlds';
          const customRadius = Number(modal.querySelector('#nwWorldRadiusCustom').value);
          const radius = clampWorldRadius(customRadius > 0 ? customRadius : Number(modal.querySelector('#nwWorldRadius').value || 10000));
          const edge = clampEdgeSize(modal.querySelector('#nwEdgeSize').value);
          const elev = Number(modal.querySelector('#nwBaselineElev').value || -15);
          const rChecked = modal.querySelector('input[name="nwArch"]:checked');
          const arch = rChecked ? rChecked.value : 'blank';

          const isHub = !!document.getElementById('overviewCanvas');
          ProjectStore.createNewWorld({
            name, seed, worldSize: radius, edgeSize: edge, archetype: arch, baselineElevation: elev, silent: !isHub
          });

          modal.style.display = 'none';
          if (!isHub) {
            // An open sub-studio keeps its own copy of its lists and would write it back into the new world.
            // The new world is already saved: reload this page so it starts from the new (empty) project.
            engineToast('New world created. Reloading this studio with the new project...', 'ok');
            TerrainGenerator.flushPersist().then(() => setTimeout(() => location.reload(), 300));
            return;
          }

          if (typeof syncControlsFromWorldState === 'function') syncControlsFromWorldState();
          if (typeof renderLayerStackUI === 'function') renderLayerStackUI();
          if (typeof drawOverview === 'function') drawOverview();
          if (typeof drawCanvas === 'function') drawCanvas();
          if (typeof redrawPolyCanvas === 'function') redrawPolyCanvas();

          const nameEl = document.getElementById('projNameText');
          if (nameEl) nameEl.textContent = name;
          const szEl = document.getElementById('headerWorldSizeText');
          if (szEl) szEl.textContent = `${radius.toLocaleString()} m`;

          let toast = document.getElementById('bw-toast');
          if (!toast) {
            toast = document.createElement('div');
            toast.id = 'bw-toast';
            toast.style.cssText = 'position:fixed; bottom:24px; right:24px; background:rgba(16,185,129,0.95); color:#fff; padding:10px 18px; border-radius:8px; font-weight:700; font-size:0.85rem; box-shadow:0 8px 30px rgba(0,0,0,0.6); z-index:999999; transition:opacity 0.3s; pointer-events:none;';
            document.body.appendChild(toast);
          }
          toast.textContent = `✨ New World "${name}" (${radius.toLocaleString()}m) successfully created!`;
          toast.style.opacity = '1';
          clearTimeout(toast._timer);
          toast._timer = setTimeout(() => { toast.style.opacity = '0'; }, 3500);
        };
      }
      modal.style.display = 'flex';
    },

    draw(ctx, cx, cy, radiusPx, isCircular = true) {
      const currentState = State.get();
      if (currentState.backdropMode === 'none') {
        ctx.save();
        ctx.fillStyle = '#080d14';
        if (isCircular) {
          ctx.beginPath();
          ctx.arc(cx, cy, radiusPx, 0, Math.PI * 2);
          ctx.fill();
        } else {
          ctx.fillRect(cx - radiusPx, cy - radiusPx, radiusPx * 2, radiusPx * 2);
        }
        ctx.restore();
        return;
      }

      // liveSize: a cheap low-resolution backdrop while a brush is down (set by the Painter's sculpt tool)
      const bdSize = TerrainGenerator.liveSize || 1024;
      const backdropCanvas = TerrainGenerator.generateBackdropCanvas(currentState, bdSize, bdSize);

      ctx.save();
      ctx.globalAlpha = currentState.backdropOpacity;

      if (isCircular) {
        ctx.beginPath();
        ctx.arc(cx, cy, radiusPx, 0, Math.PI * 2);
        ctx.clip();
      }

      ctx.drawImage(backdropCanvas, cx - radiusPx, cy - radiusPx, radiusPx * 2, radiusPx * 2);

      if (currentState.showGrid) {
        ctx.strokeStyle = 'rgba(255, 255, 255, 0.12)';
        ctx.lineWidth = 1;
        const R = currentState.worldSize;
        // distance rings: a round step (0.5 / 1 / 2.5 / 5 / 10 / 20 / 25 / 50 km) that keeps the count at 8 or fewer, so a 100 km world is not a wall of circles
        const ringStep = [500, 1000, 2500, 5000, 10000, 20000, 25000, 50000].find(st => R / st <= 8) || 50000;

        for (let dist = ringStep; dist < R; dist += ringStep) {
          const rPx = (dist / R) * radiusPx;
          ctx.beginPath();
          ctx.arc(cx, cy, rPx, 0, Math.PI * 2);
          ctx.stroke();

          ctx.fillStyle = 'rgba(255, 255, 255, 0.4)';
          ctx.font = '9px monospace';
          ctx.fillText(`${(dist / 1000).toFixed(1)} km`, cx + rPx + 4, cy - 2);
        }

        ctx.beginPath();
        ctx.moveTo(cx - radiusPx, cy);
        ctx.lineTo(cx + radiusPx, cy);
        ctx.moveTo(cx, cy - radiusPx);
        ctx.lineTo(cx, cy + radiusPx);
        ctx.stroke();
      }

      if (currentState.showSectors) {
        // Sector rings (A3.4): the game's own 512 x 512 sectors end at about 16.4 km (wider worlds use the wide-sector mapping), and the
        // save-chunk scheme of Better Continents covers zones -1024..1023 = 65.5 km (beyond it a per-world extended scheme is used).
        const R = currentState.worldSize;
        const rings = [
          { m: SECTOR_RING_VANILLA_M, color: 'rgba(251, 191, 36, 0.40)', label: '16.4 km sectors' },
          { m: SECTOR_RING_WIDE_M, color: 'rgba(244, 114, 182, 0.40)', label: '65.5 km chunks' }
        ];
        ctx.lineWidth = 1.5;
        ctx.font = '9px monospace';
        for (const ring of rings) {
          const rPx = (ring.m / R) * radiusPx;
          if (!(rPx < radiusPx - 2)) continue;
          ctx.strokeStyle = ring.color;
          ctx.setLineDash([6, 6]);
          ctx.beginPath();
          ctx.arc(cx, cy, rPx, 0, Math.PI * 2);
          ctx.stroke();
          ctx.setLineDash([]);
          ctx.fillStyle = ring.color.replace('0.40', '0.85');
          ctx.fillText(ring.label, cx - rPx + 4, cy - 4);
        }
      }

      if (isCircular) {
        ctx.strokeStyle = '#38bdf8';
        ctx.lineWidth = 2.5;
        ctx.beginPath();
        ctx.arc(cx, cy, radiusPx - 1, 0, Math.PI * 2);
        ctx.stroke();
      }

      ctx.restore();
    },

    attachControls(container, options = {}) {
      if (!container) return;

      const swatches = (WorldPalette && Array.isArray(WorldPalette.paintSwatches)) ? WorldPalette.paintSwatches : [];
      const renderCatSwatches = (catMatch) => swatches.filter(s => {
        const cat = (s.category || '').toLowerCase();
        const target = (catMatch || '').toLowerCase();
        return cat === target || cat.includes(target) || (target === 'alt biomes' && cat.includes('alt')) || (target === 'biomes' && cat.includes('base'));
      }).map(s => `
        <button type="button" class="bw-pal-swatch ${s.id === 'meadows' ? 'active' : ''}" data-swatch="${s.id}" title="${escapeHtml(s.alt && WorldPalette.describeAlt ? WorldPalette.describeAlt(s) : `${s.label} (${s.category})`)}">
          <span class="bw-swatch-dot" style="background:${s.color};"></span>
          <span>${s.label}</span>
        </button>
      `).join('');

      const widget = document.createElement('div');
      widget.className = 'bw-backdrop-widget';
      widget.innerHTML = `
        <style>
          .bw-backdrop-widget {
            position: absolute;
            top: 14px;
            left: 14px;
            z-index: 1000;
            display: flex;
            flex-wrap: wrap;
            align-items: center;
            gap: 8px;
            background: rgba(11, 17, 26, 0.94);
            border: 1px solid #1e2e42;
            backdrop-filter: blur(12px);
            padding: 7px 12px;
            border-radius: 14px;
            box-shadow: 0 8px 32px rgba(0,0,0,0.55);
            font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
            color: #e2e8f0;
            font-size: 0.76rem;
            max-width: calc(100% - 28px);
          }
          /* Tool rows wrap inside the toolbar instead of spilling past its edge (they used to run under the page's corner panels). */
          .bw-backdrop-widget > div { flex-wrap: wrap; row-gap: 6px; }
          .bw-widget-btn {
            background: #172435;
            border: 1px solid #23374d;
            color: #cbd5e1;
            padding: 4px 9px;
            border-radius: 8px;
            font-size: 0.73rem;
            font-weight: 600;
            cursor: pointer;
            transition: all 0.15s;
            display: flex;
            align-items: center;
            gap: 4px;
            text-decoration: none;
            flex: 0 0 auto;
          }
          .bw-widget-btn:hover {
            background: #20344d;
            border-color: #38bdf8;
            color: #fff;
          }
          .bw-widget-btn.active {
            background: #0284c7;
            border-color: #38bdf8;
            color: #fff;
          }
          .bw-select {
            background: #121d2b;
            border: 1px solid #23374d;
            color: #38bdf8;
            padding: 3px 7px;
            border-radius: 8px;
            font-size: 0.73rem;
            font-weight: 700;
            outline: none;
            cursor: pointer;
          }
          .bw-opacity-slider {
            width: 60px;
            height: 4px;
            accent-color: #38bdf8;
            cursor: pointer;
          }
          .bw-divider {
            width: 1px;
            height: 20px;
            background: #23374d;
            margin: 0 2px;
          }
          .bw-minimap-disc {
            width: 28px;
            height: 28px;
            border-radius: 50%;
            border: 1px solid #38bdf8;
            background: #060b10;
            cursor: pointer;
            position: relative;
            overflow: hidden;
            flex-shrink: 0;
          }
          .bw-minimap-disc canvas {
            width: 100%;
            height: 100%;
          }
          .bw-palette-popover {
            display: none;
            position: absolute;
            top: calc(100% + 8px);
            left: 0;
            width: 520px;
            max-width: 92vw;
            background: rgba(11, 17, 26, 0.98);
            border: 1px solid #38bdf8;
            border-radius: 12px;
            padding: 12px;
            box-shadow: 0 12px 40px rgba(0,0,0,0.8);
            z-index: 1500;
            flex-direction: column;
            gap: 8px;
          }
          .bw-palette-popover.open {
            display: flex;
          }
          .bw-pal-cat {
            font-size: 0.68rem;
            font-weight: 700;
            text-transform: uppercase;
            color: #38bdf8;
            letter-spacing: 0.6px;
          }
          .bw-pal-grid {
            display: grid;
            grid-template-columns: repeat(4, 1fr);
            gap: 5px;
          }
          .bw-pal-swatch {
            display: flex;
            align-items: center;
            gap: 5px;
            background: #131f2e;
            border: 1px solid #23374d;
            color: #cbd5e1;
            padding: 4px 6px;
            border-radius: 6px;
            font-size: 0.68rem;
            cursor: pointer;
            text-align: left;
            overflow: hidden;
            white-space: nowrap;
          }
          .bw-pal-swatch:hover {
            border-color: #38bdf8;
            color: #fff;
          }
          .bw-pal-swatch.active {
            background: rgba(56, 189, 248, 0.2);
            border-color: #38bdf8;
            color: #fff;
            font-weight: 700;
          }
          .bw-swatch-dot {
            width: 11px;
            height: 11px;
            border-radius: 3px;
            flex-shrink: 0;
          }
          .bw-selection-overlay {
            background: transparent !important;
            border: none !important;
            box-shadow: none !important;
            pointer-events: none !important;
          }
        </style>

        <a href="../index.html" class="bw-widget-btn" title="Return to Master World Overview">
          <span>⮌ Hub</span>
        </a>
        <button type="button" class="bw-widget-btn" id="bw-btn-new-world" title="Start a New World Project" style="background:rgba(16,185,129,0.22); border-color:#10b981; color:#6ee7b7; font-weight:700;">
          <span>➕ New World</span>
        </button>

        <div style="display:flex; align-items:center; gap:4px;">
          <select class="bw-select" id="bw-size-select" title="World radius of this project (the game fixes a world's size when the world is created; the Studio writes it to world.json for the templates)">
            ${WORLD_SIZE_PRESETS.map(pr => `<option value="${pr.radius}">${pr.short}</option>`).join('')}
          </select>
          <select class="bw-select" id="bw-mode-select" title="Switch Backdrop Visualization">
            <option value="relief">⛰️ Relief</option>
            <option value="biomes">🗺️ Biomes</option>
            <option value="topographic">📈 Topo</option>
            <option value="heightmap">🌑 Height</option>
            <option value="satellite">🛰️ Ortho</option>
            <option value="none">🚫 Off</option>
          </select>
          <input type="range" class="bw-opacity-slider" id="bw-opacity-slider" min="0" max="1" step="0.05" value="${State.get().backdropOpacity}" title="Backdrop Opacity">
        </div>

        <div class="bw-divider"></div>

        <!-- Universal Editing Tools: New, Draw, Paint Palette, Select/Move, Lasso, Box, Cut, Copy, Paste, Delete, Undo/Redo -->
        <div style="display:flex; align-items:center; gap:4px;" id="bw-edit-tools">
          <button type="button" class="bw-widget-btn" id="bw-btn-new" style="background:rgba(56,189,248,0.22); border-color:#38bdf8; color:#7dd3fc;" title="Start Plotting a New Feature in this Tool (Shortcut: N)">➕ New Item</button>
          <button type="button" class="bw-widget-btn active" data-bw-tool="draw" title="Draw / Place Mode (Shortcut: A)">✏️ Draw</button>
          <button type="button" class="bw-widget-btn" data-bw-tool="paint" id="bw-btn-paint" title="Paint Biomes, Alt Biomes, Rivers, Lakes, Ice Ocean & Hot Ocean (Shortcut: B)">
            <span id="bw-active-swatch-dot" class="bw-swatch-dot" style="background:#4ADE80;"></span>
            <span>🎨 Paint</span>
          </button>
          <button type="button" class="bw-widget-btn" id="bw-btn-palette" title="Open Color Palette (Biomes, Alt Biomes, Rivers, Lakes, Ice/Hot Ocean)">🎨 Palette ▾</button>
          <button type="button" class="bw-widget-btn" data-bw-tool="select" title="Select & Move Items (Shortcut: V)">🖱️ Move</button>
          <button type="button" class="bw-widget-btn" data-bw-tool="lasso" title="Freehand Lasso Select (Shortcut: L)">➰ Lasso</button>
          <button type="button" class="bw-widget-btn" data-bw-tool="box" title="Box Marquee Select (Shortcut: M)">⬚ Box</button>
          <div class="bw-divider"></div>
          <button type="button" class="bw-widget-btn" id="bw-btn-cut" title="Cut Selection (Ctrl+X)">✂️ Cut</button>
          <button type="button" class="bw-widget-btn" id="bw-btn-copy" title="Copy Selection (Ctrl+C)">📋 Copy</button>
          <button type="button" class="bw-widget-btn" id="bw-btn-paste" title="Paste at Cursor (Ctrl+V)">📌 Paste</button>
          <button type="button" class="bw-widget-btn" id="bw-btn-del" title="Delete Selection (Del)" style="color:#fda4af;">🗑️</button>
          <button type="button" class="bw-widget-btn" id="bw-btn-undo" title="Undo (Ctrl+Z)">↩️</button>
          <button type="button" class="bw-widget-btn" id="bw-btn-redo" title="Redo (Ctrl+Y)">↪️</button>
        </div>

        <div class="bw-minimap-disc" id="bw-minimap-trigger" title="World Overview Thumbnail">
          <canvas id="bw-mini-canvas" width="64" height="64"></canvas>
        </div>

        <!-- Categorized Biome, Alt-Biome, River, Lake, Ice Ocean & Hot Ocean Color Palette Popover -->
        <div class="bw-palette-popover" id="bw-palette-popover">
          <div style="display:flex; justify-content:space-between; align-items:center;">
            <span style="font-weight:700; color:#fff; font-size:0.8rem;">🎨 World Color Palette (${swatches.length} Valheim biomes, alt-biomes & waters)</span>
            <button type="button" class="bw-widget-btn" id="bw-pal-close" style="padding:2px 7px;">✕</button>
          </div>
          <div class="bw-pal-cat">1. Standard Biomes</div>
          <div class="bw-pal-grid">${renderCatSwatches('Base Biomes')}</div>
          <div class="bw-pal-cat">2. Meadows Alt-Biomes (Mushroom Meadows, Dandelion, Raspberry, Birch...)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Meadows Alt')}</div>
          <div class="bw-pal-cat">3. Black Forest Alt-Biomes (Mushroom Forest, Troll, Root, Ruin...)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Black Forest Alt')}</div>
          <div class="bw-pal-cat">4. Swamp Alt-Biomes (Hut, Bog, Bat, Abomination, Bones)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Swamp Alt')}</div>
          <div class="bw-pal-cat">5. Mountain Alt-Biomes (Wolf, Drake, Fortress)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Mountain Alt')}</div>
          <div class="bw-pal-cat">6. Plains Alt-Biomes (Lox, Goblin, Death, Menhir, Bones)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Plains Alt')}</div>
          <div class="bw-pal-cat">7. Mistlands Alt-Biomes (Rockless, Trees, Swords, Hare, BroodSwarm, Bones)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Mistlands Alt')}</div>
          <div class="bw-pal-cat">8. Multi-Biome Alt-Biomes (Mushroom, Lantern, Bones, Menhir)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Multi-Biome Alt')}</div>
          <div class="bw-pal-cat">9. Water & Oceans (Rivers, Lakes, Coastal Shallows, Polar & Hot Oceans)</div>
          <div class="bw-pal-grid">${renderCatSwatches('Water & Oceans')}</div>
          <div style="display:flex; align-items:center; justify-content:space-between; gap:10px; margin-top:4px; padding-top:6px; border-top:1px solid #23374d;">
            <div style="display:flex; align-items:center; gap:6px;">
              <span>Brush Radius:</span>
              <input type="range" id="bw-paint-radius" min="150" max="2500" step="50" value="450" style="width:110px; accent-color:#38bdf8;">
              <span id="bw-paint-radius-val" style="font-family:monospace; color:#38bdf8;">450m</span>
            </div>
            <div style="display:flex; gap:6px;">
              <button type="button" class="bw-widget-btn" id="bw-btn-fill-lasso" style="border-color:#38bdf8; color:#38bdf8;">🎨 Fill Lasso</button>
              <button type="button" class="bw-widget-btn" id="bw-btn-clear-paint" style="color:#fda4af;">🧹 Clear Paint</button>
            </div>
          </div>
          <div style="display:flex; align-items:center; gap:6px; flex-wrap:wrap;" title="Land and mountains painted over the sea climb from the sea floor to their full height over this distance, measured inwards from the paint's edge. 0 = a sheer wall one map pixel wide. Saved with the project.">
            <span>Coast width:</span>
            <input type="range" id="bw-coast-width" min="0" max="1000" step="10" value="${COAST_WIDTH_DEFAULT}" style="width:110px; accent-color:#38bdf8;">
            <span id="bw-coast-width-val" style="font-family:monospace; color:#38bdf8;">${COAST_WIDTH_DEFAULT}m</span>
            <span style="color:#94a3b8; font-size:0.72rem;">how far inland painted land climbs from the sea floor (0 = a sheer wall)</span>
          </div>
        </div>
      `;

      container.appendChild(widget);
      try { UniversalNavBar.dock(); } catch (e) {}
      try { ChromeLayout.watchToolbar(container, widget); } catch (e) {}

      const sizeSelect = widget.querySelector('#bw-size-select');
      const modeSelect = widget.querySelector('#bw-mode-select');
      const opacitySlider = widget.querySelector('#bw-opacity-slider');
      const miniCanvas = widget.querySelector('#bw-mini-canvas');
      const palPopover = widget.querySelector('#bw-palette-popover');

      const setSelectValueSafe = (sel, val) => {
        if (!sel) return;
        const num = parseInt(val, 10);
        let match = Array.from(sel.options).find(o => parseInt(o.value, 10) === num);
        if (!match && num) {
          const opt = document.createElement('option');
          opt.value = num;
          opt.textContent = `${(num / 1000).toFixed(1)} km`;
          sel.appendChild(opt);
          match = opt;
        }
        if (match) sel.value = match.value;
      };

      const cur = State.get();
      setSelectValueSafe(sizeSelect, cur.worldSize);
      modeSelect.value = cur.backdropMode;
      opacitySlider.value = cur.backdropOpacity;

      sizeSelect.addEventListener('change', (e) => {
        const sz = Math.round(clampWorldRadius(parseInt(e.target.value, 10)));
        State.set({ worldSize: sz });
        if (TerrainGenerator.importedMaps) TerrainGenerator.setRasterWorldSize(sz);     // "Fit to Disc" is the default: the raster follows the radius (the hub can turn it off)
        if (options.onWorldSizeChange) options.onWorldSizeChange(sz);
      });

      modeSelect.addEventListener('change', (e) => {
        State.set({ backdropMode: e.target.value });
        if (options.onModeChange) options.onModeChange(e.target.value);
      });

      opacitySlider.addEventListener('input', (e) => {
        const op = parseFloat(e.target.value);
        State.set({ backdropOpacity: op });
        if (options.onOpacityChange) options.onOpacityChange(op);
      });

      // Attach UniversalCanvasOverlay to the studio's primary canvas
      const targetCanvas = options.canvas || container.querySelector('canvas');
      if (targetCanvas && !options.disableEditorOverlay) {
        const editor = new UniversalCanvasOverlay(targetCanvas, container, options);
        editor.toolbarEl = widget;
        editor.activePaintSwatch = 'meadows';
        editor.paintBrushRadius = 450;

        widget.querySelector('#bw-btn-new-world')?.addEventListener('click', () => {
          WorldBackdrop.openNewWorldModal();
        });
        widget.querySelector('#bw-btn-new')?.addEventListener('click', () => editor.triggerNewItem());
        widget.querySelectorAll('[data-bw-tool]').forEach(btn => {
          btn.addEventListener('click', () => editor.setMode(btn.dataset.bwTool));
        });
        widget.querySelector('#bw-btn-palette')?.addEventListener('click', () => {
          palPopover?.classList.toggle('open');
        });
        widget.querySelector('#bw-pal-close')?.addEventListener('click', () => {
          palPopover?.classList.remove('open');
        });
        widget.querySelectorAll('.bw-pal-swatch').forEach(swBtn => {
          swBtn.addEventListener('click', () => {
            editor.setPaintSwatch(swBtn.dataset.swatch);
          });
        });
        widget.querySelector('#bw-paint-radius')?.addEventListener('input', (e) => {
          editor.paintBrushRadius = parseInt(e.target.value, 10);
          const lbl = widget.querySelector('#bw-paint-radius-val');
          if (lbl) lbl.textContent = editor.paintBrushRadius + 'm';
        });
        // coast width: saved with the project (undoable); the slider commits on release, the label follows the drag
        const coastEl = widget.querySelector('#bw-coast-width'), coastVal = widget.querySelector('#bw-coast-width-val');
        const syncCoast = () => {
          if (!coastEl) return;
          const info = TerrainGenerator.coastInfo(State.get());
          coastEl.max = String(Math.min(COAST_WIDTH_MAX, Math.max(1000, Math.ceil(info.width / 100) * 100)));
          coastEl.value = String(info.width);
          if (coastVal) coastVal.textContent = Math.round(info.width) + 'm' + (info.width > 0 && info.effective > info.width + 0.5 ? ' (applied: ' + Math.round(info.effective) + 'm, 3 map pixels)' : '');
        };
        coastEl?.addEventListener('input', () => { if (coastVal) coastVal.textContent = coastEl.value + 'm'; });
        coastEl?.addEventListener('change', () => { TerrainGenerator.setCoastWidth(Number(coastEl.value)); syncCoast(); });
        syncCoast();
        ProjectStore.addListener(syncCoast);
        State.addListener(syncCoast);
        // the brush range grows with the world (a 100 km radius is ten times the 10 km one)
        const scaleBrush = () => {
          const el = widget.querySelector('#bw-paint-radius'); if (!el) return;
          const scale = sizeUiScale(State.get()), step = 50 * Math.max(1, Math.round(scale));
          el.step = step; el.max = Math.round(2500 * scale / step) * step;
          if (parseInt(el.value, 10) > parseInt(el.max, 10)) { el.value = el.max; el.dispatchEvent(new Event('input')); }
        };
        scaleBrush();
        State.addListener(scaleBrush);
        widget.querySelector('#bw-btn-fill-lasso')?.addEventListener('click', () => editor.fillLassoWithPaint());
        widget.querySelector('#bw-btn-clear-paint')?.addEventListener('click', () => editor.clearPaintStrokes());
        widget.querySelector('#bw-btn-cut')?.addEventListener('click', () => editor.cutSelection());
        widget.querySelector('#bw-btn-copy')?.addEventListener('click', () => editor.copySelection());
        widget.querySelector('#bw-btn-paste')?.addEventListener('click', () => editor.pasteSelection());
        widget.querySelector('#bw-btn-del')?.addEventListener('click', () => editor.deleteSelection());
        widget.querySelector('#bw-btn-undo')?.addEventListener('click', () => editor.undo());
        widget.querySelector('#bw-btn-redo')?.addEventListener('click', () => editor.redo());
        widget.editor = editor;
      }

      const renderThumbnail = () => {
        if (!miniCanvas) return;
        const mctx = miniCanvas.getContext('2d');
        const st = State.get();
        const thumb = TerrainGenerator.generateBackdropCanvas(st, 64, 64);
        mctx.clearRect(0, 0, 64, 64);
        mctx.beginPath();
        mctx.arc(32, 32, 31, 0, Math.PI * 2);
        mctx.clip();
        mctx.drawImage(thumb, 0, 0, 64, 64);
      };

      renderThumbnail();
      State.addListener(() => {
        renderThumbnail();
        const updated = State.get();
        setSelectValueSafe(sizeSelect, updated.worldSize);
        modeSelect.value = updated.backdropMode;
        opacitySlider.value = updated.backdropOpacity;
      });
      ProjectStore.addListener(() => {
        renderThumbnail();
      });

      return widget;
    }
  };
  // Keeps the shared chrome (nav, toolbar, zoom pill) from covering each page's own panels. Pages differ, so instead of hard-coding
  // offsets it measures: a top panel the toolbar would cover is moved to just below the toolbar, and the zoom pill lifts itself above
  // any bottom bar it would cover. Re-run on resize and whenever the toolbar wraps.
  const ChromeLayout = {
    _skip: '#bw-universal-zoom-hud, #bw-send-modal, .bw-palette-popover, #bw-universal-navbar, .bw-selection-overlay, .bw-nav-menu',
    _overlayChildren(container) {
      const out = [];
      if (!container) return out;
      container.querySelectorAll('*').forEach(el => {
        if (el.tagName === 'CANVAS' || el.tagName === 'STYLE' || el.tagName === 'SCRIPT') return;
        if (!(el.parentElement === container || el.offsetParent === container)) return;
        if (el.closest(this._skip)) return;
        const cs = getComputedStyle(el);
        if (cs.position !== 'absolute' && cs.position !== 'fixed') return;
        if (cs.display === 'none' || cs.visibility === 'hidden') return;
        out.push(el);
      });
      return out;
    },
    _hits(a, b, pad = 4) { return a.left < b.right + pad && a.right > b.left - pad && a.top < b.bottom + pad && a.bottom > b.top - pad; },
    clearToolbar(container, toolbar) {
      if (!container || !toolbar || !toolbar.isConnected) return;
      const cr = container.getBoundingClientRect();
      const tr = toolbar.getBoundingClientRect();
      if (!tr.width || !tr.height) return;
      for (const el of this._overlayChildren(container)) {
        if (el === toolbar || toolbar.contains(el) || el.contains(toolbar)) continue;
        if (el.dataset.bwDock === 'bottom') continue;
        const r = el.getBoundingClientRect();
        if (!r.width || !r.height) continue;
        if (r.height > cr.height * 0.5 || r.width > cr.width * 0.7) continue;   // a layer, not a panel
        if (r.top - cr.top > cr.height * 0.5) continue;                            // bottom panels are not ours to move
        if (!this._hits(r, tr)) continue;
        el.style.top = Math.round(tr.bottom - cr.top + 8) + 'px';
        el.style.bottom = 'auto';
        el.dataset.bwShifted = '1';
      }
    },
    liftAbove(el) {
      if (!el || !el.isConnected) return;
      const parent = el.offsetParent || el.parentElement;
      if (!parent) return;
      el.style.bottom = el.dataset.bwBaseBottom || el.style.bottom;
      if (!el.dataset.bwBaseBottom) el.dataset.bwBaseBottom = el.style.bottom || '16px';
      const pr = parent.getBoundingClientRect();
      const er = el.getBoundingClientRect();
      let need = 0;
      for (const o of this._overlayChildren(parent)) {
        if (o === el || el.contains(o) || o.contains(el)) continue;
        const r = o.getBoundingClientRect();
        if (!r.width || !r.height || r.height > pr.height * 0.4) continue;
        if (r.top - pr.top < pr.height * 0.5) continue;                            // only bottom bars
        if (!this._hits(er, r)) continue;
        need = Math.max(need, pr.bottom - r.top + 8);
      }
      if (need > 0) el.style.bottom = Math.round(need) + 'px';
    },
    watchToolbar(container, toolbar) {
      const run = () => { try { this.clearToolbar(container, toolbar); } catch (e) {} };
      [0, 120, 500, 1500].forEach(ms => setTimeout(() => requestAnimationFrame(run), ms));
      window.addEventListener('resize', () => { clearTimeout(toolbar._bwLayoutT); toolbar._bwLayoutT = setTimeout(run, 120); });
      if (typeof ResizeObserver !== 'undefined') { try { new ResizeObserver(run).observe(toolbar); } catch (e) {} }
    },
    watchLift(el) {
      const run = () => { try { this.liftAbove(el); } catch (e) {} };
      [0, 300, 1500, 4000].forEach(ms => setTimeout(() => requestAnimationFrame(run), ms));
      if (document.readyState !== 'complete') window.addEventListener('load', () => requestAnimationFrame(run), { once: true });
      window.addEventListener('resize', () => { clearTimeout(el._bwLiftT); el._bwLiftT = setTimeout(run, 150); });
    }
  };

  const UniversalNavBar = {
    el: null,
    modules: [
      { id: 'overview', name: 'Overview', icon: '🌐', file: 'index.html', title: 'Main World Overview & Entity Planner' },
      { id: 'lands', name: 'Lands', icon: '🗺️', file: 'painter.html', title: 'Topography Sculpting & Biome Painting' },
      { id: 'mountains', name: 'Mountains', icon: '🏔️', file: 'mountain-builder/mountain_builder.html', title: 'Mountain Spines & 3D Elevation Inspector' },
      { id: 'lakes', name: 'Lakes', icon: '💧', file: 'lake-designer/lake_builder.html', title: 'Lakes & Caldera Reservoirs' },
      { id: 'rivers', name: 'Rivers', icon: '🏞️', file: 'river-builder/river_builder.html', title: 'Rivers & Streams' },
      { id: 'oceans', name: 'Oceans', icon: '⛵', file: 'ocean-currents/ocean_builder.html', title: 'Ocean Current Streams & Polar Seas' },
      { id: 'locations', name: 'Locations', icon: '📍', file: 'location-studio/locations_studio.html', title: 'Crypts, Boss Altars & Location Seeding' },
      { id: 'routes', name: 'Routes', icon: '🛣️', file: 'route-builder/route_builder.html', title: 'Roads & Routes' },
      { id: 'towns', name: 'Towns', icon: '🏰', file: 'blueprint-fitter/town_builder.html', title: 'Villages, Castles & Settlements' },
      { id: 'flora', name: 'Vegetation', icon: '🌿', file: 'flora-studio/flora_studio.html', title: 'Canopy Density & Groves' },
      { id: 'spawns', name: 'Spawns', icon: '🐾', file: 'spawn-manager/spawns_studio.html', title: 'Spawn Zones & Ecology' },
      { id: 'weather', name: 'Weather', icon: '⛈️', file: 'weather-radar/weather_radar.html', title: 'Squalls, Weather Patterns & Radar' },
      { id: '3dworld', name: '3D World', icon: '🎮', file: 'world-preview-3d.html', title: 'Interactive WebGL 3D World Preview' }
    ],

    mount() {
      if (typeof document === 'undefined') return;
      if (this.el) { this.dock(); return; }
      if (document.getElementById('bw-universal-navbar')) return;

      let rootPrefix = './';
      const scriptTag = document.querySelector('script[src*="world_backdrop.js"]');
      if (scriptTag && (scriptTag.getAttribute('src') || '').startsWith('../')) rootPrefix = '../';
      const currentPath = (window.location.pathname || '').toLowerCase();
      const modules = this.modules;
      const isMatch = (mod) => {
        const target = mod.file.toLowerCase();
        if (mod.id === 'overview') {
          return currentPath.endsWith('/') || (currentPath.endsWith('/index.html') && !modules.some(m => m.id !== 'overview' && currentPath.endsWith('/' + m.file.toLowerCase())));
        }
        return currentPath.endsWith('/' + target);
      };
      const current = modules.find(isMatch);

      const nav = document.createElement('div');
      nav.id = 'bw-universal-navbar';
      nav.className = 'bw-universal-nav';
      nav.innerHTML = `
        <style>
          .bw-universal-nav { display: inline-flex; align-items: center; gap: 6px; position: relative; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; user-select: none; }
          .bw-universal-nav.floating { position: fixed; right: 14px; bottom: 14px; z-index: 99990; background: rgba(10, 16, 24, 0.94); border: 1px solid rgba(0, 229, 255, 0.28); border-radius: 22px; padding: 4px 6px; box-shadow: 0 6px 22px rgba(0, 0, 0, 0.6); }
          .bw-nav-menu-btn, .bw-nav-send { display: inline-flex; align-items: center; gap: 5px; padding: 5px 10px; border-radius: 8px; font-size: 0.74rem; font-weight: 700; cursor: pointer; white-space: nowrap; line-height: 1.2; }
          .bw-nav-menu-btn { background: rgba(0, 229, 255, 0.12); color: #67e8f9; border: 1px solid rgba(0, 229, 255, 0.45); }
          .bw-nav-menu-btn:hover, .bw-nav-menu-btn[aria-expanded="true"] { background: rgba(0, 229, 255, 0.24); color: #fff; }
          .bw-nav-send { background: linear-gradient(135deg, rgba(34, 197, 94, 0.22), rgba(16, 185, 129, 0.35)); color: #6ee7b7; border: 1px solid rgba(52, 211, 153, 0.55); }
          .bw-nav-send:hover { color: #fff; border-color: #34d399; }
          .bw-nav-menu { display: none; position: absolute; top: calc(100% + 6px); left: 0; z-index: 99995; min-width: 230px; background: rgba(11, 17, 26, 0.98); border: 1px solid #1e3a50; border-radius: 10px; padding: 5px; box-shadow: 0 14px 40px rgba(0, 0, 0, 0.75); }
          .bw-universal-nav.floating .bw-nav-menu { top: auto; bottom: calc(100% + 6px); left: auto; right: 0; }
          .bw-nav-menu.open { display: block; }
          .bw-nav-link { display: flex; align-items: center; gap: 8px; padding: 6px 9px; border-radius: 7px; color: #cbd5e1; text-decoration: none; font-size: 0.78rem; font-weight: 600; white-space: nowrap; }
          .bw-nav-link:hover { background: rgba(255, 255, 255, 0.07); color: #fff; }
          .bw-nav-link.active { background: rgba(0, 229, 255, 0.16); color: #67e8f9; }
          .bw-nav-link small { margin-left: auto; padding-left: 10px; color: #64748b; font-weight: 500; font-size: 0.68rem; }
        </style>
        <button type="button" class="bw-nav-menu-btn" id="bw-nav-menu-btn" aria-haspopup="true" aria-expanded="false" title="Jump to another studio (your project is saved first)">
          <span>${current ? current.icon : '🧭'}</span><span>${current ? current.name : 'Studios'}</span><span style="opacity:.7">▾</span>
        </button>
        <div class="bw-nav-menu" id="bw-nav-menu" role="menu">
          ${modules.map(m => `
            <a href="${rootPrefix}${m.file}" role="menuitem" class="bw-nav-link ${m === current ? 'active' : ''}" title="${m.title}"
               onclick="BetterWorldsEngine.UniversalNavBar.navigate('${rootPrefix}${m.file}', event)">
              <span>${m.icon}</span><span>${m.name}</span>${m === current ? '<small>you are here</small>' : ''}
            </a>`).join('')}
        </div>
        <button type="button" class="bw-nav-send" id="bw-nav-send-btn" title="Send this world straight into your game / mod manager profile (needs the launcher: python tools/betterworlds.py)">🚀 Send to Game</button>
      `;
      this.el = nav;

      const btn = nav.querySelector('#bw-nav-menu-btn');
      const menu = nav.querySelector('#bw-nav-menu');
      const setOpen = (open) => { menu.classList.toggle('open', open); btn.setAttribute('aria-expanded', open ? 'true' : 'false'); };
      btn.addEventListener('click', (e) => { e.stopPropagation(); setOpen(!menu.classList.contains('open')); });
      document.addEventListener('click', (e) => { if (!nav.contains(e.target)) setOpen(false); });
      document.addEventListener('keydown', (e) => { if (e.key === 'Escape') setOpen(false); });
      nav.querySelector('#bw-nav-send-btn').addEventListener('click', () => { setOpen(false); Launcher.openModal(); });
      // Keep clicks inside the nav from reaching canvas tools underneath.
      ['mousedown', 'pointerdown', 'wheel'].forEach(t => nav.addEventListener(t, (e) => e.stopPropagation()));

      this.dock();
    },

    // Docks the nav into the page instead of floating over it: a page-provided slot first ([data-bw-nav-slot]), then a row under the
    // title of the page's #sidebar, then the shared canvas toolbar (right after "Hub"). Only a page with none of these gets the small
    // floating pill in the bottom-right corner.
    dock() {
      const nav = this.el;
      if (!nav) return;
      const slot = document.querySelector('[data-bw-nav-slot]');
      const sidebar = document.getElementById('sidebar');
      const toolbar = document.querySelector('.bw-backdrop-widget');
      if (slot) {
        if (nav.parentElement !== slot) slot.appendChild(nav);
        nav.classList.remove('floating');
      } else if (sidebar && sidebar.firstElementChild) {
        // Studio pages: a row right under the page title in the left sidebar, where it never covers the map or its tools.
        let row = sidebar.querySelector(':scope > .bw-nav-row');
        if (!row) {
          row = document.createElement('div');
          row.className = 'bw-nav-row';
          row.style.cssText = 'display:flex; align-items:center; gap:6px; margin:6px 0 10px; flex-wrap:wrap;';
          const head = sidebar.firstElementChild;
          head.after(row);
        }
        if (nav.parentElement !== row) row.appendChild(nav);
        nav.classList.remove('floating');
      } else if (toolbar) {
        const hub = toolbar.querySelector(':scope > a.bw-widget-btn');
        const ref = hub ? hub.nextSibling : toolbar.firstChild;
        if (nav.parentElement !== toolbar) toolbar.insertBefore(nav, ref);
        nav.classList.remove('floating');
      } else {
        if (nav.parentElement !== document.body) document.body.appendChild(nav);
        nav.classList.add('floating');
      }
    },

    navigate(url, evt) {
      if (evt) evt.preventDefault();
      // Save the project, then wait for any terrain-raster write that is queued OR already running before leaving (a transaction
      // abandoned mid-write is lost). Bounded, so a broken browser store can never trap the user on the page.
      try { ProjectStore.save(); } catch (e) {}
      const go = () => { window.location.href = url; };
      let done = false;
      const once = () => { if (!done) { done = true; go(); } };
      let busy = false;
      try { busy = TerrainGenerator.isPersisting(); } catch (e) { busy = false; }
      if (!busy) { once(); return; }
      engineToast('Saving your terrain before leaving...', 'ok');
      const settled = () => { try { return TerrainGenerator.flushPersist().then(() => (TerrainGenerator.isPersisting() ? settled() : null)); } catch (e) { return Promise.resolve(); } };
      settled().then(once, once);
      setTimeout(once, 10000);
    }
  };

  const UniversalCanvasZoom = {
    init() {
      if (typeof document === 'undefined') return;
      if (document.getElementById('overviewCanvas') && document.getElementById('overviewContainer')) {
        return; // overview page handles its own zoom
      }

      const canvas = document.querySelector('canvas#mountainCanvas, canvas#oceanCanvas, canvas#floraCanvas, canvas#mapCanvas, canvas#radarCanvas, canvas#lakeCanvas, canvas#routeCanvas, canvas#townCanvas, canvas#locCanvas') ||
                     document.querySelector('#viewport canvas, #canvas-container canvas, .canvas-container canvas');
      if (!canvas) return;
      if (canvas.__bwZoomInitialized) return;
      // Pages that implement their own zoom (painter.html) opt out so the wheel is not applied twice.
      if (canvas.dataset && canvas.dataset.bwOwnZoom === '1') return;
      canvas.__bwZoomInitialized = true;

      const parent = canvas.parentElement || document.body;

      let zoom = 1.0;
      let panX = 0;
      let panY = 0;
      let isPanning = false;
      let startX = 0;
      let startY = 0;

      const applyTransform = () => {
        canvas.style.transform = `translate(${panX}px, ${panY}px) scale(${zoom})`;
        canvas.style.transformOrigin = 'center center';
        const hud = document.getElementById('bw-universal-zoom-hud');
        if (hud) {
          hud.querySelector('#bw-zoom-val').textContent = `${Math.round(zoom * 100)}%`;
        }
      };

      parent.addEventListener('wheel', (e) => {
        if (e.target.closest('#sidebar, .section, input, select, textarea, button, #bw-universal-navbar')) return;
        e.preventDefault();
        const dy = e.deltaY;
        if (dy === 0) return;
        const factor = Math.exp(-Math.sign(dy) * Math.min(Math.abs(dy), 100) * 0.002);
        const oldZoom = zoom;
        const newZoom = Math.max(0.4, Math.min(10.0, zoom * factor));
        if (Math.abs(newZoom - oldZoom) < 0.001) return;

        const rect = canvas.getBoundingClientRect();
        const mouseX = e.clientX - rect.left - rect.width / 2;
        const mouseY = e.clientY - rect.top - rect.height / 2;

        const ratio = newZoom / oldZoom;
        // mouseX/Y are measured from the CURRENT (panned) centre, so the offset from the untransformed centre is mouseX + panX.
        panX = (mouseX + panX) - ratio * mouseX;
        panY = (mouseY + panY) - ratio * mouseY;
        zoom = newZoom;

        if (zoom <= 1.0 && Math.abs(panX) < 10 && Math.abs(panY) < 10) {
          panX = 0;
          panY = 0;
        }
        applyTransform();
      }, { passive: false });

      window.addEventListener('mousedown', (e) => {
        if (e.button === 1 || (e.button === 0 && (e.altKey || e.shiftKey || window.__bwSpaceDown))) {
          if (e.target.closest('#sidebar, input, select, textarea, button, #bw-universal-navbar')) return;
          isPanning = true;
          startX = e.clientX - panX;
          startY = e.clientY - panY;
          canvas.style.cursor = 'grab';
          e.preventDefault();
        }
      });

      window.addEventListener('mousemove', (e) => {
        if (!isPanning) return;
        panX = e.clientX - startX;
        panY = e.clientY - startY;
        applyTransform();
      });

      window.addEventListener('mouseup', () => {
        if (isPanning) {
          isPanning = false;
          canvas.style.cursor = '';
        }
      });

      const hud = document.createElement('div');
      hud.id = 'bw-universal-zoom-hud';
      hud.style.cssText = `
        position: absolute;
        bottom: 16px;
        left: 16px;
        z-index: 10000;
        display: flex;
        align-items: center;
        gap: 4px;
        background: rgba(11, 17, 26, 0.92);
        border: 1px solid rgba(0, 229, 255, 0.3);
        padding: 4px 8px;
        border-radius: 18px;
        font-size: 0.72rem;
        font-family: monospace;
        color: #94a3b8;
        backdrop-filter: blur(10px);
        box-shadow: 0 4px 18px rgba(0,0,0,0.5);
        user-select: none;
      `;
      hud.innerHTML = `
        <span style="color:#00e5ff; font-weight:bold; min-width:38px; text-align:center;" id="bw-zoom-val">100%</span>
        <button type="button" id="bw-zoom-out" style="padding:2px 7px; background:#1b2838; border:1px solid #2e445b; color:#e2e8f0; border-radius:10px; cursor:pointer;" title="Zoom Out (-)">−</button>
        <button type="button" id="bw-zoom-in" style="padding:2px 7px; background:#1b2838; border:1px solid #2e445b; color:#e2e8f0; border-radius:10px; cursor:pointer;" title="Zoom In (+)">+</button>
        <button type="button" id="bw-zoom-rst" style="padding:2px 7px; background:#1b2838; border:1px solid #2e445b; color:#e2e8f0; border-radius:10px; cursor:pointer;" title="Reset Zoom (100%)">⟲</button>
        <span style="font-size:0.65rem; color:#64748b; margin-left:4px;" title="Scroll wheel over map to zoom | Middle-click or Alt+Drag to pan">ℹ️ Wheel/Alt+Drag</span>
      `;

      hud.querySelector('#bw-zoom-in').addEventListener('click', () => {
        zoom = Math.min(10.0, zoom * 1.25);
        applyTransform();
      });
      hud.querySelector('#bw-zoom-out').addEventListener('click', () => {
        zoom = Math.max(0.4, zoom / 1.25);
        if (zoom <= 1.0) { panX = 0; panY = 0; }
        applyTransform();
      });
      hud.querySelector('#bw-zoom-rst').addEventListener('click', () => {
        zoom = 1.0;
        panX = 0;
        panY = 0;
        applyTransform();
      });

      parent.appendChild(hud);
      try { ChromeLayout.watchLift(hud); } catch (e) {}
    }
  };

  if (typeof window !== 'undefined') {
    window.WorldState = State;
    window.ProjectStore = ProjectStore;
    window.TerrainGenerator = TerrainGenerator;
    window.WorldBackdrop = WorldBackdrop;
    window.WorldPalette = WorldPalette;
    window.UniversalCanvasOverlay = UniversalCanvasOverlay;
    window.UniversalNavBar = UniversalNavBar;
    window.UniversalCanvasZoom = UniversalCanvasZoom;
    window.GameExport = GameExport;
    window.PngCodec = PngCodec;
    window.isPointInPolygon2D = isPointInPolygon2D;
    window.distToSegment2D = distToSegment2D;
    window.distToPolyline2D = distToPolyline2D;
    window.isPointInPaintStroke = isPointInPaintStroke;
    window.openNewWorldModal = () => WorldBackdrop.openNewWorldModal();
    window.WorldSizeInfo = WorldSizeInfo;
    try { TerrainGenerator.restoreImportedMaps(); TerrainGenerator.restoreDeltaLayer(); TerrainGenerator.restoreAltLayer(); TerrainGenerator.restoreHazardLayers(); TerrainGenerator.restoreBcLayers(); } catch (e) { console.warn('[BetterWorlds] terrain restore failed:', e); }

    StudioDiag.configureSnapshot(() => {
      const m = TerrainGenerator.importedMaps;
      return {
        rasterBytes: m ? (m.elev ? m.elev.byteLength : 0) + (m.biome ? m.biome.byteLength : 0) : 0,
        undoBytes: ProjectStore.estimateUndoBytes(),
        undoDepth: ProjectStore.undoStack.length, redoDepth: ProjectStore.redoStack.length,
        persisting: TerrainGenerator.isPersisting()
      };
    });
    StudioDiag.startWatchdog();

    const mountChrome = () => {
      try { UniversalNavBar.mount(); } catch (e) { console.warn('[BetterWorlds] nav bar:', e); }
      try { UniversalCanvasZoom.init(); } catch (e) { console.warn('[BetterWorlds] canvas zoom:', e); }
    };
    if (document.readyState === 'loading') {
      window.addEventListener('DOMContentLoaded', mountChrome);
    } else {
      setTimeout(mountChrome, 0);
    }
  }

  return {
    VERSION, SEA_Y, GameDatum,
    WorldState: State,
    ProjectStore,
    TerrainGenerator,
    WorldBackdrop,
    WorldPalette,
    UniversalCanvasOverlay,
    UniversalNavBar,
    UniversalCanvasZoom,
    GameExport,
    Launcher,
    PngCodec,
    zipStore,
    // world size (contract ADDENDUM 3)
    WorldSizeInfo,
    // alt biomes (altbiomes.json options)
    normalizeAltOptions, altOptionDefaults, ALT_MODES,
    // project schema
    emptyProject, normalizeProject, migrateProject, zonesOf, layerTypeInt, LAYER_TYPE_INT, LAYER_TYPE_NAME, seaOffsetMeters,
    // geometry
    xzOf, isPointInPolygon2D, distToSegment2D, distToPolyline2D, isPointInPaintStroke,
    segmentsIntersect2D, segmentIntersectsPolygon, circleIntersectsPolygon, polygonsIntersect2D,
    getPaintStrokesInRegion, translatePaintStrokes,
    // the game's polar rings and the heat / cold / lava maps (section 4F)
    Polar, polarFlags, hazardOptions, HAZARD_KINDS, HAZARD_FILE, HAZARD_SCALE_KEY,
    // Better Continents 10's heightmap.cfg keys, the roughness / game-terrain layers and the start position (section 4H)
    BC_KEYS, BcTerrain, bcKeysClean, bcKeysOf, bcKeysCfgLines, bcKeysParse, bcLayerOptions, BC_LAYER_KINDS, ROUGHMAP_FILE, startPositionOf, startPositionCfgLines,
    CFG_MODELED_KEYS, cfgKeyInfo, cfgKeysReport, drawStartMarker, bcEdgeChoice, bcKeysWithEdge,
    // misc
    escapeHtml, engineToast, perlin01, TAB_ID,
    StudioDiag,
    // Better Continents' other maps (bc_maps.js; null until it is loaded)
    get BcMaps() { return bcMapsLib(); },
    // Better Continents' noise stack (noise.js; null until it is loaded)
    get Noise() { return noiseLib(); }
  };
});
