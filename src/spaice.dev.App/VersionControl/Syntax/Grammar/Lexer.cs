using System.Text;

namespace VersionControl.Syntax.Grammar;

public struct Token
{
    public int Start;
    public int End;

    /// <summary>Bit i set: named token i of the grammar matched this text.</summary>
    public ulong Kinds;

    /// <summary>Index of the grammar literal with this text, or -1.</summary>
    public int Literal;

    /// <summary>A line break separates this token from the previous one (or it is the first token).</summary>
    public bool NewlineBefore;

    /// <summary>Inserted by a layout rule (INDENT, DEDENT, NEWLINE, an implicit ';'); zero width.</summary>
    public bool Virtual;
}

public sealed class LexResult
{
    public string Text = "";
    public List<Token> Tokens = new();
    public int[] LineStarts = Array.Empty<int>();
    public bool[] CommentOnlyLine = Array.Empty<bool>();

    public int LineOf(int offset)
    {
        var i = Array.BinarySearch(LineStarts, offset);
        return i >= 0 ? i : ~i - 1;
    }

    public string TextOf(Token t) => t.Virtual ? "" : Text[t.Start..t.End];
}

/// <summary>
/// The lexical half of a grammar: every production after &lt;?TOKENS?&gt; that the syntax uses becomes a
/// token, every string literal of the syntax becomes one too, and the production marked
/// /* ws: definition */ is skipped as whitespace. All of them are compiled into one automaton and matched
/// longest-first. Constructs that are not regular (nested comments, heredocs, counted delimiters,
/// interpolation, indentation) are named by a &lt;?scanner …?&gt; instruction and handled by built-in code.
/// </summary>
public sealed class Lexer
{
    private readonly List<string> _kindNames = new();
    private readonly List<Dfa?> _kindDfas = new();
    private readonly List<Scanner?> _kindScanners = new();
    private readonly List<Dfa?> _trailing = new();
    private readonly List<bool> _isWhitespace = new();
    private readonly List<bool> _isComment = new();
    private ulong _commentMask;
    private readonly Dictionary<string, int> _literalIndex;
    private readonly bool _ignoreCase;
    private readonly List<Layout> _layouts = new();
    private readonly List<(string Higher, string Lower)> _preferences = new();
    private ulong _whitespaceMask;

    // Combined automaton, built lazily: a state is the set of (token, state) pairs still alive.
    // Worked out as text needs them, under a lock; several files can be read at the same time.
    private volatile CombinedState[] _states = Array.Empty<CombinedState>();
    private readonly Dictionary<string, int> _stateIndex = new();

    public IReadOnlyList<string> KindNames => _kindNames;
    public IReadOnlyList<string> Literals { get; }

