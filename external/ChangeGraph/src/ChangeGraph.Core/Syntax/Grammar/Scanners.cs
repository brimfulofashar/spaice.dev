namespace ChangeGraph.Syntax.Grammar;

/// <summary>
/// Built-in matchers for the lexical constructs that are not regular, so EBNF cannot define them.
/// A token production names one with &lt;?scanner name key=value …?&gt; somewhere in its body; the rest of
/// the body is an approximation that keeps the railroad diagram readable.
/// </summary>
internal abstract class Scanner
{
    public static IReadOnlyList<string> Names { get; } = new[]
    {
        "virtual", "nested-comment", "raw-string", "cpp-raw-string", "long-bracket", "swift-raw-string", "dollar-quote",
        "csharp-string", "interpolated", "line-delimited", "heredoc", "regex", "python-string", "percent-literal", "pattern",
    };

    /// <summary>Offset after the token that starts at pos, or -1.</summary>
    public abstract int Scan(string text, int pos, Lexer.LexState? state);

    public static Scanner? Find(Expr e)
    {
        var pi = FindInstruction(e);
        return pi == null ? null : Create(pi.Contents);
    }

    private static Instruction? FindInstruction(Expr e) => e switch
    {
        Instruction { Target: "scanner" } pi => pi,
        Seq s => s.Items.Select(FindInstruction).FirstOrDefault(x => x != null),
        Choice c => c.Alternatives.Select(FindInstruction).FirstOrDefault(x => x != null),
        Repeat r => FindInstruction(r.Item),
        Difference d => FindInstruction(d.Left),
        LookAhead la => FindInstruction(la.Main),
        _ => null,
    };

    public static Scanner Create(string contents)
    {
        var parts = contents.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new EbnfException("<?scanner?> needs a name");
        var args = new Args(parts.Skip(1));
        return parts[0] switch
        {
            "virtual" => new VirtualScanner(),
            "nested-comment" => new NestedComment(args.Positional(0, "/*"), args.Positional(1, "*/")),
            "raw-string" => new RustRawString(args.List("prefix", "r br cr")),
            "cpp-raw-string" => new CppRawString(args.List("prefix", "R u8R uR UR LR")),
            "long-bracket" => new LongBracket(args.Get("prefix", "")),
            "swift-raw-string" => new SwiftRawString(),
            "dollar-quote" => new DollarQuote(),
            "csharp-string" => new CSharpString(),
            "interpolated" => new Interpolated(args),
            "line-delimited" => new LineDelimited(args.Get("open", "@\""), args.Get("close", "\"@")),
            "heredoc" => new Heredoc(args.Get("style", "shell")),
            "regex" => new RegexLiteral(args.List("after", "")),
            "python-string" => new PythonString(),
            "percent-literal" => new PercentLiteral(),
            "pattern" => new Pattern(args.List("after", ""), args.Get("close", ")")),
            _ => throw new EbnfException($"unknown scanner '{parts[0]}' (known: {string.Join(", ", Names)})"),
        };
    }

    internal sealed class Args
    {
        private readonly List<string> _positional = new();
        private readonly List<(string Key, string Value)> _named = new();

        public Args(IEnumerable<string> parts)
        {
            foreach (var p in parts)
            {
                var eq = p.IndexOf('=');
                if (eq > 0 && p[..eq].All(char.IsLetter)) _named.Add((p[..eq], p[(eq + 1)..]));
                else _positional.Add(p);
            }
        }

        public string Positional(int i, string fallback) => i < _positional.Count ? _positional[i] : fallback;
        public string Get(string key, string fallback) => _named.Where(n => n.Key == key).Select(n => n.Value).DefaultIfEmpty(fallback).First();
        public IEnumerable<string> All(string key) => _named.Where(n => n.Key == key).Select(n => n.Value);
        public string[] List(string key, string fallback) => Get(key, fallback).Split(',', ' ').Where(s => s.Length > 0).ToArray();
    }

    protected static bool At(string text, int pos, string s)
        => s.Length > 0 && pos + s.Length <= text.Length && string.CompareOrdinal(text, pos, s, 0, s.Length) == 0;

