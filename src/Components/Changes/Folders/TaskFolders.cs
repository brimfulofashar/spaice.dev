using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Changes;

/// <summary>Each task works in a folder of its own, so several agents can work at once, and none in the user's folder. What a task did reaches its feature, and the solution folder when that shows the feature, once it is marked as done. What a rejected task had changed is kept.</summary>
[Part]
public sealed class TaskFolders(AppData data, Activity activity, Tidier tidier, Solutions solutions, TaskBook book, Workers workers, Hooks hooks) : IFollowsProjects, IFollowsTasks
{
    private readonly Dictionary<string, TaskFolder> _folders = new(StringComparer.Ordinal);

    private string FoldersOf(string projectId) => Path.Combine(data.DataFolder, "tasks", projectId.Replace(':', '-'));

    /// <summary>Where a task's folder is, or will be: always the same, since its agent finds their conversation again only there.</summary>
    public string FolderPath(WorkTask t) => Path.Combine(FoldersOf(t.Project), t.Id);

    /// <summary>The task's folder, or null when it has none now.</summary>
    public TaskFolder? FolderOf(WorkTask t)
    {
        if (t.Base is not { } commit) return null;
        if (_folders.TryGetValue(t.Id, out var had)) return had;
        return solutions.Sol(t.Project)?.OpenFolder(FolderPath(t), commit) is { } folder ? _folders[t.Id] = folder : null;
    }

    /// <summary>The task has this folder from now on.</summary>
    public void KeepFolder(WorkTask t, TaskFolder folder) => _folders[t.Id] = folder;

    /// <summary>The folder a task's files are in: its own, or the solution's.</summary>
    public string WorkFolder(WorkTask t) => t is { Own: true, Base: not null } ? FolderPath(t) : solutions.Proj(t.Project)?.Folder ?? "";

    /// <summary>The edits not recorded yet of a task and its sub-tasks, each with the task that made them.</summary>
    public List<(WorkTask Task, IWorkFolder Folder)> PendingOf(WorkTask t)
    {
        var found = new List<(WorkTask, IWorkFolder)>();
        foreach (var x in book.TaskSubtree(t.Id).Select(book.Task).OfType<WorkTask>().Where(book.HasEdits))
        {
            IWorkFolder? folder = x.Own ? FolderOf(x) : solutions.Sol(x.Project) is { } s && s.Head == x.Feature ? s : null;
            if (folder is not null && Safely(() => folder.DirtyFiles().Count > 0, false)) found.Add((x, folder));
        }
        return found;
    }

    /// <summary>
    /// The edits to show for a task: those not recorded yet, and for a rejected one those that were kept. What a rejected
    /// sub-task had changed isn't among what the task above it did, unless that was rejected too.
    /// </summary>
    public List<(WorkTask Task, IWorkFolder Folder)> EditsOf(WorkTask t)
        => [.. PendingOf(t), .. (t.Rejected ? book.TaskSubtree(t.Id).Select(book.Task).OfType<WorkTask>() : []).Select(x => (x, KeptOf(x))).Where(x => x.Item2 is not null).Select(x => (x.x, (IWorkFolder)x.Item2!))];

    /// <summary>The task among these whose edits a file has, with its folder.</summary>
    public (WorkTask Task, IWorkFolder Folder)? PendingIn(WorkTask t, string path)
        => EditsOf(t) is var all && all.FindIndex(x => x.Folder.DirtyFiles().Contains(path)) is >= 0 and var i ? all[i] : null;

    // ---------- making a folder ready ----------

    /// <summary>
    /// Makes the task's folder ready for its agent: made with its feature's newest files when it has none, or brought up to
    /// them when it has no edits. Edits in the solution folder that belong to no task come along. Throws when that can't be done.
    /// </summary>
    public async Task Prepare(WorkTask t, Project p, Solution s, CancellationToken cancel)
    {
        if (!t.Own || cancel.IsCancellationRequested) return;
        var (feature, path, had, free) = (t.Feature, FolderPath(t), FolderOf(t), p.Editing is null && t.AskedBy is null);
        if (t.Base is not null && had is null)
            t.Say("note", "This task's folder was not there any more, so it is made anew." + (t.Edited ? " The edits in it that weren't recorded are gone with it." : ""));
        var preparing = activity.Prepares(t.Id);
        data.CommitSoon();
        try
        {
            await tidier.Tidying;
            var (folder, moved, missing) = await Task.Run(() =>
            {
                if (had is null)
                {
                    var made = s.MakeFolder(path, feature);
                    return (made, free ? s.MoveEditsTo(made, feature) : [], made.Copy(p.Folder, p.Copies));
                }
                had.LookAgain();
                if (!had.IsDirty) had.MoveTo(s.TipOf(feature));
                return (had, [], []);
            });
            _folders[t.Id] = folder;
            t.WorksOn(folder.Commit, edited: moved.Count > 0 || t.Edited && had is not null);
            if (moved.Count > 0)
                t.Say("note", $"The solution folder had edits not recorded yet ({string.Join(", ", moved.Take(5))}{(moved.Count > 5 ? $" and {moved.Count - 5} more" : "")}). They are in this task's folder now, and are recorded with it.");
            if (missing.Count > 0) t.Say("note", $"Not copied to this task's folder: {string.Join(", ", missing)}. The project's settings say what to copy.");
            // Saved before anything is done in it, so that it is known for this task's whatever happens.
            data.Commit();
            if (had is null) await RunPrepare(t, p, cancel);
        }
        finally
        {
            preparing.Dispose();
            data.CommitSoon();
        }
    }

