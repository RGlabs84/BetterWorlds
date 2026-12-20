using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// Registers a map file with <see cref="WorldConfigStore"/>. A file that goes to clients is <c>WorldConfigStore.RegisterSyncedFile</c>; a SERVER-ONLY file (the location map: only the host reads it, a client is
/// never offered it and never reads a stray local copy) is <c>WorldConfigStore.RegisterServerOnlyFile</c> (the store seeds the registry's own server-only rows itself; this call makes it explicit for the module that reads them).
/// </summary>
public static class MapFileRegistration
{
    /// <summary>Declares a file the host reads and no client is sent (a template, a worldgen file when <paramref name="affectsWorldgen"/>).</summary>
    public static void RegisterServerOnly(string fileName, bool affectsWorldgen)
    {
        try
        {
            WorldConfigStore.RegisterServerOnlyFile(fileName, affectsWorldgen);
        }
        catch (Exception ex)
        {
            MapLog.Warn($"[Maps] {fileName} could not be registered as a server-only file: {ex.Message}");
        }
    }
}
