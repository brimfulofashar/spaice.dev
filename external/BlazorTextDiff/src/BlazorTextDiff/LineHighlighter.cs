using System.Text;
using DiffPlex.DiffBuilder.Model;

namespace BlazorTextDiff;

/// <summary>
/// Splits a changed line into words and runs of like-changed characters, for highlighting.
/// Shared by every renderer so they highlight the same characters.
/// </summary>
internal static class LineHighlighter
{
    internal sealed record HighlightRun(string Text, ChangeType Type)
    {
        public bool IsChanged => Type != ChangeType.Unchanged;
        public string CssClass => $"{Type.ToString().ToLowerInvariant()}-character";
    }

    internal sealed record WordGroup(
        string Text,
        List<HighlightRun> Runs,
        bool HasChanges,
        bool IsFullyChanged,
        ChangeType DominantType)
    {
        public string WordCss => $"{DominantType.ToString().ToLowerInvariant()}-word";
    }

    public static List<WordGroup> GetWords(DiffPiece line)
    {
        var words = new List<WordGroup>();
        var currentPieces = new List<DiffPiece>();
        var currentIsWhitespace = false;

        foreach (var sub in line.SubPieces)
        {
            if (sub.Type == ChangeType.Imaginary) continue;
            if (string.IsNullOrEmpty(sub.Text)) continue;

            var isWhitespace = sub.Text.All(char.IsWhiteSpace);
            // Keep whitespace out of word wrappers, merging only like-styled whitespace.
            if (currentPieces.Count > 0
                && (currentIsWhitespace != isWhitespace
                    || (isWhitespace && currentPieces[^1].Type != sub.Type)))
            {
                words.Add(BuildWord(currentPieces));
                currentPieces.Clear();
            }

            currentPieces.Add(sub);
            currentIsWhitespace = isWhitespace;
        }

        if (currentPieces.Count > 0)
            words.Add(BuildWord(currentPieces));

        return words;
    }

    private static WordGroup BuildWord(List<DiffPiece> pieces)
    {
        var runs = new List<HighlightRun>();
        var runType = pieces[0].Type;
        var runText = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (piece.Type != runType)
            {
                runs.Add(new HighlightRun(runText.ToString(), runType));
                runText.Clear();
                runType = piece.Type;
            }
            runText.Append(piece.Text);
        }
        runs.Add(new HighlightRun(runText.ToString(), runType));

        var text = string.Concat(runs.Select(run => run.Text));
        var changed = runs.Where(run => run.IsChanged).ToList();
        var hasChanges = changed.Count > 0;
        var isFullyChanged = changed.Count == runs.Count;
        var dominantType = changed.FirstOrDefault()?.Type ?? ChangeType.Unchanged;

        return new WordGroup(text, runs, hasChanges, isFullyChanged, dominantType);
    }
}
