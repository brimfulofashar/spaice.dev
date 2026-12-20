using ChangeGraph.Engine;
using ChangeGraph.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>
/// One project's solution folder and its ChangeGraph repository, as the blades need it. Calls into the repository are
/// serialised (a push can run in the background), and what the blades read is cached until <see cref="Touch"/>, because
/// ChangeGraph rebuilds a file from all its changes on every call.
/// </summary>
public sealed class Solution
{
    /// <summary>Held by whatever changes the repository, for as long as it takes (a publish waits on the network).</summary>
    private readonly object _gate = new();

    /// <summary>Guards only the cache, briefly, so reading never waits for a change in progress.</summary>
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, object> _cache = new(StringComparer.Ordinal);

    private Solution(Repository repo) => Repo = repo;

    public Repository Repo { get; }

    public string Folder => Repo.Store.Root;

    /// <summary>The name of the folder that holds a ChangeGraph repository.</summary>
    public const string RepositoryFolder = ".cg";

    public static bool IsRepository(string folder) => Directory.Exists(Path.Combine(folder, RepositoryFolder));

    public static Solution Open(string folder) => new(Repository.Open(folder));

    /// <summary>Starts a repository in the folder: its text files become release r0, and feature "main" is created on it.</summary>
    public static Solution Init(string folder) => new(Repository.Init(folder));

    /// <summary>Starts a repository in the folder from a git remote that holds ChangeGraph data.</summary>
    public static Solution Clone(string url, string folder) => new(Repository.Clone(url, folder));

    /// <summary>Forgets what was read: the folder or the repository changed.</summary>
    public void Touch()
    {
        lock (_cacheGate) _cache.Clear();
    }

    /// <summary>Runs <paramref name="action"/> on the repository, then forgets what was read.</summary>
    public T Change<T>(Func<Repository, T> action)
    {
        lock (_gate)
        {
            try { return action(Repo); }
            finally { lock (_cacheGate) _cache.Clear(); }
        }
    }

    public void Change(Action<Repository> action) => Change(r => { action(r); return 0; });

    /// <summary>
    /// A value read from the repository, kept until it changes. While a change is in progress (a publish can take a while)
    /// the screen doesn't wait for it: what was read before is still there, and anything else is read as the repository is
    /// now, without keeping it, since the change clears what was kept when it ends. ChangeGraph writes each file whole and
    /// in one move, so such a read sees a file before the change or after it.
    /// </summary>
    private T Cached<T>(string key, Func<T> read) where T : notnull
    {
        lock (_cacheGate)
            if (_cache.TryGetValue(key, out var hit)) return (T)hit;
        if (!Monitor.TryEnter(_gate)) return read();
        try
        {
            var value = read();
            lock (_cacheGate) _cache[key] = value;
            return value;
        }
        finally { Monitor.Exit(_gate); }
    }

    // ---------- features ----------

    /// <summary>Every feature, parents before their children.</summary>
    public List<Feature> Features()
        => Cached("features", () => Repo.Store.AllFeatures().OrderBy(f => f.Depth).ThenBy(f => f.Name, StringComparer.Ordinal).ToList());

    public bool HasFeature(string path) => Features().Any(f => f.Name == path);

    /// <summary>The feature the folder holds.</summary>
    public string Head => Cached("head", () => Repo.Store.HasHead ? Repo.Head : "");

    // ---------- the folder ----------

    /// <summary>Files whose content differs from the current feature's: the edits not recorded yet.</summary>
    public List<string> DirtyFiles() => Cached("dirty", () => Repo.DirtyFiles());

    public bool IsDirty => DirtyFiles().Count > 0;

    /// <summary>A file as it is in the folder, or null when it isn't there.</summary>
    public string? DiskText(string path)
    {
        var full = Path.Combine(Folder, path);
        return File.Exists(full) ? ChangeGraph.Text.BinaryText.FromBytes(File.ReadAllBytes(full)) : null;
    }

    /// <summary>What the unrecorded edits do to each file: A (new), M (edited) or D (deleted).</summary>
    public Dictionary<string, string> PendingActs()
        => Cached("pendingActs", () =>
        {
            var snap = Build(Repo.FullSet(Repo.Store.GetFeature(Head)));
            return DirtyFiles().ToDictionary(p => p, p => !snap.Files.ContainsKey(p) ? "A" : DiskText(p) is null ? "D" : "M");
        });

    // ---------- changes ----------

    public Change? ChangeById(string id) => AllChanges().TryGetValue(id, out var c) ? c : null;