    /// <summary>Does the previous token end a value (so '/' or '%' after it is an operator)?</summary>
    protected static bool AfterValue(Lexer.LexState? state, ICollection<string> keywordsAllowingExpression)
    {
        if (state?.Previous is not { } prev) return false;
        var t = state.Text[prev.Start..prev.End];
        if (t.Length == 0) return false;
        if (keywordsAllowingExpression.Contains(t)) return false;
        var c = t[^1];
        return char.IsLetterOrDigit(c) || c is '_' or '$' or ')' or ']' or '}' or '"' or '\'' or '`';
    }

    private sealed class VirtualScanner : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state) => -1;
    }

    private sealed class NestedComment(string open, string close) : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (!At(text, pos, open)) return -1;
            var level = 0;
            var i = pos;
            while (i < text.Length)
            {
                if (At(text, i, open)) { level++; i += open.Length; continue; }
                if (At(text, i, close)) { level--; i += close.Length; if (level == 0) return i; continue; }
                i++;
            }
            return text.Length;
        }
    }

    private sealed class RustRawString(string[] prefixes) : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            foreach (var p in prefixes)
            {
                if (!At(text, pos, p)) continue;
                var i = pos + p.Length;
                var hashes = 0;
                while (i < text.Length && text[i] == '#') { hashes++; i++; }
                if (i >= text.Length || text[i] != '"') continue;
                i++;
                var close = "\"" + new string('#', hashes);
                var end = text.IndexOf(close, i, StringComparison.Ordinal);
                return end < 0 ? text.Length : end + close.Length;
            }
            return -1;
        }
    }

    private sealed class CppRawString(string[] prefixes) : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            foreach (var p in prefixes)
            {
                if (!At(text, pos, p + "\"")) continue;
                var i = pos + p.Length + 1;
                var d = i;
                while (i < text.Length && i - d <= 16 && text[i] != '(' && !char.IsWhiteSpace(text[i]) && text[i] is not (')' or '\\')) i++;
                if (i >= text.Length || text[i] != '(') return -1;
                var close = ")" + text[d..i] + "\"";
                var end = text.IndexOf(close, i + 1, StringComparison.Ordinal);
                return end < 0 ? text.Length : end + close.Length;
            }
            return -1;
        }
    }

    /// <summary>Lua long brackets: [[ … ]], [==[ … ]==], optionally after a prefix such as "--".</summary>
    private sealed class LongBracket(string prefix) : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (prefix.Length > 0 && !At(text, pos, prefix)) return -1;
            var i = pos + prefix.Length;
            if (i >= text.Length || text[i] != '[') return -1;
            i++;
            var level = 0;
            while (i < text.Length && text[i] == '=') { level++; i++; }
            if (i >= text.Length || text[i] != '[') return -1;
            var close = "]" + new string('=', level) + "]";
            var end = text.IndexOf(close, i + 1, StringComparison.Ordinal);
            return end < 0 ? text.Length : end + close.Length;
        }
    }

    private sealed class SwiftRawString : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            var i = pos;
            var hashes = 0;
            while (i < text.Length && text[i] == '#') { hashes++; i++; }
            if (hashes == 0 || i >= text.Length || text[i] != '"') return -1;
            var quotes = At(text, i, "\"\"\"") ? "\"\"\"" : "\"";
            var close = quotes + new string('#', hashes);
            var end = text.IndexOf(close, i + quotes.Length, StringComparison.Ordinal);
            return end < 0 ? text.Length : end + close.Length;
        }
    }

    private sealed class DollarQuote : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (!At(text, pos, "$")) return -1;
            var i = pos + 1;
            if (i < text.Length && (char.IsLetter(text[i]) || text[i] == '_'))
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            if (i >= text.Length || text[i] != '$') return -1;
            var tag = text[pos..(i + 1)];
            var end = text.IndexOf(tag, i + 1, StringComparison.Ordinal);
            return end < 0 ? text.Length : end + tag.Length;
        }
    }

    /// <summary>
    /// C# strings with a prefix or raw quotes: verbatim @"…", interpolated $"…{…}…", $@"…", raw """…""" and
    /// interpolated raw $$"""…{{…}}…""" (C# 11).
    /// </summary>
    private sealed class CSharpString : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            var i = pos;
            var dollars = 0;
            var verbatim = false;
            while (i < text.Length && (text[i] == '$' || text[i] == '@'))
            {
                if (text[i] == '$') dollars++; else verbatim = true;
                i++;
            }
            if (i >= text.Length || text[i] != '"') return -1;
            var quotes = 0;
            while (i + quotes < text.Length && text[i + quotes] == '"') quotes++;
            if (quotes >= 3)
            {
                // Raw string: closes with the same number of quotes; holes open with `dollars` braces.
                var close = new string('"', quotes);
                var j = i + quotes;
                while (j < text.Length)
                {
                    if (At(text, j, close)) return j + quotes;
                    if (dollars > 0 && At(text, j, new string('{', dollars)))
                    {
                        j = state?.SkipEmbedded(j + dollars, new string('}', 1), 1) ?? j + dollars;
                        while (j < text.Length && text[j] == '}') j++;
                        continue;
                    }
                    j++;
                }
                return text.Length;
            }
            if (dollars == 0 && !verbatim) return -1; // plain "…" strings are regular; the DFA handles them
            var k = i + 1;
            while (k < text.Length)
            {
                var c = text[k];
                if (c == '"')
                {
                    if (verbatim && k + 1 < text.Length && text[k + 1] == '"') { k += 2; continue; }
                    return k + 1;
                }
                if (!verbatim && c == '\\') { k += 2; continue; }
                if (!verbatim && c == '\n') return k;
                if (dollars > 0 && c == '{')
                {
                    if (k + 1 < text.Length && text[k + 1] == '{') { k += 2; continue; }
                    k = state?.SkipEmbedded(k + 1, "}", 1) ?? k + 1;
                    continue;
                }
                k++;
            }
            return text.Length;
        }
    }

    /// <summary>
    /// A quoted string with embedded code: open=" close=" escape=\ hole=${...} hole=$(...) multiline=yes
    /// doubled=yes (two closers stand for one). Holes are skipped with the full lexer, so quotes and
    /// comments inside them are handled.
    /// </summary>
    private sealed class Interpolated : Scanner
    {
        private readonly string _open;
        private readonly string _close;
        private readonly string? _escape;
        private readonly bool _multiline;
        private readonly bool _doubled;
        private readonly List<(string Open, string Close)> _holes = new();

        public Interpolated(Args args)
        {
            _open = args.Get("open", "\"");
            _close = args.Get("close", _open);
            var esc = args.Get("escape", "\\");
            _escape = esc == "none" ? null : esc;
            _multiline = args.Get("multiline", "no") == "yes";
            _doubled = args.Get("doubled", "no") == "yes";
            foreach (var h in args.All("hole"))
            {
                var dots = h.IndexOf("...", StringComparison.Ordinal);
                if (dots <= 0) throw new EbnfException($"hole '{h}' must look like open...close, e.g. ${{...}}");
                _holes.Add((h[..dots], h[(dots + 3)..]));
            }
        }

        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (!At(text, pos, _open)) return -1;
            var i = pos + _open.Length;
            while (i < text.Length)
            {
                var hole = _holes.FirstOrDefault(h => At(text, i, h.Open));
                if (hole.Open != null)
                {
                    i = state?.SkipEmbedded(i + hole.Open.Length, hole.Close, 1) ?? i + hole.Open.Length;
                    continue;
                }
                if (_escape != null && At(text, i, _escape)) { i += _escape.Length + 1; continue; }
                if (At(text, i, _close))
                {
                    if (_doubled && At(text, i + _close.Length, _close)) { i += 2 * _close.Length; continue; }
                    return i + _close.Length;
                }
                if (text[i] == '\n' && !_multiline) return i;
                i++;
            }
            return text.Length;
        }
    }

    /// <summary>Strings whose closer must start a line: PowerShell here-strings @" … "@.</summary>
    private sealed class LineDelimited(string open, string close) : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (!At(text, pos, open)) return -1;
            var i = text.IndexOf('\n', pos);
            while (i >= 0 && i + 1 < text.Length)
            {
                var j = i + 1;
                while (j < text.Length && text[j] is ' ' or '\t') j++;
                if (At(text, j, close)) return j + close.Length;
                i = text.IndexOf('\n', j);
            }
            return text.Length;
        }
    }

    /// <summary>
    /// Heredocs. The operator and tag are the token; the body (from the next line to the closing tag)
    /// is skipped as soon as the lexer reaches the next line. Styles: shell (&lt;&lt;TAG, &lt;&lt;-TAG,
    /// &lt;&lt;'TAG'), ruby (&lt;&lt;~TAG, &lt;&lt;-TAG, &lt;&lt;TAG with quotes), php (&lt;&lt;&lt;TAG, &lt;&lt;&lt;'TAG', &lt;&lt;&lt;"TAG").
    /// </summary>
    private sealed class Heredoc(string style) : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            var i = pos;
            var indented = false;
            if (style == "php")
            {
                if (!At(text, i, "<<<")) return -1;
                i += 3;
                while (i < text.Length && text[i] is ' ' or '\t') i++;
                indented = true;
            }
            else
            {
                if (!At(text, i, "<<") || At(text, i, "<<<") || (i > 0 && text[i - 1] == '<')) return -1;
                i += 2;
                if (i < text.Length && (text[i] == '-' || (style == "ruby" && text[i] == '~'))) { indented = true; i++; }
                if (style == "shell") { while (i < text.Length && text[i] is ' ' or '\t') i++; }
            }
            if (i >= text.Length) return -1;
            var quote = text[i] is '\'' or '"' or '`' ? text[i] : '\0';
            if (quote != '\0') i++;
            var tagStart = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            if (i == tagStart || !(char.IsLetter(text[tagStart]) || text[tagStart] == '_')) return -1;
            var tag = text[tagStart..i];
            if (style == "ruby" && quote == '\0' && !indented && !char.IsUpper(tag[0]) && tag != tag.ToUpperInvariant())
            {
                // `a <<b` is a shift; Ruby's bare heredoc tags are conventionally upper case.
                if (AfterValue(state, Array.Empty<string>())) return -1;
            }
            if (style == "ruby" && AfterValue(state, Array.Empty<string>()) && (pos == 0 || text[pos - 1] != ' ' || (pos + 2 < text.Length && text[pos + 2] == ' ')))
                return -1;
            if (quote != '\0')
            {
                if (i >= text.Length || text[i] != quote) return -1;
                i++;
            }
            if (state != null)
            {
                var closeTag = tag;
                var anyIndent = indented || style == "php";
                state.PendingHeredocs.Add(bodyStart =>
                {
                    var line = bodyStart;
                    while (line < text.Length)
                    {
                        var j = line;
                        if (anyIndent) while (j < text.Length && text[j] is ' ' or '\t') j++;
                        if (At(text, j, closeTag))
                        {
                            var k = j + closeTag.Length;
                            if (k >= text.Length || !(char.IsLetterOrDigit(text[k]) || text[k] == '_'))
                                return style == "php" ? k : SkipLine(text, k);
                        }
                        var nl = text.IndexOf('\n', line);
                        if (nl < 0) return text.Length;
                        line = nl + 1;
                    }
                    return text.Length;
                });
            }
            return i;
        }

        private static int SkipLine(string text, int k)
        {
            var nl = text.IndexOf('\n', k);
            return nl < 0 ? text.Length : nl + 1;
        }
    }

    /// <summary>Regular-expression literals /…/flags where an expression may start (JavaScript, Ruby).</summary>
    private sealed class RegexLiteral(string[] keywords) : Scanner
    {
        private readonly HashSet<string> _keywords = new(keywords, StringComparer.Ordinal);

        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (pos >= text.Length || text[pos] != '/' || At(text, pos, "//") || At(text, pos, "/*")) return -1;
            if (AfterValue(state, _keywords)) return -1;
            var i = pos + 1;
            var inClass = false;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '\n') return -1;
                if (c == '\\') { i += 2; continue; }
                if (c == '[') inClass = true;
                else if (c == ']') inClass = false;
                else if (c == '/' && !inClass)
                {
                    i++;
                    while (i < text.Length && char.IsLetter(text[i])) i++;
                    return i;
                }
                i++;
            }
            return -1;
        }
    }

    /// <summary>
    /// A pattern that ends at an unmatched closing character on the same line, allowed only after one of
    /// the given tokens: the shell's case patterns (prod|dev) ), whose ')' has no '('.
    /// </summary>
    private sealed class Pattern(string[] after, string close) : Scanner
    {
        private readonly HashSet<string> _after = new(after, StringComparer.Ordinal);

        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (state?.Previous is not { } prev || !_after.Contains(text[prev.Start..prev.End])) return -1;
            var i = pos;
            if (i < text.Length && text[i] == '(') i++;
            var depth = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (c is '\n' or ';' or '&' or '<' or '>' or '`') return -1;
                if (c == '\\') { i += 2; continue; }
                if (c is '"' or '\'')
                {
                    var end = text.IndexOf(c, i + 1);
                    if (end < 0) return -1;
                    i = end + 1;
                    continue;
                }
                if (c == '(') depth++;
                else if (At(text, i, close))
                {
                    if (depth == 0) return i == pos ? -1 : i + close.Length;
                    depth--;
                }
                i++;
            }
            return -1;
        }
    }

    /// <summary>Python strings: prefixes r b u f t (any order, any case), single or triple quotes, f/t holes.</summary>
    private sealed class PythonString : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            var i = pos;
            var raw = false;
            var holes = false;
            while (i < text.Length && i - pos < 3 && "rRbBuUfFtT".Contains(text[i]))
            {
                var c = char.ToLowerInvariant(text[i]);
                if (c == 'r') raw = true;
                if (c is 'f' or 't') holes = true;
                i++;
            }
            if (i >= text.Length || text[i] is not ('\'' or '"')) return -1;
            if (i > pos && pos > 0 && (char.IsLetterOrDigit(text[pos - 1]) || text[pos - 1] == '_')) return -1;
            var q = text[i];
            var triple = At(text, i, new string(q, 3));
            var close = triple ? new string(q, 3) : q.ToString();
            i += close.Length;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '\\') { i += 2; continue; }
                if (At(text, i, close)) return i + close.Length;
                if (c == '\n' && !triple) return i;
                if (holes && c == '{')
                {
                    if (i + 1 < text.Length && text[i + 1] == '{') { i += 2; continue; }
                    i = state?.SkipEmbedded(i + 1, "}", 1, formatSpec: true) ?? i + 1;
                    continue;
                }
                i++;
            }
            _ = raw;
            return text.Length;
        }
    }

    /// <summary>Ruby percent literals: %w[…], %Q{…}, %(…), %r!…! (bracket delimiters nest).</summary>
    private sealed class PercentLiteral : Scanner
    {
        public override int Scan(string text, int pos, Lexer.LexState? state)
        {
            if (pos >= text.Length || text[pos] != '%') return -1;
            var i = pos + 1;
            var letter = i < text.Length && "qQwWiIrsx".Contains(text[i]);
            if (letter) i++;
            if (i >= text.Length) return -1;
            var open = text[i];
            if (char.IsLetterOrDigit(open) || char.IsWhiteSpace(open) || open == '=') return -1;
            if (!letter && AfterValue(state, Array.Empty<string>())) return -1;
            var close = open switch { '(' => ')', '[' => ']', '{' => '}', '<' => '>', _ => open };
            var level = 1;
            i++;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '\\') { i += 2; continue; }
                if (c == close && --level == 0) return i + 1;
                if (c == open && open != close) level++;
                i++;
            }
            return text.Length;
        }
    }
}

