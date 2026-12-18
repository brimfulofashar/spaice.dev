using ChangeGraph.Model;
using ChangeGraph.Storage;
using ChangeGraph.Syntax;
using ChangeGraph.Text;

namespace ChangeGraph.Engine;

/// <summary>
/// Turns working-directory edits into changes. Each affected unit gets its own change
/// (all sharing one group and intent), so later a single symbol can be pulled, withdrawn
/// or revoked without dragging the rest of the edit along.
/// </summary>
public sealed class Recorder(RepoStore store, LanguageRegistry languages)
{
    public List<Change> Plan(Snapshot snap, IReadOnlyDictionary<string, string> disk,
        string feature, string intent, string author, DateTimeOffset time)
        => new Session(store, languages, snap, feature, intent, author, time).Run(disk);

    private sealed class Session
    {
        private readonly RepoStore _store;
        private readonly LanguageRegistry _languages;
        private readonly Snapshot _snap;
        private readonly string _feature, _intent, _author, _group;
        private readonly DateTimeOffset _time;
        private readonly Dictionary<string, Change> _changes = new();
        private readonly List<string> _order = new();
        private readonly Dictionary<string, ParsedUnit> _newUnits = new();
        private readonly Dictionary<string, HashSet<string>> _refs = new();
        private readonly HashSet<string> _coreEdited = new();
        private readonly Dictionary<string, string> _currentName = new();

        public Session(RepoStore store, LanguageRegistry languages, Snapshot snap,
            string feature, string intent, string author, DateTimeOffset time)
        {
            _store = store;
            _languages = languages;
            _snap = snap;
            _feature = feature;
            _intent = intent;
            _author = author;
            _time = time;
            _group = Ids.New('g');
        }

        private Change For(string unitId)
        {
            if (_changes.TryGetValue(unitId, out var c)) return c;
            c = new Change
            {
                Id = Ids.New('c'),
                Group = _group,
                Intent = _intent,
                Author = _author,
                Origin = _feature,
                Time = _time.AddTicks(_order.Count),
            };
            _changes[unitId] = c;
            _order.Add(unitId);
            return c;
        }

        private string Put(string text) => _store.Objects.Put(text);

        public List<Change> Run(IReadOnlyDictionary<string, string> disk)
        {
            var paths = _snap.Files.Keys.Union(disk.Keys).OrderBy(p => p, StringComparer.Ordinal).ToList();
            foreach (var path in paths)
            {
                var snapText = _snap.Files.ContainsKey(path) ? _snap.Render(path) : null;
                var diskText = disk.GetValueOrDefault(path);
                if (snapText == diskText) continue;
                if (diskText == null) RemoveFile(path);
                else RecordFile(path, snapText, diskText);
            }
            var result = _order.Select(u => Finish(u, _changes[u])).ToList();
            return result;
        }

        private void RemoveFile(string path)
        {
            var root = _snap.Files[path];
            var c = For(root);
            c.Ops.Add(new Op { Kind = OpKind.FileRemove, Unit = root, Path = path });
        }

        // ---- per-file diff -----------------------------------------------------

        private void RecordFile(string path, string? snapText, string diskText)
        {
            var parsed = UnitExtractor.Parse(path, diskText, _languages);
            var idOf = new Dictionary<ParsedUnit, string>();

            if (snapText == null)
            {
                var rootId = Ids.New('u');
                idOf[parsed.Root] = rootId;
                For(rootId).Ops.Add(new Op
                {
                    Kind = OpKind.FileAdd, Unit = rootId, Path = path, Language = parsed.Language?.Name,
                });
            }
            else
            {
                idOf[parsed.Root] = _snap.Files[path];
                MatchChildren(parsed, parsed.Root, _snap.Files[path], idOf);
                MatchMoves(parsed, path, idOf);
            }

            foreach (var u in parsed.Root.SelfAndDescendants())
            {
                if (idOf.ContainsKey(u)) continue;
                idOf[u] = Ids.New('u');
                _newUnits[idOf[u]] = u;
            }
            string IdOf(ParsedUnit u) => idOf[u];

            foreach (var pu in parsed.Root.SelfAndDescendants())
                ProcessUnit(parsed, pu, IdOf(pu), pu.Parent != null ? IdOf(pu.Parent) : null, IdOf, path);

            if (snapText != null)
            {
                var kept = idOf.Values.ToHashSet();
                foreach (var old in _snap.UnitsIn(path).ToList())
                {
                    if (kept.Contains(old.Id) || old.Parent == null) continue;
                    if (!kept.Contains(old.Parent)) continue; // removed together with its parent
                    var c = For(old.Id);
                    var survivors = Markers.ChildIds(old.Text).Where(kept.Contains).ToList();
                    if (survivors.Count > 0)
                        c.Ops.Add(new Op
                        {
                            Kind = OpKind.Edit, Unit = old.Id, Placement = true,
                            Before = Put(old.Text), After = Put(Markers.Remove(old.Text, survivors)),
                        });
                    c.Ops.Add(new Op { Kind = OpKind.UnitRemove, Unit = old.Id, Name = old.Name, UnitKind = old.Kind });
                }
            }
        }

