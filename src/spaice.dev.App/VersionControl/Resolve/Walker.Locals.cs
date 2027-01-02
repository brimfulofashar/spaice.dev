using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>
/// Functions inside a function, and those given to a name: const settle = bill => …, def settle(bill): … in another.
/// Nobody else can call them, so the calls in the same code say what they are given.
/// </summary>
internal sealed partial class Walker
{
    private sealed class LocalFunction
    {
        public required string Name;
        public required List<(string? Name, int At, bool Many)> Takes;
        public bool Open;
    }

    /// <summary>What the parameters are, by where their names stand. Null until the first such function is met.</summary>
    private Dictionary<int, Ty>? _locals;

    /// <summary>Set while this only looks at who calls what.</summary>
    private Dictionary<int, LocalFunction>? _localFunctions;
    private readonly Dictionary<string, List<List<Argument>>> _localCalls = new(StringComparer.Ordinal);

    private static readonly HashSet<string> SaysFunction = new(["function", "def", "func", "fn", "lambda", "async", "("]);

    /// <summary>What the calls give a parameter of the function whose parameters start at a token.</summary>
    private Ty? Given(int start, string? name, int at)
    {
        if (_r.NamesParts || name == null || at < 0) return null;
        if (Project.SeenAt(File, at) is { } seen) return seen;
        // pay = function(bill) … end is read as a function of its own, and comes by here once more.
        if (Function?.Parameters?.FirstOrDefault(p => p.NameAt == at && p.Name == name) is { } own && Function.Code == File) return Seen(own);
        // module.exports = bill => …, { pay: bill => … }: others call it by the file's name, or by the key
        if (_r.Family == "javascript" && Project.TakenAt(File, at) is { } taken) return Seen(taken.What, taken.Of);
        if (_locals == null)
        {
            if (Function == null && _r.Family != "javascript" || NameOf(start) == null) return null;
            FindLocals();
        }
        return _locals!.GetValueOrDefault(at);
    }

    /// <summary>The name the function is given: settle in const settle = (bill) => …, function settle(bill) { … }</summary>
    private string? NameOf(int start) => NameAt(start) is > 0 and var at ? _t[at].Text : null;

    private int NameAt(int start)
    {
        var k = start - 1;
        while (k > 0 && SaysFunction.Contains(_t[k].Text)) k--;
        if (k > 0 && _t[k].Text is "=" or "<-" && _t[k - 1].Name) k--;
        else if (!_t[k].Name || k == 0 || !(_t[k - 1].Text is "function" or "def" or "func" or "fn" || _t[k - 1].Is("*"))) return -1;
        return k > 0 && _r.Member.Contains(_t[k - 1].Text) ? -1 : k;
    }

    private void Meet(int start, IEnumerable<(string? Name, int At, bool Many)> takes)
    {
        if (_r.NamesParts || NameOf(start) is not { } name) return;
        if (!_vars.ContainsKey(name) && !File.Declares.Contains(NameAt(start)) && !(_r.CountsFromOne && NameAt(start) is > 0 and var at && _t[at - 1].Is("local")))
            Set(name, new Ty { Name = "()" }); // in the function the name is the function, whatever else has it
        if (_localFunctions == null || _localFunctions.ContainsKey(start)) return;
        _localFunctions[start] = new LocalFunction { Name = name, Takes = takes.ToList() };
    }

    private void Called(string name, List<Argument> args)
    {
        if (_localFunctions != null) (_localCalls.TryGetValue(name, out var calls) ? calls : _localCalls[name] = new()).Add(args);
    }

    /// <summary>
    /// Reads the code for its calls alone. First every call is taken to be known, as such functions may call each other;
    /// then that is taken back where it is not so.
    /// </summary>
    private void FindLocals()
    {
        var types = new Dictionary<int, Ty>();
        var open = new HashSet<int>();
        for (var round = 0; round < 6; round++)
        {
            var reader = new Walker(Project, File, Unit, false, new Findings()) { _locals = types, _localFunctions = new() };
            reader.Run();
            var (next, more) = (new Dictionary<int, Ty>(), false);
            foreach (var (start, f) in reader._localFunctions)
            {
                var calls = reader._localCalls.GetValueOrDefault(f.Name) ?? new();
                if (round == 0 && (reader._localFunctions.Values.Count(x => x.Name == f.Name) > 1 || !IsOnlyCalled(f.Name, calls.Count))) { f.Open = true; }
                for (var n = 0; n < f.Takes.Count; n++)
                {
                    var (name, at, many) = f.Takes[n];
                    if (name == null || at < 0) continue;
                    var unsure = f.Open || open.Contains(at);
                    Ty? all = null;
                    foreach (var args in calls)
                    {
                        var a = args.FindIndex(x => x.Name != null && _r.Comparer.Equals(x.Name, name));
                        if (a < 0 && n < args.Count && args[n].Name == null) a = n;
                        if (args.Any(x => x.Spread)) unsure = true;
                        if (a < 0) continue;
                        if (!IsKnown(args[a].Type) && round > 0) unsure = true;
                        if (args[a].Type is { Useful: true } type) all = Ty.Merge(all, many ? Ty.Named("[]", type with { Own = false }) : type with { Own = false });
                    }
                    if (unsure && open.Add(at)) more = true;
                    if (all != null) next[at] = unsure ? Guessed(all, 0) : all;
                }
            }
            types = next;
            if (next.Count == 0 || round > 0 && !more) break;
            if (round == 5) foreach (var (at, type) in next.ToList()) types[at] = Guessed(type, 0);
        }
        _locals = types;
    }

    /// <summary>Is the name given its function once, and only called after that, by as many calls as were read?</summary>
    private bool IsOnlyCalled(string name, int seen)
    {
        var (calls, given) = (0, 0);
        var all = File.Ranges[Unit];
        for (var i = all[0].Start; i < all[^1].End && i < _t.Length; i++)
        {
            if (_t[i].Kind != TokKind.Word || !_r.Comparer.Equals(_t[i].Text, name) || i > 0 && _r.Member.Contains(_t[i - 1].Text)) continue;
            var before = i > 0 ? _t[i - 1].Text : "";
            if (before is "function" or "def" or "func" or "fn" or "*" || At(i + 1, _t.Length, "=") || At(i + 1, _t.Length, "<-")) given++;
            else if (At(i + 1, _t.Length, "(")) calls++;
            else if (before is not ("let" or "var" or "local")) return false;
        }
        return given == 1 && calls == seen;
    }
}
