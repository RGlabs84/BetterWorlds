/*
 * BetterWorlds Studio: the "Better Continents noise" card (0.11.2, WP-6, agent N): Better Continents 10's four presets, a layer editor for the noise
 * stack (noisestack.json, CONTRACT-BC format 9) and its preview at the project's seed. The maths is noise.js (the game's port's twin); the presets are
 * presets/presets.js (converted once from BC10's own preset files); the terrain preview, Export ALL, Send to Game and Load from Game are in
 * world_backdrop.js (section 4I) and index.html.
 *
 * The state: WorldState.noiseStack = { stack, mode, preset } or null.
 *   stack  noisestack.json's content (noise.js clean()).
 *   mode   'world': the noise IS the world (no heightmap.png or biomemap.png is exported; the game's own biome terrain is made over the noise, as on a
 *          Better Continents preset world); 'over': laid over the heightmap's base height (BC10's ApplyHeightmap, then the stack).
 *   preset the Better Continents preset it came from (a label only).
 * The game's sea level is the Studio's (Sea Level Adjustment = 0.5 + Sea level / 400); a preset sets it (0.52 = +8 m).
 */
(function (root, factory) {
  const api = factory(root);
  if (typeof module === 'object' && module.exports) module.exports = api;
  else root.BetterWorldsNoiseUi = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function (root) {
  'use strict';

  const N = () => root.BetterWorldsNoise || null;
  const PRESETS = () => root.BetterWorldsBcPresets || null;
  const ENGINE = () => root.BetterWorldsEngine || null;
  const WS = () => root.WorldState || null;
  const PRESET_ORDER = ['Continents', 'Pangaea', 'Swirls', 'Vanillaish'];
  const PREVIEW = 192;
  const esc = (s) => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', '\'': '&#39;' }[c]));
  const copy = (o) => JSON.parse(JSON.stringify(o));

  // ---- the state -----------------------------------------------------------------------------------------------------------------------------------

  /** A noise state from anything ({ stack, mode, preset }, or a bare stack): null when there is no usable stack. */
  function normalizeState(v) {
    const lib = N();
    if (!v || typeof v !== 'object' || !lib) return null;
    const src = v.stack !== undefined ? v.stack : v;
    const c = lib.clean(src);
    if (c.error) return null;
    return { stack: c.stack, mode: v.mode === 'over' ? 'over' : 'world', preset: typeof v.preset === 'string' ? v.preset : null };
  }
  function current() { const ws = WS(); return ws ? normalizeState(ws.get().noiseStack) : null; }
  function setState(next) { const ws = WS(); if (ws) ws.set({ noiseStack: next ? normalizeState(next) : null }); }

  /**
   * The noise state for a world that is loaded (Load from Game, a folder import): noisestack.json's text or object (null: the world has none), with
   * whether a heightmap.png came with it. -> { state, notes }.
   */
  function stateFromFile(src, ctx) {
    const lib = N();
    if (src == null) return { state: null, notes: [] };
    if (!lib) return { state: null, notes: ['noisestack.json could not be read here (noise.js is not loaded): it is not sent back'] };
    const r = typeof src === 'string' ? lib.parse(src) : lib.clean(src);
    if (r.error) return { state: null, notes: [r.error + ': left out'] };
    const mode = ctx && ctx.hasHeightmap ? 'over' : 'world';
    const notes = [`noisestack.json: ${lib.describe(r.stack)} (${mode === 'world' ? 'the whole world: no heightmap.png' : 'laid over heightmap.png'})`];
    r.notes.forEach(n => notes.push('noisestack.json: ' + n));
    return { state: r.stack.NoiseLayers.length ? { stack: r.stack, mode, preset: null } : null, notes };
  }

  /** The heightmap.cfg keys of a preset (its cfg text read as the game reads it): { bc: { id: value }, sla }. */
  function presetCfg(text) {
    const E = ENGINE(), bc = {};
    let sla = 0.5;
    String(text || '').split(/\r?\n/).forEach(line => {
      const t = line.trim();
      if (!t || t[0] === '#' || t[0] === ';' || t[0] === '[') return;
      const eq = t.indexOf('=');
      if (eq < 0) return;
      const key = t.slice(0, eq).trim(), val = t.slice(eq + 1).trim();
      if (/^sea level adjustment$/i.test(key)) { const n = parseFloat(val); if (Number.isFinite(n)) sla = n; return; }
      const p = E && E.bcKeysParse ? E.bcKeysParse(key, val) : null;
      if (p && p.value !== null) { bc[p.id] = p.value; if (p.id === 'mapEdgeDropOff' && p.value === true) bc.mapEdgeDropOffExplicit = true; }
    });
    return { bc, sla };
  }

  /** Load one of Better Continents' presets into the project: its noise (the whole world), its heightmap.cfg keys and its sea level. */
  function applyPreset(name) {
    const P = PRESETS(), ws = WS(), E = ENGINE();
    const p = P && P[name];
    if (!p || !ws) return false;
    const cfg = presetCfg(p.cfg);
    const st = ws.get();
    const keys = E && E.bcKeysOf ? Object.assign({}, E.bcKeysOf(st), cfg.bc) : cfg.bc;
    ws.set({
      noiseStack: normalizeState({ stack: copy(p.noisestack), mode: 'world', preset: name }),
      bcKeys: keys,
      seaLevel: Math.round((cfg.sla - 0.5) * 400 * 1e6) / 1e6
    });
    return true;
  }

  // ---- the preview -------------------------------------------------------------------------------------------------------------------------------

  let runtimeMemo = null;
  /** The stack's runtime at the project's seed and square (memoised on the stack, the seed and the size). */
  function runtimeOf(ns, st) {
    const lib = N();
    if (!lib || !ns) return null;
    const size = 2 * ((Number(st.worldSize) || 10000) + (Number(st.edgeSize) || 0));
    const key = JSON.stringify(ns.stack) + '|' + st.worldSeed + '|' + size;
    if (runtimeMemo && runtimeMemo.key === key) return runtimeMemo.rt;
    let rt = null;
    try { rt = lib.build(ns.stack, lib.worldSeed(st.worldSeed), size); } catch (e) { rt = null; }
    runtimeMemo = { key, rt };
    return rt;
  }

  // height colours of the base height (absolute metres; the sea at 30 m)
  function heightColour(m) {
    if (m <= 30) { const d = Math.min(1, (30 - m) / 120); return [Math.round(40 - 30 * d), Math.round(110 - 70 * d), Math.round(170 - 60 * d)]; }
    const h = m - 30;
    if (h < 6) return [214, 200, 150];
    if (h < 50) { const t = h / 50; return [Math.round(96 - 40 * t), Math.round(150 - 30 * t), Math.round(70 - 20 * t)]; }
    if (h < 100) { const t = (h - 50) / 50; return [Math.round(56 + 70 * t), Math.round(120 - 20 * t), Math.round(50 + 30 * t)]; }
    const t = Math.min(1, (h - 100) / 120); return [Math.round(126 + 110 * t), Math.round(100 + 140 * t), Math.round(80 + 160 * t)];
  }

  let drawToken = 0;
  /**
   * Draw the preview into the canvas: 'final' = the base height the game makes (BC10's V3: the stack over 0, - 0.15 + the sea, the drop-off, the
   * centre clamp, as metres over the sea), 'n<i>' / 'm<i>' = layer i's noise / mask (0 black .. 1 white). Exact values (no grid), a few rows per frame.
   */
  function drawPreview(canvas, view, ns, st) {
    const lib = N(), E = ENGINE();
    const token = ++drawToken;
    const ctx = canvas.getContext('2d');
    const W = canvas.width, H = canvas.height;
    const rt = runtimeOf(ns, st);
    if (!rt) { ctx.fillStyle = '#0b1220'; ctx.fillRect(0, 0, W, H); return; }
    const R = Number(st.worldSize) || 10000, T = R + (Number(st.edgeSize) || 0), side = 2 * T;
    const keys = E && E.bcKeysOf ? E.bcKeysOf(st) : { mapEdgeDropOff: true, mountainsAllowedAtCenter: true };
    const sla = Math.min(1, Math.max(0, 0.5 + (Number(st.seaLevel) || 0) / 400));
    const opts = { sla, dropOff: keys.mapEdgeDropOff ? { R, T } : null, mountainsAllowedAtCenter: keys.mountainsAllowedAtCenter !== false };
    const img = ctx.createImageData(W, H);
    const li = view.length > 1 ? parseInt(view.slice(1), 10) : -1;
    const L = li >= 0 ? rt.layers[li] : null;
    let row = 0;
    const step = () => {
      if (token !== drawToken) return;
      const until = Math.min(H, row + 12);
      for (; row < until; row++) {
        const wz = (0.5 - (row + 0.5) / H) * side;
        for (let x = 0; x < W; x++) {
          const wx = ((x + 0.5) / W - 0.5) * side, o = (row * W + x) * 4;
          let r, g, b;
          if (view === 'final') {
            if (Math.hypot(wx, wz) > T) { r = 12; g = 18; b = 32; }
            else { const m = 30 + (lib.baseV3(rt, wx, wz, 0, opts) - 0.15) * 200; [r, g, b] = heightColour(m); }
          } else {
            const src = view[0] === 'm' ? (L && L.mask) : (L && L.noise);
            const v = src ? Math.max(0, Math.min(1, src.get(wx, wz))) : 0;
            r = g = b = Math.round(v * 255);
          }
          img.data[o] = r; img.data[o + 1] = g; img.data[o + 2] = b; img.data[o + 3] = 255;
        }
      }
      ctx.putImageData(img, 0, 0);
      if (row < H) (root.requestAnimationFrame || ((fn) => setTimeout(fn, 0)))(step);
    };
    step();
  }

  // ---- the card ----------------------------------------------------------------------------------------------------------------------------------

  let host = null, view = 'final', openLayers = new Set([0]), lastSig = '';

  function mount(el) {
    host = el;
    if (!host) return;
    const ws = WS();
    if (ws) ws.addListener(() => { const sig = signature(); if (sig !== lastSig) render(); });
    host.addEventListener('change', onChange);
    host.addEventListener('click', onClick);
    render();
  }

  function signature() {
    const st = WS() ? WS().get() : {};
    return JSON.stringify([st.noiseStack || null, st.worldSeed, st.worldSize, st.edgeSize, st.seaLevel, st.bcKeys || null]);
  }

  function fieldVisible(d, s, part) {
    const warp = part === 'noiseWarpSettings' || part === 'maskWarpSettings';
    if (d.hidden) return false;
    if (d.name === 'NoiseType') return !warp;
    switch (d.when) {
      case 'fractal': return s.FractalType !== 'None';
      case 'pingpong': return !warp && s.FractalType === 'PingPong';
      case 'cellular': return !warp && s.NoiseType === 'Cellular';
      case 'warp': return warp;
      case 'value': return !warp;
      case 'smooth': return !warp && s.UseSmoothThreshold;
      case 'threshold': return !warp && s.UseThreshold;
      case 'range': return !warp && s.UseRange;
      case 'opacity': return !warp && s.UseOpacity;
      case 'blend': return part === 'noiseSettings';
      default: return true;
    }
  }

  function fieldHtml(d, s, li, part) {
    const lib = N(), id = `${li}|${part}|${d.name}`, v = s[d.name];
    const title = d.help ? ` title="${esc(d.help)}"` : '';
    let input;
    if (d.kind === 'b') input = `<input type="checkbox" data-nz="${esc(id)}"${v ? ' checked' : ''}>`;
    else if (d.kind === 'e') {
      const warp = part === 'noiseWarpSettings' || part === 'maskWarpSettings';
      const values = d.name === 'FractalType' ? (warp ? lib.WARP_FRACTALS : lib.NOISE_FRACTALS).concat(d.values.filter(x => x === v && !(warp ? lib.WARP_FRACTALS : lib.NOISE_FRACTALS).includes(x))) : d.values;
      input = `<select data-nz="${esc(id)}" style="max-width:140px;">${values.map(x => `<option${x === v ? ' selected' : ''}>${esc(x)}</option>`).join('')}</select>`;
    } else {
      const shown = d.kind === 'f' ? lib.floatText(v) : String(v);
      input = `<input type="number" data-nz="${esc(id)}" value="${esc(shown)}" step="${d.step || 'any'}" min="${d.min !== undefined ? d.min : ''}" max="${d.max !== undefined ? d.max : ''}" style="width:96px;">`;
    }
    return `<label class="control-row" style="gap:6px;"><span${title} style="font-size:0.7rem;">${esc(d.label || d.name)}</span>${input}</label>`;
  }

  function partHtml(layer, li, part, label, canRemove) {
    const lib = N(), s = layer[part];
    const toggle = part === 'noiseSettings' ? '' :
      `<label class="toggle-row" style="font-size:0.72rem;"><span>${esc(label)}</span><input type="checkbox" data-nzpart="${li}|${part}"${s ? ' checked' : ''}${part === 'maskWarpSettings' && !layer.maskSettings ? ' disabled' : ''}></label>`;
    if (!s) return toggle;
    const fields = lib.FIELDS.filter(d => fieldVisible(d, s, part)).map(d => fieldHtml(d, s, li, part)).join('');
    const presetBtns = part === 'noiseSettings'
      ? `<button class="tool-btn" data-nzset="${li}|${part}|default" style="height:22px; font-size:0.66rem;" title="BC10's default noise (OpenSimplex2, FBm x7, 0.0005)">Default</button><button class="tool-btn" data-nzset="${li}|${part}|ridged" style="height:22px; font-size:0.66rem;" title="BC10's ridged noise">Ridges</button>`
      : part === 'maskSettings' ? `<button class="tool-btn" data-nzset="${li}|${part}|mask25" style="height:22px; font-size:0.66rem;" title="BC10's '25%' mask: a smooth threshold from 0.6 to 0.75">25%</button>` : '';
    return `${toggle}<div style="border-left:2px solid #334155; padding-left:6px; display:flex; flex-direction:column; gap:2px;">` +
      (part === 'noiseSettings' ? `<div style="font-size:0.7rem; font-weight:700; color:#cbd5e1;">${esc(label)} ${presetBtns}</div>` : (presetBtns ? `<div>${presetBtns}</div>` : '')) + fields + '</div>';
  }

  function layerHtml(layer, li, count) {
    const lib = N(), n = layer.noiseSettings, open = openLayers.has(li);
    const head = `${n.NoiseType} ${n.FractalType === 'None' ? '' : n.FractalType + ' x' + n.FractalOctaves + ' '}f${lib.floatText(n.Frequency)}` +
      (layer.noiseWarpSettings ? ', warp' : '') + (layer.maskSettings ? ', mask' : '') + (n.BlendMode !== 'Normal' ? ', ' + n.BlendMode : '');
    const btn = (act, txt, tip, dis) => `<button class="tool-btn" data-nzlayer="${li}|${act}" style="height:22px; padding:0 6px; font-size:0.7rem;" title="${esc(tip)}"${dis ? ' disabled' : ''}>${txt}</button>`;
    return `<div style="border:1px solid var(--card-border, #334155); border-radius:8px; padding:5px 7px; background:rgba(15,27,42,0.5);">` +
      `<div style="display:flex; align-items:center; gap:4px;"><button class="tool-btn" data-nzlayer="${li}|open" style="height:22px; padding:0 6px; font-size:0.7rem;">${open ? '▾' : '▸'}</button>` +
      `<span style="flex:1; font-size:0.72rem;"><b>Layer ${li + 1}</b> <span style="color:#94a3b8;">${esc(head)}</span></span>` +
      btn('up', '↑', 'Move up (the layers apply in order, the first at the bottom)', li === 0) + btn('down', '↓', 'Move down', li === count - 1) + btn('delete', '✕', 'Delete this layer') + '</div>' +
      (open ? `<div style="display:flex; flex-direction:column; gap:4px; margin-top:4px;">` +
        partHtml(layer, li, 'noiseSettings', 'Noise') + partHtml(layer, li, 'noiseWarpSettings', 'Noise warp') +
        partHtml(layer, li, 'maskSettings', 'Mask (mixes this layer with the ones under it)') + partHtml(layer, li, 'maskWarpSettings', 'Mask warp') + '</div>' : '') + '</div>';
  }

  function render() {
    if (!host) return;
    lastSig = signature();
    const lib = N(), P = PRESETS();
    if (!lib || !lib.available()) {
      host.innerHTML = '<div style="font-size:0.72rem; color:#fca5a5;">The noise stack needs noise.js and lib/FastNoiseLite.js beside this page: they did not load.</div>';
      return;
    }
    if (!WS()) { host.innerHTML = ''; return; }
    const st = WS().get(), ns = current();
    const presetsHtml = PRESET_ORDER.filter(n => P && P[n]).map(n =>
      `<button class="tool-btn" data-nzpreset="${esc(n)}" title="Better Continents' ${esc(n)} preset: its noise at your seed (the whole world), Override All off, no mountains at the centre, the map edge drop-off, Sea Level Adjustment 0.52" style="display:flex; flex-direction:column; align-items:center; gap:2px; padding:3px; height:auto;${ns && ns.preset === n ? ' outline:2px solid #fbbf24;' : ''}">` +
      `<img src="presets/${esc(n)}/preview.png" alt="" style="width:100%; aspect-ratio:1; object-fit:cover; border-radius:4px;" onerror="this.style.display='none'"><span style="font-size:0.68rem;">${esc(n)}</span></button>`).join('');
    let body = `<div style="font-size:0.72rem; font-weight:700; color:#38bdf8; text-transform:uppercase;">Better Continents presets</div>` +
      (presetsHtml ? `<div style="display:grid; grid-template-columns:repeat(4, 1fr); gap:4px;">${presetsHtml}</div>` : '<div style="font-size:0.7rem; color:#94a3b8;">presets/presets.js did not load: no presets.</div>');
    if (!ns) {
      body += `<div style="font-size:0.7rem; color:#94a3b8; line-height:1.45;">No noise stack: the world is your heightmap. Pick a preset, or start an empty stack to lay noise over your heightmap.</div>` +
        `<div style="display:flex; gap:6px;"><button class="tool-btn" data-nzact="new-world" style="flex:1; height:26px; font-size:0.7rem;" title="One default layer as the whole world (no heightmap.png)">+ Noise world</button>` +
        `<button class="tool-btn" data-nzact="new-over" style="flex:1; height:26px; font-size:0.7rem;" title="One layer laid over your heightmap (Linear Dodge: adds to it)">+ Noise over heightmap</button>` +
        `<button class="tool-btn" data-nzact="load" style="flex:1; height:26px; font-size:0.7rem;">Load noisestack.json…</button></div>`;
    } else {
      const layers = ns.stack.NoiseLayers;
      const seed = lib.worldSeed(st.worldSeed), sla = 0.5 + (Number(st.seaLevel) || 0) / 400;
      const viewOpts = ['<option value="final">Final: the base height the game makes</option>'].concat(layers.map((l, i) =>
        `<option value="n${i}">Layer ${i + 1}: noise</option>` + (l.maskSettings ? `<option value="m${i}">Layer ${i + 1}: mask</option>` : '')));
      if (!viewOpts.some(o => o.includes(`value="${view}"`))) view = 'final';
      body +=
        `<div style="font-size:0.7rem; line-height:1.45; color:#cbd5e1;">${ns.preset ? `<b>${esc(ns.preset)}</b> (Better Continents preset). ` : ''}${esc(lib.describe(ns.stack))}.</div>` +
        `<label class="control-row"><span style="font-size:0.72rem;" title="Whole world: no heightmap.png is written; the game makes its own biome terrain over the noise (Heightmap Override All does not apply), as on a Better Continents preset world. Over the heightmap: BC10's ApplyHeightmap, then the noise layers.">Shapes</span>` +
        `<select data-nzmode="1"><option value="world"${ns.mode === 'world' ? ' selected' : ''}>the whole world (no heightmap.png)</option><option value="over"${ns.mode === 'over' ? ' selected' : ''}>over the heightmap</option></select></label>` +
        `<label class="control-row"><span style="font-size:0.72rem;" title="Better Continents' GlobalScale: every layer's frequency is divided by it (the presets carry 0.99999994).">GlobalScale</span><input type="number" data-nzglobal="1" value="${esc(lib.floatText(ns.stack.GlobalScale))}" step="0.01" min="0.01" style="width:96px;"></label>` +
        `<div style="display:flex; gap:6px; align-items:flex-start;"><canvas id="nzPreview" width="${PREVIEW}" height="${PREVIEW}" style="width:${PREVIEW}px; height:${PREVIEW}px; border-radius:8px; border:1px solid #334155; image-rendering:pixelated;"></canvas>` +
        `<div style="display:flex; flex-direction:column; gap:4px; font-size:0.68rem; color:#94a3b8; line-height:1.4;"><select data-nzview="1" style="max-width:150px;">${viewOpts.join('')}</select>` +
        `<span>Seed "${esc(st.worldSeed)}" (${seed}); ${((Number(st.worldSize) || 0) + (Number(st.edgeSize) || 0)) * 2} m square; sea level ${sla.toFixed(3)}${ns.mode === 'world' ? '' : '; over 0 here (the map shows it over your heightmap)'}.</span>` +
        `<span>The same maths and seeding as the game (BC10's noise stack); the game computes in float32, so values differ in the last digits.</span></div></div>` +
        `<div style="display:flex; flex-direction:column; gap:4px;">${layers.map((l, i) => layerHtml(l, i, layers.length)).join('')}</div>` +
        `<div style="display:flex; gap:6px; flex-wrap:wrap;"><button class="tool-btn" data-nzact="add" style="flex:1; height:26px; font-size:0.7rem;">+ Layer</button>` +
        `<button class="tool-btn" data-nzact="download" style="flex:1; height:26px; font-size:0.7rem;" title="noisestack.json (also written by Export ALL and Send to Game)">⬇ noisestack.json</button>` +
        `<button class="tool-btn" data-nzact="load" style="flex:1; height:26px; font-size:0.7rem;">Load…</button>` +
        `<button class="tool-btn" data-nzact="clear" style="flex:1; height:26px; font-size:0.7rem;" title="Remove the noise stack from the project">✕ Remove</button></div>` +
        (ns.mode === 'world' ? `<div style="font-size:0.68rem; color:#fcd34d; line-height:1.4;">Whole world: Export ALL and Send to Game write noisestack.json and heightmap.cfg, but no heightmap.png or biomemap.png (the game decides the biomes over the noise; the biome painter has no effect). The map's terrain is approximate (no rivers).</div>` : '');
    }
    body += '<div style="font-size:0.66rem; color:#94a3b8; line-height:1.4;">noisestack.json applies only to worlds created by BetterWorlds 0.11.2 or later; in game, <code>bw_noise info</code> shows it.</div>';
    host.innerHTML = body;
    const cv = host.querySelector('#nzPreview');
    if (cv && ns) drawPreview(cv, view, ns, st);
  }

  // ---- edits ---------------------------------------------------------------------------------------------------------------------------------------

  function edit(fn) {
    const ns = current();
    if (!ns) return;
    const next = copy(ns);
    fn(next);
    setState(next);
  }

  function onChange(ev) {
    const t = ev.target, lib = N();
    if (!lib) return;
    if (t.dataset.nzview) { view = t.value; const cv = host.querySelector('#nzPreview'), ns = current(); if (cv && ns) drawPreview(cv, view, ns, WS().get()); return; }
    if (t.dataset.nzmode) { edit(n => { n.mode = t.value === 'over' ? 'over' : 'world'; }); return; }
    if (t.dataset.nzglobal) { const v = parseFloat(t.value); if (Number.isFinite(v) && v > 0) edit(n => { n.stack.GlobalScale = v; }); else render(); return; }
    if (t.dataset.nzpart) {
      const [li, part] = t.dataset.nzpart.split('|');
      edit(n => {
        const l = n.stack.NoiseLayers[+li];
        if (!l) return;
        if (!t.checked) { l[part] = null; if (part === 'maskSettings') l.maskWarpSettings = null; return; }
        l[part] = part === 'maskSettings' ? lib.defaultMask() : lib.defaultWarp();
      });
      return;
    }
    if (t.dataset.nz) {
      const [li, part, name] = t.dataset.nz.split('|');
      const d = lib.FIELDS.find(x => x.name === name);
      if (!d) return;
      let v;
      if (d.kind === 'b') v = !!t.checked;
      else if (d.kind === 'e') v = t.value;
      else { v = Number(t.value); if (!Number.isFinite(v)) { render(); return; } if (d.kind === 'i') v = Math.trunc(v); }
      edit(n => { const s = n.stack.NoiseLayers[+li] && n.stack.NoiseLayers[+li][part]; if (s) s[name] = v; n.preset = null; });
    }
  }

  function onClick(ev) {
    const t = ev.target.closest ? ev.target.closest('button') : null;
    if (!t || !host.contains(t)) return;
    const lib = N();
    if (t.dataset.nzpreset) {
      const ns = current();
      if (ns && !ns.preset && !(root.confirm ? root.confirm(`Replace this project's noise stack with Better Continents' ${t.dataset.nzpreset} preset?`) : true)) return;
      applyPreset(t.dataset.nzpreset);
      if (root.showToast) root.showToast(`🌍 Better Continents preset "${t.dataset.nzpreset}": the whole world from its noise at your seed`);
      return;
    }
    if (t.dataset.nzset) {
      const [li, part, which] = t.dataset.nzset.split('|');
      edit(n => { const l = n.stack.NoiseLayers[+li]; if (l) l[part] = which === 'ridged' ? lib.ridgedSettings() : which === 'mask25' ? lib.defaultMask() : lib.defaultSettings(); n.preset = null; });
      return;
    }
    if (t.dataset.nzlayer) {
      const [li, act] = t.dataset.nzlayer.split('|'), i = +li;
      if (act === 'open') { if (openLayers.has(i)) openLayers.delete(i); else openLayers.add(i); render(); return; }
      edit(n => {
        const L = n.stack.NoiseLayers;
        if (act === 'delete') { L.splice(i, 1); openLayers.delete(i); }
        else if (act === 'up' && i > 0) { [L[i - 1], L[i]] = [L[i], L[i - 1]]; }
        else if (act === 'down' && i < L.length - 1) { [L[i + 1], L[i]] = [L[i], L[i + 1]]; }
        n.preset = null;
      });
      if (current() && !current().stack.NoiseLayers.length) setState(null);
      return;
    }
    const act = t.dataset.nzact;
    if (act === 'new-world' || act === 'new-over') {
      const stack = lib.emptyStack(), layer = lib.newLayer();
      if (act === 'new-over') { layer.noiseSettings.BlendMode = 'LinearDodge'; layer.noiseSettings.UseRange = true; layer.noiseSettings.RangeStart = -0.1; layer.noiseSettings.RangeEnd = 0.1; }
      else layer.noiseSettings.RangeEnd = 0.75;
      stack.NoiseLayers.push(layer);
      openLayers = new Set([0]);
      setState({ stack, mode: act === 'new-over' ? 'over' : 'world', preset: null });
    } else if (act === 'add') {
      edit(n => { n.stack.NoiseLayers.push(lib.newLayer()); openLayers.add(n.stack.NoiseLayers.length - 1); n.preset = null; });
    } else if (act === 'clear') {
      if (!(root.confirm ? root.confirm('Remove the noise stack from this project? (noisestack.json is no longer written)') : true)) return;
      setState(null);
    } else if (act === 'download') {
      const ns = current();
      if (ns && root.GameExport) root.GameExport.download(lib.FILE, new TextEncoder().encode(lib.toJson(ns.stack)), 'application/json');
    } else if (act === 'load') {
      const inp = root.document.createElement('input');
      inp.type = 'file'; inp.accept = '.json,application/json';
      inp.onchange = async () => {
        const f = inp.files && inp.files[0];
        if (!f) return;
        const r = lib.parse(await f.text());
        if (r.error) { if (root.showToast) root.showToast('⚠️ ' + r.error); return; }
        const ns = current();
        setState({ stack: r.stack, mode: ns ? ns.mode : 'world', preset: null });
        if (r.notes.length && root.showToast) root.showToast(`noisestack.json: ${r.notes.length} note(s): ${r.notes.slice(0, 3).join('; ')}`);
      };
      inp.click();
    }
  }

  return { mount, render, normalizeState, stateFromFile, applyPreset, presetCfg, current, PRESET_ORDER };
});
