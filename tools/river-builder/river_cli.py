#!/usr/bin/env python3
"""
BetterWorlds River CLI - inspect, validate, profile, smooth and convert rivers.json (rivers and streams).

rivers.json is a WORLDGEN file (it shapes the terrain). Every Y in it is ABSOLUTE world Y in metres (sea level = 30); coordinates are
world metres, +Z north, centre 0,0. `width` is the full width of the water at its surface. There is NO smoothing in the game: the carve is
piecewise linear between points, so give a point about every 8 to 16 m on a bend (or run `smooth`).

Commands: info, validate, profile, smooth, compact, expand, from-lines, normalize.   (stdlib only)

The validation here is the SAME specification the game (RiverValidation, C#) and the Studio page (river_carve.js / river_validate.js) follow;
`validate --json` prints the machine-readable list.

Ground checks (bed-above-ground, max-cut, overhang, mouth-not-sea) need heights. Here they use heightmap.png + heightmap.cfg, which is the map
BEFORE Lands' profile (lands.json) and before the mountains and the terrain delta run in the game: treat them as a close estimate, not as
the final ground. Without --heightmap they are skipped (and the output says so).
"""

import argparse
import array
import json
import math
import pathlib
import re
import struct
import sys
import zlib

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import bw_common  # noqa: E402

SEA = 30.0
MAX_RIVERS = 512
MAX_POINTS_RIVER = 2048
MAX_POINTS_TOTAL = 60000
MERGE_M = 2.0
ID_RE = re.compile(r"[A-Za-z0-9._-]{1,40}")        # always used with fullmatch ('$' would also accept a trailing newline)
DEFAULT_TOTAL_RADIUS = 102000.0                    # the largest world.json can ask for (100000 + 2000), used when the world is unknown

# (key, kind, default, lo, hi) in the order the writers print them
SETTINGS = (
    ("RiverDepth", "num", 3.0, 1.0, 10.0),
    ("RiverWidth", "num", 24.0, 8.0, 200.0),
    ("StreamWidth", "num", 4.0, 1.0, 30.0),
    ("RiverBankRun", "num", 2.5, 1.0, 8.0),
    ("StreamBankRun", "num", 2.0, 1.0, 8.0),
    ("StreamDepth", "num", 0.6, 0.2, 3.0),
    ("FallSlope", "num", 1.0, 0.3, 5.0),
    ("MaxCut", "num", 12.0, 0.0, 60.0),
    ("ClearBeds", "bool", True, None, None),
    ("BedShore", "num", 2.0, 0.0, 10.0),
    ("MapRivers", "bool", True, None, None),
)
SETTING_DEFAULTS = {k: d for (k, _t, d, _lo, _hi) in SETTINGS}

# ------------------------------------------------------------------------------------------------------------------------------
#  JSON reading that keeps duplicate keys (Python's json.load would silently keep the last one)
# ------------------------------------------------------------------------------------------------------------------------------


class JObj:
    """A JSON object as its (key, value) pairs in file order, so duplicate keys (also in other casing) stay visible."""
    __slots__ = ("pairs",)

    def __init__(self, pairs):
        self.pairs = pairs


def _collapse(pairs):
    """The game reads the file with Newtonsoft's JObject, where a key repeated EXACTLY replaces the earlier value (the last wins, no warning, the first position is kept);
    only keys that differ in case stay separate (the first of those wins on read, and the validation reports the second as dup-key)."""
    seen, out = {}, []
    for k, v in pairs:
        if k in seen:
            out[seen[k]] = (k, v)
        else:
            seen[k] = len(out)
            out.append((k, v))
    return JObj(out)


def parse_text(text):
    """json.loads with objects as JObj. Accepts NaN / Infinity / -Infinity tokens like the game's reader."""
    return json.loads(text, object_pairs_hook=_collapse)


def to_jobj(v):
    """Plain dict/list tree -> JObj tree (so validate_data accepts data that did not come from parse_text)."""
    if isinstance(v, dict):
        return JObj([(k, to_jobj(x)) for k, x in v.items()])
    if isinstance(v, list):
        return [to_jobj(x) for x in v]
    return v


def fold(s):
    """ASCII-only lower case (what OrdinalIgnoreCase means for the keys of this format)."""
    return "".join(chr(ord(c) + 32) if "A" <= c <= "Z" else c for c in s)


def trim(s):
    return s.strip(" \t\n\r\v\f")


def is_num(v):
    """A finite JSON number (not a bool, not NaN / Infinity, not an int too large for a double)."""
    if isinstance(v, bool) or not isinstance(v, (int, float)):
        return False
    try:
        return math.isfinite(float(v))
    except OverflowError:
        return False


def clamp(v, lo, hi):
    return lo if v < lo else (hi if v > hi else v)


def g(v):
    return f"{v:g}"


def utf16_prefix(s, n):
    """The first n UTF-16 code units (what a .NET / JavaScript string truncation keeps)."""
    if len(s) <= n:
        return s
    b = s.encode("utf-16-le", "surrogatepass")
    if len(b) <= 2 * n:
        return s
    return b[: 2 * n].decode("utf-16-le", "surrogatepass")


# ------------------------------------------------------------------------------------------------------------------------------
#  The model and the validation (pass 1: file, settings and every river on its own; pass 2: links and geometry; pass 3: ground)
# ------------------------------------------------------------------------------------------------------------------------------

MISSING = object()


class Pt:
    __slots__ = ("x", "z", "width", "bed", "bed_given", "idx")

    def __init__(self, x, z, width, bed, idx):
        self.x, self.z, self.width, self.bed, self.idx = x, z, width, bed, idx
        self.bed_given = bed is not None


class River:
    __slots__ = ("id", "name", "name_given", "kind", "enabled", "depth", "depth_given", "clear", "clear_given", "source", "mouth",
                 "points", "no_groove", "index", "obj", "orig_count")

    def __init__(self):
        self.source = self.mouth = None
        self.no_groove = False


class Issue:
    __slots__ = ("severity", "code", "river", "point", "message")

    def __init__(self, severity, code, river, point, message):
        self.severity, self.code, self.river, self.point, self.message = severity, code, river, point, message

    def as_dict(self):
        return {"severity": self.severity, "code": self.code, "river": self.river, "point": self.point, "message": self.message}


class Result:
    """What validation produces: issues in the specified order, the settings, the kept rivers."""

    def __init__(self):
        self.issues = []
        self.settings = dict(SETTING_DEFAULTS)
        self.settings_given = {}        # key -> the (clamped) value the file really gave
        self.rivers = []                # kept rivers (River), file order
        self.version = 1
        self.fatal = False              # bad-file: nothing was read
        self.notes = []                 # plain strings (for example 'ground checks skipped')

    @property
    def errors(self):
        return [i for i in self.issues if i.severity == "error"]

    @property
    def warnings(self):
        return [i for i in self.issues if i.severity == "warning"]


class _Sink:
    """Collects issues; issues of one river go to that river's bucket so pass 2 and 3 can append to it in file order."""

    def __init__(self):
        self.file = []
        self.buckets = {}
        self.cur = self.file

    def bucket(self, key):
        self.cur = self.buckets.setdefault(key, [])
        return self.cur

    def to_file(self):
        self.cur = self.file

    def add(self, severity, code, river, point, message):
        self.cur.append(Issue(severity, code, river, point, message))


def _lookup(obj, name, sink, river, point):
    """First key of the object that equals `name` ignoring ASCII case. A second such key gives one `dup-key` warning (first wins)."""
    found = MISSING
    dup = False
    lname = fold(name)
    for k, v in obj.pairs:
        if fold(k) == lname:
            if found is MISSING:
                found = v
            elif not dup:
                dup = True
                sink.add("warning", "dup-key", river, point, f"the key '{name}' appears more than once (also in another casing); the first one is used")
    return found


def _num_or_missing(v, sink, river, point, what):
    """None for a missing / null value; the float for a finite number; a `bad-number` warning and None for anything else."""
    if v is MISSING or v is None:
        return None
    if is_num(v):
        return float(v)
    sink.add("warning", "bad-number", river, point, f"{what} is not a finite number; treated as missing")
    return None


def read_settings(obj_val, sink):
    """The Settings block -> (resolved dict, given dict)."""
    out = dict(SETTING_DEFAULTS)
    given = {}
    if obj_val is MISSING or obj_val is None:
        return out, given
    if not isinstance(obj_val, JObj):
        sink.add("warning", "bad-setting", None, None, "Settings is not an object; all settings use their defaults")
        return out, given
    for key, kind, dflt, lo, hi in SETTINGS:
        v = _lookup(obj_val, key, sink, None, None)
        if v is MISSING or v is None:
            continue
        if kind == "bool":
            if isinstance(v, bool):
                out[key] = v
                given[key] = v
            else:
                sink.add("warning", "bad-setting", None, None, f"Settings.{key} is not true or false; using {str(dflt).lower()}")
            continue
        if not is_num(v):
            sink.add("warning", "bad-setting", None, None, f"Settings.{key} is not a number; using {g(dflt)}")
            continue
        f = float(v)
        c = clamp(f, lo, hi)
        if c != f:
            sink.add("warning", "setting-clamped", None, None, f"Settings.{key} {g(f)} is outside {g(lo)}..{g(hi)}; using {g(c)}")
        out[key] = c
        given[key] = c
    return out, given


