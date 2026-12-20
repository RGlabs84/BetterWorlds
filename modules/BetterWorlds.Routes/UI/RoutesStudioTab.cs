using System;
using System.Collections;
using System.Collections.Generic;
using BetterWorlds.API;
using BetterWorlds.Director.Core;
using BetterWorlds.Director.UI;
using BetterWorlds.Routes.Core;
using UnityEngine;

namespace BetterWorlds.Routes.UI
{
    public class RoutesStudioTab : IStudioTab
    {
        public string TabTitle => "Routes";
        public int TabOrder => 60;

        private static GUIStyle? headerStyle;
        private static GUIStyle? subTextStyle;
        private static GUIStyle? boldStyle;
        private static GUIStyle? warnStyle;
        private static GUIStyle? statStyle;

        private int _selectedRouteIndex = 0;
        private readonly DebouncedSave _saver = new();
        private readonly RoadsPanel _roads = new();
        private readonly CarveStatus _carve = new();
        private string _note = "";
        private int _deleteRequest = -1;
        private bool _clearAllRequest;
        private bool _clearAllArmed;

        /// <summary>Called from the plugin's Update.</summary>
        public void Poll()
        {
            _saver.Poll(RouteState.Save);
            _roads.Poll();
        }

        private bool _connecting;

        private IEnumerator ConnectRoutine(RoutePath route)
        {
            var outcome = new RoutePathfinder.Outcome();
            Vector3 a = route.StartPoint, b = route.EndPoint;
            yield return RoutePathfinder.SearchRoutine(a, b, outcome);
            _connecting = false;
            if (outcome.Done && outcome.Path.Count >= 2)
            {
                route.Waypoints = outcome.Path;
                RouteState.Touched();
                _saver.Touch();
            }
            _note = outcome.Note;
        }

        public void ResetState()
        {
            _connecting = false;
            _saver.Cancel();
            _selectedRouteIndex = 0;
            _note = "";
            _deleteRequest = -1;
            _clearAllRequest = _clearAllArmed = false;
            _carve.Running = false;
            _carve.Message = "";
            _roads.Reset();
        }

        public void DrawTab(Rect clientArea)
        {
            InitStyles();
            RouteConfig config = RouteState.Config;
            bool canEdit = StudioAuthority.CanEditConfig;

            // Structural changes requested by buttons during the last pass are applied before the layout begins.
            if (Event.current.type == EventType.Layout) ApplyDeferredChanges(config);

            GUILayout.BeginVertical();

            RoutePath? picked = config.Routes.Count > 0 && _selectedRouteIndex >= 0 && _selectedRouteIndex < config.Routes.Count ? config.Routes[_selectedRouteIndex] : null;
            _roads.Draw(headerStyle!, subTextStyle!, boldStyle!, warnStyle!, statStyle!, picked, moved =>
            {
                config.Routes.Remove(moved);
                _selectedRouteIndex = Mathf.Clamp(_selectedRouteIndex, 0, Mathf.Max(0, config.Routes.Count - 1));
                RouteState.Touched();
                _saver.Touch();
            });
            GUILayout.Space(10f);

            GUILayout.Label("1. Road Builder (routes.json: carved into the ground loaded on this machine)", headerStyle);
            GUILayout.Label("Design roads as waypoint lines, then carve them into the terrain that is loaded around you. A waypoint with height 0 follows the ground.", subTextStyle);
            if (!canEdit)
                GUILayout.Label((WorldConfigStore.IsRemoteClient ? "Read-only: these settings come from the host's world." : "Read-only: only the host / an admin can carve or edit routes."), warnStyle);

            bool wasEnabled = GUI.enabled;
            bool prevChanged = GUI.changed;
            GUI.changed = false;
            GUI.enabled = canEdit;

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+ New Route", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Add a route"))
            {
                config.Routes.Add(new RoutePath { Name = $"Route {config.Routes.Count + 1}", Style = RoadStyle.PavedStone, Width = 4.0f });
                _selectedRouteIndex = config.Routes.Count - 1;
                _saver.Touch();
            }
            if (GUILayout.Button(_clearAllArmed ? "Really clear ALL routes?" : "Clear All Routes", GUILayout.Height(26f)))
            {
                if (_clearAllArmed) _clearAllRequest = true;
                _clearAllArmed = !_clearAllArmed;
            }
            GUILayout.EndHorizontal();

