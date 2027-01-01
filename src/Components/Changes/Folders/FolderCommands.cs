using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Tasks;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Changes;

/// <summary>The commands for the folders that work is in.</summary>
[Part]
public sealed class FolderCommands(Solutions solutions, AppData data, TaskBook book, Places places, CommandLog log, Workers workers, TaskFolders folders,
    SolutionFolder solution, AllWork work) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(290, "discard", "", "Throw away the task's edits not recorded yet, or those in the solution folder (asks first)", CmdDiscard),
        new(300, "folder", "[open [<number>] | show]", "Say where the task's files and the solution folder are; open opens that folder, or with a number that of the task /jobs lists under it; show puts this feature's files in the solution folder", CmdFolder, _ => ["open", "show"]),
    ];

    private Task CmdDiscard(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p) { log.Err("Pick a project first."); return Done; }
        if (book.Task(data.U.Task) is { } t && book.TaskSubtree(t.Id).Select(book.Task).OfType<WorkTask>().Any(x => x.Own && (book.HasEdits(x) || workers.IsBusy(x))))
        {
            if (book.TaskSubtree(t.Id).Select(book.Task).OfType<WorkTask>().Any(workers.IsBusy)) { log.Err("The agent is working on this task. /stop it first."); return Done; }
            solution.AskDiscardEdits(t);
            log.SayAnswer();
            return Done;
        }
        if (workers.IsRunningIn(p.Id)) { log.Err("An agent is working in the solution folder. /stop it first."); return Done; }
        if (workers.InUse(p.Id) is { } use) { log.Err(use); return Done; }
        if (solutions.Sol(p.Id) is not { IsDirty: true }) { log.Out("There are no edits waiting to be recorded here."); return Done; }
        solution.AskDiscardEdits(p.Id);
        log.SayAnswer();
        return Done;
    }

    /// <summary>/folder: where the files are, opens that folder, or puts this feature in the solution folder.</summary>
    private Task CmdFolder(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p || solutions.Sol(p.Id) is not { } s) { log.Err("Pick a project first."); return Done; }
        var t = book.Task(data.U.Task);
        var verb = args.Trim().ToLowerInvariant();
        switch (verb)
        {
            case "":
                log.Out((t is { Own: true, Base: not null } ? $"This task's folder: {folders.FolderPath(t)}\n" : "") + $"The solution folder: {p.Folder}, with the files of /{s.Head}");
                return Done;
            case "open":
                solution.OpenFolder(t is null ? p.Folder : folders.WorkFolder(t));
                return Done;
            case var _ when verb.StartsWith("open ", StringComparison.Ordinal):
                if (work.Numbered(verb["open ".Length..].Trim()) is { } numbered) solution.OpenFolder(folders.WorkFolder(numbered));
                return Done;
            case "show":
                if (places.Here is not { } n) { log.Err("Pick a feature first."); return Done; }
                return solution.ShowInFolder(n);
            default:
                log.Err("/folder says where the files are; /folder open opens this task's folder, or the solution's; /folder show puts this feature in the solution folder.");
                return Done;
        }
    }
}
