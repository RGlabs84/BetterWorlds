/**
 * BetterWorlds Studio - Expand World Data (EWD 1.73) support.
 * Provides:
 *  1. Valheim's own worldgen maths the preview needs to say what EWD places: Unity's Mathf.PerlinNoise and UnityEngine.Random (read from the
 *     1.0.20 dedicated server's UnityPlayer.so, not guessed), string.GetStableHashCode, the seed's offsets and WorldGenerator.GetBaseHeight.
 *  2. EWD's files: expand_biomes*.yaml (BiomeYaml) and expand_world*.yaml (WorldYaml) read as EWD reads them (field names, types, defaults, the
 *     file order, the biome bits), plus the switches of expand_world_data.cfg that change placement.
 *  3. A port of EWD's BiomeCalculator (Get, GetLegacy, WorldEntry) and of its per-biome height rules (BiomeHeight.ApplyHeight).
 *  4. The colours the Studio gives EWD biomes in biomemap.png, and biomemap_names.json (contract 0.11.2, format 3).
 *
 * Every number here is a C# float: Math.fround after each float operation, in the order the decompiled code does it. Where Valheim widens to
 * double (its decompile shows the casts) the double is kept. Source: libs-Tools/1.0/thirdparty/expand-world-data-2026-09-29 (EWD 1.73.0 decompile).
 */
