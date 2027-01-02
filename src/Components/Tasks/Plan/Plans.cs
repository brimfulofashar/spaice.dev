using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>Builds the parts of a plan that was approved, those that don't need each other at the same time.</summary>
[Part]
public sealed class Plans(AppData data, Activity activity, Solutions solutions, TaskBook book, Workers workers, AgentTurns agents, JobList jobs, Runs runs,
    Completing completing, Hooks hooks) : IFollowsTasks, IKnowsTasks, ISplitsWork, IBriefs
{
    int IHook.Order => 2;   // after what was handed over

    /// <summary>The plans the user stopped: what is being recorded ends, and nothing else begins.</summary>
    private readonly HashSet<string> _halted = new(StringComparer.Ordinal);

    /// <summary>Set for a plan that is building to look again for parts that can begin.</summary>
    private readonly Dictionary<string, TaskCompletionSource> _lookAgain = new(StringComparer.Ordinal);

    public void Halt(WorkTask t) => _halted.Add(t.Id);

    /// <summary>A plan that is building looks what can begin now.</summary>
    private void LookAgain(string plan) => _lookAgain.GetValueOrDefault(plan)?.TrySetResult();

    /// <summary>
    /// A part may have been rejected, so that its plan doesn't wait for it. One that ended waits for the user: that starts
    /// no agent.
    /// </summary>
    public void Freed(string project, WorkTask? but = null)
    {
        foreach (var plan in _lookAgain.Keys.Where(id => book.Task(id)?.Project == project).ToList()) LookAgain(plan);
    }

    /// <summary>The tasks of a plan's parts, in its order, the task itself last.</summary>
    public List<WorkTask> PartsOf(WorkTask t) => (t.Parts ?? []).Select(x => book.Task(x.Task)).OfType<WorkTask>().ToList();

    /// <summary>The plan's parts that can begin: nothing was begun for them yet, and all they need is done.</summary>
    public List<WorkTask> ReadyParts(WorkTask t)
        => t.Parts is not { } plan ? []
            : plan.Where(x => book.Task(x.Task) is { Done: false, Queued: not null } part && part != t && !workers.IsBusy(part) && TaskPlans.Needs(plan, x).TrueForAll(y => book.Task(y.Task) is not { } needed || needed.Done && !activity.IsInHand(needed.Id)))
                .Select(x => book.Task(x.Task)!).ToList();

    /// <summary>Whether all parts of a task's plan are done, so that only the task itself is left.</summary>
    private bool PartsDone(WorkTask t) => PartsOf(t).TrueForAll(x => x == t || x.Done);

    /// <summary>Whether a task's approved plan can go on: a part can begin, or the task itself can, and the plan isn't building.</summary>
    public bool CanContinuePlan(WorkTask t)
        => t is { Parts: not null, Rejected: false } && !activity.IsBuilding(t.Id) && activity.Shaping(t.Project) is null && !workers.IsBusy(t) && (ReadyParts(t).Count > 0 || PartsDone(t) && t.Queued is not null);

    /// <summary>
    /// Where a task's plan is, for its chat: the parts being built, the next ones, and those that have to be marked as done
    /// before the rest goes on (with the first of those tasks, to open it). Null when there's no plan, or only the task itself is left.
    /// </summary>
    public (string Text, WorkTask? Waiting)? PlanStatus(WorkTask t)
    {
        if (t.Parts is null || t.Rejected) return null;
        var tasks = PartsOf(t);
        var open = tasks.Where(x => x != t && !x.Done).ToList();
        var building = activity.IsBuilding(t.Id);
        var lines = new List<string>();
        if (building)
        {
            var going = tasks.Where(x => activity.IsInHand(x.Id)).ToList();
            string Number(WorkTask x) => $"part {tasks.IndexOf(x) + 1}";
            if (going is [var one])
                lines.Add(activity.IsRunning(one.Id)
                    ? $"Building {Number(one)} of {tasks.Count}: “{one.Title}” in /{one.Feature}…"
                    : $"Recording {Number(one)} of {tasks.Count}, “{one.Title}”, in /{one.Feature}…");
            else if (going.Count > 1)
                lines.Add($"Building {going.Count} of {tasks.Count} parts at the same time:"
                    + string.Concat(going.Select(x => $"\n- {Number(x)}, “{x.Title}” in /{x.Feature}: {(agents.IsWaiting(x.Id) ? "waits for its turn" : activity.IsRunning(x.Id) ? "being built" : "being recorded")}")));
        }
        else if (open.Count == 0) return t.Queued is not null ? (tasks.Exists(x => x.Rejected) ? "No part is left to build: this task is next." : "The parts are built: this task is next.", null) : null;
        var left = open.Where(workers.LeftOff).ToList();
        var idle = left.Where(x => !book.IsHanding(x) && !workers.IsBusy(x)).ToList();
        string Named(IEnumerable<WorkTask> some) => Listed(some.Select(x => $"“{x.Title}” in /{x.Feature}").ToList());
        foreach (var x in left.Except(idle))
            lines.Add($"{Named([x])} {(book.IsHanding(x) ? "waits for a change in another feature" : "is being worked on")}. The plan goes on when it is done.");
        if (idle.Count == 1)
            lines.Add($"Waiting for {Named(idle)}: it isn't marked as done (it was stopped, had a problem, or was reopened). Check it and mark it as done to record it; the plan then goes on by itself.");
        else if (idle.Count > 1)
            lines.Add($"Waiting for {Named(idle)}: they aren't marked as done (they were stopped, had a problem, or were reopened). Check each and mark it as done to record it; the plan then goes on by itself.");
        if (!building && ReadyParts(t) is { Count: > 0 } next)
            lines.Add($"Next{(next.Count > 1 ? ", at the same time" : "")}: {Named(next)}."
                + string.Concat(next.Where(x => activity.IsTroubled(x.Id)).Select(x => x.Messages.FindLast(m => m.Who == "error")).OfType<Message>().Select(m => m.Text).Where(why => why != Rules.StoppedText).Distinct().Select(why => "\nIt couldn't begin: " + OneLine(why, 200))));
        return lines.Count == 0 ? null : (string.Join('\n', lines), idle.FirstOrDefault() ?? left.FirstOrDefault());
    }

    /// <summary>
    /// Builds the plan's parts, each in a task in its feature that is recorded (marked as done) when the agent finishes
    /// it. A part begins once all it needs is done, so those that don't need each other are built at the same time, as
    /// far as agents may (see <see cref="AgentTurns.Turn"/>). One that failed, was stopped, or is open for more prompts holds up only
    /// those that need it, and the task itself, which comes last and stays open. When nothing more can begin the plan
    /// ends here; Continue, or marking what holds it up as done, picks it up again.
    /// </summary>
    public async Task ContinuePlan(string id)
    {
        if (book.Task(id) is not { Parts: not null } t || solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return;
        if (activity.Builds(t.Id) is not { } building) return;   // already going
        _halted.Remove(t.Id);
        jobs.JobStarts(t);
        var (begun, going) = (new HashSet<string>(StringComparer.Ordinal), new List<Task>());
        try
        {
            while (true)
            {
                var again = _lookAgain[t.Id] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // One that couldn't begin isn't tried over and over.
                if (!_halted.Contains(t.Id))
                    foreach (var part in ReadyParts(t).Where(x => begun.Add(x.Id)).ToList()) going.Add(BuildPart(part, p, s));
                if (going.Count == 0) break;
                data.Commit();
                await Task.WhenAny([.. going, again.Task]);
                foreach (var ended in going.Where(x => x.IsCompleted).ToList())
                {
                    going.Remove(ended);
                    await ended;
                }
            }
            if (_halted.Contains(t.Id) || !PartsDone(t) || t.Queued is null) return;
            // The task's own turn: it isn't a part being built, and takes prompts from here as any task does.
            building.Dispose();
            await runs.RunQueued(t, p, s);
        }
        finally
        {
            building.Dispose();
            _lookAgain.Remove(t.Id);
            // The task's own turn has told how it ended; before that, the plan stopped at a part.
            if (!book.IsHanding(t) && !workers.IsBusy(t) && jobs.IsOn(t)) jobs.JobEnds(t, PlanStatus(t) is null ? null : JobEnd.Waiting);
            data.Commit();
            foreach (var x in hooks.Of<IFollowsTasks>()) x.Freed(p.Id);
        }
    }

    /// <summary>Has one part built, and records it when the agent finished it.</summary>
    private async Task BuildPart(WorkTask part, Project p, Solution s)
    {
        var text = part.Queued;
        using var inHand = activity.TakesInHand(part.Id);
        if (!await runs.RunQueued(part, p, s))
        {
            // Nothing was done for it: it was stopped before its turn came, or the agent couldn't start. It can begin another time.
            if (part is { Session: null, Edited: false, Done: false } && !book.IsHanding(part)) part.Queued = text;
            return;
        }
        // It waits for another feature: it is recorded when it has gone on and finished, and the plan goes on with it.
        if (book.IsHanding(part)) part.Auto = true;
        else if (!part.Done) await completing.MarkDone(part.Id, byPlan: true);
    }

    /// <summary>A part of a plan was marked as done: the plan goes on with what needed it, beside the parts it is still building.</summary>
    public async Task Settled(WorkTask part)
    {
        if (book.Task(part.PartOf) is not { } whole) return;
        if (activity.IsBuilding(whole.Id)) LookAgain(whole.Id);
        else if (CanContinuePlan(whole)) await ContinuePlan(whole.Id);
    }

    /// <summary>The parts of a plan that agents are on, or that wait for their turn.</summary>
    public IEnumerable<WorkTask> AtWork(WorkTask t) => activity.IsBuilding(t.Id) ? PartsOf(t).Where(x => activity.IsInHand(x.Id) && activity.IsRunning(x.Id)).ToList() : [];

    /// <summary>Whether a task's plan is building parts that can be stopped.</summary>
    public bool CanStopPlan(WorkTask t) => AtWork(t).Any();

    // ---------- how its tasks are doing ----------

    /// <summary>Which parts of its plan are being built: "building parts 1 and 2 of 4".</summary>
    private string BuildingText(WorkTask t)
    {
        var parts = PartsOf(t);
        var going = parts.Where(x => activity.IsInHand(x.Id)).ToList();
        if (going.Count == 0) return "building its plan";
        return $"{(going.TrueForAll(x => agents.IsWaiting(x.Id)) ? "waiting for its turn to build" : "building")} {(going.Count == 1 ? "part" : "parts")} {Listed(going.Select(x => (parts.IndexOf(x) + 1).ToString()).ToList())} of {parts.Count}";
    }

    public string? Progress(WorkTask t)
        => activity.IsBuilding(t.Id) ? BuildingText(t)
            : t.Plan is not null ? "plan to review"
            : t.Parts is null ? null
            : PlanStatus(t) is { Waiting: { } part } ? $"plan waits for “{OneLine(part.Title, 40)}”" : "plan can go on";

    public IEnumerable<TaskState> StatesOf(WorkTask t)
    {
        if (activity.IsBuilding(t.Id))
            yield return new(40, null, WorkKind.Waiting, BuildingText(t),
                PartsOf(t).Where(x => activity.IsInHand(x.Id)).ToList() is { Count: > 0 } going ? "waits for " + Listed(going.Select(x => $"“{x.Title}” in /{x.Feature}").ToList()) : null);
        if (t.Plan is not null) yield return new(60, "plan to review", WorkKind.You, "plan to review");
        if (!t.Done && PlanStatus(t) is var (status, waiting)) yield return new(80, null, WorkKind.You, waiting is null ? "its plan can go on" : "its plan waits", OneLine(status, 200));
        // While the plan goes on with other parts, the plan itself doesn't say that this one needs a look.
        if (t.PartOf is { } plan && activity.IsBuilding(plan) && workers.LeftOff(t))
            yield return new(110, null, WorkKind.You, "its plan waits for it",
                activity.IsTroubled(t.Id) && t.Messages.FindLast(m => m.Who == "error") is { } trouble && trouble.Text != Rules.StoppedText ? OneLine(trouble.Text, 160) : "check it, and mark it as done");
    }

    // ---------- what its agents are told ----------

    public IEnumerable<BriefSection> Brief(WorkTask t, string? copy)
    {
        var about = About(t);
        return about.Length == 0 ? [] : [new(0, _ => about, GoesOn: true)];
    }

    /// <summary>Which part of what plan it is, and what of it isn't there.</summary>
    private string About(WorkTask t)
    {
        var top = new StringBuilder();
        var rejected = book.RejectedParts(t);
        if (t.PartOf is not null && book.Task(t.PartOf) is { } whole)
        {
            var asked = whole.Messages.FirstOrDefault(m => m.Who == "you")?.Text ?? whole.Title;
            top.AppendLine($"It is one part of the task “{whole.Title}” (in /{whole.Feature}), whose work was split between the features it belongs in. " +
                           "Build only this part, so the other parts can use it.")
               .AppendLine($"The whole task: {OneLine(asked, 600)}");
            var others = (whole.Parts ?? []).Where(x => x.Task != t.Id && x.Work.Length > 0 && !rejected.Exists(r => r.Id == x.Task)).ToList();
            if (others.Count > 0) top.AppendLine("The other parts, some of which may be built at the same time by others, in folders of their own: " + string.Join(" ", others.Select(x => $"/{x.Feature}: {OneLine(x.Work, 200)}")));
        }
        if (rejected.Count > 0)
            top.AppendLine($"The user rejected {(rejected.Count == 1 ? "a part" : "parts")} of the plan for this work, so nothing of it is there: "
                           + string.Join(" ", rejected.Select(x => $"“{x.Title}” in /{x.Feature}{Rules.Saying(x)}.")) + " " + Rules.NotAnotherWay);
        return top.ToString();
    }
}
