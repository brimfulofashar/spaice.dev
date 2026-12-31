using VersionControl.Model;
using VersionControl.Resolve;
using VersionControl.Storage;
using VersionControl.Syntax;
using VersionControl.Text;

namespace VersionControl.Engine;

/// <summary>Something that works in one feature by itself and not in the combined code.</summary>
/// <param name="At">Where the code stands that no longer works, in the combined code: "Banner.cs:12 Banner.Html".</param>
/// <param name="User">The feature that wrote it.</param>
/// <param name="Problem">What is wrong: "calls Link.Html with no arguments, which is now Html(campaign)".</param>
/// <param name="By">The change that made it stop working, when it is known.</param>
public sealed record FeatureBreak(string At, string? User, string Problem, Change? By)
{
    /// <summary>The unit that uses something, and the unit used.</summary>
    internal string From { get; init; } = "";
    internal string To { get; init; } = "";

    /// <summary>What is said about the unit used, by its name.</summary>
    internal string Name { get; init; } = "";

    /// <summary>The same thing wrong between the same two has the same name every time.</summary>
    public string Id => Ids.Of('b', From + "\n" + To + "\n" + Problem)[..9];

    /// <summary>Somebody accepted it when the code looked different.</summary>
    public Decision? Was { get; init; }

    public override string ToString()
        => At + (User == null ? "" : $" (from '/{User}')") + " " + Problem + (By == null ? "" : $": {Ids.Short(By.Id)} in '/{By.Origin}', \"{By.Intent}\"");
}

/// <summary>A unit that several of the features changed and that was combined without a conflict.</summary>
public sealed record SharedEdit(string At, IReadOnlyList<string> Features);

/// <param name="Features">The features checked; those they are nested in are part of each.</param>
/// <param name="Conflicts">Edits that could not be combined.</param>
/// <param name="Skipped">Why code could not be looked at, if so.</param>
public sealed record FeatureCheckReport(IReadOnlyList<string> Features, IReadOnlyList<FeatureBreak> Breaks, IReadOnlyList<SharedEdit> Shared, IReadOnlyList<ConflictInfo> Conflicts, int Files, string? Skipped)
{
    /// <summary>Breaks that somebody has decided are none.</summary>
    public IReadOnlyList<(FeatureBreak Break, Decision By)> Accepted { get; init; } = [];
}

/// <summary>
/// Features that fit together line by line may still not work together: one gives Html() an argument while another
/// goes on calling it without. Each feature's code is resolved by itself and all of it combined; what held in every
/// feature that has it and no longer holds in the combined code is a break. Nothing is written or switched, and it
/// is no substitute for building the combined code.
/// </summary>
public sealed partial class Repository
{
    /// <summary>Checks features against each other; all of them when none are named.</summary>
    public FeatureCheckReport FeatureCheck(IReadOnlyList<string>? features = null)
    {
        var names = (features is { Count: > 0 } ? features.Select(Existing) : Store.AllFeatures().Select(f => f.Name)).Distinct().ToList();
        // A nested feature holds everything its parents have.
        names = names.Where(n => !names.Any(o => o.StartsWith(n + "/", StringComparison.Ordinal))).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var sets = names.ToDictionary(n => n, n => AsWritten(Store.GetFeature(n)));
        // What one of them uses of the others is there in the version it was written for, and in all together in the latest.
        var all = new HashSet<string>(sets.Values.SelectMany(s => s));
        return Check(sets, null, _materializer.Combine(all));
    }

