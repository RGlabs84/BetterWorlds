// Portions derived from Better Continents (WorldGeometry.cs, LGPL-2.1, by Wubarrk): the size of a world; extended for BetterWorlds (clamps, layout, world.json).

using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The size of a world: the radius where the land starts to drop away into the edge ocean (<see cref="WorldRadius"/>) and the width of that edge
/// (<see cref="EdgeSize"/>). Vanilla's is 10000 m and 500 m: a disc 10500 m in radius (<see cref="TotalRadius"/>), 21000 m across (<see cref="TotalSize"/>).
/// A world's size is chosen when it is created and frozen with it; it is stored in the world's <c>world.json</c> (A3.1):
/// <c>{ "WorldRadius": 10000, "EdgeSize": 500, "Layout": "scaled" }</c>, WorldRadius 2000 to 100000 m, EdgeSize 50 to 2000 m.
///
/// A WorldGeometry never changes, so a reader on any thread (the game's heightmap builder, the minimap's workers) takes one and sees a single size
/// throughout, however often <see cref="WorldSize.Apply"/> swaps the current one. The constructor always produces a usable size: a value that is
/// not a number becomes the default and one out of range is clamped (use <see cref="Create"/> or <see cref="FromJson"/> to be told).
/// </summary>
public sealed class WorldGeometry : IEquatable<WorldGeometry>
{
    public const float VanillaWorldRadius = 10000f;
    public const float VanillaEdgeSize = 500f;
    public const float MinWorldRadius = 2000f;
    public const float MaxWorldRadius = 100000f;
    public const float MinEdgeSize = 50f;
    public const float MaxEdgeSize = 2000f;

    /// <summary>The game's own 512 x 512 sectors of one zone (64 m) end at about 16.4 km (Better Continents' <c>WorldSectors.VanillaReach</c>); a world whose TotalRadius is past 16350 m is "wide".</summary>
    public const float GameSectorReach = 16350f;

    public const string LayoutScaled = "scaled";
    public const string LayoutVanilla = "vanilla";

    /// <summary>10000 m, 500 m, scaled layout (ratio 1): the game's own world.</summary>
    public static readonly WorldGeometry Vanilla = new(VanillaWorldRadius, VanillaEdgeSize, scaledLayout: true);

    public readonly float WorldRadius;
    public readonly float EdgeSize;
    /// <summary><see cref="WorldRadius"/> + <see cref="EdgeSize"/>: the distance where the water ends and the world is out of bounds.</summary>
    public readonly float TotalRadius;
    /// <summary>2 * <see cref="TotalRadius"/>: the span of every map.</summary>
    public readonly float TotalSize;
    /// <summary>world.json <c>Layout == "scaled"</c>: the game's own layout is scaled by <see cref="LayoutRatio"/>. False for <c>"vanilla"</c> (only the edge moves).</summary>
    public readonly bool ScaledLayout;
    /// <summary><c>ScaledLayout ? WorldRadius / 10000 : 1</c>. Exactly 1.0 whenever the layout is not scaled (and for a vanilla radius).</summary>
    public readonly double LayoutRatio;
    /// <summary>Radius 10000 m and edge 500 m exactly: the game needs no patch for its edge.</summary>
    public readonly bool IsVanilla;
    /// <summary><c>TotalRadius &gt; 16350</c>: past the reach of the game's own sectors (A3.4).</summary>
    public readonly bool WideSectors;
    /// <summary>
    /// world.json's optional <c>Sectors</c>: which sector map the world's save was written with ("vanilla", "wide" or "x16-N"; frozen with the world, A3.4). Null when the
    /// member is absent, empty or not a string; otherwise its trimmed lower-case text, whatever it says (the sectors group validates it). Not part of <see cref="SameAs"/>.
    /// </summary>
    public readonly string? Sectors;

