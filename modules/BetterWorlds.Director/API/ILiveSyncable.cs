namespace BetterWorlds.API;

/// <summary>
/// Implemented by modules that support hot-reloading when external tools, map editors,
/// or plot refitters modify files outside the game.
/// </summary>
public interface ILiveSyncable
{
    /// <summary>List of file extensions watched by this module (e.g. ".png", ".bcp", ".json", ".txt").</summary>
    string[] WatchedExtensions { get; }

    /// <summary>
    /// Invoked when the external live-sync bridge or file watcher detects an edit on disk.
    /// </summary>
    /// <param name="relativePath">Path relative to the world or config folder.</param>
    /// <param name="fullPath">Absolute path to the modified file.</param>
    void OnExternalFileChanged(string relativePath, string fullPath);
}
