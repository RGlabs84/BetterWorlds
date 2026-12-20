#!/usr/bin/env python3
"""Tests for river_cli.py (stdlib only):   python3 -I test_river_cli.py
Every test is a function of the module under test, so the NEGATIVE CONTROLS can run the same suite against mutated copies of the source
(each mutation must make at least one test fail).  Set CORPUS to the conformance folder to include the corpus regression (skipped when absent)."""
import array
import contextlib
import io
import json
import math
import os
import pathlib
import struct
import subprocess
import sys
import tempfile
import types
import zlib

HERE = pathlib.Path(__file__).resolve().parent
CLI = HERE / "river_cli.py"
CORPUS = pathlib.Path(os.environ.get("CORPUS", "/home/rohan/valheim-testbed/scratch/betterworlds-922449cb/fix/water/conformance"))
TMP_BASE = os.environ.get("TMPDIR") or "/home/rohan/valheim-testbed/scratch/betterworlds-922449cb/tmp"
os.makedirs(TMP_BASE, exist_ok=True)
tempfile.tempdir = TMP_BASE


def load_module(source, name="river_cli_under_test"):
    m = types.ModuleType(name)
    m.__file__ = str(CLI)
    sys.modules[name] = m
    sys.path.insert(0, str(HERE.parent))
    exec(compile(source, str(CLI), "exec"), m.__dict__)
    return m


SRC = CLI.read_text(encoding="utf-8")


# ------------------------------------------------------------------------------------------------------------------------------ helpers
def png_bytes(w, h, rows, depth=16, ctype=0, interlace=False, palette=None):
    """rows: list of rows of ints (grey) or tuples (colour channels). Filter 0 except where asked."""
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[ctype]

    def enc_row(vals):
        if depth == 16:
            return b"".join(struct.pack(">H", v) for pix in vals for v in (pix if isinstance(pix, tuple) else (pix,)))
        if depth == 8:
            return bytes(v for pix in vals for v in (pix if isinstance(pix, tuple) else (pix,)))
        bits = "".join(format(v, f"0{depth}b") for v in vals)
        bits += "0" * (-len(bits) % 8)
        return bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))
    raw = b""
    if not interlace:
        for r in rows:
            raw += b"\x00" + enc_row(r)
    else:
        for x0, y0, dx, dy in ((0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)):
            for y in range(y0, h, dy):
                sub = [rows[y][x] for x in range(x0, w, dx)]
                if sub:
                    raw += b"\x00" + enc_row(sub)
    out = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, depth, ctype, 0, 0, 1 if interlace else 0))
    if palette:
        out += chunk(b"PLTE", bytes(c for rgb in palette for c in rgb))
    return out + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")


def gen_ground_png(path, n=129, world=2000, edge=50):
    """A 16-bit heightmap whose ground is Y = max(-25, 30 + 0.03 (x + 2000) - 0.05 max(0, z - 500)) (the corpus ground fixture)."""
    side = 2 * (world + edge)
    rows = []
    for r in range(n):
        z = (0.5 - r / (n - 1)) * side
        rows.append([max(0, min(65535, round((max(-25.0, 30.0 + 0.03 * ((c / (n - 1) - 0.5) * side + 2000) - 0.05 * max(0.0, z - 500)) + 30.0) / 200.0 * 65535))) for c in range(n)])
    pathlib.Path(path).write_bytes(png_bytes(n, n, rows))
    pathlib.Path(path).with_name("heightmap.cfg").write_text("[World]\nWorld Size = 2000\nEdge Size = 50\nHeightmap Amount = 1\nSea Level Adjustment = 0.5\n")


def ground_fn(x, z):
    return max(-25.0, 30.0 + 0.03 * (x + 2000) - 0.05 * max(0.0, z - 500))


class Run:
    def __init__(self, code, out, err):
        self.returncode, self.stdout, self.stderr = code, out, err


def cli(M, args, expect=None):
    """Run M.main(args) in-process (the module under test may be a mutant); stdout / stderr / exit code are captured."""
    out, err = io.StringIO(), io.StringIO()
    code = 0
    with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
        try:
            M.main([str(a) for a in args])
        except SystemExit as e:
            code = e.code if isinstance(e.code, int) else (0 if e.code is None else 1)
    r = Run(code, out.getvalue(), err.getvalue())
    if expect is not None and code != expect:
        raise AssertionError(f"exit {code} (wanted {expect}): {r.stdout[-300:]} {r.stderr[-300:]}")
    return r


def run_cli(args, expect=None):
    """The REAL script as a subprocess (python3 -I)."""
    p = subprocess.run([sys.executable, "-I", "-B", str(CLI)] + [str(a) for a in args], capture_output=True, text=True)
    if expect is not None and p.returncode != expect:
        raise AssertionError(f"exit {p.returncode} (wanted {expect}): {p.stdout[-300:]} {p.stderr[-300:]}")
    return p


def validate_text(M, text, **kw):
    return M.validate_data(M.parse_text(text), kw.pop("radius", 10500.0), **kw)


def codes(res):
    return [i.code for i in res.issues]


def file_of(tmp, name, data):
    p = pathlib.Path(tmp) / name
    p.write_text(data if isinstance(data, str) else json.dumps(data))
    return p


SAMPLE = {"Version": 1, "Settings": {"RiverDepth": 4.0}, "Rivers": [
    {"id": "big", "name": "The Big One", "kind": "river", "source": None, "mouth": "sea", "depth": 5.0,
     "points": [{"x": 0, "z": 0, "width": 20}, {"x": 60, "z": 30, "width": 24}, {"x": 130, "z": 30}, {"x": 200, "z": -20, "width": 30, "bedY": 26.0}]},
    {"id": "brook", "kind": "stream", "source": "lake:tarn", "mouth": "river:big", "clear": 3,
     "points": [{"x": 60, "z": 200, "width": 3, "bedY": 80.0}, {"x": 80, "z": 150, "bedY": 78.5}, {"x": 90, "z": 90, "width": 4, "bedY": 60.0}, {"x": 100, "z": 40, "width": 5, "bedY": 40.0}]},
    {"id": "off", "kind": "stream", "enabled": False, "points": [[0, 300, 3, 50.0], [30, 300, 3, 49.0], [60, 300]]}]}


