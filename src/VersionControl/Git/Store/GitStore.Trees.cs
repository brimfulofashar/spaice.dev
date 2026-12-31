using System.Text;

namespace VersionControl.Git;

/// <summary>The change to a non-directory tree entry.</summary>
internal enum GitChangeKind
{
    /// <summary>A new path.</summary>
    Added,
    /// <summary>A removed path.</summary>
    Deleted,
    /// <summary>The content ID changed, possibly together with the executable bit.</summary>
    Modified,
    /// <summary>Only the executable bit changed.</summary>
    ModeChanged,
    /// <summary>A switch between a file, symbolic link and gitlink.</summary>
    TypeChanged,
    /// <summary>A move with the old and new paths in Before and After.</summary>
    Renamed
}

/// <summary>A change between snapshots. An absent side indicates an addition or deletion.</summary>
internal sealed record GitChange
{
    internal GitChange(GitTreeEntry? before, GitTreeEntry? after)
    {
        if (before is null && after is null) throw new ArgumentException("A change needs at least one entry.");
        Before = before;
        After = after;
        if (before is not { } a) Kind = GitChangeKind.Added;
        else if (after is not { } b) Kind = GitChangeKind.Deleted;
        else if (((int)a.Mode & 0xF000) != ((int)b.Mode & 0xF000)) Kind = GitChangeKind.TypeChanged;
        else Kind = a.Id != b.Id ? GitChangeKind.Modified : GitChangeKind.ModeChanged;
    }

    internal GitChange(GitTreeEntry before, GitTreeEntry after, int similarity)
    {
        if ((uint)similarity > 100) throw new ArgumentOutOfRangeException(nameof(similarity));
        Kind = GitChangeKind.Renamed;
        Before = before;
        After = after;
        Similarity = similarity;
    }

    /// <summary>How the entry changed.</summary>
    public GitChangeKind Kind { get; }

    /// <summary>The original entry, absent for additions.</summary>
    public GitTreeEntry? Before { get; }

    /// <summary>The resulting entry, absent for deletions.</summary>
    public GitTreeEntry? After { get; }

    /// <summary>The destination path, or the source path for deletions.</summary>
    public GitPath Path => (After ?? Before)!.Value.Path;

    /// <summary>Content similarity from 0 to 100 for a rename, otherwise null.</summary>
    public int? Similarity { get; }
}

internal sealed partial class GitStore
{
    private readonly record struct PathKey(ObjectId Tree, GitPath Path);
    private sealed record PathValue(GitFileMode Mode, ObjectId Id);
    private readonly MetadataCache<PathKey, PathValue> _paths = new(1024 * 1024);

    /// <summary>Reads one directory by tree ID, with entry names relative to that directory.</summary>
    public IReadOnlyList<GitTreeEntry> ReadTree(ObjectId treeId, CancellationToken cancellationToken = default)
    {
        var tree = OpenTree(treeId, cancellationToken);
        var entries = new List<GitTreeEntry>();
        while (tree.Next(cancellationToken) is { } entry)
            entries.Add(entry);
        return entries.AsReadOnly();
    }

    private GitTree OpenTree(ObjectId id, CancellationToken token, PackStore.Cursor? cursor = null)
    {
        token.ThrowIfCancellationRequested();
        bool check = cursor?.ComparingTrees != true;
        if (_trees.Find(id) is { } cached)
        {
            if (check) cached.Verify(id);
            return new GitTree(cached, Format, check);
        }
        if (_treeBases.Find(id) is not { Bytes: var bytes })
        {
            using var tree = ReadObject(id, token, cursor);
            bytes = Metadata(tree, GitObjectKind.Tree, token);
        }
        else if (check) GitObject.VerifyPayload(id, GitObjectKind.Tree, bytes);
        var data = new TreeData(bytes, verified: check);
        _trees.Remember(id, data, data.CacheCost);
        return new GitTree(data, Format, check);
    }

    /// <summary>Looks up a path at a commit. Does not follow symlinks or enter submodules.</summary>
    public GitTreeEntry? FindEntry(ObjectId commitId, GitPath path, CancellationToken cancellationToken = default)
    {
        using var cursor = new PackStore.Cursor(_packs, PackStore.IndexLookup.Probe);
        return FindEntry(commitId, path, cursor, cancellationToken);
    }

