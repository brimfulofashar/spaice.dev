using VersionControl.Model;
using VersionControl.Resolve;
using VersionControl.Storage;
using VersionControl.Text;

namespace VersionControl.Engine;

/// <summary>
/// Compares the links of each feature by itself with those of the combined code. Only what was certain in a feature
/// counts, and only what is wrong in the combined code and in none of the features: a mistake a feature has by
/// itself, or one the resolver makes everywhere, is not a break between them.
/// </summary>
internal sealed class BreakFinder
{
    private readonly RepoStore _store;
    private readonly CodeView _all;
    private readonly List<CodeView> _views;
    private readonly List<FeatureBreak> _found = new();
    private readonly Dictionary<(string, string), int> _told = new();
    private readonly Dictionary<(string Unit, string Text), (string Path, int Line)> _places = new();
    private readonly Dictionary<string, Symbol> _byKey = new(StringComparer.Ordinal);
    private readonly HashSet<string> _labels = new(StringComparer.Ordinal);

    public BreakFinder(RepoStore store, CodeView all, List<CodeView> views)
    {
        _store = store;
        _all = all;
        _views = views;
        foreach (var (path, lines) in all.Snap.Files.Keys.Order(StringComparer.Ordinal).Select(p => (p, all.LinesOf(p))))
            for (var i = 0; i < lines.Count; i++) _places.TryAdd((lines[i].Unit, all.TextAt(path, i)), (path, i));
        foreach (var s in all.Map.Symbols)
        {
            _labels.Add(s.Kind == "file" ? s.File : s.Label);
            foreach (var key in KeysOf(all, s)) _byKey.TryAdd(key, s);
        }
        foreach (var c in all.Snap.Conflicts) { _unsettled.Add(all.Snap.Resolve(c.Unit)); _marked.Add(c.Path); }
    }

    /// <summary>Files with conflict marks: what stands in what is not certain there.</summary>
    private readonly HashSet<string> _marked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unsettled = new(StringComparer.Ordinal);

    /// <summary>It or what it stands in is in conflict: what it will be is not known yet.</summary>
    private bool Unsettled(CodeView v, string unit)
    {
        if (_unsettled.Count == 0) return false;
        for (string? id = unit; id != null; id = v.Snap.Units.GetValueOrDefault(id)?.Parent) if (_unsettled.Contains(_all.Snap.Resolve(id))) return true;
        return false;
    }

    public List<FeatureBreak> Find()
    {
        CallsThatDoNotFit();
        FunctionsHandedOver();
        UsesOfWhatIsGone();
        PromisesNotKept();
        ComponentsThatAskForMore();
        return _found.OrderBy(b => b.At, StringComparer.Ordinal).ToList();
    }

    // ---- what is what in several versions of the code ------------------------------------------------------------

    private string? UnitOf(CodeView v, string path, int line) => v.UnitAt(path, line) is { } u ? _all.Snap.Resolve(u) : null;

    /// <summary>The unit that declares a symbol; for one inside a unit (an enum constant), with its name.</summary>
    private string? KeyOf(CodeView v, Symbol s)
        => v.UnitOf(s) is not { } own || _all.Snap.Resolve(own) is not { } u ? null : s.IsUnit && !IsInside(v, s, own) ? u : u + "#" + (s.Owner is { IsUnit: true } o && o.Unit == s.Unit ? s.Name : s.Label);

    /// <summary>A file recorded by an earlier version can be one piece where more is seen in it now: then its parts aren't the file.</summary>
    private static bool IsInside(CodeView v, Symbol s, string unit) => s.Unit.Parent != null && v.Snap.Units.GetValueOrDefault(unit) is { Kind: "file" };

    private IEnumerable<string> KeysOf(CodeView v, Symbol s)
    {
        if (KeyOf(v, s) is { } key) yield return key;
        // The other parts of a partial class.
        if (s.IsUnit) foreach (var d in s.Declarations.Where(d => d != s.Unit)) if (v.FileOf(d) is { } file && (d.Parent == null ? v.Snap.Files.GetValueOrDefault(file) : v.UnitAt(file, d.StartLine)) is { } u) yield return _all.Snap.Resolve(u);
    }