# ------------------------------------------------------------------------------------------------------------------------------ tests
def t_valid_sample(M):
    r = M.validate_data(M.to_jobj(SAMPLE), 10500.0)
    ok = [i.code for i in r.issues] == ["no-bed"] and len(r.rivers) == 3          # 'off' has a point without bedY
    return ok, f"{codes(r)}"


def t_clamp_values(M):
    r = validate_text(M, '{"Rivers":[{"id":"a","kind":"river","points":[{"x":0,"z":0,"width":5,"bedY":35},{"x":30,"z":0,"width":500,"bedY":10}]}]}')
    p = r.rivers[0].points
    ok = (p[0].width, p[1].width, p[0].bed, p[1].bed) == (8.0, 200.0, 29.0, 20.0) and codes(r) == ["width-clamped", "bed-clamped"]
    return ok, f"{[(q.width, q.bed) for q in p]} {codes(r)}"


def t_merge_rules(M):
    a = validate_text(M, '{"Rivers":[{"id":"a","kind":"river","points":[[0,0],[2,0],[3.99,0],[30,0]]}]}')           # 2.0 kept; 1.99 from the kept (2,0) merged
    b = validate_text(M, '{"Rivers":[{"id":"a","kind":"river","points":[[0,0],[10,0],[11,0]]}]}')                  # last always kept: replaces the 10
    c = validate_text(M, '{"Rivers":[{"id":"a","kind":"river","points":[[0,0],[1,0]]}]}')                          # the only kept point stays: two points, no warning
    ok = ([p.x for p in a.rivers[0].points] == [0, 2, 30] and codes(a) == ["points-merged"] and
          [p.x for p in b.rivers[0].points] == [0, 11] and codes(b) == ["points-merged"] and
          [p.x for p in c.rivers[0].points] == [0, 1] and codes(c) == [])
    return ok, f"{codes(a)} {codes(b)} {codes(c)}"


def t_world_edge(M):
    a = validate_text(M, '{"Rivers":[{"id":"a","kind":"river","points":[[0,0],[6300,8400]]}]}')
    b = validate_text(M, '{"Rivers":[{"id":"a","kind":"river","points":[[0,0],[6300,8400.001]]}]}')
    return codes(a) == [] and codes(b) == ["outside-world", "few-points"], f"{codes(a)} {codes(b)}"


def t_ids(M):
    r = validate_text(M, json.dumps({"Rivers": [{"id": "abc\n", "kind": "river", "points": [[0, 0], [9, 0]]}, {"id": "x" * 41, "kind": "river", "points": [[0, 0], [9, 0]]},
                                                {"id": "ok.1_a-b", "kind": "river", "points": [[0, 0], [9, 0]]}]}))
    return codes(r) == ["bad-id", "bad-id"] and [x.id for x in r.rivers] == ["ok.1_a-b"], f"{codes(r)}"


def t_limits(M):
    many = {"Rivers": [{"id": f"r{i}", "kind": "river", "points": [[i, 0], [i + 20, 0]]} for i in range(513)]}
    r = M.validate_data(many, 10500.0)
    big = lambda n: {"Rivers": [{"id": "b", "kind": "river", "points": [[i * 3.0, 0] for i in range(n)]}]}
    a, b = M.validate_data(big(2048), 10500.0), M.validate_data(big(2049), 10500.0)
    thirty = {"Rivers": [{"id": f"p{k}", "kind": "river", "points": [[i * 3.0 - 3000, -4000 + k * 10] for i in range(2000)]} for k in range(31)]}
    t = M.validate_data(thirty, 10500.0)
    ok = (codes(r) == ["limit-rivers"] and len(r.rivers) == 512 and codes(a) == [] and codes(b) == ["too-many-points"] and
          codes(t) == ["limit-points"] and len(t.rivers) == 30)
    return ok, f"{codes(r)} {len(r.rivers)} {codes(a)} {codes(b)} {codes(t)} {len(t.rivers)}"


def t_stop_and_one_bad_coordinate(M):
    r = validate_text(M, '{"Rivers":[{"id":"a","kind":"river","depth":99,"points":[[0,0],["x",1],[null,2]]},{"id":"b","kind":"oops","points":["x"]}]}')
    return codes(r) == ["depth-clamped", "bad-coordinate", "bad-kind"] and r.issues[1].point == 1, f"{codes(r)}"


def t_bed_level(M):
    r = validate_text(M, '{"Rivers":[{"id":"s","kind":"stream","points":[[0,0,3,50],[30,0,3,55],[60,0,3,52],[90,0,3,40],[120,0,3,45]]}]}')
    beds = [p.bed for p in r.rivers[0].points]
    return beds == [50, 50, 50, 40, 40] and codes(r) == ["bed-level"] and r.issues[0].point == 1, f"{beds} {codes(r)}"


def t_no_bed_no_groove(M):
    r = validate_text(M, '{"Rivers":[{"id":"s","kind":"stream","points":[[0,0,3,50],[30,0,3],[60,0,3,40]]}]}')
    return codes(r) == ["no-bed"] and r.rivers[0].no_groove and r.issues[0].point == 1, f"{codes(r)}"


def t_dup_keys_and_tokens(M):
    r = validate_text(M, '{"Version":1,"version":9,"Rivers":[{"id":"a","ID":"b","kind":"river","points":[{"x":NaN,"z":0},{"x":3,"z":0}]}]}')
    ok = codes(r) == ["dup-key", "dup-key", "bad-coordinate"] and r.issues[1].river == "a"
    return ok, f"{codes(r)} {[i.river for i in r.issues]}"


