using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Features;

/// <summary>The commands that tick features.</summary>
[Part]
public sealed class TickCommands(AppData data, Tree tree, Places places, CommandLog log, Picks picks, Finder finder) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(400, "tick", "[feature]", "Tick a feature (and those under it) to publish or release", a => CmdTick(a, true), Features),
        new(410, "untick", "[feature | all]", "Untick a feature, or all of them", a => CmdTick(a, false), a => Features(a).Append("all")),
    ];

    private IEnumerable<string> Features(string typed) => finder.CdOptions(typed).Where(o => !o.EndsWith(':'));

    /// <summary>/tick and /untick: the feature named (or the picked one), with every feature under it; /untick all clears them.</summary>
    private Task CmdTick(string args, bool tick)
    {
        if (data.U.Project is not { } pid) { log.Err("Pick a project first."); return Done; }
        var a = args.Trim();
        if (!tick && a.Equals("all", StringComparison.OrdinalIgnoreCase)) picks.Clear();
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
}
