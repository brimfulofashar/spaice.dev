using System.Text;

namespace VersionControl.Syntax.Markup;

/// <summary>
/// Takes an HTML or Razor file apart: its elements with their attributes, and the pieces of code in it. Follows
/// grammars/html and grammars/razor; it is a program because one file holds several languages, and where a piece
/// ends depends on the one around it ("@if (a) { &lt;b&gt;}&lt;/b&gt; }").
/// </summary>
internal sealed class MarkupReader
{
    private readonly string _s;
    private readonly bool _razor;
    private readonly bool _component;
    private readonly string _script, _style, _code;
    private readonly MarkupFile _file = new();
    private int _i;
    private int _depth;

    /// <summary>The @code { … } at hand, and where its own code is, without the markup in it.</summary>
    private int _block;
    private List<(int Start, string Text)>? _own;

    private MarkupReader(string text, bool razor, bool component, string script, string style, string code)
        => (_s, _razor, _component, _script, _style, _code) = (text, razor, component, script, style, code);

    /// <param name="component">A .razor file: tags that start with a capital are components, attributes that start with '@' are code.</param>
    public static MarkupFile Read(string text, bool razor, bool component, string script = "javascript", string style = "css", string code = "csharp")
    {
        var r = new MarkupReader(text, razor, component, script, style, code);
        r._file.LineStarts = StartsOf(text);
        r.Markup(End.File, "");
        return r._file;
    }

