"""BetterWorlds "Send to Game": find the places a world can be installed into, and install files there safely.

Used by betterworlds.py (HTTP API + CLI). No third-party packages. Nothing here talks HTTP.

A *target* is one BepInEx tree that has (or will get) BepInEx/config/BetterWorlds:
  r2modman profile, Gale profile, Thunderstore Mod Manager profile, a Steam Valheim folder, a Valheim dedicated server
  folder, or a folder the user added by hand ("custom").
Inside a target, `dest` selects where files go:
  "templates"      BepInEx/config/BetterWorlds/                 (used for every NEW world)
  "world:<key>"    BepInEx/config/BetterWorlds/worlds/<key>/    (one existing world's own profile)
"""

import base64
import hashlib
import json
import os
import pathlib
import re
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
from datetime import datetime, timezone

LAUNCHER_VERSION = "0.11.5"
MARKER_NAME = "bw_world.json"
BACKUP_DIR = "_backup"
BACKUPS_KEPT = 10

# Canonical file names (contract section 3) plus oceans_worldgen.json. kind: json | text | binary.
ALLOWED_FILES = {
    "lands.json": "json",
    "heightmap.cfg": "text",
    "heightmap.png": "binary",
    "terrain_delta.png": "binary",
    "biomemap.png": "binary",
    "mountains.json": "json",
    "lakes.json": "json",
    "oceans.json": "json",
    "oceans_worldgen.json": "json",
    "weather.json": "json",
    "routes.json": "json",
    "towns.json": "json",
    "better_locations_config.json": "json",
    "vegetation.json": "json",
    "better_spawns_config.json": "json",
    "world_layers.json": "json",
    "betterdungeons.json": "json",   # BetterDungeons' table (synced, not worldgen)
    "world.json": "json",
    # Roads, rivers, alt biomes, the BC-style map layers and the Tarn clear mask (REQUESTS: Roads, Water, Web core, Maps, Director).
    "roads.json": "json",
    "rivers.json": "json",
    "altbiomes.json": "json",
    "altbiomemap.png": "binary",
    "altbiomemap.txt": "text",
    "heightmap-fine.png": "binary",
    "forestmap.png": "binary",
    "locationmap.png": "binary",
    "locationmap.txt": "text",            # locationmap.* are server-only files: a client never has them
    "heatmap.png": "binary",
    "coldmap.png": "binary",              # 0.11.2: the Deep North's twin of heatmap.png (Coldmap Scale in heightmap.cfg)
    "lavamap.png": "binary",              # 0.11.2: where the Ashlands ground is lava (white)
    "roughmap.png": "binary",             # 0.11.2: Better Continents' Roughmap File (white = the biome's own rough ground; only with Heightmap Override All off)
    "biomemap_names.json": "json",        # 0.11.2: the Expand World Data biomes biomemap.png paints, by colour and name
    "spawnmap.png": "binary",             # 0.11.2: Better Continents' spawn map (a colour per area) and its legend; worlds created by 0.11.2 or later
    "spawnmap.txt": "text",
    "vegetationmap.png": "binary",        # 0.11.2: Better Continents' vegetation map and its legend (host only)
    "vegetationmap.txt": "text",
    "no_spawns_mask.png": "binary",       # 0.11.2: Better Continents' location exclusion mask (grey; above 0.01 = no location)
    "nospawns.png": "binary",             # its name in a Better Continents map folder: read by Load from Game; the Studio writes no_spawns_mask.png
    "paintmap.png": "binary",             # 0.11.2: Better Continents' paint map (the ground mask colours) and its legend
    "paintmap.txt": "text",
    "mossmap.png": "binary",              # 0.11.2: Better Continents' moss map (grey; the Mistlands ground cover)
    "terrainmap.png": "binary",           # 0.11.2: Better Continents' terrain map (ground textures by name) and its legend
    "terrainmap.txt": "text",
    "noisestack.json": "json",            # 0.11.2: Better Continents' noise stack (agent N): shapes the base height, the whole world without a heightmap.png
    "maps_worldgen.json": "json",         # 0.11.2: the rules a world was created with; written once by the game, read-only here
    "clearmask.clear": "binary",          # BINARY, never JSON: ASCII TARNCLR1, int32 n, float32 extent, n x n bits
    "placements.bcp": "binary",           # a bake layer, NOT a worldgen file: changeable on a live world (`bw_bake load` applies it)
}
WORLD_ONLY_FILES = {"world_layers.json"}
# Files Load from Game reads but Send to Game never writes: the game writes them once, when a world is created, and they must not change under it.
READ_ONLY_FILES = {"maps_worldgen.json"}
READ_ONLY_REFUSAL = "is written by the game when a world is created and is never installed"
# world.json = the world's size ({"WorldRadius", "EdgeSize", "Layout"}). It is fixed when a world is created, so it only ever goes into the
# global templates; a world that exists already keeps the size it was created with.
TEMPLATES_ONLY_FILES = {"world.json"}
WORLD_JSON_REFUSAL = "a world's size is fixed when it is created; world.json only goes into the templates"
WORLD_RADIUS_RANGE = (2000.0, 100000.0)     # contract A3.1 clamps
EDGE_SIZE_RANGE = (50.0, 2000.0)
WORLD_LAYOUTS = ("scaled", "vanilla")
# Files that shape terrain / the world's look at generation time: locked once a world is loaded.
# Not in this set on purpose: placements.bcp (a layer, changeable on a live world). None of these except world.json is templates-only: the
# game itself refuses a worldgen file for a world that is not in design mode, and the install answer says so.
WORLDGEN_FILES = {"lands.json", "heightmap.png", "terrain_delta.png", "heightmap.cfg", "biomemap.png", "mountains.json", "oceans_worldgen.json",
                  "world.json", "roads.json", "rivers.json", "altbiomes.json", "altbiomemap.png", "altbiomemap.txt", "heightmap-fine.png",
                  "forestmap.png", "locationmap.png", "locationmap.txt", "heatmap.png", "clearmask.clear",
                  "coldmap.png", "lavamap.png", "biomemap_names.json", "roughmap.png"}
