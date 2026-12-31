using VersionControl.Syntax;
using VersionControl.Syntax.Markup;

namespace VersionControl.Resolve;

/// <summary>A class that templates of Angular name: a component or directive by its selector, a pipe by its name.</summary>
internal sealed class Directive(Symbol type)
{
    public readonly Symbol Type = type;

    /// <summary>app-card, button[appTip], [appTip]: an element has to fit one of them.</summary>
    public readonly List<(string? Tag, List<string> With, List<string> Without)> Selectors = new();
    public string? Pipe;

    /// <summary>What it says itself; its base classes may have more.</summary>
    public readonly Dictionary<string, Project.Prop> Props = new(StringComparer.Ordinal);
}

/// <summary>
/// Angular: a template belongs to the class whose @Component names it, and what it names are the members of that class.
/// The tags and attributes in it are matched with the selectors of the project's components and directives.
/// </summary>
internal sealed partial class Project
{
    private readonly Dictionary<Symbol, Directive> _directives = new();
    private readonly Dictionary<string, List<Directive>> _pipes = new(StringComparer.Ordinal);

    /// <summary>Those whose selector names an element, by that name; and the ones that fit any element, by an attribute.</summary>
    private readonly Dictionary<string, List<Directive>> _byTag = new(StringComparer.Ordinal), _byAttribute = new(StringComparer.Ordinal);

    /// <summary>Templates written in a string.</summary>
    private readonly List<Page> _inline = new();

    private bool? _hasAngular;
    internal bool HasAngular => _hasAngular ??= _files.Any(f => f.Rules.Family == "javascript" && f.Imports.Values.Any(i => i.Path != null && i.Path.StartsWith("@angular/", StringComparison.Ordinal)));

    private bool? _hasRx;
    internal bool HasRx => _hasRx ??= _files.Any(f => f.Rules.Family == "javascript" && f.Imports.Values.Any(i => i.Path is "rxjs" or "rxjs/operators"));

    /// <summary>The '{' of what a decorator is given: @Component({ … }).</summary>
    private static IEnumerable<(string Name, int Open)> Decorators(Tok[] t)
    {
        for (var i = 0; i + 3 < t.Length; i++)
            if (t[i].Is("@") && t[i + 1].Text is "Component" or "Directive" or "Pipe" && t[i + 2].Is("(") && t[i + 2].Match > i)
                yield return (t[i + 1].Text, t[i + 3].Is("{") && t[i + 3].Match > i ? i + 3 : -1);
    }

    private static int OptionAt(Tok[] t, int open, string name)
    {
        if (open < 0) return -1;
        foreach (var (a, b) in SplitCommas(t, open + 1, t[open].Match)) if (a + 2 < b && t[a].Is(name) && t[a + 1].Is(":")) return a + 2;
        return -1;
    }

