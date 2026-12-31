using System.Diagnostics;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

// Each task works in a folder of its own, so several agents can work at once, and none in the user's folder. What a task
// did reaches its feature, and the solution folder when that shows the feature, once it is marked as done.
public sealed partial class WorkspaceStore
{
    private readonly Dictionary<string, TaskFolder> _folders = new(StringComparer.Ordinal);

    private string DataFolder => Path.GetDirectoryName(Path.GetFullPath(_file))!;

    private string FoldersOf(string projectId) => Path.Combine(DataFolder, "tasks", projectId.Replace(':', '-'));

    /// <summary>Where a task's folder is, or will be: always the same, since its agent finds their conversation again only there.</summary>
    public string FolderPath(WorkTask t) => Path.Combine(FoldersOf(ProjectOf(t)), t.Id);

    /// <summary>The task's folder, or null when it has none now.</summary>
    private TaskFolder? FolderOf(WorkTask t)
    {
        if (t.Base is not { } commit) return null;
        if (_folders.TryGetValue(t.Id, out var had)) return had;
        return Sol(ProjectOf(t))?.OpenFolder(FolderPath(t), commit) is { } folder ? _folders[t.Id] = folder : null;
    }

    /// <summary>Whether a task still works in the solution folder: it was begun before tasks had folders of their own.</summary>
    private bool InPlace(WorkTask t) => !t.Own && (t.Session is not null || Proj(ProjectOf(t))?.Editing == t.Id);

    /// <summary>Whether a task has edits that aren't recorded yet, as far as is known.</summary>
    public bool HasEdits(WorkTask t) => t.Own ? t is { Base: not null, Edited: true } : Proj(ProjectOf(t))?.Editing == t.Id;

    /// <summary>Whether something is going on for a task that needs its files left alone.</summary>
    private bool IsBusy(WorkTask t) => _running.ContainsKey(t.Id) || _recording.Contains(t.Id) || _closing.Contains(t.Id) || MakerOf(t) is not null;

    /// <summary>The folder a task's files are in: its own, or the solution's.</summary>
    public string WorkFolder(WorkTask t) => t is { Own: true, Base: not null } ? FolderPath(t) : Proj(ProjectOf(t))?.Folder ?? "";

    /// <summary>The edits not recorded yet of a task and its sub-tasks, each with the task that made them.</summary>
    private List<(WorkTask Task, IWorkFolder Folder)> PendingOf(WorkTask t)
    {
        var found = new List<(WorkTask, IWorkFolder)>();
        foreach (var x in TaskSubtree(t.Id).Select(Task).OfType<WorkTask>().Where(HasEdits))
        {
            IWorkFolder? folder = x.Own ? FolderOf(x) : Sol(ProjectOf(x)) is { } s && s.Head == FeatureOf(x) ? s : null;
            if (folder is not null && Safely(() => folder.DirtyFiles().Count > 0, false)) found.Add((x, folder));
        }
        return found;
    }

    /// <summary>
    /// The edits to show for a task: those not recorded yet, and for a rejected one those that were kept. What a rejected
    /// sub-task had changed isn't among what the task above it did, unless that was rejected too.
    /// </summary>
    private List<(WorkTask Task, IWorkFolder Folder)> EditsOf(WorkTask t)
        => [.. PendingOf(t), .. (t.Rejected ? TaskSubtree(t.Id).Select(Task).OfType<WorkTask>() : []).Select(x => (x, KeptOf(x))).Where(x => x.Item2 is not null).Select(x => (x.x, (IWorkFolder)x.Item2!))];

    /// <summary>The task among these whose edits a file has, with its folder.</summary>
    private (WorkTask Task, IWorkFolder Folder)? PendingIn(WorkTask t, string path)
        => EditsOf(t) is var all && all.FindIndex(x => x.Folder.DirtyFiles().Contains(path)) is >= 0 and var i ? all[i] : null;

