#!/usr/bin/env python3
"""
BetterWorlds Route CLI - road analysis, waypoint presets, and the importers for roads built into world generation.

Two files hold roads:
  roads.json   part of WORLD GENERATION (painted, kept clear of trees, optionally carved) on every machine that builds terrain;
               goes into the TEMPLATES for a new world and changes in game only in design mode.
  routes.json  roads carved on demand into the ground that is loaded on the host.

Waypoint y is ABSOLUTE Valheim world Y in metres (sea level = 30); y <= 0 (or a missing y) makes the game snap that waypoint to the terrain.
roads.json also takes flat points ("Points": [x, z, x, z, ...]), which always snap.

Commands
  info <file>                       routes.json or roads.json
  preset <name>                     a routes.json preset
  import-uo <valtima-routes.json>   UO's inter-town roads -> roads.json (paved, 4 m, 1.5 m margin, dry ground only); --streets adds the town streets
  import-valtima-roads <file>       VALtima's start-island dock roads (valtima-roads.json) -> roads.json (approximate: a point every 20 m)
  from-routes <routes.json>         routes -> roads.json (carved, kept clear): "build into world generation"
  merge <a.json> <b.json>           roads of b into a (same id replaces)
  check <roads.json>                lengths, limits, zones, grade, points outside the world
"""

import argparse
import math
import pathlib
import struct
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

ROADS_FILE = "roads.json"

# ---------------------------------------------------------------------------------------------------------------------------------
#  routes.json presets (unchanged)
# ---------------------------------------------------------------------------------------------------------------------------------

DEFAULT_CONFIG = {
    "AutoCarveOnLoad": False,
    "Routes": [
        {
            "Id": "route_default",
            "Name": "King's Highway",
            "Style": 1,  # PavedStone
            "Width": 5.0,
            "MaxGrade": 0.20,
            "AutoBridges": True,
            "Enabled": True,
            "Waypoints": [
                {"x": -2500.0, "y": 35.0, "z": -1000.0},
                {"x": -800.0, "y": 55.0, "z": 200.0},
                {"x": 1400.0, "y": 70.0, "z": 1800.0},
                {"x": 3200.0, "y": 40.0, "z": 3100.0}
            ]
        }
    ]
}

PRESETS = {
    "mountain-pass": {
        "Name": "Iron Ridge Pass",
        "Style": 0,  # DirtTrail
        "Width": 3.5,
        "MaxGrade": 0.25,
        "AutoBridges": True,
        "Waypoints": [
            {"x": 0.0, "y": 40.0, "z": 0.0},
            {"x": 300.0, "y": 90.0, "z": 600.0},
            {"x": 800.0, "y": 180.0, "z": 1200.0},
            {"x": 1400.0, "y": 110.0, "z": 2000.0}
        ]
    },
    "coastal-highway": {
        "Name": "Grand Western Causeway",
        "Style": 2,  # Cobblestone
        "Width": 6.0,
        "MaxGrade": 0.12,
        "AutoBridges": True,
        "Waypoints": [
            {"x": -3000.0, "y": 32.0, "z": -4000.0},
            {"x": -3200.0, "y": 32.0, "z": -2000.0},
            {"x": -3100.0, "y": 32.0, "z": 500.0},
            {"x": -2800.0, "y": 34.0, "z": 2500.0}
        ]
    }
}

# ---------------------------------------------------------------------------------------------------------------------------------
#  roads.json: the model, its limits and the canonical writer. The writer produces the same bytes as the game's RoadNetWriter
#  (modules/BetterWorlds.Routes/Roads/RoadNet.cs) for the same roads; tests compare them.
# ---------------------------------------------------------------------------------------------------------------------------------

FORMAT = 1
MAX_ROADS = 8192
MAX_POINTS_PER_ROAD = 65536
MAX_TOTAL_POINTS = 1_000_000
MAX_ID, MAX_NAME, MAX_GROUP = 64, 128, 64
WIDTH_RANGE = (1.0, 40.0)
MARGIN_RANGE = (0.0, 16.0)
GRADE_RANGE = (0.0, 2.0)
Y_RANGE = (-1000.0, 4000.0)
STYLE_NAMES = {"dirttrail": 0, "pavedstone": 1, "cobblestone": 2, "clearedtrack": 3}
STYLE_LABELS = {0: "dirt", 1: "paved", 2: "cobblestone", 3: "cleared track"}
MAX_PIECE_M = 128.0
DEFAULT_COLOR = "#fbbf24"


def f32(x):
    """The float32 value of x (the game keeps every position as a float), or nan when it does not fit."""
    try:
        return struct.unpack("<f", struct.pack("<f", float(x)))[0]
    except (OverflowError, struct.error, ValueError, TypeError):
        return float("nan")