def t_links_and_geometry(M):
    lakes = {"tarn": (1000.0, 1000.0, 100.0)}
    data = {"Rivers": [
        {"id": "main", "kind": "river", "points": [[0, 0, 20], [300, 0, 20]]},
        {"id": "a", "kind": "river", "mouth": "river:main", "points": [[150, 100, 10], [150, 38.0, 10]]},
        {"id": "b", "kind": "river", "mouth": "river:main", "points": [[150, 100, 10], [150, 38.1, 10]]},
        {"id": "c", "kind": "stream", "source": "lake:tarn", "mouth": "lake:nowhere", "points": [[1136, 1000, 3, 50], [1200, 1000, 3, 49]]},
        {"id": "d", "kind": "river", "points": [[0, 0, 24], [30, 0, 24], [8, 2, 24]]}]}
    r = M.validate_data(data, 10500.0, lakes=lakes)
    got = [(i.code, i.river) for i in r.issues]
    want = [("mouth-far", "b"), ("source-far", "c"), ("unknown-link", "c"), ("sharp-turn", "d")]
    # order inside a river: links (unknown-link) come before geometry (source-far)
    want = [("mouth-far", "b"), ("unknown-link", "c"), ("source-far", "c"), ("sharp-turn", "d")]
    return got == want, f"{got}"


def t_ground_checks(M):
    hm = lambda x, z: ground_fn(x, z)
    r = M.validate_data({"Rivers": [
        {"id": "hover", "kind": "stream", "points": [[0, 0, 4, 95], [0, 50, 4, 94]]},
        {"id": "ok", "kind": "stream", "points": [[100, 0, 4, 89.5], [100, 50, 4, 89]]},
        {"id": "canyon", "kind": "river", "mouth": "sea", "points": [[1000, 0, 20], [1000, 100, 20]]},
        {"id": "contour", "kind": "stream", "points": [[x, 800, 30, round(ground_fn(x, 800) - 0.4, 2)] for x in (-1200, -1300, -1400, -1500)]},
        {"id": "fall", "kind": "stream", "points": [[-1500, z, 30, round(ground_fn(-1500, z) - 0.4, 2)] for z in (1000, 1100, 1200)]}]}, 2050.0, ground=hm)
    got = [(i.code, i.river, i.point) for i in r.issues]
    want = [("bed-above-ground", "hover", 0), ("overhang", "hover", 0), ("max-cut", "canyon", 0), ("mouth-not-sea", "canyon", 1), ("overhang", "contour", 0)]
    return got == want, f"{got}"


def t_round_trip_formats(M):
    base = M.validate_data(M.to_jobj(SAMPLE), 10500.0)
    sig = M.model_signature(base)
    out = []
    for compact in (True, False):
        doc = M.to_file(base, compact=compact)
        again = M.validate_data(M.parse_text(M.dumps_file(doc)), 10500.0)
        out.append(M.model_signature(again) == sig)
    full = M.validate_data(M.parse_text(M.dumps_file(M.to_file(base, full=True))), 10500.0)

    def resolved(res):            # --full writes every default, so a missing width / depth becomes explicit: compare with the defaults filled in
        o = M.model_signature(res)
        for r in o["rivers"]:
            dw = o["settings"]["RiverWidth" if r["kind"] == "river" else "StreamWidth"]
            for p in r["points"]:
                if p[2] is None:
                    p[2] = dw
        return o
    out.append(resolved(full) == resolved(base))
    comp = M.to_file(base, compact=True)
    shapes = all(isinstance(p, list) for r in comp["Rivers"] for p in r["points"]) and not any(isinstance(p, list) for r in M.to_file(base)["Rivers"] for p in r["points"])
    return all(out) and shapes, f"{out} {shapes}"


def t_cli_roundtrip_files(M):
    with tempfile.TemporaryDirectory() as tmp:
        src = file_of(tmp, "r.json", SAMPLE)
        c = pathlib.Path(tmp) / "c.json"
        e = pathlib.Path(tmp) / "e.json"
        cli(M, ["compact", src, "-o", c], 0)
        cli(M, ["expand", c, "-o", e], 0)
        sigs = []
        for f in (src, c, e):
            sigs.append(json.dumps(cli(M, ["validate", f, "--json"]).stdout and json.loads(cli(M, ["validate", f, "--json"]).stdout)["normalised"], sort_keys=True))
        arrays = any(isinstance(p, list) for r in json.loads(c.read_text())["Rivers"] for p in r["points"])
        objs = all(isinstance(p, dict) for r in json.loads(e.read_text())["Rivers"] for p in r["points"])
        refuse = cli(M, ["compact", src, "-o", c])                                    # exists: must not overwrite
        keys_ok = list(json.loads(e.read_text())) == ["Version", "Settings", "Rivers"] and e.read_text().endswith("}\n")
        return sigs[0] == sigs[1] == sigs[2] and arrays and objs and refuse.returncode == 1 and keys_ok, f"{sigs[0] == sigs[1]} {sigs[1] == sigs[2]} {arrays} {objs} {refuse.returncode} {keys_ok}"


