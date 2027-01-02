using System.Collections.Concurrent;
using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.Changes;
using VersionControl.Storage;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Chat;

/// <summary>Runs one of the project's allowed commands for "!command", with its output in the chat.</summary>
[Part]
public sealed class AllowedCommands(AppData data, Activity activity, Solutions solutions, Tree tree, TaskBook book, CommandLog log, Workers workers, TaskFolders folders) : IStops, ITyped
{
    public char Mark => '!';

    private CancellationTokenSource? _command;

    /// <summary>The "!" command that's running, if any.</summary>
    public string? CommandRunning { get; private set; }

    // ---------- allowed commands ----------

    /// <summary>
    /// Runs one of the project's allowed commands (with any arguments) in the picked task's folder, or, when it has none,
    /// in the solution folder, switched to the picked feature, showing its output in the stream. No shell: one plain
    /// command, nothing chained.
    /// </summary>
    public Task Run(string line)
    {
        Task No(string why) { log.Err(why); data.Commit(); return Done; }
        if (solutions.Proj(data.U.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return No("Pick a project first.");
        var allowed = p.Commands.Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var list = allowed.Count > 0 ? string.Join(", ", allowed) : "none yet; add them in the project's settings";
        if (line.Length == 0) { log.Out("Allowed here: " + list); data.Commit(); return Done; }
        if (CommandRunning is not null) return No($"“{CommandRunning}” is running. /stop it first.");
        if (PlainCommand.Problem(line) is { } not) return No(Cap(not));
        if (!allowed.Any(c => line == c || line.StartsWith(c + " ", StringComparison.Ordinal)))
            return No($"“{line}” isn't one of the project's allowed commands ({list}).");
        if (book.Task(data.U.Task) is { } its && activity.IsRunning(its.Id)) return No((activity.IsTesting(its.Id) ? "This task is being tested" : "The agent is working on this task") + ". Wait for it, or /stop it.");
        if (book.Task(data.U.Task) is { Own: true, Base: not null } own && folders.FolderOf(own) is not null)
        {
            if (activity.IsRecording(own.Id)) return No("This task is being recorded. Wait a moment for it to finish.");
            return Runs(own.Id, folders.FolderPath(own));
        }
        if (workers.InUse(p.Id) is { } use) return No(use);
        // The folder holds the picked task's feature (or the picked feature), as for a prompt.
        s.Touch();
        var feature = book.Task(data.U.Task) is { } t ? t.Feature : tree.Node(data.U.Node) is { Feature.Length: > 0 } n ? n.Feature : null;
        if (feature is not null && s.Head != feature)
        {
            if (s.IsDirty && !s.CanCarryTo(feature)) return No($"The folder has edits not recorded yet in /{s.Head}. Finish or discard them before running in /{feature}.");
            try { s.Switch(feature); }
            catch (CgException ex) { return No(ex.Message); }
        }
        return Runs(null, p.Folder);

        async Task Runs(string? task, string folder)
        {
            var cancel = new CancellationTokenSource();
            _command = cancel;
            CommandRunning = line;
            data.Commit();
            await RunProcess(folder, PlainCommand.Split(line), cancel);
            if (book.Task(task) is not { } t) return;
            await folders.LookAt(t);
            data.Commit();
        }
    }

    public bool IsShown => _command is not null;

    /// <summary>Stops the "!" command that is running, if any: its output says so.</summary>
    public string? Stop(string? project)
    {
        _command?.Cancel();
        return null;
    }

    private async Task RunProcess(string folder, List<string> args, CancellationTokenSource cancel)
    {
        var output = log.Add("out", "");
        var queue = new ConcurrentQueue<string>();
        try
        {
            var run = PlainCommand.Run(folder, args, queue.Enqueue, cancel.Token);
            var text = new StringBuilder();
            var lines = 0;
            while (true)
            {
                var finished = await Task.WhenAny(run, Task.Delay(150)) == run;
                var more = false;
                while (queue.TryDequeue(out var l))
                {
                    if (++lines <= OutputMax) text.AppendLine(l);
                    else if (lines == OutputMax + 1) text.AppendLine("… (more output not shown)");
                    more = true;
                }
                if (more) { output.Text = text.ToString().Replace("\r\n", "\n").TrimEnd(); data.Commit(); }
                if (finished) break;
            }
            var (code, notStarted) = await run;
            if (notStarted is not null) { output.Text = $"Couldn't start {args[0]}: {notStarted}"; return; }
            var end = cancel.IsCancellationRequested ? "Stopped." : code != 0 ? $"Exited with code {code}." : lines == 0 ? "Done (no output)." : "";
            if (end.Length > 0) output.Text = (output.Text.Length > 0 ? output.Text + "\n" : "") + end;
            if (code != 0 && !cancel.IsCancellationRequested) log.Add("err", end);
        }
        finally
        {
            _command = null;
            CommandRunning = null;
            cancel.Dispose();
            solutions.Sol(data.U.Project)?.Touch();
            data.Commit();
        }
    }
}
