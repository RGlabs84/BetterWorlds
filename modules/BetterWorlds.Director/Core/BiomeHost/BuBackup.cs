using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BetterWorlds.Director.Core.BiomeHost;

/// <summary>
/// The backup BiomeUpgrade asks for before it changes a world (<c>IUpgradeHost.BackupWorld</c>). BetterWorlds' convention for anything that must survive a change to a world (the Better Continents upgrade's
/// <c>bc_sidecar_backup</c>, "Reset world to vanilla"'s <c>_reset_backup_*</c>) is a folder INSIDE the world's profile folder: Valheim prunes unknown files from its save folders, the profile folder is outside
/// them. This one is <c>&lt;profile&gt;/biomeupgrade_backup/&lt;UTC time&gt;_&lt;label&gt;/</c> with <c>save/</c> (the world's save: .db and .fwl and their .old, or the chunked world's folder) and <c>profile/</c> (the
/// profile folder's own files). Every copy is checked (length, and SHA-256 up to <see cref="HashLimitBytes"/>); the folder name is returned, an error throws and leaves nothing half-labelled
/// as done (the folder is renamed from <c>.partial</c> only when every file checked). No Unity API: runs anywhere.
/// </summary>
internal static class BuBackup
{
    public const string FolderName = "biomeupgrade_backup";
    public const long HashLimitBytes = 256L * 1024 * 1024;

    /// <summary>Makes the backup of the saves and the profile folder; returns the finished folder. Throws (IOException, InvalidOperationException) when it cannot make a complete one.</summary>
    /// <param name="savePaths">Files and folders of the save (<c>World.GetSavePaths()</c>); a missing one is skipped. For a file its <c>.old</c> sibling goes with it.</param>
    /// <param name="profileDir">The world's profile folder (null or missing: no profile part).</param>
    /// <param name="backupRoot">Where <see cref="FolderName"/> is made (the profile folder, or a place beside the profiles when the world has none).</param>
    public static string Make(IEnumerable<string> savePaths, string? profileDir, string backupRoot, string label, DateTime utcNow, out BackupReport report)
    {
        string stamp = utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string final = Path.Combine(backupRoot, FolderName, stamp + "_" + SafeLabel(label));
        string partial = final + ".partial";
        if (Directory.Exists(final) || Directory.Exists(partial)) throw new IOException("a backup with this time and label already exists: " + final);

        // what is to be copied, and how big
        var saveFiles = new List<(string src, string rel)>();
        foreach (string p in savePaths ?? Array.Empty<string>())
        {
            if (string.IsNullOrEmpty(p)) continue;
            string clean = p.TrimEnd('/', '\\');
            if (Directory.Exists(clean))
            {
                string name = Path.GetFileName(clean);
                foreach (string f in Directory.GetFiles(clean, "*", SearchOption.AllDirectories))
                    saveFiles.Add((f, Path.Combine("save", name, f.Substring(clean.Length).TrimStart('/', '\\'))));
            }
            else
            {
                if (File.Exists(clean)) saveFiles.Add((clean, Path.Combine("save", Path.GetFileName(clean))));
                if (File.Exists(clean + ".old")) saveFiles.Add((clean + ".old", Path.Combine("save", Path.GetFileName(clean) + ".old")));
            }
        }
        var profileFiles = new List<(string src, string rel)>();
        if (profileDir != null && Directory.Exists(profileDir))
        {
            foreach (string f in Directory.GetFiles(profileDir, "*", SearchOption.TopDirectoryOnly))
            {
                string n = Path.GetFileName(f);
                if (n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                profileFiles.Add((f, Path.Combine("profile", n)));
            }
        }
        if (saveFiles.Count == 0) throw new InvalidOperationException("the world has no save files to back up (not saved yet?)");

        long total = 0;
        foreach (var (src, _) in saveFiles) total += new FileInfo(src).Length;
        foreach (var (src, _) in profileFiles) total += new FileInfo(src).Length;
        Directory.CreateDirectory(Path.Combine(backupRoot, FolderName));
        long free = FreeSpace(backupRoot);
        if (free >= 0 && free < total + total / 10 + 16L * 1024 * 1024)
            throw new IOException($"not enough free space for the backup: {total / (1024 * 1024)} MiB needed (plus a margin), {free / (1024 * 1024)} MiB free at {backupRoot}");

        Directory.CreateDirectory(partial);
        int count = 0;
        try
        {
            foreach (var (src, rel) in saveFiles) { CopyChecked(src, Path.Combine(partial, rel)); count++; }
            foreach (var (src, rel) in profileFiles) { CopyChecked(src, Path.Combine(partial, rel)); count++; }
            Directory.Move(partial, final);
        }
        catch (Exception)
        {
            try { Directory.Delete(partial, true); } catch (Exception) { /* a leftover .partial is named as such and is not a backup */ }
            throw;
        }
        report = new BackupReport(final, count, total);
        return final;
    }

    internal readonly struct BackupReport
    {
        public readonly string Folder;
        public readonly int Files;
        public readonly long Bytes;
        public BackupReport(string folder, int files, long bytes) { Folder = folder; Files = files; Bytes = bytes; }
    }

    private static void CopyChecked(string src, string dest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(src, dest, false);
        long a = new FileInfo(src).Length, b = new FileInfo(dest).Length;
        if (a != b) throw new IOException($"the copy of '{Path.GetFileName(src)}' has {b} bytes, the original {a}");
        if (a <= HashLimitBytes && !string.Equals(Sha256(src), Sha256(dest), StringComparison.Ordinal))
            throw new IOException($"the copy of '{Path.GetFileName(src)}' does not match the original (the file changed while it was copied?)");
    }

    private static string Sha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sha = SHA256.Create();
        byte[] h = sha.ComputeHash(fs);
        var sb = new StringBuilder(h.Length * 2);
        foreach (byte x in h) sb.Append(x.ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static long FreeSpace(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            var drive = new DriveInfo(Path.GetPathRoot(full)!);
            return drive.AvailableFreeSpace;
        }
        catch (Exception) { return -1; }
    }

    internal static string SafeLabel(string? label)
    {
        var sb = new StringBuilder();
        foreach (char c in label ?? "")
        {
            if (sb.Length >= 40) break;
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-') sb.Append(c);
            else if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
        }
        string s = sb.ToString().Trim('_');
        return s.Length == 0 ? "backup" : s;
    }

    /// <summary>The game-bound entry: backs up <paramref name="world"/> (local saves only; a cloud save cannot be copied by file).</summary>
    internal static void Make(World world, string label)
    {
        if (world == null) throw new ArgumentNullException(nameof(world));
        if (world.m_fileSource != FileHelpers.FileSource.Local)
            throw new InvalidOperationException($"the world '{world.m_name}' is a {world.m_fileSource} save; BetterWorlds can back up local saves only. Copy it by hand first.");
        string? profile = WorldConfigStore.ExistingProfileDir(world);
        string root = profile ?? Path.Combine(WorldConfigStore.GlobalDir, "worlds", "_unprofiled_" + WorldConfigStore.BuildKey(world));
        string folder = Make(world.GetSavePaths(), profile, root, label, DateTime.UtcNow, out BackupReport r);
        BetterWorldsDirector.Log?.LogInfo($"[BiomeUpgrade] Backup of world '{world.m_name}' ('{label}'): {r.Files} file(s), {r.Bytes / (1024 * 1024)} MiB, in {folder}.");
    }
}
