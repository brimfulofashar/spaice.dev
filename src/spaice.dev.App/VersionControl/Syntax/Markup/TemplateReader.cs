using System.Text;

namespace VersionControl.Syntax.Markup;

/// <summary>
/// Reads the template of a component: HTML whose attributes and text hold code. The code is written out as statements in
/// the component's own language, in the order and the scope it has in the template: a v-for becomes a for around what it
/// repeats, a component's tag a tag with its props. The names in it keep their places in the file.
/// </summary>
internal sealed partial class TemplateReader
{
    private readonly string _s;
    private readonly int _end;
    private readonly string _language;
    private readonly MarkupFile _file;
    private int _i;

    /// <summary>The elements that are open, and what closes the code around each.</summary>
    private readonly Stack<(string Tag, string Close)> _open = new();

    private TemplateReader(string text, int start, int end, string language, MarkupFile file)
        => (_s, _i, _end, _language, _file) = (text, start, end, language, file);

    /// <summary>A .vue file.</summary>
    public static MarkupFile ReadVue(string text, string script, string typed, string style)
    {
        var file = new MarkupFile { LineStarts = MarkupReader.StartsOf(text) };
        var templates = new List<(int Start, int End)>();
        var bound = new List<(int Start, int End)>();
        var language = script;
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf('<', i);
            if (open < 0) break;
            if (string.CompareOrdinal(text, open, "<!--", 0, 4) == 0) { var e = text.IndexOf("-->", open, StringComparison.Ordinal); i = e < 0 ? text.Length : e + 3; continue; }
            if (open + 1 >= text.Length || !char.IsLetter(text[open + 1])) { i = open + 1; continue; }
            var r = new TemplateReader(text, open, text.Length, script, file);
            var tag = r.ReadTag(out var attributes, out var closed);
            i = r._i;
            var element = new MarkupElement { Tag = tag, Start = open, End = i };
            foreach (var a in attributes) element.Attributes.Add(new MarkupAttribute(a.Name, a.Value, a.ValueAt, false));
            if (closed) continue;
            var lang = element["lang"]?.Value.Trim().ToLowerInvariant() ?? "";
            var end = EndOf(text, i, tag);
            switch (tag)
            {
                case "template":
                    if (lang is "" or "html") templates.Add((i, end));
                    break;
                case "script":
                    file.Elements.Add(element);
                    if (lang is "ts" or "tsx") language = typed;
                    if (element["generic"] is { Value.Length: > 0 } generic) file.Directives.Add(("generic", generic.Value, generic.Start));
                    if (element["setup"] != null) file.Directives.Add(("setup", "", open));
                    if (lang is "tsx" or "jsx") file.Directives.Add(("jsx", "", open));
                    if (end > i) file.Pieces.Add(new Piece(script, PieceKind.Whole, i, text[i..end]));
                    break;
                case "style":
                    for (var at = text.IndexOf("v-bind(", i, end - i, StringComparison.Ordinal); at >= 0 && at < end; at = text.IndexOf("v-bind(", at + 7, Math.Max(0, end - at - 7), StringComparison.Ordinal))
                        if (text.IndexOf(')', at) is > 0 and var stop && stop < end)
                        {
                            // color: v-bind('theme.color')
                            var from = at + 7;
                            while (from < stop && text[from] is ' ' or '\'' or '"') from++;
                            while (stop > from && text[stop - 1] is ' ' or '\'' or '"') stop--;
                            if (stop > from) bound.Add((from, stop));
                        }
                    if (lang is "" or "css" or "postcss" && end > i) file.Pieces.Add(new Piece(style, PieceKind.Whole, i, text[i..end]) { Parameter = element["module"] != null ? "module" : null });
                    break;
            }
            i = Math.Min(text.Length, end);
        }
        // Both scripts of a component are in the same language, and so is its template.
        for (var k = 0; k < file.Pieces.Count; k++) if (file.Pieces[k].Language == script) file.Pieces[k] = file.Pieces[k] with { Language = language };
        foreach (var (start, end) in templates) new TemplateReader(text, start, end, language, file).Vue();
        foreach (var (start, end) in bound) { var r = new TemplateReader(text, start, end, language, file); r.Value(start, end); }
        return file;
    }

    /// <summary>Where the end tag of an element at the top of the file is.</summary>
    private static int EndOf(string text, int from, string tag)
    {
        var level = 1;
        for (var i = from; i < text.Length; )
        {
            var next = text.IndexOf('<', i);
            if (next < 0) break;
            if (string.CompareOrdinal(text, next, "<!--", 0, 4) == 0 && tag == "template") { var e = text.IndexOf("-->", next, StringComparison.Ordinal); i = e < 0 ? text.Length : e + 3; continue; }
            bool Is(string what) => string.CompareOrdinal(text, next, what, 0, what.Length) == 0 && next + what.Length < text.Length && text[next + what.Length] is '>' or ' ' or '\n' or '\r' or '\t' or '/';
            if (Is("</" + tag)) { if (--level == 0) return next; }
            else if (tag == "template" && Is("<template"))
            {
                var r = new TemplateReader(text, next, text.Length, "", new MarkupFile());
                r.ReadTag(out _, out var closed);
                if (!closed) level++;
                i = Math.Max(next + 1, r._i);
                continue;
            }
            i = next + 1;
        }
        return text.Length;
    }

    // ---- pieces ------------------------------------------------------------------------------------------------------

    private readonly record struct Attr(string Name, int At, string Value, int ValueAt, bool HasValue);

    private void Glue(string text, int at) => _file.Pieces.Add(new Piece(_language, PieceKind.Glue, Math.Clamp(at, 0, Math.Max(0, _s.Length - 1)), text));

    /// <summary>Code as it stands in the file, without the entities of HTML.</summary>
    private void Code(int start, int end)
    {
        if (end <= start) return;
        var text = _s[start..end];
        if (text.Contains('&'))
            text = text.Replace("&amp;&amp;", "&&        ").Replace("&quot;", "\"     ").Replace("&#39;", "'    ").Replace("&apos;", "'     ").Replace("&lt;", "<   ").Replace("&gt;", ">   ").Replace("&amp;", "&    ");
        _file.Pieces.Add(new Piece(_language, PieceKind.Code, start, text));
    }

    /// <summary>An expression by itself, in brackets so that a prop called type is not taken for the start of a declaration.</summary>
    private void Value(int start, int end)
    {
        Glue("(", start);
        Code(start, end);
        Glue(");", end);
    }

    private bool Blank(int start, int end) { for (var k = start; k < end; k++) if (!char.IsWhiteSpace(_s[k])) return false; return true; }

    // ---- tags --------------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Void = new("area base br col embed hr img input link meta param source track wbr".Split(' '), StringComparer.Ordinal);

    private char At(int i) => i >= 0 && i < _end ? _s[i] : '\0';

    /// <summary>From the '&lt;' of a start tag to past its '&gt;'.</summary>
    private string ReadTag(out List<Attr> attributes, out bool closed)
    {
        attributes = new List<Attr>();
        closed = false;
        var at = ++_i;
        while (_i < _end && !char.IsWhiteSpace(_s[_i]) && _s[_i] is not ('>' or '<') && !(_s[_i] == '/' && At(_i + 1) == '>')) _i++;
        var tag = _s[at.._i];
        while (_i < _end)
        {
            var c = _s[_i];
            if (char.IsWhiteSpace(c)) { _i++; continue; }
            if (c == '>') { _i++; break; }
            if (c == '/' && At(_i + 1) == '>') { _i += 2; closed = true; break; }
            if (c is '/' or '"' or '\'') { _i++; continue; }
            if (c == '<') break; // never closed
            var from = _i;
            var bracket = 0;
            while (_i < _end && !(bracket == 0 && (char.IsWhiteSpace(_s[_i]) || _s[_i] is '=' or '>' || _s[_i] == '/' && At(_i + 1) == '>')))
            {
                if (_s[_i] is '[' or '(') bracket++;
                else if (_s[_i] is ']' or ')') bracket--;
                _i++;
            }
            if (_i == from) { _i++; continue; }
            var name = _s[from.._i];
            var past = _i;
            while (_i < _end && char.IsWhiteSpace(_s[_i])) _i++;
            if (At(_i) != '=') { _i = past; attributes.Add(new Attr(name, from, "", from, false)); continue; }
            _i++;
            while (_i < _end && char.IsWhiteSpace(_s[_i])) _i++;
            var quote = At(_i) is '"' or '\'' ? _s[_i++] : '\0';
            var start = _i;
            while (_i < _end && (quote != '\0' ? _s[_i] != quote : !char.IsWhiteSpace(_s[_i]) && _s[_i] != '>')) _i++;
            attributes.Add(new Attr(name, from, _s[start..Math.Min(_i, _end)], start, true));
            if (quote != '\0' && _i < _end) _i++;
        }
        return tag;
    }

    /// <summary>order-card is OrderCard, total-amount totalAmount.</summary>
    private static string Camel(string name, bool capital)
    {
        var s = new StringBuilder(name.Length);
        var up = capital;
        foreach (var c in name)
        {
            if (c == '-') { up = true; continue; }
            s.Append(up ? char.ToUpperInvariant(c) : c);
            up = false;
        }
        return s.ToString();
    }

    /// <summary>A name, written as it is in the file when it needs no change.</summary>
    private void Name(string name, int at)
    {
        if (string.CompareOrdinal(_s, at, name, 0, name.Length) == 0) Code(at, at + name.Length);
        else Glue(name, at);
    }

    private static bool IsName(string s) => s.Length > 0 && (char.IsLetter(s[0]) || s[0] is '_' or '$') && s.All(c => char.IsLetterOrDigit(c) || c is '_' or '$' or '.');

    /// <summary>The string literals and object keys of :class="['card', { active: on, 'is-big': big }]" are classes too.</summary>
    private void ClassesIn(MarkupElement e, int start, int end)
    {
        var depth = new Stack<char>();
        var key = false;
        for (var k = start; k < end; k++)
        {
            var c = _s[k];
            if (c is '\'' or '"' or '`')
            {
                var from = ++k;
                while (k < end && _s[k] != c) k++;
                var text = _s[from..Math.Min(k, end)];
                var before = from - 2;
                while (before > start && char.IsWhiteSpace(_s[before])) before--;
                // status === 'paid' compares it
                if (!(before > start && _s[before] == '=') && !text.Contains("${", StringComparison.Ordinal)) e.Attributes.Add(new MarkupAttribute("data-class", text, from, false));
                key = false;
            }
            else if (c is '{' or '(' or '[') { depth.Push(c); key = c == '{'; }
            else if (c is '}' or ')' or ']') { if (depth.Count > 0) depth.Pop(); key = false; }
            else if (c == ',') key = depth.Count > 0 && depth.Peek() == '{';
            else if (key && (char.IsLetter(c) || c == '_'))
            {
                var from = k;
                while (k + 1 < end && (char.IsLetterOrDigit(_s[k + 1]) || _s[k + 1] is '_' or '$')) k++;
                e.Attributes.Add(new MarkupAttribute("data-class", _s[from..(k + 1)], from, false));
                key = false;
            }
            else if (!char.IsWhiteSpace(c)) key = false;
        }
    }

    // ---- Vue ---------------------------------------------------------------------------------------------------------

    private void Vue()
    {
        while (_i < _end)
        {
            var c = _s[_i];
            if (c == '{' && At(_i + 1) == '{')
            {
                var close = _s.IndexOf("}}", _i + 2, StringComparison.Ordinal);
                if (close < 0 || close > _end) { _i += 2; continue; }
                while (At(close + 2) == '}') close++; // {{ { a: 1 }}}
                if (!Blank(_i + 2, close)) Value(_i + 2, close);
                _i = close + 2;
                continue;
            }
            if (c != '<') { _i++; continue; }
            if (At(_i + 1) == '!') { var e = _s.IndexOf(string.CompareOrdinal(_s, _i, "<!--", 0, 4) == 0 ? "-->" : ">", _i + 1, StringComparison.Ordinal); _i = e < 0 ? _end : e + 1; continue; }
            if (At(_i + 1) == '/') { EndTag(); continue; }
            if (!char.IsLetter(At(_i + 1))) { _i++; continue; }
            VueElement();
        }
        while (_open.Count > 0) Close();
    }

    private void EndTag()
    {
        var from = _i + 2;
        while (_i < _end && _s[_i] != '>') _i++;
        var name = _s[from..Math.Max(from, _i)].Trim();
        if (_i < _end) _i++;
        if (_open.Any(o => o.Tag == name)) while (Close() != name) { }
    }

    private string Close()
    {
        var (tag, close) = _open.Pop();
        if (close.Length > 0) Glue(close, Math.Min(_i, _end) - 1);
        return tag;
    }

    /// <summary>Attributes that are HTML's or Vue's own on every element.</summary>
    private static bool Common(string name) => name is "class" or "style" or "id" or "key" or "ref" or "slot" or "is" or "slot-scope" or "scope" or "inline-template" || name.StartsWith("data-", StringComparison.Ordinal) || name.StartsWith("aria-", StringComparison.Ordinal);

    private void VueElement()
    {
        var start = _i;
        var tag = ReadTag(out var all, out var closed);
        var e = new MarkupElement { Tag = tag, Start = start, End = _i };
        _file.Elements.Add(e);
        var component = tag.Contains('-') || tag.Contains('.') || char.IsUpper(tag[0]);
        var close = "";
        var bound = new List<Attr>();
        var first = new List<Attr>(); // before the tag
        Attr? loop = null, slot = null;
        foreach (var a in all)
        {
            switch (a.Name)
            {
                case "v-for": loop = a; break;
                case "v-if" or "v-else-if" or "v-show" or "v-html" or "v-text" or "v-memo": first.Add(a); break;
                case "slot-scope" or "scope" when a.HasValue && tag != "th": slot = a; break;
                case "v-else" or "v-pre" or "v-once" or "v-cloak": break;
                default:
                    if (a.Name[0] == '#' || a.Name == "v-slot" || a.Name.StartsWith("v-slot:", StringComparison.Ordinal)) { if (a.HasValue) slot = a; _file.Directives.Add(("slot", a.Name, a.At)); }
                    else if (a.Name[0] is ':' or '@' or '.' || a.Name.StartsWith("v-", StringComparison.Ordinal)) bound.Add(a);
                    else
                    {
                        e.Attributes.Add(new MarkupAttribute(a.Name, a.Value, a.ValueAt, false));
                        if (a.Name == "ref" && IsName(a.Value)) first.Add(a);
                        else if (component && !Common(a.Name) && !a.Name.Contains(':')) bound.Add(a);
                    }
                    break;
            }
        }
        if (loop is { HasValue: true } f) close = Loop(f) + close;
        foreach (var a in first) Value(a.ValueAt, a.ValueAt + a.Value.Length);
        if (component || bound.Count > 0)
        {
            var later = new List<Attr>();
            Glue("<", start);
            Name(component ? Camel(tag, true) : tag, start + 1);
            foreach (var a in bound) if (!Bound(a, component, e)) later.Add(a);
            Glue("/>;", _i - 1);
            foreach (var a in later)
            {
                // v-focus="on" is what the script calls vFocus.
                var name = a.Name[2..].Split(':', '.')[0];
                if (name is "on" or "bind") { }
                else { Glue("v" + Camel(name, true) + ";", a.At); }
                if (a.HasValue && !Blank(a.ValueAt, a.ValueAt + a.Value.Length)) Value(a.ValueAt, a.ValueAt + a.Value.Length);
            }
        }
        if (closed || !component && Void.Contains(tag)) { if (close.Length > 0) Glue(close, _i - 1); return; }
        if (slot is { } s && !Blank(s.ValueAt, s.ValueAt + s.Value.Length))
        {
            Glue("{const ", s.ValueAt);
            Code(s.ValueAt, s.ValueAt + s.Value.Length);
            Glue("=null;", s.ValueAt + s.Value.Length);
            close = "}" + close;
        }
        _open.Push((tag, close));
        if (tag is "script" or "style") while (_i < _end && _s[_i] != '<') _i++;
    }

    /// <summary>(order, index) in orders: for (const order of orders) { const index = 0;</summary>
    private string Loop(Attr a)
    {
        var v = a.Value;
        var depth = 0;
        var at = -1;
        for (var k = 0; k + 3 < v.Length && at < 0; k++)
        {
            if (v[k] is '(' or '[' or '{') depth++;
            else if (v[k] is ')' or ']' or '}') depth--;
            else if (depth == 0 && char.IsWhiteSpace(v[k]) && v[k + 1] is 'i' or 'o' && v[(k + 1)..(k + 3)] is "in" or "of" && char.IsWhiteSpace(v[k + 3])) at = k;
        }
        if (at < 0) return "";
        var (from, to) = (0, at);
        while (from < to && char.IsWhiteSpace(v[from])) from++;
        while (to > from && char.IsWhiteSpace(v[to - 1])) to--;
        if (v[from] == '(' && v[to - 1] == ')') (from, to) = (from + 1, to - 1);
        var names = new List<(int From, int To)>();
        depth = 0;
        for (int k = from, one = from; k <= to; k++)
        {
            if (k == to || v[k] == ',' && depth == 0) { if (k > one) names.Add((one, k)); one = k + 1; continue; }
            if (v[k] is '(' or '[' or '{') depth++;
            else if (v[k] is ')' or ']' or '}') depth--;
        }
        if (names.Count == 0) return "";
        var list = a.ValueAt + at + 3;
        Glue("for (const ", a.ValueAt);
        Code(a.ValueAt + names[0].From, a.ValueAt + names[0].To);
        Glue(" of (", list);
        Code(list, a.ValueAt + v.Length);
        Glue(")) {", a.ValueAt + v.Length);
        foreach (var (x, y) in names.Skip(1)) { Glue("const ", a.ValueAt + x); Code(a.ValueAt + x, a.ValueAt + y); Glue("=null;", a.ValueAt + y); }
        return "}";
    }

    /// <summary>One attribute of a tag in code, or false when it is a directive that belongs after the tag.</summary>
    private bool Bound(Attr a, bool component, MarkupElement e)
    {
        var end = a.ValueAt + a.Value.Length;
        var name = a.Name;
        var at = a.At;
        if (name[0] is not (':' or '@' or '.' or 'v') || name[0] == 'v' && !name.StartsWith("v-", StringComparison.Ordinal))
        {
            // title="Order"
            Glue(" ", at);
            Name(Camel(name, false), at);
            if (a.HasValue) Glue("=\"" + new string(a.Value.Select(c => c is '"' or '\n' or '\r' or '\\' or '{' or '$' ? ' ' : c).ToArray()) + "\"", a.ValueAt);
            return true;
        }
        string kind;
        if (name[0] == ':') (kind, name, at) = ("bind", name[1..], at + 1);
        else if (name[0] == '.') (kind, name, at) = ("bind", name[1..], at + 1);
        else if (name[0] == '@') (kind, name, at) = ("on", name[1..], at + 1);
        else
        {
            var colon = name.IndexOf(':');
            kind = (colon < 0 ? name[2..] : name[2..colon]).Split('.')[0];
            if (kind is not ("bind" or "on" or "model")) return false;
            (name, at) = colon < 0 ? ("", at) : (name[(colon + 1)..], at + colon + 1);
        }
        var plain = name.StartsWith('[') ? name : name.Split('.')[0];
        var empty = !a.HasValue || Blank(a.ValueAt, end);
        Glue(" ", at);
        if (plain.StartsWith('['))
        {
            // :[name]="value"
            var close = plain.IndexOf(']');
            Glue("dynamic={[", at);
            Code(at + 1, at + Math.Max(1, close));
            Glue(",", at);
            if (!empty) { if (kind == "on") Handler(a.ValueAt, end); else Code(a.ValueAt, end); }
            Glue("]}", end);
            return true;
        }
        switch (kind)
        {
            case "bind":
                if (plain.Length == 0)
                {
                    if (empty) return true;
                    Glue("{...", a.ValueAt);
                    Code(a.ValueAt, end);
                    Glue("}", end);
                    return true;
                }
                if (plain == "class" && !empty) ClassesIn(e, a.ValueAt, end);
                Name(Camel(plain, false), at);
                Glue("={", a.ValueAt);
                if (empty) Name(Camel(plain, false), at); // :total
                else Code(a.ValueAt, end);
                Glue("}", end);
                return true;
            case "model":
                if (empty) return true;
                Glue(plain.Length > 0 ? Camel(plain, false) : component ? "modelValue" : "value", at);
                Glue("={", a.ValueAt);
                Code(a.ValueAt, end);
                Glue("}", end);
                return true;
            default:
                if (plain.Length == 0) { if (!empty) { Glue("{...", a.ValueAt); Code(a.ValueAt, end); Glue("}", end); } return true; }
                Glue("on:" + Camel(plain, false).Replace('.', '-'), at);
                if (empty) return true;
                Glue("={", a.ValueAt);
                Handler(a.ValueAt, end);
                Glue("}", end);
                return true;
        }
    }

    /// <summary>@pay="pay" and @pay="o => pay(o)" are functions, @pay="count++; pay($event)" is the body of one.</summary>
    private void Handler(int start, int end)
    {
        var text = _s[start..end].Trim().TrimEnd(';').TrimEnd();
        var function = IsName(text) || text.StartsWith("function", StringComparison.Ordinal) || text.StartsWith("async", StringComparison.Ordinal) || IsArrow(text);
        if (function) { while (end > start && (char.IsWhiteSpace(_s[end - 1]) || _s[end - 1] == ';')) end--; Code(start, end); return; }
        Glue("($event) => {", start);
        Code(start, end);
        Glue(";}", end);
    }

    /// <summary>x => …, (a, b) => …</summary>
    private static bool IsArrow(string text)
    {
        var k = 0;
        if (text.StartsWith('('))
        {
            var depth = 0;
            for (; k < text.Length; k++) if (text[k] == '(') depth++; else if (text[k] == ')' && --depth == 0) break;
            k++;
        }
        else while (k < text.Length && (char.IsLetterOrDigit(text[k]) || text[k] is '_' or '$')) k++;
        while (k < text.Length && char.IsWhiteSpace(text[k])) k++;
        return k + 1 < text.Length && (text[k] == '=' && text[k + 1] == '>' || text[k] == ':');
    }
}