    private string KeyOf(CodeView v, IEnumerable<Symbol> to) => string.Join("|", to.Select(s => KeyOf(v, s) ?? "?").Distinct().OrderBy(k => k, StringComparer.Ordinal));

    private static string UnitIn(string key) => key.Split('|')[0].Split('#')[0];

    // ---- calls whose arguments no longer fit -----------------------------------------------------------------------

    private void CallsThatDoNotFit()
    {
        var alike = _views.SelectMany(v => v.Map.Misfits.Select(m => (KeyOf(v, m.To), m.Shape.Said))).ToHashSet();
        foreach (var m in _all.Map.Misfits)
        {
            var to = KeyOf(_all, m.To);
            // Another overload may be inside the conflict.
            if (m.To.Any(s => _marked.Contains(s.File))) continue;
            // Where arguments can be left out (JavaScript), a feature that changed it and calls it like this means it that way.
            if (m.To[0].MayLeaveOut && alike.Contains((to, m.Shape.Said)) || UnitOf(_all, m.FromFile, m.Line) is not { } from) continue;
            var text = _all.TextAt(m.FromFile, m.Line);
            var users = _views.Where(v => Has(v, from, text)).ToList();
            if (users.Count == 0) continue;
            // A feature that has both the call and the declaration like this lives with it.
            var now = m.To.Select(s => (Key: KeyOf(_all, s), s.Signature)).ToList();
            var typed = m.To.Any(m.Shape.FitsCount);
            if (!typed && users.Any(v => now.All(n => n.Key != null && SignaturesOf(v).Contains((n.Key, n.Signature))))) continue;
            if (typed)
            {
                // Told only when it is seen to change: the types were known where it was written, and one of them is another now.
                if (m.Shape.FirstMismatch(m.To) is not { } wrong) continue;
                var before = users.Select(v => CallsOf(v).GetValueOrDefault((from, text, m.To[0].Name))?.FirstOrDefault(c => Changed(c, m, wrong.At, wrong.Wants, wrong.Given))).ToList();
                if (before.Contains(null)) continue;
                var asked = before.All(c => c!.Shape.TypeAt(wrong.At) == wrong.Given) && !before.Any(c => c!.To.Any(s => c.Shape.AskedAt(s, wrong.At) == wrong.Wants));
                if (asked) Tell(from, to, m.FromFile, m.Line, $"passes {wrong.Given} for {wrong.What}, which takes {wrong.Wants} now", m.To[0].Name, users);
                else Tell(from, to, m.FromFile, m.Line, before.All(c => c!.Shape.TypeAt(wrong.At) == wrong.Given)
                    ? $"passes {wrong.Given} for {wrong.What}, which takes {wrong.Wants}: {wrong.Given} no longer is one"
                    : $"passes {wrong.Given} now for {wrong.What}, which takes {wrong.Wants}", m.To[0].Name, users, SourceOf(m, from, to, wrong.Of, users));
                continue;
            }
            Tell(from, to, m.FromFile, m.Line,
                $"calls {m.To[0].Label} with {m.Shape}, but it is {(m.To.Count > 1 ? "one of " : "")}{string.Join(", ", m.To.Select(s => s.Signature).Distinct().Take(3))} now", m.To[0].Name, users);
        }
    }

    private readonly Dictionary<CodeView, Dictionary<(string From, string Text, string Name), List<Call>>> _calls = new();

    private Dictionary<(string From, string Text, string Name), List<Call>> CallsOf(CodeView v)
    {
        if (_calls.TryGetValue(v, out var known)) return known;
        _calls[v] = known = new();
        foreach (var c in v.Map.Calls)
        {
            if (UnitOf(v, c.FromFile, c.Line) is not { } from) continue;
            var key = (from, v.TextAt(c.FromFile, c.Line), c.To[0].Name);
            if (known.TryGetValue(key, out var list)) list.Add(c); else known[key] = new List<Call> { c };
        }
        return known;
    }

    /// <summary>The argument that does not fit now was known before, and did fit: it or the parameter had another type, or one was the other's base.</summary>
    private static bool Changed(Call before, Call now, int at, string wants, string given)
        => before.To.Any(before.Shape.Fits) && before.Shape.TypeAt(at) is { } was
           && (was != given || !before.To.Any(s => before.Shape.AskedAt(s, at) == wants) || before.To.Any(s => before.Shape.TakenAt(s, at) == true));

