using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>
/// One project's solution folder and its ChangeGraph repository, as the blades need it. ChangeGraph keeps its data in the
/// folder's git repository (.git/cg): each feature is a branch holding only its own work, and each release a tagged commit.
/// <para>
/// spaice keeps one rule on top of that: the trunk (<see cref="Trunk"/>, "main") holds releases and nothing else. Every
/// top-level feature starts at the project's original code (<see cref="Original"/>, r0) and every sub-feature at its
/// parent, whatever has been released since.
/// </para>
/// Calls into the repository are serialised (a push can run in the background), and what the blades read is cached until
/// <see cref="Touch"/>, because ChangeGraph puts a file together from its changes on every call.
/// </summary>
public sealed partial class Solution : IWorkFolder
{
    /// <summary>Held by whatever changes the repository, for as long as it takes (a publish waits on the network).</summary>
    private readonly object _gate = new();

    /// <summary>Guards only the cache, briefly, so reading never waits for a change in progress.</summary>
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, object> _cache = new(StringComparer.Ordinal);

    /// <summary>Goes up whenever what was read is forgotten: a read that began before that isn't kept.</summary>
    private long _forgotten;

    /// <summary>What the blades read from while a change is in progress: ChangeGraph's own caches aren't made for two at once.</summary>
    private readonly object _readerGate = new();
    private Repository? _reader;

    /// <summary>What was read that way, kept until the change ends or <see cref="Touch"/>.</summary>
    private readonly Dictionary<string, object> _readerCache = new(StringComparer.Ordinal);

    private readonly Repository _repo;

    private Solution(Repository repo)
    {
        _repo = repo;
        Folder = repo.Store.Root;
        Trunk = TrunkOf(repo.Git) ?? "main";
    }

    public string Folder { get; }

    /// <summary>The branch that holds the releases: "main", or "master" in a repository that has that one.</summary>
    public string Trunk { get; }

    public bool IsTrunk(string feature) => feature == Trunk;

    private static string? TrunkOf(GitRepo git)
    {
        var branches = git.Branches();
        return branches.ContainsKey("main") ? "main" : branches.ContainsKey("master") ? "master" : null;
    }

    // ---------- opening, starting, cloning ----------

    /// <summary>The folder an earlier ChangeGraph kept its data in. spaice doesn't read it, and leaves it alone.</summary>
    public const string EarlierFolder = ".cg";

    public static bool HasEarlierData(string folder) => Directory.Exists(Path.Combine(folder, EarlierFolder));

    /// <summary>Whether ChangeGraph has been started in the folder's own git repository.</summary>
    public static bool IsRepository(string folder) => OwnGit(folder) is { } git && Directory.Exists(git.DataDir);

    /// <summary>Whether it was started where the folder was cloned from, so opening it here goes on from there.</summary>
    public static bool IsStartedElsewhere(string folder)
        => OwnGit(folder) is { } git && !Directory.Exists(git.DataDir) && Repository.IsStarted(git);

    /// <summary>The git repository whose top folder this is, or null.</summary>
    private static GitRepo? OwnGit(string folder)
        => Path.Exists(Path.Combine(folder, ".git")) && GitRepo.Find(folder) is { WorkDir: { } top } git && SameFolder(top, folder) ? git : null;

    private static bool SameFolder(string a, string b)
        => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>The git repository a folder (which may not be there yet) is somewhere inside of, without being its top; or null.</summary>
    public static string? InsideOf(string folder)
    {
        var at = Path.GetFullPath(folder);
        while (!Directory.Exists(at) && Path.GetDirectoryName(at) is { } up) at = up;
        return GitRepo.Find(at) is { WorkDir: { } top } && !SameFolder(top, folder) ? top : null;
    }

    public static Solution Open(string folder) => new(Repository.Open(folder));