    /// <summary>Reads the templates that classes name or hold.</summary>
    private void FindTemplates()
    {
        var parts = new List<CodeFile>();
        var taken = new HashSet<Page>();
        foreach (var f in _files)
        {
            if (f.Rules.Family != "javascript" || f.Page != null) continue;
            var t = f.T;
            foreach (var (kind, open) in Decorators(t))
            {
                if (kind != "Component" || open < 0) continue;
                var unit = f.Parsed.Root.SelfAndDescendants().LastOrDefault(u => u.Kind == "class" && u.StartLine <= t[open].Line && t[open].Line <= u.EndLine);
                if (unit == null) continue;
                var styles = new List<string>();
                foreach (var option in new[] { "styleUrl", "styleUrls" })
                    if (OptionAt(t, open, option) is > 0 and var from)
                        for (var k = from; k <= Math.Max(from, t[from].Match); k++) if (t[k].Kind == TokKind.String) styles.Add(Normalise(f.Folder + "/" + Unquote(t[k].Text)));
                Page page;
                if (OptionAt(t, open, "templateUrl") is > 0 and var url && t[url].Kind == TokKind.String)
                {
                    if (PageAt(Normalise(f.Folder + "/" + Unquote(t[url].Text))) is not { IsVue: false } file || !taken.Add(file)) continue;
                    var text = string.Concat(file.File.Parsed.Lines);
                    page = new Page(file.File, TemplateReader.ReadAngular(text, 0, text.Length, f.Rules.Language));
                    file.More.AddRange(page.Markup.Elements.SelectMany(e => e.Attributes.Where(a => a.Name == "data-class").Select(a => (e, a))).GroupBy(x => x.e).Select(g => { var e = new MarkupElement { Tag = g.Key.Tag, Start = g.Key.Start, End = g.Key.End }; e.Attributes.AddRange(g.Select(x => x.a)); return e; }));
                    file.StylesAt.AddRange(styles);
                }
                else if (OptionAt(t, open, "template") is > 0 and var at && t[at].Kind == TokKind.String)
                {
                    var text = string.Concat(f.Parsed.Lines);
                    var line = f.Parsed.Lines.Take(t[at].Line).Sum(l => l.Length);
                    // selector: 'app-card', template: '<b></b>'
                    var key = text.IndexOf("template:", line, f.Parsed.Lines[t[at].Line].Length, StringComparison.Ordinal);
                    var start = text.IndexOfAny(new[] { '`', '\'', '"' }, key < 0 ? line : key);
                    if (start < 0) continue;
                    var end = start + 1;
                    while (end < text.Length && text[end] != text[start]) end += text[end] == '\\' ? 2 : 1;
                    page = new Page(f, TemplateReader.ReadAngular(text, start + 1, Math.Min(end, text.Length), f.Rules.Language));
                    page.StylesAt.AddRange(styles);
                    _inline.Add(page);
                }
                else continue;
                page.IsAngular = true;
                var part = new CodeFile { Path = page.File.Path, Parsed = page.File.Parsed, Rules = f.Rules, Reader = f.Reader, Folder = page.File.Folder, Stem = page.File.Stem, Page = page };
                part.Home = (f, unit);
                page.Script = part;
                ReadVuePieces(part);
                part.Settled = new bool[part.T.Length];
                foreach (var tag in part.Tags) if (tag.Attributes.LastOrDefault() is { Name: "$element" } n && int.TryParse(part.T[n.From + 1].Text, out var number)) page.TagOf[number] = tag;
                parts.Add(part);
            }
        }
        _files.AddRange(parts);
    }

    /// <summary>What components, directives and pipes are called, and what they take.</summary>
    private void FindDirectives(CodeFile f)
    {
        if (f.Rules.Family != "javascript" || f.Page != null || !HasAngular) return;
        var t = f.T;
        foreach (var (kind, open) in Decorators(t))
        {
            var line = open >= 0 ? t[open].Line : 0;
            if (open < 0) continue;
            ParsedUnit? unit = f.UnitAt[Math.Min(line, f.UnitAt.Length - 1)];
            while (unit != null && unit.Kind != "class") unit = unit.Parent;
            if (unit == null || !f.SymbolOf.TryGetValue(unit, out var type)) continue;
            var d = _directives[type] = new Directive(type);
            if (kind == "Pipe")
            {
                if (OptionAt(t, open, "name") is > 0 and var name && t[name].Kind == TokKind.String) Put(_pipes, d.Pipe = Unquote(t[name].Text), d);
                continue;
            }
            if (OptionAt(t, open, "selector") is > 0 and var said && t[said].Kind == TokKind.String) ReadSelector(d, Unquote(t[said].Text));
            foreach (var (option, before) in new[] { ("inputs", ""), ("outputs", "on:") })
                if (OptionAt(t, open, option) is > 0 and var list && t[list].Is("["))
                    foreach (var (a, b) in SplitCommas(t, list + 1, t[list].Match))
                        if (a + 1 == b && t[a].Kind == TokKind.String && Unquote(t[a].Text).Split(':') is var both && type.Members?.GetValueOrDefault(both[0].Trim()) is [var m, ..]) d.Props[before + both[^1].Trim()] = new Prop(m, false);
            ReadInputs(f, d);
        }
    }

