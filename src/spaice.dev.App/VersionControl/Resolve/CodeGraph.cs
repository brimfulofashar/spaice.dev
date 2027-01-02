using System.Security.Cryptography;
using System.Text;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>
/// Keeps the code graph of a set of files, so that it is not worked out again when nothing has changed, and only in part when
/// an edit is of no concern to other code. It only saves time: what does not fit is worked out from the start.
///
/// What is kept of a file is what others can see of it: its units, and its tokens without the bodies of functions that say all
/// there is to know before the body. The types that code without declared ones was seen to have are kept as well, because
/// finding them takes all of the code. An edit is of no concern to others when every unit still shows the same (Shown.Face),
/// and when none of the edited ones has taught a type to anything (Shown.Teaches).
/// </summary>
/// <param name="folder">Belongs to one version of cg and its grammars.</param>
public sealed class CodeGraph(string folder)
{
    private static readonly byte[] Magic = "CGGRAPH3"u8.ToArray();

    private sealed class Saved
    {
        public List<string> Names = new();
        public List<Entry> Files = new();

        /// <summary>Which recording of the tests it was worked out with.</summary>
        public string Seen = "";

        /// <summary>Which names teach types, and what was learned; null when this can only be used as it is.</summary>
        public string? Teachers;
        public string Symbols = "";
        public int Declared;
        public byte[] Learned = [];

        /// <summary>The families whose files are read as a whole each time.</summary>
        public string? IdOf(string path) => (_ids ??= Files.ToDictionary(f => f.Path, f => f.Id, StringComparer.Ordinal)).GetValueOrDefault(path);
        private Dictionary<string, string>? _ids;

        public HashSet<string> Untold => _untold ??= (Teachers ?? "").Split('\n').Where(l => l.EndsWith(" *", StringComparison.Ordinal)).Select(l => l[..^2]).ToHashSet(StringComparer.Ordinal);
        private HashSet<string>? _untold;

        /// <summary>The names and links; null when only those of a few files were wanted.</summary>
        public byte[]? Map;

        /// <summary>What every name and file is to other code, to tell what an edit changed.</summary>
        public Standing[] Stands = [];
        public List<FileStanding> FileStands = new();
        public string[] Spaces = [];

        /// <summary>How many texts there were when the graph was last made from the start: those that nothing uses any more stay.</summary>
        public int NamesAtFirst;
    }

    private sealed class Entry
    {
        public string Path = "", Id = "", Language = "";
        public int Lines;
        public bool Skipped, Errors, SaysTypes;
        public byte[] Units = [];

        /// <summary>What others can see of its tokens; null for a file that is read as a whole each time.</summary>
        public byte[]? Tokens;
        public Shown[] Shown = [];
        public string[] Outside = [];

        /// <summary>Some code in it teaches types.</summary>
        public bool Teaches;

        /// <summary>For a page with code that is read as a whole: the lines of its tokens, for each language.</summary>
        public List<(int Nth, int[] Lines)> ScriptLines = new();
    }

    /// <summary>How the last map was come by, for tests and the profile: "saved", "updated" (nothing that others can see is another), "followed" (what others see was followed to the code that comes across it) or "full".</summary>
    internal string How { get; private set; } = "full";

    /// <summary>What kept it from being updated.</summary>
    internal string Why { get; private set; } = "";

    /// <param name="name">Says which set of files it is.</param>
    /// <param name="idOf">The hash of a file's contents.</param>
    /// <param name="only">The files whose links are wanted, when not all.</param>
    public CodeMap Map(string name, IReadOnlyDictionary<string, string> files, Func<string, string?> idOf, LanguageRegistry registry, CodeCache? cache, IReadOnlySet<string>? only = null)
    {
        var paths = CodeMap.Relevant(files.Keys, registry);
        var ids = paths.Select(p => idOf(p) ?? "").ToList();
        var path = Path.Combine(folder, name);
        (Why, WhyAgain, _tries) = ("", "", 0);
        var recorded = cache?.Seen?.Version ?? "";
        if (ids.All(i => i.Length > 0) && Load(path) is { } saved && saved.Seen == recorded)
        {
            var same = saved.Files.Select(f => f.Path).SequenceEqual(paths);
            var changed = same ? Enumerable.Range(0, paths.Count).Where(i => saved.Files[i].Id != ids[i]).ToList() : [];
            try
            {
                if (same && changed.Count == 0 && only == null && saved.Map != null) { How = "saved"; return Rebuild(saved, registry); }
                if (saved.Teachers == null) Why = "types that cannot be written down";
                else if (only == null && saved.Map == null || saved.Names.Count > saved.NamesAtFirst * 2 + 1000) Why = "it is time for a new one";
                else if (cache?.Seen is { IsEmpty: false } seen && (same ? changed.Select(i => paths[i]) : paths.Where(p => saved.IdOf(p) != idOf(p)).Concat(saved.Files.Select(f => f.Path).Except(paths))).Any(seen.Classes.Contains)) Why = "a class that the tests showed in use";
                else if (only != null && only.Any(p => registry.ForPath(p) is { Template: null } l && saved.Untold.Contains(l.Kin.Family ?? ""))) Why = "a file that is read as a whole";
                else
                {
                    var read = Enumerable.Range(0, paths.Count).AsParallel().Where(i => !same || changed.Contains(i)).Where(i => same || saved.IdOf(paths[i]) != ids[i])
                        .Select(i => CodeMap.Read(paths[i], files[paths[i]], registry, cache)).ToDictionary(p => p.Path, StringComparer.Ordinal);
                    if (same && changed.Count * 4 <= paths.Count + 20 && IsOfNoConcern(saved, changed, read, cache) && Update(saved, paths, ids, changed, files, registry, cache, only, read) is { } updated)
                    {
                        if (changed.Count > 0) Save(path, saved);
                        How = "updated";
                        return updated;
                    }
                    if (((only != null ? Follow(saved, paths, ids, files, registry, cache, only, read, brief: true) : null) ?? Follow(saved, paths, ids, files, registry, cache, only, read)) is var (followed, now))
                    {
                        now.Seen = recorded;
                        Save(path, now);
                        How = "followed";
                        return followed;
                    }
                }
            }
            // Whatever is wrong with it, the code itself is there.
            catch (Exception e) when (e is not OutOfMemoryException) { Why = e.ToString(); }
        }
        How = "full";
        (files as Git.GitFiles)?.ReadAll();
        var parsed = paths.AsParallel().AsOrdered().Select(p => CodeMap.Read(p, files[p], registry, cache)).ToList();
        var project = CodeMap.Prepare(parsed, cache);
        project.Finish(only);
        var map = CodeMap.Of(project);
        if (ids.All(i => i.Length > 0))
        {
            var now = Keep(project, ids, only == null);
            now.Seen = recorded;
            Save(path, now);
        }
        return map;
    }

    // ---- an edit that is of no concern to others -----------------------------------------------------------