def validate_data(data, world_total_radius=None, lakes=None, ground=None, progress=None):
    """THE validation (WATER-DESIGN 3.3.6 and the section 3 spec).

    data               the parsed file (parse_text) - JObj, or a plain dict (no duplicate-key detection then)
    world_total_radius WorldRadius + EdgeSize of the world (default 102000 when unknown)
    lakes              None, or {lake id: (cx, cz, radius)}: enables the lake link checks
    ground             None, or a function (x, z) -> absolute ground Y or None: enables the ground checks
    Returns a Result.

    Rules that the written spec leaves open are decided here and listed in the report to the Water agent (see the comments marked DECISION).
    """
    res = Result()
    sink = _Sink()
    R = DEFAULT_TOTAL_RADIUS if world_total_radius is None else float(world_total_radius)
    R2 = R * R

    if isinstance(data, dict):
        data = to_jobj(data)
    if not isinstance(data, JObj):
        sink.add("error", "bad-file", None, None, "the top level of a rivers file must be a JSON object")
        res.fatal = True
        res.issues = sink.file
        return res

    # ---- file level --------------------------------------------------------------------------------------------------------
    v = _lookup(data, "Version", sink, None, None)
    res.version = 1
    if v is not MISSING and v is not None and is_num(v):
        if v > 1:
            sink.add("warning", "version", None, None, f"Version {g(v)} is newer than this reader (1); it is read as version 1")
        else:
            res.version = int(math.floor(float(v)))
    # DECISION: a Version that is not a number is read as 1 without a warning (the spec only has `version` for a number above 1)
    sv = _lookup(data, "Settings", sink, None, None)
    res.settings, res.settings_given = read_settings(sv, sink)
    rv = _lookup(data, "Rivers", sink, None, None)
    if rv is MISSING or rv is None:
        rivers_in = []
    elif isinstance(rv, list):
        rivers_in = rv
    else:
        sink.add("error", "bad-file", None, None, "Rivers is not an array; the file is rejected")
        res.fatal = True
        res.issues = sink.file
        return res
    if len(rivers_in) > MAX_RIVERS:
        sink.add("warning", "limit-rivers", None, None, f"the file has {len(rivers_in)} rivers; only the first {MAX_RIVERS} are read")
        rivers_in = rivers_in[:MAX_RIVERS]

    S = res.settings
    seen_ids = set()
    total_points = 0
    kept = []

    # ---- pass 1: every river on its own (stops at its first error; warnings already given stay) ----------------------------
    for ri, elt in enumerate(rivers_in):
        sink.bucket(ri)
        if progress:
            progress(ri, len(rivers_in))
        if not isinstance(elt, JObj):
            sink.add("error", "no-id", "", None, "Rivers[%d] is not an object" % ri)
            continue
        # 1. id (a dup-key warning about the id key itself is attributed to the id once it is known)
        tmp = _Sink()
        raw = _lookup(elt, "id", tmp, "", None)
        if raw is MISSING or raw is None or (isinstance(raw, str) and raw == ""):
            sink.cur.extend(tmp.file)
            sink.add("error", "no-id", "", None, f"Rivers[{ri}] has no id")
            continue
        if not isinstance(raw, str):
            sink.cur.extend(tmp.file)
            sink.add("error", "bad-id", "", None, f"Rivers[{ri}]: id is not a string")        # DECISION: a non-string id is bad-id
            continue
        rid = raw
        for t in tmp.file:
            t.river = rid
        sink.cur.extend(tmp.file)
        if ID_RE.fullmatch(rid) is None:
            sink.add("error", "bad-id", rid, None, "the id must be 1 to 40 characters of A-Z a-z 0-9 . _ -")
            continue
        if rid in seen_ids:
            sink.add("error", "dup-id", rid, None, f"a river with the id '{rid}' was already read; this one is dropped")
            continue
        seen_ids.add(rid)
        # 2. kind, enabled, name, depth, clear
        kraw = _lookup(elt, "kind", sink, rid, None)
        kind = fold(trim(kraw)) if isinstance(kraw, str) else None
        if kind not in ("river", "stream"):
            sink.add("error", "bad-kind", rid, None, "kind must be \"river\" or \"stream\"")
            continue
        r = River()
        r.id, r.kind, r.index, r.obj = rid, kind, ri, elt
        en = _lookup(elt, "enabled", sink, rid, None)
        r.enabled = en if isinstance(en, bool) else True            # DECISION: an enabled that is not true/false is read as true, silently
        nm = _lookup(elt, "name", sink, rid, None)
        r.name_given = isinstance(nm, str) and nm != ""
        r.name = utf16_prefix(nm, 120) if r.name_given else rid
        dlo, dhi = (1.0, 10.0) if kind == "river" else (0.2, 3.0)
        dv = _num_or_missing(_lookup(elt, "depth", sink, rid, None), sink, rid, None, "depth")
        r.depth_given = dv is not None
        if dv is None:
            r.depth = S["RiverDepth"] if kind == "river" else S["StreamDepth"]
        else:
            r.depth = clamp(dv, dlo, dhi)
            if r.depth != dv:
                sink.add("warning", "depth-clamped", rid, None, f"depth {g(dv)} is outside {g(dlo)}..{g(dhi)}; using {g(r.depth)}")
        cv = _num_or_missing(_lookup(elt, "clear", sink, rid, None), sink, rid, None, "clear")
        r.clear_given = cv is not None
        if cv is None:
            r.clear = S["BedShore"] if kind == "stream" else 0.0
        else:
            r.clear = clamp(cv, 0.0, 10.0)
            if r.clear != cv:
                sink.add("warning", "clear-clamped", rid, None, f"clear {g(cv)} is outside 0..10; using {g(r.clear)}")
        # 3. points
        pts_raw = _lookup(elt, "points", sink, rid, None)
        if not isinstance(pts_raw, list):
            sink.add("error", "few-points", rid, None, "points is not an array")
            continue
        r.orig_count = len(pts_raw)
        if len(pts_raw) > MAX_POINTS_RIVER:
            sink.add("error", "too-many-points", rid, None, f"{len(pts_raw)} points; at most {MAX_POINTS_RIVER} are allowed")
            continue
        parsed = []
        bad = False
        for pi, p in enumerate(pts_raw):
            if isinstance(p, JObj):
                x = _lookup(p, "x", sink, rid, pi)
                z = _lookup(p, "z", sink, rid, pi)
                w = _lookup(p, "width", sink, rid, pi)
                b = _lookup(p, "bedY", sink, rid, pi)
            elif isinstance(p, list):
                x = p[0] if len(p) > 0 else MISSING
                z = p[1] if len(p) > 1 else MISSING
                w = p[2] if len(p) > 2 else MISSING
                b = p[3] if len(p) > 3 else MISSING
            else:
                sink.add("error", "bad-coordinate", rid, pi, f"point {pi} is not an object or an array")
                bad = True
                break
            if not (is_num(x) and is_num(z)):
                sink.add("error", "bad-coordinate", rid, pi, f"point {pi} has no finite x and z")
                bad = True
                break
            wv = _num_or_missing(w, sink, rid, pi, f"point {pi} width")
            bv = _num_or_missing(b, sink, rid, pi, f"point {pi} bedY")
            parsed.append(Pt(float(x), float(z), wv, bv, pi))
        if bad:
            continue
        # 4. outside the world: x*x + z*z > R*R (a point exactly on the radius is inside)
        inside = []
        for p in parsed:
            if p.x * p.x + p.z * p.z > R2:
                sink.add("warning", "outside-world", rid, p.idx, f"point {p.idx} ({g(p.x)}, {g(p.z)}) is outside the world (radius {g(R)} m); dropped")
            else:
                inside.append(p)
        # 5. merge points closer than 2 m to the previous KEPT point (dx*dx + dz*dz < 4); the last point (of those left) is always kept
        kept_pts = []
        merged = []
        for j, p in enumerate(inside):
            if not kept_pts:
                kept_pts.append(p)
                continue
            q = kept_pts[-1]
            dx, dz = p.x - q.x, p.z - q.z
            if dx * dx + dz * dz < MERGE_M * MERGE_M:
                if j == len(inside) - 1:
                    if len(kept_pts) == 1:
                        kept_pts.append(p)
                    else:
                        merged.append(q.idx)
                        kept_pts[-1] = p
                else:
                    merged.append(p.idx)
            else:
                kept_pts.append(p)
        if merged:
            sink.add("warning", "points-merged", rid, min(merged), f"{len(merged)} point(s) less than {g(MERGE_M)} m from the point before were merged")
        # 6.
        if len(kept_pts) < 2:
            sink.add("error", "few-points", rid, None, f"fewer than 2 usable points are left ({len(kept_pts)})")
            continue
        r.points = kept_pts
        # 7. width
        wlo, whi = (8.0, 200.0) if kind == "river" else (1.0, 30.0)
        cnt, first = 0, None
        for p in kept_pts:
            if p.width is not None:
                c = clamp(p.width, wlo, whi)
                if c != p.width:
                    cnt += 1
                    first = p.idx if first is None else first
                    p.width = c
        if cnt:
            sink.add("warning", "width-clamped", rid, first, f"{cnt} width(s) were outside {g(wlo)}..{g(whi)} and were clamped")
        # 8. bedY
        if kind == "river":
            lo, hi = SEA - 10.0, SEA - 1.0
            cnt, first = 0, None
            for p in kept_pts:
                if p.bed is not None:
                    c = clamp(p.bed, lo, hi)
                    if c != p.bed:
                        cnt += 1
                        first = p.idx if first is None else first
                        p.bed = c
                else:
                    p.bed = SEA - r.depth
            if cnt:
                sink.add("warning", "bed-clamped", rid, first, f"{cnt} bedY value(s) were outside {g(lo)}..{g(hi)} and were clamped")
        else:
            lo, hi = 1.0, 600.0
            cnt, first = 0, None
            for p in kept_pts:
                if p.bed is not None:
                    c = clamp(p.bed, lo, hi)
                    if c != p.bed:
                        cnt += 1
                        first = p.idx if first is None else first
                        p.bed = c
            if cnt:
                sink.add("warning", "bed-clamped", rid, first, f"{cnt} bedY value(s) were outside {g(lo)}..{g(hi)} and were clamped")
            prev = None
            cnt, first = 0, None
            for p in kept_pts:
                if p.bed is None:
                    continue
                if prev is not None and p.bed > prev:
                    p.bed = prev
                    cnt += 1
                    first = p.idx if first is None else first
                prev = p.bed
            if cnt:
                sink.add("warning", "bed-level", rid, first, f"{cnt} point(s) had a bedY higher than the point before and were made level")
            lacking = [p for p in kept_pts if p.bed is None]
            if lacking:
                r.no_groove = True
                sink.add("warning", "no-bed", rid, lacking[0].idx,
                         f"{len(lacking)} point(s) have no bedY: the stream is drawn on the ground with no groove and no clearing")
        # DECISION: the 60,000 total counts the KEPT points (after the merges and drops) of the rivers that were kept; a river that would pass it is dropped here, after its own warnings
        if total_points + len(kept_pts) > MAX_POINTS_TOTAL:
            sink.add("warning", "limit-points", rid, None, f"the file would pass {MAX_POINTS_TOTAL} points in all; this river is dropped")
            continue
        total_points += len(kept_pts)
        kept.append(r)
        res.rivers.append(r)

    # ---- pass 2: links and geometry (need every kept river) ----------------------------------------------------------------
    by_id = {r.id: r for r in kept}
    for r in kept:
        sink.bucket(r.index)
        _links_and_geometry(r, sink, by_id, lakes, S)

    # ---- pass 3: ground ----------------------------------------------------------------------------------------------------
    if ground is not None:
        for r in kept:
            sink.bucket(r.index)
            _ground_checks(r, sink, ground, S)

    sink.to_file()
    issues = list(sink.file)
    for ri in range(len(rivers_in)):
        issues.extend(sink.buckets.get(ri, []))
    res.issues = issues
    return res