    /// <summary>@Input() order, @Input({ required: true, alias: 'item' }) order, order = input.required&lt;Order&gt;(), @Output() pay, pay = output()</summary>
    private void ReadInputs(CodeFile f, Directive d)
    {
        if (d.Type.Members == null) return;
        var t = f.T;
        Symbol? Member(string name) => d.Type.Members.TryGetValue(name, out var all) ? all[0] : null;
        foreach (var unit in d.Type.Unit.SelfAndDescendants())
        {
            if (!f.Ranges.TryGetValue(unit, out var ranges)) continue;
            foreach (var (start, end) in ranges)
                for (var i = start; i + 2 < end; i++)
                {
                    if (t[i].Is("@") && t[i + 1].Text is "Input" or "Output" && t[i + 2].Is("(") && t[i + 2].Match > i)
                    {
                        var k = t[i + 2].Match + 1;
                        while (k < end && (t[k].Is("@") || t[k].Is("(") || t[k].Text is "public" or "private" or "protected" or "readonly" or "override" or "set" or "get" or "accessor" or "static" or "declare" && k + 1 < end && t[k + 1].Kind == TokKind.Word))
                            k = t[k].Is("@") ? k + 2 : t[k].Is("(") && t[k].Match > k ? t[k].Match + 1 : k + 1;
                        if (k >= end || Member(t[k].Text) is not { } m) continue;
                        var alias = i + 3 < end && t[i + 3].Kind == TokKind.String ? i + 3 : t[i + 3].Is("{") ? OptionAt(t, i + 3, "alias") : -1;
                        var needed = t[i + 3].Is("{") && OptionAt(t, i + 3, "required") is > 0 and var required && t[required].Is("true");
                        d.Props[(t[i + 1].Is("Output") ? "on:" : "") + (alias > 0 ? Unquote(t[alias].Text) : t[k].Text)] = new Prop(m, needed);
                        continue;
                    }
                    if (!t[i].Is("=") || t[i + 1].Text is not ("input" or "output" or "model" or "outputFromObservable") || !(t[i + 2].Text is "." or "(" or "<")) continue;
                    // order = input<Order>(), order: InputSignal<Order> = input()
                    var name = i - 1;
                    while (name > start && !(t[name].Kind == TokKind.Word && Member(t[name].Text) != null && (name == start || t[name].NewLine || t[name - 1].Text is "readonly" or "public" or "protected" or "private" or "override"))) name--;
                    if (Member(t[name].Text) is not { } signal) continue;
                    var must = t[i + 2].Is(".") && t[i + 3].Is("required");
                    var called = t[name].Text;
                    for (var k = i + 1; k < end && !t[k].NewLine | k < i + 8; k++)
                    {
                        if (!t[k].Is("(") || t[k].Match < k) continue;
                        if (SplitCommas(t, k + 1, t[k].Match).Select(x => x.Start).FirstOrDefault(x => x < t[k].Match && t[x].Is("{") && OptionAt(t, x, "alias") > 0, -1) is >= 0 and var options) called = Unquote(t[OptionAt(t, options, "alias")].Text);
                        break;
                    }
                    var output = t[i + 1].Text.StartsWith("output", StringComparison.Ordinal);
                    d.Props[(output ? "on:" : "") + called] = new Prop(signal, must);
                    if (t[i + 1].Is("model")) d.Props["on:" + called + "Change"] = new Prop(signal, false);
                }
        }
    }

