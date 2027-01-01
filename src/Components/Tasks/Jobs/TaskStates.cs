using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>How a task is doing, put together from what the parts of spaice know of it (see <see cref="IKnowsTasks"/>). Here is what holds for every task.</summary>
[Part]
public sealed class TaskStates(Activity activity, TaskBook book, Workers workers, AgentTurns agents, JobList jobs, Hooks hooks) : IKnowsTasks
{
    private IReadOnlyList<IKnowsTasks> Knowing => field ??= hooks.Of<IKnowsTasks>();

    private IEnumerable<TaskState> All(WorkTask t) => Knowing.SelectMany(x => x.StatesOf(t)).OrderBy(x => x.At);

    /// <summary>What more the list of all work says of a task.</summary>
    public IReadOnlyList<WorkNote> NotesOf(WorkTask t) => Knowing.SelectMany(x => x.NotesOf(t)).ToList();

    /// <summary>What a task is waiting for or doing, in a few words; null when nothing is going on.</summary>
    public string? StateOf(WorkTask t)
    {
        if (activity.IsClosing(t.Id)) return Workers.ClosingText(t);
        if (t.Rejected) return "rejected";
        var states = All(t).Select(x => x.Short).OfType<string>().ToList();
        return states.Count == 0 ? null : string.Join(" · ", states);
    }

    /// <summary>What the list of all work says of a task, when it belongs there.</summary>
    public TaskState? InWork(WorkTask t)
        => activity.IsRecording(t.Id) ? new(0, null, WorkKind.Working, "recording")
            : activity.IsClosing(t.Id) ? new(0, null, WorkKind.Working, Workers.ClosingText(t))
            : t.Rejected ? null : All(t).FirstOrDefault(x => x.Listed is not null);

    public IEnumerable<TaskState> StatesOf(WorkTask t)
    {
        if (agents.IsWaiting(t.Id)) yield return new(10, "waits for its turn", WorkKind.Waiting, "waiting for its turn", agents.TurnText(t));
        else if (activity.IsRunning(t.Id) && !activity.IsTesting(t.Id)) yield return Running(t);
        else if (workers.MakerOf(t) is { } maker)
            yield return new(30, workers.AgentOf(t).Name + " is making it", WorkKind.Working, "working", $"made by “{maker.Title}” in /{maker.Feature}, which needs it");
        // Nobody has begun it: what it waits for is in the list.
        if (t is { Queued: not null, Done: false } && hooks.Asks(t) is null && !activity.IsRunning(t.Id)) yield return new(70, t.AskedBy is null ? "waits for its turn in the plan" : "not begun yet");
        if (activity.IsRecording(t.Id)) yield return new(130, "being recorded");
        else if (book.HasEdits(t))
            yield return new(130, "edits not recorded yet", WorkKind.You, t.Done || NotBegun(t) ? null : activity.IsTroubled(t.Id) ? "stopped, with edits not recorded yet" : "edits not recorded yet");
        if (NotBegun(t) || jobs.JobFor(t)?.End is not { } end) yield break;
        yield return end switch
        {
            JobEnd.Problem => new(120, null, WorkKind.You, "problem", t.Messages.FindLast(m => m.Who == "error") is { } e ? OneLine(e.Text, 160) : null),
            JobEnd.Answered => new(140, null, WorkKind.Ended, "answered"),
            JobEnd.Recorded => new(140, null, WorkKind.Ended, "recorded"),
            _ => new(140, null, WorkKind.Ended, "finished"),
        };
    }

    private bool NotBegun(WorkTask t) => t is { Done: false, Queued: not null } && !book.HasParts(t);

    private TaskState Running(WorkTask t)
    {
        var part = t.PartOf is { } id && book.Task(id) is { } whole ? $"part of the plan of “{whole.Title}”"
            : book.Task(t.AskedBy) is { } asker && book.WaitsFor(asker) == t ? $"“{asker.Title}” in /{asker.Feature} waits for it" : null;
        return new(20, activity.IsPreparing(t.Id) ? "its folder is being made" : activity.IsPlanning(t.Id) ? "planning" : workers.AgentOf(t).Name + " is working",
            WorkKind.Working, activity.IsPreparing(t.Id) ? "making its folder ready" : activity.IsPlanning(t.Id) ? "planning" : book.IsQuestion(t) ? "answering" : "working",
            workers.MakesFor(t) is { } made ? $"makes the change it needs in /{made.Feature}, “{made.Title}”" : part);
    }
}
