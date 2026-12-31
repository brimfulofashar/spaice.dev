namespace VersionControl.Syntax.Grammar;

/// <summary>Character sets as sorted, disjoint, inclusive UTF-16 ranges.</summary>
internal static class Ranges
{
    public const int Max = 0xFFFF;

    public static List<(int Lo, int Hi)> Normalize(IEnumerable<(int Lo, int Hi)> input)
    {
        var list = input.Where(r => r.Lo <= r.Hi).OrderBy(r => r.Lo).ToList();
        var result = new List<(int, int)>();
        foreach (var (lo, hi) in list)
        {
            if (result.Count > 0 && lo <= result[^1].Item2 + 1)
                result[^1] = (result[^1].Item1, Math.Max(result[^1].Item2, hi));
            else result.Add((lo, hi));
        }
        return result;
    }

    public static List<(int Lo, int Hi)> Complement(List<(int Lo, int Hi)> set)
    {
        var result = new List<(int, int)>();
        var next = 0;
        foreach (var (lo, hi) in set)
        {
            if (lo > next) result.Add((next, lo - 1));
            next = hi + 1;
        }
        if (next <= Max) result.Add((next, Max));
        return result;
    }

    /// <summary>Splits all boundaries of the given ranges into disjoint segments.</summary>
    public static List<(int Lo, int Hi)> Partition(IEnumerable<(int Lo, int Hi)> ranges)
    {
        var points = new SortedSet<int>();
        foreach (var (lo, hi) in ranges)
        {
            points.Add(lo);
            points.Add(hi + 1);
        }
        var p = points.ToList();
        var result = new List<(int, int)>();
        for (var i = 0; i + 1 < p.Count; i++) result.Add((p[i], p[i + 1] - 1));
        return result;
    }

    public static (int, int)[] CaseInsensitive(char c)
    {
        var lo = char.ToLowerInvariant(c);
        var up = char.ToUpperInvariant(c);
        return lo == up ? new[] { ((int)c, (int)c) } : new[] { ((int)lo, (int)lo), ((int)up, (int)up) };
    }
}

/// <summary>A nondeterministic automaton built by Thompson's construction.</summary>
internal sealed class Nfa
{
    public readonly List<List<(int Lo, int Hi, int To)>> Edges = new();
    public readonly List<List<int>> Eps = new();

    public int NewState()
    {
        Edges.Add(new());
        Eps.Add(new());
        return Edges.Count - 1;
    }

    public void AddEdge(int from, int lo, int hi, int to) => Edges[from].Add((lo, hi, to));
    public void AddEps(int from, int to) => Eps[from].Add(to);

    public SortedSet<int> Closure(IEnumerable<int> states)
    {
        var set = new SortedSet<int>(states);
        var stack = new Stack<int>(set);
        while (stack.Count > 0)
        {
            var s = stack.Pop();
            foreach (var t in Eps[s])
                if (set.Add(t)) stack.Push(t);
        }
        return set;
    }

    /// <summary>Copies a DFA into this NFA; returns its start state and one accept state.</summary>
    public (int Start, int Accept) Embed(Dfa dfa)
    {
        var map = new int[dfa.States.Count];
        for (var i = 0; i < map.Length; i++) map[i] = NewState();
        var accept = NewState();
        for (var i = 0; i < map.Length; i++)
        {
            foreach (var (lo, hi, to) in dfa.States[i].Edges) AddEdge(map[i], lo, hi, map[to]);
            if (dfa.States[i].Accept) AddEps(map[i], accept);
        }
        return (map[0], accept);
    }
}

/// <summary>A deterministic automaton over character ranges.</summary>
internal sealed class Dfa
{
    public sealed class State
    {
        public (int Lo, int Hi, int To)[] Edges = Array.Empty<(int Lo, int Hi, int To)>();
        public bool Accept;
        public int[]? Ascii;