    /// <summary>Every change in the repository, by id.</summary>
    public Dictionary<string, Change> AllChanges()
        => Cached("changes", () => Repo.Store.AllChanges().ToDictionary(c => c.Id, StringComparer.Ordinal));

    /// <summary>The changes of one recording, in the order they were made.</summary>
    public List<Change> Group(string group)
        => Cached("group:" + group, () => AllChanges().Values.Where(c => c.Group == group).OrderBy(c => c.Time).ToList());

    /// <summary>The file each unit is in, from the operations that created units and files.</summary>
    private Dictionary<string, string> UnitPaths()
        => Cached("unitPaths", () =>
        {
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in AllChanges().Values)
                foreach (var op in c.Ops)
                    if (op.Path is { } p && op.Kind is OpKind.FileAdd or OpKind.UnitAdd or OpKind.FileRemove)
                        paths[op.Unit] = p;
            return paths;
        });

    /// <summary>The files a change touches.</summary>
    public List<string> PathsOf(Change c)
    {
        var units = UnitPaths();
        return c.Ops.Select(o => o.Path ?? units.GetValueOrDefault(o.Unit)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>What a set of changes does to each file it touches: A (created), D (deleted) or M (edited).</summary>
    public Dictionary<string, string> ActsOf(IEnumerable<Change> changes)
    {
        var acts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in changes.OrderBy(c => c.Time))
            foreach (var path in PathsOf(c))
            {
                var act = c.Ops.Any(o => o.Kind == OpKind.FileAdd && o.Path == path) ? "A"
                    : c.Ops.Any(o => o.Kind == OpKind.FileRemove && o.Path == path) ? "D" : "M";
                // A file created and then edited is still new; one created and deleted again is left out.
                acts[path] = acts.TryGetValue(path, out var was) ? (was, act) switch
                {
                    ("A", "D") => "",
                    ("A", _) => "A",
                    ("D", "A") => "M",
                    _ => act,
                } : act;
            }
        foreach (var gone in acts.Where(a => a.Value == "").Select(a => a.Key).ToList()) acts.Remove(gone);
        return acts;
    }

    /// <summary>Every change that touched a file, oldest first.</summary>
    public List<Change> ChangesOfFile(string path)
        => Cached("file:" + path, () => AllChanges().Values.Where(c => PathsOf(c).Contains(path)).OrderBy(c => c.Time).ToList());

    // ---------- file versions ----------

    /// <summary>
    /// The changes a feature had when <paramref name="at"/> was made: its own and those it builds on, up to that change
    /// (or just before it). A change depends only on changes made before it, so the set is complete.
    /// </summary>
    public HashSet<string> SetAt(Change at, bool including)
    {
        var all = AllChanges();
        var feature = Features().Find(f => f.Name == at.Origin);
        IEnumerable<string> pool = feature is not null ? Repo.FullSet(feature) : all.Keys;
        var set = pool.Where(id => all.TryGetValue(id, out var c) && (c.Time < at.Time || including && c.Time == at.Time)).ToHashSet();
        if (including) set.Add(at.Id);
        return set;
    }

    /// <summary>Everything the feature has now.</summary>
    public HashSet<string> SetOf(string feature)
        => Features().Find(f => f.Name == feature) is { } f ? Repo.FullSet(f) : [];

    /// <summary>A file after a set of changes, or null when the set doesn't have it.</summary>
    public string? TextAt(IReadOnlyCollection<string> set, string path)
    {
        var snap = Build(set);
        return snap.Files.ContainsKey(path) ? snap.Render(path) : null;
    }

    /// <summary>The files a feature has now.</summary>
    public List<string> FilesOf(string feature)
        => Cached("files:" + feature, () => Build(SetOf(feature)).Files.Keys.Order(StringComparer.Ordinal).ToList());

    private Snapshot Build(IReadOnlyCollection<string> set)
    {
        var key = "snap:" + string.Join(',', set.Order(StringComparer.Ordinal));
        return Cached(key, () => Repo.Build(set));
    }

    // ---------- sharing ----------

    public bool HasRemote => Cached("remote", () => Repo.Remotes().Count > 0);

    /// <summary>Connects the repository to a git remote as "origin", replacing an earlier one.</summary>
    public void SetRemote(string? url)
        => Change(r =>
        {
            if (r.Remotes().Any(x => x.Name == "origin")) r.RemoteRemove("origin");
            if (!string.IsNullOrWhiteSpace(url)) r.RemoteAdd("origin", url.Trim());
        });

    /// <summary>ChangeGraph's own errors, for showing to the user.</summary>
    public static bool IsChangeGraphError(Exception e) => e is CgException;
}