        /// <summary>Matches new children to old ones by kind+name+ordinal, then by similarity (renames).</summary>
        private void MatchChildren(ParsedFile file, ParsedUnit parsedParent, string oldParentId, Dictionary<ParsedUnit, string> idOf)
        {
            var matchedOld = idOf.Values.ToHashSet();
            var oldChildren = _snap.Children(oldParentId).Where(c => !matchedOld.Contains(c.Id)).ToList();
            // Pair by kind+name. When a name occurs more than once on either side (re-opened Ruby
            // classes, Swift extensions, Go const groups, a shell variable assigned twice), pair the
            // duplicates by content with an order-preserving alignment, so removing or adding one of
            // them is seen as exactly that and not as a cascade of edits to its namesakes.
            var oldGroups = oldChildren.GroupBy(c => (c.Kind, c.Name)).ToDictionary(g => g.Key, g => g.ToList());
            var newGroups = parsedParent.Children.GroupBy(c => (c.Kind, c.Name)).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var (key, news) in newGroups)
            {
                if (!oldGroups.TryGetValue(key, out var olds)) continue;
                if (olds.Count == 1 && news.Count == 1) { idOf[news[0]] = olds[0].Id; continue; }
                foreach (var (ni, oi) in AlignDuplicates(file, news, olds)) idOf[news[ni]] = olds[oi].Id;
            }
            var used = idOf.Values.ToHashSet();
            var oldByKey = oldChildren.Where(o => !used.Contains(o.Id)).ToDictionary(o => o.Id);
            var unmatchedNew = parsedParent.Children.Where(c => !idOf.ContainsKey(c)).ToList();

            // Rename detection: same kind, similar body once the name is substituted.
            var candidates = new List<(double Score, ParsedUnit New, UnitState Old)>();
            foreach (var n in unmatchedNew)
            foreach (var o in oldByKey.Values.Where(o => o.Kind == n.Kind))
            {
                var oldLines = Lines.Split(Markers.Remove(o.Text, Markers.ChildIds(o.Text).ToList()).Replace(o.Name, n.Name));
                var newText = file.OwnText(n, _ => "x");
                var newLines = Lines.Split(newText).Where(l => !Markers.IsMarker(l)).ToList();
                var score = Diff.Similarity(oldLines, newLines);
                if (score >= 0.5) candidates.Add((score, n, o));
            }
            foreach (var (_, n, o) in candidates.OrderByDescending(c => c.Score))
            {
                if (idOf.ContainsKey(n) || idOf.ContainsValue(o.Id)) continue;
                idOf[n] = o.Id;
            }

            foreach (var child in parsedParent.Children)
                if (idOf.TryGetValue(child, out var id))
                    MatchChildren(file, child, id, idOf);
        }

        /// <summary>
        /// Order-preserving pairing of same-named siblings that maximises the number of pairs first
        /// and their similarity second (own text plus the names of everything nested inside).
        /// </summary>
        private List<(int New, int Old)> AlignDuplicates(ParsedFile file, List<ParsedUnit> news, List<UnitState> olds)
        {
            var newSig = news.Select(n => Signature(file, n)).ToList();
            var oldSig = olds.Select(OldSignature).ToList();
            int n = news.Count, m = olds.Count;
            var score = new double[n + 1, m + 1];
            for (var i = 1; i <= n; i++)
            for (var j = 1; j <= m; j++)
            {
                var pair = score[i - 1, j - 1] + 1 + Diff.Similarity(newSig[i - 1], oldSig[j - 1]);
                score[i, j] = Math.Max(pair, Math.Max(score[i - 1, j], score[i, j - 1]));
            }
            var result = new List<(int, int)>();
            for (int i = n, j = m; i > 0 && j > 0;)
            {
                if (score[i, j] == score[i - 1, j]) i--;
                else if (score[i, j] == score[i, j - 1]) j--;
                else { result.Add((i - 1, j - 1)); i--; j--; }
            }
            result.Reverse();
            return result;
        }

