using System.Text;
using VersionControl.Text;

namespace VersionControl.Syntax.Grammar;

/// <summary>
/// Parses a token stream with an outline grammar. The grammar is treated as a context-free grammar:
/// for every node and token position the parser computes the set of positions where that node can end
/// (memoized, so each pair is computed once). '|' is a union, '/' takes the first alternative that
/// matches. The whole file must derive from the start production; among derivations, earlier
/// alternatives and longer matches are preferred, which picks one tree. Units are the productions
/// marked @unit in that tree.
/// </summary>
internal sealed class GrammarParser
{
    private readonly OutlineGrammar _g;
    private readonly LexResult _lex;
    private readonly Token[] _t;
    private readonly int _n;
    private readonly int[] _match;
    private readonly bool[] _closer;
    private readonly Dictionary<long, int[]> _memo = new();
    private readonly HashSet<long> _active = new();
    private readonly int[][] _single;
    private static readonly int[] Empty = Array.Empty<int>();
    public bool Unbalanced { get; private set; }
    public Action<string>? Trace { get; init; }

    public GrammarParser(OutlineGrammar g, LexResult lex)
    {
        _g = g;
        _lex = lex;
        _t = lex.Tokens.ToArray();
        _n = _t.Length;
        _single = new int[_n + 1][];
        _match = new int[_n];
        _closer = new bool[_n];
        MatchBrackets();
    }

    private void MatchBrackets()
    {
        var opens = new int[_n];
        var closes = new int[_n];
        for (var i = 0; i < _n; i++)
        {
            _match[i] = -1;
            opens[i] = closes[i] = -1;
            for (var b = 0; b < _g.Brackets.Count; b++)
            {
                var (open, close, byKind) = _g.Brackets[b];
                if (Is(i, open, byKind)) opens[i] = b;
                else if (Is(i, close, byKind)) closes[i] = b;
            }
        }
        var stack = new Stack<int>();
        for (var i = 0; i < _n; i++)
        {
            if (opens[i] >= 0) { stack.Push(i); continue; }
            if (closes[i] < 0) continue;
            _closer[i] = true;
            // Openers that share a closer ( (, $(, @( ) all match it.
            bool Closes(int opener) => _g.Brackets[opens[opener]].Close == _g.Brackets[closes[i]].Close;
            if (stack.Count > 0 && Closes(stack.Peek())) { _match[stack.Pop()] = i; continue; }
            // A closer that does not match the innermost opener: close the nearest matching opener if
            // there is one (the openers in between stay unmatched), otherwise it is a stray closer.
            Unbalanced = true;
            if (stack.Any(Closes))
            {
                while (!Closes(stack.Peek())) stack.Pop();
                _match[stack.Pop()] = i;
            }
        }
        if (stack.Count > 0) Unbalanced = true;
    }

    private bool Is(int i, string bracket, bool byKind)
    {
        var t = _t[i];
        if (byKind) return (t.Kinds & (1UL << _g.Lexer.KindIndex(bracket))) != 0;
        return !t.Virtual && t.End - t.Start == bracket.Length && string.CompareOrdinal(_lex.Text, t.Start, bracket, 0, bracket.Length) == 0;
    }

    private int[] One(int p) => _single[p] ??= new[] { p };

    // ---- recognition: where can a node end? ------------------------------------------------------

    public static Dictionary<string, long>? Histogram;
    public static long Calls, Computed, DeriveCalls, RecognizeTicks, DeriveTicks;