    /// <summary>Where each line starts.</summary>
    internal static int[] StartsOf(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++) if (text[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    private enum End { File, Line, Brace, Tag }

    private bool More => _i < _s.Length;
    private char Now => _s[_i];
    private char At(int i) => i >= 0 && i < _s.Length ? _s[i] : '\0';
    private bool Is(string text, int at) => string.Compare(_s, at, text, 0, text.Length, StringComparison.OrdinalIgnoreCase) == 0;
    private static bool Starts(char c) => char.IsLetter(c) || c == '_';
    private static bool Part(char c) => char.IsLetterOrDigit(c) || c == '_';

    private void Add(PieceKind kind, int start, int end) { if (end > start) Put(new Piece(_code, kind, start, _s[start..end])); }
    private void Put(Piece piece) => _file.Pieces.Add(_block == 0 ? piece : piece with { Block = _block });
    private void Glue(string text) => Put(new Piece(_code, PieceKind.Glue, Math.Min(_i, Math.Max(0, _s.Length - 1)), text));

    // ---- markup ------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Void = new("area base br col embed hr img input link meta param source track wbr".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads markup up to where it ends; for a tag, to the end tag of the element that was just opened.</summary>
    private void Markup(End until, string tag)
    {
        if (++_depth > 400) { _i = _s.Length; return; }
        var level = 1;
        var braces = 0;
        while (More)
        {
            var c = Now;
            if (until == End.Line && c == '\n') break;
            if (until == End.Brace && c == '{') braces++;
            if (until == End.Brace && c == '}' && braces-- == 0) { _i++; break; }
            if (c == '@' && _razor) { Transition(); continue; }
            if (c != '<') { _i++; continue; }
            if (Is("<!--", _i)) { var e = _s.IndexOf("-->", _i + 4, StringComparison.Ordinal); _i = e < 0 ? _s.Length : e + 3; continue; }
            if (At(_i + 1) is '!' or '?') { SkipTo('>'); continue; }
            if (At(_i + 1) == '/')
            {
                var start = _i + 2;
                SkipTo('>');
                var name = _s[start..Math.Max(start, Math.Min(_i - 1, _s.Length))].Trim();
                if (_rows.Count > 0 && _rows.Peek().Tag == name) { _rows.Pop(); Glue("}"); }
                if (until == End.Tag && name.Equals(tag, StringComparison.OrdinalIgnoreCase) && --level == 0) break;
                continue;
            }
            if (!Starts(At(_i + 1))) { _i++; continue; }
            var (opened, closed) = Element();
            if (until == End.Tag && !closed && opened.Equals(tag, StringComparison.OrdinalIgnoreCase)) level++;
        }
        _depth--;
    }

    private void SkipTo(char c)
    {
        var e = _s.IndexOf(c, _i);
        _i = e < 0 ? _s.Length : e + 1;
    }

    private void Space() { while (More && char.IsWhiteSpace(Now)) _i++; }

    /// <summary>A start tag, with what a script or style holds. Says whether it has no end tag to wait for.</summary>
    private (string Tag, bool Closed) Element()
    {
        var e = new MarkupElement { Start = _i };
        var at = ++_i;
        while (More && !char.IsWhiteSpace(Now) && Now is not ('>' or '/' or '<' or '@')) _i++;
        e.Tag = _s[at.._i];
        _file.Elements.Add(e);
        var made = _component && Last(e.Tag) is { Length: > 0 } last && char.IsUpper(last[0]);
        var after = new List<(int Start, int End, string Suffix)>();
        if (made)
        {
            Glue(" new ");
            Add(PieceKind.Code, at, _i);
            Glue("{");
        }
        var closed = false;
        while (More)
        {
            Space();
            if (!More) break;
            if (Now == '>') { _i++; break; }
            if (Now == '/' && At(_i + 1) == '>') { _i += 2; closed = true; break; }
            if (Now is '/' or '"' or '\'') { _i++; continue; }
            if (Now == '<') break; // a tag that was never closed
            if (Now == '@' && _razor && !IsDirectiveAttribute()) { Transition(); continue; }
            Attribute(e, made, after);
        }
        if (made)
        {
            Glue("};");
            foreach (var (start, end, suffix) in after) { Add(PieceKind.Code, start, end); Glue(suffix); }
        }
        e.End = _i;
        if (closed) return (e.Tag, true);
        if (made) Rows(e);
        if (Void.Contains(e.Tag)) return (e.Tag, true);
        if (e.Tag.Equals("script", StringComparison.OrdinalIgnoreCase)) { Raw("</script", IsScript(e) ? _script : null); return (e.Tag, true); }
        if (e.Tag.Equals("style", StringComparison.OrdinalIgnoreCase)) { Raw("</style", _style); return (e.Tag, true); }
        if (e.Tag.Equals("textarea", StringComparison.OrdinalIgnoreCase) || e.Tag.Equals("title", StringComparison.OrdinalIgnoreCase)) { Raw("</" + e.Tag, null); return (e.Tag, true); }
        return (e.Tag, false);
    }

    /// <summary>The components that show a row for each item of a list, and what a row is called in them.</summary>
    private readonly Stack<(string Tag, string Name)> _rows = new();

    /// <summary>
    /// &lt;Grid Items="_orders"&gt;…@context.Total…&lt;/Grid&gt;: what is in it is written for one of the orders. &lt;Row Context="order"&gt;
    /// gives that another name.
    /// </summary>
    private void Rows(MarkupElement e)
    {
        var name = e["Context"]?.Value.Trim();
        var items = e.Attributes.FirstOrDefault(a => a.Name is "Items" or "Data" or "DataSource" or "ItemsSource" or "Source" or "Values" && a.Value.Trim().Length > 0);
        if (items != null)
        {
            var skip = items.Value.Length - items.Value.TrimStart().Length + (items.Value.TrimStart()[0] == '@' ? 1 : 0);
            name = string.IsNullOrEmpty(name) ? "context" : name;
            Glue($" foreach (var {name} in ");
            Add(PieceKind.Code, items.Start + skip, items.Start + items.Value.Length);
            Glue(") {");
            _rows.Push((e.Tag, name));
        }
        else if (!string.IsNullOrEmpty(name) && _rows.Count > 0 && name != _rows.Peek().Name) Glue($" var {name} = {_rows.Peek().Name};");
    }

    private static bool IsScript(MarkupElement e)
        => e["type"]?.Value.Trim().ToLowerInvariant() is null or "" or "module" or "text/javascript" or "application/javascript" or "text/babel" or "text/ecmascript" or "application/ecmascript";

    /// <summary>What stands between a start and an end tag as it is. In Razor there can be C# in it: spaces take its place.</summary>
    private void Raw(string close, string? language)
    {
        var start = _i;
        var text = new StringBuilder();
        while (More && !Is(close, _i))
        {
            if (_razor && Now == '@')
            {
                var from = _i;
                Transition();
                if (_i == from + 2 && At(from + 1) == '@') text.Append(" @"); // @@media
                else
                {
                    // An expression stands for a value.
                    var gone = _s[from..Math.Min(_i, _s.Length)];
                    text.Append(gone.Length > 0 ? '0' : "").Append(gone.Skip(1).Select(c => c is '\n' or '\r' ? c : ' ').ToArray());
                }
                continue;
            }
            text.Append(Now);
            _i++;
        }
        if (language != null && text.Length > 0) Put(new Piece(language, PieceKind.Whole, start, text.ToString()));
        if (More) SkipTo('>');
    }

    /// <summary>@onclick="…", @bind-Value:after="…", but not @(…) or @if (…) inside a tag.</summary>
    private bool IsDirectiveAttribute()
    {
        var k = _i + 1;
        if (!Starts(At(k))) return false;
        while (Part(At(k)) || At(k) is '-' or ':' or '.') k++;
        return At(k) == '=' || Is("@attributes", _i) || Is("@key", _i) || _component && (char.IsWhiteSpace(At(k)) || At(k) is '>' or '/') && At(k - 1) != ':' && _s[_i..k].Contains(':');
    }

    private void Attribute(MarkupElement e, bool made, List<(int, int, string)> after)
    {
        var at = _i;
        if (Now == '@') _i++;
        while (More && !char.IsWhiteSpace(Now) && Now is not ('=' or '>' or '@') && !(Now == '/' && At(_i + 1) == '>')) _i++;
        if (_i == at) { _i++; return; }
        var name = _s[at.._i];
        var end = _i;
        Space();
        if (!More || Now != '=') { _i = end; e.Attributes.Add(new MarkupAttribute(name, "", at, false)); return; }
        _i++;
        Space();
        var quote = More && Now is '"' or '\'' ? _s[_i++] : '\0';
        var start = _i;
        bool Ends() => quote != '\0' ? Now == quote : char.IsWhiteSpace(Now) || Now == '>' || Now == '/' && At(_i + 1) == '>';

        var directive = name[0] == '@' && _razor;
        // @bind-Total="_total", and @bind-Total:get="_total" @bind-Total:set="Keep"
        var member = directive ? name.StartsWith("@bind-", StringComparison.Ordinal) && (!name.Contains(':') || name.EndsWith(":get", StringComparison.Ordinal) || name.EndsWith(":set", StringComparison.Ordinal)) ? name["@bind-".Length..].Split(':')[0] : null : made ? name : null;
        if (directive && member == null || made && member != null)
        {
            // The whole value belongs to the component: read it, then see what it is.
            var value = ValueEnd(quote);
            var text = _s[start..value];
            var plain = text.TrimStart();
            var skip = text.Length - plain.Length;
            _i = value + (quote != '\0' && value < _s.Length ? 1 : 0);
            if (name == "Context" || text.Trim().Length == 0) { e.Attributes.Add(new MarkupAttribute(name, text, start, false)); return; }
            if (directive && member == null)
            {
                // @onclick:preventDefault, @bind:event="oninput" set something else than code.
                var colon = name.IndexOf(':');
                var words = colon > 0 && name[(colon + 1)..] is not ("after" or "get" or "set");
                if (!words)
                {
                    var from = start + skip + (plain[0] == '@' ? 1 : 0);
                    if (made) after.Add((from, value, ";"));
                    else { Add(PieceKind.Code, from, value); Glue(";"); }
                }
                e.Attributes.Add(new MarkupAttribute(name, text, start, !words));
                return;
            }
            var offset = directive ? "@bind-".Length : 0;
            Put(new Piece(_code, PieceKind.Parameter, at + offset, member!) { Component = Last(e.Tag), Parameter = member });
            Glue("=");
            if (directive || plain[0] == '@' && !Mixed(plain)) Add(PieceKind.Code, start + skip + (plain[0] == '@' ? 1 : 0), value);
            else if (plain.Contains('@'))
            {
                // "Order @Order.Id": text with values in it is a string.
                Glue("\"\"");
                var back = _i;
                _i = start;
                while (_i < value) { if (Now == '@') { Glue("+"); var n = _file.Pieces.Count; Transition(); if (_file.Pieces.Count > n && _file.Pieces[^1] is { Kind: PieceKind.Glue, Text: ";" }) _file.Pieces.RemoveAt(_file.Pieces.Count - 1); else if (_file.Pieces.Count == n) _file.Pieces.RemoveAt(n - 1); } else _i++; }
                _i = back;
            }
            else Put(new Piece(_code, PieceKind.Maybe, start, text) { Component = Last(e.Tag), Parameter = member });
            Glue(",");
            e.Attributes.Add(new MarkupAttribute(name, text, start, plain.Contains('@')));
            return;
        }

        // Tag helpers: the value is code by itself.
        var helper = _razor && !_component ? Helper(e, name) : null;
        if (helper != null && More && !Ends())
        {
            var value = ValueEnd(quote);
            var from = _s[start] == '@' ? start + 1 : start;
            if (from == start) Glue(helper);
            Add(PieceKind.Code, from, value);
            Glue(";");
            _i = value + (quote != '\0' && value < _s.Length ? 1 : 0);
            e.Attributes.Add(new MarkupAttribute(name, _s[start..value], start, true));
            return;
        }

        var hasCode = false;
        var runs = name.StartsWith("on", StringComparison.OrdinalIgnoreCase) && name.Length > 2 && name.All(char.IsLetter);
        var js = runs ? new StringBuilder() : null;
        while (More && !Ends())
        {
            if (Now == '@' && _razor)
            {
                var from = _i;
                Transition();
                if (_i > from + 1 && At(from + 1) != '@') { hasCode = true; js?.Append('0').Append(' ', Math.Max(0, Math.Min(_i, _s.Length) - from - 1)); }
                else js?.Append(_s, from, Math.Min(_i, _s.Length) - from);
                continue;
            }
            js?.Append(Now);
            _i++;
        }
        var stop = Math.Min(_i, _s.Length);
        if (quote != '\0' && More) _i++;
        e.Attributes.Add(new MarkupAttribute(name, _s[start..stop], start, hasCode));
        if (js is { Length: > 0 }) Put(new Piece(_script, PieceKind.Code, start, js.ToString().Replace("&quot;", "\"     ").Replace("&#39;", "'    ")));
    }

    /// <summary>Shop.Parts.OrderCard is an OrderCard.</summary>
    private static string Last(string tag) => tag[(tag.LastIndexOf('.') + 1)..];

    /// <summary>Text with an expression in it, rather than one expression: "@a, @b".</summary>
    private bool Mixed(string value)
    {
        var inner = new MarkupReader(value, true, _component, _script, _style, _code);
        inner.Transition();
        while (inner.More && char.IsWhiteSpace(inner.Now)) inner._i++;
        // "@Order.Total + 1" is written @(…); but "@(() => Pay(o))" and "@a.b" are all there is
        return inner.More;
    }

    /// <summary>What goes before the value of a tag helper's attribute to make it code, or null when it is text.</summary>
    private static string? Helper(MarkupElement e, string name) => name.ToLowerInvariant() switch
    {
        "asp-for" => "Model.",
        "asp-items" or "asp-validation-for" => name.EndsWith("for", StringComparison.Ordinal) ? "Model." : "",
        "for" when e.Tag.Equals("partial", StringComparison.OrdinalIgnoreCase) => "Model.",
        "model" or "view-data" when e.Tag == "partial" => "",
        _ => null,
    };

    /// <summary>Where a quoted value ends. Brackets of an expression can hold the same quotes.</summary>
    private int ValueEnd(char quote)
    {
        var k = _i;
        while (k < _s.Length)
        {
            var c = _s[k];
            if (quote == '\0' ? char.IsWhiteSpace(c) || c == '>' : c == quote) return k;
            if (_razor && c == '@' && At(k + 1) == '(' && Balanced(k + 1) is > 0 and var end) { k = end; continue; }
            if (_razor && c == '@' && Starts(At(k + 1)) && !(k > _i && Part(At(k - 1)))) { k = ExpressionEnd(k + 1); continue; }
            k++;
        }
        return k;
    }

    // ---- C# in Razor -----------------------------------------------------------------------------------------

    /// <summary>What an '@' starts.</summary>
    private void Transition()
    {
        var at = _i++;
        if (!More) return;
        if (Now == '@') { _i++; return; }
        if (Now == '*') { var e = _s.IndexOf("*@", _i, StringComparison.Ordinal); _i = e < 0 ? _s.Length : e + 2; return; }
        if (Now == '(')
        {
            var end = Balanced(_i);
            if (end < 0) return;
            Add(PieceKind.Code, _i, end);
            _i = end;
            Glue(";");
            return;
        }
        if (Now == '{') { Block(); return; }
        if (Part(At(at - 1)) && Part(Now)) return; // someone@example.com
        if (!Starts(Now)) return;
        var k = _i;
        while (Part(At(k))) k++;
        var word = _s[_i..k];
        if (Directive(word, k)) return;
        if (word is "if" or "for" or "foreach" or "while" or "do" or "switch" or "lock" or "try" || word == "using") { Statement(); return; }
        Expression();
    }

    private string Line(int from)
    {
        var e = _s.IndexOf('\n', from);
        return _s[from..(e < 0 ? _s.Length : e)].TrimEnd('\r', ' ', '\t', ';');
    }

    private bool Directive(string word, int k)
    {
        var rest = Line(k);
        var pad = rest.Length - rest.TrimStart().Length;
        var start = k + pad;
        var end = k + rest.Length;
        void Done() => _i = Math.Max(end, k);
        bool Apart() => pad > 0;
        switch (word)
        {
            case "code" or "functions":
            {
                var open = k;
                while (char.IsWhiteSpace(At(open))) open++;
                if (At(open) != '{') return false;
                Members(open);
                return true;
            }
            case "section":
            {
                var open = _s.IndexOf('{', k);
                if (open < 0 || !Apart()) return false;
                _file.Directives.Add((word, _s[start..open].Trim(), start));
                _i = open + 1;
                Markup(End.Brace, "");
                return true;
            }
            case "using" when Apart() && !rest.TrimStart().StartsWith('('):
                Add(PieceKind.Code, _i, end);
                Glue(";\n");
                Done();
                return true;
            case "model" when Apart():
                Add(PieceKind.Field, start, end);
                Glue(" Model;");
                Done();
                return true;
            case "inject" when Apart():
                Add(PieceKind.Field, start, end);
                Glue(";");
                Done();
                return true;
            case "inherits" or "implements" when Apart():
                Add(PieceKind.Base, start, end);
                Glue(";");
                Done();
                return true;
            case "typeparam" when Apart():
                Add(PieceKind.TypeParameter, start, end);
                Glue(";");
                Done();
                return true;
            case "attribute" when Apart():
                Add(PieceKind.Code, start, end);
                Glue(";");
                Done();
                return true;
            case "layout" when Apart():
                _file.Directives.Add((word, rest.Trim(), start));
                Glue("typeof(");
                Add(PieceKind.Code, start, end);
                Glue(");");
                Done();
                return true;
            case "page" or "namespace" or "addTagHelper" or "removeTagHelper" or "tagHelperPrefix" or "preservewhitespace" or "rendermode" when Apart() || rest.Length == 0:
                _file.Directives.Add((word, rest.Trim(), start));
                Done();
                return true;
            default: return false;
        }
    }

    /// <summary>@{ … }, from the brace.</summary>
    private void Block()
    {
        var open = _i++;
        Code(open, 1);
    }

    /// <summary>@code { … }, from the brace. The markup in it is taken apart as in the page, so that what it says isn't taken for code.</summary>
    private void Members(int open)
    {
        var (around, own) = (_block, _own);
        _block = _file.Members.Count + 1;
        _own = [];
        _i = open + 1;
        Code(_i, 1, PieceKind.Members);
        var end = Math.Min(_i, _s.Length);
        var text = new StringBuilder(end - open);
        var at = open + 1;
        foreach (var (from, code) in _own)
        {
            for (; at < from; at++) text.Append(_s[at] is '\n' or '\r' ? _s[at] : ' ');
            text.Append(code);
            at = from + code.Length;
        }
        _file.Members.Add((open + 1, text.ToString()));
        (_block, _own) = (around, own);
    }

    /// <summary>@if (…) { … } else { … }: code, with markup where a statement can start.</summary>
    private void Statement()
    {
        var first = _i;
        while (true)
        {
            var start = _i;
            // The words and brackets before the block.
            while (More && Now != '{' && Now != ';')
            {
                if (Now == '@' && At(_i + 1) == '*') { Add(PieceKind.Code, start, _i); Transition(); start = _i; }
                else if (Now is '(' or '[') { var e = Balanced(_i); _i = e < 0 ? _s.Length : e; }
                else if (Literal(_i) is > 0 and var past) _i = past;
                else if (Now is '<' or '\n' && _i - start > 400) break;
                else _i++;
            }
            if (!More || Now == ';') { if (More) _i++; Add(PieceKind.Code, start, Math.Min(_i, _s.Length)); return; }
            _i++;
            Code(start, 1);
            var k = _i;
            while (char.IsWhiteSpace(At(k))) k++;
            var word = k;
            while (Part(At(word))) word++;
            if (_s[k..Math.Min(word, _s.Length)] is not ("else" or "catch" or "finally" or "while") || Is("while", first) && _s[k..word] == "while") return;
            if (_s[k..word] == "while")
            {
                // do { … } while (…);
                if (!Is("do", first)) return;
                var e = _s.IndexOf(';', k);
                Add(PieceKind.Code, k, e < 0 ? _s.Length : e + 1);
                _i = e < 0 ? _s.Length : e + 1;
                return;
            }
            _i = k;
        }
    }

    /// <summary>Code up to the closing brace, which belongs to it. <paramref name="start"/> is where the piece at hand began.</summary>
    /// <param name="first">What its first piece is. That of members has no closing brace.</param>
    private void Code(int start, int level, PieceKind first = PieceKind.Code)
    {
        if (++_depth > 400) { _i = _s.Length; return; }
        var members = first == PieceKind.Members;
        void Own(int from, int to)
        {
            Add(first, from, to);
            if (members && to > from) _own!.Add((from, _s[from..to]));
            if (to > from) first = PieceKind.Code;
        }
        var fresh = true; // a statement can start here
        while (More)
        {
            var c = Now;
            if (char.IsWhiteSpace(c)) { _i++; continue; }
            if (c == '@' && At(_i + 1) == '*')
            {
                Own(start, _i);
                Transition();
                start = _i;
                continue;
            }
            if (Literal(_i) is > 0 and var past) { fresh = fresh && At(_i) == '/'; _i = past; continue; }
            if (c == '{') { level++; _i++; fresh = true; continue; }
            if (c == '}') { _i++; fresh = true; if (--level == 0) { Own(start, members ? _i - 1 : _i); _depth--; return; } continue; }
            if (c is ';' or ':') { _i++; fresh = true; continue; }
            var template = c == '@' && At(_i + 1) == '<';
            if (template || fresh && c == '<' && (Starts(At(_i + 1)) || At(_i + 1) == '!') || fresh && c == '@' && At(_i + 1) == ':')
            {
                Own(start, _i);
                if (At(_i + 1) == ':') { _i += 2; Markup(End.Line, ""); }
                else
                {
                    if (template) { Glue("null"); if (members) _own!.Add((_i, "null")); _i++; }
                    if (Is("<!--", _i)) { var e = _s.IndexOf("-->", _i, StringComparison.Ordinal); _i = e < 0 ? _s.Length : e + 3; }
                    else
                    {
                        var (tag, closed) = Element();
                        if (!closed) Markup(End.Tag, tag);
                    }
                }
                start = _i;
                fresh = !template;
                continue;
            }
            if (c == '@' && (Starts(At(_i + 1)) || At(_i + 1) is '(' or '{'))
            {
                if (fresh && (Is("@model ", _i) || Is("@inject ", _i) || Is("@inherits ", _i)))
                {
                    Own(start, _i);
                    Transition();
                    start = _i;
                    continue;
                }
                // @Html.Raw(x) where a statement can start: the '@' does nothing.
                Own(start, _i);
                start = ++_i;
                continue;
            }
            fresh = c == ')' && false;
            _i++;
        }
        Own(start, _s.Length);
        _depth--;
    }

    /// <summary>@Order.Total, @Html.Raw(x)[0], @await Load()</summary>
    private void Expression()
    {
        var end = ExpressionEnd(_i);
        Add(PieceKind.Code, _i, end);
        _i = end;
        Glue(";");
    }

    private int ExpressionEnd(int k)
    {
        if (Is("await ", k)) { k += 6; while (At(k) == ' ') k++; }
        while (Part(At(k))) k++;
        while (k < _s.Length)
        {
            var c = At(k);
            if (c is '(' or '[')
            {
                var e = Balanced(k);
                if (e < 0) break;
                k = e;
            }
            else if (c == '.' && Starts(At(k + 1)) || c == '?' && At(k + 1) == '.' && Starts(At(k + 2)) || c == '!' && At(k + 1) == '.' && Starts(At(k + 2)))
            {
                k += c == '.' ? 1 : 2;
                while (Part(At(k))) k++;
            }
            else if (c == '?' && At(k + 1) == '[') k++;
            else break;
        }
        return k;
    }

    /// <summary>Past the bracket that closes the one at <paramref name="k"/>, or -1.</summary>
    private int Balanced(int k)
    {
        var level = 0;
        while (k < _s.Length)
        {
            if (Literal(k) is > 0 and var past) { k = past; continue; }
            if (_s[k] == '@' && At(k + 1) == '*') { var e = _s.IndexOf("*@", k, StringComparison.Ordinal); if (e < 0) return -1; k = e + 2; continue; }
            if (_s[k] is '(' or '[' or '{') level++;
            else if (_s[k] is ')' or ']' or '}' && --level == 0) return k + 1;
            k++;
        }
        return -1;
    }

    /// <summary>Past the C# string, character or comment that starts at <paramref name="k"/>, or 0.</summary>
    private int Literal(int k)
    {
        var c = _s[k];
        if (c == '/' && At(k + 1) == '/') { var e = _s.IndexOf('\n', k); return e < 0 ? _s.Length : e; }
        if (c == '/' && At(k + 1) == '*') { var e = _s.IndexOf("*/", k + 2, StringComparison.Ordinal); return e < 0 ? _s.Length : e + 2; }
        if (c == '\'')
        {
            // A character; an apostrophe in markup inside code ("don't") has no partner nearby.
            var e = k + (At(k + 1) == '\\' ? 3 : 2);
            while (e < k + 9 && At(e) != '\'') e++;
            return At(e) == '\'' ? e + 1 : 0;
        }
        var q = k;
        var verbatim = false;
        var holes = 0;
        while (At(q) is '$' or '@') { if (At(q) == '@') verbatim = true; else holes++; q++; }
        if (At(q) != '"' || q > k + 4) return 0;
        var raw = 0;
        while (At(q + raw) == '"') raw++;
        if (raw >= 3)
        {
            var e = _s.IndexOf(new string('"', raw), q + raw, StringComparison.Ordinal);
            return e < 0 ? _s.Length : e + raw;
        }
        for (q++; q < _s.Length; q++)
        {
            var d = _s[q];
            if (d == '\\' && !verbatim) { q++; continue; }
            if (d == '"') { if (verbatim && At(q + 1) == '"') { q++; continue; } return q + 1; }
            if (d == '{' && holes > 0) { if (At(q + 1) == '{') { q++; continue; } var e = Balanced(q); if (e < 0) return 0; q = e - 1; continue; }
            if (d == '\n' && !verbatim) return 0;
        }
        return 0;
    }
}