    /// <summary>Runs what the project has to run in each new folder.</summary>
    public async Task RunPrepare(WorkTask t, Project p, CancellationToken cancel)
    {
        foreach (var command in p.Prepare.ToList())
            if (!cancel.IsCancellationRequested && await RunQuietly(FolderPath(t), command, cancel) is { } why)
                t.Say("note", $"“{command}” didn't work in this task's folder: {why} {workers.AgentOf(t).Name} goes on without it.");
    }

    /// <summary>Runs a command to its end, for its effect; returns what went wrong, with the last it said, or null.</summary>
    private static async Task<string?> RunQuietly(string folder, string line, CancellationToken cancel)
    {
        if (PlainCommand.Problem(line) is { } not) return not;
        var (code, said) = await PlainCommand.Run(folder, line, cancel);
        var last = said.FindLast(l => !string.IsNullOrWhiteSpace(l))?.Trim();
        return cancel.IsCancellationRequested || code == 0 ? null : code is null ? last : $"it ended with code {code}{(last is null ? "" : $" ({OneLine(last, 200)})")}.";
    }

    /// <summary>Looks at the folders of open tasks when the app starts: an agent may have been at work when it was closed.</summary>
    private async Task LookAtAll(List<WorkTask> tasks)
    {
        var changed = false;
        foreach (var t in tasks)
        {
            var was = t.Edited;
            await LookAt(t);
            changed |= t.Edited != was;
        }
        if (changed) data.Commit();
    }

    /// <summary>Looks at a task's folder again, not on the window's thread, and keeps whether it has edits.</summary>
    public async Task LookAt(WorkTask t)
    {
        if (FolderOf(t) is not { } folder) return;
        try
        {
            t.Edited = await Task.Run(() =>
            {
                folder.LookAgain();
                return folder.IsDirty;
            });
        }
        catch (Exception e) when (IsTrouble(e)) { /* what reads it next says so */ }
        foreach (var x in hooks.Of<IFollowsTasks>()) x.Edited(t.Project);
    }

    /// <summary>Removes a task's folder in the background, with whatever is in it.</summary>
    public void DropFolder(WorkTask t)
    {
        _folders.Remove(t.Id);
        if (!t.Own) return;
        t.LeavesFolder();
        var path = FolderPath(t);
        tidier.Tidies(() => TaskFolder.Remove(path));
    }

    /// <summary>A deleted task's folder goes with it, and what was kept of it.</summary>
    public void Removed(WorkTask t)
    {
        DropFolder(t);
        DropKept(t);
    }

    /// <summary>Removes the folders of tasks that were done, or being removed, when the app was closed. Those with work in them stay.</summary>
    public void Starts()
    {
        foreach (var t in data.D.Tasks.Where(t => t is { Done: true, Base: not null })) DropFolder(t);
        _ = LookAtAll(data.D.Tasks.Where(t => t.Base is not null).ToList());
        var root = Path.Combine(data.DataFolder, "tasks");
        if (!Directory.Exists(root)) return;
        var kept = data.D.Tasks.Where(t => t.Base is not null).Select(FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        tidier.Tidies(() =>
        {
            foreach (var folder in Directory.EnumerateDirectories(root).SelectMany(Directory.EnumerateDirectories).ToList())
                if (!kept.Contains(folder) && TaskFolder.IsLeftOver(folder))
                    try { TaskFolder.Remove(folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next time */ }
        });
    }
    private readonly Dictionary<string, KeptEdits> _kept = new(StringComparer.Ordinal);

    /// <summary>Where the edits of a rejected task are kept: beside the app's data, and not in the project.</summary>
    public string KeptPath(WorkTask t) => Path.Combine(data.DataFolder, "kept", t.Project.Replace(':', '-'), t.Id);

    /// <summary>What a rejected task had changed, or null when it had changed nothing.</summary>
    public KeptEdits? KeptOf(WorkTask t)
    {
        if (t.Kept is null) return null;
        if (_kept.TryGetValue(t.Id, out var had)) return had;
        return Safely(() => KeptEdits.Open(KeptPath(t)), null) is { } kept ? _kept[t.Id] = kept : null;
    }

    /// <summary>What is kept of a task is looked up anew.</summary>
    public void ForgetKept(WorkTask t) => _kept.Remove(t.Id);

    public void DropKept(WorkTask t)
    {
        _kept.Remove(t.Id);
        if (t.Kept is null) return;
        t.Kept = null;
        var path = KeptPath(t);
        tidier.Tidies(() => KeptEdits.Remove(path));
    }
}