    private GitTreeEntry? FindEntry(ObjectId commitId, GitPath path, PackStore.Cursor cursor, CancellationToken cancellationToken)
    {
        if (path.Bytes.IsEmpty) throw new ArgumentException("Expected a Git path.", nameof(path));
        var root = ReadCommit(commitId, cancellationToken, cursor).TreeId;
        if (_paths.Find(new PathKey(root, path)) is { } cached)
            return new GitTreeEntry(path, cached.Mode, cached.Id);

        var tree = root;
        foreach (var range in path.Bytes.Split((byte)'/'))
        {
            var name = path.Bytes[range];
            var directory = OpenTree(tree, cancellationToken, cursor);
            if (directory.Find(name, cancellationToken) is not { } entry) return null;
            if (range.End.Value == path.Bytes.Length)
            {
                // A caller can pass a slice of a large tree. Retain only the exact
                // path bytes and only after all directories have been validated.
                if (path.Bytes.Length <= 4096)
                    _paths.Remember(new PathKey(root, new GitPath(path.Bytes)), new PathValue(entry.Mode, entry.Id),
                        path.Bytes.Length + 256);
                return entry with { Path = path };
            }
            if (entry.Mode != GitFileMode.Directory) return null;
            tree = entry.Id;
        }
        return null;
    }

    /// <summary>Returns a verified, seekable snapshot of a blob. The caller must dispose the stream.</summary>
    public Stream OpenBlob(ObjectId id, CancellationToken cancellationToken = default) =>
        OpenBlob(id, null, cancellationToken);

    private Stream OpenBlob(ObjectId id, PackStore.Cursor? cursor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_blobs.Find(id) is { } cached)
        {
            var copy = new MemoryStream(cached.Length);
            copy.Write(cached);
            copy.Position = 0;
            return copy;
        }

