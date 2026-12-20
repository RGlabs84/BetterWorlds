// Node test for river_carve.js (normalisation) + river_validate.js: the JavaScript validation must give the SAME issues and the same normalised river list
// as river_cli.py on the conformance corpus.   node river_validate_test.js [corpus dir]
//   CORPUS default: /home/rohan/valheim-testbed/scratch/betterworlds-922449cb/fix/water/conformance   (made by water/tools/make_corpus.py + make_expected.py)
//   1. every corpus file: issues (severity, code, river, point) == expected.json; normalised list == expected-normalised.json
//   2. the ground fixtures (corpus/ground): the JS ground checks == the CLI's, ground read from heightmap.png with the game's formula
//   3. spot checks of rules that deserve their own assertion (id full match, exact 2.0 m, radius edge, 513 / 2048 / 2049, stop at the first error)
//   4. NEGATIVE CONTROLS: mutated copies of the sources must produce a diff against the corpus
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const zlib = require('zlib');

const CORPUS = process.argv[2] || process.env.CORPUS || '/home/rohan/valheim-testbed/scratch/betterworlds-922449cb/fix/water/conformance';
if (!fs.existsSync(path.join(CORPUS, 'expected.json'))) { console.log('SKIPPED: no corpus at ' + CORPUS + ' (see the header of this file)'); process.exit(0); }

const carveSrc = fs.readFileSync(path.join(__dirname, 'river_carve.js'), 'utf8');
const validSrc = fs.readFileSync(path.join(__dirname, 'river_validate.js'), 'utf8');
function load(carveText, validText) {
  const m1 = { exports: {} };
  vm.runInThisContext('(function (module, exports, require) {' + carveText + '\n})', { filename: 'carve.variant.js' })(m1, m1.exports, require);
  const m2 = { exports: {} };
  const fakeRequire = (name) => (name === './river_carve.js' ? m1.exports : require(name));
  vm.runInThisContext('(function (module, exports, require) {' + validText + '\n})', { filename: 'validate.variant.js' })(m2, m2.exports, fakeRequire);
  return { RC: m1.exports, RV: m2.exports };
}
function mutate(carve, valid) {
  // carve / valid: arrays of [from, to]
  let c = carveSrc, v = validSrc;
  for (const [a, b] of carve || []) { if (!c.includes(a)) throw new Error('mutation anchor missing in river_carve.js: ' + a); c = c.split(a).join(b); }
  for (const [a, b] of valid || []) { if (!v.includes(a)) throw new Error('mutation anchor missing in river_validate.js: ' + a); v = v.split(a).join(b); }
  return load(c, v);
}

let failures = 0;
function check(name, ok, detail) { console.log((ok ? 'PASS ' : 'FAIL ') + name + (detail ? '  ' + detail : '')); if (!ok) failures++; return ok; }