WORLDGEN_FILES |= {"spawnmap.png", "spawnmap.txt", "vegetationmap.png", "vegetationmap.txt", "no_spawns_mask.png", "nospawns.png", "paintmap.png", "paintmap.txt", "mossmap.png", "terrainmap.png", "terrainmap.txt"}
WORLDGEN_FILES |= {"noisestack.json"}
# Files GET /api/world does not return: a bake layer can be 256 MiB, which Load from Game (one JSON answer) cannot hold. It is install-only.
READ_SKIP_FILES = {"placements.bcp"}
BCP_MAGIC = b"BCPL"
BCP_SIZE_RANGE = (36, 268435456)         # the Director's blob ceiling (256 MiB)
CLEARMASK_MAGIC = b"TARNCLR1"
STALE_FINE = ("heightmap.png", "heightmap-fine.png")   # a fine file belongs to ONE heightmap (BC10): a new heightmap drops the old fine file
# 0.11.2: roughmap.png belongs to the heightmap.png + heightmap.cfg it was painted for (the Studio sends it with them whenever the design has roughness). A new
# heightmap.png + heightmap.cfg without one drops the old roughmap: left behind it would keep the game's terrain smooth where it is black (Override All off).
STALE_ROUGH = ("heightmap.png", "heightmap.cfg", "roughmap.png")
# 0.11.2 (agent I): the same rule for the heat, cold and lava maps the Studio sends with a complete design (heightmap.png + heightmap.cfg): left behind, an old one would
# keep its Ashlands, Deep North or lava where the new design has none.
STALE_WITH_DESIGN = ("roughmap.png", "heatmap.png", "coldmap.png", "lavamap.png", "noisestack.json")
# 0.11.2 (agent N): a noise-only design ("the whole world" from noisestack.json + heightmap.cfg, no heightmap.png) is a complete design too; left behind, an old
# heightmap or biome map would shape it (the noise goes on top of a heightmap), so it drops these when it does not send them.
STALE_NOISE_ONLY = ("noisestack.json", "heightmap.cfg", ("heightmap.png", "heightmap-fine.png", "biomemap.png", "biomemap_names.json"))
# and biomemap_names.json names colours of ONE biomemap.png: a new biome map without its own drops it (its colours would read as Expand World Data biomes).
STALE_NAMES = ("biomemap.png", "biomemap_names.json")
# 0.11.2 (agent W): Better Continents' other maps, which the Studio reads back with Load from Game and sends with a complete design whenever the project has them:
# (picture, its legend or None). A complete design without the picture drops the old picture and its legend; a picture sent without its legend drops the old
# legend (the Studio sends a legend whenever the project has one: without it the picture means "no legend file"). The mask's other name, nospawns.png, goes
# with any complete design (the Studio writes no_spawns_mask.png; the game prefers it, and a left-over nospawns.png would return once it is gone).
STALE_BC_MAPS = (("spawnmap.png", "spawnmap.txt"), ("vegetationmap.png", "vegetationmap.txt"), ("no_spawns_mask.png", None), ("paintmap.png", "paintmap.txt"),
                 ("mossmap.png", None), ("terrainmap.png", "terrainmap.txt"), ("forestmap.png", None))
STALE_MASK_ALIAS = "nospawns.png"


def stale_files(payload_names, present):
    """The files an install of `payload_names` makes stale in a folder whose files `present(name)` says are there (pure): heightmap-fine.png beside a new
    heightmap.png without one; roughmap / heat / cold / lava maps beside a new heightmap.png + heightmap.cfg without them; Better Continents' spawn,
    vegetation, paint, moss, terrain and forest maps and the exclusion mask (with their legends) the same way; biomemap_names.json beside a new
    biomemap.png without one. A noise-only design (noisestack.json + heightmap.cfg, no heightmap.png) is complete too, and drops an old heightmap.png,
    heightmap-fine.png, biomemap.png and biomemap_names.json it does not send; a heightmap design without a noise stack drops the old noisestack.json."""
    names = set(payload_names)
    stale = []
    if STALE_FINE[0] in names and STALE_FINE[1] not in names and present(STALE_FINE[1]):
        stale.append(STALE_FINE[1])
    noise_only = STALE_NOISE_ONLY[0] in names and STALE_NOISE_ONLY[1] in names and "heightmap.png" not in names
    if noise_only:
        stale.extend(m for m in STALE_NOISE_ONLY[2] if m not in names and present(m))
    if (STALE_ROUGH[0] in names or noise_only) and STALE_ROUGH[1] in names:
        stale.extend(m for m in STALE_WITH_DESIGN if m not in names and present(m) and m not in stale)
        for picture, legend in STALE_BC_MAPS:
            if picture not in names and present(picture):
                stale.append(picture)
            if legend and legend not in names and present(legend):
                stale.append(legend)
        if STALE_MASK_ALIAS not in names and present(STALE_MASK_ALIAS):
            stale.append(STALE_MASK_ALIAS)
    if STALE_NAMES[0] in names and STALE_NAMES[1] not in names and present(STALE_NAMES[1]):
        stale.append(STALE_NAMES[1])
    return list(dict.fromkeys(stale))       # once each (a noise-only design with its own biome map names biomemap_names.json by two rules)

KIND_ORDER = ["r2modman", "gale", "thunderstore", "game", "server", "custom"]
PROFILE_ENV = "BETTERWORLDS_PROFILE"     # the BepInEx tree the launcher runs from (set by betterworlds.py), see Env.here
_KEY_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._ -]{0,127}$")
_BACKUP_RE = re.compile(r"^\d{8}-\d{6}-\d{6}$")
_INSTALL_LOCK = threading.RLock()


class TargetError(Exception):
    """A request problem. `status` is the HTTP status the API answers with."""

    def __init__(self, message, status=400):
        super().__init__(message)
        self.status = status


# --------------------------------------------------------------------------- environment

class Env:
    """Platform facts. Tests build one with a fake home / platform to check every OS layout."""

    def __init__(self, plat=None, home=None, environ=None, live=None, here=None):
        self.plat = plat or sys.platform
        self.home = pathlib.Path(home) if home else pathlib.Path.home()
        self.environ = dict(os.environ if environ is None else environ)
        # live = may look at the real machine (running processes, registry). False for fake layouts.
        self.live = (plat is None and home is None) if live is None else live
        # here = the BepInEx tree this launcher is installed in (a mod manager puts the Studio in <profile>/BepInEx/plugins/<package>/Studio/),
        # or None for a dev checkout. betterworlds.py passes it through $BETTERWORLDS_PROFILE; that target is offered as the default.
        h = here if here is not None else self.environ.get(PROFILE_ENV)
        self.here = pathlib.Path(h) if h else None

    @property
    def is_win(self):
        return self.plat.startswith("win")

    @property
    def is_mac(self):
        return self.plat == "darwin"

    def appdata(self):
        v = self.environ.get("APPDATA")
        return pathlib.Path(v) if v else self.home / "AppData" / "Roaming"

    def config_home(self):
        """Where per-user app config lives: %APPDATA%, ~/Library/Application Support, $XDG_CONFIG_HOME or ~/.config."""
        if self.is_win:
            return self.appdata()
        if self.is_mac:
            return self.home / "Library" / "Application Support"
        v = self.environ.get("XDG_CONFIG_HOME")
        return pathlib.Path(v) if v else self.home / ".config"

    def data_home(self):
        if self.is_win:
            return self.appdata()
        if self.is_mac:
            return self.home / "Library" / "Application Support"
        v = self.environ.get("XDG_DATA_HOME")
        return pathlib.Path(v) if v else self.home / ".local" / "share"


def settings_path(env=None):
    env = env or Env()
    override = env.environ.get("BETTERWORLDS_LAUNCHER_SETTINGS")
    if override:
        return pathlib.Path(override)
    return env.config_home() / "BetterWorlds" / "launcher.json"


def load_settings(env=None):
    p = settings_path(env)
    try:
        data = json.loads(p.read_text(encoding="utf-8-sig"))
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def save_settings(data, env=None):
    p = settings_path(env)
    p.parent.mkdir(parents=True, exist_ok=True)
    tmp = p.with_name(p.name + ".tmp")
    tmp.write_text(json.dumps(data, indent=2), encoding="utf-8")
    os.replace(tmp, p)


