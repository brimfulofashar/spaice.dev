using System.Text;

namespace VersionControl.Syntax.Grammar;

// The grammar notation of the Railroad Diagram Generator (https://www.bottlecaps.de/rr/ui), which is
// the W3C XML/XQuery EBNF notation as extended by REx. This reader follows rr's own grammar of the
// notation (rr: src/main/java/de/bottlecaps/railroad/core/Parser.ebnf), so a file it accepts can be
// pasted into rr unchanged.

public abstract record Expr;

/// <summary>Items one after another. An empty sequence is the empty string.</summary>
public sealed record Seq(IReadOnlyList<Expr> Items) : Expr;

/// <summary>Alternatives: '|' (unordered) or '/' (ordered: the first alternative that matches wins).</summary>
public sealed record Choice(IReadOnlyList<Expr> Alternatives, bool Ordered) : Expr;

/// <summary>'?', '*' or '+' after an item.</summary>
public sealed record Repeat(Expr Item, char Op) : Expr;

/// <summary>A reference to a production, with an optional REx context ("Name^ctx").</summary>
public sealed record NameRef(string Name) : Expr;

public sealed record Literal(string Value) : Expr;

/// <summary>A character class, a single #xN code, or '.' (any character).</summary>
public sealed record CharSet(IReadOnlyList<(int Lo, int Hi)> Ranges, bool Negated) : Expr
{
    public static CharSet Any { get; } = new(new[] { (0, 0xFFFF) }, false);
}

/// <summary>'$': end of input.</summary>
public sealed record EndOfInput : Expr;

/// <summary>A - B: what A matches, except what B matches.</summary>
public sealed record Difference(Expr Left, Expr Right) : Expr;

/// <summary>A ** B (zero or more A separated by B) and A ++ B (one or more).</summary>
public sealed record SeparatedList(Expr Item, Expr Separator, bool AtLeastOne) : Expr;

/// <summary>A &amp; B: A, provided B follows (B is not consumed).</summary>
public sealed record LookAhead(Expr Main, Expr Ahead) : Expr;

/// <summary>A processing instruction used as an item: &lt;?target contents?&gt;.</summary>
public sealed record Instruction(string Target, string Contents) : Expr;

public sealed class Production
{
    public string Name { get; init; } = "";
    public Expr Body { get; init; } = new Seq(Array.Empty<Expr>());
    public string? Doc { get; init; }
    public bool InTokens { get; init; }
    public bool WsDefinition { get; init; }
    public bool WsExplicit { get; init; }
    public int Line { get; init; }

    /// <summary>"@key value" lines of the doc comment. Keys without a value map to "".</summary>
    public Dictionary<string, string> Tags { get; init; } = new(StringComparer.Ordinal);

    public override string ToString() => Name;
}

public sealed record Preference(string Higher, IReadOnlyList<string> Lower);

public sealed class EbnfGrammar
{
    public List<(string Target, string Contents)> Instructions { get; } = new();
    public List<Production> Productions { get; } = new();
    public List<Preference> Preferences { get; } = new();

    /// <summary>Things that are valid notation but probably not what was meant.</summary>
    public List<string> Warnings { get; } = new();

    public IEnumerable<Production> Syntax => Productions.Where(p => !p.InTokens);
    public IEnumerable<Production> Tokens => Productions.Where(p => p.InTokens);

    public string? Setting(string target) => Instructions.Where(i => i.Target == target).Select(i => i.Contents).FirstOrDefault();
    public IEnumerable<string> Settings(string target) => Instructions.Where(i => i.Target == target).Select(i => i.Contents);

    public static EbnfGrammar Parse(string text, string source = "grammar") => new EbnfReader(text, source).Read();
}

public sealed class EbnfException(string message) : Exception(message);

/// <summary>Recursive-descent reader for the rr notation.</summary>
internal sealed class EbnfReader(string text, string source)
{
    private int _pos;
    private string? _wsOption;

    // Doc comments, as rr's own parser reads them: a /** … */ comment is a DocComment where a production
    // may start next (between productions, or where the current production may end: at the top level of
    // its body, not inside parentheses and not right after '-', '**' or '++'), and must then be followed
    // by a production. Anywhere else it is an ordinary comment. Several doc comments in a row are fine
    // (rr shows the first one); their annotations are merged, the one nearest the production winning.
    private readonly SortedDictionary<int, (int End, string Text)> _docs = new();
    private bool _betweenProductions = true;
    private bool _inBody;
    private int _depth;
    private bool _itemRequired;
    private bool DocContext => _betweenProductions || (_inBody && _depth == 0 && !_itemRequired);

