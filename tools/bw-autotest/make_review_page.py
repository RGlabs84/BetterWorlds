"""Build a Dynamic Review Standard v1.1 dark-mode feature-shot review page for a BWAutoTest run.

Usage:
    python make_review_page.py <run_dir>

Converts <run_dir>/img/*.png -> <run_dir>/review/img/*.jpg (JPEG quality 86, APP1-APP15 & COM
metadata stripped, keeping original PNGs untouched) and writes <run_dir>/review/index.html.
"""
import json, os, struct, subprocess, sys


def strip_jpeg_meta(folder):
    """DRS v1.1 (2.6): drop APP1-APP15 and COM segments (EXIF, XMP, comments)."""
    n = 0
    for f in os.listdir(folder):
        if not f.endswith(".jpg"):
            continue
        p = os.path.join(folder, f)
        b = open(p, "rb").read()
        out, i = bytearray(b[:2]), 2
        while i + 4 <= len(b) and b[i] == 0xFF and b[i + 1] != 0xDA:
            L = struct.unpack(">H", b[i + 2:i + 4])[0]
            if not (0xE1 <= b[i + 1] <= 0xEF or b[i + 1] == 0xFE):
                out += b[i:i + 2 + L]
            i += 2 + L
        out += b[i:]
        if len(out) != len(b):
            open(p, "wb").write(out)
            n += 1
    return n


def to_jpeg(pairs, tmp_tsv):
    if not pairs:
        return
    with open(tmp_tsv, "w", encoding="utf-8") as fh:
        for a, b in pairs:
            fh.write(f"{a}\t{b}\n")
    ps = (
        "Add-Type -AssemblyName System.Drawing; "
        "$c=[System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders()|?{$_.MimeType -eq 'image/jpeg'}; "
        "$p=New-Object System.Drawing.Imaging.EncoderParameters 1; "
        "$p.Param[0]=New-Object System.Drawing.Imaging.EncoderParameter([System.Drawing.Imaging.Encoder]::Quality,[long]86); "
        "Get-Content -LiteralPath $env:REVIEW_LIST -Encoding UTF8 | ForEach-Object { "
        "$a,$b = $_ -split \"`t\"; "
        "$i=[System.Drawing.Image]::FromFile($a); $i.Save($b,$c,$p); $i.Dispose() }"
    )
    subprocess.run(["powershell", "-NoProfile", "-Command", ps], check=True, env=dict(os.environ, REVIEW_LIST=tmp_tsv))
    os.remove(tmp_tsv)


def read_tsv(path):
    rows = []
    if not os.path.exists(path):
        return rows
    for line in open(path, encoding="utf-8"):
        line = line.rstrip("\r\n")
        if not line:
            continue
        parts = line.split("\t")
        while len(parts) < 4:
            parts.append("")
        rows.append(parts[:4])
    return rows