def _default_width(r, S):
    return S["RiverWidth"] if r.kind == "river" else S["StreamWidth"]


def seg_dist(px, pz, ax, az, bx, bz):
    abx, abz = bx - ax, bz - az
    len2 = abx * abx + abz * abz
    if len2 <= 0.0:
        return math.hypot(px - ax, pz - az)
    t = clamp(((px - ax) * abx + (pz - az) * abz) / len2, 0.0, 1.0)
    return math.hypot(px - (ax + t * abx), pz - (az + t * abz))


def polyline_dist(px, pz, pts):
    best = math.inf
    for a, b in zip(pts, pts[1:]):
        d = seg_dist(px, pz, a.x, a.z, b.x, b.z)
        if d < best:
            best = d
    return best


def parse_link(v, allowed):
    """-> ('ok', kind, id) | ('none',) | ('bad',). `allowed`: the forms this field accepts ('lake' / 'sea' / 'river')."""
    if v is MISSING or v is None:
        return ("none",)
    if not isinstance(v, str):
        return ("bad",)
    if v == "sea" and "sea" in allowed:
        return ("ok", "sea", "")
    for kind in ("lake", "river"):
        if kind in allowed and v.startswith(kind + ":") and len(v) > len(kind) + 1:
            return ("ok", kind, v[len(kind) + 1:])
    return ("bad",)


def _links_and_geometry(r, sink, by_id, lakes, S):
    rid = r.id
    src_v = _lookup(r.obj, "source", sink, rid, None)
    mouth_v = _lookup(r.obj, "mouth", sink, rid, None)
    src = parse_link(src_v, ("lake",))
    mth = parse_link(mouth_v, ("sea", "river", "lake"))
    if src[0] == "bad":
        sink.add("warning", "bad-link", rid, None, "source must be null or \"lake:<id>\"")
    if mth[0] == "bad":
        sink.add("warning", "bad-link", rid, None, "mouth must be null, \"sea\", \"river:<id>\" or \"lake:<id>\"")
    r.source = src_v if src[0] == "ok" else None
    r.mouth = mouth_v if mth[0] == "ok" else None
    if src[0] == "ok" and lakes is not None and src[2] not in lakes:
        sink.add("warning", "unknown-link", rid, None, f"source: there is no lake '{src[2]}' in the lakes list")
    mouth_river_missing = False
    if mth[0] == "ok":
        if mth[1] == "river" and mth[2] not in by_id:
            mouth_river_missing = True
            sink.add("warning", "unknown-link", rid, None, f"mouth: there is no (valid) river '{mth[2]}' in this file")
        elif mth[1] == "lake" and lakes is not None and mth[2] not in lakes:
            sink.add("warning", "unknown-link", rid, None, f"mouth: there is no lake '{mth[2]}' in the lakes list")
    pts = r.points
    # sharp turns: heading change over 120 degrees (dot of the unit vectors < -0.5) and the shorter side shorter than the point's full width
    for k in range(1, len(pts) - 1):
        a, b, c = pts[k - 1], pts[k], pts[k + 1]
        d1x, d1z, d2x, d2z = b.x - a.x, b.z - a.z, c.x - b.x, c.z - b.z
        l1, l2 = math.hypot(d1x, d1z), math.hypot(d2x, d2z)
        if l1 <= 0.0 or l2 <= 0.0:
            continue
        dot = (d1x / l1) * (d2x / l2) + (d1z / l1) * (d2z / l2)
        w = b.width if b.width is not None else _default_width(r, S)
        if dot < -0.5 and min(l1, l2) < w:
            sink.add("warning", "sharp-turn", rid, b.idx, f"the river turns back on itself at point {b.idx} (shorter side {min(l1, l2):.1f} m, width {w:.1f} m)")
    # mouth / source distance
    last, first = pts[-1], pts[0]
    lw = last.width if last.width is not None else _default_width(r, S)
    if mth[0] == "ok" and mth[1] == "river" and not mouth_river_missing:
        tgt = by_id[mth[2]]
        d = polyline_dist(last.x, last.z, tgt.points)
        if d > 3.0 * lw + 8.0:
            sink.add("warning", "mouth-far", rid, last.idx, f"the last point is {d:.0f} m from river '{tgt.id}' (allowed {3.0 * lw + 8.0:.0f} m)")
    elif mth[0] == "ok" and mth[1] == "lake" and lakes is not None and mth[2] in lakes:
        cx, cz, rad = lakes[mth[2]]
        d = math.hypot(last.x - cx, last.z - cz)
        if d > 1.35 * rad:
            sink.add("warning", "mouth-far", rid, last.idx, f"the last point is {d:.0f} m from lake '{mth[2]}' (allowed {1.35 * rad:.0f} m)")
    if src[0] == "ok" and lakes is not None and src[2] in lakes:
        cx, cz, rad = lakes[src[2]]
        d = math.hypot(first.x - cx, first.z - cz)
        if d > 1.35 * rad:
            sink.add("warning", "source-far", rid, first.idx, f"the first point is {d:.0f} m from lake '{src[2]}' (allowed {1.35 * rad:.0f} m)")