        private static List<string> Signature(ParsedFile file, ParsedUnit u)
        {
            var lines = Lines.Split(file.OwnText(u, _ => "x")).Where(l => !Markers.IsMarker(l)).ToList();
            foreach (var d in u.SelfAndDescendants().Skip(1)) lines.Add("\u0002" + d.Kind + " " + d.Name);
            return lines;
        }

        private List<string> OldSignature(UnitState u)
        {
            var lines = Lines.Split(Markers.Remove(u.Text, Markers.ChildIds(u.Text).ToList())).ToList();
            foreach (var d in _snap.SelfAndDescendants(u.Id).Skip(1)) lines.Add("\u0002" + d.Kind + " " + d.Name);
            return lines;
        }

        /// <summary>Units that moved to another parent in the same file keep their identity.</summary>
        private void MatchMoves(ParsedFile file, string path, Dictionary<ParsedUnit, string> idOf)
        {
            var matched = idOf.Values.ToHashSet();
            var oldLeft = _snap.UnitsIn(path).Where(u => u.Parent != null && !matched.Contains(u.Id)).ToList();
            var newLeft = file.Root.SelfAndDescendants().Where(u => u.Parent != null && !idOf.ContainsKey(u)).ToList();
            foreach (var n in newLeft)
            {
                var olds = oldLeft.Where(o => o.Kind == n.Kind && o.Name == n.Name).ToList();
                if (olds.Count != 1 || newLeft.Count(x => x.Kind == n.Kind && x.Name == n.Name) != 1) continue;
                idOf[n] = olds[0].Id;
                oldLeft.Remove(olds[0]);
                MatchChildren(file, n, olds[0].Id, idOf);
            }
        }

        private void ProcessUnit(ParsedFile file, ParsedUnit pu, string id, string? parentId,
            Func<ParsedUnit, string> idOf, string path)
        {
            var newText = file.OwnText(pu, idOf);
            var newChildren = Markers.ChildIds(newText).ToList();
            var exists = _snap.Units.TryGetValue(id, out var old);
            var isRoot = pu.Parent == null;
            if (!isRoot) _currentName[id] = pu.Name;

            if (file.Language != null)
                _refs[id] = file.OwnIdentifiers(pu);

            string placementBase;
            List<string> addedHere;
            if (!exists)
            {
                if (!isRoot)
                    For(id).Ops.Add(new Op
                    {
                        Kind = OpKind.UnitAdd, Unit = id, Parent = parentId, UnitKind = pu.Kind, Name = pu.Name, Path = path,
                        Distinct = pu.Parent!.Children.Any(c => c != pu && c.Kind == pu.Kind && c.Name == pu.Name),
                    });
                addedHere = newChildren;
                var core = Markers.RemoveBlocks(newText, addedHere);
                For(id).Ops.Add(new Op { Kind = OpKind.Edit, Unit = id, Before = ObjectStore.Empty, After = Put(core) });
                _coreEdited.Add(id);
                placementBase = core;
            }
            else
            {
                var oldChildren = Markers.ChildIds(old!.Text).ToList();
                addedHere = newChildren.Except(oldChildren).ToList();
                var removedHere = oldChildren.Except(newChildren).ToList();

                // 1. Children that left (removed or moved elsewhere) take their block with them,
                //    each removal stacked on the previous one.
                var current = old.Text;
                foreach (var gone in removedHere)
                {
                    var after = Markers.RemoveBlocks(current, new[] { gone });
                    For(gone).Ops.Add(new Op
                    {
                        Kind = OpKind.Edit, Unit = id, Placement = true, Before = Put(current), After = Put(after),
                    });
                    current = after;
                }

                // 2. The unit's own edit (header, body, reordering of kept members), on top of the removals.
                var coreBefore = current;
                var coreAfter = Markers.RemoveBlocks(newText, addedHere);
                if (!isRoot && old.Name != pu.Name)
                    For(id).Ops.Add(new Op { Kind = OpKind.Rename, Unit = id, OldName = old.Name, Name = pu.Name });
                if (!isRoot && old.Parent != parentId)
                    For(id).Ops.Add(new Op { Kind = OpKind.Move, Unit = id, Parent = parentId });
                if (coreBefore != coreAfter)
                {
                    For(id).Ops.Add(new Op { Kind = OpKind.Edit, Unit = id, Before = Put(coreBefore), After = Put(coreAfter) });
                    _coreEdited.Add(id);
                }

                // 3. Arrivals are placed on top of the edited text (below).
                placementBase = coreAfter;
            }

            // Children that arrived here (new or moved in) place their own block, in position order,
            // each on top of the previous so blank separators between new siblings are kept.
            var basis = placementBase;
            for (var i = 0; i < addedHere.Count; i++)
            {
                var child = addedHere[i];
                var target = Markers.RemoveBlocks(newText, addedHere.Skip(i + 1).ToList());
                var after = InsertAligned(basis, target, child);
                For(child).Ops.Add(new Op
                {
                    Kind = OpKind.Edit, Unit = id, Placement = true, Before = Put(basis), After = Put(after),
                });
                basis = after;
            }
        }

