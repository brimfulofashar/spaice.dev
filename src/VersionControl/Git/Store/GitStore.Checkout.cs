namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Switches to a local branch or detaches at a revision. Carries compatible
    /// staged and unstaged changes. Rejects untracked collisions before applying the plan.</summary>
    /// <remarks>Checks expected working bytes before replacement or removal, including
    /// line endings that normalize away in <see cref="Status"/>.</remarks>
    public ObjectId Checkout(string revision, GitIdentity committer, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(revision);
        return ChangeWorktree(revision, null, committer, null, cancellationToken);
    }

    /// <summary>Checks out an exact commit and detaches HEAD without resolving any reference name.
    /// Carries compatible staged and unstaged changes as in <see cref="Checkout"/>.</summary>
    /// <remarks>Set core.fsync to index,reference for explicit disk flushes of the index and file refs.</remarks>
    public ObjectId CheckoutDetached(ObjectId commit, GitIdentity committer, CancellationToken cancellationToken = default)
    {
        CheckFormat(commit);
        return ChangeWorktree(null, commit, committer, null, cancellationToken);
    }

    /// <summary>Resets the current branch or detached HEAD, index and tracked files to an exact commit.
    /// Matching tracked files remain in place. Requires the effective origin URL in a clone.
    /// Untracked collisions must be cleaned separately.</summary>
    /// <remarks>Checks tracked bytes even when timestamps match. Set core.fsync to
    /// index,reference for explicit disk flushes of the index and file refs.</remarks>
    public void HardReset(ObjectId target, GitIdentity committer, string? expectedOrigin = null,
        CancellationToken cancellationToken = default)
    {
        CheckFormat(target);
        ChangeWorktree(null, target, committer, expectedOrigin, cancellationToken, hardReset: true);
    }

    /// <summary>Moves the current branch or detached HEAD, keeping the index and working files.</summary>
    public void SoftReset(ObjectId target, GitIdentity committer, CancellationToken cancellationToken = default) =>
        ResetHead(target, committer, false, cancellationToken);

    /// <summary>Moves the current branch or detached HEAD and resets the index, keeping working files.</summary>
    public void MixedReset(ObjectId target, GitIdentity committer, CancellationToken cancellationToken = default) =>
        ResetHead(target, committer, true, cancellationToken);

    private void ResetHead(ObjectId target, GitIdentity committer, bool mixed, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(committer);
        token.ThrowIfCancellationRequested();
        CheckFormat(target);
        using var transaction = new MetadataTransaction();
        transaction.Reserve(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy(false, null);
        transaction.Reserve(IndexPath);
        repo.CheckNoIntegration();
        var head = repo.RequireHead(token);
        if (mixed)
        {
            var index = repo.ReadIndexForUpdate(token);
            var files = repo.EnumerateFiles(target, token).Select(e => new GitIndexEntry(e)).ToArray();
            new WorktreePaths(repo).Validate(files.Select(e => e.File), token);
            transaction.Stage(IndexPath, s => index.Write(s, files, token), token, repo.SyncIndex);
        }
        else if (repo.ReadIndex(token).Any(e => e.Stage != GitIndexStage.Resolved))
            throw new InvalidOperationException("Resolve conflicts before a soft reset.");
        var updates = HeadUpdates(head, target);
        repo.SaveOriginalHead(transaction, updates, head, token);
        repo._refs.StageUpdates(transaction, repo, updates, committer,
            $"reset: moving to {target}", token, allowRootRefs: true);
        transaction.Publish(token);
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

    private volatile IndexSnapshot? _validatedIndex;

    internal ObjectId ChangeWorktree(string? revision, ObjectId? commit, GitIdentity committer, string? expectedOrigin,
        CancellationToken token, Action<string>? beforeWrite = null, bool hardReset = false)
    {
        ArgumentNullException.ThrowIfNull(committer);
        token.ThrowIfCancellationRequested();
        using var configLock = new GitLockFile(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy(hardReset, expectedOrigin);
        var paths = new WorktreePaths(repo);
        using var transaction = new MetadataTransaction();
        var indexPath = Path.Combine(GitDirectory, "index");
        transaction.Reserve(indexPath);
        repo.CheckNoIntegration();
        var stats = _layout.VerifyWorktreeContent ? null : new Dictionary<GitTreeEntry, IndexStat>();
        var (entries, existingVersion, refresh) = WorktreeIndex.Read(indexPath, Format, token, stats: stats,
            retainEncoding: stats != null);
        int version = existingVersion ?? repo.InitialIndexVersion();
        var head = repo.RequireHead(token);
        var updates = HeadUpdates(head, hardReset ? commit : null);
        ObjectId target;

        if (commit is { } exact)
        {
            target = exact;
            if (hardReset) repo.SaveOriginalHead(transaction, updates, head, token);
            else updates.Add(new("HEAD", head.Value, new(target)));
        }
        else
        {
            const string heads = "refs/heads/";
            string name = revision!.StartsWith("refs/", StringComparison.Ordinal) ? revision : heads + revision;
            if (revision is "HEAD" or "@") name = head.SymbolicTarget ?? "";
            if (name.StartsWith(heads, StringComparison.Ordinal) && RefName.IsValid(name) &&
                repo.FindReference(name) is { Id: { } branch } found)
            {
                if (found.SymbolicTarget != null) throw new NotSupportedException("Indirect branches are unsupported.");
                target = branch;
                if (name != head.SymbolicTarget)
                {
                    repo.CheckOtherWorktrees(name, token);
                    updates.Add(new(name, found.Value, found.Value));
                }
                else if (head.Id != branch) throw new GitReferenceConflictException(name);
                updates.Add(new("HEAD", head.Value, new(name)));
            }
            else
            {
                target = repo.ResolveCommit(revision, token);
                updates.Add(new("HEAD", head.Value, new(target)));
            }
        }

        using var plan = new WorktreeChanges(repo, paths, token, stats);
        var next = plan.Prepare(head.Id, target, entries, hardReset, _validatedIndex);
        ObjectId checksum = default;
        repo._refs.StageUpdates(transaction, repo, updates, committer,
            hardReset ? $"reset: moving to {target}" : $"checkout: moving to {revision ?? target.ToString()}", token, allowRootRefs: true);
        var changed = new List<GitPath>();
        try
        {
            plan.Apply(changed, beforeWrite);
            // Record the actual timestamps of files written in place.
            if (next == entries && refresh != null)
                checksum = refresh.Stage(transaction, indexPath, token, repo.SyncIndex);
            else
                transaction.Stage(indexPath, stream =>
                    checksum = WorktreeIndex.Write(stream, Format, next, token, version, stats, refresh), token, repo.SyncIndex);
            transaction.Publish(token);
            // The dictionaries are read-only after publication. Bound retained
            // stat storage even when the new tree deleted most of the index.
            _validatedIndex = _layout.FullVerification ? null : plan.ValidatedIndex?.Retain(checksum, stats);
            return target;
        }
        catch (Exception error) when (changed.Count > 0) { throw new GitWorktreeException(changed, error); }
    }

    private void CheckOtherWorktrees(string branch, CancellationToken token)
    {
        if (OtherWorktreeBranches(token).Contains(branch))
            throw new InvalidOperationException("The selected branch is checked out in another working tree.");
    }

    private HashSet<string> CheckedOutBranches(CancellationToken token)
    {
        var branches = OtherWorktreeBranches(token).ToHashSet(StringComparer.Ordinal);
        if (!IsBare && RequireHead(token).SymbolicTarget is { } current) branches.Add(current);
        return branches;
    }

    // StageUpdates holds the branch locks (or reftable writer lock) until
    // publication. A checkout can have completed since transfer planning.
    private bool UpdatesCheckedOutBranch(IEnumerable<GitReferenceUpdate> changes, CancellationToken token)
    {
        HashSet<string>? active = null;
        return changes.Any(c => c.Name.StartsWith(HeadsPrefix, StringComparison.Ordinal) &&
            (active ??= CheckedOutBranches(token)).Contains(c.Name));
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
