using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core;

/// <summary>A player the server can push world data to: who it is, whether it is in the world, and which BetterWorlds modules it runs.</summary>
public sealed class WorldDataPeer
{
    public string Name = "";
    /// <summary>The vanilla join is done: the player can be sent data now.</summary>
    public bool Ready;
    /// <summary>(module id, version) of the enabled BetterWorlds modules the player's game reported when it joined.</summary>
    public IReadOnlyList<(string Id, string Version)> Modules = Array.Empty<(string, string)>();
}

/// <summary>What <see cref="WorldDataPush.Push"/> did.</summary>
public sealed class WorldDataPushResult
{
    /// <summary>The design version this push has (pass it to <see cref="WorldDataPush.IsAcked"/>); 0 when nothing was pushed.</summary>
    public int Version;
    /// <summary>Players the data was queued for.</summary>
    public int Queued;
    /// <summary>Players left out because their game lacks the required module (or is not BetterWorlds at all).</summary>
    public IReadOnlyList<string> SkippedMissingModule = Array.Empty<string>();
    /// <summary>Players still joining: they are sent the data as soon as they are in.</summary>
    public IReadOnlyList<string> NotReady = Array.Empty<string>();

    internal WorldDataPushResult Fill(List<string> skipped, List<string> notReady)
    {
        SkippedMissingModule = skipped;
        NotReady = notReady;
        return this;
    }
}

/// <summary>
/// Mid-session delivery of world data to the players of a server or host, for modules whose data is not a worldgen edit - the baked town layer (<c>placements.bcp</c>) first of all.
/// It rides the design-update channel (the map back channel: SHA-256 content addressing, the client's cache, resume, queueing, a commit message), flagged data-only: the client installs the
/// files, calls <c>ModuleRegistry.DispatchExternalFileChanged</c> (so a module's <c>OnExternalFileChanged</c> runs), acknowledges, and runs NO terrain or biome rebuild. Main thread only.
/// </summary>
public static class WorldDataPush
{
    /// <summary>The players the server knows (BetterWorlds clients only). Empty on a client and in the menu.</summary>
    public static IReadOnlyList<WorldDataPeer> Peers => ProfileSync.DataPeers();

    /// <summary>
    /// Re-hashes the named world blobs / synced files (call <c>WorldConfigStore.InvalidateWorldBlob</c> first for a blob whose bytes changed) and sends them to every joined BetterWorlds client.
    /// A player whose hello lacks <paramref name="requiredModuleId"/> (the same version as this machine's) is skipped and listed. Does nothing on a client.
    /// </summary>
    public static WorldDataPushResult Push(IReadOnlyList<string> names, string sourceModule, string? requiredModuleId = null)
        => ProfileSync.PushDataUpdate(names, sourceModule, requiredModuleId);

    /// <summary>True when every player the push of <paramref name="version"/> was queued for has acknowledged it, left, or been given up on; <paramref name="waiting"/> names the others.</summary>
    public static bool IsAcked(int version, out IReadOnlyList<string> waiting) => ProfileSync.DataPushAcked(version, out waiting);
}
