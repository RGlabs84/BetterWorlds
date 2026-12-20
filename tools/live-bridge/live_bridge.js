/**
 * BetterWorlds Live Bridge client (talks to BetterWorlds.Director's embedded HTTP server, default port 28989).
 *
 * Protocol (see the Director's LiveBridgeServer):
 *   - Off by default in the game ([LiveBridge] Enabled = false). The player enables it, then copies the per-launch token
 *     (GlobalDir/live_bridge_token.txt, also shown in the F7 Utilities tab) into this client (LiveBridge.setToken).
 *   - Every request carries the header  X-BetterWorlds-Token: <token>.
 *   - GET  /api/status      -> { ok, version, inWorld, worldName, playerX, playerY, playerZ, biome }   (Y is ABSOLUTE game Y, sea = 30)
 *   - POST /api/teleport    { x, z, y? }  y absolute; omitted = the game picks terrain height + 2.5
 *   - POST /api/sync_all    { files: { "<canonical file name>": <json object>, ... } }    (JSON module files only)
 *   - POST /api/sync_chunk  { zoneX, zoneZ }
 *   Errors: 400 bad numbers, 401 wrong/missing token, 403 origin not allowed (error "origin_not_allowed") or not the host/admin ("not_authorized"),
 *   405 wrong method, 409 { error: "worldgen_locked", applied, rejected } (worldgen files are frozen while a world is loaded unless unlocked in
 *   game) or { error: "no_player" } (teleport with no player in a world), 413 body over 4 MiB, 422 { error: "teleport_refused" } (Valheim declined the
 *   teleport: one already running, or less than 2 s since the last), 500/503/504 game-side trouble (internal_error / busy / main_thread_timeout).
 *
 * DATUM: the studio uses elevation above sea (sea = 0); the game uses absolute Y (sea = 30). The *Studio helpers convert.
 *
 * Every call resolves to { ok, status, error, message, data } and never throws.
 */
