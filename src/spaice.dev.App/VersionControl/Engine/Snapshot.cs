using System.Text;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Text;

namespace VersionControl.Engine;

/// <summary>The state of one unit after a set of changes has been applied.</summary>
public sealed class UnitState
{
    public string Id { get; init; } = "";
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Parent { get; set; }
    public string Text { get; set; } = "";
    public string CreatedBy { get; init; } = "";

    /// <summary>Last change that edited the unit's own text (placement edits excluded).</summary>
    public string? LastEditBy { get; set; }

    /// <summary>Last change that did anything to its text, if only to place a member.</summary>
    public string? LastTouchBy { get; set; }

    /// <summary>Change that gave the unit its current name (add or rename).</summary>
    public string NameIntroducedBy { get; set; } = "";

    internal UnitState Copy() => (UnitState)MemberwiseClone();
}

/// <summary>A computed snapshot: the structured result of applying a change set.</summary>
public sealed class Snapshot
{
    public HashSet<string> ChangeSet { get; init; } = new();
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string?> FileLanguage { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, UnitState> Units { get; } = new(StringComparer.Ordinal);
    public List<ConflictInfo> Conflicts { get; } = new();
    public List<string> Adaptations { get; } = new();
    public List<string> Applied { get; } = new();

    /// <summary>For each unit, the changes that edited its text (placement edits excluded), in order.</summary>
    public Dictionary<string, List<string>> Editors { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Units created independently by different changes but recognised as the same symbol
    /// (same file path, or same kind and name under the same parent): linked id → kept id.
    /// </summary>
    public Dictionary<string, string> Links { get; } = new(StringComparer.Ordinal);

    /// <summary>Every link made: the unit and change that were linked, and the unit kept.</summary>
    public List<(string LinkedUnit, string LinkedChange, string KeptUnit)> LinkLog { get; } = new();

    /// <summary>
    /// The unit a change created that ended up as one symbol with a unit from elsewhere,
    /// whichever side was applied first: created unit → the kept unit it is one with.
    /// </summary>
    public Dictionary<string, string> TwinsOf(Change change, ISet<string> otherSide)
    {
        var result = new Dictionary<string, string>();
        var created = change.Ops.Where(o => o.Kind is Model.OpKind.FileAdd or Model.OpKind.UnitAdd).Select(o => o.Unit).ToList();
        foreach (var unit in created)
        {
            var asLinked = LinkLog.FirstOrDefault(l => l.LinkedUnit == unit && l.LinkedChange == change.Id);
            if (asLinked.LinkedUnit != null) { result[unit] = asLinked.KeptUnit; continue; }
            var asKept = LinkLog.FirstOrDefault(l => l.KeptUnit == unit && otherSide.Contains(l.LinkedChange));
            if (asKept.LinkedUnit != null) result[unit] = unit;
        }
        return result;
    }

    /// <summary>One that can be changed without changing this one.</summary>
    internal Snapshot Copy()
    {
        var s = new Snapshot { ChangeSet = new HashSet<string>(ChangeSet) };
        foreach (var (k, v) in Files) s.Files[k] = v;
        foreach (var (k, v) in FileLanguage) s.FileLanguage[k] = v;
        s.Units.EnsureCapacity(Units.Count);
        foreach (var (k, v) in Units) s.Units[k] = v.Copy();
        s.Conflicts.AddRange(Conflicts);
        s.Adaptations.AddRange(Adaptations);
        s.Applied.AddRange(Applied);
        s.Editors.EnsureCapacity(Editors.Count);
        foreach (var (k, v) in Editors) s.Editors[k] = new List<string>(v);
        foreach (var (k, v) in Links) s.Links[k] = v;
        s.LinkLog.AddRange(LinkLog);
        foreach (var (k, v) in _hashes) s._hashes[k] = v;
        return s;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _hashes = new(StringComparer.Ordinal);

    /// <summary>What git calls a file with this text, or null when there is no such file. Only for a snapshot that is done.</summary>
    public string? HashOf(string path) => Files.ContainsKey(path) ? _hashes.GetOrAdd(path, p => GitHash.Of(Render(p))) : null;

    /// <summary>That of every file.</summary>
    public SortedDictionary<string, string> Hashes()
    {
        if (_hashes.Count < Files.Count) Parallel.ForEach(Files.Keys, p => HashOf(p));
        return new SortedDictionary<string, string>(_hashes, StringComparer.Ordinal);
    }

    /// <summary>To be called when something in a file changes.</summary>
    internal void Changed(string? path) { if (path != null) _hashes.TryRemove(path, out _); }

    internal void Known(string path, string hash) => _hashes[path] = hash;

    public string Resolve(string unitId)
    {
        var id = unitId;
        for (var i = 0; i < 64 && Links.TryGetValue(id, out var next); i++) id = next;
        return id;
    }

    public bool IsLinked(string unitId) => Links.ContainsKey(unitId);

    public void Link(string unitId, string existing, string changeId)
    {
        Links[unitId] = Resolve(existing);
        LinkLog.Add((unitId, changeId, Resolve(existing)));
    }

    /// <summary>Rewrites member markers that point at linked units to the units they were linked to.</summary>
    public string TranslateMarkers(string text)
    {
        if (Links.Count == 0 || !text.Contains('\u0001')) return text;
        return Lines.Join(Lines.Split(text).Select(l =>
            Markers.TryParse(l, out var id) && Links.ContainsKey(id) ? Markers.Line(Resolve(id)) : l));
    }

    public IEnumerable<UnitState> UnitsIn(string path) => Units.Values.Where(u => u.Path == path);

    public IEnumerable<UnitState> Children(string unitId)
    {
        if (!Units.TryGetValue(unitId, out var u)) yield break;
        foreach (var id in Markers.ChildIds(u.Text))
            if (Units.TryGetValue(id, out var c)) yield return c;
    }

    public IEnumerable<UnitState> SelfAndDescendants(string unitId)
    {
        if (!Units.TryGetValue(unitId, out var u)) yield break;
        yield return u;
        foreach (var c in Children(unitId))
        foreach (var d in SelfAndDescendants(c.Id))
            yield return d;
    }

    public string Render(string path) => Render(path, null);

    /// <summary>Renders a file. <paramref name="lineMap"/> receives, per output line, its unit and own-text line.</summary>
    public string Render(string path, List<(string Unit, int Line)>? lineMap)
    {
        if (!Files.TryGetValue(path, out var root)) throw new CgException($"No file {path}");
        var sb = new StringBuilder();
        RenderUnit(root, sb, lineMap, 0);
        return sb.ToString();
    }

    private void RenderUnit(string unitId, StringBuilder sb, List<(string, int)>? map, int depth)
    {
        if (depth > 64 || !Units.TryGetValue(unitId, out var unit)) return;
        var i = 0;
        foreach (var line in Lines.Split(unit.Text))
        {
            if (Markers.TryParse(line, out var child)) RenderUnit(child, sb, map, depth + 1);
            else
            {
                sb.Append(line);
                map?.Add((unitId, i));
            }
            i++;
        }
    }

    public SortedDictionary<string, string> RenderAll()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Files.Keys) result[path] = Render(path);
        return result;
    }
}
