"""The location map (locationmap.png + locationmap.txt) in Python: the legend grammar, the pin rules and the dealing of Better Continents 10, for checking a map before the game reads it.

Derived from Better Continents 10 (LGPL-2.1): ImageMapLocation.LoadTextureToMap (exact pins) and Legends. BetterWorlds' BetterLocations module reads the same files by the same rules
(modules/BetterWorlds.Locations/Core/LocationMapReader.cs); the two were checked against each other on 80 random maps and on VALtima's real 16251 px map (111 pins).

The rules, in short:
  * legend: the file's lines are joined with '|'; an entry is `Name: colour`, the name is everything before the LAST ':', the colour is hex RGB / RGBA / RRGGBB / RRGGBBAA (optional '#') or 3 to 4 comma
    separated bytes; blank lines and lines starting with '#' are skipped; a name listed twice keeps its last colour; a bad entry is skipped, not the whole legend.
  * picture: square; a pixel with RGB (0, 0, 0) or alpha 0 is background. Map rows run from the SOUTH (the picture's last row) to the north. The first pixel of a colour starts an area: a 4-connected flood fill
    over pixels of the same RGB (neighbours +x, -x, +y, -y, first in first out). The pin of an area is the pixel nearest the mean of its pixels (the first of equals in fill order), at pixel / (size - 1) across the
    map, so a 3 x 3 block puts its pin on its middle pixel and a map of 8001 px over 32 km puts pins on the 4 m grid of its heights.
  * dealing: all areas of one colour go to the legend lines of that colour, with ONE System.Random(0x0BC10) shared by the whole map, Next(count) called for every area (even when count is 1).
Only 8-bit non-interlaced PNGs are read here (RGB, RGBA, grey, palette), which is what VALtima and the Studio write; the game reads every kind.
"""

import re
import struct
import zlib
from collections import deque

PIN_SEED = 0x0BC10


class NetRandom:
    """System.Random(seed): the legacy subtractive generator (.NET Framework, Mono and a seeded instance on .NET 5+)."""

    def __init__(self, seed):
        mbig = 2147483647
        arr = [0] * 56
        subtraction = mbig if seed == -2147483648 else abs(seed)
        mj = 161803398 - subtraction
        arr[55] = mj
        mk = 1
        for i in range(1, 55):
            ii = (21 * i) % 55
            arr[ii] = mk
            mk = mj - mk
            if mk < 0:
                mk += mbig
            mj = arr[ii]
        for _ in range(1, 5):
            for i in range(1, 56):
                arr[i] -= arr[1 + (i + 30) % 55]
                if arr[i] < 0:
                    arr[i] += mbig
        self.arr, self.inext, self.inextp = arr, 0, 21

    def _sample(self):
        mbig = 2147483647
        self.inext += 1
        if self.inext >= 56:
            self.inext = 1
        self.inextp += 1
        if self.inextp >= 56:
            self.inextp = 1
        r = self.arr[self.inext] - self.arr[self.inextp]
        if r == mbig:
            r -= 1
        if r < 0:
            r += mbig
        self.arr[self.inext] = r
        return r

    def next(self, n):
        return int(self._sample() * (1.0 / 2147483647) * n)


def _blank_or_comment(entry):
    s = entry.strip().lstrip("﻿​").strip()
    return len(s) == 0 or s[0] == "#"


_HEX = re.compile(r"^[0-9a-fA-F]+$")


def parse_colour(text):
    """(r, g, b) or None. Strict, like Better Continents: a hex token or at least three comma separated bytes."""
    text = text.strip()
    parts = text.split(",")
    if len(parts) == 1:
        h = text[1:] if text.startswith("#") else text
        if len(h) in (3, 4, 6, 8) and _HEX.match(h):
            if len(h) in (3, 4):
                h = "".join(c * 2 for c in h)
            return (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))
        return None
    if len(parts) < 3:
        return None
    vals = []
    for p in parts[:4]:
        p = p.strip()
        if not p.isdigit() or int(p) > 255:
            return None
        vals.append(int(p))
    return tuple(vals[:3])


