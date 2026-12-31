using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;

namespace VersionControl.Git;

internal sealed partial class LooseStore
{
    internal ObjectId Write(GitObjectKind kind, ReadOnlySpan<byte> content, Stream? input, long length,
        ObjectId? expectedId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (expectedId.HasValue && expectedId.Value.Format != format)
            throw new ArgumentException("Object ID has the wrong format.", nameof(expectedId));
        if (kind != GitObjectKind.Blob && length > 64 * 1024 * 1024)
            throw new NotSupportedException("Non-blob metadata exceeds 64 MiB.");

        if ((File.GetAttributes(objectsDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException("Writing to a linked object store is unsupported.");
        string temporary = Path.Combine(objectsDirectory, "tmp_obj_" + Path.GetRandomFileName());
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        bool published = false;
        try
        {
            ObjectId id;
            using (file)
            {
                Compress(file, kind, content, input, length, token);
                id = Verify(file, kind, length, token);
                if (expectedId.HasValue && expectedId.Value != id)
                    throw new InvalidDataException("Git object hash mismatch.");
                token.ThrowIfCancellationRequested();
                file.Flush(flushToDisk: true);
            }

            string hex = id.ToString();
            string directory = Path.Combine(objectsDirectory, hex[..2]);
            GitStore.EnsureDirectory(directory);
            string destination = Path.Combine(directory, hex[2..]);
            token.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporary, destination, overwrite: false);
                published = true;
            }
            catch (IOException) when (File.Exists(destination))
            {
                // A concurrent writer may have won publication. Never overwrite
                // an existing object, even if its contents are corrupt.
                if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
                    throw new NotSupportedException("Linked loose objects are unsupported for writes.");
                using var existing = TryRead(id, token);
                if (existing == null) throw;
                if (existing.Kind != kind || existing.Length != length)
                    throw new InvalidDataException("Existing object has different metadata.");
            }
            return id;
        }
        finally
        {
            if (!published) File.Delete(temporary);
        }
    }

    private static void Compress(Stream output, GitObjectKind kind, ReadOnlySpan<byte> content, Stream? input,
        long length, CancellationToken token)
    {
        using var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true);
        Span<byte> header = stackalloc byte[32];
        zlib.Write(header[..GitObject.WriteHeader(header, kind, length)]);

        const int block = 65536;
        byte[]? rented = input is null ? null : ArrayPool<byte>.Shared.Rent(block);
        try
        {
            while (length > 0)
            {
                token.ThrowIfCancellationRequested();
                int size = (int)Math.Min(length, block);
                if (input is null)
                {
                    zlib.Write(content[..size]);
                    content = content[size..];
                }
                else
                {
                    size = input.Read(rented!, 0, size);
                    if (size == 0) throw new EndOfStreamException("Short Git object payload.");
                    zlib.Write(rented.AsSpan(0, size));
                }
                length -= size;
            }
        }
        finally
        {
            if (rented != null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // Hash the actual compressed file's contents before deciding its destination.
    // Blob verification needs one scratch buffer regardless of the input length.
    private ObjectId Verify(Stream file, GitObjectKind kind, long length, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        file.Position = 0;
        using var source = new ZlibSource(file, file.Length);
        using var zlib = new ZLibStream(source, CompressionMode.Decompress);
        if (ReadHeader(zlib) != (kind, length)) throw new InvalidDataException("Incorrect object header.");
        using var hash = IncrementalHash.CreateHash(format.HashAlgorithm());
        Span<byte> header = stackalloc byte[32];
        hash.AppendData(header[..GitObject.WriteHeader(header, kind, length)]);
        using var metadata = kind == GitObjectKind.Blob ? null : new MemoryStream((int)length);
        GitObject.CopyAndHash(zlib, metadata ?? Stream.Null, length, hash, token);
        source.EnsureConsumed();
        var id = new ObjectId(hash.GetHashAndReset());
        if (metadata is null) return id;
        var bytes = metadata.GetBuffer();
        switch (kind)
        {
            case GitObjectKind.Commit: _ = new GitCommit(id, bytes); break;
            case GitObjectKind.Tag: _ = new GitTag(id, bytes); break;
            case GitObjectKind.Tree:
                var tree = new GitTree(new TreeData(bytes), format);
                while (tree.Next(token).HasValue) { }
                break;
        }
        return id;
    }
}
