#!/usr/bin/env python3
"""
BetterSpawns CLI — Tooling for managing ecology presets, peak unclamping, and territorial zones.
"""

import sys
import pathlib
import argparse

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

FILE_NAME = "better_spawns_config.json"
# peakStartAltitude is metres ABOVE SEA LEVEL (same convention as vanilla altitudes), not world Y.
# apexWildernessRadius: 0 (or missing) = AUTOMATIC, 5000 m x the world's layout ratio (radius / 10000 for a "scaled" layout, at least 1000 m), so the ring sits at the
# same place on the map of a bigger world. A number > 0 is a FIXED distance in metres from the centre, used as written in every world size.


# Neutral/vanilla defaults (what the game uses when no config exists): the three feature switches are OFF.
DEFAULT_CONFIG = {
    "enableEcology": True,
    "globalSpawnMultiplier": 1.0,
    "liftPeakAltitude": False,
    "peakMaxAltitude": 4000.0,
    "peakMaxTilt": 65.0,
    "peakStartAltitude": 100.0,
    "enableSanctuary": False,
    "sanctuaryRadius": 500.0,
    "enableApexWilderness": False,
    "apexWildernessRadius": 0.0,       # 0 = automatic (5000 m x radius / 10000)
    "apexStarBonus": 0.25,
}

PRESETS = {
    "balanced": {
        "enableEcology": True,
        "globalSpawnMultiplier": 1.0,
        "liftPeakAltitude": True,
        "peakMaxAltitude": 3500.0,
        "peakMaxTilt": 65.0,
        "peakStartAltitude": 100.0,
        "enableSanctuary": True,
        "sanctuaryRadius": 500.0,
        "enableApexWilderness": True,
        "apexWildernessRadius": 0.0,
        "apexStarBonus": 0.25
    },
    "sanctuary": {
        "enableEcology": True,
        "globalSpawnMultiplier": 0.8,
        "liftPeakAltitude": True,
        "peakMaxAltitude": 3000.0,
        "peakMaxTilt": 60.0,
        "peakStartAltitude": 100.0,
        "enableSanctuary": True,
        "sanctuaryRadius": 1800.0,
        "enableApexWilderness": False,
        "apexWildernessRadius": 0.0,
        "apexStarBonus": 0.10
    },
    "apex": {
        "enableEcology": True,
        "globalSpawnMultiplier": 2.0,
        "liftPeakAltitude": True,
        "peakMaxAltitude": 4500.0,
        "peakMaxTilt": 75.0,
        "peakStartAltitude": 100.0,
        "enableSanctuary": False,
        "sanctuaryRadius": 0.0,
        "enableApexWilderness": True,
        "apexWildernessRadius": 2500.0,
        "apexStarBonus": 0.60
    },
    "alpine": {
        "enableEcology": True,
        "globalSpawnMultiplier": 1.2,
        "liftPeakAltitude": True,
        "peakMaxAltitude": 5000.0,
        "peakMaxTilt": 80.0,
        "peakStartAltitude": 100.0,
        "enableSanctuary": True,
        "sanctuaryRadius": 400.0,
        "enableApexWilderness": True,
        "apexWildernessRadius": 0.0,
        "apexStarBonus": 0.35
    }
}

def load_config(path, default):
    """Returns (config, target_path). Never falls back to the repository's sample file."""
    target, where = bw_common.resolve_target(path, FILE_NAME)
    if target.is_file():
        return bw_common.load_json(target, "config"), target
    print(f"Note: {target} does not exist yet ({where}); starting from defaults.")
    return default.copy(), target


def save_config(path, data):
    bw_common.save_json(path, data)
    print(f"Configuration saved to: {path}")


RADIUS_KEYS = ("sanctuaryRadius", "apexWildernessRadius")      # metres from the centre: never more than the largest world allows


def apex_text(cfg, size):
    """apexWildernessRadius as the game reads it: <= 0 / missing = automatic."""
    apex = cfg.get("apexWildernessRadius")
    if not isinstance(apex, (int, float)) or isinstance(apex, bool) or apex <= 0:
        auto = max(1000.0, 5000.0 * size["ratio"])
        return f"automatic: {auto:g} m (5000 m x {size['ratio']:g})"
    return f"fixed: {max(apex, 1000.0):g} m"