            bool auto = GUILayout.Toggle(config.AutoCarveOnLoad, "  Auto-carve: carve each enabled route as its chunks load near me (host / single player; a dedicated server never auto-carves, roads.json works there)");
            if (auto != config.AutoCarveOnLoad) { config.AutoCarveOnLoad = auto; _saver.Touch(); }

            if (config.Routes.Count > 0 && _selectedRouteIndex >= 0 && _selectedRouteIndex < config.Routes.Count)
            {
                RoutePath route = config.Routes[_selectedRouteIndex];

                GUILayout.Space(6f);
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Route [{_selectedRouteIndex + 1}/{config.Routes.Count}]:", GUILayout.Width(110f));
                route.Name = GUILayout.TextField(route.Name ?? "", GUILayout.Width(160f));
                if (GUILayout.Button("<", GUILayout.Width(28f)) && _selectedRouteIndex > 0) _selectedRouteIndex--;
                if (GUILayout.Button(">", GUILayout.Width(28f)) && _selectedRouteIndex < config.Routes.Count - 1) _selectedRouteIndex++;
                if (GUILayout.Button("Delete", GUILayout.Width(70f)) && StudioAuthority.RequireEdit("Delete a route")) _deleteRequest = _selectedRouteIndex;
                GUILayout.EndHorizontal();

                route.Enabled = GUILayout.Toggle(route.Enabled, "  Enabled (included in auto-carve)");

                GUILayout.Space(6f);
                GUILayout.Label("Road surface preset:", boldStyle);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Royal Gold", GUILayout.Height(24f))) Preset(route, "#fbbf24", RoadStyle.PavedStone, 6.0f);
                if (GUILayout.Button("Earth Dirt", GUILayout.Height(24f))) Preset(route, "#b45309", RoadStyle.DirtTrail, 4.5f);
                if (GUILayout.Button("Forest Trail", GUILayout.Height(24f))) Preset(route, "#10b981", RoadStyle.ClearedTrack, 3.0f);
                if (GUILayout.Button("Mountain Pass", GUILayout.Height(24f))) Preset(route, "#94a3b8", RoadStyle.Cobblestone, 3.5f);
                if (GUILayout.Button("Warpath", GUILayout.Height(24f))) Preset(route, "#ef4444", RoadStyle.PavedStone, 8.0f);
                GUILayout.EndHorizontal();
                GUILayout.Label("Surface in game: Dirt = dirt ground, Paved / Cobblestone = paved ground (the game has one paving texture), Cleared = bare ground that grass and bushes won't grow on. The color only tints the F7 overlay.", subTextStyle);

                GUILayout.BeginHorizontal();
                GUILayout.Label($"Width: {route.Width:F1} m", GUILayout.Width(120f));
                route.Width = GUILayout.HorizontalSlider(route.Width, 2.0f, 12.0f);
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                GUILayout.Label($"Max grade: {route.MaxGrade * 100f:F0}%", GUILayout.Width(120f));
                route.MaxGrade = GUILayout.HorizontalSlider(route.MaxGrade, 0.0f, 0.6f);
                GUILayout.EndHorizontal();
                GUILayout.Label("The road profile is smoothed so it is never steeper than this (0% = no limit). Steeper ground is cut or filled.", subTextStyle);

                GUILayout.Space(6f);
                GUILayout.Label("2. Endpoints:", boldStyle);

                DrawEndpoint(route, isStart: true);
                DrawEndpoint(route, isStart: false);

                if (GUILayout.Button("Auto-connect A to B (follows the terrain)", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Auto-connect a route"))
                {
                    if (route.StartPoint == Vector3.zero || route.EndPoint == Vector3.zero)
                        _note = "Set point A and point B first.";
                    else if (_connecting) _note = "Still searching for a path...";
                    else if (RouteState.Host != null)
                    {
                        _connecting = true;
                        _note = "Searching for a path (a few milliseconds per frame)...";
                        RouteState.Host.StartCoroutine(ConnectRoutine(route));
                    }
                }
                if (_note.Length > 0) GUILayout.Label(_note, subTextStyle);

                GUILayout.Space(6f);
                GUILayout.Label($"Waypoints: {route.Waypoints.Count} nodes along the road", boldStyle);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("+ Node at crosshair", GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Add a waypoint"))
                {
                    if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit)) { route.AddWaypoint(hit); RouteState.Touched(); _saver.Touch(); }
                    else _note = "Nothing under the crosshair.";
                }
                if (GUILayout.Button("+ Node at player", GUILayout.Height(24f)) && StudioAuthority.RequireEdit("Add a waypoint"))
                {
                    if (Player.m_localPlayer != null) { route.AddWaypoint(Player.m_localPlayer.transform.position); RouteState.Touched(); _saver.Touch(); }
                }
                if (GUILayout.Button("Undo node", GUILayout.Width(80f)) && route.Waypoints.Count > 0 && StudioAuthority.RequireEdit("Remove a waypoint"))
                {
                    route.Waypoints.RemoveAt(route.Waypoints.Count - 1);
                    RouteState.Touched();
                    _saver.Touch();
                }
                if (GUILayout.Button("Snap all heights to terrain", GUILayout.Width(190f)) && StudioAuthority.RequireEdit("Snap waypoints"))
                {
                    for (int i = 0; i < route.Waypoints.Count; i++)
                    {
                        Vector3 w = route.Waypoints[i];
                        route.Waypoints[i] = new Vector3(w.x, 0f, w.z);
                    }
                    RouteState.Touched();
                    _saver.Touch();
                }
                GUILayout.EndHorizontal();

                // 3. Carve
                GUILayout.Space(8f);
                GUILayout.Label("3. Carve into the terrain", headerStyle);
                GUILayout.Label("Edits only the chunks loaded on this machine, a few per frame. Existing trees and rocks in the road are removed and the ones beside it are set back on the new ground; player buildings, warded land and player-base areas are never touched. (Trees you planted yourself and that have since grown cannot be told from wild ones, so keep them out of the road's way or inside a ward.)", subTextStyle);
                GUI.enabled = canEdit && !_carve.Running;
                if (GUILayout.Button(_carve.Running ? $"Carving... {_carve.Done}/{_carve.Total}" : "Carve and smooth this road into the terrain", GUILayout.Height(30f)))
                {
                    if (StudioAuthority.RequireEdit("Carve a road") && RouteState.Host != null)
                        RouteState.Host.StartCoroutine(RouteCarverEngine.CarveRoutine(route, _carve));
                }
                GUI.enabled = canEdit;
                if (_carve.Message.Length > 0) GUILayout.Label(_carve.Message, statStyle);

                // 4. Bridge preview
                GUILayout.Space(8f);
                GUILayout.Label("4. Bridge preview (local only)", headerStyle);
                GUILayout.Label("Shows a plank-and-rail box between the last two waypoints on THIS machine only. It is not a game piece, not saved, and nobody else sees it. Real bridges are not implemented.", subTextStyle);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Preview bridge between last two waypoints", GUILayout.Height(26f)))
                {
                    if (route.Waypoints.Count >= 2)
                    {
                        Vector3 p0 = route.Waypoints[route.Waypoints.Count - 2];
                        Vector3 p1 = route.Waypoints[route.Waypoints.Count - 1];
                        if (p0.y <= 0f && WorldGenerator.instance != null) p0.y = WorldGenerator.instance.GetHeight(p0.x, p0.z);
                        if (p1.y <= 0f && WorldGenerator.instance != null) p1.y = WorldGenerator.instance.GetHeight(p1.x, p1.z);
                        BridgePlacerEngine.PlaceBridgeSpan(p0, p1, route.Width);
                    }
                }
                if (GUILayout.Button("Remove previews", GUILayout.Height(26f))) BridgePlacerEngine.ClearBridges();
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.Space(6f);
                GUILayout.Label("No routes yet. Click '+ New Route'.", subTextStyle);
            }

            bool changed = GUI.changed;
            GUI.changed = prevChanged || changed;
            GUI.enabled = wasEnabled;
            if (changed && canEdit)
            {
                RouteState.Touched();
                _saver.Touch();
            }

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUI.enabled = canEdit;
            if (GUILayout.Button("Save routes now", GUILayout.Height(26f)) && StudioAuthority.RequireEdit("Save routes"))
                _saver.Poll(RouteState.Save, force: true);
            GUI.enabled = wasEnabled;
            GUILayout.EndHorizontal();
            GUILayout.Label(_saver.Pending ? "Unsaved changes (saving shortly)..." : _saver.Status, subTextStyle);

            GUILayout.EndVertical();
        }

