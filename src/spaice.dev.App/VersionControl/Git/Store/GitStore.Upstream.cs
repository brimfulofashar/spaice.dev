namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>The name here of what a branch follows, or null.</summary>
    private string? Upstream(string branch)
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
        return destination;
    }

    private static string RequiredValue(GitConfigEntry entry) =>
        entry.Value ?? throw new InvalidDataException("A configuration setting requires a value.");

    private static (string? Remote, List<string> Sources) BranchTracking(
        IReadOnlyList<GitConfigEntry> config, string branch)
    {
        string? remote = null;
        List<string> sources = [];
        foreach (var entry in config)
        {
            if (entry.Section != "branch" || entry.Subsection != branch) continue;
            if (entry.Name == "remote") remote = RequiredValue(entry);
            if (entry.Name == "merge") sources.Add(RequiredValue(entry));
        }
        return (remote, sources);
    }

    private string LookupName(string name)
    {
        if (!name.EndsWith('}')) return name;
        int suffix = name.LastIndexOf("@{", StringComparison.Ordinal);
        if (suffix < 0) return name;
        var token = name.AsSpan(suffix);
        if (!token.Equals("@{upstream}", StringComparison.OrdinalIgnoreCase) &&
            !token.Equals("@{u}", StringComparison.OrdinalIgnoreCase)) return name;
        var branch = name[..suffix];
        if (branch.Length == 0 || branch == "HEAD")
            branch = _refs.HeadBranch() ?? throw new KeyNotFoundException("HEAD is detached.");
        return Upstream(branch) ?? throw new KeyNotFoundException("No upstream mapping for this branch.");
    }
}
