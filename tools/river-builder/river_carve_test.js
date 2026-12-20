// Node test for river_carve.js: `node river_carve_test.js` (exit code 1 on any failure).
//   1. the 22 parity vectors of water/carve_vectors.json to 0.001 m
//   2. the grid-indexed result equals a brute-force carve_ref.py re-implementation on 100,000 random points (100 km coordinates included)
//   3. never raises: garbage input returns h or lowers it, never throws, never raises the ground
//   4. continuity at the three profile boundaries (core edge, water edge, bank end) and along random lines
//   5. NEGATIVE CONTROLS: copies of the source with SHORE_BELOW 0.25 -> 0.75, CORE 0.6 -> 0.5, a broken bank end and a broken grid must FAIL the tests above
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const SRC = path.join(__dirname, 'river_carve.js');
const VECTORS = process.env.CARVE_VECTORS || path.join(__dirname, 'carve_vectors.json');
const srcText = fs.readFileSync(SRC, 'utf8');
let RC_FOR_GEN = null;       // set after the real module is loaded

function loadFrom(text) {
  const m = { exports: {} };
  const fn = vm.runInThisContext('(function (module, exports, require) {' + text + '\n})', { filename: 'river_carve.variant.js' });
  fn(m, m.exports, require);
  return m.exports;
}
function variant(from, to, from2, to2) {
  let t = srcText;
  for (const [a, b] of [[from, to], [from2, to2]]) {
    if (a === undefined) continue;
    if (!t.includes(a)) throw new Error('mutation anchor not found: ' + a);
    t = t.split(a).join(b);
  }
  return loadFrom(t);
}

// ---- the reference, re-implemented here exactly as water/carve_ref.py does it (independent of river_carve.js) -------------------------
const REF = (() => {
  const SEA = 30.0, CORE = 0.6, SHORE_BELOW = 0.25;
  const smooth = (x) => { x = x < 0 ? 0 : (x > 1 ? 1 : x); return x * x * (3 - 2 * x); };
  const lerp = (a, b, t) => a + (b - a) * t;
  const DEF = {
    river: { width: 24.0, depth: 3.0, bankRun: 2.5, minBank: 4.0, maxBank: 60.0 },
    stream: { width: 4.0, depth: 0.6, bankRun: 2.0, minBank: 2.0, maxBank: 12.0 }
  };
  function carveOne(river, x, z, h) {
    const d = DEF[river.kind];
    const pts = river.points.map((p) => [p.x, p.z, p.width !== undefined ? p.width : d.width,
      (p.bedY !== undefined && p.bedY !== null) ? p.bedY : (river.kind === 'river' ? SEA - d.depth : NaN)]);
    let out = h;
    for (let i = 0; i + 1 < pts.length; i++) {
      const [ax, az, aw, abed] = pts[i], [bx, bz, bw, bbed] = pts[i + 1];
      const abx = bx - ax, abz = bz - az, len2 = abx * abx + abz * abz;
      if (len2 < 1.0) continue;
      let t = ((x - ax) * abx + (z - az) * abz) / len2;
      t = t < 0 ? 0 : (t > 1 ? 1 : t);
      const px = ax + t * abx, pz = az + t * abz;
      const dist = Math.sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
      const hw = lerp(aw, bw, t) * 0.5, bed = lerp(abed, bbed, t);
      const surface = river.kind === 'river' ? SEA : bed + d.depth;
      const shore = surface - SHORE_BELOW;
      if (dist >= hw + d.maxBank) continue;
      const u = hw > 0 ? dist / hw : 9.0;
      let y;
      if (u <= CORE) y = bed;
      else if (u <= 1.0) y = lerp(bed, shore, smooth((u - CORE) / (1.0 - CORE)));
      else {
        if (h <= shore) continue;
        let bank = (h - shore) * d.bankRun;
        bank = bank < d.minBank ? d.minBank : (bank > d.maxBank ? d.maxBank : bank);
        const s = (dist - hw) / bank;
        if (s >= 1.0) continue;
        y = lerp(shore, h, smooth(s));
      }
      if (y < out) out = y;
    }
    return out;
  }
  return {
    // WATER-DESIGN 3.3.3: the lowest of h and the profile of every segment of every enabled river, all computed from the ORIGINAL ground h
    carve(rivers, x, z, h) { let out = h; for (const r of rivers) { const y = carveOne(r, x, z, h); if (y < out) out = y; } return out; },
    // carve_ref.py's carve(): feeds the lowered h of one river into the next (order dependent). Kept only to measure how far it differs.
    carveSequential(rivers, x, z, h) { for (const r of rivers) h = carveOne(r, x, z, h); return h; },
    carveOne
  };
})();