def t_exit_codes_and_json(M):
    with tempfile.TemporaryDirectory() as tmp:
        good = file_of(tmp, "g.json", {"Rivers": [{"id": "a", "kind": "river", "points": [[0, 0], [30, 0]]}]})
        bad = file_of(tmp, "b.json", {"Rivers": [{"id": "a b", "kind": "river", "points": [[0, 0], [30, 0]]}]})
        junk = file_of(tmp, "j.json", "{ nope")
        a, b, c = cli(M, ["validate", good]), cli(M, ["validate", bad, "--json"]), cli(M, ["validate", junk, "--json"])
        d = cli(M, ["validate", bad])
        doc = json.loads(b.stdout)
        keys_ok = set(doc["issues"][0]) == {"severity", "code", "river", "point", "message"} and doc["errors"] == 1 and doc["ok"] is False
        return (a.returncode == 0 and b.returncode == 1 and c.returncode == 1 and d.returncode == 1 and keys_ok and
                json.loads(c.stdout)["issues"][0]["code"] == "bad-file" and "bad-id" in d.stdout), f"{a.returncode} {b.returncode} {c.returncode} {d.returncode} {keys_ok}"


def t_png_readers(M):
    with tempfile.TemporaryDirectory() as tmp:
        w, h = 11, 9
        vals = [[(x * 4000 + y * 301) % 65536 for x in range(w)] for y in range(h)]
        res = []
        for name, kw, conv in (
            ("g16", dict(depth=16, ctype=0), lambda v: v),
            ("g16-adam7", dict(depth=16, ctype=0, interlace=True), lambda v: v),
            ("g8", dict(depth=8, ctype=0), lambda v: (v >> 8) * 257),
            ("g4", dict(depth=4, ctype=0), lambda v: (v >> 12) * 65535 // 15),
        ):
            rows = [[(v >> 8) if kw["depth"] == 8 else ((v >> 12) if kw["depth"] == 4 else v) for v in r] for r in vals]
            p = pathlib.Path(tmp) / (name + ".png")
            p.write_bytes(png_bytes(w, h, rows, **kw))
            ww, hh, got = M.read_png_gray16(p)
            exp = [conv(v) for r in vals for v in r]
            res.append((name, ww == w and hh == h and list(got) == exp))
        # RGB 8: first channel; palette: red of the entry
        rows = [[(x * 20, 7, 9) for x in range(w)] for _ in range(h)]
        p = pathlib.Path(tmp) / "rgb.png"
        p.write_bytes(png_bytes(w, h, rows, depth=8, ctype=2))
        res.append(("rgb8", list(M.read_png_gray16(p)[2][:w]) == [x * 20 * 257 for x in range(w)]))
        pal = [(10, 0, 0), (200, 0, 0), (90, 0, 0)]
        rows = [[(x + y) % 3 for x in range(w)] for y in range(h)]
        p = pathlib.Path(tmp) / "pal.png"
        p.write_bytes(png_bytes(w, h, rows, depth=8, ctype=3, palette=pal))
        res.append(("palette", list(M.read_png_gray16(p)[2][:3]) == [10 * 257, 200 * 257, 90 * 257]))
        # a filtered file (Sub / Up / Average / Paeth) from a real encoder is covered by the corpus heightmap; a truncated file is refused
        p = pathlib.Path(tmp) / "bad.png"
        p.write_bytes(png_bytes(w, h, [[0] * w] * h)[:-30])
        try:
            M.read_png_gray16(p)
            res.append(("truncated", False))
        except (M.HeightmapError, zlib.error, struct.error):
            res.append(("truncated", True))
        return all(ok for _n, ok in res), str(res)


def t_filters(M):
    """All five PNG filters, written by hand, decode to the same pixels."""
    w, h, bpp = 7, 6, 2
    rows = [[(x * 997 + y * 3571) % 65536 for x in range(w)] for y in range(h)]
    raw_rows = [b"".join(struct.pack(">H", v) for v in r) for r in rows]
    out = b""
    prev = bytes(w * bpp)
    for y, line in enumerate(raw_rows):
        ft = y % 5
        f = bytearray()
        for i, b in enumerate(line):
            left = line[i - bpp] if i >= bpp else 0
            up = prev[i]
            ul = prev[i - bpp] if i >= bpp else 0
            pa, pb, pc = abs(up - ul), abs(left - ul), abs(left + up - 2 * ul)
            paeth = left if (pa <= pb and pa <= pc) else (up if pb <= pc else ul)           # independent of the module's _paeth
            pred = (0, left, up, (left + up) >> 1, paeth)[ft]
            f.append((b - pred) & 255)
        out += bytes([ft]) + bytes(f)
        prev = line
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 16, 0, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(out)) + chunk(b"IEND", b"")
    with tempfile.TemporaryDirectory() as tmp:
        p = pathlib.Path(tmp) / "f.png"
        p.write_bytes(png)
        ww, hh, got = M.read_png_gray16(p)
    ok_full = list(got) == [v for r in rows for v in r]
    # the lazy reader (used for ground checks) must agree, whatever order the rows are asked in
    with tempfile.TemporaryDirectory() as tmp:
        p = pathlib.Path(tmp) / "f.png"
        p.write_bytes(png)
        order = [(x, y) for y in range(h) for x in range(w)]
        import random
        random.Random(5).shuffle(order)
        lz = M.LazyPng(p)
        ok_lazy = all(lz.value(x, y) == rows[y][x] for x, y in order)
        lz2 = M.LazyPng(p)
        lz2.CACHE_ROWS = 2                               # tiny cache: rows are recomputed from the nearest self-contained row
        ok_small = all(lz2.value(x, y) == rows[y][x] for x, y in order)
    return ok_full and ok_lazy and ok_small, f"filters 0-4: full {ok_full}, lazy {ok_lazy}, lazy with a 2-row cache {ok_small}"


