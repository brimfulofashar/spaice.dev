namespace VersionControl.Git;

internal enum ObjectWalk
{
    Targets,     // Direct objects and annotated tag chains.
    Snapshot,    // Include trees and blobs but stop before commit parents.
    Selection,   // Select history, checking referenced blobs when staging the transfer.
    Reachable,   // Follow history to any supplied shallow boundaries.
    Advertised   // Exclude shared push history, ignoring unknown remote tips.
}

internal sealed partial class GitStore
{
    /// <summary>Checks all expected values under lock and publishes the batch with Git reflogs.
    /// A null expected value requires absence. A null replacement deletes the named ref.
    /// Cancellation is honored until publication starts.</summary>
    /// <remarks>The batch verifies the new targets and follows annotated tags.
    /// With <see cref="RepositoryOptions.FullVerification"/> it also verifies all
    /// reachable objects under lock, stopping history at shallow boundaries.
    /// Each file changes by rename. Concurrent readers can observe different files
    /// at different stages. A failed publication attempts to restore every changed file.</remarks>
    public void UpdateReferences(IReadOnlyList<GitReferenceUpdate> updates, GitIdentity committer,
        string message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(committer);
        ArgumentNullException.ThrowIfNull(message);
        _refs.Update(this, updates, committer, message, cancellationToken);
    }

    private GitReference RequireHead(CancellationToken token) =>
        FindReference("HEAD", token) ?? throw new InvalidDataException("Missing HEAD.");

    // Check current storage even when an earlier read cached a whole pack.
    private GitObject? ReadForConnectivity(ObjectId id, PackStore.Cursor cursor, CancellationToken token) =>
        _loose.TryRead(id, token) ??
        cursor.TryReadActiveOrCached(id, token, allowSnapshot: false) ??
        cursor.TryRead(id, token, retainSnapshot: false);

    // Validate the reachable object graph from current storage. A cached
    // decoded commit must not hide a missing tree, parent or blob. Gitlinks
    // belong to a different object store. Shallow commits still need trees.
    internal Dictionary<ObjectId, GitObjectKind> VisitObjects(IEnumerable<ObjectId> roots,
        ObjectWalk walk, Action<GitObject>? visit, CancellationToken token,
        IReadOnlySet<ObjectId>? shallow = null,
        Dictionary<ObjectId, GitObjectKind>? visited = null, Func<ObjectId, GitObject?>? quarantine = null,
        Func<ObjectId, bool>? present = null)
    {
        var kinds = visited ?? new Dictionary<ObjectId, GitObjectKind>(ObjectId.DigestComparer.Instance);
        var pending = new Stack<(ObjectId Id, GitObjectKind? Expected)>();
        foreach (var id in roots) pending.Push((id, null));
        // For push exclusions, finish all advertised snapshots before
        // walking older commits. A tip can itself be another tip's ancestor.
        bool tipsOnly = walk == ObjectWalk.Advertised && !_layout.FullVerification;
        Stack<(ObjectId, GitObjectKind?)> parents = tipsOnly ? new() : pending;
        using var cursor = new PackStore.Cursor(_packs);
        while (pending.Count != 0 || parents.Count != 0)
        {
            token.ThrowIfCancellationRequested();
            bool ancestor = !pending.TryPop(out var item);
            if (ancestor) item = parents.Pop();
            if (!kinds.TryGetValue(item.Id, out var kind))
            {
                // A receiver with complete history already owns everything
                // behind this edge. Keep its type constraint for other edges.
                if (present != null && present(item.Id))
                {
                    if (item.Expected is { } expected) kinds.Add(item.Id, expected);
                    continue;
                }
                // Push exclusions already belong to the receiver. For a local
                // selection, check each blob on the receiver or in the staged pack.
                if ((tipsOnly || walk == ObjectWalk.Selection) && item.Expected == GitObjectKind.Blob)
                {
                    kinds.Add(item.Id, GitObjectKind.Blob);
                    continue;
                }
                CheckFormat(item.Id);
                using var obj = quarantine?.Invoke(item.Id) ?? ReadForConnectivity(item.Id, cursor, token);
                if (obj == null)
                {
                    // A remote tip can be absent locally. Every edge
                    // followed from a known object has an expected kind.
                    if (walk == ObjectWalk.Advertised && item.Expected == null) continue;
                    throw new GitObjectNotFoundException(item.Id);
                }
                kind = obj.Kind;
                kinds.Add(item.Id, kind);
                switch (kind)
                {
                    case GitObjectKind.Commit:
                        var commit = new GitCommit(item.Id, Metadata(obj, kind, token));
                        if (walk == ObjectWalk.Targets) break;
                        if (walk != ObjectWalk.Snapshot && shallow?.Contains(item.Id) != true)
                            foreach (var parent in commit.Parents) parents.Push((parent, GitObjectKind.Commit));
                        if (!ancestor) pending.Push((commit.TreeId, GitObjectKind.Tree));
                        break;
                    case GitObjectKind.Tree when walk != ObjectWalk.Targets:
                        var tree = new GitTree(new TreeData(Metadata(obj, kind, token)), Format);
                        while (tree.Next(token) is { } entry)
                        {
                            if (entry.Mode == GitFileMode.GitLink) continue;
                            pending.Push((entry.Id, entry.Kind));
                        }
                        break;
                    case GitObjectKind.Tag:
                        var tag = new GitTag(item.Id, Metadata(obj, kind, token));
                        pending.Push((tag.TargetId, tag.TargetKind));
                        break;
                }
                if (visit != null)
                {
                    obj.Content.Position = 0;
                    visit(obj);
                }
            }
            if (item.Expected.HasValue && item.Expected != kind)
                throw new InvalidDataException("Object type disagrees with referring object.");
        }
        return kinds;
    }
}
