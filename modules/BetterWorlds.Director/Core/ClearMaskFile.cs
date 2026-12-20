using System;
using System.Text;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The Tarn clear mask, <c>clearmask.clear</c> (BetterRoutes registers it as a synced worldgen file and reads it through <see cref="WorldConfigStore.ReadBytes"/>): ASCII <c>TARNCLR1</c>,
/// int32 n, float32 extent, then n x n bits. The Director only plumbs the file (template, new-world adoption, import, remote-admin upload, served to clients as a "file" blob like a picture) and
/// checks the header the way the reader does, so an upload that the reader would refuse is refused up front. A world without the file is untouched.
/// </summary>
internal static class ClearMaskFile
{
    public const string FileName = "clearmask.clear";
    public const int MaxSide = 16384;                    // the reader's limit (Roads/ClearBitmapSource.MaxSide)
    private const float MaxExtent = 300000f;

    public static bool IsClearMask(string? name) => string.Equals(name, FileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Why these bytes are not a clear mask the reader accepts (null = fine).</summary>
    public static string? Check(byte[]? data)
    {
        if (data == null || data.Length < 16) return "too short to be a Tarn clear mask";
        byte[] magic = Encoding.ASCII.GetBytes("TARNCLR1");
        for (int i = 0; i < magic.Length; i++)
            if (data[i] != magic[i]) return "not a Tarn clear mask (the file does not start with TARNCLR1)";
        int n = BitConverter.ToInt32(data, 8);
        float extent = BitConverter.ToSingle(data, 12);
        if (n < 1 || n > MaxSide) return $"the mask is {n} pixels a side; 1 to {MaxSide} are accepted";
        if (float.IsNaN(extent) || float.IsInfinity(extent) || extent < 1f || extent > MaxExtent) return $"the mask's extent {extent} m is not usable";
        long bytesNeeded = ((long)n * n + 7) / 8;
        if (data.LongLength - 16 < bytesNeeded) return $"the mask needs {bytesNeeded:N0} bytes of bits and has {data.LongLength - 16:N0}";
        return null;
    }
}
