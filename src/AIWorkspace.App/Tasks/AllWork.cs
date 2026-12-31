using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Tasks;

/// <summary>What a task in the list of work needs: nothing (an agent is on it, or it waits), the user, or to be read once.</summary>
public enum WorkKind { Working, Waiting, You, Ended }

/// <summary>A task in the list of all work, wherever it is.</summary>
/// <param name="Number">What /jobs, /stop and /folder open call it; it keeps it as long as it is in the list.</param>
/// <param name="State">How it is doing, in a few words.</param>
/// <param name="Why">What it waits for, or what more there is to say.</param>
/// <param name="Overlaps">The files another open task changes too.</param>
public sealed record WorkItem(WorkTask Task, int Number, WorkKind Kind, string State, string? Why, IReadOnlyList<Overlap> Overlaps, bool CanStop, bool HasFolder);

/// <summary>The list of all work: every task an agent is on, that waits for something, or that waits for the user, in all projects.</summary>
[Part]
public sealed class AllWork(AppData data, Activity activity, Solutions solutions, Tree tree, TaskBook book, CommandLog log, Workers workers, AgentTurns agents,
    Overlaps overlaps, JobList jobs, Navigation go, StrayEdits strayEdits, HandOvers handOvers, Plans plans)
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
            _ when activity.IsBuilding(t.Id) => BuildingText(t),
            _ when book.WaitsFor(t) is { } asked => $"waiting for a change in /{asked.Feature}",
            _ when agents.IsWaiting(t.Id) => "waiting for its turn",
            _ when activity.IsPlanning(t.Id) => "planning",
            _ when activity.IsRecording(t.Id) => "recording",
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
        var found = new List<(WorkTask Task, WorkKind Kind, string State, string? Why)>();
        foreach (var t in data.D.Tasks)
            if (HowIs(t) is var (kind, state, why)) found.Add((t, kind, state, why));
        var listed = found.Select(x => x.Task.Id).Concat(jobs.Jobs.Select(j => j.Task)).ToHashSet(StringComparer.Ordinal);
        jobs.KeepNumbers(listed);
        return found.Select(x => new WorkItem(x.Task, jobs.NumberFor(x.Task.Id), x.Kind, x.State, x.Why, overlaps.OverlapsOf(x.Task), CanStop(x.Task), x.Task is { Own: true, Base: not null }))
            .OrderBy(x => x.Kind).ThenBy(x => x.Number).ToList();
    }

    /// <summary>How a task is doing, when it belongs in the list.</summary>
    private (WorkKind Kind, string State, string? Why)? HowIs(WorkTask t)
    {
        if (activity.IsRecording(t.Id)) return (WorkKind.Working, "recording", null);
        if (activity.IsClosing(t.Id)) return (WorkKind.Working, Workers.ClosingText(t), null);
        if (t.Rejected) return null;
        if (agents.IsWaiting(t.Id)) return (WorkKind.Waiting, "waiting for its turn", agents.TurnText(t));
        if (activity.IsRunning(t.Id))
        {
            var part = t.PartOf is { } id && book.Task(id) is { } whole ? $"part of the plan of “{whole.Title}”" : book.Task(t.AskedBy) is { } asker && book.WaitsFor(asker) == t ? $"“{asker.Title}” in /{asker.Feature} waits for it" : null;
            return (WorkKind.Working, activity.IsPreparing(t.Id) ? "making its folder ready" : activity.IsPlanning(t.Id) ? "planning" : book.IsQuestion(t) ? "answering" : "working",
                workers.MakesFor(t) is { } made ? $"makes the change it needs in /{made.Feature}, “{made.Title}”" : part);
        }
        if (workers.MakerOf(t) is { } maker) return (WorkKind.Working, "working", $"made by “{maker.Title}” in /{maker.Feature}, which needs it");
        if (activity.IsBuilding(t.Id))
            return (WorkKind.Waiting, BuildingText(t), book.PartsOf(t).Where(x => activity.IsInHand(x.Id)).ToList() is { Count: > 0 } going ? "waits for " + Listed(going.Select(x => $"“{x.Title}” in /{x.Feature}").ToList()) : null);
        if (handOvers.HandOverOf(t) is { } asked)
        {
            var there = asked.Task.Feature;
            if (asked.Asks) return (WorkKind.You, $"needs an answer about /{there}", asked.Begun ? $"“{asked.Task.Title}” there isn't marked as done" : OneLine(asked.Task.Queued ?? asked.Task.Title, 160));
            var (_, by) = asked.Begun ? default : handOvers.HeldBy(t, asked.Task);
            return (WorkKind.Waiting, $"waiting for a change in /{there}", $"waits for “{asked.Task.Title}” there" + (by is null ? "" : $", which starts when “{by.Title}” is out of the way"));
        }
        if (t.Plan is not null) return (WorkKind.You, "plan to review", null);
        // Nobody has begun it: what it waits for is in the list.
        if (t is { Done: false, Queued: not null } && t.Parts is null) return null;
        if (!t.Done && plans.PlanStatus(t) is var (status, waiting)) return (WorkKind.You, waiting is null ? "its plan can go on" : "its plan waits", OneLine(status, 200));
        if (strayEdits.StraysOf(t).Count > 0) return (WorkKind.You, "changed other features' files", string.Join(", ", strayEdits.StraysOf(t).Take(3).Select(x => $"{x.Path} (/{x.Feature})")));
        // While the plan goes on with other parts, the plan itself doesn't say that this one needs a look.
        if (t.PartOf is { } plan && activity.IsBuilding(plan) && workers.LeftOff(t))
            return (WorkKind.You, "its plan waits for it", activity.IsTroubled(t.Id) && t.Messages.FindLast(m => m.Who == "error") is { } trouble && trouble.Text != Rules.StoppedText ? OneLine(trouble.Text, 160) : "check it, and mark it as done");
        var job = jobs.JobFor(t);
        if (job?.End == JobEnd.Problem) return (WorkKind.You, "problem", t.Messages.FindLast(m => m.Who == "error") is { } e ? OneLine(e.Text, 160) : null);
        if (!t.Done && book.HasEdits(t)) return (WorkKind.You, activity.IsTroubled(t.Id) ? "stopped, with edits not recorded yet" : "edits not recorded yet", null);
        return job?.End switch
        {
            null => null,
            JobEnd.Answered => (WorkKind.Ended, "answered", null),
            JobEnd.Recorded => (WorkKind.Ended, "recorded", null),
            _ => (WorkKind.Ended, "finished", null),
        };
    }

    /// <summary>Which parts of its plan are being built: "building parts 1 and 2 of 4".</summary>
    private string BuildingText(WorkTask t)
    {
        var parts = book.PartsOf(t);
        var going = parts.Where(x => activity.IsInHand(x.Id)).ToList();
        if (going.Count == 0) return "building its plan";
        return $"{(going.TrueForAll(x => agents.IsWaiting(x.Id)) ? "waiting for its turn to build" : "building")} {(going.Count == 1 ? "part" : "parts")} {Listed(going.Select(x => (parts.IndexOf(x) + 1).ToString()).ToList())} of {parts.Count}";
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
            activity.Stop(t.Id);
            return "Stopping the agent. What it already changed stays in the task's folder.";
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
