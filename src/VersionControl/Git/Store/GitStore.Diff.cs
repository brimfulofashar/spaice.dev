namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Compares committed file contents, reusing the path and rename selection from Compare.
    /// Uses raw bytes and the first 8,000 bytes for NUL detection. Never executes diff drivers.</summary>
    public IEnumerable<GitPatch> Diff(ObjectId? oldCommitId, ObjectId newCommitId, GitCompareOptions? options = null,
        int contextLines = 3, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contextLines);
        foreach (var change in Compare(oldCommitId, newCommitId, options, cancellationToken))
            yield return Patch(change, contextLines, cancellationToken);
    }

    /// <summary>Returns patches for resolved entries changed between HEAD and the index.</summary>
    public IEnumerable<GitPatch> DiffStaged(int contextLines = 3, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contextLines);
        foreach (var change in CompareStaged(cancellationToken)) yield return Patch(change, contextLines, cancellationToken);
    }

    /// <summary>Compares working files with their resolved index entries using canonical bytes.
    /// Excludes untracked files and never stores unstaged content in the repository.</summary>
    /// <remarks>Set ignoreCrAtEol to ignore a CR immediately before LF when comparing text lines.
    /// A missing final newline remains significant.</remarks>
    public IEnumerable<GitPatch> DiffUnstaged(int contextLines = 3, bool ignoreCrAtEol = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contextLines);
        foreach (var (change, before, after) in UnstagedContent(ignoreCrAtEol, cancellationToken))
            yield return Patch(change, before, after, contextLines, ignoreCrAtEol, cancellationToken);
    }

    private IEnumerable<(GitChange Change, byte[] Before, byte[] After)> UnstagedContent(bool ignoreCrAtEol,
        CancellationToken token)
    {
        var files = ResolvedWorktree(token);
        byte[]? content = null;
        foreach (var change in files.Changes(inspect: s => content = PatchBytes(s, token)))
        {
            var before = ContentBytes(change.Before, token, binaryPrefixOnly: true);
            var after = content ?? (change.After == null ? [] : before);
            content = null;
            if (ignoreCrAtEol && change.Before?.Mode == change.After?.Mode &&
                !TextLines.Binary(before) && !TextLines.Binary(after) && TextLines.EqualIgnoringCr(before, after, token))
                continue;
            yield return (change, before, after);
        }
    }

    private byte[] ContentBytes(GitTreeEntry? file, CancellationToken token, bool binaryPrefixOnly = false)
    {
        if (file is not { } entry) return [];
        if (entry.Mode == GitFileMode.GitLink) return HeaderEncoding.GetBytes($"Subproject commit {entry.Id}\n");
        using var stream = OpenBlob(entry.Id, token);
        return binaryPrefixOnly ? PatchBytes(stream, token) : TextBytes(stream, token);
    }

    private static byte[] PatchBytes(Stream stream, CancellationToken token)
    {
        if (stream.Length > TextLines.BinaryProbe)
        {
            Span<byte> prefix = stackalloc byte[TextLines.BinaryProbe];
            stream.ReadExactly(prefix);
            if (TextLines.Binary(prefix)) return prefix.ToArray();
            stream.Position = 0;
        }
        return TextBytes(stream, token);
    }

    private static byte[] TextBytes(Stream stream, CancellationToken token)
    {
        if (stream.Length > TextLines.Limit) throw new NotSupportedException("Text input exceeds 64 MiB.");
        var bytes = new byte[stream.Length];
        for (int i = 0; i < bytes.Length; i += 65536)
        {
            token.ThrowIfCancellationRequested();
            stream.ReadExactly(bytes.AsSpan(i, Math.Min(bytes.Length - i, 65536)));
        }
        return bytes;
    }

    private GitPatch Patch(GitChange change, int context, CancellationToken token)
    {
        var before = ContentBytes(change.Before, token, binaryPrefixOnly: true);
        var after = change.After?.Id == change.Before?.Id ? before : ContentBytes(change.After, token, binaryPrefixOnly: true);
        return Patch(change, before, after, context, false, token);
    }

    private static GitPatch Patch(GitChange change, byte[] before, byte[] after, int context, bool ignoreCrAtEol,
        CancellationToken token)
    {
        if (TextLines.Binary(before) || TextLines.Binary(after)) return new(change, true, null, null, []);
        var left = new TextLines(before, token);
        var right = new TextLines(after, token);
        var edits = left.Changes(right, token, ignoreCrAtEol);
        var hunks = new List<GitHunk>();
        int added = 0, deleted = 0;
        int blank = right.Count;
        if (edits.Count > 0 && edits[^1].NewEnd == right.Count)
            while (blank > 0 && IsBlank(right.Line(blank - 1).Span)) blank--;

        for (int i = 0; i < edits.Count;)
        {
            var first = edits[i];
            int leading = Math.Min(context, first.Start);
            int start = first.Start - leading, nextStart = first.NewStart - leading;
            int x = start, y = nextStart;
            var lines = new List<GitDiffLine>();
            do
            {
                var edit = edits[i++];
                Context(edit.Start);
                while (x < edit.End)
                {
                    token.ThrowIfCancellationRequested();
                    lines.Add(new(x + 1, null, left.Line(x), GitWhitespaceIssue.None));
                    x++;
                    deleted++;
                }
                while (y < edit.NewEnd)
                {
                    token.ThrowIfCancellationRequested();
                    var line = right.Line(y);
                    lines.Add(new(null, y + 1, line, Whitespace(line.Span, y >= blank)));
                    y++;
                    added++;
                }
            } while (i < edits.Count && edits[i].Start - x <= 2L * context);
            Context(x + Math.Min(context, left.Count - x));
            hunks.Add(new(x == start ? start : start + 1, x - start,
                y == nextStart ? nextStart : nextStart + 1, y - nextStart, lines.AsReadOnly()));

            void Context(int end)
            {
                while (x < end)
                {
                    token.ThrowIfCancellationRequested();
                    lines.Add(new(x + 1, y + 1, left.Line(x), GitWhitespaceIssue.None));
                    x++;
                    y++;
                }
            }
        }
        return new(change, false, added, deleted, hunks.AsReadOnly());
    }

    private static bool IsBlank(ReadOnlySpan<byte> line) => line.Trim(" \t\r\n"u8).IsEmpty;

    private static GitWhitespaceIssue Whitespace(ReadOnlySpan<byte> line, bool finalBlank)
    {
        var issue = finalBlank ? GitWhitespaceIssue.BlankAtEnd : GitWhitespaceIssue.None;
        if (line.EndsWith("\n"u8)) line = line[..^1];
        if (!line.IsEmpty && line[^1] is 32 or 9 or 13) issue |= GitWhitespaceIssue.TrailingWhitespace;
        for (int i = 0; i < line.Length && line[i] is 32 or 9; i++)
            if (line[i] == 9 && i > 0 && line[i - 1] == 32)
                return issue | GitWhitespaceIssue.SpaceBeforeTab;
        return issue;
    }
}
