using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>C#'s patterns, and what a value is when it is taken apart or written where its type is known.</summary>
internal sealed partial class Walker
{
    /// <summary>
    /// order is { Total: > 3, Store: var store } found and not Paid: every name in a pattern is a member or a type,
    /// or is declared there and holds what was matched. Returns where the pattern ends.
    /// </summary>
    private int TakePattern(int k, int end, Ty? of) => TakePattern(k, end, of, out _);

    /// <param name="only">The type it has to be, when that is all the pattern asks.</param>
    private int TakePattern(int k, int end, Ty? of, out Ty? only)
    {
        var start = k;
        k = OnePattern(k, end, of, out only);
        while (k < end && k > start && _t[k].Kind == TokKind.Word && _t[k].Text is "or" or "and")
        {
            if (_t[k].Is("or")) only = null;
            start = k;
            k = OnePattern(k + 1, end, only ?? of, out var also);
            only ??= _t[start].Is("and") ? also : null;
        }
        return k;
    }

    private int OnePattern(int k, int end, Ty? of, out Ty? only)
    {
        only = null;
        var not = false;
        while (k < end && (_t[k].Is("not") || _t[k].Kind == TokKind.Punct && _t[k].Text is "<" or ">" or "<=" or ">=" or ".." or "-")) not |= _t[k++].Is("not");
        if (k >= end) return end;
        var t = _t[k];
        if (t.Is("var") && k + 1 < end)
        {
            if (At(k + 1, end, "(") && Close(k + 1, end) is > 0 and var apart) { Destructure(k + 1, of); return apart + 1; }
            if (_t[k + 1].Name) { Name(k + 1, of); return k + 2; }
        }
        var type = of;
        if (t.Kind is TokKind.String or TokKind.Number) return Primary(k, end, out _, null);
        if (t.Kind == TokKind.Word)
        {
            if (Literals.Contains(t.Text) || t.Is("default")) return k + 1;
            if (t.Reserved && NotTypes.Contains(t.Text)) return Math.Max(k + 1, Expression(k, end, out _));
            if (Project.Lookup(File, Unit, Self, t.Text, true) is not { Outside: false, Symbols.Count: > 0 } && (_vars.ContainsKey(t.Text) || Project.Lookup(File, Unit, Self, t.Text, false) is { Outside: false, Symbols.Count: > 0 }))
                return Math.Max(k + 1, Primary(k, end, out _, null)); // a constant
            var j = k;
            type = Project.ReadType(this, _t, ref j, end)?.Instance;
            if (j == k) return k + 1;
            if (_t[j - 1].Is("?")) j--; // total is int ? total : 0
            k = j;
            if (!not) only = type;
            if (_emit && type is { Of.Length: > 0 }) _tested.Add(type);
        }
        if (At(k, end, "(") && Close(k, end) is > 0 and var round)
        {
            var parts = Project.SplitCommas(_t, k + 1, round);
            var types = parts.Count > 1 || t.Kind == TokKind.Word ? PartsOf(type, parts.Count) : null; // (> 3) is the value itself, Paid(var bill) what it is made with
            for (var n = 0; n < parts.Count; n++) TakePattern(parts[n].Start + (At(parts[n].Start + 1, parts[n].End, ":") ? 2 : 0), parts[n].End, types != null ? types[n] : parts.Count == 1 ? type : null);
            k = round + 1;
        }
        if (At(k, end, "[") && Close(k, end) is > 0 and var square)
        {
            foreach (var (a, b) in Project.SplitCommas(_t, k + 1, square)) TakePattern(a, b, _t[a].Is("..") ? type : type?.Each);
            k = square + 1;
        }
        if (At(k, end, "{") && Close(k, end) is > 0 and var curly) { Pattern(k + 1, curly, type); k = curly + 1; }
        if (k < end && _t[k].Name && !_t[k].NewLine && _t[k].Text is not ("and" or "or" or "when")) { Name(k, type); k++; }
        return k;

        void Name(int at, Ty? held)
        {
            Set(_t[at].Text, held?.Instance, true);
            Settle(_t, at);
        }
    }

    /// <summary>The first =&gt; from k on that is in no brackets, or end.</summary>
    private int ArrowFrom(int k, int end)
    {
        while (k < end && !_t[k].Is("=>")) k = _t[k].Match > k ? _t[k].Match + 1 : k + 1;
        return Math.Min(k, end);
    }

