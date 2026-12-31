namespace VersionControl.Git;

/// <summary>Changes to one path relative to HEAD and the index. Untracked files have no
/// index entry. For a conflict, read the individual stages with GitStore.ReadIndex.</summary>
internal sealed record GitStatusEntry(GitPath Path, GitChange? Staged, GitChange? Unstaged, bool Untracked, bool Conflicted);

internal sealed partial class GitStore
{
    internal bool FullVerification => _layout.FullVerification;
    internal bool SyncIndex => _layout.MetadataFsync.Index;
    private string IndexPath => Path.Combine(GitDirectory, "index");

    /// <summary>Reads all index stages in Git path and stage order.</summary>
    public IReadOnlyList<GitIndexEntry> ReadIndex(CancellationToken cancellationToken = default)
    {
        if (IsBare) throw new InvalidOperationException("A working tree is required.");
        return WorktreeIndex.Read(IndexPath, Format, cancellationToken).Entries;
    }

    private GitIndexEntry[] ReadTrackedIndex(CancellationToken token, out Dictionary<GitTreeEntry, IndexStat>? stats)
    {
        stats = _layout.VerifyWorktreeContent ? null : new();
        return WorktreeIndex.Read(IndexPath, Format, token, stats: stats).Entries;
    }

    // Keep the encoding and valid stats from the same locked index snapshot.
    private IndexUpdate ReadIndexForUpdate(CancellationToken token, bool preserveStats = true)
    {
        Dictionary<GitTreeEntry, IndexStat>? stats = preserveStats ? new() : null;
        var (entries, version, original) = WorktreeIndex.Read(IndexPath, Format, token, stats: stats, retainEncoding: preserveStats);
        return new IndexUpdate(entries, Format, version ?? InitialIndexVersion(), stats, original);
    }

