using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>
/// match, switch and when, and the patterns in them, as Python, Java, Dart, Rust and Kotlin write them: what a name in a
/// pattern stands for is written in the type it is held against. C#, Swift and Scala have a reader of their own.
/// </summary>
internal sealed partial class Walker
{
    /// <summary>A plain name in a pattern is bound there (Python, Rust) and is no constant.</summary>
    private bool Bare => _r.Patterns == "bare";

    /// <summary>The first token from k on, in no brackets, for which <paramref name="stop"/> holds, or end.</summary>
    private int Until(int k, int end, Func<Tok, bool> stop)
    {
        while (k < end && !stop(_t[k])) k = _t[k].Match > k ? _t[k].Match + 1 : k + 1;
        return Math.Min(k, end);
    }

    /// <summary>One pattern and what is joined to it: Paid(order: Order(total: > 3)) || Sent(). Returns where it ends.</summary>
    /// <param name="binds">A plain name is given its part: final (order, ticket) = ….</param>
    private int ReadPattern(int k, int end, Ty? of, bool binds, out Ty? only)
    {
        only = null;
        var start = k;
        while (k < end)
        {
            var from = k;
            k = OneCase(k, end, of, binds, out var one);
            only = from == start ? one : Ty.Merge(only, one);
            if (k <= from) k = from + 1;
            if (k >= end || !(_t[k].Text is "|" or "||" or "&&" && _t[k].Kind == TokKind.Punct)) break;
            k++;
        }
        if (At(k, end, "as") && k + 1 < end && _t[k + 1].Name) { Bind(k + 1, only ?? of); k += 2; } // case Order() as paid
        return k;
    }

    private void Bind(int at, Ty? held)
    {
        Set(_t[at].Text, held?.Instance, held is { Soft: false });
        Settle(_t, at);
    }

