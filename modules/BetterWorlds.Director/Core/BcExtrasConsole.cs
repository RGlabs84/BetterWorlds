// Portions derived from Better Continents 10 (LGPL-2.1, by Wubarrk): "bc clouds", "bc scr" and "bc savepreset" (DebugUtils.cs) and GameUtils.cs (EnableMinimapClouds / DisableMinimapClouds,
// SaveMinimap / SaveMinimapImpl / CreateQuad).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BetterWorlds.Director.Core.Export;
using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The rest of Better Continents' <c>bc</c> words that BetterWorlds had no answer to (matrix 6.1):
/// <list type="bullet">
/// <item><c>bw_minimap clouds</c> (<c>bc clouds</c>): the large map's clouds off and on again, for a clear look at the world (this machine only).</item>
/// <item><c>bw_minimap scr [size]</c> (<c>bc scr</c>): the large map saved as a PNG, 2048 px unless a size is given (256 to 8192), into the save folder's BetterWorlds/screenshots.</item>
/// <item><c>bw_savepreset [options]</c> (<c>bc savepreset</c>): BetterWorlds keeps a world's settings as a project folder, which <c>bw_export</c> writes (the Studio and <c>bw_import</c> make new worlds
/// from it), so this is <c>bw_export</c> under Better Continents' name; the words after it are bw_export's options.</item>
/// </list>
/// Not added, because BetterWorlds does the job another way: <c>bc mapds</c> (BetterWorlds redraws the minimap at the game's own resolution after a design edit; Better Continents' downscaling swaps the
/// minimap's textures, which also throws away the player's explored map), <c>bc reload</c> (in design mode the file watcher reloads a changed map by itself and sends it to everyone; outside design mode
/// a world keeps the maps it was made with).
/// </summary>
public static class BcExtrasConsole
{
    public const string MinimapName = "bw_minimap";
    public const string PresetName = "bw_savepreset";
    internal const string LogTag = "[Minimap]";

    /// <summary>The PNG's side when no size is given, and the bounds of a given one.</summary>
    internal const int DefaultShotSize = 2048, MinShotSize = 256, MaxShotSize = 8192;

    /// <summary>A layer nothing of the game's draws on the map camera's view (Better Continents' choice).</summary>
    private const int ShotLayer = 19;

    public static void Register()
    {
        try
        {
            new Terminal.ConsoleCommand(MinimapName,
                "[clouds | scr [size]] - Better Worlds: the large map's clouds off / on, or the large map saved as a PNG (Better Continents' bc clouds and bc scr)",
                args => RunMinimap(ConsoleRoute.Rest(args, MinimapName), ConsoleRoute.Output(args.Context, null)),
                isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: () => new List<string> { "clouds", "scr", "help" }, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"{LogTag} Could not register the {MinimapName} console command: {ex.Message}");
        }
        try
        {
            new Terminal.ConsoleCommand(PresetName,
                "[bw_export options] - Better Worlds: Better Continents' savepreset. A world's settings are kept as a project folder, which bw_export writes: this runs it (" + PresetName + " help)",
                args => RunPreset(ConsoleRoute.Rest(args, PresetName), ConsoleRoute.Output(args.Context, "[Export]")),
                isCheat: false, isNetwork: false, onlyServer: false, isSecret: false, allowInDevBuild: false, hideBehindDevCommands: false,
                optionsFetcher: () => new List<string> { "status", "cancel", "server", "help" }, alwaysRefreshTabOptions: false, remoteCommand: false, onlyAdmin: false);
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogWarning($"[Export] Could not register the {PresetName} console command: {ex.Message}");
        }
    }

    // ---- bw_maps info ---------------------------------------------------------------------------------------------------------------

    /// <summary><c>bw_maps info</c> (<c>bc info</c>): the map status <c>bw_maps</c> prints, then every heightmap.cfg key BetterWorlds reads, as this world has it.</summary>
    internal static void MapsInfo(Action<string> say)
    {
        foreach (string line in Maps.MapsCoreModule.StatusLines) say(line);
        Maps.MapCfg cfg = Maps.MapsCoreModule.CurrentCfg;
        var present = new List<string>();
        foreach (string key in Maps.MapCfg.KnownKeys)
            if (cfg.TryString(key, out string value)) present.Add($"  {key} = {value}");
        say(present.Count == 0
            ? "heightmap.cfg: no key BetterWorlds reads" + (cfg.Source.Length > 0 ? $" ({cfg.Source})" : "") + "."
            : $"heightmap.cfg ({(cfg.Source.Length > 0 ? cfg.Source : "this world")}), the keys BetterWorlds reads:");
        foreach (string line in present) say(line);
        say("NOTE: a key the world does not apply (a Better Continents key on a world made before 0.11.2) is listed with the notes above, not in effect.");
    }