def fmt_coord(x):
    """A coordinate: rounded to 0.01 m, trailing zeros dropped ("12", "12.5", "12.25"); never "-0"."""
    v = f32(x)
    if not math.isfinite(v):
        return "0"
    r = round(v, 2)
    if r == 0:
        return "0"
    s = "%.2f" % r
    if "." in s:
        s = s.rstrip("0").rstrip(".")
    return s


def fmt_float(x):
    """A width / margin / grade: up to three decimals and at least one ("4.0", "1.5", "0.2")."""
    v = f32(x)
    if not math.isfinite(v):
        return "0.0"
    r = round(v, 3)
    if r == 0:
        return "0.0"
    s = "%.3f" % r
    s = s.rstrip("0")
    if s.endswith("."):
        s += "0"
    return s


def jstr(s):
    """A JSON string the way the game writes it: quotes, backslashes and control characters escaped, everything else as it is."""
    out = ['"']
    for ch in str(s or ""):
        o = ord(ch)
        if ch == '"':
            out.append('\\"')
        elif ch == "\\":
            out.append("\\\\")
        elif ch == "\n":
            out.append("\\n")
        elif ch == "\r":
            out.append("\\r")
        elif ch == "\t":
            out.append("\\t")
        elif ch == "\b":
            out.append("\\b")
        elif ch == "\f":
            out.append("\\f")
        elif o < 0x20 or o == 0x7F:
            out.append("\\u%04x" % o)
        else:
            out.append(ch)
    out.append('"')
    return "".join(out)


def _lower_keys(d):
    return {str(k).lower(): v for k, v in d.items()} if isinstance(d, dict) else {}


def _style_int(v):
    if isinstance(v, bool):
        return 1
    if isinstance(v, (int, float)):
        return int(v)
    if isinstance(v, str):
        s = v.strip().lower()
        if s in STYLE_NAMES:
            return STYLE_NAMES[s]
        try:
            return int(s)
        except ValueError:
            return 1
    return 1


def _vec(v):
    if isinstance(v, (tuple, list)) and len(v) == 3:
        return (f32(v[0]), f32(v[1]), f32(v[2]))
    d = _lower_keys(v)
    return (f32(d.get("x", 0) or 0), f32(d.get("y", 0) or 0), f32(d.get("z", 0) or 0))


def _nonzero(v):
    return v != (0.0, 0.0, 0.0)


def normalise_road(r):
    """A road dict (any key casing, missing members) -> the dict the writer uses."""
    d = _lower_keys(r)
    start = _vec(d.get("startpoint", d.get("pointa", {})))
    end = _vec(d.get("endpoint", d.get("pointb", {})))
    return {
        "Id": str(d.get("id", "") or ""),
        "Name": str(d.get("name", "") or ""),
        "Group": str(d.get("group", "") or ""),
        "Style": _style_int(d.get("style", 1)),
        "Width": float(d.get("width", 4.0) if d.get("width") is not None else 4.0),
        "Enabled": bool(d.get("enabled", True)),
        "Clear": bool(d.get("clear", True)),
        "ClearMargin": float(d.get("clearmargin", 1.5) if d.get("clearmargin") is not None else 1.5),
        "DryOnly": bool(d.get("dryonly", True)),
        "Carve": bool(d.get("carve", False)),
        "MaxGrade": float(d.get("maxgrade", 0.2) if d.get("maxgrade") is not None else 0.2),
        "ColorHex": str(d.get("colorhex", DEFAULT_COLOR) or DEFAULT_COLOR),
        "AutoBridges": bool(d.get("autobridges", True)),
        "StartPointName": str(d.get("startpointname", "") or ""),
        "StartPoint": start,
        "EndPointName": str(d.get("endpointname", "") or ""),
        "EndPoint": end,
        "Waypoints": [_vec(w) for w in (d.get("waypoints") or [])],
        "Points": [f32(p) for p in (d.get("points") or [])],
    }


def _vec_text(v):
    return '{ "x": %s, "y": %s, "z": %s }' % (fmt_coord(v[0]), fmt_coord(v[1]), fmt_coord(v[2]))


