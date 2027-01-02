using spaice.dev.App.Base;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace spaice.dev.App.Agents;

/// <summary>What the agent may do: change the solution's files (and run the project's allowed commands), or only read it.</summary>
public enum AgentMode { Edit, ReadOnly }

/// <param name="Folder">The solution folder it works in.</param>
/// <param name="Session">The session to continue, so it sees the task's earlier prompts; null starts one.</param>
/// <param name="Commands">Shell commands it may run, such as "dotnet build" (with any arguments).</param>
/// <param name="System">What it should know before it starts, and how to reply.</param>
/// <param name="Fork">Leave <paramref name="Session"/> as it was: continue a copy of it, or start afresh where the agent can't copy one.</param>
/// <param name="Schema">A JSON schema its final answer must follow.</param>
/// <param name="Model">The model to use; null for the agent's own default.</param>
/// <param name="Effort">How hard it thinks ("low", "high"…); null for the agent's own default.</param>
/// <param name="Read">Another folder it may read.</param>
/// <param name="Also">Another folder it may change files in, when it may in its own.</param>
/// <param name="Beside">One more folder it may read, which its prompt tells it of.</param>
/// <param name="Keep">Keep the session of a run that only reads, so that a later one can continue it; one that edits is always kept.</param>
/// <param name="Home">The app's own data folder, for an agent whose sessions nobody else keeps.</param>
/// <param name="Rules">How the project is worked on (see <see cref="Model.Ways"/>): told with every prompt, also of a session that carries on.</param>
public sealed record AgentRequest(string Folder, string Prompt, string? Session, IReadOnlyList<string> Commands, AgentMode Mode,
    string? System = null, bool Fork = false, string? Schema = null, string? Model = null, string? Effort = null, string? Read = null, bool Keep = false, string? Also = null,
    string? Beside = null, string? Home = null, string? Rules = null)
{
    /// <summary>All it is told beside the prompt; null when there is nothing.</summary>
    public string? Told => string.Join("\n\n", new[] { System, Rules }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } told ? told : null;

    /// <summary>The folders besides its own that it is told of: those to read, and the one it may change too.</summary>
    public IReadOnlyList<string> Others => new[] { Read, Beside, Mode == AgentMode.Edit ? Also : null }.Where(x => x is { Length: > 0 }).ToList()!;
}

/// <summary>
/// Something the agent did while it worked: "session" (its id), "text" (what it said), "tool" (a tool it used) or
/// "commands" (its slash commands, one per line). spaice's own agent also gives "model" (which one works) and "note"
/// (what spaice does for it). An agent's reader also gives, for <see cref="CliAgent"/> only,
/// "result" (its final reply), "structured" (the answer that follows the schema), "failed" (why the run failed) and
/// "trouble" (an error it may get over: the reason only if the run then fails).
/// </summary>
public sealed record AgentEvent(string Kind, string Text);

/// <param name="Reply">Its final reply.</param>
/// <param name="Error">Why the run failed, when it did.</param>
public sealed record AgentResult(string? Session, string? Reply, string? Error);

/// <summary>Runs prompts. The app uses a coding agent's CLI, or its own agent for local models; tests use a stand-in.</summary>
public interface IAgent
{
    Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel);
}

/// <summary>A coding agent a project can use.</summary>
/// <param name="Name">What it is called; one for local models goes by the model's name where that is known (see <see cref="Roles.Called"/>).</param>
/// <param name="Id">What the project's data and /project agent call it.</param>
/// <param name="Models">Models to offer; any other name can be typed.</param>
/// <param name="Efforts">The effort levels it takes, lowest first. Which of them work depends on the model.</param>
/// <param name="CommandsNote">What the project's list of allowed commands means to it.</param>
/// <param name="Setup">How to get it, for when it isn't found.</param>
/// <param name="SlashCommands">Whether a prompt can be one of its slash commands.</param>
public sealed record AgentInfo(string Id, string Name, IReadOnlyList<string> Models, IReadOnlyList<string> Efforts,
    string CommandsNote, string Setup, bool SlashCommands, Func<string?> Locate, Func<IAgent> Create)
{
    /// <summary>What it is called within a sentence, where that differs.</summary>
    public string InText { get => field ?? Name; init; }

    /// <summary>The server its models run on, for spaice's own agent; null for one that is a program of its own.</summary>
    public Func<Lemonade>? Server { get; init; }

    /// <summary>Finds out which models there are to offer now, for an agent with a <see cref="Server"/>.</summary>
    public Task LookUp() => Server?.Invoke().LookUp() ?? Task.CompletedTask;

    /// <summary>Models to offer; any other name can be typed.</summary>
    public IReadOnlyList<string> Models { get => Server?.Invoke().Offered ?? field; init; } = Models;

    /// <summary>What to do when it isn't on this computer; null when it is.</summary>
    public string? Missing => Locate() is null ? $"{(Server is null ? Name : "Lemonade")} wasn't found on this computer. {Setup}" : null;

    /// <summary>Slash commands to offer for an agent that doesn't list its own as it starts; null when it does. It may have others.</summary>
    public IReadOnlyList<string>? OfferedCommands { get; init; }

    /// <summary>Why one of its slash commands can't be used from here, with what to do instead; null when it can be sent.</summary>
    public Func<string, string?> NotFromHere { get; init; } = _ => null;
}

