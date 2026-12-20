#!/usr/bin/env python3
"""
BetterWorlds Flora CLI - Vegetation profiles, canopy multipliers, and treeline elevation presets.
"""

import argparse
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

DEFAULT_CONFIG = {
    "DeduplicationEnabled": True,
    "GlobalDensityMultiplier": 1.0,
    "TreeScaleVariance": 1.0,
    "TreelineAltitude": 180.0,
    "EnableTreelineFade": False,   # opt-in; TreelineAltitude is metres ABOVE SEA LEVEL (no +30)
    "MeadowsMultiplier": 1.0,
    "BlackForestMultiplier": 1.0,
    "SwampMultiplier": 1.0,
    "MountainMultiplier": 1.0,
    "PlainsMultiplier": 1.0,
    "MistlandsMultiplier": 1.0,
    "AshlandsMultiplier": 1.0,
    "DeepNorthMultiplier": 1.0
}  # identical to the C# VegetationConfig defaults (neutral)

PRESETS = {
    "dense-taiga": {
        "GlobalDensityMultiplier": 1.6,
        "TreeScaleVariance": 1.25,
        "BlackForestMultiplier": 1.8,
        "MountainMultiplier": 0.6,
        "TreelineAltitude": 220.0
    },
    "sparse-savanna": {
        "GlobalDensityMultiplier": 0.6,
        "TreeScaleVariance": 0.8,
        "PlainsMultiplier": 0.5,
        "MeadowsMultiplier": 0.7
    },
    "ancient-canopy": {
        "GlobalDensityMultiplier": 1.3,
        "TreeScaleVariance": 2.2,  # Massive ancient oaks and firs mixed with saplings
        "BlackForestMultiplier": 1.5,
        "MistlandsMultiplier": 1.6
    },
    "alpine-tundra": {
        "EnableTreelineFade": True,
        "TreelineAltitude": 110.0,
        "MountainMultiplier": 0.15,
        "DeepNorthMultiplier": 0.1
    }
}

def cmd_preset(args):
    name = args.name.lower()
    if name not in PRESETS:
        print(f"Unknown preset '{name}'. Choices: {', '.join(PRESETS.keys())}", file=sys.stderr)
        sys.exit(1)

    cfg = dict(DEFAULT_CONFIG)
    cfg.update(PRESETS[name])

    out_path = args.out or f"vegetation_{name}.json"
    bw_common.save_json(out_path, cfg, overwrite=args.force)
    print(f"Saved vegetation preset '{name}' to {out_path}")

def cmd_info(args):
    data = bw_common.load_json(args.file, "vegetation file")
    size = bw_common.resolve_world_size(args.file, args.world_radius, args.edge_size)
    print("BetterVegetation Configuration:")
    print(f"  World:              radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
    print(f"  Deduplication:      {data.get('DeduplicationEnabled', True)}  (not implemented in game)")
    print(f"  Treeline enabled:   {data.get('EnableTreelineFade', False)}  (TreelineAltitude is metres above sea level)")
    def num(key, default):
        v = data.get(key, default)
        return default if v is None else float(v)
    print(f"  Global Density:     {num('GlobalDensityMultiplier', 1.0):.2f}x")
    print(f"  Tree Scale Var:     {num('TreeScaleVariance', 1.0):.2f}x")
    print(f"  Treeline Altitude:  {num('TreelineAltitude', 180.0):.0f} m")
    for biome in ("Meadows", "BlackForest", "Swamp", "Mountain", "Plains", "Mistlands", "Ashlands", "DeepNorth"):
        print(f"  {biome + ' Mult:':<19} {num(biome + 'Multiplier', 1.0):.2f}x")
    zones = data.get('customZones') or []
    print(f"  Custom zones:       {len(zones)}")
    for zi, z in enumerate(zones):
        why = bw_common.outside_world(z.get('x', 0), z.get('z', 0), size)
        if why:
            print(f"  WARNING: zone[{zi}] '{z.get('name', '?')}' {why}")

def main():
    parser = argparse.ArgumentParser(description="BetterWorlds Flora CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_info = sub.add_parser("info", help="Inspect vegetation.json")
    p_info.add_argument("file", help="Path to vegetation.json")
    bw_common.add_world_args(p_info)
    p_info.set_defaults(func=cmd_info)

    p_pre = sub.add_parser("preset", help="Create vegetation preset JSON")
    p_pre.add_argument("name", choices=["dense-taiga", "sparse-savanna", "ancient-canopy", "alpine-tundra"], help="Preset name")
    p_pre.add_argument("-o", "--out", help="Output file path")
    p_pre.add_argument("--force", action="store_true", help="Overwrite an existing output file")
    p_pre.set_defaults(func=cmd_preset)

    args = parser.parse_args()
    args.func(args)

if __name__ == "__main__":
    main()
