namespace VersionControl.Git;

// Half-open line ranges. The unchanged intervals between edits have the
// same length and bytes on both sides.
internal readonly record struct TextEdit(int Start, int End, int NewStart, int NewEnd);

internal sealed class TextLines
{
    internal const int Limit = 64 << 20;
    internal const int BinaryProbe = 8000;
    private readonly byte[] _bytes;
    private readonly ArraySegment<int> _offsets;
    internal int Count => _offsets.Count - 1;
    internal ReadOnlyMemory<byte> Line(int i) => _bytes.AsMemory(_offsets[i], _offsets[i + 1] - _offsets[i]);
    internal ReadOnlySpan<byte> Range(int start, int end) => _bytes.AsSpan(_offsets[start], _offsets[end] - _offsets[start]);

    internal static bool Binary(ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, BinaryProbe)].Contains((byte)0);

    internal static bool EqualIgnoringCr(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int a = left.IndexOf((byte)'\n'), b = right.IndexOf((byte)'\n');
            if (a < 0 || b < 0) return left.SequenceEqual(right);
            if (!TrimCr(left[..a]).SequenceEqual(TrimCr(right[..b]))) return false;
            left = left[(a + 1)..];
            right = right[(b + 1)..];
        }

        static ReadOnlySpan<byte> TrimCr(ReadOnlySpan<byte> line) => line.EndsWith("\r"u8) ? line[..^1] : line;
    }

    private TextLines(byte[] bytes, ArraySegment<int> offsets) => (_bytes, _offsets) = (bytes, offsets);

    internal TextLines Slice(int start, int end) => new(_bytes, _offsets.Slice(start, end - start + 1));

    internal TextLines(byte[] bytes, CancellationToken token)
    {
        _bytes = bytes;
        var offsets = new List<int> { 0 };
        int start = 0;
        while (start < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            int lf = bytes.AsSpan(start).IndexOf((byte)'\n');
            start = lf < 0 ? bytes.Length : start + lf + 1;
            if (offsets.Count > 1_000_000) throw new NotSupportedException("Text exceeds one million lines.");
            offsets.Add(start);
        }
        _offsets = offsets.ToArray();
    }

    // Myers shortest edit script. Frontier d stores one furthest x per
    // deletion count k. The corresponding diagonal is 2*k - d. Keep
    // compact frontiers up to a fixed memory bound for backtracking.
    internal List<TextEdit> Changes(TextLines other, CancellationToken token, bool ignoreCrAtEol = false)
    {
        int start = 0, end = Count, otherEnd = other.Count;
        while (start < end && start < otherEnd && Equal(start, start)) start++;
        while (end > start && otherEnd > start && Equal(end - 1, otherEnd - 1)) { end--; otherEnd--; }
        if (start == end && start == otherEnd) return [];
        if (start == end || start == otherEnd) return [new(start, end, start, otherEnd)];

        var history = new List<int[]> { new[] { start } };
        for (int d = 1; d <= 4096; d++)
        {
            token.ThrowIfCancellationRequested();
            var frontier = new int[d + 1];
            var prior = history[^1];
            for (int k = 0; k <= d; k++)
            {
                bool drop = Drop(prior, k);
                int x = drop ? prior[k - 1] + 1 : prior[k];
                int y = x + d - 2 * k;
                while (x < end && y < otherEnd && Equal(x, y)) { x++; y++; }
                if (x == end && y == otherEnd) return Backtrack(d, k);
                frontier[k] = x;
            }
            history.Add(frontier);
        }
        throw new NotSupportedException("Text comparison exceeds the 4,096-edit search limit.");

        bool Equal(int a, int b)
        {
            token.ThrowIfCancellationRequested();
            var left = Line(a).Span;
            var right = other.Line(b).Span;
            return ignoreCrAtEol ? EqualIgnoringCr(left, right, token) : left.SequenceEqual(right);
        }

        static bool Drop(int[] prior, int k) => k > 0 && (k == prior.Length || prior[k - 1] >= prior[k]);

        List<TextEdit> Backtrack(int distance, int k)
        {
            var edits = new List<TextEdit>();
            for (int d = distance; d > 0; d--)
            {
                token.ThrowIfCancellationRequested();
                var prior = history[d - 1];
                bool drop = Drop(prior, k);
                if (drop) k--;
                int x = prior[k], y = x + d - 1 - 2 * k;
                int nextX = x + (drop ? 1 : 0), nextY = y + (drop ? 0 : 1);
                if (edits.Count > 0 && edits[^1].Start == nextX && edits[^1].NewStart == nextY)
                    edits[^1] = edits[^1] with { Start = x, NewStart = y };
                else edits.Add(new(x, nextX, y, nextY));
            }
            edits.Reverse();
            return edits;
        }
    }
}
