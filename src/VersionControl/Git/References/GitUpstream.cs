namespace VersionControl.Git;

/// <summary>A branch's configured upstream and its current local state.</summary>
/// <param name="Branch">Short local branch name.</param>
/// <param name="Remote">Remote name, or "." for local tracking.</param>
/// <param name="MergeRef">First configured merge source on the remote.</param>
/// <param name="TrackingRef">Full local destination, or null if no fetch refspec maps this source.</param>
/// <param name="Id">Current destination ID, or null if unmapped, pruned or unborn.</param>
internal sealed record GitUpstream(string Branch, string Remote, string MergeRef, string? TrackingRef, ObjectId? Id)
{
    // A configured remote can itself be a URL.
    /// <inheritdoc/>
    public override string ToString() => Branch;
}
