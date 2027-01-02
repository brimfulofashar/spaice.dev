using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Agents;

/// <summary>Asks agents, shows what they say and do as it comes, and has them take turns when more would work than may at once.</summary>
[Part]
public sealed class AgentTurns(AppData data, TaskBook book)
{
    /// <summary>What runs an agent's prompts.</summary>
    public Func<AgentInfo, IAgent> Runner { get; set; } = a => a.Create();

    /// <summary>Asks an agent something in a project, with the model and effort chosen for it there, or in the feature it works in. It is told each time how the project is worked on.</summary>
    public Task<AgentResult> Ask(AgentInfo agent, Project p, AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel, string? feature = null)
    {
        var setup = Roles.SetupOf(p, feature, agent);
        return Runner(agent).RunAsync(request with { Model = setup.Model, Effort = setup.Effort, Home = data.DataFolder, Rules = Ways.Of(p).Rules }, onEvent, cancel);
    }

    /// <summary>What an agent says and does while it works on a task: shown in its chat as it comes.</summary>
    /// <param name="step">How something it does is told.</param>
    /// <param name="after">What else follows from it.</param>
    /// <param name="said">What is shown of something it says; nothing when that is empty.</param>
    public Action<AgentEvent> Shows(WorkTask task, AgentInfo agent, Func<string, string>? step = null, Action<AgentEvent>? after = null, Func<string, string>? said = null)
    {
        var ui = SynchronizationContext.Current;
        return e => Post(ui, () =>
        {
            switch (e.Kind)
            {
                case "session": task.KeepSession(agent.Id, e.Text); break;
                case "text": if ((said?.Invoke(e.Text) ?? e.Text) is { Length: > 0 } text) task.Say("step", text); break;
                case "tool": task.Say("tool", step?.Invoke(e.Text) ?? e.Text); break;
                case "commands": SetAgentCommands(e.Text); break;
                case "model": task.Model = e.Text; break;
                case "note": task.Say("note", e.Text); break;
            }
            after?.Invoke(e);
            data.CommitSoon();
        });
    }

    // ---------- taking turns ----------

    /// <summary>The most agents that may be asked to work at once.</summary>
    public const int MostAtOnce = 20;

    private readonly HashSet<string> _atWork = new(StringComparer.Ordinal);
    private readonly List<(string Task, TaskCompletionSource<bool> Go)> _turns = [];

    /// <summary>Whether a task's prompt waits until another agent has finished.</summary>
    public bool IsWaiting(string taskId) => _turns.Exists(x => x.Task == taskId);

    /// <summary>Waits until the task's agent may work: at once, unless as many as may are at work. False when it is stopped before.</summary>
    public async Task<bool> Turn(WorkTask t, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return false;
        if (_atWork.Contains(t.Id)) return true;
        if (_atWork.Count < Math.Max(1, data.U.AtOnce) && _turns.Count == 0) { _atWork.Add(t.Id); return true; }
        var go = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _turns.Add((t.Id, go));
        data.Commit();
        using var stop = cancel.Register(() => go.TrySetResult(false));
        var goes = await go.Task;
        _turns.RemoveAll(x => x.Go == go);
        return goes;
    }

    /// <summary>The task's agent has finished: the next in line may start.</summary>
    public void EndTurn(WorkTask t)
    {
        _atWork.Remove(t.Id);
        NextTurns();
    }

    public void NextTurns()
    {
        while (_atWork.Count < Math.Max(1, data.U.AtOnce) && _turns.Count > 0)
        {
            var (task, go) = _turns[0];
            _turns.RemoveAt(0);
            if (go.TrySetResult(true)) _atWork.Add(task);
        }
    }

    /// <summary>Keeps the agent's slash commands, from its first event ("/name" or "name", one per line).</summary>
    public void SetAgentCommands(string lines)
    {
        var names = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.TrimStart('/')).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.SequenceEqual(data.U.AgentCommands)) return;
        data.U.AgentCommands = names;
    }

    /// <summary>Whose turn has to end before a task's comes.</summary>
    public string TurnText(WorkTask t)
    {
        var before = _turns.FindIndex(x => x.Task == t.Id);
        var busy = _atWork.Select(book.Task).OfType<WorkTask>().Select(x => $"“{OneLine(x.Title, 40)}”").ToList();
        var ends = busy.Count is 0 or > 3 ? "an agent" : busy.Count == 1 ? busy[0] : $"{string.Join(", ", busy.SkipLast(1))} or {busy[^1]}";
        return (before > 0 ? $"{Plural(before, "task")} before it" : $"next, when {ends} ends") + $"; {Plural(data.U.AtOnce, "agent")} may work at once";
    }
}