    /// <summary>order.State switch { State.Paid when late => a, _ => b }: reads the arms, and gives what they give.</summary>
    private Ty? SwitchArms(int open, int close, Ty? of)
    {
        Ty? made = null;
        foreach (var (a, b) in Project.SplitCommas(_t, open + 1, close))
        {
            var arrow = ArrowFrom(a, b);
            var k = TakePattern(a, arrow, of);
            if (At(k, arrow, "when")) k = Expression(k + 1, arrow, out _);
            if (k < arrow) Block(k, arrow);
            if (arrow >= b) continue;
            var next = Expression(arrow + 1, b, out var one);
            if (next < b) Block(next, b);
            made = Ty.Merge(made, one);
        }
        return made?.Vague;
    }

    /// <summary>switch (order) { … } and its case lines. Returns where to go on, or -1 when it is neither.</summary>
    private int SwitchStatement(int i, int end)
    {
        if (_t[i].Is("switch"))
        {
            if (!At(i + 1, end, "(") || Close(i + 1, end) is not (> 0 and var close)) return -1;
            var next = Expression(i + 2, close, out var on);
            if (next < close) Block(next, close);
            if (At(close + 1, end, "{") && _t[close + 1].Match > 0) _switches.Push((_t[close + 1].Match, on?.Instance));
            return close + 1;
        }
        while (_switches.Count > 0 && _switches.Peek().End < i) _switches.Pop();
        var stop = i + 1;
        while (stop < end && !_t[stop].Is(":") && _t[stop].Kind != TokKind.End) stop = _t[stop].Match > stop ? _t[stop].Match + 1 : stop + 1;
        var k = TakePattern(i + 1, stop, _switches.Count > 0 ? _switches.Peek().Of : null);
        if (At(k, stop, "when")) k = Expression(k + 1, stop, out _);
        if (k < stop) Block(k, stop);
        return Math.Min(stop + 1, end);
    }

    /// <summary>What a value is taken apart into: the parts of a tuple, or what a record is made with.</summary>
    private static Ty?[]? PartsOf(Ty? value, int count)
    {
        if (value is { Name: "()", Result: null, Of.Length: 0 } && value.Args.Length == count || value is { IsEntry: true } && count == 2) return value.Args;
        if (value is { Foreign: true, Of.Length: 0, Name: Ty.Library or "?" }) return Enumerable.Repeat<Ty?>(value, count).ToArray();
        if (value is not { Of: [{ Parameters: { } takes, Role: Role.Type } made] } || takes.Count != count) return null;
        return takes.Select(p => Project.Substitute(p.Declared, made, value)?.Instance).ToArray();
    }

    /// <summary>What a function of that type is given: Func&lt;Order, int, bool&gt; an order and a number.</summary>
    private static Ty? GivenTo(Ty? function)
    {
        if (function is not { Of.Length: 0, Name: { } name }) return null;
        if (name == "()") return function.Result == null ? null : function.Args.Length > 1 ? function : function.Args.FirstOrDefault();
        if (!FunctionTypes.Contains(name)) return null;
        var takes = name == "Func" ? function.Args[..^Math.Min(1, function.Args.Length)] : function.Args;
        return takes.Length > 1 ? new Ty { Name = "()", Args = takes, Result = Ty.Outside } : takes.FirstOrDefault();
    }

    /// <summary>C#'s functions inside a method can be called above the place where they are declared.</summary>
    private void KnowLocalFunctions(int start, int end)
    {
        for (var i = start + 1; i + 2 < end; i++)
        {
            if (!_t[i].Name || !_t[i + 1].Is("(") || _t[i + 1].Match is not (> 0 and var close) || close + 1 >= end || _t[close + 1].Text is not ("{" or "=>") || File.Declares.Contains(i)) continue;
            var before = _t[i - 1];
            if (!(before.Kind == TokKind.Word ? !NotTypes.Contains(before.Text) : before.Kind == TokKind.Close || before.Text is ">" or "?")) continue;
            var from = i - 1;
            while (from > start && _t[from - 1].Kind != TokKind.End && !(_t[from - 1].Text is "{" or "}" && _t[from - 1].Kind is TokKind.Open or TokKind.Close)) from--;
            while (from < i - 1 && _t[from].Text is "static" or "async") from++;
            var (quiet, k) = (_quiet, from);
            _quiet = true;
            var gives = Project.ReadType(this, _t, ref k, i);
            _quiet = quiet;
            if (k == i) Set(_t[i].Text, new Ty { Name = "()", Result = gives?.Instance }, true);
        }
    }

    /// <summary>{ WorkingDirectory = folder } of something of the library, or of nothing with a name: what stands before the = is no name of the project.</summary>
    private void SettleKeys(int open, int close)
    {
        if (!_emit) return;
        foreach (var (a, b) in Project.SplitCommas(_t, open + 1, close))
            if (a + 1 < b && _t[a].Kind == TokKind.Word && _t[a + 1].Is("=")) File.Settled[a] = true;
    }
}