def write_roads_json(net):
    """The canonical text of a roads.json: net = {"Format": 1, "PaintMapClears": False, "Roads": [road dicts]}."""
    roads = [normalise_road(r) for r in net.get("Roads", [])]
    fmt = int(net.get("Format", FORMAT) or FORMAT)
    out = ["{\n", '  "Format": %d,\n' % fmt, '  "PaintMapClears": %s,\n' % ("true" if net.get("PaintMapClears") else "false")]
    if not roads:
        out.append('  "Roads": []\n}\n')
        return "".join(out)
    out.append('  "Roads": [\n')
    for i, r in enumerate(roads):
        m = ['"Id": ' + jstr(r["Id"]), '"Name": ' + jstr(r["Name"])]
        if r["Group"]:
            m.append('"Group": ' + jstr(r["Group"]))
        m.append('"Style": %d' % r["Style"])
        m.append('"Width": ' + fmt_float(r["Width"]))
        m.append('"Enabled": ' + ("true" if r["Enabled"] else "false"))
        m.append('"Clear": ' + ("true" if r["Clear"] else "false"))
        m.append('"ClearMargin": ' + fmt_float(r["ClearMargin"]))
        m.append('"DryOnly": ' + ("true" if r["DryOnly"] else "false"))
        m.append('"Carve": ' + ("true" if r["Carve"] else "false"))
        m.append('"MaxGrade": ' + fmt_float(r["MaxGrade"]))
        if r["ColorHex"] and r["ColorHex"] != DEFAULT_COLOR:
            m.append('"ColorHex": ' + jstr(r["ColorHex"]))
        if not r["AutoBridges"]:
            m.append('"AutoBridges": false')
        if r["StartPointName"]:
            m.append('"StartPointName": ' + jstr(r["StartPointName"]))
        if _nonzero(r["StartPoint"]):
            m.append('"StartPoint": ' + _vec_text(r["StartPoint"]))
        if r["EndPointName"]:
            m.append('"EndPointName": ' + jstr(r["EndPointName"]))
        if _nonzero(r["EndPoint"]):
            m.append('"EndPoint": ' + _vec_text(r["EndPoint"]))
        if r["Waypoints"]:
            m.append('"Waypoints": [' + ", ".join(_vec_text(w) for w in r["Waypoints"]) + "]")
        if r["Points"]:
            m.append('"Points": [' + ", ".join(fmt_coord(p) for p in r["Points"]) + "]")
        out.append("    {\n")
        for j, line in enumerate(m):
            out.append("      " + line + (",\n" if j + 1 < len(m) else "\n"))
        out.append("    }" + (",\n" if i + 1 < len(roads) else "\n"))
    out.append("  ]\n}\n")
    return "".join(out)


def new_road(**kw):
    r = {"Id": "", "Name": "", "Group": "", "Style": 1, "Width": 4.0, "Enabled": True, "Clear": True, "ClearMargin": 1.5, "DryOnly": True, "Carve": False,
         "MaxGrade": 0.2, "Points": []}
    r.update(kw)
    return r


def cap(s):
    return s[:1].upper() + s[1:]


def slug(s):
    out = []
    dash = False
    for ch in str(s).lower():
        if ("a" <= ch <= "z") or ("0" <= ch <= "9"):
            out.append(ch)
            dash = False
        elif not dash and out:
            out.append("-")
            dash = True
    return "".join(out).rstrip("-")


# ---------------------------------------------------------------------------------------------------------------------------------
#  Importers (the same rules as RoadImport.cs)
# ---------------------------------------------------------------------------------------------------------------------------------

def roads_from_uo(data, streets=False, style=1, width=4.0, margin=1.5, dry=True, street_style=1, street_width=3.0):
    """valtima-routes.json -> (road dicts, report dict). Edges of kind 'road' always; 'street' only with streets=True."""
    nodes = data.get("nodes") or []
    edges = data.get("edges") or []
    town_of = {n.get("id"): n.get("town", "") for n in nodes if isinstance(n, dict) and n.get("id")}
    roads, n_roads, n_streets, skipped, metres, points = [], 0, 0, 0, 0.0, 0
    for e in edges:
        kind = e.get("kind", "")
        is_street = kind == "street"
        if kind != "road" and not is_street:
            skipped += 1
            continue
        if is_street and not streets:
            continue
        pts = e.get("pts") or []
        a, b = e.get("a", ""), e.get("b", "")
        if len(pts) < 4:
            skipped += 1
            continue
        ta, tb = town_of.get(a, ""), town_of.get(b, "")
        if is_street:
            name = cap(ta) + " street " + a + " - " + b
            group = ta
        else:
            name = (cap(ta) + " road") if ta == tb else (cap(ta) + " to " + cap(tb))
            group = "uo-road"
        flat = [f32(v) for v in pts[: len(pts) - (len(pts) % 2)]]
        road = new_road(Id="uo:" + a + ">" + b, Name=name, Group=group, Style=street_style if is_street else style,
                        Width=street_width if is_street else width, ClearMargin=1.5 if is_street else margin,
                        DryOnly=True if is_street else dry, Points=flat)
        roads.append(road)
        if is_street:
            n_streets += 1
        else:
            n_roads += 1
        metres += path_length(flat)
        points += len(flat) // 2
    report = {"source": "valtima-routes.json", "roads": n_roads, "streets": n_streets, "skipped": skipped, "metres": metres, "points": points}
    return roads, report


