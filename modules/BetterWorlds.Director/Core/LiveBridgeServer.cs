using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core
{
    /// <summary>
    /// Embedded HTTP / JSON bridge between the BetterWorlds web studio and a running Valheim (contract section 5).
    ///
    ///  * Off by default (BepInEx config [LiveBridge] Enabled = false). Loopback only.
    ///  * Every request except OPTIONS needs the per-launch token in the X-BetterWorlds-Token header (also written to
    ///    config/BetterWorlds/live_bridge_token.txt and shown in the F7 Utilities tab).
    ///  * CORS: only Origin "null" / "file://" (pages opened from disk), http://localhost[:port] and http://127.0.0.1[:port] are echoed back; other origins get 403.
    ///  * Mutating routes are POST only (405 otherwise), bodies are capped at 4 MiB (413), numbers must be finite (400).
    ///  * Unity is never touched from a request thread: status comes from a main-thread snapshot, everything else runs on the main thread.
    /// </summary>
    public static class LiveBridgeServer
    {
        public const int DefaultPort = 28989;
        public const string TokenHeader = "X-BetterWorlds-Token";
        public const string TokenFileName = "live_bridge_token.txt";
        private const int MaxBodyBytes = 4 * 1024 * 1024;
        private const long DrainLimitBytes = 32L * 1024 * 1024;
        private const float MaxCoordinate = 102500f;     // a world's total radius is at most 100000 + 2000 (world.json clamps), plus a little for what the sea pushes past the edge
        private const int MaxConcurrentRequests = 8;

        private static HttpListener? _listener;
        private static Thread? _listenerThread;
        private static volatile bool _isRunning;
        private static readonly System.Collections.Concurrent.ConcurrentQueue<Action> _mainThreadQueue = new();
        private static readonly SemaphoreSlim Gate = new(MaxConcurrentRequests, MaxConcurrentRequests);
        private static readonly Regex LocalOrigin = new(@"^http://(localhost|127\.0\.0\.1)(:\d{1,5})?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static bool _enabled;
        private static int _configuredPort = DefaultPort;
        private static string _token = "";
        private static Snapshot _snapshot = new();
        private static float _nextSnapshot;

        /// <summary>JSON files the bridge (and the studio bundle importer) may write; the canonical names of contract section 3.</summary>
        internal static readonly string[] AllowedJsonFiles =
        [
            "lands.json", "mountains.json", "lakes.json", "oceans.json", "weather.json", "routes.json", "towns.json",
            "better_locations_config.json", "vegetation.json", "better_spawns_config.json", "altbiomes.json", "rivers.json", "roads.json", "world_layers.json"
        ];

        public static bool IsRunning => _isRunning;
        public static bool IsEnabled => _enabled;
        public static int Port { get; private set; } = DefaultPort;

        /// <summary>This launch's token (empty until the bridge has been started).</summary>
        public static string Token => _token;

        // ------------------------------------------------------------------ lifecycle

        /// <summary>Applies the BepInEx config. Call before <see cref="Start"/>.</summary>
        public static void Configure(bool enabled, int port)
        {
            _enabled = enabled;
            _configuredPort = port is >= 1024 and <= 65535 ? port : DefaultPort;
        }

        public static void Start(int port = DefaultPort)
        {
            if (_isRunning) return;
            if (!_enabled)
            {
                BetterWorldsDirector.Log?.LogInfo("[LiveBridge] Disabled (BepInEx config [LiveBridge] Enabled = false). The web studio cannot connect to the game.");
                return;
            }
            Port = port == DefaultPort ? _configuredPort : port;

            try
            {
                _token = NewToken();
                WorldConfigStore.WriteGlobalText(TokenFileName, _token + Environment.NewLine);

                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
                _listener.Prefixes.Add($"http://localhost:{Port}/");
                _listener.Start();
                _isRunning = true;

                _listenerThread = new Thread(ListenLoop)
                {
                    IsBackground = true,
                    Name = "BetterWorlds.LiveBridgeServer"
                };
                _listenerThread.Start();

                BetterWorldsDirector.Log?.LogInfo($"[LiveBridge] Active on http://127.0.0.1:{Port}/ . Token is in config/BetterWorlds/{TokenFileName} and in the F7 Utilities tab.");
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[LiveBridge] Could not start on port {Port}: {ex.Message}");
                _isRunning = false;
                try { _listener?.Close(); } catch { }
                _listener = null;
            }
        }

        public static void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;

            try
            {
                _listener?.Stop();
                _listener?.Close();
            }
            catch { }

            _listener = null;
            _listenerThread = null;
            BetterWorldsDirector.Log?.LogInfo("[LiveBridge] Stopped.");
        }

        private static string NewToken()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder(32);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        public static void ProcessMainThreadQueue()
        {
            // bounded per frame so a burst of requests can't stall a frame
            int budget = 16;
            while (budget-- > 0 && _mainThreadQueue.TryDequeue(out var action))
            {
                try
                {
                    action?.Invoke();
                }
                catch (Exception ex)
                {
                    BetterWorldsDirector.Log?.LogError($"[LiveBridge] Error executing bridge action: {ex}");
                }
            }
        }

        // ------------------------------------------------------------------ main-thread snapshot (status never touches Unity off-thread)

        private sealed class Snapshot
        {
            public bool InWorld;
            public bool Remote;
            public bool Locked;
            public string WorldName = "";
            public bool HasPlayer;
            public float X, Y, Z;
            public string Biome = "";
        }

        /// <summary>Main thread, once per frame.</summary>
        internal static void UpdateSnapshot()
        {
            if (!_isRunning || Time.unscaledTime < _nextSnapshot) return;
            _nextSnapshot = Time.unscaledTime + 0.2f;

            var s = new Snapshot
            {
                InWorld = WorldConfigStore.InWorld,
                Remote = WorldConfigStore.IsRemoteClient,
                Locked = WorldConfigStore.WorldgenLocked
            };
            try
            {
                WorldGenerator? wg = WorldGenerator.instance;
                s.WorldName = wg?.m_world?.m_name ?? "";
                Player? p = Player.m_localPlayer;
                if (p != null)
                {
                    Vector3 pos = p.transform.position;
                    s.HasPlayer = true;
                    s.X = pos.x; s.Y = pos.y; s.Z = pos.z;
                    s.Biome = p.GetCurrentBiome().ToString();
                }
            }
            catch { /* keep partial snapshot */ }
            Volatile.Write(ref _snapshot, s);
        }

        // ------------------------------------------------------------------ listener

        private static void ListenLoop()
        {
            while (_isRunning && _listener != null && _listener.IsListening)
            {
                try
                {
                    var context = _listener.GetContext();
                    if (!Gate.Wait(0))
                    {
                        Reply(context.Response, 503, Error("busy"));
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { HandleRequest(context); }
                        finally { Gate.Release(); }
                    });
                }
                catch (HttpListenerException)
                {
                    break;      // listener closed
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!_isRunning) break;
                    BetterWorldsDirector.Log?.LogWarning($"[LiveBridge] Listener error: {ex.Message}");
                    Thread.Sleep(50);
                }
            }
        }

        private static void HandleRequest(HttpListenerContext context)
        {
            var req = context.Request;
            var res = context.Response;
            try
            {
                string host = req.Url?.Host ?? "";
                if (!host.Equals("127.0.0.1", StringComparison.Ordinal) && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                {
                    Reply(res, 400, Error("bad_host"));      // DNS-rebinding guard
                    return;
                }
                string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
                string? origin = req.Headers["Origin"];
                bool hasOrigin = !string.IsNullOrEmpty(origin);
                bool originOk = !hasOrigin || origin == "null" || origin == "file://" || LocalOrigin.IsMatch(origin!);

                if (!originOk)
                {
                    Reply(res, 403, Error("origin_not_allowed"));
                    return;
                }
                if (hasOrigin)
                {
                    res.Headers["Access-Control-Allow-Origin"] = origin;
                    res.Headers["Vary"] = "Origin";
                }

                if (req.HttpMethod == "OPTIONS")
                {
                    res.Headers["Access-Control-Allow-Headers"] = "Content-Type, " + TokenHeader;
                    res.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
                    res.Headers["Access-Control-Allow-Private-Network"] = "true";
                    res.Headers["Access-Control-Max-Age"] = "600";
                    Reply(res, 204, null);
                    return;
                }

                if (!TokenOk(req.Headers[TokenHeader]))
                {
                    Reply(res, 401, Error("unauthorized"));
                    return;
                }

                switch (path)
                {
                    case "/api/status":
                        if (req.HttpMethod != "GET") { Method(res, "GET"); return; }
                        HandleStatus(res);
                        break;
                    case "/api/bake":
                        if (req.HttpMethod != "GET") { Method(res, "GET"); return; }
                        HandleBake(res);
                        break;
                    case "/api/teleport":
                        if (req.HttpMethod != "POST") { Method(res, "POST"); return; }
                        HandleTeleport(req, res);
                        break;
                    case "/api/sync_all":
                        if (req.HttpMethod != "POST") { Method(res, "POST"); return; }
                        HandleSyncAll(req, res);
                        break;
                    case "/api/sync_chunk":
                        if (req.HttpMethod != "POST") { Method(res, "POST"); return; }
                        HandleSyncChunk(req, res);
                        break;
                    default:
                        Reply(res, 404, Error("not_found"));
                        break;
                }
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogError($"[LiveBridge] Request error: {ex}");
                try { Reply(res, 500, Error("internal_error")); } catch { }
            }
        }

        private static bool TokenOk(string? given)
        {
            if (string.IsNullOrEmpty(given) || _token.Length == 0) return false;
            byte[] a = Encoding.UTF8.GetBytes(given!);
            byte[] b = Encoding.UTF8.GetBytes(_token);
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        // ------------------------------------------------------------------ routes

        private static void HandleStatus(HttpListenerResponse res)
        {
            Snapshot s = Volatile.Read(ref _snapshot);
            var o = new JObject
            {
                ["ok"] = true,
                ["version"] = BetterWorldsDirector.Version,
                ["inWorld"] = s.InWorld,
                ["worldName"] = s.WorldName,
                ["biome"] = s.Biome,
                ["worldgenLocked"] = s.Locked,
                ["remote"] = s.Remote
            };
            if (s.HasPlayer)
            {
                o["playerX"] = Math.Round(s.X, 1);
                o["playerY"] = Math.Round(s.Y, 1);
                o["playerZ"] = Math.Round(s.Z, 1);
            }
            else
            {
                o["playerX"] = null; o["playerY"] = null; o["playerZ"] = null;
            }
            Reply(res, 200, o);
        }

        /// <summary>
        /// The state of the world's baked layer, read only, for the web studio: <c>{ ok, hasLayer, revision, records, zones, producer, bytes, id, sources }</c>, whatever
        /// <c>BakedPlacements.Info()</c> of the BetterBakes plugin reports (it is serialised as it is, on the listener thread, so it must read an immutable snapshot). Without the plugin (or
        /// without a layer) <c>hasLayer</c> is false. No upload route: a layer is up to 256 MB and the bridge takes 4 MiB; layers go in through the launcher.
        /// </summary>
        private static void HandleBake(HttpListenerResponse res)
        {
            var o = new JObject { ["ok"] = true, ["hasLayer"] = false };
            try
            {
                object? info = ModuleStatus.BakedLayerInfo();
                if (info != null)
                {
                    JObject data = JObject.FromObject(info);
                    foreach (var p in data.Properties()) o[char.ToLowerInvariant(p.Name[0]) + p.Name.Substring(1)] = p.Value;
                }
            }
            catch (Exception ex)
            {
                BetterWorldsDirector.Log?.LogWarning($"[LiveBridge] /api/bake: {ex.Message}");
            }
            Reply(res, 200, o);
        }

        private static void HandleTeleport(HttpListenerRequest req, HttpListenerResponse res)
        {
            if (!ReadJson(req, res, out JObject? body)) return;

            if (!TryNumber(body!, "x", out float x) || !TryNumber(body!, "z", out float z))
            {
                Reply(res, 400, Error("x_and_z_required"));
                return;
            }
            bool hasY = body!.TryGetValue("y", out JToken? yTok) && yTok.Type != JTokenType.Null;
            float y = 0f;
            if (hasY && !TryNumber(body, "y", out y))
            {
                Reply(res, 400, Error("y_invalid"));
                return;
            }
            if (Math.Abs(x) > MaxCoordinate || Math.Abs(z) > MaxCoordinate || (hasY && (y < -500f || y > 6000f)))
            {
                Reply(res, 400, Error("outside_world"));
                return;
            }

            JObject result = RunOnMain(() =>
            {
                Player? p = Player.m_localPlayer;
                if (p == null) return new JObject { ["ok"] = false, ["error"] = "no_player", ["_status"] = 409 };

                float ty = y;
                if (!hasY)
                {
                    WorldGenerator? wg = WorldGenerator.instance;
                    ty = wg != null ? wg.GetHeight(x, z) + 2.5f : 40f;
                }
                var dest = new Vector3(x, ty, z);
                bool accepted = p.TeleportTo(dest, p.transform.rotation, true);
                BetterWorldsDirector.Log?.LogInfo($"[LiveBridge] Teleport to {dest}: {(accepted ? "accepted" : "refused")}");
                var o = new JObject { ["ok"] = accepted, ["x"] = x, ["y"] = ty, ["z"] = z };
                if (!accepted)
                {
                    o["error"] = "teleport_refused";
                    o["_status"] = 422;
                }
                return o;
            }, out bool timedOut);

            if (timedOut) { Reply(res, 504, Error("main_thread_timeout")); return; }
            ReplyWithStatus(res, result);
        }

        private static void HandleSyncAll(HttpListenerRequest req, HttpListenerResponse res)
        {
            if (!ReadJson(req, res, out JObject? body)) return;
            if (!(body!["files"] is JObject files))
            {
                Reply(res, 400, Error("files_object_required"));
                return;
            }

            JObject result = RunOnMain(() => ApplyFiles(files), out bool timedOut);
            if (timedOut) { Reply(res, 504, Error("main_thread_timeout")); return; }
            ReplyWithStatus(res, result);
        }

        /// <summary>Main thread. Writes the whitelisted files through the store and dispatches the normal file-changed path.</summary>
        internal static JObject ApplyFiles(JObject files)
        {
            var applied = new JArray();
            var rejected = new JArray();

            if (!StudioAuthority.CanEditWorld)
            {
                foreach (var p in files.Properties()) rejected.Add(new JObject { ["file"] = p.Name, ["reason"] = "not_authorized" });
                return new JObject { ["ok"] = false, ["error"] = "not_authorized", ["applied"] = applied, ["rejected"] = rejected, ["_status"] = 403 };
            }

            bool lockedHit = false, worldgenApplied = false;
            var worldgenNames = new List<string>();
            foreach (var prop in files.Properties())
            {
                string name = prop.Name;
                if (WorldConfigStore.IsWorldSizeFile(name))
                {
                    // Never into a world that exists (CONTRACT A3.1); the launcher puts it into the templates.
                    rejected.Add(new JObject { ["file"] = name, ["reason"] = "world_size_fixed", ["message"] = WorldConfigStore.WorldSizeFrozenMessage });
                    continue;
                }
                if (Array.IndexOf(AllowedJsonFiles, name) < 0)
                {
                    rejected.Add(new JObject { ["file"] = name, ["reason"] = "not_whitelisted" });
                    continue;
                }
                if (!(prop.Value is JObject obj))
                {
                    rejected.Add(new JObject { ["file"] = name, ["reason"] = "not_a_json_object" });
                    continue;
                }
                if (name == "world_layers.json" && !WorldConfigStore.InWorld)
                {
                    // Layers belong to a world; at the menu the write would land in the global folder, which is never read.
                    rejected.Add(new JObject { ["file"] = name, ["reason"] = "needs_loaded_world" });
                    continue;
                }
                bool worldgen = WorldConfigStore.IsWorldgenFile(name);
                if (worldgen && WorldConfigStore.WorldgenLocked)
                {
                    lockedHit = true;
                    rejected.Add(new JObject { ["file"] = name, ["reason"] = "worldgen_locked" });
                    continue;
                }
                if (!WorldConfigStore.WriteText(name, obj.ToString(Formatting.Indented)))
                {
                    rejected.Add(new JObject { ["file"] = name, ["reason"] = "write_failed" });
                    continue;
                }

                if (name == "world_layers.json") WorldLayerManager.ReloadFromStore(forceDraft: true);
                ModuleRegistry.DispatchExternalFileChanged(WorldConfigStore.ResolveWritePath(name));
                applied.Add(name);
                if (worldgen) { worldgenApplied = true; worldgenNames.Add(name); }
            }

            if (worldgenApplied)
            {
                // Design mode: the change goes through the live pipeline (clients get the files, biomes + terrain rebuild everywhere, the zones regenerate).
                if (DesignMode.CanEdit) DesignMode.NotifyWorldgenChanged("Live Bridge", worldgenNames, (Rect?)null);
                else TerrainEditHelper.InvalidateAndRebuildAllHeightmaps(true);
            }

            var result = new JObject { ["ok"] = !lockedHit, ["applied"] = applied, ["rejected"] = rejected };
            if (lockedHit)
            {
                result["error"] = "worldgen_locked";
                result["_status"] = 409;
            }
            return result;
        }

        private static void HandleSyncChunk(HttpListenerRequest req, HttpListenerResponse res)
        {
            if (!ReadJson(req, res, out JObject? body)) return;
            if (!TryNumber(body!, "zoneX", out float fx) || !TryNumber(body!, "zoneZ", out float fz) ||
                Math.Abs(fx) > 2000f || Math.Abs(fz) > 2000f)
            {
                Reply(res, 400, Error("zoneX_zoneZ_required"));
                return;
            }
            int zx = Mathf.RoundToInt(fx), zz = Mathf.RoundToInt(fz);

            JObject result = RunOnMain(() =>
            {
                if (!StudioAuthority.CanEditWorld)
                    return new JObject { ["ok"] = false, ["error"] = "not_authorized", ["_status"] = 403 };
                if (WorldConfigStore.WorldgenLocked)
                    return new JObject { ["ok"] = false, ["error"] = "worldgen_locked", ["_status"] = 409 };

                var zones = new HashSet<(int x, int z)>();
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        zones.Add((zx + dx, zz + dz));
                int queued = TerrainEditHelper.RebuildZones(zones);
                return new JObject { ["ok"] = true, ["zoneX"] = zx, ["zoneZ"] = zz, ["queued"] = queued };
            }, out bool timedOut);

            if (timedOut) { Reply(res, 504, Error("main_thread_timeout")); return; }
            ReplyWithStatus(res, result);
        }

        // ------------------------------------------------------------------ helpers

        private sealed class MainCall
        {
            public int State;                                   // 0 queued, 1 started, 2 cancelled (the caller gave up before it started)
            public readonly ManualResetEventSlim Done = new(false);   // never disposed on purpose: a late Set() from the main thread must stay harmless
            public JObject? Result;
            public Exception? Failure;
        }

        private static JObject RunOnMain(Func<JObject> work, out bool timedOut)
        {
            var call = new MainCall();
            _mainThreadQueue.Enqueue(() =>
            {
                // The request already got its 504: never apply the change late, behind the client's back.
                if (Interlocked.CompareExchange(ref call.State, 1, 0) != 0) return;
                try { call.Result = work(); }
                catch (Exception ex) { call.Failure = ex; }
                finally { call.Done.Set(); }
            });

            timedOut = false;
            if (!call.Done.Wait(5000))
            {
                if (Interlocked.CompareExchange(ref call.State, 2, 0) == 0)
                {
                    timedOut = true;                            // cancelled before it started: it will not run
                    return Error("main_thread_timeout");
                }
                // It started right at the deadline (or is a long one): let it finish so the reply says what really happened.
                if (!call.Done.Wait(25000))
                {
                    timedOut = true;
                    return Error("main_thread_timeout");
                }
            }
            if (call.Failure != null)
            {
                BetterWorldsDirector.Log?.LogError($"[LiveBridge] Action failed: {call.Failure}");
                return new JObject { ["ok"] = false, ["error"] = "internal_error", ["_status"] = 500 };
            }
            return call.Result ?? Error("internal_error");
        }

        private static bool ReadJson(HttpListenerRequest req, HttpListenerResponse res, out JObject? body)
        {
            body = null;
            if (!req.HasEntityBody)
            {
                Reply(res, 400, Error("body_required"));
                return false;
            }
            // Oversized bodies are read and discarded (up to DrainLimitBytes) so the client actually receives the 413 instead of a reset connection.
            byte[]? data = null;
            bool declaredTooLarge = req.ContentLength64 > MaxBodyBytes;
            var reader = Task.Run(() =>
            {
                using var ms = new MemoryStream();
                var buf = new byte[16384];
                Stream s = req.InputStream;
                long total = 0;
                bool tooBig = declaredTooLarge;
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (!tooBig)
                    {
                        if (ms.Length + n > MaxBodyBytes) { tooBig = true; ms.SetLength(0); }
                        else ms.Write(buf, 0, n);
                    }
                    if (total > DrainLimitBytes) break;
                }
                return tooBig ? null : ms.ToArray();
            });
            if (!reader.Wait(10000))
            {
                try { req.InputStream.Close(); } catch { }
                Reply(res, 408, Error("request_timeout"));
                return false;
            }
            data = reader.Result;
            if (data == null)
            {
                Reply(res, 413, Error("body_too_large"));
                return false;
            }

            try
            {
                string text = Encoding.UTF8.GetString(data);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                body = JsonConvert.DeserializeObject<JObject>(text, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
            }
            catch (Exception)
            {
                Reply(res, 400, Error("bad_json"));
                return false;
            }
            if (body == null)
            {
                Reply(res, 400, Error("bad_json"));
                return false;
            }
            if (HasNonFinite(body))
            {
                Reply(res, 400, Error("non_finite_number"));
                return false;
            }
            return true;
        }

        private static bool HasNonFinite(JToken token)
        {
            if (token is JValue v)
            {
                if (v.Type == JTokenType.Float)
                {
                    double d = Convert.ToDouble(v.Value, System.Globalization.CultureInfo.InvariantCulture);
                    return double.IsNaN(d) || double.IsInfinity(d);
                }
                return false;
            }
            foreach (JToken child in token.Children())
                if (HasNonFinite(child)) return true;
            return false;
        }

        private static bool TryNumber(JObject o, string key, out float value)
        {
            value = 0f;
            if (!o.TryGetValue(key, StringComparison.OrdinalIgnoreCase, out JToken? t)) return false;
            if (t.Type != JTokenType.Integer && t.Type != JTokenType.Float) return false;
            double d = t.Value<double>();
            if (double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d) > 1e9) return false;
            value = (float)d;
            return true;
        }

        private static JObject Error(string code) => new JObject { ["ok"] = false, ["error"] = code };

        private static void Method(HttpListenerResponse res, string allowed)
        {
            res.Headers["Allow"] = allowed;
            Reply(res, 405, Error("method_not_allowed"));
        }

        private static void ReplyWithStatus(HttpListenerResponse res, JObject o)
        {
            int status = 200;
            if (o.TryGetValue("_status", out JToken? st))
            {
                status = st.Value<int>();
                o.Remove("_status");
            }
            Reply(res, status, o);
        }

        private static void Reply(HttpListenerResponse res, int status, JObject? json)
        {
            try
            {
                res.StatusCode = status;
                if (json == null)
                {
                    res.ContentLength64 = 0;
                    res.Close();
                    return;
                }
                res.ContentType = "application/json; charset=utf-8";
                byte[] bytes = Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
                res.ContentLength64 = bytes.Length;
                res.OutputStream.Write(bytes, 0, bytes.Length);
                res.Close();
            }
            catch
            {
                try { res.Abort(); } catch { }
            }
        }
    }
}
