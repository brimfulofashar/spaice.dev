using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Tasks;

/// <summary>A task in the list of all work, wherever it is.</summary>
/// <param name="Number">What /jobs, /stop and /folder open call it; it keeps it as long as it is in the list.</param>
/// <param name="State">How it is doing, in a few words.</param>
/// <param name="Why">What it waits for, or what more there is to say.</param>
/// <param name="Overlaps">The files another open task changes too.</param>
public sealed record WorkItem(WorkTask Task, int Number, WorkKind Kind, string State, string? Why, IReadOnlyList<Overlap> Overlaps, bool CanStop, bool HasFolder);

/// <summary>The list of all work: every task an agent is on, that waits for something, or that waits for the user, in all projects.</summary>
[Part]
public sealed class AllWork(AppData data, Activity activity, Solutions solutions, Tree tree, TaskBook book, CommandLog log, AgentTurns agents,
    Overlaps overlaps, JobList jobs, Navigation go, HandOvers handOvers, Plans plans, TaskStates states)
{
    public const string NoWork = "Nothing is going on, and nothing waits for you.";

    /// <summary>A job in a line, how it goes first since a narrow chat cuts the end: "finished: Order form in /Shop".</summary>
    public string JobText(Job job)
    {
        if (book.Task(job.Task) is not { } t) return "";
        var where = WhereIs(t);
        var state = job.End switch
        {
            JobEnd.Finished => "finished",
            JobEnd.Answered => "answered",
            JobEnd.Recorded => "recorded",
            JobEnd.Plan => "plan to review",
            JobEnd.Waiting when book.WaitsFor(t) is { } asked => $"needs an answer about /{asked.Feature}",
            JobEnd.Waiting => plans.PlanStatus(t) is { Waiting: { } part } ? $"plan waits for “{OneLine(part.Title, 40)}”" : "plan can go on",
            JobEnd.Problem => "problem",
            _ when activity.IsBuilding(t.Id) => plans.BuildingText(t),
            _ when book.WaitsFor(t) is { } asked => $"waiting for a change in /{asked.Feature}",
            _ when agents.IsWaiting(t.Id) => "waiting for its turn",
            _ when activity.IsPlanning(t.Id) => "planning",
            _ when activity.IsRecording(t.Id) => "recording",
            _ when activity.IsTesting(t.Id) => "testing",
            _ => book.IsQuestion(t) ? "answering" : "working",
        };
        return $"{state}: {OneLine(t.Title, 60)}" + (where is null ? "" : " in " + where);
    }

    /// <summary>A click that goes to a task. It shows in the chat as the command that does the same.</summary>
    public void Visit(string id)
    {
        if (book.Task(id) is not { } t) return;
        log.Echo(GoToCommand(t));
        go.GoTo(t);
    }

    /// <summary>The task that a task was made for, while it's there: the one whose plan it is a part of, or that asked for it.</summary>
    public WorkTask? MadeFor(WorkTask t) => book.Task(t.PartOf ?? t.AskedBy);

    /// <summary>Says which task that is, for the link that leads there.</summary>
    public string? MadeForText(WorkTask t)
        => MadeFor(t) is { } from ? $"{(t.PartOf is null ? "asked for by" : "part of")} “{from.Title}”" : null;

    /// <summary>The command that opens a task from here: one elsewhere needs its feature first.</summary>
    public string GoToCommand(WorkTask t)
        => (tree.Node(data.U.Node) is { } n && tree.Subtree(n.Id).Contains(t.Node) ? "" : $"/cd /{t.Feature}; ") + "/task " + t.Title;

    /// <summary>All work, what is going on first.</summary>
    public IReadOnlyList<WorkItem> Work()
    {
        var found = new List<(WorkTask Task, TaskState State)>();
        foreach (var t in data.D.Tasks)
            if (states.InWork(t) is { } state) found.Add((t, state));
        var listed = found.Select(x => x.Task.Id).Concat(jobs.Jobs.Select(j => j.Task)).ToHashSet(StringComparer.Ordinal);
        jobs.KeepNumbers(listed);
        return found.Select(x => new WorkItem(x.Task, jobs.NumberFor(x.Task.Id), x.State.Kind, x.State.Listed!, x.State.Why, overlaps.OverlapsOf(x.Task), CanStop(x.Task), x.Task is { Own: true, Base: not null }))
            .OrderBy(x => x.Kind).ThenBy(x => x.Number).ToList();
    }

    /// <summary>Where a task is, seen from the picked project: "/Banner", or "shop:/Banner" in another. Null for a question about this one.</summary>
    public string? WhereIs(WorkTask t)
    {
        var other = t.Project != data.U.Project ? solutions.Proj(t.Project)?.Name : null;
        return book.IsQuestion(t) ? other : (other is null ? "" : other + ":") + "/" + t.Feature;
    }

    /// <summary>How much there is of each kind of work, for the window's top bar: "2 working", "1 for you".</summary>
    public static IReadOnlyList<(WorkKind Kind, string Text)> WorkCounts(IEnumerable<WorkItem> work)
        => work.GroupBy(w => w.Kind).OrderBy(g => g.Key)
            .Select(g => (g.Key, $"{g.Count()} {g.Key switch { WorkKind.Working => "working", WorkKind.Waiting => "waiting", WorkKind.You => "for you", _ => "ended" }}")).ToList();

    /// <summary>Whether something is going on for a task that can be stopped.</summary>
    private bool CanStop(WorkTask t) => activity.IsRunning(t.Id) || book.WaitsFor(t) is not null || plans.CanStopPlan(t);

    /// <summary>
    /// Stops what goes on for a task. One that waits for another isn't at work itself: the parts of its plan, or the change
    /// it waits for, are stopped, or not begun at all. Returns what was stopped, or null when nothing was.
    /// </summary>
    public string? StopWorkOn(WorkTask t)
    {
        if (activity.IsRunning(t.Id))
        {
            var what = activity.IsTesting(t.Id) ? "tests" : "agent";
            activity.Stop(t.Id);
            return $"Stopping the {what}. What was already changed stays in the task's folder.";
        }
        if (plans.PartsAtWork(t) is { Count: > 0 } parts)
        {
            plans.Halt(t.Id);
            foreach (var part in parts) activity.Stop(part.Id);
            return $"Stopping the work on {Listed(parts.Select(x => $"“{x.Title}” in /{x.Feature}").ToList())}. The rest of the plan waits.";
        }
        if (book.WaitsFor(t) is not { } waited) return null;
        if (!activity.IsRunning(waited.Id))
        {
            handOvers.HandOverDrop(t.Id);
            return "";
        }
        activity.Stop(waited.Id);
        return $"Stopping the work on “{waited.Title}” in /{waited.Feature}.";
    }

    /// <summary>Whether the drawer with the list of work is open. It isn't kept: spaice opens without it.</summary>
    public bool WorkOpen { get; private set; }

    /// <summary>Opens or closes the drawer with the list of work.</summary>
    public void ShowWork(bool open)
    {
        WorkOpen = open;
        data.Commit();
    }

    /// <summary>The task with a number in the list; says so when there is none.</summary>
    public WorkTask? Numbered(string number)
    {
        if (int.TryParse(number, out var n) && Work().FirstOrDefault(w => w.Number == n) is { } item) return item.Task;
        log.Err($"There's no job {number}. /jobs lists them.");
        return null;
    }

    /// <summary>The list as text, for /jobs.</summary>
    public string WorkLines()
        => string.Join('\n', Work().OrderBy(w => w.Number).Select(w => $"[{w.Number}] {w.State}: {OneLine(w.Task.Title, 60)}" + (WhereIs(w.Task) is { } where ? " in " + where : "")
            + (w.Why is null ? "" : "\n    " + w.Why) + string.Concat(w.Overlaps.Select(o => "\n    " + overlaps.OverlapText(o)))));
}