def t_heightmap_formula(M):
    """Y = 30 + (norm * Amount - 0.30) * 200 + (1 - 2 * SLA) * 200, bilinear, first/last pixel centre on the square's edge, top row = north."""
    with tempfile.TemporaryDirectory() as tmp:
        p = pathlib.Path(tmp) / "h.png"
        p.write_bytes(png_bytes(2, 2, [[0, 65535], [32768, 16384]]))
        hm = M.Heightmap(p, "[World]\nWorld Size = 100\nEdge Size = 0\nHeightmap Amount = 1.5\nSea Level Adjustment = 0.4\n", {"radius": 10000, "edge": 500})
        def y(v): return 30 + (v / 65535 * 1.5 - 0.30) * 200 + (1 - 2 * 0.4) * 200
        cases = [(-100, 100, y(0)), (100, 100, y(65535)), (-100, -100, y(32768)), (100, -100, y(16384)), (0, 100, y(32767.5)), (0, 0, y((0 + 65535 + 32768 + 16384) / 4)), (101, 0, None)]
        bad = []
        for x, z, want in cases:
            got = hm.sample(x, z)
            if (got is None) != (want is None) or (want is not None and abs(got - want) > 1e-6):
                bad.append((x, z, got, want))
        defaults = M.Heightmap(p, "", {"radius": 4000, "edge": 100})
        return not bad and defaults.radius == 4000 and defaults.edge == 100 and defaults.amount == 1.0 and defaults.sla == 0.5, f"{bad}"


def t_validate_with_heightmap_cli(M):
    with tempfile.TemporaryDirectory() as tmp:
        gen_ground_png(pathlib.Path(tmp) / "heightmap.png")
        rv = file_of(tmp, "r.json", {"Rivers": [
            {"id": "hover", "kind": "stream", "points": [[0, 0, 4, 95], [0, 50, 4, 94]]},
            {"id": "canyon", "kind": "river", "mouth": "sea", "points": [[1000, 0, 20], [1000, 100, 20]]}]})
        p = cli(M, ["validate", rv, "--json", "--heightmap", pathlib.Path(tmp) / "heightmap.png", "--world-radius", "2000", "--edge-size", "50"])
        d = json.loads(p.stdout)
        got = [(i["code"], i["river"]) for i in d["issues"]]
        q = cli(M, ["validate", rv, "--json", "--world-radius", "2000", "--edge-size", "50"])
        d2 = json.loads(q.stdout)
        skipped = [i for i in d2["issues"]] == [] and any("skipped" in n for n in d2["notes"])
        miss = json.loads(cli(M, ["validate", rv, "--json", "--heightmap", pathlib.Path(tmp) / "nope.png"]).stdout)
        return got == [("bed-above-ground", "hover"), ("overhang", "hover"), ("max-cut", "canyon"), ("mouth-not-sea", "canyon")] and skipped and any("not found" in n for n in miss["notes"]), f"{got} {skipped}"


def t_profile(M):
    with tempfile.TemporaryDirectory() as tmp:
        gen_ground_png(pathlib.Path(tmp) / "heightmap.png")
        rv = file_of(tmp, "r.json", {"Rivers": [
            {"id": "down", "kind": "stream", "points": [{"x": -1000, "z": 800, "width": 3}, {"x": -1100, "z": 800}, {"x": -1200, "z": 800, "bedY": 30.0}, {"x": -1300, "z": 800}, {"x": -1400, "z": 800}]},
            {"id": "up", "kind": "stream", "points": [[-1400, 100, 3], [-1300, 100, 3], [-1200, 100, 3]]},
            {"id": "riv", "kind": "river", "depth": 4, "points": [[0, 0, 20], [50, 0, 20, 25]]}]})
        out = pathlib.Path(tmp) / "o.json"
        cli(M, ["profile", rv, "--heightmap", pathlib.Path(tmp) / "heightmap.png", "--world-radius", "2000", "--edge-size", "50", "-o", out], 0)
        doc = json.loads(out.read_text())
        down = [p.get("bedY") for p in doc["Rivers"][0]["points"]]
        up = [p.get("bedY") for p in doc["Rivers"][1]["points"]]
        riv = [p.get("bedY") for p in doc["Rivers"][2]["points"]]
        g = lambda x, z: ground_fn(x, z) - 0.4
        # 'down' runs toward lower x: ground falls; running minimum of ground - 0.4 never climbing; the given 30.0 stays
        want_down0 = round(g(-1000, 800), 3)
        monotone = all(b <= a + 1e-9 for a, b in zip(down, down[1:]) if a is not None and b is not None)
        up_want = [round(g(-1400, 100), 3)] + [round(g(-1400, 100), 3)] * 2          # uphill: stays at the lowest value so far
        out2 = pathlib.Path(tmp) / "o2.json"
        cli(M, ["profile", rv, "--heightmap", pathlib.Path(tmp) / "heightmap.png", "--world-radius", "2000", "--edge-size", "50", "--rivers-too", "-o", out2], 0)
        riv2 = [p.get("bedY") for p in json.loads(out2.read_text())["Rivers"][2]["points"]]
        close = lambda a, b: all(abs(x - y) < 0.05 for x, y in zip(a, b)) and len(a) == len(b)       # the 16-bit map is sampled bilinearly: +-0.002 m
        ok = (abs(down[0] - want_down0) < 0.05 and down[2] == 30.0 and monotone and down[1] is not None and down[4] is not None and
              abs(down[1] - round(g(-1100, 800), 3)) < 0.05 and down[3] == 30.0 and down[4] == 30.0 and
              close(up, up_want) and riv == [None, 25.0] and riv2 == [26.0, 25.0])
        return ok, f"down {down} up {up} riv {riv} {riv2}"