    /// <summary>
    /// Says why a task can't be worked on now, if it can't: it builds on what the tasks above it did and they on what it
    /// does, so of those only one at a time is at work or has edits not recorded yet.
    /// </summary>
    private bool BusyInChain(WorkTask t)
    {
        if (TaskChain(t).Select(x => x.Id).Union(TaskSubtree(t.Id)).Where(id => id != t.Id).Select(Task).OfType<WorkTask>().FirstOrDefault(x => IsBusy(x) || HasEdits(x)) is not { } other) return false;
        var which = $"“{other.Title}”, {(TaskChain(t).Contains(other) ? "which this is a sub-task of" : "a sub-task of this one")},";
        if (_recording.Contains(other.Id)) Fail($"{which} is being recorded. Wait a moment for it to finish.");
        else if (_closing.Contains(other.Id)) Fail($"{which} {ClosingText(other)}. Wait a moment for it to finish.");
        else if (_running.ContainsKey(other.Id)) Fail($"{AgentOf(other).Name} is working on {which.TrimEnd(',')}. Wait for it to finish, then mark that task as done.", "Open that task", () => GoTo(other));
        else Fail($"{which} has edits not recorded yet. Mark it as done to record them, or discard them, first.", "Open that task", () => GoTo(other));
        return true;
    }

    // ---------- taking turns ----------

    /// <summary>The most agents that may be asked to work at once.</summary>
    public const int MostAtOnce = 20;

    private readonly HashSet<string> _atWork = new(StringComparer.Ordinal);
    private readonly List<(string Task, TaskCompletionSource<bool> Go)> _turns = [];

    /// <summary>Whether a task's prompt waits until another agent has finished.</summary>
    public bool IsWaiting(string taskId) => _turns.Exists(x => x.Task == taskId);

    /// <summary>The tasks whose folder is being made ready.</summary>
    private readonly HashSet<string> _preparing = new(StringComparer.Ordinal);

    public bool IsPreparing(string taskId) => _preparing.Contains(taskId);

    /// <summary>Waits until the task's agent may work: at once, unless as many as may are at work. False when it is stopped before.</summary>
    private async Task<bool> Turn(WorkTask t, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return false;
        if (_atWork.Contains(t.Id)) return true;
        if (_atWork.Count < Math.Max(1, U.AtOnce) && _turns.Count == 0) { _atWork.Add(t.Id); return true; }
        var go = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _turns.Add((t.Id, go));
        Commit();
        using var stop = cancel.Register(() => go.TrySetResult(false));
        var goes = await go.Task;
        _turns.RemoveAll(x => x.Go == go);
        return goes;
    }

    /// <summary>The task's agent has finished: the next in line may start.</summary>
    private void EndTurn(WorkTask t)
    {
        _atWork.Remove(t.Id);
        NextTurns();
    }

    private void NextTurns()
    {
        while (_atWork.Count < Math.Max(1, U.AtOnce) && _turns.Count > 0)
        {
            var (task, go) = _turns[0];
            _turns.RemoveAt(0);
            if (go.TrySetResult(true)) _atWork.Add(task);
        }
    }

    // ---------- making a folder ready ----------

