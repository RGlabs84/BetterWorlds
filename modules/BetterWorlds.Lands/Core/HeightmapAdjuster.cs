using System;
using UnityEngine;

namespace BetterWorlds.Lands.Core;

/// <summary>
/// The Lands Studio's WORKING COPY of the elevation profile: what the sliders show and edit, and what the 2D preview graph draws.
/// It never reaches terrain generation directly. The game only ever reads the immutable <see cref="LandsWorldState"/> snapshot, which is
/// built from the world's saved <c>lands.json</c> when the world loads (or when the profile is explicitly applied while worldgen is unlocked).
/// </summary>
public static class HeightmapAdjuster
{
    // Working copy (sliders)
    public static float SeaLevelOffset { get; private set; } = 0f;        // metres, -60..60
    public static float HeightMultiplier { get; private set; } = 1.0f;    // 0.25 (flatter) .. 2.75 (extreme)
    public static float BaseElevationShift { get; private set; } = 0f;    // metres, -100..150
    public static float MountainBoost { get; private set; } = 1.0f;       // 0.25 .. 3, multiplier for terrain far above the water

    public enum HeightPreset { Custom, BalancedArchipelago, AlpineHighlands, GentleLowlands, DeepFjords, ExtremeMountains }
    public static HeightPreset ActivePreset { get; private set; } = HeightPreset.BalancedArchipelago;

    // Slider limits: exactly the ranges LandsProfile sanitises to, so loading a profile into the working copy (and saving it back) can
    // never change a value that is inside what the world accepts.
    public const float SeaMin = LandsProfile.SeaLevelOffsetMin, SeaMax = LandsProfile.SeaLevelOffsetMax;
    public const float MultMin = LandsProfile.HeightMultiplierMin, MultMax = LandsProfile.HeightMultiplierMax;
    public const float ShiftMin = LandsProfile.BaseElevationShiftMin, ShiftMax = LandsProfile.BaseElevationShiftMax;
    public const float BoostMin = LandsProfile.MountainBoostMin, BoostMax = LandsProfile.MountainBoostMax;

    private static LandsProfile workingProfile = LandsProfile.Identity;
    private static Texture2D? crossSectionTexture;
    private static bool previewDirty = true;

    // Template autosave bookkeeping (menu only)
    internal static bool Dirty { get; private set; }
    internal static float LastEditTime { get; private set; }

    public static bool IsDefaultIdentity => workingProfile.IsIdentity;
    internal static LandsProfile WorkingProfile => workingProfile;

    /// <summary>Sets the four numbers (clamped to the slider limits) and refreshes the preview. Marks the working copy as edited.</summary>
    internal static void SetValues(float sea, float mult, float shift, float boost, bool userEdit)
    {
        SeaLevelOffset = Clamp(sea, SeaMin, SeaMax, 0f);
        HeightMultiplier = Clamp(mult, MultMin, MultMax, 1f);
        BaseElevationShift = Clamp(shift, ShiftMin, ShiftMax, 0f);
        MountainBoost = Clamp(boost, BoostMin, BoostMax, 1f);
        workingProfile = new LandsProfile(SeaLevelOffset, HeightMultiplier, BaseElevationShift, MountainBoost, PresetLabel(ActivePreset));
        if (userEdit)
        {
            Dirty = true;
            LastEditTime = Time.unscaledTime;
        }
        previewDirty = true;   // the texture is rebuilt lazily by GetPreviewTexture (never on a headless server)
    }

    internal static void SetCustom(float sea, float mult, float shift, float boost)
    {
        ActivePreset = HeightPreset.Custom;
        SetValues(sea, mult, shift, boost, true);
    }

    internal static void MarkSaved() => Dirty = false;

    /// <summary>Replaces the working copy with a loaded profile (world load / menu). Not a user edit.</summary>
    internal static void LoadWorkingCopy(LandsProfile profile)
    {
        ActivePreset = ParsePreset(profile.Preset);
        SetValues(profile.SeaLevelOffset, profile.HeightMultiplier, profile.BaseElevationShift, profile.MountainBoost, false);
        Dirty = false;
    }

    internal static void ResetTransient()
    {
        Dirty = false;
    }