    /// <summary>
    /// Better Continents' "no edge" (Map Edge Drop-off = false; its Patcher patches the edge checks for a world of 1E30 m): the size the edge group (<see cref="EdgePatches.Edge"/>) is patched for in such a
    /// world, so the ship's push back, the kill zone, the water's edge, the wind and (on a world that applies the terrain keys) the heights' edge never come; each part reads it only while its own part is gone
    /// (<see cref="EdgePatches.ChecksSize"/>, <see cref="EdgePatches.HeightsSize"/>). Only that group ever holds it; a world's own size (<see cref="WorldSize.Current"/>) never is it.
    /// </summary>
    public static readonly WorldGeometry NoEdge = new(1E30f, VanillaEdgeSize, Unbounded.Yes);

    /// <summary>The marker of the unbounded constructor: its own type, so a call with a bool (<see cref="Vanilla"/>'s scaled layout) can never bind to it.</summary>
    private enum Unbounded { Yes }

    private WorldGeometry(float worldRadius, float edgeSize, Unbounded _)
    {
        WorldRadius = worldRadius;
        EdgeSize = edgeSize;
        TotalRadius = WorldRadius + EdgeSize;
        TotalSize = TotalRadius * 2f;
        ScaledLayout = false;
        LayoutRatio = 1.0;
        IsVanilla = false;
        WideSectors = false;
        Sectors = null;
    }

    public WorldGeometry(float worldRadius, float edgeSize, bool scaledLayout = true, string? sectors = null)
    {
        WorldRadius = Fit(worldRadius, MinWorldRadius, MaxWorldRadius, VanillaWorldRadius, null, null);
        EdgeSize = Fit(edgeSize, MinEdgeSize, MaxEdgeSize, VanillaEdgeSize, null, null);
        TotalRadius = WorldRadius + EdgeSize;
        TotalSize = TotalRadius * 2f;
        ScaledLayout = scaledLayout;
        LayoutRatio = scaledLayout ? WorldRadius / 10000.0 : 1.0;
        IsVanilla = WorldRadius == VanillaWorldRadius && EdgeSize == VanillaEdgeSize;
        WideSectors = TotalRadius > GameSectorReach;
        Sectors = NormalizeSectors(sectors);
    }

    // ---- making one -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A geometry from a radius and an edge, clamped to what a world can have (radius 2000 to 100000, edge 50 to 2000; NaN, infinity and nothing at
    /// all become 10000 and 500). <paramref name="note"/> is one summary line when anything was clamped or replaced ("WorldRadius 150000 -> 100000"),
    /// otherwise null. Nothing is logged.
    /// </summary>
    public static WorldGeometry Create(double radius, double edge, bool scaledLayout, out string? note, string? sectors = null)
    {
        var notes = new List<string>(2);
        float r = Fit(radius, MinWorldRadius, MaxWorldRadius, VanillaWorldRadius, "WorldRadius", notes);
        float e = Fit(edge, MinEdgeSize, MaxEdgeSize, VanillaEdgeSize, "EdgeSize", notes);
        note = notes.Count == 0 ? null : string.Join("; ", notes);
        return new WorldGeometry(r, e, scaledLayout, sectors);
    }

