using System.Collections.Concurrent;

namespace VersionControl.Resolve;

/// <summary>What the project's tests showed of its code: it counts for more than what can be worked out from the callers.</summary>
internal sealed partial class Project
{
    private SeenTypes? _seen;
    private readonly ConcurrentDictionary<CodeFile, Dictionary<int, Ty>> _seenIn = new();
    private readonly ConcurrentDictionary<string, Dictionary<string, Symbol>> _classesOf = new(StringComparer.Ordinal);
    private readonly Dictionary<object, Ty> _shown = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<int, Ty> Nothing = new();

    /// <summary>What the parameter whose name stands at a token was given, or null.</summary>
    internal Ty? SeenAt(CodeFile f, int at) => _seen == null ? null : _seenIn.GetValueOrDefault(f, Nothing).GetValueOrDefault(at);

    private void ReadSeen()
    {
        if (_seen == null) return;
        foreach (var (f, types) in _files.AsParallel().Select(f => (f, _seen.In(this, f))).Where(x => x.Item2.Count > 0)) _seenIn[f] = types;
        foreach (var s in Symbols)
            foreach (var p in s.Parameters ?? [])
                if ((p.Declared == null || Walker.IsAny(p.Declared)) && p.Name != null && p.NameAt >= 0 && SeenAt(s.Code, p.NameAt) is { } type) (p.Declared, _shown[p]) = (null, type);
        foreach (var (field, type) in _seen.Fields(this)) _shown[field] = _shown.TryGetValue(field, out var other) ? Ty.Merge(other, type)! : type;
    }

    /// <summary>What is known by now, with what was seen: that replaces a guess, and is added to what is certain.</summary>
    private Ty? WithSeen(object of, Ty? known)
        => _shown.Count == 0 || !_shown.TryGetValue(of, out var seen) ? known : known is { Soft: false, Useful: true } ? Ty.Merge(known, seen) : seen;

    internal bool WasShown(Parameter p) => _shown.Count > 0 && _shown.ContainsKey(p);

    /// <summary>The classes of a file, and the functions that make objects, by what Probes calls them.</summary>
    internal Dictionary<string, Symbol> ClassesOf(string path) => _classesOf.GetOrAdd(path, _ =>
    {
        var classes = new Dictionary<string, Symbol>(StringComparer.Ordinal);
        if (CodeAt(path) is not { Page: null } f) return classes;
        var named = new Dictionary<int, Symbol>();
        foreach (var s in Symbols) if (s.Code == f && s.NameAt >= 0 && (s.Role == Role.Type || s.Role == Role.Callable && s.Members != null)) named.TryAdd(s.NameAt, s);
        foreach (var probe in Probes.In(path, f.T))
            if ((named.GetValueOrDefault(probe.Start) ?? named.GetValueOrDefault(probe.Start - 2) ?? (probe.IsClass && f.Default is { Role: Role.Type } main && probe.Key is "default" or "module.exports" or "class" ? f.Default : null)) is { } s)
                classes.TryAdd(probe.Key, s);
        return classes;
    });

    private HashSet<string>? _packaged;

    /// <summary>Whether a package that the project has among its own files has such a class: those aren't recorded as the project's.</summary>
    internal bool HasPackaged(string name) => (_packaged ??= Symbols.Where(s => s.Role == Role.Type && ("/" + s.File).Contains("/node_modules/")).Select(s => s.Name).ToHashSet(StringComparer.Ordinal)).Contains(name);

    private HashSet<string>? _held;

    /// <summary>Whether something that is no member of a class has this name: an object may have been given it.</summary>
    internal bool IsHeldElsewhere(string name)
        => (_held ??= Symbols.Where(s => s.Role != Role.Type && s.Code.Rules.Family == "javascript" && (s.Owner == null ? s.Role == Role.Callable : s.Owner.Role != Role.Type)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal)).Contains(name);
}
