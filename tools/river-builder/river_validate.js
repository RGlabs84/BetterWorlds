/*
 * river_validate.js - THE rivers.json validation in JavaScript (the same specification as river_cli.py `validate` and the game's RiverValidation).
 * Needs river_carve.js (pass 1: the file, the settings and every river on its own). This file adds
 *   - a lenient JSON reader (NaN / Infinity / -Infinity tokens, duplicate keys stay visible),
 *   - pass 2: links and geometry (bad-link, unknown-link, sharp-turn, mouth-far, source-far),
 *   - pass 3: the ground checks (bed-above-ground, max-cut, overhang, mouth-not-sea), when a ground function is given.
 *
 *   RiverValidate.parseText(text)                 -> a value; throws SyntaxError('... at position N')
 *   RiverValidate.validate(data, opts)            -> { issues, rivers, settings, settingsGiven, fatal, version, errors, warnings, sea }
 *       opts: { worldTotalRadius = 102000, seaRelative = false, lakes = null | { id: [cx, cz, radius] }, ground = null | (x, z) => y | null }
 *   RiverValidate.lakesFromData(lakesJson)        -> { id: [cx, cz, radius] }
 *   RiverValidate.toFile(result, opts)            -> the normalised file object (Version, Settings, Rivers) with every key once, game datum
 *
 * With seaRelative the heights (bedY, ground) are in the Studio datum (sea = 0); every threshold moves with the sea.
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory(require('./river_carve.js'));
  else root.RiverValidate = factory(root.RiverCarve);
})(typeof self !== 'undefined' ? self : this, function (RiverCarve) {
  'use strict';
  const H = RiverCarve._h;
  const { isObj, isNum, clamp, g, lookup, fold } = H;

  // ---- the lenient JSON reader -------------------------------------------------------------------------------------------
  /**
   * JSON text -> value. Differences from JSON.parse: accepts NaN, Infinity and -Infinity (as Python's json and the game's Newtonsoft reader do),
   * and every object keeps its (key, value) pairs in file order in a hidden `__bwPairs` property, so duplicate keys are visible to the validation.
   * The object itself still has the usual properties (the LAST duplicate wins there), so other code can use it as a plain object.
   */
  function parseText(text) {
    text = String(text);
    if (text.charCodeAt(0) === 0xFEFF) text = text.slice(1);
    let i = 0;
    const n = text.length;
    const fail = (msg) => { throw new SyntaxError(msg + ' at position ' + i); };
    const ws = () => { while (i < n) { const c = text.charCodeAt(i); if (c === 32 || c === 9 || c === 10 || c === 13) i++; else break; } };
    const NUM = /-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][-+]?\d+)?/y;
    function value() {
      ws();
      if (i >= n) fail('unexpected end of JSON');
      const c = text[i];
      if (c === '{') {
        i++;
        const pairs = [], o = {}, seenKeys = new Map();
        ws();
        if (text[i] === '}') { i++; } else {
          for (;;) {
            ws();
            if (text[i] !== '"') fail('expected a string key');
            const k = str();
            ws();
            if (text[i] !== ':') fail("expected ':'");
            i++;
            const v = value();
            const at = seenKeys.get(k);
            if (at === undefined) { seenKeys.set(k, pairs.length); pairs.push([k, v]); } else pairs[at] = [k, v];          // a key repeated exactly: the last value wins (Newtonsoft)
            Object.defineProperty(o, k, { value: v, enumerable: true, writable: true, configurable: true });
            ws();
            if (text[i] === ',') { i++; continue; }
            if (text[i] === '}') { i++; break; }
            fail("expected ',' or '}'");
          }
        }
        Object.defineProperty(o, '__bwPairs', { value: pairs, enumerable: false });
        return o;
      }
      if (c === '[') {
        i++;
        const a = [];
        ws();
        if (text[i] === ']') { i++; return a; }
        for (;;) {
          a.push(value());
          ws();
          if (text[i] === ',') { i++; continue; }
          if (text[i] === ']') { i++; break; }
          fail("expected ',' or ']'");
        }
        return a;
      }
      if (c === '"') return str();
      if (text.startsWith('true', i)) { i += 4; return true; }
      if (text.startsWith('false', i)) { i += 5; return false; }
      if (text.startsWith('null', i)) { i += 4; return null; }
      if (text.startsWith('NaN', i)) { i += 3; return NaN; }
      if (text.startsWith('Infinity', i)) { i += 8; return Infinity; }
      if (text.startsWith('-Infinity', i)) { i += 9; return -Infinity; }
      NUM.lastIndex = i;
      const m = NUM.exec(text);
      if (!m) fail('unexpected character ' + JSON.stringify(c));
      i += m[0].length;
      return Number(m[0]);
    }
    function str() {
      const start = i;
      i++;
      while (i < n) {
        const c = text.charCodeAt(i);
        if (c === 34) { i++; return JSON.parse(text.slice(start, i)); }
        if (c === 92) i += 2;
        else if (c < 32) fail('control character in a string');
        else i++;
      }
      fail('unterminated string');
    }
    const v = value();
    ws();
    if (i < n) fail('extra data after the JSON value');
    return v;
  }

  // ---- geometry helpers ---------------------------------------------------------------------------------------------------
  function segDist(px, pz, ax, az, bx, bz) {
    const abx = bx - ax, abz = bz - az, len2 = abx * abx + abz * abz;
    if (len2 <= 0.0) return Math.hypot(px - ax, pz - az);
    const t = clamp(((px - ax) * abx + (pz - az) * abz) / len2, 0.0, 1.0);
    return Math.hypot(px - (ax + t * abx), pz - (az + t * abz));
  }
  function polylineDist(px, pz, pts) {
    let best = Infinity;
    for (let i = 0; i + 1 < pts.length; i++) {
      const d = segDist(px, pz, pts[i].x, pts[i].z, pts[i + 1].x, pts[i + 1].z);
      if (d < best) best = d;
    }
    return best;
  }
  function parseLink(v, allowed) {
    if (v === undefined || v === null) return { t: 'none' };
    if (typeof v !== 'string') return { t: 'bad' };
    if (v === 'sea' && allowed.indexOf('sea') >= 0) return { t: 'ok', kind: 'sea', id: '' };
    for (const kind of ['lake', 'river']) {
      if (allowed.indexOf(kind) >= 0 && v.startsWith(kind + ':') && v.length > kind.length + 1) return { t: 'ok', kind, id: v.slice(kind.length + 1) };
    }
    return { t: 'bad' };
  }
  const defaultWidth = (r, S) => (r.kind === 'river' ? S.RiverWidth : S.StreamWidth);

  function lakesFromData(data) {
    const out = Object.create(null);                 // an id like "__proto__" or "constructor" is just an id
    if (!isObj(data)) return out;
    const ci = (o, name) => { for (const k of Object.keys(o)) if (fold(k) === fold(name)) return o[k]; return undefined; };
    const list = ci(data, 'Lakes');
    if (!Array.isArray(list)) return out;
    for (const lk of list) {
      if (!isObj(lk)) continue;
      const id = ci(lk, 'Id'), c = ci(lk, 'Center'), rad = ci(lk, 'Radius');
      if (typeof id !== 'string' || !isObj(c) || !isNum(rad)) continue;
      const cx = ci(c, 'x'), cz = ci(c, 'z');
      if (isNum(cx) && isNum(cz) && !Object.prototype.hasOwnProperty.call(out, id)) out[id] = [cx, cz, rad];
    }
    return out;
  }
  const hasLake = (lakes, id) => Object.prototype.hasOwnProperty.call(lakes, id);

  function linksAndGeometry(r, sink, byId, lakes, S) {
    const rid = r.id;
    const srcV = lookup(r.obj, 'source', sink, rid, null);
    const mouthV = lookup(r.obj, 'mouth', sink, rid, null);
    const src = parseLink(srcV, ['lake']);
    const mth = parseLink(mouthV, ['sea', 'river', 'lake']);
    if (src.t === 'bad') sink.add('warning', 'bad-link', rid, null, 'source must be null or "lake:<id>"');
    if (mth.t === 'bad') sink.add('warning', 'bad-link', rid, null, 'mouth must be null, "sea", "river:<id>" or "lake:<id>"');
    r.source = src.t === 'ok' ? srcV : null;
    r.mouth = mth.t === 'ok' ? mouthV : null;
    if (src.t === 'ok' && lakes && !hasLake(lakes, src.id)) sink.add('warning', 'unknown-link', rid, null, "source: there is no lake '" + src.id + "' in the lakes list");
    let mouthRiverMissing = false;
    if (mth.t === 'ok') {
      if (mth.kind === 'river' && !byId.has(mth.id)) { mouthRiverMissing = true; sink.add('warning', 'unknown-link', rid, null, "mouth: there is no (valid) river '" + mth.id + "' in this file"); }
      else if (mth.kind === 'lake' && lakes && !hasLake(lakes, mth.id)) sink.add('warning', 'unknown-link', rid, null, "mouth: there is no lake '" + mth.id + "' in the lakes list");
    }
    const pts = r.points;
    for (let k = 1; k + 1 < pts.length; k++) {
      const a = pts[k - 1], b = pts[k], c = pts[k + 1];
      const d1x = b.x - a.x, d1z = b.z - a.z, d2x = c.x - b.x, d2z = c.z - b.z;
      const l1 = Math.hypot(d1x, d1z), l2 = Math.hypot(d2x, d2z);
      if (l1 <= 0.0 || l2 <= 0.0) continue;
      const dot = (d1x / l1) * (d2x / l2) + (d1z / l1) * (d2z / l2);
      const w = b.width !== null ? b.width : defaultWidth(r, S);
      if (dot < -0.5 && Math.min(l1, l2) < w) sink.add('warning', 'sharp-turn', rid, b.idx, 'the river turns back on itself at point ' + b.idx + ' (shorter side ' + Math.min(l1, l2).toFixed(1) + ' m, width ' + w.toFixed(1) + ' m)');
    }
    const last = pts[pts.length - 1], first = pts[0];
    const lw = last.width !== null ? last.width : defaultWidth(r, S);
    if (mth.t === 'ok' && mth.kind === 'river' && !mouthRiverMissing) {
      const tgt = byId.get(mth.id);
      const d = polylineDist(last.x, last.z, tgt.points);
      if (d > 3.0 * lw + 8.0) sink.add('warning', 'mouth-far', rid, last.idx, 'the last point is ' + d.toFixed(0) + " m from river '" + tgt.id + "' (allowed " + (3.0 * lw + 8.0).toFixed(0) + ' m)');
    } else if (mth.t === 'ok' && mth.kind === 'lake' && lakes && hasLake(lakes, mth.id)) {
      const L = lakes[mth.id];
      const d = Math.hypot(last.x - L[0], last.z - L[1]);
      if (d > 1.35 * L[2]) sink.add('warning', 'mouth-far', rid, last.idx, 'the last point is ' + d.toFixed(0) + " m from lake '" + mth.id + "' (allowed " + (1.35 * L[2]).toFixed(0) + ' m)');
    }
    if (src.t === 'ok' && lakes && hasLake(lakes, src.id)) {
      const L = lakes[src.id];
      const d = Math.hypot(first.x - L[0], first.z - L[1]);
      if (d > 1.35 * L[2]) sink.add('warning', 'source-far', rid, first.idx, 'the first point is ' + d.toFixed(0) + " m from lake '" + src.id + "' (allowed " + (1.35 * L[2]).toFixed(0) + ' m)');
    }
  }

  function groundChecks(r, sink, ground, S, SEA) {
    const rid = r.id, pts = r.points;
    const gr = pts.map((p) => { const v = ground(p.x, p.z); return (typeof v === 'number' && Number.isFinite(v)) ? v : null; });
    let cnt, first;
    if (r.kind === 'stream' && !r.noGroove) {
      cnt = 0; first = null;
      pts.forEach((p, k) => { if (gr[k] !== null && p.bed > gr[k] + 0.05) { cnt++; if (first === null) first = p.idx; } });
      if (cnt) sink.add('warning', 'bed-above-ground', rid, first, cnt + ' point(s) have a bedY more than 0.05 m above the ground (the water would hover)');
    }
    if (r.kind === 'river') {
      cnt = 0; first = null;
      pts.forEach((p, k) => { if (gr[k] !== null && gr[k] - SEA > S.MaxCut) { cnt++; if (first === null) first = p.idx; } });
      if (cnt) sink.add('warning', 'max-cut', rid, first, cnt + ' point(s) lie in ground more than ' + g(S.MaxCut) + ' m above the sea (a canyon)');
    }
    if (r.kind === 'stream' && !r.noGroove) {
      cnt = 0; first = null;
      const n = pts.length;
      for (let k = 0; k < n; k++) {
        const p = pts[k];
        const a = k > 0 ? pts[k - 1] : p, b = k < n - 1 ? pts[k + 1] : p;
        const dx = b.x - a.x, dz = b.z - a.z, ln = Math.hypot(dx, dz);
        if (ln <= 0.0) continue;
        const nx = -dz / ln, nz = dx / ln;
        const hw = (p.width !== null ? p.width : defaultWidth(r, S)) * 0.5;
        const g1 = ground(p.x + nx * hw, p.z + nz * hw), g2 = ground(p.x - nx * hw, p.z - nz * hw);
        const side = [g1, g2].filter((v) => typeof v === 'number' && Number.isFinite(v));
        if (!side.length) continue;
        if ((p.bed + r.depth) - Math.min.apply(null, side) > 0.75) { cnt++; if (first === null) first = p.idx; }
      }
      if (cnt) sink.add('warning', 'overhang', rid, first, cnt + " point(s) have ground at the water's edge more than 0.75 m under the water surface (it would hang over the bank)");
    }
    if (r.mouth === 'sea') {
      const gv = gr[gr.length - 1];
      if (gv !== null && gv > SEA + 1.0) sink.add('warning', 'mouth-not-sea', rid, pts[pts.length - 1].idx, 'the mouth is "sea" but the ground at the last point is ' + gv.toFixed(1) + ' m (more than 31 m)');
    }
  }

  /** Run the whole validation. See the header for opts. */
  function validate(data, opts) {
    opts = opts || {};
    const nz = RiverCarve.normalize(data, opts);
    const sink = nz.sink;
    const out = { fatal: nz.fatal, version: nz.version, settings: nz.settings, settingsGiven: nz.settingsGiven, rivers: nz.rivers, sea: nz.sea, issues: [], errors: 0, warnings: 0 };
    if (!nz.fatal) {
      const byId = new Map(nz.rivers.map((r) => [r.id, r]));
      const lakes = opts.lakes || null;
      for (const r of nz.rivers) { sink.bucket(r.index); linksAndGeometry(r, sink, byId, lakes, nz.settings); }
      if (typeof opts.ground === 'function') for (const r of nz.rivers) { sink.bucket(r.index); groundChecks(r, sink, opts.ground, nz.settings, nz.sea); }
    }
    sink.toFile();
    const issues = sink.file.slice();
    for (let ri = 0; ri < nz.count; ri++) { const b = sink.buckets.get(ri); if (b) for (const it of b) { it.index = ri; issues.push(it); } }      // index: position in the Rivers array (a convenience for UIs)
    out.issues = issues;
    for (const it of issues) { if (it.severity === 'error') out.errors++; else out.warnings++; }
    return out;
  }

  /** The normalised list as a plain file object (game datum): optional keys only where the file gave them (like river_cli.py normalize). */
  function toFile(result, opts) {
    opts = opts || {};
    const full = !!opts.full;
    const shift = result.sea === 0 ? 30 : 0;              // seaRelative results are written in the game datum
    const rnd = (v) => Math.round(v * 1000) / 1000;
    const S = result.settings;
    const settings = {};
    for (const [key] of RiverCarve.SETTINGS) {
      if (full) settings[key] = S[key];
      else if (Object.prototype.hasOwnProperty.call(result.settingsGiven, key)) settings[key] = result.settingsGiven[key];
    }
    const rivers = result.rivers.map((r) => {
      const o = { id: r.id };
      if (r.name !== r.id || full) o.name = r.name;
      o.kind = r.kind; o.source = r.source; o.mouth = r.mouth;
      if (!r.enabled || full) o.enabled = r.enabled;
      if (r.depthGiven || full) o.depth = r.depth;
      if (r.clearGiven || full) o.clear = r.clear;
      o.points = r.points.map((p) => {
        const q = { x: p.x, z: p.z };
        if (p.width !== null) q.width = p.width; else if (full) q.width = defaultWidth(r, S);
        if (p.bed !== null && (p.bedGiven || full || r.kind === 'stream')) q.bedY = rnd(p.bed + shift);
        return q;
      });
      return o;
    });
    return { Version: 1, Settings: settings, Rivers: rivers };
  }

  return { parseText, validate, lakesFromData, toFile, segDist, polylineDist };
});
