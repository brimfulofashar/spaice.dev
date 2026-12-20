using System.Text;
using ChangeGraph.Model;
using ChangeGraph.Remote;
using ChangeGraph.Storage;
using ChangeGraph.Syntax;
using ChangeGraph.Text;

namespace ChangeGraph.Engine;

public sealed record SyncReport(string Remote, List<string> Lines, bool Changed);
public sealed record PublishResult(string Commit, string Branch, string? Tag, List<string> Lines, bool Pushed);
public sealed record ImportResult(string Feature, List<Change> Changes, List<string> Lines);

/// <summary>
/// Sharing through git. A remote is any git repository (GitHub, or a bare folder):
///   cg-data        the shared ChangeGraph data: changes, objects, features, releases, status
///                  (a branch with no history in common with main)
///   main           one commit per published release, tagged with the release name
///   cg/&lt;feature&gt;  generated branches with a feature's files, for CI and pull requests
/// ChangeGraph talks to it with the user's git, through a bare repository of its own under
/// .cg/remotes/, so the user's checkout (if any) is never touched.
/// </summary>
public sealed partial class Repository
{
    /// <summary>Where the shared data lives on a remote: the cg-data branch.</summary>
    public const string DataBranch = "cg-data";
    public const string DataRef = "refs/heads/" + DataBranch;

    /// <summary>Where a short-lived version kept it (a hidden ref). Read, then moved back to the branch.</summary>
    public const string LegacyDataRef = "refs/cg/data";

    private const string TrackingRef = "refs/remotes/cg-data";

    // ---- remotes ---------------------------------------------------------------------------------

    public RemoteInfo RemoteAdd(string name, string url)
    {
        if (!GitRepo.ValidRefName("refs/remotes/" + name) || name.Contains('/'))
            throw new CgException($"'{name}' is not a valid remote name");
        if (Store.HasRemote(name)) throw new CgException($"Remote '{name}' already exists");
        var info = new RemoteInfo { Name = name, Url = url };
        Mutate("remote add", $"add remote {name} = {url}", () => { Store.SaveRemote(info); return 0; });
        return info;
    }

    public void RemoteRemove(string name)
    {
        if (!Store.HasRemote(name)) throw new CgException($"Unknown remote '{name}'");
        Mutate("remote remove", $"remove remote {name}", () => { Store.DeleteRemote(name); return 0; });
    }

    public List<RemoteInfo> Remotes() => Store.AllRemotes().ToList();

    private RemoteInfo ResolveRemote(string? name)
    {
        if (name != null) return Store.GetRemote(name);
        var all = Store.AllRemotes().ToList();
        if (all.Count == 1) return all[0];
        if (all.Any(r => r.Name == "origin")) return Store.GetRemote("origin");
        throw new CgException(all.Count == 0
            ? "No remote: add one with 'cg remote add origin <url>'"
            : "Several remotes: say which one (" + string.Join(", ", all.Select(r => r.Name)) + ")");
    }

    private GitRepo OpenGit(RemoteInfo info) => GitRepo.Open(Store.RemoteGitDir(info.Name));

    private string Ident(GitRepo git) => git.Ident(DefaultAuthor);

    // ---- clone -------------------------------------------------------------------------------------

    /// <summary>Creates a repository in <paramref name="dir"/> from a remote's shared data.</summary>
    public static Repository Clone(string url, string dir, string remote = "origin", LanguageRegistry? languages = null)
    {
        var root = Path.GetFullPath(dir);
        if (Directory.Exists(Path.Combine(root, RepoStore.DirName))) throw new CgException($"{root} is already a ChangeGraph repository");
        Directory.CreateDirectory(root);
        var store = new RepoStore(root);
        store.Initialise();
        var repo = new Repository(store, languages ?? LanguageRegistry.Default);
        try
        {
            repo.RemoteAdd(remote, url);
            repo.Fetch(remote);
            var features = store.AllFeatures().ToList();
            if (features.Count == 0)
                throw new CgException($"{url} has no ChangeGraph data (no {DataBranch} branch). To share this repository from " +
                                      "another one, run 'cg remote add origin <url>' and 'cg remote push' there.");
            var head = features.Any(f => f.Name == "main") ? "main" : features.First(f => f.Parent == null).Name;
            store.SetHead(head);
            repo.WriteWorkdir(repo.SnapshotOf(head), head);
            repo.MarkBinariesRecorded();
            return repo;
        }
        catch
        {
            try { Directory.Delete(Path.Combine(root, RepoStore.DirName), recursive: true); } catch { /* best effort */ }
            throw;
        }
    }

    // ---- fetch -------------------------------------------------------------------------------------

    /// <summary>Gets teammates' changes, features, releases and status, and merges them in.</summary>
    public SyncReport Fetch(string? remote = null) => FetchCore(ResolveRemote(remote), "fetch");

    private SyncReport FetchCore(RemoteInfo info, string command)
    {
        var git = OpenGit(info);
        var refs = git.LsRemote(info.Url);
        var source = refs.ContainsKey(DataRef) ? DataRef : refs.ContainsKey(LegacyDataRef) ? LegacyDataRef : null;
        var remoteCommit = source != null ? refs[source] : null;
        if (source != null) git.Fetch(info.Url, $"+{source}:{TrackingRef}");
        return MergeRemote(info, git, remoteCommit, command);
    }