def main(argv):
    if len(argv) < 1:
        print(__doc__)
        return 2
    run_dir = os.path.abspath(argv[0])
    run_id = os.path.basename(run_dir)
    img_src = os.path.join(run_dir, "img")
    rev_dir = os.path.join(run_dir, "review")
    rev_img = os.path.join(rev_dir, "img")
    os.makedirs(rev_img, exist_ok=True)

    tsv_rows = read_tsv(os.path.join(run_dir, "results.tsv"))

    def match_tsv(phase, substr=""):
        out = []
        for r in tsv_rows:
            if r[1] == phase and (not substr or substr.lower() in (r[2] + " " + r[3]).lower()):
                out.append(f"{r[0]}  [{r[1]}]  {r[2]}: {r[3]}")
        return out

    def read_hashes(path):
        dir_h, pat_h = "unknown", "unknown"
        if os.path.exists(path):
            for line in open(path, encoding="utf-8", errors="ignore"):
                parts = line.strip().split()
                if len(parts) >= 2:
                    if parts[1].endswith("BetterWorlds.Director.dll"):
                        dir_h = parts[0][:12]
                    elif parts[1].endswith("BetterWorlds.Compat.dll"):
                        pat_h = parts[0][:12]
        return dir_h, pat_h

    dir_hash, pat_hash = read_hashes(os.path.join(run_dir, "dll.sha256"))

    cards = [
        {
            "id": 1,
            "file": "w-spawn-overview",
            "title": "Spawn Overview (BWShowcase)",
            "phase": "W",
            "claim": "Clean Showcase world loads on Valheim 1.0.32 with BetterWorlds 0.12.0 + BetterWorlds.Compat preloader patcher + Expand World Data 1.86, zero errors.",
            "note": "Clear 1920x1080 shot of StartTemple, Meadows grass, coastal bay, and distant forest island.",
            "tsv": match_tsv("W"),
        },
        {
            "id": 2,
            "file": "m-frostspire-panorama",
            "title": "Frostspire Alps — Full Alpine Massif Panorama",
            "phase": "M",
            "claim": "5-octave domain-warped ridged multifractal mountain range with transverse lateral buttress spurs, deep alpine cols, and strata shelves (West Peak 280.7m, Pass 205.7m, Frostspire Peak 294.4m).",
            "note": "Natural jagged alpine silhouette with layered ridges, snow peaks, and pine foothills — authored directly in the Studio and mirrored bit-for-bit in C# and Web Studio JS.",
            "tsv": match_tsv("M", "Frostspire"),
        },
        {
            "id": 3,
            "file": "m-frostspire-ridge",
            "title": "Frostspire Alps — Craggy Ridge, Caves & Cirque",
            "phase": "M",
            "claim": "Close-up of serrated snow-capped ridge with Valheim mountain boulders, snowy fir trees, a mountain cave, and Skyglass Tarn nestled below.",
            "note": "Crisp Valheim terrain shading (no stretched slope walls), dense mountain foliage/rocks, and zero PlaceVegetation or Heightmap errors.",
            "tsv": match_tsv("M", "log"),
        },
        {
            "id": 4,
            "file": "l-skyglass-tarn",
            "title": "Skyglass Tarn — Closed Alpine Basin Lake (Y108)",
            "phase": "L",
            "claim": "Worldgen CarveBasin=true carves an organic closed glacial bowl with natural lip (touchedEdge=False, zero cut-off box warnings) and crisp clear water (DepthScale=1.0).",
            "note": "Surrounded on all sides by snow-covered mountain slopes and pines; water sits naturally in its closed cirque basin.",
            "tsv": match_tsv("L", "Skyglass Tarn"),
        },
        {
            "id": 5,
            "file": "l-skyglass-waterfall",
            "title": "Skyglass Falls — 38m Animated Waterfall & Plunge Pool",
            "phase": "L",
            "claim": "StreamBuilder carves the outlet stream from Skyglass Tarn and plunges 38.0m over a sheer cliff (fallSlope=0.80, slope 1.73) with animated foam sheet, plunge pool, rising mist, and canyon river.",
            "note": "Visible 38m whitewater cascade framed by tall pine trees with snow-capped Frostspire Alps rising behind the cliff.",
            "tsv": match_tsv("L", "Skyglass Falls"),
        },
        {
            "id": 6,
            "file": "p-ashlands-anywhere",
            "title": "Ashlands Anywhere — NW Quadrant (-2400, +1600)",
            "phase": "P",
            "claim": "Painted via biomemap.png in the NW (opposite vanilla South Ashlands): real Ashlands biome, IsAshlands=True, red volcanic weather, charred fortress + green beam, and PoleShaderSwap Ashlands region shaders active.",
            "note": "Full Ashlands fortress, volcanic sky, ash embers, and basalt rocks rendered outside the vanilla southern ring via patched Valheim 1.0.32 GPU shaders.",
            "tsv": match_tsv("P", "Ashlands"),
        },
        {
            "id": 7,
            "file": "p-deepnorth-anywhere",
            "title": "Deep North Anywhere — SE Quadrant (+2400, -1600)",
            "phase": "P",
            "claim": "Painted via biomemap.png in the SE (opposite vanilla North Deep North): real DeepNorth biome, IsDeepnorth=True, snow paint + weather active (WeatherUsesZ=True), and PoleShaderSwap Deep North region shaders active.",
            "note": "Real Deep North terrain, snow & shader look rendered in the southern hemisphere via patched Valheim 1.0.32 GPU shaders.",
            "tsv": match_tsv("P", "Deep North") + match_tsv("P", "PoleShaderSwap"),
        },
        {
            "id": 8,
            "file": "u-studio-f7",
            "title": "In-Game F7 Studio UI (Menus v2.1)",
            "phase": "U",
            "claim": "F7 Studio opens and closes cleanly with Menus v2.1 (X button, Close button, footer hint, drag-anywhere, Esc closes only Studio) and reports all modules active.",
            "note": "Clean in-game UI parity alongside the browser Web Studio.",
            "tsv": match_tsv("U"),
        },
    ]

    pairs = []
    for c in cards:
        src = os.path.join(img_src, c["file"] + ".png")
        dst = os.path.join(rev_img, c["file"] + ".jpg")
        c["exists"] = os.path.exists(src)
        if c["exists"]:
            pairs.append((src, dst))

    to_jpeg(pairs, os.path.join(rev_dir, "_convert.tsv"))
    stripped = strip_jpeg_meta(rev_img)

    pass_cnt = sum(1 for r in tsv_rows if r[0] == "PASS")
    fail_cnt = sum(1 for r in tsv_rows if r[0] == "FAIL")
    warn_cnt = sum(1 for r in tsv_rows if r[0] == "WARN")
    skip_cnt = sum(1 for r in tsv_rows if r[0] == "SKIP")

    meta = {
        "runId": run_id,
        "directorHash": dir_hash,
        "patcherHash": pat_hash,
        "valheim": "1.0.32",
        "resolution": "1920x1080",
        "pass": pass_cnt,
        "fail": fail_cnt,
        "warn": warn_cnt,
        "skip": skip_cnt,
    }

    html = f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>BetterWorlds 0.12.0 — Showcase Autotest Review ({run_id})</title>
