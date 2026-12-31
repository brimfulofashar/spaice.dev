using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Trouble;

namespace AIWorkspace.App.Shipping;

/// <summary>How a feature's box in the tree is ticked.</summary>
public enum Tick { None, Part, Full }

/// <summary>The features that are ticked, to publish or release them, and those they bring along.</summary>
[Part]
public sealed class Picks(AppData data, Solutions solutions, Tree tree)
{
    /// <summary>
    /// Ticks a feature and every feature under it, or, when they are all ticked already, unticks them.
    /// </summary>
    public void ToggleCheck(string nodeId)
    {
        if (tree.Node(nodeId) is null) return;
        var sub = tree.Subtree(nodeId);
        if (sub.All(data.U.Checked.Contains)) data.U.Checked.RemoveAll(sub.Contains);
        else data.U.Checked.AddRange(sub.Where(id => !data.U.Checked.Contains(id)));
        data.Commit();
    }

    /// <summary>
    /// The project's ticked features, and the features they bring along: those they are in (a sub-feature builds on its
    /// parent) and those they use, all the way down.
    /// </summary>
    public (List<string> Checked, List<string> Uses) Selection(string? project)
        => Safely(() => ReadSelection(project), ([], []));

    private (List<string> Checked, List<string> Uses) ReadSelection(string? project)
    {
        if (solutions.Sol(project) is not { } s) return ([], []);
        // main holds the releases: ticking it ticks the features under it, and it isn't one of them.
        var picked = data.U.Checked.Select(tree.Node).OfType<FeatureNode>().Where(n => n.Project == project && !n.IsTrunk).Select(n => n.Feature)
            .Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        return picked.Count == 0 ? ([], []) : (picked, FeatureMap.Brings(s, picked));
    }

    /// <summary>
    /// A feature's tick: full when it and every feature under it is ticked; part when only some are, or when the
    /// ticked features use it.
    /// </summary>
    public Tick TickOf(string nodeId, ISet<string> usedNodes)
    {
        var sub = tree.Subtree(nodeId);
        var ticked = sub.Count(data.U.Checked.Contains);
        return ticked == sub.Count ? Tick.Full : ticked > 0 || usedNodes.Contains(nodeId) ? Tick.Part : Tick.None;
    }
}