    /// <summary>The change that gave the argument the type it has now: of something else used on the line, or of the type itself.</summary>
    private Change? SourceOf(Call call, string from, string to, Symbol? given, List<CodeView> users)
        => _all.Map.Uses.Where(u => u.Line == call.Line && u.FromFile == call.FromFile).Select(u => u.To).Append(given).OfType<Symbol>()
            .Select(s => (Key: KeyOf(_all, s), s.Name)).Where(s => s.Key != null && s.Key != to && UnitIn(s.Key) != from).Distinct()
            .Select(s => ChangeOf(UnitIn(s.Key!), s.Name, users)).FirstOrDefault(c => c != null);

    /// <summary>list.Select(store.Get) works for a Get with one parameter only.</summary>
    private void FunctionsHandedOver()
    {
        foreach (var p in _all.Map.Passed)
        {
            if (KeyOf(_all, p.To) is not { } to || UnitOf(_all, p.FromFile, p.Line) is not { } from) continue;
            var text = _all.TextAt(p.FromFile, p.Line);
            var users = _views.Where(v => Has(v, from, text) && SymbolsOf(v).ContainsKey(to)).ToList();
            var now = p.To.Takes;
            if (users.Count == 0 || users.Any(v => SymbolsOf(v)[to].Takes == now)) continue;
            Tell(from, to, p.FromFile, p.Line, $"hands over {p.To.Label} as a function, but it is {p.To.Signature} now", p.To.Name, users);
        }
    }

    // ---- uses of what is no longer there --------------------------------------------------------------------------

