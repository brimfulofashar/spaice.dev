using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Syntax;
using VersionControl.Text;

namespace VersionControl.Engine;

/// <param name="Linked">Changes that only create units the target already has (linked, adding nothing), with what they link to.</param>
public sealed record PullPreview(List<Change> Changes, List<string> Seeds, string From, string Into, Dictionary<string, string> Linked)
{
    /// <summary>What it seems to need and goes without: the change that would, the one left out, and who decided so.</summary>
    public IReadOnlyList<(Change User, Change Other, Decision By)> LeftOut { get; init; } = [];

    /// <summary>What comes along only because somebody decided that it is needed.</summary>
    public IReadOnlyDictionary<string, Decision> Decided { get; init; } = new Dictionary<string, Decision>();

    /// <summary>Two people do not agree about it, so that it comes along.</summary>
    public IReadOnlyList<(Decision No, Decision Needs)> Disputed { get; init; } = [];
}

/// <param name="Warnings">What does not fit together, or may be missing.</param>
/// <param name="Marked">Changes in it that somebody has marked as wrong or replaced.</param>
public sealed record ReleaseReport(Release Release, Snapshot Snapshot, IReadOnlyList<string>? Warnings = null, IReadOnlyList<string>? Marked = null)
{
    /// <summary>Features that nobody chose and that come along, with those that need them.</summary>
    public IReadOnlyList<AlongFeature> Along { get; init; } = [];

    /// <summary>Those among them of which the release underneath has an older state.</summary>
    public IReadOnlyList<string> Updated { get; init; } = [];

    /// <summary>Features that stop at a recording.</summary>
    public IReadOnlyList<PinnedWork> Pinned { get; init; } = [];

    /// <summary>Features that it has a part of, and that have more by now. Not told of a release on an older one.</summary>
    public IReadOnlyList<BehindWork> Behind { get; init; } = [];

    /// <summary>What others have pushed to its features and is not in them here, as of the last fetch.</summary>
    public IReadOnlyList<WaitingWork> Waiting { get; init; } = [];

    /// <summary>What it has that the release underneath does not, by feature.</summary>
    public IReadOnlyList<AddedWork> Added { get; init; } = [];

    /// <summary>Releases beside the line, such as a hotfix for an older one, that have something this one does not.</summary>
    public IReadOnlyList<MissingFix> LeftOut { get; init; } = [];

    /// <summary>What the latest release has and this one does not.</summary>
    public IReadOnlyList<string> Without { get; init; } = [];

    /// <summary>Changes that something builds on and that no feature has any more.</summary>
    internal IReadOnlyList<string> Loose { get; init; } = [];

    /// <summary>Files of tests that use something it does not have: it can only be built without them.</summary>
    public IReadOnlyList<string> Untested { get; init; } = [];
}
/// <param name="Later">How many recordings the feature has got after that one.</param>
public sealed record PinnedWork(string Feature, string UpTo, string Intent, int Later);

public sealed record WaitingWork(string Feature, string Remote, int Commits)
{
    public override string ToString() => $"/{Feature}: {Remote} has {Commits} commit(s) that are not in yours, so they are not in this release; 'cg fetch {(Remote == "origin" ? "" : Remote + " ")}--merge --all' brings them in";
}

/// <param name="At">The last recording of it that is in the release.</param>
/// <param name="Left">How many are not.</param>
/// <param name="Newer">All of those came after it.</param>
public sealed record BehindWork(string Feature, string At, string Intent, int Left, bool Newer)
{
    public override string ToString() => Newer ? $"/{Feature} is still at {Ids.Short(At)} \"{Intent}\": {Left} later recording(s) are not in it" : $"{Left} recording(s) of /{Feature} are not in it";
}

/// <summary>What a feature adds to a release.</summary>
/// <param name="From">The release it is taken over from, if it is.</param>
public sealed record AddedWork(string Feature, string? From, IReadOnlyList<AddedRecording> Recordings);

/// <param name="Needed">Nobody chose it: what was chosen builds on it.</param>
public sealed record AddedRecording(string Id, string Intent, string Author, DateTimeOffset Time, int Changes, bool Needed);

/// <summary>A release beside the line that has something another one does not.</summary>
public sealed record MissingFix(string Release, string On, IReadOnlyList<string> Has)
{
    public override string ToString() => $"{Release} was made on {On} and has {string.Join(", ", Has)}, which this release does not: --with {Release} adds it";
}

public sealed record StatusReport(string Feature, string Base, List<Change> Pending, List<ConflictInfo> Conflicts, int UnreadNotices);

/// <summary>The public API of a ChangeGraph repository. Every command the CLI exposes lives here.</summary>
public sealed partial class Repository
{
    public RepoStore Store { get; }
    public LanguageRegistry Languages { get; }
    private readonly Materializer _materializer;
    private readonly Recorder _recorder;

    /// <summary>Who does this, when that is said for cg alone: CG_AUTHOR.</summary>
    private static string? AuthorSet => Environment.GetEnvironmentVariable("CG_AUTHOR") is { Length: > 0 } a ? a : null;
    private static string? CommitAuthor => AuthorSet;

    /// <summary>Who does this: CG_AUTHOR, or git's user.name.</summary>
    public string DefaultAuthor => AuthorSet ?? Git.UserName ?? Environment.UserName;

    private Repository(RepoStore store, LanguageRegistry languages)
    {
        Store = store;
        Languages = languages;
        _materializer = new Materializer(store, languages);
        _recorder = new Recorder(store, languages);
    }

    /// <summary>How files split into units, for a command that only looks at them; null when cg does not know the repository.</summary>
    public static Resolve.CodeCache? CodeCacheOf(GitRepo git, LanguageRegistry languages) => Directory.Exists(git.DataDir) ? new(Path.Combine(git.DataDir, "cache", SnapshotCache.VersionOf(languages), "code"), Path.Combine(git.DataDir, Resolve.SeenTypes.FileName)) : null;

    /// <summary>The code graph as it was last worked out, for the same.</summary>
    public static Resolve.CodeGraph? CodeGraphOf(GitRepo git, LanguageRegistry languages) => Directory.Exists(git.DataDir) ? new(Path.Combine(git.DataDir, "cache", SnapshotCache.VersionOf(languages), "graph")) : null;

    /// <summary>The project folder that <paramref name="path"/> is in, or null when there is no ChangeGraph repository.</summary>
    public static string? FindRoot(string path) => GitRepo.Find(path) is { } git && Directory.Exists(git.DataDir) ? git.WorkDir ?? git.Dir : null;

    /// <param name="asItIs">Leaves a command that was cut off alone: for 'cg verify', which has to work when that cannot be put right.</param>
    public static Repository Open(string path, LanguageRegistry? languages = null, bool asItIs = false)
    {
        var git = GitRepo.Find(path) ?? throw new CgException("Not inside a git repository (run 'cg init')");
        if (!Directory.Exists(git.DataDir)) throw new CgException("ChangeGraph has not been started in this git repository (run 'cg init')");
        var repo = new Repository(new RepoStore(git), languages ?? LanguageRegistry.Default);
        if (asItIs) return repo;
        // A command that was cut off is put right by the next one, whatever that is, unless it is running after all.
        if (repo.Store.WasCutOff && RepoLock.Try(repo.Store.Dir, "recover") is { } free)
        {
            free.Dispose();
            using (repo.Lock("recover")) { }
        }
        // Commands that only look should see what was done with git, too.
        else if (!repo.Store.WasCutOff && repo.HasNews()) using (repo.Lock("git")) { }
        return repo;
    }

    // ---- one command at a time ----------------------------------------------------

    private RepoLock? _lock;

    /// <summary>There is nothing in it yet.</summary>
    private bool _new;
    private int _lockDepth;

    /// <summary>What a command has to say besides its result.</summary>
    public List<string> Notes => Store.Notes;

    /// <summary>
    /// Keeps other commands from changing the repository until it is disposed; it waits for one that does. Everything
    /// that changes something runs in one, from its first look to its last write.
    /// </summary>
    private Locked Lock(string command)
    {
        if (_lockDepth++ == 0)
        {
            try
            {
                _lock = Store.Lock(command);
                if (_new) return new Locked(this);
                Store.TakeBackUnfinished();
                (_shown, _edited) = (Git.HeadCommit, null);
                FinishWorkdir();
                TakeIn();
            }
            catch
            {
                Unlock();
                throw;
            }
        }
        return new Locked(this);
    }

    private void Unlock()
    {
        if (--_lockDepth > 0) return;
        _edited = null;
        _lock?.Dispose();
        _lock = null;
    }