    /// <summary>
    /// Starts ChangeGraph in the folder, whose files become release r0: in a git repository of its own, made if there is
    /// none, from where main is now. Where somebody has started it already (a clone), it goes on from there.
    /// </summary>
    public static Solution Init(string folder)
    {
        if (InsideOf(folder) is { } outer) throw new CgException($"{folder} is inside the git repository {outer}. Open that folder instead.");
        var git = OwnGit(folder);
        LeaveOutEarlierData(folder, git);
        var started = git is not null && Repository.IsStarted(git);
        // Only the trunk's own commit is the original code: a branch that has gone further is a feature on it.
        var from = started || git is null ? null : TrunkOf(git) ?? git.HeadCommit;
        var repo = Repository.Init(folder, from: from);
        if (TrunkOf(repo.Git) is null)
        {
            repo.Git.Move([("main", null, repo.Store.AllReleases().First(x => x.On is null).Commit)], "spaice: a branch for the releases");
            repo.Together("git", () => 0);
        }
        return new(repo);
    }

    /// <summary>Keeps an earlier ChangeGraph's data out of the new repository: it would be recorded as if it were code.</summary>
    private static void LeaveOutEarlierData(string folder, GitRepo? git)
    {
        if (!HasEarlierData(folder)) return;
        // In a git repository that is there already, the folder's own .gitignore isn't edited: this list is just for here.
        var file = git is null ? Path.Combine(folder, ".gitignore") : Path.Combine(git.Dir, "info", "exclude");
        var had = File.Exists(file) ? File.ReadAllText(file) : null;
        if (had is not null && had.Split('\n').Any(l => l.Trim() is ".cg" or ".cg/" or "/.cg" or "/.cg/")) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // ChangeGraph writes a first .gitignore only where there is none, so its lines go along.
        if (had is null && git is null) had = "bin/\nobj/\nnode_modules/\n.vs/\n.idea/\n";
        File.WriteAllText(file, had + (had is { Length: > 0 } && !had.EndsWith('\n') ? "\n" : "") + EarlierFolder + "/\n");
    }

    // ---------- changing it ----------

    /// <summary>Forgets what was read: the folder or the repository changed. Takes in what was done with git meanwhile.</summary>
    public void Touch()
    {
        if (Monitor.TryEnter(_gate))
            try { _repo.Together("git", () => 0); }
            catch (Exception e) when (e is CgException or IOException) { /* what reads it next says so */ }
            finally { Monitor.Exit(_gate); }
        Forget();
    }

    private void Forget()
    {
        lock (_cacheGate)
        {
            _forgotten++;
            _cache.Clear();
        }
        lock (_readerGate)
        {
            _reader = null;
            _readerCache.Clear();
        }
    }

    /// <summary>Runs <paramref name="action"/> on the repository, then forgets what was read.</summary>
    public T Change<T>(Func<Repository, T> action)
    {
        lock (_gate)
        {
            try { return action(_repo); }
            finally { Forget(); }
        }
    }

    public void Change(Action<Repository> action) => Change(r => { action(r); return 0; });

    /// <summary>
    /// A value read from the repository, kept until it changes. While a change is in progress (a publish can take a while)
    /// the screen doesn't wait for it: what was read before is still there, and anything else is read as the repository is
    /// now, through one of its own. That is kept apart, and forgotten when the change ends: one value is often put together
    /// from others (a file's changes from every change there is), and reading those again each time takes minutes in a
    /// large project. ChangeGraph writes each file whole and in one move, so such a read sees a file before the change or
    /// after it.
    /// </summary>
    private T Cached<T>(string key, Func<Repository, T> read) where T : notnull
    {
        long began;
        lock (_cacheGate)
        {
            if (_cache.TryGetValue(key, out var hit)) return (T)hit;
            began = _forgotten;
        }
        if (!Monitor.TryEnter(_gate))
            lock (_readerGate)
            {
                if (_readerCache.TryGetValue(key, out var had)) return (T)had;
                var now = read(_reader ??= Repository.Open(Folder, asItIs: true));
                _readerCache[key] = now;
                return now;
            }
        try
        {
            var value = read(_repo);
            lock (_cacheGate)
                if (began == _forgotten) _cache[key] = value;
            return value;
        }
        finally { Monitor.Exit(_gate); }
    }

    // ---------- features ----------

