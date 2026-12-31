using spaice.dev.App.Base;
using spaice.dev.App.Checks;
using spaice.dev.App.Model;
using spaice.dev.App.Tasks;
using static spaice.dev.App.Base.Words;
using CheckRun = spaice.dev.App.Checks.FeatureChecks.CheckRun;

namespace spaice.dev.App.Shipping;

/// <summary>
/// Features that work alone can still break each other. So the ticked ones can be built together before they are released:
/// just what the release would have, in a folder of its own, where the project's check commands run. It makes no release
/// and changes nothing in the project, and one that fails is told but doesn't stop a release.
/// </summary>
[Part]
public sealed class Together(AppData data, Notices notices, Solutions solutions, Picks picks, FeatureChecks checks, Tidier tidier)
{
    /// <summary>Where a project's ticked features are built.</summary>
    public string FolderOf(Project p) => checks.TogetherFolder(p.Id);

    /// <summary>What the ticked features are now, on a release or the original code: how a build went counts only for this. Null when none is ticked.</summary>
    private string? OfTicked(Project p, string? on)
        => solutions.Sol(p.Id) is { } s && picks.Selection(p.Id) is { Checked: { Count: > 0 } ticked, Uses: var uses } ? Of(s, [.. ticked, .. uses], on) : null;

    private static string Of(Solution s, IEnumerable<string> features, string? on)
        => string.Join('\n', features.Order(StringComparer.Ordinal).Select(f => $"/{f} {s.Feature(f)?.Tip}").Prepend(on ?? s.StartName));

    /// <summary>What it is built with. What the release's folder gets of it counts too: a build made without knowing may have left older files there.</summary>
    private static string With(Project p) => string.Join('\n', FeatureChecks.CheckCommands(p).Append("makes " + string.Join(", ", p.Outputs)));

    /// <summary>How the ticked features stand, as a release on <paramref name="on"/> would have them. While any are being built, that is what is told.</summary>
    public CheckState StateOf(Project p, string? on)
        => checks.TogetherIn(p.Id) is var (_, after) ? after is null ? CheckState.Running : CheckState.Waiting
            : p.Checks.Count == 0 || p.Together is not { } last || last.With != With(p) || last.Of != OfTicked(p, on) ? CheckState.None
            : last.Failed is null ? CheckState.Passed : CheckState.Failed;

    /// <summary>The same in a line; null when they weren't built as they are now.</summary>
    public string? TextOf(Project p, string? on)
        => StateOf(p, on) switch
        {
            CheckState.Running when checks.TogetherIn(p.Id) is var (run, _) => $"Building {run.Name}" + (run.Command is { } now ? $": {now}…" : "…"),
            CheckState.Waiting when checks.TogetherIn(p.Id) is var (run, after) => $"{run.Name} waits for the check of {after?.Name}.",
            CheckState.Passed => $"Built together: {string.Join(", ", p.Checks)} {(p.Checks.Count == 1 ? "passes" : "pass")} ({When(p.Together!.Time)}).",
            CheckState.Failed => $"{FeatureChecks.HowItFailed(p.Together!)} with these features together ({When(p.Together!.Time)}).",
            _ => null,
        };

    /// <summary>Why the ticked features can't be built now, or null.</summary>
    public string? Problem(Project p)
        => p.Checks.Count == 0 ? "There is nothing to build with yet: name the commands in the project's settings, under “Check a feature”, or type /project check <command>, e.g. /project check dotnet build"
            : notices.Busy is not null ? "Wait for the work in progress to finish."
            : checks.TogetherIn(p.Id) is var (run, _) ? $"{run.Name} is being built already. /build stop stops it."
            : null;

    /// <summary>Builds the ticked features, and those they bring along, when the turn comes. Ask <see cref="Problem"/> first.</summary>
    public CheckRun Build(Project p, string? on)
    {
        var (ticked, uses) = picks.Selection(p.Id);
        return Build(p, ticked, uses, on);
    }

    /// <summary>The same for features that were ticked before.</summary>
    public CheckRun Build(Project p, List<string> ticked, List<string> uses, string? on)
    {
        List<string> features = [.. ticked, .. uses];
        var run = checks.Queue(new CheckRun
        {
            Project = p.Id, Name = Listed(features.Select(f => "/" + f).ToList()) + (on is null ? "" : $" on {on}"),
            Work = (run, project, s) => Build(run, project, s, ticked, features, on),
        });
        data.Commit();
        return run;
    }

    private async Task<string?> Build(CheckRun run, Project p, Solution s, List<string> ticked, List<string> features, string? on)
    {
        // The folder won't be what was built before from here on.
        p.Together = null;
        var folder = FolderOf(p);
        var result = new TogetherCheck { Id = NewId("b-"), Of = Of(s, features, on), Ticked = ticked, Features = features, On = on };
        var (commands, with) = (FeatureChecks.CheckCommands(p), With(p));
        await tidier.Tidying;
        if (run.Cancel.IsCancellationRequested) return null;
        var (commit, clashes) = await Task.Run(() =>
        {
            var put = s.PutTogether(folder, features, on, p.Outputs);
            if (put.Clashes.Count == 0) TaskFolder.Copy(p.Folder, folder, p.Copies);
            return put;
        });
        if (clashes.Count > 0) return $"two features changed the same thing. {string.Join("; ", clashes.Take(5))}. Change it in one of them, or untick one.";
        if (!await checks.Try(run, folder, commands, result)) return null;
        (result.Commit, result.With) = (commit, with);
        p.Together = result;
        return null;
    }

    /// <summary>Stops building a project's features together; returns whether they were.</summary>
    public bool Stop(Project p) => checks.StopChecks(c => c.Project == p.Id && c.Feature is null).Count > 0;
}
