#!/usr/bin/env python3
"""
BetterWorlds Studio launcher (Windows, Linux, macOS).

  betterworlds.py                      serve the web Studio on http://localhost:8080 and open it in your browser
  betterworlds.py --list-targets       list the game / profile / server folders a world can be sent to
  betterworlds.py --install SRC --target T [--world KEY]
                                       copy a Studio export (zip, bundle.json or folder) into a target, with backups
  betterworlds.py --add-target PATH    remember a BepInEx folder that was not auto-detected
  betterworlds.py --migrate <dir>      copy a Better Continents world's map files into a BetterWorlds folder

"Send to Game": the Studio, when served by this launcher, can install its export straight into r2modman, Gale or
Thunderstore Mod Manager profiles, a Steam Valheim folder, a dedicated server folder, or a folder you add. Only the
fixed list of BetterWorlds config file names is ever written, always inside BepInEx/config/BetterWorlds/, and
overwritten files are backed up first. The server listens on 127.0.0.1 only and refuses requests that did not come
from its own page. The config-folder watcher below only reports changes it sees on disk.

world.json ({"WorldRadius", "EdgeSize", "Layout"}) is the world's size, up to a 100 km radius. It is fixed when a world is
created, so it is installed into the global templates only: a request that targets an existing world is refused with
"a world's size is fixed when it is created; world.json only goes into the templates" (the command line skips it with that
message and installs the rest). --migrate writes it from a Better Continents export.cfg.
"""

import argparse
import base64
import io
import json
import os
import pathlib
import shutil
import socket
import sys
import threading
import tempfile
import time
import urllib.parse
import webbrowser
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer

if sys.version_info < (3, 8):
    sys.stderr.write("[ERROR] Python 3.8 or newer is required to run the BetterWorlds Studio launcher (this is " + sys.version.split()[0] + ").\n"
                     "Install it from https://www.python.org/downloads/ and run this again.\n")
    sys.exit(1)
sys.dont_write_bytecode = True          # however it was started (python3 betterworlds.py, a lost exec bit): no __pycache__ beside the Studio
try:
    sys.stdout.reconfigure(line_buffering=True)      # the banner shows at once even when stdout is a pipe or a mod manager's console
except (AttributeError, ValueError):
    pass
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import bw_common  # noqa: E402
import bw_targets  # noqa: E402

TOOLS_DIR = os.path.dirname(os.path.abspath(__file__))
DEFAULT_PORT = 8080


def install_root(tools_dir=TOOLS_DIR):
    """The BepInEx tree this Studio is installed in, or None for a dev checkout. A mod manager installs the package's Studio/ folder at
    <profile>/BepInEx/plugins/<package>/Studio/, so the tree is the parent of the nearest BepInEx/plugins above it."""
    p = pathlib.Path(tools_dir).resolve()
    for anc in p.parents:
        if anc.name.lower() == "plugins" and anc.parent.name.lower() == "bepinex":
            return anc.parent.parent
    return None


def user_config_dir(env=None):
    """Per-user folder of the launcher (%APPDATA%\\BetterWorlds, ~/Library/Application Support/BetterWorlds, ~/.config/BetterWorlds): launcher.json
    already lives there. A mod update replaces the Studio folder, so nothing the user keeps may live inside it."""
    return (env or bw_targets.Env()).config_home() / "BetterWorlds"


def fallback_config_dir(root=None, tools_dir=TOOLS_DIR, env=None):
    """The folder watched when no game config folder is found. A dev checkout: tools/config/BetterWorlds (as before). Installed by a mod manager:
    the per-user folder's config/BetterWorlds, filled once from the Studio's own config/BetterWorlds if that has files and the per-user one does not."""
    own = pathlib.Path(tools_dir) / "config" / "BetterWorlds"
    if root is None:
        return own
    dst = user_config_dir(env) / "config" / "BetterWorlds"
    try:
        if own.is_dir() and any(f.is_file() for f in own.rglob("*")) and not dst.exists():
            shutil.copytree(own, dst)          # copy, never move: the old folder stays until the mod manager replaces it
            print(f"Copied the Studio's config folder to {dst} (a mod update replaces the Studio folder).")
    except OSError as e:
        print(f"Could not copy {own} to {dst}: {e}")
    return dst

# Files a Better Continents world folder may contain that BetterWorlds can use as-is.
MIGRATABLE_FILES = ["heightmap.png", "heightmap-fine.png", "biomemap.png", "roughmap.png", "forestmap.png", "locationmap.png",
                    "locationmap.txt", "heatmap.png", "coldmap.png", "lavamap.png", "placements.bcp", "export.cfg",
                    # files already in BetterWorlds' own format that a BC-era world folder may carry next to its maps (copied as they are)
                    "rivers.json", "roads.json", "altbiomemap.png", "altbiomemap.txt", "altbiomes.json", "clearmask.clear",
                    # a BetterWorlds world export (bw_export, 0.11.2): its own world.json (the size it was exported at) and noise stack, copied as they are
                    "world.json", "noisestack.json"]
# The BC settings file (export.cfg, or valtima-bc.cfg of the VALtima fork) is copied to heightmap.cfg with its keys unchanged.
BC_CFG_NAMES = ("export.cfg", "valtima-bc.cfg")
HEIGHTMAP_CFG = "heightmap.cfg"
LOCATIONS_CONFIG = "better_locations_config.json"


def resolve_config_dir(explicit=None, root=None):
    """--config, then $BETTERWORLDS_CONFIG, then the profile the Studio is installed in (root), then the first existing game config dir, then
    the fallback (tools/config/BetterWorlds in a dev checkout, the per-user folder when installed by a mod manager)."""
    if explicit:
        return os.path.abspath(os.path.expanduser(explicit))
    if root is not None and not os.environ.get("BETTERWORLDS_CONFIG"):
        here = pathlib.Path(root) / "BepInEx" / "config" / "BetterWorlds"
        if here.is_dir():
            return str(here)
    found = bw_common.find_config_dir()
    if found is not None:
        return str(found)
    return str(fallback_config_dir(root))


MAX_BODY = 600 * 1024 * 1024        # /api/install: a 16-bit 8192x8192 heightmap in base64 is large
MAX_SMALL_BODY = 1024 * 1024        # every other POST/DELETE
MAX_LOG_BODY = 64 * 1024            # /api/log: one structured diagnostics line
API_HEADER = "X-BetterWorlds-Launcher"

STUDIO_LOG_MAX_BYTES = 8 * 1024 * 1024    # rotate to .1 past this size, so a long lockup-chasing session can't grow forever
_studio_log_lock = threading.Lock()


def studio_log_path(env=None):
    """Where the Studio's own performance/diagnostics trail is written (world_backdrop.js StudioDiag -> POST /api/log).
    Per-user, not inside the Studio folder: a mod manager replaces that folder on every update."""
    return user_config_dir(env) / "studio-log.ndjson"


def append_studio_log(line, env=None):
    """Append one JSON object as an NDJSON line, rotating the file to .1 first if it has grown past the cap."""
    path = studio_log_path(env)
    with _studio_log_lock:
        try:
            path.parent.mkdir(parents=True, exist_ok=True)
            if path.exists() and path.stat().st_size > STUDIO_LOG_MAX_BYTES:
                rotated = path.with_suffix(path.suffix + ".1")
                try:
                    if rotated.exists():
                        rotated.unlink()
                    path.rename(rotated)
                except OSError:
                    pass
            with open(path, "a", encoding="utf-8") as f:
                f.write(json.dumps(line, ensure_ascii=False) + "\n")
        except OSError as e:
            print(f"[studio-log] could not write {path}: {e}")


