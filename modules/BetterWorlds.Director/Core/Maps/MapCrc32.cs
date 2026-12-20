// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Director.Core.Maps;

/// <summary>
/// CRC-32 (IEEE 802.3, as zip and PNG use), eight bytes at a time: a 16251 px heightmap file is 46 MB and a PNG chunk check or a fine-height record reads all of it.
/// Pure managed code; no Unity.
/// </summary>
public static class MapCrc32
{
    private static readonly uint[] Table = Build();

    private static uint[] Build()
    {
        // Table[k * 256 + n]: the CRC of byte n followed by k zero bytes; k = 0 is the plain table.
        var table = new uint[8 * 256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        for (int n = 0; n < 256; n++)
            for (int k = 1; k < 8; k++)
            {
                uint c = table[(k - 1) * 256 + n];
                table[k * 256 + n] = table[c & 0xFF] ^ (c >> 8);
            }
        return table;
    }

    /// <summary>The CRC-32 of <c>data[offset .. offset + count)</c> (zlib's crc32, which is what a PNG chunk and a fine-height record name).</summary>
    public static uint Compute(byte[] data, int offset, int count) => Continue(0, data, offset, count);

    /// <summary>The CRC-32 of what came before (0 for nothing) followed by <c>data[offset .. offset + count)</c>: a file's, a block at a time.</summary>
    public static uint Continue(uint before, byte[] data, int offset, int count)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (offset < 0 || count < 0 || offset > data.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
        uint[] t = Table;
        uint crc = ~before;
        int i = offset, end = offset + count;
        for (int fast = end - 8; i <= fast; i += 8)
        {
            uint low = crc ^ (uint)(data[i] | data[i + 1] << 8 | data[i + 2] << 16 | data[i + 3] << 24);
            crc = t[7 * 256 + (low & 0xFF)] ^ t[6 * 256 + ((low >> 8) & 0xFF)] ^ t[5 * 256 + ((low >> 16) & 0xFF)] ^ t[4 * 256 + (low >> 24)]
                ^ t[3 * 256 + data[i + 4]] ^ t[2 * 256 + data[i + 5]] ^ t[256 + data[i + 6]] ^ t[data[i + 7]];
        }
        for (; i < end; i++)
            crc = t[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}