(function (global) {
  'use strict';

  const BRIDGE_PORT = 28989;
  const BRIDGE_URL = `http://127.0.0.1:${BRIDGE_PORT}`;
  const TOKEN_KEY = 'bw_live_token';
  const SEA_Y = 30;
  const MAX_BODY = 4 * 1024 * 1024;

  let state = 'offline';          // 'offline' | 'connected' | 'unauthorized' | 'forbidden' | 'error'
  let lastStatus = null;
  let lastResult = null;
  let pollTimer = null;
  let pollBase = 2500;
  let failures = 0;
  let inFlight = false;
  const listeners = [];

  function readToken() {
    try { return (global.localStorage && global.localStorage.getItem(TOKEN_KEY)) || ''; } catch (e) { return ''; }
  }

  function describe(res) {
    if (!res) return '';
    if (res.ok) return 'OK';
    const err = res.error || '';
    switch (res.status) {
      case 0: return err === 'timeout' ? 'The game did not answer in time.' :
        (err === 'no_token' ? 'Paste the Live Bridge token first (F7 > Utilities in game, or live_bridge_token.txt).' :
          (err === 'payload_too_large_client' || err === 'bad_coordinates' || err === 'no_files' ? (res.message || err) :
            'Cannot reach the game. Is Valheim running with [LiveBridge] Enabled = true?'));
      case 400: return err === 'outside_world' ? 'That position is outside the world.' :
        (err === 'non_finite_number' ? 'The game rejected the request: a number was not finite (NaN or Infinity).' :
          'The game rejected the request (invalid or non-finite numbers).');
      case 401: return 'Wrong or missing token. Copy the current token from the game (it changes every launch).';
      case 403: return err === 'not_authorized' ? 'The game only lets the host or an admin change the world (you are a regular player on this server).' :
        'The game refused this page\'s origin. Open the studio from file:// or http://localhost.';
      case 404: return 'The game does not know this endpoint. Is something else using port ' + BRIDGE_PORT + ', or is it BetterWorlds 1.1.0 or earlier, which may not have this endpoint?';
      case 405: return 'Wrong HTTP method for this endpoint.';
      case 408: return 'The game timed out reading the request.';
      case 409: return err === 'no_player' ? 'There is no player in a world right now (main menu or still loading). Load into a world first.' :
        'World generation is locked while a world is loaded. Unlock live worldgen edits in the game (Utilities tab) or apply the files in the main menu.';
      case 413: return 'The payload is larger than the 4 MiB limit.';
      case 422: return err === 'teleport_refused' ? 'Valheim refused the teleport: another teleport is still running, or the last one was less than 2 seconds ago. Wait a moment and try again.' :
        'The game could not carry out the request (' + (err || 'refused') + ').';
      case 500: return 'The game hit an internal error handling the request (see its BepInEx log).';
      case 503: return 'The game is busy with other bridge requests. Try again in a moment.';
      case 504: return 'The game did not run the request on its main thread in time (it may be paused or loading). Try again.';
      default: return `The game returned HTTP ${res.status}${err ? ' (' + err + ')' : ''}.`;
    }
  }

  /** The page origin when it is an http(s) origin the game refuses (anything but localhost / 127.0.0.1), else null. */
  function foreignOrigin() {
    try {
      const l = global.location;
      if (!l || !/^https?:$/.test(l.protocol)) return null;
      return (l.hostname === 'localhost' || l.hostname === '127.0.0.1') ? null : l.origin;
    } catch (e) { return null; }
  }

  /** UTF-8 size: the game caps the body in bytes, and non-ASCII names make that larger than the string length. */
  function byteLength(str) {
    try { return new TextEncoder().encode(str).length; } catch (e) { return str.length * 3; }
  }

  async function request(method, path, body, timeoutMs) {
    const token = readToken();
    if (!token) return { ok: false, status: 0, error: 'no_token', message: describe({ status: 0, error: 'no_token' }), data: null };
    let payload;
    if (body !== undefined) {
      payload = JSON.stringify(body);
      const bytes = byteLength(payload);
      if (bytes > MAX_BODY) {
        const sizes = body && body.files ? Object.keys(body.files).map(k => [k, JSON.stringify(body.files[k]).length]).sort((a, b) => b[1] - a[1]).slice(0, 3).map(x => `${x[0]} ${(x[1] / 1024).toFixed(0)} KiB`).join(', ') : '';
        return { ok: false, status: 0, error: 'payload_too_large_client', message: `Payload is ${(bytes / 1048576).toFixed(1)} MiB, over the 4 MiB limit${sizes ? ' (largest: ' + sizes + ')' : ''}.`, data: null };
      }
    }
    const ctrl = typeof AbortController === 'function' ? new AbortController() : null;
    const timer = ctrl ? setTimeout(() => ctrl.abort(), timeoutMs || 5000) : null;
    try {
      const res = await fetch(BRIDGE_URL + path, {
        method,
        headers: Object.assign({ 'Accept': 'application/json', 'X-BetterWorlds-Token': token }, body !== undefined ? { 'Content-Type': 'application/json' } : {}),
        body: payload,
        signal: ctrl ? ctrl.signal : undefined
      });
      let data = null;
      try { data = await res.json(); } catch (e) { data = null; }
      const out = { ok: res.ok && !(data && data.ok === false), status: res.status, error: data && data.error ? String(data.error) : null, data };
      out.message = describe(out);
      return out;
    } catch (err) {
      const aborted = err && err.name === 'AbortError';
      const out = { ok: false, status: 0, error: aborted ? 'timeout' : 'network', data: null };
      out.message = describe(out);
      // A foreign origin gets a 403 WITHOUT CORS headers, which the browser reports as a plain network error: say so when it could be that.
      const foreign = !aborted && foreignOrigin();
      if (foreign) out.message += ` If the game IS running: it only accepts pages opened from file://, http://localhost or http://127.0.0.1, and this page is on ${foreign}.`;
      return out;
    } finally {
      if (timer) clearTimeout(timer);
    }
  }

  function setState(next, res) {
    const changed = next !== state;
    state = next;
    lastResult = res || null;
    const detail = { connected: next === 'connected', state: next, data: lastStatus, status: res ? res.status : 0, error: res ? res.error : null, message: res ? res.message : '' };
    listeners.forEach(fn => { try { fn(detail); } catch (e) { /* listener errors must not break polling */ } });
    if (typeof window !== 'undefined' && typeof CustomEvent === 'function') {
      window.dispatchEvent(new CustomEvent('betterworlds:live_status', { detail: Object.assign({ changed }, detail) }));
    }
  }

  const LiveBridge = {
    PORT: BRIDGE_PORT,
    URL: BRIDGE_URL,
    SEA_Y,

    // ---- token ------------------------------------------------------------------------------------------------------
    getToken: readToken,
    hasToken() { return !!readToken(); },
    setToken(t) {
      try { global.localStorage.setItem(TOKEN_KEY, String(t || '').trim()); } catch (e) { /* storage blocked */ }
      failures = 0;
      return this.checkStatus();
    },
    clearToken() { try { global.localStorage.removeItem(TOKEN_KEY); } catch (e) {} setState('offline', null); },

    // ---- state ------------------------------------------------------------------------------------------------------
    isConnected() { return state === 'connected'; },
    getState() { return state; },
    getStatus() { return lastStatus; },
    getLastResult() { return lastResult; },
    describe,

    addListener(fn) { if (typeof fn === 'function') listeners.push(fn); },
    removeListener(fn) { const i = listeners.indexOf(fn); if (i >= 0) listeners.splice(i, 1); },

    /** Status in STUDIO datum: playerY is metres above sea. */
    getStatusStudio() {
      if (!lastStatus) return null;
      const y = lastStatus.playerY;
      // playerX/Y/Z are null while there is no player (main menu, loading screen): never turn that into "-30 m"
      return Object.assign({}, lastStatus, { hasPlayer: y != null && Number.isFinite(Number(y)), playerYStudio: y != null && Number.isFinite(Number(y)) ? Number(y) - SEA_Y : null });
    },

    // ---- calls ------------------------------------------------------------------------------------------------------
    async checkStatus() {
      if (inFlight) return lastResult;
      inFlight = true;
      try {
        const res = await request('GET', '/api/status', undefined, 2500);
        if (res.ok && res.data) {
          lastStatus = res.data;
          failures = 0;
          setState('connected', res);
        } else if (res.status === 401) {
          lastStatus = null;
          setState('unauthorized', res);
        } else if (res.status === 403) {
          lastStatus = null;
          setState('forbidden', res);
        } else if (res.status === 0 && res.error === 'no_token') {
          lastStatus = null;
          setState('unauthorized', res);
        } else if (res.status === 0) {
          lastStatus = null;
          failures++;
          setState('offline', res);
        } else {
          lastStatus = null;
          setState('error', res);
        }
        return res;
      } finally {
        inFlight = false;
      }
    },

    /**
     * Teleport the player. opts: { x, z, yStudio?, yAbs? }  (yStudio = metres above sea; yAbs = game Y). Neither = the game picks a safe height.
     */
    async teleport(opts) {
      const x = Number(opts && opts.x), z = Number(opts && opts.z);
      if (!Number.isFinite(x) || !Number.isFinite(z)) return { ok: false, status: 0, error: 'bad_coordinates', message: 'x and z must be finite numbers.', data: null };
      const body = { x: Math.round(x), z: Math.round(z) };
      let y = null;
      if (opts && opts.yAbs != null) y = Number(opts.yAbs);
      else if (opts && opts.yStudio != null) y = Number(opts.yStudio) + SEA_Y;
      if (y !== null) {
        if (!Number.isFinite(y)) return { ok: false, status: 0, error: 'bad_coordinates', message: 'y must be a finite number.', data: null };
        body.y = Math.round(y);
      }
      return request('POST', '/api/teleport', body, 8000);
    },

    /** Push module JSON files. files: { "<canonical name>": <json object> } — usually GameExport.bundle(...).files. */
    async syncAll(files) {
      if (!files || typeof files !== 'object') {
        try {
          if (global.GameExport && global.ProjectStore && global.WorldState) files = global.GameExport.bundle(global.ProjectStore.get(), global.WorldState.get()).files;
        } catch (e) { /* fall through */ }
      }
      if (!files || typeof files !== 'object' || Array.isArray(files)) {
        return { ok: false, status: 0, error: 'no_files', message: 'Nothing to send: pass { "<file name>": <json> }.', data: null };
      }
      const res = await request('POST', '/api/sync_all', { files }, 20000);
      res.applied = res.data && Array.isArray(res.data.applied) ? res.data.applied : [];
      res.rejected = res.data && res.data.rejected ? res.data.rejected : [];
      return res;
    },

    async syncChunk(zoneX, zoneZ) {
      if (!Number.isFinite(Number(zoneX)) || !Number.isFinite(Number(zoneZ))) {
        return { ok: false, status: 0, error: 'bad_coordinates', message: 'zoneX and zoneZ must be finite numbers.', data: null };
      }
      return request('POST', '/api/sync_chunk', { zoneX: Math.round(zoneX), zoneZ: Math.round(zoneZ) }, 20000);
    },

    /** One-line human summary of a sync_all result: what was applied and, per rejected file, why. */
    summarizeSync(res) {
      if (!res) return '';
      const applied = res.applied || [];
      const rej = Array.isArray(res.rejected) ? res.rejected : Object.keys(res.rejected || {}).map(k => ({ file: k, reason: res.rejected[k] }));
      const rejText = rej.length ? rej.map(r => (r && typeof r === 'object') ? `${r.file}${r.reason ? ' (' + String(r.reason).replace(/_/g, ' ') + ')' : ''}` : String(r)).join(', ') : '';
      const appliedText = applied.length ? `Applied ${applied.length} file(s): ${applied.join(', ')}.` : 'Applied no files.';
      if (res.ok) return appliedText + (rejText ? ` Rejected: ${rejText}.` : '');
      if (res.status === 409 && res.error === 'worldgen_locked') return `${res.message} ${appliedText}${rejText ? ' Not applied: ' + rejText + '.' : ''}`;
      if (applied.length || rejText) return `${res.message || 'Sync failed.'} ${appliedText}${rejText ? ' Rejected: ' + rejText + '.' : ''}`;
      return res.message || 'Sync failed.';
    },

    // ---- polling ------------------------------------------------------------------------------------------------------
    /** Polls /api/status. Backs off while the game is unreachable and pauses while the tab is hidden. */
    startPolling(intervalMs = 2500) {
      pollBase = intervalMs;
      this.stopPolling();
      const tick = async () => {
        pollTimer = null;
        if (!(typeof document !== 'undefined' && document.hidden)) await this.checkStatus();
        const wait = state === 'connected' ? pollBase : Math.min(15000, pollBase * Math.pow(1.6, Math.min(failures, 6)));
        pollTimer = setTimeout(tick, wait);
      };
      tick();
    },

    stopPolling() {
      if (pollTimer) { clearTimeout(pollTimer); pollTimer = null; }
    }
  };

  if (typeof window !== 'undefined') {
    global.LiveBridge = LiveBridge;
    // Polling starts when a page asks for it (the 3D page does); merely loading this file makes no network request.
  }

  if (typeof module !== 'undefined' && module.exports) {
    module.exports = LiveBridge;
  }
})(typeof window !== 'undefined' ? window : this);
