using DiffPlex;
using DiffPlex.Chunkers;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace BlazorTextDiff;

/// <summary>
/// The comparison and line folding behind <c>TextDiff</c>, kept apart from the markup so that
/// other renderers (such as BlazorTextDiff.Blazonia) draw exactly the same diff.
/// </summary>
internal static class DiffComputation
{
    /// <summary>Compares two texts line by line, with per-character pieces for changed lines. Null when both are empty.</summary>
    public static SideBySideDiffModel? Compare(string oldText, string newText, bool ignoreCase, bool ignoreWhiteSpace)
    {
        if (oldText.Length == 0 && newText.Length == 0)
            return null;

        // Always use CharacterChunker for precise per-character highlighting.
        // ignoreWhiteSpace is NOT passed to DiffPlex because CharacterChunker
        // treats each space as a distinct character and the flag can't suppress
        // those diffs. Instead we post-process to remove whitespace-only changes.
        var diff = SideBySideDiffBuilder.Diff(
            new Differ(),
            oldText,
            newText,
            false,
            ignoreCase,
            LineChunker.Instance,
            CharacterChunker.Instance);

        if (ignoreWhiteSpace)
        {
            DowngradeWhitespaceOnlyChanges(diff.OldText);
            DowngradeWhitespaceOnlyChanges(diff.NewText);
        }

        return diff;
    }

    /// <summary>Which aligned lines are shown: the changed ones and up to <paramref name="contextLines"/> on each side.</summary>
    public static bool[] VisibleLines(SideBySideDiffModel diff, int contextLines)
    {
        var count = diff.OldText.Lines.Count;
        var visibleLines = new bool[count];
        var lastChange = -1;

        // Two linear passes avoid repeatedly scanning overlapping context ranges.
        for (var i = 0; i < count; i++)
        {
            if (IsChangedRow(i))
                lastChange = i;
            visibleLines[i] = lastChange >= 0 && i - lastChange <= contextLines;
        }

        var nextChange = -1;
        for (var i = count - 1; i >= 0; i--)
        {
            if (IsChangedRow(i))
                nextChange = i;
            if (nextChange >= 0 && nextChange - i <= contextLines)
                visibleLines[i] = true;
        }

        return visibleLines;

        bool IsChangedRow(int index) =>
            diff.OldText.Lines[index].Type != ChangeType.Unchanged
            || diff.NewText.Lines[index].Type != ChangeType.Unchanged;
    }

    /// <summary>One row per visible line, and one summary row per run of hidden lines.</summary>
    public static List<DiffDisplayRow> BuildDisplayRows(bool[] visibility)
    {
        var rows = new List<DiffDisplayRow>();
        for (var i = 0; i < visibility.Length;)
        {
            if (visibility[i])
            {
                rows.Add(new DiffDisplayRow(i));
                i++;
                continue;
            }

            var start = i;
            while (i < visibility.Length && !visibility[i])
                i++;
            rows.Add(new DiffDisplayRow(start, i - start));
        }
        return rows;
    }

    /// <summary>
    /// For lines whose only sub-piece changes are whitespace characters,
    /// downgrade them to Unchanged so they don't show as modified.
    /// Lines with any non-whitespace character changes keep full highlighting.
    /// </summary>
    private static void DowngradeWhitespaceOnlyChanges(DiffPaneModel pane)
    {
        foreach (var line in pane.Lines)
        {
            if (line.Type is not (ChangeType.Modified or ChangeType.Inserted or ChangeType.Deleted))
                continue;
            if (line.SubPieces is null || line.SubPieces.Count == 0)
                continue;

            bool hasNonWhitespaceChange = false;
            foreach (var sub in line.SubPieces)
            {
                if (sub.Type != ChangeType.Unchanged && sub.Type != ChangeType.Imaginary
                    && !string.IsNullOrEmpty(sub.Text) && !sub.Text.All(char.IsWhiteSpace))
                {
                    hasNonWhitespaceChange = true;
                    break;
                }
            }

            if (!hasNonWhitespaceChange)
            {
                line.Type = ChangeType.Unchanged;
                line.SubPieces.Clear();
            }
        }
    }
}
