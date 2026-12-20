#!/usr/bin/env python3
"""
BetterWorlds Ocean CLI - Command line tool for Undertow currents, tides, and polar ocean profiles.
"""

import argparse
import math
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

DEFAULT_CONFIG = {
    "CurrentsEnabled": True,
    "MaxCurrentSpeed": 1.25,
    "TidePeriodSeconds": 1200.0,
    "TideAmplitude": 0.35,
    "CoastalStrength": 0.65,
    "SwimmerDriftFactor": 0.25,
    "ShipDriftFactor": 0.85,
    "VisualDriftLines": True,
    "WeatherCurrentsEnabled": True,     # season and storms change the currents (needs BetterWeather)
    "StormSurgeMultiplier": 1.6,        # 1..4 (1 = off)
    "RemoveAshlands": False,
    "RemoveDeepNorth": False,
    "FlotsamEnabled": True,
    "FlotsamDensity": 0.5,
    "AshlandsWaterEnabled": True,
    "BoilingDamageSwimmers": True,
    "BoilingDamageShips": True,
    "BoilingOceanDistanceOffset": 0.0,
    "DeepNorthPolarEnabled": True,
    "DeepNorthWaveCalmFactor": 0.85,
    "DeepNorthPackIceEnabled": True,
    "DeepNorthIceDensity": 0.60,
    "DeepNorthIceDriftSpeed": 0.20,
    "DeepNorthIceHullDamage": True,
    "DeepNorthIceDamageMultiplier": 1.5,
    "DeepNorthHypothermiaEnabled": True,
    "DeepNorthHypothermiaRate": 2.0
}

PRESETS = {
    "arctic-calm": {
        "DeepNorthPolarEnabled": True,
        "DeepNorthWaveCalmFactor": 0.95,
        "DeepNorthPackIceEnabled": True,
        "DeepNorthIceDensity": 0.85,
        "DeepNorthIceDriftSpeed": 0.10,
        "DeepNorthHypothermiaRate": 2.5,
        "MaxCurrentSpeed": 0.9
    },
    "arctic-storm": {
        "DeepNorthPolarEnabled": True,
        "DeepNorthWaveCalmFactor": 0.0,  # Full raging polar storm waves
        "DeepNorthPackIceEnabled": True,
        "DeepNorthIceDensity": 0.40,
        "DeepNorthIceDriftSpeed": 0.45,
        "DeepNorthIceHullDamage": True,
        "DeepNorthIceDamageMultiplier": 2.2,
        "MaxCurrentSpeed": 2.2
    },
    "maelstrom": {
        "CurrentsEnabled": True,
        "MaxCurrentSpeed": 2.5,
        "TidePeriodSeconds": 600.0,
        "TideAmplitude": 0.6,
        "CoastalStrength": 1.2,
        "ShipDriftFactor": 1.2
    }
}

U32 = 0xFFFFFFFF
SEASON_MAGNITUDE = [0.95, 0.8, 1.1, 1.25]
WAVES = [(1, 6000.0, 1.0), (2, 3500.0, 0.6), (3, 1800.0, 0.35)]  # (index, wavelength, weight) as in CurrentField.cs


def hash01(seed, salt):
    """Port of CurrentField.Hash01 (uint arithmetic)."""
    h = ((seed & U32) * 2654435761 & U32) ^ ((salt & U32) * 2246822519 & U32)
    h ^= h >> 15
    h = (h * 2246822519) & U32
    h ^= h >> 13
    h = (h * 3266489917) & U32
    h ^= h >> 16
    return (h & 0xFFFFFF) / float(0x1000000)


def evaluate_stream(x, z, max_speed, seed=0, season=0):
    """Open-ocean stream term of CurrentField.Evaluate (seeded wave sum x season magnitude, clamped to MaxSpeed).

    Does NOT include tide, shoreline steering, races or the shallow fade - those need the terrain.
    """
    rotation = math.radians(15.0 * (season % 4))
    u = v = 0.0
    for index, wavelength, weight in WAVES:
        angle = hash01(seed, index * 7919) * 2.0 * math.pi + rotation
        phase = hash01(seed, index * 104729) * 2.0 * math.pi
        dx, dz = math.cos(angle), math.sin(angle)
        arg = (2.0 * math.pi / wavelength) * (x * dx + z * dz) + phase
        c = math.cos(arg)
        u += weight * dz * c
        v += -weight * dx * c
    norm = sum(w for _, _, w in WAVES)
    mag = SEASON_MAGNITUDE[season % 4]
    u = u / norm * mag
    v = v / norm * mag
    speed = math.hypot(u, v)
    if speed > max_speed > 0:
        u, v, speed = u * max_speed / speed, v * max_speed / speed, max_speed
    return u, v, speed