    public EbnfGrammar Read()
    {
        var g = new EbnfGrammar();
        SkipSpace();
        while (TryInstruction(out var pi) && pi.Target is not ("TOKENS" or "ENCORE"))
        {
            g.Instructions.Add(pi);
            SkipSpace();
        }
        if (_lastInstruction is { Target: "TOKENS" or "ENCORE" }) _pos = _lastInstructionStart; // not a grammar-level one

        var inTokens = false;
        while (true)
        {
            _betweenProductions = true;
            SkipSpace();
            if (AtEnd) break;
            if (TryInstruction(out var pi))
            {
                if (pi.Target == "TOKENS") { inTokens = true; continue; }
                if (pi.Target == "ENCORE")
                {
                    SkipSpace();
                    while (TryInstruction(out var enc)) { g.Instructions.Add(enc); SkipSpace(); }
                    if (!AtEnd) Fail("only processing instructions may follow <?ENCORE?>");
                    break;
                }
                Fail($"unexpected processing instruction <?{pi.Target}?> between productions");
            }
            if (inTokens && TryPreference(g)) continue;
            g.Productions.Add(ReadProduction(inTokens));
        }
        if (!g.Syntax.Any()) Fail("a grammar needs at least one production before <?TOKENS?>");
        g.Warnings.AddRange(_warnings);
        return g;
    }

    private (string Target, string Contents)? _lastInstruction;
    private int _lastInstructionStart;

    private bool AtEnd => _pos >= text.Length;

