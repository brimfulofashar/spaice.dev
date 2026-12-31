using System.Buffers.Binary;

namespace VersionControl.Git;

// Pack indexes and reftable footers use the same reflected CRC-32.
internal static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    internal static uint Append(uint crc, ReadOnlySpan<byte> bytes)
    {
        uint state = ~crc;
        var table = Table;
        while (bytes.Length >= 8)
        {
            uint a = BinaryPrimitives.ReadUInt32LittleEndian(bytes) ^ state;
            uint b = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
            state = table[7 * 256 + (byte)a] ^ table[6 * 256 + (byte)(a >> 8)] ^
                table[5 * 256 + (byte)(a >> 16)] ^ table[4 * 256 + (byte)(a >> 24)] ^
                table[3 * 256 + (byte)b] ^ table[2 * 256 + (byte)(b >> 8)] ^
                table[256 + (byte)(b >> 16)] ^ table[b >> 24];
            bytes = bytes[8..];
        }
        foreach (byte value in bytes) state = table[(byte)(state ^ value)] ^ (state >> 8);
        return ~state;
    }

    private static uint[] BuildTable()
    {
        // Slice n gives the contribution of a byte followed by n zero bytes.
        var table = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint state = i;
            for (int bit = 0; bit < 8; bit++)
                state = (state >> 1) ^ ((state & 1) == 0 ? 0u : 0xedb88320u);
            table[i] = state;
        }
        for (int i = 256; i < table.Length; i++)
        {
            uint state = table[i - 256];
            table[i] = table[(byte)state] ^ (state >> 8);
        }
        return table;
    }
}
