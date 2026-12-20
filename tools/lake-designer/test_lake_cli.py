#!/usr/bin/env python3
"""Tests for lake_cli.py (stdlib only):   python3 -I test_lake_cli.py
Tests are functions of the module under test; the NEGATIVE CONTROLS run the same suite against mutated copies of the source (each must fail something)."""
import contextlib
import io
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import types

HERE = pathlib.Path(__file__).resolve().parent
CLI = HERE / "lake_cli.py"
SRC = CLI.read_text(encoding="utf-8")
tempfile.tempdir = os.environ.get("TMPDIR") or "/home/rohan/valheim-testbed/scratch/betterworlds-922449cb/tmp"
os.makedirs(tempfile.tempdir, exist_ok=True)


def load_module(source, name="lake_cli_under_test"):
    m = types.ModuleType(name)
    m.__file__ = str(CLI)
    sys.modules[name] = m
    sys.path.insert(0, str(HERE.parent))
    exec(compile(source, str(CLI), "exec"), m.__dict__)
    return m


class Run:
    def __init__(self, code, out, err):
        self.returncode, self.stdout, self.stderr = code, out, err


def cli(M, args, expect=None):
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


TARN = """# name;x;z;level;minX;minZ;maxX;maxZ;depth;MapLevel;OutX;OutZ;Floor;Width
Mistveil Tarn;1200.5;2400;130.0;1000;2200;1400;2600;14

Twin Tarn;4520;3040;123.4;4300;2830;4760;3260;12;125;4600;3100;123.5;2.5
Twin Tarn;-4000;1000;150;-4100;900;-3900;1100;300
Low Pond;100;100;29;-50;-50;250;250;3
too few;1;2;3
Comma;1,5;2;3;4;5;6;7;8
# a comment
Huge;0;0;200;-6000;-6000;6000;6000;5
Tiny;50;50;60;45;45;55;55;5;60
Reversed;0;0;100;100;100;-100;-100;5
"""


def t_from_tarn_fields(M):
    lakes, warns = M.parse_tarn(TARN)
    by = {l["Name"]: l for l in lakes}
    mist = lakes[0]
    twin = lakes[1]
    ok = (len(lakes) == 7 and mist["Id"] == "Mistveil-Tarn" and mist["Name"] == "Mistveil Tarn" and
          mist["Center"] == {"x": 1200.5, "y": 130.0, "z": 2400.0} and mist["WaterLevel"] == 130.0 and mist["CurrentLevel"] == 130.0 and
          mist["Box"] == {"MinX": 1000.0, "MinZ": 2200.0, "MaxX": 1400.0, "MaxZ": 2600.0} and mist["BedDepth"] == 14.0 and
          abs(mist["Radius"] - 400 / 2 / 1.35) < 0.001 and mist["Excavated"] is False and mist["HasRiverOutlet"] is True and mist["HasWaterfall"] is True and
          "OutletPos" not in mist and "Cut" not in mist)
    ok2 = (twin["WaterLevel"] == 125.0 and twin["CurrentLevel"] == 123.4 and twin["Center"]["y"] == 125.0 and twin["OutletPos"]["x"] == 4600.0 and twin["OutletPos"]["z"] == 3100.0 and
           twin["Cut"] == {"X": 4600.0, "Z": 3100.0, "Floor": 123.5, "Width": 2.5} and abs(twin["Radius"] - 460 / 2 / 1.35) < 0.001)
    third = lakes[2]
    ok3 = (third["Id"] == "Twin-Tarn-2" and third["BedDepth"] == 60.0 and by["Low Pond"]["WaterLevel"] == 29.0)
    ok4 = by["Huge"]["Radius"] == 2000.0 and by["Tiny"]["Radius"] == 5.0 and by["Tiny"]["WaterLevel"] == 60.0 and "Cut" not in by["Tiny"]
    ok5 = by["Reversed"]["Box"] == {"MinX": -100.0, "MinZ": -100.0, "MaxX": 100.0, "MaxZ": 100.0}
    w = " ".join(warns)
    ok6 = "SEA" in w and "line 6" in w and "line 7" in w and "Radius clamped" in w and "depth 300" in w
    return ok and ok2 and ok3 and ok4 and ok5 and ok6, f"{ok} {ok2} {ok3} {ok4} {ok5} {ok6} {warns}"


