using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using Microsoft.Win32.SafeHandles;

namespace VersionControl.Git;

internal sealed partial class PackStore
{
    private const int SmallIndexNames = 1 << 20;

    // A one-off comparison should not pay for a full index. A history
    // report can open hundreds of comparison cursors, so share the limit
    // across them. Short walks and known-file reads have their own bounds.
    private int _remainingProbes = 16;

    // A probe owns both handles. Never cache a partial index. A miss,
    // a pack switch or an unsupported entry resumes normal lookup.
    private Probe? TryProbe(ObjectId id, IndexLookup lookup, CancellationToken token)
    {
        if (fullVerification || id.Format != format) return null;
        if (lookup == IndexLookup.ProbeLarge && (!_indexes.IsEmpty || Volatile.Read(ref _remainingProbes) <= 0)) return null;
        int width = format.ByteLength();
        var header = new byte[PackIndex.NamesStart];
        Span<byte> expected = stackalloc byte[width];
        try
        {
            // Bound the extra work before a complete directory search.
            int remaining = 4;
            foreach (var path in Directory.EnumerateFiles(_directory, "pack-*.idx"))
            {
                token.ThrowIfCancellationRequested();
                if (remaining-- == 0 || _indexes.Find(path) != null) break;
                var index = TryOpen(path);
                if (index is null) continue;
                SafeFileHandle? pack = null;
                PackReader? reader = null;
                try
                {
                    int count = Probe.ReadHeader(index, header, width);
                    // Ordinary commit and tree reads keep the shared small
                    // index and pack snapshot instead of reopening per lookup.
                    if (count < 0 || lookup == IndexLookup.ProbeLarge && count * width <= SmallIndexNames) break;
                    int ordinal = Probe.Find(index, header, width, id);
                    if (ordinal < 0) continue;
                    pack = TryOpen(Path.ChangeExtension(path, ".pack"));
                    if (pack is null) break;
                    index.ReadExactly(expected, PackIndex.NamesStart + count * (width + 8));
                    reader = new PackReader(pack, RandomAccess.GetLength(pack));
                    PackIndex.ValidatePack(reader, count, 12, expected);
                    var probe = new Probe(index, pack, reader, header, width, count, ordinal,
                        this, lookup);
                    index = pack = null; // Ownership passes to the cursor.
                    reader = null;
                    return probe;
                }
                finally
                {
                    reader?.Dispose();
                    index?.Dispose();
                    pack?.Dispose();
                }
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (EndOfStreamException) { }
        return null;
    }

    private sealed class Probe(SafeFileHandle index, SafeFileHandle file, PackReader pack,
        byte[] header, int width, int count, int firstOrdinal, PackStore store, IndexLookup lookup) : IDisposable
    {
        internal static int ReadHeader(SafeFileHandle index, byte[] header, int width)
        {
            index.ReadExactly(header, 0);
            int count = PackIndex.ValidateHeader(header);
            // Leave large offsets to the full reader.
            long length = RandomAccess.GetLength(index);
            return length == PackIndex.NamesStart + (long)count * (width + 8) + 2 * width &&
                length + 12L * count <= CacheLimit ? count : -1;
        }

        private static int Fanout(byte[] header, int prefix) =>
            BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8 + 4 * prefix));

        // Predict a window from the next three bytes of the ID. Search
        // remaining windows by bisection. Only a full ID match counts.
        internal static int Find(SafeFileHandle index, byte[] header, int width, ObjectId id,
            byte[]? names = null)
        {
            ulong key = id.LeadingWord;
            int prefix = (int)(key >> 56);
            int low = prefix == 0 ? 0 : Fanout(header, prefix - 1);
            int high = Fanout(header, prefix);
            Span<byte> buffer = stackalloc byte[1024];
            int capacity = buffer.Length / width;
            int guess = low + (int)(((long)(high - low) * (int)((key >> 32) & 0xffffff)) >> 24);
            while (low < high)
            {
                int start = low, end = high;
                if (names is null)
                {
                    start = Math.Max(low, Math.Min(high - capacity, guess - capacity / 2));
                    end = Math.Min(high, start + capacity);
                    index.ReadExactly(buffer[..((end - start) * width)], PackIndex.NamesStart + start * width);
                }
                int a = start, b = end;
                while (a < b)
                {
                    int mid = (a + b) / 2;
                    var name = names is null ? buffer.Slice((mid - start) * width, width)
                        : names.AsSpan(mid * width, width);
                    int order = BinaryPrimitives.ReadUInt64BigEndian(name).CompareTo(key);
                    if (order == 0) order = new ObjectId(name).CompareDigest(id);
                    if (order < 0) a = mid + 1;
                    else if (order > 0) b = mid;
                    else return mid;
                }
                if (a == start) high = start;
                else if (a == end) low = end;
                else return -1;
                guess = low + (high - low) / 2;
            }
            return -1;
        }

        // Read small indexes in one pass. Probe larger ones by column
        // so the cost of a few reads stays independent of index size.
        private readonly int _nameBytes = count * width <= SmallIndexNames ? count * width : 0;
        private byte[]? _columns;

        private uint ReadNumber(int position)
        {
            if (_columns != null)
                return BinaryPrimitives.ReadUInt32BigEndian(_columns.AsSpan(_nameBytes + position));
            Span<byte> bytes = stackalloc byte[4];
            index.ReadExactly(bytes, PackIndex.NamesStart + count * width + position);
            return BinaryPrimitives.ReadUInt32BigEndian(bytes);
        }

        private uint Offset(int ordinal) => ReadNumber(4 * (ordinal + count));

        internal GitObject? TryRead(ObjectId id, Cursor cursor, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (lookup == IndexLookup.ProbeLarge && Interlocked.Decrement(ref store._remainingProbes) < 0)
                    return null;
                int ordinal = firstOrdinal;
                if (ordinal >= 0)
                {
                    firstOrdinal = -1;
                    if (_nameBytes != 0)
                    {
                        int size = _nameBytes + 8 * count;
                        _columns = ArrayPool<byte>.Shared.Rent(size);
                        index.ReadExactly(_columns.AsSpan(0, size), PackIndex.NamesStart);
                    }
                }
                else ordinal = Find(index, header, width, id, _columns);
                return ordinal < 0 ? null : Read(id, ordinal, Offset(ordinal), cursor, token, 0, out _);
            }
            catch (EndOfStreamException) { return null; }
        }

