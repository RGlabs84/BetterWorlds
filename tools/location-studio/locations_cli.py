#!/usr/bin/env python3
"""
BetterLocations CLI — Tooling for managing procedural location filtering, slope stability, Cairn waymarkers, the game's default locations (skip / keep / counts) and the location map.
"""

import json
import math
import os
import sys
import pathlib
import argparse

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import bw_common  # noqa: E402
import location_map  # noqa: E402

FILE_NAME = "better_locations_config.json"


DEFAULT_CONFIG = {
    "configVersion": 2,
    "enableStabilityFilter": False,   # opt-in: same default as the game and the Studio
    "maxFootprintSlopeDelta": 16.0,
    "enableWaterClearanceFilter": True,
    "waterClearanceMargin": 1.5,
    "enableMountainSafety": True,
    "maxMountainLocationAltitude": 3500.0,
    "enableCairnWaymarking": True,
    "cairnWaymarkers": [],
    "enableCustomLocationSeeding": True,
    "customLocations": []
}

def load_config(path, default):
    """Returns (config, target_path). Never falls back to the repository's sample file."""
    target, where = bw_common.resolve_target(path, FILE_NAME)
    if target.is_file():
        return bw_common.load_json(target, "config"), target
    print(f"Note: {target} does not exist yet ({where}); starting from defaults.")
    return default.copy(), target


def save_config(path, data):
    data = dict(data)
    data["configVersion"] = 2   # files below version 2 are read with the stability filter forced off
    bw_common.save_json(path, data)
    print(f"Configuration saved to: {path}")


def world_checks(cfg, size):
    """Waymarkers and seeds outside the world (radius + edge) are legal but never appear; each one is a warning."""
    out = []
    for key, label in (("cairnWaymarkers", "cairnWaymarkers"), ("customLocations", "customLocations")):
        for i, m in enumerate(cfg.get(key) or []):
            why = bw_common.outside_world(m.get("x", m.get("wx", 0)), m.get("z", m.get("wz", 0)), size)
            if why:
                out.append(f"{label}[{i}] '{m.get('name', '?')}' {why}")
    return out


