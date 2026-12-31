namespace VersionControl.Git;

internal enum ObjectWalk
{
    Targets,     // Direct objects and annotated tag chains.
    Snapshot,    // Include trees and blobs but stop before commit parents.
    Names        // The same, taking the blobs that the trees name to be there.
}

internal sealed partial class GitStore
{
    /// <summary>Checks all expected values under lock and publishes the batch with Git reflogs.
    /// A null expected value requires absence. A null replacement deletes the named ref.
    /// Cancellation is honored until publication starts.</summary>
    /// <remarks>The batch verifies the new targets and follows annotated tags.
    /// Each file changes by rename. Concurrent readers can observe different files
    /// at different stages. A failed publication attempts to restore every changed file.</remarks>
    public void UpdateReferences(IReadOnlyList<GitReferenceUpdate> updates, GitIdentity committer,
        string message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(committer);
        ArgumentNullException.ThrowIfNull(message);
        using var transaction = new MetadataTransaction();
        _refs.StageUpdates(transaction, this, updates, committer, message, cancellationToken);
        transaction.Publish(cancellationToken);
    }

    private GitReference RequireHead(CancellationToken token) =>
        FindReference("HEAD", token) ?? throw new InvalidDataException("Missing HEAD.");

    // Check current storage even when an earlier read cached a whole pack.
    private GitObject? ReadForConnectivity(ObjectId id, PackStore.Cursor cursor, CancellationToken token) =>
        _loose.TryRead(id, token) ??
        cursor.TryReadActiveOrCached(id, token, allowSnapshot: false) ??
        cursor.TryRead(id, token, retainSnapshot: false);

    // Validate the object graph from current storage. A cached decoded
    // commit must not hide a missing tree or blob. Gitlinks belong to a
    // different object store. Commit parents have been checked before.
    internal Dictionary<ObjectId, GitObjectKind> VisitObjects(IEnumerable<ObjectId> roots,
        ObjectWalk walk, CancellationToken token, Dictionary<ObjectId, GitObjectKind>? visited = null)
    {
        var kinds = visited ?? new Dictionary<ObjectId, GitObjectKind>(ObjectId.DigestComparer.Instance);
        var pending = new Stack<(ObjectId Id, GitObjectKind? Expected)>();
        foreach (var id in roots) pending.Push((id, null));
        using var cursor = new PackStore.Cursor(_packs);
        while (pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            if (!kinds.TryGetValue(item.Id, out var kind))
            {
                if (walk == ObjectWalk.Names && item.Expected == GitObjectKind.Blob)
                {
                    kinds.Add(item.Id, GitObjectKind.Blob);
                    continue;
                }
                CheckFormat(item.Id);
                using var obj = ReadForConnectivity(item.Id, cursor, token) ?? throw new GitObjectNotFoundException(item.Id);
                kind = obj.Kind;
                kinds.Add(item.Id, kind);
                switch (kind)
                {
                    case GitObjectKind.Commit:
                        var commit = new GitCommit(item.Id, Metadata(obj, kind, token));
                        if (walk != ObjectWalk.Targets) pending.Push((commit.TreeId, GitObjectKind.Tree));
                        break;
                    case GitObjectKind.Tree when walk != ObjectWalk.Targets:
                        var tree = new GitTree(new TreeData(Metadata(obj, kind, token)), Format);
                        while (tree.Next(token) is { } entry)
                            if (entry.Mode != GitFileMode.GitLink) pending.Push((entry.Id, entry.Kind));
                        break;
                    case GitObjectKind.Tag:
                        var tag = new GitTag(item.Id, Metadata(obj, kind, token));
                        pending.Push((tag.TargetId, tag.TargetKind));
                        break;
                }
            }
            if (item.Expected.HasValue && item.Expected != kind)
                throw new InvalidDataException("Object type disagrees with referring object.");
        }
        return kinds;
    }
}
