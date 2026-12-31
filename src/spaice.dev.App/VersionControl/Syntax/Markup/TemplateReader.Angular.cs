using System.Text.RegularExpressions;

namespace VersionControl.Syntax.Markup;

/// <summary>
/// Templates of Angular: a file of their own, or a string in the component. A pipe is written as a call of $pipe$name, and
/// what #card stands for as $ref$ and the number of its element.
/// </summary>
internal sealed partial class TemplateReader
{
    [GeneratedRegex(@"\*ng[A-Z]|<ng-|\s\[\(?[\w.@-]+\)?\]\s*=\s*[""']|\s\([\w.@:-]+\)\s*=\s*[""']|@(if|for|switch|defer)\s*\(|@let\s+\w")]
    private static partial Regex AngularSyntax();

    /// <summary>An .html file that is a template of Angular.</summary>
    public static bool IsAngular(string path, string text) => path.EndsWith(".component.html", StringComparison.OrdinalIgnoreCase) || AngularSyntax().IsMatch(text);

    /// <param name="start">Where the template starts and ends in the text, which may be code around it.</param>
    public static MarkupFile ReadAngular(string text, int start, int end, string language)
    {
        var file = new MarkupFile { LineStarts = MarkupReader.StartsOf(text) };
        var r = new TemplateReader(text, start, end, language, file);
        r.Angular();
        // <app-card #card> can be named anywhere in the template.
        if (r._refs.Count > 0) file.Pieces.InsertRange(0, r._refs.Select(x => new Piece(language, PieceKind.Glue, x.At, $"const {x.Name}=$ref${x.Element};")));
        return file;
    }

    private readonly List<(string Name, int At, int Element)> _refs = new();

    private void Angular()
    {
        while (_i < _end)
        {
            var c = _s[_i];
            if (c == '{' && At(_i + 1) == '{')
            {
                var close = _s.IndexOf("}}", _i + 2, StringComparison.Ordinal);
                if (close < 0 || close > _end) { _i += 2; continue; }
                if (!Blank(_i + 2, close)) Piped(_i + 2, close);
                _i = close + 2;
                continue;
            }
            if (c == '@' && !(char.IsLetterOrDigit(At(_i - 1))) && Block()) continue;
            if (c == '}' && _open.Any(o => o.Tag == "@")) { _i++; while (Close() != "@") { } continue; }
            if (c != '<') { _i++; continue; }
            if (At(_i + 1) == '!') { var e = _s.IndexOf(string.CompareOrdinal(_s, _i, "<!--", 0, 4) == 0 ? "-->" : ">", _i + 1, StringComparison.Ordinal); _i = e < 0 ? _end : e + 1; continue; }
            if (At(_i + 1) == '/') { EndTag(); continue; }
            if (!char.IsLetter(At(_i + 1))) { _i++; continue; }
            AngularElement();
        }
        while (_open.Count > 0) Close();
    }

    // ---- expressions with pipes --------------------------------------------------------------------------------------

    /// <summary>(total | currency:'EUR'); as a statement.</summary>
    private void Piped(int start, int end)
    {
        Glue("(", start);
        Expression(start, end);
        Glue(");", end);
    }

    /// <summary>Past the string that starts at k, or k + 1.</summary>
    private int PastString(int k, int end)
    {
        var quote = _s[k++];
        while (k < end && _s[k] != quote) k += _s[k] == '\\' ? 2 : 1;
        return k + 1;
    }

    /// <summary>Where a character stands between start and end outside brackets and strings.</summary>
    private List<int> Find(char what, int start, int end)
    {
        var found = new List<int>();
        var depth = 0;
        for (var k = start; k < end; )
        {
            var c = _s[k];
            if (c is '\'' or '"' or '`') { k = PastString(k, end); continue; }
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth--;
            else if (c == what && depth == 0)
            {
                if (what == '|' && At(k + 1) == '|') { k += 2; continue; }
                if (what != '?' || At(k + 1) is not ('.' or '?')) found.Add(k);
                else k++;
            }
            k++;
        }
        return found;
    }