    private FeatureCheckReport Check(Dictionary<string, HashSet<string>> sets, HashSet<string>? release, Snapshot combined)
    {
        var names = sets.Keys.ToList();
        // Only what a feature has itself was changed by it.
        var shared = SharedEdits(names.ToDictionary(n => n, n => Ancestry(Store.GetFeature(n)).SelectMany(f => f.Changes).ToHashSet()), combined);
        var parts = sets.Select(s => (Name: (string?)s.Key, Set: s.Value)).ToList();
        if (release != null) parts.Add((null, release));
        // A part that is all there is cannot clash with the others.
        if (parts.Any(p => p.Set.SetEquals(combined.ChangeSet)) || parts.Count < 2)
            return new FeatureCheckReport(names, Array.Empty<FeatureBreak>(), shared, combined.Conflicts, combined.Files.Count, null);
        try
        {
            var breaks = new List<FeatureBreak>();
            foreach (var group in InGroups ? Groups(parts, combined) : new List<List<(string? Name, HashSet<string> Set)>> { parts })
            {
                if (group.Count < 2) continue;
                if (Known(group) is { } known) { breaks.AddRange(known); continue; }
                var all = group.Count == parts.Count ? combined : _materializer.Combine(group.SelectMany(p => p.Set).ToHashSet());
                var snaps = group.Select(p => (p.Name, Snap: _materializer.Build(p.Set))).Prepend((Name: null, Snap: all)).ToList();
                var differ = all.ChangeSet.Where(c => group.Any(p => !p.Set.Contains(c))).Select(Store.GetChange).ToList();
                var views = CodeView.Read(snaps, Touched(differ, snaps.Select(s => s.Snap).ToList()), Languages, SnapshotCache.CodeOf(Store, Languages));
                var found = new BreakFinder(Store, views[0], views.Skip(1).ToList()).Find();
                Keep(group, found);
                breaks.AddRange(found);
            }
            var (open, accepted) = Accepted(breaks, combined);
            return new FeatureCheckReport(names, open.OrderBy(b => b.At, StringComparer.Ordinal).ToList(), shared, combined.Conflicts, combined.Files.Count, null) { Accepted = accepted };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new FeatureCheckReport(names, Array.Empty<FeatureBreak>(), shared, combined.Conflicts, combined.Files.Count, $"the features' code could not be checked against each other ({e.GetBaseException().Message})");
        }
    }

    // ---- what was found the last time ---------------------------------------------------------------------

    private sealed record KeptBreak(string At, string? User, string Problem, string? By, string From, string To, string Name);

    /// <summary>Names what a group of features was when it was checked: none of it can change without another name.</summary>
    private string CheckPath(List<(string? Name, HashSet<string> Set)> group)
        => Path.Combine(Store.CacheDir, SnapshotCache.VersionOf(Languages), "checks", Hashing.Sha256(string.Join("\n", group.Select(p => p.Name + " " + SnapshotCache.KeyOf(p.Set)).Order(StringComparer.Ordinal).Concat(Store.Resolutions().Select(r => r.Id))))[..32] + ".json");

