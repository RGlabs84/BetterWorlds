#!/usr/bin/env python3
"""Fold the BetterWorlds package ("hex fold"): validate everything, then build ONE zip in hexdist/.

    python3 tools/pack_betterworlds.py 1.2.0                   # validate + fold
    python3 tools/pack_betterworlds.py 1.2.0 --check           # validate only, write nothing
    python3 tools/pack_betterworlds.py 1.2.0 --check-badges    # also fetch every README badge (network)

Release policy (libs-Tools/HEXIUM-AND-THUNDERSTORE-PUBLISHING-FACTS.md):
  * a RELEASE (plain x.y.z) is one zip uploaded unchanged to Hexium AND Thunderstore: hexdist/BetterWorlds-v<x.y.z>.zip
  * a PRE-RELEASE (x.y.z-alpha.N / -beta.N / -rc.N) is Hexium-only: hexdist/BetterWorlds-v<version>-hexium.zip
  * modules are versioned individually: each csproj <Version> is plain x.y.z and matches its plugin's own constants; the
    release (manifest) version is the suite's. Launch baseline: every module at the release version; later updates per module.
    A pre-release tag lives in the manifest only
The store README follows README schema v3.1 (libs-Tools/README-SCHEMA-v3.md): README.src.md (repository root) is FORGED into hexdist/README.md with
libs-Tools/readme-forge/forge_readme.py at every fold (the forge refuses a stale setting name and anything but one NEW IN section); the offline parts of its
pre-fold checklist are enforced below, and --check-badges fetches every badge.

Safety rules (all enforced below):
  * the version is a required argument and must equal hexdist/manifest.json's version_number
  * nothing is deleted - not other versions' zips, not anything outside this repository
  * an existing output zip is only replaced with --force
  * nothing is written to any sibling project unless you explicitly pass --copy-to <dir>, and then ONLY the
    finished zip is copied (no manifest, DLL, changelog or license is touched there)
  * every module DLL must exist and be built from Release; any missing/invalid input aborts the build
  * Newtonsoft.Json.dll is NOT bundled: the manifest declares the ValheimModding-JsonDotNET dependency instead
  * the guide PDFs are only shipped with --include-guides (the guides also travel inside the source zip, under docs/)
  * files that start with a #! line (./betterworlds, the *.py tools) are stored executable (0755) in the nested source zip and in Studio/
  * the web Studio also ships as its own top-level Studio/ folder (tools/ without the test harness, this packer and the launcher's user
    config) so players find it in their profile; it must hold no DLL, because BepInEx loads every DLL under plugins/
"""

import argparse
import hashlib
import json
import os
import pathlib
import re
import shutil
import struct
import sys
import urllib.request
import zipfile

REPO = pathlib.Path(__file__).resolve().parent.parent
DIST = REPO / "hexdist"
MODULES = ["Bakes", "Caves", "Director", "Dungeons", "Lakes", "Lands", "Locations", "Mountains", "Oceans", "Routes", "Spawns",
           "Towns", "Vegetation", "Weather"]
EPOCH = (1980, 1, 1, 0, 0, 0)
REQUIRED_DEPENDENCY_PREFIX = "denikson-BepInExPack_Valheim-"
JSON_DEP = "ValheimModding-JsonDotNET-13.0.4"
VERSION_RE = r"\d+\.\d+\.\d+(?:-(alpha|beta|rc)\.[1-9][0-9]*)?"
README_MARKER = "<!-- README schema v3 -->"          # line 1 (line 2 is v3.1, line 3 is v4)
README_MARKER_31 = "<!-- README schema v3.1 -->"
README_MARKER_4 = "<!-- README schema v4 -->"
FORGE = pathlib.Path(os.environ.get("LIBS_TOOLS", str(REPO.parent / "libs-Tools"))) / "readme-forge" / "forge_readme.py"
CHECK_STORE_TEXTS = FORGE.parent / "check_store_texts.py"

# Directory names / patterns that never belong in the source archive.
SOURCE_EXCLUDE_DIRS = {"bin", "obj", ".vs", ".git", ".idea", "node_modules", "hexdist", "upstream", "scratch",
                       "__pycache__", "BUG REPORT v1", "BUG REPORT v1.0.1", "Bugs 102", "AUDIT v1.1.0", ".claude", ".agents", "hb-autotest"}
SOURCE_EXCLUDE_SUFFIXES = (".pyc", ".pyo", ".user", ".suo", ".log", ".tmp")


