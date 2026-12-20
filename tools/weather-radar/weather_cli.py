#!/usr/bin/env python3
"""
BetterWorlds Weather CLI - Atmospheric tools, squall front tracking, and climate presets.
"""

import argparse
import copy
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

DEFAULT_CONFIG = {
    "DynamicSquallsEnabled": True,
    "SquallSpeed": 15.0,
    "StormFrequency": 0.35,
    "StormCellRadius": 2500.0,
    "GlobalWindMultiplier": 1.0,
    "ForcedWindAngle": -1.0,
    "ForcedWindIntensity": -1.0,
    "ForcedWeatherName": "",
    "DeepNorthWeatherMapSync": True,
    # A cell wears the sky of the biome under it / a cell raises the sea like a Devastating Storm.
    "BiomeSkies": True,
    "CellSurge": True,
    # Devastating Storms: a real game event on a real-time schedule at a player in the wild. Names, settings and defaults are
    # Ragnarok's Wrath's (Raven Iron); with Ragnarok's Wrath installed on the server this whole object is ignored.
    "StormEvents": {
        "Mode": "auto",
        "MinIntervalSeconds": 3600.0,
        "MaxIntervalSeconds": 10800.0,
        "DurationSeconds": 300.0,
        "RangeMeters": 96.0,
        "AvoidBaseMeters": 30.0,
        "ForceWeather": False,
        "WetEnvironment": "ThunderStorm",
        "DryEnvironment": "Eikthyr",
        "DryChance": 0.5,
        "Announce": True
    },
    # Seasons: a value BetterOceans reads; read from Ragnarok's Wrath / Seasonality / Seasons (shudnal), else counted from world days.
    "Seasons": {
        "Mode": "auto",
        "LengthDays": 7,
        "Announce": True
    }
}

# The ranges the game clamps these to on load (WeatherConfig.Sanitize), so the CLI can warn about a value that would be changed.
STORM_EVENT_RANGES = {
    "MinIntervalSeconds": (60.0, 86400.0), "MaxIntervalSeconds": (120.0, 172800.0), "DurationSeconds": (30.0, 3600.0),
    "RangeMeters": (32.0, 1024.0), "AvoidBaseMeters": (0.0, 64.0), "DryChance": (0.0, 1.0),
}
STORM_EVENT_MODES = ("auto", "off")
SEASON_MODES = ("auto", "own", "off")
SEASON_NAMES = ("Spring", "Summer", "Fall", "Winter")

# Environment names that exist in the 1.0.x EnvMan list (anything else makes SetForceEnvironment a silent no-op).
REAL_ENVIRONMENTS = [
    "Clear", "Twilight_Clear", "Misty", "DeepForest Mist", "Heath clear", "LightRain", "Rain", "ThunderStorm",
    "SwampRain", "Snow", "SnowStorm", "Twilight_Snow", "Twilight_SnowStorm", "Ashlands_ashrain",
    "Ashlands_ashrain_clear", "Ashlands_CinderRain", "Ashlands_storm", "Ashlands_misty", "Ashlands_meteorshower",
    "Ashlands_SeaStorm", "Mistlands_clear", "Mistlands_rain", "Mistlands_thunder", "Darklands_dark",
    "Eikthyr", "GDKing", "Bonemass", "Moder", "GoblinKing", "Queen", "Fader", "nofogts",
]

