using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>One unit uses another (or a member declared inside it).</summary>
public sealed class CodeLink
{
    public ParsedUnit From { get; init; } = null!;
    public string FromFile { get; init; } = "";
    public Symbol To { get; init; } = null!;

    /// <summary>0-based line of the first use.</summary>
    public int Line { get; init; }

    /// <summary>True when the code says what is used; false when it is worked out from callers or names.</summary>
    public bool Sure { get; internal set; }

    /// <summary>How the link was found, in a few words.</summary>
    public string Why { get; internal set; } = "";

    /// <summary>What the code says, where many things can answer to it: "class card" for every rule with .card in it.</summary>
    public string? Says { get; init; }
}

/// <summary>A name in a unit that no sure link explains, and every symbol it could be.</summary>
public sealed class LooseName
{
    public ParsedUnit From { get; init; } = null!;
    public string FromFile { get; init; } = "";

    /// <summary>0-based line of its first such use.</summary>
    public int Line { get; init; }
    public string Name { get; init; } = "";
    public IReadOnlyList<Symbol> Candidates { get; init; } = Array.Empty<Symbol>();
}

/// <summary>How a call is written: its arguments in order, each with its name where it has one.</summary>
public sealed record CallShape(IReadOnlyList<string?> Names, bool Open, bool Block, bool OnType)
{
    /// <summary>The first argument that does not fit by its type.</summary>
    public (int At, string What, string Wants, string Given, Symbol? Of)? FirstMismatch(IEnumerable<Symbol> to)
        => to.Where(FitsCount).Select(s => (Symbol: s, Wrong: Mismatch(s))).FirstOrDefault(m => m.Wrong != null) is { Wrong: { } m } found
            ? (m.At, $"{m.Wants.Name ?? "argument " + (m.At + 1)} of {found.Symbol.Label}", m.Wants.Declared!.Said, m.Given.Said, m.Given.Of.Concat(m.Given.Args.SelectMany(a => a?.Of ?? Array.Empty<Symbol>())).FirstOrDefault()) : null;

    /// <summary>The type of an argument, when it is known.</summary>
    public string? TypeAt(int at) => Types != null && at < Types.Count ? Types[at]?.Said : null;

    /// <summary>The type a declaration asks for at the place of an argument.</summary>
    public string? AskedAt(Symbol s, int at)
    {
        string? asked = null;
        FitsOne(s, true, null, (k, p) => { if (k == at) asked ??= p.Declared?.Said; });
        return asked;
    }

    /// <summary>Whether a declaration takes the argument at a place; null when that is not certain.</summary>
    public bool? TakenAt(Symbol s, int at)
    {
        bool? taken = null;
        FitsOne(s, true, null, (k, p) => { if (k == at) taken ??= TypeRules.Takes(s.Code.Rules, p.Declared, Types?[at]); });
        return taken;
    }

    /// <summary>What is known of the arguments' types, by position; null when nothing is.</summary>
    internal IReadOnlyList<Ty?>? Types { get; init; }

    /// <summary>The value it is called on, for what its type parameters stand for.</summary>
    internal Ty? Via { get; init; }

    /// <summary>Whether a declaration, or one it overrides or overloads, takes these arguments. True when that cannot be told.</summary>
    public bool Fits(Symbol s) => Fits(s, true);

    /// <summary>The same by number and names alone.</summary>
    public bool FitsCount(Symbol s) => Fits(s, false);

    private bool Fits(Symbol s, bool types) => FitsOne(s, types) || s.Owner != null && !s.IsConstructor && Inherited(s.Owner, s.Name, types, 0);

    private bool Inherited(Symbol type, string name, bool types, int depth)
        => depth < 12 && (type.Members != null && type.Members.TryGetValue(name, out var own) && own.Any(m => m.Role == Role.Callable && FitsOne(m, types))
            || type.Bases.SelectMany(b => b.Of).Any(b => b != type && Inherited(b, name, types, depth + 1)));

    /// <summary>The first argument a declaration takes by its place and not by its type: which one, what it asks for and what it is given.</summary>
    internal (int At, Parameter Wants, Ty Given)? Mismatch(Symbol s)
    {
        (int, Parameter, Ty)? found = null;
        FitsOne(s, true, (at, p, given) => found ??= (at, p, given));
        return found;
    }

