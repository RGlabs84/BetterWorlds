using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// Two things a release server's log did not say when a location goes missing (0.11.2):
///  - why a location the generator was asked to place placed none. The game counts why it refused each candidate (errorBiomeArea, errorLocationInZone and the rest) but prints
///    the counts only in a development build, so <see cref="PlacementReportPatch"/> reads them from the generator's state machine when it finishes a location;
///  - a location whose distance window from the centre (times the layout ratio, as the Director's layout patch reads it) reaches past the world radius: said once when
///    generation starts (<see cref="CheckDistanceWindows"/>).
/// Logging only: nothing here changes what is placed.
/// </summary>
internal static class PlacementReport
{
    /// <summary>The fields of the generator's state machine: the C# compiler keeps a parameter under its own name and a local as "&lt;name&gt;5__N".</summary>
    private sealed class MachineFields
    {
        internal FieldInfo? Location, Placed;
        internal readonly List<KeyValuePair<string, FieldInfo>> Errors = new List<KeyValuePair<string, FieldInfo>>();
    }

    private static readonly Dictionary<Type, MachineFields> Fields = new Dictionary<Type, MachineFields>();
    private static bool loggedShape;

    private static MachineFields FieldsOf(Type machine)
    {
        if (Fields.TryGetValue(machine, out MachineFields f)) return f;
        f = new MachineFields();
        foreach (FieldInfo field in AccessTools.GetDeclaredFields(machine))
        {
            string name = LocalName(field.Name);
            if (field.Name == "location" && field.FieldType == typeof(ZoneSystem.ZoneLocation)) f.Location = field;
            else if (name == "placed" && field.FieldType == typeof(int)) f.Placed = field;
            else if (name.StartsWith("error", StringComparison.Ordinal) && name.Length > 5 && field.FieldType == typeof(int)) f.Errors.Add(new KeyValuePair<string, FieldInfo>(name, field));
        }
        Fields[machine] = f;
        return f;
    }

    /// <summary>"&lt;errorBiome&gt;5__6" gives "errorBiome"; any other name is returned as it is.</summary>
    internal static string LocalName(string field)
    {
        if (field.Length < 3 || field[0] != '<') return field;
        int end = field.IndexOf('>');
        return end > 1 ? field.Substring(1, end - 1) : field;
    }

    /// <summary>
    /// Called when the generator's state machine for one location has finished. A location that was to be placed (enabled, a count above 0 after quantityScale, the default-location
    /// skip and defaultLocationQuantities) and placed none gets one warning with the game's own refusal counts.
    /// </summary>
    internal static void Finished(object machine)
    {
        try
        {
            if (machine == null) return;
            MachineFields f = FieldsOf(machine.GetType());
            if (f.Location == null || f.Placed == null || f.Errors.Count == 0)
            {
                if (!loggedShape)
                {
                    loggedShape = true;
                    LocationFilterEngine.Log?.LogWarning("[BetterLocations] The location generator's state machine no longer has the expected 'location', 'placed' and 'error...' fields: a location that places none is not explained in the log.");
                }
                return;
            }
            if (!(f.Location.GetValue(machine) is ZoneSystem.ZoneLocation location) || !location.m_enable || location.m_quantity <= 0) return;
            if ((int)f.Placed.GetValue(machine) > 0) return;
            var counts = new List<KeyValuePair<string, int>>(f.Errors.Count);
            foreach (KeyValuePair<string, FieldInfo> e in f.Errors) counts.Add(new KeyValuePair<string, int>(e.Key, (int)e.Value.GetValue(machine)));
            string name = !string.IsNullOrEmpty(location.m_prefabName) ? location.m_prefabName : (location.m_prefab.name ?? "?");
            LocationFilterEngine.Log?.LogWarning($"[BetterLocations] {name} placed 0 of {location.m_quantity}. {Describe(location)}. The game's refusals: {Counts(counts)}.");
        }
        catch (Exception ex)
        {
            if (loggedShape) return;
            loggedShape = true;
            LocationFilterEngine.Log?.LogWarning($"[BetterLocations] The refusal counts of a location that placed none could not be read ({ex.GetType().Name}: {ex.Message}); generation goes on.");
        }
    }

    /// <summary>The counts, biggest first; the ones at 0 are summed up as a list of names so the line stays short.</summary>
    internal static string Counts(IList<KeyValuePair<string, int>> counts)
    {
        var sb = new StringBuilder();
        foreach (KeyValuePair<string, int> c in counts.Where(c => c.Value > 0).OrderByDescending(c => c.Value))
            sb.Append(sb.Length > 0 ? ", " : "").Append(c.Key).Append(' ').Append(c.Value.ToString("N0"));
        string[] zero = counts.Where(c => c.Value <= 0).Select(c => c.Key).ToArray();
        if (sb.Length == 0) sb.Append("none (the generator found no candidate point for its biomes)");
        if (zero.Length > 0) sb.Append(" (0: ").Append(string.Join(", ", zero)).Append(')');
        return sb.ToString();
    }

