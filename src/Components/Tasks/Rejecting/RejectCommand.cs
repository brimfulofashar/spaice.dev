using spaice.dev.App.Base;
using spaice.dev.App.Frame;

namespace spaice.dev.Tasks;

/// <summary>The command that rejects a task.</summary>
[Part]
public sealed class RejectCommand(AppData data, TaskBook book, CommandLog log, Rejecting rejecting) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(250, "reject", "[<why>]", "Close the task without recording what it changed. It stays in the list with its chat and its edits, to look at; reopen takes it up again", CmdReject),
    ];

    private async Task CmdReject(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (t.Rejected) { log.Out("It was rejected already. /reopen takes it up again."); return; }
        if (t.Done) { log.Err("This task is done: what it did is in its feature. Start a new task to take it out or change it."); return; }
        await rejecting.Reject(t.Id, args);
    }
}
