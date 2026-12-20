#!/usr/bin/env python3
"""
BetterWorlds Lake CLI - inspect/create lakes.json, convert a Tarn lake list, and calculate weir drainage.

lakes.json uses ABSOLUTE Valheim world Y in metres (sea level = 30): WaterLevel, CurrentLevel, Center.y, Cut.Floor.

Commands:
  info       inspect a lakes.json (settings, every lake, the new water keys, Box / Cut, warnings)
  preset     write a lakes.json with one preset lake
  from-tarn  convert a Tarn lake list (<world>.txt: name;x;z;level;minX;minZ;maxX;maxZ;depth[;MapLevel;OutX;OutZ;Floor;Width]) to lakes.json
  drain      the weir drainage formula
"""

import argparse
import json
import math
import pathlib
import re
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

SEA = 30.0
SEA_LAKE_LIMIT = 30.2          # a lake whose level is at most this is the sea: no water body is built for it
MAX_LAKES = 1024
RADIUS_RANGE = (5.0, 2000.0)
LEVEL_RANGE = (30.0, 600.0)
BED_RANGE = (1.0, 60.0)
BOX_SIDE_RANGE = (16.0, 6000.0)
BOX_PAD = 16.0                 # the default box is Center +- (1.35 x Radius + 16 m)
NAME_MAX = 120

# top-level keys of the game's LakeConfig, in the order they are written: (key, default, lo, hi) - lo/hi None for bool/string keys
CONFIG_KEYS = (
    ("FastMergeEnabled", True, None, None),
    ("ElevatedLakesEnabled", True, None, None),
    ("RiversAndWaterfallsEnabled", True, None, None),
    ("LakeDrainageEnabled", True, None, None),
    ("DrainageTimeScale", 1.0, 0.1, 20.0),
    ("RefillPerHour", 0.5, 0.0, 20.0),
    ("LakeBodies", "basin", None, None),
    ("DepthScale", 0.5, 0.0, 3.0),
    ("LakeBedClearing", True, None, None),
    ("LakeBedShore", 2.0, 0.0, 10.0),
    ("AutoStreams", False, None, None),
    ("AutoStreamWidth", 4.0, 1.0, 30.0),
    ("AutoStreamDepth", 0.6, 0.2, 3.0),
    ("AutoStreamMaxLength", 3000.0, 50.0, 10000.0),
)
NEW_KEYS = ("LakeBodies", "DepthScale", "LakeBedClearing", "LakeBedShore", "AutoStreams", "AutoStreamWidth", "AutoStreamDepth", "AutoStreamMaxLength")

DEFAULT_CONFIG = {k: d for k, d, _lo, _hi in CONFIG_KEYS}
DEFAULT_CONFIG["Lakes"] = []

PRESETS = {
    "alpine-caldera": {"Name": "Mount Jotun Caldera", "WaterLevel": 190.0, "Radius": 120.0, "BedDepth": 25.0,
                       "HasRiverOutlet": True, "HasWaterfall": True},
    "twin-tarns": {"Name": "Twin Glacial Tarn", "WaterLevel": 125.0, "Radius": 55.0, "BedDepth": 10.0,
                   "HasRiverOutlet": True, "HasWaterfall": True},
}

LAKE_KEYS = ("Id", "Name", "Center", "WaterLevel", "Radius", "BedDepth", "CurrentLevel", "HasRiverOutlet", "OutletPos", "OutletPoints",
             "HasWaterfall", "Excavated", "Box", "Cut")


def cmd_drain(args):
    area = math.pi * (args.radius ** 2)
    head = max(0.0, args.level - args.floor)
    q = 1.7 * args.width * (head ** 1.5)
    drop_per_hour = (q / area if area > 0 else 0) * 3600.0
    print("Weir Drainage Calculation (same formula as LakeDrainEngine):")
    print(f"  Lake Radius:      {args.radius:.1f} m (Area: {area:.1f} m^2)")
    print(f"  Head over Floor:  {head:.2f} m")
    print(f"  Trench Width:     {args.width:.2f} m")
    print(f"  Discharge (Q):    {q:.3f} m^3/s")
    print(f"  Water Level Drop: {drop_per_hour:.3f} m/hour")


