using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>What the done box of a task does: marks it as done, or a done or rejected one as not done.</summary>
[Part]
public sealed class Reopening(AppData data, TaskBook book, Notices notices, Completing completing, Hooks hooks)
{
    /// <summary>Marks a task as done, or as not done when it is; a rejected one is taken up again.</summary>
    /// <param name="answer">What the user answered to what was asked (see <see cref="Completing.MarkDone"/>).</param>
    public Task ToggleDone(string id, string? answer = null)
    {
        if (book.Task(id) is not { } t) return Done;
        if (!t.Done) return completing.MarkDone(id, answer);
        if (completing.IsHeld(t)) return Done;
        if (hooks.Of<IFollowsTasks>().Select(x => x.TakesUp(t)).FirstOrDefault(x => x is not null) is { } takenUp) return takenUp;
        if (t.Rejected) { notices.Fail("This task was rejected, and what takes such a task up again isn't here."); return Done; }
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