    private SyncReport MergeRemote(RemoteInfo info, GitRepo git, string? remoteCommit, string command)
    {
        var lines = new List<string>();
        if (remoteCommit == null)
        {
            lines.Add(info.Synced == null ? $"{info.Name} has no shared data yet." : $"{info.Name} no longer has a {DataBranch} branch; nothing fetched.");
            return new SyncReport(info.Name, lines, false);
        }
        if (remoteCommit == info.Synced) return new SyncReport(info.Name, new List<string> { "Already up to date." }, false);

        var remoteTree = git.LsTree(remoteCommit);
        CopyImmutable(git, remoteTree);

        var r = ReadState(git, remoteTree);
        var b = info.Synced != null && git.RevParse(info.Synced) != null ? ReadState(git, git.LsTree(info.Synced)) : SharedState.Empty;
        var l = LocalState();

        if (info.Synced == null && l.Releases.TryGetValue("r0", out var ours) && r.Releases.TryGetValue("r0", out var theirs)
            && !SharedMerge.SameRelease(ours, theirs))
            throw new CgException($"This repository and {info.Name} were started separately (their r0 releases differ), so they " +
                                  $"cannot be combined. Start from the shared one instead: cg remote clone {info.Url}");

        string? head = Store.HasHead ? Head : null;
        var merged = SharedMerge.Merge(b, l, r, head);
        lines.AddRange(merged.Lines);

        // Unrecorded edits must not be overwritten when what the current feature sees changes.
        var headChanged = false;
        if (head != null)
        {
            var before = FullSetIn(head, l);
            var after = FullSetIn(head, merged.Result);
            headChanged = !before.SetEquals(after);
            if (headChanged && DirtyFiles().Count > 0)
                throw new CgException($"The {command} brings changes into '/{head}', but the working directory has unrecorded edits. " +
                                      "Record them (cg record) or discard them (cg discard) first.");
        }

        Mutate(command, $"merge {info.Name} data {remoteCommit[..9]}", () =>
        {
            foreach (var (old, renamed) in merged.RenamedReleases)
            {
                Store.RenameRelease(old, renamed);
            }
            foreach (var (name, rel) in merged.Result.Releases)
                if (!Store.HasRelease(name) || !SharedMerge.SameRelease(Store.GetRelease(name), rel))
                    Store.SaveRelease(rel);
            foreach (var name in l.Features.Keys.Where(n => !merged.Result.Features.ContainsKey(n)))
                Store.DeleteFeatureFile(name);
            foreach (var (name, f) in merged.Result.Features)
                if (!l.Features.TryGetValue(name, out var old) || Json.Serialize(old) != Json.Serialize(f))
                    Store.SaveFeature(f);
            Store.SaveStatus(merged.Result.Status);
            var fresh = Store.GetRemote(info.Name);
            fresh.Synced = remoteCommit;
            Store.SaveRemote(fresh);
            return 0;
        });
        if (headChanged) WriteWorkdir(SnapshotOf(head!), head!);
        if (lines.Count == 0) lines.Add("Up to date (nothing new for you).");
        return new SyncReport(info.Name, lines, true);
    }

    /// <summary>Copies changes and objects the remote has and we do not (they never change).</summary>
    private void CopyImmutable(GitRepo git, List<GitEntry> tree)
    {
        var wanted = new List<(GitEntry Entry, string Kind, string Id)>();
        var localOps = new Lazy<HashSet<string>>(() => Store.AllOperations().Select(o => o.Id).ToHashSet());
        foreach (var e in tree)
        {
            if (e.Path.StartsWith("changes/", StringComparison.Ordinal) && e.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                var id = e.Path["changes/".Length..^".json".Length];
                if (!Store.HasChange(id)) wanted.Add((e, "change", id));
            }
            else if (e.Path.StartsWith("objects/", StringComparison.Ordinal))
            {
                var hash = e.Path["objects/".Length..].Replace("/", "");
                if (!Store.Objects.Has(hash)) wanted.Add((e, "object", hash));
            }
            else if (e.Path.StartsWith("oplog/", StringComparison.Ordinal) && e.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(e.Path);
                if (!Store.HasTeamOperation(id) && !localOps.Value.Contains(id)) wanted.Add((e, "op", id));
            }
        }
        var blobs = git.ReadBlobs(wanted.Select(w => w.Entry.Sha));
        // Objects first: a change is only usable once its texts are there.
        foreach (var w in wanted.Where(w => w.Kind == "object")) Store.Objects.PutRaw(w.Id, blobs[w.Entry.Sha]);
        foreach (var w in wanted.Where(w => w.Kind == "change")) Store.SaveChangeFile(w.Id, blobs[w.Entry.Sha]);
        foreach (var w in wanted.Where(w => w.Kind == "op")) Store.SaveTeamOperationFile(w.Id, blobs[w.Entry.Sha]);
    }

    private static SharedState ReadState(GitRepo git, List<GitEntry> tree)
    {
        var s = new SharedState();
        var wanted = tree.Where(e => e.Path == "status.json"
                                     || (e.Path.StartsWith("features/", StringComparison.Ordinal) && e.Path.EndsWith(".json", StringComparison.Ordinal))
                                     || (e.Path.StartsWith("releases/", StringComparison.Ordinal) && e.Path.EndsWith(".json", StringComparison.Ordinal)))
            .ToList();
        var blobs = git.ReadBlobs(wanted.Select(e => e.Sha));
        foreach (var e in wanted)
        {
            var json = Encoding.UTF8.GetString(blobs[e.Sha]);
            if (e.Path == "status.json") s.Status = Json.Deserialize<StatusTable>(json);
            else if (e.Path.StartsWith("features/", StringComparison.Ordinal))
            {
                var f = Json.Deserialize<Feature>(json);
                s.Features[f.Name] = f;
            }
            else
            {
                var r = Json.Deserialize<Release>(json);
                s.Releases[r.Name] = r;
            }
        }
        return s;
    }

    private SharedState LocalState()
    {
        var s = new SharedState { Status = Store.GetStatus() };
        foreach (var f in Store.AllFeatures()) s.Features[f.Name] = f;
        foreach (var r in Store.AllReleases()) s.Releases[r.Name] = r;
        return s;
    }

    private static HashSet<string> FullSetIn(string feature, SharedState s)
    {
        if (!s.Features.TryGetValue(feature, out var f)) return new HashSet<string>();
        HashSet<string> set;
        if (f.Parent != null) set = FullSetIn(f.Parent, s);
        else set = f.BaseRelease != null && s.Releases.TryGetValue(f.BaseRelease, out var rel) ? rel.ChangeSet.ToHashSet() : new HashSet<string>();
        set.UnionWith(f.Changes);
        return set;
    }

    // ---- push ----------------------------------------------------------------------------------------

