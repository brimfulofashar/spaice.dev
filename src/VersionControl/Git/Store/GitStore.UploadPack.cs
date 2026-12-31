namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Fetches a configured remote via a local path, HTTPS or application-provided SSH.
    /// Network transfers negotiate Git protocol v2. The caller owns the transfer services.</summary>
    public async Task<GitFetchResult> FetchAsync(string remote, GitIdentity committer, GitFetchOptions? options = null,
        GitTransferOptions? transfer = null, CancellationToken cancellationToken = default)
    {
        options ??= new();
        var settings = PrepareFetch(remote, committer, options, cancellationToken);
        var connection = await IGitConnection.OpenAsync(settings.FetchUrls[0], transfer, cancellationToken).ConfigureAwait(false);
        if (connection == null) return FetchLocal(settings, committer, options, cancellationToken);
        return await FetchOverProtocolAsync(connection, settings, committer, options, transfer?.Progress, cancellationToken)
            .ConfigureAwait(false);
    }

    internal async Task<GitFetchResult> FetchOverProtocolAsync(IGitConnection connection, GitRemote remote,
        GitIdentity committer, GitFetchOptions options, IProgress<long>? progress, CancellationToken token)
    {
        await using var lifetime = connection.ConfigureAwait(false);
        try
        {
            var protocol = new UploadPack(connection);
            var refs = await protocol.DiscoverAsync(token).ConfigureAwait(false);
            var selection = new FetchSelection(this, remote, options, refs.Refs, refs.Head, token);
            return await ReceiveFetchAsync(connection, protocol, refs, selection, committer, options, progress, token)
                .ConfigureAwait(false);
        }
        catch (EndOfStreamException) when (connection is SshConnection)
        {
            await connection.CompleteAsync(token).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<GitFetchResult> ReceiveFetchAsync(IGitConnection connection, UploadPack protocol,
        RemoteRefs refs, FetchSelection selection, GitIdentity? committer, GitFetchOptions options,
        IProgress<long>? progress, CancellationToken token, bool verifyCloneConnectivity = false)
    {
        if (refs.Format != Format) throw new NotSupportedException("The remote has a different object format.");
        var local = EnumerateReferences(token).ToDictionary(r => r.Name, StringComparer.Ordinal);
        using var transaction = new MetadataTransaction();
        transaction.Reserve(Path.Combine(CommonDirectory, "shallow"));
        var previous = _refs.ReadShallow(token);
        var next = new HashSet<ObjectId>(previous);
        selection.FindTags(local, (name, id) => refs.Peeled.GetValueOrDefault(name, id), token);
        using var storage = new PackStore.Cursor(_packs);
        bool Present(ObjectId id) => storage.Contains(id, token, _loose);
        bool requestAll = options.ExactCommit.HasValue || selection.ChangesDepth;
        var requested = selection.Wants.Values.Distinct().Where(id => requestAll || !Present(id)).ToList();
        bool complete = previous.Count == 0 && !requestAll;
        bool incremental = committer != null && !_layout.FullVerification && complete;
        if (incremental && requested.Count == 0 && selection.PendingTags.Count == 0)
        {
            await connection.CompleteAsync(token).ConfigureAwait(false);
            var updates = PlanFetch(this, selection, local, token);
            return PublishFetch(transaction, selection, updates, options, committer,
                previous, previous, 0, 0, token);
        }
        using var pack = new IncomingPack(this);
        using var wire = new WirePack(this, pack, token);
        long bytes = 0;
        // include-tag covers targets sent in the pack. An annotation on a
        // common object must itself be wanted, even on a branch-only poll.
        foreach (var tag in selection.PendingTags)
        {
            token.ThrowIfCancellationRequested();
            if (tag.Id != tag.Target && Present(tag.Target) && !Present(tag.Id)) requested.Add(tag.Id);
        }
        if (requested.Count > 0)
        {
            // Zlib reads past each member. Keep nearby rewinds in the same buffer.
            using var stream = Scratch.CreateFile(bufferSize: 128 * 1024);
            // The previous tips of changed branches are the most useful
            // common bases. Give them priority in the single negotiation round.
            var prior = selection.Destinations
                .Where(pair => local.GetValueOrDefault(pair.Key)?.Id != pair.Value.Id)
                .Select(pair => local.GetValueOrDefault(pair.Key)?.Id);
            var haves = prior.Append(FindReference("HEAD", token)?.Id).Concat(local.Values.Select(r => r.Id))
                .OfType<ObjectId>().Distinct().Where(IsCommit).Take(256);
            next = await protocol.ReceiveAsync(stream, Format, options, requested, haves, previous, progress, token)
                .ConfigureAwait(false);
            bytes = stream.Length;
            await connection.CompleteAsync(token).ConfigureAwait(false);
            wire.Ingest(stream);
            pack.Prepare(token);
        }
        else await connection.CompleteAsync(token).ConfigureAwait(false);

        // Only a clone has no committer. Its store is still private and
        // FinishClone checks targets and tag chains when installing refs.
        if (committer == null && !verifyCloneConnectivity && next.Count == 0)
        {
            pack.Publish(token);
            return new([], null, pack.Count, bytes);
        }

        // A valid wire checksum alone says nothing about reachability.
        // Traverse with the quarantined pack overlaid on current storage.
        Func<ObjectId, bool>? present = incremental && next.Count == 0 ? Present : null;
        var kinds = VisitObjects(selection.Wants.Values, ObjectWalk.Reachable, null, token, next,
            quarantine: wire.Find, present: present);
        if (options.ExactCommit is { } exact && kinds[exact] != GitObjectKind.Commit)
            throw new GitFetchRejectedException("The requested object is not a commit.");
        foreach (var boundary in next)
            if (!previous.Contains(boundary) && kinds.GetValueOrDefault(boundary) != GitObjectKind.Commit)
                throw new InvalidDataException("Remote returned an unrelated shallow boundary.");
        foreach (var boundary in previous)
            if (!next.Contains(boundary) && !kinds.ContainsKey(boundary))
                throw new InvalidDataException("Remote removed an unrelated shallow boundary.");
        if (selection.PendingTags.Count != 0)
        {
            var tags = selection.FollowTags(kinds, complete && next.Count == 0 ? Present : null);
            VisitObjects(tags, ObjectWalk.Reachable, null, token, next, kinds, wire.Find, present);
            // The advertisement is only a hint. Check the actual chain
            // against the advertised target before publishing either pack or refs.
            using var incoming = pack.VerifiedStore == null ? null : new PackStore.Cursor(pack.VerifiedStore);
            using var stored = new PackStore.Cursor(_packs);
            foreach (var (name, id, expected) in selection.PendingTags)
            {
                if (!selection.Wants.ContainsKey(name) || !refs.Peeled.ContainsKey(name)) continue;
                var peeled = PeelWithInfo(id, null, token, stored, incoming);
                if (peeled.Tag == null || peeled.Id != expected)
                    throw new InvalidDataException("Tag disagrees with its advertised peeled target.");
            }
        }
        pack.Publish(token);
        var changes = PlanFetch(this, selection, local, token);
        return PublishFetch(transaction, selection, changes, options, committer,
            previous, next, pack.Count, bytes, token);

        bool IsCommit(ObjectId id)
        {
            try
            {
                using var obj = ReadObject(id, token);
                return obj.Kind == GitObjectKind.Commit;
            }
            catch (GitObjectNotFoundException) { return false; }
        }
    }
}