def roads_from_valtima_roads(data):
    """valtima-roads.json (StartIslandRoads.ToJson) -> road dicts: 3 m of dirt, 1.5 m margin, a point every 20 m of the compile's line."""
    roads, skipped, metres, points = [], 0, 0.0, 0
    for r in data.get("roads") or []:
        line = r.get("line_every_20m") or []
        name = r.get("name", "")
        flat = []
        for p in line:
            if isinstance(p, (list, tuple)) and len(p) >= 2:
                flat.append(f32(p[0]))
                flat.append(f32(p[1]))
        if len(flat) < 4:
            skipped += 1
            continue
        roads.append(new_road(Id="valtima-dock:" + slug(name), Name=name, Group="valtima-dock", Style=0, Width=3.0, ClearMargin=1.5, DryOnly=True, Points=flat))
        metres += path_length(flat)
        points += len(flat) // 2
    return roads, {"source": "valtima-roads.json", "roads": len(roads), "streets": 0, "skipped": skipped, "metres": metres, "points": points}


def roads_from_routes(data):
    """routes.json -> road dicts that carve and clear (what 'build into world generation' does with a route): the members RoadDef.FromRoute copies."""
    roads, skipped, metres, points = [], 0, 0.0, 0
    for rt in data.get("Routes") or []:
        d = _lower_keys(rt)
        wps = [_vec(w) for w in (d.get("waypoints") or [])]
        start = _vec(d.get("startpoint", d.get("pointa", {})))
        end = _vec(d.get("endpoint", d.get("pointb", {})))
        line = wps
        if len(line) < 2 and (start[0] or start[2]) and (end[0] or end[2]):
            line = [start, end]                      # a route with only its ends is a road of two points
        if len(line) < 2:
            skipped += 1
            continue
        sname = str(d.get("startpointname", "") or "")
        ename = str(d.get("endpointname", "") or "")
        road = new_road(Id=str(d.get("id", "") or ""), Name=str(d.get("name", "") or ""), Style=_style_int(d.get("style", 1)),
                        Width=float(d.get("width", 4.0) or 4.0), MaxGrade=float(d.get("maxgrade", 0.2) if d.get("maxgrade") is not None else 0.2),
                        Enabled=bool(d.get("enabled", True)), Carve=True, DryOnly=False, Waypoints=wps,
                        ColorHex=str(d.get("colorhex", DEFAULT_COLOR) or DEFAULT_COLOR), AutoBridges=bool(d.get("autobridges", True)),
                        StartPointName="" if sname == "Origin POI" else sname, StartPoint=start,
                        EndPointName="" if ename == "Destination POI" else ename, EndPoint=end)
        roads.append(road)
        metres += sum(math.hypot(b[0] - a[0], b[2] - a[2]) for a, b in zip(line, line[1:]))
        points += len(line)
    return roads, {"source": "routes.json", "roads": len(roads), "streets": 0, "skipped": skipped, "metres": metres, "points": points}


def path_length(flat):
    return sum(math.hypot(flat[i + 2] - flat[i], flat[i + 3] - flat[i + 1]) for i in range(0, len(flat) - 3, 2))


def road_points(r):
    """A road dict's line as (x, y, z) tuples: waypoints, else flat points (y = 0), else the two ends."""
    if r.get("Waypoints"):
        return list(r["Waypoints"])
    flat = r.get("Points") or []
    if len(flat) >= 2:
        return [(flat[i], 0.0, flat[i + 1]) for i in range(0, len(flat) - 1, 2)]
    s, e = r.get("StartPoint", (0, 0, 0)), r.get("EndPoint", (0, 0, 0))
    if (s[0] or s[2]) and (e[0] or e[2]):
        return [s, e]
    return []


def merge_roads(base, add):
    """Roads of `add` into a copy of `base`; the same id (any case) replaces in place. Returns (roads, added, replaced)."""
    out = [normalise_road(r) for r in base]
    index = {r["Id"].lower(): i for i, r in enumerate(out)}
    added = replaced = 0
    for r in add:
        n = normalise_road(r)
        at = index.get(n["Id"].lower())
        if at is not None:
            out[at] = n
            replaced += 1
        else:
            index[n["Id"].lower()] = len(out)
            out.append(n)
            added += 1
    return out, added, replaced


# ---------------------------------------------------------------------------------------------------------------------------------
#  Zones (the same rule as RoadShape.ZonesOfCapsule / RoadIndexBuilder)
# ---------------------------------------------------------------------------------------------------------------------------------