    /// <summary>
    /// Makes the task's folder ready for its agent: made with its feature's newest files when it has none, or brought up to
    /// them when it has no edits. Edits in the solution folder that belong to no task come along. Throws when that can't be done.
    /// </summary>
    private async Task Prepare(WorkTask t, Project p, Solution s, CancellationToken cancel)
    {
        if (!t.Own || cancel.IsCancellationRequested) return;
        var (feature, path, had, free) = (FeatureOf(t), FolderPath(t), FolderOf(t), p.Editing is null && t.AskedBy is null);
        if (t.Base is not null && had is null)
            Say(t, "note", "This task's folder was not there any more, so it is made anew." + (t.Edited ? " The edits in it that weren't recorded are gone with it." : ""));
        _preparing.Add(t.Id);
        CommitSoon();
        try
        {
            await Tidying;
            var (folder, moved, missing) = await System.Threading.Tasks.Task.Run(() =>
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
            (t.Base, t.Edited) = (folder.Commit, moved.Count > 0 || t.Edited && had is not null);
            if (moved.Count > 0)
                Say(t, "note", $"The solution folder had edits not recorded yet ({string.Join(", ", moved.Take(5))}{(moved.Count > 5 ? $" and {moved.Count - 5} more" : "")}). They are in this task's folder now, and are recorded with it.");
            if (missing.Count > 0) Say(t, "note", $"Not copied to this task's folder: {string.Join(", ", missing)}. The project's settings say what to copy.");
            // Saved before anything is done in it, so that it is known for this task's whatever happens.
            Commit();
            if (had is null) await RunPrepare(t, p, cancel);
        }
        finally
        {
            _preparing.Remove(t.Id);
            CommitSoon();
        }
    }

    /// <summary>Runs what the project has to run in each new folder.</summary>
    private async Task RunPrepare(WorkTask t, Project p, CancellationToken cancel)
    {
        foreach (var command in p.Prepare.ToList())
            if (!cancel.IsCancellationRequested && await RunQuietly(FolderPath(t), command, cancel) is { } why)
                Say(t, "note", $"“{command}” didn't work in this task's folder: {why} {AgentOf(t).Name} goes on without it.");
    }

    /// <summary>Runs a command to its end, for its effect; returns what went wrong, with the last it said, or null.</summary>
    private static async Task<string?> RunQuietly(string folder, string line, CancellationToken cancel)
    {
        if (CommandProblem(line) is { } not) return not;
        var (code, said) = await RunToEnd(folder, line, cancel);
        var last = said.FindLast(l => !string.IsNullOrWhiteSpace(l))?.Trim();
        return cancel.IsCancellationRequested || code == 0 ? null : code is null ? last : $"it ended with code {code}{(last is null ? "" : $" ({OneLine(last, 200)})")}.";
    }

    /// <summary>The most lines kept of what a command says: its last ones.</summary>
    private const int SaidMost = 200;

    /// <summary>
    /// Runs one plain command to its end, or until it is stopped, with all it started. Returns what it ended with (null
    /// when it couldn't be started: why is what it said then) and the end of what it said.
    /// </summary>
    /// <param name="unattended">Whether to tell it that nobody watches: test runners that would wait for changes run once then.</param>
    private static async Task<(int? Code, List<string> Said)> RunToEnd(string folder, string line, CancellationToken cancel, bool unattended = false)
    {
        var args = SplitArgs(line);
        if (args.Count == 0) return (null, ["there is no command."]);
        var start = new ProcessStartInfo(LocateIn(folder, args[0])) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args.Skip(1)) start.ArgumentList.Add(a);
        if (unattended)
        {
            start.Environment["CI"] = "true";
            // Told so, .NET's own command waits for its usage statistics to be sent: some ten seconds each time.
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            // .NET builds leave helpers behind for the next one, which keep the folder from being removed.
            start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        }
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var said = new Queue<string>();
        void Said(object _, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            lock (said)
            {
                said.Enqueue(e.Data);
                if (said.Count > SaidMost) said.Dequeue();
            }
        }
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += Said;
        process.ErrorDataReceived += Said;
        process.Exited += (_, _) => gone.TrySetResult();
        try { process.Start(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return (null, [e.Message]); }
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var stop = cancel.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        await gone.Task;
        // The rest of what it said. Not for ever: a program it left running may hold on to the output.
        await System.Threading.Tasks.Task.WhenAny(process.WaitForExitAsync(CancellationToken.None), System.Threading.Tasks.Task.Delay(3000, CancellationToken.None));
        lock (said) return (process.ExitCode, [.. said]);
    }

    /// <summary>Why a line isn't one plain command, or null when it is.</summary>
    public static string? CommandProblem(string line)
        => line.IndexOfAny(ShellMeta) >= 0 ? "one plain command only: no & | ; < > ^ % $ ` or line breaks." : null;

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
        if (changed) Commit();
    }

    /// <summary>Looks at a task's folder again, not on the window's thread, and keeps whether it has edits.</summary>
    private async Task LookAt(WorkTask t)
    {
        if (FolderOf(t) is not { } folder) return;
        try
        {
            t.Edited = await System.Threading.Tasks.Task.Run(() =>
            {
                folder.LookAgain();
                return folder.IsDirty;
            });
        }
        catch (Exception e) when (IsTrouble(e)) { /* what reads it next says so */ }
        CompareSoon(ProjectOf(t));
    }

    // ---------- when work clashes ----------

    /// <summary>
    /// After a recording that didn't happen because other work changed the same places: the task's folder has both versions
    /// now, and its agent puts them together. The task stays open, for the user to look at the result before it is recorded.
    /// </summary>
    private Task PutTogether(WorkTask t, Project p, Solution s, List<string> files)
    {
        var agent = AgentOf(t).Name;
        var where = $"{string.Join(", ", files.Take(5))}{(files.Count > 5 ? $" and {files.Count - 5} more" : "")}";
        Say(t, "note", $"Not recorded yet: other work recorded in /{FeatureOf(t)} meanwhile changed the same places ({where}). {agent} is putting the two together in this task's folder. Look at the result, then mark the task as done again.");
        return AskToCombine(t, p, s, files);
    }

