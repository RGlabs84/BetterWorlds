// The in-game scenarios' template maps (ingame/make-templates.py) are read by BetterLands' real loader, and the pixels land where INGAME-LAB.md says they do.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Director.Core.Maps;
using BetterWorlds.Lands.Core;

namespace BuHarness;

internal static partial class Tests
{
  public static void Templates_InGameFixtureTest()
  {
    Section("in-game templates: make-templates.py writes a biomemap.png and biomemap_names.json that BetterLands reads, painted where INGAME-LAB.md says");
    string repo = typeof(Tests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
      .Cast<System.Reflection.AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
    string script = Path.Combine(repo, "tools", "test-harness", "biomeupgrade", "ingame", "make-templates.py");
    string dir = Dir("templates");
    var p = Process.Start(new ProcessStartInfo("python3", $"-I \"{script}\" \"{dir}\"") { RedirectStandardOutput = true, UseShellExecute = false });
    p.WaitForExit();
    C(p.ExitCode == 0 && File.Exists(Path.Combine(dir, "biomemap.png")) && File.Exists(Path.Combine(dir, "biomemap_names.json")), "the script ran and wrote both files");
    var legend = EwdBiomeLegend.Parse(File.ReadAllText(Path.Combine(dir, "biomemap_names.json")), BiomeMapDataFacade.IsReserved, out string err);
    C(err == null && legend.Entries.Count == 1 && legend.Entries[0].Name == "wastes" && legend.Entries[0].Rgb == WastesRgb && legend.Warnings.Count == 0, "the legend parses: one entry, wastes, (217, 153, 64), no warning");
    byte[] png = File.ReadAllBytes(Path.Combine(dir, "biomemap.png"));
    bool ok = MapLoader.Classified(png, "biomemap.png", BiomeMapData.ClassifierFor(legend), out var ids, out var alts, out string problem);
    C(ok && ids != null && problem == null, "BetterLands' loader (MapLoader.Classified) reads it: " + problem);
    if (!ok || ids == null) return;
    var map = BiomeMapData.FromGrids(ids, alts, new HeightmapParams(10000f, 500f, 1f, 0.5f));
    C(map.Width == 512 && map.Height == 512, "512 x 512");
    C(map.Lookup(-9000f, 800f) == BiomeMapData.Id.Meadows, "(-9000, +800): Meadows (the square BetterWorlds decides, inside the wedge)");
    C(map.Lookup(-9000f, -800f) == BiomeMapData.Id.None, "(-9000, -800): black, no opinion, inside the wedge (the point BiomeUpgrade relabels)");
    C(map.Lookup(5000f, 0f) == (BiomeMapData.Id)BiomeMapData.EwdBase, "(5000, 0): the wastes legend entry (outside the wedge)");
    C(map.Lookup(0f, 0f) == BiomeMapData.Id.None && map.Lookup(9000f, 9000f) == BiomeMapData.Id.None, "elsewhere black");
    C(map.Lookup(-9000f + 399f, 800f) == BiomeMapData.Id.Meadows && map.Lookup(-9000f + 460f, 800f) == BiomeMapData.Id.None, "the Meadows square is 800 m wide (inside at 399 m from the centre, outside at 460 m)");
  }
}
