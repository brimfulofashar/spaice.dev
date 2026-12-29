using ChangeGraph.Syntax;

namespace ChangeGraph.Resolve;

/// <summary>A hash that the same things give in every run.</summary>
internal struct Mix()
{
    private const ulong Prime = 1099511628211;
    public ulong Value { get; private set; } = 14695981039346656037;
    public void Add(ulong x) { for (var i = 0; i < 64; i += 16) Value = (Value ^ (x >> i & 0xffff)) * Prime; }
    public void Add(int x) => Add((ulong)(uint)x);
    public void Add(bool x) => Value = (Value ^ (x ? 3UL : 5UL)) * Prime;
    public void Add(string? s)
    {
        if (s == null) { Value = (Value ^ 0x1ffff) * Prime; return; }
        foreach (var c in s) Value = (Value ^ c) * Prime;
        Value = (Value ^ 0x10000) * Prime;
    }
}

/// <summary>What a declared name is to other code, in a few numbers.</summary>
/// <param name="Key">Which one it is: the same name in the same file.</param>
/// <param name="Says">Stands for all that is known of it without reading any bodies: its types, what it builds on, what is written before its body.</param>
/// <param name="Owner">Where the type that it is a member of stands in the list, or -1.</param>
internal readonly record struct Standing(ulong Key, ulong Says, string Name, int Owner, Standing.Kinds Kind)
{
    [Flags] public enum Kinds : byte { None = 0, NamesOwner = 1, MakesOwner = 2, Told = 4 }
}

/// <summary>What one file has in scope, and what is in it when it is read as a whole.</summary>
internal readonly record struct FileStanding(string Path, int Nth, bool Told, ulong Says);

// Which files an edit can be of concern to: how code comes across what is another than it was.
internal sealed partial class Project
{
    /// <summary>The files whose code others cannot be told apart from: what is learned in them is not kept.</summary>
    internal bool IsTold(CodeFile f) => IsTold(f.Rules.Family);
    internal IReadOnlyList<CodeFile> CodeFiles => _files;

    private readonly Dictionary<CodeFile, int> _nth = new();

    /// <summary>Which of the languages in one file it is.</summary>
    internal int Nth(CodeFile f) => _nth.GetValueOrDefault(f);

    private void Count()
    {
        foreach (var g in _files.GroupBy(x => x.Path)) { var n = 0; foreach (var x in g) _nth[x] = n++; }
    }

    private Dictionary<Symbol, ulong>? _keys;

    /// <summary>Of each declared symbol, which one it is.</summary>
    internal Dictionary<Symbol, ulong> Keys
    {
        get
        {
            if (_keys != null) return _keys;
            var keys = new Dictionary<Symbol, ulong>(ReferenceEqualityComparer.Instance);
            var seen = new Dictionary<ulong, int>();
            foreach (var s in Symbols.Take(Declared))
            {
                var key = KeyOf(s);
                seen[key] = seen.TryGetValue(key, out var n) ? n + 1 : 0;
                var one = new Mix();
                one.Add(key);
                one.Add(n + (seen[key] > 0 ? 1 : 0));
                keys[s] = one.Value;
            }
            return _keys = keys;
        }
    }

    private static ulong KeyOf(Symbol s)
    {
        var m = new Mix();
        m.Add(s.File);
        m.Add(s.Kind);
        m.Add(s.Code.Rules?.Family);
        for (var o = s; o != null; o = o.Owner) m.Add(o.Name);
        return m.Value;
    }

    private void Tell(ref Mix m, Symbol s) => m.Add(Keys.TryGetValue(s, out var key) ? key : KeyOf(s));

