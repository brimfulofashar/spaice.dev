namespace spaice.dev.App.Base;

/// <summary>
/// What is going on with tasks at this moment: whose agent runs, which are being recorded, closed, planned or built. This
/// is the one place that knows; nothing of it is saved. Tasks are named by their ids.
/// </summary>
[Part]
public sealed class Activity
{
    private readonly Dictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
    private readonly HashSet<string> _recording = new(StringComparer.Ordinal), _closing = new(StringComparer.Ordinal), _preparing = new(StringComparer.Ordinal),
        _planning = new(StringComparer.Ordinal), _building = new(StringComparer.Ordinal), _inHand = new(StringComparer.Ordinal), _testing = new(StringComparer.Ordinal), _troubled = new(StringComparer.Ordinal);

    // ---------- agents at work ----------

    /// <summary>What agents are working on: tasks, and the keys of other work (see <see cref="AboutKey"/>).</summary>
    public IReadOnlyCollection<string> Running => _running.Keys;

    public bool IsRunning(string key) => _running.ContainsKey(key);

    /// <summary>An agent begins something: what stops it.</summary>
    public CancellationTokenSource Runs(string key) => _running[key] = new CancellationTokenSource();

    /// <summary>The agent has finished, whatever came of it.</summary>
    public void Ran(string key)
    {
        if (_running.Remove(key, out var cancel)) cancel.Dispose();
    }

    /// <summary>Stops an agent, if one is on this.</summary>
    public void Stop(string key)
    {
        if (_running.TryGetValue(key, out var cancel)) cancel.Cancel();
    }

    /// <summary>The key of the agent describing a recording's files.</summary>
    public static string AboutKey(string group) => "about:" + group;

    // ---------- what the app does with a task's files ----------

    public IReadOnlyCollection<string> Recording => _recording;

    /// <summary>Whether a task's edits are being recorded, in the background: some seconds in a large project.</summary>
    public bool IsRecording(string task) => _recording.Contains(task);

    /// <summary>Whether a task is being rejected or taken up again: its files are copied in the background.</summary>
    public bool IsClosing(string task) => _closing.Contains(task);

    public bool IsPreparing(string task) => _preparing.Contains(task);

    /// <summary>Whether what a task's agent did is being built and tested. It counts as running then, too: it can be stopped, and its files are left alone.</summary>
    public bool IsTesting(string task) => _testing.Contains(task);

    /// <summary>Whether the agent is planning a new task: it reads, and nothing is made.</summary>
    public bool IsPlanning(string task) => _planning.Contains(task);

    /// <summary>Whether a task's plan is building its parts now (running, recording, describing).</summary>
    public bool IsBuilding(string task) => _building.Contains(task);

    public Doing Records(params string[] tasks) => Saves(_recording, tasks);

    public Doing Closes(params string[] tasks) => Saves(_closing, tasks);

    public Doing Prepares(string task) => new(_preparing, [task]);

    public Doing Tests(string task) => new(_testing, [task]);

    public Doing Plans(string task) => new(_planning, [task]);

    /// <summary>A plan begins to build its parts; null when it does already.</summary>
    public Doing? Builds(string task) => _building.Contains(task) ? null : new(_building, [task]);

    /// <summary>Whether a part of a plan is being built for it now: from when the plan begins it until it is recorded or left off.</summary>
    public bool IsInHand(string part) => _inHand.Contains(part);

    public Doing TakesInHand(string part) => new(_inHand, [part]);

    /// <summary>What went on by itself when what it waited for ended: done when none of it is under way.</summary>
    public Task GoingOn { get; private set; } = Task.CompletedTask;

    public void GoesOn(Task work) => GoingOn = Task.WhenAll(GoingOn, work);

    /// <summary>The recordings under way, and other moves of a task's files: done when none is. The window waits for it before it closes.</summary>
    public Task Saving { get; private set; } = Task.CompletedTask;

    private Doing Saves(HashSet<string> among, string[] tasks)
    {
        // Asynchronously: whoever waits goes on once the task has its recording and is saved.
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Saving = Task.WhenAll(Saving, finished.Task);
        return new Doing(among, tasks, finished);
    }

    // ---------- a project's features ----------

    /// <summary>The key of the agent planning a project's features.</summary>
    public const string PlanKey = "plan";

    /// <summary>Whether the project dialog is open: it shows problems of its own.</summary>
    public bool InDialog { get; set; }

    /// <summary>The project the dialog is open for; null for a new one, or while it is shut.</summary>
    public string? Shaped { get; set; }

    /// <summary>Whether the agent is planning the features of the dialog's project.</summary>
    public bool PlansFeatures => IsRunning(PlanKey);

    /// <summary>Whether the project of the dialog, or its features, are being made.</summary>
    public bool MakesFeatures { get; set; }

    /// <summary>Whether a project's features are being planned or made, for a message; null when they aren't.</summary>
    public string? Shaping(string project)
        => Shaped != project ? null
            : MakesFeatures ? "The project's features are being made. Wait a moment for it to finish."
            : PlansFeatures ? "The agent is planning this project's features. Wait for it to finish, or cancel it."
            : null;

    // ---------- how it went ----------

    /// <summary>Whether a task's agent was stopped last, or ended with a problem.</summary>
    public bool IsTroubled(string task) => _troubled.Contains(task);

    public void Went(string task, bool well)
    {
        if (well) _troubled.Remove(task);
        else _troubled.Add(task);
    }
}

/// <summary>Something the app does with some tasks: they count as busy with it until it is over (disposed), or over for one of them.</summary>
public sealed class Doing : IDisposable
{
    private readonly HashSet<string> _among;
    private readonly string[] _tasks;
    private readonly TaskCompletionSource? _finished;
    private bool _over;

    internal Doing(HashSet<string> among, string[] tasks, TaskCompletionSource? finished = null)
    {
        (_among, _tasks, _finished) = (among, tasks, finished);
        among.UnionWith(tasks);
    }

    public void OverFor(string task) => _among.Remove(task);

    public void Dispose()
    {
        if (_over) return;
        _over = true;
        _among.ExceptWith(_tasks);
        _finished?.TrySetResult();
    }
}
