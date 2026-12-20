#!/usr/bin/env python3
"""
BetterMountains CLI - validate and evaluate mountain spine files.

mountains.json uses ABSOLUTE Valheim world Y in metres (sea level = 30). The game clamps node peaks to 50-600.
`sample` reproduces MountainSpineEngine.EvaluateRangeElevation without the Perlin crag noise (which cannot be
reproduced outside Unity), so results are exact on the crest/flank profile and approximate by +-jaggedness*0.18.
"""

import argparse
import math
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

PEAK_MIN, PEAK_MAX = 50.0, 600.0
SADDLE_DIP = 0.15
SEA_LEVEL_Y = 30.0


def clamp(v, lo, hi):
    return max(lo, min(hi, v))


def node_xyz(n):
    """Accept the canonical {x,z,height} and (leniently) the legacy studio {x,y,z}."""
    h = n.get("height", n.get("y", 0.0))
    return float(n.get("x", 0.0)), float(n.get("z", 0.0)), float(h or 0.0)


def evaluate_elevation(ranges, wx, wz, base_height=45.0):
    """Absolute terrain Y after all ranges (max of ranges), mirroring the C# engine (no crag noise)."""
    best = base_height
    for r in ranges:
        if not r.get("enabled", True):
            continue
        nodes = r.get("nodes", [])
        if len(nodes) < 2:
            continue
        half_width = max(float(r.get("width", 500.0)) * 0.5, 10.0)
        sharp = clamp(float(r.get("sharpness", 1.2)), 0.5, 3.0)
        for i in range(len(nodes) - 1):
            ax, az, ah = node_xyz(nodes[i])
            bx, bz, bh = node_xyz(nodes[i + 1])
            dx, dz = bx - ax, bz - az
            seg_sq = dx * dx + dz * dz
            if seg_sq < 1.0:
                continue
            t = clamp(((wx - ax) * dx + (wz - az) * dz) / seg_sq, 0.0, 1.0)
            dist = math.hypot(wx - (ax + t * dx), wz - (az + t * dz))
            if dist >= half_width:
                continue
            target = clamp(ah + (bh - ah) * t, PEAK_MIN, PEAK_MAX)
            target *= 1.0 - math.sin(t * math.pi) * SADDLE_DIP
            falloff = math.cos((dist / half_width) * math.pi * 0.5) ** sharp
            if target > base_height:
                elev = min(base_height + (target - base_height) * falloff, target)
                best = max(best, elev)
    return best


def world_warnings(data, size):
    """Nodes outside the world (radius + edge) are legal but pointless; each one is a warning. Beyond the absolute limit it is a problem."""
    out = []
    ranges = data.get("ranges") if isinstance(data, dict) else None
    for ri, r in enumerate(ranges if isinstance(ranges, list) else []):
        for ni, n in enumerate(r.get("nodes", []) if isinstance(r, dict) else []):
            x, z, _ = node_xyz(n)
            why = bw_common.outside_world(x, z, size)
            if why and not why.endswith("possible world (%g m)" % bw_common.ABSOLUTE_LIMIT_M):
                out.append(f"range[{ri}] node[{ni}] {why}")
    return out


def validate(data):
    """Return a list of human-readable problems (empty = fine)."""
    problems = []
    ranges = data.get("ranges") if isinstance(data, dict) else None
    if not isinstance(ranges, list):
        return ["top level must be an object with a 'ranges' array"]
    for ri, r in enumerate(ranges):
        label = f"range[{ri}] '{r.get('name', '?')}'"
        low = {k.lower(): k for k in r}
        if "nodes" in low and low["nodes"] != "nodes":
            problems.append(f"{label}: key '{low['nodes']}' - use lower-case 'nodes'")
        keys_lower = [k.lower() for k in r]
        dup = {k for k in keys_lower if keys_lower.count(k) > 1}
        if dup:
            problems.append(f"{label}: duplicate keys differing only in case ({', '.join(sorted(dup))}); "
                            "the game appends both lists (Newtonsoft)")
        nodes = r.get("nodes", [])
        if len(nodes) < 2:
            problems.append(f"{label}: needs >= 2 nodes (has {len(nodes)})")
        for ni, n in enumerate(nodes):
            nx, nz, h = node_xyz(n)
            if math.hypot(nx, nz) > bw_common.ABSOLUTE_LIMIT_M:
                problems.append(f"{label} node[{ni}]: ({nx:g}, {nz:g}) is beyond {bw_common.ABSOLUTE_LIMIT_M:g} m from the centre (the largest world has a 100000 m radius)")
            if h < PEAK_MIN or h > PEAK_MAX:
                problems.append(f"{label} node[{ni}]: height {h:g} outside {PEAK_MIN:g}-{PEAK_MAX:g} (the game clamps it)")
    return problems


