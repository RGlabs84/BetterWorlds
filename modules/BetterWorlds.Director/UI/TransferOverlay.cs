// Restyled for BetterWorlds 0.12.0 (BC 0.12.0 loading plate parity):
// dark plate with thin gold edge, centred near bottom of screen, wrapped text, and slim gold trough with percentage.

using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Director.UI;

internal static class TransferOverlay
{
    private static Texture2D? borderTex, bgTex, troughTex, fillTex;
    private static GUIStyle? textStyle, pctStyle;
    private static readonly Color Gold = new(0.898f, 0.663f, 0.235f, 1f);
    private static readonly Color PlateBg = new(0.067f, 0.086f, 0.118f, 0.94f);
    private static readonly Color TroughBg = new(0.12f, 0.15f, 0.20f, 0.95f);

    private static Texture2D Fill(ref Texture2D? tex, Color c)
    {
        if (tex == null)
        {
            tex = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixel(0, 0, c);
            tex.Apply(false);
        }
        return tex;
    }

    public static void OnGUI()
    {
        TransferProgress p = TransferProgress.Current;
        if (!p.Active) return;
        if (Event.current == null || Event.current.type != EventType.Repaint) return;

        Texture2D b = Fill(ref borderTex, new Color(Gold.r, Gold.g, Gold.b, 0.85f));
        Texture2D bg = Fill(ref bgTex, PlateBg);
        Texture2D tr = Fill(ref troughTex, TroughBg);
        Texture2D fg = Fill(ref fillTex, Gold);

        textStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 15,
            fontStyle = FontStyle.Bold,
            wordWrap = true,
            alignment = TextAnchor.MiddleLeft,
            normal = { textColor = new Color(0.95f, 0.96f, 0.98f, 1f) }
        };
        pctStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleRight,
            normal = { textColor = Gold }
        };

        float plateW = Mathf.Min(680f, Screen.width - 60f);
        bool hasBar = p.Phase == "download";
        float plateH = hasBar ? 74f : 54f;
        float x = (Screen.width - plateW) * 0.5f;
        float y = Screen.height - plateH - 48f;

        // 1px gold border + dark plate
        GUI.DrawTexture(new Rect(x - 1f, y - 1f, plateW + 2f, plateH + 2f), b, ScaleMode.StretchToFill);
        GUI.DrawTexture(new Rect(x, y, plateW, plateH), bg, ScaleMode.StretchToFill);

        GUI.Label(new Rect(x + 16f, y + 10f, plateW - 32f, 34f), p.Text(), textStyle);

        if (hasBar)
        {
            float barY = y + plateH - 22f;
            float pctW = 46f;
            float barW = plateW - 32f - pctW - 8f;
            float frac = Mathf.Clamp01(p.Fraction);
            GUI.DrawTexture(new Rect(x + 16f, barY + 4f, barW, 8f), tr, ScaleMode.StretchToFill);
            GUI.DrawTexture(new Rect(x + 16f, barY + 4f, barW * frac, 8f), fg, ScaleMode.StretchToFill);
            GUI.Label(new Rect(x + 16f + barW + 8f, barY - 2f, pctW, 20f), $"{Mathf.RoundToInt(frac * 100f)}%", pctStyle);
        }
    }
}
