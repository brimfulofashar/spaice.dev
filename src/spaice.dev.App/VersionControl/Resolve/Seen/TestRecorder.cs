using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using VersionControl.Git;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>
/// Notes what the functions of a JavaScript project are given while its tests run: the types that nothing in the code
/// says. Node is told to load recorder.cjs first, which adds a call to each function as the project's files are loaded. The
/// files themselves are not touched, and nothing is noted but what kind of thing a value is.
/// </summary>
public sealed class TestRecorder : IDisposable
{
    private static readonly HashSet<string> Endings = new(StringComparer.OrdinalIgnoreCase) { ".js", ".mjs", ".cjs", ".ts", ".mts", ".cts" };
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bower_components", "coverage" };
    private const int TooLong = 1_000_000;

    private readonly string _dir;

    /// <summary>The functions and classes by number, as the recorder names them.</summary>
    private readonly List<(string File, Probe Probe)> _probes = [];

    private TestRecorder(string dir) => _dir = dir;

    /// <summary>What a command is to be started with besides what is there already.</summary>
    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>
    {
        ["SPAICE_RECORD"] = _dir,
        ["NODE_OPTIONS"] = $"{System.Environment.GetEnvironmentVariable("NODE_OPTIONS")} --require \"{Path.Combine(_dir, "recorder.cjs").Replace('\\', '/')}\"".Trim(),
    };

    /// <summary>Gets ready to record the tests of the project in a folder; null when there is no JavaScript in it.</summary>
    public static TestRecorder? For(string folder, LanguageRegistry? languages = null)
    {
        languages ??= LanguageRegistry.Default;
        var root = Path.GetFullPath(folder);
        var files = Walk(new DirectoryInfo(root), "").AsParallel().AsOrdered().Select(f => (f.Path, f.Text, Probes: Read(f.Path, f.Text, languages))).ToList();
        if (!files.Exists(f => f.Probes is { Count: > 0 })) return null;

        var dir = Directory.CreateTempSubdirectory("spaice-record-").FullName;
        var made = new TestRecorder(dir);
        var (plan, modules) = (new JsonObject(), false);
        foreach (var (path, text, probes) in files)
        {
            if (probes == null) continue;
            var calls = new List<(int At, string Call)>();
            foreach (var p in probes)
            {
                var id = made._probes.Count;
                made._probes.Add((path, p));
                if (p.Offset < 0 || !p.IsClass && p.Takes.Count == 0 && !p.MayMake) continue;
                var names = string.Join(",", p.Takes.Select(t => t.Name));
                calls.Add((p.Offset, p.IsClass ? $"static{{globalThis.__spaice?.c({id},this)}}" : $"{p.Before}globalThis.__spaice?.({id},[{names}]{(p.MayMake ? ",new.target" : "")}){p.After}"));
            }
            modules |= Path.GetExtension(path).EndsWith("ts", StringComparison.OrdinalIgnoreCase) || text.Contains("import", StringComparison.Ordinal) || text.Contains("export ", StringComparison.Ordinal);
            plan[path] = new JsonObject
            {
                ["length"] = text.Length, ["hash"] = Hash(text),
                ["calls"] = new JsonArray(calls.OrderBy(c => c.At).Select(c => (JsonNode)new JsonArray(c.At, c.Call)).ToArray()),
            };
        }
        var all = new JsonObject { ["root"] = root.Replace('\\', '/'), ["modules"] = modules, ["files"] = plan };
        File.WriteAllText(Path.Combine(dir, "plan.json"), all.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        using var script = typeof(TestRecorder).Assembly.GetManifestResourceStream("recorder.cjs")!;
        using var to = File.Create(Path.Combine(dir, "recorder.cjs"));
        script.CopyTo(to);
        return made;
    }

    private static IEnumerable<(string Path, string Text)> Walk(DirectoryInfo dir, string at)
    {
        foreach (var e in dir.EnumerateFileSystemInfos())
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (e is DirectoryInfo d) { if (!Skipped.Contains(d.Name)) foreach (var f in Walk(d, at + d.Name + "/")) yield return f; }
            else if (e is FileInfo { Length: < TooLong } f && Endings.Contains(f.Extension) && !f.Name.Contains(".min.") && !f.Name.Contains(".d.")) yield return (at + f.Name, File.ReadAllText(f.FullName));
        }
    }

    private static List<Probe>? Read(string path, string text, LanguageRegistry languages)
    {
        if (languages.ForText(path, text) is not { HasGrammar: true, Template: null } language) return null;
        try { return Probes.In(path, new CodeTokens(new ResolveRules(language.Name, language.Grammar), language.Grammar).Read(text)); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; } // it is run as it is
    }

    private static uint Hash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text) hash = (hash ^ c) * 16777619u;
        return hash;
    }

    private string[] Results => Directory.Exists(_dir) ? Directory.GetFiles(_dir, "seen-*.json") : [];

    /// <summary>Whether any of the project's code was run with it: if the tests failed then, that may be why.</summary>
    public bool WasUsed => File.Exists(Path.Combine(_dir, "used"));

    /// <summary>Adds what was noted to what is known of a repository. Returns whether anything is new.</summary>
    public bool Keep(GitRepo git) => WasUsed && Directory.Exists(git.DataDir) && SeenTypes.Merge(Path.Combine(git.DataDir, SeenTypes.FileName), Noted());

    /// <summary>What all processes of the run noted, by file and name.</summary>
    internal List<(string File, string Key, bool IsField, string Name, IReadOnlyList<SeenKind> Kinds)> Noted()
    {
        var all = new Dictionary<(int Id, bool IsField, string Name), List<SeenKind>>();
        var own = _probes.Where(p => p.Probe.IsClass).Select(p => p.Probe.Key[(p.Probe.Key.LastIndexOf('.') + 1)..]).ToHashSet(StringComparer.Ordinal);
        void Add(bool built, int id, bool isField, string name, JsonNode? kinds)
        {
            if (!all.TryGetValue((id, isField, name), out var held)) all[(id, isField, name)] = held = [];
            held.AddRange(SeenKind.List(kinds, n => _probes[n].File + "|" + _probes[n].Probe.Key, n => built && own.Contains(n)));
        }
        foreach (var file in Results)
        {
            JsonNode said;
            try { said = JsonNode.Parse(Files.Read(file))!; }
            catch (Exception e) when (e is IOException or JsonException) { continue; } // a process that was stopped while it wrote
            var built = (bool)said["built"]!;
            foreach (var (id, takes) in said["given"]!.AsObject())
                for (var (i, n) = (0, int.Parse(id)); i < takes!.AsArray().Count; i++) Add(built, n, false, _probes[n].Probe.Takes[i].Name, takes[i]);
            foreach (var (id, held) in said["fields"]!.AsObject())
                foreach (var (name, kinds) in held!.AsObject()) Add(built, int.Parse(id), true, name, kinds);
        }
        return all.Where(x => x.Value.Count > 0).Select(x => (_probes[x.Key.Id].File, _probes[x.Key.Id].Probe.Key, x.Key.IsField, x.Key.Name, SeenKind.Once(x.Value))).ToList();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