def preset_data():
    return {"ranges": [{
        "name": "Spine of Ymir", "enabled": True, "width": 800.0, "maxHeight": 520.0,
        "sharpness": 1.75, "jaggedness": 0.3,
        "nodes": [{"x": -4000.0, "z": -2000.0, "height": 400.0},
                  {"x": -1500.0, "z": 500.0, "height": 560.0},
                  {"x": 1200.0, "z": 2400.0, "height": 520.0},
                  {"x": 3800.0, "z": 4500.0, "height": 380.0}]}]}


def main():
    ap = argparse.ArgumentParser(description="BetterMountains CLI")
    ap.add_argument("command", choices=["info", "sample", "create-preset", "validate"])
    ap.add_argument("--json", default="mountains.json", help="Path to mountains.json (default ./mountains.json)")
    ap.add_argument("--pos", nargs=2, type=float, metavar=("X", "Z"), help="World coordinate to sample")
    ap.add_argument("--base", type=float, default=45.0, help="Assumed ground Y under the range for `sample` (default 45)")
    ap.add_argument("--output", help="Output path for create-preset")
    ap.add_argument("--force", action="store_true", help="Allow create-preset to overwrite an existing file")
    bw_common.add_world_args(ap)
    args = ap.parse_args()

    if args.command == "create-preset":
        out = args.output or args.json
        bw_common.save_json(out, preset_data(), overwrite=args.force)
        print(f"Created mountain preset at: {out}")
        return

    data = bw_common.load_json(args.json, "mountains file")
    size = bw_common.resolve_world_size(args.json, args.world_radius, args.edge_size)
    if args.command == "info":
        ranges = data.get("ranges", []) if isinstance(data, dict) else []
        print(f"Loaded {len(ranges)} mountain range(s) from {args.json} (heights are absolute world Y, sea = {SEA_LEVEL_Y:g}):")
        for i, r in enumerate(ranges):
            print(f"  [{i + 1}] {r.get('name', 'Unnamed')} | enabled={r.get('enabled', True)} | width {r.get('width')} m | "
                  f"maxHeight {r.get('maxHeight')} m | nodes {len(r.get('nodes', []))}")
        print(f"  World: radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
        for p in validate(data) + world_warnings(data, size):
            print("  WARNING:", p)
    elif args.command == "validate":
        problems = validate(data)
        for p in problems:
            print("-", p)
        for w in world_warnings(data, size):
            print("  warning:", w)
        print("OK" if not problems else f"{len(problems)} problem(s)")
        sys.exit(1 if problems else 0)
    elif args.command == "sample":
        if not args.pos:
            bw_common.die("--pos X Z is required for sample.")
        bw_common.check_absolute(args.pos[0], args.pos[1], "--pos")
        why = bw_common.outside_world(args.pos[0], args.pos[1], size)
        if why:
            print(f"  warning: {why}")
        y = evaluate_elevation(data.get("ranges", []), args.pos[0], args.pos[1], args.base)
        print(f"({args.pos[0]:g}, {args.pos[1]:g}) -> terrain Y {y:.1f} m "
              f"({y - SEA_LEVEL_Y:+.1f} m vs sea level), assuming ground Y {args.base:g}; crag noise not included")


if __name__ == "__main__":
    main()