    internal int[] Ends(Node node, int p)
    {
        Calls++;
        switch (node)
        {
            case LitNode l: return p < _n && _t[p].Literal == l.Literal ? One(p + 1) : Empty;
            case TokNode tk: return p < _n && (_t[p].Kinds & (1UL << tk.Kind)) != 0 ? One(p + 1) : Empty;
            case EpsNode: return One(p);
            case EndNode: return p == _n ? One(p) : Empty;
            case EolNode e:
                if (e.Adjacent) return p > 0 && p < _n && _t[p].Start == _t[p - 1].End && !_t[p].Virtual ? One(p) : Empty;
                if (e.SameLine) return p < _n && !_t[p].NewlineBefore ? One(p) : Empty;
                return p == _n || _t[p].NewlineBefore ? One(p) : Empty;
            case GroupNode:
                if (p >= _n || _closer[p]) return Empty;
                return _match[p] >= 0 ? One(_match[p] + 1) : One(p + 1);
            case AnyNode: return p < _n ? One(p + 1) : Empty;
            case CloserNode: return p < _n && _closer[p] ? One(p + 1) : Empty;
        }

        // A node that must consume a token cannot match if the next token cannot start it.
        if (!node.Nullable && (p >= _n || !node.CanStartWith(_t[p]))) return Empty;

        // Sequences and options are cheap to recompute from their parts; caching them costs more than it saves.
        if (node is SeqNode sq0) return SeqEnds(sq0, p);
        if (node is OptNode op0)
        {
            var e0 = Ends(op0.Item, p);
            return e0.Length == 0 ? One(p) : Insert(e0, p);
        }

        var key = ((long)node.Id << 32) | (uint)p;
        if (_memo.TryGetValue(key, out var cached)) return cached;
        if (!_active.Add(key)) return Empty; // only reachable through a grammar error; Load rejects left recursion
        Computed++;
        if (Histogram != null) { var hk = node is RuleNode rn ? rn.Name : node.GetType().Name; Histogram[hk] = Histogram.GetValueOrDefault(hk) + 1; }
        int[] result;
        switch (node)
        {
            case RuleNode r:
                result = Ends(r.Body!, p);
                if (r.Water && result.Length > 1) result = new[] { result[^1] };
                break;
            case SeqNode s:
            {
                var a = Ends(s.A, p);
                if (a.Length == 0) { result = Empty; break; }
                if (a.Length == 1) { result = Ends(s.B, a[0]); break; }
                var acc = new SortedSet<int>();
                foreach (var m in a) foreach (var e in Ends(s.B, m)) acc.Add(e);
                result = acc.Count == 0 ? Empty : acc.ToArray();
                break;
            }
            case AltNode alt:
            {
                if (alt.Ordered)
                {
                    result = Empty;
                    foreach (var item in alt.Items)
                    {
                        var e = Ends(item, p);
                        if (e.Length > 0) { result = e; break; }
                    }
                    break;
                }
                int[] accAlt = Empty;
                foreach (var item in alt.Items)
                {
                    var e = Ends(item, p);
                    if (e.Length > 0) accAlt = Merge(accAlt, e);
                }
                result = accAlt;
                break;
            }
            case OptNode o:
            {
                var e = Ends(o.Item, p);
                result = e.Length == 0 ? One(p) : e.Contains(p) ? e : Insert(e, p);
                break;
            }
            case StarNode st: result = StarEnds(st.Item, p); break;
            case DiffNode d:
            {
                var a = Ends(d.A, p);
                if (a.Length == 0) { result = Empty; break; }
                var b = Ends(d.B, p);
                result = b.Length == 0 ? a : a.Where(x => Array.BinarySearch(b, x) < 0).ToArray();
                break;
            }
            case LookNode l:
            {
                var a = Ends(l.A, p);
                result = a.Where(x => Ends(l.B, x).Length > 0).ToArray();
                break;
            }
            default: throw new InvalidOperationException(node.GetType().Name);
        }
        _active.Remove(key);
        _memo[key] = result;
        return result;
    }

    private int[] SeqEnds(SeqNode s, int p)
    {
        var a = Ends(s.A, p);
        if (a.Length == 0) return Empty;
        if (a.Length == 1) return Ends(s.B, a[0]);
        int[]? acc = null;
        foreach (var m in a)
        {
            var b = Ends(s.B, m);
            if (b.Length == 0) continue;
            acc = acc == null ? b : Merge(acc, b);
        }
        return acc ?? Empty;
    }

