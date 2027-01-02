using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>What the user sends to an agent: the next prompt of the picked task, or the first of a new one.</summary>
[Part]
public sealed class Prompts(AppData data, Activity activity, Notices notices, Solutions solutions, Tree tree, TaskBook book, Workers workers, Period period, Runs runs,
    Questions questions, Hooks hooks)
{
    /// <summary>
    /// Sends a prompt to the agent for the picked task, or starts a task with it (its first line is the title until the agent names it). The
    /// agent works in the task's own folder, beside those of other tasks; what it did is recorded when the task is marked
    /// as done.
    /// </summary>
    public Task Send(string? text) => Start(text) ?? Task.CompletedTask;

    /// <summary>
    /// Sends a prompt as <see cref="Send"/> does, and returns the agent's run; or null when the prompt was not sent
    /// (the reason is shown as the problem), so the chat keeps what was typed.
    /// </summary>
    /// <param name="note">For a prompt that is the app's own: what the chat shows instead of it.</param>
    public Task? Start(string? text, string? note = null)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (tree.Node(data.U.Node) is not { } n) return null;
        if (solutions.Proj(n.Project) is not { } p || solutions.Sol(p.Id) is not { } s) { notices.Fail(solutions.ProjectProblem(n.Project) ?? "The project can't be opened."); return null; }
        var task = book.Task(data.U.Task);
        if (task is { Done: true }) return null;
        if (task is not null && hooks.Asks(task) is { } asks) { notices.Fail(asks); return null; }
        if (task is { Queued: not null }) { notices.Fail(Rules.QueuedText(task)); return null; }
        if (task is not null && book.WaitsFor(task) is { } waited) { notices.Fail(Rules.HandingText(waited)); return null; }
        if (task is not null && workers.MakerOf(task) is not null) { notices.Fail(workers.AtWork(p.Id, x => x == task)!); return null; }
        if (task is not null && (activity.IsRecording(task.Id) || activity.IsClosing(task.Id))) { notices.Fail(workers.AtWork(p.Id, x => x == task)!); return null; }
        if (task is not null && activity.IsRunning(task.Id)) { notices.Fail($"{workers.AgentOf(task).Name} is already working on this task. Wait for it to finish, or stop it."); return null; }
        if (activity.Shaping(p.Id) is { } shaping) { notices.Fail(shaping); return null; }
        // main takes no work where there are features: what is typed there is a question about the project.
        if (task is not null ? book.IsQuestion(task) : book.TakesQuestions(n)) return questions.Question(task, n, p, s, text);
        if (hooks.Of<IHoldsWork>().Select(x => x.Holds(p, task)).OfType<Problem>().FirstOrDefault() is { } held) { notices.Fail(held.Text, held.ActionLabel, held.Action); return null; }
        if (task is not null && book.InPlace(task)) return runs.StartInPlace(task, p, s, text);
        if (task is not null && runs.BusyInChain(task)) return null;

        s.Touch();
        period.StretchPeriodToNow();
        var isNew = task is null;
        if (task is null)
        {
            data.D.Tasks.Add(task = new WorkTask { Id = NewId("t-"), Node = n.Id, Title = TitleOf(text), Unnamed = true, Time = Now, Works = n.IsTrunk });
            data.U.Task = task.Id;
            data.U.File = data.U.Version = data.U.Compare = null;
        }
        if (note is not null) task.Say("note", note);
        else
        {
            task.Prompted();
            if (book.Task(task.AskedBy) is { Handing: { Self: true } h } asker && h.Task == task.Id) asker.StopWaiting();
        }
        var cancel = runs.Open(task, text, silent: note is not null);
        if (isNew)
            foreach (var x in hooks.Of<IStartsTasks>())
                if (x.Starts(task, p, s, text, cancel) is { } begun) return begun;
        return runs.Run(task, p, s, text, cancel);
    }
}
