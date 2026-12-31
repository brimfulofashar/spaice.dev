namespace VersionControl.Git;

/// <summary>Permit a forced update only if the remote still has this direct object ID.
/// A null ID requires that the destination does not exist.</summary>
internal sealed record GitPushLease(ObjectId? Expected);

/// <summary>One full refs/heads/ or refs/tags/ destination. A null target requests deletion.
/// A lease and an unconditional force are mutually exclusive.</summary>
internal sealed record GitPushUpdate(string Name, ObjectId? Target, bool Force = false, GitPushLease? Lease = null);

/// <summary>Controls publication to a single effective push URL.</summary>
internal sealed class GitPushOptions
{
    /// <summary>Require the remote to support committing all changes in one reference transaction.</summary>
    public bool Atomic { get; init; }
    /// <summary>Zero-based index into GitRemote.PushUrls. Required when more than one URL is configured.</summary>
    public int? DestinationIndex { get; init; }
}

/// <summary>Outcome for one push destination.</summary>
internal enum GitPushStatus
{
    /// <summary>The request may have reached the server. Read remote state before retrying.</summary>
    Unknown,
    /// <summary>The remote already advertised the requested target.</summary>
    UpToDate,
    /// <summary>The remote confirmed the change.</summary>
    Updated,
    /// <summary>A precondition failed or the server rejected the change.</summary>
    Rejected
}

/// <summary>The advertised state, requested state and outcome of one push command.</summary>
internal sealed record GitPushRefResult(string Name, ObjectId? Previous, ObjectId? Target,
    GitPushStatus Status, string? Reason = null);

/// <summary>Per-ref outcomes and the size of the outgoing pack, including its header and trailer.</summary>
internal sealed record GitPushResult(IReadOnlyList<GitPushRefResult> Updates, int PackedObjects, long PackBytes);

internal sealed class PushBatch
{
    private readonly Dictionary<string, GitPushRefResult> _results = new(StringComparer.Ordinal);
    internal IEnumerable<GitPushRefResult> Pending => _results.Values.Where(r => r.Status == GitPushStatus.Unknown);
    internal GitPushResult Result(int objects = 0, long bytes = 0) => new(_results.Values.ToArray(), objects, bytes);

    internal PushBatch(GitStore repo, IReadOnlyList<GitPushUpdate> updates, Dictionary<string, ObjectId> refs,
        CancellationToken token, Func<GitPushUpdate, ObjectId?, string?>? policy = null)
    {
        ArgumentNullException.ThrowIfNull(updates);
        if (updates.Count == 0) throw new ArgumentException("Expected at least one update.", nameof(updates));
        foreach (var update in updates)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(update);
            string name = update.Name;
            ArgumentException.ThrowIfNullOrEmpty(name);
            bool branch = name.StartsWith("refs/heads/", StringComparison.Ordinal);
            if ((!branch && !name.StartsWith("refs/tags/", StringComparison.Ordinal)) ||
                !RefName.IsValid(name) || _results.ContainsKey(name))
                throw new ArgumentException("Expected distinct full branch or tag names.", nameof(updates));
            if (update.Force && update.Lease != null)
                throw new ArgumentException("Force and lease cannot be combined.", nameof(updates));
            if (update.Lease?.Expected is { } expected && expected.Format != repo.Format)
                throw new ArgumentException("Lease object format mismatch.", nameof(updates));
            ObjectId? old = refs.TryGetValue(name, out var value) ? value : null;
            var target = update.Target;
            var result = new GitPushRefResult(name, old, target, GitPushStatus.Unknown);
            _results.Add(name, result);
            if (update.Lease != null && update.Lease.Expected != old)
                Reject(name, "Stale lease.");
            else if (old == target)
                _results[name] = result with { Status = GitPushStatus.UpToDate };
            else if (policy?.Invoke(update, old) is { } reason)
                Reject(name, reason);
            else if (target is { } id)
            {
                using var obj = repo.ReadObject(id, token);
                if (branch && obj.Kind != GitObjectKind.Commit)
                    Reject(name, "A branch requires a commit.");
                else if (old.HasValue && !update.Force && update.Lease == null)
                {
                    if (!branch) Reject(name, "Tag already exists.");
                    else if (!FastForward(repo, old.Value, id, token)) Reject(name, "Non-fast-forward or missing history.");
                }
            }
        }
    }

    internal static bool FastForward(GitStore repo, ObjectId previous, ObjectId target, CancellationToken token)
    {
        try { return repo.IsAncestor(previous, target, token, useCommitGraph: false); }
        catch (Exception e) when (e is GitObjectNotFoundException or ShallowHistoryException) { return false; }
    }

    internal void Reject(string name, string reason) =>
        _results[name] = _results[name] with { Status = GitPushStatus.Rejected, Reason = reason };

    internal void Accept(string name) =>
        _results[name] = _results[name] with { Status = GitPushStatus.Updated };

    internal GitPushRefResult[] Commands(bool atomic)
    {
        if (atomic && _results.Values.Any(r => r.Status == GitPushStatus.Rejected))
            foreach (var other in Pending.ToArray()) Reject(other.Name, "Atomic batch rejected.");
        return Pending.ToArray();
    }
}
