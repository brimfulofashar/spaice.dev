using System.Globalization;

namespace VersionControl.Git;

/// <summary>A local Git repository. Ref lookups see subsequent updates.</summary>
/// <remarks>Each returned stream owns its snapshot. The repository retains no open file handles.</remarks>
internal sealed partial class GitStore
{
    private readonly RepositoryLayout _layout;
    private readonly RefStore _refs;
    private readonly LooseStore _loose;
    private readonly PackStore _packs;
    private readonly MetadataCache<ObjectId, GitCommit> _commits = new(4 * 1024 * 1024, ObjectId.DigestComparer.Instance);
    private readonly MetadataCache<ObjectId, GitTag> _tags = new(1024 * 1024, ObjectId.DigestComparer.Instance);
    private readonly MetadataCache<ObjectId, TreeData> _trees;
    // Intermediate versions in a long delta chain must not evict requested trees.
    private readonly MetadataCache<ObjectId, PackStore.TreeBase> _treeBases = new(4 * 1024 * 1024, ObjectId.DigestComparer.Instance);
    private readonly MetadataCache<ObjectId, byte[]> _blobs = new(4 * 1024 * 1024, ObjectId.DigestComparer.Instance);
    private sealed record CommitBytes(ObjectId Id, byte[] Data, ObjectId Source);
    private CommitBytes? _peeled;

    internal GitStore(RepositoryLayout layout, TimeProvider? clock = null) : this(layout, clock, null) { }

    private GitStore(RepositoryLayout layout, TimeProvider? clock, GitStore? reuse)
    {
        _layout = layout;
        _trees = reuse?._trees ?? new(4 * 1024 * 1024, ObjectId.DigestComparer.Instance);
        _refs = new RefStore(layout, clock);
        _refs.CheckHistoryOverrides();
        string objects = Path.Combine(layout.CommonDirectory, "objects");
        if (File.Exists(Path.Combine(objects, "info", "alternates")))
            throw new NotSupportedException("Alternate object directories are unsupported.");
        _loose = new LooseStore(objects, Format);
        _packs = new PackStore(objects, Format, reuse?._packs.Indexes, fullVerification: layout.FullVerification);
    }

    /// <summary>Discovers a repository from a directory or gitfile.</summary>
    public static GitStore Open(string path, RepositoryOptions? options = null) =>
        new(RepositoryLayout.Open(path, options));

    /// <summary>The per-worktree Git directory.</summary>
    public string GitDirectory => _layout.GitDirectory;
    /// <summary>The shared Git directory containing objects and common refs.</summary>
    public string CommonDirectory => _layout.CommonDirectory;
    /// <summary>The working tree when present.</summary>
    public string? WorkingDirectory => _layout.WorkingDirectory;
    /// <summary>Whether this is a bare repository.</summary>
    public bool IsBare => _layout.IsBare;
    /// <summary>The repository object format.</summary>
    public GitObjectFormat Format => _layout.Format;
    /// <summary>The reference and reflog storage format.</summary>
    public GitReferenceStorage ReferenceStorage => _layout.ReferenceStorage;
    /// <summary>Configuration at open or the last edit through this instance, in read order.</summary>
    public IReadOnlyList<GitConfigEntry> Configuration => _layout.Configuration;

    /// <summary>Finds a ref, including an unborn HEAD. Returns null when absent.</summary>
    /// <remarks>Loose ref lookups follow directory links unless
    /// <see cref="RepositoryOptions.FullVerification"/> is enabled.</remarks>
    public GitReference? FindReference(string name, CancellationToken cancellationToken = default) =>
        _refs.Resolve(name, cancellationToken);

    /// <summary>Enumerates refs under refs/ in Git byte order. The first MoveNext collects
    /// the names. Cancellation applies to collection and iteration.</summary>
    public IEnumerable<GitReference> EnumerateReferences(CancellationToken cancellationToken = default) =>
        _refs.Enumerate(cancellationToken);

    /// <summary>Reports whether a local shallow boundary hides the given commit's ancestry.</summary>
    public bool IsShallow(ObjectId id)
    {
        CheckFormat(id);
        return _refs.IsShallow(id);
    }

    private void CheckFormat(ObjectId id)
    {
        if (id.Format != Format) throw new ArgumentException("Object ID has the wrong format.", nameof(id));
    }

