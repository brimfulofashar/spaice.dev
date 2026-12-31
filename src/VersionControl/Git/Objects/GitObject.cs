using System.Buffers;
using System.Security.Cryptography;

namespace VersionControl.Git;

/// <summary>The four canonical Git object types, after resolving any deltas.</summary>
internal enum GitObjectKind
{
    /// <summary>A snapshot with its history and metadata.</summary>
    Commit = 1,
    /// <summary>A directory.</summary>
    Tree,
    /// <summary>File or symbolic link content.</summary>
    Blob,
    /// <summary>An annotated tag.</summary>
    Tag
}

/// <summary>A verified snapshot. Dispose it to release its stream and any temporary file.</summary>
internal sealed class GitObject : IDisposable
{
    /// <summary>The hash of the canonical header and content.</summary>
    public ObjectId Id { get; }

    /// <summary>The decoded object type.</summary>
    public GitObjectKind Kind { get; }

    /// <summary>Uncompressed length in bytes, excluding the header.</summary>
    public long Length { get; }

    /// <summary>A private, seekable stream positioned at the start of the payload on return.</summary>
    public Stream Content { get; }

    internal GitObject(ObjectId id, GitObjectKind kind, Stream content)
    {
        Id = id;
        Kind = kind;
        Content = content;
        Length = content.Length;
    }

