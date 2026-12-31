using System.Text;
using VersionControl.Storage;

namespace VersionControl.Git;

/// <param name="Message">All of it, as it is stored.</param>
public sealed record GitCommitInfo(string Id, string Tree, IReadOnlyList<string> Parents, string Author, string Email, DateTimeOffset Time, long Committed, string Message)
{
    /// <summary>The first line.</summary>
    public string Subject => Message.TrimStart().Split('\n')[0].Trim();
}

/// <param name="Commit">What it stands for in the end.</param>
/// <param name="Message">What an annotated tag says; null for one that is just a name.</param>
public sealed record GitTagInfo(string Name, string Commit, string? Message);

/// <summary>
/// The git repository that ChangeGraph works in: what the rest of it knows of git. Behind it is <see cref="GitStore"/>, which
/// reads and writes what git keeps in a folder and which only this folder knows; everywhere else commits and objects are
/// named by their hash.
/// </summary>
public sealed partial class GitRepo
{
    private GitStore _repo;
    private readonly RepositoryOptions _options;

    /// <summary>The folder with the files, or null in a bare repository, as a server has.</summary>
    public string? WorkDir => _repo.WorkingDirectory;

    /// <summary>The .git folder; for one of several worktrees, the one that they share.</summary>
    public string Dir => _repo.CommonDirectory;

    /// <summary>ChangeGraph's own data.</summary>
    public string DataDir => Path.Combine(Dir, "cg");

    private GitRepo(string path)
    {
        // Settings that change what is in a file, and who the author is, may be set for the user or the computer.
        var settings = GitSettings.Read();
        _options = new RepositoryOptions { GlobalConfigPath = settings.AsFile() };
        (_ignores, _settings) = (settings.Ignores, settings.Remote);
        _repo = Guard(() => GitStore.Open(path, _options));
        if (_repo.Format != GitObjectFormat.Sha1) throw new CgException("This repository uses SHA-256 object names, which cg does not know yet");
    }

    private readonly string? _ignores;

