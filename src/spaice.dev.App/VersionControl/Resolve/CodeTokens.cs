using VersionControl.Syntax;
using VersionControl.Syntax.Grammar;

namespace VersionControl.Resolve;

internal enum TokKind { Word, Number, String, Punct, Open, Close, End }

/// <summary>A token as the resolver sees it: the lexer's tokens with operators joined and strings opened up.</summary>
internal struct Tok
{
    public string Text;
    public TokKind Kind;
    public int Line;

    /// <summary>Where it begins in the file, when it was just read; -1 inside a string. It isn't kept in the cache.</summary>
    public int Start;

    /// <summary>For an opening or closing bracket, the index of its partner, or -1.</summary>
    public int Match;

    /// <summary>First token on its line.</summary>
    public bool NewLine;

    /// <summary>No white space before it.</summary>
    public bool Adjacent;

    /// <summary>Written with the language's variable sigil ($order), which Text leaves out.</summary>
    public bool Var;

    /// <summary>A reserved word.</summary>
    public bool Reserved;

    /// <summary>Holds the token itself inside a string (the brackets around embedded code).</summary>
    public bool Hole;

    public readonly bool Is(string s) => Text == s && Kind != TokKind.String;
    public readonly bool Name => Kind == TokKind.Word && !Reserved;
    public override readonly string ToString() => $"{Kind} {Text}";
}

/// <summary>Turns a file's text into the resolver's tokens.</summary>
internal sealed class CodeTokens(ResolveRules rules, OutlineGrammar grammar)
{
    // Longest first. Only joined when the characters touch.
    private static readonly string[] Operators =
    {
        "<<-", "->>", "...", "..<", "?->", "===", "!==", "<=>", "&&=", "||=", "??=",
        "->", "=>", "::", ":=", "?.", "??", "||", "&&", "==", "!=", "<=", "+=", "-=", "*=", "/=", "%=", "|>", "..", "!!", "|=", "&=",
    };

    private readonly ulong _strings = Kinds(grammar, n => n.Contains("String", StringComparison.Ordinal) || n.Contains("Quoted", StringComparison.Ordinal)
        || n.Contains("Heredoc", StringComparison.OrdinalIgnoreCase) || n is "Template" or "Character" or "Char" or "CharacterLiteral" or "Regex" or "Rune" or "RegularExpression" or "Nowdoc" or "Symbol");
    private readonly ulong _identifiers = grammar.IdentifierKinds
        | Kinds(grammar, n => n is "Word" or "Name" or "Variable" or "Constant" or "Identifier" or "PrivateName" or "QuotedIdentifier" or "Assignment");
    private readonly ulong _numbers = Kinds(grammar, n => n is "Number" or "Imaginary");
    private readonly ulong _codeIn = Kinds(grammar, rules.CodeIn.Contains);
    private readonly ulong _indent = Kinds(grammar, n => n == "INDENT");
    private readonly ulong _dedent = Kinds(grammar, n => n == "DEDENT");

    private static ulong Kinds(OutlineGrammar g, Func<string, bool> pick)
    {
        ulong mask = 0;
        for (var i = 0; i < g.Lexer.KindNames.Count; i++) if (pick(g.Lexer.KindNames[i])) mask |= 1UL << i;
        return mask;
    }

    public Tok[] Read(string text, int firstLine = 0)
    {
        var list = new List<Tok>();
        Read(text, firstLine, list);
        var toks = list.ToArray();
        Pair(toks);
        return toks;
    }

    /// <summary>Adds the tokens of a piece of code; the brackets are paired when all of it is there.</summary>
    internal void Read(string text, int firstLine, List<Tok> into)
    {
        var start = into.Count;
        Read(text, firstLine, into, 0);
        FreeNames(into, start);
    }