    /// <summary>total | round | currency:'EUR' is $pipe$currency($pipe$round(total), 'EUR').</summary>
    private void Expression(int start, int end)
    {
        if (Blank(start, end)) return;
        var pipes = Find('|', start, end);
        if (pipes.Count == 0) { Plain(start, end); return; }
        var parts = new List<(int Name, int NameEnd, List<(int, int)> Arguments)>();
        for (var n = 0; n < pipes.Count; n++)
        {
            var stop = n + 1 < pipes.Count ? pipes[n + 1] : end;
            var name = pipes[n] + 1;
            while (name < stop && char.IsWhiteSpace(_s[name])) name++;
            var past = name;
            while (past < stop && (char.IsLetterOrDigit(_s[past]) || _s[past] is '_' or '$')) past++;
            var arguments = new List<(int, int)>();
            var colons = Find(':', past, stop);
            // date: a ? 'x' : 'y' has a colon that is no argument's
            if (colons.Count > 0)
            {
                var questions = Find('?', past, stop);
                var from = colons[0] + 1;
                foreach (var at in colons.Skip(1)) { if (questions.Count > 0 && questions[0] < at) { questions.RemoveAt(0); continue; } arguments.Add((from, at)); from = at + 1; }
                arguments.Add((from, stop));
            }
            parts.Add((name, past, arguments));
        }
        for (var n = parts.Count - 1; n >= 0; n--) Glue("$pipe$" + _s[parts[n].Name..parts[n].NameEnd] + "(", parts[n].Name);
        Plain(start, pipes[0]);
        foreach (var p in parts)
        {
            foreach (var (from, to) in p.Arguments) { Glue(",", from); Plain(from, to); }
            Glue(")", p.NameEnd);
        }
    }

    /// <summary>Code without a pipe at its top; there can be some in its brackets: (user | async)?.name.</summary>
    private void Plain(int start, int end)
    {
        var from = start;
        for (var k = start; k < end; )
        {
            var c = _s[k];
            if (c is '\'' or '"' or '`') { k = PastString(k, end); continue; }
            if (c is '(' or '[' or '{')
            {
                var depth = 0;
                var close = k;
                for (; close < end; close++)
                {
                    if (_s[close] is '\'' or '"' or '`') { close = PastString(close, end) - 1; continue; }
                    if (_s[close] is '(' or '[' or '{') depth++;
                    else if (_s[close] is ')' or ']' or '}' && --depth == 0) break;
                }
                if (close >= end) break;
                if (HasPipe(k + 1, close))
                {
                    Code(from, k + 1);
                    var at = k + 1;
                    foreach (var comma in Find(',', k + 1, close).Append(close))
                    {
                        var value = c == '{' ? Find(':', at, comma) : new List<int>();
                        if (value.Count > 0) { Code(at, value[0] + 1); Expression(value[0] + 1, comma); }
                        else Expression(at, comma);
                        if (comma < close) Code(comma, comma + 1);
                        at = comma + 1;
                    }
                    from = close;
                }
                k = close + 1;
                continue;
            }
            k++;
        }
        Code(from, end);
    }

    private bool HasPipe(int start, int end)
    {
        for (var k = start; k < end; )
        {
            if (_s[k] is '\'' or '"' or '`') { k = PastString(k, end); continue; }
            if (_s[k] == '|') { if (At(k + 1) != '|') return true; k++; }
            k++;
        }
        return false;
    }

    // ---- blocks --------------------------------------------------------------------------------------------------------

