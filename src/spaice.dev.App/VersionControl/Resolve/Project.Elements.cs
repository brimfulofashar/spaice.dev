using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>A tag in code: &lt;OrderCard total={5}&gt;. Positions are tokens.</summary>
internal sealed class Tag
{
    /// <summary>The '&lt;', the name (or -1 in &lt;&gt;) and the '&gt;'.</summary>
    public int Start, At = -1, End;
    public bool Closing, Alone, Spread;
    public readonly List<(int At, string Name, int From, int To)> Attributes = new();
}

/// <summary>
/// Components and what they are given. A component is a function, a class or a value of a component type; its props are the
/// members of the type it declares for them, or the names it takes out of them when it declares none.
/// </summary>
internal sealed partial class Project
{
    internal readonly List<Lacking> Lacks = new();

    /// <summary>Finds the tags in JSX, and marks their attributes: those name no variable.</summary>
    /// <param name="first">The first token that can be part of one.</param>
    private static void FindTags(CodeFile f, int first = 0)
    {
        if (!f.Rules.Functions.Contains("function") || f.Rules.Family != "javascript" || f.Page == null && (f.Path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith("ts", StringComparison.OrdinalIgnoreCase) && f.Path[^4] == '.')) return;
        var t = f.T;
        for (var i = first; i + 2 < t.Length; i++)
        {
            if (!t[i].Is("<") || t[i].Kind != TokKind.Punct) continue;
            var k = i + 1;
            var tag = new Tag { Start = i };
            if (t[k].Is("/")) { tag.Closing = true; k++; }
            if (t[k].Is(">") && t[k].Adjacent && (tag.Closing || !t[i].Adjacent || i == 0 || t[i - 1].Kind != TokKind.Word || t[i - 1].Reserved)) { tag.End = k; f.Tags.Add(tag); i = k; continue; } // <>, </>
            if (k >= t.Length || t[k].Kind != TokKind.Word || !t[k].Adjacent) continue;
            // Array<Order>, size<Limit: not a tag
            if (!tag.Closing && i > 0 && t[i].Adjacent && (t[i - 1].Kind is TokKind.Word or TokKind.Number && !t[i - 1].Reserved || t[i - 1].Text is ")" or "]")) continue;
            tag.At = k++;
            while (k + 1 < t.Length && t[k].Text is "." or ":" or "-" && t[k + 1].Kind == TokKind.Word) k += 2;
            var fine = true;
            while (k < t.Length && fine)
            {
                if (t[k].Is(">")) break;
                if (t[k].Is("/") && k + 1 < t.Length && t[k + 1].Is(">")) { tag.Alone = true; k++; break; }
                if (t[k].Is("{") && t[k].Match > k) { tag.Spread = true; k = t[k].Match + 1; continue; }
                if (t[k].Kind != TokKind.Word || t[k].Is("extends")) { fine = false; break; }
                var at = k;
                var name = t[k++].Text;
                while (k + 1 < t.Length && t[k].Text is "-" or ":" && t[k + 1].Kind == TokKind.Word) { name += t[k].Text + t[k + 1].Text; k += 2; }
                var from = k;
                if (k + 1 < t.Length && t[k].Is("="))
                {
                    from = ++k;
                    if (t[k].Kind == TokKind.String) { k++; while (k < t.Length && t[k].Hole && t[k].Match > k) k = t[k].Match + 1; }
                    else if (t[k].Is("{") && t[k].Match > k) k = t[k].Match + 1;
                    else { fine = false; break; }
                }
                tag.Attributes.Add((at, name, from, k));
            }
            if (!fine || k >= t.Length) continue;
            // <T>(x: T) => x
            if (!tag.Closing && !tag.Alone && tag.Attributes.Count == 0 && k + 1 < t.Length && t[k + 1].Is("(") && t[k + 1].Adjacent && t[k + 1].Match > 0 && t[k + 1].Match + 1 < t.Length && t[t[k + 1].Match + 1].Text is "=>" or ":") continue;
            tag.End = k;
            f.Tags.Add(tag);
            foreach (var (at, name, _, _) in tag.Attributes) { f.Keys.Add(at); for (var x = at + 1; x < k && t[x].Text is "-" or ":" && t[x + 1].Kind == TokKind.Word; x += 2) f.Keys.Add(x + 1); }
            if (char.IsLower(t[tag.At].Text[0]) && !t[tag.At + 1].Is(".")) f.Keys.Add(tag.At);
        }

        List<(int Start, int End)>? parents = null;

        // Where each element ends, and the text in it, which is no code.
        var open = new Stack<Tag>();
        string NameOf(Tag x) => x.At < 0 ? "" : t[x.At].Text;
        for (var n = 0; n < f.Tags.Count; n++)
        {
            var tag = f.Tags[n];
            if (tag.Alone) f.Elements[tag.Start] = tag.End + 1;
            else if (!tag.Closing) open.Push(tag);
            else if (open.Any(o => NameOf(o) == NameOf(tag)))
            {
                while (NameOf(open.Peek()) != NameOf(tag)) open.Pop();
                f.Elements[open.Pop().Start] = tag.End + 1;
            }
        }
        for (var n = 0; n < f.Tags.Count; n++)
        {
            var tag = f.Tags[n];
            if (!tag.Closing && !tag.Alone && !f.Elements.ContainsKey(tag.Start)) continue;
            // Text goes up to the next tag or '{', and is there only inside an element.
            var stop = f.Tags.Count > n + 1 ? f.Tags[n + 1].Start : t.Length;
            var inside = !tag.Closing && !tag.Alone;
            if (!inside)
            {
                var after = tag.End + 1;
                inside = f.Elements.Any() && Within(after);
            }
            if (!inside) continue;
            for (var k = tag.End + 1; k < stop; k++)
            {
                if (t[k].Is("{") && t[k].Match > k) { k = t[k].Match; continue; }
                if (t[k].Kind == TokKind.Close) break;
                if (t[k].Kind == TokKind.Word) f.Keys.Add(k);
            }
        }

        bool Within(int at)
        {
            // Closest element around it, with no code in between.
            if (at >= t.Length || t[at].Kind == TokKind.Close) return false;
            if (parents == null)
            {
                parents = new List<(int, int)>();
                foreach (var (s, e) in f.Elements) parents.Add((s, e));
                parents.Sort();
            }
            (int Start, int End)? best = null;
            foreach (var p in parents) { if (p.Start > at) break; if (at < p.End) best = p; }
            if (best is not { } around) return false;
            // {list.map(x => <a/> ?? other)}: a bracket opened inside the element holds it.
            for (var k = at - 1; k > around.Start; k--)
            {
                if (t[k].Kind == TokKind.Close && t[k].Match >= 0) { k = t[k].Match; continue; }
                if (t[k].Kind == TokKind.Open) return false;
            }
            return true;
        }
    }

