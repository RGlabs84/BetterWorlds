using System;
using System.Collections.Generic;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Towns.Core;

/// <summary>
/// Remembers which world pieces each baked town created (per world, in <c>towns_state.json</c>), so baking the same town again can replace the
/// previous bake instead of stacking a second copy on top of it.
/// </summary>
public static class TownBakeRegistry
{
    [Serializable]
    private class StateFile
    {
        public Dictionary<string, List<string>> Baked = new(StringComparer.OrdinalIgnoreCase);
    }

    private static StateFile state = new();
    private static bool loaded;

    public static void Reset()
    {
        state = new StateFile();
        loaded = false;
        dirty = false;
        recording = false;
    }

    private static void EnsureLoaded()
    {
        if (loaded) return;
        loaded = true;
        string? json = WorldConfigStore.ActiveWorldDir != null ? WorldConfigStore.ReadText(TownPopulationEngine.StateFileName) : null;
        if (json == null) return;
        if (BetterJson.TryDeserialize(json, out StateFile? st, out string? err) && st != null)
        {
            state = st;
            // Limits (per-world bookkeeping the host writes; a damaged or hand-made file must not cost memory): 256 towns, 20 000 pieces each, 40-character ids.
            var baked = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            int dropped = 0;
            foreach (var kv in state.Baked ?? new())
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Key.Length > 64 || kv.Value == null || baked.Count >= 256) { dropped++; continue; }
                var ids = new List<string>(Math.Min(kv.Value.Count, 20_000));
                foreach (string id in kv.Value)
                {
                    if (id == null || id.Length > 40 || ids.Count >= 20_000) { dropped++; continue; }
                    ids.Add(id);
                }
                baked[kv.Key] = ids;
            }
            state.Baked = baked;
            if (dropped > 0) Plugin.Log?.LogWarning($"[BetterTowns] {TownPopulationEngine.StateFileName}: {dropped} entr{(dropped == 1 ? "y" : "ies")} dropped (over the limits or unusable).");
        }
        else
        {
            Plugin.Log?.LogWarning($"[BetterTowns] {TownPopulationEngine.StateFileName} unreadable ({err}); previous bakes cannot be replaced automatically.");
        }
    }

    public static int PieceCount(string town)
    {
        EnsureLoaded();
        return state.Baked.TryGetValue(town, out var l) ? l.Count : 0;
    }

    private static bool dirty;
    private static bool recording;

    /// <summary>Starts recording a bake: the registry keeps this live list (the caller keeps appending to it) and writes it out on <see cref="Flush"/>.</summary>
    public static void BeginRecord(string town, List<string> ids)
    {
        EnsureLoaded();
        state.Baked[town] = ids;
        dirty = true;
        recording = true;
        Persist();
    }

    /// <summary>The bake finished normally: write the final list and stop treating the registry as in progress.</summary>
    public static void EndRecord()
    {
        dirty = true;
        Persist();
        recording = false;
    }

    /// <summary>Writes the registry to the world folder if anything changed since the last write. Safe to call at any time (also from world unload).</summary>
    public static void Flush()
    {
        if (!dirty && !recording) return;
        Persist();
    }

    public static void Record(string town, List<string> ids)
    {
        BeginRecord(town, ids);
    }

    public static void Forget(string town)
    {
        EnsureLoaded();
        if (state.Baked.Remove(town)) Persist();
    }

    private static void Persist()
    {
        if (!WorldConfigStore.InWorld) return;
        if (WorldConfigStore.WriteText(TownPopulationEngine.StateFileName, BetterJson.ToJson(state, false))) dirty = false;
    }

    public static string Encode(ZDOID id) => id.UserID + ":" + id.ID;

    private static bool TryDecode(string s, out ZDOID id)
    {
        id = ZDOID.None;
        int i = s.IndexOf(':');
        if (i <= 0 || !long.TryParse(s.Substring(0, i), out long uid) || !uint.TryParse(s.Substring(i + 1), out uint num)) return false;
        id = new ZDOID(uid, num);
        return true;
    }

    /// <summary>Removes the pieces of a previous bake that this machine can reach. Returns (removed, unreachable).</summary>
    public static (int removed, int unreachable) RemoveBake(string town)
    {
        EnsureLoaded();
        if (!state.Baked.TryGetValue(town, out var ids)) return (0, 0);
        int removed = 0, missed = 0;
        foreach (string s in ids)
        {
            if (!TryDecode(s, out ZDOID id) || ZDOMan.instance == null) { missed++; continue; }
            ZDO? zdo = ZDOMan.instance.GetZDO(id);
            if (zdo == null || !zdo.IsValid()) { missed++; continue; }
            try
            {
                ZNetView? view = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(zdo) : null;
                if (view != null)
                {
                    view.ClaimOwnership();
                    ZNetScene.instance!.Destroy(view.gameObject);
                }
                else
                {
                    zdo.SetOwner(ZDOMan.GetSessionID());
                    ZDOMan.instance.DestroyZDO(zdo);
                }
                removed++;
            }
            catch (Exception ex)
            {
                missed++;
                Plugin.Log?.LogWarning($"[BetterTowns] Could not remove a piece of '{town}': {ex.Message}");
            }
        }
        state.Baked.Remove(town);
        Persist();
        return (removed, missed);
    }
}
