using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Checks;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Chat;

/// <summary>
/// What happens when the window is closed: nothing goes on without it. An agent is a program of its own, which would
/// otherwise work on unseen, with nobody to show or keep what it says.
/// </summary>
[Part]
public sealed class Leaving(AppData data, Activity activity, TaskBook book, Workers workers, FeatureChecks checks, AllowedCommands allowed)
{
    /// <summary>How long the window waits for agents to end, in milliseconds.</summary>
    private const int Longest = 5_000;

    private bool _waited;

    /// <summary>Whether the window has to wait before it closes: for an agent to end, or for a recording, which a task wouldn't know of otherwise.</summary>
    public bool HasToWait => !IsSaved || activity.Running.Count > 0 && !_waited;

    /// <summary>Whether nothing is being recorded.</summary>
    public bool IsSaved => activity.Saving.IsCompleted;

    /// <summary>Stops checks, commands and agents at once, with all they started.</summary>
    public void Stop()
    {
        checks.StopChecks();
        allowed.StopCommand();
        foreach (var key in activity.Running.ToList()) activity.Stop(key);
    }

    /// <summary>Done when what was stopped has ended, each task says so, and what was being recorded is.</summary>
    public async Task Wait()
    {
        var stopped = activity.Running.Where(k => !activity.IsTesting(k)).Select(book.Task).OfType<Model.WorkTask>().ToList();
        for (var until = Environment.TickCount64 + Longest; activity.Running.Count > 0 && Environment.TickCount64 < until; await Task.Delay(20))
            Stop();   // what waited for one of them may begin only now
        _waited = true;
        foreach (var t in stopped.Where(t => !activity.IsRunning(t.Id)))
            t.Say("note", $"spaice was closed, which stopped {workers.AgentOf(t).InText}. Send a prompt to go on.");
        if (stopped.Count > 0) data.Commit();
        await activity.Saving;
    }
}