def world_checks(cfg, size):
    """Warnings (not errors): rings or zones that the world is too small for. The game keeps them as written."""
    out = []
    apex = cfg.get("apexWildernessRadius")
    if cfg.get("enableApexWilderness") and isinstance(apex, (int, float)) and apex > 0 and apex >= size["total"]:
        out.append(f"apexWildernessRadius {apex:g} is not inside this world (radius {size['radius']:g} m + edge {size['edge']:g} m): the apex ring never applies")
    for zi, z in enumerate(cfg.get("customZones") or []):
        why = bw_common.outside_world(z.get("x", 0), z.get("z", 0), size)
        if why:
            out.append(f"customZones[{zi}] '{z.get('name', '?')}' {why}")
    return out


def cmd_info(args):
    cfg, source = load_config(args.config, DEFAULT_CONFIG)
    size = bw_common.resolve_world_size(source, args.world_radius, args.edge_size)
    print("=" * 60)
    print(f" BetterSpawns Ecology Configuration [{source}]")
    print("=" * 60)
    print(f"  World: radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
    for k, v in cfg.items():
        extra = f"   ({apex_text(cfg, size)})" if k == "apexWildernessRadius" else ""
        print(f"  {k:<24}: {v}{extra}")
    for w in world_checks(cfg, size):
        print(f"  WARNING: {w}")
    print("=" * 60)

def cmd_preset(args):
    preset_name = args.name.lower()
    if preset_name not in PRESETS:
        print(f"Unknown preset '{preset_name}'. Options: {', '.join(PRESETS.keys())}", file=sys.stderr)
        sys.exit(1)
    cfg = PRESETS[preset_name]
    target, _ = bw_common.resolve_target(args.config, FILE_NAME)
    old = bw_common.load_json(target, "config") if target.is_file() else {}
    cfg = dict(cfg)
    if "customZones" in old:
        cfg["customZones"] = old["customZones"]  # keep zones authored in the studio
    save_config(target, cfg)
    print(f"Applied preset '{preset_name}'.")

def cmd_set(args):
    cfg, source = load_config(args.config, DEFAULT_CONFIG)
    key, val = args.key, args.val
    known = set(DEFAULT_CONFIG)
    if key not in known:
        bw_common.die(f"unknown key '{key}'. Valid keys: {', '.join(sorted(known))}")

    # Infer type
    if val.lower() in ("true", "false"):
        parsed = (val.lower() == "true")
    else:
        try:
            parsed = float(val)
        except ValueError:
            bw_common.die(f"'{val}' is not a number or true/false")

    if key in RADIUS_KEYS and isinstance(parsed, float) and not (0 <= parsed <= bw_common.ABSOLUTE_LIMIT_M):
        bw_common.die(f"{key} must be between 0 and {bw_common.ABSOLUTE_LIMIT_M:g} m (the largest world has a 100000 m radius)")
    cfg[key] = parsed
    size = bw_common.resolve_world_size(source, args.world_radius, args.edge_size)
    for w in world_checks(cfg, size):
        print(f"warning: {w}", file=sys.stderr)
    save_config(source, cfg)
    print(f"Updated {key} = {parsed}")

def main():
    parser = argparse.ArgumentParser(description="BetterSpawns Management CLI")
    parser.add_argument("--config", help="Custom path to better_spawns_config.json")
    bw_common.add_world_args(parser)
    subparsers = parser.add_subparsers(dest="subcommand")

    p_info = subparsers.add_parser("info", help="Display current ecology settings")
    p_info.set_defaults(func=cmd_info)

    p_preset = subparsers.add_parser("preset", help="Apply a predefined ecology preset")
    p_preset.add_argument("name", choices=["balanced", "sanctuary", "apex", "alpine"])
    p_preset.set_defaults(func=cmd_preset)

    p_set = subparsers.add_parser("set", help="Update a specific ecology parameter (apexWildernessRadius: 0 = automatic, 5000 m x radius / 10000; "
                                              "a number > 0 is a fixed distance in metres)")
    p_set.add_argument("key", help="Key name (e.g. globalSpawnMultiplier)")
    p_set.add_argument("val", help="Value to set")
    p_set.set_defaults(func=cmd_set)

    args = parser.parse_args()
    if hasattr(args, "func"):
        args.func(args)
    else:
        parser.print_help()

if __name__ == "__main__":
    main()
