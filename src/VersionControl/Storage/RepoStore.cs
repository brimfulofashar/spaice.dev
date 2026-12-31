using VersionControl.Git;
using VersionControl.Model;

namespace VersionControl.Storage;

/// <summary>
/// What ChangeGraph keeps beside the git objects, in .git/cg. Files, commits, branches and tags are git's own; nothing
/// in git points in here, so without this folder there is still a whole git repository.
///   packs/          immutable changes and the texts of units in them, and what each commit stands for, many to a file
///   refs/           features, releases, change status, head  (everything the op log versions)
///   oplog/          operation log entries + HEAD
///   cache/          results that can be worked out again; may be deleted at any time
///   lock            held open by the command that is changing the repository
///   unfinished.json what a command that is changing refs started from; workdir.unfinished.json, the same for files
/// Texts and changes are written before the refs that name them, and every file is replaced as a whole.
/// </summary>
public sealed class RepoStore
{
    public const string DirName = "cg";
    public GitRepo Git { get; }

    /// <summary>The project's folder; of a repository without files, its own.</summary>
    public string Root { get; }
    public string Dir { get; }
    public ObjectStore Objects { get; }
    internal DataPacks Packs { get; }
    private readonly Dictionary<string, Change> _changeCache = new();

    /// <summary>The way it is laid out. A cg that does not know it must not touch the repository.</summary>
    private const int Format = 3;

    /// <summary>Things the user should know that are not the result of the command.</summary>
    public List<string> Notes { get; } = new();

    /// <summary>Told while something takes long.</summary>
    public static Action<string>? Progress { get; set; }

    /// <param name="folder">Where its data is, when that is not cg (yet).</param>
    public RepoStore(GitRepo git, string folder = DirName)
    {
        Git = git;
        Root = Path.TrimEndingDirectorySeparator(git.WorkDir ?? git.Dir);
        Dir = Path.Combine(git.Dir, folder);
        if (ReadFormat() > Format)
            throw new CgException("This repository was written by a newer version of cg; update cg to use it.");
        Packs = new DataPacks(Path.Combine(Dir, "packs"));
        Objects = new ObjectStore(Packs);
    }

    /// <summary>Puts small packs together now and then. Only with the repository locked.</summary>
    public void Tidy() => Packs.Tidy();

    /// <summary>Writes what is new and lets go of all files.</summary>
    public void Close()
    {
        Packs.Flush();
        Packs.Close();
    }

    /// <summary>The number in the file 'format', 1 without that file, or null when it cannot be read. It is written twice, so that damage does not look like another version.</summary>
    private int? ReadFormat()
        => !File.Exists(FormatPath) ? 1 : Files.ReadText(FormatPath).Trim().Split(' ') is [var a, var b] && a == b && int.TryParse(a, out var n) ? n : null;

    internal bool FormatIsWhole => ReadFormat() == Format;
    internal void WriteFormat() => Files.Write(FormatPath, $"{Format} {Format}\n");

    private string FormatPath => Path.Combine(Dir, "format");
    public string CacheDir => Path.Combine(Dir, "cache");

    private string RefsDir => Path.Combine(Dir, "refs");
    private string FeaturesDir => Path.Combine(RefsDir, "features");
    private string ReleasesDir => Path.Combine(RefsDir, "releases");
    private string OplogDir => Path.Combine(Dir, "oplog");

    public void Initialise()
    {
        foreach (var d in new[] { FeaturesDir, ReleasesDir, OplogDir })
            Directory.CreateDirectory(d);
        WriteFormat();
        if (!File.Exists(StatusPath)) SaveStatus(new StatusTable());
    }

    // ---- one command at a time --------------------------------------------------

    /// <summary>Lets this command change the repository, once no other one does.</summary>
    public RepoLock Lock(string command)
    {
        var taken = RepoLock.Take(Dir, command, Progress);
        try
        {
            Packs.Reload();
            return taken;
        }
        catch
        {
            taken.Dispose();
            throw;
        }
    }

