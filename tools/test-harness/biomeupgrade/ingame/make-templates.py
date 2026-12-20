#!/usr/bin/env python3
"""Writes the BetterWorlds TEMPLATE files the in-game scenarios need (INGAME-LAB.md): a sparse biomemap.png (black = "no opinion" everywhere, except painted squares) and its biomemap_names.json.

  make-templates.py OUTDIR [--radius 10000] [--edge 500] [--px 512]
                           [--meadows X Z SIZE]   a square of Meadows (0,255,0): a point BetterWorlds' map DECIDES (CoversPoint = true)
                           [--wastes X Z SIZE]    a square of The Wastes' legend colour (217,153,64) (names `wastes`, read through biomemap_names.json)
                           [--no-wastes]          write no wastes square and no biomemap_names.json (the PLAIN world of scenario S2 step 1)
Defaults: meadows square 800 m at (-9000, 800), wastes square 800 m at (5000, 0), world radius 10000 + edge 500 (vanilla size: no world.json needed).
Placement of the image (Lands/Core/HeightmapData.cs + BiomeMapData.cs PixelAt): it covers the square of side 2*(radius+edge), row 0 = north (+z), corner-aligned pixel centres:
  x = (col / (W-1) - 0.5) * side,  z = (0.5 - row / (H-1)) * side.   Plain python, no third-party modules.
"""
import argparse, json, os, struct, sys, zlib

def png(path, w, h, rows):
    def chunk(t, d): return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    raw = b"".join(b"\x00" + bytes(r) for r in rows)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))

ap = argparse.ArgumentParser()
ap.add_argument("out"); ap.add_argument("--radius", type=float, default=10000); ap.add_argument("--edge", type=float, default=500); ap.add_argument("--px", type=int, default=512)
ap.add_argument("--meadows", nargs=3, type=float, default=[-9000, 800, 800]); ap.add_argument("--wastes", nargs=3, type=float, default=[5000, 0, 800]); ap.add_argument("--no-wastes", action="store_true")
a = ap.parse_args()
side = 2 * (a.radius + a.edge); n = a.px
MEADOWS, WASTES = (0, 255, 0), (217, 153, 64)
squares = [(a.meadows, MEADOWS)] + ([] if a.no_wastes else [(a.wastes, WASTES)])
rows = []
for r in range(n):
    z = (0.5 - r / (n - 1)) * side
    row = bytearray(3 * n)
    for c in range(n):
        x = (c / (n - 1) - 0.5) * side
        for (cx, cz, size), col in squares:
            if abs(x - cx) <= size / 2 and abs(z - cz) <= size / 2: row[3 * c:3 * c + 3] = bytes(col)
    rows.append(row)
os.makedirs(a.out, exist_ok=True)
png(os.path.join(a.out, "biomemap.png"), n, n, rows)
names = os.path.join(a.out, "biomemap_names.json")
if a.no_wastes:
    if os.path.exists(names): os.remove(names)
else:
    with open(names, "w") as f: json.dump({"version": 1, "biomes": [{"rgb": list(WASTES), "name": "wastes"}]}, f, indent=2)
painted = sum(1 for r in rows for c in range(n) if any(bytes(r[3 * c:3 * c + 3]) == bytes(col) for _, col in squares))
print(f"{a.out}: biomemap.png {n}x{n} over {side:.0f} m ({side / (n - 1):.1f} m per pixel), {painted} painted pixels" + ("" if a.no_wastes else ", biomemap_names.json: wastes"))