    private static int[] Merge(int[] x, int[] y)
    {
        if (x.Length == 0) return y;
        if (y.Length == 0) return x;
        var r = new int[x.Length + y.Length];
        int i = 0, j = 0, k = 0;
        while (i < x.Length || j < y.Length)
        {
            int v;
            if (j >= y.Length || (i < x.Length && x[i] < y[j])) v = x[i++];
            else if (i >= x.Length || y[j] < x[i]) v = y[j++];
            else { v = x[i++]; j++; }
            r[k++] = v;
        }
        if (k == r.Length) return r;
        Array.Resize(ref r, k);
        return r;
    }

    private static int[] Insert(int[] sorted, int x)
    {
        var i = Array.BinarySearch(sorted, x);
        if (i >= 0) return sorted;
        i = ~i;
        var r = new int[sorted.Length + 1];
        Array.Copy(sorted, 0, r, 0, i);
        r[i] = x;
        Array.Copy(sorted, i, r, i + 1, sorted.Length - i);
        return r;
    }

    private int[] StarEnds(Node item, int p)
    {
        // Ends only move forward, so one pass in position order finds every reachable position.
        var reach = new List<int> { p };
        var mark = new HashSet<int> { p };
        var max = p;
        for (var s = p; s <= max; s++)
        {
            if (!mark.Contains(s)) continue;
            foreach (var e in Ends(item, s))
                if (e > s && mark.Add(e))
                {
                    reach.Add(e);
                    if (e > max) max = e;
                }
        }
        reach.Sort();
        return reach.ToArray();
    }

    /// <summary>Ends in order of preference: earlier alternatives first, then longer matches.</summary>
    private List<int> Preferred(Node node, int p)
    {
        var list = new List<int>(4);
        AddPreferred(node, p, list);
        return list;
    }

    private void AddPreferred(Node node, int p, List<int> list)
    {
        switch (node)
        {
            case RuleNode r: AddPreferred(r.Body!, p, list); return;
            case AltNode a when a.Ordered:
                foreach (var item in a.Items)
                    if (Ends(item, p).Length > 0) { AddPreferred(item, p, list); return; }
                return;
            case AltNode a:
                foreach (var item in a.Items) AddPreferred(item, p, list);
                return;
            case OptNode o:
                AddPreferred(o.Item, p, list);
                if (!list.Contains(p)) list.Add(p);
                return;
            default:
            {
                var e = Ends(node, p);
                for (var i = e.Length - 1; i >= 0; i--)
                    if (!list.Contains(e[i])) list.Add(e[i]);
                return;
            }
        }
    }

    private static bool Has(int[] sorted, int x) => Array.BinarySearch(sorted, x) >= 0;

    // ---- building the tree -----------------------------------------------------------------------

    private sealed class UnitBuilder
    {
        public RuleNode Rule = null!;
        public string? Name;
        public int From;
        public int To;
        public List<UnitBuilder> Children = new();
    }

    private readonly Stack<UnitBuilder> _units = new();
    private int _depth;

    public ParsedUnit Parse(string path, out bool complete)
    {
        var rootBuilder = new UnitBuilder { Rule = _g.Start, Name = path, From = 0, To = _n };
        _units.Push(rootBuilder);
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var ends = Ends(_g.Start, 0);
        var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        complete = ends.Length > 0 && ends[^1] == _n;
        if (complete) Derive(_g.Start.Body!, 0, _n);
        else Recover();
        RecognizeTicks += t1 - t0;
        DeriveTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t1;
        _units.Pop();

        var lines = _lex.LineStarts.Length;
        var root = new ParsedUnit { TempId = "root", Kind = "file", Name = path, StartLine = 0, EndLine = lines - 1 };
        foreach (var c in rootBuilder.Children) Convert(c, root);
        Tidy(root);
        return root;
    }