    // ---- bw_savepreset ------------------------------------------------------------------------------------------------------------

    internal static void RunPreset(string rest, Action<string> say)
    {
        if (rest.Trim().Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            say($"{PresetName}: Better Continents saved a world's settings as a preset for its new-world menu. BetterWorlds keeps them as a project folder: bw_export writes one from the loaded world,");
            say("and the Studio (F7 > Utilities & Layers > Scan for projects) or bw_import makes it the templates a new world adopts. This command is bw_export; its options follow.");
        }
        WorldExportCommands.RunLine(rest, say, PresetName);
    }

    // ---- bw_minimap ---------------------------------------------------------------------------------------------------------------

    internal static void RunMinimap(string rest, Action<string> say)
    {
        string[] words = (rest ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        string word = words.Length > 0 ? words[0].ToLowerInvariant() : "";
        Minimap? map = Minimap.instance;
        if (word == "clouds" || word == "scr")
        {
            if (map == null)
            {
                say($"{MinimapName}: there is no map here (load a world; a dedicated server has none).");
                return;
            }
            Material? mat = LargeMapMaterial(map);
            if (mat == null)
            {
                say($"{MinimapName}: the large map's material could not be found in this game build.");
                return;
            }
            if (word == "clouds")
            {
                bool on = CloudsOn(mat);
                SetClouds(mat, !on);
                say($"Map clouds {(on ? "off" : "on")}.");
                return;
            }
            if (!ParseShotSize(words.Length > 1 ? words[1] : null, out int size, out string error))
            {
                say($"{MinimapName} scr: {error}.");
                return;
            }
            string world = WorldGenerator.instance?.m_world?.m_name ?? ZNet.World?.m_name ?? "world";
            string dir;
            try { dir = Path.Combine(Utils.GetSaveDataPath(FileHelpers.FileSource.Local), "BetterWorlds", "screenshots"); }
            catch (Exception) { dir = Path.Combine(WorldConfigStore.GlobalDir, "screenshots"); }
            string path = Path.Combine(dir, $"{WorldCacheFile.SafeFileName(world)}-{DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture)}.png");
            BetterWorldsDirector? host = BetterWorldsDirector.Instance;
            if (host == null)
            {
                say($"{MinimapName} scr: the Director is not running.");
                return;
            }
            host.StartCoroutine(SaveMap(map, mat, path, size, say));
            say($"Saving the map, {size} x {size} px...");
            return;
        }
        say($"{MinimapName} [clouds | scr [size]]: clouds turns the large map's clouds off and on; scr saves the large map as a PNG ({DefaultShotSize} px, or {MinShotSize} to {MaxShotSize}) into the save folder's BetterWorlds/screenshots.");
    }

    /// <summary>The size word of <c>scr</c>: none is <see cref="DefaultShotSize"/>; a number from <see cref="MinShotSize"/> to <see cref="MaxShotSize"/>. Pure.</summary>
    internal static bool ParseShotSize(string? text, out int size, out string error)
    {
        size = DefaultShotSize;
        error = "";
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!int.TryParse(text!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out size) || size < MinShotSize || size > MaxShotSize)
        {
            error = $"the size '{text}' is not a number from {MinShotSize} to {MaxShotSize}";
            size = DefaultShotSize;
            return false;
        }
        return true;
    }

