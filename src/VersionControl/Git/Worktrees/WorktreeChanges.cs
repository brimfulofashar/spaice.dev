namespace VersionControl.Git;

/// <summary>A staged change, local edit or untracked path blocks a worktree operation.</summary>
internal sealed class GitWorktreeConflictException : InvalidOperationException
{
    internal GitWorktreeConflictException(string name) : base($"A working tree or index change at '{name}' blocks the operation.") =>
        Path = new GitPath(name);

    /// <summary>The first conflicting path.</summary>
    public GitPath Path { get; }
}

// Inspect every affected path before touching the visible tree. Stage new
// paths privately and write regular replacements directly.
internal sealed class WorktreeChanges(GitStore repo, WorktreePaths paths, CancellationToken token,
    Dictionary<GitTreeEntry, IndexStat>? stats = null) : IDisposable
{
    private readonly string _stage = Path.Combine(repo.GitDirectory, "checkout-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, (DiskKind Kind, GitTreeEntry? Replacement)> _remove = new(paths.Comparer);
    private readonly HashSet<string> _prune = new(paths.Comparer);
    private sealed record Installation(string Name, string? Source, List<GitPath>? Children = null);
    private readonly List<Installation> _put = [];
    private readonly PackStore.Cursor _cursor = repo.OpenCursor();
    private WorktreeWriter? _writer;
    private bool _created;

    internal IndexSnapshot? ValidatedIndex { get; private set; }

    internal IReadOnlyList<GitIndexEntry> Prepare(ObjectId? current, ObjectId target, GitIndexEntry[] index, bool hard,
        IndexSnapshot? cached)
    {
        bool conflicted = index.Any(e => e.Stage != GitIndexStage.Resolved);
        if (conflicted && !hard)
            throw new InvalidOperationException("Resolve index conflicts before switching branches.");
        var files = conflicted ? index.DistinctBy(e => e.Path) : index;
        cached = cached?.Match(paths, index);
        var targetTree = repo.ReadCommit(target, token).TreeId;
        List<GitChange>? changed = hard ? null : [];
        IReadOnlyList<GitIndexEntry> result = index;
        if (changed != null) result = CheckoutIndex(current, target, index, changed);
        else if (cached?.Tree != targetTree)
        {
            bool matchesHead = current == target && cached is { Tree: null } &&
                repo.IndexMatchesTree(cached.Files.Values.ToArray(), targetTree, token);
            if (!matchesHead) result = ResetIndex(target, index);
        }
        var staged = cached?.Files ?? paths.Validate(files.Select(e => e.File), token);
        var next = staged;
        List<string>? only = null;
        if (changed != null && changed.All(c => c.Kind is GitChangeKind.Modified or GitChangeKind.ModeChanged))
        {
            // Neither the set of names nor the file types can change here.
            only = new(changed.Count);
            if (changed.Count > 0) next = new(staged, paths.Comparer);
            foreach (var change in changed)
            {
                token.ThrowIfCancellationRequested();
                string name = change.Path.ToString();
                only.Add(name);
                next[name] = change.After!.Value;
            }
        }
        else if (result != index) next = paths.Validate(result.Select(e => e.File), token);
        // A checkout can carry staged edits. Only propagate a known match
        // when the input index was exactly the tree we applied the diff to.
        bool matches = hard || cached?.Tree is { } tree && current is { } head &&
            repo.ReadCommit(head, token).TreeId == tree;
        ValidatedIndex = new(next, matches ? targetTree : null);

        PrepareFiles(staged, next, hard, only);
        return result;
    }

    private IReadOnlyList<GitIndexEntry> ResetIndex(ObjectId target, GitIndexEntry[] index)
    {
        // Keep the index until the first mismatch, including a conflict stage.
        using var tree = repo.EnumerateFiles(target, token).GetEnumerator();
        int i = 0;
        while (tree.MoveNext())
        {
            if (i == index.Length || index[i] != new GitIndexEntry(tree.Current))
            {
                var result = new List<GitIndexEntry>(index.Length);
                result.AddRange(index.AsSpan(0, i));
                do result.Add(new(tree.Current)); while (tree.MoveNext());
                return result;
            }
            i++;
        }
        return i == index.Length ? index : index[..i];
    }

    private IReadOnlyList<GitIndexEntry> CheckoutIndex(ObjectId? current, ObjectId target, GitIndexEntry[] index,
        List<GitChange> changed)
    {
        // Both inputs are in Git byte order. Carry staged edits outside
        // the diff, including edits in subtrees with identical tree IDs.
        List<GitIndexEntry>? result = null;
        int i = 0;
        foreach (var change in repo.Compare(current, target, cancellationToken: token))
        {
            changed.Add(change);
            result ??= new(index.Length);
            int start = i;
            while (i < index.Length && index[i].Path.CompareTo(change.Path) < 0) i++;
            result.AddRange(index.AsSpan(start, i - start));
            GitTreeEntry? existing = i < index.Length && index[i].Path == change.Path ? index[i++].File : null;
            if (existing != change.Before && existing != change.After)
                throw new GitWorktreeConflictException(WorktreePaths.Name(change.Path));
            if (change.After is { } incoming) result.Add(new(incoming));
        }
        if (result == null) return index;
        result.AddRange(index.AsSpan(i));
        return result;
    }

    internal void PrepareFiles(Dictionary<string, GitTreeEntry> staged,
        Dictionary<string, GitTreeEntry> next, bool hard, IReadOnlyList<string>? only = null)
    {
        static IEnumerable<KeyValuePair<string, GitTreeEntry>> Entries(
            Dictionary<string, GitTreeEntry> files, IReadOnlyList<string>? names) =>
            names == null ? files : names.Select(name => new KeyValuePair<string, GitTreeEntry>(name, files[name]));

        var oldAttributes = hard ? null : new WorktreeAttributes(repo, paths, staged, token);
        var old = oldAttributes == null ? null : new WorktreeWriter(repo, paths, oldAttributes, _cursor);
        var attributes = new WorktreeAttributes(repo, paths, next, token);
        _writer = new WorktreeWriter(repo, paths, attributes, _cursor);
        if (stats is { Count: > 0 } && staged != next)
        {
            var edits = (only ?? staged.Keys.Concat(next.Keys)).Where(name =>
                paths.Comparer.Equals(Path.GetFileName(name), ".gitattributes") &&
                staged.GetValueOrDefault(name) != next.GetValueOrDefault(name)).Distinct(paths.Comparer).ToArray();
            if (edits.Length != 0)
                attributes.InvalidateStats(oldAttributes ?? new WorktreeAttributes(repo, paths, staged, token),
                    edits, stats, hard, token);
        }
        // A hard reset to the current index needs a second pass only over
        // files we couldn't confirm in place. Restore stays scoped to "only".
        bool scan = hard && only == null && !repo.FullVerification;
        List<string>? recheck = scan && staged == next ? [] : null;
        var keep = new HashSet<string>(paths.Comparer);
        string? checkedParent = null;
        foreach (var (name, entry) in Entries(staged, only))
        {
            token.ThrowIfCancellationRequested();
            var incoming = staged == next ? entry : next.GetValueOrDefault(name);
            if (!hard && incoming == entry) continue;
            if (scan && entry == incoming &&
                paths.MatchesIndex(name, entry, stats, attributes, ref checkedParent, token, exact: true))
            {
                if (recheck == null) keep.Add(name);
                continue;
            }
            recheck?.Add(name);
            var kind = Inspect(name, out _);
            if (kind == DiskKind.Missing) continue;
            if (kind == DiskKind.Directory)
            {
                if (entry.Mode != GitFileMode.GitLink) throw new GitWorktreeConflictException(name);
                if (incoming == default && !Directory.EnumerateFileSystemEntries(paths.Full(name)).Any()) _prune.Add(name);
                continue;
            }
            if (hard && incoming.Path == entry.Path && _writer.Matches(name, incoming, kind, token, stats))
            {
                keep.Add(name);
                continue;
            }
            if (old != null && !old.Matches(name, entry, kind, token))
                throw new GitWorktreeConflictException(name);
            // An in-place edit needs neither an empty-directory pass nor a
            // second walk of the same parents to install the staged file.
            if (kind == DiskKind.File && incoming.Path == entry.Path &&
                incoming.Mode is GitFileMode.Regular or GitFileMode.Executable)
            {
                _remove.Add(name, (kind, incoming));
                continue;
            }
            _remove.Add(name, (kind, null));
            for (int i = name.LastIndexOf('/'); i > 0; i = name.LastIndexOf('/', i - 1))
                if (!_prune.Add(name[..i])) break;
        }
        // An absent directory can be prepared and published as one unit.
        // Linked worktrees can have their staging area on a different volume.
        var directories = new Dictionary<string, Installation>(paths.Comparer);
        bool together = repo.GitDirectory == paths.Full(".git");
        foreach (var (name, entry) in Entries(next, recheck ?? only))
        {
            token.ThrowIfCancellationRequested();
            if (hard ? keep.Contains(name) : entry == staged.GetValueOrDefault(name)) continue;
            if (_remove.GetValueOrDefault(name).Replacement != null) continue;
            var kind = Inspect(name, out var missing);
            if (kind == DiskKind.Directory)
            {
                if (entry.Mode == GitFileMode.GitLink)
                {
                    _prune.Remove(name);
                    continue;
                }
                CheckDirectory(name, 0);
            }
            else if (kind != DiskKind.Missing && !_remove.ContainsKey(name))
                throw new GitWorktreeConflictException(name);

            string source;
            if (together && missing != null)
            {
                if (!directories.TryGetValue(missing, out var group))
                {
                    group = new(missing, StagePath(), []);
                    directories.Add(missing, group);
                    _put.Add(group);
                }
                var children = group.Children!;
                for (int i = name.IndexOf('/', missing.Length + 1); i > 0; i = name.IndexOf('/', i + 1))
                    if (directories.TryAdd(name[..i], group)) children.Add(new GitPath(name[..i]));
                source = Path.Combine(group.Source!, name[(missing.Length + 1)..]);
                Directory.CreateDirectory(Path.GetDirectoryName(source)!);
                children.Add(entry.Path);
            }
            else
            {
                if (entry.Mode == GitFileMode.GitLink)
                {
                    _put.Add(new(name, null));
                    continue;
                }
                source = StagePath();
                _put.Add(new(name, source));
            }
            Write(name, entry, source);
        }

        string StagePath()
        {
            if (!_created)
            {
                GitStore.EnsureDirectory(_stage);
                _created = true;
            }
            return Path.Combine(_stage, Path.GetRandomFileName());
        }
    }

    private void Write(string name, GitTreeEntry entry, string path, List<GitPath>? replacing = null)
    {
        _writer!.Create(name, entry, path, token, replacing);
        if (stats != null && entry.Mode is GitFileMode.Regular or GitFileMode.Executable)
            IndexStat.Record(stats, entry, IndexStat.FromFile(path));
    }

    private DiskKind Inspect(string name, out string? missing)
    {
        missing = null;
        for (int i = name.IndexOf('/'); i > 0; i = name.IndexOf('/', i + 1))
        {
            string parent = name[..i];
            var kind = paths.Kind(parent);
            if (kind == DiskKind.Missing) missing = parent;
            if (missing != null || _remove.ContainsKey(parent)) return DiskKind.Missing;
            if (kind != DiskKind.Directory || paths.Nested(parent)) throw new GitWorktreeConflictException(parent);
        }
        return paths.Kind(name);
    }

    private void CheckDirectory(string name, int depth)
    {
        if (depth > 512 || paths.Nested(name)) throw new GitWorktreeConflictException(name);
        foreach (var entry in Directory.EnumerateFileSystemEntries(paths.Full(name)))
        {
            token.ThrowIfCancellationRequested();
            string child = name + "/" + Path.GetFileName(entry);
            if (_remove.ContainsKey(child)) continue;
            if (paths.Kind(child) != DiskKind.Directory) throw new GitWorktreeConflictException(child);
            CheckDirectory(child, depth + 1);
        }
        _prune.Add(name);
    }

    internal void Apply(List<GitPath> changed, Action<string>? before)
    {
        foreach (var (name, (kind, replacement)) in _remove)
        {
            token.ThrowIfCancellationRequested();
            before?.Invoke(name);
            if (replacement is { } entry) Write(name, entry, paths.Full(name), changed);
            else paths.RemoveTracked(name, kind, changed);
        }
        foreach (string name in _prune.OrderByDescending(n => n.Length))
        {
            token.ThrowIfCancellationRequested();
            paths.CheckParents(name);
            if (paths.Kind(name) == DiskKind.Directory && !Directory.EnumerateFileSystemEntries(paths.Full(name)).Any())
            {
                Directory.Delete(paths.Full(name));
                changed.Add(new GitPath(name));
            }
        }
        foreach (var (name, source, children) in _put)
        {
            token.ThrowIfCancellationRequested();
            before?.Invoke(name);
            for (int i = name.IndexOf('/'); i > 0; i = name.IndexOf('/', i + 1))
            {
                string parent = name[..i];
                if (paths.Kind(parent) == DiskKind.Missing)
                {
                    GitStore.EnsureDirectory(paths.Full(parent));
                    changed.Add(new GitPath(parent));
                }
                else if (paths.Kind(parent) != DiskKind.Directory || paths.Nested(parent))
                    throw new GitWorktreeConflictException(parent);
            }
            if (paths.Kind(name) != DiskKind.Missing) throw new GitWorktreeConflictException(name);
            if (source == null) GitStore.EnsureDirectory(paths.Full(name));
            else if (children != null) Directory.Move(source, paths.Full(name));
            else File.Move(source, paths.Full(name));
            changed.Add(new GitPath(name));
            if (children != null) changed.AddRange(children);
        }
    }

    public void Dispose()
    {
        _cursor.Dispose();
        if (_created) Directory.Delete(_stage, recursive: true);
    }
}