/// <summary>The coding agents there is an adapter for.</summary>
public static partial class AgentCatalog
{
    public static readonly AgentInfo Claude = new("claude", "Claude Code",
        ["fable", "opus", "sonnet", "haiku"], ["low", "medium", "high", "xhigh", "max"],
        "Each allows that command with any arguments. Claude Code may always edit the solution's files; any other command is refused.",
        "Install Claude Code or the Claude desktop app, then run claude in a terminal once to sign in.",
        SlashCommands: true, ClaudeCodeAgent.Locate, () => new ClaudeCodeAgent());

    public static readonly AgentInfo Codex = new("codex", "Codex",
        ["gpt-6.3-astra", "gpt-6.2-sol", "gpt-6.1-terra", "gpt-6-luna"], ["low", "medium", "high", "xhigh", "max", "ultra"],
        "Codex is told to run only these, but doesn't enforce it: what holds it back is its own sandbox, where commands can only change files in the solution's folder and can't use the network.",
        "Install the Codex CLI, then run codex in a terminal once to sign in.",
        SlashCommands: false, CodexAgent.Locate, () => new CodexAgent());

    public static readonly AgentInfo Antigravity = new("antigravity", "Antigravity",
        ["gemini-4-neon", "gemini-4-carbon", "gemini-helium", "gemini-4-hydrogen"], ["low", "medium", "high", "xhigh", "max"],
        "Each allows that command with plain arguments. Antigravity may always edit the solution's files; other commands are refused, unless your own Antigravity settings allow them or its sandbox runs them.",
        "Install the Antigravity CLI, then run agy in a terminal once to sign in.",
        SlashCommands: true, AntigravityAgent.Locate, () => new AntigravityAgent())
    {
        OfferedCommands = AntigravityAgent.TaskCommands,
        NotFromHere = AntigravityAgent.NotFromHere,
    };

    /// <summary>spaice itself, with a model that Lemonade runs.</summary>
    public static readonly AgentInfo Local = new("local", "Local model", [], [],
        "Each allows that command with any arguments. The model may always edit the solution's files; any other command is refused, and it can reach nothing outside the task's folder. Lemonade runs the model, and spaice itself does the agent's part. This is new: look at its work closely.",
        "Install Lemonade (lemonade-server.ai) and start it, then download a model in it that is marked for tool calling, such as Qwen4-35B-A3B-GGUF.",
        SlashCommands: false, () => Lemonade.Here.Locate(), () => new LocalAgent(Lemonade.Here))
    {
        InText = "the local model",
        Server = () => Lemonade.Here,
    };

    public static readonly IReadOnlyList<AgentInfo> All = [Claude, Codex, Antigravity, Local];

    /// <summary>The agent with this id; Claude Code when there is none, as for the data from before there was a choice.</summary>
    public static AgentInfo Of(string? id) => All.FirstOrDefault(a => a.Id == id) ?? Claude;

    /// <summary>The agent someone means by "codex", "Claude Code", "agy" or "local"; null when it is none of them.</summary>
    public static AgentInfo? Find(string text)
    {
        text = text.Trim();
        if (text.Equals("agy", StringComparison.OrdinalIgnoreCase)) return Antigravity;
        return All.FirstOrDefault(a => a.Id.Equals(text, StringComparison.OrdinalIgnoreCase) || a.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether this can be a model's name. It goes on a command line, which for an agent installed with npm on Windows
    /// is a .cmd file's: so only the characters models' names are made of.
    /// </summary>
    public static bool IsModelName(string text) => ModelName().IsMatch(text);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/@\[\]-]*\z")]
    private static partial Regex ModelName();
}

/// <summary>
/// Runs a prompt with a coding agent's command-line program, non-interactively in the solution folder, reading its
/// output as one JSON event per line. The prompt goes in on standard input, never on the command line.
/// </summary>
public abstract class CliAgent : IAgent
{
    /// <summary>The agent's name, for messages.</summary>
    protected abstract string Name { get; }

    protected abstract string? FindProgram();

    protected abstract string NotFound { get; }

    /// <summary>The command line, without the program.</summary>
    /// <param name="request">What is asked.</param>
    /// <param name="file">Writes a file the command line can name, deleted after the run: (file name, text) → its path.</param>
    protected abstract List<string> CommandLine(AgentRequest request, Func<string, string, string> file);

    /// <summary>What goes in on standard input.</summary>
    protected virtual string Input(AgentRequest request) => request.Prompt;

    /// <summary>A reader for one run: the events in each line of the program's output.</summary>
    protected abstract Func<string, IEnumerable<AgentEvent>> Reader();

    /// <summary>Why a run failed, with what to do about it when that is known.</summary>
    protected virtual string Explain(string why, string program) => why;

    public async Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        var program = FindProgram();
        if (program is null) return new(request.Session, null, NotFound);