def zone_of(v):
    return int(math.floor((v + 32.0) / 64.0))


def _clip(p, q, t):
    if p == 0:
        return q >= 0
    r = q / p
    if p < 0:
        if r > t[1]:
            return False
        if r > t[0]:
            t[0] = r
    else:
        if r < t[0]:
            return False
        if r < t[1]:
            t[1] = r
    return True


def seg_touches_rect(ax, az, bx, bz, x0, z0, x1, z1):
    t = [0.0, 1.0]
    dx, dz = bx - ax, bz - az
    return _clip(-dx, ax - x0, t) and _clip(dx, x1 - ax, t) and _clip(-dz, az - z0, t) and _clip(dz, z1 - az, t)


def zones_of_capsule(ax, az, bx, bz, reach, out):
    for zz in range(zone_of(min(az, bz) - reach), zone_of(max(az, bz) + reach) + 1):
        for zx in range(zone_of(min(ax, bx) - reach), zone_of(max(ax, bx) + reach) + 1):
            x0, x1 = zx * 64.0 - 32.0 - reach, zx * 64.0 + 32.0 + reach
            z0, z1 = zz * 64.0 - 32.0 - reach, zz * 64.0 + 32.0 + reach
            if seg_touches_rect(ax, az, bx, bz, x0, z0, x1, z1):
                out.add((zx, zz))


def corridor_zones(roads):
    """The zones with a road near them, as the game's index files them (enabled roads, pieces of at most 128 m)."""
    zones = set()
    for r in roads:
        if not r["Enabled"]:
            continue
        pts = road_points(r)
        half = max(0.5, r["Width"] * 0.5)
        reach = max(half, half + r["ClearMargin"] if r["Clear"] else 0.0) + 1.0
        for a, b in zip(pts, pts[1:]):
            ax, az, bx, bz = a[0], a[2], b[0], b[2]
            length = math.hypot(bx - ax, bz - az)
            pieces = max(1, int(math.ceil(length / MAX_PIECE_M)))
            for k in range(pieces):
                x0 = ax if pieces == 1 else ax + (bx - ax) * k / pieces
                z0 = az if pieces == 1 else az + (bz - az) * k / pieces
                x1 = bx if (pieces == 1 or k == pieces - 1) else ax + (bx - ax) * (k + 1) / pieces
                z1 = bz if (pieces == 1 or k == pieces - 1) else az + (bz - az) * (k + 1) / pieces
                zones_of_capsule(x0, z0, x1, z1, reach, zones)
    return zones


# ---------------------------------------------------------------------------------------------------------------------------------
#  Commands
# ---------------------------------------------------------------------------------------------------------------------------------

def load_roads(path, what="roads file"):
    data = bw_common.load_json(path, what)
    if not isinstance(data, dict) or not isinstance(data.get("Roads", data.get("roads")), list):
        # tolerate a lower-cased key
        if isinstance(data, dict) and isinstance(_lower_keys(data).get("roads"), list):
            return {"Format": FORMAT, "PaintMapClears": bool(_lower_keys(data).get("paintmapclears", False)), "Roads": _lower_keys(data)["roads"]}
        bw_common.die(f"{path} has no Roads list: it is not a roads.json (use `info` for routes.json).")
    ld = _lower_keys(data)
    return {"Format": int(ld.get("format", FORMAT) or FORMAT), "PaintMapClears": bool(ld.get("paintmapclears", False)), "Roads": ld["roads"]}


def write_out(args, text, default_name=ROADS_FILE):
    """Writes the text where --out / --config say (never overwrites without --force)."""
    if getattr(args, "out", None):
        target = pathlib.Path(args.out).expanduser()
        where = "--out"
    else:
        target, where = bw_common.resolve_target(getattr(args, "config", None), default_name)
    if target.exists() and not getattr(args, "force", False) and not getattr(args, "merge", None):
        bw_common.die(f"{target} already exists; pass --force to overwrite it, or --merge to add to it.")
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.with_name(target.name + ".tmp")
    tmp.write_text(text, encoding="utf-8", newline="\n")
    tmp.replace(target)
    return target, where


