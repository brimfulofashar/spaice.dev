using System.Text;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Syntax;
using VersionControl.Text;

namespace VersionControl.Engine;

/// <summary>
/// Computes a snapshot from a set of changes: closes over stored conflict resolutions,
/// orders the changes by their dependencies, applies them unit by unit with three-way
/// merges, then replays renames onto references written by concurrent changes.
/// </summary>
public sealed class Materializer(RepoStore store, LanguageRegistry languages)
{
    private readonly SnapshotCache _cache = new(store, languages);

    /// <summary>False works everything out from the changes themselves, as 'cg verify' does.</summary>
    public bool UseCache { get; init; } = true;

    /// <summary>False neither looks at nor adds to what is on the disk.</summary>
    public bool OnDisk { get => _cache.OnDisk; init => _cache.OnDisk = value; }

    /// <summary>A stage is kept on disk when it has this many changes more than the one it was made from.</summary>
    private const int WorthKeeping = 200;

    internal void Forget(IReadOnlyCollection<string> changeIds) => _cache.Forget(SnapshotCache.KeyOf(changeIds));

    /// <summary>What these changes give, and no others: what a commit stands for must not change with what is recorded elsewhere later.</summary>
    public Snapshot Build(IEnumerable<string> changeIds) => Replayed(StageOf(new HashSet<string>(changeIds)));

    /// <summary>What these changes give when they are put together now, with every conflict between them resolved for which somebody has recorded how.</summary>
    public Snapshot Combine(IEnumerable<string> changeIds)
    {
        var set = new HashSet<string>(changeIds);
        AddResolutions(set);
        return Replayed(StageOf(set));
    }

    /// <summary>What the changes give before renames are replayed: from the cache, or by adding to the nearest one there.</summary>
    private Stage StageOf(HashSet<string> set)
    {
        var key = SnapshotCache.KeyOf(set);
        if (UseCache && _cache.Get(key, set.Count) is { } known) return known;
        var from = UseCache ? _cache.Nearest(set, InOrder) : null;
        var rest = from == null ? set : set.Where(id => !from.Snap.ChangeSet.Contains(id)).ToHashSet();

        var missing = new List<string>();
        foreach (var id in rest)
        // Only what it edits, moves or sits in has to be there. What its code uses is looked after by the commands: they
        // know what people have decided about it, and a commit is read the same by everyone, whatever that is.
        foreach (var dep in store.GetChange(id).Deps.Where(d => !d.IsSymbolic))
            if (!set.Contains(dep.On))
                missing.Add($"{Ids.Short(id)} needs {Ids.Short(dep.On)} ({dep.Reason})");
        if (missing.Count > 0)
            throw new CgException("Change set is not closed under dependencies:\n  " + string.Join("\n  ", missing.Distinct()));

        var stage = from == null ? new Stage() : from.Copy();
        stage.Snap.ChangeSet.UnionWith(set);
        foreach (var change in Order(rest)) stage.Add(change, Apply(change, stage.Snap, stage.Renames), store);
        if (UseCache) _cache.Put(key, stage, rest.Count >= WorthKeeping);
        return stage;
    }

    /// <summary>Whether all other changes of a set come after those of a stage, so that they can be added to it.</summary>
    private bool InOrder(HashSet<string> set, HashSet<string> done, (long, string) last)
        => set.All(id => done.Contains(id) || store.GetChange(id) is var c && ((c.Time.UtcTicks, id).CompareTo(last) > 0));

    /// <summary>Adds every stored resolution whose conflicting pair (and dependencies) is present.</summary>
    public void AddResolutions(HashSet<string> set)
    {
        bool added;
        do
        {
            added = false;
            foreach (var r in store.Resolutions())
            {
                if (set.Contains(r.Id)) continue;
                if (r.Resolves!.All(set.Contains) && r.DependencyIds.All(set.Contains))
                {
                    set.Add(r.Id);
                    added = true;
                }
            }
        } while (added);
    }