    private void Read(string text, int firstLine, List<Tok> into, int depth)
    {
        var lex = grammar.Lexer.Lex(text);
        var previousEnd = -1;
        for (var i = 0; i < lex.Tokens.Count; i++)
        {
            var t = lex.Tokens[i];
            var line = firstLine + lex.LineOf(Math.Min(t.Start, Math.Max(0, text.Length - 1)));
            if (t.Virtual)
            {
                if ((t.Kinds & _indent) != 0) into.Add(new Tok { Text = "{", Kind = TokKind.Open, Line = line, Match = -1 });
                else if ((t.Kinds & _dedent) != 0) into.Add(new Tok { Text = "}", Kind = TokKind.Close, Line = line, Match = -1 });
                else into.Add(new Tok { Text = ";", Kind = TokKind.End, Line = line, Match = -1 });
                continue;
            }
            var s = text[t.Start..t.End];
            var tok = new Tok { Text = s, Line = line, Match = -1, NewLine = t.NewlineBefore, Adjacent = t.Start == previousEnd, Start = depth == 0 ? t.Start : -1 };
            previousEnd = t.End;

            if ((t.Kinds & _codeIn) != 0 && depth < 3)
            {
                // $$ … $$ or $body$ … $body$: the text is code of the same language.
                var tag = s.IndexOf('$', 1) + 1;
                tok.Kind = TokKind.Open; tok.Text = "(";
                into.Add(tok);
                if (tag > 0 && s.Length >= 2 * tag) Read(s[tag..^tag], line, into, depth + 1);
                into.Add(new Tok { Text = ")", Kind = TokKind.Close, Line = line, Match = -1 });
                continue;
            }
            if ((t.Kinds & _strings) != 0 && (t.Kinds & _identifiers) == 0 || s.Length > 1 && s[0] is '"' or '`' && (t.Kinds & _identifiers) == 0)
            {
                tok.Kind = TokKind.String;
                into.Add(tok);
                if (depth < 4) Holes(s, line, into, depth);
                continue;
            }
            if ((t.Kinds & _numbers) != 0 && s.Length > 0 && (char.IsAsciiDigit(s[0]) || s[0] == '.' && s.Length > 1))
            {
                tok.Kind = TokKind.Number;
                into.Add(tok);
                continue;
            }
            if ((t.Kinds & _identifiers) != 0 && s.Any(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                Word(tok, s, into, depth);
                continue;
            }
            if (s is "(" or "[" or "{" or "$(" or "@(" or "@{" or "${" or "#{")
            {
                tok.Kind = TokKind.Open;
                tok.Text = s[^1..];
                if (s == "@{") { into.Add(tok with { Text = "@", Kind = TokKind.Punct }); (tok.NewLine, tok.Adjacent) = (false, true); } // a table, and no block
                into.Add(tok);
                continue;
            }
            if (s is ")" or "]" or "}")
            {
                tok.Kind = TokKind.Close;
                into.Add(tok);
                continue;
            }
            tok.Kind = TokKind.Punct;
            if (s is ">>" or ">>>")
            {
                // Two closing type argument lists look like a shift.
                for (var k = 0; k < s.Length; k++) into.Add(tok with { Text = ">", Adjacent = k > 0 || tok.Adjacent });
                continue;
            }
            if (s.Length <= 2)
            {
                // Join operators the grammar's lexer reads one character at a time.
                var end = Math.Min(text.Length, t.Start + 3);
                foreach (var op in Operators)
                {
                    if (op.Length <= s.Length || t.Start + op.Length > end || string.CompareOrdinal(text, t.Start, op, 0, op.Length) != 0 || op == "?." && !rules.Member.Contains(op)) continue; // Rust: load()?.total
                    var stop = t.Start + op.Length;
                    var j = i;
                    while (j + 1 < lex.Tokens.Count && !lex.Tokens[j + 1].Virtual && lex.Tokens[j + 1].End <= stop) j++;
                    if (lex.Tokens[j].End != stop) continue;
                    s = op;
                    i = j;
                    previousEnd = stop;
                    break;
                }
                if (s == "<" && t.End < text.Length && text[t.End] == '-' && (rules.Assign.Contains("<-") || rules.In.Contains("<-"))
                    && i + 1 < lex.Tokens.Count && lex.Tokens[i + 1].End == t.End + 1)
                {
                    s = "<-";
                    previousEnd = t.End + 1;
                    i++;
                }
            }
            tok.Text = s;
            if (s == ";") tok.Kind = TokKind.End;
            into.Add(tok);
        }
    }

    private void Word(Tok tok, string s, List<Tok> into, int depth)
    {
        tok.Kind = TokKind.Word;
        if (rules.Commands && s.Contains('$') && !(rules.Sigil != null && s.StartsWith(rules.Sigil, StringComparison.Ordinal) && s.Skip(1).All(IsWordChar)))
        {
            // A shell word with expansions in it is text with holes. NAME=$x is an assignment first.
            var eq = s.IndexOf('=');
            if (eq > 0 && s[..eq].All(IsWordChar))
            {
                into.Add(tok with { Text = s[..eq], Var = true });
                into.Add(new Tok { Text = "=", Kind = TokKind.Punct, Line = tok.Line, Match = -1, Adjacent = true });
                s = s[(eq + 1)..];
                tok.NewLine = false;
            }
            into.Add(tok with { Text = s, Kind = TokKind.String });
            Holes(s, tok.Line, into, depth);
            return;
        }
        else if (rules.Sigil != null && s.StartsWith(rules.Sigil, StringComparison.Ordinal) && s.Length > rules.Sigil.Length)
        {
            tok.Var = true;
            s = s[rules.Sigil.Length..].Trim('{', '}');
            var colon = s.LastIndexOf(':');
            if (colon >= 0 && colon < s.Length - 1) s = s[(colon + 1)..];
        }
        else if (rules.Commands && s.IndexOf('=') is > 0 and var eq2 && s[..eq2].All(IsWordChar))
        {
            // Shell assignment: NAME=value is one word (or NAME= followed by the value).
            into.Add(tok with { Text = s[..eq2], Var = true });
            into.Add(new Tok { Text = "=", Kind = TokKind.Punct, Line = tok.Line, Match = -1, Adjacent = true });
            if (eq2 + 1 < s.Length) into.Add(new Tok { Text = s[(eq2 + 1)..], Kind = TokKind.String, Line = tok.Line, Match = -1, Adjacent = true });
            return;
        }
        else if (s.Length > 2 && s[0] == s[^1] && s[0] is '"' or '`' || s.Length > 2 && s[0] == '[' && s[^1] == ']') s = s[1..^1];
        else if (s.Length > 1 && s[0] == '#' && rules.Family == "javascript") { } // #paid is another name than paid
        else if (s.Length > 1 && s[0] is '@' or '#') s = s[1..];
        else tok.Reserved = rules.Words.Contains(s);
        if (rules.Commands && rules.TypeBrackets && !tok.Var && tok.Adjacent && s.Contains('.') && into.Count > 0 && rules.Member.Contains(into[^1].Text))
        {
            // $order.Store.Stash: a shell word keeps its dots, a member path does not.
            var parts = s.Split('.');
            for (var k = 0; k < parts.Length; k++)
            {
                if (k > 0) into.Add(new Tok { Text = ".", Kind = TokKind.Punct, Line = tok.Line, Match = -1, Adjacent = true });
                into.Add(tok with { Text = parts[k] });
            }
            return;
        }
        tok.Text = s;
        into.Add(tok);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Adds the code inside a string literal, in brackets marked Hole, after the string itself.</summary>
    private void Holes(string s, int line, List<Tok> into, int depth)
    {
        if (rules.Holes.Count == 0 && rules.HoleNames.Count == 0) return;
        if (s.Length < 2) return;
        var quote = s.IndexOfAny(new[] { '"', '\'', '`' });
        var dollars = 1;
        if (rules.HolePrefix != null)
        {
            var prefix = quote > 0 ? s[..quote] : "";
            if (!prefix.Any(c => rules.HolePrefix.Contains(char.ToLowerInvariant(c)))) return;
            if (rules.HolePrefix == "$") dollars = Math.Max(1, prefix.Count(c => c == '$'));
        }
        else if (rules.PlainQuotes.Contains(s[..1])) return;

        var i = 0;
        while (i < s.Length)
        {
            var hit = false;
            foreach (var (open0, close) in rules.Holes)
            {
                var open = dollars > 1 && open0 == "{" ? new string('{', dollars) : open0;
                if (string.CompareOrdinal(s, i, open, 0, open.Length) != 0) continue;
                if (open == "{" && i + 1 < s.Length && s[i + 1] == '{') { i += 2; hit = true; break; } // {{ is a brace
                var start = i + open.Length;
                if (rules.Sigil != null && open.Length > 1 && open.EndsWith(rules.Sigil, StringComparison.Ordinal)) start -= rules.Sigil.Length; // PHP's {$order->total}
                var end = Closer(s, start, rules.Sigil == open[^1..] ? open[0] : open[^1], close[0]);
                if (end < 0) break;
                var code = s[start..end];
                if (code.Length > 0) Hole(code, line + Count(s, start), into, depth, rules.Commands && open == "${");
                i = end + close.Length;
                hit = true;
                break;
            }
            if (hit) continue;
            foreach (var sigil in rules.HoleNames)
            {
                if (string.CompareOrdinal(s, i, sigil, 0, sigil.Length) != 0) continue;
                var j = i + sigil.Length;
                if (j >= s.Length || !(char.IsLetter(s[j]) || s[j] == '_')) continue;
                while (j < s.Length && IsWordChar(s[j])) j++;
                // PHP's simple syntax takes one property: "$order->total".
                if (rules.Member.Contains("->") && j + 2 < s.Length && s[j] == '-' && s[j + 1] == '>' && (char.IsLetter(s[j + 2]) || s[j + 2] == '_'))
                {
                    j += 2;
                    while (j < s.Length && IsWordChar(s[j])) j++;
                }
                Hole(rules.Sigil != null ? s[i..j] : s[(i + sigil.Length)..j], line + Count(s, i), into, depth, false);
                i = j;
                hit = true;
                break;
            }
            if (!hit) i += s[i] == '\\' && !rules.Holes.Any(h => h.Open[0] == '\\') ? 2 : 1;
        }
    }

    private static int Count(string s, int end)
    {
        var n = 0;
        for (var i = 0; i < end && i < s.Length; i++) if (s[i] == '\n') n++;
        return n;
    }

    private void Hole(string code, int line, List<Tok> into, int depth, bool nameOnly)
    {
        into.Add(new Tok { Text = "(", Kind = TokKind.Open, Line = line, Match = -1, Hole = true });
        if (nameOnly || rules.Commands && rules.Sigil != null && code.StartsWith(rules.Sigil, StringComparison.Ordinal) && code.Skip(1).All(IsWordChar))
        {
            // ${NAME:-default}: a variable, not a command.
            var from = code.TakeWhile(c => !IsWordChar(c)).Count();
            var name = new string(code.Skip(from).TakeWhile(IsWordChar).ToArray());
            if (name.Length > 0) into.Add(new Tok { Text = name, Kind = TokKind.Word, Line = line, Match = -1, Var = true });
        }
        else Read(code, line, into, depth + 1);
        into.Add(new Tok { Text = ")", Kind = TokKind.Close, Line = line, Match = -1, Hole = true });
    }

    private static int Closer(string s, int i, char open, char close)
    {
        var depth = 0;
        for (; i < s.Length; i++)
        {
            var c = s[i];
            if (c == close && depth == 0) return i;
            if (c == open) depth++;
            else if (c == close) depth--;
            else if (c == '"' || c == '\'')
            {
                // A quoted piece inside the hole; an apostrophe with no partner is left alone.
                var j = i + 1;
                while (j < s.Length && s[j] != c && s[j] != '\n') j += s[j] == '\\' ? 2 : 1;
                if (j < s.Length && s[j] == c && s.IndexOf(close, i) > j) i = j;
            }
        }
        return -1;
    }

    /// <summary>A parameter called 'from' or 'file' is a name, though the same word starts a query or a type elsewhere.</summary>
    private void FreeNames(List<Tok> t, int start)
    {
        if (rules.WordsBefore.Count == 0) return;
        for (var i = start; i < t.Count; i++)
        {
            if (!t[i].Reserved || !rules.WordsBefore.Contains(t[i].Text)) continue;
            if (i + 1 < t.Count && t[i + 1].Kind == TokKind.Word && !rules.In.Contains(t[i + 1].Text) && !rules.Test.Contains(t[i + 1].Text) && !rules.Cast.Contains(t[i + 1].Text)) continue;
            t[i] = t[i] with { Reserved = false };
        }
    }

    internal static void Pair(Tok[] t)
    {
        var stack = new Stack<int>();
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i].Kind == TokKind.Open) stack.Push(i);
            else if (t[i].Kind == TokKind.Close)
            {
                var want = t[i].Text switch { ")" => "(", "]" => "[", _ => "{" };
                if (!stack.Any(o => t[o].Text == want && t[o].Hole == t[i].Hole)) continue;
                while (t[stack.Peek()].Text != want || t[stack.Peek()].Hole != t[i].Hole) stack.Pop();
                var o2 = stack.Pop();
                t[o2].Match = i;
                t[i].Match = o2;
            }
        }
    }
}
