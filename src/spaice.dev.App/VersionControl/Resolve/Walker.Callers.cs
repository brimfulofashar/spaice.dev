using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>What a parameter without a declared type is, by what the calls give it. It is certain when every call is known.</summary>
internal sealed partial class Walker
{
    private readonly HashSet<Symbol> _given1 = new();
    private readonly HashSet<string> _doubted = new(StringComparer.Ordinal);

    /// <summary>What the calls give a parameter: a guess where some call is not known, or where others call it as well.</summary>
    private Ty? Seen(Parameter p) => Seen(p, Function);

    /// <summary>bill: any says nothing.</summary>
    internal static bool IsAny(Ty? type) => type is { Of.Length: 0, Args.Length: 0, Result: null, Name: "any" or "unknown" or "?any" or "?unknown" };

    private Ty? Seen(Parameter p, Symbol? of)
        => p.Observed is not { } seen ? null : Project.WasShown(p) ? seen : _r.NamesParts ? seen with { Soft = true } : seen.Soft || of is not { } f || !IsOnlyCalledHere(f) ? Guessed(seen, 0) : seen;

    /// <summary>The type as a guess, and so what is in it: the orders of a list that may be another.</summary>
    private static Ty Guessed(Ty type, int depth)
        => type with { Soft = true, Args = depth > 4 || type.Args.Length == 0 ? type.Args : type.Args.Select(a => a == null || ReferenceEquals(a, Ty.Outside) ? a : Guessed(a, depth + 1)).ToArray() };

    /// <summary>A function that a base type promises, or that has a decorator, is also called by code that says another name.</summary>
    private bool IsOnlyCalledHere(Symbol f)
    {
        if (f.Owner is { } owner && (owner.OutsideBase && !f.IsConstructor || !f.IsConstructor && owner.Bases.Any(b => b.Of.Length > 0 && Find(b, f.Name).Count > 0))) return false;
        if (!f.Code.Ranges.TryGetValue(f.Unit, out var ranges) || f.Code != File) return true;
        for (var i = ranges[0].Start; i + 1 < f.NameAt; i++)
            if (_t[i].Is("@") && _t[i + 1].Text is not ("staticmethod" or "classmethod")) return false;
        return true;
    }

    /// <summary>Is enough known of what a call gives?</summary>
    private static bool IsKnown(Ty? type)
        => type is { Soft: false } && !(type is { Of.Length: 0, Foreign: false, Name: "?", Module: null, Namespace: null }) && !(type is { Of.Length: 0, Result: null } && type.Args.Any(a => a == null));

    /// <summary>The function goes somewhere as a value, and can be called there with anything.</summary>
    private void Open(Symbol s)
    {
        if (_r.NamesParts || s.Parameters == null || !_given1.Add(s)) return;
        foreach (var p in s.Parameters) if (p.Declared == null) _found.Learned.Add((null, p, Ty.Unsaid));
    }

    /// <summary>x.pay(…), where it is not known what x is: it may be any method of that name.</summary>
    private void Doubt(string name)
    {
        if (_r.NamesParts || !_doubted.Add(name)) return;
        foreach (var s in Project.MembersNamed(File, name) ?? []) if (s.Role == Role.Callable) Open(s);
    }

    // isinstance(bill, Paid): what a name was before, and where it is that again.
    private readonly Stack<(int End, string Name, Local? Was)> _until = new();

    private void EndTests(int i)
    {
        while (_until.Count > 0 && i >= _until.Peek().End)
        {
            var (_, name, was) = _until.Pop();
            if (was is { } before) _vars[name] = before; else _vars.Remove(name);
        }
    }

    /// <summary>if isinstance(bill, Paid) and bill.paid: … It is one in the rest of the line, and in the block below it.</summary>
    private void Tested(int i, int close, Ty? type)
    {
        if (!_t[i + 2].Name || !_t[i + 3].Is(",") || type == null || !_vars.TryGetValue(_t[i + 2].Text, out var was) && File.Top.ContainsKey(_t[i + 2].Text)) return;
        var several = type is { Name: "()", Result: null, Of.Length: 0 } ? type.Args : [type];
        if (several.Length is 0 or > 4 || several.Any(x => x is not { Static: true } and not { Foreign: true })) return;
        var first = i;
        while (first > 0 && !_t[first].NewLine) first--;
        int Deep(int at) { var l = File.Parsed.Lines[_t[at].Line]; return l.Length - l.TrimStart().Length; }
        var (own, end, last) = (Deep(first), close, -1);
        var block = _t[first].Text is "if" or "elif" or "while";
        for (var depth = 0; end < _t.Length; end++)
        {
            if (_t[end].Kind == TokKind.Open) depth++; else if (_t[end].Kind == TokKind.Close) depth--;
            if (!_t[end].NewLine || depth > 0) continue;
            if (!block || Deep(end) <= own) break;
            last = end;
        }
        var not = false;
        for (var k = first; k < i; k++) not |= _t[k].Is("not");
        for (var k = close; k < end && _t[k].Line == _t[close].Line; k++) if (_t[k].Is("or") || _t[k].Is("else")) end = k; // what follows is for when it is not one
        if (not && !(block && last > 0 && _t[last].Text is "return" or "raise" or "continue" or "break")) return;
        var all = several.Select(x => x!.Instance).Aggregate((Ty?)null, Ty.Merge);
        if (all == null) return;
        if (!not) _until.Push((end, _t[i + 2].Text, _vars.TryGetValue(_t[i + 2].Text, out was) ? was : null));
        else if (end < _t.Length) { _until.Push((end, _t[i + 2].Text, new Local { Type = all.Vague, Depth = _nest })); return; }
        _vars[_t[i + 2].Text] = new Local { Type = all.Vague, Depth = _nest };
    }