def t_smooth(M):
    with tempfile.TemporaryDirectory() as tmp:
        src = file_of(tmp, "r.json", {"Rivers": [
            {"id": "w", "kind": "river", "points": [[0, 0, 20], [100, 60, 30], [200, 0, 20], [300, 80, 40]]},
            {"id": "s", "kind": "stream", "points": [[0, 200, 3, 90], [60, 260, 4, 80], [120, 200, 3, 60], [180, 260, 4, 50]]}]})
        res = []
        for extra in ([], ["--chaikin", "2"]):
            out = pathlib.Path(tmp) / ("o%d.json" % len(extra))
            cli(M, ["smooth", src, "--spacing", "10", "-o", out] + extra, 0)
            doc = json.loads(out.read_text())
            for r, orig in zip(doc["Rivers"], json.loads(src.read_text())["Rivers"]):
                pts = r["points"]
                o = orig["points"]
                first_ok = (pts[0]["x"], pts[0]["z"]) == tuple(o[0][:2]) and (pts[-1]["x"], pts[-1]["z"]) == tuple(o[-1][:2])
                gaps = [math.hypot(b["x"] - a["x"], b["z"] - a["z"]) for a, b in zip(pts, pts[1:])]
                spaced = all(7.0 <= g <= 10.001 for g in gaps[:-1]) and 0 < gaps[-1] <= 15.001       # chords of an arc-length spacing of 10 m; the last gap is 10..15 (a too-short tail is absorbed)
                more = len(pts) > len(o)
                widths = [p.get("width") for p in pts]
                wok = widths[0] == o[0][2] and widths[-1] == o[-1][2] and all(w is not None for w in widths) and all(min(x[2] for x in o) - 1e-6 <= w <= max(x[2] for x in o) + 1e-6 for w in widths)
                beds_ok = True
                if r["kind"] == "stream":
                    beds = [p["bedY"] for p in pts]
                    beds_ok = beds[0] == 90 and beds[-1] == 50 and all(b2 <= b1 + 1e-9 for b1, b2 in zip(beds, beds[1:]))
                res.append((r["id"], bool(extra), first_ok, spaced, more, wok, beds_ok))
        return all(all(x[2:]) for x in res), str(res)


def t_smooth_is_smoother(M):
    """Catmull-Rom passes through the original points; the smoothed polyline's turning angles are smaller than the original's."""
    pts = [M.Pt(0.0, 0.0, None, None, 0), M.Pt(100.0, 0.0, None, None, 1), M.Pt(100.0, 100.0, None, None, 2), M.Pt(200.0, 100.0, None, None, 3)]
    dense = M.catmull_dense(pts)
    through = all(min(math.hypot(d[0] - p.x, d[1] - p.z) for d in dense) < 1e-9 for p in pts)
    def max_turn(seq):
        t = 0.0
        for a, b, c in zip(seq, seq[1:], seq[2:]):
            v1 = (b[0] - a[0], b[1] - a[1]); v2 = (c[0] - b[0], c[1] - b[1])
            l1, l2 = math.hypot(*v1), math.hypot(*v2)
            if l1 and l2:
                t = max(t, math.acos(max(-1, min(1, (v1[0] * v2[0] + v1[1] * v2[1]) / (l1 * l2)))))
        return t
    raw = [(p.x, p.z) for p in pts]
    return through and max_turn(dense) < max_turn(raw) * 0.2, f"{max_turn(dense):.3f} < {max_turn(raw) * 0.2:.3f}"


def t_from_lines(M):
    with tempfile.TemporaryDirectory() as tmp:
        gj = {"type": "FeatureCollection", "features": [
            {"type": "Feature", "properties": {"name": "Big Water", "kind": "river", "width": 30}, "geometry": {"type": "LineString", "coordinates": [[0, 0], [100, 50], [200, 50]]}},
            {"type": "Feature", "properties": {"id": "multi", "kind": "stream", "width": 4}, "geometry": {"type": "MultiLineString", "coordinates": [[[0, 100], [50, 100]], [[0, 200], [50, 200], [80, 230]]]}},
            {"type": "Feature", "properties": {}, "geometry": {"type": "Point", "coordinates": [1, 1]}},
            {"type": "Feature", "properties": {"name": "Big Water"}, "geometry": {"type": "LineString", "coordinates": [[0, 300], [100, 300]]}}]}
        src = file_of(tmp, "x.geojson", gj)
        out = pathlib.Path(tmp) / "o.json"
        p = cli(M, ["from-lines", src, "-o", out, "--kind", "river"])
        doc = json.loads(out.read_text())
        ids = [r["id"] for r in doc["Rivers"]]
        geo_ok = (p.returncode == 0 and ids == ["Big-Water", "multi-1", "multi-2", "Big-Water-2"] and doc["Rivers"][0]["points"][0] == {"x": 0.0, "z": 0.0, "width": 30.0} and
                  doc["Rivers"][1]["kind"] == "stream" and doc["Rivers"][3]["kind"] == "river" and doc["Rivers"][0].get("name") == "Big Water" and list(doc) == ["Version", "Settings", "Rivers"])
        v = cli(M, ["validate", out], 0)
        csv_text = "id,x,z,width,bedY\nrv,0,0,24,\nrv,40,10,26,\nbk,0,50,3,80\nbk,30,50,3,78\n# comment\nbk,60,50,,70\n"
        csrc = pathlib.Path(tmp) / "x.csv"
        csrc.write_text(csv_text)
        out2 = pathlib.Path(tmp) / "o2.json"
        cli(M, ["from-lines", csrc, "-o", out2, "--kind", "stream", "--width", "5"], 0)
        d2 = json.loads(out2.read_text())
        csv_ok = ([r["id"] for r in d2["Rivers"]] == ["rv", "bk"] and d2["Rivers"][1]["points"][2] == {"x": 60.0, "z": 50.0, "width": 5.0, "bedY": 70.0} and d2["Rivers"][0]["points"][0].get("bedY") is None and d2["Rivers"][0]["points"][0]["width"] == 24.0 and d2["Rivers"][0]["points"][1]["width"] == 26.0)
        csv2 = pathlib.Path(tmp) / "y.csv"
        csv2.write_text("a,0,0\na,30,0\nb,0,50,6,40\nb,30,50,6,39\n")
        out3 = pathlib.Path(tmp) / "o3.json"
        cli(M, ["from-lines", csv2, "-o", out3], 0)
        csv2_ok = [r["id"] for r in json.loads(out3.read_text())["Rivers"]] == ["a", "b"]
        refuse = cli(M, ["from-lines", csv2, "-o", out3])
        return geo_ok and csv_ok and csv2_ok and refuse.returncode == 1 and v.returncode == 0, f"{ids} {geo_ok} {csv_ok} {csv2_ok} {refuse.returncode}"