    private static float Clamp(float v, float min, float max, float fallback)
        => float.IsNaN(v) || float.IsInfinity(v) ? fallback : (v < min ? min : (v > max ? max : v));

    internal static string PresetLabel(HeightPreset preset) => preset.ToString();

    internal static HeightPreset ParsePreset(string? name)
        => !string.IsNullOrEmpty(name) && Enum.TryParse(name, true, out HeightPreset p) ? p : HeightPreset.Custom;

    /// <summary>Applies a pre-tuned profile preset to the working copy.</summary>
    public static void ApplyPreset(HeightPreset preset)
    {
        ActivePreset = preset;
        switch (preset)
        {
            case HeightPreset.BalancedArchipelago: SetValues(0f, 1.0f, 0f, 1.0f, true); break;
            case HeightPreset.AlpineHighlands: SetValues(-4f, 1.25f, 8f, 1.35f, true); break;
            case HeightPreset.GentleLowlands: SetValues(2f, 0.7f, -2f, 0.75f, true); break;
            case HeightPreset.DeepFjords: SetValues(0f, 1.4f, -4f, 1.4f, true); break;
            case HeightPreset.ExtremeMountains: SetValues(-5f, 1.6f, 12f, 1.75f, true); break;
            default: SetValues(SeaLevelOffset, HeightMultiplier, BaseElevationShift, MountainBoost, true); break;
        }
    }

    /// <summary>Preview of the WORKING profile for a given raw height in absolute metres (water = 30 m).</summary>
    public static float EvaluateAdjustedMeters(float rawMeters) => workingProfile.Apply(rawMeters);

    /// <summary>The profile the loaded world is actually using (read-only snapshot).</summary>
    public static float EvaluateActiveWorldMeters(float rawMeters) => LandsRuntime.State.Profile.Apply(rawMeters);

    /// <summary>Draws a 2D cross-section of the working profile over a synthetic island.</summary>
    public static Texture2D GenerateCrossSectionPreview(int width = 256, int height = 64)
    {
        if (crossSectionTexture == null || crossSectionTexture.width != width || crossSectionTexture.height != height)
        {
            if (crossSectionTexture != null) UnityEngine.Object.Destroy(crossSectionTexture);
            crossSectionTexture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        Color bgDark = new Color(0.12f, 0.14f, 0.16f, 1f);
        Color seaBlue = new Color(0.15f, 0.45f, 0.85f, 0.8f);
        Color landGreen = new Color(0.25f, 0.65f, 0.3f, 1f);
        Color mountainGray = new Color(0.6f, 0.6f, 0.65f, 1f);
        Color snowWhite = new Color(0.95f, 0.95f, 0.98f, 1f);

        var pixels = new Color[width * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = bgDark;

        // The vertical scale is 0..180 m; sea level (30 m) is a blue line.
        int seaY = Mathf.Clamp((int)((30f / 180f) * height), 0, height - 1);
        for (int x = 0; x < width; x++) pixels[seaY * width + x] = seaBlue;

        for (int x = 0; x < width; x++)
        {
            float t = (float)x / width;
            // Synthetic raw island in absolute metres: 18 m sea floor up to a ~90 m summit
            float rawH = 18f + Mathf.Sin(t * Mathf.PI) * 58f + Mathf.Sin(t * Mathf.PI * 3f) * 14f;
            float adjustedH = EvaluateAdjustedMeters(rawH);
            int curveY = Mathf.Clamp((int)((adjustedH / 180f) * height), 0, height - 1);

            for (int y = 0; y <= curveY; y++)
            {
                Color col = landGreen;
                if (adjustedH > 95f) col = snowWhite;
                else if (adjustedH > 60f) col = mountainGray;
                else if (y <= seaY) col = Color.Lerp(landGreen, seaBlue, 0.4f);
                pixels[y * width + x] = col;
            }
        }

        crossSectionTexture.SetPixels(pixels);
        crossSectionTexture.Apply();
        previewDirty = false;
        return crossSectionTexture;
    }

    public static Texture2D GetPreviewTexture()
    {
        if (crossSectionTexture == null || previewDirty) GenerateCrossSectionPreview();
        return crossSectionTexture!;
    }
}
