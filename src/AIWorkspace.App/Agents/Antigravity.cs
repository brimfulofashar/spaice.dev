using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIWorkspace.App.Agents;

/// <summary>
/// Runs a prompt with Google's Antigravity CLI (<c>agy</c>), over its streaming JSON input and output. Nobody can
/// answer a permission prompt there, so what would ask is refused: it accepts file edits in the solution's folder and
/// runs the project's allowed commands, given as rules in settings made for the run.
/// </summary>
public sealed class AntigravityAgent : CliAgent
{
    protected override string Name => "Antigravity";

    protected override string NotFound => "Antigravity was not found: there is no `agy` on PATH. " + AgentCatalog.Antigravity.Setup;

    protected override string? FindProgram() => Locate();

    /// <summary>The program: <c>agy</c> on PATH, or where its installer puts it (PATH is read when the app starts).</summary>
    public static string? Locate() => OnPath(OperatingSystem.IsWindows() ? ["agy.exe", "agy.cmd"] : ["agy"],
        OperatingSystem.IsWindows() ? Under(Environment.SpecialFolder.LocalApplicationData, "agy", "bin") : Under(Environment.SpecialFolder.UserProfile, ".local", "bin"));

    protected override List<string> CommandLine(AgentRequest request, Func<string, string, string> file)
        => Arguments(request, file("settings.json", Settings(request, OwnSettings(), OperatingSystem.IsWindows())),
            request.Schema is { Length: > 0 } schema ? file("schema.json", schema) : null);

    /// <summary>
    /// The command line for a request, without the program. The mode is always given: left out, it can be "auto", which
    /// decides for itself which commands are safe. It can't copy a session here, so a fork starts afresh.
    /// </summary>
    /// <param name="request">What is asked.</param>
    /// <param name="settingsFile">The settings for this run (see <see cref="Settings"/>).</param>
    /// <param name="schemaFile">The file holding its schema.</param>
    public static List<string> Arguments(AgentRequest request, string settingsFile, string? schemaFile)
    {
        var args = new List<string> { "--input-format", "stream-json", "--output-format", "stream-json", "--mode", "accept-edits", "--settings", settingsFile };
        foreach (var other in request.Others) args.AddRange(["--add-dir", other]);
        if (request.Model is { Length: > 0 } model) args.AddRange(["--model", model]);
        if (request.Effort is { Length: > 0 } effort) args.AddRange(["--effort", effort]);
        if (schemaFile is not null) args.AddRange(["--json-schema", schemaFile]);
        if (request.Session is { Length: > 0 } session && !request.Fork) args.AddRange(["--conversation", session]);
        return args;
    }

