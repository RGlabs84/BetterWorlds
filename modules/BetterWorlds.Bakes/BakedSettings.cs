// Derived from Better Continents 10 (LGPL-2.1): the setting names, defaults, ranges and texts are BC10's "10 BetterContinents.BakedPlacements" group.

using System;
using BepInEx.Configuration;

namespace BetterWorlds.Bakes;

/// <summary>Which baked pieces cast shadows (the Shadows setting).</summary>
public enum BakedShadows
{
  /// <summary>LOD0 parts cast as their renderers say; the last LOD never casts.</summary>
  Near,
  /// <summary>Both cast: the game's own look (LOD1 starts inside the shadow distance).</summary>
  All,
  /// <summary>None cast.</summary>
  Off,
}

/// <summary>The vertex layout of the shadow proxies (the Shadow Proxy Format setting).</summary>
public enum BakedProxyFormat
{
  /// <summary>Position and normal as three floats each: 24 bytes a vertex.</summary>
  Plain,
  /// <summary>UNorm16 positions and SNorm8 normals: 12 bytes a vertex.</summary>
  Compact,
}

/// <summary>
/// Where the client and the server halves read their settings. The BepInEx entries of this plugin (config file com.wubarrk.betterworlds.bakes.cfg),
/// section "BakedPlacements"; all are read while the game runs and apply at once. An entry is null where the config is not bound (the offline
/// suite): every reader says <c>Entry?.Value ?? default</c>, or uses the helpers below.
/// </summary>
internal static class BakedSettings
{
  internal const string Section = "BakedPlacements";

  internal static ConfigEntry<int>? DrawDistance, LightCount, LightShadows, ProxyNearBudgetMB, GroundBudgetMB, KeptLayers;
  internal static ConfigEntry<float>? DrawScale, DetailScale, LightDistance, SeatDistance;
  internal static ConfigEntry<BakedShadows>? Shadows;
  internal static ConfigEntry<string>? Tints;
  internal static ConfigEntry<bool>? Diagnostics, ShadowProxies;
  internal static ConfigEntry<BakedProxyFormat>? ShadowProxyFormat;

  internal const int DefaultGroundBudgetMB = 192, DefaultKeptLayers = 10;

