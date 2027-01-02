using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

/// <summary>How a feature stands against one it needs.</summary>
/// <param name="Changed">Code it uses that the other feature has changed since: the link, and the last change.</param>
/// <param name="Gone">Code it uses that the other feature no longer has.</param>
/// <param name="Missing">The other feature no longer exists.</param>
public sealed record NeedState(FeatureNeed Need, List<(FeatureLink Link, Change Now)> Changed, List<FeatureLink> Gone, bool Missing);

/// <param name="Doubts">What may be a use of another feature's code and is not certain.</param>
public sealed record FeatureNeeds(string Feature, List<NeedState> Needs, List<string> Doubts, List<AlongFeature> Along);

/// <summary>A feature that comes along because others need it.</summary>
public sealed record AlongFeature(string Name, List<string> NeededBy);

/// <summary>
/// Features that need other features. /Banner's code can use what only /CTA has: its branch holds none of that. What is kept is
/// the link, with the feature and in no commit, and a release of /Banner takes the branch of /CTA along as it is then.
/// </summary>
public sealed partial class Repository
{
    // ---- finding links ----------------------------------------------------------------------------------

    private sealed record Reach(List<FeatureNeed> Needs, List<string> Doubts);

    /// <summary>One use of something that a feature does not have itself.</summary>
    private sealed record Use(string From, string FromName, string At, string To, string ToName, string Kind, string Name, string? Seen, string On, bool Sure, bool Test);

    /// <summary>
    /// What a feature's own code uses that only other features have, worked out from the code as it is now. What is known
    /// already is kept: what somebody declared, which version the code was written against, and what has been removed since.
    /// </summary>
    /// <param name="written">The units that were just written: they fit what the other features have now.</param>
    private Reach ReachOf(Feature f, HashSet<string>? written = null)
    {
        if (written != null) return LookAround(f, written);
        // Within one command, more than one thing may ask.
        var at = Hashing.Sha256(Json.Serialize(Store.AllFeatures().Select(o => (o.Name, o.BaseRelease, string.Join(' ', o.Changes))).Select(o => o.ToString())) + Json.Serialize(f.Needs) + Json.Serialize(Store.GetDecisions().Known) + f.Name + f.Tip + string.Join(' ', f.Changes));
        return _reach.TryGetValue(at, out var known) ? known : _reach[at] = LookAround(f, null);
    }

    /// <summary>How many versions of the whole code are read side by side: each is all of it in memory.</summary>
    private const int AtOnce = 4;

    private readonly Dictionary<string, Reach> _reach = new(StringComparer.Ordinal);

    // ---- what was read ----

    private Resolve.CodeCache? _code;
    private int _codeKept;
    private readonly Dictionary<string, List<string>> _inRelease = new(StringComparer.Ordinal);

    /// <summary>What a release holds. Read once while many features are looked at: most begin at the same one.</summary>
    private List<string> ChangesIn(string release)
        => _codeKept == 0 ? Store.GetRelease(release).ChangeSet : _inRelease.TryGetValue(release, out var had) ? had : _inRelease[release] = Store.GetRelease(release).ChangeSet;

    /// <summary>How files split into units and tokens.</summary>
    private Resolve.CodeCache Code => _code ?? SnapshotCache.CodeOf(Store, Languages);

    /// <summary>Keeps every file that is read until it is disposed: for what looks at the code of many features, which have most files in common.</summary>
    private CodeKept KeepCode()
    {
        if (_codeKept++ == 0) _code = SnapshotCache.CodeOf(Store, Languages);
        return new CodeKept(this);
    }

    private readonly struct CodeKept(Repository repo) : IDisposable
    {
        public void Dispose()
        {
            if (--repo._codeKept > 0) return;
            repo._code = null;
            repo._inRelease.Clear();
        }
    }

