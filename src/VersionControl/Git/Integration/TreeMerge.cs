namespace VersionControl.Git;

internal sealed partial class GitStore
{
    // Clean intermediate merges need only the sorted files. Materialize
    // resolved index entries when the final checkout is actually staged.
    internal sealed record MergeSnapshot(GitTreeEntry[] Files, GitMergeConflict[] Conflicts,
        IReadOnlyList<GitIndexEntry>? ConflictIndex = null)
    {
        internal IReadOnlyList<GitIndexEntry> CreateIndex() =>
            ConflictIndex ?? Array.ConvertAll(Files, e => new GitIndexEntry(e));
    }

    private sealed record MergePath(GitTreeEntry? Base, GitTreeEntry? Ours, GitTreeEntry? Theirs,
        GitTreeEntry? Working, GitConflictKind? Conflict);

    // Multiple best common ancestors are combined recursively. Intermediate
    // trees are private objects. No virtual commit is published through a ref.
    internal MergeSnapshot CombineHeads(ObjectId ours, ObjectId theirs, GitIdentity actor, CancellationToken token)
    {
        int budget = 128;
        ObjectId? basis = Common(ours, theirs, 0) ?? throw new InvalidOperationException("The histories are unrelated.");
        return CombineTrees(basis, ours, theirs, token);

        ObjectId? Common(ObjectId a, ObjectId b, int depth)
        {
            if (depth > 32 || --budget < 0) throw new NotSupportedException("Too many recursive merge bases.");
            var bases = MergeBases(a, b, token);
            if (bases.Count == 0) return null;
            var result = bases[0];
            for (int i = 1; i < bases.Count; i++)
            {
                var other = bases[i];
                var parent = Common(result, other, depth + 1);
                var merged = CombineTrees(parent, result, other, token);
                result = WriteCommit(WriteVerifiedTree(merged.Files, token), [result, other], actor, actor,
                    "virtual merge base\n"u8, cancellationToken: token);
            }
            return result;
        }
    }

    internal MergeSnapshot CombineTrees(ObjectId? basis, ObjectId ours, ObjectId? theirs, CancellationToken token)
    {
        Dictionary<GitPath, GitTreeEntry> Files(ObjectId? id) =>
            id == null ? [] : EnumerateFiles(id.Value, token).ToDictionary(e => e.Path);
        var original = Files(basis);
        var left = Files(ours);
        var right = Files(theirs);
        // Replay and virtual merges may have a different attribute tree from HEAD.
        var files = left.Values.Where(e => WorktreeAttributes.IsAttributes(e.Path)).ToArray();
        var attributes = new Lazy<WorktreeAttributes>(() =>
        {
            var layout = new WorktreePaths(this);
            var rules = files.ToDictionary(e => WorktreePaths.Name(e.Path), layout.Comparer);
            return new(this, layout, rules, token, preferWorking: RequireHead(token).Id == ours);
        });
        var options = new GitCompareOptions { Renames = GitRenameDetection.Similarity };
        Dictionary<GitPath, GitPath> Renames(ObjectId? id) =>
            basis == null || id == null ? [] : Compare(basis, id.Value, options, token)
                .Where(e => e.Kind == GitChangeKind.Renamed)
                .ToDictionary(e => e.Before!.Value.Path, e => e.Path);

        var movedLeft = Renames(ours);
        var movedRight = Renames(theirs);
        var paths = new Dictionary<GitPath, MergePath>();
        foreach (var (path, file) in original)
        {
            token.ThrowIfCancellationRequested();
            var a = movedLeft.GetValueOrDefault(path, path);
            var b = movedRight.GetValueOrDefault(path, path);
            GitTreeEntry? l = left.Remove(a, out var oursFile) ? oursFile : null;
            GitTreeEntry? r = right.Remove(b, out var theirsFile) ? theirsFile : null;
            if (a != path && b != path && a != b)
            {
                Add(path, new(file, null, null, null, GitConflictKind.Rename));
                Add(a, new(null, l, null, l, GitConflictKind.Rename));
                Add(b, new(null, null, r, r, GitConflictKind.Rename));
                continue;
            }
            var destination = a != path ? a : b;
            var old = file with { Path = destination };
            l = At(l, destination);
            r = At(r, destination);
            if (destination != path && (l == null || r == null))
                Add(destination, new(old, l, r, l ?? r, GitConflictKind.Rename));
            else Add(destination, MergeFile(old, l, r, attributes, token));
        }
        foreach (var (path, file) in left)
        {
            token.ThrowIfCancellationRequested();
            GitTreeEntry? r = right.Remove(path, out var added) ? added : null;
            Add(path, MergeFile(null, file, r, attributes, token));
        }
        foreach (var (path, file) in right)
        {
            token.ThrowIfCancellationRequested();
            Add(path, new(null, null, file, file, null));
        }

        // If a file blocks a directory, keep the directory and expose the
        // conflicting file at a distinct, tracked path for resolution.
        var directories = new HashSet<GitPath>();
        foreach (var path in paths.Keys)
        {
            token.ThrowIfCancellationRequested();
            for (int i = path.Bytes.LastIndexOf((byte)'/'); i > 0; i = path.Bytes[..i].LastIndexOf((byte)'/'))
                if (!directories.Add(new GitPath(path.Bytes[..i]))) break;
        }
        foreach (var path in directories)
        {
            token.ThrowIfCancellationRequested();
            if (!paths.Remove(path, out var file)) continue;
            var displaced = new GitPath([.. path.Bytes, .. (file.Ours != null ? "~HEAD"u8 : "~incoming"u8)]);
            while (paths.ContainsKey(displaced) || directories.Contains(displaced))
            {
                token.ThrowIfCancellationRequested();
                displaced = new GitPath([.. displaced.Bytes, (byte)'~']);
            }
            paths.Add(displaced, new(At(file.Base, displaced), At(file.Ours, displaced), At(file.Theirs, displaced),
                At(file.Working, displaced), GitConflictKind.DirectoryFile));
        }

        var working = new List<GitTreeEntry>();
        List<GitIndexEntry>? index = null;
        var conflicts = new List<GitMergeConflict>();
        foreach (var (path, file) in paths.OrderBy(pair => pair.Key))
        {
            token.ThrowIfCancellationRequested();
            if (file.Conflict is { } kind)
            {
                index ??= working.Select(e => new GitIndexEntry(e)).ToList();
                conflicts.Add(new(path, kind, file.Base, file.Ours, file.Theirs));
                if (file.Base.HasValue) index.Add(new(file.Base.Value, GitIndexStage.Base));
                if (file.Ours.HasValue) index.Add(new(file.Ours.Value, GitIndexStage.Ours));
                if (file.Theirs.HasValue) index.Add(new(file.Theirs.Value, GitIndexStage.Theirs));
            }
            else index?.Add(new(file.Working!.Value));
            if (file.Working is { } entry) working.Add(entry);
        }
        return new(working.ToArray(), conflicts.ToArray(), index);

        static GitTreeEntry? At(GitTreeEntry? entry, GitPath name) => entry is { } e ? e with { Path = name } : null;

        void Add(GitPath path, MergePath file)
        {
            if (file.Working == null && file.Conflict == null) return;
            if (paths.TryAdd(path, file)) return;
            var existing = paths[path];
            if (existing.Ours != null && file.Ours != null && existing.Ours != file.Ours ||
                existing.Theirs != null && file.Theirs != null && existing.Theirs != file.Theirs)
                throw new NotSupportedException("Overlapping renames cannot be represented by three index stages.");
            var a = existing.Ours ?? file.Ours;
            var b = existing.Theirs ?? file.Theirs;
            paths[path] = new(null, a, b, a ?? b, GitConflictKind.Rename);
        }
    }