    /// <summary>Every feature, parents before their children, the trunk among them.</summary>
    public List<Feature> Features()
        => Cached("features", r => r.Store.AllFeatures().OrderBy(f => f.Depth).ThenBy(f => f.Name, StringComparer.Ordinal).ToList());

    /// <summary>The features work goes in: all but the trunk.</summary>
    public List<Feature> WorkFeatures() => Features().Where(f => !IsTrunk(f.Name)).ToList();

    public Feature? Feature(string path) => Features().Find(f => f.Name == path);

    public bool HasFeature(string path) => Feature(path) is not null;

    /// <summary>The feature the folder holds.</summary>
    public string Head => Cached("head", r => r.Store.HasHead ? r.Head : "");

    /// <summary>Makes a feature: a top-level one on the original code, a sub-feature on its parent ("Pages/Home" on "Pages").</summary>
    public void NewFeature(string path)
        => Change(r =>
        {
            // On Windows and macOS two branches can't differ only in case, and the names of the trunk and of ChangeGraph's own branch are taken.
            if (r.Store.AllFeatures().FirstOrDefault(f => string.Equals(f.Name, path, StringComparison.OrdinalIgnoreCase)) is { } same)
                throw new CgException($"There is a feature /{same.Name} already.");
            if (string.Equals(path, Repository.LatestBranch, StringComparison.OrdinalIgnoreCase))
                throw new CgException($"A feature can't be called {path}: ChangeGraph keeps a branch of that name for the newest release.");
            var parent = Parents(path).FirstOrDefault(r.Store.HasFeature);
            if (parent == Trunk) throw new CgException($"/{Trunk} only holds releases, so features go beside it, not in it.");
            if (parent is not null) MakeLocal(r, parent);
            var made = r.FeatureNew("/" + path, parent is null ? Start(r).Name : null);
            // One of this name may have been deleted here before: what others do in it counts again.
            if (r.Git.RemoteNames().Contains(Origin)) r.Git.LeaveOut(Origin, made.Branch, false);
        });

    /// <summary>"A/B/C" → "A/B", "A".</summary>
    private static IEnumerable<string> Parents(string path)
    {
        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            yield return path[..slash];
    }

    /// <summary>Renames a feature; returns its new path.</summary>
    public string RenameFeature(string path, string name)
        => Change(r =>
        {
            MakeLocal(r, path);
            var was = Within(r, path).ToList();
            var result = r.FeatureRename("/" + path, name);
            ForgetPushed(r, was);
            if (r.Git.RemoteNames().Contains(Origin)) foreach (var branch in Within(r, result.To).ToList()) r.Git.LeaveOut(Origin, branch, false);
            return result.To;
        });

    /// <summary>Deletes a feature and those under it. The folder goes to the trunk first if it holds one of them.</summary>
    public void DeleteFeature(string path, bool force)
        => Change(r =>
        {
            MakeLocal(r, path);
            if (r.AffectsHead(path)) r.Switch("/" + Trunk);
            var was = Within(r, path).ToList();
            r.FeatureDelete("/" + path, recursive: true, force: force);
            ForgetPushed(r, was);
        });

    private static IEnumerable<string> Within(Repository r, string path)
        => r.Store.AllFeatures().Where(f => f.Name == path || f.Name.StartsWith(path + "/", StringComparison.Ordinal)).Select(f => f.Branch).ToList();

    /// <summary>
    /// Forgets where branches of these names were on GitHub, and doesn't get them again: with the feature gone or renamed
    /// here, ChangeGraph would show the old one again from there. Nothing changes on GitHub.
    /// </summary>
    private static void ForgetPushed(Repository r, IEnumerable<string> branches)
    {
        if (!r.Git.RemoteNames().Contains(Origin)) return;
        foreach (var branch in branches.ToList()) r.Git.LeaveOut(Origin, branch, true);
        var there = r.Git.RemoteBranches();
        var gone = branches.Select(b => Origin + "/" + b).Where(there.ContainsKey).Select(b => ("refs/remotes/" + b, (string?)there[b], (string?)null)).ToList();
        if (gone.Count == 0) return;
        r.Git.Move(gone, "spaice: renamed or deleted here");
        r.Together("git", () => 0);
    }