def cmd_info(args):
    cfg, source = load_config(args.config, DEFAULT_CONFIG)
    size = bw_common.resolve_world_size(source, args.world_radius, args.edge_size)
    print("=" * 60)
    print(f" BetterLocations Configuration [{source}]")
    print("=" * 60)
    print(f"  World: radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
    for k, v in cfg.items():
        if k == "cairnWaymarkers":
            print(f"  {k:<28}: {len(v)} waymarkers")
        else:
            print(f"  {k:<28}: {v}")
    for w in world_checks(cfg, size):
        print(f"  WARNING: {w}")
    print("=" * 60)

def parse_quantity_scale(text):
    """quantityScale: "area" (default; ordinary location counts grow with the world's area, (radius / 10000)^2 capped at 100), "vanilla", or a number 0.1 to 100.
    Only new worlds are affected (counts are decided while a world's locations are generated)."""
    low = str(text).strip().lower()
    if low in ("area", "vanilla"):
        return low
    try:
        v = float(low)
    except ValueError:
        bw_common.die(f"--quantity-scale must be 'area', 'vanilla' or a number, not '{text}'")
    if not (v == v) or v in (float("inf"), float("-inf")) or v < 0.1 or v > 100:
        bw_common.die("--quantity-scale as a number must be between 0.1 and 100")
    return v


def cmd_filter(args):
    cfg, source = load_config(args.config, DEFAULT_CONFIG)
    if args.stability is not None:
        cfg["enableStabilityFilter"] = args.stability
    if args.quantity_scale is not None:
        cfg["quantityScale"] = parse_quantity_scale(args.quantity_scale)
    if args.max_slope is not None:
        cfg["maxFootprintSlopeDelta"] = float(args.max_slope)
    if args.water_clearance is not None:
        cfg["waterClearanceMargin"] = float(args.water_clearance)
    if args.max_altitude is not None:
        cfg["maxMountainLocationAltitude"] = float(args.max_altitude)
    save_config(source, cfg)
    print("Updated location filtering parameters!")

def cmd_cairn_add(args):
    cfg, source = load_config(args.config, DEFAULT_CONFIG)
    markers = cfg.get("cairnWaymarkers", [])
    x_val = float(args.x)
    z_val = float(args.z)
    bw_common.check_absolute(x_val, z_val, "cairn-add")
    why = bw_common.outside_world(x_val, z_val, bw_common.resolve_world_size(source, args.world_radius, args.edge_size))
    if why:
        print(f"warning: {why}", file=sys.stderr)
    # Canonical waymarker shape: name + absolute world x/y/z (legacy wx/wz are only read, never written).
    new_marker = {"name": args.name, "x": x_val, "y": float(args.y), "z": z_val}
    markers.append(new_marker)
    cfg["cairnWaymarkers"] = markers
    save_config(source, cfg)
    print(f"Added map-pin waymarker '{args.name}' at ({args.x}, {args.z})!")

def cmd_cairn_list(args):
    cfg, source = load_config(args.config, DEFAULT_CONFIG)
    markers = cfg.get("cairnWaymarkers", [])
    print(f"Registered map-pin waymarkers ({len(markers)}):")
    for i, m in enumerate(markers):
        print(f"  [{i+1}] {m.get('name', 'Cairn')} - ({m.get('x', m.get('wx', 0))}, {m.get('z', m.get('wz', 0))})")

def parse_keep(text):
    """A keep list: names, wildcards (prefix*, *suffix, *part*) and groups (@crypts, @dungeons), separated by commas or spaces."""
    out = []
    for token in str(text).replace(";", ",").replace(" ", ",").split(","):
        token = token.strip()
        if not token:
            continue
        if token.startswith("@") and token.lower() not in location_map.GROUPS:
            bw_common.die(f"'{token}' is not a group (known: {', '.join(sorted(location_map.GROUPS))})")
        if len(token) > 128:
            bw_common.die("a name in --keep is longer than 128 characters")
        out.append(token.lower() if token.startswith("@") else token)
    return out


def parse_count(text):
    name, sep, number = str(text).partition("=")
    name = name.strip()
    if not name or not sep:
        bw_common.die(f"--count must be NAME=N, not '{text}'")
    try:
        n = int(float(number))
    except ValueError:
        bw_common.die(f"--count {name}: '{number}' is not a number")
    if n < 0 or n > 1000000:
        bw_common.die(f"--count {name}: the count must be 0 (to remove it) to 1,000,000")
    return name, n


def cmd_defaults(args):
    """skipDefaultLocations, keepDefaultLocations, defaultLocationQuantities (new worlds only: they act while a world's locations are generated)."""
    cfg, source = load_config(args.config, DEFAULT_CONFIG)
    if args.skip is not None:
        if args.skip == "inherit":
            cfg.pop("skipDefaultLocations", None)   # heightmap.cfg's Skip Default Locations decides, else no skipping
        else:
            cfg["skipDefaultLocations"] = args.skip == "on"
    if args.keep is not None:
        keep = parse_keep(args.keep)
        if keep:
            cfg["keepDefaultLocations"] = keep
        else:
            cfg.pop("keepDefaultLocations", None)
    if args.count or args.clear_counts:
        counts = {} if args.clear_counts else dict(cfg.get("defaultLocationQuantities") or {})
        for c in args.count or []:
            name, n = parse_count(c)
            if n == 0:
                counts.pop(name, None)
            else:
                counts[name] = n
        if counts:
            cfg["defaultLocationQuantities"] = counts
        else:
            cfg.pop("defaultLocationQuantities", None)
    if any(v is not None and v is not False and v != [] for v in (args.skip, args.keep, args.count, args.clear_counts or None)):
        save_config(source, cfg)
    skip = cfg.get("skipDefaultLocations")
    print(f"skipDefaultLocations     : {'(not in the file: heightmap.cfg Skip Default Locations decides, else off)' if skip is None else skip}")
    print(f"keepDefaultLocations     : {cfg.get('keepDefaultLocations', [])}")
    print(f"defaultLocationQuantities: {cfg.get('defaultLocationQuantities', {})}")
    print("These act when a NEW world's locations are generated (or genloc): the game's own placement is switched off for every location that is not kept; "
          "the start position, the location map's pins and the seeds are still placed. A kept location keeps the game's count (times quantityScale), or the count given here. @crypts = "
          + ", ".join(location_map.GROUPS["@crypts"]) + ". @dungeons adds " + ", ".join(n for n in location_map.GROUPS["@dungeons"] if n not in location_map.GROUPS["@crypts"]) + ".")


def cmd_pins(args):
    """Reads a location map the way the game does and prints its pins, the legend's problems and the zones two pins would fight over."""
    png, where = bw_common.resolve_target(args.png, "locationmap.png")
    if not png.is_file():
        bw_common.die(f"no location map at {png} ({where})")
    legend_path = pathlib.Path(args.legend) if args.legend else png.with_suffix(".txt")
    if legend_path.is_file():
        entries, notes = location_map.parse_legend(legend_path.read_text(encoding="utf-8-sig"))
    else:
        entries, notes = [], [("warning", f"no legend at {legend_path}: the game uses its built-in table of its own locations (StartTemple 255,0,0, Crypt2 255,242,204, ...)")]
    try:
        size, pixels = location_map.read_sparse_png(str(png))
    except ValueError as e:
        bw_common.die(f"{png.name}: {e}")
    sz = bw_common.resolve_world_size(png, args.world_radius, args.edge_size)
    total = 2 * (sz["radius"] + sz["edge"])
    by_name, unmapped = location_map.find_pins(size, pixels, entries, args.grid)
    print("=" * 60)
    print(f" Location map [{png}]")
    print("=" * 60)
    print(f"  {size} x {size} px over {total:g} m ({sz['source']}); {len(pixels)} non-black pixel(s); {sum(len(v) for v in by_name.values())} pin(s) of {len(by_name)} name(s)")
    for level, text in notes:
        print(f"  {level.upper()}: {text}")
    for colour, n in unmapped:
        print(f"  NOTE: {n} area(s) of colour {colour} have no legend line and are dropped")
    zone_owner, problems = {}, 0
    for name in sorted(by_name):
        pins = by_name[name]
        print(f"  {name}: {len(pins)} pin(s)")
        for px, py, area in pins:
            x, z = location_map.to_world(px, py, size, total, args.grid)
            why = bw_common.outside_world(x, z, sz)
            zone = location_map.zone_of(x, z)
            if zone in zone_owner:
                print(f"    WARNING: {name} at ({x:.0f}, {z:.0f}) shares zone {zone} with {zone_owner[zone]}: the game keeps one location per 64 m zone")
                problems += 1
            else:
                zone_owner[zone] = name
            if why:
                print(f"    WARNING: {name} at ({x:.0f}, {z:.0f}) {why}")
                problems += 1
            if args.list:
                print(f"    ({x:.1f}, {z:.1f})  pixel ({px}, {py})  area {area} px")
    if args.json:
        rows = []
        for name, pins in by_name.items():
            for px, py, area in pins:
                x, z = location_map.to_world(px, py, size, total, args.grid)
                rows.append({"name": name, "pixelX": px, "pixelMapRow": py, "x": x, "z": z, "areaPixels": area})
        pathlib.Path(args.json).write_text(json.dumps(rows, indent=1), encoding="utf-8")
        print(f"  wrote {len(rows)} pin(s) to {args.json}")
    print("=" * 60)
    if problems:
        sys.exit(1)


START_KEYS = ("override start position", "start position x", "start position y")


def _cfg_key(line):
    """The key of a heightmap.cfg line as the game reads it (MapCfg: '#', ';' and '[' lines skipped, key = text before the first '=', any case), or None."""
    t = line.strip().lstrip("\ufeff")
    if not t or t[0] in "#;[" or "=" not in t or t.index("=") == 0:
        return None
    return " ".join(t[:t.index("=")].split()).lower()


def start_from_cfg(text):
    """heightmap.cfg's start position as the game reads it (the last line of a key wins): {"override": bool, "x": float, "z": float}. Start Position Y is the world's z."""
    out = {"override": False, "x": 0.0, "z": 0.0}
    for line in str(text or "").splitlines():
        key = _cfg_key(line)
        if key not in START_KEYS:
            continue
        value = line.split("=", 1)[1].strip()
        if key == START_KEYS[0]:
            out["override"] = value.lower() == "true"
        else:
            try:
                v = float(value)
            except ValueError:
                continue
            if math.isfinite(v):
                out["x" if key == START_KEYS[1] else "z"] = v
    return out


def _start_number(v):
    """The Studio's form of a start coordinate: within +-1,000,000 (Better Continents' range), to the centimetre, no trailing zeros."""
    v = max(-1000000.0, min(1000000.0, round(float(v), 2)))
    t = f"{v:.2f}".rstrip("0").rstrip(".")
    return "0" if t in ("-0", "") else t


def set_start_in_cfg(text, override, x=0.0, z=0.0):
    """heightmap.cfg's text with the start position lines replaced: every Override Start Position / Start Position X / Start Position Y line is removed (any case),
    and with `override` the three lines are appended (Override Start Position = true, X, Y = the world's z), as the Studio writes them. Other lines stay as they are."""
    lines = str(text or "").splitlines()
    kept = [ln for ln in lines if _cfg_key(ln) not in START_KEYS]
    if override:
        kept += ["Override Start Position = true", f"Start Position X = {_start_number(x)}", f"Start Position Y = {_start_number(z)}"]
    return "\n".join(kept) + ("\n" if kept else "")


def cmd_start(args):
    """The start position in heightmap.cfg (new worlds only): show it, set it (--x / --z) or switch it off (--off)."""
    cfg_path, where = bw_common.resolve_target(args.cfg, "heightmap.cfg")
    text = cfg_path.read_text(encoding="utf-8-sig") if cfg_path.is_file() else ""
    if args.x is not None or args.z is not None or args.off:
        if args.off and (args.x is not None or args.z is not None):
            bw_common.die("start: give --x and --z, or --off, not both")
        if args.off:
            new = set_start_in_cfg(text, False)
        else:
            if args.x is None or args.z is None:
                bw_common.die("start: give both --x and --z (world metres; --z is the north-south axis, written as Start Position Y)")
            bw_common.check_absolute(args.x, args.z, "start")
            why = bw_common.outside_world(args.x, args.z, bw_common.resolve_world_size(cfg_path, args.world_radius, args.edge_size))
            if why:
                print(f"warning: {why}: the game refuses a start outside the world and chooses the start itself", file=sys.stderr)
            new = set_start_in_cfg(text, True, args.x, args.z)
        try:
            cfg_path.parent.mkdir(parents=True, exist_ok=True)
            tmp = cfg_path.with_name(cfg_path.name + ".tmp")
            tmp.write_text(new, encoding="utf-8")
            os.replace(tmp, cfg_path)
        except OSError as e:
            bw_common.die(f"cannot write {cfg_path}: {e}")
        text = new
        print(f"heightmap.cfg saved: {cfg_path} ({where})")
    sp = start_from_cfg(text)
    if sp["override"]:
        print(f"Start position: x {sp['x']:g}, z {sp['z']:g} (Override Start Position = true; Start Position Y is the world's z)")
    else:
        print("Start position: the game chooses it (a Meadows spot near the centre); no Override Start Position in " + str(cfg_path))
    print("It acts when a NEW world is created from these files (the StartTemple goes there); pick dry land: the game does not check it.")


def main():
    parser = argparse.ArgumentParser(description="BetterLocations Management CLI")
    parser.add_argument("--config", help="Custom path to better_locations_config.json")
    bw_common.add_world_args(parser)
    subparsers = parser.add_subparsers(dest="subcommand")

    p_info = subparsers.add_parser("info", help="Display current location filter settings")
    p_info.set_defaults(func=cmd_info)

    p_filter = subparsers.add_parser("filter", help="Update filter tolerances")
    p_filter.add_argument("--stability", dest="stability", action="store_true", default=None,
                          help="Switch the slope stability filter ON (opt-in; it is off by default)")
    p_filter.add_argument("--no-stability", dest="stability", action="store_false",
                          help="Switch the slope stability filter OFF")
    p_filter.add_argument("--quantity-scale", metavar="area|vanilla|N",
                          help="How many ordinary locations a big world gets: 'area' (grows with the world's area, the default when the key is absent), "
                               "'vanilla' (the game's own counts) or a number")
    p_filter.add_argument("--max-slope", type=float, help="Max footprint slope delta in meters")
    p_filter.add_argument("--water-clearance", type=float, help="Water clearance margin in meters")
    p_filter.add_argument("--max-altitude", type=float, help="Max structure altitude in meters")
    p_filter.set_defaults(func=cmd_filter)

    p_def = subparsers.add_parser("defaults", help="The game's default locations: skip them, keep some, set the counts of the kept ones (new worlds only)")
    p_def.add_argument("--skip", choices=["on", "off", "inherit"], default=None,
                       help="on: switch the game's own location placement off (only the start, the location map's pins and the seeds are placed); off: leave it; "
                            "inherit: take the key out of the file (heightmap.cfg's Skip Default Locations decides, else off)")
    p_def.add_argument("--keep", metavar="LIST", default=None,
                       help="locations skipping leaves in place: names, wildcards (Crypt*, *Cave*) and groups (@crypts, @dungeons), comma separated; an empty list clears it")
    p_def.add_argument("--count", action="append", metavar="NAME=N", help="the count of a kept location (wins over quantityScale); N = 0 removes it. Repeatable")
    p_def.add_argument("--clear-counts", action="store_true", help="remove every count")
    p_def.set_defaults(func=cmd_defaults)

    p_pins = subparsers.add_parser("pins", help="Check a location map (locationmap.png + locationmap.txt): its pins, the legend's problems, zones two pins share")
    p_pins.add_argument("png", nargs="?", help="the picture (default: locationmap.png in the config folder)")
    p_pins.add_argument("legend", nargs="?", help="the legend (default: the same name with .txt)")
    p_pins.add_argument("--grid", choices=["exact", "corner"], default="exact",
                        help="exact (default, Better Continents 0.10: pins on pixel / (size - 1)) or corner (a map written by a Better Continents EXPORT: pixel / size)")
    p_pins.add_argument("--list", action="store_true", help="list every pin with its world position")
    p_pins.add_argument("--json", metavar="FILE", help="write the pins to a JSON file")
    p_pins.set_defaults(func=cmd_pins)

    p_start = subparsers.add_parser("start", help="The start position in heightmap.cfg (Override Start Position, Start Position X / Y; new worlds only): show, set or switch off")
    p_start.add_argument("--x", type=float, help="World X in metres")
    p_start.add_argument("--z", type=float, help="World Z in metres (north-south; written as Start Position Y, Better Continents' name)")
    p_start.add_argument("--off", action="store_true", help="Remove the start position lines: the game chooses the start")
    p_start.add_argument("--cfg", help="heightmap.cfg to edit (a file, or a folder that holds it; default: the game config folder)")
    p_start.set_defaults(func=cmd_start)

    p_add = subparsers.add_parser("cairn-add", help="Register a new Cairn waymarker")
    p_add.add_argument("name", help="Name of the cairn landmark")
    p_add.add_argument("x", type=float, help="World X coordinate")
    p_add.add_argument("z", type=float, help="World Z coordinate")
    p_add.add_argument("--y", type=float, default=0.0, help="Absolute world Y (0 = the game uses the terrain height)")
    p_add.set_defaults(func=cmd_cairn_add)

    p_list = subparsers.add_parser("cairn-list", help="List all Cairn waymarkers")
    p_list.set_defaults(func=cmd_cairn_list)

    args = parser.parse_args()
    if hasattr(args, "func"):
        args.func(args)
    else:
        parser.print_help()

if __name__ == "__main__":
    main()
