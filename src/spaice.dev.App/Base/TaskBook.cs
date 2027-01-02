using spaice.dev.App.Model;
using VersionControl.Model;

namespace spaice.dev.App.Base;

/// <summary>The tasks, and what they are to each other: sub-tasks, parts of a plan, and tasks that ask others for a change.</summary>
[Part]
public sealed class TaskBook(AppData data, Solutions solutions)
{
    public WorkTask? Task(string? id) => id is null ? null : data.D.Tasks.Find(t => t.Id == id);

    /// <summary>A task's sub-tasks, oldest first.</summary>
    public List<WorkTask> TaskKids(string id) => data.D.Tasks.Where(t => t.Parent == id).OrderBy(t => t.Time).ToList();

    /// <summary>The task and all its sub-tasks, at any depth.</summary>
    public List<string> TaskSubtree(string id)
    {
        var output = new List<string> { id };
        for (var i = 0; i < output.Count; i++) output.AddRange(TaskKids(output[i]).Select(k => k.Id));
        return output;
    }

    /// <summary>The task and its parent tasks, the top one first.</summary>
    public List<WorkTask> TaskChain(WorkTask t)
    {
        var output = new List<WorkTask>();
        for (var x = t; x is not null; x = x.Parent is null ? null : Task(x.Parent)) output.Insert(0, x);
        return output;
    }

    /// <summary>The task that made a ChangeGraph recording, if one of this workspace's did.</summary>
    public WorkTask? TaskOfGroup(string group) => data.D.Tasks.Find(t => t.Recordings.Any(r => r.Group == group));

    public Recording? RecordingOf(string group) => data.D.Tasks.SelectMany(t => t.Recordings).FirstOrDefault(r => r.Group == group);

    /// <summary>Every change a task and its sub-tasks recorded.</summary>
    public List<Change> RecordedChanges(WorkTask t)
    {
        if (solutions.Sol(t.Project) is not { } s) return [];
        return TaskSubtree(t.Id).Select(Task).OfType<WorkTask>().SelectMany(x => x.Recordings).SelectMany(r => s.Group(r.Group)).ToList();
    }

    /// <summary>The features that changes this task asked for were recorded in. One it is in isn't among those it uses, and its folder has the change only once its own edits are recorded.</summary>
    public List<string> AskedOf(WorkTask t)
        => data.D.Tasks.Where(x => x.AskedBy == t.Id && x.Recordings.Count > 0).Select(x => x.Feature).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Whether a task still works in the solution folder: it was begun before tasks had folders of their own.</summary>
    public bool InPlace(WorkTask t) => !t.Own && (t.Session is not null || solutions.Proj(t.Project)?.Editing == t.Id);

    /// <summary>Whether a task has edits that aren't recorded yet, as far as is known.</summary>
    public bool HasEdits(WorkTask t) => t.Own ? t is { Base: not null, Edited: true } : solutions.Proj(t.Project)?.Editing == t.Id;

    // ---------- who waits for what ----------

    /// <summary>The task with the change this one waits for; null when it waits for none, or makes it itself.</summary>
    public WorkTask? WaitsFor(WorkTask t) => t.Handing is { Self: false } h ? Task(h.Task) : null;

    /// <summary>Whether a task waits for a change in another feature.</summary>
    public bool IsHanding(WorkTask t) => WaitsFor(t) is not null;

    /// <summary>The task the user prompted, that this one followed from.</summary>
    public WorkTask Root(WorkTask t)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (seen.Add(t.Id) && Task(t.AskedBy) is { } by) t = by;
        return t;
    }

    public string KindOf(WorkTask t) => IsQuestion(t) ? "question" : t.Parent is not null ? "sub-task" : "task";

    /// <summary>Whether a task has recordings that are not on GitHub yet.</summary>
    public bool NotPushed(WorkTask t) => solutions.Proj(t.Project)?.Remote is not null && t.Recordings.Any(r => !r.Pushed);

    /// <summary>Whether a task is a question asked on main, not work.</summary>
    public bool IsQuestion(WorkTask t) => !t.Works && solutions.Sol(t.Project) is { } s && s.IsTrunk(t.Feature);

    /// <summary>Whether what is typed there is a question about the project: main takes no work, unless the project carries on without features.</summary>
    public bool TakesQuestions(FeatureNode n) => n.IsTrunk && Ways.Of(solutions.Proj(n.Project)).HasFeatures;

    /// <summary>The rejected parts of a plan that a part of it was to build on; all of them for the task itself, which comes last.</summary>
    public List<WorkTask> DoesWithout(WorkTask t)
        => RejectedParts(t).Where(x => t.PartOf is null || t.Uses.Contains(x.Feature)).ToList();

    /// <summary>The parts of the plan a task belongs to that the user rejected, and that left nothing in their features.</summary>
    public List<WorkTask> RejectedParts(WorkTask t)
    {
        var whole = Task(t.PartOf) ?? t;
        return data.D.Tasks.Where(x => x != t && x.LeftNothing && (x == whole || x.PartOf == whole.Id)).ToList();
    }

    /// <summary>Whether other tasks do part of this one's work.</summary>
    public bool HasParts(WorkTask t) => data.D.Tasks.Exists(x => x.PartOf == t.Id);
}