    /// <summary>Puts a file under refs/ back as it was, whatever is there now.</summary>
    internal void RestoreRef(string name, string hash)
    {
        var text = Objects.Get(hash);
        Packs.Flush();
        Files.Write(RefPath(name), text);
    }

    internal string OplogFolder => OplogDir;
    internal string RefsFolder => RefsDir;
    internal void SetOplogHead(string id) => Files.Write(OplogHeadPath, id);
    internal void ForgetChange(string id) { _changeCache.Remove(id); _resolutions = null; }

    /// <summary>What a command that changes refs started from. It is there only while one runs, or when one was cut off.</summary>
    public sealed class Unfinished
    {
        public string Command { get; set; } = "";
        public string? OplogHead { get; set; }
        public Dictionary<string, string> Before { get; set; } = new();
    }

    private string UnfinishedPath => Path.Combine(Dir, "unfinished.json");

    public void Begin(string command, Dictionary<string, string> before)
    {
        Packs.Flush();
        Json.Write(UnfinishedPath, new Unfinished { Command = command, OplogHead = OplogHead, Before = before });
    }

    public void End() => Files.Delete(UnfinishedPath);

    public bool WasCutOff => File.Exists(UnfinishedPath) || File.Exists(WorkdirUnfinishedPath);

    /// <summary>Takes back what a command did that was cut off halfway. Only with the repository locked.</summary>
    public void TakeBackUnfinished()
    {
        if (!File.Exists(UnfinishedPath)) return;
        Unfinished u;
        try { u = Json.Read<Unfinished>(UnfinishedPath); }
        catch (CgException) { End(); return; } // cut off while it was written: nothing had been changed yet
        if (u.OplogHead == OplogHead)
        {
            RestoreRefs(u.Before);
            Notes.Add($"the last command ('{u.Command}') was cut off before it had finished; what it had done was taken back");
        }
        End();
    }

    // ---- changes -------------------------------------------------------------

    public Change GetChange(string id)
    {
        if (_changeCache.TryGetValue(id, out var c)) return c;
        var json = Packs.Get(id) ?? throw new CgException($"The change {Ids.Short(id)} is missing from cg's data. 'cg verify' says what it affects, 'cg verify --repair' tries to get it back.");
        c = Json.Unpack<Change>(json);
        _changeCache[id] = c;
        return c;
    }

    public bool HasChange(string id) => _changeCache.ContainsKey(id) || Packs.Has(id);

    public void SaveChange(Change change)
    {
        Packs.Add(change.Id, KindOf(change), Json.Pack(change));
        _changeCache[change.Id] = change;
        if (change.Resolves != null) _resolutions = null;
    }

    internal static PackKind KindOf(Change c) => c.Resolves != null ? PackKind.Resolution : PackKind.Change;

    public IEnumerable<string> AllChangeIds() => Packs.ChangeIds();

    public IEnumerable<Change> AllChanges() => AllChangeIds().Select(GetChange);

    private List<Change>? _resolutions;

    /// <summary>The changes that resolve a conflict.</summary>
    public IReadOnlyList<Change> Resolutions()
        => _resolutions ??= Packs.ChangeIds(resolutions: true).Select(GetChange).OrderBy(c => c.Id, StringComparer.Ordinal).ToList();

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

    /// <summary>Writes a file under refs/, after the texts and changes it may name.</summary>
    private void WriteRef<T>(string name, T value)
    {
        Packs.Flush();
        Files.Write(RefPath(name), Json.Serialize(value));
    }

    private string RefPath(string name)
    {
        // Names come from other people's branches as well.
        if (name.Split('/', '\\').Any(s => s is "" or "." or ".." || s.Contains(':'))) throw new CgException($"'{name}' cannot be the name of a feature or release");
        return Path.Combine(RefsDir, name);
    }

