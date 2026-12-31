namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Merges an existing commit into a clean checkout. On conflict, HEAD stays
    /// unchanged. Resolve and stage the paths before continuing, or abort the operation.</summary>
    public GitIntegrationResult Merge(ObjectId target, GitIdentity actor, GitMergeMode mode = GitMergeMode.AllowFastForward,
        ReadOnlyMemory<byte>? message = null, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        return Integrate(actor, (repo, head) => repo.PlanMerge(head, target, actor, mode, message, cancellationToken),
            false, null, cancellationToken);
    }

    /// <summary>Applies the changes introduced by a commit, keeping its author and message.
    /// For merge commits, mainline selects a one-based parent.</summary>
    public GitIntegrationResult CherryPick(ObjectId commit, GitIdentity actor, int? mainline = null,
        CancellationToken cancellationToken = default) =>
        Integrate(actor, (repo, head) => repo.PlanSingle(head, commit, actor, false, mainline, cancellationToken),
            false, null, cancellationToken);

    /// <summary>Applies the inverse of a commit as a new commit. A merge requires a one-based mainline parent.</summary>
    public GitIntegrationResult Revert(ObjectId commit, GitIdentity actor, int? mainline = null,
        CancellationToken cancellationToken = default) =>
        Integrate(actor, (repo, head) => repo.PlanSingle(head, commit, actor, true, mainline, cancellationToken),
            false, null, cancellationToken);

    /// <summary>Replays non-merge commits onto the selected commit in topological order.
    /// The branch advances only after the entire sequence succeeds.</summary>
    public GitIntegrationResult Rebase(ObjectId onto, GitIdentity actor, CancellationToken cancellationToken = default) =>
        Integrate(actor, (repo, head) => repo.PlanRebase(head, onto, actor, cancellationToken),
            false, null, cancellationToken);

    /// <summary>Continues a stopped merge, cherry-pick, revert or rebase with the resolved index.</summary>
    public GitIntegrationResult ContinueIntegration(GitIdentity actor, CancellationToken cancellationToken = default) =>
        Integrate(actor, null, false, null, cancellationToken);

    /// <summary>Discards tracked conflict resolution work and restores the original checkout.
    /// Requires the effective origin URL in a clone.</summary>
    public void AbortIntegration(string? expectedOrigin = null, CancellationToken cancellationToken = default) =>
        Integrate(null, null, true, expectedOrigin, cancellationToken);

    private sealed record Transition(GitIntegrationStatus Status, ObjectId Head, MergeSnapshot Snapshot,
        IntegrationState? Pending = null, byte[]? Message = null);

    private bool TableMarker(string name) => ReferenceStorage == GitReferenceStorage.Reftable && name != "MERGE_HEAD";

    internal string? ReadMarker(string name) => TableMarker(name) ? _refs.Root(name)?.Id?.ToString() :
        MetadataFile.Read(Path.Combine(GitDirectory, name))?.TrimEnd('\n');

    private void CheckNoIntegration()
    {
        foreach (var name in IntegrationState.Markers.Append(IntegrationState.FileName))
            if (File.Exists(Path.Combine(GitDirectory, name)) || _refs.Root(name) != null)
                throw new InvalidOperationException("Continue or abort the integration in progress first.");
        if (new[] { "rebase-merge", "rebase-apply", "sequencer" }.Any(name => Directory.Exists(Path.Combine(GitDirectory, name))))
            throw new InvalidOperationException("Another Git operation is in progress.");
    }

    private GitIntegrationResult Integrate(GitIdentity? actor, Func<GitStore, GitReference, Transition?>? start,
        bool abort, string? expectedOrigin, CancellationToken token)
    {
        if (!abort) ArgumentNullException.ThrowIfNull(actor);
        token.ThrowIfCancellationRequested();
        using var files = new MetadataTransaction();
        files.Reserve(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy(abort, expectedOrigin);
        files.Reserve(IndexPath);
        var paths = new WorktreePaths(repo);
        var head = repo.RequireHead(token);
        if (head.Id is not { } original) throw new InvalidOperationException("Integration requires an existing commit.");
        if (head.SymbolicTarget != null) repo.CheckOtherWorktrees(head.SymbolicTarget, token);
        var index = repo.ReadIndexForUpdate(token, preserveStats: !abort);
        var current = index.Entries;
        var staged = paths.Validate(current.DistinctBy(e => e.Path).Select(e => e.File), token);
        string statePath = Path.Combine(GitDirectory, IntegrationState.FileName);
        string messagePath = Path.Combine(GitDirectory, IntegrationState.MessageFile);
        files.Reserve(statePath);
        IntegrationState? stopped = null;
        Transition? plan;
        if (start != null)
        {
            repo.CheckNoIntegration();
            foreach (var entry in current)
                if (entry.Stage != GitIndexStage.Resolved) throw new GitWorktreeConflictException(entry.Path.ToString());
            if (repo.StagedChanges(current, head, token).FirstOrDefault() is { } dirty)
                throw new GitWorktreeConflictException(dirty.Path.ToString());
            CheckUnstaged();
            plan = start(repo, head);
        }
        else
        {
            stopped = IntegrationState.Read(repo, head);
            if (abort) plan = new(GitIntegrationStatus.UpToDate, original, repo.Snapshot(original, token));
            else
            {
                if (current.Any(e => e.Stage != GitIndexStage.Resolved)) throw new InvalidOperationException("Unresolved index entries.");
                CheckUnstaged();
                files.Reserve(messagePath);
                using var input = File.OpenRead(messagePath);
                byte[] message = TextBytes(input, token);
                plan = repo.FinishStep(stopped, actor!, repo.IndexTree(current, token), message, token);
            }
        }
        if (plan == null) return new(GitIntegrationStatus.UpToDate, original, []);

        var next = paths.Validate(plan.Snapshot.Files, token);
        using var changes = new WorktreeChanges(repo, paths, token);
        changes.PrepareFiles(staged, next, abort);
        files.Stage(IndexPath, stream => index.Write(stream, plan.Snapshot.CreateIndex(), token),
            token, repo.SyncIndex);
        var updates = HeadUpdates(head, plan.Head);
        if (start != null) repo.SaveOriginalHead(files, updates, head, token);
        if ((stopped ?? plan.Pending) is { } state)
        {
            string marker = Path.Combine(GitDirectory, state.Marker);
            bool inTable = repo.TableMarker(state.Marker);
            if (inTable)
                updates.Add(new(state.Marker, stopped == null ? null : new(stopped.Source),
                    plan.Pending == null ? null : new(plan.Pending.Source)));
            else files.Reserve(marker);
            files.Reserve(messagePath);
            if (plan.Pending is { } pending)
            {
                files.Stage(statePath, s => pending.Write(s, token), token);
                if (!inTable) files.Stage(marker, s => s.Write(HeaderEncoding.GetBytes(pending.Source + "\n")), token);
                files.Stage(messagePath, s => s.Write(plan.Message!), token);
            }
            else
            {
                files.Stage(statePath, null, token);
                if (!inTable) files.Stage(marker, null, token);
                files.Stage(messagePath, null, token);
            }
        }
        repo._refs.StageUpdates(files, repo, updates, actor, $"integrate: {plan.Head}", token, allowRootRefs: true);
        var changed = new List<GitPath>();
        try
        {
            changes.Apply(changed, null);
            files.Publish(token);
        }
        catch (Exception error) when (changed.Count > 0) { throw new GitWorktreeException(changed, error); }
        return new(plan.Status, plan.Head, plan.Snapshot.Conflicts);

        void CheckUnstaged()
        {
            var reader = new WorktreeReader(repo, paths, staged, token);
            if (reader.Changes().FirstOrDefault() is { } dirty)
                throw new GitWorktreeConflictException(dirty.Path.ToString());
        }
    }

    private MergeSnapshot Snapshot(ObjectId commit, CancellationToken token) =>
        new(EnumerateFiles(commit, token).ToArray(), []);

    private enum TipRelation { UpToDate, FastForward, Diverged }

    // Explore both tips breadth first. A shallow boundary on one side
    // cannot invalidate a positive ancestry proof from the other side.
    private (TipRelation Relation, ObjectId? Fork) CompareTips(ObjectId current, ObjectId incoming,
        CancellationToken token)
    {
        if (current == incoming) return (TipRelation.UpToDate, null);
        bool linear = !FullVerification;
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

    private Transition? PlanMerge(GitReference head, ObjectId target, GitIdentity actor, GitMergeMode mode,
        ReadOnlyMemory<byte>? message, CancellationToken token)
    {
        var current = head.Id!.Value;
        var (relation, fork) = CompareTips(current, target, token);
        if (relation == TipRelation.UpToDate) return null;
        CheckSigning("merge", "verifysignatures");
        if (mode != GitMergeMode.NoFastForward && relation == TipRelation.FastForward)
            return new(GitIntegrationStatus.FastForwarded, target, Snapshot(target, token));
        if (mode == GitMergeMode.FastForwardOnly) throw new InvalidOperationException("A fast-forward is impossible.");
        CheckSigning("commit");
        var snapshot = relation == TipRelation.FastForward ? Snapshot(target, token)
            : fork.HasValue ? CombineTrees(fork, current, target, token)
            : CombineHeads(current, target, actor, token);
        var state = new IntegrationState(IntegrationKind.Merge, current, head.SymbolicTarget, current, target, []);
        var bytes = message?.ToArray() ?? HeaderEncoding.GetBytes($"Merge commit '{target}'\n");
        return CompleteOrStop(state, snapshot, actor, bytes, token);
    }

    private Transition PlanSingle(GitReference head, ObjectId source, GitIdentity actor, bool revert, int? mainline,
        CancellationToken token)
    {
        var current = head.Id!.Value;
        var commit = ReadCommit(source, token);
        if (commit.Parents.Count > 1 && mainline == null || mainline is <= 0 || mainline > commit.Parents.Count)
            throw new ArgumentException("Select a valid mainline parent for a merge commit.", nameof(mainline));
        ObjectId? parent = commit.Parents.Count == 0 ? null : commit.Parents[(mainline ?? 1) - 1];
        var snapshot = revert ? CombineTrees(source, current, parent, token) : CombineTrees(parent, current, source, token);
        var state = new IntegrationState(revert ? IntegrationKind.Revert : IntegrationKind.CherryPick,
            current, head.SymbolicTarget, current, source, []);
        var message = revert ? HeaderEncoding.GetBytes($"Revert \"{commit.Subject}\"\n\nThis reverts commit {source}.\n") :
            commit.RawMessage.ToArray();
        return CompleteOrStop(state, snapshot, actor, message, token);
    }

    private Transition CompleteOrStop(IntegrationState state, MergeSnapshot snapshot, GitIdentity actor,
        byte[] message, CancellationToken token)
    {
        if (snapshot.Conflicts.Length != 0)
            return new(GitIntegrationStatus.Conflicts, state.Original, snapshot, state, message);
        return FinishStep(state, actor, WriteVerifiedTree(snapshot.Files, token), message, token, snapshot);
    }

    private Transition FinishStep(IntegrationState state, GitIdentity actor, ObjectId tree, byte[] message,
        CancellationToken token, MergeSnapshot? prepared = null)
    {
        bool preserve = state.Kind is IntegrationKind.CherryPick or IntegrationKind.Rebase;
        var source = preserve ? ReadCommit(state.Source, token) : null;
        ObjectId[] parents = state.Kind == IntegrationKind.Merge ? [state.Current, state.Source] : [state.Current];
        var next = state.Kind == IntegrationKind.Rebase && ReadCommit(state.Current, token).TreeId == tree
            ? state.Current : WriteCommit(tree, parents, source?.Author ?? actor, actor, message, source?.EncodingName, token);
        if (state.Kind == IntegrationKind.Rebase)
            return Replay(state.Original, state.Branch, state.Onto!.Value, next, state.Remaining, actor, token);
        return new(GitIntegrationStatus.Committed, next, prepared ?? Snapshot(next, token));
    }

    private Transition? PlanRebase(GitReference head, ObjectId onto, GitIdentity actor, CancellationToken token)
    {
        var original = head.Id!.Value;
        var (relation, fork) = CompareTips(original, onto, token);
        if (relation == TipRelation.UpToDate) return null;
        if (relation == TipRelation.FastForward)
            return new(GitIntegrationStatus.FastForwarded, onto, Snapshot(onto, token));
        var commits = fork.HasValue
            ? WalkFirstParent(original, int.MaxValue, token).TakeWhile(c => c.Id != fork)
            : WalkRange(onto, original, order: GitHistoryOrder.Topological, cancellationToken: token);
        var todo = commits.Where(c => c.Parents.Count < 2).Select(c => c.Id).Reverse().ToArray();
        return Replay(original, head.SymbolicTarget, onto, onto, todo, actor, token);
    }

    private Transition Replay(ObjectId original, string? branch, ObjectId onto, ObjectId current,
        ObjectId[] todo, GitIdentity actor, CancellationToken token)
    {
        // Each published intermediate commit needs a connected tree, even
        // if a later commit deletes a file. Reuse verified IDs and kinds
        // only within this locked replay, never across a conflict stop.
        var verified = FullVerification || todo.Length < 2 ? null
            : new Dictionary<ObjectId, GitObjectKind>(ObjectId.DigestComparer.Instance);
        MergeSnapshot? snapshot = null;
        for (int i = 0; i < todo.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var source = ReadCommit(todo[i], token);
            snapshot = CombineTrees(source.Parents.Count == 0 ? null : source.Parents[0], current, source.Id, token);
            if (snapshot.Conflicts.Length != 0)
            {
                var state = new IntegrationState(IntegrationKind.Rebase, original, branch, current, source.Id, todo[(i + 1)..], onto);
                return new(GitIntegrationStatus.Conflicts, original, snapshot, state, source.RawMessage.ToArray());
            }
            var tree = WriteVerifiedTree(snapshot.Files, token, verified);
            if (tree != ReadCommit(current, token).TreeId)
                current = WriteCommit(tree, [current], source.Author, actor, source.RawMessage.Span, source.EncodingName, token);
        }
        var status = current == onto ? GitIntegrationStatus.RebasedWithoutCommits : GitIntegrationStatus.Committed;
        return new(status, current, snapshot ?? Snapshot(current, token));
    }
}
