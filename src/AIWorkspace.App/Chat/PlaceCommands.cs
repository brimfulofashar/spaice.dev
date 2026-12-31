using System.Text;
using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;
using static AIWorkspace.App.Base.Trouble;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Chat;

/// <summary>The commands that move around and show what is there.</summary>
[Part]
public sealed class PlaceCommands(AppData data, Activity activity, Solutions solutions, Tree tree, TaskBook book, Places places, CommandLog log, Workers workers,
    Navigation go, Conversation chat, PromptLine prompt, Finder finder, CommandList commands) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(0, "help", "[command]", "List the commands, or explain one", CmdHelp, _ => commands.All.Select(c => c.Name)),
        new(100, "cd", "[project:][/path | name | ..]", "Go to a feature (or a project); .. leaves an open task for its feature, or a feature for the one it is in; on its own, the root feature", CmdCd, finder.CdOptions),
        new(110, "ls", "", "List the sub-features and the tasks of this feature", CmdLs),
        new(600, "more", "", "Show more of what happened earlier in this feature or project", CmdMore),
        new(610, "clear", "", "Clear the command lines from this place in the chat", CmdClear),
    ];

    private Task CmdHelp(string args)
    {
        var name = args.Trim().TrimStart('/');
        if (name.Length > 0)
        {
            if (commands.Find(name.Replace("spaice:", "").ToLowerInvariant()) is { } c) log.Out(("/" + c.Name + " " + c.Args).TrimEnd() + "\n" + c.Help + ".");
            else if (prompt.IsAgentCommand(name)) log.Out($"/{name} is the agent's own command: it goes to the agent as the task's next prompt.");
            else if (workers.CurrentAgent.NotFromHere(name) is { } why) log.Err(why);
            else if (prompt.MayHave(name)) log.Out($"spaice has no /{name}. If {workers.CurrentAgent.Name} does, it goes to it as the task's next prompt.");
            else log.Err($"There's no command /{name}.");
            return Done;
        }
        var sb = new StringBuilder();
        sb.AppendLine("Plain text goes to the agent. /command runs one of these; !command runs one of the project's allowed commands.");
        sb.AppendLine("Chain commands with ; to run them in order, e.g. /cd /Banner; /tick; /publish. A command that fails stops the rest.");
        foreach (var c in commands.All) sb.AppendLine($"  {("/" + c.Name + " " + c.Args).TrimEnd(),-34} {c.Help}");
        if (prompt.AgentCommands.Count > 0)
            sb.AppendLine("The agent's own commands go to it as a prompt: " + string.Join(" ", prompt.AgentCommands.Select(c => "/" + c))
                          + (workers.CurrentAgent.OfferedCommands is null ? "\nWhere both have a name, the agent's wins: /spaice:<name> runs spaice's."
                              : $"\nSo does any other /command spaice doesn't have, such as one of your {workers.CurrentAgent.Name} skills."));
        sb.Append("Keys: Enter sends · Shift+Enter new line · ↑ ↓ history · Ctrl+R searches it · Tab completes · Esc stops · Alt+1 goes to the prompt · Alt+2–5 show a blade");
        log.Out(sb.ToString());
        return Done;
    }

    private Task CmdCd(string args)
    {
        var arg = args.Trim();
        var pid = data.U.Project;
        var colon = arg.IndexOf(':');
        if (colon >= 0)
        {
            var name = arg[..colon].Trim();
            var p = data.D.Projects.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ?? data.D.Projects.FirstOrDefault(x => x.Id == name);
            if (p is null)
            {
                log.Err($"There's no project “{name}”. " + (data.D.Projects.Count > 0 ? "Projects: " + string.Join(", ", data.D.Projects.Select(x => x.Name + ":")) : "Add one in the Projects blade."));
                return Done;
            }
            pid = p.Id;
            arg = arg[(colon + 1)..].Trim();
            if (arg.Length == 0)
            {
                go.SelectProject(pid);
                return Done;
            }
        }
        if (pid is null)
        {
            log.Err("Pick a project first: /cd <project>:" + (data.D.Projects.Count > 0 ? "  (" + string.Join(", ", data.D.Projects.Select(x => x.Name + ":")) + ")" : ""));
            return Done;
        }
        if (pid == data.U.Project && book.Task(data.U.Task) is { } open)
        {
            var (task, rest) = finder.LeaveTasks(arg);
            if (rest == ".") return Done;
            if (rest.Length == 0 && arg.Length > 0)
            {
                if (task is not null) go.SelectTask(task.Id);
                else go.SelectNode(open.Node);
                return Done;
            }
            arg = rest;
        }
        var target = finder.ResolveFeature(pid, pid == data.U.Project ? places.Here : null, arg, out var error);
        if (target is null) { log.Err(error); return Done; }
        if (pid != data.U.Project) go.SelectProject(pid);
        // To the feature an open task is in, too: that leaves the task.
        if (target.Id != data.U.Node || data.U.Task is not null) go.SelectNode(target.Id);
        return Done;
    }

    private Task CmdLs(string args)
    {
        if (data.U.Project is null)
        {
            log.Out(data.D.Projects.Count == 0 ? "No projects yet." : string.Join("\n", data.D.Projects.Select(p => $"  {p.Name}:")));
            return Done;
        }
        if (places.Here is not { } n)
        {
            log.Out(string.Join("\n", tree.TopNodes(data.U.Project).Select(x => $"  {x.Name}/")));
            return Done;
        }
        var sb = new StringBuilder();
        foreach (var k in tree.Kids(n.Id))
        {
            var count = data.D.Tasks.Count(t => t.Node == k.Id);
            sb.AppendLine($"  {k.Name}/" + (count > 0 ? new string(' ', Math.Max(2, 24 - k.Name.Length)) + Plural(count, "task") : ""));
        }
        var tasks = data.D.Tasks.Where(t => t.Node == n.Id).OrderBy(t => t.Time).ToList();
        finder.ListedTasks = tasks.Select(t => t.Id).ToList();
        for (var i = 0; i < tasks.Count; i++)
        {
            var t = tasks[i];
            var mark = t.Rejected ? "×" : t.Done ? "✔" : activity.IsRunning(t.Id) || activity.IsPlanning(t.Id) ? "●" : "○";
            sb.AppendLine($"{i + 1,3} {mark} {(t.Parent is not null ? "↳ " : "")}{t.Title}{(t.Rejected ? "   (rejected)" : "")}{(t.Id == data.U.Task ? "   ← open" : "")}");
        }
        if (n.IsTrunk && solutions.Sol(n.Project) is { } sol) sb.AppendLine("Releases: " + string.Join(", ", Safely(sol.Releases, []).Select(r => r.Name)));
        if (tasks.Count == 0) sb.AppendLine(n.IsTrunk ? "No questions asked here yet: type one about the project. Work goes in features." : "No tasks here yet: type a prompt to start one.");
        log.Out(sb.ToString().TrimEnd());
        return Done;
    }

    /// <summary>/clear: takes away the command lines this place shows. Those of other places, and what was said, stay.</summary>
    private Task CmdClear(string args)
    {
        var at = places.Place;
        var tasks = at.Task is not null ? places.Below(at) : null;
        var nodes = tasks is null ? places.Depths(at.Node) : [];
        log.ClearLines(x => x == at || (tasks is not null ? x.Task is { } t && tasks.ContainsKey(t) : x.Node is { } n && nodes.ContainsKey(n)));
        return Done;
    }

    /// <summary>/more: shows earlier blocks. It leaves no line of its own, which would take the chat back to its end.</summary>
    private Task CmdMore(string args)
    {
        if (chat.Chat().Earlier == 0) { log.Out("There's nothing earlier here."); return Done; }
        log.TakeBack();
        chat.ShowEarlier();
        return Done;
    }
}