def _ground_checks(r, sink, ground, S):
    rid, pts = r.id, r.points
    gr = [ground(p.x, p.z) for p in pts]
    if r.kind == "stream" and not r.no_groove:
        cnt, first = 0, None
        for p, gv in zip(pts, gr):
            if gv is not None and p.bed > gv + 0.05:
                cnt += 1
                first = p.idx if first is None else first
        if cnt:
            sink.add("warning", "bed-above-ground", rid, first, f"{cnt} point(s) have a bedY more than 0.05 m above the ground (the water would hover)")
    if r.kind == "river":
        cnt, first = 0, None
        for p, gv in zip(pts, gr):
            if gv is not None and gv - SEA > S["MaxCut"]:
                cnt += 1
                first = p.idx if first is None else first
        if cnt:
            sink.add("warning", "max-cut", rid, first, f"{cnt} point(s) lie in ground more than {g(S['MaxCut'])} m above the sea (a canyon)")
    if r.kind == "stream" and not r.no_groove:
        cnt, first = 0, None
        n = len(pts)
        for k, p in enumerate(pts):
            # DECISION: the path direction at a point is the central difference (first and last point: the one segment)
            a = pts[k - 1] if k > 0 else p
            b = pts[k + 1] if k < n - 1 else p
            dx, dz = b.x - a.x, b.z - a.z
            ln = math.hypot(dx, dz)
            if ln <= 0.0:
                continue
            nx, nz = -dz / ln, dx / ln
            hw = (p.width if p.width is not None else _default_width(r, S)) * 0.5
            g1 = ground(p.x + nx * hw, p.z + nz * hw)
            g2 = ground(p.x - nx * hw, p.z - nz * hw)
            side = [v for v in (g1, g2) if v is not None]
            if not side:
                continue
            if (p.bed + r.depth) - min(side) > 0.75:
                cnt += 1
                first = p.idx if first is None else first
        if cnt:
            sink.add("warning", "overhang", rid, first, f"{cnt} point(s) have ground at the water's edge more than 0.75 m under the water surface (it would hang over the bank)")
    if r.mouth == "sea":
        gv = gr[-1]
        if gv is not None and gv > SEA + 1.0:
            sink.add("warning", "mouth-not-sea", rid, pts[-1].idx, f"the mouth is \"sea\" but the ground at the last point is {gv:.1f} m (more than 31 m)")


def lakes_from_data(data):
    """lakes.json (a plain dict) -> {id: (cx, cz, radius)} for the lakes that have all three."""
    out = {}
    if not isinstance(data, dict):
        return out

    def ci(d, name):
        for k, v in d.items():
            if fold(k) == fold(name):
                return v
        return None

    lst = ci(data, "Lakes")
    if not isinstance(lst, list):
        return out
    for lk in lst:
        if not isinstance(lk, dict):
            continue
        lid, c, rad = ci(lk, "Id"), ci(lk, "Center"), ci(lk, "Radius")
        if not isinstance(lid, str) or not isinstance(c, dict) or not is_num(rad):
            continue
        cx, cz = ci(c, "x"), ci(c, "z")
        if is_num(cx) and is_num(cz) and lid not in out:
            out[lid] = (float(cx), float(cz), float(rad))
    return out


# ------------------------------------------------------------------------------------------------------------------------------
#  Writing a model back to a file
# ------------------------------------------------------------------------------------------------------------------------------

def r3(v):
    """Round to a millimetre (generated numbers only)."""
    f = round(float(v), 3)
    return 0.0 if f == 0 else f


def settings_block(res, full=False):
    out = {}
    for key, _t, _d, _lo, _hi in SETTINGS:
        if full:
            out[key] = res.settings[key]
        elif key in res.settings_given:
            out[key] = res.settings_given[key]
    return out


def _emit_bed(p, kind, full):
    """A river point's bedY is only written when the file gave it (or --full); a stream point's whenever it has one."""
    return p.bed is not None and (p.bed_given or full or kind == "stream")


def point_obj(p, kind, full=False, default_w=None, digits=False):
    f = r3 if digits else (lambda v: v)
    o = {"x": f(p.x), "z": f(p.z)}
    if p.width is not None:
        o["width"] = f(p.width)
    elif full and default_w is not None:
        o["width"] = default_w
    if _emit_bed(p, kind, full):
        o["bedY"] = f(p.bed)
    return o


def point_array(p, kind, full=False, default_w=None, digits=False):
    f = r3 if digits else (lambda v: v)
    w = p.width if p.width is not None else (default_w if full else None)
    a = [f(p.x), f(p.z), f(w) if w is not None else None, f(p.bed) if _emit_bed(p, kind, full) else None]
    while a and a[-1] is None:
        a.pop()
    return a


def river_obj(r, full=False, compact=False, digits=False, S=None):
    o = {"id": r.id}
    if r.name != r.id or full:
        o["name"] = r.name
    o["kind"] = r.kind
    o["source"] = r.source
    o["mouth"] = r.mouth
    if not r.enabled or full:
        o["enabled"] = r.enabled
    if r.depth_given or full:
        o["depth"] = r.depth
    if r.clear_given or full:
        o["clear"] = r.clear
    dw = _default_width(r, S) if (full and S) else None
    mk = point_array if compact else point_obj
    o["points"] = [mk(p, r.kind, full, dw, digits) for p in r.points]
    return o


def to_file(res, full=False, compact=False, digits=False):
    return {"Version": 1, "Settings": settings_block(res, full),
            "Rivers": [river_obj(r, full, compact, digits, res.settings) for r in res.rivers]}


def model_signature(res):
    """A canonical, comparable form of the normalised river list (for round-trip tests)."""
    out = []
    for r in res.rivers:
        out.append({"id": r.id, "name": r.name, "kind": r.kind, "enabled": r.enabled, "depth": r.depth, "clear": r.clear,
                    "source": r.source, "mouth": r.mouth, "noGroove": r.no_groove,
                    "points": [[p.x, p.z, p.width, p.bed] for p in r.points]})
    return {"settings": res.settings, "rivers": out}


def normalised_json(res):
    """The normalised river list for `validate --json`: every default resolved (width null = the setting applies)."""
    return {
        "settings": res.settings,
        "rivers": [{"id": r.id, "name": r.name, "kind": r.kind, "enabled": r.enabled, "depth": r.depth, "clear": r.clear,
                    "source": r.source, "mouth": r.mouth, "noGroove": r.no_groove,
                    "points": [{"index": p.idx, "x": p.x, "z": p.z, "width": p.width, "bedY": p.bed} for p in r.points]} for r in res.rivers],
    }


# ------------------------------------------------------------------------------------------------------------------------------
#  PNG + heightmap.cfg (the ground for the ground checks): stdlib only, the same decode the game uses
# ------------------------------------------------------------------------------------------------------------------------------

class HeightmapError(Exception):
    pass


def _paeth(a, b, c):
    p = a + b - c
    pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
    return a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)


def _unfilter(raw, pos, rows, stride, bpp):
    """Undo PNG filtering for `rows` scanlines of `stride` bytes starting at raw[pos]; returns (bytearray of rows*stride, new pos)."""
    out = bytearray(rows * stride)
    prev = bytearray(stride)
    for y in range(rows):
        if pos + 1 + stride > len(raw):
            raise HeightmapError("the PNG data is truncated")
        ft = raw[pos]
        line = bytearray(raw[pos + 1: pos + 1 + stride])
        pos += 1 + stride
        if ft == 0:
            pass
        elif ft == 1:
            for i in range(bpp, stride):
                line[i] = (line[i] + line[i - bpp]) & 255
        elif ft == 2:
            line = bytearray(((a + b) & 255) for a, b in zip(line, prev))
        elif ft == 3:
            for i in range(stride):
                left = line[i - bpp] if i >= bpp else 0
                line[i] = (line[i] + ((left + prev[i]) >> 1)) & 255
        elif ft == 4:
            for i in range(stride):
                left = line[i - bpp] if i >= bpp else 0
                ul = prev[i - bpp] if i >= bpp else 0
                line[i] = (line[i] + _paeth(left, prev[i], ul)) & 255
        else:
            raise HeightmapError(f"bad PNG filter type {ft}")
        out[y * stride:(y + 1) * stride] = line
        prev = line
    return out, pos


