using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DiffPlex.DiffBuilder.Model;
using System.Globalization;

namespace BlazorTextDiff.Blazonia;

/// <summary>Which text a row shows: both side by side, or one of them in its own pane.</summary>
public enum DiffRowSide
{
    Both,
    Left,
    Right,
}

/// <summary>How the two texts are shown.</summary>
public enum DiffView
{
    /// <summary>The old text on the left and the new on the right, changed lines side by side.</summary>
    SideBySide,

    /// <summary>One column: each change's old lines, then its new lines, between the unchanged lines around them.</summary>
    Inline,
}

/// <summary>What an inline row shows: a line in both texts, only in the old one, or only in the new one.</summary>
public enum InlineKind
{
    Unchanged,
    Deleted,
    Inserted,
}

/// <summary>A line of the inline view, with its number in each text that has it.</summary>
public sealed record InlineLine(DiffPiece Line, int? OldNumber, int? NewNumber, InlineKind Kind)
{
    /// <summary>The kind as BlazorTextDiff's class names spell it: unchanged, deleted or inserted.</summary>
    public string Css => Kind.ToString().ToLowerInvariant();

    /// <summary>The sign before the line: − for removed, + for added.</summary>
    public string Sign => Kind switch { InlineKind.Deleted => "−", InlineKind.Inserted => "+", _ => "" };
}

/// <summary>
/// A row of the diff: the aligned line at <paramref name="LineIndex"/>, a run of hidden lines, or, in the inline
/// view, one line of one text (<paramref name="Inline"/>).
/// </summary>
public sealed record DiffRowItem(int LineIndex, DiffDisplayRow? Hidden, InlineLine? Inline = null)
{
    /// <summary>
    /// The inline view's rows for the side-by-side rows given. Unchanged lines stay one row; each run of changed
    /// lines becomes its old lines, then its new lines. A changed line keeps its word and character highlights, in
    /// the colour of its side: a part changed on both sides counts as removed in the old line and added in the new.
    /// </summary>
    internal static IEnumerable<DiffRowItem> InlineRows(SideBySideDiffModel diff, IEnumerable<DiffRowItem> sideBySide)
    {
        var removed = new List<DiffRowItem>();
        var added = new List<DiffRowItem>();
        foreach (var row in sideBySide)
        {
            var old = row.Hidden is null ? diff.OldText.Lines[row.LineIndex] : null;
            var @new = row.Hidden is null ? diff.NewText.Lines[row.LineIndex] : null;
            if (old is not null && @new is not null && (old.Type != ChangeType.Unchanged || @new.Type != ChangeType.Unchanged))
            {
                if (old.Type != ChangeType.Imaginary)
                    removed.Add(row with { Inline = new InlineLine(Recolour(old, ChangeType.Deleted), old.Position, null, InlineKind.Deleted) });
                if (@new.Type != ChangeType.Imaginary)
                    added.Add(row with { Inline = new InlineLine(Recolour(@new, ChangeType.Inserted), null, @new.Position, InlineKind.Inserted) });
                continue;
            }

            foreach (var change in removed.Concat(added))
                yield return change;
            removed.Clear();
            added.Clear();
            yield return row.Hidden is not null ? row : row with { Inline = new InlineLine(@new!, old!.Position, @new!.Position, InlineKind.Unchanged) };
        }
        foreach (var change in removed.Concat(added))
            yield return change;
    }

    /// <summary>A copy of the line whose changed parts are all <paramref name="type"/>.</summary>
    private static DiffPiece Recolour(DiffPiece piece, ChangeType type)
    {
        var copy = new DiffPiece(piece.Text, piece.Type is ChangeType.Unchanged or ChangeType.Imaginary ? piece.Type : type, piece.Position);
        if (piece.SubPieces is { Count: > 0 } subs)
            copy.SubPieces = subs.Select(p => Recolour(p, type)).ToList();
        return copy;
    }
}

/// <summary>
/// Column widths shared by every row, so the two sides line up without a table. In nonwrapping mode each
/// text column is at least as wide as its longest line, so both panes scroll sideways together.
/// </summary>
/// <remarks>In the inline view the columns are the old number, the new number, the sign and the text, whose width is <see cref="LeftTextWidth"/>.</remarks>
public sealed record DiffRowLayout(string Columns, double LeftTextWidth, double RightTextWidth, bool Wrap, bool Inline = false)
{
    public static readonly DiffRowLayout Empty = new("Auto,*,Auto,*", 0, 0, true);

    /// <summary>The columns of one side's row: its line number and its text.</summary>
    public string SideColumns => string.Join(',', Columns.Split(',').Take(2));

    private const double CellPadding = 8 * 2 + 3 + 2;

    internal static DiffRowLayout For(SideBySideDiffModel diff, bool wrap, bool inline = false)
    {
        var digits = Math.Max(diff.OldText.Lines.Count, diff.NewText.Lines.Count).ToString(CultureInfo.InvariantCulture).Length;
        var number = Math.Ceiling(digits * CharWidth("TextDiffLineNumberFontSize", 11) + CellPadding + 1).ToString(CultureInfo.InvariantCulture);
        var width = CharWidth("TextDiffFontSize", 12);
        if (inline)
        {
            var sign = Math.Ceiling(width + 8).ToString(CultureInfo.InvariantCulture);
            var columns = $"{number},{number},{sign},*";
            var text = wrap ? 0 : Math.Max(TextWidth(diff.OldText, width), TextWidth(diff.NewText, width));
            return new DiffRowLayout(columns, text, 0, wrap, Inline: true);
        }

        var sideColumns = $"{number},*,{number},*";
        if (wrap)
            return new DiffRowLayout(sideColumns, 0, 0, true);
        return new DiffRowLayout(sideColumns, TextWidth(diff.OldText, width), TextWidth(diff.NewText, width), false);
    }

    private static double TextWidth(DiffPaneModel pane, double charWidth)
    {
        var longest = 0;
        foreach (var line in pane.Lines)
        {
            var text = line.Text ?? string.Empty;
            var length = text.Length + text.Count(c => c == '\t') * 3;
            longest = Math.Max(longest, length);
        }
        return Math.Ceiling(longest * charWidth + CellPadding);
    }

    // The diff font is monospaced, so one character's width gives every line's.
    private static double CharWidth(string sizeKey, double fallbackSize)
    {
        var app = Application.Current;
        var family = app?.TryFindResource("TextDiffFontFamily", app.ActualThemeVariant, out var f) == true && f is FontFamily ff ? ff : FontFamily.Default;
        var size = app?.TryFindResource(sizeKey, app.ActualThemeVariant, out var s) == true && s is double d ? d : fallbackSize;
        var text = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family), size, null);
        return text.WidthIncludingTrailingWhitespace / 10;
    }
}