class StudioHandler(SimpleHTTPRequestHandler):
    server_version = "BetterWorldsLauncher/" + bw_targets.LAUNCHER_VERSION
    env = None                       # bw_targets.Env, injectable for tests

    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=TOOLS_DIR, **kwargs)

    def log_message(self, fmt, *args):
        pass

    # ---- security: only our own page may talk to us (no CORS headers are ever sent)
    def _port(self):
        return self.server.server_address[1]

    def _guard(self):
        """Host must be 127.0.0.1:<port> or localhost:<port>; Origin (if sent) must be exactly our own origin."""
        host = (self.headers.get("Host") or "").strip().lower()
        if host not in (f"127.0.0.1:{self._port()}", f"localhost:{self._port()}"):
            return self._deny("Host header not allowed")
        origin = self.headers.get("Origin")
        if origin is not None and origin.strip().lower() != "http://" + host:
            return self._deny("Origin not allowed")
        site = (self.headers.get("Sec-Fetch-Site") or "").lower()
        if site and site not in ("same-origin", "none"):
            return self._deny("cross-site request refused")
        if urllib.parse.urlsplit(self.path).path.startswith("/api/") or urllib.parse.urlsplit(self.path).path == "/api":
            if (self.headers.get(API_HEADER) or "").strip() != "1":
                return self._deny(f"missing {API_HEADER} header")
        return True

    def _deny(self, why):
        self.close_connection = True
        self._json(403, {"ok": False, "error": why})
        return False

    # ---- responses
    def _json(self, status, obj):
        body = json.dumps(obj).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        if self.close_connection:
            self.send_header("Connection", "close")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)

    def _fail(self, e):
        if isinstance(e, bw_targets.TargetError):
            if e.status >= 400:
                self.close_connection = self.close_connection or e.status in (411, 413)
            return self._json(e.status, {"ok": False, "error": str(e)})
        return self._json(500, {"ok": False, "error": f"{type(e).__name__}: {e}"})

    def _read_json(self, cap):
        raw = self.headers.get("Content-Length")
        if raw is None:
            self.close_connection = True
            raise bw_targets.TargetError("Content-Length is required", 411)
        try:
            length = int(raw)
            if length < 0:
                raise ValueError
        except ValueError:
            self.close_connection = True
            raise bw_targets.TargetError("bad Content-Length", 400)
        if length > cap:
            self.close_connection = True
            left = length if length <= 16 * 1024 * 1024 else 0     # let a modest oversize upload finish so the client can read the 413
            while left > 0:
                chunk = self.rfile.read(min(1024 * 1024, left))
                if not chunk:
                    break
                left -= len(chunk)
            raise bw_targets.TargetError(f"request body too large (limit {cap // (1024 * 1024)} MiB)", 413)
        spool = tempfile.SpooledTemporaryFile(max_size=8 * 1024 * 1024)   # big bodies go to disk, not memory
        try:
            left = length
            while left > 0:
                chunk = self.rfile.read(min(1024 * 1024, left))
                if not chunk:
                    self.close_connection = True
                    raise bw_targets.TargetError("request body ended early", 400)
                spool.write(chunk)
                left -= len(chunk)
            spool.seek(0)
            if length == 0:
                return {}
            try:
                data = json.load(io.TextIOWrapper(spool, encoding="utf-8"))
            except (ValueError, UnicodeDecodeError) as e:
                raise bw_targets.TargetError(f"body is not valid JSON: {e}", 400)
            if not isinstance(data, dict):
                raise bw_targets.TargetError("body must be a JSON object", 400)
            return data
        finally:
            try:
                spool.close()
            except Exception:
                pass

    # ---- routing
    def _api_path(self):
        parts = urllib.parse.urlsplit(self.path)
        return parts.path.rstrip("/") or "/", urllib.parse.parse_qs(parts.query)

    def _is_api(self):
        return urllib.parse.urlsplit(self.path).path.startswith("/api")

    def do_GET(self):
        if not self._guard():
            return
        if not self._is_api():
            return super().do_GET()
        try:
            path, q = self._api_path()
            env = type(self).env
            if path == "/api/info":
                return self._json(200, {"launcher": True, "version": bw_targets.LAUNCHER_VERSION})
            if path == "/api/targets":
                return self._json(200, bw_targets.discover(env))
            if path == "/api/world":
                return self._send_world((q.get("target") or [""])[0], (q.get("dest") or ["templates"])[0])
            if path == "/api/ewd":
                return self._json(200, bw_targets.read_ewd((q.get("target") or [""])[0], env))
            return self._json(404, {"ok": False, "error": "unknown API path"})
        except Exception as e:  # noqa: BLE001
            return self._fail(e)

    def do_HEAD(self):
        if not self._guard():
            return
        if self._is_api():
            return self._json(405, {"ok": False, "error": "use GET"})
        return super().do_HEAD()

    def do_POST(self):
        if not self._guard():
            return
        if not self._is_api():
            self.close_connection = True
            return self._json(405, {"ok": False, "error": "POST is only accepted on /api/*"})
        try:
            path, _q = self._api_path()
            env = type(self).env
            if path == "/api/install":
                body = self._read_json(MAX_BODY)
                target, dest = body.get("target"), body.get("dest", "templates")
                if not isinstance(target, str) or not isinstance(dest, str):
                    raise bw_targets.TargetError("target and dest must be strings", 400)
                res = bw_targets.install(target, dest, body.get("files"), body.get("text"), body.get("binary"), env)
                return self._json(200, res)
            if path == "/api/targets/custom":
                body = self._read_json(MAX_SMALL_BODY)
                t = bw_targets.add_custom(body.get("path"), env)
                return self._json(200, {"ok": True, "target": t})
            if path == "/api/log":
                body = self._read_json(MAX_LOG_BODY)
                append_studio_log(body, env)
                return self._json(200, {"ok": True})
            self.close_connection = True
            return self._json(404, {"ok": False, "error": "unknown API path"})
        except Exception as e:  # noqa: BLE001
            return self._fail(e)

    def do_DELETE(self):
        if not self._guard():
            return
        if not self._is_api():
            self.close_connection = True
            return self._json(405, {"ok": False, "error": "DELETE is only accepted on /api/*"})
        try:
            path, q = self._api_path()
            env = type(self).env
            ref = None
            if path.startswith("/api/targets/custom/"):
                ref = urllib.parse.unquote(path[len("/api/targets/custom/"):])
            elif path.startswith("/api/targets/") and path != "/api/targets/custom":
                ref = urllib.parse.unquote(path[len("/api/targets/"):])
            elif path == "/api/targets/custom":
                ref = (q.get("id") or q.get("path") or [None])[0]
                if not ref and self.headers.get("Content-Length") not in (None, "0"):
                    body = self._read_json(MAX_SMALL_BODY)
                    ref = body.get("id") or body.get("path")
            else:
                self.close_connection = True
                return self._json(404, {"ok": False, "error": "unknown API path"})
            if not ref:
                raise bw_targets.TargetError("give the target id (DELETE /api/targets/custom/<id>) or its path", 400)
            bw_targets.remove_custom(ref, env)
            return self._json(200, {"ok": True})
        except Exception as e:  # noqa: BLE001
            return self._fail(e)

    def do_OPTIONS(self):
        # No CORS: a cross-origin preflight is never answered positively.
        self.close_connection = True
        if self._guard():
            self._json(405, {"ok": False, "error": "OPTIONS not supported"})

    do_PUT = do_PATCH = do_OPTIONS

    def _send_world(self, target, dest):
        files, text, binary = bw_targets.read_world(target, dest, type(self).env)
        try:
            ewd = bw_targets.read_ewd(target, type(self).env)      # Expand World Data's yaml of the same profile (0.11.2): the Studio's EWD biomes
        except bw_targets.TargetError:
            ewd = None
        head = json.dumps({"files": files, "text": text, "ewd": ewd}, ensure_ascii=False)[:-1].encode("utf-8")   # drop the closing }
        opened = []
        try:
            for name, p in binary.items():
                f = open(p, "rb")
                opened.append((name, f, os.fstat(f.fileno()).st_size))
        except OSError as e:
            for _n, f, _s in opened:
                f.close()
            raise bw_targets.TargetError(f"cannot read {e.filename}: {e.strerror}", 500)
        try:
            pieces = [head + b',"binary":{']
            total = len(pieces[0])
            for i, (name, _f, size) in enumerate(opened):
                prefix = (b"," if i else b"") + json.dumps(name).encode("utf-8") + b':"'
                total += len(prefix) + 4 * ((size + 2) // 3) + 1
            total += 2                      # closing } }
            self.send_response(200)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(total))
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.end_headers()
            self.wfile.write(pieces[0])
            for i, (name, f, size) in enumerate(opened):
                self.wfile.write((b"," if i else b"") + json.dumps(name).encode("utf-8") + b':"')
                left = size
                while left > 0:
                    chunk = f.read(min(3 * 1024 * 1024, left))     # multiples of 3 bytes keep base64 aligned
                    if not chunk:
                        break
                    self.wfile.write(base64.b64encode(chunk))
                    left -= len(chunk)
                self.wfile.write(b'"')
            self.wfile.write(b"}}")
        finally:
            for _n, f, _s in opened:
                f.close()