// ---- the game's heightmap decode (16-bit grey, non-interlaced): enough for the ground fixtures ----------------------------------------
function loadGround(dir) {
  const png = fs.readFileSync(path.join(dir, 'heightmap.png'));
  let pos = 8, w = 0, h = 0, depth = 0, ctype = 0; const idat = [];
  while (pos + 8 <= png.length) {
    const len = png.readUInt32BE(pos), type = png.toString('latin1', pos + 4, pos + 8);
    const body = png.subarray(pos + 8, pos + 8 + len); pos += 12 + len;
    if (type === 'IHDR') { w = body.readUInt32BE(0); h = body.readUInt32BE(4); depth = body[8]; ctype = body[9]; }
    else if (type === 'IDAT') idat.push(body);
    else if (type === 'IEND') break;
  }
  if (depth !== 16 || ctype !== 0) throw new Error('fixture png is not 16-bit grey');
  const raw = zlib.inflateSync(Buffer.concat(idat));
  const stride = w * 2, vals = new Uint16Array(w * h);
  let prev = Buffer.alloc(stride);
  for (let y = 0; y < h; y++) {
    const ft = raw[y * (stride + 1)];
    const line = Buffer.from(raw.subarray(y * (stride + 1) + 1, (y + 1) * (stride + 1)));
    for (let i = 0; i < stride; i++) {
      const left = i >= 2 ? line[i - 2] : 0, up = prev[i], ul = i >= 2 ? prev[i - 2] : 0;
      if (ft === 1) line[i] = (line[i] + left) & 255;
      else if (ft === 2) line[i] = (line[i] + up) & 255;
      else if (ft === 3) line[i] = (line[i] + ((left + up) >> 1)) & 255;
      else if (ft === 4) { const p = left + up - ul, pa = Math.abs(p - left), pb = Math.abs(p - up), pc = Math.abs(p - ul); line[i] = (line[i] + (pa <= pb && pa <= pc ? left : (pb <= pc ? up : ul))) & 255; }
    }
    for (let x = 0; x < w; x++) vals[y * w + x] = (line[2 * x] << 8) | line[2 * x + 1];
    prev = line;
  }
  const cfg = {}; for (const ln of fs.readFileSync(path.join(dir, 'heightmap.cfg'), 'utf8').split('\n')) { const m = /^\s*([^#;\[=][^=]*)=\s*(.+?)\s*$/.exec(ln); if (m) cfg[m[1].trim().toLowerCase()] = parseFloat(m[2]); }
  const side = 2 * (cfg['world size'] + cfg['edge size']), amount = cfg['heightmap amount'], shift = (1 - 2 * cfg['sea level adjustment']) * 200;
  return (x, z) => {
    const u = x / side + 0.5, v = 0.5 - z / side;
    if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) return null;
    const px = u * (w - 1), py = v * (h - 1);
    const x0 = Math.min(Math.floor(px), w - 1), y0 = Math.min(Math.floor(py), h - 1), x1 = Math.min(x0 + 1, w - 1), y1 = Math.min(y0 + 1, h - 1);
    const fx = px - x0, fy = py - y0;
    const a = vals[y0 * w + x0], b = vals[y0 * w + x1], c = vals[y1 * w + x0], d = vals[y1 * w + x1];
    const top = a + (b - a) * fx, bot = c + (d - c) * fx;
    return 30 + (((top + (bot - top) * fy) / 65535) * amount - 0.30) * 200 + shift;
  };
}

// ---- running a corpus file through a loaded implementation -----------------------------------------------------------------------------
function runFile(impl, name, text, opts) {
  const { RV } = impl;
  let data;
  try { data = RV.parseText(text); } catch (e) {
    return { issues: [{ severity: 'error', code: 'bad-file', river: null, point: null }], rivers: [] };
  }
  const res = RV.validate(data, opts);
  return { issues: res.issues, rivers: res.rivers, settings: res.settings };
}
const slim = (i) => { const o = { severity: i.severity, code: i.code, river: i.river }; if (i.point !== null && i.point !== undefined) o.point = i.point; return o; };
function normOf(res) {
  return res.rivers.map((r) => ({ id: r.id, name: r.name, kind: r.kind, enabled: r.enabled, depth: r.depth, clear: r.clear, source: r.source, mouth: r.mouth, noGroove: r.noGroove,
    points: r.points.map((p) => ({ index: p.idx, x: p.x, z: p.z, width: p.width, bedY: p.bed })) }));
}

const expected = JSON.parse(fs.readFileSync(path.join(CORPUS, 'expected.json'), 'utf8'));
const expectedNorm = JSON.parse(fs.readFileSync(path.join(CORPUS, 'expected-normalised.json'), 'utf8'));
const config = JSON.parse(fs.readFileSync(path.join(CORPUS, 'corpus-config.json'), 'utf8'));
const texts = {};
for (const f of Object.keys(expected)) texts[f] = fs.readFileSync(path.join(CORPUS, f), 'utf8');
const lakes = (() => { const L = fs.readFileSync(path.join(CORPUS, 'lakes.json'), 'utf8'); return L; })();

function corpusDiff(impl, quick) {
  const diffs = [];
  const lakeMap = impl.RV.lakesFromData(JSON.parse(lakes));
  for (const f of Object.keys(expected)) {
    const cfg = Object.assign({}, config._default, config[f] || {});
    const res = runFile(impl, f, texts[f], { worldTotalRadius: cfg.worldTotalRadius, lakes: cfg.lakes ? lakeMap : null });
    const got = JSON.stringify(res.issues.map(slim)), want = JSON.stringify(expected[f]);
    if (got !== want) diffs.push({ file: f, kind: 'issues', got, want });
    if (!quick) {
      const gn = JSON.stringify(normOf(res)), wn = JSON.stringify(expectedNorm[f].rivers);
      if (gn !== wn) diffs.push({ file: f, kind: 'normalised', got: gn.slice(0, 200), want: wn.slice(0, 200) });
    }
  }
  return diffs;
}

const real = load(carveSrc, validSrc);
{
  const diffs = corpusDiff(real, false);
  check('JS validation == river_cli.py on all ' + Object.keys(expected).length + ' corpus files (issues and normalised list)', diffs.length === 0, diffs.length + ' differences');
  for (const d of diffs.slice(0, 6)) console.log('   ', d.file, d.kind, '\n      got ', d.got.slice(0, 300), '\n      want', d.want.slice(0, 300));
}

// ---- ground fixtures --------------------------------------------------------------------------------------------------------------------
const GDIR = path.join(CORPUS, 'ground');
if (fs.existsSync(path.join(GDIR, 'expected.json'))) {
  const gex = JSON.parse(fs.readFileSync(path.join(GDIR, 'expected.json'), 'utf8'));
  const ground = loadGround(GDIR);
  let bad = 0, codes = new Set();
  for (const f of Object.keys(gex)) {
    const res = runFile(real, f, fs.readFileSync(path.join(GDIR, f), 'utf8'), { worldTotalRadius: 2050, ground });
    const got = JSON.stringify(res.issues.map(slim)), want = JSON.stringify(gex[f]);
    if (got !== want) { bad++; console.log('   ground diff', f, '\n      got ', got, '\n      want', want); }
    for (const i of gex[f]) codes.add(i.code);
  }
  const need = ['bed-above-ground', 'max-cut', 'overhang', 'mouth-not-sea'];
  check('ground checks (bed-above-ground, max-cut, overhang, mouth-not-sea) == the CLI on the ground fixtures', bad === 0 && need.every((c) => codes.has(c)), Object.keys(gex).length + ' files, codes ' + [...codes].join(','));
}

// ---- spot checks --------------------------------------------------------------------------------------------------------------------------
{
  const V = (data, o) => real.RV.validate(data, o || { worldTotalRadius: 10500 });
  const codes = (r) => r.issues.map((i) => i.code).join(',');
  const line = (n, dx) => Array.from({ length: n }, (_, i) => ({ x: i * dx, z: 0 }));
  check("id 'abc\\n' is bad-id (full match)", codes(V({ Rivers: [{ id: 'abc\n', kind: 'river', points: line(3, 10) }] })) === 'bad-id');
  check('points exactly 2.0 m apart are kept, 1.99 m are merged', codes(V({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: 0, z: 0 }, { x: 2, z: 0 }, { x: 4, z: 0 }, { x: 30, z: 0 }] }] })) === '' &&
    codes(V({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: 0, z: 0 }, { x: 1.99, z: 0 }, { x: 30, z: 0 }] }] })) === 'points-merged');
  check('a point exactly on the total radius is inside, 10500.001 is outside', codes(V({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: 0, z: 0 }, { x: 6300, z: 8400 }] }] })) === '' &&
    codes(V({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: 0, z: 0 }, { x: 10500.001, z: 0 }] }] })) === 'outside-world,few-points');
  const mk = (n) => ({ Rivers: Array.from({ length: n }, (_, i) => ({ id: 'r' + i, kind: 'river', points: [{ x: i, z: 0 }, { x: i + 20, z: 0 }] })) });
  check('512 rivers: no issue; 513: limit-rivers and 512 kept', codes(V(mk(512))) === '' && codes(V(mk(513))) === 'limit-rivers' && V(mk(513)).rivers.length === 512);
  const big = (n) => ({ Rivers: [{ id: 'b', kind: 'river', points: line(n, 3) }] });
  check('2048 points: fine; 2049: too-many-points', codes(V(big(2048))) === '' && codes(V(big(2049))) === 'too-many-points');
  check('stop at the first error: warnings given before it stay', codes(V({ Rivers: [{ id: 'a', kind: 'river', depth: 99, points: [{ x: 0, z: 0 }, { x: 'q', z: 0 }] }] })) === 'depth-clamped,bad-coordinate');
  check('bad-coordinate is reported once, for the first bad point', V({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: 0, z: 0 }, { x: 'q', z: 0 }, { z: 3 }] }] }).issues.filter((i) => i.code === 'bad-coordinate').length === 1);
  check('seaRelative moves every bedY limit by 30 (river -10..-1, stream -29..570) and the default bed to -depth', (() => {
    const r = real.RV.validate({ Rivers: [{ id: 'a', kind: 'river', points: [{ x: 0, z: 0, bedY: -11 }, { x: 50, z: 0 }] }, { id: 's', kind: 'stream', points: [{ x: 0, z: 100, bedY: 571 }, { x: 40, z: 100, bedY: -30 }] }] }, { seaRelative: true, worldTotalRadius: 10500 });
    return codes(r) === 'bed-clamped,bed-clamped' && r.rivers[0].points[0].bed === -10 && r.rivers[0].points[1].bed === -3 && r.rivers[1].points[0].bed === 570 && r.rivers[1].points[1].bed === -29;
  })());
}