    // ---- what a component takes --------------------------------------------------------------------------------------

    /// <param name="Needed">It has to be given.</param>
    internal readonly record struct Prop(Symbol Symbol, bool Needed);

    private readonly Dictionary<Symbol, Dictionary<string, Prop>> _propsOf = new();
    private static readonly HashSet<string> ComponentTypes = new(StringComparer.Ordinal) { "FC", "FunctionComponent", "VFC", "SFC", "StatelessComponent", "ComponentType", "ComponentClass", "NextPage", "ForwardRefExoticComponent", "MemoExoticComponent" };
    private static readonly HashSet<string> Wraps = new(StringComparer.Ordinal) { "forwardRef", "memo", "observer", "React", "withRouter", "lazy", "styled" };

    internal Dictionary<string, Prop> PropsOf(Symbol component)
    {
        if (_propsOf.TryGetValue(component, out var known)) return known;
        var props = new Dictionary<string, Prop>(StringComparer.Ordinal);
        _propsOf[component] = props;
        ReadProps(component, props);
        return props;
    }

    private void ReadProps(Symbol c, Dictionary<string, Prop> props)
    {
        var f = c.Code;
        var t = f.T;
        if (f.Page is { IsVue: true } && c.IsFile) { ReadVueProps(c, props); return; }
        if (c.Role == Role.Type && _directives.ContainsKey(c)) { ReadAngularProps(c, props); return; }
        if (c.Role == Role.Type)
        {
            // class Card extends React.Component<Props>
            foreach (var b in c.Bases) if (b.Of.Length == 0 && b.Name is { } n && n[(n.LastIndexOf('.') + 1)..] is "Component" or "PureComponent" && b.Args.Length > 0) AddMembers(b.Args[0], props, true);
            if (props.Count == 0) foreach (var u in c.Unit.SelfAndDescendants()) UsedProps(c, u, new[] { "this", ".", "props" }, props);
            return;
        }
        if (c.Declared is { Of.Length: 0, Name: { } type, Args.Length: > 0 } && ComponentTypes.Contains(type[(type.LastIndexOf('.') + 1)..])) AddMembers(c.Declared.Args[0], props, true);
        if (props.Count > 0) return;
        if (c.Parameters is { Count: > 0 } ps) { FromParameter(c, ps[0], props); return; }
        if (!f.Ranges.TryGetValue(c.Unit, out var ranges) || c.NameAt < 0 && c.StandsAt < 0) return;
        // const Card = memo(forwardRef<HTMLElement, Props>(({ total }, ref) => …)), export default memo(Card)
        var i = (c.NameAt >= 0 ? c.NameAt : c.StandsAt) + 1;
        var end = ranges[^1].End;
        while (i < end && !t[i].Is("=")) i = t[i].Match > i ? t[i].Match + 1 : i + 1;
        var typed = false;
        for (i++; i < end; i++)
        {
            if (t[i].Kind == TokKind.Word && Wraps.Contains(t[i].Text) || t[i].Is(".")) continue;
            if (t[i].Is("<") && AngleEnd(t, i, end) is > 0 and var close)
            {
                var given = SplitCommas(t, i + 1, close);
                var last = given.Count > 0 ? given[^1] : default;
                var k = last.Start;
                if (given.Count > 0 && ReadType(new Scope(this, f, c.Unit), t, ref k, last.End, true) is { } of) AddMembers(of, props, !Vague(t, last.Start, last.End));
                if (props.Count == 0 && given.Count > 0 && t[last.Start].Is("{")) AddLiteral(c, last.Start, props, null);
                if (props.Count > 0) return;
                i = close;
                // forwardRef<HTMLElement, InputProps>: they are a library's
                if (given.Count > 1 && !t[i + 1].Is("(")) return;
                typed |= given.Count > 1 && !t[last.Start].Is("{") && !(given[^1].End - given[^1].Start > 1 && Enumerable.Range(last.Start, last.End - last.Start).Any(x => t[x].Is("extends") || t[x].Is("=")));
                continue;
            }
            if (t[i].Is("(") && t[i].Match > i)
            {
                // The function itself, or a call with it in it.
                if (t[i].Match + 1 < end && (t[t[i].Match + 1].Text is "=>" or ":")) { TakeParameters(i); return; }
                continue;
            }
            if (t[i].Is("async")) continue;
            if (t[i].Is("function")) { while (i < end && !t[i].Is("(")) i++; if (i < end && t[i].Match > i) TakeParameters(i); return; }
            if (t[i].Name && Lookup(f, c.Unit, null, t[i].Text, false) is { Outside: false, Symbols: [var inner, ..] } && inner != c) { foreach (var (name, p) in PropsOf(inner)) props.TryAdd(name, p); return; }
            return;
        }

        void TakeParameters(int open)
        {
            var list = ReadParameters(f, t, open + 1, t[open].Match);
            if (list.Count == 0) return;
            var p = list[0];
            if (typed && p.TypeEnd <= p.TypeStart) return;
            if (p.TypeEnd > p.TypeStart) { var k = p.TypeStart; p.Declared = ReadType(new Scope(this, f, c.Unit), t, ref k, p.TypeEnd, true); }
            FromParameter(c, p, props);
        }
    }

