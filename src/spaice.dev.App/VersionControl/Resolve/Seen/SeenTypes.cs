using System.Text.Json;
using System.Text.Json.Nodes;
using VersionControl.Storage;

namespace VersionControl.Resolve;

/// <summary>
/// What a project's functions were given while its tests ran (see TestRecorder), by file and by what Probes calls them. It
/// stays on this computer, beside the changes of the repository, and each run replaces what it saw anew.
/// </summary>
public sealed class SeenTypes
{
    public const string FileName = "seen.json";

    /// <summary>By file, and by function or class: what each parameter was given, and what each field held.</summary>
    private readonly Dictionary<string, Dictionary<string, (Dictionary<string, IReadOnlyList<SeenKind>> Given, Dictionary<string, IReadOnlyList<SeenKind>> Fields)>> _files = new(StringComparer.Ordinal);

    public bool IsEmpty => _files.Count == 0;

    /// <summary>How many functions something is known of.</summary>
    public int Functions => _files.Values.Sum(f => f.Values.Count(x => x.Given.Count > 0));

    /// <summary>Names what is known, to tell whether something was worked out with the same; "" for nothing.</summary>
    internal string Version { get; private set; } = "";

    internal static SeenTypes Load(string path)
    {
        var seen = new SeenTypes();
        try
        {
            if (!File.Exists(path)) return seen;
            var bytes = Files.Read(path);
            seen.Read(JsonNode.Parse(bytes));
            seen.Version = Hashing.Sha256(bytes)[..16];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
        return seen;
    }

    private void Read(JsonNode? saved)
    {
        if (saved?["files"] is not JsonObject files) return;
        foreach (var (file, known) in files)
            foreach (var (key, what) in known!.AsObject())
            {
                foreach (var (name, kinds) in what!["given"]?.AsObject() ?? []) Of(file, key).Given[name] = SeenKind.List(kinds);
                foreach (var (name, kinds) in what["fields"]?.AsObject() ?? []) Of(file, key).Fields[name] = SeenKind.List(kinds);
            }
    }

    private (Dictionary<string, IReadOnlyList<SeenKind>> Given, Dictionary<string, IReadOnlyList<SeenKind>> Fields) Of(string file, string key)
    {
        if (!_files.TryGetValue(file, out var known)) _files[file] = known = new(StringComparer.Ordinal);
        return known.TryGetValue(key, out var what) ? what : known[key] = (new(StringComparer.Ordinal), new(StringComparer.Ordinal));
    }

    /// <summary>Takes what a run saw in place of what was known of the same.</summary>
    /// <returns>Whether anything is new.</returns>
    internal static bool Merge(string path, IEnumerable<(string File, string Key, bool IsField, string Name, IReadOnlyList<SeenKind> Kinds)> seen)
    {
        var all = Load(path);
        var before = all.ToString();
        foreach (var x in seen) (x.IsField ? all.Of(x.File, x.Key).Fields : all.Of(x.File, x.Key).Given)[x.Name] = x.Kinds;
        var now = all.ToString();
        if (now == before) return false;
        Files.Write(path, System.Text.Encoding.UTF8.GetBytes(now), durable: false);
        return true;
    }

    /// <summary>As it is written down: a line for each function or class.</summary>
    public override string ToString()
    {
        static string All(Dictionary<string, IReadOnlyList<SeenKind>> known) => "{" + string.Join(",", known.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => SeenKind.Quote(x.Key) + ":" + SeenKind.Write(x.Value))) + "}";
        var files = _files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $" {SeenKind.Quote(f.Key)}: {{\n" + string.Join(",\n", f.Value.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"  {SeenKind.Quote(x.Key)}: {{\"given\":{All(x.Value.Given)},\"fields\":{All(x.Value.Fields)}}}")) + "\n }");
        return "{\"files\": {\n" + string.Join(",\n", files) + "\n}}\n";
    }

    // ---- as the resolver's types ---------------------------------------------------------------------------

    /// <summary>The files that the code graph has to be worked out anew for when they change: their classes are what other code was given.</summary>
    internal IReadOnlySet<string> Classes => _classes ??= _files.Values.SelectMany(f => f.Values).SelectMany(x => x.Given.Values.Concat(x.Fields.Values)).SelectMany(k => k)
        .SelectMany(k => k.Classes).Select(c => c[..c.IndexOf('|')]).ToHashSet(StringComparer.Ordinal);
    private HashSet<string>? _classes;

    /// <summary>The types of a file's parameters, by the token their names stand at.</summary>
    internal Dictionary<int, Ty> In(Project project, CodeFile file)
    {
        var types = new Dictionary<int, Ty>();
        if (_files.TryGetValue(file.Path, out var known) && file.Rules.Family == "javascript" && file.Page == null)
            foreach (var probe in Probes.In(file.Path, file.T))
                if (!probe.IsClass && known.TryGetValue(probe.Key, out var what))
                    foreach (var (name, at) in probe.Takes)
                        if (what.Given.TryGetValue(name, out var kinds) && TypeOf(project, kinds) is { } type) types[at] = type;
        return types;
    }

    /// <summary>What the fields of a project's classes held.</summary>
    internal IEnumerable<(Symbol Field, Ty Type)> Fields(Project project)
    {
        foreach (var (file, known) in _files)
            foreach (var (key, what) in known)
            {
                if (what.Fields.Count == 0 || ClassOf(project, file + "|" + key) is not { } type) continue;
                foreach (var (name, kinds) in what.Fields)
                    if (project.FindMembers(Ty.Is(type), name) is [var (field, _), ..] && field is { Role: Role.Value, Declared: null } && TypeOf(project, kinds) is { } held) yield return (field, held);
            }
    }

    /// <summary>The class called "lib/npm.js|Npm".</summary>
    private static Symbol? ClassOf(Project project, string id)
    {
        var bar = id.IndexOf('|');
        return project.ClassesOf(id[..bar]).GetValueOrDefault(id[(bar + 1)..]);
    }

    /// <summary>The type of what was seen; null where some of it can't be told.</summary>
    private static Ty? TypeOf(Project project, IReadOnlyList<SeenKind> kinds)
    {
        Ty? all = null;
        foreach (var k in kinds)
        {
            if (TypeOf(project, k) is not { } one) return null;
            all = Ty.Merge(all, one);
        }
        return all;
    }

    private static Ty Plain(string name) => new() { Name = name, Foreign = true };

    private static Ty? TypeOf(Project project, SeenKind kind)
    {
        switch (kind.What)
        {
            case "s": return Plain("string");
            case "n" or "i": return Plain("number");
            case "b": return Plain("boolean");
            case "y": return Plain("symbol");
            case "f": return Plain("Function");
            case "O": return project.HasPackaged(kind.Name!) ? null : Plain(kind.Name!);
            case "C" or "K": return ClassOf(project, kind.Name!) is { } type ? Ty.Is(type, kind.What == "K") : null;
            case "A" or "M":
                var held = kind.Parts.Select(p => p.Kinds.Count == 0 ? Plain("?") : TypeOf(project, p.Kinds)).ToArray();
                return held.Contains(null) ? null : Ty.Named(kind.What == "A" ? "[]" : "Map", held!);
            case "S":
                // A name that a function or an object of the project has too may be that one: it is left open.
                var parts = kind.Parts.Where(x => !project.IsHeldElsewhere(x.Name!)).Select(x => (x.Name, Type: TypeOf(project, x.Kinds))).ToList();
                return parts.Count == 0 ? null : Ty.Tuple(parts.Select(x => x.Type).ToArray(), parts.Select(x => x.Name).ToArray());
            default: return null; // also a promise: what it gives in the end wasn't seen
        }
    }
}
