namespace VersionControl.Git;

/// <summary>Whitespace diagnostics on an added line.</summary>
[Flags]
internal enum GitWhitespaceIssue
{
    /// <summary>No issue.</summary>
    None = 0,
    /// <summary>Space, tab or carriage return at the end of the line.</summary>
    TrailingWhitespace = 1,
    /// <summary>A space before a tab in the leading indentation.</summary>
    SpaceBeforeTab = 2,
    /// <summary>A newly added blank line at the end of the file.</summary>
    BlankAtEnd = 4
}

/// <summary>Exact line bytes including any final LF. One-based line numbers are null on an absent side.</summary>
internal readonly record struct GitDiffLine(int? OldLine, int? NewLine, ReadOnlyMemory<byte> Bytes, GitWhitespaceIssue Issues);

/// <summary>Unified diff coordinates. A zero-length range starts at the preceding line number.</summary>
internal sealed record GitHunk(int OldStart, int OldCount, int NewStart, int NewCount, IReadOnlyList<GitDiffLine> Lines);

/// <summary>One changed path or move with line counts and text hunks. Binary changes have no line counts.</summary>
internal sealed record GitPatch(GitChange Change, bool IsBinary, int? Additions, int? Deletions, IReadOnlyList<GitHunk> Hunks);

/// <summary>Totals across a sequence of patches. Line counts include only text files.</summary>
internal readonly record struct GitDiffStat(int Files, int BinaryFiles, long Additions, long Deletions)
{
    /// <summary>Consumes patches once without retaining their hunks.</summary>
    public static GitDiffStat Summarize(IEnumerable<GitPatch> patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        int files = 0, binary = 0;
        long additions = 0, deletions = 0;
        foreach (var patch in patches)
        {
            files++;
            if (patch.IsBinary) binary++;
            additions += patch.Additions ?? 0;
            deletions += patch.Deletions ?? 0;
        }
        return new(files, binary, additions, deletions);
    }
}