    /// <summary>The git repository a folder is in, or null.</summary>
    public static GitRepo? Find(string start)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(start)); dir != null; dir = dir.Parent)
            if (IsBare(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")) || IsBare(dir.FullName))
                return new GitRepo(dir.FullName);
        return null;
    }

    private static bool IsBare(string dir) => File.Exists(Path.Combine(dir, "HEAD")) && Directory.Exists(Path.Combine(dir, "objects")) && Directory.Exists(Path.Combine(dir, "refs"));

    public static GitRepo Open(string path) => new(path);

    public static GitRepo Init(string path, bool bare = false)
    {
        Directory.CreateDirectory(path);
        Guard(() => GitStore.Init(path, new RepositoryInitOptions { Bare = bare }));
        return new GitRepo(path);
    }

    /// <summary>What the library says when something is wrong, as an error of this program.</summary>
    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (GitLockException e) { throw new CgException($"Another program is changing this git repository just now ({e.Message})"); }
        catch (GitWorktreeConflictException e) { throw new CgException($"{e.Path} is in the way: {e.Message}"); }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or InvalidOperationException or KeyNotFoundException)
        {
            throw new CgException($"git repository: {e.Message}");
        }
    }

    private static void Guard(Action action) => Guard(() => { action(); return 0; });

    /// <summary>Moves names. Somebody else who does so at the same moment is done in no time: that is waited for.</summary>
    internal static void Patiently(Action action)
    {
        for (var until = Environment.TickCount64 + 5000; ; Thread.Sleep(Random.Shared.Next(5, 40)))
            try { action(); return; }
            catch (GitLockException) when (Environment.TickCount64 < until) { /* once more */ }
    }

    // ---- names --------------------------------------------------------------------------------------

    private const string Heads = "refs/heads/", Remotes = "refs/remotes/", Tags = "refs/tags/";

    private Dictionary<string, string> Under(string prefix)
        => Guard(() => _repo.EnumerateReferences().Where(r => r.Name.StartsWith(prefix, StringComparison.Ordinal) && r.SymbolicTarget == null && r.Id != null)
            .ToDictionary(r => r.Name[prefix.Length..], r => (r.PeeledId ?? r.Id)!.Value.ToString(), StringComparer.Ordinal));

    /// <summary>The branches of this repository: name → commit.</summary>
    public Dictionary<string, string> Branches() => Under(Heads);

    /// <summary>The branches of other repositories, as of the last fetch: "origin/main" → commit.</summary>
    public Dictionary<string, string> RemoteBranches() => Under(Remotes);

    /// <summary>The tags: name → what each points at, which for an annotated one is not a commit.</summary>
    public Dictionary<string, string> TagIds()
        => Guard(() => _repo.EnumerateReferences().Where(r => r.Name.StartsWith(Tags, StringComparison.Ordinal) && r.Id != null).ToDictionary(r => r.Name[Tags.Length..], r => r.Id!.Value.ToString(), StringComparer.Ordinal));

    /// <summary>The commit a branch, tag or hash stands for, or null.</summary>
    public string? Resolve(string name)
    {
        try { return _repo.ResolveCommit(name).ToString(); }
        catch (Exception e) when (e is KeyNotFoundException or InvalidDataException or ArgumentException or NotSupportedException or InvalidOperationException) { return null; }
    }

    public List<GitTagInfo> TagList()
    {
        var tags = new List<GitTagInfo>();
        foreach (var r in Guard(() => _repo.EnumerateReferences().Where(r => r.Name.StartsWith(Tags, StringComparison.Ordinal) && r.Id != null).ToList()))
        {
            using var o = Guard(() => _repo.ReadObject(r.Id!.Value));
            if (o.Kind == GitObjectKind.Commit) tags.Add(new(r.Name[Tags.Length..], r.Id!.Value.ToString(), null));
            if (o.Kind != GitObjectKind.Tag) continue;
            var text = Encoding.UTF8.GetString(Bytes(o));
            var end = text.IndexOf("\n\n", StringComparison.Ordinal);
            var target = text.Split('\n')[0];
            if (end > 0 && target.StartsWith("object ", StringComparison.Ordinal) && text.Contains("\ntype commit\n", StringComparison.Ordinal))
                tags.Add(new(r.Name[Tags.Length..], target[7..].Trim(), text[(end + 2)..]));
        }
        return tags;
    }

    /// <summary>The branch that is checked out, or null.</summary>
    public string? HeadBranch => Guard(() => _repo.FindReference("HEAD")) is { SymbolicTarget: { } t } && t.StartsWith(Heads, StringComparison.Ordinal) ? t[Heads.Length..] : null;

    public string? HeadCommit => Guard(() => _repo.FindReference("HEAD"))?.Id?.ToString();

    private static GitReferenceValue? Value(string? commit) => commit == null ? null : new GitReferenceValue(ObjectId.Parse(commit));

    /// <summary>Sets branches ("main") and tags ("refs/tags/v1") from what they are to what they should be, or removes them.</summary>
    public void Move(IEnumerable<(string Name, string? From, string? To)> refs, string why)
    {
        var updates = refs.Where(r => r.From != r.To).Select(r => new GitReferenceUpdate(r.Name.StartsWith("refs/", StringComparison.Ordinal) ? r.Name : Heads + r.Name, Current(r), Value(r.To))).ToList();
        // A name may take the place of a folder of names: what goes, goes first.
        var gone = updates.Where(u => u.Value == null).ToList();
        if (gone.Count > 0) Guard(() => Patiently(() => _repo.UpdateReferences(gone, Me, why)));
        if (gone.Count < updates.Count) Guard(() => Patiently(() => _repo.UpdateReferences(updates.Where(u => u.Value != null).ToList(), Me, why)));

        // A tag's name stands for the tag, not for the commit in it.
        GitReferenceValue? Current((string Name, string? From, string? To) r)
            => r.From != null && r.Name.StartsWith(Tags, StringComparison.Ordinal) ? _repo.FindReference(r.Name)?.Value : Value(r.From);
    }

    /// <summary>In a repository that people clone from: which branch they get, when the one it names is not there.</summary>
    public void ChooseDefaultBranch()
    {
        if (WorkDir != null || HeadCommit != null) return;
        var branches = Branches();
        if ((branches.ContainsKey("main") ? "main" : branches.ContainsKey("master") ? "master" : branches.Keys.Order(StringComparer.Ordinal).FirstOrDefault()) is { } branch) PointHead(branch);
    }

    /// <summary>Makes HEAD say another branch, and nothing else.</summary>
    private void PointHead(string branch)
        => Guard(() => Patiently(() => _repo.UpdateReferences(new[] { new GitReferenceUpdate("HEAD", _repo.FindReference("HEAD")!.Value, new GitReferenceValue(Heads + branch)) }, Me, "switch to " + branch)));

    /// <summary>Whether git takes this as the name of a branch.</summary>
    public static bool IsBranchName(string name) => RefName.IsValid(Heads + name) && !name.StartsWith('-') && name != "HEAD";

    // ---- who ----------------------------------------------------------------------------------------

    private string? Setting(string section, string name, string? within = null) => _repo.Configuration.LastOrDefault(e => e.Section == section && e.Subsection == within && e.Name == name)?.Value;

    /// <summary>Writes a setting of this repository.</summary>
    public void Set(string section, string name, string value, string? within = null)
    {
        if (Setting(section, name, within) != value) Guard(() => Patiently(() => _repo.SetConfigValues(section, within, name, new[] { value })));
    }

    /// <summary>The user.name that git would put on a commit.</summary>
    public string? UserName => Environment.GetEnvironmentVariable("GIT_AUTHOR_NAME") is { Length: > 0 } n ? n : Setting("user", "name");

    public string UserEmail => (Environment.GetEnvironmentVariable("GIT_AUTHOR_EMAIL") is { Length: > 0 } e ? e : Setting("user", "email")) ?? Environment.UserName + "@" + Environment.MachineName;

    private GitIdentity Me => new(Clean(UserName ?? Environment.UserName), Clean(UserEmail), DateTimeOffset.Now);

    private static string Clean(string s) => new string(s.Where(c => c is not ('<' or '>' or '\n' or '\0')).ToArray()).Trim() is { Length: > 0 } t ? t : "unknown";

    // ---- commits ------------------------------------------------------------------------------------

    private readonly Dictionary<string, GitCommitInfo> _commits = new(StringComparer.Ordinal);

    public GitCommitInfo Commit(string id)
    {
        if (_commits.TryGetValue(id, out var known)) return known;
        // Read here and not by the library, which refuses dates that are written wrong; old histories have some.
        byte[] raw;
        using (var o = Guard(() => _repo.ReadObject(ObjectId.Parse(id))))
            raw = o.Kind == GitObjectKind.Commit ? Bytes(o) : throw new CgException($"{id[..9]} is not a commit");
        var end = raw.AsSpan().IndexOf("\n\n"u8);
        var head = raw.AsSpan(0, end < 0 ? raw.Length : end);
        var encoding = Encoding.UTF8;
        string Text(ReadOnlySpan<byte> bytes) => encoding.GetString(bytes);
        var lines = Encoding.Latin1.GetString(head).Split('\n');
        if (lines.FirstOrDefault(l => l.StartsWith("encoding ", StringComparison.Ordinal)) is { } name)
            try { encoding = Encoding.GetEncoding(name[9..].Trim()); } catch (ArgumentException) { /* read as UTF-8 */ }
        string? Line(string what) => lines.FirstOrDefault(l => l.StartsWith(what, StringComparison.Ordinal)) is { } l ? Text(Encoding.Latin1.GetBytes(l[what.Length..])) : null;
        var (author, email, time) = Person(Line("author "));
        return _commits[id] = new(id, Line("tree ")!, lines.Where(l => l.StartsWith("parent ", StringComparison.Ordinal)).Select(l => l[7..]).ToList(), author, email, time,
            Person(Line("committer ")).Time.ToUnixTimeSeconds(), end < 0 ? "" : Text(raw.AsSpan(end + 2)));
    }

    /// <summary>"Ada Lovelace &lt;ada@example.org&gt; 1700000000 +0100".</summary>
    private static (string Name, string Email, DateTimeOffset Time) Person(string? line)
    {
        var (open, close) = (line?.IndexOf('<') ?? -1, line?.LastIndexOf('>') ?? -1);
        if (line == null || open < 0 || close < open) return ("unknown", "", DateTimeOffset.UnixEpoch);
        var rest = line[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var time = rest.Length > 0 && long.TryParse(rest[0], out var seconds) && seconds is >= 0 and < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : DateTimeOffset.UnixEpoch;
        if (rest.Length > 1 && rest[1].Length == 5 && int.TryParse(rest[1][1..], out var zone) && zone / 100 < 14 && zone % 100 < 60)
            time = time.ToOffset((rest[1][0] == '-' ? -1 : 1) * new TimeSpan(zone / 100, zone % 100, 0));
        return (line[..open].Trim(), line[(open + 1)..close].Trim(), time);
    }

    public bool Has(string id)
    {
        try { using var o = _repo.ReadObject(ObjectId.Parse(id)); return true; }
        catch (Exception e) when (e is KeyNotFoundException or InvalidDataException) { return false; }
    }

    /// <summary>A commit and all that led to it, the latest first.</summary>
    public List<string> History(string tip)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { tip };
        var queue = new PriorityQueue<string, long>();
        queue.Enqueue(tip, 0);
        while (queue.TryDequeue(out var id, out _))
        {
            found.Add(id);
            foreach (var p in Commit(id).Parents) if (seen.Add(p)) queue.Enqueue(p, -Commit(p).Committed);
        }
        return found;
    }

    public bool IsAncestor(string older, string newer) => History_.IsAncestor(older, newer);

    /// <summary>Where two lines of history split, or null when they have nothing in common.</summary>
    public string? Split(string a, string b) => History_.Split(a, b);

    /// <summary>How many commits led from one to another, counted no further than a limit.</summary>
    public int CountSince(string older, string newer, int limit)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { newer };
        var todo = new Queue<string>(seen);
        var n = 0;
        while (n < limit && todo.TryDequeue(out var id))
        {
            if (id == older || !IsAncestor(older, id)) continue;
            n++;
            foreach (var p in Commit(id).Parents) if (seen.Add(p)) todo.Enqueue(p);
        }
        return n;
    }

    private CommitWalk? _walk;
    private CommitWalk History_ => _walk ??= new CommitWalk(this);

    /// <summary>Brings git's list of commits up to date, which makes going through history fast.</summary>
    public void IndexHistory()
    {
        CommitIndex.Write(this);
        _walk = null;
    }

    /// <param name="author">Whose name to put on it, when that is not the user's.</param>
    public string WriteCommit(string tree, IReadOnlyList<string> parents, string message, string? author = null, DateTimeOffset? time = null)
    {
        var when = time ?? DateTimeOffset.Now;
        var by = new GitIdentity(Clean(author ?? UserName ?? Environment.UserName), Clean(UserEmail), when);
        if (!message.EndsWith('\n')) message += "\n";
        return Guard(() => _repo.WriteCommit(ObjectId.Parse(tree), parents.Select(p => ObjectId.Parse(p)).ToList(), by, new GitIdentity(Me.Name, Me.Email, when), Encoding.UTF8.GetBytes(message))).ToString();
    }

    /// <summary>Writes a commit by whom and when another one was made, so that everyone who writes it gets the same one.</summary>
    public string WriteCommit(string tree, IReadOnlyList<string> parents, string message, GitCommitInfo like)
    {
        var by = new GitIdentity(Clean(like.Author), Clean(like.Email), like.Time);
        return Guard(() => _repo.WriteCommit(ObjectId.Parse(tree), parents.Select(p => ObjectId.Parse(p)).ToList(), by, by, Encoding.UTF8.GetBytes(message + "\n"))).ToString();
    }

    /// <summary>Writes an annotated tag and returns its hash; naming it is left to Move.</summary>
    public string WriteTag(string name, string commit, string message, DateTimeOffset? time = null)
    {
        var when = time ?? DateTimeOffset.Now;
        var zone = when.ToString("zzz").Replace(":", "", StringComparison.Ordinal);
        var text = $"object {commit}\ntype commit\ntag {name}\ntagger {Me.Name} <{Me.Email}> {when.ToUnixTimeSeconds()} {zone}\n\n{message.TrimEnd('\n')}\n";
        return Guard(() => _repo.WriteObject(GitObjectKind.Tag, Encoding.UTF8.GetBytes(text))).ToString();
    }

    // ---- files --------------------------------------------------------------------------------------

    private static byte[] Bytes(GitObject o)
    {
        var bytes = new byte[o.Length];
        o.Content.Position = 0;
        o.Content.ReadExactly(bytes);
        return bytes;
    }

    public byte[] Blob(string id)
    {
        using var o = Guard(() => _repo.ReadObject(ObjectId.Parse(id)));
        return Bytes(o);
    }

    public string WriteBlob(byte[] bytes) => Guard(() => _repo.WriteObject(GitObjectKind.Blob, bytes)).ToString();

    /// <summary>The files of a commit.</summary>
    public GitFiles FilesOf(string commit)
    {
        var files = new GitFiles();
        foreach (var e in Guard(() => _repo.EnumerateFiles(ObjectId.Parse(commit)).ToList())) Add(files, e);
        return files;
    }

    private void Add(GitFiles files, GitTreeEntry e)
    {
        var id = e.Id.ToString();
        files.Set(e.Path.ToString(), new GitFile(id, (int)e.Mode, e.Mode == GitFileMode.GitLink ? null : () => Blob(id)));
    }

    public string WriteTree(GitFiles files)
        => Guard(() => _repo.WriteTree(files.Entries.Select(f => new GitTreeEntry(new GitPath(f.Key), (GitFileMode)f.Value.Mode, ObjectId.Parse(f.Value.Id))).ToList())).ToString();

    /// <summary>
    /// What a commit of everything in the folder would hold: the files as git would store them, without the ignored ones.
    /// Nothing is written.
    /// </summary>
    /// <param name="edited">The paths that differ from the commit that is checked out.</param>
    public GitFiles FilesOnDisk(out List<string> edited) => FilesOnDisk(out edited, out _);

    /// <summary>The same, and what to stage for a commit of it.</summary>
    /// <param name="edited">The paths that differ from the commit that is checked out.</param>
    /// <param name="toStage">The paths to put into git's index for it to hold these files: also one that is as in the commit,
    /// but not in the index.</param>
    public GitFiles FilesOnDisk(out List<string> edited, out List<string> toStage)
    {
        var changes = Changes();
        toStage = changes.Keys.ToList();
        var files = HeadCommit is { } head ? FilesOf(head) : new GitFiles();
        edited = new List<string>();
        foreach (var (path, now) in changes)
        {
            if (now?.Id == files.IdOf(path) && now?.Mode == files.ModeOf(path)) continue;
            if (now == null) files.Remove(path);
            else files.Set(path, now);
            edited.Add(path);
        }
        return files;
    }

    /// <summary>The paths that may differ from the commit that is checked out, with what they hold now.</summary>
    private Dictionary<string, GitFile?> Changes()
    {
        var found = new Dictionary<string, GitFile?>(StringComparer.Ordinal);
        var status = Guard(() => _repo.Status());
        if (status.Count == 0) return found;
        var ignores = GitSettings.Rules(_ignores);
        var disk = new DiskReader(_repo);
        foreach (var s in status)
        {
            var path = s.Path.ToString();
            if (s.Untracked && s.Staged == null && ignores(path)) continue;
            found[path] = Guard(() => disk.Read(path));
        }
        return found;
    }

    /// <summary>Reads files of the folder as git would store them: with the line endings and links of the repository.</summary>
    private sealed class DiskReader
    {
        private readonly WorktreePaths _paths;
        private readonly Dictionary<string, GitTreeEntry> _index;
        private readonly WorktreeReader _reader;
        private readonly GitStore _repo;

        public DiskReader(GitStore repo)
        {
            _repo = repo;
            _paths = new WorktreePaths(repo);
            _index = repo.ReadIndex().DistinctBy(e => e.Path).ToDictionary(e => e.Path.ToString(), e => e.File, StringComparer.Ordinal);
            _reader = new WorktreeReader(repo, _paths, _index, default);
        }

        public GitFile? Read(string path)
        {
            byte[]? content = null;
            var previous = _index.TryGetValue(path, out var p) ? p : (GitTreeEntry?)null;
            var entry = _reader.Read(path, previous, write: false, s =>
            {
                s.Position = 0;
                content = new byte[s.Length];
                s.ReadExactly(content);
                return content;
            });
            if (entry is not { } e) return null;
            var (id, bytes, repo) = (e.Id.ToString(), content, _repo);
            return new GitFile(id, (int)e.Mode, e.Mode == GitFileMode.GitLink ? null : () =>
            {
                if (bytes != null) return bytes;
                using var o = repo.ReadObject(ObjectId.Parse(id));
                return Bytes(o);
            });
        }

        public bool Is(string path, GitFile? file) => Read(path) is var now && now?.Id == file?.Id;
    }

    /// <summary>
    /// Makes the folder hold another commit, on a branch. A file that no longer holds what <paramref name="from"/> has was
    /// saved by someone in the meantime: it is left as it is, and its path returned.
    /// </summary>
    /// <param name="branch">Null leaves the folder on no branch, at the commit.</param>
    /// <param name="from">The commit the folder holds now.</param>
    public List<string> Show(string? branch, string? from, string to, bool careful)
    {
        _repo = Guard(() => GitStore.Open(WorkDir!, _options));
        var (old, next) = (from != null ? FilesOf(from) : new GitFiles(), FilesOf(to));
        var differ = old.Entries.Select(e => e.Key).Union(next.Entries.Select(e => e.Key))
            .Where(p => old.IdOf(p) != next.IdOf(p) || old.ModeOf(p) != next.ModeOf(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var disk = new DiskReader(_repo);
        var theirs = careful ? differ.Where(p => !Guard(() => disk.Is(p, old.Get(p)) || disk.Is(p, next.Get(p)))).ToList() : new List<string>();
        // What goes is looked at before the index is replaced.
        var gone = differ.Where(p => !next.ContainsKey(p) && !theirs.Contains(p)).ToList();
        if (branch != null) PointHead(branch);
        Guard(() => Patiently(() => _repo.MixedReset(ObjectId.Parse(to), Me)));
        foreach (var path in gone) Remove(path);
        var write = differ.Where(p => next.ContainsKey(p) && !theirs.Contains(p) && next.ModeOf(p) != (int)GitFileMode.GitLink).ToList();
        if (write.Count > 0)
            Guard(() =>
            {
                var paths = new WorktreePaths(_repo);
                var index = paths.Validate(_repo.ReadIndex().Where(e => e.Stage == GitIndexStage.Resolved).Select(e => e.File), default);
                using var plan = new WorktreeChanges(_repo, paths, default);
                plan.PrepareFiles(index, index, hard: true, only: write);
                plan.Apply(new List<GitPath>(), null);
            });
        return theirs;
    }

    /// <summary>Writes the files of a commit into another folder, as they are stored.</summary>
    public void Export(string commit, string folder)
    {
        foreach (var (path, file) in FilesOf(commit).Entries)
            if (file.Read == null) Directory.CreateDirectory(Path.Combine(folder, path));
            else Put(folder, path, file, file.Read());
    }

    /// <summary>Writes one file of a commit into some folder.</summary>
    internal static void Put(string folder, string path, GitFile file, byte[] bytes)
    {
        var to = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (new FileInfo(to).LinkTarget != null) File.Delete(to);
        if (file.Mode == GitFiles.Link && !OperatingSystem.IsWindows()) { File.Delete(to); File.CreateSymbolicLink(to, Encoding.UTF8.GetString(bytes)); return; }
        File.WriteAllBytes(to, bytes);
        if (file.Mode == GitFiles.Runnable && !OperatingSystem.IsWindows()) File.SetUnixFileMode(to, (UnixFileMode)0x1ED);
    }

    /// <summary>Puts the files of a commit back, and deletes files that are not in it, except ignored ones.</summary>
    public void Discard(string commit)
    {
        var files = FilesOf(commit);
        var edited = Changes().Keys.ToList();
        Guard(() => Patiently(() => _repo.MixedReset(ObjectId.Parse(commit), Me)));
        foreach (var path in edited.Where(p => !files.ContainsKey(p))) Remove(path);
        foreach (var path in edited.Where(p => files.ModeOf(p) is not (null or GitFiles.Repository))) Guard(() => Patiently(() => _repo.Restore(new GitPath(path), expectedOrigin: Origin)));
    }

    private string? Origin => _repo.FindRemote("origin")?.FetchUrls.FirstOrDefault();

    private void Remove(string path)
    {
        var full = Path.Combine(WorkDir!, path);
        Files.Delete(full);
        for (var dir = Path.GetDirectoryName(full); dir != null && dir.Length > WorkDir!.TrimEnd('/', '\\').Length; dir = Path.GetDirectoryName(dir))
        {
            if (!Directory.Exists(dir)) continue;
            if (Directory.EnumerateFileSystemEntries(dir).Any()) break;
            try { Directory.Delete(dir); } catch (IOException) { break; }
        }
    }

    /// <summary>Puts everything in the folder into git's index and returns it as a tree.</summary>
    /// <param name="paths">What <see cref="FilesOnDisk(out List{string}, out List{string})"/> has just found to stage, so that only those files are read.</param>
    public string StageAll(IReadOnlyCollection<string>? paths = null)
    {
        // The library does not know all that is to be ignored, so it is told which files to take.
        if (paths == null && _ignores != null) paths = Changes().Keys;
        if (paths == null) Guard(() => Patiently(() => _repo.StageAll()));
        else Guard(() => Patiently(() => _repo.Stage(paths.Select(p => new GitPath(p)).ToList())));
        // Only what is new is looked at: the commit that is checked out has been there all along.
        return Guard(() => HeadCommit is { } head ? _repo.WriteIndexTree(ObjectId.Parse(head)) : _repo.WriteIndexTree()).ToString();
    }
}
