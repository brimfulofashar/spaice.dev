using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>The command for a change that a task waits for.</summary>
[Part]
public sealed class HandOverCommand(AppData data, TaskBook book, CommandLog log, Navigation go, HandOvers handOvers) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(230, "handover", "[go | wait | here | open | drop]", "Show the change in another feature this task waits for, or say how it goes on: go makes it now, wait holds it until the edits there are recorded, here has it made in this task's own feature, open goes to its task, drop goes on without it", CmdHandOver, _ => ["go", "wait", "here", "open", "drop"]),
    ];

    /// <summary>/handover: what the task waits for in another feature, or how that goes on.</summary>
    private async Task CmdHandOver(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (handOvers.HandOverOf(t) is not { } status) { log.Out("This task waits for no change in another feature."); return; }
        var verb = args.Trim().ToLowerInvariant();
        if (verb is "go" or "wait" or "here" && status.Begun) { log.Err($"It is begun already. /handover open goes to “{status.Task.Title}”."); return; }
        switch (verb)
        {
            case "":
                log.Out(status.Text + (status.Begun ? "\n/handover open goes there; /handover drop stops waiting for it."
                    : $"\nAnswer with /handover go{(status.CanWait ? ", /handover wait" : "")}, /handover here (in /{t.Feature} after all) or /handover drop."));
                break;
            case "go": await handOvers.HandOverGo(t.Id); break;
            case "wait" when !status.CanWait: log.Err("There are no edits to wait for, or their task waits for this one."); break;
            case "wait": handOvers.HandOverWait(t.Id); break;
            case "here": await handOvers.HandOverHere(t.Id); break;
            case "open": go.GoTo(status.Task); break;
            case "drop": handOvers.HandOverDrop(t.Id); break;
            default: log.Err("/handover [go | wait | here | open | drop]"); break;
        }
    }
}
