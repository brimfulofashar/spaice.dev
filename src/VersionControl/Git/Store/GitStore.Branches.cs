namespace VersionControl.Git;

internal sealed partial class GitStore
{
    private const string HeadsPrefix = "refs/heads/";

    private static string ShortRef(string prefix, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        string full = prefix + name;
        if (name.StartsWith('-') || name == "HEAD" || !RefName.IsValid(full))
            throw new ArgumentException("Expected a valid short reference name.", nameof(name));
        return full;
    }

    /// <summary>Lists local branches by full reference name.</summary>
    public IEnumerable<GitReference> EnumerateBranches(CancellationToken cancellationToken = default) =>
        EnumerateReferences(cancellationToken).Where(r => r.Name.StartsWith(HeadsPrefix, StringComparison.Ordinal));

    /// <summary>Creates a branch at a commit without switching the working tree.</summary>
    public void CreateBranch(string name, ObjectId commit, GitIdentity actor, CancellationToken cancellationToken = default)
    {
        string full = ShortRef(HeadsPrefix, name);
        CheckOtherWorktrees(full, cancellationToken);
        UpdateReferences([new(full, null, new(commit))], actor, $"branch: Created from {commit}", cancellationToken);
    }

    /// <summary>Renames a local branch, its reflog and local settings. Retargets HEAD when checked out here.</summary>
    public void RenameBranch(string name, string newName, GitIdentity actor, CancellationToken cancellationToken = default) =>
        ChangeBranch(name, ShortRef(HeadsPrefix, newName), actor, false, cancellationToken);

    /// <summary>Deletes an inactive local branch. Without force it must be merged into its upstream or HEAD.</summary>
    public void DeleteBranch(string name, GitIdentity actor, bool force = false, CancellationToken cancellationToken = default) =>
        ChangeBranch(name, null, actor, force, cancellationToken);

    private void ChangeBranch(string name, string? destination, GitIdentity actor, bool force, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        token.ThrowIfCancellationRequested();
        string source = ShortRef(HeadsPrefix, name);
        using var transaction = new MetadataTransaction();
        string config = Path.Combine(CommonDirectory, "config");
        transaction.Reserve(config);
        var repo = new GitStore(_layout.PreviewConfig(config));
        var branch = repo.FindReference(source, token) ?? throw new KeyNotFoundException("Missing local branch.");
        if (branch.SymbolicTarget != null || branch.Id == null)
            throw new NotSupportedException("Expected a direct local branch.");
        var head = repo.RequireHead(token);
        bool current = head.SymbolicTarget == source;
        if (current) CheckNoIntegration();
        if (destination == null && current) throw new InvalidOperationException("Cannot delete the current branch.");
        repo.CheckOtherWorktrees(source, token);
        var changes = new List<GitReferenceUpdate> { new(source, branch.Value, null) };
        if (destination != null)
        {
            repo.CheckOtherWorktrees(destination, token);
            changes.Add(new(destination, null, branch.Value));
        }
        else if (!force)
        {
            var upstream = repo.FindUpstream(name);
            var merged = upstream?.Id ?? head.Id;
            if (merged == null || !repo.IsAncestor(branch.Id.Value, merged.Value, token, useCommitGraph: false))
                throw new InvalidOperationException("The branch is not fully merged.");
            string? checkedRef = upstream?.Id != null ? upstream.TrackingRef : head.SymbolicTarget;
            if (checkedRef != null && checkedRef != source)
                changes.Add(new(checkedRef, new(merged.Value), new(merged.Value)));
        }
        changes.Add(new("HEAD", head.Value, current ? new(destination!) : head.Value));
        var edit = new GitConfigEdit(config);
        var local = edit.Entries.Where(e => e.Section == "branch" && e.Subsection == name).ToArray();
        if (!local.SequenceEqual(repo.Configuration.Where(e => e.Section == "branch" && e.Subsection == name)))
            throw new NotSupportedException("Branch settings outside the local config cannot be moved.");
        string? next = destination?[HeadsPrefix.Length..];
        if (next != null && repo.Configuration.Any(e => e.Section == "branch" && e.Subsection == next))
            throw new InvalidOperationException("Destination branch already has configuration.");
        RepositoryLayout? preview = null;
        if (local.Length > 0)
        {
            edit.Remove(e => e.Section == "branch" && e.Subsection == name);
            if (next != null)
                foreach (var e in local) edit.Add(e with { Subsection = next });
            transaction.Stage(config, s => s.Write(edit.Encode()), token);
            preview = _layout.PreviewConfig(transaction.StagedPath(config));
        }
        string message = destination == null ? $"branch: deleted {source}" : $"Branch: renamed {source} to {destination}";
        repo._refs.StageUpdates(transaction, repo, changes, actor, message, token,
            rename: destination == null ? null : (source, destination));
        if (preview == null) transaction.Publish(token);
        else _layout.PublishConfig(() => transaction.Publish(token), preview);
    }
}
