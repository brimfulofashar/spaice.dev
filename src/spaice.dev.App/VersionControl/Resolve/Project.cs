using System.Text.RegularExpressions;
using VersionControl.Syntax;
using VersionControl.Text;

namespace VersionControl.Resolve;

/// <summary>
/// The names of a project and how to look them up. Built in steps: read tokens, declare a symbol for every
/// unit, find the small members units do not cover, read imports, then read declared types. After that the
/// walker (Walker.cs) goes over every unit a few times: each pass learns types from assignments, returns
/// and callers that the next pass can use; the last pass writes down the links.
/// </summary>
internal sealed partial class Project
{
    private const int LearningPasses = 3;
    private int _passes = LearningPasses;

    private readonly List<CodeFile> _files = new();
    public IReadOnlyList<ParsedFile> Parsed { get; }
    public readonly List<Symbol> Symbols = new();
    public readonly List<CodeLink> Uses = new();
    public readonly List<string> Skipped = new();
    public readonly List<LooseName> Loose = new();
    internal readonly List<Call> Misfits = new();
    internal readonly List<Call> Calls = new();
    internal readonly List<Absent> Absent = new();
    internal readonly List<Passed> Passed = new();
    public readonly List<(ParsedUnit From, Symbol To)> Whole = new();

    private readonly Dictionary<string, Family> _families = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResolveRules> _rules = new(StringComparer.Ordinal);

    /// <summary>Languages that see each other's names (JavaScript and TypeScript, C and C++).</summary>
    internal sealed class Family(StringComparer comparer, string? platform)
    {
        public readonly string? Platform = platform;
        public readonly Dictionary<string, List<Symbol>> Top = new(comparer);
        public readonly Dictionary<string, List<Symbol>> Types = new(comparer);
        public readonly Dictionary<string, List<Symbol>> Members = new(comparer);
        public readonly Dictionary<string, List<Symbol>> Extensions = new(comparer);
        public readonly HashSet<string> Namespaces = new(comparer);
        public readonly HashSet<string> FileEndings = new(StringComparer.OrdinalIgnoreCase) { ".js", ".jsx", ".mjs", ".cjs" }; // TypeScript imports name the .js they become
        public readonly Dictionary<string, CodeFile> ByPath = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<CodeFile>> ByStem = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<CodeFile>> ByStemEnd = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<CodeFile>> ByFolder = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly List<Symbol> None = new();

    /// <summary>
    /// Goes over files side by side. Each keeps what it finds to itself and nothing it reads changes meanwhile; what
    /// they found is put together in the order of the files, so the result is the same as one after another.
    /// </summary>
    /// <param name="stretch">Is told which of the links came from which file.</param>
    private void Each(IReadOnlyList<CodeFile> files, Action<CodeFile, Findings> look, Action<CodeFile, int>? stretch = null)
    {
        var found = new Findings[files.Count];
        try { Parallel.For(0, files.Count, i => look(files[i], found[i] = new Findings())); }
        catch (AggregateException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw(); }
        for (var i = 0; i < found.Length; i++)
        {
            var x = found[i];
            Uses.AddRange(x.Uses);
            stretch?.Invoke(files[i], x.Uses.Count);
            Loose.AddRange(x.Loose);
            Calls.AddRange(x.Calls);
            Misfits.AddRange(x.Misfits);
            Absent.AddRange(x.Absent);
            Passed.AddRange(x.Passed);
            foreach (var (s, p, type) in x.Learned)
                if (s != null) s.Next = Ty.Merge(s.Next, type);
                else if (ReferenceEquals(type, Ty.Unsaid)) p!.Open = true;
                else p!.Next = Ty.Merge(p.Next, type);
        }
    }

    private void Emit(IReadOnlyList<CodeFile> files)
        => Each(files, (f, found) =>
        {
            if (_kept?.Invoke(Phase.Code, f, Nth(f)) is { } known) { found.Uses.AddRange(known); return; }
            var some = _keptIn?.Invoke(f);
            foreach (var unit in f.Ranges.Keys)
                if (some != null && !some.Again.Contains(unit)) found.Uses.AddRange(some.Known[unit]);
                else new Walker(this, f, unit, true, found).Run();
        }, (f, count) => Stretches.Add(new Stretch(Phase.Code, f.Path, Nth(f), Uses.Count - count, count, Symbols.Count)));

    /// <summary>The steps in which links are found.</summary>
    internal enum Phase : byte { Code, Overrides, Sheet, PageStyle, Page, Inline, Script, Tags, Views }

    /// <summary>Which of the links were found in which step, for what file.</summary>
    /// <param name="Listed">How many symbols there were after it: some are only found with the links.</param>
    internal readonly record struct Stretch(Phase Phase, string Path, int Nth, int From, int Count, int Listed);
    internal readonly List<Stretch> Stretches = new();

    /// <summary>Links of a file that are known already, or null where they are to be found.</summary>
    internal delegate IReadOnlyList<CodeLink>? Kept(Phase phase, CodeFile f, int nth);
    private Kept? _kept;

    /// <summary>For a file in which some units are to be read again: which, and the links of the others.</summary>
    internal sealed record KeptUnits(IReadOnlySet<ParsedUnit> Again, ILookup<ParsedUnit, CodeLink> Known);
    private Func<CodeFile, KeptUnits?>? _keptIn;

    private void Find(Phase phase, CodeFile f, int nth, Action look)
    {
        var from = Uses.Count;
        if (_kept?.Invoke(phase, f, nth) is { } known) Uses.AddRange(known); else look();
        Stretches.Add(new Stretch(phase, f.Path, nth, from, Uses.Count - from, Symbols.Count));
    }

    /// <summary>What a unit depends on and taught the last time it was read.</summary>
    private sealed record Reading(HashSet<object> Of, Findings Found);

    /// <summary>
    /// Reads all code for the types it gives to values without a declared one. The next time over, a unit is only read
    /// again when one of the types it depends on is not what it was (<paramref name="changed"/>).
    /// </summary>
    private void Learn(System.Collections.Concurrent.ConcurrentDictionary<ParsedUnit, Reading> read, HashSet<object> changed, Func<CodeFile, ParsedUnit, bool> teaches)
        => Each(_files, (f, found) =>
        {
            foreach (var unit in f.Ranges.Keys)
            {
                if (!teaches(f, unit)) continue;
                if (!read.TryGetValue(unit, out var known) || known.Of.Overlaps(changed))
                {
                    known = new Reading(new HashSet<object>(ReferenceEqualityComparer.Instance), new Findings());
                    Readers.Current = known.Of;
                    try { new Walker(this, f, unit, false, known.Found).Run(); }
                    finally { Readers.Current = null; }
                    read[unit] = known;
                }
                found.Learned.AddRange(known.Found.Learned);
            }
        });

    /// <summary>PHP: functions, classes and methods are found in any case, but not variables, properties and constants.</summary>
    private static bool SameCase(Symbol s, string name) => s.Role != Role.Value || s.Code.Rules.Sigil == null || ReferenceEquals(s.Code.Rules.Comparer, StringComparer.Ordinal) || s.Code.Rules.Commands || s.Name == name;

    private Family FamilyOf(CodeFile f) => _families[f.Rules.Family];

    private static void Put<T>(Dictionary<string, List<T>> d, string key, T value)
    {
        if (!d.TryGetValue(key, out var list)) d[key] = list = new List<T>();
        list.Add(value);
    }

    /// <param name="cache">Is told the tokens of files that came without.</param>
    /// <param name="seen">What its tests showed.</param>
    public Project(List<ParsedFile> files, CodeCache? cache = null, SeenTypes? seen = null)
    {
        Parsed = files;
        _seen = (seen ?? cache?.Seen) is { IsEmpty: false } some ? some : null;
        var readers = new Dictionary<string, CodeTokens>(StringComparer.Ordinal);
        ResolveRules RulesOf(Language lang)
        {
            if (_rules.TryGetValue(lang.Name, out var rules)) return rules;
            _rules[lang.Name] = rules = new ResolveRules(lang.Name, lang.Grammar);
            readers[lang.Name] = new CodeTokens(rules, lang.Grammar);
            if (rules.Any && !_families.ContainsKey(rules.Family)) _families[rules.Family] = new Family(rules.Comparer, rules.Platform);
            return rules;
        }
        CodeTokens ReaderOf(Language lang) { RulesOf(lang); return readers[lang.Name]; }
        foreach (var p in files)
        {
            if (p.Language == null) continue; // a page may load it all the same
            if (p.Language is not { HasGrammar: true } lang) { Skipped.Add(p.Path); continue; }
            var rules = RulesOf(lang);
            if (!rules.Any) { Skipped.Add(p.Path); continue; }
            var family = _families[rules.Family];

            var path = p.Path.Replace('\\', '/');
            var slash = path.LastIndexOf('/');
            var dot = path.LastIndexOf('.');
            var f = new CodeFile
            {
                Path = p.Path, Parsed = p, Rules = rules, Reader = readers[lang.Name],
                Folder = slash < 0 ? "" : path[..slash], Stem = dot > slash ? path[..dot] : path,
            };
            if (rules.Styles) { _sheets.Add(new Sheet(f)); continue; }
            if (p.Markup != null) { if (lang.Template == "vue") AddVue(f, RulesOf, ReaderOf); else AddPage(f, RulesOf, ReaderOf); continue; }
            if (f.Stem.EndsWith(".d", StringComparison.Ordinal)) f.Stem = f.Stem[..^2];
            _files.Add(f);
            family.ByPath[path] = f;
            if (dot > slash) family.FileEndings.Add(path[dot..]);
            var last = f.Stem[(f.Stem.LastIndexOf('/') + 1)..];
            if (last is "index" or "__init__" or "mod" or "init" && f.Folder.Length > 0) f.Stem = f.Folder;
            Put(family.ByStem, f.Stem, f);
            Put(family.ByStemEnd, f.Stem[(f.Stem.LastIndexOf('/') + 1)..], f);
            Put(family.ByFolder, f.Folder, f);
        }
        Parallel.ForEach(_files, f =>
        {
            if (f.Page != null) { if (f.Page.IsVue) ReadVuePieces(f); else ReadPieces(f); f.Settled = new bool[f.T.Length]; return; }
            f.T = f.Parsed.Tokens is { } known ? (Tok[])known.Clone() : f.Reader.Read(string.Concat(f.Parsed.Lines));
            if (f.Parsed.Tokens == null) cache?.Add(f.Parsed, f.T);
            f.Settled = new bool[f.T.Length];
            FindTags(f);
        });
        FindTemplates();
        Count();
    }

    /// <summary>Reads what the code declares and learns the types it does not, without looking for links yet.</summary>
    /// <param name="known">Puts down the learned types when they are known already, instead of reading all code for them.</param>
    public void Prepare(Action? known = null)
    {
        foreach (var f in _files) Split(f);
        foreach (var f in _files) if (f.Page == null) f.Namespace = ReadPackage(f);
        var later = new List<(CodeFile F, ParsedUnit U, string Ns, Symbol? Owner)>();
        foreach (var f in _files) if (f.Page == null) Declare(f, f.Parsed.Root, null, f.Namespace, later);
        foreach (var p in _pages) DeclarePage(p, later);
        for (var i = 0; i < later.Count; i++) DeclareElsewhere(later[i].F, later[i].U, later[i].Ns, later[i].Owner, later);
        foreach (var f in _files) ReadImports(f);
        FindLoaded();
        ShareImports(); // last: what a file or its folder opens comes first
        foreach (var s in Symbols.ToList()) if (!s.IsFile) ReadSignature(s);
        foreach (var s in Symbols.ToList()) FindSmallMembers(s);
        foreach (var p in _pages) FindPageMembers(p);
        foreach (var f in _files) FindTypeLiterals(f);
        foreach (var f in _files) FindReturned(f);
        foreach (var p in _pages) if (p.IsVue) FindVueMembers(p);
        foreach (var f in _files) FindDirectives(f);
        foreach (var f in _files) FindStores(f);
        foreach (var f in _files) FindMixins(f);
        foreach (var f in _files) FindFileMembers(f);
        foreach (var f in _files) if (f.Rules.DocTypes) FindDocTypes(f);
        foreach (var s in Symbols) if (!s.IsFile) BindTypes(s);
        foreach (var f in _files) BindVue(f);
        foreach (var p in _pages) BindValues(p);
        foreach (var f in _files) BindRequired(f);
        DropRepeatedFields();
        foreach (var s in Symbols) if (s.Owner != null && s.Role != Role.Type && !(s.Owner.StandsAt >= 0 && s.Code.Made.TryGetValue(s.Owner.StandsAt, out var made) && made == s.Owner && !ThisIn.ContainsKey(made))) Put(FamilyOf(s.Code).Members, s.Name, s);
        _settled = true;
        foreach (var f in _files) _passes = Math.Max(_passes, f.Rules.Passes);
        // What an import stands for is worked out once; two at a time could take each other for a circle.
        foreach (var f in _files) foreach (var import in f.Imports.Values.Concat(f.Opened).Concat(f.ImportUses.Select(x => x.Import))) Resolve(f, import);
        ReadSeen();
        var teaches = _teaches = Teachers();
        if (known != null)
        {
            known();
            DeclareStyles();
            Declared = Symbols.Count;
            return;
        }
        LearnTypes(teaches);
        DeclareStyles();
        Declared = Symbols.Count;
    }

