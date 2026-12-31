namespace VersionControl.Git;

// Git's ort strategy uses histogram matching for merges. Which occurrence
// of a repeated line is kept determines whether concurrent edits overlap.
internal static class MergeDiff
{
    private static readonly IEqualityComparer<ReadOnlyMemory<byte>> Lines =
        EqualityComparer<ReadOnlyMemory<byte>>.Create((a, b) => a.Span.SequenceEqual(b.Span), line =>
        {
            var hash = new HashCode();
            hash.AddBytes(line.Span);
            return hash.ToHashCode();
        });

    internal static List<TextEdit> Changes(TextLines left, TextLines right, CancellationToken token)
    {
        // Count removed and inserted lines at each gap between matching
        // lines. The gap numbers stay synchronized when either side slides.
        int capacity = Math.Min(left.Count, right.Count) + 1;
        int[] removed = new int[capacity], added = new int[capacity], next = new int[left.Count];
        var pending = new Stack<TextEdit>();
        pending.Push(new(0, left.Count, 0, right.Count));
        int deleted = 0;
        long budget = 64L * (left.Count + right.Count);
        while (pending.TryPop(out var range))
        {
            token.ThrowIfCancellationRequested();
            if (range.Start < range.End && range.NewStart < range.NewEnd)
            {
                budget -= range.End - range.Start + range.NewEnd - range.NewStart;
                if (budget < 0) throw new NotSupportedException("Merge exceeds the line matching limit.");
                var match = Anchor(left, right, range, next, token, out bool repetitive);
                if (repetitive)
                {
                    var a = left.Slice(range.Start, range.End);
                    var b = right.Slice(range.NewStart, range.NewEnd);
                    foreach (var e in a.Changes(b, token))
                        Record(range.Start + e.Start, e.End - e.Start, e.NewEnd - e.NewStart);
                    continue;
                }
                if (match.End > match.Start)
                {
                    pending.Push(new(match.End, range.End, match.NewEnd, range.NewEnd));
                    pending.Push(new(range.Start, match.Start, range.NewStart, match.NewStart));
                    continue;
                }
            }
            Record(range.Start, range.End - range.Start, range.NewEnd - range.NewStart);
        }

        int last = left.Count - deleted;
        var shifted = new bool[last + 1];
        Compact(left, removed, added, last, shifted, token);
        Compact(right, added, removed, last, shifted, token);
        var edits = new List<TextEdit>();
        int x = 0, y = 0;
        for (int i = 0; i <= last; i++)
        {
            // Sliding can bring previously separate matching lines into
            // the same replacement. Recover them before testing overlap.
            if (removed[i] != 0 && added[i] != 0 && shifted[i])
            {
                var old = left.Slice(x, x + removed[i]);
                var replacement = right.Slice(y, y + added[i]);
                foreach (var e in old.Changes(replacement, token))
                    edits.Add(new(x + e.Start, x + e.End, y + e.NewStart, y + e.NewEnd));
            }
            else if (removed[i] != 0 || added[i] != 0)
                edits.Add(new(x, x + removed[i], y, y + added[i]));
            x += removed[i] + 1;
            y += added[i] + 1;
        }
        return edits;

        void Record(int start, int count, int replacement)
        {
            removed[start - deleted] = count;
            added[start - deleted] = replacement;
            deleted += count;
        }
    }

    // Prefer long runs containing a rare line. Fall back to the bounded
    // Myers search if every common line is too frequent to index cheaply.
    private static TextEdit Anchor(TextLines left, TextLines right, TextEdit range, int[] next,
        CancellationToken token, out bool repetitive)
    {
        var index = new Dictionary<ReadOnlyMemory<byte>, (int First, int Count)>(Lines);
        for (int a = range.End - 1; a >= range.Start; a--)
        {
            token.ThrowIfCancellationRequested();
            var line = left.Line(a);
            var prior = index.GetValueOrDefault(line);
            next[a] = prior.Count == 0 ? range.End : prior.First;
            index[line] = (a, prior.Count + 1);
        }

        TextEdit best = default;
        int frequency = 65;
        bool common = false;
        for (int b = range.NewStart, resume; b < range.NewEnd; b = resume)
        {
            token.ThrowIfCancellationRequested();
            resume = b + 1;
            if (!index.TryGetValue(right.Line(b), out var hit)) continue;
            common = true;
            if (hit.Count > frequency) continue;
            for (int a = hit.First; a < range.End;)
            {
                int start = a, end = a + 1, offset = b - a, rare = hit.Count;
                while (start > range.Start && start + offset > range.NewStart && Same(start - 1)) start--;
                while (end < range.End && end + offset < range.NewEnd && Same(end)) end++;
                if (rare < frequency || end - start > best.End - best.Start)
                {
                    best = new(start, end, start + offset, end + offset);
                    frequency = rare;
                }
                resume = Math.Max(resume, end + offset);
                while (a < end) a = next[a];

                bool Same(int i)
                {
                    token.ThrowIfCancellationRequested();
                    var line = left.Line(i);
                    if (!line.Span.SequenceEqual(right.Line(i + offset).Span)) return false;
                    if (rare > 1) rare = Math.Min(rare, index[line].Count);
                    return true;
                }
            }
        }
        repetitive = common && frequency > 64;
        return best;
    }

    // Slide across equal lines to coalesce neighboring changes. Prefer
    // the last placement aligned with an edit on the opposite side.
    private static void Compact(TextLines lines, int[] groups, int[] other, int last, bool[] shifted, CancellationToken token)
    {
        int skipped = 0;
        for (int i = 0; i <= last; i++)
        {
            if (groups[i] == 0) continue;
            int original = i, size = groups[i], earliest, prior;
            int originalSize = size;
            groups[i] = 0;
            do
            {
                prior = size;
                while (i > 0 && Equal(i + skipped - 1, size))
                {
                    int joined = groups[--i];
                    groups[i] = 0;
                    size += joined;
                    skipped -= joined;
                }
                earliest = i;
                while (i < last && Equal(i + skipped, size))
                {
                    size += groups[++i];
                    groups[i] = 0;
                }
            } while (size != prior);

            for (int j = i; j >= earliest; j--)
                if (other[j] != 0) { i = j; break; }
            if (i != original || size != originalSize) shifted[i] = true;
            groups[i] = size;
            skipped += size;
        }

        bool Equal(int start, int length)
        {
            token.ThrowIfCancellationRequested();
            return lines.Line(start).Span.SequenceEqual(lines.Line(start + length).Span);
        }
    }
}
