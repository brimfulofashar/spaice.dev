using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace VersionControl.Git;

/// <summary>Which version of a path an index entry represents.</summary>
internal enum GitIndexStage
{
    /// <summary>The staged version of a resolved path.</summary>
    Resolved = 0,
    /// <summary>The common ancestor of a conflict.</summary>
    Base = 1,
    /// <summary>The version on the current side of a conflict.</summary>
    Ours = 2,
    /// <summary>The version on the incoming side of a conflict.</summary>
    Theirs = 3
}

/// <summary>One staged file, or one side of an unresolved conflict.</summary>
internal readonly record struct GitIndexEntry(GitTreeEntry File, GitIndexStage Stage = GitIndexStage.Resolved)
{
    /// <summary>The repository-relative path.</summary>
    public GitPath Path => File.Path;
}

// Git stores modification times in seconds and nanoseconds. Compare at
// FileInfo precision and never reuse a timestamp that races the index.
internal readonly record struct IndexStat(DateTime Modified, uint Size)
{
    // Keep the index header location even when a racy timestamp or
    // missing size forces a fresh comparison of the working file.
    internal int Offset { get; init; }
    internal bool Original { get; init; }

    internal static IndexStat Read(ReadOnlySpan<byte> header, DateTime indexTime)
    {
        uint seconds = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        uint nanos = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
        uint size = BinaryPrimitives.ReadUInt32BigEndian(header[36..]);
        // Git can zero the size of a racily clean entry to force a reread.
        if (seconds == 0 || nanos >= 1_000_000_000 || size == 0) return default;
        var modified = DateTime.UnixEpoch.AddTicks(seconds * TimeSpan.TicksPerSecond + nanos / 100);
        return modified < indexTime ? new(modified, size) : default;
    }

    internal static void Clear(Span<byte> header)
    {
        header[..24].Clear();
        header[28..40].Clear(); // Keep the file mode.
    }

    internal void Write(Span<byte> header)
    {
        long ticks = (Modified - DateTime.UnixEpoch).Ticks;
        if (Size == 0) return;
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)(ticks / TimeSpan.TicksPerSecond));
        BinaryPrimitives.WriteUInt32BigEndian(header[12..], (uint)(ticks % TimeSpan.TicksPerSecond * 100));
        BinaryPrimitives.WriteUInt32BigEndian(header[36..], Size);
    }
}

internal static class WorktreeIndex
{
    private const int Limit = 128 << 20;
    private const int PathMask = 0xfff;

    // Preserve foreign stat fields during a rewrite. A reset to the same
    // entries can also reuse the encoded paths, omitting optional extensions.
    internal sealed class StatRefresh(Memory<byte> body)
    {
        internal ReadOnlySpan<byte> Header(int offset) => body.Span.Slice(offset, 40);
    }

    internal static (GitIndexEntry[] Entries, int? Version, StatRefresh? Refresh) Read(string path, GitObjectFormat format,
        CancellationToken token, Dictionary<GitTreeEntry, IndexStat>? stats = null, bool retainEncoding = false)
    {
        var (data, time) = ReadVerified(path, format, token);
        return data == null ? ([], null, null) : Decode(data, format, token, stats, retainEncoding, time);
    }

