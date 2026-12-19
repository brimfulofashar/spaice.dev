using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AIWorkspace.App.Services;

/// <summary>What Claude Code may do: change the solution's files (and run the project's allowed commands), or only read it.</summary>
public enum AgentMode { Edit, ReadOnly }

/// <param name="Folder">The solution folder it works in.</param>
/// <param name="Session">The session to continue, so it sees the task's earlier prompts; null starts one.</param>
/// <param name="Commands">Shell commands it may run, such as "dotnet build" (with any arguments).</param>
/// <param name="System">Added to its system prompt: what it should know before it starts, and how to reply.</param>
/// <param name="Fork">Continue a copy of <paramref name="Session"/>, leaving the session itself as it was.</param>
/// <param name="Schema">A JSON schema its final answer must follow.</param>
public sealed record AgentRequest(string Folder, string Prompt, string? Session, IReadOnlyList<string> Commands, AgentMode Mode,
    string? System = null, bool Fork = false, string? Schema = null);

/// <summary>
/// Something Claude Code did while it worked: "session" (its id), "text" (what it said), "tool" (a tool it used) or
/// "commands" (its slash commands, one per line).
/// </summary>
public sealed record AgentEvent(string Kind, string Text);

/// <param name="Reply">Its final reply.</param>
/// <param name="Error">Why the run failed, when it did.</param>
public sealed record AgentResult(string? Session, string? Reply, string? Error);

/// <summary>Runs prompts. The app uses Claude Code's CLI; tests use a stand-in.</summary>
public interface IAgent
{
    Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel);
}

/// <summary>
/// Runs a prompt with Claude Code's command-line program, non-interactively (<c>claude -p</c>) in the solution folder,
/// reading its stream of JSON events. Nobody can answer a permission prompt there, so it runs with
/// <c>--permission-mode acceptEdits</c> (file edits allowed) plus the project's allowed commands; anything else is refused.
/// </summary>
public sealed class ClaudeCodeAgent : IAgent
{
    /// <summary>The program: <c>claude</c> on PATH, else the newest copy bundled with the Claude desktop app.</summary>
    public static string? Locate()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : ["claude"])
            {
                try
                {
                    var path = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { /* a malformed PATH entry */ }
            }
        return DesktopAppCopy();
    }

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
            // Reading only: every tool that is not listed is refused without asking, and nothing of the run is kept.
            args.AddRange(["--permission-mode", "dontAsk", "--allowedTools", "Read Glob Grep", "--no-session-persistence"]);
        }
        if (request.System is { Length: > 0 } system) args.AddRange(["--append-system-prompt", system]);
        if (request.Schema is { Length: > 0 } schema) args.AddRange(["--json-schema", schema]);
        if (request.Session is { Length: > 0 } session)
        {
            args.AddRange(["--resume", session]);
            if (request.Fork) args.Add("--fork-session");
        }
        return args;
    }

    public async Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        var program = Locate();
        if (program is null)
            return new(request.Session, null, "Claude Code was not found: there is no `claude` on PATH and no copy in the Claude desktop app's data folder.");

        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = request.Folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in Arguments(request)) start.ArgumentList.Add(a);

        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Exception e) { return new(request.Session, null, $"Claude Code could not be started ({program}): {e.Message}"); }

        await using (var input = process.StandardInput)
        {
            input.NewLine = "\n";
            await input.WriteAsync(request.Prompt);
        }

        var errors = process.StandardError.ReadToEndAsync(cancel);
        var session = request.Session;
        string? reply = null, structured = null, failure = null;
        using var stop = cancel.Register(() => { try { process.Kill(entireProcessTree: true); } catch { /* already gone */ } });
        while (await process.StandardOutput.ReadLineAsync(cancel) is { } line)
        {
            foreach (var e in Parse(line))
            {
                switch (e.Kind)
                {
                    case "session": session = e.Text; break;
                    case "result": reply = e.Text; break;
                    case "structured": structured = e.Text; break;
                    case "failed": failure = e.Text; break;
                }
                if (e.Kind is "session" or "text" or "tool" or "commands") onEvent(e);
            }
        }
        await process.WaitForExitAsync(CancellationToken.None);
        var stderr = await errors;
        if (cancel.IsCancellationRequested) return new(session, reply, "Stopped.");
        if (failure is not null || process.ExitCode != 0)
        {
            var why = failure ?? (stderr.Trim() is { Length: > 0 } s ? s : $"Claude Code stopped with exit code {process.ExitCode}.");
            // The desktop app signs its copy in for its own sessions only: on its own it needs signing in once.
            if (why.Contains("/login", StringComparison.Ordinal) || why.Contains("Not logged in", StringComparison.OrdinalIgnoreCase))
                why += $"\nClaude Code isn't signed in for use outside the Claude desktop app. In a terminal, run \"{program}\", type /login and sign in, then send the prompt again.";
            return new(session, reply, why);
        }
        return new(session, structured ?? reply, null);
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

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
