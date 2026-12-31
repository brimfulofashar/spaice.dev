using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Tasks;

/// <summary>The commands for tasks.</summary>
[Part]
public sealed class TaskCommands(AppData data, Solutions solutions, Tree tree, TaskBook book, Places places, CommandLog log, Workers workers, AgentTurns agents,
    TaskFolders folders, JobList jobs, Navigation go, SolutionFolder solution, RepositoryNotes notes, HandOvers handOvers, Plans plans,
    Planning planning, Rejecting rejecting, Reopening reopening, SubTasks subTasks, AllWork work, Finder finder) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(200, "task", "[<number | title> | sub <title> | rename <title> | delete]", "Open a task listed by /ls, add a sub-task, rename or delete it", CmdTask, _ => (places.Here is { } n ? data.D.Tasks.Where(t => t.Node == n.Id).OrderBy(t => t.Time).Select(t => t.Title) : []).Concat(["sub ", "rename ", "delete"])),
        new(210, "new", "", "Start a new task: your next prompt starts it", CmdNew),
        new(220, "plan", "[go | here | cancel | next | move <n> <feature> | open]", "Show the task's plan, or answer it", CmdPlan, _ => ["go", "here", "cancel", "next", "move ", "open"]),
        new(230, "handover", "[go | wait | here | open | drop]", "Show the change in another feature this task waits for, or say how it goes on: go makes it now, wait holds it until the edits there are recorded, here has it made in this task's own feature, open goes to its task, drop goes on without it", CmdHandOver, _ => ["go", "wait", "here", "open", "drop"]),
        new(240, "done", "[here | move]", "Mark the task as done: records its edits into the feature. Edits to files that mainly belong to another feature are asked about: here records them with this task, move in that feature", CmdDone, _ => ["here", "move"]),
        new(250, "reject", "[<why>]", "Close the task without recording what it changed. It stays in the list with its chat and its edits, to look at; reopen takes it up again", CmdReject),
        new(260, "reopen", "", "Mark the task as not done, to give it more prompts; one that was rejected gets its edits back", CmdReopen),
        new(290, "discard", "", "Throw away the task's edits not recorded yet, or those in the solution folder (asks first)", CmdDiscard),
        new(300, "folder", "[open [<number>] | show]", "Say where the task's files and the solution folder are; open opens that folder, or with a number that of the task /jobs lists under it; show puts this feature's files in the solution folder", CmdFolder, _ => ["open", "show"]),
        new(590, "jobs", "[<number> | open | close | clear | most <n>]", "List all work: what agents are on, what waits and for whom, and what waits for you; with a number, go to it; open shows the list in a drawer and close shuts it; clear drops the ended ones; most says how many agents may work at once", CmdJobs, _ => [.. work.Work().Select(w => w.Number.ToString()), work.WorkOpen ? "close" : "open", "clear", "most "]),
    ];

    private Task CmdDiscard(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p) { log.Err("Pick a project first."); return Done; }
        if (book.Task(data.U.Task) is { } t && book.TaskSubtree(t.Id).Select(book.Task).OfType<WorkTask>().Any(x => x.Own && (book.HasEdits(x) || workers.IsBusy(x))))
        {
            if (book.TaskSubtree(t.Id).Select(book.Task).OfType<WorkTask>().Any(workers.IsBusy)) { log.Err("The agent is working on this task. /stop it first."); return Done; }
            solution.AskDiscardEdits(t);
            log.SayAnswer();
            return Done;
        }
        if (workers.IsRunningIn(p.Id)) { log.Err("An agent is working in the solution folder. /stop it first."); return Done; }
        if (workers.InUse(p.Id) is { } use) { log.Err(use); return Done; }
        if (solutions.Sol(p.Id) is not { IsDirty: true }) { log.Out("There are no edits waiting to be recorded here."); return Done; }
        solution.AskDiscardEdits(p.Id);
        log.SayAnswer();
        return Done;
    }

    /// <summary>/folder: where the files are, opens that folder, or puts this feature in the solution folder.</summary>
    private Task CmdFolder(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p || solutions.Sol(p.Id) is not { } s) { log.Err("Pick a project first."); return Done; }
        var t = book.Task(data.U.Task);
        var verb = args.Trim().ToLowerInvariant();
        switch (verb)
        {
            case "":
                log.Out((t is { Own: true, Base: not null } ? $"This task's folder: {folders.FolderPath(t)}\n" : "") + $"The solution folder: {p.Folder}, with the files of /{s.Head}");
                return Done;
            case "open":
                solution.OpenFolder(t is null ? p.Folder : folders.WorkFolder(t));
                return Done;
            case var _ when verb.StartsWith("open ", StringComparison.Ordinal):
                if (work.Numbered(verb["open ".Length..].Trim()) is { } numbered) solution.OpenFolder(folders.WorkFolder(numbered));
                return Done;
            case "show":
                if (places.Here is not { } n) { log.Err("Pick a feature first."); return Done; }
                return solution.ShowInFolder(n);
            default:
                log.Err("/folder says where the files are; /folder open opens this task's folder, or the solution's; /folder show puts this feature in the solution folder.");
                return Done;
        }
    }

    /// <summary>/jobs most: how many agents may work at once.</summary>
    private void CmdMost(string args)
    {
        if (args.Length == 0) { log.Out($"{Plural(data.U.AtOnce, "agent")} may work at once; further prompts wait for their turn. /jobs most <number> changes it."); return; }
        if (!int.TryParse(args, out var most) || most is < 1 or > AgentTurns.MostAtOnce) { log.Err($"/jobs most <number>, from 1 to {AgentTurns.MostAtOnce}."); return; }
        data.U.AtOnce = most;
        agents.NextTurns();
        log.Out($"{Plural(most, "agent")} may work at once.");
    }

    /// <summary>/handover: what the task waits for in another feature, or how that goes on.</summary>
    private async Task CmdHandOver(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (handOvers.HandOverOf(t) is not { } status) { log.Out("This task waits for no change in another feature."); return; }
        var verb = args.Trim().ToLowerInvariant();
        if (verb is "go" or "wait" or "here" && status.Begun) { log.Err($"It is begun already. /handover open goes to “{status.Task.Title}”."); return; }
        switch (verb)
        {
            case "":
                log.Out(status.Text + (status.Begun ? "\n/handover open goes there; /handover drop stops waiting for it."
                    : $"\nAnswer with /handover go{(status.CanWait ? ", /handover wait" : "")}, /handover here (in /{t.Feature} after all) or /handover drop."));
                break;
            case "go": await handOvers.HandOverGo(t.Id); break;
            case "wait" when !status.CanWait: log.Err("There are no edits to wait for, or their task waits for this one."); break;
            case "wait": handOvers.HandOverWait(t.Id); break;
            case "here": await handOvers.HandOverHere(t.Id); break;
            case "open": go.GoTo(status.Task); break;
            case "drop": handOvers.HandOverDrop(t.Id); break;
            default: log.Err("/handover [go | wait | here | open | drop]"); break;
        }
    }

    /// <summary>/jobs: lists all work, goes to one of them, opens or closes the drawer with them, drops the reports of what ended, or says how many agents may work at once.</summary>
    private Task CmdJobs(string args)
    {
        var a = args.Trim();
        if (a.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            jobs.ForgetEnded();
            data.Refresh();
        }
        else if (a.Split(' ')[0].Equals("most", StringComparison.OrdinalIgnoreCase)) CmdMost(a["most".Length..].Trim());
        else if (a.Length == 0) log.Out(work.WorkLines() is { Length: > 0 } lines ? lines : AllWork.NoWork);
        else if (a.Equals("open", StringComparison.OrdinalIgnoreCase)) work.ShowWork(true);
        else if (a.Equals("close", StringComparison.OrdinalIgnoreCase)) work.ShowWork(false);
        else if (work.Numbered(a) is { } t)
        {
            // The drawer would lie over what the user goes to see.
            work.ShowWork(false);
            go.GoTo(t);
        }
        return Done;
    }

    private Task CmdTask(string args)
    {
        var a = args.Trim();
        // /task sub <title>, /task rename <title> and /task delete act on the open task; anything else names a task to open.
        var (verb, rest) = Word(a);
        if (verb is "sub" or "rename" && rest.Length > 0 || verb == "delete" && rest.Length == 0)
        {
            if (book.Task(data.U.Task) is not { } open) { log.Err("Open a task first: /ls lists them, /task <number> opens one."); return Done; }
            if (verb == "sub") subTasks.AddSubTask(open.Id, rest);
            else if (verb == "rename") notes.RenameTask(open, rest);
            else { subTasks.AskDeleteTask(); log.SayAnswer(); }
            return Done;
        }
        if (a.Length == 0)
        {
            log.Out(book.Task(data.U.Task) is { } open ? $"Open: {open.Title}" : "No task is open: your next prompt starts one.");
            return Done;
        }
        WorkTask? pick;
        if (int.TryParse(a, out var i))
        {
            if (i < 1 || i > finder.ListedTasks.Count) { log.Err($"There's no task {i} in the last /ls."); return Done; }
            pick = book.Task(finder.ListedTasks[i - 1]);
        }
        else
        {
            var subtree = tree.Node(data.U.Node) is { } n ? tree.Subtree(n.Id).ToHashSet() : null;
            var pool = data.D.Tasks.Where(t => subtree?.Contains(t.Node) ?? t.Project == data.U.Project).OrderBy(t => t.Time).ToList();
            pick = pool.FirstOrDefault(t => t.Title.Equals(a, StringComparison.OrdinalIgnoreCase))
                   ?? pool.FirstOrDefault(t => t.Title.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                   ?? pool.FirstOrDefault(t => t.Title.Contains(a, StringComparison.OrdinalIgnoreCase));
        }
        if (pick is null) { log.Err($"No task here matches “{a}”. /ls lists them."); return Done; }
        if (pick.Node != data.U.Node && !(tree.Node(data.U.Node) is { } at && tree.Subtree(at.Id).Contains(pick.Node))) go.SelectNode(pick.Node);
        go.SelectTask(pick.Id);
        return Done;
    }

    private Task CmdNew(string args)
    {
        if (places.Here is not { Feature.Length: > 0 } n) { log.Err("Pick a feature first: /cd <feature>"); return Done; }
        if (n.Id != data.U.Node) go.SelectNode(n.Id);
        else go.ClearTask();
        log.Out($"Your next prompt starts a new task in /{n.Feature}.");
        return Done;
    }

    private async Task CmdDone(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (t.Rejected) { log.Out("It was rejected. /reopen it first, to go on with it or to record what it changed."); return; }
        if (t.Done) { log.Out("It's done already. /reopen gives it more prompts."); return; }
        var where = args.Trim().ToLowerInvariant();
        if (where is not ("" or "here" or "move")) { log.Err("/done [here | move]: here records edits to other features' files with this task, move records them in those features."); return; }
        await reopening.ToggleDone(t.Id, where.Length > 0 ? where : null);
    }

    private async Task CmdReopen(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (!t.Done) { log.Out("It's open already."); return; }
        await reopening.ToggleDone(t.Id);
    }

    private async Task CmdReject(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (t.Rejected) { log.Out("It was rejected already. /reopen takes it up again."); return; }
        if (t.Done) { log.Err("This task is done: what it did is in its feature. Start a new task to take it out or change it."); return; }
        await rejecting.Reject(t.Id, args);
    }

    private async Task CmdPlan(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (t.Rejected) { log.Err("This task was rejected. /reopen it to go on with its plan."); return; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                if (t.Plan is { } plan)
                    log.Out("Where this work goes, in build order:\n"
                        + string.Join("\n", TaskPlans.Steps(plan, t.Feature).Select(x => $"{(x.Number > 0 ? x.Number + "." : ""),4} /{x.Part.Feature}{(x.Part.New ? " (new)" : "")}: {(x.Part.Work.Length > 0 ? x.Part.Work : "holds the new features below")}{(x.Begins is null ? "" : $" ({x.Begins})")}"))
                        + "\nAnswer with /plan go, /plan here (all in this feature) or /plan cancel.");
                else if (plans.PlanStatus(t) is var (status, _)) log.Out(status);
                else log.Out("This task has no plan.");
                break;
            case "go" when t.Plan is not null: await planning.ApproveTaskPlan(t.Id); break;
            case "here" when t.Plan is not null: await planning.AllHere(t.Id); break;
            case "cancel" when t.Plan is not null: planning.CancelTaskPlan(t.Id); break;
            case "open":
                if (plans.PlanStatus(t) is (_, { } waiting)) { go.SelectNode(waiting.Node); go.SelectTask(waiting.Id); }
                else log.Err("No part of the plan is waiting on another task.");
                break;
            case var m when m.StartsWith("move ", StringComparison.Ordinal) && t.Plan is { } parts:
            {
                var (num, where) = Word(args.Trim()[5..]);
                // The numbers are those the plan shows: a new feature that only holds others has none.
                var steps = TaskPlans.Steps(parts, t.Feature);
                if (!int.TryParse(num, out var i) || i < 1 || steps.Find(x => x.Number == i).Part is not { } part || where.Length == 0) { log.Err($"/plan move <1–{steps.Max(x => x.Number)}> <feature>"); break; }
                if (part.Feature == t.Feature) { log.Err("That part is this task's own: it stays in its feature."); break; }
                var to = where.Trim('/');
                var all = solutions.Sol(t.Project)?.Features().Select(f => f.Name).ToList() ?? [];
                var match = all.FirstOrDefault(f => f.Equals(to, StringComparison.OrdinalIgnoreCase))
                            ?? all.FirstOrDefault(f => f.EndsWith("/" + to, StringComparison.OrdinalIgnoreCase));
                if (match is null) { log.Err($"There's no feature “{where}”."); break; }
                planning.MovePart(t.Id, part.Feature, match);
                break;
            }
            case "next" or "continue":
                if (plans.CanContinuePlan(t)) await plans.ContinuePlan(t.Id);
                else log.Err("The plan can't go on now.");
                break;
            default:
                log.Err(t.Plan is null ? "This task has no plan waiting for an answer." : "Answer with /plan go, /plan here or /plan cancel.");
                break;
        }
    }
}
