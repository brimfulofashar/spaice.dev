namespace VersionControl.Git;

/// <summary>How to advance a branch during merge.</summary>
internal enum GitMergeMode
{
    /// <summary>Fast-forward when possible and create a merge commit for divergent history.</summary>
    AllowFastForward,
    /// <summary>Refuse divergent history.</summary>
    FastForwardOnly,
    /// <summary>Create a two-parent merge commit even when a fast-forward is possible.</summary>
    NoFastForward
}

/// <summary>The result of a merge or commit replay.</summary>
internal enum GitIntegrationStatus
{
    /// <summary>No update was needed.</summary>
    UpToDate,
    /// <summary>HEAD advanced directly to an existing commit.</summary>
    FastForwarded,
    /// <summary>HEAD moved to the rebase target because every replayed change was empty.</summary>
    RebasedWithoutCommits,
    /// <summary>One or more commits were created.</summary>
    Committed,
    /// <summary>The index contains unresolved stages. Resolve them and continue or abort.</summary>
    Conflicts
}

/// <summary>Reason a three-way merge could not choose a single index entry.</summary>
internal enum GitConflictKind
{
    /// <summary>Both sides changed overlapping lines.</summary>
    Content,
    /// <summary>Binary content or a binary merge driver requires manual resolution.</summary>
    Binary,
    /// <summary>One side removed a file modified by the other.</summary>
    ModifyDelete,
    /// <summary>Incompatible file types or modes, symlinks or gitlinks.</summary>
    Type,
    /// <summary>A rename collided with a deletion, addition or another rename.</summary>
    Rename,
    /// <summary>A file was moved aside to allow a directory of the same name.</summary>
    DirectoryFile
}

/// <summary>One unresolved index path and its three optional entries.</summary>
internal sealed record GitMergeConflict(GitPath Path, GitConflictKind Kind, GitTreeEntry? Base,
    GitTreeEntry? Ours, GitTreeEntry? Theirs);

/// <summary>Current HEAD and any unresolved paths after integration.</summary>
internal sealed record GitIntegrationResult(GitIntegrationStatus Status, ObjectId Head, IReadOnlyList<GitMergeConflict> Conflicts);