    private void FromParameter(Symbol c, Parameter p, Dictionary<string, Prop> props)
    {
        var t = c.Code.T;
        if (p.TypeEnd > p.TypeStart)
        {
            for (var k = p.TypeStart; k < p.TypeEnd; k = t[k].Match > k ? t[k].Match + 1 : k + 1) if (t[k].Is("{") && t[k].Match > k && !_literals.ContainsKey((c.Code, k))) AddLiteral(c, k, props, p);
            AddMembers(p.Declared, props, !Vague(t, p.TypeStart, p.TypeEnd));
        }
        if (props.Count > 0 || p.TypeEnd > p.TypeStart) return; // a library's type
        if (p.PatternEnd > p.PatternStart && t[p.PatternStart].Is("{"))
        {
            foreach (var (a, b) in SplitCommas(t, p.PatternStart + 1, p.PatternEnd - 1))
                if (a < b && t[a].Kind == TokKind.Word) props.TryAdd(t[a].Text, new Prop(PropAt(c, a), false));
        }
        else if (p.Name != null) UsedProps(c, c.Unit, new[] { p.Name }, props);
    }

    /// <summary>props.total, const { total } = props: what an untyped component is seen to use.</summary>
    private void UsedProps(Symbol c, ParsedUnit unit, string[] path, Dictionary<string, Prop> props)
    {
        if (!c.Code.Ranges.TryGetValue(unit, out var ranges)) return;
        var t = c.Code.T;
        foreach (var (start, end) in ranges)
            for (var i = start; i + path.Length < end; i++)
            {
                if (t[i].Text != path[0] || i > 0 && t[i - 1].Is(".") || Enumerable.Range(1, path.Length - 1).Any(k => t[i + k].Text != path[k])) continue;
                var after = i + path.Length;
                if (after + 1 < end && t[after].Text is "." or "?." && t[after + 1].Kind == TokKind.Word) props.TryAdd(t[after + 1].Text, new Prop(PropAt(c, after + 1), false));
                else if (i > 1 && t[i - 1].Is("=") && t[i - 2].Is("}") && t[i - 2].Match >= 0)
                    foreach (var (a, b) in SplitCommas(t, t[i - 2].Match + 1, i - 2))
                        if (a < b && t[a].Kind == TokKind.Word) props.TryAdd(t[a].Text, new Prop(PropAt(c, a), false));
            }
    }

