using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace VersionControl.Git;

// Decode fixed blocks and small single dynamic blocks without allocating
// a stream per entry. Any unsupported encoding or failed check goes
// through the normal zlib reader from the beginning of the entry.
internal static partial class SmallInflater
{
    private static readonly ushort[] Symbols = CreateTable();
    private static ReadOnlySpan<ushort> Lengths =>
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static ReadOnlySpan<byte> DistanceCodes =>
        [0, 16, 8, 24, 4, 20, 12, 28, 2, 18, 10, 26, 6, 22, 14, 30, 1, 17, 9, 25, 5, 21, 13, 29, 3, 19, 11, 27, 7, 23, 15, 31];

    // RFC 1951 section 3.2.6. Index by the next nine bits in wire order.
    private static ushort[] CreateTable()
    {
        var table = new ushort[512];
        Add(0, 143, 8, 48);
        Add(144, 255, 9, 400);
        Add(256, 279, 7, 0);
        Add(280, 287, 8, 192);
        return table;

        void Add(int first, int last, int bits, int code)
        {
            for (int symbol = first; symbol <= last; symbol++, code++)
            {
                int reverse = 0;
                for (int i = 0; i < bits; i++)
                    reverse = (reverse << 1) | ((code >> i) & 1);
                for (int i = reverse; i < table.Length; i += 1 << bits)
                    table[i] = (ushort)((bits << 9) | symbol);
            }
        }
    }

    // Restrict dynamic tables to short streams where zlib setup is
    // expensive relative to decoding. TryDecode checks the actual trees.
    internal static bool CanDecode(ReadOnlySpan<byte> data) =>
        data.Length >= 8 && data[0] == 0x78 && (data[1] & 32) == 0 &&
        (0x7800 + data[1]) % 31 == 0 && ((data[2] & 6) == 2 ||
            (data.Length is >= 10 and <= 1024 && (data[2] & 7) == 5));

    internal static bool TryDecode(ReadOnlySpan<byte> data, Span<byte> output) =>
        TryDecodePrefix(data, output, out int consumed) && consumed == data.Length;

    private static bool Finish(ReadOnlySpan<byte> data, ReadOnlySpan<byte> output, int bit, out int consumed)
    {
        int trailer = (bit + 7) / 8;
        consumed = trailer + 4;
        return consumed <= data.Length && Adler32(output) == BinaryPrimitives.ReadUInt32BigEndian(data[trailer..]);
    }