class PackError(Exception):
    pass


def fail(msg):
    raise PackError(msg)


def sha256(path_or_bytes):
    h = hashlib.sha256()
    if isinstance(path_or_bytes, (bytes, bytearray)):
        h.update(path_or_bytes)
    else:
        with open(path_or_bytes, "rb") as f:
            for chunk in iter(lambda: f.read(1 << 20), b""):
                h.update(chunk)
    return h.hexdigest()


def png_size(path):
    with open(path, "rb") as f:
        head = f.read(24)
    if head[:8] != b"\x89PNG\r\n\x1a\n":
        fail(f"{path} is not a PNG")
    return struct.unpack(">II", head[16:24])


def validate_manifest(version):
    mpath = DIST / "manifest.json"
    if not mpath.is_file():
        fail(f"{mpath} is missing")
    try:
        m = json.loads(mpath.read_text(encoding="utf-8-sig"))
    except json.JSONDecodeError as e:
        fail(f"{mpath} is not valid JSON: {e}")
    problems = []
    if not re.fullmatch(r"[A-Za-z0-9_]+", str(m.get("name", ""))):
        problems.append("name must match [A-Za-z0-9_]+")
    if m.get("version_number") != version:
        problems.append(f"manifest version_number is {m.get('version_number')!r} but you asked to pack {version!r}")
    if not re.fullmatch(VERSION_RE, str(m.get("version_number", ""))):
        problems.append("version_number must be x.y.z, or x.y.z-alpha.N / -beta.N / -rc.N for a Hexium-only pre-release")
    if len(str(m.get("description", ""))) > 250:
        problems.append("description is longer than 250 characters")
    deps = m.get("dependencies", [])
    if not any(str(d).startswith(REQUIRED_DEPENDENCY_PREFIX) for d in deps):
        problems.append(f"dependencies must include {REQUIRED_DEPENDENCY_PREFIX}<version>")
    if not any(str(d).startswith("ValheimModding-JsonDotNET-") for d in deps):
        problems.append(f"dependencies should include {JSON_DEP} (Newtonsoft.Json is not bundled)")
    for d in deps:
        if not re.fullmatch(r"[A-Za-z0-9_]+-[A-Za-z0-9_]+-\d+\.\d+\.\d+", str(d)):
            problems.append(f"dependency {d!r} is not Team-Name-x.y.z")
    if problems:
        fail("hexdist/manifest.json: " + "; ".join(problems))
    return m


def collect_dlls():
    """Each module's own assembly from modules/<Module>/bin/Release/net4.8/. Missing = hard error."""
    found = {}
    missing = []
    for mod in MODULES:
        dll = REPO / "modules" / f"BetterWorlds.{mod}" / "bin" / "Release" / "net4.8" / f"BetterWorlds.{mod}.dll"
        if dll.is_file():
            found[f"plugins/{dll.name}"] = dll
        else:
            missing.append(str(dll.relative_to(REPO)))
    if missing:
        fail("missing Release builds (run: dotnet build BetterWorlds.sln -c Release):\n  " + "\n  ".join(missing))
    stale = []
    for mod in MODULES:
        name = f"plugins/BetterWorlds.{mod}.dll"
        newest_src = 0.0
        for cs in (REPO / "modules" / f"BetterWorlds.{mod}").rglob("*.cs"):
            if {"obj", "bin"} & set(cs.parts):
                continue
            newest_src = max(newest_src, cs.stat().st_mtime)
        if found[name].stat().st_mtime + 2 < newest_src:
            stale.append(name)
    if stale:
        fail("these DLLs are older than their newest C# source file; rebuild first:\n  " + "\n  ".join(stale))
    return found


def source_archive_files():
    for root, dirs, files in os.walk(REPO, followlinks=False):
        rel_root = pathlib.Path(root).relative_to(REPO)
        dirs[:] = sorted(d for d in dirs
                         if d not in SOURCE_EXCLUDE_DIRS and not d.upper().startswith("AUDIT")
                         and not (pathlib.Path(root) / d).is_symlink())
        # user config written by the launcher must not ship
        if rel_root.parts[:2] == ("tools", "config"):
            dirs[:] = []
            continue
        for name in sorted(files):
            p = pathlib.Path(root) / name
            if p.is_symlink() or name.endswith(SOURCE_EXCLUDE_SUFFIXES):
                continue
            yield p, p.relative_to(REPO)


