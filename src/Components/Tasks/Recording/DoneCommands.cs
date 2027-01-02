using spaice.dev.App.Base;
using spaice.dev.App.Frame;

namespace spaice.dev.Tasks;

/// <summary>The commands that record a task, and open it again.</summary>
[Part]
public sealed class DoneCommands(AppData data, TaskBook book, CommandLog log, Reopening reopening) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(240, "done", "[here | move]", "Mark the task as done: records its edits into the feature. Edits to files that mainly belong to another feature are asked about: here records them with this task, move in that feature", CmdDone, _ => ["here", "move"]),
        new(260, "reopen", "", "Mark the task as not done, to give it more prompts; one that was rejected gets its edits back", CmdReopen),
    ];

    private async Task CmdDone(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (t.Rejected) { log.Out("It was rejected. /reopen it first, to go on with it or to record what it changed."); return; }
        if (t.Done) { log.Out("It's done already. /reopen gives it more prompts."); return; }
        var where = args.Trim().ToLowerInvariant();
        if (where is not ("" or "here" or "move")) { log.Err("/done [here | move]: here records edits to other features' files with this task, move records them in those features."); return; }
        await reopening.ToggleDone(t.Id, where.Length > 0 ? where : null);
    }

    private async Task CmdReopen(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (!t.Done) { log.Out("It's open already."); return; }
        await reopening.ToggleDone(t.Id);
    }
}
