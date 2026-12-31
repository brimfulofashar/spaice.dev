namespace VersionControl.Git;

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
