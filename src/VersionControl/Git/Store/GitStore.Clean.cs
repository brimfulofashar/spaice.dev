namespace VersionControl.Git;

/// <summary>Cleaning is a dry run unless Delete is set. Each additional scope is opt-in.</summary>
internal sealed class GitCleanOptions
{
    /// <summary>Actually delete the selected paths.</summary>
    public bool Delete { get; init; }
    /// <summary>Descend into untracked directories and remove them when empty.</summary>
    public bool Directories { get; init; }
    /// <summary>Also select ignored files.</summary>
    public bool IncludeIgnored { get; init; }
    /// <summary>Required for deletion in a clone. Must equal the current effective origin URL.</summary>
    public string? ExpectedOrigin { get; init; }
}

/// <summary>A worktree write failed after modifying one or more paths. Inspect the worktree before retrying.</summary>
internal sealed class GitWorktreeException : IOException
{
    internal GitWorktreeException(List<GitPath> changed, Exception cause)
        : base("The working tree was partially updated. Inspect changed paths before retrying.", cause) =>
        ChangedPaths = changed.AsReadOnly();

    /// <summary>Paths modified in operation order. The last write may be incomplete.</summary>
    public IReadOnlyList<GitPath> ChangedPaths { get; }
}

internal sealed partial class GitStore
{
    /// <summary>Lists untracked paths in removal order, optionally deleting them.
    /// Always protects Git metadata, gitlinks and nested repositories.</summary>
    public IReadOnlyList<GitPath> Clean(GitCleanOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new();
        string config = Path.Combine(CommonDirectory, "config");
        using var configLock = options.Delete ? new GitLockFile(config) : null;
        var current = WorkingCopy(options.Delete, options.ExpectedOrigin);
        string index = Path.Combine(GitDirectory, "index");
        using var indexLock = options.Delete ? new GitLockFile(index) : null;
        var paths = new WorktreePaths(current);
        var (tracked, _) = ReadForScan(paths,
            resolvedOnly: false, useStats: false, cancellationToken);
        var scan = new UntrackedScan(current, paths, tracked, options);
        var selected = scan.Entries(cancellationToken);
        if (!options.Delete) return selected.Select(item => item.Path).ToArray();
        var changed = new List<GitPath>(selected.Count);
        try
        {
            string? parent = null;
            foreach (var item in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = item.Path.ToString();
                // The scan visits siblings together. Check for nested repositories
                // once per group, but rule out symlink substitutions on every path.
                int slash = name.LastIndexOf('/');
                bool changedDirectory = slash >= 0 && !name.AsSpan(0, slash).SequenceEqual(parent);
                paths.CheckParents(name, checkNested: changedDirectory);
                if (changedDirectory) parent = name[..slash];
                var state = paths.Kind(name);
                if (state != item.Kind) throw new IOException("An untracked path changed during the scan.");
                paths.Delete(name, state);
                changed.Add(item.Path);
            }
        }
        catch (Exception error) when (changed.Count > 0) { throw new GitWorktreeException(changed, error); }
        return changed.AsReadOnly();
    }

    private GitStore WorkingCopy(bool destructive, string? expectedOrigin)
    {
        if (IsBare) throw new InvalidOperationException("A working tree is required.");
        var layout = _layout.PreviewConfig(Path.Combine(CommonDirectory, "config"));
        // PreviewConfig checks the store and format. Share verified trees
        // and pack indexes, but reopen packs and recheck index metadata.
        var current = new GitStore(layout, clock: null, reuse: layout.FullVerification ? null : this);
        if (destructive)
        {
            var remote = current.FindRemote("origin");
            if (expectedOrigin == null
                ? remote != null || FindRemote("origin") != null
                : remote?.FetchUrls is not [var url] || url.Length == 0 || !url.Equals(expectedOrigin, StringComparison.Ordinal))
                throw new InvalidOperationException("The expected origin is absent, ambiguous or does not match.");
        }
        return current;
    }
}
