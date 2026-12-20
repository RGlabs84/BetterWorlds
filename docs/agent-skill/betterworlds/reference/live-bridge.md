# Live Bridge

The Live Bridge is a small HTTP/JSON server inside the running game (`modules/BetterWorlds.Director/Core/LiveBridgeServer.cs`). The Studio's 3D page and "Apply live" panel
use it to teleport the player, read the game's state and push module JSON files into a loaded world without restarting. It is **off by default**, listens on the loopback
address only and needs a per-launch token. Read this file when you set it up, call it from a script, or debug a refused request. How a pushed file then moves through
design mode is in `worlds-and-multiplayer.md`; the Studio side (pages, launcher, Send to Game) is in `studio.md`.

> **Not yet tested in game:** the server and the Studio client were exercised offline (real server code against a headless browser and the real launcher); no request
> has been served by a running Valheim.

## Setup

1. In `BepInEx/config/com.wubarrk.betterworlds.cfg` set:

```ini
[LiveBridge]
Enabled = true
Port = 28989
```

   `Port` is a TCP port on 127.0.0.1; a value outside 1024-65535 falls back to 28989. **The Studio's client always uses 28989** (a constant in `tools/live-bridge/live_bridge.js`), so keep the default unless you call the API yourself.
2. Restart the game. The log shows `[LiveBridge] Active on http://127.0.0.1:28989/ . Token is in config/BetterWorlds/live_bridge_token.txt and in the F7 Utilities tab.` With the key off it shows
   `[LiveBridge] Disabled (BepInEx config [LiveBridge] Enabled = false). The web studio cannot connect to the game.` If the port is taken: `[LiveBridge] Could not start on port 28989: <reason>`.
3. Read the token: `BepInEx/config/BetterWorlds/live_bridge_token.txt` (one line, 32 hex characters) or F7 Studio > Utilities & Layers > "Live Bridge (web studio connection)"
   (`Running on http://127.0.0.1:<port>/  (this machine only)`, `Token: <token>`, button **Copy**). The token is new on every game start. If enabled but not running the panel says
   `Enabled but not running (port in use?). See the BepInEx log.`; if off: `OFF. Set [LiveBridge] Enabled = true in BepInEx/config (com.wubarrk.betterworlds.cfg) and restart to use it.`

The bridge runs on whatever game instance has the key on (single player, host, remote client, dedicated server). `sync_all` and `sync_chunk` are refused with `not_authorized` for a player who is not host/admin; `status` and `teleport` are not.

## Rules for every request

| Rule | Detail |
|---|---|
| address | `http://127.0.0.1:<port>/` or `http://localhost:<port>/`; any other `Host` header gets `400 bad_host` (DNS-rebinding guard) |
| token | header `X-BetterWorlds-Token: <token>` on every request except the `OPTIONS` preflight; constant-time comparison; missing or wrong = `401 unauthorized` |
| origin | a request with an `Origin` header must be `null`, `file://`, `http://localhost[:port]` or `http://127.0.0.1[:port]` (case-insensitive); anything else = `403 origin_not_allowed`. Requests with no `Origin` (curl, scripts) skip this check |
| CORS | for an accepted origin the response carries `Access-Control-Allow-Origin: <that origin>` and `Vary: Origin`. `OPTIONS` answers `204` with `Access-Control-Allow-Headers: Content-Type, X-BetterWorlds-Token`, `Access-Control-Allow-Methods: GET, POST, OPTIONS`, `Access-Control-Allow-Private-Network: true`, `Access-Control-Max-Age: 600` |
| methods | mutating routes are **POST only**; a wrong method = `405 method_not_allowed` with an `Allow` header |
| body | a JSON **object**, at most **4 MiB** (`413 body_too_large`; an oversized body is read and discarded up to 32 MiB so the client gets the 413), read within 10 s (`408 request_timeout`), no NaN/Infinity (`400 non_finite_number`), present (`400 body_required`), valid JSON (`400 bad_json`) |
| paths | matched case-insensitively, trailing slash and query string ignored; unknown = `404 not_found` |
| concurrency | at most 8 requests at once (`503 busy`) |
| main thread | Unity is never touched from the request thread. Work runs on the game's main thread; if it does not start within 5 s the reply is `504 main_thread_timeout` and the work is cancelled; a call that already started may take up to 30 s |

All replies are `application/json; charset=utf-8`, e.g. `{"ok":false,"error":"unauthorized"}`.

## Endpoints

### `GET /api/status`

No body. Refreshed from the main thread about every 0.2 s.