    /// <summary>@if (user(); as u) { … }, @for (o of orders; track o.id; let i = $index) { … }, @let total = a + b;</summary>
    private bool Block()
    {
        var k = _i + 1;
        while (char.IsLetter(At(k))) k++;
        var word = _s[(_i + 1)..k];
        if (word == "else")
        {
            // @else if (…)
            var next = k;
            while (char.IsWhiteSpace(At(next))) next++;
            if (string.CompareOrdinal(_s, next, "if", 0, 2) == 0) k = next + 2;
        }
        if (word is not ("if" or "else" or "for" or "empty" or "switch" or "case" or "default" or "defer" or "placeholder" or "loading" or "error" or "let")) return false;
        var at = _i;
        if (word == "let")
        {
            var stop = Find(';', k, _end).FirstOrDefault(-1);
            var equals = _s.IndexOf('=', k);
            if (stop < 0 || equals < 0 || equals > stop) return false;
            Glue("const ", k);
            Code(k, equals);
            Glue("=(", equals);
            Expression(equals + 1, stop);
            Glue(");", stop);
            _i = stop + 1;
            return true;
        }
        while (char.IsWhiteSpace(At(k))) k++;
        var (start, end) = (k, k);
        if (At(k) == '(')
        {
            var depth = 0;
            for (end = k; end < _end; end++)
            {
                if (_s[end] is '\'' or '"' or '`') { end = PastString(end, _end) - 1; continue; }
                if (_s[end] == '(') depth++;
                else if (_s[end] == ')' && --depth == 0) break;
            }
            start = k + 1;
            k = end + 1;
        }
        while (char.IsWhiteSpace(At(k))) k++;
        if (At(k) != '{') return false;
        _i = k + 1;
        var parts = new List<(int Start, int End)>();
        for (var from = start; from < end; )
        {
            var semicolon = Find(';', from, end).FirstOrDefault(end);
            parts.Add(Trim(from, semicolon));
            from = semicolon + 1;
        }
        if (word == "for" && parts.Count > 0)
        {
            var (a, b) = parts[0];
            var of = Word("of", a, b);
            if (of > 0)
            {
                Glue("for(const ", a);
                Code(a, of);
                Glue(" of(", of);
                Expression(of + 2, b);
                Glue(")){", b);
                foreach (var (x, y) in parts.Skip(1))
                {
                    if (Starts("let", x, y)) { foreach (var p in Cut(',', x + 3, y)) { Glue("const ", p.Start); Code(p.Start, p.End); Glue(";", p.End); } }
                    else if (Starts("track", x, y)) Piped(x + 5, y);
                }
                _open.Push(("@", "}"));
                return true;
            }
        }
        Glue("{", at);
        if (parts.Count > 0 && word is "if" or "else" or "switch" or "case")
        {
            var alias = parts.Skip(1).FirstOrDefault(p => Starts("as", p.Start, p.End));
            if (alias.End > 0) { Glue("const ", alias.Start); Code(alias.Start + 2, alias.End); Glue("=", alias.End); }
            Piped(parts[0].Start, parts[0].End);
        }
        else if (word == "defer")
            foreach (var (x, y) in parts) if (Word("when", x, y) is >= 0 and var when) Piped(when + 4, y);
        _open.Push(("@", "}"));
        return true;
    }

    private (int Start, int End) Trim(int start, int end)
    {
        while (start < end && char.IsWhiteSpace(_s[start])) start++;
        while (end > start && char.IsWhiteSpace(_s[end - 1])) end--;
        return (start, end);
    }

    private List<(int Start, int End)> Cut(char at, int start, int end)
    {
        var all = new List<(int, int)>();
        foreach (var k in Find(at, start, end).Append(end)) { var part = Trim(start, k); if (part.End > part.Start) all.Add(part); start = k + 1; }
        return all;
    }

    private bool Starts(string word, int start, int end) => end - start > word.Length && string.CompareOrdinal(_s, start, word, 0, word.Length) == 0 && !IsPart(_s[start + word.Length]);
    private static bool IsPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    /// <summary>Where a word stands between start and end outside brackets and strings, or -1.</summary>
    private int Word(string word, int start, int end)
    {
        foreach (var k in Find(word[0], start, end))
            if (k + word.Length <= end && string.CompareOrdinal(_s, k, word, 0, word.Length) == 0 && (k == start || !IsPart(_s[k - 1])) && (k + word.Length == end || !IsPart(_s[k + word.Length]))) return k;
        return -1;
    }

    // ---- elements ------------------------------------------------------------------------------------------------------