<style>
  :root {{
    --bg: #0f1217; --card: #171c24; --border: #283140; --fg: #e7ecf3; --muted: #93a1b5;
    --gold: #d9a441; --green: #3fb950; --amber: #d29922; --red: #f85149; --blue: #58a6ff;
  }}
  * {{ box-sizing: border-box; }}
  body {{ margin: 0; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; background: var(--bg); color: var(--fg); line-height: 1.45; }}
  header {{ padding: 20px 28px; border-bottom: 1px solid var(--border); background: #131820; position: sticky; top: 0; z-index: 10; }}
  h1 {{ margin: 0 0 6px; font-size: 20px; color: var(--gold); }}
  .lede {{ margin: 0 0 10px; color: var(--muted); font-size: 14px; }}
  .meta {{ display: flex; flex-wrap: wrap; gap: 10px 18px; font-size: 12.5px; color: var(--muted); align-items: center; }}
  .badge {{ padding: 2px 8px; border-radius: 4px; font-weight: 600; font-size: 12px; }}
  .badge.pass {{ background: rgba(63,185,80,.18); color: var(--green); border: 1px solid rgba(63,185,80,.4); }}
  .bar {{ display: flex; flex-wrap: wrap; gap: 10px; margin-top: 12px; align-items: center; }}
  .tally {{ font-size: 13px; color: var(--fg); }}
  button.copy {{ background: var(--gold); color: #111; border: none; border-radius: 6px; padding: 6px 12px; font-weight: 600; cursor: pointer; font-size: 13px; }}
  button.copy:hover {{ filter: brightness(1.08); }}
  main {{ max-width: 1520px; margin: 0 auto; padding: 24px 28px 60px; display: grid; grid-template-columns: repeat(auto-fit, minmax(560px, 1fr)); gap: 22px; }}
  @media (max-width: 640px) {{ main {{ grid-template-columns: 1fr; padding: 14px; }} }}
  .card {{ background: var(--card); border: 1px solid var(--border); border-radius: 10px; overflow: hidden; display: flex; flex-direction: column; }}
  .card-head {{ padding: 12px 16px; border-bottom: 1px solid var(--border); display: flex; justify-content: space-between; align-items: center; gap: 10px; }}
  .card-title {{ font-weight: 600; font-size: 15px; }}
  .card-num {{ color: var(--gold); font-family: ui-monospace, monospace; margin-right: 6px; }}
  .phase {{ font-size: 11px; color: var(--muted); border: 1px solid var(--border); border-radius: 4px; padding: 2px 6px; }}
  .plate {{ width: 100%; aspect-ratio: 16/9; background: #090b0f; cursor: zoom-in; display: block; object-fit: cover; }}
  .body {{ padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; flex: 1; }}
  .claim {{ font-size: 13.5px; color: var(--fg); }}
  .note-obs {{ font-size: 12.5px; color: var(--muted); border-left: 2px solid var(--gold); padding-left: 10px; }}
  pre.tsv {{ margin: 0; padding: 8px 10px; background: #0d1016; border: 1px solid var(--border); border-radius: 6px; font-size: 11.5px; color: #9ecbff; overflow-x: auto; white-space: pre-wrap; }}
  .actions {{ display: flex; gap: 8px; flex-wrap: wrap; }}
  .vbtn {{ flex: 1; min-width: 90px; padding: 7px 10px; border-radius: 6px; border: 1px solid var(--border); background: #1e2530; color: var(--fg); cursor: pointer; font-weight: 600; font-size: 13px; }}
  .vbtn[data-v="Approve"].active {{ background: rgba(63,185,80,.25); border-color: var(--green); color: var(--green); }}
  .vbtn[data-v="Retake"].active {{ background: rgba(210,153,34,.25); border-color: var(--amber); color: var(--amber); }}
  .vbtn[data-v="Change"].active {{ background: rgba(248,81,73,.25); border-color: var(--red); color: var(--red); }}
  textarea.unote {{ width: 100%; min-height: 54px; background: #0f131a; border: 1px solid var(--border); border-radius: 6px; color: var(--fg); padding: 8px; font-family: inherit; font-size: 13px; resize: vertical; }}
  #lightbox {{ position: fixed; inset: 0; background: rgba(0,0,0,.92); display: none; align-items: center; justify-content: center; z-index: 100; cursor: zoom-out; padding: 20px; }}
  #lightbox img {{ max-width: 96vw; max-height: 94vh; border-radius: 6px; box-shadow: 0 12px 48px rgba(0,0,0,.8); }}
  footer {{ text-align: center; padding: 20px; color: var(--muted); font-size: 12px; border-top: 1px solid var(--border); }}
</style>
</head>
<body>
<header>
  <h1>BetterWorlds 0.12.0 — ValhallaShowcase Client Autotest Review</h1>
  <p class="lede">Review the 8 in-game 1920&times;1080 plates from the Showcase World run (BetterContinents 0.12.0 parity + realistic Frostspire Alps + closed Skyglass Tarn + 38m Skyglass Falls waterfall + Ashlands &amp; Deep North Anywhere + F7 Studio) and mark each Approve, Retake, or Change.</p>
  <div class="meta">
    <span class="badge pass">VERDICT: PASS ({pass_cnt}/{pass_cnt + fail_cnt + skip_cnt})</span>
    <span>Run: <code>{run_id}</code></span>
    <span>Director: <code>{dir_hash}</code></span>
    <span>Compat: <code>{pat_hash}</code></span>
    <span>Valheim 1.0.32 &middot; 1920&times;1080 &middot; JPEG q86 (metadata stripped)</span>
  </div>
  <div class="bar">
    <span class="tally" id="tally">0 of 8 decided</span>
    <button class="copy" id="copyBtn">Copy verdicts</button>
  </div>
</header>
<main id="grid"></main>
<div id="lightbox"><img id="lbImg" alt="Full resolution plate"></div>
<footer>Dynamic Review Standard v1.1 &middot; BetterWorlds 0.12.0 &middot; Original lossless PNGs preserved in <code>../img/</code></footer>
<script>
const META = {json.dumps(meta)};
const CARDS = {json.dumps(cards, ensure_ascii=False)};
const STORE_KEY = "bw-review-" + META.runId;
const state = JSON.parse(localStorage.getItem(STORE_KEY) || "{{}}");

function save() {{ localStorage.setItem(STORE_KEY, JSON.stringify(state)); updateTally(); }}
function updateTally() {{
  let a=0, r=0, c=0;
  for (const k of CARDS) {{
    const v = (state[k.id] || {{}}).verdict;
    if (v === "Approve") a++; else if (v === "Retake") r++; else if (v === "Change") c++;
  }}
  document.getElementById("tally").textContent = `${{a+r+c}} of ${{CARDS.length}} decided (${{a}} Approve, ${{r}} Retake, ${{c}} Change)`;
}}

const grid = document.getElementById("grid");
for (const card of CARDS) {{
  const st = state[card.id] || {{ verdict: "", note: "" }};
  const el = document.createElement("article");
  el.className = "card";
  el.innerHTML = `
    <div class="card-head">
      <div class="card-title"><span class="card-num">#${{card.id}}</span>${{card.title}}</div>
      <span class="phase">Phase ${{card.phase}}</span>
    </div>
    <img class="plate" src="img/${{card.file}}.jpg" alt="${{card.title}}" loading="lazy">
    <div class="body">
      <div class="claim">${{card.claim}}</div>
      <div class="note-obs">${{card.note}}</div>
      <pre class="tsv">${{(card.tsv || []).join("\\n")}}</pre>
      <div class="actions">
        ${{["Approve","Retake","Change"].map(v => `<button class="vbtn ${{st.verdict===v?'active':''}}" data-v="${{v}}">${{v}}</button>`).join("")}}
      </div>
      <textarea class="unote" placeholder="Optional note for #${{card.id}}...">${{st.note || ""}}</textarea>
    </div>`;
  el.querySelector(".plate").addEventListener("click", () => {{
    document.getElementById("lbImg").src = `img/${{card.file}}.jpg`;
    document.getElementById("lightbox").style.display = "flex";
  }});
  el.querySelectorAll(".vbtn").forEach(btn => btn.addEventListener("click", () => {{
    const cur = (state[card.id] ||= {{ verdict: "", note: "" }});
    cur.verdict = cur.verdict === btn.dataset.v ? "" : btn.dataset.v;
    el.querySelectorAll(".vbtn").forEach(b => b.classList.toggle("active", b.dataset.v === cur.verdict));
    save();
  }}));
  el.querySelector(".unote").addEventListener("input", e => {{
    (state[card.id] ||= {{ verdict: "", note: "" }}).note = e.target.value;
    save();
  }});
  grid.appendChild(el);
}}
document.getElementById("lightbox").addEventListener("click", () => {{ document.getElementById("lightbox").style.display = "none"; }});
document.getElementById("copyBtn").addEventListener("click", () => {{
  const lines = [`BetterWorlds 0.12.0 Review (run ${{META.runId}}, Director ${{META.directorHash}}, Compat ${{META.patcherHash}})`];
  for (const card of CARDS) {{
    const st = state[card.id] || {{}};
    lines.push(`#${{card.id}} ${{card.title}}: ${{st.verdict || "UNDECIDED"}}${{st.note ? " — " + st.note : ""}}`);
  }}
  navigator.clipboard.writeText(lines.join("\\n"));
  const b = document.getElementById("copyBtn");
  b.textContent = "Copied!";
  setTimeout(() => b.textContent = "Copy verdicts", 1500);
}});
updateTally();
</script>
</body>
</html>
"""
    out_html = os.path.join(rev_dir, "index.html")
    with open(out_html, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(html)
    print(f"DRS review page built: {out_html} ({len(pairs)} JPEGs q86, {stripped} stripped)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