def t_info(M):
    with tempfile.TemporaryDirectory() as tmp:
        src = file_of(tmp, "r.json", SAMPLE)
        (pathlib.Path(tmp) / "world.json").write_text(json.dumps({"WorldRadius": 32000, "EdgeSize": 1000, "Layout": "scaled"}))
        p = cli(M, ["info", src], 0)
        t = p.stdout
        return ("radius 32000 m + edge 1000 m = total radius 33000 m" in t and "RiverDepth" in t and "* RiverDepth" in t and "big" in t and "brook" in t and "DISABLED" in t and "Rivers kept: 3 (1 river, 2 stream)" in t), t[:300]


def t_normalize_idempotent(M):
    with tempfile.TemporaryDirectory() as tmp:
        src = file_of(tmp, "r.json", {"Rivers": [{"id": "a", "kind": " River ", "points": [[0, 0, 5, 40], [1, 0], [30, 0, 500]]}, {"id": "bad id", "kind": "river", "points": []}]})
        a = cli(M, ["normalize", src], 1)                                               # has an error: refused
        b = cli(M, ["normalize", src, "--drop-invalid"], 0)
        n1 = pathlib.Path(tmp) / "n1.json"
        n1.write_text(b.stdout)
        c = cli(M, ["normalize", n1], 0)
        full = cli(M, ["normalize", n1, "--full"], 0)
        d = json.loads(b.stdout)
        ok = (c.stdout == b.stdout and len(d["Rivers"]) == 1 and d["Rivers"][0]["points"][0] == {"x": 0.0, "z": 0.0, "width": 8.0, "bedY": 29.0} and
              "RiverWidth" in json.loads(full.stdout)["Settings"] and a.returncode == 1)
        return ok, b.stdout[:200]


def t_corpus(M):
    if not (CORPUS / "expected.json").exists():
        return True, "SKIPPED: no corpus"
    expected = json.loads((CORPUS / "expected.json").read_text())
    cfg = json.loads((CORPUS / "corpus-config.json").read_text())
    lakes = M.lakes_from_data(json.loads((CORPUS / "lakes.json").read_text()))
    bad = []
    for name, want in expected.items():
        c = dict(cfg["_default"], **cfg.get(name, {}))
        try:
            data = M.parse_text((CORPUS / name).read_text(encoding="utf-8-sig"))
        except json.JSONDecodeError:
            got = [{"severity": "error", "code": "bad-file", "river": None}]
        else:
            r = M.validate_data(data, c["worldTotalRadius"], lakes if c["lakes"] else None)
            got = [dict({"severity": i.severity, "code": i.code, "river": i.river}, **({"point": i.point} if i.point is not None else {})) for i in r.issues]
        if got != want:
            bad.append(name)
    return not bad, f"{len(expected)} files, differing: {bad[:5]}"


def t_subprocess_smoke(M):
    """The real script, run as `python3 -I river_cli.py`, behaves like the in-process module."""
    with tempfile.TemporaryDirectory() as tmp:
        good = file_of(tmp, "g.json", {"Rivers": [{"id": "a", "kind": "river", "points": [[0, 0], [30, 0]]}]})
        bad = file_of(tmp, "b.json", {"Rivers": [{"id": "", "kind": "river", "points": [[0, 0], [30, 0]]}]})
        a, b = run_cli(["validate", good]), run_cli(["validate", bad, "--json"])
        h = run_cli(["--help"])
        return a.returncode == 0 and b.returncode == 1 and json.loads(b.stdout)["issues"][0]["code"] == "no-id" and "from-lines" in h.stdout, f"{a.returncode} {b.returncode}"


TESTS = [t_subprocess_smoke, t_valid_sample, t_clamp_values, t_merge_rules, t_world_edge, t_ids, t_limits, t_stop_and_one_bad_coordinate, t_bed_level, t_no_bed_no_groove,
         t_dup_keys_and_tokens, t_links_and_geometry, t_ground_checks, t_round_trip_formats, t_cli_roundtrip_files, t_exit_codes_and_json, t_png_readers,
         t_filters, t_heightmap_formula, t_validate_with_heightmap_cli, t_profile, t_smooth, t_smooth_is_smoother, t_from_lines, t_info, t_normalize_idempotent, t_corpus]
SUBPROCESS_TESTS = {"t_subprocess_smoke"}          # tests of the real file only (a mutant is not a file)


def run_suite(M, only_inprocess=False):
    results = []
    for t in TESTS:
        if only_inprocess and t.__name__ in SUBPROCESS_TESTS:
            continue
        try:
            ok, detail = t(M)
        except Exception as e:  # noqa: BLE001
            ok, detail = False, f"EXCEPTION {type(e).__name__}: {e}"
        results.append((t.__name__, bool(ok), str(detail)))
    return results


def mutate(*pairs):
    s = SRC
    for a, b in pairs:
        if a not in s:
            raise SystemExit(f"mutation anchor missing: {a!r}")
        s = s.replace(a, b)
    return load_module(s, "river_cli_mutant")