    /// <summary>Verifies the object and returns its uncompressed payload. Dispose the result after use.</summary>
    public GitObject ReadObject(ObjectId id, CancellationToken cancellationToken = default) =>
        ReadObject(id, cancellationToken, null);

    private GitObject ReadObject(ObjectId id, CancellationToken token, PackStore.Cursor? cursor)
    {
        CheckFormat(id);
        if (cursor == null)
            return _packs.TryRead(id, token, _loose) ?? throw new GitObjectNotFoundException(id);
        return cursor.TryReadActiveOrCached(id, token) ?? _loose.TryRead(id, token) ??
            cursor.TryRead(id, token) ?? throw new GitObjectNotFoundException(id);
    }

    /// <summary>Decodes a commit by its exact ID.</summary>
    public GitCommit ReadCommit(ObjectId id, CancellationToken cancellationToken = default) =>
        ReadCommit(id, cancellationToken, null);

    private GitCommit ReadCommit(ObjectId id, CancellationToken cancellationToken, PackStore.Cursor? cursor)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _commits.Find(id) ?? LoadCommit(id, cancellationToken, cursor);
    }

    private GitCommit LoadCommit(ObjectId id, CancellationToken cancellationToken, PackStore.Cursor? cursor)
    {
        // Peeling checks the type, but need not parse the commit. Pass its
        // verified bytes to a subsequent read without reopening the object.
        var peeled = Volatile.Read(ref _peeled);
        if (peeled?.Id == id)
        {
            Interlocked.CompareExchange(ref _peeled, null, peeled);
            return ParseCommit(id, peeled.Data);
        }
        using var standalone = cursor is null ? new PackStore.Cursor(_packs, PackStore.IndexLookup.ProbeLarge) : null;
        using var obj = ReadObject(id, cancellationToken, cursor ?? standalone);
        return ParseCommit(id, Metadata(obj, GitObjectKind.Commit, cancellationToken));
    }

    private GitCommit ParseCommit(ObjectId id, byte[] data)
    {
        var commit = new GitCommit(id, data);
        _commits.Remember(id, commit, commit.CacheCost);
        return commit;
    }

    /// <summary>Decodes one annotated tag without following its target.</summary>
    public GitTag ReadTag(ObjectId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_tags.Find(id) is { } cached) return cached;
        using var obj = ReadObject(id, cancellationToken);
        return ParseTag(obj, cancellationToken);
    }

    private GitTag ParseTag(GitObject obj, CancellationToken token)
    {
        var data = Metadata(obj, GitObjectKind.Tag, token);
        var tag = new GitTag(obj.Id, data);
        _tags.Remember(obj.Id, tag, 512 + 3 * data.Length);
        return tag;
    }

    private static byte[] Metadata(GitObject obj, GitObjectKind expected, CancellationToken token)
    {
        if (obj.Kind != expected)
            throw new InvalidDataException($"Expected {expected} object, found {obj.Kind}.");
        if (obj.Length > 64 * 1024 * 1024)
            throw new NotSupportedException("Non-blob metadata exceeds 64 MiB.");
        if (obj.Content is MemoryStream memory) return memory.GetBuffer();
        var bytes = GC.AllocateUninitializedArray<byte>((int)obj.Length);
        for (int i = 0; i < bytes.Length; i += 65536)
        {
            token.ThrowIfCancellationRequested();
            obj.Content.ReadExactly(bytes.AsSpan(i, Math.Min(bytes.Length - i, 65536)));
        }
        return bytes;
    }

    /// <summary>Resolves a ref, upstream or unique hexadecimal ID (at least four digits), with optional ^, ~ or peeling suffixes.</summary>
    public ObjectId Resolve(string revision, CancellationToken cancellationToken = default) =>
        ResolveCore(revision, false, cancellationToken);

    /// <summary>Resolves a revision and follows annotated tags to a commit.</summary>
    public ObjectId ResolveCommit(string revision, CancellationToken cancellationToken = default) =>
        ResolveCore(revision, true, cancellationToken);

    /// <summary>Reads both endpoints of a comparison using one packed reference table.
    /// Loose references can change independently while the names are being read.</summary>
    public (GitCommit From, GitCommit To) ReadCommitPair(string fromRevision, string toRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var from = BaseName(fromRevision);
        var to = BaseName(toRevision);
        string? head = null;
        var leftName = LookupName(from, ref head);
        var rightName = from == to ? leftName : LookupName(to, ref head);
        // Pair HEAD with the branch selected when expanding its upstream, even
        // if a concurrent checkout switches the symbolic HEAD between lookups.
        if (head is not null)
        {
            if (leftName is "HEAD" or "@") leftName = "refs/heads/" + head;
            if (rightName is "HEAD" or "@") rightName = "refs/heads/" + head;
        }
        var refs = _refs.ResolvePair(leftName, rightName, cancellationToken);
        var left = ResolveCore(fromRevision, from, refs.From, true, cancellationToken);
        var first = ReadCommit(left, cancellationToken);
        var right = ResolveCore(toRevision, to, refs.To, true, cancellationToken);
        return (first, ReadCommit(right, cancellationToken));
    }

    private static string BaseName(string revision)
    {
        ArgumentException.ThrowIfNullOrEmpty(revision);
        int end = revision.AsSpan().IndexOfAny('~', '^');
        return end < 0 ? revision : revision[..end];
    }

    private ObjectId ResolveCore(string revision, bool requireCommit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var name = BaseName(revision);
        string? head = null;
        return ResolveCore(revision, name, FindReference(LookupName(name, ref head), token), requireCommit, token);
    }

    private ObjectId ResolveCore(string revision, string name, GitReference? reference,
        bool requireCommit, CancellationToken token)
    {
        var id = ResolveName(name, reference, token);
        IReadOnlySet<ObjectId>? boundaries = null;
        bool verified = false;
        var suffix = revision.AsSpan(name.Length);
        while (!suffix.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            char op = suffix[0];
            suffix = suffix[1..];
            if (op == '^' && suffix.StartsWith("{", StringComparison.Ordinal))
            {
                int close = suffix.IndexOf('}');
                if (close < 0) throw new FormatException("Unterminated peeling suffix.");
                GitObjectKind? kind = suffix[1..close] switch
                {
                    "" => null,
                    "commit" => GitObjectKind.Commit,
                    "tree" => GitObjectKind.Tree,
                    "tag" => GitObjectKind.Tag,
                    "blob" => GitObjectKind.Blob,
                    _ => throw new FormatException("Unknown peeling suffix.")
                };
                id = Peel(id, kind, token);
                verified = true;
                suffix = suffix[(close + 1)..];
            }
            else if (op is '^' or '~')
            {
                int digits = 0;
                while (digits < suffix.Length && char.IsAsciiDigit(suffix[digits])) digits++;
                int count = 1;
                if (digits > 0 && !int.TryParse(suffix[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out count))
                    throw new FormatException("Invalid revision count.");
                suffix = suffix[digits..];
                id = Peel(id, GitObjectKind.Commit, token);
                int parent = op == '~' ? 1 : count;
                int steps = op == '~' ? count : Math.Min(count, 1);
                for (int i = 0; i < steps; i++)
                {
                    var commit = ReadCommit(id, token);
                    if ((boundaries ??= _refs.ReadShallow(token)).Contains(id)) throw new ShallowHistoryException(id);
                    if (parent > commit.Parents.Count) throw new KeyNotFoundException("No such parent.");
                    id = commit.Parents[parent - 1];
                }
                verified = steps == 0;
            }
            else
                throw new FormatException("Invalid revision suffix.");
        }

        if (requireCommit) return Peel(id, GitObjectKind.Commit, token);
        if (!verified) ReadObject(id, token).Dispose();
        return id;
    }

    private static bool IsHex(string name)
    {
        foreach (char c in name)
            if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    private ObjectId ResolveName(string name, GitReference? reference, CancellationToken token)
    {
        ObjectId? match = null;
        if (name.Length >= 4 && name.Length <= Format.ByteLength() * 2 && IsHex(name))
        {
            if (name.Length == Format.ByteLength() * 2)
                match = ObjectId.Parse(name);
            else
            {
                string prefix = name.ToLowerInvariant();
                foreach (var id in _loose.Find(prefix, token).Concat(_packs.Find(prefix, token)))
                {
                    if (match.HasValue && match.Value != id) throw new AmbiguousRevisionException(name);
                    match = id;
                }
            }
        }
        if (reference != null && match.HasValue) throw new AmbiguousRevisionException(name);
        return match ?? reference?.Id ?? throw new KeyNotFoundException("Missing revision or unborn branch.");
    }

    internal ObjectId Peel(ObjectId id, GitObjectKind? target, CancellationToken token)
    {
        // Only a complete peel can reuse the original tag ID. An enclosing
        // tag still needs its declared type and the full chain depth checked.
        if (target == GitObjectKind.Commit && Volatile.Read(ref _peeled) is { } known &&
            (known.Id == id || known.Source == id))
        {
            token.ThrowIfCancellationRequested();
            return known.Id;
        }
        return PeelWithInfo(id, target, token, null).Id;
    }

    private (ObjectId Id, GitObjectKind Kind, GitTag? Tag) PeelWithInfo(
        ObjectId id, GitObjectKind? target, CancellationToken token, PackStore.Cursor? cursor,
        PackStore.Cursor? incoming = null)
    {
        bool shared = cursor is not null;
        try
        {
            GitObjectKind? declared = null;
            GitTag? outer = null;
            var source = id;
            for (int depth = 0; depth < 128; depth++)
            {
                token.ThrowIfCancellationRequested();
                // The ref was resolved for this query. Only immutable objects
                // addressed by their full IDs can be reused across queries.
                if (target == GitObjectKind.Commit && Volatile.Read(ref _peeled)?.Id == id)
                {
                    if (declared.HasValue && declared != GitObjectKind.Commit)
                        throw new InvalidDataException("Object type disagrees with referring object.");
                    return (id, GitObjectKind.Commit, outer);
                }
                var commit = _commits.Find(id);
                var tag = commit is null ? _tags.Find(id) : null;
                using var obj = commit is null && tag is null
                    ? incoming?.TryReadActiveOrCached(id, token) ?? incoming?.TryRead(id, token) ??
                        ReadObject(id, token, cursor ??= new PackStore.Cursor(_packs,
                            target == GitObjectKind.Commit ? PackStore.IndexLookup.Probe : PackStore.IndexLookup.Full))
                    : null;
                var kind = obj?.Kind ?? (commit is null ? GitObjectKind.Tag : GitObjectKind.Commit);
                if (declared.HasValue && kind != declared.Value)
                    throw new InvalidDataException("Object type disagrees with referring object.");
                if (kind == target || (target == null && kind != GitObjectKind.Tag))
                {
                    if (incoming == null && obj is { Kind: GitObjectKind.Commit, Length: <= 65536, Content: MemoryStream memory })
                        Volatile.Write(ref _peeled, new CommitBytes(id, memory.GetBuffer(), source));
                    return (id, kind, outer);
                }
                if (kind == GitObjectKind.Tag)
                {
                    tag ??= incoming == null ? ParseTag(obj!, token) : new GitTag(id, Metadata(obj!, kind, token));
                    outer ??= tag;
                    id = tag.TargetId;
                    declared = tag.TargetKind;
                }
                else if (kind == GitObjectKind.Commit && target == GitObjectKind.Tree)
                {
                    commit ??= new GitCommit(id, Metadata(obj!, GitObjectKind.Commit, token));
                    id = commit.TreeId;
                    declared = GitObjectKind.Tree;
                }
                else
                    throw new InvalidOperationException("Revision cannot be peeled to the requested type.");
            }
            throw new InvalidDataException("Tag chain too deep.");
        }
        finally
        {
            if (!shared) cursor?.Dispose();
        }
    }

    /// <summary>Yields at most limit commits starting at tip. Throws when a requested parent is hidden by a shallow boundary.</summary>
    public IEnumerable<GitCommit> WalkFirstParent(ObjectId tip, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var boundaries = _refs.ReadShallow(cancellationToken);
        bool shallow = boundaries.Count != 0;
        using var cursor = new PackStore.Cursor(_packs, limit <= 1024 ? PackStore.IndexLookup.Probe : PackStore.IndexLookup.Full);
        while (limit > 0)
        {
            var commit = ReadCommit(tip, cancellationToken, cursor);
            yield return commit;
            if (--limit == 0) yield break;
            if (shallow && boundaries.Contains(tip)) throw new ShallowHistoryException(tip);
            if (!commit.TryGetFirstParent(out tip)) yield break;
        }
    }
}

/// <summary>An object was named but is absent from local storage.</summary>
internal sealed class GitObjectNotFoundException(ObjectId id) : KeyNotFoundException($"Missing Git object {id}.")
{
    /// <summary>The missing object.</summary>
    public ObjectId Id { get; } = id;
}

/// <summary>A history query needed a parent beyond a shallow boundary.</summary>
internal sealed class ShallowHistoryException(ObjectId id) : InvalidOperationException($"Incomplete history at {id}.")
{
    /// <summary>The boundary commit.</summary>
    public ObjectId Id { get; } = id;
}
