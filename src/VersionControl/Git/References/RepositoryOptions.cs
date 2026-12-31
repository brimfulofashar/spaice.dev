namespace VersionControl.Git;

/// <summary>Controls repository discovery, reads and reference verification.</summary>
internal sealed class RepositoryOptions
{
    /// <summary>
    /// Use commit objects for ancestry checks, walk the entire excluded
    /// history on a fresh two-dot range,
    /// verify pack index checksums and name ordering, hash every version in a delta chain
    /// and compare every packed reference byte before reusing a parsed table.
    /// By default a short range can probe only the required index entries
    /// and stop at the excluded tip. Lookups can check just the packed
    /// records for the requested names and their neighbors. Tag discovery
    /// can skip loose references outside refs/tags/. On Linux, frequent
    /// lookups may reuse a sorted table for up to one second if the file
    /// and directory metadata match. Full verification detects
    /// in-place edits to refs with preserved timestamps on the next lookup.
    /// It also checks loose objects first and checks index metadata on
    /// every pack scan, including known misses in unchanged directories.
    /// Full verification rejects filesystem links in parent directories
    /// of loose refs. Default lookups follow those links, which can lead
    /// outside the repository. Local ref updates verify the full reachable
    /// history under lock when enabled. By default they verify the new
    /// targets and tag chains. Commit also verifies the new snapshot.
    /// Default fetch and local push can stop at existing objects.
    /// With full verification, fetch walks selected history to shallow
    /// boundaries even on an unchanged poll. Local push checks shared
    /// history on the sender and receiver.
    /// Status and unstaged diff bypass the index shortcut
    /// described by <see cref="VerifyWorktreeContent"/>.
    /// Network pushes with full verification read shared trees and blobs
    /// even when the receiver already has them.
    /// </summary>
    public bool FullVerification { get; init; }

    /// <summary>Always evaluate working file conversions for status and unstaged comparisons.
    /// By default, small files without CRLF and with matching metadata and raw blob IDs
    /// can skip attribute lookup. Both modes read file contents.
    /// <see cref="FullVerification"/> also enables this check.</summary>
    public bool VerifyWorktreeContent { get; init; }

    /// <summary>
    /// Optional user configuration file to read before the repository configuration.
    /// No system or user configuration is read by default.
    /// </summary>
    public string? GlobalConfigPath { get; init; }

    /// <summary>
    /// Follow unconditional include.path directives. Only enable for trusted repositories,
    /// since the repository can name files anywhere on the machine. Conditional includes
    /// are unsupported and will cause opening to fail when this option is enabled.
    /// </summary>
    public bool FollowConfigIncludes { get; init; }
}

/// <summary>A setting in configuration file order. Repeated settings retain all their values.</summary>
/// <param name="Section">Section name, folded to lower case.</param>
/// <param name="Subsection">Case-sensitive subsection name, if present.</param>
/// <param name="Name">Variable name, folded to lower case.</param>
/// <param name="Value">Unescaped value, or null for a variable declared without an equals sign.</param>
internal sealed record GitConfigEntry(string Section, string? Subsection, string Name, string? Value)
{
    // Configuration values and subsection names may contain credentials.
    /// <inheritdoc/>
    public override string ToString() => $"{Section}.{Name}";
}
