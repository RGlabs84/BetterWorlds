// Ported from VALtima Online Dungeons/DungeonWorld.cs (ApplyAgent; build 510a91b0, 2026-10-18), by Wubarrk. DUNGEONS-DESIGN.md 6, patch 10.
// A shrunk creature needs a smaller path agent: a creature of a dungeon walks with the path agent its ZDO names (bw_dg_agent, chosen for its scaled size by the dressing, P4), on every machine
// that wakes it (the AI runs on its owner, which can change). The patch on Character.Awake sees every creature, because Humanoid.Awake calls base.Awake().

using System;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonAgent
{
    /// <summary>Sets the path agent a dungeon creature's ZDO names. False when the ZDO names none, the creature has no AI, or the name is not an agent type.</summary>
    internal static bool Apply(Character? c, ZDO? z)
    {
        if (c == null || z == null) return false;
        string agent = z.GetString(DungeonKeys.AgentHash, "");
        if (agent.Length == 0) return false;
        BaseAI? ai = c.GetComponent<BaseAI>();
        if (ai == null || !Enum.TryParse(agent, out Pathfinding.AgentType t)) return false;
        ai.m_pathAgentType = t;
        return true;
    }
}