    internal static bool TryDecodePrefix(ReadOnlySpan<byte> data, Span<byte> output, out int consumed)
    {
        consumed = 0;
        if (!CanDecode(data) || data.Length > 65536) return false;
        if ((data[2] & 7) == 5) return TryDynamic(data, output, out consumed);
        bool final = (data[2] & 1) != 0;
        int bit = 19; // zlib header, BFINAL, BTYPE
        int end = (data.Length - 4) * 8;
        int written = 0;
        while (bit < end)
        {
            // In incompressible fixed blocks, nine-bit literals frequently
            // interrupt the eight-bit SIMD run. A 64-bit window holds six
            // literals even after skipping seven initial bits.
            if (output.Length >= 1024 && data.Length > output.Length &&
                end - bit >= 64 && output.Length - written >= 6)
            {
                ulong word = BinaryPrimitives.ReadUInt64LittleEndian(data[(bit >> 3)..]) >> (bit & 7);
                int i = 0;
                for (; i < 6; i++)
                {
                    int entry = Symbols[(int)word & 511];
                    if ((entry & 256) != 0) break;
                    output[written++] = (byte)entry;
                    word >>= entry >> 9;
                    bit += entry >> 9;
                }
                if (i == 6) continue;
            }
            int bits = Peek(data, bit);
            // A prefix of 11 rules out an eight-bit literal. Check the
            // first two bits at offsets 0, 8 and 16 before trying a run.
            if (Ssse3.IsSupported && (output.Length < 1024 || data.Length <= output.Length) &&
                (bits & (bits >> 1) & 0x010101) == 0 &&
                end - bit >= 128 && output.Length - written >= 16)
            {
                int count = CopyLiterals(data[(bit >> 3)..], bit & 7, output[written..], (end - bit) >> 3);
                written += count;
                bit += 8 * count;
                if (bit >= end) return false;
                bits = Peek(data, bit);
            }
            int code = Symbols[bits & 511];
            bit += code >> 9;
            int symbol = code & 511;
            if (symbol < 256)
            {
                if (written == output.Length) return false;
                output[written++] = (byte)symbol;
                continue;
            }

            if (symbol == 256)
            {
                if (final)
                    return written == output.Length && Finish(data, output, bit, out consumed);

                // Blocks share the output window, including matches that
                // cross a block boundary. Only the final block is padded.
                if (end - bit < 3) return false;
                int header = Peek(data, bit);
                if ((header & 6) != 2) return false;
                final = (header & 1) != 0;
                bit += 3;
                continue;
            }

            if (!CopyMatch(symbol, data, ref bit, end, output, ref written, default)) return false;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CopyMatch(int symbol, ReadOnlySpan<byte> data, ref int bit, int end,
        Span<byte> output, ref int written, ReadOnlySpan<ushort> distances)
    {
        if (symbol > 285 || bit >= end) return false;
        int index = symbol - 257;
        int extra = index is < 8 or 28 ? 0 : (index >> 2) - 1;
        int length = Lengths[index] + (Peek(data, bit) & ((1 << extra) - 1));
        bit += extra;
        if (length > output.Length - written || bit >= end) return false;

        int distanceCode;
        if (distances.IsEmpty)
        {
            distanceCode = DistanceCodes[Peek(data, bit) & 31];
            bit += 5;
        }
        else
        {
            int code = distances[Peek(data, bit) & (distances.Length - 1)];
            distanceCode = code & 511;
            bit += code >> 9;
        }
        if (distanceCode >= 30 || bit >= end) return false;
        int distance = distanceCode + 1;
        if (distanceCode >= 4)
        {
            extra = (distanceCode >> 1) - 1;
            distance = 1 + ((2 + (distanceCode & 1)) << extra) + (Peek(data, bit) & ((1 << extra) - 1));
            bit += extra;
        }
        if (distance > written) return false;
        int start = written - distance;
        if (distance == 1)
        {
            output.Slice(written, length).Fill(output[start]);
            written += length;
            return true;
        }
        // Copies can overlap. Double the available prefix on each step.
        while (length > 0)
        {
            int n = Math.Min(written - start, length);
            output.Slice(start, n).CopyTo(output[written..]);
            written += n;
            length -= n;
        }
        return true;
    }

    // GFNI reads one matrix row per output bit, high byte first.
    // Select input bit 7 for output bit 0, bit 6 for bit 1, and so on.
    // Without GFNI, reverse the two nibbles by table lookup and swap them.
    private const ulong ReverseBits = 0x8040201008040201UL;
    private static Vector128<byte> ReverseNibbles =>
        Vector128.Create((byte)0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15);

    // Fixed literals 0..143 take eight bits each, so the bit alignment
    // stays constant. Leave the first other code to the scalar decoder.
    // Bytes stored beyond the matched prefix are overwritten before use.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CopyLiterals(ReadOnlySpan<byte> data, int shift, Span<byte> output, int bytes)
    {
        int length = Math.Min(bytes, output.Length);
        int start = 0;
        int width = Avx2.IsSupported && length >= 32 ? 32 : 16;
        while (true)
        {
            int count = width == 32
                ? Literals32(data[start..], shift, output[start..])
                : Literals16(data[start..], shift, output[start..]);
            if (count < width || start + count == length) return start + count;
            // Overlap the last vector with bytes already confirmed as
            // literals. Both the input and output stay within bounds.
            start = Math.Min(length - width, start + width);
        }
    }

    // The four-byte checksum leaves a lookahead byte for the two
    // overlapping loads even when the last complete code is unaligned.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Literals32(ReadOnlySpan<byte> data, int shift, Span<byte> output)
    {
        var even = Vector256.Create(data).AsUInt16() >> shift;
        var odd = Vector256.Create(data[1..]).AsUInt16() >> shift;
        var aligned = ((even & Vector256.Create((ushort)255)) | (odd << 8)).AsByte();
        Vector256<byte> values;
        if (Gfni.V256.IsSupported)
        {
            var matrix = Vector256.Create(ReverseBits).AsByte();
            values = Gfni.V256.GaloisFieldAffineTransform(aligned, matrix, 0) - Vector256.Create((byte)48);
        }
        else
        {
            var reverse = Vector256.Create(ReverseNibbles, ReverseNibbles);
            var mask = Vector256.Create((byte)15);
            var low = Avx2.Shuffle(reverse, aligned & mask);
            var high = Avx2.Shuffle(reverse, (aligned.AsUInt16() >> 4).AsByte() & mask);
            values = (high | (low.AsUInt16() << 4).AsByte()) - Vector256.Create((byte)48);
        }
        uint stop = Vector256.GreaterThan(values, Vector256.Create((byte)143)).ExtractMostSignificantBits();
        values.CopyTo(output);
        return BitOperations.TrailingZeroCount(stop);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Literals16(ReadOnlySpan<byte> data, int shift, Span<byte> output)
    {
        var even = Vector128.Create(data).AsUInt16() >> shift;
        var odd = Vector128.Create(data[1..]).AsUInt16() >> shift;
        var aligned = ((even & Vector128.Create((ushort)255)) | (odd << 8)).AsByte();
        Vector128<byte> values;
        if (Gfni.IsSupported)
        {
            var matrix = Vector128.Create(ReverseBits).AsByte();
            values = Gfni.GaloisFieldAffineTransform(aligned, matrix, 0) - Vector128.Create((byte)48);
        }
        else
        {
            var reverse = ReverseNibbles;
            var mask = Vector128.Create((byte)15);
            var low = Ssse3.Shuffle(reverse, aligned & mask);
            var high = Ssse3.Shuffle(reverse, (aligned.AsUInt16() >> 4).AsByte() & mask);
            values = (high | (low.AsUInt16() << 4).AsByte()) - Vector128.Create((byte)48);
        }
        uint stop = Vector128.GreaterThan(values, Vector128.Create((byte)143)).ExtractMostSignificantBits();
        values.CopyTo(output);
        return BitOperations.TrailingZeroCount(stop | (1u << 16));
    }

    // Only called before the four-byte checksum. Speculative bits in the
    // checksum cannot be consumed by a valid end-of-block marker.
    private static int Peek(ReadOnlySpan<byte> data, int bit) =>
        (int)(BinaryPrimitives.ReadUInt32LittleEndian(data[(bit >> 3)..]) >> (bit & 7));

    internal static uint Adler32(ReadOnlySpan<byte> bytes, uint seed = 1)
    {
        uint a = seed & 65535, b = seed >> 16;
        while (!bytes.IsEmpty)
        {
            // At most 5552 bytes can be accumulated without overflowing b.
            int count = Math.Min(bytes.Length, 5552);
            var chunk = bytes[..count];
            if (Avx2.IsSupported && count >= 32)
            {
                // Put the partial group first so all remaining loads are
                // full vectors. Count only the first 1..32 bytes of this
                // load, with weights descending to one for the last byte.
                int prefix = (count - 1) % 32 + 1;
                var firstWeights = Vector256.Create((sbyte)prefix) - Vector256<sbyte>.Indices;
                var mask = Vector256.GreaterThan(firstWeights, Vector256<sbyte>.Zero);
                var first = Vector256.Create(chunk) & mask.AsByte();
                var sums = Avx2.SumAbsoluteDifferences(first, Vector256<byte>.Zero).AsUInt32();
                var pairs = Avx2.MultiplyAddAdjacent(first, firstWeights);
                var weighted = Avx2.MultiplyAddAdjacent(pairs, Vector256<short>.One).AsUInt32();

                // Each later group adds 32 times the sum of all earlier
                // bytes to b. Even the largest weighted pair fits in a
                // signed short, since (32 + 31) * 255 = 16,065.
                var weights = Vector256.Create((sbyte)32) - Vector256<sbyte>.Indices;
                var prior = Vector256<uint>.Zero;
                foreach (var block in MemoryMarshal.Cast<byte, Vector256<byte>>(chunk[prefix..]))
                {
                    prior += sums;
                    sums += Avx2.SumAbsoluteDifferences(block, Vector256<byte>.Zero).AsUInt32();
                    pairs = Avx2.MultiplyAddAdjacent(block, weights);
                    weighted += Avx2.MultiplyAddAdjacent(pairs, Vector256<short>.One).AsUInt32();
                }
                b += (uint)count * a + Vector256.Sum(weighted + (prior << 5));
                a += Vector256.Sum(sums);
                chunk = [];
            }
            else if (Ssse3.IsSupported && count >= 32)
            {
                // In each 16-byte group, the first byte contributes 16
                // times to b and the last contributes once. Prior groups
                // contribute their entire sum 16 times per later group.
                var weights = Vector128.Create((sbyte)16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1);
                var sums = Vector128<uint>.Zero;
                var prior = Vector128<uint>.Zero;
                var weighted = Vector128<uint>.Zero;
                while (chunk.Length >= 16)
                {
                    var block = Vector128.Create(chunk);
                    prior += sums;
                    sums += Sse2.SumAbsoluteDifferences(block, Vector128<byte>.Zero).AsUInt32();
                    var pairs = Ssse3.MultiplyAddAdjacent(block, weights);
                    weighted += Sse2.MultiplyAddAdjacent(pairs, Vector128<short>.One).AsUInt32();
                    chunk = chunk[16..];
                }
                b += (uint)(count - chunk.Length) * a + Vector128.Sum(weighted + (prior << 4));
                a += Vector128.Sum(sums);
            }
            foreach (byte value in chunk)
            {
                a += value;
                b += a;
            }
            a %= 65521;
            b %= 65521;
            bytes = bytes[count..];
        }
        return b << 16 | a;
    }
}