```json
{
  "ok": true,
  "version": "0.11.2",
  "inWorld": true,
  "worldName": "Nordheim",
  "biome": "Meadows",
  "worldgenLocked": false,
  "remote": false,
  "playerX": 123.4,
  "playerY": 45.6,
  "playerZ": -78.9
}
```

`playerX/Y/Z` are `null` (and `biome` is `""`) when no player exists (menu, loading). They are rounded to 0.1 m; Y is **game Y (sea level = 30)**. `worldgenLocked` is
`WorldConfigStore.WorldgenLocked`: false when design mode is on and this player may edit (or live edits are unlocked). `remote` is true on a client of somebody else's server.

### `GET /api/bake`

The state of the world's baked layer, read only, for the Studio: `{ "ok": true, "hasLayer": false, ...}` and, with BetterBakes and a layer, the members of `BakedLayerInfo` in camel case: `hasLayer`, `revision`, `records`, `zones`, `producer`, `bytes`,
`id` (SHA-256 of the layer), `sources` (records by source; `"0"` is the compiler's file), `problem` (why the world runs without a layer although a file is there), `disabled` (why the plugin is off on this game build), `zonesOutsideWorld`.
Without the plugin or without a layer `hasLayer` is false. There is no upload route (a layer can be 256 MB and the bridge takes 4 MiB). `405` for any method but GET.

### `POST /api/teleport`

```json
{ "x": 1200.0, "z": -300.0, "y": 75.0 }
```

`x`, `z` required (finite numbers, absolute value at most 102500 m, so the far edge of the largest world (100000 m radius + 2000 m edge) is reachable); `y` optional (game Y, between -500 and 6000). If `y` is omitted the game uses the ground height at (x, z) plus 2.5 m. Success:

```json
{ "ok": true, "x": 1200.0, "y": 75.0, "z": -300.0 }
```

| Status | `error` | Meaning |
|---|---|---|
| 400 | `x_and_z_required` | `x` or `z` missing or not a finite number (a value above 1e9 counts as not finite) |
| 400 | `y_invalid` | `y` present but not a number |
| 400 | `outside_world` | x or z beyond 102500 m in either direction, or y outside -500..6000 (the check is the same in every world; a small world is not checked against its own radius) |
| 409 | `no_player` | no local player (menu or still loading) |
| 422 | `teleport_refused` | Valheim declined (a teleport is already running, or less than about 2 s since the last); body also has `x`, `y`, `z` and `"ok": false` |
| 504 | `main_thread_timeout` | |

### `POST /api/sync_all`

Writes whitelisted JSON files through the config store into the running world and tells the modules.

```json
{ "files": { "mountains.json": { }, "lakes.json": { }, "world_layers.json": { "Layers": [ ] } } }
```

Whitelist (`AllowedJsonFiles`): `lands.json`, `mountains.json`, `lakes.json`, `oceans.json`, `weather.json`, `routes.json`, `towns.json`, `better_locations_config.json`,
`vegetation.json`, `better_spawns_config.json`, `altbiomes.json`, `rivers.json`, `roads.json`, `world_layers.json`. Each value must be a JSON **object**. `rivers.json`, `roads.json` and `altbiomes.json` are worldgen files, so they need design mode
(`worldgen_locked` otherwise). `world.json` is never accepted: a world's size is frozen when the world is created. **PNG and `.cfg` files cannot be sent** (`heightmap.png`, `heightmap-fine.png`,
`biomemap.png`, `altbiomemap.png`, `forestmap.png`, `heatmap.png`, `terrain_delta.png`, `heightmap.cfg`), nor can `altbiomemap.txt`, `clearmask.clear`, `placements.bcp`, `oceans_worldgen.json`, `betterdungeons.json`, or 0.11.2's `coldmap.png`, `lavamap.png`, `roughmap.png`, Better Continents' maps and legends, `biomemap_names.json`, `noisestack.json` and `maps_worldgen.json`; the game reads maps from the world folder, and a bake layer
(up to 256 MiB) goes in through the launcher and `bw_bake load`. The Studio's own bundle never carries `world.json`.

Response (HTTP 200 when nothing was locked):

```json
{ "ok": true, "applied": ["mountains.json"], "rejected": [ { "file": "x.json", "reason": "not_whitelisted" } ] }
```

| Where | Status | JSON | Meaning |
|---|---|---|---|
| body | 400 | `{"ok":false,"error":"files_object_required"}` | no `files` object |
| whole request | 403 | `{"ok":false,"error":"not_authorized","applied":[],"rejected":[{"file":"...","reason":"not_authorized"}]}` | this player may not edit the world (not host/admin) |
| any worldgen file refused | 409 | `{"ok":false,"error":"worldgen_locked","applied":[...],"rejected":[...]}` | design mode is off (and no unlock); **other files in the same request are still applied** |

