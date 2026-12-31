using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Shipping;

/// <summary>The commands that send work to GitHub.</summary>
[Part]
public sealed class ShippingCommands(AppData data, Notices notices, Solutions solutions, Tree tree, TaskBook book, Places places, CommandLog log, Picks picks,
    Publishing publishing, Releases releases, Teammates teammates, ChatSharing sharing, Finder finder, ReleaseFolders folders) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(400, "tick", "[feature]", "Tick a feature (and those under it) to publish or release", a => CmdTick(a, true), Features),
        new(410, "untick", "[feature | all]", "Untick a feature, or all of them", a => CmdTick(a, false), a => Features(a).Append("all")),
        new(420, "share", "", "Let the task's chat go to GitHub with the next push (asks first); without it, chats stay on this computer", CmdShare),
        new(425, "get", "", "Get what others have sent to GitHub: their features, releases and tasks", CmdGet),
        new(430, "push", "", "Push the task's feature, and those it builds on, to GitHub", CmdPush),
        new(440, "publish", "", "Publish the ticked features (or this one), each as its own branch", CmdPublish),
        new(450, "release", "<name> [on <release>] [to <folder | none> [with <path>, …]]", "Release the ticked features (or this one) as <name>, on the original code or on an earlier release. to puts it into a folder as well, and with puts there what the build made instead of the release's own files; both are kept for the next one", CmdRelease, a => a.IndexOf(' ') is > 0 and var end ? (solutions.Sol(data.U.Project)?.Releases() ?? []).Select(r => $"{a[..end]} on {r.Name}") : []),
    ];

    private IEnumerable<string> Features(string typed) => finder.CdOptions(typed).Where(o => !o.EndsWith(':'));

    /// <summary>/tick and /untick: the feature named (or the picked one), with every feature under it; /untick all clears them.</summary>
    private Task CmdTick(string args, bool tick)
    {
        if (data.U.Project is not { } pid) { log.Err("Pick a project first."); return Done; }
        var a = args.Trim();
        if (!tick && a.Equals("all", StringComparison.OrdinalIgnoreCase)) releases.ClearChecks();
        else
        {
            FeatureNode? n;
            if (a.Length == 0) n = places.Here;
            else n = finder.ResolveFeature(pid, places.Here, a, out var error) ?? log.NotThere(error);
            if (n is null) { if (a.Length == 0) log.Err("Pick a feature first, or name one: /tick /Banner"); return Done; }
            var all = tree.Subtree(n.Id).All(data.U.Checked.Contains);
            if (all == tick) { log.Out($"/{n.Feature} is {(tick ? "ticked" : "not ticked")} already."); return Done; }
            picks.ToggleCheck(n.Id);
        }
        var (picked, uses) = picks.Selection(pid);
        log.Out(picked.Count == 0 ? "Nothing is ticked." : "Ticked: " + string.Join(", ", picked.Select(f => "/" + f))
            + (uses.Count > 0 ? "\nThey build on (published and released with them): " + string.Join(", ", uses.Select(f => "/" + f)) : ""));
        return Done;
    }

    private async Task CmdPush(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (!publishing.CanPush(t))
        {
            log.Err(solutions.Proj(t.Project)?.Remote is null ? "Set the project's GitHub repository in its settings first."
                : t.Recordings.Count == 0 ? "Nothing is recorded yet: /done records the task first." : "Wait for the work in progress to finish.");
            return;
        }
        await publishing.PushTask(t.Id);
    }

    private Task CmdGet(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p) { log.Err("Pick a project first."); return Done; }
        if (!teammates.CanGet(p)) { log.Err(p.Remote is null ? "Set the project's GitHub repository in its settings first." : "Wait for the work in progress to finish."); return Done; }
        return teammates.Ask(p);
    }

    private Task CmdShare(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first: /share shares its chat."); return Done; }
        sharing.AskShareChat(t.Id);
        if (notices.Confirm is not null) log.SayAnswer();
        return Done;
    }

    private Task CmdPublish(string args)
    {
        if (!picks.TickIfNone()) return Done;
        publishing.AskPublish();
        if (notices.Confirm is not null) log.Out("Answer in the dialog: it lists what gets published.");
        return Done;
    }

    private async Task CmdRelease(string args)
    {
        (args, var to) = Cut(args, args.IndexOf(" to ", StringComparison.OrdinalIgnoreCase), " to ");
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (name, on, named) = (args.Trim(), (string?)null, false);
        if (name.Length == 0) { log.Err("Name the release: /release <name>, e.g. /release v1.2"); return; }
        if (words.Length is 2 or 3 && words[1].ToLowerInvariant() is "on" or "--on")
        {
            if (words.Length == 2) { log.Err($"Name the release to build on, e.g. /release {words[0]} on v1.1"); return; }
            if (releases.Find(words[2], out on) is { } not) { log.Err(not); return; }
            (name, named) = (words[0], true);
        }
        if (!picks.TickIfNone()) return;
        if (to is not null && solutions.Proj(data.U.Project) is { } p && !SetFolder(p, to)) return;
        if (named) releases.BeginRelease(on);
        else releases.BeginRelease();
        if (releases.RForm is null) { log.Err("Nothing to release."); return; }
        if (releases.ReleaseNameProblem(name) is { } problem) { releases.CancelRelease(); log.Err(problem); return; }
        await releases.Release(name);
    }

    private static (string Before, string? After) Cut(string text, int at, string by) => at < 0 ? (text, null) : (text[..at], text[(at + by.Length)..]);

    /// <summary>What follows "to": the folder that releases go to as well, and what goes there. Returns false when it can't be.</summary>
    private bool SetFolder(Project p, string to)
    {
        var (folder, with) = Cut(to, to.LastIndexOf(" with ", StringComparison.OrdinalIgnoreCase), " with ");
        var before = (p.ReleaseTo, p.Outputs);
        folder = Unquote(folder);
        (p.ReleaseTo, p.Outputs) = folder.Length == 0 || folder.Equals("none", StringComparison.OrdinalIgnoreCase) ? (null, []) : (folder, ReleaseFolders.Paths(with ?? ""));
        if (folders.Problem(p) is not { } problem) return true;
        (p.ReleaseTo, p.Outputs) = before;
        log.Err(problem);
        return false;
    }
}