    /// <summary>Dependency order; ties broken by time then id so every machine agrees.</summary>
    public List<Change> Order(HashSet<string> set)
    {
        var changes = set.Select(store.GetChange).ToDictionary(c => c.Id);
        var indegree = changes.Keys.ToDictionary(k => k, _ => 0);
        var dependents = changes.Keys.ToDictionary(k => k, _ => new List<string>());
        // Only structural dependencies order application; symbol ones ("uses 'X'") don't,
        // so they can't reorder siblings whose placements build on each other.
        foreach (var c in changes.Values)
        foreach (var d in c.Deps.Where(d => !d.IsSymbolic).Select(d => d.On).Concat(c.Follows ?? new List<string>()).Distinct())
        {
            if (!changes.ContainsKey(d)) continue;
            indegree[c.Id]++;
            dependents[d].Add(c.Id);
        }

        var ready = new PriorityQueue<string, (long, string)>();
        foreach (var (id, deg) in indegree)
            if (deg == 0) ready.Enqueue(id, (changes[id].Time.UtcTicks, id));
        var order = new List<Change>();
        while (ready.TryDequeue(out var id, out _))
        {
            order.Add(changes[id]);
            foreach (var next in dependents[id])
                if (--indegree[next] == 0) ready.Enqueue(next, (changes[next].Time.UtcTicks, next));
        }
        if (order.Count != changes.Count) throw new CgException("Dependency cycle between changes");
        return order;
    }

    /// <summary>Applies a change and returns the renames in it.</summary>
    private List<(string Unit, string Old, string New)> Apply(Change change, Snapshot s, List<PendingRename> known)
    {
        var renames = new List<(string, string, string)>();
        foreach (var op in change.Ops)
        {
            var unitId = s.Resolve(op.Unit);
            switch (op.Kind)
            {
                case OpKind.FileAdd:
                    if (s.Files.TryGetValue(op.Path!, out var existingRoot))
                    {
                        // Another change already created this path: link instead of replacing it.
                        s.Link(op.Unit, existingRoot, change.Id);
                        break;
                    }
                    s.Changed(op.Path);
                    s.Files[op.Path!] = op.Unit;
                    s.FileLanguage[op.Path!] = op.Language;
                    s.Units[op.Unit] = new UnitState
                    {
                        Id = op.Unit, Kind = "file", Name = op.Path!, Path = op.Path!,
                        CreatedBy = change.Id, NameIntroducedBy = change.Id,
                    };
                    break;

                case OpKind.FileRemove:
                    s.Changed(op.Path);
                    s.Files.Remove(op.Path!);
                    s.FileLanguage.Remove(op.Path!);
                    foreach (var u in s.UnitsIn(op.Path!).ToList()) s.Units.Remove(u.Id);
                    break;

                case OpKind.UnitAdd:
                {
                    var parentId = op.Parent != null ? s.Resolve(op.Parent) : null;
                    var twin = parentId != null ? FindTwin(change, op, parentId, s) : null;
                    if (twin != null)
                    {
                        // Created independently elsewhere with the same name: the same symbol.
                        s.Link(op.Unit, twin.Id, change.Id);
                        break;
                    }
                    s.Changed(op.Path);
                    var parentPath = parentId != null && s.Units.TryGetValue(parentId, out var p) ? p.Path : op.Path ?? "";
                    s.Units[op.Unit] = new UnitState
                    {
                        Id = op.Unit, Kind = op.UnitKind ?? "unit", Name = op.Name ?? "", Path = parentPath,
                        Parent = parentId, CreatedBy = change.Id, NameIntroducedBy = change.Id,
                    };
                    break;
                }

                case OpKind.UnitRemove:
                    s.Changed(s.Units.GetValueOrDefault(unitId)?.Path);
                    foreach (var u in s.SelfAndDescendants(unitId).ToList()) s.Units.Remove(u.Id);
                    s.Units.Remove(unitId);
                    break;

                case OpKind.Rename:
                    if (s.Units.TryGetValue(unitId, out var renamed))
                    {
                        renamed.Name = op.Name!;
                        renamed.NameIntroducedBy = change.Id;
                        renames.Add((unitId, op.OldName!, op.Name!));
                    }
                    break;

                case OpKind.Move:
                    if (s.Units.TryGetValue(unitId, out var moved)) moved.Parent = op.Parent != null ? s.Resolve(op.Parent) : null;
                    break;

                case OpKind.Edit:
                    if (!op.Placement)
                    {
                        if (!s.Editors.TryGetValue(unitId, out var editors)) s.Editors[unitId] = editors = new List<string>(1);
                        if (editors.Count == 0 || editors[^1] != change.Id) editors.Add(change.Id);
                    }
                    ApplyEdit(change, op, unitId, s, known);
                    break;
            }
        }
        s.Applied.Add(change.Id);
        return renames;
    }