    private void UsesOfWhatIsGone()
    {
        var still = _all.Map.Uses.Select(u => (UnitOf(_all, u.FromFile, u.Line), KeyOf(_all, u.To))).ToHashSet();
        var named = _all.Map.Uses.Where(u => u.Sure).Select(u => (UnitOf(_all, u.FromFile, u.Line), _all.TextAt(u.FromFile, u.Line), u.To.Name)).ToHashSet();
        var absent = _all.Map.Absent.Select(a => (UnitOf(_all, a.FromFile, a.Line), a.Name)).ToHashSet();
        foreach (var v in _views) absent.ExceptWith(v.Map.Absent.Select(a => (UnitOf(v, a.FromFile, a.Line), a.Name)));
        // What can have many answers, a class or an id, is gone when none is left.
        var says = _all.Map.Uses.Where(u => u.Says != null).Select(u => (UnitOf(_all, u.FromFile, u.Line), u.Says)).ToHashSet();
        var answers = new Dictionary<(string, string), string>();
        var gone = new List<(bool Named, string From, string To, string Path, int Line, string Problem, string Name, List<CodeView> Users)>();
        foreach (var v in _views)
        foreach (var u in v.Map.Uses)
        {
            if (!u.Sure || UnitOf(v, u.FromFile, u.Line) is not { } from || KeyOf(v, u.To) is not { } to || still.Contains((from, to)) || UnitIn(to) == from) continue;
            var text = v.TextAt(u.FromFile, u.Line);
            if (text.Length == 0 || !_all.HasLine(from, text) || named.Contains((from, text, u.To.Name))) continue;
            // An interface that no longer asks for a method: the method may stay, unless it says that it overrides one.
            if (u.Why == "overrides or implements it" && !text.Contains("override", StringComparison.Ordinal)) continue;
            if (_marked.Contains(u.To.File)) continue;
            string problem;
            if (u.Says != null)
            {
                // Without the style sheet or page itself, what named it is what no longer works.
                if (says.Contains((from, u.Says)) || !_all.Snap.Files.ContainsKey(u.To.File) || _marked.Contains(u.FromFile) || !_places.TryGetValue((from, text), out var place)) continue;
                // A feature by itself has the line and nothing for it: it is meant that way.
                if (_views.Any(x => Has(x, from, text) && !SaysOf(x).Contains((from, u.Says)))) continue;
                // One of the rules it had stands for all of them.
                if (_all.Snap.Units.ContainsKey(UnitIn(to)) && v.Map.Uses.Any(o => o.Says == u.Says && o.Line == u.Line && o.FromFile == u.FromFile && KeyOf(v, o.To) is { } other && !_all.Snap.Units.ContainsKey(UnitIn(other)))) continue;
                to = answers.TryGetValue((from, u.Says), out var one) ? one : answers[(from, u.Says)] = to;
                gone.Add((true, from, to, place.Path, place.Line, u.To.Kind switch
                {
                    "element" => $"looks for {u.Says}, which no page that loads it has any more",
                    "rule" or "file" => $"has {u.Says}, which no style sheet names any more",
                    _ => $"uses {u.Says}, which is no longer there",
                }, u.Says[(u.Says.LastIndexOf(' ') + 1)..], _views.Where(x => Has(x, from, text) && x.Snap.Units.ContainsKey(UnitIn(to))).ToList()));
                continue;
            }
            var used = u.To;
            // import useCart from './cart': whatever the file's main export is called now, this names it.
            if (used.Owner == null && v.Map.StillImported(_all.Map, u.FromFile, used)) continue;
            // assert(x), and the class has a base type from a library: that may have an assert of its own.
            if (used.Owner != null && u.Why == "member of its own type" && Unqualified(text, used.Name) && HasOutsideBase(from)) continue;
            // The type is gone, not only the member.
            while (used.Owner is { } type && KeyOf(v, type) is { } home && !_byKey.ContainsKey(home) && !_labels.Contains(type.Label)) (used, to) = (type, home);
            if (!_byKey.TryGetValue(to, out var now))
            {
                if (_labels.Contains(used.Kind == "file" ? used.File : used.Label) || _all.Snap.Units.ContainsKey(to)) continue;
                if (used.Kind is "prop" or "event" && _all.Map.Symbols.Any(s => s.Open && s.Kind == "component" && s.File == used.File)) continue;
                problem = $"uses {used.Label}, which is no longer there";
            }
            else if (now.Kind != "file" && now.Name != used.Name)
            {
                if (_labels.Contains(used.Label) || !text.Contains(used.Name, StringComparison.Ordinal)) continue;
                problem = $"uses {used.Label}, which is called {now.Name} now";
            }
            else if (_marked.Contains(now.File) || _marked.Contains(u.FromFile)) continue;
            else if (!used.IsUnit && !now.IsUnit && now.File == used.File && used.Code.Rules.Family == "javascript") continue; // a prop is declared in another way
            else if (now.Label != used.Label && now.Owner?.Name != used.Owner?.Name) problem = $"uses {used.Label}, which is {now.Label} now";
            else if (now.File != used.File) problem = $"uses {used.Label} from {used.File}, which is in {now.File} now";
            else if (absent.Contains((from, used.Name))) problem = $"uses {used.Label}, but what it gets there is no longer {A(used.Owner?.Name ?? used.Kind)}";
            else continue;
            if (!_places.TryGetValue((from, text), out var at) || LivesWith(from, text, to, now)) continue;
            gone.Add((text.Contains(used.Name, StringComparison.Ordinal), from, to, at.Path, at.Line, problem, used.Name, _views.Where(x => Has(x, from, text) && x.Snap.Units.ContainsKey(UnitIn(to))).ToList()));
        }
        // Once for each unit, at the line that says the name.
        foreach (var g in gone.OrderByDescending(g => g.Named).ThenBy(g => g.Path, StringComparer.Ordinal).ThenBy(g => g.Line))
            Tell(g.From, g.To, g.Path, g.Line, g.Problem, g.Name, g.Users);
    }

    /// <summary>A feature by itself has this line and the thing as it is now: it removed its own copy of what a library has, say.</summary>
    private bool LivesWith(string from, string text, string to, Symbol? now)
        => _views.Any(v => Has(v, from, text) && (SymbolsOf(v).TryGetValue(to, out var there)
            ? now != null && there.Name == now.Name && there.Label == now.Label && there.File == now.File && there.Signature == now.Signature && !_views.Any(o => o != v && SymbolsOf(o).TryGetValue(to, out var other) && other.Label == now.Label && other.File == now.File)
            : now == null));

    private readonly Dictionary<CodeView, HashSet<(string?, string?)>> _says = new();

