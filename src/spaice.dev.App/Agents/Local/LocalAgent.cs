using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace spaice.dev.App.Agents;

/// <summary>
/// spaice's own agent, for models that run on the user's computer: no other program works for it. Microsoft's agent harness
/// does the working loop (ask the model, use the tools it wants, tell it what came of it) and brings the tools for files.
/// What it may reach, run and remember is decided here.
/// </summary>
public sealed partial class LocalAgent(Lemonade server) : IAgent
{
    /// <summary>The most times the model is asked in one run, and the most times it is told to go on when it breaks off.</summary>
    private const int MostSteps = 200, MostPushes = 3;

    /// <summary>The least room for a conversation, in tokens, that work on files makes sense with.</summary>
    private const int LeastRoom = 4_000;

    /// <summary>The most characters of the project's own rules that go along.</summary>
    private const int MostRules = 8_000;

    // Not on the window's thread: it reads and searches files.
    public Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
        => Task.Run(() => Run(request, onEvent, cancel), CancellationToken.None);

    private async Task<AgentResult> Run(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        var keeps = request.Mode == AgentMode.Edit || request.Keep;
        var talk = new KeptTalk(request);
        var id = keeps ? talk.Id : null;
        LocalModel model;
        try
        {
            model = await server.Ready(request.Model, name => onEvent(new("note", $"Lemonade loads {name}: this can take a few minutes.")), cancel);
        }
        catch (Exception e) { return new(request.Session, null, cancel.IsCancellationRequested ? "Stopped." : server.Problem(e).Message); }

        if (id is not null) onEvent(new("session", id));
        onEvent(new("model", model.Id));
        if (talk.IsLost) onEvent(new("tool", "The conversation so far isn't on this computer any more: start afresh"));
        var files = new AgentFiles(request);
        var history = new InMemoryChatHistoryProvider();
        AgentSession? session = null;
        var prompt = files.Named(request.Prompt);
        try
        {
            var context = model.Context ?? 32_768;
            var tools = new LocalTools(files, request, most: Math.Clamp(context, 8_000, 30_000), onEvent);
            var instructions = Instructions(request, files);
            // An answer may take a quarter of what the model can hold. A token is taken for four letters, and code has fewer to
            // each: hence a fifth less. What it is told and its tools' descriptions aren't in the conversation, but take room too.
            var answer = Math.Clamp(context / 4, 1_024, 16_384);
            var room = (int)((context - answer) * 0.8) - instructions.Length / 4 - 2_500;
            if (room < LeastRoom)
                throw new LemonadeException($"{model.Id} takes only {context:N0} tokens at once, which is too little to work on files here. Give it a larger context size (ctx_size) in Lemonade: 32768, or better 65536.");
            var agent = Harness(server.Client(model.Id), request, files, tools, history, instructions, answer, room);
            session = await agent.CreateSessionAsync(cancel);
            history.SetMessages(session, [.. talk.Messages]);

            var (reply, problem) = await Work(agent, session, prompt, tools, onEvent, cancel);
            if (problem is null && request.Schema is { Length: > 0 } schema && !Follows(reply, schema))
                (reply, problem) = await Answer(agent, session, schema, cancel);
            return new(id, reply.Length > 0 ? reply : null, problem);
        }
        catch (Exception e) { return new(id, null, cancel.IsCancellationRequested ? "Stopped." : server.Problem(e).Message); }
        finally
        {
            if (keeps)
            {
                var held = session is null ? talk.Messages : history.GetMessages(session);
                // Stopped before the first answer was there: what was asked is still part of the conversation.
                if (held.Count <= talk.Messages.Count) held = [.. talk.Messages, new ChatMessage(ChatRole.User, prompt)];
                talk.Save(held);
            }
        }
    }