    private int OneCase(int k, int end, Ty? of, bool binds, out Ty? only)
    {
        only = null;
        while (k < end && (_t[k].Kind == TokKind.Punct && _t[k].Text is "&" or "&&" or "*" or "**" or ".." or "..." or "-" || _t[k].Text is "ref" or "mut" or "box" && _t[k].Kind == TokKind.Word && Bare))
        {
            if (_t[k].Text is "*" or "**" or ".." or "...") of = of?.Vague;
            k++;
        }
        if (k >= end) return end;
        var t = _t[k];
        if (t.Kind is TokKind.String or TokKind.Number) return Math.Max(k + 1, Primary(k, end, out _, null));
        if (t.Kind == TokKind.Punct && t.Text is ">" or "<" or ">=" or "<=" or "==" or "!=") return Math.Max(k + 1, Expression(k + 1, Until(k + 1, end, x => x.Text is "||" or "&&"), out _));
        if (t.Is("(") && Close(k, end) is > 0 and var round)
        {
            Parts(k, round, of, null, binds);
            return round + 1;
        }
        if (t.Is("[") && Close(k, end) is > 0 and var square)
        {
            foreach (var (a, b) in Project.SplitCommas(_t, k + 1, square)) ReadPattern(a, b, _t[a].Text is "*" or ".." or "..." ? of : of?.Each, binds, out _);
            return square + 1;
        }
        if (t.Is("{") && Close(k, end) is > 0 and var curly)
        {
            // {"kind": kind, **rest}
            foreach (var (a, b) in Project.SplitCommas(_t, k + 1, curly))
            {
                var colon = Until(a, b, x => x.Is(":"));
                ReadPattern(colon < b ? colon + 1 : a, b, colon < b ? of?.Element : of, binds, out _);
            }
            return curly + 1;
        }
        if (t.Kind != TokKind.Word) return k + 1;
        if (t.Is("_") || Literals.Contains(t.Text) || t.Is("default")) return k + 1;
        if (!Bare && t.Text is "final" or "var" && k + 1 < end)
        {
            // final found, final Order found, var (a, b)
            if (_t[k + 1].Kind == TokKind.Open) return OneCase(k + 1, end, of, true, out only);
            if (!(k + 2 < end && _t[k + 2].Name) && !At(k + 2, end, "<") && !At(k + 2, end, "(")) { if (_t[k + 1].Name) Bind(k + 1, of); return k + 2; }
            k++;
            t = _t[k];
        }
        var last = k;
        while (last + 2 < end && _r.Member.Contains(_t[last + 1].Text) && _t[last + 2].Kind == TokKind.Word) last += 2;
        var past = last + 1;
        if (At(past, end, "<") && Project.AngleEnd(_t, past, end) is > 0 and var angle) past = angle + 1;
        var made = past < end && (_t[past].Is("(") || Bare && _t[past].Is("{")) && Close(past, end) is > 0;
        if (Bare && last == k && !made && !char.IsUpper(t.Text[0]))
        {
            // total, total @ 1..=9
            if (At(k + 1, end, "@")) { var next = ReadPattern(k + 2, end, of, binds, out var kind); Bind(k, kind ?? of); return next; }
            Bind(k, of);
            return k + 1;
        }
        if (!Bare && !made)
        {
            // Order found; or a constant
            var at = k;
            while (past < end && (_t[past].Is("?") || _t[past].Is("[") && _t[past].Match == past + 1)) past = _t[past].Match > past ? _t[past].Match + 1 : past + 1;
            if (past < end && _t[past].Name && !_t[past].NewLine && _t[past].Text is not "when")
            {
                only = Project.ReadType(this, _t, ref at, past)?.Instance;
                Test(only);
                if (!_t[past].Is("_")) Bind(past, only);
                return past + 1;
            }
            if (binds && last == k && !char.IsUpper(t.Text[0])) { Bind(k, of); return k + 1; }
        }
        if (made)
        {
            var close = _t[past].Match;
            Symbol? variant = null;
            if (Bare && CommonNames.Holds(_t[last].Text) && Project.Lookup(File, Unit, Self, _t[last].Text, false) is not { Symbols.Count: > 0 })
            {
                // Some(order), Err(why)
                var held = _t[last].Is("Err") ? of is { Args.Length: > 1 } ? of.Args[1] : null : of is { Of.Length: > 0 } or { IsTuple: true } ? of : of?.Element; // all.get("a") is read as what it finds
                foreach (var (a, b) in Project.SplitCommas(_t, past + 1, close)) ReadPattern(a, b, held?.Instance, binds, out _);
                return close + 1;
            }
            var from = k;
            if (Bare && last > k && (_t[k].Is("Self") && last == k + 2 ? Self is { } own ? Ty.Is(own) : null : Project.ReadType(this, _t, ref from, last - 1)) is { Of.Length: > 0 } owner && Find(owner, _t[last].Text) is [(var made1, _), ..])
            {
                // Step::Paid(bill), Self::Sent { to, .. }
                Use(made1, _t[last].Line, true, "matched on a value of its type", last);
                if (made1.Role != Role.Type) variant = made1; else only = Ty.Is(made1);
            }
            else only = Project.ReadType(this, _t, ref from, past)?.Instance;
            only = only?.Instance;
            if (variant == null && of != null && only is { Of.Length: 0, Args.Length: 0 }) only = of; // MapEntry(:key, :value)
            if (variant == null && of is { Args.Length: > 0 } && only is { Of.Length: > 0, Args.Length: 0 } && of.Of.SequenceEqual(only.Of)) only = of;
            if (variant != null) only = of;
            Test(only);
            Parts(past, close, variant == null ? only : null, variant, binds);
            k = close + 1;
            if (!Bare && k < end && _t[k].Name && !_t[k].NewLine && !_t[k].Is("when")) Bind(k++, only);
            return k;
        }
        // A constant, a value of an enum: of the type it is held against where it is written without it.
        if (last == k && of is { Of.Length: > 0 } && Find(of, t.Text) is { Count: > 0 } named) { foreach (var (s, _) in named) Use(s, t.Line, !of.Soft, "matched on a value of its type", k); return k + 1; }
        Name(k, last + 1, out _);
        return last + 1;

        void Test(Ty? type) { if (_emit && type is { Of.Length: > 0 }) _tested.Add(type); }
    }

