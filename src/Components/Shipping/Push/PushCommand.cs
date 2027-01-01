using spaice.dev.App.Base;
using spaice.dev.App.Frame;

namespace spaice.dev.Shipping;

/// <summary>The command that sends a task's feature to GitHub.</summary>
[Part]
public sealed class PushCommand(AppData data, Solutions solutions, TaskBook book, CommandLog log, Publishing publishing) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(430, "push", "", "Push the task's feature, and those it builds on, to GitHub", CmdPush),
    ];

    private async Task CmdPush(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (!publishing.CanPush(t))
        {
            log.Err(solutions.Proj(t.Project)?.Remote is null ? "Set the project's GitHub repository in its settings first."
                : t.Recordings.Count == 0 ? "Nothing is recorded yet: /done records the task first." : "Wait for the work in progress to finish.");
            return;
        }
        await publishing.PushTask(t.Id);
    }
}