    /// <summary>Microsoft's harness with only its loop, its file tools and its place for shortening: nobody is there to approve steps, and nothing is looked for or left outside the task's folder.</summary>
    private static AIAgent Harness(IChatClient client, AgentRequest request, AgentFiles files, LocalTools tools, ChatHistoryProvider history, string instructions, int answer, int room)
        => new HarnessAgent(new MendedMessages(client), new HarnessAgentOptions
        {
            Id = "spaice",
            HarnessInstructions = instructions,
            ChatOptions = new ChatOptions { Tools = tools.Own() },
            ChatHistoryProvider = history,
            MaxOutputTokens = answer,
            CompactionStrategy = new Shortening(room),
            MaximumIterationsPerRequest = MostSteps,
            FileAccessStore = files,
            FileAccessProviderOptions = new() { Instructions = FileRules(request.Mode), DisableWriteTools = request.Mode != AgentMode.Edit, DisableReadOnlyToolApproval = true, DisableWriteToolApproval = true },
            DisableToolAutoApproval = true,
            DisableApprovalNotRequiredFunctionBypassing = true,
            DisableApprovalResponseBinding = true,
            DisableFileMemory = true,
            DisableWebSearch = true,
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableAgentSkillsProvider = true,
            DisableOpenTelemetry = true,
        }).AsBuilder().Use(tools.Use).Build();

    // ---------- the run ----------

    /// <summary>Has the model work on a prompt until it is done; one that breaks off, as small models do, is told to go on a few times.</summary>
    private static async Task<(string Reply, string? Problem)> Work(AIAgent agent, AgentSession session, string prompt, LocalTools tools, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        var whole = new StringBuilder();
        for (var pushes = 0; ; pushes++)
        {
            var (said, end) = await Ask(agent, session, prompt, null, onEvent, cancel);
            whole.Append(said);
            var reply = whole.ToString().Trim();
            if (tools.WentInCircles) return (reply, "The model did the same step over and over, so it was stopped. Say in more detail what it should do, or try another model.");
            if (end != ChatFinishReason.Length && reply.Length > 0)
            {
                onEvent(new("text", reply));
                return (reply, null);
            }
            if (pushes == MostPushes) return (reply, reply.Length > 0 ? "The model's answer was cut off: it is longer than its context size allows." : "The model ended without an answer. What it did so far is in the files.");
            prompt = end == ChatFinishReason.Length ? "Your answer was cut off because it got too long. Go on exactly where it stopped, in smaller steps." : "Go on with the task. If it is done, say in a few sentences what you did.";
        }
    }

    /// <summary>The answer in the form that is asked for. It is asked for on its own: servers for local models can't both offer tools and hold a model to a form.</summary>
    private static async Task<(string Reply, string? Problem)> Answer(AIAgent agent, AgentSession session, string schema, CancellationToken cancel)
    {
        using var doc = JsonDocument.Parse(schema);
        var form = new ChatOptions { ToolMode = ChatToolMode.None, ResponseFormat = ChatResponseFormat.ForJsonSchema(doc.RootElement.Clone(), "answer") };
        var (reply, end) = await Ask(agent, session, "Give your answer now, as JSON in the form that was asked for, and nothing else.", form, _ => { }, cancel);
        return end == ChatFinishReason.Length ? ("", "The model's answer was cut off: it is longer than its context size allows.") : (reply, null);
    }

    /// <summary>Asks once and has the tools used that the model wants. What it says before it uses one is told at once; what it says last is returned.</summary>
    private static async Task<(string Said, ChatFinishReason? End)> Ask(AIAgent agent, AgentSession session, string prompt, ChatOptions? options, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        var said = new StringBuilder();
        ChatFinishReason? end = null;
        await foreach (var update in agent.RunStreamingAsync(prompt, session, options is null ? null : new ChatClientAgentRunOptions(options), cancel))
        {
            end = update.FinishReason ?? end;
            foreach (var content in update.Contents)
                if (content is TextContent text) said.Append(text.Text);
                else if (content is FunctionCallContent)
                {
                    if (WithoutThoughts(said.ToString()) is { Length: > 0 } before) onEvent(new("text", before));
                    said.Clear();
                }
        }
        cancel.ThrowIfCancellationRequested();
        return (WithoutThoughts(said.ToString()), end);
    }

