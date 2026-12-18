using System.Text;
using ChangeGraph.Model;
using ChangeGraph.Storage;
using ChangeGraph.Syntax;
using ChangeGraph.Text;

namespace ChangeGraph.Engine;

/// <summary>
/// Computes a snapshot from a set of changes: closes over stored conflict resolutions,
/// orders the changes by their dependencies, applies them unit by unit with three-way
/// merges, then replays renames onto references written by concurrent changes.
/// </summary>
public sealed class Materializer(RepoStore store, LanguageRegistry languages)
{
    // Recomputed per build: resolutions recorded since the last build must be picked up.
    private List<Change> ResolutionPool => store.AllChanges().Where(c => c.Resolves != null).ToList();

    public Snapshot Build(IEnumerable<string> changeIds)
    {
        var set = new HashSet<string>(changeIds);
        AddResolutions(set);

        var missing = new List<string>();
        foreach (var id in set)
        foreach (var dep in store.GetChange(id).Deps)
            if (!set.Contains(dep.On))
                missing.Add($"{Ids.Short(id)} needs {Ids.Short(dep.On)} ({dep.Reason})");
        if (missing.Count > 0)
            throw new CgException("Change set is not closed under dependencies:\n  " + string.Join("\n  ", missing.Distinct()));

        var snapshot = new Snapshot { ChangeSet = set };
        var renames = new List<(string Unit, string Old, string New, string Change)>();
        foreach (var change in Order(set))
        {
            Apply(change, snapshot, renames);
            snapshot.Applied.Add(change.Id);
        }
        ReplayRenames(snapshot, renames);
        return snapshot;
    }

    /// <summary>Adds every stored resolution whose conflicting pair (and dependencies) is present.</summary>
    public void AddResolutions(HashSet<string> set)
    {
        bool added;
        do
        {
            added = false;
            foreach (var r in ResolutionPool)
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
        foreach (var d in c.Deps.Where(d => !d.IsSymbolic).Select(d => d.On).Distinct())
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

    private void Apply(Change change, Snapshot s, List<(string, string, string, string)> renames)
    {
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
                    s.Files[op.Path!] = op.Unit;
                    s.FileLanguage[op.Path!] = op.Language;
                    s.Units[op.Unit] = new UnitState
                    {
                        Id = op.Unit, Kind = "file", Name = op.Path!, Path = op.Path!,
                        CreatedBy = change.Id, NameIntroducedBy = change.Id,
                    };
                    break;

                case OpKind.FileRemove:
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
                    var parentPath = parentId != null && s.Units.TryGetValue(parentId, out var p) ? p.Path : op.Path ?? "";
                    s.Units[op.Unit] = new UnitState
                    {
                        Id = op.Unit, Kind = op.UnitKind ?? "unit", Name = op.Name ?? "", Path = parentPath,
                        Parent = parentId, CreatedBy = change.Id, NameIntroducedBy = change.Id,
                    };
                    break;
                }

                case OpKind.UnitRemove:
                    foreach (var u in s.SelfAndDescendants(unitId).ToList()) s.Units.Remove(u.Id);
                    s.Units.Remove(unitId);
                    break;

                case OpKind.Rename:
                    if (s.Units.TryGetValue(unitId, out var renamed))
                    {
                        renamed.Name = op.Name!;
                        renamed.NameIntroducedBy = change.Id;
                        renames.Add((unitId, op.OldName!, op.Name!, change.Id));
                    }
                    break;

                case OpKind.Move:
                    if (s.Units.TryGetValue(unitId, out var moved)) moved.Parent = op.Parent != null ? s.Resolve(op.Parent) : null;
                    break;

                case OpKind.Edit:
                    ApplyEdit(change, op, unitId, s);
                    break;
            }
        }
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

    private void ApplyEdit(Change change, Op op, string unitId, Snapshot s)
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

        var previous = unit.Text;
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
        if (!op.Placement && unit.Text != previous) unit.LastEditBy = change.Id;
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
    /// are rewritten here, using the grammar to touch identifiers only.
    /// </summary>
    private void ReplayRenames(Snapshot s, List<(string Unit, string Old, string New, string Change)> renames)
    {
        foreach (var (unitId, oldName, newName, changeId) in renames)
        {
            if (s.Units.Values.Any(u => u.Name == oldName && u.Kind != "file"))
            {
                s.Adaptations.Add($"kept references to '{oldName}': another symbol still has that name");
                continue;
            }
            foreach (var path in s.Files.Keys.ToList())
            {
                var lang = languages.ByName(s.FileLanguage.GetValueOrDefault(path));
                if (lang == null || !languages.IsAvailable(lang)) continue;
                var map = new List<(string Unit, int Line)>();
                var text = s.Render(path, map);
                if (!text.Contains(oldName, StringComparison.Ordinal)) continue;

                // Identifier positions come from the language's outline parser (strings and comments excluded).
                var hits = UnitExtractor.Parse(path, text, languages).Identifiers
                    .Where(t => t.Text == oldName)
                    .Select(t => (Row: t.Line, Col: t.ByteColumn))
                    .ToList();
                if (hits.Count == 0) continue;

                foreach (var byUnit in hits.Where(h => h.Row < map.Count).GroupBy(h => map[h.Row].Unit))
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
                        lines[byLine.Key] = Encoding.UTF8.GetString(bytes.ToArray());
                    }
                    unit.Text = Lines.Join(lines);
                }
                s.Adaptations.Add($"{path}: rewrote {hits.Count} reference(s) {oldName} -> {newName} (rename in {Ids.Short(changeId)})");
            }
        }
    }
}
