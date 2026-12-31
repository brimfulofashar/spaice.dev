using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Syntax;
using VersionControl.Text;

namespace VersionControl.Engine;

/// <summary>
/// Turns working-directory edits into changes. Each affected unit gets its own change
/// (all sharing one group and intent), so later a single symbol can be pulled, withdrawn
/// or revoked without dragging the rest of the edit along.
/// </summary>
public sealed partial class Recorder(RepoStore store, LanguageRegistry languages)
{
    /// <summary>What went wrong while finding dependencies in the last plan, if anything.</summary>
    public string? Warning { get; private set; }

    /// <param name="needs">Dependencies the author declares: "Checkout.Pay -> orders.sql: reads the table".</param>
    /// <param name="look">Only to show what was edited (cg status): nothing is stored, and what the code uses is left out.</param>
    /// <param name="seed">What this is a recording of, for ids that are the same wherever it is recorded; ids are random without.</param>
    public List<Change> Plan(Snapshot snap, IReadOnlyDictionary<string, string> disk,
        string feature, string intent, string author, DateTimeOffset time, IReadOnlyList<string>? needs = null, bool look = false, string? seed = null)
    {
        var session = new Session(store, languages, snap, feature, intent, author, time) { Look = look, Seed = seed };
        var changes = session.Run(disk, needs ?? Array.Empty<string>());
        Warning = session.Warning;
        return changes;
    }

    private sealed partial class Session
    {
        private readonly RepoStore _store;
        private readonly LanguageRegistry _languages;
        private readonly Snapshot _snap;
        private readonly string _feature, _intent, _author;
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
        }

        private Change For(string unitId)
        {
            if (_changes.TryGetValue(unitId, out var c)) return c;
            c = new Change
            {
                Id = Ids.New('c'),
                Intent = _intent,
                Author = _author,
                Origin = _feature,
                Time = _time.AddTicks(_order.Count),
            };
            _changes[unitId] = c;
            _order.Add(unitId);
            return c;
        }

        public bool Look { get; init; }
        public string? Seed { get; init; }

        private readonly Dictionary<string, int> _made = new(StringComparer.Ordinal);

        /// <summary>An id for a new unit: the same for everyone who reads the same commit.</summary>
        private string NewUnit(string? parent, string kind, string name)
        {
            if (Seed == null) return Ids.New('u');
            var what = $"{parent}\n{kind}\n{name}";
            var n = _made[what] = _made.GetValueOrDefault(what) + 1;
            return Ids.Of('u', $"{Seed}\n{what}\n{n}");
        }

        /// <summary>
        /// Names the changes by what they do and what they build on, now that all of it is known. A commit that was cherry-picked
        /// has the same author, time and message as the first one: what both do to the same code is the same change, and what they
        /// do to code that came about in another way is not.
        /// </summary>
        private void Name()
        {
            var group = Seed == null ? Ids.New('g') : Ids.Of('g', Seed);
            foreach (var (unit, c) in _changes)
            {
                c.Group = group;
                if (Seed == null) continue;
                var below = c.Ops.SelectMany(o => Below(o, _ => null)).Select(b => b.On).Concat(Settles(unit)).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
                c.Upon = below.Count > 0 ? Ids.Of('b', string.Join(' ', below)) : null;
                c.Id = c.NameFrom(Seed);
            }
        }

        /// <summary>
        /// The changes whose conflicts an edit of this unit puts an end to: all there are in it, since whoever edits it has
        /// all of them before their eyes. Two edits in a row on one side conflict with the other side one after the other.
        /// </summary>
        private List<string> Settles(string unit)
            => _coreEdited.Contains(unit) ? _snap.Conflicts.Where(x => x.Unit == unit && x.ChangeA != "" && x.ChangeB != "").SelectMany(x => new[] { x.ChangeA, x.ChangeB }).Distinct().ToList() : [];