    public bool HasFeature(string name) => File.Exists(Path.Combine(FeaturesDir, name + ".json"));

    public Feature GetFeature(string name)
    {
        var path = Path.Combine(FeaturesDir, name + ".json");
        if (!File.Exists(path)) throw new CgException($"Unknown feature '{name}'");
        return Json.Read<Feature>(path);
    }

    public void SaveFeature(Feature f) => WriteRef("features/" + f.Name + ".json", f);

    /// <summary>All features, nested ones included ("FeatureA/Sub1" lives in features/FeatureA/Sub1.json).</summary>
    public IEnumerable<Feature> AllFeatures()
        => Directory.EnumerateFiles(FeaturesDir, "*.json", SearchOption.AllDirectories)
            .Select(Json.Read<Feature>)
            .OrderBy(f => f.Name, StringComparer.Ordinal);

    public void DeleteFeatureFile(string name)
    {
        var path = Path.Combine(FeaturesDir, name + ".json");
        Files.Delete(path);
    }

    public bool HasRelease(string name) => File.Exists(Path.Combine(ReleasesDir, name + ".json"));

    public Release GetRelease(string name)
    {
        var path = Path.Combine(ReleasesDir, name + ".json");
        if (!File.Exists(path)) throw new CgException($"Unknown release '{name}'");
        return Json.Read<Release>(path);
    }

    public void SaveRelease(Release r) => WriteRef("releases/" + r.Name + ".json", r);

    public IEnumerable<Release> AllReleases()
        => Directory.EnumerateFiles(ReleasesDir, "*.json").Select(Json.Read<Release>).OrderBy(r => r.Created);

    private string StatusPath => Path.Combine(RefsDir, "status.json");
    public StatusTable GetStatus() => File.Exists(StatusPath) ? Json.Read<StatusTable>(StatusPath) : new StatusTable();
    public void SaveStatus(StatusTable s) => WriteRef("status.json", s);

    // ---- decisions -----------------------------------------------------------

    private string DecisionsPath => Path.Combine(RefsDir, "decisions.json");
    public DecisionTable GetDecisions() => File.Exists(DecisionsPath) ? Json.Read<DecisionTable>(DecisionsPath) : new DecisionTable();
    public void SaveDecisions(DecisionTable t) => WriteRef("decisions.json", t);
    public void SaveDecision(Decision d) => Packs.Add(d.Id, PackKind.Decision, Json.Pack(d));
    public Decision? GetDecision(string id) => Packs.Get(id) is { } json ? Json.Unpack<Decision>(json) : null;

    // ---- notes ---------------------------------------------------------------

    private string NotesPath => Path.Combine(RefsDir, "notes.json");
    public NoteTable GetNotes() => File.Exists(NotesPath) ? Json.Read<NoteTable>(NotesPath) : new NoteTable();
    public void SaveNotes(NoteTable t) => WriteRef("notes.json", t);
    public void SaveNote(Note n) => Packs.Add(n.Id, (PackKind)((int)PackKind.Task + (int)n.Kind), Json.Pack(n));
    public Note? GetNote(string id) => Packs.Get(id) is { } json ? Json.Unpack<Note>(json) : null;

    public void DeleteRelease(string name)
    {
        var path = Path.Combine(ReleasesDir, name + ".json");
        Files.Delete(path);
    }

    public bool HasHead => File.Exists(HeadPath);

    private string HeadPath => Path.Combine(RefsDir, "head");
    public string Head => File.Exists(HeadPath) ? Files.ReadText(HeadPath).Trim() : throw new CgException("No current feature");

    public void SetHead(string feature)
    {
        Packs.Flush();
        Files.Write(HeadPath, feature);
    }

    // ---- what commits stand for ------------------------------------------------

    public KnownCommit? GetCommit(string id) => Packs.Get(id) is { } json ? Json.Unpack<KnownCommit>(json) : null;
    public bool KnowsCommit(string id) => Packs.Has(id);
    public void SaveCommit(string id, KnownCommit known) => Packs.Replace(id, PackKind.Commit, Json.Pack(known));

