using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>What values are made of: pairs and tuples, entries of a map, functions, and what the library's functions make of them.</summary>
internal sealed partial class Walker
{
    /// <summary>both().second, entry.getValue(), pair._2, held.first of { first = … }: a part of the value, and no name of the project.</summary>
    private bool PartOf(Ty ty, string name, out Ty? part)
    {
        part = null;
        if (ty is { Name: "iterator", Args: [{ } at] }) ty = at;
        var n = -1;
        if (ty.IsTuple)
        {
            n = ty.PartCalled(name);
            if (n < 0 && ty.Names != null && IsPowerShell) n = Array.FindIndex(ty.Names, x => name.Equals(x, StringComparison.OrdinalIgnoreCase));
            if (n < 0 && ty.Args.Length > 1) n = _r.Parts.IndexOf(name);
            if (n < 0 && ty.Args.Length > 1 && int.TryParse(name, out var number)) n = number;
        }
        else if (ty.IsEntry) n = _r.Entry.IndexOf(name);
        if (n < 0 || n >= ty.Args.Length) return false;
        part = ty.Args[n]?.Instance;
        return true;
    }

    /// <summary>pair[1], held["slip"]: which part, where the code says it.</summary>
    private Ty? PartAt(Ty tuple, int open, int close)
    {
        if (close == open + 2 && _t[open + 1].Kind is TokKind.Number or TokKind.String)
        {
            var at = _t[open + 1].Kind == TokKind.String ? tuple.Names == null ? -1 : Array.IndexOf(tuple.Names, Project.Unquote(_t[open + 1].Text))
                : int.TryParse(_t[open + 1].Text, out var n) ? _r.CountsFromOne ? n - 1 : n : -1;
            if (at >= 0 && at < tuple.Args.Length) return tuple.Args[at]?.Instance;
        }
        return tuple.Element;
    }

    /// <summary>pair.1, and wrapped.0 of struct Wrapped(Order, Ticket).</summary>
    private Ty? Numbered(Ty? type, string number)
    {
        if (!int.TryParse(number, out var n) || type == null) return null;
        if (type.IsTuple) return n < type.Args.Length ? type.Args[n]?.Instance : null;
        var held = type is { Of.Length: 0, Args.Length: 1 } ? type.Args[0] : type; // Box<Wrapped>
        return held is { Of: [{ Parameters: { } takes } made, ..] } && n < takes.Count ? Project.Substitute(takes[n].Declared, made, held)?.Instance : null;
    }