PRESETS = {
    "blizzard": {
        "ForcedWeatherName": "SnowStorm",
        "ForcedWindAngle": 350.0,
        "ForcedWindIntensity": 0.95,
        "GlobalWindMultiplier": 1.4
    },
    "hurricane": {
        "ForcedWeatherName": "ThunderStorm",
        "ForcedWindAngle": 225.0,
        "ForcedWindIntensity": 1.0,
        "DynamicSquallsEnabled": True,
        "SquallSpeed": 25.0,
        "StormCellRadius": 4000.0
    },
    "calm-meadows": {
        "ForcedWeatherName": "Clear",
        "ForcedWindAngle": 90.0,
        "ForcedWindIntensity": 0.15,
        "DynamicSquallsEnabled": False
    },
    "ashlands-tempest": {
        "ForcedWeatherName": "Ashlands_CinderRain",
        "ForcedWindAngle": 180.0,
        "ForcedWindIntensity": 0.85
    },
    # Devastating Storms with their own skies and a livelier schedule (a storm every 20 to 60 minutes of play), announced to everyone.
    "storms": {
        "StormEvents": {
            "Mode": "auto",
            "MinIntervalSeconds": 1200.0,
            "MaxIntervalSeconds": 3600.0,
            "DurationSeconds": 420.0,
            "RangeMeters": 160.0,
            "AvoidBaseMeters": 30.0,
            "ForceWeather": True,
            "WetEnvironment": "ThunderStorm",
            "DryEnvironment": "Eikthyr",
            "DryChance": 0.5,
            "Announce": True
        }
    }
}

def cmd_preset(args):
    name = args.name.lower()
    if name not in PRESETS:
        print(f"Unknown preset '{name}'. Choices: {', '.join(PRESETS.keys())}", file=sys.stderr)
        sys.exit(1)

    cfg = copy.deepcopy(DEFAULT_CONFIG)
    cfg.update(copy.deepcopy(PRESETS[name]))
    if cfg["ForcedWeatherName"] and cfg["ForcedWeatherName"] not in REAL_ENVIRONMENTS:
        bw_common.die(f"internal error: preset environment '{cfg['ForcedWeatherName']}' is not a known Valheim environment")

    out_path = args.out or f"weather_{name}.json"
    bw_common.save_json(out_path, cfg, overwrite=args.force)
    print(f"Saved weather preset '{name}' to {out_path}")

def print_storm_events(se):
    """The Devastating Storm settings, with the game's clamps and its mode words spelled out."""
    se = se if isinstance(se, dict) else {}
    d = DEFAULT_CONFIG["StormEvents"]
    mode = str(se.get("Mode", d["Mode"])).strip().lower()
    if mode not in STORM_EVENT_MODES:
        print(f"  WARNING: StormEvents.Mode '{se.get('Mode')}' is not one of {', '.join(STORM_EVENT_MODES)}; the game uses 'auto'.")
        mode = "auto"
    state = "off" if mode == "off" else "on when Ragnarok's Wrath is not installed (it keeps them when it is)"
    print(f"  Devastating Storms: {state}")
    if mode == "off":
        return
    vals = {}
    for key, (lo, hi) in STORM_EVENT_RANGES.items():
        try:
            v = float(se.get(key, d[key]))
        except (TypeError, ValueError):
            v = float("nan")
        if v != v or v < lo or v > hi:
            print(f"  WARNING: StormEvents.{key} = {se.get(key)!r} is outside {lo:g}..{hi:g}; the game clamps it.")
            v = d[key] if v != v else min(hi, max(lo, v))
        vals[key] = v
    print(f"    every {vals['MinIntervalSeconds'] / 60:.0f}-{vals['MaxIntervalSeconds'] / 60:.0f} min of play, lasts {vals['DurationSeconds']:.0f} s, radius {vals['RangeMeters']:.0f} m,"
          f" away from bases {vals['AvoidBaseMeters']:.0f} m, {vals['DryChance'] * 100:.0f}% dry")
    force = bool(se.get("ForceWeather", d["ForceWeather"]))
    if force:
        sky = "forced (wet " + str(se.get("WetEnvironment", d["WetEnvironment"])) + ", dry " + str(se.get("DryEnvironment", d["DryEnvironment"])) + ")"
    else:
        sky = "the world's own weather"
    print(f"    sky: {sky}")
    if force:
        for key in ("WetEnvironment", "DryEnvironment"):
            env = se.get(key, d[key])
            if env and env not in REAL_ENVIRONMENTS:
                print(f"  WARNING: StormEvents.{key} '{env}' is not a known Valheim environment - the game will leave that storm's sky alone.")