    private sealed class IndexUpdate(GitIndexEntry[] entries, GitObjectFormat format, int version,
        Dictionary<GitTreeEntry, IndexStat>? stats, WorktreeIndex.StatRefresh? original)
    {
        internal GitIndexEntry[] Entries => entries;

        internal void Write(Stream output, IReadOnlyList<GitIndexEntry> next, CancellationToken token)
        {
            // The writer matches path, mode and object ID. An attribute edit
            // can also change the on-disk representation of identical entries.
            static bool Attributes(GitIndexEntry e) => WorktreeAttributes.IsAttributes(e.Path);
            bool invalidate = stats is { Count: > 0 } &&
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

    /// <summary>Compares HEAD, the index and tracked files. Optionally lists nonignored untracked files.
    /// Unstaged IDs describe canonical file bytes and may be absent from the object store.</summary>
    /// <remarks>Normalization can hide line-ending edits that still block checkout or merge.</remarks>
    public IReadOnlyList<GitStatusEntry> Status(bool includeUntracked = true, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var repo = WorkingCopy(false, null);
        var paths = new WorktreePaths(repo);
        var entries = repo.ReadTrackedIndex(cancellationToken, out var stats);
        var index = _validatedIndex?.Match(paths, entries)?.Files ??
            paths.Validate(entries.DistinctBy(e => e.Path).Select(e => e.File), cancellationToken);
        var conflicts = entries.Where(e => e.Stage != GitIndexStage.Resolved).Select(e => e.Path).ToHashSet();
        var files = new WorktreeReader(repo, paths, index, cancellationToken, stats);
        var changes = new Dictionary<GitPath, GitStatusEntry>();
        foreach (var staged in repo.StagedChanges(entries, repo.RequireHead(cancellationToken), cancellationToken))
            changes.Add(staged.Path, new(staged.Path, staged, null, false, false));
        foreach (var path in conflicts)
            changes[path] = new(path, null, null, false, true);
        foreach (var change in files.Changes(conflicts))
            changes[change.Path] = new(change.Path, changes.GetValueOrDefault(change.Path)?.Staged, change, false, false);
        if (includeUntracked)
            foreach (var path in repo.Untracked(paths, index, false, cancellationToken))
                changes[path] = new(path, changes.GetValueOrDefault(path)?.Staged, null, true, false);
        return changes.Values.OrderBy(e => e.Path).ToArray();
    }

    /// <summary>Compares HEAD to resolved index entries without reading working files.</summary>
    public IReadOnlyList<GitChange> CompareStaged(CancellationToken cancellationToken = default) =>
        StagedChanges(ReadIndex(cancellationToken), RequireHead(cancellationToken), cancellationToken).ToArray();

    /// <summary>Compares resolved index entries to canonical working file bytes, excluding untracked files.</summary>
    /// <param name="ignoreCrAtEol">Ignore a CR immediately before LF in text, subject to the text size limit.
    /// A missing final newline remains significant.</param>
    /// <param name="cancellationToken">Cancels the comparison.</param>
    public IReadOnlyList<GitChange> CompareUnstaged(bool ignoreCrAtEol = false, CancellationToken cancellationToken = default) =>
        ignoreCrAtEol ? UnstagedContent(true, cancellationToken).Select(f => f.Change).ToArray() :
            ResolvedWorktree(cancellationToken).Changes().ToArray();

    private WorktreeReader ResolvedWorktree(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var repo = WorkingCopy(false, null);
        var paths = new WorktreePaths(repo);
        var (index, stats) = ReadForScan(paths,
            resolvedOnly: true, useStats: !repo._layout.VerifyWorktreeContent, token);
        return new WorktreeReader(repo, paths, index, token, stats);
    }

    // Verify every index read, even when Git rewrites a file without
    // changing its length or timestamp. Cache only a fully resolved index.
    private (Dictionary<string, GitTreeEntry> Files, Dictionary<GitTreeEntry, IndexStat>? Stats) ReadForScan(
        WorktreePaths paths, bool resolvedOnly, bool useStats, CancellationToken token)
    {
        var (data, time) = WorktreeIndex.ReadVerified(IndexPath, Format, token);
        if (data == null) return (new(paths.Comparer), null);
        var checksum = new ObjectId(data.AsSpan(^Format.ByteLength()));
        var cached = _validatedIndex;
        if (cached?.Checksum == checksum && cached.Files.Comparer == paths.Comparer &&
            (!useStats || cached.Stats != null && cached.Stats.Values.All(s => s.Modified < time)))
            return (cached.Files, useStats ? cached.Stats : null);

        Dictionary<GitTreeEntry, IndexStat>? stats = useStats ? new() : null;
        var entries = WorktreeIndex.Decode(data, Format, token, null, stats, false, time).Entries;
        bool conflicts = entries.Any(e => e.Stage != GitIndexStage.Resolved);
        var selected = !conflicts ? entries : resolvedOnly
            ? entries.Where(e => e.Stage == GitIndexStage.Resolved) : entries.DistinctBy(e => e.Path);
        var snapshot = cached?.Match(paths, entries) ?? new IndexSnapshot(
            paths.Validate(selected.Select(e => e.File), token), null);
        if (!_layout.FullVerification && !conflicts)
            _validatedIndex = snapshot.Retain(checksum, stats);
        return (snapshot.Files, stats);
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

    private IEnumerable<GitPath> Untracked(WorktreePaths paths, Dictionary<string, GitTreeEntry> tracked,
        bool force, CancellationToken token, string? exact = null)
    {
        var scan = new UntrackedScan(this, paths, tracked,
            new() { Directories = true, IncludeIgnored = force }, scanReplacements: true);
        return scan.Entries(token, exact).Where(item => item.Kind != DiskKind.Directory).Select(item => item.Path);
    }

    /// <summary>Stages one exact file or the files under a directory. Force includes ignored files.</summary>
    public void Stage(GitPath path, bool force = false, CancellationToken cancellationToken = default) =>
        StageSelected(WorktreePaths.Name(path), null, force, cancellationToken);

    /// <summary>Stages these files, in one write of the index: their additions, modifications and deletions. No other
    /// file is read. Ignore rules are not applied: the caller has chosen the paths.</summary>
    public void Stage(IReadOnlyCollection<GitPath> files, CancellationToken cancellationToken = default)
    {
        if (files.Count > 0) StageSelected(null, null, false, cancellationToken, files);
    }

    /// <summary>Stages paths matching a slash-separated wildcard pattern. A basename matches at any depth.</summary>
    public void StagePattern(string pattern, bool force = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        StageSelected(null, pattern, force, cancellationToken);
    }

    /// <summary>Stages additions, modifications and deletions. Force includes ignored files.</summary>
    public void StageAll(bool force = false, CancellationToken cancellationToken = default) =>
        StageSelected(null, null, force, cancellationToken);

    private void StageSelected(string? exact, string? pattern, bool force, CancellationToken token,
        IReadOnlyCollection<GitPath>? only = null)
    {
        token.ThrowIfCancellationRequested();
        var repo = WorkingCopy(false, null);
        using var index = new GitLockFile(IndexPath);
        var update = repo.ReadIndexForUpdate(token);
        var selected = repo.StageFiles(update.Entries, exact, pattern, force, false, token, only);
        update.Write(index.Content, selected, token);
        token.ThrowIfCancellationRequested();
        index.Prepare(repo.SyncIndex);
        index.Commit(overwrite: true);
    }

    private GitIndexEntry[] StageFiles(IReadOnlyList<GitIndexEntry> entries, string? exact,
        string? pattern, bool force, bool trackedOnly, CancellationToken token, IReadOnlyCollection<GitPath>? only = null)
    {
        var paths = new WorktreePaths(this);
        var glob = pattern == null ? null : new WorktreePattern(pattern, paths.IgnoreCase);
        var tracked = paths.Validate(entries.DistinctBy(e => e.Path).Select(e => e.File), token);
        var reader = new WorktreeReader(this, paths, tracked, token);
        var names = new HashSet<string>(paths.Comparer);
        if (only != null)
        {
            foreach (var path in only)
                if (!names.Add(WorktreePaths.Name(path))) throw new InvalidDataException("Colliding working files.");
        }
        else foreach (string name in tracked.Keys)
            if (Matches(name)) names.Add(name);
        if (!trackedOnly && only == null)
            foreach (var path in Untracked(paths, tracked, force, token, exact))
            {
                string name = WorktreePaths.Name(path);
                if (Matches(name) && !names.Add(name)) throw new InvalidDataException("Colliding working files.");
            }
        if (names.Count == 0 && (exact != null || pattern != null))
            throw new FileNotFoundException("No eligible path matched the staging request.");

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

        bool Matches(string name)
        {
            token.ThrowIfCancellationRequested();
            if (exact == null) return glob?.Matches(name, false, token) ?? true;
            return paths.Comparer.Equals(name, exact) || name.Length > exact.Length && name[exact.Length] == '/' &&
                paths.Comparer.Equals(name[..exact.Length], exact);
        }
    }
}
