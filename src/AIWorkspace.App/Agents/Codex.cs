using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIWorkspace.App.Agents;

/// <summary>
/// Runs a prompt with OpenAI's Codex CLI (<c>codex exec --json</c>). Nobody can answer an approval there, so it never
/// asks: commands run in Codex's own sandbox, which lets them change only the solution's folder (or nothing, when
/// only reading) and keeps them off the network. Codex has no per-run list of allowed commands, so it is told the project's.
/// </summary>
public sealed class CodexAgent : CliAgent
{
    protected override string Name => "Codex";

    protected override string NotFound => "Codex was not found: there is no `codex` on PATH. " + AgentCatalog.Codex.Setup;

    protected override string? FindProgram() => Locate();

    /// <summary>The program: <c>codex</c> on PATH, or where its installer or npm puts it (PATH is read when the app starts).</summary>
    public static string? Locate() => OnPath(OperatingSystem.IsWindows() ? ["codex.exe", "codex.cmd"] : ["codex"],
        Under(Environment.SpecialFolder.LocalApplicationData, "Programs", "OpenAI", "Codex", "bin"),
        OperatingSystem.IsWindows() ? Under(Environment.SpecialFolder.ApplicationData, "npm") : Under(Environment.SpecialFolder.UserProfile, ".local", "bin"));

    protected override List<string> CommandLine(AgentRequest request, Func<string, string, string> file)
        => Arguments(request, request.Schema is { Length: > 0 } schema ? file("schema.json", Strict(schema)) : null);

    /// <summary>The command line for a request, without the program and the prompt (which goes in on standard input: "-").</summary>
    /// <param name="request">What is asked.</param>
    /// <param name="schemaFile">The file holding its schema.</param>
    public static List<string> Arguments(AgentRequest request, string? schemaFile)
    {
        var edit = request.Mode == AgentMode.Edit;
        // The folder is a ChangeGraph repository, not always a git one. Values after -c that aren't TOML are taken as text.
        var args = new List<string> { "exec", "--json", "--skip-git-repo-check", "--sandbox", edit ? "workspace-write" : "read-only", "-c", "approval_policy=never" };
        // Its sandbox lets it read everywhere, but change files only in its own folder and those named here.
        if (edit && request.Also is { Length: > 0 } also) args.AddRange(["--add-dir", also]);
        if (request.Model is { Length: > 0 } model) args.AddRange(["--model", model]);
        if (request.Effort is { Length: > 0 } effort) args.AddRange(["-c", "model_reasoning_effort=" + effort]);
        if (schemaFile is not null) args.AddRange(["--output-schema", schemaFile]);
        if (!edit && !request.Keep) args.Add("--ephemeral");
        if (request.Session is { Length: > 0 } session) args.AddRange([request.Fork ? "fork" : "resume", session]);
        args.Add("-");
        return args;
    }

    protected override string Input(AgentRequest request) => InputFor(request);

    /// <summary>The prompt, after what Codex should know when the session is new. It reads files with commands, so reading is always allowed.</summary>
    public static string InputFor(AgentRequest request)
    {
        var allowed = request.Commands.Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var rule = request.Mode != AgentMode.Edit ? null
            : allowed.Count == 0 ? "Run no commands other than those that only read files."
            : "The commands you may run, with any arguments: " + string.Join("; ", allowed) + ". Run no others, except those that only read files.";
        return WithBrief(request, fresh: request.Session is not { Length: > 0 }, rule);
    }

    protected override Func<string, IEnumerable<AgentEvent>> Reader() => Parse;

    protected override string Explain(string why, string program)
        => why.Contains("401 Unauthorized", StringComparison.OrdinalIgnoreCase) || why.Contains("not logged in", StringComparison.OrdinalIgnoreCase) || why.Contains("codex login", StringComparison.OrdinalIgnoreCase)
            ? why + "\nCodex isn't signed in. In a terminal, run codex login, then send the prompt again."
            : why;

    /// <summary>
    /// The events in one line of Codex's JSON output. Its last message is its final reply, so each is given as both. An
    /// "error" may be one it gets over (it reconnects); a turn that failed is not.
    /// </summary>
    public static IEnumerable<AgentEvent> Parse(string line)
    {
        using var doc = Json(line);
        if (doc is null) return [];
        var root = doc.RootElement;
        var events = new List<AgentEvent>();
        switch (Str(root, "type"))
        {
            case "thread.started" when Str(root, "thread_id") is { } id:
                events.Add(new("session", id));
                break;
            case "turn.failed":
                events.Add(new("failed", Str(Obj(root, "error"), "message") ?? "Codex stopped: the turn failed."));
                break;
            case "error" when Str(root, "message") is { } message:
                events.Add(new("trouble", message));
                break;
            case "item.started" when Obj(root, "item") is var begun && Str(begun, "type") == "command_execution" && Str(begun, "command") is { } command:
                events.Add(new("tool", "Command: " + command));
                break;
            case "item.completed":
                var item = Obj(root, "item");
                switch (Str(item, "type"))
                {
                    case "agent_message" when Str(item, "text") is { Length: > 0 } text:
                        events.Add(new("text", text));
                        events.Add(new("result", text));
                        break;
                    case "file_change" when item.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array:
                        var failed = Str(item, "status") == "failed";
                        foreach (var c in changes.EnumerateArray())
                            if (Str(c, "path") is { } path)
                                events.Add(new("tool", (Str(c, "kind") switch { "add" => "Create ", "delete" => "Delete ", _ => "Edit " }) + path + (failed ? " (failed)" : "")));
                        break;
                    case "mcp_tool_call" when Str(item, "tool") is { } tool:
                        events.Add(new("tool", $"{Str(item, "server")} {tool}".Trim()));
                        break;
                    case "web_search":
                        events.Add(new("tool", ("Web search " + Str(item, "query")).Trim()));
                        break;
                }
                break;
        }
        return events;
    }

    /// <summary>
    /// A schema as OpenAI's structured answers need it: every object lists all its properties as required and allows no
    /// others. A property that was optional may be null instead.
    /// </summary>
    public static string Strict(string schema)
    {
        var root = JsonNode.Parse(schema)!;
        Tighten(root);
        return root.ToJsonString();

        static void Tighten(JsonNode? node)
        {
            if (node is not JsonObject o) return;
            if (o["properties"] is JsonObject properties)
            {
                var required = (o["required"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToHashSet() ?? [];
                foreach (var (name, value) in properties)
                {
                    Tighten(value);
                    if (!required.Contains(name) && value is JsonObject p && p["type"] is JsonValue type)
                        p["type"] = new JsonArray(type.GetValue<string>(), "null");
                }
                o["required"] = new JsonArray(properties.Select(p => (JsonNode)p.Key).ToArray());
                o["additionalProperties"] = false;
            }
            Tighten(o["items"]);
        }
    }
}