    private Task AskToCombine(WorkTask t, Project p, Solution s, List<string> files)
    {
        var folder = FolderOf(t);
        var marked = Safely(() => folder?.Marked() ?? [], []);
        var rest = files.Except(marked).ToList();
        var text = "While you worked on this task, other work was recorded in the same feature, and the two changed the same places. Your folder now has the feature's newest files with your changes in them."
            + (marked.Count > 0 ? $"\n\nIn these files both versions are marked, the feature's between “<<<<<<< in the feature now” and “=======”, yours from there to “>>>>>>> this work”:\n{string.Join('\n', marked.Select(f => "- " + f))}" : "")
            + (rest.Count > 0 ? $"\n\nIn these files the clash can't be marked: one side removed what the other changed, or the file isn't text and is as you left it. Look at what this task needs of them:\n{string.Join('\n', rest.Select(f => "- " + f))}" : "")
            + "\n\nPut the two together so that both still do what they were made for, and leave no marks. Change nothing else. Then say in a sentence or two how you did it, and what the user should check.";
        return Begin(t, p, s, text, silent: true);
    }

    // ---------- removing it ----------

    /// <summary>The folders being removed: done when none is.</summary>
    public Task Tidying { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>Removes a task's folder in the background, with whatever is in it.</summary>
    private void DropFolder(WorkTask t)
    {
        _folders.Remove(t.Id);
        if (!t.Own) return;
        (t.Base, t.Edited) = (null, false);
        var path = FolderPath(t);
        Tidying = Then(Tidying, () => TaskFolder.Remove(path));
    }

    private static async Task Then(Task before, Action action)
    {
        await before.ConfigureAwait(false);
        await System.Threading.Tasks.Task.Run(() =>
        {
            try { action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a program uses it: it goes the next time the app starts */ }
        }).ConfigureAwait(false);
    }

    /// <summary>Removes the folders of tasks that were done, or being removed, when the app was closed. Those with work in them stay.</summary>
    private void TidyFolders()
    {
        foreach (var t in D.Tasks.Where(t => t is { Done: true, Base: not null })) DropFolder(t);
        _ = LookAtAll(D.Tasks.Where(t => t.Base is not null).ToList());
        TidyCheckFolders();
        var root = Path.Combine(DataFolder, "tasks");
        if (!Directory.Exists(root)) return;
        var kept = D.Tasks.Where(t => t.Base is not null).Select(FolderPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Tidying = Then(Tidying, () =>
        {
            foreach (var folder in Directory.EnumerateDirectories(root).SelectMany(Directory.EnumerateDirectories).ToList())
                if (!kept.Contains(folder) && TaskFolder.IsLeftOver(folder))
                    try { TaskFolder.Remove(folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next time */ }
        });
    }

    /// <summary>Throws away the edits of a task and its sub-tasks that aren't recorded: asks first.</summary>
    public void AskDiscardEdits(WorkTask t)
    {
        var all = PendingOf(t);
        if (all.Count == 0) return;
        if (all.Exists(x => IsBusy(x.Task))) { Fail("The task is at work. Wait for it to finish, or stop it, first."); return; }
        if (all.Find(x => !x.Task.Own).Task is not null) { AskDiscardEdits(ProjectOf(t)); return; }
        var files = all.SelectMany(x => x.Folder.DirtyFiles()).Distinct(StringComparer.Ordinal).ToList();
        Ask("Discard edits", $"The edits not recorded yet in {Plural(files.Count, "file")} ({string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")}) will be thrown away: this task's files go back to those of /{FeatureOf(t)}. This can't be undone.", () =>
        {
            foreach (var (task, folder) in all)
                try
                {
                    ((TaskFolder)folder).Discard();
                    task.Edited = false;
                }
                catch (Exception ex) when (IsTrouble(ex)) { Fail(ex.Message); return; }
            Commit();
            CompareSoon(ProjectOf(t));
            NextAsked(ProjectOf(t));
        }, "Discard");
    }

