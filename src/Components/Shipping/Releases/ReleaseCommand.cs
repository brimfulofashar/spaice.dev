using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Features;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Shipping;

/// <summary>The command that releases the ticked features.</summary>
[Part]
public sealed class ReleaseCommand(AppData data, Solutions solutions, CommandLog log, Picks picks, Releases releases, Hooks hooks, Notices notices) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(450, "release", "<name> [on <release>] [to <folder | none> [with <path>, …]]", "Release the ticked features (or this one) as <name>, on the original code or on an earlier release. to puts it into a folder as well, and with puts there what the build made instead of the release's own files; both are kept for the next one", CmdRelease, a => a.IndexOf(' ') is > 0 and var end ? (solutions.Sol(data.U.Project)?.Releases() ?? []).Select(r => $"{a[..end]} on {r.Name}") : []),
    ];

    private async Task CmdRelease(string args)
    {
        var (at, to) = (args.IndexOf(" to ", StringComparison.OrdinalIgnoreCase), (string?)null);
        if (at >= 0) (args, to) = (args[..at], args[(at + " to ".Length)..]);
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (name, on, named) = (args.Trim(), (string?)null, false);
        if (name.Length == 0) { log.Err("Name the release: /release <name>, e.g. /release v1.2"); return; }
        if (words.Length is 2 or 3 && words[1].ToLowerInvariant() is "on" or "--on")
        {
            if (words.Length == 2) { log.Err($"Name the release to build on, e.g. /release {words[0]} on v1.1"); return; }
            if (picks.Find(words[2], out on) is { } not) { log.Err(not); return; }
            (name, named) = (words[0], true);
        }
        if (!picks.TickIfNone()) return;
        if (to is not null && solutions.Proj(data.U.Project) is { } p && (hooks.Of<IAlsoReleases>().FirstOrDefault() is { } also ? also.Take(p, to) : "Releases go nowhere else here: leave out what follows “to”.") is { } cant) { log.Err(cant); return; }
        if (named) releases.BeginRelease(on);
        else releases.BeginRelease();
        if (releases.RForm is null) { log.Err("Nothing to release."); return; }
        if (releases.ReleaseNameProblem(name) is { } problem) { releases.CancelRelease(); log.Err(problem); return; }
        await releases.Release(name);
        if (notices.Confirm is not null) log.SayAnswer();
    }

}