Per-file `reason` values: `world_size_fixed` (for `world.json`, with `message` set to `a world's size is fixed when it is created; world.json only goes into the templates`), `not_whitelisted`, `not_a_json_object`, `needs_loaded_world` (`world_layers.json` at the menu), `worldgen_locked`, `write_failed`, `not_authorized`.
Note `ok` stays `true` when only non-lock reasons were rejected: always read `rejected`.

What a successful file does: it is written to the world folder (atomic, `.bak` kept; at the menu to the global templates), `world_layers.json` is reloaded as **drafts**
(never baked), the modules get their file-changed call, and if any applied file is a **worldgen** file:

- design mode on and you can edit: `DesignMode.NotifyWorldgenChanged("Live Bridge", files, null)`. The edit counts as **whole-world**, so the pipeline pushes the files to
  connected players, rebuilds biomes and terrain everywhere and then **offers** the zone regeneration (default: rebuild terrain only). See `worlds-and-multiplayer.md`.
- otherwise (an explicit live-edit unlock): all loaded terrain is rebuilt.

On a remote admin's client the write is staged and uploaded to the server like any admin edit.

### `POST /api/sync_chunk`

Queues a terrain rebuild of the 3 x 3 zones around a zone (zone = round(world / 64 m)).

```json
{ "zoneX": 12, "zoneZ": -5 }
```

Success: `{ "ok": true, "zoneX": 12, "zoneZ": -5, "queued": 7 }` (`queued` = loaded heightmaps queued). Errors: `400 zoneX_zoneZ_required` (missing, not finite, or beyond 2000 zones),
`403 not_authorized`, `409 worldgen_locked`.

## Error codes

| Status | `error` | Cause |
|---|---|---|
| 400 | `bad_host` | Host header is not 127.0.0.1 or localhost |
| 400 | `body_required`, `bad_json`, `non_finite_number` | body problems |
| 400 | `x_and_z_required`, `y_invalid`, `outside_world`, `files_object_required`, `zoneX_zoneZ_required` | endpoint-specific |
| 401 | `unauthorized` | missing or stale token (it changes every game start) |
| 403 | `origin_not_allowed` | page served from a non-local origin |
| 403 | `not_authorized` | the player is not host/admin |
| 404 | `not_found` | unknown path |
| 405 | `method_not_allowed` | wrong method (see the `Allow` header) |
| 408 | `request_timeout` | body not received within 10 s |
| 409 | `no_player`, `worldgen_locked` | see above |
| 413 | `body_too_large` | body over 4 MiB |
| 422 | `teleport_refused` | see above |
| 500 | `internal_error` | exception in the game (see `LogOutput.log`, `[LiveBridge] ...`) |
| 503 | `busy` | more than 8 requests in flight |
| 504 | `main_thread_timeout` | the main thread did not run the request in time |

## The 3D page client

`tools/world-preview-3d.html` uses `tools/live-bridge/live_bridge.js` (keep the `live-bridge/` folder next to the pages). Section **1. Valheim Live Unity Bridge** of the page:

| Control | Behaviour |
|---|---|
| status badge | `Offline`, `Token needed`, `Origin refused`, `Connected (menu)`, `Valheim Live` |
| token box | password field, placeholder `paste the token from the game`, button **Connect**; an empty box forgets the saved token. Stored in the browser's `localStorage` key `bw_live_token` (per browser origin) |
| **Teleport In-Game** | sends the point under the cursor as `x`, `z`, plus `y` only when a heightmap raster is loaded; the button waits 2.5 s after a success |
| **Send Files In-Game** | sends the project's module JSON through `/api/sync_all`; PNGs are never sent |
| **Follow the in-game player** | follows the player position reported by `/api/status` |

The client polls `/api/status` every 2.5 s while connected, backs off up to 15 s when the game is unreachable, pauses while the browser tab is hidden, and only the 3D page polls.
Client states: `offline`, `connected`, `unauthorized` (401 or no token), `forbidden` (403), `error`. Every call resolves to `{ ok, status, error, message, data }` and never throws. It refuses a
payload over 4 MiB before sending (`Payload is <n> MiB, over the 4 MiB limit ...`). The "Apply live?" panel after a Send to Game is offered only when a token is saved, `/api/status`
answers, `inWorld` is true and the running world's name matches the chosen world.