def t_from_tarn_file_and_merge(M):
    with tempfile.TemporaryDirectory() as tmp:
        src = pathlib.Path(tmp) / "w.txt"
        src.write_text(TARN)
        out = pathlib.Path(tmp) / "lakes.json"
        r = cli(M, ["from-tarn", src, "-o", out], 0)
        text = out.read_text()
        d = json.loads(text)
        ordered = list(d)[:6] == ["FastMergeEnabled", "ElevatedLakesEnabled", "RiversAndWaterfallsEnabled", "LakeDrainageEnabled", "DrainageTimeScale", "RefillPerHour"]
        newkeys = all(k in d for k in M.NEW_KEYS) and d["LakeBodies"] == "basin" and d["DepthScale"] == 0.5 and d["AutoStreamMaxLength"] == 3000.0
        once = all(sum(1 for k in d if k.lower() == m.lower()) == 1 for m in d)
        refuse = cli(M, ["from-tarn", src, "-o", out])
        existing = pathlib.Path(tmp) / "old.json"
        existing.write_text(json.dumps({"DepthScale": 1.7, "LakeBodies": "disc", "Lakes": [
            {"Id": "Mistveil-Tarn", "Name": "OLD", "Center": {"x": 0, "y": 40, "z": 0}, "WaterLevel": 40, "Radius": 10, "BedDepth": 3},
            {"Id": "mine", "Name": "Mine", "Center": {"x": 9, "y": 90, "z": 9}, "WaterLevel": 90, "Radius": 10, "BedDepth": 3}]}))
        merged = pathlib.Path(tmp) / "m.json"
        cli(M, ["from-tarn", src, "--merge", existing, "-o", merged], 0)
        m = json.loads(merged.read_text())
        ids = [l["Id"] for l in m["Lakes"]]
        merge_ok = (ids[0] == "Mistveil-Tarn" and m["Lakes"][0]["Name"] == "Mistveil Tarn" and "mine" in ids and len(ids) == 8 and m["DepthScale"] == 1.7 and m["LakeBodies"] == "disc" and
                    "FastMergeEnabled" not in m)
        return r.returncode == 0 and text.endswith("}\n") and ordered and newkeys and once and refuse.returncode == 1 and merge_ok, f"{ordered} {newkeys} {once} {refuse.returncode} {merge_ok} {ids}"


def t_from_tarn_nothing(M):
    with tempfile.TemporaryDirectory() as tmp:
        src = pathlib.Path(tmp) / "w.txt"
        src.write_text("# only comments\n\nbad;1;2\n")
        r = cli(M, ["from-tarn", src, "-o", pathlib.Path(tmp) / "o.json"])
        return r.returncode == 1 and not (pathlib.Path(tmp) / "o.json").exists(), f"{r.returncode}"


def info_text(M, lakes_doc, extra=()):
    with tempfile.TemporaryDirectory() as tmp:
        p = pathlib.Path(tmp) / "lakes.json"
        p.write_text(lakes_doc if isinstance(lakes_doc, str) else json.dumps(lakes_doc))
        r = cli(M, ["info", p] + list(extra))
        return r


def lake(**kw):
    d = {"Id": "a", "Name": "A", "Center": {"x": 100, "y": 90, "z": 100}, "WaterLevel": 90, "Radius": 100, "BedDepth": 10, "HasRiverOutlet": True, "HasWaterfall": True}
    d.update(kw)
    return d


def t_info_keys_and_defaults(M):
    r = info_text(M, {"Lakes": [lake()]})
    t = r.stdout
    names = ["LakeBodies", "DepthScale", "LakeBedClearing", "LakeBedShore", "AutoStreams", "AutoStreamWidth", "AutoStreamDepth", "AutoStreamMaxLength"]
    return r.returncode == 0 and all(n in t for n in names) and "basin" in t and "(default)" in t and "WARNING" not in t, t[:400]


