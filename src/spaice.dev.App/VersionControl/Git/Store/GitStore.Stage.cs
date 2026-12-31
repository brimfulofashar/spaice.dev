namespace VersionControl.Git;

/// <summary>Changes to one path relative to HEAD and the index. Untracked files have no
/// index entry. For a conflict, read the individual stages with GitStore.ReadIndex.</summary>
internal sealed record GitStatusEntry(GitPath Path, GitChange? Staged, GitChange? Unstaged, bool Untracked, bool Conflicted);

internal sealed partial class GitStore
{
    internal bool SyncIndex => _layout.MetadataFsync.Index;
    private string IndexPath => Path.Combine(GitDirectory, "index");

    /// <summary>Reads all index stages in Git path and stage order.</summary>
    public IReadOnlyList<GitIndexEntry> ReadIndex(CancellationToken cancellationToken = default)
    {
        if (IsBare) throw new InvalidOperationException("A working tree is required.");
        return WorktreeIndex.Read(IndexPath, Format, cancellationToken).Entries;
    }

    /// <summary>What the user ignores in all repositories, in a file of their own, or null.</summary>
    internal string? UserIgnores => _layout.User.Ignores;

    // Keep the encoding and valid stats from the same locked index snapshot.
    private IndexUpdate ReadIndexForUpdate(CancellationToken token)
    {
        var stats = new Dictionary<GitTreeEntry, IndexStat>();
        var (entries, version, original) = WorktreeIndex.Read(IndexPath, Format, token, stats, retainEncoding: true);
        return new IndexUpdate(entries, Format, version ?? InitialIndexVersion(), stats, original);
    }

    private sealed class IndexUpdate(GitIndexEntry[] entries, GitObjectFormat format, int version,
        Dictionary<GitTreeEntry, IndexStat> stats, WorktreeIndex.StatRefresh? original)
    {
        internal GitIndexEntry[] Entries => entries;

        internal void Write(Stream output, IReadOnlyList<GitIndexEntry> next, CancellationToken token)
        {
            // The writer matches path, mode and object ID. An attribute edit
            // can also change the on-disk representation of identical entries.
            static bool Attributes(GitIndexEntry e) => WorktreeAttributes.IsAttributes(e.Path);
            bool invalidate = stats.Count > 0 &&
                !entries.Where(Attributes).SequenceEqual(next.Where(Attributes));
            WorktreeIndex.Write(output, format, next, token, version, invalidate ? null : stats, original);
        }
    }

    internal int InitialIndexVersion()
    {
        var setting = Configuration.LastOrDefault(e => e is { Section: "index", Subsection: null, Name: "version" });
        if (setting == null) return 2;
        if (int.TryParse(setting.Value, System.Globalization.CultureInfo.InvariantCulture, out int version) &&
            version is >= 2 and <= 4) return version;
        throw new NotSupportedException("Expected index.version between 2 and 4.");
    }

    /// <summary>Compares HEAD, the index and tracked files, and lists nonignored untracked files.
    /// Unstaged IDs describe canonical file bytes and may be absent from the object store.</summary>
    /// <remarks>Normalization can hide line-ending edits that still block checkout or merge.</remarks>
    public IReadOnlyList<GitStatusEntry> Status(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var repo = WorkingCopy();
        var paths = new WorktreePaths(repo);
        var stats = new Dictionary<GitTreeEntry, IndexStat>();
        var entries = WorktreeIndex.Read(IndexPath, Format, cancellationToken, stats).Entries;
        var index = paths.Validate(entries.DistinctBy(e => e.Path).Select(e => e.File), cancellationToken);
        var conflicts = entries.Where(e => e.Stage != GitIndexStage.Resolved).Select(e => e.Path).ToHashSet();
        var files = new WorktreeReader(repo, paths, index, cancellationToken, stats);
        var changes = new Dictionary<GitPath, GitStatusEntry>();
        foreach (var staged in repo.StagedChanges(entries, repo.RequireHead(cancellationToken), cancellationToken))
            changes.Add(staged.Path, new(staged.Path, staged, null, false, false));
        foreach (var path in conflicts)
            changes[path] = new(path, null, null, false, true);
        foreach (var change in files.Changes(conflicts))
            changes[change.Path] = new(change.Path, changes.GetValueOrDefault(change.Path)?.Staged, change, false, false);
        foreach (var path in new UntrackedScan(repo, paths, index, cancellationToken).Files())
            changes[path] = new(path, changes.GetValueOrDefault(path)?.Staged, null, true, false);
        return changes.Values.OrderBy(e => e.Path).ToArray();
    }