    /// <summary>Gives back whatever it is asked for, so it says nothing about where that comes from.</summary>
    private static readonly HashSet<string> Anything = new("parse load loads import_module deserialize readvalue getbean getattr resolve newinstance createinstance fromjson decode unmarshal json invoke call getservice getrequiredservice inject instance make build create cast convert get_object apply".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Built-in functions that run or hand out something of the project by its name.</summary>
    private static readonly HashSet<string> Hands = new("eval exec __import__ compile unserialize call_user_func call_user_func_array do.call get mget readRDS load source require setmetatable rawget pcall xpcall dofile loadstring loadfile globals locals vars input super iter next".Split(' '), StringComparer.Ordinal);

    /// <summary>A value that a library made without being given anything of the project: none of its members are the project's.</summary>
    private Ty? OfLibrary(Ty? receiver, string method, List<Argument>? args)
    {
        if (receiver is not { Of.Length: 0, Name: { } name } || !receiver.Foreign && !Project.IsOutside(File, name) || receiver.Useful || Anything.Contains(method)) return null;
        if (args != null && args.Any(a => a.Type is null or { Useful: true } || a.Type is { Name: "()", Result: null, Args.Length: 0 })) return null;
        // Without declared types only the language's own library is known well enough: what a framework hands out may hold anything.
        var own = name == Ty.Library || _r.BuiltIns.Contains(name) || _r.Library.Contains(name.Split('.', '/', ':')[0])
            || File.Imports.TryGetValue(name, out var import) && (import.Names.Length > 0 ? import.Names[0] : import.Path?.Replace("node:", "")) is { } from && _r.Library.Contains(from.Split('.', '/')[0]);
        if (!own && !Declares) return null;
        return Ty.Named(own ? Ty.Library : "?") with { Foreign = true };
    }

    /// <summary>What a function of two or more is given for each, when a list, a map or a pair is taken apart among them.</summary>
    private Ty?[]? Spread(Ty? given, int count)
    {
        if (given == null || count < 2) return null;
        if (given is { Name: "()", Result: not null }) return given.Args;
        if (given.IsEntry && count <= 3) return _r.Family == "javascript" ? [given.Args[1], given.Args[0], given] : given.Args;
        return given.IsTuple && _r.LeadingDot ? given.Args : null;
    }

    private static Ty List(Ty? of) => Ty.Named("[]", of?.Instance);
    private static Ty Pair(params Ty?[] parts) => Ty.Tuple(parts.Select(p => p?.Instance).ToArray(), null);
    private static readonly Ty Count = Ty.Named("number") with { Foreign = true };
    private static readonly Ty Text = Ty.Named("string") with { Foreign = true };

    /// <summary>What the values of an object are: those of { a: order, b: other } are orders.</summary>
    private static Ty? Values(Ty? of)
        => of is { Of: [{ Members: { } members, Role: Role.Value }] } ? members.Values.SelectMany(m => m).Where(m => m.Role == Role.Value).Aggregate((Ty?)null, (all, m) => Ty.Merge(all, m.Type)) : of?.Element;

    /// <summary>What a function of the library gives that is called on its own or on a type: zip(a, b), Object.entries(all), array_map(f, orders).</summary>
    private Ty? Made(string called, List<Argument> args)
    {
        if (Bare && !_r.AssignDeclares && called.EndsWith(".new", StringComparison.Ordinal) && args is [{ Type: { } wrapped }]) return Ty.Named(called[..^4].Split("::")[^1].Split('.')[^1], wrapped.Instance); // Arc::new(Mutex::new(order))
        var made = args.Select(a => a.Type).FirstOrDefault(t => t is { Name: "()", Result: not null })?.Result?.Instance;
        var given = args.Where(a => a.Type is not { Name: "()", Result: not null }).Select(a => a.Type).ToList();
        var xs = given.FirstOrDefault();
        var each = xs?.Each;
        if (xs is { Name: "iterator" } && called is "next" or "prev" or "max" or "min") return xs;
        switch (called)
        {
            case "map" or "array_map" or "lapply" or "sapply" or "vapply" or "Map" or "mapply" or "imap" or "starmap": return made == null ? null : List(made);
            case "list" or "c" or "data.frame" or "tibble" or "List" when _r.CountsFromOne && args.Count > 0: return args.All(a => a.Name != null) ? Ty.Tuple(args.Select(a => a.Type?.Instance).ToArray(), args.Select(a => a.Name).ToArray()) : List(args.Aggregate((Ty?)null, (all, a) => Ty.Merge(all, a.Type?.Instance)));
            case "pairs" or "ipairs" when _r.CountsFromOne && xs != null: return List(Pair(called == "pairs" ? null : Count, xs.Element));
            case "zip" when given.Count > 1: return List(Pair(given.Select(g => g?.Each).ToArray()));
            case "enumerate": return List(Pair(Count, each));
            case "reduce" or "array_reduce" or "Reduce" or "accumulate": return given.Count > (_r.Include.Count > 0 ? 2 : 1) ? given[^1]?.Instance : each;
            case "array_shift" or "array_pop" or "end" or "reset" or "current" or "max" or "min" or "next" or "choice": return each;
            case "find_if" or "find" or "find_if_not" or "min_element" or "max_element" or "lower_bound" or "upper_bound" or "next" or "prev" or "adjacent_find" when xs is { Name: "iterator" }: return xs;
            case "array_keys" when xs is { IsEntry: true }: return List(xs.Args[0]);
            case "array_values" or "array_filter" or "array_slice" or "array_merge" or "array_unique" or "array_reverse" or "Filter" or "Object.values": return Values(xs) is { } v ? List(v) : null;
            case "Object.entries": return List(Pair(Text, Values(xs)));
            case "Object.keys": return List(Text);
            case "Object.fromEntries" or "dict" or "OrderedDict" when each is { IsTuple: true, Args.Length: 2 }: return Ty.Named("Map", each.Args);
            case "Array.from" when xs != null: return List(made ?? each);
            case "Promise.all" or "Promise.allSettled" when each != null: return Ty.Named("Promise", List(Awaited(each)));
            case "Promise.resolve" or "asyncio.gather" when xs != null: return Ty.Named("Promise", Awaited(xs));
            case "groupby" when xs != null: return List(Pair(made, List(each)));
            case "Collectors.groupingBy": return Ty.Named("Collector", Ty.Named("Map", made, List(_around)));
            case "Collectors.partitioningBy": return Ty.Named("Collector", Ty.Named("Map", Ty.Named("bool"), List(_around)));
            case "Collectors.toMap" when args.Count > 1: return Ty.Named("Collector", Ty.Named("Map", made, args[1].Type?.Result));
            default: return null;
        }
    }

    private static Ty? Awaited(Ty? type) => type is { Of.Length: 0, Name: "Promise" or "Future" or "Task", Args: [{ } held] } ? held : type;

    /// <summary>What the library makes of a collection besides one like it: groups, maps and pairs.</summary>
    private Ty? MadeOfMany(Ty on, string method, List<Argument>? args)
    {
        var each = on.Each;
        var fns = args?.Select(a => a.Type).Where(t => t is { Name: "()", Result: not null }).Select(t => t!.Result?.Instance).ToList() ?? new List<Ty?>();
        switch (method)
        {
            case "groupBy" or "group_by" or "groupingBy" or "groupByTo" or "into_group_map_by" when fns.Count > 0: return Ty.Named("Map", fns[0], List(fns.Count > 1 ? fns[1] : each));
            case "expand" or "concatMap" when fns.Count > 0: return List(fns[0]?.Element);
            case "filter_map" or "compactMap" or "mapNotNull" or "flat_map" or "flatMap" when fns.Count > 0 && fns[0] is { Of.Length: 0, Name: "Option" or "Optional" or "Result" }: return List(fns[0]!.Element);
            case "find_map" or "firstNotNullOf" or "firstNotNullOfOrNull" when fns.Count > 0: return fns[0] is { Of.Length: 0, Name: "Option" or "Optional" } ? fns[0]!.Element : fns[0];
            case "associateBy" or "keyBy" or "indexBy" when fns.Count > 0: return Ty.Named("Map", fns[0], fns.Count > 1 ? fns[1] : each);
            case "associateWith" when fns.Count > 0: return Ty.Named("Map", each, fns[0]);
            case "associate" when fns is [{ IsTuple: true, Args.Length: 2 } pair]: return Ty.Named("Map", pair.Args);
            case "toMap" or "asMap" when each is { IsTuple: true, Args.Length: 2 }: return Ty.Named("Map", each.Args);
            case "zip" when args is [{ Type: { } other }, ..]: return List(Pair(each, other.Each));
            case "withIndex" or "enumerate" or "enumerated" or "indexed": return List(Pair(Count, each));
            case "zipWithIndex": return List(Pair(each, Count));
            case "partition" or "span" or "splitAt": return Pair(List(each), List(each));
            case "chunked" or "windowed" or "chunks" or "windows" or "sliding" or "grouped" or "chunks_exact": return List(List(each));
            case "collect" when args is [{ Type: { Name: "Collector", Args: [{ } to] } }, ..]: return to;
            case "computeIfAbsent" or "computeIfPresent" or "compute" or "getOrPut" or "putIfAbsent" or "setdefault" or "merge" when on.IsEntry: return on.Args[1];
            case "mapValues" when fns.Count > 0 && on.IsEntry: return Ty.Named("Map", on.Args[0], fns[0]);
            case "front" or "back" or "top" when _r.Include.Count > 0: return each;
            case "find" or "begin" or "end" or "cbegin" or "cend" or "rbegin" or "rend" or "lower_bound" or "upper_bound" when _r.Include.Count > 0: return Ty.Named("iterator", each);
            default: return null;
        }
    }

    /// <summary>The function that adds up is given what came of it so far and one more: orders.fold(0, (sum, o) => …), reduce(f, orders, 0).</summary>
    private static bool AddsUp(string? method) => method is "reduce" or "fold" or "foldLeft" or "foldRight" or "fold_left" or "foldl" or "Aggregate" or "accumulate" or "array_reduce" or "Reduce" or "inject" or "scan" or "runningFold" or "reduceRight" or "try_fold" or "foldIndexed";

    /// <summary>Of what holds the code, when Comparator.comparing(…) and Collectors.groupingBy(…) are written as its argument: one of its items.</summary>
    private Ty? _around;

    /// <summary>What a function value takes, when one is called: pick(x => …), where pick is a parameter.</summary>
    private Ty?[]? _takes;

    /// <summary>Reads code only for what it gives: array_map(fn($b) => …, $bills), where the function comes first.</summary>
    private Ty? Peek(int a, int b)
    {
        if (_peeks > 1) return null;
        var (quiet, emit, last, want, took) = (_quiet, _emit, _last, _want, _takes);
        var saved = new Dictionary<string, Local>(_vars, _vars.Comparer);
        (_quiet, _emit, _takes) = (true, false, null);
        _peeks++;
        Expression(a, b, out var type);
        _peeks--;
        (_quiet, _emit, _last, _want, _takes) = (quiet, emit, last, want, took);
        _vars.Clear();
        foreach (var (k, v) in saved) _vars[k] = v;
        return type;
    }

    private int _peeks;

    /// <summary>A language in which the type of everything is written down or follows from what is.</summary>
    private bool Declares => _r.Typed != TypePlace.None && !_r.AssignDeclares && _r.Sigil == null && !_r.Tables;

    /// <summary>const pay: (order: Order) => void = order => …: the value is given what its declared type says.</summary>
    private Ty? Told(int i)
        => File.SymbolOf.TryGetValue(Unit, out var holds) && holds is { Role: Role.Value, Declared: { } told } && holds.NameAt >= 0 && holds.NameAt < i ? GivenTo(Meaning(told)) : null;

    private static readonly HashSet<string> Copies = new("Set ArrayList LinkedList HashSet TreeSet LinkedHashSet ArrayDeque PriorityQueue CopyOnWriteArrayList".Split(' '), StringComparer.Ordinal);

    /// <summary>new Map([["a", order]]) and new HashSet&lt;&gt;(orders) hold what they are made from.</summary>
    private static Ty? Filled(Ty? type, List<Argument> args)
    {
        if (type is not { Of.Length: 0, Name: { } name } || type.Args.Any(a => a != null) || args is not [{ Type: { Of.Length: 0 } from }]) return type;
        if (name.EndsWith("Map", StringComparison.Ordinal)) return from.Each is { IsTuple: true, Args.Length: 2 } pair ? type with { Args = pair.Args } : from.IsEntry ? type with { Args = from.Args } : type;
        return Copies.Contains(name) && from is { Name: not "()", Element: { Useful: true } each } ? type with { Args = [each.Instance] } : type;
    }

    /// <summary>typedef struct bill *(*open)(struct order *order): its parameters have names that nothing uses.</summary>
    private int PointerTypedef(int i, int end)
    {
        for (var k = i + 1; k + 1 < end && _t[k].Kind != TokKind.End; k++)
            if (_t[k].Is("(") && _t[k + 1].Is("*") && _t[k].Match == k + 3)
            {
                var j = i + 1;
                Project.ReadType(this, _t, ref j, end);
                return j;
            }
        return -1;
    }

    /// <summary>Go: the rows of a table that is written out, each { Name: …, Want: … } or { "a", nil }.</summary>
    private void Rows(int i, int end, Ty? of)
    {
        foreach (var (a, b) in Project.SplitCommas(_t, i, end))
        {
            if (!_t[a].Is("{") || Close(a, b + 1) is not (> 0 and var close)) { if (a < b) Block(a, b); continue; }
            foreach (var (x, y) in Project.SplitCommas(_t, a + 1, close))
            {
                var k = x;
                if (x + 1 < y && _t[x + 1].Is(":") && _t[x].Kind == TokKind.Word) { if (of is { IsTuple: true } && PartOf(of, _t[x].Text, out _)) Settle(_t, x); k = x + 2; }
                var next = Expression(k, y, out _);
                if (next < y) Block(next, y);
            }
        }
    }

    /// <summary>Dart: void Function(Order) told.</summary>
    private int PastFunctionType(int j, int end)
    {
        while (_r.Typed == TypePlace.Before && j + 1 < end && _r.WrittenFunctions.Contains(_t[j].Text) && _t[j + 1].Is("(") && Close(j + 1, end) is > 0 and var close) { j = close + 1; if (At(j, end, "?")) j++; }
        return j;
    }

    /// <summary>pick: ((Bill) -> Order) -> Unit in the heading of a function: a type, and no function that is written out.</summary>
    private int HeadingType(int i, out Ty? type)
    {
        type = null;
        if (Function?.Parameters is not { } takes || i >= Function.BodyAt && Function.BodyAt > 0 || takes.Find(p => p.TypeStart == i && p.TypeEnd > i) is not { } at) return -1;
        var k = i;
        type = Project.ReadType(this, _t, ref k, at.TypeEnd, true);
        return k > i ? k : -1;
    }

    /// <summary>all.get("a").foreach(order => …): what get gives is read as the order itself, so the function is given that.</summary>
    private bool Wraps(Ty recv, string method)
        => !_r.NamesParts && _r.Typed != TypePlace.None && recv is { Of.Length: > 0, Static: false } && recv.Element == null && !recv.Of.Any(o => o.OutsideBase)
            && (CommonNames.Maps(method) || CommonNames.KeepsType(method) || method is "foreach" or "forEach" or "ifPresent" or "ifPresentOrElse" or "exists" or "is_some_and" or "forall" or "inspect" or "contains");

    /// <summary>What the members are of that a block names without saying whose: order.apply { refund() }.</summary>
    private Ty? _within;

    /// <summary>Kotlin and Dart: forEachIndexed { n, order -> … } counts as it goes.</summary>
    private static Ty? Nth(string method, Ty? each)
        => each != null && method.EndsWith("Indexed", StringComparison.Ordinal) && !AddsUp(method) ? new Ty { Name = "()", Args = [Count, each.Instance], Result = Ty.Outside } : each;

    /// <summary>Does the if, in whose condition the test ends at k, leave the code around it?</summary>
    private bool Leaves(int k, int from)
    {
        while (k < _t.Length && !(_t[k].Kind == TokKind.Close && _t[k].Match < from)) { if (_t[k].Is("&&") || _t[k].Kind == TokKind.End) return false; k = _t[k].Match > k ? _t[k].Match + 1 : k + 1; }
        while (k < _t.Length && _t[k].Is(")")) k++;
        if (k >= _t.Length) return false;
        if (!_t[k].Is("{")) return Exits(k);
        for (var x = _t[k].Match - 1; x > k; x--) if ((_t[x].NewLine || x == k + 1 || _t[x - 1].Kind == TokKind.End) && Exits(x)) return true;
        return false;

        bool Exits(int at) => _t[at].Kind == TokKind.Word && _t[at].Text is "return" or "throw" or "continue" or "break" or "raise";
    }

    /// <summary>The comma in |sum, order| … and in lambda sum, order: … is not one between arguments.</summary>
    private void Join(List<(int Start, int End)> written, string opens)
    {
        var closes = opens == "|" ? "|" : ":";
        for (var n = 0; n + 1 < written.Count; n++)
        {
            var a = written[n].Start;
            while (a < written[n].End && _t[a].Is("move")) a++;
            if (a >= written[n].End || !_t[a].Is(opens) || Until(a + 1, written[n].End, x => x.Is(closes)) < written[n].End) continue;
            var to = n + 1;
            while (to < written.Count - 1 && Until(written[to].Start, written[to].End, x => x.Is(closes)) >= written[to].End) to++;
            written[n] = (written[n].Start, written[to].End);
            written.RemoveRange(n + 1, to - n);
        }
    }

    /// <summary>What a name given to a type stands for: typealias Told = (Order) -> Unit.</summary>
    private static Ty? Meaning(Ty? type) => type is { Of: [{ AliasOf: { Name: "()" } meaning }] } ? meaning : type;

    /// <summary>What a function that adds up is given: what it starts with, where the code says so, and one of the items.</summary>
    private Ty? Folding(List<(int Start, int End)> written, Ty? each, bool peek)
    {
        if (each == null)
        {
            // reduce(f, orders, 0), array_reduce(orders, f, 0)
            if (written.Count < 2 || _peeks > 0) return null;
            var first = IsFunction(written[0].Start, written[0].End);
            if (!first) return null;
            each = Peek(written[1].Start, written[1].End) is { Of.Length: 0, Result: null, Static: false } xs ? xs.Each : null;
            if (each == null) return null;
            return new Ty { Name = "()", Args = [written.Count > 2 ? Peek(written[2].Start, written[2].End)?.Instance : each, each], Result = Ty.Outside };
        }
        var at = written.FindIndex(x => IsFunction(x.Start, x.End));
        var seed = at == 0 && written.Count > 1 && _peeks == 0 ? Peek(written[1].Start, written[1].End) : null;
        return new Ty { Name = "()", Args = [at == 0 && written.Count > 1 ? seed?.Instance : each, each], Result = Ty.Outside };
    }

    /// <summary>Is a function written there: x => …, lambda x: …, fn($x) => …, function (x) …, |x| …?</summary>
    private bool IsFunction(int a, int b)
    {
        if (a >= b) return false;
        while (a < b && _t[a].Text is "async" or "static" or "move") a++;
        if (a >= b) return false;
        var t = _t[a];
        if (_r.Include.Count > 0 && t.Is("[") && t.Match > a && t.Match + 1 < b && _t[t.Match + 1].Text is "(" or "{") return true;
        if (_r.Functions.Contains(t.Text) || t.Is("|") && _r.Lambda.Contains("pipes") || t.Is("\\") && _r.Functions.Contains("\\")) return true;
        var k = t.Is("(") && t.Match > a ? t.Match + 1 : t.Kind == TokKind.Word ? a + 1 : b;
        return k < b && _t[k].Text is "=>" or "->" && _r.Lambda.Contains(_t[k].Text) && !_r.Member.Contains(_t[k].Text);
    }
}
