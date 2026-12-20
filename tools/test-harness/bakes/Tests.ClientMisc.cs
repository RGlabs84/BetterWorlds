// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-07 for baked placements (0.10.4); adapted for BetterWorlds.Bakes.
//
// The rest of the client renderer's offline checks (slice C): the placeholder of the zone hold, the settings of the baked placements section, and the small
// distance helper of the lit copies. Nothing here is tested in game.
//
// Changed for BetterWorlds: the ground paint (ClientPaintTest) is not here: BakedPaint is Bakes-Core's / the roads design's file (Paint/BakedPaint.cs, not in the
// repo yet; the staging stub has no Register, Cell or Paint), so its test goes with it. The settings are no longer declared by a SettingsSchema (group 10, scope
// Live) but bound by BakedSettings.Bind on the plugin's own BepInEx config, in the section BakedPlacements, so ClientSettingsTest checks that binding.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BetterWorlds.Bakes;
using UnityEngine;

namespace BakesHarness;

internal static partial class Tests
{
  // The plugin's settings bound to a config file of this run's own (BakedSettings.Bind, as the plugin's Awake does), and put back as they were when it is disposed (null
  // everywhere else in the suite: the readers say Entry?.Value ?? default).
  private sealed class ClientConfig : IDisposable
  {
    private static readonly FieldInfo[] Entries = typeof(BakedSettings).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
      .Where(f => typeof(ConfigEntryBase).IsAssignableFrom(f.FieldType)).ToArray();
    private static int made;

    private readonly object[] before;
    public readonly ConfigFile File;

    public ClientConfig(string name)
    {
      before = Entries.Select(f => f.GetValue(null)).ToArray();
      foreach (var f in Entries)
        f.SetValue(null, null);
      File = new ConfigFile(Path.Combine(Work, $"baked-{name}-{++made}.cfg"), true);
      BakedSettings.Bind(File);
    }

    /// <summary>The keys in the order they were bound.</summary>
    public List<string> Keys => File.Keys.Select(k => k.Key).ToList();

    public void Dispose()
    {
      for (int i = 0; i < Entries.Length; i++)
        Entries[i].SetValue(null, before[i]);
    }
  }

  // The range a setting accepts, or null.
  private static (T Min, T Max)? ClientRangeOf<T>(ConfigEntry<T> entry) where T : IComparable =>
    entry?.Description.AcceptableValues is AcceptableValueRange<T> range ? (range.MinValue, range.MaxValue) : null;