    private List<FeatureBreak>? Known(List<(string? Name, HashSet<string> Set)> group)
    {
        if (!InGroups) return null;
        try
        {
            var path = CheckPath(group);
            return !File.Exists(path) ? null : Json.Read<List<KeptBreak>>(path).Select(b => new FeatureBreak(b.At, b.User, b.Problem, b.By != null ? Store.GetChange(b.By) : null) { From = b.From, To = b.To, Name = b.Name }).ToList();
        }
        catch (Exception e) when (e is CgException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void Keep(List<(string? Name, HashSet<string> Set)> group, List<FeatureBreak> found)
    {
        if (!InGroups) return;
        try
        {
            var path = CheckPath(group);
            Json.Write(path, found.Select(b => new KeptBreak(b.At, b.User, b.Problem, b.By?.Id, b.From, b.To, b.Name)).ToList());
            foreach (var old in Directory.GetFiles(Path.GetDirectoryName(path)!).OrderByDescending(File.GetLastWriteTimeUtc).Skip(200)) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* it only saves time */ }
    }

    /// <summary>False checks all features against all others at once, which gives the same and takes longer.</summary>
    internal bool InGroups { get; set; } = true;

    /// <summary>
    /// Features that may have to do with each other. Two do when both changed the same thing, or when code that one of
    /// them changed has a word in it by which other code comes across what the other one changed (Project.About). Only
    /// what the features changed is looked at, so features that have nothing to do with each other cost next to nothing.
    /// </summary>
    private List<List<(string? Name, HashSet<string> Set)>> Groups(List<(string? Name, HashSet<string> Set)> parts, Snapshot combined)
    {
        var common = new HashSet<string>(parts[0].Set);
        foreach (var p in parts.Skip(1)) common.IntersectWith(p.Set);
        var before = _materializer.Build(common);
        var cache = SnapshotCache.CodeOf(Store, Languages);
        var views = new[] { combined, before }.Select(s => CodeView.Outline(s, Languages, cache)).ToList();

        // A method that only got another body is to everyone else what it was.
        var faces = views.Select(v =>
        {
            var inside = v.Project.Symbols.ToLookup(s => s.Unit);
            return new Func<IEnumerable<Resolve.Symbol>, Dictionary<string, string?>>(symbols => symbols.Where(s => s.IsUnit).GroupBy(s => v.UnitOf(s) ?? "").ToDictionary(g => g.Key, g => g.Count() == 1 ? v.Project.Face(g.First(), inside) : null));
        }).ToList();

        // Changes that the same features have are looked at together: a line of work that many branches started from is one.
        var holders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in combined.ChangeSet.Where(c => !common.Contains(c))) holders[c] = string.Concat(parts.Select(p => p.Set.Contains(c) ? '1' : '0'));
        var bunches = holders.Where(h => h.Value.Contains('1')).GroupBy(h => h.Value, h => h.Key).ToList();
        var about = new List<(HashSet<string> Units, HashSet<string> Names, HashSet<string> Words)>();
        foreach (var bunch in bunches)
        {
            var (units, files) = Touched(bunch.Select(Store.GetChange).ToList(), new List<Snapshot> { combined, before });
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = views.Select(v => v.Project.Symbols.Where(s => files.Contains(s.File) && v.UnitOf(s) is { } u && units.Contains(u)).ToList()).ToList();
            var (now, was) = (faces[0](changed[0]), faces[1](changed[1]));
            var same = now.Where(f => f.Value != null && was.GetValueOrDefault(f.Key) == f.Value).Select(f => f.Key).ToHashSet();
            for (var i = 0; i < views.Count; i++)
            {
                var view = views[i];
                // With another member, or one that asks for something else, its type is another one as well.
                var other = changed[i].Where(s => !same.Contains(view.UnitOf(s)!)).ToList();
                names.UnionWith(view.Project.About(other.Concat(other.Select(s => s.Owner).OfType<Resolve.Symbol>())));
                names.UnionWith(view.Project.SaidOf(files));
                foreach (var id in units) if (view.Snap.Units.TryGetValue(id, out var unit)) words.UnionWith(WordsIn(unit.Text));
            }
            // A file that is new or gone is known by its name.
            foreach (var path in files.Where(f => combined.Files.ContainsKey(f) != before.Files.ContainsKey(f))) names.Add(Path.GetFileNameWithoutExtension(path));
            // A name of several words, such as card-title, is found by any of them.
            var parted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names) parted.UnionWith(WordsIn(n));
            about.Add((units, parted, words));
        }
        var group = Enumerable.Range(0, parts.Count).ToArray();
        int Of(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        for (var a = 0; a < bunches.Count; a++)
            for (var b = a + 1; b < bunches.Count; b++)
            {
                var (one, two) = (bunches[a].Key, bunches[b].Key);
                // Where a feature has both, it lives with them already.
                if (Enumerable.Range(0, parts.Count).Any(i => one[i] == '1' && two[i] == '1')) continue;
                if (!about[a].Units.Overlaps(about[b].Units) && !about[a].Names.Overlaps(about[b].Words) && !about[b].Names.Overlaps(about[a].Words)) continue;
                var both = Enumerable.Range(0, parts.Count).Where(i => one[i] == '1' || two[i] == '1').ToList();
                foreach (var i in both.Skip(1)) group[Of(i)] = Of(both[0]);
            }
        return Enumerable.Range(0, parts.Count).GroupBy(Of).Select(g => g.Select(i => parts[i]).ToList()).ToList();
    }

    /// <summary>The units and files that some changes made, edited, renamed, moved or removed, with all that is in what was renamed, moved or removed.</summary>
    private static (HashSet<string> Units, HashSet<string> Files) Touched(List<Change> changes, List<Snapshot> snaps)
    {
        var units = new HashSet<string>(StringComparer.Ordinal);
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var op in changes.SelectMany(c => c.Ops))
        {
            if (op.Path != null) files.Add(op.Path);
            foreach (var s in snaps)
            {
                var id = s.Resolve(op.Unit);
                if (op.Kind == OpKind.FileRemove) foreach (var u in s.UnitsIn(op.Path!)) units.Add(u.Id);
                if (!s.Units.TryGetValue(id, out var unit)) continue;
                files.Add(unit.Path);
                if (op.Kind == OpKind.Edit && op.Placement) continue;
                if (op.Kind is OpKind.Rename or OpKind.Move or OpKind.UnitRemove) foreach (var u in s.SelfAndDescendants(id)) units.Add(u.Id);
                else units.Add(id);
            }
        }
        return (units, files);
    }

