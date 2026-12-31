namespace VersionControl.Git;

internal static class TextMerge
{
    internal static (byte[] Bytes, bool Conflict) Combine(byte[] original, byte[] ours, byte[] theirs,
        CancellationToken token, bool union = false)
    {
        var basis = new TextLines(original, token);
        var left = new TextLines(ours, token);
        var right = new TextLines(theirs, token);
        var a = MergeDiff.Changes(basis, left, token);
        var b = MergeDiff.Changes(basis, right, token);
        using var output = new MemoryStream();
        int i = 0, j = 0, position = 0;
        TextEdit? pending = null;
        bool conflict = false;
        while (i < a.Count || j < b.Count)
        {
            token.ThrowIfCancellationRequested();
            // Cluster edits touching the same base lines or insertion point.
            int start = Math.Min(i == a.Count ? int.MaxValue : a[i].Start, j == b.Count ? int.MaxValue : b[j].Start);
            int end = start, leftStart = i, rightStart = j;
            while (true)
            {
                if (i < a.Count && a[i].Start <= end) end = Math.Max(end, a[i++].End);
                else if (j < b.Count && b[j].Start <= end) end = Math.Max(end, b[j++].End);
                else break;
            }
            int x = start + Offset(a, leftStart), y = start + Offset(b, rightStart);
            int xEnd = end + Offset(a, i), yEnd = end + Offset(b, j);
            if (i > leftStart && j > rightStart && left.Range(x, xEnd).SequenceEqual(right.Range(y, yEnd)))
                continue;
            if (i == leftStart || j == rightStart)
            {
                FlushConflict();
                // Unchanged lines and our own clean changes come from the left.
                if (i == leftStart)
                {
                    Append(left.Range(position, x));
                    Append(right.Range(y, yEnd));
                    position = xEnd;
                }
                continue;
            }

            // Refine competing changes so shared lines appear once. Git
            // keeps conflicts separated by at most three lines together.
            foreach (var e in MergeDiff.Changes(left.Slice(x, xEnd), right.Slice(y, yEnd), token))
            {
                if (pending is { } prior && x + e.Start - prior.End <= 3)
                    pending = prior with { End = x + e.End, NewEnd = y + e.NewEnd };
                else
                {
                    FlushConflict();
                    pending = new(x + e.Start, x + e.End, y + e.NewStart, y + e.NewEnd);
                }
            }
        }
        FlushConflict();
        Append(left.Range(position, left.Count));
        return (output.ToArray(), conflict);

        static int Offset(List<TextEdit> edits, int count) =>
            count == 0 ? 0 : edits[count - 1].NewEnd - edits[count - 1].End;

        void FlushConflict()
        {
            if (pending is not { } edit) return;
            pending = null;
            Append(left.Range(position, edit.Start));
            position = edit.End;
            var first = left.Range(edit.Start, edit.End);
            var second = right.Range(edit.NewStart, edit.NewEnd);
            bool crlf = UsesCrlf(left, edit.Start) != false && UsesCrlf(right, edit.NewStart) != false &&
                UsesCrlf(basis, 0) == true;
            if (!union)
            {
                conflict = true;
                Append("<<<<<<< HEAD"u8);
                Newline(crlf);
            }
            Append(first);
            if (!first.IsEmpty && first[^1] != '\n') Newline(crlf);
            if (!union)
            {
                Append("======="u8);
                Newline(crlf);
            }
            Append(second);
            if (!union)
            {
                if (!second.IsEmpty && second[^1] != '\n') Newline(crlf);
                Append(">>>>>>> incoming"u8);
                Newline(crlf);
            }
        }

        static bool? UsesCrlf(TextLines lines, int start)
        {
            if (lines.Count == 0) return null;
            int i = Math.Max(0, start - 1);
            if (!lines.Line(i).Span.EndsWith("\n"u8))
            {
                if (i == 0) return null;
                i--;
            }
            return lines.Line(i).Span.EndsWith("\r\n"u8);
        }

        void Newline(bool crlf) => Append(crlf ? "\r\n"u8 : "\n"u8);

        void Append(ReadOnlySpan<byte> bytes)
        {
            if (output.Length + bytes.Length > TextLines.Limit) throw new NotSupportedException("Merged text exceeds 64 MiB.");
            output.Write(bytes);
        }
    }
}
