using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Base;

/// <summary>A file the Changes blade shows for a feature with no task picked.</summary>
/// <param name="Feature">The feature it belongs to: the picked one or one under it; main for a file no feature has.</param>
/// <param name="Act">What the feature's own work did to it: A, M or D; null when it is as in the original code.</param>
public sealed record OwnedFile(string Path, string Feature, string? Act);

/// <summary>How the solution is laid out over its features: which files of the original code belong to which, which features' code uses which, the order the features are shown in, and where they start from.</summary>
[Part]
public sealed class FeatureMap(AppData data, Notices notices, Solutions solutions, Tree tree, Hooks hooks)
{
    // ---------- what uses what (see Solution.UsesOf) ----------

    /// <summary>
    /// Outside the picked feature's subtree: the features it uses (<c>Uses</c>) and those that use it (<c>UsedBy</c>),
    /// as node ids.
    /// </summary>
    public (HashSet<string> Uses, HashSet<string> UsedBy) LinksOf(string nodeId)
    {
        if (tree.Node(nodeId) is not { } n || solutions.Proj(n.Project) is not { } p || solutions.Sol(n.Project) is not { } s) return ([], []);
        var inside = tree.Subtree(nodeId).Select(id => tree.Node(id)!.Feature).ToHashSet(StringComparer.Ordinal);
        var uses = new HashSet<string>();
        var by = new HashSet<string>();
        foreach (var (f, from) in AllLinks(p, s))
        {
            if (inside.Contains(f) && !inside.Contains(from)) uses.Add(Tree.NodeId(n.Project, from));
            if (inside.Contains(from) && !inside.Contains(f)) by.Add(Tree.NodeId(n.Project, f));
        }
        return (uses, by);
    }

    /// <summary>Whether any feature uses another.</summary>
    public bool HasDependencies(string? project) => solutions.Proj(project) is { } p && solutions.Sol(project) is { } s && AllLinks(p, s).Any();

    /// <summary>What a feature uses, itself and through the features it is in and those it uses, all the way down.</summary>
    public static List<string> AllUses(Solution s, string feature)
        => Brings(s, [feature]).Where(f => !feature.StartsWith(f + "/", StringComparison.Ordinal)).ToList();

    // ---------- whose files ----------

    private readonly Dictionary<string, (string Commit, Dictionary<string, string> Owners)> _owners = new(StringComparer.Ordinal);

    /// <summary>The feature each file of the original code belongs to; those that belong to none aren't in it.</summary>
    public IReadOnlyDictionary<string, string> OwnersOf(string projectId) => Safely(() => ReadOwners(projectId), []);