    private bool FitsOne(Symbol s, bool types, Action<int, Parameter, Ty>? tell = null, Action<int, Parameter>? place = null)
    {
        if (Open || s.Parameters is not { } ps) return true;
        var rules = s.Code.Rules;
        if (rules.Commands) return true;
        bool Type(int at, Parameter p)
        {
            place?.Invoke(at, p);
            if (!types || Types == null || at >= Types.Count || Types[at] is not { } given || p.Rest || p.Declared == null) return true;
            if (TypeRules.Takes(rules, Via is { Of: [var on] } && on == s.Owner ? Project.Substitute(p.Declared, s.Owner, Via) : p.Declared, given) != false) return true;
            tell?.Invoke(at, p, given);
            return false;
        }
        if (rules.Labels && !ps.Any(p => p.Rest)) return Labelled(ps, Names, Block, Type);
        var given = Names.Where(n => n != null).Select(n => n!).ToList();
        bool Called(Parameter p, string name) => p.Name != null && (rules.Comparer.Equals(p.Name.TrimStart('$'), name) || p.Label == name || rules.PartialNames && p.Name.StartsWith(name, StringComparison.Ordinal));
        // The plain arguments from 'skip' on, with 'more' given in another way, as a trailing block is.
        bool Takes(List<Parameter> list, int skip = 0, int more = 0)
        {
            var count = Names.Count - given.Count - skip + more;
            var rest = list.Any(p => p.Rest);
            if (!rest && given.Any(n => !list.Any(p => Called(p, n)))) return false;
            // Named ones first; the others fill what is left, in order.
            var left = list.Where(p => !given.Any(n => Called(p, n))).ToList();
            if (!rest && count > left.Count && !rules.ExtraArguments) return false;
            if (!left.Skip(count).All(p => p.Optional || p.Rest || p.PatternEnd > p.PatternStart)) return false;
            var plain = -skip;
            for (var k = 0; k < Names.Count; k++)
            {
                if (Names[k] is { } name) { if (list.FirstOrDefault(p => Called(p, name)) is { } p && !Type(k, p)) return false; continue; }
                var at = plain++;
                // What comes after a list of any length cannot be placed by counting.
                if (at >= 0 && at < left.Count && !left.Take(at + 1).Any(p => p.Rest) && !Type(k, left[at])) return false;
            }
            return true;
        }
        // order.Pay(3) for static Pay(this Order o, int n), and Order.pay(order, 3).
        var receiver = s.ExtensionOf != null && ps.Count > 0 && rules.Receiver.Contains("this");
        if (receiver && Takes(ps.Skip(1).ToList())) return true;
        if (Takes(ps) || Block && (Takes(ps, 0, 1) || ps.Count > 0 && Takes(ps.Take(ps.Count - 1).ToList()))) return true;
        if (!receiver && s.ExtensionOf != null && ps.Count > 0 && Takes(ps.Skip(1).ToList())) return true;
        return OnType && Names.Count > given.Count && Takes(ps, 1);
    }

    /// <summary>pay(with: card, now: true): what the arguments are called is part of the name, in that order.</summary>
    private static bool Labelled(List<Parameter> ps, IReadOnlyList<string?> given, bool block, Func<int, Parameter, bool> type)
    {
        var k = 0;
        for (var n = 0; n < given.Count; n++)
        {
            while (k < ps.Count && ps[k].Label != given[n] && ps[k].Optional) k++;
            if (k >= ps.Count || ps[k].Label != given[n] || !type(n, ps[k])) return false;
            k++;
        }
        var left = ps.Skip(k).Count(p => !p.Optional);
        return left == 0 || block && left <= 2;
    }

    /// <summary>The same for calls written the same way: "_, total".</summary>
    public string Said => string.Join(", ", Names.Select((n, i) => (n ?? "_") + (Types?[i] is { } t ? " " + t.Said : "")));

    public override string ToString() => Names.Count switch { 0 => "no arguments", 1 => "1 argument", var n => n + " arguments" };
}

/// <summary>A call of something the code surely means: any of these declarations.</summary>
public sealed record Call(ParsedUnit From, string FromFile, int Line, IReadOnlyList<Symbol> To, CallShape Shape);

/// <summary>A function handed over without being called: list.Select(store.Get).</summary>
public sealed record Passed(ParsedUnit From, string FromFile, int Line, Symbol To);

/// <summary>A member that a type (or a file) of the project does not have.</summary>
public sealed record Absent(ParsedUnit From, string FromFile, int Line, string Name, IReadOnlyList<Symbol> On);

/// <summary>A type that builds on another and lacks a member it must have, or has it with other parameters.</summary>
public sealed record Unfulfilled(Symbol Type, Symbol Needs, Symbol? Has);

/// <summary>A component that is used without something it has to be given.</summary>
public sealed record Lacking(ParsedUnit From, string FromFile, int Line, Symbol To, Symbol Prop);