    private Production ReadProduction(bool inTokens)
    {
        var docs = _docs.Where(d => d.Key < _pos).ToList();
        foreach (var d in docs) _docs.Remove(d.Key);
        var doc = docs.Count == 0 ? null : string.Join("\n", docs.Select(d => d.Value.Text));
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var d in docs) foreach (var t in ParseTags(d.Value.Text)) tags[t.Key] = t.Value;
        var line = LineAt(_pos);
        var name = ReadName() ?? (Peek('.') ? Take(".") : null) ?? Fail<string>("expected a production name");
        _betweenProductions = false;
        _inBody = false;
        SkipSpace();
        if (Peek('?')) { _pos++; SkipSpace(); }
        Expect("::=");
        _inBody = true;
        _depth = 0;
        _itemRequired = false;
        SkipSpace();
        Expr body;
        if (Peek('[') && LooksLikeLink()) body = ReadLink();
        else body = ReadChoice(top: true);
        // Options: /* ws: explicit */ or /* ws: definition */ right after the production.
        SkipSpace();
        var wsDef = _wsOption == "definition";
        var wsExp = _wsOption == "explicit";
        _wsOption = null;
        var p = new Production
        {
            Name = name, Body = body, Doc = doc, InTokens = inTokens, WsDefinition = wsDef, WsExplicit = wsExp, Line = line,
            Tags = tags,
        };
        _inBody = false;
        return p;
    }

    private static Dictionary<string, string> ParseTags(string? doc)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        if (doc == null) return tags;
        foreach (var raw in doc.Split('\n'))
        {
            var line = raw.Trim().TrimStart('*').Trim();
            var i = 0;
            while ((i = line.IndexOf('@', i)) >= 0)
            {
                if (i > 0 && !char.IsWhiteSpace(line[i - 1])) { i++; continue; } // user@host, '@interface'

                var j = i + 1;
                while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] == '-')) j++;
                var key = line[(i + 1)..j];
                var next = line.IndexOf(" @", j, StringComparison.Ordinal);
                var value = (next < 0 ? line[j..] : line[j..next]).Trim();
                if (key.Length > 0) tags[key] = value;
                i = next < 0 ? line.Length : next + 1;
            }
        }
        return tags;
    }

    private bool TryPreference(EbnfGrammar g)
    {
        // NameOrString ('>>' | '<<') NameOrString+    or    NCName '\\' NameOrString+
        var save = _pos;
        var first = ReadNameOrString();
        if (first == null) return false;
        _betweenProductions = false;
        SkipSpace();
        if (TakeIf(">>") || TakeIf("<<") || TakeIf("\\\\") || TakeIf("=="))
        {
            var op = text[(_pos - 2).._pos];
            var rest = new List<string>();
            while (true)
            {
                _betweenProductions = rest.Count > 0; // after a name, the next production may start
                SkipSpace();
                var s2 = _pos;
                var n = ReadNameOrString();
                if (n == null) break;
                SkipSpace();
                if (Peek("::=") || Peek(">>") || Peek("<<") || Peek("\\\\") || Peek("?::="))
                {
                    _pos = s2;
                    break;
                }
                rest.Add(n);
            }
            if (op == ">>") g.Preferences.Add(new Preference(first, rest));
            else if (op == "<<") foreach (var r in rest) g.Preferences.Add(new Preference(r, new[] { first }));
            _betweenProductions = true;
            return true;
        }
        _pos = save;
        _betweenProductions = true;
        return false;
    }

    private string? ReadNameOrString()
    {
        if (Peek('"') || Peek('\'')) return "'" + ReadStringLiteral() + "'";
        return ReadName();
    }

    // Choice ::= CompositeExpression ( ( '|' CompositeExpression )+ | ( '/' CompositeExpression )+ )?
    private Expr ReadChoice(bool top)
    {
        var first = ReadAlternative(top);
        SkipSpace();
        char? op = null;
        var alts = new List<Expr> { first };
        while (!AtEnd && (Peek('|') || (Peek('/') && !Peek("/*") && !Peek("//"))))
        {
            var c = text[_pos];
            if (op != null && op != c) Fail("'|' and '/' cannot be mixed in one choice; use parentheses");
            op = c;
            _pos++;
            SkipSpace();
            alts.Add(ReadAlternative(top));
            SkipSpace();
        }
        return alts.Count == 1 ? first : new Choice(alts, op == '/');
    }

    // Alternative ::= CompositeExpression ( '&' CompositeExpression )?
    private Expr ReadAlternative(bool top)
    {
        var main = ReadComposite(top);
        SkipSpace();
        if (Peek('&'))
        {
            _pos++;
            SkipSpace();
            var ahead = ReadComposite(top);
            return new LookAhead(main, ahead);
        }
        return main;
    }

    // CompositeExpression ::= ( Item ( '-' Item | '**' Item | '++' Item | Item* ) )?
    private Expr ReadComposite(bool top)
    {
        SkipSpace();
        if (!StartsItem(top)) return new Seq(Array.Empty<Expr>());
        var first = ReadItem();
        SkipSpace();
        if (Peek("**") || Peek("++"))
        {
            var atLeastOne = text[_pos] == '+';
            _pos += 2;
            _itemRequired = true;
            SkipSpace();
            var separator = ReadItem();
            _itemRequired = false;
            return new SeparatedList(first, separator, atLeastOne);
        }
        if (Peek('-') && !Peek("->"))
        {
            _pos++;
            _itemRequired = true;
            SkipSpace();
            var right = ReadItem();
            _itemRequired = false;
            return new Difference(first, right);
        }
        var items = new List<Expr> { first };
        while (true)
        {
            SkipSpace();
            if (!StartsItem(top)) break;
            items.Add(ReadItem());
        }
        return items.Count == 1 ? first : new Seq(items);
    }

    // Item ::= Primary ( '?' | '*' | '+' )?
    private Expr ReadItem()
    {
        var primary = ReadPrimary();
        if (!AtEnd && text[_pos] is '?' or '*' or '+' && !Peek("?>") && !Peek("**") && !Peek("++"))
        {
            var op = text[_pos++];
            return new Repeat(primary, op);
        }
        return primary;
    }

    private Expr ReadPrimary()
    {
        SkipSpace();
        if (Peek('('))
        {
            _pos++;
            _depth++;
            var required = _itemRequired;
            _itemRequired = false;
            SkipSpace();
            var inner = ReadChoice(top: false);
            SkipSpace();
            Expect(")");
            _depth--;
            _itemRequired = required;
            return inner;
        }
        if (Peek('"') || Peek('\'')) { var s = ReadStringLiteral(); SkipContext(); return new Literal(s); }
        if (Peek("<?")) { TryInstruction(out var pi); return new Instruction(pi.Target, pi.Contents); }
        if (Peek("#x")) return ReadCharCode();
        if (Peek('[')) return ReadCharClass();
        if (Peek('$')) { _pos++; return new EndOfInput(); }
        if (Peek('.') && !IsNameChar(PeekAt(1))) { _pos++; return CharSet.Any; }
        var name = ReadName();
        if (name == null) Fail($"unexpected '{(AtEnd ? "end of file" : text[_pos].ToString())}'");
        SkipContext();
        return new NameRef(name!);
    }

    private void SkipContext()
    {
        if (Peek('^')) { _pos++; ReadName(); }
    }

    /// <summary>Does an item start here, and not the next production (Name ::=) or a token-section directive?</summary>
    private bool StartsItem(bool top)
    {
        if (AtEnd) return false;
        var c = text[_pos];
        if (c is '"' or '\'')
        {
            // A string followed by '<<' or '>>' starts a preference ('[' << UrlIntroducer).
            var at = _pos;
            ReadStringLiteral();
            SkipSpace();
            var preference = Peek(">>") || Peek("<<");
            _pos = at;
            return !preference;
        }
        if (c is '(' or '[' or '$') return true;
        if (Peek("<?")) return !Peek("<?TOKENS?>") && !Peek("<?ENCORE?>");
        if (Peek("#x")) return true;
        if (c == '.' && !IsNameChar(PeekAt(1))) return true;
        if (!IsNameStart(c)) return false;
        // A name followed by '::=' (or '?::=') starts the next production.
        var save = _pos;
        ReadName();
        SkipSpace();
        var isProduction = Peek("::=") || Peek("?::=") || Peek(">>") || Peek("<<") || Peek("\\\\");
        if (!isProduction && Peek('?'))
        {
            var s2 = _pos;
            _pos++;
            SkipSpace();
            isProduction = Peek("::=");
            _pos = s2;
        }
        _pos = save;
        return !isProduction;
    }

    private Expr ReadCharCode()
    {
        var c = ReadCode();
        return new CharSet(new[] { (c, c) }, false);
    }

    private int ReadCode()
    {
        Expect("#x");
        var start = _pos;
        while (!AtEnd && Uri.IsHexDigit(text[_pos])) _pos++;
        if (_pos == start) Fail("expected hex digits after #x");
        var v = Convert.ToInt32(text[start.._pos], 16);
        return Math.Min(v, 0xFFFF);
    }

    private Expr ReadCharClass()
    {
        Expect("[");
        var negated = false;
        if (Peek('^')) { negated = true; _pos++; }
        var ranges = new List<(int, int)>();
        while (!AtEnd && text[_pos] != ']')
        {
            int lo = Peek("#x") ? ReadCode() : ReadClassChar();
            var hi = lo;
            if (Peek('-') && PeekAt(1) != ']')
            {
                _pos++;
                hi = Peek("#x") ? ReadCode() : ReadClassChar();
            }
            if (hi < lo) Fail("character range is reversed");
            ranges.Add((lo, hi));
        }
        Expect("]");
        if (ranges.Count == 0) Fail("empty character class");
        return new CharSet(ranges, negated);
    }

    private int ReadClassChar()
    {
        var c = text[_pos];
        if (c is '\t' or '\n' or '\r') Fail("tab and line breaks must be written as #x9, #xA, #xD in a character class");
        _pos++;
        if (char.IsHighSurrogate(c) && !AtEnd && char.IsLowSurrogate(text[_pos])) _pos++;
        return c;
    }

    private Expr ReadLink()
    {
        var start = _pos;
        var end = text.IndexOf(']', _pos);
        if (end < 0) Fail("unterminated link");
        _pos = end + 1;
        return new Instruction("link", text[(start + 1)..end]);
    }

    private bool LooksLikeLink()
    {
        var end = text.IndexOf(']', _pos);
        return end > 0 && text.AsSpan(_pos, end - _pos).IndexOf("://") > 0;
    }

    private string ReadStringLiteral()
    {
        var q = text[_pos++];
        var start = _pos;
        while (!AtEnd && text[_pos] != q)
        {
            if (text[_pos] is '\t' or '\n' or '\r') Fail("string literals cannot contain tabs or line breaks");
            _pos++;
        }
        if (AtEnd) Fail("unterminated string literal");
        var s = text[start.._pos];
        _pos++;
        if (s.Length == 0) Fail("empty string literal");
        return s;
    }

    private string? ReadName()
    {
        if (AtEnd || !IsNameStart(text[_pos])) return null;
        var start = _pos;
        _pos++;
        while (!AtEnd && IsNameChar(text[_pos])) _pos++;
        // A trailing '.' or '-' followed by something that is not a name character belongs to the name only
        // when more name characters follow; "a.b" is one name, but "x ." ends at x.
        return text[start.._pos];
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark;

    private bool TryInstruction(out (string Target, string Contents) pi)
    {
        pi = default;
        if (!Peek("<?")) return false;
        _lastInstructionStart = _pos;
        _pos += 2;
        var name = ReadName() ?? Fail<string>("expected a processing instruction name after <?");
        var end = text.IndexOf("?>", _pos, StringComparison.Ordinal);
        if (end < 0) Fail("unterminated processing instruction");
        var contents = text[_pos..end].Trim();
        _pos = end + 2;
        pi = (name, contents);
        _lastInstruction = pi;
        return true;
    }

    /// <summary>Skips whitespace and comments. A doc comment is kept for the next production.</summary>
    private void SkipSpace()
    {
        while (!AtEnd)
        {
            var c = text[_pos];
            if (c is ' ' or '\t' or '\r' or '\n') { _pos++; continue; }
            if (Peek("/*"))
            {
                var end = text.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                if (end < 0) Fail("unterminated comment");
                var inner = text[(_pos + 2)..end];
                var trimmed = inner.Trim();
                if (trimmed.StartsWith("ws:", StringComparison.Ordinal)) _wsOption = trimmed[3..].Trim();
                else if (inner.StartsWith('*') && DocContext)
                {
                    var docStart = _pos;
                    _pos = end + 2;
                    if (!ProductionFollows())
                    {
                        _pos = docStart;
                        Fail("rr reads this /** … */ as the doc comment of a production, but no production follows it; make it a /* … */ comment or move it before a production");
                    }
                    _docs[docStart] = (end + 2, inner[1..]);
                    continue;
                }
                else if (inner.StartsWith('*') && ParseTags(inner[1..]).Count > 0)
                {
                    var w = $"{source}:{LineAt(_pos)}: this /** … */ is not right before a production, so rr and ChangeGraph read it as an ordinary comment and its annotations are ignored";
                    if (!_warnings.Contains(w)) _warnings.Add(w);
                }
                _pos = end + 2;
                continue;
            }
            if (Peek("//"))
            {
                while (!AtEnd && text[_pos] != '\n') _pos++;
                continue;
            }
            break;
        }
    }

    private readonly List<string> _warnings = new();

    /// <summary>Is the next thing (after blanks and other comments) the start of a production?</summary>
    private bool ProductionFollows()
    {
        var save = _pos;
        try
        {
            while (!AtEnd)
            {
                if (text[_pos] is ' ' or '\t' or '\r' or '\n') { _pos++; continue; }
                if (Peek("//")) { while (!AtEnd && text[_pos] != '\n') _pos++; continue; }
                if (Peek("/*"))
                {
                    var end = text.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                    if (end < 0) return true; // reported later as an unterminated comment
                    _pos = end + 2;
                    continue;
                }
                break;
            }
            if (ReadName() == null && !(Peek('.') && TakeIf("."))) return false;
            while (!AtEnd && text[_pos] is ' ' or '\t' or '\r' or '\n') _pos++;
            return Peek("::=") || Peek("?::=") || (Peek('?') && text.IndexOf("::=", _pos, StringComparison.Ordinal) is var k && k > _pos && text[(_pos + 1)..k].Trim().Length == 0);
        }
        finally { _pos = save; }
    }

    private bool Peek(char c) => !AtEnd && text[_pos] == c;
    private bool Peek(string s) => string.CompareOrdinal(text, _pos, s, 0, s.Length) == 0 && _pos + s.Length <= text.Length;
    private char PeekAt(int k) => _pos + k < text.Length ? text[_pos + k] : '\0';
    private bool TakeIf(string s) { if (!Peek(s)) return false; _pos += s.Length; return true; }
    private string Take(string s) { _pos += s.Length; return s; }

    private void Expect(string s)
    {
        if (!Peek(s)) Fail($"expected '{s}'");
        _pos += s.Length;
    }

    private int LineAt(int pos)
    {
        var line = 1;
        for (var i = 0; i < pos && i < text.Length; i++) if (text[i] == '\n') line++;
        return line;
    }

    private void Fail(string message) => throw new EbnfException($"{source}:{LineAt(_pos)}: {message}");
    private T Fail<T>(string message) => throw new EbnfException($"{source}:{LineAt(_pos)}: {message}");
}
