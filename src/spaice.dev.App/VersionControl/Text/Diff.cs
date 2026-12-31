namespace VersionControl.Text;

/// <summary>Line diff (Myers O(ND)) and three-way merge.</summary>
public static class Diff
{
    /// <summary>
    /// Longest common subsequence alignment. Returns, for every line of <paramref name="a"/>,
    /// the index of the matching line in <paramref name="b"/>, or -1.
    /// </summary>
    public static int[] Match(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var result = Enumerable.Repeat(-1, a.Count).ToArray();
        var pre = 0;
        while (pre < a.Count && pre < b.Count && a[pre] == b[pre]) { result[pre] = pre; pre++; }
        var suf = 0;
        while (suf < a.Count - pre && suf < b.Count - pre && a[a.Count - 1 - suf] == b[b.Count - 1 - suf])
        {
            result[a.Count - 1 - suf] = b.Count - 1 - suf;
            suf++;
        }

        var n = a.Count - pre - suf;
        var m = b.Count - pre - suf;
        if (n == 0 || m == 0) return result;
        var max = n + m;
        if ((long)max * max > 400_000_000L) return result; // too large: prefix/suffix only

        var off = max;
        var v = new int[2 * max + 2];
        var trace = new List<int[]>();
        for (var d = 0; d <= max; d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                int x = (k == -d || (k != d && v[k - 1 + off] < v[k + 1 + off])) ? v[k + 1 + off] : v[k - 1 + off] + 1;
                var y = x - k;
                while (x < n && y < m && a[pre + x] == b[pre + y]) { x++; y++; }
                v[k + off] = x;
                if (x >= n && y >= m)
                {
                    Backtrack(trace, n, m, off, (i, j) => result[pre + i] = pre + j);
                    return result;
                }
            }
        }
        return result;
    }

    private static void Backtrack(List<int[]> trace, int n, int m, int off, Action<int, int> onMatch)
    {
        int x = n, y = m;
        for (var d = trace.Count - 1; d >= 0; d--)
        {
            var v = trace[d];
            var k = x - y;
            int prevK = (k == -d || (k != d && v[k - 1 + off] < v[k + 1 + off])) ? k + 1 : k - 1;
            var prevX = d == 0 ? 0 : v[prevK + off];
            var prevY = d == 0 ? 0 : prevX - prevK;
            while (x > prevX && y > prevY)
            {
                onMatch(x - 1, y - 1);
                x--; y--;
            }
            if (d > 0) { x = prevX; y = prevY; }
        }
    }

    /// <summary>Similarity in [0,1]: 2 * common lines / total lines.</summary>
    public static double Similarity(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count + b.Count == 0) return 1;
        var common = Match(a, b).Count(i => i >= 0);
        return 2.0 * common / (a.Count + b.Count);
    }

    public sealed record MergeResult(string Text, bool Conflict);

    /// <summary>
    /// Three-way merge: apply the change base→theirs onto ours.
    /// Concurrent insertions made only of child markers are unioned instead of conflicting,
    /// so two changes adding members at the same spot both survive.
    /// </summary>
    public static MergeResult Merge3(string baseText, string ours, string theirs, string oursLabel, string theirsLabel)
    {
        if (ours == baseText) return new(theirs, false);
        if (theirs == baseText || theirs == ours) return new(ours, false);

        var b = Lines.Split(baseText);
        var o = Lines.Split(ours);
        var t = Lines.Split(theirs);
        var ma = Match(b, o);
        var mb = Match(b, t);
        var output = new List<string>();
        var conflict = false;
        int i = 0, oi = 0, ti = 0;
        while (true)
        {
            var j = i;
            while (j < b.Count && (ma[j] < 0 || mb[j] < 0)) j++;
            var oEnd = j < b.Count ? ma[j] : o.Count;
            var tEnd = j < b.Count ? mb[j] : t.Count;
            conflict |= ResolveChunk(
                b.GetRange(i, j - i), o.GetRange(oi, oEnd - oi), t.GetRange(ti, tEnd - ti),
                output, oursLabel, theirsLabel);
            if (j >= b.Count) break;
            output.Add(b[j]);
            i = j + 1; oi = oEnd + 1; ti = tEnd + 1;
        }
        return new(Lines.Join(output), conflict);
    }

    private static bool ResolveChunk(List<string> b, List<string> o, List<string> t, List<string> output,
        string oursLabel, string theirsLabel)
    {
        if (o.SequenceEqual(b)) { output.AddRange(t); return false; }
        if (t.SequenceEqual(b) || o.SequenceEqual(t)) { output.AddRange(o); return false; }

        static bool Structural(string l) => Markers.IsMarker(l) || string.IsNullOrWhiteSpace(l);
        if (b.All(Structural) && o.All(Structural) && t.All(Structural))
        {
            var removed = b.Where(l => Markers.IsMarker(l) && (!o.Contains(l) || !t.Contains(l))).ToHashSet();
            output.AddRange(o.Where(l => !removed.Contains(l)));
            if (t.Any(l => Markers.IsMarker(l) && !o.Contains(l) && !b.Contains(l)))
                output.AddRange(t.Where(l => !Markers.IsMarker(l) || (!o.Contains(l) && !b.Contains(l) && !removed.Contains(l))));
            return false;
        }

        output.Add($"<<<<<<< {oursLabel}\n");
        output.AddRange(o.Select(Lines.EnsureNewline));
        output.Add("=======\n");
        output.AddRange(t.Select(Lines.EnsureNewline));
        output.Add($">>>>>>> {theirsLabel}\n");
        return true;
    }
}
