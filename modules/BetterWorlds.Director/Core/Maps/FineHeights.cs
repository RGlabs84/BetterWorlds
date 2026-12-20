// Derived from Better Continents 10 (LGPL-2.1).

using System;
using System.Collections.Generic;
using System.Globalization;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>How serious a note about a map file is (what the caller logs it as).</summary>
public enum MapNoteLevel
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>One line the map code has for the log, with how loudly to say it.</summary>
public readonly struct MapNote
{
    public readonly MapNoteLevel Level;
    public readonly string Text;
    /// <summary>The note says a picture could not be decoded here (not that its content is wrong): a client must not go on without a map the server may have read.</summary>
    public readonly bool DecodeFailure;
    public MapNote(MapNoteLevel level, string text, bool decodeFailure = false) { Level = level; Text = text; DecodeFailure = decodeFailure; }
    public override string ToString() => Text;
}

/// <summary>
/// Fine heights, format 1: a <c>heightmap-fine.png</c> beside a <c>heightmap.png</c> gives it 8 more bits. A heightmap.png holds 16-bit heights, so one step of it is 200 * Heightmap Amount / 65535 metres:
/// 1.5 cm at Amount 5, 4.4 cm at 14.3. Ground that climbs by less than a step a pixel climbs in terraces. The fine file (the same size, 8-bit grey, '-fine' before the name's extension) holds for every pixel
/// a signed offset f in 1/256 of a step; with c the heightmap's value,
/// <code>N = 256 c + f      v = N / 16776960      metres = (v * Heightmap Amount - 0.15 + Sea Level Adjustment) * 200</code>
/// so a pixel with f = 0 reads exactly as c / 65535 always did. An optional text chunk in the fine file (keyword BetterContinents) says
/// <c>Fine Format = 1; Fine Bits = 4; Heightmap CRC-32 = 89ABCDEF</c>: the CRC-32 of the whole heightmap.png file the fine file was made for, so that one edited since is not refined by it.
/// The format, the record and the checks are Better Continents 10's (<c>tools/fine_ref.py</c> is its reference). Pure: no Unity.
/// </summary>
public static class FineHeights
{
    /// <summary>The fine format this code reads.</summary>
    public const int Format = 1;

    /// <summary>N = v * Scale: 65535 steps of 256.</summary>
    public const double Scale = 65535 * 256;

    /// <summary>The most bits a fine file can use: all of its bytes.</summary>
    public const int MaxBits = 8;

    /// <summary>The keyword of the record's text chunk.</summary>
    public const string RecordKeyword = "BetterContinents";

    /// <summary>The file name of a heightmap's fine file: '-fine' before the name's last extension ('.png' when the name has none): heightmap.png gives heightmap-fine.png.</summary>
    public static string FinePath(string heightmapName)
    {
        if (string.IsNullOrEmpty(heightmapName)) return "heightmap-fine.png";
        int slash = Math.Max(heightmapName.LastIndexOf('/'), heightmapName.LastIndexOf('\\'));
        string folder = heightmapName.Substring(0, slash + 1);
        string name = heightmapName.Substring(slash + 1);
        int dot = name.LastIndexOf('.');
        string stem, extension;
        if (dot < 0 || dot == name.Length - 1)
        {
            stem = dot >= 0 ? name.Substring(0, dot) : name;
            extension = ".png";
        }
        else
        {
            stem = name.Substring(0, dot);
            extension = name.Substring(dot);
        }
        return folder + stem + "-fine" + extension;
    }

    /// <summary>How many bits the fine bytes use, from the OR of all of them: 8 less the zero bits at the end; 0 when every byte is 0.</summary>
    public static int BitsUsed(int orOfBytes)
    {
        orOfBytes &= 0xFF;
        if (orOfBytes == 0) return 0;
        int trailing = 0;
        while ((orOfBytes & 1) == 0)
        {
            orOfBytes >>= 1;
            trailing++;
        }
        return MaxBits - trailing;
    }

    /// <summary>The text a fine file's record holds, for the heightmap.png file whose bytes have this CRC-32.</summary>
    public static string RecordText(int bits, uint heightmapCrc)
        => string.Format(CultureInfo.InvariantCulture, "Fine Format = {0}; Fine Bits = {1}; Heightmap CRC-32 = {2:X8}", Format, bits, heightmapCrc);

    /// <summary>What a fine file's record says: the parts that read (null for the ones that are not there).</summary>
    public sealed class Record
    {
        public long? Format;
        public long? Bits;
        public uint? HeightmapCrc;
        public bool Any => Format != null || Bits != null || HeightmapCrc != null;
    }