    /// <summary>
    /// The file does not derive from the start production. Parse the longest stretch that the start
    /// production's repeated part can match, skip one token where it stops, and go on from there, so
    /// code the grammar does not cover costs only the units around it.
    /// </summary>
    private void Recover()
    {
        var body = _g.Start.Body!;
        var items = body is SeqNode { B: EndNode } seq ? seq.A : body;
        var pos = 0;
        while (pos < _n)
        {
            var ends = Ends(items, pos);
            var end = ends.Length > 0 ? ends[^1] : pos;
            if (end > pos) Derive(items, pos, end);
            if (end >= _n) break;
            Trace?.Invoke($"  resync line {_lex.LineOf(_t[end].Start) + 1}: skipped '{SpanText(end, end + 1)}'");
            pos = end + 1;
        }
    }

    private void Derive(Node node, int p, int q)
    {
        DeriveCalls++;
        if (++_depth > 4000) throw new InvalidOperationException("outline grammar nests too deeply for this file");
        try { DeriveCore(node, p, q); }
        finally { _depth--; }
    }

    private void DeriveCore(Node node, int p, int q)
    {
        switch (node)
        {
            case RuleNode r:
            {
                var top = _units.Peek();
                if (r.UnitKind != null)
                {
                    var u = new UnitBuilder { Rule = r, From = p, To = q, Name = r.FixedName };
                    top.Children.Add(u);
                    _units.Push(u);
                    Derive(r.Body!, p, q);
                    _units.Pop();
                    return;
                }
                if (top.Name == null && top.Rule.NameRule == r.Name) top.Name = SpanText(p, q);
                if (Trace != null && r.Production.Tags.ContainsKey("water") && q > p)
                    Trace($"  water  line {_lex.LineOf(_t[p].Start) + 1}: {Snippet(p, q)}");
                Derive(r.Body!, p, q);
                return;
            }
            case TokNode tk:
            {
                var top = _units.Peek();
                if (top.Name == null && top.Rule.NameRule == tk.Name) top.Name = SpanText(p, q);
                return;
            }
            case SeqNode s:
                foreach (var m in Preferred(s.A, p))
                {
                    if (m > q || !Has(Ends(s.B, m), q)) continue;
                    Derive(s.A, p, m);
                    Derive(s.B, m, q);
                    return;
                }
                throw new InvalidOperationException("no split");
            case AltNode a:
                foreach (var item in a.Items)
                {
                    var e = Ends(item, p);
                    if (a.Ordered && e.Length > 0)
                    {
                        if (Has(e, q)) { Derive(item, p, q); return; }
                        throw new InvalidOperationException("ordered choice mismatch");
                    }
                    if (Has(e, q)) { Derive(item, p, q); return; }
                }
                throw new InvalidOperationException("no alternative");
            case OptNode o:
                if (Has(Ends(o.Item, p), q) && (q > p || true)) Derive(o.Item, p, q);
                return;
            case StarNode st:
                DeriveStar(st.Item, p, q);
                return;
            case DiffNode d: Derive(d.A, p, q); return;
            case LookNode l: Derive(l.A, p, q); return;
            default: return;
        }
    }

    private void DeriveStar(Node item, int p, int q)
    {
        if (p == q) return;
        // Positions reachable from p (not beyond q), then which of them can still reach q.
        var size = q - p + 1;
        var reach = new bool[size];
        var can = new bool[size];
        reach[0] = true;
        for (var s = p; s < q; s++)
        {
            if (!reach[s - p]) continue;
            foreach (var e in Ends(item, s))
                if (e > s && e <= q) reach[e - p] = true;
        }
        can[size - 1] = true;
        for (var s = q - 1; s >= p; s--)
        {
            if (!reach[s - p]) continue;
            foreach (var e in Ends(item, s))
                if (e > s && e <= q && can[e - p]) { can[s - p] = true; break; }
        }
        var at = p;
        while (at < q)
        {
            var next = -1;
            foreach (var e in Preferred(item, at))
                if (e > at && e <= q && can[e - p]) { next = e; break; }
            if (next < 0) throw new InvalidOperationException("star cannot finish");
            Derive(item, at, next);
            at = next;
        }
    }

