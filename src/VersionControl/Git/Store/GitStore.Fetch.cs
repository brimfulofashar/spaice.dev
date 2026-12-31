using System.Text;

namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Fetches a configured local remote without changing the working tree.
    /// The new pack becomes visible before the conditional reference batch.</summary>
    public GitFetchResult Fetch(string remote, GitIdentity committer, GitFetchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new();
        var settings = PrepareFetch(remote, committer, options, cancellationToken);
        return FetchLocal(settings, committer, options, cancellationToken);
    }

    private GitRemote PrepareFetch(string remote, GitIdentity committer, GitFetchOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(committer);
        cancellationToken.ThrowIfCancellationRequested();
        options.Validate(Format);
        return FindRemote(remote) ?? throw new KeyNotFoundException("Missing remote.");
    }

    internal GitFetchResult FetchLocal(GitRemote settings, GitIdentity committer, GitFetchOptions options,
        CancellationToken cancellationToken, Action? afterPack = null, Action<MetadataWriteStep, string>? before = null)
    {
        var (source, _) = OpenLocal(settings.FetchUrls[0], WorkingDirectory ?? GitDirectory);
        if (source.Format != Format) throw new NotSupportedException("The remote has a different object format.");
        if (options.ExactCommit is { } exact)
        {
            try
            {
                using var obj = source.ReadObject(exact, cancellationToken);
                if (obj.Kind != GitObjectKind.Commit)
                    throw new GitFetchRejectedException("The requested object is not a commit.");
            }
            catch (GitObjectNotFoundException)
            {
                throw new GitFetchRejectedException("The source did not provide the requested commit.");
            }
        }
        var advertised = options.ExactCommit != null ? new(StringComparer.Ordinal) : source.EnumerateReferences(cancellationToken)
            .Where(r => r.Id != null && !new RefName(r.Name).IsPrivate)
            .ToDictionary(r => r.Name, r => r.Id!.Value, StringComparer.Ordinal);
        var head = options.ExactCommit ?? source.FindReference("HEAD", cancellationToken)?.Id;
        var selection = new FetchSelection(this, settings, options, advertised, head, cancellationToken);
        var local = EnumerateReferences(cancellationToken).ToDictionary(r => r.Name, StringComparer.Ordinal);
        using var transaction = new MetadataTransaction(before);
        string shallowPath = Path.Combine(CommonDirectory, "shallow");
        transaction.Reserve(shallowPath);
        var previous = _refs.ReadShallow(cancellationToken);
        var boundaries = source.FetchBoundaries(options, selection.Wants.Values, previous, cancellationToken);

        selection.FindTags(local, (_, id) => source.Peel(id, null, cancellationToken), cancellationToken);
        using var stored = new PackStore.Cursor(_packs);
        bool Present(ObjectId id) => stored.Contains(id, cancellationToken, _loose);
        bool complete = previous.Count == 0 && boundaries.Count == 0 && !selection.ChangesDepth;
        bool incremental = complete && !_layout.FullVerification && options.ExactCommit == null;
        if (incremental && selection.PendingTags.Count == 0 && selection.Wants.Values.All(Present))
        {
            var updates = PlanFetch(source, selection, local, cancellationToken);
            afterPack?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return PublishFetch(transaction, selection, updates, options, committer,
                previous, previous, 0, 0, cancellationToken);
        }
        using var pack = new IncomingPack(this);
        Func<ObjectId, bool>? present = incremental ? Present : null;
        var kinds = !incremental && !_layout.FullVerification && selection.PendingTags.Count == 0
            ? CopySelection(source, selection.Wants.Values, boundaries, pack, stored, cancellationToken)
            : CopyMissing(source, selection.Wants.Values, boundaries, pack, cancellationToken, present: present);
        if (selection.PendingTags.Count != 0)
            CopyMissing(source, selection.FollowTags(kinds, complete ? Present : null), boundaries, pack,
                cancellationToken, kinds, present);

        var changes = PlanFetch(source, selection, local, cancellationToken);
        pack.Prepare(cancellationToken, kinds);
        pack.Publish(cancellationToken);
        afterPack?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();

        var next = previous.Where(id => !kinds.ContainsKey(id)).ToHashSet();
        next.UnionWith(boundaries.Where(kinds.ContainsKey));
        return PublishFetch(transaction, selection, changes, options, committer, previous, next,
            pack.Count, pack.Bytes, cancellationToken);
    }

    private Dictionary<ObjectId, GitObjectKind> CopySelection(GitStore source, IEnumerable<ObjectId> roots,
        IReadOnlySet<ObjectId> boundaries, IncomingPack pack, PackStore.Cursor stored, CancellationToken token)
    {
        // Select by reachability first so a packed source can retain deltas
        // between any two missing objects, including forward references.
        var selected = source.VisitObjects(roots, ObjectWalk.Selection, null, token, boundaries);
        var needed = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);
        var objects = Path.Combine(CommonDirectory, "objects");
        bool empty = !Directory.EnumerateDirectories(objects, "??").Any() &&
            !Directory.EnumerateFiles(Path.Combine(objects, "pack"), "pack-*.idx").Any();
        foreach (var (id, kind) in selected)
        {
            token.ThrowIfCancellationRequested();
            using var existing = empty ? null : ReadForConnectivity(id, stored, token);
            if (existing == null) needed.Add(id);
            else if (existing.Kind != kind)
                throw new InvalidDataException("Object type disagrees with referring object.");
        }
        source._packs.CopySelection(needed, pack, token);
        if (needed.Count != 0)
        {
            using var input = new PackStore.Cursor(source._packs);
            foreach (var id in needed)
            {
                using var obj = source.ReadObject(id, token, input);
                pack.Add(obj, token);
            }
        }
        return selected;
    }

    private Dictionary<ObjectId, GitObjectKind> CopyMissing(GitStore source, IEnumerable<ObjectId> roots,
        IReadOnlySet<ObjectId> boundaries, IncomingPack pack, CancellationToken cancellationToken,
        Dictionary<ObjectId, GitObjectKind>? visited = null, Func<ObjectId, bool>? present = null)
    {
        using var cursor = present == null ? new PackStore.Cursor(_packs) : null;
        return source.VisitObjects(roots, ObjectWalk.Reachable, Transfer, cancellationToken, boundaries, visited, present: present);

        void Transfer(GitObject obj)
        {
            using var existing = cursor == null ? null : ReadForConnectivity(obj.Id, cursor, cancellationToken);
            if (existing == null) pack.Add(obj, cancellationToken);
        }
    }

    private GitFetchResult PublishFetch(MetadataTransaction transaction, FetchSelection selection,
        List<GitReferenceUpdate> changes, GitFetchOptions options, GitIdentity? committer,
        IReadOnlySet<ObjectId> previous, IReadOnlySet<ObjectId> next, int objects, long bytes, CancellationToken token)
    {
        if (!previous.SetEquals(next))
            StageBoundaries(transaction, Path.Combine(CommonDirectory, "shallow"), next, token);
        var primary = StageFetchHead(transaction, selection, options.WriteFetchHead, token);
        _refs.StageUpdates(transaction, this, changes, committer, "fetch", token, boundaries: next);
        if (UpdatesCheckedOutBranch(changes, token))
            throw new GitFetchRejectedException("Cannot fetch into a checked-out branch.");
        transaction.Publish(token);
        return new(changes.AsReadOnly(), primary, objects, bytes);
    }

    private List<GitReferenceUpdate> PlanFetch(GitStore source, FetchSelection selection,
        Dictionary<string, GitReference> local, CancellationToken token)
    {
        var changes = new List<GitReferenceUpdate>();
        foreach (var (name, target) in selection.Destinations)
        {
            token.ThrowIfCancellationRequested();
            var old = local.GetValueOrDefault(name);
            if (old?.SymbolicTarget != null) throw new GitFetchRejectedException("Cannot fetch into a symbolic ref.");
            if (old?.Id == target.Id) continue;
            if (!target.Forced && old?.Id is { } previous)
            {
                if (name.StartsWith("refs/tags/", StringComparison.Ordinal))
                    throw new GitFetchRejectedException("Replacing a tag requires a forced update.");
                if (name.StartsWith("refs/heads/", StringComparison.Ordinal))
                {
                    bool forward;
                    try { forward = source.IsAncestor(previous, target.Id, token, useCommitGraph: false); }
                    catch (GitObjectNotFoundException) { forward = false; }
                    if (!forward) throw new GitFetchRejectedException("A branch update is not a fast-forward.");
                }
            }
            changes.Add(new(name, old?.Value, new(target.Id)));
        }
        foreach (var (name, old) in local)
        {
            token.ThrowIfCancellationRequested();
            if (old.SymbolicTarget != null || new RefName(name).IsPrivate || !selection.Stale(name)) continue;
            changes.Add(new(name, old.Value, null));
        }
        if (UpdatesCheckedOutBranch(changes, token))
            throw new GitFetchRejectedException("Cannot fetch into a checked-out branch.");
        return changes;
    }

    private ObjectId? StageFetchHead(MetadataTransaction transaction, FetchSelection selection, bool write,
        CancellationToken token)
    {
        // Git readers resolve FETCH_HEAD to the first line. Keep refspec
        // order within the merge and not-for-merge groups.
        using var cursor = new PackStore.Cursor(_packs);
        if (!write)
        {
            ObjectId? first = null;
            foreach (var (name, id) in selection.Wants)
            {
                token.ThrowIfCancellationRequested();
                first ??= id;
                if (ForMerge(name, id)) return id;
            }
            return first;
        }

        var wants = selection.Wants.Select(r => (r.Key, r.Value, Merge: ForMerge(r.Key, r.Value)))
            .OrderByDescending(r => r.Merge).ToArray();
        string path = Path.Combine(GitDirectory, "FETCH_HEAD");
        transaction.Reserve(path);
        transaction.Stage(path, stream =>
        {
            foreach (var (name, id, merge) in wants)
            {
                token.ThrowIfCancellationRequested();
                string status = merge ? "" : "not-for-merge";
                stream.Write(Encoding.UTF8.GetBytes($"{id}\t{status}\t{name}\n"));
            }
        }, token);
        return wants.Length == 0 ? null : wants[0].Value;

        bool ForMerge(string name, ObjectId id)
        {
            if (!selection.MergeSources.Contains(name)) return false;
            if (!name.StartsWith("refs/", StringComparison.Ordinal) ||
                name.StartsWith(HeadsPrefix, StringComparison.Ordinal)) return true;
            // Like Git's gentle lookup, demote tags that do not resolve to a
            // commit. Incoming objects are checked separately during transfer.
            try { return PeelWithInfo(id, null, token, cursor).Kind == GitObjectKind.Commit; }
            catch (Exception e) when (!_layout.FullVerification && e is GitObjectNotFoundException or InvalidDataException)
            {
                return false;
            }
        }
    }
}
