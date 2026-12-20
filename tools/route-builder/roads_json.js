/*
 * roads_json.js - BetterWorlds roads.json in JavaScript (the Studio side of the road field).
 *
 * roads.json is the file of roads that are part of WORLD GENERATION (painted, kept clear of trees, optionally carved), see ROADS-DESIGN.md and tools/route-builder/route_cli.py.
 * This module writes THE canonical text of it: byte for byte the same as the game's RoadNetWriter (modules/BetterWorlds.Routes/Roads/RoadNet.cs) and route_cli.py's write_roads_json,
 * so a file made here, by the command line or by the game is the same file for the same roads. It also reads the data the road field is made from:
 *   valtima-routes.json (UO's roads and streets)  -> fromUo
 *   valtima-roads.json  (the start-island docks)  -> fromValtimaRoads
 *   routes.json         (roads carved on load)    -> fromRoutes
 * and converts the Studio's own route objects (datum: metres above sea, sea = 0) to roads and back.
 *
 * No dependencies. UMD: `RoadsJson` in a browser, module.exports under node.
 *
 * Road members (the game's RoadDef): Id, Name, Group, Style (0 dirt, 1 paved, 2 cobblestone, 3 cleared track), Width, Enabled, Clear, ClearMargin, DryOnly, Carve, MaxGrade,
 * Points (flat [x, z, x, z, ...], every height snaps to the terrain), Waypoints ([{x, y, z}], absolute game Y with sea level 30; y <= 0 snaps), ColorHex, AutoBridges,
 * StartPointName / StartPoint / EndPointName / EndPoint.
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.RoadsJson = factory();
}(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  var FORMAT = 1;
  var SEA_Y = 30;
  var DEFAULT_COLOR = '#fbbf24';
  var LIMITS = { maxRoads: 8192, maxPointsPerRoad: 65536, maxTotalPoints: 1000000, width: [1, 40], margin: [0, 16], grade: [0, 2] };
  var STYLE_NAMES = { dirttrail: 0, pavedstone: 1, cobblestone: 2, clearedtrack: 3 };

  // ---- numbers: the game keeps every position as a float32; widths to 3 decimals, coordinates to 2, half-even (a float32 times 100 or 1000 is exact in a double)
  var f32 = Math.fround;
  function roundHalfEven(x) {
    var f = Math.floor(x), d = x - f;
    if (d < 0.5) return f;
    if (d > 0.5) return f + 1;
    return (f % 2 === 0) ? f : f + 1;
  }
  function round(v, decimals) {
    var p = decimals === 2 ? 100 : 1000;
    return roundHalfEven(v * p) / p;
  }
  function fmtCoord(x) {
    var v = f32(Number(x));
    if (!isFinite(v)) return '0';
    var r = round(v, 2);
    if (r === 0) return '0';
    var s = r.toFixed(2);
    if (s.indexOf('.') >= 0) s = s.replace(/0+$/, '').replace(/\.$/, '');
    return s;
  }
  function fmtFloat(x) {
    var v = f32(Number(x));
    if (!isFinite(v)) return '0.0';
    var r = round(v, 3);
    if (r === 0) return '0.0';
    var s = r.toFixed(3).replace(/0+$/, '');
    if (s.charAt(s.length - 1) === '.') s += '0';
    return s;
  }
  function jstr(s) {
    s = String(s == null ? '' : s);
    var out = '"';
    for (var i = 0; i < s.length; i++) {
      var ch = s.charAt(i), o = s.charCodeAt(i);
      if (ch === '"') out += '\\"';
      else if (ch === '\\') out += '\\\\';
      else if (ch === '\n') out += '\\n';
      else if (ch === '\r') out += '\\r';
      else if (ch === '\t') out += '\\t';
      else if (ch === '\b') out += '\\b';
      else if (ch === '\f') out += '\\f';
      else if (o < 0x20 || o === 0x7f) out += '\\u' + ('0000' + o.toString(16)).slice(-4);
      else out += ch;
    }
    return out + '"';
  }
  function bool(b) { return b ? 'true' : 'false'; }

  // ---- reading the members of a road in any casing
  function lower(d) {
    var o = {};
    if (d && typeof d === 'object') Object.keys(d).forEach(function (k) { o[k.toLowerCase()] = d[k]; });
    return o;
  }
  function styleInt(v) {
    if (typeof v === 'boolean') return 1;
    if (typeof v === 'number' && isFinite(v)) return Math.trunc(v);
    if (typeof v === 'string') {
      var s = v.trim().toLowerCase();
      if (Object.prototype.hasOwnProperty.call(STYLE_NAMES, s)) return STYLE_NAMES[s];
      var n = parseInt(s, 10);
      return isNaN(n) ? 1 : n;
    }
    return 1;
  }
  function vec(v) {
    if (Array.isArray(v) && v.length === 3) return [Number(v[0]) || 0, Number(v[1]) || 0, Number(v[2]) || 0];
    var d = lower(v);
    return [Number(d.x) || 0, Number(d.y) || 0, Number(d.z) || 0];
  }
  function nonzero(v) { return v[0] !== 0 || v[1] !== 0 || v[2] !== 0; }
  function num(v, dflt) { return (v === undefined || v === null || !isFinite(Number(v))) ? dflt : Number(v); }

  /** A road object (any member casing, missing members) -> the object the writer uses. */
  function normalise(r) {
    var d = lower(r);
    return {
      Id: String(d.id == null ? '' : d.id),
      Name: String(d.name == null ? '' : d.name),
      Group: String(d.group == null ? '' : d.group),
      Style: styleInt(d.style === undefined ? 1 : d.style),
      Width: num(d.width, 4.0),
      Enabled: d.enabled === undefined ? true : !!d.enabled,
      Clear: d.clear === undefined ? true : !!d.clear,
      ClearMargin: num(d.clearmargin, 1.5),
      DryOnly: d.dryonly === undefined ? true : !!d.dryonly,
      Carve: d.carve === undefined ? false : !!d.carve,
      MaxGrade: num(d.maxgrade, 0.2),
      ColorHex: d.colorhex ? String(d.colorhex) : DEFAULT_COLOR,
      AutoBridges: d.autobridges === undefined ? true : !!d.autobridges,
      StartPointName: String(d.startpointname == null ? '' : d.startpointname),
      StartPoint: vec(d.startpoint !== undefined ? d.startpoint : d.pointa),
      EndPointName: String(d.endpointname == null ? '' : d.endpointname),
      EndPoint: vec(d.endpoint !== undefined ? d.endpoint : d.pointb),
      Waypoints: (Array.isArray(d.waypoints) ? d.waypoints : []).map(vec),
      Points: (Array.isArray(d.points) ? d.points : []).map(Number)
    };
  }

  function vecText(v) { return '{ "x": ' + fmtCoord(v[0]) + ', "y": ' + fmtCoord(v[1]) + ', "z": ' + fmtCoord(v[2]) + ' }'; }

  /** The canonical text of a roads.json. net = { Format?, PaintMapClears?, Roads: [road objects] }. */
  function write(net) {
    var roads = (net && Array.isArray(net.Roads) ? net.Roads : []).map(normalise);
    var fmt = (net && net.Format) ? (net.Format | 0) : FORMAT;
    var out = '{\n  "Format": ' + fmt + ',\n  "PaintMapClears": ' + bool(net && net.PaintMapClears) + ',\n';
    if (roads.length === 0) return out + '  "Roads": []\n}\n';
    out += '  "Roads": [\n';
    roads.forEach(function (r, i) {
      var m = ['"Id": ' + jstr(r.Id), '"Name": ' + jstr(r.Name)];
      if (r.Group) m.push('"Group": ' + jstr(r.Group));
      m.push('"Style": ' + r.Style);
      m.push('"Width": ' + fmtFloat(r.Width));
      m.push('"Enabled": ' + bool(r.Enabled));
      m.push('"Clear": ' + bool(r.Clear));
      m.push('"ClearMargin": ' + fmtFloat(r.ClearMargin));
      m.push('"DryOnly": ' + bool(r.DryOnly));
      m.push('"Carve": ' + bool(r.Carve));
      m.push('"MaxGrade": ' + fmtFloat(r.MaxGrade));
      if (r.ColorHex && r.ColorHex !== DEFAULT_COLOR) m.push('"ColorHex": ' + jstr(r.ColorHex));
      if (!r.AutoBridges) m.push('"AutoBridges": false');
      if (r.StartPointName) m.push('"StartPointName": ' + jstr(r.StartPointName));
      if (nonzero(r.StartPoint)) m.push('"StartPoint": ' + vecText(r.StartPoint));
      if (r.EndPointName) m.push('"EndPointName": ' + jstr(r.EndPointName));
      if (nonzero(r.EndPoint)) m.push('"EndPoint": ' + vecText(r.EndPoint));
      if (r.Waypoints.length) m.push('"Waypoints": [' + r.Waypoints.map(vecText).join(', ') + ']');
      if (r.Points.length) m.push('"Points": [' + r.Points.map(fmtCoord).join(', ') + ']');
      out += '    {\n' + m.map(function (line, j) { return '      ' + line + (j + 1 < m.length ? ',\n' : '\n'); }).join('') + '    }' + (i + 1 < roads.length ? ',\n' : '\n');
    });
    return out + '  ]\n}\n';
  }

  function newRoad(o) {
    var r = { Id: '', Name: '', Group: '', Style: 1, Width: 4.0, Enabled: true, Clear: true, ClearMargin: 1.5, DryOnly: true, Carve: false, MaxGrade: 0.2, Points: [] };
    Object.keys(o || {}).forEach(function (k) { r[k] = o[k]; });
    return r;
  }
  function cap(s) { s = String(s == null ? '' : s); return s.charAt(0).toUpperCase() + s.slice(1); }
  function slug(s) {
    var out = '', dash = false;
    String(s).toLowerCase().split('').forEach(function (ch) {
      if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) { out += ch; dash = false; }
      else if (!dash && out.length > 0) { out += '-'; dash = true; }
    });
    return out.replace(/-+$/, '');
  }
  function flatLength(flat) {
    var sum = 0;
    for (var i = 0; i + 3 < flat.length; i += 2) sum += Math.hypot(flat[i + 2] - flat[i], flat[i + 3] - flat[i + 1]);
    return sum;
  }
  function parse(json) { return (typeof json === 'string') ? JSON.parse(json) : json; }

  /** What a parsed (or text) file is: 'uo', 'valtima', 'routes', 'roads' or ''. */
  function detect(json) {
    var o;
    try { o = parse(json); } catch (e) { return ''; }
    if (!o || typeof o !== 'object') return '';
    if (Array.isArray(o.nodes) && Array.isArray(o.edges)) return 'uo';
    if (Array.isArray(o.roads) && o.roads.length && o.roads[0] && o.roads[0].line_every_20m) return 'valtima';
    if (Array.isArray(o.Routes)) return 'routes';
    if (Array.isArray(o.Roads)) return 'roads';
    return '';
  }

  /**
   * valtima-routes.json -> { net, report }. Edges of kind 'road' always (paved, 4 m, 1.5 m margin, dry ground only: the user's choice for UO's inter-town roads), 'street' only with opts.streets
   * (group = the town, 3 m). opts: { streets, style, width, margin, dryOnly, streetStyle, streetWidth }.
   */
  function fromUo(json, opts) {
    var o = Object.assign({ streets: false, style: 1, width: 4.0, margin: 1.5, dryOnly: true, streetStyle: 1, streetWidth: 3.0 }, opts || {});
    var data = parse(json);
    var report = { source: 'valtima-routes.json', roads: 0, streets: 0, skipped: 0, metres: 0, points: 0, notes: [] };
    if (!data || !Array.isArray(data.edges) || !Array.isArray(data.nodes)) { report.notes.push('no nodes / edges: this is not a valtima-routes.json'); return { net: null, report: report }; }
    var townOf = {};
    data.nodes.forEach(function (n) { if (n && n.id) townOf[n.id] = n.town || ''; });
    var roads = [];
    data.edges.forEach(function (e) {
      var kind = e.kind || '';
      var street = kind === 'street';
      if (kind !== 'road' && !street) { report.skipped++; return; }
      if (street && !o.streets) return;
      var pts = e.pts || [];
      if (pts.length < 4) { report.skipped++; return; }
      var a = e.a || '', b = e.b || '', ta = townOf[a] || '', tb = townOf[b] || '';
      var name, group;
      if (street) { name = cap(ta) + ' street ' + a + ' - ' + b; group = ta; }
      else { name = (ta === tb) ? cap(ta) + ' road' : cap(ta) + ' to ' + cap(tb); group = 'uo-road'; }
      var flat = pts.slice(0, pts.length - (pts.length % 2)).map(function (v) { return f32(Number(v)); });
      roads.push(newRoad({ Id: 'uo:' + a + '>' + b, Name: name, Group: group, Style: street ? o.streetStyle : o.style, Width: street ? o.streetWidth : o.width,
        ClearMargin: street ? 1.5 : o.margin, DryOnly: street ? true : o.dryOnly, Points: flat }));
      if (street) report.streets++; else report.roads++;
      report.metres += flatLength(flat);
      report.points += flat.length / 2;
    });
    if (!o.streets) report.notes.push('town streets left out (the bake layer paves them; streets: true imports them)');
    return { net: { Format: FORMAT, PaintMapClears: false, Roads: roads }, report: report };
  }

  /** valtima-roads.json -> { net, report }: 3 m of dirt, 1.5 m margin, a point every 20 m of the compile's line (approximate). */
  function fromValtimaRoads(json) {
    var data = parse(json);
    var report = { source: 'valtima-roads.json', roads: 0, streets: 0, skipped: 0, metres: 0, points: 0, notes: ["approximate: a point every 20 m of the compile's line; the exact paint is in placements.bcp"] };
    if (!data || !Array.isArray(data.roads)) { report.notes.unshift('no roads: this is not a valtima-roads.json'); return { net: null, report: report }; }
    var roads = [];
    data.roads.forEach(function (r) {
      var line = r.line_every_20m || [], flat = [];
      line.forEach(function (p) { if (Array.isArray(p) && p.length >= 2) { flat.push(f32(Number(p[0]))); flat.push(f32(Number(p[1]))); } });
      if (flat.length < 4) { report.skipped++; return; }
      roads.push(newRoad({ Id: 'valtima-dock:' + slug(r.name || ''), Name: r.name || '', Group: 'valtima-dock', Style: 0, Width: 3.0, ClearMargin: 1.5, DryOnly: true, Points: flat }));
      report.roads++;
      report.metres += flatLength(flat);
      report.points += flat.length / 2;
    });
    return { net: { Format: FORMAT, PaintMapClears: false, Roads: roads }, report: report };
  }

  /** routes.json -> { net, report }: each route becomes a road that carves and keeps trees off (DryOnly off), what 'build into world generation' does with a route (the members RoadDef.FromRoute copies). */
  function fromRoutes(json) {
    var data = parse(json);
    var report = { source: 'routes.json', roads: 0, streets: 0, skipped: 0, metres: 0, points: 0, notes: [] };
    if (!data || !Array.isArray(data.Routes)) { report.notes.push('no Routes list'); return { net: null, report: report }; }
    var roads = [];
    data.Routes.forEach(function (rt) {
      var d = lower(rt), wps = (Array.isArray(d.waypoints) ? d.waypoints : []).map(vec);
      var s = vec(d.startpoint !== undefined ? d.startpoint : d.pointa), e = vec(d.endpoint !== undefined ? d.endpoint : d.pointb);
      var line = wps;
      if (line.length < 2 && (s[0] || s[2]) && (e[0] || e[2])) line = [s, e];
      if (line.length < 2) { report.skipped++; return; }
      var sname = String(d.startpointname == null ? '' : d.startpointname), ename = String(d.endpointname == null ? '' : d.endpointname);
      roads.push(newRoad({ Id: String(d.id || ''), Name: String(d.name || ''), Style: styleInt(d.style === undefined ? 1 : d.style), Width: num(d.width, 4.0) || 4.0, MaxGrade: num(d.maxgrade, 0.2),
        Enabled: d.enabled === undefined ? true : !!d.enabled, Carve: true, DryOnly: false, Waypoints: wps, ColorHex: d.colorhex ? String(d.colorhex) : DEFAULT_COLOR,
        AutoBridges: d.autobridges === undefined ? true : !!d.autobridges, StartPointName: sname === 'Origin POI' ? '' : sname, StartPoint: s,
        EndPointName: ename === 'Destination POI' ? '' : ename, EndPoint: e }));
      report.roads++;
      for (var i = 0; i + 1 < line.length; i++) report.metres += Math.hypot(line[i + 1][0] - line[i][0], line[i + 1][2] - line[i][2]);
      report.points += line.length;
    });
    return { net: { Format: FORMAT, PaintMapClears: false, Roads: roads }, report: report };
  }

  // ---- the Studio's own routes (waypoints {x, y, z} with y in metres above sea, sea = 0) <-> roads

  /**
   * Project routes that carry World: true -> a roads.json net. A road that does not carve keeps only its flat points (every height snaps); a carving road keeps heights:
   * opts.snap = true exports y = 0 (the game snaps), otherwise y = max(31, round(y + 30)) like the routes.json export (underwater points make a causeway).
   */
  function fromProjectRoutes(routes, opts) {
    var o = Object.assign({ snap: true }, opts || {});
    var roads = [];
    (routes || []).forEach(function (r, i) {
      if (!r || r.World !== true) return;
      var wps = (r.Waypoints || []).filter(function (w) { return w && isFinite(w.x) && isFinite(w.z); });
      var base = { Id: String(r.Id || ('road_' + (i + 1))), Name: String(r.Name || r.RouteName || ('Road ' + (i + 1))), Group: String(r.Group || ''), Style: styleInt(r.Style === undefined ? 1 : r.Style),
        Width: num(r.Width, 4.0), Enabled: r.Enabled !== false, Clear: r.Clear !== false, ClearMargin: num(r.ClearMargin, 1.5), DryOnly: r.DryOnly !== false, Carve: !!r.Carve,
        MaxGrade: num(r.MaxGrade, 0.2), ColorHex: r.ColorHex || DEFAULT_COLOR, AutoBridges: r.AutoBridges !== false };
      if (base.Carve) {
        base.Waypoints = wps.map(function (w) {
          var y = o.snap ? 0 : Math.max(SEA_Y + 1, Math.round((isFinite(w.y) ? w.y : 0) + SEA_Y));
          return [w.x, y, w.z];
        });
      } else {
        base.Points = [];
        wps.forEach(function (w) { base.Points.push(w.x); base.Points.push(w.z); });
      }
      roads.push(newRoad(base));
    });
    return { Format: FORMAT, PaintMapClears: false, Roads: roads };
  }

  /** A roads net -> Studio route objects (datum sea = 0, World: true, the road's options kept). */
  function toProjectRoutes(net, terrainH) {
    var th = typeof terrainH === 'function' ? terrainH : function () { return 5; };
    return (net && net.Roads ? net.Roads : []).map(normalise).map(function (r, i) {
      var wps;
      if (r.Waypoints.length) wps = r.Waypoints.map(function (w) { return { x: w[0], z: w[2], y: w[1] > 0 ? w[1] - SEA_Y : th(w[0], w[2]) }; });
      else {
        wps = [];
        for (var k = 0; k + 1 < r.Points.length; k += 2) wps.push({ x: r.Points[k], z: r.Points[k + 1], y: th(r.Points[k], r.Points[k + 1]) });
      }
      return { Id: r.Id || ('road_' + (i + 1)), Name: r.Name, RouteName: r.Name, Group: r.Group, Style: r.Style, Width: r.Width, MaxGrade: r.MaxGrade, AutoBridges: r.AutoBridges,
        Enabled: r.Enabled, ColorHex: r.ColorHex, StartPointName: r.StartPointName || 'Start', EndPointName: r.EndPointName || 'Destination', World: true, Clear: r.Clear,
        ClearMargin: r.ClearMargin, DryOnly: r.DryOnly, Carve: r.Carve, keepHeights: r.Waypoints.length > 0, Waypoints: wps };
    });
  }

  /** Roads of `add` into `base` (the same Id, any case, replaces in place). Returns { roads, added, replaced }. */
  function merge(baseRoads, addRoads) {
    var out = (baseRoads || []).map(normalise), index = {};
    out.forEach(function (r, i) { index[r.Id.toLowerCase()] = i; });
    var added = 0, replaced = 0;
    (addRoads || []).forEach(function (r) {
      var n = normalise(r), at = index[n.Id.toLowerCase()];
      if (at !== undefined) { out[at] = n; replaced++; }
      else { index[n.Id.toLowerCase()] = out.length; out.push(n); added++; }
    });
    return { roads: out, added: added, replaced: replaced };
  }

  return { FORMAT: FORMAT, LIMITS: LIMITS, write: write, normalise: normalise, detect: detect, fromUo: fromUo, fromValtimaRoads: fromValtimaRoads, fromRoutes: fromRoutes,
    fromProjectRoutes: fromProjectRoutes, toProjectRoutes: toProjectRoutes, merge: merge, fmtCoord: fmtCoord, fmtFloat: fmtFloat };
}));
