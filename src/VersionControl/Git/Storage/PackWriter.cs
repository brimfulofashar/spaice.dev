using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace VersionControl.Git;

// Write whole objects or retain a self-contained pack. Re-read the completed stream
// once to checksum the exact compressed ranges and the patched header.
internal sealed class PackWriter : IDisposable
{
    internal const int MaxMembers = 4_000_000;
    internal readonly record struct Member(ObjectId Id, long Offset, uint Crc);
    private readonly List<Member> _members = [];
    private readonly GitObjectFormat _format;
    private readonly FileStream _stream;
    private readonly long _start;
    private readonly bool _leaveOpen;
    private readonly byte[] _buffer;
    private bool _disposed;
    private byte _version = 2;
    private byte[]? _expected;

    internal PackWriter(string file, GitObjectFormat format)
        : this(new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None), format, false) { }

    // A receive-pack request can put commands before the binary pack.
    internal PackWriter(FileStream stream, GitObjectFormat format, bool leaveOpen)
    {
        _format = format;
        _stream = stream;
        _start = stream.Position;
        _leaveOpen = leaveOpen;
        _stream.Position += 12;
        _buffer = ArrayPool<byte>.Shared.Rent(65536);
    }

    internal int Count => _members.Count;

    internal void Add(GitObject obj, CancellationToken token) => Add(obj, _stream, token);

    private void Add(GitObject obj, Stream output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (obj.Id.Format != _format) throw new InvalidDataException("Object format mismatch.");
        if (_members.Count >= MaxMembers) throw new NotSupportedException("Too many objects in one pack.");
        _members.Add(new(obj.Id, _stream.Position, 0));
        long length = obj.Length;
        int b = (int)obj.Kind << 4 | (int)(length & 15);
        for (long extra = length >> 4; extra > 0; extra >>= 7)
        {
            output.WriteByte((byte)(b | 128));
            b = (int)(extra & 127);
        }
        output.WriteByte((byte)b);
        obj.Content.Position = 0;
        // A zero-byte write need not start a zlib stream on .NET 10.
        // Emit an empty final block with Adler-32 equal to one.
        if (length == 0)
        {
            output.Write([0x78, 0x01, 0x03, 0, 0, 0, 0, 1]);
            return;
        }
        using var compressor = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true);
        while (length > 0)
        {
            token.ThrowIfCancellationRequested();
            int n = obj.Content.Read(_buffer, 0, (int)Math.Min(_buffer.Length, length));
            if (n == 0) throw new EndOfStreamException("Truncated transfer object.");
            compressor.Write(_buffer, 0, n);
            length -= n;
        }
    }

    // Copy the compressed payloads of a subset of a verified pack. Hash
    // both streams so replacement during the copy and damage in staging
    // are caught without reconstructing the delta chains a second time.
    internal void ImportSelected(Stream input, byte[] checksum, PackIndex index,
        Func<ObjectId, bool> selected, int count, Func<ObjectId, GitObject?> read, CancellationToken token)
    {
        using var source = IncrementalHash.CreateHash(_format.HashAlgorithm());
        using HashAlgorithm hash = _format == GitObjectFormat.Sha1 ? SHA1.Create() : SHA256.Create();
        using var output = new CryptoStream(_stream, hash, CryptoStreamMode.Write, leaveOpen: true);
        input.Position = 0;
        Span<byte> header = stackalloc byte[12];
        input.ReadExactly(header);
        source.AppendData(header);
        _version = header[7];
        BinaryPrimitives.WriteInt32BigEndian(header[8..], count);
        _stream.Position = _start;
        output.Write(header);

        CopyMembers(input, output, index, selected, count, read, token, source, null);
        if (!source.GetHashAndReset().AsSpan().SequenceEqual(checksum))
            throw new InvalidDataException("Source pack changed during clone.");
        output.FlushFinalBlock();
        _expected = hash.Hash;
    }

    // Selected offsets come from a local index. Verify every reconstructed
    // object in the staged pack before publishing it.
    internal void ImportIndexed(Stream input, PackIndex index, long[] positions,
        Func<ObjectId, bool> selected, Func<ObjectId, GitObject?> read, CancellationToken token) =>
        CopyMembers(input, _stream, index, selected, positions.Length, read, token, null, positions);

    private void CopyMembers(Stream input, Stream output, PackIndex index, Func<ObjectId, bool> selected,
        int count, Func<ObjectId, GitObject?> read, CancellationToken token, IncrementalHash? source, long[]? positions)
    {
        var offsets = new Dictionary<long, long>(count);
        using var prefix = new MemoryStream(_buffer, writable: false);
        long length = input.Length;
        int width = _format.ByteLength();
        int position = 0;
        while (positions != null ? position < positions.Length : input.Position < length - width)
        {
            token.ThrowIfCancellationRequested();
            if (positions != null) input.Position = positions[position++];
            long start = input.Position;
            var (id, end) = index.GetEntry(start, length);
            bool keep = positions != null || selected(id);
            var first = ReadChunk(end);
            if (keep)
            {
                long destination = _stream.Position;
                int type = (first[0] >> 4) & 7;
                if (type is 6 or 7)
                {
                    prefix.Position = 1;
                    PackStore.ReadLength(prefix, first[0]);
                    int size = (int)prefix.Position;
                    if (type == 6)
                    {
                        long distance = PackStore.ReadDistance(prefix);
                        if (prefix.Position >= first.Length) throw new InvalidDataException("Truncated offset delta.");
                        keep = offsets.TryGetValue(start - distance, out long basis);
                        if (keep && destination - basis != distance)
                        {
                            output.Write(first[..size]);
                            WriteDistance(output, destination - basis);
                            first = first[(int)prefix.Position..];
                        }
                    }
                    else
                    {
                        if (size + width >= first.Length) throw new InvalidDataException("Truncated reference delta.");
                        keep = selected(new ObjectId(first.Slice(size, width)));
                    }
                }

                offsets.Add(start, destination);
                if (keep)
                {
                    _members.Add(new(id, destination, 0));
                    output.Write(first);
                }
                else
                {
                    // Only the edge crossing the selection boundary needs a
                    // whole object. Its descendants can still use their deltas.
                    using var obj = read(id) ?? throw new GitObjectNotFoundException(id);
                    Add(obj, output, token);
                    if (positions != null) continue;
                }
            }
            while (input.Position < end)
            {
                token.ThrowIfCancellationRequested();
                var part = ReadChunk(end);
                if (keep) output.Write(part);
            }
        }

        ReadOnlySpan<byte> ReadChunk(long end)
        {
            var bytes = _buffer.AsSpan(0, (int)Math.Min(end - input.Position, _buffer.Length));
            input.ReadExactly(bytes);
            source?.AppendData(bytes);
            return bytes;
        }
    }

    private static void WriteDistance(Stream output, long distance)
    {
        Span<byte> bytes = stackalloc byte[10];
        int i = bytes.Length;
        bytes[--i] = (byte)(distance & 127);
        while ((distance >>= 7) != 0) bytes[--i] = (byte)(128 | (--distance & 127));
        output.Write(bytes[i..]);
    }

    internal void Import(Stream input, byte[] checksum, IEnumerable<(ObjectId Id, long Offset)> members, CancellationToken token)
    {
        foreach (var (id, offset) in members)
        {
            token.ThrowIfCancellationRequested();
            _members.Add(new(id, offset, 0));
        }
        // Delta resolution order can differ from physical pack order.
        _members.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
        _expected = checksum;
        // Both readers have validated the v2/v3 pack header.
        input.Position = 7;
        _version = (byte)input.ReadByte();
        long end = input.Length - checksum.Length;
        input.Position = 12;
        while (input.Position < end)
        {
            token.ThrowIfCancellationRequested();
            var chunk = _buffer.AsSpan(0, (int)Math.Min(end - input.Position, _buffer.Length));
            input.ReadExactly(chunk);
            _stream.Write(chunk);
        }
    }

    internal byte[] Finish(CancellationToken token)
    {
        long end = _stream.Position;
        _stream.Position = _start;
        Span<byte> header = stackalloc byte[12];
        "PACK"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], _version);
        BinaryPrimitives.WriteInt32BigEndian(header[8..], Count);
        _stream.Write(header);
        using var hash = IncrementalHash.CreateHash(_format.HashAlgorithm());
        hash.AppendData(header);
        for (int i = 0; i < Count; i++)
        {
            long limit = i + 1 == Count ? end : _members[i + 1].Offset;
            uint crc = 0;
            while (_stream.Position < limit)
            {
                token.ThrowIfCancellationRequested();
                int n = (int)Math.Min(_buffer.Length, limit - _stream.Position);
                var part = _buffer.AsSpan(0, n);
                _stream.ReadExactly(part);
                hash.AppendData(part);
                crc = Crc32.Append(crc, part);
            }
            _members[i] = _members[i] with { Crc = crc };
        }
        byte[] checksum = hash.GetHashAndReset();
        if (_expected != null && !checksum.AsSpan().SequenceEqual(_expected))
            throw new InvalidDataException("Copied pack checksum mismatch.");
        _stream.Write(checksum);
        _stream.Flush(flushToDisk: !_leaveOpen);
        if (!_leaveOpen) _stream.Dispose();
        return checksum;
    }

    internal void WriteIndex(string path, byte[] checksum, CancellationToken token)
    {
        using var index = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var hash = IncrementalHash.CreateHash(_format.HashAlgorithm());
        int size = _format.ByteLength();
        token.ThrowIfCancellationRequested();
        _members.Sort(static (a, b) => a.Id.CompareDigest(b.Id));
        Span<int> fanout = stackalloc int[256];
        fanout.Clear();
        Span<byte> id = stackalloc byte[size];
        ObjectId previous = default;
        foreach (var member in _members)
        {
            token.ThrowIfCancellationRequested();
            if (member.Id == previous) throw new InvalidDataException("Duplicate pack object.");
            previous = member.Id;
            member.Id.CopyTo(id);
            fanout[id[0]]++;
        }
        Number(0xff744f63);
        Number(2);
        uint count = 0;
        foreach (int n in fanout) Number(count += (uint)n);
        foreach (var member in _members)
        {
            member.Id.CopyTo(id);
            index.Write(id);
        }
        foreach (var member in _members) Number(member.Crc);
        uint large = 0;
        foreach (var member in _members)
        {
            token.ThrowIfCancellationRequested();
            Number(member.Offset > int.MaxValue ? 0x80000000 | large++ : (uint)member.Offset);
        }
        Span<byte> offset = stackalloc byte[8];
        foreach (var member in _members)
            if (member.Offset > int.MaxValue)
            {
                BinaryPrimitives.WriteInt64BigEndian(offset, member.Offset);
                index.Write(offset);
            }
        index.Write(checksum);
        index.Position = 0;
        int read;
        while ((read = index.Read(_buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(_buffer, 0, read);
        }
        index.Write(hash.GetHashAndReset());
        index.Flush(flushToDisk: true);

        void Number(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            index.Write(bytes);
        }
    }

    internal void Verify(PackStore store, string path, CancellationToken token,
        IReadOnlyDictionary<ObjectId, GitObjectKind>? expected = null)
    {
        if (_expected != null)
        {
            // The staged bytes match the verified import. Check the new
            // index against the offsets recorded as entries were written.
            using var file = RepositoryFile.OpenRead(path);
            var index = new PackIndex(file, _format, PackStore.CacheLimit, token);
            foreach (var member in _members)
            {
                token.ThrowIfCancellationRequested();
                if (index.FindOffset(member.Id) != member.Offset)
                    throw new InvalidDataException("Copied pack index offset mismatch.");
            }
            return;
        }
        using var cursor = new PackStore.Cursor(store);
        foreach (var member in _members)
        {
            token.ThrowIfCancellationRequested();
            using var obj = cursor.TryReadActiveOrCached(member.Id, token) ?? cursor.TryRead(member.Id, token) ??
                throw new InvalidDataException("Missing object in new pack.");
            if (expected != null && obj.Kind != expected[member.Id])
                throw new InvalidDataException("Object type disagrees with referring object.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ArrayPool<byte>.Shared.Return(_buffer);
        if (!_leaveOpen) _stream.Dispose();
    }
}
