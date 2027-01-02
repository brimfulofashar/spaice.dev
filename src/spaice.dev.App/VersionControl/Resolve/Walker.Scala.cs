using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>Calls without a dot (orders map total) and the patterns of a match.</summary>
internal sealed partial class Walker
{
    /// <summary>Types whose members were made plain names by an import inside the code: import settings._</summary>
    private readonly List<Ty> _opened = new();

    /// <summary>Set while something outside this unit is read for what it says about names: its own unit reports what it uses.</summary>
    private bool _quiet;

    public override List<Symbol>? Imported(string name)
    {
        for (var k = _opened.Count - 1; k >= 0; k--) if (Find(_opened[k], name) is { Count: > 0 } hits) return hits.Select(h => h.Symbol).ToList();
        return null;
    }

    /// <summary>Imports written in the types around this unit.</summary>
    private void OuterImports()
    {
        foreach (var (start, end) in File.ImportSpans)
        {
            var home = File.UnitAt[Math.Min(_t[start].Line, File.UnitAt.Length - 1)];
            if (home == Unit || home == File.Parsed.Root) continue;
            for (var p = Unit.Parent; p != null; p = p.Parent)
                if (p == home) { _quiet = true; OpenValue(start, end); _quiet = false; break; }
        }
    }

    /// <summary>import settings._ or import settings.{ a, b } where settings is a value and not a package: its members become plain names.</summary>
    private void OpenValue(int i, int end)
    {
        if (_t[i + 1].Kind != TokKind.Word || i + 2 >= end) return;
        var stop = end - 1;
        while (stop > i + 1 && _t[stop].Kind == TokKind.Close && _t[stop].Match > i) stop = _t[stop].Match;
        if (stop < i + 3 || !_t[stop - 1].Is(".")) return;
        var first = _t[i + 1].Text;
        if (!_vars.ContainsKey(first) && !(Project.Lookup(File, Unit, Self, first, false) is { Symbols.Count: > 0 } found && found.Symbols.All(s => s.Role != Role.Type))) return;
        Expression(i + 1, stop - 1, out var holds);
        if (holds is not { Of.Length: > 0 }) return;
        _opened.Add(holds.Instance);
        for (var k = stop; k < end; k++) // the names taken out of it
            if (_t[k].Name && !(k > stop && _t[k - 1].Is("=>"))) foreach (var (s, _) in Find(holds, _t[k].Text)) Use(s, _t[k].Line, !holds.Soft, "imported", k);
    }

    /// <summary>orders filter { _.paid }, total to other: a method called on what stands before it. Returns where the call ends, or -1.</summary>
    private int InfixCall(int i, int end, Ty? on, out Ty? type)
    {
        type = null;
        var t = _t[i];
        if (t.Kind != TokKind.Word || t.Reserved || t.NewLine || i + 1 >= end || _t[i + 1].NewLine && !_t[i + 1].Is("{") || !Operand(i + 1) || _t[i + 1].Adjacent && _t[i + 1].Kind == TokKind.Open) return -1;
        var sure = true;
        List<(Symbol Symbol, Ty? Via)> hits = new();
        if (on is { Of.Length: > 0 }) { hits = Find(on, t.Text); sure = !on.Soft; }
        if (hits.Count == 0 && on != null && Project.Extensions(File, t.Text, on) is { } added) { hits = added.List; sure = added.Sure && !on.Soft; }
        if (hits.Count == 0 && on == null && Guess(t.Text, t.Line, 1) is { } maybe) { hits = maybe; sure = false; }
        hits = Fitting(hits, 1);
        foreach (var (s, _) in hits) Use(s, t.Line, sure, sure ? "member of the value's type" : "the project's only member with this name", i);
        var hint = hits.Count > 0 ? Lambda(hits[0].Symbol, hits[0].Via) : on == null ? null : CommonNames.GivesItself(t.Text) && on.Of.Length > 0 ? on.Instance : on.Each;
        Ty? given;
        int next;
        if (_t[i + 1].Is("{")) next = BraceLambda(i + 1, end, hint, out given);
        else
        {
            var outer = _it;
            if (hint != null) _it = hint;
            next = Primary(i + 1, end, out given, hint);
            _it = outer;
        }
        Ty? value = null;
        foreach (var (s, via) in hits) value = Ty.Merge(value, OnReceiver(s, TypeOf(s, via), on));
        type = hits.Count > 0 ? value is { Result: { } result, Name: "()" } && value.Args.Length == 0 ? result : value : Outside(on, t.Text, new List<Argument> { new(null, given) });
        return Math.Max(next, i + 2);

        static Ty? Lambda(Symbol s, Ty? via)
        {
            var p = Project.Substitute(s.Parameters?.FirstOrDefault()?.Declared, s.Owner, via);
            return p is { Name: "()" } ? p.Args.Length == 1 ? p.Args[0]?.Instance : p : p?.Instance;
        }
    }

