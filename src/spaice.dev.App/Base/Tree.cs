using spaice.dev.App.Model;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>The feature tree, from ChangeGraph.</summary>
[Part]
public sealed class Tree(AppData data, Solutions solutions)
{
    private Dictionary<string, FeatureNode>? _nodes;
    private int _nodesOf;

    // ---------- the feature tree, from ChangeGraph ----------

    /// <summary>What a node's id becomes when features have other paths (see <see cref="IFollowsProjects.Moved"/>); one that is no more keeps it.</summary>
    public static Func<string, string> Moves(Project p, Func<string, string?> path)
        => id => id.StartsWith(p.Id + ":", StringComparison.Ordinal) && path(id[(p.Id.Length + 1)..]) is { } now ? NodeId(p.Id, now) : id;

    public static string NodeId(string projectId, string feature) => projectId + ":" + feature;

    /// <summary>The features changed in the repository: they are read anew.</summary>
    public void ForgetTree() => _nodes = null;

    public Dictionary<string, FeatureNode> Nodes()
    {
        if (_nodes is not null && _nodesOf == data.Version) return _nodes;
        var nodes = new Dictionary<string, FeatureNode>(StringComparer.Ordinal);
        foreach (var p in data.D.Projects)
        {
            if (solutions.Sol(p.Id) is not { } s) continue;
            List<VersionControl.Model.Feature> features;
            try { features = s.Features(); }
            catch (Exception e) when (e is CgException or IOException) { solutions.Fails(p.Id, e.Message); continue; }
            foreach (var f in features)
                nodes[NodeId(p.Id, f.Name)] = new FeatureNode
                {
                    Id = NodeId(p.Id, f.Name),
                    Project = p.Id,
                    // Top-level features branch off main at the original code, so that's where they are shown.
                    Parent = s.IsTrunk(f.Name) ? null : NodeId(p.Id, f.Parent ?? s.Trunk),
                    Name = f.ShortName,
                    Feature = f.Name,
                    IsTrunk = s.IsTrunk(f.Name),
                };
        }
        _nodesOf = data.Version;
        return _nodes = nodes;
    }

    public FeatureNode? Node(string? id) => id is not null && Nodes().TryGetValue(id, out var n) ? n : null;

    public IEnumerable<FeatureNode> Kids(string id)
        => Arranged(Nodes().Values.Where(n => n.Parent == id));

    /// <summary>The project's top-level features: the roots of its tree.</summary>
    public List<FeatureNode> TopNodes(string? project)
        => Nodes().Values.Where(n => n.Project == project && n.Parent is null).OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The root of the project's tree: "main", which holds its releases.</summary>
    public FeatureNode? RootOf(string? project) => TopNodes(project).OrderByDescending(n => n.IsTrunk).FirstOrDefault();

    public List<string> Subtree(string id)
    {
        var output = new List<string> { id };
        for (var i = 0; i < output.Count; i++) output.AddRange(Kids(output[i]).Select(k => k.Id));
        return output;
    }

    /// <summary>The node and its ancestors, root first.</summary>
    public List<FeatureNode> Chain(string? id)
    {
        var output = new List<FeatureNode>();
        for (var n = Node(id); n is not null; n = Node(n.Parent)) output.Insert(0, n);
        return output;
    }

    /// <summary>Why a feature name can't be used, or null when it can: ChangeGraph's rule for feature names.</summary>
    public static string? FeatureNameProblem(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        if (name is "." or "..") return "A feature can't be called . or ..";
        if (name.FirstOrDefault(ch => !char.IsLetterOrDigit(ch) && ch is not ('-' or '_' or '.')) is var bad and not '\0')
            return bad == ' ' ? "No spaces: use letters, digits, - _ or ." : $"“{bad}” isn't allowed: use letters, digits, - _ or .";
        return null;
    }

    // ---------- the order of the features ----------

    /// <summary>Features under one parent, as the user arranged them, and then the others by name.</summary>
    private IEnumerable<FeatureNode> Arranged(IEnumerable<FeatureNode> siblings)
        => siblings.OrderBy(n => solutions.Proj(n.Project)?.Order.IndexOf(n.Feature) is { } i and >= 0 ? i : int.MaxValue)
            .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>What a feature is for, if it was planned with one; for main, what the project is.</summary>
    public string? PurposeOf(FeatureNode n) => solutions.Proj(n.Project)?.Purposes.GetValueOrDefault(n.Feature) is { Length: > 0 } p ? p : null;
}