    /// <summary>
    /// Merges the remote's data in (like fetch), then sends the result to its data ref.
    /// If someone pushed in between, it merges again and retries. Then it updates the feature
    /// branches this user publishes.
    /// </summary>
    public SyncReport Push(string? remote = null)
    {
        var info = ResolveRemote(remote);
        var lines = new List<string>();
        var changed = PublishFirstIfEmpty(info, lines);
        for (var attempt = 0; ; attempt++)
        {
            var fetched = FetchCore(info, "push");
            lines.AddRange(fetched.Lines.Where(l => l is not ("Already up to date." or "Up to date (nothing new for you).")
                                                    && !l.EndsWith("has no shared data yet.", StringComparison.Ordinal)));
            info = Store.GetRemote(info.Name);
            var git = OpenGit(info);
            var files = ExportShared();
            var parents = info.Synced != null ? new[] { info.Synced } : Array.Empty<string>();
            var sent = Summarise(git, info.Synced, files);
            var commit = git.CommitFiles(files, parents, PushMessage(git, info.Synced, sent), Ident(git), DateTimeOffset.UtcNow);

            // A remote holding the data at the hidden ref refs/cg/data: move it back to the branch.
            var refsNow = git.LsRemote(info.Url);
            var moveLegacy = refsNow.ContainsKey(LegacyDataRef);
            var unchanged = info.Synced != null && git.TreeOf(commit) == git.TreeOf(info.Synced);
            if (unchanged && moveLegacy) commit = info.Synced!; // nothing new, but the old branch still has to go
            else if (unchanged)
            {
                lines.Add("Nothing to push: the remote has everything.");
                break;
            }
            var specs = new List<string> { $"{commit}:{DataRef}" };
            if (moveLegacy) specs.Add(":" + LegacyDataRef);
            var result = git.Push(info.Url, specs.ToArray());
            if (result.Ok)
            {
                if (moveLegacy)
                    lines.Add($"Moved ChangeGraph's data from {LegacyDataRef} to the {DataBranch} branch.");
                var name = info.Name;
                Mutate("push", $"push to {name}: {sent}", () =>
                {
                    var fresh = Store.GetRemote(name);
                    fresh.Synced = commit;
                    Store.SaveRemote(fresh);
                    return 0;
                });
                lines.Add($"Pushed to {info.Name}: {sent}.");
                changed = true;
                break;
            }
            if (attempt >= 4) throw new CgException($"{info.Name} keeps changing while pushing; try again. ({result.Message})");
        }

        // Branches of deleted features.
        var retired = Store.GetRemote(info.Name).Retired;
        if (retired.Count > 0)
        {
            var git = OpenGit(info);
            var heads = git.LsRemote(info.Url);
            var present = retired.Where(b => heads.ContainsKey("refs/heads/" + b)).ToList();
            var removed = present.Count == 0 || git.Push(info.Url, present.Select(b => ":refs/heads/" + b).ToArray()).Ok;
            if (removed)
            {
                if (present.Count > 0) lines.Add($"Removed {string.Join(", ", present)} (deleted feature{(present.Count > 1 ? "s" : "")}).");
                var name = info.Name;
                Mutate("push", $"remove branches of deleted features on {name}", () =>
                {
                    var fresh = Store.GetRemote(name);
                    fresh.Retired.Clear();
                    Store.SaveRemote(fresh);
                    return 0;
                });
            }
            else lines.Add($"Could not remove {string.Join(", ", present)}; the next push tries again.");
        }

        foreach (var feature in Store.GetRemote(info.Name).Published.ToList())
        {
            if (!Store.HasFeature(feature)) continue;
            try
            {
                var p = FeaturePublish("/" + feature, info.Name, allowConflicts: false, remember: false);
                if (p.Pushed) lines.Add($"Updated {p.Branch}.");
            }
            catch (CgException e)
            {
                lines.Add($"Not updated cg branch for /{feature}: {e.Message}");
            }
        }
        return new SyncReport(info.Name, lines, changed);
    }

    /// <summary>
    /// GitHub makes the first branch pushed to a repository its default branch. So that this is
    /// main with the code, not cg-data or a cg/&lt;feature&gt; branch, the first push or feature publish
    /// to a remote with no branches publishes the newest release to main first. On a remote whose
    /// default branch is cg-data, it says how to fix that.
    /// </summary>
    private bool PublishFirstIfEmpty(RemoteInfo info, List<string> lines, string branch = "main")
    {
        var git = OpenGit(info);
        var refs = git.LsRemote(info.Url);
        if (refs.Keys.Any(k => k.StartsWith("refs/heads/", StringComparison.Ordinal)))
        {
            if (git.DefaultBranch(info.Url) == DataBranch)
                lines.Add($"warning: {info.Name}'s default branch is {DataBranch}, so people who open or clone it see ChangeGraph's " +
                          $"data instead of the code. Publish a release (cg release publish <name>) and make {branch} the default " +
                          "branch (on GitHub: Settings > General > Default branch).");
            return false;
        }
        var newest = Store.AllReleases().OrderBy(r => r.Created).LastOrDefault();
        if (newest == null) return false;
        try
        {
            var published = ReleasePublish(newest.Name, info.Name, branch);
            lines.Add($"{info.Name} had no branches, so release {newest.Name} went to {branch} first: the first branch pushed " +
                      "becomes the default (on GitHub), and that should be the code.");
            lines.AddRange(published.Lines);
            return published.Pushed;
        }
        catch (CgException e)
        {
            lines.Add($"warning: {info.Name} has no branches and release {newest.Name} could not go to {branch} first ({e.Message}). " +
                      $"Publish a release before any feature, so that {branch} becomes the default branch.");
            return false;
        }
    }

    private const string DataReadme = """
        # ChangeGraph data

        This branch holds a ChangeGraph repository's shared data: every change, the features (each a
        set of changes), the releases and the status of changes. It is written by `cg remote push` and read
        by `cg remote fetch` and `cg remote clone`; do not edit it by hand. The code itself is on the release branch
        (one commit per published release) and on the cg/<feature> branches.

          changes/<id>.json         immutable changes
          objects/<ab>/<rest>       texts the changes and releases refer to (zlib, named by SHA-256)
          features/<name>.json      features
          releases/<name>.json      releases
          status.json               revoked and superseded changes, imported git commits
          oplog/<person>/<id>.json  each person's operation log (all but fetches and pushes), with the
                                    states it records, so cg op restore / revert work from any computer

        """;