        private void DrawEndpoint(RoutePath route, bool isStart)
        {
            Vector3 pt = isStart ? route.StartPoint : route.EndPoint;
            string label = isStart ? "A" : "B";
            string name = isStart ? route.StartPointName : route.EndPointName;
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Point {label} ({name}): ({pt.x:F0}, {pt.z:F0})", GUILayout.Width(240f));
            if (GUILayout.Button($"Set {label} at player", GUILayout.Height(22f)) && StudioAuthority.RequireEdit("Set a route endpoint") && Player.m_localPlayer != null)
                SetEndpoint(route, isStart, Player.m_localPlayer.transform.position, "Player pos");
            if (GUILayout.Button($"Set {label} at crosshair", GUILayout.Height(22f)) && StudioAuthority.RequireEdit("Set a route endpoint"))
            {
                if (StudioRaycast.TryGetCrosshairHit(out Vector3 hit)) SetEndpoint(route, isStart, hit, "Crosshair");
                else _note = "Nothing under the crosshair.";
            }
            GUILayout.EndHorizontal();
        }

        private void SetEndpoint(RoutePath route, bool isStart, Vector3 p, string name)
        {
            if (isStart) { route.StartPoint = p; route.StartPointName = name; }
            else { route.EndPoint = p; route.EndPointName = name; }
            RouteState.Touched();
            _saver.Touch();
        }