/// <summary>Every declared name in a set of files and how the units use them.</summary>
public sealed class CodeMap
{
    public IReadOnlyList<ParsedFile> Files { get; private init; } = Array.Empty<ParsedFile>();
    public IReadOnlyList<Symbol> Symbols { get; private init; } = Array.Empty<Symbol>();

    /// <summary>One link for each pair of unit and symbol.</summary>
    public IReadOnlyList<CodeLink> Links { get; private init; } = Array.Empty<CodeLink>();

    /// <summary>Every use on its own line, for checks and editors.</summary>
    public IReadOnlyList<CodeLink> Uses { get; private init; } = Array.Empty<CodeLink>();

    /// <summary>What the sure links leave open: each name once for each unit.</summary>
    public IReadOnlyList<LooseName> Loose { get; private init; } = Array.Empty<LooseName>();

    /// <summary>Calls whose arguments do not fit what is called, and members that are not there. Mostly mistakes in the code, sometimes the map's own.</summary>
    public IReadOnlyList<Call> Misfits { get; private init; } = Array.Empty<Call>();

    /// <summary>The calls whose arguments' types were looked at.</summary>
    public IReadOnlyList<Call> Calls { get; private init; } = Array.Empty<Call>();
    public IReadOnlyList<Passed> Passed { get; private init; } = Array.Empty<Passed>();
    public IReadOnlyList<Absent> Absent { get; private init; } = Array.Empty<Absent>();
    public IReadOnlyList<Lacking> Lacks { get; private init; } = Array.Empty<Lacking>();

    /// <summary>Types that lack a member their interface or abstract base asks for.</summary>
    public IReadOnlyList<Unfulfilled> Unfulfilled => _unfulfilled ??= _project.Unfulfilled();
    private IReadOnlyList<Unfulfilled>? _unfulfilled;

    /// <summary>Files left out because their language has no resolve rules or no grammar.</summary>
    public IReadOnlyList<string> Skipped { get; private init; } = Array.Empty<string>();

    private Project _project = null!;

    /// <summary>A file takes this in as another file's main export, or that file as a whole, and in the other map it still can.</summary>
    internal bool StillImported(CodeMap now, string file, Symbol what) => _project.StillImported(now._project, file, what);

    /// <summary>The 0-based lines of the imports a unit's code relies on, outside the unit itself.</summary>
    public List<int> ImportLines(string file, ParsedUnit unit)
    {
        _namespacesUsed ??= Links.Select(l => (l.From, l.To.Namespace)).Concat(Loose.SelectMany(l => l.Candidates.Select(s => (l.From, s.Namespace)))).Distinct().ToLookup(x => x.From, x => x.Namespace);
        return _project.ImportLines(file, unit, _namespacesUsed[unit].ToHashSet(StringComparer.Ordinal));
    }

    private ILookup<ParsedUnit, string>? _namespacesUsed;

    /// <summary>Members that must come with a type (or with the base member they carry out) for the code to be whole.</summary>
    public IReadOnlyList<(ParsedUnit From, Symbol To)> Required { get; private init; } = Array.Empty<(ParsedUnit, Symbol)>();

    /// <summary>For each project namespace opened by a unit's own import lines, a unit that declares it.</summary>
    public List<(string Namespace, string File, ParsedUnit Unit)> OpenedNamespaces(string file, ParsedUnit unit) => _project.OpenedNamespaces(file, unit);

    /// <summary>What a symbol's code uses; for a type, everything its members use outside the type.</summary>
    public List<CodeLink> UsesOf(Symbol s)
    {
        if (!s.IsUnit) return new List<CodeLink>();
        if (s.Role != Role.Type) return Links.Where(l => l.From == s.Unit).ToList();
        var inside = Symbols.Where(m => { for (var o = m; o != null; o = o.Owner) if (o == s) return true; return false; }).ToHashSet();
        var units = inside.Where(m => m.IsUnit).SelectMany(m => m.Units).ToHashSet();
        return Links.Where(l => units.Contains(l.From) && !inside.Contains(l.To)).GroupBy(l => l.To).Select(g => g.OrderByDescending(l => l.Sure).First()).ToList();
    }

    /// <summary>Maps text files given by path. Files in languages ChangeGraph does not know are left out.</summary>
    /// <param name="only">The files whose links are wanted, when not all: the rest is only read for what it declares.</param>
    /// <param name="cache">Knows how files that have not changed split into units and tokens.</param>
    public static CodeMap Of(IEnumerable<KeyValuePair<string, string>> files, LanguageRegistry registry, IReadOnlySet<string>? only = null, CodeCache? cache = null)
        => Build(WithAssets(files, registry).AsParallel().AsOrdered().Select(f => Read(f.Key, f.Value, registry, cache)).ToList(), only, cache);