    /// <summary>
    /// Whether nothing that other code can see is another, going by the edited files alone. That is soon known, and saves an
    /// update that would find out at its end; it has the last word all the same.
    /// </summary>
    private bool IsOfNoConcern(Saved saved, List<int> changed, Dictionary<string, ParsedFile> read, CodeCache? cache)
    {
        bool No(string why) { Why = why; return false; }
        if (changed.Count == 0) return true;
        if (changed.Any(i => saved.Files[i].Tokens == null)) return No("a file that is read as a whole");
        var table = saved.Names.ToArray();
        foreach (var i in changed)
        {
            var file = read[saved.Files[i].Path];
            if ((file.Language?.Name ?? "") != saved.Files[i].Language) return No("another language");
            if (!ReadUnits(saved.Files[i], table).Select(Named).SequenceEqual(file.Root.SelfAndDescendants().Select(Named))) return No("other units");
        }
        var alone = new Project(changed.Select(i => read[saved.Files[i].Path]).ToList(), cache);
        alone.Prepare(() => { });
        var inside = alone.Inside();
        var teaching = (saved.Teachers ?? "").Split('\n').Select(l => l.Split(' ')).ToLookup(l => l[0], l => l[1..]);
        foreach (var i in changed)
        {
            var was = saved.Files[i];
            if (alone.CodeAt(was.Path) is not { } f || alone.Shows(f, inside) is var now && now.Length != was.Shown.Length) return No("other units");
            var names = teaching[f.Rules.Family].Concat(teaching[f.Path]).SelectMany(n => n).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var k = -1;
            foreach (var ranges in f.Ranges.Values)
            {
                k++;
                if (now[k].Face != was.Shown[k].Face) return No("something that others can see");
                if (now[k].All != was.Shown[k].All && (was.Shown[k].Teaches || ranges.Any(r => Project.Mentions(f, r.Start, r.End, names)))) return No("code that teaches types");
            }
        }
        return true;
    }

    private CodeMap? Update(Saved saved, List<string> paths, List<string> ids, List<int> changed, IReadOnlyDictionary<string, string> files, LanguageRegistry registry, CodeCache? cache, IReadOnlySet<string>? only, Dictionary<string, ParsedFile> read)
    {
        CodeMap? No(string why) { Why = why; return null; }
        Tries++;
        var full = changed.Select(i => paths[i]).ToHashSet(StringComparer.Ordinal);
        if (only != null)
        {
            full.UnionWith(only);
            // Whether anything uses these members counts, wherever it is.
            full.UnionWith(Saying(saved.Files.Where(f => only.Contains(f.Path)).SelectMany(f => f.Outside), paths.Where(p => !full.Contains(p)), files));
        }
        var table = saved.Names.ToArray();
        var parsed = Enumerable.Range(0, paths.Count).AsParallel().AsOrdered().Select(i => saved.Files[i] is var f && f.Tokens != null && !full.Contains(f.Path)
            ? Brief(f, table, files, registry)
            : read.TryGetValue(f.Path, out var known) ? known : CodeMap.Read(f.Path, files[f.Path], registry, cache)).ToList();

        var project = new Project(parsed, cache);
        var fits = false;
        project.Prepare(() => fits = project.TeachersSaid == saved.Teachers && Learn(project, saved.Learned, table));
        if (!fits) return No("other code teaches types");
        if (SymbolsOf(project) != saved.Symbols) return No("other names");
        if (only != null && project.CodeFiles.Any(f => only.Contains(f.Path) && !project.IsTold(f))) return No("a file that is read as a whole");
        var inside = project.Inside();
        foreach (var i in changed)
        {
            var (was, f) = (saved.Files[i], project.CodeAt(paths[i])!);
            var now = project.Shows(f, inside);
            if (now.Length != was.Shown.Length || !project.CanBeSlim(f)) return No("other units");
            for (var k = 0; k < now.Length; k++)
                if (now[k].Face != was.Shown[k].Face) return No("something that others can see");
                else if (now[k].All != was.Shown[k].All && (now[k].Teaches || was.Shown[k].Teaches)) return No("code that teaches types");
        }
        if (only != null) project.Finish(only);
        else
        {
            // The links of the other files are what they were.
            var links = ReadLinks(saved);
            var units = parsed.Select(p => p.Root.SelfAndDescendants().ToList()).ToList();
            var stand = new Stand(project, links, units, (i, _) => i < saved.Declared ? project.Symbols[i] : null, i => !full.Contains(paths[i]) ? null : throw new InvalidDataException(), all: true);
            project.Finish(null, linksOnly: true, (phase, f, nth) => full.Contains(f.Path) ? null : stand.Of(phase, f.Path, nth) ?? throw new InvalidDataException());
            stand.Restore();
        }
        var map = CodeMap.Of(project);
        if (changed.Count > 0)
        {
            var strings = new Strings(saved.Names);
            foreach (var i in changed) saved.Files[i] = Keep(project, parsed[i], ids[i], strings, inside);
            if (only == null) saved.Map = WriteMap(project, strings);
        }
        return map;
    }

    // ---- an edit that others can see ----------------------------------------------------------------------------

    /// <summary>
    /// Reads what is declared again, compares it with what was, and looks for links only in the files that can come across
    /// something that is not the same: those that say its name, or the name of something that leads to it.
    /// </summary>
    /// <param name="brief">Reads of all other files only what others can see of them, which will do for the links of a few.</param>
    private (CodeMap Map, Saved Now)? Follow(Saved was, List<string> paths, List<string> ids, IReadOnlyDictionary<string, string> files, LanguageRegistry registry, CodeCache? cache, IReadOnlySet<string>? only, Dictionary<string, ParsedFile> read, bool brief = false)
    {
        (CodeMap, Saved)? No(string why) { Why = why; return null; }
        var place = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < was.Files.Count; i++) place[was.Files[i].Path] = i;
        var edited = Enumerable.Range(0, paths.Count).Where(i => !place.TryGetValue(paths[i], out var k) || was.Files[k].Id != ids[i]).Select(i => paths[i]).ToHashSet(StringComparer.Ordinal);
        var here = paths.ToHashSet(StringComparer.Ordinal);
        var gone = was.Files.Where(f => !here.Contains(f.Path)).ToList();
        foreach (var p in edited.Concat(gone.Select(g => g.Path)))
        {
            var language = registry.ForPath(p);
            if (language == null && (Project.IsBuildFile(p) || Project.IsSettings(p))) return No("a file that holds settings");
            if (language is { Template: null } && language.Kin.Family is { } family && was.Untold.Contains(family)) return No("a file that is read as a whole");
        }
        if ((edited.Count + gone.Count) * 2 > paths.Count + 10) return No("many files");

        Tries++;
        var whole = paths.ToHashSet(StringComparer.Ordinal);
        var table = was.Names.ToArray();
        if (brief)
        {
            bool Whole(string p) => edited.Contains(p) || only!.Contains(p) || was.Files[place[p]].Tokens == null;
            whole.RemoveWhere(p => !Whole(p));
            whole.UnionWith(Saying(was.Files.Where(f => only!.Contains(f.Path)).SelectMany(f => f.Outside), paths.Where(p => !whole.Contains(p)), files));
        }
        else (files as Git.GitFiles)?.ReadAll();
        var project = new Project(paths.AsParallel().AsOrdered().Select(p => read.GetValueOrDefault(p) ?? (whole.Contains(p) ? CodeMap.Read(p, files[p], registry, cache) : Brief(was.Files[place[p]], table, files, registry))).ToList(), cache);
        if (!brief) cache?.Save(project.Parsed);
        project.Prepare(() => { });
        if (only != null && project.CodeFiles.Any(f => only.Contains(f.Path) && !project.IsTold(f))) return No("a file that is read as a whole");