    private void AngularElement()
    {
        var start = _i;
        var tag = ReadTag(out var all, out var closed);
        var e = new MarkupElement { Tag = tag, Start = start, End = _i };
        var number = _file.Elements.Count;
        _file.Elements.Add(e);
        var close = "";
        var bound = new List<Attr>();
        var inner = new List<Attr>();
        foreach (var a in all)
        {
            var name = a.Name;
            if (name[0] == '#' || name.StartsWith("ref-", StringComparison.Ordinal)) { var said = name[0] == '#' ? name[1..] : name[4..]; if (IsName(said)) _refs.Add((said, a.At, number)); }
            else if (name[0] == '*') close = Star(a) + close;
            else if (name.StartsWith("let-", StringComparison.Ordinal)) inner.Add(a);
            else
            {
                if (char.IsLetter(name[0]) && !a.Value.Contains("{{", StringComparison.Ordinal)) e.Attributes.Add(new MarkupAttribute(name, a.Value, a.ValueAt, false));
                bound.Add(a);
            }
        }
        if (all.Any(a => a.Name[0] == '*')) foreach (var a in all) if (a.Name[0] == '*') bound.Add(a);
        if (tag.Contains('-') || bound.Any(a => a.Name is not ("class" or "style" or "id") || a.Value.Contains("{{", StringComparison.Ordinal)))
        {
            Glue("<", start);
            Code(start + 1, start + 1 + tag.Length);
            foreach (var a in bound) AngularAttribute(e, a);
            Glue(" $element={" + number + "}/>;", _i - 1);
        }
        if (closed || !tag.Contains('-') && Void.Contains(tag)) { if (close.Length > 0) Glue(close, _i - 1); return; }
        if (inner.Count > 0)
        {
            Glue("{", start);
            foreach (var a in inner) { Glue("const ", a.At); Code(a.At + 4, a.At + a.Name.Length); Glue("=null;", a.At); }
            close = "}" + close;
        }
        _open.Push((tag, close));
        if (tag is "script" or "style") while (_i < _end && _s[_i] != '<') _i++;
    }

    /// <summary>*ngFor="let o of orders; let i = index; trackBy: byId", *ngIf="user$ | async as user; else none"</summary>
    private string Star(Attr a)
    {
        var (start, end) = Trim(a.ValueAt, a.ValueAt + a.Value.Length);
        if (start == end) return "";
        var parts = Cut(';', start, end);
        // let o of orders, let i = index
        for (var n = 0; n < parts.Count; n++)
            if (Find(',', parts[n].Start, parts[n].End) is { Count: > 0 }) { var cut = Cut(',', parts[n].Start, parts[n].End); parts.RemoveAt(n); parts.InsertRange(n, cut); n += cut.Count - 1; }
        var names = new List<(int Start, int End, bool Known)>();
        var code = new List<(int Start, int End, int Alias, int AliasEnd)>();
        var loop = -1;
        foreach (var part in parts)
        {
            var (x, y) = part;
            if (Starts("let", x, y))
            {
                var from = Trim(x + 3, y).Start;
                var past = from;
                while (past < y && IsPart(_s[past])) past++;
                names.Add((from, past, false));
                x = Trim(past, y).Start;
                if (x >= y || _s[x] == '=') continue;
                // … of orders
                if (Starts("of", x, y)) loop = code.Count;
                while (x < y && IsPart(_s[x])) x++;
                if (x < y && _s[x] == ':') x++;
            }
            else if (code.Count > 0 || names.Count > 0)
            {
                // else none, trackBy: byId, index as i
                var past = x;
                while (past < y && IsPart(_s[past])) past++;
                if (Starts("as", Trim(past, y).Start, y)) { var alias = Trim(Trim(past, y).Start + 2, y); names.Add((alias.Start, alias.End, false)); continue; }
                if (past < y) { if (Starts("of", x, y)) loop = code.Count; x = past; if (_s[Trim(x, y).Start] == ':') x = Trim(x, y).Start + 1; }
            }
            var at = Word("as", x, y);
            var value = Trim(x, at > 0 ? at : y);
            var called = at > 0 ? Trim(at + 2, y) : (0, 0);
            if (value.End > value.Start) code.Add((value.Start, value.End, called.Item1, called.Item2));
        }
        var close = "}";
        var first = names.FirstOrDefault();
        if (loop >= 0 && first.End > 0)
        {
            var (x, y, alias, aliasEnd) = code[loop];
            if (alias > 0) { Glue("{const ", alias); Code(alias, aliasEnd); Glue("=(", alias); Expression(x, y); Glue(");for(const ", y); Code(first.Start, first.End); Glue(" of(", x); Code(alias, aliasEnd); close = "}}"; }
            else { Glue("for(const ", x); Code(first.Start, first.End); Glue(" of(", x); Expression(x, y); }
            Glue(")){", y);
            names.RemoveAt(0);
            code.RemoveAt(loop);
        }
        else Glue("{", start);
        foreach (var (x, y, _) in names) { Glue("const ", x); Code(x, y); Glue("=null;", y); }
        foreach (var (x, y, alias, aliasEnd) in code)
        {
            if (alias > 0) { Glue("const ", alias); Code(alias, aliasEnd); Glue("=", alias); }
            Piped(x, y);
        }
        return close;
    }

