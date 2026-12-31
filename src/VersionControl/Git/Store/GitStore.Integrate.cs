namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Merges an existing commit into a clean checkout.</summary>
    /// <returns>The conflicts. When there are any, HEAD stays unchanged, the index holds the stages, and MERGE_HEAD
    /// says which commit is being merged, as git leaves it.</returns>
    public IReadOnlyList<GitMergeConflict> Merge(ObjectId target, GitIdentity actor, ReadOnlyMemory<byte> message,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        token.ThrowIfCancellationRequested();
        using var files = new MetadataTransaction();
        files.Reserve(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy();
        files.Reserve(IndexPath);
        var paths = new WorktreePaths(repo);
        var head = repo.RequireHead(token);
        if (head.Id is not { } original) throw new InvalidOperationException("Integration requires an existing commit.");
        if (head.SymbolicTarget != null) repo.CheckOtherWorktrees(head.SymbolicTarget, token);
        var index = repo.ReadIndexForUpdate(token);
        var current = index.Entries;
        var staged = paths.Validate(current.DistinctBy(e => e.Path).Select(e => e.File), token);
        repo.CheckNoIntegration();
        foreach (var entry in current)
            if (entry.Stage != GitIndexStage.Resolved) throw new GitWorktreeConflictException(entry.Path.ToString());
        if (repo.StagedChanges(current, head, token).Concat(new WorktreeReader(repo, paths, staged, token).Changes()).FirstOrDefault() is { } dirty)
            throw new GitWorktreeConflictException(dirty.Path.ToString());
        if (repo.PlanMerge(original, target, actor, message, token) is not var (next, snapshot)) return [];

        using var changes = new WorktreeChanges(repo, paths, token);
        changes.PrepareFiles(staged, paths.Validate(snapshot.Files, token), hard: false);
        files.Stage(IndexPath, stream => index.Write(stream, snapshot.CreateIndex(), token), token, repo.SyncIndex);
        var updates = HeadUpdates(head, next);
        repo.SaveOriginalHead(files, updates, head, token);
        if (snapshot.Conflicts.Length > 0)
        {
            Leave(MergeTraces.Merging, HeaderEncoding.GetBytes(target + "\n"));
            Leave(MergeTraces.Message, message);
        }
        repo._refs.StageUpdates(files, repo, updates, actor, $"integrate: {next}", token, allowRootRefs: true);
        var changed = new List<GitPath>();
        try
        {
            changes.Apply(changed);
            files.Publish(token);
        }
        catch (Exception error) when (changed.Count > 0) { throw new GitWorktreeException(changed, error); }
        return snapshot.Conflicts;

        void Leave(string name, ReadOnlyMemory<byte> text)
        {
            string path = Path.Combine(GitDirectory, name);
            files.Reserve(path);
            files.Stage(path, s => s.Write(text.Span), token);
        }
    }

    private void CheckNoIntegration()
    {
        foreach (var name in MergeTraces.Heads)
            if (File.Exists(Path.Combine(GitDirectory, name)) || _refs.Root(name) != null)
                throw new InvalidOperationException("Continue or abort the integration in progress first.");
        if (new[] { "rebase-merge", "rebase-apply", "sequencer" }.Any(name => Directory.Exists(Path.Combine(GitDirectory, name))))
            throw new InvalidOperationException("Another Git operation is in progress.");
    }

    private enum TipRelation { UpToDate, FastForward, Diverged }

    // Explore both tips breadth first. A shallow boundary on one side
    // cannot invalidate a positive ancestry proof from the other side.
    private (TipRelation Relation, ObjectId? Fork) CompareTips(ObjectId current, ObjectId incoming,
        CancellationToken token)
    {
        if (current == incoming) return (TipRelation.UpToDate, null);
        bool linear = true;
        var shallow = _refs.ReadShallow(token);
        ObjectId? incomplete = null;
        HashSet<ObjectId> local = [current], remote = [incoming];
        var pending = new Queue<(ObjectId Id, bool Incoming)>();
        pending.Enqueue((incoming, true));
        pending.Enqueue((current, false));
        using var cursor = new PackStore.Cursor(_packs);
        while (pending.TryDequeue(out var item))
        {
            var commit = ReadCommit(item.Id, token, cursor);
            if (shallow.Contains(item.Id))
            {
                incomplete ??= item.Id;
                continue;
            }
            // Before either side branches there is a unique path from
            // each tip. Their first intersection dominates all older bases.
            if (commit.Parents.Count > 1) linear = false;
            foreach (var parent in commit.Parents)
            {
                if (parent == (item.Incoming ? current : incoming))
                    return (item.Incoming ? TipRelation.FastForward : TipRelation.UpToDate, null);
                if (linear && (item.Incoming ? local : remote).Contains(parent))
                    return (TipRelation.Diverged, parent);
                if ((item.Incoming ? remote : local).Add(parent)) pending.Enqueue((parent, item.Incoming));
            }
        }
        if (incomplete.HasValue) throw new ShallowHistoryException(incomplete.Value);
        return (TipRelation.Diverged, null);
    }

    /// <summary>Where HEAD goes, and the files it has then. Null when the commit is merged already.</summary>
    private (ObjectId Head, MergeSnapshot Snapshot)? PlanMerge(ObjectId current, ObjectId target, GitIdentity actor,
        ReadOnlyMemory<byte> message, CancellationToken token)
    {
        var (relation, fork) = CompareTips(current, target, token);
        if (relation == TipRelation.UpToDate) return null;
        CheckSigning("merge", "verifysignatures");
        if (relation == TipRelation.FastForward) return (target, new(EnumerateFiles(target, token).ToArray(), []));
        CheckSigning("commit");
        var snapshot = fork.HasValue ? CombineTrees(fork, current, target, token) : CombineHeads(current, target, actor, token);
        if (snapshot.Conflicts.Length != 0) return (current, snapshot);
        var tree = WriteVerifiedTree(snapshot.Files, token);
        return (WriteCommit(tree, [current, target], actor, actor, message.Span, token), snapshot);
    }
}