    /// <summary>
    /// The geometry in a world.json text. Never throws and never logs. Null or empty text is vanilla (note null); text that is not a JSON object is
    /// vanilla with the note "unreadable: why". A missing member is its default (10000 / 500 / scaled); a member that is not a number (WorldRadius,
    /// EdgeSize) is replaced by the default and a number out of range is clamped; a Layout that is not "scaled" or "vanilla" (any case) is "scaled".
    /// A <c>Sectors</c> member that is a string is kept (<see cref="Sectors"/>); anything else is null, with no note.
    /// <paramref name="note"/> is one line naming everything that was clamped or replaced, otherwise null.
    /// </summary>
    public static WorldGeometry FromJson(string? json, out string? note)
    {
        note = null;
        if (string.IsNullOrWhiteSpace(json))
            return Vanilla;
        try
        {
            if (JToken.Parse(json!.TrimStart('\uFEFF'), LoadSettings) is not JObject obj)
            {
                note = "unreadable: the text is not a JSON object";
                return Vanilla;
            }
            var notes = new List<string>(3);
            float r = Fit(Number(obj, "WorldRadius"), MinWorldRadius, MaxWorldRadius, VanillaWorldRadius, "WorldRadius", notes);
            float e = Fit(Number(obj, "EdgeSize"), MinEdgeSize, MaxEdgeSize, VanillaEdgeSize, "EdgeSize", notes);
            bool scaled = ReadLayout(obj, notes);
            var sectors = obj.GetValue("Sectors", StringComparison.OrdinalIgnoreCase);
            note = notes.Count == 0 ? null : string.Join("; ", notes);
            return new WorldGeometry(r, e, scaled, sectors != null && sectors.Type == JTokenType.String ? (string?)sectors : null);
        }
        catch (Exception ex)
        {
            note = "unreadable: " + FirstLine(ex.Message);
            return Vanilla;
        }
    }

    /// <summary>The canonical world.json text (invariant culture, trailing newline): <c>{ "WorldRadius": 20000, "EdgeSize": 500, "Layout": "scaled" }</c>, with <c>, "Sectors": "wide"</c> before the closing brace only when <see cref="Sectors"/> is set.</summary>
    public string ToJson() =>
        "{ \"WorldRadius\": " + WorldRadius.ToString("R", CultureInfo.InvariantCulture)
        + ", \"EdgeSize\": " + EdgeSize.ToString("R", CultureInfo.InvariantCulture)
        + ", \"Layout\": \"" + LayoutName + "\""
        + (Sectors == null ? "" : ", \"Sectors\": " + JsonConvert.ToString(Sectors))
        + " }\n";

    /// <summary>"scaled" or "vanilla": the world.json spelling of <see cref="ScaledLayout"/>.</summary>
    public string LayoutName => ScaledLayout ? LayoutScaled : LayoutVanilla;

    /// <summary>The same size with the layout switched (a scaled layout is only kept while the layout is applied: <see cref="WorldSize"/> passes the groups a vanilla layout when Expand World Size lays the world out).</summary>
    public WorldGeometry WithScaledLayout(bool scaled) => scaled == ScaledLayout ? this : new WorldGeometry(WorldRadius, EdgeSize, scaled, Sectors);

    /// <summary>The same size recording which sector map its save was written with (<see cref="Sectors"/>); this object when it already says so.</summary>
    public WorldGeometry WithSectors(string? sectors) =>
        NormalizeSectors(sectors) == Sectors ? this : new WorldGeometry(WorldRadius, EdgeSize, ScaledLayout, sectors);

    // ---- comparing ------------------------------------------------------------------------------------------------------

    /// <summary>The same radius, edge and layout (<see cref="Sectors"/> is not compared: nothing re-patches for it).</summary>
    public bool SameAs(WorldGeometry? other) =>
        other != null && WorldRadius.Equals(other.WorldRadius) && EdgeSize.Equals(other.EdgeSize) && ScaledLayout == other.ScaledLayout;

    public bool Equals(WorldGeometry? other) => SameAs(other);
    public override bool Equals(object? obj) => obj is WorldGeometry other && SameAs(other);
    public override int GetHashCode() => unchecked((WorldRadius.GetHashCode() * 397 ^ EdgeSize.GetHashCode()) * 397 ^ (ScaledLayout ? 1 : 0));

    /// <summary>"radius 20000 m + edge 500 m (scaled layout)": the line the Utilities tab shows and the logs repeat.</summary>
    public override string ToString() =>
        "radius " + WorldRadius.ToString("0.###", CultureInfo.InvariantCulture) + " m + edge " + EdgeSize.ToString("0.###", CultureInfo.InvariantCulture)
        + " m (" + LayoutName + " layout)";

    // ---- the layout's distances -----------------------------------------------------------------------------------------