    // The large map is a UnityEngine.UI RawImage; the Director does not reference that assembly, so its material is read by name.
    private static Material? LargeMapMaterial(Minimap map)
    {
        try
        {
            object? image = typeof(Minimap).GetField("m_mapImageLarge")?.GetValue(map);
            return image?.GetType().GetProperty("material")?.GetValue(image, null) as Material;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private const string CloudProperty = "_CloudTex";
    private static Texture? cloudTexture;
    private static Texture2D? transparent;

    private static bool CloudsOn(Material mat) => !mat.HasProperty(CloudProperty) || mat.GetTexture(CloudProperty) != transparent || transparent == null;

    private static void SetClouds(Material mat, bool on)
    {
        if (!mat.HasProperty(CloudProperty)) return;
        if (on)
        {
            if (transparent != null && mat.GetTexture(CloudProperty) == transparent && cloudTexture != null) mat.SetTexture(CloudProperty, cloudTexture);
            return;
        }
        if (transparent != null && mat.GetTexture(CloudProperty) == transparent) return;
        cloudTexture = mat.GetTexture(CloudProperty);
        if (transparent == null)
        {
            transparent = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            transparent.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
            transparent.Apply();
        }
        mat.SetTexture(CloudProperty, transparent);
    }

    private static GameObject Quad(float width, float height, float z, Material material)
    {
        var go = new GameObject("BetterWorlds map shot") { layer = ShotLayer };
        go.AddComponent<MeshRenderer>().sharedMaterial = material;
        var mesh = new Mesh
        {
            vertices = new[] { new Vector3(-width / 2, -height / 2, z), new Vector3(width / 2, -height / 2, z), new Vector3(-width / 2, height / 2, z), new Vector3(width / 2, height / 2, z) },
            triangles = new[] { 0, 2, 1, 2, 3, 1 },
            normals = new[] { -Vector3.forward, -Vector3.forward, -Vector3.forward, -Vector3.forward },
            uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) },
        };
        go.AddComponent<MeshFilter>().mesh = mesh;
        return go;
    }

    /// <summary>Better Continents' map shot: the large map's material on a quad, seen by an orthographic camera into a texture, written as a PNG (top row first).</summary>
    private static IEnumerator SaveMap(Minimap map, Material mat, string path, int size, Action<string> say)
    {
        bool wasLarge = map.m_largeRoot != null && map.m_largeRoot.activeSelf;
        if (!wasLarge)
        {
            map.SetMapMode(Minimap.MapMode.Large);
            map.CenterMap(Vector3.zero);
        }
        bool wasClouds = CloudsOn(mat);
        SetClouds(mat, false);
        GameObject? quad = null, cameraObject = null;
        RenderTexture? target = null;
        Texture2D? tex = null;
        string? error = null;
        try
        {
            quad = Quad(100f, 100f, 10f, mat);
            target = new RenderTexture(size, size, 24);
            cameraObject = new GameObject("BetterWorlds map camera") { layer = ShotLayer };
            Camera cam = cameraObject.AddComponent<Camera>();
            cam.targetTexture = target;
            cam.orthographic = true;
            cam.nearClipPlane = 0f;
            cam.farClipPlane = 100f;
            cam.orthographicSize = 50f;
            cam.cullingMask = 1 << ShotLayer;
            cam.Render();
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        yield return new WaitForEndOfFrame();
        try
        {
            if (error == null && target != null)
            {
                RenderTexture.active = target;
                tex = new Texture2D(size, size, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                Color32[] pixels = tex.GetPixels32();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var writer = new ExportPngWriter(path, size, size, 3, 8))
                {
                    var row = new byte[writer.RowBytes];
                    for (int y = size - 1; y >= 0; y--)          // a texture's row 0 is its bottom
                    {
                        int at = y * size;
                        for (int x = 0; x < size; x++)
                        {
                            Color32 c = pixels[at + x];
                            row[x * 3] = c.r;
                            row[x * 3 + 1] = c.g;
                            row[x * 3 + 2] = c.b;
                        }
                        writer.WriteRows(row, 0, 1);
                    }
                    writer.Complete();
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            RenderTexture.active = null;
            if (quad != null) UnityEngine.Object.Destroy(quad);
            if (cameraObject != null) UnityEngine.Object.Destroy(cameraObject);
            if (target != null) UnityEngine.Object.Destroy(target);
            if (tex != null) UnityEngine.Object.Destroy(tex);
            try
            {
                if (!wasLarge) map.SetMapMode(Minimap.MapMode.Small);
                if (wasClouds) SetClouds(mat, true);
            }
            catch (Exception) { /* the map went away */ }
        }
        say(error == null ? $"Map saved to {path} ({size} x {size} px)." : $"{MinimapName} scr failed: {error}");
    }
}
