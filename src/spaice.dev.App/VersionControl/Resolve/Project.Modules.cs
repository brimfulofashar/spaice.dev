using System.Text.Json;

namespace VersionControl.Resolve;

/// <summary>Where imports of JavaScript and TypeScript lead that are neither relative nor a library's: tsconfig paths and the packages of a workspace.</summary>
internal sealed partial class Project
{
    private ILookup<string, CodeFile>? _filesAt;

    internal bool StillImported(Project now, string path, Symbol what)
    {
        foreach (var f in (_filesAt ??= _files.Where(f => LoadsFiles(f.Rules)).ToLookup(f => f.Path))[path])
        foreach (var import in f.Imports.Values)
        {
            if (import.Path == null || !import.Default && !import.Whole || Resolve(f, import) is not { Outside: false } was) continue;
            if (!was.Symbols.Contains(what) && !(what.IsFile && was.Value?.Module?.Any(m => m.Path == what.File) == true)) continue;
            foreach (var g in (now._filesAt ??= now._files.Where(x => LoadsFiles(x.Rules)).ToLookup(x => x.Path))[path])
                if (now.FindFiles(g, import.Path) is { Length: > 0 } files && (import.Whole || files.Any(HasMain))) return true;
        }
        return false;

        static bool HasMain(CodeFile f)
        {
            if (f.Default != null) return true;
            for (var i = 0; i + 1 < f.T.Length; i++) if (f.T[i].Is("export") && f.T[i + 1].Is("default") || f.T[i].Is("module") && f.T[i + 1].Is(".")) return true;
            return false;
        }
    }

    /// <param name="Base">What "components/Card" counts from, when it is set.</param>
    private sealed record PathSettings(string Folder, string? Base, List<(string Before, string After, List<string> To)> Paths);

    private Dictionary<string, PathSettings>? _settings;
    private readonly Dictionary<string, (string Folder, List<string> Entries)> _packages = new(StringComparer.Ordinal);

    internal static bool IsSettings(string path)
    {
        var name = path[(path.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
        return name == "package.json" || name == "jsconfig.json" || name.StartsWith("tsconfig", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal);
    }

    private static readonly JsonDocumentOptions LooseJson = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private readonly HashSet<string> _nextFolders = new(StringComparer.OrdinalIgnoreCase);

    private void ReadSettings()
    {
        _settings = new(StringComparer.OrdinalIgnoreCase);
        var read = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Parsed)
        {
            if (p.Language != null || !IsSettings(p.Path) || p.Lines.Count > 5000) continue;
            try { using var d = JsonDocument.Parse(string.Concat(p.Lines).TrimStart('\uFEFF'), LooseJson); if (d.RootElement.ValueKind == JsonValueKind.Object) read[p.Path.Replace('\\', '/')] = d.RootElement.Clone(); }
            catch (JsonException) { }
        }
        static string FolderOf(string path) => path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : "";
        static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        foreach (var (path, json) in read.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            var folder = FolderOf(path);
            if (path.EndsWith("package.json", StringComparison.Ordinal))
            {
                foreach (var kind in new[] { "dependencies", "devDependencies" }) if (json.TryGetProperty(kind, out var needs) && needs.ValueKind == JsonValueKind.Object && needs.TryGetProperty("next", out _)) _nextFolders.Add(folder);
                if (Text(json, "name") is not { Length: > 0 } name) continue;
                var entries = new List<string>();
                if (json.TryGetProperty("exports", out var exports)) Collect(exports.ValueKind == JsonValueKind.Object && exports.TryGetProperty(".", out var dot) ? dot : exports);
                foreach (var x in new[] { "types", "module", "main", "source" }) if (Text(json, x) is { } entry) entries.Add(entry);
                _packages.TryAdd(name, (folder, entries));

                void Collect(JsonElement e)
                {
                    if (e.ValueKind == JsonValueKind.String) entries.Add(e.GetString()!);
                    else if (e.ValueKind == JsonValueKind.Object) foreach (var x in e.EnumerateObject()) if (!x.Name.StartsWith("./", StringComparison.Ordinal)) Collect(x.Value);
                }
                continue;
            }
            // tsconfig.json comes before tsconfig.app.json and the like; each adds what the others do not say.
            string? from = null, basis = null;
            var paths = new List<(string, string, List<string>)>();
            var at = path;
            var now = json;
            for (var depth = 0; depth < 5; depth++)
            {
                if (now.TryGetProperty("compilerOptions", out var options) && options.ValueKind == JsonValueKind.Object)
                {
                    if (basis == null && Text(options, "baseUrl") is { } root) basis = Normalise(FolderOf(at) + "/" + root);
                    if (paths.Count == 0 && options.TryGetProperty("paths", out var all) && all.ValueKind == JsonValueKind.Object)
                    {
                        from = basis ?? FolderOf(at);
                        foreach (var x in all.EnumerateObject())
                        {
                            if (x.Value.ValueKind != JsonValueKind.Array) continue;
                            var star = x.Name.IndexOf('*');
                            paths.Add((star < 0 ? x.Name : x.Name[..star], star < 0 ? "\0" : x.Name[(star + 1)..], x.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => Normalise(from + "/" + v.GetString())).ToList()));
                        }
                    }
                }
                if (Text(now, "extends") is not { } up || !up.StartsWith('.')) break;
                at = Normalise(FolderOf(at) + "/" + up);
                if (!read.TryGetValue(at, out now) && !read.TryGetValue(at + ".json", out now)) break;
            }
            if (basis == null && paths.Count == 0) continue;
            if (_settings.TryGetValue(folder, out var known)) { known.Paths.AddRange(paths); if (known.Base == null && basis != null) _settings[folder] = known with { Base = basis }; }
            else _settings[folder] = new PathSettings(folder, basis, paths);
        }
    }