    /// <summary>
    /// The record among a PNG's text chunks: the first BetterContinents text with any fine part. Parts are 'key = value', split at ';' and at '='; keys must match exactly (spaces around them aside);
    /// a value that does not read is skipped. Null when there is none.
    /// </summary>
    public static Record? ReadRecord(IEnumerable<KeyValuePair<string, string>> texts)
    {
        foreach (KeyValuePair<string, string> t in texts)
        {
            if (t.Key != RecordKeyword) continue;
            var record = new Record();
            foreach (string part in t.Value.Split(';'))
            {
                string[] kv = part.Split('=');
                if (kv.Length != 2) continue;
                string key = kv[0].Trim(), value = kv[1].Trim();
                if ((key == "Fine Format" || key == "Fine Bits") && Integer(value) is long number)
                {
                    if (key == "Fine Format") record.Format = number;
                    else record.Bits = number;
                }
                else if (key == "Heightmap CRC-32" && Crc(value) is uint crc)
                    record.HeightmapCrc = crc;
            }
            if (record.Any) return record;
        }
        return null;
    }

    // [+-]?[0-9]+ (ASCII digits); a number too large for a long is as far from 1 as it can be.
    private static long? Integer(string value)
    {
        int at = value.Length > 0 && (value[0] == '+' || value[0] == '-') ? 1 : 0;
        if (at == value.Length) return null;
        for (int i = at; i < value.Length; i++)
            if (value[i] < '0' || value[i] > '9') return null;
        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)) return number;
        return value[0] == '-' ? long.MinValue : long.MaxValue;
    }

    // [0-9A-Fa-f]+ up to 0xFFFFFFFF, leading zeros as many as there are.
    private static uint? Crc(string value)
    {
        if (value.Length == 0) return null;
        foreach (char c in value)
            if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F')) return null;
        string digits = value.TrimStart('0');
        if (digits.Length > 8) return null;
        return digits.Length == 0 ? 0u : uint.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }

    /// <summary>A length in metres, as the log says it: 24.7 cm, 1.5 cm, 0.97 mm, 1.25 m.</summary>
    public static string Length(double metres)
        => metres >= 1 ? string.Format(CultureInfo.InvariantCulture, "{0:0.##} m", metres)
         : metres >= 0.01 ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} cm", metres * 100)
         : string.Format(CultureInfo.InvariantCulture, "{0:0.##} mm", metres * 1000);

    /// <summary>One step of a 16-bit heightmap, in metres, at a Heightmap Amount.</summary>
    public static double Step(float heightmapAmount) => 200.0 * heightmapAmount / 65535.0;

    /// <summary>One step divided by the bits the fine bytes use.</summary>
    public static double Resolution(float heightmapAmount, int bits) => Step(heightmapAmount) / (1 << bits);

    /// <summary>
    /// The bilinear blend of four pixels read as N = 256 c + f (f signed), the way fine heights read them: a whole number below 2^24 and so exact in a float; the blend of those, then one multiplication
    /// in double and one rounding to a float (v = N / 16776960, which for f = 0 is the float the coarse path reads, c / 65535, at the pixel's centre).
    /// </summary>
    public static float BlendFine(ushort c00, byte f00, ushort c10, byte f10, ushort c01, byte f01, ushort c11, byte f11, float xd, float yd)
    {
        float n00 = (c00 << 8) + (sbyte)f00;
        float n10 = (c10 << 8) + (sbyte)f10;
        float n01 = (c01 << 8) + (sbyte)f01;
        float n11 = (c11 << 8) + (sbyte)f11;
        float n = MapMath.Lerp(MapMath.Lerp(n00, n10, xd), MapMath.Lerp(n01, n11, xd), yd);
        return (float)(n * (1.0 / Scale));
    }

    /// <summary>What reading a heightmap's fine file made.</summary>
    public sealed class Result
    {
        /// <summary>The fine bytes (same size as the heightmap), or null when the file is not used (the reason is in <see cref="Notes"/>) or there is none.</summary>
        public MapGrid8? Grid;
        /// <summary>How many bits of the byte the file uses (1 to 8); 0 with no grid.</summary>
        public int Bits;
        /// <summary>Why the file is not used, what it gives, and so on, in the order the checks ran.</summary>
        public readonly List<MapNote> Notes = new List<MapNote>();
        /// <summary>The CRC-32 of the heightmap file (computed when the record named one).</summary>
        public uint? HeightmapCrc;
    }

    private static void Say(Result r, MapNoteLevel level, string text, bool decodeFailure = false) => r.Notes.Add(new MapNote(level, "Fine heights: " + text, decodeFailure));

    /// <summary>
    /// Reads a heightmap's fine file with the checks (and their messages) of <c>tools/fine_ref.py judge</c>, in its order: the heightmap is 16-bit grey (grey, or grey and alpha); the fine file reads, is
    /// 8-bit grey, is the heightmap's size; its record's format is 1; the record's CRC-32 is the heightmap file's; not every byte is 0. Why a file is not used goes in <see cref="Result.Notes"/>; nothing
    /// is thrown, and a missing file (<paramref name="fineBytes"/> null) is silent.
    /// </summary>
    /// <param name="heightmapBytes">The whole heightmap.png file.</param>
    /// <param name="coarse">Its header (already read).</param>
    public static Result Read(byte[] heightmapBytes, PngHeader coarse, string heightmapName, byte[]? fineBytes, string fineName, float heightmapAmount)
    {
        var result = new Result();
        if (fineBytes == null || fineBytes.Length == 0) return result;
        string hn = heightmapName, fn = fineName;
        try
        {
            if (coarse.BitDepth != 16 || !(coarse.ColorType == 0 || coarse.ColorType == 4))
            {
                Say(result, MapNoteLevel.Warning, $"{fn} is not read: {hn} is {coarse.Describe()}; fine heights refine a 16-bit grey heightmap (grey, or grey and alpha).");
                return result;
            }
            PngHeader png;
            try
            {
                png = PngHeader.Read(fineBytes, fn);
            }
            catch (PngRowsException e)
            {
                Say(result, MapNoteLevel.Error, $"{fn} cannot be read: {e.Message}.", true);
                return result;
            }
            if (png.Width > MapsSettings.MaxMapSize || png.Height > MapsSettings.MaxMapSize)
            {
                Say(result, MapNoteLevel.Error, $"{fn} is {png.Width} x {png.Height} pixels, and the largest map this machine reads is {MapsSettings.MaxMapSize} x {MapsSettings.MaxMapSize} ([Maps] Max Map Size).", true);
                return result;
            }
            if (png.BitDepth != 8 || png.ColorType != 0)
            {
                Say(result, MapNoteLevel.Error, $"{fn} is {png.Describe()}; it must be 8-bit grey (no alpha, no palette).");
                return result;
            }
            if (png.Width != coarse.Width || png.Height != coarse.Height)
            {
                Say(result, MapNoteLevel.Error, $"{fn} is {png.Width} x {png.Height} pixels and {hn} is {coarse.Width} x {coarse.Height}; they must be the same size.");
                return result;
            }
            Record? record = ReadRecord(png.Texts);
            if (record?.Format is long format && format != Format)
            {
                Say(result, MapNoteLevel.Warning, $"{fn} is in fine format {format}, which this version cannot read.");
                return result;
            }
            if (record?.HeightmapCrc is uint named)
            {
                uint actual = MapCrc32.Compute(heightmapBytes, 0, heightmapBytes.Length);
                result.HeightmapCrc = actual;
                if (named != actual)
                {
                    Say(result, MapNoteLevel.Warning, string.Format(CultureInfo.InvariantCulture,
                        "{0} was made for another {1} (its record names CRC-32 {2:X8}; this one is {3:X8}). If {1} was edited, make {0} again or delete it.", fn, hn, named, actual));
                    return result;
                }
            }
            // A heightmap that is no square is refused by the map's own load, which says so.
            if (coarse.Width != coarse.Height) return result;

            MapGrid8? grid = MapLoader.Grey8(fineBytes, png, fn, out string? problem, out int used);
            if (grid == null)
            {
                Say(result, MapNoteLevel.Error, $"{fn} cannot be read: its image data cannot be read ({problem}).", true);
                return result;
            }
            int bits = BitsUsed(used);
            if (bits == 0)
            {
                Say(result, MapNoteLevel.Info, $"every byte of {fn} is 0, so it changes nothing: the world is the one {hn} makes alone.");
                return result;
            }
            result.Grid = grid;
            result.Bits = bits;
            double perPixel = grid.HeldBytes * 8.0 / ((double)coarse.Width * coarse.Height);
            Say(result, MapNoteLevel.Info, string.Format(CultureInfo.InvariantCulture,
                "{0} refines {1} with {2} bits a pixel: ground in steps of {3} at Heightmap Amount {4} ({1} alone: {5}), {6} held ({7}).",
                fn, hn, bits, Length(Resolution(heightmapAmount, bits)), heightmapAmount, Length(Step(heightmapAmount)), MapLoader.Megabytes(grid.HeldBytes), grid.Tiled ? $"tiles, {perPixel:0.00} bits a pixel" : "flat"));
            return result;
        }
        catch (Exception e)
        {
            Say(result, MapNoteLevel.Error, $"{fn} cannot be read: {e.Message}.", true);
            result.Grid = null;
            result.Bits = 0;
            return result;
        }
    }
}
