using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Tasks;

/// <summary>How a job ended.</summary>
public enum JobEnd { Finished, Answered, Recorded, Plan, Waiting, Problem }

/// <summary>
/// What the agent or a recording is doing for a task, as a shell's background job: it goes on wherever the user is. One
/// that ends while the user is elsewhere stays, to be reported, until they have been there.
/// </summary>
public sealed class Job
{
    /// <summary>What /jobs calls it (see <see cref="WorkItem"/>): the lowest number free when it started.</summary>
    public required int Number { get; init; }
    /// <summary>The task it is for. For a plan being built that is the task planned, whichever part is being built.</summary>
    public required string Task { get; init; }
    /// <summary>Null while it is going on.</summary>
    public JobEnd? End { get; internal set; }
    /// <summary>When it started or ended last.</summary>
    public long Time { get; internal set; }
}

/// <summary>The work that goes on where the user isn't, reported in a line above the prompt.</summary>
[Part]
public sealed class JobList(Activity activity, TaskBook book, Places places) : IFollowsUser
{
    private readonly List<Job> _jobs = [];

    /// <summary>The task a job is kept under: a part of a plan that is building belongs to that plan's job.</summary>
    private string JobOf(WorkTask t) => t.PartOf is { } whole && activity.IsBuilding(whole) ? whole : t.Id;

    public IReadOnlyList<Job> Jobs => _jobs;

    public Job? JobFor(WorkTask t) => _jobs.Find(j => j.Task == t.Id);

    /// <summary>Whether a task's job is going on.</summary>
    public bool IsOn(WorkTask t) => JobFor(t) is { End: null };

    /// <summary>What ended is no news any more.</summary>
    public void ForgetEnded() => _jobs.RemoveAll(j => j.End is not null);

    public void JobStarts(WorkTask t)
    {
        _jobs.RemoveAll(j => book.Task(j.Task) is null);
        var id = JobOf(t);
        if (_jobs.Find(j => j.Task == id) is not { } job)
            _jobs.Add(job = new Job { Number = NumberFor(id), Task = id });
        else if (job.End is null) return;
        (job.End, job.Time) = (null, Now);
    }

    /// <summary>
    /// The task's job ended (null: there is nothing to tell, since the user stopped it). Where the user can see it, or for
    /// a part of a plan that goes on, it isn't reported.
    /// </summary>
    public void JobEnds(WorkTask t, JobEnd? end)
    {
        if (JobOf(t) != t.Id || _jobs.Find(j => j.Task == t.Id) is not { } job) return;
        if (end is null || IsNear(t.Id)) _jobs.Remove(job);
        else (job.End, job.Time) = (end, Now);
    }

    /// <summary>Whether the chat shows what is said in a task: it is in it, or a level above.</summary>
    private bool IsNear(string task) => places.Below(places.Place).TryGetValue(task, out var x) && x.Depth <= 1;

    /// <summary>The jobs that ended and can be seen where the user is now are no news any more.</summary>
    public void Arrived()
    {
        if (!_jobs.Exists(j => j.End is not null)) return;
        var here = places.Below(places.Place);
        _jobs.RemoveAll(j => j.End is not null && (book.Task(j.Task) is null || here.TryGetValue(j.Task, out var x) && x.Depth <= 1));
    }

    /// <summary>The jobs of tasks whose conversation the chat doesn't show here: those that ended first, the latest before the others.</summary>
    public IReadOnlyList<Job> JobsElsewhere()
    {
        if (_jobs.Count == 0) return [];
        var here = places.Below(places.Place);
        return _jobs.Where(j => book.Task(j.Task) is not null && !(here.TryGetValue(j.Task, out var x) && x.Depth <= 1))
            .OrderBy(j => j.End is null).ThenByDescending(j => j.Time).ToList();
    }
    /// <summary>The numbers of the tasks in the list. A task keeps its number while it is in it; then it is free again.</summary>
    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);

    public int NumberFor(string task)
        => _numbers.TryGetValue(task, out var had) ? had : _numbers[task] = Enumerable.Range(1, _numbers.Count + 1).First(n => !_numbers.ContainsValue(n));

    /// <summary>The tasks still in the list: the numbers of the others are free again.</summary>
    public void KeepNumbers(IReadOnlySet<string> tasks)
    {
        foreach (var gone in _numbers.Keys.Where(id => !tasks.Contains(id)).ToList()) _numbers.Remove(gone);
    }
}