    private readonly struct Locked(Repository repo) : IDisposable
    {
        public void Dispose()
        {
            if (repo._lockDepth == 1)
                try { repo.Store.Tidy(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next command does it */ }
            repo.Unlock();
        }
    }

    /// <summary>Makes a repository in a folder of another name and renames that when it is whole, so that there is all of it or none.</summary>
    private static Repository Make(GitRepo git, LanguageRegistry languages, Action<Repository> fill)
    {
        var part = Path.Combine(git.Dir, NotYet);
        if (Directory.Exists(part))
        {
            // Left by one that was cut off, unless that is still running.
            (RepoLock.Try(part, "init") ?? throw new CgException("Another cg is making this folder a repository just now")).Dispose();
            Directory.Delete(part, recursive: true);
        }
        try
        {
            var store = new RepoStore(git, NotYet);
            store.Initialise();
            var repo = new Repository(store, languages) { _new = true };
            using (repo.Lock("init")) fill(repo);
            store.Close();
            Files.MoveFolder(part, git.DataDir);
            return repo;
        }
        catch
        {
            try { Directory.Delete(part, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next init does it */ }
            throw;
        }
    }

    private const int ManyFiles = 20000;

    /// <summary>Why a folder is probably not the one to start a repository in, or null. Init records everything in it.</summary>
    private static bool Same(string a, string b) => b.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string? WrongPlace(string root)
    {
        if (Path.GetPathRoot(root) is { } drive && Same(root, drive)) return $"{root} is a whole drive, not a project folder.";
        if (Same(root, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))) return $"{root} is your home folder, not a project folder.";
        foreach (var known in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles })
            if (Same(root, Environment.GetFolderPath(known))) return $"{root} is a system folder, not a project folder.";
        if (Environment.ProcessPath is { } exe && Path.GetFileNameWithoutExtension(exe).Equals("cg", StringComparison.OrdinalIgnoreCase) && Same(Path.GetDirectoryName(exe)!, root))
            return $"{root} holds cg itself; run it from your project's folder.";

        // Several projects side by side: D:\Projects rather than D:\Projects\App.
        var inside = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var repos = Directory.EnumerateDirectories(root, "*", inside).Where(d => Directory.Exists(Path.Combine(d, ".git"))).Select(d => Path.GetFileName(d)!).Take(6).ToList();
        if (repos.Count > 1)
            return $"This folder holds other repositories ({string.Join(", ", repos.Take(5))}{(repos.Count > 5 ? ", …" : "")}); start in the one you mean.";
        var files = 0;
        var folders = new Stack<string>(new[] { root });
        while (folders.Count > 0 && files <= ManyFiles)
        {
            var folder = folders.Pop();
            files += Directory.EnumerateFiles(folder, "*", inside).Take(ManyFiles + 1).Count();
            foreach (var d in Directory.EnumerateDirectories(folder, "*", inside)) if (!FirstIgnores.Contains(Path.GetFileName(d) + "/\n")) folders.Push(d);
        }
        return files > ManyFiles ? $"This folder holds more than {ManyFiles:N0} files. Leave out what is not source code in a .gitignore file first ('dir/', '*.ext')." : null;
    }

    // ---- sets and snapshots --------------------------------------------------

    /// <summary>The current feature; "" in a repository without a working folder.</summary>
    public string Head => Store.HasHead ? Store.Head : "";

    /// <summary>
    /// Everything a feature sees: its base release (top level) or its parent's full set (nested),
    /// plus its own changes. Parents are followed live, so a sub-feature never needs rebasing.
    /// </summary>
    public HashSet<string> FullSet(Feature f)
    {
        HashSet<string> set;
        if (f.Parent != null) set = FullSet(Store.GetFeature(f.Parent));
        else set = f.BaseRelease != null ? ChangesIn(f.BaseRelease).ToHashSet() : new HashSet<string>();
        set.UnionWith(f.Changes);
        return set;
    }

    /// <summary>The feature and its ancestors, root first.</summary>
    public List<Feature> Ancestry(Feature f)
    {
        var chain = new List<Feature> { f };
        while (chain[0].Parent != null) chain.Insert(0, Store.GetFeature(chain[0].Parent!));
        return chain;
    }

    /// <summary>Nested features under <paramref name="name"/>, shallowest first.</summary>
    public List<Feature> Descendants(string name)
        => Store.AllFeatures().Where(f => f.Name.StartsWith(name + "/", StringComparison.Ordinal))
            .OrderBy(f => f.Depth).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();

    /// <summary>True when changing <paramref name="feature"/> changes what the current feature sees.</summary>
    public bool AffectsHead(string feature)
        => Head == feature || Head.StartsWith(feature + "/", StringComparison.Ordinal);

    /// <summary>"base r0" for a top-level feature, "on FeatureA" for a nested one.</summary>
    public string BaseLabel(Feature f) => f.Parent != null ? $"on {f.Parent}" : $"base {f.BaseRelease}";

    /// <summary>
    /// Resolves a feature path like a directory path: "Sub1" and "./Sub1" are children of the
    /// current feature, ".." is its parent, "/FeatureB" is top level, "/" is the root above all
    /// top-level features (returned as ""). When <paramref name="mustExist"/> is set, a path
    /// that does not start with '/', '.' or '..' is looked up under the current feature first and
    /// then from the top level, so "feature switch main" and "feature switch Feature2/Feature2.1" work from anywhere.
    /// </summary>
    public string ResolveFeaturePath(string input, bool mustExist = true)
    {
        input = input.Trim();
        if (input.Length == 0) throw new CgException("Empty feature path");
        var absolute = input.StartsWith('/');
        var explicitRelative = input is "." or ".." || input.StartsWith("./", StringComparison.Ordinal)
                               || input.StartsWith("../", StringComparison.Ordinal);
        var resolved = NormalisePath(absolute ? "" : Head, input);
        if (!mustExist || absolute || explicitRelative || resolved.Length == 0 || Store.HasFeature(resolved)) return resolved;
        var topLevel = NormalisePath("", input);
        return Store.HasFeature(topLevel) ? topLevel : resolved;
    }

    private static string NormalisePath(string basePath, string relative)
    {
        var segments = basePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var seg in relative.Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..")
            {
                if (segments.Count == 0) throw new CgException("'..' goes above the top level");
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(seg);
        }
        return string.Join('/', segments);
    }

    /// <summary>Direct children of a feature path; "" lists the top-level features.</summary>
    public List<Feature> Children(string path)
        => Store.AllFeatures().Where(f => path.Length == 0 ? f.Parent == null : f.Parent == path || f.Parent == null && !Store.HasFeature(path) && f.Name.StartsWith(path + "/", StringComparison.Ordinal))
            .OrderBy(f => f.Name, StringComparer.Ordinal).ToList();

    private string Existing(string input)
    {
        var path = ResolveFeaturePath(input);
        if (path.Length == 0) throw new CgException("'/' is the root of the feature tree, not a feature");
        if (Store.HasFeature(path)) return path;
        var t = input.Trim();
        var explicitPath = t.StartsWith('/') || t is "." or ".." || t.StartsWith("./", StringComparison.Ordinal) || t.StartsWith("../", StringComparison.Ordinal);
        if (explicitPath || Head.Length == 0) throw new CgException($"Unknown feature '/{path}'");
        throw new CgException($"Unknown feature '{t}': neither '/{path}' (under the current feature) nor '/{NormalisePath("", t)}' exists");
    }

    public Snapshot SnapshotOf(string feature) => _materializer.Build(FullSet(Store.GetFeature(feature)));

    public Snapshot Build(IEnumerable<string> changeIds) => _materializer.Build(changeIds);

