/*
 * river_carve.js - the JavaScript twin of the BetterWorlds river carve (WATER-DESIGN 3.3.3) and of the first half of the rivers.json validation.
 *
 * UMD: a browser <script> (global `RiverCarve`), Node (`require`), or a file whose text can be pasted into world_backdrop.js.
 * No dependencies. Only + - * / sqrt in the carve itself (no trig, no allocation per sample), so C#, JavaScript and Python agree to float rounding.
 *
 *   RiverCarve.build(riversJson, { seaRelative })  -> an indexed, immutable set          (riversJson: the parsed rivers.json, or its text)
 *   RiverCarve.apply(set, x, z, h)                 -> the lowered height (min over all enabled segments, never raises, never throws)
 *   RiverCarve.normalize(data, opts)               -> the normalised river list + the issues of the per-river rules (pass 1 of the validation)
 *
 * Datum: the game file has every Y absolute (sea = 30). The Studio keeps sea = 0: pass { seaRelative: true } and give heights / bedY in that datum;
 * SEA is then 0 and all the bedY limits move by -30 with it (river 20..29 becomes -10..-1, stream 1..600 becomes -29..570).
 *
 * The rest of the validation (links, geometry, ground checks, JSON text reading with duplicate keys) is in river_validate.js, which uses this file.
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.RiverCarve = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  const SEA_GAME = 30.0;
  const CORE = 0.6;            // fraction of the half width that is the flat bed
  const SHORE_BELOW = 0.25;    // the bank meets the water this far under the surface
  const CELL = 256.0;          // uniform grid cell, metres
  const CELL_INV = 1.0 / CELL;
  const MAX_RIVERS = 512, MAX_POINTS_RIVER = 2048, MAX_POINTS_TOTAL = 60000;
  const MERGE_M = 2.0;
  const DEFAULT_TOTAL_RADIUS = 102000.0;

  const KIND = {
    river:  { width: 24.0, depth: 3.0, bankRun: 2.5, minBank: 4.0, maxBank: 60.0 },
    stream: { width: 4.0,  depth: 0.6, bankRun: 2.0, minBank: 2.0, maxBank: 12.0 }
  };

  // [key, type, default, lo, hi] in writer order
  const SETTINGS = [
    ['RiverDepth', 'num', 3.0, 1.0, 10.0],
    ['RiverWidth', 'num', 24.0, 8.0, 200.0],
    ['StreamWidth', 'num', 4.0, 1.0, 30.0],
    ['RiverBankRun', 'num', 2.5, 1.0, 8.0],
    ['StreamBankRun', 'num', 2.0, 1.0, 8.0],
    ['StreamDepth', 'num', 0.6, 0.2, 3.0],
    ['FallSlope', 'num', 1.0, 0.3, 5.0],
    ['MaxCut', 'num', 12.0, 0.0, 60.0],
    ['ClearBeds', 'bool', true, null, null],
    ['BedShore', 'num', 2.0, 0.0, 10.0],
    ['MapRivers', 'bool', true, null, null]
  ];
  function settingDefaults() { const o = {}; for (const s of SETTINGS) o[s[0]] = s[2]; return o; }

  // ---- small helpers (shared with river_validate.js through RiverCarve._h) -------------------------------------------------
  const isObj = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);
  const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
  const clamp = (v, lo, hi) => (v < lo ? lo : (v > hi ? hi : v));
  const fold = (s) => s.replace(/[A-Z]/g, (c) => String.fromCharCode(c.charCodeAt(0) + 32));
  const trim = (s) => s.replace(/^[ \t\n\r\v\f]+|[ \t\n\r\v\f]+$/g, '');
  const g = (v) => String(+Number(v).toPrecision(6));
  const ID_RE = /^[A-Za-z0-9._-]{1,40}$/;       // JS `$` (no m flag) matches only at the very end, so 'abc\n' is rejected

  /** The (key, value) pairs of an object in file order: from the lenient parser (duplicates visible) or Object.entries. */
  function pairsOf(o) { return o.__bwPairs || Object.entries(o); }

  const MISSING = undefined;
  /** First key equal to `name` ignoring ASCII case; a second such key gives one `dup-key` warning (the first wins). */
  function lookup(obj, name, sink, river, point) {
    let found = MISSING, have = false, dup = false;
    const ln = fold(name);
    const ps = pairsOf(obj);
    for (let i = 0; i < ps.length; i++) {
      if (fold(ps[i][0]) === ln) {
        if (!have) { found = ps[i][1]; have = true; }
        else if (!dup) { dup = true; sink.add('warning', 'dup-key', river, point, "the key '" + name + "' appears more than once (also in another casing); the first one is used"); }
      }
    }
    return found;
  }

  function numOrMissing(v, sink, river, point, what) {
    if (v === undefined || v === null) return null;
    if (isNum(v)) return v;
    sink.add('warning', 'bad-number', river, point, what + ' is not a finite number; treated as missing');
    return null;
  }

  class Sink {
    constructor() { this.file = []; this.buckets = new Map(); this.cur = this.file; }
    bucket(key) { let b = this.buckets.get(key); if (!b) { b = []; this.buckets.set(key, b); } this.cur = b; return b; }
    toFile() { this.cur = this.file; }
    add(severity, code, river, point, message) {
      this.cur.push({ severity, code, river: river === undefined ? null : river, point: point === undefined ? null : point, message });
    }
  }

  function readSettings(val, sink) {
    const out = settingDefaults(), given = {};
    if (val === undefined || val === null) return { settings: out, given };
    if (!isObj(val)) { sink.add('warning', 'bad-setting', null, null, 'Settings is not an object; all settings use their defaults'); return { settings: out, given }; }
    for (const [key, type, dflt, lo, hi] of SETTINGS) {
      const v = lookup(val, key, sink, null, null);
      if (v === undefined || v === null) continue;
      if (type === 'bool') {
        if (typeof v === 'boolean') { out[key] = v; given[key] = v; }
        else sink.add('warning', 'bad-setting', null, null, 'Settings.' + key + ' is not true or false; using ' + dflt);
        continue;
      }
      if (!isNum(v)) { sink.add('warning', 'bad-setting', null, null, 'Settings.' + key + ' is not a number; using ' + g(dflt)); continue; }
      const c = clamp(v, lo, hi);
      if (c !== v) sink.add('warning', 'setting-clamped', null, null, 'Settings.' + key + ' ' + g(v) + ' is outside ' + g(lo) + '..' + g(hi) + '; using ' + g(c));
      out[key] = c; given[key] = c;
    }
    return { settings: out, given };
  }

  /**
   * Pass 1 of the validation (file level, Settings, and every river on its own). The same rules, in the same order, as river_cli.py.
   * data: a parsed file (plain objects, or the lenient parser's output with duplicate keys).
   * opts: { worldTotalRadius = 102000, seaRelative = false }
   * Returns { fatal, version, settings, settingsGiven, rivers (kept, model objects), sink, count (Rivers entries read), sea }.
   */
  function normalize(data, opts) {
    opts = opts || {};
    const SEA = opts.seaRelative ? 0.0 : SEA_GAME;
    const R = opts.worldTotalRadius === undefined || opts.worldTotalRadius === null ? DEFAULT_TOTAL_RADIUS : +opts.worldTotalRadius;
    const R2 = R * R;
    const sink = new Sink();
    const res = { fatal: false, version: 1, settings: settingDefaults(), settingsGiven: {}, rivers: [], sink, count: 0, sea: SEA };
    if (!isObj(data)) { sink.add('error', 'bad-file', null, null, 'the top level of a rivers file must be a JSON object'); res.fatal = true; return res; }

    const v = lookup(data, 'Version', sink, null, null);
    if (v !== undefined && v !== null && isNum(v)) {
      if (v > 1) sink.add('warning', 'version', null, null, 'Version ' + g(v) + ' is newer than this reader (1); it is read as version 1');
      else res.version = Math.floor(v);
    }
    const st = readSettings(lookup(data, 'Settings', sink, null, null), sink);
    res.settings = st.settings; res.settingsGiven = st.given;
    const S = res.settings;
    const rv = lookup(data, 'Rivers', sink, null, null);
    let list;
    if (rv === undefined || rv === null) list = [];
    else if (Array.isArray(rv)) list = rv;
    else { sink.add('error', 'bad-file', null, null, 'Rivers is not an array; the file is rejected'); res.fatal = true; return res; }
    if (list.length > MAX_RIVERS) {
      sink.add('warning', 'limit-rivers', null, null, 'the file has ' + list.length + ' rivers; only the first ' + MAX_RIVERS + ' are read');
      list = list.slice(0, MAX_RIVERS);
    }
    res.count = list.length;

    const seen = new Set();
    let totalPoints = 0;
    for (let ri = 0; ri < list.length; ri++) {
      const elt = list[ri];
      sink.bucket(ri);
      if (!isObj(elt)) { sink.add('error', 'no-id', '', null, 'Rivers[' + ri + '] is not an object'); continue; }
      // 1. id (a dup-key warning about the id key itself is attributed to the id once it is known)
      const tmp = new Sink();
      const raw = lookup(elt, 'id', tmp, '', null);
      if (raw === undefined || raw === null || raw === '') { sink.cur.push(...tmp.file); sink.add('error', 'no-id', '', null, 'Rivers[' + ri + '] has no id'); continue; }
      if (typeof raw !== 'string') { sink.cur.push(...tmp.file); sink.add('error', 'bad-id', '', null, 'Rivers[' + ri + ']: id is not a string'); continue; }
      const rid = raw;
      for (const t of tmp.file) { t.river = rid; sink.cur.push(t); }
      if (!ID_RE.test(rid)) { sink.add('error', 'bad-id', rid, null, 'the id must be 1 to 40 characters of A-Z a-z 0-9 . _ -'); continue; }
      if (seen.has(rid)) { sink.add('error', 'dup-id', rid, null, "a river with the id '" + rid + "' was already read; this one is dropped"); continue; }
      seen.add(rid);
      // 2. kind, enabled, name, depth, clear
      const kraw = lookup(elt, 'kind', sink, rid, null);
      const kind = typeof kraw === 'string' ? fold(trim(kraw)) : null;
      if (kind !== 'river' && kind !== 'stream') { sink.add('error', 'bad-kind', rid, null, 'kind must be "river" or "stream"'); continue; }
      const r = { id: rid, kind, index: ri, obj: elt, source: null, mouth: null, noGroove: false, points: null };
      const en = lookup(elt, 'enabled', sink, rid, null);
      r.enabled = typeof en === 'boolean' ? en : true;
      const nm = lookup(elt, 'name', sink, rid, null);
      r.nameGiven = typeof nm === 'string' && nm !== '';
      r.name = r.nameGiven ? nm.slice(0, 120) : rid;
      const dlo = kind === 'river' ? 1.0 : 0.2, dhi = kind === 'river' ? 10.0 : 3.0;
      const dv = numOrMissing(lookup(elt, 'depth', sink, rid, null), sink, rid, null, 'depth');
      r.depthGiven = dv !== null;
      if (dv === null) r.depth = kind === 'river' ? S.RiverDepth : S.StreamDepth;
      else {
        r.depth = clamp(dv, dlo, dhi);
        if (r.depth !== dv) sink.add('warning', 'depth-clamped', rid, null, 'depth ' + g(dv) + ' is outside ' + g(dlo) + '..' + g(dhi) + '; using ' + g(r.depth));
      }
      const cv = numOrMissing(lookup(elt, 'clear', sink, rid, null), sink, rid, null, 'clear');
      r.clearGiven = cv !== null;
      if (cv === null) r.clear = kind === 'stream' ? S.BedShore : 0.0;
      else {
        r.clear = clamp(cv, 0.0, 10.0);
        if (r.clear !== cv) sink.add('warning', 'clear-clamped', rid, null, 'clear ' + g(cv) + ' is outside 0..10; using ' + g(r.clear));
      }
      // 3. points
      const ptsRaw = lookup(elt, 'points', sink, rid, null);
      if (!Array.isArray(ptsRaw)) { sink.add('error', 'few-points', rid, null, 'points is not an array'); continue; }
      r.origCount = ptsRaw.length;
      if (ptsRaw.length > MAX_POINTS_RIVER) { sink.add('error', 'too-many-points', rid, null, ptsRaw.length + ' points; at most ' + MAX_POINTS_RIVER + ' are allowed'); continue; }
      const parsed = [];
      let bad = false;
      for (let pi = 0; pi < ptsRaw.length; pi++) {
        const p = ptsRaw[pi];
        let x, z, w, b;
        if (isObj(p)) {
          x = lookup(p, 'x', sink, rid, pi); z = lookup(p, 'z', sink, rid, pi);
          w = lookup(p, 'width', sink, rid, pi); b = lookup(p, 'bedY', sink, rid, pi);
        } else if (Array.isArray(p)) {
          x = p[0]; z = p[1]; w = p[2]; b = p[3];
        } else { sink.add('error', 'bad-coordinate', rid, pi, 'point ' + pi + ' is not an object or an array'); bad = true; break; }
        if (!(isNum(x) && isNum(z))) { sink.add('error', 'bad-coordinate', rid, pi, 'point ' + pi + ' has no finite x and z'); bad = true; break; }
        const wv = numOrMissing(w, sink, rid, pi, 'point ' + pi + ' width');
        const bv = numOrMissing(b, sink, rid, pi, 'point ' + pi + ' bedY');
        parsed.push({ x, z, width: wv, bed: bv, bedGiven: bv !== null, idx: pi });
      }
      if (bad) continue;
      // 4. outside the world: x*x + z*z > R*R
      const inside = [];
      for (const p of parsed) {
        if (p.x * p.x + p.z * p.z > R2) sink.add('warning', 'outside-world', rid, p.idx, 'point ' + p.idx + ' (' + g(p.x) + ', ' + g(p.z) + ') is outside the world (radius ' + g(R) + ' m); dropped');
        else inside.push(p);
      }
      // 5. merge points closer than 2 m to the previous kept point; the last one is always kept
      const keptPts = [], merged = [];
      for (let j = 0; j < inside.length; j++) {
        const p = inside[j];
        if (keptPts.length === 0) { keptPts.push(p); continue; }
        const q = keptPts[keptPts.length - 1];
        const dx = p.x - q.x, dz = p.z - q.z;
        if (dx * dx + dz * dz < MERGE_M * MERGE_M) {
          if (j === inside.length - 1) {
            if (keptPts.length === 1) keptPts.push(p);
            else { merged.push(q.idx); keptPts[keptPts.length - 1] = p; }
          } else merged.push(p.idx);
        } else keptPts.push(p);
      }
      if (merged.length) sink.add('warning', 'points-merged', rid, Math.min.apply(null, merged), merged.length + ' point(s) less than ' + g(MERGE_M) + ' m from the point before were merged');
      // 6.
      if (keptPts.length < 2) { sink.add('error', 'few-points', rid, null, 'fewer than 2 usable points are left (' + keptPts.length + ')'); continue; }
      r.points = keptPts;
      // 7. width
      const wlo = kind === 'river' ? 8.0 : 1.0, whi = kind === 'river' ? 200.0 : 30.0;
      let cnt = 0, first = null;
      for (const p of keptPts) {
        if (p.width !== null) {
          const c = clamp(p.width, wlo, whi);
          if (c !== p.width) { cnt++; if (first === null) first = p.idx; p.width = c; }
        }
      }
      if (cnt) sink.add('warning', 'width-clamped', rid, first, cnt + ' width(s) were outside ' + g(wlo) + '..' + g(whi) + ' and were clamped');
      // 8. bedY
      if (kind === 'river') {
        const lo = SEA - 10.0, hi = SEA - 1.0;
        cnt = 0; first = null;
        for (const p of keptPts) {
          if (p.bed !== null) {
            const c = clamp(p.bed, lo, hi);
            if (c !== p.bed) { cnt++; if (first === null) first = p.idx; p.bed = c; }
          } else p.bed = SEA - r.depth;
        }
        if (cnt) sink.add('warning', 'bed-clamped', rid, first, cnt + ' bedY value(s) were outside ' + g(lo) + '..' + g(hi) + ' and were clamped');
      } else {
        const lo = (SEA - SEA_GAME) + 1.0, hi = (SEA - SEA_GAME) + 600.0;      // 1..600 in the game datum
        cnt = 0; first = null;
        for (const p of keptPts) {
          if (p.bed !== null) {
            const c = clamp(p.bed, lo, hi);
            if (c !== p.bed) { cnt++; if (first === null) first = p.idx; p.bed = c; }
          }
        }
        if (cnt) sink.add('warning', 'bed-clamped', rid, first, cnt + ' bedY value(s) were outside ' + g(lo) + '..' + g(hi) + ' and were clamped');
        let prev = null;
        cnt = 0; first = null;
        for (const p of keptPts) {
          if (p.bed === null) continue;
          if (prev !== null && p.bed > prev) { p.bed = prev; cnt++; if (first === null) first = p.idx; }
          prev = p.bed;
        }
        if (cnt) sink.add('warning', 'bed-level', rid, first, cnt + ' point(s) had a bedY higher than the point before and were made level');
        const lacking = keptPts.filter((p) => p.bed === null);
        if (lacking.length) {
          r.noGroove = true;
          sink.add('warning', 'no-bed', rid, lacking[0].idx, lacking.length + ' point(s) have no bedY: the stream is drawn on the ground with no groove and no clearing');
        }
      }
      if (totalPoints + keptPts.length > MAX_POINTS_TOTAL) { sink.add('warning', 'limit-points', rid, null, 'the file would pass ' + MAX_POINTS_TOTAL + ' points in all; this river is dropped'); continue; }
      totalPoints += keptPts.length;
      res.rivers.push(r);
    }
    return res;
  }

  // ---- the carve ------------------------------------------------------------------------------------------------------------

  function smooth(x) {
    x = x < 0.0 ? 0.0 : (x > 1.0 ? 1.0 : x);
    return x * x * (3.0 - 2.0 * x);
  }

  const EMPTY = Object.freeze({ empty: true, n: 0, sea: SEA_GAME, grid: new Map(), rivers: Object.freeze([]), settings: settingDefaults() });

  function cellKey(ix, iz) { return (ix + 2048) * 4096 + (iz + 2048); }

  /**
   * Build the indexed set. `riversJson` is the parsed file (or its text). opts: { seaRelative, worldTotalRadius }.
   * Rivers that are disabled, invalid, or streams without a bedY on every point (no-groove) are not part of the set.
   */
  function build(riversJson, opts) {
    opts = opts || {};
    let data = riversJson;
    if (typeof data === 'string') { try { data = JSON.parse(data); } catch (e) { return EMPTY; } }
    const nz = normalize(data, opts);
    if (nz.fatal || nz.rivers.length === 0) return EMPTY;
    const S = nz.settings, SEA = nz.sea;
    const ax = [], az = [], abx = [], abz = [], len2 = [], wa = [], wb = [], ba = [], bb = [];
    const isRiver = [], depth = [], bankRun = [], minBank = [], maxBank = [], rid = [], reach = [];
    for (const r of nz.rivers) {
      if (!r.enabled || r.noGroove) continue;
      const K = KIND[r.kind];
      const dw = r.kind === 'river' ? S.RiverWidth : S.StreamWidth;
      const br = r.kind === 'river' ? S.RiverBankRun : S.StreamBankRun;
      const pts = r.points;
      for (let i = 0; i + 1 < pts.length; i++) {
        const a = pts[i], b = pts[i + 1];
        const dx = b.x - a.x, dz = b.z - a.z;
        const l2 = dx * dx + dz * dz;
        if (l2 < 1.0) continue;
        const w0 = a.width === null ? dw : a.width, w1 = b.width === null ? dw : b.width;
        ax.push(a.x); az.push(a.z); abx.push(dx); abz.push(dz); len2.push(l2);
        wa.push(w0); wb.push(w1); ba.push(a.bed); bb.push(b.bed);
        isRiver.push(r.kind === 'river'); depth.push(r.depth); bankRun.push(br); minBank.push(K.minBank); maxBank.push(K.maxBank);
        rid.push(r.id);
        reach.push(Math.max(w0, w1) * 0.5 + K.maxBank);
      }
    }
    const n = ax.length;
    if (n === 0) return EMPTY;
    const grid = new Map();
    for (let s = 0; s < n; s++) {
      const rr = reach[s];
      const x0 = Math.min(ax[s], ax[s] + abx[s]), x1 = Math.max(ax[s], ax[s] + abx[s]);
      const ix0 = Math.floor((x0 - rr) * CELL_INV), ix1 = Math.floor((x1 + rr) * CELL_INV);
      const vertical = Math.abs(abx[s]) < 1e-9;
      for (let ix = ix0; ix <= ix1; ix++) {
        let zlo, zhi;
        if (vertical) { zlo = Math.min(az[s], az[s] + abz[s]) - rr; zhi = Math.max(az[s], az[s] + abz[s]) + rr; }
        else {
          // the part of the segment whose x lies within reach of this column
          const cx0 = ix * CELL - rr, cx1 = (ix + 1) * CELL + rr;
          let t0 = (cx0 - ax[s]) / abx[s], t1 = (cx1 - ax[s]) / abx[s];
          if (t0 > t1) { const t = t0; t0 = t1; t1 = t; }
          t0 = Math.max(0, t0); t1 = Math.min(1, t1);
          if (t0 > t1) continue;
          const z0 = az[s] + abz[s] * t0, z1 = az[s] + abz[s] * t1;
          zlo = Math.min(z0, z1) - rr; zhi = Math.max(z0, z1) + rr;
        }
        const iz0 = Math.floor(zlo * CELL_INV), iz1 = Math.floor(zhi * CELL_INV);
        for (let iz = iz0; iz <= iz1; iz++) {
          const key = cellKey(ix, iz);
          let l = grid.get(key);
          if (!l) { l = []; grid.set(key, l); }
          l.push(s);
        }
      }
    }
    const set = {
      empty: false, n, sea: SEA, grid, settings: S, rivers: Object.freeze(nz.rivers.map((r) => r.id)),
      ax: Float64Array.from(ax), az: Float64Array.from(az), abx: Float64Array.from(abx), abz: Float64Array.from(abz), len2: Float64Array.from(len2),
      wa: Float64Array.from(wa), wb: Float64Array.from(wb), ba: Float64Array.from(ba), bb: Float64Array.from(bb),
      isRiver: Uint8Array.from(isRiver.map((b) => (b ? 1 : 0))), depth: Float64Array.from(depth), bankRun: Float64Array.from(bankRun),
      minBank: Float64Array.from(minBank), maxBank: Float64Array.from(maxBank), reach: Float64Array.from(reach), segRiver: Object.freeze(rid)
    };
    return Object.freeze(set);
  }

  /** One segment's profile at (x, z) over ground h: the lowered height, or h when the segment does not touch the point. */
  function segmentY(set, s, x, z, h) {
    const sax = set.ax[s], saz = set.az[s], sabx = set.abx[s], sabz = set.abz[s];
    let t = ((x - sax) * sabx + (z - saz) * sabz) / set.len2[s];
    t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
    const px = sax + t * sabx, pz = saz + t * sabz;
    const dist = Math.sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
    const hw = (set.wa[s] + (set.wb[s] - set.wa[s]) * t) * 0.5;
    const bed = set.ba[s] + (set.bb[s] - set.ba[s]) * t;
    const surface = set.isRiver[s] ? set.sea : bed + set.depth[s];
    const shore = surface - SHORE_BELOW;
    if (dist >= hw + set.maxBank[s]) return h;                                          // nothing past hw + maxBank
    const u = hw > 0 ? dist / hw : 9.0;
    let y;
    if (u <= CORE) y = bed;
    else if (u <= 1.0) y = bed + (shore - bed) * smooth((u - CORE) / (1.0 - CORE));
    else {
      if (h <= shore) return h;
      let bank = (h - shore) * set.bankRun[s];
      bank = bank < set.minBank[s] ? set.minBank[s] : (bank > set.maxBank[s] ? set.maxBank[s] : bank);
      const sv = (dist - hw) / bank;
      if (sv >= 1.0) return h;
      y = shore + (h - shore) * smooth(sv);
    }
    return y < h ? y : h;
  }

  /** The lowered height at (x, z) for ground height h. Never throws; NaN or a point with nothing near returns h. */
  function apply(set, x, z, h) {
    if (set === undefined || set === null || set.empty) return h;
    if (!(x - x === 0) || !(z - z === 0)) return h;                         // NaN or +-Infinity
    const ix = Math.floor(x * CELL_INV), iz = Math.floor(z * CELL_INV);
    if (ix < -2048 || ix > 2047 || iz < -2048 || iz > 2047) return h;
    const list = set.grid.get(cellKey(ix, iz));
    if (list === undefined) return h;
    let out = h;
    for (let k = 0; k < list.length; k++) {
      const s = list[k];
      const y = segmentY(set, s, x, z, h);
      if (y < out) out = y;
    }
    return out;
  }

  /** Same result as apply, without the grid (every segment). For tests and for tiny sets. */
  function applyBrute(set, x, z, h) {
    if (set === undefined || set === null || set.empty) return h;
    if (!(x - x === 0) || !(z - z === 0)) return h;
    let out = h;
    for (let s = 0; s < set.n; s++) {
      const y = segmentY(set, s, x, z, h);
      if (y < out) out = y;
    }
    return out;
  }

  /** Axis-aligned bounds {minX, minZ, maxX, maxZ} of everything the set can lower, or null. */
  function bounds(set) {
    if (!set || set.empty) return null;
    let a = Infinity, b = Infinity, c = -Infinity, d = -Infinity;
    for (let s = 0; s < set.n; s++) {
      const r = set.reach[s];
      const x0 = Math.min(set.ax[s], set.ax[s] + set.abx[s]) - r, x1 = Math.max(set.ax[s], set.ax[s] + set.abx[s]) + r;
      const z0 = Math.min(set.az[s], set.az[s] + set.abz[s]) - r, z1 = Math.max(set.az[s], set.az[s] + set.abz[s]) + r;
      if (x0 < a) a = x0; if (z0 < b) b = z0; if (x1 > c) c = x1; if (z1 > d) d = z1;
    }
    return { minX: a, minZ: b, maxX: c, maxZ: d };
  }

  return {
    SEA_GAME, CORE, SHORE_BELOW, CELL, KIND, SETTINGS, MAX_RIVERS, MAX_POINTS_RIVER, MAX_POINTS_TOTAL, MERGE_M, DEFAULT_TOTAL_RADIUS,
    settingDefaults, normalize, build, apply, applyBrute, bounds, smooth, EMPTY,
    _h: { isObj, isNum, clamp, fold, trim, g, pairsOf, lookup, Sink, numOrMissing, ID_RE }
  };
});