    /// <summary>The data tree for the local repository.</summary>
    private Dictionary<string, GitFile> ExportShared()
    {
        var files = new Dictionary<string, GitFile>(StringComparer.Ordinal);
        void Add(string path, byte[] bytes) => files[path] = new GitFile("100644", bytes, GitRepo.BlobSha(bytes));
        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        Add("README.md", Utf8(DataReadme.Replace("\r\n", "\n")));
        Add("status.json", Utf8(Json.Serialize(Store.GetStatus())));
        var objects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Store.AllFeatures()) Add($"features/{f.Name}.json", Utf8(Json.Serialize(f)));
        foreach (var r in Store.AllReleases())
        {
            Add($"releases/{r.Name}.json", Utf8(Json.Serialize(r)));
            objects.UnionWith(r.Files.Values);
        }
        foreach (var id in Store.AllChangeIds())
        {
            Add($"changes/{id}.json", Store.ChangeFileBytes(id));
            foreach (var op in Store.GetChange(id).Ops)
            {
                if (op.Before != null) objects.Add(op.Before);
                if (op.After != null) objects.Add(op.After);
            }
        }
        foreach (var h in objects.Where(h => h != ObjectStore.Empty && Store.Objects.Has(h)))
            Add($"objects/{h[..2]}/{h[2..]}", Store.Objects.RawBytes(h));
        // The whole operation log, everyone's, with the states it records, so that 'cg op restore'
        // and 'cg op revert' work on any of it, from any computer.
        var logged = new HashSet<string>(StringComparer.Ordinal);
        var states = new HashSet<string>(StringComparer.Ordinal);
        // Fetches and pushes stay local: they only record syncing, and logging each push would make
        // the next push send something new every time.
        foreach (var op in Store.AllOperations().Where(o => o.Command is not ("fetch" or "push")))
        {
            logged.Add(op.Id);
            op.Author ??= DefaultAuthor; // logged before authors were recorded: this computer's user
            Add(OpPath(op.Author, op.Id), Utf8(Json.Serialize(op)));
            states.UnionWith(op.Before.Values.Concat(op.After.Values));
        }
        foreach (var op in Store.TeamOperations().Where(o => !logged.Contains(o.Id)))
        {
            Add(OpPath(op.Author ?? "unknown", op.Id), Utf8(Json.Serialize(op)));
            states.UnionWith(op.Before.Values.Concat(op.After.Values));
        }
        foreach (var h in states.Where(h => h != ObjectStore.Empty && !objects.Contains(h) && Store.Objects.Has(h)))
            Add($"objects/{h[..2]}/{h[2..]}", Store.Objects.RawBytes(h));
        return files;
    }

    private static string OpPath(string author, string id)
    {
        var who = new string(author.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        return $"oplog/{(who.Length > 0 ? who : "unknown")}/{id}.json";
    }

    // ---- the shared operation log ----------------------------------------------------------

    /// <summary>
    /// An operation as shared with the team, or null when it only changed what is personal: the
    /// current feature, remotes, or the result of a fetch or push.
    /// </summary>
    public static SharedOperation? ToShared(Operation op)
    {
        // Operations logged before authors were recorded were made on this computer, by its user.
        var author = op.Author ?? DefaultAuthor;
        if (op.Command is "fetch" or "push") return null;
        var changed = new List<string>();
        foreach (var key in op.Before.Keys.Union(op.After.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            op.Before.TryGetValue(key, out var b);
            op.After.TryGetValue(key, out var a);
            if (b == a) continue;
            if (key.StartsWith("features/", StringComparison.Ordinal)) changed.Add("feature " + key["features/".Length..^".json".Length]);
            else if (key.StartsWith("releases/", StringComparison.Ordinal)) changed.Add("release " + key["releases/".Length..^".json".Length]);
            else if (key == "status.json") changed.Add("change status");
        }
        if (changed.Count == 0) return null;
        return new SharedOperation
        {
            Id = op.Id, Time = op.Time, Author = author, Command = op.Command, Description = op.Description, Changed = changed,
        };
    }

    /// <summary>
    /// What everyone did that changed shared state, newest first: your own operations and those
    /// fetched from teammates (or from your own earlier pushes, after a clone on a new computer).
    /// </summary>
    public List<SharedOperation> TeamLog()
        => EveryOperation().Select(ToShared).OfType<SharedOperation>().ToList();

    /// <summary>
    /// Every operation known here, newest first: this computer's and everyone's from the remote,
    /// switches and all. Any of them can be restored or reverted.
    /// </summary>
    public List<Operation> EveryOperation()
    {
        var all = new Dictionary<string, Operation>(StringComparer.Ordinal);
        foreach (var op in Store.AllOperations()) { op.Author ??= DefaultAuthor; all[op.Id] = op; }
        foreach (var op in Store.TeamOperations()) all.TryAdd(op.Id, op);
        return all.Values.OrderByDescending(o => o.Time).ThenByDescending(o => o.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>The cg-data commit message: what was sent, and the operations behind it.</summary>
    private string PushMessage(GitRepo git, string? parent, string sent)
    {
        var there = parent != null ? git.LsTree(parent).Select(e => e.Path).ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
        var mine = Store.AllOperations().Select(ToShared).OfType<SharedOperation>()
            .Where(o => !there.Contains(OpPath(o.Author, o.Id))).OrderBy(o => o.Time).ToList();
        var sb = new StringBuilder($"cg remote push: {sent}\n");
        if (mine.Count > 0)
        {
            sb.Append('\n');
            foreach (var o in mine) sb.Append($"{o.Time:yyyy-MM-dd HH:mm:ss}  {o.Author}  {o.Command,-15} {o.Description}\n");
        }
        return sb.ToString();
    }

    private static string Summarise(GitRepo git, string? parent, Dictionary<string, GitFile> files)
    {
        var before = parent != null ? git.LsTree(parent).ToDictionary(e => e.Path, e => e.Sha) : new Dictionary<string, string>();
        int changes = 0, features = 0, releases = 0, ops = 0;
        foreach (var (path, f) in files)
        {
            if (before.TryGetValue(path, out var sha) && sha == f.Sha) continue;
            if (path.StartsWith("changes/", StringComparison.Ordinal)) changes++;
            else if (path.StartsWith("features/", StringComparison.Ordinal)) features++;
            else if (path.StartsWith("releases/", StringComparison.Ordinal)) releases++;
            else if (path.StartsWith("oplog/", StringComparison.Ordinal)) ops++;
        }
        var parts = new List<string> { $"{changes} new change(s)" };
        if (features > 0) parts.Add($"{features} feature(s) updated");
        if (releases > 0) parts.Add($"{releases} new release(s)");
        if (ops > 0) parts.Add($"{ops} operation(s) logged");
        return string.Join(", ", parts);
    }

    // ---- files in git trees ------------------------------------------------------------------------

    /// <summary>
    /// The files ChangeGraph manages in a commit (those it does not ignore, binary ones encoded), as it would read
    /// them from disk.
    /// </summary>
    private SortedDictionary<string, string> ManagedFiles(GitRepo git, string commit)
    {
        var patterns = IgnorePatterns();
        var entries = git.LsTree(commit).Where(e => e.IsRegularFile && !Ignored(e.Path, patterns)).ToList();
        var blobs = git.ReadBlobs(entries.Select(e => e.Sha));
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in entries)
            result[e.Path] = BinaryText.FromBytes(blobs[e.Sha]);
        return result;
    }

    /// <summary>
    /// A tree with <paramref name="managed"/> as its text files and everything ChangeGraph does not
    /// manage (binaries, ignored paths, links, submodules) kept from <paramref name="baseCommit"/>.
    /// </summary>
    private Dictionary<string, GitFile> TreeWith(GitRepo git, string? baseCommit, IReadOnlyDictionary<string, string> managed)
    {
        var result = new Dictionary<string, GitFile>(StringComparer.Ordinal);
        var modes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (baseCommit != null)
        {
            var patterns = IgnorePatterns();
            var entries = git.LsTree(baseCommit);
            var candidates = entries.Where(e => e.IsRegularFile && !Ignored(e.Path, patterns)).ToList();
            var blobs = git.ReadBlobs(candidates.Select(e => e.Sha));
            // A binary file no change has ever held was put there before ChangeGraph recorded binary files: it stays.
            var recorded = RecordedPaths();
            var managedThere = candidates.Where(e => !BinaryText.IsBinary(blobs[e.Sha]) || recorded.Contains(e.Path))
                .Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                if (managedThere.Contains(e.Path)) modes[e.Path] = e.Mode;
                else result[e.Path] = new GitFile(e.Mode, null, e.Sha);
            }
        }
        foreach (var (path, text) in managed)
        {
            var bytes = BinaryText.ToBytes(text);
            result[path] = new GitFile(modes.GetValueOrDefault(path) ?? "100644", bytes, GitRepo.BlobSha(bytes));
        }
        return result;
    }

    /// <summary>Every path a change has ever added, edited, moved or removed.</summary>
    private HashSet<string> RecordedPaths()
        => Store.AllChanges().SelectMany(c => c.Ops).Select(o => o.Path).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private Dictionary<string, string> ReleaseFiles(Release r)
        => r.Files.ToDictionary(f => f.Key, f => Store.Objects.Get(f.Value), StringComparer.Ordinal);

    /// <summary>The release whose files a commit holds exactly, if any.</summary>
    private Release? ReleaseMatching(GitRepo git, string commit)
    {
        var files = ManagedFiles(git, commit);
        foreach (var r in Store.AllReleases().Reverse())
            if (r.Files.Count == files.Count && r.Files.All(f => files.TryGetValue(f.Key, out var t) && Hashing.Sha256(t) == f.Value))
                return r;
        return null;
    }

    private static string? CompareUrl(string url, string branch, string target)
    {
        var u = url.Trim();
        string? path = null;
        if (u.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) path = u["https://github.com/".Length..];
        else if (u.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase)) path = u["git@github.com:".Length..];
        else if (u.StartsWith("ssh://git@github.com/", StringComparison.OrdinalIgnoreCase)) path = u["ssh://git@github.com/".Length..];
        if (path == null) return null;
        if (path.EndsWith(".git", StringComparison.Ordinal)) path = path[..^4];
        return $"https://github.com/{path.TrimEnd('/')}/compare/{target}...{branch}";
    }

    // ---- release publish ---------------------------------------------------------------------------

    /// <summary>
    /// Publishes a release as one commit on <paramref name="branch"/> (whose text files are exactly the
    /// release's) and a tag named after the release. Refuses when the branch has commits that did not
    /// come from ChangeGraph, unless they were imported or <paramref name="force"/> is set.
    /// </summary>
    public PublishResult ReleasePublish(string name, string? remote = null, string branch = "main", bool force = false)
    {
        var rel = Store.GetRelease(name);
        if (!GitRepo.ValidRefName("refs/tags/" + name)) throw new CgException($"'{name}' cannot be a git tag name");
        if (!GitRepo.ValidRefName("refs/heads/" + branch)) throw new CgException($"'{branch}' is not a valid branch name");
        if (rel.Conflicts.Count > 0 && !force)
            throw new CgException($"Release {name} has {rel.Conflicts.Count} unresolved conflict(s); publish it anyway with --force");
        var info = ResolveRemote(remote);
        var git = OpenGit(info);

        for (var attempt = 0; ; attempt++)
        {
            var refs = git.LsRemote(info.Url);
            refs.TryGetValue("refs/heads/" + branch, out var tip);
            refs.TryGetValue("refs/tags/" + name, out var tagged);
            var specs = new List<string>();
            if (tip != null) specs.Add($"+refs/heads/{branch}:{Track("refs/heads/" + branch)}");
            if (tagged != null) specs.Add($"+refs/tags/{name}:{Track("refs/tags/" + name)}");
            git.Fetch(info.Url, specs.ToArray());

            if (tagged != null)
            {
                var commit = git.RevParse(tagged) ?? tagged;
                if (ReleaseMatching(git, commit)?.Name == name)
                    return new PublishResult(commit, branch, name, new List<string> { $"Release {name} is already published ({commit[..9]})." }, false);
                throw new CgException($"{info.Name} already has a tag '{name}' with other contents. Publish under another name " +
                                      "(cg release create <new-name> …) or remove that tag on the remote.");
            }

            var lines = new List<string>();
            var refusals = new List<string>();
            var outside = new List<string>();
            if (tip != null)
            {
                var (foreign, imported) = ForeignCommits(git, tip);
                var undone = imported.Where(id => !rel.ChangeSet.Contains(id)).ToList();
                if (undone.Count > 0)
                {
                    var holders = Store.AllFeatures().Where(x => x.Changes.Any(undone.Contains)).Select(x => "/" + x.Name).ToList();
                    if (!force)
                    {
                        refusals.Add($"{branch} on {info.Name} has commits imported into ChangeGraph that release {name} does not contain " +
                                     $"({undone.Count} change(s), in {(holders.Count > 0 ? string.Join(", ", holders) : "no feature")}); publishing it " +
                                     "would undo them. Make a release that includes that feature, or publish anyway with --force.");
                        outside.Add($"{undone.Count} change(s) imported from {branch}" + (holders.Count > 0 ? $" into {string.Join(", ", holders)}" : ""));
                    }
                    else lines.Add($"warning: undoing {undone.Count} imported change(s) that release {name} does not contain");
                }
                if (foreign.Count > 0)
                {
                    var list = string.Join("; ", foreign.Take(5).Select(c => $"{c.Sha[..9]} {c.Subject}")) + (foreign.Count > 5 ? "; …" : "");
                    if (!force)
                    {
                        refusals.Add($"{branch} on {info.Name} has {foreign.Count} commit(s) that did not come from ChangeGraph: {list}. " +
                                     $"Bring them in with 'cg remote import {info.Name}/{branch} --into <feature>' and release that feature, " +
                                     "or publish anyway with --force (the release then replaces their files).");
                        outside.AddRange(foreign.Select(c => $"{c.Sha[..9]} {c.Subject}"));
                    }
                    else lines.Add($"warning: replacing the files of {foreign.Count} commit(s) not from ChangeGraph: {list}");
                }
            }
            if (refusals.Count > 0) throw new OutsideChangesException(string.Join(" ", refusals), outside);

            var files = TreeWith(git, tip, ReleaseFiles(rel));
            var message = ReleaseMessage(rel);
            var sha = git.CommitFiles(files, tip != null ? new[] { tip } : Array.Empty<string>(), message, Ident(git), DateTimeOffset.UtcNow);
            var pushed = git.Push(info.Url, $"{sha}:refs/heads/{branch}", $"{sha}:refs/tags/{name}");
            if (pushed.Ok)
            {
                lines.Add($"Published release {name} to {info.Name}: {branch} is now {sha[..9]}, tagged {name}.");
                return new PublishResult(sha, branch, name, lines, true);
            }
            if (attempt >= 2) throw new CgException($"{branch} on {info.Name} keeps changing; try again. ({pushed.Message})");
        }
    }

    /// <summary>
    /// Commits at the tip of a branch, newest first, back to the last published release: those
    /// ChangeGraph does not know, and the changes made from those it imported.
    /// </summary>
    private (List<GitCommit> Foreign, List<string> Imported) ForeignCommits(GitRepo git, string tip)
    {
        var imported = Store.GetStatus().Imported;
        var foreign = new List<GitCommit>();
        var importedIds = new List<string>();
        var first = true;
        foreach (var c in git.FirstParentLog(tip, 200))
        {
            if (c.Trailer("ChangeGraph-Release") != null) break;
            if (imported.TryGetValue(c.Sha, out var ids)) { importedIds.AddRange(ids); first = false; continue; }
            if (first && ReleaseMatching(git, c.Sha) != null) break; // e.g. the code 'cg init' imported as r0
            if (importedIds.Count == 0) foreign.Add(c); // older than an imported commit: covered by that import
            first = false;
        }
        return (foreign, importedIds);
    }

    private string ReleaseMessage(Release rel)
    {
        var sb = new StringBuilder();
        sb.Append($"Release {rel.Name}");
        var featureNames = rel.Features.Keys.Where(k => !k.StartsWith('(')).ToList();
        if (featureNames.Count > 0) sb.Append(": " + string.Join(", ", featureNames));
        sb.Append("\n\n");
        var baseSet = rel.BaseRelease != null && Store.HasRelease(rel.BaseRelease)
            ? Store.GetRelease(rel.BaseRelease).ChangeSet.ToHashSet() : new HashSet<string>();
        foreach (var (feature, ids) in rel.Features)
        {
            var intents = ids.Where(id => !baseSet.Contains(id) && Store.HasChange(id)).Select(Store.GetChange)
                .GroupBy(c => c.Group).Select(g => g.First().Intent).Distinct().ToList();
            if (intents.Count == 0) continue;
            sb.Append($"{feature}:\n");
            foreach (var i in intents.Take(30)) sb.Append($"  - {i}\n");
            if (intents.Count > 30) sb.Append($"  - … and {intents.Count - 30} more\n");
        }
        sb.Append('\n');
        sb.Append($"ChangeGraph-Release: {rel.Name}\n");
        if (rel.BaseRelease != null) sb.Append($"ChangeGraph-Base: {rel.BaseRelease}\n");
        sb.Append($"ChangeGraph-Snapshot: {rel.SnapshotHash}\n");
        return sb.ToString();
    }

    // ---- feature publish -----------------------------------------------------------------------------

    /// <summary>
    /// The branch a feature is published as: cg/, its path, and a last segment _ (cg/main/Feature1/_).
    /// Git stores branch names like folders, so cg/main and cg/main/Feature1 could not both exist;
    /// with the _, no feature's branch is ever the folder of another's.
    /// </summary>
    public static string BranchFor(string feature) => "cg/" + feature + "/_";

    /// <summary>Names earlier versions used (cg/main--Feature1, cg/main/Feature1). Renamed on publish.</summary>
    private static IEnumerable<string> LegacyBranchesFor(string feature)
        => new[] { "cg/" + feature, "cg/" + feature.Replace("/", "--") }.Distinct();

    /// <summary>
    /// Where a remote branch or tag is kept in ChangeGraph's own git repository: a flat name, so that
    /// remote branches named like folders of each other (old and new names) never clash here.
    /// </summary>
    private static string Track(string remoteRef)
        => "refs/cg/track/" + Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(remoteRef)));

    /// <summary>The branch a feature is published as on a remote: the one chosen with --branch, or cg/&lt;path&gt;.</summary>
    public static string BranchFor(RemoteInfo info, string feature)
        => info.Branches.TryGetValue(feature, out var b) ? b : BranchFor(feature);

    /// <summary>
    /// Publishes a feature's files as branch cg/&lt;feature&gt; (nested names use '--': cg/A--Sub1). The
    /// first commit sits on the commit of the feature's base release, so a pull request into the
    /// release branch shows just the feature's work; later ones go on top. Generated: nobody commits there.
    /// By default the branch holds everything the feature has, so it works on its own: its parents' files and those of
    /// the features it pulled from. With <paramref name="ownWork"/> it holds only the feature's own work on the base
    /// release: each file its own changes touch, as the feature has it, and nothing else (<see cref="OwnFiles"/>).
    /// </summary>
    public PublishResult FeaturePublish(string input, string? remote = null, bool allowConflicts = false, bool remember = true,
        string? branchName = null, bool ownWork = false)
    {
        var name = Existing(input);
        var f = Store.GetFeature(name);
        var info0 = ResolveRemote(remote);
        var branch = branchName ?? BranchFor(info0, name);
        if (!GitRepo.ValidRefName("refs/heads/" + branch)) throw new CgException($"'{branch}' is not a valid branch name");
        var snap = SnapshotOf(name);
        if (snap.Conflicts.Count > 0 && !allowConflicts)
            throw new CgException($"/{name} has {snap.Conflicts.Count} unresolved conflict(s); resolve them first or use --allow-conflicts");
        var baseRelease = Ancestry(f)[0].BaseRelease;
        var info = ResolveRemote(remote);
        var git = OpenGit(info);
        var lines = new List<string>();
        PublishFirstIfEmpty(info, lines);
        PublishResult? result = null;

        for (var attempt = 0; result == null; attempt++)
        {
            var refs = git.LsRemote(info.Url);

            // Branches named the way earlier versions did: continue the newest one's history, then remove them.
            var earlier = info.Previous.GetValueOrDefault(name) ?? new List<string>();
            var legacies = branchName == null
                ? earlier.Concat(LegacyBranchesFor(name)).Distinct().Where(l => l != branch && refs.ContainsKey("refs/heads/" + l)).ToList()
                : new List<string>();

            // Git keeps branch names like folders: a branch cannot be named like the folder of another.
            var clash = refs.Keys.Where(r => r.StartsWith("refs/heads/", StringComparison.Ordinal)).Select(r => r["refs/heads/".Length..])
                .Where(x => !legacies.Contains(x))
                .FirstOrDefault(x => x != branch && (branch.StartsWith(x + "/", StringComparison.Ordinal) || x.StartsWith(branch + "/", StringComparison.Ordinal)));
            if (clash != null)
                throw new CgException($"{info.Name} has a branch {clash}, so {branch} cannot be created: git cannot have a branch both named " +
                                      $"like a folder and inside it. Publish /{name} under another name with --branch.");

            refs.TryGetValue("refs/heads/" + branch, out var tip);
            string? legacyTip = null;
            if (tip == null && legacies.Count > 0)
            {
                var newest = legacies[0];
                legacyTip = refs["refs/heads/" + newest];
                git.Fetch(info.Url, $"+refs/heads/{newest}:{Track("refs/heads/" + newest)}");
                tip = legacyTip;
            }
            string? baseCommit = null;
            if (baseRelease != null) refs.TryGetValue("refs/tags/" + baseRelease, out baseCommit);
            var specs = new List<string>();
            if (tip != null && tip != legacyTip) specs.Add($"+refs/heads/{branch}:{Track("refs/heads/" + branch)}");
            if (baseCommit != null) specs.Add($"+refs/tags/{baseRelease}:{Track("refs/tags/" + baseRelease)}");
            git.Fetch(info.Url, specs.ToArray());
            if (baseCommit != null) baseCommit = git.RevParse(baseCommit);

            var parents = new List<string>();
            if (tip != null) parents.Add(tip);
            if (baseCommit != null && (tip == null || !git.IsAncestor(baseCommit, tip))) parents.Add(baseCommit);
            var files = TreeWith(git, parents.FirstOrDefault(), ownWork ? OwnFiles(f, snap, baseRelease) : snap.RenderAll());
            var sha = git.CommitFiles(files, parents, FeatureMessage(f, baseRelease, ownWork), Ident(git), DateTimeOffset.UtcNow);
            if (tip != null && legacies.Count == 0 && parents.Count == 1 && git.TreeOf(sha) == git.TreeOf(tip))
            {
                result = new PublishResult(tip, branch, null, new List<string> { $"{branch} is up to date." }, false);
                break;
            }

            // An old branch that is the new one's folder (cg/main/Feature1 for cg/main/Feature1/_) has to
            // go first: git cannot remove it and create the new one in the same push.
            var inTheWay = legacies.Where(l => branch.StartsWith(l + "/", StringComparison.Ordinal)).ToList();
            if (inTheWay.Count > 0)
            {
                var removed = git.Push(info.Url, inTheWay.Select(l => ":refs/heads/" + l).ToArray());
                if (!removed.Ok) throw new CgException($"Could not remove the old branch {string.Join(", ", inTheWay)} on {info.Name}: {removed.Message}");
            }
            var pushSpecs = new List<string> { $"{sha}:refs/heads/{branch}" };
            pushSpecs.AddRange(legacies.Except(inTheWay).Select(l => ":refs/heads/" + l));
            var pushed = git.Push(info.Url, pushSpecs.ToArray());
            if (pushed.Ok)
            {
                if (legacies.Count > 0) lines.Add($"Renamed {string.Join(" and ", legacies)} to {branch}.");
                lines.Add($"Published /{name} as {branch} ({sha[..9]})" + (baseCommit == null && tip == null && baseRelease != null
                    ? $"; release {baseRelease} is not published, so the branch has no common history with it." : "."));
                if (CompareUrl(info.Url, branch, "main") is { } url) lines.Add($"Pull request: {url}");
                result = new PublishResult(sha, branch, null, lines, true);
            }
            else if (attempt >= 2) throw new CgException($"{branch} on {info.Name} keeps changing; try again.");
        }

        var defaultName = branch == BranchFor(name);
        var renamedDone = result.Pushed && info.Previous.ContainsKey(name);
        if ((remember && (!info.Published.Contains(name) || BranchFor(info, name) != branch)) || renamedDone)
        {
            Mutate("feature publish", $"publish /{name} as {branch} on {info.Name}", () =>
            {
                var fresh = Store.GetRemote(info.Name);
                if (remember)
                {
                    if (!fresh.Published.Contains(name)) fresh.Published.Add(name);
                    if (defaultName) fresh.Branches.Remove(name);
                    else fresh.Branches[name] = branch;
                }
                if (renamedDone) fresh.Previous.Remove(name);
                Store.SaveRemote(fresh);
                return 0;
            });
        }
        return result;
    }

    /// <summary>A feature's own work: its changes, other than those it pulled from other features.</summary>
    public List<string> OwnChanges(Feature f)
    {
        var pulled = f.Pulls.SelectMany(p => p.Changes).ToHashSet(StringComparer.Ordinal);
        return f.Changes.Where(id => !pulled.Contains(id)).ToList();
    }

    /// <summary>
    /// The files of a feature's own work, on its base release: each file its own changes touch, as the feature has it
    /// (left out when the feature deleted it), and the base release's files as they are. A file its own change edits
    /// keeps the rest of what is in it, whoever wrote that.
    /// </summary>
    public SortedDictionary<string, string> OwnFiles(Feature f, Snapshot snap, string? baseRelease)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (baseRelease != null)
            foreach (var (path, blob) in Store.GetRelease(baseRelease).Files) files[path] = Store.Objects.Get(blob);
        var unitPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in Store.AllChanges())
            foreach (var op in c.Ops)
                if (op.Path is { } p && op.Kind is OpKind.FileAdd or OpKind.UnitAdd or OpKind.FileRemove) unitPaths[op.Unit] = p;
        foreach (var unit in snap.Units.Values) unitPaths[unit.Id] = unit.Path;
        var own = OwnChanges(f).Where(Store.HasChange).Select(Store.GetChange)
            .SelectMany(c => c.Ops).Select(o => o.Path ?? unitPaths.GetValueOrDefault(o.Unit)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var path in own)
            if (snap.Files.ContainsKey(path)) files[path] = snap.Render(path);
            else files.Remove(path);
        return files;
    }

    private string FeatureMessage(Feature f, string? baseRelease, bool ownWork = false)
    {
        var ids = ownWork ? OwnChanges(f) : Ancestry(f).SelectMany(x => x.Changes);
        var groups = ids.Where(Store.HasChange).Select(Store.GetChange)
            .GroupBy(c => c.Group).Select(g => g.First()).OrderByDescending(c => c.Time).ToList();
        var sb = new StringBuilder();
        sb.Append($"{f.Name}: {groups.Count} recording(s)" + (baseRelease != null ? $" on {baseRelease}" : "") + "\n\n");
        foreach (var c in groups.Take(30)) sb.Append($"- {c.Intent}\n");
        if (groups.Count > 30) sb.Append($"- … and {groups.Count - 30} more\n");
        sb.Append($"\nChangeGraph-Feature: {f.Name}\n");
        if (baseRelease != null) sb.Append($"ChangeGraph-Base: {baseRelease}\n");
        return sb.ToString();
    }

    // ---- import ----------------------------------------------------------------------------------------

    /// <summary>
    /// Turns git commits made outside ChangeGraph (on a remote branch, tag or commit) into changes
    /// in a feature, one recording per commit. It walks back from <paramref name="gitRef"/> to the
    /// last commit ChangeGraph knows (a published release, or a commit imported before) and records
    /// each later commit against that release.
    /// </summary>
    public ImportResult Import(string gitRef, string into, string? remote = null)
    {
        var info = ResolveRemote(remote);
        var git = OpenGit(info);
        git.FetchPruned(info.Url, "+refs/heads/*:refs/remotes/heads/*", "+refs/tags/*:refs/remotes/tags/*");
        var name = gitRef.StartsWith(info.Name + "/", StringComparison.Ordinal) ? gitRef[(info.Name.Length + 1)..] : gitRef;
        var target = git.RevParse("refs/remotes/heads/" + name) ?? git.RevParse("refs/remotes/tags/" + name) ?? git.RevParse(name)
                     ?? throw new CgException($"{info.Name} has no branch, tag or commit '{gitRef}'");

        var status = Store.GetStatus();
        var fresh = new List<GitCommit>();
        var alreadyImported = new List<string>();
        Release? baseRelease = null;
        foreach (var c in git.FirstParentLog(target, 1000))
        {
            if (c.Trailer("ChangeGraph-Release") is { } rn && Store.HasRelease(rn)) { baseRelease = Store.GetRelease(rn); break; }
            if (status.Imported.TryGetValue(c.Sha, out var ids)) { alreadyImported.AddRange(ids); continue; }
            if (alreadyImported.Count == 0 && ReleaseMatching(git, c.Sha) is { } match) { baseRelease = match; break; }
            fresh.Add(c);
        }
        if (baseRelease == null)
            throw new CgException($"No commit under {gitRef} comes from a release ChangeGraph knows, so there is nothing to import against. " +
                                  "Publish a release first (cg release publish), or start from this code with 'cg init'.");
        fresh.Reverse();
        var resolvedInto = ResolveFeaturePath(into, mustExist: false);
        if (fresh.Count == 0)
            return new ImportResult(resolvedInto, new List<Change>(), new List<string> { $"Nothing to import: every commit under {gitRef} is already in ChangeGraph." });

        var created = false;
        if (!Store.HasFeature(resolvedInto))
        {
            FeatureNew("/" + resolvedInto, baseRelease.Name);
            created = true;
        }
        var f = Store.GetFeature(resolvedInto);
        var full = FullSet(f);
        var missingBase = baseRelease.ChangeSet.Where(id => !full.Contains(id)).ToList();
        if (missingBase.Count > 0)
            throw new CgException($"/{resolvedInto} does not contain release {baseRelease.Name}, which these commits build on. " +
                                  $"Import into a feature based on it: cg feature new <name> --base {baseRelease.Name}");
        if (AffectsHead(resolvedInto)) EnsureClean();

        var lines = new List<string>();
        if (created) lines.Add($"Created feature /{resolvedInto} on {baseRelease.Name}.");
        var all = new List<Change>();
        Mutate("import", $"import {fresh.Count} commit(s) from {info.Name} {gitRef} into /{resolvedInto}", () =>
        {
            var set = baseRelease.ChangeSet.ToHashSet();
            set.UnionWith(alreadyImported);
            var st = Store.GetStatus();
            var feature = Store.GetFeature(resolvedInto);
            var adopt = alreadyImported.Where(id => !feature.Changes.Contains(id) && !full.Contains(id)).ToList();
            if (adopt.Count > 0)
            {
                feature.Changes.AddRange(adopt);
                lines.Add($"Also took {adopt.Count} change(s) imported earlier from commits these build on.");
            }
            foreach (var c in fresh)
            {
                var files = ManagedFiles(git, c.Sha);
                var changes = _recorder.Plan(_materializer.Build(set), files, resolvedInto,
                    $"{c.Subject} (git {c.Sha[..9]})", c.Author, c.Time);
                foreach (var ch in changes) Store.SaveChange(ch);
                set.UnionWith(changes.Select(ch => ch.Id));
                feature.Changes.AddRange(changes.Select(ch => ch.Id));
                st.Imported[c.Sha] = changes.Select(ch => ch.Id).ToList();
                all.AddRange(changes);
                lines.Add($"{c.Sha[..9]} {c.Subject}: {changes.Count} change(s)");
            }
            Store.SaveFeature(feature);
            Store.SaveStatus(st);
            return 0;
        });
        if (AffectsHead(resolvedInto)) WriteWorkdir(SnapshotOf(Head), Head);
        return new ImportResult(resolvedInto, all, lines);
    }
}