// ---- deterministic random --------------------------------------------------------------------------------------------------------
let seed = 20261018;
function rnd() { seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0; return seed / 4294967296; }
const rr = (a, b) => a + (b - a) * rnd();

function randomRivers() {
  const rivers = [];
  for (let i = 0; i < 60; i++) {
    const kind = i % 3 === 0 ? 'stream' : 'river';
    const far = i % 5 === 0;
    let cx, cz;
    if (far) { const a = rnd() * 6.2832, rad = rr(90000, 96000); cx = Math.cos(a) * rad; cz = Math.sin(a) * rad; }   // 100 km coordinates
    else { cx = rr(-9000, 9000); cz = rr(-9000, 9000); }
    const n = 2 + Math.floor(rnd() * 12);
    const pts = [];
    let x = cx, z = cz, heading = rnd() * 6.28, bed = rr(150, 300);
    for (let k = 0; k < n; k++) {
      const p = { x, z };
      if (rnd() < 0.8) p.width = kind === 'river' ? rr(8, 80) : rr(1, 12);
      if (kind === 'stream') { p.bedY = bed; bed -= rr(0, 10); }
      else if (rnd() < 0.3) p.bedY = rr(21, 29);
      pts.push(p);
      const step = rnd() < 0.2 ? rr(2.5, 6) : rr(8, far ? 400 : 700);      // points are at least 2 m apart (closer ones are merged by the normalisation)
      heading += rr(-1.6, 1.6);
      x += Math.cos(heading) * step; z += Math.sin(heading) * step;
    }
    rivers.push({ id: 'r' + i, kind, points: pts });
  }
  // the only way a segment under 1 m survives the normalisation: a river whose two points are less than 1 m apart (the last point is always kept)
  rivers.push({ id: 'short', kind: 'river', points: [{ x: 1000, z: 1000, width: 30 }, { x: 1000.6, z: 1000, width: 30 }] });
  rivers.push({ id: 'short2', kind: 'stream', points: [{ x: -2000, z: 500, bedY: 80 }, { x: -2000, z: 500.9, bedY: 79 }] });
  // the generator must produce VALID rivers (nothing clamped, merged or dropped), otherwise the raw reference and the normalised set differ legitimately
  const nz = RC_FOR_GEN.normalize({ Rivers: rivers });
  const issues = [];
  for (const [, b] of nz.sink.buckets) for (const it of b) issues.push(it.code);
  if (issues.length || nz.rivers.length !== rivers.length) throw new Error('test generator made an invalid river file: ' + issues.slice(0, 5).join(','));
  return rivers;
}

let failures = 0;
function check(name, ok, detail) {
  console.log((ok ? 'PASS ' : 'FAIL ') + name + (detail ? '  ' + detail : ''));
  if (!ok) failures++;
  return ok;
}

// ---- the test bodies, parameterised by the module under test ---------------------------------------------------------------------
function vectorTest(RC) {
  const v = JSON.parse(fs.readFileSync(VECTORS, 'utf8'));
  const set = RC.build({ Rivers: v.rivers });
  let bad = 0, worst = 0;
  for (const c of v.cases) {
    const out = RC.apply(set, c.x, c.z, c.h);
    const e = Math.abs(out - c.out);
    if (!(e <= (v.tolerance_m || 0.001))) bad++;
    if (e > worst) worst = e;
  }
  return { ok: bad === 0, detail: v.cases.length + ' vectors, ' + bad + ' off, worst ' + worst.toExponential(2) + ' m' };
}

function gridTest(RC, count) {
  const rivers = randomRivers();
  const set = RC.build({ Rivers: rivers });
  const segs = set.n;
  let bad = 0, worst = 0, lowered = 0;
  const near = [];
  for (const r of rivers) for (let i = 0; i + 1 < r.points.length; i++) near.push([r.points[i], r.points[i + 1]]);
  for (let i = 0; i < count; i++) {
    let x, z;
    const m = rnd();
    if (m < 0.7) {                                    // near a segment (inside and just outside the carve reach)
      const [a, b] = near[Math.floor(rnd() * near.length)];
      const t = rnd();
      x = a.x + (b.x - a.x) * t + rr(-150, 150); z = a.z + (b.z - a.z) * t + rr(-150, 150);
    } else if (m < 0.85) { x = rr(-102000, 102000); z = rr(-102000, 102000); }
    else { x = (rnd() < 0.5 ? -1 : 1) * rr(95000, 102000); z = rr(-60000, 60000); }          // 100 km coordinates
    const h = rr(-10, 220);
    const ref = REF.carve(rivers, x, z, h);
    const got = RC.apply(set, x, z, h);
    const e = Math.abs(ref - got);
    if (e > 1e-9) { bad++; if (bad <= 3) console.log('   mismatch at', x, z, h, 'ref', ref, 'got', got); }
    if (e > worst) worst = e;
    if (ref < h) lowered++;
  }
  return { ok: bad === 0 && lowered > count * 0.02, detail: count + ' points, ' + segs + ' segments, ' + lowered + ' lowered, ' + bad + ' mismatches, worst ' + worst.toExponential(2) };
}