        using var load = cursor == null ? OpenCursor() : null;
        var obj = ReadBlob(id, cancellationToken, cursor ?? load!);
        // Bound each copy below the large object heap threshold. Never share
        // cached bytes with a caller, even through a stream's backing buffer.
        if (obj.Length <= 64 * 1024 && obj.Content is MemoryStream memory)
            _blobs.Remember(id, memory.ToArray(), (int)obj.Length + 128);
        return obj.Content;
    }

    internal PackStore.Cursor OpenCursor() => new(_packs);

    internal GitObject ReadBlob(ObjectId id, CancellationToken token, PackStore.Cursor cursor)
    {
        var obj = ReadObject(id, token, cursor);
        if (obj.Kind != GitObjectKind.Blob)
        {
            obj.Dispose();
            throw new InvalidOperationException("The requested object is not a blob.");
        }
        return obj;
    }

    /// <summary>Opens a file or raw symbolic link target by commit. The caller must dispose the stream.</summary>
    public Stream OpenFile(ObjectId commitId, GitPath path, CancellationToken cancellationToken = default)
    {
        // Keep one view of the pack for the commit, directories and file.
        using var cursor = new PackStore.Cursor(_packs, PackStore.IndexLookup.Probe);
        var entry = FindEntry(commitId, path, cursor, cancellationToken) ?? throw new FileNotFoundException("No such Git path.");
        if (entry.Kind != GitObjectKind.Blob) throw new InvalidOperationException("Expected a file or symbolic link.");
        return OpenBlob(entry.Id, cursor, cancellationToken);
    }

    /// <summary>Decodes a whole file using the specified encoding (UTF-8 by default). For large files use OpenFile.</summary>
    public string ReadText(ObjectId commitId, GitPath path, Encoding? encoding = null, CancellationToken cancellationToken = default)
    {
        using var file = OpenFile(commitId, path, cancellationToken);
        if (file.Length > 64 * 1024 * 1024)
            throw new NotSupportedException("File exceeds the 64 MiB text limit. Use OpenFile instead.");
        using var reader = new StreamReader(file, encoding ?? Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        var builder = new StringBuilder();
        Span<char> buffer = stackalloc char[2048];
        while (reader.Read(buffer) is > 0 and var count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.Append(buffer[..count]);
        }
        return builder.ToString();
    }

    /// <summary>Recursively enumerates all non-directory paths in Git order, without opening blobs.</summary>
    public IEnumerable<GitTreeEntry> EnumerateFiles(ObjectId commitId, CancellationToken cancellationToken = default)
    {
        var tree = ReadCommit(commitId, cancellationToken).TreeId;
        foreach (var change in WalkTrees(null, tree, cancellationToken))
            yield return change.After!.Value;
    }

    /// <summary>
    /// Compares commits in Git path order. A null old commit means the empty tree.
    /// The default streams changes without reading blobs. Rename detection buffers
    /// the comparison and reports moves at their destination paths.
    /// Comparing two commits assumes packed tree IDs and entry ordering are correct
    /// unless <see cref="RepositoryOptions.FullVerification"/> is enabled.
    /// </summary>
    public IEnumerable<GitChange> Compare(ObjectId? oldCommitId, ObjectId newCommitId,
        GitCompareOptions? options = null, CancellationToken cancellationToken = default)
    {
        options?.Validate();
        ObjectId? before = oldCommitId is { } id ? ReadCommit(id, cancellationToken).TreeId : null;
        var after = ReadCommit(newCommitId, cancellationToken).TreeId;
        // An unchanged root needs no traversal state, even for two
        // different commits. Both commit IDs have already been checked.
        if (before == after) return [];
        var changes = before.HasValue && !_layout.FullVerification
            ? CompareTrees(before.Value, after, cancellationToken)
            : WalkTrees(before, after, cancellationToken);
        return before.HasValue && options is { Renames: not GitRenameDetection.None }
            ? DetectRenames(changes, options, cancellationToken) : changes;
    }

    private readonly TreeComparisonCache _comparisons = new();

    // Overlapping history reports compare many of the same tree pairs.
    // Keep only completed small comparisons, before applying rename options.
    private IEnumerable<GitChange> CompareTrees(ObjectId before, ObjectId after, CancellationToken token)
    {
        var key = (before, after);
        if (_comparisons.Find(key) is { } cached)
        {
            foreach (var change in cached)
            {
                token.ThrowIfCancellationRequested();
                yield return change;
            }
            yield break;
        }

        List<GitChange>? result = [];
        int cost = 256;
        foreach (var change in WalkTrees(before, after, token))
        {
            if (result != null)
            {
                cost += 256 + change.Path.Bytes.Length;
                if (cost <= 16 * 1024) result.Add(change);
                else result = null;
            }
            yield return change;
        }
        if (result != null) _comparisons.Remember(key, result.ToArray(), cost);
    }

    private IEnumerable<GitChange> WalkTrees(ObjectId? before, ObjectId after, CancellationToken token)
    {
        // A recursive listing consumes trees once. Keep intermediate
        // versions only when comparing two snapshots.
        using var cursor = new PackStore.Cursor(_packs, before.HasValue ? PackStore.IndexLookup.ProbeLarge : PackStore.IndexLookup.Full,
            treeBases: before.HasValue && !_layout.FullVerification ? _treeBases : null);
        var stack = new Stack<DirectoryPair>();
        byte[] prefix = [];
        long activeBytes = 0;
        Push(0, before, after);
        while (stack.TryPeek(out var pair))
        {
            token.ThrowIfCancellationRequested();
            if (!pair.Next(token, out var left, out var right))
            {
                activeBytes -= pair.Length;
                stack.Pop();
                continue;
            }

            var entry = (left ?? right)!.Value;
            int length = pair.PrefixLength + entry.Path.Bytes.Length;
            GitPath.CheckLength(length);
            if (entry.Mode == GitFileMode.Directory)
            {
                if (prefix.Length <= length)
                    Array.Resize(ref prefix, Math.Max(length + 1, Math.Min(GitPath.Limit, prefix.Length * 2)));
                entry.Path.Bytes.CopyTo(prefix.AsSpan(pair.PrefixLength));
                prefix[length] = (byte)'/';
                Push(length + 1, left?.Id, right?.Id);
            }
            else
            {
                var path = GitPath.FromPrefix(prefix.AsSpan(0, pair.PrefixLength), entry.Path);
                yield return new GitChange(
                    left is { } a ? a with { Path = path } : null,
                    right is { } b ? b with { Path = path } : null);
            }
        }

        void Push(int prefixLength, ObjectId? a, ObjectId? b)
        {
            if (stack.Count >= 1024) throw new NotSupportedException("Git tree nesting exceeds 1024 levels.");
            var pair = new DirectoryPair(prefixLength,
                a.HasValue ? OpenTree(a.Value, token, cursor) : null, b.HasValue ? OpenTree(b.Value, token, cursor) : null);
            activeBytes += pair.Length;
            if (activeBytes > 128 * 1024 * 1024)
                throw new NotSupportedException("Open Git tree data exceeds 128 MiB.");
            stack.Push(pair);
        }
    }

    // Merge the already ordered directory entries, descending only when their IDs differ.
    private sealed class DirectoryPair(int prefixLength, GitTree? before, GitTree? after)
    {
        internal int PrefixLength { get; } = prefixLength;
        internal int Length { get; } = (before?.Length ?? 0) + (after?.Length ?? 0);
        private GitTree? _left = before, _right = after;
        private int _order;

        internal bool Next(CancellationToken token, out GitTreeEntry? left, out GitTreeEntry? right)
        {
            // Advance the side just consumed, or both for a matched name.
            // Compare the encoded IDs before constructing entries for the caller.
            do
            {
                if (_order <= 0 && _left != null && !_left.Advance(token)) _left = null;
                if (_order >= 0 && _right != null && !_right.Advance(token)) _right = null;
                _order = _left == null ? 1 : _right == null ? -1 : _left.CompareName(_right);
            } while (_order == 0 && _left!.SameTarget(_right!));

            left = _order <= 0 ? _left?.Current : null;
            right = _order >= 0 ? _right?.Current : null;
            return left.HasValue || right.HasValue;
        }
    }
}