    internal static (byte[]? Data, DateTime Time) ReadVerified(string path, GitObjectFormat format, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.LinkTarget != null) throw new NotSupportedException("Index links are unsupported.");
        FileStream input;
        try { input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return default; }
        using (input)
        {
            if (input.Length > Limit) throw new NotSupportedException("Index exceeds 128 MiB.");
            byte[] data = new byte[input.Length];
            for (int i = 0; i < data.Length; i += 65536)
            {
                token.ThrowIfCancellationRequested();
                input.ReadExactly(data.AsSpan(i, Math.Min(data.Length - i, 65536)));
            }
            int size = format.ByteLength();
            if (data.Length < 12 + size || !data.AsSpan().StartsWith("DIRC"u8)) throw Invalid();
            var hash = CryptographicOperations.HashData(format.HashAlgorithm(), data.AsSpan(..^size));
            if (!CryptographicOperations.FixedTimeEquals(data.AsSpan(^size), hash))
                throw new InvalidDataException("Index checksum mismatch.");
            return (data, File.GetLastWriteTimeUtc(input.SafeFileHandle));
        }
    }

    internal static (GitIndexEntry[] Entries, int Version, StatRefresh? Refresh) Decode(Memory<byte> buffer,
        GitObjectFormat format, CancellationToken token,
        Dictionary<GitTreeEntry, IndexStat>? stats, bool retainEncoding, DateTime indexTime)
    {
        ReadOnlySpan<byte> data = buffer.Span;
        int size = format.ByteLength();
        var body = data[..^size];
        int version = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
        if (version is < 2 or > 4) throw new NotSupportedException("Unsupported index format.");
        int count = BinaryPrimitives.ReadInt32BigEndian(body[8..]);
        body = body[12..];
        if ((uint)count > body.Length / (44 + size)) throw Invalid();
        var result = new GitIndexEntry[count];
        // A refresh needs a slot for every regular file, even one with no usable timestamp.
        var refreshStats = retainEncoding ? stats : null;
        refreshStats?.EnsureCapacity(count);
        int budget = Limit;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int header = 42 + size;
            if (body.Length <= header) throw Invalid();
            var mode = (GitFileMode)BinaryPrimitives.ReadInt32BigEndian(body[24..]);
            var id = new ObjectId(body.Slice(40, size));
            int flags = BinaryPrimitives.ReadUInt16BigEndian(body[(header - 2)..]);
            if ((flags & 0xc000) != 0)
                throw new NotSupportedException("Extended and assume-unchanged index entries are unsupported.");
            var stat = stats == null ? default : IndexStat.Read(body, indexTime);
            int offset = data.Length - size - body.Length;
            var name = body[header..];
            var previous = i == 0 ? default : result[i - 1];
            int prefix = 0;
            if (version == 4)
            {
                int remove = ReadStripCount(ref name);
                prefix = previous.Path.Bytes.Length - remove;
                if (prefix < 0) throw Invalid();
            }
            int suffix = name[..Math.Min(name.Length, GitPath.Limit + 1)].IndexOf((byte)0);
            if (suffix < 0 || (flags & PathMask) != Math.Min(PathMask, prefix + suffix)) throw Invalid();
            GitPath.CheckLength(prefix + suffix);
            budget -= prefix + suffix + header;
            if (budget < 0) throw new NotSupportedException("Expanded index exceeds 128 MiB.");
            GitPath path;
            try
            {
                path = prefix == 0 ? new GitPath(name[..suffix]) :
                    new GitPath([.. previous.Path.Bytes[..prefix], .. name[..suffix]]);
            }
            catch (ArgumentException e) { throw new InvalidDataException("Invalid index path.", e); }

            if (version == 4) body = name[(suffix + 1)..];
            else
            {
                int padding = 8 - (header + suffix) % 8;
                if (name.Length - suffix < padding || name.Slice(suffix, padding).ContainsAnyExcept((byte)0))
                    throw Invalid();
                body = name[(suffix + padding)..];
            }
            var entry = new GitIndexEntry(new(path, mode, id), (GitIndexStage)((flags >> 12) & 3));
            Check(previous, entry, format);
            if (stats != null && entry.Stage == GitIndexStage.Resolved && (stat.Size != 0 || retainEncoding) &&
                mode is GitFileMode.Regular or GitFileMode.Executable)
            {
                if (retainEncoding)
                    stat = stat with { Offset = offset, Original = stat.Size != 0 };
                stats.Add(entry.File, stat);
            }
            else if (refreshStats != null)
            {
                // No refresh record will replace these fields on an in-place reset.
                IndexStat.Clear(buffer.Span[offset..]);
            }
            result[i] = entry;
        }

        var refresh = refreshStats == null ? null
            : new StatRefresh(buffer[..(data.Length - size - body.Length)]);
        // Uppercase extensions are optional caches. Lowercase signatures
        // change the meaning of the index (for example split or sparse).
        while (!body.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            if (body.Length < 8) throw Invalid();
            if (body[0] is < (byte)'A' or > (byte)'Z')
                throw new NotSupportedException("Required index extension is unsupported.");
            int length = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
            if ((uint)length > body.Length - 8) throw Invalid();
            body = body[(8 + length)..];
        }
        return (result, version, refresh);
    }

    private static int ReadStripCount(ref ReadOnlySpan<byte> bytes)
    {
        int n = 0;
        while (!bytes.IsEmpty)
        {
            byte b = bytes[0];
            bytes = bytes[1..];
            n = (n << 7) + (b & 127);
            if (n > GitPath.Limit) throw Invalid();
            if (b < 128) return n;
            n++;
        }
        throw Invalid();
    }

    private static void Check(GitIndexEntry previous, GitIndexEntry current, GitObjectFormat format)
    {
        if (current.Path.Bytes.IsEmpty || current.File.Id.Format != format ||
            current.File.Mode is not (GitFileMode.Regular or GitFileMode.Executable or GitFileMode.SymbolicLink or GitFileMode.GitLink)
            || (uint)current.Stage > 3) throw Invalid();
        Span<byte> id = stackalloc byte[format.ByteLength()];
        current.File.Id.CopyTo(id);
        if (!id.ContainsAnyExcept((byte)0)) throw Invalid();
        int order = previous.Path.CompareTo(current.Path);
        if (order > 0 || order == 0 && (previous.Stage == GitIndexStage.Resolved || current.Stage <= previous.Stage)) throw Invalid();
    }

    internal static ObjectId Write(Stream output, GitObjectFormat format, IReadOnlyList<GitIndexEntry> entries,
        CancellationToken token, int version, Dictionary<GitTreeEntry, IndexStat>? stats, StatRefresh? original)
    {
        token.ThrowIfCancellationRequested();
        if (version is < 2 or > 4) throw new ArgumentOutOfRangeException(nameof(version));
        using var hash = IncrementalHash.CreateHash(format.HashAlgorithm());
        Span<byte> header = stackalloc byte[42 + format.ByteLength()];
        "DIRC"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], version);
        BinaryPrimitives.WriteInt32BigEndian(header[8..], entries.Count);
        Append(header[..12]);
        Span<byte> padding = stackalloc byte[8];
        padding.Clear();
        Span<byte> strip = stackalloc byte[4];
        GitIndexEntry previous = default;
        int budget = Limit - 12 - format.ByteLength();
        foreach (var item in entries)
        {
            token.ThrowIfCancellationRequested();
            Check(previous, item, format);
            header.Clear();
            if (stats != null && item.Stage == GitIndexStage.Resolved && stats.TryGetValue(item.File, out var stat))
            {
                // Keep Git's ctime, identity and nanosecond precision only
                // for the original path, mode and object, under the same lock.
                if (stat.Original && original != null) original.Header(stat.Offset).CopyTo(header);
                else stat.Write(header);
            }
            BinaryPrimitives.WriteInt32BigEndian(header[24..], (int)item.File.Mode);
            item.File.Id.CopyTo(header[40..]);
            var name = item.Path.Bytes;
            int flags = ((int)item.Stage << 12) | Math.Min(PathMask, name.Length);
            BinaryPrimitives.WriteUInt16BigEndian(header[^2..], (ushort)flags);
            int zeros = version == 4 ? 1 : 8 - (header.Length + name.Length) % 8;
            budget -= header.Length + name.Length + zeros;
            Append(header);
            if (version == 4)
            {
                int common = previous.Path.Bytes.CommonPrefixLength(name);
                int remove = previous.Path.Bytes.Length - common;
                int start = strip.Length;
                strip[--start] = (byte)(remove & 127);
                while ((remove >>= 7) != 0) strip[--start] = (byte)(0x80 | (--remove & 127));
                Append(strip[start..]);
                budget -= strip.Length - start;
                name = name[common..];
            }
            if (budget < 0) throw new NotSupportedException("Index exceeds 128 MiB.");
            Append(name);
            Append(padding[..zeros]);
            previous = item;
        }
        var digest = hash.GetHashAndReset();
        output.Write(digest);
        return new ObjectId(digest);

        void Append(ReadOnlySpan<byte> bytes)
        {
            output.Write(bytes);
            hash.AppendData(bytes);
        }
    }

    private static InvalidDataException Invalid() => new("Malformed Git index.");
}
