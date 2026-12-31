using AIWorkspace.App.Base;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Frame;

/// <summary>
/// Where something in the chat belongs: a task, else a feature, else a project; all null before any is picked. The chat
/// is always in a place, as a shell is in a folder.
/// </summary>
public readonly record struct Place(string? Project, string? Node, string? Task)
{
    /// <summary>The place after features were renamed.</summary>
    public Place Moved(Func<string, string> map) => Node is { } node ? this with { Node = map(node) } : this;
}

/// <summary>Where the user is, and which tasks and features belong to a place.</summary>
[Part]
public sealed class Places(AppData data, Tree tree, TaskBook book)
{
    /// <summary>Where the chat and its prompt are: in the picked task, else the picked feature, else the project's root.</summary>
    public Place Place => book.Task(data.U.Task) is { } t ? PlaceOf(t) : new(data.U.Project, data.U.Node ?? tree.RootOf(data.U.Project)?.Id, null);

    public static Place PlaceOf(WorkTask t) => new(t.Project, t.Node, t.Id);

    /// <summary>
    /// The feature the prompt is in: the open task's, which can be one below the feature picked in the tree, else that one.
    /// Commands that act on "this feature" mean it.
    /// </summary>
    public FeatureNode? Here => tree.Node(book.Task(data.U.Task)?.Node ?? data.U.Node);

    /// <summary>
    /// The tasks a place shows, with how far below it each one is: the open task with its sub-tasks, or the tasks of the
    /// feature and those under it. The parts of a task's plan, and what it asked for in other features, are under that task too.
    /// </summary>
    public Dictionary<string, (WorkTask Task, int Depth, bool IsPart)> Below(Place at)
    {
        var tasks = new Dictionary<string, (WorkTask Task, int Depth, bool IsPart)>(StringComparer.Ordinal);
        var kids = data.D.Tasks.Where(t => t.Parent is not null).ToLookup(t => t.Parent!, StringComparer.Ordinal);
        if (book.Task(at.Task) is { } own) Add(own, 0, false);
        else
        {
            var depths = Depths(at.Node);
            foreach (var t in data.D.Tasks)
                if (depths.TryGetValue(t.Node, out var depth) && !(book.Task(t.Parent) is { } parent && depths.ContainsKey(parent.Node))) Add(t, depth + 1, false);
        }
        // A part in the place's own feature is a task of that feature like any other.
        foreach (var part in data.D.Tasks.Where(t => (t.PartOf ?? t.AskedBy) is not null && t.Node != at.Node))
            if (tasks.TryGetValue((part.PartOf ?? part.AskedBy)!, out var whole)) Add(part, whole.Depth + 1, true);
        return tasks;

        void Add(WorkTask t, int depth, bool isPart)
        {
            if (tasks.TryGetValue(t.Id, out var was) && (was.IsPart || !isPart)) return;
            tasks[t.Id] = (t, was.Task is null ? depth : Math.Min(was.Depth, depth), isPart);
            foreach (var kid in kids[t.Id]) Add(kid, depth + 1, isPart);
        }
    }

    /// <summary>The feature and those below it, each with how far below it is.</summary>
    public Dictionary<string, int> Depths(string? node)
    {
        var depths = new Dictionary<string, int>(StringComparer.Ordinal);
        if (node is null) return depths;
        var kids = tree.Nodes().Values.ToLookup(n => n.Parent, n => n.Id);
        var next = new Queue<string>([node]);
        depths[node] = 0;
        while (next.TryDequeue(out var id))
            foreach (var kid in kids[id])
                if (depths.TryAdd(kid, depths[id] + 1)) next.Enqueue(kid);
        return depths;
    }
}