    private void Tell(ref Mix m, Ty? t, int depth = 0)
    {
        if (t == null || depth > 9) { m.Add(false); return; }
        m.Add((t.Static ? 1 : 0) | (t.Soft ? 2 : 0) | (t.Own ? 4 : 0) | (t.Foreign ? 8 : 0) | (t.Exact ? 16 : 0) | (t.Pointer ? 32 : 0));
        m.Add(t.Name);
        m.Add(t.Namespace);
        m.Add(t.Of.Length);
        foreach (var s in t.Of) Tell(ref m, s);
        m.Add(t.Module?.Length ?? -1);
        foreach (var f in t.Module ?? []) m.Add(f.Path);
        m.Add(t.Args.Length);
        foreach (var a in t.Args) Tell(ref m, a, depth + 1);
        Tell(ref m, t.Result, depth + 1);
    }

    /// <summary>The types that were learned of a symbol and its parameters.</summary>
    internal ulong LearnedOf(Symbol s)
    {
        var m = new Mix();
        Tell(ref m, s.Observed);
        foreach (var p in s.Parameters ?? []) Tell(ref m, p.Observed);
        return m.Value;
    }

    // Looked for by code that does not name them: what a loop goes over, what an index or a call on a value gives.
    private static readonly HashSet<string> Unsaid = new(("makeIterator __iter__ iterator GetEnumerator GetAsyncEnumerator iter into_iter Iterator next __next__ hasNext Current current MoveNext subscript get set this item Item " +
        "invoke Invoke apply unapply unapplySeq update call Deconstruct Dispose DisposeAsync Add deref index callAsFunction").Split(' '), StringComparer.Ordinal);

    private static bool IsUnsaid(Symbol s) => Unsaid.Contains(s.Name) || s.Name.StartsWith("component", StringComparison.Ordinal) || !s.Name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$' or '@');

    /// <summary>All declared names, as others see them.</summary>
    /// <param name="faceOf">What can be seen of a unit from outside (Shown.Face).</param>
    internal Standing[] Standings(IReadOnlyDictionary<ParsedUnit, ulong> faceOf)
    {
        var all = Symbols.Take(Declared).ToArray();
        var at = new Dictionary<Symbol, int>(ReferenceEqualityComparer.Instance);
        foreach (var s in all) at[s] = at.Count;
        var keys = Keys;
        var result = new Standing[all.Length];
        Parallel.For(0, all.Length, i =>
        {
            var s = all[i];
            var m = new Mix();
            m.Add((int)s.Role | (s.IsUnit ? 4 : 0) | (s.IsEnum ? 8 : 0) | (s.IsConstructor ? 16 : 0) | (s.Inner ? 32 : 0) | (s.OutsideBase ? 64 : 0) | (s.OnPrototype ? 128 : 0) | (s.Getter ? 256 : 0) | (s.Setter ? 512 : 0) | (s.Open ? 1024 : 0));
            m.Add(s.Arity);
            m.Add(s.Namespace);
            m.Add(s.ReceiverName);
            if (s.Owner != null) Tell(ref m, s.Owner);
            foreach (var p in s.TypeParameters ?? []) m.Add(p);
            foreach (var o in s.Offers ?? []) m.Add(o);
            m.Add(s.Parameters?.Count ?? -1);
            foreach (var p in s.Parameters ?? []) { m.Add(p.Name); m.Add(p.Label); m.Add(p.Optional); m.Add(p.Rest); Tell(ref m, p.Declared); }
            Tell(ref m, s.Declared);
            Tell(ref m, s.AliasOf);
            Tell(ref m, s.ExtensionOf);
            m.Add(s.Bases.Count);
            foreach (var b in s.Bases) Tell(ref m, b);
            m.Add(s.Units.Count);
            // What is written in a page is told by its members and the types above.
            foreach (var u in s.Units) if (u.Parent != null && faceOf.TryGetValue(u, out var face)) m.Add(face);
            var kind = IsTold(s.Code.Rules.Family) ? Standing.Kinds.Told : 0;
            if (s.IsConstructor || s.Role == Role.Value && !MadeByName(s)) kind |= Standing.Kinds.NamesOwner;
            if (MakesOwner(s)) kind |= Standing.Kinds.MakesOwner;
            result[i] = new Standing(keys[s], m.Value, s.Name, s.Owner != null && at.TryGetValue(s.Owner, out var owner) ? owner : -1, kind);
        });
        return result;
    }