    /// <summary>A vanilla distance (in metres) at this world's layout scale: <c>vanillaMetres * LayoutRatio</c>.</summary>
    public float Scaled(float vanillaMetres) => (float)(vanillaMetres * LayoutRatio);

    public double Scaled(double vanillaMetres) => vanillaMetres * LayoutRatio;

    // ---- the maps' span (Better Continents' maths, bit for bit) ---------------------------------------------------------

    /// <summary>A world coordinate as a map coordinate: 0 to 1 across TotalSize, clamped.</summary>
    public float Normalize(float x) => Mathf.Clamp(x / TotalSize + 0.5f, 0f, 1f);

    private static readonly Vector2 Half = Vector2.one * 0.5f;

    /// <summary>A map position (0 to 1) as a world position.</summary>
    public Vector2 NormalizedToWorld(Vector2 p) => (p - Half) * TotalSize;

    /// <summary>The base height past WorldRadius: down towards -0.2 at TotalRadius, and to -2 over the last 10 m (the edge the game's GetBaseHeight writes).</summary>
    public float DropOff(float height, float distance)
    {
        if (distance > WorldRadius)
        {
            float t = Utils.LerpStep(WorldRadius, TotalRadius, distance);
            height = Mathf.Lerp(height, -0.2f, t);
            var edge = TotalRadius - 10;
            if (distance > edge)
            {
                float t2 = Utils.LerpStep(edge, TotalRadius, distance);
                height = Mathf.Lerp(height, -2f, t2);
            }
        }
        return height;
    }

    // ---- internals ------------------------------------------------------------------------------------------------------

    // A hand-edited world.json may carry comments or repeat a member; neither makes the file unreadable (the last repeat wins).
    private static readonly JsonLoadSettings LoadSettings = new()
    {
        CommentHandling = CommentHandling.Ignore,
        LineInfoHandling = LineInfoHandling.Ignore,
        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Replace,
    };

    // A number that is not usable (missing is the default, silently; anything else that is not a number is named by Fit).
    private static double Number(JObject obj, string name)
    {
        var token = obj.GetValue(name, StringComparison.OrdinalIgnoreCase);
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            return MissingValue;
        switch (token.Type)
        {
            case JTokenType.Integer:
            case JTokenType.Float:
                return (double)token;
            case JTokenType.String:
                return double.TryParse((string?)token, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : double.NaN;
            default:
                return double.NaN;
        }
    }

    // A member that is not in the file: the default, with nothing to report. NaN would be reported, so a marker no real number can be.
    private const double MissingValue = double.MinValue;

    private static float Fit(double value, float min, float max, float fallback, string? name, List<string>? notes)
    {
        if (value == MissingValue)
            return fallback;
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            notes?.Add(name + " is not a number -> " + fallback.ToString(CultureInfo.InvariantCulture));
            return fallback;
        }
        if (value < min || value > max)
        {
            float clamped = value < min ? min : max;
            notes?.Add(name + " " + value.ToString("R", CultureInfo.InvariantCulture) + " -> " + clamped.ToString(CultureInfo.InvariantCulture));
            return clamped;
        }
        return (float)value;
    }

    private static bool ReadLayout(JObject obj, List<string> notes)
    {
        var token = obj.GetValue("Layout", StringComparison.OrdinalIgnoreCase);
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            return true;
        var text = token.Type == JTokenType.String ? ((string?)token ?? "").Trim() : token.ToString();
        if (string.Equals(text, LayoutScaled, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(text, LayoutVanilla, StringComparison.OrdinalIgnoreCase))
            return false;
        notes.Add("Layout \"" + text + "\" -> \"scaled\"");
        return true;
    }

    private static string? NormalizeSectors(string? text)
    {
        var trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed!.ToLowerInvariant();
    }

    private static string FirstLine(string text)
    {
        int end = text.IndexOfAny(new[] { '\r', '\n' });
        return end < 0 ? text : text.Substring(0, end);
    }
}