  // The zone hold's placeholder looks like what ZoneSystem reads of a ZDO (a type and a sector) and is taken out of the game's list by reference.
  private static void ClientHoldTest()
  {
    Section("client: the zone hold");
    var zone = new ZoneKey(-3, 7);
    // (a ZDO's constructor calls into the engine for its rotation: the harness makes one without it)
    ZDO Make(ZoneKey where, ZDOID? uid)
    {
      var zdo = (ZDO)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ZDO));
      zdo.Init();
      typeof(ZDO).GetField("m_position", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(zdo, where.Centre);
      zdo.Type = ZDO.ObjectType.Solid;
      if (uid is { } id)
        zdo.m_uid = id;
      return zdo;
    }
    var hold = Make(zone, null);
    C(hold.GetSector() == zone.ToVector2s() && hold.Type == ZDO.ObjectType.Solid && !hold.Created && hold.IsValid() && hold.m_uid == ZDOID.None, "a placeholder is a Solid ZDO in the zone's sector, with no id");
    // the game's loading list: LocationProxy's real ZDOs and ours, in one zone
    var other = Make(zone, new ZDOID(1234L, 5u));
    var loading = new Dictionary<Vector2s, List<ZDO>> { [zone.ToVector2s()] = [other, hold] };
    // ZDO equality is by id: the placeholder has none, so List.Remove would be a gamble; by reference it is not
    BakedZoneHold.Remove(loading, zone.ToVector2s(), hold);
    C(loading.Count == 1 && loading[zone.ToVector2s()].Count == 1 && ReferenceEquals(loading[zone.ToVector2s()][0], other), "the placeholder goes and whatever else holds the zone stays");
    BakedZoneHold.Remove(loading, zone.ToVector2s(), hold);
    C(loading.Count == 1 && loading[zone.ToVector2s()].Count == 1, "taking it out again changes nothing");
    var last = new Dictionary<Vector2s, List<ZDO>> { [zone.ToVector2s()] = [hold] };
    BakedZoneHold.Remove(last, zone.ToVector2s(), hold);
    C(last.Count == 0, "the zone's entry goes with the last holder (the game indexes the list without looking)");
    BakedZoneHold.Remove(last, zone.ToVector2s(), hold);
    C(last.Count == 0, "a zone that is not held is not an error");
    // what ZoneSystem.IsZoneReadyForType reads: a lower type waits while the placeholder stands
    var types = new[] { ZDO.ObjectType.Default, ZDO.ObjectType.Prioritized, ZDO.ObjectType.Solid, ZDO.ObjectType.Terrain };
    C(types.Select(t => (int)t < (int)hold.Type).SequenceEqual([true, true, false, false]), "creatures and items (Default, Prioritized) wait for a Solid hold; floors and terrain do not");
  }

  // The settings of the baked placements section: their place, keys, defaults and ranges; and that they bind into the config.
  private static void ClientSettingsTest()
  {
    Section("client: the settings of the baked placements section");
    using var config = new ClientConfig("settings");
    var keys = config.Keys;
    C(BakedSettings.Section == "BakedPlacements" && keys.Count >= 10 && config.File.Keys.All(k => k.Section == "BakedPlacements"), "the baked placements settings are bound in the section BakedPlacements, and in no other");
    C(keys.Take(10).SequenceEqual(["Draw Distance", "Draw Scale", "Detail Scale", "Shadows", "Light Distance", "Seat Distance", "Light Count", "Light Shadows", "Tints", "Diagnostics"]), "Draw Distance, Draw Scale, Detail Scale, Shadows, Light Distance, Seat Distance, Light Count, Light Shadows, Tints and Diagnostics come first, in that order: " + string.Join(", ", keys));
    C(keys.Skip(10).OrderBy(k => k).SequenceEqual(new[] { "Ground Budget MB", "Kept Layers", "Shadow Proxies", "Shadow Proxy Format", "Shadow Proxy Near Budget MB" }), "and BetterWorlds adds Shadow Proxies, Shadow Proxy Format, Shadow Proxy Near Budget MB, Ground Budget MB and Kept Layers: " + string.Join(", ", keys.Skip(10)));
    C(BakedSettings.DrawDistance is { Value: 4 } && BakedSettings.DrawScale.Value == 1.5f && BakedSettings.DetailScale.Value == 1f && BakedSettings.Shadows.Value == BakedShadows.All
      && BakedSettings.LightDistance.Value == 90f && BakedSettings.SeatDistance.Value == 12f && BakedSettings.LightCount.Value == 24 && BakedSettings.LightShadows.Value == 4
      && BakedSettings.Tints.Value == "" && BakedSettings.Diagnostics.Value == false,
      "the defaults: 4 zones, 1.5, 1, All (until the probe says), 90 m, 12 m, 24 lit copies, 4 with shadows, no tints, no diagnostics");
    C((int)BakedSettings.DrawDistance.DefaultValue == 4 && (float)BakedSettings.DrawScale.DefaultValue == 1.5f && (BakedShadows)BakedSettings.Shadows.DefaultValue == BakedShadows.All
      && (int)BakedSettings.LightCount.DefaultValue == 24 && (int)BakedSettings.LightShadows.DefaultValue == 4 && (string)BakedSettings.Tints.DefaultValue == "" && (bool)BakedSettings.Diagnostics.DefaultValue == false,
      "(and they are the entries' declared defaults, not only their first values)");
    C(ClientRangeOf(BakedSettings.DrawDistance) is (1, 8) && ClientRangeOf(BakedSettings.DrawScale) is (0.5f, 4f) && ClientRangeOf(BakedSettings.DetailScale) is (0.5f, 4f)
      && ClientRangeOf(BakedSettings.LightDistance) is (0f, 200f) && ClientRangeOf(BakedSettings.SeatDistance) is (0f, 40f) && ClientRangeOf(BakedSettings.LightCount) is (0, 128)
      && ClientRangeOf(BakedSettings.LightShadows) is (0, 32),
      "the ranges: 1 to 8 zones, 0.5 to 4, 0.5 to 4, 0 to 200 m, 0 to 40 m, 0 to 128 lit copies, 0 to 32 with shadows");
    // what BetterWorlds adds: the shadow proxies, the ground budget and the kept layers
    C(BakedSettings.ShadowProxies.Value && BakedSettings.ShadowProxyFormat.Value == BakedProxyFormat.Plain && BakedSettings.ProxyNearBudgetMB.Value == 0 && BakedSettings.GroundBudgetMB.Value == 192
      && BakedSettings.KeptLayers.Value == 10 && ClientRangeOf(BakedSettings.ProxyNearBudgetMB) is (0, 2048) && ClientRangeOf(BakedSettings.GroundBudgetMB) is (32, 2048) && ClientRangeOf(BakedSettings.KeptLayers) is (1, 50),
      "the settings BetterWorlds adds: proxies on, Plain, automatic near budget (0 to 2048), ground budget 192 (32 to 2048), 10 kept layers (1 to 50)");
    C(BakedSettings.DrawDistance.Definition.Section == "BakedPlacements" && BakedSettings.Shadows.Description.Description.Contains("Near"), "in the section BakedPlacements, with their descriptions");
    BakedSettings.Shadows.Value = BakedShadows.Near;
    C(BakedSettings.Shadows.Value == BakedShadows.Near, "a value can be changed");
    // the readers with no config bound (the rest of this suite): their defaults
    config.Dispose();
    C(BakedSettings.DrawDistance == null && BakedSettings.LightCount == null && BakedSettings.Shadows == null, "with the config gone the entries are null again, and the readers use their defaults");
  }

  private static void ClientCopiesTest()
  {
    Section("client: lit copies and seats");
    var box = new float[] { 0, 0, 0, 10, 10, 10 };
    C(BakedCopies.SqrDistance(box, new Vector3(5, 5, 5)) == 0f && BakedCopies.SqrDistance(box, new Vector3(13, 5, 5)) == 9f && BakedCopies.SqrDistance(box, new Vector3(-3, 14, 5)) == 25f,
      "the distance to the box of a zone's copies is 0 inside it and the distance to its nearest face or corner outside");
    C(BakedCopies.LightHysteresis == 20f && BakedCopies.SeatHysteresis == 3f && BakedCopies.LightsPerFrame == 4 && BakedCopies.SeatsPerFrame == 6, "a lit copy goes 20 m past where it came and 4 are made a frame; a seat 3 m and 6 a frame");
  }
}
