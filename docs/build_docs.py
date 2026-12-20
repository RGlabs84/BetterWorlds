#!/usr/bin/env python3
"""Render the BetterWorlds guides from Markdown to A4 PDFs.

    python3 docs/build_docs.py            # builds both guides into docs/
    python3 docs/build_docs.py --html     # also keeps the intermediate .html next to each PDF
    python3 docs/build_docs.py --copy-hexdist   # also copies the PDFs into hexdist/

Needs: Python-Markdown (pip install markdown) and Google Chrome or Chromium (headless print-to-PDF).
The Markdown files are the source of truth; the PDFs are generated. The AI agent skill is also usable as-is
from docs/agent-skill/betterworlds/ (SKILL.md + reference/), without the PDF.
"""
from __future__ import annotations

import argparse
import datetime as _dt
import html
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

DOCS = Path(__file__).resolve().parent
REPO = DOCS.parent

GUIDES = [
    {
        "out": "BetterWorlds_User_Guide_and_HowTo.pdf",
        "title": "BetterWorlds",
        "subtitle": "User Guide &amp; How-To",
        "audience": "For players, world builders and server operators",
        "ref": "BW-USER-GUIDE",
        "sources": ["user-guide/user-guide.md"],
    },
    {
        "out": "BetterWorlds_AI_Agent_Skill_Guide.pdf",
        "title": "BetterWorlds",
        "subtitle": "AI Agent Skill",
        "audience": "For AI assistants that operate or develop BetterWorlds",
        "ref": "BW-AGENT-SKILL",
        "sources": [
            "agent-skill/betterworlds/SKILL.md",
            "agent-skill/betterworlds/reference/worlds-and-multiplayer.md",
            "agent-skill/betterworlds/reference/terrain.md",
            "agent-skill/betterworlds/reference/alt-biomes.md",
            "agent-skill/betterworlds/reference/water.md",
            "agent-skill/betterworlds/reference/bakes.md",
            "agent-skill/betterworlds/reference/dungeons.md",
            "agent-skill/betterworlds/reference/oceans-weather.md",
            "agent-skill/betterworlds/reference/placement.md",
            "agent-skill/betterworlds/reference/studio.md",
            "agent-skill/betterworlds/reference/launcher-and-cli.md",
            "agent-skill/betterworlds/reference/live-bridge.md",
            "agent-skill/betterworlds/reference/better-continents.md",
            "agent-skill/betterworlds/reference/world-export.md",
            "agent-skill/betterworlds/reference/developer.md",
            "agent-skill/betterworlds/reference/playbooks.md",
        ],
    },
]