    /// <summary>The copies of a project for agents to read (see <see cref="CopyFolder"/>), those of earlier versions of the app included.</summary>
    private IEnumerable<string> Copies(string projectId)
        => Path.GetDirectoryName(CopyFolder(projectId, "x")) is { } all && Directory.Exists(all)
            ? Directory.EnumerateDirectories(all).Where(d => Path.GetFileName(d) is var name && (name == projectId || name.StartsWith(projectId + "-", StringComparison.Ordinal))).ToList() : [];

    private static void DropCopy(string copy)
    {
        try
        {
            if (!Directory.Exists(copy)) return;
            Directory.Delete(copy, recursive: true);
            File.Delete(copy + ".commit");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only a copy, in the app's own folder */ }
    }

    // ---------- the solution folder ----------

    /// <summary>Puts a feature's files in the solution folder.</summary>
    public async Task ShowInFolder(FeatureNode n)
    {
        if (Sol(n.Project) is not { } s || Busy is not null) return;
        if (InUse(n.Project) is { } use) { Fail(use); return; }
        Busy = $"Putting /{n.Feature} in the solution folder…";
        Commit();
        string? why = null;
        try
        {
            why = await System.Threading.Tasks.Task.Run(() =>
            {
                s.Touch();
                if (s.Head == n.Feature) return null;
                if (s.IsDirty && !s.CanCarryTo(n.Feature)) return $"The solution folder has edits not recorded yet in /{s.Head}. Discard them, or start a task there: it takes them along.";
                s.Switch(n.Feature);
                s.PendingActs();
                return null;
            });
        }
        catch (Exception ex) when (IsTrouble(ex)) { why = ex.Message; }
        Busy = null;
        if (why is not null) Fail(why);
        else Commit();
    }

    /// <summary>
    /// After a recording: the solution folder shows the feature it went into, when nothing else is going on in the project
    /// and the folder has no edits of its own.
    /// </summary>
    private bool MayFollow(WorkTask t)
        => !D.Tasks.Exists(x => x != t && ProjectOf(x) == ProjectOf(t) && !IsQuestion(x) && (IsBusy(x) || HasEdits(x)));

    /// <summary>Opens a folder in the system's file manager.</summary>
    public void OpenFolder(string folder)
    {
        try { OpenPath(folder); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { Fail($"{folder} couldn't be opened: {e.Message}"); }
    }

    /// <summary>What opens a folder; tests take it over.</summary>
    public Action<string> OpenPath { get; set; } = folder =>
    {
        if (!Directory.Exists(folder)) throw new IOException("it is not there.");
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    };

    /// <summary>/folder: where the files are, opens that folder, or puts this feature in the solution folder.</summary>
    internal Task CmdFolder(string args)
    {
        if (Proj(U.Project) is not { } p || Sol(p.Id) is not { } s) { Err("Pick a project first."); return Done; }
        var t = Task(U.Task);
        var verb = args.Trim().ToLowerInvariant();
        switch (verb)
        {
            case "":
                Out((t is { Own: true, Base: not null } ? $"This task's folder: {FolderPath(t)}\n" : "") + $"The solution folder: {p.Folder}, with the files of /{s.Head}");
                return Done;
            case "open":
                OpenFolder(t is null ? p.Folder : WorkFolder(t));
                return Done;
            case var _ when verb.StartsWith("open ", StringComparison.Ordinal):
                if (Numbered(verb["open ".Length..].Trim()) is { } numbered) OpenFolder(WorkFolder(numbered));
                return Done;
            case "show":
                if (Here is not { } n) { Err("Pick a feature first."); return Done; }
                return ShowInFolder(n);
            default:
                Err("/folder says where the files are; /folder open opens this task's folder, or the solution's; /folder show puts this feature in the solution folder.");
                return Done;
        }
    }

    /// <summary>/jobs most: how many agents may work at once.</summary>
    private void CmdMost(string args)
    {
        if (args.Length == 0) { Out($"{Plural(U.AtOnce, "agent")} may work at once; further prompts wait for their turn. /jobs most <number> changes it."); return; }
        if (!int.TryParse(args, out var most) || most is < 1 or > MostAtOnce) { Err($"/jobs most <number>, from 1 to {MostAtOnce}."); return; }
        U.AtOnce = most;
        NextTurns();
        Out($"{Plural(most, "agent")} may work at once.");
    }
}
