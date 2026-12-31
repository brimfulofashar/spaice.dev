using System.Text.Json;
using spaice.dev.App.Base;

namespace spaice.dev.App.Projects;

/// <summary>
/// The commands a project's own files say it is built and tested with: .NET solutions and projects, Node packages and Rust
/// crates, each where it is. They are a suggestion for the user to see and change; nothing here runs them.
/// </summary>
public static class FoundCommands
{
    /// <summary>How far below the project's folder is looked, and in how many folders at most.</summary>
    private const int Deepest = 3, Most = 1000;

    /// <summary>Folders with what tools make or fetch, with others' code, or with code that is only shown or tried on.</summary>
    private static readonly HashSet<string> NotOwn = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "dist", "build", "out", "target", "vendor", "external", "third_party", "third-party",
        "samples", "examples", "templates", "fixtures", "testdata", "venv", "__pycache__",
    };

    /// <summary>What to build and test with, in the order to run it; none when the files don't say.</summary>
    public static List<string> In(string folder)
    {
        var places = Places(folder);
        return new[] { DotNet(places), Topmost(places, Node), Topmost(places, Rust) }
            .SelectMany(c => c).Where(c => PlainCommand.Problem(c) is null).Distinct().ToList();
    }

    /// <summary>A folder of the project: its path from the project's folder ("" for that itself), and its files' names.</summary>
    private sealed record Place(string Folder, string Path, List<string> Files)
    {
        public string At(string file) => Path.Length == 0 ? file : $"{Path}/{file}";

        public bool IsUnder(Place other) => other.Path.Length == 0 || Path.StartsWith(other.Path + "/", StringComparison.Ordinal);

        public string Read(string file)
        {
            try { return File.ReadAllText(System.IO.Path.Combine(Folder, file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
        }
    }

    /// <summary>The folders to look in, the ones nearest to the project's folder first.</summary>
    private static List<Place> Places(string folder)
    {
        var places = new List<Place>();
        var next = new Queue<(string Folder, string Path, int Depth)>([(folder, "", 0)]);
        while (places.Count < Most && next.TryDequeue(out var at))
        {
            try
            {
                var here = new DirectoryInfo(at.Folder);
                // A folder with a repository of its own is another project.
                if (at.Depth > 0 && System.IO.Path.Exists(Path.Combine(at.Folder, ".git"))) continue;
                places.Add(new Place(at.Folder, at.Path, here.EnumerateFiles().Select(f => f.Name).Order(StringComparer.OrdinalIgnoreCase).ToList()));
                if (at.Depth == Deepest) continue;
                foreach (var d in here.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                    if (!d.Name.StartsWith('.') && !NotOwn.Contains(d.Name) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        next.Enqueue((d.FullName, at.Path.Length == 0 ? d.Name : $"{at.Path}/{d.Name}", at.Depth + 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return places;
    }

    /// <summary>The commands of each place that has any, but not of the places under it: those are its parts.</summary>
    private static List<string> Topmost(List<Place> places, Func<Place, List<string>> commandsOf)
    {
        var (all, had) = (new List<string>(), new List<Place>());
        foreach (var place in places.Where(p => !had.Exists(p.IsUnder)))
        {
            if (commandsOf(place) is not { Count: > 0 } commands) continue;
            all.AddRange(commands);
            had.Add(place);
        }
        return all;
    }

    private static string Quoted(string path) => path.Contains(' ') ? $"\"{path}\"" : path;

    // ---------- .NET ----------

    private static bool IsSolution(string file) => file.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);

    private static bool IsProject(string file) => file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);

    /// <summary>The solutions, which say what belongs together; without any, the projects, those with tests last.</summary>
    private static List<string> DotNet(List<Place> places)
    {
        var tests = TestsBy(places);
        var solutions = Topmost(places, p => p.Files.Find(IsSolution) is { } solution ? Both(p, solution, tests) : []);
        if (solutions.Count > 0) return solutions;
        var projects = places.SelectMany(p => p.Files.Where(IsProject).Select(file => (Place: p, File: file))).ToList();
        if (projects.Count == 1) return Both(projects[0].Place, projects[0].File, tests);
        var tested = projects.ToLookup(p => HasTests(p.Place, p.File));
        return [.. tested[false].Select(p => $"dotnet build {Quoted(p.Place.At(p.File))}"), .. tested[true].Select(p => tests(p.Place.At(p.File)))];
    }

    /// <summary>How dotnet test is told what to test: with the newer of its two ways to run tests, which global.json asks for, only by an option.</summary>
    private static Func<string, string> TestsBy(List<Place> places)
    {
        var newer = places.Count > 0 && places[0].Files.Contains("global.json") && places[0].Read("global.json").Contains("Microsoft.Testing.Platform", StringComparison.OrdinalIgnoreCase);
        return file => $"dotnet test {(!newer ? "" : IsSolution(file) ? "--solution " : "--project ")}{Quoted(file)}";
    }

    private static List<string> Both(Place place, string file, Func<string, string> tests)
    {
        // Without a name, dotnet takes the one that is there, and refuses to choose when there are more.
        if (place.Path.Length == 0 && place.Files.Count(f => IsSolution(f) || IsProject(f)) == 1) return ["dotnet build", "dotnet test"];
        return [$"dotnet build {Quoted(place.At(file))}", tests(place.At(file))];
    }

    private static bool HasTests(Place place, string file)
    {
        var text = place.Read(file);
        return new[] { "Microsoft.NET.Test.Sdk", "xunit", "NUnit", "MSTest", "TUnit", "<IsTestProject>true" }.Any(x => text.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    // ---------- Node ----------

    /// <summary>What a package's own scripts build and test it with, after getting its packages; none when it has no such scripts.</summary>
    private static List<string> Node(Place place)
    {
        if (!place.Files.Contains("package.json")) return [];
        string manager;
        var scripts = new List<string>();
        try
        {
            using var package = JsonDocument.Parse(place.Read("package.json"), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = package.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("scripts", out var all) || all.ValueKind != JsonValueKind.Object) return [];
            // npm init writes a test script that only says there are no tests, and fails.
            foreach (var name in new[] { "build", "test" })
                if (all.TryGetProperty(name, out var script) && script.ValueKind == JsonValueKind.String && script.GetString() is { Length: > 0 } text && !text.Contains("no test specified"))
                    scripts.Add(name);
            manager = ManagerOf(place, root);
        }
        catch (JsonException) { return []; }
        if (scripts.Count == 0) return [];
        var at = Quoted(place.Path);
        string Command(string what) => (manager, at.Length) switch
        {
            (_, 0) => $"{manager} {what}",
            ("npm", _) => $"npm {what} --prefix {at}",
            ("pnpm", _) => $"pnpm --dir {at} {what}",
            _ => $"{manager} --cwd {at} {what}",
        };
        return [Command("install"), .. scripts.Select(s => Command(s == "test" && manager == "npm" ? s : $"run {s}"))];
    }

    /// <summary>The package manager a package names or has the lock file of; npm when it doesn't say.</summary>
    private static string ManagerOf(Place place, JsonElement package)
    {
        if (package.TryGetProperty("packageManager", out var named) && named.ValueKind == JsonValueKind.String
            && named.GetString()!.Split('@')[0] is "npm" or "pnpm" or "yarn" or "bun") return named.GetString()!.Split('@')[0];
        return place.Files.Contains("pnpm-lock.yaml") ? "pnpm" : place.Files.Contains("yarn.lock") ? "yarn" : place.Files.Exists(f => f is "bun.lock" or "bun.lockb") ? "bun" : "npm";
    }

    // ---------- Rust ----------

    private static List<string> Rust(Place place)
    {
        if (!place.Files.Contains("Cargo.toml")) return [];
        var at = place.Path.Length == 0 ? "" : $" --manifest-path {Quoted(place.At("Cargo.toml"))}";
        return [$"cargo build{at}", $"cargo test{at}"];
    }
}
