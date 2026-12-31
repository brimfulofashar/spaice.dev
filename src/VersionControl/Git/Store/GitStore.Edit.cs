namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Restores a tracked working file from the index. With staged set, restores
    /// the index path and its descendants from HEAD and leaves working files alone.</summary>
    public void Restore(GitPath path, bool staged = false, string? expectedOrigin = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = WorktreePaths.Name(path);
        using var configLock = new GitLockFile(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy(!staged, expectedOrigin);
        var paths = new WorktreePaths(repo);
        using var index = new GitLockFile(IndexPath);
        var update = repo.ReadIndexForUpdate(cancellationToken, preserveStats: staged);
        var entries = update.Entries;
        if (staged)
        {
            var original = repo.HeadEntry(path, cancellationToken);
            byte[] prefix = [.. path.Bytes, (byte)'/'];
            var next = entries.Where(e => e.Path != path && !e.Path.Bytes.StartsWith(prefix)).ToList();
            if (original is { Mode: GitFileMode.Directory } directory)
            {
                foreach (var change in repo.WalkTrees(null, directory.Id, cancellationToken))
                {
                    var child = change.After!.Value;
                    GitPath.CheckLength(prefix.Length + child.Path.Bytes.Length);
                    next.Add(new(child with { Path = GitPath.FromPrefix(prefix, child.Path) }));
                }
            }
            else if (original is { } entry) next.Add(new(entry));
            else if (next.Count == entries.Length) throw new FileNotFoundException();
            repo.PrepareEditedIndex(index, paths, update, next, cancellationToken);
            index.Commit(overwrite: true);
            return;
        }

        var files = paths.Validate(entries.Where(e => e.Stage == GitIndexStage.Resolved).Select(e => e.File), cancellationToken);
        if (!files.TryGetValue(name, out var file) || file.Path != path)
            throw new InvalidOperationException("Restore requires a resolved index entry.");
        if (file.Mode == GitFileMode.GitLink || paths.Inspect(name) == DiskKind.Directory)
            throw new GitWorktreeConflictException(name);
        using var plan = new WorktreeChanges(repo, paths, cancellationToken);
        plan.PrepareFiles(files, files, hard: true, only: [name]);
        var changed = new List<GitPath>();
        try { plan.Apply(changed, null); }
        catch (Exception error) when (changed.Count > 0) { throw new GitWorktreeException(changed, error); }
    }

    /// <summary>Removes a resolved file from the index and, unless cached, the working tree.
    /// Refuses to discard local changes. Deletion in a clone requires its effective origin.</summary>
    public void Remove(GitPath path, bool cached = false, string? expectedOrigin = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = WorktreePaths.Name(path);
        using var configLock = new GitLockFile(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy(!cached, expectedOrigin);
        var paths = new WorktreePaths(repo);
        using var index = new GitLockFile(IndexPath);
        var update = repo.ReadIndexForUpdate(cancellationToken);
        var entries = update.Entries;
        var files = paths.Validate(entries.Where(e => e.Stage == GitIndexStage.Resolved).Select(e => e.File), cancellationToken);
        if (!files.TryGetValue(name, out var file) || file.Path != path)
            throw new InvalidOperationException("Remove requires a resolved index entry.");
        var kind = paths.Inspect(name);
        if (kind == DiskKind.Directory || file.Mode == GitFileMode.GitLink)
            throw new GitWorktreeConflictException(name);
        bool modified = repo.HeadEntry(path, cancellationToken) != file;
        if (modified && (!cached ||
            new WorktreeReader(repo, paths, files, cancellationToken).Read(name, file, write: false) != file))
            throw new GitWorktreeConflictException(name);

        bool delete = !cached && kind != DiskKind.Missing;
        if (delete)
        {
            // Normalization can hide line-ending edits. Require the exact checkout bytes.
            using var cursor = repo.OpenCursor();
            var attributes = new WorktreeAttributes(repo, paths, files, cancellationToken);
            var writer = new WorktreeWriter(repo, paths, attributes, cursor);
            if (!writer.Matches(name, file, kind, cancellationToken))
                throw new GitWorktreeConflictException(name);
        }
        repo.ReplaceIndexEntry(index, paths, update, path, null, cancellationToken);
        if (delete)
        {
            paths.CheckParents(name);
            if (paths.Kind(name) != kind) throw new GitWorktreeConflictException(name);
            paths.Delete(name, kind);
        }
        try { index.Commit(overwrite: true); }
        catch (Exception error) when (delete) { throw new GitWorktreeException([path], error); }
    }

    /// <summary>Moves a tracked file into an existing directory and stages its new name.
    /// Carries unstaged edits and refuses to overwrite an existing destination.</summary>
    public void Move(GitPath source, GitPath destination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string from = WorktreePaths.Name(source), to = WorktreePaths.Name(destination);
        var repo = WorkingCopy(false, null);
        var paths = new WorktreePaths(repo);
        using var index = new GitLockFile(IndexPath);
        var update = repo.ReadIndexForUpdate(cancellationToken);
        var entries = update.Entries;
        var files = paths.Validate(entries.DistinctBy(e => e.Path).Select(e => e.File), cancellationToken);
        paths.CheckParents(from);
        paths.CheckParents(to);
        if (!files.TryGetValue(from, out var file) || file.Path != source || file.Mode == GitFileMode.GitLink ||
            entries.Any(e => e.Path == source && e.Stage != GitIndexStage.Resolved) || paths.Kind(from) is DiskKind.Directory or DiskKind.Missing)
            throw new GitWorktreeConflictException(from);
        if (files.ContainsKey(to) || paths.Kind(to) != DiskKind.Missing) throw new GitWorktreeConflictException(to);
        repo.ReplaceIndexEntry(index, paths, update, source, file with { Path = destination }, cancellationToken);
        paths.CheckParents(from);
        paths.CheckParents(to);
        File.Move(paths.Full(from), paths.Full(to));
        try { index.Commit(overwrite: true); }
        catch (Exception error) { throw new GitWorktreeException([source, destination], error); }
    }

    private GitTreeEntry? HeadEntry(GitPath path, CancellationToken token)
    {
        var head = RequireHead(token);
        return head.Id is { } id ? FindEntry(id, path, token) : null;
    }

    private void ReplaceIndexEntry(GitLockFile index, WorktreePaths paths, IndexUpdate update,
        GitPath path, GitTreeEntry? replacement, CancellationToken token)
    {
        var next = update.Entries.Where(e => e.Path != path).ToList();
        if (replacement is { } file) next.Add(new(file));
        PrepareEditedIndex(index, paths, update, next, token);
    }

    private void PrepareEditedIndex(GitLockFile index, WorktreePaths paths, IndexUpdate update,
        List<GitIndexEntry> next, CancellationToken token)
    {
        paths.Validate(next.DistinctBy(e => e.Path).Select(e => e.File), token);
        update.Write(index.Content, next.OrderBy(e => e.Path).ThenBy(e => e.Stage).ToArray(), token);
        index.Prepare(SyncIndex);
        token.ThrowIfCancellationRequested();
    }
}