# ------------------------------------------------------------------------------------------------------------------------------
#  Reading lakes.json (keys are case-insensitive in the game; a key in two casings is a bug in the writer, so `info` says so)
# ------------------------------------------------------------------------------------------------------------------------------

def _fold(s):
    return "".join(chr(ord(c) + 32) if "A" <= c <= "Z" else c for c in s)


def load_lakes_json(path):
    """-> (data, dup_notes). Like bw_common.load_json but reports keys that appear twice (in any casing) in one object."""
    p = pathlib.Path(path)
    if not p.is_file():
        bw_common.die(f"lakes file not found: {p}")
    dups = []

    def hook(pairs):
        seen = {}
        out = {}
        for k, v in pairs:
            f = _fold(k)
            if f in seen:
                dups.append(k if seen[f] == k else f"{seen[f]}/{k}")
            seen[f] = k
            out[k] = v
        return out
    try:
        with open(p, "r", encoding="utf-8-sig") as f:
            return json.load(f, object_pairs_hook=hook), dups
    except json.JSONDecodeError as e:
        bw_common.die(f"{p} is not valid JSON ({e.msg} at line {e.lineno}, column {e.colno}).")
    except OSError as e:
        bw_common.die(f"cannot read {p}: {e}")


def ci(d, name, default=None):
    """Case-insensitive get from a dict. If the same key is there in two casings the LAST one wins (the game sets the field once per key it reads)."""
    if not isinstance(d, dict):
        return default
    f = _fold(name)
    found, val = False, default
    for k, v in d.items():
        if _fold(k) == f:
            found, val = True, v
    return val if found else default


def num(v):
    if isinstance(v, bool) or not isinstance(v, (int, float)):
        return None
    try:
        return float(v) if math.isfinite(float(v)) else None
    except OverflowError:
        return None


def box_problem(box, center):
    """None when the Box is usable (the game sorts min / max first), else why it would be ignored."""
    if not isinstance(box, dict):
        return "Box is not an object"
    vals = [num(ci(box, k)) for k in ("MinX", "MinZ", "MaxX", "MaxZ")]
    if any(v is None for v in vals):
        return "a side of the Box is not a number"
    minx, minz, maxx, maxz = vals
    if maxx < minx:
        minx, maxx = maxx, minx
    if maxz < minz:
        minz, maxz = maxz, minz
    w, d = maxx - minx, maxz - minz
    if not (BOX_SIDE_RANGE[0] <= w <= BOX_SIDE_RANGE[1] and BOX_SIDE_RANGE[0] <= d <= BOX_SIDE_RANGE[1]):
        return f"the Box is {w:.0f} x {d:.0f} m; each side must be {BOX_SIDE_RANGE[0]:g} to {BOX_SIDE_RANGE[1]:g} m"
    cx, cz = num(ci(center, "x")), num(ci(center, "z"))
    if cx is not None and cz is not None and not (minx <= cx <= maxx and minz <= cz <= maxz):
        return "the Box does not contain the lake's Center"
    return None


