using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace VersionControl.Git;

// A wire pack has no index. Validate its trailer before inflation, then
// index objects as their bases become available. Keep recent payloads
// in memory and spill older ones to a private file.
internal sealed class WirePack(GitStore repo, IncomingPack output, CancellationToken token,
    long budget = 16L << 30) : IDisposable
{
    private const int WindowSize = 4 << 20;
    private MemoryStream? _window;
    private FileStream? _scratch;
    private long _spilled;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(repo.Format.HashAlgorithm());
    private readonly Dictionary<long, Payload> _resolved = [];
    private long _remaining = budget;
    private readonly record struct Payload(long Start, long Length, GitObjectKind Kind, int Depth);
    private readonly record struct Delta(long Offset, Payload Program);
    private readonly Dictionary<ObjectId, List<Delta>> _byId = new(ObjectId.DigestComparer.Instance);
    private readonly Dictionary<long, List<Delta>> _byOffset = [];
    private readonly Queue<(long Offset, ObjectId Id, Payload Data)> _ready = [];
    private readonly Dictionary<ObjectId, long> _offsets = new(ObjectId.DigestComparer.Instance);

    public void Dispose()
    {
        _hash.Dispose();
        if (_window != null)
        {
            ArrayPool<byte>.Shared.Return(_window.GetBuffer());
            _window.Dispose();
            _window = null;
        }
        _scratch?.Dispose();
    }

    // The bytes in each slice were hashed as they were expanded. Keep them
    // private to the connectivity walk and avoid expanding entire chains again.
    internal GitObject? Find(ObjectId id)
    {
        if (!_offsets.TryGetValue(id, out var offset)) return null;
        var data = _resolved[offset];
        return new GitObject(id, data.Kind, Open(data));
    }

    internal void Ingest(Stream input)
    {
        if (ReadPack(input) is { } checksum)
        {
            Import(input, checksum);
            return;
        }

        // A thin pack cannot stand alone. Store only received objects.
        foreach (var (id, offset) in _offsets)
        {
            token.ThrowIfCancellationRequested();
            var data = _resolved[offset];
            using var stream = Open(data);
            using var obj = GitObject.ReadVerified(id, data.Kind, data.Length, stream, token);
            output.Add(obj, token);
        }
    }

    internal void Import(Stream input, byte[] checksum) =>
        output.Import(input, checksum, _offsets.Select(e => (e.Key, e.Value)), token);

    internal byte[]? ReadPack(Stream input)
    {
        token.ThrowIfCancellationRequested();
        try { return Decode(input); }
        catch (EndOfStreamException e) { throw new InvalidDataException("Truncated transfer pack.", e); }
    }

    internal void ValidateIndex(PackIndex index)
    {
        if (index.Count != _offsets.Count)
            throw new InvalidDataException("Local pack object count changed during clone.");
        int ordinal = 0;
        foreach (var id in index.Find("", token))
            if (!_offsets.TryGetValue(id, out long offset) || offset != index.Offset(ordinal++))
                throw new InvalidDataException("Local pack index disagrees with decoded objects.");
    }

    private byte[]? Decode(Stream input)
    {
        int size = repo.Format.ByteLength();
        long end = input.Length - size;
        if (end < 12) throw new InvalidDataException("Truncated pack header.");
        input.Position = 0;
        byte[] buffer = new byte[65536];
        while (input.Position < end)
        {
            token.ThrowIfCancellationRequested();
            int bytes = (int)Math.Min(end - input.Position, buffer.Length);
            input.ReadExactly(buffer.AsSpan(0, bytes));
            _hash.AppendData(buffer, 0, bytes);
        }
        Span<byte> digest = stackalloc byte[size];
        input.ReadExactly(digest);
        byte[] checksum = _hash.GetHashAndReset();
        if (!digest.SequenceEqual(checksum)) throw new InvalidDataException("Wire pack checksum mismatch.");

        // The pack is seekable. Share lookahead across adjacent members
        // without changing the source used for the final import.
        using var pack = input is FileStream file ? new PackReader(file.SafeFileHandle, input.Length) : null;
        input = pack ?? input;
        input.Position = 0;
        Span<byte> header = stackalloc byte[12];
        input.ReadExactly(header);
        if (!header.StartsWith("PACK"u8) || BinaryPrimitives.ReadInt32BigEndian(header[4..]) is not (2 or 3))
            throw new InvalidDataException("Unsupported wire pack header.");
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        if (count > 1_000_000) throw new NotSupportedException("More than one million objects in a transfer pack.");
        if (count > (end - 12) / 9) throw new InvalidDataException("Invalid wire pack size.");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long offset = input.Position;
            int first = input.ReadByte();
            if (offset >= end || first < 0) throw new InvalidDataException("Missing pack entry.");
            long length = PackStore.ReadLength(input, first);
            int type = (first >> 4) & 7;
            List<Delta>? wait = null;
            Payload? basis = null;
            if (type == 6)
            {
                long distance = PackStore.ReadDistance(input);
                if (distance == 0 || distance > offset - 12) throw new InvalidDataException("Invalid delta distance.");
                long start = offset - distance;
                if (_resolved.TryGetValue(start, out var payload)) basis = payload;
                else if (!_byOffset.TryGetValue(start, out wait)) _byOffset.Add(start, wait = []);
            }
            else if (type == 7)
            {
                input.ReadExactly(digest);
                var key = new ObjectId(digest);
                if (_offsets.TryGetValue(key, out var found)) basis = _resolved[found];
                else if (!_byId.TryGetValue(key, out wait)) _byId.Add(key, wait = []);
            }
            else if (type is not (>= 1 and <= 4)) throw new InvalidDataException("Unknown wire pack entry type.");

            var kind = type is 6 or 7 ? default : (GitObjectKind)type;
            var (id, data) = Inflate(input, end, length, kind, buffer, basis);
            if (wait != null) wait.Add(new Delta(offset, data));
            else
            {
                _ready.Enqueue((offset, id, data));
                Resolve();
            }
        }
        if (input.Position != end) throw new InvalidDataException("Invalid wire pack entry extent.");

        bool thin = _byId.Count != 0;
        // Thin packs omit bases the receiver advertised. A referenced base
        // may also be the result of a delta that appears later in the pack.
        foreach (var id in _byId.Keys.ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (!_byId.ContainsKey(id)) continue;
            GitObject basis;
            try { basis = repo.ReadObject(id, token); }
            catch (GitObjectNotFoundException) { continue; }
            using (basis)
            {
                var (_, payload) = Append(basis.Content, basis.Length, basis.Kind, 0);
                Expand(payload, _byId[id]);
                _byId.Remove(id);
            }
            Resolve();
        }
        if (_byId.Count != 0 || _byOffset.Count != 0 || _offsets.Count != count)
            throw new InvalidDataException("Missing or cyclic wire pack delta base.");

        // A thin pack cannot stand alone. Only self-contained packs can
        // be imported byte for byte.
        return thin ? null : checksum;
    }

    private (ObjectId, Payload) Inflate(Stream input, long end, long length, GitObjectKind kind, byte[] buffer,
        Payload? basis)
    {
        if (input is PackReader pack && length <= GitObject.BufferedLimit &&
            end - input.Position >= 8 && SmallInflater.TryDecodePrefix(
                pack.Peek((int)Math.Min(end - input.Position, 1024)), buffer.AsSpan(0, (int)length), out int used))
        {
            input.Position += used;
            using var decoded = new MemoryStream(buffer, 0, (int)length, writable: false);
            if (!basis.HasValue) return Append(decoded, length, kind, 0);
            Charge(length);
            return Apply(basis.Value, decoded);
        }
#if NET10_0
        long start = input.Position;
        using var member = new ZlibMemberInput(input, end);
        using var inflated = new ZLibStream(member, CompressionMode.Decompress, leaveOpen: true);
        uint adler = 1;
#else
        // .NET 11 rewinds unread bytes when the underlying stream is seekable.
        using var inflated = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
#endif
        (ObjectId, Payload) result;
        if (basis.HasValue && length <= buffer.Length)
        {
            // A resolved delta needs its instructions only until the next member.
            Charge(length);
            var program = buffer.AsSpan(0, (int)length);
            inflated.ReadExactly(program);
            if (inflated.ReadByte() != -1) throw new InvalidDataException("Delta program longer than declared.");
#if NET10_0
            adler = SmallInflater.Adler32(program);
#endif
            using var instructions = new MemoryStream(buffer, 0, program.Length, writable: false);
            result = Apply(basis.Value, instructions);
        }
        else
        {
            result = Append(inflated, length, kind, 0);
#if NET10_0
            using var payload = Open(result.Item2);
            int n;
            while ((n = payload.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                adler = SmallInflater.Adler32(buffer.AsSpan(0, n), adler);
            }
#endif
            if (basis.HasValue)
            {
                using var instructions = new BufferedStream(Open(result.Item2));
                result = Apply(basis.Value, instructions);
            }
        }
#if NET10_0
        // .NET 10 consumes the entire last read. A valid trailer ends in
        // that read, possibly straddling its left edge. Locate its Adler-32.
        long left = Math.Max(start, member.LastRead - 3);
        var tail = buffer.AsSpan(0, (int)(input.Position - left));
        input.Position = left;
        input.ReadExactly(tail);
        Span<byte> checksum = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(checksum, adler);
        int match = tail.IndexOf(checksum);
        if (match < 0) throw new InvalidDataException("Missing pack member checksum.");
        if (tail[(match + 1)..].IndexOf(checksum) < 0) input.Position = left + match + 4;
        else
        {
            // Repeated trailers or coincidental matches need an exact
            // boundary. Feed one byte at a time only on this ambiguous path.
            input.Position = start;
            using var exact = new ZlibMemberInput(input, end, 1);
            using var retry = new ZLibStream(exact, CompressionMode.Decompress);
            while (retry.Read(buffer) > 0) token.ThrowIfCancellationRequested();
        }
#endif
        return result;
    }

    private void Charge(long length)
    {
        if (length < 0 || length > _remaining)
            throw new NotSupportedException("Expanded transfer exceeds its scratch space limit.");
        _remaining -= length;
    }

    private (ObjectId, Payload) Append(Stream stream, long length, GitObjectKind kind, int depth)
    {
        Charge(length);
        if (kind is GitObjectKind.Commit or GitObjectKind.Tree or GitObjectKind.Tag && length > 64L << 20)
            throw new NotSupportedException("Transfer metadata exceeds 64 MiB.");
        _window ??= new MemoryStream(ArrayPool<byte>.Shared.Rent(WindowSize), 0, WindowSize,
            writable: true, publiclyVisible: true);
        long start = _spilled + _window.Position;
        // Spill only between payloads so each slice has a single backing store.
        if (length > WindowSize - _window.Position)
        {
            _scratch ??= Scratch.CreateFile(bufferSize: 1);
            _scratch.Write(_window.GetBuffer().AsSpan(0, (int)_window.Position));
            _window.Position = 0;
            _spilled = start;
        }
        // A delta program has no object ID. Hash only its reconstructed object.
        bool whole = kind != default;
        if (whole)
        {
            Span<byte> header = stackalloc byte[32];
            _hash.AppendData(header[..GitObject.WriteHeader(header, kind, length)]);
        }
        if (length > WindowSize)
        {
            GitObject.CopyAndHash(stream, _scratch!, length, whole ? _hash : null, token);
            _spilled += length;
        }
        else GitObject.CopyAndHash(stream, _window, length, whole ? _hash : null, token);
        Span<byte> digest = stackalloc byte[32];
        var id = whole ? new ObjectId(digest[.._hash.GetHashAndReset(digest)]) : default;
        return (id, new(start, length, kind, depth));
    }

    private void Resolve()
    {
        while (_ready.TryDequeue(out var item))
        {
            token.ThrowIfCancellationRequested();
            if (!_offsets.TryAdd(item.Id, item.Offset))
                throw new InvalidDataException("Duplicate wire pack object.");
            _resolved.Add(item.Offset, item.Data);
            if (_byOffset.Remove(item.Offset, out var offsets)) Expand(item.Data, offsets);
            if (_byId.Remove(item.Id, out var ids)) Expand(item.Data, ids);
        }
    }

    private void Expand(Payload basis, List<Delta> dependents)
    {
        foreach (var dependent in dependents)
        {
            token.ThrowIfCancellationRequested();
            using var instructions = new BufferedStream(Open(dependent.Program));
            var (id, data) = Apply(basis, instructions);
            _ready.Enqueue((dependent.Offset, id, data));
        }
    }

    private (ObjectId, Payload) Apply(Payload basis, Stream instructions)
    {
        if (basis.Depth >= 4095) throw new NotSupportedException("Wire pack delta chain exceeds 4,096 entries.");
        using var bytes = Open(basis);
        using var delta = new PackDeltaStream(bytes, instructions, instructions.Length, token);
        return Append(delta, delta.Length, basis.Kind, basis.Depth + 1);
    }

    private Slice Open(Payload data) => new(this, data.Start, data.Length);

    private sealed class Slice(WirePack pack, long start, long length) : ReadOnlyStream
    {
        public override long Length => length;
        public override long Position { get; set; }
        public override int Read(Span<byte> buffer)
        {
            if (Position < 0 || Position > length) throw new InvalidDataException("Invalid transfer object offset.");
            int count = (int)Math.Min(buffer.Length, length - Position);
            if (count == 0) return 0;
            // Appending a delta may have spilled its basis since Open.
            int n = count;
            if (start < pack._spilled)
                n = RandomAccess.Read(pack._scratch!.SafeFileHandle, buffer[..count], start + Position);
            else
                pack._window!.GetBuffer().AsSpan((int)(start - pack._spilled + Position), count).CopyTo(buffer);
            Position += n;
            return n;
        }
        public override bool CanSeek => true;
    }
}
