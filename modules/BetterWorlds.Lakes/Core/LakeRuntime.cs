using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BetterWorlds.Director.Core;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>Immutable lookup entry for <see cref="BetterWorlds.API.ILakeProvider"/> queries.</summary>
    internal readonly struct LakeIndexEntry
    {
        public readonly float X, Z, RadiusSq, Level;
        public LakeIndexEntry(float x, float z, float radius, float level) { X = x; Z = z; RadiusSq = radius * radius; Level = level; }
    }

    /// <summary>
    /// Everything that belongs to the loaded world's lakes: the config (lakes.json of THIS world), the spawned water bodies and
    /// waterfalls. Reset completely by <see cref="ClearAll"/> when the world unloads, so nothing leaks into the next world.
    /// Main thread only, except <see cref="Index"/> which is an immutable array published for lookups.
    /// </summary>
    internal static class LakeRuntime
    {
        public const string FileName = "lakes.json";

        public static LakeConfig Config = new();

        /// <summary>A Better Continents v11/v12 world (BC10 owns its terrain and lake merge): the fast lake merge steps aside. Lake bodies and excavation stay available.</summary>
        public static bool LegacyWorld;
        public static readonly List<ElevatedWaterBody> Bodies = new();
        public static readonly List<WaterfallRibbon> Waterfalls = new();

        private static LakeIndexEntry[] index = Array.Empty<LakeIndexEntry>();
        public static LakeIndexEntry[] Index => Volatile.Read(ref index);

        public static bool Dirty { get; private set; }
        private static float lastEditTime;
        private static float lastSaveTime = -100f;
        public static string LastMessage { get; private set; } = "";

        /// <summary>
        /// True when this world's lakes.json was identical to the global template (BepInEx/config/BetterWorlds/lakes.json) when the world
        /// loaded: the world snapshotted the template when it was created. By design; the Studio tab says so, because nobody remembers
        /// the template they once saved.
        /// </summary>
        public static bool CameFromTemplate { get; private set; }

        /// <summary>Compares the world's lakes.json text with the global template (once per world load).</summary>
        public static void DetectTemplateOrigin(string? worldText, bool menuWorld)
        {
            CameFromTemplate = false;
            if (menuWorld || string.IsNullOrWhiteSpace(worldText) || WorldConfigStore.IsRemoteClient || Config.Lakes.Count == 0) return;
            try
            {
                string path = Path.Combine(WorldConfigStore.GlobalDir, FileName);
                if (!File.Exists(path)) return;
                CameFromTemplate = Canonical(File.ReadAllText(path)) == Canonical(worldText!);
            }
            catch
            {
                // best effort: no warning if the template cannot be read
            }
        }

        private static string Canonical(string text) => text.TrimStart('\uFEFF').Replace("\r\n", "\n").Trim();

        // ----------------------------------------------------------------- config

        /// <summary>Replaces the config from lakes.json text. A malformed file keeps <paramref name="fallback"/> when given, else an empty config.</summary>
        public static bool LoadText(string? text, LakeConfig? fallback, out string message)
        {
            message = "";
            if (text == null)
            {
                Config = new LakeConfig();
                RebuildIndex();
                LakeDesign.CaptureBaseline(Config);
                message = "no lakes.json";
                return true;
            }

            if (LakeConfig.TryParse(text, out LakeConfig parsed, out string? error))
            {
                Config = parsed;
                RebuildIndex();
                LakeDesign.CaptureBaseline(Config);
                message = $"{parsed.Lakes.Count} lake(s)";
                return true;
            }

            message = "lakes.json is not valid (" + error + ")";
            Config = fallback ?? new LakeConfig();
            RebuildIndex();
            LakeDesign.CaptureBaseline(Config);
            return false;
        }

        /// <summary>
        /// A NEW world has no dug bowl yet: lakes that arrive marked Excavated (a template saved from another world, an older Studio) lose the mark, and a stale drain Cut goes with it.
        /// Re-captures the design baseline so the clear is not counted as an edit. True when anything changed (the caller saves the file once).
        /// </summary>
        public static bool ClearRuntimeMarksForNewWorld(out int dug, out int changed)
        {
            changed = LakeDefinition.ClearRuntimeMarks(Config.Lakes, out dug);
            if (changed > 0) LakeDesign.CaptureBaseline(Config);
            return changed > 0;
        }

        public static void RebuildIndex()
        {
            var entries = new LakeIndexEntry[Config.Lakes.Count];
            for (int i = 0; i < entries.Length; i++)
            {
                LakeDefinition l = Config.Lakes[i];
                entries[i] = new LakeIndexEntry(l.Center.x, l.Center.z, l.Radius, l.CurrentLevel);
            }
            Volatile.Write(ref index, entries);
            LakeBasinSet.Publish(LegacyWorld ? null : Config.Lakes);
        }

        public static void MarkDirty()
        {
            Dirty = true;
            lastEditTime = Time.unscaledTime;
            RebuildIndex();
        }

        /// <summary>Writes lakes.json now (this world's profile folder, or the global template at the menu). Remote clients cannot.</summary>
        public static bool Save(out string message)
        {
            // A remote client cannot save the server's lakes - except an admin in design mode, whose write the Director stages and uploads.
            if (WorldConfigStore.IsRemoteClient && !(LakeDesign.DesignActive && LakeDesign.CanEdit))
            {
                message = "Lakes are provided by the server; a client cannot save them.";
                return false;
            }
            if (WorldConfigStore.InWorld && !StudioAuthority.CanEditWorld)
            {
                message = "Admin/host only.";
                return false;
            }
            // the drain's levels and cuts (runtime state) go into the definitions first, except for lakes the Studio just changed
            if (WorldConfigStore.InWorld) Water.WaterRuntime.WriteBack();
            bool ok = WorldConfigStore.WriteText(FileName, Config.ToJson());
            message = ok ? "Lakes saved." : "Could not save lakes.json (see the log).";
            if (ok)
            {
                Dirty = false;
                lastSaveTime = Time.unscaledTime;
                if (WorldConfigStore.InWorld)
                {
                    LakeDesign.AfterSave(Config);                                // design mode: announce the changed area (host / admin only)
                    Water.WaterRuntime.ApplyConfig();                            // move / rebuild the water that changed (a no-op when nothing the water reads did)
                }
            }
            return ok;
        }

        /// <summary>
        /// World unload: write what the idle timer has not written yet (a slider drag in the last second, a drained level, the last lake
        /// being deleted) BEFORE <see cref="ClearAll"/> forgets it. OnWorldUnload runs while the world is still the active one.
        /// </summary>
        public static void FlushOnUnload(bool levelsDirty)
        {
            if (!Dirty && !levelsDirty) return;
            if (!WorldConfigStore.InWorld || WorldConfigStore.IsRemoteClient) return;
            if (!Save(out string message))
                BetterWorldsDirector.Log?.LogWarning($"[BetterLakes] Pending lake edits could not be saved when the world closed: {message}");
        }

        /// <summary>Saves a pending edit once the user stopped dragging (called every frame).</summary>
        public static void FlushIfIdle()
        {
            if (!Dirty) return;
            if (Time.unscaledTime - lastEditTime < 0.8f) return;       // wait for the slider drag to finish
            if (Time.unscaledTime - lastSaveTime < 1.0f) return;
            if (Input.GetMouseButton(0)) return;
            if (!Save(out string message)) { LastMessage = message; Dirty = false; }
        }

        /// <summary>Persists the drained / refilled water level of the lakes (low frequency; host / single player only).</summary>
        public static void SaveLevelsIfNeeded(float minIntervalSeconds)
        {
            if (WorldConfigStore.IsRemoteClient || !WorldConfigStore.InWorld) return;
            if (Time.unscaledTime - lastSaveTime < minIntervalSeconds) return;
            Save(out _);
        }

        // ----------------------------------------------------------------- spawned objects

        public static ElevatedWaterBody? FindBody(string id)
        {
            foreach (ElevatedWaterBody b in Bodies)
                if (b.Definition.Id == id) return b;
            return null;
        }

        public static void SpawnBody(LakeDefinition lake)
        {
            RemoveBody(lake);
            var wb = new ElevatedWaterBody(lake);
            wb.Spawn();
            if (wb.RootObject != null) Bodies.Add(wb);
        }

        public static void RemoveBody(LakeDefinition lake)
        {
            for (int i = Bodies.Count - 1; i >= 0; i--)
            {
                if (Bodies[i].Definition.Id != lake.Id) continue;
                Bodies[i].Destroy();
                Bodies.RemoveAt(i);
            }
            RemoveWaterfall(lake.Id);
        }

        public static void RemoveWaterfall(string lakeId)
        {
            for (int i = Waterfalls.Count - 1; i >= 0; i--)
            {
                if (Waterfalls[i].LakeId != lakeId) continue;
                Waterfalls[i].Destroy();
                Waterfalls.RemoveAt(i);
            }
        }

        public static void ClearSpawned()
        {
            foreach (ElevatedWaterBody b in Bodies) b.Destroy();
            Bodies.Clear();
            foreach (WaterfallRibbon w in Waterfalls) w.Destroy();
            Waterfalls.Clear();
        }

        /// <summary>Destroys the spawned objects and forgets the world's config (back to an empty template).</summary>
        public static void ClearAll()
        {
            ClearSpawned();
            Config = new LakeConfig();
            RebuildIndex();
            Dirty = false;
            LastMessage = "";
            CameFromTemplate = false;
            LegacyWorld = false;
            LakeDesign.Reset();
            LakeMaterials.Reset();
        }

        /// <summary>(Re)spawns water bodies for the loaded world. Only in a real world, and only when elevated lakes are enabled.</summary>
        public static void Respawn()
        {
            ClearSpawned();
            if (!WorldConfigStore.InWorld || WorldGenerator.instance == null) return;
            if (!Config.ElevatedLakesEnabled) return;
            foreach (LakeDefinition lake in Config.Lakes)
            {
                var wb = new ElevatedWaterBody(lake);
                wb.Spawn();
                if (wb.RootObject != null) Bodies.Add(wb);
            }
        }
    }
}
