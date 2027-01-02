using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Changes;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Features;

/// <summary>Makes, renames and deletes features.</summary>
[Part]
public sealed class FeatureEdits(AppData data, Notices notices, Solutions solutions, Tree tree, TaskBook book, CommandLog log, Workers workers, FeatureMap map,
    ReadingCopies copies, Navigation go, Removing removing) : INames
{
    // ---------- names typed in the tree ----------

    char INames.Kind => 'n';

    bool INames.Begins(InlineEdit edit)
    {
        if (edit is { IsNew: true, Parent: { } parent }) data.U.Folded.Remove(parent);
        return true;
    }

    /// <summary>Feature names follow ChangeGraph's rule.</summary>
    string? INames.Problem(string? name) => Tree.FeatureNameProblem(name);

    void INames.Name(InlineEdit edit, string name)
    {
        log.Add("cmd", (edit.IsNew ? "/feature new " : "/feature rename ") + name);
        if (edit.IsNew) NewFeature(edit.Parent, name);
        else RenameFeature(edit.Id, name);
    }


    /// <summary>Creates a feature: under main it branches off the project's original code (r0), else off its parent.</summary>
    public void NewFeature(string? parentNode, string name)
    {
        if (tree.Node(parentNode) is not { } parent || solutions.Sol(parent.Project) is not { } s) { data.Refresh(); return; }
        if (!Ways.Of(solutions.Proj(parent.Project)).HasFeatures) { notices.Fail(Ways.NoFeatures); return; }
        var path = parent.IsTrunk ? name : parent.Feature + "/" + name;
        try
        {
            s.NewFeature(path);
        }
        catch (CgException ex)
        {
            notices.Fail(ex.Message);
            return;
        }
        tree.ForgetTree();
        go.SelectNode(Tree.NodeId(parent.Project, path));
    }

    /// <summary>Renames a feature in ChangeGraph; the tasks in it and under it follow.</summary>
    public void RenameFeature(string? nodeId, string name)
    {
        if (tree.Node(nodeId) is not { Parent: not null } n || solutions.Sol(n.Project) is not { } s) { data.Refresh(); return; }
        var from = n.Feature;
        if (name == n.Name) { data.Refresh(); return; }
        string to;
        try
        {
            to = s.RenameFeature(from, name);
        }
        catch (CgException ex)
        {
            notices.Fail(ex.Message);
            return;
        }
        // Everything that names the feature or a feature under it follows.
        string Map(string id)
        {
            var old = Tree.NodeId(n.Project, from);
            return id == old ? Tree.NodeId(n.Project, to) : id.StartsWith(old + "/", StringComparison.Ordinal) ? Tree.NodeId(n.Project, to) + id[old.Length..] : id;
        }
        foreach (var t in data.D.Tasks) t.Node = Map(t.Node);
        if (solutions.Proj(n.Project) is { } owner) map.Repath(owner, from, to);
        data.U.Folded = data.U.Folded.Select(Map).ToList();
        data.U.Checked = data.U.Checked.Select(Map).ToList();
        if (data.U.Node is not null) data.U.Node = Map(data.U.Node);
        data.Commit();
    }

    /// <summary>
    /// Deletes a feature and its sub-features from ChangeGraph, with their tasks here. ChangeGraph keeps the changes, and
    /// refuses when that would leave recorded work in no release and no other feature.
    /// </summary>
    /// <param name="what">The feature; by default the one picked in the tree.</param>
    public void AskDeleteNode(FeatureNode? what = null)
    {
        if ((what ?? tree.Node(data.U.Node)) is not { Parent: not null } n || solutions.Sol(n.Project) is not { } s) return;
        var ids = tree.Subtree(n.Id);
        if (workers.AtWork(n.Project, t => ids.Contains(t.Node)) is { } busy) { notices.Fail(busy); return; }
        var nt = data.D.Tasks.Count(t => ids.Contains(t.Node));
        var edited = data.D.Tasks.Count(t => ids.Contains(t.Node) && book.HasEdits(t));
        var subs = ids.Count > 1 ? $", its {Plural(ids.Count - 1, "sub-feature")}" : "";
        // Recordings only these features have (in no release and no other feature): ChangeGraph deletes them only when
        // told to, so the confirmation names them.
        var lost = Safely(() => s.OnlyIn(n.Feature), []);
        var pushed = solutions.Proj(n.Project)?.Remote is not null && ids.Any(id => s.IsPushed(tree.Node(id)!.Feature));
        var text = $"/{n.Feature}{subs} and {Plural(nt, "task")} will be deleted. "
                   + (lost.Count == 0
                       ? "Its recorded changes stay, in the releases or other features that have them."
                       : $"{Plural(lost.Count, "recording")} in it {(lost.Count == 1 ? "is" : "are")} in no release and no other feature "
                         + $"({string.Join("; ", lost.Take(5))}{(lost.Count > 5 ? "; …" : "")}), so {(lost.Count == 1 ? "it goes" : "they go")} with it. "
                         + "ChangeGraph keeps the data: 'cg op undo' at the command line brings the feature back.")
                   + (edited > 0 ? $" {Plural(edited, "task has", "tasks have")} edits not recorded yet, which are thrown away." : "")
                   + (pushed ? " Its branch on GitHub stays there." : "");
        notices.Ask("Delete feature", text, () =>
        {
            if (workers.AtWork(n.Project, t => ids.Contains(t.Node)) is { } now) { notices.Fail(now); return; }
            try
            {
                s.DeleteFeature(n.Feature, force: lost.Count > 0);
            }
            catch (CgException ex)
            {
                notices.Fail(ex.Message);
                return;
            }
            removing.RemoveTasks(data.D.Tasks.Where(t => ids.Contains(t.Node)).Select(t => t.Id).ToList());
            foreach (var id in ids) ReadingCopies.DropCopy(copies.CopyFolder(n.Project, id[(id.IndexOf(':') + 1)..]));
            if (solutions.Proj(n.Project) is { } owner) map.Repath(owner, n.Feature, null);
            tree.ForgetTree();
            go.SelectNode(n.Parent);
        });
    }

    /// <summary>Has the project's features start from main as it is now.</summary>
    public async Task StartFromMain(string projectId)
    {
        if (solutions.Proj(projectId) is not { } p || solutions.Sol(projectId) is not { } s || notices.Busy is not null) return;
        if ((workers.InUse(projectId) ?? workers.AtWork(projectId)) is { } use) { notices.Fail(use); return; }
        notices.Busy = "Taking the newest code as the start…";
        data.Commit();
        string name;
        try { name = await Task.Run(s.StartFromTrunk); }
        catch (Exception ex) when (IsTrouble(ex)) { notices.Busy = null; notices.Fail(ex.Message); return; }
        notices.Busy = null;
        tree.ForgetTree();
        map.ForgetOwners(p);
        notices.Problem = new Problem($"Features start from /{s.Trunk} as it is now: that is {name}.", Good: true);
        data.Commit();
        if (p.Files.Count > 0) await map.FindLinks(p, s);
    }
}