    /// <summary>All dependencies of <paramref name="seeds"/>, stopping at changes already in <paramref name="have"/>.</summary>
    public HashSet<string> Closure(IEnumerable<string> seeds, ISet<string> have, Func<Change, IEnumerable<string>>? needs = null)
    {
        needs ??= c => c.DependencyIds;
        var result = new HashSet<string>();
        var stack = new Stack<string>(seeds.Where(s => !have.Contains(s)));
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!result.Add(id)) continue;
            foreach (var d in needs(Store.GetChange(id)))
                if (!have.Contains(d) && !result.Contains(d)) stack.Push(d);
        }
        return result;
    }

    /// <summary>Changes in <paramref name="pool"/> that depend (transitively) on any of <paramref name="ids"/>.</summary>
    public HashSet<string> Dependents(IEnumerable<string> ids, IEnumerable<string> pool, Func<Change, IEnumerable<string>>? needs = null)
    {
        needs ??= c => c.DependencyIds;
        var poolList = pool.ToList();
        var hit = ids.ToHashSet();
        var result = new HashSet<string>();
        bool grew;
        do
        {
            grew = false;
            foreach (var p in poolList)
            {
                if (hit.Contains(p)) continue;
                if (needs(Store.GetChange(p)).Any(hit.Contains))
                {
                    hit.Add(p);
                    result.Add(p);
                    grew = true;
                }
            }
        } while (grew);
        return result;
    }

    // ---- operation wrapper -------------------------------------------------------

    private bool _changing;

    private T Mutate<T>(string command, string description, Func<T> action) => Mutate(command, () => description, action);

    /// <summary>The branches and tags that are cg's to move.</summary>
    private (List<string> Branches, List<string> Tags) OwnNames()
        => (Store.AllFeatures().Where(f => !f.Remote && f.Branch.Length > 0).Select(f => f.Branch).ToList(), Store.AllReleases().Where(r => r.Tag.Length > 0).Select(r => r.Name).ToList());

    /// <summary>
    /// Changes features and releases, gives git what follows from that, and logs it as one operation. When it fails, or
    /// is cut off, everything is as it was before.
    /// </summary>
    private T Mutate<T>(string command, Func<string> description, Func<T> action)
    {
        using var _ = Lock(command);
        if (_changing) return action();
        var before = Store.CaptureRefs();
        var names = OwnNames();
        Store.Begin(command, before);
        _changing = true;
        var moved = false;
        T result;
        try
        {
            result = action();
            var what = description();
            HandOut(what.Length > 0 ? char.ToUpperInvariant(what[0]) + what[1..] : command);
            var after = Store.CaptureRefs();
            if (before.Count != after.Count || before.Any(b => after.GetValueOrDefault(b.Key) != b.Value))
            {
                var now = OwnNames();
                names = (names.Branches.Union(now.Branches).ToList(), names.Tags.Union(now.Tags).ToList());
                Store.UnfinishedWorkdir = new WorkdirState { Feature = Head, Commit = _shown, Branches = names.Branches, Tags = names.Tags };
                moved = true;
                MoveNames(names.Branches, names.Tags, command);
                Store.AppendOperation(command, what, before, after, DefaultAuthor);
            }
            Store.End();
        }
        catch
        {
            Store.RestoreRefs(before);
            if (moved)
            {
                try { MoveNames(names.Branches, names.Tags, "take back " + command); } catch (CgException) { /* what went wrong is told below */ }
                Store.UnfinishedWorkdir = null;
            }
            Store.End();
            throw;
        }
        finally { _changing = false; }
        try { ShowHead(); }
        catch (Exception e) when (command == "record" && e is IOException or UnauthorizedAccessException)
        {
            // It is recorded by now: said otherwise, it would be recorded a second time.
            Notes.Add($"not every file could be written ({e.Message}). It is recorded all the same, and the next command goes on writing them");
        }
        return result;
    }

    private void Notify(string feature, string kind, string message, string? change)
    {
        if (!Store.HasFeature(feature)) return;
        var f = Store.GetFeature(feature);
        f.Notices.Add(new Notice { Id = Ids.New('n'), Time = DateTimeOffset.UtcNow, Kind = kind, Message = message, Change = change });
        Store.SaveFeature(f);
    }

    // ---- status / record -----------------------------------------------------------

    public StatusReport Status()
    {
        OnBranch();
        var f = Store.GetFeature(Head);
        var snap = SnapshotAt(f.Tip!);
        var disk = Git.FilesOnDisk(out var edited);
        var pending = edited.Count == 0 ? new List<Change>() : _recorder.Plan(snap, disk, Head, "(pending)", DefaultAuthor, DateTimeOffset.UtcNow, look: true);
        return new StatusReport(Head, BaseLabel(f), pending, snap.Conflicts, f.Notices.Count(n => !n.Read));
    }

    /// <param name="Stale">Things to look at: declared needs whose target this recording removed or renamed.</param>
    /// <param name="Clashes">What no longer works together with another feature.</param>
    /// <param name="Warning">Why dependencies are less exact than usual, if they are.</param>
    public sealed record RecordResult(List<Change> Changes, List<string> Notified, List<string> Drift, List<string> Stale, string? Warning, List<string> Clashes)
    {
        /// <summary>The merge or the like that this ended.</summary>
        public string? Finished { get; init; }

        /// <summary>What it newly uses of other features, whose code it does not have.</summary>
        public List<string> Linked { get; init; } = [];

        /// <summary>What may be such a use and is not certain.</summary>
        public List<string> Doubts { get; init; } = [];
    }

    /// <summary>Commits everything in the folder to the current feature's branch and reads the commit as changes.</summary>
    /// <param name="needs">What the author says the edits need, e.g. "Checkout.Pay -> orders.sql: reads the table".</param>
    /// <param name="about">What it does for the task.</param>
    /// <param name="task">The task it is for; the one of the feature if none is named.</param>
    /// <param name="by">The language model that wrote 'about'.</param>
    public RecordResult Record(string intent, string? author = null, IReadOnlyList<string>? needs = null, string? about = null, string? task = null, string? by = null)
    {
        using var _ = Lock("record");
        if (task != null) task = TaskCalled(task);
        if (about?.Length > MostText) throw new CgException($"--about is longer than {MostText / 1024} KB");
        // In the same operation, so that both are undone together.
        void Say(List<Change> changes, string feature)
        {
            var of = task ?? Store.GetFeature(feature).Task;
            foreach (var group in of == null && about == null ? [] : changes.Select(c => c.Group).Distinct().TakeLast(1)) Describing(group, about, of, by, author);
        }
        if (Git.WorkDir != null && Git.Unfinished is { } what)
        {
            var done = Finishing(what);
            if (done.Changes.Count > 0) Mutate("describe", intent, () => { Say(done.Changes, Head); return 0; });
            return done;
        }
        RecordResult Finishing(string what)
            => FinishMerge(what, needs is { Count: > 0 } ? intent + "\n\n" + string.Join('\n', needs.Select(n => NeedsLine + n)) : intent, author);
        OnBranch();
        var head = Head;
        if (Edited().Count == 0) return new RecordResult(new(), new(), new(), new(), null, new());
        var tip = Store.GetFeature(head).Tip!;
        // They are part of the commit, so that whoever reads it knows them.
        var said = needs is { Count: > 0 } ? intent + "\n\n" + string.Join('\n', needs.Select(n => NeedsLine + n)) : intent;
        // What this person has decided goes along, for those who get the commit through a server that knows nothing of it.
        var (decisions, told) = ToTell(author ?? DefaultAuthor);
        if (decisions.Length > 0) said += (needs is { Count: > 0 } ? "" : "\n") + decisions;
        var commit = Git.WriteCommit(Git.StageAll(_toStage), new[] { tip }, said, author ?? CommitAuthor, NextTime());
        return Mutate("record", intent, () => Recording(head, tip, commit, told, Say, here: true));
    }

    /// <summary>Reads a commit just made on a feature's last one as its newest changes, and says what they mean for the rest.</summary>
    /// <param name="here">Whether the commit was made from the folder, which holds it by now.</param>
    private RecordResult Recording(string head, string tip, string commit, List<string> told, Action<List<Change>, string> say, bool here)
    {
        var f = Store.GetFeature(head);
        var at = StandsFor(tip);
        var snap = SnapshotAt(tip);
        var files = Git.FilesOf(commit);
        var (changes, set) = Derive(at, files, Git.Commit(commit), head, own: true);
        Remember(commit, at.Base, set, tip);
        f.Changes.AddRange(changes.Select(c => c.Id).Where(c => !f.Changes.Contains(c)));
        f.Tip = commit;
        Store.SaveFeature(f);
        HaveTold(told);
        if (changes.Count > 0) say(changes, head);
        if (here) (_shown, _edited) = (commit, new List<string>());

        var warning = _recorder.Warning;
        var notified = NotifyChangedUnderYou(head, snap, changes);
        var after = SnapshotAt(commit);
        var (linked, doubts) = Relink(head, changes);
        var (clashes, notChecked) = ClashesWithOthers(head, after, changes);
        return new RecordResult(changes, notified, Different(after, files), StaleNeeds(snap, changes).Concat(TouchedDecisions(snap, after)).ToList(), warning ?? notChecked, clashes) { Linked = linked, Doubts = doubts };
    }

    /// <summary>A declared need is only as good as its target: says which ones these changes removed or renamed.</summary>
    private List<string> StaleNeeds(Snapshot before, List<Change> changes)
    {
        var gone = new Dictionary<string, string>();
        foreach (var op in changes.SelectMany(c => c.Ops))
        {
            if (op.Kind == OpKind.Rename) gone[op.Unit] = $"is now called '{op.Name}'";
            else if (op.Kind == OpKind.UnitRemove) foreach (var u in before.SelfAndDescendants(op.Unit)) gone[u.Id] = "was removed";
            else if (op.Kind == OpKind.FileRemove) foreach (var u in before.UnitsIn(op.Path!)) gone[u.Id] = "was removed";
        }
        if (gone.Count == 0) return new List<string>();
        return before.ChangeSet.Select(Store.GetChange).Where(c => c.Declared != null).OrderBy(c => c.Time)
            .SelectMany(c => c.Declared!.Where(d => gone.ContainsKey(before.Resolve(d.Unit)))
                .Select(d => $"{Ids.Short(c.Id)} ({c.Summary}) declares that it needs {d.Name}, which {gone[before.Resolve(d.Unit)]}")).ToList();
    }

    /// <summary>Tells other features when a symbol they use or carry was edited, renamed or removed here.</summary>
    private List<string> NotifyChangedUnderYou(string head, Snapshot before, List<Change> changes)
    {
        var notified = new List<string>();
        var others = Store.AllFeatures().Where(f => f.Name != head).ToList();
        var decided = RulingsOn(before);
        foreach (var c in changes)
        foreach (var unitId in c.Touches)
        {
            if (!before.Units.TryGetValue(unitId, out var unit) || unit.Kind == "file") continue;
            foreach (var other in others)
            {
                var carries = other.Changes.Any(id => Store.GetChange(id).Touches.Contains(unitId));
                var uses = other.Changes.Any(id => Store.GetChange(id) is var x && (x.Uses != null ? (decided.Any ? decided.Uses(x) : x.Uses).Contains(unitId) : x.References.Contains(unit.Name))) || other.Needs.Any(n => n.Links.Any(l => l.To == unitId));
                if (!carries && !uses) continue;
                Notify(other.Name, "changed-under-you",
                    $"{unit.Kind} '{unit.Name}' was changed in '{head}' by {Ids.Short(c.Id)} ({c.Summary}): {c.Intent}. " +
                    (carries ? "You carry changes to it." : "Your changes use it."), c.Id);
                notified.Add($"{other.Name}: {unit.Kind} {unit.Name}");
            }
        }
        return notified.Distinct().ToList();
    }

    // ---- features -----------------------------------------------------------------------

    /// <summary>
    /// The release that the others go on from: the last one of the line. One on top of an older release (a fix for it, or a
    /// fresh start) stands beside that line, unless somebody said that it is the latest.
    /// </summary>
    public string LatestRelease() => LatestOf(Store.AllReleases()) ?? throw new CgException("No releases");

    private static string? LatestOf(IEnumerable<Release> releases)
    {
        string? last = null;
        foreach (var r in releases.OrderBy(r => r.Created).ThenBy(r => r.Name, StringComparer.Ordinal))
            if (last == null || r.On == last || r.Latest) last = r.Name;
        return last;
    }

    /// <summary>
    /// Creates a feature. "A/B" creates B nested under existing feature A; "./B" nests under the
    /// current feature. Nested features build on their parent instead of a release.
    /// </summary>
    public Feature FeatureNew(string name, string? baseRelease = null)
    {
        using var _ = Lock("feature new");
        name = ResolveFeaturePath(name, mustExist: false);
        if (name.Length == 0) throw new CgException("'/' is the root of the feature tree, not a feature");
        if (Store.HasFeature(name)) throw new CgException($"Feature '/{name}' already exists");
        foreach (var segment in name.Split('/'))
            if (segment.Length == 0 || segment is "." or ".." ||
                segment.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('-' or '_' or '.')))
                throw new CgException("Feature names are segments of letters, digits, '-', '_' and '.', separated by '/'");

        // "fix/login" is nested in the feature "fix" if there is one; if not, that is just its name.
        var parent = Enumerable.Range(1, name.Count(c => c == '/')).Select(n => string.Join('/', name.Split('/')[..^n])).FirstOrDefault(Store.HasFeature);
        if (parent != null && Store.GetFeature(parent).Remote) throw new CgException($"/{parent} is only in {Store.GetFeature(parent).Branch} so far; go to it first (cg feature switch /{parent})");
        if (parent == null && Store.AllFeatures().FirstOrDefault(f => f.Name.StartsWith(name + "/", StringComparison.Ordinal)) is { } inside)
            throw new CgException($"There is a branch {inside.Branch}, so git cannot have one called {name}");
        var branch = BranchOf(name, parent);
        if (name == LatestBranch) throw new CgException($"The branch {LatestBranch} is kept for the newest release");
        if (!GitRepo.IsBranchName(branch)) throw new CgException($"git does not take '{branch}' as the name of a branch");
        string? b = null;
        if (parent != null)
        {
            if (baseRelease != null) throw new CgException("A nested feature builds on its parent; --base does not apply");
        }
        else
        {
            b = baseRelease ?? LatestRelease();
            Store.GetRelease(b);
        }
        return Mutate("feature new", $"create feature {name} " + (parent != null ? $"under {parent}" : $"on {b}"), () =>
        {
            var f = new Feature { Name = name, Parent = parent, Branch = branch, BaseRelease = b, Created = DateTimeOffset.UtcNow };
            Store.SaveFeature(f);
            return f;
        });
    }

    /// <summary>
    /// Moves a nested feature's changes up into its parent. The sub-feature stays (features never
    /// close) and keeps seeing them through the parent, so its own snapshot does not change.
    /// </summary>
    public List<string> Land(string? name = null)
    {
        using var _ = Lock("feature land");
        var f = Store.GetFeature(name != null ? Existing(name) : Head);
        var parent = f.Parent ?? throw new CgException($"'{f.Name}' is top-level; land works on nested features (use a release for top-level ones)");
        if (f.Changes.Count == 0) return new List<string>();
        if (AffectsHead(parent)) EnsureClean();
        var moved = Mutate("land", $"land {f.Changes.Count} change(s) from {f.Name} into {parent}", () =>
        {
            var p = Store.GetFeature(parent);
            var ids = f.Changes.Where(c => !p.Changes.Contains(c)).ToList();
            p.Changes.AddRange(ids);
            f.Changes.Clear();
            Store.SaveFeature(p);
            Store.SaveFeature(f);
            return ids;
        });
        return moved;
    }

    public void Switch(string name)
    {
        using var _ = Lock("feature switch");
        name = Existing(name);
        EnsureClean();
        Mutate("switch", $"switch to {name}", () =>
        {
            // A branch that only another repository has is made here, at the same commit.
            if (Store.GetFeature(name) is { Remote: true } f)
            {
                (f.Branch, f.Remote) = (NameOfRemote(f.Branch), false);
                Store.SaveFeature(f);
            }
            Store.SetHead(name);
            return 0;
        });
    }

    public void Rebase(string feature, string onto)
    {
        using var _ = Lock("feature rebase");
        feature = Existing(feature);
        Store.GetRelease(onto);
        if (Store.GetFeature(feature).Parent != null)
            throw new CgException("Nested features follow their parent; rebase the top-level feature instead");
        if (AffectsHead(feature)) EnsureClean();
        Mutate("rebase", $"rebase {feature} onto {onto}", () =>
        {
            var f = Store.GetFeature(feature);
            var had = FullSet(f);
            f.BaseRelease = onto;
            f.Changes.RemoveAll(Store.GetRelease(onto).ChangeSet.Contains);
            StillWhole(f, had, $"release {onto} lacks what '/{feature}' needs");
            _materializer.Build(FullSet(f));
            Store.SaveFeature(f);
            return 0;
        });
    }

    /// <summary>Stops when a feature would lose something it needs and had.</summary>
    private void StillWhole(Feature f, HashSet<string> had, string problem)
    {
        var set = FullSet(f);
        var needs = NeedsIn(had);
        var broken = set.Select(Store.GetChange).SelectMany(x => needs(x).Where(d => had.Contains(d) && !set.Contains(d)).Select(d => $"{Ids.Short(x.Id)} ({x.Summary}) needs {Ids.Short(d)} ({Store.GetChange(d).Summary})")).Distinct().ToList();
        if (broken.Count > 0) throw new CgException($"{problem}: {string.Join("; ", broken.Take(20))}{(broken.Count > 20 ? $" and {broken.Count - 20} more" : "")}");
    }

    // ---- partial pull ---------------------------------------------------------------------

    /// <summary>
    /// Brings part of one feature into another: the changes behind a symbol (or explicit
    /// changes) plus whatever they depend on. Ids are kept, so nothing is duplicated.
    /// </summary>
    public PullPreview Pull(string from, string? symbol, IReadOnlyList<string>? changeIds, string? into = null, bool dryRun = false)
    {
        using IDisposable? busy = dryRun ? null : Lock("pull");
        into = into != null ? Existing(into) : Head;
        from = Existing(from);
        if (from == into) throw new CgException("Cannot pull a feature into itself");
        var src = Store.GetFeature(from);
        var target = Store.GetFeature(into);
        var srcSet = FullSet(src);
        var targetSet = FullSet(target);

        var seeds = new List<string>();
        if (symbol != null)
        {
            var snap = _materializer.Build(srcSet);
            var units = snap.Units.Values.Where(u => u.Kind != "file" && (u.Name == symbol || u.Id == symbol)).ToList();
            if (units.Count == 0) throw new CgException($"No symbol '{symbol}' in feature '{from}'");
            var unitIds = units.SelectMany(u => snap.SelfAndDescendants(u.Id)).Select(u => u.Id).ToHashSet();
            seeds.AddRange(srcSet.Where(id => !targetSet.Contains(id) && Store.GetChange(id).Touches.Any(unitIds.Contains)));
            if (seeds.Count == 0) throw new CgException($"'{into}' already has every change behind '{symbol}'");
        }
        foreach (var c in changeIds ?? Array.Empty<string>())
            seeds.AddRange(Store.ResolveChanges(c));
        if (seeds.Count == 0) throw new CgException("Nothing to pull: give --symbol or --change");

        var decided = InForce() is { Count: > 0 } all ? new Rulings(Store, all, _materializer.Build(srcSet), _materializer.Build(targetSet)) : null;
        var closure = Closure(seeds, targetSet, decided != null ? decided.Needs : null);
        var changes = closure.Select(Store.GetChange).OrderBy(c => c.Time).ThenBy(c => c.Id).ToList();

        // Compose to see which incoming changes merely recreate symbols the target already has.
        var linked = new Dictionary<string, string>();
        if (changes.Count > 0)
        {
            var result = _materializer.Combine(targetSet.Union(closure));
            foreach (var c in changes)
            {
                var created = c.Ops.Count(o => o.Kind is OpKind.FileAdd or OpKind.UnitAdd);
                var writesMore = c.Ops.Any(o => o.Kind is OpKind.Rename or OpKind.Move or OpKind.UnitRemove or OpKind.FileRemove);
                if (created == 0 || writesMore) continue;
                var twins = result.TwinsOf(c, targetSet);
                if (twins.Count != created) continue;
                linked[c.Id] = string.Join(", ", twins.Values.Select(u => result.Units.TryGetValue(u, out var st)
                    ? (st.Kind == "file" ? st.Name : $"{st.Kind} {st.Name}") : u));
            }
        }
        var preview = new PullPreview(changes, seeds, from, into, linked);
        if (decided != null)
        {
            var because = new Dictionary<string, Decision>();
            foreach (var (on, by) in changes.SelectMany(decided.Required))
                if (closure.Contains(on) && !seeds.Contains(on) && changes.All(x => x.Deps.All(d => d.On != on || decided.LeftOut(x, d) != null))) because.TryAdd(on, by);
            preview = preview with
            {
                LeftOut = changes.SelectMany(x => x.Deps.Where(d => !targetSet.Contains(d.On) && !closure.Contains(d.On)).Select(d => (User: x, d.On, By: decided.LeftOut(x, d)))).Where(x => x.By != null)
                    .DistinctBy(x => x.On).Select(x => (x.User, Store.GetChange(x.On), x.By!)).ToList(),
                Decided = because,
                Disputed = decided.Disputed.Where(x => closure.Select(Store.GetChange).Any(y => y.Touches.Contains(x.No.From))).ToList(),
            };
        }
        if (dryRun || changes.Count == 0) return preview;

        if (AffectsHead(into)) EnsureClean();
        Mutate("pull", $"pull {(symbol != null ? $"'{symbol}'" : string.Join(",", changeIds!))} from {from} into {into}", () =>
        {
            var t = Store.GetFeature(into);
            t.Changes.AddRange(changes.Select(c => c.Id));
            t.Pulls.Add(new PullRecord { From = from, Symbol = symbol, Changes = changes.Select(c => c.Id).ToList(), Time = DateTimeOffset.UtcNow });
            _materializer.Build(FullSet(t));
            Store.SaveFeature(t);
            return 0;
        });
        return preview;
    }

    // ---- scoped undo: withdraw / revoke / supersede -------------------------------------------

    public sealed record WithdrawResult(List<string> Removed, List<string> NewOwners, List<string> StillCarriedBy, List<string> AdoptedBy);

    /// <summary>
    /// Removes changes from one feature only. Other features that pulled them keep them,
    /// and ownership passes to one of them.
    /// </summary>
    public WithdrawResult Withdraw(string idOrGroup, string? from = null, string? reason = null, bool withDependents = false)
    {
        using var _ = Lock("withdraw");
        from = from != null ? Existing(from) : Head;
        var f = Store.GetFeature(from);
        var ids = Store.ResolveChanges(idOrGroup).Where(f.Changes.Contains).ToList();
        if (ids.Count == 0) throw new CgException($"'{idOrGroup}' is not in feature '{from}'");
        var dependents = Dependents(ids, f.Changes, NeedsIn(FullSet(f)));
        if (dependents.Count > 0 && !withDependents)
            throw new CgException($"{dependents.Count} other change(s) in '{from}' depend on it: " +
                                  string.Join(", ", dependents.Select(d => $"{Ids.Short(d)} ({Store.GetChange(d).Summary})")) +
                                  ". Use --with-dependents to withdraw them too.");
        var removed = ids.Concat(dependents).ToList();
        if (AffectsHead(from)) EnsureClean();

        var result = Mutate("withdraw", $"withdraw {removed.Count} change(s) from {from}" + (reason != null ? $": {reason}" : ""), () =>
        {
            var feature = Store.GetFeature(from);
            feature.Changes.RemoveAll(removed.Contains);
            _materializer.Build(FullSet(feature));
            Store.SaveFeature(feature);

            // Forward undo through nesting: a sub-feature whose own work needs a withdrawn
            // change keeps it (it becomes the sub-feature's own change) instead of breaking.
            var adopted = new List<string>();
            foreach (var child in Descendants(from))
            {
                var set = FullSet(child);
                var needs = NeedsIn(set.Union(removed).ToHashSet());
                var missing = set.SelectMany(id => needs(Store.GetChange(id))).Where(d => removed.Contains(d) && !set.Contains(d)).Distinct().ToList();
                if (missing.Count == 0) continue;
                var keep = Closure(missing, set, x => needs(x).Where(removed.Contains));
                child.Changes.InsertRange(0, keep.Select(Store.GetChange).OrderBy(c => c.Time).Select(c => c.Id));
                Store.SaveFeature(child);
                adopted.Add($"{child.Name} kept {keep.Count}");
                Notify(child.Name, "adopted",
                    $"'{from}' withdrew {keep.Count} change(s) your work depends on; they are now part of '{child.Name}'" +
                    (reason != null ? $" ({reason})" : "."), null);
            }

            var status = Store.GetStatus();
            var newOwners = new List<string>();
            var carriers = new List<string>();
            foreach (var id in removed)
            {
                var change = Store.GetChange(id);
                var st = status.Changes.GetValueOrDefault(id) ?? new ChangeStatus();
                var owner = st.Owner ?? change.Origin;
                var holders = Store.AllFeatures().Where(x => x.Name != from && x.Changes.Contains(id)).Select(x => x.Name).ToList();
                carriers.AddRange(holders);
                if (owner == from && holders.Count > 0)
                {
                    st.Owner = holders[0];
                    status.Changes[id] = st;
                    newOwners.Add($"{Ids.Short(id)} -> {holders[0]}");
                    Notify(holders[0], "ownership",
                        $"You now own {Ids.Short(id)} ({change.Summary}); '{from}' withdrew it" + (reason != null ? $": {reason}" : "."), id);
                }
            }
            Store.SaveStatus(status);
            return new WithdrawResult(removed, newOwners, carriers.Distinct().ToList(), adopted);
        });
        return result;
    }

    public sealed record RevokeResult(List<string> Notified, List<string> InReleases);

    /// <summary>Marks a change as wrong. Holders keep it but are told why; nothing is removed silently.</summary>
    public RevokeResult Revoke(string id, string reason)
    {
        using var _ = Lock("revoke");
        var cid = Store.ResolveChanges(id).Single();
        return Mutate("revoke", $"revoke {Ids.Short(cid)}: {reason}", () =>
        {
            var status = Store.GetStatus();
            var st = status.Changes.GetValueOrDefault(cid) ?? new ChangeStatus();
            st.State = ChangeState.Revoked;
            st.Reason = reason;
            status.Changes[cid] = st;
            Store.SaveStatus(status);

            var notified = new List<string>();
            foreach (var f in Store.AllFeatures().Where(f => f.Changes.Contains(cid)))
            {
                Notify(f.Name, "revoked", RevokedText(cid, reason), cid);
                notified.Add(f.Name);
            }
            var releases = Store.AllReleases().Where(r => r.ChangeSet.Contains(cid)).Select(r => r.Name).ToList();
            return new RevokeResult(notified, releases);
        });
    }

    private string RevokedText(string id, string? reason) => $"{Ids.Short(id)} ({Store.GetChange(id).Summary}) was revoked: {reason}. You still have it; 'cg withdraw {Ids.Short(id)}' drops it.";

    private string SupersededText(string old, string by, string? reason)
        => $"{Ids.Short(old)} was superseded by {Ids.Short(by)}" + (!Store.HasChange(by) ? $": {reason}. The new one is not here yet."
            : $" ({Store.GetChange(by).Summary}): {reason}. Adopt it with 'cg pull {Store.AllFeatures().FirstOrDefault(f => f.Changes.Contains(by))?.Name ?? Store.GetChange(by).Origin} --change {Ids.Short(by)}'.");

    public List<string> Supersede(string oldId, string byId, string reason)
    {
        using var _ = Lock("supersede");
        var o = Store.ResolveChanges(oldId).Single();
        var n = Store.ResolveChanges(byId).Single();
        return Mutate("supersede", $"supersede {Ids.Short(o)} by {Ids.Short(n)}: {reason}", () =>
        {
            var status = Store.GetStatus();
            var st = status.Changes.GetValueOrDefault(o) ?? new ChangeStatus();
            st.State = ChangeState.Superseded;
            st.SupersededBy = n;
            st.Reason = reason;
            status.Changes[o] = st;
            Store.SaveStatus(status);
            var notified = new List<string>();
            foreach (var f in Store.AllFeatures().Where(f => f.Changes.Contains(o) && !f.Changes.Contains(n)))
            {
                Notify(f.Name, "superseded", SupersededText(o, n, reason), o);
                notified.Add(f.Name);
            }
            return notified;
        });
    }

    // ---- releases -----------------------------------------------------------------------------

    private ReleaseReport BuildRelease(string on, Dictionary<string, ReleasedFeature> features, IEnumerable<string> changeSet)
    {
        var snap = _materializer.Combine(changeSet);
        return new ReleaseReport(new Release
        {
            Name = "(trial)",
            On = on,
            Features = features,
            ChangeSet = snap.ChangeSet.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            Conflicts = snap.Conflicts,
            Adaptations = snap.Adaptations,
            Created = DateTimeOffset.UtcNow,
        }, snap);
    }

    /// <summary>
    /// Puts a release together without saving anything: everything the named one has, the features chosen, and the branches
    /// of the features those need, as they are now.
    /// </summary>
    /// <param name="features">Their paths. "/Pay@g9gdm9xtv" is /Pay as it was at that recording: with it, and nothing that came after.</param>
    /// <param name="on">The release to build on; the latest one if none is named.</param>
    /// <param name="changes">Recordings or changes to take without the rest of the feature they are in, by their ids.</param>
    /// <param name="with">Releases beside the line, such as a hotfix for an older one: what they have on top of what they share with it.</param>
    public ReleaseReport TrialRelease(IReadOnlyList<string> features, string? on = null, IReadOnlyList<string>? changes = null, IReadOnlyList<string>? with = null)
    {
        using var _ = KeepCode();
        var below = Store.GetRelease(on ?? LatestRelease());
        var had = below.ChangeSet.ToHashSet();
        var set = below.ChangeSet.ToHashSet();
        var notes = new List<string>();
        var pins = new Dictionary<string, Pin>(StringComparer.Ordinal);
        var chosen = new List<string>();
        foreach (var (name, pin) in features.Select(Chosen).DistinctBy(f => (f.Name, f.Pin?.Group)))
        {
            if (chosen.Contains(name)) throw new CgException($"'/{name}' is named twice, and not up to the same recording");
            chosen.Add(name);
            if (pin == null) continue;
            pins[name] = pin;
            if (Store.GetFeature(name).Changes.Count(c => had.Contains(c) && !pin.At.Changes.Contains(c)) is > 0 and var more)
                notes.Add($"{below.Name} has '/{name}' further than {Ids.Short(pin.Group)} already ({more} change(s)): that stays");
            foreach (var c in pin.Withdrawn.Take(3)) notes.Add($"'/{name}' had '{c.Intent.Split('\n')[0]}' ({c.Summary}) at {Ids.Short(pin.Group)}, which has been withdrawn since");
        }
        Feature Of(string name) => pins.TryGetValue(name, out var p) ? p.At : Store.GetFeature(name);
        foreach (var name in chosen) foreach (var level in pins.ContainsKey(name) ? [Of(name)] : Ancestry(Of(name))) set.UnionWith(level.Changes); // a sub-feature brings its parents

        var taken = new Dictionary<string, string>(StringComparer.Ordinal); // change → the release it is taken over from
        foreach (var name in with ?? [])
        {
            var line = Under(below);
            if (line.Contains(name)) throw new CgException($"{below.Name} {(name == below.Name ? "is" : "is built on")} {name} and has all of it already");
            var other = Store.GetRelease(name);
            var more = other.ChangeSet.Except(Store.GetRelease(Under(other).First(line.Contains)).ChangeSet).Where(c => !had.Contains(c)).ToList();
            if (more.Count == 0) notes.Add($"{below.Name} has all that {name} adds");
            foreach (var c in more) if (set.Add(c)) taken[c] = name;
        }

        var picked = new HashSet<string>(StringComparer.Ordinal);
        var parts = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var id in changes ?? [])
        {
            var found = Store.ResolveChanges(id);
            if (found.All(had.Contains)) throw new CgException($"{below.Name} has '{id}' ({Store.GetChange(found[0]).Intent.Split('\n')[0]}) already");
            foreach (var c in found.Where(c => !set.Contains(c)))
            {
                var owner = OwnerOf(c) ?? throw new CgException($"'{id}' is in no feature any more");
                if (pins.TryGetValue(owner, out var stop)) throw new CgException($"'/{owner}' got '{id}' after {Ids.Short(stop.Group)}, where it is to stop");
                (parts.TryGetValue(owner, out var some) ? some : parts[owner] = new HashSet<string>(StringComparer.Ordinal)).Add(c);
                picked.Add(c);
            }
        }
        set.UnionWith(picked);

        // Each feature's code is seen with what that feature has.
        var decided = new List<(HashSet<string> Set, Func<Change, IEnumerable<string>> Needs)>();
        if (InForce().Count > 0) foreach (var n in chosen.Concat(parts.Keys).Distinct()) { var whole = FullSet(Of(n)); decided.Add((whole, NeedsIn(whole))); }
        var plain = NeedsIn([]);
        var along = new Along(this, set, chosen, c => (decided.FirstOrDefault(d => d.Set.Contains(c.Id)).Needs ?? plain)(c), parts, pins);

        var all = chosen.ToDictionary(n => n, n => new ReleasedFeature { Commit = Of(n).Tip ?? "", Selected = true, UpTo = pins.GetValueOrDefault(n)?.Group });
        foreach (var a in along.Features) all[a.Name] = new ReleasedFeature { Commit = Store.GetFeature(a.Name).Tip ?? "", NeededBy = a.NeededBy };
        foreach (var g in picked.Concat(along.Taken).GroupBy(c => OwnerOf(c)!).Where(g => !all.ContainsKey(g.Key)))
            all[g.Key] = new ReleasedFeature { Commit = Store.GetFeature(g.Key).Tip ?? "", Selected = parts.ContainsKey(g.Key), NeededBy = parts.ContainsKey(g.Key) ? null : parts.Keys.ToList(), Changes = g.Order(StringComparer.Ordinal).ToList() };
        var report = BuildRelease(below.Name, all, along.Set);
        if (with is { Count: > 0 }) report.Release.With = with.Distinct().ToList();
        var warnings = notes.Concat(along.Notes).Distinct().ToList();
        foreach (var a in along.Features.Where(a => parts.ContainsKey(a.Name)))
            warnings.Add($"all of '/{a.Name}' comes along, and not only what you named: {string.Join(", ", a.NeededBy.Select(n => "'/" + n + "'"))} needs more of it. /{a.Name}@<recording> stops it at one");
        foreach (var from in along.Loose.Select(Store.GetChange).GroupBy(c => c.Origin))
            warnings.Add($"{from.Count()} change(s) of '/{from.Key}' come along, because what you chose builds on them: {string.Join(", ", from.Take(3).Select(c => c.Summary))}{(from.Count() > 3 ? ", ..." : "")}");

        // The release it builds on counts as well: a feature may be older than what that holds.
        var users = all.Keys.Concat(taken.Keys.Select(c => OwnerOf(c)).OfType<string>()).Distinct();
        var check = Check(users.ToDictionary(n => n, n => AsWritten(Of(n), along.Needs.GetValueOrDefault(n)?.Select(along.Within).ToList())), had, report.Snapshot);
        warnings.AddRange(along.UntestedNotes);
        warnings.AddRange(check.Breaks.Select(x => $"{x}  [{x.Id}]"));
        if (check.Accepted.Count > 0) warnings.Add($"{check.Accepted.Count} more that somebody has accepted: {string.Join(", ", check.Accepted.Take(5).Select(a => $"{a.Break.At} ({a.By.Author}: {a.By.Reason})"))}{(check.Accepted.Count > 5 ? ", ..." : "")}");
        foreach (var d in RulingsOn(report.Snapshot).Missing()) warnings.Add($"{d.FromName} needs {d.ToName}, which is not in it: {d.Author} decided so ({d.Reason})");
        var left = FixesLeftOut(below, report.Release.ChangeSet).ToList();
        warnings.AddRange(left.Select(l => l.ToString()));
        // Not of what was to stop somewhere, or was picked: more of those was not meant.
        var waiting = WaitingFor(all.Where(f => f.Value.UpTo == null && f.Value.Changes == null).Select(f => f.Key));
        warnings.AddRange(waiting.Select(w => w.ToString()));
        if (check.Skipped != null) warnings.Add(check.Skipped);
        warnings.AddRange(along.Doubts.Distinct());   // there can be many, and what is certain comes first
        var extra = along.Taken.ToHashSet();
        return report with
        {
            Warnings = warnings, Marked = Marked(along.Set.Except(had)).ToList(), Behind = below.Name == LatestRelease() ? BehindIn(report.Release.ChangeSet.ToHashSet(), pins.Keys) : [],
            Pinned = pins.Values.Select(p => new PinnedWork(p.At.Name, p.Group, p.Intent, p.Later)).ToList(), Along = along.Features, Loose = along.Loose, Untested = TestsWithout(along, report.Snapshot), LeftOut = left, Waiting = waiting,
            Updated = along.Features.Select(a => a.Name).Where(n => Store.GetFeature(n).Changes.Any(had.Contains)).ToList(),
            Without = below.Name == LatestRelease() ? [] : Lacks(Store.GetRelease(LatestRelease()).ChangeSet, report.Release.ChangeSet),
            Added = report.Release.ChangeSet.Where(c => !had.Contains(c)).Select(Store.GetChange).GroupBy(c => (Feature: OwnerOf(c.Id) ?? c.Origin, From: taken.GetValueOrDefault(c.Id)))
                .OrderBy(g => g.Key.From, StringComparer.Ordinal).ThenBy(g => !all.GetValueOrDefault(g.Key.Feature)?.Selected ?? true).ThenBy(g => g.Key.Feature, StringComparer.Ordinal)
                .Select(g => new AddedWork(g.Key.Feature, g.Key.From, g.GroupBy(c => c.Group).Select(r => r.OrderBy(c => c.Time).ToList()).OrderBy(r => r[0].Time)
                    .Select(r => new AddedRecording(r[0].Group, r[0].Intent.Split('\n')[0], r[0].Author, r[0].Time, r.Count, r.All(c => extra.Contains(c.Id)))).ToList())).ToList(),
        };
    }

    private List<BehindWork> BehindIn(HashSet<string> set, IEnumerable<string> besides)
    {
        var behind = new List<BehindWork>();
        foreach (var f in Store.AllFeatures().Where(f => !besides.Contains(f.Name) && f.Changes.Any(set.Contains) && !f.Changes.All(set.Contains)).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            // What it has pulled is the work of another one.
            var own = f.Changes.Where(c => OwnerOf(c) == f.Name).Select(Store.GetChange).ToLookup(c => set.Contains(c.Id));
            if (own[true].MaxBy(c => c.Time) is not { } last || !own[false].Any()) continue;
            behind.Add(new BehindWork(f.Name, last.Group, last.Intent.Split('\n')[0], own[false].Select(c => c.Group).Distinct().Count(), own[false].All(c => c.Time >= last.Time)));
        }
        return behind;
    }

    /// <summary>The features whose work is in one set and not in another; "part of" where some of it is in both.</summary>
    private List<string> Lacks(IEnumerable<string> set, IEnumerable<string> other)
    {
        var there = other.ToHashSet();
        return set.Where(c => !there.Contains(c)).Select(Store.GetChange).GroupBy(c => OwnerOf(c.Id) ?? c.Origin).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (there.Any(c => Store.GetChange(c).Origin == g.First().Origin) ? "part of /" : "/") + g.Key).ToList();
    }

    /// <summary>The releases that one stands on, itself first.</summary>
    private List<string> Under(Release r)
    {
        var line = new List<string> { r.Name };
        while (r.On != null && Store.HasRelease(r.On) && !line.Contains(r.On)) line.Add((r = Store.GetRelease(r.On)).Name);
        return line;
    }

    /// <summary>
    /// A fix that went out on top of an older release is in none of the later ones by itself. Every release on that one or a
    /// later one is told of it until it has it, or has something that supersedes it.
    /// What started fresh is no fix, and is only told to the next one.
    /// </summary>
    private IEnumerable<MissingFix> FixesLeftOut(Release below, IReadOnlyList<string> set)
    {
        var status = Store.GetStatus().Changes;
        var (line, main) = (Under(below), Under(Store.GetRelease(LatestRelease())));
        var beside = Store.AllReleases().Where(r => !line.Contains(r.Name) && !main.Contains(r.Name)
            && Under(r).First(u => line.Contains(u) || main.Contains(u)) is var root && line.Contains(root) && (root != line[^1] || below.Name == main[0] && r.Created > below.Created)).ToList();
        foreach (var r in beside.Where(r => beside.All(o => o == r || !Under(o).Contains(r.Name))))
        {
            var from = Under(r).First(line.Contains);
            bool Over(string c) => status.GetValueOrDefault(c) is { } s && (s.State == ChangeState.Revoked || s.State == ChangeState.Superseded && s.SupersededBy is { } by && set.Contains(by));
            if (Lacks(r.ChangeSet.Except(Store.GetRelease(from).ChangeSet).Where(c => !Over(c)), set) is { Count: > 0 } left) yield return new MissingFix(r.Name, from, left);
        }
    }

    /// <param name="on">The release to build on; the latest one if none is named.</param>
    /// <param name="latest">Makes it the latest one also when it does not build on the one that was.</param>
    /// <param name="after">The commits of other releases that its own is to follow as well, so that a branch which is there can go on to it.</param>
    public ReleaseReport ReleaseCreate(string name, IReadOnlyList<string> features, string? on = null, bool allowConflicts = false, bool latest = false, IReadOnlyList<string>? changes = null, IReadOnlyList<string>? with = null, IReadOnlyList<string>? after = null)
    {
        using var _ = Lock("release create");
        if (Store.HasRelease(name)) throw new CgException($"Release '{name}' already exists");
        if (Git.TagIds().ContainsKey(name)) throw new CgException($"There is a git tag '{name}' already");
        if (!GitRepo.IsBranchName(name)) throw new CgException($"git does not take '{name}' as the name of a tag");
        var report = TrialRelease(features, on, changes, with);
        if (report.Release.Conflicts.Count > 0 && !allowConflicts)
            throw new CgException($"Release would contain {report.Release.Conflicts.Count} conflict(s): " +
                                  string.Join("; ", report.Release.Conflicts.Select(c => $"{c.Path} {c.Name} ({Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)})")) +
                                  ". Resolve them in a feature that has both sides (pull one into the other, edit, record).");
        var r = report.Release;
        r.Name = name;
        var last = Store.GetRelease(LatestRelease());
        r.Latest = latest && r.On != last.Name;
        Mutate("release create", $"release {name} = {r.On} + {string.Join(", ", (r.With ?? []).Concat(r.Features.Where(f => f.Value.Selected).Select(f => (f.Value.Changes != null ? "part of " : "") + f.Key + (f.Value.UpTo != null ? "@" + Ids.Short(f.Value.UpTo) : ""))))}", () =>
        {
            var below = Store.GetRelease(r.On!).Commit;
            var time = NextTime();
            // It follows the release it builds on. The features are named, not merged: a later release may leave one out, and
            // nobody's branch loses its code by that. What takes the place of the latest one follows that, too, so that
            // whoever follows the branch only ever goes forward.
            r.Commit = Git.WriteCommit(TreeOf(report), new[] { below }.Concat((r.With ?? []).Select(w => Store.GetRelease(w).Commit)).Concat(r.Latest ? [last.Commit] : [])
                .Concat((after ?? []).Where(c => Store.AllReleases().Any(x => x.Commit == c))).Distinct().ToList(), ReleaseMessage(r, false), CommitAuthor, time);
            r.Tag = Git.WriteTag(name, r.Commit, ReleaseMessage(r, true, report.Loose), time);
            r.Created = time.ToUniversalTime();
            Store.SaveCommit(r.Commit, new KnownCommit { Base = name });
            Store.SaveRelease(r);
            // What its features need was looked up again for it: others may have got what they use after they were recorded.
            foreach (var f in r.Features.Where(f => f.Value.UpTo == null).Select(f => Store.GetFeature(f.Key)).Where(f => !f.Remote))
                if (ReachOf(f).Needs is var now && Json.Serialize(now) != Json.Serialize(f.Needs)) { f.Needs = now; Store.SaveFeature(f); }
            return 0;
        });
        return report;
    }

    /// <summary>
    /// A commit, on no branch, with just the files a release would have, but for the tests that cannot be built with it: to
    /// build and try it before it is made. The same files give the same commit.
    /// </summary>
    public string TrialCommit(ReleaseReport report)
    {
        using var _ = Lock("release trial");
        var below = Store.GetRelease(report.Release.On!).Commit;
        return Git.WriteCommit(TreeOf(report, report.Untested), [below], "Features together, to be built before they are released", Git.Commit(below));
    }

    private string TreeOf(ReleaseReport report, IReadOnlyList<string>? without = null)
        => TreeOf(report.Snapshot, report.Release.Features.Values.Select(f => f.Commit).Where(c => c.Length > 0).Prepend(Store.GetRelease(report.Release.On!).Commit).ToList(), without);

    /// <summary>Takes a release back that nobody has yet, and nothing here builds on. Its name is free again.</summary>
    public void ReleaseDelete(string name)
    {
        using var _ = Lock("release delete");
        var release = Store.GetRelease(name);
        if (release.On == null) throw new CgException($"{name} is where ChangeGraph's history starts");
        if (Store.AllReleases().FirstOrDefault(r => r.On == name || r.With?.Contains(name) == true) is { } above) throw new CgException($"{above.Name} builds on {name}");
        if (Store.AllFeatures().FirstOrDefault(f => f.BaseRelease == name) is { } user) throw new CgException($"/{user.Name} builds on {name}");
        Mutate("release delete", $"take back release {name}", () =>
        {
            Store.DeleteRelease(name);
            return 0;
        });
    }

    public void Export(string release, string directory)
    {
        var r = Store.GetRelease(release);
        Git.Export(r.Commit, directory);
    }

    // ---- notices --------------------------------------------------------------------------------

    public List<Notice> Notices(string? feature = null, bool acknowledge = false)
    {
        using IDisposable? busy = acknowledge ? Lock("notices") : null;
        var name = feature != null ? Existing(feature) : Head;
        var f = Store.GetFeature(name);
        var list = f.Notices.Where(n => !n.Read).ToList();
        if (acknowledge && list.Count > 0)
            Mutate("notices ack", $"acknowledge {list.Count} notice(s) in {name}", () =>
            {
                foreach (var n in f.Notices) n.Read = true;
                Store.SaveFeature(f);
                return 0;
            });
        return list;
    }

    // ---- operation log ----------------------------------------------------------------------------

    /// <summary>Puts features, releases, status and the current feature back as they were right after an operation. Branches and tags follow.</summary>
    public void OpRestore(string opId)
    {
        using var _ = Lock("op restore");
        var op = Store.GetOperation(opId);
        EnsureClean();
        ForgetShared(Store.Operations().TakeWhile(o => o.Id != op.Id));
        var target = new Dictionary<string, string>(op.After);
        if (!target.ContainsKey("head") && Store.CaptureRefs().TryGetValue("head", out var current)) target["head"] = current;
        Mutate("op restore", $"restore to after {op.Id} ({op.Command})", () =>
        {
            Store.RestoreRefs(target);
            return 0;
        });
    }

    /// <summary>Undoes the most recent operation (which is itself recorded, so it can be undone).</summary>
    public Operation Undo()
    {
        using var _ = Lock("op undo");
        var op = Store.Operations().FirstOrDefault() ?? throw new CgException("Nothing to undo");
        // Before the first look at git's branches there was nothing to go back to. No feature may have been the current one at the time.
        if (op.Command == "init" || !op.Before.ContainsKey("head") && (op.After.ContainsKey("head") || !op.Before.Keys.Any(k => k.StartsWith("features/", StringComparison.Ordinal)))) throw new CgException("Nothing to undo");
        EnsureClean();
        Mutate("undo", $"undo {op.Id} ({op.Command}: {op.Description})", () =>
        {
            Store.RestoreRefs(op.Before);
            return 0;
        });
        ForgetShared([op]);
        return op;
    }

    /// <summary>
    /// Reverses one earlier operation while keeping everything done after it: each feature's
    /// change set gets the inverse of that operation's set difference.
    /// </summary>
    public List<string> OpRevert(string opId)
    {
        using var _ = Lock("op revert");
        var op = Store.GetOperation(opId);
        EnsureClean();
        var notes = new List<string>();
        Mutate("op revert", $"revert {op.Id} ({op.Command}: {op.Description})", () =>
        {
            Feature? Load(Dictionary<string, string> refs, string name)
                => refs.TryGetValue($"features/{name}.json", out var h) ? Json.Deserialize<Feature>(Store.Objects.Get(h)) : null;

            var names = op.Before.Keys.Concat(op.After.Keys)
                .Where(k => k.StartsWith("features/", StringComparison.Ordinal))
                .Select(k => k["features/".Length..^".json".Length]).Distinct().ToList();
            var touched = new List<Feature>();
            foreach (var name in names)
            {
                var b = Load(op.Before, name);
                var a = Load(op.After, name);
                var cur = Store.HasFeature(name) ? Store.GetFeature(name) : null;
                if (b == null && a != null && cur != null)
                {
                    if (name == Head) throw new CgException($"Cannot revert the creation of the current feature '{name}'");
                    Store.DeleteFeatureFile(name);
                    notes.Add($"deleted feature {name}");
                    continue;
                }
                if (b != null && a == null && cur == null)
                {
                    Store.SaveFeature(b);
                    notes.Add($"restored feature {name}");
                    continue;
                }
                if (b == null || a == null || cur == null) continue;
                var added = a.Changes.Except(b.Changes).ToHashSet();
                var removed = b.Changes.Except(a.Changes).ToList();
                var next = cur.Changes.Where(c => !added.Contains(c)).ToList();
                next.AddRange(removed.Where(r => !next.Contains(r)));
                if (a.BaseRelease != b.BaseRelease && cur.BaseRelease == a.BaseRelease) cur.BaseRelease = b.BaseRelease;
                var addedPulls = a.Pulls.Select(p => p.Time).Except(b.Pulls.Select(p => p.Time)).ToHashSet();
                cur.Pulls.RemoveAll(p => addedPulls.Contains(p.Time));
                var addedNeeds = a.Needs.Select(n => n.On).Except(b.Needs.Select(n => n.On)).ToHashSet();
                cur.Needs.RemoveAll(n => addedNeeds.Contains(n.On));
                cur.Needs.AddRange(b.Needs.Where(n => a.Needs.All(x => x.On != n.On) && cur.Needs.All(x => x.On != n.On)));
                if (addedNeeds.Count > 0 || b.Needs.Any(n => a.Needs.All(x => x.On != n.On))) notes.Add($"{name}: dependencies as before");
                if (added.Count + removed.Count > 0)
                    notes.Add($"{name}: -{added.Count} +{removed.Count} change(s)");
                cur.Changes = next;
                touched.Add(cur);
            }

            foreach (var f in touched) StillWhole(f, FullSet(Store.GetFeature(f.Name)), $"Reverting would break '{f.Name}': later changes depend on it");
            foreach (var f in touched) Store.SaveFeature(f);

            foreach (var key in op.After.Keys.Where(k => k.StartsWith("releases/", StringComparison.Ordinal) && !op.Before.ContainsKey(k)))
            {
                var release = key["releases/".Length..^".json".Length];
                if (Store.HasRelease(release)) { Store.DeleteRelease(release); notes.Add($"deleted {key}"); }
            }
            StatusTable Marks(Dictionary<string, string> refs) => refs.TryGetValue("status.json", out var h) ? Json.Deserialize<StatusTable>(Store.Objects.Get(h)) : new();
            var (then, thereafter, status) = (Marks(op.Before), Marks(op.After), Store.GetStatus());
            static string Said(StatusTable t, string id) => t.Changes.TryGetValue(id, out var s) ? Json.Serialize(s) : "";
            foreach (var id in then.Changes.Keys.Union(thereafter.Changes.Keys).Where(id => Said(then, id) != Said(thereafter, id) && Said(status, id) == Said(thereafter, id)).ToList())
            {
                if (then.Changes.TryGetValue(id, out var was)) status.Changes[id] = was; else status.Changes.Remove(id);
                notes.Add($"{Ids.Short(id)}: marked as before");
            }
            Store.SaveStatus(status);
            // Others may know of a decision by now: it is taken back by another one.
            DecisionTable Known(Dictionary<string, string> refs) => refs.TryGetValue("decisions.json", out var h) ? Json.Deserialize<DecisionTable>(Store.Objects.Get(h)) : new();
            foreach (var d in Known(op.After).Known.Except(Known(op.Before).Known).Select(id => InForce().FirstOrDefault(d => d.Id == id)).OfType<Decision>())
            {
                var back = Finish(Undone(d), $"{op.Command} was reverted", null);
                Store.SaveDecision(back);
                var table = Store.GetDecisions();
                table.Known.Add(back.Id);
                Store.SaveDecisions(table);
                notes.Add(Say(back));
            }
            if (op.Before.TryGetValue("head", out var hb) && op.After.TryGetValue("head", out var ha) && hb != ha
                && Store.Head == Store.Objects.Get(ha).Trim())
                Store.SetHead(Store.Objects.Get(hb).Trim());
            return 0;
        });
        ForgetShared([op]);
        return notes;
    }
}