CSS = r"""
@page {
  size: A4;
  margin: 18mm 17mm 20mm 17mm;
  @bottom-left  { content: var(--foot); font: 8pt 'Noto Sans', sans-serif; color: #64748b; }
  @bottom-right { content: "Page " counter(page) " of " counter(pages); font: 8pt 'Noto Sans', sans-serif; color: #64748b; }
}
@page :first { margin: 0; @bottom-left { content: none; } @bottom-right { content: none; } }
:root { --ink:#0f172a; --muted:#475569; --line:#cbd5e1; --soft:#f1f5f9; --accent:#0f766e; --accent2:#b45309; }
* { box-sizing: border-box; }
html { font-family: 'Noto Sans', 'DejaVu Sans', sans-serif; font-size: 9.8pt; line-height: 1.5; color: var(--ink); }
body { margin: 0; }
.cover { height: 297mm; padding: 38mm 22mm 24mm; display: flex; flex-direction: column; background: #0f172a; color: #e2e8f0; break-after: page; }
.cover .kicker { font-size: 10pt; letter-spacing: .18em; text-transform: uppercase; color: #5eead4; }
.cover h1 { font-size: 40pt; line-height: 1.05; margin: 10mm 0 3mm; color: #fff; border: 0; }
.cover .sub { font-size: 22pt; color: #cbd5e1; margin: 0 0 12mm; }
.cover .aud { font-size: 11pt; color: #94a3b8; }
.cover .meta { margin-top: auto; font-size: 9pt; color: #94a3b8; border-top: 1px solid #334155; padding-top: 5mm; }
.cover .meta b { color: #e2e8f0; font-weight: 600; }
.toc { break-after: page; }
.toc h2 { border: 0; margin-top: 0; }
.toc ol { list-style: none; padding: 0; margin: 0; columns: 1; }
.toc li { margin: 1.2mm 0; }
.toc li.l3 { margin-left: 6mm; font-size: 9pt; color: var(--muted); }
.toc a { color: inherit; text-decoration: none; }
section.src { break-before: page; }
section.src:first-of-type { break-before: auto; }
h1 { font-size: 20pt; line-height: 1.2; color: var(--ink); margin: 0 0 5mm; padding-bottom: 2.5mm; border-bottom: 2.5px solid var(--accent); }
h2 { font-size: 13.5pt; color: var(--ink); margin: 7mm 0 2.5mm; padding-bottom: 1mm; border-bottom: 1px solid var(--line); break-after: avoid; }
h3 { font-size: 11pt; color: var(--accent); margin: 5mm 0 1.5mm; break-after: avoid; }
h4 { font-size: 10pt; margin: 4mm 0 1mm; break-after: avoid; }
p { margin: 0 0 2.2mm; }
ul, ol { margin: 0 0 2.5mm; padding-left: 5.5mm; }
li { margin: .6mm 0; }
li > p { margin: 0; }
a { color: var(--accent); }
code { font-family: 'DejaVu Sans Mono', monospace; font-size: 8.4pt; background: var(--soft); border: 1px solid #e2e8f0; border-radius: 3px; padding: 0 1.2mm;
       overflow-wrap: break-word; }
code.long { overflow-wrap: anywhere; }  /* long paths/identifiers must wrap: anything wider than the page makes Chrome shrink every page to fit */
pre { font-family: 'DejaVu Sans Mono', monospace; font-size: 7.9pt; line-height: 1.38; background: #0f172a; color: #e2e8f0; border-radius: 4px; padding: 3mm 3.5mm; margin: 0 0 3mm; white-space: pre-wrap; word-break: break-word; break-inside: avoid; }
pre code { background: none; border: 0; padding: 0; color: inherit; font-size: inherit; }
table { width: 100%; border-collapse: collapse; margin: 1mm 0 3.5mm; font-size: 8.6pt; break-inside: auto; }
thead { display: table-header-group; }
tr { break-inside: avoid; }
th { text-align: left; background: #e2e8f0; color: var(--ink); font-weight: 600; padding: 1.4mm 2mm; border-bottom: 1.5px solid #94a3b8; }
td { padding: 1.3mm 2mm; border-bottom: 1px solid #e2e8f0; vertical-align: top; }
tbody tr:nth-child(even) td { background: #f8fafc; }
blockquote { margin: 0 0 3mm; padding: 2mm 3.5mm; border-left: 3px solid var(--accent2); background: #fffbeb; color: #422006; break-inside: avoid; }
blockquote p:last-child { margin-bottom: 0; }
hr { border: 0; border-top: 1px solid var(--line); margin: 5mm 0; }
.front-matter { display: none; }
"""