    private List<SharedEdit> SharedEdits(Dictionary<string, HashSet<string>> sets, Snapshot combined)
    {
        var common = sets.Count == 0 ? new HashSet<string>() : sets.Values.Skip(1).Aggregate(new HashSet<string>(sets.Values.First()), (a, b) => { a.IntersectWith(b); return a; });
        var by = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var (name, set) in sets)
            foreach (var c in set.Where(c => !common.Contains(c)).Select(Store.GetChange))
                foreach (var op in c.Ops.Where(o => o.Kind == OpKind.Edit && !o.Placement))
                    (by.TryGetValue(combined.Resolve(op.Unit), out var who) ? who : by[combined.Resolve(op.Unit)] = new SortedSet<string>(StringComparer.Ordinal)).Add(name);
        var clashes = combined.Conflicts.Select(c => combined.Resolve(c.Unit)).ToHashSet();
        return by.Where(x => x.Value.Count > 1 && !clashes.Contains(x.Key) && combined.Units.TryGetValue(x.Key, out var u) && u.Kind != "file"
                && x.Value.Select(n => string.Join(",", sets[n].Where(c => !common.Contains(c) && Store.GetChange(c).Ops.Any(o => o.Kind == OpKind.Edit && !o.Placement && combined.Resolve(o.Unit) == x.Key)).OrderBy(c => c, StringComparer.Ordinal))).Distinct().Count() > 1)
            .Select(x => new SharedEdit($"{combined.Units[x.Key].Path} {combined.Units[x.Key].Kind} {combined.Units[x.Key].Name}", x.Value.ToList()))
            .OrderBy(s => s.At, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// After a recording: other features that changed what the new changes use, or use what they changed. Only those
    /// are looked at, so a recording that touches nobody else's code costs nothing.
    /// </summary>
    private (List<string> Clashes, string? Warning) ClashesWithOthers(string head, Snapshot after, List<Change> changes)
    {
        // The recording is done by now: nothing here may make it look as if it failed.
        try { return FindClashes(head, after, changes); }
        catch (Exception e) when (e is not OutOfMemoryException) { return (new List<string>(), $"the features could not be checked against each other ({e.GetBaseException().Message})"); }
    }

    private (List<string>, string?) FindClashes(string head, Snapshot after, List<Change> changes)
    {
        // A member added to an interface or taken from a class changes the interface or class.
        static IEnumerable<string> Changed(Change c) => c.Touches.Concat(c.Ops.Where(o => o.Kind is OpKind.UnitAdd or OpKind.UnitRemove && o.Parent != null).Select(o => o.Parent!));
        var touched = changes.SelectMany(Changed).ToHashSet(StringComparer.Ordinal);
        var used = changes.SelectMany(c => c.Uses ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
        var near = new List<string>();
        foreach (var other in Store.AllFeatures().Select(f => f.Name))
        {
            if (other == head || head.StartsWith(other + "/", StringComparison.Ordinal) || other.StartsWith(head + "/", StringComparison.Ordinal)) continue;
            var theirs = FullSet(Store.GetFeature(other)).Where(c => !after.ChangeSet.Contains(c) && Store.HasChange(c)).Select(Store.GetChange);
            if (Links(other, touched) || Links(head, theirs.SelectMany(Changed).ToHashSet(StringComparer.Ordinal)) || theirs.Any(c => Changed(c).Any(u => used.Contains(u) || used.Contains(after.Resolve(u))) || c.Uses != null && c.Uses.Any(u => touched.Contains(u) || touched.Contains(after.Resolve(u))))) near.Add(other);
        }
        // One uses what the other one changed and does not have it.
        bool Links(string feature, HashSet<string> changed) => Ancestry(Store.GetFeature(feature)).SelectMany(f => f.Needs).SelectMany(n => n.Links).Any(l => changed.Contains(l.To));
        if (near.Count == 0) return (new List<string>(), null);
        near = near.Where(n => !near.Any(o => o.StartsWith(n + "/", StringComparison.Ordinal))).ToList();
        var mine = changes.SelectMany(c => c.Touches).Select(after.Resolve).ToHashSet(StringComparer.Ordinal);
        var ids = changes.Select(c => c.Id).ToHashSet();
        var lines = new List<string>();
        // One at a time: two of the others may clash with each other, which is not this recording's doing.
        foreach (var other in near)
        {
            var sets = new Dictionary<string, HashSet<string>> { [head] = AsWritten(Store.GetFeature(head)), [other] = AsWritten(Store.GetFeature(other)) };
            var report = Check(sets, null, _materializer.Combine(sets.Values.SelectMany(s => s).ToHashSet()));
            if (report.Skipped != null) return (lines, report.Skipped);
            lines.AddRange(report.Breaks.Where(b => mine.Contains(b.From) || mine.Contains(b.To) || b.By != null && ids.Contains(b.By.Id)).Select(b => $"{b}  [{b.Id}]"));
        }
        return (lines.Distinct().ToList(), null);
    }
}

/// <summary>The code of one feature, or of all together, with what each line belongs to.</summary>
internal sealed class CodeView
{
    public string? Name;
    public Snapshot Snap = null!;
    public CodeMap Map = null!;
    public readonly Dictionary<string, List<(string Unit, int Line)>> Lines = new(StringComparer.Ordinal);

    public string? UnitAt(string path, int line)
        => Lines.TryGetValue(path, out var map) && line >= 0 && line < map.Count ? map[line].Unit : null;

    /// <summary>The unit that declares a symbol; for a file, the file.</summary>
    public string? UnitOf(Resolve.Symbol s) => s.IsFile ? Snap.Files.GetValueOrDefault(s.File) : UnitAt(s.File, s.Line);

    public string TextAt(string path, int line)
        => UnitAt(path, line) is { } u && Lines[path][line].Line is var own && Own(u) is var text && own < text.Count ? text[own].Trim() : "";

    private Dictionary<ParsedUnit, string>? _fileOf;

    public string? FileOf(ParsedUnit unit)
        => (_fileOf ??= Map.Files.SelectMany(f => f.Root.SelfAndDescendants().Select(u => (u, f.Path))).ToDictionary(x => x.u, x => x.Path)).GetValueOrDefault(unit);

    private readonly Dictionary<string, List<string>> _own = new(StringComparer.Ordinal);
    private List<string> Own(string unit) => _own.TryGetValue(unit, out var t) ? t : _own[unit] = VersionControl.Text.Lines.Split(Snap.Units[unit].Text);

    private readonly Dictionary<string, HashSet<string>> _has = new(StringComparer.Ordinal);

    /// <summary>The unit still has this line of its own.</summary>
    public bool HasLine(string unit, string text)
        => Snap.Units.ContainsKey(unit) && (_has.TryGetValue(unit, out var set) ? set : _has[unit] = Own(unit).Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal)).Contains(text);

    /// <summary>One version of the code with everything it declares, and no links.</summary>
    public static (Snapshot Snap, Project Project, Func<Resolve.Symbol, string?> UnitOf) Outline(Snapshot snap, LanguageRegistry languages, CodeCache cache)
    {
        var view = new CodeView { Snap = snap };
        var files = snap.Files.Keys.OrderBy(p => p, StringComparer.Ordinal).AsParallel().AsOrdered().Select(p => CodeMap.Read(p, snap.Render(p), languages, cache)).ToList();
        string? UnitOf(Resolve.Symbol s)
        {
            // Only looked at in the files that were changed.
            if (!s.IsFile && !view.Lines.ContainsKey(s.File)) snap.Render(s.File, view.Lines[s.File] = new List<(string, int)>());
            return view.UnitOf(s);
        }
        return (snap, CodeMap.Prepare(files, cache), UnitOf);
    }

    /// <summary>
    /// Reads several versions of the code. A file that is the same in more than one is parsed once, and links are only
    /// looked for in the files that differ or say the name of something that does.
    /// </summary>
    /// <param name="touched">The units and files in which the versions differ.</param>
    /// <param name="loose">Also what names may stand for where that is not certain.</param>
    public static List<CodeView> Read(List<(string? Name, Snapshot Snap)> versions, (HashSet<string> Units, HashSet<string> Files) touched, LanguageRegistry languages, CodeCache cache, bool loose = false)
    {
        var views = versions.Select(v => new CodeView { Name = v.Name, Snap = v.Snap }).ToList();
        var texts = new List<List<(string Path, string Text)>>();
        foreach (var v in views)
        {
            var files = new List<(string, string)>();
            foreach (var path in v.Snap.Files.Keys.OrderBy(p => p, StringComparer.Ordinal))
                files.Add((path, v.Snap.Render(path, v.Lines[path] = new List<(string, int)>())));
            texts.Add(files);
        }
        var parsed = texts.SelectMany(t => t).Distinct().ToList().AsParallel().Select(f => (f, CodeMap.Read(f.Path, f.Text, languages, cache))).ToList().ToDictionary(x => x.f, x => x.Item2);
        var projects = new Project[views.Count];
        Parallel.For(0, views.Count, i => projects[i] = CodeMap.Prepare(texts[i].Select(f => parsed[f]), i == 0 ? cache : null));

        // The same files in every version: what one of them would not say could not be told from what is gone.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < views.Count; i++) names.UnionWith(projects[i].About(projects[i].Symbols.Where(s => views[i].UnitOf(s) is { } u && touched.Units.Contains(u))));
        var wanted = new HashSet<string>(touched.Files, StringComparer.Ordinal);
        foreach (var p in projects) wanted.UnionWith(p.FilesSaying(names));
        // And what pages, scripts and style sheets say of each other: file names, classes, ids.
        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in projects) said.UnionWith(p.SaidOf(touched.Files));
        foreach (var p in projects) wanted.UnionWith(p.FilesMentioning(said));
        Parallel.For(0, views.Count, i => { projects[i].Finish(wanted, linksOnly: !loose); views[i].Map = CodeMap.Of(projects[i]); });
        return views;
    }
}