        string? files = null;
        try
        {
            // What a .cmd file made by npm starts is started without it: see CommandShim.
            var behind = CommandShim.IsScript(program) ? CommandShim.Behind(program, () => OnPath(["node.exe"])) : null;
            var start = new ProcessStartInfo(behind?.Program ?? program)
            {
                WorkingDirectory = request.Folder,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            var args = CommandLine(request, (name, text) =>
            {
                files ??= Directory.CreateTempSubdirectory("spaice-").FullName;
                var path = Path.Combine(files, name);
                File.WriteAllText(path, text);
                return path;
            });
            // Cut off, it would work without knowing what was asked of it, or its session: better not at all.
            if (behind is null && CommandShim.IsScript(program) && !CommandShim.CanTake(program, args))
                return new(request.Session, null, $"{Name} wasn't started: {program} is a script that spaice doesn't know, and Windows would cut off what {Name} has to be told. Install {Name} with its own installer or with npm, so that spaice can start the program itself.");
            foreach (var a in (behind?.First ?? []).Concat(args)) start.ArgumentList.Add(a);
            return await Run(start, program, request, onEvent, cancel);
        }
        finally
        {
            try { if (files is not null) Directory.Delete(files, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the system clears its temporary files */ }
        }
    }

    private async Task<AgentResult> Run(ProcessStartInfo start, string program, AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Exception e) { return new(request.Session, null, $"{Name} could not be started ({start.FileName}): {e.Message}"); }

        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var session = request.Session;
        string? reply = null, structured = null, failure = null, trouble = null;
        using var stop = cancel.Register(() => { try { process.Kill(entireProcessTree: true); } catch { /* already gone */ } });
        var input = Send(process, Input(request));
        var read = Reader();
        // Stopping kills the program, which ends its output: no need to cancel the reading as well.
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            foreach (var e in read(line))
            {
                switch (e.Kind)
                {
                    case "session": session = e.Text; break;
                    case "result": reply = e.Text; break;
                    case "structured": structured = e.Text; break;
                    case "failed": failure = e.Text; break;
                    case "trouble": trouble = e.Text; break;
                }
                if (e.Kind == "tool") onEvent(e with { Text = Within(request.Folder, e.Text) });
                else if (e.Kind is "session" or "text" or "commands") onEvent(e);
            }
        }
        await input;
        await process.WaitForExitAsync(CancellationToken.None);
        var stderr = await errors;
        if (cancel.IsCancellationRequested) return new(session, reply, "Stopped.");
        if (failure is not null || process.ExitCode != 0)
        {
            var why = failure ?? trouble ?? (stderr.Trim() is { Length: > 0 } s ? s : $"{Name} stopped with exit code {process.ExitCode}.");
            return new(session, reply, Explain(why, program));
        }
        return new(session, structured ?? reply, null);
    }

    /// <summary>The text with paths in the folder starting there: the folder of a task has a long path that says nothing.</summary>
    /// <param name="as">What to put in its place: nothing, for the folder it works in.</param>
    public static string Within(string folder, string text, string @as = "")
    {
        var root = Path.TrimEndingDirectorySeparator(folder);
        var how = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var r in new[] { root, root.Replace('\\', '/') }.Distinct())
            text = text.Replace(r + "\\", @as, how).Replace(r + "/", @as, how);
        return text;
    }

    /// <summary>Writes the prompt while the output is read, so neither side waits for the other.</summary>
    private static async Task Send(Process process, string text)
    {
        try
        {
            await using var input = process.StandardInput;
            await input.WriteAsync(text);
        }
        catch (IOException) { /* it ended without reading it all: its exit code and messages say why */ }
    }

    /// <summary>The first of these programs in a folder on PATH, or in one of the other folders.</summary>
    public static string? OnPath(string[] names, params string?[] otherFolders)
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var dir in folders.Concat(otherFolders.OfType<string>()))
            foreach (var name in names)
            {
                try
                {
                    var path = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { /* a malformed PATH entry */ }
            }
        return null;
    }

    /// <summary>A folder under one of the user's own, or null where there is none.</summary>
    protected static string? Under(Environment.SpecialFolder folder, params string[] parts)
        => Environment.GetFolderPath(folder) is { Length: > 0 } root ? Path.Combine([root, .. parts]) : null;

    /// <summary>
    /// The prompt for an agent that takes no system prompt: a new session starts with what it should know. One that
    /// carries on has been told already, and hears again only how the project is worked on: that may have changed since,
    /// and counts for every prompt. An agent's own command is left as it is.
    /// </summary>
    protected static string WithBrief(AgentRequest request, bool fresh, string? more = null)
    {
        var brief = string.Join("\n\n", new[] { request.Told, more }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (fresh) return brief.Length > 0 ? $"{brief}\n\n---\n\n{request.Prompt}" : request.Prompt;
        return request.Rules is { Length: > 0 } rules && !request.Prompt.StartsWith('/') ? $"{request.Prompt}\n\n---\n\n{rules}" : request.Prompt;
    }

    /// <summary>A line of output as JSON; null when it isn't an object.</summary>
    protected static JsonDocument? Json(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc;
            doc.Dispose();
        }
        catch (JsonException) { }
        return null;
    }

    protected static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    protected static JsonElement Obj(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
}
