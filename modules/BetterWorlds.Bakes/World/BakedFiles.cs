// New for BetterWorlds (P2: the files of a world's layer; design 3.2).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace BetterWorlds.Bakes;

// Small file helpers shared by the storage and the commands. Pure .NET (no game types), so the offline suite drives them directly.
internal static class BakedFiles
{
  public const string LayerFileName = "placements.bcp";
  public const string StateFileName = "bake_state.json";
  public const string BakeFolderName = "bake";

  // To a temp file in the same folder, flushed to the disk, then put in place: a stop in the middle leaves the old file or the new one, never half of
  // one and never none (File.Replace swaps them in one step; deleting the old file first would leave a moment with no file at all). A leftover
  // *.tmp is never read and is cleaned by the next prune. Throws IOException / UnauthorizedAccessException; the caller turns it into words.
  public static void WriteAtomic(string path, byte[] bytes, int length = -1)
  {
    string? dir = Path.GetDirectoryName(path);
    if (!string.IsNullOrEmpty(dir))
      Directory.CreateDirectory(dir);
    string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
    try
    {
      using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
      {
        file.Write(bytes, 0, length < 0 ? bytes.Length : length);
        file.Flush(true);
      }
      if (File.Exists(path))
      {
        try
        {
          File.Replace(tmp, path, null);
        }
        catch (Exception e) when (e is PlatformNotSupportedException || e is IOException)
        {
          // Replace is not available everywhere (some Mono/Wine file systems): put the new bytes over the old ones, still from a flushed file.
          File.Copy(tmp, path, true);
          File.Delete(tmp);
        }
      }
      else
        File.Move(tmp, path);
    }
    catch
    {
      try
      {
        if (File.Exists(tmp))
          File.Delete(tmp);
      }
      catch (Exception)
      {
        // Nothing more can be done about a temp file we cannot delete.
      }
      throw;
    }
  }

  // A folder name that is the same for every machine: invalid file-name characters become '_'.
  public static string SafeName(string name)
  {
    var bad = Path.GetInvalidFileNameChars();
    var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
    return s.Length == 0 ? "world" : s;
  }

  public static string KeptName(uint revision, string id) => $"layer-r{revision.ToString(CultureInfo.InvariantCulture)}-{Id8(id)}.bcp";

  public static string Id8(string id) => id.Length >= 8 ? id.Substring(0, 8).ToLowerInvariant() : id.ToLowerInvariant();

  // layer-r<rev>-<id8>.bcp -> (rev, id8); false for any other name.
  public static bool TryParseKept(string fileName, out uint revision, out string id8)
  {
    revision = 0;
    id8 = "";
    if (!fileName.StartsWith("layer-r", StringComparison.Ordinal) || !fileName.EndsWith(".bcp", StringComparison.Ordinal))
      return false;
    string middle = fileName.Substring(7, fileName.Length - 7 - 4);
    int dash = middle.IndexOf('-');
    if (dash <= 0 || dash == middle.Length - 1)
      return false;
    id8 = middle.Substring(dash + 1);
    return uint.TryParse(middle.Substring(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out revision) && id8.Length == 8 && id8.All(Uri.IsHexDigit);
  }

  // Whether a file holds the layer a snapshot was read from: the same length and the same CRC trailer (the layer's own last four bytes), then the
  // same bytes. Cheap for the usual "is this the file I wrote" question (a watcher event after a self-write).
  public static bool SameAs(string path, BakedLayer layer)
  {
    try
    {
      var info = new FileInfo(path);
      if (!info.Exists || info.Length != layer.Length)
        return false;
      using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
      var tail = new byte[4];
      file.Seek(-4, SeekOrigin.End);
      if (file.Read(tail, 0, 4) != 4)
        return false;
      for (int i = 0; i < 4; i++)
        if (tail[i] != layer.Bytes[layer.Length - 4 + i])
          return false;
      file.Seek(0, SeekOrigin.Begin);
      var buffer = new byte[81920];
      int at = 0;
      while (at < layer.Length)
      {
        int n = file.Read(buffer, 0, Math.Min(buffer.Length, layer.Length - at));
        if (n <= 0)
          return false;
        for (int i = 0; i < n; i++)
          if (buffer[i] != layer.Bytes[at + i])
            return false;
        at += n;
      }
      return true;
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
    {
      return false;
    }
  }

  // Reads a whole file up to a cap (the format's MaxLayer): null with the reason when it is missing, too big or unreadable.
  public static byte[]? ReadCapped(string path, out string error)
  {
    error = "";
    try
    {
      using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
      if (file.Length > BakedFormat.MaxLayer)
      {
        error = $"it has {file.Length:N0} bytes, over the {BakedFormat.MaxLayer / (1024 * 1024)} MB format 1 allows";
        return null;
      }
      var bytes = new byte[file.Length];
      int at = 0;
      while (at < bytes.Length)
      {
        int n = file.Read(bytes, at, bytes.Length - at);
        if (n <= 0)
          break;
        at += n;
      }
      if (at != bytes.Length)
        Array.Resize(ref bytes, at);
      return bytes;
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
    {
      error = e.Message;
      return null;
    }
  }
}
