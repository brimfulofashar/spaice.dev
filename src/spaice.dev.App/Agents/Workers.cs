using spaice.dev.App.Base;
using spaice.dev.App.Model;

namespace spaice.dev.App.Agents;

/// <summary>Which agent works on a task, and whether something is going on that its files have to be left alone for. This is the one place that answers "is this busy?".</summary>
[Part]
public sealed class Workers(AppData data, Activity activity, Solutions solutions, Tree tree, TaskBook book)
{
    /// <summary>
    /// The agent a task works with: the one whose session it has, since no other can continue it; before its first
    /// prompt has run, its feature's. While the task that asked for its change makes it, that one's.
    /// </summary>
    public AgentInfo AgentOf(WorkTask t)
        => MakerOf(t) is { } maker ? AgentOf(maker) : Called(solutions.Proj(t.Project), t.Feature, t.Session is null ? Roles.AgentOf(solutions.Proj(t.Project), t.Feature) : AgentCatalog.Of(t.Agent), t.Model);

    /// <param name="last">The local model that worked last, which goes on when none is chosen.</param>
    private static AgentInfo Called(Project? p, string? feature, AgentInfo agent, string? last = null)
        => Roles.Called(agent, (p is null ? null : Roles.SetupOf(p, feature, agent).Model) ?? last);

    /// <summary>The picked task's agent, else the picked feature's, else the project's.</summary>
    public AgentInfo CurrentAgent
    {
        get
        {
            if (book.Task(data.U.Task) is { } t) return AgentOf(t);
            var (p, feature) = (solutions.Proj(data.U.Project), tree.Node(data.U.Node)?.Feature);
            return Called(p, feature, Roles.AgentOf(p, feature));
        }
    }

    /// <summary>Whether an agent is working in the solution folder itself: for a task begun before tasks had folders of their own.</summary>
    public bool IsRunningIn(string projectId) => activity.Running.Any(k => book.Task(k) is { Own: false } t && t.Project == projectId && !book.IsQuestion(t));

    /// <summary>What goes on in a project that its features have to be left alone for, for a message; null when nothing does.</summary>
    public string? AtWork(string projectId, Func<WorkTask, bool>? among = null)
        => data.D.Tasks.Find(t => t.Project == projectId && !book.IsQuestion(t) && IsBusy(t) && among?.Invoke(t) != false) is not { } t ? null
            : activity.IsRecording(t.Id) ? $"“{t.Title}” is being recorded. Wait a moment for it to finish."
            : activity.IsClosing(t.Id) ? $"“{t.Title}” {ClosingText(t)}. Wait a moment for it to finish."
            : (activity.IsTesting(t.Id) ? $"“{t.Title}” is being tested" : $"{AgentOf(t).Name} is working on “{(MakerOf(t) ?? t).Title}”") + ". Wait for it to finish, or stop it.";

    /// <summary>What goes on for a task whose files have to be left alone, for a message: “Claude Code is working on this task”.</summary>
    public string OnIt(WorkTask t) => activity.IsTesting(t.Id) ? "This task is being tested" : AgentOf(t).Name + " is working on this task";

    /// <summary>
    /// Whether the solution folder is in use, by an agent or by a recording: nothing else may change its files then. Tasks
    /// in folders of their own don't use it.
    /// </summary>
    public bool IsInUse(string projectId) => InUse(projectId) is not null;

    /// <summary>What uses the solution folder now, for a message; null when nothing does.</summary>
    public string? InUse(string projectId)
        => IsRunningIn(projectId) ? "An agent is already working in the solution folder. Wait for it to finish, or stop it."
            : activity.Shaping(projectId) ?? (activity.Recording.Select(book.Task).OfType<WorkTask>().FirstOrDefault(t => !t.Own && t.Project == projectId) is { } t ? $"“{t.Title}” is being recorded. Wait a moment for it to finish." : null);

    /// <summary>Whether something is going on for a task that needs its files left alone.</summary>
    public bool IsBusy(WorkTask t) => activity.IsRunning(t.Id) || activity.IsRecording(t.Id) || activity.IsClosing(t.Id) || MakerOf(t) is not null;

    /// <summary>The task in another feature whose change this one makes itself, in that task's folder.</summary>
    public WorkTask? MakesFor(WorkTask t)
        => t.Handing is { Self: true } h && book.Task(h.Task) is { Done: false } r && !activity.IsRunning(r.Id) && !activity.IsRecording(r.Id) ? r : null;

    /// <summary>The task whose agent is at work in this one's folder, making the change it asked for.</summary>
    public WorkTask? MakerOf(WorkTask t)
        => t.AskedBy is { } by && activity.IsRunning(by) && book.Task(by) is { Handing: { Self: true } h } asker && h.Task == t.Id ? asker : null;

    public static string ClosingText(WorkTask t) => t.Rejected ? "is being taken up again" : "is being rejected";

    /// <summary>
    /// Whether this task's plan is building now, or the plan it is a part of. A part that was left off is out of it, though
    /// others are still being built: it takes prompts and can be marked as done.
    /// </summary>
    public bool IsBuilding(WorkTask t) => activity.IsBuilding(t.Id) || t.PartOf is { } whole && activity.IsBuilding(whole) && !LeftOff(t);

    /// <summary>Whether a part was begun and nobody goes on with it for the plan: it was stopped, had a problem, was reopened, or waits for another feature.</summary>
    public bool LeftOff(WorkTask part) => part is { Done: false, Queued: null } && !activity.IsInHand(part.Id);
}