def cmd_sample(args):
    bw_common.check_absolute(args.x, args.z, "-x/-z")
    size = bw_common.resolve_world_size(None, args.world_radius, args.edge_size)
    u, v, speed = evaluate_stream(args.x, args.z, args.max_speed, args.seed, args.season)
    term = "Slack" if speed < 0.144 else "Drift"
    print(f"Open-ocean stream at ({args.x:.1f}, {args.z:.1f}), seed {args.seed}, season {args.season}:")
    print(f"  Velocity:   U={u:.3f} m/s, V={v:.3f} m/s")
    print(f"  Speed:      {speed:.3f} m/s ({term})")
    print("  Note: tide, coastal steering, races and shallow fade depend on terrain and are not included.")
    why = bw_common.outside_world(args.x, args.z, size)
    if why:
        print(f"  Warning: {why}")
    # Valheim's poles start 4000 m from the centre; a "scaled" layout moves them with the world (radius / 10000).
    polar = 4000.0 * size["ratio"]
    if args.z > polar:
        print(f"  Polar Zone: Deep North side (Z={args.z:.0f} m, the pole starts at {polar:.0f} m in a {size['radius']:g} m world)")
    elif args.z < -polar:
        print(f"  Ashlands:   Ashlands side (Z={args.z:.0f} m, the pole starts at -{polar:.0f} m in a {size['radius']:g} m world)")


def cmd_preset(args):
    name = args.name.lower()
    cfg = dict(DEFAULT_CONFIG)
    cfg.update(PRESETS[name])
    if args.remove_ashlands:
        cfg["RemoveAshlands"] = True
    if args.remove_deepnorth:
        cfg["RemoveDeepNorth"] = True
    out_path = args.out or f"oceans_{name}.json"
    bw_common.save_json(out_path, cfg, overwrite=args.force)
    print(f"Saved preset '{name}' to {out_path}")


def cmd_info(args):
    data = bw_common.load_json(args.file, "oceans file")
    size = bw_common.resolve_world_size(args.file, args.world_radius, args.edge_size)

    def g(key, default):
        v = data.get(key, default)
        return default if v is None else v
    print("BetterOceans Configuration:")
    print(f"  World:                radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
    print(f"  Currents Enabled:     {g('CurrentsEnabled', True)}")
    print(f"  Max Current Speed:    {g('MaxCurrentSpeed', 1.25)} m/s")
    print(f"  Weather Currents:     {g('WeatherCurrentsEnabled', True)}   (storm surge up to {g('StormSurgeMultiplier', 1.6)}x; needs BetterWeather)")
    print(f"  Tide Period:          {float(g('TidePeriodSeconds', 1200)) / 60:.1f} mins")
    print(f"  Ashlands Water:       {g('AshlandsWaterEnabled', True)}   (hazard on/off; swimmers={g('BoilingDamageSwimmers', True)}, ships={g('BoilingDamageShips', True)})")
    print(f"  RemoveAshlands:       {g('RemoveAshlands', False)}   (world-creation setting, baked on first load)")
    print(f"  Deep North Polar Sea: {g('DeepNorthPolarEnabled', True)}")
    print(f"  RemoveDeepNorth:      {g('RemoveDeepNorth', False)}   (world-creation setting, baked on first load)")
    print(f"  Flotsam:              {g('FlotsamEnabled', True)}   (preview only; the game does not spawn flotsam)")
    print(f"  Boiling edge offset:  {g('BoilingOceanDistanceOffset', 0)} m   (preview only)")
    print(f"  Polar Wave Calmness:  {float(g('DeepNorthWaveCalmFactor', 0.85)) * 100:.0f}%  (ignored by the game; waves are GPU-computed)")
    print(f"  Pack Ice Density:     {float(g('DeepNorthIceDensity', 0.60)) * 100:.0f}%")
    print(f"  Ice Drift Speed:      {g('DeepNorthIceDriftSpeed', 0.20)}x")
    streams = data.get('CurrentStreams') or []
    print(f"  Authored streams:     {len(streams)}")
    for si, s in enumerate(streams):
        for pi, pt in enumerate(s.get('points') or []):
            why = bw_common.outside_world(pt.get('x', 0), pt.get('z', 0), size)
            if why:
                print(f"  WARNING: stream[{si}] point[{pi}] {why}")


def main():
    parser = argparse.ArgumentParser(description="BetterWorlds Ocean CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_sample = sub.add_parser("sample", help="Sample current vectors at coordinates")
    p_sample.add_argument("-x", type=float, default=0.0, help="World X (meters)")
    p_sample.add_argument("-z", type=float, default=0.0, help="World Z (meters)")
    p_sample.add_argument("--max-speed", type=float, default=1.25, help="Current ceiling speed")
    p_sample.add_argument("--seed", type=int, default=0, help="World stream seed (the game derives it from the world)")
    p_sample.add_argument("--season", type=int, default=0, help="Season index 0-3")
    bw_common.add_world_args(p_sample)
    p_sample.set_defaults(func=cmd_sample)

    p_pre = sub.add_parser("preset", help="Create an ocean preset JSON")
    p_pre.add_argument("name", choices=["arctic-calm", "arctic-storm", "maelstrom"], help="Preset name")
    p_pre.add_argument("-o", "--out", help="Output file path")
    p_pre.add_argument("--remove-ashlands", action="store_true", help="Set RemoveAshlands=true (baked into a world when it first loads)")
    p_pre.add_argument("--remove-deepnorth", action="store_true", help="Set RemoveDeepNorth=true (baked into a world when it first loads)")
    p_pre.add_argument("--force", action="store_true", help="Overwrite an existing output file")
    p_pre.set_defaults(func=cmd_preset)

    p_info = sub.add_parser("info", help="Inspect ocean JSON settings")
    p_info.add_argument("file", help="Path to oceans.json")
    bw_common.add_world_args(p_info)
    p_info.set_defaults(func=cmd_info)

    args = parser.parse_args()
    args.func(args)

if __name__ == "__main__":
    main()