    /// <summary>What is between the brackets after a type: parts by place, by name (order: …, order=…), or named after themselves (:order, { order, .. }).</summary>
    private void Parts(int open, int close, Ty? of, Symbol? variant, bool binds)
    {
        var parts = Project.SplitCommas(_t, open + 1, close);
        var placed = PartsOf(of, parts.Count) ?? (variant != null || of is { Of.Length: > 0 } ? Fields(variant, of, parts.Count) : null);
        for (var n = 0; n < parts.Count; n++)
        {
            var (a, b) = parts[n];
            if (a >= b) continue;
            if (Bare && _t[a].Text is ".." or "*") { if (_t[a].Is("*")) ReadPattern(a, b, null, binds, out _); continue; }
            var byName = _t[open].Is("{");
            while (byName && a < b && _t[a].Text is "ref" or "mut" or "&") a++;
            if (_t[a].Is(":") && !Bare)
            {
                // :final order, :var order?
                var name = b - 1;
                while (name > a && _t[name].Kind != TokKind.Word) name--;
                Bind(name, Part(name));
                continue;
            }
            if (a + 1 < b && _t[a].Kind == TokKind.Word && (_t[a + 1].Is("=") || _t[a + 1].Is(":") && (byName || !Bare))) { ReadPattern(a + 2, b, Part(a), binds, out _); continue; }
            if (byName && _t[a].Name) { Bind(a, Part(a)); continue; }
            ReadPattern(a, b, placed != null && n < placed.Length ? placed[n]?.Instance : parts.Count == 1 && of is not { Of.Length: > 0 } && variant == null ? of : null, binds, out _);
        }

        Ty? Part(int at)
        {
            var hits = variant?.Members != null && variant.Members.TryGetValue(_t[at].Text, out var own) ? own.Select(s => (Symbol: s, Via: (Ty?)null)).ToList() : of is { Of.Length: > 0 } ? Find(of, _t[at].Text) : [];
            foreach (var (s, _) in hits) Use(s, _t[at].Line, of is not { Soft: true }, "matched on a value of its type", at);
            if (hits.Count > 0) return TypeOf(hits[0].Symbol, hits[0].Via)?.Instance;
            if (variant?.Parameters?.Find(p => p.Name == _t[at].Text) is { } field) { Settle(_t, at); return field.Declared?.Instance; }
            if (of != null && PartOf(of, _t[at].Text, out var part)) { Settle(_t, at); return part; }
            if (IsOutside(of)) Settle(_t, at);
            return null;
        }
    }

    /// <summary>What a type without a constructor of its own holds, in the order it is written.</summary>
    private Ty?[]? Fields(Symbol? variant, Ty? of, int count)
    {
        var s = variant ?? of?.Of[0];
        if (s == null) return null;
        if (variant?.Parameters is { } takes) return takes.Select(p => Project.Substitute(p.Declared, variant.Owner, of)?.Instance).ToArray();
        var fields = s.Members?.Values.SelectMany(m => m).Where(m => m.Role == Role.Value && m.Declared != null && m.Code == s.Code).OrderBy(m => m.Line).ThenBy(m => m.NameAt).ToList();
        return fields is { Count: > 0 } && fields.Count >= count ? fields.Select(f => Project.Substitute(f.Declared, s, of)?.Instance).ToArray() : null;
    }

    /// <summary>match order { … }, switch (order) { … }, when (order) { … } from the word to the closing bracket; gives what its branches give.</summary>
    private int Branches(int i, int end, out Ty? type)
    {
        type = Ty.Outside;
        Ty? on = null;
        string? subject = null;
        var j = i + 1;
        if (At(j, end, "(") && !Bare)
        {
            if (Close(j, end) is not (> 0 and var shut)) return i + 1;
            var k = j + 1;
            if (_r.Declare.Contains(_t[k].Text) && At(k + 2, shut, "=")) { k = Expression(k + 3, shut, out on); Set(_t[j + 2].Text, on?.Instance); subject = _t[j + 2].Text; }
            else { subject = k + 1 == shut && _t[k].Name ? _t[k].Text : null; k = Expression(k, shut, out on); }
            if (k < shut) Block(k, shut);
            j = shut + 1;
        }
        else if (!At(j, end, "{"))
        {
            var body = Until(j, end, x => x.Is("{"));
            while (body < end && !(_t[body].Match is > 0 and var past && Arrow(body + 1, past))) body = Until(_t[body].Match + 1, end, x => x.Is("{")); // match Order { total } { … }
            if (body >= end) return i + 1;
            subject = j + 1 == body && _t[j].Name ? _t[j].Text : null;
            var k = Expression(j, body, out on);
            if (k < body) Block(k, body);
            j = body;
        }
        if (!At(j, end, "{") || Close(j, end) is not (> 0 and var close)) return j;
        Ty? made = null;
        var any = false;
        for (var k = j + 1; k < close;)
        {
            if (_t[k].Kind == TokKind.End || _t[k].Is(",")) { k++; continue; }
            var from = k;
            var saved = Save();
            k = Branch(k, close, on, subject, ref made, ref any);
            Restore(saved);
            if (k <= from) k = from + 1;
        }
        if (any) type = made?.Vague;
        return close + 1;

        bool Arrow(int a, int b) => a == b || Until(a, b, x => x.Is("=>")) < b;
    }

