namespace VersionControl.Git;

/// <summary>How to integrate the fetched upstream into the current branch.</summary>
internal enum GitPullMode
{
    /// <summary>Advance only if no merge or replay is needed.</summary>
    FastForwardOnly,
    /// <summary>Fast-forward when possible and merge divergent history.</summary>
    Merge,
    /// <summary>Replay local commits onto the selected upstream.</summary>
    Rebase
}

internal sealed partial class GitStore
{
    /// <summary>Fetches the configured upstream and integrates its exact advertised commit.
    /// A failed integration leaves successful fetch results available to the caller.</summary>
    public async Task<GitIntegrationResult> PullAsync(GitIdentity actor, GitPullMode mode,
        GitTransferOptions? transfer = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        cancellationToken.ThrowIfCancellationRequested();
        CheckNoIntegration();
        var before = RequireHead(cancellationToken);
        if (IsBare || before.SymbolicTarget == null || before.Id == null ||
            !before.SymbolicTarget.StartsWith(HeadsPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Pull requires a checked-out local branch.");
        string branch = before.SymbolicTarget[HeadsPrefix.Length..];
        var upstream = FindUpstream(branch) ?? throw new InvalidOperationException("The current branch has no upstream.");
        if (Configuration.Count(e => e.Section == "branch" && e.Subsection == branch && e.Name == "merge") != 1)
            throw new NotSupportedException("Pull requires one upstream.");
        ObjectId target;
        if (upstream.Remote == ".")
            target = upstream.Id ?? throw new KeyNotFoundException("Missing local upstream.");
        else
        {
            if (!upstream.MergeRef.StartsWith(HeadsPrefix, StringComparison.Ordinal))
                throw new NotSupportedException("Pull requires an upstream branch.");
            string spec = upstream.MergeRef;
            if (upstream.TrackingRef is { } destination)
            {
                if (!destination.StartsWith("refs/remotes/", StringComparison.Ordinal))
                    throw new NotSupportedException("Pull requires a remote-tracking destination.");
                spec = $"+{spec}:{destination}";
            }
            var fetch = await FetchAsync(upstream.Remote, actor, new() { RefSpecs = [spec], Tags = GitFetchTags.None },
                transfer, cancellationToken).ConfigureAwait(false);
            target = fetch.FetchHead ?? throw new GitFetchRejectedException("Missing upstream commit.");
        }
        return Integrate(actor, (repo, head) =>
        {
            if (head.Id != before.Id || head.SymbolicTarget != before.SymbolicTarget)
                throw new GitReferenceConflictException("HEAD");
            return mode == GitPullMode.Rebase
                ? repo.PlanRebase(head, target, actor, cancellationToken)
                : repo.PlanMerge(head, target, actor, mode == GitPullMode.FastForwardOnly
                    ? GitMergeMode.FastForwardOnly : GitMergeMode.AllowFastForward, null, cancellationToken);
        }, false, null, cancellationToken);
    }
}
