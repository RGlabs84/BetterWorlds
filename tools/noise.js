/*
 * BetterWorlds Studio: Better Continents 10's noise stack (0.11.2, CONTRACT-BC format 9, agent N).
 * Derived from Better Continents 10 (LGPL-2.1): Noise.cs (NoiseStackSettings, WarpedNoise, NoiseLayer, NoiseStack), BlendOperations.cs, and
 * BetterContinents.WorldGeneratorPatch.cs (GetBaseHeightV3, the seeding). The game's port is modules/BetterWorlds.Lands/Core/Noise/ (C#, BC10's own
 * FastNoiseLite 1.0.1); this one runs on lib/FastNoiseLite.js (the official JavaScript port, fastnoise-lite 1.1.1, MIT).
 *
 * What it gives (window.BetterWorldsNoise, or module.exports in node):
 *   - the file: FIELDS / ENUMS (BC10's names, the editor's ranges), clean() (a stack as the game reads it: the same defaults, notes and caps as
 *     BcNoiseStackSettings.TryParse), parse(text), toJson(stack) (every field in BC10's order, floats as their shortest float32 text);
 *   - the maths: build(stack, seed, size) -> { apply(x, y, in), layers }, BC10's seeding (layer i: seed x 31 x (i + 3); mask x 107; warps + 127),
 *     the range check over the map square, the default warp of a layer without one, the filters, the blend modes, the masks; worldSeed(name)
 *     (Valheim's string.GetStableHashCode); seaUnits / baseV3 (GetBaseHeightV3: the stack over ApplyHeightmap, - 0.15 + the sea, the drop-off,
 *     the centre clamp);
 *   - the preview's grid (cached(runtime, G)): each layer's noise and mask on a G x G grid, laid over the value under them per sample.
 * Precision: the game computes in float32; FastNoiseLite's JavaScript port computes in doubles, so a value here differs from the game's in the last
 * float bits (the stack's own steps are rounded to float32 with Math.fround, as C# rounds them). The ports' 2D algorithms are the same (checked line
 * by line against FastNoiseLite 1.0.1: OpenSimplex2, OpenSimplex2S, Cellular, Perlin, ValueCubic, Value, the fractals and the three warps); they
 * part only where C#'s FastFloor / FastRound and Math.floor / Math.round differ, at exact negative integers and halves.
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory(require('./lib/FastNoiseLite.js'));
  else root.BetterWorldsNoise = factory(root.FastNoiseLite || null);
})(typeof self !== 'undefined' ? self : this, function (FNLib) {
  'use strict';

  const f = Math.fround;
  const FILE = 'noisestack.json';
  const FORMAT_VERSION = 1;
  const MAX_LAYERS = 32;
  const MAX_OCTAVES = 16;

  // BC10's enums, in their order (a file may give a name or its number)
  const ENUMS = {
    NoiseType: ['OpenSimplex2', 'OpenSimplex2S', 'Cellular', 'Perlin', 'ValueCubic', 'Value'],
    FractalType: ['None', 'FBm', 'Ridged', 'PingPong', 'DomainWarpProgressive', 'DomainWarpIndependent'],
    CellularDistanceFunction: ['Euclidean', 'EuclideanSq', 'Manhattan', 'Hybrid'],
    CellularReturnType: ['CellValue', 'Distance', 'Distance2', 'Distance2Add', 'Distance2Sub', 'Distance2Mul', 'Distance2Div'],
    DomainWarpType: ['OpenSimplex2', 'OpenSimplex2Reduced', 'BasicGrid'],
    BlendMode: ['Normal', 'Darken', 'Multiply', 'ColorBurn', 'LinearBurn', 'Lighten', 'Screen', 'ColorDodge', 'LinearDodge', 'Overlay', 'HardLight',
      'SoftLight', 'VividLight', 'LinearLight', 'PinLight', 'HardMix', 'Difference', 'Exclusion', 'Subtract', 'Divide']
  };
  // the fractal choices BC10's editor offers a noise and a warp (NoiseSettings.NonFractalTypes / WarpFractalTypes)
  const NOISE_FRACTALS = ['None', 'FBm', 'Ridged', 'PingPong'];
  const WARP_FRACTALS = ['None', 'DomainWarpIndependent', 'DomainWarpProgressive'];

  /**
   * NoiseStackSettings.NoiseSettings, in BC10's Serialize order. kind: i (int), f (float), b (bool), e (enum). min / max / step: BC10's editor
   * (DebugUtils.cs AddNoiseCommands); `when`: the fields that mean something only in some set-ups (the editor hides the rest).
   */
  const FIELDS = [
    { name: 'Version', kind: 'i', hidden: true },
    { name: 'NoiseType', kind: 'e', label: 'Noise type', group: 'basic', help: 'FastNoiseLite\'s algorithm (a warp uses Domain warp type instead).' },
    { name: 'Frequency', kind: 'f', min: 0, max: 0.1, step: 0.00001, label: 'Frequency', group: 'basic', help: 'Features per metre: 0.0005 = one about every 2 km (divided by the world\'s GlobalScale).' },
    { name: 'Aspect', kind: 'f', min: 0, max: 10, step: 0.01, label: 'Aspect', group: 'basic', help: 'Scales the y (north) direction against x: above 1 stretches features east-west.' },
    { name: 'FractalType', kind: 'e', label: 'Fractal', group: 'fractal', help: 'How octaves add up (a warp: Independent or Progressive warps, or a single one).' },
    { name: 'FractalOctaves', kind: 'i', min: 1, max: 10, step: 1, label: 'Octaves', group: 'fractal', when: 'fractal' },
    { name: 'FractalLacunarity', kind: 'f', min: 0, max: 10, step: 0.01, label: 'Lacunarity', group: 'fractal', when: 'fractal' },
    { name: 'FractalGain', kind: 'f', min: 0, max: 2, step: 0.01, label: 'Gain', group: 'fractal', when: 'fractal' },
    { name: 'FractalWeightedStrength', kind: 'f', min: -2, max: 2, step: 0.01, label: 'Weighted strength', group: 'fractal', when: 'fractal' },
    { name: 'FractalPingPongStrength', kind: 'f', min: 0, max: 10, step: 0.01, label: 'Ping-pong strength', group: 'fractal', when: 'pingpong' },
    { name: 'CellularDistanceFunction', kind: 'e', label: 'Cellular distance', group: 'cellular', when: 'cellular' },
    { name: 'CellularReturnType', kind: 'e', label: 'Cellular return', group: 'cellular', when: 'cellular' },
    { name: 'CellularJitter', kind: 'f', min: 0, max: 2, step: 0.01, label: 'Cellular jitter', group: 'cellular', when: 'cellular' },
    { name: 'DomainWarpType', kind: 'e', label: 'Domain warp type', group: 'warp', when: 'warp' },
    { name: 'DomainWarpAmp', kind: 'f', min: 0, max: 20000, step: 10, label: 'Warp amplitude (m)', group: 'warp', when: 'warp' },
    { name: 'Invert', kind: 'b', label: 'Invert', group: 'filter', when: 'value' },
    { name: 'UseSmoothThreshold', kind: 'b', label: 'Smooth threshold', group: 'filter', when: 'value' },
    { name: 'SmoothThresholdStart', kind: 'f', min: -1, max: 1, step: 0.01, label: 'from', group: 'filter', when: 'smooth' },
    { name: 'SmoothThresholdEnd', kind: 'f', min: -1, max: 1, step: 0.01, label: 'to', group: 'filter', when: 'smooth' },
    { name: 'UseThreshold', kind: 'b', label: 'Threshold', group: 'filter', when: 'value' },
    { name: 'Threshold', kind: 'f', min: 0, max: 1, step: 0.01, label: 'at', group: 'filter', when: 'threshold' },
    { name: 'UseRange', kind: 'b', label: 'Range', group: 'filter', when: 'value' },
    { name: 'RangeStart', kind: 'f', min: -1, max: 1, step: 0.01, label: 'from', group: 'filter', when: 'range' },
    { name: 'RangeEnd', kind: 'f', min: -1, max: 1, step: 0.01, label: 'to', group: 'filter', when: 'range' },
    { name: 'UseOpacity', kind: 'b', label: 'Opacity', group: 'filter', when: 'value' },
    { name: 'Opacity', kind: 'f', min: 0, max: 1, step: 0.01, label: 'of', group: 'filter', when: 'opacity' },
    { name: 'BlendMode', kind: 'e', label: 'Blend', group: 'blend', when: 'blend', help: 'How the layer is laid over the value under it (only the layer\'s own noise has one).' }
  ];
  FIELDS.forEach(d => { if (d.kind === 'e' && !d.values) d.values = ENUMS[d.name === 'BlendMode' ? 'BlendMode' : d.name]; });
  const FIELD_BY_LOWER = new Map(FIELDS.map(d => [d.name.toLowerCase(), d]));
  const LAYER_PARTS = ['noiseSettings', 'noiseWarpSettings', 'maskSettings', 'maskWarpSettings'];

  // ---- BC10's settings presets (NoiseSettings.Default / Ridged / DefaultWarp; the mask presets of `bc hl`) ----------------------------------------

  /** NoiseSettings.Default(): what a field a file leaves out takes (the class's own initialisers for the rest). */
  function defaultSettings() {
    return {
      Version: 1, NoiseType: 'OpenSimplex2', Frequency: f(0.0005), Aspect: 1, FractalType: 'FBm', FractalOctaves: 7, FractalLacunarity: 2, FractalGain: 0.5,
      FractalWeightedStrength: 0, FractalPingPongStrength: 0, CellularDistanceFunction: 'Euclidean', CellularReturnType: 'CellValue', CellularJitter: 0,
      DomainWarpType: 'OpenSimplex2', DomainWarpAmp: 0, Invert: false, UseSmoothThreshold: false, SmoothThresholdStart: 0, SmoothThresholdEnd: 1,
      UseThreshold: false, Threshold: 0, UseRange: false, RangeStart: 0, RangeEnd: 1, UseOpacity: false, Opacity: 1, BlendMode: 'Normal'
    };
  }
  /** NoiseSettings.Ridged(). */
  function ridgedSettings() { return Object.assign(defaultSettings(), { FractalType: 'Ridged' }); }
  /** NoiseSettings.DefaultWarp(): a single independent warp of 4 km. */
  function defaultWarp() { return Object.assign(defaultSettings(), { FractalType: 'DomainWarpIndependent', FractalOctaves: 1, DomainWarpAmp: 4000, DomainWarpType: 'OpenSimplex2' }); }
  /**
   * `bc hl <i> mpreset 25%`: a default noise with a smooth threshold from 0.6 to 0.75, about a quarter of the world. BC10's preset sets the two values
   * but leaves Use Smooth Threshold off (so it masks nothing until switched on); the Studio switches it on, as the preset's name says.
   */
  function defaultMask() { return Object.assign(defaultSettings(), { UseSmoothThreshold: true, SmoothThresholdStart: f(0.6), SmoothThresholdEnd: f(0.75) }); }
  /** A new layer (BC10's NoiseLayer(): Default() noise, nothing else). */
  function newLayer() { return { Version: 1, noiseSettings: defaultSettings(), noiseWarpSettings: null, maskSettings: null, maskWarpSettings: null }; }
  /** An empty stack (format 9). */
  function emptyStack() { return { version: FORMAT_VERSION, GlobalScale: 1, NoiseLayers: [] }; }

  // ---- reading a stack as the game reads it (BcNoiseStackSettings.TryParse) -------------------------------------------------------------------

  const isObj = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);
  function getCI(o, name) {
    const want = name.toLowerCase();
    for (const k of Object.keys(o)) if (k.toLowerCase() === want) return { has: true, value: o[k] };
    return { has: false, value: undefined };
  }
  function readFloat(v) {
    let n;
    if (typeof v === 'number') n = v;
    else if (typeof v === 'string' && /^\s*[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?\s*$/.test(v)) n = parseFloat(v);
    else return null;
    const x = f(n);
    return Number.isFinite(x) ? x : null;
  }
  function readInt(v) {
    if (typeof v === 'number') return Number.isInteger(v) && v >= -2147483648 && v <= 2147483647 ? v : null;
    if (typeof v === 'string' && /^\s*[+-]?\d+\s*$/.test(v)) { const n = parseInt(v, 10); return n >= -2147483648 && n <= 2147483647 ? n : null; }
    return null;
  }
  function readBool(v) {
    if (typeof v === 'boolean') return v;
    if (typeof v === 'string') { const s = v.trim().toLowerCase(); if (s === 'true') return true; if (s === 'false') return false; }
    return null;
  }
  function readEnum(v, values) {
    if (typeof v === 'string') { const s = v.trim().toLowerCase(); const hit = values.find(x => x.toLowerCase() === s); return hit || null; }
    const n = readInt(v);
    return n !== null && n >= 0 && n < values.length ? values[n] : null;
  }
  const shortJson = (v) => { const s = JSON.stringify(v); return s && s.length > 40 ? s.slice(0, 40) + '...' : String(s); };

  function cleanSettings(o, where, notes) {
    const s = defaultSettings();
    for (const key of Object.keys(o)) {
      const d = FIELD_BY_LOWER.get(key.toLowerCase());
      if (!d) { notes.push(`${where}: unknown field '${key}' ignored`); continue; }
      const v = o[key];
      let r = null;
      if (d.kind === 'f') r = readFloat(v);
      else if (d.kind === 'i') r = readInt(v);
      else if (d.kind === 'b') r = readBool(v);
      else r = readEnum(v, d.values);
      if (r === null) { notes.push(`${where}: ${d.name} = ${shortJson(v)} does not read; BC10's default is used`); continue; }
      if (d.name === 'FractalOctaves') {
        const c = Math.min(MAX_OCTAVES, Math.max(1, r));
        if (c !== r) notes.push(`${where}: FractalOctaves ${r} is outside 1 to ${MAX_OCTAVES}; ${c} is used`);
        r = c;
      }
      s[d.name] = r;
    }
    return s;
  }

  /**
   * A complete stack from any object, read as the game reads noisestack.json: { stack, error, notes }. error (null when usable): not an object, no
   * NoiseLayers list, a newer format. Everything else is read with a note, as BcNoiseStackSettings.TryParse does (the same words).
   */
  function clean(src) {
    const notes = [];
    const stack = emptyStack();
    if (!isObj(src)) return { stack, error: `${FILE} is not a JSON object`, notes };
    for (const k of Object.keys(src)) if (!['version', 'globalscale', 'noiselayers'].includes(k.toLowerCase())) notes.push(`unknown field '${k}' ignored`);
    const v = getCI(src, 'version');
    if (v.has) {
      const n = readInt(v.value);
      if (n === null) notes.push('\'version\' is not a number; read as 1');
      else if (n > FORMAT_VERSION) return { stack, error: `${FILE} has format version ${n}: this BetterWorlds reads ${FORMAT_VERSION} (a newer BetterWorlds wrote it)`, notes };
      else stack.version = n;
    }
    const gs = getCI(src, 'GlobalScale');
    if (gs.has) {
      const g = readFloat(gs.value);
      if (g !== null && g > 0) stack.GlobalScale = g;
      else notes.push('\'GlobalScale\' must be a number above 0; 1 is used');
    }
    const layers = getCI(src, 'NoiseLayers');
    if (!Array.isArray(layers.value)) return { stack, error: `${FILE} has no 'NoiseLayers' list`, notes };
    for (let i = 0; i < layers.value.length; i++) {
      if (stack.NoiseLayers.length === MAX_LAYERS) { notes.push(`only the first ${MAX_LAYERS} layers are used (${layers.value.length} in the file)`); break; }
      const lo = layers.value[i], where = `layer ${i + 1}`;
      if (!isObj(lo)) { notes.push(`${where} is not an object; left out`); continue; }
      const layer = newLayer();
      for (const k of Object.keys(lo)) if (!['version'].concat(LAYER_PARTS.map(p => p.toLowerCase())).includes(k.toLowerCase())) notes.push(`${where}: unknown field '${k}' ignored`);
      const lv = getCI(lo, 'Version');
      if (lv.has && readInt(lv.value) !== null) layer.Version = readInt(lv.value);
      const ns = getCI(lo, 'noiseSettings');
      if (isObj(ns.value)) layer.noiseSettings = cleanSettings(ns.value, where + ' noise', notes);
      else notes.push(`${where}: no noiseSettings; BC10's default noise is used`);
      [['noiseWarpSettings', ' noise warp'], ['maskSettings', ' mask'], ['maskWarpSettings', ' mask warp']].forEach(([part, label]) => {
        const p = getCI(lo, part);
        if (!p.has || p.value === null) return;
        if (isObj(p.value)) layer[part] = cleanSettings(p.value, where + label, notes);
        else notes.push(`${where}${label}: '${part}' is neither an object nor null; left out`);
      });
      if (!layer.maskSettings && layer.maskWarpSettings) notes.push(`${where}: maskWarpSettings without maskSettings is not used (as in Better Continents)`);
      stack.NoiseLayers.push(layer);
    }
    return { stack, error: null, notes };
  }

  /** noisestack.json's text read as the game reads it: { stack, error, notes }. */
  function parse(text) {
    let o;
    try { o = JSON.parse(String(text)); } catch (e) { return { stack: emptyStack(), error: `${FILE} is not valid JSON (${e && e.message ? e.message : e})`, notes: [] }; }
    return clean(o);
  }

  // ---- writing it (the converter's layout: every field in BC10's order, floats as their shortest float32 text) ---------------------------------

  /** The shortest decimal text that reads back (through a double) as the float32 of v; '-0' keeps a negative zero. */
  function floatText(v) {
    const x = f(v);
    if (x === 0) return Object.is(x, -0) ? '-0' : '0';
    for (let p = 1; p <= 9; p++) {
      const s = x.toPrecision(p);
      if (f(parseFloat(s)) === x) return String(parseFloat(s));
    }
    return String(x);
  }
  function settingsJson(s, pad) {
    const c = s;
    return '{\n' + FIELDS.map(d => {
      const v = c[d.name];
      const t = d.kind === 'f' ? floatText(v) : d.kind === 'b' ? (v ? 'true' : 'false') : d.kind === 'e' ? JSON.stringify(v) : String(v | 0);
      return `${pad}  "${d.name}": ${t}`;
    }).join(',\n') + '\n' + pad + '}';
  }
  /** noisestack.json's text for a stack (cleaned first, so the file always reads back as this stack). */
  function toJson(stack) {
    const st = clean(stack).stack;
    const blocks = st.NoiseLayers.map(l => ['    {', `      "Version": ${l.Version | 0},`].concat(LAYER_PARTS.map((p, i) =>
      `      "${p}": ` + (l[p] ? settingsJson(l[p], '      ') : 'null') + (i < LAYER_PARTS.length - 1 ? ',' : ''))).concat(['    }']).join('\n'));
    return ['{', `  "version": ${FORMAT_VERSION},`, `  "GlobalScale": ${floatText(st.GlobalScale)},`, '  "NoiseLayers": [', blocks.join(',\n'), '  ]', '}'].join('\n') + '\n';
  }

  /** One line about a stack ("3 layers: OpenSimplex2 FBm x7 f0.0004; ..."), as the game's log says it. */
  function describe(stack) {
    const st = clean(stack).stack, L = st.NoiseLayers;
    let s = L.length + (L.length === 1 ? ' layer' : ' layers');
    if (st.GlobalScale !== 1) s += ` (GlobalScale ${floatText(st.GlobalScale)})`;
    L.forEach((l, i) => {
      const n = l.noiseSettings;
      s += (i === 0 ? ': ' : '; ') + `${n.NoiseType} ${n.FractalType === 'None' ? '' : n.FractalType + ' x' + n.FractalOctaves + ' '}f${floatText(n.Frequency)}`;
      if (l.noiseWarpSettings) s += ', warp ' + (l.noiseWarpSettings.FractalType === 'None' ? '' : l.noiseWarpSettings.FractalType + ' ') + floatText(l.noiseWarpSettings.DomainWarpAmp) + ' m';
      if (l.maskSettings) s += ', mask' + (l.maskWarpSettings ? ' (warped)' : '');
      if (n.BlendMode !== 'Normal') s += ', ' + n.BlendMode;
    });
    return s;
  }

  // ---- the maths ---------------------------------------------------------------------------------------------------------------------------------

  /** Valheim's string.GetStableHashCode (World.m_seed = seedName.GetStableHashCode(); "" is 0; a number is the seed itself), as ewd.js. */
  function worldSeed(seed) {
    if (typeof seed === 'number' && Number.isFinite(seed)) return seed | 0;
    const str = String(seed == null ? '' : seed);
    if (str === '') return 0;
    let a = 5381, b = 5381;
    for (let i = 0; i < str.length && str.charCodeAt(i) !== 0; i += 2) {
      a = (Math.imul(a, 33) ^ str.charCodeAt(i)) | 0;
      if (i === str.length - 1 || str.charCodeAt(i + 1) === 0) break;
      b = (Math.imul(b, 33) ^ str.charCodeAt(i + 1)) | 0;
    }
    return (a + Math.imul(b, 1566083941)) | 0;
  }

  // Unity's Mathf (managed: the same arithmetic), in float32
  const clamp01 = (v) => (v < 0 ? 0 : (v > 1 ? 1 : v));
  const lerp = (a, b, t) => f(a + f(f(b - a) * clamp01(t)));
  const inverseLerp = (a, b, v) => (a !== b ? clamp01(f(f(v - a) / f(b - a))) : 0);

  /** BlendOperations.Blend (a = the value under the layer, b = the layer's), float32. An unknown mode gives b (the game's choice too). */
  function blend(a, b, mode) {
    switch (mode) {
      case 'Normal': return b;
      case 'Darken': return a < b ? a : b;
      case 'Multiply': return f(a * b);
      case 'ColorBurn': return f(1 - f(f(1 - a) / b));
      case 'LinearBurn': return f(f(a + b) - 1);
      case 'Lighten': return a > b ? a : b;
      case 'Screen': return f(1 - f(f(1 - a) * f(1 - b)));
      case 'ColorDodge': return f(a / f(1 - b));
      case 'LinearDodge': return f(a + b);
      case 'Overlay': return a > 0.5 ? f(1 - f(f(2 * f(1 - a)) * f(1 - b))) : f(f(2 * a) * b);
      case 'HardLight': return b > 0.5 ? f(1 - f(f(2 * f(1 - a)) * f(1 - b))) : f(f(2 * a) * b);
      case 'SoftLight': return f(f(f(f(1 - f(2 * b)) * a) * a) + f(f(2 * b) * a));
      case 'VividLight': return b > 0.5 ? f(a / f(2 * f(1 - b))) : f(1 - f(f(1 - a) / f(2 * b)));
      case 'LinearLight': return f(f(a + f(2 * b)) - 1);
      case 'PinLight': { const t = f(f(2 * b) - 1), u = f(2 * b); return a < t ? t : (a > u ? u : a); }
      case 'HardMix': return b < f(1 - a) ? 0 : 1;
      case 'Difference': return Math.abs(f(a - b));
      case 'Exclusion': return f(f(a + b) - f(f(2 * a) * b));
      case 'Subtract': return f(a - b);
      case 'Divide': return f(a / b);
      default: return b;
    }
  }

  function fnlClass(lib) {
    const C = lib || FNLib || (typeof FastNoiseLite !== 'undefined' ? FastNoiseLite : null);     // eslint-disable-line no-undef
    if (!C || !C.Vector2) throw new Error('lib/FastNoiseLite.js (fastnoise-lite 1.1.1, as BetterWorlds vendors it) is not loaded');
    return C;
  }

  /** NoiseSettings.CreateNoise: a FastNoiseLite from the settings, its frequency Frequency / GlobalScale (float32, as C#). */
  function createNoise(C, s, seed, globalScale) {
    const n = new C(seed | 0);
    n.SetNoiseType(s.NoiseType);
    n.SetFrequency(f(s.Frequency / globalScale));
    n.SetFractalType(s.FractalType);
    n.SetFractalOctaves(s.FractalOctaves | 0);
    n.SetFractalLacunarity(f(s.FractalLacunarity));
    n.SetFractalGain(f(s.FractalGain));
    n.SetFractalWeightedStrength(f(s.FractalWeightedStrength));
    n.SetFractalPingPongStrength(f(s.FractalPingPongStrength));
    n.SetCellularDistanceFunction(s.CellularDistanceFunction);
    n.SetCellularReturnType(s.CellularReturnType);
    n.SetCellularJitter(f(s.CellularJitter));
    n.SetDomainWarpType(s.DomainWarpType);
    n.SetDomainWarpAmp(f(s.DomainWarpAmp));
    return n;
  }

  /** BC10's WarpedNoise: { get(x, y), min, max, blendMode }. */
  function warpedNoise(C, size, seed, s, warpSettings, globalScale) {
    const noise = createNoise(C, s, seed, globalScale);
    // a layer without warp settings is warped by a default FastNoiseLite (seed 1337, frequency 0.01, amplitude 1), as in BC10
    const warp = warpSettings ? createNoise(C, warpSettings, (seed + 127) | 0, globalScale) : new C();
    const V2 = C.Vector2;
    const RC = 100;
    let min = 3.4028234663852886e38, max = -3.4028234663852886e38;
    for (let y = 0; y < RC; ++y) {
      const yp = f(f(f(y / RC) - 0.5) * size);
      for (let x = 0; x < RC; ++x) {
        const xp = f(f(f(x / RC) - 0.5) * size);
        const h = f(noise.GetNoise(xp, yp));
        min = min < h ? min : h;
        max = max > h ? max : h;
      }
    }
    const add = f(-min), mul = max !== min ? f(1 / f(max - min)) : 0;
    const aspect = f(s.Aspect), inv = !!s.Invert, smooth = !!s.UseSmoothThreshold, s0 = f(s.SmoothThresholdStart), s1 = f(s.SmoothThresholdEnd);
    const useRange = !!s.UseRange, r0 = f(s.RangeStart), r1 = f(s.RangeEnd), useTh = !!s.UseThreshold, th = f(s.Threshold);
    const opacity = s.UseOpacity ? f(s.Opacity) : 1;
    const coord = new V2(0, 0);
    return {
      min, max, blendMode: s.BlendMode,
      get(x, y) {
        y = f(y * aspect);
        coord.x = f(x); coord.y = y;
        warp.DomainWrap(coord);
        x = f(coord.x); y = f(coord.y);
        let n = f(f(f(noise.GetNoise(x, y)) + add) * mul);
        if (inv) n = f(1 - n);
        if (smooth) n = inverseLerp(s0, s1, n);
        if (useRange) n = lerp(r0, r1, n);
        if (useTh) n = n < th ? 0 : 1;
        return f(n * opacity);
      }
    };
  }

  /**
   * BC10's NoiseStack for a stack, a world seed (an int: worldSeed(name)) and the map square's side (2 x (World Size + Edge Size)):
   * { seed, size, layers: [{ seed, noise, mask }], apply(x, y, in = 0) }. lib: FastNoiseLite (default: lib/FastNoiseLite.js).
   */
  function build(stack, seed, size, lib) {
    const C = fnlClass(lib);
    const st = clean(stack).stack;
    seed |= 0;
    size = f(size);
    const layers = st.NoiseLayers.map((l, i) => {
      const ls = Math.imul(Math.imul(seed, 31), i + 3);
      return {
        seed: ls,
        noise: warpedNoise(C, size, ls, l.noiseSettings, l.noiseWarpSettings, st.GlobalScale),
        mask: l.maskSettings ? warpedNoise(C, size, Math.imul(ls, 107), l.maskSettings, l.maskWarpSettings, st.GlobalScale) : null
      };
    });
    return {
      seed, size, layers, stack: st,
      apply(x, y, inValue) {
        let v = f(inValue || 0);
        for (let i = 0; i < layers.length; i++) {
          const L = layers[i];
          const layerValue = blend(v, L.noise.get(x, y), L.noise.blendMode);
          v = L.mask ? lerp(v, layerValue, L.mask.get(x, y)) : layerValue;
        }
        return v;
      }
    };
  }

  /** BC10's SeaLevelAdjustment field from heightmap.cfg's Sea Level Adjustment (0.5 = none): Lerp(1, -1, s), float32. */
  const seaUnits = (sla) => f(1 + f(-2 * clamp01(f(sla))));

  /** WorldGeometry.DropOff (BC10): past R down towards -0.2 at T, and to -2 over the last 10 m. */
  function dropOff(b, dist, R, T) {
    if (!(dist > R)) return b;
    b = lerp(b, -0.2, clamp01(f(f(dist - R) / f(T - R))));
    const edge = f(T - 10);
    if (dist > edge) b = lerp(b, -2, clamp01(f(f(dist - edge) / f(T - edge))));
    return b;
  }
  /** GetBaseHeightV3's "avoid mountains in the center" (Mountains Allowed At Center = false). */
  function centreClamp(b, dist, md) {
    if (!(dist < md && b > f(0.28))) return b;
    const t3 = clamp01(f(f(b - f(0.28)) / f(0.099999994)));
    return lerp(lerp(f(0.28), f(0.38), t3), b, clamp01(f(f(dist - f(md - 400)) / f(md - f(md - 400)))));
  }

  /**
   * GetBaseHeightV3 with the noise stack (units of 200 m, the sea at 0.15): rt.apply over `applied` (ApplyHeightmap; 0 without a heightmap), - 0.15,
   * + seaUnits(sla); then opts.dropOff ({ R, T }: the world's radius and total radius) and the centre clamp unless opts.mountainsAllowedAtCenter.
   */
  function baseV3(rt, wx, wz, applied, opts) {
    const o = opts || {};
    let b = rt ? rt.apply(wx, wz, applied || 0) : f(applied || 0);
    b = f(b - f(0.15));
    b = f(b + seaUnits(o.sla === undefined ? 0.5 : o.sla));
    const dist = f(Math.sqrt(f(f(f(wx) * f(wx)) + f(f(wz) * f(wz)))));
    if (o.dropOff) b = dropOff(b, dist, f(o.dropOff.R), f(o.dropOff.T));
    if (o.mountainsAllowedAtCenter === false) b = centreClamp(b, dist, o.minMountainDistance === undefined ? 1000 : o.minMountainDistance);
    return b;
  }

  /**
   * The preview's grid: each layer's noise and mask sampled on a G x G grid over the runtime's square (on first use), read bilinearly and laid over
   * the value under them as the stack does. Approximate (between the grid's points); the exact values are rt.apply's.
   */
  function cached(rt, G) {
    G = Math.max(16, Math.min(2048, G | 0 || 512));
    const side = rt.size, L = rt.layers.length;
    const vals = rt.layers.map(l => ({ n: new Float32Array(G * G), m: l.mask ? new Float32Array(G * G) : null }));
    const done = new Uint8Array(G * G);
    const cell = (i, j) => {
      const k = j * G + i;
      if (!done[k]) {
        const x = (i / (G - 1) - 0.5) * side, z = (0.5 - j / (G - 1)) * side;
        for (let q = 0; q < L; q++) {
          vals[q].n[k] = rt.layers[q].noise.get(x, z);
          if (vals[q].m) vals[q].m[k] = rt.layers[q].mask.get(x, z);
        }
        done[k] = 1;
      }
      return k;
    };
    return {
      G, side,
      apply(x, z, inValue) {
        const u = clamp01(x / side + 0.5) * (G - 1), v = clamp01(0.5 - z / side) * (G - 1);
        const i0 = Math.min(G - 2, Math.floor(u)), j0 = Math.min(G - 2, Math.floor(v)), fx = u - i0, fz = v - j0;
        const k00 = cell(i0, j0), k10 = cell(i0 + 1, j0), k01 = cell(i0, j0 + 1), k11 = cell(i0 + 1, j0 + 1);
        const bil = (a) => { const t = a[k00] + (a[k10] - a[k00]) * fx, b = a[k01] + (a[k11] - a[k01]) * fx; return t + (b - t) * fz; };
        let val = inValue || 0;
        for (let q = 0; q < L; q++) {
          const lv = blend(val, bil(vals[q].n), rt.layers[q].noise.blendMode);
          val = vals[q].m ? lerp(val, lv, bil(vals[q].m)) : lv;
        }
        return val;
      }
    };
  }

  return {
    FILE, FORMAT_VERSION, MAX_LAYERS, MAX_OCTAVES, ENUMS, FIELDS, LAYER_PARTS, NOISE_FRACTALS, WARP_FRACTALS,
    defaultSettings, ridgedSettings, defaultWarp, defaultMask, newLayer, emptyStack,
    clean, parse, toJson, floatText, describe,
    worldSeed, blend, build, seaUnits, dropOff, centreClamp, baseV3, cached,
    available: () => { try { fnlClass(); return true; } catch (e) { return false; } }
  };
});