        // <script setup> says how the script is to be read, and the code in a template goes with it. What language a .h file is in, its text says.
        if (project.CodeFiles.Any(f => edited.Contains(f.Path) && !project.IsTold(f) && f.Page is null or { IsVue: true } or { IsAngular: true })) return No("a file that is read as a whole");

        // What is declared, and what of it is not what it was.
        var inside = project.Inside();
        var stands = project.Standings(FacesOf(project, was.Files, inside, edited));
        var fileStands = project.FileStandings();
        var said = project.TeachersSaid.Split('\n');
        if (!said.Where(l => l.EndsWith(" *", StringComparison.Ordinal)).SequenceEqual((was.Teachers ?? "").Split('\n').Where(l => l.EndsWith(" *", StringComparison.Ordinal)))) return No("types that are now learned from all code");
        var at = new Dictionary<ulong, Symbol>(stands.Length);
        for (var i = 0; i < stands.Length; i++) at[stands[i].Key] = project.Symbols[i];
        Symbol? Now(int i) => i < was.Stands.Length ? at.GetValueOrDefault(was.Stands[i].Key) : null;
        var lost = Learn(project, was.Learned, table, Now);
        Project.Reach? ReachOf(IEnumerable<Symbol> learned)
        {
            var found = project.ReachOf(was.Stands, stands, was.FileStands, fileStands, was.Spaces, project.Spaces(), edited, learned, whole, out var why);
            if (found == null) Why = why;
            return found;
        }
        if (ReachOf([]) is not { } reach) return null;

        // What is kept of a file is another when it was edited, or when something it declares or takes in is.
        var others = reach.Touched.Concat(reach.Types).SelectMany(s => s.Units.Count > 1 ? project.CodeFiles.Where(f => s.Units.Any(f.Ranges.ContainsKey)).Select(f => f.Path) : [s.File]).Concat(edited).Concat(reach.Moved).ToHashSet(StringComparer.Ordinal);

        // Types that code teaches: again, when some of that code is not what it was or may see something else.
        static HashSet<string> Words(IEnumerable<string> lines) => lines.SelectMany(l => l.Split(' ') is var w ? w[1..].Select(x => w[0] + " " + x) : []).ToHashSet(StringComparer.Ordinal);
        var names = Words((was.Teachers ?? "").Split('\n'));
        names.SymmetricExceptWith(Words(said));
        // Code that does not teach is not all there, and with other names it may.
        if (brief && (names.Count > 0 || !others.IsSubsetOf(whole))) return No("another file has to be read as well");
        if (lost.Count > 0 || names.Any(n => !reach.Names.Contains(n[(n.LastIndexOf(' ') + 1)..])) || gone.Any(g => g.Teaches) || edited.Any(p => place.TryGetValue(p, out var i) && was.Files[i] is { Teaches: true, Shown.Length: 0 })
            || project.TeachesAgain(reach, edited, inside, p => place.TryGetValue(p, out var i) ? was.Files[i].Shown : null))
        {
            var before = new Dictionary<Symbol, ulong>(ReferenceEqualityComparer.Instance);
            foreach (var s in at.Values) before[s] = project.LearnedOf(s);
            project.LearnAgain();
            var now = at.Values.Where(s => lost.Contains(s) || before[s] != project.LearnedOf(s)).ToList();
            if (now.Count > 0 && ReachOf(now) is { } further) reach = further; else if (now.Count > 0) return null;
        }