    /// <summary>
    /// An existing sibling that an added unit should be linked to: same kind and name under the
    /// same parent. Containers (namespaces, classes) always link; members (methods, fields) link
    /// only when their text is the same, so a different method with the same name (an overload)
    /// is kept as a separate unit.
    /// </summary>
    private UnitState? FindTwin(Change change, Op add, string parentId, Snapshot s)
    {
        if (add.Distinct || !s.Units.TryGetValue(parentId, out var parent)) return null;
        var twin = s.Children(parentId).FirstOrDefault(c => c.Id != add.Unit && c.Kind == add.UnitKind && c.Name == add.Name);
        if (twin == null) return null;
        var lang = languages.ByName(s.FileLanguage.GetValueOrDefault(parent.Path));
        if (lang != null && lang.IsContainer(twin.Kind)) return twin;
        var creation = change.Ops.FirstOrDefault(o => o.Kind == OpKind.Edit && o.Unit == add.Unit && !o.Placement);
        if (creation == null) return null;
        return SameShape(twin.Text, store.Objects.Get(creation.After ?? ObjectStore.Empty)) ? twin : null;
    }

    /// <summary>Equal once member markers and blank lines are ignored.</summary>
    private static bool SameShape(string a, string b)
    {
        static IEnumerable<string> Norm(string t) =>
            Lines.Split(t).Where(l => !Markers.IsMarker(l) && !string.IsNullOrWhiteSpace(l)).Select(l => l.TrimEnd());
        return Norm(a).SequenceEqual(Norm(b));
    }

    private void ApplyEdit(Change change, Op op, string unitId, Snapshot s, List<PendingRename> known)
    {
        if (!s.Units.TryGetValue(unitId, out var unit))
        {
            if (!op.Placement)
                s.Conflicts.Add(new ConflictInfo { Unit = unitId, Name = "(missing unit)", ChangeB = change.Id });
            return;
        }
        var before = s.TranslateMarkers(store.Objects.Get(op.Before ?? ObjectStore.Empty));
        var after = s.TranslateMarkers(store.Objects.Get(op.After ?? ObjectStore.Empty));

        // The creation text of a unit that was linked to an existing twin: if it says the same
        // thing (apart from where members sit), the existing text already covers it.
        if (before.Length == 0 && s.IsLinked(op.Unit) && SameShape(unit.Text, after)) return;

        s.Changed(unit.Path);
        var previous = unit.Text;
        if (known.Count > 0 && before != unit.Text) unit.Text = AsSeen(unit.Text, before, known);
        var result = Diff.Merge3(before, unit.Text, after,
            unit.LastEditBy != null ? Ids.Short(unit.LastEditBy) : "base", Ids.Short(change.Id));
        unit.Text = DedupeMarkers(result.Text);
        if (result.Conflict)
            s.Conflicts.Add(new ConflictInfo
            {
                Unit = unit.Id, Path = unit.Path, Name = unit.Name,
                ChangeA = unit.LastEditBy ?? "", ChangeB = change.Id,
            });
        if (change.Resolves != null)
            s.Conflicts.RemoveAll(c => c.Unit == unit.Id && change.Resolves.Contains(c.ChangeA) && change.Resolves.Contains(c.ChangeB));
        if (unit.Text == previous) return;
        unit.LastTouchBy = change.Id;
        if (!op.Placement) unit.LastEditBy = change.Id;
    }