# --------------------------------------------------------------------------- discovery helpers

def _is_dir(p):
    try:
        return pathlib.Path(p).is_dir()
    except OSError:
        return False


def _subdirs(p):
    try:
        return sorted((c for c in pathlib.Path(p).iterdir() if c.is_dir() and not c.name.startswith(".")),
                      key=lambda c: c.name.lower())
    except OSError:
        return []


def _norm(p):
    return os.path.normcase(os.path.normpath(str(p)))


def make_id(kind, root):
    return kind + "-" + hashlib.sha1(_norm(root).encode("utf-8", "replace")).hexdigest()[:10]


def _config_dir(root):
    return pathlib.Path(root) / "BepInEx" / "config" / "BetterWorlds"


def _read_vdf_libraries(vdf):
    """Library paths named in a Steam libraryfolders.vdf."""
    out = []
    try:
        text = pathlib.Path(vdf).read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return out
    for m in re.finditer(r'"path"\s+"((?:[^"\\]|\\.)*)"', text):
        out.append(m.group(1).replace("\\\\", "\\"))
    return out


def steam_roots(env):
    """Steam installation folders (the ones that contain steamapps/)."""
    h = env.home
    c = []
    if env.is_win:
        for k in ("ProgramFiles(x86)", "ProgramFiles"):
            v = env.environ.get(k)
            if v:
                c.append(pathlib.Path(v, "Steam"))
        c += [pathlib.Path(r"C:\Program Files (x86)\Steam"), pathlib.Path(r"C:\Program Files\Steam")]
        if env.live:
            try:
                import winreg  # noqa: PLC0415
                for hive, sub, val in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
                                       (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")):
                    try:
                        with winreg.OpenKey(hive, sub) as key:
                            c.append(pathlib.Path(winreg.QueryValueEx(key, val)[0]))
                    except OSError:
                        pass
            except ImportError:
                pass
    elif env.is_mac:
        c.append(h / "Library" / "Application Support" / "Steam")
    else:
        c += [env.data_home() / "Steam", h / ".local" / "share" / "Steam", h / ".steam" / "steam", h / ".steam" / "root",
              h / ".var" / "app" / "com.valvesoftware.Steam" / ".local" / "share" / "Steam",
              h / ".var" / "app" / "com.valvesoftware.Steam" / "data" / "Steam",
              h / "snap" / "steam" / "common" / ".local" / "share" / "Steam"]
    seen, out = set(), []
    for p in c:
        if _is_dir(p / "steamapps") or _is_dir(p / "config"):
            key = _norm(os.path.realpath(p))
            if key not in seen:
                seen.add(key)
                out.append(p)
    return out


def steam_libraries(env):
    libs, seen = [], set()

    def add(p):
        p = pathlib.Path(p)
        if not _is_dir(p / "steamapps"):
            return
        key = _norm(os.path.realpath(p))
        if key not in seen:
            seen.add(key)
            libs.append(p)

    for root in steam_roots(env):
        add(root)
        for vdf in (root / "steamapps" / "libraryfolders.vdf", root / "config" / "libraryfolders.vdf"):
            for lib in _read_vdf_libraries(vdf):
                add(lib)
    return libs


def _gale_app_dirs(env):
    h = env.home
    c = [env.data_home() / "com.kesomannen.gale"]
    if env.is_win or env.is_mac:
        c.append(env.config_home() / "com.kesomannen.gale")
    else:
        c += [h / ".local" / "share" / "com.kesomannen.gale",
              h / ".var" / "app" / "com.kesomannen.Gale" / "data" / "com.kesomannen.gale",
              h / ".var" / "app" / "com.kesomannen.Gale" / ".local" / "share" / "com.kesomannen.gale"]
    seen, out = set(), []
    for p in c:
        if _is_dir(p):
            k = _norm(os.path.realpath(p))
            if k not in seen:
                seen.add(k)
                out.append(p)
    return out


def _gale_database(app_dir):
    """Read Gale's profile list and settings from a COPY of data.sqlite3 (+ -wal/-shm): Gale writes through WAL and the
    bare file can be hours stale. Never touches the `auth` table. Returns (profiles, prefs)."""
    db = pathlib.Path(app_dir) / "data.sqlite3"
    if not db.is_file():
        return [], {}
    tmpdir = tempfile.mkdtemp(prefix="bw_gale_")
    try:
        for suffix in ("", "-wal", "-shm"):
            src = pathlib.Path(str(db) + suffix)
            if src.is_file():
                shutil.copy2(src, pathlib.Path(tmpdir) / ("data.sqlite3" + suffix))
        con = sqlite3.connect(os.path.join(tmpdir, "data.sqlite3"))
        try:
            profiles, prefs = [], {}
            try:
                for name, path, slug in con.execute("SELECT name, path, game_slug FROM profiles"):
                    profiles.append((name, path, slug))
            except sqlite3.Error:
                pass
            try:
                row = con.execute("SELECT data FROM prefs LIMIT 1").fetchone()
                if row and row[0]:
                    prefs = json.loads(row[0])
            except (sqlite3.Error, ValueError):
                pass
            return profiles, prefs
        finally:
            con.close()
    except (OSError, sqlite3.Error):
        return [], {}
    finally:
        shutil.rmtree(tmpdir, ignore_errors=True)


# --------------------------------------------------------------------------- the targets

def _bw_install_info(root):
    """(installed, version) from BepInEx/plugins: any BetterWorlds.*.dll counts."""
    plugins = pathlib.Path(root) / "BepInEx" / "plugins"
    if not plugins.is_dir():
        return False, ""
    found = []
    base_depth = len(plugins.parts)
    try:
        for dirpath, dirnames, filenames in os.walk(plugins):
            if len(pathlib.Path(dirpath).parts) - base_depth >= 6:
                dirnames[:] = []
            for fn in filenames:
                low = fn.lower()
                if low.startswith("betterworlds.") and low.endswith(".dll"):
                    found.append(pathlib.Path(dirpath, fn))
    except OSError:
        pass
    if not found:
        return False, ""
    found.sort(key=lambda p: (p.name.lower() != "betterworlds.director.dll", p.name.lower()))
    for dll in found:
        v = _manifest_version(dll.parent, plugins)
        if v:
            return True, v
    return True, _pe_version(found[0])


def _manifest_version(start, stop):
    d = pathlib.Path(start)
    stop = pathlib.Path(stop)
    for _ in range(8):
        m = d / "manifest.json"
        if m.is_file():
            try:
                data = json.loads(m.read_text(encoding="utf-8-sig"))
                if isinstance(data, dict) and re.search(r"better\s*worlds", str(data.get("name", "")), re.I):
                    return str(data.get("version_number", "")).strip()
            except (OSError, ValueError):
                pass
        if d == stop or d.parent == d:
            break
        d = d.parent
    return ""


def _pe_version(dll):
    """FileVersion from the DLL's version resource (UTF-16 string scan; good enough for a label)."""
    try:
        blob = pathlib.Path(dll).read_bytes()
    except OSError:
        return ""
    for key in ("ProductVersion", "FileVersion"):
        i = blob.find(key.encode("utf-16-le") + b"\x00\x00")
        if i < 0:
            continue
        j = i + len(key) * 2 + 2
        while j < len(blob) and blob[j:j + 2] == b"\x00\x00":
            j += 2
        k = j
        while k + 1 < len(blob) and blob[k:k + 2] != b"\x00\x00" and k - j < 80:
            k += 2
        txt = blob[j:k].decode("utf-16-le", "ignore").strip()
        m = re.match(r"\d+(\.\d+){1,3}", txt)
        if m:
            return m.group(0)
    return ""


def _iso(ts):
    return datetime.fromtimestamp(ts, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def read_marker_flags(world_dir):
    """World state the Director keeps in worlds/<key>/bw_world.json (WorldMarker: WorldName, Origin, Isolated, DesignMode, BcUpgrade).
    Field names are matched case-insensitively. Missing / unreadable marker -> all defaults."""
    name, origin, design, isolated, upgrade = None, "", False, False, ""
    try:
        data = json.loads((pathlib.Path(world_dir) / MARKER_NAME).read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        data = None
    if isinstance(data, dict):
        for k, v in data.items():
            lk = k.lower()
            if lk == "worldname" and isinstance(v, str) and v.strip():
                name = v.strip()
            elif lk == "origin" and isinstance(v, str):
                origin = v
            elif lk == "designmode":
                design = v is True            # null / missing = off
            elif lk == "isolated":
                isolated = v is True
            elif lk == "bcupgrade" and isinstance(v, str):
                upgrade = v
    return {
        "name": name, "origin": origin, "designMode": design, "isolated": isolated,
        "legacyBC": origin == "legacy-bc",
        "upgradedFromBC": origin == "bc-upgrade" or upgrade.startswith("Upgraded from"),
    }


def list_worlds(root):
    out = []
    wdir = _config_dir(root) / "worlds"
    if not wdir.is_dir():
        return out
    for d in _subdirs(wdir):
        if d.name == BACKUP_DIR or not _KEY_RE.match(d.name):
            continue
        marker = d / MARKER_NAME
        flags = read_marker_flags(d)
        name = flags["name"]
        if not marker.is_file() and not any(d.glob("*.json")):
            continue            # not a world profile
        if not name:
            name = re.sub(r"_\d+$", "", d.name) or d.name
        newest = 0.0
        try:
            for f in d.iterdir():
                if f.is_file():
                    newest = max(newest, f.stat().st_mtime)
            newest = newest or d.stat().st_mtime
        except OSError:
            newest = 0.0
        out.append({"key": d.name, "name": name, "modified": _iso(newest) if newest else "",
                    "designMode": flags["designMode"], "origin": flags["origin"],
                    "legacyBC": flags["legacyBC"], "upgradedFromBC": flags["upgradedFromBC"]})
    out.sort(key=lambda w: w["modified"], reverse=True)
    return out


def _make_target(kind, name, root):
    root = pathlib.Path(root)
    installed, version = _bw_install_info(root)
    return {
        "id": make_id(kind, root), "kind": kind, "name": name,
        "configDir": str(_config_dir(root)),
        "betterWorlds": {"installed": installed, "version": version},
        "worlds": list_worlds(root),
        "root": str(root),
    }


def _has_bepinex(root):
    return _is_dir(pathlib.Path(root) / "BepInEx")


def _profile_roots(base):
    return [d for d in _subdirs(base)]


def discover(env=None, settings=None):
    """Every target found on this machine plus the custom ones. Returns {targets:[...], defaultId}."""
    env = env or Env()
    settings = settings if settings is not None else load_settings(env)
    targets, seen = [], set()

    def add(kind, name, root):
        key = _norm(os.path.realpath(root))
        if key in seen:
            return
        seen.add(key)
        targets.append(_make_target(kind, name, root))

    # r2modman
    r2_roots = [env.config_home() / "r2modmanPlus-local"]
    if not (env.is_win or env.is_mac) and env.config_home() != env.home / ".config":
        r2_roots.append(env.home / ".config" / "r2modmanPlus-local")
    for r2 in r2_roots:
        for prof in _profile_roots(r2 / "Valheim" / "profiles"):
            add("r2modman", prof.name, prof)

    # Gale: default profile folders + whatever Gale's own database says (covers a custom data dir)
    for app in _gale_app_dirs(env):
        db_profiles, prefs = _gale_database(app)
        data_dirs = [pathlib.Path(app)]
        dd = prefs.get("dataDir") if isinstance(prefs, dict) else None
        if isinstance(dd, str) and dd and _is_dir(dd):
            data_dirs.append(pathlib.Path(dd))
        for dd_path in data_dirs:
            for prof in _profile_roots(dd_path / "valheim" / "profiles"):
                add("gale", prof.name, prof)
        for name, path, slug in db_profiles:
            if slug == "valheim" and path and _is_dir(path):
                add("gale", name or pathlib.Path(path).name, path)
        game_prefs = (prefs.get("gamePrefs") or {}).get("valheim") if isinstance(prefs, dict) else None
        if isinstance(game_prefs, dict):
            ov = game_prefs.get("dirOverride")
            if isinstance(ov, str) and ov and _has_bepinex(ov):
                add("game", "Valheim (Gale game folder)", ov)

    # Thunderstore Mod Manager
    ts_base = env.config_home() / "Thunderstore Mod Manager" / "DataFolder" / "Valheim" / "profiles"
    for prof in _profile_roots(ts_base):
        add("thunderstore", prof.name, prof)

    # Steam game and dedicated server (only with BepInEx present)
    for lib in steam_libraries(env):
        g = lib / "steamapps" / "common" / "Valheim"
        if _has_bepinex(g):
            add("game", "Valheim (Steam)", g)
        s = lib / "steamapps" / "common" / "Valheim dedicated server"
        if _has_bepinex(s):
            add("server", "Valheim dedicated server", s)

    # Custom paths
    for entry in settings.get("customTargets", []) or []:
        path = entry.get("path") if isinstance(entry, dict) else entry
        if not isinstance(path, str):
            continue
        try:
            root, _cfg = resolve_custom_path(path)
        except TargetError:
            continue
        add("custom", pathlib.Path(root).name or str(root), root)

    # The tree the launcher itself is installed in (a mod-manager profile, a game or server folder): offered as the default target.
    here_id = None
    if env.here is not None and _has_bepinex(env.here):
        here_key = _norm(os.path.realpath(env.here))
        if here_key not in seen:
            add("custom", env.here.name or str(env.here), env.here)
        for t in targets:
            if _norm(os.path.realpath(t["root"])) == here_key:
                t["here"] = True
                here_id = t["id"]

    targets.sort(key=lambda t: (KIND_ORDER.index(t["kind"]), t["name"].lower()))
    return {"targets": targets, "defaultId": here_id or _default_id(targets, settings), "hereId": here_id}


def _activity(t):
    best = 0.0
    root = pathlib.Path(t["root"])
    for p in (root / "BepInEx" / "LogOutput.log", pathlib.Path(t["configDir"])):
        try:
            best = max(best, p.stat().st_mtime)
        except OSError:
            pass
    return best


def _default_id(targets, settings):
    ids = {t["id"] for t in targets}
    last = settings.get("lastTarget")
    if last in ids:
        return last
    installed = [t for t in targets if t["betterWorlds"]["installed"]]
    pool = installed or [t for t in targets if t["kind"] not in ("server",)] or targets
    if not pool:
        return None
    return max(pool, key=_activity)["id"]


def find_target(ref, env=None, settings=None):
    """Target by id, exact name, or unique case-insensitive name fragment. Raises TargetError."""
    disc = discover(env, settings)
    ts = disc["targets"]
    if not ref:
        raise TargetError("no target given", 400)
    for t in ts:
        if t["id"] == ref:
            return t
    exact = [t for t in ts if t["name"].lower() == ref.lower()]
    if len(exact) == 1:
        return exact[0]
    frag = [t for t in ts if ref.lower() in t["name"].lower() or ref.lower() in t["kind"]]
    pool = exact or frag
    if len(pool) == 1:
        return pool[0]
    if not pool:
        raise TargetError(f"unknown target '{ref}'", 404)
    raise TargetError(f"target '{ref}' is ambiguous: " + ", ".join(f"{t['id']} ({t['kind']}: {t['name']})" for t in pool), 400)


# --------------------------------------------------------------------------- custom targets

def resolve_custom_path(path):
    """User-given folder -> (root, configDir). Accepts the BepInEx tree root, its BepInEx folder, BepInEx/config, or the
    BetterWorlds config folder itself."""
    if not isinstance(path, str) or not path.strip():
        raise TargetError("path is required", 400)
    if "\x00" in path:
        raise TargetError("invalid path", 400)
    p = pathlib.Path(os.path.expandvars(os.path.expanduser(path.strip())))
    if not p.is_absolute():
        raise TargetError("path must be absolute", 400)
    if not p.is_dir():
        raise TargetError(f"folder not found: {p}", 400)
    if p.name.lower() == "betterworlds" and p.parent.name.lower() == "config" and p.parent.parent.name.lower() == "bepinex":
        root = p.parent.parent.parent
    elif p.name.lower() == "config" and p.parent.name.lower() == "bepinex":
        root = p.parent.parent
    elif p.name.lower() == "bepinex":
        root = p.parent
    elif (p / "BepInEx").is_dir():
        root = p
    else:
        raise TargetError(f"no BepInEx folder found in {p}. Pick the profile / game / server folder that contains BepInEx.", 400)
    return root, _config_dir(root)


def add_custom(path, env=None):
    root, _ = resolve_custom_path(path)
    settings = load_settings(env)
    entries = [e for e in settings.get("customTargets", []) if isinstance(e, (dict, str))]
    have = {_norm(os.path.realpath(e["path"] if isinstance(e, dict) else e)) for e in entries
            if (e.get("path") if isinstance(e, dict) else e)}
    key = _norm(os.path.realpath(root))
    if key not in have:
        entries.append({"path": str(root)})
        settings["customTargets"] = entries
        save_settings(settings, env)
    disc = discover(env, settings)
    for t in disc["targets"]:
        if _norm(os.path.realpath(t["root"])) == key:
            return t
    raise TargetError("could not add that folder", 400)


def remove_custom(ref, env=None):
    settings = load_settings(env)
    t = None
    try:
        t = find_target(ref, env, settings)
    except TargetError:
        pass
    entries = settings.get("customTargets", []) or []
    keep, removed = [], False
    ref_key = None
    if t is not None:
        if t["kind"] != "custom":
            raise TargetError("only targets you added by hand can be removed", 400)
        ref_key = _norm(os.path.realpath(t["root"]))
    else:
        try:
            ref_key = _norm(os.path.realpath(resolve_custom_path(ref)[0]))
        except TargetError:
            raise TargetError(f"unknown custom target '{ref}'", 404)
    for e in entries:
        path = e.get("path") if isinstance(e, dict) else e
        if path and _norm(os.path.realpath(path)) == ref_key:
            removed = True
            continue
        keep.append(e)
    if not removed:
        raise TargetError("that custom target is not in the list", 404)
    settings["customTargets"] = keep
    if settings.get("lastTarget") == (t or {}).get("id"):
        settings.pop("lastTarget", None)
    save_settings(settings, env)
    return True


# --------------------------------------------------------------------------- running game detection

_EXE_NAMES = {"valheim.x86_64": "game", "valheim.exe": "game", "valheim": "game",
              "valheim_server.x86_64": "server", "valheim_server.exe": "server", "valheim_server": "server"}
_run_cache = {"t": 0.0, "v": []}


def running_valheim(env):
    """[{pid, role, text, cwd}] for running Valheim processes; [] when none or not detectable. Real machine only."""
    if not env.live:
        return []
    now = time.time()
    if now - _run_cache["t"] < 2.0:
        return _run_cache["v"]
    procs = []
    try:
        if sys.platform.startswith("linux") and os.path.isdir("/proc"):
            for pid in os.listdir("/proc"):
                if not pid.isdigit():
                    continue
                try:
                    raw = pathlib.Path("/proc", pid, "cmdline").read_bytes()
                except OSError:
                    continue
                parts = [x.decode("utf-8", "ignore") for x in raw.split(b"\x00") if x]
                role = None
                for i, tok in enumerate(parts[:12]):
                    base = re.split(r"[\\/]", tok)[-1].lower()
                    # an executable name, not a folder called "Valheim" that merely appears as an argument
                    if base in _EXE_NAMES and (base.endswith((".x86_64", ".exe")) or i == 0):
                        role = _EXE_NAMES[base]
                        break
                if role:
                    try:
                        cwd = os.path.realpath(os.readlink(f"/proc/{pid}/cwd"))
                    except OSError:
                        cwd = ""
                    procs.append({"pid": int(pid), "role": role, "text": " ".join(parts), "cwd": cwd})
        elif sys.platform == "win32":
            out = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True, text=True, timeout=4).stdout
            for line in out.splitlines():
                m = re.match(r'"([^"]+)","(\d+)"', line)
                if m and m.group(1).lower() in _EXE_NAMES:
                    procs.append({"pid": int(m.group(2)), "role": _EXE_NAMES[m.group(1).lower()], "text": "", "cwd": ""})
        elif sys.platform == "darwin":
            out = subprocess.run(["pgrep", "-fl", "[Vv]alheim"], capture_output=True, text=True, timeout=4).stdout
            for line in out.splitlines():
                pid, _, rest = line.partition(" ")
                if pid.isdigit() and "pgrep" not in rest:
                    procs.append({"pid": int(pid), "role": "server" if "server" in rest.lower() else "game", "text": rest, "cwd": ""})
    except (OSError, subprocess.SubprocessError):
        procs = []
    _run_cache["t"], _run_cache["v"] = now, procs
    return procs


def running_warning(t, env):
    procs = running_valheim(env)
    role = "server" if t["kind"] == "server" else "game"
    same_role = [p for p in procs if p["role"] == role]
    if not same_role:
        return None
    root_key = _norm(t["root"]).replace("\\", "/").lower()
    for p in same_role:
        text = p["text"].replace("\\", "/").lower()
        if root_key in text or (p["cwd"] and _norm(p["cwd"]).replace("\\", "/").lower() == root_key):
            return ("Valheim is currently running with this profile. Terrain files apply when a world loads; settings that "
                    "BetterWorlds hot-reloads (weather, spawns, currents...) update live. Restart the game for everything else.")
    if t["kind"] in ("r2modman", "gale", "thunderstore", "custom"):
        return ("Valheim appears to be running (BetterWorlds could not tell which profile it uses). If it is this profile, "
                "restart the game or reload the world to pick the files up.")
    return "Valheim appears to be running. Restart the game or reload the world to pick the files up."


# --------------------------------------------------------------------------- install / read

def _safe_key(key):
    if not isinstance(key, str) or not _KEY_RE.match(key) or key.strip() != key or key == BACKUP_DIR or key.endswith("."):
        raise TargetError("invalid world key", 400)
    return key


def _within(base, path):
    base = os.path.realpath(base)
    path = os.path.realpath(path)
    try:
        return os.path.commonpath([base, path]) == base
    except ValueError:
        return False


def resolve_dest(t, dest, must_exist=True):
    """(directory, world_key|None) for a destination string. Enforces that the directory is inside the target."""
    cfg = pathlib.Path(t["configDir"])
    if dest == "templates":
        d, key = cfg, None
    elif isinstance(dest, str) and dest.startswith("world:"):
        key = _safe_key(dest[6:])
        d = cfg / "worlds" / key
        if must_exist and not d.is_dir():
            raise TargetError(f"world '{key}' does not exist in this target (BetterWorlds creates a world's folder the first time the world is loaded)", 404)
    else:
        raise TargetError("dest must be 'templates' or 'world:<key>'", 400)
    if not _within(t["root"], d):
        raise TargetError("destination resolves outside the target folder", 400)
    return d, key


def validate_payload(files, text, binary, is_world):
    """Check everything BEFORE anything is written. Returns {name: bytes}."""
    files = files or {}
    text = text or {}
    binary = binary or {}
    for label, v in (("files", files), ("text", text), ("binary", binary)):
        if not isinstance(v, dict):
            raise TargetError(f"'{label}' must be an object", 400)
    names = list(files) + list(text) + list(binary)
    if len(set(names)) != len(names):
        raise TargetError("a file name appears more than once", 400)
    if not names:
        raise TargetError("nothing to install: files, text and binary are all empty", 400)
    out = {}
    for name in names:
        if name not in ALLOWED_FILES:
            raise TargetError(f"'{name}' is not a file BetterWorlds installs", 400)
        if name in WORLD_ONLY_FILES and not is_world:
            raise TargetError(f"'{name}' can only be installed into a world (dest world:<key>)", 400)
        if name in TEMPLATES_ONLY_FILES and is_world:
            raise TargetError(WORLD_JSON_REFUSAL, 400)
        if name in READ_ONLY_FILES:
            raise TargetError(f"'{name}' {READ_ONLY_REFUSAL}", 400)
    for name, obj in files.items():
        if ALLOWED_FILES[name] != "json":
            raise TargetError(f"'{name}' is not a JSON file; send it under text or binary", 400)
        if not isinstance(obj, dict):
            raise TargetError(f"'{name}' must be a JSON object", 400)
        try:
            out[name] = (json.dumps(obj, indent=2, ensure_ascii=False, allow_nan=False) + "\n").encode("utf-8")
        except (ValueError, TypeError) as e:
            raise TargetError(f"'{name}' cannot be written as JSON: {e}", 400)
    for name, s in text.items():
        if ALLOWED_FILES[name] == "binary":
            raise TargetError(f"'{name}' is binary; send it under binary", 400)
        if not isinstance(s, str):
            raise TargetError(f"text '{name}' must be a string", 400)
        if ALLOWED_FILES[name] == "json":
            try:
                json.loads(s)
            except ValueError as e:
                raise TargetError(f"'{name}' is not valid JSON: {e}", 400)
        out[name] = s.encode("utf-8")
    for name, b64 in binary.items():
        if ALLOWED_FILES[name] != "binary":
            raise TargetError(f"'{name}' is not a binary file", 400)
        if not isinstance(b64, str):
            raise TargetError(f"binary '{name}' must be a base64 string", 400)
        try:
            data = base64.b64decode(b64, validate=True)
        except (ValueError, TypeError):
            raise TargetError(f"binary '{name}' is not valid base64", 400)
        if name.endswith(".png") and data[:8] != b"\x89PNG\r\n\x1a\n":
            raise TargetError(f"'{name}' is not a PNG image", 400)
        if name == "placements.bcp" and (data[:4] != BCP_MAGIC or not BCP_SIZE_RANGE[0] <= len(data) <= BCP_SIZE_RANGE[1]):
            raise TargetError("'placements.bcp' is not a bake layer file (it must start with BCPL and be 36 bytes to 256 MiB)", 400)
        if name == "clearmask.clear" and (data[:8] != CLEARMASK_MAGIC or len(data) < 16):
            raise TargetError("'clearmask.clear' is not a Tarn clear mask (it must start with TARNCLR1)", 400)
        out[name] = data
    if "world.json" in out:
        check_world_json(out["world.json"])          # refuse non-numbers BEFORE anything is written
    return out


def check_world_json(data):
    """Look inside a world.json about to be installed. Returns (summary_text, warnings). Raises TargetError for values that are not numbers.
    Out-of-range numbers are written as they are (the game clamps them and logs one line); the launcher only says so."""
    try:
        obj = json.loads(data.decode("utf-8-sig"))
    except ValueError as e:
        raise TargetError(f"'world.json' is not valid JSON: {e}", 400)
    if not isinstance(obj, dict):
        raise TargetError("'world.json' must be a JSON object", 400)
    warnings = []
    vals = {}
    for key, rng, default in (("WorldRadius", WORLD_RADIUS_RANGE, 10000.0), ("EdgeSize", EDGE_SIZE_RANGE, 500.0)):
        v = obj.get(key)
        if v is None:
            vals[key] = default
            continue
        if isinstance(v, bool) or not isinstance(v, (int, float)) or v != v or v in (float("inf"), float("-inf")):
            raise TargetError(f"'world.json': '{key}' must be a finite number", 400)
        if not rng[0] <= v <= rng[1]:
            clamped = min(max(float(v), rng[0]), rng[1])
            warnings.append(f"world.json: {key} {v:g} is outside {rng[0]:g}..{rng[1]:g}; the game will use {clamped:g}.")
            v = clamped
        vals[key] = float(v)
    layout = obj.get("Layout", "scaled")
    if not isinstance(layout, str) or layout.lower() not in WORLD_LAYOUTS:
        warnings.append(f"world.json: Layout {layout!r} is not one of {', '.join(WORLD_LAYOUTS)}; the game will use \"scaled\".")
        layout = "scaled"
    layout = layout.lower()
    if vals["WorldRadius"] + vals["EdgeSize"] > 65500:
        warnings.append("world.json: beyond a 65.5 km radius the save uses an extended sector scheme and float precision drops to about 8 mm at 100 km; "
                        "this needs an in-game check.")
    summary = f"radius {vals['WorldRadius']:g} m + edge {vals['EdgeSize']:g} m ({layout})"
    return summary, warnings


def _atomic_write(path, data):
    path = pathlib.Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + "." + os.urandom(4).hex() + ".tmp")
    try:
        with open(tmp, "wb") as f:
            f.write(data)
            f.flush()
            try:
                os.fsync(f.fileno())
            except OSError:
                pass
        os.replace(tmp, path)
    finally:
        if tmp.exists():
            try:
                tmp.unlink()
            except OSError:
                pass


def _rotate_backups(dest):
    root = pathlib.Path(dest) / BACKUP_DIR
    try:
        dirs = sorted(d for d in root.iterdir() if d.is_dir() and _BACKUP_RE.match(d.name))
    except OSError:
        return
    for old in dirs[:-BACKUPS_KEPT] if len(dirs) > BACKUPS_KEPT else []:
        shutil.rmtree(old, ignore_errors=True)


def install(target_ref, dest, files=None, text=None, binary=None, env=None):
    """Write the files into the target. Returns {ok, written, backupDir, warnings}. Raises TargetError."""
    env = env or Env()
    settings = load_settings(env)
    t = find_target(target_ref, env, settings)
    is_world = isinstance(dest, str) and dest.startswith("world:")
    payload = validate_payload(files, text, binary, is_world)
    with _INSTALL_LOCK:
        d, key = resolve_dest(t, dest, must_exist=True)
        rel_prefix = f"worlds/{key}/" if key else ""
        # all targets are inside the tree: re-check every final path
        for name in payload:
            if not _within(t["root"], d / name):
                raise TargetError("destination resolves outside the target folder", 400)
        warnings = []
        backup_dir = None
        stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S-%f")
        existing = [n for n in payload if (d / n).is_file()]
        # backed up with the rest, removed once the new files are written
        stale = stale_files(payload, lambda n: (d / n).is_file())
        existing.extend(stale)
        if existing:
            backup_dir = d / BACKUP_DIR / stamp
            backup_dir.mkdir(parents=True, exist_ok=True)
            for n in existing:
                shutil.copy2(d / n, backup_dir / n)
        written = []
        n = ""
        try:
            d.mkdir(parents=True, exist_ok=True)
            for n, data in payload.items():
                _atomic_write(d / n, data)
                written.append(rel_prefix + n)
        except OSError as e:
            raise TargetError(f"could not write {n}: {e}" + (f" (files already written: {', '.join(written)}; originals are in {backup_dir})" if written else ""), 500)
        removed = []
        for n in stale:
            try:
                (d / n).unlink()
                removed.append(rel_prefix + n)
            except OSError as e:
                warnings.append(f"could not remove the old {n} ({e}); delete it by hand, it belongs to the previous heightmap.")
        # a noise-only design (noisestack.json + heightmap.cfg, no heightmap.png) is its own whole design: its warnings name it, not a "new heightmap.png"
        noise_only = STALE_NOISE_ONLY[0] in payload and STALE_NOISE_ONLY[1] in payload and "heightmap.png" not in payload
        design = "a noise-only design (noisestack.json and heightmap.cfg)" if noise_only else "a new heightmap.png and heightmap.cfg"
        removed_noise_only = [r for r in removed if noise_only and r.split("/")[-1] in STALE_NOISE_ONLY[2]]
        if removed_noise_only:
            warnings.append("Removed " + ", ".join(removed_noise_only) + ": this install is a noise-only design (noisestack.json and heightmap.cfg), and an earlier "
                            "heightmap or biome map left beside it would shape the world under the noise (the old files are in the backup folder).")
        removed_fine = [r for r in removed if r.endswith(STALE_FINE[1]) and r not in removed_noise_only]
        removed_rough = [r for r in removed if r.endswith(STALE_ROUGH[2])]
        if removed_fine:
            warnings.append("Removed " + ", ".join(removed_fine) + ": a fine heightmap belongs to one heightmap, and this install brings a new "
                            "heightmap.png without one (the old file is in the backup folder).")
        if removed_rough:
            warnings.append("Removed " + ", ".join(removed_rough) + ": a roughmap belongs to the heightmap it was painted for, and this install brings "
                            + design + " without one (the old file is in the backup folder).")
        removed_hazard = [r for r in removed if any(r.endswith(m) for m in STALE_WITH_DESIGN[1:4])]
        if removed_hazard:
            warnings.append("Removed " + ", ".join(removed_hazard) + ": a heat, cold or lava map belongs to the design it was made with, and this install brings "
                            + design + " without it (the old file is in the backup folder).")
        removed_stack = [r for r in removed if r.endswith(STALE_WITH_DESIGN[4])]
        if removed_stack:
            warnings.append("Removed " + ", ".join(removed_stack) + ": a noise stack belongs to the design it was made with, and this install brings "
                            + design + " without one; left beside it the noise would go on top of the new heightmap (the old file is in the backup folder).")
        bc_stale = {p for p, _ in STALE_BC_MAPS} | {lg for _, lg in STALE_BC_MAPS if lg} | {STALE_MASK_ALIAS}
        removed_bc = [r for r in removed if r.split("/")[-1] in bc_stale]
        if removed_bc:
            warnings.append("Removed " + ", ".join(removed_bc) + ": Better Continents' spawn, vegetation, paint, moss, terrain and forest maps, the exclusion mask and "
                            "their legends belong to the design they were made with, and this install brings " + design + " without them "
                            "(the old files are in the backup folder). Load from Game first to keep a world's maps in the design.")
        removed_names = [r for r in removed if r.endswith(STALE_NAMES[1]) and r not in removed_noise_only]
        if removed_names:
            warnings.append("Removed " + ", ".join(removed_names) + ": it names the Expand World Data colours of the biome map it came with, and this install brings a new "
                            "biomemap.png without one (the old file is in the backup folder).")
        _rotate_backups(d)

        if not t["betterWorlds"]["installed"]:
            warnings.append("BetterWorlds is not installed in this " + {"game": "game folder", "server": "server folder"}.get(t["kind"], "profile")
                            + " (no BetterWorlds plugin DLLs in BepInEx/plugins). The files were written, but nothing reads them until you install the mod.")
        if "world.json" in payload:
            summary, wj_warnings = check_world_json(payload["world.json"])
            warnings.append(f"world.json sets the size of worlds created from now on: {summary}. A world's size is fixed when it is created, "
                            "so worlds that already exist keep theirs.")
            warnings.extend(wj_warnings)
        terrain = sorted(n for n in payload if n in WORLDGEN_FILES)
        if key and terrain:
            flags = read_marker_flags(d)
            if flags["legacyBC"]:
                warnings.append("Better Continents owns this world's terrain; these files (" + ", ".join(terrain)
                                + ") are ignored until you upgrade it to v13 in F7 > Utilities.")
            if not flags["designMode"]:
                warnings.append(f"World '{key}' is not in design mode: " + ", ".join(terrain)
                                + " apply on the next load only with F7 > Utilities > Resume design / allow live worldgen edits.")
        if not key and any(n in WORLDGEN_FILES for n in payload):
            warnings.append("These are templates: they apply to worlds created from now on. Existing worlds keep their own copy.")
        rw = running_warning(t, env)
        if rw:
            warnings.append(rw)
        s = load_settings(env)
        s["lastTarget"] = t["id"]
        try:
            save_settings(s, env)
        except OSError:
            pass
    return {"ok": True, "written": written, "removed": removed, "backupDir": str(backup_dir) if backup_dir else None, "warnings": warnings}


def read_world(target_ref, dest, env=None):
    """Existing whitelisted files of a destination, shaped like an install request: (files, text, binary_paths).
    `binary_paths` maps name -> pathlib.Path so the HTTP layer can stream base64 without holding it all."""
    env = env or Env()
    t = find_target(target_ref, env)
    d, key = resolve_dest(t, dest, must_exist=True if dest != "templates" else False)
    files, text, binary = {}, {}, {}
    if not d.is_dir():
        return files, text, binary
    for name, kind in ALLOWED_FILES.items():
        if (name in WORLD_ONLY_FILES and not key) or name in READ_SKIP_FILES:
            continue
        p = d / name
        if not p.is_file() or not _within(t["root"], p):
            continue
        if kind == "binary":
            binary[name] = p
        elif kind == "text":
            text[name] = p.read_text(encoding="utf-8", errors="replace")
        else:
            raw = p.read_text(encoding="utf-8-sig", errors="replace")
            try:
                obj = json.loads(raw)
                if isinstance(obj, dict):
                    files[name] = obj
                else:
                    text[name] = raw
            except ValueError:
                text[name] = raw
    return files, text, binary


# --------------------------------------------------------------------------- Expand World Data's files (read only)

EWD_DIR = ("BepInEx", "config", "expand_world")
EWD_CFG = ("BepInEx", "config", "expand_world_data.cfg")
EWD_KINDS = (("biomes", "expand_biomes"), ("world", "expand_world"))      # EWD's patterns expand_biomes*.yaml and expand_world*.yaml
EWD_FILE_CAP = 4 * 1024 * 1024
EWD_TOTAL_CAP = 32 * 1024 * 1024
EWD_MAX_FILES = 256


def _ewd_kind(name):
    low = name.lower()
    if not low.endswith(".yaml"):
        return None
    for kind, prefix in EWD_KINDS:
        if low.startswith(prefix):
            return kind
    return None


def read_ewd(target_ref, env=None):
    """Expand World Data's biome and world files in a target, for the Studio (never written):
    {"present", "dir", "files": [{"path": "<relative to expand_world, '/' separated>", "kind": "biomes" | "world", "size", "text"}],
     "cfg": text of expand_world_data.cfg or None, "skipped": [why]}.
    EWD reads them with Directory.GetFiles(BepInEx/config/expand_world, pattern, AllDirectories).Reverse(); the Studio puts them in that order
    (ewd.js orderFiles), so they come back in walk order here. Names match case-insensitively, as on Windows."""
    env = env or Env()
    t = find_target(target_ref, env)
    root = pathlib.Path(t["root"])
    base = root.joinpath(*EWD_DIR)
    out = {"present": False, "dir": str(base), "files": [], "cfg": None, "skipped": []}
    cfg = root.joinpath(*EWD_CFG)
    try:
        if cfg.is_file() and cfg.stat().st_size <= EWD_FILE_CAP and _within(t["root"], cfg):
            out["cfg"] = cfg.read_text(encoding="utf-8-sig", errors="replace")
    except OSError:
        pass
    if not base.is_dir():
        return out
    out["present"] = True
    total = 0
    for dirpath, dirnames, filenames in os.walk(base, followlinks=False):
        dirnames.sort(key=str.lower)
        for fn in sorted(filenames, key=str.lower):
            kind = _ewd_kind(fn)
            if kind is None:
                continue
            p = pathlib.Path(dirpath, fn)
            rel = p.relative_to(base).as_posix()
            try:
                if not _within(t["root"], p) or not p.is_file():
                    continue
                size = p.stat().st_size
                if size > EWD_FILE_CAP or total + size > EWD_TOTAL_CAP or len(out["files"]) >= EWD_MAX_FILES:
                    out["skipped"].append(f"{rel}: too large for the Studio ({size} bytes)")
                    continue
                text = p.read_text(encoding="utf-8-sig", errors="replace")
            except OSError as e:
                out["skipped"].append(f"{rel}: {e.strerror or e}")
                continue
            total += size
            out["files"].append({"path": rel, "kind": kind, "size": size, "text": text})
    return out


# --------------------------------------------------------------------------- CLI sources

def payload_from_source(src):
    """export.zip | bundle.json | folder  ->  (files, text, binary_b64, skipped_names)"""
    import zipfile  # noqa: PLC0415
    src = pathlib.Path(src).expanduser()
    files, text, binary, skipped = {}, {}, {}, []

    def take(name, data):
        base = re.split(r"[\\/]", name)[-1]
        kind = ALLOWED_FILES.get(base)
        if kind is None or base in READ_ONLY_FILES:
            skipped.append(name)
            return
        if kind == "binary":
            binary[base] = base64.b64encode(data).decode("ascii")
        elif kind == "text":
            text[base] = data.decode("utf-8", "replace")
        else:
            try:
                obj = json.loads(data.decode("utf-8-sig"))
            except ValueError as e:
                raise TargetError(f"{name} is not valid JSON: {e}", 400)
            files[base] = obj

    if src.is_dir():
        for p in sorted(src.iterdir()):
            if p.is_file():
                take(p.name, p.read_bytes())
        if not (files or text or binary):
            subs = [d for d in sorted(src.iterdir()) if d.is_dir() and any((d / n).is_file() for n in ALLOWED_FILES)]
            if len(subs) == 1:
                for p in sorted(subs[0].iterdir()):
                    if p.is_file():
                        take(p.name, p.read_bytes())
    elif src.is_file() and zipfile.is_zipfile(src):
        with zipfile.ZipFile(src) as z:
            for info in z.infolist():
                if info.is_dir():
                    continue
                if info.file_size > 600 * 1024 * 1024:
                    raise TargetError(f"{info.filename} is too large", 400)
                take(info.filename, z.read(info))
    elif src.is_file():
        try:
            data = json.loads(src.read_text(encoding="utf-8-sig"))
        except ValueError as e:
            raise TargetError(f"{src} is not valid JSON: {e}", 400)
        if not isinstance(data, dict):
            raise TargetError("a bundle must be a JSON object with files / text / binary", 400)
        if any(k in data for k in ("files", "text", "binary")):
            files.update(data.get("files") or {})
            text.update(data.get("text") or {})
            binary.update(data.get("binary") or {})
        else:
            for k, v in data.items():
                if k in ALLOWED_FILES and isinstance(v, dict):
                    files[k] = v
    else:
        raise TargetError(f"source not found: {src}", 400)
    return files, text, binary, skipped


def world_ref_to_dest(t, ref):
    """--world <key or name> -> 'world:<key>'"""
    if not ref:
        return "templates"
    worlds = t["worlds"]
    for w in worlds:
        if w["key"] == ref:
            return "world:" + w["key"]
    by_name = [w for w in worlds if w["name"].lower() == ref.lower()]
    if len(by_name) == 1:
        return "world:" + by_name[0]["key"]
    if len(by_name) > 1:
        raise TargetError(f"several worlds are named '{ref}': " + ", ".join(w["key"] for w in by_name), 400)
    raise TargetError(f"no world '{ref}' in {t['name']} (known: " + (", ".join(w["key"] for w in worlds) or "none") + ")", 404)
