namespace VersionControl.Resolve;

/// <summary>What Angular's own functions give, and the pipes and references of its templates.</summary>
internal sealed partial class Walker
{
    private static readonly HashSet<string> SignalTypes = new("Signal WritableSignal InputSignal InputSignalWithTransform ModelSignal".Split(' '), StringComparer.Ordinal);

    private Ty? AngularGives(string name, List<Argument> args, Ty?[] typeArgs)
    {
        if (SignalTypes.Contains(name) && typeArgs.Length > 0 && args.Count == 0) return typeArgs[0]?.Instance ?? Ty.Outside; // total()
        var first = args.Count > 0 ? args[0].Type : null;
        static Ty Signal(Ty? held) => Ty.Named("Signal", held?.Instance);
        switch (name)
        {
            case "signal" or "input" or "model": return Signal(typeArgs.Length > 0 ? typeArgs[0] : first);
            case "computed" or "linkedSignal": return Signal(typeArgs.Length > 0 ? typeArgs[^1] : first is { Name: "()" } ? first.Result : null);
            case "toSignal": return Signal(typeArgs.Length > 0 ? typeArgs[0] : Held(first));
            case "toObservable": return Ty.Named("Observable", first is { Name: { } from } && SignalTypes.Contains(from) ? first.Args[0] : null);
            case "viewChild" or "contentChild": return Signal(typeArgs.Length > 0 ? typeArgs[0] : first is { Of.Length: > 0 } ? first : null);
            case "viewChildren" or "contentChildren": return Signal(Ty.Named("[]", typeArgs.Length > 0 ? typeArgs[0] : first?.Instance));
            case "inject": return typeArgs.Length > 0 && typeArgs[0] != null ? typeArgs[0]!.Instance : first is { Of.Length: > 0 } ? first.Instance : first is { Name: "InjectionToken", Args: [{ } held] } ? held : Ty.Outside;
            default: return RxGives(name, args);
        }
    }

    /// <summary>What subscribe's next gets, while its argument is read.</summary>
    private Ty? _next;

    private static readonly HashSet<string> Flowing = new("map switchMap mergeMap concatMap exhaustMap flatMap withLatestFrom combineLatestWith toArray scan reduce pairwise mergeWith startWith expand zipWith defaultIfEmpty catchError concatWith".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> Keeping = new("filter tap do take takeUntil takeWhile takeLast takeUntilDestroyed untilDestroyed skip skipWhile skipUntil debounceTime debounce throttleTime auditTime distinctUntilChanged distinctUntilKeyChanged distinct delay delayWhen share shareReplay finalize retry retryWhen repeat first last find observeOn subscribeOn timeout sample sampleTime single publishReplay refCount startWith defaultIfEmpty catchError mergeWith concatWith".Split(' '), StringComparer.Ordinal);

    /// <summary>orders$.pipe(filter(…), map(o => o.total)): what comes out at the end.</summary>
    private Ty Flow(int i, int end, Ty? now)
    {
        foreach (var (a, b) in Project.SplitCommas(_t, i, end))
        {
            if (a >= b) continue;
            var open = a + 1;
            if (open < b && _t[open].Is("<") && Project.AngleEnd(_t, open, b) is > 0 and var angle) open = angle + 1;
            if (_t[a].Kind != TokKind.Word || open >= b || !_t[open].Is("(") || Close(open, b) is not (> 0 and var close) || close + 1 < b || !Flowing.Contains(_t[a].Text) && !Keeping.Contains(_t[a].Text) || Project.Lookup(File, Unit, Self, _t[a].Text, false) is { Outside: false, Symbols.Count: > 0 })
            {
                var next = Expression(a, b, out _);
                if (next < b) Block(next, b);
                now = null;
                continue;
            }
            Settle(_t, a);
            if (open > a + 1) TypeArguments(a + 2, open - 1);
            var args = Arguments(open + 1, close, null, now);
            var given = args.Count > 0 ? args[0].Type is { Name: "()" } f ? f.Result : null : null;
            now = _t[a].Text switch
            {
                "map" => given?.Instance,
                "switchMap" or "mergeMap" or "concatMap" or "exhaustMap" or "flatMap" => Held(given),
                "withLatestFrom" or "combineLatestWith" or "zipWith" => Ty.Named("tuple", args.Where(x => x.Type is not { Name: "()" }).Select(x => Held(x.Type)).Prepend(now).ToArray()),
                "toArray" or "pairwise" => Ty.Named("[]", now),
                "scan" or "reduce" => args.Count > 1 ? args[1].Type : given,
                "expand" => null,
                _ => now,
            };
        }
        return Ty.Named("Observable", now);
    }

    private Ty? RxGives(string name, List<Argument> args) => name switch
    {
        "of" => Ty.Named("Observable", args.Aggregate((Ty?)null, (t, x) => Ty.Merge(t, x.Type?.Instance))),
        "from" => Ty.Named("Observable", Held(args.FirstOrDefault().Type)),
        "firstValueFrom" or "lastValueFrom" => Ty.Named("Promise", Held(args.FirstOrDefault().Type)),
        _ => null,
    };

    /// <summary>What an Observable or a Promise gives in the end.</summary>
    private static Ty? Held(Ty? type) => type is { Of.Length: 0, Args.Length: > 0 } ? type.Args[^1]?.Instance : null;

    /// <summary>$pipe$currency(total, 'EUR') and $ref$3, as the reader of templates writes them.</summary>
    private int AngularName(int i, int end, out Ty? type)
    {
        type = Ty.Outside;
        var word = _t[i].Text;
        if (word.StartsWith("$ref$", StringComparison.Ordinal))
        {
            if (int.TryParse(word[5..], out var number) && File.Page!.TagOf.TryGetValue(number, out var tag) && Project.DirectivesOn(File, tag).FirstOrDefault(d => d.Selectors.Any(s => s.Tag != null)) is { } component) type = Ty.Is(component.Type);
            return i + 1;
        }
        if (!At(i + 1, end, "(") || Close(i + 1, end) is not (> 0 and var close)) return i + 1;
        var args = Arguments(i + 2, close, null, null);
        var name = word[6..];
        var given = args.Count > 0 ? args[0].Type : null;
        if (Project.PipeNamed(File, name) is { } pipe)
        {
            Use(pipe.Type, _t[i].Line, true, "the pipe with this name", i);
            type = null;
            if (Find(Ty.Is(pipe.Type), "transform") is [var (transform, via), ..])
            {
                Use(transform, _t[i].Line, true, "the pipe with this name");
                type = TypeOf(transform, via);
            }
        }
        else type = name switch { "async" => Held(given), "slice" => given, _ => Ty.Outside };
        return Postfix(close + 1, end, ref type, null, true);
    }
}