def finish_import(args, roads, report, extra_notes=()):
    base = []
    added = len(roads)
    replaced = 0
    if getattr(args, "merge", None):
        base = load_roads(args.merge, "existing roads.json")["Roads"]
        merged, added, replaced = merge_roads(base, roads)
    else:
        merged = [normalise_road(r) for r in roads]
    net = {"Format": FORMAT, "PaintMapClears": False, "Roads": merged}
    text = write_roads_json(net)
    target, where = write_out(args, text)
    print(f"{report['source']}: {report['roads']} road(s)" + (f", {report['streets']} street(s)" if report.get("streets") else "") +
          f", {report['metres'] / 1000.0:,.1f} km, {report['points']:,} points" + (f"; {report['skipped']} skipped" if report.get("skipped") else ""))
    for note in extra_notes:
        print("  " + note)
    if getattr(args, "merge", None):
        print(f"  merged into {args.merge}: {added} added, {replaced} replaced")
    print(f"Wrote {target} ({len(merged)} road(s); {where}).")
    print("roads.json is part of world generation: put it in the templates (BepInEx/config/BetterWorlds/) before the world is created; "
          "an existing world takes it only in design mode.")


def cmd_import_uo(args):
    data = bw_common.load_json(args.file, "valtima-routes.json")
    if not isinstance(data, dict) or not isinstance(data.get("edges"), list) or not isinstance(data.get("nodes"), list):
        bw_common.die(f"{args.file} has no nodes / edges: it is not a valtima-routes.json.")
    roads, report = roads_from_uo(data, streets=args.streets, width=args.width, margin=args.margin, style=args.style, dry=not args.wet_too)
    notes = []
    if not args.streets:
        notes.append("town streets left out (the bake layer paves them; --streets imports them)")
    finish_import(args, roads, report, notes)


def cmd_import_valtima_roads(args):
    data = bw_common.load_json(args.file, "valtima-roads.json")
    if not isinstance(data, dict) or not isinstance(data.get("roads"), list):
        bw_common.die(f"{args.file} has no roads: it is not a valtima-roads.json.")
    roads, report = roads_from_valtima_roads(data)
    finish_import(args, roads, report, ["approximate: a point every 20 m of the compile's line; the exact paint is in placements.bcp"])


def cmd_from_routes(args):
    data = bw_common.load_json(args.file, "routes file")
    roads, report = roads_from_routes(data)
    finish_import(args, roads, report, ["each route becomes a road that carves and keeps trees off (DryOnly off)"])


def cmd_merge(args):
    a = load_roads(args.a, "first roads file")
    b = load_roads(args.b, "second roads file")
    merged, added, replaced = merge_roads(a["Roads"], b["Roads"])
    text = write_roads_json({"Format": FORMAT, "PaintMapClears": a["PaintMapClears"], "Roads": merged})
    args.merge = None
    target, where = write_out(args, text)
    print(f"{args.a} + {args.b}: {added} added, {replaced} replaced, {len(merged)} road(s) in all.")
    print(f"Wrote {target} ({where}).")


