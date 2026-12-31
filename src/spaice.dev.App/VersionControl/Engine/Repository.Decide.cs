using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

/// <param name="Note">Something to know about it, or null.</param>
public sealed record Decided(Decision Decision, IReadOnlyList<Decision> Replaced, string? Note);

/// <param name="State">Null while it holds; otherwise why it does not.</param>
public sealed record DecisionState(Decision Decision, string? State);

/// <summary>
/// People know better at times: cg takes something for a use that is none, misses one that no code shows, or calls
/// something a break that works. What they decide lies on top of what cg worked out, which stays as it is, and only
/// commands ask for it: pull, withdraw, update, release and check. Reading a commit never does, so that everyone reads
/// the same.
/// </summary>
public sealed partial class Repository
{
    private const string DecisionLine = "ChangeGraph-Decision: ";

    /// <summary>What a decision is called: worked out from what it says.</summary>
    private static string NameOf(Decision d)
    {
        var bare = Json.Unpack<Decision>(Json.Pack(d));
        bare.Id = "";
        return Ids.Of('d', System.Text.Encoding.UTF8.GetString(Json.Pack(bare)));
    }

    /// <summary>Whether something that came from elsewhere is a decision, named by what it says.</summary>
    private static bool IsWhole(Decision? d)
        => d is { Author: not null, Reason: not null, FromName: not null, ToName: not null } && IsId(d.Id) && IsId(d.From) && IsId(d.To) && Enum.IsDefined(d.Kind)
           && (d.Names ?? []).Concat(d.Lines ?? []).All(x => x != null) && (d.Replaces ?? []).All(IsId)
           && (d.Kind != DecisionKind.TakenBack || d.Replaces is { Count: > 0 }) && (d.Kind != DecisionKind.NotABreak || d.Problem != null)
           && NameOf(d) == d.Id;

    /// <summary>Every decision there is, oldest first.</summary>
    public List<Decision> AllDecisions() => Store.GetDecisions().Known.Select(Store.GetDecision).OfType<Decision>().OrderBy(d => d.Time).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();

    /// <summary>Those that none has replaced.</summary>
    private List<Decision> InForce()
    {
        var all = AllDecisions();
        if (all.Count == 0) return all;
        var over = all.SelectMany(d => d.Replaces ?? []).ToHashSet();
        return all.Where(d => d.Kind != DecisionKind.TakenBack && !over.Contains(d.Id)).ToList();
    }

    // ---- what they come to --------------------------------------------------------------------------------

    /// <summary>What the decisions mean for the code in some snapshots: the first one that has something says how it looks.</summary>
    private sealed class Rulings
    {
        private sealed record Ruling(Decision Decision, HashSet<string> From, HashSet<string> To);

        private readonly RepoStore _store;
        private readonly Snapshot[] _snaps;
        private readonly List<Ruling> _no = new(), _needs = new();

        /// <summary>A "no" that somebody else's "needs" stands against: it does not count until that is settled.</summary>
        public List<(Decision No, Decision Needs)> Disputed { get; } = new();

        /// <summary>A "no" about code that is another one now.</summary>
        public List<Decision> Reopened { get; } = new();

        public bool Any => _no.Count + _needs.Count > 0;

        public Rulings(RepoStore store, List<Decision> inForce, params Snapshot[] snaps)
        {
            (_store, _snaps) = (store, snaps);
            foreach (var d in inForce.Where(d => d.Kind == DecisionKind.Needs)) _needs.Add(new Ruling(d, Inside(d.From), Inside(d.To)));
            foreach (var d in inForce.Where(d => d.Kind == DecisionKind.DoesNotNeed))
            {
                var r = new Ruling(d, Inside(d.From), Inside(d.To));
                if (_needs.FirstOrDefault(n => n.From.Overlaps(r.From) && n.To.Overlaps(r.To)) is { } against) Disputed.Add((d, against.Decision));
                else if (Unit(d.To) is { } to && FaceOf(to) != d.Face) Reopened.Add(d);
                else _no.Add(r);
            }
        }