    /// <summary>All of it.</summary>
    public byte[] Bytes()
    {
        var bytes = new byte[Length];
        Content.Position = 0;
        Content.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Releases the content stream.</summary>
    public void Dispose() => Content.Dispose();

    internal static GitObjectKind ParseKind(ReadOnlySpan<byte> type)
    {
        if (type.SequenceEqual("commit"u8)) return GitObjectKind.Commit;
        if (type.SequenceEqual("tree"u8)) return GitObjectKind.Tree;
        if (type.SequenceEqual("blob"u8)) return GitObjectKind.Blob;
        if (type.SequenceEqual("tag"u8)) return GitObjectKind.Tag;
        throw new InvalidDataException("Unknown Git object type.");
    }

    internal static int WriteHeader(Span<byte> header, GitObjectKind kind, long length)
    {
        ReadOnlySpan<byte> type = kind switch
        {
            GitObjectKind.Commit => "commit "u8,
            GitObjectKind.Tree => "tree "u8,
            GitObjectKind.Blob => "blob "u8,
            GitObjectKind.Tag => "tag "u8,
            _ => throw new InvalidDataException("Invalid Git object type.")
        };

        type.CopyTo(header);
        System.Buffers.Text.Utf8Formatter.TryFormat(length, header[type.Length..], out int written);
        header[type.Length + written] = 0;
        return type.Length + written + 1;
    }

    internal const int BufferedLimit = 8192;

    internal static GitObject VerifyBuffer(ObjectId id, GitObjectKind kind, ArraySegment<byte> payload)
    {
        VerifyPayload(id, kind, payload.AsSpan());
        return Buffered(id, kind, payload);
    }

    internal static void VerifyPayload(ObjectId id, GitObjectKind kind, ReadOnlySpan<byte> bytes)
    {
        if (id != HashPayload(id.Format, kind, bytes)) throw new InvalidDataException("Git object hash mismatch.");
    }

    internal static ObjectId HashPayload(GitObjectFormat format, GitObjectKind kind, ReadOnlySpan<byte> bytes)
    {
        Span<byte> digest = stackalloc byte[32];
        if (bytes.Length > BufferedLimit)
        {
            using var hash = IncrementalHash.CreateHash(format.HashAlgorithm());
            Span<byte> prefix = stackalloc byte[32];
            hash.AppendData(prefix[..WriteHeader(prefix, kind, bytes.Length)]);
            hash.AppendData(bytes);
            return new ObjectId(digest[..hash.GetHashAndReset(digest)]);
        }
        Span<byte> canonical = stackalloc byte[32 + bytes.Length];
        int header = WriteHeader(canonical, kind, bytes.Length);
        bytes.CopyTo(canonical[header..]);
        canonical = canonical[..(header + bytes.Length)];
        int size = format switch
        {
            GitObjectFormat.Sha1 => SHA1.HashData(canonical, digest),
            GitObjectFormat.Sha256 => SHA256.HashData(canonical, digest),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        return new ObjectId(digest[..size]);
    }

    private static GitObject Verified(ObjectId id, GitObjectKind kind, ArraySegment<byte> bytes, ReadOnlySpan<byte> digest)
    {
        if (id != new ObjectId(digest))
            throw new InvalidDataException("Git object hash mismatch.");
        return Buffered(id, kind, bytes);
    }

    internal static GitObject Buffered(ObjectId id, GitObjectKind kind, ArraySegment<byte> bytes) =>
        new(id, kind, new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: true, publiclyVisible: true));

    internal static GitObject CopyVerified(ObjectId id, GitObjectKind kind, ReadOnlySpan<byte> payload) =>
        Buffered(id, kind, payload.ToArray());

    // One delta chain has a single kind and hash algorithm. Equal-length
    // versions share a canonical header. Reuse a digest state only after
    // comparing the entire prefix with the immediately preceding verified
    // version. Its private stream stays live until reconstruction completes.
    internal sealed class DeltaVerifier(GitObjectKind kind, GitObjectFormat format) : IDisposable
    {
        private IncrementalHash? _hash;
        private Stream? _verifiedBasis;
        private int _prefixLength;

        // The current base must stay readable while the next version is
        // being reconstructed. Alternate two rentals for intermediate
        // versions. The last result always owns a separate, exact array.
        private byte[]? _current, _spare;

        internal ArraySegment<byte> Rent(int length)
        {
            if (_spare is null || _spare.Length < length)
            {
                var next = ArrayPool<byte>.Shared.Rent(length);
                if (_spare is not null) ArrayPool<byte>.Shared.Return(_spare);
                _spare = next;
            }
            (_current, _spare) = (_spare, _current);
            return new ArraySegment<byte>(_current, 0, length);
        }

        internal GitObject Read(ObjectId id, MemoryStream basis, PackDeltaStream delta, bool intermediate)
        {
            int length = (int)delta.Length;
            ArraySegment<byte> payload = intermediate ? Rent(length) : GC.AllocateUninitializedArray<byte>(length);
            var bytes = payload.AsSpan();
            delta.ReadExactly(bytes);
            if (delta.ReadByte() != -1) throw new InvalidDataException("Trailing delta data.");

            int shared = length == basis.Length ? bytes.CommonPrefixLength(basis.GetBuffer()) : 0;
            if (shared < 1024) return VerifyBuffer(id, kind, payload);
            // A spill or a different encoding may have bypassed this verifier.
            // Match the exact stream as pooled arrays can be reused.
            if (_hash is null || basis != _verifiedBasis || shared < _prefixLength)
            {
                _hash?.Dispose();
                _hash = IncrementalHash.CreateHash(format.HashAlgorithm());
                Span<byte> header = stackalloc byte[32];
                int size = WriteHeader(header, kind, bytes.Length);
                _hash.AppendData(header[..size]);
                _prefixLength = 0;
            }
            if (shared > _prefixLength)
            {
                _hash.AppendData(bytes[_prefixLength..shared]);
                _prefixLength = shared;
            }

            using var hash = _hash.Clone();
            hash.AppendData(bytes[shared..]);
            Span<byte> digest = stackalloc byte[32];
            var result = Verified(id, kind, payload, digest[..hash.GetHashAndReset(digest)]);
            _verifiedBasis = result.Content;
            return result;
        }

        public void Dispose()
        {
            if (_current is not null) ArrayPool<byte>.Shared.Return(_current);
            if (_spare is not null) ArrayPool<byte>.Shared.Return(_spare);
            _current = _spare = null;
            _hash?.Dispose();
        }
    }

    internal static GitObject ReadUnverified(ObjectId id, GitObjectKind kind, long length, Stream stream,
        CancellationToken token, DeltaVerifier? scratch) =>
        length <= Scratch.MemoryLimit
            ? Buffered(id, kind, ReadPayload(stream, checked((int)length), token, scratch))
            : ReadVerified(id, kind, length, stream, token);

    internal static GitObject ReadVerified(ObjectId id, GitObjectKind kind, long length,
        Stream uncompressedContent, CancellationToken cancellationToken, DeltaVerifier? scratch = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (length < 0) throw new InvalidDataException("Negative object length.");
        if (length <= Scratch.MemoryLimit)
            return VerifyBuffer(id, kind, ReadPayload(uncompressedContent, (int)length, cancellationToken, scratch));

        using var hash = IncrementalHash.CreateHash(id.Format.HashAlgorithm());
        Span<byte> header = stackalloc byte[32];
        int size = WriteHeader(header, kind, length);
        hash.AppendData(header[..size]);

        Stream snapshot = Scratch.CreateFile();
        try
        {
            CopyAndHash(uncompressedContent, snapshot, length, hash, cancellationToken);
            Span<byte> digest = stackalloc byte[32];
            if (id != new ObjectId(digest[..hash.GetHashAndReset(digest)]))
                throw new InvalidDataException("Git object hash mismatch.");
            snapshot.Position = 0;
            return new GitObject(id, kind, snapshot);
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    private static ArraySegment<byte> ReadPayload(Stream source, int length, CancellationToken token,
        DeltaVerifier? scratch)
    {
        ArraySegment<byte> bytes = scratch is null ? GC.AllocateUninitializedArray<byte>(length) : scratch.Rent(length);
        for (int position = 0; position < length;)
        {
            token.ThrowIfCancellationRequested();
            int count = source.Read(bytes.AsSpan(position, Math.Min(65536, length - position)));
            if (count == 0) throw new InvalidDataException("Git object shorter than declared.");
            position += count;
        }
        // Force zlib to validate the trailer when the payload filled the buffer.
        if (source.ReadByte() != -1) throw new InvalidDataException("Git object longer than declared.");
        return bytes;
    }

    internal static void CopyAndHash(Stream source, Stream destination, long remaining,
        IncrementalHash? hash, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(remaining, 65536));
        try
        {
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = source.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, remaining)));
                if (read == 0) throw new InvalidDataException("Git object shorter than declared.");
                hash?.AppendData(buffer.AsSpan(0, read));
                destination.Write(buffer.AsSpan(0, read));
                remaining -= read;
            }
            if (source.ReadByte() != -1) throw new InvalidDataException("Git object longer than declared.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