        /// <summary>
        /// Inserts the child's block (marker plus separator) into <paramref name="baseText"/>,
        /// next to the lines it sits beside in <paramref name="target"/>.
        /// </summary>
        private static string InsertAligned(string baseText, string target, string childId)
        {
            var b = Lines.Split(baseText);
            var t = Lines.Split(target);
            var k = t.IndexOf(Markers.Line(childId));
            var (s, e) = Markers.Block(t, k);
            var block = t.GetRange(s, e - s + 1);
            var rest = t.Take(s).Concat(t.Skip(e + 1)).ToList();
            var m = Diff.Match(rest, b);
            var at = b.Count;
            var found = false;
            for (var j = s - 1; j >= 0 && !found; j--)
                if (m[j] >= 0) { at = m[j] + 1; found = true; }
            for (var j = s; j < rest.Count && !found; j++)
                if (m[j] >= 0) { at = m[j]; found = true; }
            b.InsertRange(at, block);
            return Lines.Join(b);
        }

        // ---- dependencies, summaries -------------------------------------------

        private Change Finish(string unitId, Change c)
        {
            var deps = new List<Dependency>();
            void Dep(string? on, string reason)
            {
                if (on == null || on == c.Id || deps.Any(d => d.On == on)) return;
                deps.Add(new Dependency { On = on, Reason = reason });
            }
            string? CreatorOf(string unit) =>
                _snap.Units.TryGetValue(unit, out var s) ? s.CreatedBy
                : _changes.TryGetValue(unit, out var pending) ? pending.Id : null;

            var touches = new List<string>();
            foreach (var op in c.Ops)
            {
                _snap.Units.TryGetValue(op.Unit, out var state);
                switch (op.Kind)
                {
                    case OpKind.FileAdd:
                        touches.Add(op.Unit);
                        break;
                    case OpKind.FileRemove:
                        foreach (var u in _snap.UnitsIn(op.Path!))
                        {
                            touches.Add(u.Id);
                            Dep(u.CreatedBy, "removes its file");
                            Dep(u.LastEditBy, "removes its file");
                        }
                        break;
                    case OpKind.UnitAdd:
                        touches.Add(op.Unit);
                        Dep(CreatorOf(op.Parent!), "parent");
                        c.Defines.Add(op.Name!);
                        break;
                    case OpKind.UnitRemove:
                        foreach (var u in _snap.SelfAndDescendants(op.Unit))
                        {
                            touches.Add(u.Id);
                            Dep(u.CreatedBy, "removes it");
                            Dep(u.LastEditBy, "removes it");
                        }
                        break;
                    case OpKind.Rename:
                        touches.Add(op.Unit);
                        Dep(state?.CreatedBy, "renames it");
                        Dep(state?.NameIntroducedBy, "renames it");
                        c.Defines.Add(op.Name!);
                        break;
                    case OpKind.Move:
                        touches.Add(op.Unit);
                        Dep(state?.CreatedBy, "moves it");
                        Dep(CreatorOf(op.Parent!), "new parent");
                        break;
                    case OpKind.Edit when op.Placement:
                        Dep(CreatorOf(op.Unit), "parent");
                        break;
                    case OpKind.Edit:
                        touches.Add(op.Unit);
                        if (state != null)
                        {
                            Dep(state.CreatedBy, "edits it");
                            Dep(state.LastEditBy, "previous edit");
                        }
                        break;
                }
            }

            // Symbol dependencies: names this change's code uses, resolved to whoever introduced them.
            if (_coreEdited.Contains(unitId) && _refs.TryGetValue(unitId, out var names))
            {
                var index = NameIndex();
                var ownName = CurrentName(unitId);
                foreach (var name in names.Where(n => n != ownName).OrderBy(n => n, StringComparer.Ordinal))
                {
                    if (!index.TryGetValue(name, out var holders)) continue;
                    var introducers = holders.Where(h => h != unitId)
                        .Select(h => _changes.TryGetValue(h, out var pc) && pc.Ops.Any(o => o.Kind is OpKind.Rename or OpKind.UnitAdd)
                            ? pc.Id
                            : _snap.Units.TryGetValue(h, out var s) ? s.NameIntroducedBy : null)
                        .OfType<string>().Distinct().ToList();
                    if (introducers.Count == 0) continue;
                    c.References.Add(name);
                    foreach (var i in introducers) Dep(i, $"uses '{name}'");
                }
            }

            // Editing a conflicted unit records a resolution for that pair of changes.
            var conflict = _snap.Conflicts.FirstOrDefault(x => x.Unit == unitId && x.ChangeA != "" && x.ChangeB != "");
            if (conflict != null && _coreEdited.Contains(unitId))
            {
                c.Resolves = new List<string> { conflict.ChangeA, conflict.ChangeB };
                Dep(conflict.ChangeA, "resolves conflict");
                Dep(conflict.ChangeB, "resolves conflict");
            }

            c.Deps = deps;
            c.Touches = touches.Distinct().ToList();
            c.Summary = Summarise(unitId, c);
            return c;
        }