        private GitObject? Read(ObjectId id, int ordinal, long offset, Cursor cursor, CancellationToken token,
            int pending, out int depth)
        {
            token.ThrowIfCancellationRequested();
            depth = 0;
            // Cover Git's usual depth of 50. Deeper chains use the
            // iterative reader and its normal chain limit.
            if (pending > 64) return null;
            if (ordinal >= 0 && pending != 0 && cursor.FindBase(id, pending, out depth) is { } saved) return saved;
            long available = pack.Length - width - offset;
            if (offset is < 12 or > int.MaxValue || available < 10) return null;
            // Allow for the size header and either form of delta base.
            pack.SeekCommit(offset, offset + Math.Min(available, 1024 + 10 + width));
            int first = ReadByte(pack);
            int kind = (first >> 4) & 7;
            if (kind is 0 or 5) return null;
            long length = ReadLength(pack, first);
            // A full entry needs just its final snapshot. Bound the programs
            // held across recursive calls separately from the decoded object.
            if (length > (kind < 6 ? Scratch.MemoryLimit : GitObject.BufferedLimit)) return null;
            long distance = kind == 6 ? ReadDistance(pack) : 0;
            Span<byte> name = stackalloc byte[width];
            if (kind == 7) pack.ReadExactly(name);
            int bytes = (int)(pack.Position - offset);
            if (available <= bytes) return null;
            pack.Position = offset;
            // Allow for framing and block overhead. Only the consumed
            // prefix belongs to this entry. Longer members fall back.
            int prefix = (int)Math.Min(available, bytes + Math.Max(1024, length + length / 1000 + 64));
            var entry = pack.Peek(prefix, grow: true);
            var payload = new byte[(int)length];
            // A prefix can contain more entries. Check the compressed extent
            // against the CRC for each named object, including its header.
            if (!SmallInflater.TryDecodePrefix(entry[bytes..], payload, out int used))
            {
                pack.Position = offset + bytes;
#if NET10_0
                using var input = new ZlibMemberInput(pack, offset + entry.Length, limit: 1);
#else
                // ZLibStream rewinds unused bytes on seekable inputs from .NET 11.
                using var input = new ZlibMemberInput(pack, offset + entry.Length);
#endif
                using var inflater = new ZLibStream(input, CompressionMode.Decompress);
                inflater.ReadExactly(payload);
                if (inflater.ReadByte() != -1) return null;
                used = (int)(pack.Position - offset) - bytes;
            }
            if (ordinal >= 0 && Crc32.Append(0, entry[..(bytes + used)]) != ReadNumber(4 * ordinal))
                return null;
            if (kind < 6)
                return ordinal < 0 ? GitObject.Buffered(default, (GitObjectKind)kind, payload)
                    : GitObject.VerifyBuffer(id, (GitObjectKind)kind, payload);

            GitObject? basis;
            if (kind == 6)
            {
                // Follow the encoded offset directly. As in the ordinary pack
                // reader, an intermediate version need not be rehashed. Never
                // cache an unnamed base or expose it as the requested object.
                if (distance <= 0 || distance > offset - 12) return null;
                basis = Read(default, -1, offset - distance, cursor, token, pending + 1, out depth);
            }
            else
            {
                var reference = new ObjectId(name);
                int slot = Find(index, header, width, reference, _columns);
                if (slot < 0) return null;
                basis = Read(reference, slot, Offset(slot), cursor, token, pending + 1, out depth);
            }
            if (basis is null) return null;
            using (basis)
            {
                if (kind == 7) cursor.RememberBase(basis, depth);
                depth++;
                using var instructions = new MemoryStream(payload, writable: false);
                using var delta = new PackDeltaStream(basis.Content, instructions, length, token);
                if (delta.Length > Scratch.MemoryLimit) return null;
                return ordinal < 0 ? GitObject.ReadUnverified(default, basis.Kind, delta.Length, delta, token, null)
                    : GitObject.ReadVerified(id, basis.Kind, delta.Length, delta, token);
            }
        }

        public void Dispose()
        {
            if (_columns is not null) ArrayPool<byte>.Shared.Return(_columns);
            pack.Dispose();
            file.Dispose();
            index.Dispose();
        }
    }
}
