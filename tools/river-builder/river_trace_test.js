// Node test for river_trace.js (Tarn's steepest-descent walk, thinning and bed fitting): `node river_trace_test.js`
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const SRC = fs.readFileSync(path.join(__dirname, 'river_trace.js'), 'utf8');
function load(text) { const m = { exports: {} }; vm.runInThisContext('(function (module, exports) {' + text + '\n})', { filename: 'trace.variant.js' })(m, m.exports); return m.exports; }
function variant(a, b) { if (!SRC.includes(a)) throw new Error('anchor missing: ' + a); return load(SRC.split(a).join(b)); }

let failures = 0;
function check(name, ok, detail) { console.log((ok ? 'PASS ' : 'FAIL ') + name + (detail ? '  ' + detail : '')); if (!ok) failures++; return ok; }

function suite(T) {
  const r = {};
  // a bowl: ends in a hollow at the bottom
  {
    const g = (x, z) => 0.001 * (x * x + z * z) - 20;
    const w = T.walk({ ground: g, x: 120, z: 40, sea: -100 });
    const last = w.points[w.points.length - 1];
    r.bowl = { ok: w.end === 'hollow' && Math.hypot(last.x, last.z) < 8 && w.points.length > 30, detail: w.end + ' at ' + last.x.toFixed(1) + ',' + last.z.toFixed(1) + ' after ' + w.points.length + ' points' };
  }
  // a slope to the sea: 50 - 0.05 x reaches 0 at x = 1000
  {
    const g = (x, z) => 50 - 0.05 * x;
    const w = T.walk({ ground: g, x: 0, z: 0, sea: 0 });
    const last = w.points[w.points.length - 1];
    r.sea = { ok: w.end === 'sea' && w.endsInWater && last.h === 0 && Math.abs(last.x - 1000) < 6 && w.length > 990 && w.length < 1010, detail: w.end + ', x ' + last.x.toFixed(1) + ', length ' + w.length };
  }
  // a lake of the project in the way (box x 400..600, level 30): the slope is at 30 m at x = 400
  {
    const g = (x, z) => 50 - 0.05 * x;
    const lake = { id: 'L', minX: 400, minZ: -100, maxX: 600, maxZ: 100, level: 30 };
    const w = T.walk({ ground: g, x: 0, z: 0, sea: 0, lakes: [lake] });
    const skip = T.walk({ ground: g, x: 0, z: 0, sea: 0, lakes: [lake], fromLake: 'L' });
    const last = w.points[w.points.length - 1];
    r.lake = { ok: w.end === 'lake:L' && last.h === 30 && last.x > 399 && last.x < 410 && skip.end === 'sea', detail: w.end + ' at x ' + last.x + ', fromLake -> ' + skip.end };
  }
  // the maximum length
  {
    const w = T.walk({ ground: (x, z) => 500 - 0.05 * x, x: 0, z: 0, sea: 0, maxLength: 100 });
    r.max = { ok: w.end === 'max' && w.length === 100 && w.points.length === 51, detail: w.end + ' ' + w.length + ' m, ' + w.points.length + ' points' };
  }
  // a channel (steep walls, so the water cannot go round) with a cross ridge: a net dip of 1.3 m is crossed, 1.6 m is a hollow
  {
    const ch = (H) => (x, z) => 100 - 0.05 * x + 10 * Math.abs(z) + ((x >= 100 && x <= 106) ? H : 0);
    const a = T.walk({ ground: ch(1.4), x: 0, z: 0, sea: 0, maxLength: 400 });
    const b = T.walk({ ground: ch(1.7), x: 0, z: 0, sea: 0, maxLength: 400 });
    r.dip = { ok: a.end === 'max' && a.points[a.points.length - 1].x > 300 && b.end === 'hollow' && b.points[b.points.length - 1].x < 100, detail: 'ridge 1.4: ' + a.end + ' at x ' + a.points[a.points.length - 1].x.toFixed(0) + '; ridge 1.7: ' + b.end + ' at x ' + b.points[b.points.length - 1].x.toFixed(0) };
  }
  // a flat shelf in the channel: 6 steps of no descent are crossed, 20 are a hollow
  {
    const shelf = (W) => (x, z) => 100 - 0.05 * x + 10 * Math.abs(z) + (x >= 100 ? 0.05 * Math.min(x - 100, W) : 0);
    const a = T.walk({ ground: shelf(12), x: 0, z: 0, sea: 0, maxLength: 600 });
    const b = T.walk({ ground: shelf(40), x: 0, z: 0, sea: 0, maxLength: 600 });
    r.shelf = { ok: a.end === 'max' && b.end === 'hollow', detail: '12 m shelf: ' + a.end + '; 40 m shelf: ' + b.end };
  }
  // the first step never goes back (about 95 degrees at most from the heading): ground rises along +x, heading +x, the lowest neighbour is behind it
  {
    const w = T.walk({ ground: (x, z) => x, x: 0, z: 0, sea: -1000, dir: { x: 1, z: 0 }, maxLength: 200 });
    r.noturn = { ok: w.points[1].x > -1e-9 && Math.abs(Math.abs(w.points[1].z) - 2) < 1e-9, detail: 'first step to ' + w.points[1].x.toFixed(2) + ', ' + w.points[1].z.toFixed(2) + ' (sideways, 90 degrees)' };
  }
  // thinning
  {
    const pts = []; for (let i = 0; i <= 100; i++) pts.push({ x: i * 2, z: 0, h: 0 });
    const t = T.thin(pts, 8);
    const gaps = t.slice(1).map((p, i) => p.x - t[i].x);
    const t2 = T.thin(pts.slice(0, 7), 8);               // 12 m path: first + last (the 8 m point is kept, the 12 m end stub replaces nothing)
    r.thin = { ok: t[0] === pts[0] && t[t.length - 1] === pts[100] && gaps.slice(0, -1).every((g) => g === 8) && gaps[gaps.length - 1] >= 4 && t.length === 26 && t2[t2.length - 1].x === 12, detail: t.length + ' points, gaps ' + gaps.slice(0, 3) + '...' + gaps.slice(-2) };
  }
  // bed fitting
  {
    const g = (x, z) => 50 + 5 * Math.sin(x / 40) - 0.02 * x;
    const pts = []; for (let i = 0; i < 60; i++) pts.push({ x: i * 8, z: 0 });
    const beds = T.fitBeds(pts, g, 0.4);
    let mono = true; for (let i = 1; i < beds.length; i++) if (beds[i] > beds[i - 1] + 1e-12) mono = false;
    const under = beds.every((b, i) => b <= g(pts[i].x, 0) - 0.4 + 1e-9);
    const first = Math.abs(beds[0] - (g(0, 0) - 0.4)) < 1e-9;
    const floor = T.fitBeds(pts, () => -100, 0.4, -29).every((b) => b === -29);
    r.beds = { ok: mono && under && first && floor, detail: 'monotone ' + mono + ', under ground ' + under + ', first ' + first + ', floor ' + floor };
  }
  // never throws on garbage ground
  {
    let ok = true;
    for (const g of [() => NaN, () => Infinity, () => -Infinity, (x, z) => (x > 5 ? NaN : 1)]) { try { const w = T.walk({ ground: g, x: 0, z: 0 }); if (!w.points) ok = false; } catch (e) { ok = false; } }
    r.garbage = { ok, detail: 'NaN / Infinity ground' };
  }
  return r;
}