    private int _passedOn = -1;

    /// <summary>The function that pcall(pay, …) calls.</summary>
    private Symbol? Tried(int i, int end)
    {
        if (i >= end || !_t[i].Name || i + 1 < end && !_t[i + 1].Is(",") || _vars.ContainsKey(_t[i].Text)) return null;
        if (Project.Lookup(File, Unit, Self, _t[i].Text, false) is not { Outside: false } found || found.Symbols.Where(x => x.Role == Role.Callable).ToList() is not [var s]) return null;
        _passedOn = i;
        return s;
    }

    private static readonly HashSet<string> TakesNames = new("Export-ModuleMember Get-Command Set-Alias New-Alias Mock Assert-MockCalled Should-Invoke Register-ArgumentCompleter".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Export-ModuleMember Pay, Refund; Mock Pay { … }: words that name functions.</summary>
    private void NameFunctions(int k, int end)
    {
        for (; k < end && !_t[k].NewLine && _t[k].Kind is not (TokKind.End or TokKind.Open) && !_t[k].Is("|"); k++)
        {
            if (_t[k].Kind == TokKind.Punct && _t[k].Text.Length > 1 && _t[k].Text[0] == '-') // -Scope It, but -Function Pay
            {
                if (_t[k].Text.ToLowerInvariant() is not ("-name" or "-function" or "-commandname" or "-alias" or "-value" or "-exactly")) k++;
                continue;
            }
            if (_t[k].Kind is not (TokKind.Word or TokKind.String) || _t[k].Var) continue;
            if (Project.Lookup(File, Unit, Self, Project.Unquote(_t[k].Text), false) is not { Outside: false, Sure: true } named) continue;
            foreach (var s in named.Symbols) if (s.Role == Role.Callable) { Use(s, _t[k].Line, true, named.Why, k); Open(s); }
        }
    }

    /// <summary>Where the name stands in exports.pay = … and module.exports.pay = …</summary>
    private int GivenOut(int i, int end)
    {
        if (!_t[i].Is("exports") && !(_t[i].Is("module") && At(i + 1, end, ".") && At(i + 2, end, "exports"))) return -1;
        var name = _t[i].Is("exports") ? i + 2 : i + 4;
        return name + 1 < end && _t[name - 1].Is(".") && _t[name].Kind == TokKind.Word && _t[name + 1].Is("=") ? name : -1;
    }

    /// <summary>class Bill { [PAY](order) { … } }: a method whose name is a value.</summary>
    private int ComputedName(int i, int end)
    {
        if (_r.Family != "javascript" || Function == null || _t[i].Match <= i || Function.NameAt != _t[i].Match) return -1;
        Expression(i + 1, _t[i].Match, out _);
        return AfterName(_t[i].Match, end);
    }

    /// <summary>const Timed = Base => class extends Base { … }: called, it gives a class.</summary>
    private static bool MakesClass(Symbol s)
    {
        if (s is not { Role: Role.Type, Code.Rules.Family: "javascript" } || !s.Code.Ranges.TryGetValue(s.Unit, out var ranges)) return false;
        for (var i = ranges[0].Start; i < ranges[0].End && !s.Code.T[i].Is("{"); i++)
            if (s.Code.T[i].Is("class")) return i > 0 && s.Code.T[i - 1].Is("=>");
        return false;
    }

    /// <summary>Timed(Base): a class that has what Timed adds, and all of Base.</summary>
    private static Ty ClassOf(IEnumerable<Symbol> made, List<Argument> args, bool soft)
        => new() { Static = true, Of = made.Concat(args.SelectMany(x => x.Type is { Static: true } ? x.Type.Of : [])).Distinct().Take(4).ToArray(), Soft = soft };

    /// <summary>The member with this private name of the class the code is in, or of one around that.</summary>
    private Symbol? Hidden(string name)
    {
        for (var (own, unit) = (Self, Unit); ; unit = unit.Parent)
        {
            if (own?.Members?.GetValueOrDefault(name) is [var found, ..]) return found;
            if (unit == null) return null;
            own = File.SymbolOf.GetValueOrDefault(unit);
        }
    }

    /// <summary>module.exports = { pay }, return { pay = pay } at the end of a file: whoever takes it from there says its name.</summary>
    private bool IsExported(int at)
    {
        if (Function != null || _lambda > 0 || Unit != File.Parsed.Root && Unit.Parent != File.Parsed.Root) return false;
        for (var i = at - 1; i >= 0 && i < _t.Length && at - i < 400; i--)
        {
            if (_t[i].Text is "exports" or "export" or "return" or "default") return true;
            if (_t[i].Kind == TokKind.End || _t[i].Kind == TokKind.Close || _t[i].Kind == TokKind.Open && !_t[i].Is("{")) return false;
        }
        return false;
    }
}
