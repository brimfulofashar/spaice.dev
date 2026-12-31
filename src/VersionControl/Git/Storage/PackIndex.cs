using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace VersionControl.Git;

internal enum PackIndexMode { Membership, Read, Verify }

// One immutable v2 index. Keep names in Git's search order and build the reverse
// mapping once for OFS_DELTA and for the exact compressed extent of each entry.
internal sealed class PackIndex
{
    internal const int NamesStart = 8 + 256 * 4;
    private readonly byte[] _data;
    private readonly byte[] _positions;
    private readonly int _hashSize;
    private readonly int _count;
    private readonly long _last;
    private readonly ushort[]? _slots;
    private readonly (uint Starts, int First)[]? _blocks;
    private readonly long[] _offsets = [];
    private readonly int[] _ordinals = [];

    // After loading the index, we no longer need its CRC32 table.
    // For dense packs, reuse those four bytes per object to keep adjacent
    // offsets together in pack order. The original offsets stay in ID order.
    private Span<int> StartsByRank => MemoryMarshal.Cast<byte, int>(_positions.AsSpan(0, _count * 4));

    internal long Size => _data.Length + _positions.Length + 8L * _offsets.Length + 4L * _ordinals.Length
        + 2L * (_slots?.Length ?? 0) + 8L * (_blocks?.Length ?? 0);
    internal DateTime LastWriteTimeUtc { get; }
    internal int IndexLength { get; }
    internal bool MembershipOnly { get; }

