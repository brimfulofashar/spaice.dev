using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

/// <summary>How a job ended.</summary>
public enum JobEnd { Finished, Answered, Recorded, Plan, Waiting, Problem }

/// <summary>
/// What the agent or a recording is doing for a task, as a shell's background job: it goes on wherever the user is. One
/// that ends while the user is elsewhere stays, to be reported, until they have been there.
/// </summary>
public sealed class Job
{
    /// <summary>What /jobs calls it: the lowest number free when it started.</summary>
    public required int Number { get; init; }
    /// <summary>The task it is for. For a plan being built that is the task planned, whichever part is being built.</summary>
    public required string Task { get; init; }
    /// <summary>Null while it is going on.</summary>
    public JobEnd? End { get; internal set; }
    /// <summary>When it started or ended last.</summary>
    public long Time { get; internal set; }
}

/// <summary>The work that goes on where the user isn't, reported in a line above the prompt.</summary>
public sealed partial class WorkspaceStore
{
    private readonly List<Job> _jobs = [];

    /// <summary>The task a job is kept under: a part of a plan that is building belongs to that plan's job.</summary>
    private string JobOf(WorkTask t) => t.PartOf is { } whole && _building.Contains(whole) ? whole : t.Id;

    private void JobStarts(WorkTask t)
    {
        _jobs.RemoveAll(j => Task(j.Task) is null);
        var id = JobOf(t);
        if (_jobs.Find(j => j.Task == id) is not { } job)
            _jobs.Add(job = new Job { Number = Enumerable.Range(1, _jobs.Count + 1).First(n => !_jobs.Exists(j => j.Number == n)), Task = id });
        else if (job.End is null) return;
        (job.End, job.Time) = (null, Now);
    }

    /// <summary>
    /// The task's job ended (null: there is nothing to tell, since the user stopped it). Where the user can see it, or for
    /// a part of a plan that goes on, it isn't reported.
    /// </summary>
    private void JobEnds(WorkTask t, JobEnd? end)
    {
        if (JobOf(t) != t.Id || _jobs.Find(j => j.Task == t.Id) is not { } job) return;
        if (end is null || IsNear(t.Id)) _jobs.Remove(job);
        else (job.End, job.Time) = (end, Now);
    }

    /// <summary>Whether the chat shows what is said in a task: it is in it, or a level above.</summary>
    private bool IsNear(string task) => Below(Place).TryGetValue(task, out var x) && x.Depth <= 1;

    /// <summary>The jobs that ended and can be seen where the user is now are no news any more.</summary>
    private void SeeJobs()
    {
        if (!_jobs.Exists(j => j.End is not null)) return;
        var here = Below(Place);
        _jobs.RemoveAll(j => j.End is not null && (Task(j.Task) is null || here.TryGetValue(j.Task, out var x) && x.Depth <= 1));
    }

    /// <summary>The jobs of tasks whose conversation the chat doesn't show here: those that ended first, the latest before the others.</summary>
    public IReadOnlyList<Job> JobsElsewhere()
    {
        if (_jobs.Count == 0) return [];
        var here = Below(Place);
        return _jobs.Where(j => Task(j.Task) is not null && !(here.TryGetValue(j.Task, out var x) && x.Depth <= 1))
            .OrderBy(j => j.End is null).ThenByDescending(j => j.Time).ToList();
    }

    /// <summary>A job in a line, how it goes first since a narrow chat cuts the end: "finished: Order form in /Shop".</summary>
    public string JobText(Job job)
    {
        if (Task(job.Task) is not { } t) return "";
        var other = ProjectOf(t) != U.Project ? Proj(ProjectOf(t))?.Name : null;
        var where = IsQuestion(t) ? other : (other is null ? "" : other + ":") + "/" + FeatureOf(t);
        var parts = (t.Parts ?? []).Where(x => Task(x.Task) is not null).ToList();
        var state = job.End switch
        {
            JobEnd.Finished => "finished",
            JobEnd.Answered => "answered",
            JobEnd.Recorded => "recorded",
            JobEnd.Plan => "plan to review",
            JobEnd.Waiting when WaitsFor(t) is { } asked => $"needs an answer about /{FeatureOf(asked)}",
            JobEnd.Waiting => PlanStatus(t) is { Waiting: { } part } ? $"plan waits for “{OneLine(part.Title, 40)}”" : "plan can go on",
            JobEnd.Problem => "problem",
            _ when _building.Contains(t.Id) && NextPart(t) is { } next => $"{(IsWaiting(next.Id) ? "waiting for its turn to build" : "building")} part {parts.FindIndex(x => x.Task == next.Id) + 1} of {parts.Count}",
            _ when WaitsFor(t) is { } asked => $"waiting for a change in /{FeatureOf(asked)}",
            _ when IsWaiting(t.Id) => "waiting for its turn",
            _ when IsPlanning(t.Id) => "planning",
            _ when IsRecording(t.Id) => "recording",
            _ => IsQuestion(t) ? "answering" : "working",
        };
        return $"{state}: {OneLine(t.Title, 60)}" + (where is null ? "" : " in " + where);
    }

    /// <summary>Goes to a task wherever it is, straight: what ended on the way there stays news.</summary>
    public void GoTo(WorkTask t)
    {
        // A feature picked above the task's stays picked, as when the task is picked in its list.
        if (ProjectOf(t) != U.Project || Node(U.Node) is not { } n || !Subtree(n.Id).Contains(t.Node))
        {
            U.Project = ProjectOf(t);
            U.Node = t.Node;
            foreach (var above in Chain(t.Node).SkipLast(1)) U.Folded.Remove(above.Id);
        }
        SelectTask(t.Id);
    }

    /// <summary>The command that opens a task from here: one elsewhere needs its feature first.</summary>
    public string GoToCommand(WorkTask t)
        => (Node(U.Node) is { } n && Subtree(n.Id).Contains(t.Node) ? "" : $"/cd /{FeatureOf(t)}; ") + "/task " + t.Title;

    /// <summary>/jobs: lists them, goes to one, drops the reports of those that ended, or says how many may go on at once.</summary>
    internal Task CmdJobs(string args)
    {
        var a = args.Trim();
        if (a.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            _jobs.RemoveAll(j => j.End is not null);
            Changed?.Invoke();
        }
        else if (a.Split(' ')[0].Equals("most", StringComparison.OrdinalIgnoreCase)) CmdMost(a["most".Length..].Trim());
        else if (a.Length == 0)
        {
            var all = _jobs.Where(j => Task(j.Task) is not null).OrderBy(j => j.Number).ToList();
            Out(all.Count == 0 ? "Nothing is going on, and nothing ended while you were elsewhere." : string.Join('\n', all.Select(j => $"[{j.Number}] {JobText(j)}")));
        }
        else if (int.TryParse(a, out var number) && _jobs.Find(j => j.Number == number) is { } job && Task(job.Task) is { } t) GoTo(t);
        else Err($"There's no job {a}. /jobs lists them.");
        return Done;
    }
}