# tools/ entries that are not part of the player-facing Studio/ folder (they stay in the source zip).
STUDIO_EXCLUDE = {"test-harness", "bw-autotest", "hb-autotest", "config", "pack_betterworlds.py"}


def studio_files():
    """The Studio/ folder of the package: tools/ minus STUDIO_EXCLUDE and everything the source archive leaves out."""
    tools = REPO / "tools"
    for p, rel in source_archive_files():
        if rel.parts[0] != "tools" or len(rel.parts) < 2 or rel.parts[1] in STUDIO_EXCLUDE:
            continue
        yield p, "Studio/" + pathlib.Path(*rel.parts[1:]).as_posix()


def build_source_zip(version, tmpdir):
    out = tmpdir / "BetterWorlds-source.zip"
    n = 0
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for p, rel in source_archive_files():
            data = p.read_bytes()
            info = zipfile.ZipInfo(f"BetterWorlds-{version}/{rel.as_posix()}", EPOCH)
            info.compress_type = zipfile.ZIP_DEFLATED
            # scripts (anything starting with a #! line: ./betterworlds, the *.py tools) stay runnable after unzipping on Linux/macOS
            info.external_attr = (0o755 if data[:2] == b"#!" else 0o644) << 16
            z.writestr(info, data)
            n += 1
    return out, n


def check_plugin_versions(base):
    """Modules are versioned individually (the user, 2026-10-18: baseline every module at the launch version, then each one can
    ship its own update). So a module's version need not equal the release's; it must be consistent within the module: the
    csproj <Version> equals every version its plugin class declares (ModVersion / Version consts, the [BepInPlugin] literal).
    Returns {module: version} for the table the packer prints."""
    declared = re.compile(r'(?:const\s+string\s+(?:Mod)?Version\s*=\s*|Version\s*=>\s*|\[BepInPlugin\([^,]+,\s*[^,]+,\s*)"(\d+\.\d+\.\d+)"')
    versions, wrong = {}, []
    for mod in MODULES:
        folder = REPO / "modules" / f"BetterWorlds.{mod}"
        proj = folder / f"BetterWorlds.{mod}.csproj"
        found = re.search(r"<Version>([^<]+)</Version>", proj.read_text(encoding="utf-8-sig"))
        if not found or not re.fullmatch(r"\d+\.\d+\.\d+", found.group(1)):
            wrong.append(f"{proj.relative_to(REPO)}: <Version> must be x.y.z (is {found.group(1) if found else 'missing'})")
            continue
        version = found.group(1)
        versions[mod] = version
        for cs in folder.rglob("*.cs"):
            if {"obj", "bin"} & set(cs.parts):
                continue
            for literal in declared.findall(cs.read_text(encoding="utf-8-sig", errors="replace")):
                if literal != version:
                    wrong.append(f"{cs.relative_to(REPO)}: declares {literal}, but the csproj says {version}")
    if wrong:
        fail("module versions are inconsistent:\n  " + "\n  ".join(wrong))
    return versions


def forge_readme():
    """Forges hexdist/README.md from README.src.md (README schema v4). Never edit the output by hand."""
    src = REPO / "README.src.md"
    if not src.is_file():
        fail("README.src.md is missing from the repository root (the store README is forged from it)")
    if not FORGE.is_file():
        fail(f"the README forge is not at {FORGE} (set LIBS_TOOLS to the libs-Tools folder)")
    import subprocess
    cmd = [sys.executable, "-X", "utf8", "-I", str(FORGE), str(src), str(DIST / "README.md"),
           "--manifest", str(DIST / "manifest.json"), "--code-root", str(REPO / "modules"), "--schema", "4"]
    if subprocess.run(cmd).returncode != 0:
        fail("the README did not forge (see the forge's message above)")