class StudioServer(ThreadingHTTPServer):
    daemon_threads = True      # idle/speculative browser connections must never block other requests
    allow_reuse_address = True


def find_available_port(start_port):
    for port in range(start_port, start_port + 50):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
            if s.connect_ex(("127.0.0.1", port)) != 0:
                return port
    return start_port


def config_watcher(config_dir):
    """Report (only report) changes to files in the config folder. It does not sync anything."""
    last = {}
    first_pass = True
    while True:
        try:
            for root, _, files in os.walk(config_dir):
                for name in files:
                    if name.lower().endswith((".json", ".png", ".cfg")):
                        path = os.path.join(root, name)
                        mtime = os.path.getmtime(path)
                        if not first_pass and (path not in last or mtime > last[path]):
                            rel = os.path.relpath(path, config_dir)
                            print(f"[watch] {rel} changed on disk. The running game reloads it through its own file watcher "
                                  "(worldgen files are locked while a world is loaded).")
                        last[path] = mtime
        except OSError:
            pass
        first_pass = False
        time.sleep(1.5)


def parse_cfg(path):
    """Read the few values worth echoing from a BC export.cfg (informational only; nothing is rewritten)."""
    import re
    values = {}
    try:
        text = pathlib.Path(path).read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return values
    for key in ("World Size", "Seed", "Continent Size", "Mountains Amount", "Sea Level", "High Terrain"):
        pat = r"^\s*" + key.replace(" ", r"\s*") + r"\s*=\s*([^\r\n#;]+)"
        m = re.search(pat, text, re.IGNORECASE | re.MULTILINE)
        if m:
            values[key] = m.group(1).strip()
    return values


def cfg_number(text, key):
    """Value of `key = <number>` in a Better Continents export.cfg, or None."""
    import re
    m = re.search(r"^\s*" + key.replace(" ", r"\s*") + r"\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", text, re.IGNORECASE | re.MULTILINE)
    return float(m.group(1)) if m else None


def world_json_from_cfg(cfg_path):
    """world.json content (WorldRadius / EdgeSize / Layout) from an export.cfg's World Size and Edge Size, plus notes. None without a World Size.

    World Size is the world's radius in metres. Layout is "vanilla" for an export whose Override version is 11 (a world Better Continents made
    before 0.10 laid out the old way), else "scaled"."""
    import re
    try:
        text = pathlib.Path(cfg_path).read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return None, []
    radius = cfg_number(text, "World Size")
    if radius is None:
        return None, ["export.cfg has no World Size"]
    edge = cfg_number(text, "Edge Size")
    notes = []
    if edge is None:
        edge = bw_common.VANILLA_EDGE
        notes.append("export.cfg has no Edge Size; using 500")
    r, e, clamp_notes = bw_common.clamp_world_size(radius, edge)
    notes += clamp_notes
    layout = "scaled"
    ov = re.search(r"^\s*Override\s*version\s*=\s*(\d+)", text, re.IGNORECASE | re.MULTILINE)
    if ov and int(ov.group(1)) == 11:
        layout = "vanilla"
        notes.append("Override version 11: the world was laid out the old way, so Layout is \"vanilla\" (only the edge moves)")
    return {"WorldRadius": r if r != int(r) else int(r), "EdgeSize": e if e != int(e) else int(e), "Layout": layout}, notes


def cfg_bool(text, key):
    """Value of `key = true|false` in a Better Continents cfg, or None."""
    import re
    m = re.search(r"^\s*" + key.replace(" ", r"\s*") + r"\s*=\s*(true|false|1|0)\b", text, re.IGNORECASE | re.MULTILINE)
    return None if not m else m.group(1).lower() in ("true", "1")


def find_bc_cfg(folder):
    """The settings file of a folder: export.cfg first, then valtima-bc.cfg, then a BetterWorlds world export's own heightmap.cfg (bw_export), or None."""
    for n in BC_CFG_NAMES + (HEIGHTMAP_CFG,):
        if (pathlib.Path(folder) / n).is_file():
            return pathlib.Path(folder) / n
    return None


def write_locations_skip(out_dir, cfg_path):
    """BC's `Skip Default Locations` -> better_locations_config.json `skipDefaultLocations`, only when that file does not exist yet.
    No configVersion is written, so an older reading of the file keeps the placement filter off. Returns True when a file was written."""
    target = pathlib.Path(out_dir) / LOCATIONS_CONFIG
    try:
        text = pathlib.Path(cfg_path).read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return False
    skip = cfg_bool(text, "Skip Default Locations")
    if skip is None:
        return False
    if target.exists():
        print(f"   kept existing {target.name} (its skipDefaultLocations is not changed)")
        return False
    bw_common.save_json(target, {"skipDefaultLocations": skip}, overwrite=False)
    print(f"   wrote {target.name}: skipDefaultLocations = {str(skip).lower()} (from the cfg's Skip Default Locations)")
    return True


ALT_BIOMES_CONFIG = "altbiomes.json"
ALT_BIOME_MODES = {"random": "Random", "plantedonly": "PlantedOnly", "off": "Off"}


def cfg_section(text, suffix):
    """The keys of one section of a BepInEx-style cfg whose header ends with `suffix` (any case; "[08 BetterContinents.AltBiomes]"), the last line of a key
    winning; None without the section. The same reading as the game's ProjectImporter.CfgSection."""
    keys, inside = None, False
    for raw in text.split("\n"):
        line = raw.strip().lstrip("﻿")
        if line.startswith("["):
            close = line.find("]")
            inside = close > 0 and line[1:close].strip().lower().endswith(suffix.lower())
            if inside and keys is None:
                keys = {}
            continue
        if not inside or not line or line[0] in "#;":
            continue
        eq = line.find("=")
        if eq <= 0:
            continue
        name = line[:eq].strip()
        for k in list(keys):
            if k.lower() == name.lower():
                del keys[k]
        keys[name] = line[eq + 1:].strip()
    return keys


def _key(keys, name):
    return next((v for k, v in keys.items() if k.lower() == name.lower()), None)


def alt_biomes_from_cfg(text, notes):
    """altbiomes.json (a dict) from a Better Continents cfg's alt-biome section, or None when it says nothing BetterWorlds' defaults do not (the game's
    ProjectImporter.BcAltBiomeJson; matrix 5.10, 5.12-5.20): Mode (PlantedOnly above all), Fixed Seed, Chance / Amount Multiplier, Region Size Scale, Distance
    Scale, Min Sector Thickness, Mean Sector Height, Fix Neighbour Check, Overrides (text form) and Grid (WorldEdge or Vanilla; Better Continents' own config
    without it means WorldEdge, its default). A key at Better Continents' default is left to BetterWorlds' own. Numbers are clamped to altbiomes.json's ranges."""
    raw_bc = is_bc_config_text(text) and "## better continents world export" not in text.lower()
    keys = cfg_section(text, "BetterContinents.AltBiomes")
    if keys is None:
        if not raw_bc:
            return None
        keys = {}
    out, said = {}, []
    grid = _key(keys, "Grid")
    grid_text = grid.strip() if grid is not None else ("WorldEdge" if raw_bc else None)
    if grid_text is not None:
        g = {"worldedge": "WorldEdge", "vanilla": "Vanilla"}.get(grid_text.lower())
        if g is None:
            notes.append(f"alt biomes: the cfg's Grid '{grid_text}' is not WorldEdge or Vanilla; not carried")
        else:
            out["Grid"] = g
            said.append("Grid " + g + ("" if grid is not None else " (Better Continents' default; the cfg leaves it out)"))
    mode = _key(keys, "Mode")
    if mode is not None:
        m = ALT_BIOME_MODES.get(mode.replace(" ", "").lower())
        if m is None:
            notes.append(f"alt biomes: the cfg's Mode '{mode}' is not Random, PlantedOnly or Off; left to altbiomes.json's default")
        else:
            out["Mode"] = m
            said.append("Mode " + m)
    seed = _key(keys, "Fixed Seed")
    if seed is not None and seed.strip() and seed.strip().lower() != "world":
        out["FixedSeed"] = seed.strip()          # a number is used as it is; other text is hashed by the game like a world seed
        said.append("Fixed Seed " + seed.strip())
    for name, field, default, lo, hi in (("Chance Multiplier", "ChanceMultiplier", 1.0, 0.0, 10.0), ("Amount Multiplier", "AmountMultiplier", 1.0, 0.0, 10.0),
                                         ("Region Size Scale", "RegionSizeScale", 1.0, 0.1, 50.0), ("Distance Scale", "DistanceScale", 1.0, 0.0, 10.0),
                                         ("Min Sector Thickness", "MinSectorThickness", 0.0, 0.0, 20.0)):
        raw = _key(keys, name)
        if raw is None:
            continue
        v = _number(raw)
        if v is None:
            notes.append(f"alt biomes: {name} = '{raw}' is not a number; not carried")
            continue
        if v == default:
            continue
        out[field] = min(hi, max(lo, v))
        said.append(f"{name} {raw.strip()}")
    for name, field in (("Mean Sector Height", "MeanSectorHeight"), ("Fix Neighbour Check", "FixNeighbourCheck")):
        raw = _key(keys, name)
        if raw is None:
            continue
        if raw.strip().lower() not in ("true", "false"):
            notes.append(f"alt biomes: {name} = '{raw}' is not true or false; not carried")
        elif raw.strip().lower() == "true":
            out[field] = True
            said.append(name)
    overrides = _key(keys, "Overrides")
    if overrides and overrides.strip():
        out["Overrides"] = overrides.strip()      # Better Continents' text form, which altbiomes.json reads as it is
        said.append("Overrides")
    if not said:
        return None
    notes.append("alt biomes from the cfg into altbiomes.json: " + ", ".join(said))
    return out


