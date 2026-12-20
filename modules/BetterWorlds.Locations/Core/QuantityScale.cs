using System;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Locations.Core;

/// <summary>How <c>quantityScale</c> in better_locations_config.json is read.</summary>
internal enum QuantityMode
{
    /// <summary>"area" (the default): ordinary locations are multiplied by the world's area ratio, (layout ratio) squared, at most 100.</summary>
    Area = 0,
    /// <summary>"vanilla": the game's own counts.</summary>
    Vanilla = 1,
    /// <summary>A number: ordinary locations are multiplied by exactly that (0.1 to 100).</summary>
    Number = 2,
}

/// <summary>The value of <c>quantityScale</c>: "area", "vanilla" or a number.</summary>
internal readonly struct QuantitySetting
{
    public QuantityMode Mode { get; }
    /// <summary>The factor of <see cref="QuantityMode.Number"/> (1 for the other modes).</summary>
    public double Number { get; }

    public QuantitySetting(QuantityMode mode, double number = 1.0) { Mode = mode; Number = number; }

    public static readonly QuantitySetting Default = new QuantitySetting(QuantityMode.Area);

    /// <summary>What the file holds: the string "area" or "vanilla", or the number.</summary>
    public JToken ToToken()
        => Mode == QuantityMode.Area ? new JValue("area")
         : Mode == QuantityMode.Vanilla ? new JValue("vanilla")
         : new JValue(Number);

    public override string ToString()
        => Mode == QuantityMode.Area ? "area" : Mode == QuantityMode.Vanilla ? "vanilla" : Number.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// Location quantities for big worlds (pure rules; the game side is <see cref="QuantityScaler"/>). Vanilla places a fixed number of each location in a 20 km disc, so a 100 km world
/// would be empty of them. <c>quantityScale</c> multiplies the count of ordinary locations by the world's area; prioritised, unique and boss locations keep the game's counts
/// (one Eikthyr altar set, one Haldor, one start temple, whatever the size).
///
/// How it meets the rest of Locations:
///  - Seeding: a seed is registered through the game's own RegisterLocation after the counts are scaled, so it counts as ONE of the scaled number (a handful of seeds of an ordinary location in
///    a 100 km world is 5 of 10,000, and the game still places the other 9,995). A seed of a boss, unique or prioritised location counts toward the game's own count, as before.
///  - The placement filter: it drops a candidate and the game counts it as placed, so it removes the same share of a hundred times more candidates. It protects locations that are small in the GAME
///    (count 12 or less) from the filter, however many scaling made of them: <see cref="QuantityScaler.VanillaQuantity"/>.
///  - Placement attempts: the game stops a location after 12,000 tries (60,000 if prioritised), however many are missing; a scaled location gets that many times the factor (a transpiler on the
///    generator, see <see cref="Patches.LocationAttemptsPatch"/>), so a location the game could place in its disc can be placed in a world of any size.
///  - Where: the generator's 10 km placement range and each location's distances from the centre are scaled by the layout group (Geometry-Layout); with the layout "vanilla" they stay at 10 km, so
///    "area" is then 1.
/// </summary>
internal static class QuantityScale
{
    /// <summary>The most any location's count is multiplied by (the "area" mode stops here, and so does a number).</summary>
    public const double MaxFactor = 100.0;
    /// <summary>The least a number may be; below it the file's value is raised to it. (The "area" mode of a world smaller than vanilla goes below this: a 2 km world has 4 % of the area.)</summary>
    public const double MinNumber = 0.1;
    /// <summary>A location's count after scaling never exceeds this.</summary>
    public const int MaxQuantity = 1000000;
    /// <summary>The most placement attempts a location gets (vanilla: 12,000, or 60,000 for a prioritised one).</summary>
    public const int MaxAttempts = 20000000;

    /// <summary>
    /// Reads the file's value. null or a missing key is the default ("area"). A number is clamped to 0.1..100 (a numeric string is a number); "area" and "vanilla" are matched
    /// without regard to case and surrounding blanks. Anything else (other text, a bool, a list, NaN, an infinity) is the default and counts as <paramref name="invalid"/>.
    /// <paramref name="clamped"/> is set when a number was moved into range.
    /// </summary>
    public static QuantitySetting Parse(JToken? token, out bool clamped, out bool invalid)
    {
        clamped = false;
        invalid = false;
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return QuantitySetting.Default;
        if (token.Type == JTokenType.String)
        {
            string s = ((string?)token ?? "").Trim();
            if (s.Equals("area", StringComparison.OrdinalIgnoreCase)) return QuantitySetting.Default;
            if (s.Equals("vanilla", StringComparison.OrdinalIgnoreCase)) return new QuantitySetting(QuantityMode.Vanilla);
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double fromText)) return FromNumber(fromText, out clamped, out invalid);
            invalid = true;
            return QuantitySetting.Default;
        }
        if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            return FromNumber((double)token, out clamped, out invalid);
        invalid = true;
        return QuantitySetting.Default;
    }

    private static QuantitySetting FromNumber(double v, out bool clamped, out bool invalid)
    {
        clamped = false;
        invalid = false;
        if (double.IsNaN(v) || double.IsInfinity(v)) { invalid = true; return QuantitySetting.Default; }
        double c = v < MinNumber ? MinNumber : (v > MaxFactor ? MaxFactor : v);
        clamped = c != v;
        return new QuantitySetting(QuantityMode.Number, c);
    }

    /// <summary>
    /// The "area" factor of a world whose layout is <paramref name="layoutRatio"/> times vanilla's (WorldRadius / 10000 for the scaled layout, 1 when the layout is vanilla's, which also leaves the
    /// locations inside the old 10 km): its square, at most <see cref="MaxFactor"/>. Not a number, or not above 0, gives 1.
    /// </summary>
    public static double AreaFactor(double layoutRatio)
    {
        if (double.IsNaN(layoutRatio) || double.IsInfinity(layoutRatio) || layoutRatio <= 0.0) return 1.0;
        double f = layoutRatio * layoutRatio;
        return f > MaxFactor ? MaxFactor : f;
    }

    /// <summary>
    /// The factor ordinary locations are multiplied by. 1 for "vanilla", and for every mode while Expand World Data is installed (it gives the locations their own counts at the world's size).
    /// </summary>
    public static double Factor(QuantitySetting setting, double layoutRatio, bool expandWorldData)
    {
        if (expandWorldData) return 1.0;
        switch (setting.Mode)
        {
            case QuantityMode.Vanilla: return 1.0;
            case QuantityMode.Number: return setting.Number < MinNumber ? MinNumber : (setting.Number > MaxFactor ? MaxFactor : setting.Number);
            default: return AreaFactor(layoutRatio);
        }
    }

    /// <summary>A count after scaling: rounded to the nearest whole (halves up), never below 1 for a location the game places at all, never above <see cref="MaxQuantity"/>. A count of 0 or less is left alone.</summary>
    public static int Scaled(int vanilla, double factor)
    {
        if (vanilla <= 0) return vanilla;
        if (double.IsNaN(factor) || factor <= 0.0) return vanilla;
        double v = Math.Floor(vanilla * factor + 0.5);
        if (v < 1.0) v = 1.0;
        if (v > MaxQuantity) v = MaxQuantity;
        return (int)v;
    }

    /// <summary>The placement attempts of a location whose count was multiplied by <paramref name="factor"/>: the game's number times it (the game stops after 12,000 tries however many are still missing).</summary>
    public static int Attempts(int vanillaAttempts, double factor)
    {
        if (vanillaAttempts <= 0 || double.IsNaN(factor) || factor <= 1.0) return vanillaAttempts;
        double v = Math.Floor(vanillaAttempts * factor + 0.5);
        return v >= MaxAttempts ? MaxAttempts : (int)v;
    }

    /// <summary>
    /// Whether a location's count is scaled: one the game places (enabled, count above 0) that is not unique, not prioritised (every boss altar is), not placed from the centre outward
    /// (the start temple) and not one of the named boss, vendor and start locations. Those keep the game's count.
    /// </summary>
    public static bool IsOrdinary(bool enabled, int vanillaQuantity, bool unique, bool prioritized, bool centerFirst, string? prefabName)
    {
        if (!enabled || vanillaQuantity <= 0) return false;
        if (unique || prioritized || centerFirst) return false;
        return !IsNamedFixed(prefabName);
    }

    // (The flags already say it for every one of these in the 1.0.15 game data; the names are what a location list that someone edited keeps right.)
    private static readonly string[] Fixed =
    {
        "Eikthyrnir", "GDKing", "Bonemass", "Dragonqueen", "GoblinKing", "FaderLocation", "Mistlands_DvergrBossEntrance1",
        "StartTemple", "Vendor_BlackForest", "Hildir_camp", "BogWitch_Camp",
    };

    internal static bool IsNamedFixed(string? prefabName)
    {
        if (string.IsNullOrEmpty(prefabName)) return false;
        for (int i = 0; i < Fixed.Length; i++)
            if (string.Equals(Fixed[i], prefabName, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
