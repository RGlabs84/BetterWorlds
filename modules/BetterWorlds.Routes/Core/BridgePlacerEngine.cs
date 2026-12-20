using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Routes.Core
{
    /// <summary>
    /// LOCAL BRIDGE PREVIEW. This does not create a game piece: it builds a few primitive boxes on THIS machine so a bridge span can be
    /// judged against the terrain. The boxes are not networked, not saved, invisible to other players and removed on logout.
    /// Real, persistent bridges are not implemented (vanilla wood floors need supports and would collapse).
    /// </summary>
    public static class BridgePlacerEngine
    {
        public static readonly List<GameObject> ActiveBridges = new();
        private static Material? sharedMaterial;

        public static void ClearBridges()
        {
            foreach (var b in ActiveBridges)
            {
                if (b != null) UnityEngine.Object.Destroy(b);
            }
            ActiveBridges.Clear();
            if (sharedMaterial != null)
            {
                UnityEngine.Object.Destroy(sharedMaterial);
                sharedMaterial = null;
            }
        }

        public static bool PlaceBridgeSpan(Vector3 startBank, Vector3 endBank, float width = 4f)
        {
            Vector3 span = endBank - startBank;
            float length = span.magnitude;
            if (length < 0.5f) return false;

            var bridgeGo = new GameObject("BetterWorlds_BridgePreview");
            bridgeGo.transform.position = (startBank + endBank) * 0.5f;
            bridgeGo.transform.rotation = Quaternion.LookRotation(span / length);

            Material? mat = GetMaterial();

            // Deck
            var deck = GameObject.CreatePrimitive(PrimitiveType.Cube);
            deck.name = "BridgeDeck";
            deck.transform.SetParent(bridgeGo.transform, false);
            deck.transform.localScale = new Vector3(width, 0.4f, length);
            Paint(deck, mat);

            // Railings
            foreach (float side in new[] { -1f, 1f })
            {
                var rail = GameObject.CreatePrimitive(PrimitiveType.Cube);
                rail.name = side < 0 ? "LeftRailing" : "RightRailing";
                rail.transform.SetParent(bridgeGo.transform, false);
                rail.transform.localScale = new Vector3(0.2f, 1.0f, length);
                rail.transform.localPosition = new Vector3(side * width * 0.5f, 0.6f, 0f);
                Paint(rail, mat);
            }

            ActiveBridges.Add(bridgeGo);
            return true;
        }

        private static Material? GetMaterial()
        {
            if (sharedMaterial != null) return sharedMaterial;
            Shader? shader = Shader.Find("Custom/Piece") ?? Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            if (shader == null) return null;
            sharedMaterial = new Material(shader) { color = new Color(0.45f, 0.32f, 0.22f) };
            return sharedMaterial;
        }

        private static void Paint(GameObject go, Material? mat)
        {
            // No collider: a walkable but invisible-to-others bridge would make other players see you floating in mid-air.
            var col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            if (mat == null) return;
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null) mr.sharedMaterial = mat;
        }
    }
}
