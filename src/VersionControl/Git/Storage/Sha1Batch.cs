using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Words = System.Runtime.Intrinsics.Vector512<uint>;

namespace VersionControl.Git;

// Each lane hashes a separate canonical Git object, including its length.
// FIPS 180-4 sections 5.1.1 and 6.1.2, with no shared state between lanes.
internal struct Sha1Batch
{
    internal const int Width = 16;
    private const int BlobStride = GitObject.BufferedLimit;
    internal const int BlobBufferBytes = BlobStride * Width;
    // At most ten bytes of header, plus the marker and 64-bit bit count.
    internal const int BlobLimit = BlobStride - 19;

    [InlineArray(Width)]
    private struct Column { private uint _first; }

    // Store the five expected words in the same order as the
    // working vectors. A zero end marks an inactive lane.
    private Column _a, _b, _c, _d, _e, _ends;
    private int _count, _max;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Add(ObjectId id, ReadOnlySpan<byte> payload, Span<byte> buffer)
    {
        int stride = buffer.Length / Width;
        Span<byte> bytes = buffer.Slice(_count * stride, stride);
        // Most batched commits have a three-digit payload length.
        // Their canonical header always occupies eleven bytes.
        int start;
        if (payload.Length is >= 100 and < 1000)
        {
            "commit "u8.CopyTo(bytes);
            uint n = (uint)payload.Length;
            bytes[7] = (byte)('0' + n / 100);
            bytes[8] = (byte)('0' + n / 10 % 10);
            bytes[9] = (byte)('0' + n % 10);
            bytes[10] = 0;
            start = 11;
        }
        else start = GitObject.WriteHeader(bytes, GitObjectKind.Commit, payload.Length);
        int length = start + payload.Length;
        int end = (length + 9 + 63) & ~63;

        // At most 63 zero bytes separate the marker from the bit
        // length. Clear a fixed block before copying the payload
        // over the start of it. A one-block message shares that
        // space with the header, so clear only its padding.
        if (end == 64) bytes[(length + 1)..56].Clear();
        else bytes.Slice(end - 72, 64).Clear();
        payload.CopyTo(bytes[start..]);
        bytes[length] = 0x80;
        BinaryPrimitives.WriteUInt64BigEndian(bytes[(end - 8)..], (ulong)length * 8);
        Finish(id, end, buffer);
    }