def cmd_info(args):
    data, dups = load_lakes_json(args.file)
    if not isinstance(data, dict):
        bw_common.die("lakes.json must be a JSON object")
    size = bw_common.resolve_world_size(args.file, args.world_radius, args.edge_size)
    print("BetterLakes Configuration (heights are absolute world Y, sea = 30):")
    print(f"  World: radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
    warnings = []
    for d in dups:
        warnings.append(f"the key '{d}' appears more than once in one object (the game reads all of them; write each key once)")
    for key, dflt, lo, hi in CONFIG_KEYS:
        raw = ci(data, key, None)
        have = raw is not None
        shown = raw if have else dflt
        note = "" if have else "  (default)"
        if lo is not None and have:
            v = num(raw)
            if v is None:
                warnings.append(f"{key} is not a number; the default {dflt:g} is used")
            elif not lo <= v <= hi:
                warnings.append(f"{key} {v:g} is outside {lo:g}..{hi:g}; the game clamps it to {min(max(v, lo), hi):g}")
        elif key == "LakeBodies" and have:
            if not isinstance(raw, str) or _fold(raw) not in ("basin", "disc"):
                warnings.append(f"LakeBodies must be \"basin\" or \"disc\"; {raw!r} is read as \"basin\"")
        elif isinstance(dflt, bool) and have and not isinstance(raw, bool):
            warnings.append(f"{key} should be true or false")
        print(f"  {key:<28} {shown}{note}")
    bodies = ci(data, "LakeBodies", "basin")
    if isinstance(bodies, str) and _fold(bodies) == "disc":
        print("    LakeBodies disc: the round meshes of earlier builds (boats do not float on them); \"basin\" is Tarn's water that follows the ground.")
    lakes = ci(data, "Lakes", [])
    if not isinstance(lakes, list):
        bw_common.die("lakes.json: Lakes must be an array")
    print(f"  Configured Lakes:            {len(lakes)}  (the game keeps at most {MAX_LAKES})")
    if len(lakes) > MAX_LAKES:
        warnings.append(f"{len(lakes)} lakes: only the first {MAX_LAKES} are kept")
    ids = {}
    for i, lake in enumerate(lakes):
        if not isinstance(lake, dict):
            warnings.append(f"Lakes[{i}] is not an object and is ignored")
            continue
        c = ci(lake, "Center", {}) or {}
        cx, cz = num(ci(c, "x")) or 0.0, num(ci(c, "z")) or 0.0
        wl = num(ci(lake, "WaterLevel")) or 0.0
        rad = num(ci(lake, "Radius")) or 0.0
        name = ci(lake, "Name", "Lake")
        lid = ci(lake, "Id", "")
        cur = num(ci(lake, "CurrentLevel"))
        tag = f"{name!s} ({lid})" if lid else str(name)
        sea = wl <= SEA_LAKE_LIMIT
        print(f"    [{i + 1}] {name} at ({cx:.0f}, {cz:.0f}) - Y {wl:.1f} m ({wl - SEA:+.1f} vs sea), radius {rad:.0f} m" + ("  <-- this is the SEA" if sea else ""))
        bed = num(ci(lake, "BedDepth"))
        outlet_pts = ci(lake, "OutletPoints", []) or []
        outpos = ci(lake, "OutletPos")
        has_out = bool(ci(lake, "HasRiverOutlet", True))
        flags = [f"id {lid!r}", f"bed depth {bed:g} m" if bed is not None else "bed depth default",
                 f"outlet {'yes' if has_out else 'no'}" + (f" (OutletPos {num(ci(outpos, 'x')) or 0:.0f},{num(ci(outpos, 'z')) or 0:.0f})" if isinstance(outpos, dict) else (f" ({len(outlet_pts)} outlet point(s), the first is used)" if outlet_pts else "")),
                 f"waterfall {'yes' if ci(lake, 'HasWaterfall', True) else 'no'}", f"excavated {'yes' if ci(lake, 'Excavated', False) else 'no'}"]
        print("        " + ", ".join(flags))
        if cur is not None and cur > 1.0 and cur < wl - 0.0005:
            print(f"        drained: CurrentLevel {cur:.2f} m is {wl - cur:.2f} m under the full level")
        box = ci(lake, "Box")
        if box is not None:
            prob = box_problem(box, c)
            vals = [num(ci(box, k)) for k in ("MinX", "MinZ", "MaxX", "MaxZ")]
            if all(v is not None for v in vals):
                print(f"        Box: x {min(vals[0], vals[2]):.0f}..{max(vals[0], vals[2]):.0f}, z {min(vals[1], vals[3]):.0f}..{max(vals[1], vals[3]):.0f} "
                      f"({abs(vals[2] - vals[0]):.0f} x {abs(vals[3] - vals[1]):.0f} m)" + ("  OK" if prob is None else f"  PROBLEM: {prob}"))
            else:
                print("        Box: not usable (a side is not a number)")
            if prob:
                warnings.append(f"{tag}: {prob}; the game ignores this Box and uses the default one")
        cut = ci(lake, "Cut")
        if cut is not None:
            if isinstance(cut, dict) and all(num(ci(cut, k)) is not None for k in ("X", "Z", "Floor", "Width")):
                print(f"        Cut (written by the game when a trench drains the lake): at ({num(ci(cut, 'X')):.0f}, {num(ci(cut, 'Z')):.0f}), floor Y {num(ci(cut, 'Floor')):.2f} m, width {num(ci(cut, 'Width')):.2f} m")
                if cur is None or cur <= 1.0 or cur >= wl - 0.0005:
                    print("        (the lake is full, so the game ignores this Cut)")
            else:
                warnings.append(f"{tag}: Cut needs numeric X, Z, Floor and Width; it is ignored")
        # what the CLI can tell about the basin
        if sea:
            msg = (f"{tag}: WaterLevel {wl:.1f} m is at or under 30.2 m, which is the SEA: no water body is built for it. Make it a basin in the heightmap "
                   "(a lake bed carved to or under the sea) or a sea-level river instead")
            print("        basin: THIS IS THE SEA - nothing is built")
            warnings.append(msg)
        elif ci(lake, "Excavated", False):
            print("        basin: excavated - the water fills the dug bowl (as in earlier builds)")
        elif box is not None and box_problem(box, c) is None:
            print("        basin: the water fills the natural basin inside the Box (the flood stops at the Box edge); whether a basin exists needs the game's ground - "
                  "see the Studio's basin preview")
        else:
            side = 1.35 * rad + BOX_PAD
            print(f"        basin: not excavated and no Box - the water fills only the NATURAL basin within +-{side:.0f} m of the centre, which may be nothing; "
                  "check the Studio's basin preview, or Excavate")
        # ranges
        if rad and not RADIUS_RANGE[0] <= rad <= RADIUS_RANGE[1]:
            warnings.append(f"{tag}: Radius {rad:g} is outside {RADIUS_RANGE[0]:g}..{RADIUS_RANGE[1]:g}; the game clamps it")
        if not sea and wl and not LEVEL_RANGE[0] <= wl <= LEVEL_RANGE[1]:
            warnings.append(f"{tag}: WaterLevel {wl:g} is outside {LEVEL_RANGE[0]:g}..{LEVEL_RANGE[1]:g}; the game clamps it")
        if bed is not None and not BED_RANGE[0] <= bed <= BED_RANGE[1]:
            warnings.append(f"{tag}: BedDepth {bed:g} is outside {BED_RANGE[0]:g}..{BED_RANGE[1]:g}; the game clamps it")
        if isinstance(name, str) and len(name) > NAME_MAX:
            warnings.append(f"{tag}: Name is longer than {NAME_MAX} characters; the game cuts it")
        if not isinstance(lid, str) or not lid:
            warnings.append(f"Lakes[{i}]: no Id (the game makes one up; rivers cannot refer to it)")
        elif lid in ids:
            warnings.append(f"{tag}: the Id is also used by Lakes[{ids[lid]}]; river links 'lake:{lid}' are ambiguous")
        else:
            ids[lid] = i
        why = bw_common.outside_world(cx, cz, size)
        if why:
            warnings.append(f"{tag}: {why}")
    for w in warnings:
        print(f"  WARNING: {w}")


def save_lakes(path, cfg, force):
    """bw_common.save_json (atomic, refuses to overwrite without --force) plus the trailing newline the files this tool writes end with."""
    bw_common.save_json(path, cfg, overwrite=force)
    try:
        with open(path, "a", encoding="utf-8") as fh:
            fh.write("\n")
    except OSError:
        pass


# ------------------------------------------------------------------------------------------------------------------------------
#  preset
# ------------------------------------------------------------------------------------------------------------------------------

def cmd_preset(args):
    bw_common.check_absolute(args.x, args.z, "--x/--z")
    size = bw_common.resolve_world_size(args.out, args.world_radius, args.edge_size)
    why = bw_common.outside_world(args.x, args.z, size)
    if why:
        print(f"warning: {why}", file=sys.stderr)
    lake = dict(PRESETS[args.name])
    lake.update({"Id": f"lake_{args.name}", "Center": {"x": args.x, "y": lake["WaterLevel"], "z": args.z},
                 "CurrentLevel": lake["WaterLevel"]})
    cfg = dict(DEFAULT_CONFIG)
    cfg["Lakes"] = [lake]
    out = args.out or f"lakes_{args.name}.json"
    save_lakes(out, cfg, args.force)
    print(f"Saved lake preset '{args.name}' to {out}")


# ------------------------------------------------------------------------------------------------------------------------------
#  from-tarn
# ------------------------------------------------------------------------------------------------------------------------------

def sanitize_id(name, taken):
    base = re.sub(r"[^A-Za-z0-9._-]+", "-", str(name)).strip("-.") or "lake"
    base = base[:40].strip("-.") or "lake"
    cand, n = base, 2
    while cand in taken:
        cand = f"{base[: 40 - len(str(n)) - 1]}-{n}"
        n += 1
    taken.add(cand)
    return cand


def r3(v):
    f = round(float(v), 3)
    return 0.0 if f == 0 else f


def parse_tarn(text, source="tarn list"):
    """Tarn's lake list -> ([lake dict], [warnings]). One lake per line, '#' lines and blank lines skipped, ';' separated, invariant culture numbers."""
    lakes, warns, taken = [], [], set()
    for ln, raw in enumerate(text.splitlines(), 1):
        line = raw.strip().lstrip("﻿")
        if not line or line.startswith("#"):
            continue
        f = [x.strip() for x in line.split(";")]
        if len(f) < 9:
            warns.append(f"line {ln}: {len(f)} field(s), at least 9 are needed (name;x;z;level;minX;minZ;maxX;maxZ;depth); skipped")
            continue
        vals = []
        bad = False
        for k in range(1, len(f)):
            if f[k] == "":
                if k >= 9:
                    vals.append(None)
                    continue
                bad = True
                break
            try:
                v = float(f[k])
            except ValueError:
                bad = True
                break
            if not math.isfinite(v):
                bad = True
                break
            vals.append(v)
        if bad:
            warns.append(f"line {ln}: a number could not be read (invariant culture: '.' decimal point, no thousands separators); skipped")
            continue
        name = f[0] or f"Lake {len(lakes) + 1}"
        x, z, level, minx, minz, maxx, maxz, depth = vals[:8]
        extra = vals[8:]
        map_level = extra[0] if len(extra) >= 1 and extra[0] is not None else None
        out_xz = (extra[1], extra[2]) if len(extra) >= 3 and extra[1] is not None and extra[2] is not None else None
        floor_w = (extra[3], extra[4]) if len(extra) >= 5 and extra[3] is not None and extra[4] is not None else None
        water = map_level if map_level is not None else level
        if maxx < minx:
            minx, maxx = maxx, minx
        if maxz < minz:
            minz, maxz = maxz, minz
        w, d = maxx - minx, maxz - minz
        radius = min(max(max(w, d) / 2.0 / 1.35, RADIUS_RANGE[0]), RADIUS_RANGE[1])
        lid = sanitize_id(name, taken)
        lk = {"Id": lid, "Name": name[:NAME_MAX], "Center": {"x": r3(x), "y": r3(water), "z": r3(z)},
              "WaterLevel": r3(water), "Radius": r3(radius), "BedDepth": r3(min(max(depth, BED_RANGE[0]), BED_RANGE[1])),
              "CurrentLevel": r3(level), "HasRiverOutlet": True}
        if out_xz is not None:
            lk["OutletPos"] = {"x": r3(out_xz[0]), "y": r3(water), "z": r3(out_xz[1])}
        lk["HasWaterfall"] = True
        lk["Excavated"] = False
        lk["Box"] = {"MinX": r3(minx), "MinZ": r3(minz), "MaxX": r3(maxx), "MaxZ": r3(maxz)}
        if out_xz is not None and floor_w is not None:
            lk["Cut"] = {"X": r3(out_xz[0]), "Z": r3(out_xz[1]), "Floor": r3(floor_w[0]), "Width": r3(floor_w[1])}
        prob = box_problem(lk["Box"], lk["Center"])
        if prob:
            warns.append(f"line {ln} ('{name}'): {prob}; the game would ignore this Box")
        if water <= SEA_LAKE_LIMIT:
            warns.append(f"line {ln} ('{name}'): level {water:g} m is at or under 30.2 m, which is the SEA; make it a basin in the heightmap instead")
        if depth < BED_RANGE[0] or depth > BED_RANGE[1]:
            warns.append(f"line {ln} ('{name}'): depth {depth:g} clamped to {lk['BedDepth']:g}")
        if max(w, d) / 2.0 / 1.35 > RADIUS_RANGE[1] or max(w, d) / 2.0 / 1.35 < RADIUS_RANGE[0]:
            warns.append(f"line {ln} ('{name}'): Radius clamped to {lk['Radius']:g}")
        lakes.append(lk)
    return lakes, warns


def cmd_from_tarn(args):
    p = pathlib.Path(args.file)
    if not p.is_file():
        bw_common.die(f"Tarn lake list not found: {p}")
    try:
        text = p.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeDecodeError) as e:
        bw_common.die(f"cannot read {p}: {e}")
    lakes, warns = parse_tarn(text, str(p))
    if not lakes:
        for w in warns:
            print(f"warning: {w}", file=sys.stderr)
        bw_common.die("no lakes found in the Tarn list")
    cfg = dict(DEFAULT_CONFIG)
    cfg["Lakes"] = []
    if args.merge:
        old, _d = load_lakes_json(args.merge)
        if not isinstance(old, dict):
            bw_common.die("--merge file must be a lakes.json object")
        cfg = {}
        for k, v in old.items():
            cfg["Lakes" if _fold(k) == "lakes" else k] = v
        if not isinstance(cfg.get("Lakes"), list):
            cfg["Lakes"] = []
        existing = {ci(l, "Id"): i for i, l in enumerate(cfg["Lakes"]) if isinstance(l, dict)}
        added = replaced = 0
        for lk in lakes:
            # the Id was made unique inside the Tarn list; against the existing file a same Id means the same lake: it is replaced
            if lk["Id"] in existing:
                cfg["Lakes"][existing[lk["Id"]]] = lk
                replaced += 1
            else:
                cfg["Lakes"].append(lk)
                added += 1
        print(f"merge: {added} added, {replaced} replaced, {len(cfg['Lakes']) - added - replaced} kept from {args.merge}", file=sys.stderr)
    else:
        cfg["Lakes"] = lakes
    if len(cfg["Lakes"]) > MAX_LAKES:
        warns.append(f"{len(cfg['Lakes'])} lakes: the game keeps only the first {MAX_LAKES}")
    for w in warns:
        print(f"warning: {w}", file=sys.stderr)
    out = args.out or "lakes.json"
    save_lakes(out, cfg, args.force)
    print(f"Converted {len(lakes)} Tarn lake(s) to {out} (heights are absolute Y; Excavated false: the water fills each lake's natural basin inside its Box)")