    /// <summary>case Paid(on, card: Card) if …: names that are bound get the type of the part they stand for.</summary>
    private int MatchCase(int i, int end)
    {
        while (_switches.Count > 0 && _switches.Peek().End < i) _switches.Pop();
        var of = _switches.Count > 0 ? _switches.Peek().Of : null;
        var stop = i + 1;
        while (stop < end && !_t[stop].Is("=>") && !(_t[stop].Is("if") && _t[stop].Reserved) && _t[stop].Kind != TokKind.End && !_t[stop].Is("{")) stop = _t[stop].Match > stop ? _t[stop].Match + 1 : stop + 1;
        if (stop >= end || !_t[stop].Is("=>") && !_t[stop].Is("if")) return -1;
        MatchPattern(i + 1, stop, of);
        return stop;
    }

    /// <summary>(order, _) &lt;- pairs, val Bill(order, cents) = bill, and in the head of a for: text = pair._2. Returns where it ends, or -1.</summary>
    private int ScalaBinding(int i, int end)
    {
        var k = i;
        if (_t[k].Kind == TokKind.Word) { if (_t[k].Reserved) return -1; while (k + 2 < end && _t[k + 1].Is(".") && _t[k + 2].Kind == TokKind.Word) k += 2; k++; }
        if (k == i + 1 && At(k, end, "=") && _t[i].Name && !_vars.ContainsKey(_t[i].Text) && Around(i) is > 0 and var open && _t[open - 1].Is("for"))
        {
            var past = Expression(k + 1, end, out var held);
            Set(_t[i].Text, held);
            return past;
        }
        if (!At(k, end, "(") || Close(k, end) is not (> 0 and var close) || close + 1 >= end) return -1;
        var loop = _t[close + 1].Is("<-");
        if (!loop && !(_t[close + 1].Is("=") && i > 0 && _r.Declare.Contains(_t[i - 1].Text))) return -1;
        var next = Expression(close + 2, end, out var value);
        MatchPattern(i, close + 1, loop ? value?.Each?.Instance : value?.Instance);
        return next;
    }

    /// <summary>Reads one pattern and what is joined to it by | or an operator; gives the type it matches, where it says so.</summary>
    private Ty? MatchPattern(int i, int end, Ty? of)
    {
        Ty? said = null;
        while (i < end)
        {
            var t = _t[i];
            if (t.Is("|") || t.Is(",")) { i++; continue; }
            if (t.Is("(") && Close(i, end + 1) is > 0 and var close && close < end + 1)
            {
                var parts = Project.SplitCommas(_t, i + 1, close);
                for (var n = 0; n < parts.Count; n++) MatchPattern(parts[n].Start, parts[n].End, parts.Count == 1 ? of : PartsOf(of, parts.Count) is { } each ? each[n]?.Instance : null);
                i = close + 1;
                continue;
            }
            if (t.Kind != TokKind.Word || t.Reserved)
            {
                if (t.Is("::")) of = of is { Args.Length: > 0 } ? of : null; // head :: tail
                if (t.Kind is TokKind.String or TokKind.Number) { Expression(i, Math.Min(i + 1, end), out _); }
                i++;
                continue;
            }
            if (t.Is("_") || _r.It.Contains(t.Text)) { i++; if (At(i, end, ":")) { i++; said = Project.ReadType(this, _t, ref i, end); } continue; }
            var plain = char.IsLower(t.Text[0]) || t.Text[0] == '_';
            if (plain && At(i + 1, end, "@"))
            {
                var kind = MatchPattern(i + 2, end, of);
                Set(t.Text, kind ?? of);
                return kind;
            }
            if (plain && !At(i + 1, end, ".") && !At(i + 1, end, "("))
            {
                if (At(i + 1, end, ":")) { var k = i + 2; said = Project.ReadType(this, _t, ref k, end); Set(t.Text, said, true); i = Math.Max(k, i + 2); continue; }
                Set(t.Text, At(i + 1, end, "::") && of is { Args.Length: > 0 } ? of.Each : of);
                i++;
                continue;
            }
            // Paid, Order.Paid(on, by)
            var last = i;
            while (last + 2 < end && _t[last + 1].Is(".") && _t[last + 2].Kind == TokKind.Word) last += 2;
            if (At(last + 1, end, "(") && _t[last + 1].Match > last + 1 && _t[last + 1].Match <= end)
            {
                Name(i, last + 1, out var type);
                var shut = _t[last + 1].Match;
                var made = type is { Of.Length: > 0 } ? type.Of.FirstOrDefault(s => s.Role == Role.Type && s.Parameters != null) ?? type.Of[0] : null;
                var parts = Project.SplitCommas(_t, last + 2, shut);
                for (var n = 0; n < parts.Count; n++)
                {
                    var held = made?.Parameters != null && made.Role == Role.Type ? n < made.Parameters.Count ? Project.Substitute(made.Parameters[n].Declared, made, of is { Args.Length: > 0 } ? of : null)?.Instance : null
                        : made == null ? parts.Count == 1 && of is { Args.Length: > 0 } ? of.Each : null : null;
                    MatchPattern(parts[n].Start, parts[n].End, held);
                }
                said = made != null ? Ty.Is(made) : null;
                i = shut + 1;
                continue;
            }
            Name(i, last + 1, out _);
            i = last + 1;
        }
        return said;
    }
}