    /// <summary>Does a match, switch or when of the language start there, and not something called that?</summary>
    private bool Branching(int i, int end)
        => _r.Patterns switch
        {
            "bare" => _t[i].Is("match") && _t[i].Reserved && !_r.AssignDeclares,
            "typed" => _t[i].Is("switch") && At(i + 1, end, "("),
            "tests" => _t[i].Is("when") && (At(i + 1, end, "(") || At(i + 1, end, "{")) && !(i > 0 && _r.Member.Contains(_t[i - 1].Text)),
            _ => false,
        };

    /// <summary>let Bill { order, .. } = bill, final (order, ticket) = both(), if let Some(order) = …: the value first, then the names in the pattern. -1 for a plain name.</summary>
    private int LoopPattern(int j, int stop)
    {
        if (_r.Patterns is null or "tests") return -1;
        var at = Until(j, stop, x => x.Kind is TokKind.Word or TokKind.Punct && _r.In.Contains(x.Text));
        if (at >= stop || !_r.In.Contains(_t[at].Text) || at == j) return -1;
        var names = Project.SplitCommas(_t, j, at);
        if (!Bare && !Enumerable.Range(j, at - j).Any(k => _t[k].Kind == TokKind.Open)) return -1; // for (final order in …)
        if (names.Count == 1 && at == j + 1) return -1;
        var next = Expression(at + 1, stop, out var from);
        var item = from?.Each?.Instance;
        if (names.Count == 1) { ReadPattern(j, at, item, true, out _); return next; }
        var parts = PartsOf(item, names.Count) ?? (item is { IsTuple: true } ? item.Args : null);
        for (var n = 0; n < names.Count; n++) ReadPattern(names[n].Start, names[n].End, parts != null ? n < parts.Length ? parts[n]?.Instance : null : n == names.Count - 1 ? item?.Element ?? item : null, true, out _);
        return next;
    }

    private int PatternDeclaration(int i, int end)
    {
        var k = i;
        while (k < end && (_t[k].Kind == TokKind.Word || _r.Member.Contains(_t[k].Text))) k++;
        if (At(k, end, "<") && !Bare && Project.AngleEnd(_t, k, end) is > 0 and var angle) k = angle + 1;
        if (k >= end || !(_t[k].Is("(") || _t[k].Is("{") && Bare || _t[k].Is("[") && k == i) || Close(k, end) is not (> 0 and var close)) return -1;
        if (_r.Patterns == "tests") return -1;
        var equals = Until(close + 1, end, x => !(x.Kind == TokKind.Punct && x.Is("|")) && !(Bare && (x.Kind is TokKind.Word or TokKind.Open || _r.Member.Contains(x.Text))));
        Ty? declared = null;
        if (Bare && At(close + 1, end, ":")) { var q = close + 2; declared = Project.ReadType(this, _t, ref q, end, true); equals = q; }
        if (equals >= end) return -1;
        if (_t[equals].Is("=") || _r.In.Contains(_t[equals].Text))
        {
            var next = Expression(equals + 1, end, out var value);
            if (!_t[equals].Is("=")) value = value?.Each;
            ReadPattern(i, equals, declared ?? value, true, out _);
            return next;
        }
        return -1;
    }

