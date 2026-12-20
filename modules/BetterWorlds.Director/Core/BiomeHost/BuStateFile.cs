using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace BetterWorlds.Director.Core.BiomeHost;

/// <summary>What a look at a BiomeUpgrade state file found. Pure.</summary>
internal readonly struct BuStatePeek
{
    public readonly bool Ok;
    /// <summary>The writer's schema number (the file's <c>schema</c>), 0 when unreadable.</summary>
    public readonly int Schema;
    /// <summary>The file's <c>mode</c> text ("Off", "Native", "Upgraded"), "" when absent or unreadable.</summary>
    public readonly string Mode;
    public readonly string Problem;

    public BuStatePeek(bool ok, int schema, string mode, string problem) { Ok = ok; Schema = schema; Mode = mode; Problem = problem; }

    /// <summary>The state does something (a mode other than Off). An unreadable or mode-less file counts as active: it must never be skipped silently.</summary>
    public bool Active => !Ok || !string.Equals(Mode, "Off", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The BiomeUpgrade state of a world, stored in the world's BetterWorlds profile folder as <see cref="FileName"/> (CONTRACT: DESIGN.md of BiomeUpgrade, section 7). BetterWorlds does not
/// interpret it: the text is whatever <c>UpgradeState.ToJson()</c> wrote. This class only keeps it safe on disk:
/// <list type="bullet">
/// <item>written to a temporary file, flushed, then swapped in; the file it replaces becomes <c>&lt;name&gt;.bak</c> (BetterWorlds' kept name for every file it replaces; the BiomeUpgrade design calls it ".old"),
/// but only when that file is itself readable, so a damaged file can never overwrite a good <c>.bak</c>;</item>
/// <item>read from the file, or, when it is missing or unreadable, from the <c>.bak</c> (and said);</item>
/// <item>text that is not a JSON object with an integer <c>schema</c> of 1 or more is refused on write: nothing is stored that the reader would not accept;</item>
/// <item>a newer schema is no problem here (the reader of BiomeUpgrade ignores what it does not know); an older BetterWorlds does not know the file name and never touches it.</item>
/// </list>
/// The name ends in <c>_state.json</c>: BetterWorlds' rule for per-world bookkeeping, which never falls back to the global templates and is never shared. No Unity API: runs anywhere.
/// </summary>
internal static class BuStateFile
{
    public const string FileName = "biomeupgrade_state.json";
    private const string BakSuffix = ".bak";
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>Reads the shape of a state text. Never throws.</summary>
    public static BuStatePeek Peek(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new BuStatePeek(false, 0, "", "the file is empty");
        try
        {
            JToken root = JToken.Parse(text!);
            if (root is not JObject o) return new BuStatePeek(false, 0, "", "it is not a JSON object");
            JToken? schema = o["schema"];
            if (schema == null || schema.Type != JTokenType.Integer) return new BuStatePeek(false, 0, "", "it has no integer \"schema\"");
            long sc = schema.Value<long>();
            if (sc < 1 || sc > int.MaxValue) return new BuStatePeek(false, 0, "", "its \"schema\" is " + sc);
            string mode = o["mode"]?.Type == JTokenType.String ? o["mode"]!.Value<string>() ?? "" : "";
            return new BuStatePeek(true, (int)sc, mode, "");
        }
        catch (Exception ex)
        {
            return new BuStatePeek(false, 0, "", "it is not valid JSON (" + ex.Message + ")");
        }
    }

    /// <summary>Where each file of a state lives in a profile folder.</summary>
    public static string PathIn(string profileDir) => Path.Combine(profileDir, FileName);

    /// <summary>
    /// The state text of a profile folder: the file, or its <c>.bak</c> when the file is missing or unreadable. <paramref name="source"/> says which ("file", "backup", or "" when none),
    /// <paramref name="problem"/> what was wrong (empty when all is well; set whenever the backup was used or a file could not be read). Null when there is no usable state.
    /// </summary>
    public static string? Read(string? profileDir, out string source, out string problem)
    {
        source = "";
        problem = "";
        if (string.IsNullOrEmpty(profileDir)) return null;
        string path = PathIn(profileDir!);
        string? main = TryRead(path, out string mainError);
        if (main != null)
        {
            BuStatePeek p = Peek(main);
            if (p.Ok) { source = "file"; return main; }
            mainError = FileName + ": " + p.Problem;
        }
        string? bak = TryRead(path + BakSuffix, out string bakError);
        if (bak != null && Peek(bak).Ok)
        {
            source = "backup";
            problem = (mainError.Length > 0 ? mainError : FileName + " is missing") + "; the previous version (" + FileName + BakSuffix + ") is used instead.";
            return bak;
        }
        if (main != null) problem = mainError + (bak != null ? "; " + FileName + BakSuffix + ": " + Peek(bak).Problem : "; there is no usable " + FileName + BakSuffix);
        else if (mainError.Length > 0 && !mainError.EndsWith("not found", StringComparison.Ordinal)) problem = mainError;
        return null;
    }

    private static string? TryRead(string path, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(path)) { error = Path.GetFileName(path) + " not found"; return null; }
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > 64L * 1024 * 1024) { error = Path.GetFileName(path) + " is over 64 MiB"; return null; }
            var buf = new byte[fs.Length];
            int read = 0;
            while (read < buf.Length)
            {
                int n = fs.Read(buf, read, buf.Length - read);
                if (n <= 0) break;
                read += n;
            }
            int skip = read >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF ? 3 : 0;
            return Utf8NoBom.GetString(buf, skip, read - skip);
        }
        catch (Exception ex)
        {
            error = Path.GetFileName(path) + ": " + ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Stores <paramref name="text"/> as the state of the profile folder. False with <paramref name="error"/> and the file untouched when the text is not a state (see <see cref="Peek"/>) or the
    /// disk refuses. Writing the text the file already holds changes nothing (no new <c>.bak</c>). The folder must exist: it is the world's profile, made by BetterWorlds when the world began.
    /// </summary>
    public static bool Write(string profileDir, string text, out string error)
    {
        error = "";
        BuStatePeek peek = Peek(text);
        if (!peek.Ok) { error = "this is not a BiomeUpgrade state: " + peek.Problem; return false; }
        if (!Directory.Exists(profileDir)) { error = "the world's profile folder does not exist yet"; return false; }
        string path = PathIn(profileDir);
        string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
        try
        {
            byte[] data = Utf8NoBom.GetBytes(text);
            string? existing = File.Exists(path) ? TryRead(path, out _) : null;
            if (existing != null && string.Equals(existing, text, StringComparison.Ordinal)) return true;
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            if (File.Exists(path))
            {
                bool previousUsable = existing != null && Peek(existing).Ok;
                if (previousUsable)
                {
                    try { File.Replace(tmp, path, path + BakSuffix); }
                    catch (Exception)
                    {
                        // Replace is not everywhere (some Mono / Wine file systems): keep the previous one by hand, then swap by a rename.
                        try { File.Copy(path, path + BakSuffix, true); } catch (Exception) { /* best effort */ }
                        MoveOver(tmp, path);
                    }
                }
                else
                {
                    MoveOver(tmp, path);            // a damaged file is replaced, and never copied over a good .bak
                }
            }
            else
            {
                File.Move(tmp, path);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { /* nothing more to do */ }
            return false;
        }
    }

    private static void MoveOver(string source, string dest)
    {
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(source, dest);
    }
}