def cmd_info(args):
    data = bw_common.load_json(args.file, "routes or roads file")
    size = bw_common.resolve_world_size(args.file, args.world_radius, args.edge_size)
    print(f"World: radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
    if isinstance(data, dict) and isinstance(_lower_keys(data).get("roads"), list):
        info_roads(args, data, size)
        return
    routes = data.get("Routes", [])
    print(f"BetterRoutes Configuration ({len(routes)} routes, AutoCarveOnLoad={data.get('AutoCarveOnLoad', False)}):")
    for i, r in enumerate(routes):
        wps = r.get("Waypoints", [])
        total_len = 0.0
        ys = []
        for a, b in zip(wps, wps[1:]):
            total_len += math.hypot(b.get("x", 0) - a.get("x", 0), b.get("z", 0) - a.get("z", 0))
        for w in wps:
            if w.get("y") is None or w.get("y") <= 0:
                ys.append("snap")
            else:
                ys.append(f"{w['y']:.0f}")
        print(f"  [{i+1}] {r.get('Name', 'Route')} ({len(wps)} waypoints, {total_len:.1f} m length, {r.get('Width', 4.0)}m width)")
        print(f"       waypoint Y (absolute): {', '.join(ys)}")
        for wi, w in enumerate(wps):
            why = bw_common.outside_world(w.get("x", 0), w.get("z", 0), size)
            if why:
                print(f"       WARNING: waypoint[{wi}] {why}")


def info_roads(args, data, size):
    net = load_roads(args.file)
    roads = [normalise_road(r) for r in net["Roads"]]
    km = sum(path_length_pts(road_points(r)) for r in roads if r["Enabled"]) / 1000.0
    carve = sum(1 for r in roads if r["Carve"] and r["Enabled"])
    clear = sum(1 for r in roads if r["Clear"] and r["Enabled"])
    paint = sum(1 for r in roads if r["Style"] in (0, 1, 2) and r["Enabled"])
    zones = corridor_zones(roads)
    print(f"roads.json (Format {net['Format']}): {len(roads)} road(s), {km:,.1f} km, {len(zones):,} zone(s) near them; paint {paint}, clear {clear}, carve {carve}")
    groups = {}
    for r in roads:
        g = groups.setdefault(r["Group"], [0, 0.0])
        g[0] += 1
        g[1] += path_length_pts(road_points(r)) / 1000.0
    for name, (n, k) in sorted(groups.items()):
        print(f"  group {name or '(none)'}: {n} road(s), {k:,.1f} km")
    for i, r in enumerate(roads[:30]):
        print(f"  [{i+1}] {r['Id']}  {r['Name']}  {len(road_points(r))} pts, {path_length_pts(road_points(r)) / 1000.0:,.2f} km, {r['Width']:g} m, {STYLE_LABELS.get(r['Style'], '?')}"
              f"{', carved' if r['Carve'] else ''}{'' if r['Enabled'] else ', OFF'}")
    if len(roads) > 30:
        print(f"  ... and {len(roads) - 30} more")


def path_length_pts(pts):
    return sum(math.hypot(b[0] - a[0], b[2] - a[2]) for a, b in zip(pts, pts[1:]))


def cmd_check(args):
    net = load_roads(args.file)
    size = bw_common.resolve_world_size(args.file, args.world_radius, args.edge_size)
    roads = [normalise_road(r) for r in net["Roads"]]
    problems, warnings = [], []
    ids = {}
    total_pts = 0
    outside = 0
    for r in roads:
        key = r["Id"].lower()
        if not r["Id"]:
            warnings.append("a road has no Id (the game numbers it)")
        elif key in ids:
            problems.append(f"duplicate Id '{r['Id']}' (the game renames the second)")
        ids[key] = True
        if len(r["Id"]) > MAX_ID:
            warnings.append(f"Id '{r['Id'][:20]}...' is over {MAX_ID} characters (cut)")
        if not WIDTH_RANGE[0] <= r["Width"] <= WIDTH_RANGE[1]:
            warnings.append(f"{r['Id']}: Width {r['Width']:g} is outside {WIDTH_RANGE[0]:g}..{WIDTH_RANGE[1]:g} (clamped)")
        if not MARGIN_RANGE[0] <= r["ClearMargin"] <= MARGIN_RANGE[1]:
            warnings.append(f"{r['Id']}: ClearMargin {r['ClearMargin']:g} is outside {MARGIN_RANGE[0]:g}..{MARGIN_RANGE[1]:g} (clamped)")
        if not GRADE_RANGE[0] <= r["MaxGrade"] <= GRADE_RANGE[1]:
            warnings.append(f"{r['Id']}: MaxGrade {r['MaxGrade']:g} is outside {GRADE_RANGE[0]:g}..{GRADE_RANGE[1]:g} (clamped)")
        if r["Waypoints"] and r["Points"]:
            warnings.append(f"{r['Id']}: has both Waypoints and Points (Waypoints are used)")
        pts = road_points(r)
        total_pts += len(pts)
        if len(pts) < 2:
            problems.append(f"{r['Id']}: fewer than two points (the road is ignored)")
            continue
        if len(pts) > MAX_POINTS_PER_ROAD:
            problems.append(f"{r['Id']}: {len(pts)} points, over {MAX_POINTS_PER_ROAD} (the rest is dropped)")
        far = 0.0
        for a, b in zip(pts, pts[1:]):
            far = max(far, math.hypot(b[0] - a[0], b[2] - a[2]))
        if far > 1000.0:
            warnings.append(f"{r['Id']}: two points are {far:,.0f} m apart; a snapped road follows the terrain only at its points (add points)")
        for i, p in enumerate(pts):
            why = bw_common.outside_world(p[0], p[2], size)
            if why:
                outside += 1
                if outside <= 5:
                    problems.append(f"{r['Id']} point {i}: {why}")
        if r["Carve"] and r["Waypoints"]:
            worst = 0.0
            for a, b in zip(pts, pts[1:]):
                run = math.hypot(b[0] - a[0], b[2] - a[2])
                if run > 0 and a[1] > 0 and b[1] > 0:
                    worst = max(worst, abs(b[1] - a[1]) / run)
            if r["MaxGrade"] > 0.001 and worst > r["MaxGrade"] * 1.5:
                warnings.append(f"{r['Id']}: explicit heights climb up to {worst * 100:.0f}% but MaxGrade is {r['MaxGrade'] * 100:.0f}% (the profile is flattened)")
    if len(roads) > MAX_ROADS:
        problems.append(f"{len(roads)} roads, over {MAX_ROADS} (the rest is dropped)")
    if total_pts > MAX_TOTAL_POINTS:
        problems.append(f"{total_pts:,} points in all, over {MAX_TOTAL_POINTS:,} (the last roads are dropped)")
    km = sum(path_length_pts(road_points(r)) for r in roads if r["Enabled"]) / 1000.0
    zones = corridor_zones(roads)
    print(f"{args.file}: {len(roads)} road(s), {total_pts:,} points, {km:,.1f} km, {len(zones):,} zone(s) near a road; "
          f"{sum(1 for r in roads if r['Carve'])} carve")
    print("(water crossings need the terrain: in game, `bw_roads check` and the Routes tab list them; a dry-only road simply has a gap where it meets water)")
    if outside > 5:
        problems.append(f"... and {outside - 5} more point(s) outside the world")
    for w in warnings[:40]:
        print("  warning: " + w)
    if len(warnings) > 40:
        print(f"  ... and {len(warnings) - 40} more warning(s)")
    for p in problems:
        print("  PROBLEM: " + p)
    if problems:
        sys.exit(1)
    print("OK" + (" (with warnings)" if warnings else ""))


def cmd_preset(args):
    name = args.name.lower()
    if name not in PRESETS:
        print(f"Unknown preset '{name}'. Choices: {', '.join(PRESETS.keys())}", file=sys.stderr)
        sys.exit(1)

    cfg = dict(DEFAULT_CONFIG)
    preset_route = dict(PRESETS[name])
    preset_route["Id"] = f"route_{name}"
    preset_route["Enabled"] = True
    cfg["Routes"] = [preset_route]

    out_path = args.out or f"routes_{name}.json"
    bw_common.save_json(out_path, cfg, overwrite=args.force)
    print(f"Saved route preset '{name}' to {out_path}")


def add_out_args(p, merge=True):
    p.add_argument("-o", "--out", help="Output file (default: roads.json in the game config folder, else the current directory)")
    p.add_argument("--config", help="BetterWorlds config folder (or the file) to write roads.json into")
    p.add_argument("--force", action="store_true", help="Overwrite an existing output file")
    if merge:
        p.add_argument("--merge", metavar="ROADS_JSON", help="Add to this roads.json instead of replacing it (the same Id replaces)")


def main():
    parser = argparse.ArgumentParser(description="BetterWorlds Route CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_info = sub.add_parser("info", help="Inspect routes.json or roads.json")
    p_info.add_argument("file", help="Path to routes.json or roads.json")
    bw_common.add_world_args(p_info)
    p_info.set_defaults(func=cmd_info)

    p_pre = sub.add_parser("preset", help="Create a route preset JSON")
    p_pre.add_argument("name", choices=["mountain-pass", "coastal-highway"], help="Preset name")
    p_pre.add_argument("-o", "--out", help="Output file path")
    p_pre.add_argument("--force", action="store_true", help="Overwrite an existing output file")
    p_pre.set_defaults(func=cmd_preset)

    p_uo = sub.add_parser("import-uo", help="UO's roads (valtima-routes.json) -> roads.json")
    p_uo.add_argument("file", help="valtima-routes.json (Uo2Routes assemble)")
    p_uo.add_argument("--streets", action="store_true", help="Also import the town streets (the bake layer paves them; off by default)")
    p_uo.add_argument("--width", type=float, default=4.0, help="Road width in metres (default 4)")
    p_uo.add_argument("--margin", type=float, default=1.5, help="Tree-free margin past each edge in metres (default 1.5)")
    p_uo.add_argument("--style", type=int, choices=[0, 1, 2, 3], default=1, help="0 dirt, 1 paved (default), 2 cobblestone, 3 cleared track")
    p_uo.add_argument("--wet-too", action="store_true", help="Paint under water as well (default: dry ground only)")
    add_out_args(p_uo)
    p_uo.set_defaults(func=cmd_import_uo)

    p_vr = sub.add_parser("import-valtima-roads", help="VALtima's dock roads (valtima-roads.json) -> roads.json (approximate)")
    p_vr.add_argument("file", help="valtima-roads.json")
    add_out_args(p_vr)
    p_vr.set_defaults(func=cmd_import_valtima_roads)

    p_fr = sub.add_parser("from-routes", help="routes.json -> roads.json (carved and kept clear)")
    p_fr.add_argument("file", help="routes.json")
    add_out_args(p_fr)
    p_fr.set_defaults(func=cmd_from_routes)

    p_mg = sub.add_parser("merge", help="Roads of B into A (the same Id replaces)")
    p_mg.add_argument("a", help="roads.json")
    p_mg.add_argument("b", help="roads.json")
    add_out_args(p_mg, merge=False)
    p_mg.set_defaults(func=cmd_merge)

    p_ck = sub.add_parser("check", help="Check a roads.json against the game's limits")
    p_ck.add_argument("file", help="roads.json")
    bw_common.add_world_args(p_ck)
    p_ck.set_defaults(func=cmd_check)

    args = parser.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
