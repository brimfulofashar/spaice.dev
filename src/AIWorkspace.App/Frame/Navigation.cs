using AIWorkspace.App.Base;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Frame;

/// <summary>An inline name being typed: a renamed project, a new or renamed feature, or a new or renamed task.</summary>
public sealed record InlineEdit(char Kind, bool IsNew, string? Id = null, string? Parent = null);

/// <summary>What is picked: the project, the feature, the task, the file and its version.</summary>
[Part]
public sealed class Navigation(AppData data, Tree tree, TaskBook book, Blades blades, Hooks hooks)
{
    public InlineEdit? Edit { get; set; }

    // ---------- selection ----------

    public void SelectProject(string? id)
    {
        data.U.Project = id;
        data.U.Node = id is null ? null : tree.RootOf(id)?.Id;
        data.U.Task = data.U.File = data.U.Version = data.U.Compare = null;
        Arrive();
        AfterSelect(id is null ? null : Blade.Features);
    }

    public void SelectNode(string? id)
    {
        data.U.Node = id;
        // A feature picked from elsewhere (a breadcrumb, "Open task") is shown: its parents are opened.
        foreach (var n in tree.Chain(id).SkipLast(1)) data.U.Folded.Remove(n.Id);
        data.U.Task = data.U.File = data.U.Version = data.U.Compare = null;
        Arrive();
        AfterSelect(id is null ? null : Blade.Tasks);
    }

    /// <summary>Picks a task, and with it the first file it changed (see <see cref="IFollowsUser"/>).</summary>
    public void SelectTask(string? id)
    {
        data.U.Task = id;
        if (book.Task(id) is { } picked)
            foreach (var t in book.TaskChain(picked).SkipLast(1)) data.U.TaskFolded.Remove(t.Id);
        data.U.File = data.U.Version = data.U.Compare = null;
        Arrive();
        AfterSelect(id is null ? null : Blade.Changes);
    }

    public void SelectFile(string? path)
    {
        data.U.File = path;
        data.U.Version = data.U.Compare = null;
        AfterSelect(path is null ? null : Blade.Changes);
    }

    public void SelectVersion(string? id)
    {
        data.U.Version = id;
        data.U.Compare = null;
        AfterSelect(id is null ? null : Blade.Changes);
    }

    public void SetCompare(string? id)
    {
        data.U.Compare = id;
        data.Commit();
    }

    private void Arrive()
    {
        foreach (var x in hooks.Of<IFollowsUser>()) x.Arrived();
    }

    private void AfterSelect(Blade? reveal)
    {
        Edit = null;
        data.Commit();
        if (reveal is { } b) blades.Show(b);
    }

    /// <summary>Jumps to the task that made a recording, keeping its file picked.</summary>
    public void OpenVersion(string group)
    {
        if (book.TaskOfGroup(group) is not { } t) return;
        var nodes = tree.Chain(t.Node).Select(n => n.Id).ToHashSet();
        data.U.Folded.RemoveAll(nodes.Contains);
        var tasks = book.TaskChain(t).Select(x => x.Id).ToHashSet();
        data.U.TaskFolded.RemoveAll(tasks.Contains);
        var file = data.U.File;
        data.U.Node = t.Node;
        data.U.Task = t.Id;
        data.U.File = file;
        data.U.Version = group;
        data.U.Compare = null;
        Arrive();
        AfterSelect(Blade.Changes);
    }

    // ---------- folding and view toggles ----------

    /// <summary>Opens or closes a feature's node in the tree.</summary>
    public void SetFold(string nodeId, bool open)
    {
        if (open ? data.U.Folded.Remove(nodeId) : AddOnce(data.U.Folded, nodeId)) data.Commit();
    }

    /// <summary>Opens or closes a task's node in the tree.</summary>
    public void SetTaskFold(string taskId, bool open)
    {
        if (open ? data.U.TaskFolded.Remove(taskId) : AddOnce(data.U.TaskFolded, taskId)) data.Commit();
    }

    private static bool AddOnce(List<string> list, string id)
    {
        if (list.Contains(id)) return false;
        list.Add(id);
        return true;
    }

    public void CancelEdit()
    {
        if (Edit is null) return;
        Edit = null;
        data.Refresh();
    }


    /// <summary>Starts a new task: the next chat message starts it.</summary>
    public void ClearTask() => SelectTask(null);

    /// <summary>Goes to a task wherever it is, straight: what ended on the way there stays news.</summary>
    public void GoTo(WorkTask t)
    {
        // A feature picked above the task's stays picked, as when the task is picked in its list.
        if (t.Project != data.U.Project || tree.Node(data.U.Node) is not { } n || !tree.Subtree(n.Id).Contains(t.Node))
        {
            data.U.Project = t.Project;
            data.U.Node = t.Node;
            foreach (var above in tree.Chain(t.Node).SkipLast(1)) data.U.Folded.Remove(above.Id);
        }
        SelectTask(t.Id);
    }
}