def check_readme(version, pre_release, fetch_badges):
    """README schema v4.1.2: offline pre-fold checklist (libs-Tools/README-SCHEMA-v4.md)."""
    text = (DIST / "README.md").read_text(encoding="utf-8")
    lines = text.splitlines()
    problems = []
    if not lines or lines[0].strip() != README_MARKER:
        problems.append(f"line 1 must be {README_MARKER}")
    if len(lines) < 2 or lines[1].strip() != README_MARKER_31:
        problems.append(f"line 2 must be {README_MARKER_31}")
    if len(lines) < 3 or lines[2].strip() != README_MARKER_4:
        problems.append(f"line 3 must be {README_MARKER_4}")
    if "](#" in text or '<a href="#' in text:
        problems.append("jump links do not work on Hexium or Thunderstore")
    images = re.findall(r"!\[[^\]]*\]\(([^)\s]+)", text) + re.findall(r'<img[^>]+src="([^"]+)"', text)
    for url in images:
        if not url.startswith("https://"):
            problems.append(f"image {url!r} is not a full https:// address (relative images are broken on both stores)")
    for no, line in enumerate(lines, 1):
        if version in line and "img.shields.io/badge/VERSION-" not in line and "NEW_IN_" not in line and "raw.githubusercontent.com/" not in line:
            problems.append(f"line {no}: the version belongs only in the VERSION badge, the NEW IN banner, and tagged shot URLs")
    if not any("img.shields.io/badge/VERSION-" in line and version.replace("-", "--") in line for line in lines):
        problems.append(f"no VERSION badge for {version}")
    has_status = "img.shields.io/badge/STATUS-" in text
    if pre_release and not has_status:
        problems.append("a pre-release needs its STATUS badge")
    if not pre_release and has_status:
        problems.append("a release has no STATUS badge")
    if problems:
        fail("hexdist/README.md (README schema v4):\n  " + "\n  ".join(problems))
    if CHECK_STORE_TEXTS.is_file():
        import subprocess
        if (REPO / "CHANGELOG.md").is_file() and (DIST / "CHANGELOG.md").is_file():
            rc = subprocess.run([sys.executable, "-X", "utf8", "-I", str(CHECK_STORE_TEXTS), str(DIST)]).returncode
            if rc != 0:
                fail("check_store_texts.py failed on hexdist/ (see above)")
    if fetch_badges:
        badge_urls = sorted({u for u in images if "img.shields.io/" in u})
        bad = []
        for url in badge_urls:
            try:
                with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "pack_betterworlds"}), timeout=30) as r:
                    ok = r.status == 200 and b"<svg" in r.read(2048)
            except Exception as e:  # noqa: BLE001 - any failure is a bad badge
                ok = False
            if not ok:
                bad.append(url)
        if bad:
            fail("these README badges do not load:\n  " + "\n  ".join(bad))
        print(f"  README badges: {len(badge_urls)} fetched, all render")