    /// <summary>Gives a feature that is only known from GitHub (and those above and under it) a branch here.</summary>
    private static void MakeLocal(Repository r, string path)
    {
        var there = r.Store.AllFeatures().Where(f => f is { Remote: true, Tip: not null }
            && (f.Name == path || f.Name.StartsWith(path + "/", StringComparison.Ordinal) || path.StartsWith(f.Name + "/", StringComparison.Ordinal))).ToList();
        if (there.Count == 0) return;
        r.Git.Move(there.Select(f => (f.Branch[(f.Branch.IndexOf('/') + 1)..], (string?)null, f.Tip)), "spaice: from GitHub");
        r.Together("git", () => 0);
    }

    // ---------- what uses what ----------

    /// <summary>
    /// The features each feature uses, apart from those it is in: those it is linked to (ChangeGraph finds the links as
    /// work is recorded, and a task's plan adds its own), and those whose work it holds a copy of or builds on.
    /// </summary>
    public Dictionary<string, HashSet<string>> UsesOf()
        => Cached("uses", _ =>
        {
            var features = Features();
            var all = AllChanges();
            var names = features.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            return features.ToDictionary(f => f.Name, f =>
            {
                // It works without what only its tests use.
                var uses = f.Needs.Where(n => !n.OnlyTests).Select(n => n.On)
                    .Concat(f.Pulls.Where(x => x.Changes.Any(f.Changes.Contains)).Select(x => x.From.Trim('/')))
                    .Concat(f.Changes.Select(id => all.GetValueOrDefault(id)).OfType<Change>().Where(c => c.Origin == f.Name)
                        .SelectMany(c => c.Deps).Select(d => all.GetValueOrDefault(d.On)?.Origin).OfType<string>());
                return uses.Where(u => u != f.Name && names.Contains(u) && !IsTrunk(u) && !f.Name.StartsWith(u + "/", StringComparison.Ordinal))
                    .ToHashSet(StringComparer.Ordinal);
            }, StringComparer.Ordinal);
        });

    /// <summary>Says that a feature uses others, also where its code doesn't show it. Nothing is copied.</summary>
    public List<string> Link(string feature, IEnumerable<string> uses)
        => Change(r =>
        {
            MakeLocal(r, feature);
            var now = new List<string>();
            foreach (var used in uses)
            {
                if (r.Store.GetFeature(feature).Needs.Any(n => n.On == used)) continue;
                r.FeatureDepend("/" + used, "/" + feature);
                now.Add(used);
            }
            return now;
        });

    /// <summary>
    /// Writes the feature together with everything it uses into a folder outside the project, for an agent to read: the
    /// feature's own branch doesn't have the code of the features it uses. The same folder can be written again.
    /// </summary>
    public void Export(string folder, string feature) => Change(r => { r.ExportFeature(folder, "/" + feature); });

    // ---------- the folder ----------

    /// <summary>Puts a feature's files in the folder.</summary>
    public void Switch(string feature)
        => Change(r =>
        {
            if (r.Store.HasHead && r.Head == Trunk && Carry(r, feature)) return;
            r.Switch("/" + feature);
        });

    /// <summary>
    /// Takes edits made while the folder was on the trunk, where nothing is recorded, along to a feature, as git's own
    /// switch does: only when the feature has the files edited just as the trunk does.
    /// </summary>
    private bool Carry(Repository r, string feature)
    {
        if (r.DirtyFiles() is not { Count: > 0 } edited) return false;
        MakeLocal(r, feature);
        var (from, to) = (r.Store.GetFeature(Trunk).Tip!, r.Store.GetFeature(feature));
        var (here, there) = (r.Git.FilesOf(from), r.Git.FilesOf(to.Tip!));
        if (edited.Any(p => here.IdOf(p) != there.IdOf(p))) return false;
        r.Git.Show(to.Branch, from, to.Tip!, careful: true);
        r.Together("git", () => 0);
        return true;
    }