    private HashSet<(string? From, string? Says)> SaysOf(CodeView v)
        => _says.TryGetValue(v, out var known) ? known : _says[v] = v.Map.Uses.Where(u => u.Says != null).Select(u => (UnitOf(v, u.FromFile, u.Line), u.Says)).ToHashSet();

    private readonly Dictionary<CodeView, Dictionary<string, Symbol>> _symbols = new();

    private Dictionary<string, Symbol> SymbolsOf(CodeView v)
    {
        if (_symbols.TryGetValue(v, out var known)) return known;
        _symbols[v] = known = new Dictionary<string, Symbol>(StringComparer.Ordinal);
        foreach (var s in v.Map.Symbols) foreach (var key in KeysOf(v, s)) known.TryAdd(key, s);
        return known;
    }

    private readonly Dictionary<CodeView, HashSet<(string, string)>> _signatures = new();

    /// <summary>Several things in one unit can share a key; what they are called with tells them apart.</summary>
    private HashSet<(string Key, string Signature)> SignaturesOf(CodeView v)
        => _signatures.TryGetValue(v, out var known) ? known : _signatures[v] = v.Map.Symbols.Select(s => (KeyOf(v, s) ?? "?", s.Signature)).ToHashSet();

    private static bool Unqualified(string text, string name)
    {
        for (var i = text.IndexOf(name, StringComparison.Ordinal); i >= 0; i = text.IndexOf(name, i + 1, StringComparison.Ordinal))
            if ((i == 0 || !(char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '_' or '.' or '>' or ':' or '$')) && (i + name.Length == text.Length || !(char.IsLetterOrDigit(text[i + name.Length]) || text[i + name.Length] == '_'))) return true;
        return false;
    }

    private bool HasOutsideBase(string unit)
    {
        bool Outside(Symbol s, int depth) => s.OutsideBase || depth < 12 && s.Bases.SelectMany(b => b.Of).Any(b => b != s && Outside(b, depth + 1));
        for (string? id = unit; id != null; id = _all.Snap.Units.GetValueOrDefault(id)?.Parent)
            if (_byKey.TryGetValue(id, out var s) && s.Role == Role.Type && Outside(s, 0)) return true;
        return false;
    }

    private static string A(string word) => (word.Length > 0 && "AEIOUaeiou".Contains(word[0]) ? "an " : "a ") + word;

    // ---- interfaces that ask for more ------------------------------------------------------------------------------

    private void PromisesNotKept()
    {
        if (_all.Map.Unfulfilled.Count == 0) return;
        var before = _views.SelectMany(v => v.Map.Unfulfilled.Select(x => (KeyOf(v, x.Type), KeyOf(v, x.Needs)))).ToHashSet();
        foreach (var x in _all.Map.Unfulfilled)
        {
            if (KeyOf(_all, x.Type) is not { } type || KeyOf(_all, x.Needs) is not { } needs || before.Contains((type, needs))) continue;
            var users = _views.Where(v => v.Snap.Units.ContainsKey(type)).ToList();
            if (users.Count == 0) continue;
            Tell(type, needs, x.Type.File, x.Type.Line,
                x.Has?.Signature == x.Needs.Signature ? $"must have {x.Needs.Asks} for {x.Needs.Owner!.Name}, and has {x.Has.Asks}"
                    : $"must have {x.Needs.Signature} for {x.Needs.Owner!.Name}" + (x.Has == null ? "" : $", and has {x.Has.Signature}"), x.Needs.Name, users);
        }
    }

    // ---- components that ask for more ------------------------------------------------------------------------------

    /// <summary>A component has a prop now that must be given, and it is used without.</summary>
    private void ComponentsThatAskForMore()
    {
        if (_all.Map.Lacks.Count == 0) return;
        var before = _views.SelectMany(v => v.Map.Lacks.Select(x => (UnitOf(v, x.FromFile, x.Line), KeyOf(v, x.Prop)))).ToHashSet();
        foreach (var x in _all.Map.Lacks)
        {
            if (KeyOf(_all, x.Prop) is not { } prop || UnitOf(_all, x.FromFile, x.Line) is not { } from || UnitIn(prop) == from || before.Contains((from, prop)) || _marked.Contains(x.FromFile) || _marked.Contains(x.Prop.File)) continue;
            var text = _all.TextAt(x.FromFile, x.Line);
            var users = _views.Where(v => Has(v, from, text)).ToList();
            if (users.Count == 0) continue;
            Tell(from, prop, x.FromFile, x.Line, $"does not give {x.To.Name} its {x.Prop.Name}, which it asks for now", x.Prop.Name, users);
        }
    }