    internal Lexer(EbnfGrammar g, IEnumerable<string> usedTokenNames, IReadOnlyList<string> literals, bool ignoreCase,
        IReadOnlyCollection<string>? namedBySyntax = null)
    {
        var keepWhole = new HashSet<string>(namedBySyntax ?? Array.Empty<string>(), StringComparer.Ordinal);
        _ignoreCase = ignoreCase;
        Literals = literals;
        _literalIndex = new Dictionary<string, int>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        for (var i = 0; i < literals.Count; i++) _literalIndex.TryAdd(literals[i], i);

        var tokenProductions = g.Tokens.GroupBy(p => p.Name).ToDictionary(x => x.Key, x => x.First());
        var compiler = new TokenCompiler(tokenProductions, ignoreCase);

        // Token classes: a token production whose body is a choice naming other token productions
        // (Token ::= Identifier | Number | String | …, Whitespace ::= S | Comment) is split into those
        // tokens, so each keeps its own kind; the remaining alternatives stay under the class name.
        var named = new List<string>();
        var whitespace = new HashSet<string>(StringComparer.Ordinal);
        var bodies = new Dictionary<string, Expr>(StringComparer.Ordinal);
        var split = new HashSet<string>(StringComparer.Ordinal);
        void AddKind(string name, bool ws, int depth)
        {
            if (!tokenProductions.TryGetValue(name, out var prod)) return;
            if (ws) whitespace.Add(name);
            if (named.Contains(name) || bodies.ContainsKey(name)) return;
            var body = prod.Body;
            var unwrapped = body;
            while (unwrapped is Repeat r) unwrapped = r.Item;
            if (keepWhole.Contains(name) && depth == 0 && !ws) { named.Add(name); return; }
            if (depth < 8 && unwrapped is Choice c && c.Alternatives.Any(a => Strip(a) is NameRef nr && tokenProductions.ContainsKey(nr.Name)))
            {
                var rest = new List<Expr>();
                foreach (var alt in c.Alternatives)
                {
                    if (Strip(alt) is NameRef nr && tokenProductions.ContainsKey(nr.Name)) AddKind(nr.Name, ws, depth + 1);
                    else rest.Add(alt);
                }
                if (rest.Count > 0)
                {
                    bodies[name] = rest.Count == 1 ? rest[0] : new Choice(rest, false);
                    named.Add(name);
                }
                else split.Add(name);
                return;
            }
            if (depth < 8 && unwrapped is NameRef single && tokenProductions.ContainsKey(single.Name))
            {
                AddKind(single.Name, ws, depth + 1);
                split.Add(name);
                return;
            }
            named.Add(name);
        }
        foreach (var ws in g.Tokens.Where(p => p.WsDefinition)) AddKind(ws.Name, true, 0);
        foreach (var name in usedTokenNames) AddKind(name, false, 0);
        // A name the syntax uses directly must stay a kind even if it was split as a class.
        foreach (var name in usedTokenNames)
            if (!named.Contains(name) && !split.Contains(name) && tokenProductions.ContainsKey(name) && !bodies.ContainsKey(name)) named.Add(name);
        if (named.Count > 64) throw new EbnfException("at most 64 named tokens are supported");
        var anyCommentTag = g.Tokens.Any(p => p.Tags.ContainsKey("comment"));

        foreach (var name in named)
        {
            var p = tokenProductions[name];
            _kindNames.Add(name);
            _isWhitespace.Add(whitespace.Contains(name));
            _isComment.Add(whitespace.Contains(name) && (anyCommentTag ? p.Tags.ContainsKey("comment") : true));
            if (bodies.TryGetValue(name, out var classBody)) p = new Production { Name = p.Name, Body = classBody, InTokens = true, Tags = p.Tags };
            var scanner = Scanner.Find(p.Body);
            if (scanner != null)
            {
                _kindScanners.Add(scanner);
                _kindDfas.Add(null);
                _trailing.Add(null);
                continue;
            }
            var (main, ahead) = p.Body is LookAhead la ? (la.Main, la.Ahead) : (p.Body, null);
            _kindDfas.Add(compiler.Compile(main, name));
            _kindScanners.Add(null);
            _trailing.Add(ahead != null ? compiler.Compile(ahead, name + " (look-ahead)") : null);
        }
        for (var i = 0; i < _kindNames.Count; i++)
        {
            if (_isWhitespace[i]) _whitespaceMask |= 1UL << i;
            if (_isComment[i]) _commentMask |= 1UL << i;
        }

        // Literals become anonymous tokens (they only need text to match).
        _literalDfaStart = _kindDfas.Count;
        foreach (var lit in literals)
        {
            var nfa = new Nfa();
            var s = nfa.NewState();
            var cur = s;
            foreach (var c in lit)
            {
                var next = nfa.NewState();
                foreach (var (lo, hi) in ignoreCase ? Ranges.CaseInsensitive(c) : new[] { ((int)c, (int)c) })
                    nfa.AddEdge(cur, lo, hi, next);
                cur = next;
            }
            _literalDfas.Add(Dfa.FromNfa(nfa, s, cur));
        }

        foreach (var pref in g.Preferences)
        foreach (var lower in pref.Lower)
            _preferences.Add((pref.Higher, lower));

        foreach (var layout in g.Settings("layout")) _layouts.Add(Layout.Create(layout, this));
    }