  // Binds every entry (the plugin's Awake). Static so the offline suite can bind exactly the sections, keys, defaults and ranges the game gets.
  internal static void Bind(ConfigFile config)
  {
    DrawDistance = config.Bind(Section, "Draw Distance", 4,
      new ConfigDescription("How many zones (64 m each) around the camera baked buildings are drawn: 4 is a block of 9 x 9 zones, which is what a town's buildings reach. Applies at once",
        new AcceptableValueRange<int>(1, 8)));
    DrawScale = config.Bind(Section, "Draw Scale", 1.5f,
      new ConfigDescription("How far baked pieces are drawn, as a multiple of where the game culls the same piece (which follows your level of detail setting: about 140 m for a stone wall on High). 1 is the game's own; more shows more of a town from afar, at the cost of frame rate. Applies at once",
        new AcceptableValueRange<float>(0.5f, 4f)));
    DetailScale = config.Bind(Section, "Detail Scale", 1f,
      new ConfigDescription("How far baked pieces keep their full detail, as a multiple of where the game switches the same piece to its simpler model (about 30 m for a stone wall on High). Applies at once",
        new AcceptableValueRange<float>(0.5f, 4f)));
    Shadows = config.Bind(Section, "Shadows", BakedShadows.All,
      "Which baked pieces cast shadows. Near: the pieces in full detail cast them and the simpler models farther out do not. All: both cast, as the game's own pieces do. Off: none cast. Every baked piece receives shadows. Applies at once");
    LightDistance = config.Bind(Section, "Light Distance", 90f,
      new ConfigDescription("How far from you (metres) a baked world's wall torches, braziers, fire pits and candles can burn: within it the Light Count nearest are each a real lit copy of its piece; every other one, near or far, is drawn unlit like any baked piece. 0 turns them all off (every one is drawn unlit). Applies at once",
        new AcceptableValueRange<float>(0f, 200f)));
    SeatDistance = config.Bind(Section, "Seat Distance", 12f,
      new ConfigDescription("How far from you (metres) a baked world's chairs, benches, stools and thrones are real, so that you can sit on them: within it each has its seat made, a few per frame; farther out it is only drawn. 0 turns the seats off. Applies at once",
        new AcceptableValueRange<float>(0f, 40f)));
    LightCount = config.Bind(Section, "Light Count", 24,
      new ConfigDescription("How many of a baked world's wall torches, braziers, fire pits and candles burn at once: the nearest to you within Light Distance, each a real lit copy of its piece with its flames, light and sound; every other one is drawn unlit like any baked piece, so none ever vanishes in the distance. Each burning light costs frame rate (a street of them can halve it), and fewer is faster. 0 = none burns. Applies at once",
        new AcceptableValueRange<int>(0, 128)));
    LightShadows = config.Bind(Section, "Light Shadows", 4,
      new ConfigDescription("How many of a baked world's lit copies (see Light Distance) cast shadows: the nearest to you, which keep their lights' shadows as the piece has them (the game's own point light shadow limit still applies to them); every other copy's light casts none. A shadow from a point light costs memory (12 to 48 MB each), and a graphics mod that allows every light shadows would otherwise give every torch near you one. 0 = no copy casts any. Applies at once",
        new AcceptableValueRange<int>(0, 32)));
    Tints = config.Bind(Section, "Tints", "",
      "Override the colours that a baked layer tints its pieces with: name=r,g,b pairs separated by semicolons, by the tint's name in the layer (a town's clay walls may be plaster, brick, sandstone and marble), for example \"plaster=1.65,1.58,1.48; brick=1.25,0.72,0.56\". Each colour multiplies the clay's grey texture (1 keeps it). Empty: the layer's own colours. Applies at once");
    Diagnostics = config.Bind(Section, "Diagnostics", false,
      "Writes, once for each kind of baked piece, the materials it is drawn with (shader, texture, colour) to the log");
    ShadowProxies = config.Bind(Section, "Shadow Proxies", true,
      "Draws each baked zone's shadow casters as one merged shadow-only mesh instead of thousands of instanced pieces. This is what takes a big town from 14 ms to 3 ms a frame at the acceptance view; off, every piece casts its own shadow (correct, slower). The environment variable BC_SHADOW_PROXIES=0 also turns it off, for a test driver. Takes effect at once");
    ShadowProxyFormat = config.Bind(Section, "Shadow Proxy Format", BakedProxyFormat.Plain,
      "Plain keeps the proxies' position and normal as three floats each (24 bytes a vertex, about 610 MB for the densest town view); Compact packs them in 12 bytes (about 351 MB) with a small shading error on far casters. The environment variable BC_SHADOW_PROXY_FORMAT=compact also selects Compact. Applies to proxies made after the change");
    ProxyNearBudgetMB = config.Bind(Section, "Shadow Proxy Near Budget MB", 0,
      new ConfigDescription("Graphics memory the near shadow proxies may take (MB). 0 = automatic: 640 for Plain, 320 for Compact. Otherwise 64 to 2048. Takes effect at once",
        new AcceptableValueRange<int>(0, 2048)));
    GroundBudgetMB = config.Bind(Section, "Ground Budget MB", DefaultGroundBudgetMB,
      new ConfigDescription("Memory the layer's decoded 1 m ground may take (MB), on the server and on every client. A zone's ground is 12.7 KB, so the default holds about 15,000 zones; a layer with more keeps the rest compressed and decodes it on demand through a small cache. Takes effect when a world loads",
        new AcceptableValueRange<int>(32, 2048)));
    KeptLayers = config.Bind(Section, "Kept Layers", DefaultKeptLayers,
      new ConfigDescription("How many earlier layers a world keeps in its bake folder (worlds/<name>_<uid>/bake) so that 'bw_bake undo' and 'bw_bake load' of a kept file can go back: the newest N",
        new AcceptableValueRange<int>(1, 50)));
  }

  // ---- values with the environment overrides applied -------------------------------------------------------------------------------

  internal static bool ShadowProxiesOn => Environment.GetEnvironmentVariable("BC_SHADOW_PROXIES") != "0" && (ShadowProxies?.Value ?? true);

  internal static bool ProxyCompact =>
    string.Equals(Environment.GetEnvironmentVariable("BC_SHADOW_PROXY_FORMAT"), "compact", StringComparison.OrdinalIgnoreCase)
    || (ShadowProxyFormat?.Value ?? BakedProxyFormat.Plain) == BakedProxyFormat.Compact;

  /// <summary>The near shadow proxies' budget in bytes: the setting, or 640 MiB (Plain) / 320 MiB (Compact) when it is 0.</summary>
  internal static long ProxyNearBudgetBytes
  {
    get
    {
      int mb = ProxyNearBudgetMB?.Value ?? 0;
      if (mb <= 0)
        mb = ProxyCompact ? 320 : 640;
      return mb * 1024L * 1024L;
    }
  }

  /// <summary>The ground budget in bytes (at least 32 MiB).</summary>
  internal static long GroundBudgetBytes => Math.Max(32, GroundBudgetMB?.Value ?? DefaultGroundBudgetMB) * 1024L * 1024L;

  /// <summary>How many earlier layers a world keeps (1 to 50).</summary>
  internal static int KeptLayerCount => Math.Max(1, Math.Min(50, KeptLayers?.Value ?? DefaultKeptLayers));
}
