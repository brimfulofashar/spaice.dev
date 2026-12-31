using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

/// <summary>What a task in the list of work needs: nothing (an agent is on it, or it waits), the user, or to be read once.</summary>
public enum WorkKind { Working, Waiting, You, Ended }

/// <summary>A task in the list of all work, wherever it is.</summary>
/// <param name="Number">What /jobs, /stop and /folder open call it; it keeps it as long as it is in the list.</param>
/// <param name="State">How it is doing, in a few words.</param>
/// <param name="Why">What it waits for, or what more there is to say.</param>
/// <param name="Overlaps">The files another open task changes too.</param>
public sealed record WorkItem(WorkTask Task, int Number, WorkKind Kind, string State, string? Why, IReadOnlyList<Overlap> Overlaps, bool CanStop, bool HasFolder);

// The list of all work: every task an agent is on, that waits for something, or that waits for the user, in all projects.
public sealed partial class WorkspaceStore
{
    /// <summary>The numbers of the tasks in the list. A task keeps its number while it is in it; then it is free again.</summary>
    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);

    private int NumberFor(string task)
        => _numbers.TryGetValue(task, out var had) ? had : _numbers[task] = Enumerable.Range(1, _numbers.Count + 1).First(n => !_numbers.ContainsValue(n));

    /// <summary>All work, what is going on first.</summary>
    public IReadOnlyList<WorkItem> Work()
    {
        var found = new List<(WorkTask Task, WorkKind Kind, string State, string? Why)>();
        foreach (var t in D.Tasks)
            if (HowIs(t) is var (kind, state, why)) found.Add((t, kind, state, why));
        var listed = found.Select(x => x.Task.Id).Concat(_jobs.Select(j => j.Task)).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _numbers.Keys.Where(id => !listed.Contains(id)).ToList()) _numbers.Remove(gone);
        return found.Select(x => new WorkItem(x.Task, NumberFor(x.Task.Id), x.Kind, x.State, x.Why, OverlapsOf(x.Task), CanStop(x.Task), x.Task is { Own: true, Base: not null }))
            .OrderBy(x => x.Kind).ThenBy(x => x.Number).ToList();
    }

    /// <summary>How a task is doing, when it belongs in the list.</summary>
    private (WorkKind Kind, string State, string? Why)? HowIs(WorkTask t)
    {
        if (Activity.IsRecording(t.Id)) return (WorkKind.Working, "recording", null);
        if (Activity.IsClosing(t.Id)) return (WorkKind.Working, ClosingText(t), null);
        if (t.Rejected) return null;
        if (IsWaiting(t.Id)) return (WorkKind.Waiting, "waiting for its turn", TurnText(t));
        if (Activity.IsRunning(t.Id))
        {
            var part = t.PartOf is { } id && Task(id) is { } whole ? $"part of the plan of “{whole.Title}”" : Task(t.AskedBy) is { } asker && WaitsFor(asker) == t ? $"“{asker.Title}” in /{asker.Feature} waits for it" : null;
            return (WorkKind.Working, Activity.IsPreparing(t.Id) ? "making its folder ready" : Activity.IsPlanning(t.Id) ? "planning" : IsQuestion(t) ? "answering" : "working",
                MakesFor(t) is { } made ? $"makes the change it needs in /{made.Feature}, “{made.Title}”" : part);
        }
        if (MakerOf(t) is { } maker) return (WorkKind.Working, "working", $"made by “{maker.Title}” in /{maker.Feature}, which needs it");
        if (Activity.IsBuilding(t.Id))
            return (WorkKind.Waiting, BuildingText(t), PartsOf(t).Where(x => _inHand.Contains(x.Id)).ToList() is { Count: > 0 } going ? "waits for " + Listed(going.Select(x => $"“{x.Title}” in /{x.Feature}").ToList()) : null);
        if (HandOverOf(t) is { } asked)
        {
            var there = asked.Task.Feature;
            if (asked.Asks) return (WorkKind.You, $"needs an answer about /{there}", asked.Begun ? $"“{asked.Task.Title}” there isn't marked as done" : OneLine(asked.Task.Queued ?? asked.Task.Title, 160));
            var (_, by) = asked.Begun ? default : HeldBy(t, asked.Task);
            return (WorkKind.Waiting, $"waiting for a change in /{there}", $"waits for “{asked.Task.Title}” there" + (by is null ? "" : $", which starts when “{by.Title}” is out of the way"));
        }
        if (t.Plan is not null) return (WorkKind.You, "plan to review", null);
        // Nobody has begun it: what it waits for is in the list.
        if (t is { Done: false, Queued: not null } && t.Parts is null) return null;
        if (!t.Done && PlanStatus(t) is var (status, waiting)) return (WorkKind.You, waiting is null ? "its plan can go on" : "its plan waits", OneLine(status, 200));
        if (StraysOf(t).Count > 0) return (WorkKind.You, "changed other features' files", string.Join(", ", StraysOf(t).Take(3).Select(x => $"{x.Path} (/{x.Feature})")));
        // While the plan goes on with other parts, the plan itself doesn't say that this one needs a look.
        if (t.PartOf is { } plan && Activity.IsBuilding(plan) && LeftOff(t))
            return (WorkKind.You, "its plan waits for it", Activity.IsTroubled(t.Id) && t.Messages.FindLast(m => m.Who == "error") is { } trouble && trouble.Text != StoppedText ? OneLine(trouble.Text, 160) : "check it, and mark it as done");
        var job = _jobs.Find(j => j.Task == t.Id);
        if (job?.End == JobEnd.Problem) return (WorkKind.You, "problem", t.Messages.FindLast(m => m.Who == "error") is { } e ? OneLine(e.Text, 160) : null);
        if (!t.Done && HasEdits(t)) return (WorkKind.You, Activity.IsTroubled(t.Id) ? "stopped, with edits not recorded yet" : "edits not recorded yet", null);
        return job?.End switch
        {
            null => null,
            JobEnd.Answered => (WorkKind.Ended, "answered", null),
            JobEnd.Recorded => (WorkKind.Ended, "recorded", null),
            _ => (WorkKind.Ended, "finished", null),
        };
    }

    /// <summary>Whose turn has to end before a task's comes.</summary>
    private string TurnText(WorkTask t)
    {
        var before = _turns.FindIndex(x => x.Task == t.Id);
        var busy = _atWork.Select(Task).OfType<WorkTask>().Select(x => $"“{OneLine(x.Title, 40)}”").ToList();
        var ends = busy.Count is 0 or > 3 ? "an agent" : busy.Count == 1 ? busy[0] : $"{string.Join(", ", busy.SkipLast(1))} or {busy[^1]}";
        return (before > 0 ? $"{Plural(before, "task")} before it" : $"next, when {ends} ends") + $"; {Plural(U.AtOnce, "agent")} may work at once";
    }

    /// <summary>Which parts of its plan are being built: "building parts 1 and 2 of 4".</summary>
    private string BuildingText(WorkTask t)
    {
        var parts = PartsOf(t);
        var going = parts.Where(x => _inHand.Contains(x.Id)).ToList();
        if (going.Count == 0) return "building its plan";
        return $"{(going.TrueForAll(x => IsWaiting(x.Id)) ? "waiting for its turn to build" : "building")} {(going.Count == 1 ? "part" : "parts")} {Listed(going.Select(x => (parts.IndexOf(x) + 1).ToString()).ToList())} of {parts.Count}";
    }

    /// <summary>Where a task is, seen from the picked project: "/Banner", or "shop:/Banner" in another. Null for a question about this one.</summary>
    public string? WhereIs(WorkTask t)
    {
        var other = t.Project != U.Project ? Proj(t.Project)?.Name : null;
        return IsQuestion(t) ? other : (other is null ? "" : other + ":") + "/" + t.Feature;
    }

    /// <summary>How much there is of each kind of work, for the window's top bar: "2 working", "1 for you".</summary>
    public static IReadOnlyList<(WorkKind Kind, string Text)> WorkCounts(IEnumerable<WorkItem> work)
        => work.GroupBy(w => w.Kind).OrderBy(g => g.Key)
            .Select(g => (g.Key, $"{g.Count()} {g.Key switch { WorkKind.Working => "working", WorkKind.Waiting => "waiting", WorkKind.You => "for you", _ => "ended" }}")).ToList();

    /// <summary>Whether something is going on for a task that can be stopped.</summary>
    private bool CanStop(WorkTask t) => Activity.IsRunning(t.Id) || WaitsFor(t) is not null || CanStopPlan(t);

    /// <summary>
    /// Stops what goes on for a task. One that waits for another isn't at work itself: the parts of its plan, or the change
    /// it waits for, are stopped, or not begun at all. Returns what was stopped, or null when nothing was.
    /// </summary>
    private string? StopWorkOn(WorkTask t)
    {
        if (Activity.IsRunning(t.Id))
        {
            Activity.Stop(t.Id);
            return "Stopping the agent. What it already changed stays in the task's folder.";
        }
        if (PartsAtWork(t) is { Count: > 0 } parts)
        {
            _halted.Add(t.Id);
            foreach (var part in parts) Activity.Stop(part.Id);
            return $"Stopping the work on {Listed(parts.Select(x => $"“{x.Title}” in /{x.Feature}").ToList())}. The rest of the plan waits.";
        }
        if (WaitsFor(t) is not { } waited) return null;
        if (!Activity.IsRunning(waited.Id))
        {
            HandOverDrop(t.Id);
            return "";
        }
        Activity.Stop(waited.Id);
        return $"Stopping the work on “{waited.Title}” in /{waited.Feature}.";
    }

    /// <summary>Whether the drawer with the list of work is open. It isn't kept: spaice opens without it.</summary>
    public bool WorkOpen { get; private set; }

    /// <summary>Opens or closes the drawer with the list of work.</summary>
    public void ShowWork(bool open)
    {
        WorkOpen = open;
        Commit();
    }

    /// <summary>The task with a number in the list; says so when there is none.</summary>
    private WorkTask? Numbered(string number)
    {
        if (int.TryParse(number, out var n) && Work().FirstOrDefault(w => w.Number == n) is { } item) return item.Task;
        Err($"There's no job {number}. /jobs lists them.");
        return null;
    }

    /// <summary>The list as text, for /jobs.</summary>
    private string WorkLines()
        => string.Join('\n', Work().OrderBy(w => w.Number).Select(w => $"[{w.Number}] {w.State}: {OneLine(w.Task.Title, 60)}" + (WhereIs(w.Task) is { } where ? " in " + where : "")
            + (w.Why is null ? "" : "\n    " + w.Why) + string.Concat(w.Overlaps.Select(o => "\n    " + OverlapText(o)))));
}