    /// <summary>One branch, from its pattern to the end of what it does.</summary>
    private int Branch(int k, int close, Ty? on, string? subject, ref Ty? made, ref bool any)
    {
        Ty? only = null;
        var said = _t[k].Text is "case" or "default" && _t[k].Kind == TokKind.Word;
        var kotlin = _r.Patterns == "tests";
        var stop = Until(said ? k + 1 : k, close, x => x.Text is "->" or "=>" || said && x.Is(":"));
        if (stop >= close) { Block(k, close); return close; }
        var p = said && !_t[k].Is("default") || !said ? said ? k + 1 : k : stop;
        if (kotlin)
        {
            // is Paid, is Sent, in all, State.Open, paid && total > 3
            foreach (var (a, b) in Project.SplitCommas(_t, p, stop))
            {
                var not = _t[a].Is("!");
                var at = not ? a + 1 : a;
                if (_t[at].Is("is")) { at++; only = Ty.Merge(only, Project.ReadType(this, _t, ref at, b)?.Instance); if (not) only = null; if (at < b) Block(at, b); }
                else if (_t[at].Text is "in" or "else") { if (at + 1 < b) Block(at + 1, b); }
                else if (at < b) { var n = Expression(at, b, out _); if (n < b) Block(n, b); only = null; }
            }
        }
        else
        {
            var guard = Until(p, stop, x => x.Kind == TokKind.Word && x.Text is "when" or "if");
            for (var n = 0; p < guard; n++)
            {
                p = Math.Max(p + 1, ReadPattern(p, guard, on, false, out var one));
                only = n == 0 ? one : Ty.Merge(only, one);
                if (At(p, guard, ",")) p++;
            }
            if (guard < stop) { if (subject != null && only is { Of.Length: > 0 }) Set(subject, only.Vague); Block(guard + 1, stop); }
        }
        if (subject != null && only is { Of.Length: > 0 }) Set(subject, only.Vague);
        k = stop + 1;
        if (_t[stop].Is(":"))
        {
            var next = k;
            while (next < close && !(_t[next].Text is "case" or "default" && _t[next].Kind == TokKind.Word && _t[next - 1].Kind is TokKind.End or TokKind.Close or TokKind.Punct)) next = _t[next].Match > next ? _t[next].Match + 1 : next + 1;
            Block(k, next);
            return next;
        }
        Ty? gives = null;
        if (At(k, close, "{") && _t[k].Match > k && _t[k].Match <= close)
        {
            _last = null;
            Block(k + 1, _t[k].Match);
            if (_r.ImplicitReturn || kotlin) gives = _last;
            k = _t[k].Match + 1;
        }
        else
        {
            var b = kotlin ? close : Until(k, close, x => x.Is(",") || x.Kind == TokKind.End);
            if (_t[k].Reserved && !Operand(k)) k = Math.Max(k + 1, Statement(k, b));
            else { _want = _result; k = Math.Max(k + 1, Expression(k, b, out gives)); _want = null; }
            if (!kotlin && k < b) { Block(k, b); k = b; }
        }
        made = any ? Ty.Merge(made, gives) : gives;
        any = true;
        return k;
    }

    /// <summary>Python: first, *rest = orders, and n, (order, ticket) = pair. Returns where it ends, or -1.</summary>
    private int Unpack(int i, int end)
    {
        var equals = Until(i, end, x => x.Is("=") || x.Kind == TokKind.End || x.Kind == TokKind.Punct && x.Text is not ("," or "*"));
        if (!At(equals, end, "=")) return -1;
        var names = Project.SplitCommas(_t, i, equals);
        var next = Expression(equals + 1, end, out var value);
        var parts = PartsOf(value, names.Count);
        for (var n = 0; n < names.Count; n++)
        {
            var rest = _t[names[n].Start].Is("*");
            ReadPattern(names[n].Start + (rest ? 1 : 0), names[n].End, rest ? value is { IsTuple: true } ? null : value : parts != null ? parts[n]?.Instance : value is { IsTuple: true } ? n < value.Args.Length ? value.Args[n]?.Instance : null : value?.Element?.Vague, true, out _);
        }
        return next;
    }

    /// <summary>Python: match order: and its case lines. Returns where to go on, or -1 when the word is a name.</summary>
    private int MatchStatement(int i, int end)
    {
        while (_switches.Count > 0 && _switches.Peek().End < i) _switches.Pop();
        var stop = Until(i + 1, end, x => x.Is(":") || x.Kind == TokKind.End);
        if (stop >= end || !_t[stop].Is(":") || stop == i + 1) return -1;
        if (_t[i].Is("match"))
        {
            var open = stop + 1;
            while (open < end && _t[open].Kind == TokKind.End) open++;
            if (!At(open, end, "{") || !At(open + 1, end, "case") || _t[open].Match < 0) return -1;
            var k = Expression(i + 1, stop, out var on);
            if (At(k, stop, ",")) { var all = new List<Ty?> { on }; while (At(k, stop, ",")) { k = Math.Max(k + 1, Expression(k + 1, stop, out var more)); all.Add(more); } on = Ty.Tuple(all.ToArray(), null); }
            _switches.Push((_t[open].Match, on?.Instance));
            return open + 1;
        }
        if (_switches.Count == 0) return -1;
        var of = _switches.Peek().Of;
        var guard = Until(i + 1, stop, x => x.Is("if") && x.Reserved);
        if (Until(i + 1, guard, x => x.Is(",")) < guard)
        {
            var parts = Project.SplitCommas(_t, i + 1, guard);
            var types = PartsOf(of, parts.Count);
            for (var n = 0; n < parts.Count; n++) ReadPattern(parts[n].Start, parts[n].End, types != null ? types[n] : of?.Each, true, out _);
        }
        else ReadPattern(i + 1, guard, of, true, out _);
        if (guard < stop) Expression(guard + 1, stop, out _);
        return stop + 1;
    }
}