    /// <summary>new Order { Total = 1 } says which member it sets; Order{1} and Order(1) do not.</summary>
    private static bool MadeByName(Symbol s) => s.Code.Rules.Family is "csharp" or "java" or "kotlin" or "scala" or "dart";

    /// <summary>With another member like this one, a type fits elsewhere, or gives something else to code that names neither.</summary>
    private static bool MakesOwner(Symbol s)
        => s.Owner is { Role: Role.Type } && (s.Code.Rules.Structural.Count > 0 || s.IsConstructor || s.Kind.Contains("operator", StringComparison.Ordinal) || IsUnsaid(s));

    /// <summary>What each file has in scope: its namespace, and what its imports and those made for it lead to.</summary>
    internal List<FileStanding> FileStandings()
    {
        _ = Keys;
        return _files.AsParallel().AsOrdered().Select(f =>
        {
            var m = new Mix();
            m.Add(f.Rules.Family);
            m.Add(f.Namespace);
            foreach (var (name, import) in f.Imports.OrderBy(i => i.Key, StringComparer.Ordinal)) { m.Add(name); Tell(ref m, import); }
            m.Add(f.Opened.Count);
            foreach (var import in f.Opened) Tell(ref m, import);
            // The values of attributes are code or text, depending on the component that gets them.
            var told = IsTold(f);
            if (f.Page != null || !told) foreach (var t in f.T) { m.Add(t.Text); m.Add((int)t.Kind | (t.NewLine ? 8 : 0)); }
            if (f.Page == null && !told) foreach (var t in f.T) m.Add(t.Line);
            return new FileStanding(f.Path, Nth(f), told, m.Value);
        }).ToList();
    }

    private void Tell(ref Mix m, Import import)
    {
        m.Add(import.Path);
        m.Add(import.Member);
        foreach (var n in import.Names) m.Add(n);
        m.Add((import.Whole ? 1 : 0) | (import.Default ? 2 : 0) | (import.Beside ? 4 : 0));
        if (import.Resolved is not { } to) return;
        m.Add((to.Outside ? 1 : 0) | (to.Certain ? 2 : 0) | (to.Sure ? 4 : 0));
        m.Add(to.Symbols.Count);
        foreach (var s in to.Symbols) Tell(ref m, s);
        Tell(ref m, to.Value);
    }

    /// <summary>The namespaces of the project, each with its languages.</summary>
    internal string[] Spaces() => _families.SelectMany(f => f.Value.Namespaces.Select(n => f.Key + " " + n)).Order(StringComparer.Ordinal).ToArray();

    /// <summary>What an edit changed for other code.</summary>
    internal sealed class Reach
    {
        /// <summary>The names by which code comes across something that is not what it was.</summary>
        public HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<Symbol> Touched = new(ReferenceEqualityComparer.Instance);
        public HashSet<Symbol> Types = new(ReferenceEqualityComparer.Instance);

        /// <summary>The files where some link or type can be another now.</summary>
        public HashSet<string> Files = new(StringComparer.Ordinal);

        /// <summary>Those among them whose imports lead elsewhere: all of their code counts.</summary>
        public HashSet<string> Moved = new(StringComparer.Ordinal);

        public bool Says(string word) => Names.Contains(word) || word.Length > 0 && Array.IndexOf(Quotes, word[0]) >= 0 && Names.Contains(word.Trim(Quotes));
    }