def t_info_ranges(M):
    r = info_text(M, {"DepthScale": 5, "LakeBedShore": -1, "AutoStreamWidth": 99, "AutoStreamDepth": 0.05, "AutoStreamMaxLength": 20, "DrainageTimeScale": 50, "RefillPerHour": -2,
                      "LakeBodies": "sphere", "Lakes": [lake(Radius=3000), lake(Id="b", Radius=2), lake(Id="c", BedDepth=100), lake(Id="a")]})
    t = r.stdout
    need = ["DepthScale 5 is outside 0..3", "LakeBedShore -1 is outside 0..10", "AutoStreamWidth 99 is outside 1..30", "AutoStreamDepth 0.05 is outside 0.2..3",
            "AutoStreamMaxLength 20 is outside 50..10000", "DrainageTimeScale 50 is outside 0.1..20", "RefillPerHour -2 is outside 0..20", "LakeBodies must be",
            "Radius 3000 is outside 5..2000", "Radius 2 is outside 5..2000", "BedDepth 100 is outside 1..60", "also used by Lakes[0]"]
    miss = [n for n in need if n not in t]
    return not miss, f"missing {miss}"


def t_info_radius_2000_ok_and_max_lakes(M):
    r = info_text(M, {"Lakes": [lake(Radius=2000)]})
    many = info_text(M, {"Lakes": [lake(Id=f"l{i}") for i in range(1025)]})
    return "Radius 2000" not in r.stdout.split("WARNING")[-1] and "WARNING" not in r.stdout and "only the first 1024 are kept" in many.stdout and "(the game keeps at most 1024)" in many.stdout, r.stdout[-200:]


def t_info_sea(M):
    r = info_text(M, {"Lakes": [lake(WaterLevel=30.2, Id="s1"), lake(WaterLevel=30.21, Id="s2"), lake(WaterLevel=12, Id="s3")]})
    t = r.stdout
    lines = [l for l in t.splitlines() if "<-- this is the SEA" in l]
    return len(lines) == 2 and "[1]" in lines[0] and "[3]" in lines[1] and t.count("THIS IS THE SEA") == 2 and "WaterLevel 30.2 m is at or under 30.2 m" in t, f"{len(lines)}"


def t_info_box(M):
    ok_box = {"MinX": 0, "MinZ": 0, "MaxX": 200, "MaxZ": 200}
    r = info_text(M, {"Lakes": [lake(Box=ok_box, Id="ok"), lake(Id="small", Box={"MinX": 90, "MinZ": 90, "MaxX": 105, "MaxZ": 105}), lake(Id="huge", Box={"MinX": -4000, "MinZ": 0, "MaxX": 4000, "MaxZ": 200}),
                      lake(Id="away", Box={"MinX": 500, "MinZ": 500, "MaxX": 700, "MaxZ": 700}), lake(Id="bad", Box={"MinX": "a", "MinZ": 0, "MaxX": 200, "MaxZ": 200}),
                      lake(Id="swap", Box={"MinX": 200, "MinZ": 200, "MaxX": 0, "MaxZ": 0})]})
    t = r.stdout
    need = ["Box: x 0..200, z 0..200 (200 x 200 m)  OK", "the Box is 15 x 15 m; each side must be 16 to 6000 m", "the Box is 8000 x 200 m", "does not contain the lake's Center",
            "a side of the Box is not a number"]
    miss = [n for n in need if n not in t]
    sw = t.split("Box: x 0..200, z 0..200")
    return not miss and len(sw) == 3, f"missing {miss} {len(sw)}"


def t_info_cut_and_flags(M):
    r = info_text(M, {"Lakes": [lake(Id="drained", CurrentLevel=88.5, Cut={"X": 5, "Z": 6, "Floor": 88.0, "Width": 1.5}, Excavated=True, OutletPos={"x": 10, "y": 0, "z": 20}),
                                lake(Id="full", Cut={"X": 5, "Z": 6, "Floor": 88.0, "Width": 1.5}, HasRiverOutlet=False, HasWaterfall=False),
                                lake(Id="badcut", Cut={"X": 5})]})
    t = r.stdout
    ok = ("drained: CurrentLevel 88.50 m is 1.50 m under the full level" in t and "Cut (written by the game when a trench drains the lake): at (5, 6), floor Y 88.00 m, width 1.50 m" in t and
          "(the lake is full, so the game ignores this Cut)" in t and "excavated yes" in t and "outlet no" in t and "waterfall no" in t and "OutletPos 10,20" in t and
          "Cut needs numeric X, Z, Floor and Width" in t and "basin: excavated" in t)
    return ok, t[-600:]


