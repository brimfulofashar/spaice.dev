using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>
/// A line the prompt put in the stream: "cmd" (a command typed or clicked), "out" (its answer), "diff" (a diff, one
/// line per changed line) or "err". Kept while the app runs, not saved.
/// </summary>
public sealed class ShellLine
{
    public string Who { get; init; } = "out";
    public string Text { get; set; } = "";
    public long Time { get; init; }
    /// <summary>Where it was typed or clicked; for a command that took the user elsewhere, where it took them.</summary>
    public Place At { get; internal set; }
    /// <summary>It is of a command that took the user to another place.</summary>
    public bool Moved { get; internal set; }
}

/// <summary>A completion offered while typing a command: what Tab puts in the box, and where the command comes from.</summary>
public sealed record Suggestion(string Insert, string Label, string From, string Help);

// The prompt: plain text goes to the agent, "/name" runs one of spaice's commands (or the agent's own, passed through),
// "!command" runs one of the project's allowed commands. Every command answers in the stream and, where it picks
// something, in the blades too.
public sealed partial class WorkspaceStore
{
    private readonly List<ShellLine> _shell = [];
    private List<string> _listedTasks = [], _listedFiles = [];
    private CancellationTokenSource? _command;
    private const int ShellMax = 400, HistoryMax = 200, OutputMax = 400;
    private static readonly char[] ShellMeta = ['&', '|', ';', '<', '>', '^', '%', '$', '`', '\n', '\r'];

    /// <summary>The prompt's lines in the stream, oldest first.</summary>
    public IReadOnlyList<ShellLine> Shell => _shell;

    /// <summary>The "!" command that's running, if any.</summary>
    public string? CommandRunning { get; private set; }

    /// <summary>Where the prompt is, as a shell would show it: "Shop:/Banner", or in a task "Shop:/Banner › Add a banner".</summary>
    public string PromptPath
        => (Proj(U.Project)?.Name ?? "spaice") + ":" + (Here is { } n ? "/" + n.Feature : "")
           + (Task(U.Task) is { } t ? string.Concat(TaskChain(t).Select(x => " › " + OneLine(x.Title, 40))) : "");

    /// <summary>A command that a click ran, shown in the stream as if it had been typed.</summary>
    /// <param name="at">The task it is about, when that isn't the one the chat is in.</param>
    public void Echo(string command, WorkTask? at = null)
    {
        var line = Add("cmd", command);
        if (at is not null) line.At = PlaceOf(at);
        Commit();
    }

    private void Out(string text) => Add("out", text);
    private void Err(string text)
    {
        _errors++;
        Add("err", text);
    }

    /// <summary>How many errors the prompt has shown: a chain stops when a command adds one.</summary>
    private int _errors;

