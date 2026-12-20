// New for BetterWorlds (DUNGEONS-DESIGN.md 3.3): the default betterdungeons.json, embedded in the dll. A new world adopts the template from the global folder at creation;
// written there when it is missing, so a dedicated server's first world has a file to adopt.

using System;
using System.IO;
using System.Reflection;
using BetterWorlds.Director.Core;

namespace BetterWorlds.Dungeons;

internal static class DungeonDefaults
{
    /// <summary>The text of the default file (empty when the resource is missing, which a build would catch).</summary>
    internal static string Text()
    {
        try
        {
            using Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream(DungeonTables.FileName);
            if (s == null) return "";
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Writes the default into the global template folder unless a file is there already. Never overwrites, never throws.</summary>
    internal static void EnsureTemplate()
    {
        try
        {
            string path = Path.Combine(WorldConfigStore.GlobalDir, DungeonTables.FileName);
            if (File.Exists(path)) return;
            string text = Text();
            if (text.Length == 0) return;
            File.WriteAllText(path, text);
            DungeonLog.Info("wrote the default " + DungeonTables.FileName + " to " + WorldConfigStore.GlobalDir);
        }
        catch (Exception e)
        {
            DungeonLog.Warn("could not write the default " + DungeonTables.FileName + " (" + e.GetType().Name + ": " + e.Message + ")");
        }
    }
}
