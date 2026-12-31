using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Tasks;

/// <summary>What the done box of a task does: marks it as done, or a done or rejected one as not done.</summary>
[Part]
public sealed class Reopening(AppData data, TaskBook book, Completing completing, Rejecting rejecting)
{
    /// <summary>Marks a task as done, or as not done when it is; a rejected one is taken up again.</summary>
    /// <param name="strays">Where edits go that are in files of other features (see <see cref="Completing.MarkDone"/>).</param>
    public Task ToggleDone(string id, string? strays = null)
    {
        if (book.Task(id) is not { } t) return Done;
        if (!t.Done) return completing.MarkDone(id, strays);
        if (completing.IsHeld(t)) return Done;
        if (t.Rejected) return rejecting.TakeUp(t);
        Reopen(t);
        return Done;
    }

    /// <summary>Marks a task as not done. So are the tasks above it, which are no longer complete.</summary>
    private void Reopen(WorkTask t)
    {
        if (book.Task(t.Parent) is { } above && completing.SubTaskRefused(above, "reopening its sub-task")) return;
        foreach (var x in book.TaskChain(t).Where(x => x.Done)) x.Reopen();
        t.Say("note", "Marked as not done. Its next completion records what it changes as a new recording.");
        data.Commit();
    }
}
