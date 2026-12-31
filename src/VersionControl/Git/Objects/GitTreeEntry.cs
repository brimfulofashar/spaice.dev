namespace VersionControl.Git;

/// <summary>Canonical mode bits stored in a Git tree.</summary>
internal enum GitFileMode
{
    /// <summary>040000</summary>
    Directory = 0x4000,
    /// <summary>100644</summary>
    Regular = 0x81A4,
    /// <summary>100755</summary>
    Executable = 0x81ED,
    /// <summary>120000</summary>
    SymbolicLink = 0xA000,
    /// <summary>160000</summary>
    GitLink = 0xE000
}

/// <summary>One tree entry with its relative path, mode and object ID.</summary>
internal readonly record struct GitTreeEntry(GitPath Path, GitFileMode Mode, ObjectId Id)
{
    /// <summary>The object type implied by the mode. Gitlinks name commits in a different repository.</summary>
    public GitObjectKind Kind => Mode switch
    {
        GitFileMode.Directory => GitObjectKind.Tree,
        GitFileMode.GitLink => GitObjectKind.Commit,
        _ => GitObjectKind.Blob
    };

    // Git orders a directory as if it had a trailing slash.
    internal static int CompareName(ReadOnlySpan<byte> left, GitFileMode leftMode,
        ReadOnlySpan<byte> right, GitFileMode rightMode)
    {
        int n = Math.Min(left.Length, right.Length);
        int order = left[..n].SequenceCompareTo(right[..n]);
        if (order != 0) return order;
        int a = left.Length > n ? left[n] : leftMode == GitFileMode.Directory ? '/' : 0;
        int b = right.Length > n ? right[n] : rightMode == GitFileMode.Directory ? '/' : 0;
        return a - b;
    }
}

// Reserve the index cost up front, even if the directory is only read
// once. Each entry takes at least 29 bytes in a SHA-1 tree. Leave the
// largest cacheable trees unindexed to stay within the per-entry limit.
internal sealed class TreeData(byte[] bytes, bool verified = false)
{
    internal byte[] Bytes => bytes;
    private bool Indexable => bytes.Length is >= 4096 and <= 895 * 1024;
    internal int CacheCost => bytes.Length + 160 + (Indexable ? bytes.Length / 7 + 24 : 0);

    private volatile bool _verified = verified;
    private volatile int _validatedCount;
    private volatile int[]? _offsets;

    // A comparison can populate the cache without hashing the tree.
    // Publish success only after checking the immutable payload.
    internal void Verify(ObjectId id)
    {
        if (_verified) return;
        GitObject.VerifyPayload(id, GitObjectKind.Tree, bytes);
        _verified = true;
    }

    internal void Validated(int count)
    {
        if (Indexable) _validatedCount = count;
    }

    // Only a completed scan can enable this path. Never trust a partially
    // consumed enumeration, a cancelled lookup or a malformed suffix.
    internal int[]? Offsets(int hashSize, CancellationToken token)
    {
        if (_offsets is { } ready) return ready;
        int count = _validatedCount;
        if (count == 0) return null;
        var offsets = new int[count];
        int start = 0;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            offsets[i] = start;
            start += bytes.AsSpan(start).IndexOf((byte)0) + 1 + hashSize;
        }
        // Concurrent readers may build the same immutable index.
        _offsets = offsets;
        return offsets;
    }
}

// Keep only the encoded directory and its current entry while walking trees.
internal sealed class GitTree(TreeData storage, GitObjectFormat format, bool checkOrder = true)
{
    private readonly byte[] data = storage.Bytes;
    internal int Length => data.Length;
    private int _offset;
    private GitPath _previous;
    private GitFileMode _previousMode;
    private HashSet<GitPath>? _possibleConflicts;

    internal GitTreeEntry? Next(CancellationToken token) => Advance(token) ? Current : null;

    internal bool Advance(CancellationToken token)
    {
        if (_offset == data.Length) return false;
        ReadEntry(token);
        return true;
    }

    private ReadOnlySpan<byte> Digest => data.AsSpan(_offset - format.ByteLength(), format.ByteLength());
    internal GitTreeEntry Current => new(_previous, _previousMode, new ObjectId(Digest));