        private string Resolve(string id) => _snaps.Select(s => s.Resolve(id)).FirstOrDefault(r => r != id) ?? id;
        private UnitState? Unit(string id) => _snaps.Select(s => s.Units.GetValueOrDefault(s.Resolve(id))).FirstOrDefault(u => u != null);

        private HashSet<string> Inside(string id)
        {
            var all = new HashSet<string>(StringComparer.Ordinal) { id, Resolve(id) };
            foreach (var s in _snaps) foreach (var u in s.SelfAndDescendants(s.Resolve(id))) all.Add(u.Id);
            return all;
        }

        private bool IsOf(Ruling r, Change c) => c.Touches.Any(u => r.From.Contains(u) || r.From.Contains(Resolve(u)));
        private static bool SaysNoMore(Decision d, IEnumerable<string> texts) => Mentions(texts, d.Names ?? []).All((d.Lines ?? []).Contains);

        /// <summary>The decision that a change does not use a unit, whatever cg thinks.</summary>
        private Decision? No(Change c, string unit)
            => _no.FirstOrDefault(r => (r.To.Contains(unit) || r.To.Contains(Resolve(unit))) && IsOf(r, c) && SaysNoMore(r.Decision, TextsOf(c, _store)))?.Decision;

        /// <summary>The same for a unit as it is now.</summary>
        public bool No(UnitState from, string unit)
            => _no.Any(r => r.From.Contains(from.Id) && (r.To.Contains(unit) || r.To.Contains(Resolve(unit))) && SaysNoMore(r.Decision, [from.Text]));

        /// <summary>The decision by which a change goes without another one it seems to use: all it uses of that is said to be nothing.</summary>
        public Decision? LeftOut(Change c, Dependency d)
        {
            if (_no.Count == 0 || !d.IsSymbolic || !_store.HasChange(d.On)) return null;
            Decision? by = null;
            foreach (var unit in Link(c, d, _store, Resolve))
            {
                if (No(c, unit) is not { } no) return null;
                by ??= no;
            }
            return by;
        }

        /// <summary>The changes that made what somebody said this one needs.</summary>
        public IEnumerable<(string On, Decision By)> Required(Change c)
        {
            foreach (var r in _needs.Where(r => IsOf(r, c)))
            foreach (var u in r.To.Select(Unit).OfType<UnitState>().DistinctBy(u => u.Id))
            foreach (var on in new[] { u.NameIntroducedBy, u.LastEditBy }.OfType<string>().Where(x => x.Length > 0 && x != c.Id).Distinct())
                yield return (on, r.Decision);
        }

        /// <summary>What a change needs, all told.</summary>
        public IEnumerable<string> Needs(Change c)
        {
            foreach (var d in c.Deps) if (!d.IsSymbolic || _store.HasChange(d.On) && LeftOut(c, d) == null) yield return d.On;
            foreach (var (on, _) in Required(c)) yield return on;
        }

        /// <summary>The units a change uses, all told.</summary>
        public IEnumerable<string> Uses(Change c)
            => (c.Uses ?? []).Where(u => _no.Count == 0 || No(c, u) == null).Concat(_needs.Where(r => IsOf(r, c)).SelectMany(r => r.To));

        /// <summary>Those that say something is needed which is not here, for code that is.</summary>
        public IEnumerable<Decision> Missing() => _needs.Where(r => Unit(r.Decision.From) != null && Unit(r.Decision.To) == null).Select(r => r.Decision);
    }

