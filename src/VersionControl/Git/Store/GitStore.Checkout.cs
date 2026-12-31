namespace VersionControl.Git;

/// <summary>A worktree write failed after modifying one or more paths. Inspect the worktree before retrying.</summary>
internal sealed class GitWorktreeException : IOException
{
    internal GitWorktreeException(List<GitPath> changed, Exception cause)
        : base("The working tree was partially updated. Inspect changed paths before retrying.", cause) =>
        ChangedPaths = changed.AsReadOnly();

    /// <summary>Paths modified in operation order. The last write may be incomplete.</summary>
    public IReadOnlyList<GitPath> ChangedPaths { get; }
}

internal sealed partial class GitStore
{
    /// <summary>This repository with the settings it has now. Shares verified trees and pack indexes, but opens packs again
    /// and checks what their indexes say of them.</summary>
    private GitStore WorkingCopy() => IsBare ? throw new InvalidOperationException("A working tree is required.")
        : new GitStore(_layout.PreviewConfig(Path.Combine(CommonDirectory, "config")), reuse: this);

    /// <summary>Moves the current branch or detached HEAD and resets the index, keeping working files.</summary>
    public void MixedReset(ObjectId target, GitIdentity committer, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(committer);
        token.ThrowIfCancellationRequested();
        CheckFormat(target);
        using var transaction = new MetadataTransaction();
        transaction.Reserve(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy();
        transaction.Reserve(IndexPath);
        repo.CheckNoIntegration();
        var head = repo.RequireHead(token);
        var index = repo.ReadIndexForUpdate(token);
        var files = repo.EnumerateFiles(target, token).Select(e => new GitIndexEntry(e)).ToArray();
        new WorktreePaths(repo).Validate(files.Select(e => e.File), token);
        transaction.Stage(IndexPath, s => index.Write(s, files, token), token, repo.SyncIndex);
        var updates = HeadUpdates(head, target);
        repo.SaveOriginalHead(transaction, updates, head, token);
        repo._refs.StageUpdates(transaction, repo, updates, committer,
            $"reset: moving to {target}", token, allowRootRefs: true);
        transaction.Publish(token);
    }

    /// <summary>Puts a tracked working file back to what the index holds.</summary>
    public void Restore(GitPath path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string name = WorktreePaths.Name(path);
        using var configLock = new GitLockFile(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy();
        var paths = new WorktreePaths(repo);
        using var index = new GitLockFile(IndexPath);
        var files = paths.Validate(repo.ReadIndex(token).Where(e => e.Stage == GitIndexStage.Resolved).Select(e => e.File), token);
        if (!files.TryGetValue(name, out var file) || file.Path != path)
            throw new InvalidOperationException("Restore requires a resolved index entry.");
        if (file.Mode == GitFileMode.GitLink || paths.Inspect(name) == DiskKind.Directory)
            throw new GitWorktreeConflictException(name);
        repo.Rewrite(paths, files, [name], token);
    }

    /// <summary>Writes these files as the index has them, whatever they hold now.</summary>
    internal void Rewrite(WorktreePaths paths, Dictionary<string, GitTreeEntry> index, IReadOnlyList<string> names, CancellationToken token)
    {
        using var plan = new WorktreeChanges(this, paths, token);
        plan.PrepareFiles(index, index, hard: true, only: names);
        var changed = new List<GitPath>();
        try { plan.Apply(changed); }
        catch (Exception error) when (changed.Count > 0) { throw new GitWorktreeException(changed, error); }
    }

    private void SaveOriginalHead(MetadataTransaction transaction, List<GitReferenceUpdate> updates, GitReference head,
        CancellationToken token)
    {
        if (ReferenceStorage == GitReferenceStorage.Reftable)
        {
            updates.Add(new("ORIG_HEAD", _refs.Root("ORIG_HEAD")?.Value, head.Id is { } original ? new(original) : null));
            return;
        }
        string path = Path.Combine(GitDirectory, "ORIG_HEAD");
        transaction.Reserve(path);
        transaction.Stage(path, head.Id is { } id ? s => s.Write(WorktreePaths.Utf8.GetBytes($"{id}\n")) : null, token, _layout.MetadataFsync.References);
    }

    private static List<GitReferenceUpdate> HeadUpdates(GitReference head, ObjectId? target)
    {
        var updates = new List<GitReferenceUpdate>();
        if (head.SymbolicTarget is { } branch)
        {
            if (!branch.StartsWith("refs/heads/", StringComparison.Ordinal))
                throw new NotSupportedException("HEAD must point to a local branch.");
            GitReferenceValue? expected = head.Id is { } id ? new(id) : null;
            updates.Add(new(branch, expected, target.HasValue ? new(target.Value) : expected));
        }
        if (target.HasValue)
            updates.Add(new("HEAD", head.Value, head.SymbolicTarget == null ? new(target.Value) : head.Value));
        return updates;
    }

    private void CheckOtherWorktrees(string branch, CancellationToken token)
    {
        if (OtherWorktreeBranches(token).Contains(branch))
            throw new InvalidOperationException("The selected branch is checked out in another working tree.");
    }

    private IEnumerable<string> OtherWorktreeBranches(CancellationToken token)
    {
        if (GitDirectory != CommonDirectory && Branch(CommonDirectory) is { } main) yield return main;
        string linked = Path.Combine(CommonDirectory, "worktrees");
        if (Directory.Exists(linked))
            foreach (string dir in Directory.EnumerateDirectories(linked))
                if (dir != GitDirectory && Branch(dir) is { } branch) yield return branch;

        string? Branch(string dir)
        {
            token.ThrowIfCancellationRequested();
            if (ReferenceStorage == GitReferenceStorage.Reftable)
                return new ReftableStack(dir, Format).References(token).GetValueOrDefault("HEAD")?.SymbolicTarget;
            string? head = MetadataFile.Read(Path.Combine(dir, "HEAD"), 8192);
            return head?.StartsWith("ref:", StringComparison.Ordinal) == true ? head[4..].Trim() : null;
        }
    }
}