    // ---- working directory ----------------------------------------------------

    private string WorkdirUnfinishedPath => Path.Combine(Dir, "workdir.unfinished.json");

    /// <summary>What is being put into the working directory, or null.</summary>
    public WorkdirState? UnfinishedWorkdir
    {
        get
        {
            try { return File.Exists(WorkdirUnfinishedPath) ? Json.Read<WorkdirState>(WorkdirUnfinishedPath) : null; }
            catch (CgException) { return null; }
        }
        set
        {
            if (value == null) Files.Delete(WorkdirUnfinishedPath);
            else Json.Write(WorkdirUnfinishedPath, value);
        }
    }

    // ---- operation log -------------------------------------------------------

    /// <summary>Every file under refs/ as relative path → blob hash.</summary>
    public Dictionary<string, string> CaptureRefs()
    {
        var map = new Dictionary<string, string>();
        if (!Directory.Exists(RefsDir)) return map;
        foreach (var file in Directory.EnumerateFiles(RefsDir, "*", SearchOption.AllDirectories))
        {
            if (IsLeftOver(file)) continue;
            var rel = Path.GetRelativePath(RefsDir, file).Replace('\\', '/');
            map[rel] = Objects.Put(Files.ReadText(file));
        }
        return map;
    }

    /// <summary>Files that a cut-off write left behind.</summary>
    private static bool IsLeftOver(string file) => Files.IsPartial(file) || file.EndsWith(".tmp", StringComparison.Ordinal);

    public void RestoreRefs(Dictionary<string, string> refs)
    {
        // All of them are read before the first one is replaced: one may be missing.
        var texts = refs.ToDictionary(r => r.Key, r => Objects.Get(r.Value));
        foreach (var file in Directory.EnumerateFiles(RefsDir, "*", SearchOption.AllDirectories).ToList())
        {
            var rel = Path.GetRelativePath(RefsDir, file).Replace('\\', '/');
            if (!refs.ContainsKey(rel)) Files.Delete(file);
        }
        Packs.Flush();
        foreach (var (rel, text) in texts)
        {
            var path = RefPath(rel);
            if (!File.Exists(path) || Files.ReadText(path) != text) Files.Write(path, text);
        }
    }

    private string OplogHeadPath => Path.Combine(OplogDir, "HEAD");
    public string? OplogHead => File.Exists(OplogHeadPath) ? Files.ReadText(OplogHeadPath).Trim() : null;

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
        Packs.Flush();
        Json.Write(Path.Combine(OplogDir, op.Id + ".json"), op);
        Files.Write(OplogHeadPath, op.Id);
        return op;
    }

    public Operation GetOperation(string idOrPrefix)
    {
        var found = Directory.EnumerateFiles(OplogDir, "o*.json").Where(f => Path.GetFileNameWithoutExtension(f).StartsWith(idOrPrefix, StringComparison.Ordinal)).ToList();
        if (found.Count != 1) throw new CgException($"'{idOrPrefix}' matches {found.Count} operations");
        return Json.Read<Operation>(found[0]);
    }

    /// <summary>Every operation recorded here, whether or not the current history still leads to it.</summary>
    public IEnumerable<Operation> AllOperations()
        => Directory.Exists(OplogDir)
            ? Directory.EnumerateFiles(OplogDir, "o*.json").Select(Json.Read<Operation>)
            : Enumerable.Empty<Operation>();

    public IEnumerable<Operation> Operations()
    {
        var id = OplogHead;
        while (id != null && File.Exists(Path.Combine(OplogDir, id + ".json"))) // 'cg verify' says so when one is missing
        {
            var op = Json.Read<Operation>(Path.Combine(OplogDir, id + ".json"));
            yield return op;
            id = op.Parent;
        }
    }
}

public sealed class CgException(string message) : Exception(message);
