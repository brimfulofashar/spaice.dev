namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Pushes to a configured local path or file URL. The receiver verifies the pack,
    /// checks the advertised old values under lock and publishes refs after objects.</summary>
    public GitPushResult Push(string remote, IReadOnlyList<GitPushUpdate> updates, GitIdentity actor,
        GitPushOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckSigning("push");
        return PushLocal(PushUrl(remote, options?.DestinationIndex), updates, actor, options?.Atomic == true, cancellationToken);
    }

    private string PushUrl(string remote, int? destinationIndex)
    {
        var settings = FindRemote(remote) ?? throw new KeyNotFoundException("Missing remote.");
        if (destinationIndex == null && settings.PushUrls.Count != 1)
            throw new InvalidOperationException("Select one of the remote's push URLs with DestinationIndex.");
        int index = destinationIndex ?? 0;
        if ((uint)index >= settings.PushUrls.Count) throw new ArgumentOutOfRangeException(nameof(destinationIndex));
        return settings.PushUrls[index];
    }

    private GitStore LocalReceiver(string url)
    {
        var (repo, _) = OpenLocal(url, WorkingDirectory ?? GitDirectory);
        if (repo.Format != Format) throw new NotSupportedException("The remote has a different object format.");
        if (repo.Configuration.Any(e => e.Section is "receive" or "transfer" && e.Name == "hiderefs" ||
            e.Section == "receive" && e.Name is "procreceiverefs" or "maxinputsize" or "certnonceseed"))
            throw new NotSupportedException("Unsupported receive policy.");
        return repo;
    }

    internal GitPushResult PushLocal(string url, IReadOnlyList<GitPushUpdate> updates, GitIdentity actor, bool atomic,
        CancellationToken token, Action? afterPack = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        token.ThrowIfCancellationRequested();
        var repo = LocalReceiver(url);
        var refs = repo.EnumerateReferences(token).ToDictionary(r => r.Name, StringComparer.Ordinal);
        var advertised = refs.Values.Where(r => r.Id != null).ToDictionary(r => r.Name, r => r.Id!.Value, StringComparer.Ordinal);
        HashSet<string>? active = null;
        var batch = new PushBatch(this, updates, advertised, token, Policy);
        var commands = batch.Commands(atomic);
        if (commands.Length == 0) return batch.Result();
        var roots = commands.Select(c => c.Target).OfType<ObjectId>();
        using var pack = new IncomingPack(repo);
        using var stored = new PackStore.Cursor(repo._packs);
        bool Present(ObjectId id) => stored.Contains(id, token, repo._loose);
        bool incremental = !_layout.FullVerification && repo._refs.ReadShallow(token).Count == 0;
        repo.CopyMissing(this, roots, new HashSet<ObjectId>(), pack, token, present: incremental ? Present : null);
        pack.Prepare(token);
        pack.Publish(token);
        afterPack?.Invoke();
        token.ThrowIfCancellationRequested();
        if (atomic) Publish(commands);
        else foreach (var command in commands) Publish([command]);
        return batch.Result(pack.Count, pack.Bytes);

        bool Denied(string name) => repo.Configuration.LastOrDefault(e =>
            e.Section == "receive" && e.Name == name) is { } setting && RepositoryLayout.Boolean(setting.Value);

        string? Policy(GitPushUpdate update, ObjectId? old)
        {
            string name = update.Name;
            if (refs.GetValueOrDefault(name)?.SymbolicTarget != null) return "Symbolic destination.";
            if (update.Target == null && Denied("denydeletes")) return "Deletion denied.";
            if (!name.StartsWith(HeadsPrefix, StringComparison.Ordinal)) return null;
            if ((active ??= repo.CheckedOutBranches(token)).Contains(name)) return "Branch is checked out.";
            // PushBatch already requires a fast-forward for ordinary branch updates.
            if (old.HasValue && update.Target.HasValue && Denied("denynonfastforwards") &&
                (update.Force || update.Lease != null) &&
                !PushBatch.FastForward(this, old.Value, update.Target.Value, token))
                return "Non-fast-forward denied.";
            return null;
        }

        void Publish(GitPushRefResult[] group)
        {
            var changes = group.Select(r => new GitReferenceUpdate(r.Name,
                r.Previous is { } previous ? new(previous) : null,
                r.Target is { } id ? new(id) : null)).ToList();
            try
            {
                using var transaction = new MetadataTransaction();
                string config = Path.Combine(repo.CommonDirectory, "config");
                transaction.Reserve(config);
                if (!repo.Configuration.SequenceEqual(repo._layout.PreviewConfig(config).Configuration))
                    throw new GitReferenceConflictException("config");
                repo._refs.StageUpdates(transaction, repo, changes, actor, "push", token,
                    incremental ? ObjectWalk.Targets : ObjectWalk.Reachable);
                if (repo.UpdatesCheckedOutBranch(changes, token))
                {
                    foreach (var result in group) batch.Reject(result.Name, "Branch is checked out.");
                    return;
                }
                transaction.Publish(token);
                foreach (var result in group) batch.Accept(result.Name);
            }
            catch (Exception e) when (e is GitReferenceConflictException or GitLockException)
            {
                foreach (var result in group)
                    batch.Reject(result.Name, e is GitLockException ? "Remote ref locked." : "Remote ref changed.");
            }
        }
    }
}
