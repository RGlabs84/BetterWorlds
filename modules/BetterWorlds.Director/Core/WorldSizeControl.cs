using System;
using System.Text;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The Director's side of a world's size (CONTRACT ADDENDUM 3, A3.1 / A3.3): turns a world.json into a <see cref="WorldGeometry"/>, hands it to <see cref="WorldSize.Apply"/> at the
/// right moments and puts vanilla back when the world goes away. Nothing else in the Director calls <see cref="WorldSize.Apply"/>. The patching itself (edge, layout, sectors, minimap)
/// is the engine in Core/WorldGeometry.
///
/// When it is called (all on the main thread):
///   host / single player / dedicated server   WorldConfigStore.BeginWorld, from the WorldGenerator.Initialize Prefix: before OnWorldConfigLoaded, before the world pregenerates,
///                                             before ZNet.Start loads the save's ZDOs.
///   remote client                             ProfileSync.Install, as soon as the server's profile is accepted: before the server's ZDOs (they follow our PeerInfo reply) and before
///                                             the game's own world start; BeginWorld applies the same size again (idempotent).
///   menu / world unloaded / failed join       Vanilla.
///   Better Continents world                   Vanilla (BC10 runs its own).
/// </summary>
internal static class WorldSizeControl
{
    /// <summary>What switches the engine (the offline tests replace it; the game uses <see cref="WorldSize.Apply"/>).</summary>
    internal static Action<WorldGeometry, string> ApplyHook = (g, reason) => WorldSize.Apply(g, reason);

    /// <summary>What the engine runs at now (the offline tests replace it together with <see cref="ApplyHook"/>).</summary>
    internal static Func<WorldGeometry> CurrentHook = () => WorldSize.Current;

    private static BepInEx.Logging.ManualLogSource? Log => BetterWorldsDirector.Log;

    /// <summary><c>radius 20000 m + edge 500 m (scaled layout)</c>: the wording of the Utilities tab and the logs (<see cref="WorldGeometry.ToString"/>).</summary>
    internal static string Describe(WorldGeometry g) => g.ToString();

    /// <summary>
    /// world.json text to a geometry (<see cref="WorldGeometry.FromJson"/> does the parsing and the clamps of A3.1). <paramref name="readable"/> is false when there is no text or it is not a
    /// world.json; the geometry is then vanilla. Anything clamped or replaced is logged as one line, here.
    /// </summary>
    internal static WorldGeometry Parse(string? text, string source, out bool readable) => Parse(text, source, out readable, out _);

    internal static WorldGeometry Parse(string? text, string source, out bool readable, out string? note)
    {
        WorldGeometry g = WorldGeometry.FromJson(text, out note);
        readable = !string.IsNullOrWhiteSpace(text) && (note == null || !note.StartsWith("unreadable", StringComparison.Ordinal));
        if (note != null) Log?.LogWarning($"[WorldSize] {source}: {note}");
        return g;
    }

    internal static WorldGeometry Parse(byte[]? bytes, string source, out bool readable)
    {
        string? text = null;
        if (bytes != null)
        {
            int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            text = new UTF8Encoding(false).GetString(bytes, skip, bytes.Length - skip);
        }
        return Parse(text, source, out readable, out _);
    }

    /// <summary>
    /// Switches the engine to <paramref name="g"/> (idempotent). Never throws. A size that did not take is logged as an error: a world must not run with a size other than its own.
    /// Returns whether the engine runs at <paramref name="g"/> afterwards.
    /// </summary>
    internal static bool Apply(WorldGeometry g, string reason)
    {
        try
        {
            ApplyHook(g, reason);
            WorldGeometry after = CurrentHook();
            // The size is what matters; the layout may legitimately come back as "not scaled" (Expand World Size lays the world out itself and the engine says so).
            if (after.WorldRadius != g.WorldRadius || after.EdgeSize != g.EdgeSize)
            {
                Log?.LogError($"[WorldSize] Could not switch to {Describe(g)} ({reason}); the engine still runs {Describe(after)}. " +
                              "This world will not be generated or saved correctly: leave it, and see the log above for the patch that failed.");
                return false;
            }
            return true;       // the engine logs what it switched (WorldSize.Apply)
        }
        catch (Exception ex)
        {
            Log?.LogError($"[WorldSize] Applying {Describe(g)} failed ({reason}): {ex}");
            return false;
        }
    }

    /// <summary>The menu, a world that went away, a join that failed: vanilla size, unless it already is.</summary>
    internal static void ResetToVanilla(string reason)
    {
        try
        {
            if (CurrentHook().IsVanilla) return;
            Apply(WorldGeometry.Vanilla, reason);
        }
        catch (Exception ex)
        {
            Log?.LogWarning($"[WorldSize] Could not go back to vanilla size ({reason}): {ex.Message}");
        }
    }

    /// <summary>
    /// Remote client: the server's profile was accepted. <paramref name="worldJson"/> is the server's world.json (null when it has none: a vanilla-size world). Returns false when the
    /// size could not be applied; the join must then be refused.
    /// </summary>
    internal static bool ApplyServerProfile(byte[]? worldJson)
    {
        WorldGeometry g = Parse(worldJson, "the server's world.json", out _);
        return Apply(g, "server profile");
    }
}
