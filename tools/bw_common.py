"""Shared helpers for the BetterWorlds command-line tools (config-dir resolution, safe JSON IO).

Import from a CLI with:
    sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
    import bw_common
(`python -I` does not put the script directory on sys.path, so the explicit insert is required.)
"""

import json
import math
import os
import pathlib
import sys

TOOLS_DIR = pathlib.Path(__file__).resolve().parent


def _fixed_candidates():
    """The old fixed list: a plain Steam install of the game (last resort when discovery finds nothing)."""
    home = pathlib.Path.home()
    out = []
    if sys.platform == "win32":
        pf86 = os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")
        pf = os.environ.get("ProgramFiles", r"C:\Program Files")
        out += [
            pathlib.Path(pf86, "Steam", "steamapps", "common", "Valheim", "BepInEx", "config", "BetterWorlds"),
            pathlib.Path(pf, "Steam", "steamapps", "common", "Valheim", "BepInEx", "config", "BetterWorlds"),
        ]
    elif sys.platform == "darwin":
        out += [
            home / "Library/Application Support/Steam/steamapps/common/Valheim/BepInEx/config/BetterWorlds",
            home / "Library/Application Support/unity.IronGate.Valheim/BepInEx/config/BetterWorlds",
        ]
    else:
        out += [
            home / ".local/share/Steam/steamapps/common/Valheim/BepInEx/config/BetterWorlds",
            home / ".var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/Valheim/BepInEx/config/BetterWorlds",
        ]
    return out


def discovered_config_dirs():
    """Config dirs of every target the launcher knows (r2modman, Gale, Thunderstore Mod Manager, Steam game, dedicated server and
    custom folders added with `betterworlds.py --add-target`), best first: the launcher's default target, then the rest in its order.
    Same discovery as `betterworlds.py --list-targets` (tools/bw_targets.py), so the CLIs and the launcher agree."""
    try:
        sys.path.insert(0, str(TOOLS_DIR))
        import bw_targets  # noqa: PLC0415
        disc = bw_targets.discover()
    except Exception:  # discovery must never stop a CLI from working
        return []
    finally:
        try:
            sys.path.remove(str(TOOLS_DIR))
        except ValueError:
            pass
    targets = sorted(disc.get("targets", []), key=lambda t: t["id"] != disc.get("defaultId"))
    return [pathlib.Path(t["configDir"]) for t in targets]


def candidate_config_dirs():
    """Every place a BetterWorlds config directory may live, in priority order:
    $BETTERWORLDS_CONFIG, then the launcher's discovered targets, then plain Steam game folders."""
    env = os.environ.get("BETTERWORLDS_CONFIG")
    out = []
    if env:
        out.append(pathlib.Path(env).expanduser())
    out += discovered_config_dirs()
    out += _fixed_candidates()
    return out


def find_config_dir():
    """First existing BetterWorlds config dir, or None. Never creates anything."""
    for c in candidate_config_dirs():
        if c.is_dir():
            return c
    return None


def resolve_target(explicit, file_name):
    """Where a CLI should read/write `file_name`.

    explicit  - path given with --config (file, or a directory that gets file_name appended), or None.
    Returns (path, source_description). Falls back to ./file_name in the current directory, never into the
    repository's shipped sample files.
    """
    if explicit:
        p = pathlib.Path(explicit).expanduser()
        if p.is_dir() or str(explicit).endswith(("/", "\\")):
            p = p / file_name
        return p, "--config"
    d = find_config_dir()
    if d is not None:
        return d / file_name, "game config dir"
    return pathlib.Path.cwd() / file_name, "current directory (no BetterWorlds config dir found; use --config or BETTERWORLDS_CONFIG)"


def smellatory_worlds_dir(explicit=None):
    """TerroritySmellatory keeps its worlds next to BetterWorlds' config folder (BepInEx/config/...)."""
    if explicit:
        return pathlib.Path(explicit).expanduser()
    d = find_config_dir()
    if d is not None:
        return d.parent / "TerroritySmellatory" / "worlds"
    return None


def load_json(path, what="file"):
    """Read JSON, exiting with a friendly one-line message instead of a traceback."""
    p = pathlib.Path(path)
    if not p.is_file():
        die(f"{what} not found: {p}")
    try:
        with open(p, "r", encoding="utf-8-sig") as f:
            return json.load(f)
    except json.JSONDecodeError as e:
        die(f"{p} is not valid JSON ({e.msg} at line {e.lineno}, column {e.colno}).")
    except OSError as e:
        die(f"cannot read {p}: {e}")


def save_json(path, data, overwrite=True):
    """Atomic JSON write (temp file + replace). Creates parent dirs. Returns the path."""
    p = pathlib.Path(path)
    if p.exists() and not overwrite:
        die(f"{p} already exists; pass --force to overwrite it.")
    try:
        p.parent.mkdir(parents=True, exist_ok=True)
        tmp = p.with_name(p.name + ".tmp")
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)
        os.replace(tmp, p)
    except OSError as e:
        die(f"cannot write {p}: {e}")
    return p


def die(msg, code=1):
    print(f"Error: {msg}", file=sys.stderr)
    sys.exit(code)


# ------------------------------------------------------------------------------------------------------------------------------
#  World size (contract A3.1). world.json = {"WorldRadius", "EdgeSize", "Layout"} sits next to the other config files and is fixed when a
#  world is created. The CLIs use it to judge coordinates; they never impose Valheim's old 10 / 10.5 km limit.
# ------------------------------------------------------------------------------------------------------------------------------