    /// <summary>Whether the folder's unrecorded edits can go along to this feature (see <see cref="Switch"/>).</summary>
    public bool CanCarryTo(string feature)
        => Head == Trunk && Cached("carry:" + feature, r =>
        {
            if (!r.Store.HasFeature(feature) || r.Store.GetFeature(feature).Tip is not { } tip) return false;
            var (here, there) = (r.Git.FilesOf(r.Store.GetFeature(Trunk).Tip!), r.Git.FilesOf(tip));
            return DirtyFiles().All(p => here.IdOf(p) == there.IdOf(p));
        });

    /// <summary>
    /// The folder's files and which of them are edited, from one look: checking every file for edits takes most of a
    /// second in a large project. Like the rest, it is kept until <see cref="Touch"/> or the end of a change.
    /// </summary>
    private (GitFiles Files, List<string> Edited) Look()
        => Cached("folder", r => (r.Git.FilesOnDisk(out var edited), edited));

    /// <summary>Forgets what was read, like <see cref="Touch"/>, and looks at the folder again, so that the window needn't.</summary>
    public void LookAgain()
    {
        Touch();
        PendingActs();
    }

    /// <summary>Files whose content differs from the current feature's: the edits not recorded yet.</summary>
    public List<string> DirtyFiles() => Look().Edited;

    public bool IsDirty => DirtyFiles().Count > 0;

    /// <summary>A file as it is in the folder, in the form ChangeGraph keeps it, or null when it isn't there.</summary>
    public string? DiskText(string path)
        => Look().Files is var disk && disk.ContainsKey(path) ? disk[path] : null;

    /// <summary>A file as the feature in the folder has it, before the edits not recorded yet.</summary>
    public string? BaseText(string path) => TextAt(SetOf(Head), path);

    /// <summary>What the unrecorded edits do to each file: A (new), M (edited) or D (deleted).</summary>
    public Dictionary<string, string> PendingActs()
        => Cached("pendingActs", r =>
        {
            var snap = Build(SetOf(Head));
            return DirtyFiles().ToDictionary(p => p, p => !snap.Files.ContainsKey(p) ? "A" : DiskText(p) is null ? "D" : "M");
        });

    /// <summary>How big a binary file is, from the line that stands for it; null for a text file.</summary>
    public static bool IsBinary(string? text) => text is not null && Whole.Is(text);

    /// <summary>The size of the binary file a line stands for, or null when it isn't in the repository or the folder.</summary>
    /// <param name="folder">Where to look for one that isn't recorded yet.</param>
    public long? BinarySize(string text, string path, IWorkFolder folder)
    {
        if (Whole.Read(text) is not { } file) return null;
        var size = Cached("size:" + file.Id, r =>
        {
            try { if (r.Git.Has(file.Id)) return (long)r.Git.Blob(file.Id).Length; }
            catch (CgException) { /* not recorded yet */ }
            var disk = Path.Combine(folder.Folder, path);
            return folder.DiskText(path) == text && File.Exists(disk) ? new FileInfo(disk).Length : -1L;
        });
        return size < 0 ? null : size;
    }

    // ---------- changes ----------

    public Change? ChangeById(string id) => AllChanges().GetValueOrDefault(id);

    /// <summary>Every change in the repository, by id.</summary>
    public Dictionary<string, Change> AllChanges()
        => Cached("changes", r => r.Store.AllChanges().ToDictionary(c => c.Id, StringComparer.Ordinal));

    /// <summary>The changes of one recording, in the order they were made.</summary>
    public List<Change> Group(string group)
        => Cached("group:" + group, _ => AllChanges().Values.Where(c => c.Group == group).OrderBy(c => c.Time).ToList());