    private IEnumerable<GitChange> StagedChanges(IReadOnlyList<GitIndexEntry> index, GitReference head,
        CancellationToken token)
    {
        IEnumerable<GitTreeEntry> files = head.Id is { } id ? EnumerateFiles(id, token) : [];
        using var tree = files.GetEnumerator();
        bool more = tree.MoveNext();
        int i = 0;
        while (more || i < index.Count)
        {
            token.ThrowIfCancellationRequested();
            int order = !more ? 1 : i == index.Count ? -1 : tree.Current.Path.CompareTo(index[i].Path);
            GitTreeEntry? before = order <= 0 ? tree.Current : null;
            GitIndexEntry? entry = order >= 0 ? index[i++] : null;
            if (order <= 0) more = tree.MoveNext();
            if (entry is { Stage: not GitIndexStage.Resolved } || before == entry?.File) continue;
            yield return new(before, entry?.File);
        }
    }

    /// <summary>Stages these files, in one write of the index: their additions, modifications and deletions. No other
    /// file is read. Ignore rules are not applied: the caller has chosen the paths.</summary>
    public void Stage(IReadOnlyCollection<GitPath> files, CancellationToken cancellationToken = default)
    {
        if (files.Count > 0) StageSelected(files, cancellationToken);
    }

    /// <summary>Stages additions, modifications and deletions, without ignored files.</summary>
    public void StageAll(CancellationToken cancellationToken = default) => StageSelected(null, cancellationToken);

    private void StageSelected(IReadOnlyCollection<GitPath>? only, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var repo = WorkingCopy();
        using var index = new GitLockFile(IndexPath);
        var update = repo.ReadIndexForUpdate(token);
        var selected = repo.StageFiles(update.Entries, only, token);
        update.Write(index.Content, selected, token);
        token.ThrowIfCancellationRequested();
        index.Prepare(repo.SyncIndex);
        index.Commit(overwrite: true);
    }

    private GitIndexEntry[] StageFiles(IReadOnlyList<GitIndexEntry> entries, IReadOnlyCollection<GitPath>? only, CancellationToken token)
    {
        var paths = new WorktreePaths(this);
        var tracked = paths.Validate(entries.DistinctBy(e => e.Path).Select(e => e.File), token);
        var reader = new WorktreeReader(this, paths, tracked, token);
        var names = new HashSet<string>(only == null ? tracked.Keys : [], paths.Comparer);
        foreach (var path in only ?? new UntrackedScan(this, paths, tracked, token).Files())
            if (!names.Add(WorktreePaths.Name(path))) throw new InvalidDataException("Colliding working files.");

        // A tracked path keeps its position even when resolving multiple stages.
        // Deletions and content edits cannot introduce path collisions.
        var result = new List<GitIndexEntry>(entries.Count);
        bool newLink = false;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            string name = entry.Path.ToString();
            if (!names.Remove(name))
            {
                result.Add(entry);
                continue;
            }
            if (reader.Read(name, entry.File, write: true) is { } file)
            {
                result.Add(new(file));
                newLink |= file.Mode == GitFileMode.SymbolicLink && entry.File.Mode != file.Mode;
            }
            while (i + 1 < entries.Count && entries[i + 1].Path == entry.Path) i++;
        }
        foreach (string name in names)
            if (reader.Read(name, null, write: true) is { } file) result.Add(new(file));
        if (newLink || names.Count != 0)
            paths.Validate(result.DistinctBy(e => e.Path).Select(e => e.File), token);
        return names.Count == 0 ? result.ToArray() : result.OrderBy(e => e.Path).ThenBy(e => e.Stage).ToArray();
    }
}