    private Reach LookAround(Feature f, HashSet<string>? written)
    {
        using var _ = KeepCode();
        var have = FullSet(f);
        var here = _materializer.Build(have);
        var own = f.Changes.Where(Store.HasChange).Select(Store.GetChange).ToList();
        var mine = own.SelectMany(c => c.Touches).Select(here.Resolve).Where(here.Units.ContainsKey).ToHashSet(StringComparer.Ordinal);
        var above = Ancestry(f).Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var others = Store.AllFeatures().Where(o => !above.Contains(o.Name)).ToList();

        // Only features that made something whose name the code says can have what it uses.
        var said = mine.SelectMany(u => WordsIn(here.Units[u].Text)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Says(string name) => WordsIn(name).Any(said.Contains);
        var called = here.Units.Values.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Near(Feature o)
        {
            var ops = o.Changes.Where(c => !have.Contains(c) && Store.HasChange(c)).SelectMany(c => Store.GetChange(c).Ops).ToList();
            var types = ops.Where(p => p.Kind == OpKind.UnitAdd && p.UnitKind is not ("namespace" or "package" or "module")).Select(p => p.Unit).ToHashSet(StringComparer.Ordinal);
            return ops.Any(p => p.Kind switch
            {
                // A namespace that both write into says nothing.
                OpKind.UnitAdd when p.UnitKind is "namespace" or "package" or "module" => p.Name != null && !called.Contains(p.Name) && Says(p.Name),
                // Something new of that name. A member of something that is new itself is only come across by way of that,
                // and when the feature has something called the same, that is meant rather.
                OpKind.UnitAdd => p.Name != null && (p.Parent == null || !types.Contains(p.Parent) || !called.Contains(p.Name)) && Says(p.Name),
                OpKind.Rename => p.Name != null && Says(p.Name),
                // Something that this feature has, too, and that the other one has changed.
                OpKind.Edit => !p.Placement && !mine.Contains(p.Unit) && here.Units.GetValueOrDefault(here.Resolve(p.Unit)) is { Kind: not "file" } u && Says(u.Name),
                _ => false,
            });
        }
        var near = said.Count == 0 ? [] : others.Where(Near).ToList();
        // What was worked out before from the same code still holds.
        var looked = near;
        if (written == null && ReachPath(f, looked, f.Needs) is { } place && KeptReach(place) is { } kept) return kept;
        var groups = Apart(near, have, here, Says);
        if (groups.Count > AtOnce)
        {
            // All at once first: most of them only have something that is called the same.
            var some = Across(f, here, mine, [near], false).Select(u => u.On).ToHashSet();
            near = near.Where(o => some.Contains(o.Name)).ToList();
            groups = Apart(near, have, here, Says);
        }
        var places = near.Select((o, i) => (o.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
        var uses = Across(f, here, mine, groups, true);
        if (uses.Any(u => !u.Sure)) uses = LookAgain(f, here, mine, uses, some => Apart(some, have, here, Says));
        uses = uses.OrderBy(u => places.GetValueOrDefault(u.On, near.Count)).ToList();

        var needs = f.Needs.Where(n => n.Declared).ToDictionary(n => n.On, n => new FeatureNeed { On = n.On, Declared = true }, StringComparer.Ordinal);
        var doubts = new List<string>();
        foreach (var same in uses.Where(u => u.Sure).GroupBy(u => (u.From, u.Name)))
        {
            var on = same.Select(u => u.On).Distinct().ToList();
            if (on.Count > 1)
            {
                // What somebody declared, or what it used before, decides.
                var known = on.Where(o => f.Needs.Any(n => n.On == o && (n.Declared || n.Links.Any(l => l.From == same.Key.From)))).ToList();
                if (known.Count != 1)
                {
                    var u = same.First();
                    doubts.Add($"{u.FromName} ({u.At}) uses {u.Kind} {u.Name}, which {string.Join(" and ", on.Select(o => $"'/{o}'"))} each have: 'cg feature depend <one of them>' says which");
                    continue;
                }
                on = known;
            }
            foreach (var u in same.Where(u => u.On == on[0])) Link(u.On, u.From, u.FromName, u.To, u.ToName, LinkBasis.Resolved, u.Seen, u.Test);
        }
        foreach (var u in uses.Where(u => u is { Sure: false, Test: false } && needs.GetValueOrDefault(u.On) is null or { OnlyTests: true }).DistinctBy(u => (u.On, u.From)).Take(5))
            doubts.Add($"{u.FromName} ({u.At}) may use {u.Kind} {u.ToName} of '/{u.On}'; if it does: cg feature depend /{u.On}");

        // What somebody said it needs although its code does not show it.
        foreach (var d in InForce().Where(d => d.Kind == DecisionKind.Needs && mine.Contains(here.Resolve(d.From)) && !here.Units.ContainsKey(here.Resolve(d.To))))
            if (others.FirstOrDefault(o => o.Changes.Any(c => Store.HasChange(c) && Store.GetChange(c).Ops.Any(p => p.Unit == d.To && p.Kind is OpKind.UnitAdd or OpKind.FileAdd))) is { } o)
                Link(o.Name, here.Resolve(d.From), d.FromName, d.To, d.ToName, LinkBasis.Declared, _materializer.Build(FullSet(o)) is var there && there.Units.TryGetValue(there.Resolve(d.To), out var unit) ? unit.LastEditBy ?? unit.CreatedBy : null);

        // What it used and the other feature has removed: nothing but the link knows of it.
        foreach (var n in f.Needs)
            foreach (var l in n.Links.Where(l => !Knows(n.On, l) && here.Units.ContainsKey(here.Resolve(l.From)) && written?.Contains(here.Resolve(l.From)) != true && !here.Units.ContainsKey(here.Resolve(l.To))))
                if (!Store.HasFeature(n.On) || _materializer.Build(FullSet(Store.GetFeature(n.On))) is var there && !there.Units.ContainsKey(there.Resolve(l.To))) At(n.On).Links.Add(l);
        foreach (var n in needs.Values) n.Links = n.Links.OrderBy(l => l.FromName, StringComparer.Ordinal).ThenBy(l => l.ToName, StringComparer.Ordinal).ThenBy(l => l.To, StringComparer.Ordinal).ToList();
        var reach = new Reach(needs.Values.OrderBy(n => n.On, StringComparer.Ordinal).ToList(), doubts);
        if (written == null) Keep(ReachPath(f, looked, f.Needs), reach);
        // For the next time, when these are what it is known to need.
        Keep(ReachPath(f, looked, reach.Needs), reach);
        return reach;

        FeatureNeed At(string on) => needs.TryGetValue(on, out var n) ? n : needs[on] = new FeatureNeed { On = on };
        bool Knows(string on, FeatureLink l) => needs.TryGetValue(on, out var n) && n.Links.Any(x => x.From == l.From && x.To == l.To);
        void Link(string on, string from, string fromName, string to, string toName, LinkBasis basis, string? seen, bool test = false)
        {
            var need = At(on);
            if (need.Links.Any(l => l.From == from && l.To == to)) return;
            var before = written?.Contains(from) == true ? null : f.Needs.FirstOrDefault(n => n.On == on)?.Links.FirstOrDefault(l => l.From == from && l.To == to)?.Seen;
            need.Links.Add(new FeatureLink { From = from, FromName = fromName, To = to, ToName = toName, Basis = basis, Seen = before != null && Store.HasChange(before) ? before : seen, Test = test });
        }
    }

    /// <summary>
    /// What a name means can depend on a third feature: cart.Last().Pay() on one that has the cart, and one that has what is
    /// in it. So what was a guess is looked at once more with all that the feature needs there, which makes most of them
    /// certain, one way or the other.
    /// </summary>
    private List<Use> LookAgain(Feature f, Snapshot here, HashSet<string> mine, List<Use> uses, Func<List<Feature>, List<List<Feature>>> apart)
    {
        var needed = WithNeeds(uses.Where(u => u.Sure).Select(u => u.On).Concat(f.Needs.Select(n => n.On)), f.Name);
        if (needed.Count == 0) return uses;
        var groups = apart(uses.Where(u => !u.Sure).Select(u => u.On).Distinct().Select(Store.GetFeature).ToList()).Select(g => needed.Where(o => g.TrueForAll(x => x.Name != o.Name)).Concat(g).ToList()).ToList();
        var asked = uses.Where(u => !u.Sure).Select(u => (u.From, u.To)).ToHashSet();
        var seen = Across(f, here, mine, groups, true).Where(u => asked.Contains((u.From, u.To))).GroupBy(u => (u.From, u.To)).Select(g => g.OrderByDescending(u => u.Sure).First());
        return uses.Where(u => u.Sure).Concat(seen).ToList();
    }

    /// <summary>These features and all that they are known to need, without the one that asks.</summary>
    private List<Feature> WithNeeds(IEnumerable<string> names, string besides)
    {
        var all = new Dictionary<string, Feature>(StringComparer.Ordinal);
        var next = new Stack<string>(names);
        while (next.TryPop(out var name))
            if (name != besides && !all.ContainsKey(name) && Store.HasFeature(name)) foreach (var n in (all[name] = Store.GetFeature(name)).Needs) next.Push(n.On);
        return all.Values.ToList();
    }

    /// <summary>
    /// Names what the needs of a feature are worked out from: its own code, that of the features which may have what it uses
    /// with what those need, and what people said about it. Null when that can't be told from these.
    /// </summary>
    private string? ReachPath(Feature f, List<Feature> near, List<FeatureNeed> needs)
    {
        if (InForce().Any(d => d.Kind == DecisionKind.Needs)) return null;
        var from = near.Concat(WithNeeds(near.Select(o => o.Name).Concat(needs.Select(n => n.On)), f.Name)).Concat(Store.AllFeatures().Where(o => o.Pulls.Count > 0)).Concat(Ancestry(f))
            .DistinctBy(o => o.Name).OrderBy(o => o.Name, StringComparer.Ordinal).Select(o => o.Name + " " + SnapshotCache.KeyOf(FullSet(o)));
        var key = string.Join('\n', from.Prepend(f.Name + " " + SnapshotCache.KeyOf(FullSet(f)))) + Json.Serialize(needs) + Json.Serialize(Store.GetDecisions().Known) + string.Join(' ', Store.Resolutions().Select(r => r.Id)) + SnapshotCache.SeenOf(Store);
        return Path.Combine(Store.CacheDir, SnapshotCache.VersionOf(Languages), "needs", Hashing.Sha256(key)[..32] + ".json");
    }

    private static Reach? KeptReach(string path)
    {
        try { return File.Exists(path) ? Json.Read<Reach>(path) : null; }
        catch (Exception e) when (e is CgException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static void Keep(string? path, Reach reach)
    {
        if (path == null) return;
        try
        {
            Json.Write(path, reach);
            foreach (var old in Directory.GetFiles(Path.GetDirectoryName(path)!).OrderByDescending(File.GetLastWriteTimeUtc).Skip(1000)) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* it only saves time */ }
    }

    /// <summary>
    /// Shares features out so that those in one group can be looked at together: two that both have a class of the same name
    /// would make either one doubtful, and of two that changed the same thing only the later would be seen.
    /// </summary>
    /// <param name="says">Whether the code that is looked at says a name: others make nothing doubtful.</param>
    private List<List<Feature>> Apart(List<Feature> features, HashSet<string> have, Snapshot here, Func<string, bool> says)
    {
        var groups = new List<(List<Feature> Features, Dictionary<string, string> Has)>();
        foreach (var o in features)
        {
            var ops = FullSet(o).Where(c => !have.Contains(c) && Store.HasChange(c)).Order(StringComparer.Ordinal).SelectMany(c => Store.GetChange(c).Ops.Select(p => (Change: c, Op: p))).ToList();
            static bool IsSpace(Op p) => p.UnitKind is "namespace" or "package" or "module";
            var made = ops.Where(x => x.Op.Kind == OpKind.UnitAdd && !IsSpace(x.Op)).Select(x => x.Op.Unit).ToHashSet(StringComparer.Ordinal);
            var has = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Add(string key, string what) => has[key] = has.TryGetValue(key, out var more) ? more + " " + what : what;
            foreach (var (change, p) in ops)
                if (p.Kind == OpKind.UnitAdd && !IsSpace(p) && p.Name != null && (p.Parent == null || !made.Contains(p.Parent)) && says(p.Name)) Add("name " + p.Name, p.Unit);
                else if (p.Kind == OpKind.Rename && p.Name != null) { Add("name " + p.Name, p.Unit); Add("unit " + here.Resolve(p.Unit), change); }
                else if (p.Kind is OpKind.Edit or OpKind.UnitRemove or OpKind.Move && !p.Placement && here.Units.ContainsKey(here.Resolve(p.Unit))) Add("unit " + here.Resolve(p.Unit), change);
                else if (p.Kind is OpKind.FileAdd or OpKind.FileRemove) Add("file " + p.Path, p.Unit);
            var group = groups.Find(g => has.All(x => !g.Has.TryGetValue(x.Key, out var other) || other == x.Value));
            if (group.Features == null) groups.Add(group = ([], new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)));
            group.Features.Add(o);
            foreach (var (key, what) in has) group.Has[key] = what;
        }
        return groups.Select(g => g.Features).ToList();
    }

    private static IEnumerable<string> WordsIn(string text)
    {
        for (var at = 0; at < text.Length; at++)
        {
            if (!char.IsLetterOrDigit(text[at]) && text[at] != '_') continue;
            var from = at;
            while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_')) at++;
            yield return text[from..at];
        }
    }

    /// <summary>
    /// What some of a feature's code uses once other changes are there as well, and what is not among its own: things that others
    /// made, and things it has itself that only fit its code as others have changed them.
    /// </summary>
    /// <param name="groups">The others: those of a group are there at the same time.</param>
    /// <param name="exact">Compares with the feature's code without them as well; if not, it is only to see which are worth a closer look, and may name too many.</param>
    private List<Use> Across(Feature f, Snapshot here, HashSet<string> mine, List<List<Feature>> groups, bool exact)
    {
        if (groups.Count == 0) return [];
        var versions = groups.Select(g => _materializer.Combine(g.SelectMany(FullSet).Concat(here.ChangeSet).ToHashSet())).ToList();
        if (exact) versions.Add(here);
        var views = new CodeView[versions.Count];
        var code = Code;
        Parallel.For(0, views.Length, new ParallelOptions { MaxDegreeOfParallelism = AtOnce }, i =>
        {
            var files = mine.Select(u => versions[i].Units.GetValueOrDefault(versions[i].Resolve(u))?.Path).OfType<string>().ToHashSet(StringComparer.Ordinal);
            views[i] = CodeView.Read([(null, versions[i])], (new HashSet<string>(StringComparer.Ordinal), files), Languages, code, loose: true)[0];
        });
        return groups.SelectMany((g, i) => UsesIn(f, here, mine, views[i], exact ? views[^1] : null).Where(u => g.Exists(o => o.Name == u.On))).ToList();
    }

    private List<Use> UsesIn(Feature f, Snapshot here, HashSet<string> mine, CodeView view, CodeView? alone)
    {
        var all = view.Snap;
        var has = here.Units.Keys.Select(all.Resolve).ToHashSet(StringComparer.Ordinal);
        var names = here.Units.Values.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var from = mine.Select(u => (Id: all.Resolve(u), Own: u)).DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.Own, StringComparer.Ordinal);
        var files = from.Keys.Select(u => all.Units.GetValueOrDefault(u)?.Path).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var rulings = RulingsOn(here, all);
        var found = new Dictionary<(string, string), Use>();

        string? User(CodeView v, string file, int line) => v.UnitAt(file, line) is { } u && all.Resolve(u) is var id && from.ContainsKey(id) ? id : null;
        string? Used(CodeView v, Resolve.Symbol s) => v.UnitOf(s) is { } u ? all.Resolve(u) : null;
        // With the others there, a page or method that they changed too has their lines as well: what those use is theirs.
        var lines = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        bool Wrote(string user, string file, int line)
        {
            if (view.TextAt(file, line) is not { Length: > 0 } text) return true;
            if (!lines.TryGetValue(user, out var own))
                lines[user] = own = VersionControl.Text.Lines.Split(here.Units[from[user]].Text).Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
            return own.Contains(text);
        }
        void Found(string user, string used, string file, int line, bool sure)
        {
            if (!all.Units.TryGetValue(used, out var unit) || found.ContainsKey((user, used))) return;
            var own = from[user];
            var made = !has.Contains(used);
            // Something it has itself: only what others have done to it since can be what is needed.
            if (!made && (unit.LastEditBy == null || here.ChangeSet.Contains(unit.LastEditBy))) return;
            if (!sure && (!made || names.Contains(unit.Name))) return;
            if (OwnerOf(made ? unit.CreatedBy : unit.LastEditBy!, f.Name) is not { } on || rulings.No(here.Units[own], used)) return;
            found[(user, used)] = new Use(own, Called(here, here.Units[own]), $"{file}:{line + 1}", used, Called(all, unit), unit.Kind, unit.Name, unit.LastEditBy ?? unit.CreatedBy, on, sure, TestCode.Is(file));
        }

        static string Key(string? unit, Resolve.Symbol s) => unit + "#" + s.Label;
        var known = (alone?.Map.Uses ?? []).Where(u => u.Sure).Select(u => (User(alone!, u.FromFile, u.Line), Key(Used(alone!, u.To), u.To))).ToHashSet();
        foreach (var u in view.Map.Uses.Where(u => files.Contains(u.FromFile)).OrderByDescending(u => u.Sure).ThenBy(u => u.Line))
            if (User(view, u.FromFile, u.Line) is { } user && Used(view, u.To) is { } used && (!has.Contains(used) || u.Sure && !known.Contains((user, Key(used, u.To)))) && Wrote(user, u.FromFile, u.Line)) Found(user, used, u.FromFile, u.Line, u.Sure);
        // A call that does not fit what the feature has, and fits once the others are there.
        var wrong = view.Map.Misfits.SelectMany(m => m.To.Select(s => (User(view, m.FromFile, m.Line), Used(view, s)))).ToHashSet();
        foreach (var m in alone?.Map.Misfits ?? [])
            foreach (var s in m.To)
                if (User(alone!, m.FromFile, m.Line) is { } user && Used(alone!, s) is { } used && !wrong.Contains((user, used))) Found(user, used, m.FromFile, m.Line, true);
        foreach (var l in view.Map.Loose.Where(l => files.Contains(l.FromFile)))
            foreach (var s in l.Candidates)
                if (User(view, l.FromFile, l.Line) is { } user && Used(view, s) is { } used && !has.Contains(used) && Wrote(user, l.FromFile, l.Line)) Found(user, used, l.FromFile, l.Line, false);
        return found.Values.ToList();
    }

    /// <summary>The feature whose work a change is: the one it was made in, or the first that has it. Null when none has it any more.</summary>
    private string? OwnerOf(string change, string? besides = null)
    {
        if (!Store.HasChange(change)) return null;
        var first = Store.GetStatus().Changes.GetValueOrDefault(change)?.Owner ?? Store.GetChange(change).Origin;
        if (first != besides && Store.HasFeature(first) && Store.GetFeature(first).Changes.Contains(change)) return first;
        return Store.AllFeatures().Where(f => f.Name != besides && f.Changes.Contains(change)).OrderBy(f => f.Depth).ThenBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault()?.Name;
    }

    // ---- for people -------------------------------------------------------------------------------------

    /// <summary>What a feature needs of others now, what has changed there since, and what a release of it takes along.</summary>
    public FeatureNeeds NeedsOf(string? feature = null)
    {
        var f = Store.GetFeature(feature != null ? Existing(feature) : Head);
        var reach = ReachOf(f);
        var along = new Along(this, FullSet(f), [f.Name]);
        return new FeatureNeeds(f.Name, reach.Needs.Select(StateOf).ToList(), reach.Doubts, along.Features);
    }

    /// <summary>The same as far as it is known, without looking at the code.</summary>
    public List<NeedState> KnownNeeds(string? feature = null) => Store.GetFeature(feature != null ? Existing(feature) : Head).Needs.Select(StateOf).ToList();

    private NeedState StateOf(FeatureNeed need)
    {
        if (!Store.HasFeature(need.On)) return new NeedState(need, [], [], true);
        var (changed, gone) = (new List<(FeatureLink, Change)>(), new List<FeatureLink>());
        var there = _materializer.Build(FullSet(Store.GetFeature(need.On)));
        foreach (var l in need.Links)
            if (!there.Units.TryGetValue(there.Resolve(l.To), out var unit)) gone.Add(l);
            else if (l.Seen != null && (unit.LastEditBy ?? unit.CreatedBy) is var now && now != l.Seen && Store.HasChange(now)) changed.Add((l, Store.GetChange(now)));
        return new NeedState(need, changed, gone, false);
    }

    /// <summary>
    /// Says that a feature needs another one, also where its code does not show it, and that it fits what the other one has
    /// now. Nothing is copied.
    /// </summary>
    public FeatureNeeds FeatureDepend(string on, string? feature = null)
    {
        using var _ = Lock("feature depend");
        var name = feature != null ? Existing(feature) : Head;
        on = Existing(on);
        if (on == name) throw new CgException("A feature cannot depend on itself");
        if (name.StartsWith(on + "/", StringComparison.Ordinal)) throw new CgException($"'/{name}' is inside '/{on}' and already sees everything in it");
        Mutate("feature depend", $"{name} depends on {on}", () =>
        {
            var f = Store.GetFeature(name);
            if (f.Needs.FirstOrDefault(n => n.On == on) is { } need) (need.Declared, need.Links) = (true, []);
            else f.Needs.Add(new FeatureNeed { On = on, Declared = true });
            f.Needs = ReachOf(f).Needs;
            Store.SaveFeature(f);
            return 0;
        });
        return NeedsOf("/" + name);
    }

    /// <summary>Takes back that a feature needs another one. Links that its code shows stay.</summary>
    public (string On, List<FeatureLink> Still) FeatureUndepend(string on, string? feature = null)
    {
        using var _ = Lock("feature undepend");
        var name = feature != null ? Existing(feature) : Head;
        var target = ResolveFeaturePath(on);
        return Mutate("feature undepend", $"{name} no longer depends on {target}", () =>
        {
            var f = Store.GetFeature(name);
            var need = f.Needs.FirstOrDefault(n => n.On == target) ?? throw new CgException($"'/{name}' does not depend on '/{target}'");
            f.Needs.Remove(need);
            f.Needs = ReachOf(f).Needs;
            Store.SaveFeature(f);
            return (target, f.Needs.FirstOrDefault(n => n.On == target)?.Links ?? []);
        });
    }

    /// <summary>After something was written: keeps what the feature needs now, and tells what is new.</summary>
    private (List<string> New, List<string> Doubts) Relink(string feature, IEnumerable<Change> changes)
    {
        // The recording is done by now: nothing here may make it look as if it failed.
        try
        {
            var f = Store.GetFeature(feature);
            var here = _materializer.Build(FullSet(f));
            var before = f.Needs;
            var reach = ReachOf(f, changes.SelectMany(c => c.Touches).Select(here.Resolve).ToHashSet(StringComparer.Ordinal));
            if (Json.Serialize(before) != Json.Serialize(reach.Needs)) { f.Needs = reach.Needs; Store.SaveFeature(f); }
            var news = new List<string>();
            foreach (var n in reach.Needs)
            {
                var known = before.FirstOrDefault(b => b.On == n.On)?.Links ?? [];
                var added = n.Links.Where(l => known.All(k => k.From != l.From || k.To != l.To)).ToList();
                if (added.Count > 0) news.Add($"{string.Join(", ", added.Take(4).Select(l => $"{l.FromName} uses {l.ToName}"))}{(added.Count > 4 ? $" and {added.Count - 4} more" : "")}: '/{n.On}' comes along when '/{feature}' is released");
            }
            foreach (var b in before.Where(b => reach.Needs.All(n => n.On != b.On))) news.Add($"nothing of '/{b.On}' is used any more");
            return (news, reach.Doubts);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return ([], [$"what this uses of other features could not be worked out ({e.GetBaseException().Message})"]); }
    }

    /// <summary>
    /// A feature with the code of others it uses, in the version that it was written against: what held then and no longer
    /// holds is a break.
    /// </summary>
    private HashSet<string> AsWritten(Feature f, List<FeatureNeed>? needs = null)
    {
        var set = FullSet(f);
        var seeds = new List<string>();
        foreach (var l in Ancestry(f).SelectMany(a => a == f || a.Name == f.Name ? needs ?? f.Needs : a.Needs).Where(n => Store.HasFeature(n.On)).SelectMany(n => n.Links.Select(l => (n.On, Link: l))))
        {
            if (l.Link.Seen != null && Store.HasChange(l.Link.Seen)) seeds.Add(l.Link.Seen);
            seeds.AddRange(Ancestry(Store.GetFeature(l.On)).SelectMany(o => o.Changes).Where(c => Store.HasChange(c) && Store.GetChange(c).Ops.Any(o => o.Unit == l.Link.To && o.Kind is OpKind.UnitAdd or OpKind.FileAdd)));
        }
        if (seeds.Count > 0) set.UnionWith(Closure(seeds, set, NeedsIn(set)));
        return set;
    }

    /// <summary>
    /// The files of tests that use what a release does not have, and of the tests that use those: a build of it would stop
    /// at them.
    /// </summary>
    private static List<string> TestsWithout(Along along, Snapshot all)
    {
        var gone = along.Untested.Select(x => all.Units.GetValueOrDefault(all.Resolve(x.Link.From))?.Path).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (gone.Count == 0) return [];
        // What is declared by itself; a class in several files is there as long as one of them is.
        bool IsOuter(UnitState u) => u.Parent is { } p && all.Units.TryGetValue(p, out var above) && above.Kind is "file" or "namespace" or "package" or "module" && u.Kind is not ("file" or "namespace" or "package" or "module");
        var outer = all.Units.Values.Where(IsOuter).ToLookup(u => u.Path, u => u.Name, StringComparer.Ordinal);
        var tests = all.Units.Values.GroupBy(u => u.Path).Where(f => TestCode.Is(f.Key)).ToDictionary(f => f.Key, f => f.SelectMany(u => WordsIn(u.Text)).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        for (var before = -1; before < gone.Count; )
        {
            before = gone.Count;
            var left = outer.Where(f => !gone.Contains(f.Key)).SelectMany(f => f).ToHashSet(StringComparer.Ordinal);
            var names = gone.SelectMany(p => outer[p]).Where(n => !left.Contains(n)).ToHashSet(StringComparer.Ordinal);
            foreach (var (path, words) in tests) if (words.Overlaps(names)) gone.Add(path);
        }
        return gone.Order(StringComparer.Ordinal).ToList();
    }

    // ---- up to a recording --------------------------------------------------------------------------------

    /// <summary>A feature as it was at one of its recordings, with all that its branch had then.</summary>
    private sealed record Pin(Feature At, string Group, string Intent, DateTimeOffset When, int Later, List<Change> Withdrawn);

    /// <summary>Reads "/Pay@g9gdm9xtv". A name may have an '@' of its own.</summary>
    private (string Name, Pin? Pin) Chosen(string input)
    {
        var at = input.LastIndexOf('@');
        if (at <= 0 || Store.HasFeature(ResolveFeaturePath(input))) return (Existing(input), null);
        var (f, id) = (Store.GetFeature(Existing(input[..at])), input[(at + 1)..].Trim());
        if (id.Length == 0) throw new CgException($"Say which recording: /{f.Name}@<recording>. 'cg log --feature /{f.Name}' lists them");
        var group = Store.GetChange(Store.ResolveChanges(id)[0]).Group;
        var wanted = f.Changes.Where(c => Store.HasChange(c) && Store.GetChange(c).Group == group).ToList();
        if (wanted.Count == 0) throw new CgException($"'/{f.Name}' has no recording '{id}' of its own: 'cg log --feature /{f.Name}' lists them");
        // Back to the commit that brought it.
        var commit = f.Tip!;
        while (Git.Commit(commit).Parents.FirstOrDefault(p => Store.KnowsCommit(p) && wanted.All(StandsFor(p).Changes.Contains)) is { } before) commit = before;
        var then = StandsFor(commit);
        var whole = Ancestry(f).SelectMany(a => a.Changes).ToHashSet(StringComparer.Ordinal);
        var had = Whole((f.BaseRelease ?? Ancestry(f)[0].BaseRelease ?? "", whole));
        return (f.Name, new Pin(new Feature { Name = f.Name, Branch = f.Branch, BaseRelease = then.Base, Tip = commit, Changes = then.Changes.Order(StringComparer.Ordinal).ToList(), Needs = f.Needs, Created = f.Created },
            group, Store.GetChange(wanted[0]).Intent.Split('\n')[0], Git.Commit(commit).Time,
            f.Changes.Where(c => !then.Changes.Contains(c) && Store.HasChange(c)).Select(c => Store.GetChange(c).Group).Distinct().Count(),
            then.Changes.Where(c => !had.Contains(c) && Store.HasChange(c)).Select(Store.GetChange).ToList()));
    }

    // ---- what comes along -------------------------------------------------------------------------------

    /// <summary>
    /// Adds to some features the branches of those they need, and of those that these need, unless what is underneath has
    /// what they use already.
    /// </summary>
    private sealed class Along
    {
        private readonly Repository _repo;
        private readonly HashSet<string> _start;
        private readonly HashSet<string> _made;
        private readonly HashSet<string> _in = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SortedSet<string>> _along = new(StringComparer.Ordinal);
        private readonly Queue<Feature> _open = new();
        private readonly Func<Change, IEnumerable<string>> _needs;
        private readonly HashSet<string> _partly = new(StringComparer.Ordinal);
        private readonly IReadOnlyDictionary<string, Pin> _pins;
        private readonly bool _tests;

        /// <summary>Everything together.</summary>
        public HashSet<string> Set { get; }

        /// <summary>Changes that something builds on and that no feature has any more.</summary>
        public List<string> Loose { get; } = new();

        /// <summary>What the chosen changes build on and that is of the same feature, or of one it sits in: only that, and not the rest of it.</summary>
        public List<string> Taken { get; } = new();
        public List<string> Notes { get; } = new();

        /// <summary>What may be a use of something that isn't there, or may not.</summary>
        public List<string> Doubts { get; } = new();

        public Dictionary<string, List<FeatureNeed>> Needs { get; } = new(StringComparer.Ordinal);

        /// <summary>A need without what only tests use and isn't there: that is not missed.</summary>
        public FeatureNeed Within(FeatureNeed n)
            => n.Links.Exists(l => l.Test) && !_in.Contains(n.On) ? new FeatureNeed { On = n.On, Declared = n.Declared, Links = n.Links.Where(l => !l.Test).ToList() } : n;

        /// <summary>What tests use and nothing brought along: they can't be built with this.</summary>
        public IEnumerable<(string By, string On, FeatureLink Link)> Untested
            => Needs.SelectMany(n => n.Value.Where(x => !_in.Contains(x.On)).SelectMany(x => x.Links.Where(l => l.Test && !IsThere(l)).Select(l => (n.Key, x.On, l))));

        /// <summary>The same for people.</summary>
        public IEnumerable<string> UntestedNotes
            => Untested.Select(x => (x.By, x.On)).Distinct().GroupBy(x => x.By, x => x.On).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"the tests of '/{g.Key}' also use {string.Join(", ", g.Order(StringComparer.Ordinal).Select(o => $"'/{o}'"))}, which {(g.Count() == 1 ? "is" : "are")} not in it");
        public List<AlongFeature> Features => _along.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => new AlongFeature(a.Key, a.Value.ToList())).ToList();

        /// <param name="start">What is there anyway, with the features themselves.</param>
        /// <param name="pins">Features that stop at a recording, whatever others need of them.</param>
        /// <param name="parts">Features of which only some changes were chosen; they are in 'start'.</param>
        /// <param name="tests">Also what only tests use: for a place where they are to run.</param>
        public Along(Repository repo, HashSet<string> start, IReadOnlyList<string> features, Func<Change, IEnumerable<string>>? needs = null, IReadOnlyDictionary<string, HashSet<string>>? parts = null, IReadOnlyDictionary<string, Pin>? pins = null, bool tests = false)
        {
            (_pins, _tests) = (pins ?? new Dictionary<string, Pin>(), tests);
            (_repo, _start, Set) = (repo, start.ToHashSet(StringComparer.Ordinal), start.ToHashSet(StringComparer.Ordinal));
            _needs = needs ?? repo.NeedsIn(start);
            _made = start.Select(repo.Store.GetChange).SelectMany(c => c.Ops).Where(o => o.Kind is OpKind.UnitAdd or OpKind.FileAdd).Select(o => o.Unit).ToHashSet(StringComparer.Ordinal);
            foreach (var f in features) Enter(f);
            foreach (var f in parts?.Keys ?? []) foreach (var level in repo.Ancestry(repo.Store.GetFeature(f))) if (!_in.Contains(level.Name)) _partly.Add(level.Name);
            do
            {
                while (_open.TryDequeue(out var f)) Follow(f);
            } while (Complete());
            if (parts == null) return;
            // Now it is known which of their code is in it: only what that uses of others is needed.
            foreach (var name in _partly.Where(f => !_in.Contains(f)).Order(StringComparer.Ordinal).ToList()) Follow(repo.Store.GetFeature(name), Written(name));
            while (_open.Count > 0 || Complete()) while (_open.TryDequeue(out var f)) Follow(f);
        }

        /// <summary>The units that those changes of a feature which are in it have written.</summary>
        private HashSet<string> Written(string feature)
            => _repo.Store.GetFeature(feature).Changes.Where(c => Set.Contains(c) && _repo.Store.HasChange(c)).SelectMany(c => _repo.Store.GetChange(c).Touches).ToHashSet(StringComparer.Ordinal);

        private void Enter(string name)
        {
            if (_pins.TryGetValue(name, out var pin))
            {
                Set.UnionWith(pin.At.Changes);
                if (_in.Add(name)) _open.Enqueue(pin.At);
                return;
            }
            if (_repo.Ancestry(_repo.Store.GetFeature(name)).FirstOrDefault(a => _pins.ContainsKey(a.Name)) is { } above)
                throw new CgException($"'/{name}' is in it as well, and has all of '/{above.Name}', which it sits in: '/{above.Name}' cannot stop at a recording then. Stop '/{name}' at one instead");
            foreach (var level in _repo.Ancestry(_repo.Store.GetFeature(name)))
            {
                Set.UnionWith(level.Changes);
                if (_in.Add(level.Name)) _open.Enqueue(level);
            }
        }

        private void Bring(string name, string by)
        {
            if (_in.Contains(name)) { if (_along.TryGetValue(name, out var who) && who.Count < 50 && name != by) who.Add(by); return; }
            _along[name] = new SortedSet<string>(StringComparer.Ordinal) { by };
            Enter(name);
        }

        private void Follow(Feature f, HashSet<string>? only = null)
        {
            var reach = _repo.ReachOf(f);
            if (_pins.TryGetValue(f.Name, out var pin)) reach = reach with { Needs = reach.Needs.Select(n => AsOf(n, pin.When)).ToList() };
            Needs[f.Name] = reach.Needs;
            if (only == null) Doubts.AddRange(reach.Doubts);
            foreach (var n in only == null ? reach.Needs : reach.Needs.Select(n => new FeatureNeed { On = n.On, Links = n.Links.Where(l => only.Contains(l.From)).ToList() }).Where(n => n.Links.Count > 0))
                // The feature works without what its tests use.
                if (n.OnlyTests && !_tests || Satisfied(n)) continue;
                else if (_pins.TryGetValue(n.On, out var stop)) Notes.AddRange(Short(f.Name, n, stop));
                else if (_repo.Store.HasFeature(n.On)) Bring(n.On, f.Name);
                else Notes.Add($"'/{f.Name}' needs {(n.Links.Count > 0 ? string.Join(", ", n.Links.Take(3).Select(l => l.ToName)) + " of " : "")}'/{n.On}', which no longer exists");
        }

        /// <summary>What code of back then uses is what the other feature had by then.</summary>
        private FeatureNeed AsOf(FeatureNeed n, DateTimeOffset when)
        {
            if (!_repo.Store.HasFeature(n.On)) return n;
            var theirs = _repo.Ancestry(_repo.Store.GetFeature(n.On)).SelectMany(o => o.Changes).Where(_repo.Store.HasChange).Select(_repo.Store.GetChange).OrderBy(c => c.Time).ToList();
            string? Then(string unit)
            {
                var some = theirs.Where(c => c.Touches.Contains(unit)).ToList();
                return (some.LastOrDefault(c => c.Time <= when) ?? some.FirstOrDefault())?.Id;
            }
            return new FeatureNeed { On = n.On, Declared = n.Declared, Links = n.Links.Select(l => new FeatureLink { From = l.From, FromName = l.FromName, To = l.To, ToName = l.ToName, Basis = l.Basis, Seen = Then(l.To) ?? l.Seen, Test = l.Test }).ToList() };
        }

        /// <summary>What a feature uses of one that stops before it had that, and where that would have to stop.</summary>
        private IEnumerable<string> Short(string user, FeatureNeed n, Pin stop)
        {
            var theirs = _repo.Store.GetFeature(stop.At.Name).Changes.Where(_repo.Store.HasChange).Select(_repo.Store.GetChange).ToList();
            var gone = n.Links.Where(l => !_made.Contains(l.To)).ToList();
            var older = n.Links.Where(l => _made.Contains(l.To) && l.Seen != null && _repo.Store.HasChange(l.Seen) && !_start.Contains(l.Seen)).ToList();
            foreach (var (links, says) in new[] { (gone, $"'/{user}' needs {{0}}, which is not in it"), (older, $"'/{user}' was written for a newer {{0}}") })
            {
                if (links.Count == 0) continue;
                var by = theirs.Where(c => links.Any(l => links == gone ? c.Ops.Any(o => o.Unit == l.To && o.Kind is OpKind.UnitAdd or OpKind.FileAdd) : c.Id == l.Seen)).MaxBy(c => c.Time);
                var names = links.Select(l => l.ToName).Distinct().ToList();
                yield return string.Format(says, string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" and {names.Count - 3} more" : "")) + $": '/{stop.At.Name}' stops at {Ids.Short(stop.Group)}"
                    + (by != null ? $", and would have to go on to {Ids.Short(by.Group)} \"{by.Intent.Split('\n')[0]}\"" : "");
            }
        }

        /// <summary>What is used is there, at least as new as when the code that uses it was written.</summary>
        private bool Satisfied(FeatureNeed n)
            => n.Links.Count > 0 ? n.Links.Where(l => !l.Test || _tests).All(IsThere)
                : _repo.Store.HasFeature(n.On) && _repo.Ancestry(_repo.Store.GetFeature(n.On)).SelectMany(o => o.Changes).All(_start.Contains);

        private bool IsThere(FeatureLink l) => _made.Contains(l.To) && (l.Seen == null || !_repo.Store.HasChange(l.Seen) || _start.Contains(l.Seen));

        /// <summary>A feature that builds on a later release may need something of that. Whoever made it comes along.</summary>
        private bool Complete()
        {
            var lacks = Set.SelectMany(id => _needs(_repo.Store.GetChange(id)).Where(d => !Set.Contains(d)).Select(d => (By: id, On: d))).ToList();
            if (lacks.Count == 0) return false;
            foreach (var (by, on) in lacks)
            {
                if (Set.Contains(on)) continue;
                var user = _repo.OwnerOf(by);
                var owner = _repo.OwnerOf(on);
                if (owner != null && _pins.TryGetValue(owner, out var stop))
                    throw new CgException($"'{_repo.Store.GetChange(by).Intent.Split('\n')[0]}' of '/{user ?? _repo.Store.GetChange(by).Origin}' builds on '{_repo.Store.GetChange(on).Intent.Split('\n')[0]}' ({Ids.Short(_repo.Store.GetChange(on).Group)}), which '/{owner}' got after {Ids.Short(stop.Group)}: stop it at {Ids.Short(_repo.Store.GetChange(on).Group)} or later");
                if (owner != null && !_in.Contains(owner) && _partly.Contains(owner)) { Set.Add(on); Taken.Add(on); continue; }
                if (owner != null && !_in.Contains(owner)) Bring(owner, user ?? owner);
                if (Set.Add(on)) Loose.Add(on);
            }
            return true;
        }
    }
}