    private readonly Dictionary<(Symbol, string), Symbol> _propAt = new();

    /// <summary>A prop without a declaration of its own.</summary>
    private Symbol PropAt(Symbol c, int at)
    {
        var name = c.Code.T[at].Text;
        if (_propAt.TryGetValue((c, name), out var known)) return known;
        var line = c.Code.T[at].Line;
        var s = new Symbol { Name = name, Kind = "prop", Role = Role.Value, Unit = c.Code.UnitAt[Math.Min(line, c.Code.UnitAt.Length - 1)], Code = c.Code, Line = line, Owner = c };
        s.Units.Add(s.Unit);
        Symbols.Add(s);
        return _propAt[(c, name)] = s;
    }

    /// <summary>{ total: number; onPay?: () => void } written where the props are declared.</summary>
    private void AddLiteral(Symbol c, int open, Dictionary<string, Prop> props, Parameter? p)
    {
        var t = c.Code.T;
        var given = new HashSet<string>();
        if (p != null && p.PatternEnd > p.PatternStart)
            foreach (var (a, b) in SplitCommas(t, p.PatternStart + 1, p.PatternEnd - 1)) if (Enumerable.Range(a, b - a).Any(k => t[k].Is("="))) given.Add(t[a].Text);
        var start = true;
        for (var k = open + 1; k < t[open].Match; k = t[k].Match > k ? t[k].Match + 1 : k + 1)
        {
            if (start && t[k].Kind == TokKind.Word && !(t[k].Is("readonly") && t[k + 1].Kind == TokKind.Word))
            {
                if (t[k + 1].Text is ":" or "?" or "(" or "?:") props.TryAdd(t[k].Text, new Prop(PropAt(c, k), !t[k + 1].Text.StartsWith('?')));
                start = false;
            }
            else if (t[k].Kind == TokKind.End || t[k].Is(",")) start = true;
            else if (t[k + 1].NewLine && t[k + 1].Kind == TokKind.Word && !(t[k].Kind == TokKind.Punct && t[k].Text is "|" or "&" or "=>" or ":")) start = true;
        }
    }

    /// <summary>Partial&lt;Props&gt;, Omit&lt;Props, 'total'&gt;: which ones are needed is not known.</summary>
    private static bool Vague(Tok[] t, int from, int to)
    {
        for (var k = from; k < to; k = t[k].Match > k ? t[k].Match + 1 : k + 1) if (t[k].Text is "<" or "|" or "?") return true;
        return false;
    }