        private Dictionary<string, List<string>>? _nameIndex;

        private string CurrentName(string unitId)
            => _currentName.TryGetValue(unitId, out var n) ? n
                : _snap.Units.TryGetValue(unitId, out var s) ? s.Name : "";

        /// <summary>Symbol name → units that carry it after this recording (removed units excluded).</summary>
        private Dictionary<string, List<string>> NameIndex()
        {
            if (_nameIndex != null) return _nameIndex;
            var removed = _changes.Where(kv => kv.Value.Ops.Any(o => o.Kind is OpKind.UnitRemove or OpKind.FileRemove))
                .SelectMany(kv => _snap.SelfAndDescendants(kv.Key).Select(u => u.Id)).ToHashSet();
            _nameIndex = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var uid in _snap.Units.Keys.Concat(_newUnits.Keys).Distinct())
            {
                if (removed.Contains(uid)) continue;
                var kind = _snap.Units.TryGetValue(uid, out var s) ? s.Kind : _newUnits[uid].Kind;
                if (kind == "file") continue;
                var name = CurrentName(uid);
                if (!_nameIndex.TryGetValue(name, out var list)) _nameIndex[name] = list = new List<string>();
                list.Add(uid);
            }
            return _nameIndex;
        }

        private string Summarise(string unitId, Change c)
        {
            string Describe(string unit)
            {
                if (_newUnits.TryGetValue(unit, out var pu)) return $"{pu.Kind} {pu.Name}";
                if (_snap.Units.TryGetValue(unit, out var s)) return s.Kind == "file" ? $"file {s.Name}" : $"{s.Kind} {s.Name}";
                return unit;
            }
            var parts = new List<string>();
            foreach (var op in c.Ops)
            {
                switch (op.Kind)
                {
                    case OpKind.FileAdd: parts.Add($"add file {op.Path}"); break;
                    case OpKind.FileRemove: parts.Add($"remove file {op.Path}"); break;
                    case OpKind.UnitAdd: parts.Add($"add {op.UnitKind} {op.Name}"); break;
                    case OpKind.UnitRemove: parts.Add($"remove {op.UnitKind} {op.Name}"); break;
                    case OpKind.Rename: parts.Add($"rename {op.OldName} -> {op.Name}"); break;
                    case OpKind.Move: parts.Add($"move {Describe(op.Unit)}"); break;
                    case OpKind.Edit when !op.Placement && !c.Ops.Any(o => o.Kind is OpKind.UnitAdd or OpKind.FileAdd):
                        parts.Add($"edit {Describe(op.Unit)}"); break;
                }
            }
            if (c.Resolves != null) parts.Add("resolve conflict");
            return parts.Count > 0 ? string.Join(", ", parts.Distinct()) : $"reposition {Describe(unitId)}";
        }
    }
}