    private void ReadSelector(Directive d, string selector)
    {
        foreach (var one in selector.Split(','))
        {
            string? tag = null;
            var with = new List<string>();
            var without = new List<string>();
            var list = with;
            var s = one.Trim();
            for (var i = 0; i < s.Length; )
            {
                if (s[i] == '[')
                {
                    var end = s.IndexOf(']', i);
                    if (end < 0) break;
                    list.Add(s[(i + 1)..end].Split('=')[0].Trim());
                    i = end + 1;
                }
                else if (string.CompareOrdinal(s, i, ":not(", 0, 5) == 0) { list = without; i += 5; }
                else if (s[i] == ')') { list = with; i++; }
                else
                {
                    var from = i;
                    if (s[i] == '.') i++;
                    while (i < s.Length && s[i] is not ('[' or ':' or ')' or '.')) i++;
                    if (i == from) { i++; continue; }
                    if (s[from] == '.') list.Add(s[from..i]);
                    else if (list == with) tag = s[from..i].Trim();
                }
            }
            if (tag == null && with.Count == 0) continue;
            d.Selectors.Add((tag, with, without));
            if (tag != null) Put(_byTag, tag, d); else Put(_byAttribute, with[0], d);
        }
    }

    private void ReadAngularProps(Symbol type, Dictionary<string, Prop> props, int depth = 0)
    {
        if (_directives.TryGetValue(type, out var d)) foreach (var (name, p) in d.Props) props.TryAdd(name, p);
        else if (type.Code.Rules.Family == "javascript")
        {
            // A base class without a decorator of its own.
            _directives[type] = d = new Directive(type);
            ReadInputs(type.Code, d);
            foreach (var (name, p) in d.Props) props.TryAdd(name, p);
        }
        if (depth < 8) foreach (var b in type.Bases) foreach (var o in b.Of) if (o != type) ReadAngularProps(o, props, depth + 1);
    }

    internal Directive? PipeNamed(CodeFile f, string name) => _pipes.TryGetValue(name, out var all) ? Nearest(all, f) : null;

    private static Directive Nearest(List<Directive> all, CodeFile f) => all.Count == 1 ? all[0] : all.OrderByDescending(d => Shared(d.Type.Code.Path, f.Path)).First();

    /// <summary>The components and directives of the project that an element of a template gets.</summary>
    internal List<Directive> DirectivesOn(CodeFile f, Tag tag)
    {
        var found = new List<Directive>();
        if (tag.At < 0) return found;
        var t = f.T;
        var name = t[tag.At].Text;
        for (var k = tag.At + 1; k + 1 < tag.End && t[k].Text is "-" or ":" && t[k + 1].Adjacent; k += 2) name += t[k].Text + t[k + 1].Text;
        var has = tag.Attributes.Select(a => a.Name.StartsWith("on:", StringComparison.Ordinal) ? a.Name[3..] : a.Name).ToHashSet(StringComparer.Ordinal);
        Take(_byTag.GetValueOrDefault(name));
        foreach (var a in has) Take(_byAttribute.GetValueOrDefault(a));
        return found;

        void Take(List<Directive>? all)
        {
            if (all == null) return;
            foreach (var same in all.Where(d => d.Selectors.Any(s => (s.Tag == null || s.Tag == name) && s.With.All(w => w[0] == '.' || has.Contains(w)) && !s.Without.Any(has.Contains))).Distinct().GroupBy(d => string.Join(",", d.Selectors.Select(s => s.Tag + "[" + string.Join("][", s.With)))))
                if (Nearest(same.ToList(), f) is var d && !found.Contains(d)) found.Add(d);
        }
    }

    private void LinkAngular(CodeFile f)
    {
        var t = f.T;
        foreach (var tag in f.Tags)
            foreach (var d in DirectivesOn(f, tag))
            {
                var line = t[tag.At].Line;
                if (d.Selectors.FirstOrDefault(s => s.With.Count > 0 && s.With[0][0] != '.' && tag.Attributes.Any(a => a.Name == s.With[0])) is { With: { } by }) line = t[tag.Attributes.First(a => a.Name == by[0]).At].Line;
                Link(f, line, d.Type, true, d.Selectors.Any(s => s.Tag != null) ? "named by its tag" : "its selector fits");
                Give(f, f.UnitAt[Math.Min(line, f.UnitAt.Length - 1)], d.Type, tag.Attributes.Select(a => (a.Name, t[a.At].Line, a.At)).ToList(), tag.Spread, false, line, true);
            }
    }
}