    internal PackIndex(SafeFileHandle file, GitObjectFormat format, long byteLimit, CancellationToken token,
        PackIndexMode mode = PackIndexMode.Verify)
    {
        LastWriteTimeUtc = File.GetLastWriteTimeUtc(file);
        _hashSize = format.ByteLength();
        Span<byte> header = stackalloc byte[NamesStart];
        file.ReadExactly(header, 0);
        long count = ValidateHeader(header);
        long length = RandomAccess.GetLength(file);
        long largeBytes = length - NamesStart - count * (_hashSize + 8) - 2 * _hashSize;
        if (largeBytes < 0 || largeBytes % 8 != 0 || largeBytes / 8 > count)
            throw new InvalidDataException("Invalid pack index size.");
        if (length + count * 12 > byteLimit)
            throw new NotSupportedException("The pack index exceeds the repository index cache limit.");

        // Keep names and position data in separate arrays so a modest
        // index need not require one contiguous large object allocation.
        IndexLength = (int)length;
        _count = (int)count;
        _data = GC.AllocateUninitializedArray<byte>(NamesStart + _count * _hashSize);
        _positions = GC.AllocateUninitializedArray<byte>(IndexLength - _data.Length);
        header.CopyTo(_data);
        // An unchanged fetch only needs exact name lookups. Keep this
        // immutable view in the normal cache until a reader needs the pack.
        MembershipOnly = mode == PackIndexMode.Membership;
        using var checksum = mode == PackIndexMode.Verify ? IncrementalHash.CreateHash(format.HashAlgorithm()) : null;
        checksum?.AppendData(header);
        ReadTable(file, NamesStart, _data.AsSpan(NamesStart), checksum, token);
        ReadTable(file, _data.Length, _positions, checksum, token, _hashSize);
        if (MembershipOnly)
        {
            _last = 12;
            return;
        }
        // Ordinary reads check the fanout, pack association and offsets.
        // Audit the entire name table and checksum only for explicit verification.
        if (checksum != null)
        {
            Span<byte> digest = stackalloc byte[32];
            if (!_positions.AsSpan(^_hashSize).SequenceEqual(digest[..checksum.GetHashAndReset(digest)]))
                throw new InvalidDataException("Invalid pack index checksum.");
            ValidateNames(token);
        }
        // Map each 16-byte bucket to an ordinal in dense packs. Fall back
        // to sorted offsets if a collision, sparse pack or size limit makes
        // this representation unsuitable.
        if (count is >= 128 and <= ushort.MaxValue && largeBytes == 0 && length + 16 * count <= byteLimit &&
            TryBuildSlots(out _last) is { } slots)
        {
            _slots = slots;
            return;
        }

        // Above the 16-bit ordinal limit, rank the entry starts in
        // physical pack order without sorting every offset.
        bool rankOffsets = count > ushort.MaxValue && largeBytes == 0;
        if (rankOffsets && TryBuildBlocks(token, out _last) is { } blocks)
        {
            _blocks = blocks;
            _ordinals = GC.AllocateUninitializedArray<int>(_count);
            var starts = StartsByRank;
            var positions = _positions.AsSpan(_count * 4, _count * 4);
            for (int i = 0; i < _count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int offset = BinaryPrimitives.ReadInt32BigEndian(positions[(4 * i)..]);
                int rank = Rank(blocks, offset);
                _ordinals[rank] = i;
                starts[rank] = offset;
            }
            if (starts[0] != 12)
                throw new InvalidDataException("Invalid initial pack offset.");
            return;
        }

        _offsets = new long[count];
        _ordinals = new int[count];
        if (rankOffsets)
        {
            // TryBuildBlocks checked all offsets and found the maximum.
            SortByBlock(_last, token);
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                _offsets[i] = Offset(i);
                _ordinals[i] = i;
            }
            Array.Sort(_offsets, _ordinals);
        }
        token.ThrowIfCancellationRequested();
        for (int i = 0; i < count; i++)
            if (i == 0 ? _offsets[i] != 12 : _offsets[i] <= _offsets[i - 1])
                throw new InvalidDataException("Invalid object offsets in pack index.");
        _last = count == 0 ? 0 : _offsets[^1];
    }

    // Sparse packs cannot fit the bitmap. Reuse the checked CRC table
    // as a histogram to sort only the entries sharing a physical block.
    private void SortByBlock(long last, CancellationToken token)
    {
        int shift = 8;
        while ((last >> shift) >= _count) shift++;
        var blocks = StartsByRank[..((int)(last >> shift) + 1)];
        blocks.Clear();
        var positions = _positions.AsSpan(_count * 4, _count * 4);
        for (int i = 0; i < _count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            int offset = BinaryPrimitives.ReadInt32BigEndian(positions[(4 * i)..]);
            blocks[offset >> shift]++;
        }
        for (int i = 1; i < blocks.Length; i++)
            blocks[i] += blocks[i - 1];

        for (int i = 0; i < _count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            int offset = BinaryPrimitives.ReadInt32BigEndian(positions[(4 * i)..]);
            int rank = --blocks[offset >> shift];
            _ordinals[rank] = i;
            _offsets[rank] = offset;
        }
        int end = _count;
        for (int i = blocks.Length - 1; i >= 0; i--)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            int start = blocks[i];
            if (end - start > 1)
                _offsets.AsSpan(start, end - start).Sort(_ordinals.AsSpan(start, end - start));
            end = start;
        }
    }

    private ushort[]? TryBuildSlots(out long last)
    {
        last = 0;
        var slots = new ushort[_count * 8];
        var positions = _positions.AsSpan(_count * 4, _count * 4);
        for (int i = 0; i < _count; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(positions[(4 * i)..]);
            uint slot = offset >> 4;
            if (slot >= slots.Length || slots[slot] != 0) return null;
            slots[slot] = (ushort)(i + 1);
            last = Math.Max(last, offset);
        }
        if (slots[0] == 0 || Offset(slots[0] - 1) != 12)
            throw new InvalidDataException("Invalid initial pack offset.");
        return slots;
    }

    // One bit per eight bytes. Each 256-byte block also records how many
    // starts precede it. With at most one block per object, this map and
    // its ordinal array fit the same byte budget as the sorted fallback.
    private (uint Starts, int First)[]? TryBuildBlocks(CancellationToken token, out long last)
    {
        last = 0;
        var positions = _positions.AsSpan(_count * 4, _count * 4);
        for (int i = 0; i < _count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            last = Math.Max(last, BinaryPrimitives.ReadUInt32BigEndian(positions[(4 * i)..]));
        }
        // This path requires an empty large-offset table. A high bit in
        // any entry would refer to a missing 64-bit offset.
        if (last > int.MaxValue)
            throw new InvalidDataException("Invalid large-offset reference in pack index.");
        int count = (int)(last >> 8) + 1;
        if (count > _count) return null;
        var blocks = new (uint Starts, int First)[count];
        for (int i = 0; i < _count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            int offset = BinaryPrimitives.ReadInt32BigEndian(positions[(4 * i)..]);
            ref uint starts = ref blocks[offset >> 8].Starts;
            uint bit = 1u << ((offset >> 3) & 31);
            if ((starts & bit) != 0) return null;
            starts |= bit;
        }
        int preceding = 0;
        for (int i = 0; i < blocks.Length; i++)
        {
            blocks[i].First = preceding;
            preceding += BitOperations.PopCount(blocks[i].Starts);
        }
        return blocks;
    }

    private static int Rank((uint Starts, int First)[] blocks, int offset)
    {
        var block = blocks[offset >> 8];
        uint lower = (1u << ((offset >> 3) & 31)) - 1;
        return block.First + BitOperations.PopCount(block.Starts & lower);
    }

    private void ValidateNames(CancellationToken token)
    {
        ulong previous = 0;
        int ordinal = 0;
        for (int prefix = 0; prefix < 256; prefix++)
        {
            int end = Fanout(prefix);
            for (; ordinal < end; ordinal++)
            {
                if ((ordinal & 4095) == 0) token.ThrowIfCancellationRequested();
                ulong key = BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan(NamesStart + ordinal * _hashSize));
                if (key >> 56 != (uint)prefix || key < previous ||
                    (key == previous && ordinal != 0 && Name(ordinal - 1).SequenceCompareTo(Name(ordinal)) >= 0))
                    throw new InvalidDataException("Invalid object name table in pack index.");
                previous = key;
            }
        }
    }

    private static void ReadTable(SafeFileHandle file, int offset, Span<byte> bytes, IncrementalHash? hash,
        CancellationToken token, int trailer = 0)
    {
        while (bytes.Length > 65536)
        {
            token.ThrowIfCancellationRequested();
            file.ReadExactly(bytes[..32768], offset);
            hash?.AppendData(bytes[..32768]);
            offset += 32768;
            bytes = bytes[32768..];
        }
        token.ThrowIfCancellationRequested();
        file.ReadExactly(bytes, offset);
        hash?.AppendData(bytes[..^trailer]);
    }

    private int Fanout(int prefix) => BinaryPrimitives.ReadInt32BigEndian(_data.AsSpan(8 + 4 * prefix));
    private ReadOnlySpan<byte> Name(int ordinal) => _data.AsSpan(NamesStart + ordinal * _hashSize, _hashSize);

    internal int Count => _count;

    internal long Offset(int ordinal)
    {
        uint value = BinaryPrimitives.ReadUInt32BigEndian(_positions.AsSpan(4 * (_count + ordinal)));
        if (value < 0x80000000) return value;
        long largePosition = _count * 8 + (value & 0x7fffffff) * 8L;
        if (largePosition > _positions.Length - 2 * _hashSize - 8)
            throw new InvalidDataException("Invalid large-offset reference in pack index.");
        return BinaryPrimitives.ReadInt64BigEndian(_positions.AsSpan((int)largePosition));
    }

    private int LowerBound(ReadOnlySpan<byte> target)
    {
        int start = target[0] == 0 ? 0 : Fanout(target[0] - 1);
        int end = Fanout(target[0]);
        while (start < end)
        {
            int mid = (start + end) / 2;
            if (Name(mid).SequenceCompareTo(target) < 0) start = mid + 1;
            else end = mid;
        }
        return start;
    }

    internal long FindOffset(ObjectId id)
    {
        int ordinal = FindOrdinal(id);
        if (ordinal < 0) return -1;
        long offset = Offset(ordinal);
        return offset >= 12 ? offset : throw new InvalidDataException("Invalid pack offset.");
    }

    // Repeated lookups in the primary pack of one ancestry walk. Delay
    // the linear scan until the walk is long enough to amortize it.
    internal sealed class AncestryLookup : IDisposable
    {
        private int _reads;
        private int[]? _hints;
        private int _rank, _stride, _misses;

        // Parent chains often follow a regular spacing in pack order.
        // Predict a physical rank from the last two hits. Only a complete
        // ID match permits reuse, even if the stride has been stable.
        internal int Find(PackIndex index, ObjectId id, out int rank)
        {
            rank = -1;
            if (index._blocks == null || _misses >= 32)
                return Search(index, id);

            int next = _rank + _stride;
            if ((uint)next < (uint)index._ordinals.Length)
            {
                int candidate = index._ordinals[next];
                if (new ObjectId(index.Name(candidate)) == id)
                {
                    _misses = 0;
                    _rank = rank = next;
                    return candidate;
                }
            }

            // Give up after repeated misses on scattered histories.
            _misses++;
            int ordinal = Search(index, id);
            if (ordinal < 0) return -1;
            rank = PackIndex.Rank(index._blocks, (int)index.Offset(ordinal));
            _stride = rank - _rank;
            _rank = rank;
            return ordinal;
        }

        private int Search(PackIndex index, ObjectId id)
        {
            // Larger packs take longer to scan. Keep the table bounded
            // and wait until the walk can amortize the scan.
            bool large = index.Count > ushort.MaxValue;
            if (_hints == null && index.Count is >= 2048 and <= 1_048_576 &&
                ++_reads == (large ? index.Count / 32 : 512))
            {
                _hints = ArrayPool<int>.Shared.Rent(1 << 16);
                for (int i = 0; i < index.Count; i++)
                    _hints[BinaryPrimitives.ReadUInt16BigEndian(index.Name(i))] = i;
            }
            if (_hints != null)
            {
                ulong key = id.LeadingWord;
                int n = _hints[key >> 48];
                // IDs with the same prefix are adjacent. Probe backwards
                // from the last one, bounding the work on long runs. An
                // untouched pool slot is harmless. Only a full ID can hit.
                for (int i = 0; i < 12 && (uint)n < (uint)index.Count; i++, n--)
                {
                    var bytes = index.Name(n);
                    ulong word = BinaryPrimitives.ReadUInt64BigEndian(bytes);
                    if (word < key) break;
                    if (word == key && new ObjectId(bytes) == id) return n;
                }
            }
            return index.FindOrdinal(id);
        }

        public void Dispose()
        {
            if (_hints != null) ArrayPool<int>.Shared.Return(_hints);
            _hints = null;
        }
    }

    internal int FindOrdinal(ObjectId id)
    {
        // The fan-out narrows the search by the first byte. Compare the
        // leading word in Git order, then resolve ties with the full ID.
        ulong key = id.LeadingWord;
        int prefix = (int)(key >> 56);
        int start = prefix == 0 ? 0 : Fanout(prefix - 1);
        int end = Fanout(prefix);
        while (start < end)
        {
            int mid = (start + end) / 2;
            var bytes = Name(mid);
            ulong word = BinaryPrimitives.ReadUInt64BigEndian(bytes);
            if (word < key) start = mid + 1;
            else if (word > key) end = mid;
            else
            {
                var name = new ObjectId(bytes);
                int order = name.CompareDigest(id);
                if (order == 0) return name == id ? mid : -1;
                if (order < 0) start = mid + 1;
                else end = mid;
            }
        }
        return -1;
    }

    internal IEnumerable<ObjectId> Find(string prefix, CancellationToken token)
    {
        var target = Convert.FromHexString(prefix.PadRight(_hashSize * 2, '0'));
        for (int i = LowerBound(target); i < _count; i++)
        {
            token.ThrowIfCancellationRequested();
            var id = new ObjectId(Name(i));
            if (prefix.Length != 0 && !id.ToString().StartsWith(prefix, StringComparison.Ordinal)) break;
            yield return id;
        }
    }

    // The rank must come from an exact lookup in this index.
    internal int StartAt(int rank) => StartsByRank[rank];

    internal long EndAt(int rank, long packLength) =>
        rank + 1 < _count ? StartsByRank[rank + 1] : packLength - _hashSize;

    internal (ObjectId Id, long End) GetEntry(long start, long packLength)
    {
        if (_slots is { } slots)
        {
            long bucket = start >> 4;
            if ((ulong)bucket >= (uint)slots.Length)
                throw new InvalidDataException("Delta base is not an indexed object.");
            int ordinal = slots[bucket] - 1;
            if (ordinal < 0 || Offset(ordinal) != start)
                throw new InvalidDataException("Delta base is not an indexed object.");
            var rest = slots.AsSpan((int)bucket + 1);
            int next = rest.IndexOfAnyExcept((ushort)0);
            return (new ObjectId(Name(ordinal)), next < 0 ? packLength - _hashSize : Offset(rest[next] - 1));
        }
        if (_blocks is { } blocks)
        {
            if ((ulong)start > (ulong)_last)
                throw new InvalidDataException("Delta base is not an indexed object.");
            int rank = Rank(blocks, (int)start);
            int ordinal = _ordinals[rank];
            // A gap and an interior byte can have the rank of a real entry.
            if (StartsByRank[rank] != start)
                throw new InvalidDataException("Delta base is not an indexed object.");
            return (new ObjectId(Name(ordinal)), EndAt(rank, packLength));
        }
        int index = Array.BinarySearch(_offsets, start);
        if (index < 0) throw new InvalidDataException("Delta base is not an indexed object.");
        long end = index + 1 < _offsets.Length ? _offsets[index + 1] : packLength - _hashSize;
        return (new ObjectId(Name(_ordinals[index])), end);
    }

    // Only keep small packs as snapshots if their full contents match the
    // validated index. Objects in the snapshot still require individual hashes.
    internal bool Matches(ReadOnlySpan<byte> pack)
    {
        Span<byte> digest = stackalloc byte[32];
        if (_hashSize == 20) SHA1.HashData(pack[..^20], digest);
        else SHA256.HashData(pack[..^32], digest);
        return digest[.._hashSize].SequenceEqual(pack[^_hashSize..]);
    }

    internal static int ValidateHeader(ReadOnlySpan<byte> header)
    {
        if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0xff744f63 || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != 2)
            throw new InvalidDataException("Expected a version 2 pack index.");
        int count = 0;
        for (int i = 0; i < 256; i++)
        {
            int next = BinaryPrimitives.ReadInt32BigEndian(header[(8 + i * 4)..]);
            if (next < count) throw new InvalidDataException("Invalid pack fan-out table.");
            count = next;
        }
        return count;
    }

    internal bool MatchesName(ReadOnlySpan<char> name)
    {
        Span<byte> digest = stackalloc byte[32];
        return name.Length == 9 + 2 * _hashSize &&
            Convert.FromHexString(name[5..^4], digest, out _, out _) == OperationStatus.Done &&
            digest[.._hashSize].SequenceEqual(_positions.AsSpan(_positions.Length - 2 * _hashSize, _hashSize));
    }

    internal void ValidatePack(Stream pack) =>
        ValidatePack(pack, _count, _last, _positions.AsSpan(_positions.Length - 2 * _hashSize, _hashSize));

    internal static void ValidatePack(Stream pack, int count, long last, ReadOnlySpan<byte> expected)
    {
        Span<byte> header = stackalloc byte[12];
        pack.ReadExactly(header);
        long end = pack.Length - expected.Length;
        if (!header[..4].SequenceEqual("PACK"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(header[4..]) is not (2 or 3) ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != count ||
            (count == 0 ? end != 12 : end <= last))
            throw new InvalidDataException("Pack header or length disagrees with index.");

        Span<byte> trailer = stackalloc byte[expected.Length];
        pack.Position = end;
        pack.ReadExactly(trailer);
        if (!trailer.SequenceEqual(expected))
            throw new InvalidDataException("Pack checksum disagrees with index.");
    }
}