Messages the client shows for the codes above (verbatim): `Paste the Live Bridge token first (F7 > Utilities in game, or live_bridge_token.txt).`;
`Cannot reach the game. Is Valheim running with [LiveBridge] Enabled = true?`; `The game did not answer in time.`;
`Wrong or missing token. Copy the current token from the game (it changes every launch).`;
`The game refused this page's origin. Open the studio from file:// or http://localhost.`;
`The game only lets the host or an admin change the world (you are a regular player on this server).`;
`The game does not know this endpoint. Is something else using port 28989, or is it BetterWorlds 1.1.0 or earlier, which may not have this endpoint?`;
`There is no player in a world right now (main menu or still loading). Load into a world first.`;
`World generation is locked while a world is loaded. Unlock live worldgen edits in the game (Utilities tab) or apply the files in the main menu.`
(this text predates design mode: in a design-mode world the cause is that design mode is off; use **Resume design**);
`Valheim refused the teleport: another teleport is still running, or the last one was less than 2 seconds ago. Wait a moment and try again.`;
`The payload is larger than the 4 MiB limit.`; `The game hit an internal error handling the request (see its BepInEx log).`;
`The game is busy with other bridge requests. Try again in a moment.`;
`The game did not run the request on its main thread in time (it may be paused or loading). Try again.`

## Verification

```bash
TOKEN=$(tr -d '\r\n' < "BepInEx/config/BetterWorlds/live_bridge_token.txt")
curl -s -H "X-BetterWorlds-Token: $TOKEN" http://127.0.0.1:28989/api/status
```

Expected: `{"ok":true,"version":"0.11.2",...}` (the Director's version). Without the header: `{"ok":false,"error":"unauthorized"}` (HTTP 401). A wrong method on a mutating route: HTTP 405. From a page on another host:
the browser reports a network error and the game answers 403 `origin_not_allowed` without CORS headers (the Studio client adds the hint about `file://`, `localhost` and `127.0.0.1`).

## Gotchas

- The token changes at every game start; a saved token in the Studio goes stale (`401`).
- Only JSON module files travel over the bridge. Maps must be in the world folder (the launcher's Send to Game, or a module/brush in game).
- A `409 worldgen_locked` still applies the non-worldgen files of the same request.
- `sync_all` into a design-mode world is a whole-world edit: expect a long rebuild on a large loaded area and a regeneration offer afterwards.
- If a protected-zone card is open in the game, later edits (including bridge pushes) wait behind it.
- The bridge is for one machine: it is not a remote API; do not forward the port.

## Playbooks

### Push a design into a running design-mode world

1. In the game: a world loaded, F7 > Utilities & Layers > **Design mode** says `ON`, you are host/admin. In the config: `[LiveBridge] Enabled = true`; restart if you just changed it.
2. Check the state (Verification above): `inWorld` true, `worldgenLocked` false.
3. Send JSON objects only, whitelisted names only:

```bash
curl -s -X POST -H "X-BetterWorlds-Token: $TOKEN" -H "Content-Type: application/json" \
  --data @files.json http://127.0.0.1:28989/api/sync_all
```

   where `files.json` is `{"files": {"mountains.json": { ... }}}` (the schema of each file is in its module reference).
4. Read the reply: every file in `applied`; check `rejected` and `error`.
5. Watch F7 > Utilities & Layers > Design mode > `Last result`: `rebuilding the biome grid...`, `rebuilding terrain (N chunk(s))...`, then the card **The terrain was rebuilt...**: choose
   **Rebuild terrain only (done)**, **Regenerate loaded zones only** or **Regenerate the whole world**.
6. Verify `worlds/<key>/<file>` has the new content (and a `.bak`), and `Last result` is not `FAILED: ...`. Connected players receive the files and rebuild.
7. Pitfalls: stale token; design mode off (409); PNG or `oceans_worldgen.json` in the request (rejected `not_whitelisted`); a card waiting for an answer.

### Teleport to check an edit

1. `GET /api/status` to read `playerX/Z`.
2. `POST /api/teleport` with `{"x": ..., "z": ...}` (omit `y`; the game puts you 2.5 m above ground). Wait 2.5 s before a second teleport.
3. Verify with `/api/status`: `playerX`, `playerZ` match; a 422 means retry later.

### Script a health check for a server

1. Enable the bridge on the machine that runs the game; read the token from the file each run (it changes).
2. Poll `/api/status` every few seconds; alert on `inWorld:false`, `worldgenLocked` changing, or HTTP errors.
3. Pitfall: never expose the port off the machine; the token is the only credential.
