// Derived from Better Continents 10 (LGPL-2.1): WorldExport's static surface (Start, Cancel, CanExport, StatusLines, Say, Drive).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BetterWorlds.Director.Core.Export;

/// <summary>
/// BetterWorlds' world export (<c>bw_export</c>, the Studio's Export tab): dumps the LOADED world, as the game draws it, into a BetterWorlds project folder that the Studio, the in-game import and the launcher
/// read as they are. One export at a time. A coroutine (<see cref="ExportBehaviour"/>) steps the job once a frame; the sampling runs on worker threads, so the main thread only polls. Everything here is main
/// thread. Exports go to <c>&lt;BepInEx config&gt;/BetterWorlds/projects/&lt;world&gt;/export-&lt;time&gt;/</c>, where the Utilities tab's "Scan for projects" finds them.
/// </summary>
public static class WorldExport
{
    internal static readonly ExportState State = new();

    /// <summary>An export is running (sampling, writing, or cleaning up after a cancel).</summary>
    public static bool IsRunning { get; private set; }
    /// <summary>What it is doing: "Sampling heights", ... then "Done", "Cancelled" or "Failed"; "Idle" before the first.</summary>
    public static string Phase => State.Phase;
    /// <summary>0..100 of the current phase.</summary>
    public static float Progress => State.Progress;
    /// <summary>0..100 of the whole export.</summary>
    public static float Overall => State.Overall;
    /// <summary>The folder of the last export that finished.</summary>
    public static string? LastExportDir { get; private set; }
    /// <summary>What the last export that finished came to, a line each.</summary>
    public static IReadOnlyList<string> LastSummary { get; private set; } = new List<string>();
    /// <summary>The folder the running export writes; null when none runs.</summary>
    public static string? RunningDir { get; private set; }
    /// <summary>Why the last export failed or could not start; null after a success.</summary>
    public static string? LastError { get; private set; }
    /// <summary>Counts every export that ended (a success, a cancel or a failure), so a screen can see that one ended.</summary>
    public static int Generation { get; private set; }

    /// <summary>The admin a dedicated server runs the export for (<c>bw_export server ...</c>): what <see cref="Say"/> says reaches their console too, until the export ends.</summary>
    internal static Action<string>? Echo;
    /// <summary>Starts the driving coroutine; set by <see cref="ExportBehaviour"/> (null offline: the harness steps <see cref="Drive"/> itself).</summary>
    internal static Func<IEnumerator, bool>? Starter;
    /// <summary>The offline harness's ear (every line <see cref="Say"/> says).</summary>
    internal static Action<string, bool>? TestSink;

    /// <summary>&lt;BepInEx config&gt;/BetterWorlds/projects: where exports go (the importer's scan looks here).</summary>
    public static string ExportsRoot => Path.Combine(WorldConfigStore.GlobalDir, "projects");