function neverRaisesTest(RC) {
  const set = RC.build({ Rivers: randomRivers() });
  const odd = [NaN, Infinity, -Infinity, 1e300, -1e300, 0, -0, 5e-324, 1e9, -1e9, 99999.5, 2048 * 256, 2047.9999 * 256, -2048 * 256 - 1];
  let thrown = 0, raised = 0, n = 0;
  const probe = (x, z, h) => {
    n++;
    let out;
    try { out = RC.apply(set, x, z, h); } catch (e) { thrown++; return; }
    if (Number.isFinite(h) && Number.isFinite(out) === false && Number.isFinite(x) && Number.isFinite(z)) raised++;
    if (Number.isFinite(h) && out > h) raised++;
    if (!Number.isFinite(h) && !Object.is(out, h) && !(Number.isNaN(out) && Number.isNaN(h))) raised++;
  };
  // ground that is already lower than the channel floor must stay as it is (the carve never raises)
  const lowSet = RC.build({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: 0, z: 0 }, { x: 100, z: 0 }] }, { id: 's', kind: 'stream', points: [{ x: 0, z: 200, bedY: 90 }, { x: 100, z: 200, bedY: 88 }] }] });
  for (const [x, z, h] of [[50, 0, 26.9], [50, 0, 20], [50, 0, -5], [50, 5, 10], [50, 200, 85], [50, 202, 80], [50, 200, 0]]) {
    n++;
    if (RC.apply(lowSet, x, z, h) > h) raised++;
  }
  for (const x of odd) for (const z of odd) for (const h of [NaN, Infinity, -Infinity, 0, 30, 200, -50, 1e300]) probe(x, z, h);
  for (let i = 0; i < 200000; i++) probe(rr(-3e5, 3e5), rr(-3e5, 3e5), rr(-100, 700));
  // empty / junk sets
  for (const junk of [undefined, null, RC.EMPTY, RC.build({}), RC.build({ Rivers: 5 }), RC.build('not json'), RC.build({ Rivers: [{ id: 'a' }] })]) {
    n++;
    try { if (RC.apply(junk, 5, 5, 40) !== 40) raised++; } catch (e) { thrown++; }
  }
  return { ok: thrown === 0 && raised === 0, detail: n + ' calls, ' + thrown + ' threw, ' + raised + ' raised the ground or changed a non-finite h' };
}

function continuityTest(RC) {
  // A straight 24 m river along +x at z = 0 over flat ground h = 40. Across the profile (z from 0 outward) the height must have no jump.
  const set = RC.build({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: -5000, z: 0 }, { x: 5000, z: 0 }] }] });
  const hw = 12, h = 40, eps = 1e-7;
  const edges = [hw * 0.6, hw, hw + 25.6];                       // core edge, water edge, bank end for this ground (bank 25.625)
  let worst = 0;
  for (const e0 of edges) {
    const a = RC.apply(set, 0, e0 - eps, h), b = RC.apply(set, 0, e0 + eps, h);
    worst = Math.max(worst, Math.abs(a - b));
  }
  // along random lines the height may only change as fast as the profile allows (bank slope bounded by 1.5 * range / minBank)
  const L = 1.5 * 200 / 4;
  let bad = 0;
  const rivers = randomRivers();
  const s2 = RC.build({ Rivers: rivers });
  for (let i = 0; i < 40000; i++) {
    const r = rivers[Math.floor(rnd() * rivers.length)];
    const p = r.points[Math.floor(rnd() * r.points.length)];
    const x = p.x + rr(-120, 120), z = p.z + rr(-120, 120), hh = rr(20, 160);
    const d = 1e-3;
    const a = RC.apply(s2, x, z, hh), b = RC.apply(s2, x + d, z, hh);
    if (Math.abs(a - b) > (L * 2 + 1) * d) bad++;
  }
  return { ok: worst < 1e-4 && bad === 0, detail: 'boundary jump ' + worst.toExponential(2) + ' m (limit 1e-4), ' + bad + ' slope violations in 40000 lines' };
}