(function (root, factory) {
  if (typeof define === 'function' && define.amd) {
    define(['js-yaml'], factory);
  } else if (typeof module === 'object' && module.exports) {
    let yaml = null;
    try { yaml = require('./lib/js-yaml.min.js'); } catch (e) { yaml = null; }
    module.exports = factory(yaml);
  } else {
    root.BetterWorldsEWD = factory(root.jsyaml || null);
  }
})(typeof self !== 'undefined' ? self : this, function (jsyaml) {
  'use strict';

  const f = Math.fround;
  const PI_F = f(Math.PI);

  // =====================================================================================================================================
  // 1. Unity and Valheim maths
  // =====================================================================================================================================

  // Mathf.PerlinNoise = PerlinNoise::NoiseNormalized (UnityPlayer.so of the 1.0.20 dedicated server, functions at 0xc865b0 and 0x12202f0):
  // Ken Perlin's improved noise at z = 0 over |x|, |y| (the noise is mirrored at 0), fade t^3 (t (6 t - 15) + 10), then (n + 0.69) / 1.483.
  // The permutation is the reference one (int32[512] at 0x36e510). Single precision throughout, in the binary's order of operations.
  const PERM = (function () {
    const p = [151,160,137,91,90,15,131,13,201,95,96,53,194,233,7,225,140,36,103,30,69,142,8,99,37,240,21,10,23,190,6,148,247,120,234,75,0,26,197,62,94,252,219,203,117,35,11,32,57,177,33,88,237,149,56,87,174,20,125,136,171,168,68,175,74,165,71,134,139,48,27,166,77,146,158,231,83,111,229,122,60,211,133,230,220,105,92,41,55,46,245,40,244,102,143,54,65,25,63,161,1,216,80,73,209,76,132,187,208,89,18,169,200,196,135,130,116,188,159,86,164,100,109,198,173,186,3,64,52,217,226,250,124,123,5,202,38,147,118,126,255,82,85,212,207,206,59,227,47,16,58,17,182,189,28,42,223,183,170,213,119,248,152,2,44,154,163,70,221,153,101,155,167,43,172,9,129,22,39,253,19,98,108,110,79,113,224,232,178,185,112,104,218,246,97,228,251,34,242,193,238,210,144,12,191,179,162,241,81,51,145,235,249,14,239,107,49,192,214,31,181,199,106,157,184,84,204,176,115,121,50,45,127,4,150,254,138,236,205,93,222,114,67,29,24,72,243,141,128,195,78,66,215,61,156,180];
    const out = new Int32Array(512);
    for (let i = 0; i < 512; i++) out[i] = p[i & 255];
    return out;
  })();
  const NEG_ONE = f(-1), SIX = f(6), M15 = f(-15), TEN = f(10), N069 = f(0.69), N1483 = f(1.483);

  /** One gradient of the improved noise at z = 0: u = h < 8 ? x : y, v = h < 4 ? y : (h == 12 || h == 14) ? x : 0, signs from bits 0 and 1. */
  function grad(h, x, y) {
    const k = h & 15;
    let u = k < 8 ? x : y;
    let v = k < 4 ? y : ((k | 2) === 14 ? x : 0);
    if (h & 1) u = -u;
    if (h & 2) v = -v;
    return f(u + v);
  }

  /** UnityEngine.Mathf.PerlinNoise(x, y) for float arguments; -0.14 .. 1.14 in practice. */
  function unityPerlin(x, y) {
    x = Math.abs(f(x)); y = Math.abs(f(y));
    const xi = Math.trunc(x), yi = Math.trunc(y);          // cvttss2si; the arguments here never reach 2^31
    const X = xi & 255, Y = yi & 255;
    const xf = f(x - xi), yf = f(y - yi);
    const xc = Math.min(1, xf), yc = Math.min(1, yf);       // minss 1.0: the fade sees at most 1
    const u = f(f(xc * f(xc * xc)) * f(f(f(f(xc * SIX) + M15) * xc) + TEN));
    const v = f(f(yc * f(yc * yc)) * f(f(f(f(SIX * yc) + M15) * yc) + TEN));
    const x1 = f(NEG_ONE + xf), y1 = f(NEG_ONE + yf);
    const A = PERM[X] + Y, B = PERM[X + 1] + Y;
    const g1 = grad(PERM[PERM[A]], xf, yf), g2 = grad(PERM[PERM[B]], x1, yf);
    const g3 = grad(PERM[PERM[A + 1]], xf, y1), g4 = grad(PERM[PERM[B + 1]], x1, y1);
    const l1 = f(g1 + f(f(g2 - g1) * u));
    const l2 = f(g3 + f(f(g4 - g3) * u));
    const n = f(l1 + f(f(l2 - l1) * v));
    return f(f(n + N069) / N1483);
  }

  /** Valheim's string.GetStableHashCode (assembly_utils): two interleaved djb2 hashes. World.m_seed = seedName.GetStableHashCode() ("" -> 0). */
  function stableHash(str) {
    str = String(str == null ? '' : str);
    let a = 5381, b = 5381;
    for (let i = 0; i < str.length && str.charCodeAt(i) !== 0; i += 2) {
      a = (Math.imul(a, 33) ^ str.charCodeAt(i)) | 0;
      if (i === str.length - 1 || str.charCodeAt(i + 1) === 0) break;
      b = (Math.imul(b, 33) ^ str.charCodeAt(i + 1)) | 0;
    }
    return (a + Math.imul(b, 1566083941)) | 0;
  }

  /**
   * UnityEngine.Random (UnityPlayer.so 0xc8bb90 / 0xc8bc40): xorshift128. InitState(seed): x = seed, y = x * 1812433253 + 1, z, w likewise.
   * Range(int min, int max): min < max -> min + next() % (max - min) (unsigned); min > max -> min - next() % (min - max); else min.
   */
  class UnityRandom {
    constructor(seed) { this.initState(seed | 0); }
    initState(seed) {
      this.x = seed >>> 0;
      this.y = (Math.imul(this.x, 1812433253) + 1) >>> 0;
      this.z = (Math.imul(this.y, 1812433253) + 1) >>> 0;
      this.w = (Math.imul(this.z, 1812433253) + 1) >>> 0;
    }
    next() {
      const t = (this.x ^ (this.x << 11)) >>> 0;
      this.x = this.y; this.y = this.z; this.z = this.w;
      this.w = (this.w ^ (this.w >>> 19) ^ t ^ (t >>> 8)) >>> 0;
      return this.w;
    }
    range(min, max) {
      min |= 0; max |= 0;
      if (min < max) { const span = (max - min) >>> 0; return (min + (this.next() % span)) | 0; }
      if (min > max) { const span = (min - max) >>> 0; return (min - (this.next() % span)) | 0; }
      return min;
    }
  }

  /** The world seed (an int) of a seed name, as World does it. A number is taken as the seed itself. */
  function worldSeed(seed) {
    if (typeof seed === 'number' && Number.isFinite(seed)) return seed | 0;
    const s = String(seed == null ? '' : seed);
    return s === '' ? 0 : stableHash(s);
  }

  /**
   * The offsets a world's generator draws (WorldGenerator's constructor: InitState(seed), m_offset0..3, the river and stream seeds, m_offset4),
   * then the four EWD draws in its Pregenerate prefix (SetBiomeOffsets: AshLands, DeepNorth, Mountain, Ocean; Swamp/Plains/BlackForest/Meadows/
   * Mistlands reuse m_offset0..4). Exact as long as no other mod draws from UnityEngine.Random in between.
   */
  function worldOffsets(seed) {
    const rnd = new UnityRandom(worldSeed(seed));
    const o = {};
    o.offset0 = rnd.range(-10000, 10000);
    o.offset1 = rnd.range(-10000, 10000);
    o.offset2 = rnd.range(-10000, 10000);
    o.offset3 = rnd.range(-10000, 10000);
    o.riverSeed = rnd.range(-2147483648, 2147483647);
    o.streamSeed = rnd.range(-2147483648, 2147483647);
    o.offset4 = rnd.range(-10000, 10000);
    o.ashlands = rnd.range(-10000, 10000);
    o.deepNorth = rnd.range(-10000, 10000);
    o.mountain = rnd.range(-10000, 10000);
    o.ocean = rnd.range(-10000, 10000);
    return o;
  }

  // DUtils (assembly_utils): Valheim's double helpers.
  const clamp01d = (v) => (v > 1 ? 1 : (v < 0 ? 0 : v));
  const lerpStepF = (l, h, v) => f(clamp01d((v - l) / (h - l)));                        // DUtils.LerpStep(float, float, float)
  const smoothStepF = (a, b, x) => { const t = f(clamp01d((x - a) / (b - a))); return f(t * t * (3 - 2 * t)); };
  const lerpF = (a, b, t) => (t <= 0 ? a : (t >= 1 ? b : f(a * (1.0 - t) + b * t)));   // DUtils.Lerp: clamped, double inside
  const lengthF = (x, y) => f(Math.sqrt(x * x + y * y));                                 // DUtils.Length(float, float)
  const perlinD = (x, y) => unityPerlin(f(x), f(y));                                     // DUtils.PerlinNoise(double, double)

  const C002 = 0.0020000000949949026, C003 = 0.003000000026077032, C005 = 0.004999999888241291, C01 = 0.009999999776482582;

  /**
   * WorldGenerator.GetBaseHeight(wx, wy, menuTerrain: false) (Valheim 1.0.17/1.0.20, units of 200 m; 0.02 = 4 m above the sea's 30 m).
   * off: { offset0, offset1 } (worldOffsets). opts.radius / opts.totalRadius: the edge (10000 / 10500, or what BetterWorlds' edge transpiler
   * writes for a bigger world); opts.minMountainDistance: 1000 (1500 for world-generator version 0).
   */
  function vanillaBaseHeight(wx, wy, off, opts) {
    const o = opts || {};
    const R = o.radius == null ? 10000 : f(o.radius), T = o.totalRadius == null ? 10500 : f(o.totalRadius);
    const minMtn = o.minMountainDistance == null ? 1000 : o.minMountainDistance;
    wx = f(wx); wy = f(wy);
    const num6 = lengthF(wx, wy);
    const num7 = wx + 100000.0 + off.offset0;
    const num8 = wy + 100000.0 + off.offset1;
    let num9 = 0;
    num9 = f(num9 + perlinD(num7 * C002 * 0.5, num8 * C002 * 0.5) * perlinD(num7 * C003 * 0.5, num8 * C003 * 0.5) * 1.0);
    num9 = f(num9 + perlinD(num7 * C002 * 1.0, num8 * C002 * 1.0) * perlinD(num7 * C003 * 1.0, num8 * C003 * 1.0) * num9 * 0.8999999761581421);
    num9 = f(num9 + perlinD(num7 * C005 * 1.0, num8 * C005 * 1.0) * perlinD(num7 * C01 * 1.0, num8 * C01 * 1.0) * 0.5 * num9);
    num9 = f(num9 - 0.07000000029802322);
    const num10 = perlinD(num7 * C002 * 0.25 + 0.12300000339746475, num8 * C002 * 0.25 + 0.15123000741004944);
    const num11 = perlinD(num7 * C002 * 0.25 + 0.32100000977516174, num8 * C002 * 0.25 + 0.23100000619888306);
    const v = Math.abs(f(num10 - num11));
    let num12 = f(1.0 - lerpStepF(f(0.02), f(0.12), v));
    num12 = f(num12 * smoothStepF(744, 1000, num6));
    num9 = f(num9 * (1.0 - num12));
    if (num6 > R) {
      const t = lerpStepF(R, T, num6);
      num9 = lerpF(num9, f(-0.2), t);
      const num13 = f(T - 10);
      if (num6 > num13) {
        const t2 = f(clamp01d(f(f(num6 - num13) / f(T - num13))));                      // Utils.LerpStep (float maths)
        num9 = lerpF(num9, -2, t2);
      }
      return num9;
    }
    if (num6 < minMtn && num9 > f(0.28)) {
      const t3 = f(clamp01d((num9 - 0.2800000011920929) / 0.09999999403953552));
      num9 = lerpF(lerpF(f(0.28), f(0.38), t3), num9, lerpStepF(minMtn - 400.0, minMtn, num6));
    }
    return num9;
  }

  const C001 = 0.0010000000474974513;

  /**
   * WorldGenerator.GetBiome(wx, wy, oceanLevel 0.02, waterAlwaysOcean false), the game's own rule (no Expand World Data), at the numbers BetterWorlds'
   * layout transpilers write (lv = world_backdrop's layoutValues: vanilla's 2000 / 6000 / 3000 / ... x the layout ratio). Returns a Heightmap.Biome bit.
   * hz: { isAshlands(wx, wy), isDeepnorth(wx, wy) } (the ring, or the heat / cold map); base: the base height at the point (vanillaBaseHeight).
   */
  function vanillaBiome(wx, wy, off, lv, hz, base) {
    wx = f(wx); wy = f(wy);
    const num = lengthF(wx, wy);
    const num2 = f(f(Math.sin(f(f(Math.atan2(wx, wy)) * 20.0))) * 100.0);      // (float)(WorldAngle(wx, wy) * 100.0)
    if (hz.isAshlands(wx, wy)) return BIT.AshLands;
    if (base <= f(0.02)) return BIT.Ocean;
    if (hz.isDeepnorth(wx, wy)) return BIT.DeepNorth;
    if (base > f(0.4)) return BIT.Mountain;
    const pn = (o) => perlinD(f(o + wx) * C001, f(o + wy) * C001);
    if (pn(off.offset0) > f(0.6) && num > lv.swampMin && num < lv.swampMax && base > f(0.05) && base < f(0.25)) return BIT.Swamp;
    if (pn(off.offset4) > f(0.4) && num > f(lv.mistlandsMin + num2) && num < lv.mistlandsMax) return BIT.Mistlands;
    if (pn(off.offset1) > f(0.4) && num > f(lv.plainsMin + num2) && num < lv.plainsMax) return BIT.Plains;
    if (pn(off.offset2) > f(0.4) && num > f(lv.blackForestPatchMin + num2) && num < lv.blackForestPatchMax) return BIT.BlackForest;
    if (num > f(lv.blackForestAllMin + num2)) return BIT.BlackForest;
    return BIT.Meadows;
  }

  // =====================================================================================================================================
  // 2. Expand World Data's files
  // =====================================================================================================================================

  /** Heightmap.Biome: the ten vanilla names and bits (BiomeManager.OriginalBiomes). */
  const BIT = { None: 0, Meadows: 1, Swamp: 2, Mountain: 4, BlackForest: 8, Plains: 16, AshLands: 32, DeepNorth: 64, Ocean: 256, Mistlands: 512 };
  const VANILLA_NAMES = Object.keys(BIT);
  /** The Studio's base biome ids (palette.js) of the vanilla bits. */
  const STUDIO_ID = { 1: 'meadows', 2: 'swamp', 4: 'mountain', 8: 'blackForest', 16: 'plains', 32: 'ashlands', 64: 'deepNorth', 256: 'ocean', 512: 'mistlands' };

  // Every field of EWD 1.73's BiomeYaml and WorldYaml with its C# type and default (the yaml keys are the C# names: CamelCaseNamingConvention).
  //   s = string, f = float, b = bool, nf = float? (null = not set), ns = string? (null = not set), c = UnityEngine.Color? (r, g, b, a mapping),
  //   env = BiomeEnvironment[], status = StatusData[]
  const BIOME_FIELDS = {
    biome: ['s', ''], name: ['s', ''], terrain: ['s', ''], nature: ['s', ''], altitudeMultiplier: ['f', 1], waterDepthMultiplier: ['f', 1],
    minimumAltitude: ['f', -1000], maximumAltitude: ['f', 10000], excessFactor: ['f', 0.5], forestMultiplier: ['f', 1], altitudeDelta: ['f', 0],
    environments: ['env', null], paint: ['s', ''], color: ['c', null], mapColorMultiplier: ['f', 1], mapColor: ['c', null], colorMap: ['ns', null],
    colorTerrain: ['ns', null], colorWaterSurface: ['ns', null], colorWaterTop: ['ns', null], colorWaterBottom: ['ns', null], colorWaterShallow: ['ns', null],
    musicMorning: ['s', 'morning'], musicEvening: ['s', 'evening'], musicDay: ['s', ''], musicNight: ['s', ''], noBuild: ['b', false],
    statusEffects: ['status', null], lava: ['s', ''], lavaAmount: ['f', 1], lavaStretch: ['f', 1]
  };
  const WORLD_FIELDS = {
    biome: ['s', ''], territory: ['s', ''], maxAltitude: ['f', 10000], minAltitude: ['f', -1000], maxDistance: ['f', 1], minDistance: ['f', 0],
    maxSector: ['f', 1], minSector: ['f', 0], centerX: ['f', 0], centerY: ['f', 0], amount: ['f', 1], stretch: ['f', 1], seed: ['s', ''],
    wiggleDistance: ['b', true], wiggleSector: ['b', true], wiggleDistanceLength: ['nf', null], wiggleDistanceWidth: ['nf', null],
    wiggleSectorLength: ['nf', null], wiggleSectorWidth: ['nf', null], boiling: ['s', '']
  };
  const ENV_FIELDS = { environment: ['s', ''], weight: ['f', 1], ashlandsOverride: ['nb', null], deepNorthOverride: ['nb', null], requiredGlobalKeys: ['s', ''],
    forbiddenGlobalKeys: ['s', ''], requiredPlayerKeys: ['s', ''], forbiddenPlayerKeys: ['s', ''] };
  const STATUS_FIELDS = { name: ['s', ''], requiredGlobalKeys: ['s', ''], forbiddenGlobalKeys: ['s', ''], requiredPlayerKeys: ['s', ''], forbiddenPlayerKeys: ['s', ''],
    day: ['b', false], night: ['b', false], immuneWithResist: ['b', false], duration: ['f', 0], damage: ['f', 0], damageIgnoreArmor: ['f', 0], damageIgnoreAll: ['f', 0] };
  const COLOR_FIELDS = { r: ['f', 0], g: ['f', 0], b: ['f', 0], a: ['f', 0] };      // a Color the deserializer builds starts at (0, 0, 0, 0)

  /** C# float.Parse(s, NumberStyles.Float, InvariantCulture) (and YAML's .inf / .nan): a float32, or NaN when it would throw. */
  function csFloat(v) {
    const t = String(v).trim();
    if (/^[-+]?\.(inf|Inf|INF)$/.test(t)) return t[0] === '-' ? -Infinity : Infinity;
    if (/^\.(nan|NaN|NAN)$/.test(t)) return NaN;
    if (t === 'Infinity' || t === '-Infinity') return t[0] === '-' ? -Infinity : Infinity;
    if (!/^[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?$/.test(t)) return NaN;
    return f(Number(t));
  }
  const BOOL_TRUE = new Set(['true', 'True', 'TRUE', 'yes', 'Yes', 'YES', 'y', 'Y', 'on', 'On', 'ON']);
  const BOOL_FALSE = new Set(['false', 'False', 'FALSE', 'no', 'No', 'NO', 'n', 'N', 'off', 'Off', 'OFF']);
  const isNullScalar = (v) => v === null || v === undefined || v === '' || v === '~' || v === 'null' || v === 'Null' || v === 'NULL';

  /**
   * One mapping of the yaml (js-yaml FAILSAFE: every scalar a string) as the C# object YamlDotNet would build. Unknown keys are dropped and named in
   * `unknown` (EWD's strict deserializer then fails and its lenient one ignores them); a value of the wrong type throws (the lenient one fails too).
   */
  function typed(raw, fields, where, unknown) {
    if (raw === null || typeof raw !== 'object' || Array.isArray(raw)) throw new Error(where + ': an entry must be a mapping (key: value lines)');
    const out = {};
    for (const k of Object.keys(fields)) { const d = fields[k][1]; out[k] = d; }
    for (const key of Object.keys(raw)) {
      const spec = fields[key];
      if (!spec) { unknown.add(key); continue; }
      const v = raw[key], type = spec[0], here = where + ' ' + key;
      if (type === 's' || type === 'ns') {
        if (v !== null && typeof v === 'object') throw new Error(here + ': expected text');
        out[key] = isNullScalar(v) ? (type === 'ns' ? null : (v === '' ? '' : null)) : String(v);
      } else if (type === 'f' || type === 'nf') {
        if (isNullScalar(v)) { if (type === 'nf') { out[key] = null; continue; } throw new Error(here + ': expected a number'); }
        if (typeof v === 'object') throw new Error(here + ': expected a number');
        const n = csFloat(v);
        if (Number.isNaN(n) && !/nan/i.test(String(v))) throw new Error(here + ': "' + v + '" is not a number');
        out[key] = n;
      } else if (type === 'b' || type === 'nb') {
        if (isNullScalar(v) && type === 'nb') { out[key] = null; continue; }
        if (BOOL_TRUE.has(String(v))) out[key] = true;
        else if (BOOL_FALSE.has(String(v))) out[key] = false;
        else throw new Error(here + ': "' + v + '" is not true / false');
      } else if (type === 'c') {
        if (isNullScalar(v)) { out[key] = null; continue; }
        out[key] = typed(v, COLOR_FIELDS, here, unknown);
      } else if (type === 'env' || type === 'status') {
        if (isNullScalar(v)) { out[key] = null; continue; }
        if (!Array.isArray(v)) throw new Error(here + ': expected a list');
        out[key] = v.map((e, i) => typed(e, type === 'env' ? ENV_FIELDS : STATUS_FIELDS, here + '[' + i + ']', unknown));
      }
    }
    return out;
  }

  /**
   * One yaml file as EWD's Yaml.Deserialize reads it: { entries, error, unknown }. A file that is not a list of mappings, or has a value of the wrong
   * type, gives no entries (EWD logs the error and the file contributes nothing); unknown keys are ignored (EWD logs an error and reads the rest).
   */
  function parseYamlList(text, kind, name) {
    const fields = kind === 'world' ? WORLD_FIELDS : BIOME_FIELDS;
    const unknown = new Set();
    if (!jsyaml) return { entries: [], error: 'the YAML reader (lib/js-yaml.min.js) is not loaded', unknown: [] };
    let doc;
    try { doc = jsyaml.load(String(text == null ? '' : text).replace(/^﻿/, ''), { schema: jsyaml.FAILSAFE_SCHEMA, filename: name || kind }); }
    catch (e) { return { entries: [], error: (name || kind) + ': ' + (e && e.message ? e.message.split('\n')[0] : e), unknown: [] }; }
    if (doc === null || doc === undefined || doc === '') return { entries: [], error: null, unknown: [] };
    if (!Array.isArray(doc)) return { entries: [], error: (name || kind) + ': the file must be a list of entries ("- biome: ...")', unknown: [] };
    try {
      const entries = doc.map((raw, i) => typed(raw, fields, (name || kind) + ' entry ' + (i + 1), unknown));
      return { entries, error: null, unknown: [...unknown] };
    } catch (e) {
      return { entries: [], error: e.message, unknown: [...unknown] };
    }
  }

  /** The file kind of a name (EWD's patterns expand_biomes*.yaml / expand_world*.yaml, any case), or null. */
  function fileKind(name) {
    const base = String(name || '').split(/[\\/]/).pop().toLowerCase();
    if (!base.endsWith('.yaml')) return null;
    if (base.startsWith('expand_biomes')) return 'biomes';
    if (base.startsWith('expand_world')) return 'world';
    return null;
  }

  /**
   * EWD's file order: Directory.GetFiles(expand_world, pattern, AllDirectories).Reverse(). On Windows the folder lists its files by name (NTFS order:
   * upper-cased, ordinal), the files of a folder before its subfolders, subfolders depth first by name; the list is then reversed. (A Linux server
   * lists files in the file system's own order, which can differ: the Studio says so.) paths: '/'-separated, relative to expand_world.
   */
  function orderFiles(paths) {
    const key = (s) => s.toUpperCase();
    const cmp = (a, b) => { const x = key(a), y = key(b); return x < y ? -1 : (x > y ? 1 : 0); };
    const tree = { files: [], dirs: new Map() };
    paths.forEach(p => {
      const parts = String(p).split('/').filter(Boolean);
      let node = tree;
      for (let i = 0; i < parts.length - 1; i++) {
        if (!node.dirs.has(parts[i])) node.dirs.set(parts[i], { files: [], dirs: new Map() });
        node = node.dirs.get(parts[i]);
      }
      node.files.push(p);
    });
    const out = [];
    const walk = (node) => {
      node.files.sort((a, b) => cmp(a.split('/').pop(), b.split('/').pop())).forEach(p => out.push(p));
      [...node.dirs.keys()].sort(cmp).forEach(d => walk(node.dirs.get(d)));
    };
    walk(tree);
    return out.reverse();
  }

  /** The switches of expand_world_data.cfg that change where biomes go (BepInEx cfg: "Key = value" lines). Defaults: EWD 1.73's. */
  function parseEwdCfg(text) {
    const out = { worldData: true, biomeData: true, legacyGeneration: false, wiggleFrequency: 20, wiggleWidth: 100, distanceWiggleLength: 500, distanceWiggleWidth: 0.01 };
    if (!text) return out;
    const map = {};
    String(text).split(/\r?\n/).forEach(line => {
      const t = line.trim();
      if (!t || t[0] === '#' || t[0] === ';' || t[0] === '[') return;
      const eq = t.indexOf('=');
      if (eq < 0) return;
      map[t.slice(0, eq).trim().toLowerCase()] = t.slice(eq + 1).trim();
    });
    const bool = (k, d) => (map[k] === undefined ? d : /^true$/i.test(map[k]));
    const num = (k, d) => { if (map[k] === undefined) return d; const n = csFloat(map[k]); return Number.isFinite(n) ? n : d; };
    out.worldData = bool('world data', true);
    out.biomeData = bool('biome data', true);
    out.legacyGeneration = bool('legacy generation', false);
    out.wiggleFrequency = num('wiggle frequency', 20);
    out.wiggleWidth = num('wiggle width', 100);
    out.distanceWiggleLength = num('distance wiggle length', 500);
    out.distanceWiggleWidth = num('distance wiggle width', 0.01);
    return out;
  }

  /**
   * A set of EWD files -> what EWD loads: { biomes: BiomeYaml[], world: WorldYaml[] | null (null = EWD's default world data), config, order: { biomes:
   * [paths], world: [paths] }, warnings: [] }. files: [{ path, text }] (a path relative to BepInEx/config/expand_world; a bare name is a top-level file),
   * cfgText: expand_world_data.cfg or null. As EWD: the main file (expand_biomes.yaml / expand_world.yaml) must exist for any file of its kind to be
   * read; files are read in orderFiles order; a file that fails to parse adds nothing.
   */
  function loadFiles(files, cfgText) {
    const warnings = [];
    const byKind = { biomes: [], world: [] };
    (files || []).forEach(fl => {
      if (!fl || typeof fl.text !== 'string') return;
      const path = String(fl.path || fl.name || '').replace(/\\/g, '/').replace(/^\/+/, '');
      const kind = fl.kind || fileKind(path);
      if (kind === 'biomes' || kind === 'world') byKind[kind].push({ path, text: fl.text });
    });
    const config = parseEwdCfg(cfgText);
    const read = (kind, main) => {
      const list = byKind[kind];
      if (!list.length) return { entries: null, order: [] };
      if (!list.some(x => x.path.toLowerCase() === main)) {
        warnings.push(`${list.map(x => x.path).join(', ')}: Expand World Data reads ${kind === 'biomes' ? 'expand_biomes*.yaml' : 'expand_world*.yaml'} only when ${main} exists in the expand_world folder, so ${list.length === 1 ? 'this file is' : 'these files are'} ignored.`);
        return { entries: null, order: [] };
      }
      const order = orderFiles(list.map(x => x.path));
      const entries = [];
      order.forEach(p => {
        const fl = list.find(x => x.path === p);
        const r = parseYamlList(fl.text, kind, p);
        if (r.error) warnings.push(`${p}: ${r.error}. Expand World Data skips this file.`);
        if (r.unknown.length) warnings.push(`${p}: unknown keys ${r.unknown.join(', ')} (Expand World Data logs an error and ignores them).`);
        r.entries.forEach(e => { e._file = p; entries.push(e); });
      });
      return { entries, order };
    };
    const b = read('biomes', 'expand_biomes.yaml'), w = read('world', 'expand_world.yaml');
    if (!config.biomeData && b.entries) warnings.push('expand_world_data.cfg has "Biome data = false": Expand World Data adds no biomes.');
    if (!config.worldData) warnings.push('expand_world_data.cfg has "World data = false": the game\'s own biome rules apply, not expand_world.yaml.');
    return { biomes: config.biomeData ? (b.entries || []) : [], world: w.entries && w.entries.length ? w.entries : null, config, order: { biomes: b.order, world: w.order }, warnings };
  }

  /** EWD's default world data (WorldManager.DefaultData), used when there is no expand_world.yaml. */
  function defaultWorld() {
    const W = (o) => Object.assign(typed({}, WORLD_FIELDS, 'default', new Set()), o);
    return [
      W({ biome: 'ashlands', centerY: f(0.4), minDistance: f(1.2), maxDistance: f(1.6), boiling: 'true' }),
      W({ biome: 'ocean', maxAltitude: -26 }),
      W({ biome: 'mountain', minAltitude: 50 }),
      W({ biome: 'deepnorth', centerY: f(-0.4), minDistance: f(1.2), maxDistance: f(1.6) }),
      W({ biome: 'swamp', wiggleDistance: false, minDistance: f(0.2), maxDistance: f(0.6), minAltitude: -20, maxAltitude: 20, amount: f(0.4) }),
      W({ biome: 'mistlands', minDistance: f(0.6), amount: f(0.6) }),
      W({ biome: 'plains', minDistance: f(0.3), maxDistance: f(0.8), amount: f(0.6) }),
      W({ biome: 'blackforest', minDistance: f(0.06), maxDistance: f(0.6), amount: f(0.6) }),
      W({ biome: 'blackforest', minDistance: f(0.5) }),
      W({ biome: 'meadows' })
    ];
  }

  /** DataManager.ToColor: "r, g, b[, a]" (0..1 floats; missing parts 0, alpha 1); null -> (0, 0, 0, 0). */
  function toColor(str) {
    if (str === null || str === undefined) return { r: 0, g: 0, b: 0, a: 0 };
    const a = String(str).split(',');
    const at = (i, d) => { if (a.length <= i) return d; const n = csFloat(a[i]); return Number.isNaN(n) ? d : n; };
    return { r: at(0, 0), g: at(1, 0), b: at(2, 0), a: at(3, 1) };
  }

  /** BiomeData (the parts the Studio uses): heights, colours, lava. valid = EWD keeps it (BiomeData.IsValid). */
  function biomeData(y) {
    const colorTerrain = y.color || toColor(y.colorTerrain);
    const colorMap = y.mapColor || toColor(y.colorMap);
    const lava = y.lava === '' ? (colorTerrain.a > f(0.929) && colorTerrain.r > f(0.929)) : y.lava === 'true';
    const d = {
      altitudeMultiplier: y.altitudeMultiplier, waterDepthMultiplier: y.waterDepthMultiplier, altitudeDelta: y.altitudeDelta,
      excessFactor: Math.abs(y.excessFactor), excessSign: y.excessFactor >= 0 ? 1 : -1,          // Mathf.Sign: 1 for 0 too
      minimumAltitude: y.minimumAltitude, maximumAltitude: y.maximumAltitude, mapColorMultiplier: y.mapColorMultiplier,
      colorTerrain, colorMap, forestMultiplier: y.forestMultiplier, lava, lavaAmount: y.lavaAmount, noBuild: y.noBuild,
      statusEffects: (y.statusEffects || []).length
    };
    d.valid = d.statusEffects > 0 || d.altitudeMultiplier !== 1 || d.waterDepthMultiplier !== 1 || d.altitudeDelta !== 0 || d.minimumAltitude !== -1000 ||
      d.maximumAltitude !== 10000 || d.mapColorMultiplier !== 1 || d.colorMap.a !== 0 || d.forestMultiplier !== 1 || d.lavaAmount !== 1;
    return d;
  }

  /**
   * The biomes EWD knows after loading this biome list (BiomeManager.Load): names, bits in file order (0x400 .. 0x80000000, then 0x80; "Too many biomes"
   * after 23), terrain / nature, data. Returns { byName: Map(lower -> biome), byBit: Map(bit -> biome), custom: [biome], errors }. A biome:
   * { bit, name (as in the yaml), display, vanilla, terrainBit, natureBit, terrain (Studio id), data, yaml }.
   */
  function registry(biomes) {
    const byName = new Map(), byBit = new Map(), custom = [], errors = [];
    VANILLA_NAMES.forEach(n => { const b = { bit: BIT[n], name: n, display: n, vanilla: true, terrainBit: BIT[n], natureBit: BIT[n], data: null, yaml: null }; byName.set(n.toLowerCase(), b); byBit.set(BIT[n], b); });
    let next = BIT.Mistlands;
    const seen = new Set();
    for (const y of (biomes || [])) {
      const low = String(y.biome || '').toLowerCase();
      if (seen.has(low)) errors.push(`"${y.biome}" is listed twice in the biome files: Expand World Data then stops loading its biome data with an error (terrain and nature of every biome are left as they were).`);
      seen.add(low);
      let b = byName.get(low);
      if (!b) {
        if (next === 128) { errors.push(`Too many biomes: Expand World Data has room for 23 added biomes; "${y.biome}" and the ones after it are not added.`); break; }
        next = next === BIT.Mistlands ? 1024 : (next === -2147483648 ? 128 : (next * 2) | 0);
        b = { bit: next, name: y.biome, display: y.name || y.biome, vanilla: false, terrainBit: next, natureBit: next, data: null, yaml: y };
        byName.set(low, b); byBit.set(next, b); custom.push(b);
      } else if (!b.vanilla || y.name) { if (y.name) b.display = y.name; }
      b.yaml = y;
      const d = biomeData(y);
      b.data = d.valid ? d : null;
      b.lava = d.lava;
      b.mapColor = d.colorMap.a > 0 ? d.colorMap : null;
      b.terrainColor = d.colorTerrain.a > 0 ? d.colorTerrain : null;
    }
    const dup = errors.some(e => /listed twice/.test(e));
    if (!dup) {
      for (const y of (biomes || [])) {
        const b = byName.get(String(y.biome || '').toLowerCase());
        if (!b) continue;
        const t = byName.get(String(y.terrain || '').toLowerCase());
        b.terrainBit = t ? t.bit : b.bit;
        const n = byName.get(String(y.nature || '').toLowerCase());
        b.natureBit = n ? n.bit : b.terrainBit;
      }
    }
    // BiomeManager.LavaBiomes: AshLands until EWD has loaded biome data; then exactly the biomes whose data says lava
    let lavaBits = 0;
    if (!(biomes && biomes.length)) lavaBits = BIT.AshLands;
    else for (const b of byBit.values()) if (b.yaml && b.lava) lavaBits |= b.bit;
    for (const b of byBit.values()) {
      b.terrain = STUDIO_ID[b.terrainBit] || null;
      b.nature = STUDIO_ID[b.natureBit] || null;
      b.id = b.vanilla ? STUDIO_ID[b.bit] || null : 'ewd:' + String(b.name).toLowerCase();
    }
    return { byName, byBit, custom, errors, lavaBits };
  }

  // =====================================================================================================================================
  // 3. BiomeCalculator (EWD 1.73), WorldEntry and BiomeHeight.ApplyHeight
  // =====================================================================================================================================

  /** DataManager.ToBiomes for a world entry's "biome": names (any case) or numbers, comma separated, OR'ed. "" -> None (WorldEntry skips it). */
  function toBiomes(str, reg, warnings, where) {
    if (String(str).toLowerCase() === 'none') return 0;
    let v = 0;
    String(str).split(',').map(x => x.trim()).filter(Boolean).forEach(t => {
      const b = reg.byName.get(t.toLowerCase());
      if (b) v |= b.bit;
      else if (/^[-+]?\d+$/.test(t)) v = (v + parseInt(t, 10)) | 0;
      else if (warnings) warnings.push(`${where}: invalid biome ${t} (Expand World Data skips the name).`);
    });
    return v;
  }

  /** new WorldEntry(yaml) at the world's radius (WorldInfo.Radius) and the cfg's wiggle settings. */
  function worldEntry(y, reg, world, cfg, warnings) {
    const R = f(world.radius);
    const conv = (p) => f(p * R);
    const e = { biome: 0, territory: y.territory };
    if (y.biome !== '' && y.biome !== null) e.biome = toBiomes(y.biome, reg, warnings, y._file || 'expand_world.yaml');
    const bb = reg.byBit.get(e.biome);
    e.biomeSeed = bb ? bb.terrainBit : e.biome;                 // BiomeManager.GetTerrain: identity for a biome it does not know
    e.seed = null;
    const sd = String(y.seed == null ? '' : y.seed).trim();
    if (/^[-+]?\d+$/.test(sd) && Number(sd) >= -2147483648 && Number(sd) <= 2147483647) e.seed = parseInt(sd, 10);
    else { const s = reg.byName.get(String(y.seed || '').toLowerCase()); if (s) e.biomeSeed = s.bit; }
    // boiling: "" and a lava biome -> 1, "true" -> 1, a number -> it (WorldEntry's constructor, in that order)
    e.boiling = 0;
    const lavaBits = reg.lavaBits;
    if (y.boiling === '' && (e.biome & lavaBits) !== 0) e.boiling = 1;
    if (y.boiling === 'true') e.boiling = 1;
    if (y.boiling !== '' && y.boiling !== null) { const bn = csFloat(y.boiling); if (!Number.isNaN(bn) && /^\s*[-+]?(\d|\.\d)/.test(String(y.boiling))) e.boiling = bn; }
    e.maxAltitude = y.maxAltitude; e.minAltitude = y.minAltitude;
    e.maxDistance = conv(y.maxDistance); e.minDistance = conv(y.minDistance);
    e.maxSector = y.maxSector; e.minSector = y.minSector;
    e.centerX = conv(y.centerX); e.centerY = conv(y.centerY);
    e.amount = y.amount; e.stretch = y.stretch;
    e.wiggleDistanceLength = f(cfg.wiggleFrequency); e.wiggleDistanceWidth = f(cfg.wiggleWidth);
    e.wiggleSectorLength = f(cfg.distanceWiggleLength); e.wiggleSectorWidth = f(cfg.distanceWiggleWidth);
    if (!y.wiggleDistance) e.wiggleDistanceWidth = 0;
    if (!y.wiggleSector) e.wiggleSectorWidth = 0;
    if (y.wiggleDistanceLength !== null) e.wiggleDistanceLength = y.wiggleDistanceLength;
    if (y.wiggleDistanceWidth !== null) e.wiggleDistanceWidth = y.wiggleDistanceWidth;
    if (y.wiggleSectorLength !== null) e.wiggleSectorLength = y.wiggleSectorLength;
    if (y.wiggleSectorWidth !== null) e.wiggleSectorWidth = y.wiggleSectorWidth;
    if (e.minSector < 0) e.minSector = f(e.minSector + 1);
    if (e.maxSector > 1) e.maxSector = f(e.maxSector - 1);
    return e;
  }

  /**
   * A ready calculator for one EWD set and world: { get(wx, wy, base?) -> biome bit, entries, checkAngles, reg }.
   * world: { radius, totalRadius, stretch = 1, biomeStretch = 1, waterLevel = 30 } (BetterWorlds tells EWD the world's radius and radius + edge).
   * offsets: worldOffsets(seed) (or any { offset0..4, ashlands, deepNorth, mountain, ocean }); baseHeight(wx, wy): the generator's base height
   * (defaults to vanillaBaseHeight with BetterWorlds' edge). set: loadFiles(...) (or { biomes, world, config }).
   */
  function calculator(set, world, offsets, baseHeight) {
    const cfg = Object.assign(parseEwdCfg(null), set && set.config ? set.config : {});
    const reg = registry(set && set.biomes ? set.biomes : []);
    const W = Object.assign({ stretch: 1, biomeStretch: 1, waterLevel: 30 }, world);
    W.radius = f(W.radius); W.totalRadius = f(W.totalRadius); W.stretch = f(W.stretch); W.biomeStretch = f(W.biomeStretch); W.waterLevel = f(W.waterLevel);
    const warnings = [];
    const yamls = set && set.world ? set.world : defaultWorld();
    const all = yamls.map(y => worldEntry(y, reg, W, cfg, warnings));
    const entries = all.filter(e => e.biome !== 0);
    const checkAngles = yamls.some(y => y.minSector !== 0 || y.maxSector !== 1);
    const offs = new Map([[BIT.Swamp, offsets.offset0], [BIT.Plains, offsets.offset1], [BIT.BlackForest, offsets.offset2], [BIT.Meadows, offsets.offset3],
      [BIT.Mistlands, offsets.offset4], [BIT.AshLands, offsets.ashlands], [BIT.DeepNorth, offsets.deepNorth], [BIT.Mountain, offsets.mountain], [BIT.Ocean, offsets.ocean]]);
    const offsetOf = (b) => { const v = offs.get(b); return f(v === undefined ? offsets.offset0 : v); };
    const bh = baseHeight || ((x, y) => vanillaBaseHeight(x, y, offsets, { radius: W.radius, totalRadius: W.totalRadius }));
    const F001 = f(0.001), M01 = f(-0.1);

    // BiomeCalculator.GetEntry (Get when legacy is false) and GetLegacy: the first entry whose rules hold at the point, or null (= Ocean). worldAngle =
    // Mathf.Atan2(wx, wy) of the unstretched point. alt: the altitude EWD derives from the generator's base height (BaseHeightToAltitude).
    function scan(wx, wy, alt, legacy) {
      const worldAngle = f(Math.atan2(wx, wy));
      const num = f(wx * W.stretch), num2 = f(wy * W.stretch);
      const magnitude = f(Math.sqrt(f(f(num * num) + f(num2 * num2))));
      if (magnitude > W.totalRadius) return null;
      let num4 = 0;
      if (checkAngles) num4 = f(f(f(worldAngle + PI_F) / 2) / PI_F);
      const radius = W.radius, num5 = f(wx / W.biomeStretch), num6 = f(wy / W.biomeStretch);
      for (const d of entries) {
        if (legacy ? (d.minAltitude > alt || d.maxAltitude < alt) : (d.minAltitude >= alt || d.maxAltitude <= alt)) continue;
        let num7 = magnitude, num8 = d.minDistance;
        if (num8 > 0 && d.wiggleDistanceWidth > 0) num8 = f(num8 + f(f(Math.sin(f(worldAngle * d.wiggleDistanceLength))) * d.wiggleDistanceWidth));
        else if (num8 === 0) num8 = M01;
        let maxDistance = d.maxDistance;
        if (d.centerX !== 0 || d.centerY !== 0) {
          const dx = f(num - d.centerX), dy = f(num2 - d.centerY);
          num7 = legacy ? f(Math.sqrt(f(f(dx * dx) + f(dy * dy)))) : lengthF(dx, dy);
        }
        if (!(num7 > num8) || (!(maxDistance >= radius) && !(legacy ? num7 <= maxDistance : num7 < maxDistance))) continue;
        if (checkAngles) {
          num8 = d.minSector; maxDistance = d.maxSector;
          if (num8 !== 0 || maxDistance !== 1) {
            let num9 = num4;
            if (d.wiggleSectorWidth > 0) num9 = f(num9 + f(f(Math.sin(f(magnitude / d.wiggleSectorLength))) * d.wiggleSectorWidth));
            if (num9 < 0) num9 = f(num9 + 1);
            if (num9 >= 1) num9 = f(num9 - 1);
            let inside;
            if (!(num8 > maxDistance)) { if (!(num9 >= num8)) continue; inside = num9 < maxDistance; }
            else inside = num9 >= num8 ? true : num9 < maxDistance;
            if (!inside) continue;
          }
        }
        const seed = d.seed !== null ? f(d.seed) : offsetOf(d.biomeSeed);
        if (!(d.amount < 1)) return d;
        const p = unityPerlin(f(f(seed + f(num5 / d.stretch)) * F001), f(f(seed + f(num6 / d.stretch)) * F001));
        if (legacy ? !(p < f(1 - d.amount)) : !(p <= f(1 - d.amount))) return d;
      }
      return null;
    }
    const altAt = (wx, wy, base, altitude) => (altitude !== undefined ? f(altitude) : f(f((base === undefined ? bh(wx, wy) : base) * 200) - W.waterLevel));

    /** WorldGenerator.GetBiome under EWD (Get, or GetLegacy with "Legacy generation"): a Heightmap.Biome bit. base / altitude: as scan's, when known. */
    function get(wx, wy, base, altitude) {
      wx = f(wx); wy = f(wy);
      const e = scan(wx, wy, altAt(wx, wy, base, altitude), cfg.legacyGeneration);
      return e ? e.biome : BIT.Ocean;
    }

    /**
     * BiomeCalculator.GetBoiling: EWD's answer to IsAshlands (boiling > 0) and GetAshlandsOceanGradient (the value): the entry's boiling (1 for "true" and for a
     * lava biome with no "boiling", or the number given) x (distance from the entry's centre past its wiggled minimum distance) / 300; -1 where it has none.
     * Always the non-legacy entry.
     */
    function boiling(wx, wy, base, altitude) {
      wx = f(wx); wy = f(wy);
      const e = scan(wx, wy, altAt(wx, wy, base, altitude), false);
      return boilOf(e, wx, wy);
    }
    function boilOf(e, wx, wy) {
      if (!e || !(e.boiling > 0)) return -1;
      const worldAngle = f(Math.atan2(wx, wy));
      const num3 = lengthF(f(f(wx * W.stretch) - e.centerX), f(f(wy * W.stretch) - e.centerY));
      let num4 = e.minDistance;
      if (num4 > 0 && e.wiggleDistanceWidth > 0) num4 = f(num4 + f(f(Math.sin(f(worldAngle * e.wiggleDistanceLength))) * e.wiggleDistanceWidth));
      else if (num4 === 0) num4 = M01;
      return f(f(e.boiling * f(num3 - num4)) / 300);
    }

    /** Both at once (one base height): { bit, boil }. */
    function sample(wx, wy) {
      wx = f(wx); wy = f(wy);
      const alt = altAt(wx, wy);
      const e = scan(wx, wy, alt, false);
      const le = cfg.legacyGeneration ? scan(wx, wy, alt, true) : e;
      return { bit: le ? le.biome : BIT.Ocean, boil: boilOf(e, wx, wy) };
    }
    return { get, boiling, sample, entries, all, checkAngles, reg, world: W, config: cfg, warnings };
  }

  /** BiomeHeight.ApplyHeight: EWD's per-biome altitude rules on an altitude (metres above the sea). */
  function applyHeight(alt, d) {
    if (!d) return alt;
    let h = f(alt * d.altitudeMultiplier);
    h = f(h + d.altitudeDelta);
    if (h < 0) h = f(h * d.waterDepthMultiplier);
    if (h > d.maximumAltitude) h = f(d.maximumAltitude + d.excessSign * Math.pow(h - d.maximumAltitude, d.excessFactor));
    if (h < d.minimumAltitude) h = f(d.minimumAltitude - d.excessSign * Math.pow(d.minimumAltitude - h, d.excessFactor));
    return h;
  }

  // =====================================================================================================================================
  // 4. biomemap.png colours and biomemap_names.json (contract 0.11.2 format 3)
  // =====================================================================================================================================

  /**
   * Colours the Studio writes for EWD biomes: unique, never near black (all channels < 8 = "no opinion"), never within 20 RGB units of the nine base legend
   * colours or the 32 alt-biome colours (the game reads those with a 20-unit tolerance), and at least 3 units from each other. A biome keeps the colour it
   * had (`keep`: lower name -> [r, g, b], e.g. from the project or from biomemap_names.json) while that stays valid; else EWD's own map colour when it is
   * free; else a colour generated from its name. reserved: [[r, g, b]] (base + alt colours). Returns Map(lower name -> [r, g, b]).
   */
  /** Colours of well-known EWD biomes, so the same biome has the same legend colour in every world (a hint: used only when free). Same values as EwdBiomeLegend.KnownColours in the game. */
  const KNOWN_COLOURS = { wastes: [217, 153, 64] };

  function assignColours(custom, reserved, keep) {
    const taken = [];
    const free = (c) => {
      if (c.some(v => !(v >= 0 && v <= 255))) return false;
      if (c[0] < 8 && c[1] < 8 && c[2] < 8) return false;
      for (const r of reserved) { const dr = r[0] - c[0], dg = r[1] - c[1], db = r[2] - c[2]; if (dr * dr + dg * dg + db * db <= 400) return false; }
      for (const t of taken) { const dr = t[0] - c[0], dg = t[1] - c[1], db = t[2] - c[2]; if (dr * dr + dg * dg + db * db < 9) return false; }
      return true;
    };
    const out = new Map();
    const pending = [];
    custom.forEach(b => {
      const low = String(b.name).toLowerCase();
      const k = keep && keep[low];
      if (Array.isArray(k) && k.length === 3 && free(k.map(v => v | 0))) { const c = k.map(v => v | 0); out.set(low, c); taken.push(c); }
      else pending.push(b);
    });
    pending.forEach(b => {
      const low = String(b.name).toLowerCase();
      let c = null;
      if (KNOWN_COLOURS[low] && free(KNOWN_COLOURS[low])) c = KNOWN_COLOURS[low].slice();
      if (!c && b.mapColor) { const m = [b.mapColor.r, b.mapColor.g, b.mapColor.b].map(v => Math.round(Math.max(0, Math.min(1, v)) * 255)); if (free(m)) c = m; }
      for (let i = 0; !c && i < 4096; i++) {
        let h = (stableHash(low + ':' + i) >>> 0);
        const hue = (h % 360) / 360, sat = 0.55 + ((h >>> 9) % 40) / 100, val = 0.55 + ((h >>> 17) % 40) / 100;
        const k6 = Math.floor(hue * 6), fr = hue * 6 - k6, p = val * (1 - sat), q = val * (1 - fr * sat), t = val * (1 - (1 - fr) * sat);
        const rgb = [[val, t, p], [q, val, p], [p, val, t], [p, q, val], [t, p, val], [val, p, q]][k6 % 6].map(v => Math.round(v * 255));
        if (free(rgb)) c = rgb;
      }
      if (!c) c = [9 + taken.length, 9, 9];
      out.set(low, c); taken.push(c);
    });
    return out;
  }

  /** biomemap_names.json: { version: 1, biomes: [{ rgb, name }] } for the EWD biomes a map uses (names exactly as in the yaml's "biome"). */
  function legendJson(used) {
    return { version: 1, biomes: used.map(u => ({ rgb: [u.rgb[0] | 0, u.rgb[1] | 0, u.rgb[2] | 0], name: String(u.name) })) };
  }

  /** biomemap_names.json read back: Map("r,g,b" -> name). Invalid entries are skipped (and named in errors). */
  function parseLegend(obj) {
    const map = new Map(), errors = [];
    const list = obj && Array.isArray(obj.biomes) ? obj.biomes : [];
    if (!obj || typeof obj !== 'object' || obj.version !== 1) errors.push('biomemap_names.json: expected { "version": 1, "biomes": [...] }');
    list.forEach((e, i) => {
      const rgb = e && Array.isArray(e.rgb) && e.rgb.length === 3 && e.rgb.every(v => Number.isInteger(v) && v >= 0 && v <= 255) ? e.rgb : null;
      if (!rgb || !e || typeof e.name !== 'string' || !e.name.trim()) { errors.push('biomemap_names.json entry ' + (i + 1) + ' is not { "rgb": [r, g, b], "name": "..." }'); return; }
      map.set(rgb.join(','), e.name);
    });
    return { map, errors };
  }

  return {
    // Unity / Valheim
    unityPerlin, stableHash, UnityRandom, worldSeed, worldOffsets, vanillaBaseHeight, vanillaBiome,
    // files
    BIT, STUDIO_ID, BIOME_FIELDS, WORLD_FIELDS, parseYamlList, fileKind, orderFiles, parseEwdCfg, loadFiles, defaultWorld, registry, toColor,
    // placement and heights
    calculator, applyHeight,
    // legend
    assignColours, legendJson, parseLegend, KNOWN_COLOURS,
    hasYaml: () => !!jsyaml
  };
});