const real = suite(load(SRC));
for (const [k, v] of Object.entries(real)) check('trace: ' + k, v.ok, v.detail);

function mustFail(name, T, keys) {
  const r = suite(T);
  const failed = keys.filter((k) => !r[k].ok);
  check('NEGATIVE CONTROL ' + name + ': ' + keys.join('/') + ' must FAIL', failed.length === keys.length, 'failed: ' + (failed.join(',') || 'none (BAD)'));
}
mustFail('turning back allowed (BACK_DOT -0.1 -> -1.1)', variant('BACK_DOT = -0.1', 'BACK_DOT = -1.1'), ['noturn']);
mustFail('dip allowance 1.5 -> 1.0', variant('DIP_M = 1.5', 'DIP_M = 1.0'), ['dip']);
mustFail('dip steps 8 -> 2', variant('DIP_STEPS = 8', 'DIP_STEPS = 2'), ['shelf']);
mustFail('dip steps 8 -> 40', variant('DIP_STEPS = 8', 'DIP_STEPS = 40'), ['shelf']);
mustFail('the sea no longer ends the walk', variant('if (bestH <= sea) {', 'if (false) {'), ['sea']);
mustFail('lakes ignored', variant('for (const l of lakes) {', 'for (const l of []) {'), ['lake']);
mustFail('step 2 m -> 3 m', variant('STEP_M = 2.0', 'STEP_M = 3.0'), ['max']);
mustFail('thin keeps every point', variant('if (acc >= spacing - 1e-9 || i === points.length - 1) {', 'if (true) {'), ['thin']);
mustFail('fitBeds may climb', variant('if (v > prev) v = prev;', ''), ['beds']);

console.log(failures === 0 ? '\nALL PASSED' : '\n' + failures + ' FAILED');
process.exit(failures === 0 ? 0 : 1);
