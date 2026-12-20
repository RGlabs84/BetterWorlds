/**
 * BetterWorlds 0.11.2 — Better Continents 10's other maps in the Studio (contract 0.11.2-BC format 8, WP-9 part 2).
 *
 * The spawn map (spawnmap.png + .txt), the vegetation map (vegetationmap.png + .txt), the location exclusion mask (no_spawns_mask.png), the paint map
 * (paintmap.png + .txt), the moss map (mossmap.png), the terrain map (terrainmap.png + .txt) and the forest map (forestmap.png): a brush, a legend editor
 * in Better Continents' own format, the export (Export ALL, Send to Game, a download), Load from Game, the file import and an overlay. And the Studio's
 * side of a Better Continents project import: biomemap.txt (EWD names, custom colours), the cfg's alt-biome keys and the heightmap's tEXt record.
 *
 * world_backdrop.js loads this file next to itself (like ewd.js) and calls it from GameExport.hazardMaps (the files), the undo stack (bcmSet) and the
 * new-world reset. Sections 1 to 5 are pure (no engine, no DOM): the node tests in fix/verify/studio-w/ run them against the game's test vectors.
 *
 *  1. Legends, read exactly as the game reads them (modules/BetterWorlds.Director/Core/Maps/BcLegends.cs, agent M; vectors fix/verify/bc-legends/).
 *  2. Legends written by the Studio, and the checks the legend editor shows.
 *  3. biomemap.txt (Better Continents' biome legend) as the game's importer reads it (ProjectImporter.cs BcBiomeMapImport, agent I; vectors fix/i0112/).
 *  4. The cfg's alt-biome keys into altbiomes.json (ProjectImporter.BcAltBiomeJson).
 *  5. PNG: an 8-bit RGB(A) encoder, the text chunks, the heightmap record.
 *  6. The maps: kinds, the project's part (proj.bcMaps), the imported layers, the grids, the export and the imports.
 *  7. The page side: the overlay, the brush on a page's canvas, the card with the legend editor.
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.BetterWorldsBcMaps = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  // ---------------------------------------------------------------------------------------------------------------
  // 1. Legends (BcLegends.cs, frozen with Better Continents 0.9.4's reading)
  // ---------------------------------------------------------------------------------------------------------------
  /** R in the top byte, A in the bottom one (BcRgba.Packed), unsigned. */
  const pack = (r, g, b, a) => (((r & 255) << 24) | ((g & 255) << 16) | ((b & 255) << 8) | (a === undefined ? 255 : (a & 255))) >>> 0;
  const unpack = (p) => [p >>> 24, (p >>> 16) & 255, (p >>> 8) & 255, p & 255];
  const WHITE = pack(255, 255, 255, 255), OPAQUE_BLACK = pack(0, 0, 0, 255), TRANSPARENT_BLACK = 0;
  /** RRGGBB when opaque, else RRGGBBAA: a legend colour the game reads back to the same four bytes (never with '#', which starts a spawn-legend comment). */
  function hexOf(p) {
    const c = unpack(p >>> 0), h = (v) => v.toString(16).toUpperCase().padStart(2, '0');
    return h(c[0]) + h(c[1]) + h(c[2]) + (c[3] === 255 ? '' : h(c[3]));
  }
  /** '#RRGGBB' for a page (a colour input or a CSS colour). */
  const cssOf = (p) => '#' + hexOf((p | 255) >>> 0).slice(0, 6);

  // .NET's char.IsWhiteSpace (string.Trim): not U+200B, not U+FEFF
  const NET_WS = '\t\n\v\f\r \u0085                 　';
  const isNetWs = (ch) => NET_WS.indexOf(ch) >= 0;
  function netTrim(s) {
    s = String(s == null ? '' : s);
    let a = 0, b = s.length;
    while (a < b && isNetWs(s[a])) a++;
    while (b > a && isNetWs(s[b - 1])) b--;
    return s.slice(a, b);
  }
  // number parsing allows only U+0009..U+000D and the space around a number
  const NUM_WS = /^[\t\n\v\f\r ]*/, NUM_WS_END = /[\t\n\v\f\r ]*$/;
  const numTrim = (s) => String(s).replace(NUM_WS, '').replace(NUM_WS_END, '');

  /** File.ReadAllLines: split at \r\n, \n and \r, no extra empty line after a final break, a leading byte order mark dropped. null: no lines. */
  function lines(text) {
    const out = [];
    if (text === null || text === undefined || text === '') return out;
    let t = String(text);
    if (t[0] === '﻿') t = t.slice(1);
    let start = 0, i = 0;
    while (i < t.length) {
      const c = t[i];
      if (c === '\r' || c === '\n') {
        out.push(t.slice(start, i));
        if (c === '\r' && t[i + 1] === '\n') i++;
        i++;
        start = i;
      } else i++;
    }
    if (start < t.length) out.push(t.slice(start));
    return out;
  }

  /** ImageSharp 2.1's Color.TryParseHex: packed colour or null. */
  function tryParseHex(hex) {
    if (hex === null || hex === undefined || netTrim(hex) === '') return null;
    let h = String(hex);
    if (h[0] === '#') h = h.slice(1);
    let rgba;
    if (h.length === 8) rgba = h;
    else if (h.length === 6) rgba = h + 'FF';
    else if (h.length < 3 || h.length > 4) return null;
    else { const r = h[0], g = h[1], b = h[2], a = h.length === 3 ? 'F' : h[3]; rgba = r + r + g + g + b + b + a + a; }
    const s = numTrim(rgba);                                   // uint.TryParse(HexNumber): white space around, hex digits only
    if (!/^[0-9A-Fa-f]+$/.test(s)) return null;
    const v = parseInt(s, 16);
    if (!(v <= 0xFFFFFFFF)) return null;
    return v >>> 0;
  }

  /** byte.Parse(Integer, invariant): white space around, an optional sign ("-0" is 0, "-1" overflows). The byte or -1. */
  function parseByte(s) {
    const m = /^[\t\n\v\f\r ]*([+-]?)(\d+)[\t\n\v\f\r ]*$/.exec(String(s));
    if (!m) return -1;
    const v = parseInt(m[2], 10);
    if (m[1] === '-' && v !== 0) return -1;
    return v <= 255 ? v : -1;
  }

  /** Better Continents' lenient colour (Legends.ParseRGBA): { read: 'ok' | 'unreadable' | 'broken', colour (transparent black unless ok) }. */
  function parseLenient(text) {
    const color = netTrim(text);
    const split = color.split(',');
    if (split.length === 1) {
      const c = tryParseHex(color);
      return c === null ? { read: 'unreadable', colour: TRANSPARENT_BLACK } : { read: 'ok', colour: c };
    }
    if (split.length < 3) return { read: 'unreadable', colour: TRANSPARENT_BLACK };
    const a = split.length === 3 ? '255' : split[3];
    const r = parseByte(split[0]), g = parseByte(split[1]), b = parseByte(split[2]), aa = parseByte(a);
    if (r < 0 || g < 0 || b < 0 || aa < 0) return { read: 'broken', colour: TRANSPARENT_BLACK };
    return { read: 'ok', colour: pack(r, g, b, aa) };
  }
  const cannotParse = (t) => 'Cannot parse color ' + netTrim(t);

  /** One spawn or vegetation entry (BcSpawnEntry): its text, split into tokens; the names resolve with resolveEntry. */
  function spawnEntry(data) {
    data = data == null ? '' : String(data);
    const tokens = [];
    let reset = false;
    for (const raw of data.split(',')) {
      const part = netTrim(raw);
      if (part === 'none') { reset = true; continue; }
      let op = 'exclude', name = part;
      if (name.startsWith('-')) { op = 'disable'; name = name.slice(1); }      // BC strips a '-' and then a '+' ("-+Boar" enables)
      if (name.startsWith('+')) { op = 'enable'; name = name.slice(1); }
      tokens.push({ op, pattern: name });
    }
    return { data, reset, tokens };
  }

  /** BC's wildcard: *, *text*, *suffix, prefix*, prefix*suffix; any case. */
  function matchesWildcard(text, pattern) {
    const lo = (s) => String(s).toLowerCase();
    if (pattern === '*') return true;
    if (pattern.indexOf('*') < 0) return lo(text) === lo(pattern);
    const parts = pattern.split('*');
    if (pattern.startsWith('*') && pattern.endsWith('*') && parts.length === 3 && parts[0] === '' && parts[2] === '') return lo(text).indexOf(lo(parts[1])) >= 0;
    if (pattern.startsWith('*')) return lo(text).endsWith(lo(parts[1]));
    if (pattern.endsWith('*')) return lo(text).startsWith(lo(parts[0]));
    if (parts.length === 2 && parts[0] && parts[1]) return lo(text).startsWith(lo(parts[0])) && lo(text).endsWith(lo(parts[1])) && text.length >= parts[0].length + parts[1].length;
    return false;
  }
  /** SpawnEntry.GetPrefabs: the names a token stands for, against the game's prefab names (in their order). */
  function expand(pattern, prefabs) {
    pattern = pattern == null ? '' : String(pattern);
    if (pattern.indexOf('*') >= 0) {
      const out = (prefabs || []).filter(n => n != null && matchesWildcard(n, pattern));
      return out.length ? out : [pattern];
    }
    if (prefabs && prefabs.indexOf(pattern) >= 0) return [pattern];
    const hit = (prefabs || []).find(n => n != null && String(n).toLowerCase() === pattern.toLowerCase());
    return [hit !== undefined ? hit : pattern];
  }
  /** BcSpawnEntry.Resolve: { enabled, disabled, excluded } (Sets; a later token wins for a name) and the queries. */
  function resolveEntry(entry, prefabs) {
    const en = new Set(), dis = new Set(), ex = new Set();
    for (const t of entry.tokens) {
      for (const n of expand(t.pattern, prefabs)) {
        en.delete(n); dis.delete(n); ex.delete(n);
        (t.op === 'enable' ? en : t.op === 'disable' ? dis : ex).add(n);
      }
    }
    return {
      enabled: en, disabled: dis, excluded: ex,
      hasEnabled: (n) => n != null && en.has(n),
      hasDisabled: (n) => n != null && (dis.has(n) || (entry.reset && !ex.has(n) && !en.has(n)))
    };
  }

  /** A spawn or vegetation legend file's text (ParseSpawn): { colours, entries, warnings, stoppedAtLine, stopReason, lineOf: entry -> 1-based line }. null: no file. */
  function parseSpawnLegend(fileText) {
    const L = { colours: [WHITE], entries: [spawnEntry('none')], warnings: [], stoppedAtLine: 0, stopReason: null, lineOf: [0] };
    if (fileText === null || fileText === undefined) return L;
    const ls = lines(fileText);
    for (let i = 0; i < ls.length; i++) {
      const line = ls[i];
      if (line === '') continue;
      const trimmed = netTrim(line);
      if (isComment(trimmed)) continue;
      const parts = trimmed.split(':');
      if (parts.length !== 2) continue;
      const r = parseLenient(parts[0]);
      if (r.read === 'broken') {
        L.stoppedAtLine = i + 1;
        L.stopReason = 'line ' + (i + 1) + ': \'' + netTrim(parts[0]) + '\' holds a number that is not 0 to 255, so the legend ends before it (Better Continents reads it so)';
        break;
      }
      if (r.read === 'unreadable') L.warnings.push(cannotParse(parts[0]));
      L.colours.push(r.colour);
      L.entries.push(spawnEntry(netTrim(parts[1])));
      L.lineOf.push(i + 1);
    }
    return L;
  }
  function isComment(trimmed) {
    let t = trimmed, k = 0;
    while (k < t.length && (t[k] === '﻿' || t[k] === '​')) k++;
    t = t.slice(k);
    return t.length > 0 && t[0] === '#';
  }
  /** BcSpawnLegend.IndexOf: opaque black and an unlisted colour are 255 (nothing); else the LAST entry with that colour. */
  function spawnIndexOf(legend, pixel) {
    pixel = pixel >>> 0;
    if (pixel === OPAQUE_BLACK) return 255;
    let found = -1;
    for (let i = 0; i < legend.colours.length; i++) if ((legend.colours[i] >>> 0) === pixel) found = i;
    return found < 0 ? 255 : (found & 255);
  }

  const DEFAULT_TERRAIN_LEGEND = 'Default: 000000|Meadows: 00FF00|BlackForest: 007F00|Swamp: 7F7F00|Mountain: FFFFFF|Plains: FFFF00|Mistlands: 7F7F7F|AshLands: FF0000|DeepNorth: 00FFFF|Ocean: 0000FF';
  // ImageMapTerrain.TerrainGrounds: the paint colour of each ground; default = no override
  const TERRAIN_GROUNDS = {
    default: null, meadows: pack(0, 0, 0, 0), blackforest: pack(0, 0, 255, 0), swamp: pack(255, 0, 0, 0), mountain: pack(0, 255, 0, 0), plains: pack(0, 0, 0, 255),
    mistlands: pack(0, 0, 255, 255), ashlands: pack(255, 0, 0, 255), deepnorth: pack(0, 255, 0, 0), ocean: pack(0, 0, 0, 0)
  };
  const GROUND_LABEL = { default: 'Default', meadows: 'Meadows', blackforest: 'BlackForest', swamp: 'Swamp', mountain: 'Mountain', plains: 'Plains', mistlands: 'Mistlands', ashlands: 'AshLands', deepnorth: 'DeepNorth', ocean: 'Ocean' };

  /** A paint legend file's text (null: no legend = empty: every pixel as it is). { entries: [{ image, kind, target, targetText, ground, maybeEwd }], warnings, broken, isDefault }. */
  const parsePaintLegend = (fileText) => parseColourJoined(fileText == null ? '' : lines(fileText).join('|'), false);
  /** A terrain legend file's text (null or empty: the default legend). */
  const parseTerrainLegend = (fileText) => parseColourJoined(fileText == null ? '' : lines(fileText).join('|'), true);

  function parseColourJoined(joined, terrain) {
    const L = { entries: [], warnings: [], broken: null, isDefault: false };
    const seen = new Set();
    let text = joined;
    if (terrain) { L.isDefault = joined === ''; if (L.isDefault) text = DEFAULT_TERRAIN_LEGEND; }
    const lose = (num) => { L.entries = []; L.broken = '\'' + netTrim(num) + '\' holds a number that is not 0 to 255, so the whole legend is lost (Better Continents reads it so)'; };
    for (const raw of text.split('|')) {
      const s = netTrim(raw).split(':');
      if (s.length !== 2) continue;
      const im = parseLenient(s[1]);
      if (im.read === 'broken') { lose(s[1]); return L; }
      if (im.read === 'unreadable') L.warnings.push(cannotParse(s[1]));
      const e = { image: im.colour, kind: 'colour', target: TRANSPARENT_BLACK, targetText: netTrim(s[0]), ground: '', maybeEwd: false };
      const low = netTrim(s[0]).toLowerCase();
      if (terrain && Object.prototype.hasOwnProperty.call(TERRAIN_GROUNDS, low)) {
        e.ground = low;
        e.kind = TERRAIN_GROUNDS[low] === null ? 'default' : 'ground';
        e.target = TERRAIN_GROUNDS[low] === null ? TRANSPARENT_BLACK : TERRAIN_GROUNDS[low];
      } else {
        const tg = parseLenient(s[0]);
        if (tg.read === 'broken') { lose(s[0]); return L; }
        if (tg.read === 'unreadable') L.warnings.push(cannotParse(s[0]));
        e.target = tg.colour;
        const t = netTrim(s[0]);
        e.maybeEwd = terrain && tg.read === 'unreadable' && t.length > 0 && t.indexOf(',') < 0;
      }
      if (seen.has(e.image >>> 0)) continue;                   // the first entry for an image colour wins
      seen.add(e.image >>> 0);
      L.entries.push(e);
    }
    return L;
  }
  /** The entry of a picture colour in a paint / terrain legend, or null (the pixel's own colour then). */
  const colourEntryOf = (legend, pixel) => legend.entries.find(e => (e.image >>> 0) === (pixel >>> 0)) || null;

  // ---------------------------------------------------------------------------------------------------------------
  // 2. Legends the Studio writes, and the legend editor's checks
  // ---------------------------------------------------------------------------------------------------------------
  /** A spawn / vegetation legend line: "RRGGBB: entries" (never '#RRGGBB', a comment). */
  const spawnLine = (colour, data) => hexOf(colour) + ': ' + String(data == null ? '' : data).replace(/[\r\n]+/g, ' ').trim();
  /** A paint legend entry: "mask colour: image colour". */
  const paintLine = (mask, image) => hexOf(mask) + ': ' + hexOf(image);
  /** A terrain legend entry: "ground (or colour, or an EWD biome name): image colour". */
  const terrainLine = (target, image) => String(target).replace(/[|:\r\n]/g, ' ').trim() + ': ' + hexOf(image);
  /** A legend's text from its lines: '\n' line ends, one final break. */
  const legendFromLines = (ls) => ls.length ? ls.join('\n') + '\n' : '';
  /** Append one line to a legend file's text (null = no file yet; a terrain legend starts from the default one, written out). */
  function appendLegendLine(kind, text, line) {
    let t = text;
    if (t === null || t === undefined) t = kind === 'terrain' ? legendFromLines(DEFAULT_TERRAIN_LEGEND.split('|')) : '';
    if (t !== '' && !/[\r\n]$/.test(t)) t += '\n';
    return t + line + '\n';
  }

  /**
   * What the legend editor shows about a legend's text: { level: 'error' | 'warning' | 'info', line (1-based or 0), text, fix?: { line, to } }.
   * ewdNames: lower-case names of the project's Expand World Data biomes (terrain targets).
   */
  function checkLegend(kind, text, ewdNames) {
    const out = [];
    if (text === null || text === undefined) return out;
    const ls = lines(text), indexed = kind === 'spawn' || kind === 'veg';
    if (indexed) {
      const L = parseSpawnLegend(text);
      const seen = new Map();
      for (let i = 0; i < ls.length; i++) {
        const tr = netTrim(ls[i]);
        if (tr === '') continue;
        if (L.stoppedAtLine && i + 1 >= L.stoppedAtLine) break;
        if (isComment(tr)) {
          const m = /^#\s*([0-9A-Fa-f]{3,8})\s*:(.*)$/.exec(tr.replace(/^[﻿​]+/, ''));
          if (m && tryParseHex(m[1]) !== null) out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ' starts with \'#\', so the game reads it as a comment and skips it. Write the colour without \'#\': ' + m[1].toUpperCase() + ':' + m[2], fix: { line: i + 1, to: m[1].toUpperCase() + ':' + m[2] } });
          continue;
        }
        const parts = tr.split(':');
        if (parts.length !== 2) { out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ' is skipped: an entry is "colour: entries" with exactly one \':\'' }); continue; }
        const r = parseLenient(parts[0]);
        if (r.read === 'unreadable') out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ': \'' + netTrim(parts[0]) + '\' is not a colour; the game reads it as transparent black (write RRGGBB or r,g,b)' });
        if (r.read === 'ok') {
          if ((r.colour >>> 0) === OPAQUE_BLACK) out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ': black is "nothing" in the picture (the game decides there); this entry is never used' });
          if ((r.colour >>> 0) === WHITE) out.push({ level: 'info', line: i + 1, text: 'line ' + (i + 1) + ': white is always "none"; this line replaces that for white pixels (the last entry of a colour wins)' });
          if (seen.has(r.colour >>> 0)) out.push({ level: 'info', line: i + 1, text: 'line ' + (i + 1) + ' lists ' + hexOf(r.colour) + ' again (line ' + seen.get(r.colour >>> 0) + '): the game uses the last entry of a colour' });
          seen.set(r.colour >>> 0, i + 1);
        }
        const e = spawnEntry(netTrim(parts[1]));
        if (!e.reset && !e.tokens.some(t => t.pattern !== '' && t.op !== 'exclude')) out.push({ level: 'info', line: i + 1, text: 'line ' + (i + 1) + ' has no +Name, -Name or none: it changes nothing' });
        if (e.tokens.some(t => /^\s/.test(t.pattern))) out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ': a space after + or - is part of the name (\'+ Deer\' looks for " Deer")' });
      }
      if (L.stopReason) out.push({ level: 'error', line: L.stoppedAtLine, text: L.stopReason });
      return out;
    }
    const terrain = kind === 'terrain';
    const L = terrain ? parseTerrainLegend(text) : parsePaintLegend(text);
    if (L.broken) { out.push({ level: 'error', line: 0, text: L.broken }); return out; }
    const firstOf = new Map();
    for (let i = 0; i < ls.length; i++) {
      for (const raw of ls[i].split('|')) {
        const tr = netTrim(raw);
        if (tr === '') continue;
        const s = tr.split(':');
        if (s.length !== 2) { if (tr.indexOf(':') >= 0) out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ': \'' + tr + '\' is skipped (an entry has exactly one \':\')' }); continue; }
        if (/^#/.test(tr)) out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ': this legend has no comments, so \'' + tr + '\' is read as an entry' });
        const im = parseLenient(s[1]);
        if (im.read === 'unreadable') out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ': \'' + netTrim(s[1]) + '\' is not a colour; the game reads it as transparent black' });
        if (im.read === 'ok') {
          if (firstOf.has(im.colour >>> 0)) out.push({ level: 'info', line: i + 1, text: 'line ' + (i + 1) + ': ' + hexOf(im.colour) + ' is listed again; the game keeps the first entry (line ' + firstOf.get(im.colour >>> 0) + ')' });
          else firstOf.set(im.colour >>> 0, i + 1);
        }
        const low = netTrim(s[0]).toLowerCase();
        if (terrain && Object.prototype.hasOwnProperty.call(TERRAIN_GROUNDS, low)) continue;
        const tg = parseLenient(s[0]);
        if (tg.read === 'unreadable') {
          if (terrain && ewdNames && ewdNames.has(low)) out.push({ level: 'info', line: i + 1, text: 'line ' + (i + 1) + ': ' + netTrim(s[0]) + ' is an Expand World Data biome: its ground (the game asks EWD by name; no EWD or an unknown name: no override)' });
          else out.push({ level: 'warning', line: i + 1, text: 'line ' + (i + 1) + ': \'' + netTrim(s[0]) + '\' is ' + (terrain ? 'no ground (Default, Meadows, BlackForest, Swamp, Mountain, Plains, Mistlands, AshLands, DeepNorth, Ocean), no colour and no loaded Expand World Data biome: the game reads it as no override' : 'not a colour: the game reads it as transparent black') });
        }
      }
    }
    return out;
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 3. biomemap.txt (BcBiomeMapImport, ProjectImporter.cs): EWD names into biomemap_names.json, custom colours recoloured
  // ---------------------------------------------------------------------------------------------------------------
  const BIOME_VANILLA = [['None', 0x000000], ['Meadows', 0x00FF00], ['BlackForest', 0x007F00], ['Swamp', 0x7F7F00], ['Mountain', 0xFFFFFF], ['Plains', 0xFFFF00],
    ['Mistlands', 0x7F7F7F], ['AshLands', 0xFF0000], ['DeepNorth', 0x00FFFF], ['Ocean', 0x0000FF]];
  const BIOME_BY_NUMBER = { 0: 'None', 1: 'Meadows', 2: 'Swamp', 4: 'Mountain', 8: 'BlackForest', 16: 'Plains', 32: 'AshLands', 64: 'DeepNorth', 256: 'Ocean', 512: 'Mistlands' };
  const BIOME_ADDED_COLOURS = [0xFF00FF, 0x004488, 0x4477FF, 0x44FF77, 0x770044, 0xFF4477, 0x8811CC, 0xCC88EE, 0xCCEE77, 0x88EEDD, 0x88FF11, 0xFF8811,
    0x00AABB, 0x00BB55, 0xBB4433, 0x445544, 0xEE9999, 0x3300AA, 0xDD00AA, 0x55BB33, 0x110055, 0xBB9944, 0x00FFAA];
  const hex6 = (rgb) => (rgb & 0xFFFFFF).toString(16).toUpperCase().padStart(6, '0');

  /** The game biome a legend name means (any case; "Black Forest", "deep_north"; a game number), or null. { name, number }. */
  function biomeVanillaName(name) {
    name = netTrim(name);
    for (const v of BIOME_VANILLA) if (v[0].toLowerCase() === name.toLowerCase()) return { name: v[0], number: false };
    const m = /^[\t\n\v\f\r ]*([+-]?\d+)[\t\n\v\f\r ]*$/.exec(name);
    if (m) {
      const n = parseInt(m[1], 10);
      return { name: (n >= -2147483648 && n <= 2147483647 && BIOME_BY_NUMBER[n]) || null, number: true };
    }
    const loose = name.split('').filter(ch => ch !== ' ' && ch !== '_' && ch !== '-').join('');
    if (loose.length > 0 && loose !== name) return biomeVanillaName(loose);
    return { name: null, number: false };
  }
  /** BC10's strict colour as the game's importer reads it: 0xRRGGBB or null. */
  function biomeColour(text) {
    text = netTrim(text);
    const split = text.split(',');
    if (split.length === 1) {
      let hex = text.startsWith('#') ? text.slice(1) : text;
      if (hex.length === 0 || !/^[0-9A-Fa-f]+$/.test(hex)) return null;
      if (hex.length === 3 || hex.length === 4) hex = hex[0] + hex[0] + hex[1] + hex[1] + hex[2] + hex[2];
      else if (hex.length === 8) hex = hex.slice(0, 6);
      else if (hex.length !== 6) return null;
      return parseInt(hex, 16);
    }
    if (split.length < 3) return null;
    const p = [0, 0, 0, 0];
    for (let i = 0; i < Math.min(split.length, 4); i++) { const b = parseByte(split[i]); if (b < 0) return null; p[i] = b; }
    return (p[0] << 16) | (p[1] << 8) | p[2];
  }
  /** biomemap.txt as BC10 reads it: { colors: [{ key, vanilla, rgb }], unresolved: [{ name, rgb }], errors: [] }. */
  function parseBiomeLegend(text) {
    const L = { colors: [], unresolved: [], errors: [] };
    const put = (key, vanilla, rgb) => {
      const e = L.colors.find(c => c.key.toLowerCase() === key.toLowerCase());
      if (e) e.rgb = rgb; else L.colors.push({ key, vanilla, rgb });
    };
    const all = String(text == null ? '' : text).replace(/\r\n/g, '\n').split('\n');
    for (const l of all) {
      for (const raw of l.split('|')) {
        const probe = netTrim(netTrim(raw).replace(/^[﻿​]+/, ''));
        if (probe.length === 0 || probe[0] === '#') continue;
        const line = netTrim(raw);
        const s = line.split(':');
        if (s.length !== 2) { L.errors.push('\'' + line + '\' is not \'name: colour\''); continue; }
        const v = biomeVanillaName(s[0]);
        const rgb = biomeColour(s[1]);
        if (rgb === null) {
          if (v.name) { L.errors.push('\'' + line + '\': not a colour, ' + v.name + '\'s default colour is used'); put(v.name, true, BIOME_VANILLA.find(x => x[0] === v.name)[1]); }
          else L.errors.push('\'' + line + '\': not a colour, skipped');
          continue;
        }
        if (v.name) put(v.name, true, rgb);
        else if (v.number || netTrim(s[0]).length === 0) {
          L.errors.push('\'' + line + '\': \'' + netTrim(s[0]) + '\' names no biome that can be read without Expand World Data\'s numbering; its colour reads as None');
          L.unresolved.push({ name: netTrim(s[0]), rgb });
        } else put(netTrim(s[0]), false, rgb);
      }
    }
    if (L.colors.length === 0) BIOME_VANILLA.forEach(v => put(v[0], true, v[1]));
    return L;
  }
  const biomeIsBlack = (rgb) => ((rgb >> 16) & 255) < 8 && ((rgb >> 8) & 255) < 8 && (rgb & 255) < 8;
  /** altRgbs: Set of the 32 alt-biome colours (0xRRGGBB). */
  const biomeDistSq = (a, b) => { const dr = ((a >> 16) & 255) - ((b >> 16) & 255), dg = ((a >> 8) & 255) - ((b >> 8) & 255), db = (a & 255) - (b & 255); return dr * dr + dg * dg + db * db; };
  // the game's BcBiomeMapImport.IsReserved = ewd.js assignColours' rule: near black, or within 20 RGB units of a base or alt-biome colour (review R5-1)
  const biomeReserved = (rgb, altRgbs) => {
    rgb &= 0xFFFFFF;
    if (biomeIsBlack(rgb) || BIOME_VANILLA.some(v => v[1] !== 0 && biomeDistSq(rgb, v[1]) <= 400)) return true;
    if (altRgbs) for (const a of altRgbs) if (biomeDistSq(rgb, a) <= 400) return true;
    return false;
  };
  const biomeNearUsed = (used, rgb) => { for (const u of used) if (biomeDistSq(u, rgb) < 9) return true; return false; };
  function biomeFreeColour(used, altRgbs) {
    for (const c of BIOME_ADDED_COLOURS) if (!biomeReserved(c, altRgbs) && !biomeNearUsed(used, c)) return c;
    for (let r = 0x10; r < 0x100; r += 0x20) for (let g = 0x10; g < 0x100; g += 0x20) for (let b = 0x10; b < 0x100; b += 0x20) {
      const c = (r << 16) | (g << 8) | b;
      if (!biomeReserved(c, altRgbs) && !biomeNearUsed(used, c)) return c;
    }
    return 0x808080;
  }
  /** BcBiomeMapImport.MakePlan: { output: [rgb per legend colour], ewd: [{ name, rgb }], recolourReason }. */
  function biomePlan(legend, altRgbs) {
    const plan = { output: [], ewd: [], recolourReason: null };
    const reasons = [], used = new Set();
    for (const e of legend.colors) {
      if (e.vanilla) {
        const bw = BIOME_VANILLA.find(v => v[0] === e.key)[1];
        plan.output.push(bw);
        if (e.key === 'None' ? !biomeIsBlack(e.rgb) : e.rgb !== bw) reasons.push(e.key + ' is ' + hex6(e.rgb) + ', BetterWorlds\' ' + hex6(bw));
        continue;
      }
      let rgb = e.rgb & 0xFFFFFF;
      if (biomeReserved(rgb, altRgbs) || biomeNearUsed(used, rgb)) {
        rgb = biomeFreeColour(used, altRgbs);
        reasons.push(e.key + '\'s colour ' + hex6(e.rgb) + ' is taken on BetterWorlds\' biome map, it becomes ' + hex6(rgb));
      }
      used.add(rgb);
      plan.output.push(rgb);
      plan.ewd.push({ name: e.key, rgb });
    }
    const missing = BIOME_VANILLA.filter(v => !legend.colors.some(c => c.vanilla && c.key === v[0])).map(v => v[0]);
    if (missing.length) reasons.push('the legend leaves out ' + missing.join(', ') + ' (Better Continents reads their colours as the nearest it lists)');
    legend.unresolved.forEach(u => { if (!biomeIsBlack(u.rgb)) reasons.push('\'' + u.name + '\' (' + hex6(u.rgb) + ') reads as None'); });
    plan.recolourReason = reasons.length ? reasons.join('; ') : null;
    return plan;
  }
  /** BcBiomeMapImport.MapColour: the output colour of the nearest legend colour (the first of those as near); an unknown name's colour is None. */
  function biomeMapColour(legend, plan, rgb) {
    const r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
    const dist = (c) => { const dr = ((c >> 16) & 255) - r, dg = ((c >> 8) & 255) - g, db = (c & 255) - b; return dr * dr + dg * dg + db * db; };
    let best = -1, bestD = Infinity, out = 0;
    for (let i = 0; i < legend.colors.length; i++) { const d = dist(legend.colors[i].rgb); if (d < bestD) { bestD = d; best = i; out = plan.output[i]; } }
    for (const u of legend.unresolved) { const d = dist(u.rgb); if (d < bestD) { bestD = d; out = 0; best = -2; } }
    return best === -1 ? 0 : out;
  }
  /** Recolour an RGBA picture (Uint8ClampedArray / Uint8Array, 4 bytes a pixel) in place through the legend and plan. Returns the pixels changed. */
  function recolourBiomePixels(rgba, legend, plan) {
    const memo = new Map();
    let changed = 0;
    for (let i = 0; i < rgba.length; i += 4) {
      const key = (rgba[i] << 16) | (rgba[i + 1] << 8) | rgba[i + 2];
      let o = memo.get(key);
      if (o === undefined) { o = biomeMapColour(legend, plan, key); memo.set(key, o); }
      if (o !== key) { rgba[i] = (o >> 16) & 255; rgba[i + 1] = (o >> 8) & 255; rgba[i + 2] = o & 255; changed++; }
    }
    return changed;
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 4. A Better Continents cfg's alt-biome keys -> altbiomes.json (ProjectImporter.BcAltBiomeJson)
  // ---------------------------------------------------------------------------------------------------------------
  const ALT_CFG_KEYS = ['Mode', 'Grid', 'Fixed Seed', 'Chance Multiplier', 'Amount Multiplier', 'Region Size Scale', 'Distance Scale', 'Min Sector Thickness', 'Mean Sector Height',
    'Fix Neighbour Check', 'Overrides', 'Altbiomemap File'];
  /** The keys of one section of a BepInEx-style cfg (its header ends with suffix, any case), the last line of a key winning; null without the section. Keys lower case. */
  function cfgSection(text, suffix) {
    let keys = null, inside = false;
    for (const raw of String(text == null ? '' : text).split('\n')) {
      const line = netTrim(raw).replace(/^﻿/, '');
      if (line.startsWith('[')) {
        const close = line.indexOf(']');
        inside = close > 0 && netTrim(line.slice(1, close)).toLowerCase().endsWith(suffix.toLowerCase());
        if (inside && !keys) keys = new Map();
        continue;
      }
      if (!inside || line.length === 0 || line[0] === '#' || line[0] === ';') continue;
      const eq = line.indexOf('=');
      if (eq <= 0) continue;
      keys.set(netTrim(line.slice(0, eq)).toLowerCase(), { key: netTrim(line.slice(0, eq)), value: netTrim(line.slice(eq + 1)) });
    }
    return keys;
  }
  const OVERRIDE_FIELDS = { enabled: 'bool', chance: 'num', min: 'int', max: 'int', mindist: 'num', minedge: 'int', maxedge: 'int', minheight: 'num', maxheight: 'num', ignorebounds: 'bool' };
  /** BC's override text ("Name: key=value, key=value; Other: key=value") -> { Name: { key: value } } plus the errors (AltBiomeOptions.TryParseOverrideText). */
  function parseOverrideText(text) {
    const out = {}, errors = [];
    if (!text || !netTrim(text)) return { overrides: out, errors };
    for (const rawEntry of String(text).split(';')) {
      const entry = netTrim(rawEntry);
      if (entry === '') continue;
      const colon = entry.indexOf(':');
      if (colon <= 0) { errors.push('\'' + entry + '\' has no \'Name:\' prefix'); continue; }
      const name = netTrim(entry.slice(0, colon));
      const o = out[name] || {};
      for (const rawPair of entry.slice(colon + 1).split(',')) {
        const pair = netTrim(rawPair);
        if (pair === '') continue;
        const eq = pair.indexOf('=');
        if (eq <= 0) { errors.push('\'' + pair + '\' in \'' + name + '\' is not key=value'); continue; }
        const f = netTrim(pair.slice(0, eq)).toLowerCase(), v = netTrim(pair.slice(eq + 1));
        const type = OVERRIDE_FIELDS[f];
        if (!type) { errors.push(name + ': \'' + f + '\' is not a field (' + Object.keys(OVERRIDE_FIELDS).join(', ') + ')'); continue; }
        if (type === 'bool') { if (/^(true|false)$/i.test(v)) o[f] = /^true$/i.test(v); else errors.push(name + ': ' + f + ' \'' + v + '\' is not true or false'); }
        else { const n = Number(v); if (v !== '' && Number.isFinite(n)) o[f] = type === 'int' ? Math.round(n) : n; else errors.push(name + ': ' + f + ' \'' + v + '\' is not a number'); }
      }
      if (Object.keys(o).length) out[name] = o; else delete out[name];
    }
    return { overrides: out, errors };
  }
  /**
   * altbiomes.json's fields from a cfg's [.. BetterContinents.AltBiomes] section: { options (the fields to set, or null when the cfg says nothing BetterWorlds'
   * defaults do not), said: ['Mode PlantedOnly', ...], notes, consumed: [lower-case keys carried] }. A key at Better Continents' default is left to
   * BetterWorlds' own (its region size and distances follow a scaled layout). Grid (0.11.2) is carried as written; a raw Better Continents config (its BepInEx
   * config, not a world export's export.cfg, which always writes it) that leaves it out gets BC10's default, WorldEdge, as the game's importer does
   * (ProjectImporter.BcAltBiomeJson).
   */
  function isRawBcConfigText(text) {
    const t = String(text == null ? '' : text);
    const bc = /^\s*\[[^\]\r\n]*BetterContinents\./m.test(t) || /^\s*(Heightmap File|Biomemap File|Selected Preset|Config Version)\s*=/mi.test(t);
    return bc && t.toLowerCase().indexOf('## better continents world export') < 0;
  }
  function altOptionsFromCfg(text) {
    const rawBc = isRawBcConfigText(text);
    const keys = cfgSection(text, 'BetterContinents.AltBiomes') || (rawBc ? new Map() : null);
    const res = { options: null, said: [], notes: [], consumed: [] };
    if (!keys) return res;
    const o = {};
    const get = (k) => keys.get(k.toLowerCase());
    const mode = get('Mode');
    if (mode) {
      const m = mode.value.replace(/ /g, '').toLowerCase();
      const canonical = m === 'random' ? 'Random' : m === 'plantedonly' ? 'PlantedOnly' : m === 'off' ? 'Off' : null;
      if (!canonical) res.notes.push('alt biomes: the cfg\'s Mode \'' + mode.value + '\' is not Random, PlantedOnly or Off; left to altbiomes.json\'s default');
      else { o.Mode = canonical; res.said.push('Mode ' + canonical); res.consumed.push('mode'); }
    }
    const seed = get('Fixed Seed');
    if (seed && netTrim(seed.value) !== '' && netTrim(seed.value).toLowerCase() !== 'world') { o.FixedSeed = netTrim(seed.value); res.said.push('Fixed Seed ' + o.FixedSeed); res.consumed.push('fixed seed'); }
    const num = (key, field, bcDefault) => {
      const k = get(key);
      if (!k) return;
      if (!/^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$/.test(k.value)) { res.notes.push('alt biomes: ' + key + ' = \'' + k.value + '\' is not a number; not carried'); return; }
      const v = Math.fround(parseFloat(k.value));
      if (v === Math.fround(bcDefault)) return;
      o[field] = v; res.said.push(key + ' ' + k.value); res.consumed.push(key.toLowerCase());
    };
    const flag = (key, field) => {
      const k = get(key);
      if (!k) return;
      if (!/^(true|false)$/i.test(k.value)) { res.notes.push('alt biomes: ' + key + ' = \'' + k.value + '\' is not true or false; not carried'); return; }
      if (!/^true$/i.test(k.value)) return;
      o[field] = true; res.said.push(key); res.consumed.push(key.toLowerCase());
    };
    num('Chance Multiplier', 'ChanceMultiplier', 1);
    num('Amount Multiplier', 'AmountMultiplier', 1);
    num('Region Size Scale', 'RegionSizeScale', 1);
    num('Distance Scale', 'DistanceScale', 1);
    num('Min Sector Thickness', 'MinSectorThickness', 0);
    flag('Mean Sector Height', 'MeanSectorHeight');
    flag('Fix Neighbour Check', 'FixNeighbourCheck');
    const ov = get('Overrides');
    if (ov && netTrim(ov.value)) {
      const p = parseOverrideText(ov.value);
      p.errors.forEach(e => res.notes.push('alt biomes: Overrides: ' + e));
      if (Object.keys(p.overrides).length) { o.Overrides = p.overrides; res.said.push('Overrides'); res.consumed.push('overrides'); }
    }
    const grid = get('Grid');
    const gridText = grid ? netTrim(grid.value) : (rawBc ? 'WorldEdge' : null);
    if (gridText !== null) {
      const g = gridText.toLowerCase() === 'worldedge' ? 'WorldEdge' : gridText.toLowerCase() === 'vanilla' ? 'Vanilla' : null;
      if (!g) res.notes.push('alt biomes: the cfg\'s Grid \'' + gridText + '\' is not WorldEdge or Vanilla; not carried');
      else { o.Grid = g; res.said.push('Grid ' + g + (grid ? '' : ' (Better Continents\' default; the cfg leaves it out)')); if (grid) res.consumed.push('grid'); }
    }
    if (res.said.length) res.options = o;
    return res;
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 5. PNG: 8-bit RGB(A), the text chunks, Better Continents' heightmap record
  // ---------------------------------------------------------------------------------------------------------------
  const CRC = (() => { const t = new Uint32Array(256); for (let n = 0; n < 256; n++) { let c = n; for (let k = 0; k < 8; k++) c = (c & 1) ? (0xEDB88320 ^ (c >>> 1)) : (c >>> 1); t[n] = c >>> 0; } return t; })();
  function crc32(b, s, e) { let c = 0xFFFFFFFF; for (let i = s; i < e; i++) c = CRC[(c ^ b[i]) & 255] ^ (c >>> 8); return (c ^ 0xFFFFFFFF) >>> 0; }
  function chunk(type, data) {
    const out = new Uint8Array(12 + data.length), dv = new DataView(out.buffer);
    dv.setUint32(0, data.length);
    for (let i = 0; i < 4; i++) out[4 + i] = type.charCodeAt(i);
    out.set(data, 8);
    dv.setUint32(8 + data.length, crc32(out, 4, 8 + data.length));
    return out;
  }
  /**
   * An 8-bit colour PNG of packed pixels (row 0 = north): RGB when every pixel is opaque, else RGBA (a legend colour with alpha must reach the game with all
   * four bytes). deflate(u8) -> Promise<Uint8Array zlib stream> (the engine's PngCodec.zlibDeflate).
   */
  async function encodeColourPng(width, height, px, deflate) {
    let opaque = true;
    for (let i = 0; i < px.length; i++) if ((px[i] & 255) !== 255) { opaque = false; break; }
    const ch = opaque ? 3 : 4, stride = width * ch;
    const raw = new Uint8Array((stride + 1) * height);
    const row = new Uint8Array(stride), prev = new Uint8Array(stride);
    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const p = px[y * width + x], o = x * ch;
        row[o] = p >>> 24; row[o + 1] = (p >>> 16) & 255; row[o + 2] = (p >>> 8) & 255;
        if (ch === 4) row[o + 3] = p & 255;
      }
      const ro = y * (stride + 1);
      if (y === 0) { raw[ro] = 0; raw.set(row, ro + 1); }
      else { raw[ro] = 2; for (let i = 0; i < stride; i++) raw[ro + 1 + i] = (row[i] - prev[i]) & 255; }      // Up
      prev.set(row);
    }
    const ihdr = new Uint8Array(13), dv = new DataView(ihdr.buffer);
    dv.setUint32(0, width); dv.setUint32(4, height);
    ihdr[8] = 8; ihdr[9] = opaque ? 2 : 6;
    const idat = await deflate(raw);
    const parts = [new Uint8Array([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', idat), chunk('IEND', new Uint8Array(0))];
    let total = 0; parts.forEach(p => { total += p.length; });
    const out = new Uint8Array(total);
    let o = 0; parts.forEach(p => { out.set(p, o); o += p.length; });
    return out;
  }
  const latin1 = (b, s, e) => { let t = ''; for (let i = s; i < e; i++) t += String.fromCharCode(b[i]); return t; };
  /** The text chunks of a PNG (tEXt, zTXt, iTXt): [{ keyword, text }] in the file's order; inflate(u8) -> Promise<Uint8Array> for the compressed ones (may be null). */
  async function pngTexts(bytes, inflate) {
    const u8 = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const out = [];
    const sig = [137, 80, 78, 71, 13, 10, 26, 10];
    for (let i = 0; i < 8; i++) if (u8[i] !== sig[i]) return out;
    const dv = new DataView(u8.buffer, u8.byteOffset, u8.byteLength);
    let at = 8;
    while (at + 8 <= u8.length) {
      const len = dv.getUint32(at), type = latin1(u8, at + 4, at + 8), body = at + 8, end = body + len;
      if (end > u8.length) break;
      if (type === 'tEXt' || type === 'zTXt' || type === 'iTXt') {
        try {
          let zero = -1;
          for (let i = body; i < end; i++) if (u8[i] === 0) { zero = i; break; }
          if (zero >= 0) {
            const keyword = latin1(u8, body, zero);
            if (type === 'tEXt') out.push({ keyword, text: latin1(u8, zero + 1, end) });
            else if (type === 'zTXt' && inflate) { const t = await inflate(u8.slice(zero + 2, end)); out.push({ keyword, text: latin1(t, 0, t.length) }); }
            else if (type === 'iTXt') {
              const compressed = u8[zero + 1] !== 0;
              let p = zero + 3;
              for (let k = 0; k < 2; k++) { while (p < end && u8[p] !== 0) p++; p++; }
              if (p <= end) {
                let data = u8.slice(p, end);
                if (compressed) data = inflate ? await inflate(data) : null;
                if (data) out.push({ keyword, text: new TextDecoder('utf-8').decode(data) });
              }
            }
          }
        } catch (e) { /* an unreadable chunk is left out */ }
      }
      if (type === 'IEND') break;
      at = end + 4;
    }
    return out;
  }
  /** BC10's HeightmapRecord.From: { amount, sea } from the "BetterContinents" text chunk ("Heightmap Amount = a; Sea Level Adjustment = s"), or null. */
  function heightmapRecord(texts) {
    for (const t of texts || []) {
      if (t.keyword !== 'BetterContinents') continue;
      let amount = null, sea = null;
      for (const part of String(t.text).split(';')) {
        const kv = part.split('=');
        if (kv.length !== 2) continue;
        const v = numTrim(kv[1]);
        if (!/^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$/.test(v)) continue;
        if (netTrim(kv[0]) === 'Heightmap Amount') amount = Math.fround(parseFloat(v));
        else if (netTrim(kv[0]) === 'Sea Level Adjustment') sea = Math.fround(parseFloat(v));
      }
      if (amount !== null && sea !== null) return { amount, sea };
    }
    return null;
  }
  /** Whether a world with these settings reads the heights as they were written (HeightmapRecord.Matches). */
  const recordMatches = (rec, amount, sea) => Math.abs(amount - rec.amount) < 1e-4 && Math.abs(sea - rec.sea) < 1e-4;

  // ---------------------------------------------------------------------------------------------------------------
  // 6. The maps
  // ---------------------------------------------------------------------------------------------------------------
  // form: 'indexed' (spawn and vegetation: a colour per area and a line legend), 'paint' (mask colours, '|' legend), 'terrain' (grounds, '|' legend),
  // 'grey' (a value 0..1, 16-bit grey). gate: 'bcmaps' = worlds created by BetterWorlds 0.11.2 or later (maps_worldgen.json BcMaps), 'every' = every world.
  const KINDS = {
    spawn: { id: 'spawn', file: 'spawnmap.png', legend: 'spawnmap.txt', form: 'indexed', title: 'Spawn map', icon: '🐗', gate: 'bcmaps',
      what: 'which creatures spawn where. White = none (every spawner the entry does not list is off); black = the game decides. One answer per 64 m zone (the pixel nearest the zone\'s spawn point); event spawns are not touched. Every machine reads it (spawning runs where a zone is owned).' },
    veg: { id: 'veg', file: 'vegetationmap.png', legend: 'vegetationmap.txt', form: 'indexed', title: 'Vegetation map', icon: '🌲', gate: 'bcmaps',
      what: 'which plants grow where. +Plant grows in every biome in the zone (decided at the zone\'s centre); -Plant and none stop plants spot by spot. White = none; black = the game decides. Read by the host when zones are generated.' },
    mask: { id: 'mask', file: 'no_spawns_mask.png', aliases: ['nospawns.png'], form: 'grey', title: 'Location exclusion mask', icon: '⛔', gate: 'bcmaps', tint: [239, 68, 68],
      what: 'where no location is placed: above 1% grey (paint it white) keeps every location out (the start temple and the location map\'s pins excepted). Read by the host when locations are generated.' },
    paint: { id: 'paint', file: 'paintmap.png', legend: 'paintmap.txt', form: 'paint', title: 'Paint map', icon: '🖍️', gate: 'bcmaps',
      what: 'the ground paint (the terrain mask): red = dirt, green = cultivated, blue = paved, white = deep snow; alpha below 1 replaces the grass / moss / lava channel (transparent = no grass). The game reads a paint map everywhere: where nothing is painted it says Nothing (no dirt, cultivated or paved ground; the grass, moss and lava stay), which also replaces the Deep North\'s own snow cover. Roads still paint over it; a lava map still decides the Ashlands lava.' },
    moss: { id: 'moss', file: 'mossmap.png', form: 'grey', title: 'Moss map', icon: '🌿', gate: 'bcmaps', tint: [132, 204, 22],
      what: 'the Mistlands ground cover: white = full moss, black = none. With a moss map the Mistlands have moss only where it says so: use Fill to give the whole map a base.' },
    terrain: { id: 'terrain', file: 'terrainmap.png', legend: 'terrainmap.txt', form: 'terrain', title: 'Terrain map', icon: '🧱', gate: 'bcmaps',
      what: 'the ground textures, apart from the biomes: each colour names a ground (Meadows ... Ocean), a paint colour or an Expand World Data biome. Default (black in the built-in legend) = the game\'s own ground.' },
    forest: { id: 'forest', file: 'forestmap.png', form: 'grey', title: 'Forest map', icon: '🌳', gate: 'every', tint: [21, 128, 61],
      what: 'more forest where it is whiter (16-bit grey). How it mixes with the game\'s own forest: Forestmap Multiply and Forestmap Add (World settings > Better Continents keys; both 1 by default: black = no forest). Every world reads it.' }
  };
  const KIND_IDS = Object.keys(KINDS);
  const LEGEND_KINDS = KIND_IDS.filter(k => KINDS[k].legend);
  const isColourKind = (k) => KINDS[k] && KINDS[k].form !== 'grey';
  // the Painter's ready-made paint colours (mask colours the terrain shader knows; Heightmap.m_paintMask*)
  const PAINT_PRESETS = [
    { label: 'Dirt', colour: pack(255, 0, 0, 255) }, { label: 'Cultivated', colour: pack(0, 255, 0, 255) }, { label: 'Paved', colour: pack(0, 0, 255, 255) },
    { label: 'Deep snow', colour: pack(255, 255, 255, 255) }, { label: 'Nothing', colour: OPAQUE_BLACK }, { label: 'Clear vegetation (no grass)', colour: pack(0, 0, 0, 0) }
  ];

  // ---- the engine (world_backdrop.js), asked for lazily: it loads this file while it is itself loading
  let engineRef = null;
  function E() {
    if (engineRef) return engineRef;
    if (typeof BetterWorldsEngine !== 'undefined' && BetterWorldsEngine) return (engineRef = BetterWorldsEngine);
    if (typeof require === 'function') { try { engineRef = require('./world_backdrop.js'); } catch (e) { engineRef = null; } }
    return engineRef;
  }
  const W = () => (E() && E().WorldPalette) || (typeof WorldPalette !== 'undefined' ? WorldPalette : null);

  /** proj.bcMaps, complete: { legends: { spawn, veg, paint, terrain: text | null }, strokes: [{ id, kind, mode, colour?, strength?, radius, points }] }. */
  function mapsOf(proj) {
    const o = (proj && proj.bcMaps && typeof proj.bcMaps === 'object') ? proj.bcMaps : {};
    const legends = {};
    LEGEND_KINDS.forEach(k => { const t = o.legends && o.legends[k]; legends[k] = typeof t === 'string' ? t : null; });
    const strokes = Array.isArray(o.strokes) ? o.strokes.filter(s => s && KINDS[s.kind] && ['paint', 'erase', 'fill'].includes(s.mode) && (s.mode === 'fill' || (Array.isArray(s.points) && s.points.length))) : [];
    return { legends, strokes };
  }
  /** proj.bcMaps made complete in place (for writers). */
  function ensureMaps(proj) {
    const m = mapsOf(proj);
    proj.bcMaps = { legends: m.legends, strokes: (proj.bcMaps && Array.isArray(proj.bcMaps.strokes)) ? proj.bcMaps.strokes : [] };
    return proj.bcMaps;
  }
  const strokeColour = (s) => { const c = s && typeof s.colour === 'string' ? tryParseHex(s.colour) : null; return c === null ? OPAQUE_BLACK : c; };

  // ---- the imported layers (Load from Game, the file import): kept in memory, in browser storage and on the undo stack
  const Store = { layers: {}, version: 0, persisting: null, timer: null, channel: null, tab: 'bcm_' + Math.random().toString(36).slice(2, 10) };
  /** The imported layer of a kind or null: { kind, width, height, px (Uint32Array, colour kinds) | values (Float32Array), worldSize, edgeSize, png, srcWidth, srcHeight, version }. */
  const layerOf = (kind) => Store.layers[kind] || null;

  function _setLayers(layers) {
    const out = {};
    KIND_IDS.forEach(k => { if (layers && layers[k]) out[k] = layers[k]; });
    Store.version++;
    KIND_IDS.forEach(k => { if (out[k]) out[k].version = Store.version; });
    Store.layers = out;
    overlayCache.clear();
  }
  /** Replace the imported layers (undoable with the step the caller snapshotted; saved in browser storage). */
  function setLayers(layers) {
    const eng = E(), before = Object.assign({}, Store.layers);
    if (eng && eng.ProjectStore) {
      const entry = eng.ProjectStore.currentUndoEntry();
      entry.bcmSet = { before: entry.bcmSet ? entry.bcmSet.before : before, after: Object.assign({}, layers || {}) };
    }
    _setLayers(layers);
    schedulePersist();
  }
  /** The undo stack's hook (world_backdrop.js applyUndoEntry): direction 'undo' puts `before` back, 'redo' `after`. */
  function applyUndo(set, direction) {
    if (!set) return;
    _setLayers(direction === 'undo' ? set.before : set.after);
    clearTimeout(Store.timer); Store.timer = null;
    persist();
  }
  /** A new world: no imported maps. */
  function reset() { if (KIND_IDS.some(k => Store.layers[k])) setLayers(null); }

  function schedulePersist() {
    clearTimeout(Store.timer);
    Store.timer = setTimeout(() => { Store.timer = null; persist(); }, 500);
  }
  function persist() {
    const eng = E();
    const tg = eng && eng.TerrainGenerator;
    if (!tg || typeof tg.openDB !== 'function') return Promise.resolve(false);
    const prev = Store.persisting || Promise.resolve();
    const layers = Store.layers;
    const p = prev.catch(() => {}).then(async () => {
      try {
        const db = await tg.openDB();
        if (!db) return false;
        const tx = db.transaction('maps', 'readwrite'), store = tx.objectStore('maps');
        const rec = { format: 1, ts: Date.now(), kinds: {} };
        let any = false;
        KIND_IDS.forEach(k => {
          const L = layers[k];
          if (!L) return;
          any = true;
          const arr = L.px || L.values;
          rec.kinds[k] = { width: L.width, height: L.height, colour: !!L.px, data: arr.buffer.slice(arr.byteOffset, arr.byteOffset + arr.byteLength),
            png: L.png ? L.png.buffer.slice(L.png.byteOffset, L.png.byteOffset + L.png.byteLength) : null, worldSize: L.worldSize, edgeSize: L.edgeSize,
            srcWidth: L.srcWidth, srcHeight: L.srcHeight, name: L.name || null };
        });
        if (any) store.put(rec, 'bc_maps'); else store.delete('bc_maps');
        await new Promise((resolve, reject) => { tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('transaction aborted')); });
        if (Store.channel) { try { Store.channel.postMessage({ type: 'BCM_UPDATED', tab: Store.tab, ts: Date.now() }); } catch (e) { /* no channel */ } }
        return true;
      } catch (err) {
        console.warn('Could not save the Better Continents maps to browser storage:', err);
        if (eng.engineToast) eng.engineToast('Could not save the spawn / vegetation / paint / terrain / moss / mask / forest maps to browser storage: ' + (err && err.message ? err.message : err), 'error');
        return false;
      }
    });
    Store.persisting = p;
    p.then(() => { if (Store.persisting === p) Store.persisting = null; }, () => { if (Store.persisting === p) Store.persisting = null; });
    return p;
  }
  /** Read the layers back from browser storage (page load, another tab changed them). */
  async function restore() {
    const eng = E();
    const tg = eng && eng.TerrainGenerator;
    if (!tg || typeof tg.openDB !== 'function') return;
    try {
      const db = await tg.openDB();
      if (!db) return;
      const res = await new Promise((resolve) => {
        const req = db.transaction('maps', 'readonly').objectStore('maps').get('bc_maps');
        req.onsuccess = () => resolve(req.result); req.onerror = () => resolve(null);
      });
      const out = {};
      if (res && res.format === 1 && res.kinds) {
        KIND_IDS.forEach(k => {
          const r = res.kinds[k];
          if (!r || !r.data) return;
          const arr = r.colour ? new Uint32Array(r.data) : new Float32Array(r.data);
          if (arr.length !== r.width * r.height) return;
          out[k] = { kind: k, width: r.width, height: r.height, [r.colour ? 'px' : 'values']: arr, png: r.png ? new Uint8Array(r.png) : null, worldSize: r.worldSize,
            edgeSize: r.edgeSize, srcWidth: r.srcWidth || r.width, srcHeight: r.srcHeight || r.height, name: r.name || null, version: 0 };
        });
      }
      const had = KIND_IDS.some(k => Store.layers[k]);
      _setLayers(out);
      if ((had || Object.keys(out).length) && eng.ProjectStore) eng.ProjectStore.notify();      // the pages redraw (their cards listen)
    } catch (err) { console.warn('Could not restore the Better Continents maps from browser storage:', err); }
  }

  /** True when the project has content for a map: an imported layer or a brush stroke. */
  const content = (kind, proj) => !!Store.layers[kind] || mapsOf(proj || (E() && E().ProjectStore.get())).strokes.some(s => s.kind === kind);
  /** True when a brush stroke changes the imported layer. */
  const touched = (kind, proj) => mapsOf(proj || (E() && E().ProjectStore.get())).strokes.some(s => s.kind === kind);
  /** The legend file's text the project has for a kind (null: no file). */
  const legendText = (kind, proj) => KINDS[kind] && KINDS[kind].legend ? mapsOf(proj || (E() && E().ProjectStore.get())).legends[kind] : null;

  /** The colour "erase" paints: opaque black (spawn and vegetation: nothing; paint: Nothing), for terrain the image colour of the legend's first Default entry. */
  function eraseColour(kind, proj) {
    if (kind !== 'terrain') return OPAQUE_BLACK;
    const L = parseTerrainLegend(legendText('terrain', proj));
    const d = L.entries.find(e => e.kind === 'default');
    return d ? d.image >>> 0 : OPAQUE_BLACK;
  }

  // the brush's falloff for the grey maps (soft edge over the outer half); the colour maps take a hard edge (no new colours along a stroke)
  const softWeight = (d, r) => d >= r ? 0 : (d <= r * 0.5 ? 1 : 0.5 + 0.5 * Math.cos(Math.PI * (d - r * 0.5) / (r * 0.5)));
  function distToSeg(px, pz, ax, az, bx, bz) {
    const dx = bx - ax, dz = bz - az, l2 = dx * dx + dz * dz;
    let t = l2 > 0 ? ((px - ax) * dx + (pz - az) * dz) / l2 : 0;
    t = t < 0 ? 0 : (t > 1 ? 1 : t);
    const x = ax + t * dx - px, z = az + t * dz - pz;
    return Math.sqrt(x * x + z * z);
  }
  const ptXZ = (p) => [Number(p && (p.x !== undefined ? p.x : p[0])) || 0, Number(p && (p.z !== undefined ? p.z : p[1])) || 0];

  /**
   * A map's grid over the project's map square (2 x (World Size + Edge Size)), G x G, corner convention, row 0 = north: Uint32Array of packed colours (colour
   * kinds; the erase colour where nothing is) or Float32Array 0..1 (grey). The imported layer (nearest pixel, placed by its own World Size / Edge Size), then the
   * brush strokes in order.
   */
  function grid(kind, state, G, proj) {
    proj = proj || E().ProjectStore.get();
    const colour = isColourKind(kind);
    const R = Number(state.worldSize) || 10000, Ed = Number(state.edgeSize) || 0, side = 2 * (R + Ed);
    const out = colour ? new Uint32Array(G * G) : new Float32Array(G * G);
    const erase = colour ? eraseColour(kind, proj) : 0;
    if (colour) out.fill(erase);
    const L = Store.layers[kind];
    if (L) {
      const src = L.px || L.values, s = 2 * (L.worldSize + L.edgeSize);
      for (let py = 0; py < G; py++) {
        const wz = (0.5 - py / (G - 1)) * side, v = 0.5 - wz / s;
        if (!(v >= 0 && v <= 1)) continue;
        const row = Math.min(L.height - 1, Math.round(v * (L.height - 1))) * L.width;
        for (let px = 0; px < G; px++) {
          const wx = (px / (G - 1) - 0.5) * side, u = wx / s + 0.5;
          if (u >= 0 && u <= 1) out[py * G + px] = src[row + Math.min(L.width - 1, Math.round(u * (L.width - 1)))];
        }
      }
    }
    const toPx = (wx) => (wx / side + 0.5) * (G - 1), toPy = (wz) => (0.5 - wz / side) * (G - 1);
    for (const s of mapsOf(proj).strokes) {
      if (s.kind !== kind) continue;
      const str = Math.min(1, Math.max(0, Number(s.strength) || 0));
      if (s.mode === 'fill') {
        if (colour) out.fill(strokeColour(s)); else out.fill(str);
        continue;
      }
      const r = Math.max(1, Number(s.radius) || 450), paintC = colour ? (s.mode === 'erase' ? erase : strokeColour(s)) : 0;
      const pts = s.points.map(ptXZ);
      const segs = pts.length === 1 ? [[pts[0], pts[0]]] : pts.slice(1).map((p, j) => [pts[j], p]);
      const touchedW = colour ? null : new Map();
      for (const [a, b] of segs) {
        const x0 = Math.max(0, Math.floor(toPx(Math.min(a[0], b[0]) - r))), x1 = Math.min(G - 1, Math.ceil(toPx(Math.max(a[0], b[0]) + r)));
        const y0 = Math.max(0, Math.floor(toPy(Math.max(a[1], b[1]) + r))), y1 = Math.min(G - 1, Math.ceil(toPy(Math.min(a[1], b[1]) - r)));
        for (let py = y0; py <= y1; py++) {
          const wz = (0.5 - py / (G - 1)) * side;
          for (let px = x0; px <= x1; px++) {
            const wx = (px / (G - 1) - 0.5) * side, d = distToSeg(wx, wz, a[0], a[1], b[0], b[1]);
            if (colour) { if (d <= r) out[py * G + px] = paintC; continue; }
            const w = softWeight(d, r);
            if (w <= 0) continue;
            const i = py * G + px, prev = touchedW.get(i);
            if (prev === undefined || w > prev) touchedW.set(i, w);
          }
        }
      }
      if (touchedW) touchedW.forEach((w, i) => {
        if (s.mode === 'erase') out[i] = out[i] * (1 - w * (str || 1));
        else if (str > 0) out[i] = Math.max(out[i], str * w);
      });
    }
    return out;
  }

  /** A grey grid as 16-bit grey PNG bytes. */
  async function encodeGrey16(G, g) {
    const vals = new Uint16Array(G * G);
    for (let i = 0; i < vals.length; i++) vals[i] = Math.round(Math.max(0, Math.min(1, g[i])) * 65535);
    return E().PngCodec.encode(G, G, vals, 'gray16');
  }

  /**
   * One map's files for the game: { name, data (PNG bytes), legend: { name, text } | null, note } or null when the project has nothing for it. An imported map
   * nothing changed goes back byte for byte (under the name it came with); anything else is written at `resolution` over the project's square.
   */
  async function exportKind(kind, state, proj, opts) {
    proj = proj || E().ProjectStore.get();
    if (!content(kind, proj)) return null;
    const K = KINDS[kind], L = Store.layers[kind], res = (opts && opts.resolution) || 2048;
    const sameSquare = L && Math.round(L.worldSize) === Math.round(state.worldSize) && Math.round(L.edgeSize) === Math.round(state.edgeSize || 0);
    let data, note = null;
    if (L && L.png && sameSquare && !touched(kind, proj)) data = L.png;
    else {
      const g = grid(kind, state, res, proj);
      data = isColourKind(kind) ? await encodeColourPng(res, res, g, E().PngCodec.zlibDeflate) : await encodeGrey16(res, g);
      if (L) note = K.file + ' was re-sampled at ' + res + ' x ' + res + ' to include what changed here.';
    }
    const t = legendText(kind, proj);
    return { name: K.file, data, legend: K.legend && t !== null ? { name: K.legend, text: t } : null, note };
  }

  /** Every map the project has: { files: [{ name, data }], texts: [{ name, text }], notes, kinds } (GameExport.hazardMaps carries them). */
  async function exportFiles(state, proj, opts) {
    proj = proj || E().ProjectStore.get();
    const out = { files: [], texts: [], notes: [], kinds: [] };
    for (const kind of KIND_IDS) {
      const r = await exportKind(kind, state, proj, opts);
      if (!r) continue;
      out.files.push({ name: r.name, data: r.data });
      if (r.legend) out.texts.push(r.legend);
      if (r.note) out.notes.push(r.note);
      out.kinds.push(kind);
    }
    const bcmaps = out.kinds.filter(k => KINDS[k].gate === 'bcmaps').map(k => KINDS[k].file);
    if (bcmaps.length) out.notes.push(bcmaps.join(', ') + (bcmaps.length === 1 ? ' is' : ' are') + ' read by worlds created by BetterWorlds 0.11.2 or later (maps_worldgen.json BcMaps); an older world ignores ' + (bcmaps.length === 1 ? 'it' : 'them') + '.');
    const wf = proj && proj.worldFlags;
    if (bcmaps.length && wf && wf.BcMaps === false) out.notes.push('This project was loaded from a world made before 0.11.2: that world ignores ' + bcmaps.join(', ') + '. New worlds made from the templates read them.');
    return out;
  }

  /**
   * PNG bytes -> a layer: colour kinds as the game reads the picture (any PNG to 8-bit RGBA: grey g,g,g,255, 16-bit colour reduced as ImageSharp does), grey
   * kinds by BT.709 luminance; at most 2048 px a side (nearest pixel), placed by heightmap.cfg's World Size / Edge Size (`footprint`).
   */
  async function decodePng(kind, bytes, footprint, name) {
    const u8 = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const PngCodec = E().PngCodec;
    const png = await PngCodec.decode(u8);
    if (!png) throw new Error((name || KINDS[kind].file) + ' is not a PNG this studio can read (it must be a non-interlaced PNG)');
    const MAXD = 2048, k = Math.min(1, MAXD / Math.max(png.width, png.height));
    const dw = Math.max(1, Math.round(png.width * k)), dh = Math.max(1, Math.round(png.height * k));
    const colour = isColourKind(kind);
    const out = colour ? new Uint32Array(dw * dh) : new Float32Array(dw * dh), c = [0, 0, 0, 255];
    for (let dy = 0; dy < dh; dy++) {
      const y = Math.min(png.height - 1, Math.floor((dy + 0.5) * png.height / dh));
      for (let dx = 0; dx < dw; dx++) {
        const x = Math.min(png.width - 1, Math.floor((dx + 0.5) * png.width / dw));
        rgbaAt(png, x, y, c);
        out[dy * dw + dx] = colour ? pack(c[0], c[1], c[2], c[3])
          : ((png.colorType === 0 || png.colorType === 4) ? PngCodec.sample(png, x, y, 0) : (c[0] * 0.2126 + c[1] * 0.7152 + c[2] * 0.0722) / 255);
      }
    }
    const f = footprint || {};
    return { kind, width: dw, height: dh, [colour ? 'px' : 'values']: out, worldSize: Number(f.worldSize) > 0 ? Number(f.worldSize) : 10000,
      edgeSize: Number.isFinite(Number(f.edgeSize)) && Number(f.edgeSize) >= 0 ? Number(f.edgeSize) : 500, png: u8.slice(), srcWidth: png.width, srcHeight: png.height,
      name: name || KINDS[kind].file, version: 0 };
  }
  // ImageSharp's 16 -> 8 bit: ((v * 255) + 32895) >> 16
  const down16 = (v) => ((v * 255) + 32895) >> 16;
  function rgbaAt(png, x, y, out) {
    const { data, stride, bitDepth, colorType, channels } = png;
    const ch = (c) => {
      if (bitDepth === 8) return data[y * stride + x * channels + c];
      if (bitDepth === 16) { const i = y * stride + (x * channels + c) * 2; return down16((data[i] << 8) | data[i + 1]); }
      const bit = (x * channels + c) * bitDepth, byte = data[y * stride + (bit >> 3)], v = (byte >> (8 - bitDepth - (bit & 7))) & ((1 << bitDepth) - 1);
      return colorType === 3 ? v : Math.round(v * 255 / ((1 << bitDepth) - 1));
    };
    if (colorType === 3) {
      const idx = ch(0), p = png.palette || new Uint8Array(768);
      out[0] = p[idx * 3] || 0; out[1] = p[idx * 3 + 1] || 0; out[2] = p[idx * 3 + 2] || 0; out[3] = 255;
    } else if (colorType === 0 || colorType === 4) {
      out[0] = out[1] = out[2] = ch(0); out[3] = colorType === 4 ? ch(1) : 255;
    } else {
      out[0] = ch(0); out[1] = ch(1); out[2] = ch(2); out[3] = colorType === 6 ? ch(3) : 255;
    }
    return out;
  }

  /**
   * The maps of a world from the launcher (Load from Game): binary (name -> base64), text (name -> text). Decoded before the project is touched.
   * Returns { layers, legends, notes, any }.
   */
  async function decodeFromGame(binary, text, footprint, b64ToBytes) {
    const res = { layers: {}, legends: {}, notes: [], any: false };
    const findKey = (obj, name) => Object.keys(obj || {}).find(k => k.toLowerCase() === name.toLowerCase());
    for (const kind of KIND_IDS) {
      const K = KINDS[kind];
      const names = [K.file].concat(K.aliases || []);
      const key = names.map(n => findKey(binary, n)).find(Boolean);
      if (key) {
        try {
          res.layers[kind] = await decodePng(kind, b64ToBytes(binary[key]), footprint, key);
          res.notes.push(key + ' ' + res.layers[kind].srcWidth + 'x' + res.layers[kind].srcHeight + ' (' + K.title.toLowerCase() + '; sent back unchanged unless you paint over it)');
          res.any = true;
        } catch (e) { res.notes.push(key + ' could not be read here (' + (e && e.message ? e.message : e) + '): left out'); }
      }
      if (K.legend) {
        const tk = findKey(text, K.legend);
        res.legends[kind] = tk ? String(text[tk]) : null;
        if (tk) { res.any = true; if (!key) res.notes.push(K.legend + ' without ' + K.file + ': kept, but the game uses a legend only with its picture'); }
      }
    }
    return res;
  }
  /** Put decoded maps into the project (the caller snapshotted and saves): legends and layers replace the project's; brush strokes are dropped. */
  function applyDecoded(dec, proj) {
    const m = ensureMaps(proj);
    LEGEND_KINDS.forEach(k => { m.legends[k] = dec.legends[k] !== undefined ? dec.legends[k] : null; });
    m.strokes = [];
    if (Object.keys(dec.layers).length || KIND_IDS.some(k => Store.layers[k])) setLayers(dec.layers);
  }
  /**
   * The file import (picked files or a dropped folder, a Better Continents export's sources/ too): the same maps by their standard names. A name found twice
   * takes the shallowest file. Returns { layers, legends, notes, any } (any false: nothing of these maps in the files; then the project keeps its own).
   */
  async function decodeFiles(files, footprint) {
    const list = Array.from(files || []);
    const depth = (f) => String(f.webkitRelativePath || f.name || '').split('/').length;
    const pick = (name) => list.filter(f => String(f.name).toLowerCase() === name.toLowerCase()).sort((a, b) => depth(a) - depth(b))[0] || null;
    const binary = {}, text = {}, files2 = {};
    for (const kind of KIND_IDS) {
      const K = KINDS[kind];
      for (const n of [K.file].concat(K.aliases || [])) { const f = pick(n); if (f) { files2[n] = f; break; } }
      if (K.legend) { const f = pick(K.legend); if (f) text[K.legend] = await f.text(); }
    }
    for (const n of Object.keys(files2)) binary[n] = new Uint8Array(await files2[n].arrayBuffer());
    return decodeFromGame(binary, text, footprint, (b) => b);
  }

  /**
   * biomemap.txt beside an imported biomemap.png (Better Continents' biome legend, matrix 3.1): its Expand World Data biomes become the project's EWD swatches
   * and biomemap_names.json, and the picture is recoloured with Better Continents' own rule where the legend uses other colours. bm = { width, height, rgba }
   * (recoloured in place). Returns { notes, names (biomemap_names.json object or null), changed }.
   */
  function applyBiomeLegend(bm, legendTextIn) {
    const notes = [];
    const legend = parseBiomeLegend(legendTextIn);
    const pal = W();
    const altRgbs = new Set(((pal && pal.altSwatches) || []).map(a => a.rgbInt));
    const plan = biomePlan(legend, altRgbs);
    // the Studio's own rule for EWD colours (ewd.js assignColours: 20 RGB units from the base and alt colours) keeps a colour only when it is safe there too
    const lib = ewdLibrary();
    if (lib && plan.ewd.length && typeof lib.assignColours === 'function') {
      const reserved = BIOME_VANILLA.filter(v => v[0] !== 'None').map(v => [(v[1] >> 16) & 255, (v[1] >> 8) & 255, v[1] & 255]);
      altRgbs.forEach(c => reserved.push([(c >> 16) & 255, (c >> 8) & 255, c & 255]));
      const keep = {};
      plan.ewd.forEach(e => { keep[e.name.toLowerCase()] = [(e.rgb >> 16) & 255, (e.rgb >> 8) & 255, e.rgb & 255]; });
      const got = lib.assignColours(plan.ewd.map(e => ({ name: e.name, mapColor: null })), reserved, keep);
      plan.ewd.forEach(e => {
        const c = got.get(e.name.toLowerCase());
        if (!c) return;
        const rgb = (c[0] << 16) | (c[1] << 8) | c[2];
        if (rgb === e.rgb) return;
        const i = legend.colors.findIndex(x => !x.vanilla && x.key === e.name);
        if (i >= 0) plan.output[i] = rgb;
        notes.push('biomemap.txt: ' + e.name + '\'s colour ' + hex6(e.rgb) + ' is too close to a biome or alt-biome colour for the Studio; it becomes ' + hex6(rgb));
        e.rgb = rgb;
        plan.recolourReason = plan.recolourReason || 'an Expand World Data colour moved';
      });
    }
    legend.errors.forEach(e => notes.push('biomemap.txt: ' + e));
    let changed = 0;
    if (plan.recolourReason && bm && bm.rgba) {
      changed = recolourBiomePixels(bm.rgba, legend, plan);
      notes.push('biomemap.png recoloured to BetterWorlds\' colours (' + changed.toLocaleString('en-US') + ' pixels): ' + plan.recolourReason);
    }
    const names = plan.ewd.length ? { version: 1, biomes: plan.ewd.map(e => ({ rgb: [(e.rgb >> 16) & 255, (e.rgb >> 8) & 255, e.rgb & 255], name: e.name })) } : null;
    if (names) notes.push('biomemap.txt names ' + plan.ewd.length + ' Expand World Data biome(s): ' + plan.ewd.map(e => e.name).join(', ') + ' (they become the project\'s EWD swatches and biomemap_names.json)');
    return { notes, names, changed };
  }
  function ewdLibrary() {
    if (typeof BetterWorldsEWD !== 'undefined' && BetterWorldsEWD) return BetterWorldsEWD;
    if (typeof require === 'function') { try { return require('./ewd.js'); } catch (e) { return null; } }
    return null;
  }

  /** The heightmap record of PNG bytes (async: a zTXt chunk inflates): { amount, sea } or null. */
  async function heightmapRecordOf(bytes) {
    const eng = E();
    return heightmapRecord(await pngTexts(bytes, eng && eng.PngCodec ? eng.PngCodec.zlibInflate : null));
  }
  /**
   * The file import of a heightmap.png with Better Continents' record (matrix 7.9): { record, amount, sla, notes }. amount / sla are the record's values for
   * a cfg that has no Heightmap Amount / Sea Level Adjustment (null: the cfg has its own); a cfg that says other values keeps them, with a warning (the land
   * would sit higher or lower than it was made). cfgGame: the parsed cfg's game part ({ heightmapAmount, seaLevelAdjustment }) or null.
   */
  async function heightmapRecordImport(bytes, cfgGame) {
    const rec = await heightmapRecordOf(bytes);
    const out = { record: rec, amount: null, sla: null, notes: [] };
    if (!rec) return out;
    const g = cfgGame || {}, hasA = g.heightmapAmount !== undefined, hasS = g.seaLevelAdjustment !== undefined;
    const f = (v) => String(+Number(v).toPrecision(7));
    if (!hasA) out.amount = rec.amount;
    if (!hasS) out.sla = rec.sea;
    if (!hasA || !hasS) out.notes.push('heightmap.png was exported for Heightmap Amount ' + f(rec.amount) + ' and Sea Level Adjustment ' + f(rec.sea) + ' (its Better Continents record): ' +
      (!hasA && !hasS ? 'both taken' : (!hasA ? 'the amount taken' : 'the sea level taken')) + ', the cfg had ' + (!hasA && !hasS ? 'neither' : 'no ' + (!hasA ? 'Heightmap Amount' : 'Sea Level Adjustment')));
    const a = hasA ? g.heightmapAmount : rec.amount, s = hasS ? g.seaLevelAdjustment : rec.sea;
    if (!recordMatches(rec, a, s)) out.notes.push('⚠ heightmap.png was made by a world export for Heightmap Amount ' + f(rec.amount) + ' and Sea Level Adjustment ' + f(rec.sea) +
      ', but the cfg reads it at Heightmap Amount ' + f(a) + ' and Sea Level Adjustment ' + f(s) + ', so its land is not at the heights it was made for. The export\'s export.cfg has the settings it needs.');
    return out;
  }
  /**
   * The file import of a Better Continents cfg (export.cfg or its BepInEx config): its alt-biome keys go into the project's altbiomes.json options
   * (proj.altBiomes), and the lines carried leave the cfg's kept lines (they would otherwise be written back into heightmap.cfg, where nothing reads them).
   * Returns the notes.
   */
  function applyAltKeys(cfgText, proj, fileName) {
    const eng = E(), r = altOptionsFromCfg(cfgText), notes = r.notes.slice();
    if (!r.options || !eng) return notes;
    proj.altBiomes = eng.normalizeAltOptions(Object.assign(eng.altOptionDefaults(), r.options));
    notes.push('alt biomes from ' + (fileName || 'the cfg') + ' into altbiomes.json: ' + r.said.join(', '));
    const st = eng.WorldState.get(), kept = (st.cfgPassthrough || []).filter(q => r.consumed.indexOf(String(q.key).toLowerCase().replace(/\s+/g, ' ')) < 0);
    if (kept.length !== (st.cfgPassthrough || []).length) eng.WorldState.set({ cfgPassthrough: kept.length ? kept : null });
    return notes;
  }

  // ---------------------------------------------------------------------------------------------------------------
  // 7. The page side: overlay, brush, card
  // ---------------------------------------------------------------------------------------------------------------
  const overlayCache = new Map();
  const OVERLAY_GRID = 512;
  const UI = { overlay: {}, selected: {}, mode: {}, armed: null, live: null, pages: [] };
  KIND_IDS.forEach(k => { UI.overlay[k] = true; UI.mode[k] = 'paint'; });

  function strokeSig(proj, kind) {
    const m = mapsOf(proj), s = m.strokes.filter(x => x.kind === kind);
    return s.length + ':' + s.reduce((a, x) => a + (x.points ? x.points.length : 0), 0) + ':' + (s.length ? s[s.length - 1].id : '') + ':' + (kind === 'terrain' ? (m.legends.terrain || '').length : '');
  }
  /** An offscreen canvas of a map's overlay (G x G over the map square), cached on what it depends on. null when the map has no content or there is no document. */
  function overlayCanvas(kind, state, proj) {
    if (typeof document === 'undefined') return null;
    proj = proj || E().ProjectStore.get();
    if (!content(kind, proj)) return null;
    const L = Store.layers[kind];
    const key = [kind, L ? L.version : 0, strokeSig(proj, kind), state.worldSize, state.edgeSize].join('|');
    const hit = overlayCache.get(kind);
    if (hit && hit.key === key) return hit.canvas;
    const G = OVERLAY_GRID, g = grid(kind, state, G, proj), K = KINDS[kind];
    const cv = document.createElement('canvas');
    cv.width = G; cv.height = G;
    const cx = cv.getContext('2d'), img = cx.createImageData(G, G), d = img.data;
    const erase = isColourKind(kind) ? eraseColour(kind, proj) : 0;
    for (let i = 0; i < G * G; i++) {
      const o = i * 4;
      if (isColourKind(kind)) {
        const p = g[i] >>> 0;
        if (p === erase || p === OPAQUE_BLACK) continue;
        const c = unpack(p);
        if (kind === 'paint' && c[3] < 255 && c[0] + c[1] + c[2] === 0) { d[o] = d[o + 1] = d[o + 2] = 40; d[o + 3] = 150; continue; }      // clear vegetation
        d[o] = c[0]; d[o + 1] = c[1]; d[o + 2] = c[2]; d[o + 3] = (p === WHITE && K.form === 'indexed') ? 120 : 160;
      } else {
        const v = g[i];
        if (kind === 'mask') { if (v > 0.01) { d[o] = K.tint[0]; d[o + 1] = K.tint[1]; d[o + 2] = K.tint[2]; d[o + 3] = 120 + Math.round(60 * Math.min(1, v)); } continue; }
        if (v <= 0) continue;
        d[o] = K.tint[0]; d[o + 1] = K.tint[1]; d[o + 2] = K.tint[2]; d[o + 3] = Math.round(30 + 170 * Math.min(1, v));
      }
    }
    cx.putImageData(img, 0, 0);
    overlayCache.set(kind, { key, canvas: cv });
    return cv;
  }

  /**
   * Draw the overlays of `kinds` (the ones switched on) and the stroke being drawn. toScreen(wx, wz) -> { sx, sy } (or [sx, sy]) in the canvas' own pixels.
   */
  function drawOverlay(ctx, kinds, toScreen, state) {
    const eng = E();
    if (!ctx || !eng) return;
    state = state || eng.WorldState.get();
    const proj = eng.ProjectStore.get();
    const T = (Number(state.worldSize) || 10000) + (Number(state.edgeSize) || 0);
    const sc = (wx, wz) => { const p = toScreen(wx, wz); return Array.isArray(p) ? { sx: p[0], sy: p[1] } : p; };
    const a = sc(-T, T), b = sc(T, -T), c = sc(0, 0), e = sc(T, 0);
    const rad = Math.abs(e.sx - c.sx);
    for (const kind of kinds) {
      if (!KINDS[kind] || !UI.overlay[kind]) continue;
      const cv = overlayCanvas(kind, state, proj);
      if (!cv) continue;
      ctx.save();
      ctx.beginPath(); ctx.arc(c.sx, c.sy, rad, 0, Math.PI * 2); ctx.clip();
      ctx.imageSmoothingEnabled = !isColourKind(kind);
      ctx.drawImage(cv, a.sx, a.sy, b.sx - a.sx, b.sy - a.sy);
      ctx.restore();
    }
    const live = UI.live;
    if (live && kinds.includes(live.kind) && live.stroke.points.length) {
      const s = live.stroke, rpx = Math.max(2, Math.abs(sc(s.radius, 0).sx - c.sx));
      ctx.save();
      ctx.lineCap = 'round'; ctx.lineJoin = 'round';
      ctx.globalAlpha = s.mode === 'erase' ? 0.35 : 0.55;
      const col = s.mode === 'erase' ? '#94a3b8' : (isColourKind(s.kind) ? cssOf(strokeColour(s)) : 'rgb(' + KINDS[s.kind].tint.join(',') + ')');
      ctx.strokeStyle = ctx.fillStyle = col;
      ctx.lineWidth = rpx * 2;
      const p0 = sc(s.points[0].x, s.points[0].z);
      ctx.beginPath();
      if (s.points.length === 1) { ctx.arc(p0.sx, p0.sy, rpx, 0, Math.PI * 2); ctx.fill(); }
      else { ctx.moveTo(p0.sx, p0.sy); s.points.slice(1).forEach(p => { const q = sc(p.x, p.z); ctx.lineTo(q.sx, q.sy); }); ctx.stroke(); }
      ctx.restore();
    }
  }

  /** The colour (colour kinds) the brush paints for a kind: the swatch the card selected, else the first sensible one. */
  function brushColour(kind, proj) {
    if (UI.selected[kind] !== undefined && UI.selected[kind] !== null) return UI.selected[kind] >>> 0;
    const sw = swatches(kind, proj);
    const first = sw.find(s => !s.erase);
    return first ? first.colour : WHITE;
  }

  /**
   * Paint on a page's canvas while a map's brush is armed. cfg: { kind() -> the armed kind or null, toWorld(sx, sy) -> { wx, wz } (canvas pixels),
   * radius() -> m, strength() -> 0..1, redraw() }. The page's own mouse handling is skipped for that press (capture phase); panning (middle button, Alt /
   * Shift / Space) is left to the page.
   */
  function attachPainter(canvas, cfg) {
    if (!canvas || typeof window === 'undefined') return null;
    let spaceDown = false;
    window.addEventListener('keydown', (e) => { if (e.code === 'Space') spaceDown = true; });
    window.addEventListener('keyup', (e) => { if (e.code === 'Space') spaceDown = false; });
    window.addEventListener('blur', () => { spaceDown = false; });
    const toCanvas = (e) => { const r = canvas.getBoundingClientRect(); return [(e.clientX - r.left) * (canvas.width / r.width), (e.clientY - r.top) * (canvas.height / r.height)]; };
    const world = (e) => { const c = toCanvas(e), w = cfg.toWorld(c[0], c[1]); return Array.isArray(w) ? { wx: w[0], wz: w[1] } : w; };
    const eng = E();
    canvas.addEventListener('mousedown', (e) => {
      const kind = cfg.kind();
      if (!kind || !KINDS[kind] || e.button !== 0 || e.altKey || e.shiftKey || spaceDown || window.__bwSpaceDown) return;
      e.stopImmediatePropagation();
      e.preventDefault();
      const proj = eng.ProjectStore.get(), mode = UI.mode[kind] || 'paint', w = world(e);
      const radius = Math.max(1, Number(cfg.radius()) || 450), strength = Math.min(1, Math.max(0.01, Number(cfg.strength()) || 1));
      const stroke = { id: 'bcm_' + Date.now() + '_' + Math.floor(Math.random() * 1000), kind, mode, radius, points: [{ x: Math.round(w.wx), z: Math.round(w.wz) }] };
      if (isColourKind(kind)) { if (mode !== 'erase') stroke.colour = hexOf(brushColour(kind, proj)).padEnd(8, 'F'); }
      else stroke.strength = strength;
      if (mode === 'fill') {
        stroke.points = [];
        eng.ProjectStore.snapshot();
        ensureMaps(proj).strokes.push(stroke);
        eng.ProjectStore.save();
        cfg.redraw();
        return;
      }
      UI.live = { kind, stroke, canvas, spacing: Math.max(10, radius * 0.25) };
      cfg.redraw();
    }, true);
    window.addEventListener('mousemove', (e) => {
      const live = UI.live;
      if (!live || live.canvas !== canvas) return;
      const w = world(e), pts = live.stroke.points, last = pts[pts.length - 1];
      if (Math.hypot(w.wx - last.x, w.wz - last.z) >= live.spacing) { pts.push({ x: Math.round(w.wx), z: Math.round(w.wz) }); cfg.redraw(); }
    });
    window.addEventListener('mouseup', () => {
      const live = UI.live;
      if (!live || live.canvas !== canvas) return;
      UI.live = null;
      eng.ProjectStore.snapshot();
      ensureMaps(eng.ProjectStore.get()).strokes.push(live.stroke);
      eng.ProjectStore.save();
      cfg.redraw();
    });
    const page = { canvas, cfg };
    UI.pages.push(page);
    return page;
  }

  /**
   * The swatches a map's brush offers: [{ colour, label, hint, erase?, line? }]. indexed: white = none, then the legend's entries (the last entry of a colour is
   * the one the game uses); paint: the mask colours the terrain shader knows, then the legend's image colours; terrain: the legend's entries (the built-in one
   * without a file).
   */
  function swatches(kind, proj) {
    proj = proj || E().ProjectStore.get();
    const K = KINDS[kind], out = [];
    if (!K || K.form === 'grey') return out;
    const text = legendText(kind, proj);
    if (K.form === 'indexed') {
      const L = parseSpawnLegend(text);
      const lastOf = new Map();
      L.colours.forEach((c, i) => lastOf.set(c >>> 0, i));
      if (lastOf.get(WHITE) === 0) out.push({ colour: WHITE, label: 'none', hint: 'White: every spawner / plant this area\'s entry does not list is off (Better Continents\' entry 0)' });
      for (let i = 1; i < L.colours.length; i++) {
        const c = L.colours[i] >>> 0;
        if (c === OPAQUE_BLACK || lastOf.get(c) !== i) continue;
        out.push({ colour: c, label: L.entries[i].data || '(empty)', hint: hexOf(c) + ': ' + L.entries[i].data, line: L.lineOf[i] });
      }
    } else if (K.form === 'paint') {
      PAINT_PRESETS.forEach(p => out.push({ colour: p.colour, label: p.label, hint: 'mask ' + hexOf(p.colour) + ' (the pixel\'s own colour: no legend line needed)' }));
      parsePaintLegend(text).entries.forEach(e => { if (!out.some(s => s.colour === (e.image >>> 0))) out.push({ colour: e.image >>> 0, label: '→ ' + hexOf(e.target), hint: 'legend: ' + hexOf(e.image) + ' paints mask ' + hexOf(e.target) }); });
    } else {
      parseTerrainLegend(text).entries.forEach(e => out.push({ colour: e.image >>> 0, label: e.kind === 'colour' ? e.targetText : (GROUND_LABEL[e.ground] || e.targetText),
        hint: e.kind === 'default' ? 'Default: the game\'s own ground' : (e.maybeEwd ? 'Expand World Data biome ' + e.targetText + ': its ground' : e.targetText + ' (' + hexOf(e.image) + ')'), erase: e.kind === 'default' }));
    }
    return out;
  }

  /** The project's Expand World Data biome names (EWD swatches: loaded files and painted names): [{ name, low }]. */
  function ewdBiomes() {
    const pal = W();
    const list = ((pal && pal.paintSwatches) || []).filter(sw => sw && sw.ewd && sw.ewd.name);
    const seen = new Set(), out = [];
    list.forEach(sw => { const low = String(sw.ewd.name).toLowerCase(); if (!seen.has(low)) { seen.add(low); out.push({ name: sw.ewd.name, low, missing: !!sw.ewd.missing }); } });
    return out;
  }
  /** A colour the legend does not use yet (not black, not white), for a new entry. */
  function freeColour(kind, proj) {
    const used = new Set(swatches(kind, proj).map(s => s.colour >>> 0));
    used.add(OPAQUE_BLACK); used.add(WHITE);
    for (let i = 0; i < 4096; i++) {
      const h = (i * 137.508) % 360, s = 0.75, v = 0.55 + ((i * 7) % 4) * 0.12;
      const k6 = Math.floor(h / 60), f = h / 60 - k6, p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
      const rgb = [[v, t, p], [q, v, p], [p, v, t], [p, q, v], [t, p, v], [v, p, q]][k6 % 6].map(x => Math.round(Math.min(1, x) * 255));
      const c = pack(rgb[0], rgb[1], rgb[2], 255);
      if (!used.has(c)) return c;
    }
    return pack(18, 52, 86, 255);
  }

  /** Change a legend (undoable). text null = no legend file. */
  function setLegend(kind, text) {
    const eng = E(), proj = eng.ProjectStore.get();
    eng.ProjectStore.snapshot();
    ensureMaps(proj).legends[kind] = (text === null || text === undefined) ? null : String(text).replace(/\r\n?/g, '\n');
    eng.ProjectStore.save();
  }
  /** Remove a map's brush strokes (and with `all`, the imported map and its legend). Undoable. */
  function clearMap(kind, all) {
    const eng = E(), proj = eng.ProjectStore.get();
    eng.ProjectStore.snapshot();
    const m = ensureMaps(proj);
    m.strokes = m.strokes.filter(s => s.kind !== kind);
    if (all) {
      if (KINDS[kind].legend) m.legends[kind] = null;
      if (Store.layers[kind]) { const next = Object.assign({}, Store.layers); delete next[kind]; setLayers(next); }
    }
    eng.ProjectStore.save();
  }

  /** One line about a map for its card: what the export writes. */
  function statusOf(kind, proj) {
    proj = proj || E().ProjectStore.get();
    const K = KINDS[kind], L = Store.layers[kind], n = mapsOf(proj).strokes.filter(s => s.kind === kind).length, t = legendText(kind, proj);
    if (!content(kind, proj)) return 'Nothing painted: no ' + K.file + ' is written' + (K.legend && t !== null ? ' (the legend is kept for when you paint)' : '') + '.';
    const parts = [K.file + (L ? ' (from ' + (L.name || 'the game') + ', ' + L.srcWidth + 'x' + L.srcHeight + ')' : '') + (n ? ', ' + n + ' brush stroke' + (n === 1 ? '' : 's') : '')];
    if (K.legend) {
      if (t === null) parts.push(K.form === 'terrain' ? 'no ' + K.legend + ' (the game\'s built-in legend)' : K.form === 'paint' ? 'no ' + K.legend + ' (every colour is its own mask colour)' : 'no ' + K.legend + ' (only white = none)');
      else {
        const cnt = K.form === 'indexed' ? parseSpawnLegend(t).entries.length - 1 : (K.form === 'terrain' ? parseTerrainLegend(t) : parsePaintLegend(t)).entries.length;
        parts.push(K.legend + ' (' + cnt + ' entr' + (cnt === 1 ? 'y' : 'ies') + ')');
      }
    }
    return 'The export writes ' + parts.join(' + ') + '.';
  }
  /** The "which worlds read it" note of a map, with a warning for a project loaded from an older world. */
  function gateNote(kind, proj) {
    proj = proj || E().ProjectStore.get();
    const K = KINDS[kind];
    if (K.gate !== 'bcmaps') return 'Every world reads ' + K.file + '.';
    const old = proj && proj.worldFlags && proj.worldFlags.BcMaps === false;
    return 'Worlds created by BetterWorlds 0.11.2 or later read ' + K.file + ' (maps_worldgen.json BcMaps); an older world ignores it.' +
      (old ? ' This project was loaded from such an older world: the map applies to new worlds made from the templates.' : '');
  }

  const escapeHtml = (s) => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  let styleDone = false;
  function injectStyle() {
    if (styleDone || typeof document === 'undefined') return;
    styleDone = true;
    const st = document.createElement('style');
    st.textContent = `
      .bcm-card { display:flex; flex-direction:column; gap:6px; font-size:0.74rem; color:#cbd5e1; line-height:1.4; }
      .bcm-card .bcm-head { display:flex; justify-content:space-between; align-items:center; gap:6px; font-weight:700; color:#e2e8f0; }
      .bcm-card .bcm-head small { font-weight:500; color:#94a3b8; font-family:monospace; }
      .bcm-card .bcm-row { display:flex; flex-wrap:wrap; gap:6px; align-items:center; }
      .bcm-card button, .bcm-card select, .bcm-card input[type=text], .bcm-card input[type=number] { background:#0f1b2a; border:1px solid #334155; color:#e2e8f0; border-radius:6px; padding:3px 7px; font-size:0.72rem; }
      .bcm-card button { cursor:pointer; font-weight:600; }
      .bcm-card button:hover { border-color:#38bdf8; }
      .bcm-card button.bcm-armed { background:rgba(56,189,248,0.25); border-color:#38bdf8; color:#fff; box-shadow:0 0 8px rgba(56,189,248,0.4); }
      .bcm-card .bcm-sw { display:grid; grid-template-columns:repeat(auto-fill, minmax(118px, 1fr)); gap:4px; max-height:170px; overflow-y:auto; }
      .bcm-card .bcm-sw div { display:flex; gap:5px; align-items:center; background:#0e1622; border:1px solid #1e2e42; border-radius:6px; padding:3px 5px; cursor:pointer; overflow:hidden; white-space:nowrap; text-overflow:ellipsis; }
      .bcm-card .bcm-sw div.on { border-color:#38bdf8; background:rgba(56,189,248,0.18); color:#fff; font-weight:700; }
      .bcm-card .bcm-chip { width:11px; height:11px; border-radius:3px; flex-shrink:0; border:1px solid rgba(255,255,255,0.35); }
      .bcm-card textarea { width:100%; min-height:90px; background:#090e15; border:1px solid #334155; color:#e2e8f0; border-radius:6px; font-family:monospace; font-size:0.72rem; padding:5px; box-sizing:border-box; }
      .bcm-card .bcm-msg-error { color:#fda4af; } .bcm-card .bcm-msg-warning { color:#fcd34d; } .bcm-card .bcm-msg-info { color:#94a3b8; }
      .bcm-card .bcm-note { font-size:0.66rem; color:#64748b; }
      .bcm-card .bcm-status { color:#94a3b8; }
      .bcm-card details summary { cursor:pointer; color:#7dd3fc; }
      .bcm-card input[type=range] { width:100%; }
    `;
    document.head.appendChild(st);
  }

  /**
   * Mount a map's card into `host`: brush, swatches, legend editor, status, the worlds note, download. cfg: { redraw(), arm(kind, on) and armed(kind) (a page
   * with its own tool modes, the Painter; without them the card arms the brush itself), brush: false (the page has its own radius / strength). Returns
   * { refresh(), kind, armed(), radius(), strength() }.
   */
  function mountCard(host, kind, cfg) {
    if (!host || typeof document === 'undefined') return null;
    cfg = cfg || {};
    injectStyle();
    const eng = E(), K = KINDS[kind];
    const ownBrush = cfg.brush !== false;
    const el = document.createElement('div');
    el.className = 'bcm-card';
    el.dataset.bcmKind = kind;
    const modes = '<option value="paint">Paint</option><option value="erase">Erase</option><option value="fill">Fill the whole map</option>';
    el.innerHTML = `
      <div class="bcm-head"><span>${K.icon} ${escapeHtml(K.title)} <small>${escapeHtml(K.file)}${K.legend ? ' + ' + escapeHtml(K.legend) : ''}</small></span>
        <label style="font-weight:500; color:#94a3b8; display:flex; gap:4px; align-items:center;"><input type="checkbox" data-r="ovl" checked> overlay</label></div>
      <div class="bcm-row">
        <button type="button" data-r="arm" title="Paint ${escapeHtml(K.title.toLowerCase())} on the map (Esc or a second click stops)">🖌 Paint on map</button>
        <select data-r="mode" title="Paint: the selected ${K.form === 'grey' ? 'strength' : 'colour'} under the brush. Erase: ${K.form === 'grey' ? 'lowers what is there' : (kind === 'terrain' ? 'the legend\'s Default colour' : 'opaque black (nothing)')}. Fill: the whole map at once (one click).">${modes}</select>
        ${ownBrush ? '<span>radius <b data-r="radv">450 m</b></span>' : ''}
      </div>
      ${ownBrush ? '<input type="range" data-r="rad" min="25" max="3000" step="25" value="450">' + (K.form === 'grey' ? '<div class="bcm-row"><span>strength <b data-r="strv">100%</b></span></div><input type="range" data-r="str" min="0.05" max="1" step="0.05" value="1">' : '') : ''}
      ${K.form !== 'grey' ? '<div class="bcm-sw" data-r="sw"></div><div class="bcm-row" data-r="add"></div>' : ''}
      ${K.legend ? `<details data-r="legdet"><summary>Legend file ${escapeHtml(K.legend)} (Better Continents' format)</summary>
        <textarea data-r="leg" spellcheck="false" placeholder="${K.form === 'indexed' ? 'FF0000: +Boar, -Neck&#10;00FF00: none, Greydwarf*' : (K.form === 'paint' ? 'FF0000: 8B4513' : 'Meadows: 00FF00')}"></textarea>
        <div class="bcm-row"><button type="button" data-r="legapply">Apply</button><button type="button" data-r="legreset" title="No legend file (${K.form === 'terrain' ? 'the game\'s built-in legend' : K.form === 'paint' ? 'every colour is its own mask colour' : 'only white = none'})">No legend file</button></div>
        <div data-r="legmsg"></div></details>` : ''}
      <div class="bcm-status" data-r="status"></div>
      <div class="bcm-note">${escapeHtml(K.what)}</div>
      <div class="bcm-note" data-r="gate"></div>
      <div class="bcm-row"><button type="button" data-r="dl" title="Download ${escapeHtml(K.file)}${K.legend ? ' and ' + escapeHtml(K.legend) : ''} for this design (Export ALL and Send to Game carry it too)">⬇ ${escapeHtml(K.file)}</button>
        <button type="button" data-r="clr" title="Remove this map's brush strokes (Ctrl+Z undoes it)">🧹 Strokes</button>
        <button type="button" data-r="rm" title="Remove the whole map: the strokes, the map loaded from the game and the legend (Ctrl+Z undoes it)">✖ Remove map</button></div>`;
    host.appendChild(el);
    const $ = (r) => el.querySelector('[data-r="' + r + '"]');
    const own = { armed: false };
    const isArmed = () => (cfg.armed ? !!cfg.armed(kind) : own.armed);
    const arm = (on) => {
      if (cfg.arm) cfg.arm(kind, on);
      else own.armed = on;
      if (on) UI.overlay[kind] = true;
      card.refresh();
      if (cfg.redraw) cfg.redraw();
    };
    $('arm').addEventListener('click', () => arm(!isArmed()));
    $('ovl').addEventListener('change', (e) => { UI.overlay[kind] = !!e.target.checked; if (cfg.redraw) cfg.redraw(); });
    $('mode').addEventListener('change', (e) => { UI.mode[kind] = e.target.value; });
    if (ownBrush) {
      $('rad').addEventListener('input', (e) => { $('radv').textContent = e.target.value + ' m'; });
      if ($('str')) $('str').addEventListener('input', (e) => { $('strv').textContent = Math.round(Number(e.target.value) * 100) + '%'; });
    }
    $('dl').addEventListener('click', async () => {
      try {
        const r = await exportKind(kind, eng.WorldState.get(), eng.ProjectStore.get(), { resolution: 2048 });
        if (!r) { alert('Nothing painted: there is no ' + K.file + ' to download.'); return; }
        eng.GameExport.download(r.name, r.data, 'image/png');
        if (r.legend) eng.GameExport.download(r.legend.name, r.legend.text, 'text/plain');
      } catch (e) { alert('Could not write ' + K.file + ': ' + (e && e.message ? e.message : e)); }
    });
    $('clr').addEventListener('click', () => { clearMap(kind, false); });
    $('rm').addEventListener('click', () => { if (confirm('Remove the ' + K.title.toLowerCase() + ': its strokes, the map loaded from the game and its legend? (Ctrl+Z undoes it)')) clearMap(kind, true); });
    if (K.legend) {
      $('legapply').addEventListener('click', () => { setLegend(kind, $('leg').value === '' ? null : $('leg').value); });
      $('legreset').addEventListener('click', () => { setLegend(kind, null); });
    }
    if (typeof window !== 'undefined') window.addEventListener('keydown', (e) => { if (e.key === 'Escape' && isArmed()) arm(false); });

    function renderAdd() {
      const box = $('add');
      if (!box) return;
      const proj = eng.ProjectStore.get(), fc = cssOf(freeColour(kind, proj));
      if (K.form === 'indexed') {
        box.innerHTML = `<input type="color" data-r="addc" value="${fc}" title="The area's colour (RRGGBB in the legend, never #RRGGBB)"><input type="text" data-r="addt" style="flex:1; min-width:120px;" placeholder="+Boar, -Neck, none, Greydwarf*" title="Comma-separated: +Name spawns / grows it here in every biome, -Name stops it, none stops everything not listed, a bare Name keeps it out of none; * is a wildcard">
          <button type="button" data-r="addb">➕ Add</button>`;
        $('addb').addEventListener('click', () => {
          const c = tryParseHex($('addc').value), t = $('addt').value.trim();
          if (c === null) return;
          if ((c >>> 0) === OPAQUE_BLACK) { alert('Black is "nothing" in the picture: pick another colour.'); return; }
          if (!t) { alert('Write what the area does, e.g. +Boar, -Neck or none.'); return; }
          if (t.indexOf(':') >= 0) { alert('An entry cannot hold \':\' (the game would skip the line).'); return; }
          setLegend(kind, appendLegendLine(kind, legendText(kind, eng.ProjectStore.get()), spawnLine(c, t)));
          UI.selected[kind] = c >>> 0;
        });
      } else if (K.form === 'paint') {
        box.innerHTML = `<span>new colour</span><input type="color" data-r="addc" value="${fc}" title="The picture's colour"><span>paints</span>
          <select data-r="addm">${PAINT_PRESETS.map(p => `<option value="${hexOf(p.colour)}">${escapeHtml(p.label)}</option>`).join('')}</select><button type="button" data-r="addb">➕ Add</button>`;
        $('addb').addEventListener('click', () => {
          const c = tryParseHex($('addc').value), m = tryParseHex($('addm').value);
          if (c === null || m === null) return;
          setLegend(kind, appendLegendLine(kind, legendText(kind, eng.ProjectStore.get()), paintLine(m, c)));
          UI.selected[kind] = c >>> 0;
        });
      } else {
        const ewd = ewdBiomes();
        const opts = Object.keys(GROUND_LABEL).map(g => `<option value="${GROUND_LABEL[g]}">${GROUND_LABEL[g]}</option>`).join('') +
          (ewd.length ? '<optgroup label="Expand World Data">' + ewd.map(b => `<option value="${escapeHtml(b.name)}">${escapeHtml(b.name)}${b.missing ? ' (not in the EWD files)' : ''}</option>`).join('') + '</optgroup>' : '');
        box.innerHTML = `<select data-r="addg" title="The ground this colour paints (an Expand World Data biome: its ground; the game asks EWD by name)">${opts}</select>
          <input type="color" data-r="addc" value="${fc}" title="The picture's colour"><button type="button" data-r="addb">➕ Add</button>`;
        $('addb').addEventListener('click', () => {
          const c = tryParseHex($('addc').value), g = $('addg').value;
          if (c === null || !g) return;
          setLegend(kind, appendLegendLine(kind, legendText(kind, eng.ProjectStore.get()), terrainLine(g, c)));
          UI.selected[kind] = c >>> 0;
        });
      }
    }

    const card = {
      kind, el,
      armed: isArmed,
      radius: () => ownBrush ? Number($('rad').value) : 450,
      strength: () => (ownBrush && $('str')) ? Number($('str').value) : 1,
      refresh() {
        const proj = eng.ProjectStore.get();
        $('arm').classList.toggle('bcm-armed', isArmed());
        $('arm').textContent = isArmed() ? '🖌 Painting (Esc stops)' : '🖌 Paint on map';
        $('ovl').checked = !!UI.overlay[kind];
        $('mode').value = UI.mode[kind] || 'paint';
        const box = $('sw');
        if (box) {
          const list = swatches(kind, proj), sel = brushColour(kind, proj);
          box.innerHTML = '';
          list.forEach(s => {
            const d = document.createElement('div');
            d.className = (s.colour >>> 0) === sel ? 'on' : '';
            d.title = s.hint || '';
            const [r, g, b, a] = unpack(s.colour);
            d.innerHTML = `<span class="bcm-chip" style="background:rgba(${r},${g},${b},${Math.max(0.25, a / 255)});"></span><span>${escapeHtml(s.label)}</span>`;
            d.addEventListener('click', () => { UI.selected[kind] = s.colour >>> 0; if (UI.mode[kind] === 'erase') UI.mode[kind] = 'paint'; card.refresh(); });
            box.appendChild(d);
          });
          if (!list.length) box.innerHTML = '<span style="color:#94a3b8;">No entries yet: add one below (or write the legend).</span>';
          if (!el.contains(document.activeElement) || !$('add').contains(document.activeElement)) renderAdd();
        }
        if (K.legend) {
          const t = legendText(kind, proj), ta = $('leg');
          if (document.activeElement !== ta) ta.value = t === null ? (K.form === 'terrain' ? legendFromLines(DEFAULT_TERRAIN_LEGEND.split('|')) : '') : t;
          const ewdNames = new Set(ewdBiomes().map(b => b.low));
          const msgs = checkLegend(kind, t, ewdNames);
          const mb = $('legmsg');
          mb.innerHTML = (t === null ? `<div class="bcm-msg-info">No ${escapeHtml(K.legend)}: ${K.form === 'terrain' ? 'the game uses its built-in legend (shown above; Apply writes it as a file)' : K.form === 'paint' ? 'every colour paints its own mask colour' : 'only white (none) means anything'}.</div>` : '') +
            msgs.map((m, i) => `<div class="bcm-msg-${m.level}">${escapeHtml(m.text)}${m.fix ? ` <button type="button" data-fix="${i}">Fix</button>` : ''}</div>`).join('');
          mb.querySelectorAll('[data-fix]').forEach(btn => btn.addEventListener('click', () => {
            const m = msgs[Number(btn.dataset.fix)], ls = lines(legendText(kind, eng.ProjectStore.get()));
            if (m && m.fix && ls[m.fix.line - 1] !== undefined) { ls[m.fix.line - 1] = m.fix.to; setLegend(kind, legendFromLines(ls)); }
          }));
          if (msgs.some(m => m.level !== 'info')) $('legdet').open = true;
        }
        $('status').textContent = statusOf(kind, proj);
        $('gate').textContent = gateNote(kind, proj);
      }
    };
    // the page redraws when the map changed by another way than its own brush (undo, Load from Game in another tab, the legend)
    const mapKey = () => { const L = Store.layers[kind]; return (L ? L.version : 0) + '|' + strokeSig(eng.ProjectStore.get(), kind); };
    let drawnKey = mapKey();
    if (eng && eng.ProjectStore) eng.ProjectStore.addListener(() => { card.refresh(); const k = mapKey(); if (k !== drawnKey) { drawnKey = k; if (cfg.redraw) cfg.redraw(); } });
    card.refresh();
    return card;
  }

  // ---- startup in a page: the cross-tab channel and the layers saved by an earlier session
  if (typeof window !== 'undefined' && typeof document !== 'undefined') {
    if (typeof BroadcastChannel !== 'undefined') {
      try {
        Store.channel = new BroadcastChannel('BetterWorlds_BcMaps_Sync');
        Store.channel.onmessage = (e) => { const d = e.data; if (d && d.type === 'BCM_UPDATED' && d.tab !== Store.tab) restore(); };
      } catch (e) { Store.channel = null; }
    }
    setTimeout(() => { if (E()) restore(); }, 0);
    window.addEventListener('pagehide', () => { if (Store.timer) { clearTimeout(Store.timer); Store.timer = null; persist(); } });
  }

  return {
    // 1. legends as the game reads them
    pack, unpack, hexOf, cssOf, netTrim, lines, tryParseHex, parseLenient, parseByte, spawnEntry, matchesWildcard, expand, resolveEntry,
    parseSpawnLegend, spawnIndexOf, parsePaintLegend, parseTerrainLegend, colourEntryOf, DEFAULT_TERRAIN_LEGEND, TERRAIN_GROUNDS, GROUND_LABEL,
    WHITE, OPAQUE_BLACK, TRANSPARENT_BLACK,
    // 2. legends the Studio writes
    spawnLine, paintLine, terrainLine, legendFromLines, appendLegendLine, checkLegend,
    // 3. biomemap.txt
    parseBiomeLegend, biomePlan, biomeMapColour, recolourBiomePixels, biomeVanillaName, biomeColour, applyBiomeLegend,
    // 4. alt-biome keys
    cfgSection, parseOverrideText, altOptionsFromCfg, isRawBcConfigText, ALT_CFG_KEYS,
    // 5. PNG
    encodeColourPng, pngTexts, heightmapRecord, heightmapRecordOf, recordMatches, heightmapRecordImport, applyAltKeys,
    // 6. the maps
    KINDS, KIND_IDS, LEGEND_KINDS, PAINT_PRESETS, isColourKind, mapsOf, ensureMaps, layerOf, setLayers, _setLayers, applyUndo, reset, persist, restore,
    content, touched, legendText, eraseColour, grid, exportKind, exportFiles, decodePng, decodeFromGame, applyDecoded, decodeFiles,
    // 7. pages
    UI, overlayCanvas, drawOverlay, attachPainter, mountCard, swatches, ewdBiomes, setLegend, clearMap, statusOf, gateNote, freeColour, brushColour
  };
});