// ---- negative controls --------------------------------------------------------------------------------------------------------------------
function mustDiffer(name, carve, valid) {
  let impl;
  try { impl = mutate(carve, valid); } catch (e) { check('NEGATIVE CONTROL ' + name, false, 'could not build the mutation: ' + e.message); return; }
  let diffs;
  try { diffs = corpusDiff(impl, false); } catch (e) { diffs = [{ file: 'crash: ' + e.message }]; }
  check('NEGATIVE CONTROL ' + name + ' must produce a diff against the corpus', diffs.length > 0, diffs.length + ' file(s) differ' + (diffs[0] ? ' (first: ' + diffs[0].file + ')' : ''));
}
mustDiffer('merge distance 2.0 -> 1.9', [['const MERGE_M = 2.0;', 'const MERGE_M = 1.9;']]);
mustDiffer('outside-world > becomes >=', [['if (p.x * p.x + p.z * p.z > R2)', 'if (p.x * p.x + p.z * p.z >= R2)']]);
mustDiffer('id regex without the end anchor', [['const ID_RE = /^[A-Za-z0-9._-]{1,40}$/;', 'const ID_RE = /^[A-Za-z0-9._-]{1,40}\\n?$/;']]);
mustDiffer('kind is not trimmed', [['const kind = typeof kraw === \'string\' ? fold(trim(kraw)) : null;', 'const kind = typeof kraw === \'string\' ? fold(kraw) : null;']]);
mustDiffer('river width minimum 8 -> 7', [['const wlo = kind === \'river\' ? 8.0 : 1.0', 'const wlo = kind === \'river\' ? 7.0 : 1.0']]);
mustDiffer('river bedY maximum 29 -> 29.5', [['const lo = SEA - 10.0, hi = SEA - 1.0;', 'const lo = SEA - 10.0, hi = SEA - 0.5;']]);
mustDiffer('stream bed-level pass removed', [['if (prev !== null && p.bed > prev) { p.bed = prev; cnt++; if (first === null) first = p.idx; }', 'if (false) { }']]);
mustDiffer('limit 512 rivers -> 513', [['MAX_RIVERS = 512', 'MAX_RIVERS = 513']]);
mustDiffer('the last point is no longer always kept', [['if (j === inside.length - 1) {', 'if (false) {']]);
mustDiffer('sharp-turn threshold -0.5 -> -0.6', [], [['if (dot < -0.5 &&', 'if (dot < -0.6 &&']]);
mustDiffer('mouth-far allowance 3 x width -> 2 x width', [], [['d > 3.0 * lw + 8.0', 'd > 2.0 * lw + 8.0']]);
mustDiffer('mouth-far measured to the vertices instead of the segments', [], [['const d = polylineDist(last.x, last.z, tgt.points);', 'const d = Math.min.apply(null, tgt.points.map((p) => Math.hypot(last.x - p.x, last.z - p.z)));']]);
mustDiffer('lake source-far factor 1.35 -> 1.5', [], [['if (d > 1.35 * L[2]) sink.add(\'warning\', \'source-far\'', 'if (d > 1.5 * L[2]) sink.add(\'warning\', \'source-far\'']]);
mustDiffer('dup-key detection removed', [['else if (!dup) { dup = true;', 'else if (false) { dup = true;']]);
mustDiffer('unknown-link no longer excludes dropped rivers', [], [['if (mth.kind === \'river\' && !byId.has(mth.id))', 'if (false)']]);

console.log(failures === 0 ? '\nALL PASSED' : '\n' + failures + ' FAILED');
process.exit(failures === 0 ? 0 : 1);