        if (brief)
        {
            // Code that calls a new member of a type that builds on something from outside.
            var members = project.CodeFiles.Where(f => only!.Contains(f.Path)).SelectMany(project.OutsideNames).Except(was.Files.Where(f => only!.Contains(f.Path)).SelectMany(f => f.Outside));
            if (Saying(members, paths.Where(p => !whole.Contains(p)), files).Count > 0) return No("another file has to be read as well");
        }
        if (only != null) project.Finish(only);
        else
        {
            var links = ReadLinks(was);
            // A link to what is gone or not the same, wherever the code says it.
            foreach (var s in links.Stretches)
                if (s.Phase == Project.Phase.Code && !reach.Files.Contains(s.Path) && s.Links.Any(l => l.To < was.Declared && (Now(l.To) is not { } to || reach.Touched.Contains(to)) || l.To >= was.Declared && project.CodeIn(s.Path).Any(project.IsTold)))
                    reach.Files.Add(s.Path);
            var parsed = project.Parsed.ToDictionary(p => p.Path, StringComparer.Ordinal);
            var units = was.Files.Select(f => parsed.TryGetValue(f.Path, out var p) ? p.Root.SelfAndDescendants().ToList() : null).ToList();
            var moves = new Dictionary<int, Moved?>();
            Moved? Move(int i)
            {
                if (!edited.Contains(was.Files[i].Path)) return null;
                lock (moves) return moves.TryGetValue(i, out var known) ? known : moves[i] = Script(project, was, i, units[i] ?? throw new InvalidDataException());
            }
            var again = project.CodeFiles.AsParallel().Where(f => project.IsTold(f) && reach.Files.Contains(f.Path) && !edited.Contains(f.Path) && !reach.Moved.Contains(f.Path) && !Project.LoadsFiles(f.Rules) && place.ContainsKey(f.Path))
                .Select(f => (f, Units: project.UnitsSaying(f, reach))).ToList().ToDictionary(x => x.f, x => x.Units);
            foreach (var s in links.Stretches)
                if (s.Phase == Project.Phase.Code && project.CodeIn(s.Path).FirstOrDefault(f => project.Nth(f) == s.Nth) is { } f && again.TryGetValue(f, out var some))
                    foreach (var l in s.Links) if (l.To >= was.Declared || Now(l.To) is not { } to || reach.Touched.Contains(to)) some.Add(units[place[s.Path]]![l.From.At]);
            var stand = new Stand(project, links, units, (i, s) => i < was.Declared ? Now(i) ?? throw new InvalidDataException() : i < links.Listed && s.Kind == "file" ? project.FileSymbol(was.Files[s.File].Path.Replace('\\', '/')) : null, Move);
            project.Finish(null, linksOnly: true, (phase, f, nth) => phase switch
            {
                Project.Phase.Code when !project.IsTold(f) || !reach.Files.Contains(f.Path) => stand.Of(phase, f.Path, nth) ?? throw new InvalidDataException(),
                // What a script shows takes knowing its types; the names of styles and elements in it are looked up again.
                Project.Phase.Tags when !project.IsTold(f) || !reach.Files.Contains(f.Path) => stand.Of(phase, f.Path, nth) ?? throw new InvalidDataException(),
                _ => null,
            },
            // Of a file that only says one of the names, the units that do.
            f => again.GetValueOrDefault(f) is not { } units2 ? null : new Project.KeptUnits(units2, stand.Of(Project.Phase.Code, f.Path, project.Nth(f), units2)!.ToLookup(l => l.From)));
            stand.Restore();
        }
        Reached = reach.Files.Count;
        return (CodeMap.Of(project), Keep(project, ids, only == null, was, others, stands, fileStands));
    }

    /// <summary>In how many files links were looked for again, for tests and the profile.</summary>
    internal int Reached { get; private set; }

    /// <summary>How many ways to bring it up to date were tried: each reads the whole project in some form.</summary>
    internal int Tries { get => _tries; private set { if (_tries++ > 0) WhyAgain = Why; } }
    private int _tries;

    /// <summary>What was wrong with the last but one.</summary>
    internal string WhyAgain { get; private set; } = "";

    /// <summary>A page was edited around a script that is the same: where its units and lines are now.</summary>
    private static Moved Script(Project project, Saved was, int i, List<ParsedUnit> now)
    {
        var before = ReadUnits(was.Files[i], was.Names.ToArray());
        var (units, lines) = (new List<ParsedUnit?>(new ParsedUnit?[before.Count]), new Dictionary<int, int>());
        units[0] = now[0];
        foreach (var f in project.CodeIn(was.Files[i].Path))
        {
            if (project.IsTold(f)) continue;
            var (from, to) = (Enumerable.Range(0, before.Count).Where(k => before[k].Language == f.Rules.Language).ToList(), now.Where(u => u.Language == f.Rules.Language).ToList());
            if (from.Count != to.Count) throw new InvalidDataException();
            for (var k = 0; k < from.Count; k++) if (Named(before[from[k]]) == Named(to[k])) units[from[k]] = to[k];
            var said = was.Files[i].ScriptLines.First(s => s.Nth == project.Nth(f)).Lines;
            if (said.Length != f.T.Length) throw new InvalidDataException();
            for (var k = 0; k < said.Length; k++) lines[said[k]] = f.T[k].Line;
        }
        return new Moved(units, lines);
    }

    /// <summary>What others can see of each unit; from what is kept, for files that are what they were.</summary>
    private static Dictionary<ParsedUnit, ulong> FacesOf(Project project, List<Entry> kept, ILookup<ParsedUnit, Symbol> inside, IReadOnlySet<string>? edited = null)
    {
        var known = kept.Where(e => e.Shown.Length > 0 && edited?.Contains(e.Path) != true).ToDictionary(e => e.Path, StringComparer.Ordinal);
        var faces = new Dictionary<ParsedUnit, ulong>(ReferenceEqualityComparer.Instance);
        foreach (var (f, shown) in project.CodeFiles.AsParallel().AsOrdered().Where(project.IsTold).Select(f => (f, f.Page == null && known.TryGetValue(f.Path, out var e) && e.Shown.Length == f.Ranges.Count ? e.Shown : project.Shows(f, inside))).ToList())
        {
            var k = 0;
            foreach (var unit in f.Ranges.Keys) faces[unit] = shown[k++].Face;
        }
        return faces;
    }

    /// <summary>The files whose text has one of these names in it.</summary>
    private static List<string> Saying(IEnumerable<string> names, IEnumerable<string> paths, IReadOnlyDictionary<string, string> files)
        => names.ToHashSet(StringComparer.OrdinalIgnoreCase) is { Count: > 0 } all ? paths.AsParallel().Where(p => all.Any(n => files[p].Contains(n, StringComparison.OrdinalIgnoreCase))).ToList() : [];

    /// <summary>A file with only those tokens that others can see.</summary>
    private static ParsedFile Brief(Entry f, string[] table, IReadOnlyDictionary<string, string> files, LanguageRegistry registry)
        => new() { Path = f.Path, Language = registry.ByName(f.Language), Root = ReadUnits(f, table)[0], HasSyntaxErrors = f.Errors, LineCount = f.Lines, SaysTypes = f.SaysTypes, ReadLines = () => Text.Lines.Split(files[f.Path]), Tokens = ReadTokens(f.Tokens!, table) };

    private static (string, string, int, int) Named(ParsedUnit u) => (u.Kind, u.Name, u.Ordinal, u.Children.Count);

    /// <summary>Everything as it was.</summary>
    private static CodeMap Rebuild(Saved saved, LanguageRegistry registry)
    {
        var table = saved.Names.ToArray();
        var units = saved.Files.AsParallel().AsOrdered().Select(f => ReadUnits(f, table)).ToList();
        var parsed = saved.Files.Select((f, i) => new ParsedFile { Path = f.Path, Language = f.Language.Length > 0 ? registry.ByName(f.Language) : null, Root = units[i][0], HasSyntaxErrors = f.Errors, LineCount = f.Lines }).ToList();
        var links = ReadLinks(saved);
        var stand = new Stand(null, links, units, (_, _) => null, _ => null);
        var all = links.Stretches.SelectMany(s => stand.Of(s.Phase, s.Path, s.Nth)!).ToList();
        return CodeMap.With(parsed, Enumerable.Range(0, links.Listed).Select(stand.Shell).ToList(), CodeMap.Merge(all), saved.Files.Where(f => f.Skipped).Select(f => f.Path).ToList());
    }

    // ---- what is kept ------------------------------------------------------------------------------------------

    private static string SymbolsOf(Project project)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var s in project.Symbols.Take(project.Declared)) hash.AppendData(Encoding.UTF8.GetBytes($"{s.File}\n{s.Kind}\n{s.Label}\n{s.Namespace}\n{(int)s.Role} {s.IsUnit} {s.Parameters?.Count}\n"));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <param name="was">What is kept already, of the files that <paramref name="again"/> has not.</param>
    private static Saved Keep(Project project, List<string> ids, bool all, Saved? was = null, IReadOnlySet<string>? again = null, Standing[]? stands = null, List<FileStanding>? fileStands = null)
    {
        var saved = was == null ? new Saved() : new Saved { Names = was.Names, NamesAtFirst = was.NamesAtFirst };
        var strings = new Strings(saved.Names);
        var inside = project.Inside();
        var known = was?.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var sameTeachers = was?.Teachers == project.TeachersSaid;
        for (var i = 0; i < ids.Count; i++)
        {
            var p = project.Parsed[i];
            if (known != null && !again!.Contains(p.Path) && known.TryGetValue(p.Path, out var e) && e.Id == ids[i]
                && (sameTeachers || e.Shown.Length == 0 || project.CodeAt(p.Path) is { } f && f.Ranges.Keys.Select(u => project.Teaches(f, u)).SequenceEqual(e.Shown.Select(s => s.Teaches)))) saved.Files.Add(e);
            else saved.Files.Add(Keep(project, p, ids[i], strings, inside));
        }
        (saved.Symbols, saved.Declared) = (SymbolsOf(project), project.Declared);
        if (WriteLearned(project, strings) is { } learned) (saved.Learned, saved.Teachers) = (learned, project.TeachersSaid);
        saved.Stands = stands ?? project.Standings(FacesOf(project, saved.Files, inside));
        saved.FileStands = fileStands ?? project.FileStandings();
        saved.Spaces = project.Spaces();
        if (all) saved.Map = WriteMap(project, strings);
        if (was == null) saved.NamesAtFirst = saved.Names.Count;
        return saved;
    }

    private static Entry Keep(Project project, ParsedFile p, string id, Strings strings, ILookup<ParsedUnit, Symbol> inside)
    {
        var e = new Entry { Path = p.Path, Id = id, Language = p.Language?.Name ?? "", Lines = p.Length, Errors = p.HasSyntaxErrors, Skipped = project.SkippedPaths.Contains(p.Path) };
        using var units = new MemoryStream();
        using (var w = new BinaryWriter(units, Encoding.UTF8, leaveOpen: true))
        {
            void Unit(ParsedUnit u)
            {
                w.Write7BitEncodedInt(strings[u.Kind]);
                w.Write7BitEncodedInt(strings[u.Name]);
                w.Write7BitEncodedInt(strings[u.Language ?? ""]);
                w.Write7BitEncodedInt(u.StartLine);
                w.Write7BitEncodedInt(u.EndLine + 1);
                w.Write7BitEncodedInt(u.Ordinal);
                w.Write7BitEncodedInt(u.Children.Count);
                foreach (var c in u.Children) Unit(c);
            }
            w.Write7BitEncodedInt(p.Root.SelfAndDescendants().Count());
            Unit(p.Root);
        }
        e.Units = units.ToArray();
        e.Outside = project.CodeIn(p.Path).SelectMany(project.OutsideNames).Distinct().ToArray();
        foreach (var c in project.CodeIn(p.Path))
            if (!project.IsTold(c)) { if (c.Page != null) e.ScriptLines.Add((project.Nth(c), c.T.Select(t => t.Line).ToArray())); }
            else if (c.Page != null) e.Teaches |= c.Ranges.Keys.Any(u => project.Teaches(c, u));
        if (project.CodeAt(p.Path) is not { } f || !project.CanBeSlim(f)) return e;
        e.Shown = project.Shows(f, inside);
        e.Teaches = e.Shown.Any(s => s.Teaches);
        e.SaysTypes = Project.SaysTypes(p);
        e.Tokens = WriteTokens(f.T, project.Hidden(f, inside), strings);
        return e;
    }

    /// <summary>The number of each text, and the texts by number.</summary>
    private sealed class Strings
    {
        private readonly List<string> _names;
        private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
        public Strings(List<string> names) { _names = names; for (var i = 0; i < names.Count; i++) _index[names[i]] = i; }
        public int this[string s]
        {
            get
            {
                if (_index.TryGetValue(s, out var i)) return i;
                _names.Add(s);
                return _index[s] = _names.Count - 1;
            }
        }
    }

    private static List<ParsedUnit> ReadUnits(Entry f, string[] names)
    {
        using var r = new BinaryReader(new MemoryStream(f.Units));
        var all = new List<ParsedUnit>(r.Read7BitEncodedInt());
        ParsedUnit Unit(ParsedUnit? parent)
        {
            var (kind, name, language) = (names[r.Read7BitEncodedInt()], names[r.Read7BitEncodedInt()], names[r.Read7BitEncodedInt()]);
            var u = new ParsedUnit { Kind = kind, Name = name, Language = language.Length > 0 ? language : null, StartLine = r.Read7BitEncodedInt(), EndLine = r.Read7BitEncodedInt() - 1, Ordinal = r.Read7BitEncodedInt(), Parent = parent };
            all.Add(u);
            for (var n = r.Read7BitEncodedInt(); n > 0; n--) u.Children.Add(Unit(u));
            return u;
        }
        Unit(null);
        return all;
    }

    private static byte[] WriteTokens(Tok[] all, bool[] hidden, Strings strings)
    {
        var at = new int[all.Length];
        var kept = 0;
        for (var i = 0; i < all.Length; i++) at[i] = hidden[i] ? -1 : kept++;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write7BitEncodedInt(kept);
            var line = 0;
            for (var i = 0; i < all.Length; i++)
            {
                if (hidden[i]) continue;
                var t = all[i];
                var down = t.Line - line;
                var far = down is < 0 or > 1 << 20;
                w.Write7BitEncodedInt((int)t.Kind | (t.NewLine ? 8 : 0) | (t.Adjacent ? 16 : 0) | (t.Var ? 32 : 0) | (t.Reserved ? 64 : 0) | (t.Hole ? 128 : 0) | (far ? 256 : down << 9));
                if (far) w.Write(down);
                w.Write7BitEncodedInt(strings[t.Text]);
                w.Write7BitEncodedInt(t.Match < 0 ? 0 : at[t.Match] + 1);
                line = t.Line;
            }
        }
        return ms.ToArray();
    }

    private static Tok[] ReadTokens(byte[] bytes, string[] names)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        var toks = new Tok[r.Read7BitEncodedInt()];
        var line = 0;
        for (var i = 0; i < toks.Length; i++)
        {
            var flags = r.Read7BitEncodedInt();
            line += (flags & 256) != 0 ? r.ReadInt32() : flags >> 9;
            toks[i] = new Tok
            {
                Kind = (TokKind)(flags & 7), NewLine = (flags & 8) != 0, Adjacent = (flags & 16) != 0, Var = (flags & 32) != 0, Reserved = (flags & 64) != 0, Hole = (flags & 128) != 0,
                Line = line, Text = names[r.Read7BitEncodedInt()], Match = r.Read7BitEncodedInt() - 1,
            };
        }
        return toks;
    }

    // ---- learned types ----

    /// <summary>What was learned of symbols and parameters, or null when something of it cannot be written down.</summary>
    private static byte[]? WriteLearned(Project project, Strings strings)
    {
        var index = new Dictionary<Symbol, int>(ReferenceEqualityComparer.Instance);
        foreach (var s in project.Symbols) index[s] = index.Count;
        // The types of objects made on the spot have no place of their own to come back to.
        if (project.LearnsElsewhere(index.ContainsKey)) return null;
        var whole = true;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            void Type(Ty? t, int depth)
            {
                if (t == null || depth > 12) { whole &= t == null; w.Write((byte)0); return; }
                w.Write((byte)(ReferenceEquals(t, Ty.Outside) ? 2 : 1));
                if (ReferenceEquals(t, Ty.Outside)) return;
                w.Write((byte)((t.Static ? 1 : 0) | (t.Soft ? 2 : 0) | (t.Own ? 4 : 0) | (t.Foreign ? 8 : 0) | (t.Exact ? 16 : 0) | (t.Pointer ? 32 : 0) | (t.Plug ? 64 : 0)));
                w.Write7BitEncodedInt(t.Name == null ? 0 : strings[t.Name] + 1);
                w.Write7BitEncodedInt(t.Namespace == null ? 0 : strings[t.Namespace] + 1);
                w.Write7BitEncodedInt(t.Of.Length);
                foreach (var s in t.Of) { if (!index.TryGetValue(s, out var i)) whole = false; w.Write7BitEncodedInt(i); }
                w.Write7BitEncodedInt(t.Module == null ? 0 : t.Module.Length + 1);
                foreach (var f in t.Module ?? []) w.Write7BitEncodedInt(strings[f.Path]);
                w.Write7BitEncodedInt(t.Args.Length);
                foreach (var a in t.Args) Type(a, depth + 1);
                w.Write7BitEncodedInt(t.Names == null ? 0 : t.Names.Length + 1);
                foreach (var n in t.Names ?? []) w.Write7BitEncodedInt(n == null ? 0 : strings[n] + 1);
                Type(t.Result, depth + 1);
            }
            var known = project.Symbols.Where(s => project.KeepsLearned(s) && (s.Observed != null || s.Parameters?.Any(p => p.Observed != null) == true)).ToList();
            w.Write7BitEncodedInt(known.Count);
            foreach (var s in known)
            {
                w.Write7BitEncodedInt(index[s]);
                w.Write7BitEncodedInt(s.Parameters?.Count ?? 0);
                Type(s.Observed, 0);
                foreach (var p in s.Parameters ?? []) Type(p.Observed, 0);
            }
        }
        return whole ? ms.ToArray() : null;
    }

    private static bool Learn(Project project, byte[] learned, string[] names) => Learn(project, learned, names, i => project.Symbols[i]).Count == 0;

    /// <param name="at">The symbol that was at a place in the list, or null when it is gone.</param>
    /// <returns>The symbols whose types can no longer be told, because they have to do with something that is gone.</returns>
    private static HashSet<Symbol> Learn(Project project, byte[] learned, string[] names, Func<int, Symbol?> at)
    {
        var lost = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        var whole = true;
        using var r = new BinaryReader(new MemoryStream(learned));
        Ty? Type()
        {
            var what = r.ReadByte();
            if (what == 0) return null;
            if (what == 2) return Ty.Outside;
            var flags = r.ReadByte();
            string? Name() => r.Read7BitEncodedInt() is > 0 and var i ? names[i - 1] : null;
            var (name, ns) = (Name(), Name());
            var of = new Symbol[r.Read7BitEncodedInt()];
            for (var i = 0; i < of.Length; i++) { of[i] = at(r.Read7BitEncodedInt())!; whole &= of[i] != null; }
            var modules = r.Read7BitEncodedInt();
            CodeFile[]? module = null;
            if (modules > 0)
            {
                module = new CodeFile[modules - 1];
                for (var i = 0; i < module.Length; i++) { module[i] = project.CodeAt(names[r.Read7BitEncodedInt()])!; whole &= module[i] != null; }
            }
            var args = new Ty?[r.Read7BitEncodedInt()];
            for (var i = 0; i < args.Length; i++) args[i] = Type();
            var named = r.Read7BitEncodedInt();
            string?[]? parts = null;
            if (named > 0)
            {
                parts = new string?[named - 1];
                for (var i = 0; i < parts.Length; i++) parts[i] = Name();
            }
            return new Ty
            {
                Static = (flags & 1) != 0, Soft = (flags & 2) != 0, Own = (flags & 4) != 0, Foreign = (flags & 8) != 0, Exact = (flags & 16) != 0, Pointer = (flags & 32) != 0, Plug = (flags & 64) != 0,
                Name = name, Namespace = ns, Of = of, Module = module, Args = args, Names = parts, Result = Type(),
            };
        }
        for (var n = r.Read7BitEncodedInt(); n > 0; n--)
        {
            var s = at(r.Read7BitEncodedInt());
            whole = true;
            var types = new Ty?[1 + r.Read7BitEncodedInt()];
            for (var i = 0; i < types.Length; i++) types[i] = Type();
            if (s == null) continue;
            if (!whole || (s.Parameters?.Count ?? 0) != types.Length - 1) { lost.Add(s); continue; }
            s.Observed = types[0];
            for (var i = 1; i < types.Length; i++) s.Parameters![i - 1].Observed = types[i];
        }
        return lost;
    }

    // ---- names and links ----

    private static byte[] WriteMap(Project project, Strings strings)
    {
        var unit = new Dictionary<ParsedUnit, (int File, int At)>(ReferenceEqualityComparer.Instance);
        for (var f = 0; f < project.Parsed.Count; f++) { var k = 0; foreach (var u in project.Parsed[f].Root.SelfAndDescendants()) unit[u] = (f, k++); }
        var file = project.Parsed.Select((f, i) => (f.Path, i)).ToDictionary(x => x.Path, x => x.i, StringComparer.Ordinal);
        var index = new Dictionary<Symbol, int>(ReferenceEqualityComparer.Instance);
        foreach (var s in project.Symbols) index[s] = index.Count;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            void Unit(ParsedUnit u) { var (f, k) = unit[u]; w.Write7BitEncodedInt(f); w.Write7BitEncodedInt(k); }
            // Some links are to things that are no symbol of the list, such as members of objects made on the spot; they follow the others.
            var more = new List<Symbol>();
            int Of(Symbol s)
            {
                if (index.TryGetValue(s, out var i)) return i;
                index[s] = i = index.Count;
                more.Add(s);
                if (s.Owner != null) Of(s.Owner);
                return i;
            }
            foreach (var s in project.Symbols) if (s.Owner != null) Of(s.Owner);
            var stretches = project.Stretches.Select(s => (Of: s, Links: CodeMap.Merge(project.Uses.Skip(s.From).Take(s.Count)))).ToList();
            foreach (var (_, links) in stretches) foreach (var l in links) Of(l.To);
            w.Write7BitEncodedInt(project.Symbols.Count);
            w.Write7BitEncodedInt(index.Count);
            foreach (var s in project.Symbols.Concat(more))
            {
                w.Write7BitEncodedInt(strings[s.Name]);
                w.Write7BitEncodedInt(strings[s.Kind]);
                w.Write7BitEncodedInt(strings[s.Namespace]);
                w.Write((byte)((int)s.Role | (s.IsUnit ? 4 : 0)));
                w.Write7BitEncodedInt(file[s.File]);
                w.Write7BitEncodedInt(s.Line + 1);
                w.Write7BitEncodedInt(s.EndLine + 1);
                w.Write7BitEncodedInt(s.Owner == null ? 0 : index[s.Owner] + 1);
                Unit(s.Unit);
                w.Write7BitEncodedInt(s.Units.Count);
                foreach (var u in s.Units) Unit(u);
            }
            w.Write7BitEncodedInt(stretches.Count);
            foreach (var (of, links) in stretches)
            {
                w.Write((byte)of.Phase);
                w.Write7BitEncodedInt(of.Path.Length == 0 ? 0 : file[of.Path] + 1);
                w.Write7BitEncodedInt(of.Nth);
                w.Write7BitEncodedInt(of.Listed);
                w.Write7BitEncodedInt(links.Count);
                foreach (var l in links)
                {
                    Unit(l.From);
                    w.Write7BitEncodedInt(file[l.FromFile]);
                    w.Write7BitEncodedInt(index[l.To]);
                    w.Write7BitEncodedInt(l.Line + 1);
                    w.Write(l.Sure);
                    w.Write7BitEncodedInt(strings[l.Why]);
                    w.Write7BitEncodedInt(l.Says == null ? 0 : strings[l.Says] + 1);
                }
            }
        }
        return ms.ToArray();
    }

    private readonly record struct Place(int File, int At);
    private readonly record struct SavedSymbol(string Name, string Kind, string Namespace, Role Role, bool IsUnit, int File, int Line, int EndLine, int Owner, Place Unit, Place[] Units);
    private readonly record struct SavedLink(Place From, int File, int To, int Line, bool Sure, string Why, string? Says);
    private readonly record struct SavedStretch(Project.Phase Phase, string Path, int Nth, int Listed, SavedLink[] Links);

    /// <param name="Listed">How many of the symbols are on the list of the map; the others are only linked to.</param>
    private sealed record SavedLinks(List<string> Paths, SavedSymbol[] Symbols, int Listed, List<SavedStretch> Stretches);

    private static SavedLinks ReadLinks(Saved saved)
    {
        var names = saved.Names;
        using var r = new BinaryReader(new MemoryStream(saved.Map!));
        var (listed, count) = (r.Read7BitEncodedInt(), r.Read7BitEncodedInt());
        Place Unit() => new(r.Read7BitEncodedInt(), r.Read7BitEncodedInt());
        var symbols = new SavedSymbol[count];
        for (var i = 0; i < count; i++)
        {
            var (name, kind, ns) = (names[r.Read7BitEncodedInt()], names[r.Read7BitEncodedInt()], names[r.Read7BitEncodedInt()]);
            var role = r.ReadByte();
            var (file, line, end, owner, unit) = (r.Read7BitEncodedInt(), r.Read7BitEncodedInt() - 1, r.Read7BitEncodedInt() - 1, r.Read7BitEncodedInt() - 1, Unit());
            var units = new Place[r.Read7BitEncodedInt()];
            for (var k = 0; k < units.Length; k++) units[k] = Unit();
            symbols[i] = new SavedSymbol(name, kind, ns, (Role)(role & 3), (role & 4) != 0, file, line, end, owner, unit, units);
        }
        var stretches = new List<SavedStretch>(r.Read7BitEncodedInt());
        for (var n = stretches.Capacity; n > 0; n--)
        {
            var (phase, path, nth) = ((Project.Phase)r.ReadByte(), r.Read7BitEncodedInt() is > 0 and var p ? saved.Files[p - 1].Path : "", r.Read7BitEncodedInt());
            var upTo = r.Read7BitEncodedInt();
            var links = new SavedLink[r.Read7BitEncodedInt()];
            for (var i = 0; i < links.Length; i++)
                links[i] = new SavedLink(Unit(), r.Read7BitEncodedInt(), r.Read7BitEncodedInt(), r.Read7BitEncodedInt() - 1, r.ReadBoolean(), names[r.Read7BitEncodedInt()], r.Read7BitEncodedInt() is > 0 and var says ? names[says - 1] : null);
            stretches.Add(new SavedStretch(phase, path, nth, upTo, links));
        }
        return new SavedLinks(saved.Files.Select(f => f.Path).ToList(), symbols, listed, stretches);
    }

    /// <summary>Where the units and lines of a file are now, when they are not what they were.</summary>
    private sealed record Moved(List<ParsedUnit?> Units, Dictionary<int, int> Lines);

    /// <summary>Saved links that stand in for those of files that need not be looked at.</summary>
    /// <param name="project">What is found besides them; null when everything is saved.</param>
    /// <param name="units">The units of each file, by its place in what is saved; null for a file that is gone.</param>
    /// <param name="live">The symbol that stands for a saved one, given its place in the list and what is known of it, when it is there.</param>
    /// <param name="moved">For a file that was edited, where what is linked in it is now.</param>
    /// <param name="all">Everything that is found with the links is saved, also what nothing links to.</param>
    private sealed class Stand(Project? project, SavedLinks saved, IReadOnlyList<List<ParsedUnit>?> units, Func<int, SavedSymbol, Symbol?> live, Func<int, Moved?> moved, bool all = false)
    {
        private readonly Dictionary<(Project.Phase, string, int), SavedStretch> _at = saved.Stretches.ToDictionary(s => (s.Phase, s.Path, s.Nth));

        /// <summary>How many symbols there were before each step.</summary>
        private readonly Dictionary<(Project.Phase, string, int), int> _before = saved.Stretches.Select((s, i) => (s, Before: i == 0 ? 0 : saved.Stretches[i - 1].Listed)).ToDictionary(x => (x.s.Phase, x.s.Path, x.s.Nth), x => x.Before);
        private readonly Dictionary<int, Symbol> _shells = new();
        private readonly CodeFile[] _files = saved.Paths.Select(p => new CodeFile { Path = p }).ToArray();
        private readonly List<(Symbol, int)> _added = new();

        private ParsedUnit Unit(Place p) => (moved(p.File) is { } to ? to.Units[p.At] : units[p.File]?[p.At]) ?? throw new InvalidDataException();
        private int Line(int file, int line) => moved(file) is not { } to ? line : to.Lines.TryGetValue(line, out var now) ? now : throw new InvalidDataException();

        /// <summary>What is known of a symbol that nothing declares yet, or that is only linked to.</summary>
        public Symbol Shell(int i)
        {
            if (_shells.TryGetValue(i, out var known)) return known;
            var s = saved.Symbols[i];
            var shell = _shells[i] = new Symbol { Name = s.Name, Kind = s.Kind, Namespace = s.Namespace, Role = s.Role, IsUnit = s.IsUnit, Code = _files[s.File], Line = s.IsUnit && s.Kind == "file" ? s.Line : Line(s.File, s.Line), Unit = Unit(s.Unit) };
            shell.EndLine = moved(s.File) == null ? s.EndLine : shell.Line;
            foreach (var u in s.Units) shell.Units.Add(Unit(u));
            if (s.Owner >= 0) shell.Owner = live(s.Owner, saved.Symbols[s.Owner]) ?? Shell(s.Owner);
            return shell;
        }

        private Symbol To(int i, Project.Phase phase)
        {
            if (live(i, saved.Symbols[i]) is { } there) return there;
            if (project == null || i >= saved.Listed) return Shell(i);
            // Found with the links, one file after the other.
            if (phase == Project.Phase.Code) throw new InvalidDataException();
            return List(i);
        }

        private Symbol List(int i)
        {
            // Files that something loads are found by edited code as well.
            if (saved.Symbols[i].Kind == "file") return project!.FileSymbol(saved.Paths[saved.Symbols[i].File].Replace('\\', '/'));
            var shell = Shell(i);
            if (_listed.Add(i)) { project!.Symbols.Add(shell); _added.Add((shell, shell.EndLine)); }
            return shell;
        }

        private readonly HashSet<int> _listed = new();

        /// <param name="but">Units whose links are not wanted.</param>
        public IReadOnlyList<CodeLink>? Of(Project.Phase phase, string path, int nth, IReadOnlySet<ParsedUnit>? but = null)
        {
            if (!_at.TryGetValue((phase, path, nth), out var stretch)) return null;
            var links = stretch.Links;
            if (all) for (var i = Math.Max(project!.Declared, _before[(phase, path, nth)]); i < stretch.Listed; i++) List(i);
            var result = new List<CodeLink>(links.Length);
            lock (_shells)
                foreach (var l in links)
                {
                    var from = Unit(l.From);
                    if (but?.Contains(from) == true) continue;
                    result.Add(new CodeLink { From = from, FromFile = saved.Paths[l.File], To = To(l.To, phase), Line = Line(l.File, l.Line), Sure = l.Sure, Why = l.Why, Says = l.Says });
                }
            return result;
        }

        /// <summary>Where a declaration ends is not to be seen without its code.</summary>
        public void Restore() { foreach (var (s, end) in _added) s.EndLine = end; }
    }

    // ---- the file --------------------------------------------------------------------------------------------------

    private static Saved? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = Files.Read(path);
            if (bytes.Length < 48 || !bytes.AsSpan(0, 8).SequenceEqual(Magic) || !SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32)).AsSpan().SequenceEqual(bytes.AsSpan(bytes.Length - 32))) return null;
            using var r = new BinaryReader(new MemoryStream(bytes, 8, bytes.Length - 40), Encoding.UTF8);
            byte[]? Bytes() => r.Read7BitEncodedInt() is > 0 and var n ? r.ReadBytes(n - 1) : null;
            var saved = new Saved { Seen = r.ReadString(), Teachers = r.ReadBoolean() ? r.ReadString() : null, Symbols = r.ReadString(), Declared = r.Read7BitEncodedInt(), Learned = Bytes() ?? [], Map = Bytes(), NamesAtFirst = r.Read7BitEncodedInt() };
            saved.Names.Capacity = r.Read7BitEncodedInt();
            for (var n = saved.Names.Capacity; n > 0; n--) saved.Names.Add(string.Intern(r.ReadString()));
            for (var n = r.Read7BitEncodedInt(); n > 0; n--)
            {
                var e = new Entry { Path = r.ReadString(), Id = r.ReadString(), Language = r.ReadString(), Lines = r.Read7BitEncodedInt(), Skipped = r.ReadBoolean(), Errors = r.ReadBoolean(), SaysTypes = r.ReadBoolean(), Units = Bytes() ?? [], Tokens = Bytes() };
                e.Shown = new Shown[r.Read7BitEncodedInt()];
                for (var i = 0; i < e.Shown.Length; i++) e.Shown[i] = new Shown(r.ReadUInt64(), r.ReadUInt64(), r.ReadUInt64(), r.ReadBoolean());
                e.Outside = new string[r.Read7BitEncodedInt()];
                for (var i = 0; i < e.Outside.Length; i++) e.Outside[i] = r.ReadString();
                e.Teaches = r.ReadBoolean();
                for (var k = r.Read7BitEncodedInt(); k > 0; k--)
                {
                    var (nth, lines) = (r.Read7BitEncodedInt(), new int[r.Read7BitEncodedInt()]);
                    for (var i = 0; i < lines.Length; i++) lines[i] = r.Read7BitEncodedInt();
                    e.ScriptLines.Add((nth, lines));
                }
                saved.Files.Add(e);
            }
            saved.Stands = new Standing[r.Read7BitEncodedInt()];
            for (var i = 0; i < saved.Stands.Length; i++) saved.Stands[i] = new Standing(r.ReadUInt64(), r.ReadUInt64(), saved.Names[r.Read7BitEncodedInt()], r.Read7BitEncodedInt() - 1, (Standing.Kinds)r.ReadByte());
            for (var n = r.Read7BitEncodedInt(); n > 0; n--) saved.FileStands.Add(new FileStanding(saved.Names[r.Read7BitEncodedInt()], r.Read7BitEncodedInt(), r.ReadBoolean(), r.ReadUInt64()));
            saved.Spaces = new string[r.Read7BitEncodedInt()];
            for (var i = 0; i < saved.Spaces.Length; i++) saved.Spaces[i] = r.ReadString();
            return saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { return null; }
    }

    private static void Save(string path, Saved saved)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            void Bytes(byte[]? b) { w.Write7BitEncodedInt(b == null ? 0 : b.Length + 1); if (b != null) w.Write(b); }
            w.Write(Magic);
            w.Write(saved.Seen);
            w.Write(saved.Teachers != null);
            if (saved.Teachers != null) w.Write(saved.Teachers);
            w.Write(saved.Symbols);
            w.Write7BitEncodedInt(saved.Declared);
            Bytes(saved.Learned);
            Bytes(saved.Map);
            w.Write7BitEncodedInt(saved.NamesAtFirst);
            // Names that are only used here come first, so that all of them are written.
            var strings = new Strings(saved.Names);
            foreach (var s in saved.Stands) _ = strings[s.Name];
            foreach (var f in saved.FileStands) _ = strings[f.Path];
            w.Write7BitEncodedInt(saved.Names.Count);
            foreach (var n in saved.Names) w.Write(n);
            w.Write7BitEncodedInt(saved.Files.Count);
            foreach (var e in saved.Files)
            {
                w.Write(e.Path); w.Write(e.Id); w.Write(e.Language);
                w.Write7BitEncodedInt(e.Lines);
                w.Write(e.Skipped); w.Write(e.Errors); w.Write(e.SaysTypes);
                Bytes(e.Units); Bytes(e.Tokens);
                w.Write7BitEncodedInt(e.Shown.Length);
                foreach (var s in e.Shown) { w.Write(s.Key); w.Write(s.All); w.Write(s.Face); w.Write(s.Teaches); }
                w.Write7BitEncodedInt(e.Outside.Length);
                foreach (var n in e.Outside) w.Write(n);
                w.Write(e.Teaches);
                w.Write7BitEncodedInt(e.ScriptLines.Count);
                foreach (var (nth, lines) in e.ScriptLines) { w.Write7BitEncodedInt(nth); w.Write7BitEncodedInt(lines.Length); foreach (var l in lines) w.Write7BitEncodedInt(l); }
            }
            w.Write7BitEncodedInt(saved.Stands.Length);
            foreach (var s in saved.Stands) { w.Write(s.Key); w.Write(s.Says); w.Write7BitEncodedInt(strings[s.Name]); w.Write7BitEncodedInt(s.Owner + 1); w.Write((byte)s.Kind); }
            w.Write7BitEncodedInt(saved.FileStands.Count);
            foreach (var f in saved.FileStands) { w.Write7BitEncodedInt(strings[f.Path]); w.Write7BitEncodedInt(f.Nth); w.Write(f.Told); w.Write(f.Says); }
            w.Write7BitEncodedInt(saved.Spaces.Length);
            foreach (var n in saved.Spaces) w.Write(n);
        }
        ms.Write(SHA256.HashData(ms.GetBuffer().AsSpan(0, (int)ms.Length)));
        try { Files.Write(path, ms.ToArray(), durable: false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