    private static Expr Strip(Expr e)
    {
        while (e is Repeat r) e = r.Item;
        return e;
    }

    private readonly int _literalDfaStart;
    private readonly List<Dfa> _literalDfas = new();

    public int KindIndex(string name) => _kindNames.IndexOf(name);

    public LexResult Lex(string text)
    {
        var result = new LexResult { Text = text };
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++) if (text[i] == '\n') starts.Add(i + 1);
        result.LineStarts = starts.ToArray();
        var hasToken = new bool[starts.Count];
        var hasComment = new bool[starts.Count];

        var state = new LexState(this, text);
        var pos = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0; // a byte order mark is not code
        var newline = true;
        while (pos < text.Length)
        {
            if (state.PendingHeredocs.Count > 0 && pos > 0 && text[pos - 1] == '\n')
            {
                var end = state.ConsumeHeredocs(pos);
                pos = end;
                newline = true;
                continue;
            }
            var (len, kinds, literal) = Match(text, pos, state);
            if (len <= 0)
            {
                // No token matches: one character of its own, so parsing can carry on.
                var w = char.IsHighSurrogate(text[pos]) && pos + 1 < text.Length ? 2 : 1;
                if (char.IsWhiteSpace(text[pos]))
                {
                    if (text[pos] == '\n' && !Escaped(text, pos)) newline = true;
                    pos += w;
                    continue;
                }
                Add(result, state, pos, pos + w, 0, -1, ref newline, hasToken);
                pos += w;
                continue;
            }
            var end2 = pos + len;
            if ((kinds & _whitespaceMask) != 0 && literal < 0 && (kinds & ~_whitespaceMask) == 0)
            {
                // Whitespace and comments. Stop at a line break if heredoc bodies are waiting for it.
                if (state.PendingHeredocs.Count > 0)
                {
                    var nl = text.IndexOf('\n', pos, len);
                    if (nl >= 0) end2 = nl + 1;
                }
                var isComment = (kinds & _commentMask) != 0;
                for (var i = pos; i < end2; i++)
                {
                    if (text[i] == '\n')
                    {
                        if (!Escaped(text, i)) newline = true;
                    }
                    else if (!char.IsWhiteSpace(text[i]) && text[i] != '\\')
                    {
                        if (isComment) hasComment[result.LineOf(i)] = true;
                        else hasToken[result.LineOf(i)] = true;
                    }
                }
                pos = end2;
                continue;
            }
            Add(result, state, pos, end2, kinds, literal, ref newline, hasToken);
            pos = end2;
        }

        foreach (var layout in _layouts) layout.Apply(result, this);

