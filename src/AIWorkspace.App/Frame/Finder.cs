using AIWorkspace.App.Base;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Frame;

/// <summary>Finds the feature a path leads to, as a shell finds a folder.</summary>
[Part]
public sealed class Finder(AppData data, Tree tree, TaskBook book, Places places)
{
    /// <summary>The tasks /ls listed last: /task 2 is the second.</summary>
    public List<string> ListedTasks { get; set; } = [];

    /// <summary>Where /cd can go from here: sub-features (relative), every feature (from "/"), "..", and the projects.</summary>
    public IEnumerable<string> CdOptions(string arg)
    {
        var pid = data.U.Project;
        if (arg.StartsWith('/'))
            return tree.Nodes().Values.Where(n => n.Project == pid).Select(n => "/" + n.Feature + "/").Order(StringComparer.OrdinalIgnoreCase);
        var here = places.Here ?? tree.RootOf(pid);
        var slash = arg.LastIndexOf('/');
        var from = here;
        if (slash >= 0 && here is not null && LeaveTasks(arg[..slash]).Way is { Length: > 0 } way)
            from = ResolveFeature(pid!, here, way, out _);
        var prefix = slash >= 0 ? arg[..(slash + 1)] : "";
        var kids = from is null ? [] : tree.Kids(from.Id).Select(k => prefix + k.Name + "/");
        return kids.Concat(slash < 0 ? data.D.Projects.Select(p => p.Name + ":").Append("..") : []);
    }

    /// <summary>
    /// An open task is the last step of the path, so each ".." a path starts with first leaves a task: for the task it is
    /// under, or for its feature (null). Returns that and the rest of the path.
    /// </summary>
    public (WorkTask? Task, string Way) LeaveTasks(string path)
    {
        var task = book.Task(data.U.Task);
        while (task is not null && (path == ".." || path.StartsWith("../", StringComparison.Ordinal)))
        {
            path = path.Length > 3 ? path[3..] : "";
            task = book.Task(task.Parent);
        }
        return (task, path);
    }

    /// <summary>
    /// The feature a path leads to: "/Banner" (or "/main/Banner", as the tree shows it) from the root, "Banner" or
    /// "../Footer" from <paramref name="from"/>, nothing (or "/") for the root. Names are matched ignoring case.
    /// </summary>
    public FeatureNode? ResolveFeature(string project, FeatureNode? from, string path, out string error)
    {
        error = "";
        var root = tree.RootOf(project);
        if (root is null) { error = "The project has no features yet."; return null; }
        path = path.Trim();
        if (path is "" or "/" or "~") return root;
        // The whole path first: a branch made elsewhere can be called "fix/login" without there being a "fix".
        if ((path.StartsWith('/') || from is null || from == root)
            && tree.Nodes().Values.FirstOrDefault(n => n.Project == project && string.Equals(n.Feature, path.Trim('/'), StringComparison.OrdinalIgnoreCase)) is { } whole) return whole;
        FeatureNode? at = path.StartsWith('/') ? null : from ?? root;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                at = tree.Node((at ?? root).Parent) ?? at ?? root;
                continue;
            }
            var kids = at is null ? tree.TopNodes(project) : tree.Kids(at.Id).ToList();
            var next = kids.FirstOrDefault(k => string.Equals(k.Name, part, StringComparison.OrdinalIgnoreCase));
            // "/Banner" means the root's Banner when there's no top-level feature of that name.
            if (next is null && at is null) next = tree.Kids(root.Id).FirstOrDefault(k => string.Equals(k.Name, part, StringComparison.OrdinalIgnoreCase));
            if (next is null)
            {
                var place = at ?? root;
                var here = tree.Kids(place.Id).Select(k => k.Name).ToList();
                error = $"There's no feature “{part}” in /{place.Feature}." + (here.Count > 0 ? " Here: " + string.Join(", ", here) : " It has no sub-features.");
                return null;
            }
            at = next;
        }
        return at ?? root;
    }
}