    private void LearnTypes(Func<CodeFile, ParsedUnit, bool> teaches)
    {
        var read = new System.Collections.Concurrent.ConcurrentDictionary<ParsedUnit, Reading>();
        var changed = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var s in Symbols) foreach (var p in s.Parameters ?? []) p.StaysOpen = false;
        // First every call is taken to be known, so that code that calls itself does not stand in its own way. Then that
        // is taken back where it is not so, until nothing more follows from it.
        var (strict, since) = (false, 0);
        for (var pass = 0; ; pass++)
        {
            Learn(read, changed, teaches);
            changed.Clear();
            // Some never settle: each is what the other was a moment ago. They are all they have been, and a guess.
            var late = strict && pass - since > 8;
            foreach (var s in Symbols)
            {
                s.Next = WithSeen(s, s.Next);
                if (late) s.Next = Halt(s.Observed, s.Next);
                if (!Ty.Same(s.Observed, s.Next)) changed.Add(s);
                s.Observed = s.Next;
                s.Next = null;
                if (s.Parameters != null)
                    foreach (var p in s.Parameters)
                    {
                        if (WasShown(p)) (p.Next, p.Open) = (WithSeen(p, p.Next), false);
                        if (strict) p.StaysOpen |= p.Open;
                        if (late && !Ty.Same(p.Observed, p.Next?.Soft == p.StaysOpen ? p.Next : p.Next is { } n ? n with { Soft = p.StaysOpen } : null)) (p.Next, p.StaysOpen) = (Halt(p.Observed, p.Next), true);
                        if (p.Next != null && p.Next.Soft != p.StaysOpen) p.Next = p.Next with { Soft = p.StaysOpen };
                        if (!Ty.Same(p.Observed, p.Next)) changed.Add(p);
                        p.Observed = p.Next;
                        p.Next = null;
                    }
            }
            if (!strict && (changed.Count == 0 || pass >= _passes + 6))
            {
                (strict, since) = (true, pass);
                foreach (var s in Symbols)
                    foreach (var p in s.Parameters ?? [])
                        if (p.Open && !p.StaysOpen)
                        {
                            p.StaysOpen = true;
                            if (p.Observed == null || p.Observed.Soft) continue;
                            p.Observed = p.Observed with { Soft = true };
                            changed.Add(p);
                        }
            }
            foreach (var s in Symbols) foreach (var p in s.Parameters ?? []) p.Open = false;
            if (changed.Count == 0 || pass - since > 40) break;
        }

        static Ty? Halt(Ty? was, Ty? now)
            => Ty.Same(was, now) ? now : was == null || now == null ? (was ?? now)! with { Soft = true }
                : Ty.Same(was with { Soft = true }, now with { Soft = true }) ? was with { Soft = true } : Ty.Merge(was, now)! with { Soft = true };
    }

    /// <summary>How many symbols the code declares. Files that something loads follow when the links are found.</summary>
    internal int Declared { get; private set; }

    /// <summary>Finds the links.</summary>
    /// <param name="only">The files whose links are wanted, or null for all.</param>
    /// <param name="linksOnly">Leaves out what only a recording needs: Loose and Whole.</param>
    /// <param name="kept">Knows links that need not be found again.</param>
    public void Finish(IReadOnlySet<string>? only = null, bool linksOnly = false, Kept? kept = null, Func<CodeFile, KeptUnits?>? keptIn = null)
    {
        (_kept, _keptIn) = (kept, keptIn);
        Emit(only == null ? _files : Wanted(only));
        var from = Uses.Count;
        LinkOverrides();
        Stretches.Add(new Stretch(Phase.Overrides, "", 0, from, Uses.Count - from, Symbols.Count));
        LinkFiles(only);
        if (!linksOnly)
        {
            FindLoose(only);
            FindRequired();
        }
        foreach (var s in Symbols) s.EndLine = s.IsUnit ? s.Line : LastLine(s);
    }

    /// <summary>Words that call a constructor without naming its type.</summary>
    private static readonly HashSet<string> Unnamed = new("base super this self new init constructor parent static".Split(' '), StringComparer.Ordinal);

    /// <summary>
    /// Which units can teach a type to anything. Where nearly everything has a declared type, that is only the code that
    /// names one of the few things without: all other code is read once, for its links, instead of twice or more.
    /// </summary>
    private Func<CodeFile, ParsedUnit, bool> Teachers()
    {
        var open = _open = new Dictionary<string, HashSet<string>?>(StringComparer.Ordinal);
        foreach (var family in Symbols.GroupBy(s => s.Code.Rules.Family))
        {
            var all = family.ToList();
            static bool Learns(Symbol s) => s.Declared == null && s.Role != Role.Type && !s.IsConstructor || s.Parameters?.Any(p => p.Declared == null) == true;
            var few = all.Where(Learns).ToList();
            if (few.Count * 5 > all.Count) { open[family.Key] = null; continue; }
            var names = new HashSet<string>(few.Select(s => s.Name), all[0].Code.Rules.Comparer);
            // Constructors are called by the name of the type, or of one that builds on it, or without any.
            var made = few.Where(s => s.Parameters?.Any(p => p.Declared == null) == true).Select(s => s.IsConstructor ? s.Owner : s.Role == Role.Type ? s : null).OfType<Symbol>().ToHashSet();
            for (var before = -1; made.Count > before; )
            {
                before = made.Count;
                foreach (var s in all) if (!made.Contains(s) && (s.Bases.SelectMany(b => b.Of).Any(made.Contains) || s.AliasOf?.Of.Any(made.Contains) == true)) made.Add(s);
            }
            names.UnionWith(made.Select(s => s.Name));
            if (made.Count > 0) names.UnionWith(Unnamed);
            open[family.Key] = names;
        }
        var besides = _besides = new Dictionary<CodeFile, HashSet<string>>();
        foreach (var f in _files)
            if (open.GetValueOrDefault(f.Rules.Family) is { } names)
                // import { pay as settle }
                foreach (var (name, import) in f.Imports)
                    if (!names.Contains(name) && (import.Member != null && names.Contains(import.Member) || import.Names.Any(names.Contains) || Resolve(f, import).Symbols.Any(s => names.Contains(s.Name))))
                        (besides.TryGetValue(f, out var more) ? more : besides[f] = new HashSet<string>(f.Rules.Comparer)).Add(name);
        return (f, unit) =>
        {
            if (!open.TryGetValue(f.Rules.Family, out var names)) return false; // nothing declared at all
            if (names == null || f.SymbolOf.TryGetValue(unit, out var own) && names.Contains(own.Name)) return true;
            var more = besides.GetValueOrDefault(f);
            foreach (var (start, end) in f.Ranges[unit])
                for (var i = start; i < end; i++)
                    if (f.T[i].Kind != TokKind.Punct && (names.Contains(f.T[i].Text) && (!f.T[i].Reserved || Unnamed.Contains(f.T[i].Text)) || more?.Contains(f.T[i].Text) == true)) return true;
            return false;
        };
    }

    /// <summary>
    /// What others can see of a method or property: everything before its body, when that says all there is to know. Null when
    /// something about it is told by the body, such as a type that is not written down or a member set there.
    /// </summary>
    internal string? Face(Symbol s, ILookup<ParsedUnit, Symbol> inside)
    {
        if (!s.IsUnit || inside[s.Unit].Any(o => o != s) || !s.Code.Ranges.TryGetValue(s.Unit, out var ranges)) return null;
        var t = s.Code.T;
        var at = ranges.SelectMany(r => Enumerable.Range(r.Start, r.End - r.Start));
        if (s.Role == Role.Value && s.Declared != null)
        {
            // Of a property, its type and which accessors it has; not what is in them, nor what it starts with.
            var said = new List<string>();
            var (depth, value) = (0, -1);
            foreach (var i in at)
            {
                var text = t[i].Text;
                if (text is "}" or ")" or "]") { depth--; if (depth < value) value = -1; }
                if (depth == value && text is ";" or ",") value = -1;
                if (value < 0 && text is "=>" or "=") value = depth;
                else if (value < 0 && depth < 2) said.Add(text);
                if (text is "{" or "(" or "[") depth++;
            }
            return s.Name + "\n" + string.Join(' ', said);
        }
        if (s.Role != Role.Callable || s.BodyAt < 0 || s.Declared == null && !s.IsConstructor || s.Parameters == null || s.Parameters.Any(p => p.Declared == null)) return null;
        return s.Name + "\n" + string.Join(' ', at.Where(i => i < s.BodyAt).Select(i => t[i].Text));
    }

    /// <summary>
    /// The names by which code comes across some symbols, or across a type that is another one because of them: its own
    /// name, those of types that build on it, and those of everything whose type says one of them.
    /// </summary>
    public HashSet<string> About(IEnumerable<Symbol> touched) => About(touched, [], new HashSet<Symbol>(), linksOnly: false);

