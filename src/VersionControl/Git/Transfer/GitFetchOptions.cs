namespace VersionControl.Git;

/// <summary>Tag selection in addition to the explicit fetch refspecs.</summary>
internal enum GitFetchTags
{
    /// <summary>Follow missing tags on fetched objects or, for complete histories, objects already present.</summary>
    Auto,
    /// <summary>Fetch every advertised tag.</summary>
    All,
    /// <summary>Only fetch tags selected explicitly by a refspec.</summary>
    None
}

/// <summary>Controls a single fetch. Fetching never updates working files.</summary>
internal sealed class GitFetchOptions
{
    /// <summary>Override the remote's configured fetch refspecs for this call.</summary>
    public IReadOnlyList<string>? RefSpecs { get; init; }
    /// <summary>Delete stale refs only in destinations covered by the active refspecs.</summary>
    public bool Prune { get; init; }
    /// <summary>Permit non-fast-forward branch and tag updates.</summary>
    public bool Force { get; init; }
    /// <summary>Additional tag policy. Defaults to following new reachable tags.</summary>
    public GitFetchTags Tags { get; init; }
    /// <summary>Replace this worktree's FETCH_HEAD after a successful transfer.</summary>
    public bool WriteFetchHead { get; init; } = true;
    /// <summary>Fetch only this commit without updating branches or tags.</summary>
    public ObjectId? ExactCommit { get; init; }
    /// <summary>Limit history to this many generations, counting each selected tip as one.</summary>
    public int? Depth { get; init; }
    /// <summary>Extend the current shallow boundaries by this many generations.</summary>
    public int? Deepen { get; init; }
    /// <summary>Retrieve the missing ancestry from a complete source.</summary>
    public bool Unshallow { get; init; }

    internal void Validate(GitObjectFormat format)
    {
        if (!Enum.IsDefined(Tags)) throw new ArgumentOutOfRangeException(nameof(Tags));
        if (Depth is <= 0 || Deepen is <= 0 or int.MaxValue ||
            Depth != null && Deepen != null || Unshallow && (Depth != null || Deepen != null))
            throw new ArgumentException("Select one positive depth, deepen count or unshallow.");
        if (ExactCommit is { } exact && (exact.Format != format || RefSpecs != null || Prune || Tags == GitFetchTags.All))
            throw new ArgumentException("Exact fetch requires one matching commit ID without ref mappings, pruning or all tags.");
    }
}

/// <summary>Outcome of a single successful transfer. FetchHead is the first FETCH_HEAD
/// entry, preferring merge candidates, even when writing the file is disabled.
/// Received bytes count compressed pack bytes.</summary>
internal sealed record GitFetchResult(IReadOnlyList<GitReferenceUpdate> Updates, ObjectId? FetchHead,
    int ReceivedObjects, long ReceivedBytes);

/// <summary>A requested fetch would overwrite a protected destination or could not deliver a requested ref.</summary>
internal sealed class GitFetchRejectedException : InvalidOperationException
{
    internal GitFetchRejectedException(string reason) : base(reason) { }
}