    /// <summary>What people have decided about a change as it stands in the current feature, or in one that has it: what it goes without, and what it needs besides.</summary>
    public (Dictionary<string, Decision> LeftOut, Dictionary<string, Decision> Required) DecidedAbout(Change c)
    {
        var (left, more) = (new Dictionary<string, Decision>(), new Dictionary<string, Decision>());
        if (InForce().Count == 0) return (left, more);
        var set = Store.AllFeatures().OrderBy(f => !Store.HasHead || f.Name != Head).Select(FullSet).FirstOrDefault(s => s.Contains(c.Id));
        if (set == null) return (left, more);
        var rulings = RulingsOn(_materializer.Build(set));
        foreach (var d in c.Deps) if (rulings.LeftOut(c, d) is { } by) left[d.On] = by;
        foreach (var (on, by) in rulings.Required(c)) if (c.Deps.All(d => d.On != on)) more.TryAdd(on, by);
        return (left, more);
    }

    /// <summary>What a dependency is about: the units a change uses that the other one made or edited.</summary>
    private static List<string> Link(Change c, Dependency d, RepoStore store, Func<string, string> resolve)
    {
        if (c.Uses is not { Count: > 0 } uses) return [];
        var made = store.GetChange(d.On).Touches.Select(resolve).ToHashSet(StringComparer.Ordinal);
        return uses.Where(u => made.Contains(resolve(u))).Distinct().ToList();
    }

    private Rulings RulingsOn(params Snapshot[] snaps) => new(Store, InForce(), snaps);

    /// <summary>What a change needs; people have a say in it as soon as anyone has decided anything.</summary>
    private Func<Change, IEnumerable<string>> NeedsIn(HashSet<string> set)
        => InForce() is { Count: > 0 } all && new Rulings(Store, all, _materializer.Build(set)) is { Any: true } r ? r.Needs : c => c.Deps.Where(d => !d.IsSymbolic || Store.HasChange(d.On)).Select(d => d.On);

    private static IEnumerable<string> TextsOf(Change c, RepoStore store) => c.Ops.Where(o => o.After != null && !o.Placement).Select(o => store.Objects.Get(o.After!));