    /// <summary>The folder a new export of world <paramref name="worldName"/> gets: <c>projects/&lt;world&gt;/export-&lt;yyyy-MM-dd-HH-mm-ss&gt;</c>, with -2, -3 ... when two start in one second.</summary>
    public static string DefaultExportDir(string worldName, DateTime when)
    {
        string baseDir = Path.GetFullPath(Path.Combine(ExportsRoot, SafeFileName(worldName), "export-" + when.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture)));
        string full = baseDir;
        for (int k = 2; Directory.Exists(full); k++) full = $"{baseDir}-{k}";
        return full;
    }

    /// <summary>Whether an export can start now: nothing runs, this machine may export (Allow Export: the server's say on a client), and a world is loaded.</summary>
    public static bool CanExport(out string reason)
    {
        reason = "";
        if (IsRunning)
        {
            reason = "an export is already running";
            return false;
        }
        string? blocked;
        try { blocked = WorldExportSettings.BlockedReason(); }
        catch (Exception ex) { blocked = "the Allow Export check failed (" + ex.Message + ")"; }
        if (blocked != null)
        {
            reason = blocked;
            return false;
        }
        WorldGenerator? wg = WorldGenerator.instance;
        if (ZNet.instance == null || wg == null || wg.m_world == null || wg.m_world.m_menu)
        {
            reason = "no world is loaded";
            return false;
        }
        return true;
    }

    /// <summary>Starts an export of the loaded world with <paramref name="options"/>. False with <see cref="LastError"/> when it cannot start. Main thread.</summary>
    public static bool Start(WorldExportOptions options)
    {
        string? error = null;
        GameExportWorld? world = null;
        if (options == null) error = "no options";
        else if (!CanExport(out string reason)) error = reason;
        else error = options.Validate(WorldExportSettings.SizeLimit);
        if (error == null)
        {
            world = GameExportWorld.TryMake(out string why);
            if (world == null) error = why;
        }
        string dir = "";
        if (error == null)
        {
            try { dir = DefaultExportDir(world!.Facts.WorldName, DateTime.Now); }
            catch (Exception ex) { error = "cannot use the export folder: " + ex.Message; }
        }
        if (error != null)
        {
            LastError = error;
            BetterWorldsDirector.Log?.LogWarning("[Export] World export cannot start: " + error);
            return false;
        }
        Func<IEnumerator, bool>? starter = Starter;
        if (starter == null)
        {
            LastError = "the export's driver is not running (the Director did not finish starting)";
            return false;
        }
        return StartWith(world!, options!, dir, starter);
    }

    /// <summary>
    /// Starts an export of <paramref name="world"/> into <paramref name="dir"/> (which must be empty or new), driven by <paramref name="starter"/>. The offline harness calls this with a fake world and a
    /// starter that keeps the coroutine to step it. False with <see cref="LastError"/> when it cannot start.
    /// </summary>
    internal static bool StartWith(IExportWorld world, WorldExportOptions options, string dir, Func<IEnumerator, bool> starter)
    {
        if (IsRunning)
        {
            LastError = "an export is already running";
            return false;
        }
        string full;
        try
        {
            full = Path.GetFullPath(dir.Trim());
            if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any())
            {
                LastError = $"{full} is not empty";
                return false;
            }
        }
        catch (Exception ex)
        {
            LastError = "cannot use the export folder: " + ex.Message;
            return false;
        }
        WorldExportJob job;
        try
        {
            job = new WorldExportJob(world, options, full, State, Say, DateTime.Now);
        }
        catch (Exception ex)
        {
            LastError = "cannot prepare the export: " + ex.Message;
            BetterWorldsDirector.Log?.LogError("[Export] " + ex);
            return false;
        }
        IsRunning = true;
        RunningDir = full;
        State.CancelRequested = false;
        State.Phase = "Starting";
        State.Progress = 0f;
        State.Overall = 0f;
        LastError = null;
        bool started;
        try { started = starter(Drive(job)); }
        catch (Exception ex)
        {
            started = false;
            LastError = "the export could not start: " + ex.Message;
        }
        if (!started)
        {
            IsRunning = false;
            RunningDir = null;
            LastError ??= "the export could not start";
            return false;
        }
        return true;
    }

    /// <summary>Stops the running export at its next row and deletes the files it has written.</summary>
    public static void Cancel()
    {
        if (!IsRunning || State.CancelRequested) return;
        State.CancelRequested = true;
        State.Phase = "Cancelling";
        BetterWorldsDirector.Log?.LogInfo("[Export] World export: cancel requested.");
    }

    /// <summary>Human-readable state, one line each, for the console.</summary>
    public static List<string> StatusLines()
    {
        var lines = new List<string>();
        if (IsRunning) lines.Add($"World export: {Phase} {Progress:0}% (overall {Overall:0}%) -> {RunningDir}");
        else lines.Add($"World export: {Phase}");
        if (LastExportDir != null) lines.Add($"Last export: {LastExportDir}");
        if (LastError != null) lines.Add($"Last error: {LastError}");
        if (!IsRunning && !CanExport(out string reason)) lines.Add($"Cannot export now: {reason}");
        return lines;
    }

    /// <summary>Logs, tells the admin it runs for, and prints to the in-game console when there is one. Main thread.</summary>
    internal static void Say(string message, bool warning = false)
    {
        try
        {
            if (warning) BetterWorldsDirector.Log?.LogWarning("[Export] " + message);
            else BetterWorldsDirector.Log?.LogInfo("[Export] " + message);
        }
        catch (Exception) { /* the log is the log */ }
        try { TestSink?.Invoke(message, warning); } catch (Exception) { }
        try { Echo?.Invoke(message); } catch (Exception) { /* the admin left */ }
        try
        {
            Console? console = Console.instance;
            if (console != null) console.Print(message);
        }
        catch (Exception) { /* no console on this machine: the log line is the record */ }
    }

    /// <summary>
    /// The coroutine: steps the job and never lets an exception escape into Unity. A failure or a cancel waits for the work in flight, then the job deletes its partial files; the state is reset either way.
    /// </summary>
    internal static IEnumerator Drive(WorldExportJob job)
    {
        IEnumerator? steps = null;
        Exception? failure = null;
        bool cancelled = false;
        try { steps = job.Run().GetEnumerator(); }
        catch (Exception ex) { failure = ex; }
        while (steps != null)
        {
            try
            {
                if (!steps.MoveNext()) break;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                failure = ex;
                break;
            }
            yield return null;
        }
        if (failure != null || cancelled)
        {
            State.CancelRequested = true;
            while (job.Pending != null && !job.Pending.IsCompleted) yield return null;
        }
        try
        {
            job.Finish(failure, cancelled);
            if (failure == null && !cancelled)
            {
                LastExportDir = job.Folder;
                LastError = null;
                LastSummary = job.SummaryLines;
                State.Phase = "Done";
                State.Progress = 100f;
                State.Overall = 100f;
                Say($"World export finished: {job.Folder}");
                foreach (string line in job.SummaryLines) Say("World export: " + line);
                Say("World export: README.txt in the folder says how to make a world from it.");
            }
            else if (failure == null)
            {
                State.Phase = "Cancelled";
                Say("World export cancelled; its partial files were deleted.");
            }
            else
            {
                State.Phase = "Failed";
                LastError = failure.Message;
                BetterWorldsDirector.Log?.LogError("[Export] World export failed: " + failure);
                Say($"World export failed: {failure.Message}. Its partial files were deleted.", warning: true);
            }
        }
        catch (Exception ex)
        {
            BetterWorldsDirector.Log?.LogError("[Export] World export: finishing failed: " + ex);
        }
        finally
        {
            Echo = null;
            State.CancelRequested = false;
            IsRunning = false;
            RunningDir = null;
            Generation++;
        }
    }

    internal static string SafeFileName(string name)
    {
        char[] bad = Path.GetInvalidFileNameChars();
        string s = new string((name ?? "").Select(c => bad.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray()).Trim().Trim('.');
        return s.Length == 0 ? "world" : s;
    }
}