_NUMBER = None


def _number(text):
    """A number as the game reads one (invariant culture, an exponent allowed), or None."""
    import re
    global _NUMBER
    _NUMBER = _NUMBER or re.compile(r"^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$")
    t = text.strip()
    return float(t) if _NUMBER.match(t) else None


def write_alt_biomes(out_dir, cfg_path):
    """Better Continents' alt-biome keys -> altbiomes.json (alt_biomes_from_cfg), only when that file does not exist yet. Without it a migrated world would run
    the game's random alt biomes even where Better Continents had them Off or planted only. Returns True when a file was written."""
    target = pathlib.Path(out_dir) / ALT_BIOMES_CONFIG
    try:
        text = pathlib.Path(cfg_path).read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return False
    notes = []
    data = alt_biomes_from_cfg(text, notes)
    for n in notes:
        print(f"   {n}")
    if data is None:
        return False
    if target.exists():
        print(f"   kept existing {target.name} (its alt-biome settings are not changed)")
        return False
    bw_common.save_json(target, data, overwrite=False)
    print(f"   wrote {target.name}: " + ", ".join(f"{k} = {v}" for k, v in data.items()))
    return True


# ---- PNG: just enough to read any picture the game reads (row by row, not interlaced) and to write 8-bit RGB -----------------------------------------------

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"


class PngError(Exception):
    pass


def png_chunks(data):
    """(type, payload) of each chunk of a PNG file; PngError when it is not one."""
    import struct
    if data[:8] != PNG_SIGNATURE:
        raise PngError("not a PNG file")
    pos, out = 8, []
    while pos + 8 <= len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + length]
        if len(body) < length:
            raise PngError("cut short")
        out.append((kind.decode("latin-1"), body))
        pos += 12 + length
        if kind == b"IEND":
            break
    return out


def png_texts(data):
    """The text chunks (tEXt, zTXt, iTXt) of a PNG file as (keyword, text); [] for a file that is not a PNG."""
    import zlib
    texts = []
    try:
        chunks = png_chunks(data)
    except PngError:
        return texts
    for kind, body in chunks:
        try:
            if kind == "tEXt":
                k, _, v = body.partition(b"\0")
                texts.append((k.decode("latin-1"), v.decode("latin-1")))
            elif kind == "zTXt":
                k, _, rest = body.partition(b"\0")
                texts.append((k.decode("latin-1"), zlib.decompress(rest[1:]).decode("latin-1")))
            elif kind == "iTXt":
                k, _, rest = body.partition(b"\0")
                flag = rest[0]
                rest = rest[2:]
                _, _, rest = rest.partition(b"\0")
                _, _, rest = rest.partition(b"\0")
                texts.append((k.decode("latin-1"), (zlib.decompress(rest) if flag else rest).decode("utf-8")))
        except (ValueError, IndexError, zlib.error, UnicodeDecodeError):
            continue
    return texts


