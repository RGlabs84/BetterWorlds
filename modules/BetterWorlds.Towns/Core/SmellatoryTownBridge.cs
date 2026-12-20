using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BetterWorlds.Towns.Core;

/// <summary>
/// Optional bridge to TerroritySmellatory (wubarrk.terroritysmellatory). Registers a town as a circular territory in that mod's per-world
/// file, using ITS key names (checked against its TerritoryJson reader).
///
/// Safety rules: the existing file is edited as a JObject so every key we do not know (members, parts, parents, owners, rules ...) is
/// preserved; a timestamped backup is written first; a file that cannot be parsed is NEVER replaced; only the territory this mod created
/// (createdBy == "BetterTowns") is ever updated.
/// </summary>
public static class SmellatoryTownBridge
{
    public const string SmellatoryGuid = "wubarrk.terroritysmellatory";
    private const string CreatedBy = "BetterTowns";
    private const string BackupInfix = ".bw-backup-";
    private const int KeepBackups = 5;

    public sealed class Result
    {
        public bool Ok;
        public string Message = "";
    }

    public static bool SmellatoryInstalled
    {
        get
        {
            try { return Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(SmellatoryGuid); }
            catch { return false; }
        }
    }

    // Same file-name rule as Smellatory's TerritoryStore.SafeFileName.
    private static string SafeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        char[] bad = Path.GetInvalidFileNameChars();
        foreach (char c in name)
            sb.Append(Array.IndexOf(bad, c) >= 0 || c == '/' || c == '\\' ? '_' : c);
        string s = sb.ToString().Trim();
        return s.Length == 0 ? "world" : s;
    }

    // Keeps only the newest KeepBackups backups of the territory file (names sort by their timestamp).
    private static void PruneBackups(string file)
    {
        try
        {
            string dir = Path.GetDirectoryName(file)!;
            string[] old = Directory.GetFiles(dir, Path.GetFileName(file) + BackupInfix + "*");
            Array.Sort(old, StringComparer.Ordinal);
            for (int i = 0; i < old.Length - KeepBackups; i++)
            {
                try { File.Delete(old[i]); } catch { /* best effort */ }
            }
        }
        catch { /* best effort */ }
    }

    public static Result SyncTerritory(string townName, Vector3 center, float radius, bool sanctuary = true, bool indestructible = true, bool noMonsters = true)
    {
        var res = new Result();
        try
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                res.Message = "Smellatory territory NOT registered: the territory file belongs to the server, and this game is a remote client.";
                return res;
            }
            if (!SmellatoryInstalled)
            {
                res.Message = "Smellatory territory NOT registered: TerroritySmellatory is not installed.";
                return res;
            }

            World world = ZNet.instance.GetWorld();
            string worldName = world?.m_name ?? ZNet.instance.GetWorldName() ?? "world";
            string dir = Path.Combine(Paths.ConfigPath, "TerroritySmellatory", "worlds");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, SafeFileName(worldName) + ".json");

            JObject root;
            bool backedUp = false;
            if (File.Exists(file))
            {
                string text = File.ReadAllText(file, Encoding.UTF8);
                try
                {
                    // DateParseHandling.None: a text value that merely looks like a date must come back exactly as it was (Smellatory reads it the same way).
                    using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
                    root = JObject.Load(reader);
                }
                catch (Exception ex)
                {
                    res.Message = $"Smellatory territory NOT registered: '{Path.GetFileName(file)}' cannot be parsed ({ex.Message}). It was left untouched - fix or delete it, then try again.";
                    return res;
                }
                if (root["territories"] != null && root["territories"] is not JArray)
                {
                    res.Message = $"Smellatory territory NOT registered: 'territories' in '{Path.GetFileName(file)}' is not a list. The file was left untouched.";
                    return res;
                }

                string backup = file + BackupInfix + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                File.Copy(file, backup, false);
                backedUp = true;
                PruneBackups(file);
            }
            else
            {
                root = new JObject
                {
                    ["version"] = 5,
                    ["worldName"] = worldName,
                    ["worldUid"] = world?.m_uid ?? 0L,
                    ["nextId"] = 1,
                    ["territories"] = new JArray()
                };
            }

            var territories = (root["territories"] as JArray) ?? new JArray();
            root["territories"] = territories;

            // Rules this town needs, by Smellatory's own flag names.
            var flags = new JArray { "ShowOnMap", "Announce", "ShowBorder" };
            if (sanctuary) flags.Add("Sanctuary");
            if (indestructible) flags.Add("StructureProtect");
            if (noMonsters) flags.Add("NoMonsterSpawns");

            // Update our own record when there is one, otherwise add a new one.
            JObject? mine = null;
            int maxId = 0;
            foreach (JToken t in territories)
            {
                if (t is not JObject o) continue;
                int id = o.Value<int?>("id") ?? 0;
                if (id > maxId) maxId = id;
                if (mine == null && string.Equals(o.Value<string>("name"), townName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(o.Value<string>("createdBy"), CreatedBy, StringComparison.Ordinal))
                    mine = o;
            }

            bool updating = mine != null;
            if (mine == null)
            {
                int next = Math.Max(root.Value<int?>("nextId") ?? 1, maxId + 1);
                mine = new JObject { ["id"] = next };
                root["nextId"] = next + 1;
                territories.Add(mine);
            }

            mine["name"] = townName;
            mine["shape"] = "Circle";
            mine["x"] = center.x;
            mine["y"] = center.y;
            mine["z"] = center.z;
            mine["halfX"] = radius;
            mine["halfZ"] = radius;
            mine["flags"] = flags;
            mine["enterMessage"] = $"Welcome to {townName}.";
            mine["leaveMessage"] = $"Leaving {townName}.";
            mine["createdBy"] = CreatedBy;
            if (mine["createdTicks"] == null) mine["createdTicks"] = DateTime.UtcNow.Ticks;
            mine["revision"] = (mine.Value<int?>("revision") ?? 0) + 1;

            string tmp = file + ".bw-tmp";
            File.WriteAllText(tmp, root.ToString(Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, null);
            else File.Move(tmp, file);

            bool reloadIssued = false;
            if (Console.instance != null)
            {
                try { Console.instance.TryRunCommand("terr_reload"); reloadIssued = true; } catch { /* the admin can run it by hand */ }
            }

            res.Ok = true;
            string backupNote = !backedUp ? "" : " The previous file was backed up next to it (the last " + KeepBackups + " backups are kept).";
            string reloadNote = reloadIssued
                ? " 'terr_reload' was issued from this game's console (it needs admin rights; if the territory does not show up, run 'terr_reload' yourself)."
                : " TerroritySmellatory has NOT re-read the file yet: run 'terr_reload' on the server (until then its in-memory list is still the old one, and its next save would overwrite this change).";
            res.Message = $"Smellatory territory '{townName}' {(updating ? "updated" : "added")} ({radius:F0} m radius) in {Path.GetFileName(file)}.{backupNote}{reloadNote}";
            Plugin.Log?.LogInfo($"[BetterTowns -> TerroritySmellatory] {res.Message}");
            return res;
        }
        catch (Exception ex)
        {
            res.Ok = false;
            res.Message = $"Smellatory territory NOT registered: {ex.Message}";
            Plugin.Log?.LogError($"[BetterTowns -> TerroritySmellatory] {ex}");
            return res;
        }
    }
}