    /// <summary>The user's own settings file's text, or null.</summary>
    private static string? OwnSettings()
    {
        try { return File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity-cli", "settings.json")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Settings for one run: the project's commands allowed, or, when only reading, edits and commands denied (which
    /// wins over everything). They stand in for the user's own, whose deny and ask rules are kept.
    /// </summary>
    public static string Settings(AgentRequest request, string? own, bool windows)
    {
        List<string> deny = Rules(own, "deny"), ask = Rules(own, "ask"), allow = [];
        if (request.Mode == AgentMode.Edit)
            allow.AddRange(request.Commands.Select(c => c.Trim()).Where(c => c.Length > 0).Select(c => Rule(c, windows)));
        else
            deny.AddRange(["write_file(*)", "command(*)", "mcp(*)"]);
        static JsonArray List(List<string> rules) => new(rules.Distinct().Select(r => (JsonNode)r).ToArray());
        return new JsonObject
        {
            // Not looser than the user's own "strict", nor as loose as a setting that lets every command run.
            ["toolPermission"] = Own(own) is { } o && Str(o, "toolPermission") == "strict" ? "strict" : "request-review",
            ["permissions"] = new JsonObject { ["allow"] = List(allow), ["ask"] = List(ask), ["deny"] = List(deny) },
        }.ToJsonString();
    }

    /// <summary>
    /// The rule that allows a command with any arguments. In Windows' shells a rule must match the whole line, so there
    /// it is a pattern: the command, then only characters that can't start another command or expression.
    /// </summary>
    public static string Rule(string command, bool windows)
        => windows ? $"command(regex:{Regex.Escape(command).Replace("\\ ", " ")}( [A-Za-z0-9 _./\\\\:=,'\"+-]*)?)" : $"command({command})";

    private static List<string> Rules(string? settings, string kind)
    {
        return Own(settings) is { } own && Obj(own, "permissions") is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(kind, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
    }

    private static JsonElement? Own(string? settings)
    {
        if (settings is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(settings, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    // ---------- its slash commands ----------

    /// <summary>
    /// Its built-in slash commands that are work for a task. It doesn't list its commands when it runs, so these are the
    /// ones to offer; skills have commands too. Its /plan isn't here: spaice has its own.
    /// </summary>
    public static readonly IReadOnlyList<string> TaskCommands =
        ["agy-customizations", "antigravity-guide", "boost", "browser", "compact", "goal", "grill-me", "learn", "swarm", "teamwork"];

    /// <summary>
    /// The ones that open a screen of its own, change its settings or account, or leave the conversation (the task would
    /// lose it). A schedule needs it to keep running, and here it ends with the prompt.
    /// </summary>
    private static readonly HashSet<string> OwnScreen = new(StringComparer.OrdinalIgnoreCase)
    {
        "add-dir", "agents", "artifact", "branch", "changelog", "clear", "config", "context", "conversation", "copy", "credentials", "creds", "credits",
        "detach", "exit", "feedback", "fork", "help", "hooks", "keybindings", "logout", "mcp", "new", "open", "permissions", "plugin", "plugins", "projects",
        "quit", "quota", "record", "remote-control", "rename", "resume", "rewind", "schedule", "settings", "skills", "statusline", "switch", "tasks", "theme",
        "thinking", "title", "undo", "usage", "voice",
    };

    /// <summary>Why a command of Antigravity's can't be sent with a prompt, or null when it can.</summary>
    public static string? NotFromHere(string name)
        => name.ToLowerInvariant() is "model" or "effort" ? $"Antigravity's /{name} doesn't work from here: use /project {name.ToLowerInvariant()} <name | default>."
            : OwnScreen.Contains(name) ? $"Antigravity's /{name} only works in its own screen: run agy in a terminal and use it there."
            : null;

    protected override string Input(AgentRequest request) => InputFor(request);

    /// <summary>
    /// The prompt as its one message on standard input, after what it should know when the session is new. A slash command
    /// has to come first to be one, so there what it should know follows.
    /// </summary>
    public static string InputFor(AgentRequest request)
    {
        var fresh = request.Session is not { Length: > 0 } || request.Fork;
        var command = request.Prompt.Length > 1 && request.Prompt[0] == '/' && !char.IsWhiteSpace(request.Prompt[1]);
        return new JsonObject
        {
            ["event"] = "user",
            ["message"] = new JsonObject
            {
                ["content"] = fresh && command && request.System is { Length: > 0 } brief ? $"{request.Prompt}\n\n---\n\n{brief}" : WithBrief(request, fresh),
            },
        }.ToJsonString() + "\n";
    }

    protected override Func<string, IEnumerable<AgentEvent>> Reader() => new Stream().Read;

    protected override string Explain(string why, string program)
        => why.Contains("authentication required", StringComparison.OrdinalIgnoreCase)
            ? why + "\nAntigravity isn't signed in. In a terminal, run agy and sign in, then send the prompt again."
            : why.Contains("answered by the CLI itself", StringComparison.OrdinalIgnoreCase) ? "That command only works in Antigravity's own screen: run agy in a terminal and use it there."
            : why;

    /// <summary>
    /// Reads one run's output. What it says comes in pieces, by step: a step's text is given once, when it is done. The
    /// steps of the agents it starts itself, in conversations of their own, are left out.
    /// </summary>
    public sealed class Stream
    {
        private readonly Dictionary<int, StringBuilder> _said = [];
        private readonly HashSet<int> _tools = [];
        private string? _conversation;

        public IEnumerable<AgentEvent> Read(string line)
        {
            using var doc = Json(line);
            if (doc is null) return [];
            var root = doc.RootElement;
            var events = new List<AgentEvent>();
            switch (Str(root, "event"))
            {
                case "init" when Str(root, "conversation_id") is { Length: > 0 } id:
                    _conversation = id;
                    events.Add(new("session", id));
                    break;
                case "step_update":
                    Step(Obj(root, "step_update"), events);
                    break;
                case "result":
                    var result = Obj(root, "result");
                    if (Str(result, "status") is var status && status != "SUCCESS")
                    {
                        events.Add(new("failed", Str(result, "error") is { Length: > 0 } why ? why : $"Antigravity stopped: {status ?? "no status"}"));
                        break;
                    }
                    // Not from a failed run: one that never began can name a conversation that isn't the task's.
                    if (Str(result, "conversation_id") is { Length: > 0 } same) events.Add(new("session", same));
                    if (Obj(result, "structured_output") is { ValueKind: JsonValueKind.Object } answer) events.Add(new("structured", answer.GetRawText()));
                    events.Add(new("result", (Str(result, "response") ?? "").Trim()));
                    break;
            }
            return events;
        }

        private void Step(JsonElement step, List<AgentEvent> events)
        {
            if (step.ValueKind != JsonValueKind.Object) return;
            if (Str(step, "conversation_id") is { Length: > 0 } id && _conversation is not null && id != _conversation) return;
            var index = step.TryGetProperty("step_index", out var i) && i.TryGetInt32(out var n) ? n : -1;
            var done = Str(step, "state") == "DONE";
            switch (Str(step, "step_type"))
            {
                case "agent_response":
                    if (!_said.TryGetValue(index, out var said)) _said[index] = said = new StringBuilder();
                    said.Append(Str(step, "text_delta"));
                    if (!done) break;
                    _said.Remove(index);
                    if (said.ToString().Trim() is { Length: > 0 } text) events.Add(new("text", text));
                    break;
                case "tool":
                    var parameters = Obj(Obj(step, "tool_info"), "parameters");
                    if ((done || parameters.ValueKind == JsonValueKind.Object) && _tools.Add(index))
                        events.Add(new("tool", Describe(Str(step, "tool_name") ?? "a tool", parameters)));
                    break;
            }
        }

        /// <summary>A tool use in a few words: "write_to_file index.html", "run_command: dotnet build".</summary>
        private static string Describe(string name, JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object) return name;
            if (Str(parameters, "CommandLine") is { } command) return $"{name}: {command}";
            var detail = Str(parameters, "TargetFile") ?? Str(parameters, "AbsolutePath") ?? Str(parameters, "DirectoryPath") ?? Str(parameters, "Query")
                         ?? parameters.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => p.Value.GetString()).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(detail)) return name;
            detail = detail.Split('\n')[0].Trim();
            return $"{name} {(detail.Length > 160 ? detail[..159] + "…" : detail)}";
        }
    }
}