    private MergePath MergeFile(GitTreeEntry? basis, GitTreeEntry? ours, GitTreeEntry? theirs,
        Lazy<WorktreeAttributes> attributes, CancellationToken token)
    {
        MergePath Clean(GitTreeEntry? result) => new(basis, ours, theirs, result, null);
        MergePath Conflict(GitConflictKind kind) => new(basis, ours, theirs, ours ?? theirs, kind);
        if (ours == theirs || theirs == basis) return Clean(ours);
        if (ours == basis) return Clean(theirs);
        if (ours is not { } a || theirs is not { } b) return Conflict(GitConflictKind.ModifyDelete);
        static bool Regular(GitTreeEntry entry) => entry.Mode is GitFileMode.Regular or GitFileMode.Executable;
        if (!Regular(a) || !Regular(b) || basis.HasValue && !Regular(basis.Value))
            return Conflict(GitConflictKind.Type);
        if (a.Mode != b.Mode && basis == null) return Conflict(GitConflictKind.Type);
        var mode = a.Mode == basis?.Mode ? b.Mode : a.Mode;
        if (a.Id == b.Id || b.Id == basis?.Id) return Clean(a with { Mode = mode });
        if (a.Id == basis?.Id) return Clean(b with { Mode = mode });
        var driver = attributes.Value.MergeFor(WorktreePaths.Name(a.Path), token);
        if (driver == MergeDriver.Binary) return Conflict(GitConflictKind.Binary);
        byte[] original = ContentBytes(basis, token), left = ContentBytes(a, token), right = ContentBytes(b, token);
        if (TextLines.Binary(original) || TextLines.Binary(left) || TextLines.Binary(right))
            return Conflict(GitConflictKind.Binary);
        var merged = TextMerge.Combine(original, left, right, token, union: driver == MergeDriver.Union);
        var id = WriteObject(GitObjectKind.Blob, merged.Bytes, cancellationToken: token);
        return new(basis, a, b, new(a.Path, mode, id), merged.Conflict ? GitConflictKind.Content : null);
    }
}