def find_chrome() -> str | None:
    for name in (os.environ.get("CHROME"), "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "chrome"):
        if name and shutil.which(name):
            return shutil.which(name)
    for path in ("/opt/google/chrome/chrome", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                 r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                 r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"):
        if Path(path).exists():
            return path
    return None


def strip_front_matter(text: str) -> str:
    """SKILL.md starts with YAML front matter for agent loaders; it is not part of the printed page."""
    if text.startswith("---\n"):
        end = text.find("\n---", 4)
        if end != -1:
            return text[end + 4:].lstrip("\n")
    return text


LONG_CODE = 20  # characters
LIST_ITEM_SHALLOW = re.compile(r"^ {1,3}(?:[-*+]|\d+\.) ")


def lint(text: str, name: str) -> list[str]:
    """Python-Markdown needs nested list items indented by 4 spaces; with 1-3 they run into the parent item.
    A wrapped line that happens to start with "5. " has the same effect."""
    problems, fenced = [], False
    for no, line in enumerate(text.splitlines(), 1):
        if line.lstrip().startswith("```"):
            fenced = not fenced
        elif not fenced and LIST_ITEM_SHALLOW.match(line):
            problems.append(f"{name}:{no}: list item indented {len(line) - len(line.lstrip())} spaces "
                            "(nest with 4, or rewrap so the line does not start with a list marker)")
    return problems


def render_markdown(text: str, prefix: str):
    import markdown  # type: ignore
    md = markdown.Markdown(extensions=["tables", "fenced_code", "toc", "sane_lists", "attr_list"],
                           extension_configs={"toc": {"slugify": lambda v, sep: prefix + re.sub(r"[^a-z0-9]+", "-", v.lower()).strip("-"),
                                                      "toc_depth": "1-3"}})
    body = md.convert(text)
    # Short inline code stays whole; long code may break anywhere so it never widens a table or line past the page.
    body = re.sub(r"<code>([^<]{%d,})</code>" % LONG_CODE, r'<code class="long">\1</code>', body)
    return body, md.toc_tokens


def toc_html(entries) -> str:
    items = []
    for level, ident, name in entries:
        if level == 1:
            items.append(f'<li class="l1"><a href="#{ident}"><b>{name}</b></a></li>')
        elif level == 2:
            items.append(f'<li class="l3"><a href="#{ident}">{name}</a></li>')
    return '<nav class="toc"><h2>Contents</h2><ol>' + "".join(items) + "</ol></nav>"


def flatten(tokens, out):
    for t in tokens:
        out.append((t["level"], t["id"], t["name"]))
        flatten(t.get("children", []), out)


def build(guide: dict, keep_html: bool, version: str, chrome: str) -> Path:
    sections, entries = [], []
    for i, src in enumerate(guide["sources"]):
        path = DOCS / src
        text = strip_front_matter(path.read_text(encoding="utf-8"))
        for problem in lint(text, src):
            print(f"warning: {problem}", file=sys.stderr)
        body, tokens = render_markdown(text, f"s{i}-")
        flat: list = []
        flatten(tokens, flat)
        entries.extend(flat)
        sections.append(f'<section class="src">{body}</section>')
    date = _dt.date.today().isoformat()
    foot = f'"{guide["title"]} {html.unescape(guide["subtitle"])} | {guide["ref"]} {version}"'
    page = f"""<!doctype html><html lang="en"><head><meta charset="utf-8"><title>{guide['title']} {guide['subtitle']}</title>
<style>:root{{--foot:{foot};}}{CSS}</style></head><body>
<div class="cover"><div class="kicker">Valheim world generation suite</div><h1>{guide['title']}</h1>
<div class="sub">{guide['subtitle']}</div><div class="aud">{guide['audience']}</div>
<div class="meta"><b>Version {version}</b> &middot; {date} &middot; {guide['ref']}-{version}<br>
Generated from the Markdown sources in <code style="background:none;border:0;color:#cbd5e1">docs/</code>. Core client features verified on Valheim 1.0.32; back up your worlds before editing.</div></div>
{toc_html(entries)}
{''.join(sections)}
</body></html>"""
    out_pdf = DOCS / guide["out"]
    with tempfile.TemporaryDirectory() as tmp:
        html_path = Path(tmp) / (out_pdf.stem + ".html")
        html_path.write_text(page, encoding="utf-8")
        cmd = [chrome, "--headless=new", "--disable-gpu", "--no-sandbox", "--no-pdf-header-footer",
               "--allow-file-access-from-files", f"--print-to-pdf={out_pdf}", html_path.as_uri()]
        subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=180)
        if keep_html:
            shutil.copy(html_path, out_pdf.with_suffix(".html"))
    return out_pdf


def read_version() -> str:
    import json
    try:
        return json.loads((REPO / "hexdist" / "manifest.json").read_text(encoding="utf-8"))["version_number"]
    except Exception:
        return "dev"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--html", action="store_true", help="keep the intermediate HTML next to each PDF")
    ap.add_argument("--copy-hexdist", action="store_true", help="copy the PDFs into hexdist/ as well")
    args = ap.parse_args()
    try:
        import markdown  # noqa: F401
    except ImportError:
        print("Python-Markdown is missing: pip install markdown", file=sys.stderr)
        return 2
    chrome = find_chrome()
    if not chrome:
        print("Chrome/Chromium not found (set CHROME=/path/to/chrome).", file=sys.stderr)
        return 2
    version = read_version()
    for g in GUIDES:
        pdf = build(g, args.html, version, chrome)
        print(f"wrote {pdf.relative_to(REPO)}")
        if args.copy_hexdist:
            dest = REPO / "hexdist" / pdf.name
            shutil.copy(pdf, dest)
            print(f"copied to {dest.relative_to(REPO)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