def read_png_gray16(path):
    """-> (width, height, array('H') of the FIRST channel scaled to 0..65535, top row first). Grey, grey+alpha, RGB(A) and palette PNGs,
    1 to 16 bit, interlaced or not. 8-bit samples are multiplied by 257 (the game does the same)."""
    data = pathlib.Path(path).read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise HeightmapError("not a PNG file")
    pos, idat, plte = 8, [], None
    w = h = depth = ctype = interlace = None
    while pos + 8 <= len(data):
        ln, typ = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8: pos + 8 + ln]
        pos += 12 + ln
        if typ == b"IHDR":
            w, h, depth, ctype, _c, _f, interlace = struct.unpack(">IIBBBBB", body[:13])
        elif typ == b"PLTE":
            plte = body
        elif typ == b"IDAT":
            idat.append(body)
        elif typ == b"IEND":
            break
    if w is None or not idat:
        raise HeightmapError("the PNG has no image data")
    if w * h > 200_000_000:
        raise HeightmapError("the PNG is too large for this tool")
    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}.get(ctype)
    if channels is None or depth not in (1, 2, 4, 8, 16):
        raise HeightmapError(f"unsupported PNG colour type {ctype} / bit depth {depth}")
    raw = zlib.decompress(b"".join(idat))
    bits_pp = channels * depth
    bpp = max(1, bits_pp // 8)

    def decode_row(line, count):
        """First-channel samples of one unfiltered row (count pixels) as 0..65535 values."""
        if depth == 16:
            step = channels * 2
            return [(line[i] << 8) | line[i + 1] for i in range(0, count * step, step)]
        if depth == 8:
            if ctype == 3:
                return [(plte[3 * line[i]] if plte and 3 * line[i] < len(plte) else 0) * 257 for i in range(count)]
            return [line[i * channels] * 257 for i in range(count)]
        mask = (1 << depth) - 1
        vals = []
        for i in range(count):
            v = (line[(i * depth) >> 3] >> (8 - depth - ((i * depth) & 7))) & mask
            vals.append((plte[3 * v] * 257 if plte and 3 * v < len(plte) else 0) if ctype == 3 else (v * 65535) // mask)
        return vals

    out = array.array("H", bytes(2 * w * h))
    if interlace == 0:
        stride = (w * bits_pp + 7) // 8
        px, _ = _unfilter(raw, 0, h, stride, bpp)
        for y in range(h):
            out[y * w:(y + 1) * w] = array.array("H", decode_row(px[y * stride:(y + 1) * stride], w))
        return w, h, out
    passes = ((0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2))
    pos = 0
    for x0, y0, dx, dy in passes:
        pw, ph = (w - x0 + dx - 1) // dx, (h - y0 + dy - 1) // dy
        if pw <= 0 or ph <= 0:
            continue
        stride = (pw * bits_pp + 7) // 8
        px, pos = _unfilter(raw, pos, ph, stride, bpp)
        for yy in range(ph):
            vals = decode_row(px[yy * stride:(yy + 1) * stride], pw)
            y = y0 + yy * dy
            for xx, v in enumerate(vals):
                out[y * w + x0 + xx * dx] = v
    return w, h, out


class LazyPng:
    """A non-interlaced PNG whose rows are unfiltered only when a sample needs them (and cached): a river path touches a few hundred rows of a map
    that has 8000 of them, and the Paeth filter in pure Python is slow, so the whole image is never decoded. value(x, y) -> 0..65535 (first channel)."""

    CACHE_ROWS = 3000

    def __init__(self, path):
        data = pathlib.Path(path).read_bytes()
        if data[:8] != b"\x89PNG\r\n\x1a\n":
            raise HeightmapError("not a PNG file")
        pos, idat, self.plte = 8, [], None
        w = h = depth = ctype = interlace = None
        while pos + 8 <= len(data):
            ln, typ = struct.unpack(">I4s", data[pos:pos + 8])
            body = data[pos + 8: pos + 8 + ln]
            pos += 12 + ln
            if typ == b"IHDR":
                w, h, depth, ctype, _c, _f, interlace = struct.unpack(">IIBBBBB", body[:13])
            elif typ == b"PLTE":
                self.plte = body
            elif typ == b"IDAT":
                idat.append(body)
            elif typ == b"IEND":
                break
        if w is None or not idat:
            raise HeightmapError("the PNG has no image data")
        if interlace != 0:
            raise HeightmapError("interlaced")
        self.channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}.get(ctype)
        if self.channels is None or depth not in (1, 2, 4, 8, 16):
            raise HeightmapError(f"unsupported PNG colour type {ctype} / bit depth {depth}")
        self.w, self.h, self.depth, self.ctype = w, h, depth, ctype
        self.bits_pp = self.channels * depth
        self.bpp = max(1, self.bits_pp // 8)
        self.stride = (w * self.bits_pp + 7) // 8
        self.raw = zlib.decompress(b"".join(idat))
        del data, idat
        if len(self.raw) < h * (self.stride + 1):
            raise HeightmapError("the PNG data is truncated")
        self.cache = {}

    def _filter(self, y):
        return self.raw[y * (self.stride + 1)]

    def _row(self, y):
        c = self.cache.get(y)
        if c is not None:
            return c
        s = y
        while s > 0 and self._filter(s) > 1 and (s - 1) not in self.cache:       # walk back to a row that does not need the row above it
            s -= 1
        prev = self.cache.get(s - 1) if s > 0 else bytearray(self.stride)
        for r in range(s, y + 1):
            if len(self.cache) >= self.CACHE_ROWS:
                self.cache.clear()
            prev = self._unfilter_row(r, prev if prev is not None else bytearray(self.stride))
            self.cache[r] = prev
        return self.cache[y]

    def _unfilter_row(self, y, prev):
        stride, bpp = self.stride, self.bpp
        base = y * (stride + 1)
        ft = self.raw[base]
        line = bytearray(self.raw[base + 1: base + 1 + stride])
        if ft == 0:
            pass
        elif ft == 1:
            for i in range(bpp, stride):
                line[i] = (line[i] + line[i - bpp]) & 255
        elif ft == 2:
            line = bytearray(((a + b) & 255) for a, b in zip(line, prev))
        elif ft == 3:
            for i in range(min(bpp, stride)):
                line[i] = (line[i] + (prev[i] >> 1)) & 255
            for i in range(bpp, stride):
                line[i] = (line[i] + ((line[i - bpp] + prev[i]) >> 1)) & 255
        elif ft == 4:
            for i in range(min(bpp, stride)):
                line[i] = (line[i] + prev[i]) & 255
            for i in range(bpp, stride):
                a = line[i - bpp]
                b = prev[i]
                c = prev[i - bpp]
                pa = b - c
                pb = a - c
                pc = pa + pb
                if pa < 0:
                    pa = -pa
                if pb < 0:
                    pb = -pb
                if pc < 0:
                    pc = -pc
                line[i] = (line[i] + (a if (pa <= pb and pa <= pc) else (b if pb <= pc else c))) & 255
        else:
            raise HeightmapError(f"bad PNG filter type {ft}")
        return line

    def value(self, x, y):
        row = self._row(y)
        d = self.depth
        if d == 16:
            i = x * self.channels * 2
            return (row[i] << 8) | row[i + 1]
        if d == 8:
            if self.ctype == 3:
                idx = row[x]
                return (self.plte[3 * idx] if self.plte and 3 * idx < len(self.plte) else 0) * 257
            return row[x * self.channels] * 257
        mask = (1 << d) - 1
        v = (row[(x * d) >> 3] >> (8 - d - ((x * d) & 7))) & mask
        if self.ctype == 3:
            return (self.plte[3 * v] if self.plte and 3 * v < len(self.plte) else 0) * 257
        return (v * 65535) // mask


def parse_cfg_text(text):
    """The keys the game reads from heightmap.cfg (HeightmapParams.TryParse): World Size, Edge Size, Heightmap Amount (or Default Heightmap
    Amount), Sea Level Adjustment. Comment lines (# ; [section]) are skipped, values are invariant-culture floats, the last line wins."""
    keys = {"world size": "radius", "edge size": "edge", "heightmap amount": "amount", "default heightmap amount": "amount",
            "sea level adjustment": "sla"}
    out = {}
    for line in text.split("\n"):
        line = line.strip().lstrip("﻿")
        if not line or line[0] in "#;[" or "=" not in line:
            continue
        k, v = line.split("=", 1)
        k = k.strip().lower()
        if k not in keys:
            continue
        try:
            f = float(v.strip())
        except ValueError:
            continue
        if math.isfinite(f):
            out[keys[k]] = f
    return out


class Heightmap:
    """heightmap.png + heightmap.cfg as the game reads them (HeightmapData.TrySample). Ground BEFORE Lands' profile, the mountains and the delta."""

    def __init__(self, png_path, cfg_text, size):
        try:
            self.png = LazyPng(png_path)
            self.w, self.h = self.png.w, self.png.h
            self.vals = None
        except HeightmapError as e:
            if str(e) != "interlaced":
                raise
            self.png = None
            self.w, self.h, self.vals = read_png_gray16(png_path)         # interlaced: decoded in full (slow for a big map)
        cfg = parse_cfg_text(cfg_text) if cfg_text else {}
        self.radius = cfg.get("radius", size["radius"])
        self.edge = cfg.get("edge", size["edge"])
        self.amount = cfg.get("amount", 1.0)
        self.sla = cfg.get("sla", 0.5)
        if not (self.radius > 0 and self.edge >= 0 and self.amount > 0 and self.radius + self.edge > 0):
            raise HeightmapError("heightmap.cfg has values out of range (World Size > 0, Edge Size >= 0, Heightmap Amount > 0 required)")
        self.side = 2.0 * (self.radius + self.edge)
        self.shift = (1.0 - 2.0 * self.sla) * 200.0
        self.describe = (f"{self.w}x{self.h} px, World Size {self.radius:g} m, Edge Size {self.edge:g} m, "
                         f"Heightmap Amount {self.amount:g}, Sea Level Adjustment {self.sla:g}")

    def _v(self, x, y):
        return self.png.value(x, y) if self.png is not None else self.vals[y * self.w + x]

    def sample(self, x, z):
        u, v = x / self.side + 0.5, 0.5 - z / self.side
        if not (0.0 <= u <= 1.0 and 0.0 <= v <= 1.0):
            return None
        px, py = u * (self.w - 1), v * (self.h - 1)
        x0, y0 = min(int(px), self.w - 1), min(int(py), self.h - 1)
        x1, y1 = min(x0 + 1, self.w - 1), min(y0 + 1, self.h - 1)
        fx, fy = px - x0, py - y0
        a, b = self._v(x0, y0), self._v(x1, y0)
        c, d = self._v(x0, y1), self._v(x1, y1)
        top = a + (b - a) * fx
        bot = c + (d - c) * fx
        norm = (top + (bot - top) * fy) / 65535.0
        return SEA + (norm * self.amount - 0.30) * 200.0 + self.shift


def world_size_for(args, near):
    if getattr(args, "world", None):
        w = bw_common.read_world_json(args.world)
        if w is None:
            bw_common.die(f"cannot read a world size from {args.world} (needs WorldRadius / EdgeSize)")
        if args.world_radius is not None or args.edge_size is not None:
            w = bw_common.world_size(w["radius"] if args.world_radius is None else args.world_radius,
                                     w["edge"] if args.edge_size is None else args.edge_size, w["layout"], "--world-radius/--edge-size")
        return w
    return bw_common.resolve_world_size(near, args.world_radius, args.edge_size)


def load_ground(args, rivers_path):
    """-> (ground function or None, note string). Never raises; a problem becomes a note and the ground checks are skipped."""
    if not getattr(args, "heightmap", None):
        return None, "ground checks (bed-above-ground, max-cut, overhang, mouth-not-sea) were skipped: no --heightmap"
    png = pathlib.Path(args.heightmap).expanduser()
    if not png.is_file():
        return None, f"ground checks were skipped: {png} not found"
    cfg_path = pathlib.Path(args.cfg).expanduser() if getattr(args, "cfg", None) else png.with_name("heightmap.cfg")
    cfg_text = ""
    if cfg_path.is_file():
        try:
            cfg_text = cfg_path.read_text(encoding="utf-8-sig")
        except OSError as e:
            return None, f"ground checks were skipped: cannot read {cfg_path}: {e}"
    elif getattr(args, "cfg", None):
        return None, f"ground checks were skipped: {cfg_path} not found"
    size = world_size_for(args, rivers_path)
    try:
        hm = Heightmap(png, cfg_text, size)
    except (HeightmapError, zlib.error, struct.error, OSError) as e:
        return None, f"ground checks were skipped: cannot use {png}: {e}"
    cfg_note = (f"heightmap.cfg: {cfg_path}" if cfg_text else
                "no heightmap.cfg found: World Size / Edge Size from world.json (or 10000 / 500), Amount 1, Sea Level Adjustment 0.5")
    return hm.sample, (f"ground = {png.name} ({hm.describe}); {cfg_note}. This is the map BEFORE Lands' profile, the mountains and the terrain "
                       "delta that the game applies, so heights near mountains and edited ground can differ.")


# ------------------------------------------------------------------------------------------------------------------------------
#  Command plumbing
# ------------------------------------------------------------------------------------------------------------------------------

def read_rivers_file(path):
    p = pathlib.Path(path)
    if not p.is_file():
        bw_common.die(f"rivers file not found: {p}")
    try:
        text = p.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeDecodeError) as e:
        bw_common.die(f"cannot read {p}: {e}")
    try:
        return parse_text(text)
    except json.JSONDecodeError as e:
        return ("bad-json", f"{p} is not valid JSON ({e.msg} at line {e.lineno}, column {e.colno}).")


def run_validation(args, with_ground=True):
    """Common front end: read the file, the world size, lakes and ground; run validate_data. Returns (Result, size, ground_note)."""
    data = read_rivers_file(args.file)
    size = world_size_for(args, args.file)
    lakes = None
    if getattr(args, "lakes", None):
        lakes = lakes_from_data(bw_common.load_json(args.lakes, "lakes file"))
    ground, note = (load_ground(args, args.file) if with_ground else (None, None))
    if isinstance(data, tuple):
        res = Result()
        res.fatal = True
        res.issues = [Issue("error", "bad-file", None, None, data[1])]
        return res, size, note
    res = validate_data(data, size["total"], lakes, ground)
    if lakes is None:
        res.notes.append("lake links were not checked: no --lakes lakes.json (unknown-link for lakes, source-far, mouth-far for lakes)")
    return res, size, note


def format_issue(i):
    where = f" [{i.river}]" if i.river else ""
    pt = f" point {i.point}" if i.point is not None else ""
    return f"  {i.severity.upper():<7} {i.code}{where}{pt}: {i.message}"


def print_issues(res, out=None):
    out = out or sys.stdout
    errs, warns = res.errors, res.warnings
    for i in errs:
        print(format_issue(i), file=out)
    for i in warns:
        print(format_issue(i), file=out)
    return len(errs), len(warns)


def poly_length(pts):
    return sum(math.hypot(b.x - a.x, b.z - a.z) for a, b in zip(pts, pts[1:]))


def need_clean(res, args):
    """profile / smooth / compact / expand / normalize read the NORMALISED list; a file with errors is not touched unless --drop-invalid."""
    if res.fatal or (res.errors and not getattr(args, "drop_invalid", False)):
        print_issues(res, sys.stderr)
        bw_common.die("the file has errors; run `validate`, fix them, or pass --drop-invalid to continue without the broken rivers", 1)
    for i in res.errors:
        print(f"warning: dropping {i.river or 'an entry'}: {i.code}", file=sys.stderr)


_NUM_ARRAY = re.compile(r"\[\n\s+([^\[\]{}\"]*?)\n\s+\]")


def dumps_file(data):
    """json.dumps(indent=2) + newline, with arrays that hold only numbers / null (the compact point form) on one line."""
    text = json.dumps(data, indent=2)
    text = _NUM_ARRAY.sub(lambda m: "[" + re.sub(r",\n\s+", ", ", m.group(1)) + "]", text)
    return text + "\n"


def write_out(data, args):
    out = args.out
    text = dumps_file(data)
    if not out or out == "-":
        sys.stdout.write(text)
        return None
    p = pathlib.Path(out)
    if p.exists() and not args.force:
        bw_common.die(f"{p} already exists; pass --force to overwrite it.")
    try:
        p.parent.mkdir(parents=True, exist_ok=True)
        tmp = p.with_name(p.name + ".tmp")
        tmp.write_text(text, encoding="utf-8")
        tmp.replace(p)
    except OSError as e:
        bw_common.die(f"cannot write {p}: {e}")
    return p


# ------------------------------------------------------------------------------------------------------------------------------
#  Commands
# ------------------------------------------------------------------------------------------------------------------------------

def cmd_info(args):
    res, size, _note = run_validation(args, with_ground=False)
    print(f"World: radius {size['radius']:g} m + edge {size['edge']:g} m = total radius {size['total']:g} m ({size['layout']}; {size['source']})")
    if res.fatal:
        print_issues(res)
        sys.exit(1)
    print(f"rivers file: {args.file}   (Version {res.version}; heights are absolute world Y, sea = 30)")
    print("Settings (* = set in the file):")
    for key, kind, dflt, lo, hi in SETTINGS:
        val = res.settings[key]
        mark = "*" if key in res.settings_given else " "
        rng = f"  [{g(lo)} .. {g(hi)}]" if lo is not None else ""
        shown = str(val).lower() if isinstance(val, bool) else g(val)
        dshown = str(dflt).lower() if isinstance(dflt, bool) else g(dflt)
        print(f"  {mark} {key:<14} {shown:<8} (default {dshown}){rng}")
    rv = res.rivers
    n_riv = sum(1 for r in rv if r.kind == "river")
    n_str = len(rv) - n_riv
    tot_pts = sum(len(r.points) for r in rv)
    print(f"Rivers kept: {len(rv)} ({n_riv} river, {n_str} stream), {tot_pts} points   limits: {MAX_RIVERS} rivers, {MAX_POINTS_RIVER} points each, {MAX_POINTS_TOTAL} in all")
    for r in rv:
        ws = [p.width if p.width is not None else _default_width(r, res.settings) for p in r.points]
        beds = [p.bed for p in r.points if p.bed is not None]
        bed = f"bedY {min(beds):.1f}..{max(beds):.1f}" if beds else "no bedY"
        flags = []
        if not r.enabled:
            flags.append("DISABLED")
        if r.no_groove:
            flags.append("no groove")
        link = f"{r.source or '-'} -> {r.mouth or '-'}"
        print(f"  {r.id:<22} {r.kind:<6} {len(r.points):>5} pts  {poly_length(r.points):>9.0f} m  width {min(ws):g}..{max(ws):g}  {bed}  {link}"
              + (f"  [{', '.join(flags)}]" if flags else ""))
    ne, nw = len(res.errors), len(res.warnings)
    print(f"Issues: {ne} error(s), {nw} warning(s)  (run `validate` for the list)")
    if tot_pts > 0.9 * MAX_POINTS_TOTAL:
        print(f"  WARNING: {tot_pts} points is close to the limit of {MAX_POINTS_TOTAL}")
    if tot_pts > 40000:
        print("  NOTE: over 40,000 points: use `compact` (array points) so the live push stays under the 480 KiB cap")


def cmd_validate(args):
    res, size, note = run_validation(args)
    if args.json:
        doc = {"file": str(args.file), "world": {"radius": size["radius"], "edge": size["edge"], "total": size["total"]},
               "ok": not res.errors, "errors": len(res.errors), "warnings": len(res.warnings),
               "issues": [i.as_dict() for i in res.issues], "normalised": normalised_json(res), "notes": res.notes + ([note] if note else [])}
        sys.stdout.write(json.dumps(doc, indent=2) + "\n")
        sys.exit(1 if res.errors else 0)
    print(f"validating {args.file} against a world of total radius {size['total']:g} m ({size['source']})")
    ne, nw = print_issues(res)
    for n in res.notes + ([note] if note else []):
        print(f"note: {n}")
    print(f"{len(res.rivers)} river(s) kept; {ne} error(s), {nw} warning(s)")
    sys.exit(1 if ne else 0)


def cmd_normalize(args):
    res, _size, _note = run_validation(args, with_ground=False)
    need_clean(res, args)
    write_out(to_file(res, full=args.full, compact=args.compact), args)


def cmd_compact(args):
    res, _size, _note = run_validation(args, with_ground=False)
    need_clean(res, args)
    write_out(to_file(res, compact=True), args)


def cmd_expand(args):
    res, _size, _note = run_validation(args, with_ground=False)
    need_clean(res, args)
    write_out(to_file(res, compact=False), args)


def cmd_profile(args):
    res, _size, _n = run_validation(args, with_ground=False)
    need_clean(res, args)
    ground, note = load_ground(args, args.file)
    if ground is None:
        bw_common.die(note, 1)
    print(note, file=sys.stderr)
    filled = skipped = 0
    for r in res.rivers:
        if r.kind == "river":
            if args.rivers_too:
                for p in r.points:
                    if not p.bed_given:
                        p.bed = SEA - r.depth
                        p.bed_given = True
                        filled += 1
            continue
        prev = None
        for p in r.points:
            if p.bed is not None:
                prev = p.bed if prev is None else min(prev, p.bed)
                continue
            gv = ground(p.x, p.z)
            if gv is None:
                skipped += 1
                continue
            val = gv - 0.4
            if prev is not None and val > prev:
                val = prev
            val = max(1.0, val)
            p.bed, p.bed_given = val, True
            prev = val if prev is None else min(prev, val)
            filled += 1
        r.no_groove = any(p.bed is None for p in r.points)
    for r in res.rivers:
        for p in r.points:
            if p.bed is not None and p.bed_given:
                p.bed = r3(p.bed)
    print(f"profile: filled {filled} bedY value(s)" + (f", {skipped} point(s) outside the map left empty" if skipped else ""), file=sys.stderr)
    write_out(to_file(res), args)


# ---- smoothing -----------------------------------------------------------------------------------------------------------------

def _lerp_attr(a, b, t, hold=True):
    """Linear interpolation of an optional attribute. With hold, an end that has no value takes the other end's; without it the result has none."""
    if a is None or b is None:
        return (a if b is None else b) if hold else None
    return a + (b - a) * t


def catmull_dense(pts, per_unit=2.0):
    """Centripetal Catmull-Rom through the points. Returns dense [(x, z, width, bed)] with the attributes interpolated along each original segment."""
    n = len(pts)
    out = [(pts[0].x, pts[0].z, pts[0].width, pts[0].bed)]
    for i in range(n - 1):
        p1, p2 = pts[i], pts[i + 1]
        p0 = pts[i - 1] if i > 0 else None
        p3 = pts[i + 2] if i + 2 < n else None
        q1 = (p1.x, p1.z)
        q2 = (p2.x, p2.z)
        # phantom end points by reflection keep the end tangents natural
        q0 = (p0.x, p0.z) if p0 else (2 * q1[0] - q2[0], 2 * q1[1] - q2[1])
        q3 = (p3.x, p3.z) if p3 else (2 * q2[0] - q1[0], 2 * q2[1] - q1[1])
        d01 = max(math.hypot(q1[0] - q0[0], q1[1] - q0[1]) ** 0.5, 1e-6)
        d12 = max(math.hypot(q2[0] - q1[0], q2[1] - q1[1]) ** 0.5, 1e-6)
        d23 = max(math.hypot(q3[0] - q2[0], q3[1] - q2[1]) ** 0.5, 1e-6)
        # tangents of the centripetal spline (Barry-Goldman form), as a cubic Hermite on the middle segment
        m1 = tuple(((q1[k] - q0[k]) / d01 - (q2[k] - q0[k]) / (d01 + d12) + (q2[k] - q1[k]) / d12) * d12 for k in (0, 1))
        m2 = tuple(((q2[k] - q1[k]) / d12 - (q3[k] - q1[k]) / (d12 + d23) + (q3[k] - q2[k]) / d23) * d12 for k in (0, 1))
        seg = math.hypot(q2[0] - q1[0], q2[1] - q1[1])
        steps = max(1, int(math.ceil(seg / per_unit)))
        for s in range(1, steps + 1):
            t = s / steps
            t2, t3 = t * t, t * t * t
            h00, h10, h01, h11 = 2 * t3 - 3 * t2 + 1, t3 - 2 * t2 + t, -2 * t3 + 3 * t2, t3 - t2
            x = h00 * q1[0] + h10 * m1[0] + h01 * q2[0] + h11 * m2[0]
            z = h00 * q1[1] + h10 * m1[1] + h01 * q2[1] + h11 * m2[1]
            if s == steps:
                x, z = q2
            out.append((x, z, _lerp_attr(p1.width, p2.width, t), _lerp_attr(p1.bed, p2.bed, t, False)))
    return out


def chaikin_dense(pts, iterations):
    """Chaikin corner cutting keeping both end points."""
    cur = [(p.x, p.z, p.width, p.bed) for p in pts]
    for _ in range(iterations):
        nxt = [cur[0]]
        for a, b in zip(cur, cur[1:]):
            nxt.append((0.75 * a[0] + 0.25 * b[0], 0.75 * a[1] + 0.25 * b[1], _lerp_attr(a[2], b[2], 0.25), _lerp_attr(a[3], b[3], 0.25, False)))
            nxt.append((0.25 * a[0] + 0.75 * b[0], 0.25 * a[1] + 0.75 * b[1], _lerp_attr(a[2], b[2], 0.75), _lerp_attr(a[3], b[3], 0.75, False)))
        nxt.append(cur[-1])
        cur = nxt
    return cur


def resample(dense, spacing):
    """Walk the dense polyline and emit a point every `spacing` metres of path (first and last point exactly)."""
    out = [dense[0]]
    carry = spacing
    for a, b in zip(dense, dense[1:]):
        seg = math.hypot(b[0] - a[0], b[1] - a[1])
        if seg <= 0:
            continue
        pos = 0.0
        while seg - pos >= carry:
            pos += carry
            t = pos / seg
            out.append((a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, _lerp_attr(a[2], b[2], t), _lerp_attr(a[3], b[3], t, False)))
            carry = spacing
        carry -= seg - pos
    last = dense[-1]
    if len(out) > 1 and math.hypot(out[-1][0] - last[0], out[-1][1] - last[1]) < 0.5 * spacing:
        out.pop()
    out.append(last)
    return out


def cmd_smooth(args):
    res, _size, _n = run_validation(args, with_ground=False)
    need_clean(res, args)
    spacing = max(2.5, args.spacing)
    for r in res.rivers:
        if len(r.points) < 3 and not args.chaikin:
            continue
        dense = chaikin_dense(r.points, args.chaikin) if args.chaikin else catmull_dense(r.points)
        pts = resample(dense, spacing)
        keep_bed = r.kind == "stream" or any(p.bed_given for p in r.points)
        if len(pts) > MAX_POINTS_RIVER:
            bw_common.die(f"river '{r.id}' would get {len(pts)} points at spacing {spacing:g} m (limit {MAX_POINTS_RIVER}); use a larger --spacing", 1)
        new = []
        for k, (x, z, w, b) in enumerate(pts):
            p = Pt(r3(x), r3(z), r3(w) if w is not None else None, r3(b) if (b is not None and keep_bed) else None, k)
            if r.kind == "river" and not keep_bed:
                p.bed = SEA - r.depth
            new.append(p)
        if r.kind == "stream":                      # a stream bed must never climb after rounding
            prev = None
            for p in new:
                if p.bed is not None:
                    if prev is not None and p.bed > prev:
                        p.bed = prev
                    prev = p.bed
        r.points = new
    total = sum(len(r.points) for r in res.rivers)
    if total > MAX_POINTS_TOTAL:
        bw_common.die(f"the smoothed file would have {total} points (limit {MAX_POINTS_TOTAL}); use a larger --spacing", 1)
    print(f"smooth: {'chaikin x' + str(args.chaikin) if args.chaikin else 'catmull-rom'}, spacing {spacing:g} m, {total} points in all", file=sys.stderr)
    write_out(to_file(res), args)


# ---- from-lines ----------------------------------------------------------------------------------------------------------------

def sanitize_id(s, fallback):
    s = re.sub(r"[^A-Za-z0-9._-]+", "-", str(s or "")).strip("-.")[:40].strip("-.")
    return s or fallback


def _pt(x, z, w=None, b=None):
    o = {"x": r3(x), "z": r3(z)}
    if w is not None:
        o["width"] = r3(w)
    if b is not None:
        o["bedY"] = r3(b)
    return o


def _num(v):
    if isinstance(v, bool):
        return None
    try:
        f = float(v)
    except (TypeError, ValueError):
        return None
    return f if math.isfinite(f) else None


def lines_from_geojson(doc, args):
    feats = []
    if isinstance(doc, dict) and doc.get("type") == "FeatureCollection":
        feats = [f for f in doc.get("features", []) if isinstance(f, dict)]
    elif isinstance(doc, dict) and doc.get("type") == "Feature":
        feats = [doc]
    elif isinstance(doc, dict) and doc.get("type") in ("LineString", "MultiLineString"):
        feats = [{"type": "Feature", "geometry": doc, "properties": {}}]
    elif isinstance(doc, list):
        feats = [f for f in doc if isinstance(f, dict)]
    out = []
    for n, f in enumerate(feats, 1):
        geom = f.get("geometry") or {}
        props = f.get("properties") or {}
        kind = props.get("kind", args.kind)
        kind = fold(trim(kind)) if isinstance(kind, str) else args.kind
        if kind not in ("river", "stream"):
            kind = args.kind
        width = _num(props.get("width"))
        if width is None:
            width = args.width
        base = sanitize_id(props.get("id") or props.get("name"), f"{kind}_{n}")
        t = geom.get("type")
        parts = [geom.get("coordinates")] if t == "LineString" else (geom.get("coordinates") if t == "MultiLineString" else [])
        parts = [p for p in (parts or []) if isinstance(p, list)]
        for k, coords in enumerate(parts, 1):
            pts = []
            for c in coords:
                if isinstance(c, (list, tuple)) and len(c) >= 2 and _num(c[0]) is not None and _num(c[1]) is not None:
                    pts.append(_pt(_num(c[0]), _num(c[1]), width))
            if len(pts) < 2:
                print(f"warning: feature {n} part {k} has fewer than 2 usable positions; skipped", file=sys.stderr)
                continue
            rid = base if len(parts) == 1 else sanitize_id(f"{base}-{k}", f"{kind}_{n}_{k}")
            r = {"id": rid, "kind": kind, "source": None, "mouth": None, "points": pts}
            nm = props.get("name")
            if isinstance(nm, str) and nm and nm != rid:
                r = {"id": rid, "name": nm, "kind": kind, "source": None, "mouth": None, "points": pts}
            out.append(r)
    return out


def lines_from_csv(text, args):
    import csv
    rows = [row for row in csv.reader(text.splitlines()) if row and not row[0].lstrip().startswith("#")]
    if not rows:
        return []
    cols = {"id": 0, "x": 1, "z": 2, "width": 3, "bedy": 4}
    if _num(rows[0][1] if len(rows[0]) > 1 else None) is None:               # a header row
        names = [fold(c.strip()) for c in rows[0]]
        cols = {n: i for i, n in enumerate(names)}
        rows = rows[1:]
        for need in ("id", "x", "z"):
            if need not in cols:
                bw_common.die(f"CSV header needs the columns id, x, z (found: {', '.join(names)})")
    order, groups, kinds = [], {}, {}
    for line_no, row in enumerate(rows, 1):
        def cell(name):
            i = cols.get(name)
            return row[i].strip() if i is not None and i < len(row) else ""
        x, z = _num(cell("x")), _num(cell("z"))
        if x is None or z is None:
            print(f"warning: CSV row {line_no} has no usable x and z; skipped", file=sys.stderr)
            continue
        rid = sanitize_id(cell("id"), "river_1")
        if rid not in groups:
            groups[rid] = []
            order.append(rid)
            k = fold(cell("kind"))
            kinds[rid] = k if k in ("river", "stream") else args.kind
        w = _num(cell("width"))
        groups[rid].append(_pt(x, z, w if w is not None else args.width, _num(cell("bedy"))))
    out = []
    for rid in order:
        if len(groups[rid]) < 2:
            print(f"warning: '{rid}' has fewer than 2 rows; skipped", file=sys.stderr)
            continue
        out.append({"id": rid, "kind": kinds[rid], "source": None, "mouth": None, "points": groups[rid]})
    return out


def cmd_from_lines(args):
    p = pathlib.Path(args.file)
    if not p.is_file():
        bw_common.die(f"file not found: {p}")
    try:
        text = p.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeDecodeError) as e:
        bw_common.die(f"cannot read {p}: {e}")
    if p.suffix.lower() in (".csv", ".txt"):
        rivers = lines_from_csv(text, args)
    else:
        try:
            rivers = lines_from_geojson(json.loads(text), args)
        except json.JSONDecodeError as e:
            bw_common.die(f"{p} is not valid JSON ({e.msg} at line {e.lineno}): GeoJSON expected (use a .csv extension for CSV)")
    seen = set()
    for r in rivers:                                   # unique ids
        base, n = r["id"], 2
        while r["id"] in seen:
            r["id"] = base[: 40 - len(str(n)) - 1] + "-" + str(n)
            n += 1
        seen.add(r["id"])
    if not rivers:
        bw_common.die("no usable lines found in the input")
    doc = {"Version": 1, "Settings": {k: d for k, _t, d, _lo, _hi in SETTINGS}, "Rivers": rivers}
    size = bw_common.resolve_world_size(args.out or args.file, args.world_radius, args.edge_size)
    res = validate_data(parse_text(json.dumps(doc)), size["total"])
    for i in res.issues:
        print(format_issue(i).strip(), file=sys.stderr)
    dest = write_out(doc, args)
    print(f"from-lines: {len(rivers)} river(s), {sum(len(r['points']) for r in rivers)} point(s)" + (f" -> {dest}" if dest else ""), file=sys.stderr)
    if res.errors:
        sys.exit(1)