    /// <summary>What was said, without what the model thought first: a server that doesn't know the model leaves it in.</summary>
    public static string WithoutThoughts(string said) => Thoughts().Replace(said, "").Trim();

    [GeneratedRegex(@"\A(?:(?!<think>).)*?</think>|<think>.*?(?:</think>|\z)", RegexOptions.Singleline)]
    private static partial Regex Thoughts();

    /// <summary>Whether an answer is JSON with all that a schema says has to be there: then it needn't be asked for once more.</summary>
    private static bool Follows(string reply, string schema)
    {
        try
        {
            using var form = JsonDocument.Parse(schema);
            using var given = JsonDocument.Parse(reply);
            return given.RootElement.ValueKind == JsonValueKind.Object
                && (!form.RootElement.TryGetProperty("required", out var names) || names.EnumerateArray().All(n => given.RootElement.TryGetProperty(n.GetString()!, out _)));
        }
        catch (JsonException) { return false; }
    }

    // ---------- what it is told ----------

    private static string Instructions(AgentRequest request, AgentFiles files)
    {
        var sb = new StringBuilder(request.Mode == AgentMode.Edit
                ? "You are a coding agent. You work on a task in a folder of source code with the tools you have, until it is done. Nobody can answer questions while you work: decide what is sensible, and say so at the end."
                : "You are a coding agent. You answer from a folder of source code, which you can only read with the tools you have. Nobody can answer questions while you work.")
            .Append("\n\n- Look before you decide: read the code a change touches, and what uses it. Never guess what a file holds.")
            .Append("\n- Use a tool for every step; saying that you will do something does nothing. When a tool says that something didn't work, do it another way instead of again.");
        if (request.Mode == AgentMode.Edit)
        {
            sb.Append("\n- Change what the task needs and nothing else, in the way the code around it is written. Keep what works working.")
                .Append(request.Commands.Count > 0 ? $"\n- {LocalTools.RunName} runs the commands that are allowed here. When you have made your changes, read them once more." : "\n- You can't run commands here. When you have made your changes, read them once more.")
                .Append("\n- Don't use git, and don't look for its data: the work is recorded for you.");
        }
        sb.Append(request.Mode == AgentMode.Edit ? "\n- When the task is done, end with a few sentences on what you did. Don't use a tool any more then." : "\n- When you know enough, answer.");
        foreach (var (name, changes) in files.Others)
            sb.Append($"\n- {name}/ is another folder with a version of the files, {(changes ? "in which you make the change that was asked for elsewhere, when you are told to" : "only to be read")}. Its paths start with {name}/.");
        if (RulesOf(request.Folder) is { } rules) sb.Append("\n\nThe project's own rules for agents:\n\n").Append(rules);
        if (request.System is { Length: > 0 } brief) sb.Append("\n\n").Append(files.Named(brief));
        return sb.ToString();
    }

    private static string FileRules(AgentMode mode)
        => "All paths are relative to the folder you work in, with / between folders. Find files by name with " + LocalTools.FindName + ", and by what is in them with file_access_grep. Read a long file in parts with file_access_read_lines."
            + (mode == AgentMode.Edit ? " Change a file with file_access_replace, giving the old text exactly as it is, with enough of it to occur only once. Write a whole file only when it is new or short." : "");

    /// <summary>The rules a project has for agents, from AGENTS.md or else CLAUDE.md: other agents read these by themselves.</summary>
    private static string? RulesOf(string folder)
    {
        foreach (var name in new[] { "AGENTS.md", "CLAUDE.md" })
            try
            {
                var file = new FileInfo(Path.Combine(folder, name));
                if (file.Exists && file.LinkTarget is null && File.ReadAllText(file.FullName).Trim() is { Length: > 0 } text)
                    return text.Length <= MostRules ? text : text[..MostRules] + $"\n[The rest is in {name}.]";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