    /// <summary>Files without code that pages, style sheets and scripts load.</summary>
    private static readonly HashSet<string> Assets = new(StringComparer.OrdinalIgnoreCase) { ".svg", ".json", ".webmanifest", ".xml", ".txt", ".scss", ".sass", ".less" };
    internal static bool IsAsset(string path) => Assets.Contains(Path.GetExtension(path));

    private static List<KeyValuePair<string, string>> WithAssets(IEnumerable<KeyValuePair<string, string>> files, LanguageRegistry registry)
    {
        var all = files.ToList();
        var some = Relevant(all.Select(f => f.Key), registry).ToHashSet(StringComparer.Ordinal);
        return all.Where(f => some.Contains(f.Key)).ToList();
    }

    /// <summary>The files that have a part in the map.</summary>
    internal static List<string> Relevant(IEnumerable<string> paths, LanguageRegistry registry)
    {
        var all = paths.Select(p => (Path: p, Language: registry.ForPath(p))).ToList();
        var languages = all.Select(f => f.Language).OfType<Language>().Distinct().ToList();
        var pages = languages.Any(l => l.Template != null);
        var scripts = languages.Any(l => l.Family == "javascript");
        var net = languages.Any(l => l.Name is "csharp" or "razor");
        return all.Where(f => f.Language != null || pages && IsAsset(f.Path) || scripts && Project.IsSettings(f.Path) || net && Project.IsBuildFile(f.Path)).Select(f => f.Path).ToList();
    }

    /// <summary>
    /// The symbols a name could mean: "refund", "Order.refund", or a file. A part of a type counts as the
    /// type (its methods and fields) only when <paramref name="name"/> is the type itself.
    /// </summary>
    public List<Symbol> Find(string name)
    {
        var wanted = name.Replace("::", ".", StringComparison.Ordinal).Replace('\\', '.');
        bool Named(Symbol s, StringComparison how)
        {
            var full = s.Namespace.Length > 0 ? s.Namespace + "." + s.Label : s.Label;
            return full.Equals(wanted, how) || full.EndsWith("." + wanted, how);
        }
        var exact = Symbols.Where(s => Named(s, StringComparison.Ordinal)).ToList();
        return exact.Count > 0 ? exact : Symbols.Where(s => Named(s, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Reads a file for the map.</summary>
    public static ParsedFile Read(string path, string text, LanguageRegistry registry, CodeCache? cache = null)
        => registry.ForText(path, text) is var language && cache != null ? cache.Read(path, text, language, () => UnitExtractor.Parse(path, text, language)) : UnitExtractor.Parse(path, text, language);

    public static CodeMap Build(IEnumerable<ParsedFile> files, IReadOnlySet<string>? only = null, CodeCache? cache = null)
    {
        var project = Prepare(files, cache);
        project.Finish(only);
        return Of(project);
    }

    /// <summary>Everything but the links.</summary>
    internal static Project Prepare(IEnumerable<ParsedFile> files, CodeCache? cache = null, SeenTypes? seen = null)
    {
        var all = files.ToList();
        var project = new Project(all, cache, seen);
        cache?.Save(all);
        project.Prepare();
        return project;
    }

    /// <summary>One whose names and links are known already.</summary>
    internal static CodeMap With(IReadOnlyList<ParsedFile> files, IReadOnlyList<Symbol> symbols, IReadOnlyList<CodeLink> links, IReadOnlyList<string> skipped) => new() { Files = files, Symbols = symbols, Links = links, Skipped = skipped };

    /// <summary>One link for each pair of unit and symbol: the first, and why it is sure when any of them is.</summary>
    internal static List<CodeLink> Merge(IEnumerable<CodeLink> uses)
    {
        var links = new Dictionary<(ParsedUnit, Symbol), CodeLink>();
        foreach (var u in uses)
        {
            if (!links.TryGetValue((u.From, u.To), out var known))
                links[(u.From, u.To)] = new CodeLink { From = u.From, FromFile = u.FromFile, To = u.To, Line = u.Line, Sure = u.Sure, Why = u.Why, Says = u.Says };
            else if (u.Sure && !known.Sure) { known.Sure = true; known.Why = u.Why; }
        }
        return links.Values.ToList();
    }

    internal static CodeMap Of(Project project)
    {
        return new CodeMap
        {
            _project = project,
            Files = project.Parsed,
            Symbols = project.Symbols,
            Links = Merge(project.Uses),
            Uses = project.Uses,
            Skipped = project.Skipped,
            Loose = project.Loose,
            Required = project.Whole,
            Misfits = project.Misfits,
            Calls = project.Calls,
            Absent = project.Absent,
            Lacks = project.Lacks,
            Passed = project.Passed,
        };
    }
}