    // ---- telling ----------------------------------------------------------------------------------------------------

    /// <summary>The view has the unit, with this line in it.</summary>
    private bool Has(CodeView v, string unit, string text)
        => v.HasLine(unit, text) || _all.Snap.Links.Any(l => l.Value == unit && v.HasLine(l.Key, text));

    private void Tell(string from, string to, string path, int line, string problem, string name, List<CodeView> users, Change? cause = null)
    {
        if (_unsettled.Count > 0 && new[] { from, UnitIn(to) }.Any(u => _views.Append(_all).Any(v => Unsettled(v, u)))) return;
        if (_told.TryGetValue((from, to + "\n" + problem), out var told))
        {
            // The same on another line of it: Banner.cs:12, 15.
            var at = _found[told].At;
            var gap = at.IndexOf(' ', at.LastIndexOf(':'));
            while (gap > 0 && at[gap - 1] == ',') gap = at.IndexOf(' ', gap + 1);
            var first = gap < 0 ? at : at[..gap];
            if (!first[(first.LastIndexOf(':') + 1)..].Split(", ").Contains($"{line + 1}")) _found[told] = _found[told] with { At = $"{first}, {line + 1}{(gap < 0 ? "" : at[gap..])}" };
            return;
        }
        _told[(from, to + "\n" + problem)] = _found.Count;
        var by = cause ?? ChangeOf(UnitIn(to), name, users);
        var state = _all.Snap.Units.GetValueOrDefault(from);
        var writer = state?.LastEditBy ?? state?.CreatedBy;
        var user = writer is { Length: > 0 } && _store.HasChange(writer) ? _store.GetChange(writer).Origin : null;
        // Written by both: say whose feature by itself still has it.
        if (user == by?.Origin) user = users.Select(v => v.Name).FirstOrDefault(n => n != null && n != by?.Origin) ?? user;
        var unit = state is { Kind: not "file" } ? $" {state.Kind} {Label(from)}" : "";
        _found.Add(new FeatureBreak($"{path}:{line + 1}{unit}", user, problem, by) { From = from, To = UnitIn(to), Name = name });
    }

    private string Label(string unit)
    {
        var names = new List<string>();
        for (string? id = unit; id != null && _all.Snap.Units.TryGetValue(id, out var u) && u.Kind != "file" && names.Count < 20; id = u.Parent) names.Insert(0, u.Name);
        return string.Join(".", names);
    }

    /// <summary>The change that made a unit what it is in the combined code and that the feature using it does not have.</summary>
    private Change? ChangeOf(string unit, string name, List<CodeView> users)
    {
        Change? last = null, exact = null;
        var inside = new HashSet<string> { unit };
        foreach (var v in users) for (string? id = unit; id != null && v.Snap.Units.TryGetValue(id, out var u) && inside.Count < 50; id = u.Parent) inside.Add(_all.Snap.Resolve(id));
        foreach (var id in _all.Snap.Applied)
        {
            if (users.Count > 0 && users.All(v => v.Snap.ChangeSet.Contains(id)) || !_store.HasChange(id)) continue;
            var change = _store.GetChange(id);
            foreach (var op in change.Ops)
            {
                var on = _all.Snap.Resolve(op.Unit);
                var gone = op.Kind is OpKind.UnitRemove or OpKind.FileRemove && inside.Contains(on);
                if (on != unit && !gone || op.Placement) continue;
                last = change;
                if (gone || op.Kind is OpKind.Rename or OpKind.Move or OpKind.UnitAdd or OpKind.FileAdd || op.Kind == OpKind.Edit && !LinesWith(op.Before, name).SequenceEqual(LinesWith(op.After, name))) exact = change;
            }
        }
        return exact ?? last;
    }

    private List<string> LinesWith(string? blob, string name)
        => blob == null ? new List<string>() : Lines.Split(_store.Objects.Get(blob)).Where(l => l.Contains(name, StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
}