def t_info_basin_lines(M):
    r = info_text(M, {"Lakes": [lake(Id="plain", Radius=100)]})
    t = r.stdout
    return "not excavated and no Box" in t and "+-151 m" in t and "may be nothing" in t, t[-300:]


def t_info_case_insensitive_and_dups(M):
    r = info_text(M, '{"lakes":[{"id":"a","NAME":"Lower","center":{"X":5,"Z":6},"waterlevel":95,"RADIUS":30}],"depthscale":2.5,"DepthScale":1.0}')
    t = r.stdout
    return "Lower at (5, 6) - Y 95.0 m" in t and "radius 30 m" in t and "appears more than once" in t and "DepthScale/depthscale" in t.replace("depthscale/DepthScale", "DepthScale/depthscale") or ("depthscale" in t), t[-400:]


def t_info_world(M):
    with tempfile.TemporaryDirectory() as tmp:
        p = pathlib.Path(tmp) / "lakes.json"
        p.write_text(json.dumps({"Lakes": [lake(Center={"x": 60000, "y": 90, "z": 0}, Id="far")]}))
        (pathlib.Path(tmp) / "world.json").write_text(json.dumps({"WorldRadius": 32000, "EdgeSize": 500}))
        r = cli(M, ["info", p])
        near = "radius 32000 m + edge 500 m" in r.stdout and "outside this world" in r.stdout
        (pathlib.Path(tmp) / "world.json").write_text(json.dumps({"WorldRadius": 100000, "EdgeSize": 500}))
        r2 = cli(M, ["info", p])
        return near and "outside this world" not in r2.stdout, r.stdout[-200:]


def t_preset_and_drain_still_work(M):
    with tempfile.TemporaryDirectory() as tmp:
        out = pathlib.Path(tmp) / "p.json"
        r = cli(M, ["preset", "alpine-caldera", "-o", out, "--x", "100", "--z", "200"], 0)
        d = json.loads(out.read_text())
        ok = d["Lakes"][0]["Id"] == "lake_alpine-caldera" and d["Lakes"][0]["Center"]["y"] == 190.0 and all(k in d for k in M.NEW_KEYS) and out.read_text().endswith("}\n")
        again = cli(M, ["preset", "alpine-caldera", "-o", out])
        dr = cli(M, ["drain", "--level", "65", "--floor", "60", "--width", "2", "--radius", "70"], 0)
        return ok and again.returncode == 1 and "Water Level Drop" in dr.stdout, f"{ok} {again.returncode}"


def t_subprocess(M):
    with tempfile.TemporaryDirectory() as tmp:
        src = pathlib.Path(tmp) / "w.txt"
        src.write_text(TARN)
        out = pathlib.Path(tmp) / "l.json"
        p = subprocess.run([sys.executable, "-I", "-B", str(CLI), "from-tarn", str(src), "-o", str(out)], capture_output=True, text=True)
        q = subprocess.run([sys.executable, "-I", "-B", str(CLI), "info", str(out)], capture_output=True, text=True)
        return p.returncode == 0 and q.returncode == 0 and "Mistveil Tarn" in q.stdout, f"{p.returncode} {q.returncode} {p.stderr[-200:]}"


TESTS = [t_from_tarn_fields, t_from_tarn_file_and_merge, t_from_tarn_nothing, t_info_keys_and_defaults, t_info_ranges, t_info_radius_2000_ok_and_max_lakes, t_info_sea,
         t_info_box, t_info_cut_and_flags, t_info_basin_lines, t_info_case_insensitive_and_dups, t_info_world, t_preset_and_drain_still_work, t_subprocess]


def run_suite(M, skip=()):
    res = []
    for t in TESTS:
        if t.__name__ in skip:
            continue
        try:
            ok, detail = t(M)
        except Exception as e:  # noqa: BLE001
            ok, detail = False, f"EXCEPTION {type(e).__name__}: {e}"
        res.append((t.__name__, bool(ok), str(detail)))
    return res


def mutate(*pairs):
    s = SRC
    for a, b in pairs:
        if a not in s:
            raise SystemExit(f"mutation anchor missing: {a!r}")
        s = s.replace(a, b)
    return load_module(s, "lake_cli_mutant")


