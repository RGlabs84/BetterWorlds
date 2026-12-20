// Lands' internals (BiomeMapData, BiomeMapEditor) reached through one door, so the tests read plainly.
using BetterWorlds.Director.Core.Ewd;
using BetterWorlds.Lands.Core;

namespace BuHarness;

internal static class BiomeMapDataFacade
{
  public static int EwdBase => BiomeMapData.EwdBase;
  public static int IdOf(int legendIndex) => BiomeMapData.EwdBase + legendIndex;
  public static bool IsReserved(int rgb) => BiomeMapData.IsReservedColour(rgb);
  public static int ChooseColour(EwdBiomeLegend legend, string name) => BiomeMapEditor.ChooseEwdColour(legend, name);
}
