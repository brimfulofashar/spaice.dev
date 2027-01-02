using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>The commands that pick, begin, rename and delete tasks.</summary>
[Part]
public sealed class TaskCommands(AppData data, Tree tree, TaskBook book, Places places, CommandLog log, Navigation go, RepositoryNotes notes, SubTasks subTasks, Finder finder) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(200, "task", "[<number | title> | sub <title> | rename <title> | delete]", "Open a task listed by /ls, add a sub-task, rename or delete it", CmdTask, _ => (places.Here is { } n ? data.D.Tasks.Where(t => t.Node == n.Id).OrderBy(t => t.Time).Select(t => t.Title) : []).Concat(["sub ", "rename ", "delete"])),
        new(210, "new", "", "Start a new task: your next prompt starts it", CmdNew),
    ];

    private Task CmdTask(string args)
    {
        var a = args.Trim();
        // /task sub <title>, /task rename <title> and /task delete act on the open task; anything else names a task to open.
        var (verb, rest) = Word(a);
        if (verb is "sub" or "rename" && rest.Length > 0 || verb == "delete" && rest.Length == 0)
        {
            if (book.Task(data.U.Task) is not { } open) { log.Err("Open a task first: /ls lists them, /task <number> opens one."); return Done; }
            if (verb == "sub") subTasks.AddSubTask(open.Id, rest);
            else if (verb == "rename") notes.RenameTask(open, rest);
            else { subTasks.AskDeleteTask(); log.SayAnswer(); }
            return Done;
        }
        if (a.Length == 0)
        {
            log.Out(book.Task(data.U.Task) is { } open ? $"Open: {open.Title}" : "No task is open: your next prompt starts one.");
            return Done;
        }
        WorkTask? pick;
        if (int.TryParse(a, out var i))
        {
            if (i < 1 || i > finder.ListedTasks.Count) { log.Err($"There's no task {i} in the last /ls."); return Done; }
            pick = book.Task(finder.ListedTasks[i - 1]);
        }
        else
        {
            var subtree = tree.Node(data.U.Node) is { } n ? tree.Subtree(n.Id).ToHashSet() : null;
            var pool = data.D.Tasks.Where(t => subtree?.Contains(t.Node) ?? t.Project == data.U.Project).OrderBy(t => t.Time).ToList();
            pick = pool.FirstOrDefault(t => t.Title.Equals(a, StringComparison.OrdinalIgnoreCase))
                   ?? pool.FirstOrDefault(t => t.Title.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                   ?? pool.FirstOrDefault(t => t.Title.Contains(a, StringComparison.OrdinalIgnoreCase));
        }
        if (pick is null) { log.Err($"No task here matches “{a}”. /ls lists them."); return Done; }
        if (pick.Node != data.U.Node && !(tree.Node(data.U.Node) is { } at && tree.Subtree(at.Id).Contains(pick.Node))) go.SelectNode(pick.Node);
        go.SelectTask(pick.Id);
        return Done;
    }

    private Task CmdNew(string args)
    {
        if (places.Here is not { Feature.Length: > 0 } n) { log.Err("Pick a feature first: /cd <feature>"); return Done; }
        if (n.Id != data.U.Node) go.SelectNode(n.Id);
        else go.ClearTask();
        log.Out($"Your next prompt starts a new task in /{n.Feature}.");
        return Done;
    }
}