def main():
    failures = 0
    M = load_module(SRC)
    for name, ok, detail in run_suite(M):
        print(("PASS " if ok else "FAIL ") + name + "  " + detail[:230].replace("\n", " "))
        failures += 0 if ok else 1
    print()
    controls = [
        ("merge distance 4.0 -> 3.0 (1.73 m)", [("if dx * dx + dz * dz < MERGE_M * MERGE_M:", "if dx * dx + dz * dz < 3.0:")], {"t_merge_rules", "t_corpus"}),
        ("outside-world > becomes >=", [("if p.x * p.x + p.z * p.z > R2:", "if p.x * p.x + p.z * p.z >= R2:")], {"t_world_edge", "t_corpus"}),
        ("id matched with re.match + $ (accepts a trailing newline)", [('ID_RE = re.compile(r"[A-Za-z0-9._-]{1,40}")', 'ID_RE = re.compile(r"[A-Za-z0-9._-]{1,40}\\n?")')], {"t_ids", "t_corpus"}),
        ("the last point is no longer always kept", [("if j == len(inside) - 1:", "if False:")], {"t_merge_rules", "t_corpus"}),
        ("river bedY limit 29 -> 30", [("lo, hi = SEA - 10.0, SEA - 1.0", "lo, hi = SEA - 10.0, SEA")], {"t_clamp_values", "t_corpus"}),
        ("stream levelling removed", [("if prev is not None and p.bed > prev:", "if False:")], {"t_bed_level", "t_corpus"}),
        ("512 rivers limit -> 600", [("MAX_RIVERS = 512", "MAX_RIVERS = 600")], {"t_limits", "t_corpus"}),
        ("dup-key detection removed", [("elif not dup:", "elif False:")], {"t_dup_keys_and_tokens", "t_corpus"}),
        ("bad-coordinate no longer stops the river", [("sink.add(\"error\", \"bad-coordinate\", rid, pi, f\"point {pi} has no finite x and z\")\n                bad = True\n                break", "sink.add(\"error\", \"bad-coordinate\", rid, pi, f\"point {pi} has no finite x and z\")\n                bad = False\n                continue")], {"t_stop_and_one_bad_coordinate", "t_corpus", "t_clamp_values"}),
        ("mouth-far uses vertices", [("d = polyline_dist(last.x, last.z, tgt.points)", "d = min(math.hypot(last.x - p.x, last.z - p.z) for p in tgt.points)")], {"t_corpus"}),
        ("bed-above-ground tolerance 0.05 -> 5", [("p.bed > gv + 0.05", "p.bed > gv + 5.0")], {"t_ground_checks"}),
        ("overhang threshold 0.75 -> 7.5", [("> 0.75:", "> 7.5:")], {"t_ground_checks"}),
        ("heightmap formula: sea shift dropped", [("self.shift = (1.0 - 2.0 * self.sla) * 200.0", "self.shift = 0.0")], {"t_heightmap_formula"}),
        ("PNG Paeth filter wrong", [("return a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)", "return a")], {"t_filters"}),
        ("LazyPng Paeth wrong", [("line[i] = (line[i] + (a if (pa <= pb and pa <= pc) else (b if pb <= pc else c))) & 255", "line[i] = (line[i] + a) & 255")], {"t_filters"}),
        ("LazyPng Average wrong", [("line[i] = (line[i] + ((line[i - bpp] + prev[i]) >> 1)) & 255", "line[i] = (line[i] + prev[i]) & 255")], {"t_filters"}),
        ("compact drops bedY", [("f(p.bed) if _emit_bed(p, kind, full) else None]", "None]")], {"t_round_trip_formats"}),
        ("smooth: resample forgets the end point", [("    out.append(last)\n    return out", "    return out")], {"t_smooth"}),
        ("smooth: widths not interpolated", [("out.append((x, z, _lerp_attr(p1.width, p2.width, t), _lerp_attr(p1.bed, p2.bed, t, False)))", "out.append((x, z, None, _lerp_attr(p1.bed, p2.bed, t, False)))")], {"t_smooth"}),
        ("smooth: streams may climb (bed fixed to the start)", [("if prev is not None and p.bed > prev:\n                        p.bed = prev\n                    prev = p.bed", "pass")], set()),
        ("profile: not a running minimum (ground - 0.4 each time)", [("if prev is not None and val > prev:\n                val = prev", "if False:\n                val = prev")], {"t_profile"}),
        ("profile: ground - 0.4 -> ground - 0.2", [("val = gv - 0.4", "val = gv - 0.2")], {"t_profile"}),
        ("compact/expand: gaps lose their place", [("    while a and a[-1] is None:\n        a.pop()\n    return a", "    a = [v for v in a if v is not None]\n    return a")], {"t_round_trip_formats", "t_cli_roundtrip_files"}),
        ("from-lines: MultiLineString parts merged", [('parts = [geom.get("coordinates")] if t == "LineString" else (geom.get("coordinates") if t == "MultiLineString" else [])', 'parts = [geom.get("coordinates")] if t == "LineString" else ([[c for part in geom.get("coordinates") for c in part]] if t == "MultiLineString" else [])')], {"t_from_lines"}),
        ("from-lines: CSV width column ignored", [('groups[rid].append(_pt(x, z, w if w is not None else args.width, _num(cell("bedy"))))', 'groups[rid].append(_pt(x, z, args.width, _num(cell("bedy"))))')], {"t_from_lines"}),
        ("validate exit code always 0", [("sys.exit(1 if ne else 0)", "sys.exit(0)")], {"t_exit_codes_and_json"}),
        ("normalize without --drop-invalid does not refuse", [("if res.fatal or (res.errors and not getattr(args, \"drop_invalid\", False)):", "if res.fatal:")], {"t_normalize_idempotent"}),
    ]
    for label, pairs, must in controls:
        Mm = mutate(*pairs)
        res = run_suite(Mm, only_inprocess=True)
        failed = {n for n, ok, _d in res if not ok}
        if not must:
            continue
        hit = bool(failed & must) and bool(failed)
        print(("PASS " if hit else "FAIL ") + f"NEGATIVE CONTROL {label}: failed {sorted(failed)}")
        failures += 0 if hit else 1
    print("\nALL PASSED" if failures == 0 else f"\n{failures} FAILED")
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