# ------------------------------------------------------------------------------------------------------------------------------

def add_common(p):
    p.add_argument("file", help="path to rivers.json")
    bw_common.add_world_args(p)
    p.add_argument("--world", metavar="world.json", help="a world.json to take the world size from (default: next to the file)")


def add_out(p):
    p.add_argument("-o", "--out", help="output file (default: print to stdout)")
    p.add_argument("--force", action="store_true", help="overwrite an existing output file")


def main(argv=None):
    ap = argparse.ArgumentParser(description="BetterWorlds River CLI (rivers.json: rivers and streams)")
    sub = ap.add_subparsers(dest="cmd", required=True)

    p = sub.add_parser("info", help="world size, settings, the river list and totals against the limits")
    add_common(p)
    p.add_argument("--lakes", metavar="lakes.json")
    p.set_defaults(func=cmd_info)

    p = sub.add_parser("validate", help="run the validation (exit 1 on errors)")
    add_common(p)
    p.add_argument("--lakes", metavar="lakes.json", help="enables the lake link checks (unknown-link, source-far, mouth-far)")
    p.add_argument("--heightmap", metavar="heightmap.png", help="enables the ground checks (the map before Lands' profile)")
    p.add_argument("--cfg", metavar="heightmap.cfg", help="default: heightmap.cfg next to the png")
    p.add_argument("--json", action="store_true", help="machine-readable output: {issues:[{severity,code,river,point,message}], normalised:{...}}")
    p.set_defaults(func=cmd_validate)

    p = sub.add_parser("normalize", help="print the file as the game would load it (clamps, merges, drops applied)")
    add_common(p)
    p.add_argument("--full", action="store_true", help="also write every default (settings, widths, river bedY)")
    p.add_argument("--compact", action="store_true", help="array points")
    p.add_argument("--drop-invalid", action="store_true", help="drop rivers with errors instead of refusing")
    add_out(p)
    p.set_defaults(func=cmd_normalize)

    p = sub.add_parser("profile", help="fill missing bedY of streams from the ground (running minimum minus 0.4 m, never climbing)")
    add_common(p)
    p.add_argument("--heightmap", metavar="heightmap.png", required=True)
    p.add_argument("--cfg", metavar="heightmap.cfg")
    p.add_argument("--rivers-too", action="store_true", help="also write bedY = 30 - depth on river points that have none")
    p.add_argument("--drop-invalid", action="store_true")
    add_out(p)
    p.set_defaults(func=cmd_profile)

    p = sub.add_parser("smooth", help="smooth every polyline offline (the game does NOT smooth) to a point spacing")
    add_common(p)
    p.add_argument("--spacing", type=float, default=12.0, metavar="M", help="point spacing in metres (default 12, minimum 2.5)")
    p.add_argument("--chaikin", type=int, default=0, metavar="N", help="use N rounds of Chaikin corner cutting instead of Catmull-Rom")
    p.add_argument("--drop-invalid", action="store_true")
    add_out(p)
    p.set_defaults(func=cmd_smooth)

    p = sub.add_parser("compact", help="object points {x,z,width,bedY} -> array points [x,z,width,bedY]")
    add_common(p)
    p.add_argument("--drop-invalid", action="store_true")
    add_out(p)
    p.set_defaults(func=cmd_compact)

    p = sub.add_parser("expand", help="array points -> object points")
    add_common(p)
    p.add_argument("--drop-invalid", action="store_true")
    add_out(p)
    p.set_defaults(func=cmd_expand)

    p = sub.add_parser("from-lines", help="GeoJSON LineString / MultiLineString or CSV (id,x,z[,width,bedY]) -> rivers.json")
    p.add_argument("file", help=".geojson / .json or .csv")
    p.add_argument("--kind", choices=("river", "stream"), default="river")
    p.add_argument("--width", type=float, default=None, help="full width in metres for points that have none")
    bw_common.add_world_args(p)
    add_out(p)
    p.set_defaults(func=cmd_from_lines)

    args = ap.parse_args(argv)
    if not hasattr(args, "world"):
        args.world = None
    args.func(args)


if __name__ == "__main__":
    main()
