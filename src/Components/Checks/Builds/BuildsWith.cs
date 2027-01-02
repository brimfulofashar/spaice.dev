using System.Text.RegularExpressions;
using spaice.dev.App.Base;
using spaice.dev.App.Model;

namespace spaice.dev.Checks;

/// <summary>
/// What spaice builds and tests a project with, when the user asks for it: a task, a feature or the ticked features together.
/// These are the project's check commands or, when it has none, those of its allowed commands that build or test. The
/// others are left out, since an allowed command may just as well start the app and never end (dotnet run), or need more
/// after it (python).
/// </summary>
public static partial class BuildsWith
{
    /// <summary>One of these before a command's options says that it builds or tests.</summary>
    private static readonly HashSet<string> Builds = new(StringComparer.OrdinalIgnoreCase)
    {
        "build", "compile", "make", "msbuild", "assemble", "package", "tsc",
        "test", "tests", "pytest", "vitest", "jest", "check", "verify", "lint", "typecheck", "mypy", "vet", "clippy",
    };

    /// <summary>Of these, the ones that run the project's own code to test it, with more that Node has.</summary>
    private static readonly HashSet<string> Tests = new(StringComparer.OrdinalIgnoreCase) { "test", "tests", "vitest", "jest", "check", "verify", "mocha", "ava", "tap", "jasmine" };

    /// <summary>One of these says that it does something else, or doesn't end.</summary>
    private static readonly HashSet<string> Others = new(StringComparer.OrdinalIgnoreCase) { "watch", "add", "new", "install", "remove", "git" };

    /// <summary>These get what the build needs, so they go first. Only as they are here: others that install need to be told what.</summary>
    private static readonly HashSet<string> Readies = new(StringComparer.OrdinalIgnoreCase) { "npm install", "npm ci", "yarn install", "pnpm install", "dotnet restore" };

    [GeneratedRegex("[A-Za-z0-9]+")]
    private static partial Regex Word();

    /// <summary>The commands that have to pass; none when there is nothing to build with.</summary>
    public static List<string> Commands(Project p)
    {
        if (p.Checks.Count > 0) return p.Checks;
        var allowed = p.Commands.Select(c => c.Trim()).Where(c => c.Length > 0 && PlainCommand.Problem(c) is null).Distinct().ToList();
        var builds = allowed.Where(DoesBuild).ToList();
        return builds.Count == 0 ? [] : [.. allowed.Where(Readies.Contains), .. builds];
    }

    /// <summary>All that runs: what gets a new folder ready comes first, as in a check.</summary>
    public static List<string> All(Project p)
        => Commands(p) is { Count: > 0 } commands ? [.. p.Prepare, .. commands.Except(p.Prepare)] : [];

    /// <summary>The allowed commands an agent gets: without those that build or test, when spaice does that itself.</summary>
    public static List<string> ForAgent(Project p)
        => Commands(p).Count == 0 ? p.Commands : p.Commands.Where(c => !DoesBuild(c) && !p.Checks.Contains(c.Trim())).ToList();

    /// <summary>What passed, in words: “dotnet build, dotnet test pass”.</summary>
    public static string PassText(Project p)
        => Commands(p) is var commands ? $"{string.Join(", ", commands)} {(commands.Count == 1 ? "passes" : "pass")}" : "";

    /// <summary>Why there is nothing to build with, or null.</summary>
    public static string? Problem(Project p)
        => Commands(p).Count > 0 ? null
            : "There is nothing to build with yet: " + (p.Commands.Count > 0 ? $"none of the project's allowed commands ({string.Join(", ", p.Commands)}) is known to build or test it. Name" : "name")
              + " the commands in the project's settings, under “Build and test with”, or type /project check <command>, e.g. /project check dotnet build. /project check found takes those the project's files suggest";

    /// <summary>Whether a command runs tests, also as an option: “node --test”.</summary>
    public static bool DoesTest(string command)
        => PlainCommand.Split(command) is var args && args.Exists(a => Word().Matches(a).Any(m => Tests.Contains(m.Value))) && !args.Exists(Others.Contains);

    private static bool DoesBuild(string command)
    {
        // What follows an option is a value of it, such as a path.
        var args = PlainCommand.Split(command).TakeWhile(a => !a.StartsWith('-')).ToList();
        // A path may have any word in it: “dotnet build src/New.App” makes nothing new.
        return args.Exists(a => Word().Matches(a).Any(m => Builds.Contains(m.Value))) && !args.Exists(a => a.Split(':', '-').Any(Others.Contains));
    }
}
