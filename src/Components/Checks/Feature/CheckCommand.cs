using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;

namespace spaice.dev.Checks;

/// <summary>The command for a feature's check.</summary>
[Part]
public sealed class CheckCommand(AppData data, Solutions solutions, Places places, CommandLog log, FeatureChecks checks, CheckQueue queue) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(280, "check", "[show | fix | stop]", "Build and test this feature with everything recorded in it, with the project's commands for that; show says how it went last, fix has the agent make it pass", CmdCheck, _ => ["show", "fix", "stop"]),
    ];

    // ---------- the command ----------

    /// <summary>/check: checks this feature now, says how it went last, has it fixed, or stops it.</summary>
    private async Task CmdCheck(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p || places.Here is not { } n) { log.Err("Pick a feature first: /cd <feature>"); return; }
        if (n.IsTrunk && Ways.Of(p).HasFeatures) { log.Err($"/{n.Feature} holds the releases. Pick a feature to check: /cd <feature>"); return; }
        if (BuildsWith.Problem(p) is { } nothing) { log.Err(nothing); return; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                var run = checks.CheckSoon(p, n.Feature);
                data.Commit();   // the chat shows what it does
                var why = await run.Ended.Task;
                if (run.Cancel.IsCancellationRequested) log.Out("The check is stopped.");
                else if (why is not null) log.Err($"/{n.Feature} isn't checked: {why}");
                else if (checks.CheckOf(p, n.Feature) == CheckState.Failed) log.Err(Last());
                else log.Out(Last());
                return;
            case "show":
                log.Out(Last());
                return;
            case "fix":
                await checks.FixCheck(p.Id, n.Feature);
                return;
            case "stop":
                log.Out(queue.StopChecks(c => c.Project == p.Id && c.Feature == n.Feature).Count > 0 ? "Stopping the check." : $"/{n.Feature} isn't being checked.");
                return;
            default:
                log.Err("/check checks this feature now; /check show says how it went last, /check fix has the agent make it pass, /check stop stops it.");
                return;
        }

        string Last()
        {
            var state = checks.CheckOf(p, n.Feature);
            if (state == CheckState.None) return $"/{n.Feature} wasn't checked as it is now. /check checks it.";
            var text = checks.CheckText(p, n.Feature)!;
            return state != CheckState.Failed ? text
                : text + (CheckQueue.SaidLast(p.Checked[n.Feature], CheckQueue.CheckTold) is { Length: > 0 } said ? $"\n\n{said}\n" : "") + (p.Checked[n.Feature].Code is null ? "\n/project check not <command> takes it out." : checks.CanFix(p, n.Feature) ? "\n/check fix has the agent make it pass." : "");
        }
    }
}
