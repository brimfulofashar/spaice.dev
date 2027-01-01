using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>The command that stops what goes on: agents, the parts of a plan, checks, and commands.</summary>
[Part]
public sealed class StopCommand(AppData data, Activity activity, TaskBook book, CommandLog log, AllWork work, Hooks hooks) : ICommands, IEscapes
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(270, "stop", "[<number> | all]", "Stop this task's agent, or the command or check that's running; with a number, the work /jobs lists under it; all stops every agent in the project, and its checks", CmdStop, _ => [.. work.Work().Where(w => w.CanStop).Select(w => w.Number.ToString()), "all"]),
    ];

    /// <summary>Esc in the prompt stops what is going on there.</summary>
    public bool Esc(bool fromPrompt)
    {
        if (!fromPrompt || !(hooks.Of<IStops>().Any(x => x.IsShown) || book.Task(data.U.Task) is { } t && activity.IsRunning(t.Id))) return false;
        log.Echo("/stop");
        StopWork();
        return true;
    }

    /// <summary>Stops the "!" command that's running, else the agent working on the picked task (or the one at work in the project).</summary>
    public void StopWork()
    {
        _ = CmdStop("");
        data.Commit();
    }

    private Task CmdStop(string args)
    {
        if (args.Trim() is { Length: > 0 } a && a.All(char.IsAsciiDigit))
        {
            if (work.Numbered(a) is { } one && (work.StopWorkOn(one) ?? $"Nothing goes on for “{one.Title}” that can be stopped.") is { Length: > 0 } told) log.Out(told);
            return Done;
        }
        if (hooks.Of<IStops>().FirstOrDefault(x => x.IsShown) is { } shown) { shown.Stop(null); return Done; }
        var all = args.Trim().Equals("all", StringComparison.OrdinalIgnoreCase);
        // A task that waits for another feature, or for the parts of its plan, isn't at work itself: what it waits for is stopped, or not begun at all.
        if (!all && book.Task(data.U.Task) is { } waiting && (book.WaitsFor(waiting) is not null || work.PartsAtWork(waiting).Count > 0))
        {
            if (work.StopWorkOn(waiting) is { Length: > 0 } said) log.Out(said);
            return Done;
        }
        var keys = !all && book.Task(data.U.Task) is { } t && activity.IsRunning(t.Id) ? [t.Id]
            : activity.Running.Where(k => book.Task(k) is { } x && x.Project == data.U.Project).ToList();
        var also = (all || keys.Count == 0) && data.U.Project is { } here ? hooks.Of<IStops>().Select(x => x.Stop(here)).OfType<string>().ToList() : [];
        if (keys.Count == 0) { log.Out(also.Count > 0 ? string.Join(' ', also) : "Nothing is running."); return Done; }
        if (keys.Count > 1 && !all)
        {
            log.Err($"{Plural(keys.Count, "agent")} are at work here: /stop <number> stops one (/jobs lists them), /stop all stops them all.");
            return Done;
        }
        // A plan whose parts are stopped begins no others.
        foreach (var whole in keys.Select(k => book.Task(book.Task(k)?.PartOf)).OfType<WorkTask>().Where(x => all && activity.IsBuilding(x.Id))) work.Halt(whole);
        var what = keys.Count == 1 && activity.IsTesting(keys[0]) ? "the tests" : "the agent";
        foreach (var k in keys) activity.Stop(k);
        log.Out($"Stopping {(keys.Count == 1 ? what : Plural(keys.Count, "agent"))}. What {(keys.Count == 1 ? "it" : "they")} already changed stays in the task's folder.");
        return Done;
    }
}