        result.CommentOnlyLine = new bool[starts.Count];
        for (var i = 0; i < starts.Count; i++) result.CommentOnlyLine[i] = hasComment[i] && !hasToken[i];
        return result;
    }

    /// <summary>A line break right after a backslash continues the line (C macros, Python, shells).</summary>
    private static bool Escaped(string text, int newlineIndex)
    {
        var k = newlineIndex - 1;
        if (k >= 0 && text[k] == '\r') k--;
        return k >= 0 && text[k] == '\\';
    }

    private void Add(LexResult r, LexState state, int start, int end, ulong kinds, int literal, ref bool newline, bool[] hasToken)
    {
        var t = new Token { Start = start, End = end, Kinds = kinds, Literal = literal, NewlineBefore = newline };
        r.Tokens.Add(t);
        state.Previous = t;
        newline = false;
        var l0 = r.LineOf(start);
        var l1 = r.LineOf(Math.Max(start, end - 1));
        for (var l = l0; l <= l1; l++) hasToken[l] = true;
    }

    /// <summary>Longest match at pos: its length, the named tokens that match it, and its literal index.</summary>
    internal (int Length, ulong Kinds, int Literal) Match(string text, int pos, LexState? state)
    {
        var bestLen = -1;
        ulong bestKinds = 0;
        var bestLiteral = -1;

        // The combined automaton for every DFA-based token and literal.
        var s = 0;
        if (_states.Length == 0) lock (_stateIndex) if (_states.Length == 0) InitialState();
        var cs = _states[0];
        Record(cs, 0, text, pos, ref bestLen, ref bestKinds, ref bestLiteral);
        for (var i = pos; i < text.Length; i++)
        {
            var next = Step(s, text[i]);
            if (next < 0) break;
            s = next;
            Record(_states[s], i - pos + 1, text, pos, ref bestLen, ref bestKinds, ref bestLiteral);
        }

        // Built-in scanners.
        for (var k = 0; k < _kindScanners.Count; k++)
        {
            var sc = _kindScanners[k];
            if (sc == null) continue;
            var end = sc.Scan(text, pos, state);
            if (end <= pos) continue;
            var len = end - pos;
            if (len > bestLen) { bestLen = len; bestKinds = 1UL << k; bestLiteral = -1; }
            else if (len == bestLen) bestKinds |= 1UL << k;
        }

        if (bestLen > 0 && _preferences.Count > 0)
            foreach (var (higher, lower) in _preferences)
            {
                var hi = _kindNames.IndexOf(higher);
                var lo = _kindNames.IndexOf(lower);
                if (hi >= 0 && lo >= 0 && (bestKinds & (1UL << hi)) != 0) bestKinds &= ~(1UL << lo);
            }
        if (bestLen > 0 && bestLiteral < 0)
        {
            // A named token whose text equals a literal also counts as that literal (keywords).
            if (_literalIndex.TryGetValue(text.Substring(pos, bestLen), out var li)) bestLiteral = li;
        }
        return (bestLen, bestKinds, bestLiteral);
    }

    private void Record(CombinedState cs, int len, string text, int pos, ref int bestLen, ref ulong bestKinds, ref int bestLiteral)
    {
        if (cs.AcceptKinds == 0 && cs.AcceptLiteral < 0) return;
        var kinds = cs.AcceptKinds;
        if (cs.HasTrailing)
        {
            for (var k = 0; k < _trailing.Count; k++)
            {
                if ((kinds & (1UL << k)) == 0 || _trailing[k] == null) continue;
                if (_trailing[k]!.LongestMatch(text, pos + len) < 0) kinds &= ~(1UL << k);
            }
        }
        if (kinds == 0 && cs.AcceptLiteral < 0) return;
        if (len == 0) return;
        if (len > bestLen)
        {
            bestLen = len;
            bestKinds = kinds;
            bestLiteral = cs.AcceptLiteral;
        }
    }

    private sealed class CombinedState
    {
        public (int Machine, int State)[] Parts = Array.Empty<(int, int)>();
        public ulong AcceptKinds;
        public int AcceptLiteral = -1;
        public bool HasTrailing;
        public int[] Ascii = Enumerable.Repeat(-2, 128).ToArray(); // -2: not computed
        public readonly System.Collections.Concurrent.ConcurrentDictionary<char, int> Other = new();
    }

    private void InitialState()
    {
        var parts = new List<(int, int)>();
        for (var k = 0; k < _kindDfas.Count; k++) if (_kindDfas[k] != null) parts.Add((k, 0));
        for (var l = 0; l < _literalDfas.Count; l++) parts.Add((_literalDfaStart + l, 0));
        Intern(parts);
    }

    private Dfa MachineDfa(int m) => m < _literalDfaStart ? _kindDfas[m]! : _literalDfas[m - _literalDfaStart];

    private int Intern(List<(int Machine, int State)> parts)
    {
        var key = string.Join(";", parts.Select(p => $"{p.Machine}:{p.State}"));
        if (_stateIndex.TryGetValue(key, out var id)) return id;
        var cs = new CombinedState { Parts = parts.ToArray() };
        foreach (var (m, st) in parts)
        {
            if (!MachineDfa(m).States[st].Accept) continue;
            if (m < _literalDfaStart)
            {
                cs.AcceptKinds |= 1UL << m;
                if (_trailing[m] != null) cs.HasTrailing = true;
            }
            else if (cs.AcceptLiteral < 0) cs.AcceptLiteral = m - _literalDfaStart;
        }
        id = _states.Length;
        _states = _states.Append(cs).ToArray();
        _stateIndex[key] = id;
        return id;
    }

    private int Step(int s, char c)
    {
        var cs = _states[s];
        if (c < 128)
        {
            var cached = cs.Ascii[c];
            if (cached != -2) return cached;
        }
        else if (cs.Other.TryGetValue(c, out var o)) return o;

        var parts = new List<(int, int)>();
        foreach (var (m, st) in cs.Parts)
        {
            var n = MachineDfa(m).States[st].Next(c);
            if (n >= 0) parts.Add((m, n));
        }
        int result;
        lock (_stateIndex) result = parts.Count == 0 ? -1 : Intern(parts);
        if (c < 128) cs.Ascii[c] = result;
        else cs.Other[c] = result;
        return result;
    }

    /// <param name="nested">How many strings with code in them it is inside of.</param>
    internal sealed class LexState(Lexer lexer, string text, int nested = 0)
    {
        public Token? Previous;
        public readonly List<Func<int, int>> PendingHeredocs = new();
        public Lexer Lexer => lexer;
        public string Text => text;

        public int ConsumeHeredocs(int pos)
        {
            foreach (var body in PendingHeredocs.ToList()) pos = body(pos);
            PendingHeredocs.Clear();
            return pos;
        }

        /// <summary>
        /// Skips code embedded in a string (an interpolation) up to its closer, using the whole lexer,
        /// so strings and comments inside it are handled. Returns the offset after the closer.
        /// </summary>
        /// <param name="format">The characters that end the code and begin a format.</param>
        public int SkipEmbedded(int pos, string close, int depth, string format = "")
        {
            var opener = close switch { "}" => "{", ")" => "(", "]" => "[", _ => null };
            // $"{(a ? $"{(b ? $"{c}" : "")}" : "")}": a string in a string in a string.
            var inside = nested < 4 ? new LexState(lexer, text, nested + 1) : null;
            var level = 0;
            var brackets = 0;
            while (pos < text.Length)
            {
                if (level == 0 && string.CompareOrdinal(text, pos, close, 0, close.Length) == 0) return pos + close.Length;
                if (format.Contains(text[pos]) && level == 0 && brackets == 0 && !(pos + 1 < text.Length && text[pos + 1] is '=' or ':') && text[pos - 1] != ':')
                {
                    // After ':' (in Python also a !r conversion) comes a format, which is text and not code: {seconds:#.0}.
                    // Python has {fields} in it.
                    pos++;
                    while (pos < text.Length && text[pos] != '}')
                    {
                        if (text[pos] == '{') pos = SkipEmbedded(pos + 1, "}", depth + 1, format);
                        else if (text[pos] == '\n' && depth > 8) break;
                        else pos++;
                    }
                    return pos < text.Length ? pos + 1 : pos;
                }
                if (depth > 16) { pos++; continue; }
                var (len, _, _) = lexer.Match(text, pos, inside);
                if (len <= 0) len = 1;
                var piece = text.AsSpan(pos, len);
                if (opener != null && piece.SequenceEqual(opener)) level++;
                else if (opener != null && piece.SequenceEqual(close)) level--;
                else if (piece is "(" or "[" or "{") brackets++;
                else if (piece is ")" or "]" or "}") brackets = Math.Max(0, brackets - 1);
                pos += len;
            }
            return pos;
        }
    }
}