    // Adjacent lanes are disjoint, including the wrap from 15 to 0.
    // Reconstruct directly into a lane so it can also serve as the
    // basis of the next delta. Flush before exposing any result.
    internal ArraySegment<byte> AddBlob(ObjectId id, PackDeltaStream delta, byte[] buffer)
    {
        int offset = _count * BlobStride;
        Span<byte> bytes = buffer.AsSpan(offset, BlobStride);
        int size = (int)delta.Length;
        int start = GitObject.WriteHeader(bytes, GitObjectKind.Blob, size);
        delta.ReadExactly(bytes.Slice(start, size));
        if (delta.ReadByte() != -1) throw new InvalidDataException("Trailing delta data.");
        int length = start + size;
        int end = (length + 9 + 63) & ~63;
        bytes[length] = 0x80;
        bytes[(length + 1)..(end - 8)].Clear();
        BinaryPrimitives.WriteUInt64BigEndian(bytes[(end - 8)..], (ulong)length * 8);
        Finish(id, end, buffer.AsSpan(0, BlobBufferBytes));
        return new ArraySegment<byte>(buffer, offset + start, size);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Finish(ObjectId id, int end, Span<byte> buffer)
    {
        id.GetSha1Words(out _a[_count], out _b[_count], out _c[_count], out _d[_count], out _e[_count]);
        _ends[_count++] = (uint)end;
        _max = Math.Max(end, _max);
        if (_count == Width) Flush(buffer);
    }

    private static Vector128<byte> ReverseBytes =>
        Vector128.Create((byte)3, 2, 1, 0, 7, 6, 5, 4, 11, 10, 9, 8, 15, 14, 13, 12);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose512(ReadOnlySpan<Words> blocks, int block, Span<Words> words)
    {
        int stride = blocks.Length / Width;
        var swap = ReverseBytes;
        var mask = Vector512.Create(Vector256.Create(swap, swap), Vector256.Create(swap, swap));

        // Each 128-bit lane now holds four consecutive words of a
        // message. Transpose the four messages within each lane.
        TransposeFour(blocks, block, stride, out var w0, out var w1, out var w2, out var w3);
        TransposeFour(blocks, block + 4 * stride, stride, out var w4, out var w5, out var w6, out var w7);
        TransposeFour(blocks, block + 8 * stride, stride, out var w8, out var w9, out var w10, out var w11);
        TransposeFour(blocks, block + 12 * stride, stride, out var w12, out var w13, out var w14, out var w15);

        // Combine the same word from each group of four messages.
        StoreFour(words, 0, w0, w4, w8, w12, mask);
        StoreFour(words, 1, w1, w5, w9, w13, mask);
        StoreFour(words, 2, w2, w6, w10, w14, mask);
        StoreFour(words, 3, w3, w7, w11, w15, mask);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void TransposeFour(ReadOnlySpan<Words> blocks, int i, int stride,
            out Words q0, out Words q1, out Words q2, out Words q3)
        {
            var a = blocks[i];
            var b = blocks[i + stride];
            var c = blocks[i + 2 * stride];
            var d = blocks[i + 3 * stride];
            var abLow = Avx512F.UnpackLow(a, b).AsUInt64();
            var cdLow = Avx512F.UnpackLow(c, d).AsUInt64();
            var abHigh = Avx512F.UnpackHigh(a, b).AsUInt64();
            var cdHigh = Avx512F.UnpackHigh(c, d).AsUInt64();
            q0 = Avx512F.UnpackLow(abLow, cdLow).AsUInt32();
            q1 = Avx512F.UnpackHigh(abLow, cdLow).AsUInt32();
            q2 = Avx512F.UnpackLow(abHigh, cdHigh).AsUInt32();
            q3 = Avx512F.UnpackHigh(abHigh, cdHigh).AsUInt32();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void StoreFour(Span<Words> words, int i, Words a, Words b, Words c, Words d, Vector512<byte> mask)
        {
            // Select lanes 0 and 2 or 1 and 3 from each input, then
            // repeat to isolate a single word across all 16 messages.
            const byte even = 0x88, odd = 0xdd;
            var abEven = Avx512F.Shuffle4x128(a, b, even);
            var cdEven = Avx512F.Shuffle4x128(c, d, even);
            var abOdd = Avx512F.Shuffle4x128(a, b, odd);
            var cdOdd = Avx512F.Shuffle4x128(c, d, odd);
            words[i] = Avx512BW.Shuffle(Avx512F.Shuffle4x128(abEven, cdEven, even).AsByte(), mask).AsUInt32();
            words[i + 4] = Avx512BW.Shuffle(Avx512F.Shuffle4x128(abOdd, cdOdd, even).AsByte(), mask).AsUInt32();
            words[i + 8] = Avx512BW.Shuffle(Avx512F.Shuffle4x128(abEven, cdEven, odd).AsByte(), mask).AsUInt32();
            words[i + 12] = Avx512BW.Shuffle(Avx512F.Shuffle4x128(abOdd, cdOdd, odd).AsByte(), mask).AsUInt32();
        }
    }

    private static void Transpose(ReadOnlySpan<Vector128<uint>> input, int offset, Span<Words> words)
    {
        // Transpose a four-by-four tile at a time. Interleave pairs
        // of 32-bit words, then pairs of 64-bit halves to collect
        // one big-endian word from each of four messages.
        int step = input.Length / Width;
        var swap = ReverseBytes;
        var rows = MemoryMarshal.Cast<Words, Vector128<uint>>(words);
        for (int group = 0; group < 4; group++)
        for (int i = 0; i < 4; i++)
        {
            int j = i + offset / 16 + group * 4 * step;
            var x0 = input[j];
            var x1 = input[j + step];
            var x2 = input[j + 2 * step];
            var x3 = input[j + 3 * step];
            var a0 = Sse2.UnpackLow(x0, x1).AsUInt64();
            var a1 = Sse2.UnpackHigh(x0, x1).AsUInt64();
            var a2 = Sse2.UnpackLow(x2, x3).AsUInt64();
            var a3 = Sse2.UnpackHigh(x2, x3).AsUInt64();
            int p = 16 * i + group;
            rows[p] = Ssse3.Shuffle(Sse2.UnpackLow(a0, a2).AsByte(), swap).AsUInt32();
            rows[p + 4] = Ssse3.Shuffle(Sse2.UnpackHigh(a0, a2).AsByte(), swap).AsUInt32();
            rows[p + 8] = Ssse3.Shuffle(Sse2.UnpackLow(a1, a3).AsByte(), swap).AsUInt32();
            rows[p + 12] = Ssse3.Shuffle(Sse2.UnpackHigh(a1, a3).AsByte(), swap).AsUInt32();
        }
    }

    internal void Flush(ReadOnlySpan<byte> buffer)
    {
        if (_count == 0) return;
        var h0 = Vector512.Create(0x67452301u);
        var h1 = Vector512.Create(0xefcdab89u);
        var h2 = Vector512.Create(0x98badcfeu);
        var h3 = Vector512.Create(0x10325476u);
        var h4 = Vector512.Create(0xc3d2e1f0u);
        Span<Words> words = stackalloc Words[16];
        var input = MemoryMarshal.Cast<byte, Vector128<uint>>(buffer);
        for (int offset = 0; offset < _max; offset += 64)
        {
            if (Avx512BW.IsSupported)
                Transpose512(MemoryMarshal.Cast<byte, Words>(buffer), offset / 64, words);
            else
                Transpose(input, offset, words);

            Words a = h0, b = h1, c = h2, d = h3, e = h4;
            for (int i = 0; i < 16; i++) Round(words[i], (b & c) | (~b & d), 0x5a827999);
            for (int i = 16; i < 20; i++) Round(Expand(words, i), (b & c) | (~b & d), 0x5a827999);
            for (int i = 20; i < 40; i++) Round(Expand(words, i), b ^ c ^ d, 0x6ed9eba1);
            for (int i = 40; i < 60; i++) Round(Expand(words, i), (b & c) | ((b | c) & d), 0x8f1bbcdc);
            for (int i = 60; i < 80; i++) Round(Expand(words, i), b ^ c ^ d, 0xca62c1d6);

            // FIPS 180-4 section 6.1.3. Only the last sixteen words
            // are needed. Replace W[i-16] after consuming it.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static Words Expand(Span<Words> values, int i)
            {
                var x = (values[(i - 3) & 15] ^ values[(i - 8) & 15]) ^ (values[(i - 14) & 15] ^ values[i & 15]);
                Words next = Avx512F.IsSupported ? Avx512F.RotateLeft(x, 1) : (x << 1) | (x >> 31);
                values[i & 15] = next;
                return next;
            }

            h0 += a;
            h1 += b;
            h2 += c;
            h3 += d;
            h4 += e;
            // Each lane is checked at its own last block. Later values in
            // that lane, and unused lanes in a partial batch, are ignored.
            var complete = Vector512.Equals(Vector512.Create<uint>(_ends), Vector512.Create((uint)(offset + 64)));
            var mismatch = (h0 ^ Vector512.Create<uint>(_a)) | (h1 ^ Vector512.Create<uint>(_b)) |
                (h2 ^ Vector512.Create<uint>(_c)) | (h3 ^ Vector512.Create<uint>(_d)) |
                (h4 ^ Vector512.Create<uint>(_e));
            if ((mismatch & complete) != Words.Zero)
                throw new InvalidDataException("Git object hash mismatch.");

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            void Round(Words word, Words f, uint k)
            {
                Words rotated = Avx512F.IsSupported ? Avx512F.RotateLeft(a, 5) : (a << 5) | (a >> 27);
                // Add the previous round's result last to shorten the dependency chain.
                Words next = rotated + (f + (e + (word + Vector512.Create(k))));
                e = d;
                d = c;
                c = Avx512F.IsSupported ? Avx512F.RotateLeft(b, 30) : (b << 30) | (b >> 2);
                b = a;
                a = next;
            }
        }
        // A shorter subsequent group must ignore every unused lane.
        _ends = default;
        _count = _max = 0;
    }
}