/// <summary>
/// Token-stream rules that the specs define in prose: Python's INDENT/DEDENT/NEWLINE, Scala 3's optional
/// braces, Go's automatic semicolons. Named in the grammar with &lt;?layout name key=value …?&gt;.
/// </summary>
internal abstract class Layout
{
    public abstract void Apply(LexResult r, Lexer lexer);

    public static Layout Create(string contents, Lexer lexer)
    {
        var parts = contents.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var args = new Scanner.Args(parts.Skip(1));
        return parts.Length == 0 ? throw new EbnfException("<?layout?> needs a name") : parts[0] switch
        {
            "offside" => new Offside(args),
            "semicolons" => new Semicolons(args),
            _ => throw new EbnfException($"unknown layout '{parts[0]}' (known: offside, semicolons)"),
        };
    }

    protected static Token Virtual(Lexer lexer, int at, string kindName, string? literalText)
    {
        var kind = lexer.KindIndex(kindName);
        var lit = literalText == null ? -1 : Array.IndexOf(lexer.Literals.ToArray(), literalText);
        return new Token
        {
            Start = at, End = at, Virtual = true, Kinds = kind >= 0 ? 1UL << kind : 0, Literal = lit,
        };
    }

    /// <summary>
    /// Indentation blocks. Python (default): NEWLINE ends each logical line outside brackets and
    /// INDENT/DEDENT mark indentation changes. With after=":,=,…" (Scala 3), INDENT is only inserted when
    /// the previous line ends with one of those tokens, and no NEWLINE tokens are produced.
    /// </summary>
    private sealed class Offside(Scanner.Args args) : Layout
    {
        public override void Apply(LexResult r, Lexer lexer)
        {
            var indentName = args.Get("indent", "INDENT");
            var dedentName = args.Get("dedent", "DEDENT");
            var newlineName = args.Get("newline", "NEWLINE");
            var after = args.List("after", "");
            var emitNewline = after.Length == 0 && lexer.KindIndex(newlineName) >= 0;
            // Scala 3: braces open regions of their own, whose width is that of the next line, and
            // indentation regions open inside them too.
            var bracesOpen = args.Get("braces", "close") == "open";
            var src = r.Tokens;
            var output = new List<Token>(src.Count + src.Count / 4);
            var regions = new List<(int Width, bool Brace)> { (0, false) };
            var depth = 0;
            for (var i = 0; i < src.Count; i++)
            {
                var t = src[i];
                var text = r.TextOf(t);
                if (t.NewlineBefore && i > 0 && depth == 0)
                {
                    var col = Column(r, t.Start);
                    var prevText = r.TextOf(src[i - 1]);
                    if (emitNewline) output.Add(Virtual(lexer, src[i - 1].End, newlineName, null));
                    if (col > regions[^1].Width && (after.Length == 0 || after.Contains(prevText)))
                    {
                        regions.Add((col, false));
                        output.Add(Virtual(lexer, t.Start, indentName, null));
                    }
                    else
                    {
                        while (regions.Count > 1 && !regions[^1].Brace && col < regions[^1].Width)
                        {
                            regions.RemoveAt(regions.Count - 1);
                            output.Add(Virtual(lexer, src[i - 1].End, dedentName, null));
                        }
                    }
                }
                if (bracesOpen && text == "}")
                {
                    // Close the indentation regions opened inside the braces first.
                    while (regions.Count > 1 && !regions[^1].Brace)
                    {
                        regions.RemoveAt(regions.Count - 1);
                        output.Add(Virtual(lexer, t.Start, dedentName, null));
                    }
                    if (regions.Count > 1) regions.RemoveAt(regions.Count - 1);
                }
                if (text is "(" or "[" || (text == "{" && !bracesOpen)) depth++;
                else if (text is ")" or "]" || (text == "}" && !bracesOpen)) depth = Math.Max(0, depth - 1);
                output.Add(t);
                if (bracesOpen && text == "{")
                {
                    // The region's width is the indentation of the first line after the brace.
                    var k = i + 1;
                    while (k < src.Count && !src[k].NewlineBefore) k++;
                    var width = k < src.Count ? Column(r, src[k].Start) : LineIndent(r, t.Start);
                    regions.Add((width, true));
                }
            }
            var end = src.Count > 0 ? src[^1].End : 0;
            if (emitNewline && src.Count > 0) output.Add(Virtual(lexer, end, newlineName, null));
            for (var k = regions.Count - 1; k >= 1; k--)
                if (!regions[k].Brace) output.Add(Virtual(lexer, end, dedentName, null));
            r.Tokens = output;
        }