    /// <summary>The lines that say one of some names, shortened.</summary>
    private static HashSet<string> Mentions(IEnumerable<string> texts, IReadOnlyCollection<string> names)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (names.Count == 0) return found;
        foreach (var line in texts.SelectMany(t => t.Split('\n')).Where(l => names.Any(n => HasWord(l, n)))) found.Add(Hashing.Sha256(line.Trim())[..12]);
        return found;
    }

    private static bool HasWord(string line, string name)
    {
        static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
        for (var i = line.IndexOf(name, StringComparison.Ordinal); name.Length > 0 && i >= 0; i = line.IndexOf(name, i + 1, StringComparison.Ordinal))
            if ((i == 0 || !Word(line[i - 1]) || !Word(name[0])) && (i + name.Length == line.Length || !Word(line[i + name.Length]) || !Word(name[^1]))) return true;
        return false;
    }

    /// <summary>
    /// What stands before the body: name, parameters and type, as far as every language has those before a brace, an arrow,
    /// an equals sign or the end of a line.
    /// </summary>
    internal static string FaceOf(UnitState unit)
    {
        if (unit.Kind == "file") return "file";
        var said = new System.Text.StringBuilder(unit.Kind).Append(' ').Append(unit.Name).Append(':');
        var depth = 0;
        foreach (var raw in unit.Text.Split('\n'))
        {
            var line = raw.Trim();
            // Comments, attributes and markers of members say nothing about it.
            if (depth == 0 && (line.Length == 0 || line[0] is '/' or '*' or '#' or '@' or '[' or '\u0001' || line.StartsWith("--", StringComparison.Ordinal))) continue;
            for (var i = 0; i < line.Length; i++)
            {
                var ch = line[i];
                if (depth == 0 && (ch is '{' or ';' || ch == '=')) return said.ToString().TrimEnd();
                if (ch is '(' or '[' or '<') depth++;
                else if ((ch is ')' or ']' || ch == '>' && line[Math.Max(0, i - 1)] is not ('-' or '=')) && depth > 0) depth--;
                if (!char.IsWhiteSpace(ch)) said.Append(ch); else if (said[^1] != ' ') said.Append(' ');
            }
            if (depth == 0) break;
            if (said[^1] != ' ') said.Append(' ');
        }
        return said.ToString().TrimEnd();
    }

    // ---- deciding -----------------------------------------------------------------------------------------

    /// <summary>The unit that somebody calls by a name such as Order.Refund, a file or an id.</summary>
    private static UnitState? UnitCalled(Snapshot snap, string name, string where)
    {
        if (snap.Units.TryGetValue(snap.Resolve(name), out var direct)) return direct;
        var path = name.Replace('\\', '/');
        if (snap.Files.TryGetValue(path, out var file)) return snap.Units[file];
        var files = snap.Files.Where(f => f.Key.EndsWith("/" + path, StringComparison.Ordinal)).Select(f => snap.Units[f.Value]).ToList();
        var wanted = name.Replace("::", ".", StringComparison.Ordinal);
        var last = wanted[(wanted.LastIndexOf('.') + 1)..];
        List<UnitState> Named(StringComparison how) => snap.Units.Values.Where(u => u.Kind != "file" && (u.Name.EndsWith(last, how) || u.Name.Equals(wanted, how))
            && LabelOf(snap, u).Replace("::", ".", StringComparison.Ordinal) is var l && (l.Equals(wanted, how) || l.EndsWith("." + wanted, how))).ToList();
        var found = files.Count > 0 ? files : Named(StringComparison.Ordinal);
        if (found.Count == 0) found = Named(StringComparison.OrdinalIgnoreCase);
        // A class and its constructor: the class.
        found = found.Where(u => !found.Any(o => o != u && snap.SelfAndDescendants(o.Id).Any(x => x.Id == u.Id))).ToList();
        if (found.Count > 1)
            throw new CgException($"'{name}' could be {string.Join(", ", found.Take(6).Select(u => Called(snap, u) + (u.Kind == "file" ? "" : $" ({u.Path})")))}{where}; write more of its name");
        return found.Count == 1 ? found[0] : null;
    }

    private static string LabelOf(Snapshot snap, UnitState unit)
    {
        var names = new List<string>();
        for (var u = unit; u is { Kind: not "file" } && names.Count < 20; u = u.Parent != null ? snap.Units.GetValueOrDefault(u.Parent) : null) names.Insert(0, u.Name);
        return string.Join('.', names);
    }

    private static string Called(Snapshot snap, UnitState u) => u.Kind == "file" ? u.Path : LabelOf(snap, u);

    private (Snapshot Snap, UnitState Unit, string Feature) Find(string name, string first)
        => Search(name, first) ?? throw new CgException($"Nothing is called '{name}' (use a name such as Order.Refund, or a file)");

    private (Snapshot Snap, UnitState Unit, string Feature)? Search(string name, string first)
    {
        // The current feature, those it builds on, and then everyone's.
        var tried = new HashSet<string>();
        foreach (var f in Store.GetFeature(first).Needs.Select(n => n.On).Prepend(first).Concat(Store.AllFeatures().Select(f => f.Name)).Where(f => Store.HasFeature(f) && tried.Add(f)))
        {
            var snap = _materializer.Build(FullSet(Store.GetFeature(f)));
            if (UnitCalled(snap, name, f == first ? "" : $" in '/{f}'") is { } unit) return (snap, unit, f);
        }
        return null;
    }

    private string Reason(string? reason) => string.Join(' ', (reason ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } r ? r
        : throw new CgException("Say why, for those who come across it later: -m \"<reason>\"");

    private Decision Finish(Decision d, string reason, string? author)
    {
        (d.Reason, d.Author) = (reason, author ?? DefaultAuthor);
        var now = DateTimeOffset.UtcNow;
        d.Time = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        // The same said again, after it was taken back, is another decision.
        while (Store.Packs.Has(d.Id = NameOf(d))) (d.Id, d.Time) = ("", d.Time.AddMilliseconds(1));
        return d;
    }

    private void Keep(Decision d, string command, string description, string? feature = null) => Mutate(command, description, () =>
    {
        Store.SaveDecision(d);
        var table = Store.GetDecisions();
        table.Known = table.Known.Append(d.Id).Distinct().ToList();
        Store.SaveDecisions(table);
        if (feature != null) Relink(feature, []);
        return 0;
    });

    /// <summary>Those about the same two things: the new one takes their place, whoever made them.</summary>
    private List<Decision> Same(string from, string to, params Snapshot[] snaps)
    {
        string At(string id) => snaps.Select(s => s.Resolve(id)).FirstOrDefault(r => r != id) ?? id;
        return InForce().Where(d => d.Kind != DecisionKind.NotABreak && At(d.From) == from && At(d.To) == to).ToList();
    }

    /// <summary>Decides that one thing does not need another, although cg thinks so.</summary>
    public Decided Deny(string code, string other, string? reason, string? author = null)
    {
        using var _ = Lock("deps deny");
        var why = Reason(reason);
        var (snap, from, feature) = Find(code, Head);
        var (there, to, elsewhere) = Find(other, feature);
        var (users, used) = Apart(snap, from, there, to);
        var changes = snap.ChangeSet.Select(Store.GetChange).Where(c => c.Touches.Any(u => users.Contains(snap.Resolve(u)))).ToList();
        var links = changes.SelectMany(c => c.Deps.Where(d => Store.HasChange(d.On)).Select(d => (Change: c, Dep: d, Units: Link(c, d, Store, snap.Resolve).Where(u => used.Contains(snap.Resolve(u))).ToList()))).ToList();
        var about = links.Where(l => l.Dep.IsSymbolic && l.Units.Count > 0).ToList();
        var built = links.Where(l => !l.Dep.IsSymbolic && Store.GetChange(l.Dep.On).Touches.Any(u => used.Contains(snap.Resolve(u)))).ToList();
        // Every name by which the one could mean the other.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in about.SelectMany(l => l.Units).Select(there.Resolve).Select(there.Units.GetValueOrDefault).OfType<UnitState>()) names.Add(u.Kind == "file" ? Path.GetFileNameWithoutExtension(u.Path) : u.Name);
        foreach (var l in about) if (l.Dep.Reason.Split('\'') is { Length: > 2 } parts) names.Add(parts[1]);
        var texts = from_(snap, from).Select(u => u.Text).ToList();
        // What another feature has can only be meant by name.
        if (about.Count == 0) names.UnionWith(from_(there, to).Where(u => u.Kind != "file" && texts.Any(t => HasWord(t, u.Name))).Select(u => u.Name));
        if (about.Count == 0 && (names.Count == 0 || elsewhere == feature))
            throw new CgException(built.Count > 0
                ? $"{Called(snap, from)} cannot do without {Called(there, to)}: {Ids.Short(built[0].Change.Id)} ({built[0].Change.Summary}) builds on {Ids.Short(built[0].Dep.On)} ({Store.GetChange(built[0].Dep.On).Summary})"
                : $"cg does not think that {Called(snap, from)} needs {Called(there, to)}: there is nothing to deny");
        var old = Same(from.Id, to.Id, snap, there);
        var d = Finish(new Decision
        {
            Kind = DecisionKind.DoesNotNeed, From = from.Id, To = to.Id, FromName = Called(snap, from), ToName = Called(there, to), Face = FaceOf(to), Names = names.Order(StringComparer.Ordinal).ToList(),
            Lines = Mentions(changes.SelectMany(c => TextsOf(c, Store)).Concat(texts), names).Order(StringComparer.Ordinal).ToList(), Replaces = old.Count > 0 ? old.Select(o => o.Id).ToList() : null,
        }, why, author);
        Keep(d, "deps deny", Say(d), feature);
        var note = built.Count > 0 ? $"{Ids.Short(built[0].Change.Id)} ({built[0].Change.Summary}) builds on {Ids.Short(built[0].Dep.On)} ({Store.GetChange(built[0].Dep.On).Summary}), which therefore still comes along"
            : about.Any(l => l.Dep.Basis == DependencyBasis.Resolved) ? "cg was sure of it, not only of the name: look once more if you are, too" : null;
        return new Decided(d, old, note);

        static IEnumerable<UnitState> from_(Snapshot s, UnitState u) => s.SelfAndDescendants(u.Id);
    }

    /// <summary>Decides that one thing needs another, although its code does not show it.</summary>
    public Decided Require(string code, string other, string? reason, string? author = null)
    {
        using var _ = Lock("deps require");
        var why = Reason(reason);
        var (snap, from, feature) = Find(code, Head);
        var (there, to, elsewhere) = Find(other, feature);
        Apart(snap, from, there, to);
        var old = Same(from.Id, to.Id, snap, there);
        var d = Finish(new Decision { Kind = DecisionKind.Needs, From = from.Id, To = to.Id, FromName = Called(snap, from), ToName = Called(there, to), Replaces = old.Count > 0 ? old.Select(o => o.Id).ToList() : null }, why, author);
        Keep(d, "deps require", Say(d), feature);
        return new Decided(d, old, elsewhere == feature ? null : $"'/{elsewhere}' has {d.ToName}, and comes along when '/{feature}' is released");
    }

    private static (HashSet<string>, HashSet<string>) Apart(Snapshot snap, UnitState from, Snapshot there, UnitState to)
    {
        var (a, b) = (snap.SelfAndDescendants(from.Id).Select(u => u.Id).ToHashSet(), there.SelfAndDescendants(to.Id).Select(u => u.Id).ToHashSet());
        return a.Contains(to.Id) || b.Contains(from.Id) ? throw new CgException($"{Called(snap, from)} and {Called(there, to)}: one is inside the other") : (a, b);
    }

    /// <summary>Decides that something 'cg feature check' found is not a break.</summary>
    public Decided AcceptBreak(string id, string? reason, string? author = null)
    {
        using var _ = Lock("feature check");
        var why = Reason(reason);
        var report = FeatureCheck();
        var found = report.Breaks.Where(b => b.Id.StartsWith(id, StringComparison.Ordinal)).DistinctBy(b => b.Id).ToList();
        if (found.Count != 1)
            throw new CgException(found.Count > 1 ? $"'{id}' could be {string.Join(", ", found.Select(b => b.Id))}" : report.Accepted.Any(a => a.Break.Id.StartsWith(id, StringComparison.Ordinal)) ? $"{id} is accepted already"
                : $"'cg feature check' finds no break called '{id}'" + (report.Skipped != null ? $" ({report.Skipped})" : ""));
        var b = found[0];
        var snap = _materializer.Combine(Store.AllFeatures().SelectMany(FullSet).ToHashSet());
        var from = snap.Units[snap.Resolve(b.From)];
        var to = snap.Units.GetValueOrDefault(snap.Resolve(b.To));
        var names = new[] { b.Name, to is { Kind: not "file" } ? to.Name : "" }.Where(n => n.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();
        var d = Finish(new Decision
        {
            Kind = DecisionKind.NotABreak, From = from.Id, To = to?.Id ?? b.To, FromName = Called(snap, from), ToName = to != null ? Called(snap, to) : b.Name, Problem = b.Problem,
            Names = names, Lines = Mentions([from.Text], names).Order(StringComparer.Ordinal).ToList(), Face = to != null ? FaceOf(to) : "", Replaces = b.Was != null ? [b.Was.Id] : null,
        }, why, author);
        Keep(d, "feature check", Say(d));
        return new Decided(d, b.Was != null ? [b.Was] : [], null);
    }

    /// <summary>Parts what was found into what is open and what somebody has accepted.</summary>
    private (List<FeatureBreak> Open, List<(FeatureBreak, Decision)> Accepted) Accepted(List<FeatureBreak> found, Snapshot snap)
    {
        var said = found.Count == 0 ? [] : InForce().Where(d => d.Kind == DecisionKind.NotABreak).ToList();
        var (open, accepted) = (new List<FeatureBreak>(), new List<(FeatureBreak, Decision)>());
        foreach (var b in found)
        {
            var (from, to) = (snap.Resolve(b.From), snap.Resolve(b.To));
            var d = said.LastOrDefault(d => snap.Resolve(d.From) == from && snap.Resolve(d.To) == to && d.Problem == b.Problem);
            if (d == null) { open.Add(b); continue; }
            var same = snap.Units.TryGetValue(from, out var user) && Mentions([user.Text], d.Names ?? []).All((d.Lines ?? []).Contains) && (snap.Units.TryGetValue(to, out var used) ? FaceOf(used) : "") == d.Face;
            if (same) accepted.Add((b, d)); else open.Add(b with { Was = d });
        }
        return (open, accepted);
    }

    /// <summary>Takes a decision back. It stays known, and so does this.</summary>
    public Decided TakeBack(string id, string? reason, string? author = null)
    {
        using var _ = Lock("deps retract");
        var why = Reason(reason);
        var found = InForce().Where(d => d.Id.StartsWith(id, StringComparison.Ordinal)).ToList();
        if (found.Count != 1)
            throw new CgException(found.Count > 1 ? $"'{id}' could be {string.Join(", ", found.Select(d => d.Id))}" : AllDecisions().Any(d => d.Id.StartsWith(id, StringComparison.Ordinal)) ? $"{id} no longer holds already" : $"There is no decision '{id}' (cg deps decisions)");
        var back = Finish(Undone(found[0]), why, author);
        Keep(back, "deps retract", Say(back));
        return new Decided(back, found, null);
    }

    private static Decision Undone(Decision d) => new() { Kind = DecisionKind.TakenBack, From = d.From, To = d.To, FromName = d.FromName, ToName = d.ToName, Replaces = [d.Id] };

    /// <summary>A decision in words, without who and why.</summary>
    public static string Say(Decision d) => d.Kind switch
    {
        DecisionKind.Needs => $"{d.FromName} needs {d.ToName}",
        DecisionKind.DoesNotNeed => $"{d.FromName} does not need {d.ToName}",
        DecisionKind.NotABreak => $"{d.FromName} {d.Problem}: not a break",
        _ => $"what was decided about {d.FromName} and {d.ToName} no longer holds",
    };

    /// <summary>The decisions as they stand for the current feature; those that were replaced as well when asked for.</summary>
    public List<DecisionState> Decisions(bool all = false)
    {
        var known = AllDecisions();
        var over = known.SelectMany(d => (d.Replaces ?? []).Select(r => (Old: r, By: d))).GroupBy(x => x.Old).ToDictionary(g => g.Key, g => g.Last().By);
        var snap = Store.HasHead ? _materializer.Build(FullSet(Store.GetFeature(Head))) : null;
        var here = snap != null ? new Rulings(Store, InForce(), snap) : null;
        string? StateOf_(Decision d)
        {
            if (over.TryGetValue(d.Id, out var by)) return (by.Kind == DecisionKind.TakenBack ? "taken back" : "replaced") + $" by {by.Author}: {by.Reason}";
            if (d.Kind == DecisionKind.TakenBack || here == null || snap == null) return null;
            if (here.Disputed.FirstOrDefault(x => x.No.Id == d.Id || x.Needs.Id == d.Id) is { No: not null } x)
                return d.Kind == DecisionKind.Needs ? $"{x.No.Author} says it does not ({Ids.Short(x.No.Id)}); it counts until that is settled" : $"{x.Needs.Author} says it does ({Ids.Short(x.Needs.Id)}); it does not count until that is settled";
            if (d.Kind == DecisionKind.DoesNotNeed && IsOpenAgain(d, snap)) return "open again: the code it was about has changed";
            return null;
        }
        return known.Where(d => all || d.Kind != DecisionKind.TakenBack && !over.ContainsKey(d.Id)).Select(d => new DecisionState(d, StateOf_(d))).ToList();
    }

    /// <summary>A "no" is about code that looks different now.</summary>
    private static bool IsOpenAgain(Decision d, Snapshot snap)
        => snap.Units.GetValueOrDefault(snap.Resolve(d.To)) is { } to && FaceOf(to) != d.Face
           || !Mentions(snap.SelfAndDescendants(snap.Resolve(d.From)).Select(u => u.Text), d.Names ?? []).All((d.Lines ?? []).Contains);

    /// <summary>What a recording does to what was decided: it opens a "no" again, or removes what is said to be needed.</summary>
    private List<string> TouchedDecisions(Snapshot before, Snapshot after)
    {
        var lines = new List<string>();
        foreach (var d in InForce())
        {
            if (d.Kind == DecisionKind.DoesNotNeed && IsOpenAgain(d, after) && !IsOpenAgain(d, before))
                lines.Add($"{d.Author} decided that {Say(d)} ({d.Reason}); the code has changed, so cg goes by its own judgement again: 'cg deps deny' if it still holds");
            if (d.Kind == DecisionKind.Needs && after.Units.ContainsKey(after.Resolve(d.From)) && before.Units.ContainsKey(before.Resolve(d.To)) && !after.Units.ContainsKey(after.Resolve(d.To)))
                lines.Add($"{d.Author} decided that {Say(d)} ({d.Reason}); that was removed here");
        }
        return lines;
    }

    // ---- telling others -------------------------------------------------------------------------------------

    private readonly Dictionary<string, Decision> _heard = new(StringComparer.Ordinal);

    /// <summary>Decisions that their author has put into a commit: they reach everyone who gets it, through any git server.</summary>
    private void Hear(string message, string author)
    {
        foreach (var line in Said(message, DecisionLine))
            if (Unpacked<Decision>(System.Text.Encoding.UTF8.GetBytes(line)) is { } d && d.Author == author && IsWhole(d)) _heard[d.Id] = d;
    }

    /// <summary>Takes note of decisions from elsewhere, within a command.</summary>
    /// <returns>Those that are new here.</returns>
    private List<Decision> Learn(IEnumerable<Decision> decisions)
    {
        var table = Store.GetDecisions();
        var known = table.Known.ToHashSet();
        var all = decisions.ToList();
        var fresh = all.Where(d => known.Add(d.Id)).ToList();
        var told = all.Select(d => d.Id).Except(table.Told).ToList();
        if (fresh.Count + told.Count == 0) return fresh;
        foreach (var d in fresh) Store.SaveDecision(d);
        table.Known.AddRange(fresh.Select(d => d.Id));
        table.Told.AddRange(told);
        Store.SaveDecisions(table);
        // One that was taken back in the same breath is no news.
        var over = fresh.SelectMany(d => d.Replaces ?? []).ToHashSet();
        return fresh.Where(d => !over.Contains(d.Id)).ToList();
    }

    private static string News(Decision d) => $"{d.Author} decided: {Say(d)} ({d.Reason})";

    /// <summary>The author's own decisions that nobody else can know of yet, as lines for a commit.</summary>
    private (string Lines, List<string> Ids) ToTell(string author)
    {
        var told = Store.GetDecisions().Told.ToHashSet();
        var mine = AllDecisions().Where(d => d.Author == author && !told.Contains(d.Id)).ToList();
        return (string.Concat(mine.Select(d => "\n" + DecisionLine + System.Text.Encoding.UTF8.GetString(Json.Pack(d)))), mine.Select(d => d.Id).ToList());
    }

    private void HaveTold(List<string> ids)
    {
        if (ids.Count == 0) return;
        var table = Store.GetDecisions();
        table.Told = table.Told.Union(ids).ToList();
        Store.SaveDecisions(table);
    }
}
