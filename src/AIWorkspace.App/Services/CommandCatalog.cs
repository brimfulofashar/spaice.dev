namespace AIWorkspace.App.Services;

/// <summary>A command Claude Code may be allowed to run, with what allowing it means.</summary>
/// <param name="Group">The tool it belongs to, for grouping the tick boxes.</param>
/// <param name="Popular">Whether it is offered as a tick box (the others are only suggested while typing).</param>
public sealed record KnownCommand(string Command, string Group, string Tip, bool Popular = false);

/// <summary>
/// Commands people commonly let Claude Code run: the popular ones as tick boxes, all of them as suggestions while a
/// command is typed. A project's commands are one per line; each allows that command with any arguments.
/// </summary>
public static class CommandCatalog
{
    public static readonly IReadOnlyList<KnownCommand> All =
    [
        new("dotnet build", ".NET", "Compile the solution to check that it builds.", true),
        new("dotnet test", ".NET", "Run the solution's tests.", true),
        new("dotnet run", ".NET", "Run the app. It runs the solution's own code, with your permissions.", true),
        new("dotnet restore", ".NET", "Download the NuGet packages the projects reference.", true),
        new("dotnet format", ".NET", "Reformat the code to the solution's style rules. It edits files.", true),
        new("dotnet add package", ".NET", "Add a NuGet package to a project, downloading it."),
        new("dotnet new", ".NET", "Create projects and files from templates."),
        new("dotnet clean", ".NET", "Delete the build output."),

        new("npm install", "Node", "Install the packages in package.json, or add new ones. Package install scripts run with your permissions.", true),
        new("npm test", "Node", "Run the package's test script.", true),
        new("npm run build", "Node", "Run the package's build script.", true),
        new("npm run lint", "Node", "Run the package's lint script.", true),
        new("npm run dev", "Node", "Start the development server. It keeps running until stopped."),
        new("npm ci", "Node", "Install exactly the packages in package-lock.json."),
        new("npx", "Node", "Run any package's command-line tool, downloading it if needed. Broad: allows any npm tool."),
        new("yarn", "Node", "Yarn: install packages and run scripts."),
        new("pnpm", "Node", "pnpm: install packages and run scripts."),
        new("node", "Node", "Run JavaScript files. Broad: it can run any script."),

        new("pytest", "Python", "Run the Python tests.", true),
        new("pip install", "Python", "Install Python packages, downloading them. Install scripts run with your permissions.", true),
        new("python", "Python", "Run Python scripts. Broad: it can run any code.", true),
        new("ruff", "Python", "Lint and format Python code."),
        new("mypy", "Python", "Type-check Python code."),
        new("uv", "Python", "uv: manage the environment, packages and scripts."),

        new("git status", "Git", "See which files changed. Read only.", true),
        new("git diff", "Git", "See what changed in files. Read only.", true),
        new("git log", "Git", "Read the commit history. Read only.", true),
        new("git show", "Git", "Show a commit or a file at a commit. Read only."),
        new("git blame", "Git", "See who last changed each line. Read only."),

        new("cargo build", "Other", "Compile a Rust project.", true),
        new("cargo test", "Other", "Run a Rust project's tests.", true),
        new("go build", "Other", "Compile a Go project.", true),
        new("go test", "Other", "Run a Go project's tests.", true),
        new("make", "Other", "Run the Makefile's targets. They can run any command the Makefile lists.", true),
        new("cargo clippy", "Other", "Lint a Rust project."),
        new("go vet", "Other", "Check a Go project for likely mistakes."),
        new("mvn", "Other", "Maven: build and test a Java project."),
        new("gradle", "Other", "Gradle: build and test a JVM project."),
        new("docker build", "Other", "Build a Docker image."),
    ];

    /// <summary>The tick boxes, by tool, in order.</summary>
    public static IEnumerable<IGrouping<string, KnownCommand>> PopularGroups => All.Where(c => c.Popular).GroupBy(c => c.Group);

    public static string? TipOf(string command) => All.FirstOrDefault(c => c.Command == command)?.Tip;

    /// <summary>The commands in the field: one per line, trimmed, without empty lines.</summary>
    public static List<string> Lines(string? text)
        => (text ?? "").Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    /// <summary>The field with a command added (at the end) or removed.</summary>
    public static string With(string? text, string command, bool on)
    {
        var lines = Lines(text);
        lines.RemoveAll(l => l == command);
        if (on) lines.Add(command);
        return string.Join('\n', lines);
    }

    /// <summary>The line being typed: the last one.</summary>
    private static string Typing(string? text) => (text ?? "").Replace("\r\n", "\n").Split('\n')[^1].TrimStart();

    /// <summary>
    /// Suggestions for the line being typed: known commands starting with it, then those containing it, leaving
    /// out the ones the field already has. None while the line is empty or is already a known command.
    /// </summary>
    public static List<string> Suggest(string? text)
    {
        var typed = Typing(text);
        if (typed.Length == 0) return [];
        var have = Lines(text).SkipLast(1).ToHashSet();
        var fits = All.Select(c => c.Command).Where(c => !have.Contains(c) && c != typed.TrimEnd()).ToList();
        return fits.Where(c => c.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .Concat(fits.Where(c => !c.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && c.Contains(typed.Trim(), StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>The field with the line being typed replaced by the picked command.</summary>
    public static string Complete(string? text, string command)
    {
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        lines[^1] = command;
        return string.Join('\n', lines);
    }
}