/// <summary>Compiles the regular part of the lexical grammar into DFAs.</summary>
internal sealed class TokenCompiler(Dictionary<string, Production> productions, bool ignoreCase)
{
    private readonly HashSet<string> _active = new();

    public Dfa Compile(Expr e, string name)
    {
        var nfa = new Nfa();
        var (s, a) = Build(nfa, e, name);
        return Dfa.FromNfa(nfa, s, a);
    }

    private (int Start, int Accept) Build(Nfa nfa, Expr e, string where)
    {
        switch (e)
        {
            case Literal lit:
            {
                var s = nfa.NewState();
                var cur = s;
                foreach (var c in lit.Value)
                {
                    var next = nfa.NewState();
                    foreach (var (lo, hi) in ignoreCase ? Ranges.CaseInsensitive(c) : new[] { ((int)c, (int)c) })
                        nfa.AddEdge(cur, lo, hi, next);
                    cur = next;
                }
                return (s, cur);
            }
            case CharSet cs:
            {
                var set = Ranges.Normalize(cs.Ranges);
                if (cs.Negated) set = Ranges.Complement(set);
                var s = nfa.NewState();
                var a = nfa.NewState();
                foreach (var (lo, hi) in set) nfa.AddEdge(s, lo, hi, a);
                return (s, a);
            }
            case Seq seq:
            {
                var s = nfa.NewState();
                var cur = s;
                foreach (var item in seq.Items)
                {
                    var (fs, fa) = Build(nfa, item, where);
                    nfa.AddEps(cur, fs);
                    cur = fa;
                }
                return (s, cur);
            }
            case Choice ch:
            {
                var s = nfa.NewState();
                var a = nfa.NewState();
                foreach (var alt in ch.Alternatives)
                {
                    var (fs, fa) = Build(nfa, alt, where);
                    nfa.AddEps(s, fs);
                    nfa.AddEps(fa, a);
                }
                return (s, a);
            }
            case Repeat r:
            {
                var (fs, fa) = Build(nfa, r.Item, where);
                var s = nfa.NewState();
                var a = nfa.NewState();
                nfa.AddEps(s, fs);
                nfa.AddEps(fa, a);
                if (r.Op is '?' or '*') nfa.AddEps(s, a);
                if (r.Op is '*' or '+') nfa.AddEps(fa, fs);
                return (s, a);
            }
            case SeparatedList sl:
            {
                // a ++ b  =  a (b a)*      a ** b  =  (a (b a)*)?
                var expanded = new Seq(new[] { sl.Item, new Repeat(new Seq(new[] { sl.Separator, sl.Item }), '*') });
                return Build(nfa, sl.AtLeastOne ? expanded : new Repeat(expanded, '?'), where);
            }
            case NameRef nr:
            {
                if (!productions.TryGetValue(nr.Name, out var p))
                    throw new EbnfException($"token '{where}' refers to '{nr.Name}', which is not defined after <?TOKENS?>");
                if (!_active.Add(nr.Name))
                    throw new EbnfException($"token '{nr.Name}' is recursive; tokens must be regular (use a <?scanner?> for nesting)");
                try
                {
                    if (Scanner.Find(p.Body) != null)
                        throw new EbnfException($"token '{where}' uses '{nr.Name}', which is handled by a scanner and cannot be part of another token");
                    return Build(nfa, p.Body, nr.Name);
                }
                finally { _active.Remove(nr.Name); }
            }
            case Difference d:
            {
                var left = Compile(d.Left, where);
                var right = Compile(d.Right, where);
                return nfa.Embed(Dfa.Difference(left, right));
            }
            case LookAhead:
                throw new EbnfException($"token '{where}': '&' (look-ahead) is only supported at the end of a whole token");
            case EndOfInput:
                throw new EbnfException($"token '{where}': '$' only makes sense in the EOF production");
            case Instruction pi:
                throw new EbnfException($"token '{where}': <?{pi.Target}?> may only be the whole body of a token");
            default:
                throw new EbnfException($"token '{where}': unsupported construct {e.GetType().Name}");
        }
    }
}
