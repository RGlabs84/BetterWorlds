/*
 * river_trace.js - "Trace downhill from here": a JavaScript port of Tarn's `Rivers.Walk` (steepest descent), plus the thinning and bed-fitting the
 * Studio and the game's `bw_water bake` use. UMD (browser <script>, Node `require`). No dependencies; ground() is any function (x, z) -> height.
 *
 *   RiverTrace.walk({ ground, x, z, dir?, sea = 0, maxLength = 3000, lakes = [], fromLake? }) -> { points: [{x, z, h}], end, endsInWater, length }
 *       end: 'sea' | 'lake:<id>' | 'hollow' | 'max' | 'nodata'
 *       lakes: [{ id, minX, minZ, maxX, maxZ, level }]   (a step inside a lake's box and under its level ends the walk in that lake)
 *   RiverTrace.thin(points, spacing = 8)                -> the first point, then one every `spacing` metres of path, and the last point
 *   RiverTrace.fitBeds(points, ground, below = 0.4, minBed) -> bedY per point: running minimum of ground - below, never climbing (ground: a function or an array of heights)
 *
 * The rules (Tarn 0.5.0 Rivers.cs, constants StepM 2, DipM 1.5, DipSteps 8): 2 m steps; of 16 directions the lowest neighbour that is not more than
 * about 95 degrees away from the heading (dot >= -0.1) wins; the heading follows with a 0.6 blend; a step that does not go lower is crossed as a dip
 * when it is at most 1.5 m above the lowest point so far, for at most 8 such steps in a row, else the walk ends "in a hollow".
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.RiverTrace = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';
  const STEP_M = 2.0, DIP_M = 1.5, DIP_STEPS = 8, BACK_DOT = -0.1;

  function walk(o) {
    const ground = o.ground, sea = o.sea === undefined ? 0 : o.sea, max = o.maxLength === undefined ? 3000 : o.maxLength;
    const lakes = o.lakes || [];
    const out = { points: [], end: 'max', endsInWater: false, length: 0 };
    let px = +o.x, pz = +o.z;
    let h = ground(px, pz);
    if (!(h - h === 0)) { out.end = 'nodata'; return out; }
    out.points.push({ x: px, z: pz, h });
    // initial heading: the one given, else straight down the steepest of the 16 directions
    let dx, dz;
    if (o.dir && (o.dir.x * o.dir.x + o.dir.z * o.dir.z) > 1e-12) { const l = Math.hypot(o.dir.x, o.dir.z); dx = o.dir.x / l; dz = o.dir.z / l; }
    else {
      let bh = Infinity; dx = 1; dz = 0;
      for (let k = 0; k < 16; k++) {
        const a = k * Math.PI / 8, cx = Math.cos(a), cz = Math.sin(a);
        const qh = ground(px + cx * STEP_M, pz + cz * STEP_M);
        if (qh < bh) { bh = qh; dx = cx; dz = cz; }
      }
    }
    let walked = 0, low = h, climbing = 0;
    while (walked < max) {
      let bestH = Infinity, bx = px, bz = pz, bdx = dx, bdz = dz;
      for (let k = 0; k < 16; k++) {
        const a = k * Math.PI / 8, cx = Math.cos(a), cz = Math.sin(a);
        if (cx * dx + cz * dz < BACK_DOT) continue;
        const qx = px + cx * STEP_M, qz = pz + cz * STEP_M;
        const qh = ground(qx, qz);
        if (qh < bestH) { bestH = qh; bx = qx; bz = qz; bdx = cx; bdz = cz; }
      }
      if (!(bestH < Infinity)) { out.end = 'nodata'; break; }
      if (!(bestH < h - 0.02)) {
        if (bestH > low + DIP_M || ++climbing > DIP_STEPS) { out.end = 'hollow'; break; }
      }
      if (bestH < low) { low = bestH; climbing = 0; }
      if (bestH <= sea) { out.points.push({ x: bx, z: bz, h: sea }); out.end = 'sea'; out.endsInWater = true; break; }
      let hit = null;
      for (const l of lakes) {
        if (o.fromLake !== undefined && l.id === o.fromLake) continue;
        if (bx < l.minX || bx > l.maxX || bz < l.minZ || bz > l.maxZ || bestH >= l.level) continue;
        hit = l; break;
      }
      if (hit) { out.points.push({ x: bx, z: bz, h: hit.level }); out.end = 'lake:' + hit.id; out.endsInWater = true; break; }
      px = bx; pz = bz; h = bestH; walked += STEP_M;
      let nx = dx + (bdx - dx) * 0.6, nz = dz + (bdz - dz) * 0.6;
      const nl = Math.hypot(nx, nz);
      if (nl > 1e-9) { dx = nx / nl; dz = nz / nl; } else { dx = bdx; dz = bdz; }
      out.points.push({ x: px, z: pz, h });
    }
    out.length = walked;
    return out;
  }

  function thin(points, spacing) {
    spacing = spacing === undefined ? 8 : spacing;
    if (points.length <= 2) return points.slice();
    const out = [points[0]];
    let acc = 0;
    for (let i = 1; i < points.length; i++) {
      acc += Math.hypot(points[i].x - points[i - 1].x, points[i].z - points[i - 1].z);
      if (acc >= spacing - 1e-9 || i === points.length - 1) {
        if (i === points.length - 1 && out.length > 1 && acc < spacing * 0.5) out.pop();         // a stub at the end replaces the point before it
        out.push(points[i]);
        acc = 0;
      }
    }
    return out;
  }

  function fitBeds(points, ground, below, minBed) {
    // ground: a function (x, z) -> height, or an array of heights (one per point)
    below = below === undefined ? 0.4 : below;
    const beds = [];
    let prev = Infinity;
    for (let i = 0; i < points.length; i++) {
      const p = points[i];
      let v = (Array.isArray(ground) ? ground[i] : ground(p.x, p.z)) - below;
      if (!(v - v === 0)) v = prev;
      if (v > prev) v = prev;
      if (minBed !== undefined && v < minBed) v = minBed;
      beds.push(v);
      prev = v;
    }
    return beds;
  }

  return { walk, thin, fitBeds, STEP_M, DIP_M, DIP_STEPS };
});