    /// <summary>"@/lib/db" by the settings around a file, "@acme/ui/button" by the name of a package here.</summary>
    private CodeFile? FindByName(CodeFile f, string path, Func<string, CodeFile?> exact)
    {
        lock (_packages) if (_settings == null) ReadSettings();
        if (_settings!.Count > 0)
            for (var at = f.Folder; ; at = at.LastIndexOf('/') is > 0 and var slash ? at[..slash] : "")
            {
                if (_settings.TryGetValue(at, out var s))
                {
                    foreach (var (before, after, to) in s.Paths.OrderByDescending(p => p.Before.Length))
                    {
                        string? rest = null;
                        if (after == "\0") { if (path == before) rest = ""; }
                        else if (path.Length >= before.Length + after.Length && path.StartsWith(before, StringComparison.Ordinal) && path.EndsWith(after, StringComparison.Ordinal)) rest = path[before.Length..(path.Length - after.Length)];
                        if (rest == null) continue;
                        foreach (var x in to) if (exact(Normalise(x.Replace("*", rest, StringComparison.Ordinal))) is { } hit) return hit;
                    }
                    if (s.Base != null && exact(Normalise(s.Base + "/" + path)) is { } under) return under;
                }
                if (at.Length == 0) break;
            }
        // What Vite, webpack and Nuxt are set up to understand without a tsconfig: @/components/Card, ~/utils/money.
        if (path.StartsWith("~~/", StringComparison.Ordinal) || path.StartsWith("@@/", StringComparison.Ordinal)) path = "#" + path[3..];
        if (path.StartsWith("@/", StringComparison.Ordinal) || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith('#'))
            for (var at = f.Folder; ; at = at.LastIndexOf('/') is > 0 and var slash ? at[..slash] : "")
            {
                var start = at.Length > 0 ? at + "/" : "";
                foreach (var root in path[0] == '#' ? new[] { "" } : new[] { "src/", "app/", "resources/js/", "" })
                    if (exact(Normalise(start + root + path[(path[0] == '#' ? 1 : 2)..])) is { } hit) return hit;
                if (at.Length == 0) break;
            }
        if (_packages.Count == 0) return null;
        var parts = path.Split('/');
        var named = path.StartsWith('@') && parts.Length > 1 ? parts[0] + "/" + parts[1] : parts[0];
        if (!_packages.TryGetValue(named, out var package)) return null;
        var inside = path[named.Length..].TrimStart('/');
        if (inside.Length > 0) return exact(Normalise(package.Folder + "/" + inside)) ?? exact(Normalise(package.Folder + "/src/" + inside));
        foreach (var entry in package.Entries) if (exact(Normalise(package.Folder + "/" + entry)) is { } main) return main;
        return exact(Normalise(package.Folder + "/src/index")) ?? exact(Normalise(package.Folder + "/index")) ?? exact(Normalise(package.Folder + "/src")) ?? exact(package.Folder);
    }
}
