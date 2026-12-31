using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Checks;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Shipping;

/// <summary>The command that builds the ticked features together.</summary>
[Part]
public sealed class BuildCommand(AppData data, Solutions solutions, CommandLog log, Picks picks, Releases releases, Together together, TogetherFix fix, SolutionFolder folders) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(445, "build", "[on <release> | show | stop | open | fix | go | move <number> <feature> | cancel]", "Build the ticked features (or this one) together, as a release would have them, with the project's check commands or, without any, those of its allowed commands that build or test; nothing is released. on builds them on an earlier release, show says how it went last, stop stops it, open opens the folder it was built in; when it doesn't pass, fix has the agent find out which feature should change, and go, move or cancel answers it",
            CmdBuild, _ => ["show", "stop", "open", "fix", "go", "move", "cancel", .. (solutions.Sol(data.U.Project)?.Releases() ?? []).Select(r => "on " + r.Name)]),
    ];

    private async Task CmdBuild(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p) { log.Err("Pick a project first."); return; }
        var on = releases.Below(p);
        var (verb, rest) = Word(args);
        switch (verb)
        {
            case "":
                break;
            case "on" when rest.Length > 0:
                if (releases.Find(rest, out on) is { } not) { log.Err(not); return; }
                break;
            case "show":
                Say(null);
                return;
            case "stop":
                log.Out(fix.Stop(p) ? $"Stopping {TogetherFix.AgentOf(p).InText}." : together.Stop(p) ? "Stopping the build." : "Nothing is being built together.");
                return;
            case "open":
                if (!Directory.Exists(together.FolderOf(p))) log.Err("Nothing was built together yet: /build does it.");
                else folders.OpenFolder(together.FolderOf(p));
                return;
            case "fix":
                await Fix();
                return;
            case "go":
                if (fix.Go(p) is { } cant) log.Err(cant);
                else if (fix.NowText(p) is { } now) log.Out(now);
                return;
            case "move":
                var (number, to) = Word(rest);
                if (fix.Move(p, int.TryParse(number, out var n) ? n : 0, to) is { } wrong) log.Err(wrong);
                else log.Out(fix.FixText(p)!);
                return;
            case "cancel":
                log.Out(fix.Drop(p) ? "Dropped: nothing was changed." : "There is no fix to drop.");
                return;
            default:
                log.Err("/build builds the ticked features together; /build on <release> builds them on an earlier one, /build show says how it went last, /build stop stops it, /build open opens the folder, /build fix has the agent find a fix when it doesn't pass.");
                return;
        }

        if (!picks.TickIfNone()) return;
        if (fix.IsFinding(p)) { log.Err(fix.NowText(p) + " /build stop stops it."); return; }
        if (together.Problem(p) is { } problem) { log.Err(problem); return; }
        var run = together.Build(p, on);
        var why = await run.Ended.Task;
        if (run.Cancel.IsCancellationRequested) log.Out("The build is stopped.");
        else if (why is not null) log.Err($"{run.Name} can't be built together: {why}");
        else Say(run.Name);

        async Task Fix()
        {
            // One that waits for an answer is said again: looking takes the agent a while.
            if (fix.FixText(p) is null)
            {
                if (fix.Problem(p, on) is { } not) { log.Err(not); return; }
                log.Out($"{TogetherFix.AgentOf(p).Name} is asked which of the features should change. It only reads.");
                if (await fix.Find(p, on) is { } nothing) { log.Err(nothing); return; }
            }
            log.Out(fix.FixText(p)!);
        }

        void Say(string? built)
        {
            var state = together.StateOf(p, on);
            if (together.TextOf(p, on) is not { } text) log.Out(built is null ? "The ticked features weren't built together as they are now. /build does it." : $"{built} was built, but has changed since, or other features are ticked. /build builds what is ticked now.");
            else if (state != CheckState.Failed) log.Out(text + (state == CheckState.Passed ? "\n/build open opens the folder it was built in." : ""));
            else log.Err(text + (fix.Problem(p, on) is null ? $" /build fix has {TogetherFix.AgentOf(p).InText} find out where to fix it." : "") + (FeatureChecks.SaidLast(p.Together!, FeatureChecks.CheckTold) is { Length: > 0 } said ? $"\n\n{said}" : ""));
        }
    }
}
