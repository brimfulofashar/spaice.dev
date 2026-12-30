using System.Text.Json;

namespace AIWorkspace.App.Services;

/// <summary>
/// Runs a prompt with Claude Code's command-line program, non-interactively (<c>claude -p</c>) in the solution folder,
/// reading its stream of JSON events. Nobody can answer a permission prompt there, so it runs with
/// <c>--permission-mode acceptEdits</c> (file edits allowed) plus the project's allowed commands; anything else is refused.
/// </summary>
public sealed class ClaudeCodeAgent : CliAgent
{
    protected override string Name => "Claude Code";

    protected override string NotFound => "Claude Code was not found: there is no `claude` on PATH and no copy in the Claude desktop app's data folder.";

    protected override string? FindProgram() => Locate();

    protected override List<string> CommandLine(AgentRequest request, Func<string, string, string> file) => Arguments(request);

    protected override Func<string, IEnumerable<AgentEvent>> Reader() => Parse;

    /// <summary>The desktop app signs its copy in for its own sessions only: on its own it needs signing in once.</summary>
    protected override string Explain(string why, string program)
        => why.Contains("/login", StringComparison.Ordinal) || why.Contains("Not logged in", StringComparison.OrdinalIgnoreCase)
            ? why + $"\nClaude Code isn't signed in for use outside the Claude desktop app. In a terminal, run \"{program}\", type /login and sign in, then send the prompt again."
            : why;

    /// <summary>The program: <c>claude</c> on PATH, else the newest copy bundled with the Claude desktop app.</summary>
    public static string? Locate() => OnPath(OperatingSystem.IsWindows() ? ["claude.exe", "claude.cmd"] : ["claude"]) ?? DesktopAppCopy();

    /// <summary>
    /// The Claude desktop app keeps its own copy of Claude Code under %LOCALAPPDATA%\Claude-Data\…\claude-code\&lt;version&gt;\…\claude.exe.
    /// Its place changes as the desktop app updates, so it is looked up again each time.
    /// </summary>
    public static string? DesktopAppCopy()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
        if (!Directory.Exists(root)) return null;
        var found = new List<(Version Version, string Path)>();
        foreach (var codeDir in SafeDirs(root).SelectMany(d => SafeDirs(d).Where(x => Path.GetFileName(x) == "claude-code")))
            foreach (var versionDir in SafeDirs(codeDir))
                if (Version.TryParse(Path.GetFileName(versionDir), out var v))
                    foreach (var build in SafeDirs(versionDir).Prepend(versionDir))
                        if (Path.Combine(build, "claude.exe") is var exe && File.Exists(exe))
                            found.Add((v, exe));
        return found.OrderByDescending(f => f.Version).Select(f => f.Path).FirstOrDefault();
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The command line for a request, without the program and the prompt (which goes in on standard input).</summary>
    public static List<string> Arguments(AgentRequest request)
    {
        var args = new List<string> { "-p", "--output-format", "stream-json", "--verbose" };
        if (request.Mode == AgentMode.Edit)
        {
            args.AddRange(["--permission-mode", "acceptEdits"]);
            var allowed = request.Commands.Select(c => c.Trim()).Where(c => c.Length > 0).Select(c => $"Bash({c}:*)").ToList();
            if (allowed.Count > 0) args.AddRange(["--allowedTools", string.Join(' ', allowed)]);
        }
        else
        {
            // Reading only: every tool that is not listed is refused without asking, and nothing of the run is kept unless asked.
            args.AddRange(["--permission-mode", "dontAsk", "--allowedTools", "Read Glob Grep"]);
            if (!request.Keep) args.Add("--no-session-persistence");
        }
        // It may read what is in these, and in the mode that accepts edits change it: reading only keeps to the tools above.
        if (request.Others.Count > 0) args.AddRange(["--add-dir", .. request.Others]);
        if (request.Model is { Length: > 0 } model) args.AddRange(["--model", model]);
        if (request.Effort is { Length: > 0 } effort) args.AddRange(["--effort", effort]);
        if (request.System is { Length: > 0 } system) args.AddRange(["--append-system-prompt", system]);
        if (request.Schema is { Length: > 0 } schema) args.AddRange(["--json-schema", schema]);
        if (request.Session is { Length: > 0 } session)
        {
            args.AddRange(["--resume", session]);
            if (request.Fork) args.Add("--fork-session");
        }
        return args;
    }

    /// <summary>
    /// The events in one line of Claude Code's stream-json output: its session id, what it said, the tools it used,
    /// and its final result ("result", or "failed" with the reason).
    /// </summary>
    public static IEnumerable<AgentEvent> Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return [];
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { return []; }
        using (doc)
        {
            var root = doc.RootElement;
            var events = new List<AgentEvent>();
            var type = Str(root, "type");
            if (type == "system" && Str(root, "subtype") == "init")
            {
                if (Str(root, "session_id") is { } sid) events.Add(new("session", sid));
                // The slash commands it has (built in, the project's and the user's), for passing them through from the prompt.
                if (root.TryGetProperty("slash_commands", out var sc) && sc.ValueKind == JsonValueKind.Array)
                    events.Add(new("commands", string.Join("\n", sc.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()))));
            }
            else if (type == "assistant" && root.TryGetProperty("message", out var message)
                     && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (Str(block, "type") == "text" && Str(block, "text") is { Length: > 0 } text)
                        events.Add(new("text", text));
                    else if (Str(block, "type") == "tool_use")
                        events.Add(new("tool", DescribeTool(Str(block, "name") ?? "a tool", block.TryGetProperty("input", out var i) ? i : default)));
                }
            }
            else if (type == "result")
            {
                var isError = root.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True;
                var result = Str(root, "result");
                if (Str(root, "session_id") is { } rs) events.Add(new("session", rs));
                // With --json-schema, the answer that follows it.
                if (root.TryGetProperty("structured_output", out var so) && so.ValueKind == JsonValueKind.Object)
                    events.Add(new("structured", so.GetRawText()));
                events.Add(isError || Str(root, "subtype") is { } st && st != "success"
                    ? new("failed", result ?? $"Claude Code stopped: {Str(root, "subtype")}")
                    : new("result", result ?? ""));
            }
            return events;
        }
    }

    /// <summary>A tool use in a few words: "Edit app/index.html", "Bash: dotnet build".</summary>
    private static string DescribeTool(string name, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return name;
        var detail = Str(input, "file_path") ?? Str(input, "path") ?? Str(input, "command") ?? Str(input, "pattern") ?? Str(input, "url");
        return detail is null ? name : name is "Bash" or "PowerShell" ? $"{name}: {detail}" : $"{name} {detail}";
    }
}