def print_seasons(sc):
    sc = sc if isinstance(sc, dict) else {}
    d = DEFAULT_CONFIG["Seasons"]
    mode = str(sc.get("Mode", d["Mode"])).strip().lower()
    if mode not in SEASON_MODES:
        print(f"  WARNING: Seasons.Mode '{sc.get('Mode')}' is not one of {', '.join(SEASON_MODES)}; the game uses 'auto'.")
        mode = "auto"
    length = sc.get("LengthDays", d["LengthDays"])
    try:
        length_i = int(length)
    except (TypeError, ValueError):
        length_i = d["LengthDays"]
    if length_i < 1 or length_i > 120:
        print(f"  WARNING: Seasons.LengthDays = {length!r} is outside 1..120; the game clamps it.")
        length_i = min(120, max(1, length_i))
    where = {"auto": "read from Ragnarok's Wrath / Seasonality / Seasons (shudnal), else counted from world days",
             "own": "counted from world days here (season mods ignored)", "off": "off (always Spring)"}[mode]
    print(f"  Seasons:            {where}" + (f"; {length_i} days each: {' -> '.join(SEASON_NAMES)}" if mode != "off" else ""))

def cmd_info(args):
    data = bw_common.load_json(args.file, "weather file")
    size = bw_common.resolve_world_size(args.file, args.world_radius, args.edge_size)
    print("BetterWeather Configuration:")
    print(f"  World:              radius {size['radius']:g} m + edge {size['edge']:g} m ({size['layout']}; {size['source']})")
    print(f"  Forced Sky:         {data.get('ForcedWeatherName') or 'Natural (Biome Table)'}")
    env = data.get('ForcedWeatherName') or ''
    if env and env not in REAL_ENVIRONMENTS:
        print(f"  WARNING: '{env}' is not a known Valheim environment - the game will ignore it.")
    angle = data.get('ForcedWindAngle', -1)
    print(f"  Forced Wind Angle:  {'Natural' if angle < 0 else f'{angle:.0f}°'}")
    speed = data.get('ForcedWindIntensity', -1)
    print(f"  Forced Wind Speed:  {'Natural' if speed < 0 else f'{speed*100:.0f}%'}")
    print(f"  Dynamic Squalls:    {data.get('DynamicSquallsEnabled', True)}")
    print(f"  Squall Speed:       {data.get('SquallSpeed', 15.0):.1f} m/s")
    print(f"  Front Cell Radius:  {data.get('StormCellRadius', 2500.0):.0f} m")
    print(f"  Biome skies:        {data.get('BiomeSkies', True)}   Cells raise the sea: {data.get('CellSurge', True)}")
    print_storm_events(data.get('StormEvents'))
    print_seasons(data.get('Seasons'))
    # Squalls are positions at world time 0 and wrap around the world; patterns are fixed tracks. Both are checked against the world.
    squalls = data.get('Squalls') or []
    patterns = data.get('WeatherPatterns') or []
    print(f"  Squalls / patterns: {len(squalls)} / {len(patterns)}")
    for si, s in enumerate(squalls):
        why = bw_common.outside_world(s.get('x', 0), s.get('z', 0), size)
        if why:
            print(f"  WARNING: squall[{si}] {why}")
    for pi, pat in enumerate(patterns):
        for pti, pt in enumerate(pat.get('points') or []):
            why = bw_common.outside_world(pt.get('x', 0), pt.get('z', 0), size)
            if why:
                print(f"  WARNING: pattern[{pi}] point[{pti}] {why}")

def main():
    parser = argparse.ArgumentParser(description="BetterWorlds Weather CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_pre = sub.add_parser("preset", help="Create weather preset JSON")
    p_pre.add_argument("name", choices=["blizzard", "hurricane", "calm-meadows", "ashlands-tempest", "storms"], help="Preset name")
    p_pre.add_argument("-o", "--out", help="Output file path")
    p_pre.add_argument("--force", action="store_true", help="Overwrite an existing output file")
    p_pre.set_defaults(func=cmd_preset)

    p_info = sub.add_parser("info", help="Inspect weather.json")
    p_info.add_argument("file", help="Path to weather.json")
    bw_common.add_world_args(p_info)
    p_info.set_defaults(func=cmd_info)

    args = parser.parse_args()
    args.func(args)

if __name__ == "__main__":
    main()