    /// <summary>Puts a line in the chat: in the place of the command that runs, else where the user is.</summary>
    private ShellLine Add(string who, string text)
    {
        var run = _run.Value;
        var line = new ShellLine { Who = who, Text = text.Replace("\r\n", "\n"), Time = Now, At = run?.At ?? Place, Moved = run?.Moved ?? false };
        run?.Lines.Add(line);
        if (run is null && who == "cmd") _clicked = line;
        _shell.Add(line);
        if (_shell.Count > ShellMax) _shell.RemoveRange(0, _shell.Count - ShellMax);
        return line;
    }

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
            var errors = _errors;
            var problem = Problem;
            var work = SubmitOne(chain[i]);
            if (work is not null) await work;
            // It failed if it said so in the stream, or put up a new problem (a failed /release does).
            if (work is null || _errors != errors || Problem is { Good: false } p && !ReferenceEquals(p, problem))
            {
                if (i + 1 < chain.Count)
                {
                    Err("Stopped there, so these didn't run: " + string.Join("; ", chain.Skip(i + 1)));
                    Commit();
                }
                return;
            }
        }
    }

    /// <summary>Runs one command, "!" command or prompt, as typed: its lines belong to where it is typed.</summary>
    private Task? SubmitOne(string text)
    {
        var before = _run.Value;
        _run.Value = new CommandRun { At = Place };
        try { return RunOne(text); }
        finally { _run.Value = before; }
    }

    private Task? RunOne(string text)
    {
        if (text[0] == '!')
        {
            Add("cmd", text);
            return RunAllowed(text[1..].Trim());
        }
        if (text.Length > 1 && text[0] == '/' && !char.IsWhiteSpace(text[1]))
        {
            var (name, args) = SpaiceCommands.Split(text);
            var forced = name.StartsWith("spaice:", StringComparison.Ordinal);
            if (forced) name = name["spaice:".Length..];
            var command = SpaiceCommands.Find(name);
            // The agent's own command wins over spaice's of the same name; /spaice:name reaches spaice's.
            if (!forced && (IsAgentCommand(name) || command is null && MayHave(name))) return PassThrough(text, name);
            Add("cmd", text);
            if (command is null)
            {
                Err(!forced && CurrentAgent.NotFromHere(name) is { } why ? why : $"There's no command /{name}. /help lists spaice's commands and the agent's.");
                Commit();
                return System.Threading.Tasks.Task.CompletedTask;
            }
            return Finish(command, args);
        }
        return Prompt(text);
    }

    /// <summary>Runs a command that a click stands for, as if it had been typed.</summary>
    public Task Click(string command) => SubmitOne(command) ?? Done;

    private async Task Finish(SpaiceCommand command, string args)
    {
        try { await command.Run(this, args); }
        catch (Exception e) { Err(e.Message); }
        Commit();
    }

    /// <summary>A prompt for the agent: the picked task's next one, or the first of a new task.</summary>
    private Task? Prompt(string text)
    {
        if (PromptBlocked() is { } why)
        {
            Err(why);
            Commit();
            return null;
        }
        return Start(text);
    }

    /// <summary>One of the agent's slash commands: it goes to the agent as the task's next prompt.</summary>
    private Task? PassThrough(string text, string name)
    {
        if (Task(U.Task) is null)
        {
            Add("cmd", text);
            Err(IsAgentCommand(name) || CurrentAgent.OfferedCommands is not null ? "The agent's commands run in a task: open one (/task) or start one with a prompt first."
                : $"There's no command /{name}. /help lists them.");
            Commit();
            return System.Threading.Tasks.Task.CompletedTask;
        }
        return Prompt(text);
    }

    /// <summary>Why a prompt can't go to the agent now, or null when it can.</summary>
    public string? PromptBlocked()
    {
        var t = Task(U.Task);
        if (Node(U.Node) is not { } n) return U.Project is null ? "Pick a project first: /cd <project>:" : "Pick a feature first: /cd <feature>";
        if (t is { Rejected: true }) return $"This {(t.Parent is null ? "task" : "sub-task")} was rejected. /reopen it to go on with it, or /new to start another.";
        if (t is { Done: true }) return $"This {(t.Parent is null ? "task" : "sub-task")} is done. /reopen it to add to it, or /new to start another.";
        if (t is { Plan: not null }) return "Review the plan first: /plan go, /plan here or /plan cancel.";
        if (t is { Queued: not null }) return QueuedText(t);
        if (t is not null && WaitsFor(t) is { } waited) return HandingText(waited);
        if (t is not null && MakerOf(t) is not null) return AtWork(n.Project, x => x == t);
        if (t is not null && _running.ContainsKey(t.Id)) return "The agent is working on this task. Wait for it, or /stop it; /new starts another task beside it.";
        if (t is not null && _recording.Contains(t.Id)) return AtWork(n.Project, x => x == t);
        return t is not null && InPlace(t) ? InUse(n.Project) : Shaping(n.Project);
    }

    private static string QueuedText(WorkTask t)
        => t.AskedBy is null ? "This task waits for its turn in the plan." : "This change hasn't been begun yet: the task that asked for it says what it waits for.";

    private static string HandingText(WorkTask waited)
        => $"This task waits for a change in /{FeatureOf(waited)}. /handover says how far it is; /handover drop goes on without it.";

    /// <summary>The slash commands of the agent in use, as far as they're known: those kept are Claude Code's, the one that lists them.</summary>
    private IReadOnlyList<string> AgentCommands => !CurrentAgent.SlashCommands ? [] : CurrentAgent.OfferedCommands ?? U.AgentCommands;

    /// <summary>Whether a command spaice doesn't have may be the agent's (a skill's, say): it hasn't given a full list, so it is sent to find out.</summary>
    private bool MayHave(string name)
        => CurrentAgent.SlashCommands && (CurrentAgent.OfferedCommands is not null || U.AgentCommands.Count == 0) && CurrentAgent.NotFromHere(name) is null;

    public bool IsAgentCommand(string name) => AgentCommands.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Keeps the agent's slash commands, from its first event ("/name" or "name", one per line).</summary>
    public void SetAgentCommands(string lines)
    {
        var names = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.TrimStart('/')).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.SequenceEqual(U.AgentCommands)) return;
        U.AgentCommands = names;
    }

    // ---------- history ----------

    private void Remember(string text)
    {
        if (U.History.Count > 0 && U.History[^1] == text) return;
        U.History.Add(text);
        if (U.History.Count > HistoryMax) U.History.RemoveRange(0, U.History.Count - HistoryMax);
    }

    /// <summary>The newest entry before <paramref name="before"/> that contains <paramref name="term"/> (Ctrl+R), or -1.</summary>
    public int FindInHistory(string term, int before)
    {
        for (var i = Math.Min(before, U.History.Count) - 1; i >= 0; i--)
            if (U.History[i].Contains(term, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    // ---------- completion ----------

    /// <summary>What can follow what's typed: command names after "/", and a command's arguments after it.</summary>
    public List<Suggestion> Suggest(string? draft)
    {
        draft ??= "";
        // In a chain, complete the command after the last semicolon, keeping what's before it.
        if (draft.StartsWith('/') && LastSemicolon(draft) is var semi && semi >= 0)
        {
            var rest = draft[(semi + 1)..];
            var before = draft[..(semi + 1)] + rest[..(rest.Length - rest.TrimStart().Length)];
            return Suggest(rest.TrimStart()).Select(s => s with { Insert = before + s.Insert }).ToList();
        }
        if (draft.Length == 0 || draft[0] != '/' || draft.Contains('\n')) return [];
        var space = draft.IndexOf(' ');
        var list = new List<Suggestion>();
        if (space < 0)
        {
            var typed = draft[1..];
            var forced = typed.StartsWith("spaice:", StringComparison.OrdinalIgnoreCase);
            var stem = forced ? typed["spaice:".Length..] : typed;
            if (!forced)
                list.AddRange(AgentCommands.Where(c => c.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                    .Select(c => new Suggestion("/" + c + " ", "/" + c, "agent", "goes to the agent")));
            foreach (var c in SpaiceCommands.All.Where(c => c.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)))
            {
                var name = (forced || IsAgentCommand(c.Name) ? "spaice:" : "") + c.Name;
                list.Add(new Suggestion("/" + name + (c.Args.Length > 0 ? " " : ""), ("/" + name + " " + c.Args).TrimEnd(), "spaice", c.Help));
            }
            return list;
        }
        var command = SpaiceCommands.Split(draft[..space]).Name.Replace("spaice:", "");
        var arg = draft[(space + 1)..];
        var head = draft[..(space + 1)];
        IEnumerable<string> options = command switch
        {
            "cd" => CdOptions(arg),
            "log" or "diff" or "why" => (Changes()?.Rows.Select(r => r.Path) ?? []),
            "peek" => Enum.GetValues<Blade>().Select(b => b.ToString().ToLowerInvariant()),
            "jobs" => [.. Work().Select(w => w.Number.ToString()), WorkOpen ? "close" : "open", "clear", "most "],
            "folder" => ["open", "show"],
            "stop" => [.. Work().Where(w => w.CanStop).Select(w => w.Number.ToString()), "all"],
            "check" => ["show", "fix", "stop"],
            "handover" => ["go", "wait", "here", "open", "drop"],
            "done" => ["here", "move"],
            "plan" => ["go", "here", "cancel", "next", "move ", "open"],
            "project" => ["new ", "open ", "clone ", "settings", "rename ", "remote ", .. Agents.All.Select(a => "agent " + a.Id), "model default", .. AgentOf(Proj(U.Project)).Models.Select(m => "model " + m),
                "effort default", .. AgentOf(Proj(U.Project)).Efforts.Select(x => "effort " + x), "allow ", "deny ", "copy ", "copy not ", "prepare ", "prepare not ", "check ", "check not ", "remove", "plan", "start", "start main", "describe ", "suggest", .. PlannedOptions(arg), "create", "create bare", "back", "cancel"],
            "feature" => ["new ", "rename ", "move up", "move down", "move first", "move last", "move before ", "move after ", "delete", "role", "agent default", .. Agents.All.Select(a => "agent " + a.Id), "model default", .. CurrentAgent.Models.Select(m => "model " + m),
                "effort default", .. CurrentAgent.Efforts.Select(x => "effort " + x), "purpose ", "note ", "note not "],
            "assign" when arg.IndexOf(' ') is > 0 and var file => CdOptions("/").Where(o => !o.EndsWith(':')).Append("none").Select(o => $"{arg[..file]} {o}"),
            "assign" => Safely(() => Sol(U.Project)?.StartFiles(), null) ?? [],
            "tick" or "untick" => CdOptions(arg).Where(o => !o.EndsWith(':')).Concat(command == "untick" ? ["all"] : []),
            "release" when arg.IndexOf(' ') is > 0 and var end => (Sol(U.Project)?.Releases() ?? []).Select(r => $"{arg[..end]} on {r.Name}"),
            "period" => ["all", "today", "yesterday", "7d", "30d"],
            "files" => ["list", "tree"],
            "compare" => ["before"],
            "diffview" => ["inline", "side", "whole", "changes"],
            "problem" => ["fix", "dismiss"],
            "close" => ["features", "tasks", "changes", "file"],
            "fold" or "unfold" => ["chat", "projects", "features", "tasks", "changes", "files", "task-chat"],
            "chat" => ["full", "partial", "strip"],
            "theme" => ["light", "dark", "system"],
            "help" => SpaiceCommands.All.Select(c => c.Name),
            "task" => (Here is { } n ? D.Tasks.Where(t => t.Node == n.Id).OrderBy(t => t.Time).Select(t => t.Title) : []).Concat(["sub ", "rename ", "delete"]),
            _ => [],
        };
        list.AddRange(options.Where(o => o.StartsWith(arg, StringComparison.OrdinalIgnoreCase)).Distinct().Take(40)
            .Select(o => new Suggestion(head + o, o, "", "")));
        return list;
    }

    /// <summary>What /project keep, drop and move take: the proposed features.</summary>
    private IEnumerable<string> PlannedOptions(string arg)
    {
        if (PForm is not { Step: "review" } f) return ["keep ", "drop ", "move "];
        var verb = Word(arg).Verb;
        return verb is "keep" or "drop" or "move" ? f.Plan.Select(x => $"{verb} {x.Path}" + (verb == "move" ? " under " : "")) : ["keep ", "drop ", "move "];
    }

    /// <summary>The last semicolon outside quotes, or -1.</summary>
    private static int LastSemicolon(string text)
    {
        var quoted = false;
        var last = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') quoted = !quoted;
            else if (text[i] == ';' && !quoted) last = i;
        }
        return last;
    }

    /// <summary>Where /cd can go from here: sub-features (relative), every feature (from "/"), "..", and the projects.</summary>
    private IEnumerable<string> CdOptions(string arg)
    {
        var pid = U.Project;
        if (arg.StartsWith('/'))
            return Nodes().Values.Where(n => n.Project == pid).Select(n => "/" + n.Feature + "/").Order(StringComparer.OrdinalIgnoreCase);
        var here = Here ?? RootOf(pid);
        var slash = arg.LastIndexOf('/');
        var from = here;
        if (slash >= 0 && here is not null && LeaveTasks(arg[..slash]).Way is { Length: > 0 } way)
            from = ResolveFeature(pid!, here, way, out _);
        var prefix = slash >= 0 ? arg[..(slash + 1)] : "";
        var kids = from is null ? [] : Kids(from.Id).Select(k => prefix + k.Name + "/");
        return kids.Concat(slash < 0 ? D.Projects.Select(p => p.Name + ":").Append("..") : []);
    }

    /// <summary>Tab: completes what's typed as far as every suggestion agrees.</summary>
    public string Complete(string? draft)
    {
        draft ??= "";
        var s = Suggest(draft);
        if (s.Count == 0) return draft;
        if (s.Count == 1) return s[0].Insert;
        var common = s[0].Insert;
        foreach (var x in s.Skip(1))
        {
            var i = 0;
            while (i < common.Length && i < x.Insert.Length && char.ToLowerInvariant(common[i]) == char.ToLowerInvariant(x.Insert[i])) i++;
            common = common[..i];
        }
        return common.Length > draft.Length ? common : draft;
    }

    /// <summary>Brings a blade into sight, opening it if it is folded: scrolled to, or for the chat, its prompt focused.</summary>
    public void ShowBlade(Blade blade)
    {
        if (IsCollapsed(blade.ToString())) SetCollapsed(blade.ToString(), false);
        Show(blade);
    }

    // ---------- the commands ----------

    private static Task Done => System.Threading.Tasks.Task.CompletedTask;

    internal Task CmdHelp(string args)
    {
        var name = args.Trim().TrimStart('/');
        if (name.Length > 0)
        {
            if (SpaiceCommands.Find(name.Replace("spaice:", "").ToLowerInvariant()) is { } c) Out(("/" + c.Name + " " + c.Args).TrimEnd() + "\n" + c.Help + ".");
            else if (IsAgentCommand(name)) Out($"/{name} is the agent's own command: it goes to the agent as the task's next prompt.");
            else if (CurrentAgent.NotFromHere(name) is { } why) Err(why);
            else if (MayHave(name)) Out($"spaice has no /{name}. If {CurrentAgent.Name} does, it goes to it as the task's next prompt.");
            else Err($"There's no command /{name}.");
            return Done;
        }
        var sb = new StringBuilder();
        sb.AppendLine("Plain text goes to the agent. /command runs one of these; !command runs one of the project's allowed commands.");
        sb.AppendLine("Chain commands with ; to run them in order, e.g. /cd /Banner; /tick; /publish. A command that fails stops the rest.");
        foreach (var c in SpaiceCommands.All) sb.AppendLine($"  {("/" + c.Name + " " + c.Args).TrimEnd(),-34} {c.Help}");
        if (AgentCommands.Count > 0)
            sb.AppendLine("The agent's own commands go to it as a prompt: " + string.Join(" ", AgentCommands.Select(c => "/" + c))
                          + (CurrentAgent.OfferedCommands is null ? "\nWhere both have a name, the agent's wins: /spaice:<name> runs spaice's."
                              : $"\nSo does any other /command spaice doesn't have, such as one of your {CurrentAgent.Name} skills."));
        sb.Append("Keys: Enter sends · Shift+Enter new line · ↑ ↓ history · Ctrl+R searches it · Tab completes · Esc stops · Alt+1 goes to the prompt · Alt+2–5 show a blade");
        Out(sb.ToString());
        return Done;
    }

    internal Task CmdCd(string args)
    {
        var arg = args.Trim();
        var pid = U.Project;
        var colon = arg.IndexOf(':');
        if (colon >= 0)
        {
            var name = arg[..colon].Trim();
            var p = D.Projects.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ?? D.Projects.FirstOrDefault(x => x.Id == name);
            if (p is null)
            {
                Err($"There's no project “{name}”. " + (D.Projects.Count > 0 ? "Projects: " + string.Join(", ", D.Projects.Select(x => x.Name + ":")) : "Add one in the Projects blade."));
                return Done;
            }
            pid = p.Id;
            arg = arg[(colon + 1)..].Trim();
            if (arg.Length == 0)
            {
                SelectProject(pid);
                return Done;
            }
        }
        if (pid is null)
        {
            Err("Pick a project first: /cd <project>:" + (D.Projects.Count > 0 ? "  (" + string.Join(", ", D.Projects.Select(x => x.Name + ":")) + ")" : ""));
            return Done;
        }
        if (pid == U.Project && Task(U.Task) is { } open)
        {
            var (task, rest) = LeaveTasks(arg);
            if (rest == ".") return Done;
            if (rest.Length == 0 && arg.Length > 0)
            {
                if (task is not null) SelectTask(task.Id);
                else SelectNode(open.Node);
                return Done;
            }
            arg = rest;
        }
        var target = ResolveFeature(pid, pid == U.Project ? Here : null, arg, out var error);
        if (target is null) { Err(error); return Done; }
        if (pid != U.Project) SelectProject(pid);
        // To the feature an open task is in, too: that leaves the task.
        if (target.Id != U.Node || U.Task is not null) SelectNode(target.Id);
        return Done;
    }

    /// <summary>
    /// An open task is the last step of the path, so each ".." a path starts with first leaves a task: for the task it is
    /// under, or for its feature (null). Returns that and the rest of the path.
    /// </summary>
    private (WorkTask? Task, string Way) LeaveTasks(string path)
    {
        var task = Task(U.Task);
        while (task is not null && (path == ".." || path.StartsWith("../", StringComparison.Ordinal)))
        {
            path = path.Length > 3 ? path[3..] : "";
            task = Task(task.Parent);
        }
        return (task, path);
    }

    /// <summary>
    /// The feature a path leads to: "/Banner" (or "/main/Banner", as the tree shows it) from the root, "Banner" or
    /// "../Footer" from <paramref name="from"/>, nothing (or "/") for the root. Names are matched ignoring case.
    /// </summary>
    private FeatureNode? ResolveFeature(string project, FeatureNode? from, string path, out string error)
    {
        error = "";
        var root = RootOf(project);
        if (root is null) { error = "The project has no features yet."; return null; }
        path = path.Trim();
        if (path is "" or "/" or "~") return root;
        // The whole path first: a branch made elsewhere can be called "fix/login" without there being a "fix".
        if ((path.StartsWith('/') || from is null || from == root)
            && Nodes().Values.FirstOrDefault(n => n.Project == project && string.Equals(n.Feature, path.Trim('/'), StringComparison.OrdinalIgnoreCase)) is { } whole) return whole;
        FeatureNode? at = path.StartsWith('/') ? null : from ?? root;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                at = Node((at ?? root).Parent) ?? at ?? root;
                continue;
            }
            var kids = at is null ? TopNodes(project) : Kids(at.Id).ToList();
            var next = kids.FirstOrDefault(k => string.Equals(k.Name, part, StringComparison.OrdinalIgnoreCase));
            // "/Banner" means the root's Banner when there's no top-level feature of that name.
            if (next is null && at is null) next = Kids(root.Id).FirstOrDefault(k => string.Equals(k.Name, part, StringComparison.OrdinalIgnoreCase));
            if (next is null)
            {
                var place = at ?? root;
                var here = Kids(place.Id).Select(k => k.Name).ToList();
                error = $"There's no feature “{part}” in /{place.Feature}." + (here.Count > 0 ? " Here: " + string.Join(", ", here) : " It has no sub-features.");
                return null;
            }
            at = next;
        }
        return at ?? root;
    }

    internal Task CmdLs(string args)
    {
        if (U.Project is null)
        {
            Out(D.Projects.Count == 0 ? "No projects yet." : string.Join("\n", D.Projects.Select(p => $"  {p.Name}:")));
            return Done;
        }
        if (Here is not { } n)
        {
            Out(string.Join("\n", TopNodes(U.Project).Select(x => $"  {x.Name}/")));
            return Done;
        }
        var sb = new StringBuilder();
        foreach (var k in Kids(n.Id))
        {
            var count = D.Tasks.Count(t => t.Node == k.Id);
            sb.AppendLine($"  {k.Name}/" + (count > 0 ? new string(' ', Math.Max(2, 24 - k.Name.Length)) + Plural(count, "task") : ""));
        }
        var tasks = D.Tasks.Where(t => t.Node == n.Id).OrderBy(t => t.Time).ToList();
        _listedTasks = tasks.Select(t => t.Id).ToList();
        for (var i = 0; i < tasks.Count; i++)
        {
            var t = tasks[i];
            var mark = t.Rejected ? "×" : t.Done ? "✔" : _running.ContainsKey(t.Id) || IsPlanning(t.Id) ? "●" : "○";
            sb.AppendLine($"{i + 1,3} {mark} {(t.Parent is not null ? "↳ " : "")}{t.Title}{(t.Rejected ? "   (rejected)" : "")}{(t.Id == U.Task ? "   ← open" : "")}");
        }
        if (n.IsTrunk && Sol(n.Project) is { } sol) sb.AppendLine("Releases: " + string.Join(", ", Safely(sol.Releases, []).Select(r => r.Name)));
        if (tasks.Count == 0) sb.AppendLine(n.IsTrunk ? "No questions asked here yet: type one about the project. Work goes in features." : "No tasks here yet: type a prompt to start one.");
        Out(sb.ToString().TrimEnd());
        return Done;
    }

    internal Task CmdTask(string args)
    {
        var a = args.Trim();
        // /task sub <title>, /task rename <title> and /task delete act on the open task; anything else names a task to open.
        var (verb, rest) = Word(a);
        if (verb is "sub" or "rename" && rest.Length > 0 || verb == "delete" && rest.Length == 0)
        {
            if (Task(U.Task) is not { } open) { Err("Open a task first: /ls lists them, /task <number> opens one."); return Done; }
            if (verb == "sub") AddSubTask(open.Id, rest);
            else if (verb == "rename") RenameTask(open, rest);
            else { AskDeleteTask(); SayAnswer(); }
            return Done;
        }
        if (a.Length == 0)
        {
            Out(Task(U.Task) is { } open ? $"Open: {open.Title}" : "No task is open: your next prompt starts one.");
            return Done;
        }
        WorkTask? pick;
        if (int.TryParse(a, out var i))
        {
            if (i < 1 || i > _listedTasks.Count) { Err($"There's no task {i} in the last /ls."); return Done; }
            pick = Task(_listedTasks[i - 1]);
        }
        else
        {
            var subtree = Node(U.Node) is { } n ? Subtree(n.Id).ToHashSet() : null;
            var pool = D.Tasks.Where(t => subtree?.Contains(t.Node) ?? ProjectOf(t) == U.Project).OrderBy(t => t.Time).ToList();
            pick = pool.FirstOrDefault(t => t.Title.Equals(a, StringComparison.OrdinalIgnoreCase))
                   ?? pool.FirstOrDefault(t => t.Title.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                   ?? pool.FirstOrDefault(t => t.Title.Contains(a, StringComparison.OrdinalIgnoreCase));
        }
        if (pick is null) { Err($"No task here matches “{a}”. /ls lists them."); return Done; }
        if (pick.Node != U.Node && !(Node(U.Node) is { } at && Subtree(at.Id).Contains(pick.Node))) SelectNode(pick.Node);
        SelectTask(pick.Id);
        return Done;
    }

    internal Task CmdNew(string args)
    {
        if (Here is not { Feature.Length: > 0 } n) { Err("Pick a feature first: /cd <feature>"); return Done; }
        if (n.Id != U.Node) SelectNode(n.Id);
        else ClearTask();
        Out($"Your next prompt starts a new task in /{n.Feature}.");
        return Done;
    }

    internal Task CmdLog(string args)
    {
        if (Task(U.Task) is null && Node(U.Node) is null) { Err("Pick a feature or open a task first: /ls lists them, /task <number> opens one."); return Done; }
        if (args.Trim().Length == 0 && Task(U.Task) is null && Node(U.Node) is { } n)
        {
            var files = FilesUnder(n);
            _listedFiles = files.Select(f => f.Path).ToList();
            Out(files.Count == 0 ? (n.IsTrunk ? "Every file belongs to a feature." : $"No files belong to /{n.Feature} yet.")
                : (n.IsTrunk ? "Files that belong to no feature:\n" : "")
                  + string.Join("\n", files.Take(200).Select((f, i) => $"{i + 1,3} {f.Act ?? " "} {f.Path}" + (f.Feature != n.Feature ? $"   /{f.Feature}" : "")))
                  + (files.Count > 200 ? $"\nand {files.Count - 200} more" : ""));
            return Done;
        }
        if (args.Trim().Length == 0)
        {
            var rows = Changes()?.Rows ?? [];
            _listedFiles = rows.Select(r => r.Path).ToList();
            Out(rows.Count == 0 ? "This task hasn't changed any files yet."
                : string.Join("\n", rows.Select((r, i) => $"{i + 1,3} {r.Act} {r.Path}" + (!r.Pending ? "" : Task(r.Task) is { Rejected: true } ? "   (rejected)" : "   (not recorded yet)"))));
            return Done;
        }
        if (FileArg(args) is not { } path) return Done;
        if (U.File != path) SelectFile(path);
        if (Versions(out var none) is not { } h) { Out(none!); return Done; }
        Out(VersionList(h) + "\n/version <number> picks one; /compare <number> compares with it.");
        return Done;
    }

    internal Task CmdDiff(string args)
    {
        if (Task(U.Task) is null && Node(U.Node) is null) { Err("Pick a feature or open a task first: /ls lists them, /task <number> opens one."); return Done; }
        if (args.Trim().Length > 0)
        {
            if (FileArg(args) is not { } path) return Done;
            if (U.File != path) SelectFile(path);
        }
        if (U.File is not { } file || History() is not { } h || h.Selected < 0 || h.Selected >= h.Shown.Count)
        {
            Err("Pick a file: /log lists them, /diff <file or number> shows one.");
            return Done;
        }
        var v = h.Shown[h.Selected];
        var (before, after) = TextsOf(v);
        var (added, removed) = LineStat(before, after);
        Out($"{file}: +{added} −{removed} · {NameOf(v)}");
        if (UnifiedDiff(before, after) is { Length: > 0 } diff) Add("diff", diff);
        ShowBlade(Blade.Changes);
        return Done;
    }

    /// <summary>The changed lines with two lines around each, "+" added and "-" removed; at most <see cref="OutputMax"/> lines.</summary>
    public static string UnifiedDiff(string? before, string? after)
    {
        var model = DiffPlex.DiffBuilder.InlineDiffBuilder.Diff(before ?? "", after ?? "", ignoreWhiteSpace: false);
        var lines = model.Lines;
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
            if (lines[i].Type is DiffPlex.DiffBuilder.Model.ChangeType.Inserted or DiffPlex.DiffBuilder.Model.ChangeType.Deleted)
                for (var j = Math.Max(0, i - 2); j <= Math.Min(lines.Count - 1, i + 2); j++) keep[j] = true;
        var sb = new StringBuilder();
        var shown = 0;
        var gap = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!keep[i]) { gap = true; continue; }
            if (gap && sb.Length > 0) sb.AppendLine("…");
            gap = false;
            if (++shown > OutputMax) { sb.AppendLine("… (more not shown)"); break; }
            var mark = lines[i].Type switch
            {
                DiffPlex.DiffBuilder.Model.ChangeType.Inserted => "+ ",
                DiffPlex.DiffBuilder.Model.ChangeType.Deleted => "- ",
                _ => "  ",
            };
            sb.AppendLine(mark + lines[i].Text);
        }
        return sb.ToString().TrimEnd('\r', '\n');
    }

    internal Task CmdWhy(string args)
    {
        if (Task(U.Task) is null && Node(U.Node) is null) { Err("Pick a feature or open a task first: /ls lists them, /task <number> opens one."); return Done; }
        if (args.Trim().Length > 0)
        {
            if (FileArg(args) is not { } path) return Done;
            if (U.File != path) SelectFile(path);
        }
        if (History() is not { } h || h.Selected < 0 || h.Selected >= h.Shown.Count) { Err("Pick a file: /log lists them."); return Done; }
        var why = WhyOf(h.Shown[h.Selected]);
        Out(why.Length == 0 ? "No reason was recorded." : why.Replace("**", "").Replace("## ", "").Replace("*", ""));
        return Done;
    }

    /// <summary>A file named by number (from the last /log), by path, or by the end of its path.</summary>
    private string? FileArg(string args)
    {
        var a = args.Trim().Replace('\\', '/');
        var rows = (Task(U.Task) is null && Node(U.Node) is { } n ? FilesUnder(n).Select(f => f.Path) : Changes()?.Rows.Select(r => r.Path))?.ToList() ?? [];
        if (int.TryParse(a, out var i))
        {
            var list = _listedFiles.Count > 0 ? _listedFiles : rows;
            if (i >= 1 && i <= list.Count) return list[i - 1];
            Err($"There's no file {i} in the last /log.");
            return null;
        }
        var found = rows.FirstOrDefault(r => r.Equals(a, StringComparison.OrdinalIgnoreCase))
                    ?? rows.FirstOrDefault(r => r.EndsWith("/" + a, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return found;
        if (Proj(U.Project) is { } p && File.Exists(Path.Combine(Task(U.Task) is { } its ? WorkFolder(its) : p.Folder, a))) return a;
        Err($"There's no file “{a}” here. /log lists the files.");
        return null;
    }

    internal async Task CmdDone(string args)
    {
        if (Task(U.Task) is not { } t) { Err("Open a task first."); return; }
        if (t.Rejected) { Out("It was rejected. /reopen it first, to go on with it or to record what it changed."); return; }
        if (t.Done) { Out("It's done already. /reopen gives it more prompts."); return; }
        var where = args.Trim().ToLowerInvariant();
        if (where is not ("" or "here" or "move")) { Err("/done [here | move]: here records edits to other features' files with this task, move records them in those features."); return; }
        await ToggleDone(t.Id, where.Length > 0 ? where : null);
    }

    internal async Task CmdReopen(string args)
    {
        if (Task(U.Task) is not { } t) { Err("Open a task first."); return; }
        if (!t.Done) { Out("It's open already."); return; }
        await ToggleDone(t.Id);
    }

    internal async Task CmdReject(string args)
    {
        if (Task(U.Task) is not { } t) { Err("Open a task first."); return; }
        if (t.Rejected) { Out("It was rejected already. /reopen takes it up again."); return; }
        if (t.Done) { Err("This task is done: what it did is in its feature. Start a new task to take it out or change it."); return; }
        await Reject(t.Id, args);
    }

    /// <summary>Stops the "!" command that's running, else the agent working on the picked task (or the one at work in the project).</summary>
    public void StopWork()
    {
        _ = CmdStop("");
        Commit();
    }

    internal Task CmdStop(string args)
    {
        if (args.Trim() is { Length: > 0 } a && a.All(char.IsAsciiDigit))
        {
            if (Numbered(a) is { } one && (StopWorkOn(one) ?? $"Nothing goes on for “{one.Title}” that can be stopped.") is { Length: > 0 } told) Out(told);
            return Done;
        }
        if (_command is { } c)
        {
            c.Cancel();
            return Done;
        }
        var all = args.Trim().Equals("all", StringComparison.OrdinalIgnoreCase);
        // A task that waits for another feature, or for the parts of its plan, isn't at work itself: what it waits for is stopped, or not begun at all.
        if (!all && Task(U.Task) is { } waiting && (WaitsFor(waiting) is not null || CanStopPlan(waiting)))
        {
            if (StopWorkOn(waiting) is { Length: > 0 } said) Out(said);
            return Done;
        }
        var keys = !all && Task(U.Task) is { } t && _running.ContainsKey(t.Id) ? [t.Id]
            : _running.Keys.Where(k => Task(k) is { } x && ProjectOf(x) == U.Project).ToList();
        var checking = (all || keys.Count == 0) && U.Project is { } here && StopChecks(here);
        if (keys.Count == 0) { Out(checking ? "The check is stopped." : "Nothing is running."); return Done; }
        if (keys.Count > 1 && !all)
        {
            Err($"{Plural(keys.Count, "agent")} are at work here: /stop <number> stops one (/jobs lists them), /stop all stops them all.");
            return Done;
        }
        // A plan whose parts are stopped begins no others.
        foreach (var plan in keys.Select(k => Task(k)?.PartOf).OfType<string>().Where(x => all && _building.Contains(x))) _halted.Add(plan);
        foreach (var k in keys) Stop(k);
        Out($"Stopping {(keys.Count == 1 ? "the agent" : Plural(keys.Count, "agent"))}. What {(keys.Count == 1 ? "it" : "they")} already changed stays in the task's folder.");
        return Done;
    }

    internal async Task CmdPush(string args)
    {
        if (Task(U.Task) is not { } t) { Err("Open a task first."); return; }
        if (!CanPush(t))
        {
            Err(Proj(ProjectOf(t))?.Remote is null ? "Set the project's GitHub repository in its settings first."
                : t.Recordings.Count == 0 ? "Nothing is recorded yet: /done records the task first." : "Wait for the work in progress to finish.");
            return;
        }
        await PushTask(t.Id);
    }

    internal Task CmdShare(string args)
    {
        if (Task(U.Task) is not { } t) { Err("Open a task first: /share shares its chat."); return Done; }
        AskShareChat(t.Id);
        if (Confirm is not null) SayAnswer();
        return Done;
    }

    /// <summary>Ticks the picked feature when nothing is ticked, so /publish and /release act on it.</summary>
    private bool TickIfNone()
    {
        if (U.Project is not { } pid) { Err("Pick a project first."); return false; }
        if (Selection(pid).Checked.Count > 0) return true;
        if (Here is not { Feature.Length: > 0 } n) { Err("Tick features in the Features blade, or /cd to one."); return false; }
        ToggleCheck(n.Id);
        return true;
    }

    internal Task CmdPublish(string args)
    {
        if (!TickIfNone()) return Done;
        AskPublish();
        if (Confirm is not null) Out("Answer in the dialog: it lists what gets published.");
        return Done;
    }

    internal async Task CmdRelease(string args)
    {
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (name, on) = (args.Trim(), (string?)null);
        if (name.Length == 0) { Err("Name the release: /release <name>, e.g. /release v1.2"); return; }
        if (words.Length is 2 or 3 && words[1].ToLowerInvariant() is "on" or "--on")
        {
            if (words.Length == 2) { Err($"Name the release to build on, e.g. /release {words[0]} on v1.1"); return; }
            var releases = Sol(U.Project)?.Releases() ?? [];
            if (releases.Find(r => string.Equals(r.Name, words[2], StringComparison.OrdinalIgnoreCase)) is not { } below)
            {
                Err($"There is no release “{words[2]}” to build on." + (releases.Count > 0 ? " There are: " + string.Join(", ", releases.Select(r => r.Name)) + "." : ""));
                return;
            }
            // The original code is what a release builds on anyway.
            (name, on) = (words[0], Sol(U.Project)!.IsStart(below) ? null : below.Name);
        }
        if (!TickIfNone()) return;
        BeginRelease(on);
        if (RForm is null) { Err("Nothing to release."); return; }
        if (ReleaseNameProblem(name) is { } problem) { CancelRelease(); Err(problem); return; }
        await Release(name);
    }

    internal async Task CmdPlan(string args)
    {
        if (Task(U.Task) is not { } t) { Err("Open a task first."); return; }
        if (t.Rejected) { Err("This task was rejected. /reopen it to go on with its plan."); return; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                if (t.Plan is { } plan)
                    Out("Where this work goes, in build order:\n"
                        + string.Join("\n", Steps(plan, FeatureOf(t)).Select(x => $"{(x.Number > 0 ? x.Number + "." : ""),4} /{x.Part.Feature}{(x.Part.New ? " (new)" : "")}: {(x.Part.Work.Length > 0 ? x.Part.Work : "holds the new features below")}{(x.Begins is null ? "" : $" ({x.Begins})")}"))
                        + "\nAnswer with /plan go, /plan here (all in this feature) or /plan cancel.");
                else if (PlanStatus(t) is var (status, _)) Out(status);
                else Out("This task has no plan.");
                break;
            case "go" when t.Plan is not null: await ApproveTaskPlan(t.Id); break;
            case "here" when t.Plan is not null: await AllHere(t.Id); break;
            case "cancel" when t.Plan is not null: CancelTaskPlan(t.Id); break;
            case "open":
                if (PlanStatus(t) is (_, { } waiting)) { SelectNode(waiting.Node); SelectTask(waiting.Id); }
                else Err("No part of the plan is waiting on another task.");
                break;
            case var m when m.StartsWith("move ", StringComparison.Ordinal) && t.Plan is { } parts:
            {
                var (num, where) = Word(args.Trim()[5..]);
                // The numbers are those the plan shows: a new feature that only holds others has none.
                var steps = Steps(parts, FeatureOf(t));
                if (!int.TryParse(num, out var i) || i < 1 || steps.Find(x => x.Number == i).Part is not { } part || where.Length == 0) { Err($"/plan move <1–{steps.Max(x => x.Number)}> <feature>"); break; }
                if (part.Feature == FeatureOf(t)) { Err("That part is this task's own: it stays in its feature."); break; }
                var to = where.Trim('/');
                var all = Sol(ProjectOf(t))?.Features().Select(f => f.Name).ToList() ?? [];
                var match = all.FirstOrDefault(f => f.Equals(to, StringComparison.OrdinalIgnoreCase))
                            ?? all.FirstOrDefault(f => f.EndsWith("/" + to, StringComparison.OrdinalIgnoreCase));
                if (match is null) { Err($"There's no feature “{where}”."); break; }
                MovePart(t.Id, part.Feature, match);
                break;
            }
            case "next" or "continue":
                if (CanContinuePlan(t)) await ContinuePlan(t.Id);
                else Err("The plan can't go on now.");
                break;
            default:
                Err(t.Plan is null ? "This task has no plan waiting for an answer." : "Answer with /plan go, /plan here or /plan cancel.");
                break;
        }
    }

    internal Task CmdPeek(string args)
    {
        var a = args.Trim();
        var blade = BladeNamed(a);
        if (blade is not { } b) { Err("/peek chat, projects, features, tasks or changes"); return Done; }
        ShowBlade(b);
        return Done;
    }

    /// <summary>/clear: takes away the command lines this place shows. Those of other places, and what was said, stay.</summary>
    internal Task CmdClear(string args)
    {
        var at = Place;
        var tasks = at.Task is not null ? Below(at) : null;
        var nodes = tasks is null ? Depths(at.Node) : [];
        _shell.RemoveAll(l => l.At == at || (tasks is not null ? l.At.Task is { } t && tasks.ContainsKey(t) : l.At.Node is { } n && nodes.ContainsKey(n)));
        return Done;
    }

    /// <summary>/more: shows earlier blocks. It leaves no line of its own, which would take the chat back to its end.</summary>
    internal Task CmdMore(string args)
    {
        if (Chat().Earlier == 0) { Out("There's nothing earlier here."); return Done; }
        if (_run.Value is { } run) _shell.RemoveAll(run.Lines.Contains);
        ShowEarlier();
        return Done;
    }

    // ---------- allowed commands ----------

    /// <summary>
    /// Runs one of the project's allowed commands (with any arguments) in the picked task's folder, or, when it has none,
    /// in the solution folder, switched to the picked feature, showing its output in the stream. No shell: one plain
    /// command, nothing chained.
    /// </summary>
    private Task RunAllowed(string line)
    {
        Task No(string why) { Err(why); Commit(); return Done; }
        if (Proj(U.Project) is not { } p || Sol(p.Id) is not { } s) return No("Pick a project first.");
        var allowed = p.Commands.Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var list = allowed.Count > 0 ? string.Join(", ", allowed) : "none yet; add them in the project's settings";
        if (line.Length == 0) { Out("Allowed here: " + list); Commit(); return Done; }
        if (CommandRunning is not null) return No($"“{CommandRunning}” is running. /stop it first.");
        if (line.IndexOfAny(ShellMeta) >= 0) return No("One plain command only: no & | ; < > ^ % $ ` or line breaks.");
        if (!allowed.Any(c => line == c || line.StartsWith(c + " ", StringComparison.Ordinal)))
            return No($"“{line}” isn't one of the project's allowed commands ({list}).");
        if (Task(U.Task) is { } its && _running.ContainsKey(its.Id)) return No("The agent is working on this task. Wait for it, or /stop it.");
        if (Task(U.Task) is { Own: true, Base: not null } own && FolderOf(own) is not null)
        {
            if (_recording.Contains(own.Id)) return No("This task is being recorded. Wait a moment for it to finish.");
            return Runs(own.Id, FolderPath(own));
        }
        if (InUse(p.Id) is { } use) return No(use);
        // The folder holds the picked task's feature (or the picked feature), as for a prompt.
        s.Touch();
        var feature = Task(U.Task) is { } t ? FeatureOf(t) : Node(U.Node) is { Feature.Length: > 0 } n ? n.Feature : null;
        if (feature is not null && s.Head != feature)
        {
            if (s.IsDirty && !s.CanCarryTo(feature)) return No($"The folder has edits not recorded yet in /{s.Head}. Finish or discard them before running in /{feature}.");
            try { s.Switch(feature); }
            catch (CgException ex) { return No(ex.Message); }
        }
        return Runs(null, p.Folder);

        async Task Runs(string? task, string folder)
        {
            var cancel = new CancellationTokenSource();
            _command = cancel;
            CommandRunning = line;
            Commit();
            await RunProcess(folder, SplitArgs(line), cancel);
            if (Task(task) is not { } t) return;
            await LookAt(t);
            Commit();
        }
    }

    private async Task RunProcess(string folder, List<string> args, CancellationTokenSource cancel)
    {
        var start = new ProcessStartInfo(LocateIn(folder, args[0]))
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args.Skip(1)) start.ArgumentList.Add(a);
        var output = Add("out", "");
        var queue = new ConcurrentQueue<string>();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) queue.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) queue.Enqueue(e.Data); };
        try
        {
            try
            {
                process.Start();
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException)
            {
                output.Text = $"Couldn't start {args[0]}: {e.Message}";
                return;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var stop = cancel.Token.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            });
            var text = new StringBuilder();
            var lines = 0;
            var exit = process.WaitForExitAsync();
            while (true)
            {
                var finished = await System.Threading.Tasks.Task.WhenAny(exit, System.Threading.Tasks.Task.Delay(150)) == exit;
                var more = false;
                while (queue.TryDequeue(out var l))
                {
                    if (++lines <= OutputMax) text.AppendLine(l);
                    else if (lines == OutputMax + 1) text.AppendLine("… (more output not shown)");
                    more = true;
                }
                if (more) { output.Text = text.ToString().Replace("\r\n", "\n").TrimEnd(); Commit(); }
                if (finished) break;
            }
            var end = cancel.IsCancellationRequested ? "Stopped." : process.ExitCode != 0 ? $"Exited with code {process.ExitCode}." : lines == 0 ? "Done (no output)." : "";
            if (end.Length > 0) output.Text = (output.Text.Length > 0 ? output.Text + "\n" : "") + end;
            if (process.ExitCode != 0 && !cancel.IsCancellationRequested) Add("err", end);
        }
        finally
        {
            _command = null;
            CommandRunning = null;
            cancel.Dispose();
            Sol(U.Project)?.Touch();
            Commit();
        }
    }

    /// <summary>Splits a command line at spaces, keeping "quoted parts" together.</summary>
    public static List<string> SplitArgs(string line)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var ch in line)
        {
            if (ch == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (any) args.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else { current.Append(ch); any = true; }
        }
        if (any) args.Add(current.ToString());
        return args;
    }

    /// <summary>A program's full path: one given with folders, such as "./gradlew", is in the folder the command runs in, as in a shell.</summary>
    private static string LocateIn(string folder, string program)
    {
        if (Path.IsPathRooted(program) || !program.Contains('/') && !program.Contains('\\')) return Locate(program);
        var path = Path.GetFullPath(Path.Combine(folder, program));
        // On Windows, "gradlew" beside "gradlew.bat" is the script for other systems.
        return Extensions.Select(e => path + e).FirstOrDefault(File.Exists) ?? path;
    }

    /// <summary>What a program's file may end with.</summary>
    private static string[] Extensions => OperatingSystem.IsWindows()
        ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)
        : [""];

    /// <summary>A program's full path from PATH (with PATHEXT on Windows, so "npm" finds npm.cmd); else the name.</summary>
    private static string Locate(string program)
    {
        if (Path.IsPathRooted(program) || program.Contains('/') || program.Contains('\\')) return program;
        var exts = Extensions;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ext in exts)
            {
                try
                {
                    var path = Path.Combine(dir.Trim('"'), program + ext);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { }
            }
        return program;
    }
}
