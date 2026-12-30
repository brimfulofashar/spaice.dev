using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>A file the Changes blade shows for a feature with no task picked.</summary>
/// <param name="Feature">The feature it belongs to: the picked one or one under it; main for a file no feature has.</param>
/// <param name="Act">What the feature's own work did to it: A, M or D; null when it is as in the original code.</param>
public sealed record OwnedFile(string Path, string Feature, string? Act);

/// <summary>
/// How the solution is laid out over its features: which files of the original code belong to which, which features' code
/// uses which, the order the features are shown in, and where they start from.
/// </summary>
public sealed partial class WorkspaceStore
{
    // ---------- whose files ----------

    private readonly Dictionary<string, (string Commit, Dictionary<string, string> Owners)> _owners = new(StringComparer.Ordinal);

    /// <summary>The feature each file of the original code belongs to; those that belong to none aren't in it.</summary>
    public IReadOnlyDictionary<string, string> OwnersOf(string projectId) => Safely(() => ReadOwners(projectId), []);

    private Dictionary<string, string> ReadOwners(string projectId)
    {
        if (Proj(projectId) is not { Files.Count: > 0 } p || Sol(projectId) is not { } s) return [];
        var commit = s.StartCommit();
        if (_owners.TryGetValue(projectId, out var known) && known.Commit == commit) return known.Owners;
        var owners = FileOwners.Of(s.StartFiles(), p.Files.Where(x => s.HasFeature(x.Key)).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => (x.Key, (IReadOnlyList<string>)x.Value)));
        foreach (var none in owners.Where(x => s.IsTrunk(x.Value)).Select(x => x.Key).ToList()) owners.Remove(none);
        _owners[projectId] = (commit, owners);
        return owners;
    }

    /// <summary>
    /// The files of a feature and those under it: the ones of the original code that belong to them, and the ones their own
    /// work touched. For main, the files that belong to no feature.
    /// </summary>
    public List<OwnedFile> FilesUnder(FeatureNode n) => Safely(() => ReadFilesUnder(n), []);

    private List<OwnedFile> ReadFilesUnder(FeatureNode n)
    {
        if (Sol(n.Project) is not { } s) return [];
        var owners = OwnersOf(n.Project);
        if (n.IsTrunk) return s.StartFiles().Where(f => !owners.ContainsKey(f)).Select(f => new OwnedFile(f, n.Feature, null)).ToList();
        var under = Subtree(n.Id).Select(id => Node(id)!.Feature).ToHashSet(StringComparer.Ordinal);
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
        if (Proj(projectId) is not { } p || Sol(projectId) is not { } s || !s.HasFeature(feature)) return false;
        if (FileOwners.Clean(path) is not { } clean) { Fail("Name a file or a folder of the project."); return false; }
        var bare = clean.TrimEnd('/');
        var files = s.StartFiles();
        var folder = files.Exists(f => f.StartsWith(bare + "/", StringComparison.Ordinal));
        if (!folder && !files.Contains(bare)) { Fail($"There is no {clean} in the original code. A file a feature made itself belongs to that feature."); return false; }
        foreach (var list in p.Files.Values) list.RemoveAll(x => x.TrimEnd('/') == bare || folder && x.StartsWith(bare + "/", StringComparison.Ordinal));
        if (!p.Files.TryGetValue(feature, out var has)) p.Files[feature] = has = [];
        has.Add(folder ? bare + "/" : bare);
        Tidy(p);
        Commit();
        LinksRead = ReadLinks(p, s);
        return true;
    }

    private void Tidy(Project p)
    {
        foreach (var empty in p.Files.Where(x => x.Value.Count == 0).Select(x => x.Key).ToList()) p.Files.Remove(empty);
        _owners.Remove(p.Id);
    }

    /// <summary>Everything kept here by a feature's path follows when that changes; with <paramref name="to"/> null, it goes.</summary>
    private void Repath(Project p, string from, string? to)
    {
        string? Map(string f) => f == from ? to : f.StartsWith(from + "/", StringComparison.Ordinal) ? to is null ? null : to + f[from.Length..] : f;
        Dictionary<string, T> Mapped<T>(Dictionary<string, T> was) => was.Where(x => Map(x.Key) is not null).ToDictionary(x => Map(x.Key)!, x => x.Value);
        p.Purposes = Mapped(p.Purposes);
        p.Roles = Mapped(p.Roles);
        p.Files = Mapped(p.Files);
        p.Links = Mapped(p.Links).ToDictionary(x => x.Key, x => x.Value.Select(Map).OfType<string>().ToList());
        p.Order = p.Order.Select(Map).OfType<string>().ToList();
        MoveChecks(p, Map);
        _owners.Remove(p.Id);
    }

    // ---------- which features' code uses which ----------

    /// <summary>The links being worked out from the code, if any are.</summary>
    public Task LinksRead { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>The code each project's features start with, once it was read: that takes some seconds in a large project.</summary>
    private readonly Dictionary<string, (string Commit, ProjectCode Code)> _code = new(StringComparer.Ordinal);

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
                _code[p.Id] = known = (commit, await System.Threading.Tasks.Task.Run(() => Solution.ReadCode(p.Folder, commit)));
            var owners = OwnersOf(p.Id);
            var links = FileOwners.Links(owners, known.Code.Uses);
            var coded = owners.Values.ToHashSet(StringComparer.Ordinal);
            foreach (var (f, uses) in p.Links)
                foreach (var u in uses.Where(u => !(coded.Contains(f) && coded.Contains(u)) && s.HasFeature(u)))
                    (links.TryGetValue(f, out var had) ? had : links[f] = new(StringComparer.Ordinal)).Add(u);
            p.Links = links.Where(x => s.HasFeature(x.Key)).OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value.Order(StringComparer.Ordinal).ToList());
            Commit();
        }
        catch (Exception e) when (IsTrouble(e)) { /* the links are only shown: without them the rest works */ }
    }

    /// <summary>What each feature uses: by its own work (<see cref="Solution.UsesOf"/>), and by the original code that belongs to it.</summary>
    private static IEnumerable<(string Feature, string Uses)> AllLinks(Project p, Solution s)
        => s.UsesOf().SelectMany(x => x.Value.Select(u => (x.Key, u)))
            .Concat(p.Links.SelectMany(x => x.Value.Where(u => Usable(x.Key, u)).Select(u => (x.Key, u))));

    // ---------- the order of the features ----------

    /// <summary>Features under one parent, as the user arranged them, and then the others by name.</summary>
    private IEnumerable<FeatureNode> Arranged(IEnumerable<FeatureNode> siblings)
        => siblings.OrderBy(n => Proj(n.Project)?.Order.IndexOf(n.Feature) is { } i and >= 0 ? i : int.MaxValue)
            .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>
    /// Puts a feature before or after another one under the same parent; or "up", "down", "first" or "last" among them.
    /// Only the order they are shown in changes.
    /// </summary>
    public bool MoveFeature(string nodeId, string where, string? besideId = null)
    {
        if (Node(nodeId) is not { Parent: { } parent } n || Proj(n.Project) is not { } p) return false;
        var all = Kids(parent).Select(k => k.Id).ToList();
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
        var order = all.Select(id => Node(id)!.Feature).ToList();
        p.Order.RemoveAll(order.Contains);
        p.Order.AddRange(order);
        Commit();
        return true;
    }

    // ---------- where features start ----------

    /// <summary>What main has that the project's features don't start with, if anything.</summary>
    public TrunkAhead? AheadOf(string? projectId) => Sol(projectId) is { } s ? Safely(() => s.Ahead, null) : null;

    /// <summary>What to say about main being newer than where features start.</summary>
    public static string AheadText(TrunkAhead a, string trunk)
        => $"/{trunk} is {Plural(a.Commits, "commit")} newer than {a.Start}, the code features start from. "
           + (a.CanMove
               ? "No feature has work yet, so they can start from it as it is now."
               : $"They stay at {a.Start}, since there is work on it already ({string.Join(", ", a.Working.Take(4).Select(f => "/" + f))}{(a.Working.Count > 4 ? $" and {a.Working.Count - 4} more" : "")}): what is newer on /{trunk} isn't in any feature.");

    /// <summary>Has the project's features start from main as it is now.</summary>
    public async Task StartFromMain(string projectId)
    {
        if (Proj(projectId) is not { } p || Sol(projectId) is not { } s || Busy is not null) return;
        if ((InUse(projectId) ?? AtWork(projectId)) is { } use) { Fail(use); return; }
        Busy = "Taking the newest code as the start…";
        Commit();
        string name;
        try { name = await System.Threading.Tasks.Task.Run(s.StartFromTrunk); }
        catch (Exception ex) when (IsTrouble(ex)) { Busy = null; Fail(ex.Message); return; }
        Busy = null;
        _nodes = null;
        _owners.Remove(p.Id);
        Problem = new Problem($"Features start from /{s.Trunk} as it is now: that is {name}.", Good: true);
        Commit();
        if (p.Files.Count > 0) await (LinksRead = ReadLinks(p, s));
    }
}