def main():
    ap = argparse.ArgumentParser(description="Build the BetterWorlds release zip (never deletes anything).")
    ap.add_argument("version", help="release version, e.g. 1.2.0 - must equal hexdist/manifest.json version_number")
    ap.add_argument("--check", action="store_true", help="validate inputs only; write nothing")
    ap.add_argument("--force", action="store_true", help="replace the output zip if it already exists")
    ap.add_argument("--include-guides", action="store_true",
                    help="also ship hexdist/*.pdf and GUIDE-LICENSE.txt (off by default; refresh them first with docs/build_docs.py --copy-hexdist)")
    ap.add_argument("--copy-to", metavar="DIR", help="also copy the finished zip (only the zip) into DIR")
    ap.add_argument("--check-badges", action="store_true", help="also fetch every README badge and require 200 + <svg> (network)")
    args = ap.parse_args()

    version = args.version.lstrip("vV")
    if not re.fullmatch(VERSION_RE, version):
        fail(f"version must look like 1.2.0 (a release) or 1.2.0-rc.1 (a Hexium-only pre-release), got {args.version!r}")
    pre_release = "-" in version
    base = version.split("-")[0]

    manifest = validate_manifest(version)
    module_versions = check_plugin_versions(base)
    forge_readme()

    required_files = ["README.md", "LICENSE.md", "THIRD-PARTY-NOTICES.txt", "icon.png"]
    if args.include_guides:
        required_files.append("GUIDE-LICENSE.txt")
    for name in required_files:
        if not (DIST / name).is_file():
            fail(f"hexdist/{name} is missing")
    w, h = png_size(DIST / "icon.png")
    if (w, h) != (256, 256):
        fail(f"hexdist/icon.png must be 256x256 (is {w}x{h})")
    changelog = REPO / "CHANGELOG.md"
    if not changelog.is_file():
        fail("CHANGELOG.md is missing from the repository root")
    if f"## [{version}]" not in changelog.read_text(encoding="utf-8"):
        fail(f"CHANGELOG.md has no '## [{version}]' entry")
    check_readme(version, pre_release, args.check_badges)

    dlls = collect_dlls()
    members = {}  # archive name -> bytes
    for name in required_files:
        members[name] = (DIST / name).read_bytes()
    members["manifest.json"] = (DIST / "manifest.json").read_bytes()
    members["CHANGELOG.md"] = changelog.read_bytes()
    if args.include_guides:
        for pdf in sorted(DIST.glob("*.pdf")):
            members[pdf.name] = pdf.read_bytes()
    for extra in ("BetterContinents.gpl", "altbiome-palette.png"):
        if (DIST / extra).is_file():
            members[extra] = (DIST / extra).read_bytes()
    for name, path in dlls.items():
        members[name] = path.read_bytes()
    compat_dll = REPO / "patcher" / "bin" / "Release" / "net4.8" / "BetterWorlds.Compat.dll"
    if not compat_dll.is_file():
        fail(f"preloader patcher is missing (build BetterWorlds.sln in Release first): {compat_dll}")
    members["patchers/BetterWorlds.Compat.dll"] = compat_dll.read_bytes()
    stamp = b"\x13BetterWorldsRelease" + bytes([len(version)]) + version.encode()       # the attribute's two strings, each with its length in front
    unstamped = sorted(n for n, b in members.items() if n.endswith(".dll") and stamp not in b)
    if unstamped:
        fail(f"these DLLs do not name release {version} (BetterWorldsRelease in Directory.Build.targets; rebuild after changing it):\n  " + "\n  ".join(unstamped))
    studio = {name: p.read_bytes() for p, name in studio_files()}
    if not any(n == "Studio/index.html" for n in studio):
        fail("tools/index.html is missing: the Studio/ folder would be empty")
    stray = sorted(n for n in studio if n.lower().endswith((".dll", ".exe")))
    if stray:
        fail("Studio/ must hold no DLL or EXE (BepInEx loads every DLL under plugins/): " + ", ".join(stray))
    members.update(studio)

    out_zip = DIST / (f"BetterWorlds-v{version}-hexium.zip" if pre_release else f"BetterWorlds-v{version}.zip")
    store = "Hexium only (pre-release)" if pre_release else "one zip for Hexium AND Thunderstore (release)"
    print(f"Folding BetterWorlds {version} ({manifest['name']}) -> {out_zip.relative_to(REPO)}: {store}")
    print("  module versions: " + ", ".join(f"{m} {v}" for m, v in module_versions.items()))
    for name in sorted(n for n in members if n.startswith(("plugins/", "patchers/"))):
        print(f"  {name:<40} {len(members[name]):>9} bytes  sha256 {sha256(members[name])[:12]}")
    print(f"  Studio/ ({len(studio)} files, {sum(len(b) for b in studio.values()) / 1e6:.2f} MB; the web Studio and its launcher)")
    if args.check:
        print("Checks passed; --check given, nothing written.")
        return
    if out_zip.exists() and not args.force:
        fail(f"{out_zip.relative_to(REPO)} already exists; pass --force to replace it (other zips are never touched)")

    DIST.mkdir(exist_ok=True)
    tmp = DIST / f".pack-tmp-{os.getpid()}"
    tmp.mkdir()
    try:
        src_zip, count = build_source_zip(version, tmp)
        members["BetterWorlds-source.zip"] = src_zip.read_bytes()
        print(f"  BetterWorlds-source.zip ({count} files; contains tools/ = the web Studio)")
        part = out_zip.with_suffix(".zip.part")
        with zipfile.ZipFile(part, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for name, data in sorted(members.items()):
                info = zipfile.ZipInfo(name, EPOCH)
                info.compress_type = zipfile.ZIP_DEFLATED
                if name.startswith("Studio/"):
                    info.external_attr = (0o755 if data[:2] == b"#!" else 0o644) << 16
                z.writestr(info, data)
        os.replace(part, out_zip)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    print(f"Created {out_zip.relative_to(REPO)} ({out_zip.stat().st_size / 1e6:.2f} MB, sha256 {sha256(out_zip)})")

    if args.copy_to:
        dest = pathlib.Path(args.copy_to).expanduser().resolve()
        if not dest.is_dir():
            fail(f"--copy-to target {dest} is not an existing directory")
        shutil.copy2(out_zip, dest / out_zip.name)
        print(f"Copied the zip (only) to {dest}")


if __name__ == "__main__":
    try:
        main()
    except PackError as e:
        print(f"PACK FAILED: {e}", file=sys.stderr)
        sys.exit(1)