    internal int CompareName(GitTree other) =>
        GitTreeEntry.CompareName(_previous.Bytes, _previousMode, other._previous.Bytes, other._previousMode);

    internal bool SameTarget(GitTree other) =>
        _previousMode == other._previousMode && Digest.SequenceEqual(other.Digest);

    internal GitTreeEntry? Find(ReadOnlySpan<byte> name, CancellationToken token)
    {
        if (storage.Offsets(format.ByteLength(), token) is { } offsets)
        {
            // "a.txt" sorts between a file "a" and a directory "a/".
            // Search both possible positions using the original byte order.
            return Search(offsets, name, GitFileMode.Regular) ?? Search(offsets, name, GitFileMode.Directory);
        }
        int count = 0;
        GitTreeEntry? match = null;
        // Only decode the requested ID, but check ordering and integrity
        // through the end of the directory, even after a match.
        while (_offset != data.Length)
        {
            var hash = ReadEntry(token);
            count++;
            if (_previous.Bytes.SequenceEqual(name))
                match = new GitTreeEntry(_previous, _previousMode, new ObjectId(hash));
        }
        storage.Validated(count);
        return match;
    }

    private GitTreeEntry? Search(int[] offsets, ReadOnlySpan<byte> name, GitFileMode target)
    {
        int lo = 0, hi = offsets.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            int start = offsets[mid];
            var rest = data.AsSpan(start);
            int space = rest.IndexOf((byte)' ');
            int nul = rest.IndexOf((byte)0);
            var mode = Mode(rest[..space]);
            var bytes = data.AsMemory(start + space + 1, nul - space - 1);
            int order = GitTreeEntry.CompareName(bytes.Span, mode, name, target);
            if (order == 0)
                return new GitTreeEntry(GitPath.EntryName(bytes), mode, new ObjectId(rest.Slice(nul + 1, format.ByteLength())));
            if (order < 0) lo = mid + 1;
            else hi = mid;
        }
        return null;
    }

    private ReadOnlySpan<byte> ReadEntry(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rest = data.AsSpan(_offset);
        int hashSize = format.ByteLength();
        int space = rest.IndexOf((byte)' ');
        int nul = rest.IndexOf((byte)0);
        if (space <= 0 || nul <= space + 1 || rest.Length - nul - 1 < hashSize)
            throw new InvalidDataException("Malformed Git tree entry.");
        GitFileMode mode = Mode(rest[..space]);
        var name = GitPath.EntryName(data.AsMemory(_offset + space + 1, nul - space - 1));
        var hash = rest.Slice(nul + 1, hashSize);
        if (!hash.ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Null object ID in Git tree.");
        if (checkOrder && _offset != 0)
        {
            var left = _previous.Bytes;
            var right = name.Bytes;
            int order = left.Length == right.Length
                ? left.SequenceCompareTo(right)
                : GitTreeEntry.CompareName(left, _previousMode, right, mode);
            if (order >= 0 || (mode == GitFileMode.Directory && _possibleConflicts?.Contains(name) == true))
                throw new InvalidDataException("Duplicate or unordered Git tree entry.");

            // Files and directories of the same name can be separated by entries
            // such as "a.txt" between "a" and "a/". Only those prefixes need tracking.
            if (_previousMode != GitFileMode.Directory && right.Length > left.Length &&
                right[left.Length] < '/' && right.StartsWith(left))
                (_possibleConflicts ??= []).Add(_previous);
        }
        _previous = name;
        _previousMode = mode;
        _offset += nul + 1 + hashSize;
        return hash;
    }

    private static GitFileMode Mode(ReadOnlySpan<byte> mode)
    {
        if (mode.SequenceEqual("40000"u8)) return GitFileMode.Directory;
        if (mode.SequenceEqual("100644"u8)) return GitFileMode.Regular;
        if (mode.SequenceEqual("100755"u8)) return GitFileMode.Executable;
        if (mode.SequenceEqual("120000"u8)) return GitFileMode.SymbolicLink;
        if (mode.SequenceEqual("160000"u8)) return GitFileMode.GitLink;
        throw new InvalidDataException("Invalid Git file mode.");
    }
}
