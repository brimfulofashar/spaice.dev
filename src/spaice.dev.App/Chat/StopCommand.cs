using spaice.dev.App.Base;
using spaice.dev.App.Checks;
using spaice.dev.App.Frame;
using spaice.dev.App.Tasks;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Chat;

/// <summary>The command that stops what goes on: agents, the parts of a plan, checks, and commands.</summary>
[Part]
public sealed class StopCommand(AppData data, Activity activity, TaskBook book, CommandLog log, Plans plans, FeatureChecks checks, AllWork work, AllowedCommands allowed) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(270, "stop", "[<number> | all]", "Stop this task's agent, or the command or check that's running; with a number, the work /jobs lists under it; all stops every agent in the project, and its checks", CmdStop, _ => [.. work.Work().Where(w => w.CanStop).Select(w => w.Number.ToString()), "all"]),
    ];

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
        if (allowed.StopCommand()) return Done;
        var all = args.Trim().Equals("all", StringComparison.OrdinalIgnoreCase);
        // A task that waits for another feature, or for the parts of its plan, isn't at work itself: what it waits for is stopped, or not begun at all.
        if (!all && book.Task(data.U.Task) is { } waiting && (book.WaitsFor(waiting) is not null || plans.CanStopPlan(waiting)))
        {
            if (work.StopWorkOn(waiting) is { Length: > 0 } said) log.Out(said);
            return Done;
        }
        var keys = !all && book.Task(data.U.Task) is { } t && activity.IsRunning(t.Id) ? [t.Id]
            : activity.Running.Where(k => book.Task(k) is { } x && x.Project == data.U.Project).ToList();
        var checking = (all || keys.Count == 0) && data.U.Project is { } here && checks.StopChecks(here);
        if (keys.Count == 0) { log.Out(checking ? "The check is stopped." : "Nothing is running."); return Done; }
        if (keys.Count > 1 && !all)
        {
            log.Err($"{Plural(keys.Count, "agent")} are at work here: /stop <number> stops one (/jobs lists them), /stop all stops them all.");
            return Done;
        }
        // A plan whose parts are stopped begins no others.
        foreach (var plan in keys.Select(k => book.Task(k)?.PartOf).OfType<string>().Where(x => all && activity.IsBuilding(x))) plans.Halt(plan);
        var what = keys.Count == 1 && activity.IsTesting(keys[0]) ? "the tests" : "the agent";
        foreach (var k in keys) activity.Stop(k);
        log.Out($"Stopping {(keys.Count == 1 ? what : Plural(keys.Count, "agent"))}. What {(keys.Count == 1 ? "it" : "they")} already changed stays in the task's folder.");
        return Done;
    }
}
