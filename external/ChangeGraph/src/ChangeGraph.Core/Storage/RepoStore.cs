using ChangeGraph.Model;

namespace ChangeGraph.Storage;

/// <summary>
/// On-disk layout of a repository (.cg/):
///   objects/        content-addressed blobs (unit texts, file snapshots, ref snapshots)
///   changes/        immutable change records
///   refs/           features, releases, change status, head, remotes  (everything the op log versions)
///   oplog/          operation log entries + HEAD
///   remotes/        one bare git repository per remote (transport for push, fetch, publish, import)
///   workdir.json    what the working directory currently holds
/// </summary>
public sealed class RepoStore
{
    public const string DirName = ".cg";
    public string Root { get; }
    public string Dir { get; }
    public ObjectStore Objects { get; }
    private readonly Dictionary<string, Change> _changeCache = new();

    public RepoStore(string root)
    {
        Root = Path.GetFullPath(root);
        Dir = Path.Combine(Root, DirName);
        Objects = new ObjectStore(Path.Combine(Dir, "objects"));
    }

    public static string? Find(string start)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(start));
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, DirName))) return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private string RefsDir => Path.Combine(Dir, "refs");
    public string ChangesDir => Path.Combine(Dir, "changes");
    private string RemotesRefDir => Path.Combine(RefsDir, "remotes");
    public string RemoteGitDir(string remote) => Path.Combine(Dir, "remotes", remote + ".git");
    private string FeaturesDir => Path.Combine(RefsDir, "features");
    private string ReleasesDir => Path.Combine(RefsDir, "releases");
    private string OplogDir => Path.Combine(Dir, "oplog");

    public void Initialise()
    {
        foreach (var d in new[] { ChangesDir, FeaturesDir, ReleasesDir, OplogDir })
            Directory.CreateDirectory(d);
        if (!File.Exists(StatusPath)) SaveStatus(new StatusTable());
    }

    // ---- changes -------------------------------------------------------------

    public Change GetChange(string id)
    {
        if (_changeCache.TryGetValue(id, out var c)) return c;
        var path = Path.Combine(ChangesDir, id + ".json");
        if (!File.Exists(path)) throw new CgException($"Unknown change {id}");
        c = Json.Read<Change>(path);
        _changeCache[id] = c;
        return c;
    }

    public bool HasChange(string id) => _changeCache.ContainsKey(id) || File.Exists(Path.Combine(ChangesDir, id + ".json"));

    public void SaveChange(Change change)
    {
        Json.Write(Path.Combine(ChangesDir, change.Id + ".json"), change);
        _changeCache[change.Id] = change;
    }

    public IEnumerable<string> AllChangeIds()
        => Directory.Exists(ChangesDir)
            ? Directory.EnumerateFiles(ChangesDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f))
            : Enumerable.Empty<string>();

    public IEnumerable<Change> AllChanges() => AllChangeIds().Select(GetChange);

    /// <summary>Resolves a change id, unique id prefix, or group id (prefix) to change ids.</summary>
    public List<string> ResolveChanges(string idOrPrefix)
    {
        var all = AllChangeIds().ToList();
        var exact = all.Where(i => i == idOrPrefix).ToList();
        if (exact.Count == 1) return exact;
        var byPrefix = all.Where(i => i.StartsWith(idOrPrefix, StringComparison.Ordinal)).ToList();
        if (byPrefix.Count == 1) return byPrefix;
        if (byPrefix.Count > 1) throw new CgException($"'{idOrPrefix}' matches {byPrefix.Count} changes; use a longer prefix");
        var group = all.Select(GetChange).Where(c => c.Group.StartsWith(idOrPrefix, StringComparison.Ordinal)).ToList();
        if (group.Select(c => c.Group).Distinct().Count() > 1)
            throw new CgException($"'{idOrPrefix}' matches several groups; use a longer prefix");
        if (group.Count > 0) return group.Select(c => c.Id).ToList();
        throw new CgException($"No change or group matches '{idOrPrefix}'");
    }

    // ---- features / releases -------------------------------------------------

    public bool HasFeature(string name) => File.Exists(Path.Combine(FeaturesDir, name + ".json"));

    public Feature GetFeature(string name)
    {
        var path = Path.Combine(FeaturesDir, name + ".json");
        if (!File.Exists(path)) throw new CgException($"Unknown feature '{name}'");
        return Json.Read<Feature>(path);
    }

    public void SaveFeature(Feature f) => Json.Write(Path.Combine(FeaturesDir, f.Name + ".json"), f);

    /// <summary>All features, nested ones included ("FeatureA/Sub1" lives in features/FeatureA/Sub1.json).</summary>
    public IEnumerable<Feature> AllFeatures()
        => Directory.EnumerateFiles(FeaturesDir, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal))
            .Select(Json.Read<Feature>)
            .OrderBy(f => f.Name, StringComparer.Ordinal);

    public void DeleteFeatureFile(string name)
    {
        var path = Path.Combine(FeaturesDir, name + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    public bool HasRelease(string name) => File.Exists(Path.Combine(ReleasesDir, name + ".json"));

    public Release GetRelease(string name)
    {
        var path = Path.Combine(ReleasesDir, name + ".json");
        if (!File.Exists(path)) throw new CgException($"Unknown release '{name}'");
        return Json.Read<Release>(path);
    }

    public void SaveRelease(Release r) => Json.Write(Path.Combine(ReleasesDir, r.Name + ".json"), r);

    public IEnumerable<Release> AllReleases()
        => Directory.EnumerateFiles(ReleasesDir, "*.json").Select(Json.Read<Release>).OrderBy(r => r.Created);

    private string StatusPath => Path.Combine(RefsDir, "status.json");
    public StatusTable GetStatus() => File.Exists(StatusPath) ? Json.Read<StatusTable>(StatusPath) : new StatusTable();
    public void SaveStatus(StatusTable s) => Json.Write(StatusPath, s);

    // ---- remotes ---------------------------------------------------------------

    public bool HasRemote(string name) => File.Exists(Path.Combine(RemotesRefDir, name + ".json"));

    public RemoteInfo GetRemote(string name)
    {
        var path = Path.Combine(RemotesRefDir, name + ".json");
        if (!File.Exists(path)) throw new CgException($"Unknown remote '{name}' (cg remote add {name} <url>)");
        return Json.Read<RemoteInfo>(path);
    }

    public void SaveRemote(RemoteInfo r) => Json.Write(Path.Combine(RemotesRefDir, r.Name + ".json"), r);

    public void DeleteRemote(string name)
    {
        var path = Path.Combine(RemotesRefDir, name + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    public IEnumerable<RemoteInfo> AllRemotes()
        => Directory.Exists(RemotesRefDir)
            ? Directory.EnumerateFiles(RemotesRefDir, "*.json").Select(Json.Read<RemoteInfo>).OrderBy(r => r.Name, StringComparer.Ordinal)
            : Enumerable.Empty<RemoteInfo>();

    /// <summary>Stores a change record received from a remote, byte for byte.</summary>
    public void SaveChangeFile(string id, byte[] json)
    {
        var path = Path.Combine(ChangesDir, id + ".json");
        if (File.Exists(path)) return;
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    public byte[] ChangeFileBytes(string id) => File.ReadAllBytes(Path.Combine(ChangesDir, id + ".json"));

    public void RenameRelease(string from, string to)
    {
        var r = GetRelease(from);
        r.Name = to;
        SaveRelease(r);
        File.Delete(Path.Combine(ReleasesDir, from + ".json"));
    }

    public void DeleteRelease(string name)
    {
        var path = Path.Combine(ReleasesDir, name + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    public bool HasHead => File.Exists(HeadPath);

    private string HeadPath => Path.Combine(RefsDir, "head");
    public string Head => File.Exists(HeadPath) ? File.ReadAllText(HeadPath).Trim() : throw new CgException("No current feature");

    public void SetHead(string feature)
    {
        Directory.CreateDirectory(RefsDir);
        File.WriteAllText(HeadPath, feature);
    }

    // ---- working directory state ---------------------------------------------

    private string WorkdirPath => Path.Combine(Dir, "workdir.json");
    public WorkdirState GetWorkdir() => File.Exists(WorkdirPath) ? Json.Read<WorkdirState>(WorkdirPath) : new WorkdirState();
    public void SaveWorkdir(WorkdirState w) => Json.Write(WorkdirPath, w);

    // ---- operation log -------------------------------------------------------

    /// <summary>Every file under refs/ as relative path → blob hash.</summary>
    public Dictionary<string, string> CaptureRefs()
    {
        var map = new Dictionary<string, string>();
        if (!Directory.Exists(RefsDir)) return map;
        foreach (var file in Directory.EnumerateFiles(RefsDir, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".tmp", StringComparison.Ordinal)) continue;
            var rel = Path.GetRelativePath(RefsDir, file).Replace('\\', '/');
            map[rel] = Objects.Put(File.ReadAllText(file));
        }
        return map;
    }

    public void RestoreRefs(Dictionary<string, string> refs)
    {
        foreach (var file in Directory.EnumerateFiles(RefsDir, "*", SearchOption.AllDirectories).ToList())
        {
            var rel = Path.GetRelativePath(RefsDir, file).Replace('\\', '/');
            if (!refs.ContainsKey(rel)) File.Delete(file);
        }
        foreach (var (rel, hash) in refs)
        {
            var path = Path.Combine(RefsDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Objects.Get(hash));
        }
    }

    private string OplogHeadPath => Path.Combine(OplogDir, "HEAD");
    public string? OplogHead => File.Exists(OplogHeadPath) ? File.ReadAllText(OplogHeadPath).Trim() : null;

    public Operation AppendOperation(string command, string description,
        Dictionary<string, string> before, Dictionary<string, string> after, string? author = null)
    {
        var op = new Operation
        {
            Id = Ids.New('o'),
            Parent = OplogHead,
            Time = DateTimeOffset.UtcNow,
            Author = author,
            Command = command,
            Description = description,
            Before = before,
            After = after,
        };
        Json.Write(Path.Combine(OplogDir, op.Id + ".json"), op);
        File.WriteAllText(OplogHeadPath, op.Id);
        return op;
    }

    public Operation GetOperation(string idOrPrefix) => GetOperation(idOrPrefix, out _);

    /// <summary>
    /// An operation of this computer's log or, failing that, one fetched from the remote (anyone's,
    /// including your own from another computer); <paramref name="local"/> says which.
    /// </summary>
    public Operation GetOperation(string idOrPrefix, out bool local)
    {
        var found = new List<(string Path, bool Local)>();
        foreach (var (dir, isLocal) in new[] { (OplogDir, true), (TeamLogDir, false) })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "o*.json"))
                if (Path.GetFileNameWithoutExtension(f).StartsWith(idOrPrefix, StringComparison.Ordinal)
                    && found.All(x => Path.GetFileName(x.Path) != Path.GetFileName(f)))
                    found.Add((f, isLocal));
        }
        if (found.Count != 1) throw new CgException($"'{idOrPrefix}' matches {found.Count} operations");
        local = found[0].Local;
        return Json.Read<Operation>(found[0].Path);
    }

    /// <summary>Every operation recorded here, whether or not the current history still leads to it.</summary>
    public IEnumerable<Operation> AllOperations()
        => Directory.Exists(OplogDir)
            ? Directory.EnumerateFiles(OplogDir, "o*.json").Select(Json.Read<Operation>)
            : Enumerable.Empty<Operation>();

    // ---- team log: operations fetched from the remote (teammates', or yours from another computer)

    private string TeamLogDir => Path.Combine(Dir, "teamlog");

    public bool HasTeamOperation(string id) => File.Exists(Path.Combine(TeamLogDir, id + ".json"));

    public void SaveTeamOperationFile(string id, byte[] json)
    {
        Directory.CreateDirectory(TeamLogDir);
        var path = Path.Combine(TeamLogDir, id + ".json");
        if (!File.Exists(path)) File.WriteAllBytes(path, json);
    }

    public IEnumerable<Operation> TeamOperations()
        => Directory.Exists(TeamLogDir)
            ? Directory.EnumerateFiles(TeamLogDir, "o*.json").Select(Json.Read<Operation>)
            : Enumerable.Empty<Operation>();

    public byte[] OperationFileBytes(string id) => File.ReadAllBytes(Path.Combine(OplogDir, id + ".json"));

    public IEnumerable<Operation> Operations()
    {
        var id = OplogHead;
        while (id != null)
        {
            var op = Json.Read<Operation>(Path.Combine(OplogDir, id + ".json"));
            yield return op;
            id = op.Parent;
        }
    }
}

public class CgException(string message) : Exception(message);

/// <summary>
/// Publishing would replace work on the branch that did not come from ChangeGraph: commits made outside it, or changes
/// imported from such commits that the release leaves out. Publishing again with force replaces them.
/// </summary>
public sealed class OutsideChangesException(string message, IReadOnlyList<string> items) : CgException(message)
{
    /// <summary>What would be replaced, one per line: "1a2b3c4d5 Fix the typo", or a count of imported changes.</summary>
    public IReadOnlyList<string> Items { get; } = items;
}
