// New for BetterWorlds (P2: bake_state.json; design 3.2).

using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace BetterWorlds.Bakes;

// worlds/<key>/bake_state.json: what the server last applied. A "*_state.json" name is per-world only in the Director's store (it never falls back to the
// templates). AppliedId is how a world start finds out that placements.bcp was replaced while the server was off. Written atomically by the storage.
// The member names are the file's keys; Newtonsoft reads them case-insensitively and each is written once.
internal sealed class BakeStateFile
{
  // The SHA-256 (hex) of the layer that is applied.
  public string AppliedId = "";
  public uint AppliedRevision;
  // ISO-8601 UTC.
  public string LoadedAt = "";
  public string LoadedBy = "";
  // The SHA-256 of the layer that was applied before this one ("" when none): the target of 'undo'.
  public string PreviousId = "";
  // The operation number the next load takes (informational: the layer's registry decides).
  public int NextOperation = 1;
  // The SHA-256 of the compiler's file that was last merged in by a load or a world start. A world start that finds placements.bcp equal to it
  // changes nothing (a launcher that copies the same compile into the world folder at every start must not bump the revision each time).
  public string IncomingId = "";

  public static BakeStateFile? TryRead(string path, out string error)
  {
    error = "";
    try
    {
      if (!File.Exists(path))
        return null;
      string text = File.ReadAllText(path, Encoding.UTF8);
      var state = JsonConvert.DeserializeObject<BakeStateFile>(text);
      if (state == null)
      {
        error = "it is empty";
        return null;
      }
      state.AppliedId = (state.AppliedId ?? "").ToLowerInvariant();
      state.PreviousId = (state.PreviousId ?? "").ToLowerInvariant();
      state.IncomingId = (state.IncomingId ?? "").ToLowerInvariant();
      state.LoadedAt ??= "";
      state.LoadedBy ??= "";
      return state;
    }
    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
    {
      error = e.Message;
      return null;
    }
  }

  public void Write(string path)
  {
    string text = JsonConvert.SerializeObject(this, Formatting.Indented);
    BakedFiles.WriteAtomic(path, Encoding.UTF8.GetBytes(text));
  }

  public static string Now() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
}
