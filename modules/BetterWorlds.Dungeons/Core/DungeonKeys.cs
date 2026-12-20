// Ported from VALtima Online Dungeons/DungeonKeys.cs (build 510a91b0, 2026-10-18), by Wubarrk; renamed to bw_dg* (DUNGEONS-DESIGN.md 3.4). The names are Rules/DungeonKeyNames.cs (pure, golden-tested);
// this file holds their hashes, and the one-time read of VALtima's old generator keys. The names are PERMANENT once a world has been saved.

using BetterWorlds.Dungeons.Rules;
using UnityEngine;

namespace BetterWorlds.Dungeons;

internal static class DungeonKeys
{
    internal static readonly int NameHash = DungeonKeyNames.Name.GetStableHashCode();
    internal static readonly int LocationHash = DungeonKeyNames.Location.GetStableHashCode();
    internal static readonly int DonorHash = DungeonKeyNames.Donor.GetStableHashCode();
    internal static readonly int TableHash = DungeonKeyNames.Table.GetStableHashCode();
    internal static readonly int ResetHash = DungeonKeyNames.Reset.GetStableHashCode();
    internal static readonly int ResetsHash = DungeonKeyNames.Resets.GetStableHashCode();
    internal static readonly int CenterHash = DungeonKeyNames.Center.GetStableHashCode();
    internal static readonly int SizeHash = DungeonKeyNames.Size.GetStableHashCode();
    internal static readonly int LocPosHash = DungeonKeyNames.LocPos.GetStableHashCode();
    internal static readonly int LocRotHash = DungeonKeyNames.LocRot.GetStableHashCode();
    internal static readonly int LocSeedHash = DungeonKeyNames.LocSeed.GetStableHashCode();
    internal static readonly int SeedHash = DungeonKeyNames.Seed.GetStableHashCode();
    internal static readonly int RoomsHash = DungeonKeyNames.Rooms.GetStableHashCode();
    internal static readonly int TouchedHash = DungeonKeyNames.Touched.GetStableHashCode();
    internal static readonly int EntriesHash = DungeonKeyNames.Entries.GetStableHashCode();
    internal static readonly int OfHash = DungeonKeyNames.Of.GetStableHashCode();
    internal static readonly int MinMinutesHash = DungeonKeyNames.MinMinutes.GetStableHashCode();
    internal static readonly int MaxMinutesHash = DungeonKeyNames.MaxMinutes.GetStableHashCode();
    internal static readonly int NextMinutesHash = DungeonKeyNames.NextMinutes.GetStableHashCode();
    internal static readonly int MultHash = DungeonKeyNames.Mult.GetStableHashCode();
    internal static readonly int ChestLevelHash = DungeonKeyNames.ChestLevel.GetStableHashCode();
    internal static readonly int ExtraChestHash = DungeonKeyNames.ExtraChest.GetStableHashCode();
    internal static readonly int AgentHash = DungeonKeyNames.Agent.GetStableHashCode();

    private static readonly int OldNameHash = "VALtima_Dg".GetStableHashCode();

    /// <summary>
    /// A generator tagged by VALtima's own build (a walk copy) and not yet by this module: its generator keys are copied to the bw_dg names, once. False when there is nothing to copy
    /// (already tagged, or never VALtima's). Spawner, chest and creature keys are not migrated: a reset rebuilds and dresses them.
    /// </summary>
    internal static bool MigrateFromValtima(ZDO z)
    {
        if (z == null || z.GetString(NameHash, "").Length > 0 || z.GetString(OldNameHash, "").Length == 0) return false;
        foreach (DungeonMigration.Pair p in DungeonMigration.GeneratorKeys)
        {
            int o = p.Old.GetStableHashCode(), n = p.New.GetStableHashCode();
            switch (p.Kind)
            {
                case DungeonMigration.Kind.Text:
                    string s = z.GetString(o, "");
                    if (s.Length > 0) z.Set(n, s);
                    break;
                case DungeonMigration.Kind.Int:
                    int i = z.GetInt(o, int.MinValue);
                    if (i != int.MinValue) z.Set(n, i);
                    break;
                case DungeonMigration.Kind.Long:
                    long l = z.GetLong(o, long.MinValue);
                    if (l != long.MinValue) z.Set(n, l);
                    break;
                case DungeonMigration.Kind.Vec3:
                    if (z.GetVec3(o, out Vector3 v)) z.Set(n, v);
                    break;
                case DungeonMigration.Kind.Quat:
                    z.Set(n, z.GetQuaternion(o, Quaternion.identity));
                    break;
            }
        }
        z.Set(DonorHash, z.GetString(LocationHash, ""));
        return true;
    }
}