        /// <summary>The changes without which one cannot be applied, and why.</summary>
        /// <param name="pending">What to give for one of this recording, which makes this unit.</param>
        private IEnumerable<(string? On, string Reason)> Below(Op op, Func<string, string?> pending)
        {
            string? CreatorOf(string unit) => _snap.Units.TryGetValue(unit, out var s) ? s.CreatedBy : _changes.ContainsKey(unit) ? pending(unit) : null;
            _snap.Units.TryGetValue(op.Unit, out var state);
            return op.Kind switch
            {
                OpKind.FileRemove => _snap.UnitsIn(op.Path!).SelectMany(u => new[] { ((string?)u.CreatedBy, "removes its file"), (u.LastEditBy, "removes its file") }),
                OpKind.UnitAdd => [(CreatorOf(op.Parent!), "parent")],
                OpKind.UnitRemove => _snap.SelfAndDescendants(op.Unit).SelectMany(u => new[] { ((string?)u.CreatedBy, "removes it"), (u.LastEditBy, "removes it") }),
                OpKind.Rename => [(state?.CreatedBy, "renames it"), (state?.NameIntroducedBy, "renames it")],
                OpKind.Move => [(state?.CreatedBy, "moves it"), (CreatorOf(op.Parent!), "new parent")],
                OpKind.Edit when op.Placement => [(CreatorOf(op.Unit), "parent")],
                OpKind.Edit when state != null => [(state.CreatedBy, "edits it"), (state.LastEditBy, "previous edit")],
                _ => [],
            };
        }

        private string Put(string text) => Look ? "" : _store.Objects.Put(text);

        public List<Change> Run(IReadOnlyDictionary<string, string> disk, IReadOnlyList<string> needs)
        {
            var paths = _snap.Files.Keys.Union(disk.Keys).OrderBy(p => p, StringComparer.Ordinal).ToList();
            foreach (var path in paths)
            {
                if (disk is GitFiles files && _snap.HashOf(path) is { } hash && files.IdOf(path) == hash) continue;
                var snapText = _snap.Files.ContainsKey(path) ? _snap.Render(path) : null;
                var diskText = disk.GetValueOrDefault(path);
                if (snapText == diskText) continue;
                if (diskText == null) RemoveFile(path);
                else RecordFile(path, snapText, diskText);
            }
            Name();
            _disk = disk;
            if (!Look && _order.Count > 0) FindUses(disk);
            if (needs.Count > 0 && _order.Count > 0) ReadNeeds(needs);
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
                var rootId = NewUnit(null, "file", path);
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
                idOf[u] = NewUnit(idOf[u.Parent!], u.Kind, u.Name);
                _newUnits[idOf[u]] = u;
            }
            string IdOf(ParsedUnit u) => idOf[u];
            _parsed[path] = parsed;
            _idsOf[path] = idOf;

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
            // Pair by kind+name. When a name occurs more than once on either side (partial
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
            void Dep(string? on, string reason, DependencyBasis basis = DependencyBasis.Structure)
            {
                if (on == null || on == c.Id) return;
                if (deps.FirstOrDefault(d => d.On == on) is { } there)
                {
                    // Without it, it cannot be applied: that counts more than any use of it.
                    if (there.Basis != DependencyBasis.Structure && basis == DependencyBasis.Structure) (there.Reason, there.Basis) = (reason, basis);
                    return;
                }
                deps.Add(new Dependency { On = on, Reason = reason, Basis = basis });
            }
            var touches = new List<string>();
            foreach (var op in c.Ops)
            {
                foreach (var (on, reason) in Below(op, pending => _changes[pending].Id)) Dep(on, reason);
                if (op.Kind == OpKind.FileRemove) touches.AddRange(_snap.UnitsIn(op.Path!).Select(u => u.Id));
                else if (op.Kind == OpKind.UnitRemove) touches.AddRange(_snap.SelfAndDescendants(op.Unit).Select(u => u.Id));
                else if (!op.Placement) touches.Add(op.Unit);
                if (op.Kind is OpKind.UnitAdd or OpKind.Rename) c.Defines.Add(op.Name!);
            }

            AddUses(unitId, c, (on, reason, basis) => Dep(on, reason, basis));

            // Editing a conflicted unit records a resolution for those changes.
            if (Settles(unitId) is { Count: > 0 } settled)
            {
                c.Resolves = settled;
                foreach (var other in settled) Dep(other, "resolves conflict");
            }

            c.Deps = deps;
            c.Follows = c.Ops.Where(o => o.Kind is OpKind.Edit or OpKind.UnitRemove or OpKind.Move).Select(o => _snap.Units.GetValueOrDefault(o.Unit)?.LastTouchBy).OfType<string>().Where(id => id != c.Id && deps.All(d => d.On != id || d.IsSymbolic)).Distinct().ToList();
            if (c.Follows.Count == 0) c.Follows = null;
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
