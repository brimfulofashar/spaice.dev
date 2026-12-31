using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Tasks;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Chat;

/// <summary>The prompt: plain text goes to the agent, "/name" runs one of spaice's commands (or the agent's own, passed through), "!command" runs one of the project's allowed commands. Every command answers in the chat and, where it picks something, in the blades too.</summary>
[Part]
public sealed class PromptLine(AppData data, Activity activity, Notices notices, Solutions solutions, Tree tree, TaskBook book, Places places, CommandLog log,
    Workers workers, Prompts prompts, AllowedCommands allowed, CommandList commands)
{
    private const int HistoryMax = 200;

    /// <summary>Where the prompt is, as a shell would show it: "Shop:/Banner", or in a task "Shop:/Banner › Add a banner".</summary>
    public string PromptPath
        => (solutions.Proj(data.U.Project)?.Name ?? "spaice") + ":" + (places.Here is { } n ? "/" + n.Feature : "")
           + (book.Task(data.U.Task) is { } t ? string.Concat(book.TaskChain(t).Select(x => " › " + OneLine(x.Title, 40))) : "");

    /// <summary>
    /// Runs what was typed in the prompt. Returns null when it wasn't taken (a prompt the agent can't take now: the box
    /// keeps it), else the work it started.
    /// </summary>
    public Task? Submit(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        Remember(text);
        if (SplitChain(text) is { Count: > 1 } chain) return RunChain(chain);
        return SubmitOne(text);
    }

    /// <summary>
    /// The commands of a chained line, "/cd /Banner; /tick; /publish", or null when it isn't one: every piece
    /// between the semicolons (outside quotes) must start with a slash, so a prompt with a semicolon in it stays whole.
    /// </summary>
    public static List<string>? SplitChain(string text)
    {
        if (text.Length == 0 || text[0] != '/') return null;
        var pieces = new List<string>();
        var quoted = false;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] == '"') quoted = !quoted;
            if (i < text.Length && (text[i] != ';' || quoted)) continue;
            pieces.Add(text[start..i].Trim());
            start = i + 1;
        }
        if (pieces.Count < 2) return null;
        if (pieces[^1].Length == 0) pieces.RemoveAt(pieces.Count - 1);   // a trailing semicolon
        return pieces.All(p => p.Length > 1 && p[0] == '/' && !char.IsWhiteSpace(p[1])) ? pieces : null;
    }

    /// <summary>Runs chained commands one after another; when one fails (or isn't taken), the rest are skipped.</summary>
    private async Task RunChain(List<string> chain)
    {
        for (var i = 0; i < chain.Count; i++)
        {
            var errors = log.Errors;
            var problem = notices.Problem;
            var work = SubmitOne(chain[i]);
            if (work is not null) await work;
            // It failed if it said so in the stream, or put up a new problem (a failed /release does).
            if (work is null || log.Errors != errors || notices.Problem is { Good: false } p && !ReferenceEquals(p, problem))
            {
                if (i + 1 < chain.Count)
                {
                    log.Err("Stopped there, so these didn't run: " + string.Join("; ", chain.Skip(i + 1)));
                    data.Commit();
                }
                return;
            }
        }
    }

    /// <summary>Runs one command, "!" command or prompt, as typed: its lines belong to where it is typed.</summary>
    private Task? SubmitOne(string text) => log.FromHere(() => RunOne(text));

    private Task? RunOne(string text)
    {
        if (text[0] == '!')
        {
            log.Add("cmd", text);
            return allowed.RunAllowed(text[1..].Trim());
        }
        if (text.Length > 1 && text[0] == '/' && !char.IsWhiteSpace(text[1]))
        {
            var (name, args) = SpaiceCommand.Split(text);
            var forced = name.StartsWith("spaice:", StringComparison.Ordinal);
            if (forced) name = name["spaice:".Length..];
            var command = commands.Find(name);
            // The agent's own command wins over spaice's of the same name; /spaice:name reaches spaice's.
            if (!forced && (IsAgentCommand(name) || command is null && MayHave(name))) return PassThrough(text, name);
            log.Add("cmd", text);
            if (command is null)
            {
                log.Err(!forced && workers.CurrentAgent.NotFromHere(name) is { } why ? why : $"There's no command /{name}. /help lists spaice's commands and the agent's.");
                data.Commit();
                return Task.CompletedTask;
            }
            return Finish(command, args);
        }
        return Prompt(text);
    }

    /// <summary>Runs a command that a click stands for, as if it had been typed.</summary>
    public Task Click(string command) => SubmitOne(command) ?? Done;

    private async Task Finish(SpaiceCommand command, string args)
    {
        try { await command.Run(args); }
        catch (Exception e) { log.Err(e.Message); }
        data.Commit();
    }

    /// <summary>A prompt for the agent: the picked task's next one, or the first of a new task.</summary>
    private Task? Prompt(string text)
    {
        if (PromptBlocked() is { } why)
        {
            log.Err(why);
            data.Commit();
            return null;
        }
        return prompts.Start(text);
    }

    /// <summary>One of the agent's slash commands: it goes to the agent as the task's next prompt.</summary>
    private Task? PassThrough(string text, string name)
    {
        if (book.Task(data.U.Task) is null)
        {
            log.Add("cmd", text);
            log.Err(IsAgentCommand(name) || workers.CurrentAgent.OfferedCommands is not null ? "The agent's commands run in a task: open one (/task) or start one with a prompt first."
                : $"There's no command /{name}. /help lists them.");
            data.Commit();
            return Task.CompletedTask;
        }
        return Prompt(text);
    }

    /// <summary>Why a prompt can't go to the agent now, or null when it can.</summary>
    public string? PromptBlocked()
    {
        var t = book.Task(data.U.Task);
        if (tree.Node(data.U.Node) is not { } n) return data.U.Project is null ? "Pick a project first: /cd <project>:" : "Pick a feature first: /cd <feature>";
        if (t is { Rejected: true }) return $"This {(t.Parent is null ? "task" : "sub-task")} was rejected. /reopen it to go on with it, or /new to start another.";
        if (t is { Done: true }) return $"This {(t.Parent is null ? "task" : "sub-task")} is done. /reopen it to add to it, or /new to start another.";
        if (t is { Plan: not null }) return "Review the plan first: /plan go, /plan here or /plan cancel.";
        if (t is { Queued: not null }) return Rules.QueuedText(t);
        if (t is not null && book.WaitsFor(t) is { } waited) return Rules.HandingText(waited);
        if (t is not null && workers.MakerOf(t) is not null) return workers.AtWork(n.Project, x => x == t);
        if (t is not null && activity.IsRunning(t.Id)) return "The agent is working on this task. Wait for it, or /stop it; /new starts another task beside it.";
        if (t is not null && activity.IsRecording(t.Id)) return workers.AtWork(n.Project, x => x == t);
        return t is not null && book.InPlace(t) ? workers.InUse(n.Project) : activity.Shaping(n.Project);
    }

    /// <summary>The slash commands of the agent in use, as far as they're known: those kept are Claude Code's, the one that lists them.</summary>
    public IReadOnlyList<string> AgentCommands => !workers.CurrentAgent.SlashCommands ? [] : workers.CurrentAgent.OfferedCommands ?? data.U.AgentCommands;

    /// <summary>Whether a command spaice doesn't have may be the agent's (a skill's, say): it hasn't given a full list, so it is sent to find out.</summary>
    public bool MayHave(string name)
        => workers.CurrentAgent.SlashCommands && (workers.CurrentAgent.OfferedCommands is not null || data.U.AgentCommands.Count == 0) && workers.CurrentAgent.NotFromHere(name) is null;

    public bool IsAgentCommand(string name) => AgentCommands.Contains(name, StringComparer.OrdinalIgnoreCase);

    // ---------- history ----------

    private void Remember(string text)
    {
        if (data.U.History.Count > 0 && data.U.History[^1] == text) return;
        data.U.History.Add(text);
        if (data.U.History.Count > HistoryMax) data.U.History.RemoveRange(0, data.U.History.Count - HistoryMax);
    }

    /// <summary>The newest entry before <paramref name="before"/> that contains <paramref name="term"/> (Ctrl+R), or -1.</summary>
    public int FindInHistory(string term, int before)
    {
        for (var i = Math.Min(before, data.U.History.Count) - 1; i >= 0; i--)
            if (data.U.History[i].Contains(term, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