    /// <summary>
    /// Compares what is declared with what was, and follows it to the code that can come across it. Null when that cannot be
    /// said, with the reason.
    /// </summary>
    /// <param name="edited">The files that were edited or added.</param>
    /// <param name="learned">Symbols with other learned types than before.</param>
    /// <param name="whole">The files whose code is all there; of the others is not said whether it says a name.</param>
    internal Reach? ReachOf(Standing[] was, Standing[] now, List<FileStanding> filesWere, List<FileStanding> filesAre, string[] spacesWere, string[] spacesAre, IEnumerable<string> edited, IEnumerable<Symbol> learned, IReadOnlySet<string> whole, out string why)
    {
        why = "";
        var r = new Reach();
        var known = new Dictionary<ulong, int>(was.Length);
        for (var i = 0; i < was.Length; i++) known[was[i].Key] = i;
        var here = new Dictionary<ulong, int>(now.Length);
        var untold = _families.Where(f => !IsTold(f.Key)).ToList();
        bool Mate(string family) => _families[family].Platform is { } platform && untold.Any(o => o.Value.Platform == platform);
        foreach (var s in learned) r.Touched.Add(s);
        for (var i = 0; i < now.Length; i++)
        {
            here[now[i].Key] = i;
            var before = known.TryGetValue(now[i].Key, out var k) ? was[k] : default;
            if (before.Key == now[i].Key && before.Says == now[i].Says) continue;
            var s = Symbols[i];
            if (!IsTold(s.Code.Rules.Family) || Mate(s.Code.Rules.Family)) { why = "names that code read as a whole can see"; return null; }
            r.Touched.Add(s);
        }
        var owners = new List<Symbol>();
        foreach (var s in was)
        {
            if (here.ContainsKey(s.Key)) continue;
            if ((s.Kind & Standing.Kinds.Told) == 0 || untold.Any(u => u.Value.Platform != null)) { why = "names that code read as a whole can see"; return null; }
            r.Names.Add(s.Name);
            if (s.Owner < 0) continue;
            if ((s.Kind & Standing.Kinds.NamesOwner) != 0) r.Names.Add(was[s.Owner].Name);
            if ((s.Kind & Standing.Kinds.MakesOwner) != 0 && here.TryGetValue(was[s.Owner].Key, out var o)) owners.Add(Symbols[o]);
        }
        foreach (var s in r.Touched) if (s.Owner != null && MakesOwner(s)) owners.Add(s.Owner);
        foreach (var space in spacesWere.Except(spacesAre).Concat(spacesAre.Except(spacesWere))) r.Names.UnionWith(space[(space.IndexOf(' ') + 1)..].Split('.'));
        if (r.Touched.Count > 0 || owners.Count > 0) r.Names.UnionWith(About(r.Touched, owners, r.Types, linksOnly: true));
        foreach (var suffix in _files.Select(f => f.Rules.AttributeSuffix).OfType<string>().Distinct())
            foreach (var n in r.Names.Where(n => n.Length > suffix.Length && n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToList()) r.Names.Add(n[..^suffix.Length]);

        var stood = new Dictionary<(string, int), FileStanding>();
        foreach (var f in filesWere) stood[(f.Path, f.Nth)] = f;
        if (!filesWere.Where(f => !f.Told).SequenceEqual(filesAre.Where(f => !f.Told))) { why = "a file that is read as a whole"; return null; }
        var others = new HashSet<CodeFile>();
        for (var i = 0; i < filesAre.Count; i++)
            if (!stood.TryGetValue((filesAre[i].Path, filesAre[i].Nth), out var f) || f != filesAre[i]) others.Add(_files[i]);
        // What a file takes in, it can pass on.
        for (var before = 0; others.Count > before; )
        {
            before = others.Count;
            foreach (var f in _files)
                if (!others.Contains(f) && IsTold(f) && f.Imports.Values.Concat(f.Opened).Any(i => i.Resolved?.Value?.Module?.Any(others.Contains) == true)) others.Add(f);
        }
        foreach (var f in others) r.Moved.Add(f.Path);
        r.Files.UnionWith(r.Moved);
        r.Files.UnionWith(edited);
        // global using Total = Shop.Order: the code says Total.
        foreach (var f in _files.AsParallel().Where(f => IsTold(f) && whole.Contains(f.Path) && !r.Files.Contains(f.Path)
                     && (Mentions(f, 0, f.T.Length, r.Names) || f.Imports.Values.Any(i => i.Member != null && r.Names.Contains(i.Member) || i.Resolved?.Symbols.Any(s => r.Touched.Contains(s) || r.Types.Contains(s)) == true))).ToList())
            r.Files.Add(f.Path);
        return r;
    }

    private static readonly char[] Quotes = "\"'`[]@$".ToCharArray();

    internal static bool Mentions(CodeFile f, int start, int end, HashSet<string> names)
    {
        if (names.Count == 0) return false;
        for (var i = start; i < end; i++)
        {
            ref var t = ref f.T[i];
            if (t.Kind == TokKind.Punct || t.Text.Length == 0) continue;
            if (names.Contains(t.Text) || Array.IndexOf(Quotes, t.Text[0]) >= 0 && names.Contains(t.Text.Trim(Quotes))) return true;
        }
        return false;
    }

    /// <summary>The units of a file in which something can be another than it was.</summary>
    internal HashSet<ParsedUnit> UnitsSaying(CodeFile f, Reach reach)
    {
        var also = f.Imports.Where(i => i.Value.Resolved?.Symbols.Any(s => reach.Touched.Contains(s) || reach.Types.Contains(s)) == true || i.Value.Member != null && reach.Names.Contains(i.Value.Member)).Select(i => i.Key).ToHashSet(f.Rules.Comparer);
        return f.Ranges.Where(u => u.Value.Any(r => Mentions(f, r.Start, r.End, reach.Names) || Mentions(f, r.Start, r.End, also))
            || f.SymbolOf.TryGetValue(u.Key, out var s) && s.Units.Contains(u.Key) && About(s)).Select(u => u.Key).ToHashSet();

        // In a type that is not what it was, this and base are not either.
        bool About(Symbol? s) { for (; s != null; s = s.Owner) if (reach.Touched.Contains(s) || reach.Types.Contains(s)) return true; return false; }
    }

    /// <summary>Whether some code that teaches types may teach others now.</summary>
    /// <param name="was">What was known of the units of a file.</param>
    internal bool TeachesAgain(Reach reach, IReadOnlySet<string> edited, IReadOnlySet<string> whole, ILookup<ParsedUnit, Symbol> inside, Func<string, Shown[]?> was)
        => _files.AsParallel().Any(f =>
        {
            if (!reach.Files.Contains(f.Path) || !IsTold(f) || !whole.Contains(f.Path)) return false;
            var before = was(f.Path) ?? [];
            if (f.Page != null || before.Length == 0) return f.Ranges.Keys.Any(u => _teaches!(f, u));
            if (edited.Contains(f.Path))
            {
                // In an edited file, the code that is there as it was still says the same.
                var now = Shows(f, inside);
                static HashSet<(ulong, ulong)> Of(IEnumerable<Shown> all) => all.Select(s => (s.Key, s.All)).ToHashSet();
                if (!Of(before.Where(s => s.Teaches)).IsSubsetOf(Of(now)) || !Of(now.Where(s => s.Teaches)).IsSubsetOf(Of(before))) return true;
                before = now;
            }
            var k = 0;
            foreach (var (unit, ranges) in f.Ranges)
                if ((before[k++].Teaches | _teaches!(f, unit)) && (reach.Moved.Contains(f.Path) || ranges.Any(r => Mentions(f, r.Start, r.End, reach.Names)))) return true;
            return false;
        });

    internal bool Teaches(CodeFile f, ParsedUnit unit) => _teaches!(f, unit);

    /// <summary>Learns the types again that code gives to what declares none. What is learned in files that are read as a whole stays unknown.</summary>
    internal void LearnAgain()
    {
        foreach (var s in Symbols)
        {
            s.Observed = null;
            foreach (var p in s.Parameters ?? []) p.Observed = null;
        }
        LearnTypes((f, unit) => IsTold(f) && _teaches!(f, unit));
    }
}