        private static int LineIndent(LexResult r, int offset)
        {
            var line = r.LineOf(offset);
            var col = 0;
            for (var i = r.LineStarts[line]; i < r.Text.Length && r.Text[i] is ' ' or '\t'; i++)
                col = r.Text[i] == '\t' ? (col / 8 + 1) * 8 : col + 1;
            return col;
        }

        private static int Column(LexResult r, int offset)
        {
            var line = r.LineOf(offset);
            var col = 0;
            for (var i = r.LineStarts[line]; i < offset; i++)
                col = r.Text[i] == '\t' ? (col / 8 + 1) * 8 : col + 1;
            return col;
        }
    }

    /// <summary>Go: a ';' is inserted after the last token of a line if it is one of after=… (kinds or texts).</summary>
    private sealed class Semicolons(Scanner.Args args) : Layout
    {
        public override void Apply(LexResult r, Lexer lexer)
        {
            var after = args.List("after", "");
            var kinds = 0UL;
            var texts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in after)
            {
                var k = lexer.KindIndex(a);
                if (k >= 0) kinds |= 1UL << k;
                else texts.Add(a);
            }
            var src = r.Tokens;
            var output = new List<Token>(src.Count + src.Count / 3);
            for (var i = 0; i < src.Count; i++)
            {
                output.Add(src[i]);
                var lineEnds = i + 1 == src.Count || src[i + 1].NewlineBefore;
                if (!lineEnds) continue;
                var t = src[i];
                if ((t.Kinds & kinds) != 0 || texts.Contains(r.TextOf(t)))
                    output.Add(Virtual(lexer, t.End, "", ";"));
            }
            r.Tokens = output;
        }
    }
}