    /// <summary>One attribute of an element: [total]="x", (pay)="pay($event)", [(open)]="open", title="Order {{ id }}".</summary>
    private void AngularAttribute(MarkupElement e, Attr a)
    {
        var name = a.Name;
        var at = a.At;
        var (start, end) = (a.ValueAt, a.ValueAt + a.Value.Length);
        if (name[0] == '*')
        {
            if (IsName(name[1..])) { Glue(" ", at); Code(at + 1, at + name.Length); }
            return;
        }
        var both = name.StartsWith("[(", StringComparison.Ordinal) || name.StartsWith("bindon-", StringComparison.Ordinal);
        var input = both || name[0] == '[' || name.StartsWith("bind-", StringComparison.Ordinal);
        var output = both || name[0] == '(' || name.StartsWith("on-", StringComparison.Ordinal);
        if (input || output)
        {
            var from = name[0] is '[' or '(' ? both ? 2 : 1 : name.IndexOf('-') + 1;
            var plain = name[from..].TrimEnd(')', ']');
            at += from;
            var kind = plain.Split('.')[0];
            if (input && kind is "class" or "ngClass" && a.HasValue)
            {
                if (plain.StartsWith("class.", StringComparison.Ordinal)) e.Attributes.Add(new MarkupAttribute("data-class", plain[6..], at + 6, false));
                else ClassesIn(e, start, end);
            }
            var known = IsName(kind) && !plain.Contains('.') && !plain.Contains('@');
            if (input && !Blank(start, end))
            {
                Glue(" ", at);
                if (known) Code(at, at + plain.Length); else Glue("$bound", at);
                Glue("={", start);
                Expression(start, end);
                Glue("}", end);
            }
            if (output)
            {
                Glue(known ? " on:" + plain + (both ? "Change" : "") : " $on", at);
                if (both || Blank(start, end)) return;
                Glue("={($event) => {", start);
                Expression(start, end);
                Glue(";}}", end);
            }
            return;
        }
        var filled = a.Value.Contains("{{", StringComparison.Ordinal);
        var proper = IsName(name.Replace("-", "", StringComparison.Ordinal)) && !name.Contains('.');
        if (!filled && (name is "class" or "style" or "id" || !proper)) return;
        Glue(" ", at);
        if (proper) Code(at, at + name.Length); else Glue("$bound", at);
        if (!a.HasValue) return;
        if (!a.Value.Contains("{{", StringComparison.Ordinal))
        {
            Glue("=\"" + new string(a.Value.Select(c => c is '"' or '\n' or '\r' or '\\' or '{' or '$' ? ' ' : c).ToArray()) + "\"", start);
            return;
        }
        // title="Order {{ id }} of {{ count }}"
        Glue("={\"\"", start);
        for (var k = start; k < end; )
        {
            var open = _s.IndexOf("{{", k, end - k, StringComparison.Ordinal);
            if (open < 0) break;
            var close = _s.IndexOf("}}", open, end - open, StringComparison.Ordinal);
            if (close < 0) break;
            if (!Blank(open + 2, close)) { Glue("+(", open); Expression(open + 2, close); Glue(")", close); }
            k = close + 2;
        }
        Glue("}", end);
    }
}
