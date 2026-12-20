// Derived from Better Continents 10 (LGPL-2.1): BetterContinentsSettings.ApplyVegetationMap / CheckVegetationMap / RevertVegetationMap.

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// <c>vegetationmap.png</c> and <c>vegetationmap.txt</c> (Better Continents 10's "Vegetationmap File"), the same picture and legend as the spawn map (<see cref="BcIndexedMap"/>), read by the host only:
/// <list type="bullet">
/// <item><c>+Plant</c>: decided once per zone at the zone's centre; every vegetation entry of that plant grows in every biome of the zone for that zone's placement (BetterVegetation sets the entry's biome
/// mask for the one <c>PlaceVegetation</c> call and puts it back);</item>
/// <item><c>-Plant</c>, and <c>none</c> for every plant not listed bare or with '+': decided per point, where the game tests the point's clear areas (the Director's vegetation entry seam, which knows which
/// entry is placing), so the borders are as sharp as the picture.</item>
/// </list>
/// Only for worlds created by 0.11.2 or later (<see cref="MapsWorldFlags.BcMaps"/>). The decisions are pure (names in, an answer out); thread safe once the legend's names are resolved.
/// </summary>
public sealed class VegetationMapData
{
    public BcIndexedMap Map { get; }
    public VegetationMapData(BcIndexedMap map) { Map = map; }

    /// <summary>Better Continents' <c>ApplyVegetationMap</c> for one entry: the plant is <c>+</c> at the zone's centre, so it grows in every biome of the zone.</summary>
    public bool EnablesInZone(float zoneCentreX, float zoneCentreZ, string? prefabName)
    {
        if (prefabName == null) return false;
        BcSpawnEntry? e = Map.EntryAt(zoneCentreX, zoneCentreZ);
        return e != null && e.HasEnabled(prefabName);
    }

    /// <summary>Better Continents' <c>CheckVegetationMap</c>: the plant must not stand at this point (<c>-Plant</c>, or <c>none</c> without it).</summary>
    public bool DisablesAt(float wx, float wz, string? prefabName)
    {
        if (prefabName == null) return false;
        BcSpawnEntry? e = Map.EntryAt(wx, wz);
        return e != null && e.HasDisabled(prefabName);
    }

    /// <summary>
    /// The vegetation map of a world from the square its maps cover, its picture (null: none) and its legend's text (null: no legend). <paramref name="allowed"/> is the world's <see cref="MapsWorldFlags.BcMaps"/>.
    /// Pure: bytes in, a map out.
    /// </summary>
    public static BcMapResult<VegetationMapData> Build(MapSquare square, byte[]? pictureBytes, string? legendText, bool allowed)
    {
        var r = new BcMapResult<VegetationMapData>();
        if (pictureBytes == null) return r;
        if (!allowed)
        {
            r.Text = $"{MapFiles.Vegetationmap} NOT USED: this world was made before BetterWorlds 0.11.2, so its plants grow as they always have";
            return r;
        }
        BcIndexedMap? map = BcIndexedMap.Load(pictureBytes, legendText, square, MapFiles.Vegetationmap, out string? problem, "Plants grow as the game decides.");
        if (map == null)
        {
            r.Problem = problem ?? $"{MapFiles.Vegetationmap} could not be read";
            r.Text = $"{MapFiles.Vegetationmap} UNREADABLE: plants grow as the game decides";
            return r;
        }
        r.Data = new VegetationMapData(map);
        r.Text = map.Describe() + (legendText == null ? $" (no {MapFiles.VegetationmapLegend}: only white's none)" : "");
        if (map.Legend.StopReason != null) r.Problem = $"{MapFiles.VegetationmapLegend}: {map.Legend.StopReason}";
        else if (map.Legend.Warnings.Count > 0) r.Problem = $"{MapFiles.VegetationmapLegend}: {map.Legend.Warnings[0]} (read as transparent black)";
        return r;
    }
}