function runAll(RC, label, count) {
  const out = {};
  out.vectors = vectorTest(RC);
  out.grid = gridTest(RC, count);
  out.never = neverRaisesTest(RC);
  out.cont = continuityTest(RC);
  return out;
}

// =============================== real run ==================================================================================
const RC = loadFrom(srcText);
RC_FOR_GEN = RC;
{
  const r = runAll(RC, 'real', 100000);
  check('22 parity vectors to 0.001 m', r.vectors.ok, r.vectors.detail);
  check('grid index == brute force (carve_ref semantics) on 100,000 random points incl. 100 km', r.grid.ok, r.grid.detail);
  check('never raises, never throws, never raises the ground', r.never.ok, r.never.detail);
  check('continuity at core edge / water edge / bank end, slope bound along random lines', r.cont.ok, r.cont.detail);
}
// a second batch of the grid test with a different seed region (more points near the world edge)
{
  const r = gridTest(RC, 100000);
  check('grid index == brute force, second 100,000 points', r.ok, r.detail);
}

// INFO (not a failure): carve_ref.py's carve() composes rivers one after the other. Measure the difference to the documented min-over-all-segments.
{
  const rivers = randomRivers();
  let worst = 0, differing = 0, n = 0;
  for (let i = 0; i < 40000; i++) {
    const r = rivers[Math.floor(rnd() * rivers.length)], p = r.points[Math.floor(rnd() * r.points.length)];
    const x = p.x + rr(-100, 100), z = p.z + rr(-100, 100), h = rr(30, 200);
    const a = REF.carve(rivers, x, z, h), b = REF.carveSequential(rivers, x, z, h);
    n++; if (Math.abs(a - b) > 1e-9) { differing++; worst = Math.max(worst, Math.abs(a - b)); }
  }
  console.log('INFO  carve_ref.py carve() (sequential rivers) vs min-over-all-segments: ' + differing + ' of ' + n + ' samples near rivers differ, worst ' + worst.toFixed(2) + ' m (only where two corridors overlap; the 22 vectors never overlap)');
}

// =============================== negative controls =========================================================================
function mustFail(name, mod, which) {
  const r = runAll(mod, name, 20000);
  const failed = which.filter((k) => !r[k].ok);
  check('NEGATIVE CONTROL ' + name + ': the test(s) ' + which.join(' / ') + ' must FAIL', failed.length === which.length, 'failed: ' + (failed.join(', ') || 'none (BAD: the control did not fail)') + ' | ' + which.map((k) => r[k].detail).join(' | '));
}
mustFail('SHORE_BELOW 0.25 -> 0.75', variant('const SHORE_BELOW = 0.25;', 'const SHORE_BELOW = 0.75;'), ['vectors', 'grid']);
mustFail('CORE 0.6 -> 0.5', variant('const CORE = 0.6; ', 'const CORE = 0.5; '), ['vectors', 'grid']);
mustFail('bank end closes early (sv >= 1 -> sv >= 0.5)', variant('if (sv >= 1.0) return h;', 'if (sv >= 0.5) return h;'), ['vectors', 'grid']);
mustFail('discontinuous bank (shore + 0.3)', variant('y = shore + (h - shore) * smooth(sv);', 'y = shore + 0.3 + (h - shore - 0.3) * smooth(sv);'), ['cont']);
mustFail('the ground may be raised (both min guards removed)', variant('return y < h ? y : h;', 'return y;', 'if (y < out) out = y;\n    }\n    return out;\n  }\n\n  /** Same result as apply', 'out = y;\n    }\n    return out;\n  }\n\n  /** Same result as apply'), ['never']);
mustFail('grid loses cells (iz1 shrunk)', variant('const iz0 = Math.floor(zlo * CELL_INV), iz1 = Math.floor(zhi * CELL_INV);', 'const iz0 = Math.floor(zlo * CELL_INV), iz1 = Math.floor(zhi * CELL_INV) - 1;'), ['grid']);
mustFail('apply throws on NaN (guard removed)', variant("if (!(x - x === 0) || !(z - z === 0)) return h;                         // NaN or +-Infinity", "if (set.__throwOnNaN) throw new Error('x'); if (x !== x) throw new Error('NaN');"), ['never']);

console.log(failures === 0 ? '\nALL PASSED' : '\n' + failures + ' FAILED');
process.exit(failures === 0 ? 0 : 1);
