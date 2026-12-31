using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Resolve;
using VersionControl.Storage;
using VersionControl.Syntax;
using VersionControl.Text;

namespace VersionControl.Engine;

public sealed partial class Recorder
{
    /// <summary>
    /// The part that says what recorded code uses. The resolver (Resolve/) links each use to its declaration; a name
    /// it is not certain about falls back on everything called that, so a dependency is rather too many than missing.
    /// </summary>
    private sealed partial class Session
    {
        /// <summary>One thing a unit uses, with the units that declare it.</summary>
        private sealed record Used(string Name, List<Part> Parts, DependencyBasis Basis);

        /// <summary>
        /// Lines are set when only some of a unit's own text is used: an enum constant, or a type without the constants
        /// and fields written in it. Whoever added another constant is then not needed.
        /// </summary>
        private sealed record Part(string Unit, string Path, List<int>? Lines)
        {
            /// <summary>The file has to be there; what it says is another matter. For a rule of a style sheet: the sheet it came with.</summary>
            public string? There { get; init; }
        }

        private sealed record LiveUnit(string Id, string Path, string Kind, string Label, string? Parent);

        private readonly Dictionary<string, ParsedFile> _parsed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<ParsedUnit, string>> _idsOf = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Used>> _used = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(string Path, int Line)>> _imports = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _unitOfLine = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, string>> _blame = new(StringComparer.Ordinal);
        private readonly HashSet<string> _resolved = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<DeclaredNeed>> _needs = new(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, string> _disk = new Dictionary<string, string>();

        /// <summary>Set when the resolver failed and every dependency was found by name.</summary>
        public string? Warning { get; private set; }

        // ---- what the code uses ---------------------------------------------------------------------

        /// <summary>Resolves the languages of the edited files as they are now on disk.</summary>
        private void FindUses(IReadOnlyDictionary<string, string> disk)
        {
            _disk = disk;
            var edited = _parsed.Where(p => p.Value.Root.SelfAndDescendants().Any(u => _coreEdited.Contains(_idsOf[p.Key][u]))).Select(p => p.Key).ToList();
            var families = edited.Select(p => FamilyOf(p, disk)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (families.Count == 0) return;
            // Pages have links to scripts, style sheets and C#, and those to pages.
            foreach (var f in disk.Keys) if (_languages.ForPath(f) is { } l && !_families.ContainsKey(l.Name)) FamilyOf(f, disk);
            for (var before = -1; families.Count > before; )
            {
                before = families.Count;
                foreach (var (family, with) in _with) if (families.Contains(family) || with.Any(families.Contains)) { families.Add(family); families.UnionWith(with); }
            }
            var pages = families.Any(_with.ContainsKey);
            CodeMap map;
            try
            {
                var code = new GitFiles();
                foreach (var f in disk.Keys.Where(f => FamilyOf(f, disk) is { } family ? families.Contains(family) : pages && CodeMap.IsAsset(f) || families.Contains("javascript") && Project.IsSettings(f) || families.Contains("csharp") && Project.IsBuildFile(f)))
                    code.Take(f, disk);
                map = SnapshotCache.GraphOf(_store, _languages).Map("record-" + string.Join('-', families.Order(StringComparer.Ordinal)), code, code.IdOf, _languages, SnapshotCache.CodeOf(_store, _languages), edited.ToHashSet(StringComparer.Ordinal));
            }
            catch (Exception e) when (e is not (OutOfMemoryException or CgException))
            {
                Warning = $"dependencies were matched by name only: the code could not be resolved ({e.GetBaseException().Message})";
                return;
            }

            // Worked out for the few units that something here is about: it takes laying out the whole file that they are in.
            var pathOf = new Dictionary<ParsedUnit, string>();
            foreach (var f in map.Files.Where(f => !map.Skipped.Contains(f.Path)))
            {
                pathOf[f.Root] = f.Path;
                if (f.Language != null) _resolved.Add(f.Path);
            }
            string? FileOf(ParsedUnit u)
            {
                while (u.Parent != null) u = u.Parent;
                return pathOf.GetValueOrDefault(u);
            }
            var ids = new Dictionary<ParsedUnit, string?>();
            bool Has(ParsedUnit u, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? id)
            {
                if (!ids.TryGetValue(u, out id)) ids[u] = id = FileOf(u) is { } path ? u.Parent == null ? RootOf(path) : UnitAt(path, OwnLine(u)) : null;
                return id != null;
            }
            var small = map.Symbols.Where(s => !s.IsUnit).GroupBy(s => s.Unit)
                .ToDictionary(g => g.Key, g => g.SelectMany(s => Enumerable.Range(s.Line, s.EndLine - s.Line + 1)).ToHashSet());

            // The lines of a type that are none of its members' and hold no small ones.
            var plain = new Dictionary<ParsedUnit, List<int>?>();
            List<int>? PlainLines(ParsedUnit u)
            {
                if (plain.TryGetValue(u, out var lines)) return lines;
                if (!small.TryGetValue(u, out var members)) return plain[u] = null;
                var taken = new HashSet<int>(members);
                foreach (var c in u.Children) for (var l = c.StartLine; l <= c.EndLine; l++) taken.Add(l);
                return plain[u] = Enumerable.Range(u.StartLine, u.EndLine - u.StartLine + 1).Where(l => !taken.Contains(l)).ToList();
            }
            Used Of(string name, Symbol s, DependencyBasis basis)
            {
                var parts = new List<Part>();
                if (!s.IsUnit)
                {
                    if (UnitAt(s.File, s.Line) is { } home) parts.Add(new Part(home, s.File, Enumerable.Range(s.Line, s.EndLine - s.Line + 1).ToList()));
                }
                else
                    foreach (var u in s.Declarations)
                        if (Has(u, out var id))
                            parts.Add(u.Parent == null ? new Part(id, FileOf(u)!, null) { There = id } : new Part(id, FileOf(u)!, PlainLines(u)));
                if (s.Common != null && parts.Count > 0) foreach (var u in s.Common) if (Has(u, out var id)) parts.Add(new Part(id, s.File, null) { There = parts[0].Unit });
                return new Used(name, parts, basis);
            }
            List<Used>? ListFor(ParsedUnit from)
            {
                if (!Has(from, out var id) || !_coreEdited.Contains(id)) return null;
                return _used.TryGetValue(id, out var list) ? list : _used[id] = new List<Used>();
            }
            foreach (var link in map.Links.Where(l => l.Sure)) ListFor(link.From)?.Add(Of(link.To.Name, link.To, DependencyBasis.Resolved));
            // A class that a part of a page has: the only style sheet with it.
            foreach (var link in map.Links.Where(l => !l.Sure && l.Says != null)) ListFor(link.From)?.Add(Of(link.To.Name, link.To, DependencyBasis.Name));
            foreach (var loose in map.Loose)
            {
                if (ListFor(loose.From) is not { } list) continue;
                list.AddRange(loose.Candidates.Select(s => Of(loose.Name, s, DependencyBasis.Name)));
            }
            // Only within this recording: a class recorded with its Dispose is not whole without it.
            foreach (var (from, to) in map.Required)
                if (Has(to.Unit, out var id) && Pending(id) != null) ListFor(from)?.Add(new Used(to.Name, new List<Part> { new(id, to.File, null) }, DependencyBasis.Resolved));
            foreach (var f in map.Files.Where(f => edited.Contains(f.Path)))
            foreach (var u in f.Root.SelfAndDescendants())
                if (Has(u, out var id) && _coreEdited.Contains(id))
                {
                    // using Shop.Billing; is an error where nothing declares that namespace.
                    foreach (var (ns, file, home) in map.OpenedNamespaces(f.Path, u))
                        if (Has(home, out var there))
                            ListFor(u)?.Add(new Used(ns, new List<Part> { new(there, file, new List<int> { OwnLine(home) }) }, DependencyBasis.Resolved));
                    foreach (var line in map.ImportLines(f.Path, u))
                    {
                        if (!_imports.TryGetValue(id, out var list)) _imports[id] = list = new List<(string, int)>();
                        list.Add((f.Path, line));
                    }
                }
        }

        private readonly Dictionary<string, string?> _families = new(StringComparer.Ordinal);

        /// <summary>The families a family of the project has links to.</summary>
        private readonly Dictionary<string, IReadOnlySet<string>> _with = new(StringComparer.Ordinal);

        /// <summary>The group of languages whose code sees each other's names, or null when it cannot be resolved.</summary>
        private string? FamilyOf(string path, IReadOnlyDictionary<string, string> disk)
        {
            if ((_languages.NeedsText(path) ? _languages.ForText(path, disk[path]) : _languages.ForPath(path)) is not { } language) return null;
            if (_families.TryGetValue(language.Name, out var known)) return known;
            var (family, with) = language.Kin;
            if (family != null && with.Count > 0) _with[family] = with;
            return _families[language.Name] = family;
        }

        /// <summary>A line of the unit that belongs to none of its members.</summary>
        private static int OwnLine(ParsedUnit u)
        {
            for (var line = u.StartLine; line <= u.EndLine; line++)
                if (!u.Children.Any(c => c.StartLine <= line && line <= c.EndLine)) return line;
            return u.StartLine;
        }

        private string? RootOf(string path) => _idsOf.TryGetValue(path, out var units) && _parsed.TryGetValue(path, out var parsed) ? units[parsed.Root] : _snap.Files.GetValueOrDefault(path);

        /// <summary>The unit that holds a line of a file as it is on disk.</summary>
        private string? UnitAt(string path, int line)
        {
            if (!_unitOfLine.TryGetValue(path, out var units))
            {
                if (_parsed.TryGetValue(path, out var parsed))
                {
                    units = new string[Math.Max(parsed.Lines.Count, parsed.Root.EndLine + 1)];
                    void Mark(ParsedUnit u)
                    {
                        for (var l = Math.Max(0, u.StartLine); l <= u.EndLine && l < units.Length; l++) units[l] = _idsOf[path][u];
                        foreach (var c in u.Children) Mark(c);
                    }
                    Mark(parsed.Root);
                }
                else
                {
                    var map = new List<(string Unit, int Line)>();
                    if (_snap.Files.ContainsKey(path)) _snap.Render(path, map);
                    units = map.Select(m => m.Unit).ToArray();
                }
                _unitOfLine[path] = units;
            }
            return line >= 0 && line < units.Length ? units[line] : _snap.Files.GetValueOrDefault(path);
        }

        // ---- who made it as it is -------------------------------------------------------------------

        /// <summary>The recording at hand gives the unit new text or a new name.</summary>
        private Change? Pending(string unit)
            => _changes.TryGetValue(unit, out var c) && (_coreEdited.Contains(unit) || c.Ops.Any(o => o.Kind is OpKind.Rename or OpKind.UnitAdd or OpKind.FileAdd)) ? c : null;

        /// <summary>
        /// The changes that make a unit what the new code was written against: the one that named it and the latest
        /// edit. Code that calls Render(text, style) needs the change that added style, not only the first Render.
        /// </summary>
        private IEnumerable<string> MakersOf(string unit, bool latest = true)
        {
            if (Pending(unit) is { } pending) return new[] { pending.Id };
            if (!_snap.Units.TryGetValue(unit, out var state)) return Array.Empty<string>();
            return new[] { state.NameIntroducedBy, latest ? state.LastEditBy : null }.Where(c => !string.IsNullOrEmpty(c)).Select(c => c!).Distinct();
        }

        /// <summary>The change that added a unit, in this recording or before.</summary>
        private Change? CreatorOf(string unit)
            => _changes.TryGetValue(unit, out var c) && c.Ops.Any(o => o.Unit == unit && o.Kind is OpKind.UnitAdd or OpKind.FileAdd) ? c
                : _snap.Units.TryGetValue(unit, out var s) && _store.HasChange(s.CreatedBy) ? _store.GetChange(s.CreatedBy) : null;

        /// <summary>The changes that last wrote some lines of a unit's own text.</summary>
        private IEnumerable<string> WritersOf(string unit, string path, IEnumerable<int> lines)
        {
            var text = LinesOf(path);
            var blame = Blame(unit);
            var found = new List<string>();
            foreach (var line in lines)
            {
                if (line < 0 || line >= text.Count || text[line].Trim().Length == 0) continue;
                if (blame.TryGetValue(text[line].Trim(), out var by)) found.Add(by);
                else if (Pending(unit) is { } pending) found.Add(pending.Id);
            }
            return found.Distinct();
        }

        private readonly Dictionary<string, List<string>> _linesOf = new(StringComparer.Ordinal);

        private List<string> LinesOf(string path)
            => _linesOf.TryGetValue(path, out var lines) ? lines : _linesOf[path] = _disk.TryGetValue(path, out var text) ? Lines.Split(text) : new List<string>();

        /// <summary>For each line of a unit's recorded text, the last change that wrote it.</summary>
        private Dictionary<string, string> Blame(string unit)
        {
            if (_blame.TryGetValue(unit, out var known)) return known;
            var blame = new Dictionary<string, string>(StringComparer.Ordinal);
            _blame[unit] = blame;
            if (!_snap.Units.TryGetValue(unit, out var state)) return blame;
            foreach (var id in _snap.Editors.GetValueOrDefault(unit) ?? new List<string>())
            foreach (var op in _store.GetChange(id).Ops)
            {
                if (op.Kind != OpKind.Edit || op.Placement || op.After == null || _snap.Resolve(op.Unit) != unit) continue;
                var before = Lines.Split(op.Before != null ? _store.Objects.Get(op.Before) : "").Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
                foreach (var line in Lines.Split(_store.Objects.Get(op.After)))
                    if (!before.Contains(line.Trim())) blame[line.Trim()] = id;
            }
            var now = Lines.Split(state.Text).Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
            foreach (var gone in blame.Keys.Where(l => !now.Contains(l)).ToList()) blame.Remove(gone);
            return blame;
        }

        // ---- into dependencies ----------------------------------------------------------------------

        private void AddUses(string unitId, Change c, Action<string, string, DependencyBasis> dep)
        {
            var units = new List<string>();
            var names = new SortedSet<string>(StringComparer.Ordinal);
            if (_coreEdited.Contains(unitId) && _used.TryGetValue(unitId, out var used))
                foreach (var group in used.GroupBy(u => (u.Name, u.Basis)).OrderBy(g => g.Key.Basis).ThenBy(g => g.Key.Name, StringComparer.Ordinal))
                {
                    var parts = group.SelectMany(u => u.Parts).Where(p => p.Unit != unitId).ToList();
                    if (parts.Count == 0) continue;
                    var sure = group.Key.Basis == DependencyBasis.Resolved;
                    // One thing left that a name can be: as good as known, down to its latest edit.
                    var latest = sure || parts.Select(p => p.Unit).Distinct().Count() == 1;
                    var reason = $"uses '{group.Key.Name}'" + (sure ? "" : " (by name)");
                    foreach (var part in parts)
                    {
                        if (part.There != null)
                        {
                            // Rules like body { … } that came with the style sheet; later ones are not needed for it to be there.
                            if (CreatorOf(part.Unit) is not { } made || part.There != part.Unit && CreatorOf(part.There)?.Group != made.Group) continue;
                            names.Add(group.Key.Name);
                            units.Add(part.Unit);
                            dep(made.Id, reason, group.Key.Basis);
                            continue;
                        }
                        var writers = part.Lines != null && latest ? WritersOf(part.Unit, part.Path, part.Lines).ToList() : new List<string>();
                        if (writers.Count == 0) writers = MakersOf(part.Unit, latest).ToList();
                        else if (_snap.Units.TryGetValue(part.Unit, out var s) && s.NameIntroducedBy.Length > 0 && Pending(part.Unit) == null) writers.Add(s.NameIntroducedBy);
                        if (writers.Count == 0) continue;
                        names.Add(group.Key.Name);
                        units.Add(part.Unit);
                        foreach (var id in writers.Distinct()) dep(id, reason, group.Key.Basis);
                    }
                }

            // using System.Text; above it, unless the line is as old as the file, which it needs anyway.
            if (_imports.TryGetValue(unitId, out var imports))
                foreach (var (path, line) in imports)
                {
                    if (UnitAt(path, line) is not { } home || home == unitId) continue;
                    foreach (var id in WritersOf(home, path, new[] { line }))
                        if (!(_snap.Units.TryGetValue(home, out var s) && s.CreatedBy == id))
                            dep(id, $"uses '{LinesOf(path)[line].Trim()}'", DependencyBasis.Resolved);
                }

            // Files the resolver cannot read, or all of them when it failed.
            if (_coreEdited.Contains(unitId) && _refs.TryGetValue(unitId, out var words) && !(PathOf(unitId) is { } file && _resolved.Contains(file)))
            {
                var index = NameIndex();
                var ownName = CurrentName(unitId);
                foreach (var name in words.Where(n => n != ownName).OrderBy(n => n, StringComparer.Ordinal))
                {
                    if (!index.TryGetValue(name, out var holders)) continue;
                    var others = holders.Where(h => h != unitId).ToList();
                    var makers = others.SelectMany(h => MakersOf(h, others.Count == 1)).Distinct().ToList();
                    if (makers.Count == 0) continue;
                    names.Add(name);
                    units.AddRange(others);
                    foreach (var id in makers) dep(id, $"uses '{name}' (by name)", DependencyBasis.Name);
                }
            }

            if (_needs.TryGetValue(unitId, out var needs))
            {
                c.Declared = needs;
                foreach (var need in needs)
                {
                    // It needs the thing as it is now, with everything inside it.
                    var inside = Live().Where(u => IsIn(u, need.Unit)).Select(u => u.Id).ToList();
                    foreach (var id in inside.SelectMany(u => MakersOf(u)).Distinct()) dep(id, $"declared: {need.Name}" + (need.Reason.Length > 0 ? $", {need.Reason}" : ""), DependencyBasis.Declared);
                    units.AddRange(inside);
                }
            }
            c.References = names.ToList();
            c.Uses = units.Distinct().ToList();
        }

        private string? PathOf(string unit)
            => _snap.Units.TryGetValue(unit, out var s) ? s.Path : _idsOf.FirstOrDefault(f => f.Value.ContainsValue(unit)).Key;

        // ---- declared by the author -------------------------------------------------------------------

        private List<LiveUnit>? _live;

        /// <summary>Every unit as it will be after this recording.</summary>
        private List<LiveUnit> Live()
        {
            if (_live != null) return _live;
            _live = new List<LiveUnit>();
            void Parsed(string path, ParsedUnit u, string label, string? parent)
            {
                var id = _idsOf[path][u];
                var name = parent == null ? "" : label.Length > 0 ? label + "." + u.Name : u.Name;
                _live.Add(new LiveUnit(id, path, parent == null ? "file" : u.Kind, name, parent));
                foreach (var c in u.Children) Parsed(path, c, name, id);
            }
            void Stored(string path, UnitState u, string label, string? parent)
            {
                var name = parent == null ? "" : label.Length > 0 ? label + "." + u.Name : u.Name;
                _live.Add(new LiveUnit(u.Id, path, u.Kind, name, parent));
                foreach (var c in _snap.Children(u.Id)) Stored(path, c, name, u.Id);
            }
            foreach (var path in _disk.Keys)
                if (_parsed.TryGetValue(path, out var p)) Parsed(path, p.Root, "", null);
                else if (_snap.Files.TryGetValue(path, out var root) && _snap.Units.TryGetValue(root, out var state)) Stored(path, state, "", null);
            return _live;
        }

        private bool IsIn(LiveUnit u, string container)
        {
            var parents = _parents ??= Live().ToDictionary(x => x.Id, x => x.Parent);
            for (string? id = u.Id; id != null; id = parents.GetValueOrDefault(id)) if (id == container) return true;
            return false;
        }

        private Dictionary<string, string?>? _parents;

        /// <summary>"Checkout.Pay -> db/orders.sql: reads the table"; without "->" it goes for everything edited.</summary>
        private void ReadNeeds(IReadOnlyList<string> needs)
        {
            foreach (var need in needs)
            {
                var colon = need.IndexOf(": ", StringComparison.Ordinal);
                var what = (colon < 0 ? need : need[..colon]).Trim();
                var reason = colon < 0 ? "" : need[(colon + 2)..].Trim();
                var arrow = what.IndexOf("->", StringComparison.Ordinal);
                var from = arrow < 0 ? null : what[..arrow].Trim();
                var name = arrow < 0 ? what : what[(arrow + 2)..].Trim();
                if (name.Length == 0 || from is { Length: 0 }) throw new CgException($"--needs \"{need}\": write what it needs, e.g. \"Checkout.Pay -> orders.sql: reads the table\"");
                var target = Find(name);
                var users = from != null
                    ? Live().Where(u => IsIn(u, Find(from).Id) && _coreEdited.Contains(u.Id)).ToList()
                    : Live().Where(u => _coreEdited.Contains(u.Id) && !IsIn(u, target.Id)).ToList();
                if (users.Count == 0)
                    throw new CgException(from != null ? $"--needs: '{from}' is not edited in this recording" : $"--needs: nothing but '{name}' itself is edited in this recording");
                foreach (var u in users)
                {
                    if (!_needs.TryGetValue(u.Id, out var list)) _needs[u.Id] = list = new List<DeclaredNeed>();
                    if (list.All(n => n.Unit != target.Id))
                        list.Add(new DeclaredNeed { Unit = target.Id, Name = target.Kind == "file" ? target.Path : $"{target.Kind} {target.Label}", Reason = reason });
                }
            }
        }

        private LiveUnit Find(string name)
        {
            var path = name.Replace('\\', '/');
            var files = Live().Where(u => u.Kind == "file" && (u.Path == path || u.Path.EndsWith("/" + path, StringComparison.Ordinal))).ToList();
            if (files.FirstOrDefault(f => f.Path == path) is { } exact) return exact;
            var wanted = name.Replace("::", ".", StringComparison.Ordinal);
            List<LiveUnit> Named(StringComparison how) => Live().Where(u => u.Kind != "file" && (u.Label.Replace("::", ".", StringComparison.Ordinal) is var l && (l.Equals(wanted, how) || l.EndsWith("." + wanted, how)))).ToList();
            var found = files.Count > 0 ? files : Named(StringComparison.Ordinal);
            if (found.Count == 0) found = Named(StringComparison.OrdinalIgnoreCase);
            // A class and its constructor: the class.
            found = found.Where(u => !found.Any(o => o != u && IsIn(u, o.Id))).ToList();
            if (found.Count == 0) throw new CgException($"--needs: nothing is called '{name}' (use a name such as Order.Refund, or a file)");
            if (found.Count > 1)
                throw new CgException($"--needs: '{name}' could be " + string.Join(", ", found.Take(6).Select(u => u.Kind == "file" ? u.Path : $"{u.Kind} {u.Label} ({u.Path})")) + "; write more of its name");
            return found[0];
        }
    }
}