VANILLA_RADIUS = 10000.0
VANILLA_EDGE = 500.0
RADIUS_RANGE = (2000.0, 100000.0)
EDGE_RANGE = (50.0, 2000.0)
# Sane absolute limit for any coordinate a file may carry: the largest world.json allows (100 km radius + the 2000 m maximum edge).
ABSOLUTE_LIMIT_M = 102000.0
WORLD_FILE = "world.json"


def _finite(v):
    return isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v)


def clamp_world_size(radius, edge):
    """Clamp like the game does (A3.1): radius 2000..100000, edge 50..2000, non-finite -> the default. Returns (radius, edge, notes)."""
    notes = []
    if not _finite(radius):
        radius = VANILLA_RADIUS
        notes.append("WorldRadius is not a finite number; using 10000")
    elif not RADIUS_RANGE[0] <= radius <= RADIUS_RANGE[1]:
        clamped = min(max(float(radius), RADIUS_RANGE[0]), RADIUS_RANGE[1])
        notes.append(f"WorldRadius {radius:g} is outside {RADIUS_RANGE[0]:g}..{RADIUS_RANGE[1]:g}; using {clamped:g}")
        radius = clamped
    if not _finite(edge):
        edge = VANILLA_EDGE
        notes.append("EdgeSize is not a finite number; using 500")
    elif not EDGE_RANGE[0] <= edge <= EDGE_RANGE[1]:
        clamped = min(max(float(edge), EDGE_RANGE[0]), EDGE_RANGE[1])
        notes.append(f"EdgeSize {edge:g} is outside {EDGE_RANGE[0]:g}..{EDGE_RANGE[1]:g}; using {clamped:g}")
        edge = clamped
    return float(radius), float(edge), notes


def world_size(radius=None, edge=None, layout="scaled", source="default"):
    """A world-size record: radius, edge, total (= radius + edge), layout, ratio (layout ratio = radius / 10000 when scaled), source."""
    r, e, notes = clamp_world_size(VANILLA_RADIUS if radius is None else radius, VANILLA_EDGE if edge is None else edge)
    layout = layout.lower() if isinstance(layout, str) and layout.lower() in ("scaled", "vanilla") else "scaled"
    return {"radius": r, "edge": e, "total": r + e, "layout": layout, "ratio": (r / VANILLA_RADIUS) if layout == "scaled" else 1.0,
            "source": source, "notes": notes}


def read_world_json(path):
    """Read a world.json. Returns a world_size record, or None when the file is missing or unreadable (= vanilla size)."""
    p = pathlib.Path(path)
    try:
        with open(p, "r", encoding="utf-8-sig") as f:
            data = json.load(f)
    except (OSError, ValueError):
        return None
    if not isinstance(data, dict):
        return None
    return world_size(data.get("WorldRadius", VANILLA_RADIUS), data.get("EdgeSize", VANILLA_EDGE), data.get("Layout", "scaled"), source=str(p))


def resolve_world_size(near=None, radius=None, edge=None):
    """The world size a CLI should judge coordinates against.

    radius / edge  explicit --world-radius / --edge-size (win over everything).
    near           a file or folder: world.json is looked for beside it, then in the detected game config folder.
    Falls back to Valheim's 10000 / 500."""
    base = None
    if near:
        n = pathlib.Path(near).expanduser()
        cand = (n if n.is_dir() else n.parent) / WORLD_FILE
        base = read_world_json(cand)
    if base is None:
        d = find_config_dir()
        if d is not None:
            base = read_world_json(d / WORLD_FILE)
    if base is None:
        base = world_size()
    if radius is not None or edge is not None:
        base = world_size(base["radius"] if radius is None else radius, base["edge"] if edge is None else edge, base["layout"],
                          source="--world-radius/--edge-size")
    return base


def add_world_args(parser):
    """--world-radius / --edge-size for CLIs that judge coordinates (default: world.json beside the file, else 10000 / 500)."""
    parser.add_argument("--world-radius", type=float, metavar="M",
                        help="World radius in metres (2000-100000). Default: world.json next to the file or in the game config folder, else 10000")
    parser.add_argument("--edge-size", type=float, metavar="M",
                        help="Edge size in metres (50-2000). Default: world.json, else 500")


def outside_world(x, z, size):
    """None when (x, z) is inside the world, else a short reason. A point beyond the absolute limit is always 'impossible'."""
    try:
        d = math.hypot(float(x), float(z))
    except (TypeError, ValueError):
        return "is not a number"
    if not math.isfinite(d) or d > ABSOLUTE_LIMIT_M:
        return f"({x:g}, {z:g}) is beyond the largest possible world ({ABSOLUTE_LIMIT_M:g} m)"
    if d > size["total"]:
        return f"({x:g}, {z:g}) is {d:.0f} m from the centre, outside this world (radius {size['radius']:g} m + edge {size['edge']:g} m)"
    return None


def check_absolute(x, z, what):
    """die() when a coordinate is beyond the sane absolute limit (102000 m from the centre)."""
    try:
        d = math.hypot(float(x), float(z))
    except (TypeError, ValueError):
        die(f"{what}: coordinates must be numbers")
    if not math.isfinite(d) or d > ABSOLUTE_LIMIT_M:
        die(f"{what}: ({x:g}, {z:g}) is beyond {ABSOLUTE_LIMIT_M:g} m from the centre; the largest world has a 100000 m radius plus up to a 2000 m edge")