def parse_legend(text):
    """-> (entries, notes): entries is an ordered list of (name, (r, g, b)); a repeated name keeps its first position and its last colour."""
    if text.startswith("﻿"):
        text = text[1:]
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    if lines and lines[-1] == "":
        lines.pop()
    out, index, notes = [], {}, []
    for entry in "|".join(lines).split("|"):
        if _blank_or_comment(entry):
            continue
        line = entry.strip()
        colon = line.rfind(":")
        name = line[:colon].strip() if colon > 0 else ""
        colour = line[colon + 1:].strip() if colon > 0 else ""
        if name == "":
            notes.append(("error", 'Location colors: "%s" is not "name: colour" (start a note with #), skipped.' % line))
            continue
        c = parse_colour(colour)
        if c is None:
            notes.append(("error", "Location colors: invalid colour %s for %s (a hex colour like FF0000, or r,g,b), skipped." % (colour, name)))
            continue
        if name in index:
            notes.append(("warning", "Location colors: %s is listed more than once; its last colour is used." % name))
            out[index[name]] = (name, c)
        else:
            index[name] = len(out)
            out.append((name, c))
    return out, notes


def read_sparse_png(path):
    """-> (size, {(x, map_row): (r, g, b)}) for the non-background pixels of an 8-bit non-interlaced PNG; raises ValueError with a reason.
    Streams the zlib data row by row; a row whose bytes are all zero (black, and transparent when there is alpha) is skipped without being unfiltered."""
    data = open(path, "rb").read()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG file")
    pos, idat, ihdr, palette = 8, [], None, None
    while pos + 12 <= len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + length]
        if kind == b"IHDR":
            ihdr = struct.unpack(">IIBBBBB", body)
        elif kind == b"PLTE":
            palette = body
        elif kind == b"IDAT":
            idat.append(body)
        elif kind == b"IEND":
            break
        pos += 12 + length
    if ihdr is None or not idat:
        raise ValueError("not a complete PNG file")
    w, h, depth, ctype, _, _, interlace = ihdr
    if w != h:
        raise ValueError("a location map must be square, this is %d x %d" % (w, h))
    if depth != 8 or interlace != 0 or ctype not in (0, 2, 3, 6):
        raise ValueError("this tool reads 8-bit non-interlaced grey, RGB, RGBA and palette PNGs; this is %d-bit colour type %d%s (the game reads every kind)" % (depth, ctype, ", interlaced" if interlace else ""))
    if ctype == 3 and not palette:
        raise ValueError("a palette picture without a palette")
    ch = {0: 1, 2: 3, 3: 1, 6: 4}[ctype]
    stride = w * ch
    dec = zlib.decompressobj()
    buf, prev, prev_zero, zero_row, y = bytearray(), bytearray(stride), True, bytes(stride), 0
    pixels = {}

    def feed(chunk):
        nonlocal buf, prev, prev_zero, y
        buf += chunk
        while len(buf) >= stride + 1 and y < h:
            f = buf[0]
            line = bytearray(buf[1:stride + 1])
            del buf[:stride + 1]
            if ctype != 3 and f in (0, 1, 2, 3, 4) and bytes(line) == zero_row and prev_zero:
                y += 1
                continue   # an all-zero filtered row under a black row is black again, whichever filter it names
            for i in range(stride):
                a = line[i - ch] if i >= ch else 0
                b = prev[i]
                c = prev[i - ch] if i >= ch else 0
                if f == 1:
                    line[i] = (line[i] + a) & 255
                elif f == 2:
                    line[i] = (line[i] + b) & 255
                elif f == 3:
                    line[i] = (line[i] + ((a + b) >> 1)) & 255
                elif f == 4:
                    p = a + b - c
                    pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                    line[i] = (line[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
                elif f != 0:
                    raise ValueError("the picture uses filter %d, which PNG does not have" % f)
            prev_zero = ctype != 3 and bytes(line) == zero_row
            if not prev_zero:
                my = h - 1 - y
                for x in range(w):
                    if ctype == 0:
                        t = (line[x], line[x], line[x])
                    elif ctype == 2:
                        t = (line[3 * x], line[3 * x + 1], line[3 * x + 2])
                    elif ctype == 6:
                        t = (line[4 * x], line[4 * x + 1], line[4 * x + 2]) if line[4 * x + 3] != 0 else (0, 0, 0)
                    else:
                        i3 = 3 * line[x]
                        t = tuple(palette[i3:i3 + 3]) if i3 + 2 < len(palette) else (0, 0, 0)
                    if t != (0, 0, 0):
                        pixels[(x, my)] = t
            prev = line
            y += 1

    try:
        for c in idat:
            feed(dec.decompress(c))
        feed(dec.flush())
    except zlib.error as e:
        raise ValueError("the picture's data is damaged: %s" % e)
    if y < h:
        raise ValueError("the picture's data ends early (%d of %d rows)" % (y, h))
    return w, pixels


def find_pins(size, pixels, legend, grid="exact"):
    """-> (by_name, unmapped): by_name maps a legend name to its pins [(px, py, area_pixels)] (px, py: pixel, py counted from the south) in dealt order; unmapped is [(#rrggbb, areas)]."""
    done, spawns, order = set(), {}, []
    for (x, y) in sorted(pixels, key=lambda p: (p[1], p[0])):
        if (x, y) in done:
            continue
        colour = pixels[(x, y)]
        q = deque([(x, y)])
        done.add((x, y))
        area = []
        while q:
            px_, py_ = q.popleft()
            area.append((px_, py_))
            for nx, ny in ((px_ + 1, py_), (px_ - 1, py_), (px_, py_ + 1), (px_, py_ - 1)):
                if 0 <= nx < size and 0 <= ny < size and (nx, ny) not in done and pixels.get((nx, ny)) == colour:
                    done.add((nx, ny))
                    q.append((nx, ny))
        if grid == "corner":
            best = area[0]
        else:
            cx = sum(p[0] for p in area) / len(area)
            cy = sum(p[1] for p in area) / len(area)
            best, bd = area[0], float("inf")
            for p in area:
                d = (p[0] - cx) ** 2 + (p[1] - cy) ** 2
                if d < bd:
                    bd, best = d, p
        if colour not in spawns:
            spawns[colour] = []
            order.append(colour)
        spawns[colour].append((best[0], best[1], len(area)))
    dealer, by_name, unmapped = NetRandom(PIN_SEED), {}, []
    for colour in order:
        names = [n for n, c in legend if c == colour]
        if not names:
            unmapped.append(("#%02X%02X%02X" % colour, len(spawns[colour])))
            continue
        for p in spawns[colour]:
            by_name.setdefault(names[dealer.next(len(names))], []).append(p)
    return by_name, unmapped


def to_world(px, py, size, total_size, grid="exact"):
    """World (x, z) of a pin. total_size = 2 * (World Size + Edge Size)."""
    if grid == "corner":
        nx, ny = px / size, py / size
    else:
        nx, ny = (px / (size - 1), py / (size - 1)) if size > 1 else (0.5, 0.5)
    return (nx - 0.5) * total_size, (ny - 0.5) * total_size


def zone_of(x, z):
    """The game's 64 m zone of a world position (ZoneSystem.GetZone)."""
    import math
    return int(math.floor((x + 32.0) / 64.0)), int(math.floor((z + 32.0) / 64.0))


# The groups of the keep list (modules/BetterWorlds.Locations/Core/LocationGroups.cs).
GROUPS = {
    "@crypts": ["Crypt2", "Crypt3", "Crypt4", "SunkenCrypt4", "HalfBurried_ForestCrypt"],
    "@dungeons": ["Crypt2", "Crypt3", "Crypt4", "SunkenCrypt4", "HalfBurried_ForestCrypt", "TrollCave02", "MountainCave02", "BearCave",
                  "Mistlands_DvergrTownEntrance1", "Mistlands_DvergrTownEntrance2", "TheHole01", "MorkBorg", "MorgenHole1", "MorgenHole2", "MorgenHole3"],
}
