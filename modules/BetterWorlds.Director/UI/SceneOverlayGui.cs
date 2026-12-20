using System;
using UnityEngine;

namespace BetterWorlds.Director.UI
{
    /// <summary>
    /// Renders 3D world-space markers, lines, and wire spheres safely inside Unity's OnGUI pass
    /// by projecting world coordinates via Camera.main.WorldToScreenPoint.
    /// Replaces forbidden UnityEngine.Gizmos.* calls inside OnGUI().
    /// </summary>
    public static class SceneOverlayGui
    {
        private static Texture2D? _pixelTex;

        private static Texture2D GetPixelTex()
        {
            if (_pixelTex == null)
            {
                _pixelTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _pixelTex.SetPixel(0, 0, Color.white);
                _pixelTex.Apply();
            }
            return _pixelTex;
        }

        public static void DrawWorldLine(Vector3 worldA, Vector3 worldB, Color color, float thickness = 2f)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            Camera? cam = Camera.main;
            if (cam == null) return;

            Vector3 sa = cam.WorldToScreenPoint(worldA);
            Vector3 sb = cam.WorldToScreenPoint(worldB);
            if (sa.z <= 0.1f || sb.z <= 0.1f) return;

            Vector2 p1 = new Vector2(sa.x, Screen.height - sa.y);
            Vector2 p2 = new Vector2(sb.x, Screen.height - sb.y);
            DrawScreenLine(p1, p2, color, thickness);
        }

        public static void DrawWorldWireSphere(Vector3 center, float radius, Color color, int segments = 16, float thickness = 1.5f)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            Camera? cam = Camera.main;
            if (cam == null) return;

            Vector3 sc = cam.WorldToScreenPoint(center);
            if (sc.z <= 0.1f) return;

            int seg = Mathf.Clamp(segments, 8, 32);
            float step = Mathf.PI * 2f / seg;
            Vector3 prev = center + new Vector3(radius, 0f, 0f);
            for (int i = 1; i <= seg; i++)
            {
                float angle = i * step;
                Vector3 next = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                DrawWorldLine(prev, next, color, thickness);
                prev = next;
            }
        }

        public static void DrawLine(Vector3 worldA, Vector3 worldB, Color color, float thickness = 2f)
            => DrawWorldLine(worldA, worldB, color, thickness);

        public static void DrawLine3D(Vector3 worldA, Vector3 worldB, Color color, float thickness = 2f)
            => DrawWorldLine(worldA, worldB, color, thickness);

        public static void DrawWireSphere(Vector3 center, float radius, Color color, int segments = 16, float thickness = 1.5f)
            => DrawWorldWireSphere(center, radius, color, segments, thickness);

        public static void DrawWireCircleXZ(Vector3 center, float radius, Color color, int segments = 24, float thickness = 1.5f)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            Camera? cam = Camera.main;
            if (cam == null) return;

            int seg = Mathf.Clamp(segments, 8, 64);
            float step = Mathf.PI * 2f / seg;
            Vector3 prev = center + new Vector3(radius, 0f, 0f);
            for (int i = 1; i <= seg; i++)
            {
                float angle = i * step;
                Vector3 next = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                DrawWorldLine(prev, next, color, thickness);
                prev = next;
            }
        }

        public static void DrawHorizontalCircle(Vector3 center, float radius, Color color, int segments = 24, float thickness = 1.5f)
            => DrawWireCircleXZ(center, radius, color, segments, thickness);

        public static void DrawWorldLabel(Vector3 worldPos, string text, Color color)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            Camera? cam = Camera.main;
            if (cam == null) return;

            Vector3 sp = cam.WorldToScreenPoint(worldPos);
            if (sp.z <= 0.1f) return;

            Color prev = GUI.color;
            GUI.color = color;
            GUI.Label(new Rect(sp.x - 60f, Screen.height - sp.y - 12f, 160f, 24f), text);
            GUI.color = prev;
        }

        public static void DrawLabel(Vector3 worldPos, string text, Color color)
            => DrawWorldLabel(worldPos, text, color);

        public static void DrawLabel3D(Vector3 worldPos, string text, Color color)
            => DrawWorldLabel(worldPos, text, color);

        private static void DrawScreenLine(Vector2 a, Vector2 b, Color color, float width)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.5f) return;

            Matrix4x4 savedMatrix = GUI.matrix;
            Color savedColor = GUI.color;

            GUI.color = color;
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), GetPixelTex());

            GUI.matrix = savedMatrix;
            GUI.color = savedColor;
        }
    }
}