    private Dictionary<string, string> ReadOwners(string projectId)
    {
        if (solutions.Proj(projectId) is not { Files.Count: > 0 } p || solutions.Sol(projectId) is not { } s) return [];
        var commit = s.StartCommit();
        if (_owners.TryGetValue(projectId, out var known) && known.Commit == commit) return known.Owners;
        var owners = FileOwners.Of(s.StartFiles(), p.Files.Where(x => s.HasFeature(x.Key)).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => (x.Key, (IReadOnlyList<string>)x.Value)));
        foreach (var none in owners.Where(x => s.IsTrunk(x.Value)).Select(x => x.Key).ToList()) owners.Remove(none);
        _owners[projectId] = (commit, owners);
        return owners;
    }

    /// <summary>
    /// The files of a feature and those under it: the ones of the original code that belong to them, and the ones their own
    /// work touched. For main, the files that belong to no feature; all it has, where the project has no features.
    /// </summary>
    public List<OwnedFile> FilesUnder(FeatureNode n) => Safely(() => ReadFilesUnder(n), []);

    private List<OwnedFile> ReadFilesUnder(FeatureNode n)
    {
        if (solutions.Sol(n.Project) is not { } s) return [];
        if (n.IsTrunk && !Ways.Of(solutions.Proj(n.Project)).HasFeatures)
        {
            var own = s.OwnFiles(n.Feature);
            return s.FilesOf(n.Feature).Select(f => new OwnedFile(f, n.Feature, own.GetValueOrDefault(f))).ToList();
        }
        var owners = OwnersOf(n.Project);
        if (n.IsTrunk) return s.StartFiles().Where(f => !owners.ContainsKey(f)).Select(f => new OwnedFile(f, n.Feature, null)).ToList();
        var under = tree.Subtree(n.Id).Select(id => tree.Node(id)!.Feature).ToHashSet(StringComparer.Ordinal);
        var files = owners.Where(x => under.Contains(x.Value)).ToDictionary(x => x.Key, x => new OwnedFile(x.Key, x.Value, null), StringComparer.Ordinal);
        foreach (var f in under)
            foreach (var (path, act) in s.OwnFiles(f)) files[path] = new OwnedFile(path, files.GetValueOrDefault(path)?.Feature ?? f, act);
        return files.Values.OrderBy(x => x.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Gives a file, or a folder with everything in it, to a feature; to main, to none. What was said of single files in the
    /// folder goes, so that the whole of it follows. Nothing in the repository changes.
    /// </summary>
    public bool Assign(string projectId, string path, string feature)
    {
        if (solutions.Proj(projectId) is not { } p || solutions.Sol(projectId) is not { } s || !s.HasFeature(feature)) return false;
        if (FileOwners.Clean(path) is not { } clean) { notices.Fail("Name a file or a folder of the project."); return false; }
        var bare = clean.TrimEnd('/');
        var files = s.StartFiles();
        var folder = files.Exists(f => f.StartsWith(bare + "/", StringComparison.Ordinal));
        if (!folder && !files.Contains(bare)) { notices.Fail($"There is no {clean} in the original code. A file a feature made itself belongs to that feature."); return false; }
        foreach (var list in p.Files.Values) list.RemoveAll(x => x.TrimEnd('/') == bare || folder && x.StartsWith(bare + "/", StringComparison.Ordinal));
        if (!p.Files.TryGetValue(feature, out var has)) p.Files[feature] = has = [];
        has.Add(folder ? bare + "/" : bare);
        Tidy(p);
        data.Commit();
        _ = FindLinks(p, s);
        return true;
    }

    public void Tidy(Project p)
    {
        foreach (var empty in p.Files.Where(x => x.Value.Count == 0).Select(x => x.Key).ToList()) p.Files.Remove(empty);
        _owners.Remove(p.Id);
    }

    /// <summary>Everything kept here by a feature's path follows when that changes; with <paramref name="to"/> null, it goes.</summary>
    public void Repath(Project p, string from, string? to)
    {
        string? Map(string f) => f == from ? to : f.StartsWith(from + "/", StringComparison.Ordinal) ? to is null ? null : to + f[from.Length..] : f;
        Dictionary<string, T> Mapped<T>(Dictionary<string, T> was) => was.Where(x => Map(x.Key) is not null).ToDictionary(x => Map(x.Key)!, x => x.Value);
        p.Purposes = Mapped(p.Purposes);
        p.Roles = Mapped(p.Roles);
        p.Files = Mapped(p.Files);
        p.Links = Mapped(p.Links).ToDictionary(x => x.Key, x => x.Value.Select(Map).OfType<string>().ToList());
        p.Order = p.Order.Select(Map).OfType<string>().ToList();
        foreach (var x in hooks.Of<IFollowsProjects>()) x.Moved(p, Map);
        _owners.Remove(p.Id);
    }

    // ---------- which features' code uses which ----------

    /// <summary>The links being worked out from the code, if any are.</summary>
    public Task LinksRead { get; private set; } = Task.CompletedTask;

    /// <summary>The code each project's features start with, once it was read: that takes some seconds in a large project.</summary>
    private readonly Dictionary<string, (string Commit, ProjectCode Code)> _code = new(StringComparer.Ordinal);

    public Task FindLinks(Project p, Solution s) => LinksRead = ReadLinks(p, s);

    /// <summary>The code was read already: that isn't done again.</summary>
    public void KeepCode(Project p, Solution s, ProjectCode code) => _code[p.Id] = (s.StartCommit(), code);

    /// <summary>Which files belong to which features changed.</summary>
    public void ForgetOwners(Project p) => _owners.Remove(p.Id);

    /// <summary>
    /// Works out, in the background, which features' files use which others'. A link the agent gave for a feature with no
    /// code yet stays: only code can say otherwise.
    /// </summary>
    private async Task ReadLinks(Project p, Solution s)
    {
        try
        {
            var commit = s.StartCommit();
            if (!_code.TryGetValue(p.Id, out var known) || known.Commit != commit)
                _code[p.Id] = known = (commit, await Task.Run(() => Solution.ReadCode(p.Folder, commit)));
            var owners = OwnersOf(p.Id);
            var links = FileOwners.Links(owners, known.Code.Uses);
            var coded = owners.Values.ToHashSet(StringComparer.Ordinal);
            foreach (var (f, uses) in p.Links)
                foreach (var u in uses.Where(u => !(coded.Contains(f) && coded.Contains(u)) && s.HasFeature(u)))
                    (links.TryGetValue(f, out var had) ? had : links[f] = new(StringComparer.Ordinal)).Add(u);
            p.Links = links.Where(x => s.HasFeature(x.Key)).OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value.Order(StringComparer.Ordinal).ToList());
            data.Commit();
        }
        catch (Exception e) when (IsTrouble(e)) { /* the links are only shown: without them the rest works */ }
    }

    /// <summary>What each feature uses: by its own work (<see cref="Solution.UsesOf"/>), and by the original code that belongs to it.</summary>
    private static IEnumerable<(string Feature, string Uses)> AllLinks(Project p, Solution s)
        => s.UsesOf().SelectMany(x => x.Value.Select(u => (x.Key, u)))
            .Concat(p.Links.SelectMany(x => x.Value.Where(u => Usable(x.Key, u)).Select(u => (x.Key, u))));

    /// <summary>
    /// Puts a feature before or after another one under the same parent; or "up", "down", "first" or "last" among them.
    /// Only the order they are shown in changes.
    /// </summary>
    public bool MoveFeature(string nodeId, string where, string? besideId = null)
    {
        if (tree.Node(nodeId) is not { Parent: { } parent } n || solutions.Proj(n.Project) is not { } p) return false;
        var all = tree.Kids(parent).Select(k => k.Id).ToList();
        var at = all.IndexOf(n.Id);
        if (where is "before" or "after" && (besideId is null || besideId == n.Id || !all.Contains(besideId))) return false;
        all.RemoveAt(at);
        var to = where switch
        {
            "up" => at - 1,
            "down" => at + 1,
            "first" => 0,
            "last" => all.Count,
            "before" => all.IndexOf(besideId!),
            "after" => all.IndexOf(besideId!) + 1,
            _ => at,
        };
        if (to == at || to < 0 || to > all.Count) return false;
        all.Insert(to, n.Id);
        var order = all.Select(id => tree.Node(id)!.Feature).ToList();
        p.Order.RemoveAll(order.Contains);
        p.Order.AddRange(order);
        data.Commit();
        return true;
    }

    // ---------- where features start ----------

    /// <summary>What main has that the project's features don't start with, if anything.</summary>
    public TrunkAhead? AheadOf(string? projectId) => Ways.Of(solutions.Proj(projectId)).HasFeatures && solutions.Sol(projectId) is { } s ? Safely(() => s.Ahead, null) : null;

    /// <summary>What to say about main being newer than where features start.</summary>
    public static string AheadText(TrunkAhead a, string trunk)
        => $"/{trunk} is {Plural(a.Commits, "commit")} newer than {a.Start}, the code features start from. "
           + (a.CanMove
               ? "No feature has work yet, so they can start from it as it is now."
               : $"They stay at {a.Start}, since there is work on it already ({string.Join(", ", a.Working.Take(4).Select(f => "/" + f))}{(a.Working.Count > 4 ? $" and {a.Working.Count - 4} more" : "")}): what is newer on /{trunk} isn't in any feature.");

    /// <summary>What features bring along when they are pushed, published or released: their parents and what they use, all the way down.</summary>
    public static List<string> Brings(Solution s, IReadOnlyCollection<string> picked)
    {
        var uses = s.UsesOf();
        var seen = picked.ToHashSet(StringComparer.Ordinal);
        var queue = new Queue<string>(picked);
        while (queue.TryDequeue(out var f))
            foreach (var next in uses.GetValueOrDefault(f, []).Concat(s.Feature(f)?.Parent is { } parent ? [parent] : []))
                if (seen.Add(next)) queue.Enqueue(next);
        return seen.Except(picked).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Features that could go with some others and don't: all that they use, and the feature they are in, is among those.</summary>
    public static List<string> LeftOut(Solution s, IEnumerable<string> others)
    {
        var there = others.ToHashSet(StringComparer.Ordinal);
        return s.UsesOf().Where(x => !there.Contains(x.Key) && s.Feature(x.Key) is { Changes.Count: > 0 } f
                && x.Value.Concat(f.Parent is { } parent ? [parent] : []).ToList() is { Count: > 0 } on && on.TrueForAll(there.Contains))
            .Select(x => x.Key).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The same as a sentence; null when there are none.</summary>
    public static string? LeftOutText(List<string> features)
        => features.Count == 0 ? null
            : $"Left out, though all {(features.Count == 1 ? "it builds" : "they build")} on is in it: {string.Join(", ", features.Take(8).Select(f => "/" + f))}{(features.Count > 8 ? $" and {features.Count - 8} more" : "")}.";

    /// <summary>
    /// Whether work in <paramref name="feature"/> can use <paramref name="used"/>: not itself, and not one of its parents
    /// (it has their files already). A feature under it is fine: nothing is copied into either.
    /// </summary>
    public static bool Usable(string feature, string used)
        => used != feature && !feature.StartsWith(used + "/", StringComparison.Ordinal);
}