def main(argv=None):
    parser = argparse.ArgumentParser(description="BetterWorlds Lake CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p = sub.add_parser("drain", help="Calculate weir drainage rate")
    p.add_argument("--level", type=float, default=65.0, help="Current lake level (absolute Y)")
    p.add_argument("--floor", type=float, default=60.0, help="Trench floor level (absolute Y)")
    p.add_argument("--width", type=float, default=2.0, help="Trench cut width (m)")
    p.add_argument("--radius", type=float, default=70.0, help="Lake radius (m)")
    p.set_defaults(func=cmd_drain)

    p = sub.add_parser("info", help="Inspect lakes.json")
    p.add_argument("file", help="Path to lakes.json")
    bw_common.add_world_args(p)
    p.set_defaults(func=cmd_info)

    p = sub.add_parser("preset", help="Create a lakes.json from a preset")
    p.add_argument("name", choices=sorted(PRESETS))
    p.add_argument("--x", type=float, default=1200.0, help="Lake centre X")
    p.add_argument("--z", type=float, default=2400.0, help="Lake centre Z")
    p.add_argument("-o", "--out", help="Output path (default ./lakes_<preset>.json)")
    p.add_argument("--force", action="store_true", help="Overwrite an existing output file")
    bw_common.add_world_args(p)
    p.set_defaults(func=cmd_preset)

    p = sub.add_parser("from-tarn", help="Convert a Tarn lake list (<world>.txt) to lakes.json")
    p.add_argument("file", help="Tarn's BepInEx/config/Tarn/<world>.txt: name;x;z;level;minX;minZ;maxX;maxZ;depth[;MapLevel;OutX;OutZ;Floor;Width]")
    p.add_argument("-o", "--out", help="Output path (default ./lakes.json)")
    p.add_argument("--merge", metavar="existing.json", help="add the converted lakes to an existing lakes.json (same Id: replaced; the other lakes and all settings are kept)")
    p.add_argument("--force", action="store_true", help="Overwrite an existing output file")
    p.set_defaults(func=cmd_from_tarn)

    args = parser.parse_args(argv)
    args.func(args)


if __name__ == "__main__":
    main()