        private static void Preset(RoutePath route, string color, RoadStyle style, float width)
        {
            route.ColorHex = color;
            route.Style = style;
            route.Width = width;
        }

        private void ApplyDeferredChanges(RouteConfig config)
        {
            if (_deleteRequest >= 0 && _deleteRequest < config.Routes.Count)
            {
                config.Routes.RemoveAt(_deleteRequest);
                _selectedRouteIndex = Mathf.Clamp(_selectedRouteIndex, 0, Mathf.Max(0, config.Routes.Count - 1));
                RouteState.Touched();
                _saver.Touch();
            }
            _deleteRequest = -1;
            if (_clearAllRequest)
            {
                config.Routes.Clear();
                _selectedRouteIndex = 0;
                RouteState.Touched();
                _saver.Touch();
            }
            _clearAllRequest = false;
        }

        public void DrawSceneGizmos()
        {
            _roads.DrawGizmos();
            RouteConfig config = RouteState.Config;
            if (config.Routes.Count == 0) return;

            for (int r = 0; r < config.Routes.Count; r++)
            {
                var route = config.Routes[r];
                if (route.Waypoints.Count < 2) continue;

                Color col = (r == _selectedRouteIndex) ? new Color(1f, 0.8f, 0.2f, 0.9f) : new Color(0.6f, 0.6f, 0.6f, 0.6f);

                for (int i = 0; i < route.Waypoints.Count - 1; i++)
                {
                    Vector3 p0 = Draw(route.Waypoints[i]);
                    Vector3 p1 = Draw(route.Waypoints[i + 1]);

                    SceneOverlayGui.DrawLine(p0, p1, col, 2.5f);
                    SceneOverlayGui.DrawWireSphere(p0, 0.8f, col, 8);

                    // Width corridor indicators
                    Vector3 fwd = (p1 - p0).normalized;
                    Vector3 right = Vector3.Cross(fwd, Vector3.up).normalized * (route.Width * 0.5f);
                    SceneOverlayGui.DrawLine(p0 - right, p0 + right, col, 1.5f);
                }

                SceneOverlayGui.DrawWireSphere(Draw(route.Waypoints[route.Waypoints.Count - 1]), 0.8f, col, 8);
            }
        }

        // Overlay height: the waypoint's own height, or the terrain when it snaps.
        private static Vector3 Draw(Vector3 w)
        {
            if (RoutePath.SnapsToTerrain(w) && WorldGenerator.instance != null)
                w.y = WorldGenerator.instance.GetHeight(w.x, w.z);
            return w + Vector3.up * 0.3f;
        }

        private static void InitStyles()
        {
            headerStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.95f, 0.75f, 0.3f) }
            };

            subTextStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Italic,
                wordWrap = true,
                normal = { textColor = new Color(0.7f, 0.7f, 0.7f) }
            };

            boldStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.white }
            };

            warnStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
                normal = { textColor = new Color(1f, 0.6f, 0.35f) }
            };

            statStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
                normal = { textColor = new Color(0.4f, 0.95f, 0.7f) }
            };
        }
    }
}