    private static string Describe(ZoneSystem.ZoneLocation l)
    {
        double ratio = WindowRatio();
        string window = l.m_maxDistance > 0f ? $"{l.m_minDistance * ratio:0}..{l.m_maxDistance * ratio:0} m" : $"from {l.m_minDistance * ratio:0} m";
        return $"Biome {l.m_biome}, area {l.m_biomeArea}, distance from the centre {window} (world radius {WorldSize.Current.WorldRadius:0} m), altitude {l.m_minAltitude:0.#}..{l.m_maxAltitude:0.#}" +
               (l.m_inForest ? $", forest {l.m_forestTresholdMin:0.##}..{l.m_forestTresholdMax:0.##}" : "");
    }

    /// <summary>What the Director's layout patch multiplies the distances by: the layout ratio, unless Expand World Data gives the locations their distances.</summary>
    private static double WindowRatio() => WorldSize.ExpandWorldDataInstalled ? 1.0 : WorldSize.Current.LayoutRatio;

    /// <summary>Where a distance window lies against the world: inside it, partly past the radius, or wholly past it (nothing on land can be placed).</summary>
    internal enum WindowFit { Inside, PastRadius, Beyond }

    /// <summary>
    /// The window [min, max] x ratio against <paramref name="worldRadius"/> (a max of 0 is no maximum, as in the game). Beyond: the minimum is at or past the radius;
    /// PastRadius: the maximum is past it.
    /// </summary>
    internal static WindowFit Fit(float minDistance, float maxDistance, double ratio, double worldRadius)
    {
        if (minDistance * ratio >= worldRadius) return WindowFit.Beyond;
        if (maxDistance > 0f && maxDistance * ratio > worldRadius) return WindowFit.PastRadius;
        return WindowFit.Inside;
    }

    /// <summary>
    /// Once per generation, after the counts are final: the locations to be placed whose window reaches past the world radius, in at most two warnings. Not with Expand World Data,
    /// which gives the locations their own distances.
    /// </summary>
    internal static void CheckDistanceWindows(IEnumerable<ZoneSystem.ZoneLocation>? locations)
    {
        try
        {
            if (locations == null || WorldSize.ExpandWorldDataInstalled) return;
            WorldGeometry world = WorldSize.Current;
            double ratio = world.LayoutRatio;
            var beyond = new List<string>();
            var past = new List<string>();
            foreach (ZoneSystem.ZoneLocation l in locations)
            {
                if (l == null || !l.m_enable || l.m_quantity <= 0) continue;
                string name = !string.IsNullOrEmpty(l.m_prefabName) ? l.m_prefabName : "?";
                switch (Fit(l.m_minDistance, l.m_maxDistance, ratio, world.WorldRadius))
                {
                    case WindowFit.Beyond: beyond.Add($"{name} (from {l.m_minDistance * ratio:0} m)"); break;
                    case WindowFit.PastRadius: past.Add($"{name} ({l.m_minDistance * ratio:0}..{l.m_maxDistance * ratio:0} m)"); break;
                }
            }
            string scaled = Math.Abs(ratio - 1.0) < 1e-9 ? "the game's own distances (the layout is not scaled)" : $"their distances x{ratio:0.###} (the layout ratio)";
            if (beyond.Count > 0)
                LocationFilterEngine.Log?.LogWarning($"[BetterLocations] {beyond.Count} location(s) start at or past the world radius ({world.WorldRadius:0} m) with {scaled}, so none can be placed on land: {List(beyond)}.");
            if (past.Count > 0)
                LocationFilterEngine.Log?.LogWarning($"[BetterLocations] {past.Count} location(s) have a distance window that reaches past the world radius ({world.WorldRadius:0} m) with {scaled}; the part past it is the edge ocean: {List(past)}.");
        }
        catch (Exception ex)
        {
            LocationFilterEngine.Log?.LogWarning($"[BetterLocations] The distance windows could not be checked ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private static string List(List<string> names) => string.Join(", ", names.Take(20)) + (names.Count > 20 ? $", and {names.Count - 20} more" : "");
}

/// <summary>
/// A postfix on the state machine of <c>ZoneSystem.GenerateLocationsTimeSliced(ZoneLocation, Stopwatch, ZPackage)</c> (one location's placement): when it has finished
/// (MoveNext returns false; it also returns true at each time slice), <see cref="PlacementReport.Finished"/> reads its counts. Logging only.
/// </summary>
[HarmonyPatch]
public static class PlacementReportPatch
{
    private static MethodBase? TargetMethod()
        => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(ZoneSystem), "GenerateLocationsTimeSliced", new[] { typeof(ZoneSystem.ZoneLocation), typeof(Stopwatch), typeof(ZPackage) }));

    [HarmonyPostfix]
    public static void Postfix(object __instance, bool __result)
    {
        if (!__result) PlacementReport.Finished(__instance);
    }
}
