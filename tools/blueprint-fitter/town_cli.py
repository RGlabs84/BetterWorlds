#!/usr/bin/env python3
"""
BetterTowns CLI — Tooling for scanning blueprints, fitting open frontier towns,
and synchronizing with TerroritySmellatory.
"""

import sys
import os
import argparse
import glob
import pathlib
import zlib

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

def cmd_scan(args):
    target_dir = args.directory if args.directory else os.getcwd()
    if not os.path.isdir(target_dir):
        bw_common.die(f"'{target_dir}' is not a valid directory.")

    bps = glob.glob(os.path.join(target_dir, "*.blueprint")) + glob.glob(os.path.join(target_dir, "*.vbuild"))
    print("=" * 60)
    print(f" Blueprints in {target_dir} ({len(bps)} found)")
    print("=" * 60)
    for i, path in enumerate(sorted(bps)):
        size_kb = os.path.getsize(path) / 1024.0
        print(f"  [{i+1:<2}] {os.path.basename(path):<36} ({size_kb:.1f} KB)")
    print("=" * 60)

def cmd_smellatory_sync(args):
    """Register a town territory in TerroritySmellatory's world file.

    Smellatory keeps its files in BepInEx/config/TerroritySmellatory/worlds/<world>.json, next to the BetterWorlds config
    folder. Pass --smellatory-dir if your layout differs.
    """
    world = args.world if args.world else "BetterWorlds"
    bw_common.check_absolute(args.x, args.z, "smellatory-sync --x/--z")
    why = bw_common.outside_world(args.x, args.z, bw_common.resolve_world_size(None, args.world_radius, args.edge_size))
    if why:
        print(f"warning: {why}", file=sys.stderr)
    worlds_dir = bw_common.smellatory_worlds_dir(args.smellatory_dir)
    if worlds_dir is None:
        bw_common.die("could not locate BepInEx/config. Set BETTERWORLDS_CONFIG or pass --smellatory-dir <.../TerroritySmellatory/worlds>.")
    target_file = worlds_dir / f"{world}.json"

    territories = []
    if target_file.is_file():
        data = bw_common.load_json(target_file, "Smellatory world file")  # refuse to clobber a file we cannot read
        territories = data.get("territories", []) if isinstance(data, dict) else []

    territories = [t for t in territories if t.get("name") != args.name]

    flags = ["ShowOnMap", "Sanctuary", "IndestructibleBuildings", "NoMonsterSpawns"]
    if args.stronghold:
        flags = ["ShowOnMap"]

    new_record = {
        # crc32 is stable across runs and platforms (Python's hash() is randomised per process).
        "id": zlib.crc32(args.name.encode("utf-8")) % 10000000 + 100000,
        "name": args.name,
        "shape": "Circle",
        "radius": float(args.radius),
        "x": float(args.x),
        "y": float(args.y),
        "z": float(args.z),
        "flags": flags,
        "enterText": f"Welcome to {args.name}",
        "leaveText": f"Leaving {args.name}"
    }
    territories.append(new_record)
    bw_common.save_json(target_file, {"version": 4, "territories": territories})

    print(f"Registered town territory '{args.name}' in TerroritySmellatory.")
    print(f"   Destination: {target_file}")
    print(f"   Flags: {', '.join(flags)}")


def main():
    parser = argparse.ArgumentParser(description="BetterTowns Management CLI")
    subparsers = parser.add_subparsers(dest="subcommand")

    p_scan = subparsers.add_parser("scan", help="Scan directory for .blueprint and .vbuild files")
    p_scan.add_argument("directory", nargs="?", default=".", help="Path to directory")
    p_scan.set_defaults(func=cmd_scan)

    p_sync = subparsers.add_parser("smellatory-sync", help="Register town in TerroritySmellatory")
    p_sync.add_argument("--name", required=True, help="Town name")
    p_sync.add_argument("--x", type=float, default=0.0, help="World X coordinate")
    p_sync.add_argument("--z", type=float, default=0.0, help="World Z coordinate")
    p_sync.add_argument("--y", type=float, default=0.0, help="Absolute world Y (0 = unknown)")
    p_sync.add_argument("--radius", type=float, default=65.0, help="Town radius")
    p_sync.add_argument("--world", default="BetterWorlds", help="World save name")
    p_sync.add_argument("--smellatory-dir", help="TerroritySmellatory worlds directory (default: next to the BetterWorlds config dir)")
    p_sync.add_argument("--stronghold", action="store_true", help="Register as hostile stronghold")
    bw_common.add_world_args(p_sync)
    p_sync.set_defaults(func=cmd_smellatory_sync)

    args = parser.parse_args()
    if hasattr(args, "func"):
        args.func(args)
    else:
        parser.print_help()

if __name__ == "__main__":
    main()