    /// <summary>The file each unit is in, from the operations that created units and files.</summary>
    private Dictionary<string, string> UnitPaths()
        => Cached("unitPaths", _ =>
        {
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in AllChanges().Values)
                foreach (var op in c.Ops)
                    if (op.Path is { } p && op.Kind is OpKind.FileAdd or OpKind.UnitAdd or OpKind.FileRemove)
                        paths[op.Unit] = p;
            return paths;
        });

    /// <summary>The files a change touches.</summary>
    public List<string> PathsOf(Change c) => PathsOf(c, UnitPaths());

    private static List<string> PathsOf(Change c, Dictionary<string, string> units)
        => c.Ops.Select(o => o.Path ?? units.GetValueOrDefault(o.Unit)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    /// <summary>What a set of changes does to each file it touches: A (created), D (deleted) or M (edited).</summary>
    public Dictionary<string, string> ActsOf(IEnumerable<Change> changes)
    {
        var acts = new Dictionary<string, string>(StringComparer.Ordinal);
        var units = UnitPaths();
        foreach (var c in changes.OrderBy(c => c.Time))
            foreach (var path in PathsOf(c, units))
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
    public IReadOnlyList<Change> ChangesOfFile(string path) => ChangesByFile().GetValueOrDefault(path) ?? [];

    /// <summary>The changes of every file, gathered in one pass: looking through all changes for each file takes seconds in a large project.</summary>
    private Dictionary<string, List<Change>> ChangesByFile()
        => Cached("changesByFile", _ =>
        {
            var units = UnitPaths();
            var files = new Dictionary<string, List<Change>>(StringComparer.Ordinal);
            foreach (var c in AllChanges().Values.OrderBy(c => c.Time))
                foreach (var path in PathsOf(c, units))
                    if (files.TryGetValue(path, out var list)) list.Add(c);
                    else files[path] = [c];
            return files;
        });

    // ---------- file versions ----------

    /// <summary>
    /// The changes a feature had when <paramref name="at"/> was made: its own and those it builds on, up to that change
    /// (or just before it). A change depends only on changes made before it, so the set is complete.
    /// </summary>
    public HashSet<string> SetAt(Change at, bool including)
    {
        var all = AllChanges();
        IEnumerable<string> pool = HasFeature(at.Origin) ? SetOf(at.Origin) : all.Keys;
        var set = pool.Where(id => all.TryGetValue(id, out var c) && (c.Time < at.Time || including && c.Time == at.Time)).ToHashSet();
        if (including) set.Add(at.Id);
        return set;
    }

    /// <summary>Everything the feature has now.</summary>
    public HashSet<string> SetOf(string feature)
        => Feature(feature) is { } f ? Cached("set:" + feature, r => r.FullSet(f)) : [];

    /// <summary>A file after a set of changes, or null when the set doesn't have it.</summary>
    public string? TextAt(IReadOnlyCollection<string> set, string path)
    {
        var snap = Build(set);
        return snap.Files.ContainsKey(path) ? snap.Render(path) : null;
    }

    /// <summary>The files a feature has now.</summary>
    public List<string> FilesOf(string feature)
        => Cached("files:" + feature, _ => Build(SetOf(feature)).Files.Keys.Order(StringComparer.Ordinal).ToList());

    private Snapshot Build(IReadOnlyCollection<string> set)
    {
        var key = "snap:" + string.Join(',', set.Order(StringComparer.Ordinal));
        return Cached(key, r => r.Build(set));
    }

    /// <summary>
    /// The recordings (by intent, oldest first) that a feature and its sub-features have and no release or other feature
    /// does: the work deleting them would drop.
    /// </summary>
    public List<string> OnlyIn(string feature)
        => Cached("only:" + feature, r =>
        {
            bool Doomed(string f) => f == feature || f.StartsWith(feature + "/", StringComparison.Ordinal);
            var kept = r.Store.AllReleases().SelectMany(x => x.ChangeSet).ToHashSet(StringComparer.Ordinal);
            foreach (var f in Features().Where(f => !Doomed(f.Name))) kept.UnionWith(f.Changes);
            return Features().Where(f => Doomed(f.Name)).SelectMany(f => f.Changes).Where(id => !kept.Contains(id))
                .Distinct().Select(ChangeById).OfType<Change>().GroupBy(c => c.Group).Select(g => g.OrderBy(c => c.Time).First())
                .OrderBy(c => c.Time).Select(c => c.Intent is { Length: > 0 } i ? i : c.Summary).ToList();
        });
}