    /// <summary>
    /// Whoever made this edit may have seen a line with a rename from elsewhere replayed onto it (Replayed), which the
    /// text here does not have yet: a line that is the same but for renames is taken as they saw it.
    /// </summary>
    private static string AsSeen(string text, string before, List<PendingRename> known)
    {
        var seen = Lines.Split(before).ToHashSet(StringComparer.Ordinal);
        var lines = Lines.Split(text);
        var any = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (seen.Contains(lines[i]) || Markers.IsMarker(lines[i])) continue;
            var line = lines[i];
            foreach (var r in known)
            {
                if (!line.Contains(r.Old, StringComparison.Ordinal)) continue;
                line = System.Text.RegularExpressions.Regex.Replace(line, $@"(?<!\w){System.Text.RegularExpressions.Regex.Escape(r.Old)}(?!\w)", _ => r.New);
                if (!seen.Contains(line)) continue;
                lines[i] = line;
                any = true;
                break;
            }
        }
        return any ? Lines.Join(lines) : text;
    }

    /// <summary>A member can only sit in one place; linking can otherwise leave a marker twice.</summary>
    private static string DedupeMarkers(string text)
    {
        var seen = new HashSet<string>();
        var lines = Lines.Split(text);
        if (!lines.Any(Markers.IsMarker)) return text;
        return Lines.Join(lines.Where(l => !Markers.IsMarker(l) || seen.Add(l)));
    }

    /// <summary>
    /// A rename is stored as intent, so references written by changes that never saw it
    /// are rewritten here, using the grammar to touch identifiers only. Whoever renamed it saw the rest of the
    /// code: a name left as it was there (the same word for something else) stays.
    /// </summary>
    private Snapshot Replayed(Stage stage)
    {
        var due = stage.Renames.Select(r => (Rename: r, By: r.Suspects.Where(id => Unaware(id, r.Change)).ToHashSet(StringComparer.Ordinal))).Where(r => r.By.Count > 0).ToList();
        if (due.Count == 0) return stage.Snap;
        var s = stage.Snap.Copy();
        var written = LinesWritten(s, due.SelectMany(r => r.By).ToHashSet(StringComparer.Ordinal));
        foreach (var (rename, by) in due)
        {
            var (oldName, newName) = (rename.Old, rename.New);
            if (s.Units.Values.Any(u => u.Name == oldName && u.Kind != "file"))
            {
                s.Adaptations.Add($"kept references to '{oldName}': another symbol still has that name");
                continue;
            }
            var family = FamilyOf(s, rename.Unit);
            var paths = written.Where(w => w.Value.Any(l => by.Contains(l.By))).Select(w => s.Units.GetValueOrDefault(w.Key)?.Path).ToHashSet();
            foreach (var path in s.Files.Keys.Where(paths.Contains).ToList())
            {
                var lang = languages.ByName(s.FileLanguage.GetValueOrDefault(path));
                if (lang == null || !languages.IsAvailable(lang)) continue;
                var map = new List<(string Unit, int Line)>();
                var text = s.Render(path, map);
                if (!text.Contains(oldName, StringComparison.Ordinal)) continue;

                // Identifier positions come from the language's outline parser (strings and comments excluded).
                var own = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                List<string> Own(string unit) => own.TryGetValue(unit, out var l) ? l : own[unit] = Lines.Split(s.Units[unit].Text);
                var hits = UnitExtractor.Parse(path, text, languages).Identifiers
                    .Where(t => t.Text == oldName && (family == null || t.Language == null && lang.Template == null && !InPage(s, rename.Unit) || languages.ByName(t.Language ?? lang.Name)?.Family == family))
                    .Select(t => (Row: t.Line, Col: t.ByteColumn))
                    .Where(h => h.Row < map.Count && written.TryGetValue(map[h.Row].Unit, out var lines) && Own(map[h.Row].Unit)[map[h.Row].Line].Trim() is var line && lines.Any(w => w.Line == line && by.Contains(w.By)))
                    .ToList();
                if (hits.Count == 0) continue;

                foreach (var byUnit in hits.GroupBy(h => map[h.Row].Unit))
                {
                    var unit = s.Units[byUnit.Key];
                    var lines = Lines.Split(unit.Text);
                    foreach (var byLine in byUnit.GroupBy(h => map[h.Row].Line))
                    {
                        var bytes = Encoding.UTF8.GetBytes(lines[byLine.Key]).ToList();
                        foreach (var hit in byLine.OrderByDescending(h => h.Col))
                        {
                            bytes.RemoveRange(hit.Col, Encoding.UTF8.GetByteCount(oldName));
                            bytes.InsertRange(hit.Col, Encoding.UTF8.GetBytes(newName));
                        }
                        var was = lines[byLine.Key].Trim();
                        lines[byLine.Key] = Encoding.UTF8.GetString(bytes.ToArray());
                        // It may be renamed again.
                        foreach (var w in written[byUnit.Key].Where(w => w.Line == was).ToList()) written[byUnit.Key].Add((lines[byLine.Key].Trim(), w.By));
                    }
                    unit.Text = Lines.Join(lines);
                }
                s.Changed(path);
                s.Adaptations.Add($"{path}: rewrote {hits.Count} reference(s) {oldName} -> {newName} (rename in {Ids.Short(rename.Change)})");
            }
        }
        return s;
    }

    /// <summary>The languages that see a unit's name: a script's function is not the C# method of that name in the same page.</summary>
    private string? FamilyOf(Snapshot s, string id)
    {
        if (!s.Units.TryGetValue(id, out var unit) || languages.ByName(s.FileLanguage.GetValueOrDefault(unit.Path)) is not { } language || !languages.IsAvailable(language)) return null;
        return language.Template == null ? language.Family : language.Embedded.Values.FirstOrDefault(l => l.HasGrammar && l.Grammar.UnitKinds.Contains(unit.Kind))?.Family;
    }

    private bool InPage(Snapshot s, string id)
        => s.Units.TryGetValue(id, out var unit) && languages.ByName(s.FileLanguage.GetValueOrDefault(unit.Path)) is { Template: not null };

    /// <summary>For each unit, the lines some of the changes wrote in it.</summary>
    private Dictionary<string, List<(string Line, string By)>> LinesWritten(Snapshot s, HashSet<string> by)
    {
        var written = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);
        foreach (var change in s.Applied.Where(by.Contains).Select(store.GetChange))
        foreach (var op in change.Ops)
        {
            var lines = Stage.LinesWritten(op, store);
            if (lines.Count == 0) continue;
            var unit = s.Resolve(op.Unit);
            if (!written.TryGetValue(unit, out var list)) written[unit] = list = new List<(string, string)>();
            list.AddRange(lines.Select(l => (l, change.Id)));
        }
        return written;
    }

    /// <summary>
    /// Neither of two changes was made with the other one at hand. What does not change any more went into the choice
    /// of suspects (Stage.NeverMet); this leaves what features have pulled.
    /// </summary>
    private bool Unaware(string change, string rename)
    {
        var (a, b) = (store.GetChange(change), store.GetChange(rename));
        bool Pulled(Change later, Change earlier)
            => store.HasFeature(later.Origin) && store.GetFeature(later.Origin).Pulls.Any(p => p.Time <= later.Time && p.Changes.Contains(earlier.Id));
        return !Pulled(a, b) && !Pulled(b, a);
    }
}