        public int Next(char c)
        {
            if (c < 128 && Ascii != null) return Ascii[c];
            // Binary search over sorted ranges.
            int lo = 0, hi = Edges.Length - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >> 1;
                var e = Edges[mid];
                if (c < e.Lo) hi = mid - 1;
                else if (c > e.Hi) lo = mid + 1;
                else return e.To;
            }
            return -1;
        }
    }

    public readonly List<State> States = new();

    public static Dfa FromNfa(Nfa nfa, int start, int accept)
    {
        var dfa = new Dfa();
        var index = new Dictionary<string, int>();
        var queue = new Queue<SortedSet<int>>();
        int Intern(SortedSet<int> set)
        {
            var key = string.Join(",", set);
            if (index.TryGetValue(key, out var id)) return id;
            id = dfa.States.Count;
            index[key] = id;
            dfa.States.Add(new State { Accept = set.Contains(accept) });
            queue.Enqueue(set);
            return id;
        }
        Intern(nfa.Closure(new[] { start }));
        var processed = 0;
        while (queue.Count > 0)
        {
            var set = queue.Dequeue();
            var id = processed++;
            if (dfa.States.Count > 20000) throw new EbnfException("token automaton grew too large (over 20000 states)");
            var outgoing = set.SelectMany(s => nfa.Edges[s]).ToList();
            var edges = new List<(int, int, int)>();
            foreach (var (lo, hi) in Ranges.Partition(outgoing.Select(e => (e.Lo, e.Hi))))
            {
                var targets = outgoing.Where(e => e.Lo <= lo && hi <= e.Hi).Select(e => e.To).ToList();
                if (targets.Count == 0) continue;
                var to = Intern(nfa.Closure(targets));
                if (edges.Count > 0 && edges[^1].Item3 == to && edges[^1].Item2 + 1 == lo)
                    edges[^1] = (edges[^1].Item1, hi, to);
                else edges.Add((lo, hi, to));
            }
            dfa.States[id].Edges = edges.ToArray();
        }
        dfa.BuildAscii();
        return dfa;
    }

    /// <summary>Strings accepted by <paramref name="a"/> and not by <paramref name="b"/>.</summary>
    public static Dfa Difference(Dfa a, Dfa b)
    {
        var dfa = new Dfa();
        var index = new Dictionary<(int, int), int>();
        var queue = new Queue<(int, int)>();
        int Intern((int A, int B) pair)
        {
            if (index.TryGetValue(pair, out var id)) return id;
            id = dfa.States.Count;
            index[pair] = id;
            dfa.States.Add(new State { Accept = a.States[pair.A].Accept && !(pair.B >= 0 && b.States[pair.B].Accept) });
            queue.Enqueue(pair);
            return id;
        }
        Intern((0, 0));
        var processed = 0;
        while (queue.Count > 0)
        {
            var (sa, sb) = queue.Dequeue();
            var id = processed++;
            var ea = a.States[sa].Edges;
            var eb = sb >= 0 ? b.States[sb].Edges : Array.Empty<(int Lo, int Hi, int To)>();
            var edges = new List<(int, int, int)>();
            foreach (var (lo, hi) in Ranges.Partition(ea.Select(e => (e.Lo, e.Hi)).Concat(eb.Select(e => (e.Lo, e.Hi)))))
            {
                var ta = Target(ea, lo, hi);
                if (ta < 0) continue;
                var tb = Target(eb, lo, hi);
                edges.Add((lo, hi, Intern((ta, tb))));
            }
            dfa.States[id].Edges = edges.ToArray();
        }
        dfa.BuildAscii();
        return dfa;
    }

    private static int Target((int Lo, int Hi, int To)[] edges, int lo, int hi)
    {
        foreach (var e in edges) if (e.Lo <= lo && hi <= e.Hi) return e.To;
        return -1;
    }

    private void BuildAscii()
    {
        foreach (var s in States)
        {
            s.Ascii = new int[128];
            for (var c = 0; c < 128; c++)
            {
                s.Ascii[c] = -1;
                foreach (var (lo, hi, to) in s.Edges)
                    if (lo <= c && c <= hi) { s.Ascii[c] = to; break; }
            }
        }
    }

    /// <summary>Length of the longest prefix of text[pos..] accepted, or -1.</summary>
    public int LongestMatch(string text, int pos)
    {
        var state = 0;
        var best = States[0].Accept ? 0 : -1;
        for (var i = pos; i < text.Length; i++)
        {
            state = States[state].Next(text[i]);
            if (state < 0) break;
            if (States[state].Accept) best = i - pos + 1;
        }
        return best;
    }
}