def png_rgb_rows(data):
    """(width, height, rows): every row of a PNG as bytes of 8-bit R, G, B (grey as R = G = B, 16 bits rounded as the game's reader does, a palette's colours,
    alpha dropped). Not interlaced. PngError for anything else."""
    import struct
    import zlib
    chunks = png_chunks(data)
    if not chunks or chunks[0][0] != "IHDR":
        raise PngError("no header")
    w, h, depth, ctype, _, _, interlace = struct.unpack(">IIBBBBB", chunks[0][1])
    if interlace:
        raise PngError("an interlaced picture (save it without interlacing)")
    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}.get(ctype)
    if channels is None or w == 0 or h == 0:
        raise PngError("not a picture BetterWorlds reads")
    palette = next((b for k, b in chunks if k == "PLTE"), b"")
    if ctype == 3 and len(palette) < 3:
        raise PngError("a palette picture without its palette")
    raw = zlib.decompress(b"".join(b for k, b in chunks if k == "IDAT"))
    bits = channels * depth
    row_bytes = (w * bits + 7) // 8
    bpp = max(1, bits // 8)
    down16 = lambda c: ((c * 255) + 32895) >> 16
    prev = bytearray(row_bytes)
    rows = []
    pos = 0
    for _ in range(h):
        f = raw[pos]
        cur = bytearray(raw[pos + 1:pos + 1 + row_bytes])
        pos += 1 + row_bytes
        if len(cur) < row_bytes:
            raise PngError("the picture data is cut short")
        if f == 1:
            for i in range(bpp, row_bytes):
                cur[i] = (cur[i] + cur[i - bpp]) & 255
        elif f == 2:
            for i in range(row_bytes):
                cur[i] = (cur[i] + prev[i]) & 255
        elif f == 3:
            for i in range(row_bytes):
                cur[i] = (cur[i] + ((cur[i - bpp] if i >= bpp else 0) + prev[i]) // 2) & 255
        elif f == 4:
            for i in range(row_bytes):
                a = cur[i - bpp] if i >= bpp else 0
                b = prev[i]
                c = prev[i - bpp] if i >= bpp else 0
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                cur[i] = (cur[i] + (a if pa <= pb and pa <= pc else (b if pb <= pc else c))) & 255
        elif f != 0:
            raise PngError("an unknown row filter")
        prev = cur
        out = bytearray(3 * w)
        if depth == 16:
            for x in range(w):
                if ctype in (0, 4):
                    g = down16(cur[2 * channels * x] << 8 | cur[2 * channels * x + 1])
                    out[3 * x:3 * x + 3] = bytes((g, g, g))
                else:
                    o = 2 * channels * x
                    out[3 * x:3 * x + 3] = bytes(down16(cur[o + 2 * k] << 8 | cur[o + 2 * k + 1]) for k in range(3))
        elif depth == 8:
            if ctype == 2:
                out = cur
            elif ctype == 6:
                for x in range(w):
                    out[3 * x:3 * x + 3] = cur[4 * x:4 * x + 3]
            elif ctype in (0, 4):
                for x in range(w):
                    g = cur[channels * x]
                    out[3 * x:3 * x + 3] = bytes((g, g, g))
            else:
                last = len(palette) // 3 - 1
                for x in range(w):
                    e = min(cur[x], last)
                    out[3 * x:3 * x + 3] = palette[3 * e:3 * e + 3]
        else:
            mask, per = (1 << depth) - 1, 8 // depth
            last = len(palette) // 3 - 1
            for x in range(w):
                v = (cur[x // per] >> (8 - depth * (x % per + 1))) & mask
                if ctype == 3:
                    e = min(v, last)
                    out[3 * x:3 * x + 3] = palette[3 * e:3 * e + 3]
                else:
                    g = v * 255 // mask
                    out[3 * x:3 * x + 3] = bytes((g, g, g))
        rows.append(bytes(out))
    return w, h, rows


def png_write_rgb(w, h, rows):
    """An 8-bit RGB PNG of `rows` (bytes of R, G, B each)."""
    import struct
    import zlib

    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)
    raw = b"".join(b"\0" + bytes(r) for r in rows)
    return PNG_SIGNATURE + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b"")


# ---- the heights a Better Continents export's heightmap.png was made for (its tEXt record) -------------------------------------------------------------------

def heightmap_record(png_bytes):
    """(amount, sea level) from a heightmap.png's `BetterContinents` text chunk (BC10's HeightmapRecord), or None."""
    for key, text in png_texts(png_bytes):
        if key != "BetterContinents":
            continue
        amount = sea = None
        for part in text.split(";"):
            kv = part.split("=")
            if len(kv) != 2:
                continue
            v = _number(kv[1])
            if v is None:
                continue
            if kv[0].strip() == "Heightmap Amount":
                amount = v
            elif kv[0].strip() == "Sea Level Adjustment":
                sea = v
        if amount is not None and sea is not None:
            return amount, sea
    return None


def cfg_values(text):
    """A heightmap.cfg's keys (lower-case) -> values, as the game's MapCfg reads it (comments and section headers skipped, the last line of a key wins)."""
    values = {}
    for raw in text.split("\n"):
        line = raw.strip().lstrip("﻿")
        if not line or line[0] in "#;[":
            continue
        eq = line.find("=")
        if eq <= 0 or not line[:eq].strip():
            continue
        values[line[:eq].strip().lower()] = line[eq + 1:].strip()
    return values


def _fmt(v):
    return ("%.6g" % v) if v != int(v) else str(int(v))


def is_bc_config_text(text):
    """Better Continents' own BepInEx config (a [.. BetterContinents.*] section or a key only it has), as opposed to a world export's or a BetterWorlds cfg."""
    import re
    return bool(re.search(r"^\s*\[[^\]\r\n]*BetterContinents\.", text, re.MULTILINE)
                or re.search(r"^\s*(Heightmap File|Biomemap File|Selected Preset|Config Version)\s*=", text, re.MULTILINE | re.IGNORECASE))


def cfg_additions(cfg_text, record, raw_bc, cold_scale=None):
    """The lines a migrated heightmap.cfg gets (the game's import rules) and the notes: a raw Better Continents config gets BC10's meaning of the keys it leaves
    out (Mountains Allowed At Center = false, Map Edge Drop-off = true); a cfg without a Heightmap Amount / Sea Level Adjustment takes the heightmap's record; a
    cold map taken from the export's sources/ brings its Coldmap Scale. A cfg that reads the heights at other values than the record keeps them, with a warning."""
    values = cfg_values(cfg_text)
    add, notes = [], []
    if raw_bc:
        for key, value in (("Mountains Allowed At Center", "false"), ("Map Edge Drop-off", "true")):
            if key.lower() not in values:
                add.append(f"{key} = {value}")
                notes.append(f"{key} = {value} (Better Continents' meaning of a missing key)")
    if record is not None:
        amount, sea = record
        cfg_amount = _number(values.get("heightmap amount", "")) if "heightmap amount" in values else None
        if cfg_amount is None and "default heightmap amount" in values:
            cfg_amount = _number(values["default heightmap amount"])
        cfg_sea = _number(values["sea level adjustment"]) if "sea level adjustment" in values else None
        if cfg_amount is None:
            add.append(f"Heightmap Amount = {_fmt(amount)}")
            notes.append(f"Heightmap Amount {_fmt(amount)} from heightmap.png's record")
            cfg_amount = amount
        if cfg_sea is None:
            add.append(f"Sea Level Adjustment = {_fmt(sea)}")
            notes.append(f"Sea Level Adjustment {_fmt(sea)} from heightmap.png's record")
            cfg_sea = sea
        if abs(cfg_amount - amount) >= 1e-4 or abs(cfg_sea - sea) >= 1e-4:
            notes.append(f"WARNING: heightmap.png was made by a Better Continents world export for Heightmap Amount {_fmt(amount)} and Sea Level Adjustment {_fmt(sea)}, "
                         f"but the cfg reads it at Heightmap Amount {_fmt(cfg_amount)} and Sea Level Adjustment {_fmt(cfg_sea)}, so its land is not at the heights it was made for")
    if cold_scale is not None and "coldmap scale" not in values:
        add.append(f"Coldmap Scale = {_fmt(cold_scale)}")
        notes.append(f"Coldmap Scale {_fmt(cold_scale)} from sources/bc-settings.txt")
    return add, notes


# ---- biomemap.txt: Better Continents' biome legend -> biomemap_names.json and BetterWorlds' colours (the game's BcBiomeMapImport, the same rules) --------------

BIOME_VANILLA = [("None", 0x000000), ("Meadows", 0x00FF00), ("BlackForest", 0x007F00), ("Swamp", 0x7F7F00), ("Mountain", 0xFFFFFF), ("Plains", 0xFFFF00),
                 ("Mistlands", 0x7F7F7F), ("AshLands", 0xFF0000), ("DeepNorth", 0x00FFFF), ("Ocean", 0x0000FF)]
BIOME_BY_NUMBER = {0: "None", 1: "Meadows", 2: "Swamp", 4: "Mountain", 8: "BlackForest", 16: "Plains", 32: "AshLands", 64: "DeepNorth", 256: "Ocean", 512: "Mistlands"}
# Better Continents' export colours for the biomes Expand World Data adds (ImageMapBiome.AddedBiomeColors)
BIOME_ADDED_COLOURS = [0xFF00FF, 0x004488, 0x4477FF, 0x44FF77, 0x770044, 0xFF4477, 0x8811CC, 0xCC88EE, 0xCCEE77, 0x88EEDD, 0x88FF11, 0xFF8811,
                       0x00AABB, 0x00BB55, 0xBB4433, 0x445544, 0xEE9999, 0x3300AA, 0xDD00AA, 0x55BB33, 0x110055, 0xBB9944, 0x00FFAA]
# the 32 alt-biome colours (AltBiomePalette), which a biome map reads as alt biomes
ALT_BIOME_COLOURS = [0xFF969C, 0xF2A300, 0xF8E1B6, 0xDDA776, 0x2D4613, 0xADFFDA, 0xE5C54B, 0xC2185B, 0x6EC03D, 0xCCFFAC, 0x2C7B76, 0x6F5E32, 0x9D6C4B, 0x5A5264,
                     0x004754, 0x4A5CB6, 0xB1332D, 0x6E2143, 0x382B41, 0x95B17E, 0x93C7BC, 0x5AAAC2, 0xB697AF, 0xCC605F, 0xFF7622, 0x671E07, 0xA9AE34, 0xD99FE8,
                     0x472577, 0x8A7FDB, 0xD56EBB, 0x8E2F8E]


def biome_vanilla_name(name):
    """(canonical name or None, was a number): a game biome a legend name means (any case, "Black Forest" / "deep_north" too, a number of the game's)."""
    import re
    name = name.strip()
    for v, _ in BIOME_VANILLA:
        if v.lower() == name.lower():
            return v, False
    if re.match(r"^[+-]?\d+$", name) and -2 ** 31 <= int(name) < 2 ** 31:
        return BIOME_BY_NUMBER.get(int(name)), True
    loose = "".join(c for c in name if c not in " _-")
    if loose and loose != name:
        return biome_vanilla_name(loose)
    return None, False


def legend_colour(text):
    """BC10's strict legend colour: hex (3, 4, 6 or 8 digits, '#' optional, alpha dropped) or 3-4 comma-separated numbers 0-255. 0xRRGGBB or None."""
    import re
    import string
    text = text.strip()
    split = text.split(",")
    if len(split) == 1:
        h = text[1:] if text.startswith("#") else text
        if not h or any(c not in string.hexdigits for c in h):
            return None
        if len(h) in (3, 4):
            h = h[0] * 2 + h[1] * 2 + h[2] * 2
        elif len(h) == 8:
            h = h[:6]
        elif len(h) != 6:
            return None
        return int(h, 16)
    if len(split) < 3:
        return None
    parts = [0, 0, 0, 255]
    for i in range(min(len(split), 4)):
        s = split[i].strip()
        if not re.match(r"^[+-]?\d+$", s) or not 0 <= int(s) <= 255:
            return None
        parts[i] = int(s)
    return parts[0] << 16 | parts[1] << 8 | parts[2]


def biome_legend_parse(text):
    """BC10's biome legend: {"colors": [[key, is_vanilla, rgb]], "unresolved": [[name, rgb]], "errors": [..]}. Lines joined with '|' and split there; '#' and
    blank lines skipped; "name: colour" with exactly one ':'; a game biome listed again keeps its place and takes its last colour; an empty legend is the default."""
    legend = {"colors": [], "unresolved": [], "errors": []}

    def put(key, vanilla, rgb):
        for e in legend["colors"]:
            if e[0].lower() == key.lower():
                e[2] = rgb
                return
        legend["colors"].append([key, vanilla, rgb])
    for raw in (piece for line in (text or "").replace("\r\n", "\n").split("\n") for piece in line.split("|")):
        probe = raw.strip().lstrip("﻿​").strip()
        if not probe or probe[0] == "#":
            continue
        line = raw.strip()
        s = line.split(":")
        if len(s) != 2:
            legend["errors"].append(f"'{line}' is not 'name: colour'")
            continue
        vanilla, number = biome_vanilla_name(s[0])
        rgb = legend_colour(s[1])
        if rgb is None:
            if vanilla is not None:
                legend["errors"].append(f"'{line}': not a colour, {vanilla}'s default colour is used")
                put(vanilla, True, dict(BIOME_VANILLA)[vanilla])
            else:
                legend["errors"].append(f"'{line}': not a colour, skipped")
            continue
        if vanilla is not None:
            put(vanilla, True, rgb)
        elif number or not s[0].strip():
            legend["errors"].append(f"'{line}': '{s[0].strip()}' names no biome that can be read without Expand World Data's numbering; its colour reads as None")
            legend["unresolved"].append([s[0].strip(), rgb])
        else:
            put(s[0].strip(), False, rgb)
    if not legend["colors"]:
        for v, rgb in BIOME_VANILLA:
            put(v, True, rgb)
    return legend


def _black(rgb):
    return (rgb >> 16 & 255) < 8 and (rgb >> 8 & 255) < 8 and (rgb & 255) < 8


def _dist_sq(a, b):
    return ((a >> 16 & 255) - (b >> 16 & 255)) ** 2 + ((a >> 8 & 255) - (b >> 8 & 255)) ** 2 + ((a & 255) - (b & 255)) ** 2


def biome_colour_reserved(rgb):
    """A colour an EWD biome may not have (the game's BcBiomeMapImport.IsReserved = the Studio's rule): near black, or within 20 RGB units of a base or alt-biome colour."""
    rgb &= 0xFFFFFF
    return (_black(rgb) or any(v and _dist_sq(rgb, v) <= 400 for _, v in BIOME_VANILLA)
            or any(_dist_sq(rgb, a) <= 400 for a in ALT_BIOME_COLOURS))


def _near_used(used, rgb):
    """Within 3 RGB units of a colour another EWD biome already has."""
    return any(_dist_sq(u, rgb) < 9 for u in used)


def biome_legend_plan(legend):
    """(output colours in legend order, [(EWD name, rgb)], why the picture must be recoloured or None)."""
    out, ewd, reasons, used = [], [], [], set()
    vanilla = dict(BIOME_VANILLA)
    for key, is_vanilla, rgb in legend["colors"]:
        if is_vanilla:
            bw = vanilla[key]
            out.append(bw)
            if (not _black(rgb)) if key == "None" else rgb != bw:
                reasons.append(f"{key} is {rgb:06X}, BetterWorlds' {bw:06X}")
            continue
        c = rgb & 0xFFFFFF
        if biome_colour_reserved(c) or _near_used(used, c):
            c = next((a for a in BIOME_ADDED_COLOURS if not biome_colour_reserved(a) and not _near_used(used, a)), None)
            if c is None:
                c = next((r << 16 | g << 8 | b for r in range(0x10, 0x100, 0x20) for g in range(0x10, 0x100, 0x20) for b in range(0x10, 0x100, 0x20)
                          if not biome_colour_reserved(r << 16 | g << 8 | b) and not _near_used(used, r << 16 | g << 8 | b)), 0x808080)
            reasons.append(f"{key}'s colour {rgb:06X} is taken on BetterWorlds' biome map, it becomes {c:06X}")
        used.add(c)
        out.append(c)
        ewd.append((key, c))
    missing = [v for v, _ in BIOME_VANILLA if not any(e[1] and e[0] == v for e in legend["colors"])]
    if missing:
        reasons.append("the legend leaves out " + ", ".join(missing) + " (Better Continents reads their colours as the nearest it lists)")
    for name, rgb in legend["unresolved"]:
        if not _black(rgb):
            reasons.append(f"'{name}' ({rgb:06X}) reads as None")
    return out, ewd, ("; ".join(reasons) if reasons else None)


def biome_map_colour(legend, output, rgb):
    """BC10's reading of a pixel colour: the output colour of the nearest legend colour (the first of those as near); an unknown name's colour is None (black)."""
    r, g, b = rgb >> 16 & 255, rgb >> 8 & 255, rgb & 255

    def dist(c):
        return ((c >> 16 & 255) - r) ** 2 + ((c >> 8 & 255) - g) ** 2 + ((c & 255) - b) ** 2
    best, best_out = None, 0
    for i, (_, _, c) in enumerate(legend["colors"]):
        d = dist(c)
        if best is None or d < best:
            best, best_out = d, output[i]
    for _, c in legend["unresolved"]:
        if dist(c) < best:
            best, best_out = dist(c), 0
    return best_out


def convert_biome_map(png_bytes, legend_text):
    """(new biomemap.png bytes or None, biomemap_names.json dict or None, notes): the game's BcBiomeMapImport.Convert. A picture that cannot be read is kept."""
    legend = biome_legend_parse(legend_text)
    notes = ["biomemap.txt: " + e for e in legend["errors"]]
    output, ewd, reason = biome_legend_plan(legend)
    names = {"version": 1, "biomes": [{"rgb": [c >> 16 & 255, c >> 8 & 255, c & 255], "name": n} for n, c in ewd]} if ewd else None
    if names:
        notes.append("the Expand World Data biome(s) " + ", ".join(f"{n} {c:06X}" for n, c in ewd) + " go into biomemap_names.json")
    if reason is None:
        return None, names, notes
    try:
        w, h, rows = png_rgb_rows(png_bytes)
    except (PngError, ValueError, IndexError) as e:
        notes.append(f"biomemap.png could not be recoloured ({e}); it is used as it is, read with BetterWorlds' colours")
        return None, names, notes
    if w * h > 4_000_000:
        print(f"   recolouring biomemap.png ({w} x {h} px) in Python: this can take a few minutes")
    cache, out_rows = {}, []
    for row in rows:
        out = bytearray(len(row))
        for x in range(0, len(row), 3):
            c = row[x] << 16 | row[x + 1] << 8 | row[x + 2]
            o = cache.get(c)
            if o is None:
                o = cache[c] = biome_map_colour(legend, output, c)
            out[x], out[x + 1], out[x + 2] = o >> 16 & 255, o >> 8 & 255, o & 255
        out_rows.append(out)
    notes.append(f"biomemap.png recoloured to BetterWorlds' colours by Better Continents' nearest-colour rule ({len(cache)} colour(s) in the picture): {reason}")
    return png_write_rgb(w, h, out_rows), names, notes


# Better Continents' other maps (picture, legend): in the folder, else in its sources/ (the location exclusion mask, which an export keeps only there, also as nospawns.png)
BC_OTHER_MAPS = [("paintmap.png", "paintmap.txt"), ("mossmap.png", None), ("terrainmap.png", "terrainmap.txt"), ("spawnmap.png", "spawnmap.txt"),
                 ("vegetationmap.png", "vegetationmap.txt"), ("no_spawns_mask.png", None)]


def find_bc_map(folder, name):
    """The picture of one of BC_OTHER_MAPS (or coldmap.png) in a Better Continents folder: its own, else in sources/; None."""
    for d in (pathlib.Path(folder), pathlib.Path(folder) / "sources"):
        if (d / name).is_file():
            return d / name
        if name == "no_spawns_mask.png" and (d / "nospawns.png").is_file():
            return d / "nospawns.png"
    return None


def sources_coldmap_scale(folder):
    """The "Coldmap scale X" line of an export's sources/bc-settings.txt (a decimal comma read too), or None."""
    import re
    try:
        for line in (pathlib.Path(folder) / "sources" / "bc-settings.txt").read_text(encoding="utf-8", errors="ignore").splitlines():
            m = re.match(r"^\s*Coldmap scale\s+(-?[0-9]+(?:[.,][0-9]+)?)\s*$", line, re.IGNORECASE)
            if m:
                v = float(m.group(1).replace(",", "."))
                if 0 <= v <= 100:
                    return v
    except OSError:
        pass
    return None


def write_heightmap_cfg(out_dir, cfg_path, legacy=None, cold_from_sources=False):
    """Copy the BC settings file to out_dir/heightmap.cfg, its keys unchanged, plus the lines the game's import adds (cfg_additions: a raw Better Continents
    config's meaning of missing keys, the heightmap's record, a cold map's scale from sources/). Never overwrites. Returns True when a file was written."""
    target = pathlib.Path(out_dir) / HEIGHTMAP_CFG
    text = pathlib.Path(cfg_path).read_text(encoding="utf-8", errors="ignore")
    record = heightmap_record((pathlib.Path(legacy) / "heightmap.png").read_bytes()) if legacy and (pathlib.Path(legacy) / "heightmap.png").is_file() else None
    raw_bc = pathlib.Path(cfg_path).name.lower() not in ("export.cfg", HEIGHTMAP_CFG) and is_bc_config_text(text)     # a BetterWorlds heightmap.cfg already means what it says
    cold = sources_coldmap_scale(legacy) if legacy and cold_from_sources else None
    if target.exists():
        print(f"   kept existing {target.name}")
        _, notes = cfg_additions(target.read_text(encoding="utf-8", errors="ignore"), record, False)
        for n in notes:
            if n.startswith("WARNING"):
                print(f"   {n}")
        return False
    add, notes = cfg_additions(text, record, raw_bc, cold if cold_from_sources else None)
    if cold_from_sources and cold is None and "coldmap scale" not in cfg_values(text):
        add.append("Coldmap Scale = 10")
        notes.append("Coldmap Scale 10 (Better Continents' default; sources/bc-settings.txt names none)")
    if not add:
        shutil.copy2(cfg_path, target)                   # byte for byte
    else:
        original = pathlib.Path(cfg_path).read_bytes()
        nl = b"\r\n" if b"\r\n" in original else b"\n"
        if original and not original.endswith(b"\n"):
            original += nl
        target.write_bytes(original + b"".join(a.encode("utf-8") + nl for a in add))
    print(f"   copied {pathlib.Path(cfg_path).name} -> {target.name}" + (" + " + ", ".join(add) if add else ""))
    for n in notes:
        print(f"   {n}")
    return True


def write_record_cfg(out_dir, legacy):
    """A folder without a BC cfg whose heightmap.png is a world export's: a heightmap.cfg with the heights it was made for (its record). Never overwrites."""
    target = pathlib.Path(out_dir) / HEIGHTMAP_CFG
    hm = pathlib.Path(legacy) / "heightmap.png"
    record = heightmap_record(hm.read_bytes()) if hm.is_file() else None
    if record is None:
        return False
    if target.exists():
        print(f"   kept existing {target.name} (heightmap.png was made for Heightmap Amount {_fmt(record[0])}, Sea Level Adjustment {_fmt(record[1])})")
        return False
    target.write_text(f"## The heights heightmap.png was exported for (its record)\nHeightmap Amount = {_fmt(record[0])}\nSea Level Adjustment = {_fmt(record[1])}\n", encoding="utf-8")
    print(f"   wrote {target.name}: Heightmap Amount {_fmt(record[0])}, Sea Level Adjustment {_fmt(record[1])} (heightmap.png's record)")
    return True


def bc_extra_files(legacy):
    """(source path, target name) of the Better Continents files the game's import also takes: the paint, moss, terrain, spawn and vegetation maps and the location
    exclusion mask (in the folder, else in its sources/), each with the legend beside it, and a world's own cold map from sources/ when the folder has none."""
    legacy = pathlib.Path(legacy)
    extra = []
    for name, legend in BC_OTHER_MAPS:
        src = find_bc_map(legacy, name)
        if src is None:
            continue
        extra.append((src, name))
        if legend and (src.parent / legend).is_file():
            extra.append((src.parent / legend, legend))
    if not (legacy / "coldmap.png").is_file() and (legacy / "sources" / "coldmap.png").is_file():
        extra.append((legacy / "sources" / "coldmap.png", "coldmap.png"))
    return extra


def write_world_json(out_dir, cfg_path):
    """Write out_dir/world.json from export.cfg. Never overwrites. Returns True when a file was written."""
    target = pathlib.Path(out_dir) / bw_common.WORLD_FILE
    if target.exists():
        print(f"   kept existing {target.name}")
        return False
    data, notes = world_json_from_cfg(cfg_path)
    for n in notes:
        print(f"   note: {n}")
    if data is None:
        print("   world.json not written: a new world would be vanilla size (10000 / 500)")
        return False
    bw_common.save_json(target, data, overwrite=False)
    print(f"   wrote {target.name}: radius {data['WorldRadius']} m + edge {data['EdgeSize']} m ({data['Layout']}); "
          "it sets the size of worlds created from now on and only belongs in the templates folder")
    if data["WorldRadius"] + data["EdgeSize"] > 65500:
        print("   note: beyond 65.5 km the save uses an extended sector scheme; this needs an in-game check")
    return True


def migrate_legacy_world(legacy_path, output_path=None):
    """Copy the real map files of a Better Continents world into `output_path`, with the game's import rules (0.11.2): Better Continents' other maps with their
    legends (also from the export's sources/), biomemap.txt's Expand World Data biomes into biomemap_names.json (and a picture in custom colours recoloured to
    BetterWorlds' palette), the alt-biome keys into altbiomes.json, the heightmap's record into heightmap.cfg, a raw Better Continents config's meaning of the keys it
    leaves out.

    Nothing else is invented: no layers, routes, lakes or weather are written, and existing files are never overwritten. world.json is made from export.cfg's
    World Size / Edge Size (the size of worlds created from the templates).
    """
    legacy = pathlib.Path(legacy_path).expanduser().resolve()
    if not legacy.is_dir():
        print(f"Error: legacy world directory '{legacy}' does not exist.", file=sys.stderr)
        return False
    out = pathlib.Path(output_path).expanduser().resolve() if output_path else legacy

    cfg = find_bc_cfg(legacy)
    present = [n for n in MIGRATABLE_FILES if n not in BC_CFG_NAMES and (legacy / n).is_file()]
    extra = bc_extra_files(legacy)
    cold_from_sources = any(name == "coldmap.png" for _, name in extra)
    print("=" * 65)
    print(" BetterWorlds - Better Continents world import")
    print(f" Source:      {legacy}")
    print(f" Destination: {out}")
    print("=" * 65)
    if not present and not extra and cfg is None:
        print("No heightmap.png / biomemap.png / placements.bcp / export.cfg found in the source folder - nothing to import.")
        return False
    if cfg is not None:
        for k, v in parse_cfg(cfg).items():
            print(f"   {k}: {v}")

    # biomemap.txt beside biomemap.png: the EWD names, and a recoloured picture when the legend's colours are not BetterWorlds'
    new_biome = names = None
    own_names = legacy / "biomemap_names.json"
    if (legacy / "biomemap.png").is_file() and own_names.is_file():
        present.append("biomemap_names.json")            # a BetterWorlds folder: its own names belong to its picture
        if (legacy / "biomemap.txt").is_file():
            print("   biomemap.txt not used: this folder has its own biomemap_names.json")
    elif (legacy / "biomemap.png").is_file() and (legacy / "biomemap.txt").is_file():
        new_biome, names, notes = convert_biome_map((legacy / "biomemap.png").read_bytes(), (legacy / "biomemap.txt").read_text(encoding="utf-8", errors="ignore"))
        for n in notes:
            print(f"   {n}")

    in_place = out == legacy
    out.mkdir(parents=True, exist_ok=True)
    copied = skipped = 0
    if in_place:
        print("Source and destination are the same folder: the files are already in place; none was copied.")
        for n in present:
            print(f"   found {n}")
        if new_biome is not None:
            print("   biomemap.png is not recoloured in place (existing files are never overwritten): run again with --output DIR for a recoloured copy")
    else:
        for n in present:
            dst = out / n
            if dst.exists():
                print(f"   kept existing {n}")
                skipped += 1
                continue
            if n == "biomemap.png" and new_biome is not None:
                dst.write_bytes(new_biome)
                print("   wrote biomemap.png (recoloured)")
            else:
                shutil.copy2(legacy / n, dst)
                print(f"   copied {n}")
            copied += 1
    for src, name in extra:
        dst = out / name
        if dst.exists() or (in_place and src == dst):
            if src != dst:
                print(f"   kept existing {name}")
                skipped += 1
            continue
        shutil.copy2(src, dst)
        print(f"   copied {src.relative_to(legacy)} -> {name}")
        copied += 1
    if names is not None:
        target = out / "biomemap_names.json"
        if target.exists():
            print("   kept existing biomemap_names.json")
            skipped += 1
        else:
            bw_common.save_json(target, names, overwrite=False)
            print("   wrote biomemap_names.json: " + ", ".join(b["name"] for b in names["biomes"]))
            copied += 1
    if cfg is not None:
        if write_heightmap_cfg(out, cfg, legacy, cold_from_sources):
            copied += 1
        else:
            skipped += 1
        write_locations_skip(out, cfg)
        write_alt_biomes(out, cfg)
        write_world_json(out, cfg)
    elif write_record_cfg(out, legacy):
        copied += 1
    print("-" * 65)
    print(f"Done: {copied} copied, {skipped} kept. Put heightmap.png (+ the .cfg) in BepInEx/config/BetterWorlds/ or the world's own folder; world.json only in BepInEx/config/BetterWorlds/ (it applies to worlds created afterwards).")
    print("Terrain, lakes, routes etc. are NOT converted - design those in the Studio.")
    return True


def cmd_list_targets(as_json=False):
    disc = bw_targets.discover()
    if as_json:
        print(json.dumps(disc, indent=2))
        return 0
    ts = disc["targets"]
    if not ts:
        print("No game, profile or server folders found.")
        print("Add one with:  betterworlds.py --add-target <folder that contains BepInEx>")
        return 0
    print(f"{'ID':<22} {'KIND':<13} {'BETTERWORLDS':<14} NAME")
    for t in ts:
        bw = t["betterWorlds"]
        state = ("v" + bw["version"] if bw["version"] else "installed") if bw["installed"] else "not installed"
        mark = " *" if t["id"] == disc["defaultId"] else ""
        print(f"{t['id']:<22} {t['kind']:<13} {state:<14} {t['name']}{mark}")
        print(f"{'':<22} {t['configDir']}")
        for w in t["worlds"]:
            print(f"{'':<22}   world {w['key']}  \"{w['name']}\"  modified {w['modified']}")
    print("\n* = default target.  Use the ID or the name with --target.")
    return 0


def cmd_install(src, target_ref, world_ref):
    try:
        files, text, binary, skipped = bw_targets.payload_from_source(src)
        if skipped:
            print("Skipped (not a BetterWorlds config file): " + ", ".join(skipped))
        t = bw_targets.find_target(target_ref)
        dest = bw_targets.world_ref_to_dest(t, world_ref)
        if dest.startswith("world:") and ("world.json" in files or "world.json" in text):
            # A Studio export always carries world.json. The API refuses it for a world; here the rest of the export is still installed.
            files.pop("world.json", None)
            text.pop("world.json", None)
            print("Skipped world.json: " + bw_targets.WORLD_JSON_REFUSAL + ".")
        res = bw_targets.install(t["id"], dest, files, text, binary)
    except bw_targets.TargetError as e:
        print(f"Error: {e}", file=sys.stderr)
        return 1
    print(f"Installed {len(res['written'])} file(s) into {t['name']} [{t['kind']}] -> {dest}")
    for w in res["written"]:
        print("   " + w)
    if res["backupDir"]:
        print(f"Previous versions saved in {res['backupDir']}")
    for w in res["warnings"]:
        print("WARNING: " + w)
    return 0


def cmd_add_target(path):
    try:
        t = bw_targets.add_custom(path)
    except bw_targets.TargetError as e:
        print(f"Error: {e}", file=sys.stderr)
        return 1
    print(f"Added {t['id']}  {t['root']}")
    return 0


def main():
    ap = argparse.ArgumentParser(description="BetterWorlds Studio launcher and Better Continents map importer")
    ap.add_argument("--config", "-c", help="BepInEx/config/BetterWorlds folder to watch (default: auto-detect)")
    ap.add_argument("--port", type=int, default=DEFAULT_PORT, help=f"Preferred port (default {DEFAULT_PORT})")
    ap.add_argument("--no-browser", action="store_true", help="Do not open a browser window")
    ap.add_argument("--list-targets", action="store_true", help="List the game / profile / server folders a world can be sent to")
    ap.add_argument("--json", action="store_true", help="With --list-targets: print JSON")
    ap.add_argument("--install", metavar="SRC", help="Install a Studio export (export.zip, bundle.json or a folder) into --target")
    ap.add_argument("--target", metavar="ID_OR_NAME", help="Target for --install (see --list-targets)")
    ap.add_argument("--world", metavar="KEY_OR_NAME", help="With --install: install into this existing world instead of the templates")
    ap.add_argument("--add-target", metavar="PATH", help="Remember a folder that contains BepInEx (a custom target)")
    ap.add_argument("--migrate", metavar="LEGACY_DIR", help="Import map files from a Better Continents world folder")
    ap.add_argument("--output", metavar="DIR", help="Destination folder for --migrate (default: in place, no changes)")
    args = ap.parse_args()

    root = install_root()
    if root is not None and not os.environ.get(bw_targets.PROFILE_ENV):
        os.environ[bw_targets.PROFILE_ENV] = str(root)          # bw_targets.Env picks it up: this profile is the default target

    if args.list_targets:
        sys.exit(cmd_list_targets(args.json))
    if args.add_target:
        sys.exit(cmd_add_target(args.add_target))
    if args.install:
        if not args.target:
            ap.error("--install needs --target (see --list-targets)")
        sys.exit(cmd_install(args.install, args.target, args.world))
    if args.world or args.target:
        ap.error("--target / --world only work together with --install")

    if args.migrate:
        sys.exit(0 if migrate_legacy_world(args.migrate, args.output) else 1)

    config_dir = resolve_config_dir(args.config, root)
    port = find_available_port(args.port)
    url = f"http://localhost:{port}/index.html"
    server = StudioServer(("127.0.0.1", port), StudioHandler)
    threading.Thread(target=server.serve_forever, daemon=True).start()

    print("=" * 65)
    print(" BetterWorlds Studio launcher")
    print(f" Platform: {sys.platform}  |  Python: {sys.version.split()[0]}")
    print("=" * 65)
    print(f"Studio server: {url}   (serves {TOOLS_DIR})")
    if root is not None:
        print(f"Installed in: {root}  (Send to Game / Load from Game offer this profile first)")
    if os.path.isdir(config_dir):
        print(f"Watching (report-only): {config_dir}")
        threading.Thread(target=config_watcher, args=(config_dir,), daemon=True).start()
    else:
        print(f"Config folder not found ({config_dir}); not watching. Use --config <path to BepInEx/config/BetterWorlds>.")
    print("Send to Game: the Studio can install straight into your mod-manager profiles (see --list-targets).")
    print("Press Ctrl+C to stop.")

    if not args.no_browser:
        try:
            webbrowser.open(url)
        except Exception:
            pass
    try:
        while True:
            time.sleep(1.0)
    except KeyboardInterrupt:
        print("\nBetterWorlds Studio stopped.")
        server.shutdown()


if __name__ == "__main__":
    main()