def main():
    fails = 0
    M = load_module(SRC)
    for n, ok, d in run_suite(M):
        print(("PASS " if ok else "FAIL ") + n + "  " + d[:200].replace("\n", " "))
        fails += 0 if ok else 1
    print()
    controls = [
        ("Radius = larger half side, not / 1.35", [("radius = min(max(max(w, d) / 2.0 / 1.35, RADIUS_RANGE[0]), RADIUS_RANGE[1])", "radius = min(max(max(w, d) / 2.0, RADIUS_RANGE[0]), RADIUS_RANGE[1])")], {"t_from_tarn_fields"}),
        ("WaterLevel taken from field 4 instead of MapLevel", [("water = map_level if map_level is not None else level", "water = level")], {"t_from_tarn_fields"}),
        ("CurrentLevel taken from MapLevel", [('"CurrentLevel": r3(level)', '"CurrentLevel": r3(water)')], {"t_from_tarn_fields"}),
        ("Cut written without the Width", [('"Floor": r3(floor_w[0]), "Width": r3(floor_w[1])', '"Floor": r3(floor_w[0]), "Width": 0.0')], {"t_from_tarn_fields"}),
        ("Id not made unique", [("    while cand in taken:\n", "    while False:\n")], {"t_from_tarn_fields", "t_from_tarn_file_and_merge"}),
        ("a Tarn box with min > max is kept reversed", [("        if maxx < minx:\n            minx, maxx = maxx, minx\n        if maxz < minz:\n            minz, maxz = maxz, minz\n        w, d = maxx - minx, maxz - minz\n        radius", "        w, d = abs(maxx - minx), abs(maxz - minz)\n        radius")], {"t_from_tarn_fields"}),
        ("sea limit 30.2 -> 30.0", [("SEA_LAKE_LIMIT = 30.2", "SEA_LAKE_LIMIT = 30.0")], {"t_info_sea"}),
        ("Box side minimum 16 -> 1", [("BOX_SIDE_RANGE = (16.0, 6000.0)", "BOX_SIDE_RANGE = (1.0, 6000.0)")], {"t_info_box"}),
        ("Radius range 2000 -> 1000", [("RADIUS_RANGE = (5.0, 2000.0)", "RADIUS_RANGE = (5.0, 1000.0)")], {"t_info_radius_2000_ok_and_max_lakes", "t_info_ranges", "t_from_tarn_fields"}),
        ("MAX_LAKES 1024 -> 256", [("MAX_LAKES = 1024", "MAX_LAKES = 256")], {"t_info_radius_2000_ok_and_max_lakes", "t_info_keys_and_defaults"}),
        ("new keys missing from the preset", [("DEFAULT_CONFIG = {k: d for k, d, _lo, _hi in CONFIG_KEYS}", "DEFAULT_CONFIG = {k: d for k, d, _lo, _hi in CONFIG_KEYS[:6]}")], {"t_preset_and_drain_still_work", "t_from_tarn_file_and_merge", "t_info_keys_and_defaults"}),
        ("--merge replaces the whole file", [("        cfg = {}\n        for k, v in old.items():", "        cfg = {}\n        old = {}\n        for k, v in old.items():")], {"t_from_tarn_file_and_merge"}),
        ("Cut still shown as active when the lake is full", [("if cur is None or cur <= 1.0 or cur >= wl - 0.0005:", "if False:")], {"t_info_cut_and_flags"}),
        ("key case ignored (dup detection off)", [("            if f in seen:\n                dups.append", "            if False:\n                dups.append")], {"t_info_case_insensitive_and_dups"}),
        ("from-tarn overwrites without --force", [("    save_lakes(out, cfg, args.force)\n    print(f\"Converted", "    save_lakes(out, cfg, True)\n    print(f\"Converted")], {"t_from_tarn_file_and_merge"}),
    ]
    for label, pairs, must in controls:
        Mm = mutate(*pairs)
        res = run_suite(Mm, skip={"t_subprocess"})
        failed = {n for n, ok, _d in res if not ok}
        hit = bool(failed & must)
        print(("PASS " if hit else "FAIL ") + f"NEGATIVE CONTROL {label}: failed {sorted(failed)}")
        fails += 0 if hit else 1
    print("\nALL PASSED" if fails == 0 else f"\n{fails} FAILED")
    sys.exit(1 if fails else 0)


if __name__ == "__main__":
    main()