    /// <param name="besides">Types that are to be taken for others as well.</param>
    /// <param name="types">Gets all types that are.</param>
    /// <param name="linksOnly">Asks which links can lead elsewhere, not whether code still fits.</param>
    private HashSet<string> About(IEnumerable<Symbol> touched, IEnumerable<Symbol> besides, HashSet<Symbol> types, bool linksOnly)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in besides) { types.Add(s); names.Add(s.Name); }
        void Take(Symbol s)
        {
            names.Add(s.Name);
            if (s.Role == Role.Type) types.Add(s);
            if (s.Owner == null) { return; }
            if (s.IsConstructor || s.Role == Role.Value && !(linksOnly && MadeByName(s))) names.Add(s.Owner.Name);
            // Another member makes it fit elsewhere where types are compared by their members, and so does a conversion.
            if (s.Owner.Role == Role.Type && (s.Code.Rules.Structural.Count > 0 || s.IsConstructor || s.Kind.Contains("operator", StringComparison.Ordinal) || s.Name.Contains("operator", StringComparison.Ordinal))) types.Add(s.Owner);
            if (!linksOnly && s.Code.Rules.HasImplicits && s.Role == Role.Callable) foreach (var o in (s.Type?.Of ?? Array.Empty<Symbol>()).Concat(s.Parameters?.SelectMany(p => p.Declared?.Of ?? Array.Empty<Symbol>()) ?? Array.Empty<Symbol>())) types.Add(o);
        }
        foreach (var s in touched) Take(s);
        static bool Says(Ty? t, HashSet<Symbol> any, int depth = 0) => t != null && depth < 6 && (t.Of.Any(any.Contains) || t.Args.Any(a => Says(a, any, depth + 1)) || Says(t.Result, any, depth + 1));
        for (var before = -1; types.Count > before; )
        {
            before = types.Count;
            foreach (var s in Symbols)
                if (!types.Contains(s) && (s.Bases.Any(b => Says(b, types)) || Says(s.AliasOf, types) || s.Role == Role.Type && s.Members?.Values.Any(m => m.Any(x => x.ExtensionOf != null && Says(x.ExtensionOf, types))) == true)) { types.Add(s); names.Add(s.Name); }
        }
        if (types.Count > 0)
            foreach (var s in Symbols)
                if (Says(s.Type, types) || s.Parameters?.Any(p => Says(p.Declared ?? p.Observed, types)) == true) { names.Add(s.Name); if (s.IsConstructor && s.Owner != null) names.Add(s.Owner.Name); }
        // What has no declared type gets it from code like this.
        for (var round = 0; round < 4; round++)
        {
            var more = Symbols.Where(s => s.Declared == null && s.Role != Role.Type && !(linksOnly && s.IsConstructor) && !names.Contains(s.Name) && s.Code.Ranges.TryGetValue(s.Unit, out var at)
                && at.Any(r => Enumerable.Range(r.Start, r.End - r.Start).Any(i => s.Code.T[i].Kind != TokKind.Punct && names.Contains(s.Code.T[i].Text)))).Select(s => s.Name).ToList();
            if (more.Count == 0) break;
            names.UnionWith(more);
        }
        return names;
    }

    /// <summary>The files that say one of these names.</summary>
    public IEnumerable<string> FilesSaying(HashSet<string> names)
        => _files.AsParallel().Where(f => f.T.Any(t => t.Kind != TokKind.Punct && names.Contains(t.Text)) || f.Imports.Any(i => i.Value.Member != null && names.Contains(i.Value.Member))).Select(f => f.Path);

    /// <summary>
    /// The files to find links in: the ones asked for, and those that may use a member of theirs which counts as part of
    /// its type when nothing does (FindRequired).
    /// </summary>
    private IReadOnlyList<CodeFile> Wanted(IReadOnlySet<string> only)
    {
        var names = OutsideNames(s => only.Contains(s.Code.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _files.Where(f => only.Contains(f.Path) || names.Count > 0 && f.T.Any(t => t.Kind != TokKind.Punct && names.Contains(t.Text))).ToList();
    }

    private ILookup<CodeFile, Symbol>? _ofFile;
    internal string[] OutsideNames(CodeFile f) => (_ofFile ??= Symbols.ToLookup(s => s.Code))[f].Where(IsOutside).Select(s => s.Name).Distinct().ToArray();
    private string[] OutsideNames(Func<Symbol, bool> which) => Symbols.Where(s => which(s) && IsOutside(s)).Select(s => s.Name).Distinct().ToArray();

    /// <summary>A member of a type that builds on something from outside, which may be what calls it.</summary>
    private static bool IsOutside(Symbol s)
        => s.IsUnit && !s.IsConstructor && s.Role != Role.Type && s.Owner is { IsUnit: true, IsEnum: false, OutsideBase: true } && !IsPromised(s);

    private static bool IsPromised(Symbol s) => CommonNames.IsPromised(s.Name) || Says(s, "override") || s.NameAt > 0 && s.Code.T[s.NameAt - 1].Is(".");

    /// <summary>Where the declaration of a member without a unit ends: at the line break outside all brackets.</summary>
    private static int LastLine(Symbol s)
    {
        var t = s.Code.T;
        var i = Array.FindIndex(t, x => x.Line == s.Line);
        if (i < 0) return s.Line;
        var last = i;
        for (var first = true; i < t.Length; first = false)
        {
            if (!first && t[i].NewLine && t[i].Line > t[last].Line && !(t[last].Kind == TokKind.Punct && t[last].Text is not ("," or ";"))) break;
            if (!first && (t[i].Kind == TokKind.Close || t[i].Line < t[last].Line)) break; // a component's template comes after its script
            last = t[i].Match > i ? t[i].Match : i;
            i = last + 1;
        }
        return Math.Max(s.Line, t[last].Line);
    }

    /// <summary>
    /// Members a type cannot do without: those that carry out what a base type asks for. A base type from outside the
    /// project does not say what it asks for, but its members are the ones nothing in the project uses.
    /// </summary>
    private void FindRequired()
    {
        var used = Uses.Where(u => u.Why != "overrides or implements it").Select(u => u.To).ToHashSet();
        foreach (var s in Symbols)
        {
            if (s.Owner is not { IsUnit: true } type || s.Role == Role.Type || !s.IsUnit || type.IsEnum) continue;
            if (s.IsConstructor)
            {
                // new(1, 2) does not always say which type, and a base type may need its arguments: it is part of the type.
                foreach (var u in type.Declarations) Whole.Add((u, s));
                continue;
            }
            var carriesOut = false;
            foreach (var b in type.Bases)
            foreach (var (m, _) in FindMembers(b, s.Name))
                if (m.Unit != s.Unit)
                {
                    carriesOut = true;
                    if (m.IsUnit) Whole.Add((m.Unit, s));
                }
            if (!carriesOut && type.OutsideBase) carriesOut = !used.Contains(s) || IsPromised(s);
            if (carriesOut) foreach (var u in type.Declarations) Whole.Add((u, s));
        }
    }

    internal static bool Mentions(Symbol s, string word) =>
        s.Code.Ranges.TryGetValue(s.Unit, out var ranges) && ranges.Any(x => Enumerable.Range(x.Start, x.End - x.Start).Any(i => s.Code.T[i].Is(word)));

    /// <summary>A word stands before the name of the declaration.</summary>
    internal static bool Says(Symbol s, string word)
    {
        if (!s.Code.Ranges.TryGetValue(s.Unit, out var ranges) || ranges.Count == 0) return false;
        for (var i = ranges[0].Start; i < ranges[0].End && i < s.NameAt; i++) if (s.Code.T[i].Is(word)) return true;
        return false;
    }

    /// <summary>For each namespace of the project that a unit's own import lines open, a unit that declares it.</summary>
    public List<(string Namespace, string File, ParsedUnit Unit)> OpenedNamespaces(string path, ParsedUnit unit)
    {
        var result = new List<(string, string, ParsedUnit)>();
        var f = CodeAt(path);
        if (f == null) return result;
        foreach (var ns in f.ImportNames.Where(n => n.Namespace is { Length: > 0 } && f.UnitAt[Math.Min(n.Line, f.UnitAt.Length - 1)] == unit).Select(n => n.Namespace!).Distinct())
            if (HomeOf(f.Rules.Family, ns) is var (file, home)) result.Add((ns, file, home));
        return result;
    }

    private Dictionary<(string Family, string Namespace), (string File, ParsedUnit Unit)>? _homes;

    /// <summary>The first place that declares a namespace.</summary>
    private (string File, ParsedUnit Unit)? HomeOf(string family, string ns)
    {
        if (_homes == null)
        {
            _homes = new();
            foreach (var g in _files.OrderBy(g => g.Path, StringComparer.Ordinal))
            {
                foreach (var (unit, name) in g.NamespaceOf.Where(x => g.Rules.Scopes.Contains(x.Key.Kind)).OrderBy(x => x.Key.StartLine)) _homes.TryAdd((g.Rules.Family, name), (g.Path, unit));
                _homes.TryAdd((g.Rules.Family, g.Namespace), (g.Path, g.Parsed.Root));
            }
        }
        return _homes.TryGetValue((family, ns), out var home) ? home : null;
    }

    /// <summary>
    /// The import lines above a unit that its code relies on: those naming something it uses, and those opening an
    /// outside namespace or file, since nothing tells which code needs them.
    /// </summary>
    public List<int> ImportLines(string path, ParsedUnit unit, ISet<string> namespaces)
    {
        var lines = new List<int>();
        var f = CodeAt(path);
        if (f == null || f.ImportNames.Count == 0 || !f.Ranges.TryGetValue(unit, out var ranges)) return lines;
        var words = new HashSet<string>(f.Rules.Comparer);
        foreach (var (start, end) in ranges) for (var i = start; i < end; i++) if (f.T[i].Kind == TokKind.Word) words.Add(f.T[i].Text);
        foreach (var (line, name, ns) in f.ImportNames)
        {
            var home = f.UnitAt[Math.Min(line, f.UnitAt.Length - 1)];
            var above = false;
            for (var p = unit.Parent; p != null && !above; p = p.Parent) above = p == home;
            if (!above) continue;
            if (name != null ? !words.Contains(name) : ns != null && FamilyOf(f).Namespaces.Contains(ns) && !namespaces.Contains(ns)) continue;
            lines.Add(line);
            foreach (var (from, to) in f.ImportBlocks) if (from <= line && line <= to) { lines.Add(from); lines.Add(to); }
        }
        return lines.Distinct().ToList();
    }

    /// <summary>The types a unit's code comes across: those it names, those holding what it uses, and the types of that.</summary>
    private static HashSet<Symbol> Near(ParsedUnit unit, ILookup<ParsedUnit, Symbol> uses)
    {
        var all = new HashSet<Symbol>();
        void Take(Symbol s)
        {
            if (!all.Add(s) || all.Count > 2000) return;
            foreach (var b in s.Bases) foreach (var o in b.Of) Take(o);
        }
        void Types(Ty? t, int depth)
        {
            if (t == null || depth > 4) return;
            foreach (var o in t.Of) Take(o);
            foreach (var a in t.Args) Types(a, depth + 1);
            Types(t.Result, depth + 1);
        }
        foreach (var s in uses[unit])
        {
            if (s.Role == Role.Type) Take(s);
            for (var o = s.Owner; o != null; o = o.Owner) Take(o);
            Types(s.Type, 0);
            foreach (var p in s.Parameters ?? new List<Parameter>()) Types(p.Declared ?? p.Observed, 0);
        }
        return all;
    }

    /// <summary>The unit's own symbol, the types around it, and their base types.</summary>
    private static HashSet<Symbol> Around(CodeFile f, ParsedUnit unit)
    {
        var all = new HashSet<Symbol>();
        void Take(Symbol s) { if (all.Count < 200 && all.Add(s)) foreach (var b in s.Bases.SelectMany(b => b.Of)) Take(b); }
        for (var u = unit; u != null; u = u.Parent)
            if (f.SymbolOf.TryGetValue(u, out var s)) for (var o = s; o != null; o = o.Owner) Take(o);
        return all;
    }

    internal static readonly HashSet<string> BuiltIn = new("string str String number int long float double bool boolean [] list dict set map slice".Split(' '), StringComparer.Ordinal);

    /// <summary>Whether a link to s leaves no doubt: in "public Color Color" the word could also be the type.</summary>
    internal bool Settles(Symbol s) => s.Role == Role.Type || s.Code.Rules is { Typed: TypePlace.None } or { AssignDeclares: true } || !NamesType(s.Code, s.Name);

    internal bool NamesType(CodeFile f, string name) => FamilyOf(f).Types.ContainsKey(name);

    /// <summary>A type nothing in the project is called: its members are not the project's either. "?" is not known.</summary>
    internal bool IsOutside(CodeFile f, string type)
        => type.Length > 0 && (char.IsUpper(type[0]) || BuiltIn.Contains(type) || f.Rules.Include.Count > 0 && char.IsLetter(type[0]) && type != "auto") && !FamilyOf(f).Types.ContainsKey(type) && !FamilyOf(f).Top.ContainsKey(type) && !f.Imports.ContainsKey(type);

    /// <summary>
    /// Names no sure link explains, with every symbol of the language called that. Code that must not lose a
    /// dependency (cg record) falls back on these.
    /// </summary>
    private void FindLoose(IReadOnlySet<string>? only)
    {
        var uses = Uses.ToLookup(u => u.From, u => u.To);
        foreach (var family in _files.GroupBy(f => f.Rules.Family))
        {
            var named = new Dictionary<string, List<Symbol>>(family.First().Rules.Comparer);
            foreach (var s in Symbols) if (s.Code.Rules.Family == family.Key && s.Name.Length > 0) Put(named, s.Name, s);
            Each(family.Where(f => only == null || only.Contains(f.Path)).ToList(), (f, found) =>
            {
            SettleImports(f);
            foreach (var (unit, ranges) in f.Ranges)
            {
                f.Locals.TryGetValue(unit, out var locals);
                var around = Around(f, unit);
                var self = SelfOf(f, unit);
                var heading = f.Rules.Opens.Contains(unit.Kind) || f.Rules.Scopes.Contains(unit.Kind);
                var near = Near(unit, uses);
                var package = -1;
                var seen = new HashSet<string>(f.Rules.Comparer);
                foreach (var (start, end) in ranges)
                    for (var i = start; i < end && i < f.T.Length; i++)
                    {
                        var t = f.T[i];
                        if (t.NewLine && f.Rules.Package.Contains(t.Text)) package = t.Line;
                        if (t.Kind != TokKind.Word || t.Line == package || t.Text == "_" || f.Settled[i] || f.Declares.Contains(i)) continue;
                        var member = i > 0 && f.Rules.Member.Contains(f.T[i - 1].Text);
                        if (t.Reserved && !member) continue;
                        if (!member && (t.Var || f.Rules.Sigil == null) && locals != null && locals.Contains(t.Text) && (t.Var || !NamesType(f, t.Text))) continue;
                        // { total: 1 }, pay(total = 1): the key belongs to whatever takes it, which has a link of its own.
                        if (!member && f.Rules.Typed != TypePlace.Before && i + 1 < end && f.T[i + 1].Text is ":" or "=" && i > start && f.T[i - 1].Text is "{" or "(" or ",") continue;
                        // function pay(…) of an object made on the spot, { pay(order) { … } }: declares a member, uses none.
                        if (i > start && i + 1 < end && f.T[i + 1].Is("(") && !member && (f.Rules.Functions.Contains(f.T[i - 1].Text) && f.T[i - 1].Kind == TokKind.Word
                            || f.Rules.Declare.Contains("const") && f.T[i - 1].Text is "{" or "," && f.T[i + 1].Match is > 0 and var past && past + 1 < f.T.Length && f.T[past + 1].Is("{"))) continue;
                        if (!named.TryGetValue(t.Text, out var all) || seen.Contains(t.Text)) continue;
                        if (f.Rules.AttributeSuffix != null && IsAttributeName(f.T, i, end) && AttributeNamed(f, unit, self, t.Text, Lookup(f, unit, self, t.Text, false)) is { Certain: true }) continue;
                        if (around.Any(o => o.TypeParameters?.Contains(t.Text) == true)) continue;
                        IEnumerable<Symbol> means = all;
                        if (!member && !t.Var && (Lookup(f, unit, self, t.Text, false) is { } what ? what.Certain || what is { Outside: false, Symbols.Count: 0, Value: { Of.Length: 0 } named1 } && (named1.Module != null || named1.Namespace != null) : f.Rules.BuiltIns.Contains(t.Text)))
                        {
                            // len, String, or a name imported from a library. In a block another object can be self, and may have such a member.
                            if (!f.Rules.OpenBlocks) continue;
                            means = all.Where(s => s.Owner != null && near.Contains(s.Owner));
                        }
                        else if (heading || f.ImportSpans.Any(x => x.Key <= i && i < x.Value)) means = all.Where(s => s.Owner == null);
                        // A name on its own is no member of some other type, unless it sets one: new Order { Total = 3 }, total: 3.
                        else if (!member && !f.Rules.OpenBlocks && !(i + 1 < end && f.T[i + 1].Text is "=" or ":" or "=>")) means = all.Where(s => s.Owner == null || s.Role == Role.Type || !s.Owner.IsUnit || around.Contains(s.Owner));
                        // is { Length: > 0 }: as x.Length
                        else if (!member && f.Rules.NamesParts && i > start && f.T[i - 1].Text is "{" or "," && i + 1 < end && f.T[i + 1].Is(":") && CommonNames.IsLibrary(t.Text)) means = all.Where(s => s.Owner != null && near.Contains(s.Owner));
                        // x.Count: far more often a library's than the project's, so only when the code is near such a type.
                        else if (member && CommonNames.IsLibrary(t.Text)) means = all.Where(s => s.Owner == null || near.Contains(s.Owner));
                        var could = means.Where(s => s.Unit != unit && !s.Units.Contains(unit) && (!t.Var || s.Role == Role.Value && s.Owner == null) && (!f.Rules.Commands || f.Rules.TypeBrackets || s.Code == f || IsSourced(s))).ToList();
                        if (could.Count == 0) continue;
                        seen.Add(t.Text);
                        found.Loose.Add(new LooseName { From = unit, FromFile = f.Path, Line = t.Line, Name = t.Text, Candidates = could });
                    }
            }
            });
        }
    }

    /// <summary>import java.util.Map: an import of the library names nothing of the project.</summary>
    private void SettleImports(CodeFile f)
    {
        var uses = f.ImportUses.ToLookup(x => x.At, x => x.Import);
        foreach (var (from, to) in f.ImportSpans)
        {
            var any = false;
            var all = true;
            for (var i = from; i < to; i++) foreach (var import in uses[i]) { any = true; all &= Resolve(f, import) is { Certain: true } or { Symbols.Count: > 0 }; }
            if (!any && from + 1 < to) all = f.T[from + 1].Kind == TokKind.Word && f.Rules.Library.Contains(f.T[from + 1].Text) && !FamilyOf(f).Namespaces.Contains(f.T[from + 1].Text);
            // using Shop.Catalog; opens a namespace, which nothing in the project is besides that.
            all |= !any && f.Rules.GlobalNames && !f.Rules.Commands && f.Rules.Member.Contains(".") && !f.Rules.Member.Contains("->") && !Enumerable.Range(from, to - from).Any(i => f.T[i].Is("static") || f.T[i].Is("="));
            if (all) for (var i = from; i < to; i++) f.Settled[i] = true;
        }
    }

    /// <summary>self.name = … in a subclass sets the base class's field; it does not declare another.</summary>
    private void DropRepeatedFields()
    {
        var drop = new HashSet<Symbol>();
        foreach (var s in Symbols)
        {
            if (s.IsUnit || s.OnPrototype || s.Kind != "field" || s.Owner == null || !s.Code.Rules.AssignedFields || s.Declared != null) continue;
            if (s.Owner.Bases.Any(b => FindMembers(b, s.Name).Any(m => m.Symbol != s && m.Symbol.Role == Role.Value))) drop.Add(s);
        }
        foreach (var s in drop)
        {
            s.Owner!.Members!.Remove(s.Name);
            foreach (var at in s.Code.Small.Where(x => x.Value == s).Select(x => x.Key).ToList()) s.Code.Small.Remove(at);
        }
        Symbols.RemoveAll(drop.Contains);
    }

    // ---- units and their own text -------------------------------------------------------------------

    private static void Split(CodeFile f)
    {
        var root = f.Parsed.Root;
        f.UnitAt = new ParsedUnit[Math.Max(1, f.Parsed.Length)];
        Array.Fill(f.UnitAt, root);
        void Mark(ParsedUnit u)
        {
            foreach (var c in u.Children)
            {
                if (c.Language != null && c.Language != f.Rules.Language) continue;
                for (var l = Math.Max(0, c.StartLine); l <= c.EndLine && l < f.UnitAt.Length; l++) f.UnitAt[l] = c;
                Mark(c);
            }
        }
        Mark(root);
        var start = 0;
        while (start < f.T.Length)
        {
            var unit = f.UnitAt[Math.Min(f.T[start].Line, f.UnitAt.Length - 1)];
            var end = start + 1;
            while (end < f.T.Length && f.UnitAt[Math.Min(f.T[end].Line, f.UnitAt.Length - 1)] == unit) end++;
            if (!f.Ranges.TryGetValue(unit, out var list)) f.Ranges[unit] = list = new List<(int, int)>();
            list.Add((start, end));
            start = end;
        }
    }

    private static string ReadPackage(CodeFile f)
    {
        var r = f.Rules;
        if (r.Package.Count == 0) return "";
        var all = new List<string>();
        for (var i = 0; i < f.T.Length && i < 400; i++)
        {
            if (f.T[i].Kind != TokKind.Word || !r.Package.Contains(f.T[i].Text) || !(i == 0 || f.T[i].NewLine || f.T[i - 1].Kind == TokKind.End)) continue;
            var names = new List<string>();
            var j = i + 1;
            for (; j < f.T.Length && !f.T[j].NewLine; j++)
            {
                if (f.T[j].Kind == TokKind.Word) names.Add(f.T[j].Text);
                else if (f.T[j].Text is not ("." or "\\" or "::")) break;
            }
            if (names.Count == 0) continue;
            for (var k = i; k < j; k++) f.Declares.Add(k);
            all.AddRange(names);
            // Scala: package scala, then on the next line package xml, is scala.xml
            if (!r.Matches || j < f.T.Length && f.T[j].Is("{")) break;
            i = j - 1;
            if (!(j < f.T.Length && r.Package.Contains(f.T[j].Text) && !(j + 1 < f.T.Length && f.T[j + 1].Is("object")))) break;
        }
        return string.Join(".", all);
    }

    private void Declare(CodeFile f, ParsedUnit parent, Symbol? owner, string ns, List<(CodeFile, ParsedUnit, string, Symbol?)> later)
    {
        f.NamespaceOf[parent] = ns;
        var r = f.Rules;
        foreach (var u in parent.Children)
        {
            if (u.Language != null && u.Language != r.Language) continue;
            if (r.Scopes.Contains(u.Kind))
            {
                var name = string.Join(".", u.Name.Split(r.Qualifiers, StringSplitOptions.RemoveEmptyEntries));
                var inner = ns.Length == 0 ? name : u.Name.Length == 0 ? ns : ns + "." + name;
                if (u.Children.Count > 0) AddNamespace(FamilyOf(f), inner); // not Rust's "mod orders;", which is a file
                Declare(f, u, owner, inner, later);
                continue;
            }
            if (u.Name.StartsWith('(') && !r.Opens.Contains(u.Kind)) { Declare(f, u, owner, ns, later); continue; }
            if (owner != null && r.Hoist.Contains(u.Name)) { Declare(f, u, owner, ns, later); continue; }
            if (r.Opens.Contains(u.Kind)) { later.Add((f, u, ns, owner)); f.NamespaceOf[u] = ns; continue; }
            var qualified = u.Name.IndexOfAny(r.Qualifiers) > 0;
            var receiver = r.Receiver.Count > 0 && !r.Types.Contains(u.Kind) && !r.Values.Contains(u.Kind) && owner == null
                || r.Receiver.Contains("dot") && r.Values.Contains(u.Kind) && owner == null;
            if (qualified && r.Types.Contains(u.Kind) && r.GlobalNames && r.Member.Contains("::") || (qualified || receiver) && !r.Types.Contains(u.Kind)) { later.Add((f, u, ns, owner)); f.NamespaceOf[u] = ns; continue; }
            var s = Add(f, u, u.Name, owner, ns);
            f.NamespaceOf[u] = ns;
            if (u.Children.Count > 0) Declare(f, u, s.Role == Role.Type ? s : owner, ns, later);
        }
        if (ns.Length > 0) AddNamespace(FamilyOf(f), ns);
    }

    private static void AddNamespace(Family family, string ns)
    {
        for (var at = ns.Length; at > 0; at = ns.LastIndexOf('.', at - 1)) family.Namespaces.Add(ns[..at]);
    }

    private Symbol Add(CodeFile f, ParsedUnit u, string name, Symbol? owner, string ns)
    {
        var r = f.Rules;
        var family = FamilyOf(f);
        var qualified = name.LastIndexOfAny(r.Qualifiers);
        if (qualified > 0 && qualified < name.Length - 1)
        {
            // sales.orders, Foo::Bar: the part before the name is a namespace.
            var before = string.Join(".", name[..qualified].Split(r.Qualifiers, StringSplitOptions.RemoveEmptyEntries));
            ns = ns.Length == 0 ? before : ns + "." + before;
            AddNamespace(family, ns);
            name = name[(qualified + 1)..];
        }
        if (name is not ("[]" or "[]=")) name = name.Trim('"', '`', '[', ']');
        var role = r.Types.Contains(u.Kind) || r.Aliases.Contains(u.Kind) || r.Enums.Contains(u.Kind) ? Role.Type : r.Values.Contains(u.Kind) ? Role.Value : Role.Callable;
        var arity = role == Role.Type ? Arity(f, u, name) : 0;
        if (role == Role.Type && owner == null && family.Types.TryGetValue(name, out var same))
        {
            // partial classes, a struct's forward declaration
            var first = same.FirstOrDefault(x => x.Owner == null && x.Namespace == ns && x.Kind == u.Kind && x.Arity == arity && (x.Code == f || r.GlobalNames && ns.Length > 0 || r.GlobalNames && r.AssignedFields));
            if (first != null)
            {
                first.Units.Add(u);
                f.SymbolOf[u] = first;
                return first;
            }
        }
        if (role == Role.Type && r.GlobalNames && owner?.Members != null && owner.Units.Count > 1 && owner.Members.TryGetValue(name, out var parts))
        {
            // partial class Recorder { partial class Session { … } }, in two files
            var first = parts.FirstOrDefault(x => x.Role == Role.Type && x.Kind == u.Kind && x.Arity == arity && x.IsUnit);
            if (first != null)
            {
                first.Units.Add(u);
                f.SymbolOf[u] = first;
                return first;
            }
        }
        var s = new Symbol { Name = name, Kind = u.Kind, Role = role, Unit = u, IsUnit = true, Code = f, Line = u.StartLine, Namespace = ns, IsEnum = r.Enums.Contains(u.Kind), Arity = arity };
        s.Units.Add(u);
        if (u.Kind == "case" && owner is { IsEnum: true }) s.Declared = Ty.Is(owner);
        s.IsConstructor = u.Kind is "constructor" or "init" || r.Constructors.Contains(name) || owner != null && role == Role.Callable && name == owner.Name;
        Register(s, owner);
        f.SymbolOf[u] = s;
        return s;
    }

    private static int Arity(CodeFile f, ParsedUnit u, string name)
    {
        if (!f.Ranges.TryGetValue(u, out var ranges)) return 0;
        var (i, end) = ranges[0];
        for (; i + 1 < end; i++)
        {
            if (f.T[i].Kind != TokKind.Word || f.T[i].Text != name) continue;
            if (!f.T[i + 1].Is(f.Rules.GenericOpen)) return 0;
            var close = f.T[i + 1].Match > 0 ? f.T[i + 1].Match : AngleEnd(f.T, i + 1, end);
            return close < 0 ? 0 : SplitCommas(f.T, i + 2, close).Count;
        }
        return 0;
    }

    /// <summary>Of types that share a name, those written with this many type arguments.</summary>
    internal List<Symbol> ByArity(List<Symbol> found, int count)
    {
        if (found.Count == 0 || !found[0].Code.Rules.TypesByArity) return found;
        if (!found.Any(s => s.Role == Role.Type) || found.Any(s => s.Role == Role.Type && s.Arity == count)) return found.Count < 2 ? found : found.Where(s => s.Role != Role.Type || s.Arity == count).ToList();
        var first = found.First(s => s.Role == Role.Type);
        if (first.Owner != null || !FamilyOf(first.Code).Types.TryGetValue(first.Name, out var all)) return found;
        var fits = all.Where(s => s.Owner == null && s.Namespace == first.Namespace && s.Arity == count).ToList();
        return fits.Count > 0 ? fits : found;
    }

    private void Register(Symbol s, Symbol? owner)
    {
        Symbols.Add(s);
        var family = FamilyOf(s.Code);
        if (owner != null) owner.AddMember(s);
        else
        {
            Put(family.Top, s.Name, s);
            Put(s.Code.Top, s.Name, s);
        }
        if (s.Role == Role.Type) Put(family.Types, s.Name, s);
    }

    /// <summary>A member written away from its type: Rust's impl, Go's methods, C++'s Order::pay, Kotlin's fun Order.pay.</summary>
    private void DeclareElsewhere(CodeFile f, ParsedUnit u, string ns, Symbol? outer, List<(CodeFile, ParsedUnit, string, Symbol?)> later)
    {
        var r = f.Rules;
        if (r.Opens.Contains(u.Kind))
        {
            var target = OpenTarget(f, u, out var baseName);
            var type = target == null ? null : FindDeclared(f, target, ns) ?? Outsider(f, u, target, ns);
            if (type != null)
            {
                f.SymbolOf[u] = type;
                type.Units.Add(u);
                if (baseName != null && FindDeclared(f, baseName, ns) is { } b && b != type) type.Bases.Add(Ty.Is(b));
            }
            foreach (var c in u.Children)
            {
                f.NamespaceOf[c] = ns;
                if (c.Name.StartsWith('(')) continue;
                var m = Add(f, c, c.Name, type, ns);
                if (type is { Kind: "outside" }) { m.ExtensionOf = Ty.Named(type.Name); Put(FamilyOf(f).Extensions, m.Name, m); }
                if (c.Children.Count > 0 && m.Role == Role.Type)
                    foreach (var g in c.Children) { f.NamespaceOf[g] = ns; Add(f, g, g.Name, m, ns); }
            }
            return;
        }
        var cut = u.Name.LastIndexOfAny(r.Qualifiers);
        if (cut > 0 && cut < u.Name.Length - 1)
        {
            var parts = u.Name.Split(r.Qualifiers, StringSplitOptions.RemoveEmptyEntries);
            if (outer != null && r.Self.Contains(parts[0])) { Add(f, u, parts[^1], outer, ns); return; } // def self.create
            var type = parts.Length > 1 ? FindDeclared(f, parts[^2], ns, any: true) : null;
            var added = type != null ? Add(f, u, parts[^1], type, ns) : Add(f, u, u.Name, outer, ns);
            if (added.Role == Role.Type && u.Children.Count > 0) Declare(f, u, added, ns, later); // class Rake::TestCase … end
            return;
        }
        if (r.Receiver.Contains("group") || r.Receiver.Contains("dot"))
        {
            var name = ReceiverType(f, u);
            if (name != null)
            {
                var type = FindDeclared(f, name, ns, any: r.AssignedFields);
                if (type == null && r.AssignedFields) { Add(f, u, u.Name, outer, ns); return; }
                var m = Add(f, u, u.Name, type ?? Outsider(f, u, name, ns), ns);
                if (type == null) { m.ExtensionOf = Ty.Named(name); Put(FamilyOf(f).Extensions, m.Name, m); }
                return;
            }
        }
        Add(f, u, u.Name, outer, ns);
    }

    /// <summary>Stands for a type from outside the project that the project adds members to.</summary>
    private Symbol Outsider(CodeFile f, ParsedUnit u, string name, string ns)
    {
        var family = FamilyOf(f);
        if (family.Extensions.TryGetValue("type " + name, out var known)) return known[0];
        var s = new Symbol { Name = name, Kind = "outside", Role = Role.Type, Unit = u, Code = f, Line = u.StartLine, Namespace = ns };
        Put(family.Extensions, "type " + name, s);
        return s;
    }

    private Symbol? FindDeclared(CodeFile f, string name, string ns, bool any = false)
    {
        var family = FamilyOf(f);
        IEnumerable<Symbol> options = family.Types.TryGetValue(name, out var types) ? types : None;
        if (any && family.Top.TryGetValue(name, out var top)) options = options.Concat(top.Where(t => t.Role == Role.Value));
        return options.OrderByDescending(s => s.Code == f).ThenByDescending(s => s.Namespace == ns).ThenByDescending(s => s.Code.Folder == f.Folder)
            .ThenByDescending(s => Shared(s.Code.Path, f.Path)).FirstOrDefault();
    }

    private static int Shared(string a, string b)
    {
        var n = 0;
        for (var i = 0; i < a.Length && i < b.Length && a[i] == b[i]; i++) if (a[i] is '/' or '\\') n++;
        return n;
    }

    /// <summary>impl Trait for Order, extension Order: Trait, extension (o: Order), extension on Order.</summary>
    private static string? OpenTarget(CodeFile f, ParsedUnit u, out string? trait)
    {
        trait = null;
        if (!f.Ranges.TryGetValue(u, out var ranges)) return null;
        var (i, end) = ranges[0];
        while (i < end && !f.Rules.Opens.Contains(f.T[i].Text) && !f.T[i].Is(u.Kind)) i++;
        i++;
        i = SkipAngles(f, i, end);
        string? first = null, target = null;
        for (; i < end; i++)
        {
            ref var t = ref f.T[i];
            if (t.Is("{") || t.Is("where") || t.Kind == TokKind.End) break;
            if (t.Is("for") || t.Is("on")) { trait = first; first = null; continue; }
            if (t.Is(":")) { if (first != null) break; continue; }
            if (t.Is("(") && first == null && t.Match > i)
            {
                // (o: Order), (Order o)
                for (var k = i + 1; k < t.Match; k++)
                    if (f.T[k].Name && (f.Rules.Typed == TypePlace.After ? f.T[k - 1].Is(":") : k == i + 1)) return f.T[k].Text;
                return null;
            }
            if (t.Name) { if (first == null || f.T[i - 1].Is(".") || f.T[i - 1].Is("::")) first = t.Text; }
            else if (t.Is(f.Rules.GenericOpen)) i = SkipAngles(f, i, end) - 1;
        }
        target = first;
        return target;
    }

    private static int SkipAngles(CodeFile f, int i, int end)
    {
        if (i >= end || !f.T[i].Is(f.Rules.GenericOpen)) return i;
        if (f.T[i].Match > i) return f.T[i].Match + 1;
        var depth = 0;
        for (var k = i; k < end; k++)
        {
            if (f.T[k].Is("<")) depth++;
            else if (f.T[k].Is(">") && --depth == 0) return k + 1;
        }
        return i;
    }

    /// <summary>func (o *Order) Pay → Order; fun Order.pay → Order.</summary>
    private static string? ReceiverType(CodeFile f, ParsedUnit u)
    {
        if (!f.Ranges.TryGetValue(u, out var ranges)) return null;
        var (start, end) = ranges[0];
        if (f.Rules.Receiver.Contains("group"))
        {
            for (var i = start; i < end; i++)
            {
                if (!f.Rules.Functions.Contains(f.T[i].Text)) continue;
                if (i + 1 >= end || !f.T[i + 1].Is("(") || f.T[i + 1].Match < 0) return null;
                string? last = null;
                for (var k = i + 2; k < f.T[i + 1].Match; k++)
                {
                    if (f.T[k].Is("[")) break;
                    if (f.T[k].Name) last = f.T[k].Text;
                }
                return last;
            }
            return null;
        }
        for (var i = start; i < end; i++)
        {
            if (f.T[i].Is("(") && f.Rules.Functions.Count > 0 && i > start && f.T[i - 1].Name || f.T[i].Is("=") || f.T[i].Is("{")) return null;
            if (f.T[i].Kind != TokKind.Word || f.T[i].Text != u.Name || i < 2 || !f.Rules.Member.Contains(f.T[i - 1].Text)) continue;
            var k = i - 2;
            if (f.T[k].Is(">")) { var d = 0; for (; k > start; k--) { if (f.T[k].Is(">")) d++; else if (f.T[k].Is("<") && --d == 0) { k--; break; } } }
            return f.T[k].Name ? f.T[k].Text : null;
        }
        return null;
    }

    private Symbol AddSmall(CodeFile f, ParsedUnit home, string name, Symbol? owner, Role role, int at, string kind)
    {
        if (owner?.Members != null && owner.Members.TryGetValue(name, out var known) && known.FirstOrDefault(k => k.Role == role || !f.Rules.Deref) is { } same) return same;
        var s = new Symbol { Name = name, Kind = kind, Role = role, Unit = home, Code = f, Line = f.T[at].Line, Namespace = f.NamespaceOf.GetValueOrDefault(home, f.Namespace) };
        s.Units.Add(home);
        s.IsConstructor = f.Rules.Constructors.Contains(name);
        s.StandsAt = at;
        f.Small[at] = s;
        Register(s, owner);
        return s;
    }

    private void LinkOverrides()
    {
        foreach (var s in Symbols)
        {
            if (s.Owner == null && s.Role == Role.Callable && s.IsUnit && s.Code.Rules.Dispatch is { } dot)
                // R: total.order is total for an order
                for (var at = s.Name.LastIndexOf(dot, StringComparison.Ordinal); at > 0; at = s.Name.LastIndexOf(dot, at - 1, StringComparison.Ordinal))
                    if (FamilyOf(s.Code).Top.TryGetValue(s.Name[..at], out var general) && general.FirstOrDefault(g => g.Role == Role.Callable && g.Unit != s.Unit && Mentions(g, "UseMethod")) is { } generic)
                    {
                        Uses.Add(new CodeLink { From = s.Unit, FromFile = s.Code.Path, To = generic, Line = s.Line, Sure = true, Why = "overrides or implements it" });
                        break;
                    }
            if (s.Owner == null || s.Role == Role.Type || !s.IsUnit || s.IsConstructor) continue;
            foreach (var b in s.Owner.Bases)
            foreach (var (m, _) in FindMembers(b, s.Name))
                if (m != s && m.Unit != s.Unit)
                    Uses.Add(new CodeLink { From = s.Unit, FromFile = s.Code.Path, To = m, Line = s.Line, Sure = true, Why = "overrides or implements it" });
        }
    }

    // ---- looking names up ---------------------------------------------------------------------------

    /// <summary>The members called <paramref name="name"/> of a type, its aliases and its base types.</summary>
    internal List<(Symbol Symbol, Ty Via)> FindMembers(Ty type, string name)
    {
        var found = new List<(Symbol, Ty)>();
        foreach (var s in type.Of) Search(s, type, name, found, new HashSet<Symbol>());
        return found;
    }

    private static bool Search(Symbol s, Ty via, string name, List<(Symbol, Ty)> into, HashSet<Symbol> seen)
    {
        if (!seen.Add(s) || seen.Count > 60) return false;
        if (s.Members != null && s.Members.TryGetValue(name, out var list))
        {
            var before = into.Count;
            foreach (var m in list) if (SameCase(m, name)) into.Add((m, via));
            if (into.Count > before) return true;
        }
        if (s.AliasOf is { } alias)
        {
            var any = false; // type Step = Paid | Sent: step.kind is of both
            foreach (var a in alias.Of) any |= Search(a, alias, name, into, seen);
            if (any) return true;
        }
        if (s.Offers != null)
            foreach (var at in s.Offers)
                if (at < via.Args.Length && via.Args[at] is { } given)
                    foreach (var o in given.Of) if (Search(o, given, name, into, seen)) return true;
        foreach (var b in s.Bases)
        {
            var bound = b.Args.Length > 0 ? Substitute(b, s, via) ?? b : b;
            foreach (var o in b.Of) if (Search(o, bound, name, into, seen)) return true;
        }
        return false;
    }

    /// <summary>Replaces a generic type's parameters with the arguments the receiver has: T Get() on Repository&lt;Order&gt; gives Order.</summary>
    internal static Ty? Substitute(Ty? t, Symbol? owner, Ty? via, List<string>? own = null, Ty?[]? ownArgs = null, int depth = 0)
    {
        if (t == null || depth > 4) return t;
        if (t.Of.Length == 0 && t.Name != null && t.Args.Length == 0)
        {
            if (own != null && ownArgs != null && own.IndexOf(t.Name) is >= 0 and var k && k < ownArgs.Length && ownArgs[k] != null) return ownArgs[k]!.Instance;
            if (owner?.TypeParameters != null && via != null && owner.TypeParameters.IndexOf(t.Name) is >= 0 and var i && i < via.Args.Length) return via.Args[i]?.Instance;
            return t;
        }
        if (t.Args.Length == 0 && t.Result == null) return t;
        return t with
        {
            Args = t.Args.Select(a => Substitute(a, owner, via, own, ownArgs, depth + 1)).ToArray(),
            Result = Substitute(t.Result, owner, via, own, ownArgs, depth + 1),
        };
    }

    /// <summary>A macro of the project: macros are visible everywhere after they are defined.</summary>
    internal List<Symbol>? Macros(CodeFile f, string name) => FamilyOf(f).Top.TryGetValue(name, out var l) && l.Where(s => s.Kind == "macro").ToList() is { Count: > 0 } hit ? hit : null;

    /// <summary>The table or view called this, in the schema given if there is one.</summary>
    internal Symbol? TableNamed(CodeFile f, string name, string schema)
    {
        if (!FamilyOf(f).Types.TryGetValue(name, out var all)) return null;
        var tables = all.Where(s => s.Owner == null && s.Kind != "schema").ToList();
        return tables.FirstOrDefault(s => schema.Length > 0 && f.Rules.Comparer.Equals(s.Namespace, schema)) ?? tables.FirstOrDefault(s => s.Code == f) ?? tables.FirstOrDefault();
    }

    /// <summary>sales.orders: what the name after a schema's stands for. Null when the first name is not a schema.</summary>
    internal (List<Symbol> Schema, List<Symbol> Named)? InSchema(CodeFile f, string schema, string name)
    {
        var family = FamilyOf(f);
        var schemas = family.Types.TryGetValue(schema, out var kinds) ? kinds.Where(s => s.Kind == "schema").ToList() : new List<Symbol>();
        if (schemas.Count == 0 && !family.Namespaces.Contains(schema)) return null;
        if (!family.Top.TryGetValue(name, out var all)) return (schemas, new List<Symbol>());
        var named = all.Where(s => s.Kind != "schema").ToList();
        var there = named.Where(s => f.Rules.Comparer.Equals(s.Namespace, schema)).ToList();
        // CREATE SCHEMA sales CREATE TABLE orders …: the table does not say where it is
        return (schemas, there.Count > 0 ? there : named.Where(s => s.Namespace.Length == 0).ToList());
    }

    /// <summary>All members in the language family with a name.</summary>
    internal List<Symbol>? MembersNamed(CodeFile f, string name) => FamilyOf(f).Members.GetValueOrDefault(name);

    /// <summary>Extension members called <paramref name="name"/> that apply to a value of this type.</summary>
    internal (List<(Symbol Symbol, Ty? Via)> List, bool Sure)? Extensions(CodeFile f, string name, Ty receiver)
    {
        if (!FamilyOf(f).Extensions.TryGetValue(name, out var all)) return null;
        var own = new HashSet<Symbol>();
        void Up(Symbol s) { if (own.Add(s)) foreach (var b in s.Bases) foreach (var o in b.Of) Up(o); }
        foreach (var s in receiver.Of) Up(s);
        var fits = all.Where(e => e.ExtensionOf is { } on && (on.Of.Any(own.Contains) || on.Of.Length == 0 && on.Name != null
            && (on.Name.TrimStart('?') == receiver.Name?.TrimStart('?') || e.TypeParameters?.Contains(on.Name) == true))).ToList();
        // list.Add(x): the list's own Add comes first when the arguments fit it, which is not known here.
        if (fits.Count > 0) return (fits.Select(s => (s, (Ty?)null)).ToList(), receiver.Of.Length > 0 || !CommonNames.IsCommon(name));
        // List<Order> for an extension of IEnumerable<Order>: a different outside type, so only likely.
        if (receiver.Of.Length > 0 || CommonNames.IsCommon(name)) return null;
        var loose = all.Where(e => e.ExtensionOf is { Of.Length: 0 }).ToList();
        return loose.Count is > 0 and <= 3 ? (loose.Select(s => (s, (Ty?)null)).ToList(), false) : null;
    }

    /// <summary>Names a module offers: its own, then those it passes on.</summary>
    /// <param name="from">The code that names it: two languages can both have a namespace called this, and mean their own.</param>
    internal Found? InModule(Ty module, string name, CodeFile from, HashSet<CodeFile>? seen = null)
    {
        if (module.Namespace != null)
        {
            var own = FamilyOf(from);
            var inner = module.Namespace + "." + name;
            var isSpace = false;
            foreach (var family in own.Platform == null ? new[] { own } : _families.Values.Where(x => x != own && x.Platform == own.Platform).Prepend(own))
            {
                if (family.Top.TryGetValue(name, out var top) && top.Where(s => s.Namespace == module.Namespace).ToList() is { Count: > 0 } hit) return new Found { Symbols = hit, Why = "named by its namespace" };
                isSpace |= family.Namespaces.Contains(inner);
            }
            return isSpace ? new Found { Value = new Ty { Namespace = inner } } : null;
        }
        if (module.Module == null) return null;
        foreach (var f in module.Module)
        {
            // const pay = require('./pay'); module.exports = { pay }: what it holds is what is passed on.
            if (f.Rules.Require.Count > 0 && (seen == null || !seen.Contains(f)) && f.Imports.TryGetValue(name, out var held) && f.Top.TryGetValue(name, out var var1) && var1[0].Role == Role.Value
                && Resolve(f, held) is { Outside: false, Symbols.Count: > 0 } real) return real;
            if (f.Top.TryGetValue(name, out var own)) return new Found { Symbols = own.ToList(), Why = "imported" };
            if (f.Default?.Members != null && f.Default.Members.TryGetValue(name, out var m)) return new Found { Symbols = m.ToList(), Why = "imported" };
        }
        seen ??= new HashSet<CodeFile>();
        foreach (var f in module.Module)
        {
            // A package folder gives out only what it declares; a file can pass on what it imports.
            if (f.Rules.FolderModules || !seen.Add(f)) continue;
            if (f.Imports.TryGetValue(name, out var import) && Resolve(f, import) is { Outside: false } passed && (passed.Symbols.Count > 0 || passed.Value != null)) return passed;
            foreach (var open in f.Opened)
                if (!open.Beside && Resolve(f, open) is { Value: { } inner } && InModule(inner, name, f, seen) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>What a name means in a file, when it is not a local variable.</summary>
    internal Found? Lookup(CodeFile f, ParsedUnit unit, Symbol? self, string name, bool typesOnly)
    {
        var key = (f, unit, self, name, typesOnly);
        if (_lookups.TryGetValue(key, out var known)) return known;
        var found = LookupCore(f, unit, self, name, typesOnly);
        // Many unrelated files in one place (test data) can declare one name over and over.
        if (found is { Symbols.Count: > 8 } && !(found.Symbols.Count <= 30 && found.Symbols[0].Owner is { } one && found.Symbols.All(s => s.Owner == one))) found = new Found { Symbols = found.Symbols.Take(8).ToList(), Value = found.Value, Why = found.Why, Sure = false };
        if (_settled) _lookups.TryAdd(key, found);
        return found;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(CodeFile, ParsedUnit, Symbol?, string, bool), Found?> _lookups = new();

    /// <summary>Every name and base type is known, so an answer will not change.</summary>
    private bool _settled;

    /// <summary>A method that using static Shop.Money; brings in: what is called is never a type, whatever else has the name.</summary>
    internal Found? StaticNamed(CodeFile f, string name)
    {
        foreach (var open in f.Opened)
            if (Resolve(f, open) is { Symbols: [{ Role: Role.Type }, ..] type } && FindMembers(new Ty { Of = type.ToArray() }, name).Select(m => m.Symbol).Where(m => m.Role != Role.Type).ToList() is { Count: > 0 } inner) return new Found { Symbols = inner, Why = "imported" };
        return null;
    }

    private Found? LookupCore(CodeFile f, ParsedUnit unit, Symbol? self, string name, bool typesOnly)
    {
        var r = f.Rules;
        for (var s = self; s != null; s = s.Owner)
        {
            var members = FindMembers(Ty.Is(s), name);
            if (members.Count == 0) continue;
            var usable = members.Select(m => m.Symbol).Where(m => m.Role == Role.Type || r.ImplicitSelf && !typesOnly && !(m.IsConstructor && m.Name == m.Owner?.Name)).Distinct().ToList();
            if (usable.Count > 0) return new Found { Symbols = usable, Why = "member of its own type", Value = null };
        }
        if (!typesOnly && f.Page is { IsComponent: false } page && f == page.Code && OfViews.Contains(name)) return Found.External;
        var family = FamilyOf(f);
        family.Top.TryGetValue(name, out var top);
        IEnumerable<Symbol> options = top ?? None;
        if (typesOnly) options = options.Where(s => s.Role == Role.Type || s.Members != null);
        var list = options as List<Symbol> ?? options.ToList();
        var ns = f.NamespaceOf.GetValueOrDefault(unit, f.Namespace);

        if (list.Count > 0)
        {
            var here = list.Where(s => s.Code == f).ToList();
            if (here.Count > 0)
            {
                if (here.Count > 1)
                {
                    var best = here.Max(s => Within(ns, s.Namespace));
                    here = here.Where(s => Within(ns, s.Namespace) == best).ToList();
                }
                return new Found { Symbols = here, Why = "declared in the same file" };
            }
        }
        if (f.Imports.TryGetValue(name, out var import) && Resolve(f, import) is { } imported)
        {
            if (imported.Outside || imported.Symbols.Count > 0 || imported.Value != null) return imported;
        }
        if (list.Count > 0)
        {
            // Files that name no package are all in the same one.
            var near = list.Where(s => s.Namespace.Length > 0 && Within(ns, s.Namespace) > 0 || r.Package.Count > 0 && ns.Length == 0 && s.Namespace.Length == 0 || r.FolderModules && s.Code.Folder == f.Folder).ToList();
            if (near.Count > 0)
            {
                if (!r.FolderModules)
                {
                    var best = near.Max(s => Within(ns, s.Namespace));
                    near = near.Where(s => Within(ns, s.Namespace) == best).ToList();
                }
                return new Found { Symbols = near, Why = r.FolderModules && ns.Length == 0 ? "declared in the same folder" : "declared in the same namespace" };
            }
        }
        if (r.Commands && !r.TypeBrackets) list = list.Where(IsSourced).ToList();
        var unseen = false;
        foreach (var open in f.Opened)
            if (Resolve(f, open) is { Symbols.Count: > 0 } type && type.Symbols[0].Role == Role.Type)
            {
                // use Token::*, import static orders.Status.*
                var inner = FindMembers(new Ty { Of = type.Symbols.Any(s => s.Kind == "object") ? type.Symbols.Where(s => s.Kind == "object").ToArray() : type.Symbols.ToArray() }, name).Select(m => m.Symbol).Where(m => !typesOnly || m.Role == Role.Type).ToList();
                if (inner.Count > 0) return new Found { Symbols = inner, Why = "imported" };
            }
            else if (Resolve(f, open) is { Value: { } module } && InModule(module, name, f) is { } hit && (!typesOnly || hit.Symbols.Any(s => s.Role == Role.Type) || hit.Value != null))
                return new Found { Symbols = typesOnly ? hit.Symbols.Where(s => s.Role == Role.Type).ToList() : hit.Symbols, Value = hit.Value, Why = "imported" };
        if (list.Count > 0)
        {
            if (list.Count > 1)
            {
                var near = list.Max(s => Shared(s.Code.Path, f.Path));
                var closer = list.Where(s => Shared(s.Code.Path, f.Path) == near).ToList();
                list = closer;
            }
            var places = list.Select(s => (s.Namespace, r.GlobalNames ? "" : s.Code.Path)).Distinct().Count();
            // A name of a namespace that nothing opens here is more likely one from outside that is called the same.
            unseen = r.OpensNames && !list.All(s => Within(ns, s.Namespace) > 0 || s.Code.Page != null && OpensAround(f, s.Namespace));
            if (unseen && SpaceNamed(family, ns, name) is { } first) return first;
            // A shell variable from a file that is not sourced here may just be another script's.
            if (r.Commands && list.All(s => s.Role == Role.Value)) return list.Count == 1 ? new Found { Symbols = list, Sure = r.TypeBrackets, Why = "the project's only one with this name" } : null; // PowerShell has $env: for what comes from elsewhere
            if (r.GlobalNames && (places == 1 || list.All(s => s.Namespace.Length == 0) && list.Count <= 3)) return new Found { Symbols = list, Why = "the project's only one with this name", Sure = places == 1 && !unseen };
        }
        if (!unseen && SpaceNamed(family, ns, name) is { } space) return space;
        // A type nested in another type, used by its short name through a static import or an outer class elsewhere.
        return _settled ? Everywhere(f, name) : null;
    }

    /// <summary>A namespace used by name: Billing.Order, billing::order, sales.orders.</summary>
    private static Found? SpaceNamed(Family family, string ns, string name)
    {
        for (var at = ns; ; at = at.LastIndexOf('.') is > 0 and var dot ? at[..dot] : "")
        {
            var full = at.Length == 0 ? name : at + "." + name;
            if (family.Namespaces.Contains(full)) return new Found { Value = new Ty { Namespace = full } };
            if (at.Length == 0) return null;
        }
    }

    /// <summary>The namespace of a component is worked out from the files around it, and can lack its last part.</summary>
    private static bool OpensAround(CodeFile f, string ns)
        => f.Opened.Any(o => o.Path == null && string.Join('.', o.Names) is var open && (open == ns || open.StartsWith(ns + ".", StringComparison.Ordinal)));

    /// <summary>How much of <paramref name="outer"/> encloses code in namespace <paramref name="ns"/>: its length + 1, or 0.</summary>
    private static int Within(string ns, string outer)
        => outer.Length == 0 ? 1 : ns == outer || ns.StartsWith(outer + ".", StringComparison.Ordinal) ? outer.Length + 1 : 0;

    /// <summary>Rust's crate:: is the lib.rs or main.rs above the file, super:: the file its module is declared in; inside mod tests { } that is the file itself.</summary>
    private CodeFile[] ModuleAbove(CodeFile f, string[] names, string[] path)
    {
        var self = new[] { f };
        if (path.Length == 0 || f.Top.ContainsKey(path[0]) && names[0] != "crate") return self;
        var family = FamilyOf(f);
        CodeFile[] At(string folder, params string[] stems)
            => stems.Select(s => folder.Length > 0 ? folder + "/" + s : s).Select(s => family.ByStem.GetValueOrDefault(s)).FirstOrDefault(x => x != null)?.ToArray() ?? Array.Empty<CodeFile>();
        static string Up(string folder) => folder.LastIndexOf('/') is > 0 and var slash ? folder[..slash] : "";
        if (names[0] == "crate")
            for (var folder = f.Folder; ; folder = Up(folder))
            {
                if (At(folder, "lib", "main") is { Length: > 0 } root) return root;
                if (folder.Length == 0) return self;
            }
        if (names[0] != "super") return self;
        // orders/pay.rs is declared in orders.rs or orders/mod.rs.
        if (At(f.Folder, "mod", "lib", "main") is { Length: > 0 } beside && !beside.Contains(f)) return beside;
        return At(Up(f.Folder), f.Folder[(f.Folder.LastIndexOf('/') + 1)..], "mod", "lib", "main") is { Length: > 0 } above ? above : self;
    }

    internal Found Resolve(CodeFile f, Import import)
    {
        if (import.Resolved != null) return import.Resolved;
        if (import.Busy) return Found.External;
        import.Busy = true;
        try
        {
            var found = ResolveCore(f, import);
            return import.Resolved = ReferenceEquals(found, Found.External) && IsForeign(f, import) ? Foreign(import) : found;
        }
        finally { import.Busy = false; }
    }

    /// <summary>const path = require('path'): the variable holds the library's module.</summary>
    private void BindRequired(CodeFile f)
    {
        if (f.Rules.Require.Count == 0) return;
        foreach (var (name, import) in f.Imports)
            if (f.Top.TryGetValue(name, out var held) && held is [{ Role: Role.Value, Declared: null, Members: null } only] && Resolve(f, import) is { Certain: true } found) only.Declared = found.Value;
    }

    /// <summary>
    /// An import of a module the project does not hold is no proof by itself: "@/orders/pay" can be a short form this
    /// does not know. It is one when the module comes with the language, or nothing in the project is called like any part of it.
    /// </summary>
    private bool IsForeign(CodeFile f, Import import)
    {
        var parts = Parts(import);
        if (parts.Length == 0 || parts[0] is "" or "." or ".." or "crate" or "self" or "super" or "~" or "@") return false;
        if (import.Path != null && FindFiles(f, import.Path).Length > 0) return false;
        if (f.Rules.Library.Contains(parts[0])) return true;
        if (f.Rules.NamesParts && parts.Length > 1) return !FamilyOf(f).Namespaces.Contains(parts[0]) && !FamilyOf(f).Top.ContainsKey(parts[0]);
        HashSet<string>? own;
        lock (_own)
        if (!_own.TryGetValue(f.Rules.Family, out own))
        {
            _own[f.Rules.Family] = own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in _files) if (g.Rules.Family == f.Rules.Family) foreach (var x in g.Stem.Split('/').Concat(g.Folder.Split('/')).Concat(g.Namespace.Split('.'))) own.Add(Plain(x));
            foreach (var s in Symbols) if (s.Code.Rules.Family == f.Rules.Family && (s.Owner == null || s.Role == Role.Type)) { own.Add(Plain(s.Name)); foreach (var x in s.Namespace.Split('.')) own.Add(Plain(x)); }
            own.Remove("");
        }
        return !parts.Any(x => own.Contains(Plain(x)));
    }

    private readonly Dictionary<string, HashSet<string>> _own = new(StringComparer.Ordinal);
    private static string Plain(string name) => name.Trim('@').Replace('-', '_');

    private static string[] Parts(Import import)
    {
        if (import.Path == null) return import.Names;
        var path = import.Path.Replace('\\', '/');
        var colon = path.IndexOf(':');
        if (colon > 1) path = path[(colon + 1)..]; // node:fs, package:http/http.dart
        return path.Split('/');
    }

    /// <summary>What an import of the library stands for: fs, sys.stdout, Map.</summary>
    private static Found Foreign(Import import)
    {
        var parts = Parts(import);
        var name = parts[^1];
        var held = import.Path != null ? import.Member : parts.Length > 1 ? parts[^1] : null;
        if (import.Path == null && held != null) name = parts[^2];
        if (held != null) name = char.IsUpper(held[0]) ? held : name + "." + held;
        return new Found { Outside = true, Certain = true, Value = new Ty { Name = name, Foreign = true, Static = true } };
    }

    /// <summary>What the grammar says a library member (or, without a receiver, a built-in function) gives back.</summary>
    internal static Ty? Given(CodeFile f, Ty? receiver, string name)
    {
        var gives = f.Rules.Gives;
        if (gives.Count == 0) return null;
        string? text;
        if (receiver == null) { if (!gives.TryGetValue(name, out text)) return null; }
        else
        {
            if (gives.TryGetValue("." + name, out text)) return new Ty { Name = text, Foreign = true }; // .getClass=Class: whatever the value is
            if (receiver.Of.Length > 0 || receiver.Name is not { Length: > 0 } on) return null;
            on = CommonNames.Kind(on[(on.LastIndexOf('.') + 1)..].TrimStart('?'));
            if (!gives.TryGetValue(on + "." + name, out text)) return null;
            if (text == "=") return receiver.Instance;
            if (text == "*") return receiver.Element?.Instance;
        }
        var many = 0;
        while (text.EndsWith("[]", StringComparison.Ordinal)) { text = text[..^2]; many++; }
        var type = new Ty { Name = text, Foreign = true };
        for (; many > 0; many--) type = new Ty { Name = "[]", Args = new Ty?[] { type }, Foreign = true };
        return type;
    }

    internal static bool IsLibrary(ResolveRules r, Tok[] t, int i, int end)
        => i + 2 < end && r.Library.Contains(t[i].Text) && r.BuiltIns.Contains(t[i].Text) && r.Member.Contains(t[i + 1].Text) && t[i + 2].Kind == TokKind.Word;

    private static Symbol? SelfOf(CodeFile f, ParsedUnit unit)
    {
        for (var u = unit; u != null; u = u.Parent)
            if (f.SymbolOf.TryGetValue(u, out var s) && (s.Role == Role.Type ? s : s.Owner) is { } self) return self;
        return null;
    }

    private Found ResolveCore(CodeFile f, Import import)
    {
        var family = FamilyOf(f);
        if (import.Path != null)
        {
            var files = FindFiles(f, import.Path);
            if (files.Length == 0) return Found.External;
            var module = new Ty { Module = files };
            if (import.Member != null) return InModule(module, import.Member, f) ?? Found.External;
            var main = files.Length == 1 && !import.Whole ? files[0].Default : null;
            if (main != null) return new Found { Symbols = { main }, Value = main.Role == Role.Value && main.Members == null ? main.Type : null, Why = "imported" };
            return new Found { Value = module, Why = "imported" };
        }

        var names = import.Names;
        // order.py's own folder for a relative import: "." and ".." come first.
        var up = names.TakeWhile(n => n is "." or "crate" or "self" or "super").Count();
        var relative = names.Any(n => n == ".");
        var path = names.Skip(up).ToArray();
        if (path.Length == 0 && !relative) return Found.External;
        if (path.Length > 0 && !relative)
        {
            for (var k = path.Length - 1; k >= 0; k--)
            {
                // names[..k] is a namespace, names[k] a name in it, the rest members of that.
                var ns = string.Join(".", path[..k]);
                if (family.Top.TryGetValue(path[k], out var top))
                {
                    var hit = top.Where(s => s.Namespace.Length > 0 && k > 0 && (s.Namespace == ns || s.Namespace.EndsWith("." + ns, StringComparison.Ordinal))).ToList();
                    if (hit.Count > 0 && Dig(hit, path, k + 1) is { } found) return found;
                }
            }
            var whole = string.Join(".", path);
            if (family.Namespaces.Contains(whole)) return new Found { Value = new Ty { Namespace = whole }, Why = "imported" };
        }
        // Scala's import OrderStatus._: a name of its own package, or of one around it
        if (path.Length > 0 && f.Rules.Matches)
        {
            if (family.Top.TryGetValue(path[0], out var around))
            {
                var near = around.Where(s => Within(f.Namespace, s.Namespace) > 0).ToList();
                var best = near.Count > 0 ? near.Max(s => Within(f.Namespace, s.Namespace)) : 0;
                if (near.Count > 0 && Dig(near.Where(s => Within(f.Namespace, s.Namespace) == best).ToList(), path, 1) is { } nearby) return nearby;
            }
            for (var at = f.Namespace; at.Length > 0; at = at.LastIndexOf('.') is > 0 and var dot ? at[..dot] : "")
                for (var k = path.Length; k > 0; k--)
                {
                    var full = at + "." + string.Join(".", path[..k]);
                    if (!family.Namespaces.Contains(full)) continue;
                    if (k == path.Length) return new Found { Value = new Ty { Namespace = full }, Why = "imported" };
                    if (family.Top.TryGetValue(path[k], out var there) && there.Where(s => s.Namespace == full).ToList() is { Count: > 0 } inside && Dig(inside, path, k + 1) is { } deep) return deep;
                }
        }
        // Files as modules: a.b.c is a/b/c, or c in a/b.
        for (var k = path.Length; k >= 0; k--)
        {
            CodeFile[] files;
            if (relative)
            {
                var folder = f.Stem.Length == f.Folder.Length && f.Stem == f.Folder ? f.Folder : f.Folder;
                for (var u = 1; u < up; u++) folder = folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : "";
                var stem = string.Join("/", new[] { folder }.Concat(path[..k]).Where(x => x.Length > 0));
                files = family.ByStem.TryGetValue(stem, out var exact) ? exact.ToArray() : Array.Empty<CodeFile>();
            }
            else files = k == 0 ? (up > 0 ? ModuleAbove(f, names, path) : Array.Empty<CodeFile>()) : ByStemSuffix(family, f, string.Join("/", path[..k]));
            if (files.Length == 0) continue;
            var module = new Ty { Module = files };
            if (k == path.Length) return new Found { Value = module, Why = "imported" };
            if (InModule(module, path[k], f) is { } inner)
            {
                if (k + 1 == path.Length) return new Found { Symbols = inner.Symbols, Value = inner.Value, Why = "imported", Outside = inner.Outside };
                if (Dig(inner.Symbols, path, k + 1) is { } deep) return deep;
            }
            if (k > 0) return Found.External;
        }
        // A single type given by name with no namespace in the project (Rust's use Order::*).
        if (path.Length > 0 && f.Top.TryGetValue(path[0], out var own) && Dig(own, path, 1) is { } dug) return dug;

        return Found.External;
    }

    private Found? Dig(List<Symbol> from, string[] path, int k)
    {
        for (; k < path.Length; k++)
        {
            from = from.SelectMany(s => FindMembers(Ty.Is(s), path[k]).Select(m => m.Symbol)).Distinct().ToList();
            if (from.Count == 0) return null;
        }
        return new Found { Symbols = from, Why = "imported" };
    }

    private static CodeFile[] ByStemSuffix(Family family, CodeFile from, string stem)
    {
        var last = stem[(stem.LastIndexOf('/') + 1)..];
        if (!family.ByStemEnd.TryGetValue(last, out var files)) return Array.Empty<CodeFile>();
        var hits = files.Where(x => x != from && (x.Stem.Equals(stem, StringComparison.OrdinalIgnoreCase) || x.Stem.EndsWith("/" + stem, StringComparison.OrdinalIgnoreCase))).ToList();
        if (hits.Count <= 1) return hits.ToArray();
        var near = hits.Max(h => Shared(h.Path, from.Path));
        return hits.Where(h => Shared(h.Path, from.Path) == near).Take(4).ToArray();
    }

    private readonly Dictionary<string, HashSet<string>> _prefixes = new(StringComparer.Ordinal);

    /// <summary>
    /// "text/scanner" is not the project's go/scanner: what stands before the folder must be the module name, and the
    /// module name is what most imports that fit a folder start with.
    /// </summary>
    private bool SameModule(CodeFile f, string path, string folder)
    {
        HashSet<string>? names;
        lock (_prefixes)
        if (!_prefixes.TryGetValue(f.Rules.Family, out names))
        {
            var folders = FamilyOf(f).ByFolder;
            string? Before(string p)
            {
                for (var rest = p; ;)
                {
                    if (folders.ContainsKey(rest)) return p[..^rest.Length];
                    var slash = rest.IndexOf('/');
                    if (slash < 0) return null;
                    rest = rest[(slash + 1)..];
                }
            }
            var counts = _files.Where(x => x.Rules.Family == f.Rules.Family).SelectMany(x => x.Imports.Values.Concat(x.Opened)).Where(x => x.Path != null)
                .Select(x => Before(x.Path!)).OfType<string>().GroupBy(x => x).Select(g => (g.Key, N: g.Count())).ToList();
            var most = counts.Count == 0 ? 0 : counts.Max(c => c.N);
            _prefixes[f.Rules.Family] = names = counts.Where(c => c.N * 5 >= most).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        }
        return names.Count == 0 || names.Contains(path[..^folder.Length]);
    }

    private CodeFile[] FindFiles(CodeFile f, string path)
    {
        var family = FamilyOf(f);
        path = path.Replace('\\', '/');
        var colon = path.IndexOf(':');
        if (colon > 1) path = path[(colon + 1)..];
        if (f.Rules.FolderModules)
        {
            // An import names a folder; the project's own prefix (its module name) is dropped until a folder fits.
            for (var p = path; ;)
            {
                if (family.ByFolder.TryGetValue(p, out var folder) && SameModule(f, path, p)) return folder.ToArray();
                var at = family.ByFolder.Keys.FirstOrDefault(k => k.EndsWith("/" + p, StringComparison.OrdinalIgnoreCase));
                if (at != null && SameModule(f, path, p)) return family.ByFolder[at].ToArray();
                var slash = p.IndexOf('/');
                if (slash < 0) return Array.Empty<CodeFile>();
                if (!path[..Math.Max(0, path.IndexOf('/'))].Contains('.') && p != path) return Array.Empty<CodeFile>();
                p = p[(slash + 1)..];
            }
        }
        var full = Normalise((f.Folder.Length > 0 ? f.Folder + "/" : "") + path);
        if (Exact(full) is { } exact) return new[] { exact };
        if (path.StartsWith('.') || f.Rules.FileModules && f.Rules.Require.Count > 0 && f.Rules.Declare.Contains("const"))
        {
            if (!path.StartsWith('.') && FindByName(f, path, Exact) is { } named) return new[] { named };
            // JavaScript: a bare name is a package; "@/x" and "~/x" are the project's root by custom.
            if (!path.StartsWith("@/", StringComparison.Ordinal) && !path.StartsWith("~/", StringComparison.Ordinal)) return Array.Empty<CodeFile>();
            path = path[2..];
        }
        var dotted = path.Contains('/') ? path : family.ByPath.ContainsKey(path) || path.Contains('/') ? path : path;
        var stem = StripExtension(family, dotted);
        for (var p = stem; ;)
        {
            var hits = ByStemSuffix(family, f, p.TrimStart('/'));
            if (hits.Length > 0) return path.Contains('.') && !path.Contains('/') || hits.Length == 1 ? hits : new[] { hits[0] };
            var slash = p.IndexOf('/');
            if (slash < 0) break;
            p = p[(slash + 1)..];
        }
        // Lua and others write folders with dots: require "billing.order".
        if (!path.Contains('/') && path.Contains('.')) return ByStemSuffix(family, f, path.Replace('.', '/'));
        return Array.Empty<CodeFile>();

        CodeFile? Exact(string p)
        {
            if (family.ByPath.TryGetValue(p, out var hit)) return hit;
            if (family.ByStem.TryGetValue(p, out var stems)) return stems[0];
            var bare = StripExtension(family, p);
            return bare != p && family.ByStem.TryGetValue(bare, out var again) ? again[0] : null;
        }
    }

    private static string StripExtension(Family family, string p)
    {
        var dot = p.LastIndexOf('.');
        return dot > p.LastIndexOf('/') && dot > 0 && family.FileEndings.Contains(p[dot..]) ? p[..dot] : p;
    }

    private static string Normalise(string p)
    {
        var parts = new List<string>();
        foreach (var x in p.Split('/'))
        {
            if (x is "" or ".") continue;
            if (x == ".." && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else parts.Add(x);
        }
        return string.Join("/", parts);
    }

    [GeneratedRegex("[\"<]([^\">]+)[\">]")]
    private static partial Regex QuotedPath();
}

/// <summary>
/// Member names so common in standard libraries that "the project has just one member with this name" says
/// little: a call to one of these on an unknown value is left alone. Also what they do to a collection.
/// </summary>
internal static class CommonNames
{
    private static readonly HashSet<string> Words = new((
        "add addall append apply args at average begin bind body build call capacity catch ceil charat clear clone close cmp code collect commit compare compareto concat " +
        "connect contains containskey copy count create data debug default delete dequeue description destroy dispose distinct done each emit empty encode decode end endswith enqueue " +
        "entries equals error execute exists exit extend fail file filter finally find first flatmap floor flush foreach format from get getattribute getvalue group groupby " +
        "has hash hashcode header headers id includes index indexof info init insert invoke is isempty items iter iterator join key keys kind last length len limit line lines list listen load local lock log lower " +
        "main map match max merge message min mode mkdir name new next now off on once one open options orelse out output parent parse path peek pop position post prepend print println " +
        "push put query range read readline ready receive reduce release remove removeall render replace request reset resolve response result return reverse root round run save " +
        "search select self send set setvalue shift show size skip sleep slice some sort sorted source splice split start startswith state status stop store str strip sub substring sum swap " +
        "any take tap test text then throw time title to toarray tolist tolower tostring toupper trim type union unlock unshift unwrap update upper url use user val validate value values view wait warn width where with wrap write writeline writeln xor zip")
        .Split(' '), StringComparer.Ordinal);

    private static readonly HashSet<string> Same = new((
        "where filter filternot orderby orderbydescending thenby thenbydescending order sort sortby sortwith sorted sortedby sortedwith sortedbydescending skip take skipwhile takewhile drop dropwhile dropright takeright reverse reversed distinct distinctby uniq concat " +
        "tolist toarray tovector tohashset toset tomutablelist tomutableset toseq iter intoiter itermut stream parallelstream asenumerable asqueryable asreadonly asparallel asnotracking asasyncenumerable union except intersect " +
        "append prepend limit clone cloned copied slice values valuecollection elements shuffled shuffle compact flat asref asmut asderef rev peekable collect chars also apply tap configureawait " +
        "toimmutablelist toimmutablearray filternotnull onEach include theninclude select! reject compactmap! view all ok each unique astuple plus minus subset tail defaultifempty").Split(' '), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> One = new((
        "first last head single singleordefault firstordefault lastordefault elementat get pop shift peek dequeue find findfirst findlast findany min max minby maxby minbykey maxbykey next previous nextelement value result unwrap expect orelse orelsethrow orelseget " +
        "unwrapor unwrapordefault unwraporelse getorelse getornull getordefault getvalueordefault getorthrow at sample random borrow borrowmut lock read write headoption lastoption firstornull lastornull minornull maxornull minbyornull maxbyornull singleornull removeat removefirst removelast popfirst poplast " +
        "getvalue await join block then readany deref lastorfirst elementatordefault detect fetch dig getorinsert getoradd entry orinsert orinsertwith load current item removelastornull firstorfail").Split(' '), StringComparer.Ordinal);

    private static readonly HashSet<string> Mapped = new("select map flatmap selectmany mapnotnull transform compactmap filtermap collect mapvalues let run with andthen thenapply thencompose mapindexed associatewith fold flatmaplatest pluck".Split(' '), StringComparer.Ordinal);

    /// <summary>Functions that hand back the collection they are given.</summary>
    private static readonly HashSet<string> Through = new("ipairs pairs enumerate list sorted iter reversed tuple set aiter next filter arraytolist arrayvalues arrayfilter arrayreverse iteratortoarray cast some ok just of unwrap rev unique".Split(' '), StringComparer.Ordinal);

    private static string Key(string name) => name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant().TrimEnd('!', '?');
    private static string Bare(string key) => key.EndsWith("async", StringComparison.Ordinal) && key.Length > 5 ? key[..^5] : key;

    // Common, but as likely the project's own: an unknown x.Save() may well be Order.Save.
    private static readonly HashSet<string> Domain = new((
        "build call commit connect create delete destroy execute fail info init invoke load log open order parse post process render request reset resolve run save search send start stop test update validate view").Split(' '), StringComparer.Ordinal);

    /// <summary>A member that is far more often a library's (Count, Trim, First) than the project's.</summary>
    public static bool IsLibrary(string name) => IsCommon(name) && !Domain.Contains(Key(name));

    /// <summary>What well-known outside base types ask for, so a type with one of those needs it.</summary>
    public static bool IsPromised(string name) => Promised.Contains(Key(name));

    private static readonly HashSet<string> Promised = new("getenumerator movenext current dispose disposeasync compareto compare equals gethashcode hashcode tostring iterator hasnext next close run call accept apply".Split(' '), StringComparer.Ordinal);

    public static bool IsCommon(string name) => Words.Contains(Key(name)) || Same.Contains(Key(name)) || One.Contains(Bare(Key(name))) || Mapped.Contains(Key(name));

    /// <summary>One name for the kinds of value every language has: its text, and its lists.</summary>
    public static string Kind(string type) => type switch
    {
        "str" or "String" or "string" => "string",
        "Array" or "List" or "list" or "ArrayList" or "Vec" or "Seq" or "MutableList" or "[]" => "[]",
        _ => type,
    };

    private static readonly HashSet<string> Collections = new((
        "add addall addrange remove removeall removeat clear contains containskey containsvalue count size isempty length get set put push pop insert indexof lastindexof foreach any all iterator hasnext join getordefault trygetvalue " +
        "putifabsent computeifabsent keyset entryset values keys tolist toarray tostring gethashcode hashcode getenumerator sort reverse first last getname").Split(' '), StringComparer.Ordinal);

    /// <summary>What every library's collections offer: on a list of orders, Add is the list's and not the order's.</summary>
    public static bool OfCollections(string name) => Collections.Contains(Key(name));
    public static bool KeepsType(string name) => Same.Contains(Bare(Key(name)));
    public static bool TakesOne(string name) => One.Contains(Bare(Key(name)));
    public static bool Maps(string name) => Mapped.Contains(Bare(Key(name)));
    public static bool PassesThrough(string name) => Through.Contains(Key(name));

    /// <summary>Some(order), Ok(order), Err(why): what a pattern takes out of the library's wrappers.</summary>
    public static bool Holds(string name) => name is "Some" or "Ok" or "Err" or "Just" or "Box";

    public static bool IsTask(Ty type) => type is { Of.Length: 0, Name: "Task" or "ValueTask" };

    /// <summary>Kotlin's let, also…: the block gets the value itself.</summary>
    public static bool GivesItself(string name) => name is "let" or "also" or "apply" or "run" or "tap" or "takeIf" or "takeUnless" or "with" or "then";
}