    /// <summary>The source text of tokens p..q, with each run of white space shown as one space.</summary>
    private string SpanText(int p, int q)
    {
        var first = p;
        while (first < q && _t[first].Virtual) first++;
        var last = q - 1;
        while (last >= first && _t[last].Virtual) last--;
        if (first > last) return "";
        var sb = new StringBuilder();
        var space = false;
        for (var i = _t[first].Start; i < _t[last].End; i++)
        {
            var c = _lex.Text[i];
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$';

    private string Snippet(int p, int q)
    {
        var s = SpanText(p, Math.Min(q, p + 12)).Replace('\n', ' ');
        return s.Length > 70 ? s[..70] + "…" : s + (q > p + 12 ? " …" : "");
    }

    private void Convert(UnitBuilder b, ParsedUnit parent)
    {
        // Span from the first to the last real token.
        var first = b.From;
        while (first < b.To && _t[first].Virtual) first++;
        var last = b.To - 1;
        while (last >= first && _t[last].Virtual) last--;
        if (first > last || b.Name == null)
        {
            foreach (var c in b.Children) Convert(c, parent);
            return;
        }
        var startLine = _lex.LineOf(_t[first].Start);
        var endLine = _lex.LineOf(Math.Max(_t[last].Start, _t[last].End - 1));
        var kind = b.Rule.UnitKind!;
        if (b.Rule.Unquote && b.Name.Length >= 2 && b.Name[0] is '"' or '\'' or '`' && b.Name[^1] == b.Name[0])
            b.Name = b.Name[1..^1];
        if (b.Rule.Trim != null) b.Name = b.Name.TrimStart(b.Rule.Trim.ToCharArray());
        if (b.Rule.Qualifier != null && b.Name.LastIndexOf(b.Rule.Qualifier, StringComparison.Ordinal) is >= 0 and var q && q + b.Rule.Qualifier.Length < b.Name.Length)
            b.Name = b.Name[(q + b.Rule.Qualifier.Length)..];
        if (b.Rule.Until != null && b.Name.IndexOf(b.Rule.Until, StringComparison.Ordinal) is > 0 and var cut) b.Name = b.Name[..cut];
        if (b.Rule.KindIfNamedLikeParent != null && b.Name == parent.Name) kind = b.Rule.KindIfNamedLikeParent;
        var unit = new ParsedUnit
        {
            TempId = $"t{startLine}_{endLine}_{b.Name}", Kind = kind, Name = b.Name,
            StartLine = startLine, EndLine = endLine, Parent = parent,
        };
        parent.Children.Add(unit);
        if (Trace != null)
            Trace($"{new string(' ', 2 * Depth(unit))}{kind} {b.Name}  {startLine + 1}-{endLine + 1}  ({b.Rule.Name})");
        foreach (var c in b.Children) Convert(c, unit);
    }

    private static int Depth(ParsedUnit u)
    {
        var d = 0;
        for (var p = u.Parent; p != null; p = p.Parent) d++;
        return d;
    }

    /// <summary>
    /// Units are whole lines and siblings may not share a line: a unit that starts on its parent's first
    /// line or on a line its previous sibling already uses stays part of that text. Comment lines directly
    /// above a unit are attached to it.
    /// </summary>
    private void Tidy(ParsedUnit parent)
    {
        var kept = new List<ParsedUnit>();
        var floor = parent.Parent == null ? 0 : parent.StartLine + 1;
        foreach (var c in parent.Children)
        {
            if (c.StartLine < floor || c.EndLine > parent.EndLine) continue;
            var start = c.StartLine;
            while (start - 1 >= floor && _lex.CommentOnlyLine[start - 1]) start--;
            c.StartLine = start;
            kept.Add(c);
            floor = c.EndLine + 1;
            Tidy(c);
        }
        parent.Children.Clear();
        parent.Children.AddRange(kept);
    }
}