    private void AddMembers(Ty? type, Dictionary<string, Prop> props, bool certain, HashSet<Symbol>? seen = null)
    {
        if (type == null) return;
        seen ??= new HashSet<Symbol>();
        foreach (var s in type.Of)
        {
            if (!seen.Add(s) || seen.Count > 40) continue;
            var t = s.Code.T;
            foreach (var list in s.Members?.Values ?? Enumerable.Empty<List<Symbol>>())
            foreach (var m in list)
            {
                var at = m.StandsAt >= 0 ? m.StandsAt : m.NameAt;
                var needed = certain && at >= 0 && at + 1 < t.Length && t[at].Text == m.Name && t[at + 1].Is(":");
                props.TryAdd(m.Name, new Prop(m, needed));
            }
            var head = s.NameAt < 0 ? -1 : s.NameAt + 1;
            var plain = certain && head > 0 && s.TypeParameters == null;
            if (plain)
            {
                var stop = s.Code.Ranges.TryGetValue(s.Unit, out var at) ? at[^1].End : head;
                for (var k = head; k < stop; k = t[k].Match > k ? t[k].Match + 1 : k + 1)
                {
                    if (t[k].Is("{") && s.Kind == "interface") break;
                    if (t[k].Text is "<" or "|") { plain = false; break; }
                }
            }
            if (s.AliasOf != null) AddMembers(s.AliasOf, props, plain, seen);
            foreach (var b in s.Bases) AddMembers(b, props, plain, seen);
        }
    }

    // ---- where components are used -------------------------------------------------------------------------------------

    private void LinkTags(CodeFile f)
    {
        var t = f.T;
        foreach (var tag in f.Tags)
        {
            if (tag.At < 0) continue;
            if (tag.Closing && !t[tag.At + 1].Is(".") || !char.IsUpper(t[tag.At].Text[0]) && !t[tag.At + 1].Is(".")) continue;
            var unit = f.UnitAt[Math.Min(t[tag.At].Line, f.UnitAt.Length - 1)];
            if (f.Locals.TryGetValue(unit, out var locals) && locals.Contains(t[tag.At].Text)) continue;
            var self = SelfOf(f, unit);
            if ((tag.At > f.TemplateAt ? ComponentNamed(f, unit, t[tag.At].Text) : Lookup(f, unit, self, t[tag.At].Text, false)) is not { Outside: false } found) continue;
            var symbols = found.Symbols;
            var k = tag.At + 1;
            for (; t[k].Is(".") && k + 1 < t.Length; k += 2)
            {
                var name = t[k + 1].Text;
                symbols = symbols.Count > 0 ? symbols.SelectMany(s => FindMembers(Ty.Is(s), name)).Select(m => m.Symbol).Distinct().ToList()
                    : found.Value != null && InModule(found.Value, name, f) is { } inner ? inner.Symbols : new List<Symbol>();
                foreach (var s in symbols) if (s.Unit != unit) Uses.Add(new CodeLink { From = unit, FromFile = f.Path, To = s, Line = t[k + 1].Line, Sure = found.Sure, Why = "named by its tag" });
                if (symbols.Count > 0) f.Settled[k + 1] = true;
            }
            if (symbols.Count == 0 || tag.Closing) continue;
            Give(f, unit, symbols[0], tag.Attributes.Select(a => (a.Name, t[a.At].Line, a.At)).ToList(), tag.Spread, !tag.Alone, t[tag.At].Line, found.Sure);
        }
    }

    /// <summary>Links what a component is given to its props, and notes those it is not given.</summary>
    private void Give(CodeFile f, ParsedUnit unit, Symbol component, List<(string Name, int Line, int At)> given, bool open, bool children, int line, bool sure)
    {
        var props = PropsOf(component);
        if (props.Count == 0) return;
        foreach (var (name, at, token) in given)
        {
            if (!props.TryGetValue(name, out var p)) continue;
            if (token >= 0) f.Settled[token] = true;
            if (p.Symbol.Unit != unit) Uses.Add(new CodeLink { From = unit, FromFile = f.Path, To = p.Symbol, Line = at, Sure = sure, Why = "given to the component" });
        }
        if (open || !sure) return;
        foreach (var (name, p) in props)
            if (p.Needed && name is not ("key" or "ref") && !(children && name == "children") && !given.Any(g => g.Name == name))
                Lacks.Add(new Lacking(unit, f.Path, line, component, p.Symbol));
    }
}
