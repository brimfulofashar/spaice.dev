namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Looks up tracking for a short branch name, or the current branch if omitted.
    /// Returns null for a detached HEAD or absent tracking configuration.</summary>
    public GitUpstream? FindUpstream(string? branch = null)
    {
        if (branch is null || branch == "HEAD") branch = _refs.HeadBranch();
        if (branch is null || Upstream(branch) is not { } upstream) return null;
        return upstream.TrackingRef is { } name ? upstream with { Id = FindReference(name)?.Id } : upstream;
    }

    private GitUpstream? Upstream(string branch)
    {
        if (!RefName.IsValid("refs/heads/" + branch))
            throw new ArgumentException("Expected a branch name.", nameof(branch));
        var config = Configuration;
        var (remote, merges) = BranchTracking(config, branch);
        string? merge = merges.FirstOrDefault();
        if (remote is null || merge is null) return null;
        if (!RefName.IsValid(merge) || remote.Length == 0)
            throw new InvalidDataException("Invalid branch tracking configuration.");

        string? destination = null;
        if (remote == ".")
        {
            destination = merge.StartsWith("refs/", StringComparison.Ordinal) ? merge : "refs/heads/" + merge;
        }
        else
        {
            foreach (var entry in config)
            {
                if (entry.Section != "remote" || entry.Subsection != remote || entry.Name != "fetch") continue;
                var spec = FetchRefSpec.Parse(RequiredValue(entry));
                destination ??= spec.Map(merge);
            }
        }
        if (destination != null) RefName.FromStorage(destination);
        return new GitUpstream(branch, remote, merge, destination, null);
    }

    internal (string? Remote, List<string> Sources) FetchTracking() =>
        BranchTracking(Configuration, _refs.HeadBranch());

    private static (string? Remote, List<string> Sources) BranchTracking(
        IReadOnlyList<GitConfigEntry> config, string? branch)
    {
        string? remote = null;
        List<string> sources = [];
        if (branch != null)
            foreach (var entry in config)
            {
                if (entry.Section != "branch" || entry.Subsection != branch) continue;
                if (entry.Name == "remote") remote = RequiredValue(entry);
                if (entry.Name == "merge") sources.Add(RequiredValue(entry));
            }
        return (remote, sources);
    }

    private string LookupName(string name, ref string? headBranch)
    {
        if (!name.EndsWith('}')) return name;
        int suffix = name.LastIndexOf("@{", StringComparison.Ordinal);
        if (suffix < 0) return name;
        var token = name.AsSpan(suffix);
        if (!token.Equals("@{upstream}", StringComparison.OrdinalIgnoreCase) &&
            !token.Equals("@{u}", StringComparison.OrdinalIgnoreCase)) return name;
        var branch = name[..suffix];
        if (branch.Length == 0 || branch == "HEAD")
            branch = headBranch ??= _refs.HeadBranch() ?? throw new KeyNotFoundException("HEAD is detached.");
        return Upstream(branch)?.TrackingRef ?? throw new KeyNotFoundException("No upstream mapping for this branch.");
    }
}
